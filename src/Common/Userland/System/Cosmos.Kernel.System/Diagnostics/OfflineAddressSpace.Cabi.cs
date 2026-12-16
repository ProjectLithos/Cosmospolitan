// BSD-3-Clause. Prepare an inactive application image using real process-owned pages.
using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Prepare and inspect an inactive CABI image, then reclaim every page.
    /// No process is registered, no user code is run and no capability is advertised.</summary>
    public static long PrepareCabiImage(byte[] executable, byte[] name, out ulong entry,
        out ulong stack, out ulong startup, out ulong pages)
    {
#if ARCH_X64
        return OfflineAddressSpace.PrepareCabiImage(executable, name, out entry, out stack, out startup, out pages);
#else
        entry = stack = startup = pages = 0;
        return CabiNumbers.StatusNotSupported;
#endif
    }
}

#if ARCH_X64
internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "cabi_prepare_image")]
    internal static unsafe partial long PrepareCabiImage(byte* image, nuint size, byte* name,
        nuint nameSize, uint arch, ulong* words, nuint wordCount, byte* startup, nuint capacity);
}

internal sealed partial class OfflineAddressSpace
{
    private const int CabiPageBytes = 4096;
    private const int CabiPlanWords = 8 + 7 * 32;
    private const int CabiMaxFile = 8 * 1024 * 1024;
    private const ulong CabiStackTop = 0x00007fffffff1000UL;
    private const ulong CabiStartupAddress = 0x00007ffffffff000UL;

    // The caller retains the source, but validation and copying operate on
    // the same private snapshot. Only supervisor aliases are used here.
    internal static unsafe long PrepareCabiImage(byte[] executable, byte[] name,
        out ulong entry, out ulong stack, out ulong startup, out ulong pages)
    {
        entry = stack = startup = pages = 0;
        if (executable.Length == 0 || executable.Length > CabiMaxFile || name.Length == 0 || name.Length > 1024)
        {
            return CabiNumbers.StatusInvalidArgument;
        }
        OfflineAddressSpace? space = null;
        long result = CabiNumbers.StatusIoError;
        try
        {
            byte[] image = (byte[])executable.Clone();
            byte[] command = (byte[])name.Clone();
            ulong[] plan = new ulong[CabiPlanWords];
            byte[] start = new byte[CabiPageBytes];
            fixed (byte* imagePointer = image, namePointer = command, startupPointer = start)
            fixed (ulong* planPointer = plan)
            {
                result = RootSwitchProbe.PrepareCabiImage(imagePointer, (nuint)image.Length,
                    namePointer, (nuint)command.Length, CabiNumbers.ArchitectureX64,
                    planPointer, (nuint)plan.Length, startupPointer, (nuint)start.Length);
            }
            if (result != CabiNumbers.StatusOk) { return result; }
            // Recheck the internal bridge's counts and addresses before using them.
            if (plan[1] != CabiStackTop || plan[2] != CabiStartupAddress ||
                plan[3] != CabiPageBytes || plan[4] == 0 || plan[4] > 32 ||
                plan[5] < 18 || plan[5] > 1024 || plan[7] != 16)
            {
                return CabiNumbers.StatusIoError;
            }
            int count = (int)plan[5];
            // Each mapping can require at most three private table frames.
            // The lower-half root stays inactive; no live CR3 or TLB changes.
            space = new OfflineAddressSpace(1 + count * 4, 52, true, count);
            if (space._root == null) { return CabiNumbers.StatusOutOfMemory; }
            int mapped = 0;
            for (int index = 0; index < (int)plan[4]; index++)
            {
                int i = 8 + 7 * index;
                ulong address = plan[i], offset = plan[i+1], fileBytes = plan[i+2];
                ulong memoryBytes = plan[i+3], first = plan[i+4], length = plan[i+5], flags = plan[i+6];
                if (length == 0 || length % CabiPageBytes != 0 || first % CabiPageBytes != 0 ||
                    first < 4096 || first >= CabiStackTop - 17UL * CabiPageBytes ||
                    length > CabiStackTop - 17UL * CabiPageBytes - first ||
                    address < first || address - first >= CabiPageBytes ||
                    memoryBytes > length - (address - first) || fileBytes > memoryBytes ||
                    offset > (ulong)image.Length || fileBytes > (ulong)image.Length - offset ||
                    flags is not (4 or 5 or 6) || length / CabiPageBytes > (ulong)(count - mapped))
                {
                    return CabiNumbers.StatusIoError;
                }
                Access access = flags == 5 ? Code : flags == 6 ? Data : Read;
                for (ulong page = first; page < first + length; page += CabiPageBytes)
                {
                    if (!space.Map(page, access)) { return CabiNumbers.StatusOutOfMemory; }
                    Frame? frame = space.Walk(page, out Access observed);
                    if (frame == null || frame.Address == null || observed != access) { return CabiNumbers.StatusIoError; }
                    Span<byte> bytes = new(frame.Address, CabiPageBytes);
                    bytes.Clear();
                    ulong begin = global::System.Math.Max(page, address);
                    ulong end = global::System.Math.Min(page + CabiPageBytes, address + fileBytes);
                    if (end > begin)
                    {
                        image.AsSpan((int)(offset + begin - address), (int)(end - begin)).CopyTo(bytes.Slice((int)(begin - page)));
                    }
                    mapped++;
                }
            }
            ulong low = plan[1] - plan[7] * CabiPageBytes;
            for (ulong page = low; page < plan[1]; page += CabiPageBytes)
            {
                if (!space.Map(page, Data)) { return CabiNumbers.StatusOutOfMemory; }
                Frame? frame = space.Walk(page, out Access observed);
                if (frame == null || frame.Address == null || observed != Data) { return CabiNumbers.StatusIoError; }
                new Span<byte>(frame.Address, CabiPageBytes).Clear();
                mapped++;
            }
            if (!space.Map(plan[2], Read)) { return CabiNumbers.StatusOutOfMemory; }
            Frame? record = space.Walk(plan[2], out Access recordAccess);
            Frame? code = space.Walk(plan[0], out Access codeAccess);
            if (record == null || record.Address == null || recordAccess != Read || code == null ||
                codeAccess != Code || space.Walk(low - CabiPageBytes, out _) != null || ++mapped != count)
            {
                return CabiNumbers.StatusIoError;
            }
            start.AsSpan().CopyTo(new Span<byte>(record.Address, CabiPageBytes));
            entry = plan[0]; stack = plan[1]; startup = plan[2]; pages = space._account.Pages;
            result = CabiNumbers.StatusOk;
        }
        catch (OutOfMemoryException) { result = CabiNumbers.StatusOutOfMemory; }
        finally
        {
            // No thread or live root ever references these frames.
            space?._account.Close();
        }
        return space != null && space._account.Pages != 0 ? CabiNumbers.StatusIoError : result;
    }
}
#endif
