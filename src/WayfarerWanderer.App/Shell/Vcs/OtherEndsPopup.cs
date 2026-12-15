// After Passenger df7b99fc src/Passenger.App/MainWindow.Vcs.cs (GoToOtherEnd) and Vcs/ChoicePopup.cs, MIT
// (notices/Passenger/LICENSE): a popup of its own over the commits, as Wayfarer has no ChoicePopup.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>A commit at the other end of a line the Git log's graph cuts short: <see cref="Commit"/> is null for one
/// further down than the log has read.</summary>
public sealed record OtherEnd(string Hash, CommitInfo? Commit)
{
    /// <summary>The commit as a row names it: its subject, else its short hash.</summary>
    public string Named => Commit?.Subject ?? GitHashes.Short(Hash);

    public string Detail => Commit is { } read ? $"{read.Short} {read.Author}, {Moments.Said(read.Time, MomentParts.Recent)}" : string.Empty;
}

/// <summary>Go to the Line's Other End where several of the chosen commit's lines are cut short: the commits they lead to,
/// narrowed as words are typed; Enter or a double-click goes to the one chosen, Escape gives up.</summary>
public sealed class OtherEndsPopup : Navigation.SearchPopup<OtherEnd>
{
    private readonly IReadOnlyList<OtherEnd> ends;

    public OtherEndsPopup(string title, IReadOnlyList<OtherEnd> ends)
        : base(title, "Search by message, author or hash", PopupFrame.Medium)
    {
        this.ends = ends;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (ends is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(ends, Query, e => e.Named, e => e.Detail), "No commit matches");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { named, beside } };
        return row.Showing<OtherEnd>(end =>
        {
            named.Text = end.Named;
            beside.Text = end.Detail;
        });
    }
}
