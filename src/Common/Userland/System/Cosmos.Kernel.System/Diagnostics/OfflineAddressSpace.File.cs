using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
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
        internal int Reads;
        internal int Writes;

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

    private static uint RunFileCycle(string path, int kind, out ulong pid, out int reads, out int writes)
    {
        pid = 0;
        reads = writes = 0;
        int length = kind == 0 ? FileTestBytes : kind == 1 ? CacheLength : kind == 2 ? SwapLength : kind == 4 ? BudgetLength : ViewLength;
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = FilePattern(i);
        }

        if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? seed))
        {
            return 181;
        }

        using (seed)
        {
            if (seed.Write(data) != data.Length || !seed.TryFlush())
            {
                return 182;
            }
        }

        if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? file))
        {
            return 181;
        }

        using (file)
        {
            FileWindow view = new(file) { Kind = kind };
            uint result = FaultOwner(11, out pid, out _, out _, uint.MaxValue, null, view);
            reads = view.Reads;
            writes = view.Writes;
            if (result != 1)
            {
                return result;
            }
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

    internal static uint FileCycle(out ulong pid, out int reads, out int writes, int kind = 0)
    {
        pid = 0;
        reads = writes = 0;
        string name = kind == 0 ? "VM128.TMP" : kind == 4 ? "VM131.TMP" : kind == 3 ? "VM130.TMP" : "VM129.TMP";
        string path = "/Users/" + name;
        if (!VfsManager.TryGetMount("/Users", out _) ||
            !VfsManager.TryOpenDirectory("/Users", out IVfsDirectoryHandle? parent))
        {
            return 185;
        }

        using (parent)
        {
            if (VfsManager.TryStat(path, out _))
            {
                return 186;
            }

            VfsMode mode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
            if (!parent.TryCreateFile(name, mode, out IVfsNodeHandle? created))
            {
                return 187;
            }

            bool removed;
            uint result;
            try
            {
                created.Dispose();
                result = RunFileCycle(path, kind, out pid, out reads, out writes);
            }
            finally
            {
                removed = parent.TryUnlink(name);
            }

            return removed && !VfsManager.TryStat(path, out _) ? result : 188u;
        }
    }
}
