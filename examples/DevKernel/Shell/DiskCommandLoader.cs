using System;
using System.Collections.Generic;
using System.Text;
using Cosmos.Executable.Lua;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Sessions;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Storage;
using DevKernel.Storage;

namespace DevKernel.Shell;

/// <summary>
/// Resolve external commands from the protected system/boot volume.
/// Compatible system ELFs use the scoped managed process profile for local sessions.
/// The legacy in-kernel Lua interpreter remains restricted to administrators.
/// </summary>
internal static class DiskCommandLoader
{
    private const string DirectoryName = "Command";
    private const string Extension = ".lua";
    private const int MaxSourceBytes = 256 * 1024;
    private const int MaxNameLength = 64;

    public static bool TryExecute(ShellContext context, string token, string[] tokens)
    {
        if (!IsCommandName(token) || !KernelFeatures.Fat || !KernelFeatures.Storage)
        {
            return false;
        }

        // Only host-provisioned executables on the protected partition are
        // exposed to ordinary local sessions. User files and Lua retain their
        // existing administrator restrictions; no privilege is delegated.
        if (SessionManager.Current is { IsRemote: false })
        {
            if (SystemCommandStore.TryReadSystemExecutable(token, out byte[] image, out string reason, out long readStatus))
            {
                if (tokens.Length != 1)
                {
                    Terminal.Error("Command-line arguments are not supported by this executable loader yet.");
                    return true;
                }
                Log.WriteString("[SYSTEM COMMAND] launching " + token + " from protected storage\n");
                long status = MemoryDiagnostics.PrepareCabiImage(image, "cabi-system-command.elf"u8.ToArray(),
                    out _, out _, out _, out _);
                if (status != 0) { Terminal.Error(token + ": execution failed (" + status + ")."); }
                return true;
            }
            if (readStatus == CabiNumbers.StatusIoError)
            {
                Log.WriteString("[SYSTEM COMMAND] " + reason + "\n");
            }
            else if (readStatus != CabiNumbers.StatusNotFound)
            {
                Terminal.Error(reason);
                return true;
            }
        }
        if (!context.IsAdministrator) { return false; }

        string name = token + Extension;
        byte[] source;
        try
        {
            if (!TryOpenSystemVolume(out IVfsSuperblock? volume) || volume is null)
            {
                return false;
            }

            try
            {
                IVfsInode root = volume.Root;
                if (!root.InodeOperations.Lookup(root, DirectoryName, out IVfsInode? directory)
                    || !directory.InodeOperations.GetAttr(directory, out VfsStat dirStat)
                    || !dirStat.IsDirectory
                    || !directory.InodeOperations.Lookup(directory, name, out IVfsInode? file))
                {
                    return false;
                }

                if (!file.InodeOperations.GetAttr(file, out VfsStat stat)
                    || !stat.IsRegularFile || stat.Size == 0 || stat.Size > MaxSourceBytes
                    || file.FileOperations is not IFileOperations operations)
                {
                    Terminal.Error("Invalid or oversized system command: " + name);
                    return true;
                }

                source = new byte[(int)stat.Size];
                ReadCursor cursor = new(file, operations);
                while (cursor.Position < source.Length)
                {
                    long count = operations.Read(cursor, source.AsSpan((int)cursor.Position));
                    if (count <= 0 || count > source.Length - cursor.Position)
                    {
                        Terminal.Error("Incomplete system command: " + name);
                        return true;
                    }
                    cursor.Position += count;
                }
                // Do NOT call Release/Fsync: the FAT implementation writes the
                // inode entry on close, even after a read. This is a private
                // read cursor, not a registered VFS handle.
            }
            finally
            {
                volume.SuperOperations.Drop(volume);
            }

            // Decode strictly; malformed bytes must never be silently replaced.
            string program = new UTF8Encoding(false, true).GetString(source);
            if (program.Length != 0 && program[0] == '\uFEFF')
            {
                program = program.Substring(1);
            }

            // Decimal escapes make every user-supplied UTF-8 byte data, never
            // Lua syntax. Use arg[0] for the command and arg[1..n] for arguments.
            StringBuilder arguments = new("arg = {[0]=");
            AppendLuaString(arguments, token);
            for (int i = 1; i < tokens.Length; i++)
            {
                arguments.Append(',');
                AppendLuaString(arguments, tokens[i]);
            }
            arguments.Append("}\n");
            LuaInterpreter lua = new() { WorkingDirectory = context.Cwd };
            try
            {
                lua.DoString(arguments.ToString() + program, "@System:/Command/" + name);
            }
            finally
            {
                lua.Dispose();
            }
            return true;
        }
        catch (Exception ex)
        {
            switch (ex)
            {
                case LuaExitException { ExitCode: not 0 } exit:
                    Terminal.Warning("Command exited with code " + exit.ExitCode);
                    break;
                case LuaExitException:
                    break;
                default:
                    Terminal.Error("System command " + name + ": " + ex.Message);
                    break;
            }
            return true;
        }
    }

    private static bool IsCommandName(string token)
    {
        if (token.Length == 0 || token.Length > MaxNameLength)
        {
            return false;
        }
        foreach (char c in token)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryOpenSystemVolume(out IVfsSuperblock? volume)
    {
        volume = null;
        Partition? selected = null;
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        for (int i = 0; i < devices.Count; i++)
        {
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(devices[i]);
            for (int j = 0; j < partitions.Count; j++)
            {
                Partition partition = partitions[j];
                if (!BootDiskSafety.IsProtectedPartition(partition))
                {
                    continue;
                }
                // Do not silently select one of multiple candidate volumes.
                if (selected is not null)
                {
                    return false;
                }
                selected = partition;
            }
        }
        if (selected is null)
        {
            return false;
        }
        FatFileSystemType driver = new(selected);
        return driver.TryMount(ReadOnlySpan<char>.Empty, MountFlags.ReadOnly, out volume);
    }

    private static void AppendLuaString(StringBuilder output, string value)
    {
        output.Append('"');
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        foreach (byte b in bytes)
        {
            output.Append('\\');
            output.Append((char)('0' + b / 100));
            output.Append((char)('0' + b / 10 % 10));
            output.Append((char)('0' + b % 10));
        }
        output.Append('"');
    }

    private sealed class ReadCursor(IVfsInode inode, IFileOperations operations) : IVfsOpenFile
    {
        public IVfsInode Inode { get; } = inode;
        public IFileOperations Operations { get; } = operations;
        public long Position { get; set; }
    }
}
