using System.Text;
using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The worktrees Wayfarer windows show, in this process and in others: each window holds the Git working
/// tree its folder belongs to (<see cref="GitRootOf"/>) for as long as it shows it, by a lock file in the shared
/// state folder (<paramref name="stateFolder"/> of <see cref="Hold"/>) that another Wayfarer process holding the
/// same worktree keeps held, so removing a worktree can refuse one a window of another process shows, and Open Worktree…
/// can mark it. The window holding the lock also watches for a file beside it (<see cref="AskPathFor"/>) by which another
/// Wayfarer asks it to come forward (<see cref="AskForwardAsync"/>). The registry is thread-safe: a removal rechecks it on its worker, immediately before the folder moves.</summary>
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

        /// <summary>Hears another Wayfarer ask the window forward, while this process holds the lock.</summary>
        public WatchedFile? Asks;
    }

    /// <summary>What a Wayfarer asks of the window on a worktree, beside coming forward: a file to open and its caret's line
    /// and column from 0, or none.</summary>
    private sealed record Ask(string? File, int? Line, int? Column);

    private sealed class Lease(Entry entry, EditorWindow window) : IDisposable
    {
        private bool done;

        public void Dispose()
        {
            WatchedFile? asks = null;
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
                    (asks, entry.Asks) = (entry.Asks, null);
                    entry.Lock?.Dispose();
                    entry.Lock = null;
                    Held.Remove(entry.Key);
                }
            }
            // Outside the lock, which an asking heard at this moment waits for.
            asks?.Dispose();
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

    /// <summary>The file by which another Wayfarer asks the window holding <paramref name="root"/>'s lock to come forward.</summary>
    internal static string AskPathFor(string root, string stateFolder) => Path.ChangeExtension(LockPathFor(root, stateFolder), ".ask");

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
            if (entry.Lock is null && (entry.Lock = TryLock(entry)) is not null)
            {
                entry.Asks = HearAsks(entry);
            }
            return new Lease(entry, window);
        }
    }

    /// <summary>The window other than <paramref name="one"/> in this process that shows the working tree at
    /// <paramref name="root"/>, or null.</summary>
    internal static EditorWindow? AnotherWindow(string root, EditorWindow? one)
    {
        string canonical = PathNames.Canonical(root);
        lock (Gate)
        {
            return Held.Values.Where(entry => PathNames.Same(entry.Root, canonical))
                .SelectMany(entry => entry.Windows).FirstOrDefault(window => !ReferenceEquals(window, one));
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
        string path = LockPathFor(canonical, stateFolder);
        if (!File.Exists(path))
        {
            // Never made only to be tried: a window taking it in that moment would find it held.
            return false;
        }
        try
        {
            // Ours to take for a moment, and given straight back: nothing holds it.
            using FileStream probe = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return false;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>How long a window asked to come forward has to take the asking.</summary>
    internal static TimeSpan AskLimit { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Asks the window of another process holding the working tree at <paramref name="root"/> to come forward, with
    /// a file to open there where one is given: whether it took the asking within <see cref="AskLimit"/>; one it did not
    /// take is taken back. Any thread.</summary>
    internal static async Task<bool> AskForwardAsync(string root, string stateFolder, string? file, TextPosition? caret)
    {
        string path = AskPathFor(root, stateFolder);
        try
        {
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(new Ask(file, caret?.Line, caret?.Column)));
            for (long began = Environment.TickCount64; Environment.TickCount64 - began < AskLimit.TotalMilliseconds;)
            {
                await Task.Delay(20).ConfigureAwait(false);
                if (!File.Exists(path))
                {
                    return true;
                }
            }
            // Taken back by the move that takes it, so it is either ours again or the window's, never both.
            return Taken(path) is null;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What is said where the window on a worktree did not come forward.</summary>
    internal static string DidNotCome(string root) =>
        $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(root))} is open in another window, which did not come forward";

    /// <summary>Hears what other Wayfarers ask of the window on a worktree whose lock this process holds; null where its folder
    /// cannot be watched, and the asking goes unanswered.</summary>
    private static WatchedFile? HearAsks(Entry entry)
    {
        string path = AskPathFor(entry.Root, entry.Folder!);
        try
        {
            // One left by a Wayfarer that ended as it asked is nobody's now.
            File.Delete(path);
            return new WatchedFile(path, "Open worktrees", _ =>
            {
                Answer(entry, path);
                return true;
            }, asSeen: true);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            IdeLog.Write(IdeLog.Ide, $"Other windows cannot ask for the one on {entry.Root}: {refused.Message}");
            return null;
        }
    }

    /// <summary>Takes what another Wayfarer asks of the window on a worktree, and brings the window forward. Any thread.</summary>
    private static void Answer(Entry entry, string path)
    {
        EditorWindow? window;
        lock (Gate)
        {
            window = entry.Windows.FirstOrDefault();
        }
        if (window is null || Taken(path) is not { } asked)
        {
            return;
        }
        TextPosition? caret = asked is { Line: int line and >= 0, Column: int column and >= 0 } ? new TextPosition(line, column) : null;
        UiThread.Post(() => window.BringForward(asked.File, caret));
    }

    /// <summary>An asking taken off the disk by a move only one side can make, or null where it is there no longer.</summary>
    private static Ask? Taken(string path)
    {
        string taken = $"{path}.{Environment.ProcessId}";
        try
        {
            File.Move(path, taken, overwrite: true);
            byte[] said = File.ReadAllBytes(taken);
            File.Delete(taken);
            return JsonSerializer.Deserialize<Ask>(said) ?? new Ask(null, null, null);
        }
        catch (JsonException)
        {
            // Another version's words: the window still comes.
            return new Ask(null, null, null);
        }
        catch (Exception gone) when (gone is IOException or UnauthorizedAccessException)
        {
            return null;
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
