using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Cosmos.Kernel.System.FileSystem;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>Owns one newly created diagnostic file on the current Users mount.</summary>
/// <remarks>Never adopts existing entries, including files left by earlier boots.</remarks>
internal sealed class VmDiagnosticFixture
{
    private const string Users = "/Users";
    private const int MaxAttempts = 4096;
    private static int s_sequence;
    private readonly VfsMount _mount;
    private readonly IVfsDirectoryHandle _parent;
    private readonly string _name;
    private bool _closed;
    internal string Path { get; }
    internal IVfsFileHandle File { get; }

    private VmDiagnosticFixture(VfsMount mount, IVfsDirectoryHandle parent, string name, IVfsFileHandle file)
    {
        _mount = mount;
        _parent = parent;
        _name = name;
        Path = Users + "/" + name;
        File = file;
    }

    private static bool Mounted(VfsMount mount) => !mount.IsReadOnly &&
        VfsManager.TryGetMount(Users, out VfsMount? active) && active == mount;

    internal static bool TryCreate(VfsMount mount, IVfsDirectoryHandle parent,
        [NotNullWhen(true)] out VmDiagnosticFixture? fixture)
    {
        fixture = null;
        VfsMode mode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (!Mounted(mount)) { return false; }
            // FAT-compatible 8.3 name. The counter is shared across test kinds
            // and CPUs. On reboot or wrap, skip any surviving names unchanged.
            uint serial = unchecked((uint)Interlocked.Increment(ref s_sequence)) & 0x00ffffffu;
            string name = "VT" + serial.ToString("X6") + ".TMP";
            string path = Users + "/" + name;
            if (VfsManager.TryStat(path, out _)) { continue; }
            if (!parent.TryCreateFile(name, mode, out IVfsNodeHandle? node))
            {
                // A name may have appeared between lookup and create. Only
                // retry on a collision; do not hide a full or failed volume.
                if (Mounted(mount) && VfsManager.TryStat(path, out _)) { continue; }
                return false;
            }
            if (node is not IVfsFileHandle file)
            {
                node.Dispose();
                return false;
            }
            fixture = new VmDiagnosticFixture(mount, parent, name, file);
            return true;
        }
        return false;
    }

    // FAT's inode number is the first cluster (zero for a new empty file).
    // Compare against the live creation handle, not the original empty stat.
    private bool Matches(in VfsStat owned) => Mounted(_mount) && owned.IsRegularFile &&
        VfsManager.TryStat(Path, out VfsStat current) && current.IsRegularFile &&
        current.InodeNumber == owned.InodeNumber && current.Size == owned.Size;

    internal bool IsCurrent() => !_closed && Mounted(_mount) &&
        File.TryStat(out VfsStat owned) && Matches(owned);

    // The caller must release every other handle/worker before cleanup.
    // Never remove a path if the mount or observed file identity has changed.
    // The VFS has no atomic compare-and-unlink API; diagnostics require that
    // other users do not rename/replace their live fixtures concurrently.
    internal bool TryRemove()
    {
        if (_closed) { return false; }
        _closed = true;
        // FAT Release performs Fsync, which can rewrite a directory slot.
        // Do not close/flush a stale untracked creation handle after a
        // remount or replacement: abandon it and report cleanup failure.
        if (!Mounted(_mount) || !File.TryStat(out VfsStat owned) || !Matches(owned))
        {
            return false;
        }
        File.Dispose();
        return Matches(owned) && _parent.TryUnlink(_name) &&
            Mounted(_mount) && !VfsManager.TryStat(Path, out _);
    }
}
