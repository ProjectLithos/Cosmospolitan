// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.Kernel.Core.Runtime.GcInfo;

internal static unsafe class UnwindReuseTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("NativeAOT unwind reuse: " + message);
        }
    }

    internal static void Run()
    {
        // Synthetic trusted compiler-style z-augmented CIE and FDE.
        // Explicit section bounds end at +64; LSDA and code live elsewhere in the same buffer.
        byte* bytes = stackalloc byte[192];
        for (int i = 0; i < 192; i++)
        {
            bytes[i] = 0;
        }
        *(uint*)bytes = 16; // record ends at +20
        bytes[8] = 3;
        bytes[9] = (byte)'z';
        bytes[11] = (byte)CfiArch.DefaultCodeAlignFactor;
        bytes[12] = 0x78; // signed LEB128 -8
        bytes[13] = (byte)CfiArch.RaColumn;
        bytes[14] = 0; // augmentation length
        bytes[15] = 0x0c; // DW_CFA_def_cfa
        bytes[16] = (byte)CfiArch.StackPointerReg;
        bytes[17] = 16;
        byte* fde = bytes + 20;
        *(uint*)fde = 20; // record ends at +44
        *(uint*)(fde + 4) = 24; // CIE backreference
        *(int*)(fde + 8) = 128 - 28; // PC start +128
        *(uint*)(fde + 12) = 16;
        fde[16] = 4;
        *(int*)(fde + 17) = 96 - 37; // LSDA +96
        fde[21] = (byte)(0x80 + CfiArch.RaColumn); // DW_CFA_offset
        fde[22] = 1; // CFA -8
        bytes[96] = MethodGcInfoLookup.UBF_FUNC_HAS_ASSOCIATED_DATA | MethodGcInfoLookup.UBF_FUNC_HAS_EHINFO;
        nuint ip = (nuint)(bytes + 132);
        Require(MethodGcInfoLookup.TryGetMethodCFI(bytes, bytes + 64, ip, out MethodGcInfoLookup.MethodCFIInfo cfi) &&
            cfi.pCIE == bytes && cfi.pLSDA == bytes + 96 && cfi.pFDEInstrs == fde + 21 &&
            cfi.pFDEInstrsEnd == fde + 24 && cfi.MethodStart == (nuint)(bytes + 128), "FDE matching");
        Require(MethodGcInfoLookup.TryGetMethodGcInfo(bytes, bytes + 64, ip, out MethodGcInfoLookup.MethodGcInfo gc) &&
            gc.GcInfo == bytes + 105 && gc.CodeOffset == 4 && !gc.IsFunclet, "root GCInfo pointer");
        Require(MethodGcInfoLookup.TryGetMethodLSDA(bytes, bytes + 64, ip, out nuint start, out byte* lsda) &&
            start == cfi.MethodStart && lsda == cfi.pLSDA, "shared LSDA lookup");
        Require(!MethodGcInfoLookup.TryGetMethodCFI(bytes, bytes + 64, (nuint)(bytes + 144), out _), "exclusive PC end");
        Require(!MethodGcInfoLookup.TryGetMethodCFI(bytes, bytes + 43, ip, out _), "truncated FDE");
        Require(!MethodGcInfoLookup.TryGetMethodCFI(bytes, bytes + 3, ip, out _), "truncated length");
        fde[16] = 0x7f;
        Require(!MethodGcInfoLookup.TryGetMethodCFI(bytes, bytes + 64, ip, out _), "augmentation outside record");
        fde[16] = 4;
        Require(DwarfCfiParser.ParseCIE(cfi.pCIE, out int codeAlign, out int dataAlign,
            out byte ra, out byte* initial, out byte* initialEnd) &&
            codeAlign == CfiArch.DefaultCodeAlignFactor && dataAlign == -8 && ra == CfiArch.RaColumn, "actual CIE parser");
        UnwindState state = default;
        DwarfCfiParser.InitRegRulesSameValue(ref state);
        DwarfCfiParser.ParseCFIInstructions(initial, initialEnd, cfi.MethodStart, ip, codeAlign, dataAlign, ref state);
        DwarfCfiParser.ParseCFIInstructions(cfi.pFDEInstrs, cfi.pFDEInstrsEnd, cfi.MethodStart, ip, codeAlign, dataAlign, ref state);
        Require(state.CfaRegister == CfiArch.StackPointerReg && state.CfaOffset == 16 &&
            state.GetRegLocation(ra)->Kind == RegSaveKind.AtCfaOffset && state.GetRegLocation(ra)->Offset == -8, "actual CFI rules");
        nuint* stack = stackalloc nuint[2];
        stack[1] = 0x12345678;
        state.SetRegValue(CfiArch.StackPointerReg, (nuint)stack);
        UnwindState rejected = state;
        Require(!DwarfCfiParser.TryApplyBoundedUnwindRules(ref rejected, (nuint)stack, (nuint)(stack + 1)),
            "reject CFA outside stack");
        rejected = state;
        rejected.SetRegLocation(ra, RegSaveKind.AtCfaOffset, -24);
        Require(!DwarfCfiParser.TryApplyBoundedUnwindRules(ref rejected, (nuint)stack, (nuint)(stack + 2)),
            "reject saved register below stack");
        Require(DwarfCfiParser.TryApplyBoundedUnwindRules(ref state, (nuint)stack, (nuint)(stack + 2)),
            "accept bounded unwind");
        Require(state.ReturnAddress == stack[1] && state.StackPointer == (nuint)(stack + 2), "caller IP and SP from actual kernel unwind");
        Console.WriteLine("Shared NativeAOT DWARF method lookup and unwind tests passed.");
    }
}
