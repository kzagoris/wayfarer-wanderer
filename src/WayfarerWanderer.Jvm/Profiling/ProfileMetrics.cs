namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>What a profile weighs. Each kind stays its own series: an execution sample is never treated as a native
/// sample, and a native sample is never reported as CPU.</summary>
public enum ProfileMetricKind
{
    /// <summary><c>jdk.ExecutionSample</c>: running Java, counted in samples.</summary>
    ExecutionSamples,

    /// <summary><c>jdk.NativeMethodSample</c>: a thread in native code, kept apart from execution samples so a thread
    /// blocked in I/O is not a CPU hotspot.</summary>
    NativeSamples,

    /// <summary><c>jdk.CPUTimeSample</c> (JDK 25) and async-profiler's CPU mode: CPU time, counted in samples.</summary>
    CpuTimeSamples,

    /// <summary>async-profiler's wall-clock mode (<c>-e wall</c>), counted in samples.</summary>
    WallClockSamples,

    /// <summary>Bytes allocated. A <see cref="long"/>, from <c>jdk.ObjectAllocationSample</c> or the JDK 11–15 TLAB events,
    /// never a count rounded down to a kilobyte.</summary>
    AllocatedBytes,

    /// <summary>Nanoseconds a thread waited to enter a monitor (<c>jdk.JavaMonitorEnter</c>) or parked
    /// (<c>jdk.ThreadPark</c>).</summary>
    ContentionNs,
}

/// <summary>The unit a <see cref="ProfileMetricKind"/> is weighed in.</summary>
public enum ProfileMetricUnit
{
    /// <summary>A count of samples.</summary>
    Samples,

    /// <summary>Bytes, as a 64-bit weight.</summary>
    Bytes,

    /// <summary>Nanoseconds.</summary>
    Nanoseconds,
}

/// <summary>One recorded sample, kept so a view can cut <c>Within(fromMs, toMs)</c> and weigh that slice again. The
/// series total is these weights added; it is not a substitute for them.</summary>
public readonly record struct ProfileSample
{
    public ProfileSample(long timestampNanos, long threadId, int stackId, ProfileMetricKind kind, long weight, bool isBiased, bool isFailed)
    {
        this = default;
        TimestampNanos = timestampNanos;
        ThreadId = threadId;
        StackId = stackId;
        Kind = kind;
        Weight = weight;
        IsBiased = isBiased;
        IsFailed = isFailed;
    }

    /// <summary>When the sample was taken, in nanoseconds from the recording's start.</summary>
    public long TimestampNanos
    {
        get => timestampNanos;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            timestampNanos = value;
        }
    }

    /// <summary>The thread the sample ran on, as the recording numbered it.</summary>
    public long ThreadId
    {
        get => threadId;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            threadId = value;
        }
    }

    /// <summary>The stack this sample points at.</summary>
    public int StackId
    {
        get => stackId;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            stackId = value;
        }
    }

    /// <summary>Which series this sample belongs to.</summary>
    public ProfileMetricKind Kind
    {
        get => kind;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            kind = value;
        }
    }

    /// <summary>The sample's weight, in <see cref="ProfileSeries.UnitOf"/>. Never negative.</summary>
    public long Weight
    {
        get => weight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            weight = value;
        }
    }

    /// <summary>The sampler said this sample was biased.</summary>
    public bool IsBiased { get; init; }

    /// <summary>The recorder marked this sample failed.</summary>
    public bool IsFailed { get; init; }

    private readonly long timestampNanos;

    private readonly long threadId;

    private readonly int stackId;

    private readonly ProfileMetricKind kind;

    private readonly long weight;
}

