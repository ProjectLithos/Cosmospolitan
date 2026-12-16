// BSD-3-Clause. Temporary developer diagnostic, not an application launcher.
using System;
using System.Buffers.Binary;
using System.Text;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using DevKernel.Shell;

namespace DevKernel.Commands;

internal static class CabiImageCommands
{
    public static void Register(CommandShell shell)
    {
        shell.Register("Tests", new ShellCommand
        {
            Name = "cabiimage",
            Usage = "cabiimage [file.elf]",
            Description = "Prepare an inactive application image and release its pages (does not execute)",
            MaxArgs = 1,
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
        string name = args.Count == 0 ? "cabi-image-fixture.elf" : context.ResolveNormalized(args[0]);
        byte[] image;
        if (args.Count == 0)
        {
            image = Fixture();
        }
        else
        {
            // This diagnostic only reads a regular file from the Users volume.
            // Protected System storage is not mounted or altered by this path.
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
        long status = MemoryDiagnostics.PrepareCabiImage(image, Encoding.UTF8.GetBytes(name),
            out ulong entry, out ulong stack, out ulong startup, out ulong pages);
        if (status == 0)
        {
            Terminal.Success("CABI image prepared and reclaimed (not executed).");
            Terminal.InfoLine("Entry", entry.ToString("X16"));
            Terminal.InfoLine("Stack top", stack.ToString("X16"));
            Terminal.InfoLine("Startup", startup.ToString("X16"));
            Terminal.InfoLine("Owned pages", pages.ToString());
        }
        else { Terminal.Error("CABI image preparation failed: " + status); }
        Log.WriteString("[CABI IMAGE] status=" + status + " pages=" + pages + "\n");
    }

    // A minimal ELF64 with RX code, RW data/BSS, an ABI note and NX stack.
    // Never execute this diagnostic fixture; the actual bytes include UD2.
    private static byte[] Fixture()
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
        U16(16, 2); U16(18, 62); U32(20, 1); U64(24, 0x400000); U64(32, 64);
        U16(52, 64); U16(54, 56); U16(56, 4);
        Ph(0, 1, 5, 0x1000, 0x400000, 2, 4096, 4096);
        Ph(1, 1, 6, 0x2000, 0x402000, 3, 8192, 4096);
        Ph(2, 4, 4, 0x300, 0, 52, 52, 4);
        Ph(3, 0x6474e551, 6, 0, 0, 0, 0, 16);
        U32(0x300, 14); U32(0x304, 24); U32(0x308, 1);
        Encoding.UTF8.GetBytes("Cosmospolitan").AsSpan().CopyTo(file.AsSpan(0x30c));
        U32(0x31c, 24); U16(0x320, 1); U64(0x324, 1);
        file[0x1000] = 0x0f; file[0x1001] = 0x0b;
        file[0x2000] = 0x43; file[0x2001] = 0x41; file[0x2002] = 0x42;
        return file;
    }
}
