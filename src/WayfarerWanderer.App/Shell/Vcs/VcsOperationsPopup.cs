// After Passenger 72f86ac4 MainWindow.Vcs.cs (ShowVcsOperations) and Vcs/ChoicePopup.cs (MIT,
// notices/Passenger/LICENSE): a popup of its own over the Git menu's actions, as Wayfarer has no quick-list popup.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>VCS Operations: the Git menu's actions that can run where it was asked, in the menu's order with
/// their keys, in a popup narrowed as words are typed; the one chosen runs there, Escape gives up.</summary>
public sealed class VcsOperationsPopup : Navigation.SearchPopup<IdeAction>
{
    private readonly IReadOnlyList<IdeAction> operations;
    private readonly Func<string, string?> shortcutOf;

    public VcsOperationsPopup(IReadOnlyList<IdeAction> operations, Func<string, string?> shortcutOf)
        : base("VCS Operations", "Search Git actions", PopupFrame.Medium)
    {
        this.operations = operations;
        this.shortcutOf = shortcutOf;
        QueryChanged();
    }

    /// <summary>The operations offered, for tests.</summary>
    public IReadOnlyList<IdeAction> Operations => operations;

    protected override void QueryChanged()
    {
        if (operations is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(operations, Query, a => a.Title, a => a.Title + " " + string.Join(' ', a.Words)), "No Git action matches");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(beside);
        return row.Showing<IdeAction>(operation =>
        {
            named.Text = operation.Title;
            beside.Text = shortcutOf(operation.Id) ?? string.Empty;
        });
    }
}
