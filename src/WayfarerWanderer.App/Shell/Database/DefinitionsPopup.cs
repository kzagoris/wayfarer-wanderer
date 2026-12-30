// After Passenger 4d318cec2 src/Passenger.App/MainWindow.Database.cs (ShowSqlDefinitionAsync) and Vcs/ChoicePopup.cs
// (MIT, notices/Passenger/LICENSE): a popup of its own over the objects a name denotes, as Wayfarer has no ChoicePopup.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Go to Declaration in SQL, of a name several objects have: each with its schema, narrowed as words are typed;
/// the one chosen has its definition shown, Escape gives up.</summary>
internal sealed class DefinitionsPopup : Navigation.SearchPopup<DatabaseObjectRef>
{
    private readonly IReadOnlyList<DatabaseObjectRef> matches;

    public DefinitionsPopup(IReadOnlyList<DatabaseObjectRef> matches)
        : base("Go to Declaration", "Search objects", PopupFrame.Medium)
    {
        this.matches = matches;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (matches is not null)
        {
            Show(FuzzyMatch.Narrowed(matches, Query, m => m.ToString(), m => m.ToString()), "No object matches");
        }
    }

    protected override Control Row()
    {
        TextBlock kind = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(kind);
        return row.Showing<DatabaseObjectRef>(match =>
        {
            named.Text = match.ToString();
            kind.Text = match.Detail.Length > 0 ? match.Detail : match.Kind.ToString().ToLowerInvariant();
        });
    }
}
