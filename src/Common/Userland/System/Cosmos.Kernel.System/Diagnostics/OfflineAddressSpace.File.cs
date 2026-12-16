using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_context148")]
    [SuppressGCTransition]
    internal static partial uint ContextStep(ulong root, uint cpu, ulong frame, uint step, ulong tag,
        out ulong address, out ulong error, out ulong ip);

    [LibraryImport("*", EntryPoint = "__cosmos_mapped146")]
    [SuppressGCTransition]
    internal static partial uint MappedStep(ulong root, uint cpu, ulong frame, uint step, uint sum,
        out ulong address, out ulong error, out ulong ip);

    [LibraryImport("*", EntryPoint = "__cosmos_file128")]
    [SuppressGCTransition]
    internal static partial uint FileAccess(ulong root, uint cpu, uint mode, ulong frame, uint page, uint bytes);
}

public static partial class MemoryDiagnostics
{
    /// <summary>Exercise a temporary three-page file on the Users volume in a dedicated worker.</summary>
    public static uint TestFilePages(out ulong pid, out int reads, out int writes) =>
        OfflineAddressSpace.FileCycle(out pid, out reads, out writes);
}

internal sealed partial class OfflineAddressSpace
{
    private const int FilePageBytes = 4096;
    private const int FileTestBytes = 2 * FilePageBytes + 37;

    private static byte FilePattern(int offset) =>
        (byte)((offset * 17 + (offset >> 12) * 31 + 43) & 255);

    private static byte ExpectedFileByte(int offset, bool changed)
    {
        byte value = FilePattern(offset);
        if (changed)
        {
            if (offset % FilePageBytes == 0)
            {
                value ^= 0x5a;
            }

            if (offset % FilePageBytes == FilePageBytes - 1 || offset == FileTestBytes - 1)
            {
                value ^= 0xa5;
            }
        }

        return value;
    }

    private sealed partial class FileWindow
    {
        private readonly IVfsFileHandle _handle;
        private readonly byte[] _buffer = new byte[FilePageBytes];
        internal ResumeReport? Report { get; init; }
        internal uint Target { get; init; } = uint.MaxValue;
        internal int Reads;
        internal int Writes;

        private VfsMappedFile? _firstOwner;
        private VfsMappedFile? _secondOwner;
        internal bool ReleasedSwap() =>
            _firstOwner?.ScratchReleased == true && _secondOwner?.ScratchReleased == true &&
            _firstOwner.ScratchId == 0 && _secondOwner.ScratchId == 0;

        // Leave two mappings registered until the last scheduler member exits.
        // The fixture owns the source handle throughout this operation.
        internal uint CheckOwnerExit(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (Kind != 7) { return 180; }
            VfsMappedFile first = new(1, 2);
            VfsMappedFile second = new(1, 2);
            if (!first.BelongsTo(process) || !second.BelongsTo(process))
            {
                first.Dispose();
                second.Dispose();
                return 331;
            }

            if (!process.Account.TryConfigureSwap(6, 2)) { return 333; }
            int left = first.Attach(_handle);
            int right = second.Attach(_handle);
            byte[] marker = new byte[] { (byte)(FilePattern(0) ^ 255) };
            if (left == 0 || right == 0 || !first.Write(left, 0, marker) ||
                second.Read(right, 0, _buffer.AsSpan(0, 1)) != 1 || _buffer[0] != FilePattern(0) ||
                first.Read(left, 0, _buffer.AsSpan(0, 1)) != 1 || _buffer[0] != marker[0] ||
                process.Account.Pages <= baseline) { return 332; }
            _firstOwner = first;
            _secondOwner = second;
            if (process.Account.ReservedSwapSlots != 6 || process.Account.TryConfigureSwap(5, 2)) { return 333; }
            if (first.ScratchId == 0 || second.ScratchId == 0 ||
                first.ScratchId == second.ScratchId) { return 334; }

            // Keep exactly one private page per mapping. A third frame
            // requires the active mapping to spill its own edited page.
            byte[] other = new byte[] { (byte)(FilePattern(0) ^ 127) };
            if (!second.Write(right, 0, other) || !first.Trim(0) || !second.Trim(0) ||
                !process.Account.TrySetLimit(baseline + 2)) { return 335; }
            for (int round = 0; round < 8; round++)
            {
                if (!CheckSpill(first, left, marker[0], round) ||
                    !CheckSpill(second, right, other[0], round)) { return 336; }
            }

            // A private hardware write must split a swapped snapshot. The
            // original and the second mapping keep their independent bytes.
            uint cpu = SchedulerManager.GetCurrentCpuId();
            int branch = first.Fork(left, 0, FilePageBytes, true);
            if (branch == 0 || first.PageOut(left, 1) != 1 ||
                !HardwareView(first, branch, 0, scratch, 16, cpu) ||
                first.Read(branch, 0, _buffer) != FilePageBytes ||
                _buffer[0] != (marker[0] ^ 0x5a) ||
                _buffer[FilePageBytes - 1] != (FilePattern(FilePageBytes - 1) ^ 0xa5) ||
                !first.Seal(branch) || !HardwareView(first, branch, 0, scratch, 14, cpu) ||
                !first.Unmap(branch)) { return 339; }

            if (!HardwareView(first, left, 0, scratch, 15, cpu) ||
                first.Read(left, 0, _buffer) != FilePageBytes || _buffer[0] != marker[0] ||
                _buffer[FilePageBytes - 1] != FilePattern(FilePageBytes - 1) ||
                second.Read(right, 0, _buffer) != FilePageBytes || _buffer[0] != other[0])
            {
                return 340;
            }

            // Leave both backing stores populated for last-member teardown.
            if (first.PageOut(left, 1) != 1 || second.PageOut(right, 1) != 1 ||
                process.Account.Pages != baseline) { return 337; }
            uint status = CheckSiblingPressure(process, baseline, first, left, marker[0], second, right, other[0]);
            if (status != 180) { return status; }
            status = ExerciseAnonymous(process, baseline, scratch);
            if (status != 180) { return status; }
            status = RunMappedStream(process, scratch, baseline);
            if (status != 180) { return status; }
            status = ResumeMappedContext(process, scratch, baseline);
            if (status != 180) { return status; }
            status = RunGuardedLayout(process, scratch, baseline);
            if (status != 180) { return status; }
            status = RunHeapContext(process, scratch, baseline);
            if (status != 180) { return status; }
            status = RunElasticMemory(process, baseline);
            if (status != 180) { return status; }
            status = RunScalableAddressSpace(process, baseline);
            if (status != 180) { return status; }
            status = RunSparseMemory(process, baseline);
            return status == 180 ? ExercisePressure(process, baseline) : status;
        }

