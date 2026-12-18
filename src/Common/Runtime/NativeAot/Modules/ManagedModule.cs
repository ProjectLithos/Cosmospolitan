using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

#pragma warning disable CS8500 // This takes the address of, gets the size of, or declares a pointer to a managed type

/// <summary>
/// Handles the initialization of managed modules.
/// </summary>
// https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/readytorun-format.md

internal static unsafe partial class ManagedModule
{
    /// <summary>
    /// Table of logical modules.
    /// </summary>
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    internal static TypeManagerHandle[] s_modules;
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    internal static int s_moduleCount = 0;
    public static TypeManagerHandle[] Modules => s_modules;
    public static int ModuleCount => s_moduleCount;

    /// <summary>
    /// GC handle of an array with s_moduleCount elements, each representing and array of GC static bases of the types in the module.
    /// </summary>
    private static IntPtr s_moduleGCStaticsSpines;



    // Classlib functions array - must match ClassLibFunctionId enum order
    // This is allocated on the unmanaged heap to ensure it's never moved by the GC
    private static void** s_pClasslibFunctions = null;
    private const int ClasslibFunctionCount = 12;

    /// <summary>
    /// Returns the MethodTable* for System.Array. This is used by the runtime when
    /// it needs to determine the base type of array types.
    /// Note: Also exported via RuntimeExport in StartupCodeHelpers, but we need a
    /// direct reference for the classlib functions array.
    /// </summary>
    private static unsafe MethodTable* GetSystemArrayEEType()
    {
        return MethodTable.Of<Array>();
    }

    //This method requires no optimization and inlining to ensure the stack is not corrupted.
    [MethodImpl(MethodImplOptions.NoOptimization | MethodImplOptions.NoInlining)]
    public static void InitializeModules()
    {
        NativeAotModuleHost.WriteString("[ManagedModule] - Initilizing Module Handlers - Starting\n");
        uint count = GetModules(out var modulesptr);
        NativeAotModuleHost.WriteString("[ManagedModule] - Found ");
        NativeAotModuleHost.WriteNumber(count);
        NativeAotModuleHost.WriteString(" modules\n");

        // Allocate classlib functions array on unmanaged heap (never moved by GC)
        // Must match ClassLibFunctionId enum (12 entries, 0-11)
        s_pClasslibFunctions = NativeAotModuleHost.AllocateClasslibFunctions(ClasslibFunctionCount);
        s_pClasslibFunctions[0] = NativeAotModuleHost.GetRuntimeExceptionAddress();
        s_pClasslibFunctions[1] = null; // FailFast - not implemented yet
        s_pClasslibFunctions[2] = null; // ThreadEntryPoint - not implemented yet
        s_pClasslibFunctions[3] = null; // AppendExceptionStackFrame - not implemented yet
        s_pClasslibFunctions[4] = null; // unused
        s_pClasslibFunctions[5] = (void*)(delegate*<MethodTable*>)&GetSystemArrayEEType; // GetSystemArrayEEType
        s_pClasslibFunctions[6] = null; // OnFirstChance - not implemented yet
        s_pClasslibFunctions[7] = null; // OnUnhandledException - not implemented yet
        s_pClasslibFunctions[8] = null; // ObjectiveCMarshalTryGetTaggedMemory
        s_pClasslibFunctions[9] = null; // ObjectiveCMarshalGetIsTrackedReferenceCallback
        s_pClasslibFunctions[10] = null; // ObjectiveCMarshalGetOnEnteredFinalizerQueueCallback
        s_pClasslibFunctions[11] = null; // ObjectiveCMarshalGetUnhandledExceptionPropagationHandler

        var modules = ModuleHelpers.CreateTypeManagers((nint)modulesptr, new(modulesptr, (int)count), s_pClasslibFunctions, ClasslibFunctionCount);

        object[] gcStaticBaseSpines = NativeAotModuleHost.AllocateModuleSpines(modules.Length, out s_moduleGCStaticsSpines);

        for (int i = 0; i < modules.Length; i++)
        {
            NativeAotModuleHost.WriteString("[ManagedModule] - Setting TypeManagerSlot for module ");
            NativeAotModuleHost.WriteNumber(i);
            NativeAotModuleHost.WriteString("\n");

            InitializeGlobalTablesForModule(modules[i], i, ref gcStaticBaseSpines);

            NativeAotModuleHost.WriteString("[ManagedModule] - Running Static Constructors for all modules\n");
            RunInitializers(modules[i], ReadyToRunSectionType.EagerCctor);
        }

        s_modules = modules;
        s_moduleCount = modules.Length;

        NativeAotModuleHost.WriteString("[ManagedModule] - Initilizing Module Handlers - Complete\n");
    }

    public static int GetLoadedModules(TypeManagerHandle[] outputModules)
    {
        if (outputModules is not null)
        {
            for (int i = 0; i < s_moduleCount && i < outputModules.Length; i++)
            {
                outputModules[i] = s_modules[i];
            }
        }

        return s_moduleCount;
    }

