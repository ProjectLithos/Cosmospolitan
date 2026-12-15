using System.Runtime.InteropServices;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_ring113")]
    [SuppressGCTransition]
    internal static partial uint RunRingProbe(ulong physical, uint cpu);
}
