using System;
using Cosmospolitan.Runtime.Shared;

internal static unsafe class Program
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Layout()
    {
        Require(RuntimeObjectLayout.TrySize(24, 0, 0, false, out uint size) && size == 24, "fixed object");
        Require(RuntimeObjectLayout.TrySize(24, 8, 4, true, out size) && size == 56, "array");
        Require(RuntimeObjectLayout.TrySize(24, 2, 0, true, out size) && size == 24, "empty string");
        Require(!RuntimeObjectLayout.TrySize(24, 8, uint.MaxValue, true, out size) && size == 0, "negative/truncated count");
        Require(!RuntimeObjectLayout.TrySize(24, 8, 0x20000000, true, out size) && size == 0, "32-bit multiply overflow");
        Require(!RuntimeObjectLayout.TrySize(24, 8, 0x10000000, true, out size), "signed size overflow");
        Require(!RuntimeObjectLayout.TrySize(8, 1, 0, true, out size), "short array header");
        Require(!RuntimeObjectLayout.TrySize(24, 0, 1, true, out size), "zero component size");
    }

    private static int Main()
    {
        Layout();
        CollectorTests.Run();
        ModuleTests.Run();
        TypeManagerReuseTests.Run();
        GCGeometryReuseTests.Run();
        NativeRuntimeTelemetryTests.Run();
        UnwindReuseTests.Run();
        NativeAotReuseTests.Run();
        Console.WriteLine("Shared NativeAOT runtime tests passed.");
        return 0;
    }
}
