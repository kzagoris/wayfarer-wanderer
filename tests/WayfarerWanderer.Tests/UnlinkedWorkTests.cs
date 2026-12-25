using System.Collections;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using WayfarerWanderer.Tests.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>A debug, a debugged test and a profile in a folder with nothing linked: every word, event and command line in its order. This file was run on 4fb74d1c, before
/// a linked build could be run, and what is expected is what that code said.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class UnlinkedWorkTests : IAsyncDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("unlinked-work-"));
    private readonly BuildToolWindow buildWindow = new();
    private readonly TestToolWindow testWindow = new();
    private readonly DebugToolWindow debugWindow = new();
    private readonly RecordedRuns runs = new();
    private readonly SessionTargetTests.NoAdapter adapter = new() { Starting = () => Task.CompletedTask };
    private readonly List<string> told = [];
    private ProjectSession? open;

    public async ValueTask DisposeAsync()
    {
        if (open is not null) await open.DisposeAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Two modules, the app on the library.</summary>
    private sealed class Model(JvmBuildSystem system) : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            JvmToolchain jdk = new(Path.Combine(workspaceRoot, "jdk"), 21, null);
            JvmModule Module(string id, params string[] uses)
            {
                string at = Path.Combine(workspaceRoot, id);
                JvmSourceSet Set(string name, params string[] needs)
                {
                    JvmClasspathEntry[] path = [.. needs.Prepend($"{id}:{name}").Select(set => new JvmClasspathEntry(Path.Combine(workspaceRoot, set.Split(':')[0], "out", set.Split(':')[1]), null, set) { Target = TestKeys.Set(set) })];
                    return new($"{id}:{name}", name, name == "test", [new(Path.Combine(at, "src", name, "java"), name == "test" ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)],
                        [Path.Combine(at, "out", name)], path[1..], path) { Key = TestKeys.Set($"{id}:{name}") };
                }
                return new(id, id, at, [], new JvmClasspath([], [], []), jdk, jdk, jdk, ["classes", "test"], [new JvmMainClass("demo.App", "")])
                {
                    Key = TestKeys.Module(id),
                    SourceSets = [Set("main", uses), Set("test", [$"{id}:main", .. uses])],
                };
            }
            return Task.FromResult(new WorkspaceCandidate(new(generation, workspaceRoot, system, Path.Combine(workspaceRoot, "build"), jdk, [Module("lib"), Module("app", "lib:main")])));
        }
    }

    private void Tell(string line)
    {
        lock (told) told.Add(line);
    }

    /// <summary>A command as it was to start: its folder, what of its environment is not this process's, and its words.</summary>
    private void Tell(ProcessStartInfo start)
    {
        Tell($"start in {start.WorkingDirectory}: {string.Join(' ', start.ArgumentList.Prepend(start.FileName).Append(start.Arguments)).Trim()}");
        foreach (DictionaryEntry one in new SortedList(start.Environment.ToDictionary(one => one.Key, one => one.Value ?? "")))
        {
            string? mine = Environment.GetEnvironmentVariable((string)one.Key);
            // Which JDKs a machine has is no part of it.
            if (mine != (string?)one.Value && !((string)one.Key).EndsWith("installations.paths", StringComparison.Ordinal)) Tell($"  {one.Key}={(mine is { Length: > 0 } ? ((string)one.Value!).Replace(mine, "<as it was>", StringComparison.Ordinal) : one.Value)}");
        }
    }

    [AvaloniaTheory]
    [InlineData("Gradle debug")]
    [InlineData("Gradle debug test")]
    [InlineData("Gradle debug test", true)]
    [InlineData("Gradle profile")]
    [InlineData("Gradle profile test")]
    [InlineData("Maven debug")]
    [InlineData("Maven debug test")]
    [InlineData("Maven debug test", true)]
    [InlineData("Maven profile")]
    [InlineData("Maven profile test")]
    public async Task WorkWithNothingLinkedIsAsItWas(string what, bool isToldEarly = false)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "What is expected was taken on Windows, with its wrappers and folders.");
        JvmBuildSystem system = what.StartsWith("Maven", StringComparison.Ordinal) ? JvmBuildSystem.Maven : JvmBuildSystem.Gradle;
        foreach (string wrapper in new[] { "mvnw.cmd", "gradlew.bat" }) File.WriteAllText(Path.Combine(root, wrapper), "@echo asked %*\r\n");
        Directory.CreateDirectory(Path.Combine(root, "app"));
        WorkspaceTrust.Trust(root);
        bool debugsTest = what.EndsWith("debug test", StringComparison.Ordinal);
        JvmBuild builds = new(runs);
        open = new(root, () => buildWindow, () => testWindow, () => debugWindow, null, () => new Model(system), builds)
        {
            DebugTransports = adapter,
            ProfilerState = Path.Combine(root, "state"),
            ProfilerTool = (snapshot, module) =>
            {
                Tell($"jcmd for {(ReferenceEquals(snapshot, open!.Snapshot) ? "the model" : "another model")}, {module?.Path ?? "no module"}");
                return new ToldJcmd().Client;
            },
        };
        await open.ImportAsync(Cancel);
        open.BuildRan += () => Tell("event: build ran");
        // The session posts the build's end to the window's thread. Held until that was told, the build's task ends after it, and not before as it mostly does.
        if (isToldEarly) builds.Ended += () => { if (!Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.Invoke(() => { }, DispatcherPriority.Background); };
        open.BuildEnded += well => Tell($"event: build ended {well}");
        open.TestsEnded += result => Tell($"event: tests ended {result.ExitCode}, cancelled {result.WasCancelled}: {string.Join(", ", result.Cases.Select(test => $"{test.Module} {test.ClassName}.{test.MethodName} {test.Outcome}"))}");
        open.TestOutcomesChanged += () => Tell("event: outcomes changed");
        open.DebugEnded += () => Tell("event: debug ended");
        open.Resumed += () => Tell("event: resumed");
        // Told on its own, as it comes beside the end of the build and not in an order with it.
        List<string> recordings = [];
        open.ProfilingEnded += (recording, file) => recordings.Add($"{recording.Target} ended, file {file is not null}");
        open.SnapshotChanged += () => Tell("event: model changed");
        debugWindow.Console.Started += (_, _) => Tell("event: a program started in the debug console");
        if (debugsTest) runs.Prints = "Listening for transport dt_socket at address: 5005";
        runs.Answer = async (start, cancel) =>
        {
            Tell(start);
            if (debugsTest) await new TaskCompletionSource().Task.WaitAsync(cancel);
            if (what.EndsWith("test", StringComparison.Ordinal))
            {
                string all = string.Join(' ', start.ArgumentList.Append(start.Arguments).Concat(start.Environment.Values.OfType<string>()));
                string id = Id().Match(all).Value;
                string at = system == JvmBuildSystem.Maven ? Path.Combine(root, "app", "target", "surefire-reports") : Path.Combine(root, ".wayfarer", "test-results", id, "app", "test");
                Directory.CreateDirectory(at);
                File.WriteAllText(Path.Combine(at, system == JvmBuildSystem.Maven ? $"TEST-demo.AppTest-wayfarer-{id}.xml" : "TEST-demo.AppTest.xml"),
                    "<testsuite name=\"demo.AppTest\"><testcase name=\"works\" classname=\"demo.AppTest\"/></testsuite>");
            }
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        JvmLaunchConfiguration app = new() { Name = "App", Module = "app", MainClass = "demo.App", VmOptions = ["-Xmx64m"], Arguments = ["a", "b c"] };
        TestSelector tests = TestSelector.ForMethod(system, "app", "demo.AppTest", "works");
        Task asked = what[(what.IndexOf(' ', StringComparison.Ordinal) + 1)..] switch
        {
            "debug" => open.DebugAsync(app, new Dictionary<string, int[]>()),
            "debug test" => open.DebugTestAsync(tests, Cancel),
            "profile" => open.ProfileAsync(app, cancellationToken: Cancel),
            _ => open.ProfileTestsAsync(tests, cancellationToken: Cancel),
        };
        string end = "done";
        try
        {
            await asked.WaitAsync(TimeSpan.FromSeconds(60), Cancel);
            if (asked is Task<ProcessResult> process) end = $"exit code {process.Result.ExitCode}";
        }
        catch (Exception error) when (error is not TimeoutException) { end = $"{error.GetType().Name}: {error.Message}"; }
        Dispatcher.UIThread.RunJobs();
        Tell($"end: {end}");
        Tell($"adapters {adapter.Started}, of the model {ReferenceEquals(adapter.Of, open.Snapshot)}");
        Tell($"debugger: {debugWindow.Status} | {open.LastDebugError}");
        if (open.Profiling is not null) await Wait.UntilAsync(() => recordings.Count > 0);
        Tell($"recorded: {open.Profiling?.Target ?? "nothing"}: {string.Join(", ", recordings)}");
        Tell("build window:");
        foreach (string line in buildWindow.Output) Tell("  " + line);
        // The terminal breaks its lines where it is full.
        Tell($"debug console, without its spaces: {string.Concat(debugWindow.Console.Text.Where(one => !char.IsWhiteSpace(one)))}");

        string said = Packed().Replace(string.Join('\n', told).Replace("\r", "", StringComparison.Ordinal), Unpacked).Replace(AppContext.BaseDirectory, "<app>\\", StringComparison.OrdinalIgnoreCase)
            .Replace(root, "<root>", StringComparison.OrdinalIgnoreCase).Replace(root.Replace('\\', '/'), "<root>", StringComparison.OrdinalIgnoreCase);
        said = Toolchains().Replace(Port().Replace(Took().Replace(Id().Replace(When().Replace(said, "-<when>.jfr"), "<id>"), "in <time>"), "<port>"), "");
        if (Environment.GetEnvironmentVariable("WAYFARER_UNLINKED_DUMP") is { Length: > 0 } dump) File.WriteAllText(Path.Combine(dump, what + ".txt"), said + "\n");
        // Two ends of a build are told, in the same words: the session's own, which has its place, and the one that is posted, which may be told any time after the debugger's end. Of a debugged
        // test that one alone may be elsewhere than it was: with it left out, all that is left is what it was, in its order.
        const string Posted = "event: build ran\n";
        string expected = AtTheBase[what];
        if (debugsTest && said != expected)
        {
            int from = said.IndexOf("event: debug ended\n", StringComparison.Ordinal);
            Assert.True(from >= 0, said);
            Assert.Equal(2, said.Split(Posted).Length - 1);
            Assert.Equal(2, said[from..].Split(Posted).Length - 1);
            expected = expected.Remove(expected.LastIndexOf(Posted, StringComparison.Ordinal), Posted.Length);
            said = said.Remove(said.IndexOf(Posted, StringComparison.Ordinal), Posted.Length);
        }
        Assert.Equal(expected, said);
    }

    /// <summary>What Gradle is given in base64, as it reads.</summary>
    private static string Unpacked(Match packed)
    {
        string text = packed.Value.Replace('-', '+').Replace('_', '/');
        return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='))).Replace(@"\\", @"\", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<=-Dwayfarer\.(run|testJvmArgs)=)[\w-]+")]
    private static partial Regex Packed();

    [GeneratedRegex(@"-\d{8}-\d{6}-[0-9a-f]{6}\.jfr")]
    private static partial Regex When();

    [GeneratedRegex(@" --global-toolchains .*?toolchains\.xml""?")]
    private static partial Regex Toolchains();

    [GeneratedRegex(@"\b[0-9a-f]{32}\b|(?<=wayfarer-|pids\\)[0-9a-f]{12}\b")]
    private static partial Regex Id();

    [GeneratedRegex(@"in \d+([.,]\d+)? ?m?s\b")]
    private static partial Regex Took();

    [GeneratedRegex(@"(?<=testDebugPort=|127\.0\.0\.1:)\d+")]
    private static partial Regex Port();
}
