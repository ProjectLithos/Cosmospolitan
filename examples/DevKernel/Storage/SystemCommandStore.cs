// BSD-3-Clause. Private System command storage for the development disk profile.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using Cosmos.Kernel.Contracts.Abi;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Storage;

namespace DevKernel.Storage;

/// <summary>
/// Resolve simple command names on the protected first partition without
/// publishing a VFS mount. Reading is physically read-only. Installation is
/// a separate explicit operation for the known development fixture only.
/// </summary>
internal static class SystemCommandStore
{
    private const ulong BootStart = 2048;
    private const ulong BootLength = 1048576;
    private const int MaxImageBytes = 8 * 1024 * 1024;
    private const string ChildName = "CabiChild";
    private const string ChildStage = "CABI.NEW";
    private const string ShellStage = "SHELL.NEW";
    private const string ShellBackup = "SHELL.OLD";
    private static int s_busy;

    internal static bool TryReadManagedApplication(out byte[] image, out string reason)
        => TryReadCore("MANAGED", out image, out reason, out _, false, true);

    // Root ELF files are provisioned by the host build on the protected volume.
    internal static bool TryReadSystemExecutable(string command, out byte[] image, out string reason, out long status)
        => TryReadCore(command, out image, out reason, out status, false, true);

    internal static bool TryRead(string command, out byte[] image, out string reason)
        => TryRead(command, out image, out reason, out _);

    internal static bool TryRead(string command, out byte[] image, out string reason, out long status, bool propagateOutOfMemory = false)
        => TryReadCore(command, out image, out reason, out status, propagateOutOfMemory, false);

    private static bool TryReadCore(string command, out byte[] image, out string reason, out long status, bool propagateOutOfMemory, bool systemRoot)
    {
        image = [];
        status = CabiNumbers.StatusIoError;
        if (!IsCommandName(command))
        {
            reason = "Invalid command name.";
            status = CabiNumbers.StatusInvalidArgument;
            return false;
        }
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
        {
            reason = "System command store is busy.";
            status = CabiNumbers.StatusBusy;
            return false;
        }
        try
        {
            if (!TryLocate(out Partition? partition, out reason) || partition == null)
            {
                return false;
            }
            FatFileSystemType driver = new(new ReadOnlyDevice(partition));
            if (!driver.TryMount(ReadOnlySpan<char>.Empty, MountFlags.ReadOnly | MountFlags.NoDev | MountFlags.NoSuid, out IVfsSuperblock? volume))
            {
                reason = "Protected FAT volume cannot be opened.";
                return false;
            }
            try
            {
                if (systemRoot)
                {
                    string file = command + ".ELF";
                    bool read = ReadFile(volume.Root, file, out image, out reason, out status);
                    if (read) { reason = "Read System:/" + file; }
                    return read;
                }
                if (!TryDirectory(volume.Root, "Command", out IVfsInode? directory) || directory == null)
                {
                    reason = "System:/Command is missing or not a directory.";
                    return false;
                }
                return ReadFile(directory, command + ".elf", out image, out reason, out status);
            }
            finally
            {
                volume.SuperOperations.Drop(volume);
            }
        }
        catch (OutOfMemoryException) when (propagateOutOfMemory)
        {
            throw;
        }
        catch (Exception ex)
        {
            image = [];
            status = ex is OutOfMemoryException ? CabiNumbers.StatusOutOfMemory : CabiNumbers.StatusIoError;
            reason = "System read failed: " + ex.Message;
            return false;
        }
        finally
        {
            Volatile.Write(ref s_busy, 0);
        }
    }

    // Only the administrator diagnostic calls these methods, with exact
    // built-in approved images. Never expose arbitrary write paths to users.
    internal static bool TryInstallChild(byte[] fixture, out string reason) =>
        TryInstallApproved(ChildName, ChildStage, fixture, 0x3000, out reason);

    // The caller supplies only the source-built, versioned Shell snapshot.
    internal static bool TryInstallShell(out string reason) =>
        TryInstallApproved("Shell", ShellStage, ApprovedShellImage.Create(), ApprovedShellImage.Length, out reason);

