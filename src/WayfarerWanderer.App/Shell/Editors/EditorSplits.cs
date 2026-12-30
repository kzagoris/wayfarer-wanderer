// From Passenger 914d39e52 src/Passenger.App/Editors/EditorFrame.cs, EditorArea.cs and EditorGroup.cs, MIT
// (notices/Passenger/LICENSE): the main window's tree of splits and its groups (Split, StepSplit, Unsplit, a group with no
// tab collapsed, the group worked in), each group with an editor, a navigation bar, a find bar, a gutter and file previews
// of its own, and the hooks every editor there is and every one a split makes is given (ForEachEditor); without editor
// windows, dragged tabs and their drop zones, and without keeping the layout for the next start (Wayfarer opens a folder
// on no tabs). The window shows files in the groups (EditorWindow.Splits).
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Editor;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Testing;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>One group of tabs among the splits: its strip, and under it, for as long as the group stands, the one editor
/// that shows the file of its active tab, with the bars over it, its gutter's columns and its previews. A file open in
/// several groups is shown by each one's editor over the same text, undo and decorations, at carets and scroll of its
/// own.</summary>
public sealed class EditorGroup
{
    private bool released;

    public EditorGroup(EditorTabs tabs, BreakpointColumn breakpoints, Func<EditorGroup, RunMarkColumn> runMarks)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        ArgumentNullException.ThrowIfNull(breakpoints);
        ArgumentNullException.ThrowIfNull(runMarks);
        Tabs = tabs;
        Breakpoints = breakpoints;
        Layout = new DesignerLayout(Editor);
        NavigationBar = new NavigationBar(Editor);
        Bookmarks = new BookmarkColumn(Editor);
        Changes = new ChangeColumn(Editor);
        RunMarks = runMarks(this);
        Editor.SetGutterColumns([Blame, Bookmarks, Breakpoints, RunMarks], [Coverage, Changes]);
        foreach (FilePreview preview in Previews)
        {
            Layout.AddPreview(preview);
        }
        Grid.SetColumn(ReleaseNotes, 2);
        Layout.Area.Children.Add(ReleaseNotes);
        DockPanel.SetDock(NavigationBar.Bar, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(FindBar, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(RecoveryBanner, Avalonia.Controls.Dock.Top);
        Grid.SetColumn(DatabasePlace, 2);
        Layout.Area.Children.Add(DatabasePlace);
        Grid.SetRow(consoleDivider, 1);
        Grid.SetRow(consolePlace, 2);
        overConsole.Children.Add(Layout.Area);
        overConsole.Children.Add(consoleDivider);
        overConsole.Children.Add(consolePlace);
        Body.Children.Add(overConsole);
        Dock = new EditorDock(tabs) { Children = { tabs.TabStrip, NavigationBar.Bar, FindBar, RecoveryBanner, Body } };
    }

    /// <summary>The group's tab strip, which keeps each tab's carets and scroll.</summary>
    public EditorTabs Tabs { get; }

    /// <summary>The group's editor, the same one whichever of its tabs shows and whichever group is worked in.</summary>
    public CodeEditor Editor { get; } = new() { IsVisible = false, MinWidth = 160 };

    /// <summary>The strip, the navigation and find bars, and the body under them.</summary>
    public EditorDock Dock { get; }

    /// <summary>Where the group's file shows.</summary>
    public Panel Body { get; } = new();

    /// <summary>The editor laid out with its previews, and with a designer while the group has one.</summary>
    public DesignerLayout Layout { get; }

    /// <summary>The bar over the editor naming where its caret is.</summary>
    public NavigationBar NavigationBar { get; }

    /// <summary>The find bar over the editor.</summary>
    public FindBar FindBar { get; } = new();

    /// <summary>Banner over the editor offering the text typed in its file that an ended Wayfarer never saved.</summary>
    public Banner RecoveryBanner { get; } = new() { Name = "UnsavedTextEditorBanner" };

    /// <summary>The gutter's Git blame.</summary>
    public BlameColumn Blame { get; } = new();

    /// <summary>The gutter's bookmarks, whose strip the light bulb stands over.</summary>
    public BookmarkColumn Bookmarks { get; }

    /// <summary>The gutter's breakpoints, those of the group's file.</summary>
    public BreakpointColumn Breakpoints { get; }

    /// <summary>The gutter's run marks, those of the group's file.</summary>
    public RunMarkColumn RunMarks { get; }

    /// <summary>The gutter's change bars.</summary>
    public ChangeColumn Changes { get; }

    /// <summary>Which lines the last tests run with coverage ran.</summary>
    public CoverageColumn Coverage { get; } = new();

    /// <summary>The Markdown preview, beside the editor while a Markdown file shows with one.</summary>
    public MarkdownPreview MarkdownPreview { get; } = new() { IsVisible = false, MinWidth = 160 };

    /// <summary>The SVG picture.</summary>
    public SvgPreview SvgPreview { get; } = new() { IsVisible = false, MinWidth = 160 };

    /// <summary>The HTML page.</summary>
    public HtmlPreview HtmlPreview { get; } = new() { IsVisible = false, MinWidth = 160 };

    /// <summary>The group's file previews, one of each kind.</summary>
    public IReadOnlyList<FilePreview> Previews => [MarkdownPreview, SvgPreview, HtmlPreview];

    /// <summary>The preview showing alone in the editor's place, holding the keys; null where none is: as the window last
    /// laid the group's file out, whatever another window has chosen since.</summary>
    public FilePreview? PreviewAlone { get; set; }

    /// <summary>Holds the release notes page shown in the editor's place.</summary>
    public ContentControl ReleaseNotes { get; } = new() { IsVisible = false };

    /// <summary>The release notes whose page that is, or null.</summary>
    public OpenDocument? NotesShown { get; set; }

    /// <summary>Holds DB Deck's table or diagram shown in the editor's place.</summary>
    public ContentControl DatabasePlace { get; } = new() { IsVisible = false };

    /// <summary>The database tab whose view that is, or null.</summary>
    public OpenDocument? DatabaseShown { get; set; }

    /// <summary>The CSV/TSV table viewer made for this group, or null until a table file is opened here.</summary>
    public TableViewer? Tables { get; private set; }

    /// <summary>Whether this group currently shows a CSV/TSV table over its editor.</summary>
    public bool ShowsTable => Tables is { ShowsTable: true };

    /// <summary>The active CSV/TSV grid while the table view is shown, null in Text view or for other files.</summary>
    public CellGrid? Table => Tables is { ShowsTable: true } ? Tables.View : null;

    /// <summary>Returns this group's <see cref="TableViewer"/>, creating and placing its bar and grid on first use.</summary>
    public TableViewer EnsureTables()
    {
        if (Tables is not null)
        {
            return Tables;
        }
        TableViewer viewer = new();
        int bodyAt = Dock.Children.IndexOf(Body);
        Dock.Children.Insert(bodyAt >= 0 ? bodyAt : Dock.Children.Count, viewer.Header);
        Grid.SetColumn(viewer.Body, 2);
        Layout.Area.Children.Add(viewer.Body);
        Tables = viewer;
        return viewer;
    }

    private readonly Grid overConsole = new() { RowDefinitions = new RowDefinitions("*,0,0") };
    private readonly HairlineDivider consoleDivider = new(GridResizeDirection.Rows) { IsVisible = false };
    private readonly ContentControl consolePlace = new() { IsVisible = false };

    /// <summary>The console's and the editor's shares of the group's height, as last dragged.</summary>
    private (GridLength Editor, GridLength Console) shares = (new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));

