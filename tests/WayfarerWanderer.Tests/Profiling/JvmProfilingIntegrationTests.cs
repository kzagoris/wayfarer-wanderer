using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Live recordings of real JVMs: one started here, one attached to, one a Gradle daemon starts, and a test's fork;
/// each ended in every way a person or the program itself may end it.</summary>
[Collection(JvmTrustCollection.Name)]
[Trait("Category", "JVM")]
public sealed class JvmProfilingIntegrationTests : IDisposable
{
    /// <summary>Works until told to end: for so many milliseconds, or for good.</summary>
    private const string Busy = """
        public final class Busy {
            static volatile double kept;

            static void work() {
                double sum = 0;
                for (int i = 1; i < 200_000; i++) sum += Math.sin(i) * Math.sqrt(i);
                kept = sum;
            }

            public static void main(String[] args) {
                long until = args.length > 0 && args[0].matches("[0-9]+") ? System.currentTimeMillis() + Long.parseLong(args[0]) : Long.MAX_VALUE;
                System.out.println("busy");
                while (System.currentTimeMillis() < until) work();
            }
        }
        """;

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    // A space and a comma, which Flight Recorder's options and jcmd's end a value at.
    private readonly string root = TestFolders.Create("wayfarer profile, live ");
    private readonly string home = JdkEnvironment.Current.ToolingJvms().Select(jvm => jvm.Home)
        .First(home => File.Exists(Path.Combine(home, "bin", Tool("jcmd"))) && File.Exists(Path.Combine(home, "bin", Tool("jlink"))));
    private readonly List<Process> started = [];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string State => Path.Combine(root, "state");

    // Beside other test processes jcmd itself may take longer to start than a person would wait for it.
    private JcmdClient Jcmd => new(JcmdClient.Locate([home]).Executable) { ListLimit = Limit, CommandLimit = Limit };

