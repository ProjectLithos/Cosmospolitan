// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Collections.Generic;

namespace Cosmospolitan.Shell;

// Lexical path operations only; the service adapter enforces access policy.
internal static class ShellPath
{
    public const string Root = "/";
    public const char Separator = '/';
    public static string Resolve(string cwd, string path)
    {
        if (path.StartsWith("Users:", StringComparison.OrdinalIgnoreCase))
        {
            string suffix = path.Substring("Users:".Length).Replace('\\', '/');
            return "/Users" + (suffix.Length == 0 ? "" : suffix[0] == '/' ? suffix : "/" + suffix);
        }
        if (path.Length > 0 && path[0] == Separator) { return path; }
        return cwd == Root ? Root + path : cwd + Separator + path;
    }
    public static string Display(string path)
    {
        if (path == "/Users") { return "Users:"; }
        return path.StartsWith("/Users/", StringComparison.Ordinal) ? "Users:" + path.Substring("/Users".Length) : path;
    }
    public static string Normalize(string path)
    {
        string[] parts = path.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        List<string> stack = new();
        foreach (string part in parts)
        {
            if (part == ".") { continue; }
            if (part == "..")
            {
                if (stack.Count > 0) { stack.RemoveAt(stack.Count - 1); }
                continue;
            }
            stack.Add(part);
        }
        return stack.Count == 0 ? Root : Root + string.Join(Separator, stack);
    }
    public static (string parent, string leaf) Split(string fullPath)
    {
        int slash = fullPath.LastIndexOf(Separator);
        return slash <= 0 ? (Root, fullPath.TrimStart(Separator)) : (fullPath.Substring(0, slash), fullPath.Substring(slash + 1));
    }
}

internal sealed class ShellSessionState
{
    public string Prompt { get; set; } = "cosmos";
    public string Cwd { get; set; } = ShellPath.Root;
    public bool ExitRequested { get; set; }
}
