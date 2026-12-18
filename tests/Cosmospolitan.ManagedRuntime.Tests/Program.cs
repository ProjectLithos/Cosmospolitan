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

    private static void Arena()
    {
        byte* raw = stackalloc byte[160];
        byte* memory = (byte*)(((nuint)raw + 15u) & ~(nuint)15u);
        for (int i = 0; i < 128; i++)
        {
            memory[i] = 0xcc;
        }
        BootstrapObjectArena arena = default;
        Require(!arena.TryInitialize(memory + 1, 128), "unaligned arena");
        Require(arena.TryInitialize(memory, 128), "initialize");
        Require(!arena.TryInitialize(memory, 128), "reinitialize live arena");
        Require(arena.TryAllocate(0x1000, 24, 0, 0, false, out nint first), "allocate first");
        Require(arena.TryAllocate(0x2000, 24, 8, 4, true, out nint second), "allocate array");
        Require(second - first == 32 && arena.Used == 96 && arena.Available == 32, "alignment and disjoint allocations");
        Require(*(nuint*)first == 0x1000 && *(nuint*)second == 0x2000, "type pointers");
        Require(*(int*)((byte*)second + 8) == 4, "array length");
        for (int i = 12; i < 64; i++)
        {
            Require(((byte*)second)[i] == 0, "zeroed object contents");
        }
        Require(!arena.TryAllocate(0x3000, 24, 8, 4, true, out nint failed) && failed == 0 && arena.Used == 96, "exhaustion is atomic");
        Require(!arena.TryAllocate(0x3001, 24, 0, 0, false, out failed) && failed == 0, "invalid type pointer");
        arena.Release();
        for (int i = 0; i < 128; i++)
        {
            Require(memory[i] == 0, "release wipes storage");
        }
        Require(arena.Used == 0 && arena.Available == 0, "released arena");
        Require(!arena.TryAllocate(0x1000, 24, 0, 0, false, out failed), "no allocation after release");
    }

    private struct Stages : IRuntimeStages
    {
        public int FailStage;
        public int Started;
        public int Stopped;
        public int Ran;
        public int StopOrder;

        public long Start(RuntimeStage stage)
        {
            if ((int)stage == FailStage)
            {
                return -7;
            }
            Started++;
            return 0;
        }
        public void Stop(RuntimeStage stage)
        {
            Stopped++;
            StopOrder = StopOrder * 10 + (int)stage + 1;
        }
        public int RunApplication()
        {
            Ran++;
            return 42;
        }
    }

    private static void Lifecycle()
    {
        for (int stage = 0; stage < 4; stage++)
        {
            Stages host = new() { FailStage = stage };
            Require(RuntimeLifecycle.Run(ref host, out long status) == 125 && status == -7, "startup error");
            Require(host.Started == stage && host.Stopped == stage && host.Ran == 0, "unwind completed stages only");
            int order = 0;
            for (int i = stage; i > 0; i--)
            {
                order = order * 10 + i;
            }
            Require(host.StopOrder == order, "reverse order");
        }
        Stages success = new() { FailStage = -1 };
        Require(RuntimeLifecycle.Run(ref success, out long ok) == 42 && ok == 0, "application exit propagation");
        Require(success.Started == 4 && success.Stopped == 4 && success.Ran == 1 && success.StopOrder == 4321, "successful lifecycle");
    }

    private static int Main()
    {
        Layout();
        Arena();
        Lifecycle();
        CollectorTests.Run();
        ModuleTests.Run();
        MetadataThreadTests.Run();
        Console.WriteLine("Managed runtime foundation tests passed.");
        return 0;
    }
}
