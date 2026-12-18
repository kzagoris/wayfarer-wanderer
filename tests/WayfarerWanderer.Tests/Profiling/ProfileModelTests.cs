using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class ProfileModelTests
{
    [Fact]
    public void EachSeriesKeepsItsOwnUnit()
    {
        Assert.Equal(ProfileMetricUnit.Samples, ProfileSeries.UnitOf(ProfileMetricKind.ExecutionSamples));
        Assert.Equal(ProfileMetricUnit.Samples, ProfileSeries.UnitOf(ProfileMetricKind.NativeSamples));
        Assert.Equal(ProfileMetricUnit.Samples, ProfileSeries.UnitOf(ProfileMetricKind.CpuTimeSamples));
        Assert.Equal(ProfileMetricUnit.Samples, ProfileSeries.UnitOf(ProfileMetricKind.WallClockSamples));
        Assert.Equal(ProfileMetricUnit.Bytes, ProfileSeries.UnitOf(ProfileMetricKind.AllocatedBytes));
        Assert.Equal(ProfileMetricUnit.Nanoseconds, ProfileSeries.UnitOf(ProfileMetricKind.ContentionNs));
        Assert.Equal(6, Enum.GetValues<ProfileMetricKind>().Length);
    }

    [Fact]
    public void WeightsAre64BitAndASeriesNamesItsUnit()
    {
        long bytes = 5_000_000_000L;
        ProfileSeries series = new(ProfileMetricKind.AllocatedBytes, bytes);
        Assert.Equal(bytes, series.Weight);
        Assert.Equal(ProfileMetricUnit.Bytes, series.Unit);
        Assert.True(series.Quality.Complete);
        Assert.True(bytes > int.MaxValue);

        ProfileSampleQuality lost = new(estimated: true, biasedCount: 2, failedCount: 0, lostCount: 3);
        ProfileSeries cpu = new(ProfileMetricKind.CpuTimeSamples, 12, lost, TimeSpan.FromMilliseconds(10));
        Assert.Equal(ProfileMetricUnit.Samples, cpu.Unit);
        Assert.False(cpu.Quality.Complete);
        Assert.Equal(3, cpu.Quality.LostCount);
        Assert.Equal(2, cpu.Quality.BiasedCount);
        Assert.Equal(TimeSpan.FromMilliseconds(10), cpu.SamplingPeriod);
        Assert.Equal(cpu, new ProfileSeries(ProfileMetricKind.CpuTimeSamples, 12, lost, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void ASampleKeepsTheTimeASliceNeeds()
    {
        ProfileSample sample = new(timestampNanos: 25_000_000, threadId: 4, stackId: 9, ProfileMetricKind.ExecutionSamples, weight: 1, isBiased: false, isFailed: false);
        Assert.Equal(25_000_000, sample.TimestampNanos);
        Assert.Equal(4, sample.ThreadId);
        Assert.Equal(9, sample.StackId);
        Assert.False(sample.IsBiased);
        Assert.False(sample.IsFailed);
        Assert.Throws<ArgumentOutOfRangeException>(() => sample with { Weight = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => sample with { TimestampNanos = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSample(0, -1, 0, ProfileMetricKind.NativeSamples, 1, false, false));
    }

    [Fact]
    public void ANegativeWeightOrLostCountIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSeries(ProfileMetricKind.ExecutionSamples, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSampleQuality(false, 0, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSampleQuality(false, -1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSampleQuality(false, 0, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileSeries((ProfileMetricKind)99, 1));
        ProfileSeries series = new(ProfileMetricKind.ExecutionSamples, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => series with { Weight = -5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => series with { Kind = (ProfileMetricKind)99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => series with { SamplingPeriod = TimeSpan.FromTicks(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => series.Quality with { FailedCount = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => series.Quality with { BiasedCount = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => series.Quality with { LostCount = -1 });
    }

    [Fact]
    public void ACollectionKeepsPausesApartFromCollectorDuration()
    {
        GcId id = new(7);
        GcCollection collection = new(id, "G1 Young", "System.gc()", startTimeNanos: 9_000_000, collectorDurationNs: 4_000_000, sumOfPausesNs: 1_500_000,
            heapBeforeBytes: 80_000_000, heapAfterBytes: 20_000_000);
        GcPhasePause pause = new(id, "Pause Young", startTimeNanos: 9_000_000, durationNs: 1_500_000);
        GcCollection withoutHeap = new(id, "G1 Young", "Allocation Failure", startTimeNanos: 9_000_000, collectorDurationNs: 4_000_000, sumOfPausesNs: 1_500_000,
            heapBeforeBytes: null, heapAfterBytes: null);

        Assert.Equal(collection.Id, pause.GcId);
        Assert.Equal(9_000_000, collection.StartTimeNanos);
        Assert.Equal(9_000_000, pause.StartTimeNanos);
        Assert.NotEqual(collection.CollectorDurationNs, collection.SumOfPausesNs);
        Assert.Equal("G1 Young", collection.Collector);
        Assert.Null(withoutHeap.HeapBeforeBytes);
        Assert.Null(withoutHeap.HeapAfterBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => collection with { HeapBeforeBytes = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => id with { Value = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => pause with { DurationNs = -1 });
        Assert.DoesNotContain(typeof(GcCollection).GetProperties(), property => property.Name.Contains("Gen", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(GcPhasePause).GetProperties(), property => property.Name.Contains("Gen", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(-1L, "G1", "Allocation Failure", 0L, 0L, 0L, 0L, 0L)]
    [InlineData(1L, "", "Allocation Failure", 0L, 0L, 0L, 0L, 0L)]
    [InlineData(1L, "G1", "Allocation Failure", -1L, 0L, 0L, 0L, 0L)]
    [InlineData(1L, "G1", "Allocation Failure", 0L, -1L, 0L, 0L, 0L)]
    [InlineData(1L, "G1", "Allocation Failure", 0L, 0L, -1L, 0L, 0L)]
    [InlineData(1L, "G1", "Allocation Failure", 0L, 0L, 0L, -1L, 0L)]
    public void ACollectionRefusesANegativeOrEmptyPart(long id, string collector, string cause, long start, long duration, long pauses, long before, long after)
    {
        Assert.ThrowsAny<ArgumentException>(() => new GcCollection(new GcId(id), collector, cause, start, duration, pauses, before, after));
    }

    [Fact]
    public void APauseRefusesAnEmptyNameOrANegativeDuration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GcId(-1));
        Assert.Throws<ArgumentException>(() => new GcPhasePause(new GcId(1), " ", 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GcPhasePause(new GcId(1), "Pause", 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GcPhasePause(new GcId(1), "Pause", -1, 0));
    }
}
