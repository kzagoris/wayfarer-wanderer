// From Passenger 914d39e52 src/Passenger.App/Editors/EditorArea.cs and MainWindow.Tabs.cs, MIT (notices/Passenger/LICENSE):
// Split Right and Down, Unsplit and Unsplit All, Next and Previous Split and Move to Opposite Group over Wayfarer's one
// editor. Upstream gives each group an editor of its own; here the window's editor, with everything that follows it (the
// navigation and find bars, the designers and previews, the gutter's breakpoints, blame and change bars), stands in the
// group worked in, and every other group shows its file in a resting editor of its own over the same text and
// decorations, so an edit in one shows in all of them at once.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>The editor area's splits (<see cref="EditorSplits"/>): a tab's file opened in a new group right of or below its
/// own, the keys moved between the groups, a tab moved to the group beside it, and the groups joined again; a group whose
/// last tab closes goes. The group worked in has the window's <see cref="Editor"/>, and so the find bar, the navigation
/// bar, the designers, diagnostics, inline rename and the debugger's marks; the others show their file in an editor of
/// their own until a click or Next Split works in them. A file open in several groups is one <see cref="OpenDocument"/>,
/// let go of with its last tab.</summary>
public sealed partial class EditorWindow
{
    private const string NotSplit = "The editor is not split";

    private EditorSplits splits = null!;

    /// <summary>The window's editor, with its bars, designers and previews, which stands in the group worked in.</summary>
    private Control editorCenter = null!;

    /// <summary>Set while the editor moves to another group, whose tabs it must not keep the carets it leaves into.</summary>
    private bool switchingGroups;

    /// <summary>Each resting editor's blame column, let go of as the editor is.</summary>
    private readonly Dictionary<CodeEditor, BlameColumn> restingBlames = [];

    /// <summary>The editor area's splits: for tests.</summary>
    public EditorSplits Splits => splits;

