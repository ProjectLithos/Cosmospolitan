using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static partial class SmpCommands
{
    /// <summary>
    /// A real x86 interrupt stack-switch test. Software INT F2 executes on
    /// each native AP. The handler captures RSP after hardware IST switching;
    /// this method verifies that RSP was inside that AP's dedicated IST5.
    /// No external APIC interrupts or managed secondary threads are enabled.
    /// </summary>
    private static void LiveIstTest103()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP IST LIVE] FAIL incomplete processor topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP IST LIVE] SKIP no application processors.");
            return;
        }
        // Fail closed BEFORE issuing any interrupt if the TSS is missing.
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            if (SmpGsDiagnostics.TssStatus(cpu) != 1u ||
                SmpGsDiagnostics.TestIstTop103(cpu) < 16384u ||
                SmpHardwareDiagnostics.ApicId(cpu) >= 256u)
            {
                Write("[SMP IST LIVE] BLOCKED CPU=" + cpu + " TSS or APIC indexing unavailable.");
                return;
            }
        }
        // Existing opt-in software interrupt test sends F2 to each AP and
        // requires an incrementing handler counter and completed mailbox.
        if (!SoftwareInterruptTest())
        {
            Write("[SMP IST LIVE] FAIL software interrupt delivery.");
            return;
        }
        uint passed = 0u;
        uint expected = count - 1u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            ulong top = SmpGsDiagnostics.TestIstTop103(cpu);
            ulong rsp = SmpGsDiagnostics.SoftwareInterruptRsp103(apic);
            bool ok = rsp >= top - 16384u && rsp < top;
            if (ok)
            {
                passed++;
            }
            Write("[SMP IST LIVE] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu
                + " APIC=" + apic + " captured RSP=0x" + rsp.ToString("X16")
                + " IST5=0x" + top.ToString("X16"));
        }
        Write("[SMP IST LIVE] " + (passed == expected ? "PASS" : "FAIL")
            + " actual interrupt stack switching=" + passed + "/" + expected);
    }
    /// <summary>
    /// Opt-in real #BP exception nested inside an AP's F2 handler. This tests
    /// an IST5-to-IST6-to-IST5 round trip, not production fault recovery.
    /// </summary>
    private static void LiveBreakpoint104()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP BP LIVE] FAIL incomplete CPU topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP BP LIVE] SKIP no application processors.");
            return;
        }
        ulong[] before = new ulong[(int)count];
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            ulong top = SmpGsDiagnostics.BreakpointIstTop104(cpu);
            if (apic >= 256u || top < 16384u ||
                SmpGsDiagnostics.TssStatus(cpu) != 1u ||
                SmpGsDiagnostics.Status(cpu) != 1u ||
                SmpGsDiagnostics.TestIstTop103(cpu) < 16384u)
            {
                Write("[SMP BP LIVE] BLOCKED CPU=" + cpu + " invalid GS/TSS/IST6/APIC.");
                return;
            }
            for (uint other = 0u; other < cpu; other++)
            {
                if (other != bsp && SmpHardwareDiagnostics.ApicId(other) == apic)
                {
                    Write("[SMP BP LIVE] BLOCKED duplicate APIC IDs.");
                    return;
                }
            }
            before[(int)cpu] = SmpGsDiagnostics.BreakpointCount104(apic);
        }
        if (!SmpGsDiagnostics.ArmBreakpointProbe104(true))
        {
            Write("[SMP BP LIVE] BLOCKED native probe arm refused.");
            return;
        }
        bool delivered = false;
        try
        {
            // Every AP receives precisely one opt-in software interrupt.
            delivered = SoftwareInterruptTest();
        }
        finally
        {
            SmpGsDiagnostics.ArmBreakpointProbe104(false);
        }
        uint passed = 0u;
        uint expected = count - 1u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            ulong top = SmpGsDiagnostics.BreakpointIstTop104(cpu);
            ulong rsp = SmpGsDiagnostics.BreakpointRsp104(apic);
            ulong after = SmpGsDiagnostics.BreakpointCount104(apic);
            bool ok = delivered && after == before[(int)cpu] + 1u
                && rsp >= top - 16384u && rsp < top;
            if (ok)
            {
                passed++;
            }
            Write("[SMP BP LIVE] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu
                + " APIC=" + apic + " exceptions=" + (after - before[(int)cpu])
                + " RSP=0x" + rsp.ToString("X16") + " IST6=0x" + top.ToString("X16"));
        }
        Write("[SMP BP LIVE] " + (passed == expected ? "PASS" : "FAIL")
            + " nested breakpoint IST6 exceptions=" + passed + "/" + expected);
        Write("[SMP BP LIVE] Managed AP execution remains disabled.");
    }
    /// <summary>
    /// Exercises the proven nested #BP IST6 path and validates its CPU-saved
    /// return context. This is a native snapshot test, not managed exception handling.
    /// </summary>
    private static void ExceptionFrame105()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP FRAME] FAIL incomplete CPU topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP FRAME] SKIP no secondary processors.");
            return;
        }
        ulong[] before = new ulong[(int)count];
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            if (apic >= 256u || SmpGsDiagnostics.TssStatus(cpu) != 1u ||
                SmpGsDiagnostics.Status(cpu) != 1u ||
                SmpGsDiagnostics.BreakpointIstTop104(cpu) < 16384u ||
                SmpGsDiagnostics.TestIstTop103(cpu) < 16384u)
            {
                Write("[SMP FRAME] BLOCKED CPU=" + cpu + " missing GS/TSS/IST/APIC prerequisites.");
                return;
            }
            for (uint other = 0u; other < cpu; other++)
            {
                if (other != bsp && SmpHardwareDiagnostics.ApicId(other) == apic)
                {
                    Write("[SMP FRAME] BLOCKED duplicate APIC ID.");
                    return;
                }
            }
            before[(int)cpu] = SmpGsDiagnostics.BreakpointCount104(apic);
        }
        if (!SmpGsDiagnostics.ArmBreakpointProbe104(true))
        {
            Write("[SMP FRAME] BLOCKED breakpoint probe refused.");
            return;
        }
        bool delivered;
        try
        {
            delivered = SoftwareInterruptTest();
        }
        finally
        {
            SmpGsDiagnostics.ArmBreakpointProbe104(false);
        }
        uint passed = 0u;
        uint expected = count - 1u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            ulong rip = SmpGsDiagnostics.BreakpointFrameRip105(apic);
            ulong cs = SmpGsDiagnostics.BreakpointFrameCs105(apic);
            ulong flags = SmpGsDiagnostics.BreakpointFrameFlags105(apic);
            ulong previousRsp = SmpGsDiagnostics.BreakpointFramePreviousRsp105(apic);
            ulong ist5 = SmpGsDiagnostics.TestIstTop103(cpu);
            ulong ist6 = SmpGsDiagnostics.BreakpointIstTop104(cpu);
            ulong activeRsp = SmpGsDiagnostics.BreakpointRsp104(apic);
            ulong after = SmpGsDiagnostics.BreakpointCount104(apic);
            bool ok = delivered && after == before[(int)cpu] + 1u &&
                rip != 0u && (cs & 3u) == 0u && cs != 0u &&
                (flags & 2u) == 2u && (flags & 0x200u) == 0u &&
                previousRsp >= ist5 - 16384u && previousRsp < ist5 &&
                activeRsp >= ist6 - 16384u && activeRsp < ist6;
            if (ok)
            {
                passed++;
            }
            Write("[SMP FRAME] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu +
                " APIC=" + apic + " RIP=0x" + rip.ToString("X16") +
                " CS=0x" + cs.ToString("X4") + " RFLAGS=0x" + flags.ToString("X16") +
                " oldRSP=0x" + previousRsp.ToString("X16"));
        }
        Write("[SMP FRAME] " + (passed == expected ? "PASS" : "FAIL") +
            " native exception frames=" + passed + "/" + expected);
        Write("[SMP FRAME] Managed AP execution remains disabled.");
    }
    /// <summary>
    /// Tests the first normalized native exception record, vector #BP (3).
    /// #BP has no processor-pushed error code: zero is synthesized by the
    /// native handler. Does not claim page-fault or fatal fault recovery.
    /// </summary>
    private static void ExceptionRecord107()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP DISPATCH] FAIL incomplete CPU topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP DISPATCH] SKIP no secondary processors.");
            return;
        }
        ulong[] before = new ulong[(int)count];
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            if (apic >= 256u || SmpGsDiagnostics.TssStatus(cpu) != 1u ||
                SmpGsDiagnostics.Status(cpu) != 1u ||
                SmpGsDiagnostics.BreakpointIstTop104(cpu) < 16384u ||
                SmpGsDiagnostics.TestIstTop103(cpu) < 16384u)
            {
                Write("[SMP DISPATCH] BLOCKED CPU=" + cpu + " missing prerequisites.");
                return;
            }
            for (uint other = 0u; other < cpu; other++)
            {
                if (other != bsp && SmpHardwareDiagnostics.ApicId(other) == apic)
                {
                    Write("[SMP DISPATCH] BLOCKED duplicate APIC ID.");
                    return;
                }
            }
            before[(int)cpu] = SmpGsDiagnostics.BreakpointCount104(apic);
        }
        if (!SmpGsDiagnostics.ArmBreakpointProbe104(true))
        {
            Write("[SMP DISPATCH] BLOCKED native breakpoint probe refused.");
            return;
        }
        bool delivered;
        try
        {
            delivered = SoftwareInterruptTest();
        }
        finally
        {
            SmpGsDiagnostics.ArmBreakpointProbe104(false);
        }
        uint passed = 0u;
        uint expected = count - 1u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint apic = SmpHardwareDiagnostics.ApicId(cpu);
            ulong vector = SmpGsDiagnostics.BreakpointVector107(apic);
            ulong error = SmpGsDiagnostics.BreakpointError107(apic);
            ulong rip = SmpGsDiagnostics.BreakpointFrameRip105(apic);
            ulong cs = SmpGsDiagnostics.BreakpointFrameCs105(apic);
            ulong flags = SmpGsDiagnostics.BreakpointFrameFlags105(apic);
            ulong oldRsp = SmpGsDiagnostics.BreakpointFramePreviousRsp105(apic);
            ulong ist5 = SmpGsDiagnostics.TestIstTop103(cpu);
            ulong ist6 = SmpGsDiagnostics.BreakpointIstTop104(cpu);
            ulong activeRsp = SmpGsDiagnostics.BreakpointRsp104(apic);
            ulong after = SmpGsDiagnostics.BreakpointCount104(apic);
            bool ok = delivered && after == before[(int)cpu] + 1u &&
                vector == 3u && error == 0u &&
                rip != 0u && cs != 0u && (cs & 3u) == 0u &&
                (flags & 2u) == 2u && (flags & 0x200u) == 0u &&
                oldRsp >= ist5 - 16384u && oldRsp < ist5 &&
                activeRsp >= ist6 - 16384u && activeRsp < ist6;
            if (ok)
            {
                passed++;
            }
            Write("[SMP DISPATCH] " + (ok ? "PASS" : "FAIL") + " CPU=" + cpu +
                " APIC=" + apic + " vector=" + vector + " error=" + error +
                " RIP=0x" + rip.ToString("X16"));
        }
        Write("[SMP DISPATCH] " + (passed == expected ? "PASS" : "FAIL") +
            " native #BP exception records=" + passed + "/" + expected);
        Write("[SMP DISPATCH] Other exception vectors are not routed; managed AP execution disabled.");
    }
    /// <summary>
    /// AP-owned native preflight only. Does not start managed AP threads.
    /// A successful preflight is not sufficient for NativeAOT runtime entry.
    /// </summary>
    private static void ManagedHandoff108()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP MANAGED] FAIL incomplete processor topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP MANAGED] SKIP no secondary processors; BSP is managed.");
            return;
        }
        uint passed = 0u;
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint logical = cpu < bsp ? cpu + 1u : cpu;
            uint state = SmpGsDiagnostics.ManagedHandoffPreflight108(logical);
            bool blocked = !SmpGsDiagnostics.ManagedApEntryAllowed108(logical);
            bool ok = state == 1u && blocked &&
                SmpGsDiagnostics.Status(cpu) == 1u &&
                SmpGsDiagnostics.TssStatus(cpu) == 1u;
            if (ok)
            {
                passed++;
            }
            Write("[SMP MANAGED] " + (ok ? "PASS" : "FAIL") +
                " CPU=" + cpu + " logical=" + logical +
                " native preflight=" + state + " managed entry BLOCKED=" + blocked);
        }
        uint expected = count - 1u;
        Write("[SMP MANAGED] " + (passed == expected ? "PASS" : "FAIL") +
            " AP native handoff preflight=" + passed + "/" + expected);
        Write("[SMP MANAGED] Managed AP threads remain BLOCKED: runtime attach, GC rendezvous and scheduler integration required.");
    }
    /// <summary>
    /// Validate native AP-owned thread-context snapshots. Not a managed thread attach.
    /// </summary>
    private static void NativeThreadContext109()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count == 0u || count > 64u || bsp >= count ||
            SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP ATTACH] FAIL incomplete processor topology.");
            return;
        }
        if (count == 1u)
        {
            Write("[SMP ATTACH] SKIP no APs.");
            return;
        }
        uint passed = 0u;
        ulong[] seen = new ulong[count];
        for (uint cpu = 0u; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            uint logical = cpu < bsp ? cpu + 1u : cpu;
            uint state = SmpGsDiagnostics.ApThreadContextState109(logical);
            ulong stack = SmpGsDiagnostics.ApThreadStack109(logical);
            ulong gs = SmpGsDiagnostics.ApThreadGs109(logical);
            uint apic = SmpGsDiagnostics.ApThreadApic109(logical);
            bool unique = stack != 0uL;
            for (uint prior = 0u; prior < count; prior++)
            {
                if (seen[prior] != 0uL && seen[prior] == stack)
                {
                    unique = false;
                }
            }
            seen[cpu] = stack;
            bool blocked = !SmpGsDiagnostics.ManagedApEntryAllowed108(logical);
            bool ok = state == 1u && unique && gs != 0uL &&
                apic == SmpHardwareDiagnostics.ApicId(cpu) &&
                SmpGsDiagnostics.ManagedHandoffPreflight108(logical) == 1u && blocked;
            if (ok)
            {
                passed++;
            }
            Write("[SMP ATTACH] " + (ok ? "PASS" : "FAIL") +
                " CPU=" + cpu + " native stack=" + stack + " GS=" + gs +
                " APIC=" + apic + " managed entry BLOCKED=" + blocked);
        }
        uint expected = count - 1u;
        Write("[SMP ATTACH] " + (passed == expected ? "PASS" : "FAIL") +
            " AP native thread-context snapshots=" + passed + "/" + expected);
        Write("[SMP ATTACH] Managed thread attachment and GC safepoints are NOT installed.");
    }
}
