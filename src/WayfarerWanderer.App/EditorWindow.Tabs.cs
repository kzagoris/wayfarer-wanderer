// From Passenger 914d39e52 src/Passenger.App/MainWindow.Tabs.cs, MIT (notices/Passenger/LICENSE): each split's tab
// strip, its actions (Next/Previous Tab, Pin Tab, Close Tab / Others / All / Unpinned / Left / Right, Reopen Closed Tab,
// Split Right and Down, Unsplit and Unsplit All, Next and Previous Split, Move to Opposite Group), its context menu and
// its hidden tabs overflow popup; Open in New Window starts another Wayfarer process (one window a process).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Each split's tab strip (<see cref="Shell.Editors.EditorTabs"/>): open files as tabs over (or beside) the
/// editor, each with its icon, name, modified dot, close button, pin and context menu; plus Next/Previous Tab (a tool
/// window's tabs or the Terminal's shells while they have the keys), Pin Tab, the close actions, Reopen Closed Tab, the
/// splits' actions, and the hidden tabs overflow popup. The tab actions act on the split worked in, a tab's menu on its
/// own split.</summary>
public sealed partial class EditorWindow
{
    private const string TabsGroup = "Editor Tabs";
    private const int ClosedTabsKept = 50;

    private readonly List<ClosedTab> closedTabs = [];

    /// <summary>A closed tab, with the split it was closed in (held weakly: a split gone is opened in the one worked in).</summary>
    private sealed record ClosedTab(string Path, WeakReference<EditorGroup> Group, int Index, TextPosition Caret, Vector Scroll, bool Pinned);

    /// <summary>The strip of open editor tabs of the split worked in.</summary>
    public EditorTabs EditorTabs => splits.Active.Tabs;

    /// <summary>The hidden-tabs popup while it is open: for tests.</summary>
    public HiddenTabsPopup? HiddenTabsShown => SearchShown as HiddenTabsPopup;

    private void AddEditorTabs()
    {
        // Run from the terminal too, as its shells are tabs of their own.
        Actions.Registry.Add(new IdeAction(A.NextTab, "Next Tab", TabsGroup, c => StepTab(c, 1)) { WhyNot = c => WhyNotStepTab(c, NeedsOpenTab), FromTerminal = true });
        Actions.Registry.Add(new IdeAction(A.PreviousTab, "Previous Tab", TabsGroup, c => StepTab(c, -1)) { WhyNot = c => WhyNotStepTab(c, NeedsOpenTab), FromTerminal = true });
        Actions.Registry.Add(new IdeAction(A.PinTab, "Pin Tab", TabsGroup, _ =>
        {
            if (ShownFile is { } shown)
            {
                EditorTabs.Pin(shown, !EditorTabs.IsPinned(shown));
            }
        })
        {
            WhyNot = NeedsOpenTab,
            TitleIn = _ => ShownFile is { } shown && EditorTabs.IsPinned(shown) ? "Unpin Tab" : "Pin Tab",
        });
        Actions.Registry.Add(new IdeAction(A.CloseTab, "Close Tab", "IDE", _ =>
        {
            if (ShownFile is { } shown)
            {
                CloseTab(shown);
            }
        })
        {
            WhyNot = NeedsOpenTab,
        });
        AddTab(A.CloseOtherTabs, "Close Other Tabs", _ =>
        {
            if (ShownFile is { } shown)
            {
                CloseOtherTabs(shown);
            }
        }, _ => Closes((_, tab, _) => tab.Document != ShownFile, "No other unpinned tab is open"));
        Func<ActionContext, string?> whyNotCloseAll = _ => Closes((_, _, _) => true, "Every tab is pinned");
        AddTab(A.CloseAllTabs, "Close All Tabs", _ => CloseAllTabs(), whyNotCloseAll);
        AddTab(A.CloseUnpinned, "Close All but Pinned", _ => CloseAllTabs(), whyNotCloseAll);
        AddTab(A.CloseTabsLeft, "Close Tabs to the Left", _ =>
        {
            if (ShownFile is { } shown)
            {
                CloseTabsToSide(shown, left: true);
            }
        }, _ => Closes((at, _, index) => index < at, "No unpinned tab is to the left"));
        AddTab(A.CloseTabsRight, "Close Tabs to the Right", _ =>
        {
            if (ShownFile is { } shown)
            {
                CloseTabsToSide(shown, left: false);
            }
        }, _ => Closes((at, _, index) => index > at, "No unpinned tab is to the right"));
        AddTab(A.ReopenClosedTab, "Reopen Closed Tab", _ =>
        {
            if (ReopenClosedTab() is { } why)
            {
                StatusText = why;
            }
        }, _ => closedTabs.Count > 0 ? null : "No tab has been closed");
        AddSplitActions();
        Actions.Registry.Add(new IdeAction(A.OpenInNewWindow, "Open in New Window", TabsGroup, _ => IdeErrors.Observe(OpenInNewWindowAsync()))
        {
            WhyNot = _ => WhyNotOpenInNewWindow(ShownFile),
            Words = ["Open Tab in New Window", "New Window"],
        });

        void AddTab(string id, string title, Action<ActionContext> run, Func<ActionContext, string?> whyNot) =>
            Actions.Registry.Add(new IdeAction(id, title, TabsGroup, run) { WhyNot = whyNot });

        string? NeedsOpenTab(ActionContext _) => ShownFile is null ? "No file is open" : null;

        string? Closes(Func<int, EditorTab, int, bool> which, string none)
        {
            if (ShownFile is not { } shown)
            {
                return "No file is open";
            }
            int at = EditorTabs.IndexOf(shown);
            return EditorTabs.Unpinned((tab, index) => which(at, tab, index)).Count > 0 ? null : none;
        }
    }

