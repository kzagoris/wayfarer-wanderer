using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>A line without its end, or how one longer than its limit starts (<paramref name="Cut"/>). An
/// <paramref name="Unended"/> one is what a stream closed upon.</summary>
internal readonly record struct BoundedLine(string Text, bool Cut = false, bool Unended = false);

/// <summary>A child process's lines, as <see cref="TextReader.ReadLineAsync()"/> has them (\n, \r or \r\n), of which none is held
/// beyond a limit: a longer one is told at once by how it starts, and what is left of it is passed over when the next is asked
/// for. What it reads ahead is its own, so one reader reads a stream from its first line to its last.</summary>
internal sealed class BoundedLineReader(TextReader reader)
{
    /// <summary>How much of a line cut short is told.</summary>
    public const int Head = 4096;

    private readonly char[] chunk = new char[8192];
    private int at, end;
    private bool passing, feed;

    /// <summary>The next line, of at most <paramref name="limit"/> characters; null at the end of the stream.</summary>
    public async ValueTask<BoundedLine?> ReadAsync(int limit, CancellationToken cancel = default)
    {
        StringBuilder? line = null;
        while (true)
        {
            if (at == end)
            {
                (at, end) = (0, 0);
                end = await reader.ReadAsync(chunk.AsMemory(), cancel).ConfigureAwait(false);
                if (end == 0) return line is null ? null : new BoundedLine(line.ToString(), Unended: true);
            }
            if (feed)
            {
                feed = false;
                if (chunk[at] == '\n')
                {
                    at++;
                    continue;
                }
            }
            int length = chunk.AsSpan(at, end - at).IndexOfAny('\n', '\r');
            bool ended = length >= 0;
            if (!ended) length = end - at;
            if (!passing)
            {
                line ??= new StringBuilder();
                int room = limit - line.Length;
                line.Append(chunk, at, Math.Min(room, length));
                passing = length > room;
            }
            bool cut = passing;
            at += length;
            if (ended)
            {
                feed = chunk[at++] == '\r';
                passing = false;
            }
            if (line is not null && (cut || ended)) return new BoundedLine(cut ? line.ToString(0, Math.Min(Head, line.Length)) : line.ToString(), cut);
        }
    }
}
