using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.Heap;

namespace Cosmos.Kernel.Core.Memory;

/// <summary>Physical page allocator over disjoint boot-memory arenas.</summary>
internal static unsafe class PageAllocator
{
    public const ulong PageSize = 4096;
    public const ulong DefaultHhdmOffset = AddressSpace.KernelSpaceStart;

    // The legacy base and span describe the primary arena only. RAT indices
    // are now logical indices, not offsets from RamStart outside that arena.
    public static byte* RamStart;
    public static ulong RamSize;
    public static ulong TotalPageCount;
    public static ulong FreePageCount { get; private set; }
    private static byte* s_mRAT;
    public static ulong RatAddress => (ulong)s_mRAT;
    private static Scheduler.SpinLock s_ratLock;
    internal static ulong ScrubbedPages { get; private set; }
    internal static ulong RejectedFrees { get; private set; }

    // Unmanaged boot metadata: no heap or GC allocation is possible here.
    private struct Arena
    {
        internal byte* Start;
        internal ulong Physical;
        internal ulong Count;
        internal ulong First;
        internal ulong Free;
        internal ulong SingleHint;
        internal ulong RunHint;
        // A complete failed scan proves that no run of this size or greater
        // exists until some pages are freed. Zero means no known bound.
        internal ulong FailedRun;
    }

    private static Arena* s_arenas;
    private static ulong s_arenaCount;
    private static ulong s_fragmentationRequest;

    // A scheduled reclamation worker consumes this request. The allocator
    // never invokes a delegate, allocates metadata, or waits for I/O here.
    internal static ulong TakeFragmentationRequest()
    {
        using (s_ratLock.AcquireIrqSafe())
        {
            ulong request = s_fragmentationRequest;
            s_fragmentationRequest = 0;
            return request;
        }
    }

    public static ulong VirtualToPhysical(ulong virtualAddress)
    {
        if (virtualAddress >= AddressSpace.KernelImageWindow)
        {
            Serial.WriteString("[PageAllocator] ERROR: kernel image is not an HHDM alias\n");
            throw new ArgumentOutOfRangeException(nameof(virtualAddress),
                "Kernel-image addresses have no HHDM alias; copy to a heap buffer for DMA.");
        }

        ulong offset = AddressSpace.HhdmOffset;
        return virtualAddress >= offset ? virtualAddress - offset : virtualAddress;
    }

    /// <summary>Reject device windows overlapping any managed physical arena.</summary>
    public static bool OverlapsHeap(ulong physicalBase, ulong length)
    {
        if (length == 0) { return false; }
        // Fail closed on wrapped device windows.
        if (length > ulong.MaxValue - physicalBase) { return true; }
        ulong end = physicalBase + length;
        for (ulong i = 0; i < s_arenaCount; i++)
        {
            Arena* arena = s_arenas + i;
            if (physicalBase < arena->Physical + arena->Count * PageSize && end > arena->Physical)
            {
                return true;
            }
        }
        return false;
    }

    // Only complete, page-aligned usable entries are admitted. Reject an
    // overlapping entry rather than trying to resolve contradictory firmware
    // descriptors. This also prevents double ownership of duplicated RAM.
    private static bool TryRegion(ulong index, out ulong start, out ulong pages)
    {
        start = pages = 0;
        LimineMemmapEntry* entry = Limine.MemoryMap.Response->Entries[index];
        if (entry == null || entry->Type != LimineMemmapType.Usable) { return false; }
        ulong raw = (ulong)entry->Base;
        ulong size = entry->Length;
        if (size == 0 || size > ulong.MaxValue - raw || raw > ulong.MaxValue - (PageSize - 1))
        {
            return false;
        }
        ulong end = (raw + size) & ~(PageSize - 1);
        start = (raw + PageSize - 1) & ~(PageSize - 1);
        // Never hand out physical page zero, including on identity-mapped targets.
        if (start == 0) { start = PageSize; }
        if (end <= start) { return false; }
        for (ulong j = 0; j < Limine.MemoryMap.Response->EntryCount; j++)
        {
            if (j == index) { continue; }
            LimineMemmapEntry* other = Limine.MemoryMap.Response->Entries[j];
            if (other == null) { continue; }
            ulong otherStart = (ulong)other->Base;
            ulong otherSize = other->Length;
            if (otherSize == 0) { continue; }
            if (otherSize > ulong.MaxValue - otherStart) { return false; }
            if (start < otherStart + otherSize && end > otherStart) { return false; }
        }
#if !ARCH_ARM64
        ulong offset = AddressSpace.HhdmOffset;
        if (end > ulong.MaxValue - offset || end + offset > AddressSpace.KernelImageWindow)
        {
            return false;
        }
#endif
        pages = (end - start) / PageSize;
        return true;
    }