    /// <summary>Moves every split's tab strip where Settings or the theme says.</summary>
    private void FollowEditorTabs(AppSettings settings)
    {
        foreach (EditorGroup group in splits.Groups)
        {
            group.Tabs.TabsPlace = settings.TabsPlace();
        }
    }

    /// <summary>Switches to the next or previous open tab on the strip.</summary>
    private void CycleTab(int step)
    {
        if (EditorTabs.Cycle(step) is { } next)
        {
            OpenSource(next.Path);
            FocusEditor();
        }
    }

    /// <summary>Next Tab (1) or Previous Tab (-1): the tabs of what has the keys stepped (<see cref="TabsWithKeys"/>), the
    /// keys kept in its window, else the editor's.</summary>
    private void StepTab(ActionContext context, int step)
    {
        if (TabsWithKeys(context) is not { } tabs)
        {
            CycleTab(step);
            return;
        }
        // What had the keys may have gone with the tab it was on: the window's view takes them again.
        if (tabs.StepTab(step) && context.ToolWindow is { } tool && FocusManager?.GetFocusedElement() is not Visual { IsEffectivelyVisible: true })
        {
            tool.TakeKeys();
        }
    }

    private static string? WhyNotStepTab(ActionContext context, Func<ActionContext, string?> editors) => TabsWithKeys(context) is null ? editors(context) : null;

    /// <summary>The tabs of what has the keys: those of the nearest part holding them (the Terminal's shells), else the
    /// first of the tool window with them, its header's before its view's; null where the editor has them.</summary>
    public static ToolTabs.ITabbed? TabsWithKeys(ActionContext context)
    {
        for (Visual? at = context.Focused as Visual; at is not null; at = at.GetVisualParent())
        {
            if (at is ToolTabs.ITabbed tabbed)
            {
                return tabbed;
            }
        }
        return context.ToolWindow is { IsBuilt: true } tool
            ? new[] { tool.HeaderTools, tool.Content }.OfType<Control>().SelectMany(part => part.GetVisualDescendants().Prepend(part)).OfType<ToolTabs.ITabbed>()
                .FirstOrDefault(tabs => tabs is Visual { IsEffectivelyVisible: true })
            : null;
    }

    /// <summary>Closes a tab of the split worked in, saving unsaved edits first as Passenger does; false if saving failed and
    /// the tab stays open.</summary>
    public bool CloseTab(OpenDocument document) => CloseTab(splits.Active, document);

