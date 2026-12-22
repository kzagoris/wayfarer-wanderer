using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What Run Tests and Debug Tests will run from where the caret, the Explorer selection or a gutter run mark
/// stands: one test method, one test class, a package (or the active module's tests), or a <c>main</c> class run as a
/// launch configuration.</summary>
internal sealed record TestCaretTarget(TestSelector? Selector, string? MainClass, string ModuleId, string? Label)
{
    /// <summary>The source set of the file a main class is in; empty where it was not begun from one.</summary>
    public string SourceSet { get; init; } = string.Empty;

    /// <summary>Why it cannot be run, where the file it was begun from is of more than one set or module alike; null where it can.</summary>
    public string? WhyNot { get; init; }
}

public sealed partial class EditorWindow
{
    /// <summary>The gutter run marks beside the breakpoints of the split worked in: beside each test method, test class and <c>main</c> of the
    /// shown file, coloured as each last ran.</summary>
    public RunMarkColumn RunMarks => splits.Active.RunMarks;

    /// <summary>The run-mark menu last opened, kept for a test to read; null once it closes.</summary>
    internal ContextMenu? RunMarkMenu { get; private set; }

    private readonly Dictionary<(string Module, string ClassName, string MethodName), (string Path, int Line, long ModifiedTicks)> resolvedTestCases = [];

    /// <summary>Where a reported test case lives in the sources when its report carried no usable path: the
    /// method of its class found by scanning the module's test source roots (its class declaration where the
    /// method itself is not found), cached against the file's stamp. Null when no test source declares it.</summary>
    internal (string Path, int Line)? ResolveTestCaseSource(JunitCase chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        if (Session is not { } session)
        {
            return null;
        }
        string wantedClass = chosen.ClassName.Replace('$', '.');
        string wantedMethod = chosen.BaseMethodName;
        var cacheKey = (chosen.Module ?? string.Empty, wantedClass, wantedMethod);
        if (resolvedTestCases.TryGetValue(cacheKey, out var cached))
        {
            try
            {
                if (new FileInfo(cached.Path).LastWriteTimeUtc.Ticks == cached.ModifiedTicks && File.Exists(cached.Path))
                {
                    return (cached.Path, cached.Line);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
            resolvedTestCases.Remove(cacheKey);
        }

        List<string> roots = [];
        if (session.Snapshot is { } snapshot)
        {
            IReadOnlyList<JvmModule> candidates = chosen.Module is { Length: > 0 } module && snapshot.Module(module) is { } own
                ? [own]
                : snapshot.Modules;
            roots.AddRange(candidates
                .SelectMany(candidate => candidate.SourceRoots)
                .Where(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin)
                .Select(root => root.Path));
            if (roots.Count == 0)
            {
                roots.AddRange(candidates
                    .SelectMany(candidate => candidate.SourceRoots)
                    .Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin)
                    .Select(root => root.Path));
            }
        }
        if (roots.Count == 0)
        {
            roots.Add(session.Root);
        }

        string outerName = wantedClass[(wantedClass.LastIndexOf('.') + 1)..].Split('$')[0];
        string? reportedFile = chosen.SourcePath is { Length: > 0 } reported ? Path.GetFileName(reported) : null;
        List<string> matchingName = [];
        List<string> everySource = [];
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            CollectSourceFiles(root, outerName, reportedFile, matchingName, everySource);
        }
        foreach (string file in matchingName.Count > 0 ? matchingName : everySource)
        {
            string text = documents.TryGetValue(Path.GetFullPath(file), out OpenDocument? open)
                ? open.Document.Snapshot.ToString()
                : ReadTextOrEmpty(file);
            if (text.Length == 0)
            {
                continue;
            }
            bool kotlin = Path.GetExtension(file).ToLowerInvariant() is ".kt" or ".kts";
            foreach (JunitTestSource method in JunitTestDiscovery.Scan(chosen.Module ?? string.Empty, file, text, kotlin))
            {
                if (string.Equals(method.ClassName.Replace('$', '.'), wantedClass, StringComparison.Ordinal)
                    && string.Equals(method.MethodName, wantedMethod, StringComparison.Ordinal))
                {
                    return CacheResolved(cacheKey, file, method.Line);
                }
            }
            foreach (JunitTestClassSource cls in JunitTestDiscovery.ScanClasses(chosen.Module ?? string.Empty, file, text, kotlin))
            {
                if (string.Equals(cls.ClassName.Replace('$', '.'), wantedClass, StringComparison.Ordinal))
                {
                    return CacheResolved(cacheKey, file, cls.Line);
                }
            }
        }
        return null;

        (string Path, int Line)? CacheResolved((string, string, string) key, string file, int line)
        {
            long modified = 0;
            try
            {
                modified = new FileInfo(file).LastWriteTimeUtc.Ticks;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
            resolvedTestCases[key] = (file, line, modified);
            return (file, line);
        }

        static void CollectSourceFiles(string root, string outerName, string? reportedFile,
            List<string> matchingName, List<string> everySource)
        {
            if (!Directory.Exists(root))
            {
                return;
            }
            Stack<string> pending = new([root]);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(dir).ToList();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (string entry in entries)
                {
                    string name = Path.GetFileName(entry);
                    if (Directory.Exists(entry))
                    {
                        if (name is not ("target" or "build" or ".wayfarer" or ".git" or "bin" or "obj" or ".gradle"))
                        {
                            pending.Push(entry);
                        }
                        continue;
                    }
                    string extension = Path.GetExtension(entry).ToLowerInvariant();
                    if (extension is not (".java" or ".kt" or ".kts"))
                    {
                        continue;
                    }
                    everySource.Add(entry);
                    string stem = Path.GetFileNameWithoutExtension(entry);
                    if (string.Equals(stem, outerName, StringComparison.Ordinal)
                        || reportedFile is not null && string.Equals(name, reportedFile, StringComparison.OrdinalIgnoreCase))
                    {
                        matchingName.Add(entry);
                    }
                }
            }
        }
    }

