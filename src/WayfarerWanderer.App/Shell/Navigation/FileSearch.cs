// From Passenger 873631443 src/Passenger.App/Workspace/FileSearch.cs and SearchScope.cs, MIT (notices/Passenger/LICENSE).
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A match: the file, where it is (line and column from zero, its length), and its line's text.</summary>
public sealed record SearchMatch(string Path, int Line, int Column, int Length, string LineText)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>A line with matches, as Find in Files lists it: once, however many it holds, its matches in the line's order.</summary>
public sealed record SearchLine(IReadOnlyList<SearchMatch> Matches)
{
    public SearchMatch First => Matches[0];

    public string Path => First.Path;

    public int Line => First.Line;

    public string LineText => First.LineText;

    public string Name => First.Name;

    /// <summary>Its matches' stretches of the line, in its order, each a column and a length.</summary>
    public IReadOnlyList<TextRange> Places => [.. Matches.Select(m => new TextRange(m.Column, m.Length))];

    /// <summary>Matches gathered into their lines, a line once however its matches were given, each place on it once, in
    /// the line's order, the lines in the order their first match was given.</summary>
    public static IReadOnlyList<SearchLine> Of(IReadOnlyList<SearchMatch> matches)
    {
        List<SearchLine> lines = [];
        Dictionary<(string Path, int Line), List<SearchMatch>> byLine = [];
        foreach (SearchMatch match in matches)
        {
            if (!byLine.TryGetValue((match.Path, match.Line), out List<SearchMatch>? on))
            {
                on = [];
                byLine.Add((match.Path, match.Line), on);
                lines.Add(new SearchLine(on));
            }
            if (!on.Any(m => m.Column == match.Column && m.Length == match.Length))
            {
                on.Add(match);
            }
        }
        foreach (SearchLine line in lines)
        {
            ((List<SearchMatch>)line.Matches).Sort((a, b) => a.Column.CompareTo(b.Column));
        }
        return lines;
    }

    /// <summary><paramref name="matches"/> with each place given once, as <see cref="Of"/> lists them: what counts
    /// usages counts these, so a server giving one place twice is counted once wherever the count is said.</summary>
    public static IReadOnlyList<SearchMatch> Deduped(IReadOnlyList<SearchMatch> matches) =>
        [.. Of(matches).SelectMany(line => line.Matches)];
}

/// <summary>What Find in Files found: the matches, and the files a regex ran too long in, whose search stopped there.</summary>
public sealed record FilesFound(IReadOnlyList<SearchMatch> Matches, IReadOnlyList<string> Stopped)
{
    public static readonly FilesFound None = new([], []);

    public FileSearch.SearchWork Work { get; init; }

    /// <summary>The matches Replace in Files replaces: those in the files whose search ended.</summary>
    public IReadOnlyList<SearchMatch> Replaceable => Stopped.Count == 0 ? Matches : [.. Matches.Where(m => !Stopped.Contains(m.Path))];

    /// <summary>Where the search stopped, each file named as <paramref name="name"/> gives it; null when it stopped nowhere.</summary>
    public string? StoppedIn(Func<string, string> name) =>
        Stopped.Count == 0 ? null : Refusals.RegexStoppedIn(string.Join(", ", Stopped.Select(name)));

    /// <summary>Whether the search stopped at the most matches it was asked for: the file it stopped in may hold more, and
    /// the files after it were not searched.</summary>
    public bool CutShort { get; init; }

    /// <summary>How many matches it found, a thousand and more where it stopped at the most (<see cref="CutShort"/>).</summary>
    public string Counted => CutShort ? string.Create(CultureInfo.InvariantCulture, $"{Matches.Count:N0}+ matches") : Plural.Of(Matches.Count, "match", "matches");

    /// <summary>The files whose matches are listed in part: those a regex stopped in, and the one the most matches did.</summary>
    public IReadOnlyCollection<string> InPart => CutShort && Matches.Count > 0 ? [.. Stopped, Matches[^1].Path] : Stopped;

