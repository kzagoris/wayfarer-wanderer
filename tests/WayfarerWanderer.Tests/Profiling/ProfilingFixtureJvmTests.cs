using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Reads the golden <c>.jfr</c> files with the tooling JDK's <c>jdk.jfr.consumer.RecordingFile</c>, which the
/// binary header checks do not. It starts a JVM, so it stays with the other JVM tests.</summary>
[Collection(JvmTrustCollection.Name)]
[Trait("Category", "JVM")]
public sealed class ProfilingFixtureJvmTests
{
    [Fact]
    public async Task RecordingsParseAsRealJfrEvents()
    {
        ToolingJvm jdk = JdkEnvironment.Current.FindTooling();
        string java = jdk.Java;
        string javac = Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        string work = TestFolders.Create("wayfarer-jfr-fixtures-");
        try
        {
            string source = Path.Combine(work, "CountRecordings.java");
            await File.WriteAllTextAsync(source, Source, TestContext.Current.CancellationToken);
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(javac, ["--release", "21", source], work),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(compiled.ExitCode == 0, string.Join('\n', compiled.Output.Select(line => line.Line)));

            string fixtures = Repo.At("tests/fixtures/profiling");
            ProcessResult ran = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(java, ["-cp", work, "CountRecordings", fixtures], work),
                cancellationToken: TestContext.Current.CancellationToken);
            string output = string.Join('\n', ran.Output.Select(line => line.Line));
            Assert.True(ran.ExitCode == 0, output);

            Dictionary<string, int> counts = [];
            List<string> frames = [];
            string? truncated = null;
            int prefix = -1;
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] parts = line.Split(' ');
                switch (parts[0])
                {
                    case "count" when parts.Length == 4:
                        counts[parts[1] + " " + parts[2]] = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "frame" when parts.Length == 3:
                        frames.Add(parts[1]);
                        break;
                    case "truncated" when parts.Length >= 2:
                        truncated = parts[1];
                        break;
                    case "prefix" when parts.Length >= 2:
                        prefix = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                }
            }

            Assert.True(counts["cpu-loop.jfr jdk.ExecutionSample"] > 0);
            Assert.True(counts["allocations.jfr jdk.ObjectAllocationSample"] > 0);
            Assert.True(counts["gc-pauses.jfr jdk.GarbageCollection"] > 0);
            Assert.True(counts["gc-pauses.jfr jdk.GCPhasePause"] > 0);
            Assert.True(counts["gc-pauses.jfr jdk.GCHeapSummary"] > 0);
            Assert.True(counts["contention.jfr jdk.JavaMonitorEnter"] > 0);
            Assert.True(counts["contention.jfr jdk.ThreadPark"] > 0);
            Assert.True(counts["kotlin-names.jfr jdk.ExecutionSample"] > 0);
            Assert.Contains("SampleKt.compute$default", frames);
            Assert.Contains("SampleKt.invokeSuspend", frames);
            Assert.Contains("SampleKt.lambda$compute$0", frames);
            Assert.Contains("SampleKt.compute$lambda$0", frames);
            Assert.Contains(frames, frame => frame.StartsWith("RecordFixtures.lambda$", StringComparison.Ordinal));
            Assert.Equal("refused", truncated);
            Assert.True(prefix > 0);
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    private const string Source = """
        import java.nio.file.Path;
        import java.util.TreeMap;
        import jdk.jfr.consumer.RecordedEvent;
        import jdk.jfr.consumer.RecordedFrame;
        import jdk.jfr.consumer.RecordedMethod;
        import jdk.jfr.consumer.RecordedStackTrace;
        import jdk.jfr.consumer.RecordingFile;

        public final class CountRecordings {
            public static void main(String[] args) throws Exception {
                Path dir = Path.of(args[0]);
                count(dir.resolve("cpu-loop.jfr"), "jdk.ExecutionSample");
                count(dir.resolve("allocations.jfr"), "jdk.ObjectAllocationSample");
                count(dir.resolve("gc-pauses.jfr"), "jdk.GarbageCollection");
                count(dir.resolve("gc-pauses.jfr"), "jdk.GCPhasePause");
                count(dir.resolve("gc-pauses.jfr"), "jdk.GCHeapSummary");
                count(dir.resolve("contention.jfr"), "jdk.JavaMonitorEnter");
                count(dir.resolve("contention.jfr"), "jdk.ThreadPark");
                count(dir.resolve("kotlin-names.jfr"), "jdk.ExecutionSample");
                frames(dir.resolve("kotlin-names.jfr"));
                refuse(dir.resolve("truncated-tail.jfr"));
                prefix(dir.resolve("truncated-second-chunk.jfr"));
            }

            private static void count(Path path, String name) throws Exception {
                int found = 0;
                try (RecordingFile file = new RecordingFile(path)) {
                    while (file.hasMoreEvents()) {
                        RecordedEvent event = file.readEvent();
                        if (event.getEventType().getName().equals(name)) {
                            found++;
                        }
                    }
                }
                System.out.println("count " + path.getFileName() + " " + name + " " + found);
            }

            private static void frames(Path path) throws Exception {
                TreeMap<String, Integer> frames = new TreeMap<>();
                try (RecordingFile file = new RecordingFile(path)) {
                    while (file.hasMoreEvents()) {
                        RecordedEvent event = file.readEvent();
                        if (!event.getEventType().getName().equals("jdk.ExecutionSample")) {
                            continue;
                        }
                        RecordedStackTrace stack = event.getStackTrace();
                        if (stack == null) {
                            continue;
                        }
                        for (RecordedFrame frame : stack.getFrames()) {
                            RecordedMethod method = frame.getMethod();
                            if (method == null || method.getType() == null) {
                                continue;
                            }
                            String key = method.getType().getName() + "." + method.getName();
                            frames.merge(key, 1, Integer::sum);
                        }
                    }
                }
                for (var entry : frames.entrySet()) {
                    String key = entry.getKey();
                    if (key.startsWith("SampleKt.") || key.startsWith("RecordFixtures.lambda$")) {
                        System.out.println("frame " + key + " " + entry.getValue());
                    }
                }
            }

            private static void refuse(Path path) {
                try (RecordingFile file = new RecordingFile(path)) {
                    while (file.hasMoreEvents()) {
                        file.readEvent();
                    }
                    System.out.println("truncated read");
                } catch (Exception ex) {
                    System.out.println("truncated refused " + ex.getClass().getSimpleName());
                }
            }

            private static void prefix(Path path) {
                int found = 0;
                try (RecordingFile file = new RecordingFile(path)) {
                    while (file.hasMoreEvents()) {
                        file.readEvent();
                        found++;
                    }
                    System.out.println("prefix " + found + " clean");
                } catch (Exception ex) {
                    System.out.println("prefix " + found + " " + ex.getClass().getSimpleName());
                }
            }
        }
        """;
}
