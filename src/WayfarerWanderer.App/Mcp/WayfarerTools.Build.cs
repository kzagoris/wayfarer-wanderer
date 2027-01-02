using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The build, run, stop, output, unit-test and Hot Reload tools, driven through <see cref="ProjectSession"/> so
/// the Build, Run and Tests tool windows show what the agent started, and long runs report progress through
/// <see cref="AgentCall"/>.</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.Build, Title = "Build", Destructive = true), Description(
        "Builds the open Maven, Gradle or IntelliJ project (or one module, by its name as workspace lists it or its folder in full), saving open modified files " +
        "first and showing output in the Build tool window. task defaults to the project's build (or build, rebuild, clean, " +
        "package, or a Maven goal / Gradle task). Returns whether it succeeded, its errors and warnings, and the output's last " +
        "lines when it failed (output of build has them all).")]
    public Task<BuildResult> Build(
        string? module = null,
        string? task = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        module = await ModuleAskedAsync(module, cancel);
        ProjectSession session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, module), cancel);
        if (session.IsRunning)
        {
            throw new InvalidOperationException("A build or run is already under way: stop ends it");
        }
        EnsureAllSaved();
        window.ToolDock.ShowBehind(ToolWindowIds.Build);

        JvmModule? targetModule = null;
        SelectedBuild of;
        if (!string.IsNullOrWhiteSpace(module))
        {
            (of, targetModule, _) = ModuleNamed(session, module);
        }
        else
        {
            // A task says its project, and with that its build, as Gradle has it: :core:check.
            of = session.Linked.HasLinks && task?.Trim() is [':', ..] path && path.Split(' ')[0] is var first && first.LastIndexOf(':') is > 0 and var end
                ? EditorWindow.AgentBuild(session, WorkSelection.OfTask(null, null, first), first[1..end]) : window.AgentProjectBuild(session);
        }
        WorkspaceSnapshot snapshot = of.Snapshot;

        string whole = of.IsLink ? of.Called : session.Name, label = targetModule is null ? whole : EditorWindow.Said(of, targetModule);
        AgentCall.Say(string.IsNullOrWhiteSpace(task) ? $"Building {label}" : $"Building {label} ({task.Trim()})");
        try
        {
            ProcessResult built;
            string trimmedTask = task?.Trim() ?? string.Empty;
            if (targetModule is not null)
            {
                if (trimmedTask.Length == 0 || trimmedTask.Equals("build", StringComparison.OrdinalIgnoreCase))
                {
                    built = await session.BuildModuleAsync(targetModule.Id, "classes", cancellationToken: cancel, owner: of.Owner);
                }
                else
                {
                    IReadOnlyList<string> words = VmOptionsLine.Split(trimmedTask);
                    built = await session.BuildModuleAsync(targetModule.Id, words[0], [.. words.Skip(1)], cancel, owner: of.Owner, isNamed: true);
                }
            }
            else if (trimmedTask.Length == 0 || trimmedTask.Equals("build", StringComparison.OrdinalIgnoreCase))
            {
                (string Task, IReadOnlyList<string> Arguments) run = ProjectBuildTasks.Of(ProjectBuildKind.Build, snapshot.BuildSystem)
                    ?? throw new InvalidOperationException($"Build is not available for {snapshot.BuildSystem}");
                built = await session.BuildAsync(".", run.Task, run.Arguments, cancel, heading: $"Building {whole}…", owner: of.Owner);
            }
            else if (NamedBuildKind(trimmedTask) is { } kind)
            {
                (string Task, IReadOnlyList<string> Arguments) run = ProjectBuildTasks.Of(kind, snapshot.BuildSystem)
                    ?? throw new InvalidOperationException($"{trimmedTask} is not available for {snapshot.BuildSystem} projects");
                built = await session.BuildAsync(".", run.Task, run.Arguments, cancel, owner: of.Owner);
            }
            else
            {
                IReadOnlyList<string> words = VmOptionsLine.Split(trimmedTask);
                built = await session.BuildAsync(".", words[0], [.. words.Skip(1)], cancel, heading: $"Running {trimmedTask}…", owner: of.Owner, isNamed: true);
            }

            List<Finding> problems = ParseBuildFindings(built.Output, of.IsLink ? of.Snapshot.Root : session.Root);
            int errors = problems.Count(p => p.Severity == "error");
            int warnings = problems.Count(p => p.Severity == "warning");
            string summary = built.ExitCode == 0
                ? $"Build succeeded in {Durations.Said(built.Elapsed)}"
                : $"Build failed (exit code {built.ExitCode}) in {Durations.Said(built.Elapsed)}";
            string? tail = built.ExitCode == 0 || built.Output.Count == 0
                ? null
                : TailLines([.. built.Output.Select(o => OutputDiagnostics.BuildText(o.Line))], 120);
            BuildResult result = new(built.ExitCode == 0, summary, errors, warnings, [], tail);
            int kept = AgentAnswers.Fitting(problems, Size, Math.Max(0, Room(result)));
            return result with
            {
                Problems = kept == problems.Count ? problems : [.. problems.Take(kept)],
                More = kept < problems.Count ? AgentAnswers.More(problems.Count - kept, "problem", "output of build shows the full build log") : null,
            };
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.Run, Title = "Run a configuration", Destructive = true), Description(
        "Runs a configuration as Run does (a saved Gradle or shell command configuration by name, a main class as 'module: class' or class name, " +
        "or the toolbar's chosen one by default), saving modified files and building first, and waits up to waitSeconds for it " +
        "to end, with what the configuration runs before itself. Returns whether it is still running, its exit code once it has one, status, and the last lines of output. " +
        "anotherCopy runs one more of a main class beside what runs, named in the answer; output and stop take that name.")]
    public Task<RunResult> Run(
        string? configuration = null,
        string? arguments = null,
        int waitSeconds = 30,
        bool anotherCopy = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        // A shell command needs no project that reads, nor a language server.
        ProjectSession? session = window.Session;
        if (session is null || window.AgentShellRun(configuration) is null)
        {
            session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, configuration), cancel);
        }
        if (window.AgentShellRun(configuration) is { } shell)
        {
            if (anotherCopy) throw new InvalidOperationException("A shell command runs once at a time: name a main class");
            return await RunShellAsync(session, shell, arguments, TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, 600)), cancel);
        }
        if (session.IsRunning && !anotherCopy)
        {
            throw new InvalidOperationException("A build or run is already under way: stop ends it");
        }
        (GradleRunConfiguration? gradle, JvmLaunchConfiguration? main, string label) =
            await window.ResolveAgentLaunchAsync(configuration, arguments, forDebug: false, cancel);
        await window.WaitForAgentLaunchPreparedAsync(cancel);
        EnsureCurrent(session, cancel);
        if (session.IsRunning && !anotherCopy)
        {
            throw new InvalidOperationException("A build or run is already under way: stop ends it");
        }
        if (anotherCopy && gradle is not null)
        {
            throw new InvalidOperationException("A Gradle task configuration runs once at a time: name a main class");
        }
        EnsureAllSaved();
        if (main is not null)
        {
            window.EnsureAgentLaunchJdkReady(session, main);
        }

        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, 600));
        AgentCall.Say($"Running {label}: waiting up to {Durations.Said(limit)} for it to end");
        Task<ProcessResult>? copy = null;
        try
        {
            ProgramRun run = session.MainRun;
            if (anotherCopy)
            {
                (run, Task ended) = window.StartCopyForAgent(session, main!, debug: false);
                copy = (Task<ProcessResult>)ended;
                label = run.Name;
            }
            Task<ProcessResult> running = copy ?? (gradle is not null
                ? window.StartGradleRunForAgentAsync(session, gradle)
                : window.StartMainRunForAgentAsync(session, main!));
            Shell.IdeErrors.Observe(running);

            bool finished = await WaitForTaskAsync(running, limit, cancel);
            if (!finished)
            {
                string liveOutput = gradle is not null
                    ? TailLines([.. window.BuildTool.Output], 200)
                    : TailText(window.ConsoleOf(run).Text, 200);
                return new RunResult(true, null, $"Running {label}", liveOutput);
            }

            ProcessResult result = await running;
            if (gradle is not null)
            {
                string gradleOut = TailLines([.. window.BuildTool.Output], 200);
                string status = result.ExitCode == 0
                    ? $"{label} finished with exit code 0"
                    : $"{label} failed with exit code {result.ExitCode}";
                return new RunResult(false, result.ExitCode, status, gradleOut);
            }

            // Let ProgramConsole finish pumping the final PTY output lines if the program ran there.
            await Task.Delay(50, cancel);
            if (run.KeptBy is { } kept)
            {
                throw new InvalidOperationException(kept);
            }
            string consoleText = window.ConsoleOf(run).Text;
            string output = consoleText.Length > 0
                ? TailText(consoleText, 200)
                : TailLines([.. window.BuildTool.Output], 200);
            if (consoleText.Length == 0 && result.ExitCode != 0)
            {
                throw new InvalidOperationException($"{label} failed before starting (exit code {result.ExitCode}):\n{output}");
            }
            return new RunResult(false, result.ExitCode, $"{label} exited with code {result.ExitCode}", output);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    /// <summary>A shell command run beside whatever else does, answered with its own exit code and output.</summary>
    private async Task<RunResult> RunShellAsync(ProjectSession session, ShellRunConfiguration shell, string? arguments, TimeSpan limit, CancellationToken cancel)
    {
        await window.WaitForAgentLaunchPreparedAsync(cancel);
        EnsureCurrent(session, cancel);
        EnsureAllSaved();
        AgentCall.Say($"Running {shell.Name}: waiting up to {Durations.Said(limit)} for it to end");
        try
        {
            (ProgramRun run, Task<ProcessResult> running) = window.StartShellForAgent(session, shell, arguments);
            Shell.IdeErrors.Observe(running);
            string name = run.Name;
            ProgramConsole console = window.ConsoleOf(run);
            if (!await WaitForTaskAsync(running, limit, cancel)) return new RunResult(true, null, $"Running {name}", TailText(console.Text, 200));
            ProcessResult result = await running;
            await Task.Delay(50, cancel);
            return run.Error is { } why ? throw new InvalidOperationException(why)
                : new RunResult(false, result.ExitCode, $"{name} exited with code {result.ExitCode}", TailText(console.Text, 200));
        }
        finally
        {
            AgentCall.Say(null);
        }
    }

    [McpServerTool(Name = McpTools.Stop, Title = "Stop", Destructive = true), Description(
        "Stops whatever build, run, test, debug session or import is currently running in the workspace. A program run or " +
        "debugged is asked to end, as Ctrl+C asks it, so its shutdown hooks run, then ended after 35 s or at a second stop; says how it ended. " +
        "Where several programs run, all are stopped, or the one program names.")]
    public Task<string> Stop(string? program = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
        await window.StopForAgentAsync(cancel, program) ?? "Nothing is running, so nothing was stopped");

    [McpServerTool(Name = McpTools.Output, Title = "A console's last lines", ReadOnly = true), Description(
        "The last lines of a console. of run (the default, unless debugging): what Run's program wrote. of debug: the debugged " +
        "program's console. of build: the Build tool window's output. of terminal: the Terminal tool window's active tab. " +
        "Where several programs run: the name of one, such as 'App #2'; one that runs comes before one of that name that has ended.")]
    public Task<string> Output(
        string? of = null,
        int lines = 200,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        if (lines < 1)
        {
            throw new ArgumentException($"lines is {lines}: a console's last lines are 1 or more");
        }
        string target = of ?? (window.Session is { IsDebugging: true } && !window.RunTool.Console.IsRunning ? "debug" : "run");
        string text = target.ToLowerInvariant() switch
        {
            "build" => window.BuildTool.Output.Count == 0
                ? "The Build console is empty"
                : EndOf(string.Join('\n', window.BuildTool.Output.TakeLast(lines)), AgentAnswers.ConsoleHolds),
            "run" => window.RunTool.Console.Text is { Length: > 0 } runText
                ? EndOf(LastOfText(runText, lines), AgentAnswers.ConsoleHolds)
                : "Run has produced no console output yet",
            "debug" => window.DebugTool.Console.Text is { Length: > 0 } debugText
                ? EndOf(LastOfText(debugText, lines), AgentAnswers.ConsoleHolds)
                : "Debug has produced no console output yet",
            "terminal" => window.TerminalPanel.ActiveTab is { } shell
                ? EndOf(TerminalText(shell.Session, lines), AgentAnswers.ConsoleHolds)
                : throw new InvalidOperationException("The terminal has no shell running"),
            _ => window.ProgramCalled(target) is { } named
                ? window.ConsoleOf(named).Text is { Length: > 0 } namedText ? EndOf(LastOfText(namedText, lines), AgentAnswers.ConsoleHolds) : $"{named.Name} has produced no console output yet"
                : throw new ArgumentException($"No console '{of}'; there are run, debug, build and terminal", nameof(of)),
        };
        return Task.FromResult(text);
    });

    [McpServerTool(Name = McpTools.TestsList, Title = "The unit tests", ReadOnly = true), Description(
        "The JUnit tests discovered in the workspace's test source roots and the results from the last test run, each with its " +
        "full name, state (passed, failed, skipped, notRun) and file:line, and module (module or module:sourceSet) where another " +
        "test has its name. filter narrows by substring of the full name; state narrows by state.")]
    public Task<CallToolResult> TestsList(
        [Description("Part of a test's full name (package.Class.method)")] string? filter = null,
        [Description("passed, failed, skipped or notRun")] string? state = null,
        int limit = 200,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (limit < 1)
        {
            throw new ArgumentException($"limit {limit} lists nothing: give 1 or more");
        }
        string? wantedState = state is null ? null : state.ToLowerInvariant() switch
        {
            "passed" => "passed",
            "failed" => "failed",
            "skipped" => "skipped",
            "notrun" => "notRun",
            _ => throw new ArgumentException($"No state '{state}'; there are passed, failed, skipped and notRun"),
        };
        await OpenedAsync(cancel);
        if (window.Session is not { } session)
        {
            throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        }
        if (session.IsImporting)
        {
            await session.WaitForImportAsync(cancel);
        }

        List<TestInfoRow> rows = [];
        // Where each test is from, by its name: two modules, or two sets of one, may have a class of one name.
        List<(string Module, string SourceSet, SelectedBuild? Of)> places = [];
        Dictionary<string, List<int>> byFullName = new(StringComparer.Ordinal);
        void Add(string name, string key, string state, string? at, string? module, string? set, SelectedBuild? build)
        {
            if (!byFullName.TryGetValue(key, out List<int>? of)) byFullName[key] = of = [];
            of.Add(rows.Count);
            rows.Add(new TestInfoRow(name, state, at));
            places.Add((module ?? string.Empty, set ?? string.Empty, build));
        }
        if (session.Linked.Builds.Count > 0)
        {
            foreach ((SelectedBuild build, JunitTestSource test) in (await window.DiscoverTestsForAgentAsync(session, cancel)).SelectMany(one => one.Tests.Select(test => (one.Of, test))))
            {
                Add(test.FullName, test.FullName, "notRun", string.Create(CultureInfo.InvariantCulture, $"{Relative(test.Path)}:{test.Line}"), test.ModuleId, test.SourceSet, build);
            }
        }
        // A test that ran and was not found in the sources is a row of its own, as each run of one with parameters is.
        int discovered = rows.Count;
        foreach (JunitCase ran in window.TestsTool.Cases)
        {
            string full = string.IsNullOrWhiteSpace(ran.ClassName) ? ran.DisplayName : $"{ran.ClassName}.{ran.DisplayName}";
            string bareMethod = ran.DisplayName.IndexOf('(') is int paren and > 0 ? ran.DisplayName[..paren] : ran.DisplayName;
            string canonicalKey = string.IsNullOrWhiteSpace(ran.ClassName) ? bareMethod : $"{ran.ClassName}.{bareMethod}";
            string outcome = ran.Outcome switch
            {
                TestOutcome.Passed => "passed",
                TestOutcome.Failed => "failed",
                _ => "skipped",
            };
            string? loc = ran.SourcePath is { Length: > 0 } p
                ? ran.Line is int l ? string.Create(CultureInfo.InvariantCulture, $"{Relative(p)}:{l}") : Relative(p)
                : null;
            // Of those of the name, the one it ran as: of its module and set, as far as the result says them. One of a module or set that is gone, or of one of two
            // modules of an id, is a row of its own.
            // Tests that ran before a build was linked state none: they are the opened folder's own.
            SelectedBuild? its = session.Linked.Builds.FirstOrDefault(build => ran.Owner is null ? !build.IsLink : SelectionOwners.Same(build.Owner, ran.Owner));
            JvmModule? of = ran.Module is { Length: > 0 } id ? its?.Snapshot.Only(id) : null;
            string? set = JvmTarget.SetRan(of, ran.SourceSet);
            int[] same = [.. (byFullName.GetValueOrDefault(canonicalKey) ?? []).Where(at => at < discovered && SelectionOwners.Same(places[at].Of?.Owner, its?.Owner) && (string.IsNullOrEmpty(ran.Module) || of is not null && places[at].Module == of.Id)
                && (set is null || places[at].SourceSet.Length == 0 || places[at].SourceSet == set))];
            if (same is [int existing])
            {
                rows[existing] = rows[existing] with { State = outcome, Location = loc ?? rows[existing].Location };
            }
            else
            {
                Add(full, canonicalKey, outcome, loc, ran.Module, ran.SourceSet, its);
            }
        }
        foreach (int at in byFullName.Values.Where(of => of.Any(at => at < discovered) && of.Count > 1).SelectMany(of => of))
        {
            (string module, string set, SelectedBuild? build) = places[at];
            if (build?.Owner is not null && build.Snapshot.Only(module) is { } known) module = EditorWindow.Said(build, known);
            rows[at] = rows[at] with { Module = set.Length > 0 ? $"{module}:{set}" : module.Length > 0 ? module : null };
        }

        List<TestInfoRow> matched = [.. rows.Where(r =>
            (filter is null || r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            && (wantedState is null || r.State == wantedState))];
        (IReadOnlyList<TestInfoRow> kept, string? more) = AgentAnswers.Listed(matched, limit, "test", "filter or state narrows them, a larger limit lists them");
        (kept, string? cut) = AgentAnswers.Within(kept, Size, AgentAnswers.MostCharacters - WordsRoom, "test", "filter or state narrows them");
        return Listed(kept, more ?? cut);
    });

    [McpServerTool(Name = McpTools.TestsRun, Title = "Run unit tests", Destructive = true), Description(
        "Builds and runs JUnit tests through the project's Maven or Gradle wrapper, showing results in the Tests tool window " +
        "and build output in Build. filter selects a class (AppTest, example.AppTest), a method (AppTest#greets or " +
        "AppTest.greets) or a substring matching a discovered test; module narrows to one module, by its name or its folder in full. With debug true the test " +
        "runs under the debugger on the window's breakpoints: the call returns at the first breakpoint stop (say where it " +
        "paused) or when the run ends, and debug_state, debug_step and debug_continue drive it from there. Returns the summary counts " +
        "and every failure with its location and details.")]
    public Task<TestRunInfo> TestsRun(
        string? filter = null,
        string? module = null,
        bool debug = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        module = await ModuleAskedAsync(module, cancel);
        ProjectSession session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, module), cancel);
        if (session.IsRunning)
        {
            throw new InvalidOperationException("A build or run is already under way: stop ends it");
        }
        static void EnsureRuns(SelectedBuild of)
        {
            if (of.Snapshot.BuildSystem == JvmBuildSystem.Idea)
            {
                throw new InvalidOperationException("IntelliJ projects have no Maven or Gradle JUnit runner");
            }
        }
        if (!session.Linked.HasLinks)
        {
            EnsureRuns(window.AgentProjectBuild(session));
        }
        EnsureAllSaved();

        (SelectedBuild Of, JvmModule Module, string? Set)? target = string.IsNullOrWhiteSpace(module) ? null : ModuleNamed(session, module);
        SelectedBuild of = target?.Of ?? (string.IsNullOrWhiteSpace(filter) || !session.Linked.HasLinks ? window.AgentProjectBuild(session) : session.Linked.Builds[0]);
        IReadOnlyList<JunitTestSource> found = [];
        if (!string.IsNullOrWhiteSpace(filter))
        {
            (of, found) = OfBuildMeant(session, filter, await window.DiscoverTestsForAgentAsync(session, cancel, target?.Of));
            // The module is meant as the model has it that the tests were found in.
            target = target is not { } named ? null : (of, ResolveModule(of.Snapshot, named.Module.Id), named.Set);
            if (target?.Set is { } ofSet) found = [.. found.Where(test => test.SourceSet == ofSet)];
            if (session.IsRunning)
            {
                throw new InvalidOperationException("A build or run is already under way: stop ends it");
            }
        }
        EnsureRuns(of);
        JvmModule? targetModule = target?.Module;
        TestSelector selector = TestsCalled(of.Snapshot, targetModule, filter, found) with { Owner = of.Owner };
        if (target?.Set is { } set) selector = selector with { SourceSet = set };

        window.ToolDock.ShowBehind(debug ? ToolWindowIds.Debug : ToolWindowIds.Tests);
        window.BuildTool.Reset();
        AgentCall.Say(string.IsNullOrWhiteSpace(filter)
            ? $"{(debug ? "Debugging" : "Running")} unit tests{(targetModule is null ? string.Empty : $" in {EditorWindow.Said(of, targetModule)}")}"
            : $"{(debug ? "Debugging" : "Running")} unit tests matching '{filter.Trim()}'");
        try
        {
            if (debug)
            {
                int beforeStops = session.DebugStopCount;
                Task<TestRunResult> debugRun = session.DebugTestAsync(selector, cancel);
                Shell.IdeErrors.Observe(debugRun);
                // Until the first breakpoint stop or the run's end, as debug_start waits: a test debug compiles
                // first, so poll for a pause rather than asking once (no debugger stands yet while it compiles).
                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(180);
                while (!debugRun.IsCompleted && !session.IsPaused && DateTimeOffset.UtcNow < deadline)
                {
                    if (session.DebugStopCount > beforeStops && session.IsPaused)
                    {
                        break;
                    }
                    await Task.Delay(200, cancel);
                }
                if (session.IsPaused && session.LastPause?.Frames.FirstOrDefault(f => f.Path is not null) is { } top)
                {
                    string pausedAt = top.Path is { } pausedPath
                        ? string.Create(CultureInfo.InvariantCulture, $"{Relative(pausedPath)}:{top.Line}")
                        : top.Display;
                    return new TestRunInfo(
                        $"Debugging tests: paused at {pausedAt}",
                        0, 0, 0, [],
                        TailLines([.. window.BuildTool.Output], 120));
                }
                if (!debugRun.IsCompleted)
                {
                    return new TestRunInfo("Debugging tests: still running", 0, 0, 0, [],
                        TailLines([.. window.BuildTool.Output], 120));
                }
                TestRunResult debugged = await debugRun;
                return TestRunSummary(debugged);
            }
            TestRunResult result = await session.TestAsync(selector, cancel);
            return TestRunSummary(result);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.HotReload, Title = "Apply Hot Reload changes", Destructive = true), Description(
        "Applies saved edits to the Compose for Desktop program running under Run with Compose Hot Reload, saving modified " +
        "open files first and running the module's reload task.")]
    public Task<HotReloadInfo> HotReload(
        bool? restart = null,
        int waitSeconds = 30,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (restart == true)
        {
            throw new ArgumentException("Restart-on-edit is not supported by Compose Hot Reload here");
        }
        if (waitSeconds < 1)
        {
            throw new ArgumentException("waitSeconds is 1 or more");
        }
        ProjectSession session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within), cancel);
        if (session.HotReloading is not { } module)
        {
            throw new InvalidOperationException("Compose Hot Reload is not running: start a Compose Gradle module with Run with Compose Hot Reload first");
        }
        EnsureAllSaved();
        AgentCall.Say($"Reloading {module.Name}");
        try
        {
            ProcessResult? result = await session.HotReloadAsync(cancel)
                .WaitAsync(TimeSpan.FromSeconds(Math.Min(waitSeconds, 600)), cancel);
            if (result is null)
            {
                throw new InvalidOperationException("Compose Hot Reload ended before changes could be reloaded");
            }
            string? tail = result.ExitCode == 0 || result.Output.Count == 0
                ? null
                : TailLines([.. result.Output.Select(o => OutputDiagnostics.BuildText(o.Line))], 80);
            return new HotReloadInfo(
                result.ExitCode == 0 ? "applied" : "failed",
                result.ExitCode == 0
                    ? $"Reloaded {module.Name} in {Durations.Said(result.Elapsed)}"
                    : $"Reload of {module.Name} failed (exit code {result.ExitCode})",
                tail);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    /// <summary>A finished test run as tests_run reports it: summary counts, every failure that fits, and the build
    /// output's tail when the invocation failed.</summary>
    private TestRunInfo TestRunSummary(TestRunResult result)
    {
        int passed = result.Cases.Count(c => c.Outcome == TestOutcome.Passed);
        int failed = result.Cases.Count(c => c.Outcome == TestOutcome.Failed);
        int skipped = result.Cases.Count(c => c.Outcome == TestOutcome.Skipped);
        List<TestFailure> failures = [.. result.Cases
            .Where(c => c.Outcome == TestOutcome.Failed)
            .Select(c => new TestFailure(
                string.IsNullOrWhiteSpace(c.ClassName) ? c.DisplayName : $"{c.ClassName}.{c.DisplayName}",
                c.SourcePath is { Length: > 0 } p ? c.Line is int l ? string.Create(CultureInfo.InvariantCulture, $"{Relative(p)}:{l}") : Relative(p) : null,
                AgentAnswers.Cut(c.Detail ?? string.Empty, 4_000)))];

        string summary = result.Cases.Count == 0
            ? result.ExitCode == 0 ? "No tests ran" : $"Test build failed (exit code {result.ExitCode})"
            : $"{passed} passed, {failed} failed, {skipped} skipped";
        if (result.Cases.Count > 0 && result.ExitCode != 0)
        {
            summary += $"; test invocation failed (exit code {result.ExitCode})";
        }
        if (result.UnreadableSuites.Count > 0)
        {
            summary += $"; results missing, test report unreadable: {AgentAnswers.Cut(string.Join(", ", result.UnreadableSuites), 1_000)}";
        }
        string? output = result.ExitCode != 0 || result.UnreadableSuites.Count > 0
            ? TailLines([.. window.BuildTool.Output], 120)
            : null;

        TestRunInfo info = new(summary, passed, failed, skipped, [], output);
        int kept = AgentAnswers.Fitting(failures, Size, Math.Max(0, Room(info)));
        return info with
        {
            Failures = kept == failures.Count ? failures : [.. failures.Take(kept)],
            More = kept < failures.Count ? AgentAnswers.More(failures.Count - kept, "failure", "filter narrows the test run") : null,
        };
    }

    private void EnsureAllSaved()
    {
        (_, IReadOnlyList<(string Path, string Why)> failed) = window.SaveAllForAgent();
        if (failed.Count > 0)
        {
            throw new InvalidOperationException($"Could not save modified files first: {string.Join(", ", failed.Select(f => $"{Relative(f.Path)} ({f.Why})"))}");
        }
    }

    /// <summary>The module an argument asks for, by the name the tools take it by: a full path is a module's folder, and null
    /// where it is the open folder or, for a call sent here for its worktree, a folder above that, which is the whole build;
    /// what is no full path is as it was given.</summary>
    /// <exception cref="ArgumentException">No module is in the folder, or several are, which are named.</exception>
    private async Task<string?> ModuleAskedAsync(string? module, CancellationToken cancel)
    {
        if (module?.Trim() is not { Length: > 0 } given || !Path.IsPathFullyQualified(given))
        {
            return module;
        }
        string folder = Resolve(Named(given));
        await OpenedAsync(cancel);
        if (window.Folder is { } open && PathNames.Same(folder, PathNames.Canonical(open)))
        {
            return null;
        }
        ProjectSession session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        if (session.IsTrusted)
        {
            session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within), cancel);
        }
        (SelectedBuild Of, JvmModule Module)[] there = InFolder();
        if (there.Length == 0 && session is { IsTrusted: true, Linked.HasLinks: true })
        {
            // It may be a linked build's, imported after the folder's own.
            await WithServerAsync(async (say, within) =>
            {
                say($"Waiting for the builds linked in {session.Name} to be imported");
                await session.Linked.SettleAsync(within);
                return true;
            }, cancel);
            there = InFolder();
        }
        string Called((SelectedBuild Of, JvmModule Module) one) => session.Linked.HasLinks ? EditorWindow.Said(one.Of, one.Module) : one.Module.Id;
        return there switch
        {
            [var only] => Called(only),
            [] => throw new ArgumentException($"No module's folder is {folder}: workspace lists the modules, and {session.Root} is the whole build"),
            _ => throw new ArgumentException($"Which module of {folder} is meant cannot be told: {string.Join(", ", there.Select(Called))}. Give its name"),
        };

        (SelectedBuild Of, JvmModule Module)[] InFolder() =>
            [.. session.Linked.Builds.SelectMany(build => build.Snapshot.Modules.Where(one => PathNames.Same(PathNames.Canonical(one.Root), folder)).Select(one => (build, one)))];
    }

    /// <summary>The module of a name, and the build it is of (<see cref="EditorWindow.AgentModule"/> where builds are linked).</summary>
    private static (SelectedBuild Of, JvmModule Module, string? Set) ModuleNamed(ProjectSession session, string name) => session.Linked.HasLinks ? EditorWindow.AgentModule(session, name.Trim())
        : session.Linked.Builds is [var own, ..] ? (own, ResolveModule(own.Snapshot, name), null) : throw new InvalidOperationException($"{session.Name}'s project has not been imported yet");

    /// <summary>Of the builds whose tests were looked for, the one a filter means: that with its class, whole before simple, else that with a test that holds the text; the build that work on
    /// the project is of where none has any.</summary>
    /// <exception cref="ArgumentException">Several have it, which are named.</exception>
    private (SelectedBuild Of, IReadOnlyList<JunitTestSource> Tests) OfBuildMeant(ProjectSession session, string filter, IReadOnlyList<(SelectedBuild Of, IReadOnlyList<JunitTestSource> Tests)> found)
    {
        if (found.Count == 1)
        {
            return found[0];
        }
        string query = filter.Trim(), type = query.IndexOf('#') is > 0 and var hash ? query[..hash].Trim() : query, method = type.Length < query.Length ? query[(type.Length + 1)..].Trim(' ', '#') : string.Empty;
        foreach (Func<JunitTestSource, bool> means in new Func<JunitTestSource, bool>[]
        {
            test => test.ClassName.Equals(type, StringComparison.OrdinalIgnoreCase) && (method.Length == 0 || test.MethodName.Equals(method, StringComparison.OrdinalIgnoreCase)),
            test => test.ClassName.EndsWith("." + type, StringComparison.OrdinalIgnoreCase) && (method.Length == 0 || test.MethodName.Equals(method, StringComparison.OrdinalIgnoreCase)),
            test => method.Length == 0 && test.FullName.Contains(query, StringComparison.OrdinalIgnoreCase),
        })
        {
            (SelectedBuild Of, IReadOnlyList<JunitTestSource> Tests)[] having = [.. found.Where(one => one.Tests.Any(means))];
            if (having is [var only])
            {
                return only;
            }
            if (having.Length > 1)
            {
                string[] places = [.. having.SelectMany(one => one.Tests.Where(means).Select(test => $"{(one.Of.Snapshot.Only(test.ModuleId) is { } module ? EditorWindow.Said(one.Of, module) : test.ModuleId)}{(test.SourceSet.Length > 0 ? ":" + test.SourceSet : "")}: {test.ClassName}")).Distinct()];
                throw new ArgumentException($"More than one test class matches '{query}': {string.Join(", ", places.Take(8))}{(places.Length > 8 ? "…" : "")}. Name its module with module");
            }
        }
        SelectedBuild project = window.AgentProjectBuild(session);
        return found.First(one => SelectionOwners.Same(one.Of.Owner, project.Owner));
    }

    private static JvmModule ResolveModule(WorkspaceSnapshot snapshot, string name) =>
        snapshot.Called(name) is { Count: > 0 } called
        ? called.Count == 1 ? called[0] : throw new ArgumentException($"Which module '{name}' is cannot be told.{snapshot.Meant(name)}")
        : throw new ArgumentException($"No module is named '{name}'; workspace lists: {string.Join(", ", snapshot.Modules.Select(m => m.Name))}");

    private static ProjectBuildKind? NamedBuildKind(string task) => task.ToLowerInvariant() switch
    {
        "rebuild" => ProjectBuildKind.Rebuild,
        "clean" => ProjectBuildKind.Clean,
        "package" => ProjectBuildKind.Package,
        _ => null,
    };

    /// <summary>The tests a filter names among those found: a class, a method of one, or whatever holds the text. One class is run of the module and
    /// source set its file is in.</summary>
    /// <exception cref="ArgumentException">The class or method is in several modules or sets, which are named.</exception>
    internal static TestSelector TestsCalled(WorkspaceSnapshot snapshot, JvmModule? targetModule, string? filter, IReadOnlyList<JunitTestSource> discovered)
    {
        string moduleId = targetModule?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(filter))
        {
            return new TestSelector(snapshot.BuildSystem, moduleId, string.Empty);
        }
        string query = filter.Trim();
        if (targetModule is not null)
        {
            discovered = [.. discovered.Where(d => string.Equals(d.ModuleId, targetModule.Id, StringComparison.OrdinalIgnoreCase))];
        }

        // Exact Class#method notation.
        if (query.IndexOf('#') is int hash and > 0)
        {
            string cls = query[..hash].Trim();
            string method = query[(hash + 1)..].Trim();
            JunitTestSource[] named = [.. OfClass(cls).Where(d => d.MethodName.Equals(method, StringComparison.OrdinalIgnoreCase))];
            return named.Length == 0 ? new TestSelector(snapshot.BuildSystem, Module(OfClass(cls)), cls, method) : Of(named, named[0].MethodName);
        }

        if (OfClass(query) is { Length: > 0 } ofClass)
        {
            return Of(ofClass, null);
        }
        JunitTestSource[] matching = [.. discovered.Where(d =>
            d.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || d.MethodName.Equals(query, StringComparison.OrdinalIgnoreCase))];
        if (matching.DistinctBy(d => d.ClassName).Count() == 1)
        {
            return Of(matching, matching.DistinctBy(d => d.MethodName).Count() == 1 ? matching[0].MethodName : null);
        }
        return new TestSelector(snapshot.BuildSystem, Module(matching), query);

        // The module of what a filter means that is no one class: an empty one would run every module's.
        string Module(JunitTestSource[] meant)
        {
            string[] of = [.. meant.Select(d => d.ModuleId).Distinct(StringComparer.Ordinal)];
            string module = targetModule?.Id ?? (of is [var one] ? one : DefaultTestModule(snapshot, null));
            return module.Length > 0 ? module
                : throw new ArgumentException($"Which module's tests '{query}' means is not known: name one with module{(of.Length > 0 ? $", of {string.Join(", ", of.Take(8))}" : string.Empty)}");
        }

        // The tests of the class of a name, whole before simple.
        JunitTestSource[] OfClass(string name) =>
            discovered.Where(d => d.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } whole ? whole
                : [.. discovered.Where(d => d.ClassName.EndsWith("." + name, StringComparison.OrdinalIgnoreCase))];

        TestSelector Of(JunitTestSource[] found, string? method)
        {
            (string Module, string Set, string Class)[] places = [.. found.Select(d => (d.ModuleId, d.SourceSet.Length > 0 ? d.SourceSet : JvmTarget.ForFile(snapshot, d.Path).Target?.Set?.Name ?? string.Empty, d.ClassName)).Distinct()];
            return places.Length == 1 ? new TestSelector(snapshot.BuildSystem, places[0].Module, places[0].Class, method) { SourceSet = places[0].Set }
                : throw new ArgumentException($"More than one test class matches '{query}': {string.Join(", ", places.Select(place => $"{place.Module}{(place.Set.Length > 0 ? ":" + place.Set : "")}: {place.Class}"))}");
        }
    }

    private static string DefaultTestModule(WorkspaceSnapshot snapshot, JvmModule? targetModule)
    {
        if (targetModule is not null)
        {
            return targetModule.Id;
        }
        JvmModule[] withTests = [.. snapshot.Modules.Where(EditorWindow.HasTests)];
        return withTests.Length == 1 ? withTests[0].Id : string.Empty;
    }

    private List<Finding> ParseBuildFindings(IReadOnlyList<ProcessOutput> output, string root)
    {
        List<Finding> findings = [];
        HashSet<(string, int, int, string)> seen = [];
        foreach (ProcessOutput item in output)
        {
            string line = OutputDiagnostics.BuildText(item.Line);
            if (OutputDiagnostics.Location(line) is not { } loc)
            {
                continue;
            }
            string? colour = OutputDiagnostics.Colour(line);
            string severity = colour == TokenKeys.Syntax_BuildWarning ? "warning" : "error";
            string path = Path.IsPathRooted(loc.Path) ? loc.Path : Path.Combine(root, loc.Path);
            string relative = Relative(PathNames.Canonical(path));
            string message = line.Trim();
            if (seen.Add((relative, loc.Line, loc.Column, message)))
            {
                findings.Add(new Finding(severity, null, message, relative, loc.Line, loc.Column));
            }
        }
        return findings;
    }

    private static async Task<bool> WaitForTaskAsync(Task task, TimeSpan limit, CancellationToken cancel)
    {
        if (task.IsCompleted)
        {
            return true;
        }
        if (limit <= TimeSpan.Zero)
        {
            return false;
        }
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        wait.CancelAfter(limit);
        try
        {
            await task.WaitAsync(wait.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return task.IsCompleted;
        }
    }

    private static string TailText(string text, int maxLines) =>
        TailLines(text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), maxLines);

    internal static string TailLines(IReadOnlyList<string> all, int maxLines)
    {
        int start = Math.Max(0, all.Count - maxLines);
        int room = AgentAnswers.MostCharacters - WordsRoom;
        List<string> kept = [];
        int total = 0;
        for (int i = all.Count - 1; i >= start; i--)
        {
            string line = all[i];
            if (kept.Count > 0 && total + line.Length + 1 > room)
            {
                // A line too long for the room left comes as its end, marked cut, never dropped whole.
                int left = room - total - 2;
                if (left > 0)
                {
                    kept.Add($"…{line[^left..]}");
                }
                break;
            }
            kept.Add(line.Length > room ? AgentAnswers.Cut(line, room) : line);
            total += kept[^1].Length + 1;
        }
        kept.Reverse();
        return string.Join('\n', kept);
    }

    private static string LastOfText(string text, int maxLines)
    {
        string[] all = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', all.Skip(Math.Max(0, all.Length - maxLines)));
    }

    /// <summary>The end of what was written, within an answer's room or its part of it <paramref name="among"/> several, after
    /// words of how much was left out and <paramref name="how"/> to read it.</summary>
    internal static string EndOf(string text, string how, int among = 1)
    {
        (string shown, int left) = AgentAnswers.LastLines(text, (AgentAnswers.MostCharacters - WordsRoom) / Math.Max(1, among), Size);
        return left == 0 ? shown : $"{AgentAnswers.More(left, "line", how)}\n{shown}";
    }

    private static string TerminalText(Passenger.Terminal.TerminalSession session, int maxLines)
    {
        // A line wider than the terminal comes whole, its rows joined where it wrapped.
        Passenger.Terminal.TerminalScreen screen = session.Screen;
        List<string> all = [.. screen.TextOf(screen.FirstLine, screen.ScreenTop + screen.Rows - 1).Select(l => l.TrimEnd())];
        while (all.Count > 0 && all[^1].Length == 0)
        {
            all.RemoveAt(all.Count - 1);
        }
        return string.Join('\n', all.Skip(Math.Max(0, all.Count - maxLines)));
    }
}