    /// <summary>Closes a split's tab: the file stays open in any other split showing it, and is saved first (false if that
    /// failed, the tab staying) and let go of only with its last tab. A split left with no tab goes, its neighbour taking
    /// its room.</summary>
    public bool CloseTab(EditorGroup group, OpenDocument document) => CloseTab(group, document, remembered: true);

    private bool CloseTab(EditorGroup group, OpenDocument document, bool remembered)
    {
        TakeTyped();
        EditorTabs tabs = group.Tabs;
        if (!tabs.Has(document))
        {
            return true;
        }
        bool elsewhere = splits.Groups.Any(other => other != group && other.Tabs.Has(document));
        if (!elsewhere && AsksBeforeClosingDatabase(group, document))
        {
            return false;
        }
        // One the person left unsaved, in a quit still asking another window, is not saved against that answer.
        if (!elsewhere && document.IsModified && !LeftUnsaved(document) && TrySaveDocument(document) is { } unsaved)
        {
            StatusText = $"{document.Name} stays open, unsaved: {unsaved}";
            return false;
        }
        bool worked = group == splits.Active;
        tabs.Keep(group.Editor);
        int index = tabs.IndexOf(document);
        bool pinned = tabs.IsPinned(document);
        (SelectionSet selections, Vector scroll) = tabs.ViewOf(document);
        TextPosition caret = document.Text.Snapshot.GetPosition(Math.Min(selections.Primary.Caret, document.Text.Snapshot.Length));
        bool wasShown = worked && SourcePath is not null && PathNames.Same(SourcePath, document.Path);
        bool shownInBack = !worked && tabs.Active == document;
        ForgetTable(group, document);
        OpenDocument? next = tabs.Remove(document);
        // A diff editing it keeps it open, and closes it as the diff closes; so does a leave under way.
        if (!elsewhere && !heldFiles.ContainsKey(document) && !KeepForLeave(document))
        {
            CloseDocument(document);
        }
        if (remembered && document.DatabaseTab is null)
        {
            closedTabs.Add(new ClosedTab(document.Path, new WeakReference<EditorGroup>(group), index, caret, scroll, pinned));
            if (closedTabs.Count > ClosedTabsKept)
            {
                closedTabs.RemoveAt(0);
            }
        }
        if (next is null && splits.IsSplit)
        {
            Collapse(group);
        }
        else if (wasShown)
        {
            if (next is not null)
            {
                OpenSource(next.Path);
            }
            else
            {
                ClearEditor();
            }
        }
        else if (shownInBack && next is not null)
        {
            ShowIn(group, next);
        }
        return true;
    }

    /// <summary>Close Other Tabs: every unpinned tab but <paramref name="keep"/>, which stays shown.</summary>
    public void CloseOtherTabs(OpenDocument keep) => CloseOtherTabs(splits.Active, keep);

    /// <summary>Close Other Tabs in a split: every unpinned tab of it but <paramref name="keep"/>, which stays shown.</summary>
    private void CloseOtherTabs(EditorGroup group, OpenDocument keep)
    {
        WorkIn(group);
        if (ShownFile != keep && EditorTabs.Has(keep))
        {
            OpenSource(keep.Path);
        }
        CloseTabs(group, (tab, _) => tab.Document != keep);
    }

    /// <summary>Close All Tabs: every unpinned tab of the split worked in.</summary>
    public void CloseAllTabs() => CloseTabs(splits.Active, (_, _) => true);

    /// <summary>Close Tabs to the Left or Right of <paramref name="of"/>, leaving pinned tabs open.</summary>
    public void CloseTabsToSide(OpenDocument of, bool left) => CloseTabsToSide(splits.Active, of, left);

    private void CloseTabsToSide(EditorGroup group, OpenDocument of, bool left)
    {
        int at = group.Tabs.IndexOf(of);
        if (at < 0)
        {
            return;
        }
        WorkIn(group);
        if (ShownFile != of)
        {
            OpenSource(of.Path);
        }
        CloseTabs(group, (_, index) => left ? index < at : index > at);
    }

    private void CloseTabs(EditorGroup group, Func<EditorTab, int, bool> which)
    {
        foreach (OpenDocument each in group.Tabs.Unpinned(which))
        {
            if (!CloseTab(group, each))
            {
                return;
            }
        }
    }

