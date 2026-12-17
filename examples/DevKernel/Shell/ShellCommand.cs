using System;
using Cosmospolitan.Shell;

namespace DevKernel.Shell;

/// <summary>Existing kernel command metadata and handler binding.</summary>
internal sealed class ShellCommand : IShellCommand
{
    public const int UnlimitedArgs = int.MaxValue;
    public required string Name { get; init; }
    public required string Usage { get; init; }
    public required string Description { get; init; }
    public required Action<ShellContext, CommandArgs> Execute { get; init; }
    public string[] Aliases { get; init; } = Array.Empty<string>();
    public int MinArgs { get; init; }
    public int MaxArgs { get; init; }
    public string Category { get; internal set; } = string.Empty;
    public bool Matches(string token) => ShellCommandMatcher.Matches(this, token);
}
