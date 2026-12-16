using Frame = Cosmos.Kernel.Core.Memory.ProcessPageAccount.Run;

namespace Cosmos.Kernel.System.FileSystem;

internal abstract class PageBacking
{
    internal abstract int Valid(int page);
    internal abstract bool Load(int page, Frame frame);
    internal abstract bool Save(int page, Frame frame);
}

// Serialized, bounded sparse-word compression. Allocate the metadata once.
// A dense replacement must leave both the old image and dirty resident
// frame available until the caller can retry or discard the mapping.
internal sealed class PackedPageStore : PageBacking
{
    internal const int Capacity = 16;
    private readonly int[] _counts;
    private readonly ushort[] _indices;
    private readonly ulong[] _values;
    private readonly ulong[] _checksums;
    internal int Saves { get; private set; }
    internal int Restores { get; private set; }
    internal int Rejected { get; private set; }

    internal PackedPageStore(int pages)
    {
        _counts = new int[pages];
        _indices = new ushort[checked(pages * Capacity)];
        _values = new ulong[_indices.Length];
        _checksums = new ulong[pages];
    }

    internal override int Valid(int page) => page >= 0 && page < _counts.Length ? 4096 : 0;

    internal override bool Save(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        int count = 0;
        for (int i = 0; i < 512; i++)
        {
            if (frame.ReadWord(i) != 0 && ++count > Capacity)
            {
                Rejected++;
                return false;
            }
        }

        int start = page * Capacity;
        int cursor = start;
        for (int i = 0; i < 512; i++)
        {
            ulong word = frame.ReadWord(i);
            if (word != 0)
            {
                _indices[cursor] = (ushort)i;
                _values[cursor++] = word;
            }
        }

        for (int i = cursor; i < start + _counts[page]; i++)
        {
            _values[i] = 0;
            _indices[i] = 0;
        }

        _checksums[page] = AnonymousPageStore.Checksum(frame);
        _counts[page] = count;
        Saves++;
        return true;
    }

    internal override bool Load(int page, Frame frame)
    {
        if (Valid(page) == 0)
        {
            return false;
        }

        for (int i = 0; i < 512; i++)
        {
            frame.WriteWord(i, 0);
        }

        int count = _counts[page];
        if (count == 0)
        {
            return true;
        }

        for (int i = 0; i < count; i++)
        {
            int at = page * Capacity + i;
            frame.WriteWord(_indices[at], _values[at]);
        }

        if (_checksums[page] != AnonymousPageStore.Checksum(frame))
        {
            return false;
        }

        Restores++;
        return true;
    }

    internal void Forget(int page)
    {
        int start = page * Capacity;
        global::System.Array.Clear(_values, start, Capacity);
        global::System.Array.Clear(_indices, start, Capacity);
        _counts[page] = 0;
        _checksums[page] = 0;
    }

    internal void Clear()
    {
        global::System.Array.Clear(_values, 0, _values.Length);
        global::System.Array.Clear(_indices, 0, _indices.Length);
        global::System.Array.Clear(_counts, 0, _counts.Length);
        global::System.Array.Clear(_checksums, 0, _checksums.Length);
    }
}
