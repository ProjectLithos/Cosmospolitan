namespace Cosmos.Kernel.System.Diagnostics;

public static partial class MemoryDiagnostics
{
    /// <summary>Run the fixed privilege and page-fault probe on each scheduler CPU.</summary>
    public static uint TestRingTransition() => OfflineAddressSpace.ProbeRing(out _, out _, out _);

    /// <summary>Report last CPU, completed CPU probes and the separate scheduler detach result.</summary>
    public static uint TestRingTransition(out uint cpu, out uint passed, out uint detach) =>
        OfflineAddressSpace.ProbeRing(out cpu, out passed, out detach);
}
