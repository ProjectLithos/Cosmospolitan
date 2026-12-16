# Cosmospolitan

**A multi-kernel development fork of [Cosmos gen3](https://github.com/CosmosOS/Cosmos)** — a .NET-based operating-system construction kit.

Cosmospolitan aims to let developers build operating systems using monolithic, microkernel, hybrid or custom kernel architectures, while retaining the managed-language development experience of Cosmos. Common application interfaces should work independently of the selected kernel architecture.

**Development update: 0.2.5 — 16 December 2026.** CABI (Cosmospolitan Application Binary Interface) is independently versioned as **1.0 Draft 1**. The current development priority is an application execution system, with **Shell as the first application to be separated from the kernel**. The original DevKernel shell remains the working development/recovery environment until the external shell is proven usable.

> Experimental development project. Successful builds and specific diagnostic passes are not a guarantee of production readiness. The native ABI loader has passed host checks. The managed image-preparation adapter uses the existing physical-page account and page-table builder. The developer reported the 0.2.4 build correction worked. Release 0.2.5 adds initial register construction, inactive process registration and scheduler-owned retirement; its Windows build and guest diagnostic are not yet verified. Live application execution is not enabled.

## What we have now

| Area | Current state |
| --- | --- |
| Build and boot | Windows .NET/NativeAOT build, ELF linking, Limine ISO generation and x86-64 QEMU boot have been demonstrated. |
| Source architecture | Reorganised into shared `src/Common`, `src/x86-64` and `src/ARM64` components, with kernel-type separation in development. |
| SMP | Native AP startup, detected CPU topology, per-CPU state, TSS/exception stacks, managed scheduling and GC coordination work, with specific diagnostic passes reported during development. General workload and hardware coverage remain incomplete. |
| Memory management | Physical-frame ownership/reclamation, user mappings, virtual address-space roots, mapping/protection diagnostics, TLB coordination, demand paging, file-backed mappings, fault handling and saved user context are under development with passing guest diagnostics reported. General process isolation, lifetime and concurrency guarantees are not established solely by those tests. |
| User-mode execution | Fixed Ring 3 transition, context and fault/resume diagnostic paths exist; unrestricted schedulable user processes are not yet supported. |
| IPC | Architecture-neutral CIPC frame codec, mailbox and worker messaging infrastructure; production service isolation and authenticated kernel transport are unfinished. |
| Storage | VFS and FAT infrastructure; protected boot/system partition and separately persistent Users data volume in the Windows/QEMU development profile. |
| Console and shell | Working in-kernel DevKernel shell, command history, editing, virtual consoles, diagnostic commands and colour facilities. 0.1.67 introduced a colour/privileged disk-Lua command foundation; its guest behaviour has not been independently verified here. |
| CABI | Common C/C# contracts, draft syscall identifiers, architecture-specific application trap stubs, reference syscall dispatcher, x64 entry/return foundation, static ELF validator/transactional loader and application startup record builder. Native host and cross-compilation checks have passed. A native/managed bridge connects the validator to process-owned pages. Release 0.2.5 adds inactive launch context ownership and retirement through the scheduler; the new guest path remains unverified. |
| Drivers and services | Inherited gen3 drivers, graphics, network, storage and other facilities; support varies by architecture and configuration. |

The source repository baseline inspected for this update is commit `6bed6606f1893da854070e75d845fec43dcc8166` (0.2.4). The developer reported the corrected 0.2.4 build worked. The changes in 0.2.5 have not yet been built or booted on Windows. See the [release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-3.md) for the image preparation implementation. See [0.2.4 repair notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-4.md) for the Windows build correction and [0.2.5 release notes](Docs/ReleaseNotes/RELEASE-NOTES-0-2-5.md) for the new scheduler-owned context.

## What we are currently working on

### Application execution and CABI

The [CABI specification](Docs/ABI/CABI-1.0-Draft-1.md) defines a common application contract for every supported kernel type, with System V AMD64 and AAPCS64 architecture bindings. ELF64 is the initial executable format. Applications use fixed-width records, opaque handles and syscalls rather than direct access to kernel C# objects.

| Milestone | Status |
| --- | --- |
| Common ABI definitions and generated C/C# constants | Draft implemented; Cosmos.Kernel.Contracts compiled and packed on Windows in the 0.2.3 build |
| x86-64 syscall entry, register handling and reference dispatcher | Native source and host checks implemented; not activated |
| ELF64 validation and segment preparation, startup argv/envp | Native reference implementation; host and linked x64/ARM64 fixture validation passed |
| Native/managed loader bridge and inactive x64 process image | Implemented in source: final-permission segments, zeroed BSS, read-only startup, guarded NX stack, process-owned frame cleanup; native bridge host/cross-compile checks passed; 0.2.3 analyzer errors corrected in 0.2.4; successful build reported by developer |
| Inactive scheduler-owned application contexts | 0.2.5: build initial register state, transfer image ownership to process registry and retire through scheduler; managed guest verification pending |
| Live process loader, scheduler activation, safe IRQ/NMI and syscall activation | Outstanding; no application is yet runnable |
| Process spawn/exit/wait, console I/O, memory, filesystem and IPC service integration | Pending live kernel bindings |
| Independent executable loaded from protected System storage | Pending guest demonstration |
| C# application NativeAOT runtime and SDK | Pending |
| Independent Shell executable | First migration target; pending |
| Remaining disk-resident commands, dynamic help/man, command metadata | After independent Shell |
| ARM64 live syscall and execution support | Pending architecture implementation and guest tests |

The intended normal boot path is:

```text
Kernel -> initialise services -> load System:/Command/Shell.elf
       -> isolated user-mode Shell -> launch Command/*.elf -> wait/return
```

Shell owns its prompt, command parsing, history and command discovery. A trusted loader resolves executable files on the System drive. Ordinary commands are independently compiled programs; a file that merely invokes a compiled-in command does not meet the goal. The application ABI provides coloured console output and access to operating system services. Test commands remain separately discoverable under `Command/Tests`; ordinary help omits them. Keep the current in-kernel shell as development/recovery tooling until the external Shell works; do not treat the fallback as completion.

CABI must not expose privileged kernel pointers or managed object references. Executable validation, explicit handle rights, per-process memory, bounded buffer validation, safe trap entry and resource cleanup are essential. CABI is not yet frozen or a supported general-purpose runtime. In particular, normal Linux ELF files and standard .NET NativeAOT executables are not automatically compatible.

The temporary administrator diagnostic `cabiimage` prepares an embedded ELF image on real kernel-managed pages, checks cross-page reads/writes and read-only/guard boundaries, builds the initial x86-64 register image, registers the inactive process and retires it via the scheduler without executing. `cabiimage /Users/example.elf` accepts an existing regular ELF file up to 8 MiB on the Users volume. The initial diagnostic profile allows up to 1,024 mapped pages, including a 16-page stack and one startup page; it accepts only argv[0] and zero inherited handles. These are development limits, not final ABI restrictions. The System partition is not mounted or changed by this diagnostic.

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

The current update numbering uses `Cosmospolitan-0-2-N.zip`. These archives contain incremental changes, not a standalone full source tree. A clean installation needs a full repository checkout and matching dependencies. The current update does not alter the build system, updater or internal package-version properties. A separately supplied, optional local Git prepare-commit-msg hook can replace the updater’s generic commit subject with matching release-specific notes and a summary of staged source changes. The hook is installed once, preserves custom commit messages, and does not change source staging or push behaviour.

The x64 ISO may be in `output-x64/DevKernel.iso` or `artifacts/bin/DevKernel/debug/cosmos/DevKernel.iso`, depending on the build. The launcher selects an existing ISO for run mode. CPU-aware tests must discover the actual CPU count, not assume a four-CPU guest. Preserve the Users data partition when refreshing the boot partition and back up valuable data before testing storage changes.

## Repository layout

```text
src/
  Common/        Shared kernel, runtime, drivers, build and userland
  x86-64/        x86-64-specific implementations
  ARM64/         ARM64-specific implementations
examples/
  DevKernel/     Development kernel, current shell and diagnostics
  CSharpKernel/  C# kernel example
  VisualBasicKernel/  Visual Basic kernel example
tests/           Host and guest tests
Docs/ABI/        Application ABI specification
Docs/ReleaseNotes/  Release-specific development notes
```

Paths may continue to evolve. Local updater and build scripts are part of the developer workflow and may not be tracked in the public repository.

## Testing and evidence

Distinguish host tests, cross-compilation, guest build/link, boot, runtime diagnostic results and end-to-end application conformance. None alone proves the others. The ABI host test runner is `tests/Cosmos.Kernel.Contracts.AbiTests/run_native_tests.sh`; the linked freestanding fixture check is `run_linked_fixtures.sh` in the same directory. They require Bash and a C compiler, plus Clang/LLD for the linked fixtures. The managed contract checks are in `Cosmos.Kernel.Contracts.AbiTests.csproj`. The packaged native bridge is generated from canonical ABI sources by `src/Common/Kernel/Cosmos.Kernel.Contracts/Abi/generate_bootstrap_loader.py`; rerun it after changing those sources. The linked fixture test compiles that generated translation unit for both CPU targets. ABI feature flags must not be advertised as live kernel capabilities until the implementation is operational.

## Relationship to Cosmos gen3

Cosmospolitan is an independent fork, not an official CosmosOS release. Upstream gen3 already supplies NativeAOT, Limine, managed kernel development and architecture support; these are not Cosmospolitan inventions. Cosmospolitan's focus is selectable kernel architectures, shared interfaces, isolation, independent application execution and developer workflow. See the [upstream project](https://github.com/CosmosOS/Cosmos) for its inherited facilities and documentation. Cosmospolitan is not yet a separately recognised .NET compilation target.

Project: [ProjectLithos/Cosmospolitan](https://github.com/ProjectLithos/Cosmospolitan).

**Licensing:** Preserve upstream BSD 3-Clause notices and the separate licences of bundled or downloaded components. This README does not change any licence.

## Contributing

Contributions with reproducible builds or runtime tests are welcome, especially around ABI integration, process isolation, SMP, memory and architecture separation. Keep completed source changes distinct from local scripts, logs and binary release artifacts. Document known limitations and do not report a proposed or host-only feature as guest-verified.
