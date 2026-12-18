// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using Cosmospolitan.Runtime.Shared;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>
/// Shared startup operations on the existing NativeAOT TypeManager structures.
/// Inputs are trusted compiler metadata; the host owns allocation and executable image lifetime.
/// </summary>
internal static unsafe class ModuleMetadata
{
    internal static TypeManagerHandle InitializeManager(TypeManager* storage, nint osModule,
        ReadyToRunHeader* header, void** classlibFunctions, uint functionCount)
    {
        *storage = new TypeManager(osModule, header, classlibFunctions, functionCount);
        return new TypeManagerHandle(storage);
    }

    internal static void BindManagerSlot(TypeManagerHandle handle, int moduleIndex)
    {
        TypeManagerSlot* section = (TypeManagerSlot*)handle.AsTypeManager()->GetModuleSection(
            ReadyToRunSectionType.TypeManagerIndirection, out _);
        section->TypeManager = handle;
        section->ModuleIndex = moduleIndex;
    }

    internal static void* ReadPointer(void* slot, bool relative) =>
        relative ? RuntimeModuleLayout.ReadRelative32Trusted(slot) : *(void**)slot;

    internal static int PointerSize(bool relative) => relative ? sizeof(int) : sizeof(nint);

    internal static void* GetModuleSection(TypeManagerHandle* module, ReadyToRunSectionType id, int* length)
    {
        nint section = module->AsTypeManager()->GetModuleSection(id, out int len);
        *length = len;
        return (void*)section;
    }

    internal static bool FindBlob(TypeManagerHandle* module, uint blobId, byte** blob, uint* bytes)
    {
        ReadyToRunSectionType id = (ReadyToRunSectionType)((uint)ReadyToRunSectionType.ReadonlyBlobRegionStart + blobId);
        nint address = module->AsTypeManager()->GetModuleSection(id, out int length);
        *blob = (byte*)address;
        *bytes = (uint)length;
        return address != 0;
    }

    internal static void* FindClasslibFunction(TypeManagerHandle[] modules, int count, nint osModule,
        ClassLibFunctionId id)
    {
        for (int i = 0; i < count; i++)
        {
            TypeManager* manager = modules[i].AsTypeManager();
            if (manager != null && manager->OsHandle == osModule)
            {
                return manager->GetClassLibFunction(id);
            }
        }

        return null;
    }

    /// <summary>
    /// Original module-list startup policy: skip linker null padding, create TypeManagers into
    /// temporary stack storage, and allocate the managed array only after all managers exist.
    /// The caller supplies the real unmanaged allocator and optional dehydration diagnostic.
    /// </summary>
    internal static TypeManagerHandle[] CreateTypeManagers(nint osModule, ReadOnlySpan<nint> headers,
        void** classlibFunctions, uint functionCount,
        delegate*<nint, ReadyToRunHeader*, void**, uint, TypeManagerHandle> createManager,
        delegate*<int, TypeManagerHandle, void> onCreated)
    {
        int count = 0;
        for (int i = 0; i < headers.Length; i++)
        {
            if (headers[i] != 0)
            {
                count++;
            }
        }

        TypeManagerHandle* handles = stackalloc TypeManagerHandle[count];
        int index = 0;
        for (int i = 0; i < headers.Length; i++)
        {
            if (headers[i] != 0)
            {
                TypeManagerHandle handle = createManager(osModule, (ReadyToRunHeader*)headers[i],
                    classlibFunctions, functionCount);
                if (onCreated != null)
                {
                    onCreated(index, handle);
                }

                handles[index++] = handle;
            }
        }

        TypeManagerHandle[] modules = new TypeManagerHandle[count];
        for (int i = 0; i < count; i++)
        {
            modules[i] = handles[i];
        }

        return modules;
    }
}
