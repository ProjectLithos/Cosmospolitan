using System;
using System.IO;

namespace Cosmos.TestRunner.Engine;

internal static class HostLogs
{
    internal static string Resolve(string file)
    {
        string? root = Environment.GetEnvironmentVariable("COSMOS_LOG_DIR");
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
}
