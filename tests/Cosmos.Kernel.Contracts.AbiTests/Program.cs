using System;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Contracts.Abi;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
Check(Marshal.SizeOf<CabiInfo>() == 40, "AbiInfo size");
Check(Marshal.SizeOf<CabiStartupInfo>() == 80, "StartupInfo size");
Check(Marshal.SizeOf<CabiConsoleStyle>() == 16, "ConsoleStyle size");
Check(Marshal.SizeOf<CabiElfNote>() == 24, "ELF note size");
Check(Marshal.OffsetOf<CabiInfo>(nameof(CabiInfo.Features)).ToInt32() == 16, "Feature offset");
Check(Marshal.OffsetOf<CabiStartupInfo>(nameof(CabiStartupInfo.ParentEndpoint)).ToInt32() == 56, "Parent offset");
Check(Marshal.OffsetOf<CabiStartupInfo>(nameof(CabiStartupInfo.Reserved)).ToInt32() == 72, "Reserved offset");
Check(CabiNumbers.CallAbiQuery == 0 && CabiNumbers.CallConsoleWrite == 0x300, "Call numbers");
Check(CabiNumbers.StatusInvalidAddress == -9, "Status number");
Check(Marshal.SizeOf<CabiSpawnHeader>() == 40, "Spawn header size");
Check(Marshal.SizeOf<CabiWaitResult>() == 16, "Wait result size");
Check(Marshal.OffsetOf<CabiSpawnHeader>(nameof(CabiSpawnHeader.StdinHandle)).ToInt32() == 16, "Spawn handle offset");
Check(Marshal.OffsetOf<CabiWaitResult>(nameof(CabiWaitResult.ExitCode)).ToInt32() == 8, "Exit code offset");
Check(CabiNumbers.FeatureConsoleRead == (1UL << 9), "Console read feature bit");
Console.WriteLine("CABI managed layout checks: PASS");
