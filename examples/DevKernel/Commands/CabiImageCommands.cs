// BSD-3-Clause. Developer diagnostic and administrator-trusted application launcher.
using System;
using System.Buffers.Binary;
using System.IO;
using Cosmos.Kernel.Contracts.Abi;
using System.Text;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using DevKernel.Shell;
using DevKernel.Storage;

namespace DevKernel.Commands;

internal static class CabiImageCommands
{
    public static void Register(CommandShell shell)
    {
        shell.Register("Tests", new ShellCommand
        {
            Name = "cabiimage",
            Usage = "cabiimage [--live | --irq | --console | --input | --process | --process-system | --system | --install-system | --install-shell | --shell | --run-shell | --run-app [file.elf] | --stage-managed [file.elf] | --run-managed [file.elf] | file.elf]",
            Description = "Prepare CABI images or launch administrator-trusted managed applications",
            MaxArgs = 2,
            Execute = static (context, args) => Run(context, args),
        });
    }

    private static void Run(ShellContext context, CommandArgs args)
    {
        if (!context.IsAdministrator)
        {
            Terminal.Error("Administrator access required.");
            return;
        }
        bool trustedApplication = args.Count >= 1 && args[0] == "--run-app";
        if (trustedApplication && args.Count > 2)
        {
            Terminal.Error("Usage: cabiimage --run-app [/Users/application.elf]");
            return;
        }
        bool managedLive = trustedApplication || (args.Count >= 1 && args[0] == "--run-managed");
        bool managedStage = managedLive || (args.Count >= 1 && args[0] == "--stage-managed");
        bool managedBuiltIn = managedStage && args.Count == 1;
        if (args.Count == 2 && !managedStage)
        {
            Terminal.Error("Usage: cabiimage --run-managed /Users/Cosmospolitan.ManagedApplication.elf");
            return;
        }
        if (args.Count == 1 && args[0] == "--install-system")
        {
            // Explicit opt-in: only install the known fixture, never a user file.
            bool installed = SystemCommandStore.TryInstallChild(Fixture(true, false, false, false), out string reason);
            if (installed) { Terminal.Success(reason); }
            else { Terminal.Error(reason); }
            Log.WriteString("[CABI SYSTEM INSTALL] " + reason + "\n");
            return;
        }
        if (args.Count == 1 && args[0] == "--install-shell")
        {
            bool installed = SystemCommandStore.TryInstallShell(out string reason);
            if (installed) { Terminal.Success(reason); }
            else { Terminal.Error(reason); }
            Log.WriteString("[CABI SHELL INSTALL] " + reason + "\n");
            return;
        }
        if (args.Count == 1 && (args[0] == "--shell" || args[0] == "--run-shell"))
        {
            if (!SystemCommandStore.TryRead("Shell", out byte[] shellImage, out string reason))
            {
                Terminal.Error(reason);
                Log.WriteString("[CABI SHELL] " + reason + "\n");
                return;
            }
            if (!shellImage.AsSpan().SequenceEqual(ApprovedShellImage.Create()))
            {
                Terminal.Error("Shell.elf differs from the approved build; activation refused.");
                Terminal.Info("Run cabiimage --install-shell to migrate the exact previous approved Shell.");
                return;
            }
            bool runShell = args[0] == "--run-shell";
            if (runShell)
            {
                // Check the companion before entering the independent Shell.
                // This is informational only; the asynchronous worker still
                // reads and independently admits a fresh disk snapshot.
                if (!SystemCommandStore.TryRead("CabiChild", out byte[] childImage, out string childReason, out long childStatus))
                {
                    Terminal.Error("External command unavailable: " + childReason + " (" + childStatus + ")");
                    if (childStatus == CabiNumbers.StatusNotFound)
                    {
                        Terminal.Info("Exit the Shell and run cabiimage --install-system to restore the approved child.");
                    }
                    Log.WriteString("[CABI SHELL CHILD PREFLIGHT] status=" + childStatus + " " + childReason + "\n");
                }
                else if (!childImage.AsSpan().SequenceEqual(Fixture(true, false, false, false)))
                {
                    Terminal.Error("CabiChild.elf differs from the approved build; execution will be refused.");
                    Log.WriteString("[CABI SHELL CHILD PREFLIGHT] invalid executable\n");
                }
                else
                {
                    Log.WriteString("[CABI SHELL CHILD PREFLIGHT] approved disk child present\n");
                }
            }
            ulong shellEntry, shellStack, shellStartup, shellPages;
            long staged = runShell
                ? MemoryDiagnostics.PrepareCabiSystemProcess(shellImage, ReadSystemChild,
                    out shellEntry, out shellStack, out shellStartup, out shellPages)
                : MemoryDiagnostics.PrepareCabiImage(shellImage, "System:/Command/Shell.elf"u8.ToArray(),
                    out shellEntry, out shellStack, out shellStartup, out shellPages);
            if (staged != 0)
            {
                Terminal.Error("Shell image preparation failed: " + staged);
                Log.WriteString("[CABI SHELL] preparation status=" + staged + "\n");
                return;
            }
            Terminal.Success(runShell ? "Independent Shell exited; image retired." :
                "System:/Command/Shell.elf: mapped, launch context prepared, image retired.");
            Terminal.InfoLine("Bytes", shellImage.Length.ToString());
            Terminal.InfoLine("Entry", shellEntry.ToString("X16"));
            Terminal.InfoLine("Stack top", shellStack.ToString("X16"));
            Terminal.InfoLine("Startup", shellStartup.ToString("X16"));
            Terminal.InfoLine("Owned pages", shellPages.ToString());
            Terminal.InfoLine("Activation", runShell ? "Approved independent ELF executed" : "Preparation only");
            Log.WriteString("[CABI SHELL] disk snapshot bytes=" + shellImage.Length + " pages=" + shellPages +
                (runShell ? "; executed and retired\n" : "; not executed\n"));
            return;
        }
        bool system = args.Count == 1 && args[0] == "--system";
        bool systemChild = args.Count == 1 && args[0] == "--process-system";
        if (systemChild && !SystemCommandStore.TryRead("CabiChild", out _, out string missingReason))
        {
            // This is a diagnostic preflight only; the worker independently
            // reads and admits the disk snapshot after handle publication.
            Terminal.Error(missingReason);
            Terminal.Info("Run cabiimage --install-system if the approved child is missing.");
            Log.WriteString("[CABI SYSTEM SPAWN] preflight refused: " + missingReason + "\n");
            return;
        }
        bool childTest = systemChild || (args.Count == 1 && args[0] == "--process");
        bool input = args.Count == 1 && args[0] == "--input";
        bool console = args.Count == 1 && args[0] == "--console";
        bool irqTest = args.Count == 1 && args[0] == "--irq";
        bool live = irqTest || system || childTest || input || console || (args.Count == 1 && args[0] == "--live");
        string name = irqTest ? "cabi-irq-fixture.elf" : system ? "System:/Command/CabiChild.elf" : childTest ? "cabi-process-fixture.elf" : input ? "cabi-input-fixture.elf" : console ? "cabi-console-fixture.elf" : live ? "cabi-hardware-fixture.elf" :
            args.Count == 0 ? "cabi-image-fixture.elf" : managedBuiltIn ? "System:/MANAGED.ELF" :
            context.ResolveNormalized(args[managedStage ? 1 : 0]);
        // Preserve the original preparation-only path for the named managed ELF.
        if (!live && name.EndsWith("/Cosmospolitan.ManagedApplication.elf", StringComparison.Ordinal))
        { managedStage = true; }
        byte[] image;
        if (system)
        {
            if (!SystemCommandStore.TryRead("CabiChild", out image, out string reason))
            {
                Terminal.Error(reason);
                Log.WriteString("[CABI SYSTEM] " + reason + "\n");
                return;
            }
            // No embedded execution fallback. The exact disk bytes are passed
            // to the existing loader after independent whole-file admission.
            if (!image.AsSpan().SequenceEqual(Fixture(true, false, false, false)))
            {
                Terminal.Error("System command differs from the approved hardware fixture; execution refused.");
                return;
            }
            Log.WriteString("[CABI SYSTEM] read and approved System:/Command/CabiChild.elf bytes=" + image.Length + "\n");
        }
        else if (managedBuiltIn)
        {
            if (!SystemCommandStore.TryReadManagedApplication(out image, out string reason))
            {
                Terminal.Error(reason);
                Terminal.Info("Run Update.bat build and Update.bat run to refresh the protected application file.");
                return;
            }
            Log.WriteString("[CABI MANAGED] read protected application bytes=" + image.Length + "\n");
        }
        else if (live || args.Count == 0)
        {
            image = Fixture(live, console, input, childTest, irqTest);
        }
        else
        {
            // This diagnostic only reads a regular file from the Users volume.
            // Protected System storage is accessible only through the scoped diagnostic above.
            if (!name.StartsWith("/Users/", StringComparison.Ordinal) ||
                !VfsManager.TryStat(name, out VfsStat stat) || !stat.IsRegularFile ||
                stat.Size == 0 || stat.Size > 8UL * 1024 * 1024 ||
                !VfsManager.TryOpenFile(name, out IVfsFileHandle? handle))
            {
                Terminal.Error("Use a regular ELF file under /Users (up to 8 MiB).");
                return;
            }
            using (handle)
            {
                image = new byte[(int)stat.Size];
                int at = 0;
                while (at < image.Length)
                {
                    long count = handle.Read(image.AsSpan(at));
                    if (count <= 0 || count > image.Length - at)
                    {
                        Terminal.Error("Incomplete ELF file read.");
                        return;
                    }
                    at += (int)count;
                }
            }
        }
        if (trustedApplication) { Terminal.Info("Administrator-trusted application only; untrusted-code isolation is not yet verified."); }
        ulong entry, stack, startup, pages;
        long status = systemChild
            ? MemoryDiagnostics.PrepareCabiSystemProcess(image, ReadSystemChild, out entry, out stack, out startup, out pages)
            : MemoryDiagnostics.PrepareCabiImage(image, Encoding.UTF8.GetBytes(trustedApplication ? "cabi-trusted-app.elf" : managedStage ? (managedLive ? "cabi-managed-live.elf" : "cabi-managed-stage.elf") : name), out entry, out stack, out startup, out pages);
        if (status == 0)
        {
            Terminal.Success(trustedApplication ? "Independent application terminated; image retired." : managedLive ? "Approved independent managed application exited 42; image retired." : managedStage ? "Managed ELF mapped and retired (not executed)." : irqTest ? "CABI IRQ fixture: real interrupts delivered, user context resumed, exit 42, image retired." : systemChild ? "CABI System process: 6 parent + 3 disk child SYSCALL captures, child exit 42, stale handle rejected, both images retired." : system ? "CABI System fixture: disk ELF, 3 SYSCALL captures, exit 42, image retired." : childTest ? "CABI process fixture: 6 parent + 3 child SYSCALL captures, child exit 42, stale handle rejected, both images retired." : input ? "CABI input fixture: 6 SYSCALL captures, exit 42, image retired." : console ? "CABI console fixture: 4 SYSCALL captures, exit 42, image retired." : live ? "CABI hardware fixture: 3 SYSCALL captures, exit 42, image retired." :
                "CABI image registered and retired (not executed).");
            Terminal.InfoLine("Entry", entry.ToString("X16"));
            Terminal.InfoLine("Stack top", stack.ToString("X16"));
            Terminal.InfoLine("Startup", startup.ToString("X16"));
            Terminal.InfoLine("Owned pages", pages.ToString());
        }
        else
        {
            Terminal.Error("CABI image preparation or execution failed: " + status);
            if (managedLive && (status is <= -3101 and >= -3111 || status is <= -3120 and >= -3130))
            {
                string detail = status switch
                {
                    -3101 => "Startup profile, handles or initial context rejected",
                    -3102 => "Mapped startup record differs from expected bytes",
                    -3103 => "Initial register frame rejected",
                    -3104 => "Page-table normalization failed",
                    -3105 => "Deferred syscall capture failed",
                    -3106 => "Deferred syscall claim failed",
                    -3107 => "Deferred syscall ticket mismatch",
                    -3108 => "Deferred syscall completion failed",
                    -3109 => "Terminal syscall frame incorrectly resumable",
                    -3110 => "Deferred syscall resume failed",
                    -3111 => "Application exited with a code other than 42",
                    -3120 => "Invalid loader plan",
                    -3121 => "Invalid segment plan",
                    -3122 => "Segment mapping verification failed",
                    -3123 => "Stack mapping verification failed",
                    -3124 => "Entry, startup, guard or page count verification failed",
                    -3125 => "Startup and stack copy verification failed",
                    -3126 => "Native initial register construction failed",
                    -3127 => "Initial registers or process capacity rejected",
                    -3128 => "Process ID publication failed",
                    -3129 => "Process retirement failed",
                    -3130 => "Process page account not empty after retirement",
                    _ => "Unknown managed diagnostic",
                };
                Terminal.InfoLine("Reason", detail);
                Terminal.Info("See last-serial.log for the syscall phase or actual application exit code.");
            }
            if (managedLive && status == CabiNumbers.StatusInvalidExecutable)
            {
                Terminal.Info(trustedApplication ? "Use an unstripped x64 CABI ELF built with the Cosmospolitan managed runtime; inspect serial output for faults." : "Check that this exact independent ELF was approved before rebuilding the kernel; inspect serial output for an entry fault.");
            }
            if (irqTest && status == -1600)
            {
                Terminal.Info("Fixture exited correctly, but no hardware interrupt was captured; IRQ handoff not proven.");
            }
            if (live && status <= -2000 && status > -2600)
            {
                long native = -status - 2000;
                long reason = native % 100;
                string detail = reason switch
                {
                    2 => "User-mode exception in the fixed fixture",
                    20 => "Invalid application register frame",
                    21 => "Unsupported CPU or paging state",
                    22 => "CPU-local GS state refused",
                    23 => "Incompatible descriptor state (older native probe)",
                    24 => "Fixture code or shadow page-table conflict (older native probe)",
                    25 => "Private TSS or emergency stack setup refused",
                    26 => "SYSCALL MSR plan refused",
                    27 => "Unexpected captured register frame",
                    30 => "Invalid stack or descriptor-table layout",
                    31 => "Invalid kernel code or stack selector",
                    32 => "Incompatible kernel code or data descriptor",
                    33 => "No usable busy TSS on the current CPU",
                    34 => "Invalid TSS base address",
                    35 => "BSP TSS installation failed",
                    36 => "Installed GDT could not be validated",
                    37 => "Fixture executable page walk refused",
                    38 => "Kernel page-table slot 128 is occupied",
                    39 => "Kernel page-table slot 255 is occupied",
                    40 => "Invalid application top-level page-table entry",
                    41 => "Invalid shadow-root arguments",
                    42 => "Fixture executable bytes do not match",
                    44 => "Original IRQ gate is incompatible with safe handoff",
                    _ => "Unexpected hardware probe result",
                };
                Terminal.InfoLine("Hardware phase", (native / 100).ToString());
                Terminal.InfoLine("Reason", detail);
                Log.WriteString("[CABI HARDWARE] phase=" + (native / 100) + " reason=" + reason + " " + detail + "\n");
            }
        }
        Log.WriteString((managedLive ? "[CABI MANAGED]" : live ? "[CABI HARDWARE]" : "[CABI IMAGE]") + " status=" + status + " pages=" + pages + (managedLive && status == 0 ? " retired=yes" : "") + "\n");
    }