        // The private zero page masks a nonzero file. Losing its identity
        // during reclamation would expose the source bytes to the snapshot.
        private uint ExercisePressure(ProcessRecord process, ulong baseline)
        {
            if (!process.Account.TrySetLimit(baseline + 4) ||
                !process.Account.TryConfigureSwap(11, 4)) { return 395; }
            using VfsMappedFile map = new(1, 4);
            int root = map.Attach(_handle);
            if (root == 0 || map.ScratchId == 0) { return 396; }
            byte[] zero = new byte[FilePageBytes];
            byte[] packed = new byte[FilePageBytes];
            byte[] disk = new byte[FilePageBytes];
            for (int i = 0; i < FilePageBytes; i++)
            {
                packed[i] = 87;
                disk[i] = (byte)((i * 31 + 19) & 255);
            }
            if (!map.Write(root, 0, zero) || !map.Write(root, FilePageBytes, packed) ||
                !map.Write(root, 2 * FilePageBytes, disk) || map.Prefetch(root, 3, 1) != 1 ||
                process.Account.Pages != baseline + 4) { return 397; }

            int branch = map.Fork(root, 0, 3 * FilePageBytes, true);
            if (branch == 0 || map.PinHardware(root, 0, false, out _) == null) { return 398; }
            bool released;
            try
            {
                if (VfsMappedFile.TrimWorkingSet(process, 4).Freed != 0) { return 399; }
            }
            finally { released = map.ReturnHardware(); }
            if (!released) { return 400; }

            VfsMappedFile.PressureResult first = VfsMappedFile.TrimWorkingSet(process, 2);
            if (first.Clean != 1 || first.Zero != 1 || process.Account.Pages != baseline + 2)
            {
                return 401;
            }
            VfsMappedFile.PressureResult second = VfsMappedFile.TrimWorkingSet(process, 2);
            if (second.Packed != 1 || second.Disk != 1 || process.Account.Pages != baseline)
            {
                return 402;
            }
            if (!process.Account.TrySetLimit(baseline + 1) ||
                !map.Write(branch, 0, new byte[] { 123 }) ||
                map.Read(branch, 0, _buffer) != FilePageBytes || _buffer[0] != 123 ||
                _buffer[1] != 0 || map.Read(root, 0, _buffer) != FilePageBytes ||
                !_buffer.AsSpan().SequenceEqual(zero)) { return 403; }
            if (map.Read(root, FilePageBytes, _buffer) != FilePageBytes ||
                !_buffer.AsSpan().SequenceEqual(packed) ||
                map.Read(branch, 2 * FilePageBytes, _buffer) != FilePageBytes ||
                !_buffer.AsSpan().SequenceEqual(disk) || !map.Unmap(branch) ||
                !map.Revert(root, 0, 3) || map.Read(root, 0, _buffer) != FilePageBytes ||
                _buffer[0] != FilePattern(0)) { return 404; }

            map.Dispose();
            return map.ScratchReleased && process.Account.Pages == baseline &&
                process.Account.ReservedSwapSlots == 6 && process.Account.TryConfigureSwap(6, 2) &&
                process.Account.TrySetLimit(baseline + 2) ? 180u : 405u;
        }

        // Exercise a large table of aliases and independent COW snapshots
        // without increasing the process's two-frame resident allowance.
        private static uint RunScalableAddressSpace(ProcessRecord process, ulong baseline)
        {
            const int count = 96;
            const ulong page = FilePageBytes;
            const ulong start = 1UL << 38;
            const ulong heap = start + 2 * page;
            const ulong stack = start + 10 * page;
            const ulong area = start + 16 * page;
            const ulong end = area + (ulong)count * 2 * page;
            using VfsMappedFile memory = new(1, 2);
            int root = memory.ReserveAnonymous(FilePageBytes);
            if (root == 0 || !memory.Write(root, 0, new byte[] { 61 })) { return 432; }
            int[] ids = new int[count];
            ProcessFaultMap table = new(process);
            if (!table.ReserveLayout(heap, 2, stack, 2)) { return 433; }
            try
            {
                // AddInitial must grow too, before the first resolution.
                for (int i = 0; i < count; i++)
                {
                    ids[i] = i % 2 == 0 ? memory.Share(root, 0, FilePageBytes, true)
                        : memory.Fork(root, 0, FilePageBytes, true);
                    if (ids[i] == 0 || !table.Add(area + (ulong)i * 2 * page, memory, ids[i], true))
                    { return 434; }
                }
                // The first fit starts after the leading heap guard; an
                // unaligned lower bound rounds up and cannot overlap a guard.
                if (table.BindAnywhere(start + 1, area, 2 * page, FilePageBytes, memory, root, 0, false)
                        != start + 6 * page ||
                    table.BindAnywhere(start + 9 * page, start + 13 * page, page, FilePageBytes,
                        memory, root, 0, false) != 0 ||
                    table.BindAnywhere(area, end, 3 * page, FilePageBytes, memory, root, 0, true) != 0)
                { return 435; }

                // Verify aliases and COW snapshots retain distinct identities
                // across capacity growth, then discard a branch to free its frame.
                if (!memory.Write(root, 0, new byte[] { 92 })) { return 436; }
                for (int i = count - 1; i >= 0; i--)
                {
                    Frame? frame = table.Resolve(area + (ulong)i * 2 * page, false, false);
                    if (frame == null) { return 436; }
                    ulong expected = i % 2 == 0 ? 92UL : 61UL;
                    bool good = frame.ReadWord(0) == expected;
                    if (!table.Release() || !good) { return 436; }
                }
                if (table.Protect(start + 6 * page, FilePageBytes, true) ||
                    table.Resolve(start + 6 * page, true, false) != null) { return 437; }
                ulong hole = area + 2 * page;
                if (!table.Unbind(hole, FilePageBytes) || !memory.Unmap(ids[1]) ||
                    memory.Length(ids[1]) != -1 ||
                    table.BindAnywhere(hole, hole + page, page, FilePageBytes, memory, root, 0, true) != hole ||
                    table.Move(hole, FilePageBytes, area) ||
                    table.BindAnywhere(hole, hole + page, page, FilePageBytes, memory, root, 0, true) != 0)
                { return 438; }
                Frame? live = table.Resolve(hole, false, false);
                if (live == null) { return 439; }
                bool held = table.BindAnywhere(area + page, end, page, FilePageBytes, memory, root, 0, true) == 0 &&
                    !table.Unbind(hole, FilePageBytes);
                if (!table.Release() || !held) { return 439; }
                // A binding that bridges both neighbours must preserve the
                // original backing offsets when split or moved afterwards.
                using (VfsMappedFile span = new(1, 1))
                {
                    int range = span.ReserveAnonymous(3 * FilePageBytes);
                    ulong at = end + page;
                    if (range == 0 || !table.Bind(at, FilePageBytes, span, range, 0, true) ||
                        !table.Bind(at + 2 * page, FilePageBytes, span, range, 2 * FilePageBytes, true) ||
                        !table.Bind(at + page, FilePageBytes, span, range, FilePageBytes, true) ||
                        !table.Protect(at + page, FilePageBytes, false) ||
                        table.Resolve(at + page, true, false) != null ||
                        !table.Protect(at + page, FilePageBytes, true) ||
                        !table.Move(at, 3 * FilePageBytes, at + page) ||
                        table.Resolve(at, false, false) != null ||
                        !table.Unbind(at + page, 3 * FilePageBytes)) { return 444; }
                }
                // Reuse freed slots while monotonically increasing view IDs.
                int replacement = memory.Share(root, 0, FilePageBytes, false);
                if (replacement <= ids[count - 1] || memory.Length(ids[1]) != -1 ||
                    !memory.Unmap(replacement)) { return 440; }
                for (int i = 0; i < count; i++)
                {
                    if (!table.Unbind(area + (ulong)i * 2 * page, FilePageBytes) ||
                        (i != 1 && !memory.Unmap(ids[i]))) { return 441; }
                }
                if (!table.Unbind(start + 6 * page, FilePageBytes) ||
                    !memory.Unmap(root) || process.Account.Pages != baseline) { return 442; }
            }
            finally { table.ReleaseLayout(); }
            memory.Dispose();
            return process.Account.Pages == baseline && process.Account.ReservedSwapSlots == 6
                ? 180u : 443u;
        }