    private static byte* VirtualBase(ulong physical)
    {
#if ARCH_ARM64
        return (byte*)physical;
#else
        return (byte*)(physical + AddressSpace.HhdmOffset);
#endif
    }

    /// <summary>Initialize arenas and a single compact, logically indexed RAT.</summary>
    public static void InitializeHeap(byte* aStartPtr, ulong aSize)
    {
        // The bootloader map is authoritative; preserve the existing caller
        // signature, but do not allocate from unverified hints.
        _ = aStartPtr;
        _ = aSize;
        if (Limine.MemoryMap.Response == null)
        {
            throw new InvalidOperationException("No Limine memory map");
        }
        ulong largest = 0;
        ulong largestIndex = 0;
        ulong largestStart = 0;
        ulong total = 0;
        ulong arenas = 0;
        ulong entries = Limine.MemoryMap.Response->EntryCount;
        for (ulong i = 0; i < entries; i++)
        {
            if (!TryRegion(i, out ulong start, out ulong pages)) { continue; }
            // Free(uint) is an existing API. Keep every logical index
            // representable instead of silently truncating a page number.
            if (pages > uint.MaxValue - total)
            {
                throw new InvalidOperationException("Physical page index capacity exceeded");
            }
            total += pages;
            arenas++;
            if (pages > largest)
            {
                largest = pages;
                largestIndex = i;
                largestStart = start;
            }
        }
        if (largest == 0) { throw new InvalidOperationException("No safe usable memory region"); }

        ulong descriptorBytes = arenas * (ulong)sizeof(Arena);
        ulong descriptorPages = (descriptorBytes + PageSize - 1) / PageSize;
        ulong ratPages = (total + PageSize - 1) / PageSize;
        ulong metadataPages = descriptorPages + ratPages;
        if (metadataPages >= largest)
        {
            throw new InvalidOperationException("Insufficient contiguous boot metadata memory");
        }
        RamStart = VirtualBase(largestStart);
        RamSize = (largest - metadataPages) * PageSize;
        s_mRAT = RamStart + RamSize;
        s_arenas = (Arena*)(s_mRAT + ratPages * PageSize);
        ClearRun(s_mRAT, metadataPages);
        TotalPageCount = total;
        s_arenaCount = 0;
        ulong first = 0;
        AddArena(largestStart, largest, ref first);
        for (ulong i = 0; i < entries; i++)
        {
            if (i == largestIndex || !TryRegion(i, out ulong start, out ulong pages)) { continue; }
            AddArena(start, pages, ref first);
        }
        if (first != total || s_arenaCount != arenas)
        {
            throw new InvalidOperationException("Boot memory map changed during initialization");
        }
        // Reserve every metadata page in the primary arena before publishing
        // free counts. No allocation can ever bridge the arena boundary.
        for (ulong i = largest - metadataPages; i < largest; i++)
        {
            s_mRAT[i] = (byte)PageType.PageAllocator;
        }
        s_arenas[0].Free -= metadataPages;
        s_arenas[0].RunHint = largest - metadataPages;
        FreePageCount = total - metadataPages;
        Serial.WriteString("[PageAllocator] Physical arenas: ");
        Serial.WriteNumber(s_arenaCount);
        Serial.WriteString("; total pages: ");
        Serial.WriteNumber(TotalPageCount);
        Serial.WriteString("; free pages: ");
        Serial.WriteNumber(FreePageCount);
        Serial.WriteString("\n");
        for (ulong i = 0; i < s_arenaCount; i++)
        {
            Arena* arena = s_arenas + i;
            Serial.WriteString("[PageAllocator] Arena ");
            Serial.WriteNumber(i);
            Serial.WriteString(": physical base 0x");
            Serial.WriteHex(arena->Physical);
            Serial.WriteString(", pages ");
            Serial.WriteNumber(arena->Count);
            Serial.WriteString(", free ");
            Serial.WriteNumber(arena->Free);
            Serial.WriteString("\n");
        }
        SmallHeap.Init();
    }

