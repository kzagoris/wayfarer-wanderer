// After Passenger 914d39e52 src/Passenger.App/MainWindow.History.cs (ShowBranchesAndTagsAsync) and Vcs/ChoicePopup.cs, MIT
// (notices/Passenger/LICENSE): a popup of its own over the branches and tags, as Wayfarer has no ChoicePopup.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The branches and tags to choose one of (Get from Branch or Tag…, Compare with Branch or Tag…): local branches,
/// the current one first, then the remotes', then tags,
/// each by its name with what it is beside it, narrowed as words are typed; Enter or a double-click takes the one chosen,
/// Escape gives up.</summary>
public sealed class RevisionsPopup : SearchPopup<BranchInfo>
{
    private readonly IReadOnlyList<BranchInfo> refs;

    public RevisionsPopup(string title, IReadOnlyList<BranchInfo> refs)
        : base(title, "Search branches and tags", PopupFrame.Medium)
    {
        this.refs = [.. refs.OrderBy(r => r.Kind switch { RefKind.Local => 0, RefKind.Remote => 1, _ => 2 }).ThenBy(r => !r.IsCurrent)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
        QueryChanged();
    }

    /// <summary>What a branch or tag is, as its row says beside its name.</summary>
    public static string KindOf(BranchInfo branch) => branch.Kind switch
    {
        RefKind.Local => branch.IsCurrent ? "Current branch" : "Local branch",
        RefKind.Remote => "Remote branch",
        _ => "Tag",
    };

    protected override void QueryChanged()
    {
        if (refs is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(refs, Query, r => r.Name, KindOf), "No branch or tag matches");
    }

    protected override Control Row()
    {
        RowIcon mark = new() { Margin = new Thickness(0, 0, Gaps.Small, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { mark, named, beside } };
        return row.Showing<BranchInfo>(branch =>
        {
            mark.DataKey = branch.Kind == RefKind.Tag ? IconKeys.Label : IconKeys.Branch;
            named.Text = branch.Name;
            beside.Text = KindOf(branch);
        });
    }
}
