// From Passenger d97d75a0 src/Passenger.App/Workspace/WorkspaceState.cs, MIT (notices/Passenger/LICENSE): the
// folds of the files a folder's window opened, each as it last closed, kept in the folder's own state
// (folds.json, through KeptFile) rather than in the folder's workspace state document; written after a short
// pause and at close, as the folder's breakpoints are.
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Workspace;

/// <summary>A file's folds as it closed: the regions folded, and the stretches the person folded themselves, each its
/// start and end in the file's text and, since the fingerprint was kept, the length and hash of the text between them
/// (a four-number entry), so a stretch another program's text now stands where it stood is not folded by its offsets
/// alone. An entry of two numbers is one written before fingerprints were kept: kept for a regular fold, where the
/// regions found in the text as it stands must still stand at its start and end, and dropped for an own fold, where
/// nothing but the offsets would say it is the same stretch.</summary>
public sealed record KeptFolds
{
    public string Path { get; init; } = string.Empty;

    public List<int[]> Folded { get; init; } = [];

    public List<int[]> Own { get; init; } = [];

    /// <summary>Whether these were kept before the file's regions were ever found: its regular folds are then a
    /// previous entry's kept whole (or none, where Settings decide), and only its own folds changed.</summary>
    public bool Unsettled { get; init; }

    /// <summary>A file without its path is left out, and a fold that is not a start and an end in order (with its
    /// fingerprint's length its span's where it has one), and an own fold written before fingerprints were kept.</summary>
    internal KeptFolds Clamped() => this with
    {
        Folded = [.. (Folded ?? []).Where(r => Usable(r, fingerprints: true))],
        Own = [.. (Own ?? []).Where(r => Usable(r, fingerprints: false))],
    };

    private static bool Usable(int[]? r, bool fingerprints) => r is not null
        && (r.Length == (fingerprints ? 2 : 4) || r.Length == 4)
        && r[0] >= 0 && r[1] > r[0] && (r.Length == 2 || r[2] == r[1] - r[0]);
}

/// <summary>The folds of the files a folder's window opened: each file's as it last closed, the latest first, so one
/// opened again opens folded as it was, after a restart too; the oldest go past <see cref="Kept"/> files. A file whose
/// regions were never found (its language server had not answered when it closed) keeps what it had: remembering it
/// then would overwrite its folds with nothing folded. A fold kept with its text's fingerprint is restored only where
/// that text still stands between its start and end, so text another program put earlier in the file cannot make it
/// fold the wrong stretch; a file changed on disk since loses its folds, as upstream's exact matching lost those that
/// no longer stood where they stood.</summary>
public sealed class FoldMemory
{
    public const int Kept = 200;

    private readonly List<KeptFolds> files = [];
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private KeptFile<KeptFolds[]>? kept;
    private bool pending;
    private readonly List<string> changedPaths = [];
    private readonly List<(string From, string To)> changedMoves = [];

    /// <summary>The folder's folds file under <paramref name="folder"/> (null keeps them in memory alone, as a window
    /// with no folder open does), its tick writing a change after the pause.</summary>
    internal void Keep(string? folder)
    {
        if (folder == null)
        {
            return;
        }
        KeptFile<KeptFolds[]> file = new(Path.Combine(folder, "folds.json"), () => []);
        Restore(file.Value);
        kept = file;
        save.Tick += (_, _) => Flush();
    }

