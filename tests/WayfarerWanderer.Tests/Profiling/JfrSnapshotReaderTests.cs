using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>The golden <c>.jfr</c> files, read through the tooling JDK's flight recorder.</summary>
[Collection(JvmTrustCollection.Name)]
[Trait("Category", "JVM")]
public sealed class JfrSnapshotReaderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string> Recordings { get; } = new(["cpu-loop.jfr", "allocations.jfr", "gc-pauses.jfr", "contention.jfr", "kotlin-names.jfr"]);

    [Theory]
    [MemberData(nameof(Recordings))]
    public async Task ARecordingBecomesASnapshot(string name)
    {
        JvmProfileSnapshot snapshot = await Read(name);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Path));
        Assert.NotEmpty(snapshot.Events);
    }

    [Fact]
    public async Task QuietEdgesOfTheRecordingAreIncluded()
    {
        JvmProfileSnapshot view = await Read("cpu-loop.jfr");
        // Duration in the golden recording's chunk header, including the time outside its events.
        Assert.Equal(410_126_200L, view.EndNs);
        Assert.True(view.Samples.Min(sample => sample.TimestampNanos) > 0);
    }

    [Fact]
    public async Task CpuSamplesStayApartFromNativeSamples()
    {
        JvmProfileSnapshot snapshot = await Read("cpu-loop.jfr");
        ProfileSeries execution = Assert.Single(snapshot.Available, series => series.Kind == ProfileMetricKind.ExecutionSamples);
        Assert.True(execution.Weight > 0);
        Assert.Equal(ProfileMetricUnit.Samples, execution.Unit);
        long executionSum = snapshot.Samples.Where(sample => sample.Kind == ProfileMetricKind.ExecutionSamples).Sum(sample => sample.Weight);
        long nativeSum = snapshot.Samples.Where(sample => sample.Kind == ProfileMetricKind.NativeSamples).Sum(sample => sample.Weight);
        Assert.Equal(executionSum, execution.Weight);
        Assert.Equal(nativeSum, snapshot.Available.Where(series => series.Kind == ProfileMetricKind.NativeSamples).Sum(series => series.Weight));
        Assert.Contains(snapshot.Frames, frame => frame.Method.MethodName.Length > 0);
    }

    [Fact]
    public async Task AllocationWeightsAreTheBytesTheRecordingNamed()
    {
        JvmProfileSnapshot snapshot = await Read("allocations.jfr");
        JvmProfileSnapshot allocated = snapshot.For(ProfileMetricKind.AllocatedBytes, Cancel);
        Assert.True(allocated.Weight > 0);
        Assert.Equal(ProfileMetricUnit.Bytes, allocated.Series!.Value.Unit);
        Assert.True(allocated.Series.Value.Quality.IsEstimated);
        Assert.NotEmpty(allocated.Allocations);
        long summed = 0;
        foreach (ProfileSample sample in snapshot.Samples)
        {
            if (sample.Kind == ProfileMetricKind.AllocatedBytes)
            {
                summed += sample.Weight;
                Assert.True(sample.Weight > 0);
            }
        }
        Assert.Equal(summed, allocated.Weight);
        Assert.All(allocated.Allocations, row => Assert.True(row.Bytes > 0));
    }

    [Fact]
    public async Task GcPausesShareAGcIdAndStayDistinctFromCollectorTime()
    {
        JvmProfileSnapshot snapshot = await Read("gc-pauses.jfr");
        Assert.NotEmpty(snapshot.Gc.Collections);
        Assert.NotEmpty(snapshot.Gc.Pauses);
        Assert.Contains(snapshot.Gc.Pauses, pause => snapshot.Gc.Collections.Any(collection => collection.Id == pause.GcId));
        Assert.Contains(snapshot.Gc.Collections, collection => collection.Collector.Length > 0 && collection.Cause.Length > 0);
        GcCollection first = Assert.Single(snapshot.Gc.Collections, collection => collection.Id.Value == 1);
        Assert.Equal(("G1Full", "System.gc()", 17_844_815L), (first.Collector, first.Cause, first.CollectorDurationNs));
        Assert.Equal((13_281_256L, 3_304_744L), (first.HeapBeforeBytes, first.HeapAfterBytes));
        Assert.All(snapshot.Gc.Collections, collection => Assert.True(collection.CollectorDurationNs >= 0 && collection.SumOfPausesNs >= 0));
    }

    [Fact]
    public async Task ContentionIsNanoseconds()
    {
        JvmProfileSnapshot snapshot = await Read("contention.jfr");
        ProfileSeries contention = Assert.Single(snapshot.Available, series => series.Kind == ProfileMetricKind.ContentionNs);
        Assert.True(contention.Weight > 0);
        Assert.Equal(ProfileMetricUnit.Nanoseconds, contention.Unit);
        Assert.Contains(snapshot.Events, type => type.Type is "jdk.JavaMonitorEnter" or "jdk.ThreadPark");
    }

    [Fact]
    public async Task KotlinAndJavaLambdaFramesKeepTheirNames()
    {
        JvmProfileSnapshot snapshot = await Read("kotlin-names.jfr");
        string[] methods = [.. snapshot.Frames.Select(frame => frame.Method.BinaryClassName + "." + frame.Method.MethodName)];
        Assert.Contains(methods, method => method.Contains("SampleKt.compute$default", StringComparison.Ordinal));
        Assert.Contains(methods, method => method.Contains("SampleKt.invokeSuspend", StringComparison.Ordinal));
        Assert.Contains(methods, method => method.Contains("SampleKt.lambda$compute$0", StringComparison.Ordinal));
        Assert.Contains(methods, method => method.Contains("SampleKt.compute$lambda$0", StringComparison.Ordinal));
        Assert.Contains(methods, method => method.Contains("RecordFixtures.lambda$", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACutSecondChunkKeepsThePrefix()
    {
        JvmProfileSnapshot snapshot = await Read("truncated-second-chunk.jfr");
        Assert.True(snapshot.Truncated);
        Assert.True(snapshot.Weight > 0 || snapshot.Events.Count > 0 || snapshot.Samples.Count > 0);
    }

    [Fact]
    public async Task ACutTailIsRefused()
    {
        ProfilerFileMisread error = await Assert.ThrowsAsync<ProfilerFileMisread>(() => Read("truncated-tail.jfr"));
        Assert.Contains("cut off", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ALimitedReadLeavesOutWhatDoesNotFitAndSaysSo()
    {
        string cpuLoop = Repo.At("tests", "fixtures", "profiling", "cpu-loop.jfr");
        // Sample and row caps leave complete stacks intact while bounding kept samples and rows.
        JfrReadLimits sampleLimits = JfrReadLimits.Default with { Samples = 2, Rows = 3 };
        JvmProfileSnapshot snapshot = await new JfrSnapshotReader(null, sampleLimits, null, null)
            .ReadFileAsync(cpuLoop, TestContext.Current.CancellationToken);
        Assert.Equal((2, 1L), (snapshot.Samples.Count, snapshot.DroppedSamples));
        Assert.InRange(snapshot.Events.Sum(type => type.Rows.Count), 1, 3);
        Assert.Equal(3, Assert.Single(snapshot.Events).Count);
        Assert.True(snapshot.DroppedEvents > 0);

        // Exhausting the frame cap mid-stack rejects the incomplete stack rather than splicing callers into a false leaf.
        JfrReadLimits frameLimits = JfrReadLimits.Default with { Frames = 5 };
        JvmProfileSnapshot frameCapped = await new JfrSnapshotReader(null, frameLimits, null, null)
            .ReadFileAsync(cpuLoop, TestContext.Current.CancellationToken);
        Assert.Equal(5, frameCapped.Frames.Count);
        Assert.Empty(frameCapped.Samples);
        Assert.True(frameCapped.DroppedFrames > 0);
        Assert.True(frameCapped.DroppedStacks > 0);
        Assert.Equal(3L, frameCapped.DroppedSamples);
    }

    [Fact]
    public async Task AReaderThatNeverStopsWritingIsEndedAtTheByteLimit()
    {
        string work = TestFolders.Create("wayfarer-jfr-endless-");
        try
        {
            (System.Diagnostics.ProcessStartInfo start, string pid) = await Child(work, "while (true) { System.out.println(\"row\\ta.B\\t1\\t-\\t0\\tx\"); }");
            JfrProtocol protocol = new("", JfrReadLimits.Default with { Bytes = 200_000 });
            await Assert.ThrowsAsync<ProfilerFailure>(() => JfrSnapshotReader.RunAsync(start, protocol, TestContext.Current.CancellationToken));
            AssertGone(pid);
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public async Task AReadGivenUpEndsTheReader()
    {
        string work = TestFolders.Create("wayfarer-jfr-silent-");
        try
        {
            (System.Diagnostics.ProcessStartInfo start, string pid) = await Child(work, "Thread.sleep(Long.MAX_VALUE);");
            using CancellationTokenSource given = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            Task reading = JfrSnapshotReader.RunAsync(start, new JfrProtocol("", JfrReadLimits.Default), given.Token);
            await Wait.UntilAsync(() => File.Exists(pid) || reading.IsCompleted, "the reader to start");
            await given.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
            AssertGone(pid);
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public void ACompilerIsLookedForInTheOtherJdks()
    {
        string work = TestFolders.Create("wayfarer-jfr-javac-");
        try
        {
            ToolingJvm jre = new(Path.Combine(work, "jre"), 25, "25", null);
            ToolingJvm jdk = new(Path.Combine(work, "jdk"), 21, "21", null);
            string javac = Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            Directory.CreateDirectory(Path.GetDirectoryName(javac)!);
            File.WriteAllText(javac, "");
            Assert.Equal(javac, JfrSnapshotReader.FindJavac(jre, [jre, jdk]));
            ProfilerFailure none = Assert.Throws<ProfilerFailure>(() => JfrSnapshotReader.FindJavac(jre, [jre]));
            Assert.Contains("javac", none.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public async Task ACompilerThatDoesNotStartIsAFailureInWords()
    {
        string work = TestFolders.Create("wayfarer-jfr-broken-");
        try
        {
            ToolingJvm broken = new(Path.Combine(work, "jdk"), 21, "21", null);
            string javac = Path.Combine(broken.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            Directory.CreateDirectory(Path.GetDirectoryName(javac)!);
            File.WriteAllText(javac, "not a program");
            JfrSnapshotReader reader = new(broken, JfrReadLimits.Default, () => [], Path.Combine(work, "cache"));
            await Assert.ThrowsAsync<ProfilerFailure>(() => reader.ReadFileAsync(Repo.At("tests", "fixtures", "profiling", "cpu-loop.jfr"), TestContext.Current.CancellationToken));
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    /// <summary>Events named as async-profiler names its own, a class two loaders each defined, and how the reader tells
    /// async-profiler's CPU samples from the JDK's.</summary>
    [Fact]
    public async Task AsyncProfilersEventsAndTwoLoadersOfOneClassAreReadAsTheyAre()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        ToolingJvm jdk = JdkEnvironment.Current.FindTooling();
        string work = TestFolders.Create("wayfarer-jfr-async-");
        try
        {
            string reader = await new JfrSnapshotReader().EnsureClassesAsync(jdk, cancel);
            string apart = Path.Combine(work, "apart");
            string main = Path.Combine(work, "main");
            Directory.CreateDirectory(apart);
            Directory.CreateDirectory(main);
            string javac = JfrSnapshotReader.FindJavac(jdk, []);
            await File.WriteAllTextAsync(Path.Combine(work, "Recorded.java"), Recorded, cancel);
            await File.WriteAllTextAsync(Path.Combine(work, "Twin.java"), "public class Twin implements Runnable { public void run() { Recorded.wall(1); } }\n", cancel);
            string path = string.Join(Path.PathSeparator, main, reader);
            await Run(javac, ["-cp", path, "-d", main, Path.Combine(work, "Recorded.java")]);
            await Run(javac, ["-cp", path, "-d", apart, Path.Combine(work, "Twin.java")]);
            string recording = Path.Combine(work, "async.jfr");
            IReadOnlyList<string> said = await Run(jdk.Java, ["-cp", path, "Recorded", apart, recording]);

            JvmProfileSnapshot snapshot = await JfrSnapshotReader.ReadAsync(recording, cancel);
            JvmProfileSnapshot wall = snapshot.For(ProfileMetricKind.WallClockSamples, Cancel);
            Assert.Equal(42, wall.Weight);
            Assert.Equal([1L, 1L, 40L], snapshot.Samples.Where(sample => sample.Kind == ProfileMetricKind.WallClockSamples).Select(sample => sample.Weight).Order());
            JvmMethodId[] twins = [.. wall.HotSpots.Select(spot => spot.Method).Where(method => method.BinaryClassName == "Twin")];
            Assert.Equal(2, twins.Length);
            Assert.NotEqual(twins[0], twins[1]);
            Assert.Equal(twins[0] with { ClassLoaderId = twins[1].ClassLoaderId }, twins[1]);
            Assert.All(twins, twin => Assert.NotEqual(0, twin.ClassLoaderId));

            Assert.Equal([("malloc (native)", 4096L), ("java.lang.String", 512L)], snapshot.Allocations.Select(type => (type.TypeName, type.Bytes)));
            Assert.True(snapshot.Available.Single(series => series.Kind == ProfileMetricKind.AllocatedBytes).Quality.IsEstimated);

            Assert.Equal(
            [
                "jdk Execution", "cpu CpuTime", "itimer CpuTime", "ctimer CpuTime", "wall Wall", "cpu+wall Wall", "cpu+wall CpuTime", "alloc Execution", "unnamed CpuTime",
            ], said);
        }
        finally
        {
            TestFolders.Delete(work);
        }

        async Task<IReadOnlyList<string>> Run(string program, string[] arguments)
        {
            ProcessResult ran = await new ChildProcessRunner().RunAsync(Passenger.Core.ChildProcesses.Command(program, arguments, work), cancellationToken: cancel);
            Assert.True(ran.ExitCode == 0, string.Join('\n', ran.Output.Select(line => line.Line)));
            return [.. ran.Output.Select(line => line.Line).Where(line => line.Length > 0)];
        }
    }

    private const string Recorded = """
        import java.net.URL;
        import java.net.URLClassLoader;
        import java.nio.file.Path;
        import jdk.jfr.Event;
        import jdk.jfr.Name;
        import jdk.jfr.Recording;

        public class Recorded {
            @Name("profiler.WallClockSample") static class Wall extends Event { int samples; }
            @Name("profiler.Malloc") static class Malloc extends Event { long size; }
            @Name("profiler.LiveObject") static class Live extends Event { Class<?> objectClass; long allocationSize; }
            @Name("jdk.ObjectAllocationSample") static class JavaAlloc extends Event { Class<?> objectClass; long weight; }

            public static void wall(int samples) { Wall wall = new Wall(); wall.samples = samples; wall.commit(); }

            public static void main(String[] args) throws Exception {
                try (Recording recording = new Recording()) {
                    recording.start();
                    wall(40);
                    URL[] apart = { Path.of(args[0]).toUri().toURL() };
                    URLClassLoader one = new URLClassLoader(apart);
                    URLClassLoader two = new URLClassLoader(apart);
                    ((Runnable) one.loadClass("Twin").getDeclaredConstructor().newInstance()).run();
                    ((Runnable) two.loadClass("Twin").getDeclaredConstructor().newInstance()).run();
                    Malloc malloc = new Malloc(); malloc.size = 4096; malloc.commit();
                    Live live = new Live(); live.objectClass = StringBuilder.class; live.allocationSize = 64; live.commit();
                    JavaAlloc javaAlloc = new JavaAlloc(); javaAlloc.objectClass = String.class; javaAlloc.weight = 512; javaAlloc.commit();
                    recording.stop();
                    recording.dump(Path.of(args[1]));
                }
                System.out.println("jdk " + JfrReader.executionKind(false, null, false, "STATE_RUNNABLE"));
                for (String event : new String[] { "cpu", "itimer", "ctimer" }) {
                    System.out.println(event + " " + JfrReader.executionKind(true, event, false, "STATE_DEFAULT"));
                }
                System.out.println("wall " + JfrReader.executionKind(true, "wall", false, "STATE_SLEEPING"));
                System.out.println("cpu+wall " + JfrReader.executionKind(true, "cpu", true, "STATE_SLEEPING"));
                System.out.println("cpu+wall " + JfrReader.executionKind(true, "cpu", true, "STATE_DEFAULT"));
                System.out.println("alloc " + JfrReader.executionKind(true, "alloc", false, "STATE_DEFAULT"));
                System.out.println("unnamed " + JfrReader.executionKind(true, null, false, "STATE_DEFAULT"));
            }
        }
        """;

    /// <summary>A Java program that writes the protocol's first line and its own process id to a file, then does as told.</summary>
    private static async Task<(System.Diagnostics.ProcessStartInfo Start, string Pid)> Child(string work, string then)
    {
        string source = Path.Combine(work, "Child.java");
        string pid = Path.Combine(work, "pid");
        await File.WriteAllTextAsync(source, $$"""
            public class Child {
                public static void main(String[] args) throws Exception {
                    java.nio.file.Path made = java.nio.file.Path.of(args[0] + ".new");
                    java.nio.file.Files.writeString(made, Long.toString(ProcessHandle.current().pid()));
                    java.nio.file.Files.move(made, java.nio.file.Path.of(args[0]));
                    System.out.println("WJFR\t2");
                    {{then}}
                }
            }
            """, TestContext.Current.CancellationToken);
        return (Passenger.Core.ChildProcesses.Command(JdkEnvironment.Current.FindTooling().Java, [source, pid], work), pid);
    }

    private static void AssertGone(string pid)
    {
        try
        {
            using System.Diagnostics.Process left = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(pid), System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(left.HasExited);
        }
        catch (ArgumentException)
        {
            // No process has the id: it is gone.
        }
    }

    private static Task<JvmProfileSnapshot> Read(string name) =>
        JfrSnapshotReader.ReadAsync(Repo.At("tests", "fixtures", "profiling", name), TestContext.Current.CancellationToken);
}
