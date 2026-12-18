// From Passenger ebfb2ddc0514 src/Passenger.Profiler/MemorySnapshot.cs, MIT (notices/Passenger/LICENSE): a JVM's heap dump
// in place of a .NET one. Its objects are not followed from one snapshot to another, so any two compare, by class; its
// weaker references count or not as asked; its dominator tree is browsed; and a heap too large to hold is listed by class.
namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A class on the heap: how many objects of it there are, the bytes they take themselves (shallow), and the bytes
/// they keep alive together (retained; null where only a histogram was read). Every size is an estimate
/// (<see cref="MemorySnapshot.SizesEstimated"/>).</summary>
public sealed record HeapType(string Name, string BinaryName, ulong LoaderId, int LoaderOrdinal, bool IsDuplicate, int Count, long Bytes, long? RetainedBytes)
{
    /// <summary>The name, with which of the same-named classes it is where several class loaders defined one.</summary>
    public string Label => HeapTypeInfo.LabelOf(Name, IsDuplicate, LoaderOrdinal);

    /// <summary>Its place among its snapshot's types; -1 in a histogram.</summary>
    internal int Index { get; init; } = -1;
}

/// <summary>An object in the dominator tree: what would be freed with it, and the objects it alone keeps alive under it,
/// made as they are asked for. It holds its snapshot's objects for as long as it is kept.</summary>
public sealed class DominatorNode
{
    private readonly HeapGraph graph;

    internal DominatorNode(HeapGraph graph, int index)
    {
        this.graph = graph;
        ObjectIndex = index;
    }

    public int ObjectIndex { get; }

    public ulong Address => graph.Address[ObjectIndex];

    public string Type => Info.Label;

    /// <summary>Its class as the JVM names it.</summary>
    public string BinaryName => Info.BinaryName;

    /// <summary>The object id of its class's loader; 0 for the bootstrap loader.</summary>
    public ulong LoaderId => Info.LoaderId;

    public long ShallowBytes => graph.Size[ObjectIndex];

    public long RetainedBytes => graph.Retained[ObjectIndex];

    /// <summary>How many objects it immediately dominates.</summary>
    public int ChildCount => graph.ChildrenOf(ObjectIndex).Length;

    /// <summary>Up to <paramref name="limit"/> of the objects it immediately dominates, the most retained first, after the
    /// first <paramref name="skip"/>.</summary>
    public IReadOnlyList<DominatorNode> Children(int limit, int skip = 0) => Of(graph, ObjectIndex, limit, skip);

    private HeapTypeInfo Info => graph.Types[graph.Type[ObjectIndex]];

    internal static IReadOnlyList<DominatorNode> Of(HeapGraph graph, int parent, int limit, int skip)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ReadOnlySpan<int> children = graph.ChildrenOf(parent);
        children = children[Math.Min(skip, children.Length)..];
        children = children[..Math.Min(limit, children.Length)];
        DominatorNode[] made = new DominatorNode[children.Length];
        for (int i = 0; i < made.Length; i++)
        {
            made[i] = new DominatorNode(graph, children[i]);
        }
        return made;
    }
}

/// <summary>What a JVM's heap held at a moment, read from a heap dump (<see cref="HprofReader"/>): every object a GC root
/// keeps alive, by class, with what each retains and the shortest path that keeps it. A dump too large to hold so is a
/// histogram alone. Any two can be compared by class; one that let go of its objects (<see cref="KeptSnapshots"/>) keeps
/// its types. Any thread.</summary>
public sealed class MemorySnapshot
{
    private readonly Lock gate = new();
    private Contents contents;
    private string? gone;

    internal MemorySnapshot(string source, DateTime taken, HeapGraph graph)
    {
        Source = source;
        Taken = taken;
        contents = Contents.Of(graph);
    }

    /// <summary>One whose dump was only counted by class, and why.</summary>
    internal MemorySnapshot(string source, DateTime taken, IReadOnlyList<HeapType> histogram, string reason)
    {
        Source = source;
        Taken = taken;
        HistogramReason = reason;
        contents = new Contents(null, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, Contents.Ordered(histogram), histogram.Sum(type => type.Bytes),
            (int)Math.Min(int.MaxValue, histogram.Sum(type => (long)type.Count)), 0, 0);
    }