    public void Dispose()
    {
        foreach (Process process in started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
        }
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    [Fact]
    public async Task AProgramStartedHereIsSnapshotRecordedOnThenStoppedWithItsProfile()
    {
        (JvmProfilingSession session, IJvmProgram program) = await LaunchAsync();
        await using (program)
        {
            await ReadyAsync(session);
            Assert.Equal(program.ProcessId, session.ProcessId);
            string snapshot = await Wait.ForTaskAsync(session.SnapshotAsync(), Limit);
            Assert.Equal(JvmRecordingState.Recording, session.State);
            await HasSamplesAsync(snapshot);

            string last = await Wait.ForTaskAsync(session.StopProfilingAsync(), Limit);
            Assert.NotEqual(snapshot, last);
            Assert.Equal(last, await session.Ended);
            Assert.Equal(JvmRecordingState.Stopped, session.State);
            Assert.False(program.Exited.IsCompleted);
            await HasSamplesAsync(last);
            // The same recording again, which the JVM wrote to the file it was started with, is not kept.
            Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(last)!, "*.jfr").Length);

            Assert.Null(session.WhyNot(JvmRecordingAction.StopProgram));
            await Wait.ForTaskAsync(session.StopProgramAsync(), Limit);
            Assert.True(program.Exited.IsCompleted);
            await session.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopProgramWritesTheRecordingBeforeTheProgramEnds()
    {
        (JvmProfilingSession session, IJvmProgram program) = await LaunchAsync();
        await using (program)
        {
            await ReadyAsync(session);
            string? last = await Wait.ForTaskAsync(session.StopProgramAsync(), Limit);
            Assert.True(program.Exited.IsCompleted);
            Assert.Equal(JvmRecordingState.ProgramStopped, session.State);
            Assert.Equal(last, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(last)!, "*.jfr")));
            await HasSamplesAsync(last!);
            await Assert.ThrowsAsync<ProfilerFailure>(session.SnapshotAsync);
        }
    }

    [Fact]
    public async Task AProgramThatEndsByItselfLeavesTheRecordingItWrote()
    {
        // The helper runs on the tooling JDK, but a recorded application can target an older release.
        IEnumerable<string> targets = JdkEnvironment.Current.ToolingJvms()
            .Where(jdk => jdk.Feature is 11 or 17 or 21 or 25 && File.Exists(Path.Combine(jdk.Home, "bin", Tool("jcmd"))))
            .DistinctBy(jdk => jdk.Feature)
            .Select(jdk => jdk.Home)
            .Prepend(home).Distinct();
        foreach (string target in targets)
        {
            (JvmProfilingSession session, IJvmProgram program) = await LaunchAsync(target, "2500");
            await using (program)
            await using (session)
            {
                string? last = await Wait.ForTaskAsync(session.Ended, Limit);
                Assert.Equal(JvmRecordingState.ProgramExited, session.State);
                Assert.True(last is not null, $"{target}: {session.Problem}");
                await HasSamplesAsync(last);
            }
        }
    }

    [Fact]
    public async Task AStopOrAnExitUnderASnapshotNeverHangs()
    {
        for (int round = 0; round < 3; round++)
        {
            (JvmProfilingSession session, IJvmProgram program) = await LaunchAsync();
            await using (program)
            {
                await ReadyAsync(session);
                Task<string> snapshot = session.SnapshotAsync();
                Task<string?> stop = session.StopProgramAsync();
                await Assert.ThrowsAsync<ProfilerFailure>(session.StopProgramAsync);
                string? last = await Wait.ForTaskAsync(stop, Limit);
                await Wait.ForTaskAsync(Task.WhenAny(snapshot), Limit);
                Assert.True(snapshot.IsCompletedSuccessfully || snapshot.Exception!.InnerException is ProfilerFailure, snapshot.Exception?.ToString());
                Assert.Equal(JvmRecordingState.ProgramStopped, session.State);
                await HasSamplesAsync(last!);
            }

            (session, IJvmProgram killed) = await LaunchAsync();
            await using (killed)
            {
                await ReadyAsync(session);
                Task<string> snapshot = session.SnapshotAsync();
                killed.Stop();
                await Wait.ForTaskAsync(Task.WhenAny(snapshot), Limit);
                await Wait.ForTaskAsync(session.Ended, Limit);
                Assert.Equal(JvmRecordingState.ProgramExited, session.State);
                Assert.True(snapshot.IsCompletedSuccessfully || snapshot.Exception!.InnerException is ProfilerFailure, snapshot.Exception?.ToString());
                await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
            }
        }
    }

    [Fact]
    public async Task AnAttachedJvmOutlivesItsRecordingHoweverThatEnds()
    {
        Process external = await StartBusyAsync(home, "serve", "--password=hunter2");
        LocalJvmProcess listed = Assert.Single(await Jcmd.ListLocalJvmsAsync(Cancel), process => process.Pid == external.Id);
        Assert.Equal(("Busy", "serve --password=***"), (listed.MainClass, listed.DisplayArgs));

        JvmProfilingSession session = await AttachAsync(external);
        Assert.True(session.IsReady);
        Assert.NotNull(session.WhyNot(JvmRecordingAction.StopProgram));
        await HasSamplesAsync(await Wait.ForTaskAsync(session.SnapshotAsync(), Limit));
        await Assert.ThrowsAsync<ProfilerFailure>(session.StopProgramAsync);
        await HasSamplesAsync(await Wait.ForTaskAsync(session.StopProfilingAsync(), Limit));
        Assert.False(external.HasExited);

        session = await AttachAsync(external);
        await Wait.ForTaskAsync(session.DetachAsync(), Limit);
        Assert.Equal(JvmRecordingState.Detached, session.State);
        Assert.Null(await session.Ended);
        Assert.False(external.HasExited);

        session = await AttachAsync(external);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
        Assert.False(external.HasExited);
        ProcessResult left = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(Jcmd.Executable, [external.Id.ToString(), "JFR.check"]), cancellationToken: Cancel);
        Assert.DoesNotContain(left.Output, line => line.Line.Contains("wayfarer-", StringComparison.Ordinal));

        session = await AttachAsync(external);
        external.Kill();
        Assert.Null(await Wait.ForTaskAsync(session.Ended, Limit));
        Assert.Equal(JvmRecordingState.ProgramExited, session.State);
    }

    [Fact]
    public async Task ARuntimeWithoutFlightRecorderAndAProcessThatIsGoneSayWhy()
    {
        string slim = Path.Combine(root, "slim");
        ProcessResult linked = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(Path.Combine(home, "bin", Tool("jlink")),
            ["--add-modules", "java.base", "--output", slim]), cancellationToken: Cancel);
        Assert.True(linked.ExitCode == 0, string.Join('\n', linked.Output.Select(line => line.Line)));
        Process external = await StartBusyAsync(slim);
        ProfilerFailure lacking = await Assert.ThrowsAsync<ProfilerFailure>(() => AttachAsync(external));
        Assert.Contains("jdk.jfr", lacking.Message, StringComparison.Ordinal);
        Assert.False(external.HasExited);
        Assert.Contains("jdk.jfr", JvmProfilingLaunch.WhyNoRecorder(slim), StringComparison.Ordinal);
        Assert.Throws<ProfilerFailure>(() => JcmdClient.Locate([slim]));

        external.Kill();
        await external.WaitForExitAsync(Cancel);
        ProfilerFailure gone = await Assert.ThrowsAsync<ProfilerFailure>(() => AttachAsync(external));
        Assert.Contains("has ended", gone.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGradleProgramIsFollowedInItsOwnJvmAndNotItsWrappers()
    {
        string folder = Fixture("gradle-layouts", Path.Combine("app", "src", "main", "java", "example", "app", "App.java"), BusyApp);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(folder, 1, Cancel);
            JvmLaunchConfiguration configuration = new() { Module = snapshot.Modules.Single(m => m.Name == "app").Id, MainClass = "example.app.App" };
            JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default);
            JvmProfilingPlan plan = await JvmProfilingLaunch.PrepareAsync(snapshot, configuration, recording, cancel: Cancel);
            List<string> output = [];
            await using IJvmProgram program = await new PipedProgramHost(line => { lock (output) { output.Add(line); } }).StartAsync(plan.Start, Cancel);
            JvmProfilingSession session = JvmProfilingSession.Launched(JcmdClient.Locate(snapshot), recording,
                JvmProfiledProgram.ThroughBuild(program.Exited, program.Stop, plan.Handoff!));
            await Wait.UntilAsync(() => session.IsReady || program.Exited.IsCompleted, "Gradle's program", limit: TimeSpan.FromMinutes(4));
            Assert.True(session.IsReady, string.Join('\n', output));
            Assert.NotEqual(program.ProcessId, session.ProcessId);
            LocalJvmProcess listed = Assert.Single(await Jcmd.ListLocalJvmsAsync(Cancel), process => process.Pid == session.ProcessId);
            Assert.Equal("example.app.App", listed.MainClass);
            using Process jvm = Process.GetProcessById(listed.Pid);
            await HasSamplesAsync(await Wait.ForTaskAsync(session.SnapshotAsync(), Limit), "example/app/App");
            string? last = await Wait.ForTaskAsync(session.StopProgramAsync(), Limit);
            await HasSamplesAsync(last!, "example/app/App");
            Assert.True(jvm.HasExited);
            plan.Handoff!.Delete();
        }
        finally
        {
            await ReleaseAsync(folder);
        }
    }

    [AvaloniaTheory]
    [InlineData("maven-layouts")]
    [InlineData("gradle-layouts")]
    public async Task ATestIsRecordedInItsOneForkWhateverTheBuildSays(string fixture)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && fixture == "maven-layouts",
            "Windows' mvnw.cmd takes the %p of the log's name for a variable of its own: docs/todo.md, Profiling tests of a Maven project on Windows.");
        string folder = Fixture(fixture, Path.Combine("app", "src", "test", "java", "example", "app", "AppTest.java"), BusyTest);
        // Options and forks of the build's own, which the recording's go beside or over; and for Gradle another test task
        // run first, in a JVM that is not to be recorded.
        if (fixture == "maven-layouts")
        {
            string pom = Path.Combine(folder, "app", "pom.xml");
            File.WriteAllText(pom, File.ReadAllText(pom).Replace("<plugins>",
                "<plugins><plugin><artifactId>maven-surefire-plugin</artifactId><configuration><argLine>-Dfixture.kept=yes</argLine></configuration></plugin>", StringComparison.Ordinal));
        }
        else
        {
            File.AppendAllText(Path.Combine(folder, "app", "build.gradle.kts"),
                """

                val early by tasks.registering(Test::class) {
                    testClassesDirs = sourceSets.test.get().output.classesDirs
                    classpath = sourceSets.test.get().runtimeClasspath
                    useJUnitPlatform()
                    jvmArgs("-Dfixture.kept=yes")
                }
                tasks.test { dependsOn(early); jvmArgs("-Dfixture.kept=yes"); maxParallelForks = 4; setForkEvery(1) }

                """);
        }
        BuildToolWindow builds = new();
        ProjectSession session = new(folder, builds, new TestToolWindow(), new DebugToolWindow()) { ProfilerState = State };
        try
        {
            string? ended = null;
            session.ProfilingEnded += (_, file) => ended = file;
            await session.OpenAsync(Cancel);
            WorkspaceSnapshot snapshot = session.Snapshot ?? await session.ImportAsync(Cancel);
            TestSelector selector = new(snapshot.BuildSystem, snapshot.Modules.Single(m => m.Name == "app").Id, "example.app.AppTest", "greets");
            TestRunResult result = await session.ProfileTestsAsync(selector, cancellationToken: Cancel);
            Assert.True(result.ExitCode == 0, string.Join('\n', builds.Output));
            Assert.Equal(fixture == "maven-layouts" ? 1 : 2, result.Cases.Count);
            Assert.All(result.Cases, test => Assert.Equal(TestOutcome.Passed, test.Outcome));
            await Wait.UntilAsync(() => ended is not null);
            Assert.Equal(JvmRecordingState.ProgramExited, session.Profiling!.State);
            Assert.Null(session.Profiling.Problem);
            Assert.Equal("AppTest.greets", session.Profiling.Target);
            await HasSamplesAsync(ended!, "example/app/AppTest");
            Assert.False(session.IsRunning);
            Assert.Empty(Directory.GetDirectories(Path.Combine(State, "profiler", "pids")));
        }
        finally
        {
            await session.DisposeAsync();
            await ReleaseAsync(folder);
        }
    }

    [AvaloniaFact]
    public async Task TestsThatMavenRunsInItsOwnJvmLeaveNoRecordingAndSayWhy()
    {
        string folder = Fixture("maven-layouts", Path.Combine("app", "src", "test", "java", "example", "app", "AppTest.java"), BusyTest);
        // In a profile, which only Maven can tell is on.
        string pom = Path.Combine(folder, "app", "pom.xml");
        File.WriteAllText(pom, File.ReadAllText(pom).Replace("</project>", """
            <profiles><profile><id>inside</id><activation><activeByDefault>true</activeByDefault></activation><build><plugins><plugin>
            <artifactId>maven-surefire-plugin</artifactId><configuration><forkCount>0</forkCount></configuration>
            </plugin></plugins></build></profile></profiles></project>
            """, StringComparison.Ordinal));
        BuildToolWindow builds = new();
        ProjectSession session = new(folder, builds, new TestToolWindow(), new DebugToolWindow()) { ProfilerState = State };
        try
        {
            await session.OpenAsync(Cancel);
            WorkspaceSnapshot snapshot = session.Snapshot ?? await session.ImportAsync(Cancel);
            TestSelector selector = new(snapshot.BuildSystem, snapshot.Modules.Single(m => m.Name == "app").Id, "example.app.AppTest", "greets");
            TestRunResult result = await session.ProfileTestsAsync(selector, cancellationToken: Cancel);
            Assert.True(result.Cases.Count == 1, string.Join('\n', builds.Output));
            Assert.Null(await Wait.ForTaskAsync(session.Profiling!.Ended, Limit));
            Assert.Contains("forkCount", session.Profiling.Problem, StringComparison.Ordinal);
            Assert.False(session.IsRunning);
            Assert.Empty(Directory.GetDirectories(Path.Combine(State, "profiler", "pids")));
        }
        finally
        {
            await session.DisposeAsync();
            await ReleaseAsync(folder);
        }
    }

    [AvaloniaFact]
    public async Task StopWritesTheRecordingOfAProfiledProgramAndAttachLeavesAnothersRunning()
    {
        string folder = Fixture("maven-layouts", Path.Combine("app", "src", "main", "java", "example", "app", "App.java"), BusyApp);
        ProjectSession session = new(folder, new BuildToolWindow(), new TestToolWindow(), new DebugToolWindow()) { ProfilerState = State };
        try
        {
            await session.OpenAsync(Cancel);
            WorkspaceSnapshot snapshot = session.Snapshot ?? await session.ImportAsync(Cancel);
            JvmLaunchConfiguration configuration = new() { Module = snapshot.Modules.Single(m => m.Name == "app").Id, MainClass = "example.app.App" };
            Task<ProcessResult> run = session.ProfileAsync(configuration, cancellationToken: Cancel);
            await Wait.UntilAsync(() => session.Profiling?.IsReady == true || run.IsCompleted, "the profiled program", limit: TimeSpan.FromMinutes(4));
            Assert.False(run.IsCompleted, run.Exception?.ToString() ?? "The program ended.");
            Assert.Empty(configuration.VmOptions);
            Assert.True(session.IsProfiling);
            (IReadOnlyList<LocalJvmProcess> listed, int? active) = await session.ListLocalJvmsAsync(Cancel);
            Assert.Equal(session.Profiling!.ProcessId, active);
            Assert.Equal(active, listed[0].Pid);
            await Assert.ThrowsAsync<ProfilerFailure>(() => session.AttachProfilerAsync(listed[0], cancellationToken: Cancel));

            JvmProfilingSession launched = session.Profiling;
            await Wait.ForTaskAsync(session.CancelAsync(), Limit);
            Assert.True(run.IsCompleted);
            Assert.Equal(JvmRecordingState.ProgramStopped, launched.State);
            await HasSamplesAsync((await launched.Ended)!, "example/app/App");

            Process external = await StartBusyAsync(home);
            JvmProfilingSession attached = await session.AttachProfilerAsync(new LocalJvmProcess(external.Id, "Busy", ""), JvmProfilingPreset.HighDetail, Cancel);
            await HasSamplesAsync(await Wait.ForTaskAsync(session.SnapshotProfilingAsync(), Limit));
            await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
            Assert.Equal(JvmRecordingState.Detached, attached.State);
            Assert.False(external.HasExited);
        }
        finally
        {
            await session.DisposeAsync();
            await ReleaseAsync(folder);
        }
    }

    private static string Tool(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    internal static string BusyApp => Busy.Replace("public final class Busy", "public final class App", StringComparison.Ordinal).Insert(0, "package example.app;\n");

    private const string BusyTest = """
        package example.app;

        import static org.junit.jupiter.api.Assertions.assertEquals;

        import org.junit.jupiter.api.Test;

        class AppTest {
            static volatile double kept;

            static void work() {
                double sum = 0;
                for (int i = 1; i < 200_000; i++) sum += Math.sin(i) * Math.sqrt(i);
                kept = sum;
            }

            @Test
            void greets() {
                assertEquals("yes", System.getProperty("fixture.kept"));
                long until = System.currentTimeMillis() + 2500;
                while (System.currentTimeMillis() < until) work();
            }
        }
        """;

    internal static string Fixture(string fixture, string source, string text)
    {
        string folder = WorkspaceImportTests.Copy(fixture);
        foreach (string script in new[] { "mvnw", "gradlew" }.Select(name => Path.Combine(folder, name)).Where(File.Exists))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute);
            }
        }
        File.WriteAllText(Path.Combine(folder, source), text);
        if (fixture == "maven-layouts")
        {
            // The import fixture deliberately requests Java 22. Profiling needs only the tooling baseline.
            string pom = Path.Combine(folder, "app", "pom.xml");
            File.WriteAllText(pom, File.ReadAllText(pom).Replace("<maven.compiler.release>22</maven.compiler.release>",
                "<maven.compiler.release>21</maven.compiler.release>", StringComparison.Ordinal));
        }
        if (fixture == "gradle-layouts")
        {
            // Gradle runs on any JDK here that can run it, and its modules on one that is here, not on the releases the
            // fixture asks for.
            File.Delete(Path.Combine(folder, "gradle", "gradle-daemon-jvm.properties"));
            int feature = JdkEnvironment.Current.ToolingJvms().Select(jvm => JdkRelease.FeatureAt(jvm.Home)).First(feature => feature is >= 17 and <= 25)!.Value;
            foreach (string script in Directory.GetFiles(folder, "build.gradle*", SearchOption.AllDirectories))
            {
                File.WriteAllText(script, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(script), @"JavaLanguageVersion\.of\(\d+\)", $"JavaLanguageVersion.of({feature})"));
            }
        }
        WorkspaceTrust.Trust(folder);
        return folder;
    }

    internal static async Task ReleaseAsync(string folder)
    {
        await ProjectHosts.ReleaseAsync(folder);
        WorkspaceTrust.TakeBack(folder);
        TestFolders.Delete(folder);
    }

    private async Task<string> CompileAsync()
    {
        string classes = Path.Combine(root, "classes");
        if (!File.Exists(Path.Combine(classes, "Busy.class")))
        {
            string source = Path.Combine(root, "Busy.java");
            File.WriteAllText(source, Busy);
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(Path.Combine(home, "bin", Tool("javac")), ["--release", "11", "-d", classes, source]), cancellationToken: Cancel);
            Assert.True(compiled.ExitCode == 0, string.Join('\n', compiled.Output.Select(line => line.Line)));
        }
        return classes;
    }

    private async Task<(JvmProfilingSession Session, IJvmProgram Program)> LaunchAsync(string? runtime = null, params string[] arguments)
    {
        runtime ??= home;
        string classes = await CompileAsync();
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "Busy", JvmProfilingPreset.Default);
        ProcessStartInfo java = JvmProfilingLaunch.WithRecording(
            ChildProcesses.Command(Path.Combine(runtime, "bin", Tool("java")), ["-cp", classes, "Busy", .. arguments]), recording, null);
        IJvmProgram program = await new PipedProgramHost(_ => { }).StartAsync(java, Cancel);
        return (JvmProfilingSession.Launched(JcmdClient.Locate([runtime]), recording, JvmProfiledProgram.Direct(program),
            // Beside other test processes the last recording may take longer than a person would wait for it.
            new JvmProfilingLimits { Finalizing = TimeSpan.FromMinutes(1) }), program);
    }

    /// <summary>A Java program no part of Wayfarer started.</summary>
    private async Task<Process> StartBusyAsync(string runtime, params string[] arguments)
    {
        ProcessStartInfo start = new(Path.Combine(runtime, "bin", Tool("java")), ["-cp", await CompileAsync(), "Busy", .. arguments]) { RedirectStandardOutput = true };
        Process process = Process.Start(start)!;
        started.Add(process);
        Assert.Equal("busy", await process.StandardOutput.ReadLineAsync(Cancel));
        return process;
    }

    private Task<JvmProfilingSession> AttachAsync(Process external) =>
        JvmProfilingSession.AttachAsync(Jcmd, external.Id, "Busy", JvmProfilingPreset.Default, State, Cancel);

    private static async Task ReadyAsync(JvmProfilingSession session)
    {
        await Wait.UntilAsync(() => session.IsReady);
        await Wait.ForAsync(TimeSpan.FromSeconds(1), "samples to be taken");
    }

    private static async Task HasSamplesAsync(string file, string type = "Busy")
    {
        JvmProfileSnapshot snapshot = await JfrSnapshotReader.ReadAsync(file, Cancel);
        Assert.True(snapshot.Weight > 0, $"{file} holds no sample");
        Assert.Contains(snapshot.HotSpots, spot => spot.Method.ToString().Contains(type.Replace('/', '.'), StringComparison.Ordinal) || spot.Method.ToString().Contains(type, StringComparison.Ordinal));
    }
}