    /// <summary>The results of the query console the group shows, under its SQL, while it shows one; else null.</summary>
    public Database.SqlConsoleView? Console => consolePlace.IsVisible ? consolePlace.Content as Database.SqlConsoleView : null;

    /// <summary>The view the group made for its consoles, shown or not; null before its first.</summary>
    public Database.SqlConsoleView? ConsoleMade => consolePlace.Content as Database.SqlConsoleView;

    /// <summary>Shows a console's results under the editor, or none for null, the divider staying where it was dragged.</summary>
    public void ShowConsole(Database.SqlConsoleView? view)
    {
        bool shows = view is not null;
        if (view is not null && consolePlace.Content != view)
        {
            consolePlace.Content = view;
        }
        if (shows == consolePlace.IsVisible)
        {
            return;
        }
        if (!shows)
        {
            shares = (overConsole.RowDefinitions[0].Height, overConsole.RowDefinitions[2].Height);
        }
        consoleDivider.IsVisible = consolePlace.IsVisible = shows;
        overConsole.RowDefinitions[0].Height = shows ? shares.Editor : new GridLength(1, GridUnitType.Star);
        overConsole.RowDefinitions[1].Height = new GridLength(shows ? 1 : 0);
        overConsole.RowDefinitions[2].Height = shows ? shares.Console : new GridLength(0);
    }

