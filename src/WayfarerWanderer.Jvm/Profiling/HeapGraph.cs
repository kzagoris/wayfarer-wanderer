// From Passenger ebfb2ddc0514 src/Passenger.Profiler/HeapGraph.cs, MIT (notices/Passenger/LICENSE): the building of the
// graph, the shortest paths and the dominators, with ClrMD's reading of a .NET dump gone and the JVM's roots, fields and
// class loaders in its place. The objects and references are kept apart from what is worked out over them, so weak, soft,
// phantom and finalizer references are followed or not without the dump; and the dominator tree is kept, to be browsed.
namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A kind of GC root, in the order paths are looked for from them: what a person can name first.</summary>
public enum RootKind
{
    StaticField,
    LocalVariable,
    JniGlobal,
    JniLocal,
    ThreadObject,
    MonitorUsed,
    StickyClass,
    NativeStack,
    Unknown,
}

/// <summary>Which references keep an object alive.</summary>
public enum HeapReferencePolicy
{
    /// <summary>Not the referent of a weak, soft, phantom or finalizer reference: what such a reference alone leads to is left out.</summary>
    StrongOnly,

    /// <summary>Every reference alike.</summary>
    IncludeWeakSoftPhantomFinalizer,
}

/// <summary>A GC root: its kind, what names it (a static field, the method whose local it is), and the thread it is of, by
/// the number the dump gave it, 0 for none. When <paramref name="Owner"/> is given (such as a class name shared by many
/// static fields or local frames), it is joined with <paramref name="Name"/> lazily when formatted for display.</summary>
public sealed record GcRoot(RootKind Kind, string Name, int Thread = 0, string? Owner = null)
{
    public string KindName => Kind switch
    {
        RootKind.StaticField => "Static field",
        RootKind.LocalVariable => "Local variable",
        RootKind.JniGlobal => "JNI global reference",
        RootKind.JniLocal => "JNI local reference",
        RootKind.ThreadObject => "Thread",
        RootKind.MonitorUsed => "Monitor in use",
        RootKind.StickyClass => "System class",
        RootKind.NativeStack => "Native stack",
        _ => "Unknown root",
    };

    /// <summary>What names it, with its thread, or empty.</summary>
    public string Detail
    {
        get
        {
            string full = Owner is { Length: > 0 } owner
                ? Name.Length > 0 ? $"{owner}.{Name}" : owner
                : Name;
            return Thread == 0 ? full : full.Length == 0 ? $"thread #{Thread}" : $"{full} (thread #{Thread})";
        }
    }

    public string Text => Detail.Length == 0 ? KindName : $"{KindName}: {Detail}";
}

/// <summary>Raised when <see cref="HeapGraph.Dominators"/> would exceed its working-memory budget, so the reader falls back
/// cleanly to histogram-only mode instead of exhausting memory.</summary>
internal sealed class HeapBudgetExceeded(string why) : Exception(why)
{
    public string Why { get; } = why;
}

/// <summary>A class on the heap, and the names of its instances' reference fields in their order, those it inherits after
/// its own: a reference is known by its field's place among them, or by an array's element's index.</summary>
internal sealed class HeapTypeInfo(string binaryName, ulong classId, ulong loaderId = 0, IReadOnlyList<string>? fields = null, string? displayName = null)
{
    /// <summary>The class as the JVM names it: <c>app/Widget</c>, <c>[Lapp/Widget;</c>, <c>[I</c>.</summary>
    public string BinaryName { get; } = binaryName;

    /// <summary>The class as Java source names it: <c>app.Widget</c>, <c>app.Widget[]</c>, <c>int[]</c>.</summary>
    public string Name { get; } = displayName ?? DisplayName(binaryName);

    public ulong ClassId { get; } = classId;

    /// <summary>The object id of the class loader that defined it; 0 for the bootstrap loader.</summary>
    public ulong LoaderId { get; } = loaderId;

    /// <summary>Which of the classes of this name it is, from 1 in the order they were loaded.</summary>
    public int LoaderOrdinal { get; init; } = 1;

    /// <summary>Whether another class loader defined a class of the same name.</summary>
    public bool IsDuplicate { get; init; }

    public bool IsArray { get; } = binaryName.StartsWith('[');

    public bool IsPrimitiveArray => BinaryName.Length == 2 && IsArray;

    public IReadOnlyList<string> Fields { get; } = fields ?? [];

    /// <summary>The place of the field that does not keep what it refers to (java.lang.ref.Reference's <c>referent</c>), or -1.</summary>
    public int ReferentField { get; init; } = -1;

    /// <summary>The name, with which of the same-named classes it is where there are several.</summary>
    public string Label => LabelOf(Name, IsDuplicate, LoaderOrdinal);

    internal static string LabelOf(string name, bool duplicate, int ordinal) => duplicate ? $"{name} (class loader #{ordinal})" : name;

    internal static string DisplayName(string binaryName)
    {
        int dimensions = 0;
        while (dimensions < binaryName.Length && binaryName[dimensions] == '[')
        {
            dimensions++;
        }
        string element = binaryName[dimensions..];
        if (dimensions > 0)
        {
            element = element switch
            {
                "Z" => "boolean",
                "B" => "byte",
                "C" => "char",
                "S" => "short",
                "I" => "int",
                "J" => "long",
                "F" => "float",
                "D" => "double",
                ['L', .., ';'] => element[1..^1],
                _ => element,
            };
        }
        return element.Replace('/', '.') + string.Concat(Enumerable.Repeat("[]", dimensions));
    }
}

/// <summary>What a dump's heap held: every object some reference, however weak, leads to from a GC root, in the order of
/// their ids, with its references and the roots. Nothing here changes: what keeps what is worked out over it by
/// <see cref="HeapGraph.Of"/>, as often as asked.</summary>
internal sealed class HeapObjects
{
    public required ulong[] Address { get; init; }
    public required int[] Type { get; init; }
    public required long[] Size { get; init; }

    /// <summary>The references, each object's from <c>EdgeStart[i]</c> to <c>EdgeStart[i + 1]</c>: the object referred to,
    /// and the place of the field or the index of the element that holds it.</summary>
    public required int[] EdgeStart { get; init; }
    public required int[] EdgeTarget { get; init; }
    public required int[] EdgeOffset { get; init; }

    public required HeapTypeInfo[] Types { get; init; }
    public required GcRoot[] Roots { get; init; }