    private static void AddArena(ulong physical, ulong count, ref ulong first)
    {
        Arena* arena = s_arenas + s_arenaCount;
        *arena = new Arena
        {
            Start = VirtualBase(physical),
            Physical = physical,
            Count = count,
            First = first,
            Free = count,
            RunHint = count
        };
        s_arenaCount++;
        first += count;
    }

    // Search small allocations from the bottom and runs from the top.
    // Retry the complete arena only when the hint misses, then remember
    // the failed size until a free operation invalidates the bound.
    private static ulong Find(Arena* arena, ulong count)
    {
        if (count > arena->Free || (arena->FailedRun != 0 && count >= arena->FailedRun))
        {
            return ulong.MaxValue;
        }
        byte* rat = s_mRAT + arena->First;
        if (count == 1)
        {
            for (ulong i = arena->SingleHint; i < arena->Count; i++)
            {
                if (rat[i] == (byte)PageType.Empty)
                {
                    arena->SingleHint = i + 1;
                    return i;
                }
            }
            // The hint invariant is maintained on every free; this fallback
            // also handles a conservative hint after a failed allocation.
            for (ulong i = 0; i < arena->SingleHint; i++)
            {
                if (rat[i] == (byte)PageType.Empty)
                {
                    arena->SingleHint = i + 1;
                    return i;
                }
            }
        }
        else
        {
            ulong index = FindRun(rat, arena->RunHint, count);
            if (index == ulong.MaxValue && arena->RunHint != arena->Count)
            {
                index = FindRun(rat, arena->Count, count);
            }
            if (index != ulong.MaxValue)
            {
                arena->RunHint = index;
                return index;
            }
        }
        if (arena->FailedRun == 0 || count < arena->FailedRun) { arena->FailedRun = count; }
        return ulong.MaxValue;
    }

    private static ulong FindRun(byte* rat, ulong end, ulong count)
    {
        ulong consecutive = 0;
        while (end != 0)
        {
            end--;
            if (rat[end] == (byte)PageType.Empty)
            {
                consecutive++;
                if (consecutive == count) { return end; }
            }
            else { consecutive = 0; }
        }
        return ulong.MaxValue;
    }

    /// <summary>Allocate one physically contiguous run without crossing an arena.</summary>
    public static void* AllocPages(PageType aType, ulong aPageCount = 1, bool zero = false) =>
        Allocate(aType, aPageCount, zero, false);

    // Process frames have explicit ownership and physical-address translation.
    // Prefer secondary arenas for their single-page allocations, preserving
    // the primary region's large contiguous space for kernel/DMA requests.
    internal static void* AllocProcessPages(ulong count) =>
        Allocate(PageType.Unmanaged, count, true, count == 1);

    private static void* Allocate(PageType aType, ulong aPageCount, bool zero, bool preferSecondary)
    {
        if (aPageCount == 0 || aPageCount > TotalPageCount ||
            aType is PageType.Empty or PageType.Extension or PageType.Scrubbing or PageType.PageAllocator)
        {
            return null;
        }
        byte* address = null;
        using (s_ratLock.AcquireIrqSafe())
        {
            if (aPageCount > FreePageCount) { return null; }
            for (ulong i = 0; i < s_arenaCount; i++)
            {
                ulong selected = i;
                if (preferSecondary)
                {
                    selected = i + 1 == s_arenaCount ? 0 : i + 1;
                }
                Arena* arena = s_arenas + selected;
                ulong index = Find(arena, aPageCount);
                if (index == ulong.MaxValue) { continue; }
                byte* rat = s_mRAT + arena->First + index;
                rat[0] = (byte)aType;
                for (ulong j = 1; j < aPageCount; j++) { rat[j] = (byte)PageType.Extension; }
                arena->Free -= aPageCount;
                FreePageCount -= aPageCount;
                address = arena->Start + index * PageSize;
                break;
            }
            if (address == null && aPageCount > 1)
            {
                // Don't request the impossible: no single arena could ever
                // satisfy a physically contiguous allocation larger than it.
                for (ulong i = 0; i < s_arenaCount; i++)
                {
                    if (s_arenas[i].Count >= aPageCount)
                    {
                        s_fragmentationRequest = Math.Max(s_fragmentationRequest, aPageCount);
                        break;
                    }
                }
            }
        }
        if (address != null && zero) { ClearRun(address, aPageCount); }
        return address;
    }