    /// <summary>What the strip offers at its end for the file shown (a preview's layouts, a designer's modes).</summary>
    public required DesignerTools Tools
    {
        get;
        init
        {
            field = value;
            Tabs.Tools.Children.AddRange(value.All);
        }
    }

    /// <summary>Whether this is the group the person works in; the others mark their open tab quieter.</summary>
    public bool IsCurrent
    {
        get => Tabs.IsCurrent;
        set => Tabs.IsCurrent = value;
    }

    /// <summary>Lets go of everything the group shows, as it goes or its window closes: its editor holds no file's text,
    /// colours or decorations after, and nothing of the window's holds it.</summary>
    public void Release()
    {
        if (released)
        {
            return;
        }
        released = true;
        Tabs.Clear();
        FindBar.Detach();
        NavigationBar.Show(null);
        foreach (FilePreview preview in Previews)
        {
            preview.IsVisible = false;
            preview.Follow(null, null, null);
        }
        PreviewAlone = null;
        ReleaseNotes.IsVisible = false;
        ReleaseNotes.Content = null;
        NotesShown = null;
        DatabasePlace.IsVisible = false;
        DatabasePlace.Content = null;
        DatabaseShown = null;
        Tables?.Hide();
        ConsoleMade?.Show(null);
        ShowConsole(null);
        consolePlace.Content = null;
        Blame.Show(null);
        RunMarks.Follow(null);
        Coverage.Show(null);
        Editor.IsVisible = false;
        Editor.Highlighter = null;
        Editor.SetGutterColumns([], []);
        Editor.Detach();
    }
}

/// <summary>The splits of the editor area: a tree of groups split right and down, drawn into <see cref="Surface"/>, one of
/// them the group worked in, and the hooks given to each one's editor. The window moves tabs; this keeps the tree and its
/// drawing.</summary>
public sealed class EditorSplits
{
    private readonly ContentControl splits = new();
    private readonly List<Action<EditorGroup>> hooks = [];

    public EditorSplits(EditorGroup first)
    {
        Root = new Leaf(first);
        Active = first;
        first.IsCurrent = true;
        Rebuild();
    }

    /// <summary>The splits as drawn, which the dock's centre holds.</summary>
    public Control Surface => splits;

    public Node Root { get; private set; }

    /// <summary>Runs for every group there is and every one a split makes, as wiring for its events: the hook is kept for
    /// the window's life, with all it holds, so a question of the groups there are now reads <see cref="Groups"/>.</summary>
    public void ForEachGroup(Action<EditorGroup> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        hooks.Add(hook);
        foreach (EditorGroup group in Groups)
        {
            hook(group);
        }
    }

    /// <summary>Runs for every group's editor there is and every one a split makes, as <see cref="ForEachGroup"/> does.</summary>
    public void ForEachEditor(Action<CodeEditor> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ForEachGroup(group => hook(group.Editor));
    }

    /// <summary>The group the person works in, whose tabs and editor the window's actions are on.</summary>
    public EditorGroup Active { get; private set; }

    /// <summary>Every group, in the tree's order (left to right, top to bottom).</summary>
    public IReadOnlyList<EditorGroup> Groups
    {
        get
        {
            List<EditorGroup> all = [];
            Root.AddTo(all);
            return all;
        }
    }

    /// <summary>Whether the editor area is split, so Unsplit has something to join.</summary>
    public bool IsSplit => Root is SplitNode;

    /// <summary>Marks a group as the one worked in.</summary>
    public void SetActive(EditorGroup group)
    {
        if (group == Active || !Groups.Contains(group))
        {
            return;
        }
        Active.IsCurrent = false;
        Active = group;
        group.IsCurrent = true;
    }

