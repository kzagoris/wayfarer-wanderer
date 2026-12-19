// From Passenger ebfb2ddc0514 src/Passenger.Profiler/Snapshot.cs, MIT (notices/Passenger/LICENSE): call-tree
// aggregation, recursion-safe hot spots, FrameTable, StackComparer and interval slicing. Weights are 64-bit. A
// method's line is not part of the call-tree key. Interval slicing reads the samples' own timestamps, and cuts what
// lasts (contention, collections, pauses) at the interval's ends.
using System.Globalization;
using System.Runtime.InteropServices;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A node of the call tree: a method called along one path, with the weight of samples that found it
/// (<see cref="Total"/>) and that found it and nothing deeper (<see cref="Self"/>). Children are told apart by
/// <see cref="JvmMethodId"/>, never by line. Most nodes have one child, kept without a table.</summary>
public sealed class CallNode
{
    private readonly ChildKey key;
    private CallNode? only;
    private Dictionary<ChildKey, CallNode>? children;
    private CallNode[]? ordered;
    private Dictionary<JvmExecutionLocation, long>? locations;
    private JvmExecutionLocation? hot;

    private CallNode(string name, JvmMethodId? method, bool library, bool collapsedLibrary, CallNode? parent, ChildKey key)
    {
        Name = name;
        Method = method;
        IsLibrary = library;
        IsCollapsedLibrary = collapsedLibrary;
        Parent = parent;
        this.key = key;
    }

    /// <summary>A root named <paramref name="name"/>: all threads, an allocated type, or the method a contextual tree is of.</summary>
    internal static CallNode Root(string name, JvmMethodId? method = null) => new(name, method, false, false, null, default);

    /// <summary>How the row is labelled.</summary>
    public string Name { get; }

    /// <summary>The method, or null for a thread, the root, or a collapsed library run.</summary>
    public JvmMethodId? Method { get; }

    /// <summary>Whether the frame is JDK or Kotlin runtime code.</summary>
    public bool IsLibrary { get; }

    /// <summary>Whether this node stands for a run of library frames folded into one.</summary>
    public bool IsCollapsedLibrary { get; }

    /// <summary>The caller, or null at the root.</summary>
    public CallNode? Parent { get; }

    /// <summary>Weight of samples that passed through this node. A recursive method counts once per sample.</summary>
    public long Total { get; internal set; }

    /// <summary>Weight of samples that stopped in this node.</summary>
    public long Self { get; internal set; }

    /// <summary>Where in its own method most of the weight noted on this node ran. Null for a thread, a collapsed library
    /// run, or a node nothing was noted on.</summary>
    public JvmExecutionLocation? HotLocation => hot ??= locations is null ? null : Heaviest(locations);

    /// <summary>The children, the heaviest first.</summary>
    public IReadOnlyList<CallNode> Ordered => ordered ??= children is not null ? Sorted(children) : only is not null ? [only] : [];

    internal CallNode Child(JvmMethodId method, NodeBudget? budget = null)
    {
        ChildKey key = new(false, method, "");
        return Take(key, budget, () => new CallNode(JvmProfiledNames.MethodSignature(method), method, JvmProfiledNames.IsLibraryFrame(method.BinaryClassName), false, this, key));
    }

    internal CallNode CollapsedLibrary(NodeBudget? budget = null)
    {
        ChildKey key = new(true, default, "library");
        return Take(key, budget, () => new CallNode("Library frames", null, true, true, this, key));
    }

    internal CallNode ChildNamed(string label, string name, NodeBudget? budget = null)
    {
        ChildKey key = new(true, default, label);
        return Take(key, budget, () => new CallNode(name, null, false, false, this, key));
    }

    /// <summary>Adds weight that ran at <paramref name="location"/>. A location of another method is not this node's and
    /// is left out.</summary>
    internal void Note(JvmExecutionLocation location, long weight)
    {
        if (Method != location.Method)
        {
            return;
        }
        locations ??= [];
        locations[location] = JvmProfileSnapshot.Saturating(locations.GetValueOrDefault(location), weight);
        hot = null;
    }

    /// <summary>The location with the most weight. Of two alike, one that names a line before one that names none, then
    /// the earlier line, the earlier bytecode, and the source file by name, so the order samples came in never decides.</summary>
    internal static JvmExecutionLocation Heaviest(Dictionary<JvmExecutionLocation, long> locations) =>
        locations.OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key.Line < 0)
            .ThenBy(pair => pair.Key.Line)
            .ThenBy(pair => pair.Key.BytecodeIndex)
            .ThenBy(pair => pair.Key.SourceFile, StringComparer.Ordinal)
            .First().Key;

    private CallNode Take(ChildKey key, NodeBudget? budget, Func<CallNode> make)
    {
        if (children is null && only is not null && KeyOf(only) == key)
        {
            return only;
        }
        if (children is not null && children.TryGetValue(key, out CallNode? existing))
        {
            return existing;
        }
        if (budget is not null && !budget.TryTake())
        {
            return this;
        }
        if (children is null && only is null)
        {
            return only = make();
        }
        if (children is null)
        {
            children = new() { [KeyOf(only!)] = only! };
            only = null;
        }
        CallNode child = make();
        children[key] = child;
        ordered = null;
        return child;
    }

    private static ChildKey KeyOf(CallNode node) => node.key;

    private static CallNode[] Sorted(Dictionary<ChildKey, CallNode> children)
    {
        CallNode[] sorted = [.. children.Values];
        Array.Sort(sorted, static (a, b) => a.Total != b.Total ? b.Total.CompareTo(a.Total) : string.CompareOrdinal(a.Name, b.Name));
        return sorted;
    }

    private readonly record struct ChildKey(bool Synthetic, JvmMethodId Method, string Label);
}