    /// <summary>What the search found, as Find in Files says it wherever it lists the matches: how many in how many files
    /// (<see cref="Counted"/>), and where a regex stopped, each file named as <paramref name="name"/> gives it.</summary>
    public string Said(Func<string, string> name)
    {
        string said = Matches.Count == 0 ? "Nothing found"
            : $"{Counted} in {Plural.Of(Matches.Select(m => m.Path).Distinct().Count(), "file")}";
        return StoppedIn(name) is { } stopped ? $"{said}: {stopped}" : said;
    }

    /// <summary>How many matches in how many files.</summary>
    public static string Said(IReadOnlyCollection<SearchMatch> matches)
    {
        int files = matches.Select(m => m.Path).Distinct().Count();
        return $"{Plural.Of(matches.Count, "match", "matches")} in {Plural.Of(files, "file")}";
    }
}

/// <summary>One file's match count, without retaining individual match positions or line text.</summary>
public sealed record FileMatches(string Path, int Matches);

/// <summary>Per-file match counts across a scope, and the files where a regex ran too long.</summary>
public sealed record MatchCounts(IReadOnlyList<FileMatches> Files, IReadOnlyList<string> Stopped)
{
    public static readonly MatchCounts None = new([], []);

    public FileSearch.SearchWork Work { get; init; }

    public long TotalMatches => Files.Sum(static f => (long)f.Matches);

    public IReadOnlyList<FileMatches> Replaceable => Stopped.Count == 0 ? Files : [.. Files.Where(f => !Stopped.Contains(f.Path, PathNames.Comparer))];

    public string? StoppedIn(Func<string, string> name) =>
        Stopped.Count == 0 ? null : Refusals.RegexStoppedIn(string.Join(", ", Stopped.Select(name)));

    public static MatchCounts From(FilesFound found)
    {
        List<FileMatches> files = [];
        Dictionary<string, int> byPath = new(PathNames.Comparer);
        foreach (SearchMatch match in found.Replaceable)
        {
            if (byPath.TryGetValue(match.Path, out int index))
            {
                files[index] = files[index] with { Matches = files[index].Matches + 1 };
            }
            else
            {
                byPath.Add(match.Path, files.Count);
                files.Add(new FileMatches(match.Path, 1));
            }
        }
        return new MatchCounts(files, found.Stopped) { Work = found.Work };
    }

    public static string Said(IReadOnlyCollection<FileMatches> files) => Said(files.Sum(static f => (long)f.Matches), files.Count);

    public static string Said(long matches, int files) => $"{Plural.Of(matches, "match", "matches")} in {Plural.Of(files, "file")}";
}

/// <summary>Where Find in Files looks: the whole project folder, one module, a directory, or a named scope (open files,
/// the file shown, the files viewed lately).</summary>
public enum SearchScopeKind
{
    Project,
    Module,
    Directory,
    Scope,
}

/// <summary>A search's scope as the popup has it: its kind, what each kind names (the module's folder, the directory and
/// whether its subdirectories are searched, the named scope), and the file mask, null while it is off.</summary>
public sealed record SearchScope(SearchScopeKind Kind, string? Module, string? Directory, bool Recursive, string? Named, string? Mask)
{
    /// <summary>Why the scope cannot be searched as it stands, or null.</summary>
    public string? Problem() => Kind switch
    {
        SearchScopeKind.Module when string.IsNullOrEmpty(Module) => "No module to search",
        SearchScopeKind.Directory when string.IsNullOrWhiteSpace(Directory) || !System.IO.Directory.Exists(Directory) => "Directory is not found",
        SearchScopeKind.Scope when string.IsNullOrEmpty(Named) => "No scope to search",
        _ => Mask is null ? null : FileMask.Problem(Mask),
    };
}

/// <summary>A module the Module scope offers: its name and folder.</summary>
public sealed record SearchModule(string Name, string Folder)
{
    public override string ToString() => Name;
}

/// <summary>A file mask: wildcards (<c>*</c>, <c>?</c>) separated by commas that a file's name must match, letter case
/// aside; one after a <c>!</c> leaves the files it matches out, and exclusions alone leave the rest in.</summary>
public sealed class FileMask
{
    private readonly Regex? included;
    private readonly Regex? excluded;

    private FileMask(Regex? included, Regex? excluded)
    {
        this.included = included;
        this.excluded = excluded;
    }

    /// <summary>Why a mask does not read, or null.</summary>
    public static string? Problem(string mask) =>
        mask.Trim().Length == 0 ? "Empty file mask"
        : mask.Contains(';', StringComparison.Ordinal) ? "File masks should be comma-separated"
        : null;

