using System;
using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

public sealed partial class VfsMappedFile
{
    // An image segment is a read-only backing source with a private writable
    // overlay, if permitted. Prefix padding and BSS always read as zeros.
    // The caller must keep the source file stable for the mapping lifetime.
    private sealed class ImageBacking : PageBacking
    {
        private readonly IVfsFileHandle _file;
        private readonly ulong _fileSize;
        private readonly ulong _inode;
        private readonly long _offset;
        private readonly int _prefix;
        private readonly int _fileBytes;
        private readonly int _length;
        private readonly byte[] _buffer = new byte[PageSize];

        internal ImageBacking(IVfsFileHandle file, VfsStat stat, long offset, int prefix,
            int fileBytes, int length)
        {
            _file = file;
            _fileSize = stat.Size;
            _inode = stat.InodeNumber;
            _offset = offset;
            _prefix = prefix;
            _fileBytes = fileBytes;
            _length = length;
        }

        internal override int Valid(int page) => page >= 0 && page < _length / PageSize ? PageSize : 0;

        internal override bool Load(int page, Frame frame)
        {
            if (Valid(page) == 0) { return false; }
            int start = page * PageSize;
            int left = Math.Max(start, _prefix);
            int right = Math.Min(start + PageSize, _prefix + _fileBytes);
            _buffer.AsSpan().Clear();
            try
            {
                if (right > left)
                {
                    long position = _offset + (left - _prefix);
                    if (!_file.TryStat(out VfsStat current) || current.Size != _fileSize ||
                        current.InodeNumber != _inode || !current.IsRegularFile ||
                        !_file.TrySeek(position, SeekWhence.Set) || _file.Position != position ||
                        _file.Read(_buffer.AsSpan(left - start, right - left)) != right - left) { return false; }
                }
                for (int i = 0; i < PageSize; i += 8)
                {
                    ulong word = global::System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(_buffer.AsSpan(i, 8));
                    frame.WriteWord(i / 8, word);
                }
                return true;
            }
            finally { _buffer.AsSpan().Clear(); }
        }

        internal override bool Save(int page, Frame frame) => false;
    }

    // Takes ownership of the handle even when admission fails. No public
    // mapping operation can write the underlying executable file.
    internal int AttachImageSegment(IVfsFileHandle file, VfsStat stat, long offset,
        int prefix, int fileBytes, int length, bool writable)
    {
        bool entered = false;
        bool adopted = false;
        try
        {
            if (length <= 0 || length % PageSize != 0 || prefix < 0 || prefix >= PageSize ||
            fileBytes < 0 || fileBytes > length - prefix || offset < 0 ||
            (ulong)offset > stat.Size || (ulong)fileBytes > stat.Size - (ulong)offset || !Enter()) { return 0; }
            entered = true;
            if (_cache != null || _disposed || !file.TryStat(out VfsStat current) ||
                !current.IsRegularFile || current.InodeNumber != stat.InodeNumber || current.Size != stat.Size) { return 0; }
            ProcessPager cache = new(_account, new ImageBacking(file, stat, offset, prefix, fileBytes, length), _cacheLimit, false);
            View root = new(1, 0, length, new Image(_privateLimit, 0, length), writable);
            _views[0] = root;
            _cache = cache;
            _source = file;
            _owned = file;
            adopted = true;
            _last = root.Id;
            if (writable) { ProvisionSwap(); }
            RegisterForReclaim();
            return root.Id;
        }
        finally
        {
            try { if (!adopted) { file.Dispose(); } }
            finally { if (entered) { Exit(); } }
        }
    }
}
