// From Passenger 914d39e52 src/Passenger.App/Editors/EditorArea.cs, EditorGroup.cs and MainWindow.Tabs.cs, MIT
// (notices/Passenger/LICENSE): Split Right and Down, Unsplit and Unsplit All, Next and Previous Split and Move to Opposite
// Group over the window's groups, each with an editor, bars, gutter and previews of its own for as long as it stands
// (EditorGroup), hooked up as it is made (AddEditorHooks, EditorSplits.ForEachGroup) and let go of as it goes (Retire). The
// window's Editor, and what follows its caret and file, is the editor of the group worked in; the FXML, form and Compose
// designers are one each for the window, handed to the group showing their file (EditorWindow.Fxml). Without editor windows
// and dragged tabs.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Testing;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>The editor area's splits (<see cref="EditorSplits"/>): a tab's file opened in a new group right of or below its
/// own, the keys moved between the groups, a tab moved to the group beside it, and the groups joined again; a group whose
/// last tab closes goes. Every group shows its file live in its own editor; a press in one, its tab, or Next Split works in
/// it, which makes its editor the window's <see cref="Editor"/> (what the actions, the status bar, diagnostics, inline
/// rename and the tool windows are on) and shows nothing anew. A file open in several groups is one
/// <see cref="OpenDocument"/>, its text, undo, folds and marks theirs alike, its carets and scroll each group's own; it is
/// let go of with its last tab.</summary>
public sealed partial class EditorWindow
{
    private const string NotSplit = "The editor is not split";

    private readonly EditorSplits splits;

    /// <summary>The editor area's splits: for tests.</summary>
    public EditorSplits Splits => splits;

    /// <summary>The carets of the editor worked in moved, a file was shown there at its own, or another split's editor is the
    /// one worked in: an edit made in it that moves the carets of another split's tells nobody.</summary>
    private event Action? CaretsMoved;

    /// <summary>A group of tabs with its editor, and its strip's events, made for the first group and for every split.</summary>
    private EditorGroup NewGroup()
    {
        EditorTabs tabs = new() { TabsPlace = SettingsKept.Value.TabsPlace() };
        EditorGroup group = new(tabs, new BreakpointColumn(breakpointMarks, ToggleClickedLine),
            of => new RunMarkColumn(() => ShownForRunMarks(of), OutcomeOfRunMark))
        {
            Tools = NewDesignerTools(),
        };
        group.NavigationBar.IsOn = SettingsKept.Value.ShowNavigationBar;
        tabs.TabSelected += (_, document) =>
        {
            WorkIn(group);
            OpenSource(document.Path);
            FocusEditor();
        };
        tabs.CloseRequested += (_, document) => CloseTab(group, document);
        tabs.HiddenTabsAsked += (_, _) => ShowHiddenTabs(group);
        tabs.MenuOpening += (_, opening) => FillTabMenu(group, opening);
        tabs.MaximizeRequested += (_, _) => ToolDock.ToggleHideAll();
        return group;
    }

    /// <summary>What every group's editor has before the window's parts hook up theirs: the keys, its group worked in as it
    /// is pressed or takes the keys, and its carets heard while it is worked in.</summary>
    private void AddEditorHooks() => splits.ForEachGroup(group =>
    {
        group.Editor.Keymap = keys;
        // Before what is pressed hears of the press, which then falls in the group worked in. A press on the tabs works in
        // their group only where it chooses one: another group's tab closes without it.
        foreach (Control pressed in (Control[])[group.Body, group.NavigationBar.Bar, group.FindBar, group.Tabs.Tools])
        {
            pressed.AddHandler(PointerPressedEvent, (_, _) =>
            {
                if (group != splits.Active && splits.Groups.Contains(group))
                {
                    WorkIn(group);
                    FocusEditor();
                }
            }, RoutingStrategies.Tunnel);
        }
        foreach (Control keyed in (Control[])[group.Editor, group.Body, group.NavigationBar.Bar, group.FindBar])
        {
            keyed.GotFocus += (_, _) => WorkIn(group);
        }
        group.Editor.SelectionChanged += (_, _) =>
        {
            if (group == splits.Active)
            {
                CaretsMoved?.Invoke();
            }
        };
    });

    /// <summary>The file a group shows: the window's own in the group worked in, else its open tab's.</summary>
    private string? PathIn(EditorGroup group) => group == splits.Active ? SourcePath : group.Tabs.Active?.Path;

