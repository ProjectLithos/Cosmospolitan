using System;
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Check application file views, sharing, copy isolation and allocation rollback.</summary>
    public static uint TestFileMapping(uint target, out ulong pid, out int splits, out int rollbacks) =>
        OfflineAddressSpace.FileCycle(out pid, out splits, out rollbacks, 7, target);
}

internal sealed partial class OfflineAddressSpace
{
    private const int MappingLength = 4 * FilePageBytes + 37;

    private static uint CheckMappedSwap(IVfsFileHandle source, IVfsFileHandle scratch)
    {
        using VfsMappedFile map = new(1, 4);
        int root = map.Attach(source);
        if (root == 0 || !map.EnableSwap(scratch, 2)) { return 318; }
        int snapshot = 0;
        uint result = 319;
        try
        {
            byte[] pattern = new byte[4096];
            byte[] read = new byte[4096];
            for (int i = 0; i < pattern.Length; i++) { pattern[i] = (byte)(i & 255); }
            if (!map.Write(root, 0, pattern) || !map.Write(root, 4096, pattern) ||
                map.Compress(root, 2) != 0) { return result; }
            snapshot = map.Fork(root, 0, MappingLength, true);
            result = 320;
            if (snapshot == 0 || map.PageOut(root, 2) != 1 || map.PageOut(root, 1) != 0 ||
                map.ClearSwap() || !map.Residency(out int frames, out _, out _, out _) || frames != 1)
            {
                return result;
            }

            result = 321;
            byte[] change = new byte[] { 87, 51, 45 };
            if (!map.Write(snapshot, 0, change) ||
                !map.Residency(out frames, out _, out _, out int restores) || frames != 2 || restores != 0 ||
                map.Read(root, 0, read) != read.Length || !read.AsSpan().SequenceEqual(pattern) ||
                map.Read(snapshot, 0, read) != read.Length ||
                !read.AsSpan(0, change.Length).SequenceEqual(change) ||
                !read.AsSpan(change.Length).SequenceEqual(pattern.AsSpan(change.Length)))
            {
                return result;
            }

            result = 322;
            if (map.PageOut(root, 1) != 1 || !map.Unmap(root) ||
                map.Read(snapshot, 4096, read) != read.Length || !read.AsSpan().SequenceEqual(pattern) ||
                !map.Unmap(snapshot) || !map.ClearSwap())
            {
                return result;
            }

            // Check the cleared scratch extent through its VFS handle.
            if (!scratch.TrySeek(0, SeekWhence.Set)) { return 323; }
            for (int page = 0; page < 2; page++)
            {
                if (scratch.Read(read) != read.Length) { return 323; }
                foreach (byte value in read) { if (value != 0) { return 323; } }
            }

            return 1;
        }
        finally
        {
            if (snapshot != 0) { map.Unmap(snapshot); }
            map.Unmap(root);
            map.ClearSwap();
        }
    }

    private static uint CheckAutomaticReclaim(IVfsFileHandle source, IVfsFileHandle scratch)
    {
        ProcessPageAccount account = new();
        try
        {
            using VfsMappedFile map = new(account, 1, 4, false);
            int view = map.Attach(source);
            if (view == 0 || !map.EnableSwap(scratch, 2)) { return 326; }
            byte[] irregular = new byte[4096];
            for (int i = 0; i < irregular.Length; i++) { irregular[i] = (byte)(i & 255); }
            byte[] zero = new byte[4096];
            byte[] actual = new byte[4096];
            bool cleared;
            try
            {
                if (!map.Write(view, 0, zero) || !map.Write(view, 4096, irregular) ||
                    !map.Trim(0) || !account.TrySetLimit(2)) { return 326; }

                // A clean file read triggers compression of the first page.
                if (map.Read(view, 8192, actual) != actual.Length ||
                    !map.Residency(out int frames, out int cold, out int bytes, out _) ||
                    frames != 1 || cold != 1 || bytes != 34 || !map.Trim(0) ||
                    map.Read(view, 0, actual) != actual.Length ||
                    !actual.AsSpan().SequenceEqual(zero)) { return 327; }

                // Both edits are now incompressible. A second clean read
                // triggers a disk spill with no explicit page-out request.
                if (!map.Write(view, 0, irregular) || map.Read(view, 8192, actual) != actual.Length ||
                    !map.Residency(out frames, out cold, out _, out _) || frames != 1 || cold != 0 ||
                    !map.Trim(0) || !account.TrySetLimit(1)) { return 328; }

                // No eligible frame can be reclaimed inside the pending
                // write. Keep both original pages intact on failure.
                if (map.Write(view, 0, new byte[8192]) || !account.TrySetLimit(2) ||
                    map.Read(view, 0, actual) != actual.Length ||
                    !actual.AsSpan().SequenceEqual(irregular) ||
                    map.Read(view, 4096, actual) != actual.Length ||
                    !actual.AsSpan().SequenceEqual(irregular)) { return 329; }
            }
            finally
            {
                map.Unmap(view);
                map.Trim(0);
                cleared = map.ClearSwap();
            }

            return cleared && account.Pages == 0 ? 1u : 330u;
        }
        finally
        {
            account.Close();
        }
    }