/// <summary>A method's share of one series, all threads together. <see cref="Total"/> counts the method once per sample
/// however many times it recurses. <see cref="Self"/> is the weight of samples that stopped in it. The line is
/// <see cref="Location"/>, not part of which method this is.</summary>
public sealed record HotSpot(JvmMethodId Method, long Self, long Total, JvmExecutionLocation? Location)
{
    /// <summary>The method as a list shows it.</summary>
    public string Name => JvmProfiledNames.MethodSignature(Method);
}

/// <summary>An allocated type: bytes and how many samples named it, and the stacks that allocated it (the allocating
/// method first, its callers below).</summary>
public sealed record AllocationTypeSummary(string TypeName, long Bytes, long Count, CallNode BackTraces);

/// <summary>The collections and pauses in a recording, or those that reach into the interval a view is showing, each as it
/// was recorded. <see cref="PausedNs"/> and <see cref="CollectorNs"/> are the time paused and the collectors' time, and for
/// an interval only the parts of them inside it.</summary>
public sealed record GcSummary(IReadOnlyList<GcCollection> Collections, IReadOnlyList<GcPhasePause> Pauses, long PausedNs, long CollectorNs);

/// <summary>One JFR event type: how many times it was recorded, how long those lasted (in an interval, the parts inside
/// it), and a bounded set of rows.</summary>
public sealed record JfrEventTypeSummary(string Type, string Label, long Count, long TotalDurationNs, IReadOnlyList<JfrEventEntry> Rows);

/// <summary>One recorded event, enough for the Events tab to show it.</summary>
public sealed record JfrEventEntry(long TimestampNanos, long? ThreadId, long DurationNs, string Fields);

/// <summary>A thread the recording named.</summary>
public sealed record ProfileThread(long JavaThreadId, string Name, bool Virtual);

/// <summary>One sample on a thread's lane: when it was taken, and how long it lasted where its series is one of time.</summary>
public readonly record struct LaneMark(long StartNs, long DurationNs)
{
    public long EndNs => JvmProfileSnapshot.Saturating(StartNs, DurationNs);
}

/// <summary>One thread's samples of the series being shown, in time order, for the timeline.</summary>
public sealed record ThreadLane(long ThreadId, string Name, bool Virtual, long Weight, IReadOnlyList<LaneMark> Marks);

/// <summary>CPU-time samples the recorder dropped (<c>jdk.CPUTimeSamplesLost</c>), and when it said so.</summary>
public readonly record struct LostSamples(long TimestampNanos, long Count);

/// <summary>Where an allocation sample came from, so overlapping Java heap allocation families
/// (<c>jdk.ObjectAllocationSample</c> vs TLAB/live-object events) can be deduplicated without dropping native
/// <c>profiler.Malloc</c> samples.</summary>
public enum AllocationOrigin : byte
{
    None = 0,
    JavaSampled = 1,
    JavaEstimated = 2,
    NativeMalloc = 3,
}

/// <summary>Bounds how many nodes a derived tree creates so a shared stack table fanned out across thousands of
/// threads or allocation types cannot exhaust memory.</summary>
internal sealed class NodeBudget(int maxNodes)
{
    public int Remaining { get; private set; } = maxNodes;

    public bool Hit { get; private set; }

    public bool TryTake()
    {
        if (Remaining <= 0)
        {
            Hit = true;
            return false;
        }
        Remaining--;
        return true;
    }
}

/// <summary>What a JFR read produced, before a view chooses a series or an interval. Lists are kept as given. Times are
/// nanoseconds from the recording's start.</summary>
public sealed class ProfileRecording
{
    private readonly Dictionary<long, ProfileThread> threadsById = [];
    private readonly bool[] libraryFrames;

    /// <param name="cpuSamplesLost">CPU-time samples lost that no record in <paramref name="lost"/> counts.</param>
    /// <param name="lost">The records of CPU-time samples lost, each at its own time.</param>
    /// <param name="samplePeriodsNs">The sampling period each sample was taken at, 0 where it named none, in the samples'
    /// order; null where none did.</param>
    public ProfileRecording(
        string path,
        bool truncated,
        long droppedFrames,
        long droppedStacks,
        long droppedSamples,
        long droppedEvents,
        long droppedStrings,
        long cpuSamplesLost,
        IReadOnlyList<ProfileThread> threads,
        IReadOnlyList<JvmExecutionLocation> frames,
        IReadOnlyList<int[]> stacks,
        IReadOnlyList<ProfileSample> samples,
        IReadOnlyList<string?> sampleTypes,
        IReadOnlyList<bool> sampleEstimated,
        IReadOnlyList<GcCollection> collections,
        IReadOnlyList<GcPhasePause> pauses,
        IReadOnlyList<JfrEventTypeSummary> events,
        IReadOnlyList<LostSamples>? lost = null,
        IReadOnlyList<long>? samplePeriodsNs = null,
        IReadOnlyList<AllocationOrigin>? sampleAllocationOrigins = null,
        long durationNs = 0)
    {
        Path = path ?? string.Empty;
        Truncated = truncated;
        DroppedFrames = NonNegative(droppedFrames);
        DroppedStacks = NonNegative(droppedStacks);
        DroppedSamples = NonNegative(droppedSamples);
        DroppedEvents = NonNegative(droppedEvents);
        DroppedStrings = NonNegative(droppedStrings);
        CpuSamplesLost = NonNegative(cpuSamplesLost);
        Threads = threads ?? throw new ArgumentNullException(nameof(threads));
        Frames = frames ?? throw new ArgumentNullException(nameof(frames));
        Stacks = stacks ?? throw new ArgumentNullException(nameof(stacks));
        Samples = samples ?? throw new ArgumentNullException(nameof(samples));
        SampleTypes = sampleTypes ?? throw new ArgumentNullException(nameof(sampleTypes));
        SampleEstimated = sampleEstimated ?? throw new ArgumentNullException(nameof(sampleEstimated));
        SampleAllocationOrigins = sampleAllocationOrigins ?? DeriveOrigins(samples, sampleEstimated);
        Collections = collections ?? throw new ArgumentNullException(nameof(collections));
        Pauses = pauses ?? throw new ArgumentNullException(nameof(pauses));
        Events = events ?? throw new ArgumentNullException(nameof(events));
        Lost = lost ?? [];
        SamplePeriodsNs = samplePeriodsNs ?? [];
        foreach (ProfileThread thread in threads)
        {
            threadsById[thread.JavaThreadId] = thread;
        }
        libraryFrames = [.. frames.Select(frame => JvmProfiledNames.IsLibraryFrame(frame.Method.BinaryClassName))];
        EndNs = Math.Max(NonNegative(durationNs), MeasureEnd());
    }

