// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using Cosmos.Kernel.Core.Runtime;
using Cosmospolitan.Runtime.Shared;
using Internal.Runtime;

internal static unsafe class TypeManagerReuseTests
{
    // Test-owned native storage. The production host uses the existing kernel allocator.
    private static TypeManager* s_storage;
    private static int s_created;
    private static int s_notified;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Actual TypeManager: " + message);
        }
    }

    private static TypeManagerHandle Create(nint osModule, ReadyToRunHeader* header, void** functions, uint count)
    {
        int index = s_created++;
        Require(index < 2, "linker padding excluded");
        return ModuleMetadata.InitializeManager(s_storage + index, osModule, header, functions, count);
    }

    private static void OnCreated(int index, TypeManagerHandle handle)
    {
        Require(index == s_notified && handle.AsTypeManager() == s_storage + index, "startup callback order");
        s_notified++;
    }

    private static void BuildModule(byte* image)
    {
        ReadyToRunHeader* header = (ReadyToRunHeader*)image;
        *header = new ReadyToRunHeader
        {
            Signature = ReadyToRunHeaderConstants.Signature,
            MajorVersion = ReadyToRunHeaderConstants.CurrentMajorVersion,
            MinorVersion = ReadyToRunHeaderConstants.CurrentMinorVersion,
            Flags = 0,
            NumberOfSections = 5,
            EntrySize = (byte)sizeof(ModuleInfoRow),
            EntryType = RuntimeModuleLayout.EntryType
        };

        ModuleInfoRow* rows = (ModuleInfoRow*)(header + 1);
        rows[0] = Row(ReadyToRunSectionType.GCStaticRegion, image + 144, 8);
        rows[1] = Row(ReadyToRunSectionType.ThreadStaticRegion, image + 152, 8);
        rows[2] = Row(ReadyToRunSectionType.TypeManagerIndirection, image + 160, sizeof(TypeManagerSlot));
        rows[3] = Row(ReadyToRunSectionType.EagerCctor, image + 176, 8);
        rows[4] = Row(ReadyToRunSectionType.ReadonlyBlobRegionStart, image + 184, 16);
        *(TypeManagerSlot*)(image + 160) = default;
    }

    private static ModuleInfoRow Row(ReadyToRunSectionType id, byte* start, int length) =>
        new() { SectionId = id, Flags = (int)ModuleInfoFlags.HasEndPointer, Start = (nint)start, End = (nint)(start + length) };

    internal static void Run()
    {
        Require(sizeof(ReadyToRunHeader) == 16 && sizeof(ModuleInfoRow) == 24 &&
            sizeof(TypeManager) == 44 && sizeof(TypeManagerSlot) == 16 && sizeof(TypeManagerHandle) == 8,
            "existing 64-bit ABI sizes");

        byte* raw = stackalloc byte[520];
        byte* image = (byte*)(((nuint)raw + 7u) & ~(nuint)7u);
        BuildModule(image);
        BuildModule(image + 256);
        TypeManager* managers = stackalloc TypeManager[2];
        void** functions = stackalloc void*[6];
        for (int i = 0; i < 6; i++)
        {
            functions[i] = null;
        }
        functions[5] = image + 240;
        nint* headers = stackalloc nint[5];
        headers[0] = 0;
        headers[1] = (nint)image;
        headers[2] = 0;
        headers[3] = (nint)(image + 256);
        headers[4] = 0;
        s_storage = managers;
        s_created = 0;
        s_notified = 0;
        TypeManagerHandle[] modules = ModuleMetadata.CreateTypeManagers(123, new ReadOnlySpan<nint>(headers, 5),
            functions, 6, &Create, &OnCreated);
        s_storage = null;
        Require(modules.Length == 2 && s_created == 2 && s_notified == 2, "actual startup ordering");
        for (int i = 0; i < modules.Length; i++)
        {
            byte* current = image + i * 256;
            TypeManager* manager = modules[i].AsTypeManager();
            Require(manager == managers + i && manager->OsHandle == 123 && manager->Header == (ReadyToRunHeader*)current,
                "real allocated manager");
            Require(manager->m_pStaticsGCDataSection == (nint)(current + 144) &&
                manager->m_pThreadStaticsDataSection == (nint)(current + 152), "real static metadata cache");
            ModuleMetadata.BindManagerSlot(modules[i], i);
            TypeManagerSlot* slot = (TypeManagerSlot*)(current + 160);
            Require(slot->ModuleIndex == i && slot->TypeManager.AsTypeManager() == manager, "actual TypeManager indirection");
            TypeManagerHandle handle = modules[i];
            int length = -1;
            Require(ModuleMetadata.GetModuleSection(&handle, ReadyToRunSectionType.EagerCctor, &length) == current + 176 &&
                length == 8, "section lookup");
            byte* blob = null;
            uint bytes = 0;
            Require(ModuleMetadata.FindBlob(&handle, 0, &blob, &bytes) && blob == current + 184 && bytes == 16, "actual blob lookup");
            Require(!ModuleMetadata.FindBlob(&handle, 1, &blob, &bytes) && blob == null && bytes == 0, "missing blob");
        }

        Require(ModuleMetadata.FindClasslibFunction(modules, 2, 123, ClassLibFunctionId.GetSystemArrayEEType) == image + 240,
            "classlib function callback");
        Require(ModuleMetadata.FindClasslibFunction(modules, 2, 456, ClassLibFunctionId.GetSystemArrayEEType) == null &&
            ModuleMetadata.FindClasslibFunction(modules, 2, 123, ClassLibFunctionId.FailFast) == null &&
            ModuleMetadata.FindClasslibFunction(modules, 2, 123, (ClassLibFunctionId)100) == null,
            "unowned, missing and out-of-range callback");

        *(nuint*)(image + 216) = (nuint)(image + 240);
        *(int*)(image + 224) = -8;
        Require(ModuleMetadata.ReadPointer(image + 216, false) == image + 240 &&
            ModuleMetadata.ReadPointer(image + 224, true) == image + 216 &&
            ModuleMetadata.PointerSize(true) == 4 && ModuleMetadata.PointerSize(false) == 8,
            "existing relative and absolute compiler slots");
        Console.WriteLine("Original NativeAOT TypeManager registration, section and classlib tests passed.");
    }
}