        // A 1 GiB virtual range, independent of physical memory and swap size.
        // Populate distant pages in reverse order under a two-frame allowance.
        private static uint RunSparseMemory(ProcessRecord process, ulong baseline)
        {
            const int bytes = 1 << 30;
            const int pages = bytes / FilePageBytes;
            const int count = 64;
            if (process.Account.Pages != baseline || !process.Account.TrySetLimit(baseline + 2)) { return 445; }
            using (VfsMappedFile memory = new(1, 2048))
            {
                int root = memory.ReserveAnonymous(bytes);
                int empty = memory.Fork(root, 0, bytes, false);
                if (root == 0 || empty == 0 ||
                    !memory.MetadataUsage(root, out int entries, out int capacity, out int pending) ||
                    entries != 0 || capacity != 0 || pending != 0 ||
                    !memory.MetadataUsage(empty, out entries, out capacity, out _) || entries != 0 || capacity != 0)
                { return 446; }
                byte[] marker = new byte[1];
                for (int i = count - 1; i >= 0; i--)
                {
                    marker[0] = (byte)(i + 1);
                    if (!memory.Write(root, i * 4000 * FilePageBytes, marker) ||
                        process.Account.Pages > baseline + 2) { return 447; }
                }
                if (!memory.MetadataUsage(root, out entries, out capacity, out pending) ||
                    entries != count || capacity > 2 * count || pending > 4 || !memory.Unmap(empty)) { return 448; }
                int checkpoint = memory.Fork(root, 0, bytes, true);
                int branch = memory.Fork(root, 0, bytes, true);
                if (checkpoint == 0 || branch == 0 || !memory.Seal(checkpoint) ||
                    !memory.Revert(branch, 4000, 1) || !memory.Write(branch, bytes - FilePageBytes, new byte[] { 99 }) ||
                    !memory.Merge(root, checkpoint, branch, out int conflict) || conflict != -1) { return 449; }
                for (int i = 0; i < count; i++)
                {
                    int offset = i * 4000 * FilePageBytes;
                    if (memory.Read(root, offset, marker) != 1 || marker[0] != (i == 1 ? 0 : i + 1) ||
                        memory.Read(checkpoint, offset, marker) != 1 || marker[0] != i + 1) { return 450; }
                }
                if (memory.Read(root, bytes - FilePageBytes, marker) != 1 || marker[0] != 99 ||
                    !memory.Unmap(branch) || !memory.Unmap(checkpoint) ||
                    memory.DiscardAnonymous(root, 0, bytes) != count ||
                    !memory.MetadataUsage(root, out entries, out _, out _) || entries != 0 ||
                    !memory.Unmap(root)) { return 451; }
            }
            const ulong heap = 1UL << 37;
            const ulong stack = heap + 2UL * bytes;
            const ulong top = stack + bytes;
            ProcessFaultMap table = new(process);
            if (process.Account.Pages != baseline ||
                table.ReserveLayout(heap, pages, stack, pages, pages + 1, 4) ||
                !table.ReserveLayout(heap, pages, stack, pages, 8, 4)) { return 452; }
            try
            {
                if (!table.SetHeapPages(pages) || process.Account.Pages != baseline ||
                    table.Resolve(heap - FilePageBytes, false, false) != null ||
                    table.Resolve(heap + bytes, false, false) != null ||
                    table.Resolve(top, false, false) != null) { return 453; }
                for (int i = 0; i < 8; i++)
                {
                    Frame? frame = table.Resolve(heap + (ulong)i * 32000 * FilePageBytes, true, false);
                    if (frame == null) { return 454; }
                    frame.WriteWord(0, (ulong)i + 1);
                    if (!table.Release() || process.Account.Pages > baseline + 2) { return 454; }
                }
                if (table.Resolve(heap + FilePageBytes, true, false) != null ||
                    !table.SetHeapPages(1) || !table.SetHeapPages(pages)) { return 455; }
                Frame? zero = table.Resolve(heap + 32000UL * FilePageBytes, false, false);
                if (zero == null) { return 456; }
                bool clear = zero.ReadWord(0) == 0;
                if (!table.Release() || !clear) { return 456; }
                using ProcessFaultMap.Pager pager = new(table);
                for (int i = 1; i <= 4; i++)
                {
                    Frame? frame = pager.ResolveFault(top - (ulong)i * FilePageBytes, 6, heap, false);
                    if (frame == null) { return 457; }
                    frame.WriteWord(0, (ulong)i);
                    if (!table.Release()) { return 457; }
                }
                if (table.StackPages != 4 || pager.ResolveFault(top - 5UL * FilePageBytes, 6, heap, false) != null ||
                    table.StackPages != 4 || !table.TrimStack(0) || !table.SetHeapPages(0)) { return 458; }
            }
            finally { table.ReleaseLayout(); }
            return process.Account.Pages == baseline && process.Account.ReservedSwapSlots == 6 ? 180u : 459u;
        }

