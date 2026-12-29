// From Passenger ebfb2ddc0514 src/Passenger.Profiler/ObjectSet.cs, MIT (notices/Passenger/LICENSE): plain English words, a
// JVM's fields, arrays and class loaders as holders, and only what the graph's reference policy keeps alive. ObjectsHolding,
// the filter's pass over a set's objects, is taken from upstream's later PR #3264.
using System.Collections;
using System.Globalization;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>An object as an object set lists it: its id in the dump, its type, its own bytes and what it retains, with its
/// class as the JVM names it.</summary>
public sealed record HeapObject(ulong Address, string Type, long Bytes, long RetainedBytes, string BinaryName)
{
    /// <summary>The id as it is shown everywhere: 0x and its hex digits.</summary>
    public string Id => IdOf(Address);

    public static string IdOf(ulong address) => "0x" + address.ToString("x", CultureInfo.InvariantCulture);
}

/// <summary>What a set's objects are listed by (<see cref="ObjectSet.Ordered"/>).</summary>
public enum HeapObjectOrder
{
    Type,
    Address,
    Bytes,
    Retained,
}

/// <summary>A step of the shortest paths to roots, merged across a set's objects: the set itself at the top, what holds
/// its objects under it (a field of a type, an array's elements), down to the GC roots, each step counting the set's
/// objects kept through it and the bytes they retain.</summary>
public sealed class RetentionNode(string text, GcRoot? root, int objects, long retainedBytes, IReadOnlyList<RetentionNode> children)
{
    private readonly string text = text;

    /// <summary>"java.util.ArrayList.elementData", "app.Item[] at [3]", "Static field: app.Holder.ITEMS".
    /// Root nodes format lazily from structured <see cref="Root"/> components so thousands of static fields on a long
    /// class name do not eagerly retain duplicated formatted strings.</summary>
    public string Text => Root is { } r && text.Length == 0 ? r.Text : text;

    /// <summary>The root this step is, at a path's end; null for the set and its holders.</summary>
    public GcRoot? Root { get; } = root;

    public int Objects { get; } = objects;

    public long RetainedBytes { get; } = retainedBytes;

    /// <summary>The steps after this one, the most retained first.</summary>
    public IReadOnlyList<RetentionNode> Children { get; } = children;
}

/// <summary>One of a set's key retention paths: a GC root, the holders after it, and how many of the set's objects it keeps
/// with the bytes they retain.</summary>
public sealed record RetentionPath(GcRoot Root, IReadOnlyList<string> Steps, int Objects, long RetainedBytes)
{
    /// <summary>The path written out, root first.</summary>
    public string Text => string.Join(" → ", Steps.Prepend(Root.Text));
}

/// <summary>A set of a snapshot's objects: a type's, or a single object.
/// It counts them and what they retain together (each object once however many of the set hold it), lists them, and
/// finds the shortest paths that keep them. Building one, and its paths, takes a while on a large heap: call them off
/// the UI thread.</summary>
public sealed class ObjectSet
{
    /// <summary>How many holders a path shows before it skips to its root: a linked list's would be as long as the list.</summary>
    public const int ShownSteps = 32;

    private readonly int[] members;
    private readonly bool[] outermost;

    /// <summary>Its snapshot's objects, held for as long as the set is, though the snapshot let go of them.</summary>
    private readonly HeapGraph graph;

    internal ObjectSet(MemorySnapshot snapshot, HeapGraph graph, string title, int[] members, CancellationToken cancel = default)
    {
        Snapshot = snapshot;
        Title = title;
        this.graph = graph;
        cancel.ThrowIfCancellationRequested();
        Array.Sort(members, (a, b) => graph.Retained[b].CompareTo(graph.Retained[a]) is var c and not 0 ? c : a.CompareTo(b));
        cancel.ThrowIfCancellationRequested();
        this.members = members;
        outermost = Outermost(graph, members, cancel);
        int outer = 0;
        for (int i = 0; i < members.Length; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            Bytes += graph.Size[members[i]];
            RetainedBytes += outermost[i] ? graph.Retained[members[i]] : 0;
            outer += outermost[i] ? 1 : 0;
        }
        // Several outermost objects may together keep alive what none does alone.
        if (outer > 1)
        {
            RetainedBytes = graph.RetainedTogether(members, cancel);
        }
        Objects = new Listing(graph, members);
    }

