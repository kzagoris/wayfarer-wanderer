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

    /// <summary>The build the module is of, where that was stated: one of several in the opened folder.</summary>
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>Why nothing of the file or module it was begun from can be run (<see cref="JvmFileOwners.WhyNotRun"/>); null where it can.</summary>
    public string? WhyNot { get; init; }
}

public sealed partial class EditorWindow
{
    /// <summary>The gutter run marks beside the breakpoints of the split worked in: beside each test method, test class and <c>main</c> of the
    /// shown file, coloured as each last ran.</summary>
    public RunMarkColumn RunMarks => splits.Active.RunMarks;

    /// <summary>The run-mark menu last opened, kept for a test to read; null once it closes.</summary>
    internal ContextMenu? RunMarkMenu { get; private set; }

    /// <summary>Where the tests asked for were found in the sources, in the snapshot they were found in, against the file's stamp.</summary>
    private readonly Dictionary<(JvmOwnerKey? Owner, string Module, string SourceSet, string ClassName, string MethodName), (WorkspaceSnapshot? Of, string Path, int Line, DateTime Written)> resolvedTestCases = [];

    private CancellationTokenSource? sourceOfTest;

    /// <summary>Shows where a test of the results is declared: at once where its report says, else where the sources do, once they were looked through. A later
    /// choice, another folder or a newer model ends the look, and one who went elsewhere in the editor meanwhile stays there.</summary>
    internal async Task GoToTestCaseAsync(JunitCase chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        sourceOfTest?.Cancel();
        if (chosen.SourcePath is { Length: > 0 } reported && File.Exists(reported))
        {
            NavigateTo(reported, new TextPosition(Math.Max(0, (chosen.Line ?? 1) - 1), 0));
            return;
        }
        (string? Path, TextPosition Caret) before = (SourcePath, Editor.CaretPosition);
        using CancellationTokenSource mine = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        sourceOfTest = mine;
        try
        {
            if (await ResolveTestCaseSourceAsync(chosen, mine.Token) is { } found && !mine.IsCancellationRequested && before == (SourcePath, Editor.CaretPosition))
            {
                NavigateTo(found.Path, new TextPosition(Math.Max(0, found.Line - 1), 0));
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
        }
        finally
        {
            if (sourceOfTest == mine)
            {
                sourceOfTest = null;
            }
        }
    }

    /// <summary>Where a test case lives whose report carried no usable path: the method of its class (else its class's declaration) in the
    /// sources of the module and set it ran of, looked for off the window's thread. Null when none declares it, and where the folder or its model is another by the time it is found.</summary>
    internal async Task<(string Path, int Line)?> ResolveTestCaseSourceAsync(JunitCase chosen, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        UiThread.Check();
        if (Session is not { } session)
        {
            return null;
        }
        WorkspaceSnapshot? snapshot = ModelOf(session, chosen.Owner);
        string root = snapshot?.Root ?? session.Root;
        Func<string, string?> open = OpenSourcesNow();
        var key = (chosen.Owner, chosen.Module ?? string.Empty, chosen.SourceSet ?? string.Empty, chosen.ClassName.Replace('$', '.'), chosen.BaseMethodName);
        (string Path, int Line)? kept = resolvedTestCases.TryGetValue(key, out var had) && ReferenceEquals(had.Of, snapshot) ? (had.Path, had.Line) : null;
        (string Path, int Line, DateTime Written)? found = snapshot is null ? await Task.Run(Look, cancel) : await SourceScan.RunAsync(snapshot, Look, cancel);
        cancel.ThrowIfCancellationRequested();
        if (Session != session || !ReferenceEquals(ModelOf(session, chosen.Owner), snapshot))
        {
            return null;
        }
        if (found is not { } at)
        {
            resolvedTestCases.Remove(key);
            return null;
        }
        // What was found in a model that is gone keeps it in memory no longer.
        if (resolvedTestCases.Any(one => !ReferenceEquals(one.Value.Of, snapshot) && !ReferenceEquals(one.Value.Of, ModelOf(session, one.Key.Owner))))
        {
            resolvedTestCases.Clear();
        }
        resolvedTestCases[key] = (snapshot, at.Path, at.Line, at.Written);
        return (at.Path, at.Line);

        (string, int, DateTime)? Look()
        {
            if (kept is { } before && File.Exists(before.Path) && File.GetLastWriteTimeUtc(before.Path) == had.Written && open(before.Path) is null)
            {
                return (before.Path, before.Line, had.Written);
            }
            return SourceScan.SourceOf(snapshot, root, chosen, open, cancel) is { } source ? (source.Path, source.Line, File.GetLastWriteTimeUtc(source.Path)) : null;
        }
    }

    /// <summary>The texts of the open sources as they stand, by canonical path, for a look off the window's thread.</summary>
    private Func<string, string?> OpenSourcesNow()
    {
        UiThread.Check();
        Dictionary<string, TextSnapshot> open = new(PathNames.Comparer);
        foreach ((string path, OpenDocument document) in documents)
        {
            if (document.HoldsText && (Language(path) is not null || SourceScan.IsKotlin(path)))
            {
                open[path] = document.Document.Snapshot;
                open[PathNames.Canonical(path)] = document.Document.Snapshot;
            }
        }
        return path => open.GetValueOrDefault(path)?.ToString();
    }

    /// <summary>What a group's run marks are read from: its file's path, text and module.</summary>
    private (string? Path, string? Text, string ModuleId) ShownForRunMarks(EditorGroup group) =>
        group.Editor.IsVisible && PathIn(group) is { } path
            ? (path, group.Editor.Document.Snapshot.ToString(), OwnersOf(path)?.Module?.Id ?? string.Empty)
            : (null, null, string.Empty);

    /// <summary>Outcome of a mark in the session's latest runs, of the module and set its file is in: a method's own, a class's aggregated, a main's
    /// none.</summary>
    internal TestOutcome? OutcomeOfRunMark(RunMark mark)
    {
        if (Session is not { } session)
        {
            return null;
        }
        JvmFileOwners? owners = OwnersOf(mark.Path);
        if (owners is null && session.Linked.HasLinks)
        {
            // Of no build that is known, so no build's result is its.
            return null;
        }
        JvmOwnerKey? build = BuildOf(mark.Path).Build?.Owner;
        // Results name a module by its id: of a file of one of two modules of an id none is known. Of a file that several sets have, the first of them it ran in.
        bool Known(JvmModule module) => owners.Snapshot.Only(module.Id) is not null;
        return owners is not { All.Count: > 0 } ? owners?.Module is { } around && !Known(around) ? null : Of(owners?.Module?.Id, null)
            : owners.All.Where(owner => Known(owner.Module)).Select(owner => Of(owner.Module.Id, owner.Set.Key.Name)).FirstOrDefault(outcome => outcome is not null);

        TestOutcome? Of(string? module, string? set) => mark.Kind switch
        {
            RunMarkKind.TestMethod => session.TestOutcomeFor(mark.ClassName, mark.MethodName ?? string.Empty, module, set, build),
            RunMarkKind.TestClass => session.TestOutcomeForClass(mark.ClassName, module, set, build),
            _ => null,
        };
    }

    /// <summary>The file shown changed: scan its run marks now, and rescan after each typing pause in it.</summary>
    private void RunMarksFollowFile() => RunMarks.Follow(Editor.IsVisible && SourcePath is not null ? Editor.Document : null);

    private void ShowRunMarkMenu(CodeEditor editor, RunMarkColumn column, RunMark mark, Point at)
    {
        if (mark.Kind == RunMarkKind.Request)
        {
            OpenRunMarkMenu(new ContextMenu { Items = { HttpMarkItem(mark) } }, editor, column, mark, at);
            return;
        }
        ContextMenu menu = new();
        MenuItem run = new() { Header = $"Run '{mark.Label}'" };
        run.Click += (_, _) => StartMark(mark, LaunchMode.Run);
        MenuItem debug = new() { Header = $"Debug '{mark.Label}'" };
        debug.Click += (_, _) => StartMark(mark, LaunchMode.Debug);
        MenuItem profile = new() { Header = $"Profile '{mark.Label}'" };
        profile.Click += (_, _) => StartMark(mark, LaunchMode.Profile);
        (SelectedBuild? of, string? whyNoBuild) = BuildOf(mark.Path);
        if ((WhyNotProfile() ?? whyNoBuild?.TrimEnd('.') ?? (of is not null ? WhyNotProfileTarget(of.Snapshot, Stating(of, TargetForMark(of.Snapshot, mark))) : null)) is { } refused)
        {
            profile.IsEnabled = false;
            ToolTip.SetTip(profile, refused);
            ToolTip.SetShowOnDisabled(profile, true);
        }
        menu.Items.Add(run);
        menu.Items.Add(debug);
        menu.Items.Add(profile);
        if (mark.Kind != RunMarkKind.Main)
        {
            MenuItem cover = new() { Header = $"Run '{mark.Label}' with Coverage" };
            cover.Click += (_, _) => StartMark(mark, LaunchMode.Coverage);
            if ((whyNoBuild?.TrimEnd('.') ?? (of is not null && Stating(of, TargetForMark(of.Snapshot, mark)) is { } target ? WhyNotCoverageOf(target) : null)) is { } unmeasured)
            {
                cover.IsEnabled = false;
                ToolTip.SetTip(cover, unmeasured);
                ToolTip.SetShowOnDisabled(cover, true);
            }
            menu.Items.Add(cover);
        }
        OpenRunMarkMenu(menu, editor, column, mark, at);
    }

    /// <summary>A run mark's menu opened under it, the mark kept highlighted until it closes.</summary>
    private void OpenRunMarkMenu(ContextMenu menu, CodeEditor editor, RunMarkColumn column, RunMark mark, Point at)
    {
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
    /// its <c>main</c>; otherwise the active module's tests. It reads no disk, for what is asked again and again (a title, a reason): what an
    /// Explorer row holds that only its files say is what was found when last looked, and is looked for meanwhile. What is about to run is
    /// asked for with <see cref="ResolveCaretTargetAsync"/>.</summary>
    internal TestCaretTarget? ResolveCaretTarget()
    {
        if (Session is null)
        {
            return null;
        }
        if (ExplorerHasKeys() && Explorer.Selected?.Path is { } chosen)
        {
            return TargetIn(chosen, snapshot => KnownTargetForPath(snapshot, chosen, Explorer.Selected.Kind == Shell.Explorer.NodeKind.Folder));
        }
        if (SourcePath is { } path && Path.GetExtension(path).ToLowerInvariant() is ".java" or ".kt" or ".kts")
        {
            RunMarks.Rescan();
            if (RunMarks.AtCaret(Editor.CaretPosition.Line) is { } mark)
            {
                return TargetIn(path, snapshot => TargetForMark(snapshot, mark));
            }
        }
        return ActiveTests();
    }

    /// <summary>As <see cref="ResolveCaretTarget"/>, with the files an Explorer row holds read now, off the window's thread. A model that is another by then
    /// gives none: nothing is run of what was found in the one before.</summary>
    /// <exception cref="OperationCanceledException">It was cancelled, or the folder is another.</exception>
    internal async Task<TestCaretTarget?> ResolveCaretTargetAsync(CancellationToken cancel)
    {
        UiThread.Check();
        if (Session is not { } session || !ExplorerHasKeys() || Explorer.Selected?.Path is not { } chosen || BuildOf(chosen).Build is not { } of)
        {
            return ResolveCaretTarget();
        }
        bool folder = Explorer.Selected.Kind == Shell.Explorer.NodeKind.Folder;
        TestCaretTarget? target = Stating(of, await LookForTargetAsync(of.Snapshot, chosen, folder, cancel));
        cancel.ThrowIfCancellationRequested();
        if (Session != session)
        {
            throw new OperationCanceledException("The folder is another now.");
        }
        return ReferenceEquals(BuildOf(chosen).Build?.Snapshot, of.Snapshot) ? target
            : CannotRun($"The project changed while {Path.GetFileName(chosen)} was looked at. Run it again.");
    }

    /// <summary>All the tests of a module; nothing, with why, where it has none: no other's stand in.</summary>
    private static TestCaretTarget OfModule(WorkspaceSnapshot snapshot, JvmModule module) =>
        HasTests(module) ? new(new TestSelector(snapshot.BuildSystem, module.Id, string.Empty), null, module.Id, null) : CannotRun($"Module '{module.Name}' has no tests.");

    /// <summary>What cannot be run, and why: it names nothing that could be run in its place.</summary>
    private static TestCaretTarget CannotRun(string whyNot, string? label = null) => new(null, null, string.Empty, label) { WhyNot = whyNot };

    private static TestCaretTarget InNoModule(string path) => CannotRun($"{Path.GetFileName(path)} is in no module of this project.");

    private bool ExplorerHasKeys()
    {
        if (FocusManager?.GetFocusedElement() is not Visual focused)
        {
            return false;
        }
        return ReferenceEquals(focused, Explorer) || focused.GetVisualAncestors().Contains(Explorer);
    }

    /// <summary>The tests a run with nothing chosen is of: the open file's module's, which may have none, and with no file open those of the first module that
    /// has any, of the opened folder's own build before the one linked build that has one. A file of no module has none.</summary>
    internal TestCaretTarget? ActiveTests()
    {
        if (SourcePath is { } path)
        {
            return TargetIn(path, snapshot => snapshot.Modules.Count == 0 ? null : JvmFileOwners.Of(snapshot, path).Module is { } own ? OfModule(snapshot, own) : InNoModule(path));
        }
        IReadOnlyList<SelectedBuild> builds = Session!.Linked.Builds;
        SelectedBuild[] having = [.. builds.Where(build => build.Snapshot.Modules.Any(HasTests))];
        if (having is [{ IsLink: true }, _, ..])
        {
            return CannotRun($"Several builds have tests: {string.Join(", ", having.Select(build => build.Called))}. Open a file of the one that is meant.");
        }
        return (builds.FirstOrDefault(build => build.Snapshot.Modules.Any(HasTests)) ?? builds.FirstOrDefault(build => build.Snapshot.Modules.Count > 0)) is { Snapshot: { } its } of
            ? Stating(of, OfModule(its, its.Modules.FirstOrDefault(HasTests) ?? its.Modules[0])) : null;
    }

    /// <summary>Whether a module has a set of tests with code, whatever it is called.</summary>
    internal static bool HasTests(JvmModule module) =>
        module.SourceSets.Any(set => set.IsTest && set.Roots.Any(root => root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources)));

    private static TestCaretTarget TargetForMark(WorkspaceSnapshot snapshot, RunMark mark) => TargetForMark(snapshot, mark.Kind, mark.ClassName, mark.MethodName, mark.Path);

    /// <param name="path">The file the class is in, of whose module and source set it is run. One of which nothing is run
    /// (<see cref="JvmFileOwners.WhyNotRun"/>) gives a target that names nothing but why.</param>
    private static TestCaretTarget TargetForMark(WorkspaceSnapshot snapshot, RunMarkKind kind, string className, string? methodName, string path)
    {
        JvmFileOwners owners = JvmFileOwners.Of(snapshot, path);
        string label = kind switch
        {
            RunMarkKind.TestMethod => $"{TestSimpleName(className)}.{methodName}()",
            RunMarkKind.Main => $"{TestSimpleName(className)}.main()",
            _ => TestSimpleName(className),
        };
        if (owners.WhyNotRun is { } whyNot || owners.First is not { } owner)
        {
            return CannotRun(owners.WhyNotRun ?? $"{Path.GetFileName(path)} is in no module of this project.", label);
        }
        string id = owner.Module.Id, set = owner.Set?.Key.Name ?? string.Empty;
        return kind == RunMarkKind.Main ? new TestCaretTarget(null, className, id, label) { SourceSet = set }
            : new TestCaretTarget(new TestSelector(snapshot.BuildSystem, id, className, kind == RunMarkKind.TestMethod ? methodName : null) { SourceSet = set }, null, id, label);
    }

    internal static string TestSimpleName(string className)
    {
        string afterPackage = className[(className.LastIndexOf('.') + 1)..];
        int nested = afterPackage.LastIndexOf('$');
        return nested >= 0 ? afterPackage[(nested + 1)..] : afterPackage;
    }

    /// <summary>What the Explorer's row was found to run when its files were last read, in the snapshot it was found in; a null target while they are
    /// being read.</summary>
    private (string Path, WorkspaceSnapshot Of, TestCaretTarget? Target)? explorerTarget;

    /// <summary>What a chosen Explorer path runs as far as that is known without reading it: of an open file, its text; of a row that was looked at, what was
    /// found. Of any other the module's tests stand in, and it is looked at meanwhile.</summary>
    private TestCaretTarget? KnownTargetForPath(WorkspaceSnapshot snapshot, string path, bool folder)
    {
        (TestCaretTarget target, bool certain) = TargetForPath(snapshot, path, folder, text => FindOpenDocument(text)?.Snapshot.ToString(), disk: false, CancellationToken.None);
        if (certain)
        {
            return target;
        }
        if (explorerTarget is not { } kept || !ReferenceEquals(kept.Of, snapshot) || !PathNames.Same(kept.Path, path))
        {
            explorerTarget = kept = (path, snapshot, null);
            UnawaitedWork.Observe(KeepAsync(semanticLifetime.Token));
        }
        return kept.Target ?? target;

        async Task KeepAsync(CancellationToken lifetime)
        {
            try
            {
                TestCaretTarget? found = await LookForTargetAsync(snapshot, path, folder, lifetime);
                if (!lifetime.IsCancellationRequested && explorerTarget is { } asked && ReferenceEquals(asked.Of, snapshot) && asked.Path == path)
                {
                    explorerTarget = (path, snapshot, found);
                    UpdateToolbar();
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
        }
    }

    private Task<TestCaretTarget?> LookForTargetAsync(WorkspaceSnapshot snapshot, string path, bool folder, CancellationToken cancel)
    {
        Func<string, string?> open = OpenSourcesNow();
        return SourceScan.RunAsync<TestCaretTarget?>(snapshot, () => TargetForPath(snapshot, path, folder, open, disk: true, cancel).Target, cancel);
    }

    /// <summary>What a chosen Explorer path runs: a file's test class (else its <c>main</c>), a package folder's tests,
    /// a main-source folder's first <c>main</c>, or a module's tests; and whether that is certain, as it is not where only a file that is not open says it and
    /// <paramref name="disk"/> may not be read.</summary>
    private static (TestCaretTarget Target, bool Certain) TargetForPath(WorkspaceSnapshot snapshot, string path, bool folder, Func<string, string?> open, bool disk, CancellationToken cancel)
    {
        JvmFileOwners owners = JvmFileOwners.Of(snapshot, path);
        if (owners.Module is not { } module)
        {
            // The project's own folder is all of its modules': the one row that means every test there is.
            return (PathNames.Same(path, snapshot.Root) ? new TestCaretTarget(TestSelector.ForModule(snapshot.BuildSystem, string.Empty), null, string.Empty, null) : InNoModule(path), true);
        }
        if (folder)
        {
            if (owners.Around is { } around && PathNames.Same(path, around.Root))
            {
                return (OfModule(snapshot, around), true);
            }
            if (owners.RootOf((_, _) => true) is not { Kind: { } kind } root)
            {
                return (OfModule(snapshot, module), true);
            }
            module = root.Module;
            if (root.Set.IsTest && kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources))
            {
                TestSelector tests = root.Package.Length == 0 ? new TestSelector(snapshot.BuildSystem, module.Id, string.Empty) : TestSelector.ForPackage(snapshot.BuildSystem, module.Id, root.Package);
                // The usual set's are the usual task's; another set's are its own.
                return (new TestCaretTarget(root.Set is { Key.Name: not "test" } set ? tests with { SourceSet = set.Key.Name } : tests, null, module.Id, null), true);
            }
            return !disk ? (OfModule(snapshot, module), false)
                : (SourceScan.MainUnder(snapshot, path, open, cancel) is { } main ? TargetForMark(snapshot, RunMarkKind.Main, main.Main.ClassName, null, main.Path) : OfModule(snapshot, module), true);
        }
        if (Language(path) is not null || SourceScan.IsKotlin(path))
        {
            if ((open(path) ?? (disk ? SourceScan.Read(path) : null)) is not { } text)
            {
                return (OfModule(snapshot, module), disk);
            }
            bool kotlin = SourceScan.IsKotlin(path);
            if (JunitTestDiscovery.ScanClasses(module.Id, path, text, kotlin).FirstOrDefault() is { } cls)
            {
                return (TargetForMark(snapshot, RunMarkKind.TestClass, cls.ClassName, null, path), true);
            }
            if (JunitTestDiscovery.ScanMains(module.Id, path, text, kotlin).FirstOrDefault() is { } main)
            {
                return (TargetForMark(snapshot, RunMarkKind.Main, main.ClassName, null, path), true);
            }
        }
        return (OfModule(snapshot, module), true);
    }

    private CancellationTokenSource? resolvingTarget;

    /// <summary>Starts what the caret or the Explorer's chosen row is in, once it is known; asked again meanwhile, the last asked for alone.</summary>
    private void StartCaretTarget(LaunchMode mode)
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync(VerbOf(mode) + " tests", TestsTitleOf(mode), () => StartCaretTarget(mode)));
            return;
        }
        UnawaitedWork.Observe(StartAsync());