    /// <summary>What a group's run marks are read from: its file's path, text and module.</summary>
    private (string? Path, string? Text, string ModuleId) ShownForRunMarks(EditorGroup group) =>
        group.Editor.IsVisible && PathIn(group) is { } path
            ? (path, group.Editor.Document.Snapshot.ToString(), ModuleOfFile(path)?.Id ?? string.Empty)
            : (null, null, string.Empty);

    /// <summary>Outcome of a mark in the session's latest runs: a method's own, a class's aggregated, a main's none.</summary>
    private TestOutcome? OutcomeOfRunMark(RunMark mark)
    {
        if (Session is not { } session)
        {
            return null;
        }
        return mark.Kind switch
        {
            RunMarkKind.TestMethod => session.TestOutcomeFor(mark.ClassName, mark.MethodName ?? string.Empty),
            RunMarkKind.TestClass => session.TestOutcomeForClass(mark.ClassName),
            _ => null,
        };
    }

    /// <summary>The file shown changed: scan its run marks now, and rescan after each typing pause in it.</summary>
    private void RunMarksFollowFile() => RunMarks.Follow(Editor.IsVisible && SourcePath is not null ? Editor.Document : null);

    private void ShowRunMarkMenu(CodeEditor editor, RunMarkColumn column, RunMark mark, Point at)
    {
        ContextMenu menu = new();
        MenuItem run = new() { Header = $"Run '{mark.Label}'" };
        run.Click += (_, _) => StartMark(mark, LaunchMode.Run);
        MenuItem debug = new() { Header = $"Debug '{mark.Label}'" };
        debug.Click += (_, _) => StartMark(mark, LaunchMode.Debug);
        MenuItem profile = new() { Header = $"Profile '{mark.Label}'" };
        profile.Click += (_, _) => StartMark(mark, LaunchMode.Profile);
        if ((WhyNotProfile() ?? (Session?.Snapshot is { } snapshot ? WhyNotProfileTarget(snapshot, TargetForMark(snapshot, mark)) : null)) is { } refused)
        {
            profile.IsEnabled = false;
            ToolTip.SetTip(profile, refused);
            ToolTip.SetShowOnDisabled(profile, true);
        }
        menu.Items.Add(run);
        menu.Items.Add(debug);
        menu.Items.Add(profile);
        column.ActiveLine = mark.Line;
        menu.Closed += (_, _) =>
        {
            if (column.ActiveLine == mark.Line)
            {
                column.ActiveLine = null;
            }
            if (RunMarkMenu == menu)
            {
                RunMarkMenu = null;
            }
        };
        RunMarkMenu = menu;
        Rect anchor = editor.GutterColumnRect(column, mark.Line);
        if (anchor.Width <= 0 || anchor.Height <= 0)
        {
            anchor = new Rect(at.X, at.Y, 1, Math.Max(1, editor.LineHeight));
        }
        menu.PlacementTarget = editor;
        menu.PlacementRect = anchor;
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Open(editor);
    }

