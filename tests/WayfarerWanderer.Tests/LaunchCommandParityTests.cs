using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>Writes the command lines of every build, run, debug, test, profile, reload and preview a fixture's modules and mains can
/// be asked for to the folder that <c>WAYFARER_LAUNCH_DUMP</c> names, to be compared with those of another revision: no process of
/// them is started.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LaunchCommandParityTests
{
    private static readonly string? To = Environment.GetEnvironmentVariable("WAYFARER_LAUNCH_DUMP");

    private readonly List<string> lines = [];
    private readonly Recorder runner = new();
    private JdkEnvironment? jdks;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string> Fixtures => ["maven", "gradle", "maven-layouts", "gradle-layouts", "idea/course", "idea/multi", "idea/library", "idea/forms"];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task DumpAFixturesCommands(string fixture)
    {
        Assert.SkipWhen(To is null, "WAYFARER_LAUNCH_DUMP names no folder to write to.");
        string root = WorkspaceImportTests.Copy(fixture);
        WorkspaceTrust.Trust(root);
        try
        {
            await DumpAsync(await new ProjectHostImporter().ImportAsync(root, 1, Cancel), fixture);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>What the fixtures lack: a custom set with a main, a project of an included build, a sibling's test jar, a main typed by hand.</summary>
    [Theory]
    [InlineData(JvmBuildSystem.Gradle)]
    [InlineData(JvmBuildSystem.Maven)]
    [InlineData(JvmBuildSystem.Idea)]
    public async Task DumpAHandMadeProjectsCommands(JvmBuildSystem system)
    {
        Assert.SkipWhen(To is null, "WAYFARER_LAUNCH_DUMP names no folder to write to.");
        string root = TestFolders.Create("wayfarer-hand-made-");
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd", "gradlew", "gradlew.bat" }) File.WriteAllText(Path.Combine(root, wrapper), "");
        WorkspaceTrust.Trust(root);
        try
        {
            JvmToolchain jdk = new(JdkEnvironment.Current.FindTooling().Home, 17, null);
            JvmModule Made(string id, string path, string[] sets, params (string Set, string Module)[] uses)
            {
                string at = Path.Combine(root, path);
                JvmSourceSet Set(string name)
                {
                    string source = Directory.CreateDirectory(Path.Combine(at, "src", name, "java")).FullName;
                    File.WriteAllText(Path.Combine(source, "A.java"), "class A { }");
                    string output = Path.Combine(at, "out", name);
                    JvmClasspathEntry[] others = [.. uses.Where(use => use.Set == name).Select(use => new JvmClasspathEntry(Path.Combine(root, use.Module, "out", "main"), null, use.Module + ":main") { Target = TestKeys.Set(use.Module + ":main") })];
                    return new JvmSourceSet($"{id}:{name}", name, name == "test", [new(source, name == "test" ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [output], others,
                        [new JvmClasspathEntry(output, null, $"{id}:{name}") { Target = new(TestKeys.Module(id), name) }, .. others]) { Key = new(TestKeys.Module(id), name) };
                }
                return new(id, Path.GetFileName(path), at, jdk, jdk, jdk, ["classes", "test", "run"],
                    [.. sets.Where(name => name != "test").Select(name => new JvmMainClass($"example.{name}.Main", "") { SourceSet = name }), new JvmMainClass("example.Gone", "") { SourceSet = "gone" }])
                    { Key = TestKeys.Module(id), SourceSets = [.. sets.Select(Set)] };
            }
            JvmModule core = Made("core", "core", ["main", "test"]);
            JvmModule app = Made("app", "app", system == JvmBuildSystem.Gradle ? ["main", "jmh", "test"] : ["main", "test"], ("main", "core"), ("jmh", "core")) with
            {
                Siblings = system == JvmBuildSystem.Maven ? [new JvmSibling("core", "test-jar", "", "compile") { Target = core.Key }] : [],
            };
            JvmModule[] modules = system == JvmBuildSystem.Gradle ? [core, app, Made("lib:core", "lib", ["main", "test"])] : [core, app];
            WorkspaceSnapshot snapshot = new(1, root, system, Path.Combine(root, "build"), jdk, modules);
            foreach (string task in new[] { "", "run" })
            {
                JvmLaunchConfiguration typed = new() { Name = "Typed", Module = "app", MainClass = "typed.ByHand", BuildTask = task };
                await SayAsync($"app typed by hand {task} run", snapshot, async () => Start((await new JvmLaunch(runner, environment: jdks).PrepareAsync(snapshot, typed, cancellationToken: Cancel)).Start));
            }
            await DumpAsync(snapshot, "hand-made-" + system);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>The same lines of any model, whose launches go by <paramref name="jdks"/>.</summary>
    internal static async Task<IReadOnlyList<string>> LinesOfAsync(WorkspaceSnapshot snapshot, JdkEnvironment jdks)
    {
        LaunchCommandParityTests made = new() { jdks = jdks };
        await made.SayAllAsync(snapshot);
        return made.lines;
    }

    private async Task DumpAsync(WorkspaceSnapshot snapshot, string name)
    {
        await SayAllAsync(snapshot);
        await File.WriteAllLinesAsync(Path.Combine(Directory.CreateDirectory(To!).FullName, name.Replace('/', '-') + ".txt"), lines, Cancel);
    }

    private async Task SayAllAsync(WorkspaceSnapshot snapshot)
    {
        string root = snapshot.Root;
        await SayAsync("project", snapshot, () => new JvmBuild(runner).RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel));
        foreach (JvmModule module in snapshot.Modules) await ModuleAsync(snapshot, module);
        if (LanguageClassBridge.CompileRequest(snapshot, LanguageClassBridge.Parts(snapshot)) is { } bridge)
            await SayAsync("bridge", snapshot, () => new JvmBuild(runner).RunAsync(snapshot, bridge, cancellationToken: Cancel));
        if (GeneratedSources.Of(snapshot) is { Count: > 0 } generated)
            await SayAsync("generate", snapshot, () => new JvmBuild(runner).RunAsync(snapshot, GeneratedSources.Request(snapshot, generated), cancellationToken: Cancel));
    }

    private async Task ModuleAsync(WorkspaceSnapshot snapshot, JvmModule module)
    {
        string of = module.Id;
        await SayAsync($"{of} build", snapshot, () => new JvmBuild(runner).RunAsync(snapshot, JvmBuildRequest.Of(JvmTarget.To(snapshot, module)), cancellationToken: Cancel));
        foreach (JvmMainClass main in module.MainClasses)
        {
            JvmLaunchConfiguration plain = new() { Name = "Main", Module = of, MainClass = main.ClassName };
            JvmLaunchConfiguration full = plain with { VmOptions = ["-Xmx64m"], Arguments = ["a", "b c"], Profile = "dev", WorkingDirectory = snapshot.Root };
            foreach ((string kind, JvmLaunchConfiguration asked) in new[] { ("plain", plain), ("full", full), ("task", plain with { BuildTask = snapshot.BuildSystem == JvmBuildSystem.Maven ? "exec:java" : "run", Arguments = ["a"] }) })
            {
                string what = $"{of} {main.ClassName} {kind}";
                await SayAsync(what + " run", snapshot, async () => Start((await new JvmLaunch(runner, environment: jdks).PrepareAsync(snapshot, asked, cancellationToken: Cancel)).Start));
                await SayAsync(what + " debug", snapshot, async () => Start(await DirectJvmLaunchAdapter.ResolvedCommandAsync(await JvmDebugSession.DebugTargetAsync(snapshot, asked, Cancel), asked, Cancel, new JvmBuild(runner))));
                await SayAsync(what + " profile", snapshot, async () => Start((await JvmProfilingLaunch.PrepareAsync(snapshot, asked,
                    JvmProfilingRecording.New(Path.Combine(snapshot.Root, "state"), "x", JvmProfilingPreset.Default), build: new JvmBuild(runner), cancel: Cancel)).Start));
            }
            if (snapshot.BuildSystem == JvmBuildSystem.Gradle)
                await SayAsync($"{of} {main.ClassName} hot", snapshot, () => Task.Run(() => Start(ComposeHotReload.RunCommand(JvmTarget.Resolve(snapshot, plain), main.ClassName, ["a"]))));
        }
        foreach ((string kind, TestSelector tests) in new[] { ("module", TestSelector.ForModule(snapshot.BuildSystem, of)), ("class", TestSelector.ForClass(snapshot.BuildSystem, of, "example.AppTest")),
            ("package", TestSelector.ForPackage(snapshot.BuildSystem, of, "example")) })
        {
            foreach (string how in new[] { "run", "debug", "profile" })
            {
                await SayAsync($"{of} tests {kind} {how}", snapshot, async () =>
                {
                    TestInvocation invocation = new(Path.Combine(snapshot.Root, "results"), snapshot.Root, tests);
                    JvmBuildRequest request = invocation.BuildRequest(how == "debug" ? 5005 : null, how == "profile" ? ["-Xa"] : null, (await JvmTarget.ForTestsAsync(snapshot, tests, Cancel)).Target);
                    await new JvmBuild(runner).RunAsync(snapshot, request, cancellationToken: Cancel);
                });
            }
        }
        await SayAsync($"{of} fxml", snapshot, () => Task.Run(() => Start(FxmlPreviewer.Command(module, "previewer.jar").Start)));
        await SayAsync($"{of} form", snapshot, () => Task.Run(() => Start(FormPreviewer.Command(module, "previewer.jar").Start)));
        await SayAsync($"{of} compose", snapshot, () => Task.Run(() => Start(ComposePreviewer.Command(module, "previewer.jar").Start)));
        lines.Add($"{of} form roots: {Say(string.Join(' ', FormPreviewer.ResourceRoots(snapshot, module)), snapshot.Root)}");
        lines.Add($"{of} fxml roots: {Say(string.Join(' ', FxmlPreviewer.ResourceRoots(module)), snapshot.Root)}");
    }

    private void Start(ProcessStartInfo? start)
    {
        if (start is not null) runner.Starts.Add(start);
    }

    /// <summary>What a request starts, in order, or why it does not.</summary>
    private async Task SayAsync(string what, WorkspaceSnapshot snapshot, Func<Task> request)
    {
        runner.Starts.Clear();
        string? refused = null;
        try
        {
            await request();
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or FileNotFoundException or ProfilerFailure)
        {
            refused = error.Message;
        }
        foreach (ProcessStartInfo start in runner.Starts)
            lines.Add($"{what}: {Say($"[{start.FileName}] [{string.Join("] [", start.ArgumentList)}] in {start.WorkingDirectory} JAVA_HOME {(start.Environment.TryGetValue("JAVA_HOME", out string? home) ? home : "-")}", snapshot.Root)}");
        if (refused is not null) lines.Add($"{what}: refused, {Say(refused, snapshot.Root)}");
    }

    private static string Say(string said, string root)
    {
        said = Regex.Replace(said, @"(-Dwayfarer\.(?:run|testJvmArgs)=)([\w-]+)",
            found => found.Groups[1].Value + Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(found.Groups[2].Value)).Replace(@"\\", @"\", StringComparison.Ordinal));
        foreach (string spelled in new[] { root, PathNames.Canonical(root) }) said = said.Replace(spelled, "<root>", StringComparison.OrdinalIgnoreCase);
        return Regex.Replace(said, @"(?<=wayfarer-helpers-\w+[\\/])\d+|wayfarer-forms-\w+|\b[0-9a-f]{32}\b|\b[0-9a-f]{12}\b|x-\d{8}-\d{6}-[0-9a-f]{6}", "<id>").Replace("\r", "", StringComparison.Ordinal).Replace("\n", " / ", StringComparison.Ordinal);
    }

    private sealed class Recorder : IChildProcessRunner
    {
        public List<ProcessStartInfo> Starts { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Starts.Add(start);
            return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
        }
    }
}
