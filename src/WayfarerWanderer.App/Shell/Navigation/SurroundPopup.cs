// After Passenger 72f86ac4 MainWindow.CodeMoves.cs's Surround With list (MIT, notices/Passenger/LICENSE):
// a popup of its own over the surround templates, as Wayfarer has no choice-at-caret list.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Surround With: the templates that fit the code chosen (or the caret's statement), each by its
/// description with its digit beside it where it has one, narrowed as words are typed; Enter or a double-click
/// takes the one chosen around the code, Escape gives up.</summary>
public sealed class SurroundPopup : SearchPopup<LiveTemplate>
{
    private readonly IReadOnlyList<LiveTemplate> templates;

    public SurroundPopup(IReadOnlyList<LiveTemplate> templates)
        : base("Surround With", "Surround with", PopupFrame.Medium)
    {
        this.templates = templates;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (templates is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(templates, Query, t => t.Description, t => t.Abbreviation), "Nothing to surround with here");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(beside);
        return row.Showing<LiveTemplate>(template =>
        {
            named.Text = template.Mnemonic is { } digit ? $"{template.Description} ({digit})" : template.Description;
            beside.Text = template.Abbreviation;
        });
    }
}
