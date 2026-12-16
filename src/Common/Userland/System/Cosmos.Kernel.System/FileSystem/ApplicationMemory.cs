using System;
using System.Buffers.Binary;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.System.FileSystem;

// Prepares a fixed-address ELF64 x86-64 image for an already registered
// process. This is the loader's memory half, not an application scheduler.
// The launcher must exclude source-file mutation and supply the native root,
// initial user registers, stack contents, NX leaf flags and trap routing.
internal sealed class ApplicationMemory : IDisposable
{
    private const ulong Page = 4096;
    private const ulong UserEnd = 1UL << 47;
    private readonly VfsMappedFile?[] _segments;
    private readonly ProcessFaultMap _table;
    internal ProcessFaultMap Faults => _table;
    internal ulong Entry { get; }
    internal ulong StackTop { get; }
    internal ulong InitialStackPointer => StackTop - 48;
    internal ProcessFaultMap.Pager CreatePager() => new(_table);
    internal bool SetHeapPages(int pages) => _table.SetHeapPages(pages);
    internal bool TrimStack(int pages) => _table.TrimStack(pages);
    private bool _layout;

    private ApplicationMemory(ProcessRecord owner, int segments, ulong entry, ulong stackTop)
    {
        _table = new ProcessFaultMap(owner);
        _segments = new VfsMappedFile?[segments];
        Entry = entry;
        StackTop = stackTop;
    }

    private readonly struct Segment
    {
        internal readonly ulong Start;
        internal readonly int Length;
        internal readonly int Prefix;
        internal readonly long Offset;
        internal readonly int FileBytes;
        internal readonly bool Writable;
        internal readonly bool Executable;

        internal Segment(ulong start, int length, int prefix, long offset, int fileBytes, uint flags)
        {
            Start = start;
            Length = length;
            Prefix = prefix;
            Offset = offset;
            FileBytes = fileBytes;
            Writable = (flags & 2) != 0;
            Executable = (flags & 1) != 0;
        }
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));
    private static ulong U64(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8));

    private static bool ReadAt(IVfsFileHandle file, ulong offset, Span<byte> bytes) =>
        offset <= long.MaxValue && file.TrySeek((long)offset, SeekWhence.Set) &&
        file.Position == (long)offset && file.Read(bytes) == bytes.Length;

    internal static ApplicationMemory? Load(ProcessRecord owner, string path, ulong heapStart, int heapPages,
        int heapQuota, ulong stackStart, int stackPages, int stackQuota)
    {
        if (owner.StopRequested || SchedulerManager.CurrentMemoryOwner() != owner ||
            heapPages < 1 || stackPages < 1 || stackPages > VfsMappedFile.MaxPrivatePages ||
            stackStart >= UserEnd || (ulong)stackPages * Page > UserEnd - stackStart ||
            !VfsManager.TryOpenFile(path, out IVfsFileHandle? file)) { return null; }
        ApplicationMemory? image = null;
        bool ready = false;
        try
        {
            if (!file.TryStat(out VfsStat stat) || !stat.IsRegularFile || stat.Size < 64 || stat.Size > long.MaxValue) { return null; }
            Span<byte> header = stackalloc byte[64];
            if (!ReadAt(file, 0, header) || U32(header, 0) != 0x464c457f ||
                header[4] != 2 || header[5] != 1 || header[6] != 1 ||
                U16(header, 16) != 2 || U16(header, 18) != 62 || U32(header, 20) != 1 ||
                U16(header, 52) != 64 || U16(header, 54) != 56) { return null; }
            ulong entry = U64(header, 24);
            ulong phoff = U64(header, 32);
            int count = U16(header, 56);
            if (entry < Page || entry >= UserEnd || count < 1 || count > 128 ||
                phoff < 64 || phoff > stat.Size || (ulong)count * 56 > stat.Size - phoff) { return null; }
            Segment[] segments = new Segment[count];
            int used = 0;
            bool entryFound = false;
            Span<byte> ph = stackalloc byte[56];
            for (int i = 0; i < count; i++)
            {
                if (!ReadAt(file, phoff + (ulong)i * 56, ph)) { return null; }
                uint type = U32(ph, 0);
                uint flags = U32(ph, 4);
                // Reject dynamic linking, interpreter, TLS and executable stack.
                if (type == 2 || type == 3 || type == 7 || (type == 0x6474e551 && (flags & 1) != 0)) { return null; }
                if (type != 1) { continue; }
                ulong offset = U64(ph, 8);
                ulong address = U64(ph, 16);
                ulong fileBytes = U64(ph, 32);
                ulong memoryBytes = U64(ph, 40);
                ulong alignment = U64(ph, 48);
                if ((flags & ~7u) != 0 || (flags & 4) == 0 || (flags & 3) == 3 ||
                    address < Page || address >= UserEnd || memoryBytes < fileBytes || memoryBytes > UserEnd - address ||
                    offset > stat.Size || fileBytes > stat.Size - offset || (offset & (Page - 1)) != (address & (Page - 1)) ||
                    (alignment > 1 && ((alignment & (alignment - 1)) != 0 || offset % alignment != address % alignment))) { return null; }
                if (memoryBytes == 0) { continue; }
                ulong start = address & ~(Page - 1);
                int prefix = (int)(address - start);
                ulong length = (memoryBytes + (ulong)prefix + Page - 1) & ~(Page - 1);
                if (length > (ulong)VfsMappedFile.MaxPrivatePages * Page || length > UserEnd - start) { return null; }
                for (int j = 0; j < used; j++)
                {
                    Segment other = segments[j];
                    if (start < other.Start + (ulong)other.Length && other.Start < start + length) { return null; }
                }
                segments[used++] = new Segment(start, (int)length, prefix, (long)offset, (int)fileBytes, flags);
                if ((flags & 1) != 0 && entry >= address && entry - address < fileBytes) { entryFound = true; }
            }
            if (!entryFound) { return null; }
            image = new ApplicationMemory(owner, used, entry, stackStart + (ulong)stackPages * Page);
            for (int i = 0; i < used; i++)
            {
                Segment part = segments[i];
                VfsMappedFile mapping = new(8, part.Writable ? part.Length / (int)Page : 0);
                image._segments[i] = mapping;
                if (!mapping.BelongsTo(owner) || !VfsManager.TryOpenFile(path, out IVfsFileHandle? source)) { return null; }
                int view = mapping.AttachImageSegment(source, stat, part.Offset, part.Prefix, part.FileBytes, part.Length, part.Writable);
                if (view == 0 || !image._table.AddImageSegment(part.Start, mapping, view, part.Writable, part.Executable)) { return null; }
            }
            if (!image._table.ReserveLayout(heapStart, heapPages, stackStart, stackPages, heapQuota, stackQuota)) { return null; }
            image._layout = true;
            if (!image._table.InitializeApplicationStack()) { return null; }
            ready = true;
            return image;
        }
        catch (OutOfMemoryException) { return null; }
        finally
        {
            try { file.Dispose(); }
            finally { if (!ready) { image?.Dispose(); } }
        }
    }

    // The launcher must detach all translations and return the last lease
    // before disposal. Account retirement also disposes registered mappings.
    public void Dispose()
    {
        if (_layout)
        {
            if (!_table.ReleaseLayout()) { return; }
            _layout = false;
        }
        for (int i = _segments.Length - 1; i >= 0; i--)
        {
            _segments[i]?.Dispose();
            _segments[i] = null;
        }
    }
}