    public MemorySnapshot Snapshot { get; }

    /// <summary>One of its snapshot's objects, alone, though the snapshot let go of them; null where there is none of the id.</summary>
    public ObjectSet? ObjectAt(ulong address) => graph.IndexOf(address) is var at and >= 0
        ? new ObjectSet(Snapshot, graph, $"{graph.Types[graph.Type[at]].Label} {HeapObject.IdOf(address)}", [at]) : null;

    /// <summary>What it is called: its type, or "app.Item 0x1f0".</summary>
    public string Title { get; }

    /// <summary>Which references its paths and retained bytes go by: the snapshot's policy as it was opened.</summary>
    public HeapReferencePolicy Policy => graph.Policy;

    public int Count => members.Length;

    public long Bytes { get; }

    /// <summary>What the set keeps alive together: its objects and every object only they hold, one several of them hold
    /// included.</summary>
    public long RetainedBytes { get; }

    /// <summary>The objects, the most retained first.</summary>
    public IReadOnlyList<HeapObject> Objects { get; }

    /// <summary>The objects whose type, or address as it is shown (0x and its hex digits), holds every one of
    /// <paramref name="words"/> whatever its case, the most retained first, made as a list asks for them as
    /// <see cref="Objects"/> are; <paramref name="cancel"/> ends the pass between objects, a pass over millions of them being
    /// a filter's at each key.</summary>
    public IReadOnlyList<HeapObject> ObjectsHolding(IReadOnlyList<string> words, CancellationToken cancel = default)
    {
        if (words.Count == 0)
        {
            return Objects;
        }
        Span<char> address = stackalloc char[18];
        "0x".CopyTo(address);
        List<int> held = [];
        for (int i = 0; i < members.Length; i++)
        {
            if ((i & 0xFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            int member = members[i];
            graph.Address[member].TryFormat(address[2..], out int written, "x", CultureInfo.InvariantCulture);
            if (Holds(graph.Types[graph.Type[member]].Label, address[..(written + 2)], words))
            {
                held.Add(member);
            }
        }
        return new Listing(graph, [.. held]);
    }

    /// <summary>These objects of the set (<see cref="Objects"/> or <see cref="ObjectsHolding"/>'s) in another order, made as a
    /// list asks for them still: only their places are sorted. Types from A, addresses from the least, bytes from the most, or
    /// the whole of it <paramref name="reversed"/>; <paramref name="cancel"/> ends the sort between comparisons.</summary>
    public IReadOnlyList<HeapObject> Ordered(IReadOnlyList<HeapObject> objects, HeapObjectOrder by, bool reversed, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        int[] sorted = [.. ((Listing)objects).Members];
        int compared = 0;
        try
        {
            Array.Sort(sorted, (a, b) =>
            {
                if ((++compared & 0xFFFF) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
                int order = by switch
                {
                    HeapObjectOrder.Type => string.CompareOrdinal(graph.Types[graph.Type[a]].Label, graph.Types[graph.Type[b]].Label),
                    HeapObjectOrder.Address => graph.Address[a].CompareTo(graph.Address[b]),
                    HeapObjectOrder.Bytes => graph.Size[b].CompareTo(graph.Size[a]),
                    _ => 0,
                };
                order = order != 0 ? order : graph.Retained[b].CompareTo(graph.Retained[a]);
                order = order != 0 ? order : a.CompareTo(b);
                return reversed ? -order : order;
            });
        }
        catch (InvalidOperationException) when (cancel.IsCancellationRequested)
        {
            // What a comparison throws comes wrapped.
            throw new OperationCanceledException(cancel);
        }
        return new Listing(graph, sorted);
    }

    private static bool Holds(string type, ReadOnlySpan<char> address, IReadOnlyList<string> words)
    {
        foreach (string word in words)
        {
            if (!type.Contains(word, StringComparison.OrdinalIgnoreCase) && !address.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The objects the set holds that no other of its objects dominates: only theirs count to what it retains.</summary>
    private static bool[] Outermost(HeapGraph graph, int[] members, CancellationToken cancel)
    {
        int[] byEntry = [.. Enumerable.Range(0, members.Length)];
        cancel.ThrowIfCancellationRequested();
        Array.Sort(byEntry, (a, b) => graph.Enter[members[a]].CompareTo(graph.Enter[members[b]]));
        bool[] outermost = new bool[members.Length];
        int leave = -1;
        for (int idx = 0; idx < byEntry.Length; idx++)
        {
            if ((idx & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            int i = byEntry[idx];
            int member = members[i];
            if (graph.Enter[member] > leave)
            {
                outermost[i] = true;
                leave = graph.Leave[member];
            }
        }
        return outermost;
    }

    /// <summary>The set's shortest paths to roots: each object's shortest path from a root, merged where its holders
    /// are of one type and field, from the set at the top down to the roots.</summary>
    public RetentionNode ShortestPathsToRoots(CancellationToken cancel = default)
    {
        Step top = new(Title, null);
        for (int i = 0; i < members.Length; i++)
        {
            if ((i & 0xFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            int member = members[i];
            long retained = outermost[i] ? graph.Retained[member] : 0;
            top.Count(retained);
            Step at = top;
            int x = member;
            for (int steps = 0; graph.Parent[x] >= 0; steps++)
            {
                if (steps == ShownSteps)
                {
                    at = at.Child(long.MinValue, "…", null);
                    at.Count(retained);
                    break;
                }
                int holder = graph.Parent[x];
                int offset = graph.ParentOffset[x];
                at = at.Child(((long)graph.Type[holder] << 32) | (uint)graph.HolderKey(holder, offset), string.Empty, null);
                at.Count(retained);
                at.Holds(holder, offset);
                x = holder;
            }
            // Every object on a path has the path's root.
            int root = graph.Root[member];
            at = at.Child(-2L - root, string.Empty, graph.Roots[root]);
            at.Count(retained);
        }
        // The set's own step retains what the set does together; each path what its objects do alone.
        RetentionNode whole = top.Finish(graph, cancel);
        return new RetentionNode(whole.Text, null, whole.Objects, RetainedBytes, whole.Children);
    }

    /// <summary>The set's key retention paths: the distinct paths from a root that keep its objects, the most retained
    /// first.</summary>
    public IReadOnlyList<RetentionPath> KeyRetentionPaths(CancellationToken cancel = default) =>
        KeyRetentionPaths(ShortestPathsToRoots(cancel), cancel);

    /// <summary>The set's key retention paths, reusing an already-computed <paramref name="shortestPaths"/> tree.</summary>
    public IReadOnlyList<RetentionPath> KeyRetentionPaths(RetentionNode shortestPaths, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(shortestPaths);
        // The path ends at what the set's objects are: their type.
        List<string> from = [members.Length == 0 ? Title : graph.Types[graph.Type[members[0]]].Label];
        List<RetentionPath> paths = [];
        foreach (RetentionNode child in shortestPaths.Children)
        {
            Walk(child);
        }
        cancel.ThrowIfCancellationRequested();
        return [.. paths.OrderByDescending(p => p.RetainedBytes).ThenByDescending(p => p.Objects)];

        void Walk(RetentionNode node)
        {
            cancel.ThrowIfCancellationRequested();
            if (node.Root is { } root)
            {
                List<string> steps = [.. from];
                steps.Reverse();
                paths.Add(new RetentionPath(root, steps, node.Objects, node.RetainedBytes));
                return;
            }
            from.Add(node.Text);
            foreach (RetentionNode child in node.Children)
            {
                Walk(child);
            }
            from.RemoveAt(from.Count - 1);
        }
    }

    /// <summary>A step while paths are merged: what it counts, its holders, and the steps after it by key.</summary>
    private sealed class Step(string text, GcRoot? root)
    {
        private Dictionary<long, Step>? children;
        private int objects;
        private long retained;
        private int holder = -1;
        private int offset;
        private bool many;

        public void Count(long bytes)
        {
            objects++;
            retained += bytes;
        }

        public void Holds(int holder, int offset)
        {
            if (this.holder < 0)
            {
                this.holder = holder;
                this.offset = offset;
            }
            else if (this.holder != holder || this.offset != offset)
            {
                many = true;
            }
        }

        public Step Child(long key, string text, GcRoot? root)
        {
            children ??= [];
            if (!children.TryGetValue(key, out Step? child))
            {
                child = new Step(text, root);
                children[key] = child;
            }
            return child;
        }

        public RetentionNode Finish(HeapGraph graph, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // Do not eagerly format root.Text here: RetentionNode formats lazily from structured GcRoot components.
            string shown = root is not null ? string.Empty : text;
            if (holder >= 0)
            {
                string type = graph.Types[graph.Type[holder]].Label;
                shown = graph.ElementIndex(holder, offset) is null ? $"{type}.{graph.Holder(holder, offset)}"
                    : many ? $"{type} elements" : $"{type} {graph.Holder(holder, offset)}";
            }
            RetentionNode[] next;
            if (children is null)
            {
                next = [];
            }
            else
            {
                next = [.. children.Values.Select(c => c.Finish(graph, cancel))];
                Array.Sort(next, CompareNodes);
            }
            return new RetentionNode(shown, root, objects, retained, next);
        }

        private static int CompareNodes(RetentionNode a, RetentionNode b)
        {
            int byRetained = b.RetainedBytes.CompareTo(a.RetainedBytes);
            if (byRetained != 0) return byRetained;
            int byObjects = b.Objects.CompareTo(a.Objects);
            if (byObjects != 0) return byObjects;
            if (a.Root is { } ra && b.Root is { } rb)
            {
                int byKind = string.CompareOrdinal(ra.KindName, rb.KindName);
                if (byKind != 0) return byKind;
                int byOwner = string.CompareOrdinal(ra.Owner, rb.Owner);
                if (byOwner != 0) return byOwner;
                int byName = string.CompareOrdinal(ra.Name, rb.Name);
                if (byName != 0) return byName;
                return ra.Thread.CompareTo(rb.Thread);
            }
            if (a.Root is not null) return 1;
            if (b.Root is not null) return -1;
            return string.CompareOrdinal(a.Text, b.Text);
        }
    }

    /// <summary>The set's objects, made as a list asks for them: a million records at once would be the heap again.</summary>
    private sealed class Listing(HeapGraph graph, int[] members) : IReadOnlyList<HeapObject>, IList
    {
        public HeapObject this[int index]
        {
            get
            {
                int at = members[index];
                HeapTypeInfo type = graph.Types[graph.Type[at]];
                return new HeapObject(graph.Address[at], type.Label, graph.Size[at], graph.Retained[at], type.BinaryName);
            }
        }

        public int Count => members.Length;

        public int[] Members => members;

        object? IList.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException();
        }

        bool IList.IsFixedSize => true;

        bool IList.IsReadOnly => true;

        bool ICollection.IsSynchronized => false;

        object ICollection.SyncRoot => this;

        public IEnumerator<HeapObject> GetEnumerator()
        {
            for (int i = 0; i < members.Length; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        int IList.Add(object? value) => throw new NotSupportedException();

        void IList.Clear() => throw new NotSupportedException();

        bool IList.Contains(object? value) => ((IList)this).IndexOf(value) >= 0;

        int IList.IndexOf(object? value)
        {
            if (value is HeapObject wanted && graph.IndexOf(wanted.Address) is var at and >= 0)
            {
                return Array.IndexOf(members, at);
            }
            return -1;
        }

        void IList.Insert(int index, object? value) => throw new NotSupportedException();

        void IList.Remove(object? value) => throw new NotSupportedException();

        void IList.RemoveAt(int index) => throw new NotSupportedException();

        void ICollection.CopyTo(Array array, int index)
        {
            for (int i = 0; i < members.Length; i++)
            {
                array.SetValue(this[i], index + i);
            }
        }
    }
}
