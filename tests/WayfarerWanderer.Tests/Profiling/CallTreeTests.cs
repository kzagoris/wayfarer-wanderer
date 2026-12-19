using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Call trees merge by method, not by line. Weights stay 64-bit. A recursive method counts once per sample.
/// An interval keeps only the samples taken inside it.</summary>
public sealed class CallTreeTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly JvmMethodId Foo = Method("app/App", "foo");
    private static readonly JvmMethodId Bar = Method("app/App", "bar");
    private static readonly JvmMethodId ValueOf = Method("java/lang/String", "valueOf", "(I)Ljava/lang/String;");
    private static readonly JvmMethodId TextOf = Method("java/lang/Object", "toString");
    private static readonly JvmMethodId ParseA = Method("app/App", "parse", "(Ljava/lang/String;)I");
    private static readonly JvmMethodId ParseB = Method("app/App", "parse", "(I)I");

    [Fact]
    public void MethodsStayApartByIdentityAndWeightsStayWide()
    {
        JvmProfileSnapshot snapshot = Run(
            (1, 5_000_000_000, [At(ParseA, 4), At(Foo)]),
            (1, 5_000_000_000, [At(ParseB, 9), At(Foo)]),
            (1, 2, [At(ParseA, 8), At(Foo)]));

        CallNode foo = Assert.Single(Assert.Single(snapshot.CallTree.Ordered).Ordered);
        Assert.Equal(10_000_000_002, foo.Total);
        Assert.Equal(2, foo.Ordered.Count);
        Assert.Contains(foo.Ordered, node => node.Method == ParseA && node.Total == 5_000_000_002);
        Assert.Contains(foo.Ordered, node => node.Method == ParseB && node.Total == 5_000_000_000);
        HotSpot parseA = Assert.Single(snapshot.HotSpots, spot => spot.Method == ParseA);
        Assert.Equal(5_000_000_002, parseA.Self);
        Assert.Equal(4, parseA.Location!.Value.Line);
    }

    [Fact]
    public void ARecursiveMethodCountsOncePerSample()
    {
        JvmProfileSnapshot snapshot = Run((1, 7, [At(Foo, 3), At(Foo, 2), At(Foo, 1), At(Bar)]));

        HotSpot foo = Assert.Single(snapshot.HotSpots, spot => spot.Method == Foo);
        Assert.Equal((7, 7), (foo.Self, foo.Total));
        HotSpot bar = Assert.Single(snapshot.HotSpots, spot => spot.Method == Bar);
        Assert.Equal((0, 7), (bar.Self, bar.Total));

        CallNode folded = snapshot.WithView(false, true, Cancel).CallTree;
        CallNode thread = Assert.Single(folded.Ordered);
        CallNode caller = Assert.Single(thread.Ordered);
        CallNode once = Assert.Single(caller.Ordered);
        Assert.Equal(Foo, once.Method);
        Assert.Empty(once.Ordered);
        Assert.Equal(7, once.Self);
    }

    [Fact]
    public void WithinKeepsOnlySamplesInTheInterval()
    {
        JvmProfileSnapshot snapshot = Run(
            (0, 1, [At(Foo)]),
            (10, 4, [At(Bar)]),
            (20, 8, [At(Foo)]));

        JvmProfileSnapshot slice = snapshot.Within(10, 15, Cancel);
        Assert.Equal(4, slice.Weight);
        Assert.Equal(Bar, Assert.Single(slice.HotSpots).Method);
        Assert.Equal(13, snapshot.Within(0, 20, Cancel).Weight);
        Assert.Equal(0, snapshot.Within(21, 30, Cancel).Weight);
        Assert.Equal(13, snapshot.Weight);
    }

    [Fact]
    public void BackTracesAndMergedCalleesRootAtTheMethod()
    {
        JvmProfileSnapshot snapshot = Run(
            (1, 3, [At(Bar), At(Foo), At(Method("app/App", "main"))]),
            (1, 5, [At(Method("app/App", "other")), At(Foo), At(Method("app/App", "start"))]));

        CallNode back = snapshot.BackTraces(Foo, Cancel);
        Assert.Equal(8, back.Total);
        Assert.Equal(["main", "start"], back.Ordered.Select(node => node.Method!.Value.MethodName).OrderBy(name => name, StringComparer.Ordinal));
        CallNode callees = snapshot.MergedCallees(Foo, Cancel);
        Assert.Equal(["bar", "other"], callees.Ordered.Select(node => node.Method!.Value.MethodName).OrderBy(name => name));
    }

    [Fact]
    public void LibraryFramesCollapseWithoutChangingTheRecording()
    {
        JvmProfileSnapshot snapshot = Run((1, 9, [At(Bar), At(TextOf), At(ValueOf), At(Foo)]));
        Assert.Contains(Names(snapshot.CallTree), name => name.Contains("valueOf", StringComparison.Ordinal));

        JvmProfileSnapshot collapsed = snapshot.WithView(true, false, Cancel);
        string[] names = [.. Names(collapsed.CallTree)];
        Assert.Contains("Library frames", names);
        Assert.Contains(names, name => name.Contains("foo", StringComparison.Ordinal));
        Assert.Contains(names, name => name.Contains("bar", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("valueOf", StringComparison.Ordinal));
        Assert.Equal(9, collapsed.Weight);
        Assert.Contains(Names(snapshot.CallTree), name => name.Contains("valueOf", StringComparison.Ordinal));
    }

    [Fact]
    public void AllocationBytesAreNotRoundedToAKilobyte()
    {
        ProfileRecording recording = Recording([(0, 1, 17, [At(Foo)])], ProfileMetricKind.AllocatedBytes, "app.Widget");
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal(17, snapshot.For(ProfileMetricKind.AllocatedBytes, Cancel).Weight);
        AllocationTypeSummary type = Assert.Single(snapshot.Allocations);
        Assert.Equal(("app.Widget", 17L, 1L), (type.TypeName, type.Bytes, type.Count));
    }

    [Fact]
    public void EstimatedAllocationsAreDroppedWhenADirectWeightIsPresent()
    {
        List<ProfileSample> samples =
        [
            new(0, 1, 0, ProfileMetricKind.AllocatedBytes, 100, false, false),
            new(1, 1, 0, ProfileMetricKind.AllocatedBytes, 50_000, false, false),
        ];
        ProfileRecording recording = new("", false, 0, 0, 0, 0, 0, 0, [], [At(Foo)], [[]], samples, ["a", "b"], [true, false], [], [], []);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal(50_000, snapshot.For(ProfileMetricKind.AllocatedBytes, Cancel).Weight);
        Assert.Equal("b", Assert.Single(snapshot.Allocations).TypeName);
    }

    [Fact]
    public void AZeroWeightNodeDoesNotDivideTheFlameRow()
    {
        JvmProfileSnapshot snapshot = Run((1, 0, [At(Foo), At(Bar)]));
        List<(CallNode Node, double X, double Width, double Y)> laid = [];
        FlameBars.Lay(snapshot.CallTree, 400, 0, 200, 20, laid, new Stack<(CallNode, double, double, double)>(), []);
        Assert.NotEmpty(laid);
    }

    [Fact]
    public void ADeepStackIsLaidOutWithoutTheThreadStack()
    {
        const int Deep = 20_000;
        JvmExecutionLocation[] frames = [.. Enumerable.Range(0, Deep).Select(i => At(Method("app/App", "step" + (i % 3))))];
        JvmProfileSnapshot snapshot = Run((1, 4, frames));
        CallNode thread = Assert.Single(snapshot.CallTree.Ordered);
        List<(CallNode, double, double, double)> laid = [];
        int rows = FlameBars.Rows(thread, new Stack<(CallNode, int)>());
        FlameBars.Lay(thread, 800, 0, (Deep + 2) * 20, 20, laid, new Stack<(CallNode, double, double, double)>(), []);
        Assert.True(rows > Deep / 2);
        Assert.True(laid.Count > Deep / 2);
    }

    [Fact]
    public void AnIntervalsSamplesAreTheOnesInsideItBothEndsIncluded()
    {
        JvmProfileSnapshot snapshot = Run((0, 1, [At(Foo)]), (10, 4, [At(Bar)]), (20, 8, [At(Foo)]));

        Assert.Equal([1L, 4L], snapshot.Within(0, 10, Cancel).Samples.Select(sample => sample.Weight));
        Assert.Equal([4L], snapshot.WithinNanos(1, 19_999_999, Cancel).Samples.Select(sample => sample.Weight));
        Assert.Equal([8L], snapshot.WithinNanos(10_000_001, 20_000_000, Cancel).Samples.Select(sample => sample.Weight));
        Assert.Equal(3, snapshot.Samples.Count);
        Assert.Same(snapshot, snapshot.Within(0, 10, Cancel).Whole);
    }

    [Fact]
    public void AWaitIsCountedForThePartOfItInTheInterval()
    {
        // 10 ms to 30 ms.
        ProfileRecording recording = new("", false, 0, 0, 0, 0, 0, 0, [], [At(Foo)], [[0]],
            [new(0, 1, 0, ProfileMetricKind.ContentionNs, 0, false, false), new(10_000_000, 1, 0, ProfileMetricKind.ContentionNs, 20_000_000, false, false)],
            [null, null], [false, false], [], [], []);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal(30_000_000, snapshot.EndNs);

        JvmProfileSnapshot end = snapshot.Within(25, 40, Cancel);
        Assert.Equal(5_000_000, end.Weight);
        Assert.Equal(20_000_000, Assert.Single(end.Samples).Weight);
        Assert.Equal(5_000_000, Assert.Single(end.HotSpots).Self);
        Assert.Equal(3_000_000, snapshot.Within(12, 15, Cancel).Weight);
        Assert.Equal(0, snapshot.Within(1, 9, Cancel).Weight);
        Assert.Equal(new LaneMark(10_000_000, 20_000_000), snapshot.Lanes.Single().Marks[1]);
    }

    [Fact]
    public void ACollectionReachingIntoAnIntervalIsListedWholeAndCountedForItsPart()
    {
        GcId id = new(1);
        GcCollection collection = new(id, "G1Old", "System.gc()", 10_000_000, 20_000_000, 20_000_000, 100, 50);
        GcPhasePause[] pauses = [new(id, "Pause Full", 10_000_000, 20_000_000), new(id, "Mark", 12_000_000, 5_000_000)];
        ProfileRecording recording = new("", false, 0, 0, 0, 0, 0, 0, [], [At(Foo)], [[0]],
            [new(0, 1, 0, ProfileMetricKind.ExecutionSamples, 1, false, false)], [null], [false], [collection], pauses,
            [new JfrEventTypeSummary("a.B", "B", 1, 20_000_000, [new JfrEventEntry(10_000_000, 1, 20_000_000, "")])]);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal((20_000_000, 20_000_000), (snapshot.Gc.PausedNs, snapshot.Gc.CollectorNs));

        JvmProfileSnapshot part = snapshot.Within(14, 16, Cancel);
        Assert.Equal(collection, Assert.Single(part.Gc.Collections));
        Assert.Equal(pauses, part.Gc.Pauses);
        Assert.Equal((2_000_000, 2_000_000), (part.Gc.PausedNs, part.Gc.CollectorNs));
        JfrEventTypeSummary type = Assert.Single(part.Events);
        Assert.Equal(2_000_000, type.TotalDurationNs);
        Assert.Equal(20_000_000, Assert.Single(type.Rows).DurationNs);

        Assert.Equal(["Pause Full"], snapshot.Within(18, 40, Cancel).Gc.Pauses.Select(pause => pause.Name));
        Assert.Empty(snapshot.Within(0, 9, Cancel).Gc.Collections);
        Assert.Empty(snapshot.Within(0, 9, Cancel).Events);
    }

    [Fact]
    public void LostSamplesBelongToTheirIntervalAndAChangingPeriodIsARange()
    {
        ProfileSample Cpu(long ms, bool biased = false, bool failed = false) => new(ms * 1_000_000, 1, 0, ProfileMetricKind.CpuTimeSamples, 1, biased, failed);
        ProfileRecording recording = new("", false, 0, 0, 0, 0, 0, 2, [], [At(Foo)], [[0]], [Cpu(0, biased: true), Cpu(10), Cpu(20, failed: true)],
            [null, null, null], [false, false, false], [], [], [], [new LostSamples(5_000_000, 7), new LostSamples(15_000_000, 30)], [10_000_000, 10_000_000, 20_000_000]);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);

        ProfileSampleQuality quality = snapshot.Series!.Value.Quality;
        Assert.Equal((39, 1, 1), (quality.LostCount, quality.BiasedCount, quality.FailedCount));
        Assert.Null(snapshot.Series.Value.SamplingPeriod);
        Assert.Equal((TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)), snapshot.CpuSamplingPeriods);

        ProfileSeries first = snapshot.Within(0, 10, Cancel).Series!.Value;
        Assert.Equal((7, 1, 0), (first.Quality.LostCount, first.Quality.BiasedCount, first.Quality.FailedCount));
        Assert.Equal(TimeSpan.FromMilliseconds(10), first.SamplingPeriod);
        Assert.Equal(30, snapshot.Within(12, 20, Cancel).Series!.Value.Quality.LostCount);
    }

    [Fact]
    public void AMethodsLineIsItsHeaviestAndATieIsTheSameEachTime()
    {
        // Line 9 was met once and weighs most; line 4 was met most often.
        JvmProfileSnapshot snapshot = Run((1, 2, [At(Foo, 4)]), (1, 2, [At(Foo, 4)]), (1, 10, [At(Foo, 9)]));
        Assert.Equal(9, Assert.Single(snapshot.HotSpots).Location!.Value.Line);
        Assert.Equal(9, snapshot.CallTree.Ordered[0].Ordered[0].HotLocation!.Value.Line);

        int one = Run((1, 5, [At(Foo, 7)]), (1, 5, [At(Foo, 3)])).HotSpots[0].Location!.Value.Line;
        int other = Run((1, 5, [At(Foo, 3)]), (1, 5, [At(Foo, 7)])).HotSpots[0].Location!.Value.Line;
        Assert.Equal(one, other);
    }

    [Fact]
    public void AnAllocationsCallersEachKeepALineOfTheirOwn()
    {
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(Recording(
            [(0, 1, 100, [At(Foo, 5), At(Bar, 50)]), (1, 1, 900, [At(Foo, 6), At(Bar, 60)])], ProfileMetricKind.AllocatedBytes, "app.Widget"), Cancel);

        CallNode type = Assert.Single(snapshot.Allocations).BackTraces;
        Assert.Null(type.HotLocation);
        CallNode foo = Assert.Single(type.Ordered);
        Assert.Equal((Foo, 6), (foo.HotLocation!.Value.Method, foo.HotLocation.Value.Line));
        CallNode bar = Assert.Single(foo.Ordered);
        Assert.Equal((Bar, 60), (bar.HotLocation!.Value.Method, bar.HotLocation.Value.Line));
    }

    [Fact]
    public void ARecursiveMethodsCallersAndCalleesCountASampleOnce()
    {
        JvmMethodId main = Method("app/App", "main");
        JvmMethodId leaf = Method("app/App", "leaf");
        // main → foo → foo → foo → leaf
        JvmProfileSnapshot direct = Run((1, 6, [At(leaf), At(Foo), At(Foo), At(Foo), At(main)]));
        CallNode callers = direct.BackTraces(Foo, Cancel);
        Assert.Equal(6, callers.Total);
        Assert.Equal((main, 6L), (Assert.Single(callers.Ordered).Method!.Value, callers.Ordered[0].Total));
        CallNode callees = direct.MergedCallees(Foo, Cancel);
        Assert.Equal(6, callees.Total);
        Assert.Equal((Foo, 6L), (Assert.Single(callees.Ordered).Method!.Value, callees.Ordered[0].Total));

        // main → foo → bar → foo → bar
        JvmProfileSnapshot mutual = Run((1, 4, [At(Bar), At(Foo), At(Bar), At(Foo), At(main)]));
        Assert.Equal((4L, 4L), (mutual.BackTraces(Bar, Cancel).Total, mutual.MergedCallees(Bar, Cancel).Total));
        CallNode foo = Assert.Single(mutual.BackTraces(Bar, Cancel).Ordered);
        Assert.Equal((Foo, 4L), (foo.Method!.Value, foo.Total));
        Assert.Equal(main, Assert.Single(foo.Ordered).Method);
        Assert.Equal([Foo, Bar, Foo, Bar], Path(mutual.MergedCallees(Foo, Cancel)).Select(node => node.Method!.Value));

        static IEnumerable<CallNode> Path(CallNode node)
        {
            for (CallNode? at = node; at is not null; at = at.Ordered.FirstOrDefault())
            {
                yield return at;
            }
        }
    }

    [Fact]
    public void AGivenUpViewStops()
    {
        using CancellationTokenSource given = new();
        given.Cancel();
        ProfileRecording recording = Recording([(0, 1, 17, [At(Foo)])], ProfileMetricKind.ExecutionSamples, null);
        Assert.Throws<OperationCanceledException>(() => JvmProfileSnapshot.From(recording, given.Token));
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Throws<OperationCanceledException>(() => snapshot.WithView(true, true, given.Token));
        Assert.Throws<OperationCanceledException>(() => snapshot.BackTraces(Foo, given.Token));
    }

    [Fact]
    public void SelectingAGapBetweenGcPausesReportsZeroPauseTime()
    {
        // A 10 ms concurrent GC collection with two 1 ms STW pauses at [0..1 ms] and [9..10 ms].
        GcId id = new(7);
        ProfileRecording recording = new(
            "gc.jfr", false, 0, 0, 0, 0, 0, 0,
            [new ProfileThread(1, "main", false)],
            [At(Foo)], [[0]],
            [new ProfileSample(0, 1, 0, ProfileMetricKind.ExecutionSamples, 1, false, false), new ProfileSample(10_000_000, 1, 0, ProfileMetricKind.ExecutionSamples, 1, false, false)],
            [null, null], [false, false],
            [new GcCollection(id, "G1 Concurrent", "Metadata", 0, 10_000_000, 2_000_000, 1024, 512)],
            [
                new GcPhasePause(id, "Initial Mark", 0, 1_000_000),
                new GcPhasePause(id, "Remark", 9_000_000, 1_000_000),
            ],
            []);
        JvmProfileSnapshot whole = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal(2_000_000, whole.Gc.PausedNs);

        // Selecting [3 ms..6 ms] overlaps the concurrent collection, but lies strictly in the gap between pauses.
        JvmProfileSnapshot gap = whole.Within(3, 6, Cancel);
        Assert.Single(gap.Gc.Collections);
        Assert.Empty(gap.Gc.Pauses);
        Assert.Equal(3_000_000, gap.Gc.CollectorNs);
        Assert.Equal(0, gap.Gc.PausedNs);
    }

    [Fact]
    public void NativeMallocSurvivesAlongsideJavaAllocationSamples()
    {
        ProfileRecording recording = new(
            "mixed.jfr", false, 0, 0, 0, 0, 0, 0,
            [new ProfileThread(1, "main", false)],
            [At(Foo)], [[0]],
            [
                new ProfileSample(0, 1, 0, ProfileMetricKind.AllocatedBytes, 1024, false, false),
                new ProfileSample(1_000_000, 1, 0, ProfileMetricKind.AllocatedBytes, 2048, false, false),
                new ProfileSample(2_000_000, 1, 0, ProfileMetricKind.AllocatedBytes, 4096, false, false),
            ],
            ["app.Widget", "app.TlabWidget", "malloc (native)"],
            [false, true, true],
            [], [], [],
            sampleAllocationOrigins: [AllocationOrigin.JavaSampled, AllocationOrigin.JavaEstimated, AllocationOrigin.NativeMalloc]);

        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);
        Assert.Equal([("malloc (native)", 4096L), ("app.Widget", 1024L)],
            snapshot.Allocations.Select(row => (row.TypeName, row.Bytes)));
        Assert.Equal(5120L, snapshot.AllocatedBytes);
    }

    [Fact]
    public void AllocationTotalSurvivesTruncatingNewTypes()
    {
        ProfileRecording recording = new("small.jfr", false, 0, 0, 0, 0, 0, 0, [], [], [[]],
            [new(0, 1, 0, ProfileMetricKind.AllocatedBytes, 10, false, false),
             new(1, 1, 0, ProfileMetricKind.AllocatedBytes, 90, false, false)],
            ["A", "B"], [true, true], [], [], []);
        JvmProfileSnapshot capped = JvmProfileSnapshot.From(recording, maxAggregateNodes: 1, Cancel);
        Assert.True(capped.NodesTruncated);
        Assert.Equal(100, capped.AllocatedBytes);
        Assert.Equal(capped.Weight, capped.AllocatedBytes);
    }

    [Fact]
    public void AggregateNodeBudgetCapsDerivedTreesAndPreservesTotalWeight()
    {
        JvmMethodId m1 = Method("app/A", "f1");
        JvmMethodId m2 = Method("app/A", "f2");
        JvmMethodId m3 = Method("app/A", "f3");
        // 10 distinct threads sharing a 3-frame stack would normally create 40 nodes; cap at 8 nodes.
        ProfileRecording recording = Recording(
            Enumerable.Range(1, 10).Select(t => ((long)t, (long)t, 1L, new[] { At(m3), At(m2), At(m1) })),
            ProfileMetricKind.ExecutionSamples, null);

        JvmProfileSnapshot capped = JvmProfileSnapshot.From(recording, maxAggregateNodes: 8, Cancel);
        Assert.True(capped.NodesTruncated);
        Assert.Equal(10L, capped.CallTree.Total);
        Assert.InRange(Names(capped.CallTree).Count(), 1, 9); // root + at most 8 created nodes
        Assert.Equal(10, capped.Lanes.Count);
        Assert.All(capped.Lanes, lane => Assert.Equal(1L, lane.Weight));
    }

    private static IEnumerable<string> Names(CallNode node)
    {
        Stack<CallNode> left = new();
        left.Push(node);
        while (left.TryPop(out CallNode? at))
        {
            yield return at.Name;
            foreach (CallNode child in at.Ordered)
            {
                left.Push(child);
            }
        }
    }

    private static JvmProfileSnapshot Run(params (long Thread, long Weight, JvmExecutionLocation[] LeafFirst)[] rows) =>
        JvmProfileSnapshot.From(Recording(rows.Select((row, index) => (index * 10L, row.Thread, row.Weight, row.LeafFirst)), ProfileMetricKind.ExecutionSamples, null), Cancel);

    private static ProfileRecording Recording(IEnumerable<(long Ms, long Thread, long Weight, JvmExecutionLocation[] LeafFirst)> rows, ProfileMetricKind kind, string? type)
    {
        FrameTable frames = new();
        Dictionary<int[], int> stacks = new(StackComparer.Instance);
        List<int[]> stackList = [];
        List<ProfileSample> samples = [];
        List<string?> types = [];
        List<bool> estimated = [];
        foreach ((long ms, long thread, long weight, JvmExecutionLocation[] leafFirst) in rows)
        {
            int[] ids = new int[leafFirst.Length];
            for (int i = 0; i < leafFirst.Length; i++)
            {
                ids[i] = frames.Number(leafFirst[i]);
            }
            if (!stacks.TryGetValue(ids, out int stack))
            {
                stack = stackList.Count;
                stackList.Add(ids);
                stacks[ids] = stack;
            }
            samples.Add(new ProfileSample(ms * 1_000_000, thread, stack, kind, weight, false, false));
            types.Add(type);
            estimated.Add(false);
        }
        return new ProfileRecording("", false, 0, 0, 0, 0, 0, 0, [], frames.Frames, stackList, samples, types, estimated, [], [], []);
    }

    private static JvmMethodId Method(string cls, string name, string descriptor = "()V") => new(0, cls, name, descriptor);

    private static JvmExecutionLocation At(JvmMethodId method, int line = 1) => new(method, line, 0, null);
}
