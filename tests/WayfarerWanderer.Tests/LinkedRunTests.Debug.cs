using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>The same two builds, each debugged and profiled on its own JDK: classes, files and tests have the same names in both, and breakpoints stand in both.</summary>
public sealed partial class LinkedRunTests
{
    private const string Sources = "core/src/main/java/";

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task EachBuildIsDebuggedAndProfiledOnItsJdkInItsOwnFiles()
    {
        int[] jdks = RealBuilds.Jdks();
        Builds(jdks[0], jdks[1]);
        foreach (string build in new[] { "desktop", "server" })
        {
            Write($"{build}/{Sources}example/Stops.java", """
                package example;

                public class Stops {
                    public static void main(String[] args) {
                        System.out.println(Main.seen("stops"));
                        odd.Odd.say();
                    }
                }

                """);
            // In a folder that is not its package's, so that its path is not told by its name.
            Write($"{build}/{Sources}Odd.java", """
                package odd;

                public class Odd {
                    public static void say() {
                        System.out.println("odd");
                    }
                }

                """);
            RealBuilds.Busy(root, build);
        }
        List<string> tools = [];
        DebugToolWindow debugWindow = new();
        open = new(root, () => buildWindow, () => new TestToolWindow(), () => debugWindow, builds: new JvmBuild(runs), cache: Path.Combine(state, WorkspaceModelCache.FileName))
        {
            ProfilerState = Path.Combine(state, "recordings"),
            ProfilerTool = (snapshot, module) =>
            {
                JcmdClient tool = JcmdClient.Locate(snapshot, module);
                tools.Add(tool.Executable);
                return tool;
            },
        };
        foreach (string build in new[] { "desktop", "server" })
        {
            Assert.Null((await Session.Linked.LinkAsync(In(build), null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => Session.Linked.Builds.Any(one => PathNames.Same(one.Snapshot.Root, In(build))), build + " to be imported", () => string.Join('\n', Session.Linked.View.Slices.Select(slice => slice.Health)), Long);
        }

        string Source(string build, string file) => PathNames.Canonical(In([build, .. (Sources + file).Split('/')]));
        string test = "core/src/test/java/example/MainTest.java";
        int says = Array.FindIndex(File.ReadAllLines(In("desktop", test)), line => line.Contains("String says", StringComparison.Ordinal)) + 1;
        foreach (string build in new[] { "desktop", "server" })
        {
            Session.Breakpoints.Add(new App.Debugging.LineBreakpoint(Source(build, "example/Stops.java"), build == "desktop" ? 4 : 5));
            Session.Breakpoints.Add(new App.Debugging.LineBreakpoint(Source(build, "Odd.java"), 4));
            Session.Breakpoints.Add(new App.Debugging.LineBreakpoint(PathNames.Canonical(In(build, test)), says - 1));
        }

        List<(string? Path, int Line)> stops = [];
        List<string> homes = [];
        Session.Paused += pause => stops.Add((pause.Frames[0].Path, pause.Frames[0].Line));
        foreach ((string build, string wrapper, int jdk) in new[] { ("desktop", "gradlew", jdks[0]), ("server", "mvnw", jdks[1]) })
        {
            JvmOwnerKey owner = Owner(build);
            await DebuggedAsync(Session.DebugAsync(new JvmLaunchConfiguration { Name = "Stops", Module = "core", MainClass = "example.Stops", Owner = owner }), jdk,
                (Source(build, "example/Stops.java"), build == "desktop" ? 5 : 6), (Source(build, "Odd.java"), 5));
            StartedBy(build, wrapper);

            Task<TestRunResult> tests = Session.DebugTestAsync(TestSelector.ForMethod(owner.System, "core", "example.MainTest", "says") with { Owner = owner }, Cancel);
            await DebuggedAsync(tests, jdk, (PathNames.Canonical(In(build, test)), says));
            Assert.True((await tests).ExitCode == 0, Output);
            Assert.Equal(TestOutcome.Passed, Session.TestOutcomeFor("example.MainTest", "says", "core", owner: owner));
            if (build == "desktop") Assert.Null(Session.TestOutcomeFor("example.MainTest", "says", "core", owner: Owner("server")));
            StartedBy(build, wrapper);
        }
        // Gradle may take one of several JDKs of a version for its tests: what differs is the version.
        Assert.Equal([jdks[0], jdks[1]], homes.Select(home => JdkRelease.FeatureAt(home)!.Value).Distinct());

        foreach ((string build, string other, int jdk) in new[] { ("desktop", "server", jdks[0]), ("server", "desktop", jdks[1]) })
        {
            JvmProfilingSession? recorded = null;
            string? file = null;
            void Ended(JvmProfilingSession recording, string? written) => (recorded, file) = (recording, written);
            Session.ProfilingEnded += Ended;
            tools.Clear();
            Assert.True((await Session.ProfileAsync(new JvmLaunchConfiguration { Name = "Busy", Module = "core", MainClass = "example.Busy", Owner = Owner(build) }, cancellationToken: Cancel)).ExitCode == 0, Output);
            await Wait.UntilAsync(() => recorded is not null, "the recording's end");
            Session.ProfilingEnded -= Ended;
            RealBuilds.Seen seen = Said("busy");
            Assert.True(PathNames.Same(seen.Folder, In(build, "core")), seen.Folder);
            Assert.Equal((jdk, true, false), (seen.Java, seen.Has(In(build)), seen.Has(In(other))));
            Assert.Equal(jdk, JdkRelease.FeatureAt(Path.GetDirectoryName(Path.GetDirectoryName(Assert.Single(tools)))!));
            Assert.Equal($"Busy ({build})", recorded!.Target);
            JvmProfileSnapshot profile = await JfrSnapshotReader.ReadAsync(file!, Cancel);
            Assert.Contains(profile.HotSpots, spot => spot.Method.ToString().Contains($"{build}Work", StringComparison.Ordinal));
            Assert.DoesNotContain(profile.HotSpots, spot => spot.Method.ToString().Contains($"{other}Work", StringComparison.Ordinal));
        }

        // Goes on at each stop until the work ends, and says that it stopped where it was to and nowhere else, on its JDK.
        async Task DebuggedAsync(Task work, int jdk, params (string? Path, int Line)[] expected)
        {
            stops.Clear();
            for (int seen = 0; ; seen++)
            {
                await Wait.UntilAsync(() => stops.Count > seen || work.IsCompleted, "a stop or the end", () => Output + debugWindow.Status, Long);
                if (stops.Count <= seen) break;
                JvmDebugVariable home = await Session.EvaluateAsync("System.getProperty(\"java.home\")", Session.LastPause!.Frames[0].Id);
                homes.Add(home.Value.Trim('"').Replace("\\\\", "\\", StringComparison.Ordinal));
                Assert.Equal(jdk, JdkRelease.FeatureAt(homes[^1]));
                await Session.ResumeAsync(debug => debug.ContinueAsync(), throwOnError: true);
            }
            await work;
            Assert.True(expected.SequenceEqual(stops), $"{string.Join(", ", stops)}\n{Session.LastDebugError}\n{Output}");
        }
    }
}
