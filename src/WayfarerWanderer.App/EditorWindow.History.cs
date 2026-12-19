// From Passenger d2808f43b src/Passenger.App/MainWindow.History.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words, RevisionsPopup and HistoryRevisionsPopup in place of ChoicePopup, and Get from Branch's action left in
// EditorWindow.GetFromBranch.cs. A file Git does not track or ignores, one in a submodule, or a repository with no commits,
// greys the actions with the reason where upstream opens an empty history; a popup or tab whose reading ends after the
// person moved on, or a selection's whose text or selection changed meanwhile, stays shut.
using System.Globalization;
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>A file's history and the versions it compares with: Show History (a file's commits, renames followed, or a
/// folder's) and Show History for Selection (the commits that changed some lines) as tabs of the Git window, and Compare
/// with Branch or Tag and Compare with Revision, each a version's text beside the file's. They act on the file shown, or
/// on the Explorer's chosen row while its menu asks or its rows have the keys.</summary>
public sealed partial class EditorWindow
{
    private const string ChooseFile = "Choose a file in the Project tool window";

    private void AddHistoryActions()
    {
        Add(A.CompareWithRevision, "Compare with Revision…", c => IdeErrors.Observe(ShowCompareWithRevisionAsync(HistoryTarget(c, fileOnly: true)!)),
            fileOnly: true, tracked: true, ["Revision", "Commit", "Diff", "Version"]);
        Add(A.CompareWithBranch, "Compare with Branch or Tag…", c => IdeErrors.Observe(ShowCompareWithBranchAsync(HistoryTarget(c, fileOnly: true)!)),
            fileOnly: true, tracked: false, ["Branch", "Tag", "Diff", "Version"]);
        Add(A.ShowHistory, "Show History", c => IdeErrors.Observe(ShowHistoryAsync(HistoryTarget(c, fileOnly: false)!)),
            fileOnly: false, tracked: true, ["Commits", "File History"]);
        Actions.Registry.Add(new IdeAction(A.ShowHistoryForSelection, "Show History for Selection…", "Git", c =>
        {
            // The text the lines are counted in is taken with them, as the person may type on while Git is read.
            TextSnapshot text = c.Editor.Document.Snapshot;
            Selection chosen = c.Editor.Selections.Primary;
            (int first, int last) = SelectedLines(text, chosen);
            IdeErrors.Observe(ShowSelectionHistoryAsync(SourcePath!, first, last, text, chosen));
        })
        {
            WhyNot = _ => WhyNotHistory(Editor.IsVisible ? SourcePath : null, explorer: false, fileOnly: true, tracked: true),
            Words = ["Lines", "Commits", "Blame"],
        });

        void Add(string id, string title, Action<ActionContext> run, bool fileOnly, bool tracked, string[] words) =>
            Actions.Registry.Add(new IdeAction(id, title, "Git", run)
            {
                WhyNot = c => WhyNotHistory(HistoryTarget(c, fileOnly), InExplorer(c), fileOnly, tracked),
                Words = words,
            });
    }

    /// <summary>What a history or version action acts on: the Explorer's chosen row while its menu asks or its rows have the
    /// keys (a file, or a folder too where <paramref name="fileOnly"/> is false), else the file shown.</summary>
    private string? HistoryTarget(ActionContext context, bool fileOnly) =>
        InExplorer(context) ? RowOf(context) is { Path: { } path } row && (row.Kind == NodeKind.File || !fileOnly) ? path : null
        : Editor.IsVisible ? SourcePath : null;

    /// <summary>Why a history or version action cannot run on <paramref name="path"/>: no folder, repository, file or row, a
    /// path outside the repository or inside a submodule, no commit yet, or (<paramref name="tracked"/>, for what reads a
    /// file's history) a file Git does not track, ignores or has not committed yet.</summary>
    private string? WhyNotHistory(string? path, bool explorer, bool fileOnly, bool tracked)
    {
        if (Session is null)
        {
            return Refusals.NoFolder;
        }
        if (Vcs.Repository is not { } repository)
        {
            return Vcs.NoRepository;
        }
        if (path is null)
        {
            return !explorer ? Refusals.NoFile : fileOnly ? ChooseFile : NoRow;
        }
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (!repository.IsInside(path))
        {
            return $"{name} is not in the Git repository";
        }
        if (Vcs.HasNoCommits)
        {
            return "The repository has no commits yet";
        }
        // The repository has a submodule's commit alone, never its files, as the last status read the submodules.
        if (Vcs.Submodules.FirstOrDefault(s => PathNames.IsUnder(path, s)) is { } submodule)
        {
            return $"{name} is in the submodule {PathNames.Relative(submodule, repository.Root) ?? Path.GetFileName(submodule)}, whose history is its own";
        }
        if (!tracked)
        {
            return null;
        }
        if (Vcs.Changes.Any(c => c.Kind is ChangeKind.Unversioned && PathNames.Within(path, c.Path)))
        {
            return $"{name} is not tracked by Git, so it has no history";
        }
        // Git's status lists an ignored file only where it does not track it: one tracked keeps its history.
        if (Vcs.IsIgnored(path))
        {
            return $"{name} is ignored by Git, so it has no history";
        }
        return Vcs.Changes.Any(c => c.Kind is ChangeKind.Added && PathNames.Same(c.Path, path)) ? $"{name} is not committed yet, so it has no history" : null;
    }

