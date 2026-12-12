// After Passenger 72f86ac4 MainWindow.CodeMoves.cs (a choice of places at the caret): Go to Related's small list
// where a file has several related files, as other multi-target navigation here lists them.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Go to Related where several files stand related to the one shown: each by its name with its folder
/// under the open folder, Enter or a double-click going to the one chosen, Escape giving up.</summary>
public sealed class RelatedPopup : SearchPopup<string>
{
    private readonly IReadOnlyList<string> partners;
    private readonly string? folder;

    public RelatedPopup(IReadOnlyList<string> partners, string? folder)
        : base("Go to Related", "Go to Related", PopupFrame.Medium)
    {
        this.partners = partners;
        this.folder = folder;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        if (partners is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(partners, Query, p => Path.GetFileName(p), p => PathNames.Shown(p, folder)), "No related file matches");
    }

    protected override Control Row()
    {
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock where = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Classes = { StyleClasses.Muted },
        };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent, Spacing = Gaps.Normal };
        row.Children.Add(named);
        row.Children.Add(where);
        return row.Showing<string>(path =>
        {
            named.Text = Path.GetFileName(path);
            where.Text = PathNames.Shown(path, folder);
        });
    }
}