    private static void InitializeGlobalTablesForModule(TypeManagerHandle typeManagerHandle, int moduleIndex, ref object[] gcStaticBaseSpines)
    {
        TypeManager* typeManager = typeManagerHandle.AsTypeManager();

        ModuleMetadata.BindManagerSlot(typeManagerHandle, moduleIndex);

        IntPtr gcStaticBase = typeManager->GetModuleSection(ReadyToRunSectionType.GCStaticRegion, out int length);
        if (gcStaticBase != IntPtr.Zero)
        {
            NativeAotModuleHost.WriteString("[ManagedModule] - Initializing Statics for module ");
            NativeAotModuleHost.WriteNumber(moduleIndex);
            NativeAotModuleHost.WriteString("\n");

            var spine = InitializeStatics(gcStaticBase, length);
            ref object rawSpineIndexData = ref MemoryMarshal.GetArrayDataReference(gcStaticBaseSpines);
            //ref object rawSpineIndexData = ref Unsafe.As<byte, object>(ref Unsafe.As<RawArrayData>(gcStaticBaseSpines).Data);            
            // Avoid type check
            //gcStaticBaseSpines[moduleIndex] = spine;
            Unsafe.Add(ref rawSpineIndexData, moduleIndex) = spine;
        }

        IntPtr frozenSegmentRegion = typeManager->GetModuleSection(ReadyToRunSectionType.FrozenObjectRegion, out length);
        if (frozenSegmentRegion != IntPtr.Zero)
        {
            if (!NativeAotModuleHost.RegisterFrozenSegment(frozenSegmentRegion, (nuint)length))
            {
                NativeAotModuleHost.FailFast("Failed to register frozen object segment for the module.");
            }

        }
    }

    public static void RunModuleInitializers()
    {
        for (int i = 0; i < s_moduleCount; i++)
        {
            NativeAotModuleHost.WriteString("[ManagedModule] - Running Module Initializers for module ");
            NativeAotModuleHost.WriteNumber(i);
            NativeAotModuleHost.WriteString("\n");

            RunInitializers(s_modules[i], ReadyToRunSectionType.ModuleInitializerList);
        }
    }

    private static unsafe void RunInitializers(TypeManagerHandle typeManager, ReadyToRunSectionType section)
    {
        byte* pInitializers = (byte*)typeManager.AsTypeManager()->GetModuleSection(section, out int length);

        NativeAotModuleHost.WriteString("[ManagedModule] - Running Initializers, found ");
        NativeAotModuleHost.WriteNumber(length / ModuleMetadata.PointerSize(MethodTable.SupportsRelativePointers));
        NativeAotModuleHost.WriteString(" initializers for section ");
        NativeAotModuleHost.WriteNumber((int)section);
        NativeAotModuleHost.WriteString("\n");

        for (byte* pCurrent = pInitializers;
            pCurrent < (pInitializers + length);
            pCurrent += ModuleMetadata.PointerSize(MethodTable.SupportsRelativePointers))
        {
            NativeAotModuleHost.WriteString("[ManagedModule] - Running Initializer at address ");
            NativeAotModuleHost.WriteHex((uint)(nint)pCurrent);
            NativeAotModuleHost.WriteString("\n");
            var initializer = (delegate*<void>)ModuleMetadata.ReadPointer(pCurrent, MethodTable.SupportsRelativePointers);
            initializer();
            NativeAotModuleHost.WriteString("[ManagedModule] - Completed Initializer at address ");
            NativeAotModuleHost.WriteHex((uint)(nint)pCurrent);
            NativeAotModuleHost.WriteString("\n");
        }


    }


    private static unsafe object[] InitializeStatics(IntPtr gcStaticRegionStart, int length)
    {
        byte* gcStaticRegionEnd = ((byte*)gcStaticRegionStart) + length;


        object[] spine = new object[length / ModuleMetadata.PointerSize(MethodTable.SupportsRelativePointers)];
        ref object rawSpineData = ref Unsafe.As<byte, object>(ref Unsafe.As<RawArrayData>(spine).Data);
        System.Runtime.InteropServices.GCHandle.Alloc(spine);

        int currentBase = 0;
        for (byte* block = (byte*)gcStaticRegionStart;
            block < gcStaticRegionEnd;
            block += ModuleMetadata.PointerSize(MethodTable.SupportsRelativePointers))
        {

            IntPtr* pBlock = (IntPtr*)ModuleMetadata.ReadPointer(block, MethodTable.SupportsRelativePointers);
            nint blockAddr = (nint)ModuleMetadata.ReadPointer(pBlock, MethodTable.SupportsRelativePointers);

            if ((blockAddr & GCStaticRegionConstants.Uninitialized) == GCStaticRegionConstants.Uninitialized)
            {
                var pMT = (MethodTable*)(blockAddr & ~GCStaticRegionConstants.Mask);
                object? obj = NativeAotModuleHost.AllocateStaticBase(pMT);

                if (obj is null)
                {
                    NativeAotModuleHost.WriteString("Failed allocating GC static bases\n");
                    throw new OutOfMemoryException();
                }

                if ((blockAddr & GCStaticRegionConstants.HasPreInitializedData) == GCStaticRegionConstants.HasPreInitializedData)
                {
                    void* pPreInitDataAddr = ModuleMetadata.ReadPointer((byte*)pBlock + ModuleMetadata.PointerSize(MethodTable.SupportsRelativePointers), MethodTable.SupportsRelativePointers);

                    nuint rawSize = pMT->BaseSize - (nuint)(2 * sizeof(IntPtr));
                    if (pMT->HasComponentSize)
                    {
                        rawSize += (uint)Unsafe.As<RawArrayData>(obj).Length * (nuint)pMT->ComponentSize;
                    }

                    byte* destPtr = (byte*)Unsafe.AsPointer(ref Unsafe.As<RawData>(obj).Data);

                    NativeAotModuleHost.CopyStaticData(destPtr, (byte*)pPreInitDataAddr, (int)rawSize);
                }

                // Avoid type check
                Unsafe.Add(ref rawSpineData, currentBase) = obj;

                *pBlock = *(IntPtr*)&obj;
            }

            currentBase++;
        }

        return spine;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal class RawArrayData
{
    public uint Length; // Array._numComponents padded to IntPtr
                        //#if TARGET_64BIT
    public uint Padding;
    //#endif
    public byte Data;
}

[StructLayout(LayoutKind.Sequential)]
internal class RawData
{
    public byte Data;
}