    /// <summary>What Run Tests (or Debug Tests) runs now, resolved as IntelliJ resolves it: the Explorer's chosen file,
    /// package or module when the Explorer has the keys; in the open file, the test method or class at the caret, else
    /// its <c>main</c>; otherwise the active module's tests.</summary>
    internal TestCaretTarget? ResolveCaretTarget()
    {
        if (Session?.Snapshot is not { } snapshot)
        {
            return null;
        }
        if (ExplorerHasKeys() && Explorer.Selected?.Path is { } chosen)
        {
            return TargetForPath(snapshot, chosen);
        }
        if (SourcePath is { } path && Path.GetExtension(path).ToLowerInvariant() is ".java" or ".kt" or ".kts")
        {
            RunMarks.Rescan();
            if (RunMarks.AtCaret(Editor.CaretPosition.Line) is { } mark)
            {
                return TargetForMark(snapshot, mark);
            }
        }
        JvmModule? module = ActiveTestModule(snapshot);
        return module is null ? null : new TestCaretTarget(
            new TestSelector(snapshot.BuildSystem, module.Id, string.Empty), null, module.Id, null);
    }

    private bool ExplorerHasKeys()
    {
        if (FocusManager?.GetFocusedElement() is not Visual focused)
        {
            return false;
        }
        return ReferenceEquals(focused, Explorer) || focused.GetVisualAncestors().Contains(Explorer);
    }

    /// <summary>The active module for a run with nothing chosen: the open file's module when it holds tests, else the
    /// first module that does, else the open file's (or the project's first).</summary>
    private JvmModule? ActiveTestModule(WorkspaceSnapshot snapshot)
    {
        JvmModule? current = CurrentModule();
        if (current is not null && current.SourceRoots.Any(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin))
        {
            return current;
        }
        return snapshot.Modules.FirstOrDefault(candidate =>
                candidate.SourceRoots.Any(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin))
            ?? current;
    }

    private TestCaretTarget? TargetForMark(WorkspaceSnapshot snapshot, RunMark mark) => TargetForMark(snapshot,
        mark.Kind, mark.ClassName, mark.MethodName, mark.ModuleId, mark.Path);

    /// <param name="path">The file the class is in, whose module and source set it is run of.</param>
    /// <param name="moduleId">The module where no folder of one holds the file.</param>
    private static TestCaretTarget TargetForMark(WorkspaceSnapshot snapshot, RunMarkKind kind, string className, string? methodName, string moduleId, string path)
    {
        JvmTarget? held = JvmTarget.OfFile(snapshot, path);
        string id = held?.Of.Id ?? moduleId, set = held?.Set?.Name ?? string.Empty;
        return Target() with { WhyNot = held is null ? null : JvmTarget.ForFile(snapshot, path).WhyNot };

        TestCaretTarget Target() => kind switch
        {
            RunMarkKind.TestMethod => new TestCaretTarget(
                new TestSelector(snapshot.BuildSystem, id, className, methodName) { SourceSet = set }, null, id,
                $"{TestSimpleName(className)}.{methodName}()"),
            RunMarkKind.Main => new TestCaretTarget(null, className, id, $"{TestSimpleName(className)}.main()") { SourceSet = set },
            _ => new TestCaretTarget(
                new TestSelector(snapshot.BuildSystem, id, className) { SourceSet = set }, null, id, TestSimpleName(className)),
        };
    }