    private static bool TryInstallApproved(string command, string stageName, byte[] fixture, int expectedLength, out string reason)
    {
        if (fixture.Length != expectedLength || expectedLength <= 0 || expectedLength > MaxImageBytes)
        {
            reason = "Unexpected fixture size.";
            return false;
        }
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
        {
            reason = "System command store is busy.";
            return false;
        }
        try
        {
            if (!TryLocate(out Partition? partition, out reason) || partition == null)
            {
                return false;
            }
            FatFileSystemType driver = new(partition);
            if (!driver.TryMount(ReadOnlySpan<char>.Empty, MountFlags.None, out IVfsSuperblock? volume))
            {
                reason = "Protected FAT volume cannot be opened.";
                return false;
            }
            try
            {
                return Install(volume, command, stageName, fixture, out reason);
            }
            finally
            {
                volume.SuperOperations.Drop(volume);
            }
        }
        catch (Exception ex)
        {
            reason = "System installation failed: " + ex.Message + "; inspect the disk before retrying.";
            return false;
        }
        finally
        {
            Volatile.Write(ref s_busy, 0);
        }
    }

    private static bool Install(IVfsSuperblock volume, string command, string stageName, byte[] fixture, out string reason)
    {
        IVfsInode root = volume.Root;
        if (!root.InodeOperations.Lookup(root, "Command", out IVfsInode? directory))
        {
            if (!root.InodeOperations.Mkdir(root, "Command", VfsMode.OwnerRead | VfsMode.OwnerWrite | VfsMode.OwnerExecute, out directory))
            {
                reason = "Cannot create System:/Command.";
                return false;
            }
        }
        if (directory == null || !directory.InodeOperations.GetAttr(directory, out VfsStat stat) || !stat.IsDirectory)
        {
            reason = "System:/Command is not a directory.";
            return false;
        }
        string fileName = command + ".elf";
        IInodeOperations ops = directory.InodeOperations;
        bool upgrade = false;
        if (ops.Lookup(directory, fileName, out _))
        {
            if (!ReadFile(directory, fileName, out byte[] existing, out reason)) { return false; }
            if (existing.AsSpan().SequenceEqual(fixture))
            {
                reason = "Approved " + fileName + " already installed.";
                return true;
            }
            // Only migrate the exact previously approved Shell. No arbitrary
            // file is overwritten or removed. Preserve the old file by rename.
            upgrade = command == "Shell" && existing.AsSpan().SequenceEqual(LegacyApprovedShellImage.Create());
            if (!upgrade || ops.Lookup(directory, ShellBackup, out _))
            {
                reason = "Existing " + fileName + " differs or backup exists; refusing to overwrite.";
                return false;
            }
        }
        if (ops.Lookup(directory, stageName, out _))
        {
            reason = "Existing " + stageName + " staging file; inspect it offline before retrying.";
            return false;
        }
        if (!ops.Create(directory, stageName, VfsMode.OwnerRead | VfsMode.OwnerWrite, out IVfsInode? staged) || staged.FileOperations is not IFileOperations fileOps)
        {
            reason = "Cannot create staging file.";
            return false;
        }
        PrivateOpenFile open = new(staged, fileOps);
        // The FAT callbacks do not advance Position. A short write fails
        // closed, leaving the staging name rather than publishing it.
        long count = fileOps.Write(open, fixture);
        if (count != fixture.Length)
        {
            reason = "Short write to " + stageName + "; no executable published.";
            return false;
        }
        open.Position = count;
        if (!fileOps.Fsync(open) || !ReadFile(directory, stageName, out byte[] observed, out _) ||
            !observed.AsSpan().SequenceEqual(fixture))
        {
            reason = "Staged fixture verification failed; no executable published.";
            return false;
        }
        // Recheck both names after staging. A FAT rename is not crash atomic;
        // keep the old approved file under SHELL.OLD for recovery.
        if (upgrade)
        {
            if (ops.Lookup(directory, ShellBackup, out _) ||
                !ReadFile(directory, fileName, out byte[] previous, out _) ||
                !previous.AsSpan().SequenceEqual(LegacyApprovedShellImage.Create()) ||
                !ops.Rename(directory, fileName, directory, ShellBackup) ||
                !volume.SuperOperations.Sync(volume) ||
                !ReadFile(directory, ShellBackup, out byte[] savedPrevious, out _) ||
                !savedPrevious.AsSpan().SequenceEqual(LegacyApprovedShellImage.Create()))
            {
                reason = "Unable to preserve previous Shell; inspect System:/Command before retrying.";
                return false;
            }
        }
        if (ops.Lookup(directory, fileName, out _) || !ops.Rename(directory, stageName, directory, fileName))
        {
            if (upgrade && !ops.Lookup(directory, fileName, out _))
            {
                bool restored = ops.Rename(directory, ShellBackup, directory, fileName) && volume.SuperOperations.Sync(volume);
                reason = restored ? "Unable to publish new Shell; previous Shell restored. Inspect SHELL.NEW." :
                    "Unable to publish or restore Shell; inspect SHELL.OLD and SHELL.NEW offline.";
                return false;
            }
            reason = "Unable to publish staged fixture; inspect disk before retrying.";
            return false;
        }
        if (!volume.SuperOperations.Sync(volume))
        {
            reason = "Unable to sync published fixture; inspect disk before retrying.";
            return false;
        }
        if (!ReadFile(directory, fileName, out byte[] installed, out _) || !installed.AsSpan().SequenceEqual(fixture))
        {
            reason = "Published fixture readback failed; inspect disk before retrying.";
            return false;
        }
        reason = "Installed System:/Command/" + fileName + (upgrade ? "; previous approved Shell saved as SHELL.OLD." : ".");
        return true;
    }

