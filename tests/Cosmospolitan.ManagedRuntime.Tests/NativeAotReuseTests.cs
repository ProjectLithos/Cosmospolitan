// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using System.Runtime;
using Cosmos.Kernel.Core.Memory.GarbageCollector.GcInfo;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using RuntimeMath = Cosmos.Kernel.Core.Runtime.Math;

internal static unsafe class NativeAotReuseTests
{
    private static uint s_overflowSlots;
    private static uint s_overflowCapacity;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("NativeAOT reuse: " + message);
        }
    }

    // Small fixture writer, not an alternate decoder. Fixtures contain deliberately padded,
    // trusted bytes as required by the original word-granular bit reader.
    private struct FixtureWriter
    {
        private readonly byte* _buffer;
        private int _position;

        internal FixtureWriter(byte* buffer, int capacity)
        {
            _buffer = buffer;
            _position = 0;
            for (int i = 0; i < capacity; i++)
            {
                buffer[i] = 0;
            }
        }

        internal readonly int Bits => _position;

        internal void Put(uint value, int bits)
        {
            for (int i = 0; i < bits; i++, _position++)
            {
                if (((value >> i) & 1u) != 0)
                {
                    _buffer[_position / 8] |= (byte)(1u << (_position % 8));
                }
            }
        }

        internal void SmallUnsigned(uint value, int encodingBase)
        {
            Require(value < (1u << encodingBase), "fixture value fits one variable-length chunk");
            Put(value, encodingBase + 1);
        }

        internal void Unsigned(uint value, int encodingBase)
        {
            uint continuation = 1u << encodingBase;
            do
            {
                uint low = value & (continuation - 1);
                value >>= encodingBase;
                Put(low | (value != 0 ? continuation : 0), encodingBase + 1);
            } while (value != 0);
        }
    }

    private static void ReportOverflow(uint slots, uint capacity)
    {
        s_overflowSlots = slots;
        s_overflowCapacity = capacity;
    }

    private static void BitReaderAndSlotTable()
    {
        ulong* words = stackalloc ulong[8];
        byte* bytes = (byte*)words;
        words[0] = 0x76543210fedcba98ul;
        words[1] = 0x123456789abcdef0ul;
        GcInfoBitStreamReader bitReader = new(bytes);
        Require(bitReader.Read(8) == 0x98 && bitReader.GetCurrentPos() == 8, "little-endian bit stream");
        bitReader.SetCurrentPos(60);
        Require(bitReader.Read(8) == 0x07 && bitReader.GetCurrentPos() == 68, "read across machine-word boundary");
        bitReader.SetCurrentPos(0);
        GcInfoBitStreamReader fork = bitReader;
        bitReader.Skip(16);
        Require(bitReader.Read(8) == 0xdc && fork.Read(8) == 0x98, "independent cursor copies");

        FixtureWriter writer = new(bytes, 64);
#if ARCH_X64
        const uint FirstRegister = 3;
#elif ARCH_ARM64
        const uint FirstRegister = 19;
#else
#error Select a supported NativeAOT metadata architecture.
#endif
        writer.Put(1, 1); // register entries present
        writer.SmallUnsigned(2, GcInfoEncoding.NUM_REGISTERS_ENCBASE);
        writer.Put(1, 1); // stack entries present
        writer.SmallUnsigned(1, GcInfoEncoding.NUM_STACK_SLOTS_ENCBASE);
        writer.SmallUnsigned(1, GcInfoEncoding.NUM_UNTRACKED_SLOTS_ENCBASE);
        writer.Unsigned(FirstRegister, GcInfoEncoding.REGISTER_ENCBASE);
        writer.Put(0, 2);
        writer.SmallUnsigned(1, GcInfoEncoding.REGISTER_DELTA_ENCBASE); // register delta + 1
        writer.Put((uint)GcStackSlotBase.GC_SP_REL, 2);
        writer.SmallUnsigned(1, GcInfoEncoding.STACK_SLOT_ENCBASE);
        writer.Put((uint)GcSlotFlags.GC_SLOT_INTERIOR, 2);
        writer.Put((uint)GcStackSlotBase.GC_SP_REL, 2);
        writer.SmallUnsigned(2, GcInfoEncoding.STACK_SLOT_ENCBASE);
        writer.Put((uint)GcSlotFlags.GC_SLOT_PINNED, 2);

        bitReader = new GcInfoBitStreamReader(bytes);
        GcSlotDesc* slots = stackalloc GcSlotDesc[5];
        slots[4] = new GcSlotDesc { RegisterNumber = 999 };
        GcSlotTable table = default;
        table.DecodeSlotTable(ref bitReader, slots, 4, &ReportOverflow);
        Require(!table.Overflowed && table.NumRegisters == 2 && table.NumTracked == 3 && table.NumUntracked == 1,
            "actual kernel slot decoder count");
        Require(slots[0].IsRegister && slots[0].RegisterNumber == FirstRegister &&
            slots[1].RegisterNumber == FirstRegister + 2, "register and delta decoding");
        Require(!slots[2].IsRegister && slots[2].SpOffset == 8 && slots[2].Flags == GcSlotFlags.GC_SLOT_INTERIOR &&
            slots[3].SpOffset == 16 && slots[3].Flags == GcSlotFlags.GC_SLOT_PINNED, "stack offsets and reference flags");
        Require(bitReader.GetCurrentPos() == (ulong)writer.Bits && slots[4].RegisterNumber == 999, "consumption and guard slot");

        s_overflowSlots = 0;
        s_overflowCapacity = 0;
        slots[3] = new GcSlotDesc { RegisterNumber = 777 };
        bitReader = new GcInfoBitStreamReader(bytes);
        table.DecodeSlotTable(ref bitReader, slots, 3, &ReportOverflow);
        Require(table.Overflowed && s_overflowSlots == 4 && s_overflowCapacity == 3 &&
            slots[3].RegisterNumber == 777 && bitReader.GetCurrentPos() == (ulong)writer.Bits,
            "host callback and identical cursor advancement on overflow");
    }

    private struct RootCapture
    {
        public nuint Address;
        public nuint Value;
        public uint Flags;
        public int Count;
    }

    private static void CaptureRoot(void* context, nuint* slot, uint flags)
    {
        RootCapture* capture = (RootCapture*)context;
        capture->Address = (nuint)slot;
        capture->Value = *slot;
        capture->Flags = flags;
        capture->Count++;
    }

    private static void LiveSlots()
    {
        ulong* words = stackalloc ulong[8];
        byte* bytes = (byte*)words;
        FixtureWriter writer = new(bytes, 64);
        writer.Put(0, 1); // slim header
        writer.Put(0, 1); // no frame register
        writer.SmallUnsigned(8, GcInfoEncoding.CODE_LENGTH_ENCBASE);
        writer.SmallUnsigned(0, GcInfoEncoding.NUM_SAFE_POINTS_ENCBASE);
        writer.Put(0, 1); // no register slots
        writer.Put(1, 1); // stack slots present
        writer.SmallUnsigned(0, GcInfoEncoding.NUM_STACK_SLOTS_ENCBASE);
        writer.SmallUnsigned(1, GcInfoEncoding.NUM_UNTRACKED_SLOTS_ENCBASE);
        writer.Put((uint)GcStackSlotBase.GC_SP_REL, 2);
        writer.SmallUnsigned(1, GcInfoEncoding.STACK_SLOT_ENCBASE);
        writer.Put((uint)GcSlotFlags.GC_SLOT_PINNED, 2);

        nuint* roots = stackalloc nuint[3] { 0, 0x12345678, 0 };
        REGDISPLAY registers = default;
        registers.SP = (nuint)roots;
#if ARCH_X64
        Require(sizeof(REGDISPLAY) == 0x88 && sizeof(PAL_LIMITED_CONTEXT) == 0x50, "x64 assembly ABI layout");
#elif ARCH_ARM64
        Require(sizeof(REGDISPLAY) == 0x68 && sizeof(PAL_LIMITED_CONTEXT) == 0x70, "ARM64 assembly ABI layout");
#endif
        GcInfoDecoder decoder = new(bytes, GcInfoEncoding.GCINFO_VERSION, GcInfoDecoderFlags.DECODE_GC_LIFETIMES, 0);
        Require(decoder.Version == GcInfoEncoding.GCINFO_VERSION &&
            decoder.CodeLength == GcInfoEncoding.DenormalizeCodeLength(8), "compiler format header decoding");
        RootCapture capture = default;
        Require(decoder.EnumerateLiveSlots(&registers, false, CodeManagerFlags.None, &CaptureRoot, &capture) &&
            capture.Count == 1 && capture.Address == (nuint)(roots + 1) && capture.Value == roots[1] &&
            capture.Flags == GcRefFlags.GC_CALL_PINNED, "actual kernel decoder reports a precise GC root");

        decoder = new GcInfoDecoder(bytes, GcInfoEncoding.GCINFO_VERSION, GcInfoDecoderFlags.DECODE_GC_LIFETIMES, 0);
        capture = default;
        Require(decoder.EnumerateLiveSlots(&registers, false, CodeManagerFlags.NoReportUntracked, &CaptureRoot, &capture) &&
            capture.Count == 0, "filter frame suppresses untracked slots");
    }

    private static void CompilerContractsAndMath()
    {
        RuntimeExportAttribute export = new("RhpTest");
        RuntimeImportAttribute import = new("cabi", "test");
        RuntimeImportAttribute direct = new("test");
        Require(export.EntryPoint == "RhpTest" && import.EntryPoint == "test" && import.DllName == "cabi" &&
            direct.EntryPoint == "test" && direct.DllName == null, "compiler-recognised attribute shape");
        Require(RuntimeMath.ceil(-1.5) == -1 && RuntimeMath.trunc(-1.5) == -1 &&
            RuntimeMath.fmod(5.5, 2) == 1.5 && RuntimeMath.fmod(-5.5, 2) == -1.5,
            "original shared arithmetic implementations");
        Require(double.IsNaN(RuntimeMath.fmod(1, 0)) && double.IsNaN(RuntimeMath.sqrt(-1)), "original boundary behaviour");
#if ARCH_ARM64
        Require(System.Math.Abs(RuntimeMath.sin(0.5) - System.Math.Sin(0.5)) < 0.000001,
            "ARM64 C# fdlibm path");
#endif
    }

    internal static void Run()
    {
        BitReaderAndSlotTable();
        LiveSlots();
        CompilerContractsAndMath();
#if ARCH_X64
        Console.WriteLine("Shared original NativeAOT runtime tests passed (x64 metadata).");
#elif ARCH_ARM64
        Console.WriteLine("Shared original NativeAOT runtime tests passed (ARM64 metadata).");
#endif
    }
}