    /// <summary>The mask written, or null for one with nothing in it.</summary>
    public static FileMask? Parse(string? mask)
    {
        if (mask is null || Problem(mask) is not null)
        {
            return null;
        }
        List<string> included = [];
        List<string> excluded = [];
        foreach (string part in mask.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith('!'))
            {
                excluded.Add(Pattern(part[1..].Trim()));
            }
            else
            {
                included.Add(Pattern(part));
            }
        }
        return new FileMask(Compiled(included), Compiled(excluded));
    }

    /// <summary>Whether a file's name passes the mask.</summary>
    public bool Matches(string name) => (included?.IsMatch(name) ?? true) && !(excluded?.IsMatch(name) ?? false);

    private static Regex? Compiled(List<string> patterns) =>
        patterns.Count == 0 ? null : new Regex($"^(?:{string.Join('|', patterns)})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string Pattern(string wildcard)
    {
        StringBuilder pattern = new();
        foreach (char c in wildcard)
        {
            pattern.Append(c switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(c.ToString()),
            });
        }
        return pattern.ToString();
    }
}

/// <summary>Find in Files over the files a scope names, matching as the editor's Find bar does (the same query and
/// options): an open file as the editor has it, unsaved changes and all; binary and very large files passed over. Replace
/// All changes an open file as an edit (so it undoes) and writes a closed one in its own encoding.</summary>
public static class FileSearch
{
    /// <summary>The most matches listed.</summary>
    public const int MostMatches = TextSearch.MaxMatches;

    // Replacement plans and writes run in bounded batches.
    internal const int ReplaceBatchFiles = 32;
    internal const long ReplaceBatchBytes = 8 * 1024 * 1024;
    internal const int DenseEditThreshold = 2_000;

    internal const int LargestFile = 4 * 1024 * 1024;

    /// <summary>Why a file written since it was searched is left as it was.</summary>
    public const string ChangedWhy = "edited while it was searched";

    /// <summary>Why a read-only file is left as it was.</summary>
    public const string ReadOnlyWhy = "read-only";

    /// <summary>Why a file a regex ran too long in is left as it was.</summary>
    public static string StoppedWhy => Refusals.RegexStopped;

    /// <summary>Why a link, or a file a link in the folder leads out of it to, is left as it was.</summary>
    public const string OutsideWhy = "a link, or outside the folder where a link leads";

    /// <summary>What is wrong with a query (a regex that does not read), or null.</summary>
    public static string? Problem(SearchQuery query)
    {
        if (query.IsEmpty)
        {
            return null;
        }
        try
        {
            _ = SearchPattern.For(query, TextSearch.Apart);
            return null;
        }
        catch (ArgumentException error)
        {
            return error.Message;
        }
    }

    /// <summary>Searches files concurrently, publishing each file's matches once all its predecessors have
    /// finished. Both the snapshot lookup and the ordered progress callback run off the UI thread.</summary>
    public static Task<FilesFound> FindAsync(IEnumerable<string> files, SearchQuery query, Func<string, TextSnapshot?> open,
        CancellationToken cancellation, int most = MostMatches, Action<IReadOnlyList<SearchMatch>>? came = null,
        bool summed = true, bool lines = true, string? within = null) =>
        ScanAsync(files, query, open, cancellation, most, came, summed, lines, within, false, FilesFound.None,
            static (found, work) => found.Result(work));

    /// <summary>Counts matches per file without retaining individual match locations or line text.</summary>
    public static Task<MatchCounts> CountAsync(IEnumerable<string> files, SearchQuery query, Func<string, TextSnapshot?> open,
        CancellationToken cancellation, bool summed = true, string? within = null) =>
        ScanAsync(files, query, open, cancellation, MostMatches, null, summed, false, within, true, MatchCounts.None,
            static (found, work) => found.Counts(work));