    /// <summary>Which of the snapshots kept together this is, from 1; 0 before it is kept.</summary>
    public int Number { get; internal set; }

    /// <summary>"Snapshot #2"; before it is kept, what it is of.</summary>
    public string Name => Number == 0 ? Source : $"Snapshot #{Number}";

    /// <summary>What it is of: the dump's file name, or the program and its process id.</summary>
    public string Source { get; }

    public DateTime Taken { get; }

    /// <summary>How long its dump took to be read, and to be written where it was asked for here.</summary>
    public TimeSpan Took { get; internal set; }

    /// <summary>A dump says what each object's fields hold and not how the JVM laid it out (its padding, its compressed
    /// references), so every size shown is worked out from that and not measured.</summary>
    public bool SizesEstimated => true;

    /// <summary>Whether the dump was only counted by class: no objects, retained sizes or paths.</summary>
    public bool IsHistogramOnly => HistogramReason is not null;

    /// <summary>Why only a histogram was read, or null.</summary>
    public string? HistogramReason { get; }

    /// <summary>Which references count as keeping an object alive, in all it says now.</summary>
    public HeapReferencePolicy Policy => Now.Policy;

    /// <summary>The classes, the most bytes first.</summary>
    public IReadOnlyList<HeapType> Types => Now.Types;

    /// <summary>The objects together, in bytes.</summary>
    public long Bytes => Now.Bytes;

    public int Objects => Now.Objects;

    /// <summary>How many of the dump's objects are left out, for only references the policy passes over lead to them or none
    /// does, and their bytes.</summary>
    public int LeftOutObjects => Now.LeftOutObjects;

    /// <inheritdoc cref="LeftOutObjects"/>
    public long LeftOutBytes => Now.LeftOutBytes;

    /// <summary>Why its objects were let go of, or null while it keeps them or never had them.</summary>
    public string? Gone
    {
        get
        {
            lock (gate)
            {
                return gone;
            }
        }
    }

    /// <summary>Why its objects cannot be looked at, or null where they can.</summary>
    public string? WhyNoObjects => HistogramReason ?? Gone;

    /// <summary>The bytes its objects take in memory: 0 once let go of, and for a histogram.</summary>
    public long HeldBytes => Now.Graph?.HeldBytes ?? 0;

    /// <summary>The keeper managing this snapshot's byte budget, if any.</summary>
    internal KeptSnapshots? Owner { get; set; }

    /// <summary>Its heap's objects, or null where it has none.</summary>
    internal HeapGraph? Graph => Now.Graph;

    /// <summary>Captures the snapshot's state atomically for comparison.</summary>
    internal (HeapReferencePolicy Policy, IReadOnlyList<HeapType> Types, HeapGraph? Graph) View()
    {
        Contents now = Now;
        return (now.Policy, now.Types, now.Graph);
    }

    /// <summary>Immutable result of computing a snapshot under another reference policy off the UI thread.</summary>
    public sealed class PolicyResult
    {
        internal PolicyResult(Contents value) => Value = value;

        internal Contents Value { get; }

        public HeapReferencePolicy Policy => Value.Policy;
    }

    private Contents Now
    {
        get
        {
            lock (gate)
            {
                return contents;
            }
        }
    }

    /// <summary>How many objects no other object dominates: the top of the dominator tree.</summary>
    public int BiggestCount => Now.Graph is { } graph ? graph.ChildrenOf(graph.Count).Length : 0;

    /// <summary>The top of the dominator tree, the most retained first: up to <paramref name="limit"/> after the first
    /// <paramref name="skip"/>.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public IReadOnlyList<DominatorNode> BiggestObjects(int limit, int skip = 0)
    {
        HeapGraph graph = Held();
        return DominatorNode.Of(graph, graph.Count, limit, skip);
    }

    /// <summary>Computes an immutable replacement state for another reference policy without mutating this snapshot.
    /// Safe to run on a background worker and apply later via <see cref="ApplyPolicy"/> on the UI thread.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, or working out the new policy exceeded memory budget.</exception>
    public PolicyResult ComputePolicy(HeapReferencePolicy policy, CancellationToken cancel = default)
    {
        HeapGraph graph = Held();
        try
        {
            HeapGraph computed = graph.Policy == policy ? graph : HeapGraph.Of(graph.Heap, policy, cancel);
            return new PolicyResult(Contents.Of(computed));
        }
        catch (HeapBudgetExceeded error)
        {
            throw new ProfilerFailure(error.Why);
        }
    }