    /// <summary>A group of tabs and its strip's events, made for the first group and for every split.</summary>
    private EditorGroup NewGroup()
    {
        EditorTabs tabs = new() { TabsPlace = SettingsKept.Value.TabsPlace() };
        EditorGroup group = new(tabs);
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
        // A press on another group's text works in that group, the editor moving there with the keys. A
        // right press is left to the resting editor itself (its caret goes to the click and it asks for its
        // menu): its menu then works in the group, made active there first.
        group.Body.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((group.Resting is null && group.RestingPreview is null) || group == splits.Active
                || e.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
            {
                return;
            }
            if (group.Resting is not null)
            {
                e.Handled = true;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (splits.Groups.Contains(group))
                {
                    WorkIn(group);
                    FocusEditor();
                }
            });
        }, RoutingStrategies.Tunnel);
        return group;
    }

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
        beside.Tabs.Keep(beside == splits.Active ? Editor : beside.Resting ?? Editor);
        (Passenger.Text.SelectionSet selections, Avalonia.Vector scroll) = beside.Tabs.ViewOf(document);
        EditorGroup created = NewGroup();
        created.Tabs.Add(document, pinned: beside.Tabs.IsPinned(document));
        created.Tabs.Remember(document, selections, scroll);
        created.Tabs.Show(document);
        splits.Split(beside, created, orientation);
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
        group.Tabs.Keep(Editor);
        foreach (EditorGroup other in splits.Joined(group, all))
        {
            if (other.Resting is { } resting)
            {
                other.Tabs.Keep(resting);
            }
            foreach (EditorTab tab in other.Tabs.Tabs.ToList())
            {
                if (!group.Tabs.Has(tab.Document))
                {
                    (Passenger.Text.SelectionSet selections, Avalonia.Vector scroll) = other.Tabs.ViewOf(tab.Document);
                    group.Tabs.Add(tab.Document, group.Tabs.Tabs.Count, tab.IsPinned);
                    group.Tabs.Remember(tab.Document, selections, scroll);
                }
            }
            other.Tabs.Clear();
            Retire(other);
        }
        splits.Join(group, all);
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
        group.Tabs.Keep(group == splits.Active ? Editor : group.Resting ?? Editor);
        (Passenger.Text.SelectionSet selections, Avalonia.Vector scroll) = group.Tabs.ViewOf(document);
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

    /// <summary>Works in a group: the window's editor, its bars, designers and the tab strip's tools move there and show
    /// its file at the carets it was left at, and the group left shows its own in a resting editor.</summary>
    private void WorkIn(EditorGroup group)
    {
        EditorGroup was = splits.Active;
        if (group == was || !splits.Groups.Contains(group))
        {
            return;
        }
        CloseInlineDiff();
        was.Tabs.Keep(Editor);
        if (group.Resting is { } resting)
        {
            group.Tabs.Keep(resting);
        }
        Retire(group);
        Unfurnish(was);
        foreach (Control tool in was.Tabs.Tools.Children.ToList())
        {
            was.Tabs.Tools.Children.Remove(tool);
            group.Tabs.Tools.Children.Add(tool);
        }
        splits.SetActive(group);
        Furnish(group);
        Rest(was);
        switchingGroups = true;
        try
        {
            if (group.Tabs.Active is { } shown && documents.ContainsKey(shown.Path))
            {
                OpenSource(shown.Path);
            }
            else if (SourcePath is not null)
            {
                ClearEditor();
            }
        }
        finally
        {
            switchingGroups = false;
        }
    }

    /// <summary>The window's editor, with its bars over it, into a group's strip and body.</summary>
    private void Furnish(EditorGroup group)
    {
        group.Dock.Children.Insert(1, NavigationBar.Bar);
        group.Dock.Children.Insert(2, FindBar);
        group.Body.Children.Add(editorCenter);
    }

    private void Unfurnish(EditorGroup group)
    {
        group.Dock.Children.Remove(NavigationBar.Bar);
        group.Dock.Children.Remove(FindBar);
        group.Body.Children.Remove(editorCenter);
    }

    /// <summary>A group left shows its file in a resting editor of its own (or a rendered release notes view), over the
    /// same text, decorations and colours, at the carets and scroll it was left at, with the file's breakpoints, blame and
    /// change bars; it never takes the keys, as a press on it works in its group.</summary>
    private void Rest(EditorGroup group)
    {
        if (group.Tabs.Active is not { } document || group.Resting is not null || group.RestingPreview is not null)
        {
            return;
        }
        if (document.IsReleaseNotes)
        {
            ShowResting(group, document);
            return;
        }
        CodeEditor resting = new() { Focusable = false, IsTabStop = false, Keymap = keys };
        Look(resting, SettingsKept.Effective);
        BlameColumn blame = new();
        restingBlames[resting] = blame;
        // Its bookmarks are its file's decorations, which the resting editor shares.
        resting.SetGutterColumns([blame, new Shell.Navigation.BookmarkColumn(resting), Breakpoints.Of(() => group.Tabs.Active?.Path)],
            [new ChangeColumn(resting)]);
        resting.ZoomRequested += (_, points) => Zoom(SettingsKept.Value.CodeSize() + points);
        resting.ContextMenuRequested += (_, at) => ShowEditorMenu(resting, at);
        resting.RowAbovePressed += (_, press) => ActivateSignpost(press.Word, press.Line);
        resting.ScrollChanged += RestingViewChanged;
        resting.FoldsToggled += RestingFoldsChanged;
        group.Resting = resting;
        group.Body.Children.Add(resting);
        ShowResting(group, document);
    }

    /// <summary>A resting group's editor (or rendered release notes view) shows one of its files at the carets and scroll
    /// its tab keeps.</summary>
    private void ShowResting(EditorGroup group, OpenDocument document)
    {
        if (document.IsReleaseNotes)
        {
            if (group.Resting is { } old)
            {
                group.Tabs.Keep(old);
            }
            Retire(group);
            group.Tabs.Show(document);
            ReleaseNotesView view = CreateReleaseNotesView(document);
            group.RestingPreview = view;
            group.Body.Children.Add(view);
            return;
        }
        if (group.RestingPreview is not null)
        {
            Retire(group);
            group.Tabs.Show(document);
            Rest(group);
            return;
        }
        if (group.Resting is not { } resting)
        {
            return;
        }
        group.Tabs.Keep(resting);
        group.Tabs.Show(document);
        Shown held = Hold(document.Path, document.Document);
        (Passenger.Text.SelectionSet selections, Avalonia.Vector scroll) = group.Tabs.ViewOf(document);
        resting.Show(document.Document, selections, scroll, wrapped: held.SoftWrap, decorated: held.Decorations);
        resting.Highlighter = held.Colours;
        resting.ShowWhitespaces = held.ShowWhitespaces;
        resting.Markup = MarkupOf(held.Language);
        // Indented as the file is (its own wraps' indent and tab width), as the editor worked in is (FileShown).
        resting.Indent = document.Indentation.Options;
        resting.SetGuideSource(held.Language!.Blocks, document.Conventions["max_line_length"]);
        resting.IsReadOnly = true;
        if (restingBlames.TryGetValue(resting, out BlameColumn? blame))
        {
            blame.Show(document);
        }
        ShowRestingBar(group);
    }

    /// <summary>A resting group's still navigation bar, for its file at its caret, where the bar would show for it; a
    /// press on it works in the group, as one on its text does.</summary>
    private void ShowRestingBar(EditorGroup group)
    {
        if (group.RestingBar is { } was)
        {
            group.Dock.Children.Remove(was);
            group.RestingBar = null;
        }
        if (group.Resting is not { } resting || group.Tabs.Active is not { } document)
        {
            return;
        }
        if (NavigationBar.Still(document.Path, KnownOutline(document.Path, document.Document), resting.CaretPosition, WillOutline(document.Path)) is not { } still)
        {
            return;
        }
        still.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (splits.Groups.Contains(group) && group != splits.Active)
                {
                    WorkIn(group);
                    Editor.Focus();
                }
            });
        };
        group.RestingBar = still;
        group.Dock.Children.Insert(1, still);
    }

    /// <summary>The resting groups' bars follow the setting and the outlines known.</summary>
    private void RestingBarsFollow()
    {
        foreach (EditorGroup group in splits.Groups.Where(g => g.Resting is not null))
        {
            ShowRestingBar(group);
        }
    }

    /// <summary>Lets go of a group's resting editor or preview, which then holds nothing it showed.</summary>
    private void Retire(EditorGroup group)
    {
        if (group.RestingPreview is { } preview)
        {
            group.RestingPreview = null;
            group.Body.Children.Remove(preview);
        }
        if (group.Resting is not { } resting)
        {
            return;
        }
        group.Resting = null;
        ShowRestingBar(group);
        resting.ScrollChanged -= RestingViewChanged;
        resting.FoldsToggled -= RestingFoldsChanged;
        resting.SetGutterColumns([], []);
        if (restingBlames.Remove(resting, out BlameColumn? blame))
        {
            blame.Show(null);
        }
        resting.Detach();
        group.Body.Children.Remove(resting);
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
    }

    /// <summary>A file's tabs taken from every group but the one worked in (deleted on disk): each such group shows its
    /// next tab, or, left with none, goes.</summary>
    private void TakeFromRestingGroups(OpenDocument document)
    {
        foreach (EditorGroup group in splits.Groups.Where(g => g != splits.Active && g.Tabs.Has(document)).ToList())
        {
            if (group.Resting is { } resting)
            {
                group.Tabs.Keep(resting);
            }
            bool showing = group.Tabs.Active == document;
            OpenDocument? next = group.Tabs.Remove(document);
            if (next is null)
            {
                Collapse(group);
            }
            else if (showing)
            {
                ShowResting(group, next);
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
        foreach (EditorGroup other in splits.Groups.Where(g => g != splits.Active).ToList())
        {
            other.Tabs.Clear();
            Retire(other);
        }
        splits.Join(splits.Active, all: true);
    }

    /// <summary>The resting editors there are, which follow the editors' look as the window's editor does.</summary>
    private IEnumerable<CodeEditor> RestingEditors => splits.Groups.Select(g => g.Resting).OfType<CodeEditor>();
}
