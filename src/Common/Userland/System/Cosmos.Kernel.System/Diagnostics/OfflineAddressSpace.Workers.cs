using System;
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;
using Access = Cosmos.Kernel.Contracts.Memory.UserMappingPermissions;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;
using Channel = Cosmos.Kernel.Core.Scheduler.ProcessRecord.Channel;

namespace Cosmos.Kernel.System.Diagnostics;

internal sealed partial class OfflineAddressSpace
{
    // Each process owns a read-only scratch mapping, three shared lower tables
    // and one independent kernel-facing root per worker.
    internal static uint StartWorkers(int count, out ulong pid)
    {
        pid = 0;
        if (count < 1 || count > Array.MaxLength - 4)
        {
            return 20;
        }

        const ulong address = 128UL << 39;
        if ((ulong)count + 4 > MemoryDiagnostics.FreePages)
        {
            return 3;
        }

        OfflineAddressSpace space;
        try
        {
            space = new OfflineAddressSpace(count + 4, 52, false, 1);
        }
        catch (OutOfMemoryException)
        {
            return 3;
        }
        ProcessRecord? created = null;
        bool published = false;
        try
        {
            if (space._root == null || !space.Map(address, Code))
            {
                return 3;
            }

            Frame? data = space.Walk(address, out Access access);
            if (data == null || access != Code)
            {
                return 3;
            }

            Channel[] channels = new Channel[count];
            for (int i = 0; i < count; i++)
            {
                Frame? page = i == 0 ? space._root : space.Take();
                if (page == null)
                {
                    return 3;
                }

                if (i != 0)
                {
                    page.WriteWord(128, space._root.ReadWord(128));
                }

                channels[i] = new Channel { Root = page.Physical };
            }

            ProcessRecord process = new(space._account, channels[0].Root, 0, data.Physical)
            {
                Workers = channels,
                Data = data,
            };
            if (!process.TryAcquire())
            {
                return 21;
            }

            created = process;
            if (!SchedulerManager.RegisterProcess(process))
            {
                return 20;
            }

            data.WriteWord(0, process.Id);
            process.Token = process.Id;
            data.WriteWord(1, process.Token);
            for (int i = 0; i < count; i++)
            {
                int index = i;
                Thread thread = new(() => Serve(process, channels[index], index));
                thread.Start();
                if (!channels[i].Reply.Wait(3000u))
                {
                    return 11;
                }

                if (channels[i].Status != 1)
                {
                    return channels[i].Status;
                }
            }

            pid = process.Id;
            published = true;
            return 1;
        }
        catch (Exception)
        {
            return 9;
        }
        finally
        {
            if (created == null)
            {
                space._account.Close();
            }
            else
            {
                if (!published)
                {
                    Shutdown(created);
                }

                created.Release();
            }
        }
    }

    private static void Serve(ProcessRecord process, Channel channel, int index)
    {
        Inbox? inbox = null;
        bool attached = false;
        try
        {
            channel.Status = SchedulerManager.BindDiagnosticRoot(channel.Root, process.Leaf, (uint)index, process);
            attached = channel.Status == 1;
            if (!attached)
            {
                return;
            }

            if (index == 0)
            {
                inbox = new Inbox();
            }

            while (!process.StopRequested)
            {
                if (!SchedulerManager.CheckProcessPage(process, channel.Slot, -1, process.Token))
                {
                    channel.Status = 5;
                    return;
                }

                if (channel.Work is MessageJob job && inbox != null)
                {
                    channel.Work = null;
                    try
                    {
                        job.Status = ExecuteMessage(process, inbox, job);
                    }
                    catch (OutOfMemoryException)
                    {
                        job.Status = 34;
                    }
                    catch (Exception)
                    {
                        job.Status = 9;
                    }
                }

                channel.Sequence = process.Token;
                channel.Reply.Signal();
                channel.Wake.Wait();
            }
        }
        catch (Exception)
        {
            channel.Status = 9;
        }
        finally
        {
            inbox?.Queue.Clear();
            channel.Work = null;
            if (attached)
            {
                uint status = SchedulerManager.UnbindDiagnosticRoot();
                if (status != 1 && status != 7)
                {
                    channel.Status = status;
                }
            }

            channel.Reply.Signal();
        }
    }

    private static uint Shutdown(ProcessRecord process)
    {
        process.RequestStop();
        SchedulerManager.StopProcess(process);
        if (process.Workers is Channel[] workers)
        {
            foreach (Channel worker in workers)
            {
                worker.Wake.Signal();
            }
        }

        return process.Closed.Wait(5000u) ? 1u : 11u;
    }

    internal static uint ControlWorkers(ulong pid, bool stop)
    {
        ProcessRecord? process = SchedulerManager.FindProcess(pid);
        if (process == null || process.Workers is not Channel[] workers || process.Data == null)
        {
            return 22;
        }

        if (!process.TryAcquire())
        {
            return 21;
        }

        try
        {
            if (process.StopRequested)
            {
                return 22;
            }

            if (stop)
            {
                return Shutdown(process);
            }

            process.Token++;
            process.Data.WriteWord(1, process.Token);
            foreach (Channel worker in workers)
            {
                worker.Wake.Signal();
            }

            foreach (Channel worker in workers)
            {
                if (!worker.Reply.Wait(3000u) || worker.Status != 1 || worker.Sequence != process.Token)
                {
                    Shutdown(process);
                    return 23;
                }
            }

            return 1;
        }
        finally
        {
            process.Release();
        }
    }
}