    /// <summary>Puts a new group beside one: right of it for <see cref="Orientation.Horizontal"/>, below for vertical. It is
    /// wired as every other is.</summary>
    public void Split(EditorGroup beside, EditorGroup created, Orientation orientation)
    {
        ArgumentNullException.ThrowIfNull(created);
        foreach (Action<EditorGroup> hook in hooks)
        {
            hook(created);
        }
        created.IsCurrent = false;
        Root = Root.Replace(beside, leaf => new SplitNode(orientation, leaf, new Leaf(created)));
        Rebuild();
    }

    /// <summary>Takes a group out, its neighbour taking its room; never the last.</summary>
    public void Remove(EditorGroup group)
    {
        if (!IsSplit || Root.Without(group) is not { } rest)
        {
            return;
        }
        Root = rest;
        if (Active == group)
        {
            Active = Groups[0];
            Active.IsCurrent = true;
        }
        group.IsCurrent = false;
        Take(group);
        Rebuild();
    }

    /// <summary>The groups Unsplit joins into a group: those of the split one of whose sides is the group's own, every other
    /// group for Unsplit All. The tree is left as it was until <see cref="Join"/>.</summary>
    public IReadOnlyList<EditorGroup> Joined(EditorGroup group, bool all)
    {
        Node joined = all ? Root : Sides(Root, group) ?? Root;
        List<EditorGroup> found = [];
        joined.AddTo(found);
        found.Remove(group);
        return found;
    }

    /// <summary>Unsplit: the split joined into the group's place (with <paramref name="all"/>, the whole tree), the group
    /// made the one worked in.</summary>
    public void Join(EditorGroup group, bool all)
    {
        Node joined = all ? Root : Sides(Root, group) ?? Root;
        List<EditorGroup> gone = [];
        joined.AddTo(gone);
        foreach (EditorGroup other in gone.Where(g => g != group))
        {
            other.IsCurrent = false;
            Take(other);
        }
        Root = Root.Replace(joined, new Leaf(group));
        Active.IsCurrent = false;
        Active = group;
        group.IsCurrent = true;
        Rebuild();
    }

    /// <summary>The group <paramref name="step"/> places on from the one worked in, round at the ends; null while not split.</summary>
    public EditorGroup? Step(int step)
    {
        IReadOnlyList<EditorGroup> all = Groups;
        if (all.Count < 2)
        {
            return null;
        }
        int at = all.ToList().IndexOf(Active);
        return all[(((at + step) % all.Count) + all.Count) % all.Count];
    }

    /// <summary>The group beside one in the tree's order, round at the end: Move to Opposite Group's.</summary>
    public EditorGroup? Opposite(EditorGroup group)
    {
        List<EditorGroup> all = [.. Groups];
        return all.Count < 2 ? null : all[(all.IndexOf(group) + 1) % all.Count];
    }

    /// <summary>The split whose one side holds a group's leaf: what Unsplit joins.</summary>
    private static Node? Sides(Node node, EditorGroup group) => node is SplitNode split
        ? split.First is Leaf first && first.Group == group || split.Second is Leaf second && second.Group == group
            ? split
            : Sides(split.First, group) ?? Sides(split.Second, group)
        : null;

    /// <summary>Draws the tree again, every group moved into its place in it.</summary>
    public void Rebuild()
    {
        foreach (EditorGroup group in Groups)
        {
            Take(group);
        }
        splits.Content = Build(Root);
    }

    /// <summary>Takes a group, and the line round it, out of where it was last drawn.</summary>
    private static void Take(EditorGroup group)
    {
        (group.Dock.Parent as Panel)?.Children.Remove(group.Dock);
        (group.Tabs.Edge.Parent as Panel)?.Children.Remove(group.Tabs.Edge);
    }

