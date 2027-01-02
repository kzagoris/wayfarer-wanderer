using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>What a Rollback took, kept in memory so Undo brings it back while the window's folder is open: each file as it
/// was and as the rollback left it (its bytes, its mode, a link as a link), what git's index held of them, and the new
/// files it moved to the Trash. Undo and Redo put it whole or not at all, and only while every one of them is still as the
/// last put left it. A submodule's checkout is not kept, nor more than <see cref="MostBytes"/> of files: the question a
/// rollback asks says so before (<see cref="LostWords"/>).</summary>
public sealed class KeptRollback : CommandHistory.IPart
{
    /// <summary>The most bytes of files one rollback keeps.</summary>
    public const long MostBytes = 32L * 1024 * 1024;

    private readonly VcsController vcs;
    private readonly Git repository;
    private readonly string[] tracked;
    private readonly List<(Trashed Item, bool InTrash, long? Stamp, bool InTheWay)> trashed = [];
    private Held[] before = [];
    private Held[] after = [];
    private string indexBefore = string.Empty;
    private string indexAfter = string.Empty;

    private KeptRollback(VcsController vcs, Git repository, IReadOnlyList<FileChange> changes)
    {
        this.vcs = vcs;
        this.repository = repository;
        tracked = PathsOf(changes);
        Name = changes.Count == 1 ? $"Rollback {changes[0].Name}" : $"Rollback of {changes.Count} files";
    }

    /// <summary>What Undo calls it.</summary>
    public string Name { get; }

    /// <summary>The repository's folder it was made in.</summary>
    public string Root => repository.Root;

    public IReadOnlyList<string> Paths => [.. tracked, .. trashed.Select(t => t.Item.From)];

    public long Size => before.Sum(f => f.Bytes?.LongLength ?? 0) + after.Sum(f => f.Bytes?.LongLength ?? 0);

    /// <summary>Why no Undo brings back a rollback's changes to files git has; null where one does. Read from the disk.</summary>
    public static string? WhyNotKept(IReadOnlyList<FileChange> changes)
    {
        long bytes = 0;
        foreach (string path in PathsOf(changes))
        {
            FileInfo file = new(path);
            if (file.LinkTarget is null && Directory.Exists(path))
            {
                return $"{file.Name} is a folder now";
            }
            bytes += file.LinkTarget is null && file.Exists ? file.Length : 0;
        }
        return bytes > MostBytes ? "they are too large to keep" : null;
    }

    /// <summary>What a rollback of <paramref name="changes"/> does beside putting files back, as its question says it, each a
    /// sentence: files added to Git stay on disk, new files go to the Trash, and whether Undo brings the rest back
    /// (<paramref name="undo"/>: the words that say it does).</summary>
    public static IEnumerable<string> LostWords(IReadOnlyList<FileChange> changes, string undo = "Undo brings it all back.")
    {
        if (changes.Any(c => c.Kind is ChangeKind.Added))
        {
            yield return "Files added to Git stay on disk, unversioned.";
        }
        if (changes.Any(c => c.Kind is ChangeKind.Unversioned))
        {
            yield return "Unversioned files are moved to the Trash.";
        }
        if (WhyNotKept(changes) is { } why)
        {
            yield return $"This cannot be undone: {why}.";
        }
        else if (changes.Any(IsSubmodule))
        {
            yield return changes.All(IsSubmodule) ? "This cannot be undone." : "Undo does not bring back a submodule's checkout.";
        }
        else
        {
            yield return undo;
        }
    }

    /// <summary>The files and git's index as they stand before a rollback of <paramref name="changes"/>, read off the window's
    /// thread; null where they cannot be kept (<see cref="WhyNotKept"/>) or none is git's to put back. What git cannot say
    /// of its index is a <see cref="GitUnreadException"/>, and a file that does not read an IOException or
    /// UnauthorizedAccessException, so nothing is rolled back that Undo was said to bring back.</summary>
    internal static async Task<KeptRollback?> TakeAsync(VcsController vcs, Git repository, IReadOnlyList<FileChange> changes, IReadOnlyList<Trashed>? inTheWay = null)
    {
        KeptRollback kept = new(vcs, repository, changes);
        if (await BackgroundWork.Run(() => WhyNotKept(changes)) is not null || changes.All(IsSubmodule))
        {
            return null;
        }
        if (inTheWay is { Count: > 0 })
        {
            kept.trashed.AddRange(inTheWay.Select(t => (t, true, (long?)null, true)));
        }
        kept.before = await BackgroundWork.Run(() => kept.Read());
        kept.indexBefore = kept.tracked.Length == 0 ? string.Empty : await repository.IndexOfAsync(kept.tracked);
        return kept;
    }

