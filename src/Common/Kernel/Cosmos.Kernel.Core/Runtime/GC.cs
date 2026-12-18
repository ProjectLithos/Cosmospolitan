using System.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

// The current kernel does not provide explicit native GC-reporting registrations.
// These ABI stubs are host obligations, not the shared collector's root protocol.
internal static unsafe partial class GC
{
    [RuntimeExport("RhRegisterForGCReporting")]
    internal static unsafe void RhRegisterForGCReporting(void* pRegistration)
    {

    }

    [RuntimeExport("RhUnregisterForGCReporting")]
    internal static unsafe void RhUnregisterForGCReporting(void* pRegistration)
    {

    }
}
