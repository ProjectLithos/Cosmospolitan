using System.Runtime.InteropServices;

namespace Cosmos.Kernel.System.Diagnostics;

internal static partial class RootSwitchProbe
{
    [LibraryImport("*", EntryPoint = "__cosmos_vm_roundtrip013")]
    [SuppressGCTransition]
    internal static partial uint RoundTrip(ulong first, ulong second, ulong a, ulong b);
}
