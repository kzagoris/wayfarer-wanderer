// From Passenger 91ab762a src/Passenger.App/Settings/ListTable.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>A Settings list a person takes names off (the folders agents join unasked), edited in place as every such table
/// is (<see cref="EditableTable"/>): a row a name, cut in its middle where it is long, and a × that takes it off; a name
/// the list keeps whatever is done first, its × greyed saying why; and where it lists none, a muted line saying so in place
/// of rows.</summary>
public sealed class ListTable : EditableTable
{
    /// <summary>One name's row: the name, its ×, whether the list keeps it whatever is done, and the row as shown.</summary>
    public sealed record Row(string Name, Button Remove, bool Kept, Border View);

    private readonly List<Row> rows = [];
    private readonly string removeTip;
    private readonly string? none;

    /// <param name="column">The title of its column of names.</param>
    /// <param name="removeTip">The tip and name of a row's ×.</param>
    /// <param name="none">What it says while it lists no name; null for a list that always has one.</param>
    public ListTable(string column, string removeTip, string? none = null)
        : base("*,36", [column, string.Empty])
    {
        this.removeTip = removeTip;
        this.none = none;
    }

    public IReadOnlyList<Row> Rows => rows;

    /// <summary>The names a person may take off, as the rows have them.</summary>
    public IReadOnlyList<string> Names => [.. rows.Where(r => !r.Kept).Select(r => r.Name)];

    /// <summary>The row of a name, or null where it has none.</summary>
    public Row? Of(string name) => rows.FirstOrDefault(r => Passenger.Core.PathNames.Same(r.Name, name));

    /// <summary>The rows of the names kept whatever is done, each with why its × is greyed, then of those a person may take
    /// off, without raising <see cref="EditableTable.Changed"/>.</summary>
    public void Set(IReadOnlyList<(string Name, string Why)> kept, IReadOnlyList<string> names) => Setting(() =>
    {
        rows.Clear();
        Table.Children.Clear();
        foreach ((string name, string why) in kept)
        {
            Add(name, why);
        }
        foreach (string name in names)
        {
            Add(name, null);
        }
        SayInstead(rows.Count == 0 ? none : null);
    });

    /// <summary>A name's row, kept with its × greyed where <paramref name="keptWhy"/> says why.</summary>
    private void Add(string name, string? keptWhy)
    {
        TextBlock said = new() { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Normal, 0), TextTrimming = TextTrimming.PathSegmentEllipsis };
        ToolTip.SetTip(said, name);
        Button remove = ToolButtons.Glyph(IconKeys.Close, removeTip);
        remove.VerticalAlignment = VerticalAlignment.Center;
        Border view = Ruled(said, remove);
        Row row = new(name, remove, keptWhy is not null, view);
        rows.Add(row);
        Table.Children.Add(view);
        if (keptWhy is not null)
        {
            remove.IsEnabled = false;
            ToolTip.SetShowOnDisabled(remove, true);
            ToolTip.SetTip(remove, keptWhy);
            return;
        }
        remove.Click += (_, _) =>
        {
            rows.Remove(row);
            Table.Children.Remove(view);
            SayInstead(rows.Count == 0 ? none : null);
            Tell();
        };
    }
}
