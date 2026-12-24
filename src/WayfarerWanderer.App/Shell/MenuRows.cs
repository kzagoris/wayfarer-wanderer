// From Passenger 35a127417 src/Passenger.App/MenuRows.cs, MIT (notices/Passenger/LICENSE): an item holds a name by its
// words and keys (HoldsName), as Wayfarer's titles are plain strings.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace WayfarerWanderer.App.Shell;

/// <summary>A menu's items one under another, the menu as wide as they and their keys need, up to what its window or its
/// screen gives it. An item holding a name, which may be of any length, asks for <see cref="NamedMost"/> at most, its words
/// giving way in what the menu then has (<see cref="MenuTrimming"/>). Where the room is less than Wayfarer's own words and
/// the keys need, the keys end sooner, in every item alike, before any of those words do.</summary>
public sealed class MenuRows : StackPanel
{
    /// <summary>The widest a menu's items stand for a name one of them holds.</summary>
    public static readonly StyledProperty<double> NamedMostProperty = AvaloniaProperty.Register<MenuRows, double>(nameof(NamedMost), double.PositiveInfinity);

    static MenuRows() => AffectsMeasure<MenuRows>(NamedMostProperty);

    public double NamedMost
    {
        get => GetValue(NamedMostProperty);
        set => SetValue(NamedMostProperty, value);
    }

    /// <summary>The widest any item's keys want to be, read while nothing holds them.</summary>
    private double keysWhole;

    /// <summary>What holds the items' keys, in a room too narrow for the items.</summary>
    private double keysMost = double.PositiveInfinity;

    protected override Size MeasureOverride(Size availableSize)
    {
        double needed = 0;
        double named = 0;
        foreach (Control row in Children)
        {
            row.Measure(Size.Infinity);
            if (HoldsName(row))
            {
                named = Math.Max(named, row.DesiredSize.Width);
            }
            else
            {
                needed = Math.Max(needed, row.DesiredSize.Width);
            }
        }
        double height = 0;
        double width = HoldKeys(availableSize.Width) ? availableSize.Width : Math.Min(availableSize.Width, Math.Max(needed, Math.Min(named, NamedMost)));
        foreach (Control row in Children)
        {
            RoomGiven.Measure(row, width, double.PositiveInfinity);
            height += row.DesiredSize.Height;
        }
        return new Size(width, height);
    }

    /// <summary>Holds every item's keys to what the longest title of Wayfarer's own leaves them in a room too narrow for both,
    /// whether it is: reckoned from what the parts of the items ask, each just measured with no bound, as the columns the
    /// items share are only as wide as those parts once a layout is done.</summary>
    private bool HoldKeys(double room)
    {
        double title = 0;
        double around = 0;
        Dictionary<int, double> columns = [];
        List<TextBlock> keys = [];
        foreach (MenuItem item in Children.OfType<MenuItem>())
        {
            if (item.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(part => part.Name == "PART_HeaderPresenter") is not { } words || words.GetVisualParent() is not Grid parts)
            {
                continue;
            }
            title = HoldsName(item) ? title : Math.Max(title, words.DesiredSize.Width);
            around = Math.Max(around, item.Margin.Left + item.Margin.Right + item.Padding.Left + item.Padding.Right);
            foreach (Control part in parts.Children.Where(part => part != words))
            {
                if (part is TextBlock { Name: "PART_InputGestureText" } shown)
                {
                    keys.Add(shown);
                    continue;
                }
                columns[Grid.GetColumn(part)] = Math.Max(columns.GetValueOrDefault(Grid.GetColumn(part)), part.DesiredSize.Width);
            }
        }
        if (double.IsInfinity(keysMost))
        {
            keysWhole = keys.Select(shown => shown.DesiredSize.Width).DefaultIfEmpty(0).Max();
        }
        double left = room - around - columns.Values.Sum() - title;
        double margin = keys.Select(shown => shown.Margin.Left + shown.Margin.Right).DefaultIfEmpty(0).Max();
        keysMost = keysWhole > 0 && left < keysWhole ? Math.Max(0, Math.Floor(left - margin)) : double.PositiveInfinity;
        foreach (TextBlock shown in keys)
        {
            shown.MaxWidth = keysMost;
        }
        return !double.IsInfinity(keysMost);
    }

    /// <summary>Whether an item's words may hold a name (a file's, a branch's, a configuration's) rather than being a
    /// command's alone, once it has been measured: a command's title quotes any name in it, and what shows no keys may be a
    /// name itself.</summary>
    public static bool HoldsName(Control row) =>
        row is MenuItem item && (item.Header is not string title || title.Contains('\'', StringComparison.Ordinal) || KeysOf(item) is not { Text.Length: > 0 });

    private static TextBlock? KeysOf(MenuItem item) => item.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(part => part.Name == "PART_InputGestureText");
}