    /// <summary>The files as the rollback left them, with what it moved to the Trash: whether it changed anything to undo.</summary>
    internal async Task<bool> RolledAsync(IReadOnlyList<Trashed> moved)
    {
        trashed.AddRange(moved.Select(t => (t, true, (long?)null, false)));
        after = await BackgroundWork.Run(Read);
        indexAfter = tracked.Length == 0 ? string.Empty : await repository.IndexOfAsync(tracked);
        return trashed.Count > 0 || indexBefore != indexAfter || !before.SequenceEqual(after);
    }

    public Task<string?> PutAsync(bool redo) => vcs.PutRollbackAsync(this, redo);

    /// <summary>Puts it back (or rolls back again, given true), off the window's thread: why not, everything as it was.</summary>
    internal Task<string?> ApplyAsync(bool redo) => BackgroundWork.Run(async () =>
    {
        (Held[] standing, Held[] wanted) = redo ? (before, after) : (after, before);
        (string indexed, string index) = redo ? (indexBefore, indexAfter) : (indexAfter, indexBefore);
        List<int> put = [];
        List<int> carried = [];
        try
        {
            foreach (Held file in standing)
            {
                if (redo && ClearBefore(file.Path))
                {
                    continue;
                }
                if (WhyOutside(file.Path) is { } outside)
                {
                    return outside;
                }
                if (Read(file.Path) != file)
                {
                    return $"{Path.GetFileName(file.Path)} changed since";
                }
            }
            foreach ((Trashed item, bool inTrash, long? stamp, bool inTheWay) in trashed)
            {
                if (WhyOutside(item.From) is { } outside)
                {
                    return outside;
                }
                if (inTrash != !redo || (redo ? !Trash.Stands(item.From) : !Trash.Holds(item)))
                {
                    return redo ? $"{Path.GetFileName(item.From)} is gone" : $"{Path.GetFileName(item.From)} is no longer in the Trash";
                }
                if (redo && (stamp is null || StampOf(item.From) != stamp))
                {
                    return $"{Path.GetFileName(item.From)} changed since";
                }
                if (!redo && Trash.Stands(item.From) && !tracked.Contains(item.From, PathNames.Comparer)
                    && !(inTheWay && tracked.Any(p => PathNames.IsUnder(p, item.From))))
                {
                    return $"{Path.GetFileName(item.From)} is there again";
                }
            }
            if (tracked.Length > 0 && await repository.IndexOfAsync(tracked) != indexed)
            {
                return "what is staged of its files changed since";
            }
            if (redo)
            {
                for (int i = 0; i < trashed.Count; i++)
                {
                    if (trashed[i].InTheWay)
                    {
                        Carry(i, toTrash: true);
                        carried.Add(i);
                    }
                }
            }
            for (int i = 0; i < wanted.Length; i++)
            {
                put.Add(i);
                Put(standing[i], wanted[i]);
                if (!redo && wanted[i].Bytes is null && wanted[i].Link is null)
                {
                    ClearEmptyParents(wanted[i].Path);
                }
            }
            for (int i = 0; i < trashed.Count; i++)
            {
                if (!redo || !trashed[i].InTheWay)
                {
                    Carry(i, redo);
                    carried.Add(i);
                }
            }
            if (tracked.Length > 0 && await repository.PutIndexAsync(index) is { Succeeded: false } refused)
            {
                Back();
                return refused.Message;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException or GitUnreadException)
        {
            Back();
            return error.Message;
        }

        bool ClearBefore(string path) => trashed.Any(t => t.InTheWay && PathNames.Within(path, t.Item.From));

        // Remove empty folders that stood where an item in the way (a file/link that replaced a folder) goes back.
        void ClearEmptyParents(string path)
        {
            foreach ((Trashed item, _, _, bool inTheWay) in trashed)
            {
                if (!inTheWay || !PathNames.IsUnder(path, item.From))
                {
                    continue;
                }
                for (string? dir = Path.GetDirectoryName(path); dir is not null && PathNames.Within(dir, item.From); dir = Path.GetDirectoryName(dir))
                {
                    if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        break;
                    }
                    Directory.Delete(dir);
                }
            }
        }

        // Each as it stood before this put; one that does not go back is left, said in the log.
        void Back()
        {
            foreach (int i in Enumerable.Reverse(carried).Where(i => !redo || !trashed[i].InTheWay))
            {
                Quietly(() => Carry(i, !redo), trashed[i].Item.From);
            }
            foreach (int i in Enumerable.Reverse(put))
            {
                Quietly(() =>
                {
                    Put(wanted[i], standing[i]);
                    if (redo && standing[i].Bytes is null && standing[i].Link is null)
                    {
                        ClearEmptyParents(standing[i].Path);
                    }
                }, standing[i].Path);
            }
            if (redo)
            {
                foreach (int i in Enumerable.Reverse(carried).Where(i => trashed[i].InTheWay))
                {
                    Quietly(() => Carry(i, toTrash: false), trashed[i].Item.From);
                }
            }
        }
    });

