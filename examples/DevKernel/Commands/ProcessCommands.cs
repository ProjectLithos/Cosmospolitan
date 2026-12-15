using System;
using Cosmos.Kernel.System.Diagnostics;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static class ProcessCommands
{
    internal static void Register(CommandShell shell)
    {
        IpcCommands.Register(shell);
        shell.Register("Processes",
            new ShellCommand
            {
                Name = "ps",
                Usage = "ps",
                Description = "List registered processes with page and CPU usage",
                MinArgs = 0,
                MaxArgs = 0,
                Execute = static (context, args) => List(0),
            },
            new ShellCommand
            {
                Name = "procinfo",
                Usage = "procinfo <pid>",
                Description = "Show member threads and their CPUs for a process",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Details(args),
            },
            new ShellCommand
            {
                Name = "procstats",
                Usage = "procstats",
                Description = "Show current, peak and completed process counts",
                MinArgs = 0,
                MaxArgs = 0,
                Execute = static (context, args) => Stats(),
            },
            new ShellCommand
            {
                Name = "procstart",
                Usage = "procstart <threads>",
                Description = "Start an event-driven diagnostic process (admin)",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Start(context, args),
            },
            new ShellCommand
            {
                Name = "procping",
                Usage = "procping <pid>",
                Description = "Verify a new shared value on every worker (admin)",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Control(context, args, false),
            },
            new ShellCommand
            {
                Name = "procstop",
                Usage = "procstop <pid>",
                Description = "Stop a worker process and reclaim its pages (admin)",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Control(context, args, true),
            });
    }

    private static void Stats()
    {
        MemoryDiagnostics.RegistryTotals(out int current, out int peak, out int members,
            out int peakMembers, out ulong completed);
        Terminal.Header("Process registry");
        Terminal.InfoLine("Processes now / peak", current + " / " + peak);
        Terminal.InfoLine("Members now / peak", members + " / " + peakMembers);
        Terminal.InfoLine("Completed", completed.ToString());
        Terminal.InfoLine("Scheduler threads", SchedulerDiagnostics.ThreadCount.ToString());
        Terminal.InfoLine("Allocated slots", MemoryDiagnostics.ProcessCapacity.ToString());
    }

    private static void Details(CommandArgs args)
    {
        if (!args.TryGetULong(0, out ulong pid) || pid == 0)
        {
            args.PrintUsage();
            return;
        }

        List(pid);
    }

    private static void List(ulong filter)
    {
        int limit = MemoryDiagnostics.ProcessCapacity;
        bool found = false;
        for (int i = 0; i < limit; i++)
        {
            if (!MemoryDiagnostics.ProcessSnapshot(i, out ulong pid, out int count, out ulong pages,
                out ulong runtime, out bool stopping) || (filter != 0 && filter != pid))
            {
                continue;
            }

            if (!found)
            {
                Terminal.Header("PID         State       Threads   Pages   Owned KiB   CPU ms");
            }

            found = true;
            Console.WriteLine(pid.ToString().PadRight(12) + (stopping ? "Stopping" : "Live").PadRight(12) +
                count.ToString().PadRight(10) + pages.ToString().PadRight(8) +
                (pages * MemoryDiagnostics.PageSizeBytes / 1024).ToString().PadRight(13) + (runtime / 1000000));
            if (filter != 0)
            {
                Terminal.Header("Thread      CPU     Root        Resumes    CPU us");
                for (int j = 0; j < limit; j++)
                {
                    if (MemoryDiagnostics.MemberSnapshot(pid, j, out uint tid, out uint cpu, out ulong ns,
                        out uint resumes, out bool active))
                    {
                        Console.WriteLine(tid.ToString().PadRight(12) + cpu.ToString().PadRight(8) +
                            (active ? "Loaded" : "Inactive").PadRight(12) + resumes.ToString().PadRight(11) +
                            (ns / 1000));
                    }
                }

                return;
            }
        }

        if (!found)
        {
            Terminal.Info(filter == 0 ? "No registered processes. Use procstart <threads>." : "No such process.");
        }
    }

    private static bool Allowed(ShellContext context)
    {
        if (context.IsAdministrator)
        {
            return true;
        }

        Terminal.Error("Process control requires the local administrator console.");
        return false;
    }

    private static void Start(ShellContext context, CommandArgs args)
    {
        if (!Allowed(context))
        {
            return;
        }

        if (!args.TryGetInt(0, out int count) || count < 1)
        {
            args.PrintUsage();
            return;
        }

        uint status = MemoryDiagnostics.StartWorkers(count, out ulong pid);
        if (status == 1)
        {
            Terminal.Success("Started PID " + pid + " with " + count + " workers.");
            return;
        }

        Report(status);
    }

    private static void Control(ShellContext context, CommandArgs args, bool stop)
    {
        if (!Allowed(context))
        {
            return;
        }

        if (!args.TryGetULong(0, out ulong pid) || pid == 0)
        {
            args.PrintUsage();
            return;
        }

        uint status = stop ? MemoryDiagnostics.StopWorkers(pid) : MemoryDiagnostics.PingWorkers(pid);
        if (status == 1)
        {
            Terminal.Success("PID " + pid + (stop ? " stopped and pages reclaimed." : " verified by all workers."));
            return;
        }

        Report(status);
    }

    private static void Report(uint status)
    {
        Terminal.Error(status switch
        {
            2 => "This CPU paging mode is unsupported.",
            3 => "Unable to allocate or validate process pages.",
            4 => "The scratch address is occupied.",
            5 => "Shared mapping verification failed.",
            6 => "No free root slot or eligible scheduler thread.",
            11 => "The operation timed out. Check ps before retrying.",
            20 => "Unable to represent the requested worker set or allocate a PID.",
            21 => "Another operation is in progress.",
            22 => "No controllable worker process for that PID.",
            23 => "A worker failed verification. Shutdown requested.",
            _ => "Process operation failed with status " + status,
        });
    }
}
