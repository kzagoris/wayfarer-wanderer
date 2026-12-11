// After Passenger 72f86ac4 MainWindow.CodeMoves.cs (Unwrap's choice at the caret), MIT (notices/Passenger/LICENSE):
// a popup of its own over the statements that can be taken out, as Wayfarer has no choice-at-caret list.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Unwrap where several statements hold the caret: each that can be taken out, innermost first, by the
/// words it begins with; Enter or a double-click takes the one chosen out, Escape gives up.</summary>
public sealed class UnwrapPopup : SearchPopup<CodeStructure.UnwrapChoice>
{
    private readonly IReadOnlyList<CodeStructure.UnwrapChoice> choices;

    public UnwrapPopup(IReadOnlyList<CodeStructure.UnwrapChoice> choices)
        : base("Unwrap", "Unwrap", PopupFrame.Medium)
    {
        this.choices = choices;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (choices is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(choices, Query, c => c.Header, c => c.Header), "Nothing to unwrap here");
    }

    protected override Control Row()
    {
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        return row.Showing<CodeStructure.UnwrapChoice>(choice => named.Text = choice.Header);
    }
}
