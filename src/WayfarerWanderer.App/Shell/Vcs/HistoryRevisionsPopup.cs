// After Passenger d2808f43b src/Passenger.App/MainWindow.History.cs (ShowCompareWithRevisionAsync) and Vcs/ChoicePopup.cs,
// MIT (notices/Passenger/LICENSE): a popup of its own over a file's commits, as Wayfarer has no ChoicePopup.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>Compare with Revision…: a file's commits, newest first, each by its subject with its short hash, author and
/// time beside it, narrowed as words are typed; Enter or a double-click takes the one chosen, Escape gives up.</summary>
public sealed class HistoryRevisionsPopup : Navigation.SearchPopup<HistoryCommit>
{
    private readonly IReadOnlyList<HistoryCommit> history;
    private readonly string none;

    /// <param name="none">What the popup says with no commit to list at all.</param>
    public HistoryRevisionsPopup(string title, IReadOnlyList<HistoryCommit> history, string none)
        : base(title, "Search by message, author or hash", PopupFrame.Medium)
    {
        this.history = history;
        this.none = none;
        QueryChanged();
    }

    /// <summary>What a commit's row says beside its subject.</summary>
    public static string DetailOf(HistoryCommit revision) =>
        $"{revision.Commit.Short}  {revision.Commit.Author}  {Moments.Said(revision.Commit.Time, MomentParts.Recent)}";

    protected override void QueryChanged()
    {
        if (history is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(history, Query, h => h.Commit.Subject, DetailOf), history.Count == 0 ? none : "No revision matches");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { named, beside } };
        return row.Showing<HistoryCommit>(revision =>
        {
            named.Text = revision.Commit.Subject;
            beside.Text = DetailOf(revision);
        });
    }
}
