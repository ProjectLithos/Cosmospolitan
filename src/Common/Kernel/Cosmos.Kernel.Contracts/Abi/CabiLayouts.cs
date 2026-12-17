using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Contracts.Abi;

/// <summary>ABI discovery record; explicit offsets are independent of managed object layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct CabiInfo
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public ushort Major;
    [FieldOffset(6)] public ushort Minor;
    [FieldOffset(8)] public uint Architecture;
    [FieldOffset(12)] public uint PageShift;
    [FieldOffset(16)] public ulong Features;
    [FieldOffset(24)] public ulong UserMin;
    [FieldOffset(32)] public ulong UserEnd;
}

/// <summary>Read-only application startup data. Addresses are user virtual addresses.</summary>
[StructLayout(LayoutKind.Explicit, Size = 80)]
public struct CabiStartupInfo
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public ushort Major;
    [FieldOffset(6)] public ushort Minor;
    [FieldOffset(8)] public uint Argc;
    [FieldOffset(12)] public uint Envc;
    [FieldOffset(16)] public ulong Argv;
    [FieldOffset(24)] public ulong Envp;
    [FieldOffset(32)] public ulong StdinHandle;
    [FieldOffset(40)] public ulong StdoutHandle;
    [FieldOffset(48)] public ulong StderrHandle;
    [FieldOffset(56)] public ulong ParentEndpoint;
    [FieldOffset(64)] public ulong PageSize;
    [FieldOffset(72)] public ulong Reserved;
}

/// <summary>RGB console style (reserved flags must be zero).</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct CabiConsoleStyle
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public uint Foreground;
    [FieldOffset(8)] public uint Background;
    [FieldOffset(12)] public uint Flags;
}

/// <summary>ELF CABI note descriptor; not an authorization grant.</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct CabiElfNote
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public ushort Major;
    [FieldOffset(6)] public ushort Minor;
    [FieldOffset(8)] public ulong RequiredFeatures;
    [FieldOffset(16)] public uint RuntimeProfile;
    [FieldOffset(20)] public uint Flags;
}

/// <summary>Draft command-spawn packet header followed by packed UTF-8 arguments.</summary>
[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct CabiSpawnHeader
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public uint Argc;
    [FieldOffset(8)] public uint Flags;
    [FieldOffset(12)] public uint Reserved;
    [FieldOffset(16)] public ulong StdinHandle;
    [FieldOffset(24)] public ulong StdoutHandle;
    [FieldOffset(32)] public ulong StderrHandle;
}

/// <summary>Draft stable process termination result, independent of kernel objects.</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct CabiWaitResult
{
    [FieldOffset(0)] public uint Size;
    [FieldOffset(4)] public uint Kind;
    [FieldOffset(8)] public int ExitCode;
    [FieldOffset(12)] public uint Reserved;
}
