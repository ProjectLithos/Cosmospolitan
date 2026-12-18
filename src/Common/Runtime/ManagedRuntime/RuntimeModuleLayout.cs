// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
// NativeAOT metadata layout follows the existing Cosmospolitan kernel declarations
// and the ReadyToRunHeader/ModuleHeaders definitions:
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses those definitions under the MIT license.
using Internal.Runtime;

namespace Cosmospolitan.Runtime.Shared;

internal readonly struct RuntimeModuleSection
{
    public readonly nuint Address;
    public readonly uint Bytes;
    public readonly bool HasExtent;

    internal RuntimeModuleSection(nuint address, uint bytes, bool hasExtent)
    {
        Address = address;
        Bytes = bytes;
        HasExtent = hasExtent;
    }
}

/// <summary>Common kernel/application metadata geometry and pointer decoding.</summary>
internal static unsafe class RuntimeModuleLayout
{
    internal const uint Signature = ReadyToRunHeaderConstants.Signature;
    internal const ushort MajorVersion = ReadyToRunHeaderConstants.CurrentMajorVersion;
    internal const ushort MinorVersion = ReadyToRunHeaderConstants.CurrentMinorVersion;
    internal const int HeaderBytes = 16;
    internal const int EntryBytes = 24;
    internal const byte EntryType = 1;
    internal const int HasEndPointer = (int)ModuleInfoFlags.HasEndPointer;
    internal const int GCStaticRegion = (int)ReadyToRunSectionType.GCStaticRegion;
    internal const int ThreadStaticRegion = (int)ReadyToRunSectionType.ThreadStaticRegion;
    internal const int TypeManagerIndirection = (int)ReadyToRunSectionType.TypeManagerIndirection;
    internal const int EagerCctor = (int)ReadyToRunSectionType.EagerCctor;
    internal const int FrozenObjectRegion = (int)ReadyToRunSectionType.FrozenObjectRegion;
    internal const int DehydratedData = (int)ReadyToRunSectionType.DehydratedData;
    internal const int ModuleInitializerList = (int)ReadyToRunSectionType.ModuleInitializerList;

    /// <summary>Preserve the existing trusted kernel section lookup, including its length convention.</summary>
    internal static nint FindSectionTrusted(void* header, int sectionCount, int sectionId, out int length)
    {
        ModuleInfoRow* rows = (ModuleInfoRow*)((byte*)header + HeaderBytes);
        length = 0;
        for (int i = 0; i < sectionCount; i++)
        {
            if ((int)rows[i].SectionId == sectionId)
            {
                length = rows[i].GetLength();
                return rows[i].Start;
            }
        }
        return 0;
    }

    /// <summary>The kernel's original relative-32 decoding, for trusted compiler data.</summary>
    internal static void* ReadRelative32Trusted(void* address) => (byte*)address + *(int*)address;

    internal static bool TryAddRelative32(nuint address, int delta, out nuint target)
    {
        target = 0;
        if (address == 0)
        {
            return false;
        }
        if (delta < 0)
        {
            nuint distance = (nuint)(-(long)delta);
            if (distance >= address)
            {
                return false;
            }
            target = address - distance;
        }
        else
        {
            if (address > nuint.MaxValue - (uint)delta)
            {
                return false;
            }
            target = address + (uint)delta;
        }
        return target != 0;
    }

    /// <summary>Read a pointer slot only inside a declared readable region, then validate its destination.</summary>
    internal static bool TryResolvePointer(in RuntimeImageMap image, nuint slot, bool relative,
        RuntimeImageAccess targetAccess, nuint targetBytes, out nuint target)
    {
        target = 0;
        nuint width = relative ? 4u : 8u;
        if ((slot & (width - 1)) != 0 || !image.Contains(slot, width, RuntimeImageAccess.Read))
        {
            return false;
        }
        nuint candidate;
        if (relative)
        {
            if (!TryAddRelative32(slot, *(int*)slot, out candidate))
            {
                return false;
            }
        }
        else
        {
            candidate = *(nuint*)slot;
        }
        if (!image.Contains(candidate, targetBytes, targetAccess))
        {
            return false;
        }
        target = candidate;
        return true;
    }

    /// <summary>
    /// Validate version/row geometry, strict compiler section order and all advertised extents
    /// in the supplied mapped image. A row without an end pointer has an unknown extent.
    /// </summary>
    internal static bool TryValidate(in RuntimeImageMap image, nuint headerAddress, out int sectionCount)
    {
        sectionCount = 0;
        if (sizeof(nuint) != 8 || sizeof(ReadyToRunHeader) != HeaderBytes ||
            sizeof(ModuleInfoRow) != EntryBytes || (headerAddress & 7) != 0 ||
            !image.Contains(headerAddress, HeaderBytes, RuntimeImageAccess.Read))
        {
            return false;
        }
        ReadyToRunHeader* header = (ReadyToRunHeader*)headerAddress;
        if (header->Signature != Signature || header->MajorVersion != MajorVersion ||
            header->MinorVersion != MinorVersion || header->Flags != 0 ||
            header->EntrySize != EntryBytes || header->EntryType != EntryType ||
            header->NumberOfSections > short.MaxValue ||
            !image.Contains(headerAddress, (nuint)(HeaderBytes + header->NumberOfSections * EntryBytes), RuntimeImageAccess.Read))
        {
            return false;
        }

        ModuleInfoRow* rows = (ModuleInfoRow*)(header + 1);
        int previousId = 0;
        for (int i = 0; i < header->NumberOfSections; i++)
        {
            ModuleInfoRow row = rows[i];
            if ((int)row.SectionId <= previousId || (row.Flags & ~HasEndPointer) != 0 ||
                !TryDecodeRow(in image, in row, out _))
            {
                return false;
            }
            previousId = (int)row.SectionId;
        }
        sectionCount = header->NumberOfSections;
        return true;
    }

    /// <summary>Look up a section after full metadata admission; input header remains immutable.</summary>
    internal static bool TryFind(in RuntimeImageMap image, nuint headerAddress, int sectionCount,
        int sectionId, out RuntimeModuleSection section)
    {
        section = default;
        if (sectionCount < 0 || sectionCount > short.MaxValue || (headerAddress & 7) != 0 ||
            !image.Contains(headerAddress, (nuint)(HeaderBytes + sectionCount * EntryBytes), RuntimeImageAccess.Read))
        {
            return false;
        }
        ModuleInfoRow* rows = (ModuleInfoRow*)((byte*)headerAddress + HeaderBytes);
        for (int i = 0; i < sectionCount; i++)
        {
            if ((int)rows[i].SectionId == sectionId)
            {
                ModuleInfoRow row = rows[i];
                return TryDecodeRow(in image, in row, out section);
            }
        }
        return false;
    }

    private static bool TryDecodeRow(in RuntimeImageMap image, in ModuleInfoRow row, out RuntimeModuleSection section)
    {
        section = default;
        nuint start = unchecked((nuint)row.Start);
        nuint end = unchecked((nuint)row.End);
        bool hasExtent = (row.Flags & HasEndPointer) != 0;
        if ((row.Flags & ~HasEndPointer) != 0 || (!hasExtent && end != 0) ||
            (hasExtent && (end < start || end - start > int.MaxValue)))
        {
            return false;
        }
        nuint bytes = hasExtent ? end - start : 0;
        // Zero-byte or unsized rows must still have a readable start address.
        if (!image.Contains(start, bytes == 0 ? 1u : bytes, RuntimeImageAccess.Read))
        {
            return false;
        }
        section = new RuntimeModuleSection(start, (uint)bytes, hasExtent);
        return true;
    }
}
