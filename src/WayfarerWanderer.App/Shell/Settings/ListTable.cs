// From Passenger 3639bfb3b src/Passenger.App/Settings/ListTable.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>A Settings list a person takes names off (the folders agents join unasked, the tools they use unasked), edited in place as every such table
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
    /// off, each shown as itself or as the words <paramref name="naming"/> gives it over the path it is about, without raising <see cref="EditableTable.Changed"/>.</summary>
    public void Set(IReadOnlyList<(string Name, string Why)> kept, IReadOnlyList<string> names, Func<string, (string Words, string Path)>? naming = null) => Setting(() =>
    {
        rows.Clear();
        Table.Children.Clear();
        foreach ((string name, string why) in kept)
        {
            Add(name, why, naming?.Invoke(name));
        }
        foreach (string name in names)
        {
            Add(name, null, naming?.Invoke(name));
        }
        SayInstead(rows.Count == 0 ? none : null);
    });

    /// <summary>A name's row, kept with its × greyed where <paramref name="keptWhy"/> says why, its words over its path where <paramref name="shown"/> gives them.</summary>
    private void Add(string name, string? keptWhy, (string Words, string Path)? shown)
    {
        TextBlock path = new() { Text = shown?.Path ?? name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = PathTrimming.LastNames };
        Control said = path;
        if (shown is { } both)
        {
            path.Classes.Add(StyleClasses.Muted);
            // The words on a line of their own, so a long path never cuts them away.
            said = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = both.Words, TextTrimming = TextTrimming.CharacterEllipsis }, path } };
            ToolTip.SetTip(said, both.Path);
        }
        said.Margin = new Thickness(Gaps.Normal, shown is null ? 0 : Gaps.Tight);
        Button remove = Remover(removeTip);
        if (keptWhy is not null)
        {
            remove.IsEnabled = false;
            ToolTip.SetShowOnDisabled(remove, true);
            ToolTip.SetTip(remove, keptWhy);
        }
        Border view = Ruled(said, remove);
        Row row = new(name, remove, keptWhy is not null, view);
        rows.Add(row);
        Table.Children.Add(view);
        if (row.Kept)
        {
            return;
        }
        remove.Click += (_, _) =>
        {
            rows.Remove(row);
            TakeOut(view);
            SayInstead(rows.Count == 0 ? none : null);
            Tell();
        };
    }
}