    /// <summary>The objects roots hold and the root of each, by the roots' kinds.</summary>
    public required (int Object, int Root)[] Rooted { get; init; }

    /// <summary>How many objects the dump held, those nothing leads to among them, and their bytes.</summary>
    public required int FoundObjects { get; init; }
    public required long FoundBytes { get; init; }

    /// <summary>Estimated bytes held by graph-owned metadata: <see cref="Types"/>, their field-name lists, <see cref="Roots"/>,
    /// and the distinct strings they reference.</summary>
    public long MetadataBytes { get; init; }

    /// <summary>The room budget this heap was read under, reused for policy switches.</summary>
    public long RoomBytes { get; init; } = ProfilingBudgets.HeapGraphRoomBytes;

    /// <summary>Estimates bytes occupied by type info, field-name lists, GC roots and their distinct strings.</summary>
    internal static long MeasureMetadata(IReadOnlyList<HeapTypeInfo> types, IReadOnlyList<GcRoot> roots)
    {
        long bytes = 48L + (types.Count * 8L) + (roots.Count * 8L);
        HashSet<string> seen = new(ReferenceEqualityComparer.Instance);
        foreach (HeapTypeInfo type in types)
        {
            bytes += 64L + 32L + (type.Fields.Count * 8L);
            AddString(type.BinaryName);
            AddString(type.Name);
            foreach (string field in type.Fields)
            {
                AddString(field);
            }
        }
        foreach (GcRoot root in roots)
        {
            bytes += 40L;
            AddString(root.Name);
            if (root.Owner is not null)
            {
                AddString(root.Owner);
            }
        }
        return bytes;

        void AddString(string value)
        {
            if (value.Length > 0 && seen.Add(value))
            {
                bytes += 24L + (value.Length * 2L);
            }
        }
    }

    /// <summary>The references' objects with each that keeps nothing alive turned back on its own holder, where it changes
    /// neither what is reached nor what dominates what; the same array where the heap has none such.</summary>
    public int[] StrongTargets()
    {
        int[] referent = [.. Types.Select(type => type.ReferentField)];
        int[]? strong = null;
        for (int from = 0; from < Address.Length; from++)
        {
            int field = referent[Type[from]];
            for (int e = EdgeStart[from]; field >= 0 && e < EdgeStart[from + 1]; e++)
            {
                if (EdgeOffset[e] == field)
                {
                    strong ??= (int[])EdgeTarget.Clone();
                    strong[e] = from;
                }
            }
        }
        return strong ?? EdgeTarget;
    }
}

/// <summary>What keeps what in a heap, by one policy for its weaker references: for each object the shortest path that keeps
/// it (a breadth-first walk from the roots, statics first) and what it retains (the dominator tree, Lengauer and Tarjan's).
/// Arrays rather than objects, since a heap has millions. An object only references left out lead to has no root
/// (<see cref="IsLive"/>), and belongs to nothing shown.</summary>
internal sealed class HeapGraph
{
    /// <summary>A class's reference to its class loader, and to its superclass: the JVM's own, held by no field a dump names.</summary>
    public const int ClassLoaderOffset = -1;

    /// <inheritdoc cref="ClassLoaderOffset"/>
    public const int SuperclassOffset = -2;

    public required HeapObjects Heap { get; init; }

    public required HeapReferencePolicy Policy { get; init; }

    public ulong[] Address => Heap.Address;

    public int[] Type => Heap.Type;

    public long[] Size => Heap.Size;

    public int[] EdgeStart => Heap.EdgeStart;

    public HeapTypeInfo[] Types => Heap.Types;

    public GcRoot[] Roots => Heap.Roots;

    /// <summary>The object each reference followed leads to: its own holder for one that is not (<see cref="HeapObjects.StrongTargets"/>).</summary>
    public required int[] EdgeTarget { get; init; }

    /// <summary>Per object, the root its shortest path starts at (-1 where none reaches it), the object before it on that path
    /// (-1 for a root's own object), the field of that object which holds it, and the path's length.</summary>
    public required int[] Root { get; init; }
    public required int[] Parent { get; init; }
    public required int[] ParentOffset { get; init; }
    public required int[] Depth { get; init; }

    /// <summary>Per object, its retained size: its own and that of every object only it keeps alive.</summary>
    public required long[] Retained { get; init; }

    /// <summary>Per object, where it enters and leaves the dominator tree's walk: one dominates another when its span
    /// holds the other's.</summary>
    public required int[] Enter { get; init; }
    public required int[] Leave { get; init; }

    /// <summary>The dominator tree: each object's immediate dominator (<see cref="Count"/> for a top one, -1 for one not live),
    /// and each one's children, the most retained first, from <c>DomChildStart[i]</c> to <c>DomChildStart[i + 1]</c>; the top
    /// ones are those of <see cref="Count"/>.</summary>
    public required int[] Idom { get; init; }
    public required int[] DomChildStart { get; init; }
    public required int[] DomChildren { get; init; }

    /// <summary>Per type, the bytes its objects together retain: what would be freed with all of them, those only several
    /// of them keep alive included.</summary>
    public required long[] TypeRetained { get; init; }

    /// <summary>How many objects are kept alive.</summary>
    public required int Live { get; init; }

    /// <summary>How many objects there are, live or not: what every array is as long as.</summary>
    public int Count => Address.Length;

    /// <summary>The bytes its arrays and graph-owned metadata hold, the heap's own among them.</summary>
    public long HeldBytes => (Address.Length * 24L) + (EdgeStart.Length * 4L) + (Heap.EdgeTarget.Length * 8L) + (Heap.Rooted.Length * 8L)
        + (ReferenceEquals(EdgeTarget, Heap.EdgeTarget) ? 0 : EdgeTarget.Length * 4L)
        + (Root.Length * 36L) + (DomChildStart.Length * 4L) + (DomChildren.Length * 4L)
        + (TypeRetained.Length * 8L) + Heap.MetadataBytes;

    public bool IsLive(int index) => Root[index] >= 0;

    /// <summary>The live object of an id, or -1.</summary>
    public int IndexOf(ulong address) => Array.BinarySearch(Address, address) is var at and >= 0 && IsLive(at) ? at : -1;

    /// <summary>The objects an object immediately dominates, the most retained first; with <see cref="Count"/>, those no
    /// other object dominates.</summary>
    public ReadOnlySpan<int> ChildrenOf(int index) => DomChildren.AsSpan(DomChildStart[index], DomChildStart[index + 1] - DomChildStart[index]);

