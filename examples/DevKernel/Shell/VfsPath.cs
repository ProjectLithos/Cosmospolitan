using Cosmospolitan.Shell;

namespace DevKernel.Shell;

/// <summary>Compatibility facade for the common Shell path operations.</summary>
internal static class VfsPath
{
    public const string Root = ShellPath.Root;
    public const char Separator = ShellPath.Separator;
    public static string Resolve(string cwd, string path) => ShellPath.Resolve(cwd, path);
    public static string Display(string path) => ShellPath.Display(path);
    public static string Normalize(string path) => ShellPath.Normalize(path);
    public static (string parent, string leaf) Split(string fullPath) => ShellPath.Split(fullPath);
}