    private static Arena* FindAddress(void* address, out ulong index)
    {
        ulong value = (ulong)address;
        for (ulong i = 0; i < s_arenaCount; i++)
        {
            Arena* arena = s_arenas + i;
            ulong start = (ulong)arena->Start;
            if (value >= start && value - start < arena->Count * PageSize)
            {
                index = (value - start) / PageSize;
                return arena;
            }
        }
        index = 0;
        return null;
    }

    private static Arena* FindIndex(ulong index)
    {
        for (ulong i = 0; i < s_arenaCount; i++)
        {
            Arena* arena = s_arenas + i;
            if (index >= arena->First && index - arena->First < arena->Count) { return arena; }
        }
        return null;
    }

    private static ulong Head(Arena* arena, ulong index)
    {
        byte* rat = s_mRAT + arena->First;
        while (index != 0 && rat[index] == (byte)PageType.Extension) { index--; }
        return index;
    }

    public static uint GetFirstPageAllocatorIndex(void* aPtr)
    {
        Arena* arena = FindAddress(aPtr, out ulong index);
        if (arena == null) { throw new InvalidOperationException("Address outside managed physical memory"); }
        return (uint)(arena->First + Head(arena, index));
    }

    public static byte* GetPagePtr(void* aPtr) => (byte*)((ulong)aPtr & ~(PageSize - 1));

    public static PageType GetPageType(void* aPtr) => GetAllocation(aPtr, out _);

    // The caller keeps the allocation alive during inspection. GC callers
    // already quiesce managed mutators. Arena descriptors never move.
    public static PageType GetAllocation(void* aPtr, out byte* aStart)
    {
        aStart = null;
        Arena* arena = FindAddress(aPtr, out ulong index);
        if (arena == null) { return PageType.Empty; }
        index = Head(arena, index);
        PageType type = (PageType)s_mRAT[arena->First + index];
        if (type is PageType.Empty or PageType.Extension) { return PageType.Empty; }
        aStart = arena->Start + index * PageSize;
        return type;
    }

    // Resolve the run under the same IRQ-safe lock used to mark it. Keep
    // extensions occupied while scrubbing outside the lock.
    public static void Free(uint aPageIdx) => FreeRun(FindIndex(aPageIdx), aPageIdx, false);

    public static void Free(void* aPtr)
    {
        Arena* arena = FindAddress(aPtr, out ulong index);
        FreeRun(arena, arena == null ? 0 : arena->First + index, true);
    }

    private static void FreeRun(Arena* arena, ulong logicalIndex, bool interior)
    {
        ulong index;
        ulong end;
        using (s_ratLock.AcquireIrqSafe())
        {
            if (arena == null) { RejectedFrees++; return; }
            index = logicalIndex - arena->First;
            if (interior) { index = Head(arena, index); }
            byte* rat = s_mRAT + arena->First;
            if ((PageType)rat[index] is PageType.Empty or PageType.Extension or PageType.PageAllocator or PageType.Scrubbing)
            {
                RejectedFrees++;
                return;
            }
            end = index + 1;
            while (end < arena->Count && rat[end] == (byte)PageType.Extension) { end++; }
            rat[index] = (byte)PageType.Scrubbing;
        }
        ulong count = end - index;
        ClearRun(arena->Start + index * PageSize, count);
        using (s_ratLock.AcquireIrqSafe())
        {
            byte* rat = s_mRAT + arena->First;
            for (ulong i = index; i < end; i++) { rat[i] = (byte)PageType.Empty; }
            arena->Free += count;
            FreePageCount += count;
            ScrubbedPages += count;
            arena->FailedRun = 0;
            if (index < arena->SingleHint) { arena->SingleHint = index; }
            if (end > arena->RunHint) { arena->RunHint = end; }
        }
    }

