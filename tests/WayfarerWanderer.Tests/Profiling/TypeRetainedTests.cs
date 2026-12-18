// From Passenger ebfb2ddc0514 tests/Passenger.UnitTests/Profiler/TypeRetainedTests.cs, MIT (notices/Passenger/LICENSE):
// a fact for each case, the JVM's roots and reference policies, and the dominator tree that is kept beside the sizes.
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>A type's retained bytes are what would be freed with all its objects: their own retained bytes, and those of
/// each object several of them keep alive together and nothing else reaches, however deep under them, whichever roots
/// hold them, and when what they keep refers back to itself, as a walk without the type's objects finds in heaps made at
/// random; found in steps that grow with the heap, whatever its shape, and stopped at once by Stop. A heap's read
/// allocates by its objects and references, and one needing more than the read may hold is refused in words.</summary>
public sealed class TypeRetainedTests
{
    private const int Holder = 0;
    private const int Entry = 1;
    private const int Payload = 2;
    private const int Wrapper = 3;

    [Fact]
    public void EntriesSharingAPayloadRetainItTogether()
    {
        // A list (0) of two entries (1, 2), both holding one payload (3).
        long[] retained = TypeRetained(4, [(0, 1), (0, 2), (1, 3), (2, 3)], [0], [Holder, Entry, Entry, Payload], [32, 24, 24, 10_000_000]);

        Assert.Equal(24 + 24 + 10_000_000, retained[Entry]);
        Assert.Equal(32 + 24 + 24 + 10_000_000, retained[Holder]);
    }

    [Fact]
    public void APayloadSomethingElseHoldsIsRetainedByNoEntry()
    {
        long[] retained = TypeRetained(4, [(0, 1), (0, 2), (1, 3), (2, 3), (0, 3)], [0], [Holder, Entry, Entry, Payload], [32, 24, 24, 10_000_000]);

        Assert.Equal(48, retained[Entry]);
    }

    [Fact]
    public void APayloadSharedUnderWrappersIsRetainedByEntriesAndWrappers()
    {
        // Each entry (1, 2) holds a wrapper (3, 4) of its own, and both wrappers the payload (5).
        long[] retained = TypeRetained(6, [(0, 1), (0, 2), (1, 3), (2, 4), (3, 5), (4, 5)], [0], [Holder, Entry, Entry, Wrapper, Wrapper, Payload],
            [32, 24, 24, 16, 16, 1000]);

        Assert.Equal(24 + 16 + 24 + 16 + 1000, retained[Entry]);
        Assert.Equal(16 + 16 + 1000, retained[Wrapper]);
    }

    [Fact]
    public void APayloadTwoRootsShareIsRetainedByThem()
    {
        // Two root objects (0, 1), each an entry, both holding the payload (2).
        long[] retained = TypeRetained(3, [(0, 2), (1, 2)], [0, 1], [Entry, Entry, Payload], [24, 24, 1000]);

        Assert.Equal(24 + 24 + 1000, retained[Entry]);
    }

    [Fact]
    public void PayloadsReferringToEachOtherAreRetainedByTheirEntries()
    {
        // Two entries (1, 2) each holding a payload (3, 4); the payloads refer to each other.
        long[] retained = TypeRetained(5, [(0, 1), (0, 2), (1, 3), (2, 4), (3, 4), (4, 3)], [0], [Holder, Entry, Entry, Payload, Payload],
            [32, 24, 24, 500, 700]);

        Assert.Equal(24 + 24 + 500 + 700, retained[Entry]);
        Assert.Equal(500 + 700, retained[Payload]);
    }

    [Fact]
    public void ALongChainIsWalkedInStepsThatGrowWithItsLength()
    {
        (long half, long[] _) = Chain(50_000, new HeapGraph.Steps(TestContext.Current.CancellationToken));
        (long walked, long[] retained) = Chain(100_000, new HeapGraph.Steps(TestContext.Current.CancellationToken));

        // The entries retain themselves alone: the payload they all refer to is held by the second root too.
        Assert.Equal(100_000 * 24, retained[Entry]);
        Assert.True(walked <= half * 21 / 10 && walked < 20L * 100_000,
            $"A 100,000-node chain took {walked:N0} steps to a 50,000-node one's {half:N0}: a snapshot of a long list held from outside "
            + "too takes minutes to find its types' retained sizes");
    }