    /// <summary>The open file a group's editor shows; null where it shows none (no tab, release notes, a diff over it).</summary>
    private OpenDocument? FileIn(EditorGroup group) =>
        group.Editor.IsVisible && PathIn(group) is { } path ? documents.GetValueOrDefault(path) : null;

    /// <summary>Whether an editor is still the one worked in and shows a text: an answer waited for is for the split it was
    /// asked in, not for another showing the same file.</summary>
    private bool Shows(CodeEditor editor, TextDocument document) =>
        ReferenceEquals(Editor, editor) && ReferenceEquals(editor.Document, document);

    /// <summary>An editor showing a text, the one worked in first; null where no split shows it.</summary>
    private CodeEditor? EditorShowing(TextDocument document) =>
        ReferenceEquals(Editor.Document, document) ? Editor
            : splits.Groups.Select(g => g.Editor).FirstOrDefault(e => ReferenceEquals(e.Document, document));

    /// <summary>An open file's carets: those of an editor showing it, else those its tab was left at.</summary>
    private SelectionSet CaretsIn(OpenDocument document) =>
        EditorShowing(document.Document)?.Selections ?? EditorTabs.ViewOf(document).Selections;

    private void AddSplitActions()
    {
        // Found by older names too, as upstream.
        AddSplit(A.SplitRight, "Split Right", _ => SplitShown(Orientation.Horizontal), NeedsFile, ["Split Vertically"]);
        AddSplit(A.SplitDown, "Split Down", _ => SplitShown(Orientation.Vertical), NeedsFile, ["Split Horizontally"]);
        AddSplit(A.Unsplit, "Unsplit", _ => Unsplit(splits.Active, all: false), WhyNotSplit);
        AddSplit(A.UnsplitAll, "Unsplit All", _ => Unsplit(splits.Active, all: true), WhyNotSplit);
        AddSplit(A.NextSplit, "Next Split", _ => StepSplit(1), WhyNotSplit, ["Next Splitter"]);
        AddSplit(A.PreviousSplit, "Previous Split", _ => StepSplit(-1), WhyNotSplit, ["Previous Splitter"]);
        AddSplit(A.MoveToOppositeGroup, "Move to Opposite Group", _ =>
        {
            if (ShownFile is { } shown)
            {
                MoveToOpposite(splits.Active, shown);
            }
        }, context => NeedsFile(context) ?? WhyNotSplit(context));

        void AddSplit(string id, string title, Action<ActionContext> run, Func<ActionContext, string?> whyNot, string[]? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, TabsGroup, run) { WhyNot = whyNot, Words = words ?? [] });

        string? NeedsFile(ActionContext _) => ShownFile is null ? Refusals.NoFile : null;