        async Task StartAsync()
        {
            resolvingTarget?.Cancel();
            using CancellationTokenSource mine = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
            resolvingTarget = mine;
            TestCaretTarget? target;
            try
            {
                target = await ResolveCaretTargetAsync(mine.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (resolvingTarget == mine)
                {
                    resolvingTarget = null;
                }
            }
            await StartTargetAsync(mode, target);
        }
    }

    private string RunTestsTitleNow(bool debug) =>
        ResolveCaretTarget()?.Label is { } label ? $"{(debug ? "Debug" : "Run")} '{label}'" : debug ? "Debug Tests" : "Run Tests";

    private string? WhyNotTests() => WhyNotTestsNow() ?? (((ExplorerHasKeys() ? Explorer.Selected?.Path : null) ?? SourcePath) is { } path ? BuildOf(path).WhyNot : null);

    private string? WhyNotAllTests() => WhyNotTestsNow() ?? ProjectBuild().WhyNot;

    private string? WhyNotTestsNow() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning ? "A build or run is under way"
        : WhyNoBuilds(session);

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
        Actions.Add(new EditorAction(EditorActions.RunAllTests, "Run All Tests", () => WhyNotAllTests() is null,
            RunAllTestsNow)
        {
            WhyNot = WhyNotAllTests,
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
        : session.LastTestSelector is not { } last ? "No tests have run yet"
        : session.Linked.Selected(WorkSelection.Of(last)).WhyNot;

    private string? WhyNotRerunFailedTests() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning || session.IsTestRunActive ? "A build or run is under way"
        : session.LastTestCases.Any(test => test.Outcome == TestOutcome.Failed) ? WhyNoneRunsAgain(session)
        : "No failed tests in the last run";

    /// <summary>Why none of the failed tests can be run again; null where the build of one of them can. What of the others cannot is told as they are run.</summary>
    private static string? WhyNoneRunsAgain(ProjectSession session)
    {
        string? first = null;
        foreach ((JvmOwnerKey? owner, string? module) in session.LastTestCases.Where(test => test.Outcome == TestOutcome.Failed).Select(test => (test.Owner, test.Module)).Distinct())
        {
            if (owner is null || session.Linked.Selected(WorkSelection.OfModule(owner, module ?? string.Empty)).WhyNot is not { } whyNot) return null;
            first ??= whyNot;
        }
        return first;
    }

    private string? WhyNotStopTests() =>
        Session is null && !IsRunUntilFailureActive ? Refusals.NoFolder
        : Session is { } session && (session.IsTestRunActive || IsRunUntilFailureActive) ? null
        : IsRunUntilFailureActive ? null
        : "No test run is under way";

    private string? WhyNotRunUntilFailure() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning || session.IsTestRunActive ? "A build or run is under way"
        : WhyNoBuilds(session) is { } none ? none
        : session.LastTestSelector is null && ResolveCaretTarget() is var target && target?.Selector is null
            ? target?.WhyNot?.TrimEnd('.') ?? "Run a test first, or place the caret in a test"
        : null;

    private void RerunLastTests()
    {
        if (Session?.LastTestSelector is not { } selector)
        {
            return;
        }
        StartTarget(LaunchMode.Run, new TestCaretTarget(selector, null, selector.Module, null) { Owner = selector.Owner });
    }

    /// <summary>Rerun Failed Tests: every method that failed in the last run, as one multi-target selector per module.</summary>
    private async Task RerunFailedTestsAsync()
    {
        if (Session is not { } session || session.Linked.Builds is not [var any, ..])
        {
            return;
        }
        // The opened folder's own, for what states no build; in a folder without one what ran states its own.
        WorkspaceSnapshot snapshot = session.Snapshot ?? any.Snapshot;
        List<JunitCase> failed = [.. session.LastTestCases.Where(test => test.Outcome == TestOutcome.Failed)];
        if (failed.Count == 0)
        {
            return;
        }
        // One task runs the tests of one source set: each failed test is run of the module and set it ran of. What is gone is said to be, and what is not known of
        // a result is refused, unless there is only the one module.
        string ModuleOf(JunitCase test) => test.Module is { Length: > 0 } ran ? ran : session.LastTestSelector?.Module is { Length: > 0 } asked ? asked
            : SelectionOwners.OfLink(session.Linked, OwnerOf(test)) is null && snapshot.Modules is [var only] ? only.Id : string.Empty;
        // A test of a linked build is run again of that build, by its own model and build system.
        JvmOwnerKey? OwnerOf(JunitCase test) => test.Owner ?? session.LastTestSelector?.Owner;
        string SetOf(string module, JunitCase test) => (test.SourceSet ?? session.LastTestSelector?.SourceSet) is var ran && SelectionOwners.OfLink(session.Linked, OwnerOf(test)) is { } link
            ? SelectionOwners.SetRan(session.Linked, link, module, ran) ?? string.Empty : JvmTarget.SetRan(JvmTarget.Named(snapshot, module).Module, ran) ?? string.Empty;
        List<IGrouping<(JvmOwnerKey? Owner, string Module, string Set), JunitCase>> groups =
        [
            .. failed.Select(test => (Case: test, Module: ModuleOf(test)))
                .GroupBy(test => (OwnerOf(test.Case), test.Module, SetOf(test.Module, test.Case)), test => test.Case),
        ];
        if (groups.Count == 1)
        {
            IGrouping<(JvmOwnerKey? Owner, string Module, string Set), JunitCase> only = groups[0];
            TestTarget[] targets = [.. only
                .GroupBy(test => (test.ClassName, MethodName: test.BaseMethodName))
                .Select(each => new TestTarget(each.Key.ClassName, each.Key.MethodName))];
            TestSelector selector = TestSelector.ForTargets(only.Key.Owner?.System ?? snapshot.BuildSystem, only.Key.Module, targets) with { SourceSet = only.Key.Set, Owner = only.Key.Owner };
            await StartTargetAsync(LaunchMode.Run, new TestCaretTarget(selector, null, only.Key.Module, null) { Owner = only.Key.Owner });
            return;
        }
        List<JunitCase> combined = [];
        List<string> unreadable = [];
        int exitCode = 0;
        bool wasCancelled = false;
        TestSelector? lastSelector = null;
        foreach (IGrouping<(JvmOwnerKey? Owner, string Module, string Set), JunitCase> group in groups)
        {
            TestTarget[] targets = [.. group
                .GroupBy(test => (test.ClassName, MethodName: test.BaseMethodName))
                .Select(each => new TestTarget(each.Key.ClassName, each.Key.MethodName))];
            TestSelector selector = TestSelector.ForTargets(group.Key.Owner?.System ?? snapshot.BuildSystem, group.Key.Module, targets) with { SourceSet = group.Key.Set, Owner = group.Key.Owner };
            lastSelector = selector;
            try
            {
                await StartTargetAsync(LaunchMode.Run, new TestCaretTarget(selector, null, group.Key.Module, null) { Owner = group.Key.Owner });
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
        (SelectedBuild? of, string? whyNot) = ProjectBuild();
        if (of is not null)
        {
            StartTarget(LaunchMode.Run, Stating(of, new TestCaretTarget(TestSelector.ForModule(of.Snapshot.BuildSystem, string.Empty), null, string.Empty, null)));
        }
        else if (whyNot is not null)
        {
            SayWhyNotRun(whyNot);
        }
    }

    private void StopTestsNow()
    {
        runUntilFailureCancel?.Cancel();
        if (Session is { } session)
        {
            // The copies of a program that run beside no test run on.
            UnawaitedWork.Observe(session.CancelCommandAsync("Stop was pressed"));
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
        TestSelector? selector = session.LastTestSelector;
        if (selector is null)
        {
            try
            {
                TestCaretTarget? target = await ResolveCaretTargetAsync(semanticLifetime.Token);
                if (target?.WhyNot is { } whyNot)
                {
                    SayWhyNotRun(whyNot);
                    return;
                }
                selector = target?.Selector;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        if (Session != session || IsRunUntilFailureActive || selector is null)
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
            () => Diffs.ForFile("Actual", diff, mine, null, ("Expected", "Actual"), leftPath, rightPath)));
    }

    private void StartMark(RunMark mark, LaunchMode mode)
    {
        StartTarget(mode, TargetIn(mark.Path, snapshot => TargetForMark(snapshot, mark)));
    }

    private void StartTarget(LaunchMode mode, TestCaretTarget? target)
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync(VerbOf(mode) + " tests",
                TestsTitleOf(mode), () => StartTarget(mode, target)));
            return;
        }
        UnawaitedWork.Observe(StartTargetAsync(mode, target));
    }

    /// <summary>What running tests in a mode is called where trust is asked for it.</summary>
    private static string TestsTitleOf(LaunchMode mode) => mode == LaunchMode.Coverage ? "Run Tests with Coverage" : $"{mode} Tests";

    private void SayWhyNotRun(string whyNot)
    {
        ToolDock.ShowBehind(ToolWindowIds.Build);
        BuildTool.Reset();
        BuildTool.AppendError(whyNot);
    }

    private async Task StartTargetAsync(LaunchMode mode, TestCaretTarget? target)
    {
        if (Session is not { } session || target is null || session.Linked.Builds.Count == 0 && target.Owner is null)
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
        if (target.WhyNot is { } whyNot)
        {
            SayWhyNotRun(whyNot);
            return;
        }
        if (mode == LaunchMode.Coverage && WhyNotCoverageOf(target) is { } unmeasured)
        {
            SayWhyNotRun(unmeasured + ".");
            return;
        }
        if (target.MainClass is { } mainClass)
        {
            await RunMainTargetAsync(session, target, mainClass, mode);
            return;
        }
        if ((target.Owner?.System ?? session.Snapshot?.BuildSystem) == JvmBuildSystem.Idea)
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
        else if (mode == LaunchMode.Coverage)
        {
            await session.RunTestsWithCoverageAsync(target.Selector!);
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
    private async Task RunMainTargetAsync(ProjectSession session, TestCaretTarget target, string mainClass, LaunchMode mode)
    {
        // The build as it is by now: what was chosen of it is started of no other.
        (SelectedBuild? of, string? whyNot) = target.Owner is null ? (session.Linked.Builds.FirstOrDefault(build => !build.IsLink), null) : session.Linked.Selected(WorkSelection.OfModule(target.Owner, target.ModuleId));
        JvmModule? module = null;
        if (of is not null) (module, whyNot) = ModuleOf(of.Snapshot, target);
        if (of is null || module is null)
        {
            SayWhyNotRun(whyNot ?? $"No build here has {mainClass}.");
            return;
        }
        WorkspaceSnapshot snapshot = of.Snapshot;
        JvmLaunchConfiguration configuration = await MainConfigurationAsync(session, snapshot, module, mainClass, target.SourceSet, target.Owner);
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
            MainDebugPage().Console.Reset();
            lastOfBuild = configuration.Owner is null ? null : configuration;
            await session.DebugAsync(configuration);
        }
        else
        {
            await RunLaunchAsync(session, configuration, mode);
        }
    }

    private static async Task<JvmLaunchConfiguration> MainConfigurationAsync(ProjectSession session, WorkspaceSnapshot snapshot, JvmModule module, string mainClass, string sourceSet, JvmOwnerKey? owner)
    {
        JvmLaunchConfiguration created = new()
        {
            Name = TestSimpleName(mainClass),
            Module = module.Id,
            MainClass = mainClass,
            SourceSet = sourceSet,
            Owner = owner,
            WorkingDirectory = module.Root,
        };
        if (JvmTarget.Saved(await session.Launches.ListAsync(), snapshot, created, session.Linked) is { } found)
        {
            return found;
        }
        await session.Launches.SaveAsync(created);
        return created;
    }
}