    public string Path { get; }

    public bool Truncated { get; }

    public long DroppedFrames { get; }

    public long DroppedStacks { get; }

    public long DroppedSamples { get; }

    public long DroppedEvents { get; }

    public long DroppedStrings { get; }

    /// <summary>CPU-time samples lost at no known time. <see cref="Lost"/> holds the rest.</summary>
    public long CpuSamplesLost { get; }

    public IReadOnlyList<LostSamples> Lost { get; }

    public IReadOnlyList<long> SamplePeriodsNs { get; }

    public IReadOnlyList<ProfileThread> Threads { get; }

    public IReadOnlyList<JvmExecutionLocation> Frames { get; }

    public IReadOnlyList<int[]> Stacks { get; }

    public IReadOnlyList<ProfileSample> Samples { get; }

    public IReadOnlyList<string?> SampleTypes { get; }

    public IReadOnlyList<bool> SampleEstimated { get; }

    public IReadOnlyList<AllocationOrigin> SampleAllocationOrigins { get; }

    public IReadOnlyList<GcCollection> Collections { get; }

    public IReadOnlyList<GcPhasePause> Pauses { get; }

    public IReadOnlyList<JfrEventTypeSummary> Events { get; }

    /// <summary>Recording duration including quiet edges, at least as long as its events.</summary>
    public long EndNs { get; }

    /// <summary>Drops overlapping estimated Java allocation samples (TLAB / live-object) when the recording also has
    /// <c>jdk.ObjectAllocationSample</c> events, while preserving disjoint native <c>profiler.Malloc</c> allocations.</summary>
    public ProfileRecording WithoutDoubleCountedAllocations()
    {
        bool javaSampled = false;
        for (int i = 0; i < Samples.Count && !javaSampled; i++)
        {
            javaSampled = Samples[i].Kind == ProfileMetricKind.AllocatedBytes && OriginAt(i) == AllocationOrigin.JavaSampled;
        }
        int[] kept = !javaSampled ? [] : [.. Enumerable.Range(0, Samples.Count)
            .Where(i => Samples[i].Kind != ProfileMetricKind.AllocatedBytes || OriginAt(i) != AllocationOrigin.JavaEstimated)];
        return !javaSampled || kept.Length == Samples.Count ? this
            : new ProfileRecording(Path, Truncated, DroppedFrames, DroppedStacks, DroppedSamples, DroppedEvents, DroppedStrings, CpuSamplesLost,
                Threads, Frames, Stacks, [.. kept.Select(i => Samples[i])], [.. kept.Select(TypeAt)], [.. kept.Select(EstimatedAt)], Collections, Pauses, Events,
                Lost, SamplePeriodsNs.Count == 0 ? null : [.. kept.Select(PeriodAt)], [.. kept.Select(OriginAt)], EndNs);
    }

    /// <summary>What a thread the recording gave no name is called.</summary>
    internal static string Unnamed(long thread) => "Thread " + thread.ToString(CultureInfo.InvariantCulture);

    internal ProfileThread Thread(long id) => threadsById.GetValueOrDefault(id) ?? new ProfileThread(id, Unnamed(id), false);

    internal bool LibraryAt(int frame) => libraryFrames[frame];

    internal bool EstimatedAt(int index) => (uint)index < (uint)SampleEstimated.Count && SampleEstimated[index];

    internal AllocationOrigin OriginAt(int index) =>
        (uint)index < (uint)SampleAllocationOrigins.Count ? SampleAllocationOrigins[index] : AllocationOrigin.None;

    private static AllocationOrigin[] DeriveOrigins(IReadOnlyList<ProfileSample> samples, IReadOnlyList<bool> estimated)
    {
        AllocationOrigin[] origins = new AllocationOrigin[samples.Count];
        for (int i = 0; i < samples.Count; i++)
        {
            if (samples[i].Kind == ProfileMetricKind.AllocatedBytes)
            {
                origins[i] = (uint)i < (uint)estimated.Count && estimated[i] ? AllocationOrigin.JavaEstimated : AllocationOrigin.JavaSampled;
            }
        }
        return origins;
    }

    internal string? TypeAt(int index) => (uint)index < (uint)SampleTypes.Count ? SampleTypes[index] : null;

    internal long PeriodAt(int index) => (uint)index < (uint)SamplePeriodsNs.Count ? SamplePeriodsNs[index] : 0;

    /// <summary>How long a sample lasted: a wait's weight is its time, and every other sample is a moment.</summary>
    internal static long DurationOf(ProfileSample sample) => sample.Kind == ProfileMetricKind.ContentionNs ? sample.Weight : 0;

