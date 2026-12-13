// License: BSD-3-Clause.
using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.CPU;

/// <summary>
/// Read-only native CPU block inspection. Native APs are NOT permitted to
/// enter the managed runtime by the addition of this diagnostic interface.
/// </summary>
internal static unsafe partial class SmpRuntimeBlockDiagnostics
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeBlock
    {
        internal ulong Signature;
        internal uint LogicalId;
        internal uint LimineIndex;
        internal uint ProcessorId;
        internal uint ApicId;
        internal uint NativeOnline;
        internal uint ManagedReady;
        internal ulong Reserved0;
    }

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_prepare_cpu_blocks")]
    [SuppressGCTransition]
    private static partial uint PrepareNative();

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_cpu_block")]
    [SuppressGCTransition]
    private static partial nint GetBlockNative(uint logicalId);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_managed_ap_entry_permitted")]
    [SuppressGCTransition]
    private static partial uint EntryPermittedNative(uint logicalId);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_validate_cpu_blocks")]
    [SuppressGCTransition]
    private static partial uint ValidateNative();

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_refresh_native_online")]
    [SuppressGCTransition]
    private static partial uint RefreshNative();

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_native_cpu_online")]
    [SuppressGCTransition]
    private static partial uint OnlineNative(uint logicalId);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_current_cpu_block_verified")]
    [SuppressGCTransition]
    private static partial uint CurrentVerifiedNative();

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_gs_is_installed")]
    [SuppressGCTransition]
    private static partial uint NativeGsInstalled(uint logicalId);

    internal static bool NativeApGsInstalled(uint logicalId) =>
        NativeGsInstalled(logicalId) != 0u;

    internal static uint Prepare() => PrepareNative();

    internal static uint Validate() => ValidateNative();

    internal static uint RefreshNativeOnlineCount() => RefreshNative();

    internal static bool NativeCpuOnline(uint logicalId) => OnlineNative(logicalId) != 0u;

    internal static uint CurrentVerifiedLogicalCpuId() => CurrentVerifiedNative();

    internal static bool TryGet(uint logicalId, out NativeBlock snapshot)
    {
        nint block = GetBlockNative(logicalId);
        if (block == 0)
        {
            snapshot = default;
            return false;
        }
        snapshot = *(NativeBlock*)block;
        return snapshot.Signature == 0x43534D5052544231UL
            && snapshot.LogicalId == logicalId;
    }

    internal static bool ManagedEntryPermitted(uint logicalId) =>
        EntryPermittedNative(logicalId) != 0;
}