    private static uint CheckCheckpoints(string path, byte[] original)
    {
        using VfsMappedFile map = new(2, 8);
        int root = map.Open(path.AsSpan());
        byte[] zero = new byte[4096];
        byte[] block = new byte[4096];
        byte[] marker = new byte[] { 77, 88, 99 };
        if (root == 0 || map.Prefetch(root, 0, 2) != 2 || map.Prefetch(root, 4, 2) != -1 ||
            !map.Write(root, 0, zero) || !map.Write(root, 4096, zero) ||
            !map.Statistics(out int cached, out int live, out _, out _, out _) || cached != 0 || live != 2 ||
            !map.Write(root, 16384, zero.AsSpan(0, 37))) { return 309; }

        int basis = map.Fork(root, 0, MappingLength, true);
        int alias = map.Share(basis, 0, 4096, true);
        int branch = map.Fork(root, 0, MappingLength, true);
        if (basis == 0 || alias == 0 || branch == 0 || map.Seal(alias) || !map.Seal(basis) ||
            map.Protect(alias, true) || map.Write(alias, 0, marker) || map.Revert(alias, 0, 1) ||
            map.Fork(alias, 0, 4096, true) != 0 || map.Merge(basis, basis, branch, out _)) { return 310; }

        if (map.Compress(root, 2) != 2 || map.Compress(branch, 8) != 1 || map.Compress(alias, 1) != 0 ||
            !map.Residency(out int frames, out int cold, out int bytes, out int restored) ||
            frames != 0 || cold != 3 || bytes != 102 || restored != 0 || !map.Trim(0)) { return 311; }

        // Both edits split directly from compressed backing. The final page
        // of the branch is reverted to clean while the parent stays private.
        if (!map.Write(root, 0, marker) || !map.Write(branch, 4096, marker) ||
            !map.Revert(branch, 4, 1) || !map.Merge(root, basis, branch, out int conflict) ||
            conflict != -1 || !map.Merge(root, basis, branch, out _) ||
            map.Read(root, 16384, block.AsSpan(0, 37)) != 37 ||
            !block.AsSpan(0, 37).SequenceEqual(original.AsSpan(16384, 37))) { return 312; }

        if (map.Read(root, 4096, block) != 4096 || !block.AsSpan(0, 3).SequenceEqual(marker) ||
            map.Read(root, 0, block) != 4096 || !block.AsSpan(0, 3).SequenceEqual(marker) ||
            map.Read(alias, 0, block) != 4096 || !block.AsSpan().SequenceEqual(zero) ||
            map.Prefetch(basis, 4, 1) != 1 || !map.Residency(out frames, out cold, out bytes, out restored) ||
            frames != 4 || cold != 1 || bytes != 34 || restored != 2) { return 313; }

        // A later conflict must prevent publication of the earlier page.
        int saved = map.Fork(root, 0, MappingLength, true);
        int other = map.Fork(root, 0, MappingLength, true);
        if (saved == 0 || other == 0 || !map.Seal(saved) || !map.Write(other, 0, zero) ||
            !map.Write(other, 8192, zero) || !map.Write(root, 8192, marker) ||
            map.Merge(root, saved, other, out conflict) || conflict != 2 ||
            map.Read(root, 0, block) != 4096 || !block.AsSpan(0, 3).SequenceEqual(marker) ||
            map.Read(root, 8192, block) != 4096 || !block.AsSpan(0, 3).SequenceEqual(marker)) { return 314; }

        if (map.Write(other, 12288, marker) || !map.Unmap(saved) || !map.Unmap(other) ||
            !map.Unmap(branch) || !map.Unmap(basis) || !map.Unmap(alias) || !map.Unmap(root) ||
            !map.Residency(out frames, out cold, out bytes, out _) || frames != 0 || cold != 0 || bytes != 0)
        {
            return 315;
        }

        return 1;
    }

