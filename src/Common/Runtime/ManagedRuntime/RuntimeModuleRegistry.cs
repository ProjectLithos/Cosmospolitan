// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

internal struct RuntimeModuleRecord
{
    public nuint Header;
    public int SectionCount;
}

/// <summary>
/// Bounded table of logical NativeAOT modules in one already mapped application image.
/// The linker header pointer array may contain null padding/sentinels. No allocations,
/// raw-code calls or native-image admission occur here. Module indices are zero-based.
/// </summary>
internal unsafe struct RuntimeModuleRegistry
{
    private RuntimeImageMap _image;
    private RuntimeModuleRecord* _records;
    private int _count;
    private int _capacity;

    internal readonly int Count => _count;
    internal readonly bool IsInitialized => _records != null;
    internal readonly RuntimeImageMap Image => _image;
    internal readonly nuint Identity => (nuint)_records;

    /// <summary>All headers are validated before any registry storage is written.</summary>
    internal bool TryLoad(in RuntimeImageMap image, nuint* headerList, int listCount,
        RuntimeModuleRecord* records, int capacity)
    {
        if (IsInitialized || !image.IsInitialized || headerList == null || ((nuint)headerList & 7) != 0 ||
            records == null || ((nuint)records & 7) != 0 || listCount <= 0 || capacity <= 0 ||
            !RuntimeAddressRange.TryElementBytes(listCount, 8, out nuint listBytes) ||
            !image.Contains((nuint)headerList, listBytes, RuntimeImageAccess.Read) ||
            !RuntimeAddressRange.TryElementBytes(capacity, (uint)sizeof(RuntimeModuleRecord), out nuint recordBytes) ||
            image.OverlapsStorage((nuint)records, recordBytes))
        {
            return false;
        }

        int count = 0;
        for (int i = 0; i < listCount; i++)
        {
            nuint header = headerList[i];
            if (header == 0)
            {
                continue;
            }
            if (count == capacity || !RuntimeModuleLayout.TryValidate(in image, header, out _))
            {
                return false;
            }
            for (int j = 0; j < i; j++)
            {
                if (headerList[j] == header)
                {
                    return false;
                }
            }
            count++;
        }
        if (count == 0)
        {
            return false;
        }

        // The loader excludes mutation of the header table and metadata throughout admission.
        int index = 0;
        for (int i = 0; i < listCount; i++)
        {
            nuint header = headerList[i];
            if (header != 0)
            {
                records[index++] = new RuntimeModuleRecord
                {
                    Header = header,
                    SectionCount = ((RuntimeModuleHeader*)header)->SectionCount
                };
            }
        }
        for (int i = count; i < capacity; i++)
        {
            records[i] = default;
        }
        _records = records;
        _capacity = capacity;
        _count = count;
        _image = image;
        return true;
    }

    internal readonly bool TryGetHeader(int moduleIndex, out nuint header)
    {
        header = 0;
        if (moduleIndex < 0 || moduleIndex >= _count)
        {
            return false;
        }
        header = _records[moduleIndex].Header;
        return true;
    }

    internal readonly bool TryGetSection(int moduleIndex, int sectionId, out RuntimeModuleSection section)
    {
        section = default;
        return TryGetHeader(moduleIndex, out nuint header) &&
            RuntimeModuleLayout.TryFind(in _image, header, _records[moduleIndex].SectionCount, sectionId, out section);
    }

    internal readonly bool OverlapsStorage(nuint address, nuint bytes) =>
        _image.OverlapsStorage(address, bytes) || (_records != null &&
            RuntimeAddressRange.Overlaps(address, bytes, (nuint)_records, (nuint)_capacity * (nuint)sizeof(RuntimeModuleRecord)));

    internal readonly bool Matches(in RuntimeModuleRegistry other) =>
        IsInitialized && Identity == other.Identity && _count == other._count;
}
