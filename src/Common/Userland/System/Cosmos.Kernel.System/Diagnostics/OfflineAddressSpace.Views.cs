using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;
using View = Cosmos.Kernel.System.FileSystem.MappedPageSet.View;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Exercise shared and private views with a two-frame resident limit.</summary>
    public static uint TestMappedViews(out ulong pid, out int reads, out int writes) =>
        OfflineAddressSpace.FileCycle(out pid, out reads, out writes, 3);
}

internal sealed partial class OfflineAddressSpace
{
    private const int ViewPages = 6;
    private const int ViewLength = 3 * ViewPages * FilePageBytes;

    private static byte ViewByte(int index, int area)
    {
        int offset = index % (ViewPages * FilePageBytes);
        int position = offset % FilePageBytes;
        byte value = FilePattern(offset);
        if (position == 0)
        {
            value ^= 0x5a;
        }

        if (position == FilePageBytes - 1)
        {
            value ^= 0xa5;
        }

        return position == 16 ? (byte)(area * 32 + offset / FilePageBytes) : value;
    }

    private sealed partial class FileWindow
    {
        private static bool Resume(View view, Frame scratch, int page, int area, bool write)
        {
            Frame? frame = view.Pin(page, write);
            if (frame == null)
            {
                return false;
            }

            bool valid;
            bool released;
            try
            {
                uint cpu = SchedulerManager.GetCurrentCpuId();
                uint status = RootSwitchProbe.FileAccess(scratch.Physical, cpu, write ? 16u : 15u,
                    frame.Physical, (uint)(area * ViewPages + page), FilePageBytes);
                valid = status == (write ? 1660u : 1650u);
                if (valid && write)
                {
                    ulong word = frame.ReadWord(2);
                    frame.WriteWord(2, (word & ~255UL) | (ulong)(uint)(area * 32 + page));
                }

                for (int i = 0; valid && i < FilePageBytes; i += 8)
                {
                    ulong word = frame.ReadWord(i / 8);
                    for (int b = 0; b < 8; b++)
                    {
                        if (((word >> (8 * b)) & 255) != ViewByte(page * FilePageBytes + i + b, area))
                        {
                            valid = false;
                            break;
                        }
                    }
                }
            }
            finally
            {
                released = view.Release();
            }

            return valid && released;
        }

        private static bool CheckRange(View writer, View reader)
        {
            const int offset = FilePageBytes - 3;
            byte[] old = new byte[19];
            byte[] change = new byte[19];
            byte[] check = new byte[19];
            for (int i = 0; i < change.Length; i++)
            {
                change[i] = (byte)(i * 7);
            }

            if (reader.Read(offset, old) != old.Length || reader.Protect(0, 1, true) ||
                reader.Write(0, change) != -1 || !writer.Protect(1, 1, false) ||
                writer.Write(offset, change) != -1 || reader.Read(offset, check) != old.Length ||
                writer.Read(-1, check) != -1 || writer.Write(int.MaxValue, change) != -1)
            {
                return false;
            }

            for (int i = 0; i < old.Length; i++)
            {
                if (old[i] != FilePattern(offset + i) || check[i] != old[i])
                {
                    return false;
                }
            }

            if (!writer.Protect(1, 1, true) || writer.Write(offset, change) != change.Length ||
                reader.Read(offset, check) != change.Length)
            {
                return false;
            }

            for (int i = 0; i < change.Length; i++)
            {
                if (check[i] != change[i])
                {
                    return false;
                }
            }

            return writer.Write(offset, old) == old.Length;
        }

        // Only use the diagnostic scratch extent, after every frame is detached.
        private bool ReplaceMarker(int index, byte value)
        {
            byte[] single = new byte[] { value };
            return _handle.TrySeek(index, SeekWhence.Set) && _handle.Position == index &&
                _handle.Write(single) == 1 && _handle.TryFlush();
        }

        private bool CheckRecovery(MappedPageSet set, View view, Frame scratch)
        {
            const int index = ViewPages * FilePageBytes + 16;
            if (!ReplaceMarker(index, 255))
            {
                return false;
            }

            bool rejected;
            bool restored;
            try
            {
                rejected = view.Pin(0, false) == null && set.Rejected == 1;
            }
            finally
            {
                restored = ReplaceMarker(index, ViewByte(index, 1));
            }

            return restored && rejected && Resume(view, scratch, 0, 1, false) && set.Trim(0);
        }

        private uint ExerciseViews(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (!process.Account.TrySetLimit(baseline + 2))
            {
                return 176;
            }

            MappedPageSet set = new(process.Account, _handle, ViewPages, 2, 2);
            View? shared = set.Map(0, ViewPages, false, true);
            View? reader = set.Map(0, ViewPages, false, false);
            View? left = set.Map(0, ViewPages, true, true);
            View? right = set.Map(0, ViewPages, true, true);
            if (shared == null || reader == null || left == null || right == null ||
                set.Map(0, 1, true, true) != null || set.Map(1, ViewPages, false, false) != null ||
                set.Close() || !CheckRange(shared, reader))
            {
                return 201;
            }

            if (reader.Pin(0, false) == null || reader.Unmap() || reader.Protect(0, 1, false) ||
                shared.Pin(0, true) != null || !reader.Release() || reader.Release())
            {
                return 202;
            }

            for (int page = 0; page < ViewPages; page++)
            {
                if (!Resume(left, scratch, page, 1, true) || !Resume(right, scratch, page, 2, true))
                {
                    return 203;
                }

                if (!Resume(shared, scratch, page, 0, true) || !Resume(reader, scratch, page, 0, false))
                {
                    return 204;
                }
            }

            if (set.Copies != 2 * ViewPages || !set.Sync() || !set.Trim(0))
            {
                return 205;
            }

            if (!CheckRecovery(set, left, scratch))
            {
                return 210;
            }

            for (int page = ViewPages - 1; page >= 0; page--)
            {
                if (!Resume(right, scratch, page, 2, false) || !Resume(left, scratch, page, 1, false) ||
                    !Resume(reader, scratch, page, 0, false))
                {
                    return 206;
                }
            }

            if (!left.Discard(2, 2) || !Resume(left, scratch, 2, 0, false) ||
                !Resume(left, scratch, 1, 1, false) || !left.Unmap() || left.Pin(1, false) != null)
            {
                return 207;
            }

            View? reused = set.Map(1, 2, true, true);
            byte[] marker = new byte[1];
            if (reused == null || reused.Read(16, marker) != 1 || marker[0] != 1 ||
                !reused.Unmap() || !right.Unmap() || !shared.Unmap() || !reader.Unmap() ||
                !set.Close() || set.Map(0, 1, false, false) != null)
            {
                return 208;
            }

            Reads = set.Loads;
            Writes = set.Writes;
            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 2 && pending == 0 && denied == 0 &&
                failed == 0 && leases == 0 && !closed && set.Reclaims >= 3 * ViewPages &&
                Writes >= 3 * ViewPages && Reads >= 6 * ViewPages ? 180u : 209u;
        }
    }
}
