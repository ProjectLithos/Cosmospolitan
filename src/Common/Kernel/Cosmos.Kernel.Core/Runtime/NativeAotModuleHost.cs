// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

#pragma warning disable CS8500 // NativeAOT pinned object allocation writes the managed reference through its address.

/// <summary>Kernel service binding used by the real source-shared module engine.</summary>
internal static unsafe class NativeAotModuleHost
{
    internal static void** AllocateClasslibFunctions(int count) =>
        (void**)Core.Memory.Heap.Heap.Alloc((uint)(count * sizeof(void*)));

    internal static TypeManager* AllocateTypeManager() =>
        (TypeManager*)MemoryOp.Alloc((uint)sizeof(TypeManager));

    internal static void* GetRuntimeExceptionAddress() =>
        (void*)(delegate*<ExceptionIDs, Exception>)&ExceptionHelper.GetRuntimeException;

    internal static object[] AllocateModuleSpines(int count, out IntPtr root)
    {
        var ptr = Memory.RhNewArray(MethodTable.Of<object[][]>(), count);
        var spines = Unsafe.AsRef<object[]>(ptr);
        root = GarbageCollector.AllocateHandler((GCObject*)ptr, GCHandleType.Normal, IntPtr.Zero);
        return spines;
    }

    internal static object? AllocateStaticBase(MethodTable* methodTable)
    {
        object? obj = null;
        Memory.RhAllocateNewObject(methodTable, GC_ALLOC_FLAGS.GC_ALLOC_PINNED_OBJECT_HEAP, &obj);
        return obj;
    }

    internal static bool RegisterFrozenSegment(nint address, nuint length) =>
        GarbageCollector.RegisterFrozenSegment(address, length, length, length) != IntPtr.Zero;

    internal static void CopyStaticData(byte* destination, byte* source, int count) =>
        MemoryOp.MemMove(destination, source, count);

    internal static nint ResolveOwningOsModule(nint address, nint registeredModule) =>
        address == 0 ? 0 : registeredModule;

    internal static void FailFast(string message) => ExceptionHelper.FailFast(message);
    internal static void WriteString(string message) => Serial.WriteString(message);
    internal static void WriteNumber(int number) => Serial.WriteNumber(number);
    internal static void WriteNumber(uint number) => Serial.WriteNumber(number);
    internal static void WriteHex(uint number) => Serial.WriteHex(number);
    internal static void WriteHex(nuint number) => Serial.WriteHex((ulong)number);
}
