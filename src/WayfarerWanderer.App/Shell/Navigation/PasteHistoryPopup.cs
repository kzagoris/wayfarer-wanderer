// From Passenger 914d39e52 src/Passenger.App/MainWindow.Clipboard.cs (its ChoicePopup of the texts copied), MIT
// (notices/Passenger/LICENSE): English literals; a search popup of its own, each text by its first line in the code's look
// with how many lines it has.
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Paste from History: the texts copied, newest first, each by its first line in the code's look and how many lines
/// it has, narrowed as words are typed (any of its text); Enter or a double-click pastes the one chosen, Escape leaves.</summary>
public sealed class PasteHistoryPopup : SearchPopup<CopiedEntry>
{
    private readonly IReadOnlyList<CopiedEntry> all;

    public PasteHistoryPopup(IReadOnlyList<CopiedEntry> copied)
        : base("Paste from History", "Search the texts copied", PopupFrame.Wide)
    {
        all = copied;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        // Called by the base's constructor's text before the texts are given.
        if (all is null)
        {
            return;
        }
        string typed = Query.Trim();
        Show(typed.Length == 0 ? all : [.. all.Where(c => c.Text.Contains(typed, StringComparison.OrdinalIgnoreCase))],
            all.Count == 0 ? "Nothing has been copied yet" : "No text copied has those words");
    }

    /// <summary>A text's row: its first line in the code's font, then how many lines it has, muted.</summary>
    protected override Control Row()
    {
        TextBlock text = new()
        {
            Classes = { StyleClasses.Code },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextBlock lines = ListRow.DetailText();
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = new Thickness(Gaps.Normal, 0), Children = { text, lines } };
        return row.Showing<CopiedEntry>(entry =>
        {
            text.Text = entry.FirstLine;
            int count = entry.LineCount;
            lines.Text = count > 1 ? string.Create(CultureInfo.InvariantCulture, $"{count} lines") : string.Empty;
            ToolTip.SetTip(row, entry.Text.Length > 2000 ? entry.Text[..2000] + "…" : entry.Text);
        });
    }
}