    /// <summary>The lines a selection covers in a text (the caret's alone with none), less the line it ends at the start of.</summary>
    private static (int First, int Last) SelectedLines(TextSnapshot text, Selection primary)
    {
        TextPosition start = text.GetPosition(primary.Start);
        TextPosition end = text.GetPosition(primary.End);
        return (start.Line, end.Line > start.Line && end.Column == 0 ? end.Line - 1 : end.Line);
    }

    /// <summary>Whether the window is as it was when <paramref name="asked"/> was taken: the same Git, file shown,
    /// Explorer row and popup. A popup or tab read for what the person since left is not shown over what they went on
    /// to.</summary>
    private bool StillAsked((VcsController Vcs, string? Shown, ExplorerNode? Row, Control? Popup) asked) =>
        IsVisible && asked == (Vcs, SourcePath, Explorer.Selected, SearchShown);

    private (VcsController Vcs, string? Shown, ExplorerNode? Row, Control? Popup) Asked() => (Vcs, SourcePath, Explorer.Selected, SearchShown);

    /// <summary>Show History: a file's commits from HEAD, followed through its renames, or a folder's, in a tab of the Git
    /// window (the one already open for it, if any).</summary>
    public async Task<GitLogView?> ShowHistoryAsync(string path)
    {
        var asked = Asked();
        if (await ScopeOrSayAsync(path, null) is not { } scope || !StillAsked(asked))
        {
            return null;
        }
        // Its commits are read as its tab is first shown.
        ToolDock.Show(ToolWindowIds.Git);
        return GitWindow.ShowHistory(scope, Path.GetFileName(Path.TrimEndingDirectorySeparator(scope.Path)));
    }

    /// <summary>Show History for Selection: the commits from HEAD that changed a file's lines (from 0, as the editor has
    /// them now), in a tab of the Git window.</summary>
    public Task<GitLogView?> ShowSelectionHistoryAsync(string path, int first, int last) =>
        ShowSelectionHistoryAsync(path, first, last, TextHeld(path), null);

    /// <summary>Show History for Selection over the lines of <paramref name="text"/> (an open file's, else the file's on
    /// disk), as <paramref name="chosen"/> (the editor's selection, where it asks) covers them. Where the text or the
    /// selection changed before Git answered, the lines no longer name what the person chose: nothing opens and nothing
    /// is said.</summary>
    private async Task<GitLogView?> ShowSelectionHistoryAsync(string path, int first, int last, TextSnapshot? text, Selection? chosen)
    {
        var asked = Asked();
        CodeEditor editor = Editor;
        bool Unchanged() => StillAsked(asked) && (text is null || ReferenceEquals(TextHeld(path), text))
            && (chosen is not { } was || ReferenceEquals(Editor, editor) && (Editor.Selections.Primary.Anchor, Editor.Selections.Primary.Caret) == (was.Anchor, was.Caret));
        if (await ScopeOrSayAsync(path, (first, last), text, Unchanged) is not { } scope || !Unchanged())
        {
            return null;
        }
        ToolDock.Show(ToolWindowIds.Git);
        string file = Path.GetFileName(path);
        static string Line(int line) => (line + 1).ToString(CultureInfo.InvariantCulture);
        return GitWindow.ShowHistory(scope, first == last ? $"{file}, line {Line(first)}" : $"{file}, lines {Line(first)}–{Line(last)}");
    }

    /// <summary>The history to read for a path, or null with the reason why there is none in the status bar, while
    /// <paramref name="still"/> holds.</summary>
    private async Task<HistoryScope?> ScopeOrSayAsync(string path, (int First, int Last)? lines, TextSnapshot? text = null, Func<bool>? still = null)
    {
        try
        {
            return await HistoryScopeAsync(path, lines, text);
        }
        catch (InvalidOperationException none)
        {
            if (still?.Invoke() != false)
            {
                StatusText = none.Message;
            }
            return null;
        }
    }

    /// <summary>The text of a file open in the window, or null where it is not open or holds no text.</summary>
    private TextSnapshot? TextHeld(string path) =>
        documents.TryGetValue(PathNames.Canonical(path), out OpenDocument? open) && open.HoldsText ? open.Text.Snapshot : null;

