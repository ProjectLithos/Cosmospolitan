// This code is licensed under the BSD 3-Clause license (see LICENSE for details).

namespace Cosmospolitan.Runtime.Shared;

/// <summary>One decoded, still-uninitialized compiler GC-static base descriptor.</summary>
internal readonly struct RuntimeStaticDescriptor
{
    public readonly nuint Cell;
    public readonly nuint MethodTable;
    public readonly nuint PreinitializedData;

    internal RuntimeStaticDescriptor(nuint cell, nuint methodTable, nuint preinitializedData)
    {
        Cell = cell;
        MethodTable = methodTable;
        PreinitializedData = preinitializedData;
    }
}

/// <summary>
/// Decode the same GCStaticRegion indirections and tags as the kernel's InitializeStatics.
/// The compiler-specific host still supplies real MethodTable geometry and preinit data length.
/// </summary>
internal static unsafe class RuntimeModuleStatics
{
    private const uint Uninitialized = 1;
    private const uint HasPreinitializedData = 2;
    private const uint TagMask = Uninitialized | HasPreinitializedData;

    internal static bool TryGetCount(in RuntimeModuleRegistry registry, int moduleIndex, bool relative, out int count)
    {
        count = 0;
        if (!registry.TryGetHeader(moduleIndex, out _))
        {
            return false;
        }
        if (!registry.TryGetSection(moduleIndex, RuntimeModuleLayout.GCStaticRegion, out RuntimeModuleSection section))
        {
            return true;
        }
        uint width = relative ? 4u : 8u;
        if (!section.HasExtent || section.Bytes % width != 0 || (section.Address & (width - 1)) != 0)
        {
            return false;
        }
        count = (int)(section.Bytes / width);
        return true;
    }

    /// <summary>Locate the writable pointer cell; the slot list remains unchanged after initialization.</summary>
    internal static bool TryGetCell(in RuntimeModuleRegistry registry, int moduleIndex, int index,
        bool relative, out nuint cell)
    {
        cell = 0;
        if (!TryGetCount(in registry, moduleIndex, relative, out int count) || index < 0 || index >= count ||
            !registry.TryGetSection(moduleIndex, RuntimeModuleLayout.GCStaticRegion, out RuntimeModuleSection section))
        {
            return false;
        }
        RuntimeImageMap image = registry.Image;
        uint width = relative ? 4u : 8u;
        if (!RuntimeModuleLayout.TryResolvePointer(in image, section.Address + (uint)index * width, relative,
            RuntimeImageAccess.Read | RuntimeImageAccess.Write, 8, out nuint address) || (address & 7) != 0)
        {
            return false;
        }
        cell = address;
        return true;
    }

    /// <summary>
    /// Preflight an uninitialized compiler cell (never run again after it is replaced by an object).
    /// The relative encoding is based on the cell itself, including the low two tag bits.
    /// </summary>
    internal static bool TryDescribeUninitialized(in RuntimeModuleRegistry registry, int moduleIndex, int index,
        bool relative, out RuntimeStaticDescriptor descriptor)
    {
        descriptor = default;
        if (!TryGetCell(in registry, moduleIndex, index, relative, out nuint cell))
        {
            return false;
        }
        RuntimeImageMap image = registry.Image;
        nuint tagged;
        if (relative)
        {
            if (!RuntimeModuleLayout.TryAddRelative32(cell, *(int*)cell, out tagged))
            {
                return false;
            }
        }
        else
        {
            tagged = *(nuint*)cell;
        }
        if ((tagged & Uninitialized) == 0)
        {
            return false;
        }
        nuint methodTable = tagged & ~(nuint)TagMask;
        if ((methodTable & 7) != 0 || !image.Contains(methodTable, 8, RuntimeImageAccess.Read))
        {
            return false;
        }

        nuint preinitializedData = 0;
        if ((tagged & HasPreinitializedData) != 0)
        {
            nuint width = relative ? 4u : 8u;
            // The absolute form's second pointer must also be in a readable range.
            if (cell > nuint.MaxValue - width ||
                !RuntimeModuleLayout.TryResolvePointer(in image, cell + width, relative,
                    RuntimeImageAccess.Read, 1, out preinitializedData))
            {
                return false;
            }
        }
        descriptor = new RuntimeStaticDescriptor(cell, methodTable, preinitializedData);
        return true;
    }
}
