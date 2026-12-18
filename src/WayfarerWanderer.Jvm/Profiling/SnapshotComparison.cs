// From Passenger ebfb2ddc0514 src/Passenger.Profiler/SnapshotComparison.cs, MIT (notices/Passenger/LICENSE): written anew for
// the JVM, which does not say where its collections moved an object. Two snapshots are compared by class, so they may be of
// different runs, or files.
namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>Which classes of two heaps are taken for the same.</summary>
public enum ClassMatching
{
    /// <summary>By name; of several of one name, each with the one loaded in the same place among them: the loaders' own ids
    /// differ from run to run, and a collection moves them within one.</summary>
    ByLoader,

    /// <summary>By name alone: the classes several loaders defined are one row.</summary>
    ByBinaryName,
}

/// <summary>A class in a comparison of two snapshots: what it had in each and the difference. A retained number is null where
/// a snapshot it needs is a histogram, or where multiple class loaders' rows are merged after the snapshot's objects were
/// let go (so their joint retention cannot be computed).</summary>
public sealed record TypeDelta(string Name, string BinaryName, int LoaderOrdinal, int OlderObjects, long OlderBytes, long? OlderRetainedBytes,
    int NewerObjects, long NewerBytes, long? NewerRetainedBytes)
{
    public int ObjectsDelta => NewerObjects - OlderObjects;

    public long BytesDelta => NewerBytes - OlderBytes;

    public long? RetainedDelta => NewerRetainedBytes - OlderRetainedBytes;

    /// <summary>The classes of the older and of the newer snapshot it is of.</summary>
    internal IReadOnlyList<int> OlderTypes { get; init; } = [];
    internal IReadOnlyList<int> NewerTypes { get; init; } = [];
}

/// <summary>Any two snapshots compared class by class. It keeps no objects: they are asked of the snapshots, for as long as
/// those keep them.</summary>
public sealed class SnapshotComparison
{
    private readonly HeapReferencePolicy olderPolicy;
    private readonly HeapReferencePolicy newerPolicy;

    public SnapshotComparison(MemorySnapshot older, MemorySnapshot newer, ClassMatching matching = ClassMatching.ByLoader, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(older);
        ArgumentNullException.ThrowIfNull(newer);
        Older = older;
        Newer = newer;
        Matching = matching;
        (olderPolicy, IReadOnlyList<HeapType> olderTypes, HeapGraph? olderGraph) = older.View();
        (newerPolicy, IReadOnlyList<HeapType> newerTypes, HeapGraph? newerGraph) = newer.View();
        Dictionary<(string, int), (List<HeapType> Older, List<HeapType> Newer)> rows = [];
        foreach (HeapType type in olderTypes)
        {
            RowOf(type).Older.Add(type);
        }
        foreach (HeapType type in newerTypes)
        {
            RowOf(type).Newer.Add(type);
        }
        List<TypeDelta> deltas = new(rows.Count);
        foreach ((List<HeapType> olderGroup, List<HeapType> newerGroup) in rows.Values)
        {
            cancel.ThrowIfCancellationRequested();
            deltas.Add(Delta(olderGroup, newerGroup, olderGraph, newerGraph, cancel));
        }
        Types = [.. deltas
            .OrderByDescending(t => t.BytesDelta)
            .ThenByDescending(t => t.ObjectsDelta)
            .ThenBy(t => t.Name, StringComparer.Ordinal)];

        (List<HeapType> Older, List<HeapType> Newer) RowOf(HeapType type)
        {
            (string, int) key = (type.BinaryName, matching == ClassMatching.ByLoader ? type.LoaderOrdinal : 0);
            if (!rows.TryGetValue(key, out (List<HeapType> Older, List<HeapType> Newer) row))
            {
                rows[key] = row = ([], []);
            }
            return row;
        }
    }

    public MemorySnapshot Older { get; }

    public MemorySnapshot Newer { get; }

    public ClassMatching Matching { get; }

    /// <summary>"Snapshot #1 compared with Snapshot #2".</summary>
    public string Title => $"{Older.Name} compared with {Newer.Name}";

    /// <summary>The classes of either, those whose bytes grew the most first.</summary>
    public IReadOnlyList<TypeDelta> Types { get; }

    /// <summary>Whether some name was defined by several class loaders, so that the classes are matched by their order
    /// (<see cref="ClassMatching.ByLoader"/>), which two runs may not share.</summary>
    public bool HasDuplicates => Older.Types.Concat(Newer.Types).Any(type => type.IsDuplicate);

    /// <summary>What makes the numbers of the two less than alike, or null: one counts objects the other leaves out.</summary>
    public string? Inexact => Older.IsHistogramOnly != Newer.IsHistogramOnly
            ? $"{(Older.IsHistogramOnly ? Older : Newer).Name} counts every object in its dump, {(Older.IsHistogramOnly ? Newer : Older).Name} only those a GC root keeps alive."
        : olderPolicy != newerPolicy ? "One snapshot follows weak, soft, phantom and finalizer references and the other does not."
        : null;

    /// <summary>The older snapshot's objects of a class.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public ObjectSet OlderObjects(TypeDelta type, CancellationToken cancel = default) => Of(Older, type, type?.OlderTypes, cancel);

    /// <summary>The newer snapshot's objects of a class.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public ObjectSet NewerObjects(TypeDelta type, CancellationToken cancel = default) => Of(Newer, type, type?.NewerTypes, cancel);

    private static ObjectSet Of(MemorySnapshot snapshot, TypeDelta? type, IReadOnlyList<int>? types, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(type);
        return snapshot.ObjectsOf(snapshot.Graph is null ? [] : types!, $"{type.Name} in {snapshot.Name}", cancel);
    }

    private TypeDelta Delta(List<HeapType> older, List<HeapType> newer, HeapGraph? olderGraph, HeapGraph? newerGraph, CancellationToken cancel)
    {
        HeapType first = older.Count > 0 ? older[0] : newer[0];
        bool named = Matching == ClassMatching.ByLoader && older.Concat(newer).Any(type => type.IsDuplicate);
        return new TypeDelta(HeapTypeInfo.LabelOf(first.Name, named, first.LoaderOrdinal), first.BinaryName, named ? first.LoaderOrdinal : 0,
            older.Sum(t => t.Count), older.Sum(t => t.Bytes), RetainedOf(Older, older, olderGraph, cancel),
            newer.Sum(t => t.Count), newer.Sum(t => t.Bytes), RetainedOf(Newer, newer, newerGraph, cancel))
        {
            OlderTypes = [.. older.Select(t => t.Index)],
            NewerTypes = [.. newer.Select(t => t.Index)],
        };
    }

    private static long? RetainedOf(MemorySnapshot snapshot, List<HeapType> group, HeapGraph? graph, CancellationToken cancel)
    {
        if (snapshot.IsHistogramOnly)
        {
            return null;
        }
        if (group.Count == 0)
        {
            return 0;
        }
        if (group.Count == 1)
        {
            return group[0].RetainedBytes;
        }
        // Multiple loaders merged: never sum per-loader retained bytes (dominance overlap double-counts, shared children under-count).
        if (graph is null)
        {
            return null;
        }
        bool[] wanted = new bool[graph.Types.Length];
        foreach (HeapType type in group)
        {
            if (type.Index >= 0 && type.Index < wanted.Length)
            {
                wanted[type.Index] = true;
            }
        }
        List<int> members = [];
        for (int i = 0; i < graph.Count; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            if (wanted[graph.Type[i]] && graph.IsLive(i))
            {
                members.Add(i);
            }
        }
        return members.Count == 0 ? 0 : graph.RetainedTogether(members, cancel);
    }
}
