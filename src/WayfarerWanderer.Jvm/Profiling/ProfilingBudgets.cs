namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>How much of a recording or a heap the profiler will hold. Past the heap-graph room, a dump is read as a
/// histogram only; the file caps and the frame, stack, sample, event and string caps bound a streaming read.</summary>
public static class ProfilingBudgets
{
    /// <summary>Bytes one object takes at the most while its heap is read and analysed: 24 for the object itself (address,
    /// type, size, where its edges start), 16 for its shortest path, 8 for its retained size, 20 for its place in the
    /// dominator tree (its parent, its children's place and listing, the span of the walk), which the graph keeps, and 30
    /// for what finding the types' retained sizes works with beside them, with a little over.</summary>
    public const int BytesPerObject = 104;

    /// <summary>Bytes one edge takes at the most while its heap is read and analysed: its target and the field that holds it,
    /// the target again where weak references are left out, and the edge turned around.</summary>
    public const int BytesPerEdge = 16;

    /// <summary>Bytes reserved above the object graph for an HPROF's class, string and load-class tables. Counted
    /// inside <see cref="HeapGraphRoomBytes"/>, not on top of a graph that already fills it.</summary>
    public const long HprofMetadataHeadroomBytes = 64L * 1024 * 1024;

    /// <summary>The most objects the graph holds before a dump falls back to a histogram.</summary>
    public const int MaxHeapObjects = 4_000_000;

    /// <summary>The most edges the graph holds before a dump falls back to a histogram.</summary>
    public const int MaxHeapEdges = 8_000_000;

    /// <summary>The most bytes the in-memory heap graph may occupy, metadata headroom included. A dump whose graph
    /// would pass this is histogram-only.</summary>
    public const long HeapGraphRoomBytes =
        HprofMetadataHeadroomBytes + (long)MaxHeapObjects * BytesPerObject + (long)MaxHeapEdges * BytesPerEdge;

    /// <summary>The most bytes of a <c>.jfr</c> a streaming read will take.</summary>
    public const long MaxJfrFileBytes = 1L << 30;

    /// <summary>The most bytes of an <c>.hprof</c> still read as a full object graph. A larger file, up to
    /// <see cref="MaxHprofFileBytes"/>, is streamed as a histogram instead of being refused.</summary>
    public const long MaxFullGraphHprofBytes = 512L * 1024 * 1024;

    /// <summary>The most bytes of an <c>.hprof</c> a streaming read will take. Past <see cref="MaxFullGraphHprofBytes"/>
    /// and up to this, the read is histogram-only.</summary>
    public const long MaxHprofFileBytes = 8L << 30;

    /// <summary>The most distinct frames a JFR read keeps.</summary>
    public const int MaxFrames = 1_000_000;

    /// <summary>The most distinct stacks a JFR read keeps.</summary>
    public const int MaxStacks = 1_000_000;

    /// <summary>The most entries all the stacks of a JFR read hold together: a million stacks of 4,096 frames each would
    /// pass any memory long before <see cref="MaxStacks"/> did.</summary>
    public const long MaxStackFrames = 32_000_000;

    /// <summary>The most bytes the recording reader's output may come to.</summary>
    public const long MaxProtocolBytes = 1L << 30;

    /// <summary>The most characters in one line of that output.</summary>
    public const int MaxProtocolLine = 1 << 20;

    /// <summary>The most samples a JFR read keeps.</summary>
    public const int MaxSamples = 5_000_000;

    /// <summary>The most rows a JFR read keeps beside its samples: generic events, collections, pauses, heap sizes,
    /// threads and lost-sample records, all counted together.</summary>
    public const int MaxEvents = 2_000_000;

    /// <summary>The most interned strings a JFR or HPROF read keeps.</summary>
    public const int MaxStrings = 1_000_000;

    /// <summary>The most classes an HPROF read keeps.</summary>
    public const int MaxHprofClasses = 500_000;

    /// <summary>The most fields, static ones among them, all the classes of an HPROF together may declare.</summary>
    public const int MaxHprofFields = 4_000_000;

    /// <summary>The most fields the instances of all the classes of an HPROF may come to, what each class inherits counted
    /// again for it: past it a dump is a histogram only.</summary>
    public const int MaxHprofInheritedFields = 16_000_000;

    /// <summary>The most GC roots an HPROF read keeps.</summary>
    public const int MaxHprofRoots = 2_000_000;

    /// <summary>The most superclasses above a class of an HPROF: a longer chain is a cycle, or no class of a JVM's.</summary>
    public const int MaxHprofInheritance = 1_024;

