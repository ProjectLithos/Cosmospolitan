using Cosmospolitan.Shell;

namespace DevKernel.Shell;

/// <summary>Compatibility facade: parsing is owned by the common Shell.</summary>
internal readonly struct CommandArgs
{
    private readonly ShellArguments _arguments;
    public CommandArgs(ShellCommand command, string line, string[] tokens)
    {
        Command = command;
        _arguments = new ShellArguments(line, tokens);
    }
    public ShellCommand Command { get; }
    public int Count => _arguments.Count;
    public string CommandToken => _arguments.CommandToken;
    public string RawTail => _arguments.RawTail;
    public string this[int index] => _arguments[index];
    public string GetOrDefault(int index, string fallback) => _arguments.GetOrDefault(index, fallback);
    public string Join(int startIndex) => _arguments.Join(startIndex);
    public bool TryGetInt(int index, out int value) => _arguments.TryGetInt(index, out value);
    public bool TryGetUInt(int index, out uint value) => _arguments.TryGetUInt(index, out value);
    public bool TryGetULong(int index, out ulong value) => _arguments.TryGetULong(index, out value);
    public bool TryGetHexByte(int index, out byte value) => _arguments.TryGetHexByte(index, out value);
    public string GetLower(int index) => _arguments.GetLower(index);
    public void PrintUsage() => CommandShell.PrintUsage(Command);
}