    private static string TestSimpleName(string className)
    {
        string afterPackage = className[(className.LastIndexOf('.') + 1)..];
        int nested = afterPackage.LastIndexOf('$');
        return nested >= 0 ? afterPackage[(nested + 1)..] : afterPackage;
    }

    private static JvmModule? ModuleContaining(WorkspaceSnapshot snapshot, string path) => snapshot.Modules
        .Where(module => PathNames.IsUnder(path, module.Root))
        .OrderByDescending(module => Path.GetFullPath(module.Root).Length)
        .FirstOrDefault();

    /// <summary>What a chosen Explorer path runs: a file's test class (else its <c>main</c>), a package folder's tests,
    /// a main-source folder's first <c>main</c>, or a module's tests.</summary>
    private TestCaretTarget? TargetForPath(WorkspaceSnapshot snapshot, string path)
    {
        JvmModule? module = ModuleContaining(snapshot, path) ?? ActiveTestModule(snapshot);
        if (module is null)
        {
            return null;
        }
        string moduleId = module.Id;
        if (Directory.Exists(path))
        {
            if (PathNames.Same(path, module.Root))
            {
                return new TestCaretTarget(new TestSelector(snapshot.BuildSystem, moduleId, string.Empty), null, moduleId, null);
            }
            JvmSourceRoot? root = module.SourceRoots
                .Where(candidate => PathNames.IsUnder(path, candidate.Path))
                .OrderByDescending(candidate => candidate.Path.Length)
                .FirstOrDefault();
            if (root is null)
            {
                return new TestCaretTarget(new TestSelector(snapshot.BuildSystem, moduleId, string.Empty), null, moduleId, null);
            }
            string package = Path.GetRelativePath(root.Path, path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Where(segment => segment.Length > 0 && segment != ".")
                .Aggregate(string.Empty, (acc, segment) => acc.Length == 0 ? segment : acc + "." + segment);
            if (root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin)
            {
                return package.Length == 0
                    ? new TestCaretTarget(new TestSelector(snapshot.BuildSystem, moduleId, string.Empty), null, moduleId, null)
                    : new TestCaretTarget(TestSelector.ForPackage(snapshot.BuildSystem, moduleId, package), null, moduleId, null);
            }
            foreach (string file in Directory.EnumerateFiles(path, "*.java", SearchOption.AllDirectories)
                         .Concat(Directory.EnumerateFiles(path, "*.kt", SearchOption.AllDirectories))
                         .Order(PathNames.Comparer))
            {
                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                bool kotlin = file.EndsWith(".kt", StringComparison.OrdinalIgnoreCase);
                if (JunitTestDiscovery.ScanMains(moduleId, file, text, kotlin).FirstOrDefault() is { } main)
                {
                    return TargetForMark(snapshot, RunMarkKind.Main, main.ClassName, null, moduleId, file);
                }
            }
            return new TestCaretTarget(new TestSelector(snapshot.BuildSystem, moduleId, string.Empty), null, moduleId, null);
        }
        if (File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".java" or ".kt" or ".kts")
        {
            string text = documents.TryGetValue(Path.GetFullPath(path), out OpenDocument? open)
                ? open.Document.Snapshot.ToString()
                : ReadTextOrEmpty(path);
            bool kotlin = Path.GetExtension(path).ToLowerInvariant() is ".kt" or ".kts";
            if (JunitTestDiscovery.ScanClasses(moduleId, path, text, kotlin).FirstOrDefault() is { } cls)
            {
                return TargetForMark(snapshot, RunMarkKind.TestClass, cls.ClassName, null, moduleId, path);
            }
            if (JunitTestDiscovery.ScanMains(moduleId, path, text, kotlin).FirstOrDefault() is { } main)
            {
                return TargetForMark(snapshot, RunMarkKind.Main, main.ClassName, null, moduleId, path);
            }
        }
        return new TestCaretTarget(new TestSelector(snapshot.BuildSystem, moduleId, string.Empty), null, moduleId, null);
    }

    private static string ReadTextOrEmpty(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private string RunTestsTitleNow(bool debug) =>
        ResolveCaretTarget()?.Label is { } label ? $"{(debug ? "Debug" : "Run")} '{label}'" : debug ? "Debug Tests" : "Run Tests";

    private string? WhyNotTests() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning ? "A build or run is under way"
        : null;

    private CancellationTokenSource? runUntilFailureCancel;

    /// <summary>For tests: how many passes Run Until Failure makes before stopping without a failure (100 in use).</summary>
    internal int RunUntilFailureCapForTests { get; set; } = 100;

    /// <summary>For tests: replaces the real test run inside Run Until Failure, so its looping can be driven without a build.</summary>
    internal Func<TestSelector, CancellationToken, Task<TestRunResult>>? RunTestOverrideForTests { get; set; }

    /// <summary>Whether Run Until Failure is looping now.</summary>
    internal bool IsRunUntilFailureActive => runUntilFailureCancel is not null;

    /// <summary>The Tests menu's rerun, rerun-failed, run-all, stop and run-until-failure actions, beside Run Tests and Debug Tests.</summary>
    private void AddTestActions()
    {
        Actions.Add(new EditorAction(EditorActions.RerunTests, "Rerun Tests", () => WhyNotRerunTests() is null,
            RerunLastTests)
        {
            WhyNot = WhyNotRerunTests,
            Words = ["Rerun", "Run tests again"],
        });
        Actions.Add(new EditorAction(EditorActions.RerunFailedTests, "Rerun Failed Tests", () => WhyNotRerunFailedTests() is null,
            () => UnawaitedWork.Observe(RerunFailedTestsAsync()))
        {
            WhyNot = WhyNotRerunFailedTests,
            Words = ["Rerun failed", "Run failed tests again"],
        });
        Actions.Add(new EditorAction(EditorActions.RunAllTests, "Run All Tests", () => WhyNotTests() is null,
            RunAllTestsNow)
        {
            WhyNot = WhyNotTests,
            Words = ["Run all", "All tests"],
        });
        Actions.Add(new EditorAction(EditorActions.StopTests, "Stop Tests", () => WhyNotStopTests() is null,
            StopTestsNow)
        {
            WhyNot = WhyNotStopTests,
            Words = ["Stop test run", "Cancel tests"],
        });
        Actions.Add(new EditorAction(EditorActions.RunTestsUntilFailure, "Run Until Failure", () => WhyNotRunUntilFailure() is null,
            () => UnawaitedWork.Observe(RunTestsUntilFailureAsync()))
        {
            WhyNot = WhyNotRunUntilFailure,
            Words = ["Run repeatedly", "Run until failure", "Repeat tests"],
        });
    }

    private string? WhyNotRerunTests() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning || session.IsTestRunActive ? "A build or run is under way"
        : session.LastTestSelector is null ? "No tests have run yet"
        : null;

    private string? WhyNotRerunFailedTests() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning || session.IsTestRunActive ? "A build or run is under way"
        : session.LastTestCases.Any(test => test.Outcome == TestOutcome.Failed) ? null
        : "No failed tests in the last run";

    private string? WhyNotStopTests() =>
        Session is null && !IsRunUntilFailureActive ? Refusals.NoFolder
        : Session is { } session && (session.IsTestRunActive || IsRunUntilFailureActive) ? null
        : IsRunUntilFailureActive ? null
        : "No test run is under way";

    private string? WhyNotRunUntilFailure() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning || session.IsTestRunActive ? "A build or run is under way"
        : session.LastTestSelector is null && ResolveCaretTarget()?.Selector is null ? "Run a test first, or place the caret in a test"
        : null;

    private void RerunLastTests()
    {
        if (Session?.LastTestSelector is not { } selector)
        {
            return;
        }
        StartTarget(LaunchMode.Run, new TestCaretTarget(selector, null, selector.Module, null));
    }

    /// <summary>Rerun Failed Tests: every method that failed in the last run, as one multi-target selector per module.</summary>
    private async Task RerunFailedTestsAsync()
    {
        if (Session is not { } session || session.Snapshot is not { } snapshot)
        {
            return;
        }
        List<JunitCase> failed = [.. session.LastTestCases.Where(test => test.Outcome == TestOutcome.Failed)];
        if (failed.Count == 0)
        {
            return;
        }
        string FallbackModule() => ActiveTestModule(snapshot)?.Id ?? snapshot.Modules.FirstOrDefault()?.Id ?? string.Empty;
        // One task runs the tests of one source set: each failed test is run of the one it ran of, where the module still has it.
        string SetOf(string module, JunitCase test) =>
            (test.SourceSet ?? session.LastTestSelector?.SourceSet) is { Length: > 0 } ran && JvmTarget.Named(snapshot, module).Module?.SourceSets.Any(set => set.Key.Name == ran) == true ? ran : string.Empty;
        List<IGrouping<(string Module, string Set), JunitCase>> groups =
        [
            .. failed.Select(test => (Case: test, Module: test.Module ?? session.LastTestSelector?.Module ?? FallbackModule()))
                .GroupBy(test => (test.Module, SetOf(test.Module, test.Case)), test => test.Case),
        ];
        if (groups.Count == 1)
        {
            IGrouping<(string Module, string Set), JunitCase> only = groups[0];
            TestTarget[] targets = [.. only
                .GroupBy(test => (test.ClassName, MethodName: test.BaseMethodName))
                .Select(each => new TestTarget(each.Key.ClassName, each.Key.MethodName))];
            TestSelector selector = TestSelector.ForTargets(snapshot.BuildSystem, only.Key.Module, targets) with { SourceSet = only.Key.Set };
            await StartTargetAsync(LaunchMode.Run, new TestCaretTarget(selector, null, only.Key.Module, null));
            return;
        }
        List<JunitCase> combined = [];
        List<string> unreadable = [];
        int exitCode = 0;
        bool wasCancelled = false;
        TestSelector? lastSelector = null;
        foreach (IGrouping<(string Module, string Set), JunitCase> group in groups)
        {
            TestTarget[] targets = [.. group
                .GroupBy(test => (test.ClassName, MethodName: test.BaseMethodName))
                .Select(each => new TestTarget(each.Key.ClassName, each.Key.MethodName))];
            TestSelector selector = TestSelector.ForTargets(snapshot.BuildSystem, group.Key.Module, targets) with { SourceSet = group.Key.Set };
            lastSelector = selector;
            try
            {
                await StartTargetAsync(LaunchMode.Run, new TestCaretTarget(selector, null, group.Key.Module, null));
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
            }
            combined.AddRange(session.LastTestCases);
            unreadable.AddRange(session.LastTestResult?.UnreadableSuites ?? []);
            if (session.LastTestCases.Any(test => test.Outcome == TestOutcome.Failed) && exitCode == 0)
            {
                exitCode = 1;
            }
            if (wasCancelled)
            {
                break;
            }
        }
        if (lastSelector is not null)
        {
            session.PublishCombinedTestResult(new TestRunResult(
                Guid.NewGuid(), session.Root, lastSelector, exitCode, combined, wasCancelled)
            {
                UnreadableSuites = wasCancelled ? [] : unreadable,
            });
        }
    }

    /// <summary>Run All Tests: every test in the workspace (the root build runs each module's tests).</summary>
    private void RunAllTestsNow()
    {
        if (Session?.Snapshot is not { } snapshot)
        {
            return;
        }
        TestSelector selector = TestSelector.ForModule(snapshot.BuildSystem, string.Empty);
        StartTarget(LaunchMode.Run, new TestCaretTarget(selector, null, string.Empty, null));
    }

    private void StopTestsNow()
    {
        runUntilFailureCancel?.Cancel();
        if (Session is { } session)
        {
            UnawaitedWork.Observe(session.CancelAsync());
        }
    }

    /// <summary>Run Until Failure: run the last (or caret's) test selector again and again until a test fails, Stop
    /// Tests is pressed, or the safety cap is reached; the Tests window's header names the pass under way and, at
    /// the end, the pass it failed on.</summary>
    internal async Task RunTestsUntilFailureAsync()
    {
        if (Session is not { } session)
        {
            return;
        }
        TestSelector? selector = session.LastTestSelector ?? ResolveCaretTarget()?.Selector;
        if (selector is null)
        {
            return;
        }
        if (!session.IsTrusted)
        {
            await EnsureTrustedAndRunAsync("run tests repeatedly", "Run Until Failure",
                () => UnawaitedWork.Observe(RunTestsUntilFailureAsync()));
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            BuildTool.Reset();
            BuildTool.AppendError(unsaved);
            return;
        }
        CancellationTokenSource cancel = runUntilFailureCancel = new CancellationTokenSource();
        int cap = Math.Max(1, RunUntilFailureCapForTests);
        TestToolWindow tool = TestsTool;
        try
        {
            ToolDock.ShowBehind(ToolWindowIds.Tests);
            for (int pass = 1; pass <= cap; pass++)
            {
                if (cancel.IsCancellationRequested)
                {
                    tool.ShowRunUntilFailureSummary(pass, failed: false, stopped: true);
                    break;
                }
                tool.ProgressLabel = $"Pass #{pass}…";
                TestRunResult result;
                try
                {
                    result = RunTestOverrideForTests is { } fake
                        ? await fake(selector, cancel.Token)
                        : await session.RunTestsAsync(selector, onProgress: null, cancel.Token);
                }
                catch (OperationCanceledException)
                {
                    tool.ShowRunUntilFailureSummary(pass, failed: false, stopped: true);
                    break;
                }
                if (result.WasCancelled)
                {
                    tool.ShowRunUntilFailureSummary(pass, failed: false, stopped: true);
                    break;
                }
                if (result.Cases.Any(test => test.Outcome == TestOutcome.Failed))
                {
                    tool.ShowRunUntilFailureSummary(pass, failed: true);
                    break;
                }
                if (result.UnreadableSuites.Count > 0)
                {
                    // Some results are missing, so nothing shows that this pass had no failure.
                    tool.ShowRunUntilFailureUnreadable(pass, result.UnreadableSuites.Count);
                    break;
                }
                if (result.Cases.Count == 0)
                {
                    // A run that ran nothing (a compile error above all) is not a pass to loop on.
                    tool.ShowRunUntilFailureNoTests(pass);
                    break;
                }
                if (result.ExitCode != 0)
                {
                    tool.ShowRunUntilFailureExitCode(pass, result.ExitCode);
                    break;
                }
                if (pass == cap)
                {
                    tool.ShowRunUntilFailureSummary(pass, failed: false);
                }
            }
        }
        finally
        {
            tool.ProgressLabel = null;
            if (ReferenceEquals(runUntilFailureCancel, cancel))
            {
                runUntilFailureCancel = null;
            }
            cancel.Dispose();
            UpdateToolbar();
        }
    }

    /// <summary>Click to see difference on an assertEquals failure: the case's expected and actual values in the
    /// same diff view Compare Files opens, titled "Expected" and "Actual".</summary>
    public async Task<DiffWindow?> ShowTestDiffAsync(JunitCase chosen)
    {
        if (chosen.Expected is not { } expected || chosen.Actual is not { } actual)
        {
            return null;
        }
        TextDocument mine = new(actual);
        TextSnapshot text = mine.Snapshot;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(expected, text));
        string path = chosen.SourcePath ?? string.Empty;
        string leftPath = path.Length == 0 ? "Expected" : path;
        string rightPath = path.Length == 0 ? "Actual" : path;
        return ShowDiff(new DiffContent($"{chosen.DisplayName}: Expected and Actual",
            $"test-diff\n{chosen.ClassName}.{chosen.DisplayName}\n{expected}\n{actual}", path, null,
            () => Diffs.ForFile("Actual", diff, mine, null, ("Expected", "Actual"), leftPath, rightPath, null)));
    }

    private void StartMark(RunMark mark, LaunchMode mode)
    {
        if (Session?.Snapshot is not { } snapshot)
        {
            return;
        }
        TestCaretTarget? target = TargetForMark(snapshot, mark);
        StartTarget(mode, target);
    }

    private void StartTarget(LaunchMode mode, TestCaretTarget? target)
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync(VerbOf(mode) + " tests",
                $"{mode} Tests", () => StartTarget(mode, target)));
            return;
        }
        UnawaitedWork.Observe(StartTargetAsync(mode, target));
    }

    private async Task StartTargetAsync(LaunchMode mode, TestCaretTarget? target)
    {
        if (Session is not { } session || session.Snapshot is not { } snapshot || target is null)
        {
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            BuildTool.Reset();
            BuildTool.AppendError(unsaved);
            return;
        }
        if (target.WhyNot is { } alike)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            BuildTool.Reset();
            BuildTool.AppendError(alike);
            return;
        }
        if (target.MainClass is { } mainClass)
        {
            await RunMainTargetAsync(session, snapshot, target, mainClass, mode);
            return;
        }
        if (snapshot.BuildSystem == JvmBuildSystem.Idea)
        {
            StatusText = "IntelliJ projects have no Maven or Gradle JUnit runner";
            return;
        }
        ToolDock.ShowBehind(mode == LaunchMode.Debug ? ToolWindowIds.Debug : ToolWindowIds.Tests);
        if (mode == LaunchMode.Debug)
        {
            await session.DebugTestAsync(target.Selector!);
        }
        else if (mode == LaunchMode.Profile)
        {
            await ProfileOrSayAsync(() => session.ProfileTestsAsync(target.Selector!));
        }
        else
        {
            await session.RunTestsAsync(target.Selector!);
        }
    }

    /// <summary>The module a target was chosen in, as the project has it now, or why it has not: never another that has a class of the name.</summary>
    internal static (JvmModule? Module, string? WhyNot) ModuleOf(WorkspaceSnapshot snapshot, TestCaretTarget target) =>
        target.ModuleId.Length > 0 ? JvmTarget.Named(snapshot, target.ModuleId) : (null, $"No module holds {target.MainClass}.");

    /// <summary>Runs (or debugs, or profiles) a <c>main</c> target: the saved configuration for its class, else one made for it
    /// named as IntelliJ names it (the class's own name) and saved.</summary>
    private async Task RunMainTargetAsync(ProjectSession session, WorkspaceSnapshot snapshot, TestCaretTarget target, string mainClass, LaunchMode mode)
    {
        (JvmModule? module, string? whyNot) = ModuleOf(snapshot, target);
        if (module is null)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            BuildTool.Reset();
            BuildTool.AppendError(whyNot!);
            return;
        }
        JvmLaunchConfiguration configuration = await MainConfigurationAsync(session, snapshot, module, mainClass, target.SourceSet);
        await ShellReady.Landed;
        if (Session != session)
        {
            return;
        }
        if (!LaunchJdkReady(session, configuration, out string? refused))
        {
            if (refused is not null)
            {
                ToolDock.ShowBehind(ToolWindowIds.Build);
                BuildTool.Reset();
                BuildTool.AppendError(refused);
            }
            return;
        }
        lastLaunch = mode;
        if (mode == LaunchMode.Debug)
        {
            ToolDock.ShowBehind(ToolWindowIds.Debug);
            DebugTool.Console.Reset();
            await session.DebugAsync(configuration);
        }
        else
        {
            await RunLaunchAsync(session, configuration, mode);
        }
    }

    private static async Task<JvmLaunchConfiguration> MainConfigurationAsync(ProjectSession session, WorkspaceSnapshot snapshot, JvmModule module, string mainClass, string sourceSet)
    {
        JvmLaunchConfiguration created = new()
        {
            Name = TestSimpleName(mainClass),
            Module = module.Id,
            MainClass = mainClass,
            SourceSet = sourceSet,
            WorkingDirectory = module.Root,
        };
        if (JvmTarget.Saved(await session.Launches.ListAsync(), snapshot, created) is { } found)
        {
            return found;
        }
        await session.Launches.SaveAsync(created);
        return created;
    }
}