    private static void ClearRun(byte* address, ulong count)
    {
        ulong* words = (ulong*)address;
        ulong length = count * (PageSize / sizeof(ulong));
        for (ulong i = 0; i < length; i++) { words[i] = 0; }
    }

    public static MemoryBlock? AllocBlock(PageType aType, ulong aPageCount, bool zero = false)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(aPageCount, uint.MaxValue / PageSize);
        void* pages = AllocPages(aType, aPageCount, zero);
        return pages == null ? null : new MemoryBlock((ulong)pages, (uint)(aPageCount * PageSize));
    }

    public static void Free(MemoryBlock aBlock) => Free((void*)aBlock.Base);

    public static void GetPageCountsByType(out ulong empty, out ulong gcHeap,
        out ulong heapSmall, out ulong heapMedium, out ulong heapLarge,
        out ulong unmanaged, out ulong pageDirectory, out ulong pageAllocator,
        out ulong smt, out ulong extension, out ulong unknown)
    {
        empty = gcHeap = heapSmall = heapMedium = heapLarge = unmanaged =
            pageDirectory = pageAllocator = smt = extension = unknown = 0;
        if (s_mRAT == null) { return; }
        // Best-effort live counts, as before; no long IRQ-off snapshot.
        for (ulong i = 0; i < TotalPageCount; i++)
        {
            switch ((PageType)s_mRAT[i])
            {
                case PageType.Empty: empty++; break;
                case PageType.GCHeap: gcHeap++; break;
                case PageType.HeapSmall: heapSmall++; break;
                case PageType.HeapMedium: heapMedium++; break;
                case PageType.HeapLarge: heapLarge++; break;
                case PageType.Scrubbing:
                case PageType.Unmanaged: unmanaged++; break;
                case PageType.PageDirectory: pageDirectory++; break;
                case PageType.PageAllocator: pageAllocator++; break;
                case PageType.SMT: smt++; break;
                case PageType.Extension: extension++; break;
                default: unknown++; break;
            }
        }
    }

    internal static void DumpPageCounts()
    {
        GetPageCountsByType(out ulong empty, out ulong gcHeap, out ulong heapSmall,
            out ulong heapMedium, out ulong heapLarge, out ulong unmanaged,
            out ulong pageDirectory, out ulong pageAllocator, out ulong smt,
            out ulong extension, out ulong unknown);
        Serial.WriteString("[PageAllocator] Page counts by type:\n");
        Serial.WriteString("  Empty: "); Serial.WriteNumber(empty); Serial.WriteString("\n");
        Serial.WriteString("  GCHeap: "); Serial.WriteNumber(gcHeap); Serial.WriteString("\n");
        Serial.WriteString("  HeapSmall: "); Serial.WriteNumber(heapSmall); Serial.WriteString("\n");
        Serial.WriteString("  HeapMedium: "); Serial.WriteNumber(heapMedium); Serial.WriteString("\n");
        Serial.WriteString("  HeapLarge: "); Serial.WriteNumber(heapLarge); Serial.WriteString("\n");
        Serial.WriteString("  Unmanaged: "); Serial.WriteNumber(unmanaged); Serial.WriteString("\n");
        Serial.WriteString("  PageDirectory: "); Serial.WriteNumber(pageDirectory); Serial.WriteString("\n");
        Serial.WriteString("  PageAllocator: "); Serial.WriteNumber(pageAllocator); Serial.WriteString("\n");
        Serial.WriteString("  SMT: "); Serial.WriteNumber(smt); Serial.WriteString("\n");
        Serial.WriteString("  Extension: "); Serial.WriteNumber(extension); Serial.WriteString("\n");
        Serial.WriteString("  Unknown: "); Serial.WriteNumber(unknown); Serial.WriteString("\n");
        Serial.WriteString("  Total: "); Serial.WriteNumber(TotalPageCount); Serial.WriteString("\n");
    }
}