    private long MeasureEnd()
    {
        long end = 0;
        void Reach(long start, long duration) => end = Math.Max(end, JvmProfileSnapshot.Saturating(start, duration));
        foreach (ProfileSample sample in Samples)
        {
            Reach(sample.TimestampNanos, DurationOf(sample));
        }
        foreach (LostSamples gone in Lost)
        {
            Reach(gone.TimestampNanos, 0);
        }
        foreach (GcCollection collection in Collections)
        {
            Reach(collection.StartTimeNanos, collection.CollectorDurationNs);
        }
        foreach (GcPhasePause pause in Pauses)
        {
            Reach(pause.StartTimeNanos, pause.DurationNs);
        }
        foreach (JfrEventEntry row in Events.SelectMany(type => type.Rows))
        {
            Reach(row.TimestampNanos, row.DurationNs);
        }
        return end;
    }

    private static long NonNegative(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value;
    }
}

/// <summary>One series of a recording, or of an interval of it. The call tree, hot spots and flame graph are this
/// series. Allocations, GC and events stay available beside it. Nothing here is interpolated: a sample counts when its
/// own timestamp falls in the interval, and what lasted (a wait, a collection, a pause, an event) counts for the part of
/// it inside, though it is listed as it was recorded.</summary>
public sealed class JvmProfileSnapshot
{
    private const int KindCount = 6;
    private const long NanosPerMilli = 1_000_000;

    /// <summary>How many samples are taken in between looks at whether the work is still wanted.</summary>
    private const int Stride = 4096;

    private readonly ProfileRecording recording;
    private readonly ProfileMetricKind? metric;
    private readonly int maxAggregateNodes;

    /// <summary>The samples in the interval, by their index; null for every one.</summary>
    private readonly int[]? inside;

    private readonly Lazy<IReadOnlyList<ProfileSample>> samples;

    /// <param name="beside">A view of the same interval, whose parts that depend on nothing else are taken as they are.</param>
    private JvmProfileSnapshot(ProfileRecording recording, ProfileMetricKind? metric, long fromNs, long toNs, bool collapseLibraries, bool foldRecursion,
        JvmProfileSnapshot? whole, JvmProfileSnapshot? beside, int maxAggregateNodes, CancellationToken cancel)
    {
        this.recording = recording;
        this.metric = metric;
        this.maxAggregateNodes = maxAggregateNodes;
        FromNs = fromNs;
        ToNs = toNs;
        LibrariesCollapsed = collapseLibraries;
        RecursionFolded = foldRecursion;
        Whole = whole ?? this;
        inside = beside is not null ? beside.inside : CoversAll ? null : Inside(cancel);
        samples = beside?.samples ?? new(() => inside is null ? recording.Samples : [.. inside.Select(i => recording.Samples[i])]);
        (Available, CpuSamplingPeriods) = beside is not null ? (beside.Available, beside.CpuSamplingPeriods) : Weigh(cancel);
        Series = Available.Where(series => series.Kind == metric).Select(series => (ProfileSeries?)series).FirstOrDefault();
        (CallTree, HotSpots, Lanes, bool treeTruncated) = Build(cancel);
        TreeDepth = Deepest(CallTree, cancel);
        bool allocTruncated;
        if (beside is not null)
        {
            Allocations = beside.Allocations;
            AllocatedBytes = beside.AllocatedBytes;
            allocTruncated = beside.allocationsTruncated;
        }
        else
        {
            (Allocations, allocTruncated) = Allocate(cancel);
            // A tree budget limits detail, never the measured total.
            AllocatedBytes = Available.FirstOrDefault(series => series.Kind == ProfileMetricKind.AllocatedBytes).Weight;
        }
        allocationsTruncated = allocTruncated;
        NodesTruncated = treeTruncated || allocTruncated;
        Gc = beside?.Gc ?? Collect();
        Events = beside?.Events ?? EventRows(cancel);
    }

    private readonly bool allocationsTruncated;

    /// <summary>The whole recording this interval was cut from, or itself.</summary>
    public JvmProfileSnapshot Whole { get; }

    public string Path => recording.Path;

    public bool Truncated => recording.Truncated;

    public long DroppedFrames => recording.DroppedFrames;

    public long DroppedStacks => recording.DroppedStacks;

    public long DroppedSamples => recording.DroppedSamples;

    public long DroppedEvents => recording.DroppedEvents;

    public long DroppedStrings => recording.DroppedStrings;

    /// <summary>Whether building a derived call tree or allocation tree hit <see cref="ProfilingBudgets.MaxAggregateNodes"/>.</summary>
    public bool NodesTruncated { get; }

    /// <summary>The series this view's call tree is built from, or null when the interval has no samples.</summary>
    public ProfileMetricKind? Metric => metric;

    public bool LibrariesCollapsed { get; }

    public bool RecursionFolded { get; }

    /// <summary>The interval, in nanoseconds from the recording's start, both ends included.</summary>
    public long FromNs { get; }

    public long ToNs { get; }

    /// <summary>The recording's end, in nanoseconds from its start.</summary>
    public long EndNs => recording.EndNs;

    /// <summary>The first millisecond at or past the recording's end.</summary>
    public long EndMs => (recording.EndNs / NanosPerMilli) + (recording.EndNs % NanosPerMilli > 0 ? 1 : 0);

    public IReadOnlyList<ProfileSeries> Available { get; }

    public ProfileSeries? Series { get; }

    /// <summary>The shortest and the longest period CPU time was sampled at in the interval; null where no sample named
    /// one. The recorder may change it as it runs, and then <see cref="ProfileSeries.SamplingPeriod"/> is null.</summary>
    public (TimeSpan Shortest, TimeSpan Longest)? CpuSamplingPeriods { get; }

    /// <summary>The weight of <see cref="Series"/>, or 0 when there is none.</summary>
    public long Weight => Series?.Weight ?? 0;