    // Trusted kernel callback, invoked by the admitted child worker, not
    // by the shell before spawn. No user-controlled path or write access.
    private static byte[]? ReadSystemChild()
    {
        if (!SystemCommandStore.TryRead("CabiChild", out byte[] image, out string reason, out long status, propagateOutOfMemory: true))
        {
            Log.WriteString("[CABI SYSTEM SPAWN] read refused: " + status + " " + reason + "\n");
            // Preserve the trusted reader signature and API registration.
            // Typed failures travel only across this kernel-internal callback.
            if (status == CabiNumbers.StatusNotFound) { throw new FileNotFoundException(reason); }
            if (status == CabiNumbers.StatusInvalidExecutable) { throw new InvalidDataException(reason); }
            if (status == CabiNumbers.StatusBusy) { throw new InvalidOperationException(reason); }
            return null;
        }
        Log.WriteString("[CABI SYSTEM SPAWN] read System:/Command/CabiChild.elf bytes=" + image.Length + "\n");
        return image;
    }

    // A minimal ELF64 with RX code, RW data/BSS, an ABI note and NX stack.
    // The default fixture is never executed. The opt-in variant contains a
    // bounded, integer-only sequence independently checked by native entry.
    private static byte[] Fixture(bool live, bool console, bool input, bool childTest, bool irqTest = false)
    {
        byte[] file = new byte[0x3000];
        file[0] = 0x7f; file[1] = 69; file[2] = 76; file[3] = 70;
        file[4] = 2; file[5] = 1; file[6] = 1;
        void U16(int i, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(i, 2), value);
        void U32(int i, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(i, 4), value);
        void U64(int i, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(i, 8), value);
        void Ph(int i, uint type, uint flags, ulong offset, ulong address, ulong size, ulong memory, ulong alignment)
        {
            int at = 64 + i * 56;
            U32(at, type); U32(at + 4, flags); U64(at + 8, offset); U64(at + 16, address);
            U64(at + 32, size); U64(at + 40, memory); U64(at + 48, alignment);
        }
        ulong address = live ? 0x400000000000UL : 0x400000UL;
        U16(16, 2); U16(18, 62); U32(20, 1); U64(24, address); U64(32, 64);
        U16(52, 64); U16(54, 56); U16(56, 4);
        Ph(0, 1, 5, 0x1000, address, childTest ? 234UL : input ? 261UL : console ? 165UL : live ? (irqTest ? 67UL : 58UL) : 2UL, 4096, 4096);
        Ph(1, 1, 6, 0x2000, address + 0x2000, 3, 8192, 4096);
        Ph(2, 4, 4, 0x300, 0, 52, 52, 4);
        Ph(3, 0x6474e551, 6, 0, 0, 0, 0, 16);
        U32(0x300, 14); U32(0x304, 24); U32(0x308, 1);
        Encoding.UTF8.GetBytes("Cosmospolitan").AsSpan().CopyTo(file.AsSpan(0x30c));
        U32(0x31c, 24); U16(0x320, 1); U64(0x324, 1);
        if (childTest)
        {
            ReadOnlySpan<byte> program = new byte[]
            {
                0x48, 0x8d, 0x3d, 0xb1, 0x00, 0x00, 0x00, 0xbe, 0x32, 0x00, 0x00, 0x00,
                0x48, 0xba, 0x00, 0xf0, 0xff, 0xff, 0xff, 0x7f, 0x00, 0x00, 0xb8, 0x02,
                0x01, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x0f, 0x85, 0x8d,
                0x00, 0x00, 0x00, 0x48, 0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x02, 0x01, 0x00,
                0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x7c, 0x48, 0x8b, 0x7c, 0x24,
                0xf8, 0x48, 0x83, 0xff, 0x03, 0x75, 0x71, 0x31, 0xf6, 0x48, 0x8d, 0x54,
                0x24, 0xe0, 0x41, 0xba, 0x10, 0x00, 0x00, 0x00, 0xb8, 0x03, 0x01, 0x00,
                0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x58, 0x83, 0x7c, 0x24, 0xe0,
                0x10, 0x75, 0x51, 0x83, 0x7c, 0x24, 0xe4, 0x01, 0x75, 0x4a, 0x83, 0x7c,
                0x24, 0xe8, 0x2a, 0x75, 0x43, 0x83, 0x7c, 0x24, 0xec, 0x00, 0x75, 0x3c,
                0x31, 0xf6, 0x31, 0xd2, 0x45, 0x31, 0xd2, 0xb8, 0x01, 0x00, 0x00, 0x00,
                0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x29, 0x48, 0x8d, 0x54, 0x24, 0xe0,
                0x41, 0xba, 0x10, 0x00, 0x00, 0x00, 0xb8, 0x03, 0x01, 0x00, 0x00, 0x0f,
                0x05, 0x48, 0x83, 0xf8, 0xfc, 0x75, 0x11, 0xbf, 0x2a, 0x00, 0x00, 0x00,
                0x31, 0xd2, 0x45, 0x31, 0xd2, 0xb8, 0x00, 0x01, 0x00, 0x00, 0x0f, 0x05,
                0x0f, 0x0b, 0x00, 0x00, 0x32, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x43, 0x61, 0x62, 0x69,
                0x43, 0x68, 0x69, 0x6c, 0x64, 0x00,
            };
            program.CopyTo(file.AsSpan(0x1000));
        }
        else if (input)
        {
            ReadOnlySpan<byte> program = new byte[]
            {
                0x4c, 0x8b, 0x67, 0x20, 0x4c, 0x8b, 0x6f, 0x28, 0x4c, 0x89, 0xef, 0x48,
                0x8d, 0x35, 0xd4, 0x00, 0x00, 0x00, 0xba, 0x1f, 0x00, 0x00, 0x00, 0x4c,
                0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x00, 0x03, 0x00, 0x00, 0x0f, 0x05, 0x48,
                0x85, 0xc0, 0x0f, 0x85, 0xb8, 0x00, 0x00, 0x00, 0x4c, 0x89, 0xe7, 0x48,
                0xbe, 0x00, 0xf0, 0xff, 0xff, 0xff, 0x7f, 0x00, 0x00, 0xba, 0x01, 0x00,
                0x00, 0x00, 0x45, 0x31, 0xd2, 0x4c, 0x8d, 0x44, 0x24, 0xf8, 0xb8, 0x01,
                0x03, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x0f, 0x85, 0x8d,
                0x00, 0x00, 0x00, 0x48, 0x8d, 0x74, 0x24, 0xf0, 0xb8, 0x01, 0x03, 0x00,
                0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x7c, 0x48, 0x81, 0x7c, 0x24,
                0xf8, 0x01, 0x00, 0x00, 0x00, 0x75, 0x71, 0x80, 0x7c, 0x24, 0xf0, 0x20,
                0x72, 0x6a, 0x80, 0x7c, 0x24, 0xf0, 0x7e, 0x77, 0x63, 0x4c, 0x89, 0xef,
                0x48, 0x8d, 0x74, 0x24, 0xe8, 0x48, 0x8d, 0x54, 0x24, 0xe4, 0x45, 0x31,
                0xc0, 0xb8, 0x05, 0x03, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75,
                0x47, 0x83, 0x7c, 0x24, 0xe8, 0x00, 0x74, 0x40, 0x83, 0x7c, 0x24, 0xe4,
                0x00, 0x74, 0x39, 0x48, 0x8d, 0x74, 0x24, 0xf0, 0xba, 0x01, 0x00, 0x00,
                0x00, 0x4c, 0x8d, 0x54, 0x24, 0xf8, 0xb8, 0x00, 0x03, 0x00, 0x00, 0x0f,
                0x05, 0x48, 0x85, 0xc0, 0x75, 0x1e, 0x48, 0x81, 0x7c, 0x24, 0xf8, 0x01,
                0x00, 0x00, 0x00, 0x75, 0x13, 0xb8, 0x00, 0x01, 0x00, 0x00, 0xbf, 0x2a,
                0x00, 0x00, 0x00, 0x31, 0xf6, 0x31, 0xd2, 0x45, 0x31, 0xd2, 0x0f, 0x05,
                0x0f, 0x0b, 0x50, 0x72, 0x65, 0x73, 0x73, 0x20, 0x6f, 0x6e, 0x65, 0x20,
                0x70, 0x72, 0x69, 0x6e, 0x74, 0x61, 0x62, 0x6c, 0x65, 0x20, 0x41, 0x53,
                0x43, 0x49, 0x49, 0x20, 0x6b, 0x65, 0x79, 0x3a, 0x20,
            };
            program.CopyTo(file.AsSpan(0x1000));
        }
        else if (console)
        {
            ReadOnlySpan<byte> program = new byte[]
            {
                0x48, 0x8b, 0x7f, 0x28, 0xb8, 0x02, 0x03, 0x00, 0x00, 0x48, 0x8d, 0x35,
                0x60, 0x00, 0x00, 0x00, 0xba, 0x10, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48,
                0x85, 0xc0, 0x75, 0x52, 0xb8, 0x00, 0x03, 0x00, 0x00, 0x48, 0x8d, 0x35,
                0x58, 0x00, 0x00, 0x00, 0xba, 0x25, 0x00, 0x00, 0x00, 0x4c, 0x8d, 0x54,
                0x24, 0xf8, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x35, 0x48, 0x81, 0x7c,
                0x24, 0xf8, 0x25, 0x00, 0x00, 0x00, 0x75, 0x2a, 0xb8, 0x00, 0x03, 0x00,
                0x00, 0x49, 0xba, 0x00, 0xf0, 0xff, 0xff, 0xff, 0x7f, 0x00, 0x00, 0x0f,
                0x05, 0x48, 0x83, 0xf8, 0xf7, 0x75, 0x13, 0xb8, 0x00, 0x01, 0x00, 0x00,
                0xbf, 0x2a, 0x00, 0x00, 0x00, 0x31, 0xf6, 0x31, 0xd2, 0x45, 0x31, 0xd2,
                0x0f, 0x05, 0x0f, 0x0b, 0x10, 0x00, 0x00, 0x00, 0x55, 0xff, 0x55, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x48, 0x65, 0x6c, 0x6c,
                0x6f, 0x20, 0x66, 0x72, 0x6f, 0x6d, 0x20, 0x61, 0x20, 0x52, 0x69, 0x6e,
                0x67, 0x20, 0x33, 0x20, 0x45, 0x4c, 0x46, 0x20, 0x61, 0x70, 0x70, 0x6c,
                0x69, 0x63, 0x61, 0x74, 0x69, 0x6f, 0x6e, 0x21, 0x0a,
            };
            program.CopyTo(file.AsSpan(0x1000));
        }
        else if (live)
        {
            ReadOnlySpan<byte> program = new byte[]
            {
                0x49, 0x89, 0xfc, 0xb8, 0x01, 0x01, 0x00, 0x00, 0x48, 0x8d, 0x7c, 0x24,
                0xf8, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x75, 0x24, 0x48, 0x83, 0x7c, 0x24,
                0xf8, 0x00, 0x74, 0x1c, 0xb8, 0x01, 0x01, 0x00, 0x00, 0x4c, 0x89, 0xe7,
                0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x75, 0x0c, 0xb8, 0x00, 0x01, 0x00,
                0x00, 0xbf, 0x2a, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b,
            };
            if (irqTest)
            {
                // Finite integer workload, not a poll of any hardware or event.
                new byte[] { 0xb9, 0, 0, 0, 4, 0xff, 0xc9, 0x75, 0xfc }.CopyTo(file, 0x1000);
                program.CopyTo(file.AsSpan(0x1009));
            }
            else { program.CopyTo(file.AsSpan(0x1000)); }
        }
        else
        {
            file[0x1000] = 0x0f; file[0x1001] = 0x0b;
        }
        file[0x2000] = 0x43; file[0x2001] = 0x41; file[0x2002] = 0x42;
        return file;
    }
}
