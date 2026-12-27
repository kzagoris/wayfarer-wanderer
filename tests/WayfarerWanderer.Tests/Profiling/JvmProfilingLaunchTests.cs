using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>What Profile starts: Run's own command with the recording's options in the program's JVM alone, and a refusal
/// in words where a build task starts the program itself.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmProfilingLaunchTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer profile, launch ");

    public JvmProfilingLaunchTests() => WorkspaceTrust.Trust(root);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string State => Path.Combine(root, "state");

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    [Fact]
    public void ADirectLaunchRecordsAheadOfTheInspectorAndTheConfigurationsOptions()
    {
        string home = Jdk("jdk", 21, "java.base jdk.jfr");
        ProcessStartInfo java = ChildProcesses.Command(Path.Combine(home, "bin", "java"), ["-Xmx1g", "-cp", "x", "example.App"]);
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.HighDetail);
        JvmProfilingLaunch.WithRecording(java, recording, "-javaagent:inspector.jar=x");
        Assert.Equal([recording.JvmArgument, "-Xlog:jfr*=error", "-javaagent:inspector.jar=x", "-Xmx1g", "-cp", "x", "example.App"], java.ArgumentList);
        // The folder's space and comma would each end the path unquoted.
        Assert.StartsWith($"-XX:StartFlightRecording=name={recording.Name},filename={JfrOptions.StartupValue(recording.Path)},settings=", recording.JvmArgument, StringComparison.Ordinal);
        Assert.EndsWith(",dumponexit=true", recording.JvmArgument, StringComparison.Ordinal);
        Assert.Contains("wayfarer-high-detail.jfc", recording.JvmArgument, StringComparison.Ordinal);
        Assert.Matches("^wayfarer-[0-9a-f]{12}$", recording.Name);
        Assert.StartsWith(State, recording.Path, StringComparison.Ordinal);
        Assert.False(java.Environment.TryGetValue("JAVA_TOOL_OPTIONS", out string? leaked) && leaked!.Contains("FlightRecording", StringComparison.Ordinal));
    }

    [Fact]
    public void ARuntimeThatCannotRecordIsRefusedBeforeItIsStarted()
    {
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default);
        ProfilerFailure slim = Assert.Throws<ProfilerFailure>(() => JvmProfilingLaunch.WithRecording(
            ChildProcesses.Command(Path.Combine(Jdk("slim", 21, "java.base"), "bin", "java"), []), recording, null));
        Assert.Contains("jdk.jfr", slim.Message, StringComparison.Ordinal);
        ProfilerFailure old = Assert.Throws<ProfilerFailure>(() => JvmProfilingLaunch.WithRecording(
            ChildProcesses.Command(Path.Combine(Jdk("old", 8, null), "bin", "java"), []), recording, null));
        Assert.Contains("Java 11 or later", old.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGradleLaunchGivesTheOptionsToItsJavaExecAloneAndLeavesTheConfiguration()
    {
        WorkspaceSnapshot snapshot = Gradle();
        JvmLaunchConfiguration configuration = new() { Module = "app", MainClass = "example.App", VmOptions = ["-Xmx1g"] };
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default);
        JvmProfilingPlan plan = await JvmProfilingLaunch.PrepareAsync(snapshot, configuration, recording, "-javaagent:inspector.jar=x", cancel: Cancel);
        Assert.Equal(["-Xmx1g"], configuration.VmOptions);
        // Who runs the JVM is asked of it: the wrapper's process is not the program's.
        Assert.NotNull(plan.Handoff);
        Assert.Empty(plan.Handoff.Seen());
        Assert.Contains(":app:wayfarerRun", plan.Start.ArgumentList);
        string[] options = [.. RunRequest(plan.Start).GetProperty("jvmArgs").EnumerateArray().Select(option => option.GetString()!)];
        Assert.Equal([.. plan.Handoff.JvmArguments, recording.JvmArgument, "-javaagent:inspector.jar=x", "-Xmx1g"], options);
        Assert.DoesNotContain(plan.Start.ArgumentList, argument => argument.Contains("StartFlightRecording", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Start.Environment, pair => pair.Value?.Contains("StartFlightRecording", StringComparison.Ordinal) == true);
        plan.Handoff.Delete();
    }

    [Fact]
    public async Task TheHandoffReadsTheJvmsProcessIdAndGivesUpWithTheProgram()
    {
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default);
        JvmPidHandoff handoff = JvmPidHandoff.New(recording);
        string file = handoff.JvmArguments[1];
        string path = file[(file.IndexOf("file=", StringComparison.Ordinal) + "file=".Length)..].Trim('"');
        TaskCompletionSource ended = new();
        Task<int?> waiting = handoff.WaitAsync(ended.Task, Cancel);
        await File.WriteAllTextAsync(path.Replace("%p", "4321", StringComparison.Ordinal), "", Cancel);
        Assert.Equal(4321, await waiting);
        handoff.Delete();
        JvmPidHandoff none = JvmPidHandoff.New(recording);
        ended.SetResult();
        Assert.Null(await none.WaitAsync(ended.Task, Cancel));
        none.Delete();
    }

    [Fact]
    public async Task TheHandoffIsThisUsersAloneAndTakesOnlyOneProcessIdThatCanBeTheLaunchs()
    {
        JvmPidHandoff handoff = JvmPidHandoff.New(JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default));
        string file = handoff.JvmArguments[1];
        string folder = Path.GetDirectoryName(file[(file.IndexOf("file=", StringComparison.Ordinal) + "file=".Length)..].Trim('"'))!;
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(own, File.GetUnixFileMode(folder));
            Assert.Equal(own, File.GetUnixFileMode(Path.GetDirectoryName(folder)!));
        }
        foreach (string name in new[] { "pid-0", "pid--5", "pid-abc", "pid-12.0", "pid-99999999999", "other" })
        {
            File.WriteAllText(Path.Combine(folder, name), "");
        }
        Assert.Empty(handoff.Seen());
        File.WriteAllText(Path.Combine(folder, "pid-4321"), "");
        Assert.Equal([4321], handoff.Seen());
        Assert.True(handoff.Began(4321, DateTime.Now));
        // A process that began before the launch, or after its JVM said its id, has the id of another.
        Assert.False(handoff.Began(4321, DateTime.Now.AddMinutes(-1)));
        Assert.False(handoff.Began(4321, DateTime.Now.AddMinutes(1)));
        File.WriteAllText(Path.Combine(folder, "pid-4322"), "");
        ProfilerFailure several = await Assert.ThrowsAsync<ProfilerFailure>(() => handoff.WaitAsync(Task.CompletedTask, Cancel));
        Assert.Contains("4321, 4322", several.Message, StringComparison.Ordinal);
        handoff.Delete();
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void AStartupOptionAndAJcmdCommandEachQuoteWhatWouldEndAValue()
    {
        // Of the two kinds, the one a build tool's Java can hand on: on Windows it puts an option with a space in double quotes itself.
        char startup = OperatingSystem.IsWindows() ? '\'' : '"';
        foreach ((Func<string, string> value, char quote) in new (Func<string, string>, char)[] { (JfrOptions.StartupValue, startup), (JfrOptions.CommandValue, '"') })
        {
            Assert.Equal("/plain/a.jfr", value("/plain/a.jfr"));
            Assert.Equal(@"C:\Users\me\a.jfr", value(@"C:\Users\me\a.jfr"));
            Assert.Equal($"{quote}C:\\My Files\\a.jfr{quote}", value(@"C:\My Files\a.jfr"));
            Assert.Equal($"{quote}/a b/c,d.jfr{quote}", value("/a b/c,d.jfr"));
            Assert.Equal("\"/it's/a.jfr\"", value("/it's/a.jfr"));
            Assert.Equal("'/a\"b/a.jfr'", value("/a\"b/a.jfr"));
            Assert.Throws<ProfilerFailure>(() => value("/a\"b'c/a.jfr"));
            Assert.Throws<ProfilerFailure>(() => value("/a b\\"));
            foreach (string broken in new[] { "/a\nVM.exit", "/a\rb", "/a\0b", "/a\tb", "/a\u0085b" })
            {
                ProfilerFailure refused = Assert.Throws<ProfilerFailure>(() => value(broken));
                Assert.DoesNotContain(refused.Message, char.IsControl);
            }
        }
    }

    [Fact]
    public void MavenTestsThatWouldHaveNoJvmOrTwoAreRefused()
    {
        JvmModule Module(string name, params JvmSibling[] siblings)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(Path.Combine(folder, "src", "test", "java", "example"));
            JvmToolchain toolchain = new(null, 21, null);
            return new JvmModule(name, name, folder, toolchain, toolchain, toolchain, [], [])
            {
                Key = TestKeys.Module(name),
                SourceSets = [HandModels.Set(name, "test", true, new JvmSourceRoot(Path.Combine(folder, "src", "test", "java"), JvmSourceKind.TestJava))],
                Siblings = [.. siblings.Select(sibling => sibling with { Target = TestKeys.Module(sibling.Module) })],
            };
        }
        JvmModule core = Module("core"), middle = Module("middle", new JvmSibling("core", "jar", "", "compile"));
        JvmModule app = Module("app", new JvmSibling("middle", "jar", "", "compile")), later = Module("later", new JvmSibling("app", "jar", "", "compile"));
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, "pom.xml", app.ImportToolchain, [core, middle, app, later]);
        TestSelector selector = new(JvmBuildSystem.Maven, "app", "example.AppTest$Inner", "greets");
        static string Test(JvmModule module) => Path.Combine(module.Root, "src", "test", "java", "example", "AppTest.java");
        File.WriteAllText(Test(app), "");
        // Not made for app, so its tests are not run with app's.
        File.WriteAllText(Test(later), "");
        Assert.Null(JvmProfilingLaunch.WhyNotTests(snapshot, selector));
        File.WriteAllText(Test(core), "");
        Assert.Contains("'core'", JvmProfilingLaunch.WhyNotTests(snapshot, selector), StringComparison.Ordinal);
        File.Delete(Test(core));

        static string Pom(string forks) => $"""
            <project xmlns="http://maven.apache.org/POM/4.0.0"><build><pluginManagement><plugins><plugin>
            <artifactId>maven-surefire-plugin</artifactId><configuration>{forks}</configuration></plugin></plugins></pluginManagement></build></project>
            """;
        File.WriteAllText(Path.Combine(root, "pom.xml"), Pom("<forkCount>0</forkCount>"));
        Assert.Contains("forkCount", JvmProfilingLaunch.WhyNotTests(snapshot, selector), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(app.Root, "pom.xml"), Pom("<forkCount>2</forkCount>"));
        Assert.Null(JvmProfilingLaunch.WhyNotTests(snapshot, selector));
        File.WriteAllText(Path.Combine(app.Root, "pom.xml"), Pom("<forkMode>never</forkMode>"));
        Assert.NotNull(JvmProfilingLaunch.WhyNotTests(snapshot, selector));
        File.WriteAllText(Path.Combine(app.Root, "pom.xml"), Pom("<forkCount>${forks}</forkCount>"));
        Assert.Null(JvmProfilingLaunch.WhyNotTests(snapshot, selector));
    }

    [Fact]
    public async Task AConfigurationSavedForAMainClassIsFoundAsItIsNow()
    {
        LaunchConfigurationStore store = new(Path.Combine(root, "launches"));
        Assert.Null(store.Find("app", "example.App"));
        JvmLaunchConfiguration saved = new() { Name = "App", Module = "app", MainClass = "example.App", BuildTask = "bootRun" };
        await store.SaveAsync(saved, Cancel);
        Assert.Equal("bootRun", store.Find("app", "example.App")?.BuildTask);
        Assert.Null(store.Find("core", "example.App"));
        File.WriteAllText(Path.Combine(root, "launches", "broken.json"), "{");
        Assert.Contains("bootRun", JvmProfilingLaunch.WhyNot(Gradle(), store.Find("app", "example.App")!), StringComparison.Ordinal);
        await store.DeleteAsync(saved.Id, Cancel);
        Assert.Null(store.Find("app", "example.App"));
    }

    [Fact]
    public async Task ABuildTaskThatRunsTheProgramItselfIsRefused()
    {
        WorkspaceSnapshot snapshot = Gradle();
        JvmLaunchConfiguration configuration = new() { Module = "app", MainClass = "example.App", BuildTask = "bootRun" };
        Assert.Contains("bootRun", JvmProfilingLaunch.WhyNot(snapshot, configuration), StringComparison.Ordinal);
        JvmProfilingRecording recording = JvmProfilingRecording.New(State, "App", JvmProfilingPreset.Default);
        ProfilerFailure refused = await Assert.ThrowsAsync<ProfilerFailure>(() => JvmProfilingLaunch.PrepareAsync(snapshot, configuration, recording, cancel: Cancel));
        Assert.Contains("Attach Profiler", refused.Message, StringComparison.Ordinal);
        Assert.Null(JvmProfilingLaunch.WhyNot(snapshot, configuration with { BuildTask = "" }));
    }

    [Fact]
    public void AMavenTestIsRecordedInOneForkBesideTheProjectsArgLine()
    {
        TestInvocation invocation = new(Path.Combine(root, "reports"), root, new TestSelector(JvmBuildSystem.Maven, "app", "example.AppTest", "greets"));
        IReadOnlyList<string> arguments = invocation.BuildRequest(profiling: ["-Xlog:a", "-XX:StartFlightRecording=filename=\"/a b/c,d.jfr\""]).AdditionalArguments;
        Assert.Contains("-Dmaven.surefire.debug='-Xlog:a' '-XX:StartFlightRecording=filename=\"/a b/c,d.jfr\"'", arguments);
        Assert.Contains("-DforkCount=1", arguments);
        Assert.Contains("-DreuseForks=true", arguments);
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("-DargLine", StringComparison.Ordinal));
        Assert.DoesNotContain(invocation.BuildRequest().AdditionalArguments, argument => argument.Contains("surefire.debug", StringComparison.Ordinal));
    }

    [Fact]
    public void AGradleTestIsHandedItsOptionsThroughTheInitScript()
    {
        TestInvocation invocation = new(Path.Combine(root, "reports"), root, new TestSelector(JvmBuildSystem.Gradle, "app", "example.AppTest"));
        string[] options = ["-Xlog:a", "-XX:StartFlightRecording=filename=\"/a b/c,d.jfr\""];
        IReadOnlyList<string> arguments = invocation.BuildRequest(profiling: options).AdditionalArguments;
        const string property = "-Dwayfarer.testJvmArgs=";
        string encoded = Assert.Single(arguments, argument => argument.StartsWith(property, StringComparison.Ordinal))[property.Length..];
        Assert.Equal(options, JsonSerializer.Deserialize<string[]>(System.Buffers.Text.Base64Url.DecodeFromChars(encoded)));
        string script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Gradle", "test-reports.gradle"));
        Assert.Contains("-Dwayfarer.testTask=:app:test", arguments);
        Assert.Contains("taskPath == testTask", script, StringComparison.Ordinal);
        Assert.Contains("t.jvmArgs(testJvmArgs)", script, StringComparison.Ordinal);
        Assert.Contains("t.maxParallelForks = 1", script, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => invocation.BuildRequest(debugPort: 5005, profiling: options));
    }

    [Fact]
    public void OnlyOneTestClassOrMethodIsProfiled()
    {
        Assert.Null(JvmProfilingLaunch.WhyNotTests(new TestSelector(JvmBuildSystem.Maven, "app", "example.AppTest")));
        Assert.Null(JvmProfilingLaunch.WhyNotTests(new TestSelector(JvmBuildSystem.Gradle, "app", "example.AppTest", "greets")));
        Assert.NotNull(JvmProfilingLaunch.WhyNotTests(new TestSelector(JvmBuildSystem.Maven, "app", "")));
        Assert.NotNull(JvmProfilingLaunch.WhyNotTests(new TestSelector(JvmBuildSystem.Maven, "app", "", Package: "example")));
        Assert.NotNull(JvmProfilingLaunch.WhyNotTests(new TestSelector(JvmBuildSystem.Idea, "app", "example.AppTest")));
    }

    [Fact]
    public void OnlyAVerifiedPidMarksAListedJvmAsActive()
    {
        LocalJvmProcess[] found = [new(1, "example.App", ""), new(2, "org.gradle.wrapper.GradleWrapperMain", ""), new(3, "example.Other", ""), new(4, "example.Other", "")];
        Assert.Equal(1, ProjectSession.ActiveAmong(found, 1));
        Assert.Null(ProjectSession.ActiveAmong(found, 99));
        Assert.Null(ProjectSession.ActiveAmong(found, null));
    }

    [Fact]
    public void ARecordingCutShortIsNotWhole()
    {
        string whole = Path.Combine(root, "whole.jfr");
        byte[] chunk = [.. "FLR\0"u8, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 20, 1, 2, 3, 4];
        File.WriteAllBytes(whole, [.. chunk, .. chunk]);
        Assert.True(JvmProfilingSession.IsWhole(whole));
        File.WriteAllBytes(whole, [.. chunk, .. chunk.AsSpan(0, 18)]);
        Assert.False(JvmProfilingSession.IsWhole(whole));
        File.WriteAllBytes(whole, []);
        Assert.False(JvmProfilingSession.IsWhole(whole));
    }

    private WorkspaceSnapshot Gradle()
    {
        File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"), string.Empty);
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        JvmModule app = new("app", "app", Path.Combine(root, "app"), toolchain, toolchain, toolchain,
            ["classes", "run", "bootRun"], [new JvmMainClass("example.App", Path.Combine(root, "app", "App.java"))]) { Key = TestKeys.Module("app") };
        return new WorkspaceSnapshot(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [app]);
    }

    private string Jdk(string name, int feature, string? modules)
    {
        string home = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
        File.WriteAllText(Path.Combine(home, "release"),
            $"JAVA_VERSION=\"{(feature == 8 ? "1.8.0_402" : feature + ".0.1")}\"\n" + (modules is null ? "" : $"MODULES=\"{modules}\"\n"));
        return home;
    }

    private static JsonElement RunRequest(ProcessStartInfo start)
    {
        const string property = "-Dwayfarer.run=";
        string encoded = Assert.Single(start.ArgumentList, argument => argument.StartsWith(property, StringComparison.Ordinal));
        return JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(encoded.AsSpan(property.Length))).RootElement.Clone();
    }
}