    /// <summary>What Show History reads for a path, the window's and an agent's alike: a file or a folder, or a file's
    /// lines (from 0, in its text as the editor has it, unsaved changes and all, or in <paramref name="text"/> where given)
    /// as the last commit numbers them. Where Git has no history to show, an <see cref="InvalidOperationException"/> says
    /// why.</summary>
    public async Task<HistoryScope> HistoryScopeAsync(string path, (int First, int Last)? lines = null, TextSnapshot? text = null)
    {
        VcsController vcs = Vcs;
        if (vcs.Repository is not { } repository)
        {
            throw new InvalidOperationException(vcs.NoRepository);
        }
        path = Path.TrimEndingDirectorySeparator(PathNames.Canonical(path));
        string name = Path.GetFileName(path);
        if (!repository.IsInside(path))
        {
            throw new InvalidOperationException($"{name} is not in the Git repository");
        }
        bool folder = Directory.Exists(path);
        // A file renamed or moved since the last commit has its history where that commit has it.
        string? from = !folder && vcs.Origin(path) is { } origin && !PathNames.Same(origin, path) ? origin : null;
        if (lines is not { } chosen)
        {
            return new HistoryScope(path, IsFolder: folder, From: from);
        }
        if (folder)
        {
            throw new InvalidOperationException("Show History for Selection needs a file, not a folder");
        }
        // The editor's lines are the last commit's once the changes above them are taken back; a file the last commit has
        // none of has no lines there at all.
        if (await vcs.HeadTextAsync(path) is not { } head)
        {
            throw new InvalidOperationException($"{name} is not in the last commit, so none of its lines are committed yet");
        }
        FileDiff? diff = text is not null ? await BackgroundWork.Run(() => FileDiff.Compare(head, text))
            : documents.TryGetValue(path, out OpenDocument? open) && open.HoldsText ? await vcs.DiffAsync(open) : null;
        if (diff is null && ReadText(path) is { } saved)
        {
            TextSnapshot onDisk = new TextDocument(saved).Snapshot;
            diff = await BackgroundWork.Run(() => FileDiff.Compare(head, onDisk));
        }
        (int First, int Last)? committed = diff is null ? (Math.Min(chosen.First, chosen.Last), Math.Max(chosen.First, chosen.Last)) : diff.HeadLines(chosen.First, chosen.Last);
        if (committed is not { } range)
        {
            throw new InvalidOperationException("The lines chosen are not committed yet");
        }
        return new HistoryScope(path, FirstLine: range.First, LastLine: range.Last, From: from);
    }

    /// <summary>Compare with Branch or Tag: the branches and tags to choose from, the current branch first; the one chosen
    /// opens its text of the file beside the file's, found under the name the last commit has where it was renamed since.</summary>
    public async Task<RevisionsPopup?> ShowCompareWithBranchAsync(string path)
    {
        VcsController vcs = Vcs;
        if (vcs.Repository is null)
        {
            StatusText = vcs.NoRepository;
            return null;
        }
        var asked = Asked();
        IReadOnlyList<BranchInfo> branches;
        using (Working? reading = Actions.Registry.Work.Begin(A.CompareWithBranch, "Reading the branches and tags…"))
        {
            if (reading is null)
            {
                return null;
            }
            (branches, _) = await vcs.BranchTreeAsync();
        }
        if (!StillAsked(asked))
        {
            return null;
        }
        RevisionsPopup popup = new($"Compare {Path.GetFileName(path)} with Branch or Tag", branches);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                IdeErrors.Observe(CompareWithAsync(path, chosen.Ref.FullName, chosen.Name, path, vcs.Origin(PathNames.Canonical(path))));
            }
        });
        return popup;
    }

    /// <summary>Compare with Revision: the file's commits (its history, renames followed) to choose from; the one chosen
    /// opens its text of the file, under the name it had then, beside the file's.</summary>
    public async Task<HistoryRevisionsPopup?> ShowCompareWithRevisionAsync(string path)
    {
        VcsController vcs = Vcs;
        var asked = Asked();
        IReadOnlyList<HistoryCommit> history;
        using (Working? reading = Actions.Registry.Work.Begin(A.CompareWithRevision, $"Reading the history of {Path.GetFileName(path)}…"))
        {
            if (reading is null || await ScopeOrSayAsync(path, null) is not { IsFolder: false } scope || vcs.Repository is not { } repository)
            {
                return null;
            }
            history = await repository.HistoryAsync(scope);
        }
        if (!StillAsked(asked))
        {
            return null;
        }
        HistoryRevisionsPopup popup = new($"Compare {Path.GetFileName(path)} with Revision", history, $"Git has no history of {Path.GetFileName(path)}");
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                IdeErrors.Observe(CompareWithAsync(path, chosen.Commit.Hash, chosen.Commit.Short, chosen.Changes.FirstOrDefault()?.Path ?? path));
            }
        });
        return popup;
    }
}
