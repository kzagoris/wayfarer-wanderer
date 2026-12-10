// From Passenger 914d39e52 src/Passenger.App/MainWindow.Clipboard.cs, MIT (notices/Passenger/LICENSE): the texts copied
// kept apart from the window, in a class of their own; a text too long to keep is not.
namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>A text copied or cut, and whether it was whole lines (pasted above the caret's line, as Paste pastes them).</summary>
public sealed record CopiedEntry(string Text, bool WholeLines)
{
    /// <summary>Its first line with words on it, trimmed, as its row names it.</summary>
    public string FirstLine => Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;

    /// <summary>How many lines it has.</summary>
    public int LineCount => Text.TrimEnd('\n', '\r').Count(c => c == '\n') + 1;
}

/// <summary>The texts copied and cut in the window's editors, newest first, each once (a text copied again goes first), at
/// most <see cref="Most"/>, which Paste from History offers. A blank text, or one longer than <see cref="LongestKept"/>, is
/// not kept.</summary>
public sealed class ClipboardHistory
{
    /// <summary>How many texts it keeps, as upstream and IntelliJ IDEA keep.</summary>
    public const int Most = 100;

    /// <summary>The longest text kept, in characters.</summary>
    public const int LongestKept = 1024 * 1024;

    private readonly List<CopiedEntry> copied = [];

    /// <summary>The texts, newest first.</summary>
    public IReadOnlyList<CopiedEntry> Entries => copied;

    /// <summary>Keeps a text copied, first, in place of the same text kept before.</summary>
    public void Remember(string text, bool wholeLines)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > LongestKept)
        {
            return;
        }
        int before = copied.FindIndex(c => c.Text == text);
        if (before >= 0)
        {
            // Copied again as whole lines or not, it pastes as it was copied last.
            copied.RemoveAt(before);
        }
        copied.Insert(0, new CopiedEntry(text, wholeLines));
        if (copied.Count > Most)
        {
            copied.RemoveRange(Most, copied.Count - Most);
        }
    }

    /// <summary>A text another program put on the clipboard, kept first unless kept already.</summary>
    public void Saw(string text)
    {
        if (!copied.Any(c => c.Text == text))
        {
            Remember(text, wholeLines: false);
        }
    }
}
