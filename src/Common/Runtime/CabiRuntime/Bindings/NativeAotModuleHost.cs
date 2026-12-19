// BSD-3-Clause. Application binding of the existing NativeAOT module engine.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmospolitan.Runtime.Shared;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

#pragma warning disable CS8500 // NativeAOT writes the managed reference through its address.
internal static unsafe class NativeAotModuleHost
{
    private static void* Allocate(uint size)
    {
        void* value = NativeAotExecutionHost.AllocateBootstrapMemory(size);
        if (value == null) { NativeAotExecutionHost.FailFast("Module metadata allocation failed."); }
        return value;
    }
    internal static void** AllocateClasslibFunctions(int count) => (void**)Allocate(checked((uint)(count * sizeof(void*))));
    internal static TypeManager* AllocateTypeManager() => (TypeManager*)Allocate((uint)sizeof(TypeManager));
    internal static void* GetRuntimeExceptionAddress() => (void*)(delegate*<ExceptionIDs, Exception>)&ExceptionHelper.GetRuntimeException;
    internal static object[] AllocateModuleSpines(int count, out nint root)
    {
        void* ptr = Memory.RhNewArray(MethodTable.Of<object[][]>(), count);
        if (ptr == null) { NativeAotExecutionHost.FailFast("Module spine allocation failed."); }
        object[] spines = Unsafe.AsRef<object[]>(ptr);
        root = GarbageCollector.AllocateHandler((GCObject*)ptr, GCHandleType.Normal, IntPtr.Zero);
        if (root == 0) { NativeAotExecutionHost.FailFast("Module spine root registration failed."); }
        return spines;
    }
    internal static object? AllocateStaticBase(MethodTable* methodTable)
    {
        object? obj = null;
        Memory.RhAllocateNewObject(methodTable, GC_ALLOC_FLAGS.GC_ALLOC_PINNED_OBJECT_HEAP, &obj);
        return obj;
    }
    internal static bool RegisterFrozenSegment(nint address, nuint length) =>
        CabiRuntimeImage.Contains((nuint)address, length, RuntimeImageAccess.Read) &&
        GarbageCollector.RegisterFrozenSegment(address, length, length, length) != IntPtr.Zero;
    internal static void CopyStaticData(byte* destination, byte* source, int count) => NativeAotExecutionHost.MoveMemory(destination, source, count);
    internal static nint ResolveOwningOsModule(nint address, nint registeredModule) =>
        registeredModule == (nint)CabiRuntimeImage.GetImageBase() && CabiRuntimeImage.Contains((nuint)address, 1, RuntimeImageAccess.Read) ? registeredModule : 0;
    internal static void FailFast(string message) => NativeAotExecutionHost.FailFast(message);
    internal static void WriteString(string message) => NativeAotExecutionHost.WriteString(message);
    internal static void WriteNumber(int number) => NativeAotExecutionHost.WriteSigned(number);
    internal static void WriteNumber(uint number) => NativeAotExecutionHost.WriteNumber(number);
    internal static void WriteHex(uint number) => NativeAotExecutionHost.WriteHex(number);
    internal static void WriteHex(nuint number) => NativeAotExecutionHost.WriteHex(number);
}

internal static unsafe partial class ManagedModule
{
    internal static uint GetModules(out ReadyToRunHeader* modules)
    {
        uint count = CabiRuntimeImage.GetModules(out nint* table);
        modules = (ReadyToRunHeader*)table;
        return count;
    }
}
