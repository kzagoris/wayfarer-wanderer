namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>The id JFR gives one garbage collection (<c>jdk.GarbageCollection.gcId</c>). Pauses and the collection
/// summary share it. It is not a CLR generation. A <c>with</c> checks the id again.</summary>
public readonly record struct GcId
{
    public GcId(long value)
    {
        this = default;
        Value = value;
    }

    /// <summary>The id, as recorded. Never negative.</summary>
    public long Value
    {
        get => id;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            id = value;
        }
    }

    private readonly long id;
}

/// <summary>One JVM collection, correlated by <see cref="GcId"/>. Collector duration and the sum of pauses are both
/// kept: they are different numbers, and neither is a generation's size. Heap sizes are absent when the recording has
/// no <c>jdk.GCHeapSummary</c>. The start time places the collection on the timeline. A <c>with</c> checks again.</summary>
public readonly record struct GcCollection
{
    public GcCollection(GcId id, string collector, string cause, long startTimeNanos, long collectorDurationNs, long sumOfPausesNs, long? heapBeforeBytes, long? heapAfterBytes)
    {
        this = default;
        Id = id;
        Collector = collector;
        Cause = cause;
        StartTimeNanos = startTimeNanos;
        CollectorDurationNs = collectorDurationNs;
        SumOfPausesNs = sumOfPausesNs;
        HeapBeforeBytes = heapBeforeBytes;
        HeapAfterBytes = heapAfterBytes;
    }

    /// <summary>The collection's <c>gcId</c>.</summary>
    public GcId Id { get; init; }

    /// <summary>The collector's name (<c>G1 Young</c>), not a generation number.</summary>
    public string Collector
    {
        get => collector;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            collector = value;
        }
    }

    /// <summary>Why it ran (<c>System.gc()</c>, <c>Allocation Failure</c>).</summary>
    public string Cause
    {
        get => cause;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            cause = value;
        }
    }

    /// <summary>When the collection began, in nanoseconds from the recording's start.</summary>
    public long StartTimeNanos
    {
        get => startTimeNanos;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            startTimeNanos = value;
        }
    }

    /// <summary>How long the collection took, in nanoseconds.</summary>
    public long CollectorDurationNs
    {
        get => collectorDurationNs;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            collectorDurationNs = value;
        }
    }

    /// <summary>The pauses of this collection added up, in nanoseconds. Not the same field as
    /// <see cref="CollectorDurationNs"/>, and not derived from it.</summary>
    public long SumOfPausesNs
    {
        get => sumOfPausesNs;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            sumOfPausesNs = value;
        }
    }

    /// <summary>The heap used when the collection began, or null when no <c>jdk.GCHeapSummary</c> was recorded.</summary>
    public long? HeapBeforeBytes
    {
        get => heapBeforeBytes;
        init
        {
            if (value is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            heapBeforeBytes = value;
        }
    }

    /// <summary>The heap used when the collection ended, or null when no <c>jdk.GCHeapSummary</c> was recorded.</summary>
    public long? HeapAfterBytes
    {
        get => heapAfterBytes;
        init
        {
            if (value is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            heapAfterBytes = value;
        }
    }

    private readonly string collector = "";

    private readonly string cause = "";

    private readonly long startTimeNanos;

    private readonly long collectorDurationNs;

    private readonly long sumOfPausesNs;

    private readonly long? heapBeforeBytes;

    private readonly long? heapAfterBytes;
}

/// <summary>One pause inside a collection (<c>jdk.GCPhasePause</c>), joined to the collection by <see cref="GcId"/>.
/// The start time places the pause on the timeline. A <c>with</c> checks again.</summary>
public readonly record struct GcPhasePause
{
    public GcPhasePause(GcId gcId, string name, long startTimeNanos, long durationNs)
    {
        this = default;
        GcId = gcId;
        Name = name;
        StartTimeNanos = startTimeNanos;
        DurationNs = durationNs;
    }

    /// <summary>The collection this pause belongs to.</summary>
    public GcId GcId { get; init; }

    /// <summary>The phase's name.</summary>
    public string Name
    {
        get => name;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            name = value;
        }
    }

    /// <summary>When this pause began, in nanoseconds from the recording's start.</summary>
    public long StartTimeNanos
    {
        get => startTimeNanos;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            startTimeNanos = value;
        }
    }

    /// <summary>How long this pause lasted, in nanoseconds.</summary>
    public long DurationNs
    {
        get => durationNs;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            durationNs = value;
        }
    }

    private readonly string name = "";

    private readonly long startTimeNanos;

    private readonly long durationNs;
}