        string? WhyNotSplit(ActionContext _) => splits.IsSplit ? null : NotSplit;
    }

    /// <summary>Split Right or Down from the keys or a menu: the file shown, opened again in a new group beside its own.</summary>
    private void SplitShown(Orientation orientation)
    {
        if (ShownFile is { } shown)
        {
            SplitGroup(splits.Active, shown, orientation);
        }
    }

    /// <summary>Opens a file in a new group right of (horizontal) or below (vertical) one, at the carets it has there, and
    /// works in the new group; the file stays open where it was, over the same text.</summary>
    public void SplitGroup(EditorGroup beside, OpenDocument document, Orientation orientation)
    {
        if (!splits.Groups.Contains(beside) || !beside.Tabs.Has(document))
        {
            return;
        }
        beside.Tabs.Keep(beside.Editor);
        (SelectionSet selections, Avalonia.Vector scroll) = beside.Tabs.ViewOf(document);
        EditorGroup created = NewGroup();
        created.Tabs.Add(document, pinned: beside.Tabs.IsPinned(document));
        created.Tabs.Remember(document, selections, scroll);
        splits.Split(beside, created, orientation);
        ShowIn(created, document);
        WorkIn(created);
        FocusEditor();
    }

    /// <summary>Next Split (1) or Previous Split (-1): the group that many places on from the one worked in, round at the
    /// ends, worked in with the keys.</summary>
    public void StepSplit(int step)
    {
        if (splits.Step(step) is { } next)
        {
            WorkIn(next);
            FocusEditor();
        }
    }

    /// <summary>Unsplit: the split a group is in goes, the tabs of its other side joining the group's after its own, each
    /// with its carets and pin; with <paramref name="all"/> (Unsplit All) every split goes so.</summary>
    public void Unsplit(EditorGroup group, bool all)
    {
        if (!splits.IsSplit || !splits.Groups.Contains(group))
        {
            return;
        }
        WorkIn(group);
        foreach (EditorGroup other in splits.Joined(group, all))
        {
            other.Tabs.Keep(other.Editor);
            foreach (EditorTab tab in other.Tabs.Tabs)
            {
                if (!group.Tabs.Has(tab.Document))
                {
                    (SelectionSet selections, Avalonia.Vector scroll) = other.Tabs.ViewOf(tab.Document);
                    group.Tabs.Add(tab.Document, group.Tabs.Tabs.Count, tab.IsPinned);
                    group.Tabs.Remember(tab.Document, selections, scroll);
                }
            }
            Retire(other);
        }
        splits.Join(group, all);
        DesignersFollowFile();
        if (group.Tabs.Active is not null)
        {
            FocusEditor();
        }
    }

    /// <summary>Move to Opposite Group: the tab goes to the group beside its own, shown and worked in there, pinned if it was;
    /// a group left with no tab goes.</summary>
    public void MoveToOpposite(EditorGroup group, OpenDocument document)
    {
        if (splits.Opposite(group) is not { } target || !group.Tabs.Has(document))
        {
            return;
        }
        group.Tabs.Keep(group.Editor);
        (SelectionSet selections, Avalonia.Vector scroll) = group.Tabs.ViewOf(document);
        if (!target.Tabs.Has(document))
        {
            target.Tabs.Add(document, pinned: group.Tabs.IsPinned(document));
            target.Tabs.Remember(document, selections, scroll);
        }
        WorkIn(target);
        OpenSource(document.Path);
        CloseTab(group, document, remembered: false);
        FocusEditor();
    }

    /// <summary>Works in a group: its editor, which shows its file already, is the window's from now, so the status bar, the
    /// title, the tool windows and what follows the caret go over to its file and carets. What was open over the editor
    /// left closes with it, and the keys follow where that group had them.</summary>
    private void WorkIn(EditorGroup group)
    {
        EditorGroup was = splits.Active;
        if (group == was || !splits.Groups.Contains(group))
        {
            return;
        }
        bool keyed = was.Dock.IsKeyboardFocusWithin;
        CameFromSplit(Here());
        if (group.Tabs.Active is { } next)
        {
            Leaving(next.Path);
        }
        LeaveEditor();
        splits.SetActive(group);
        if (group.Tabs.Active is { } shown && documents.ContainsValue(shown))
        {
            SourcePath = shown.Path;
            WorkedOn(shown, opened: false);
        }
        else if (SourcePath is not null)
        {
            ClearEditor();
        }
        CaretsMoved?.Invoke();
        if (keyed && !group.Dock.IsKeyboardFocusWithin)
        {
            FocusEditor();
        }
    }

    /// <summary>The editor worked in is left for another split's: its carets kept with its tab, a rename in place ended, and
    /// the diff, lists, cards, bulb and questions that were its own gone.</summary>
    private void LeaveEditor()
    {
        CloseInlineDiff();
        EditorTabs.Keep(Editor);
        EndInlineRename(putCaretBack: false);
        CloseCompletion();
        CloseParameterInfo();
        CloseQuickDoc();
        CloseHintCard();
        CloseValueCard();
        DropLightBulb();
        StopUsageAsk();
        ClearUsageHighlights();
    }

    /// <summary>Shows an open file in a group, worked in or not, at the carets and scroll its tab there was left at: the
    /// file's text, decorations and colours in the group's editor (release notes rendered in its place), its tab in front
    /// and its gutter's columns on it. A file its editor shows already stays as it stands.</summary>
    private void ShowIn(EditorGroup group, OpenDocument document)
    {
        CodeEditor editor = group.Editor;
        if (document.IsReleaseNotes)
        {
            HideDatabase(group);
            HideTable(group);
            ShowReleaseNotes(group, document);
        }
        else if (document.DatabaseTab is not null)
        {
            HideReleaseNotes(group);
            HideTable(group);
            ShowDatabaseTab(group, document);
        }
        else
        {
            HideReleaseNotes(group);
            HideDatabase(group);
            if (group.Tabs.Active != document || !ReferenceEquals(editor.Document, document.Document))
            {
                (SelectionSet selections, Avalonia.Vector scroll) = group.Tabs.ViewOf(document);
                ShowDocument(editor, document.Path, document.Document, selections, scroll);
            }
            editor.IsVisible = true;
            ShowTable(group, document);
        }
        group.Tabs.Show(document);
        group.Blame.Show(document.HoldsText ? document : null);
        group.Breakpoints.Select(document.HoldsText ? document.Path : null);
        FollowConsole(group);
        if (group != splits.Active)
        {
            FollowInBack(group);
            DesignersFollowFile();
        }
    }

    /// <summary>A group not worked in follows its file, as the file's showing does in the one worked in
    /// (<see cref="FileShown"/>): how it is stored, the bars over it, its run marks and its preview.</summary>
    private void FollowInBack(EditorGroup group)
    {
        FollowStorage(group);
        NavigationFollowsFile(group);
        group.RunMarks.Follow(FileIn(group)?.Document);
        CoverageFollowsFile(group);
    }

    /// <summary>The window follows the file now worked on, one just opened or shown in the split now worked in: the Project
    /// window, the switcher, the title, the places gone to and the welcome page.</summary>
    private void WorkedOn(OpenDocument document, bool opened)
    {
        if (document.HoldsText)
        {
            FollowInExplorer();
        }
        SwitcherFollowsFile(document);
        Title = !document.HoldsText ? $"Wayfarer Wanderer - {document.Title}" : $"Wayfarer Wanderer - {document.Path}";
        if (document.HoldsText)
        {
            Visited(document.Path, document.Document, opened);
        }
        ShowKeptUnsaved();
        ShowWelcomeWhenEmpty();
    }

    /// <summary>Every group showing a file follows how it is stored and whether it is kept from changes now.</summary>
    private void FollowInGroups(OpenDocument document)
    {
        if (ShownFile == document)
        {
            FileShown();
        }
        else if (splits.Groups.Any(g => g.Tabs.Active == document))
        {
            DesignersFollowFile();
        }
        foreach (EditorGroup group in splits.Groups.Where(g => g != splits.Active && g.Tabs.Active == document))
        {
            FollowInBack(group);
        }
    }

    /// <summary>Lets go of a group that goes: the designers it had go to the one worked in, and it holds nothing it
    /// showed.</summary>
    private void Retire(EditorGroup group)
    {
        HandDesignersOn(group);
        regionKeys.Remove(group.Dock);
        group.Release();
    }

    /// <summary>A group left with no tab goes, its neighbour taking its room, and the group before it in the area (else the
    /// one after it) worked in if it was.</summary>
    private void Collapse(EditorGroup group)
    {
        if (!splits.IsSplit || !splits.Groups.Contains(group))
        {
            return;
        }
        if (group == splits.Active)
        {
            List<EditorGroup> all = [.. splits.Groups];
            int at = all.IndexOf(group);
            WorkIn(all[at > 0 ? at - 1 : at + 1]);
            FocusEditor();
        }
        Retire(group);
        splits.Remove(group);
        DesignersFollowFile();
    }

    /// <summary>A file's tabs taken from every group but the one worked in (deleted on disk): each such group shows its
    /// next tab, or, left with none, goes.</summary>
    private void TakeFromOtherGroups(OpenDocument document)
    {
        foreach (EditorGroup group in splits.Groups.Where(g => g != splits.Active && g.Tabs.Has(document)).ToList())
        {
            group.Tabs.Keep(group.Editor);
            ForgetTable(group, document);
            bool showing = group.Tabs.Active == document;
            OpenDocument? next = group.Tabs.Remove(document);
            if (next is null)
            {
                Collapse(group);
            }
            else if (showing)
            {
                ShowIn(group, next);
            }
        }
    }

    /// <summary>Every group but the one worked in emptied and gone, as the folder's files all close.</summary>
    private void JoinSplitsEmptied()
    {
        if (!splits.IsSplit)
        {
            return;
        }
        foreach (EditorGroup other in splits.Groups.Where(g => g != splits.Active))
        {
            Retire(other);
        }
        splits.Join(splits.Active, all: true);
    }
}
