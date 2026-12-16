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
Console.WriteLine("CABI managed layout checks: PASS");
