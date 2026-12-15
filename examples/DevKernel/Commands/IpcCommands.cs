using System;
using System.Text;
using Cosmos.Kernel.System.Diagnostics;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static class IpcCommands
{
    internal static void Register(CommandShell shell)
    {
        shell.Register("Process messaging",
            new ShellCommand
            {
                Name = "ipcsend",
                Usage = "ipcsend <from> <to> <text>",
                Description = "Queue UTF-8 text for a worker process",
                MinArgs = 3,
                MaxArgs = ShellCommand.UnlimitedArgs,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Write(args, false, false);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipcpeek",
                Usage = "ipcpeek <pid>",
                Description = "Inspect the oldest message without consuming it",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Read(args, true);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipcrecv",
                Usage = "ipcrecv <pid>",
                Description = "Receive the oldest queued message",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Read(args, false);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipcreply",
                Usage = "ipcreply <pid> <text>",
                Description = "Reply to the last request received by this PID",
                MinArgs = 2,
                MaxArgs = ShellCommand.UnlimitedArgs,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Write(args, true, false);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipccall",
                Usage = "ipccall <from> <to> <text>",
                Description = "Request and verify a direct echo",
                MinArgs = 3,
                MaxArgs = ShellCommand.UnlimitedArgs,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Write(args, false, true);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipcstat",
                Usage = "ipcstat <pid>",
                Description = "Show mailbox depth, bytes, deliveries and calls",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Stats(args);
                    }
                },
            },
            new ShellCommand
            {
                Name = "ipcclear",
                Usage = "ipcclear <pid> confirm",
                Description = "Discard queued messages and pending reply information",
                MinArgs = 2,
                MaxArgs = 2,
                Execute = static (context, args) =>
                {
                    if (Allowed(context))
                    {
                        Clear(args);
                    }
                },
            });
    }

    private static bool Allowed(ShellContext context)
    {
        if (context.IsAdministrator)
        {
            return true;
        }

        Terminal.Error("Worker messaging requires the local administrator console.");
        return false;
    }

    private static bool Check(uint status)
    {
        if (status == 1)
        {
            return true;
        }

        Terminal.Error(status switch
        {
            11 => "Worker timeout. Delivery is uncertain. Check ps and ipcstat before retrying.",
            21 => "The worker is busy. Retry after the current operation completes.",
            22 => "No live worker for that PID.",
            30 => "The inbox is empty.",
            31 => "The inbox changed. Retry the read.",
            32 => "No unanswered request. Receive a message first.",
            33 => "IPC frame or reply verification failed.",
            34 => "Insufficient storage for this message.",
            _ => "IPC status " + status,
        });
        return false;
    }

    private static void Write(CommandArgs args, bool reply, bool call)
    {
        ulong target = 0;
        if (!args.TryGetULong(0, out ulong source) || source == 0 ||
            (!reply && (!args.TryGetULong(1, out target) || target == 0)))
        {
            args.PrintUsage();
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(args.Join(reply ? 1 : 2));
        uint status;
        ulong id;
        string action;
        if (reply)
        {
            status = MemoryDiagnostics.IpcReply(source, bytes, out id);
            action = "Reply queued";
        }
        else if (call)
        {
            status = MemoryDiagnostics.IpcCall(source, target, bytes, out id);
            action = "Echo verified";
        }
        else
        {
            status = MemoryDiagnostics.IpcSend(source, target, bytes, out id);
            action = "Message queued";
        }

        if (Check(status))
        {
            Terminal.Success(action + "  ID " + id + "  Bytes " + bytes.Length);
        }
    }

    private static void Read(CommandArgs args, bool peek)
    {
        if (!args.TryGetULong(0, out ulong pid) || pid == 0)
        {
            args.PrintUsage();
            return;
        }

        if (!Check(MemoryDiagnostics.IpcRead(pid, true, Span<byte>.Empty, out int size, out ulong sender,
            out ulong id, out bool reply)))
        {
            return;
        }

        byte[] data = peek ? Array.Empty<byte>() : new byte[size];
        if (!peek && !Check(MemoryDiagnostics.IpcRead(pid, false, data, out size, out sender, out id, out reply)))
        {
            return;
        }

        Terminal.Info((reply ? "Reply" : "Message") + "  From PID " + sender + "  ID " + id + "  Bytes " + size);
        if (!peek)
        {
            Console.WriteLine(Encoding.UTF8.GetString(data, 0, size));
        }
    }

    private static void Stats(CommandArgs args)
    {
        if (!args.TryGetULong(0, out ulong pid) || pid == 0)
        {
            args.PrintUsage();
            return;
        }

        if (Check(MemoryDiagnostics.IpcStats(pid, out int count, out ulong bytes, out ulong sent,
            out ulong delivered, out ulong calls)))
        {
            Terminal.Header("IPC for PID " + pid);
            Terminal.InfoLine("Queued messages", count.ToString());
            Terminal.InfoLine("Pending bytes", bytes.ToString());
            Terminal.InfoLine("Sent", sent.ToString());
            Terminal.InfoLine("Received", delivered.ToString());
            Terminal.InfoLine("Verified calls", calls.ToString());
        }
    }

    private static void Clear(CommandArgs args)
    {
        if (!args.TryGetULong(0, out ulong pid) || pid == 0 || args[1] != "confirm")
        {
            args.PrintUsage();
            return;
        }

        if (Check(MemoryDiagnostics.IpcClear(pid, out int discarded)))
        {
            Terminal.Success("Discarded " + discarded + " messages. Reply information cleared.");
        }
    }
}
