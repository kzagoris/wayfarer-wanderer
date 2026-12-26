using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using WayfarerWanderer.Tests.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>What a session starts where something changes between the asking and the start: the project is read again, the request is
/// stopped or the folder's trust taken back, as it waits for an import, for Maven's turn, for the compile or for the debug adapter. The
/// import and the processes answer when the test says.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SessionTargetTests : IAsyncDisposable
{
    private const string Java = "java";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly string root = TestFolders.Create("wayfarer-session-target-");
    private readonly BuildToolWindow buildWindow = new();
    private readonly TestToolWindow testWindow = new();
    private readonly DebugToolWindow debugWindow = new();
    private readonly RunToolWindow runWindow = new();
    private int consoles;
    private readonly Models models = new();
    private readonly RecordedRuns runs = new();
    private readonly NoAdapter adapter = new();
    private ProjectSession? open;

    public SessionTargetTests()
    {
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd", "gradlew", "gradlew.bat" }) File.WriteAllText(Path.Combine(root, wrapper), "");
        TestFolders.MakeExecutable(Path.Combine(root, "mvnw"), Path.Combine(root, "gradlew"));
        WorkspaceTrust.Trust(root);
        // Where a program or a debuggee really starts: in a console's terminal, which no other count has.
        debugWindow.Console.Started += (_, _) => consoles++;
        runWindow.Console.Started += (_, _) => consoles++;
    }

    public async ValueTask DisposeAsync()
    {
        if (open is not null) await open.DisposeAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ProjectSession Session => open!;

    private IEnumerable<string> Programs => runs.Starts.Select(start => Path.GetFileNameWithoutExtension(start.FileName));

    private int Said(string words) => buildWindow.Output.Count(line => line.Contains(words, StringComparison.Ordinal));

    private static JvmLaunchConfiguration App => new() { Name = "App", Module = "app", MainClass = "demo.App" };

    private JvmModule Module(string id, string jdk = "jdk", string library = "one.jar", params string[] sets)
    {
        string at = Path.Combine(root, id);
        JvmToolchain home = new(Path.Combine(root, jdk), 21, null);
        return new(id, id, at, [], new JvmClasspath([], [], []), home, home, home, ["classes", "test", "check", "integration"], [new JvmMainClass("demo.App", "")])
        {
            Key = TestKeys.Module(id),
            SourceSets = [.. sets.Prepend("main").Select(name =>
            {
                string output = Path.Combine(at, "out", name);
                bool test = name != "main";
                return new JvmSourceSet($"{id}:{name}", name, test, [new(Path.Combine(at, "src", name), test ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [output], [],
                    [new(output, null, $"{id}:{name}") { Target = new(TestKeys.Module(id), name) }, new(Path.Combine(root, library), "a:one:1", null)]) { Key = new(TestKeys.Module(id), name) };
            })],
        };
    }

    private void Write(string path)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "");
    }

    /// <summary>Opens a session whose first model has <paramref name="modules"/>.</summary>
    private Task OpenAsync(JvmBuildSystem system, params JvmModule[] modules) => OpenAsync(system, console: false, modules);

    /// <param name="system">The build.</param>
    /// <param name="console">Whether Run starts programs in its window's console, as in the IDE.</param>
    /// <param name="modules">The first model's.</param>
    private async Task OpenAsync(JvmBuildSystem system, bool console, params JvmModule[] modules)
    {
        models.System = system;
        open = new(root, () => buildWindow, () => testWindow, () => debugWindow, console ? () => runWindow : null, () => models, new JvmBuild(runs))
        {
            DebugTransports = adapter,
            ProfilerState = Path.Combine(root, "state"),
            ProfilerTool = (_, _) => new ToldJcmd().Client,
        };
        await ReadAsync(modules);
    }

    /// <summary>Reads the project again, to <paramref name="modules"/>, to the end.</summary>
    private async Task ReadAsync(params JvmModule[] modules)
    {
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        models.Answer(modules);
        await reading;
    }

    /// <summary>What a request came to: its result's exit code, or the exception.</summary>
    private static async Task<object> EndAsync(Task request)
    {
        await Wait.ForTaskAsync(Task.WhenAny(request), Limit);
        Dispatcher.UIThread.RunJobs();
        return request switch
        {
            { IsCanceled: true } => new OperationCanceledException(),
            { Exception.InnerException: { } error } => error,
            Task<ProcessResult> process => process.Result.ExitCode,
            Task<TestRunResult> tests => tests.Result.ExitCode,
            _ => 0,
        };
    }

    private void Free()
    {
        Assert.False(Session.IsRunning);
        Assert.False(Session.IsDebugging);
        Assert.False(Session.IsTestRunActive);
        Assert.False(Session.IsProfilerStarting);
        Assert.Equal(0, adapter.Open);
        Assert.Equal(0, consoles);
        string handoffs = Path.Combine(root, "state", "profiler", "pids");
        Assert.Empty(Directory.Exists(handoffs) ? Directory.GetDirectories(handoffs) : []);
    }

    public enum Request
    {
        Build,
        Run,
        Debug,
        Test,
        DebugTest,
        Profile,
        ProfileTest,
    }

    private Task Ask(Request request, string module = "app")
    {
        JvmLaunchConfiguration configuration = App with { Module = module };
        TestSelector tests = TestSelector.ForClass(models.System, module, "demo.AppTest");
        return request switch
        {
            Request.Build => Session.BuildModuleAsync(module, cancellationToken: Cancel),
            Request.Run => Session.RunAsync(configuration, Cancel),
            Request.Debug => Session.DebugAsync(configuration, new Dictionary<string, int[]>()),
            Request.Test => Session.RunTestsAsync(tests, cancellationToken: Cancel),
            Request.DebugTest => Session.DebugTestAsync(tests, Cancel),
            Request.Profile => Session.ProfileAsync(configuration, cancellationToken: Cancel),
            _ => Session.ProfileTestsAsync(tests, cancellationToken: Cancel),
        };
    }

    /// <summary>What a request that failed says, in the window it is said in or as its exception.</summary>
    private string Words(object end) => string.Join('\n', [.. buildWindow.Output, debugWindow.Status ?? "", end is Exception error ? error.Message : ""]);

    public static TheoryData<Request> Every => [.. Enum.GetValues<Request>()];

    /// <summary>A request asked for as the project is read waits for it, and is of the model it makes: a module that is gone there is refused
    /// by its name, and nothing is started for the one that was.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Every))]
    public async Task ARequestDuringAnImportIsOfTheModelItMakes(Request request)
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app"), Module("core"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Ask(request);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "a request that did not wait would have started something");
        Assert.Empty(runs.Starts);
        models.Answer(Module("core"));
        await reading;
        Assert.Contains("Module 'app' is not in this project", Words(await EndAsync(asked)), StringComparison.Ordinal);
        Assert.Empty(runs.Starts);
        Assert.Equal(0, adapter.Started);
        Free();
    }

    [AvaloniaFact]
    public async Task ADebugDuringAnImportRunsOnTheModelItMakes()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Ask(Request.Debug);
        models.Answer(Module("app", library: "two.jar"));
        WorkspaceSnapshot now = await reading;
        await EndAsync(asked);
        Assert.Same(now, adapter.Of);
        Free();
    }

    /// <summary>Stop, pressed as a request waits for an import, ends the request with the import, though there is an older model to work from.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Every))]
    public async Task StopEndsTheWaitForAnImport(Request request)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Ask(request);
        await models.AskedAsync();
        await Wait.ForTaskAsync(Session.CancelAsync(), Limit);
        object end = await EndAsync(asked);
        models.Answer(Module("app"));
        await EndAsync(reading);
        Assert.Empty(runs.Starts);
        Assert.Equal(0, adapter.Started);
        if (request is Request.Build or Request.Run or Request.Profile)
        {
            Assert.IsType<OperationCanceledException>(end);
            Assert.Equal(1, Said("Build cancelled."));
        }
        if (request is Request.Test or Request.DebugTest or Request.ProfileTest) Assert.True(Session.LastTestResult?.WasCancelled);
        Assert.Null(Session.Profiling);
        Free();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABuildStoppedInItsTurnOrItsToolSaysSoOnce(bool turn)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        TaskCompletionSource<ProcessResult> other = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordedRuns before = new() { Answer = (_, _) => other.Task };
        Task<ProcessResult>? holding = turn ? new JvmBuild(before).RunAsync(Session.Snapshot!, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel) : null;
        TaskCompletionSource<ProcessResult> tool = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = (_, cancel) => tool.Task.WaitAsync(cancel);
        Task asked = Ask(Request.Build);
        await Wait.UntilAsync(() => turn ? Said("Waiting for this project's other Maven run") == 1 : runs.Starts.Count == 1);
        await Wait.ForTaskAsync(Session.CancelAsync(), Limit);
        Assert.IsType<OperationCanceledException>(await EndAsync(asked));
        Assert.Equal(1, Said("Build cancelled."));
        Assert.Equal(turn ? 0 : 1, runs.Starts.Count);
        other.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        if (holding is not null) await holding;
        Free();
    }

    /// <summary>Trust taken back before the request, or as it waits for an import or for Maven's turn: no process.</summary>
    [AvaloniaTheory]
    [InlineData(Request.Build, "before")]
    [InlineData(Request.Build, "import")]
    [InlineData(Request.Build, "turn")]
    [InlineData(Request.Run, "import")]
    [InlineData(Request.Debug, "import")]
    [InlineData(Request.Test, "before")]
    [InlineData(Request.Test, "import")]
    [InlineData(Request.Test, "turn")]
    [InlineData(Request.DebugTest, "import")]
    [InlineData(Request.Profile, "import")]
    [InlineData(Request.ProfileTest, "import")]
    [InlineData(Request.ProfileTest, "turn")]
    public async Task NothingStartsInAFolderNoLongerTrusted(Request request, string when)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        TaskCompletionSource<ProcessResult> other = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ProcessResult>? holding = when != "turn" ? null
            : new JvmBuild(new RecordedRuns { Answer = (_, _) => other.Task }).RunAsync(Session.Snapshot!, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel);
        Task? reading = when == "import" ? Session.ImportAsync(Cancel) : null;
        if (reading is not null) await models.AskedAsync();
        if (when == "before") WorkspaceTrust.TakeBack(root);
        Task asked = Ask(request);
        if (when == "turn") await Wait.UntilAsync(() => Said("Waiting for this project's other Maven run") == 1);
        WorkspaceTrust.TakeBack(root);
        if (reading is not null) models.Answer(Module("app"));
        other.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        object end = await EndAsync(asked);
        if (request is Request.Build or Request.Run or Request.Test) Assert.IsType<UntrustedFolderException>(end);
        Assert.Empty(runs.Starts);
        Assert.Equal(0, adapter.Started);
        if (reading is not null) await EndAsync(reading);
        if (holding is not null) await EndAsync(holding);
        Assert.Null(Session.Profiling);
        Free();
    }

    /// <summary>The project is read again as the program is compiled. Where the program would run as it was to, it does; where it would run on
    /// other classes or another JDK, or its module is gone or not to be told from another, it does not.</summary>
    [AvaloniaTheory]
    [InlineData(Request.Run, "same")]
    [InlineData(Request.Run, "classpath")]
    [InlineData(Request.Run, "jdk")]
    [InlineData(Request.Run, "gone")]
    [InlineData(Request.Run, "ambiguous")]
    [InlineData(Request.Debug, "same")]
    [InlineData(Request.Debug, "classpath")]
    [InlineData(Request.Debug, "jdk")]
    [InlineData(Request.Debug, "gone")]
    [InlineData(Request.Profile, "classpath")]
    [InlineData(Request.Profile, "jdk")]
    [InlineData(Request.Profile, "gone")]
    public async Task AModelReplacedDuringTheCompileIsCheckedBeforeTheStart(Request request, string to)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        runs.Answer = async (_, _) =>
        {
            if (runs.Starts.Count == 1) await Dispatcher.UIThread.InvokeAsync(() => ReadAsync(to switch
            {
                "same" => [Module("core"), Module("app") with { Tasks = [] }],
                "classpath" => [Module("app", library: "two.jar")],
                "jdk" => [Module("app", jdk: "other")],
                "ambiguous" => [Module("app"), Module("app") with { Key = TestKeys.Module("elsewhere") }],
                _ => [Module("core")],
            }));
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        object end = await EndAsync(Ask(request));
        if (to == "same")
        {
            if (request == Request.Run) Assert.Equal(Java, Programs.Last());
            else Assert.Equal(1, adapter.Started);
        }
        else
        {
            Assert.Single(runs.Starts);
            Assert.Equal(0, adapter.Started);
            Assert.Contains("The project changed while 'app' was building", Words(end), StringComparison.Ordinal);
            Assert.Contains("Run it again.", Words(end), StringComparison.Ordinal);
            Assert.Null(Session.Profiling);
        }
        Free();
    }

    /// <summary>The project is read again as a build waits for Maven's turn. The whole project is Maven's own to read; a module, or tests, have to
    /// be there still.</summary>
    [AvaloniaTheory]
    [InlineData("project", true)]
    [InlineData("project", false)]
    [InlineData("module", true)]
    [InlineData("module", false)]
    [InlineData("test", true)]
    [InlineData("test", false)]
    [InlineData("debug", false)]
    [InlineData("profile", false)]
    public async Task AModelReplacedInMavensTurnIsLookedAtBeforeTheStart(string what, bool there)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        TaskCompletionSource<ProcessResult> other = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ProcessResult> holding = new JvmBuild(new RecordedRuns { Answer = (_, _) => other.Task }).RunAsync(Session.Snapshot!, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel);
        Task asked = what == "project" ? Session.BuildAsync(".", cancellationToken: Cancel)
            : Ask(what switch { "module" => Request.Build, "test" => Request.Test, "debug" => Request.DebugTest, _ => Request.ProfileTest });
        await Wait.UntilAsync(() => Said("Waiting for this project's other Maven run") == 1);
        await ReadAsync(there ? [Module("core"), Module("app", library: "two.jar")] : [Module("core")]);
        other.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        await holding;
        object end = await EndAsync(asked);
        bool starts = there || what == "project";
        Assert.Equal(starts ? 1 : 0, runs.Starts.Count);
        if (!starts) Assert.Contains("The project changed while 'app' was building", Words(end), StringComparison.Ordinal);
        Assert.Null(Session.Profiling);
        Free();
    }

    /// <summary>A profiled test stopped as its build waits for Maven's turn has no process, and no recording is ever told of.</summary>
    [AvaloniaFact]
    public async Task AProfiledTestStoppedBeforeItsBuildStartsHasNoRecording()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        TaskCompletionSource<ProcessResult> other = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ProcessResult> holding = new JvmBuild(new RecordedRuns { Answer = (_, _) => other.Task }).RunAsync(Session.Snapshot!, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel);
        Task asked = Ask(Request.ProfileTest);
        await Wait.UntilAsync(() => Said("Waiting for this project's other Maven run") == 1);
        Assert.Null(Session.Profiling);
        await Wait.ForTaskAsync(Session.CancelAsync(), Limit);
        Assert.IsType<OperationCanceledException>(await EndAsync(asked), exactMatch: false);
        other.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        await holding;
        Assert.Empty(runs.Starts);
        Assert.Null(Session.Profiling);
        Free();

        // Once its build runs there is one, which Stop ends as it always did.
        runs.Answer = (_, cancel) => new TaskCompletionSource<ProcessResult>().Task.WaitAsync(cancel);
        asked = Ask(Request.ProfileTest);
        await Wait.UntilAsync(() => Session.Profiling is not null);
        Assert.Single(runs.Starts);
        await Wait.ForTaskAsync(Session.CancelAsync(), Limit);
        await EndAsync(asked);
        Free();
    }

    /// <summary>An IntelliJ project read again between two of its modules' compiles compiles no more of it, and its compile is none of the
    /// window's thread's work.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIntelliJCompileGoesOnOnlyWithTheModulesItBeganWith(bool same)
    {
        Directory.CreateDirectory(Path.Combine(root, "jdk"));
        Write("app/src/main/A.java");
        Write("core/src/main/B.java");
        JvmModule core = Module("core");
        JvmModule App(string library) => Module("app", library: library) is var made ? made with
        {
            SourceSets = [made.SourceSets[0] with { CompileClasspath = [new(Path.Combine(root, library), null, null), new(core.SourceSets[0].Outputs[0], null, "core:main") { Target = core.SourceSets[0].Key }] }],
        } : made;
        await OpenAsync(JvmBuildSystem.Idea, App("one.jar"), core);
        bool onWindow = false;
        runs.Answer = async (_, _) =>
        {
            onWindow |= Dispatcher.UIThread.CheckAccess();
            if (runs.Starts.Count == 1) await Dispatcher.UIThread.InvokeAsync(() => ReadAsync(App(same ? "one.jar" : "two.jar"), core));
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        object end = await EndAsync(Ask(Request.Build));
        Assert.Equal(same ? 2 : 1, runs.Starts.Count);
        Assert.Equal(same ? 0 : 1, end);
        if (!same) Assert.Contains("The project changed while 'app' was building", Words(end), StringComparison.Ordinal);
        Assert.False(onWindow);
        Free();
    }

    /// <summary>Whoever hears that the program's build ended may take the folder's trust back, or the project be read again: the program is not
    /// started in the console that waits for it.</summary>
    [AvaloniaTheory]
    [InlineData(Request.Run, true)]
    [InlineData(Request.Run, false)]
    [InlineData(Request.Profile, true)]
    [InlineData(Request.Profile, false)]
    public async Task WhatAListenerToTheBuildsEndDoesIsSeenBeforeTheProgramStarts(Request request, bool untrusted)
    {
        await OpenAsync(JvmBuildSystem.Maven, console: true, Module("app"));
        Task? reading = null;
        Session.BuildEnded += succeeded =>
        {
            Assert.True(succeeded);
            if (untrusted) WorkspaceTrust.TakeBack(root);
            else
            {
                // The project's model is another before this listener returns.
                WorkspaceSnapshot had = Session.Snapshot!;
                reading = ReadAsync(Module("core"));
                for (int looked = 0; looked < 200 && ReferenceEquals(Session.Snapshot, had); looked++) Wait.Pause();
            }
        };
        object end = await EndAsync(Ask(request));
        if (untrusted) Assert.IsType<UntrustedFolderException>(end);
        else Assert.Contains("The project changed while 'app' was building", Words(end), StringComparison.Ordinal);
        Assert.Single(runs.Starts);
        Assert.False(runWindow.Console.IsRunning);
        Assert.Null(Session.Profiling);
        if (reading is not null) await reading;
        Free();
    }

    /// <summary>A person's attach is to a JVM that is no part of the model: it needs none to be as it was, only the folder to be trusted.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAttachNeedsTrustAndNoModel(bool trusted)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Session.AttachDebugAsync("127.0.0.1", 5005, new Dictionary<string, int[]>());
        await models.AskedAsync();
        if (!trusted) WorkspaceTrust.TakeBack(root);
        models.Answer(Module("core"));
        await EndAsync(asked);
        await EndAsync(reading);
        Assert.Equal(trusted ? 1 : 0, adapter.Started);
        Free();
    }

    /// <summary>Trust is taken back as the test's JVM says it waits for a debugger: none comes, and the build that would wait for that JVM for ever
    /// is ended, with why the debugger did not come as what the run came to.</summary>
    [AvaloniaFact]
    public async Task ATestWhoseDebuggerCannotComeIsEndedWithItsBuild()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app", sets: ["test"]));
        runs.Prints = "Listening for transport dt_socket at address: 5005";
        runs.Answer = (_, cancel) =>
        {
            WorkspaceTrust.TakeBack(root);
            return new TaskCompletionSource<ProcessResult>().Task.WaitAsync(cancel);
        };
        Assert.IsType<UntrustedFolderException>(await EndAsync(Ask(Request.DebugTest)));
        Assert.Single(runs.Starts);
        Assert.Equal(0, adapter.Started);
        Free();
    }

    /// <summary>Where the debugger comes and does not get to the JVM, that is what the run failed of: it was not cancelled.</summary>
    [AvaloniaFact]
    public async Task ATestWhoseDebuggerFailsSaysThat()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app", sets: ["test"]));
        runs.Prints = "Listening for transport dt_socket at address: 5005";
        runs.Answer = (_, cancel) => new TaskCompletionSource<ProcessResult>().Task.WaitAsync(cancel);
        Assert.Equal(1, await EndAsync(Ask(Request.DebugTest)));
        Assert.False(Session.LastTestResult!.WasCancelled);
        Assert.Contains("No adapter here", string.Join('\n', buildWindow.Output), StringComparison.Ordinal);
        Free();
    }

    /// <summary>A rerun, and one of what failed, is of the set the tests ran of, though another has the class too.</summary>
    [AvaloniaFact]
    public async Task WhatRanKnowsTheSetItRanOf()
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app", sets: ["test", "integration"]));
        Write("app/src/integration/demo/FlowTest.java");
        runs.Answer = async (start, _) =>
        {
            const string property = "-Dwayfarer.testReports=";
            string reports = start.ArgumentList.Single(argument => argument.StartsWith(property, StringComparison.Ordinal))[property.Length..];
            foreach (string task in new[] { "integration", "test" })
            {
                string folder = Directory.CreateDirectory(Path.Combine(reports, "app", task)).FullName;
                await File.WriteAllTextAsync(Path.Combine(folder, "TEST-demo.FlowTest.xml"), "<testsuite><testcase classname=\"demo.FlowTest\" name=\"works\"><failure/></testcase></testsuite>", CancellationToken.None);
            }
            return new ProcessResult(1, [], TimeSpan.Zero);
        };
        await EndAsync(Session.RunTestsAsync(TestSelector.ForClass(JvmBuildSystem.Gradle, "app", "demo.FlowTest"), cancellationToken: Cancel));
        Assert.Equal("integration", Session.LastTestSelector!.SourceSet);
        Assert.Equal([("app", "integration"), ("app", "test")], Session.LastTestCases.Select(test => (test.Module!, test.SourceSet!)).Order());
        // The class is another set's as well by now: the rerun is of the one it ran of.
        Write("app/src/test/demo/FlowTest.java");
        runs.Starts.Clear();
        await EndAsync(Session.RunTestsAsync(Session.LastTestSelector, cancellationToken: Cancel));
        Assert.Equal(":app:integration", Assert.Single(runs.Starts).ArgumentList[0]);
        Free();
    }

    /// <summary>A file's build is of the module, set and task the file has once the import it waited for ended.</summary>
    [AvaloniaFact]
    public async Task AFilesBuildIsOfWhatTheFileIsInNow()
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Session.BuildFileAsync(Path.Combine(root, "app", "src", "preview", "A.kt"), Cancel);
        models.Answer(Module("app", sets: ["preview"]));
        await reading;
        Assert.Equal(0, await EndAsync(asked));
        Assert.Equal(":app:previewClasses", Assert.Single(runs.Starts).ArgumentList[0]);
        Free();
    }

    /// <summary>A reload is of the program it was asked for: Stop, or the program's own end, ends it before another command may begin, and what it
    /// came to is told of no other program.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReloadEndsWithItsProgram(bool stopped)
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app"));
        TaskCompletionSource<ProcessResult> program = new(TaskCreationOptions.RunContinuationsAsynchronously), wrapper = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool told = false;
        runs.Answer = async (start, cancel) =>
        {
            if (start.ArgumentList[0] != ":app:reload") return await program.Task.WaitAsync(cancel);
            using (cancel.Register(() => told = true)) return await wrapper.Task;
        };
        Task running = Session.HotRunAsync(App, Cancel);
        await Wait.UntilAsync(() => Session.HotReloading is not null && runs.Starts.Count == 1);
        Task<ProcessResult?> reload = Session.HotReloadAsync(Cancel);
        await Wait.UntilAsync(() => runs.Starts.Count == 2);
        Task? stopping = null;
        if (stopped) stopping = Session.CancelAsync();
        else program.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        await Wait.UntilAsync(() => told);
        // The wrapper takes its time to end: nothing else begins until it has.
        Assert.True(Session.IsRunning);
        wrapper.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
        if (stopping is not null) await Wait.ForTaskAsync(stopping, Limit);
        await EndAsync(running);
        Assert.Null(await Wait.ForTaskAsync(reload, Limit));
        Assert.Null(Session.HotReloading);
        Assert.Null(await Session.HotReloadAsync(Cancel));
        Assert.Equal(2, runs.Starts.Count);
        Assert.Equal(0, Said("Reloaded in"));
        Free();
    }

    /// <summary>Stopped, or no longer trusted, as the program is compiled or just after, it is not started.</summary>
    [AvaloniaTheory]
    [InlineData(Request.Run, false)]
    [InlineData(Request.Run, true)]
    [InlineData(Request.Debug, false)]
    [InlineData(Request.Debug, true)]
    [InlineData(Request.Profile, false)]
    [InlineData(Request.Profile, true)]
    public async Task ACompileThatOutlivesItsRequestStartsNothing(Request request, bool untrusted)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        Task? stopping = null;
        // It ends as if nothing had happened: whoever is to start the program has to look.
        runs.Answer = (_, _) =>
        {
            if (runs.Starts.Count == 1)
            {
                if (untrusted) WorkspaceTrust.TakeBack(root);
                else stopping = Session.CancelAsync();
            }
            return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
        };
        object end = await EndAsync(Ask(request));
        Assert.Single(runs.Starts);
        Assert.Equal(0, adapter.Started);
        if (request != Request.Debug) Assert.IsType(untrusted ? typeof(UntrustedFolderException) : typeof(OperationCanceledException), end, exactMatch: false);
        if (stopping is not null) await Wait.ForTaskAsync(stopping, Limit);
        Free();
    }

    /// <summary>Stop tells what is linked to the operation on a thread of its own, which may come late: a debug whose compile ends in between starts nothing.</summary>
    [AvaloniaFact]
    public async Task ADebugStoppedStartsNothingThoughItsOwnTokenHearsOfItLate()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        using ManualResetEventSlim told = new();
        Task? stopping = null;
        runs.Answer = (_, _) =>
        {
            if (runs.Starts.Count == 1)
            {
                CancellationTokenSource operation = (CancellationTokenSource)typeof(ProjectSession).GetField("operation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(Session)!;
                // The last to ask is told first, so whoever is linked to the operation waits for this one.
                operation.Token.Register(() => told.Wait(Limit));
                stopping = Session.CancelAsync();
                Assert.True(operation.IsCancellationRequested);
            }
            return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
        };
        try
        {
            await EndAsync(Ask(Request.Debug));
            Assert.Single(runs.Starts);
            Assert.Equal(0, adapter.Started);
        }
        finally
        {
            told.Set();
        }
        await Wait.ForTaskAsync(stopping!, Limit);
        Free();
    }

    /// <summary>The debug adapter takes its time to start: a debug stopped, no longer trusted or of another project by then has no debuggee,
    /// and leaves no adapter.</summary>
    [AvaloniaTheory]
    [InlineData("stopped")]
    [InlineData("untrusted")]
    [InlineData("replaced")]
    public async Task ADebugThatIsOverAsItsAdapterStartsHasNoDebuggee(string how)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"));
        Task? stopping = null;
        int programs = 0;
        EventHandler<ChildStart> counted = (_, _) => Interlocked.Increment(ref programs);
        adapter.Starting = async () =>
        {
            if (how == "stopped") stopping = Session.CancelAsync();
            else if (how == "untrusted") WorkspaceTrust.TakeBack(root);
            else await Dispatcher.UIThread.InvokeAsync(() => ReadAsync(Module("app", library: "two.jar")));
        };
        ChildProcesses.Started += counted;
        try
        {
            object end = await EndAsync(Ask(Request.Debug));
            Assert.Equal(1, adapter.Started);
            Assert.Equal(0, programs);
            if (how == "replaced") Assert.Contains("The project changed", Words(end), StringComparison.Ordinal);
            if (stopping is not null) await Wait.ForTaskAsync(stopping, Limit);
        }
        finally
        {
            ChildProcesses.Started -= counted;
        }
        Free();
    }

    /// <summary>The configuration saved for the class that is debugged is found by the module it is of, whatever name it was saved by, and one
    /// of a module that is gone is no other's.</summary>
    [AvaloniaFact]
    public async Task ADebugTakesTheConfigurationSavedForItsModule()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app") with { Name = "Shop" }, Module("core"));
        await Session.Launches.SaveAsync(App with { Id = "a", Module = "gone", SourceSet = "another" }, Cancel);
        await EndAsync(Ask(Request.Debug));
        Assert.Equal(1, adapter.Started);
        // Which one is taken shows in the set it names, which the module has not.
        await Session.Launches.SaveAsync(App with { Id = "b", Module = "shop", SourceSet = "saved" }, Cancel);
        Assert.Contains("no source set 'saved'", Words(await EndAsync(Ask(Request.Debug))), StringComparison.Ordinal);
        Assert.Equal(1, adapter.Started);
        Free();
    }

    /// <summary>A module kept from the import before its build file went wrong is built from that, which the Build window says once; so is a
    /// project whose last import failed.</summary>
    [AvaloniaTheory]
    [InlineData(Request.Build, false)]
    [InlineData(Request.Build, true)]
    [InlineData(Request.Run, true)]
    [InlineData(Request.Test, false)]
    [InlineData(Request.Test, true)]
    public async Task AnOlderModelStillWorksAndIsSaidOnce(Request request, bool stale)
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app"), Module("core"));
        if (stale)
        {
            Task failing = Session.ImportAsync(Cancel);
            models.Fail(new ProjectHostFailed("broken on purpose"));
            await EndAsync(failing);
            Assert.True(Session.IsStale);
        }
        else
        {
            await ReadAsync(Module("app") with { SourceSets = [], Problem = "its POM is wrong" }, Module("core"));
            Assert.Contains(TestKeys.Module("app"), Session.Snapshot!.Retained);
        }
        Assert.Equal(0, await EndAsync(Ask(request)));
        Assert.NotEmpty(runs.Starts);
        Assert.Equal(1, Said("the last import that read the build files"));
        if (stale) return;
        // Another module is of this import.
        buildWindow.Reset();
        Assert.Equal(0, await EndAsync(Ask(request, "core")));
        Assert.Equal(0, Said("the last import that read the build files"));
    }

    /// <summary>A test class of a set of its own is run by that set's task, and never by <c>test</c>, which would run none of it; where the build
    /// has no such task that is said. A class that two modules have is run in the one asked for.</summary>
    [AvaloniaFact]
    public async Task ATestIsRunByTheTaskOfItsOwnSet()
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app", sets: ["test", "integration", "smoke"]), Module("core", sets: ["test"]));
        Write("app/src/integration/demo/FlowTest.java");
        Write("app/src/smoke/demo/SmokeTest.java");
        Write("app/src/test/demo/AppTest.java");
        Write("core/src/test/demo/AppTest.java");
        async Task<string> TaskOf(string module, string name, bool debug = false)
        {
            runs.Starts.Clear();
            TestSelector selector = TestSelector.ForMethod(JvmBuildSystem.Gradle, module, name, "works");
            await EndAsync(debug ? Session.DebugTestAsync(selector, Cancel) : Session.RunTestsAsync(selector, cancellationToken: Cancel));
            return runs.Starts.Count == 0 ? "" : runs.Starts[0].ArgumentList[0];
        }
        foreach (bool debug in new[] { false, true })
        {
            Assert.Equal(":app:integration", await TaskOf("app", "demo.FlowTest$Inner", debug));
            Assert.Equal(":app:test", await TaskOf("app", "demo.AppTest", debug));
            Assert.Equal(":core:test", await TaskOf("core", "demo.AppTest", debug));
            // Its file is not where its name says: as it was before sets were told apart.
            Assert.Equal(":app:test", await TaskOf("app", "demo.Elsewhere", debug));
            buildWindow.Reset();
            Assert.Equal("", await TaskOf("app", "demo.SmokeTest", debug));
            Assert.Contains("no task 'smoke'", string.Join('\n', buildWindow.Output), StringComparison.Ordinal);
        }
        await EndAsync(Session.RunTestsAsync(TestSelector.ForModule(JvmBuildSystem.Gradle, "app"), cancellationToken: Cancel));
        await EndAsync(Session.RunTestsAsync(TestSelector.ForPackage(JvmBuildSystem.Gradle, "app", "demo"), cancellationToken: Cancel));
        Assert.All(runs.Starts, start => Assert.Equal(":app:test", start.ArgumentList[0]));
        // Failed tests of two sets are not one task's.
        runs.Starts.Clear();
        await EndAsync(Session.RunTestsAsync(TestSelector.ForTargets(JvmBuildSystem.Gradle, "app", [new("demo.FlowTest"), new("demo.AppTest")]), cancellationToken: Cancel));
        Assert.Empty(runs.Starts);
        Assert.Contains("no task 'smoke'", JvmProfilingLaunch.WhyNotTests(Session.Snapshot!, TestSelector.ForClass(JvmBuildSystem.Gradle, "app", "demo.SmokeTest") with { SourceSet = "smoke" }), StringComparison.Ordinal);
        Free();
    }

    [AvaloniaFact]
    public async Task ATestStoppedInItsBuildEndsWithItsBuild()
    {
        await OpenAsync(JvmBuildSystem.Maven, Module("app", sets: ["test"]));
        TaskCompletionSource<ProcessResult> tool = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // The tool takes its time to end once it is told to.
        runs.Answer = (_, _) => tool.Task;
        Task asked = Ask(Request.Test);
        await Wait.UntilAsync(() => runs.Starts.Count == 1);
        Task stopping = Session.CancelAsync();
        await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "a run that did not wait for its build would have let go");
        Assert.True(Session.IsRunning);
        tool.SetResult(new ProcessResult(1, [], TimeSpan.Zero));
        await Wait.ForTaskAsync(stopping, Limit);
        await EndAsync(asked);
        Assert.True(Session.LastTestResult!.WasCancelled);
        Free();
    }

    /// <summary>The generated sources asked for are those of the model there is by then: of a module that is gone there are none to make.</summary>
    [AvaloniaFact]
    public async Task GeneratedSourcesAreMadeForTheModulesThereAreNow()
    {
        JvmModule Generating(string id) => Module(id) is var made
            ? made with { SourceSets = [made.SourceSets[0] with { Generators = [new(Path.Combine(root, id, "generated"), [$":{id}:generate"])] }] } : made;
        await OpenAsync(JvmBuildSystem.Gradle, Generating("app"), Generating("core"));
        IReadOnlyList<GeneratedSourceRoot> missing = GeneratedSources.Of(Session.Snapshot!);
        await ReadAsync(Generating("core"));
        Assert.Equal(0, await EndAsync(Session.GenerateSourcesAsync(missing, Cancel)));
        Assert.Equal(":core:generate", Assert.Single(runs.Starts).ArgumentList[0]);
        Assert.Equal(1, await EndAsync(Session.GenerateSourcesAsync([.. missing.Where(at => at.Module.Id == "app")], Cancel)));
        Assert.Single(runs.Starts);
    }

    /// <summary>A program run with Hot Reload is of the module there is once the import it waited for ended, and on the JDK its configuration names as
    /// that module needs it.</summary>
    [AvaloniaFact]
    public async Task HotReloadIsOfTheModuleThereIsNow()
    {
        await OpenAsync(JvmBuildSystem.Gradle, Module("app"));
        Task<WorkspaceSnapshot> reading = Session.ImportAsync(Cancel);
        Task asked = Session.HotRunAsync(App, cancellationToken: Cancel);
        models.Answer(Module("core"));
        await reading;
        Assert.Contains("Module 'app' is not in this project", Assert.IsType<InvalidDataException>(await EndAsync(asked)).Message, StringComparison.Ordinal);
        Assert.Null(Session.HotReloading);
        await Assert.ThrowsAsync<LaunchJdkMissingException>(() => Session.HotRunAsync(App with { Module = "core", Jdk = "nowhere-99" }, Cancel));
        Assert.Empty(runs.Starts);
        Free();
    }

    /// <summary>Imports whose answers the test gives, in the order they are asked for.</summary>
    private sealed class Models : IWorkspaceImporter
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(string Root, long Generation, TaskCompletionSource<WorkspaceCandidate> Answer)> asked = [];

        public JvmBuildSystem System { get; set; }

        public void Answer(params JvmModule[] modules)
        {
            (string root, long generation, TaskCompletionSource<WorkspaceCandidate> answer) = Next();
            answer.SetResult(new(new(generation, root, System, Path.Combine(root, "build"), new JvmToolchain(null, null, null), modules)));
        }

        public void Fail(Exception error) => Next().Answer.SetException(error);

        /// <summary>Done once an import waits for its answer: one stopped, or whose folder lost its trust, before that asks for none.</summary>
        public Task AskedAsync() => Wait.UntilAsync(() => asked.Count > 0, "an import to be asked for");

        /// <summary>The build files are looked at first, on another thread.</summary>
        private (string Root, long Generation, TaskCompletionSource<WorkspaceCandidate> Answer) Next() =>
            asked.TryTake(out (string, long, TaskCompletionSource<WorkspaceCandidate>) next, TimeSpan.FromSeconds(30)) ? next : throw new TimeoutException("No import was asked for.");

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            TaskCompletionSource<WorkspaceCandidate> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            asked.Add((workspaceRoot, generation, answer), CancellationToken.None);
            return answer.Task;
        }
    }

    /// <summary>A debug adapter that starts, and whose conversation is over at once: no debuggee is started for it.</summary>
    internal sealed class NoAdapter : IDapTransportFactory
    {
        private int open;

        public int Started { get; private set; }

        public int Open => Volatile.Read(ref open);

        public WorkspaceSnapshot? Of { get; private set; }

        /// <summary>What happens as it starts.</summary>
        public Func<Task>? Starting { get; set; }

        public async Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action<string> output, CancellationToken cancellationToken)
        {
            Started++;
            Of = snapshot;
            Interlocked.Increment(ref open);
            if (Starting is { } starting) await starting();
            return new Transport(this, answers: Starting is not null);
        }

        private sealed class Transport : IDapTransport
        {
            private readonly NoAdapter of;
            private readonly Passenger.Dap.DapConnection adapter;

            public Transport(NoAdapter of, bool answers)
            {
                this.of = of;
                System.IO.Pipelines.Pipe there = new(), back = new();
                Connection = new(back.Reader.AsStream(), there.Writer.AsStream());
                adapter = new(there.Reader.AsStream(), back.Writer.AsStream());
                adapter.Handle<System.Text.Json.JsonElement>("initialize", _ => answers ? Task.CompletedTask : throw new InvalidOperationException("No adapter here"));
                adapter.Handle<System.Text.Json.JsonElement, object>("listen", _ => Task.FromResult<object>(new { port = 1 }));
                adapter.Start();
            }

            public Passenger.Dap.DapConnection Connection { get; }

            public Task Completion { get; } = new TaskCompletionSource().Task;

            public async ValueTask DisposeAsync()
            {
                Interlocked.Decrement(ref of.open);
                await Connection.DisposeAsync();
                await adapter.DisposeAsync();
            }
        }
    }
}