    private static bool TryDirectory(IVfsInode root, string name, out IVfsInode? directory)
    {
        return root.InodeOperations.Lookup(root, name, out directory) &&
            directory.InodeOperations.GetAttr(directory, out VfsStat stat) && stat.IsDirectory;
    }

    private static bool ReadFile(IVfsInode directory, string name, out byte[] image, out string reason)
        => ReadFile(directory, name, out image, out reason, out _);

    private static bool ReadFile(IVfsInode directory, string name, out byte[] image, out string reason, out long status)
    {
        image = [];
        status = CabiNumbers.StatusIoError;
        if (!directory.InodeOperations.Lookup(directory, name, out IVfsInode? node))
        {
            status = CabiNumbers.StatusNotFound;
            reason = "System command not found by directory lookup: " + name;
            return false;
        }
        if (!node.InodeOperations.GetAttr(node, out VfsStat stat))
        {
            reason = "Cannot read System command attributes: " + name;
            return false;
        }
        if (!stat.IsRegularFile || stat.Size == 0 || stat.Size > MaxImageBytes || node.FileOperations is not IFileOperations ops)
        {
            status = CabiNumbers.StatusInvalidExecutable;
            reason = "Empty, oversized or non-regular System command: " + name;
            return false;
        }
        byte[] bytes = new byte[(int)stat.Size];
        PrivateOpenFile file = new(node, ops);
        int at = 0;
        while (at < bytes.Length)
        {
            long count = ops.Read(file, bytes.AsSpan(at));
            if (count <= 0 || count > bytes.Length - at)
            {
                reason = "Incomplete System command read.";
                return false;
            }
            at += (int)count;
            file.Position = at;
        }
        // The FAT driver allocates no per-open resource; its Release calls
        // Fsync and writes metadata even for a read. Do not invoke it for
        // this private, read-only cursor. Drop only clears the inode cache.
        image = bytes;
        reason = "Read System:/Command/" + name;
        status = CabiNumbers.StatusOk;
        return true;
    }

