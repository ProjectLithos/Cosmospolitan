using Cosmos.Kernel.System.FileSystem.Fat;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

public sealed partial class VfsMappedFile
{
    private ScratchExtent? _scratch;

    // Called once during mapping setup. Keep all VFS calls outside the account lock.
    private void ProvisionSwap()
    {
        if (_membership == null || _swap != null || _scratch != null) { return; }
        int slots = _account.ReserveMappingSlots(_membership, _privateLimit, _anonymous);
        if (slots == 0) { return; }
        ScratchExtent? extent = null;
        try
        {
            extent = ScratchExtent.Create(slots);
            if (extent != null && AttachSwap(extent.File, slots, extent))
            {
                _scratch = extent;
            }
        }
        finally
        {
            if (_scratch == null)
            {
                try { extent?.Release(); }
                finally { _account.CancelMappingSlots(_membership); }
            }
        }
    }

    internal uint ScratchId => _scratch?.Identity ?? 0;
    internal bool ScratchReleased { get; private set; }

    internal bool SwapUsage(out int stored, out int writes, out int loads, out int rejected)
    {
        stored = writes = loads = rejected = 0;
        if (!Enter()) { return false; }
        try
        {
            if (_swap == null) { return false; }
            stored = _onDisk;
            writes = _swap.Saves;
            loads = _swap.Restores;
            rejected = _swap.Rejected;
            return true;
        }
        finally { Exit(); }
    }

    private void ReleaseScratch()
    {
        ScratchExtent? extent = _scratch;
        if (extent == null) { return; }
        _scratch = null;
        ResetSwapSlots();
        _swap = null;
        ScratchReleased = extent.Release();
    }

    // A detached inode has no parent, directory slot or published path.
    // Only this handle can reach the preallocated chain through the VFS.
    private sealed class ScratchExtent : FilePageStore
    {
        private static readonly global::Cosmos.Kernel.Core.Scheduler.Mutex s_allocation = new();
        private readonly VfsMount _mount;
        private readonly FatInode _inode;
        private readonly byte[] _zero;
        internal IVfsFileHandle File { get; }
        internal uint Identity => _inode.FirstCluster;

        private ScratchExtent(VfsMount mount, FatInode inode, IVfsFileHandle file, int length)
            : base(file, length)
        {
            _mount = mount;
            _inode = inode;
            File = file;
            _zero = new byte[inode.Superblock.Boot.BytesPerCluster];
        }

        private bool Mounted => VfsManager.TryGetMount("/Users", out VfsMount? active) &&
            active == _mount && !_mount.IsReadOnly;

        internal override bool Load(int page, Frame frame)
        {
            try { return Mounted && base.Load(page, frame) && Mounted; }
            finally { ClearTransferBuffer(); }
        }

        internal override bool Save(int page, Frame frame)
        {
            try { return Mounted && base.Save(page, frame) && Mounted; }
            finally { ClearTransferBuffer(); }
        }

        internal static ScratchExtent? Create(int slots)
        {
            if (slots < 2 || slots > MaxPrivatePages || !VfsManager.TryGetMount("/Users", out VfsMount? mount) ||
                mount.IsReadOnly || mount.Superblock is not FatSuperblock volume) { return null; }
            int length = slots * PageSize;
            FatInode inode = new(volume, string.Empty, FatAttr.None, 0, 0, null,
                FatInode.NoDirEntryOffset, 0);
            VfsFileHandle file = new(string.Empty, inode, new FatOpenFile(inode, volume.FileOps));
            ScratchExtent extent = new(mount, inode, file, length);
            bool ready = false;
            s_allocation.Acquire();
            try
            {
                if (!extent.Mounted || !volume.GrowZeroFilled(inode, (uint)length) ||
                    !file.TryFlush() || !extent.Mounted) { return null; }
                ready = true;
                return extent;
            }
            finally
            {
                try
                {
                    if (!ready) { extent.CloseChain(); }
                }
                finally { s_allocation.Release(); }
            }
        }

        // A detached or replaced volume must never receive stale cluster
        // writes. On failed clearing leave the chain allocated, not reusable.
        private bool CloseChain()
        {
            if (!Mounted) { return false; }
            FatSuperblock volume = _inode.Superblock;
            try
            {
                foreach (uint cluster in _inode.ResolveChain())
                {
                    if (!Mounted) { return false; }
                    volume.WriteCluster(cluster, _zero);
                }
                volume.Flush();
            }
            finally
            {
                if (Mounted) { File.Dispose(); }
            }
            if (!Mounted) { return false; }
            volume.TruncateChain(_inode, 0);
            _inode.Size = 0;
            volume.Flush();
            return true;
        }

        internal bool Release()
        {
            s_allocation.Acquire();
            try { return CloseChain(); }
            finally { s_allocation.Release(); }
        }
    }
}
