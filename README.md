# Cosmospolitan

**A multi-kernel development fork of [Cosmos gen3](https://github.com/CosmosOS/Cosmos)** — a .NET-based operating-system construction kit.

Cosmospolitan aims to let developers build operating systems with a choice of **monolithic**, **microkernel**, **hybrid**, and eventually **custom** kernel architectures, while retaining the managed-language development experience of Cosmos.

> **Development status:** Experimental. The x86-64 DevKernel has been built into an ELF and bootable ISO and launched in QEMU on Windows. This is **not** a claim that the microkernel, all kernel variants, every driver, or the entire .NET runtime is production-ready. Features described as *planned* below are not complete.

## How is Cosmospolitan different from the original Cosmos?

Cosmospolitan is based on **Cosmos gen3**, not the older IL2CPU-based Cosmos gen2. Gen3 already uses the official **.NET NativeAOT** toolchain, Limine, and supports C# and Visual Basic kernels as well as x64 and ARM64 targets. These are **upstream capabilities**, not Cosmospolitan inventions.

| Area | Original Cosmos gen3 | Cosmospolitan |
| --- | --- | --- |
| Primary design | Managed-language bare-metal kernel construction kit | Extends the kit toward selectable **monolithic, microkernel, hybrid and custom** kernel designs |
| Kernel architecture | Established gen3 kernel/runtime and driver framework | **Monolithic path retained**; microkernel isolation and service separation **under active development**; hybrid/custom **planned** |
| Source organisation | Original Cosmos project structure | Reorganised into **`src/Common`**, **`src/x86-64`** and **`src/ARM64`** to clarify common vs. architecture-specific code |
| .NET compilation | **NativeAOT**, already supported upstream | Retains upstream NativeAOT and adds integration and debugging work for the evolving kernel architecture; **not yet a separately recognised .NET target** |
| CPU and scheduling | Gen3 scheduler and architecture-specific interrupt facilities | Additional **SMP diagnostics** and work on multiple processors, AP startup, per-CPU state and safe managed-runtime handoff; full microkernel scheduling still being validated |
| Kernel tests | Upstream build and kernel test projects | Additional SMP preflight and diagnostic commands; goal is a comprehensive, additive test harness, **not yet a guarantee of complete test coverage** |
| Windows workflow | Standard Cosmos/.NET project build tooling | `Update.bat` for **incremental updates**, build, **run an existing ISO without recompiling**, and source commit/push |
| QEMU and storage | Upstream tooling and kernel examples | Current Windows DevKernel workflow uses QEMU with **four configured virtual CPUs** and a **persistent disk**; the user-data partition is intended to survive boot-partition refreshes |

The focus is **kernel architecture and developer workflow**, rather than claiming to have rewritten or replaced features inherited from the original project. Features such as networking, graphics, filesystems, devices and languages should be attributed to upstream unless a specific Cosmospolitan change is documented.

## Kernel choices and progress

- **Monolithic:** The existing Cosmos gen3-style kernel path is the current working foundation.
- **Microkernel:** The priority development track. The intended direction is minimal privileged kernel responsibilities, isolated services, explicit inter-process communication (IPC), protected address spaces and carefully controlled scheduling. Diagnostic infrastructure exists; end-to-end isolation and services are **not yet complete or verified**.
- **Hybrid:** Planned kernel option combining microkernel-style separation with selected in-kernel facilities.
- **Custom:** Planned facility for developers to choose and combine kernel capabilities. Its selection interface and compatibility checks are still to be completed.

The project's goal is to support these choices without forcing every OS built with the kit to use the same console, filesystem or service model.

## What is currently demonstrated?

In the Windows development configuration, the update/build pipeline has demonstrated:

- Building the Cosmos SDK and local packages, including architecture-specific NuGet assets.
- Compiling the x86-64 DevKernel, linking its ELF, and creating a Limine boot ISO.
- Booting the development kernel under QEMU.
- A shell with diagnostic commands, including SMP-related inspections.
- Launching an already-built ISO without rebuilding source via `Update.bat run`.

**An ISO build is not proof of full runtime correctness.** SMP concurrency, garbage collection during multi-CPU activity, user/kernel isolation, filesystem persistence and the planned kernel variants require further tests.

## Building and running on Windows

This section describes the **current project development workflow**, not a one-click public installer. The source tree requires its build dependencies and tools, including .NET SDK, NativeAOT packages, Clang/LLVM, Limine and QEMU. Exact versions and acquisition steps should be checked against the repository's build configuration and setup scripts.

From the root of a prepared Cosmospolitan checkout, open PowerShell:

```powershell
# Install incremental Cosmospolitan-0-0-N.zip updates found by the updater.
.\Update.bat

# Build the SDK/packages and DevKernel ISO.
.\Update.bat build

# Run the last generated ISO in QEMU WITHOUT compiling it again.
.\Update.bat run

# Stage and push permitted project files (requires a configured Git identity
# and write access to the configured GitHub remote).
.\Update.bat commit
```

The current ISO output may be found at `output-x64/DevKernel.iso` or in `artifacts/bin/DevKernel/debug/cosmos/DevKernel.iso` depending on which build stage completed. The updater's run mode selects a prebuilt ISO and uses the configured QEMU launcher.

**Important:** The updater's ZIP files are incremental patches, **not** a complete source checkout. A clean installation needs a complete repository checkout and the matching prerequisites. Do not replace a developer's working tree with an incremental ZIP alone.

The default QEMU development image includes a boot partition and a separate persistent **Users** data partition. The launch workflow refreshes the boot partition as needed and should not format or recreate the Users partition. Back up valuable data before experimenting with new storage code.

## Repository layout

```text
src/
  Common/        Shared kernel, runtime, drivers, build tools and userland
  x86-64/        x86-64-specific kernel and native implementations
  ARM64/         ARM64-specific components
examples/
  DevKernel/     Development kernel, shell and diagnostic commands
  CSharpKernel/  C# kernel example
  VisualBasicKernel/  Visual Basic kernel example
tests/           Host and kernel-level tests
tools/          Update, dependency, build and QEMU scripts
```

Some paths and package naming conventions are still evolving as the multi-kernel architecture is implemented.

## Testing principles

Testing should discover the **actual number of available CPUs** rather than assume QEMU always supplies four CPUs. Any new runtime or kernel functionality should add corresponding tests. Tests should distinguish **compiled**, **linked**, **booted**, and **behaviourally verified** outcomes; none implies all the others.

## Relationship to upstream Cosmos

This is an **independent fork / derivative**, not an official release of CosmosOS. The underlying concepts and substantial code originate from the Cosmos contributors. Upstream documentation and features should be credited to the [Cosmos project](https://github.com/CosmosOS/Cosmos), whose [gen3 README](https://github.com/CosmosOS/Cosmos/blob/gen3/README.md) describes its NativeAOT architecture and supported hardware and software features.

Cosmospolitan development: [ProjectLithos/Cosmospolitan](https://github.com/ProjectLithos/Cosmospolitan).

**Licensing:** Preserve the upstream project's BSD 3-Clause licence, original copyright notices and the separate licences of bundled or downloaded components. See the repository's licence files for the applicable terms. This README does not change those licences.

## Contributing

Issues and contributions are welcome when accompanied by a reproducible build or runtime test, especially for the microkernel, SMP, runtime interfaces and architecture separation. Please distinguish a feature proposal from an implemented and tested feature.