    [Fact]
    public void ACachesLinkedListIsWalkedInStepsThatGrowWithItsLength()
    {
        (long half, long[] _) = Cache(20_000, new HeapGraph.Steps(TestContext.Current.CancellationToken));
        (long walked, long[] retained) = Cache(40_000, new HeapGraph.Steps(TestContext.Current.CancellationToken));

        // Neither the list nor the dictionary's entries keep a node alone or together: the cache holding both does.
        Assert.Equal((40_000 * 24, 24, 24, (40_000 + 3) * 24), (retained[Entry], retained[Wrapper], retained[Payload], retained[Holder]));
        Assert.True(walked <= half * 21 / 10 && walked < 60L * 40_000,
            $"A cache of 40,000 nodes took {walked:N0} steps to one of 20,000's {half:N0}: each node's types settle a walk of the whole heap after "
            + "its neighbour's, so a snapshot of a program with such a cache takes hours to find its types' retained sizes");
    }

    [Fact]
    public void RetainedBytesAreThoseNoRootReachesWithoutTheTypeInRandomHeaps()
    {
        Random random = new(2833);
        for (int heap = 0; heap < 400; heap++)
        {
            int count = random.Next(2, 40);
            int typeCount = random.Next(1, 6);
            int[] types = [.. Enumerable.Range(0, count).Select(_ => random.Next(typeCount))];
            long[] sizes = [.. Enumerable.Range(0, count).Select(_ => (long)random.Next(1, 100))];
            (int From, int To)[] edges = [.. Enumerable.Range(0, random.Next(count, count * 3)).Select(_ => (random.Next(count), random.Next(count)))];
            int[] roots = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(count)).Distinct()];
            // Only what the roots reach is in a snapshot's graph.
            bool[] reached = Reached(count, edges, roots, _ => false);
            int[] kept = new int[count];
            int live = 0;
            for (int i = 0; i < count; i++)
            {
                kept[i] = reached[i] ? live++ : -1;
            }
            int[] liveTypes = [.. Enumerable.Range(0, count).Where(i => reached[i]).Select(i => types[i])];
            long[] liveSizes = [.. Enumerable.Range(0, count).Where(i => reached[i]).Select(i => sizes[i])];
            (int From, int To)[] liveEdges = [.. edges.Where(e => reached[e.From]).Select(e => (kept[e.From], kept[e.To]))];
            int[] liveRoots = [.. roots.Select(r => kept[r])];

            long[] retained = TypeRetained(live, liveEdges, liveRoots, liveTypes, liveSizes, typeCount: typeCount);

