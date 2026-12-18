using System.Runtime;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

internal static unsafe class ModuleHelpers
{
    internal static nint OsModule { get; private set; }

    [RuntimeExport("RhpGetModuleSection")]
    internal static void* RhpGetModuleSection(TypeManagerHandle* module, ReadyToRunSectionType sectionId, int* length)
    {
        return ModuleMetadata.GetModuleSection(module, sectionId, length);
    }

    [RuntimeExport("RhpRegisterOsModule")]
    internal static nint RhpRegisterOsModule(nint osModule)
    {
        NativeAotModuleHost.WriteString("[ModuleHelpers] - RhpRegisterOsModule called for OS Module 0x");
        NativeAotModuleHost.WriteHex((nuint)osModule);
        NativeAotModuleHost.WriteString("\n");
        //TODO: Should be saved on an array or some other struct.
        OsModule = osModule;
        return osModule;
    }

    [RuntimeExport("RhpCreateTypeManager")]
    internal static unsafe TypeManagerHandle RhpCreateTypeManager(IntPtr osModule, ReadyToRunHeader* moduleHeader, void** pClasslibFunctions, uint nClasslibFunctions)
    {
        return ModuleMetadata.InitializeManager(NativeAotModuleHost.AllocateTypeManager(), osModule,
            moduleHeader, pClasslibFunctions, nClasslibFunctions);
    }
    [RuntimeExport("RhpGetClasslibFunctionFromCodeAddress")]
    internal static unsafe void* RhpGetClasslibFunctionFromCodeAddress(IntPtr address, ClassLibFunctionId id)
    {
        // Cosmos links the managed modules into one kernel image and gives
        // them a common OS handle. Runtime exception dispatch needs the
        // module's classlib callbacks, not an unconditional null pointer.
        // A null code address, or a call before module initialisation, has no
        // owner and must not be dereferenced.
        if (address == IntPtr.Zero || ManagedModule.ModuleCount == 0)
        {
            return null;
        }

        nint image = NativeAotModuleHost.ResolveOwningOsModule(address, OsModule);
        return ModuleMetadata.FindClasslibFunction(ManagedModule.Modules, ManagedModule.ModuleCount, image, id);
    }

    [RuntimeExport("RhpGetClasslibFunctionFromEEType")]
    internal static unsafe void* RhpGetClasslibFunctionFromEEType(MethodTable* pEEType, ClassLibFunctionId id)
    {
        return pEEType->TypeManager.AsTypeManager()->GetClassLibFunction(id);
    }

    [RuntimeExport("RhGetOSModuleFromPointer")]
    internal static IntPtr RhGetOSModuleFromPointer(IntPtr ptr)
    {
        // A null pointer has no containing image. The non-null addresses
        // belong to Cosmos's one linked kernel image (until module loading
        // supplies separate executable address ranges).
        return NativeAotModuleHost.ResolveOwningOsModule(ptr, OsModule);
    }

    [RuntimeExport("RhFindBlob")]
    internal static unsafe bool RhFindBlob(TypeManagerHandle* typeManagerHandle, uint blobId, byte** ppbBlob, uint* pcbBlob)
    {
        return ModuleMetadata.FindBlob(typeManagerHandle, blobId, ppbBlob, pcbBlob);
    }

    internal static TypeManagerHandle[] CreateTypeManagers(IntPtr osModule, Span<nint> pModuleHeaders, void** pClasslibFunctions, uint nClasslibFunctions)
    {
        // Keep the original registered OS image convention of this overload.
        _ = osModule;
        return ModuleMetadata.CreateTypeManagers(OsModule, pModuleHeaders, pClasslibFunctions,
            nClasslibFunctions, &RhpCreateTypeManager, &TraceDehydratedModule);
    }

    private static void TraceDehydratedModule(int moduleIndex, TypeManagerHandle handle)
    {
        if (handle.AsTypeManager()->GetModuleSection(ReadyToRunSectionType.DehydratedData, out _) != IntPtr.Zero)
        {
            NativeAotModuleHost.WriteString("[ManagedModule] - Dehydrated Data found for module ");
            NativeAotModuleHost.WriteNumber(moduleIndex);
            NativeAotModuleHost.WriteString("\n");
        }
    }

    internal static TypeManagerHandle[] CreateTypeManagers(IntPtr osModule, ReadyToRunHeader** pModuleHeaders, int count, void** pClasslibFunctions, uint nClasslibFunctions)
    {
        return ModuleMetadata.CreateTypeManagers(osModule, new ReadOnlySpan<nint>(pModuleHeaders, count),
            pClasslibFunctions, nClasslibFunctions, &RhpCreateTypeManager, null);
    }
}
