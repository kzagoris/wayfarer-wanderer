using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App;

/// <summary>The Find tool window: keeps Find in Files results when Settings keeps them in the Find window, so each match
/// can be visited without running the search again, narrowed by its filter. A line with matches is listed once, every
/// match on it bold (<see cref="MarkedCode"/>), the line cut around its first match where it runs long.</summary>
public sealed class FindToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
    private string? workspaceRoot;
    private IReadOnlyList<SearchMatch> matches = [];
    private readonly FilteredRows<Row> rows = new(row => row.Said);

    /// <summary>The filter over the list, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter results");

    public FindToolWindow()
    {
        summary.Text = "No search results yet.";
        list.DoubleTapped += (_, _) => OpenSelected();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };
        ReusedRows.Use(list, MakeRow);

        Border header = FilterBar.Of(summary, Filter);
        rows.Over(Filter, list, OpenSelected);
        Content = new DockPanel { Children = { header, list } };
    }

    /// <summary>A line's row: its code around its first match, every match on it bold, and where it is, kept whole.</summary>
    private static Control MakeRow()
    {
        MarkedCode code = new();
        // A usage is heard by its line, after its place.
        ReusedRows.Names(code.Words);
        TextBlock where = ListRow.DetailText();
        ShrinkingRow.SetKeepsWidth(where, true);
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { code.Words, where } };
        return row.Showing<Row>(shown =>
        {
            code.Show(shown.Line.LineText, shown.Line.Places);
            where.Text = $"{shown.RelativePath}:{shown.Line.Line + 1}";
            ToolTip.SetTip(row, shown.Line.Path);
        });
    }

    public event EventHandler<SearchMatch>? MatchChosen;

    public IReadOnlyList<SearchMatch> Matches => matches;

    public string Summary => summary.Text ?? string.Empty;

    /// <summary>The matches the filter lets through, as the list shows them (a line's first match).</summary>
    public IEnumerable<SearchMatch> Shown => rows.Shown.Select(r => r.Line.First);

    public void Show(string query, FilesFound found, string? root)
    {
        workspaceRoot = root;
        matches = found.Matches;
        summary.Text = found.Matches.Count == 0
            ? $"No matches for '{query}'"
            : $"{found.Said(Path.GetFileName)} for '{query}'";
        rows.Use(SearchLine.Of(found.Matches).Select(line => new Row(line, FileIndex.Shown(line.Path, workspaceRoot))));
        if (found.Matches.Count > 0)
        {
            list.SelectedIndex = 0;
        }
    }

    public void ShowUsages(string title, IReadOnlyList<SearchMatch> usages, string? root)
    {
        workspaceRoot = root;
        matches = usages;
        summary.Text = usages.Count == 0
            ? $"No usages found for {title}"
            : $"{FilesFound.Said(usages)} for {title}";
        rows.Use(SearchLine.Of(usages).Select(line => new Row(line, FileIndex.Shown(line.Path, workspaceRoot))));
        if (usages.Count > 0)
        {
            list.SelectedIndex = 0;
        }
    }

    public void Reset()
    {
        matches = [];
        summary.Text = "No search results yet.";
        rows.Use([]);
    }

    public void OpenSelected()
    {
        if (list.SelectedItem is Row row)
        {
            MatchChosen?.Invoke(this, row.Line.First);
        }
    }

    /// <summary>One line with matches: its line, its file as shown, and what the filter looks for in it.</summary>
    private sealed record Row(SearchLine Line, string RelativePath)
    {
        public string Said => $"{RelativePath}:{Line.Line + 1}:{Line.First.Column + 1}  {Line.LineText.Trim()}";
    }
}
