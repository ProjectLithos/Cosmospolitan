using System.Runtime.InteropServices;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>Kernel linker module list binding for the shared managed initialization implementation.</summary>
internal static unsafe partial class ManagedModule
{
    [LibraryImport("*", EntryPoint = "GetModules")]
    [SuppressGCTransition]
    internal static unsafe partial uint GetModules(out ReadyToRunHeader* modules);
}