    private static bool CheckPublicMapping(string path, byte[] expected)
    {
        using VfsMappedFile map = new(1, 0);
        int id = map.Open(path.AsSpan());
        if (id == 0 || map.Length(id) != expected.Length || map.Protect(id, true) ||
            map.Write(id, 0, expected) || map.Open(path.AsSpan()) != 0)
        {
            return false;
        }

        byte[] block = new byte[1019];
        for (int i = 0; i < expected.Length;)
        {
            int count = Math.Min(block.Length, expected.Length - i);
            if (map.Read(id, i, block.AsSpan(0, count)) != count ||
                !block.AsSpan(0, count).SequenceEqual(expected.AsSpan(i, count)))
            {
                return false;
            }

            i += count;
        }

        // The view table grows dynamically since 0.1.56. Crossing the old
        // 32-view boundary must succeed, not be treated as exhaustion.
        const int aliasCount = 96;
        int[] handles = new int[aliasCount];
        int last = id;
        for (int i = 0; i < handles.Length; i++)
        {
            int alias = map.Share(id, 0, FilePageBytes, false);
            if (alias <= last || map.Length(alias) != FilePageBytes ||
                map.Protect(alias, true) || map.Write(alias, 0, block))
            {
                return false;
            }
            handles[i] = alias;
            last = alias;
        }

        const int releasedIndex = 10;
        int released = handles[releasedIndex];
        if (!map.Unmap(released) || map.Length(released) != -1 || map.Unmap(released))
        {
            return false;
        }

        int reused = map.Share(id, 0, FilePageBytes, false);
        if (reused <= last || map.Length(released) != -1 ||
            map.Length(reused) != FilePageBytes || !map.Trim(0) ||
            !map.Unmap(id) || map.Length(id) != -1)
        {
            return false;
        }
        handles[releasedIndex] = reused;

        // Every surviving alias must still read the original source after
        // the root is released, including the recycled slot. Also verify
        // the complete first page, not merely a successful read count.
        foreach (int alias in handles)
        {
            for (int offset = 0; offset < FilePageBytes;)
            {
                int count = Math.Min(block.Length, FilePageBytes - offset);
                if (map.Read(alias, offset, block.AsSpan(0, count)) != count ||
                    !block.AsSpan(0, count).SequenceEqual(expected.AsSpan(offset, count)))
                {
                    return false;
                }
                offset += count;
            }
            if (!map.Unmap(alias) || map.Length(alias) != -1) { return false; }
        }

        return map.Length(released) == -1 && map.Length(id) == -1;
    }

    // This workload uses the public application interface and its own frame
    // account. Only the initial seed reads the file. Both writers start from
    // the same private page, with the root retained throughout the race.
    private sealed class ForkRace
    {
        private readonly VfsMappedFile _file;
        private readonly int[] _ids;
        private readonly int[] _progress = new int[2];
        private int _cancel;

        internal ForkRace(VfsMappedFile file, int first, int second)
        {
            _file = file;
            _ids = new int[] { first, second };
        }

        private bool Exchange(int worker, int round, byte[] data, byte[] read)
        {
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)((worker * 151 + round * 13 + i) & 255);
            }