    /// <summary>The most bytes the dynamic candidate and undo buffers inside retained-size analysis may occupy before a dump
    /// falls back cleanly to histogram-only mode.</summary>
    public const long MaxTogetherWorkingBytes = 128L * 1024 * 1024;

    /// <summary>The most nodes any derived call tree, allocation tree, back-trace tree or merged-callee tree may create.
    /// Prevents a shared stack table fanned out across thousands of threads or allocation types from exhausting memory.</summary>
    public const int MaxAggregateNodes = 500_000;

    /// <summary>The bytes a graph of <paramref name="objects"/> and <paramref name="edges"/> needs, headroom included.
    /// A product or a sum that does not fit in a <see cref="long"/> is <see cref="long.MaxValue"/>, so a huge dump is
    /// histogram-only rather than a negative size.</summary>
    public static long HeapGraphBytes(long objects, long edges)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(objects);
        ArgumentOutOfRangeException.ThrowIfNegative(edges);
        return SaturatingAdd(
            HprofMetadataHeadroomBytes,
            SaturatingMultiply(objects, BytesPerObject),
            SaturatingMultiply(edges, BytesPerEdge));
    }

    /// <summary>Whether a dump of this many objects and edges is read as a histogram only: it passes the object cap,
    /// the edge cap, or <see cref="HeapGraphRoomBytes"/>.</summary>
    public static bool HistogramOnly(long objects, long edges) => HistogramOnly(objects, edges, HeapGraphRoomBytes);

    /// <summary>As <see cref="HistogramOnly(long, long)"/>, measured against <paramref name="roomBytes"/>
    /// (<see cref="RoomForAvailableMemory"/>, or <see cref="HeapGraphRoomBytes"/>).</summary>
    public static bool HistogramOnly(long objects, long edges, long roomBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(roomBytes);
        return objects > MaxHeapObjects || edges > MaxHeapEdges || HeapGraphBytes(objects, edges) > roomBytes;
    }

    /// <summary>Whether an <c>.hprof</c> of <paramref name="bytes"/> is past <see cref="MaxFullGraphHprofBytes"/> and so
    /// is streamed as a histogram. A file past <see cref="MaxHprofFileBytes"/> is refused by <see cref="FitsHprofFile"/>
    /// and is also past the full-graph cap.</summary>
    public static bool HistogramOnly(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return bytes > MaxFullGraphHprofBytes;
    }

    /// <summary>How many bytes a graph may occupy when the machine has <paramref name="availableBytes"/> and
    /// <paramref name="usedBytes"/> are already in use: half of what is free, and never more than
    /// <see cref="HeapGraphRoomBytes"/>. Nothing free is 0.</summary>
    public static long RoomForAvailableMemory(long availableBytes, long usedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(availableBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(usedBytes);
        if (usedBytes >= availableBytes)
        {
            return 0;
        }
        long free = availableBytes - usedBytes;
        long half = free / 2;
        return half > HeapGraphRoomBytes ? HeapGraphRoomBytes : half;
    }

    /// <summary>Whether a <c>.jfr</c> of <paramref name="bytes"/> is inside <see cref="MaxJfrFileBytes"/>.</summary>
    public static bool FitsJfrFile(long bytes) => bytes >= 0 && bytes <= MaxJfrFileBytes;

    /// <summary>Whether an <c>.hprof</c> of <paramref name="bytes"/> is inside <see cref="MaxHprofFileBytes"/>.</summary>
    public static bool FitsHprofFile(long bytes) => bytes >= 0 && bytes <= MaxHprofFileBytes;

    /// <summary>Whether a streaming read's counts are inside the frame, stack, sample, event and string caps.</summary>
    public static bool FitsStreaming(int frames, int stacks, int samples, int events, int strings) =>
        frames >= 0 && frames <= MaxFrames
        && stacks >= 0 && stacks <= MaxStacks
        && samples >= 0 && samples <= MaxSamples
        && events >= 0 && events <= MaxEvents
        && strings >= 0 && strings <= MaxStrings;

    private static long SaturatingMultiply(long count, int bytesEach)
    {
        if (count == 0 || bytesEach == 0)
        {
            return 0;
        }
        if (count > long.MaxValue / bytesEach)
        {
            return long.MaxValue;
        }
        return count * bytesEach;
    }

    private static long SaturatingAdd(long first, long second, long third)
    {
        long sum = first;
        if (sum > long.MaxValue - second)
        {
            return long.MaxValue;
        }
        sum += second;
        if (sum > long.MaxValue - third)
        {
            return long.MaxValue;
        }
        return sum + third;
    }
}
