using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>What the recording reader writes, taken in line by line and held to its limits before anything is kept.</summary>
public sealed class JfrProtocolTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly JfrReadLimits Small = new(Frames: 2, Stacks: 2, StackFrames: 3, Samples: 2, Rows: 2, Strings: 6, Bytes: 10_000, LineLength: 400);

    private const string Frame0 = "frame\t0\t0\tapp.App\trun\t()V\t3\t0\t";
    private const string Frame1 = "frame\t1\t0\tapp.App\trun\t()V\t4\t0\t";
    private const string Stack0 = "stack\t0\t";
    private const string Sample0 = "sample\tExecution\t1000\t1\t0\t1\t-\t0\t0\t0\t";

    public static TheoryData<string, string[]> PastALimit { get; } = new()
    {
        { "frames", [Frame0, Frame1, "frame\t2\t0\tapp.App\trun\t()V\t5\t0\t"] },
        { "stacks, the empty one among them", [Frame0, Stack0, "stack\t1\t0", "stack\t2\t0,0"] },
        { "frames of all stacks together", [Frame0, "stack\t0\t0,0", "stack\t1\t0,0"] },
        { "samples", [Stack0, Sample0, Sample0, Sample0] },
        { "rows of every other kind together", ["thread\t1\t0\tmain", "gc\t1\tG1\tcause\t1\t1\t1", "lost\t1\t1"] },
        { "rows of heaps", ["heap\t1\tBefore GC\t1", "heap\t2\tBefore GC\t1", "heap\t3\tBefore GC\t1"] },
        { "rows of events", ["row\ta.B\t1\t-\t0\t", "row\ta.B\t1\t-\t0\t", "row\ta.B\t1\t-\t0\t"] },
        { "strings", ["event\ta\ta2\t1\t0", "event\tb\tb2\t1\t0", "event\tc\tc2\t1\t0", "event\td\td2\t1\t0"] },
        { "a line", ["row\ta.B\t1\t-\t0\t" + new string('x', 500)] },
    };

    [Theory]
    [MemberData(nameof(PastALimit))]
    public async Task EachLimitStopsTheRead(string what, string[] lines)
    {
        Assert.NotEmpty(what);
        await Assert.ThrowsAsync<ProfilerFailure>(() => Read(Small, lines));
        await Read(Small, lines[..^1]);
    }

    [Fact]
    public async Task TheByteLimitStopsTheReadWhateverTheLinesAre()
    {
        JfrReadLimits limits = Small with { Bytes = 2000 };
        await Read(limits, [.. Enumerable.Repeat("unknown\t" + new string('x', 90), 10)]);
        await Assert.ThrowsAsync<ProfilerFailure>(() => Read(limits, [.. Enumerable.Repeat("unknown\t" + new string('x', 90), 40)]));
        await Assert.ThrowsAsync<ProfilerFailure>(() => Read(limits, [.. Enumerable.Repeat("unknown\t" + new string('×', 90), 12)]));
    }

    [Fact]
    public async Task AReadGivenUpStops()
    {
        using CancellationTokenSource given = new();
        given.Cancel();
        JfrProtocol protocol = new("", Small);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => protocol.ReadAsync(new StringReader("WJFR\t2\nend\n"), given.Token));
        JfrProtocol read = await Read(Small, [Stack0, Sample0, "end"]);
        Assert.Throws<OperationCanceledException>(() => read.Finish(given.Token));
    }

    [Fact]
    public async Task ClassesOfTwoLoadersAreTwoClasses()
    {
        JvmProfileSnapshot snapshot = await Snapshot(
            "frame\t0\t7\tapp.App\trun\t()V\t3\t0\t", "frame\t1\t8\tapp.App\trun\t()V\t3\t0\t", "stack\t0\t0", "stack\t1\t1",
            "sample\tExecution\t1000\t1\t0\t1\t-\t0\t0\t0\t", "sample\tExecution\t2000\t1\t1\t1\t-\t0\t0\t0\t", "end");
        Assert.Equal([7L, 8L], snapshot.HotSpots.Select(spot => spot.Method.ClassLoaderId).Order());
        Assert.Equal(2, Assert.Single(snapshot.CallTree.Ordered).Ordered.Count);
    }

    [Fact]
    public async Task AWallSampleWeighsAllItStandsFor()
    {
        JvmProfileSnapshot snapshot = await Snapshot(Stack0, "sample\tWall\t1000\t1\t0\t40\t-\t0\t0\t0\t", "sample\tWall\t2000\t1\t0\t2\t-\t0\t0\t0\t",
            "sample\tCpuTime\t2000\t1\t0\t1\t-\t0\t0\t0\t", "sample\tNative\t2000\t1\t0\t1\t-\t0\t0\t0\t", "sample\tExecution\t2000\t1\t0\t1\t-\t0\t0\t0\t", "end");
        Assert.Equal(
        [
            (ProfileMetricKind.ExecutionSamples, 1L), (ProfileMetricKind.NativeSamples, 1L), (ProfileMetricKind.CpuTimeSamples, 1L), (ProfileMetricKind.WallClockSamples, 42L),
        ], snapshot.Available.Select(series => (series.Kind, series.Weight)).OrderBy(series => series.Kind));
    }

    [Fact]
    public async Task TheQualityOfCpuSamplesIsKeptWithItsTimes()
    {
        JvmProfileSnapshot snapshot = await Snapshot(Stack0,
            "sample\tCpuTime\t1000000000\t1\t0\t1\t10000000\t1\t0\t0\t", "sample\tCpuTime\t1100000000\t1\t0\t1\t20000000\t0\t1\t0\t",
            "lost\t1050000000\t5", "lost\t1100000000\t6", "meta\t0\t0\t0\t0\t0\t0\t3", "end");
        ProfileSeries whole = Assert.Single(snapshot.Available);
        Assert.Equal((14, 1, 1), (whole.Quality.LostCount, whole.Quality.BiasedCount, whole.Quality.FailedCount));
        Assert.Null(whole.SamplingPeriod);
        ProfileSeries part = Assert.Single(snapshot.Within(0, 60, Cancel).Available);
        Assert.Equal((5, 1, 0), (part.Quality.LostCount, part.Quality.BiasedCount, part.Quality.FailedCount));
        Assert.Equal(TimeSpan.FromMilliseconds(10), part.SamplingPeriod);
    }

    [Fact]
    public async Task OutputWithoutItsEndIsARecordingCutOff()
    {
        Assert.True((await Snapshot(Stack0, Sample0)).Truncated);
        Assert.False((await Snapshot(Stack0, Sample0, "end")).Truncated);
        JfrProtocol nothing = await Read(JfrReadLimits.Default, []);
        Assert.Throws<ProfilerFileMisread>(() => nothing.Finish(Cancel));
    }

    [Fact]
    public async Task OutputOfAnotherKindIsRefused()
    {
        await Assert.ThrowsAsync<ProfilerMisread>(() => new JfrProtocol("", Small).ReadAsync(new StringReader("WJFR\t1\n"), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ProfilerMisread>(() => Read(Small, ["stack\t1\t"]));
        await Assert.ThrowsAsync<ProfilerMisread>(() => Read(Small, ["stack\t0\t4"]));
    }

    private static async Task<JvmProfileSnapshot> Snapshot(params string[] lines) =>
        JvmProfileSnapshot.From((await Read(JfrReadLimits.Default, lines)).Finish(TestContext.Current.CancellationToken), Cancel);

    private static async Task<JfrProtocol> Read(JfrReadLimits limits, string[] lines)
    {
        JfrProtocol protocol = new("", limits);
        await protocol.ReadAsync(new StringReader(string.Join('\n', lines.Prepend("WJFR\t2")) + "\n"), TestContext.Current.CancellationToken);
        return protocol;
    }
}