    /// <summary>Reopen Closed Tab: brings back the last closed tab in the split it was closed in (if that split is still
    /// there, else the one worked in) at its former position and carets, pinned if it was, whether or not another split
    /// still has the file open; returns null once opened or why none could be reopened.</summary>
    public string? ReopenClosedTab()
    {
        while (closedTabs.Count > 0)
        {
            ClosedTab closed = closedTabs[^1];
            closedTabs.RemoveAt(closedTabs.Count - 1);
            if (!File.Exists(closed.Path))
            {
                continue;
            }
            try
            {
                if (closed.Group.TryGetTarget(out EditorGroup? group) && splits.Groups.Contains(group))
                {
                    WorkIn(group);
                }
                if (documents.TryGetValue(closed.Path, out OpenDocument? open))
                {
                    // Still open in another split: its tab comes back where it was, at its carets, pinned if it was.
                    if (!EditorTabs.Has(open))
                    {
                        EditorTabs.Add(open, closed.Index, closed.Pinned);
                        EditorTabs.Remember(open, SelectionSet.Single(OffsetOf(open.Text.Snapshot, closed.Caret)), closed.Scroll);
                    }
                    OpenSource(closed.Path);
                }
                else
                {
                    FileText file = FileText.Load(closed.Path) ?? throw new InvalidDataException($"Cannot open binary file '{closed.Path}'.");
                    OpenDocument opened = new(closed.Path, new TextDocument(file.Text), file);
                    documents[closed.Path] = opened;
                    FileOpened(opened);
                    EditorTabs.Add(opened, closed.Index, closed.Pinned);
                    EditorTabs.Remember(opened, SelectionSet.Single(OffsetOf(opened.Text.Snapshot, closed.Caret)), closed.Scroll);
                    OpenSource(closed.Path);
                    if (opened.HoldsText)
                    {
                        opened.Decorations = Decorated(opened.Document);
                        DocumentOpened(opened);
                    }
                }
                FocusEditor();
                return null;
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }
        return "No closed tab can be reopened";

        static int OffsetOf(TextSnapshot text, TextPosition caret) =>
            text.GetOffset(new TextPosition(Math.Clamp(caret.Line, 0, text.LineCount - 1), Math.Max(0, caret.Column)));
    }

    /// <summary>Leaves the editor empty once its last tab closes or its folder closes.</summary>
    private void ClearEditor()
    {
        EditorGroup group = splits.Active;
        HideReleaseNotes(group);
        HideDatabase(group);
        HideTable(group);
        group.ConsoleMade?.Show(null);
        group.ShowConsole(null);
        Editor.Document = new TextDocument();
        Editor.Highlighter = null;
        Editor.IsVisible = false;
        SourcePath = null;
        followed = null;
        group.Blame.Show(null);
        group.Breakpoints.Select(null);
        Title = Session is { } session
            ? $"Wayfarer Wanderer - {Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Root))}"
            : "Wayfarer Wanderer";
        ShowWelcomeWhenEmpty();
        ShowUnsavedTextBanners();
    }

    /// <summary>Closes every open document and clears the tab strips, the splits joined (switching workspace or closing the
    /// project). When opening the first folder at startup (<paramref name="keepReleaseNotes"/>), an open What's New tab
    /// stays open and in front; so do the files <paramref name="kept"/>, whose folder is gone with their changes
    /// unsaved.</summary>
    private void ResetOpenDocuments(bool keepReleaseNotes = false, IReadOnlyList<OpenDocument>? kept = null)
    {
        TrashWork?.Cancel();
        stepsDone.Clear();
        stepsUndone.Clear();
        List<OpenDocument> keptNotes = keepReleaseNotes ? [.. documents.Values.Where(d => d.IsReleaseNotes)] : [.. kept ?? []];
        OpenDocument? keptShown = ShownFile is { } shownFile && keptNotes.Contains(shownFile) ? shownFile : kept is [{ } first, ..] ? first : null;
        Dictionary<OpenDocument, (SelectionSet Selections, Vector Scroll)> keptViews = [];
        EditorTabs.Keep(Editor);
        foreach (OpenDocument each in keptNotes)
        {
            if (splits.Groups.FirstOrDefault(g => g.Tabs.Has(each)) is { } group)
            {
                keptViews[each] = group.Tabs.ViewOf(each);
            }
        }
        JoinSplitsEmptied();
        foreach (OpenDocument open in documents.Values.ToList())
        {
            if (keptNotes.Contains(open))
            {
                continue;
            }
            if (shown.TryGetValue(open.Document, out Shown? held))
            {
                RememberFolds(held);
            }
            ForgetLanguage(open.Document);
            DocumentClosed(open);
            open.DatabaseTab?.Dispose();
        }
        InvalidateSignposts();
        documents.Clear();
        heldFiles.Clear();
        ClearOutlines();
        EditorTabs.Clear();
        closedTabs.Clear();
        foreach (OpenDocument note in keptNotes)
        {
            documents[note.Path] = note;
            EditorTabs.Add(note);
            if (keptViews.TryGetValue(note, out (SelectionSet Selections, Vector Scroll) view))
            {
                EditorTabs.Remember(note, view.Selections, view.Scroll);
            }
        }
        if (keptShown is not null)
        {
            ShowIn(splits.Active, keptShown);
            SourcePath = keptShown.Path;
        }
        else if (SourcePath is not null)
        {
            ClearEditor();
        }
        CloseDiffsOf(_ => true);
    }

    /// <summary>The tabs a split's strip hides, listed under its button, the one chosen gone to.</summary>
    private void ShowHiddenTabs(EditorGroup group)
    {
        List<OpenDocument> hidden = [.. group.Tabs.HiddenTabs.Select(tab => tab.Document)];
        if (hidden.Count == 0)
        {
            return;
        }
        Button button = group.Tabs.HiddenTabsButton;
        Point? under = button.TranslatePoint(new Point(button.Bounds.Width - PopupFrame.Medium, button.Bounds.Height), this);
        HiddenTabsPopup popup = new(hidden, Session?.Root);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null && group.Tabs.Has(chosen.Document) && splits.Groups.Contains(group))
            {
                WorkIn(group);
                OpenSource(chosen.Document.Path);
                FocusEditor();
            }
        }, under);
    }

    /// <summary>Why a file cannot be opened in a new window, or null: no file, no folder open for the new window to
    /// open it in, or no file on disk for it to open.</summary>
    private string? WhyNotOpenInNewWindow(OpenDocument? document) =>
        document is null ? "No file is open"
        : document.IsReleaseNotes ? "Release notes stay in this window"
        : document.DatabaseTab is not null ? "A database's tab stays in this window"
        : Session is null ? "No folder is open"
        : File.Exists(document.Path) ? null : $"{document.Name} is not on disk yet";

    /// <summary>Open in New Window: the file shown (or <paramref name="document"/>, a tab's own from its menu) in a
    /// window of its own. Wayfarer runs one window a process, so another Wayfarer is started on the open folder with
    /// the file open at its caret there, through the same start Open Worktree uses (<see cref="StartWindowWithFile"/>),
    /// each path its own process argument. Unsaved text is saved first through the normal save path, and a refused
    /// save leaves this window as it was, saying why. The new window passes the same trust rules as any open.</summary>
    public async Task OpenInNewWindowAsync(OpenDocument? document = null)
    {
        document ??= ShownFile;
        if (document is null || Session is not { } session)
        {
            StatusText = WhyNotOpenInNewWindow(document);
            return;
        }
        if (document.IsModified && TrySaveDocument(document) is { } refused)
        {
            StatusText = $"{document.Name} was not opened in a new window: {refused}";
            return;
        }
        TextPosition caret = EditorShowing(document.Text) is { } showing
            ? showing.CaretPosition
            : document.Text.Snapshot.GetPosition(Math.Min(
                splits.Groups.Select(g => g.Tabs.Has(document) ? g.Tabs.ViewOf(document).Selections.Primary.Caret : (int?)null).FirstOrDefault(c => c is not null) ?? document.Text.Snapshot.Length,
                document.Text.Snapshot.Length));
        if (await StartWindowWithFile(PathNames.Canonical(session.Root), document.Path, caret) is { } why)
        {
            StatusText = $"Wayfarer could not start a window on {PathNames.Shown(session.Root, null)}: {why}";
        }
    }

    /// <summary>A tab's context menu, acting on the clicked tab of its split: close, close others/all/unpinned/left/right,
    /// the splits, pin, copy path, open in file manager, reopen closed tab.</summary>
    private void FillTabMenu(EditorGroup group, TabMenu opening)
    {
        OpenDocument file = opening.Document;
        EditorTabs tabs = group.Tabs;
        int at = tabs.IndexOf(file);
        bool pinned = tabs.IsPinned(file);
        opening.Menu.Items.Clear();
        AddItem("Close", A.CloseTab, () => CloseTab(group, file), null);
        AddItem("Close Other Tabs", A.CloseOtherTabs, () => CloseOtherTabs(group, file),
            tabs.Unpinned((tab, _) => tab.Document != file).Count > 0 ? null : "No other unpinned tab is open");
        string? noUnpinned = tabs.Unpinned((_, _) => true).Count > 0 ? null : "Every tab is pinned";
        AddItem("Close All Tabs", A.CloseAllTabs, () => CloseTabs(group, (_, _) => true), noUnpinned);
        AddItem("Close All but Pinned", A.CloseUnpinned, () => CloseTabs(group, (_, _) => true), noUnpinned);
        AddItem("Close Tabs to the Left", A.CloseTabsLeft, () => CloseTabsToSide(group, file, left: true),
            tabs.Unpinned((_, index) => index < at).Count > 0 ? null : "No unpinned tab is to the left");
        AddItem("Close Tabs to the Right", A.CloseTabsRight, () => CloseTabsToSide(group, file, left: false),
            tabs.Unpinned((_, index) => index > at).Count > 0 ? null : "No unpinned tab is to the right");
        opening.Menu.Items.Add(new Separator());
        string? notSplit = splits.IsSplit ? null : NotSplit;
        AddItem("Split Right", A.SplitRight, () => SplitGroup(group, file, Orientation.Horizontal), null);
        AddItem("Split Down", A.SplitDown, () => SplitGroup(group, file, Orientation.Vertical), null);
        AddItem("Move to Opposite Group", A.MoveToOppositeGroup, () => MoveToOpposite(group, file), notSplit);
        AddItem("Unsplit", A.Unsplit, () => Unsplit(group, all: false), notSplit);
        AddItem("Unsplit All", A.UnsplitAll, () => Unsplit(group, all: true), notSplit);
        opening.Menu.Items.Add(new Separator());
        AddItem(pinned ? "Unpin Tab" : "Pin Tab", A.PinTab, () => tabs.Pin(file, !pinned), null);
        AddItem("Open in New Window", A.OpenInNewWindow, () => IdeErrors.Observe(OpenInNewWindowAsync(file)), WhyNotOpenInNewWindow(file));
        opening.Menu.Items.Add(new Separator());
        AddItem("Copy Path", A.CopyPath, () => IdeErrors.Observe(CopyPathAsync(file.Path)), null);
        MenuItem openIn = new() { Header = "Open In" };
        MenuItem reveal = ListMenus.Item(FileManager.Showing, () => FileManager.Show(this, file.Path));
        Actions.Registry.ShowKeys(reveal, A.RevealInFileManager);
        openIn.Items.Add(reveal);
        openIn.Items.Add(ListMenus.Item("Terminal", () =>
        {
            string? dir = Path.GetDirectoryName(file.Path) ?? Session?.Root;
            if (dir is not null)
            {
                IdeErrors.Observe(OpenTerminalAt(dir));
            }
        }));
        opening.Menu.Items.Add(openIn);
        opening.Menu.Items.Add(new Separator());
        AddItem("Reopen Closed Tab", A.ReopenClosedTab, () =>
        {
            if (ReopenClosedTab() is { } why)
            {
                StatusText = why;
            }
        }, closedTabs.Count > 0 ? null : "No tab has been closed");

        void AddItem(string header, string actionId, Action run, string? whyNot)
        {
            MenuItem item = ListMenus.Item(header, run, whyNot);
            Actions.Registry.ShowKeys(item, actionId);
            opening.Menu.Items.Add(item);
        }
    }
}