    private static void Quietly(Action back, string path)
    {
        try
        {
            back();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            IdeErrors.Write($"Undo of a rollback: {Path.GetFileName(path)} could not be put back: {error.Message}");
        }
    }

    /// <summary>One new file to the Trash again, or back out of it.</summary>
    private void Carry(int index, bool toTrash)
    {
        (Trashed item, _, _, bool inTheWay) = trashed[index];
        if (toTrash)
        {
            trashed[index] = (Trash.Move(item.From) ?? item, true, null, inTheWay);
        }
        else
        {
            Trash.PutBack(item);
            trashed[index] = (item, false, null, inTheWay);
            trashed[index] = (item, false, StampOf(item.From), inTheWay);
        }
    }

    /// <summary>A new file (or a folder of them) as it came back from the Trash, told by names, sizes and times rather than
    /// read, as it may be of any size: an edit since is seen, so Redo takes nothing newer away. A link is not followed.</summary>
    private static long StampOf(string path)
    {
        FileInfo file = new(path);
        if (file.LinkTarget is { } link)
        {
            return HashCode.Combine(path, link);
        }
        if (!Directory.Exists(path))
        {
            return HashCode.Combine(path, file.Exists ? file.Length : -1, file.LastWriteTimeUtc, OperatingSystem.IsWindows() ? default : file.UnixFileMode);
        }
        // Summed, as a folder names its entries in no order.
        long stamp = HashCode.Combine(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            stamp = unchecked(stamp + StampOf(entry));
        }
        return stamp;
    }

    /// <summary>Why a path is not the repository's to write now: a folder over it became a link that leads elsewhere.</summary>
    private string? WhyOutside(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        string root = PathNames.Canonical(repository.Root);
        string expected = PathNames.Same(folder, repository.Root) ? root : Path.Combine(root, Path.GetRelativePath(repository.Root, folder));
        return PathNames.Same(PathNames.Canonical(folder), expected)
            ? null : $"{Path.GetFileName(path)} is behind a link now";
    }

    private Held[] Read() => [.. tracked.Select(Read)];

    /// <summary>A file as the disk has it, none of it where it is not there; a link is read as itself, never what it leads to.</summary>
    private static Held Read(string path)
    {
        FileInfo file = new(path);
        if (file.LinkTarget is { } link)
        {
            return new Held(path, null, link, null);
        }
        if (!file.Exists)
        {
            return Directory.Exists(path) ? throw new IOException($"{file.Name} is a folder now") : new Held(path, null, null, null);
        }
        if (file.Length > MostBytes)
        {
            throw new IOException($"{file.Name} is too large to keep");
        }
        return new Held(path, File.ReadAllBytes(path), null, OperatingSystem.IsWindows() ? null : file.UnixFileMode);
    }

    private static void Put(Held standing, Held wanted)
    {
        if (standing == wanted)
        {
            return;
        }
        if (wanted.Bytes is { } bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(wanted.Path)!);
            AtomicFile.Write(wanted.Path, bytes, wanted.Mode);
            if (!OperatingSystem.IsWindows() && wanted.Mode is { } mode)
            {
                File.SetUnixFileMode(wanted.Path, mode);
            }
            return;
        }
        // Not there, its folder may not be either, which a delete throws of.
        if (standing.Bytes is not null || standing.Link is not null)
        {
            File.Delete(wanted.Path);
        }
        if (wanted.Link is { } link)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(wanted.Path)!);
            File.CreateSymbolicLink(wanted.Path, link);
        }
    }

    /// <summary>The files a rollback of <paramref name="changes"/> writes or takes away, their old names too; one added
    /// alone leaves the index, which is kept of it all the same.</summary>
    private static string[] PathsOf(IReadOnlyList<FileChange> changes) =>
        [.. changes.Where(c => c.Kind is not ChangeKind.Unversioned && !IsSubmodule(c))
            .SelectMany(c => c.From is { } from ? new[] { c.Path, from } : [c.Path]).Distinct(PathNames.Comparer)];

    private static bool IsSubmodule(FileChange change) => change.Submodule.HasFlag(SubmoduleChange.Submodule);

    /// <summary>One file as it stood: its bytes and mode, or where it leads as a link; neither where it was not there.</summary>
    private sealed record Held(string Path, byte[]? Bytes, string? Link, UnixFileMode? Mode)
    {
        public bool Equals(Held? other) => other is not null && Path == other.Path && Link == other.Link && Mode == other.Mode
            && (Bytes is null) == (other.Bytes is null) && Bytes.AsSpan().SequenceEqual(other.Bytes);

        public override int GetHashCode() => HashCode.Combine(Path, Link, Bytes?.Length);
    }
}
