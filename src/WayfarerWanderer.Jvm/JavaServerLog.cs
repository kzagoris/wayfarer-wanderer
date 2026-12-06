using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>Reads JDT LS's own log (<c>workspace/.metadata/.log</c>): Eclipse's format, a <c>!SESSION</c> line each start and
/// a <c>!ENTRY bundle severity code time</c> line before each entry's <c>!MESSAGE</c> and stack.</summary>
public static class JavaServerLog
{
    private const int Error = 4;

    /// <summary>The last <paramref name="most"/> error entries since the server last started, each its bundle, message and
    /// the first lines of its stack, oldest first; none when the log cannot be read.</summary>
    public static IReadOnlyList<string> Errors(string path, int most)
    {
        if (most <= 0 || !File.Exists(path)) return [];
        string[] lines;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream, Encoding.UTF8);
            lines = reader.ReadToEnd().Split('\n');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        int session = Array.FindLastIndex(lines, line => line.StartsWith("!SESSION", StringComparison.Ordinal));
        List<string> errors = [];
        StringBuilder? entry = null;
        int stackLines = 0;
        void Finish()
        {
            if (entry is not null) errors.Add(entry.ToString().TrimEnd());
            entry = null;
        }
        foreach (string raw in lines.Skip(Math.Max(0, session)))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("!ENTRY ", StringComparison.Ordinal))
            {
                Finish();
                string[] parts = line.Split(' ');
                if (parts.Length > 2 && int.TryParse(parts[2], out int severity) && severity == Error)
                {
                    entry = new StringBuilder(parts[1]).Append(": ");
                    stackLines = 0;
                }
            }
            else if (entry is null || line.StartsWith("!SESSION", StringComparison.Ordinal))
            {
                continue;
            }
            else if (line.StartsWith("!MESSAGE ", StringComparison.Ordinal))
            {
                entry.Append(line["!MESSAGE ".Length..]);
            }
            else if (!line.StartsWith('!') && line.Length > 0 && stackLines < 6)
            {
                entry.Append('\n').Append(line);
                stackLines++;
            }
        }
        Finish();
        return errors.TakeLast(most).ToList();
    }
}