    private static Task<T> ScanAsync<T>(IEnumerable<string> files, SearchQuery query, Func<string, TextSnapshot?> open,
        CancellationToken cancellation, int most, Action<IReadOnlyList<SearchMatch>>? came, bool summed, bool lines,
        string? within, bool countOnly, T empty, Func<InOrder, SearchWork, T> finish) => BackgroundWork.Run(() =>
    {
        if (query.IsEmpty || most <= 0 || Problem(query) is not null)
        {
            return empty;
        }
        SearchPattern pattern = SearchPattern.For(query, TextSearch.Apart);
        MatchFilter? filter = MatchFilter.For(query);
        FileSummaries.Kept.Searching();
        List<string> listed = [];
        HashSet<string> seen = new(PathNames.Comparer);
        foreach (string path in files)
        {
            cancellation.ThrowIfCancellationRequested();
            if (seen.Add(path))
            {
                listed.Add(path);
            }
        }
        if (listed.Count == 0)
        {
            return empty;
        }
        // Limit speculative reads and decoded results behind a slow file, even on many-core hosts.
        int workers = most > MostMatches ? 1 : Math.Min(listed.Count, Math.Min(16, 2 * Environment.ProcessorCount));
        int[] slots = [.. Enumerable.Range(0, workers)];
        Reader[] readers = [.. slots.Select(_ => new Reader(new FileBytesSearch(pattern, filter), filter, most, lines, cancellation, countOnly))];
        InOrder found = new(listed, most, came);
        int next = -1;
        int end = 0;
        void Work(int slot)
        {
            while (!found.Full)
            {
                cancellation.ThrowIfCancellationRequested();
                int index = Interlocked.Increment(ref next);
                if (index >= end)
                {
                    return;
                }
                string path = listed[index];
                // A directory can be replaced by a link after the walk. Never follow it out of the selected tree.
                Searched result = within is null || PathNames.IsUnder(PathNames.Canonical(path), within)
                    ? readers[slot].Search(path, open, pattern, summed) : Searched.Nothing;
                cancellation.ThrowIfCancellationRequested();
                found.Done(index, result);
            }
        }
        try
        {
            using ApartScheduler? scheduler = workers > 1 ? new("Find in Files", workers) : null;
            while (end < listed.Count && !found.Full)
            {
                next = end - 1;
                end = Math.Min(listed.Count, end + workers * 4);
                if (scheduler is null)
                {
                    Work(0);
                }
                else
                {
                    scheduler.ForEach(slots, workers, cancellation, Work);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            return finish(found, readers.Aggregate(default(SearchWork), (work, reader) => work + reader.Work));
        }
        finally
        {
            foreach (Reader reader in readers)
            {
                reader.GiveBack();
            }
        }
    }, cancellation);

    /// <summary>What a search read of the files: how many it read, their bytes, how many it read as text, and how many it
    /// passed over unread, their summaries saying they hold no match (<see cref="FileSummaries"/>).</summary>
    public readonly record struct SearchWork(int Read, long Bytes, int Decoded, int Passed = 0)
    {
        public static SearchWork operator +(SearchWork a, SearchWork b) => new(a.Read + b.Read, a.Bytes + b.Bytes, a.Decoded + b.Decoded, a.Passed + b.Passed);
    }

    /// <summary>One file's search: its matches (null for none, as most files hold), and whether a regex ran too long there.</summary>
    private readonly record struct Searched(List<SearchMatch>? Matches, bool Stopped, int Count = 0)
    {
        public static readonly Searched Nothing = new(null, false);
    }

    /// <summary>One worker's reading: its buffer of bytes and its look at them, kept from file to file, and what it read.</summary>
    private sealed class Reader(FileBytesSearch bytes, MatchFilter? filter, int most, bool lines, CancellationToken cancellation, bool countOnly)
    {
        /// <summary>What most files fit in, the worker's own; a larger file is read into one lent for it alone.</summary>
        private readonly byte[] buffer = Spare.Lend(64 * 1024);
        private byte[]? larger;
        private int read;
        private long size;
        private int passed;

        public SearchWork Work => new(read, size, bytes.Decoded, passed);

        /// <summary>Its buffer kept for the next search's workers.</summary>
        public void GiveBack() => Spare.Keep(buffer);

        /// <summary>A file's matches: an open one's as the editor has it, else those of its bytes, read once, or none for one
        /// its summary passes over; <paramref name="summed"/> false for a file no summary is kept or asked of.</summary>
        public Searched Search(string path, Func<string, TextSnapshot?> open, SearchPattern pattern, bool summed)
        {
            if (open(path) is { } shown)
            {
                if (countOnly)
                {
                    (int count, bool stopped) = TextSearch.CountAll(shown, pattern, cancellation);
                    return new Searched(null, stopped, count);
                }
                SearchResult found = TextSearch.FindAll(shown, pattern, most);
                List<SearchMatch>? matches = found.Matches.Count == 0 ? null : new(found.Matches.Count);
                int previous = -1;
                string line = string.Empty;
                foreach (TextRange match in found.Matches)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TextPosition at = shown.GetPosition(match.Start);
                    if (lines && at.Line != previous)
                    {
                        line = shown.GetLineText(at.Line);
                        previous = at.Line;
                    }
                    int width = shown.GetLine(at.Line).Length;
                    matches!.Add(new SearchMatch(path, at.Line, at.Column, Math.Min(match.Length, Math.Max(0, width - at.Column)), line));
                }
                return new Searched(matches, found.Stopped);
            }
            if (summed && Unchanged(path, binaryOnly: filter is not { AsksSummaries: true }) is { } summary && !MatchFilter.MayHold(filter, summary))
            {
                passed++;
                return Searched.Nothing;
            }
            try
            {
                if (Bytes(path, summed) is not { } file)
                {
                    return Searched.Nothing;
                }
                if (countOnly)
                {
                    (int count, bool stopped) = bytes.Count(file.Span, () => EditorConfig.For(path).Charset, cancellation) ?? default;
                    return new Searched(null, stopped, count);
                }
                if (bytes.Search(file.Span, () => EditorConfig.For(path).Charset, most) is not { } text)
                {
                    return Searched.Nothing;
                }
                List<SearchMatch>? each = text.Found.Matches.Count == 0 ? null : new(text.Found.Matches.Count);
                if (each is not null)
                {
                    AddMatches(each, path, text.Text, text.Found.Matches, lines, cancellation);
                }
                return new Searched(each, text.Found.Stopped);
            }
            finally
            {
                if (larger is not null)
                {
                    Spare.Keep(larger);
                    larger = null;
                }
            }
        }

        /// <summary>The summary kept of a closed file as it stands, its stamp asked of the system only where one is kept (and,
        /// <paramref name="binaryOnly"/>, for a query whose runs no summary can answer, only where it says the file is
        /// binary); null where none is, it was written since, or a save of it is still landing.</summary>
        private static FileSummary? Unchanged(string path, bool binaryOnly)
        {
            if (!(binaryOnly ? FileSummaries.Kept.KnowsBinary(path) : FileSummaries.Kept.Knows(path)) || FileText.Landed(path) is not null)
            {
                return null;
            }
            return FileStamp.Of(path) is { } stamp ? FileSummaries.Kept.Of(path, stamp) : null;
        }

        /// <summary>Read once, including the bytes of a save still landing. Only complete disk reads with a
        /// pre-read stamp can populate the cache.</summary>
        private ReadOnlyMemory<byte>? Bytes(string path, bool summed)
        {
            try
            {
                using Stream file = FileText.OpenRead(path);
                long sizeOnDisk = file.CanSeek ? file.Length : -1;
                if (sizeOnDisk is < 0 or > LargestFile)
                {
                    return null;
                }
                int length = (int)sizeOnDisk;
                FileStamp? stamp = summed && file is FileStream disk
                    ? new FileStamp(length, File.GetLastWriteTimeUtc(disk.SafeFileHandle)) : null;
                byte[] into = length <= buffer.Length ? buffer : larger = Spare.Lend(length);
                for (int at = 0; at < length;)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int got = file.Read(into, at, Math.Min(length - at, 64 * 1024));
                    if (got == 0)
                    {
                        return null;
                    }
                    at += got;
                }
                cancellation.ThrowIfCancellationRequested();
                if (stamp is { } before && FileSummaries.Kept.Wants(path, before))
                {
                    FileSummaries.Kept.Keep(path, before, FileSummary.Of(into.AsSpan(0, length)));
                }
                read++;
                size += length;
                return into.AsMemory(0, length);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>The buffers the workers of a search read files into, kept for the next search's while they hold no more than
    /// <see cref="Most"/> bytes in all, so a search of a folder of large files makes none anew, as each key typed searches.</summary>
    private static class Spare
    {
        private const long Most = 16 * 1024 * 1024;
        private static readonly List<byte[]> kept = [];
        private static long held;

        /// <summary>The smallest buffer kept that holds this many bytes, else one made for them.</summary>
        public static byte[] Lend(int size)
        {
            lock (kept)
            {
                int best = -1;
                for (int i = 0; i < kept.Count; i++)
                {
                    if (kept[i].Length >= size && (best < 0 || kept[i].Length < kept[best].Length))
                    {
                        best = i;
                    }
                }
                if (best >= 0)
                {
                    byte[] buffer = kept[best];
                    kept[best] = kept[^1];
                    kept.RemoveAt(kept.Count - 1);
                    held -= buffer.Length;
                    return buffer;
                }
            }
            return new byte[size];
        }

        public static void Keep(byte[] buffer)
        {
            lock (kept)
            {
                if (held + buffer.Length <= Most)
                {
                    kept.Add(buffer);
                    held += buffer.Length;
                }
            }
        }
    }

    /// <summary>Only a contiguous prefix is visible to the popup. The limit applies in file order,
    /// regardless of which worker finished first.</summary>
    private sealed class InOrder(List<string> paths, int most, Action<IReadOnlyList<SearchMatch>>? came)
    {
        private readonly Lock gate = new();
        private readonly Dictionary<int, Searched> pending = [];
        private readonly List<SearchMatch> found = [];
        private readonly List<FileMatches> counts = [];
        private readonly List<string> stopped = [];
        private int taken;
        private volatile bool full;

        public bool Full => full;

        public void Done(int index, Searched result)
        {
            lock (gate)
            {
                pending.Add(index, result);
                int from = found.Count;
                while (!full && pending.Remove(taken, out Searched searched))
                {
                    int room = most - found.Count;
                    if (searched.Matches is { } matches)
                    {
                        found.AddRange(matches.Count <= room ? matches : matches.Take(room));
                    }
                    if (searched.Stopped && found.Count < most)
                    {
                        stopped.Add(paths[taken]);
                    }
                    else if (searched.Count > 0)
                    {
                        counts.Add(new FileMatches(paths[taken], searched.Count));
                    }
                    taken++;
                    full = found.Count >= most;
                }
                if (came is not null && found.Count > from)
                {
                    came(found[from..]);
                }
            }
        }

        public MatchCounts Counts(SearchWork work) => new(counts, stopped) { Work = work };

        public FilesFound Result(SearchWork work) => new(found, stopped) { CutShort = full, Work = work };
    }

    /// <summary>Adds the matches in a closed file's text, each on its line as the editor's lines are read (to a '\n', a
    /// '\r' before it the break's), its column at most the line's length, with that line's text given <paramref name="lines"/>;
    /// the lines are walked once, in the matches' order.</summary>
    private static void AddMatches(List<SearchMatch> found, string path, string text, IReadOnlyList<TextRange> matches,
        bool lines, CancellationToken cancellation)
    {
        int line = 0;
        int start = 0;
        int next = text.IndexOf('\n', StringComparison.Ordinal) + 1;
        string? shown = null;
        foreach (TextRange match in matches)
        {
            cancellation.ThrowIfCancellationRequested();
            while (next > 0 && next <= match.Start)
            {
                line++;
                start = next;
                next = text.IndexOf('\n', start) + 1;
                shown = null;
            }
            int end = next == 0 ? text.Length : next - 1 > start && text[next - 2] == '\r' ? next - 2 : next - 1;
            shown ??= lines ? text[start..end] : string.Empty;
            int column = Math.Min(match.Start - start, end - start);
            found.Add(new SearchMatch(path, line, column, Math.Min(match.Length, Math.Max(0, end - start - column)), shown));
        }
    }

    /// <summary>What replacing a query's matches in one file comes to, worked out off the UI thread: an open file's edits
    /// of the text searched, or a closed file as read and its text replaced, with its stamp as it was read; or why it is
    /// left as it was.</summary>
    public sealed record Replacing(string Path, TextSnapshot? Searched, IReadOnlyList<TextEdit> Edits, FileText? Closed, string? After, string? Why)
    {
        public FileStamp? Read { get; init; }

        public int MatchCount { get; init; }
    }

    /// <summary>Replaces every match in a file, an open one's text as the editor has it (<paramref name="open"/>), else its
    /// own read from disk, a regex's groups ($1, ${name}) filled in from each match; a file whose search a regex ran too
    /// long in is left, never replaced in part, as is one whose replaced text would be too long.</summary>
    public static Replacing Plan(string path, TextSnapshot? open, SearchPattern pattern, string replacement,
        bool needEdits = true, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (open is not null)
        {
            SearchResult found = TextSearch.FindAll(open, pattern, int.MaxValue);
            cancellation.ThrowIfCancellationRequested();
            if (Unreplaced(found, replacement) is { } why)
            {
                return new Replacing(path, open, [], null, null, why);
            }
            if (found.Matches.Count == 0)
            {
                return new Replacing(path, open, [], null, null, null);
            }
            IReadOnlyList<TextEdit> edits;
            if (found.Matches.Count <= DenseEditThreshold)
            {
                edits = found.Replacements(replacement);
            }
            else
            {
                string before = open.ToString();
                string after = found.ApplyAll(before, replacement);
                edits = CoalescedEdit(before, after, found.Matches);
            }
            return new Replacing(path, open, edits, null, null, null) { MatchCount = found.Matches.Count };
        }
        try
        {
            // Taken before the read: a write as it reads moves it.
            FileStamp? read = FileStamp.Of(path);
            if (FileText.Load(path) is not { } file)
            {
                return new Replacing(path, null, [], null, null, null);
            }
            cancellation.ThrowIfCancellationRequested();
            SearchResult found = TextSearch.FindAll(file.Text, pattern, int.MaxValue);
            cancellation.ThrowIfCancellationRequested();
            if (Unreplaced(found, replacement) is { } why)
            {
                return new Replacing(path, null, [], null, null, why);
            }
            if (found.Matches.Count == 0)
            {
                return new Replacing(path, null, [], file, file.Text, null) { Read = read, MatchCount = 0 };
            }
            string after = found.ApplyAll(file.Text, replacement);
            IReadOnlyList<TextEdit> edits = !needEdits ? []
                : found.Matches.Count <= DenseEditThreshold ? found.Replacements(replacement)
                : CoalescedEdit(file.Text, after, found.Matches);
            return new Replacing(path, null, edits, file, after, null) { Read = read, MatchCount = found.Matches.Count };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new Replacing(path, null, [], null, null, Refusal(error));
        }
    }

    private static IReadOnlyList<TextEdit> CoalescedEdit(string before, string after, IReadOnlyList<TextRange> matches)
    {
        if (after == before)
        {
            return [];
        }
        int firstStart = matches[0].Start;
        int lastEnd = matches[^1].End;
        int tail = before.Length - lastEnd;
        return [new TextEdit(firstStart, lastEnd - firstStart, after[firstStart..(after.Length - tail)])];
    }

    /// <summary>Writes a closed file's replaced text in its own encoding: null when the replace leaves it as it was, else
    /// why it could not be written (null on success) and the save's word of a text written as UTF-8.</summary>
    public static (string? Refused, string? Converted)? Write(Replacing plan)
    {
        if (plan is not { Closed: { } file, After: { } after } || after == file.Text)
        {
            return null;
        }
        try
        {
            if (FileStamp.Of(plan.Path) != plan.Read)
            {
                return (ChangedWhy, null);
            }
            return (null, FileText.SaveOver(plan.Path, file, after, stands: file).Converted?.Shown);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (Refusal(error), null);
        }
    }

    private static string? Unreplaced(SearchResult found, string replacement) =>
        found.Stopped ? StoppedWhy
        : found.ReplacedLength(replacement) is var length && found.TooLong(length)
            ? string.Create(CultureInfo.InvariantCulture, $"the text replaced would be {length:N0} characters long, more than {SearchResult.MostReplaced:N0}")
            : null;

    /// <summary>Why a file the system would not let be read or written is left as it was.</summary>
    public static string Refusal(Exception error) => error switch
    {
        ReadOnlyFileException => ReadOnlyWhy,
        UnauthorizedAccessException => "access denied",
        FileNotFoundException or DirectoryNotFoundException => "gone",
        _ => error.Message,
    };
}
