using Avalonia;
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Coverage;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.App;

/// <summary>Run Tests with Coverage: the tests run as Run Tests runs them, then the lines they ran are marked beside the line numbers
/// and summed in the Coverage window.</summary>
public sealed partial class EditorWindow
{
    private CoverageView? coverageMade;

    /// <summary>The marks of each open file the coverage shown has: null for one that is not as the tests ran it.</summary>
    private readonly Dictionary<TextDocument, CoverageMarks?> coverageMarks = [];

    public CoverageView CoverageWindow => (CoverageView)ToolDock[ToolWindowIds.Coverage].Content;

    private void AddCoverage()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Coverage, "Coverage", IconKeys.Coverage, MakeCoverage, ToolAnchor.BottomLeft)
        {
            Action = AppActions.ShowCoverage,
            ActionTitle = "Coverage Tool Window",
            ExpandAll = () => CoverageWindow.Tree.ExpandAll(),
            CollapseAll = () => CoverageWindow.Tree.CollapseAll(),
            TreeShown = () => coverageMade is { HasTree: true },
        });
        Closed += (_, _) => ForgetCoverageMarks();
    }

    private void AddCoverageActions()
    {
        Actions.Add(new EditorAction(AppActions.RunTestsWithCoverage, "Run Tests with Coverage", () => WhyNotCoverage() is null, () => StartCaretTarget(LaunchMode.Coverage))
        {
            WhyNot = WhyNotCoverage,
            TitleNow = () => ResolveCaretTarget() is { Selector: not null, Label: { } label } ? $"Run '{label}' with Coverage" : "Run Tests with Coverage",
            Words = ["Code Coverage", "JaCoCo", "Cover"],
        });
        Actions.Add(new EditorAction(AppActions.HideCoverage, "Hide Coverage", () => Session?.Coverage is not null, () => Session?.HideCoverage())
        {
            WhyNot = () => Session?.Coverage is null ? "No coverage is shown" : null,
            Words = ["Code Coverage"],
        });
    }

    private string? WhyNotCoverage() => WhyNotTests() ?? (ResolveCaretTarget() is { } target ? WhyNotCoverageOf(target) : null);

    /// <summary>Why a target cannot be run with coverage: it is a program, or its tests are not started by its build.</summary>
    private string? WhyNotCoverageOf(TestCaretTarget target) =>
        target.WhyNot is { } whyNot ? whyNot.TrimEnd('.')
        : target.Selector is not { } selector ? "Coverage is recorded of tests: place the caret in a test, not in a main method"
        : ModelOf(Session!, target.Owner) is { } snapshot ? JvmCoverage.WhyNot(snapshot, selector) : null;

    private Control MakeCoverage()
    {
        CoverageView view = new();
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        view.OpenRequested += (_, at) => OpenCovered(at.Path, at.Line);
        view.Show(Session?.Coverage);
        coverageMade = view;
        return view;
    }

    private void OpenCovered(string path, int line)
    {
        NavigateTo(path, new TextPosition(Math.Max(0, line - 1), 0));
        if (documents.GetValueOrDefault(Path.GetFullPath(path)) is { } document && Session?.Coverage is { } report && report.Files.ContainsKey(document.Path)
            && MarksOf(document) is null)
        {
            StatusText = $"{document.Name} changed since the tests ran, so its lines are not marked";
        }
    }

    /// <summary>The session's coverage, or its having none now, in the window, the gutters and the marks kept of the last.</summary>
    private void ShowCoverageOf(ProjectSession? of)
    {
        ForgetCoverageMarks();
        coverageMade?.Show(of?.Coverage);
        foreach (EditorGroup group in splits.Groups)
        {
            CoverageFollowsFile(group);
        }
    }

    private void FollowCoverage(ProjectSession opened) => opened.CoverageChanged += () =>
    {
        if (Session != opened)
        {
            return;
        }
        ShowCoverageOf(opened);
        if (opened.Coverage is not null)
        {
            ToolDock.ShowBehind(ToolWindowIds.Coverage);
        }
    };

    private void CoverageFollowsFile(EditorGroup group) => group.Coverage.Show(FileIn(group) is { } document ? MarksOf(document) : null);

    /// <summary>An open file's marks, the same for every split that shows it. One changed since the tests ran has none: its lines are not
    /// those that were measured.</summary>
    private CoverageMarks? MarksOf(OpenDocument document)
    {
        if (Session?.Coverage is not { } report || !document.HoldsText || !report.Files.TryGetValue(document.Path, out IReadOnlyList<CoverageLine>? lines))
        {
            return null;
        }
        if (!coverageMarks.TryGetValue(document.Document, out CoverageMarks? marks))
        {
            marks = document.IsModified || File.GetLastWriteTimeUtc(document.Path) > report.Started ? null : new CoverageMarks(document.Document, lines);
            coverageMarks[document.Document] = marks;
        }
        return marks;
    }

    private void ForgetCoverageMarks()
    {
        foreach (CoverageMarks? marks in coverageMarks.Values)
        {
            marks?.Dispose();
        }
        coverageMarks.Clear();
    }

    /// <summary>A closed file's marks go with it.</summary>
    private void ForgetCoverageOf(TextDocument closed)
    {
        if (coverageMarks.Remove(closed, out CoverageMarks? marks))
        {
            marks?.Dispose();
        }
    }

    private void ShowCoverageMenu(CodeEditor editor, CoverageColumn column, int line, CoverageLine of, Point at)
    {
        ContextMenu menu = new()
        {
            Items =
            {
                ListMenus.Heading($"Line {line + 1}: {CoverageColumn.Said(of)}"),
                ListMenus.Item("Show Coverage Window", () => ToolDock.Show(ToolWindowIds.Coverage)),
                ListMenus.Item("Hide Coverage", () => Actions.TryExecute(AppActions.HideCoverage)),
            },
        };
        CoverageMenu = menu;
        Rect anchor = editor.GutterColumnRect(column, line);
        menu.PlacementTarget = editor;
        menu.PlacementRect = anchor is { Width: > 0, Height: > 0 } ? anchor : new Rect(at.X, at.Y, 1, Math.Max(1, editor.LineHeight));
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Open(editor);
    }

    /// <summary>The menu of the last stripe pressed, for tests.</summary>
    internal ContextMenu? CoverageMenu { get; private set; }
}