/// <summary>The outcome of build: whether it succeeded, summary, error/warning counts, parsed findings, and output tail when failed.</summary>
public sealed record BuildResult(bool Succeeded, string Message, int Errors, int Warnings, IReadOnlyList<Finding> Problems, string? Output)
{
    public string? More { get; init; }
}

/// <summary>The outcome of run: whether the program is still running, exit code once ended, status, and recent output.</summary>
public sealed record RunResult(bool Running, int? ExitCode, string Status, string Output);

/// <summary>A unit test as tests_list lists it.</summary>
/// <param name="Name">The class and the method.</param>
/// <param name="State">Passed, failed, skipped or notRun.</param>
/// <param name="Location">Its file and line.</param>
public sealed record TestInfoRow(string Name, string State, string? Location)
{
    /// <summary>The module, and its source set, the test is of, where another row has its name; null otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Module { get; init; }
}

/// <summary>The outcome of tests_run: summary, counts, failing tests, and build output tail when the test build failed.</summary>
public sealed record TestRunInfo(string Summary, int Passed, int Failed, int Skipped, IReadOnlyList<TestFailure> Failures, string? Output = null)
{
    public string? More { get; init; }
}

/// <summary>One failing test from tests_run.</summary>
public sealed record TestFailure(string Name, string? Location, string Detail);

/// <summary>The outcome of hot_reload.</summary>
public sealed record HotReloadInfo(string Result, string Said, string? Output = null);
