// After Passenger 914d39e52 src/Passenger.App/MainWindow.LocalHistory.cs (ShowRecentChangesAsync) and Vcs/ChoicePopup.cs,
// MIT (notices/Passenger/LICENSE): a popup of its own over the change sets, as Wayfarer has no ChoicePopup.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.History;

/// <summary>Recent Changes: the open folder's change sets, newest first, each by its title with when it was beside it,
/// narrowed as words are typed; Enter or a double-click opens the one chosen in the project's history.</summary>
public sealed class RecentChangesPopup : SearchPopup<HistoryRow>
{
    private readonly IReadOnlyList<HistoryRow> changes;

    public RecentChangesPopup(IReadOnlyList<HistoryRow> changes)
        : base("Recent Changes", "Search by name", PopupFrame.Medium)
    {
        this.changes = changes;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (changes is null)
        {
            return;
        }
        Show(Query.Trim().Length == 0 ? changes : FuzzyMatch.Narrowed(changes, Query, r => r.Title, r => string.Join(" ", r.Files.Select(Path.GetFileName))), "There are no changes");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(beside);
        return row.Showing<HistoryRow>(change =>
        {
            named.Text = change.Title;
            beside.Text = Moments.Said(change.Time, MomentParts.Recent);
            ToolTip.SetTip(row, string.Join('\n', change.Files.Take(10).Select(Path.GetFileName)));
        });
    }
}
