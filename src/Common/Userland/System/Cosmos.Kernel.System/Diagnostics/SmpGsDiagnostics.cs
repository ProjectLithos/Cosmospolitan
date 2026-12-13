// License: BSD-3-Clause.
using System.Runtime.InteropServices;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>Read-only diagnostic for native CPU-local GS binding.</summary>
public static partial class SmpGsDiagnostics
{
    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_gs_status")]
    [SuppressGCTransition]
    private static partial uint ReadNativeStatus(uint logicalCpu);

    /// <summary>0 pending; 1 hardware GS read passed; 2 refused or failed.</summary>
    public static uint Status(uint logicalCpu) => ReadNativeStatus(logicalCpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ap_descriptor_snapshot")]
    [SuppressGCTransition]
    private static partial uint NativeDescriptorSnapshot(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ap_gdtr_base")]
    [SuppressGCTransition]
    private static partial ulong NativeGdtBase(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ap_gdtr_limit")]
    [SuppressGCTransition]
    private static partial uint NativeGdtLimit(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ap_tr_selector")]
    [SuppressGCTransition]
    private static partial uint NativeTaskRegister(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ap_initial_rsp")]
    [SuppressGCTransition]
    private static partial ulong NativeStackPointer(uint cpu);

    /// <summary>Whether native AP captured its GDT/TR/stack snapshot.</summary>
    public static bool HasDescriptorSnapshot(uint cpu) => NativeDescriptorSnapshot(cpu) != 0u;

    /// <summary>Read-only AP startup GDTR base.</summary>
    public static ulong GdtBase(uint cpu) => NativeGdtBase(cpu);

    /// <summary>Read-only AP startup GDTR limit.</summary>
    public static uint GdtLimit(uint cpu) => NativeGdtLimit(cpu);

    /// <summary>Read-only AP task-register selector; zero means no task selector loaded.</summary>
    public static uint TaskRegister(uint cpu) => NativeTaskRegister(cpu);

    /// <summary>Native AP stack pointer captured during startup; not an IST stack.</summary>
    public static ulong InitialStackPointer(uint cpu) => NativeStackPointer(cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_status100")]
    [SuppressGCTransition]
    private static partial uint NativeTssStatus(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_selector100")]
    [SuppressGCTransition]
    private static partial uint NativeTssSelector(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_gdt100")]
    [SuppressGCTransition]
    private static partial ulong NativeTssGdtBase(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_ist100")]
    [SuppressGCTransition]
    private static partial ulong NativeIstTop(uint cpu, uint slot);

    /// <summary>Native AP TSS result: 0 not attempted, 1 installed, 2 refused, 3 hardware mismatch.</summary>
    public static uint TssStatus(uint cpu) => NativeTssStatus(cpu);

    /// <summary>CPU-owned x86-64 task register selector after TSS install.</summary>
    public static uint TssSelector(uint cpu) => NativeTssSelector(cpu);

    /// <summary>CPU-owned GDT base installed by the TSS bootstrap.</summary>
    public static ulong TssGdtBase(uint cpu) => NativeTssGdtBase(cpu);

    /// <summary>Dedicated exception stack top: slots 0-3 = DF, NMI, MC, PF.</summary>
    public static ulong IstStackTop(uint cpu, uint slot) => NativeIstTop(cpu, slot);
    [LibraryImport("*", EntryPoint = "__cosmos_smp_softirq_rsp103")]
    [SuppressGCTransition]
    private static partial ulong ReadSoftwareInterruptRsp103(uint apicId);

    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_ist5_top103")]
    [SuppressGCTransition]
    private static partial ulong ReadTestIstTop103(uint cpu);

    /// <summary>Actual RSP recorded by the native F2 interrupt handler on an APIC ID below 256.</summary>
    public static ulong SoftwareInterruptRsp103(uint apicId) => ReadSoftwareInterruptRsp103(apicId);

    /// <summary>Top of the dedicated 16 KiB IST5 stack; zero unless TSS installation passed.</summary>
    public static ulong TestIstTop103(uint cpu) => ReadTestIstTop103(cpu);
    [LibraryImport("*", EntryPoint = "__cosmos_ap_tss_ist6_top104")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointIstTop104(uint cpu);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_rsp104")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointRsp104(uint apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_count104")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointCount104(uint apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_arm104")]
    [SuppressGCTransition]
    private static partial uint SetBreakpointProbe104(uint enabled);

    /// <summary>IST6 stack top for an AP's opt-in breakpoint exception test.</summary>
    public static ulong BreakpointIstTop104(uint cpu) => ReadBreakpointIstTop104(cpu);

    /// <summary>Actual stack pointer inside the AP breakpoint handler (APIC ID below 256).</summary>
    public static ulong BreakpointRsp104(uint apic) => ReadBreakpointRsp104(apic);

    /// <summary>Number of nested breakpoint exceptions handled on an APIC ID.</summary>
    public static ulong BreakpointCount104(uint apic) => ReadBreakpointCount104(apic);

    /// <summary>Enable or disable the opt-in nested breakpoint exception probe.</summary>
    public static bool ArmBreakpointProbe104(bool enabled) => SetBreakpointProbe104(enabled ? 1u : 0u) == 1u;
    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_frame_rip105")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointFrameRip105(uint apic);

    /// <summary>Read the actual native breakpoint exception frame Rip field for the given APIC ID.</summary>
    public static ulong BreakpointFrameRip105(uint apic) => ReadBreakpointFrameRip105(apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_frame_cs105")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointFrameCs105(uint apic);

    /// <summary>Read the actual native breakpoint exception frame Cs field for the given APIC ID.</summary>
    public static ulong BreakpointFrameCs105(uint apic) => ReadBreakpointFrameCs105(apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_frame_flags105")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointFrameFlags105(uint apic);

    /// <summary>Read the actual native breakpoint exception frame Flags field for the given APIC ID.</summary>
    public static ulong BreakpointFrameFlags105(uint apic) => ReadBreakpointFrameFlags105(apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_frame_previous_rsp105")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointFramePreviousRsp105(uint apic);

    /// <summary>Read the actual native breakpoint exception frame PreviousRsp field for the given APIC ID.</summary>
    public static ulong BreakpointFramePreviousRsp105(uint apic) => ReadBreakpointFramePreviousRsp105(apic);

    // Native #BP record normalization: vector 3 has no hardware error code.
    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_vector107")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointVector107(uint apic);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bp_error107")]
    [SuppressGCTransition]
    private static partial ulong ReadBreakpointError107(uint apic);

    /// <summary>Last normalized native #BP vector on this APIC ID; 0 means not observed.</summary>
    public static ulong BreakpointVector107(uint apic) => ReadBreakpointVector107(apic);

    /// <summary>Normalized error code (zero for #BP, which has no CPU error code).</summary>
    public static ulong BreakpointError107(uint apic) => ReadBreakpointError107(apic);


    // Managed AP handoff preflight runs in native AP loop; it never invokes C# on an AP.
    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_handoff_status")]
    [SuppressGCTransition]
    private static partial uint ReadHandoffStatus108(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_managed_start_allowed")]
    [SuppressGCTransition]
    private static partial uint ReadManagedEntryGate108(uint logical);

    /// <summary>0 pending, 1 native AP ownership verified, 2 rejected; not managed-ready.</summary>
    public static uint ManagedHandoffPreflight108(uint logical) => ReadHandoffStatus108(logical);

    /// <summary>Hard-deny managed AP execution until TLS, GC and scheduler attach exist.</summary>
    public static bool ManagedApEntryAllowed108(uint logical) => ReadManagedEntryGate108(logical) != 0u;


    // AP-owned native thread-context snapshot; no NativeAOT managed thread is attached.
    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_thread_context_state109")]
    [SuppressGCTransition]
    private static partial uint ReadApThreadContextState109(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_thread_stack109")]
    [SuppressGCTransition]
    private static partial ulong ReadApThreadStack109(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_thread_gs109")]
    [SuppressGCTransition]
    private static partial ulong ReadApThreadGs109(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_thread_apic109")]
    [SuppressGCTransition]
    private static partial uint ReadApThreadApic109(uint logical);

    /// <summary>AP-owned native context: 0 pending, 1 snapshot, 2 rejected. Not managed-attached.</summary>
    public static uint ApThreadContextState109(uint logical) => ReadApThreadContextState109(logical);

    /// <summary>Snapshot of AP's native worker stack, not managed stack bounds.</summary>
    public static ulong ApThreadStack109(uint logical) => ReadApThreadStack109(logical);

    /// <summary>AP-local native GS base captured during preflight.</summary>
    public static ulong ApThreadGs109(uint logical) => ReadApThreadGs109(logical);

    /// <summary>APIC identity recorded by the executing AP; UINT_MAX if unavailable.</summary>
    public static uint ApThreadApic109(uint logical) => ReadApThreadApic109(logical);


    // Native AP parking context; not managed NativeAOT safepoint registration.
    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_park_entered110")]
    [SuppressGCTransition]
    private static partial ulong ReadParkEntered110(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_park_exited110")]
    [SuppressGCTransition]
    private static partial ulong ReadParkExited110(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_park_stack110")]
    [SuppressGCTransition]
    private static partial ulong ReadParkStack110(uint logical);

    [LibraryImport("*", EntryPoint = "__cosmos_runtime_ap_park_state110")]
    [SuppressGCTransition]
    private static partial uint ReadParkState110(uint logical);

    /// <summary>Latest native park epoch entered by the AP.</summary>
    public static ulong ParkEntered110(uint logical) => ReadParkEntered110(logical);

    /// <summary>Latest native park epoch released and acknowledged by the AP.</summary>
    public static ulong ParkExited110(uint logical) => ReadParkExited110(logical);

    /// <summary>Native stack snapshot while the AP was in its park boundary.</summary>
    public static ulong ParkStack110(uint logical) => ReadParkStack110(logical);

    /// <summary>0 absent, 1 inside native park, 2 released; not a GC safepoint.</summary>
    public static uint ParkState110(uint logical) => ReadParkState110(logical);

}
