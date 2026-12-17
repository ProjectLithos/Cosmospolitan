using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Input.Layouts;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>
/// Keyboard commands: showing and switching the layout the shell reads
/// keys through, and inspecting a scheduled input waiter.
/// </summary>
internal static class KeyboardCommands
{
    /// <summary>Help section these commands are listed under.</summary>
    private const string Category = "Keyboard";

    /// <summary>Names accepted by <c>layout</c>, in the order <c>help</c> shows them.</summary>
    private const string LayoutNames = "us|fr|de|es|gb|tr|dvorak";

    /// <summary>Name of the layout the shell currently reads through; the manager boots with US.</summary>
    private static string s_current = "us";

    public static void Register(CommandShell shell)
    {
        shell.Register(
            Category,
            new ShellCommand
            {
                Name = "layout",
                Usage = $"layout [{LayoutNames}]",
                Description = "Show or switch the keyboard layout",
                MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (args.Count == 0)
                    {
                        Terminal.InfoLine("Layout", s_current);
                        return;
                    }

                    SwitchLayout(args.GetLower(0));
                },
            });
        shell.Register("Tests", new ShellCommand
        {
            Name = "kbdwait",
            Usage = "kbdwait <thread_id>",
            Description = "Inspect a console thread's scheduler state and accumulated CPU time",
            MinArgs = 1,
            MaxArgs = 1,
            Execute = static (context, args) =>
            {
                if (!args.TryGetUInt(0, out uint id) || id == 0)
                {
                    args.PrintUsage();
                    return;
                }

                InspectWaiter(id);
            },
        });
    }

    /// <summary>
    /// Take one registry snapshot, including blocked threads which are not
    /// present in the ready queue. No repeated checks or artificial delays.
    /// Use the primary loop ID from the boot serial log; run from tty2.
    /// </summary>
    private static void InspectWaiter(uint id)
    {
        for (int slot = 0; slot < SchedulerDiagnostics.ThreadSlotCount; slot++)
        {
            if (!SchedulerDiagnostics.TryGetThreadInSlot(slot, out KernelThreadInfo info) || info.Id != id)
            {
                continue;
            }

            string state = info.State switch
            {
                KernelThreadState.Created => "Created",
                KernelThreadState.Ready => "Ready",
                KernelThreadState.Running => "Running",
                KernelThreadState.Blocked => "Blocked",
                KernelThreadState.Sleeping => "Sleeping",
                KernelThreadState.Dead => "Dead",
                _ => "Unknown",
            };
            Terminal.InfoLine("Thread", info.Id.ToString());
            Terminal.InfoLine("CPU", info.CpuId.ToString());
            Terminal.InfoLine("Idle thread", info.IsIdle ? "yes" : "no");
            Terminal.InfoLine("State", state);
            Terminal.InfoLine("CPU time (ns)", info.TotalRuntimeNs.ToString());
            return;
        }

        Terminal.Error("Thread not found.");
    }

    private static void SwitchLayout(string name)
    {
        KeyboardLayout? layout = name switch
        {
            "us" => new USStandardLayout(),
            "fr" => new FRStandardLayout(),
            "de" => new DEStandardLayout(),
            "es" => new ESStandardLayout(),
            "gb" => new GBStandardLayout(),
            "tr" => new TRStandardLayout(),
            "dvorak" => new USDvorakLayout(),
            _ => null,
        };

        if (layout is null)
        {
            Terminal.Error($"Unknown layout '{name}'. Expected one of: {LayoutNames}");
            return;
        }

        KeyboardManager.SetLayout(layout);
        s_current = name;
        Terminal.Success($"Keyboard layout set to {name}");
    }
}
