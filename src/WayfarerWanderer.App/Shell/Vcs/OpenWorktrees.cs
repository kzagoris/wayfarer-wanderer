using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The worktrees Wayfarer windows show, in this process and in others: each window holds the Git working
/// tree its folder belongs to (<see cref="GitRootOf"/>) for as long as it shows it, by a lock file in the shared
/// state folder (<paramref name="stateFolder"/> of <see cref="Hold"/>) that another Wayfarer process holding the
/// same worktree keeps held, so removing a worktree can refuse one a window of another process shows. The registry
/// is thread-safe: a removal rechecks it on its worker, immediately before the folder moves.</summary>
public static class OpenWorktrees
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Held = new(StringComparer.Ordinal);

    private sealed class Entry(string key, string root, string? folder)
    {
        public string Key { get; } = key;

        public string Root { get; } = root;

        public string? Folder { get; } = folder;

        public List<EditorWindow> Windows { get; } = [];

        public FileStream? Lock;
    }

    private sealed class Lease(Entry entry, EditorWindow window) : IDisposable
    {
        private bool done;

        public void Dispose()
        {
            lock (Gate)
            {
                if (done)
                {
                    return;
                }
                done = true;
                entry.Windows.Remove(window);
                if (entry.Windows.Count == 0)
                {
                    entry.Lock?.Dispose();
                    entry.Lock = null;
                    Held.Remove(entry.Key);
                }
            }
        }
    }

    /// <summary>The Git working tree <paramref name="folder"/> belongs to: the folder holding its <c>.git</c> at or
    /// above it, itself where none does. A folder opened below a worktree's top therefore belongs to that worktree.</summary>
    public static string GitRootOf(string folder)
    {
        string at = PathNames.Canonical(folder);
        for (string? dir = at; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return dir;
            }
        }
        return at;
    }

    /// <summary>The lock file a state folder keeps for <paramref name="root"/>'s hold.</summary>
    internal static string LockPathFor(string root, string stateFolder)
    {
        string canonical = PathNames.Canonical(root);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(canonical));
        return Path.Combine(stateFolder, "open-worktrees", $"{name}-{FileNames.Hash(canonical, 12)}.lock");
    }

    /// <summary>Shows <paramref name="window"/> on the working tree of <paramref name="sessionRoot"/> until disposed,
    /// holding its lock file in <paramref name="stateFolder"/> where there is one (none in a headless run with no
    /// state folder: this process's windows are then the only ones there are to know of).</summary>
    internal static IDisposable Hold(EditorWindow window, string sessionRoot, string? stateFolder)
    {
        string root = GitRootOf(sessionRoot);
        string key = KeyOf(root, stateFolder);
        lock (Gate)
        {
            if (!Held.TryGetValue(key, out Entry? entry))
            {
                entry = new Entry(key, root, stateFolder);
                Held[key] = entry;
            }
            entry.Windows.Add(window);
            entry.Lock ??= TryLock(entry);
            return new Lease(entry, window);
        }
    }

    /// <summary>Whether a window other than <paramref name="remover"/> in this process shows the working tree at
    /// <paramref name="root"/>.</summary>
    internal static bool AnotherWindowShows(string root, EditorWindow? remover)
    {
        string canonical = PathNames.Canonical(root);
        lock (Gate)
        {
            return Held.Values.Any(entry => PathNames.Same(entry.Root, canonical)
                && entry.Windows.Any(window => !ReferenceEquals(window, remover)));
        }
    }

    /// <summary>Whether a Wayfarer of another process shows the working tree at <paramref name="root"/>: its lock
    /// file in <paramref name="stateFolder"/> is held by a stream this process does not hold. Where this process
    /// holds it (or no state folder is kept), no other process does.</summary>
    internal static bool HeldElsewhere(string root, string? stateFolder)
    {
        if (stateFolder is null)
        {
            return false;
        }
        string canonical = PathNames.Canonical(root);
        lock (Gate)
        {
            if (Held.Values.Any(entry => PathNames.Same(entry.Root, canonical) && entry.Lock is not null))
            {
                return false;
            }
        }
        try
        {
            // Ours to take for a moment, and given straight back: nothing holds it.
            using FileStream probe = new(LockPathFor(canonical, stateFolder), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return false;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static FileStream? TryLock(Entry entry)
    {
        if (entry.Folder is null)
        {
            return null;
        }
        try
        {
            string path = LockPathFor(entry.Root, entry.Folder);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FileStream held = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            byte[] who = Encoding.UTF8.GetBytes($"{Environment.ProcessId} {entry.Root}\n");
            held.Write(who, 0, who.Length);
            held.Flush();
            return held;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            // Another process shows it: this window shows it too, and says so in this process's registry.
            return null;
        }
    }

    private static string KeyOf(string root, string? folder) => root + "\n" + (folder ?? string.Empty);
}