            bool written = false;
            for (int retry = 0; retry < 500 && Volatile.Read(ref _cancel) == 0; retry++)
            {
                if (!written)
                {
                    written = _file.Write(_ids[worker], 0, data);
                }

                if (written && _file.Read(_ids[worker], 0, read) == read.Length)
                {
                    return data.AsSpan().SequenceEqual(read.AsSpan());
                }

                Thread.Sleep(1);
            }

            return false;
        }

        private void Run(int worker)
        {
            try
            {
                byte[] data = new byte[257];
                byte[] read = new byte[257];
                for (int round = 1; round <= 64; round++)
                {
                    if (!Exchange(worker, round, data, read)) { break; }
                    Volatile.Write(ref _progress[worker], round);
                    if (round % 8 == 0)
                    {
                        for (int wait = 0; wait < 500 && Volatile.Read(ref _cancel) == 0 &&
                            Volatile.Read(ref _progress[1 - worker]) < round; wait++)
                        {
                            Thread.Sleep(10);
                        }

                        if (Volatile.Read(ref _progress[1 - worker]) < round) { break; }
                    }
                }
            }
            catch (Exception)
            {
                Volatile.Write(ref _cancel, 1);
            }
            finally
            {
                if (Volatile.Read(ref _progress[worker]) != 64) { Volatile.Write(ref _cancel, 1); }
            }
        }

        internal bool Exercise()
        {
            Thread first = new(() => Run(0));
            Thread second = new(() => Run(1));
            try
            {
                first.Start();
                second.Start();
                bool a = first.Join(15000);
                bool b = second.Join(15000);
                if (!a || !b || Volatile.Read(ref _cancel) != 0) { return false; }

                byte[] read = new byte[257];
                for (int worker = 0; worker < 2; worker++)
                {
                    if (_file.Read(_ids[worker], 0, read) != read.Length) { return false; }
                    for (int i = 0; i < read.Length; i++)
                    {
                        if (read[i] != (byte)((worker * 151 + 64 * 13 + i) & 255)) { return false; }
                    }
                }

                return true;
            }
            finally
            {
                Volatile.Write(ref _cancel, 1);
            }
        }
    }

    private static uint CheckSharedWriters(string path)
    {
        using VfsMappedFile file = new(1, 3);
        int root = file.Open(path.AsSpan());
        byte[] seed = new byte[4096];
        byte[] check = new byte[4096];
        for (int i = 0; i < 257; i++) { seed[i] = (byte)((i + 3) & 255); }
        if (root == 0 || !file.Write(root, 0, seed)) { return 303; }
        int one = file.Fork(root, 0, 4096, true);
        int two = file.Fork(root, 0, 4096, true);
        if (one == 0 || two == 0 || file.Compress(root, 1) != 1 || !file.Trim(0) ||
            !file.Statistics(out _, out int live, out int copies, out _, out _) || live != 1 || copies != 1)
        {
            return 304;
        }

        ForkRace race = new(file, one, two);
        if (!race.Exercise()) { return 305; }
        if (file.Read(root, 0, check) != check.Length || !check.AsSpan().SequenceEqual(seed.AsSpan()) ||
            !file.Statistics(out _, out live, out copies, out int splits, out int rollbacks) ||
            live != 3 || copies != 3 || splits != 2 || rollbacks != 0)
        {
            return 306;
        }

        return file.Unmap(two) && file.Unmap(root) && file.Unmap(one) &&
            file.Statistics(out _, out live, out _, out _, out _) && live == 0 ? 1u : 307u;
    }

    private sealed partial class FileWindow
    {
        private static bool CompareImage(VfsMappedFile map, int view, byte[] expected, byte[] buffer)
        {
            return map.Read(view, 0, buffer) == expected.Length &&
                buffer.AsSpan().SequenceEqual(expected.AsSpan());
        }

        private static bool HardwareView(VfsMappedFile map, int id, int page, Frame scratch,
            uint mode, uint cpu)
        {
            Frame? frame = map.PinHardware(id, page, mode == 16, out int bytes);
            if (frame == null)
            {
                return false;
            }

            bool released;
            bool valid;
            try
            {
                uint result = RootSwitchProbe.FileAccess(scratch.Physical, cpu, mode,
                    frame.Physical, (uint)page, (uint)bytes);
                valid = result == (mode == 16 ? 1660u : mode == 15 ? 1650u : 164u);
                for (int i = bytes; valid && i < FilePageBytes; i++)
                {
                    valid = ((frame.ReadWord(i / 8) >> ((i & 7) * 8)) & 255) == 0;
                }
            }
            finally
            {
                released = map.ReturnHardware();
            }

            return released && valid;
        }

        private static bool CheckRetirement(VfsMappedFile map, int id)
        {
            Frame? held = map.PinHardware(id, 0, false, out _);
            if (held == null)
            {
                return false;
            }

            bool blocked = false;
            bool returned;
            bool joined;
            try
            {
                ulong before = held.ReadWord(0);
                Thread other = new(() =>
                {
                    try
                    {
                        blocked = map.Compress(id, 1) == -1 && map.Prefetch(id, 0, 1) == -1 &&
                            !map.Seal(id) && !map.Merge(id, id, id, out _) && !map.Unmap(id) && !map.Trim(0) && map.Length(id) == -1;
                        map.Dispose();
                    }
                    catch (Exception)
                    {
                        blocked = false;
                    }
                });
                other.Start();
                joined = other.Join(5000) && held.ReadWord(0) == before;
            }
            finally
            {
                returned = map.ReturnHardware();
            }

            return joined && returned && blocked && map.Length(id) == -1;
        }

        private uint ExerciseMapping(ProcessRecord process, Frame scratch, ulong baseline)
        {
            uint cpu = SchedulerManager.GetCurrentCpuId();
            if ((Target != uint.MaxValue && Target != cpu) || !process.Account.TrySetLimit(baseline + 7))
            {
                return 290;
            }

            using VfsMappedFile map = new(process.Account, 2, 5, false);
            int root = map.Attach(_handle);
            int alias = map.Share(root, FilePageBytes, MappingLength - FilePageBytes, false);
            int initial = map.Fork(root, 0, MappingLength, false);
            if (root == 0 || alias == 0 || initial == 0 || map.Fork(alias, 0, FilePageBytes, true) != 0 ||
                map.Share(root, 1, 4096, false) != 0 || map.Fork(root, 0, int.MaxValue, false) != 0 ||
                map.Protect(alias, true) || map.Revert(initial, 0, 1))
            {
                return 291;
            }

            byte[] original = new byte[MappingLength];
            byte[] parent = new byte[MappingLength];
            byte[] child = new byte[MappingLength];
            byte[] buffer = new byte[MappingLength];
            for (int i = 0; i < MappingLength; i++)
            {
                original[i] = parent[i] = child[i] = FilePattern(i);
            }

            byte[] edit = new byte[] { 19, 38, 57, 76, 95, 114 };
            if (!map.Write(root, 4094, edit) || map.Write(alias, 0, edit) ||
                map.Write(root, MappingLength - 5, edit) || map.Read(root, int.MaxValue, edit) != -1 ||
                map.Write(root, -1, edit) || map.Read(root, MappingLength, Span<byte>.Empty) != 0)
            {
                return 292;
            }

            for (int i = 0; i < edit.Length; i++)
            {
                child[4094 + i] = parent[4094 + i] = edit[i];
            }

            if (map.Read(alias, 0, buffer.AsSpan(0, 4)) != 4 ||
                !buffer.AsSpan(0, 4).SequenceEqual(edit.AsSpan(2)) ||
                !CompareImage(map, initial, original, buffer))
            {
                return 293;
            }

            int fork = map.Fork(root, 0, MappingLength, true);
            if (fork == 0 || !map.Statistics(out _, out int owned, out int copies, out int splits, out _) ||
                owned != 2 || copies != 2 || splits != 0 || !map.Write(fork, 4096, edit))
            {
                return 294;
            }

            for (int i = 0; i < edit.Length; i++)
            {
                child[4096 + i] = edit[i];
            }

            // Three live frames, two spare. This request needs four staged
            // pages. Neither an exclusive page nor a shared page may change.
            if (map.Write(fork, 0, original) ||
                !map.Statistics(out _, out owned, out copies, out splits, out int rollbacks) ||
                owned != 3 || copies != 3 || splits != 1 || rollbacks != 1 ||
                !CompareImage(map, fork, child, buffer) || !CompareImage(map, root, parent, buffer))
            {
                return 295;
            }

            if (!map.Protect(root, false) || map.Write(root, 0, edit) ||
                map.PinHardware(root, 0, true, out _) != null ||
                !HardwareView(map, root, 0, scratch, 14, cpu) || !map.Protect(root, true) ||
                !HardwareView(map, root, 0, scratch, 16, cpu))
            {
                return 296;
            }

            parent[0] ^= 0x5a;
            parent[4095] ^= 0xa5;
            if (!HardwareView(map, fork, 4, scratch, 16, cpu) ||
                !HardwareView(map, initial, 4, scratch, 15, cpu))
            {
                return 297;
            }

            child[4 * FilePageBytes] ^= 0x5a;
            child[MappingLength - 1] ^= 0xa5;
            if (!map.Trim(0) || !CompareImage(map, initial, original, buffer) ||
                !CompareImage(map, fork, child, buffer) || !CompareImage(map, root, parent, buffer) ||
                !map.Statistics(out _, out owned, out copies, out splits, out rollbacks) ||
                owned != 5 || copies != 5 || splits != 2 || rollbacks != 1)
            {
                return 298;
            }

            Reads = splits;
            Writes = rollbacks;
            int privateView = map.Fork(root, 4096, 4096, true);
            if (!map.Revert(fork, 4, 1) || map.Revert(fork, 5, 1) || !map.Unmap(root) ||
                map.Unmap(root) || map.Length(root) != -1 || !map.Statistics(out _, out owned, out _, out _, out _) ||
                owned != 3 || !map.Unmap(fork) || !map.Unmap(initial) ||
                !map.Statistics(out _, out owned, out _, out _, out _) || owned != 1)
            {
                return 299;
            }

            byte[] zeros = new byte[4096];
            if (privateView == 0 || !map.Write(privateView, 0, zeros) || map.Compress(privateView, 1) != 1 ||
                !HardwareView(map, privateView, 0, scratch, 16, cpu) ||
                map.Read(privateView, 0, buffer.AsSpan(0, 4096)) != 4096 ||
                buffer[0] != 0x5a || buffer[4095] != 0xa5 ||
                !buffer.AsSpan(1, 4094).SequenceEqual(zeros.AsSpan(1, 4094)) ||
                !map.Seal(privateView) || map.PinHardware(privateView, 0, true, out _) != null ||
                !HardwareView(map, privateView, 0, scratch, 14, cpu) || !map.Unmap(privateView) ||
                map.Read(alias, 0, buffer.AsSpan(0, 4096)) != 4096 ||
                !buffer.AsSpan(0, 4096).SequenceEqual(parent.AsSpan(4096, 4096))) { return 317; }

            int next = map.Share(alias, 0, 4096, false);
            if (next == 0 || next == root || map.Read(root, 0, edit) != -1 ||
                !map.Unmap(alias) || map.Read(next, 0, buffer.AsSpan(0, 4)) != 4 ||
                !buffer.AsSpan(0, 4).SequenceEqual(parent.AsSpan(4096, 4)))
            {
                return 300;
            }

            int cold = map.Fork(next, 0, 4096, false);
            if (cold == 0 || map.Protect(cold, true) || !map.Unmap(cold)) { return 316; }

            if (!CheckRetirement(map, next))
            {
                return 301;
            }

            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 7 && pending == 0 &&
                denied == 0 && failed == 0 && leases == 0 && !closed &&
                SchedulerManager.GetCurrentCpuId() == cpu ? 180u : 302u;
        }
    }
}