    private static Control Build(Node node)
    {
        if (node is Leaf leaf)
        {
            Take(leaf.Group);
            return new Panel { Classes = { StyleClasses.EditorPlace }, Children = { leaf.Group.Dock, leaf.Group.Tabs.Edge } };
        }
        SplitNode split = (SplitNode)node;
        bool across = split.Orientation == Orientation.Horizontal;
        Grid grid = across
            ? new Grid { ColumnDefinitions = new ColumnDefinitions("*,1,*") }
            : new Grid { RowDefinitions = new RowDefinitions("*,1,*") };
        Control first = Build(split.First);
        Control second = Build(split.Second);
        // Drawn again (a group gone elsewhere), a split keeps the share it was dragged to.
        double ratio = split.Ratio;
        split.Built = grid;
        if (across)
        {
            grid.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
            grid.ColumnDefinitions[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
        }
        else
        {
            grid.RowDefinitions[0].Height = new GridLength(ratio, GridUnitType.Star);
            grid.RowDefinitions[2].Height = new GridLength(1 - ratio, GridUnitType.Star);
        }
        Panels.Hold(grid, between =>
        {
            if (across)
            {
                grid.ColumnDefinitions[1].Width = new GridLength(between);
            }
            else
            {
                grid.RowDefinitions[1].Height = new GridLength(between);
            }
        });
        HairlineDivider divider = new(across ? GridResizeDirection.Columns : GridResizeDirection.Rows) { BetweenPanels = true };
        if (across)
        {
            Grid.SetColumn(second, 2);
            Grid.SetColumn(divider, 1);
        }
        else
        {
            Grid.SetRow(second, 2);
            Grid.SetRow(divider, 1);
        }
        grid.Children.Add(first);
        grid.Children.Add(divider);
        grid.Children.Add(second);
        return grid;
    }

    public abstract class Node
    {
        /// <summary>Adds its groups, in order, to a list.</summary>
        public abstract void AddTo(List<EditorGroup> groups);

        /// <summary>The tree with a group's leaf replaced by what a function makes of it.</summary>
        public abstract Node Replace(EditorGroup group, Func<Leaf, Node> with);

        /// <summary>The tree without a group's leaf, its sibling in its split's place; null when it was all.</summary>
        public abstract Node? Without(EditorGroup group);

        /// <summary>The tree with another node in one of its nodes' place.</summary>
        public Node Replace(Node target, Node with) => this == target ? with
            : this is SplitNode split ? new SplitNode(split.Orientation, split.First.Replace(target, with), split.Second.Replace(target, with)) { Ratio = split.Ratio }
            : this;
    }

    public sealed class Leaf(EditorGroup group) : Node
    {
        public EditorGroup Group { get; } = group;
        public override void AddTo(List<EditorGroup> groups) => groups.Add(Group);
        public override Node Replace(EditorGroup target, Func<Leaf, Node> with) => target == Group ? with(this) : this;
        public override Node? Without(EditorGroup target) => target == Group ? null : this;
    }

    public sealed class SplitNode(Orientation orientation, Node first, Node second) : Node
    {
        public Orientation Orientation { get; } = orientation;
        public Node First { get; } = first;
        public Node Second { get; } = second;

        /// <summary>The first part's share of the room: as dragged, once its grid is laid out.</summary>
        public double Ratio
        {
            get
            {
                if (Built is not { } grid)
                {
                    return ratio;
                }
                (double a, double b) = Orientation == Orientation.Horizontal
                    ? (grid.ColumnDefinitions[0].ActualWidth, grid.ColumnDefinitions[2].ActualWidth)
                    : (grid.RowDefinitions[0].ActualHeight, grid.RowDefinitions[2].ActualHeight);
                return a + b > 0 ? a / (a + b) : ratio;
            }
            init => ratio = value;
        }

        private readonly double ratio = 0.5;

        /// <summary>The grid this split was last drawn as.</summary>
        public Grid? Built { get; set; }

        public override void AddTo(List<EditorGroup> groups)
        {
            First.AddTo(groups);
            Second.AddTo(groups);
        }

        public override Node Replace(EditorGroup target, Func<Leaf, Node> with) =>
            new SplitNode(Orientation, First.Replace(target, with), Second.Replace(target, with)) { Ratio = Ratio };

        public override Node? Without(EditorGroup target)
        {
            Node? first = First.Without(target);
            Node? second = Second.Without(target);
            return first is null ? second : second is null ? first : new SplitNode(Orientation, first, second) { Ratio = Ratio };
        }
    }
}