    /// <summary>Applies a previously computed policy state if this snapshot still keeps its objects, and rebalances its
    /// <see cref="KeptSnapshots"/> byte budget.</summary>
    public bool ApplyPolicy(PolicyResult computed)
    {
        ArgumentNullException.ThrowIfNull(computed);
        KeptSnapshots? owner;
        lock (gate)
        {
            if (contents.Graph is null)
            {
                return false;
            }
            contents = computed.Value;
            owner = Owner;
        }
        owner?.Rebalance(this);
        return true;
    }

    /// <summary>Counts by another policy from now on. What keeps what is worked out anew over the objects kept, without the
    /// dump: call it off the UI thread. Object sets opened before keep to the policy they were opened by.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public void Use(HeapReferencePolicy policy, CancellationToken cancel = default)
    {
        HeapGraph graph = Held();
        if (graph.Policy == policy)
        {
            return;
        }
        PolicyResult computed = ComputePolicy(policy, cancel);
        ApplyPolicy(computed);
    }

    /// <summary>Lets go of its objects, saying why; its types stay as they are.</summary>
    public void LetGo(string why)
    {
        lock (gate)
        {
            if (contents.Graph is not null)
            {
                contents = contents with { Graph = null };
                gone = why;
            }
        }
    }

    /// <summary>Every object of a type, as an object set.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public ObjectSet ObjectsOf(HeapType type, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ObjectsOf([type.Index], type.Label, cancel);
    }

    internal ObjectSet ObjectsOf(IReadOnlyCollection<int> types, string title, CancellationToken cancel = default)
    {
        HeapGraph graph = Held();
        bool[] wanted = new bool[graph.Types.Length];
        foreach (int type in types)
        {
            wanted[type] = true;
        }
        List<int> found = [];
        for (int i = 0; i < graph.Count; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            if (wanted[graph.Type[i]] && graph.IsLive(i))
            {
                found.Add(i);
            }
        }
        return new ObjectSet(this, graph, title, [.. found], cancel);
    }

    /// <summary>The object of an id, alone, as an object set; null when the snapshot has none of it.</summary>
    /// <exception cref="ProfilerFailure">It has no objects, and why.</exception>
    public ObjectSet? ObjectAt(ulong address)
    {
        HeapGraph graph = Held();
        return graph.IndexOf(address) is var at and >= 0
            ? new ObjectSet(this, graph, $"{graph.Types[graph.Type[at]].Label} {HeapObject.IdOf(address)}", [at]) : null;
    }

    private HeapGraph Held()
    {
        lock (gate)
        {
            return contents.Graph ?? throw new ProfilerFailure(HistogramReason ?? gone ?? $"{Name} no longer keeps its objects.");
        }
    }

    /// <summary>All it says by one policy, put in place together.</summary>
    internal sealed record Contents(HeapGraph? Graph, HeapReferencePolicy Policy, IReadOnlyList<HeapType> Types, long Bytes, int Objects, int LeftOutObjects, long LeftOutBytes)
    {
        public static Contents Of(HeapGraph graph)
        {
            int[] counts = new int[graph.Types.Length];
            long[] bytes = new long[graph.Types.Length];
            for (int i = 0; i < graph.Count; i++)
            {
                if (graph.IsLive(i))
                {
                    counts[graph.Type[i]]++;
                    bytes[graph.Type[i]] += graph.Size[i];
                }
            }
            List<HeapType> types = [];
            for (int t = 0; t < counts.Length; t++)
            {
                if (counts[t] > 0)
                {
                    HeapTypeInfo type = graph.Types[t];
                    types.Add(new HeapType(type.Name, type.BinaryName, type.LoaderId, type.LoaderOrdinal, type.IsDuplicate, counts[t], bytes[t], graph.TypeRetained[t]) { Index = t });
                }
            }
            long all = bytes.Sum();
            return new Contents(graph, graph.Policy, Ordered(types), all, graph.Live, graph.Heap.FoundObjects - graph.Live, graph.Heap.FoundBytes - all);
        }

        public static IReadOnlyList<HeapType> Ordered(IEnumerable<HeapType> types) =>
            [.. types.OrderByDescending(t => t.Bytes).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.LoaderOrdinal)];
    }
}
