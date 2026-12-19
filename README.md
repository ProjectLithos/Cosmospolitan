# Cosmospolitan

**A multi-kernel development fork of [Cosmos gen3](https://github.com/CosmosOS/Cosmos)** — a .NET-based operating-system construction kit.

Cosmospolitan aims to let developers build operating systems using monolithic, microkernel, hybrid or custom kernel architectures, while retaining the managed-language development experience of Cosmos. Common application interfaces should work independently of the selected kernel architecture.

**Development update: 0.2.66 — 19 December 2026.** The Windows x64 updater now builds and approves the independent C# ELF automatically, includes it as `MANAGED.ELF` on the ISO, and stages it on the protected fixed-disk boot partition when QEMU runs. See [0.2.66 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-66.md). Windows compilation and guest execution remain unverified.

0.2.65 connects an independently linked, explicitly build-approved x64 managed ELF to the existing pinned Ring 3 execution loop and deferred CABI service dispatcher. The application remains a separate disk executable. Admission compares a SHA-256 digest of the same private file snapshot used for mapping, verifies the approved syscall return instruction, and checks the actual ELF entry and RX page mappings. Ordinary preparation still does not activate the address space. The original Shell profile remains unchanged. Host native compilation, admission and regression tests pass; actual NativeAOT final linking, Windows managed build and QEMU execution remain unverified. See [0.2.65 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-65.md).

0.2.59 routes patcher diagnostics to Logs/BuildPatcher.txt or Logs/CabiApplicationPatcher.txt, retaining compilation and linking together.

0.2.58 restores a single chronological compilation/linking log per build. The application script writes Logs/CabiApplicationBuild.txt including final status and elapsed time. The existing local updater retains its complete Update-Detailed log and separate update transcript. Automatic log splitting is disabled; no Python dependency for build logging. The 0.2.57 startup hook feature setting is retained.

0.2.56 source-links existing dispatch and dependent handle helpers and native primitives for 17 of the 34 reported unresolved symbols. Final application link and managed execution remain unverified.

0.2.55 fixes multiple LLVM executable matches in the CABI build script and logs the selected tool paths. Windows execution remains unverified.

0.2.54 corrects Windows host ELF validator file opening and native compiler diagnostic logging. Final ELF linking and guest execution remain unverified.

0.2.53 removes redundant unmanaged export registration for the primary application input. Native object generation remains unverified.

0.2.52 selects the Reflection.Execution initializer supplied by the installed NativeAOT runtime pack, correcting the missing DisabledReflection initializer error in the 0.2.51 Windows build. Native object generation and guest execution remain unverified.

0.2.51 corrects the managed entry point required by ILC split initialization and removes nonexistent application Stopwatch getter plugs. The 0.2.50 Windows build reached ILC with zero MSBuild warnings; native object generation and guest execution remain unverified.

0.2.50 fixes IDE0130 in the independent managed application by setting its explicit root namespace to `Cosmospolitan.ManagedApplication`. The developer reported that the 0.2.49 kernel and CABI runtime library compiled successfully; native object generation and live managed execution remain unverified.

> Experimental development project. Successful builds and specific diagnostic passes are not a guarantee of production readiness. The native ABI loader has passed host checks. The managed image-preparation adapter uses the existing physical-page account and page-table builder. The developer reported the 0.2.4 build correction worked. Release 0.2.5 adds initial register construction, inactive process registration and scheduler-owned retirement. Release 0.2.6 adds the deferred x86-64 syscall handoff and a kernel-thread service adapter for inactive process images. Release 0.2.7 adds the command-spawn and wait packet contracts, reference dispatch for spawn/wait/PID, and an independently linked freestanding Shell prototype for x86-64 and ARM64. Release 0.2.8 adds an opt-in x86-64 hardware diagnostic that connects an exact fixed ELF fixture to the real SYSCALL instruction, deferred process services and resource retirement. The developer reported that the 0.2.8 guest diagnostic returned -2023 before entering Ring 3. Release 0.2.9 corrects BSP TSS preparation, supplies private emergency IST stacks and reports descriptor-specific failure reasons. The 0.2.9 guest screenshot confirms ordinary CABI image preparation and retirement (27 owned pages), and live preflight now reaches -2024 rather than -2023. Release 0.2.10 corrects the shadow-root assumption: ordinary kernel slots 128 and 255 must be vacant. The 0.2.10 developer screenshot confirms three hardware SYSCALL captures, exit 42, image retirement and return to the original shell. Release 0.2.11 added a second fixed ELF fixture for console style, text output and invalid output-pointer rejection; the developer reported that it worked. Release 0.2.12 adds a third fixed fixture for real keyboard input, console dimensions, bad input-buffer rejection and echo. The developer reported that the 0.2.12 input test worked. Release 0.2.13 changes PS/2 interrupt routing to retain working IRQs instead of dropping the entire controller to periodic polling, and adds first-hardware-callback evidence in the serial log. The developer reports 0.2.13 worked and supplied the dual-channel IRQ routing log (lines 1 and 12); the new callback markers were not supplied. Release 0.2.14 moves the main loop to a normal scheduler thread when keyboard session routing is active, and adds a one-shot waiter inspection command. The developer reported that 0.2.14 worked. Release 0.2.15 adds a process-local handle namespace and a fixed parent/child execution diagnostic using real kernel-owned ELF images and the verified hardware syscall path. The developer reported that 0.2.15 worked. Release 0.2.16 moves the same trusted child execution onto a separate queued BSP scheduler worker and adds admission and completion events. The developer reported that 0.2.16 worked. Release 0.2.17 adds a private protected FAT command reader and an explicit administrator-only fixture installer, followed by a disk-backed hardware diagnostic. The developer reported that 0.2.17 worked. Release 0.2.18 connects the admitted asynchronous child worker to that private command reader, with per-parent provider scope and whole-file admission checks. The 0.2.18 Windows build failed with RS0016 because the new public diagnostic method was not registered in the local PublicAPI inventory; source integrity passed. Release 0.2.19 corrects that omission using an append-only helper before the updater captures its integrity baseline. No runtime source changes are made. General application execution remains disabled.

## 0.2.48 — Shared NativeAOT application execution bindings

The opt-in x64 application runtime now source-links the existing shared managed engine with process-local module, GC, stack, exception and CABI execution bindings. `RuntimeObject` and `Elf` modes connect this profile to the existing compiler pipeline. Native metadata/ELF fixtures pass; Windows ILC compilation and live managed execution remain unverified. The trusted kernel admission policy remains unchanged. A repository commit helper includes source and scripts with a meaningful release-specific commit message. See [0.2.48 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-48.md).

## 0.2.47 — Independent application build and CABI runtime service bindings

An independent managed application project now uses a separate opt-in build configuration that reuses the existing NativeAOT pack resolver, patcher and ILC targets. It can build ordinary IL; Object mode attempts independent NativeAOT compilation and produces an undefined-symbol report. Elf mode is gated on a genuine shared-engine application runtime project and native transition objects, then validates the linked ELF using the existing CABI parser. The process-local runtime service layer implements bounded bootstrap memory, page ownership and reclamation, memory operations, console writes and the native initialization/exit handoff. The shared managed engine's remaining application bindings and live managed image admission are not yet implemented; the original approved Shell remains the recovery path. No new kernel capability is enabled. The native service and ELF structure tests passed; Windows ILC and managed guest execution remain unverified. See [0.2.47 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-47.md).

## Current milestone: extract the common Shell

The 0.2.28 guest log confirms `[CABI CHILD] parent=1 child=2 status=0 exit=42 parentBlocked=yes source=System:/Command/CabiChild.elf`. The independent ELF bootstrap ran, accepted input, launched a separate protected disk executable, and resumed. History and exit were also reported working. The developer committed the milestone (`5d34285ae05f3d5a15f5eb9d08110cb2b45a00a4`). All ten original scoped diagnostic milestones are complete; this does not establish general CABI conformance.

0.2.29 extracts the original monolithic Shell policy into `src/Common/Shell/Core/`: command dispatch and help, argument parsing, session loop, per-session state, lexical path operations, and terminal palette/prompt formatting. `examples/DevKernel/DevKernel.csproj` source-links that core; the existing `DevKernel.Shell` facade types retain command-handler signatures. Platform-dependent console I/O, line editing/history storage, command invocation, session startup, boot timing, permissions and network state remain in the kernel binding. No service or command is removed. The source-link also supplies the host test project (`dotnet run --project tests/Cosmospolitan.Shell.Tests/Cosmospolitan.Shell.Tests.csproj`). The managed tests are supplied but not executed in the authoring environment.

0.2.30 extracts the existing session line editor into `src/Common/Shell/Core/ShellLineEditor.cs`. The common code owns the edit loop, control-key semantics, redraw and history recall/draft restoration. A small `ConsoleSession` binding supplies blocking key events, cursor operations, scrollback and session-owned history recording (including the existing 128-entry limit, duplicate suppression and opt-in history privacy). The System assembly source-links only this editor file; DevKernel and the host harness already source-link the common core. The new host tests cover ordinary editing, history, independent sessions and EOF. They are supplied but not executed in this environment. See [0.2.30 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-30.md).

The independent C ELF bootstrap is unchanged, not yet built from this shared managed source. The next stages are to implement a userland service binding and executable build/runtime support for the shared source, and select execution through a validated kernel configuration. Monolithic, Microkernel, Hybrid and Custom profiles may choose appropriate placement; no default Shell change or implicit change to kernel form factor is made by this release. The same source-sharing principle should apply to other components where their service contracts permit either execution environment. See [0.2.29 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-29.md).

## Previous milestone: launch the independent Shell (historical 0.2.28 notes)

The developer's 0.2.24 serial log records `[CABI IRQ] restored and delivered interrupts=34 firstVector=0xEF` followed by `[CABI HARDWARE] status=0 pages=27`. The non-destructive boot refresh and mapped Shell preparation were also reported working. Release 0.2.25 introduced the first live execution profile for the actual approved disk-resident x86-64 Shell. Its guest activation returned -3043, a native shadow-root collision with occupied kernel slot 0. Release 0.2.26 links the x64 Shell at 0x400000000000 (slot 128), updates the exact syscall return sites and retains the occupied-slot protection. The boot refresh log confirms in-place kernel replacement and preservation of System commands. The 0.2.26 screenshot and serial log confirm successful migration and live entry of the relocated independent Shell (PID 1), prompt output and printable key echo. Enter and Backspace did not work. Release 0.2.27 translates named console key events to the ASCII control bytes consumed by the unchanged Shell ELF. The developer confirms history and exit work; the external cabichild command reaches ProcessWait but reports -13. Release 0.2.28 preserves defined child failure statuses, logs private loader diagnostics, and checks the installed child before Shell entry. The subsequent 0.2.28 guest log confirmed successful child execution; the exact cause of the earlier failure remains unestablished. General CABI conformance is not established.

After `Update.bat build`, run `cabiimage --run-shell` in the original administrator development console. If migrating from 0.2.25, run `cabiimage --install-shell` first; the 0.2.26 installed executable is unchanged. Back up the persistent disk with QEMU stopped before the one-time migration. If the child is absent, use `cabiimage --install-system`. The expected prompt is `System:> `. At that prompt enter `CabiChild`, `history`, then `exit`. The relocated x64 Shell ELF is 17,440 bytes. The installer verifies the staged new image and preserves the exact previous approved 17,400-byte image as `SHELL.OLD`; unknown files and existing backup conflicts are refused. The child uses the private protected disk store and must match its independent admission reference. The old `--shell` command still stages and retires an inactive image without executing it.

| Live Shell service | 0.2.28 implementation |
| --- | --- |
| User execution | Exact approved ELF, interrupt-aware slices, per-image x87/SSE state, two verified syscall return sites |
| Input | Scheduler-blocked one-byte ASCII input; translate named Enter, Backspace, Tab and Delete events explicitly; unsupported keys ignored |
| Output and style | Bounded ASCII, controlled console colours, complete output-range preflight |
| Process operations | Approved disk-resident CabiChild only, asynchronous spawn, indefinite event wait, close, exit |
| Clock and identity | Monotonic Stopwatch-based nanoseconds, process-owned PID, scoped ABI query |
| Lifecycle | Leased owned memory, original kernel root restored before services, cleanup and original console colours on return |

At the end of 0.2.28, all ten scoped development milestones were verified by the guest results described above. This checklist is not an estimate of total remaining engineering effort. General untrusted ELF, arbitrary external commands and argument passing, full UTF-8, deadlines, distinct inherited streams, ARM64 live activation, FS/GS isolation, full XSAVE and general SMP scheduling are still outstanding. The approved Shell profile is not production ABI conformance; NMI/MC/DF continue to fail-stop in the private native window. The original DevKernel shell remains the recovery environment. See [0.2.28 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-28.md).

## What we have now

| Area | Current state |
| --- | --- |
| Build and boot | Windows .NET/NativeAOT build, ELF linking, Limine ISO generation and x86-64 QEMU boot have been demonstrated. |
| Source architecture | Reorganised into shared `src/Common`, `src/x86-64` and `src/ARM64` components, with kernel-type separation in development. |
| SMP | Native AP startup, detected CPU topology, per-CPU state, TSS/exception stacks, managed scheduling and GC coordination work, with specific diagnostic passes reported during development. General workload and hardware coverage remain incomplete. |
| Memory management | Physical-frame ownership/reclamation, user mappings, virtual address-space roots, mapping/protection diagnostics, TLB coordination, demand paging, file-backed mappings, fault handling and saved user context are under development with passing guest diagnostics reported. General process isolation, lifetime and concurrency guarantees are not established solely by those tests. |
| User-mode execution | Fixed Ring 3 transition, context and fault/resume diagnostic paths exist. 0.2.8 adds source for a fixed three-syscall ELF diagnostic; the initial guest attempt refused descriptor preflight (-2023); 0.2.9 passed the earlier descriptor check but refused paging preflight (-2024); 0.2.10 corrects the normal-root admission condition and passed the three-syscall guest test. General schedulable user processes are not yet supported. |
| IPC | Architecture-neutral CIPC frame codec, mailbox and worker messaging infrastructure; production service isolation and authenticated kernel transport are unfinished. |
| Storage | VFS and FAT infrastructure; protected boot/system partition and separately persistent Users data volume in the Windows/QEMU development profile. |
| Console and shell | Working in-kernel DevKernel shell, command history, editing, virtual consoles, diagnostic commands and colour facilities. 0.1.67 introduced a colour/privileged disk-Lua command foundation; its guest behaviour has not been independently verified here. |
| CABI | Common C/C# contracts, draft syscall identifiers, architecture-specific application trap stubs, reference syscall dispatcher, x64 entry/return foundation, static ELF validator/transactional loader and application startup record builder. Native host and cross-compilation checks have passed. A native/managed bridge connects the validator to process-owned pages. Release 0.2.5 adds inactive launch context ownership and retirement through the scheduler. Release 0.2.6 adds deferred syscall request/return state and inactive-image ABI query, PID and exit handling; 0.2.7 defines bounded command spawn/wait packets and adds reference dispatch and host-tested Shell logic. 0.2.8 connects the fixed hardware fixture to the existing process-ID and exit adapter after restoring the kernel root. 0.2.11 implements scoped console output/style for a second fixed fixture (developer-reported guest pass). 0.2.12 extends that scoped service to one intercepted printable ASCII key and console dimensions; the developer reported the guest test worked. 0.2.15 implements scoped synchronous child execution and wait/close for a fixed trusted parent/child fixture (developer-reported guest pass). 0.2.16 implements queued child execution and event-driven completion waiting for that fixture; general asynchronous executable loading, preemptible user code and console I/O remain unfinished. |
| Drivers and services | Inherited gen3 drivers, graphics, network, storage and other facilities; support varies by architecture and configuration. |

The inspected GitHub baseline for the PS/2 driver is commit `29dc77545bc420f30c02666794c28d55337b89ba`. This incremental release assumes 0.2.17 is installed and retains its event-driven primary console and interrupt-first driver code. The developer reported the corrected 0.2.4 build worked. The 0.2.8 guest reported descriptor preflight refusal -2023; the 0.2.10 screenshot establishes successful hardware syscall execution for the fixed fixture. See the [release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-3.md) for the image preparation implementation. See [0.2.4 repair notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-4.md) for the Windows build correction and [0.2.5 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-5.md) for the new scheduler-owned context and [0.2.6 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-6.md) for deferred syscall handoff. See [0.2.7 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-7.md) for independent native Shell and process service contracts. See [0.2.8 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-8.md) for the hardware diagnostic. See [0.2.9 correction notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-9.md) for the descriptor/TSS repair. See [0.2.10 correction notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-10.md) for the shadow-root repair. See [0.2.11 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-11.md) for the scoped console fixture.

## What we are currently working on

### Application execution and CABI

The [CABI specification](Docs/ABI/CABI-1.0-Draft-1.md) defines a common application contract for every supported kernel type, with System V AMD64 and AAPCS64 architecture bindings. ELF64 is the initial executable format. Applications use fixed-width records, opaque handles and syscalls rather than direct access to kernel C# objects.

| Milestone | Status |
| --- | --- |
| Common ABI definitions and generated C/C# constants | Draft implemented; Cosmos.Kernel.Contracts compiled and packed on Windows in the 0.2.3 build |
| x86-64 syscall entry, register handling and reference dispatcher | Native source and host checks implemented; 0.2.8 adds opt-in fixed hardware test, not production activation |
| ELF64 validation and segment preparation, startup argv/envp | Native reference implementation; host and linked x64/ARM64 fixture validation passed |
| Native/managed loader bridge and inactive x64 process image | Implemented in source: final-permission segments, zeroed BSS, read-only startup, guarded NX stack, process-owned frame cleanup; native bridge host/cross-compile checks passed; 0.2.3 analyzer errors corrected in 0.2.4; successful build reported by developer |
| Deferred syscall handoff | 0.2.6: native request capture, one-shot claim/completion, stale-owner and generation rejection, cancellation and terminal exit; inactive-image service adapter only |
| Inactive scheduler-owned application contexts | 0.2.5: build initial register state, transfer image ownership to process registry and retire through scheduler; 0.2.9 guest image registration/retirement passed |
| Live process loader, scheduler activation, safe IRQ/NMI and syscall activation | 0.2.10 fixed fixture passed in QEMU; general preemptible application activation outstanding |
| Process spawn/exit/wait, console I/O, memory, filesystem and IPC service integration | Draft spawn/wait layouts and reference dispatch implemented; fixed PID/exit guest verified; scoped console style/write and keyboard adapters reported working in the guest; general live bindings pending |
| Independent executable loaded from protected System storage | 0.2.17 private read-only resolver and opt-in fixed fixture installer; developer-reported guest pass. 0.2.18 connects ProcessSpawn to disk loading; Windows build blocked by RS0016; 0.2.19 API registration repair pending verification |
| C# application NativeAOT runtime and SDK | Pending |
| Independent Shell executable | Freestanding bootstrap source, x64/ARM64 ELF link and reference-provider integration demonstrated; full C# shell migration and live execution pending |
| Remaining disk-resident commands, dynamic help/man, command metadata | After independent Shell |
| ARM64 live syscall and execution support | Pending architecture implementation and guest tests |

### Fixed x86-64 hardware diagnostic (0.2.10)

After a successful build and QEMU boot, use the administrator development shell:

```text
cabiimage
cabiimage --live
```

The first command only prepares, registers and retires an inactive ELF image. The second explicitly opts into a **fixed, bounded hardware experiment**. It prepares the built-in ELF with process-owned pages, uses the scheduler-owned launch context, leases its physical frames, constructs a shadow CR3 and temporary descriptor/entry state, and attempts three Ring 3 SYSCALL captures. The expected operations are a process ID query to a writable stack buffer, rejection of a process ID query to read-only startup memory, and terminal exit with code 42. Each capture returns to the restored kernel root before deferred dispatch. Hardware accessed/dirty bits are normalized on the inactive owned tables before copying. No production entry is installed and no arbitrary file is executed. On a successful guest run, the shell reports `CABI hardware fixture: 3 SYSCALL captures, exit 42, image retired.` and serial records `[CABI HARDWARE] status=0`. The developer screenshot for 0.2.10 shows exactly this success message and the original shell prompt afterwards.

This test temporarily disables interrupts, retains existing kernel GS, installs the existing BSP TSS when required, and uses three private emergency IST stacks and native fail-stop gates for NMI, double fault and machine check during the bounded hardware window. The normal IDT is restored unchanged; any newly installed BSP TSS is retained. It is not a general IRQ-safe, preemptible or multi-threaded execution environment. It refuses unsupported CPU state, conflicting page-table slots, invalid descriptors, or modified fixture code. A refusal is a diagnostic result, not a reason to weaken those checks. The detailed status mapping is in the release notes. A descriptor failure reports the specific reason and a serial snapshot of CPU, CS, SS, TR and table limits. Paging failures now report separate reasons for occupied kernel slots, invalid application top-level entries, a refused executable page walk, and a byte mismatch. The serial `[CABI PAGING]` snapshot records the four relevant top-level entries. The shadow-root merge requires both kernel slots to be vacant and never overwrites the live kernel root. A privileged transition bug could hang the guest; run the experiment only in the development VM and preserve valuable disk data. If it hangs, restart the VM and inspect the serial output. Ordinary `cabiimage [file.elf]` still does not execute a file.

The next targets are general console input/output, general process-handle and child-process services, System-drive executable resolution, scheduler-owned preemptible user threads and activation of the external Shell. The C# application runtime remains separate outstanding work.

### Fixed console ABI diagnostic (0.2.11)

```text
cabiimage --console
```

A second exact, independently assembled integer-only fixture loads a scoped stdout handle from its read-only startup record, requests green-on-black output, writes `Hello from a Ring 3 ELF application!`, checks the returned byte count (37), requests another write with a read-only result pointer and checks rejection (-9), then exits with 42. The kernel dispatches these four calls only after restoring its own address space. Output pointers are preflighted before printing, and the original console style is restored even if the diagnostic fails. This provider supports only a fixed handle, one style and bounded printable ASCII; it does not advertise a general console feature or execute arbitrary code. The original `cabiimage --live` fixture is retained unchanged. Expected successful summary: `CABI console fixture: 4 SYSCALL captures, exit 42, image retired.` The developer reported this guest test worked.

### Fixed keyboard and console-size diagnostic (0.2.12)

```text
cabiimage --input
```

Press a single printable ASCII key (for example `A`), without pressing Enter. A third fixed ELF fixture requests a prompt through stdout, submits a deliberately invalid input destination in the read-only startup page, checks that it is rejected before a key is consumed, then receives one key through stdin, queries the current console width and height, echoes the received byte through stdout and exits 42. The expected summary is `CABI input fixture: 6 SYSCALL captures, exit 42, image retired.` The two previous fixtures are preserved. The input wait occurs in restored kernel thread context, not during the interrupt-disabled user-mode window. Input is restricted to one printable ASCII key; there is no general keyboard event stream, Unicode input, production handle table or arbitrary ELF activation. The native tests cover instruction bytes, frames and existing regressions, not actual keyboard hardware. The developer reported that the 0.2.12 test worked. This result does not identify the active hardware delivery mode.

### Interrupt-driven I/O policy (0.2.13)

Use hardware interrupts, blocking scheduler events and device completion notifications wherever available. Do not use periodic software polling as a substitute for an available interrupt. Explicit bounded status reads during hardware initialization, where a suitable IRQ is not yet available, are distinct from ongoing input polling. USB host-scheduled interrupt transfers are distinct from CPU software polling.

The PS/2 8042 controller previously required every usable port to have an interrupt route; losing one line downgraded both ports to periodic draining. This release preserves every connected line. Because the controller has a shared output buffer, a usable port without an IRQ is disabled if another port has a working route. If neither route is available, the existing 20 ms fallback remains, explicitly reported. This is a conservative interim policy; mixed-mode arbitration is not implemented.

The serial log reports `translation on, lines 1 and 12`, `line 1`, `line 12`, or `polled every 20 ms`. A separate one-shot `IRQ 1 hardware callback observed (keyboard line)` or `IRQ 12 hardware callback observed (auxiliary line)` is scheduled from the corresponding hardware handler and printed in the driver worker. This proves that the corresponding callback ran, not that a specific key or mouse event generated it; a command reply can trigger the first interrupt. A missing message is not proof of polling, because the worker may be unavailable or the device may not yet have generated an IRQ.

Release 0.2.14 addresses the primary console’s halt-and-recheck input path when session routing is active. It does not alter USB or other drivers, the scheduler policy, or the single-context recovery path. The broader I/O audit and live application spawn/wait integration remain active development work.

### Scheduled primary console (0.2.14)

After `BeforeRun`, the kernel checks whether scheduler support and keyboard session routing are active. If so, it starts the existing `Run()` lifecycle on a normal kernel thread. The boot thread remains the scheduler idle fallback and does not inspect keyboard queues. The primary console remains tty1. Its existing `ConsoleSession.WaitForInput()` can now park the reader on `InputSignal`, which is signalled by key delivery, rather than halting and retrying on unrelated timer interrupts. Other kernels without routing retain their previous behaviour. Failure to start the worker is logged and falls back to the original recovery path. The boot thread observes lifecycle completion while idle and calls `AfterRun` only after the main loop body finishes, or after a forced termination is detected. Stop remains a request checked between `Run()` calls.

Verification in QEMU: inspect `Primary main loop scheduler thread ID=` in the serial log; switch to tty2 with Alt+F2 and run `kbdwait <id>` using that actual thread ID. With tty1 awaiting input, the snapshot should say `Blocked`, `Idle thread: no`. Run it twice while tty1 is inactive; its accumulated CPU time should not increase once pending input notifications have been consumed. Return to tty1, enter a command and run `cabiimage --input`. Switch back to tty2 and inspect the waiter again. `kbdwait` is a read-only, one-shot snapshot, not a polling service. It is available on sibling consoles without admin privileges, just as existing scheduler information is. Existing event notification counts may cause transient stale-signal retries; coalescing those counts, making single-console routing event-driven, fixing other driver fallback paths, and a tickless scheduler remain future work.

This is still the in-kernel development Shell, not the independently loaded `Shell.elf`. The change affects all kernels using the inherited lifecycle with active keyboard session routing, not only DevKernel. No public API signatures changed. The developer subsequently reported that 0.2.14 worked; detailed waiter state samples were not supplied.

### Process-owned handles and scoped child execution (0.2.15)

Run `cabiimage --process` from the administrator console. A fourth fixed ELF fixture requests a child through `ProcessSpawn`, first with an invalid read-only output pointer (rejected before allocating a handle or starting the child), then with a valid pointer. The private provider accepts only the embedded `CabiChild` command, no additional arguments and no inherited handles. It prepares a separate ELF with its own PID, process account, address space, saved registers and deferred request state. The child executes the already demonstrated three-syscall hardware fixture, exits 42 and retires before the parent receives the process handle. The kernel records the actual terminal exit code, checks the PIDs differ, and emits `[CABI CHILD] parent=... child=... status=0 exit=42` only as a result of the child invocation (nonzero status indicates failure). The parent then reads the result through `ProcessWait`, closes the handle, checks that a subsequent wait returns `BAD_HANDLE`, and exits. Expected final summary: `CABI process fixture: 6 parent + 3 child SYSCALL captures, child exit 42, stale handle rejected, both images retired.`

The private handle table reserves up to 16 child result slots, never reuses a handle ID within one image, distinguishes stdout and stdin from child handles, refuses uncompleted reservations, and releases a reservation on failed spawn or publication. Console calls now consult the owning image's handle state. No new public API signature is introduced. The child is synchronous and strictly allowlisted; there is no arbitrary code execution, concurrent child scheduling, inherited stream duplication, wait on a live child, System command discovery, or general Shell activation. The terminal result is retained until handle close or parent retirement. General CABI feature bits remain unadvertised. The native preflight tests validate every instruction byte of the new fixed program and each expected syscall frame. The developer reported the 0.2.15 guest test worked. Existing interrupt-driven input changes are retained.

### Asynchronous child completion (0.2.16)

The existing `cabiimage --process` parent and child machine code, syscall sequence and native exact-byte entry gate are unchanged. The parent now reserves a pending child result, queues a separate kernel service thread on CPU 0 and publishes the handle to the validated user output. A one-shot admission event prevents child execution before successful handle publication and releases a queued worker on publication failure without starting the child image. The worker loads and executes the same fixed child ELF using its own process account, root and PID. Only after its execution and retirement does it publish a terminal result and signal the completion event. The result object survives independently of its handle if the parent closes the handle; the worker never dereferences parent-owned memory.

`ProcessWait` rejects stale handles, unsupported flags and invalid writable result buffers before waiting. For an incomplete result, the parent's ordinary scheduler thread waits on `InterruptEvent`, with kernel CR3 and interrupts restored. Completed results can be read without blocking. The worker logs whether it actually observed the parent in the scheduler's Blocked state immediately before publishing completion. A completion before the parent waits is valid and does not require a wake. The queue helper uses the existing scheduler registration and ready operations, but does not use the existing thread-start spin handshake. No new periodic polling or timeout retry is added.

Guest verification: run `cabiimage --process`. Expect the same six parent and three child captures, child exit 42, stale handle rejection and both images retired. Serial markers are `[CABI SPAWN] ... published=yes`, `[CABI WAIT] ... pending completion` (or `already complete`), and `[CABI CHILD] ... status=0 exit=42 parentBlocked=yes` (or `parentBlocked=not-observed`). Only `parentBlocked=yes` demonstrates that the worker observed the blocked parent; the other outcome is a legitimate scheduling race. The new path requires an ordinary blockable BSP thread with interrupts enabled. A queued worker is not itself a registered user thread: registration occurs during its child image preparation. No new public feature bits, arbitrary ELF activation, external command lookup, inherited stream duplication, forced worker termination recovery, or production user-mode preemption are provided. Existing native windows are still bounded and IRQ-off. The developer reported that the 0.2.16 test worked; the detailed wait-state log was not supplied.

### Protected System command loading (0.2.17)

The fixed MBR disk's first FAT32 partition remains outside the public VFS mount table. The development command reader positively identifies the expected active FAT32 LBA partition at sector 2048, 1,048,576 sectors, and refuses overlapping partition entries, multiple candidates or a conflicting VFS mount. This is the existing geometry-based development-disk identity, not cryptographic proof of boot provenance. It resolves only simple ASCII command names (1–64 letters, digits, underscores or hyphens) under the private `Command` directory at the volume root. Files must be regular, nonempty and at most 8 MiB. The reader wraps the partition in a block device that refuses every write. The FAT driver's normal file Release callback writes metadata even for readers, so the private cursor does not call it; the currently used FAT driver has no per-open resource, and the private superblock is dropped at the end.

Back up the fixed VM disk with QEMU stopped before testing any installation. After `Update.bat build`, use the primary administrator console:

```text
cabiimage --install-system
cabiimage --system
```

The first command explicitly creates `Command` if missing, writes only the approved fixed 12 KiB ELF to `CABI.NEW`, flushes and verifies its bytes, and renames it to `CabiChild.elf` if the target is absent. Existing identical files are accepted; different files and leftover staging files are refused without overwriting. No partition-table or formatting operation is performed. FAT installation is not crash-atomic; a failure may leave an incomplete staging file or other metadata changes. Do not automatically retry after a disk failure. The ordinary boot path does not perform this write. The second command reopens the private volume read-only, reads `System:/Command/CabiChild.elf`, compares the complete file with the approved fixture, passes the disk snapshot to the existing CABI image loader with that actual startup name and executes only the existing bounded hardware fixture. It never falls back to embedded execution on failure. Expected output: `CABI System fixture: disk ELF, 3 SYSCALL captures, exit 42, image retired.` Serial `[CABI SYSTEM]` reports the disk read. The developer reported that 0.2.17 worked. The original asynchronous `--process` child remains an embedded regression fixture. The new `--process-system` mode in 0.2.18 instead resolves the child on disk after asynchronous spawn admission. The private storage adapter resides in DevKernel; moving it into a reusable kernel service, general command resolution, actual Shell activation and production preemption remain outstanding.

### Asynchronous disk-backed ProcessSpawn (0.2.18)

Run `cabiimage --process-system` on the primary administrator console after `Update.bat build`. The installed 0.2.17 fixture is unchanged; do not reinstall if it is already present. The fixed parent submits the existing validated `CabiChild` packet through hardware SYSCALL. After its handle is published, a separate scheduler worker invokes the private read-only System command store and snapshots the 12 KiB file. The kernel compares that snapshot with the complete approved image, including the three initialized data bytes; it executes the actual disk snapshot with `System:/Command/CabiChild.elf` as its startup name. The trusted callback is scoped to the parent image rather than installed globally or supplied by user mode. Missing, unreadable or modified files complete the child with an error and signal its waiter, never executing the embedded child instead. The original `--process` and `--system` modes are unchanged. No disk writes or new periodic polling are added. Expected summary: `CABI System process: 6 parent + 3 disk child SYSCALL captures, child exit 42, stale handle rejected, both images retired.` Serial records identify the source, bytes admitted, child PID, status and exit code. The test remains a fixed x64/BSP diagnostic; asynchronous loading is not equivalent to production-preemptible user execution. General arbitrary commands, inherited stream duplication, normal IRQ/fault scheduling and independent Shell launch are unfinished. Host regression and linked ELF tests passed for 0.2.18. The Windows build stopped at RS0016; use the 0.2.19 repair helper before running the build. Managed compilation and guest execution still require verification.

### Independent bootstrap Shell (0.2.7)

`examples/Shell` is a real, separately compiled freestanding CABI application, not a proxy for a kernel command registry. The first prototype uses C because it does not require the unfinished C# NativeAOT application runtime. It has a coloured prompt, bounded quoted argument parsing, backspace editing, command history, shell-local exit, and a spawn/wait/close loop for external command names. Full terminal editing, Unicode display-width handling, session/cwd changes, command discovery, help/man and migration of the original C# shell remain outstanding. No system commands have been moved or installed yet.

The draft ProcessSpawn packet contains a 40-byte header, parent stream handles and bounded packed UTF-8 arguments. The trusted provider must resolve the first argument only in `System:/Command`, validate and duplicate authorized handles, and publish a child atomically. ProcessWait returns a 16-byte terminal result. The new console-read feature bit describes a raw UTF-8 byte stream with no service-side echo. None of these new feature bits are advertised by the live kernel yet. The reference dispatcher accepts injected providers; the host integration tests use a simulated provider, not a live OS.

Build the two standalone binaries with Clang/LLD:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\examples\Shell\build.ps1
```

Alternatively use `bash examples/Shell/build.sh`. Output is under `artifacts/shell`. This separate build is not part of `Update.bat build` yet. Neither binary is installed on the System drive or runnable in the current guest. The existing inactive loader deliberately rejects the Shell's unsatisfied required feature mask. Do not change that mask merely to allow it to load.

The intended normal boot path is:

```text
Kernel -> initialise services -> load System:/Command/Shell.elf
       -> isolated user-mode Shell -> launch Command/*.elf -> wait/return
```

Shell owns its prompt, command parsing, history and command discovery. A trusted loader resolves executable files on the System drive. Ordinary commands are independently compiled programs; a file that merely invokes a compiled-in command does not meet the goal. The application ABI provides coloured console output and access to operating system services. Test commands remain separately discoverable under `Command/Tests`; ordinary help omits them. Keep the current in-kernel shell as development/recovery tooling until the external Shell works; do not treat the fallback as completion.

Deferred syscall work is intended to be serviced in normal kernel thread context, not directly from an interrupt-disabled entry stack. The current native state machine assumes serialized ownership and requires a scheduler-held lifetime reference and stable mapping lease for live use; neither is wired to hardware entry yet. No live capability flags are advertised.

CABI must not expose privileged kernel pointers or managed object references. Executable validation, explicit handle rights, per-process memory, bounded buffer validation, safe trap entry and resource cleanup are essential. CABI is not yet frozen or a supported general-purpose runtime. In particular, normal Linux ELF files and standard .NET NativeAOT executables are not automatically compatible.

The temporary administrator diagnostic `cabiimage` prepares an embedded ELF image on real kernel-managed pages, checks cross-page reads/writes and read-only/guard boundaries, builds the initial x86-64 register image, registers the inactive process, exercises synthetic deferred ABI-query, PID-query, invalid-output, unsupported-call and exit requests against its real memory, and retires it via the scheduler without executing. `cabiimage /Users/example.elf` accepts an existing regular ELF file up to 8 MiB on the Users volume. The initial diagnostic profile allows up to 1,024 mapped pages, including a 16-page stack and one startup page; it accepts only argv[0] and zero inherited handles. These are development limits, not final ABI restrictions. The ordinary image diagnostic does not mount or change the System partition; the explicit 0.2.17 System commands above are separate.

## Kernel choices

- **Monolithic:** Current working gen3-style foundation; privileged services execute in kernel space.
- **Microkernel:** Priority development track; minimal privileged mechanisms and isolated service processes communicating via IPC. Full service migration remains unfinished.
- **Hybrid:** Intended combination of isolated services and selected privileged services; planned.
- **Custom:** Intended developer-configured kernel satisfying selected contracts; planned.

The same application binary should work on all conforming kernel types for its CPU architecture and required ABI feature set. This does not mean an x86-64 executable can run directly on ARM64.

## Building and running on Windows

From a prepared checkout with the required .NET SDK, NativeAOT dependencies, Clang/LLVM, Limine and QEMU installed, use PowerShell:

```powershell
# Apply the latest incremental ZIP from the configured Downloads directory.
.\Update.bat

# Apply/build using the current project workflow.
.\Update.bat build

# Run the previous ISO without compiling it again.
.\Update.bat run

# Commit and push permitted source files after verification.
.\Update.bat commit
```

The current update numbering uses `Cosmospolitan-0-2-N.zip`. These archives contain incremental changes, not a standalone full source tree. A clean installation needs a full repository checkout and matching dependencies. Release 0.2.20 adds a System-project build target for the missing CABI public API registration; the updater and internal package-version properties are unchanged. A separately supplied, optional local Git prepare-commit-msg hook can replace the updater’s generic commit subject with matching release-specific notes and a summary of staged source changes. The hook is installed once, preserves custom commit messages, and does not change source staging or push behaviour.

The x64 ISO may be in `output-x64/DevKernel.iso` or `artifacts/bin/DevKernel/debug/cosmos/DevKernel.iso`, depending on the build. The launcher selects an existing ISO for run mode. CPU-aware tests must discover the actual CPU count, not assume a four-CPU guest. Preserve the Users data partition when refreshing the boot partition and back up valuable data before testing storage changes.

## Repository layout

```text
src/
  Common/        Shared kernel, runtime, drivers, build and userland
  x86-64/        x86-64-specific implementations
  ARM64/         ARM64-specific implementations
examples/
  DevKernel/     Development kernel, current shell and diagnostics
  Shell/         Independent native CABI bootstrap Shell
  CSharpKernel/  C# kernel example
  VisualBasicKernel/  Visual Basic kernel example
tests/           Host and guest tests
Docs/ABI/        Application ABI specification
Docs/ReleaseNotes/  Release-specific development notes
```

Paths may continue to evolve. Local updater and build scripts are part of the developer workflow and may not be tracked in the public repository.

## Testing and evidence

Distinguish host tests, cross-compilation, guest build/link, boot, runtime diagnostic results and end-to-end application conformance. None alone proves the others. The ABI host test runner is `tests/Cosmos.Kernel.Contracts.AbiTests/run_native_tests.sh`; the linked freestanding fixture check is `run_linked_fixtures.sh` in the same directory. They require Bash and a C compiler, plus Clang/LLD for the linked fixtures. The managed contract checks are in `Cosmos.Kernel.Contracts.AbiTests.csproj`. The packaged native bridge is generated from canonical ABI sources by `src/Common/Kernel/Cosmos.Kernel.Contracts/Abi/generate_bootstrap_loader.py`; rerun it after changing those sources. The linked fixture test compiles that generated translation unit for both CPU targets and validates both independently linked Shell executables with the exact ELF validator. The native runner also exercises actual Shell logic against the reference dispatcher, with a simulated process/console provider. In 0.2.8 it assembles the fixed hardware fixture, verifies every byte of its RX page, and checks frame and shadow-root preflight without executing privileged instructions on the host. The new host test requires `objcopy` (or `OBJCOPY` set to a compatible tool). ABI feature flags must not be advertised as live kernel capabilities until the implementation is operational.

## Relationship to Cosmos gen3

Cosmospolitan is an independent fork, not an official CosmosOS release. Upstream gen3 already supplies NativeAOT, Limine, managed kernel development and architecture support; these are not Cosmospolitan inventions. Cosmospolitan's focus is selectable kernel architectures, shared interfaces, isolation, independent application execution and developer workflow. See the [upstream project](https://github.com/CosmosOS/Cosmos) for its inherited facilities and documentation. Cosmospolitan is not yet a separately recognised .NET compilation target.

Project: [ProjectLithos/Cosmospolitan](https://github.com/ProjectLithos/Cosmospolitan).

**Licensing:** Preserve upstream BSD 3-Clause notices and the separate licences of bundled or downloaded components. This README does not change any licence.

## Contributing

Contributions with reproducible builds or runtime tests are welcome, especially around ABI integration, process isolation, SMP, memory and architecture separation. Keep completed source changes distinct from local scripts, logs and binary release artifacts. Document known limitations and do not report a proposed or host-only feature as guest-verified.


## 0.2.20 — Build-time CABI API registration

The exact RS0016 declaration reported for `MemoryDiagnostics.PrepareCabiSystemProcess` is now provided to Roslyn by the System project when missing from the local shipped/unshipped API inventories. Existing declarations are preserved; the fallback writes only an intermediate analyzer inventory. If the 0.2.19 helper already registered it, the normal inventory is used. No analyzer is suppressed. No runtime code is changed. Normal `Update.bat build` is sufficient on a prepared checkout. This build-target change has been statically checked; actual MSBuild/Windows compilation remains unverified. Independent Shell execution remains outstanding.


## 0.2.21 — Install the independent Shell binary

The developer reports the 0.2.20 disk-backed ProcessSpawn path works after reinstalling CabiChild.elf. The persistent-disk launcher refresh removed the installed command or made it unavailable. A non-destructive refresh must preserve the existing Command directory (and other non-boot content). The local launcher source is not in the available checkout or update archives; this release does not replace or patch that script.

The actual source-built x86-64 Shell ELF is now installable as `System:/Command/Shell.elf` using the existing private FAT installer. `cabiimage --install-shell` stages and verifies the approved image without overwriting existing files; `cabiimage --shell` reads and compares it, without executing it. Existing `--install-system` remains unchanged in scope. `--process-system` now reports a missing child before launching the parent diagnostic; the worker still independently reads and admits the disk bytes. The source-built ARM64 ELF passes host validation but the protected installation command in this release is for the x86-64 development disk. General application activation, live ABI negotiation and the launcher refresh correction remain outstanding.

Regenerate the approved snapshot after building and validating the actual Shell ELF with `examples/Shell/generate_approved_image.py`. The checked-in generated file is an installation reference, not an alternative execution path.


## 0.2.22 — Preserve the protected System partition on host refresh

The supplied local x64 launcher previously called the boot disk builder's `refresh` command on every boot, which the developer confirmed removed installed System executables. Existing images now use `tools/CosmosBootFileRefresh.cs` through PowerShell 5.1 `Add-Type`. The previous builder is retained for first-time image creation only; the ARM64 ISO path is unchanged.

The host updater compares the four staged boot files against existing files, refuses unsupported or ambiguous FAT32 layouts, and skips all disk writes if their bytes are unchanged. On changes it checks reachable FAT chain ownership before planning updates to the existing kernel, config and EFI loader file. It does not recreate the FAT filesystem, change the MBR, create directories, install missing boot files, or write to Users. A changed Limine BIOS loader is refused pending explicit bootloader migration. The private System command directory is not part of the host write set.

Before any writes, the updater saves the original MBR and complete protected partition plus SHA-256 to a recovery file next to the disk; an incomplete backup or unresolved previous backup prevents refresh. Boot-file readback and FAT chain checks precede backup removal. An exception triggers rollback from the checked backup; a failed rollback retains the file. Recovery is not a crash-atomic transaction; back up the complete QEMU image before first use. If a complete recovery backup remains, close QEMU and run `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\RunCosmos-Qemu.ps1 -RestoreBootPartition` from the checkout. Do not restore if the backup belongs to another disk. A `.creating` backup is incomplete and requires manual inspection.

The exact original launcher was inspected and the changed call sites were checked. The C# helper and PowerShell execution cannot be compiled or run on this Linux authoring host. This release has not been guest-verified. General independent Shell execution remains outstanding; 0.2.21 contains the real Shell ELF installation and readback.


## 0.2.23 — Prepare the actual independent Shell launch context

The developer verified disk-backed child execution after reinstalling CabiChild.elf. The developer subsequently reported that the 0.2.22 boot refresh and the 0.2.23 mapped Shell preparation both worked. The real Shell remains inactive.

`cabiimage --shell` now opens the installed x86-64 Shell through the private protected command store, compares the exact approved bytes and passes that snapshot to the kernel image loader. The native planner has a distinct inactive Shell staging profile accepting the precise Shell-required feature set (bootstrap, write, style, spawn/wait and read). The general legacy diagnostic loader retains its previous feature policy. The staged Shell has its actual RX, RO and RW image segments, zeroed BSS, guarded stack and read-only startup record; stdin is process-local handle 2 and stdout/stderr share output handle 1. The registered launch context retains the required feature mask, initial registers and handle namespace, independently of the kernel's advertised capabilities. The mapped startup record and entry permissions are checked; the inactive process is retired through the scheduler and its physical pages reclaimed. No live user entry is attempted.

A shared native composite-root constructor now supports lower-half application slots other than 128/255, rejects all occupied kernel slots and upper-half user entries, and clears the top-level user bit on kernel mappings. It does not switch CR3; caller ownership and descendant validation remain mandatory. The fixed hardware diagnostic retains its exact two-slot restrictions. The Shell currently links at 0x400000 (slot 0); a live root conflict would need resolution, not replacement of an existing kernel mapping.

Host verification: all seven native regression suites pass under GCC and Clang; linked x64 and ARM64 Shell staging and old-policy rejection pass with both compilers; the changed native probe compiles for freestanding x64. The approved x64 image matches the rebuilt 17,400-byte ELF byte-for-byte. No new public API, disk writes, polling or live feature advertisement. Windows managed compilation, NativeAOT link and guest staging are unverified. The remaining major work is general preemptible user entry, complete context and interrupt-safe privilege transition, general console/command services and actual Shell execution. Progress remains nine of ten scoped diagnostic milestones; not a measure of engineering effort.


## 0.2.24 — IRQ-aware bounded user execution and resumption

The developer reports that the non-destructive boot refresh and mapped Shell preparation both worked. The next live-entry step implements an opt-in interrupt-enabled x86-64 execution profile for the approved bounded diagnostic. `cabiimage --irq` admits a separately assembled, exact 67-byte RX fixture. A finite integer countdown creates an interrupt opportunity; it reads no device, clock or event. The older `--live`, console, input and process paths retain their original IF-masked activation profile.

The temporary IDT uses native private escape gates for ordinary external vectors 32–255. Before activation, every present original gate must match the existing kernel stub, selector and interrupt-gate format with no IST override. A real IRQ captures all fifteen integer registers, RIP, RSP and flags on the supervisor-owned stack. The native path restores and checks kernel CR3, GDT, IDT, TR, segment state, GS anchor and syscall MSRs before delivering the same vector through a software INT in the restored kernel context; the ordinary handler owns EOI. No hardware IRQ is acknowledged in the private gate. The worker resumes the same syscall phase with RCX/R11 and condition flags preserved; validate exact interrupted instruction boundaries and normalize owned page-table A/D bits before resumption. Native return code 3 is an IRQ continuation, not a syscall. A success requires at least one captured and delivered interrupt, three validated syscalls and exit 42. The first vector and total are logged; `-1600` indicates successful fixture completion without observed interrupt delivery. Native reason 44 refuses incompatible IDT gates.

Host evidence: all seven native test suites pass with GCC and Clang including independently assembled IRQ fixture validation and rejected malformed resumes. Both linked Shell ELF checks pass; the changed probe compiles with GCC and Clang for x64 and Clang for ARM64 (pure helper portion). All 224 native escape/replay pairs were checked in the x64 object bytes. An unchanged repository header was restored only in the temporary test tree. Windows compilation, real interrupt delivery/replay, scheduler preemption and QEMU execution of this new mode are unverified. The diagnostic is BSP-only, trusted integer-only, does not change the installed Shell or persistent storage, does not expose a live feature bit, and does not establish arbitrary application isolation. Full xstate and FS/GS policy, user fault recovery, general memory/return validation and scheduler-owned user context remain required before general execution. NMI/MC/DF still fail-stop in the temporary native window. The original in-kernel Shell remains available. Nine of ten scoped milestones remain verified; this is not an engineering-effort estimate.


## 0.2.25 — Execute the approved independent Shell

The previous IRQ handoff is guest-confirmed by the 34-interrupt log. Introduce a separate live Shell mode within the existing scoped process API, keeping all previous diagnostic paths and the inactive Shell preparation command. Independently compare the kernel-owned private ELF snapshot to the exact approved 17,400-byte build, lease the image and native workspace, validate both RX leaves and reject any occupied kernel root slots. Preserve x87/SSE via private FXSAVE/FXRSTOR areas on every user entry, syscall, interrupt or ordinary user fault. The original kernel context is restored before IRQ replay or provider dispatch. The user stack remains guarded and the entry path accepts only known Shell syscall return addresses or hardware-captured in-range IRQ continuations. The original kernel GS remains installed and arbitrary code is not admitted.

Execute the actual Shell program's variable-length syscall loop through the existing deferred ticket engine. Supply its scoped input, output and style services, monotonic clock and asynchronous child spawn/wait/close using the existing disk reader. ProcessExit records the code and prevents resumption; retire the process and release leases, and restore the original console colours. The original DevKernel console remains the caller and resumes after exit. The existing fixed process diagnostic still accepts its original packet and deadline convention; the live Shell uses its actual startup handles and UINT64_MAX indefinite wait. Only CabiChild (or cabichild) is admitted, no arbitrary names or arguments, no embedded fallback. No new public API signature, polling mechanism or host disk-writing tooling. The E1000E driver's existing 10-ms polling was separately visible in the supplied log; this release does not change that driver.

Host results: seven native suites with GCC and Clang, linked ELF validation for x86-64 and ARM64, actual freestanding x64 probe compiled by both compilers with zero warnings/errors, rebuilt x64 Shell exactly equal to both approval copies. An unchanged GitHub header was reconstructed in the temporary native test tree only. The managed build, native linking on Windows, SIMD context transfer on real traps, actual Shell execution and runtime resource cleanup are not verified here.


## 0.2.26 — Resolve live Shell address-space collision

The reported `-3043` maps to native merge refusal 43: a user root entry conflicts with a populated kernel slot other than 128 or 255. The old Shell uses slot 0; the native protection correctly refused activation. The x64 Shell is now linked into slot 128 using position-independent code with a static ET_EXEC link, leaving ARM64 at its existing base. Update native entry, syscall return, RX leaf and TLB invalidation checks and both independent byte approval references. A regression reproduces the original slot-0 conflict and checks the relocated root retains the kernel mapping. The administrator installer only migrates the byte-identical previous approved Shell and saves it as `SHELL.OLD`, verifies staged and backup images and attempts rollback if publishing fails. FAT rename is not crash atomic: back up the disk first. No other command or partition is modified. Host native suites and linked ELF validation passed under GCC and Clang; managed build and guest migration/execution remain unverified. Nine of ten scoped development milestones are verified.


## 0.2.27 — Named key translation for independent Shell input

The 0.2.26 guest screenshot and serial log confirm the relocated approved ELF is running and receives printable keyboard input. Enter and Backspace fail because the bridge only consumes KeyChar; the existing console uses named virtual keys and may supply a zero or non-control KeyChar. Translate Enter to CR, Backspace to BS, Tab to TAB and Delete to DEL before filtering ASCII bytes. The current end-of-line editor interprets DEL as backward erase, not forward deletion. Preserve intercept=true, one-byte reads, output preflight and event-driven waiting. The previously approved Shell ELF and its migration backup are unchanged. Native host Shell regressions exercise CR/LF submission, both erase bytes, edited child commands, history and exit; managed bridge compilation and live guest verification remain outstanding. No new public API or memory allocator change. The original -3043 refusal concerns virtual mapping collision rather than double allocation of physical frames.

## 0.2.28 — Preserve child execution failure status

The independent Shell submits commands, displays history and exits in the guest; `cabichild` reports -13 from ProcessWait. Check the protected child file before Shell entry and report missing or altered images without automatic writes. The worker reads a fresh snapshot and independently verifies it. Missing lookup, invalid executable and store busy statuses now survive the trusted callback and wait path; genuine allocation exceptions propagate to the worker; private native diagnostics remain in serial output. A null callback result remains an I/O failure. No embedded fallback, public API change or new polling. If missing, explicitly run `cabiimage --install-system` in the original administrator console. The Shell binary is unchanged.

## 0.2.31 — Common Shell userland service bindings

The extracted managed Shell Core now has CABI userland service bindings for startup, console colours and text, structured input/cursor control, asynchronous process spawn/wait/close and process exit. The new `src/Common/Shell/Userland/CommonShell.Userland.props` links the same Core sources as DevKernel, plus the managed CABI client/host. The native platform trap shim builds for x86-64 and ARM64. Draft ConsoleEditing bit 10 and calls 0x0306–0x0309 are allocated in the registry; the reference dispatcher validates provider availability, output ranges and records. The x64 provider uses the existing session wait, semantic key translation and cursor operations; its new calls remain gated on future executable admission. Legacy raw stream and approved C Shell remain unchanged; no ConsoleEditing/ManagedRuntime feature advertisement is enabled. The managed common Shell is not yet linked to a working CABI managed runtime. Native regression tests and cross-architecture linked ELF checks passed; managed host and guest compilation are unverified. Four of eight source-level implementation milestones complete (50%); remaining managed userland runtime/compilation, configuration, functional equivalence and retirement of the bootstrap. Do not reinstall the existing Shell.elf.

## 0.2.32 — Shared managed application entry and freestanding build boundary

Add `examples/ManagedShell/ManagedShell.csproj`, an ordinary managed IL target source-linking the extracted Shell and the CABI bindings. The application entry registers session-local help, history and exit, uses the shared editor and dispatcher, and preserves the last child exit status. A native x64/ARM64 startup bridge checks draft ABI features and startup geometry before handing off to an explicitly supplied application-local managed runtime. A cross-link driver requires runtime and AOT objects and a runtime-specific linker script, validates the candidate with the canonical ELF validator, and never installs or admits it. Ordinary host publishing is refused. This is not a working managed ELF: the independent user-mode managed runtime, actual AOT objects, runtime-specific linker layout, general loader admission and guest validation remain outstanding. Existing kernel and C bootstrap binaries are unchanged. The eight-milestone checklist remains at four implemented (50%), with the fifth advanced but incomplete. See [managed target documentation](examples/ManagedShell/README.md) and [0.2.32 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-32.md).

### 0.2.33 — Application-local runtime foundation

The shared [CABI runtime foundation](src/Common/Runtime/CabiRuntime/README.md) now supplies freestanding native memory primitives, checked aligned allocations, explicit-root non-moving reclamation and ordered runtime initialization with reverse teardown for x86-64 and ARM64. Its initial fixed arena is mapped by the application loader, not allocated directly from the kernel heap. The archive build requires a real compiler-specific engine at final link; it is not yet NativeAOT-compatible and does not enable managed execution. Existing Shells and boot configuration are unchanged. See [0.2.33 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-33.md).


## 0.2.34 — Shared C# runtime extraction

The runtime direction is now explicitly C#-first: reuse the existing kernel runtime in common sources with separate privileged and application-local bindings. `src/Common/Runtime/ManagedRuntime/RuntimeObjectLayout.cs` is source-linked into the existing kernel Core project and application runtime foundation. Existing fixed/array/string allocation exports use checked object sizes, and pre-GC object initialization uses the shared header writer. The existing kernel collector, its synchronization and startup remain intact. A C# bootstrap arena and lifecycle coordinator provide application-side foundations only; the NativeAOT metadata/GC engine and freestanding managed entry are not implemented. The 0.2.33 C heap is a reference/test foundation, not the intended production runtime. No new ELF admission or boot changes. See [0.2.34 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-34.md) and [managed runtime notes](src/Common/Runtime/ManagedRuntime/README.md). Four of eight scoped Shell milestones remain implemented (50%); the fifth is incomplete. Managed build and guest validation are outstanding.

## 0.2.35 — Runtime allocation diagnostic correction

The 0.2.34 Windows build reached the kernel Core project and failed with two CA2201 errors: the runtime allocation size helpers explicitly throw the runtime-reserved OutOfMemoryException. The SDK built with zero warnings/errors, the package build reported zero warnings and two errors, and the source-integrity check passed. The two intentional throw statements now have individual, documented CA2201 exceptions with the rule restored immediately afterward. The allocation size guards, exception type, C# runtime source sharing, existing collector and all other warnings-as-errors are unchanged. No ELF, public API or boot changes. Rebuild with `Update.bat build`. Windows and guest verification of the correction remain outstanding. See [0.2.35 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-35.md).

## 0.2.36 — Shared C# garbage-collection algorithms and application runtime foundation

Extract the kernel collector's NativeAOT GCDesc traversal (fixed reference series and repeated value-type series), mark-bit manipulation and GC-enabled header publication into shared C# source. The kernel retains its existing mark stack, root scanning, locks, allocations, sweep and SMP/finalization policy. A bounded application-side heap uses the same object layout/mark/reference algorithms with disjoint caller-owned storage, exact object-start tracking, checked allocation and deterministic reuse. A generation-tagged handle table supports explicit strong/pinned roots, weak clearing and dependent reachability. Collection refuses invalid references without reclaiming storage and uses explicit roots only. This does not supply a real NativeAOT runtime engine: metadata binding, compiler entry/exports, module initialization, real stack roots, exceptions and scheduler integration are outstanding. The C runtime reference fixture and approved independent Shell ELF remain unchanged.

The managed host harness includes descriptor and application heap tests, a 64-round deterministic graph soak, and a PowerShell runner that builds the source library and test project with warnings treated as errors before running. No local .NET SDK was available; the new managed tests and guest validation are not yet verified. Four of eight scoped Shell milestones remain implemented (50%); the fifth advances but is not yet complete. See [0.2.36 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-36.md).

## 0.2.37 — Lifecycle teardown compilation correction

The developer's standalone runtime test build reports CS1003 at RuntimeLifecycle.cs:47, where a cast directly precedes a pre-decrement. Separate the decrement from the enum cast. Teardown still processes successfully completed initialization stages in reverse order; no collector, runtime semantics, warning policy, test runner, boot or ELF changes. Requires 0.2.36. Re-run the managed runtime host tests after applying this incremental release. The correction has been inspected and ZIP integrity checked; the local .NET SDK is still unavailable, so a successful Windows build and test execution remain unverified.

## 0.2.38 — Shared module startup and transactional managed GC statics

The developer's 0.2.37 host transcript confirms the source library and test runner both build successfully and the descriptor, allocator, handles, explicit-root heap and prior lifecycle tests pass. Build on that verified baseline with a shared 64-bit NativeAOT ReadyToRun module-section lookup and relative-pointer decoder; the existing kernel uses the same trusted helpers without changing its initialization/GC policy. Add a bounded mapped-image registry, validated two-phase initializer plan and reversible module-host bindings. The application-side static-base binder uses compiler-style tagged GCStaticRegion cells and a trusted fixed MethodTable adapter to allocate and prepare static bases, then publish their actual root cells transactionally. Unpublished bases are rolled back on failure, and quiescent unbinding removes roots and restores compiler words. Static roots are read fresh on collection and combined with explicit roots. The standalone harness supplies tests for both pointer encodings, malformed metadata, invalid initializer targets, callback failures, atomic static allocation, primitive preinitialization, reference refusal and module-root retirement. The real compiler-specific TypeManager/MethodTable adapter, live initializer invocation, thread statics, frozen roots, precise stack roots, exceptions and freestanding executable integration remain outstanding. No ELF or native C runtime change. The new 0.2.38 managed tests/Windows build are not yet executed in the authoring workspace. Four of eight scoped Shell milestones still complete (50%); the fifth is further advanced but incomplete. See [0.2.38 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-38.md).

## 0.2.39 — NativeAOT metadata admission and thread-owned application roots

The developer reports that 0.2.38 worked. This update connects compiler-shaped .NET 10 MethodTables (including the short synthetic GC-static layout) to the common application heap, introduces bounded, generation-checked thread root frames, and combines the static cells, parked-thread snapshots and existing runtime handles in one collection. A concrete static-binding startup adapter replaces mock-only binding in the end-to-end host fixture. Runtime allocation policy, root registration, module lifecycle and collection remain C#. The native ELF bootstrap and the default Shell are unchanged. The tests exercise both relative and absolute module pointer modes. The authoring workspace does not have a .NET SDK; the new suite must be built and run on the developer's host before claiming success. See [0.2.39 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-39.md).

## 0.2.40 — NativeAOT pipeline audit and shared runtime extraction

Development now prioritises reusing the existing NativeAOT compiler and runtime rather than constructing a separate managed engine. [NativeAOT Runtime Reuse Audit](Docs/Architecture/NativeAot-Runtime-Reuse-Audit.md) maps existing compiler tools, runtime implementations, host dependencies, and the CABI ELF boundary. The kernel SDK imports its original host and runtime pack resolution from reusable files. The kernel's actual GCInfo decoder, x64 and ARM64 register layouts, C# mathematics and compiler attributes move into a common source manifest that both the kernel and the managed application runtime source library compile. Only GCInfo overflow logging moves to a host callback; the kernel preserves the original diagnostic. Windows host tests can select either metadata architecture. The 0.2.39 experimental allocation/root fixtures are included as a cumulative overlay for 0.2.38 users; development of an independent collector is paused. The existing kernel heap, CABI bootstrap and default Shell remain intact. This is not yet a freestanding application SDK or proof of execution. See [0.2.40 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-40.md).


## 0.2.41 — Retire the duplicate runtime and reuse the actual unwinder

The developer reported that 0.2.40 worked and explicitly requested removal of the
superseded duplicate runtime implementations. This release stops compiling the
experimental C# application allocator, handles, root tables, collector and
startup engine. It also retires the earlier experimental C heap/bootstrap/archive
builder and their dedicated tests. The managed-Shell handoff contract and CABI
loader, trap shims, existing native bootstrap Shell, kernel GC, actual metadata
and shared managed Shell are retained. Historical release paragraphs above describe
their original releases, not additional supported runtime engines today.

The same original kernel DWARF CFI interpreter, register-rule model and
architecture profiles now compile through the shared NativeAOT source manifest.
Method lookup separates trusted image section bounds from the kernel linker
bridge. Kernel exception dispatch and precise GC retain their original call
signatures. This is source reuse, not proof of normal managed CABI execution.

Run the explicit retirement command after installing this overlay (see
[0.2.41 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-41.md)); the updater
only overlays files. The command verifies and backs up each listed file before
deletion. Then build/test both metadata variants. No new ELF installation is needed.


## 0.2.42 — Real TypeManager, metadata, module startup and GC segment reuse

This large extraction is based on the developer's committed 0.2.41 baseline
(`eab1c435be75477d44da25020fc561be7732afe3`). The real ReadyToRunHeader,
ModuleInfoRow and TypeManager definitions are now common source, removing the
duplicate header/row structures from the bounded metadata reader. The original
NativeAOT MethodTable partial, casting, generic variance and native-format
metadata readers and formatter are shared by the engine manifest; the kernel
still links the same upstream .NET MethodTable and compiler constants.

The actual module registration exports and initializer implementation use a
kernel host binding for linker sections, heap allocation, pinned GC statics,
frozen registration, logging and exception handling. The existing single-image
kernel policy and startup order remain unchanged. The GC's actual segment,
brick-table, object header, handle slots and segment manager are extracted;
kernel pages and handle-store synchronization remain the current services.
The two runtime manifests distinguish source that can be checked as ordinary
host IL from a live NativeAOT engine that requires genuine host bindings.

See [0.2.42 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-42.md) for
build, verification and marker cleanup. This update does not supply a complete
application SDK or allow general managed ELF execution yet.


## 0.2.43 — Preserve analyzer configuration after runtime relocation

The developer's 0.2.42 Windows build reported 432 errors in Kernel.Core:
296 IDE0011, 63 IDE0060, 72 nullable diagnostics and one CA2201.
The original relocated NativeAOT metadata/TypeManager mirror sources were
already treated as generated code by the kernel's root EditorConfig rules.
The managed module initialization allocation-exception path had its own
CA2201 exception in the original Runtime/.editorconfig.

Both file-specific policies are now carried with the relocated sources
in NativeAot/.editorconfig. All new shared runtime algorithms and all other
repository source retain the existing warnings-as-errors policy.
No runtime implementation, SDK, source membership or generated reader bytes
change in this correction. See [0.2.43 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-43.md).

## 0.2.44 — Extract the actual garbage collector

After the developer confirmed the 0.2.43 analyzer repair worked, this release
extracts the existing mark-and-sweep collector itself into
`src/Common/Runtime/NativeAot/GC/`. The canonical source now includes the live
allocation policy, free lists, marking, sweeping, pinned and frozen heaps,
handle stores, TLAB policy, finalizer registry and queue, interior-root
resolution and common heap metrics. It uses the existing NativeAOT object
layout and compiler metadata rather than the retired experimental app GC.

The kernel remains the owner of physical pages, IRQ masking and restoration,
SMP collector ownership and world-stop scopes, page classification, thread
enumeration, saved-register capture, stack unwinding and finalizer-thread
coordination. The new kernel adapter binds the existing services; it does not
add another collector or change the GC's single-generation/non-moving policy.
Seven old standalone implementation files become empty relocation markers;
five kernel partials retain the actual platform bindings. Run the optional
exact-marker retirement helper only after a successful Windows build.

The engine still needs a freestanding application host, per-executable module
and root metadata, native thread context integration, CABI OS services and
real application link/guest testing. The ordinary host IL tests deliberately
do not compile the live collector against a substitute managed heap. See
[0.2.44 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-44.md) for checks.

## 0.2.45 — GC host spinlock compile correction

The 0.2.44 Windows Packages.slnx build reported CS0104 in NativeAotGcHost.cs:
the unqualified SpinLock type was ambiguous with System.Threading.SpinLock.
Source integrity passed and the compiler reported zero warnings and one error.
The adapter now explicitly declares the existing Scheduler.SpinLock, matching
the kernel's original collector and handle store declarations. This preserves
IRQ-safe acquisition, scope lifetime and unlock/interrupt restore ordering.
No collection policy or runtime source membership changes. The next Windows
build is required to confirm the complete compiler and analyzer result.
See [0.2.45 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-45.md).

## 0.2.46 — Shared exception dispatcher and NativeAOT exports

The developer confirmed that 0.2.45 built. This update source-links the
original two-pass exception dispatcher, exception state and clause types,
both architecture-specific register projections, precise GC frame walk,
object/array allocation exports, boxing/unboxing, GC statistics and
allocation/reference helpers from the shared NativeAOT tree. The original
bounded runtime event ring is linked into both the real engine and the IL-only
regression harness. The actual compiler-visible namespaces, exported symbols
and signatures are preserved; no second .NET runtime is introduced.

The native funclet imports and live register capture, scheduler-owned exception
state, fail-fast behaviour, explicit-root reporting stubs and other
kernel-only compatibility entry points remain in their original kernel
partials. The new NativeAotExecutionHost adapter delegates to the same
bootstrap allocator, memory operations, diagnostics and RAM capacity. An
application host must provide its own equivalent services and implement
missing native transition and root-registration obligations instead of
assuming that kernel stubs are a general managed application runtime.

Seven old files become exact relocation markers, with a dedicated backup and
retirement utility. The engine source manifest selects the x64 or ARM64
exception projection, never both. The existing narrow analyzer rules for CLR
exception construction and native exported signatures accompany the files.
See [0.2.46 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-46.md) for the
Windows verification steps and new tests.

0.2.60 fixes restore-time patcher task registration while retaining consolidated compiler/linker logs and separate patcher logs.

0.2.61 adds process-local crash diagnostics, loader-provided module identity and initial-thread exit callbacks. Seven previously reported linker symbols remain to be addressed; Windows compilation and guest execution are unverified.

0.2.62 adds the single-context native transition tracker and GC poll/trap exports. One previously reported linker symbol, RhGetCurrentThreadStackTrace, remains intentionally unresolved. Windows NativeAOT ABI and guest execution remain unverified.

0.2.63 adds the managed stack-trace export using the shared CFI engine with bounded stack reads. All 34 original linker symbols are now addressed in source; Windows final linking and guest execution remain unverified.
