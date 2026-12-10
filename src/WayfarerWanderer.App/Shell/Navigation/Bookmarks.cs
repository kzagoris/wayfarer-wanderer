// From Passenger 914d39e52 src/Passenger.App/Navigation/Bookmarks.cs, MIT (notices/Passenger/LICENSE): the folder's
// bookmarks kept in a file of its own state (KeptFile) rather than a versioned state document; paths compared as the file
// system compares them.
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A bookmark: a file and a line (from zero) in it, carried with the file's text while it is open, and the digit
/// a numbered one is set and gone to by.</summary>
public sealed class Bookmark(string path, int line) : AnchoredMark(path, line)
{
    /// <summary>The digit of a numbered bookmark, which no other has; null for a plain one.</summary>
    public char? Mnemonic { get; internal set; }

    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>A folder's bookmarks as its state keeps them (<c>bookmarks.json</c>).</summary>
public sealed record BookmarksState
{
    public List<KeptBookmark> Bookmarks { get; init; } = [];

    /// <summary>One without a file is left out, a line before the first is the first, and a digit that is none is dropped.</summary>
    public BookmarksState Clamped() => this with
    {
        Bookmarks = [.. (Bookmarks ?? []).Where(b => b is { Path.Length: > 0 })
            .Select(b => b with { Line = Math.Max(0, b.Line), Mnemonic = b.Mnemonic is >= '0' and <= '9' ? b.Mnemonic : null })],
    };
}

/// <summary>A bookmark as kept: its file, its line from zero and a numbered one's digit.</summary>
public sealed record KeptBookmark(string Path, int Line, char? Mnemonic = null);

/// <summary>Bookmarks: lines marked to come back to, Toggle Bookmark on the caret's line, Next and Previous across
/// every file in the order they were set, and the numbered ones each gone to by its digit. A bookmark in an open file
/// moves with its line, by an anchor in its text.</summary>
public sealed class BookmarkStore : AnchoredMarks<Bookmark>
{
    /// <summary>Every bookmark, in the order they were set.</summary>
    public IReadOnlyList<Bookmark> All => Marks;

    /// <summary>The lines of a file's bookmarks, in order.</summary>
    public IReadOnlyList<int> LinesIn(string path) => [.. Marks.Where(b => PathNames.Same(b.Path, path)).Select(b => b.Line).Order()];

    /// <summary>The digits of a file's numbered bookmarks, by line.</summary>
    public IReadOnlyDictionary<int, char> MnemonicsIn(string path) =>
        Marks.Where(b => PathNames.Same(b.Path, path) && b.Mnemonic is not null).GroupBy(b => b.Line).ToDictionary(g => g.Key, g => g.First().Mnemonic!.Value);

    /// <summary>The bookmark numbered with a digit, or null.</summary>
    public Bookmark? Numbered(char digit) => Marks.FirstOrDefault(b => b.Mnemonic == digit);

    /// <summary>Every bookmark as the folder keeps it, in the order they were set.</summary>
    public BookmarksState Capture() => new() { Bookmarks = [.. Marks.Select(b => new KeptBookmark(b.Path, b.Line, b.Mnemonic))] };

    /// <summary>Sets the bookmarks a folder kept after those there are; a line with one already keeps it.</summary>
    public void Restore(BookmarksState kept)
    {
        foreach (KeptBookmark bookmark in kept.Clamped().Bookmarks)
        {
            if (Marks.Any(b => PathNames.Same(b.Path, bookmark.Path) && b.Line == bookmark.Line))
            {
                continue;
            }
            Bookmark made = Made(bookmark.Path, bookmark.Line);
            // A digit another bookmark took meanwhile stays that one's.
            made.Mnemonic = bookmark.Mnemonic is { } digit && Numbered(digit) is null ? digit : null;
            Marks.Add(made);
        }
        foreach (string path in kept.Bookmarks.Select(b => b.Path).Distinct(PathNames.Comparer))
        {
            Tell(path);
        }
    }

    /// <summary>Sets a bookmark on a line, or takes away the one there.</summary>
    public void Toggle(string path, int line)
    {
        if (Marks.FirstOrDefault(b => PathNames.Same(b.Path, path) && b.Line == line) is { } there)
        {
            Marks.Remove(there);
            there.At.Detach();
        }
        else
        {
            Marks.Add(Made(path, line));
        }
        Tell(path);
    }

    /// <summary>Sets the bookmark of a digit on a line, taking it from the line that had it; on the line that has it, takes
    /// that bookmark away.</summary>
    public void ToggleNumbered(string path, int line, char digit)
    {
        Bookmark? there = Marks.FirstOrDefault(b => PathNames.Same(b.Path, path) && b.Line == line);
        if (there?.Mnemonic == digit)
        {
            Remove(there);
            return;
        }
        if (Numbered(digit) is { } before)
        {
            Remove(before);
        }
        if (there is null)
        {
            Marks.Add(there = Made(path, line));
        }
        there.Mnemonic = digit;
        Tell(path);
    }

    public void Remove(Bookmark bookmark)
    {
        if (Marks.Remove(bookmark))
        {
            bookmark.At.Detach();
            Tell(bookmark.Path);
        }
    }

    /// <summary>The session ended with files still open: every file is let go as if closed, its bookmarks kept on the lines
    /// they were carried to.</summary>
    public void DetachAll()
    {
        foreach (string path in Open.Keys.ToList())
        {
            Detach(path);
        }
    }

    private Bookmark Made(string path, int line)
    {
        Bookmark made = new(path, line);
        if (Open.TryGetValue(path, out TextDocument? text))
        {
            made.At.Attach(text);
        }
        return made;
    }

    /// <summary>The bookmark after (or before) a place, through every file in their order, round past the last.</summary>
    public Bookmark? Next(string? path, int line, int step)
    {
        if (Marks.Count == 0)
        {
            return null;
        }
        List<Bookmark> ordered = [.. Marks.OrderBy(b => b.Path, PathNames.Comparer).ThenBy(b => b.Line)];
        int Compare(Bookmark b) => path is not null && PathNames.Same(b.Path, path) ? b.Line.CompareTo(line) : PathNames.Comparer.Compare(b.Path, path);
        return step > 0
            ? ordered.FirstOrDefault(b => Compare(b) > 0) ?? ordered[0]
            : ordered.LastOrDefault(b => Compare(b) < 0) ?? ordered[^1];
    }

    /// <summary>Reads the lines of a file's bookmarks after an edit to it, their anchors having carried them.</summary>
    public void Follow(string path)
    {
        bool moved = false;
        foreach (Bookmark bookmark in Marks)
        {
            if (PathNames.Same(bookmark.Path, path))
            {
                moved |= bookmark.At.Follow();
            }
        }
        if (moved)
        {
            // Two on one line (their lines joined) are one.
            List<Bookmark> twice = [.. Marks.Where(b => PathNames.Same(b.Path, path)).GroupBy(b => b.Line).SelectMany(g => g.OrderBy(b => b.Mnemonic is null).Skip(1))];
            foreach (Bookmark extra in twice)
            {
                Marks.Remove(extra);
                extra.At.Detach();
            }
            Tell(path);
        }
    }
}