    /// <summary>Every thread under one root. Library collapse and recursion folding change this tree only.</summary>
    public CallNode CallTree { get; }

    /// <summary>How many rows deep <see cref="CallTree"/> is. Counted with the view, which puts every node's callees in
    /// order as it goes, so showing the tree has none left to sort.</summary>
    public int TreeDepth { get; }

    public IReadOnlyList<HotSpot> HotSpots { get; }

    public IReadOnlyList<ThreadLane> Lanes { get; }

    public IReadOnlyList<AllocationTypeSummary> Allocations { get; }

    /// <summary>All recorded allocation weights, including types omitted from the tree.</summary>
    public long AllocatedBytes { get; }

    public GcSummary Gc { get; }

    public IReadOnlyList<JfrEventTypeSummary> Events { get; }

    public IReadOnlyList<JvmExecutionLocation> Frames => recording.Frames;

    /// <summary>The samples in the interval, of every series, each as it was recorded: a wait that reaches past the
    /// interval keeps its whole time here, where <see cref="Weight"/> counts the part inside.</summary>
    public IReadOnlyList<ProfileSample> Samples => samples.Value;

    private bool CoversAll => FromNs == 0 && ToNs == recording.EndNs;

    /// <summary>A view of <paramref name="recording"/>. Estimated Java allocation samples are dropped when the recording
    /// also weighed Java allocations directly.</summary>
    public static JvmProfileSnapshot From(ProfileRecording recording, CancellationToken cancel = default) =>
        From(recording, ProfilingBudgets.MaxAggregateNodes, cancel);