            for (int t = 0; t < typeCount; t++)
            {
                bool[] without = Reached(live, liveEdges, liveRoots, i => liveTypes[i] == t);
                long freed = Enumerable.Range(0, live).Where(i => !without[i]).Sum(i => liveSizes[i]);
                Assert.True(retained[t] == freed,
                    $"Heap {heap}: type {t} is said to retain {retained[t]} bytes where {freed} would be freed with its objects, of {live} objects typed "
                    + $"[{string.Join(',', liveTypes)}] sized [{string.Join(',', liveSizes)}], rooted at [{string.Join(',', liveRoots)}], with references "
                    + string.Join(' ', liveEdges.Select(e => $"{e.From}>{e.To}")));
            }
        }
    }

    [Fact]
    public void AReadAllocatesByItsObjectsAndReferences()
    {
        (long few, HeapGraph small) = Read(100_000);
        (long many, HeapGraph large) = Read(400_000);

        Assert.Equal((90_000, 360_000), (small.Count, large.Count));
        double each = (double)many / HeapGraph.Room.Needed(large.Count, large.EdgeTarget.Length);
        // Every array of the walk, the paths and the dominators made once comes to 2.63 times those held together.
        Assert.True(many <= few * 41 / 10 && each <= 2.8,
            $"Reading a heap of 400,000 objects allocated {many:N0} bytes, {each:F2} times the {HeapGraph.Room.Needed(large.Count, large.EdgeTarget.Length):N0} it "
            + $"may hold at its most, and one of 100,000 {few:N0}: a snapshot's own memory grows faster than the heap it reads, or its arrays are made twice");
    }

    [Fact]
    public void AHeapThatNeedsTooMuchIsRefusedAsSoonAsItSaysSo()
    {
        HeapGraph.Building parts = new(new HeapGraph.Room(ProfilingBudgets.HprofMetadataHeadroomBytes + (1024 * 1024)));
        ProfilerFailure refused = Assert.Throws<ProfilerFailure>(() =>
        {
            for (int i = 0; i < 1_000_000; i++)
            {
                parts.Add(0x1000 + (ulong)(i * 32), 0, 24);
                parts.Refers(0x1000, 0);
            }
        });

        // The bytes an object and its reference need pass the megabyte at the 12,288th object, the first asked after.
        Assert.Equal(12_288, parts.Objects);
        Assert.Contains("too large to read whole", refused.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void CancellingStopsAWalkAtItsNextCheck()
    {
        (long whole, long[] _) = Chain(100_000, new HeapGraph.Steps(TestContext.Current.CancellationToken));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        long heardAt = 0;
        HeapGraph.Steps steps = new(stop.Token)
        {
            Hearing = walked =>
            {
                if (walked > whole / 4 && heardAt == 0)
                {
                    heardAt = walked;
                    stop.Cancel();
                }
            },
        };

        Assert.Throws<OperationCanceledException>(() => Chain(100_000, steps));
        Assert.True(heardAt > 0 && steps.Count == heardAt,
            $"Stop asked {heardAt:N0} steps into a walk of {whole:N0} ended it at {steps.Count:N0}: Stop leaves a snapshot's analysis running on");
    }

    [Fact]
    public void TheDominatorTreeHoldsEachObjectUnderTheOneThatAloneKeepsItTheMostRetainedFirst()
    {
        // A top (0) over a small (1) and a large (2) object sharing a third (3), which holds a fourth (4); another root (5).
        HeapGraph.Building parts = new();
        int type = parts.AddType(new HeapTypeInfo("app/Node", 1, 0, ["a", "b"]));
        (int To, int Offset)[][] edges = [[(1, 0), (2, 1)], [(3, 0)], [(3, 0)], [(4, 0)], [], []];
        long[] sizes = [10, 20, 500, 100, 7, 1000];
        for (int i = 0; i < edges.Length; i++)
        {
            parts.Add(0x100 + (ulong)i, type, sizes[i]);
            foreach ((int to, int offset) in edges[i])
            {
                parts.Refers(0x100 + (ulong)to, offset);
            }
        }
        parts.EndObjects();
        parts.Root(0x100, new GcRoot(RootKind.JniGlobal, ""));
        parts.Root(0x105, new GcRoot(RootKind.StaticField, "app.Main.other"));
        HeapGraph graph = parts.Analyse(HeapReferencePolicy.StrongOnly, TestContext.Current.CancellationToken);

        Assert.Equal([5, 0], graph.ChildrenOf(graph.Count).ToArray());
        Assert.Equal([2, 3, 1], graph.ChildrenOf(0).ToArray());
        Assert.Equal([4], graph.ChildrenOf(3).ToArray());
        Assert.Equal([], graph.ChildrenOf(2).ToArray());
        Assert.Equal([6, 0, 0, 0, 3, 6], graph.Idom[..graph.Count]);
        Assert.Equal([637, 20, 500, 107, 7, 1000], graph.Retained);
    }

    [Fact]
    public void DeepDistinctTypeChainWithSharedLeavesRespectsWorkingMemoryBudget()
    {
        // Two chains of distinct types hanging off root 0 that both point to the same set of shared leaves:
        // every leaf's immediate dominator is root 0, so the first chain walked records all ChainLength distinct
        // active types for each of the LeafCount leaves (~160 KB in kept alone, exceeding a 32 KB budget).
        const int ChainLength = 200;
        const int LeafCount = 200;
        int firstAlt = 1 + ChainLength;
        int firstLeaf = firstAlt + ChainLength;
        int count = firstLeaf + LeafCount;
        List<(int From, int To)> edges = [(0, 1), (0, firstAlt)];
        for (int i = 1; i < ChainLength; i++)
        {
            edges.Add((i, i + 1));
            edges.Add((firstAlt + i - 1, firstAlt + i));
        }
        for (int l = 0; l < LeafCount; l++)
        {
            edges.Add((ChainLength, firstLeaf + l));
            edges.Add((firstAlt + ChainLength - 1, firstLeaf + l));
        }
        int[] types = new int[count];
        for (int i = 1; i <= ChainLength; i++)
        {
            types[i] = i;
            types[firstAlt + i - 1] = i;
        }
        long[] sizes = [.. Enumerable.Repeat(16L, count)];
        int[] edgeStart = new int[count + 1];
        foreach ((int from, int _) in edges)
        {
            edgeStart[from + 1]++;
        }
        for (int i = 0; i < count; i++)
        {
            edgeStart[i + 1] += edgeStart[i];
        }
        int[] edgeTarget = new int[edges.Count];
        int[] filled = new int[count];
        foreach ((int from, int to) in edges)
        {
            edgeTarget[edgeStart[from] + filled[from]++] = to;
        }

        // Tight working budget forces clean controlled HeapBudgetExceeded fallback rather than unbounded growth.
        HeapBudgetExceeded exceeded = Assert.Throws<HeapBudgetExceeded>(() =>
            HeapGraph.Dominators.Of(count, edgeStart, edgeTarget, [0], sizes, types, ChainLength + 1,
                TestContext.Current.CancellationToken, workingBudgetBytes: 32 * 1024));
        Assert.Contains("only the objects of each class", exceeded.Why, StringComparison.OrdinalIgnoreCase);

        // Peak buffer capacity + simultaneously live output arrays are budgeted:
        // ChainLength * LeafCount = 40,000 ints => List<int> capacity doubles to 65,536 (256 KB) plus undo & output arrays (~420 KB total).
        // A 200 KB budget exceeds raw element Count * 4 (160 KB) yet must still fail because List capacity + live output exceeds it.
        Assert.Throws<HeapBudgetExceeded>(() =>
            HeapGraph.Dominators.Of(count, edgeStart, edgeTarget, [0], sizes, types, ChainLength + 1,
                TestContext.Current.CancellationToken, workingBudgetBytes: 200 * 1024));

        // Generous budget computes the exact retained sizes: each shared type 1..ChainLength occurs in both chains,
        // so removing any single one frees BOTH chains' nodes below it plus all LeafCount shared leaves!
        long[] retained = HeapGraph.Dominators.Of(count, edgeStart, edgeTarget, [0], sizes, types, ChainLength + 1,
            TestContext.Current.CancellationToken, workingBudgetBytes: 16L * 1024 * 1024).TypeRetained;
        Assert.Equal((2L + LeafCount) * 16, retained[ChainLength]);
    }

    /// <summary>A heap of <paramref name="objects"/> objects read as a dump's is, every tenth of them found by the walk and
    /// reached by nothing: each of the rest refers to the next, to one far off and to one before it. What the read
    /// allocated on this thread, and its graph.</summary>
    private static (long Allocated, HeapGraph Graph) Read(int objects)
    {
        static ulong At(int index) => 0x10000 + ((ulong)index * 32);
        static int Reached(int index) => index % 10 == 9 ? index - 1 : index;
        long before = GC.GetAllocatedBytesForCurrentThread();
        HeapGraph.Building parts = new();
        int type = parts.AddType(new HeapTypeInfo("app/Node", 1, 0, ["next", "far", "before"]));
        for (int i = 0; i < objects; i++)
        {
            parts.Add(At(i), type, 24 + (i % 5 * 8));
            parts.Refers(At((i + (i % 10 == 8 ? 2 : 1)) % objects), 0);
            parts.Refers(At(Reached((int)(((i * 7919L) + 13) % objects))), 1);
            parts.Refers(At(Reached(i / 2)), 2);
        }
        parts.EndObjects();
        parts.Root(At(0), new GcRoot(RootKind.StaticField, "app.Main.first"));
        parts.Root(At(objects / 2), new GcRoot(RootKind.JniGlobal, ""));
        HeapGraph graph = parts.Analyse(HeapReferencePolicy.StrongOnly, TestContext.Current.CancellationToken);
        return (GC.GetAllocatedBytesForCurrentThread() - before, graph);
    }

    /// <summary>A chain of entries under a holder, each referring to one payload that a second root holds too: the steps
    /// its types' retained bytes took, and those bytes.</summary>
    private static (long Steps, long[] Retained) Chain(int length, HeapGraph.Steps steps)
    {
        // The holder (0), the entries (1 to length), the payload and the second root.
        int payload = length + 1;
        int count = length + 3;
        List<(int From, int To)> edges = [(0, 1)];
        for (int i = 1; i <= length; i++)
        {
            if (i < length)
            {
                edges.Add((i, i + 1));
            }
            edges.Add((i, payload));
        }
        edges.Add((payload + 1, payload));
        int[] types = new int[count];
        Array.Fill(types, Entry, 1, length);
        types[payload] = Payload;
        types[payload + 1] = Wrapper;
        long[] retained = TypeRetained(count, [.. edges], [0, payload + 1], types, [.. Enumerable.Repeat(24L, count)], steps);
        return (steps.Count, retained);
    }

    /// <summary>A cache of nodes in use order: the cache (0) holds a list (1) and its dictionary's entries (2); the list holds
    /// its first node, each node its neighbours both ways around and the list, and the entries every node. The steps its
    /// types' retained bytes took, and those bytes.</summary>
    private static (long Steps, long[] Retained) Cache(int length, HeapGraph.Steps steps)
    {
        const int First = 3;
        int count = length + First;
        List<(int From, int To)> edges = [(0, 1), (0, 2), (1, First)];
        for (int i = 0; i < length; i++)
        {
            edges.Add((2, First + i));
            edges.Add((First + i, First + (i + 1) % length));
            edges.Add((First + i, First + (i + length - 1) % length));
            edges.Add((First + i, 1));
        }
        int[] types = new int[count];
        Array.Fill(types, Entry, First, length);
        types[0] = Holder;
        types[1] = Wrapper;
        types[2] = Payload;
        long[] retained = TypeRetained(count, [.. edges], [0], types, [.. Enumerable.Repeat(24L, count)], steps);
        return (steps.Count, retained);
    }

    /// <summary>The objects the roots reach by these edges without passing one that is <paramref name="gone"/>.</summary>
    private static bool[] Reached(int count, (int From, int To)[] edges, int[] roots, Func<int, bool> gone)
    {
        bool[] reached = new bool[count];
        Stack<int> next = new(roots.Where(r => !gone(r)));
        while (next.TryPop(out int at))
        {
            if (reached[at])
            {
                continue;
            }
            reached[at] = true;
            foreach ((int from, int to) in edges)
            {
                if (from == at && !reached[to] && !gone(to))
                {
                    next.Push(to);
                }
            }
        }
        return reached;
    }

    /// <summary>Each type's retained bytes in a graph of these edges, root objects, types and sizes.</summary>
    private static long[] TypeRetained(int count, (int From, int To)[] edges, int[] roots, int[] types, long[] sizes, HeapGraph.Steps? steps = null, int typeCount = 4)
    {
        int[] edgeStart = new int[count + 1];
        foreach ((int from, int _) in edges)
        {
            edgeStart[from + 1]++;
        }
        for (int i = 0; i < count; i++)
        {
            edgeStart[i + 1] += edgeStart[i];
        }
        int[] edgeTarget = new int[edges.Length];
        int[] filled = new int[count];
        foreach ((int from, int to) in edges)
        {
            edgeTarget[edgeStart[from] + filled[from]++] = to;
        }
        return HeapGraph.Dominators.Of(count, edgeStart, edgeTarget, roots, sizes, types, typeCount, CancellationToken.None, steps).TypeRetained;
    }
}