    internal static bool IsCommandName(string name)
    {
        if (name.Length is < 1 or > 64)
        {
            return false;
        }
        foreach (char c in name)
        {
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    // Unlike the destructive-operation guard, a read failure is NOT a
    // positive disk identity. Require exactly one positively identified
    // provisioned partition and reject overlaps/ambiguous mounts.
    private static bool TryLocate(out Partition? partition, out string reason)
    {
        partition = null;
        Span<byte> sector = stackalloc byte[512];
        foreach (IBlockDevice disk in StorageManager.Devices)
        {
            if (disk.BlockSize != 512 || disk.BlockCount < BootStart + BootLength)
            {
                continue;
            }
            disk.ReadBlock(0, 1, sector);
            if (!MatchesMbr(sector)) { continue; }
            foreach (Partition candidate in StorageManager.GetPartitions(disk))
            {
                if (candidate.StartSector != BootStart || candidate.BlockCount != BootLength)
                {
                    continue;
                }
                if (partition != null)
                {
                    reason = "Multiple protected System partitions; refusing ambiguous disk selection.";
                    return false;
                }
                partition = candidate;
            }
        }
        if (partition == null)
        {
            reason = "Provisioned protected System partition not found.";
            return false;
        }
        foreach (VfsMount mount in VfsManager.Mounts)
        {
            // A FAT mount with no recorded partition identity cannot be
            // compared safely against the protected range.
            if (mount.Partition == null && mount.Name == FatBootstrap.DriverName)
            {
                reason = "An unidentified FAT mount is present; refusing private System access.";
                return false;
            }
            if (mount.Partition is Partition mounted && ReferenceEquals(mounted.Host, partition.Host) &&
                mounted.StartSector < BootStart + BootLength &&
                (mounted.StartSector >= BootStart || mounted.BlockCount > BootStart - mounted.StartSector))
            {
                reason = "Protected System range is already mounted; refusing concurrent access.";
                return false;
            }
        }
        partition.ReadBlock(0, 1, sector);
        if (sector[510] != 0x55 || sector[511] != 0xaa ||
            BinaryPrimitives.ReadUInt16LittleEndian(sector.Slice(11)) != 512 ||
            BinaryPrimitives.ReadUInt16LittleEndian(sector.Slice(17)) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(sector.Slice(22)) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(36)) == 0)
        {
            reason = "Protected partition does not have a FAT32 BPB.";
            return false;
        }
        reason = "Protected System partition identified.";
        return true;
    }

    internal static bool MatchesMbr(ReadOnlySpan<byte> sector)
    {
        if (sector.Length != 512 || sector[510] != 0x55 || sector[511] != 0xaa ||
            sector[446] != 0x80 || sector[450] != 0x0c ||
            BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(454)) != BootStart ||
            BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(458)) != BootLength)
        {
            return false;
        }
        // Refuse a malformed second/third/fourth partition that overlaps
        // the protected range rather than trusting the first entry alone.
        for (int index = 462; index <= 494; index += 16)
        {
            if (sector[index + 4] == 0) { continue; }
            ulong start = BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(index + 8));
            ulong count = BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(index + 12));
            if (start == 0 || count == 0 || (start < BootStart + BootLength && start + count > BootStart))
            {
                return false;
            }
        }
        return true;
    }

    private sealed class PrivateOpenFile(IVfsInode inode, IFileOperations operations) : IVfsOpenFile
    {
        public IVfsInode Inode { get; } = inode;
        public IFileOperations Operations { get; } = operations;
        public long Position { get; set; }
    }

    private sealed class ReadOnlyDevice(Partition partition) : IBlockDevice
    {
        public ulong BlockCount => partition.BlockCount;
        public ulong BlockSize => partition.BlockSize;
        public string Name => partition.Name;
        public void ReadBlock(ulong blockNo, ulong blockCount, Span<byte> data) => partition.ReadBlock(blockNo, blockCount, data);
        public void WriteBlock(ulong blockNo, ulong blockCount, ReadOnlySpan<byte> data) => throw new IOException("System command reader is read-only.");
        public void Flush() { }
    }
}