    internal static JvmProfileSnapshot From(ProfileRecording recording, int maxAggregateNodes, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAggregateNodes, 1);
        recording = recording.WithoutDoubleCountedAllocations();
        return new JvmProfileSnapshot(recording, DefaultMetric(recording), 0, recording.EndNs, false, false, null, null, maxAggregateNodes, cancel);
    }

    /// <summary>One series over the same interval and the same collapse options.</summary>
    public JvmProfileSnapshot For(ProfileMetricKind kind, CancellationToken cancel = default)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return View(kind, LibrariesCollapsed, RecursionFolded, cancel);
    }

    /// <summary>The same samples with library frames collapsed, or recursion folded, or both turned back off. The
    /// recording's samples are not changed.</summary>
    public JvmProfileSnapshot WithView(bool collapseLibraries, bool foldRecursion, CancellationToken cancel = default) =>
        View(metric, collapseLibraries, foldRecursion, cancel);

    /// <summary>One series with these collapse options, over the same interval; itself where it is that already.</summary>
    public JvmProfileSnapshot View(ProfileMetricKind? kind, bool collapseLibraries, bool foldRecursion, CancellationToken cancel = default)
    {
        if (kind == metric && collapseLibraries == LibrariesCollapsed && foldRecursion == RecursionFolded)
        {
            return this;
        }
        JvmProfileSnapshot? full = ReferenceEquals(Whole, this) ? null : Whole.View(kind, collapseLibraries, foldRecursion, cancel);
        return new JvmProfileSnapshot(recording, kind, FromNs, ToNs, collapseLibraries, foldRecursion, full, this, maxAggregateNodes, cancel);
    }

    /// <summary>The same series over an interval in milliseconds from the recording's start, both ends included
    /// (<see cref="WithinNanos"/>).</summary>
    public JvmProfileSnapshot Within(long fromMs, long toMs, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fromMs);
        ArgumentOutOfRangeException.ThrowIfNegative(toMs);
        static long Nanos(long ms) => ms > long.MaxValue / NanosPerMilli ? long.MaxValue : ms * NanosPerMilli;
        return WithinNanos(Nanos(fromMs), Nanos(toMs), cancel);
    }

    /// <summary>The same series over an interval in nanoseconds from the recording's start, both ends included. A sample
    /// outside it is not counted, and what lasts is counted for the part inside. The result shares the recording and does
    /// not change it.</summary>
    public JvmProfileSnapshot WithinNanos(long fromNs, long toNs, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fromNs);
        ArgumentOutOfRangeException.ThrowIfNegative(toNs);
        (long from, long to) = (Math.Min(fromNs, toNs), Math.Max(fromNs, toNs));
        if (from > recording.EndNs)
        {
            // Nothing is there: an interval that ends before it begins holds nothing.
            (from, to) = (recording.EndNs + 1, recording.EndNs);
        }
        return new JvmProfileSnapshot(recording, metric, from, Math.Min(to, recording.EndNs), LibrariesCollapsed, RecursionFolded, Whole, null, maxAggregateNodes, cancel);
    }

    /// <summary>Callers of <paramref name="method"/>, the method at the root and each caller under the one it called, with
    /// the line it called from.</summary>
    public CallNode BackTraces(JvmMethodId method, CancellationToken cancel = default) =>
        Invert(method, towardRoot: true, cancel);

    /// <summary>What <paramref name="method"/> called, merged across every stack it appears on.</summary>
    public CallNode MergedCallees(JvmMethodId method, CancellationToken cancel = default) =>
        Invert(method, towardRoot: false, cancel);

    internal static long Saturating(long left, long right) => right > 0 && left > long.MaxValue - right ? long.MaxValue : left + right;

    /// <summary>The tree of one method's callers or callees. A stack the method is on more than once counts once, from its
    /// outermost frame.</summary>
    private CallNode Invert(JvmMethodId method, bool towardRoot, CancellationToken cancel)
    {
        NodeBudget budget = new(maxAggregateNodes);
        CallNode root = CallNode.Root(JvmProfiledNames.MethodSignature(method), method);
        foreach ((int index, ProfileSample sample) in Visible(cancel))
        {
            int[] stack = recording.Stacks[sample.StackId];
            int at = Outermost(stack, method);
            if (at < 0)
            {
                continue;
            }
            long weight = WeightOf(sample);
            root.Total = Saturating(root.Total, weight);
            CallNode node = root;
            int step = towardRoot ? 1 : -1;
            for (int i = at + step; i >= 0 && i < stack.Length; i += step)
            {
                CallNode next = Step(node, stack[i], weight, budget);
                if (ReferenceEquals(next, node) && budget.Hit)
                {
                    break;
                }
                node = next;
                if (towardRoot)
                {
                    node.Note(recording.Frames[stack[i]], weight);
                }
            }
            node.Self = Saturating(node.Self, weight);
            root.Note(recording.Frames[stack[at]], weight);
            if (!towardRoot && node != root)
            {
                node.Note(recording.Frames[stack[0]], weight);
            }
        }
        return root;
    }

    private int[] Inside(CancellationToken cancel)
    {
        List<int> found = [];
        for (int i = 0; i < recording.Samples.Count; i++)
        {
            Look(i, cancel);
            ProfileSample sample = recording.Samples[i];
            if (Overlaps(sample.TimestampNanos, ProfileRecording.DurationOf(sample)))
            {
                found.Add(i);
            }
        }
        return [.. found];
    }

    private (IReadOnlyList<ProfileSeries> Available, (TimeSpan, TimeSpan)? Periods) Weigh(CancellationToken cancel)
    {
        long[] weights = new long[KindCount];
        bool[] seen = new bool[KindCount];
        long[] biased = new long[KindCount];
        long[] failed = new long[KindCount];
        bool estimated = false;
        long shortest = long.MaxValue;
        long longest = 0;
        foreach ((int index, ProfileSample sample) in InRange(cancel))
        {
            int kind = (int)sample.Kind;
            seen[kind] = true;
            weights[kind] = Saturating(weights[kind], WeightOf(sample));
            biased[kind] += sample.IsBiased ? 1 : 0;
            failed[kind] += sample.IsFailed ? 1 : 0;
            if (sample.Kind == ProfileMetricKind.AllocatedBytes)
            {
                estimated |= recording.EstimatedAt(index);
            }
            else if (sample.Kind == ProfileMetricKind.CpuTimeSamples && recording.PeriodAt(index) is > 0 and var period)
            {
                shortest = Math.Min(shortest, period);
                longest = Math.Max(longest, period);
            }
        }
        long lost = CoversAll ? recording.CpuSamplesLost : 0;
        foreach (LostSamples gone in recording.Lost)
        {
            lost = Overlaps(gone.TimestampNanos, 0) ? Saturating(lost, gone.Count) : lost;
        }
        List<ProfileSeries> available = [];
        for (int kind = 0; kind < KindCount; kind++)
        {
            ProfileMetricKind named = (ProfileMetricKind)kind;
            bool cpu = named == ProfileMetricKind.CpuTimeSamples;
            if (seen[kind] || (cpu && lost > 0))
            {
                available.Add(new ProfileSeries(named, weights[kind],
                    new ProfileSampleQuality(named == ProfileMetricKind.AllocatedBytes && estimated, biased[kind], failed[kind], cpu ? lost : 0),
                    cpu && shortest == longest ? TimeSpan.FromTicks(longest / TimeSpan.NanosecondsPerTick) : null));
            }
        }
        return (available, longest == 0 ? null : (TimeSpan.FromTicks(shortest / TimeSpan.NanosecondsPerTick), TimeSpan.FromTicks(longest / TimeSpan.NanosecondsPerTick)));
    }

    private (CallNode Tree, IReadOnlyList<HotSpot> Spots, IReadOnlyList<ThreadLane> Lanes, bool Truncated) Build(CancellationToken cancel)
    {
        NodeBudget budget = new(maxAggregateNodes);
        CallNode all = CallNode.Root("All threads");
        Dictionary<long, ThreadBuild> threads = [];
        Dictionary<JvmMethodId, Spot> spots = [];
        int stamp = 0;
        foreach ((int index, ProfileSample sample) in Visible(cancel))
        {
            if (!threads.TryGetValue(sample.ThreadId, out ThreadBuild? thread))
            {
                CallNode threadNode = all.ChildNamed("thread:" + sample.ThreadId.ToString(CultureInfo.InvariantCulture), recording.Thread(sample.ThreadId).Name, budget);
                threads[sample.ThreadId] = thread = new ThreadBuild(threadNode);
            }
            long weight = WeightOf(sample);
            thread.Marks.Add(new LaneMark(sample.TimestampNanos, ProfileRecording.DurationOf(sample)));
            thread.Weight = Saturating(thread.Weight, weight);
            all.Total = Saturating(all.Total, weight);
            if (!ReferenceEquals(thread.Node, all))
            {
                thread.Node.Total = Saturating(thread.Node.Total, weight);
            }
            int[] stack = recording.Stacks[sample.StackId];
            CallNode node = thread.Node;
            for (int i = stack.Length - 1; i >= 0; i--)
            {
                CallNode next = Step(node, stack[i], weight, budget);
                if (ReferenceEquals(next, node) && budget.Hit)
                {
                    break;
                }
                node = next;
            }
            node.Self = Saturating(node.Self, weight);
            stamp++;
            for (int i = 0; i < stack.Length; i++)
            {
                JvmExecutionLocation frame = recording.Frames[stack[i]];
                if (!spots.TryGetValue(frame.Method, out Spot? spot))
                {
                    spots[frame.Method] = spot = new Spot();
                }
                if (i == 0)
                {
                    node.Note(frame, weight);
                    spot.Self = Saturating(spot.Self, weight);
                    spot.Leaves[frame] = Saturating(spot.Leaves.GetValueOrDefault(frame), weight);
                }
                if (spot.Seen != stamp)
                {
                    spot.Seen = stamp;
                    spot.Total = Saturating(spot.Total, weight);
                }
            }
        }
        cancel.ThrowIfCancellationRequested();
        HotSpot[] hotSpots = [.. spots
            .Select(pair => new HotSpot(pair.Key, pair.Value.Self, pair.Value.Total, pair.Value.Leaves.Count == 0 ? null : CallNode.Heaviest(pair.Value.Leaves)))
            .OrderByDescending(spot => spot.Self)
            .ThenByDescending(spot => spot.Total)
            .ThenBy(spot => spot.Name, StringComparer.Ordinal)];
        ThreadLane[] lanes = [.. threads
            .Select(pair =>
            {
                pair.Value.Marks.Sort(static (a, b) => a.StartNs.CompareTo(b.StartNs));
                ProfileThread named = recording.Thread(pair.Key);
                return new ThreadLane(pair.Key, named.Name, named.Virtual, pair.Value.Weight, pair.Value.Marks);
            })
            .OrderByDescending(lane => lane.Weight)
            .ThenBy(lane => lane.Name, StringComparer.Ordinal)
            .ThenBy(lane => lane.ThreadId)];
        return (all, hotSpots, lanes, budget.Hit);
    }

    private static int Deepest(CallNode tree, CancellationToken cancel)
    {
        int deepest = 0;
        int looked = 0;
        Stack<(CallNode Node, int Row)> left = new();
        left.Push((tree, 1));
        while (left.TryPop(out (CallNode Node, int Row) at))
        {
            Look(looked++, cancel);
            deepest = Math.Max(deepest, at.Row);
            foreach (CallNode callee in at.Node.Ordered)
            {
                left.Push((callee, at.Row + 1));
            }
        }
        return deepest;
    }

    private (IReadOnlyList<AllocationTypeSummary> Rows, bool Truncated) Allocate(CancellationToken cancel)
    {
        NodeBudget budget = new(maxAggregateNodes);
        Dictionary<string, (CallNode Root, long Count)> allocated = new(StringComparer.Ordinal);
        foreach ((int index, ProfileSample sample) in InRange(cancel))
        {
            if (sample.Kind != ProfileMetricKind.AllocatedBytes)
            {
                continue;
            }
            string type = recording.TypeAt(index) is { } named && !string.IsNullOrWhiteSpace(named) ? named : "(unknown)";
            if (!allocated.TryGetValue(type, out (CallNode Root, long Count) so))
            {
                if (!budget.TryTake())
                {
                    continue;
                }
                so = (CallNode.Root(type), 0);
            }
            (CallNode node, long count) = so;
            allocated[type] = (node, count + 1);
            node.Total = Saturating(node.Total, sample.Weight);
            foreach (int frame in recording.Stacks[sample.StackId])
            {
                CallNode next = node.Child(recording.Frames[frame].Method, budget);
                if (ReferenceEquals(next, node))
                {
                    break;
                }
                node = next;
                node.Total = Saturating(node.Total, sample.Weight);
                node.Note(recording.Frames[frame], sample.Weight);
            }
            node.Self = Saturating(node.Self, sample.Weight);
        }
        AllocationTypeSummary[] rows = [.. allocated
            .Select(pair => new AllocationTypeSummary(pair.Key, pair.Value.Root.Total, pair.Value.Count, pair.Value.Root))
            .OrderByDescending(row => row.Bytes)
            .ThenBy(row => row.TypeName, StringComparer.Ordinal)];
        return (rows, budget.Hit);
    }

    private GcSummary Collect()
    {
        GcCollection[] collections = [.. recording.Collections.Where(collection => Overlaps(collection.StartTimeNanos, collection.CollectorDurationNs))];
        GcPhasePause[] pauses = [.. recording.Pauses.Where(pause => Overlaps(pause.StartTimeNanos, pause.DurationNs))];
        // Build the phase lookup from ALL recorded phases (not the interval-filtered pauses) so selecting a gap
        // between two pauses of a concurrent collection computes 0 pause time instead of falling back to collector time.
        ILookup<GcId, GcPhasePause> allPhases = recording.Pauses.OrderBy(pause => pause.StartTimeNanos).ToLookup(pause => pause.GcId);
        long paused = 0;
        long collecting = 0;
        foreach (GcCollection collection in collections)
        {
            long inside = Clipped(collection.StartTimeNanos, collection.CollectorDurationNs);
            collecting = Saturating(collecting, inside);
            paused = Saturating(paused, inside == collection.CollectorDurationNs ? collection.SumOfPausesNs
                : Math.Min(collection.SumOfPausesNs, allPhases.Contains(collection.Id) ? Covered(allPhases[collection.Id]) : inside));
        }
        return new GcSummary(collections, pauses, paused, collecting);
    }

    /// <summary>The time pauses cover inside the interval, in their order. A phase's own phases lie inside it and are
    /// recorded as pauses too, so time two of them cover counts once.</summary>
    private long Covered(IEnumerable<GcPhasePause> pauses)
    {
        long covered = 0;
        long reached = FromNs;
        foreach (GcPhasePause pause in pauses)
        {
            long end = Math.Min(Saturating(pause.StartTimeNanos, pause.DurationNs), ToNs);
            covered += Math.Max(0, end - Math.Max(pause.StartTimeNanos, reached));
            reached = Math.Max(reached, end);
        }
        return covered;
    }

    private IReadOnlyList<JfrEventTypeSummary> EventRows(CancellationToken cancel)
    {
        if (CoversAll)
        {
            return recording.Events;
        }
        List<JfrEventTypeSummary> types = [];
        foreach (JfrEventTypeSummary type in recording.Events)
        {
            cancel.ThrowIfCancellationRequested();
            JfrEventEntry[] rows = [.. type.Rows.Where(row => Overlaps(row.TimestampNanos, row.DurationNs))];
            if (rows.Length > 0)
            {
                types.Add(new JfrEventTypeSummary(type.Type, type.Label, rows.Length, rows.Aggregate(0L, (sum, row) => Saturating(sum, Clipped(row.TimestampNanos, row.DurationNs))), rows));
            }
        }
        return types;
    }

    /// <summary>The node under <paramref name="node"/> for a frame, the weight added to it: the node itself where the
    /// frame goes on a library run or a recursion that is folded into it.</summary>
    private CallNode Step(CallNode node, int frame, long weight, NodeBudget budget)
    {
        CallNode next;
        JvmMethodId method = recording.Frames[frame].Method;
        if (LibrariesCollapsed && recording.LibraryAt(frame))
        {
            if (node.IsCollapsedLibrary)
            {
                return node;
            }
            next = node.CollapsedLibrary(budget);
        }
        else if (RecursionFolded && node.Method == method)
        {
            return node;
        }
        else
        {
            next = node.Child(method, budget);
        }
        if (ReferenceEquals(next, node))
        {
            return node;
        }
        next.Total = Saturating(next.Total, weight);
        return next;
    }

    private int Outermost(int[] stack, JvmMethodId method)
    {
        for (int i = stack.Length - 1; i >= 0; i--)
        {
            if (recording.Frames[stack[i]].Method == method)
            {
                return i;
            }
        }
        return -1;
    }

    private IEnumerable<(int Index, ProfileSample Sample)> Visible(CancellationToken cancel) =>
        metric is null ? [] : InRange(cancel).Where(row => row.Sample.Kind == metric);

    private IEnumerable<(int Index, ProfileSample Sample)> InRange(CancellationToken cancel)
    {
        int count = inside?.Length ?? recording.Samples.Count;
        for (int i = 0; i < count; i++)
        {
            Look(i, cancel);
            int index = inside is null ? i : inside[i];
            yield return (index, recording.Samples[index]);
        }
    }

    private static void Look(int at, CancellationToken cancel)
    {
        if (at % Stride == 0)
        {
            cancel.ThrowIfCancellationRequested();
        }
    }

    /// <summary>What a sample weighs in the interval: a wait, the part of it inside.</summary>
    private long WeightOf(ProfileSample sample) =>
        inside is null || sample.Kind != ProfileMetricKind.ContentionNs ? sample.Weight : Clipped(sample.TimestampNanos, sample.Weight);

    private long Clipped(long startNs, long durationNs) =>
        Math.Max(0, Math.Min(Saturating(startNs, durationNs), ToNs) - Math.Max(startNs, FromNs));

    /// <summary>Whether some of it lies in the interval. A moment does at either end of it; what lasts has to reach past
    /// the end it touches, unless the interval is itself a moment.</summary>
    private bool Overlaps(long startNs, long durationNs)
    {
        long end = Saturating(startNs, durationNs);
        return durationNs == 0 || FromNs == ToNs
            ? startNs <= ToNs && end >= FromNs
            : startNs < ToNs && end > FromNs;
    }

    private static ProfileMetricKind? DefaultMetric(ProfileRecording recording)
    {
        bool[] seen = new bool[KindCount];
        foreach (ProfileSample sample in recording.Samples)
        {
            seen[(int)sample.Kind] = true;
        }
        ProfileMetricKind[] order =
        [
            ProfileMetricKind.ExecutionSamples,
            ProfileMetricKind.CpuTimeSamples,
            ProfileMetricKind.WallClockSamples,
            ProfileMetricKind.NativeSamples,
            ProfileMetricKind.AllocatedBytes,
            ProfileMetricKind.ContentionNs,
        ];
        foreach (ProfileMetricKind kind in order)
        {
            if (seen[(int)kind])
            {
                return kind;
            }
        }
        return null;
    }

    private sealed class ThreadBuild(CallNode node)
    {
        public CallNode Node { get; } = node;

        public List<LaneMark> Marks { get; } = [];

        public long Weight { get; set; }
    }

    /// <summary>A method's weight as it is added up.</summary>
    private sealed class Spot
    {
        public long Self { get; set; }

        public long Total { get; set; }

        /// <summary>The last sample that counted it, so a recursive method counts once a sample.</summary>
        public int Seen { get; set; }

        public Dictionary<JvmExecutionLocation, long> Leaves { get; } = [];
    }
}

/// <summary>The frames a recording's stacks are numbered into, each distinct location once.</summary>
internal sealed class FrameTable
{
    private readonly Dictionary<JvmExecutionLocation, int> numbers = [];

    public List<JvmExecutionLocation> Frames { get; } = [];

    /// <summary>The number of <paramref name="location"/>, given the first time it is seen.</summary>
    public int Number(JvmExecutionLocation location)
    {
        if (!numbers.TryGetValue(location, out int number))
        {
            if (Frames.Count >= ProfilingBudgets.MaxFrames)
            {
                return -1;
            }
            numbers[location] = number = Frames.Count;
            Frames.Add(location);
        }
        return number;
    }
}

/// <summary>Stacks compared by their frames, so one caught again is the one kept.</summary>
internal sealed class StackComparer : IEqualityComparer<int[]>
{
    public static readonly StackComparer Instance = new();

    public bool Equals(int[]? x, int[]? y) => x is not null && y is not null ? x.AsSpan().SequenceEqual(y) : x == y;

    public int GetHashCode(int[] stack)
    {
        HashCode hash = new();
        hash.AddBytes(MemoryMarshal.AsBytes(stack.AsSpan()));
        return hash.ToHashCode();
    }
}