    /// <summary>A stretch's fingerprint: its length and a hash of its text, both bounded however long the stretch is.
    /// The hash is FNV-1a over its characters, the same in every Wayfarer, unlike a string's own hash code.</summary>
    internal static (int Length, int Hash) FingerprintOf(string text)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            return (text.Length, (int)hash);
        }
    }

    /// <summary>Whether <paramref name="textOf"/> (the file's text where a fold stands, by its start and length) still
    /// holds the entry's fingerprinted text; an entry without a fingerprint, and no text to check against, match.</summary>
    private static bool Matches(int[] entry, Func<int, int, string?>? textOf)
    {
        if (entry.Length < 4 || textOf is null)
        {
            return true;
        }
        if (textOf(entry[0], entry[1] - entry[0]) is not { } text)
        {
            return false;
        }
        (int length, int hash) = FingerprintOf(text);
        return length == entry[2] && hash == entry[3];
    }

    /// <summary>What <paramref name="start"/>..<paramref name="end"/> is kept as: its start and end with the fingerprint
    /// of the text between them where <paramref name="textOf"/> gives that text, its start and end alone where none is
    /// given (as a caller with no text to give writes), and null where text was asked for and cannot be had there.</summary>
    private static int[]? Entry(int start, int end, Func<int, int, string?>? textOf)
    {
        if (textOf is null)
        {
            return [start, end];
        }
        string? text = textOf(start, end - start);
        if (text is null || text.Length != end - start)
        {
            return null;
        }
        (int length, int hash) = FingerprintOf(text);
        return [start, end, length, hash];
    }

    /// <summary>Whether any folds are kept for a file.</summary>
    public bool Has(string path) => files.Any(f => PathNames.Same(f.Path, path));

    /// <summary>Which regions a file opens folded: those it closed with, by where they start and end and, where they
    /// were kept with a fingerprint, where that text still stands; null for a file it has none of, where Settings'
    /// Code Folding decides instead.</summary>
    public Func<FoldRegion, bool>? Of(string path, Func<int, int, string?>? textOf = null)
    {
        KeptFolds? kept = files.FirstOrDefault(f => PathNames.Same(f.Path, path));
        if (kept is null || kept is { Unsettled: true, Folded.Count: 0 })
        {
            return null;
        }
        List<int[]> folded = kept.Folded;
        return region => folded.Any(f => f[0] == region.Start && f[1] == region.End && Matches(f, textOf));
    }

    /// <summary>The stretches a file closed with folded by the person themselves whose fingerprinted text still stands
    /// where it stood; none for a file it has none of, and none written before fingerprints were kept.</summary>
    public IReadOnlyList<(int Start, int End)> OwnOf(string path, Func<int, int, string?>? textOf = null) =>
        files.FirstOrDefault(f => PathNames.Same(f.Path, path)) is { } kept
            ? [.. kept.Own.Where(f => Matches(f, textOf)).Select(f => (f[0], f[1]))]
            : [];

    /// <summary>Keeps a file's folds as they stand, once its regions have been found. Before that (its language
    /// server had not answered when it closed) its regular folds keep what they had - overwritten with "nothing
    /// folded" would lose them - and only the person's own folds, which stand in the regions already (laid there at
    /// once when the file opened, or they would be lost here), are kept.
    /// An own fold the person unfolded is let go, and one an edit emptied with it.</summary>
    public void Remember(string path, IReadOnlyList<FoldRegion> regions, bool foldsFound, Func<int, int, string?>? textOf = null)
    {
        List<int[]> own = [.. regions.Where(r => r is { Folded: true, Kind: FoldKind.Own } && r.End > r.Start)
            .Select(r => Entry(r.Start, r.End, textOf)).OfType<int[]>()];
        List<int[]> folded = [.. regions.Where(r => r.Folded && r.Kind != FoldKind.Own)
            .Select(r => Entry(r.Start, r.End, textOf)).OfType<int[]>()];
        RememberHashed(path, folded, own, foldsFound);
    }

    /// <summary>Keeps a file's folds from entries already fingerprinted (<see cref="FingerprintOf"/>), as
    /// <see cref="Remember"/> keeps them from its regions: the window hashes on a background thread after a
    /// pause and keeps the result here, on its thread. An entry the same as the one this window loaded or last
    /// kept is not kept again and marks nothing changed, so a window closing with folds it never touched
    /// overwrites nothing another window kept for the same file since.</summary>
    internal void RememberHashed(string path, List<int[]> folded, List<int[]> own, bool foldsFound)
    {
        KeptFolds? kept = files.FirstOrDefault(f => PathNames.Same(f.Path, path));
        if (!foldsFound)
        {
            if (kept is null && own.Count == 0)
            {
                return;
            }
            List<int[]> keptFolded = kept?.Folded ?? [];
            if (kept is not null && SameEntries(kept.Own, own))
            {
                return;
            }
            KeptFolds unsettled = new() { Path = path, Folded = keptFolded, Own = own, Unsettled = true };
            if (kept is not null)
            {
                files[files.IndexOf(kept)] = unsettled;
            }
            else
            {
                files.Insert(0, unsettled);
            }
            Trim();
            Changed(path);
            return;
        }
        if (kept is not null && SameEntries(kept.Folded, folded) && SameEntries(kept.Own, own))
        {
            return;
        }
        files.RemoveAll(f => PathNames.Same(f.Path, path));
        files.Insert(0, new KeptFolds { Path = path, Folded = folded, Own = own });
        Trim();
        Changed(path);
    }

    private static bool SameEntries(IReadOnlyList<int[]> a, IReadOnlyList<int[]> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First.SequenceEqual(pair.Second));

    private void Trim()
    {
        if (files.Count > Kept)
        {
            files.RemoveRange(Kept, files.Count - Kept);
        }
    }

    /// <summary>Carries a file's, or every file in a folder's, kept folds to where it moved, as bookmarks do.</summary>
    public void Move(string from, string to)
    {
        bool moved = false;
        foreach (KeptFolds file in files.Where(f => PathNames.Within(f.Path, from)).ToList())
        {
            // KeptFolds is replaced whole, as its Path has no setter.
            int at = files.IndexOf(file);
            string movedPath = PathNames.Moved(file.Path, from, to);
            files[at] = file with { Path = movedPath };
            if (!changedPaths.Contains(movedPath, PathNames.Comparer))
            {
                changedPaths.Add(movedPath);
            }
            moved = true;
        }
        if (moved)
        {
            changedMoves.Add((from, to));
            Changed();
        }
    }

    /// <summary>Every file's folds, as they stand, in the order they closed.</summary>
    public KeptFolds[] Capture() => [.. files.Take(Kept)];

    /// <summary>Sets the folds a folder kept, a file without its path left out and the oldest past <see cref="Kept"/>.</summary>
    public void Restore(IEnumerable<KeptFolds> keptFolds)
    {
        files.Clear();
        files.AddRange(keptFolds.Where(f => f is { Path.Length: > 0 }).Take(Kept).Select(f => f.Clamped()));
    }

    private static KeptFolds Copy(KeptFolds entry) => entry with
    {
        Folded = [.. entry.Folded.Select(f => (int[])f.Clone())],
        Own = [.. entry.Own.Select(f => (int[])f.Clone())],
    };

    /// <summary>Merges what one window changed (and moved) into what the folds file holds now, as another Wayfarer on
    /// the same folder may have written it since this one read it: the moves carried over its entries, its changed
    /// files put at the front in the order they closed, the rest after them, and the oldest past <see cref="Kept"/>
    /// let go - never the whole list from a stale copy, which would lose the other Wayfarer's folds.</summary>
    internal static KeptFolds[] MergeKept(KeptFolds[] current, IReadOnlyList<KeptFolds> changed,
        IReadOnlyList<(string From, string To)> moves)
    {
        List<KeptFolds> merged = [.. current.Where(f => f is { Path.Length: > 0 }).Select(f => f.Clamped())];
        foreach ((string from, string to) in moves)
        {
            for (int i = 0; i < merged.Count; i++)
            {
                if (PathNames.Within(merged[i].Path, from))
                {
                    merged[i] = merged[i] with { Path = PathNames.Moved(merged[i].Path, from, to) };
                }
            }
        }
        List<KeptFolds> result = [];
        foreach (KeptFolds entry in changed)
        {
            merged.RemoveAll(f => PathNames.Same(f.Path, entry.Path));
            result.Add(entry.Clamped());
        }
        result.AddRange(merged);
        return [.. result.Take(Kept)];
    }

    /// <summary>Writes the files this window changed (and its moves) over what the folds file holds now, at once, as
    /// the window or its session closes.</summary>
    internal void Flush()
    {
        if (!pending && changedPaths.Count == 0 && changedMoves.Count == 0)
        {
            return;
        }
        pending = false;
        save.Stop();
        List<KeptFolds> changed = [.. changedPaths
            .Select(path => files.FirstOrDefault(f => PathNames.Same(f.Path, path)))
            .OfType<KeptFolds>().Select(Copy)];
        // In the order they closed in this window, latest first, as Capture has them.
        changed.Sort((a, b) => files.FindIndex(f => PathNames.Same(f.Path, a.Path))
            .CompareTo(files.FindIndex(f => PathNames.Same(f.Path, b.Path))));
        List<(string From, string To)> moves = [.. changedMoves];
        changedPaths.Clear();
        changedMoves.Clear();
        if (kept is not null)
        {
            kept.Change(current => MergeKept(current, changed, moves));
        }
    }

    private void Changed(string? path = null)
    {
        if (path is not null && !changedPaths.Contains(path, PathNames.Comparer))
        {
            changedPaths.Add(path);
        }
        pending = true;
        if (kept is not null)
        {
            save.Stop();
            save.Start();
        }
    }
}
