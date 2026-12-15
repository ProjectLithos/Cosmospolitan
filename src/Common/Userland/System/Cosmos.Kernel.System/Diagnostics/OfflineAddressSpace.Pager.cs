using System;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Run a bounded file or anonymous paging workload on the Users scratch volume.</summary>
    public static uint TestPager(bool anonymous, out ulong pid, out int reads, out int writes) =>
        OfflineAddressSpace.FileCycle(out pid, out reads, out writes, anonymous ? 2 : 1);
}

internal sealed partial class OfflineAddressSpace
{
    private const int SwapLength = 8 * FilePageBytes;
    private const int CacheLength = SwapLength + 37;

    private static byte PagerByte(int offset, int length, bool anonymous, bool changed)
    {
        byte value = anonymous ? (byte)0 : FilePattern(offset);
        if (anonymous && changed && offset % FilePageBytes == 8)
        {
            value = (byte)(offset / FilePageBytes + 1);
        }

        if (changed && offset % FilePageBytes == 0)
        {
            value ^= 0x5a;
        }

        if (changed && (offset == length - 1 || offset % FilePageBytes == FilePageBytes - 1))
        {
            value ^= 0xa5;
        }

        return value;
    }

    private sealed class RetryStore : FilePageStore
    {
        private int _attempt;
        internal bool TransfersVerified { get; private set; }

        internal RetryStore(IVfsFileHandle file) : base(file, CacheLength)
        {
        }

        protected override bool WriteAndFlush(IVfsFileHandle file, byte[] buffer, int count)
        {
            _attempt++;
            if (_attempt == 1)
            {
                // Intentionally leave a partial transfer on the scratch volume.
                TransfersVerified = file.Write(buffer.AsSpan(0, count / 2)) == count / 2;
                return false;
            }

            if (_attempt == 2)
            {
                // Simulate a missing flush acknowledgement after a full transfer.
                TransfersVerified &= file.Write(buffer.AsSpan(0, count)) == count;
                return false;
            }

            return base.WriteAndFlush(file, buffer, count);
        }
    }

    private sealed partial class FileWindow
    {
        internal int Kind { get; init; }

        private uint Access(ProcessPager pager, Frame scratch, int page, bool write, bool changed)
        {
            bool anonymous = Kind == 2;
            int length = anonymous ? SwapLength : CacheLength;
            int offset = page * FilePageBytes;
            int bytes = Math.Min(FilePageBytes, length - offset);
            uint cpu = SchedulerManager.GetCurrentCpuId();
            if (RootSwitchProbe.FileAccess(scratch.Physical, cpu, 11, 0, (uint)page, (uint)bytes) != 161)
            {
                return 166;
            }

            Frame? run = pager.Pin(page, write);
            if (run == null)
            {
                return 192;
            }

            uint result = 1;
            bool returned;
            try
            {
                if (anonymous && write)
                {
                    for (int i = 0; i < FilePageBytes / 8; i++)
                    {
                        if (run.ReadWord(i) != 0)
                        {
                            return 194;
                        }
                    }

                    run.WriteWord(1, (ulong)page + 1);
                }

                uint mode = write ? 13u : 12u;
                if (RootSwitchProbe.FileAccess(scratch.Physical, cpu, mode, run.Physical,
                    (uint)page, (uint)bytes) != 150 + mode)
                {
                    result = 193;
                }

                for (int i = 0; i < FilePageBytes && result == 1; i += 8)
                {
                    ulong word = run.ReadWord(i / 8);
                    for (int b = 0; b < 8; b++)
                    {
                        int index = i + b;
                        byte expected = index >= bytes ? (byte)0 :
                            PagerByte(offset + index, length, anonymous, changed || write);
                        if (((word >> (8 * b)) & 255) != expected)
                        {
                            result = 194;
                            break;
                        }
                    }
                }
            }
            finally
            {
                returned = pager.Unpin(page);
            }

            return returned ? result : 195u;
        }

        private uint ExercisePager(ProcessRecord process, Frame scratch, ulong baseline)
        {
            if (!process.Account.TrySetLimit(baseline + 2))
            {
                return 176;
            }

            bool anonymous = Kind == 2;
            int count = anonymous ? 8 : 9;
            FilePageStore store = anonymous ? new AnonymousPageStore(_handle, count) : new RetryStore(_handle);
            ProcessPager reader = new(process.Account, store, 2, false);
            if (reader.Pin(0, true) != null || reader.Pin(count, false) != null ||
                reader.Pin(-1, false) != null || reader.Pin(0, false) == null ||
                reader.Pin(1, false) == null || reader.Pin(2, false) != null ||
                reader.Close() || !reader.Unpin(1) || reader.Pin(2, false) == null ||
                !reader.Unpin(2) || !reader.Unpin(0) || !reader.Close() || reader.Pin(0, false) != null)
            {
                return 190;
            }

            // Three cache slots, only two charged frames. Force the allocation
            // refusal path, even though the cache still has an empty slot.
            ProcessPager pager = new(process.Account, store, 3, true);
            for (int page = 0; page < count; page++)
            {
                if (page == 2 && !anonymous)
                {
                    if (pager.Pin(2, false) != null || pager.Failures != 1 || pager.Resident != 2 ||
                        pager.Close() || pager.Failures != 2 || pager.Resident != 2 ||
                        store is not RetryStore retryStore || !retryStore.TransfersVerified)
                    {
                        return 191;
                    }

                    for (int i = 0; i < 2; i++)
                    {
                        uint retry = Access(pager, scratch, i, false, true);
                        if (retry != 1)
                        {
                            return retry;
                        }
                    }
                }

                uint status = Access(pager, scratch, page, true, false);
                if (status != 1)
                {
                    return status;
                }

                status = Access(pager, scratch, page, false, true);
                if (status != 1)
                {
                    return status;
                }
            }

            if (pager.Writes != count - 2 || pager.Hits < count || !pager.Flush() ||
                !pager.Flush() || pager.Writes != count || !pager.Trim(0))
            {
                return 196;
            }

            // Coprime stride visits every page in either workload.
            for (int i = 0; i < count; i++)
            {
                uint status = Access(pager, scratch, (i * 5) % count, false, true);
                if (status != 1)
                {
                    return status;
                }
            }

            if (store is AnonymousPageStore slots)
            {
                if (slots.Ins != count || slots.Outs != count || !pager.DiscardAnonymous(3) ||
                    Access(pager, scratch, 3, false, false) != 1 || slots.Ins != count)
                {
                    return 197;
                }
            }

            if (!pager.Close() || pager.Resident != 0 || pager.Reclaims < 2 * count ||
                pager.Writes != count || pager.Loads != 2 * count + (anonymous ? 1 : 0))
            {
                return 198;
            }

            Reads = pager.Loads;
            Writes = pager.Writes;
            process.Account.Snapshot(out ulong pages, out ulong peak, out _, out ulong pending,
                out ulong denied, out ulong failed, out int leases, out bool closed);
            return pages == baseline && peak == baseline + 2 && pending == 0 && denied > 0 &&
                failed == 0 && leases == 0 && !closed ? 180u : 199u;
        }
    }
}