        // Keep two older file extents alive while the anonymous working set
        // contracts to zero data frames and faults back through moved ranges.
        private static uint RunElasticMemory(ProcessRecord process, ulong baseline)
        {
            if (!process.Account.TryConfigureSwap(13, 6, true) ||
                !process.Account.TrySetLimit(baseline + 2)) { return 381; }
            using VfsMappedFile memory = new(1, 6);
            int root = memory.ReserveAnonymous(6 * FilePageBytes);
            if (root == 0 || memory.ScratchId == 0 ||
                process.Account.ReservedSwapSlots != 13) { return 382; }

            byte[] payload = new byte[FilePageBytes];
            for (int page = 0; page < 6; page++)
            {
                for (int i = 0; i < payload.Length; i++) { payload[i] = unchecked((byte)(page * 37 + i)); }
                if (!memory.Write(root, page * FilePageBytes, payload)) { return 383; }
            }

            if (VfsMappedFile.ResizeResidentBudget(process, baseline, 1, out _, out _, out int partialSpill) ||
                partialSpill != 1 || process.Account.Pages != baseline + 1 ||
                !VfsMappedFile.ResizeResidentBudget(process, baseline, 1, out _, out _, out int finalSpill) ||
                finalSpill != 1 || !memory.SwapUsage(out int stored, out _, out _, out _) || stored != 6 ||
                !process.Account.TrySetLimit(baseline + 1)) { return 384; }

            const ulong start = 1UL << 38;
            const ulong moved = start + 16 * FilePageBytes;
            const ulong middle = start + FilePageBytes;
            ProcessFaultMap table = new(process);
            if (!table.Add(start, memory, root, true) ||
                !table.Bind(start + 8 * FilePageBytes, FilePageBytes, memory, root, 0, false) ||
                table.Protect(start + 8 * FilePageBytes, FilePageBytes, true) ||
                !table.Protect(middle, 2 * FilePageBytes, false) ||
                table.Resolve(middle, true, false) != null ||
                table.Move(middle, 4 * FilePageBytes, start) ||
                !table.Move(middle, 4 * FilePageBytes, moved) ||
                table.Resolve(middle, false, false) != null ||
                table.Resolve(moved, true, false) != null) { return 385; }

            ulong hole = moved + FilePageBytes;
            if (!table.Unbind(hole, 2 * FilePageBytes) ||
                table.Protect(moved, 4 * FilePageBytes, true) ||
                table.Resolve(moved, true, false) != null ||
                table.Resolve(hole, false, false) != null ||
                !table.Bind(hole, 2 * FilePageBytes, memory, root, 2 * FilePageBytes, true) ||
                !table.Protect(moved, 4 * FilePageBytes, true)) { return 386; }

            using ProcessFaultMap.Pager pager = new(table);
            for (int pass = 0; pass < 2; pass++)
            {
                for (int page = 0; page < 6; page++)
                {
                    ulong address = pass == 0 && page > 0 && page < 5
                        ? moved + (ulong)(page - 1) * FilePageBytes : start + (ulong)page * FilePageBytes;
                    Frame? frame = pager.ResolveFault(address, 4, start, false);
                    if (frame == null) { return 387; }
                    bool released;
                    try
                    {
                        if (table.Unbind(address, FilePageBytes)) { return 388; }
                        for (int word = 0; word < FilePageBytes / 8; word++)
                        {
                            ulong expected = 0;
                            for (int b = 0; b < 8; b++)
                            {
                                expected |= (ulong)unchecked((byte)(page * 37 + word * 8 + b)) << (b * 8);
                            }
                            if (frame.ReadWord(word) != expected) { return 389; }
                        }
                    }
                    finally { released = table.Release(); }
                    if (!released || process.Account.Pages != baseline + 1) { return 390; }
                }
                if (pass == 0 && !table.Move(moved, 4 * FilePageBytes, middle)) { return 391; }
            }

            if (!memory.SwapUsage(out _, out _, out int loads, out int rejected) ||
                loads < 12 || rejected != 0 || !table.Unbind(start, 6 * FilePageBytes) ||
                !table.Unbind(start + 8 * FilePageBytes, FilePageBytes) ||
                memory.DiscardAnonymous(root, 0, 6 * FilePageBytes) != 6 ||
                process.Account.Pages != baseline) { return 392; }
            memory.Dispose();
            return memory.ScratchReleased && process.Account.ReservedSwapSlots == 6 &&
                process.Account.TryConfigureSwap(6, 2) && process.Account.TrySetLimit(baseline + 2)
                ? 180u : 393u;
        }

