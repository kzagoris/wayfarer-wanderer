// From Passenger 72f86ac4 src/Passenger.App/ToolWindows/PaneSplit.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>Two panes, a tool window's or an editor's and its file's own (a preview): side by side, and in a place narrow
/// and tall, as a side dock or the editors beside it are, the first over the second, where side by side would leave
/// neither room for its words. Each way keeps its own shares, which its divider moves. With no second pane the first
/// takes it all, no divider of its own standing in the tree.</summary>
public sealed class PaneSplit : Grid
{
    private readonly Control first;
    private Control? second;
    private readonly string across;
    private readonly string down;
    private readonly HairlineDivider beside = new(GridResizeDirection.Columns) { [ColumnProperty] = 1, [RowSpanProperty] = 3 };
    private readonly HairlineDivider under = new(GridResizeDirection.Rows) { [RowProperty] = 1, [ColumnSpanProperty] = 3, IsVisible = false };
    private bool stacked;

    /// <param name="first">The left pane, or the upper.</param>
    /// <param name="second">The right pane, or the lower; null for none yet.</param>
    /// <param name="across">Their columns side by side, the divider's between them ("2*,1,3*").</param>
    /// <param name="down">Their rows one over the other; those of <paramref name="across"/> by default.</param>
    public PaneSplit(Control first, Control? second, string across, string? down = null)
    {
        this.first = first;
        this.across = across;
        this.down = down ?? across;
        ColumnDefinitions = new ColumnDefinitions(across);
        RowDefinitions = new RowDefinitions(this.down);
        this.second = second;
        Children.AddRange(second is null ? [first] : [first, beside, under, second]);
        Lay();
    }

    /// <summary>The right pane, or the lower; null while the first stands alone. One coming where none was takes the first
    /// shares again; one in another's place keeps the shares its divider moved.</summary>
    public Control? Second
    {
        get => second;
        set
        {
            if (value == second)
            {
                return;
            }
            if (second is not null)
            {
                Children.Remove(second);
            }
            else
            {
                ColumnDefinitions = new ColumnDefinitions(across);
                RowDefinitions = new RowDefinitions(down);
                Children.AddRange([beside, under]);
            }
            second = value;
            if (value is not null)
            {
                Children.Add(value);
            }
            else
            {
                Children.RemoveAll([beside, under]);
            }
            Lay();
        }
    }

    /// <summary>Whether the first pane is a side panel beside the second, which holds the view's own work (the Git window's
    /// branches beside its log): what is given the view's keys, and Find's, is the second's before it (<see cref="MainFirst"/>).</summary>
    public bool FirstAside { get; init; }

    /// <summary>Whether a part of a view with no split stands before its own work as a side panel does (the Commit window's
    /// files over its message): first in Tab's order, and after the rest in <see cref="MainFirst"/>'s.</summary>
    public static readonly AttachedProperty<bool> AsideProperty = AvaloniaProperty.RegisterAttached<PaneSplit, Control, bool>("Aside");

    /// <summary>Controls in their order, those of a side panel (<see cref="FirstAside"/>, <see cref="AsideProperty"/>) after
    /// the rest, so a view's keys and Find's go to its own work before a panel beside it.</summary>
    public static IEnumerable<T> MainFirst<T>(IEnumerable<T> controls) where T : Visual =>
        controls.OrderBy(control => control.GetVisualAncestors().Any(above => above is PaneSplit { FirstAside: true } split ? split.first.IsVisualAncestorOf(control) : above.GetValue(AsideProperty)));

    /// <summary>Whether the panes stand one over the other.</summary>
    public bool IsStacked => stacked;

    /// <summary>The divider between the panes as they stand.</summary>
    public HairlineDivider Divider => stacked ? under : beside;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ToolLayout.Stacks(availableSize.Width, availableSize.Height) != stacked)
        {
            stacked = !stacked;
            Lay();
        }
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Each pane in its place and the divider between them as they stand, or the first alone over every cell.</summary>
    private void Lay()
    {
        beside.IsVisible = second is not null && !stacked;
        under.IsVisible = second is not null && stacked;
        Place(first, 0, second is null);
        if (second is not null)
        {
            Place(second, 2, alone: false);
        }
    }

    /// <summary>A pane in its column and every row, or its row and every column; alone, in every one.</summary>
    private void Place(Control pane, int at, bool alone)
    {
        bool rows = stacked || alone;
        bool columns = !stacked || alone;
        SetColumn(pane, rows ? 0 : at);
        SetColumnSpan(pane, rows ? 3 : 1);
        SetRow(pane, columns ? 0 : at);
        SetRowSpan(pane, columns ? 3 : 1);
    }
}
