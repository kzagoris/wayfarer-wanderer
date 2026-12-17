// From Passenger 914d39e52 src/Passenger.App/Editors/EditorFrame.cs and EditorArea.cs, MIT (notices/Passenger/LICENSE):
// the main window's tree of splits and its groups (Split, StepSplit, Unsplit, a group with no tab collapsed, the group
// worked in); without editor windows, dragged tabs and their drop zones, and without keeping the layout for the next
// start (Wayfarer opens a folder on no tabs). A group here is a tab strip and a body: the window's one editor, with its
// navigation bar, find bar and designers, stands in the group worked in, and every other group shows its file in an
// editor of its own until it is worked in (EditorWindow.Splits).
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>One group of tabs among the splits: its strip, and the body under it that shows the file of its active tab.</summary>
public sealed class EditorGroup
{
    public EditorGroup(EditorTabs tabs)
    {
        Tabs = tabs;
        Dock = new EditorDock(tabs) { Children = { tabs.TabStrip, Body } };
    }

    /// <summary>The group's tab strip, which keeps each tab's carets and scroll.</summary>
    public EditorTabs Tabs { get; }

    /// <summary>The strip docked over the body (and, in the group worked in, the navigation and find bars between them).</summary>
    public EditorDock Dock { get; }

    /// <summary>Where the group's file shows: the window's editor in the group worked in, else <see cref="Resting"/>.</summary>
    public Panel Body { get; } = new();

    /// <summary>The editor showing the group's file while another group is worked in; null in the group worked in.</summary>
    public CodeEditor? Resting { get; set; }

    /// <summary>A read-only preview (release notes) showing the group's tab while another group is worked in; null otherwise.</summary>
    public Control? RestingPreview { get; set; }

    /// <summary>A still copy of the navigation bar over <see cref="Resting"/>, where the bar would show for its file, so
    /// the code stands where it does as the bar moves to the group worked in; null otherwise.</summary>
    public Control? RestingBar { get; set; }

    /// <summary>Whether this is the group the person works in; the others mark their open tab quieter.</summary>
    public bool IsCurrent
    {
        get => Tabs.IsCurrent;
        set => Tabs.IsCurrent = value;
    }
}

/// <summary>The splits of the editor area: a tree of groups split right and down, drawn into <see cref="Surface"/>, one of
/// them the group worked in. The window moves tabs and editors; this keeps the tree and its drawing.</summary>
public sealed class EditorSplits
{
    private readonly ContentControl splits = new();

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

    /// <summary>The group the person works in, whose tabs the window's tab actions and editor follow.</summary>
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

    /// <summary>Marks a group as the one worked in; the window moves its editor there.</summary>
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

    /// <summary>Puts a new group beside one: right of it for <see cref="Orientation.Horizontal"/>, below for vertical.</summary>
    public void Split(EditorGroup beside, EditorGroup created, Orientation orientation)
    {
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
        (group.Dock.Parent as Panel)?.Children.Remove(group.Dock);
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
            (other.Dock.Parent as Panel)?.Children.Remove(other.Dock);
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
            (group.Dock.Parent as Panel)?.Children.Remove(group.Dock);
        }
        splits.Content = Build(Root);
    }

    private static Control Build(Node node)
    {
        if (node is Leaf leaf)
        {
            (leaf.Group.Dock.Parent as Panel)?.Children.Remove(leaf.Group.Dock);
            return new Panel { Children = { leaf.Group.Dock } };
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
        HairlineDivider divider = new(across ? GridResizeDirection.Columns : GridResizeDirection.Rows);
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
