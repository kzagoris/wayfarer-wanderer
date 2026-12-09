// After Passenger 914d39e52 src/Passenger.App/MainWindow.Vcs.cs (ShowCommitMessageHistory) and Vcs/ChoicePopup.cs, MIT
// (notices/Passenger/LICENSE): a popup of its own over the messages, as Wayfarer has no ChoicePopup.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>Commit Message History: the messages committed in the repository, newest first, each by its first line with how
/// many more it has beside it, narrowed as words are typed; Enter or a double-click takes the one chosen whole into the
/// Commit window's message, Escape gives up.</summary>
public sealed class MessageHistoryPopup : SearchPopup<string>
{
    private readonly IReadOnlyList<string> messages;

    public MessageHistoryPopup(IReadOnlyList<string> messages)
        : base("Commit Message History", "Search the messages", PopupFrame.Medium)
    {
        this.messages = messages;
        QueryChanged();
    }

    /// <summary>A message's first line, as its row shows it.</summary>
    public static string FirstLine(string message) => message.Split('\n', 2)[0].TrimEnd('\r');

    /// <summary>What a message's row says beside its first line: how many lines more it has, if any.</summary>
    public static string More(string message) => message.Split('\n').Length - 1 is int more and > 0 ? Plural.Of(more, "more line") : string.Empty;

    protected override void QueryChanged()
    {
        if (messages is null)
        {
            return;
        }
        Show(FuzzyMatch.Narrowed(messages, Query, FirstLine, m => m), "No message matches");
    }

    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(beside);
        return row.Showing<string>(message =>
        {
            named.Text = FirstLine(message);
            beside.Text = More(message);
            ToolTip.SetTip(row, message);
        });
    }
}
