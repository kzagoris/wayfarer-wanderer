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
/// match on it bold (<see cref="MarkedCode"/>), the line cut around its first match where it runs long; opening a
/// listed line goes to its next match on that line (Enter again, or double-click again, to the one after it, round;
/// Shift+Enter to the one before), so matches after the first on a line are reached too.</summary>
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
                OpenSelected(previous: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
        };
        ReusedRows.Use(list, MakeRow);

        Border header = FilterBar.Of(summary, Filter);
        rows.Over(Filter, list, () => OpenSelected());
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
        // A place given twice is listed and counted once: the summary counts what the rows show.
        matches = SearchLine.Deduped(usages);
        summary.Text = matches.Count == 0
            ? $"No usages found for {title}"
            : $"{FilesFound.Said(matches)} for {title}";
        rows.Use(SearchLine.Of(matches).Select(line => new Row(line, FileIndex.Shown(line.Path, workspaceRoot))));
        if (matches.Count > 0)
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

    /// <summary>Opens the selected line's next match (its previous, given true), round its matches: the row stands
    /// for every match on its line, so opening it again goes to the next one, and the last wraps to the first.</summary>
    public void OpenSelected(bool previous = false)
    {
        if (list.SelectedItem is Row row && row.Line.Matches.Count > 0)
        {
            int count = row.Line.Matches.Count;
            int at = previous
                ? (row.Opened - 1 + count) % count
                : (row.Opened + 1) % count;
            row.Opened = at;
            MatchChosen?.Invoke(this, row.Line.Matches[at]);
        }
    }

    /// <summary>Chooses the line holding a match in the list (Next and Previous Occurrence step here): its row,
    /// where the filter lets it through.</summary>
    public void Choose(SearchMatch match)
    {
        int at = rows.Shown.Select(r => r.Line).ToList().FindIndex(line => line.Matches.Contains(match));
        if (at >= 0)
        {
            list.SelectedIndex = at;
            list.ScrollIntoView(rows.Shown[at]);
        }
    }

    /// <summary>One line with matches: its line, its file as shown, what the filter looks for in it, and which of its
    /// matches was opened last (-1 for none yet).</summary>
    private sealed class Row(SearchLine line, string relativePath)
    {
        public SearchLine Line { get; } = line;

        public string RelativePath { get; } = relativePath;

        /// <summary>The match on the line last opened, by its place among the line's: the next opening goes after it.</summary>
        public int Opened { get; set; } = -1;

        public string Said => $"{RelativePath}:{Line.Line + 1}:{Line.First.Column + 1}  {Line.LineText.Trim()}";
    }
}
