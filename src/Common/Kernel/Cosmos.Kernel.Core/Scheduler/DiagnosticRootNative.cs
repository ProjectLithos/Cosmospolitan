using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Scheduler;

internal sealed unsafe partial class DiagnosticRootNative
{
    // One native state block per attachment. No pointer survives a managed call.
    [LibraryImport("*", EntryPoint = "__cosmos_vm_words018")]
    [SuppressGCTransition]
    private static partial uint Words();

    private readonly ulong[] _state = new ulong[Words()];

    [LibraryImport("*", EntryPoint = "__cosmos_process_bind018")]
    [SuppressGCTransition]
    private static partial uint BindProcessNative(nuint state, ulong root, ulong leaf, uint cpu, uint slot, ulong pid);

    internal uint BindProcess(ulong root, ulong leaf, uint cpu, uint slot, ulong pid)
    {
        fixed (ulong* address = _state)
        {
            return BindProcessNative((nuint)address, root, leaf, cpu, slot, pid);
        }
    }

    [LibraryImport("*", EntryPoint = "__cosmos_process_read018")]
    [SuppressGCTransition]
    private static partial uint ReadProcessNative(nuint state, uint cpu, uint slot, ulong pid, ulong expected);

    internal uint ReadProcess(uint cpu, uint slot, ulong pid, ulong expected)
    {
        fixed (ulong* address = _state)
        {
            return ReadProcessNative((nuint)address, cpu, slot, pid, expected);
        }
    }

    [LibraryImport("*", EntryPoint = "__cosmos_vm_bind018")]
    [SuppressGCTransition]
    private static partial uint BindNative(nuint state, ulong root, ulong leaf, uint cpu, uint slot);

    internal uint Bind(ulong root, ulong leaf, uint cpu, uint slot)
    {
        fixed (ulong* address = _state)
        {
            return BindNative((nuint)address, root, leaf, cpu, slot);
        }
    }

    [LibraryImport("*", EntryPoint = "__cosmos_vm_token018")]
    [SuppressGCTransition]
    private static partial uint VerifyTokenNative(nuint state, uint cpu, ulong expected);

    internal uint VerifyToken(uint cpu, ulong expected)
    {
        fixed (ulong* address = _state)
        {
            return VerifyTokenNative((nuint)address, cpu, expected);
        }
    }

    [LibraryImport("*", EntryPoint = "__cosmos_vm_arrive018")]
    [SuppressGCTransition]
    private static partial uint ArriveNative(nuint state, ulong root, ulong leaf, uint cpu, uint slot);

    internal uint Arrive(ulong root, ulong leaf, uint cpu, uint slot)
    {
        fixed (ulong* address = _state)
        {
            return ArriveNative((nuint)address, root, leaf, cpu, slot);
        }
    }

    [LibraryImport("*", EntryPoint = "__cosmos_vm_dispatch018")]
    [SuppressGCTransition]
    private static partial uint DispatchNative(nuint state, uint cpu, uint entering, uint slot);

    internal uint Dispatch(uint cpu, uint entering, uint slot)
    {
        fixed (ulong* address = _state)
        {
            return DispatchNative((nuint)address, cpu, entering, slot);
        }
    }
}
