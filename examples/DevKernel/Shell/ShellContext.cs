using Cosmospolitan.Shell;
using DevKernel.Network;

namespace DevKernel.Shell;

/// <summary>Kernel-owned services and authority bound to shared per-session Shell state.</summary>
internal sealed class ShellContext
{
    internal ShellSessionState State { get; } = new();
    public ShellContext(CommandShell shell, NetworkSession network, bool trustedLocalAdministrator = false)
    {
        Shell = shell;
        Network = network;
        IsAdministrator = trustedLocalAdministrator;
    }

    // Only the trusted primary DevKernel console is granted this authority.
    // Sibling and remote sessions remain unprivileged.
    public bool IsAdministrator { get; }
    public CommandShell Shell { get; }
    public NetworkSession Network { get; }
    public bool ExitRequested { get => State.ExitRequested; set => State.ExitRequested = value; }
    public string Prompt { get => State.Prompt; set => State.Prompt = value; }
    public string Cwd { get => State.Cwd; set => State.Cwd = value; }
    public ShellContext CreateSibling() => new(Shell, Network);
    public string Resolve(string path) => VfsPath.Resolve(Cwd, path);
    public string ResolveNormalized(string path) => VfsPath.Normalize(VfsPath.Resolve(Cwd, path));
}