/// <summary>How much of a sample series was recorded as the JVM meant it. Counts add: a series can have lost samples
/// and also biased ones. A <c>with</c> checks the count again.</summary>
public readonly record struct ProfileSampleQuality
{
    /// <summary>A series recorded whole: nothing estimated, biased, failed, or lost.</summary>
    public static ProfileSampleQuality Recorded => new(false, 0, 0, 0);

    public ProfileSampleQuality(bool estimated, long biasedCount, long failedCount, long lostCount)
    {
        this = default;
        IsEstimated = estimated;
        BiasedCount = biasedCount;
        FailedCount = failedCount;
        LostCount = lostCount;
    }

    /// <summary>The weight was derived (an older allocation event, a reconstructed byte count).</summary>
    public bool IsEstimated { get; init; }

    /// <summary>Samples the sampler said were biased.</summary>
    public long BiasedCount
    {
        get => biasedCount;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            biasedCount = value;
        }
    }

    /// <summary>Samples the recorder marked failed.</summary>
    public long FailedCount
    {
        get => failedCount;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            failedCount = value;
        }
    }

    /// <summary>Samples the recorder dropped (<c>CPUTimeSamplesLost</c> and the same kind of loss).</summary>
    public long LostCount
    {
        get => lostCount;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lostCount = value;
        }
    }

    /// <summary>Whether nothing was estimated, biased, failed, or lost.</summary>
    public bool Complete => !IsEstimated && BiasedCount == 0 && FailedCount == 0 && LostCount == 0;

    private readonly long biasedCount;

    private readonly long failedCount;

    private readonly long lostCount;
}

/// <summary>One metric over a recording, or over the slice of it a view is showing. The weight is a <see cref="long"/>
/// so allocation bytes and contention nanoseconds are not narrowed to 32 bits. A <c>with</c> checks the weight again.</summary>
public readonly record struct ProfileSeries
{
    public ProfileSeries(ProfileMetricKind kind, long weight)
        : this(kind, weight, ProfileSampleQuality.Recorded, null)
    {
    }

    public ProfileSeries(ProfileMetricKind kind, long weight, ProfileSampleQuality quality)
        : this(kind, weight, quality, null)
    {
    }

    public ProfileSeries(ProfileMetricKind kind, long weight, ProfileSampleQuality quality, TimeSpan? samplingPeriod)
    {
        this = default;
        Kind = kind;
        Weight = weight;
        Quality = quality;
        SamplingPeriod = samplingPeriod;
    }

    /// <summary>Which series this weight belongs to.</summary>
    public ProfileMetricKind Kind
    {
        get => kind;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            kind = value;
        }
    }

    /// <summary>The total, in <see cref="Unit"/>. Never negative.</summary>
    public long Weight
    {
        get => weight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            weight = value;
        }
    }

    /// <summary>What the recorder said about the samples behind the weight.</summary>
    public ProfileSampleQuality Quality { get; init; }

    /// <summary>The sampling period <c>jdk.CPUTimeSample</c> or async-profiler recorded, when the event carried one.</summary>
    public TimeSpan? SamplingPeriod
    {
        get => samplingPeriod;
        init
        {
            if (value is { Ticks: < 0 })
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            samplingPeriod = value;
        }
    }

    /// <summary>The unit <see cref="Kind"/> is weighed in.</summary>
    public ProfileMetricUnit Unit => UnitOf(Kind);

    /// <summary>The unit a kind is weighed in. Execution, native, CPU-time and wall-clock series count samples;
    /// allocations weigh bytes; contention weighs nanoseconds.</summary>
    public static ProfileMetricUnit UnitOf(ProfileMetricKind kind) => kind switch
    {
        ProfileMetricKind.ExecutionSamples => ProfileMetricUnit.Samples,
        ProfileMetricKind.NativeSamples => ProfileMetricUnit.Samples,
        ProfileMetricKind.CpuTimeSamples => ProfileMetricUnit.Samples,
        ProfileMetricKind.WallClockSamples => ProfileMetricUnit.Samples,
        ProfileMetricKind.AllocatedBytes => ProfileMetricUnit.Bytes,
        ProfileMetricKind.ContentionNs => ProfileMetricUnit.Nanoseconds,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private readonly ProfileMetricKind kind;

    private readonly long weight;

    private readonly TimeSpan? samplingPeriod;
}