    /// <summary>How the field or element that holds a reference is said: "items", "at [3]".</summary>
    public string Holder(int holder, int offset)
    {
        HeapTypeInfo type = Types[Type[holder]];
        return offset switch
        {
            ClassLoaderOffset => "<class loader>",
            SuperclassOffset => "<superclass>",
            _ when type.IsArray => $"at [{offset}]",
            _ => offset >= 0 && offset < type.Fields.Count ? type.Fields[offset] : "<unknown field>",
        };
    }

    /// <summary>The index of the element that holds a reference; null where the holder is no array.</summary>
    public int? ElementIndex(int holder, int offset) => offset >= 0 && Types[Type[holder]].IsArray ? offset : null;

    /// <summary>The kind of holder an offset is, the same for every element of an array: what paths are merged by.</summary>
    public int HolderKey(int holder, int offset) => Types[Type[holder]].IsArray ? int.MinValue : offset;

    /// <summary>What some objects keep alive together: their bytes, and those of every object no root reaches without them
    /// (one only several of them hold too). A walk of the whole heap.</summary>
    public long RetainedTogether(IReadOnlyList<int> members, CancellationToken cancel = default)
    {
        // The members are marked as reached already, so the walk never passes them.
        bool[] reached = new bool[Count];
        foreach (int member in members)
        {
            reached[member] = true;
        }
        int[] queue = new int[Live];
        int tail = 0;
        long all = 0;
        for (int i = 0; i < Count; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            if (!IsLive(i))
            {
                continue;
            }
            all += Size[i];
            if (Parent[i] < 0 && !reached[i])
            {
                reached[i] = true;
                queue[tail++] = i;
            }
        }
        long kept = 0;
        for (int head = 0; head < tail; head++)
        {
            if ((head & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            int from = queue[head];
            kept += Size[from];
            for (int e = EdgeStart[from]; e < EdgeStart[from + 1]; e++)
            {
                if (!reached[EdgeTarget[e]])
                {
                    reached[EdgeTarget[e]] = true;
                    queue[tail++] = EdgeTarget[e];
                }
            }
        }
        return all - kept;
    }

    /// <summary>Works out what keeps what in a heap by a policy: the shortest paths, then the dominators.</summary>
    public static HeapGraph Of(HeapObjects heap, HeapReferencePolicy policy, CancellationToken cancel = default, long? workingBudgetBytes = null)
    {
        int count = heap.Address.Length;
        int[] targets = policy == HeapReferencePolicy.StrongOnly ? heap.StrongTargets() : heap.EdgeTarget;
        cancel.ThrowIfCancellationRequested();
        int[] root = new int[count];
        Array.Fill(root, -1);
        int[] parent = new int[count];
        Array.Fill(parent, -1);
        int[] parentOffset = new int[count];
        int[] depth = new int[count];
        int[] rootObjects = Shortest(heap, targets, root, parent, parentOffset, depth, out int live, cancel);
        Dominators dominators = Dominators.Of(count, heap.EdgeStart, targets, rootObjects, heap.Size, heap.Type, heap.Types.Length, cancel,
            workingBudgetBytes: workingBudgetBytes ?? heap.RoomBytes);
        return new HeapGraph
        {
            Heap = heap,
            Policy = policy,
            EdgeTarget = targets,
            Root = root,
            Parent = parent,
            ParentOffset = parentOffset,
            Depth = depth,
            Live = live,
            Retained = dominators.Retained,
            Enter = dominators.Enter,
            Leave = dominators.Leave,
            Idom = dominators.Idom,
            DomChildStart = dominators.ChildStart,
            DomChildren = dominators.Children,
            TypeRetained = dominators.TypeRetained,
        };
    }

    /// <summary>Breadth first from the roots, statics first: each object's shortest path. The roots' own objects.</summary>
    private static int[] Shortest(HeapObjects heap, int[] targets, int[] root, int[] parent, int[] parentOffset, int[] depth, out int live, CancellationToken cancel)
    {
        int[] queue = new int[root.Length];
        int tail = 0;
        foreach ((int at, int id) in heap.Rooted)
        {
            if (root[at] < 0)
            {
                root[at] = id;
                queue[tail++] = at;
            }
        }
        int[] rootObjects = queue[..tail];
        for (int head = 0; head < tail; head++)
        {
            int from = queue[head];
            for (int e = heap.EdgeStart[from]; e < heap.EdgeStart[from + 1]; e++)
            {
                int to = targets[e];
                if (root[to] < 0)
                {
                    root[to] = root[from];
                    parent[to] = from;
                    parentOffset[to] = heap.EdgeOffset[e];
                    depth[to] = depth[from] + 1;
                    queue[tail++] = to;
                }
            }
            if ((head & 0xFFFF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
        }
        live = tail;
        return rootObjects;
    }

    /// <summary>A heap's objects and references as a reader finds them, each object's references after it, then its roots;
    /// then what some reference leads to from them (<see cref="Settle"/>). What is found is kept in blocks, each pass's
    /// arrays let go as the next takes their place, and a heap whose objects need more than the read may hold
    /// (<see cref="Room"/>) is refused as soon as those found say so.</summary>
    internal sealed class Building(Room? room = null)
    {
        private readonly Room room = room ?? Room.AtHand();
        private readonly Blocks<ulong> addresses = new();
        private readonly Blocks<int> objectTypes = new();
        private readonly Blocks<long> sizes = new();
        private readonly Blocks<int> edgeStarts = new();
        private readonly Blocks<ulong> edgeTargets = new();
        private readonly Blocks<int> edgeOffsets = new();
        private readonly List<GcRoot> roots = [];
        private readonly Dictionary<GcRoot, int> rootIds = [];
        private readonly List<(ulong Object, int Root)> rooted = [];
        private readonly List<HeapTypeInfo> types = [];
        private long bytes;

        /// <summary>The addresses as the walk found them, once it has ended.</summary>
        private ulong[]? walked;

        /// <summary>The addresses sorted, and beside each its object's place in the walk, only when the walk found them out
        /// of order: in order, they are looked up where the walk wrote them.</summary>
        private ulong[]? sorted;
        private int[]? order;

        /// <summary>How many objects have been found.</summary>
        public int Objects => addresses.Count;

        /// <summary>A class found: its index.</summary>
        public int AddType(HeapTypeInfo type)
        {
            types.Add(type);
            return types.Count - 1;
        }

        /// <summary>An object found, its references to follow.</summary>
        public void Add(ulong address, int type, long size)
        {
            if ((addresses.Count & 0xFFF) == 0)
            {
                room.Holds(addresses.Count, edgeTargets.Count);
            }
            addresses.Add(address);
            objectTypes.Add(type);
            sizes.Add(size);
            edgeStarts.Add(edgeTargets.Count);
            bytes += size;
        }

        /// <summary>A reference of the object found last, and where in it it is held.</summary>
        public void Refers(ulong target, int offset)
        {
            if ((edgeTargets.Count & 0xFFFF) == 0xFFFF)
            {
                room.Holds(addresses.Count, edgeTargets.Count);
            }
            edgeTargets.Add(target);
            edgeOffsets.Add(offset);
        }

        /// <summary>The objects all found: what the rest looks up by address is put in address order.</summary>
        public void EndObjects()
        {
            room.Holds(addresses.Count, edgeTargets.Count);
            edgeStarts.Add(edgeTargets.Count);
            walked = addresses.Settled();
            // A dump's objects come as its writers left them; what the rest looks up by address must be in order.
            bool ascending = true;
            for (int i = 1; i < walked.Length && ascending; i++)
            {
                ascending = walked[i] > walked[i - 1];
            }
            if (!ascending)
            {
                sorted = (ulong[])walked.Clone();
                order = new int[sorted.Length];
                for (int i = 0; i < order.Length; i++)
                {
                    order[i] = i;
                }
                Array.Sort(sorted, order);
                for (int i = 1; i < sorted.Length; i++)
                {
                    if (sorted[i] == sorted[i - 1])
                    {
                        throw new ProfilerFileMisread($"The heap dump is damaged: object id 0x{sorted[i]:x} appears more than once.");
                    }
                }
            }
        }

        /// <summary>A root of an object.</summary>
        public void Root(ulong address, GcRoot root)
        {
            if (!rootIds.TryGetValue(root, out int id))
            {
                id = roots.Count;
                rootIds[root] = id;
                roots.Add(root);
            }
            rooted.Add((address, id));
        }

        private int Find(ulong address)
        {
            if (sorted is null)
            {
                return Array.BinarySearch(walked!, address) is var found and >= 0 ? found : -1;
            }
            int at = Array.BinarySearch(sorted, address);
            return at >= 0 ? order![at] : -1;
        }

        /// <summary>The heap and what keeps what in it by a policy.</summary>
        public HeapGraph Analyse(HeapReferencePolicy policy, CancellationToken cancel) => Of(Settle(cancel), policy, cancel, room.Bytes);

        /// <summary>The objects some reference leads to from a root, in address order, with their references and roots.</summary>
        public HeapObjects Settle(CancellationToken cancel)
        {
            int count = walked!.Length;
            int[]? offsets = edgeOffsets.Settled();
            int[]? starts = edgeStarts.Settled();
            // Each reference's object by its place in the walk, the addresses let go block by block as they are found.
            int[]? targetIndex = new int[edgeTargets.Count];
            int found = 0;
            while (edgeTargets.TryTake(out ArraySegment<ulong> targets))
            {
                foreach (ulong target in targets)
                {
                    targetIndex[found++] = Find(target);
                }
                cancel.ThrowIfCancellationRequested();
            }
            List<(int Object, int Root)> held = [];
            foreach ((ulong rootObject, int id) in rooted)
            {
                if (Find(rootObject) is var at and >= 0)
                {
                    held.Add((at, id));
                }
            }
            sorted = null;
            bool[]? reached = Reached(count, starts, targetIndex, held, cancel);

            // Only what is reachable is kept, in address order, each array let go once what is kept of it is taken.
            int[]? kept = new int[count];
            int live = 0;
            for (int at = 0; at < count; at++)
            {
                int old = order is null ? at : order[at];
                kept[old] = reached[old] ? live++ : -1;
            }
            reached = null;
            ulong[] address = Kept(ref walked, kept, live);
            int[] type = objectTypes.Kept(kept, live);
            long[] size = sizes.Kept(kept, live);
            cancel.ThrowIfCancellationRequested();
            int[] edgeStart = new int[live + 1];
            int edgeCount = 0;
            for (int at = 0; at < count; at++)
            {
                int old = order is null ? at : order[at];
                if (kept[old] < 0)
                {
                    continue;
                }
                edgeStart[kept[old]] = edgeCount;
                for (int e = starts[old]; e < starts[old + 1]; e++)
                {
                    edgeCount += targetIndex[e] >= 0 ? 1 : 0;
                }
            }
            edgeStart[live] = edgeCount;
            int[] edgeOffset = new int[edgeCount];
            int edge = 0;
            for (int at = 0; at < count; at++)
            {
                int old = order is null ? at : order[at];
                for (int e = starts[old]; kept[old] >= 0 && e < starts[old + 1]; e++)
                {
                    if (targetIndex[e] >= 0)
                    {
                        edgeOffset[edge++] = offsets[e];
                    }
                }
            }
            offsets = null;
            int[] edgeTarget = new int[edgeCount];
            edge = 0;
            for (int at = 0; at < count; at++)
            {
                int old = order is null ? at : order[at];
                for (int e = starts[old]; kept[old] >= 0 && e < starts[old + 1]; e++)
                {
                    if (targetIndex[e] >= 0)
                    {
                        edgeTarget[edge++] = kept[targetIndex[e]];
                    }
                }
            }
            targetIndex = null;
            starts = null;
            order = null;
            (int Object, int Root)[] rootedObjects = [.. held.OrderBy(r => roots[r.Root].Kind).Select(r => (kept[r.Object], r.Root))];
            cancel.ThrowIfCancellationRequested();
            HeapTypeInfo[] settledTypes = [.. types];
            GcRoot[] settledRoots = [.. roots];
            return new HeapObjects
            {
                Address = address,
                Type = type,
                Size = size,
                EdgeStart = edgeStart,
                EdgeTarget = edgeTarget,
                EdgeOffset = edgeOffset,
                Types = settledTypes,
                Roots = settledRoots,
                Rooted = rootedObjects,
                FoundObjects = count,
                FoundBytes = bytes,
                MetadataBytes = HeapObjects.MeasureMetadata(settledTypes, settledRoots),
                RoomBytes = room.Bytes,
            };
        }

        /// <summary>What is kept of an array of the walk's objects, in the order kept, the array let go.</summary>
        private static T[] Kept<T>(ref T[]? all, int[] kept, int live)
        {
            T[] made = new T[live];
            for (int old = 0; old < kept.Length; old++)
            {
                if (kept[old] >= 0)
                {
                    made[kept[old]] = all![old];
                }
            }
            all = null;
            return made;
        }

        /// <summary>Which objects of the walk some reference leads to from the roots' own.</summary>
        private static bool[] Reached(int count, int[] starts, int[] targetIndex, List<(int Object, int Root)> held, CancellationToken cancel)
        {
            bool[] reached = new bool[count];
            int[] queue = new int[count];
            int tail = 0;
            foreach ((int at, int _) in held)
            {
                if (!reached[at])
                {
                    reached[at] = true;
                    queue[tail++] = at;
                }
            }
            for (int head = 0; head < tail; head++)
            {
                int from = queue[head];
                for (int e = starts[from]; e < starts[from + 1]; e++)
                {
                    if (targetIndex[e] is var to and >= 0 && !reached[to])
                    {
                        reached[to] = true;
                        queue[tail++] = to;
                    }
                }
                if ((head & 0xFFFF) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
            }
            return reached;
        }
    }

    /// <summary>The dominator tree of the reachable graph under a root of its own that refers to every root object
    /// (Lengauer and Tarjan's, path compression without balancing), and what it gives: each object's retained size, its
    /// span in the tree's walk, each type's retained bytes, and the tree itself, to be browsed from its biggest objects
    /// down.</summary>
    internal sealed class Dominators
    {
        public required long[] Retained { get; init; }
        public required int[] Enter { get; init; }
        public required int[] Leave { get; init; }
        public required long[] TypeRetained { get; init; }

        /// <summary>Per object, its immediate dominator: <c>count</c>, one past the last object, for one no other dominates,
        /// and -1 for one no root reaches.</summary>
        public required int[] Idom { get; init; }

        /// <summary>Where each object's children begin among <see cref="Children"/>, those of the root of its own at
        /// <c>count</c>, and after it where they end.</summary>
        public required int[] ChildStart { get; init; }

        /// <summary>The objects each object immediately dominates, the most retained first.</summary>
        public required int[] Children { get; init; }

        public static Dominators Of(int count, int[] edgeStart, int[] edgeTarget, int[] rootObjects, long[] size, int[] type, int typeCount, CancellationToken cancel,
            Steps? steps = null, long workingBudgetBytes = ProfilingBudgets.HeapGraphRoomBytes)
        {
            steps ??= new Steps(cancel);
            int nodes = count + 1;
            int top = count;
            int[] idom = Immediate(count, edgeStart, edgeTarget, rootObjects, cancel, out int[]? vertex, out int numbered, out int[]? finished, out int left);

            // Retained sizes, children before their dominators; the root of its own retains everything, kept nowhere.
            long[] retained = new long[count];
            size.AsSpan().CopyTo(retained);
            for (int i = numbered - 1; i > 0; i--)
            {
                int n = vertex[i];
                if (idom[n] != top)
                {
                    retained[idom[n]] += retained[n];
                }
            }

            // The dominator tree's walk: each object's span.
            int[] childStart = new int[nodes + 1];
            for (int i = 1; i < numbered; i++)
            {
                childStart[idom[vertex[i]] + 1]++;
            }
            vertex = null;
            for (int i = 0; i < nodes; i++)
            {
                childStart[i + 1] += childStart[i];
            }
            // Siblings in reverse of the order the numbering walk left them, so those referring to an object mostly come before it.
            int[] children = new int[childStart[nodes]];
            int[] next = new int[nodes];
            for (int i = left - 1; i >= 0; i--)
            {
                int n = finished[i];
                if (n != top)
                {
                    children[childStart[idom[n]] + next[idom[n]]++] = n;
                }
            }
            finished = null;
            // The root of its own enters first and leaves last, its span kept nowhere.
            int[] enter = new int[count];
            int[] leave = new int[count];
            int[] stack = new int[nodes];
            Array.Clear(next);
            int sp = 0;
            int clock = 1;
            stack[sp++] = top;
            while (sp > 0)
            {
                int v = stack[sp - 1];
                if (childStart[v] + next[v] < childStart[v + 1])
                {
                    int child = children[childStart[v] + next[v]++];
                    enter[child] = clock++;
                    stack[sp++] = child;
                    continue;
                }
                if (v != top)
                {
                    leave[v] = clock++;
                }
                sp--;
            }
            cancel.ThrowIfCancellationRequested();

            // Each type's retained bytes: those of its outermost objects, and of each object only its objects together keep.
            long togetherBudget = Math.Min(Math.Max(0, workingBudgetBytes), ProfilingBudgets.MaxTogetherWorkingBytes);
            Dictionary<int, int[]> together = Together(count, idom, childStart, children, rootObjects, enter, leave, edgeStart, edgeTarget, type, typeCount, stack, next, steps, togetherBudget);
            long[] typeRetained = new long[typeCount];
            int[] open = new int[typeCount];
            Array.Clear(next);
            sp = 0;
            stack[sp++] = top;
            while (sp > 0)
            {
                int v = stack[sp - 1];
                if (childStart[v] + next[v] < childStart[v + 1])
                {
                    int child = children[childStart[v] + next[v]++];
                    if (open[type[child]]++ == 0)
                    {
                        typeRetained[type[child]] += retained[child];
                    }
                    foreach (int t in together.GetValueOrDefault(child, []))
                    {
                        if (open[t]++ == 0)
                        {
                            typeRetained[t] += retained[child];
                        }
                    }
                    stack[sp++] = child;
                    continue;
                }
                if (v != top)
                {
                    open[type[v]]--;
                    foreach (int t in together.GetValueOrDefault(v, []))
                    {
                        open[t]--;
                    }
                }
                sp--;
            }
            // What the walks wanted siblings in another order for is done: now as they are browsed.
            Comparison<int> most = (a, b) => retained[b].CompareTo(retained[a]) is var c and not 0 ? c : a.CompareTo(b);
            for (int v = 0; v < nodes; v++)
            {
                if (childStart[v + 1] - childStart[v] > 1)
                {
                    children.AsSpan(childStart[v], childStart[v + 1] - childStart[v]).Sort(most);
                }
                if ((v & 0xFFFF) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
            }
            for (int v = 0; v < count; v++)
            {
                idom[v] = enter[v] == 0 ? -1 : idom[v];
            }
            return new Dominators
            {
                Retained = retained,
                Enter = enter,
                Leave = leave,
                TypeRetained = typeRetained,
                Idom = idom,
                ChildStart = childStart,
                Children = children,
            };
        }

        /// <summary>Each object's immediate dominator under the root of its own, with the objects in the order a depth-first
        /// walk from that root numbered them (<paramref name="vertex"/>) and the order it left them in
        /// (<paramref name="finished"/>). The references turned around and every other working array go as it returns.</summary>
        private static int[] Immediate(int count, int[] edgeStart, int[] edgeTarget, int[] rootObjects, CancellationToken cancel,
            out int[] vertex, out int numbered, out int[] finished, out int left)
        {
            int nodes = count + 1;
            int top = count;
            // Successors of the root of its own are the root objects; predecessors are counted from both.
            int[] predecessorStart = new int[nodes + 1];
            for (int e = 0; e < edgeTarget.Length; e++)
            {
                predecessorStart[edgeTarget[e] + 1]++;
            }
            foreach (int r in rootObjects)
            {
                predecessorStart[r + 1]++;
            }
            for (int i = 0; i < nodes; i++)
            {
                predecessorStart[i + 1] += predecessorStart[i];
            }
            int[] predecessors = new int[predecessorStart[nodes]];
            int[] filled = new int[nodes];
            for (int from = 0; from < count; from++)
            {
                for (int e = edgeStart[from]; e < edgeStart[from + 1]; e++)
                {
                    int to = edgeTarget[e];
                    predecessors[predecessorStart[to] + filled[to]++] = from;
                }
            }
            foreach (int r in rootObjects)
            {
                predecessors[predecessorStart[r] + filled[r]++] = top;
            }

            // Depth-first numbering from the root of its own, and the order the walk leaves the objects in.
            int[] number = new int[nodes];
            Array.Fill(number, -1);
            int[] order = new int[nodes];
            int[] dfsParent = new int[nodes];
            int[] done = new int[nodes];
            int found = 0;
            int ended = 0;
            int[] stack = new int[nodes];
            int[] next = new int[nodes];
            int sp = 0;
            number[top] = found;
            order[found++] = top;
            dfsParent[top] = -1;
            stack[sp++] = top;
            while (sp > 0)
            {
                int v = stack[sp - 1];
                int successor = -1;
                if (v == top)
                {
                    while (next[v] < rootObjects.Length && successor < 0)
                    {
                        int w = rootObjects[next[v]++];
                        successor = number[w] < 0 ? w : -1;
                    }
                }
                else
                {
                    while (edgeStart[v] + next[v] < edgeStart[v + 1] && successor < 0)
                    {
                        int w = edgeTarget[edgeStart[v] + next[v]++];
                        successor = number[w] < 0 ? w : -1;
                    }
                }
                if (successor < 0)
                {
                    done[ended++] = v;
                    sp--;
                    continue;
                }
                number[successor] = found;
                order[found++] = successor;
                dfsParent[successor] = v;
                stack[sp++] = successor;
            }
            cancel.ThrowIfCancellationRequested();

            // The numbering's arrays serve again: its stack links the buckets, its places head them, the fill's counts hold a path.
            int[] bucketNext = stack;
            int[] bucketHead = next;
            int[] path = filled;
            Array.Fill(bucketHead, -1);
            int[] semi = new int[nodes];
            int[] ancestor = new int[nodes];
            int[] best = new int[nodes];
            int[] idom = new int[nodes];
            Array.Fill(ancestor, -1);
            for (int i = 0; i < nodes; i++)
            {
                semi[i] = i;
                best[i] = i;
            }
            for (int i = found - 1; i > 0; i--)
            {
                int n = order[i];
                int p = dfsParent[n];
                int s = p;
                for (int k = predecessorStart[n]; k < predecessorStart[n + 1]; k++)
                {
                    int v = predecessors[k];
                    if (number[v] < 0)
                    {
                        continue;
                    }
                    int candidate = number[v] <= number[n] ? v : semi[Lowest(v)];
                    if (number[candidate] < number[s])
                    {
                        s = candidate;
                    }
                }
                semi[n] = s;
                bucketNext[n] = bucketHead[s];
                bucketHead[s] = n;
                ancestor[n] = p;
                best[n] = n;
                for (int v = bucketHead[p]; v >= 0; v = bucketNext[v])
                {
                    // Dominated by its semidominator, or as another object is, whose own dominator is taken once all are found.
                    int y = Lowest(v);
                    idom[v] = semi[y] == semi[v] ? p : y;
                }
                bucketHead[p] = -1;
                if ((i & 0xFFFF) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
            }
            for (int i = 1; i < found; i++)
            {
                int n = order[i];
                if (idom[n] != semi[n])
                {
                    idom[n] = idom[idom[n]];
                }
            }
            vertex = order;
            numbered = found;
            finished = done;
            left = ended;
            return idom;

            // The ancestor of v, on the forest built so far, whose semidominator is numbered lowest; compresses the path.
            int Lowest(int v)
            {
                if (ancestor[v] < 0)
                {
                    return v;
                }
                int length = 0;
                for (int a = v; ancestor[ancestor[a]] >= 0; a = ancestor[a])
                {
                    path[length++] = a;
                }
                for (int i = length - 1; i >= 0; i--)
                {
                    int a = path[i];
                    int up = ancestor[a];
                    if (number[semi[best[up]]] < number[semi[best[a]]])
                    {
                        best[a] = best[up];
                    }
                    ancestor[a] = ancestor[up];
                }
                return best[v];
            }
        }

        /// <summary>The types whose objects together, and none alone, keep an object alive, by object (only those with any):
        /// every path from the roots to it passes one of them. An object is so kept by a type when each object referring to
        /// it (but those it dominates) is of the type or so kept, down the dominator tree to its own dominator. Found in a
        /// walk of the tree, an object not yet found counting as kept by every type, then in walks of only what lies under
        /// an object whose types changed after its walk: each settles on the most types it can be kept by.</summary>
        private static Dictionary<int, int[]> Together(int count, int[] idom, int[] childStart, int[] children, int[] rootObjects,
            int[] enter, int[] leave, int[] edgeStart, int[] edgeTarget, int[] type, int typeCount, int[] stack, int[] next, Steps steps, long workingBudgetBytes)
        {
            const byte Held = 0;
            const byte Found = 1;
            const byte Unfound = 2;
            int top = count;
            // Only an object no edge from its dominator reaches can be kept by objects together; the rest are held.
            byte[] shared = new byte[count];
            for (int v = 0; v < count; v++)
            {
                shared[v] = enter[v] == 0 ? Held : Unfound;
            }
            // The root of its own dominates its objects and refers to each.
            foreach (int r in rootObjects)
            {
                shared[r] = Held;
            }
            steps.Take(rootObjects.Length);
            for (int a = 0; a < count; a++)
            {
                for (int e = edgeStart[a]; e < edgeStart[a + 1]; e++)
                {
                    if (idom[edgeTarget[e]] == a)
                    {
                        shared[edgeTarget[e]] = Held;
                    }
                }
                steps.Take(1 + edgeStart[a + 1] - edgeStart[a]);
            }
            bool any = shared.AsSpan().Contains(Unfound);

            Dictionary<int, int[]> together = [];
            if (!any)
            {
                return together;
            }
            // Per type, its deepest object on the way down; the types with one, deepest first, linked around head.
            int[] near = new int[typeCount];
            Array.Fill(near, -1);
            int head = typeCount;
            int[] previous = new int[typeCount + 1];
            int[] following = new int[typeCount + 1];
            previous[head] = head;
            following[head] = head;
            // What each object on the way down changed, after a mark (Type -1) holding the deepest unfound object above it.
            List<(int Type, int Near, int Previous, int Following)> undo = [];
            int unfound = -1;
            // Per shared object, where kept holds its types so far, their count first (-1, not found yet), its own type left out.
            int[] keptAt = new int[count];
            Array.Fill(keptAt, -1);
            List<int> kept = [];
            // The objects whose types changed since what lies under them was walked, which that walk went by.
            bool[] stale = new bool[count];
            List<int> changed = [];
            // Per object, the walk it last lay on the way to a stale one in, and those of its children that do, linked.
            int[] onWay = new int[count + 1];
            int[] firstOn = new int[count + 1];
            int[] nextOn = new int[count + 1];
            int walk = 1;
            // Every object first, from the root of its own.
            Walk(whole: true);
            List<int> work = [];
            while (changed.Count > 0)
            {
                (work, changed) = (changed, work);
                changed.Clear();
                walk++;
                bool some = false;
                foreach (int a in work)
                {
                    if (!stale[a])
                    {
                        continue;
                    }
                    some = true;
                    int walked = 1;
                    for (int v = a; v != top && onWay[v] != walk; v = idom[v], walked++)
                    {
                        onWay[v] = walk;
                        int p = idom[v];
                        if (onWay[p] != walk)
                        {
                            firstOn[p] = -1;
                        }
                        nextOn[v] = firstOn[p];
                        firstOn[p] = v;
                    }
                    onWay[top] = walk;
                    steps.Take(walked);
                }
                if (some)
                {
                    Walk(whole: false);
                }
            }
            long outputBytes = 0;
            for (int v = 0; v < count; v++)
            {
                if (keptAt[v] >= 0 && kept[keptAt[v]] > 0)
                {
                    int len = kept[keptAt[v]];
                    // Account for simultaneously live output array + dictionary entry alongside retained kept/undo buffers.
                    outputBytes += ((long)len * sizeof(int)) + 48L;
                    CheckBudget(extraUndo: 0, extraKept: 0, extraOutputBytes: outputBytes);
                    int[] arr = new int[len];
                    kept.CopyTo(keptAt[v] + 1, arr, 0, len);
                    together[v] = arr;
                }
            }
            return together;

            bool Dominates(int v, int p) => enter[v] <= enter[p] && leave[p] <= leave[v];

            // The dominator tree walked from the root of its own: whole, or only down to each stale object and all under it.
            void Walk(bool whole)
            {
                // The depth on the stack below which every object is walked; -1 on the way to the stale ones.
                int wholeFrom = whole ? 0 : -1;
                int sp = 0;
                stack[sp++] = top;
                next[top] = whole ? 0 : firstOn[top];
                while (sp > 0)
                {
                    int v = stack[sp - 1];
                    int child = -1;
                    if (wholeFrom >= 0)
                    {
                        if (childStart[v] + next[v] < childStart[v + 1])
                        {
                            child = children[childStart[v] + next[v]++];
                        }
                    }
                    else if (next[v] >= 0)
                    {
                        child = next[v];
                        next[v] = nextOn[child];
                    }
                    if (child >= 0)
                    {
                        if (wholeFrom < 0 && stale[child])
                        {
                            wholeFrom = sp;
                        }
                        stack[sp++] = child;
                        next[child] = wholeFrom >= 0 ? 0 : onWay[child] == walk ? firstOn[child] : -1;
                        Enter(child, wholeFrom >= 0);
                        continue;
                    }
                    if (v != top)
                    {
                        Leave();
                    }
                    sp--;
                    if (wholeFrom == sp)
                    {
                        wholeFrom = -1;
                    }
                }
            }

            void Enter(int a, bool whole)
            {
                CheckBudget(extraUndo: 1, extraKept: 0);
                undo.Add((-1, unfound, 0, 0));
                Touch(type[a], a);
                int walked = 2;
                if (shared[a] == Unfound)
                {
                    unfound = a;
                }
                else if (keptAt[a] >= 0)
                {
                    int at = keptAt[a];
                    int types = kept[at];
                    for (int i = 1; i <= types; i++)
                    {
                        Touch(kept[at + i], a);
                    }
                    walked += types;
                }
                if (whole)
                {
                    stale[a] = false;
                    for (int e = edgeStart[a]; e < edgeStart[a + 1]; e++)
                    {
                        int w = edgeTarget[e];
                        if (shared[w] != Held && !Dominates(w, a))
                        {
                            Reach(w);
                        }
                    }
                    walked += edgeStart[a + 1] - edgeStart[a];
                }
                steps.Take(walked);
            }

            void Leave()
            {
                int walked = 0;
                while (undo[^1] is var (t, wasNear, wasPrevious, wasFollowing) && t >= 0)
                {
                    undo.RemoveAt(undo.Count - 1);
                    following[head] = following[t];
                    previous[following[t]] = head;
                    if (wasNear >= 0)
                    {
                        previous[t] = wasPrevious;
                        following[t] = wasFollowing;
                        following[wasPrevious] = t;
                        previous[wasFollowing] = t;
                    }
                    near[t] = wasNear;
                    walked++;
                }
                unfound = undo[^1].Near;
                undo.RemoveAt(undo.Count - 1);
                steps.Take(walked + 1);
            }

            // The type's deepest object on the way down is now a, first in the list.
            void Touch(int t, int a)
            {
                CheckBudget(extraUndo: 1, extraKept: 0);
                undo.Add((t, near[t], previous[t], following[t]));
                if (near[t] >= 0)
                {
                    following[previous[t]] = following[t];
                    previous[following[t]] = previous[t];
                }
                previous[t] = head;
                following[t] = following[head];
                previous[following[head]] = t;
                following[head] = t;
                near[t] = a;
            }

            // A reference from the object entered last to a shared one: the types between them and its dominator bound it.
            void Reach(int w)
            {
                int floor = idom[w] == top ? 0 : enter[idom[w]];
                // An object not yet found between them, kept by every type, bounds nothing.
                if (unfound >= 0 && enter[unfound] > floor)
                {
                    return;
                }
                if (keptAt[w] < 0)
                {
                    int at = kept.Count;
                    CheckBudget(extraUndo: 0, extraKept: 1);
                    kept.Add(0);
                    for (int t = following[head]; t != head && enter[near[t]] > floor; t = following[t])
                    {
                        if (t != type[w])
                        {
                            CheckBudget(extraUndo: 0, extraKept: 1);
                            kept.Add(t);
                        }
                    }
                    int added = kept.Count - at - 1;
                    if (added == 0)
                    {
                        // Reached with no blocking type: can never become kept by any type set later.
                        kept.RemoveAt(at);
                        shared[w] = Held;
                        steps.Take(1);
                        Changed(w);
                        return;
                    }
                    keptAt[w] = at;
                    kept[at] = added;
                    shared[w] = Found;
                    steps.Take(1 + added);
                    Changed(w);
                    return;
                }
                int from = keptAt[w];
                int had = kept[from];
                int still = 0;
                for (int i = 1; i <= had; i++)
                {
                    int t = kept[from + i];
                    if (near[t] >= 0 && enter[near[t]] > floor)
                    {
                        kept[from + 1 + still++] = t;
                    }
                }
                steps.Take(1 + had);
                if (still != had)
                {
                    kept[from] = still;
                    if (still == 0)
                    {
                        shared[w] = Held;
                    }
                    Changed(w);
                }
            }

            void CheckBudget(int extraUndo, int extraKept, long extraOutputBytes = 0)
            {
                long nextKeptCap = NextCapacity(kept.Capacity, kept.Count + extraKept);
                long nextUndoCap = NextCapacity(undo.Capacity, undo.Count + extraUndo);
                long used = (nextKeptCap * sizeof(int)) + (nextUndoCap * (4L * sizeof(int))) + extraOutputBytes;
                if (used > workingBudgetBytes)
                {
                    throw new HeapBudgetExceeded(
                        $"The heap is too complex to analyse whole: working out type retention needed more than {Passenger.Core.Sizes.Said(Math.Max(0, workingBudgetBytes))}, so only the objects of each class were counted.");
                }
            }

            static long NextCapacity(int currentCapacity, int requiredCount)
            {
                if (requiredCount <= currentCapacity)
                {
                    return currentCapacity;
                }
                long grown = currentCapacity == 0 ? 4L : (long)currentCapacity * 2L;
                return Math.Max(grown, requiredCount);
            }

            // The object's types changed: what lies under it, walked by what they were, is walked again; nothing lies under a leaf.
            void Changed(int w)
            {
                if (!stale[w] && (edgeStart[w] != edgeStart[w + 1] || childStart[w] != childStart[w + 1]))
                {
                    stale[w] = true;
                    changed.Add(w);
                }
            }
        }
    }

    /// <summary>The steps a retained-size pass walks, counted so its cost is held by a count rather than a clock, and
    /// Stop, heard every 4096th step.</summary>
    internal sealed class Steps(CancellationToken cancel)
    {
        public long Count { get; private set; }

        /// <summary>Told the steps walked each time Stop is heard, before it is: what a test stops a pass under way with.</summary>
        public Action<long>? Hearing { get; init; }

        public void Take(long steps)
        {
            long was = Count;
            Count += steps;
            if (was >> 12 != Count >> 12)
            {
                Hearing?.Invoke(Count);
                cancel.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>The bytes a read of a heap may hold at its most, and what its objects and references need of them
    /// (<see cref="ProfilingBudgets"/>). A heap needing more is refused in words as soon as the objects found say so, and
    /// its reader counts it by class instead.</summary>
    internal sealed class Room(long bytes)
    {
        public long Bytes { get; } = bytes;

        /// <summary>Half of what the runtime may use (a limit set for it, a container's, else the machine's) less what the
        /// process holds now, and no more than the profiler takes anywhere.</summary>
        public static Room AtHand() => new(ProfilingBudgets.RoomForAvailableMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, GC.GetTotalMemory(forceFullCollection: false)));

        /// <summary>The bytes a heap of so many objects and references needs read, the dump's own tables among them.</summary>
        public static long Needed(long objects, long references) => ProfilingBudgets.HeapGraphBytes(objects, references);

        /// <summary>Why a heap of so many objects and references is not read whole here, or null.</summary>
        public string? WhyNot(long objects, long references) => !ProfilingBudgets.HistogramOnly(objects, references, Math.Max(0, Bytes)) ? null
            : Needed(objects, references) > Bytes
                ? $"The heap is too large to read whole here: {Passenger.Core.Numbers.Said(objects)} objects need {Passenger.Core.Sizes.Said(Needed(objects, references))}, and there is room for {Passenger.Core.Sizes.Said(Math.Max(0, Bytes))}."
                : $"The heap is too large to read whole: it has more than {Passenger.Core.Numbers.Said(objects > ProfilingBudgets.MaxHeapObjects ? ProfilingBudgets.MaxHeapObjects : ProfilingBudgets.MaxHeapEdges)} "
                    + (objects > ProfilingBudgets.MaxHeapObjects ? "objects." : "references.");

        /// <summary>Refuses a heap in which so many objects and references are found already, where they need more than this.</summary>
        public void Holds(long objects, long references)
        {
            if (WhyNot(objects, references) is { } why)
            {
                throw new ProfilerFailure(why);
            }
        }
    }
}
