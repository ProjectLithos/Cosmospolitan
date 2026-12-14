using System.Runtime.CompilerServices;

namespace Cosmos.Patcher.Logging;

public sealed class ConsoleBuildLogger : IBuildLogger
{
    public void Info(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[{caller}] {message}");
    public void Warn(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[WARN] [{caller}] {message}");
    public void Error(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[ERROR] [{caller}] {message}");
    public void Error(Exception exception, [CallerMemberName] string caller = "") => Console.WriteLine($"[ERROR] [{caller}] {exception}");
    // Build-time IL dumps can span hundreds of thousands of lines. They are
    // useful for a diagnostic review, but should never flood the build console.
    // Each patcher process writes its own file to avoid interleaved writes from
    // parallel MSBuild tasks. Write directly to the repository Logs directory.
    private static readonly object DebugSync = new();
    private static StreamWriter? DebugWriter;

    public void Debug(string message, [CallerMemberName] string caller = "")
    {
        lock (DebugSync)
        {
            DebugWriter ??= OpenDebugWriter();
            DebugWriter.WriteLine($"[DEBUG] [{caller}] {message}");
        }
    }

    private static string Resolve(string file)
    {
        string? root = Environment.GetEnvironmentVariable("COSMOS_PATCHER_DEBUG_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Environment.CurrentDirectory, "Logs");
            foreach (string origin in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            {
                DirectoryInfo? current = new DirectoryInfo(origin);
                while (current is not null && !File.Exists(Path.Combine(current.FullName, "cosmos.slnx")))
                {
                    current = current.Parent;
                }
                if (current is not null)
                {
                    root = Path.Combine(current.FullName, "Logs");
                    break;
                }
            }
        }
        Directory.CreateDirectory(root);
        return Path.Combine(root, Path.GetFileName(file));
    }

    private static StreamWriter OpenDebugWriter()
    {
        string logFile = Resolve($"Patcher-{Environment.ProcessId}.log");
        // AutoFlush preserves the trace if patching fails before normal exit.
        return new StreamWriter(
            new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.Read,
                bufferSize: 64 * 1024))
        {
            AutoFlush = true
        };
    }
}

