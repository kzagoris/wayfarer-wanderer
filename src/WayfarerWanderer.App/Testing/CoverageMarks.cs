using Passenger.Text;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.App.Testing;

/// <summary>The coverage of an open file's lines, kept beside them as the text changes: a line moved keeps its mark, and one written
/// over has none, as what is there now was not run.</summary>
public sealed class CoverageMarks : IDisposable
{
    private readonly TextDocument document;

    /// <summary>The lines with code by where they stand now, from zero, in order.</summary>
    private List<(int Line, CoverageLine Of)> lines;

    public CoverageMarks(TextDocument document, IReadOnlyList<CoverageLine> lines)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(lines);
        this.document = document;
        int count = document.Snapshot.LineCount;
        this.lines = [.. lines.Where(line => line.Line <= count).Select(line => (line.Line - 1, line))];
        document.Changed += Follow;
    }

    public event Action? Changed;

    public int Count => lines.Count;

    /// <summary>The coverage of a line (from zero); null for one with no code, or written since.</summary>
    public CoverageLine? At(int line)
    {
        int low = 0, high = lines.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (lines[middle].Line == line)
            {
                return lines[middle].Of;
            }
            if (lines[middle].Line < line) low = middle + 1;
            else high = middle - 1;
        }
        return null;
    }

    public void Dispose() => document.Changed -= Follow;

    private void Follow(object? sender, DocumentChangedEventArgs change)
    {
        // The edits are in the text before them, in order: each line falls before, in or after each.
        List<(int First, int Last, int Grown)> written = [];
        foreach (TextEdit edit in change.Edits.OrderBy(edit => edit.Start))
        {
            int first = change.Before.GetLineFromOffset(edit.Start), last = change.Before.GetLineFromOffset(edit.End);
            int grown = edit.Text.Count(letter => letter == '\n') - (last - first);
            bool fromEnd = edit.Start == change.Before.Length || change.Before.GetLineFromOffset(edit.Start + 1) > first;
            bool toEnd = edit.End == change.Before.Length || change.Before.GetLineFromOffset(edit.End + 1) > last;
            bool fromStart = edit.Start == 0 || change.Before.GetLineFromOffset(edit.Start - 1) < first;
            bool toStart = edit.End == 0 || change.Before.GetLineFromOffset(edit.End - 1) < last;
            // Return at a line's end, or whole lines put in or taken out, leave the lines beside them as they were.
            if (toStart && (edit.Text.Length == 0 ? fromStart : edit.Text[^1] == '\n'))
            {
                last--;
            }
            else if (fromEnd && (edit.Text.Length == 0 ? toEnd : edit.Text[0] == '\n'))
            {
                first++;
            }
            written.Add((first, last, grown));
        }
        List<(int, CoverageLine)> moved = new(lines.Count);
        foreach ((int line, CoverageLine of) in lines)
        {
            int by = 0;
            bool gone = false;
            foreach ((int first, int last, int grown) in written)
            {
                if (line > last)
                {
                    by += grown;
                }
                else if (line >= first)
                {
                    gone = true;
                    break;
                }
            }
            if (!gone)
            {
                moved.Add((line + by, of));
            }
        }
        lines = moved;
        Changed?.Invoke();
    }
}