        private static uint RunHeapContext(ProcessRecord process, Frame scratch, ulong baseline)
        {
            const ulong code = 128UL << 39;
            const ulong heap = code + 3 * FilePageBytes;
            ProcessFaultMap table = new(process);
            if (process.Account.Pages != baseline ||
                !table.ReserveLayout(heap, 8, heap + 16 * FilePageBytes, 8)) { return 422; }
            try
            {
                uint cpu = SchedulerManager.GetCurrentCpuId();
                ulong tag = (5UL << 48) | (process.Id & 0x0000ffffffffffffUL);
                using ProcessFaultMap.Pager pager = new(table);
                uint ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, 0, 0, tag,
                    out ulong address, out ulong error, out ulong ip);
                for (uint step = 0; step < 32; step++)
                {
                    uint page = step & 7;
                    int word = (int)page * 71;
                    if (ticket != (0x34000000u | (step << 8) | page) ||
                        address != heap + page * FilePageBytes + (uint)word * 8 ||
                        ip != code + 64 + step * 32 || error != 4) { return 423; }

                    if (step < 8)
                    {
                        // The process explicitly authorizes one extra heap page.
                        // Replay the original record without advancing RIP.
                        if (pager.ResolveFault(address, error, ip, true) != null ||
                            table.HeapPages != (int)step || !table.SetHeapPages((int)step + 1))
                        {
                            return 424;
                        }
                    }
                    Frame? frame = pager.ResolveFault(address, error, ip, true);
                    if (frame == null) { return 425; }
                    bool released;
                    try
                    {
                        if (SchedulerManager.GetCurrentCpuId() != cpu ||
                            SchedulerManager.CurrentMemoryOwner() != process) { return 426; }
                        ulong expected = tag + page + step / 8;
                        if (step < 8)
                        {
                            if (frame.ReadWord(word) != 0) { return 427; }
                            frame.WriteWord(word, expected);
                        }
                        if (frame.ReadWord(word) != expected) { return 427; }
                        ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, frame.Physical,
                            step, tag, out address, out error, out ip);
                        if (frame.ReadWord(word) != expected + 1) { return 428; }
                    }
                    finally { released = table.Release(); }
                    if (!released || process.Account.Pages > baseline + 2) { return 429; }
                }
                if (ticket != 1340 || (address | error | ip) != 0 || pager.Completed != 40 ||
                    !table.SetHeapPages(0) || process.Account.Pages != baseline) { return 430; }
            }
            finally { table.ReleaseLayout(); }
            return process.Account.Pages == baseline && table.HeapPages == 0 ? 180u : 431u;
        }

        private static uint RunGuardedLayout(ProcessRecord process, Frame scratch, ulong baseline)
        {
            const ulong code = 128UL << 39;
            const ulong start = code + 3 * FilePageBytes;
            const ulong top = start + 8 * FilePageBytes;
            const ulong heap = 1UL << 38;
            ProcessFaultMap table = new(process);
            if (process.Account.Pages != baseline || !process.Account.TrySetLimit(baseline) ||
                table.ReserveLayout(start, 4, start, 8) ||
                !table.ReserveLayout(heap, 16, start, 8)) { return 406; }

            uint result;
            try
            {
                using ProcessFaultMap.Pager pager = new(table);
                using VfsMappedFile probe = new(1, 1);
                int id = probe.ReserveAnonymous(FilePageBytes);
                if (id == 0 || table.Add(start - FilePageBytes, probe, id, true) ||
                    table.Bind(top, FilePageBytes, probe, id, 0, true) ||
                    table.Bind(heap + 12 * FilePageBytes, FilePageBytes, probe, id, 0, true) ||
                    !table.Add(heap + 20 * FilePageBytes, probe, id, false) ||
                    table.Move(heap + 20 * FilePageBytes, FilePageBytes, start) ||
                    !table.Unbind(heap + 20 * FilePageBytes, FilePageBytes)) { return 407; }

                if (pager.ResolveFault(top - 8, 6, code, false) != null || table.StackPages != 0 ||
                    !process.Account.TrySetLimit(baseline + 2) ||
                    pager.ResolveFault(top - 8, 4, code, true) != null ||
                    pager.ResolveFault(top - 8, 7, code, false) != null ||
                    pager.ResolveFault(top - FilePageBytes - 8, 6, code, false) != null ||
                    pager.ResolveFault(heap, 6, code, false) != null ||
                    table.StackPages != 0 || process.Account.Pages != baseline) { return 408; }

                result = RunStackPushes(process, scratch, baseline, table, pager);
                if (result != 180) { return result; }
                if (pager.ResolveFault(start - 8, 6, code, false) != null ||
                    pager.ResolveFault(top, 6, code, false) != null ||
                    !table.TrimStack(4) || table.TrimStack(8) || table.StackPages != 4 ||
                    pager.ResolveFault(start, 6, code, false) != null) { return 415; }
                Frame? fresh = pager.ResolveFault(top - 4 * FilePageBytes - 8, 6, code, false);
                if (fresh == null) { return 416; }
                bool clean = fresh.ReadWord(511) == 0 && fresh.ReadWord(508) == 0;
                if (!table.Release() || !clean || table.StackPages != 5) { return 416; }
                result = RunHeapBreak(table, pager, heap, code);
                if (result != 180) { return result; }
            }
            finally { table.ReleaseLayout(); }
            return process.Account.Pages == baseline && table.StackPages == 0 && table.HeapPages == 0
                ? 180u : 421u;
        }

        private static uint RunStackPushes(ProcessRecord process, Frame scratch, ulong baseline,
            ProcessFaultMap table, ProcessFaultMap.Pager pager)
        {
            const ulong code = 128UL << 39;
            const ulong top = code + 11 * FilePageBytes;
            uint cpu = SchedulerManager.GetCurrentCpuId();
            ulong tag = (4UL << 48) | (process.Id & 0x0000ffffffffffffUL);
            int sequence = pager.Completed;
            uint ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, 0, 0, tag,
                out ulong address, out ulong error, out ulong ip);
            for (uint step = 0; step < 32; step++)
            {
                uint depth = step & 7;
                uint page = 7 - depth;
                int word = 511 - (int)(step / 8);
                if (ticket != (0x34000000u | (step << 8) | page) || error != 6 ||
                    ip != code + 74 + step * 32 ||
                    address != top - depth * FilePageBytes - (1 + step / 8) * 8) { return 409; }
                Frame? frame = pager.ResolveFault(address, error, ip, false);
                if (frame == null) { return 410; }
                bool released;
                try
                {
                    if (table.StackPages != Math.Min(8, (int)step + 1) ||
                        pager.Completed != sequence + (int)step + 1 ||
                        SchedulerManager.GetCurrentCpuId() != cpu || table.TrimStack(0) ||
                        table.ReleaseLayout() || table.SetHeapPages(1)) { return 411; }
                    if (frame.ReadWord(word) != 0 ||
                        (step >= 8 && frame.ReadWord(word + 1) != tag + step - 8)) { return 412; }
                    ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, frame.Physical, step, tag,
                        out address, out error, out ip);
                    if (frame.ReadWord(word) != tag + step) { return 413; }
                }
                finally { released = table.Release(); }
                if (!released || process.Account.Pages > baseline + 2) { return 414; }
            }
            return ticket == 1340 && (address | error | ip) == 0 ? 180u : 414u;
        }

        private static uint RunHeapBreak(ProcessFaultMap table, ProcessFaultMap.Pager pager,
            ulong heap, ulong code)
        {
            if (table.SetHeapPages(17) || !table.SetHeapPages(16) ||
                pager.ResolveFault(heap - 1, 6, code, false) != null ||
                pager.ResolveFault(heap + 16 * FilePageBytes, 6, code, false) != null) { return 417; }
            for (uint i = 0; i < 16; i++)
            {
                Frame? frame = pager.ResolveFault(heap + i * FilePageBytes, 6, code, false);
                if (frame == null) { return 418; }
                frame.WriteWord(0, 1000UL + i);
                if (!table.Release()) { return 418; }
            }
            if (!table.SetHeapPages(5) || table.HeapPages != 5 ||
                pager.ResolveFault(heap + 5 * FilePageBytes, 4, code, false) != null ||
                !table.SetHeapPages(16)) { return 419; }
            for (uint i = 0; i < 16; i++)
            {
                Frame? frame = pager.ResolveFault(heap + i * FilePageBytes, 4, code, false);
                if (frame == null) { return 420; }
                ulong value = frame.ReadWord(0);
                if (!table.Release() || value != (i < 5 ? 1000UL + i : 0UL)) { return 420; }
            }
            return table.SetHeapPages(0) && table.TrimStack(0) ? 180u : 420u;
        }

        private static uint ResumeMappedContext(ProcessRecord process, Frame scratch, ulong baseline)
        {
            const ulong code = 128UL << 39;
            const ulong start = code + 3 * FilePageBytes;
            if (scratch.Count < 15 || process.Account.Pages != baseline ||
                !process.Account.TrySetLimit(baseline + 2)) { return 371; }

            using VfsMappedFile memory = new(1, 8);
            int root = memory.ReserveAnonymous(8 * FilePageBytes);
            ProcessFaultMap table = new(process);
            if (root == 0 || !table.Add(start, memory, root, true)) { return 372; }

            uint cpu = SchedulerManager.GetCurrentCpuId();
            ulong tag = (3UL << 48) | (process.Id & 0x0000ffffffffffffUL);
            using ProcessFaultMap.Pager pager = new(table);
            uint ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, 0, 0, tag,
                out ulong address, out ulong error, out ulong ip);

            for (uint step = 0; step < 32; step++)
            {
                uint page = (step * 5) & 7;
                int word = (int)page * 71;
                if (ticket != (0x34000000u | (step << 8) | page) ||
                    ip != code + 64 + step * 32 || error != 4 ||
                    address != start + page * FilePageBytes + (uint)word * 8) { return 373; }

                Frame? frame = pager.ResolveFault(address, error, ip, true);
                if (frame == null) { return 374; }
                bool released;
                try
                {
                    if (SchedulerManager.CurrentMemoryOwner() != process ||
                        SchedulerManager.GetCurrentCpuId() != cpu || pager.Completed != (int)step + 1)
                    {
                        return 375;
                    }

                    ulong expected = tag + page + step / 8;
                    if (step < 8)
                    {
                        if (frame.ReadWord(word) != 0) { return 376; }
                        frame.WriteWord(word, expected);
                    }
                    if (frame.ReadWord(word) != expected) { return 376; }
                    ticket = RootSwitchProbe.ContextStep(scratch.Physical, cpu, frame.Physical, step, tag,
                        out address, out error, out ip);
                    if (frame.ReadWord(word) != expected + 1) { return 377; }
                }
                finally { released = table.Release(); }

                if (!released || process.Account.Pages > baseline + 2) { return 378; }
                if (step == 7 || step == 15 || step == 23)
                {
                    // No native leaf remains attached between context steps.
                    ulong boundary = start + 2 * FilePageBytes;
                    if (!table.Protect(boundary, 3 * FilePageBytes, false) ||
                        table.Resolve(boundary, true, false) != null ||
                        !table.Protect(boundary, 3 * FilePageBytes, true) ||
                        !VfsMappedFile.ResizeResidentBudget(process, baseline, 2, out _, out int packed, out _) ||
                        packed == 0 || !process.Account.TrySetLimit(baseline + 2)) { return 394; }
                }
            }

            if (ticket != 1340 || (address | error | ip) != 0 ||
                !memory.Residency(out int live, out int cold, out _, out int restored) ||
                live + cold != 8 || cold < 6 || restored == 0) { return 379; }

            return memory.Unmap(root) && process.Account.Pages == baseline ? 180u : 380u;
        }

        private uint RunMappedStream(ProcessRecord process, Frame scratch, ulong baseline)
        {
            const ulong start = (128UL << 39) + 3 * FilePageBytes;
            const int span = 4 * FilePageBytes;
            if (!process.Account.TrySetLimit(baseline + 2)) { return 358; }
            if (!process.Account.TryConfigureSwap(11, 4)) { return 358; }
            using VfsMappedFile file = new(1, 4);
            using VfsMappedFile heap = new(1, 4);
            int root = file.Attach(_handle);
            int prefix = file.Share(root, 0, span, true);
            int memory = heap.ReserveAnonymous(span);
            if (prefix == 0 || memory == 0 || file.ScratchId == 0 ||
                process.Account.ReservedSwapSlots != 11) { return 359; }

            try
            {
                ProcessFaultMap table = new(process);
                if (!table.Add(start + span, heap, memory, true) ||
                    !table.Add(start, file, prefix, true) ||
                    table.Add(start + FilePageBytes, file, prefix, true) ||
                    !table.Add(start + 3 * span, file, prefix, false) ||
                    table.Resolve(start - 1, false, false) != null ||
                    table.Resolve(start + 2 * span, false, false) != null ||
                    table.Resolve(start + 3 * span, true, false) != null ||
                    table.Resolve(start, false, true) != null ||
                    table.Add(start + 5 * span, heap, memory, true)) { return 360; }

                uint cpu = SchedulerManager.GetCurrentCpuId();
                using ProcessFaultMap.Pager pager = new(table);
                uint sum = 0;
                uint ticket = RootSwitchProbe.MappedStep(scratch.Physical, cpu, 0, 0, 0,
                    out ulong address, out ulong error, out ulong ip);
                for (int step = 0; step < 72; step++)
                {
                    int page = (int)((ticket >> 8) & 7);
                    if ((ticket & 0xff00b8ffu) != (0x32008000u | sum) ||
                        ((ticket >> 16) & 255) != (uint)step || page != (step * 5 & 7) ||
                        SchedulerManager.GetCurrentCpuId() != cpu) { return 361; }

                    bool write = step < 64;
                    int offset = StreamOffset(page);
                    if (address != start + (uint)(page * FilePageBytes + offset) ||
                        ip != (128UL << 39) + 64 + (uint)step * 12 || error != 4) { return 368; }
                    Frame? frame = pager.ResolveFault(address, error, ip, write);
                    if (frame == null) { return 362; }
                    bool released;
                    try
                    {
                        if (pager.Completed != step + 1 || SchedulerManager.GetCurrentCpuId() != cpu ||
                            SchedulerManager.CurrentMemoryOwner() != process) { return 370; }
                        int changes = step / 8;
                        if (!MatchStream(frame, page, changes)) { return 363; }
                        int initial = page < 4 ? FilePattern(page * FilePageBytes + offset) : 0;
                        uint expected = (sum + (uint)(initial + changes)) & 255;
                        ticket = RootSwitchProbe.MappedStep(scratch.Physical, cpu, frame.Physical, (uint)step, sum,
                            out address, out error, out ip);
                        if ((ticket >> 24) != 0x32 || ((ticket >> 16) & 255) != (uint)(step + 1) ||
                            (ticket & 255) != expected || ((ticket & 0x4000) != 0) != write ||
                            ((ticket & 0x8000) != 0) != (step < 71) ||
                            !MatchStream(frame, page, changes + (write ? 1 : 0))) { return 364; }
                        sum = expected;
                    }
                    finally { released = table.Release(); }
                    if (!released || process.Account.Pages > baseline + 2) { return 365; }
                }

                if ((address | error | ip) != 0) { return 369; }
                if (!file.SwapUsage(out _, out int writes, out int loads, out int rejected) ||
                    writes == 0 || loads == 0 || rejected != 0 ||
                    !heap.Residency(out _, out _, out _, out int restores) || restores == 0) { return 366; }
            }
            finally
            {
                heap.Dispose();
                file.Dispose();
            }

            return file.ScratchReleased && process.Account.ReservedSwapSlots == 6 &&
                process.Account.TryConfigureSwap(6, 2) && process.Account.Pages == baseline ? 180u : 367u;
        }

        private uint ExerciseAnonymous(ProcessRecord process, ulong baseline, Frame scratch)
        {
            const int tail = 1 << 30;
            const int length = tail + 37;
            using VfsMappedFile memory = new(1, 4);
            int root = memory.ReserveAnonymous(length);
            if (root == 0 || !memory.BelongsTo(process) || process.Account.Pages != baseline ||
                !memory.ViewUsage(root, out int empty, out int live, out _, out _) ||
                empty != 262145 || live != 0) { return 352; }

            byte[] zero = new byte[FilePageBytes];
            _buffer[0] = 255;
            if (memory.Read(root, length - FilePageBytes, _buffer) != FilePageBytes ||
                !_buffer.AsSpan().SequenceEqual(zero) || process.Account.Pages != baseline ||
                memory.Commit(root, tail - 1, 2) || process.Account.Pages != baseline)
            {
                return 353;
            }

            if (!process.Account.TrySetLimit(baseline + 4) || !memory.Commit(root, tail - 1, 2) ||
                process.Account.Pages != baseline + 2) { return 354; }
            byte[] patch = new byte[] { 65, 66 };
            int alias = memory.Share(root, tail, 37, false);
            if (alias == 0 || !memory.Write(root, tail - 1, patch) ||
                memory.Commit(alias, 0, 1) || memory.DiscardAnonymous(alias, 0, 37) != -1 ||
                memory.Read(alias, 0, _buffer.AsSpan(0, 1)) != 1 || _buffer[0] != 66) { return 355; }

            int fork = memory.Fork(root, tail, 37, true);
            uint cpu = SchedulerManager.GetCurrentCpuId();
            if (fork == 0 || memory.Compress(fork, 1) != 1 ||
                !HardwareView(memory, fork, 0, scratch, 16, cpu) ||
                memory.Read(fork, 0, _buffer.AsSpan(0, 37)) != 37 ||
                _buffer[0] != (66 ^ 0x5a) || _buffer[36] != 0xa5 ||
                memory.Read(alias, 0, _buffer.AsSpan(0, 1)) != 1 || _buffer[0] != 66)
            {
                return 356;
            }

            if (memory.DiscardAnonymous(root, tail - 1, 37) != 0 ||
                memory.DiscardAnonymous(root, tail, 37) != 1 ||
                memory.Read(alias, 0, _buffer.AsSpan(0, 37)) != 37 ||
                !_buffer.AsSpan(0, 37).SequenceEqual(zero.AsSpan(0, 37)) ||
                memory.Read(fork, 0, _buffer.AsSpan(0, 1)) != 1 || _buffer[0] != (66 ^ 0x5a) ||
                memory.DiscardAnonymous(root, 0, length) != 1 || !memory.Unmap(fork) ||
                process.Account.Pages != baseline) { return 357; }
            return 180;
        }

        private uint CheckSiblingPressure(ProcessRecord process, ulong baseline,
            VfsMappedFile first, int left, byte a, VfsMappedFile second, int right, byte b)
        {
            if (!process.Account.TrySetLimit(baseline + 1) ||
                first.Read(left, 0, _buffer) != FilePageBytes || _buffer[0] != a) { return 341; }

            // A pinned frame must survive a failed recovery attempt.
            Frame? held = first.PinHardware(left, 0, false, out _);
            if (held == null) { return 342; }
            bool protectedFrame;
            bool returned;
            try
            {
                ulong before = held.ReadWord(0);
                protectedFrame = second.Read(right, 0, _buffer) == 0 && before == held.ReadWord(0);
            }
            finally { returned = first.ReturnHardware(); }
            if (!protectedFrame || !returned) { return 343; }

            // With one physical frame, every handoff must evict the other
            // image and restore the correct private copy of page zero.
            for (int i = 0; i < 32; i++)
            {
                bool useLeft = (i & 1) != 0;
                VfsMappedFile current = useLeft ? first : second;
                VfsMappedFile previous = useLeft ? second : first;
                if (current.Read(useLeft ? left : right, 0, _buffer) != FilePageBytes ||
                    _buffer[0] != (useLeft ? a : b) || process.Account.Pages != baseline + 1 ||
                    !previous.SwapUsage(out int stored, out _, out _, out int rejected) ||
                    stored != 1 || rejected != 0) { return 344; }
                for (int j = 1; j < FilePageBytes; j++)
                {
                    if (_buffer[j] != FilePattern(j)) { return 345; }
                }
            }

            // A compressible donor should cost no disk write. An unrelated
            // clean read must in turn give its frame back to the donor.
            byte[] zero = new byte[FilePageBytes];
            if (!first.Write(left, 0, zero) ||
                !first.SwapUsage(out _, out int beforeWrites, out _, out _) ||
                second.Read(right, FilePageBytes, _buffer) != FilePageBytes ||
                !first.Residency(out int resident, out int packed, out _, out _) ||
                resident != 0 || packed != 1 ||
                !first.SwapUsage(out _, out int afterWrites, out _, out _) ||
                beforeWrites != afterWrites) { return 346; }
            if (first.Read(left, 0, _buffer) != FilePageBytes || !_buffer.AsSpan().SequenceEqual(zero) ||
                !second.Statistics(out int cached, out _, out _, out _, out _) || cached != 0)
            {
                return 347;
            }

            for (int i = 0; i < FilePageBytes; i++) { _buffer[i] = FilePattern(i); }
            _buffer[0] = a;
            if (!first.Write(left, 0, _buffer) || first.PageOut(left, 1) != 1 ||
                process.Account.Pages != baseline) { return 348; }

            // A short-lived third mapping has no disk backing. Stage a
            // cross-page write, exhaust its one-frame budget, and retry.
            using VfsMappedFile third = new(1, 2);
            int id = third.Attach(_handle);
            byte[] patch = new byte[] { 0x11, 0x22 };
            if (id == 0 || third.ScratchId != 0 || third.Write(id, FilePageBytes - 1, patch) ||
                !third.Statistics(out _, out int live, out _, out _, out int rollbacks) ||
                live != 0 || rollbacks != 1 || process.Account.Pages != baseline) { return 349; }
            if (third.Read(id, FilePageBytes - 1, _buffer.AsSpan(0, 2)) != 2 ||
                _buffer[0] != FilePattern(FilePageBytes - 1) || _buffer[1] != FilePattern(FilePageBytes) ||
                !third.Trim(0) || !third.Write(id, FilePageBytes - 2, patch) ||
                third.Read(id, 0, _buffer) != FilePageBytes ||
                _buffer[FilePageBytes - 2] != patch[0] || _buffer[FilePageBytes - 1] != patch[1] ||
                process.Account.Pages != baseline + 1) { return 350; }
            for (int i = 0; i < FilePageBytes - 2; i++)
            {
                if (_buffer[i] != FilePattern(i)) { return 351; }
            }

            return 180;
        }

        private bool CheckSpill(VfsMappedFile map, int view, byte expected, int round)
        {
            int offset = ((round % 3) + 1) * FilePageBytes;
            if (map.Read(view, offset, _buffer) != FilePageBytes ||
                !map.SwapUsage(out int stored, out int saves, out int loads, out int rejected) ||
                stored != 1 || saves != round + 1 || loads != round || rejected != 0) { return false; }
            for (int i = 0; i < FilePageBytes; i++)
            {
                if (_buffer[i] != FilePattern(offset + i)) { return false; }
            }

            if (map.Read(view, 0, _buffer) != FilePageBytes || _buffer[0] != expected ||
                !map.SwapUsage(out stored, out saves, out loads, out rejected) ||
                stored != 0 || loads != round + 1 || rejected != 0) { return false; }
            for (int i = 1; i < FilePageBytes; i++)
            {
                if (_buffer[i] != FilePattern(i)) { return false; }
            }

            return true;
        }

        internal FileWindow(IVfsFileHandle handle)
        {
            _handle = handle;
        }

        // The private leaf has been detached before any VFS operation.
        // Each load starts with a missing translation. The worker restarts
        // only a side-effect-free initial read after populating its frame.
        private uint Visit(ProcessRecord process, Frame scratch, uint cpu, int page,
            uint mode, bool persisted, bool shared)
        {
            int offset = page * FilePageBytes;
            int bytes = Math.Min(FilePageBytes, FileTestBytes - offset);
            uint miss = RootSwitchProbe.FileAccess(scratch.Physical, cpu, 11, 0, (uint)page, (uint)bytes);
            if (miss != 161)
            {
                return miss == 1 ? 166u : miss;
            }

            Frame? frame = process.Account.Allocate(1);
            if (frame == null)
            {
                return 76;
            }

            if (!_handle.TryStat(out VfsStat stat) || stat.Size != FileTestBytes ||
                !_handle.TrySeek(offset, SeekWhence.Set) || _handle.Position != offset)
            {
                return 170;
            }

            Array.Clear(_buffer, 0, _buffer.Length);
            if (_handle.Read(_buffer.AsSpan(0, bytes)) != bytes)
            {
                return 171;
            }

            Reads++;
            for (int i = 0; i < bytes; i++)
            {
                if (_buffer[i] != ExpectedFileByte(offset + i, persisted))
                {
                    return 172;
                }
            }

            for (int i = 0; i < FilePageBytes; i += 8)
            {
                ulong word = 0;
                for (int b = 0; b < 8; b++)
                {
                    word |= (ulong)_buffer[i + b] << (8 * b);
                }

                frame.WriteWord(i / 8, word);
            }

            uint result = RootSwitchProbe.FileAccess(scratch.Physical, cpu, mode, frame.Physical,
                (uint)page, (uint)bytes);
            if (result != 150 + mode)
            {
                return result == 1 ? 165u : result;
            }

            // Derive writeback permission from both mapping policy and the
            // observed hardware dirty bit. Never write the zero-padded tail.
            bool dirty = result == 163;
            for (int i = 0; i < FilePageBytes; i += 8)
            {
                ulong word = frame.ReadWord(i / 8);
                for (int b = 0; b < 8; b++)
                {
                    int index = i + b;
                    byte actual = (byte)((word >> (8 * b)) & 255);
                    byte expected = _buffer[index];
                    if (dirty && index == 0)
                    {
                        expected ^= 0x5a;
                    }

                    if (dirty && index == bytes - 1)
                    {
                        expected ^= 0xa5;
                    }

                    if (actual != expected)
                    {
                        return 173;
                    }

                    _buffer[index] = actual;
                }
            }

            if (dirty && shared)
            {
                if (!_handle.TryStat(out stat) || stat.Size != FileTestBytes ||
                    !_handle.TrySeek(offset, SeekWhence.Set) || _handle.Position != offset ||
                    _handle.Write(_buffer.AsSpan(0, bytes)) != bytes || !_handle.TryFlush())
                {
                    return 174;
                }

                Writes++;
            }

            return process.Account.Release(frame) ? 1u : 175u;
        }

        internal uint Exercise(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (Kind == 7)
            {
                return ExerciseMapping(process, scratch, baseline);
            }

            if (Kind == 6)
            {
                return ExerciseTiered(process, scratch, baseline);
            }

            if (Kind == 5)
            {
                return ExerciseResume(process, scratch, baseline);
            }

            if (Kind == 4)
            {
                return ExerciseBudget(process, scratch, baseline);
            }

            if (Kind == 3)
            {
                return ExerciseViews(process, scratch, baseline);
            }

            if (Kind != 0)
            {
                return ExercisePager(process, scratch, baseline);
            }

            if (!process.Account.TrySetLimit(baseline + 1))
            {
                return 176;
            }

            uint cpu = SchedulerManager.GetCurrentCpuId();
            // The middle page must survive a forbidden write and a private
            // modification. Only the first and last pages are shared writes.
            uint status = Visit(process, scratch, cpu, 1, 12, false, false);
            if (status == 1) { status = Visit(process, scratch, cpu, 1, 14, false, false); }
            if (status == 1) { status = Visit(process, scratch, cpu, 1, 13, false, false); }
            if (status == 1) { status = Visit(process, scratch, cpu, 1, 12, false, false); }
            if (status == 1) { status = Visit(process, scratch, cpu, 0, 13, false, true); }
            if (status == 1) { status = Visit(process, scratch, cpu, 2, 13, false, true); }
            if (status == 1) { status = Visit(process, scratch, cpu, 0, 12, true, false); }
            if (status == 1) { status = Visit(process, scratch, cpu, 2, 12, true, false); }
            if (status != 1)
            {
                return status;
            }

            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 1 && pending == 0 && denied == 0 &&
                failed == 0 && leases == 0 && !closed && Reads == 8 && Writes == 2 ? 180u : 176u;
        }
    }

    private static uint RunFileCycle(VmDiagnosticFixture fixture, int kind, uint target, ResumeReport? report, out ulong pid, out int reads, out int writes)
    {
        pid = 0;
        reads = writes = 0;
        string path = fixture.Path;
        int length = kind == 0 ? FileTestBytes : kind == 1 ? CacheLength : kind == 2 ? SwapLength : kind == 7 ? MappingLength : kind == 6 ? TierLength : kind == 5 ? ResumeLength : kind == 4 ? BudgetLength : ViewLength;
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = FilePattern(i);
        }

        // Seed through the handle returned by exclusive creation, never by
        // reopening a previously existing name. Keep it for cleanup identity.
        IVfsFileHandle seed = fixture.File;
        if (!fixture.IsCurrent() || seed.Write(data) != data.Length || !seed.TryFlush() || !fixture.IsCurrent())
        {
            return 182;
        }

        if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? file))
        {
            return 181;
        }

        using (file)
        {
            FileWindow view = new(file) { Kind = kind, Target = target, Report = report };
            uint result = FaultOwner(kind == 6 || kind == 7 ? 19u : 11u, out pid, out _, out _, target, null, view);
            if (result == 1 && kind == 7 && !view.ReleasedSwap()) { return 338; }
            reads = view.Reads;
            writes = view.Writes;
            if (result != 1)
            {
                return result;
            }
        }

        if (kind == 7)
        {
            uint writers = CheckSharedWriters(path);
            if (writers != 1) { return writers; }
            if (!CheckPublicMapping(path, data)) { return 308; }
            uint transactions = CheckCheckpoints(path, data);
            if (transactions != 1) { return transactions; }
            uint swap = CheckMappedSwapFixture(path);
            if (swap != 1) { return swap; }
        }

        if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? check))
        {
            return 181;
        }

        using (check)
        {
            if (!check.TryStat(out VfsStat stat) || stat.Size != (ulong)length ||
                check.Read(data) != length)
            {
                return 183;
            }

            for (int i = 0; i < data.Length; i++)
            {
                byte expected = kind == 0 ? ExpectedFileByte(i, i / FilePageBytes != 1)
                    : kind == 7 ? FilePattern(i)
                    : kind == 6 ? (byte)0
                    : kind == 5 ? ResumeByte(i)
                    : kind == 4 ? BudgetByte(i)
                    : kind == 3 ? ViewByte(i, i / (ViewPages * FilePageBytes))
                    : PagerByte(i, length, kind == 2, true);
                if (data[i] != expected)
                {
                    return 184;
                }
            }
        }

        return 1;
    }

    private static uint CheckMappedSwapFixture(string sourcePath)
    {
        if (!VfsManager.TryGetMount("/Users", out VfsMount? mount) ||
            !VfsManager.TryOpenDirectory("/Users", out IVfsDirectoryHandle? parent)) { return 324; }
        using (parent)
        {
            if (!VmDiagnosticFixture.TryCreate(mount, parent, out VmDiagnosticFixture? fixture)) { return 324; }
            uint result = 324;
            bool removed;
            try
            {
                IVfsFileHandle scratch = fixture.File;
                byte[] extent = new byte[2 * FilePageBytes];
                if (fixture.IsCurrent() && scratch.Write(extent) == extent.Length && scratch.TryFlush() && fixture.IsCurrent() &&
                    VfsManager.TryOpenFile(sourcePath, out IVfsFileHandle? source))
                {
                    using (source)
                    {
                        result = CheckMappedSwap(source, scratch);
                        if (result == 1) { result = CheckAutomaticReclaim(source, scratch); }
                    }
                }
            }
            finally { removed = fixture.TryRemove(); }

            return removed ? result : 325u;
        }
    }

    internal static uint FileCycle(out ulong pid, out int reads, out int writes, int kind = 0, uint target = uint.MaxValue, ResumeReport? report = null)
    {
        pid = 0;
        reads = writes = 0;
        if (!VfsManager.TryGetMount("/Users", out VfsMount? mount) ||
            !VfsManager.TryOpenDirectory("/Users", out IVfsDirectoryHandle? parent))
        {
            return 185;
        }

        using (parent)
        {
            if (!VmDiagnosticFixture.TryCreate(mount, parent, out VmDiagnosticFixture? fixture))
            {
                return 187;
            }

            bool removed;
            uint result;
            try
            {
                result = RunFileCycle(fixture, kind, target, report, out pid, out reads, out writes);
            }
            finally
            {
                removed = fixture.TryRemove();
            }

            return removed ? result : 188u;
        }
    }
}
