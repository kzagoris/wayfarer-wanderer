namespace Passenger.Text;

/// <summary>The changes made to a document since a point: a request sent to a language server, whose answer is in the
/// offsets of the text as it was. The answer's edits are carried onto the text as it is now, or refused when the text
/// one of them would change was itself changed meanwhile.</summary>
public sealed class ChangeTracker : IDisposable
{
    private readonly List<IReadOnlyList<TextEdit>> changes = [];

    public ChangeTracker(TextDocument document)
    {
        Document = document;
        Snapshot = document.Snapshot;
        Version = document.Version;
        document.Changed += OnChanged;
    }

    public TextDocument Document { get; }

    /// <summary>The text as it was when the tracking began.</summary>
    public TextSnapshot Snapshot { get; }

    /// <summary>The document's version then, as the language server knew it.</summary>
    public int Version { get; }

    /// <summary>An offset of the text as it was, where it is now.</summary>
    public int MapOffset(int offset)
    {
        foreach (IReadOnlyList<TextEdit> change in changes)
        {
            offset = TextEditing.MapOffset(offset, change, afterInsertions: false);
        }
        return offset;
    }

    /// <summary>A range of the text as it was, where it is now; null when the text in it was changed meanwhile, or typed
    /// against either end of it.</summary>
    public TextRange? MapUntouched(TextRange range)
    {
        int start = range.Start;
        int end = range.End;
        foreach (IReadOnlyList<TextEdit> change in changes)
        {
            if (change.Any(made => made.Start <= end && made.Start + made.Length >= start))
            {
                return null;
            }
            start = TextEditing.MapOffset(start, change, afterInsertions: false);
            end = TextEditing.MapOffset(end, change, afterInsertions: false);
        }
        return TextRange.FromBounds(start, end);
    }

    /// <summary>Edits in the offsets of the text as it was, in the offsets of the text now; null when the text one of them
    /// replaces was changed meanwhile, so it would no longer replace what it was made for. Text typed at either end of
    /// what an edit replaces stays outside it.</summary>
    public IReadOnlyList<TextEdit>? Map(IReadOnlyList<TextEdit> edits)
    {
        List<TextEdit> mapped = [];
        foreach (TextEdit edit in edits)
        {
            int start = edit.Start;
            int end = edit.Start + edit.Length;
            foreach (IReadOnlyList<TextEdit> change in changes)
            {
                foreach (TextEdit made in change)
                {
                    int madeEnd = made.Start + made.Length;
                    bool overlaps = made.Start < end && madeEnd > start;
                    bool inside = made.Length == 0 && made.Start > start && made.Start < end;
                    if (overlaps || inside)
                    {
                        return null;
                    }
                }
                // A replacement starts after what was typed at its start, which it would otherwise take with it.
                start = TextEditing.MapOffset(start, change, afterInsertions: end > start);
                end = TextEditing.MapOffset(end, change, afterInsertions: false);
            }
            mapped.Add(new TextEdit(start, Math.Max(0, end - start), edit.Text));
        }
        return mapped;
    }

    public void Dispose() => Document.Changed -= OnChanged;

    private void OnChanged(object? sender, DocumentChangedEventArgs e) => changes.Add(e.Edits);
}
