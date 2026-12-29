// From Passenger 213a9ba5 src/Passenger.App/History/LocalHistory.cs, MIT (notices/Passenger/LICENSE): without the
// activities over files alone (Over, its claims) and the saves named on a flow of their own (Activity.Own), which only
// upstream's refactorings and agents' changes use; without the look before a Git operation (LookBeforeAsync) and a
// delete's capture (CaptureAsync, Retaken, Deleted), whose deletions the folder watcher's notice keeps; the folders it
// passes over Wayfarer's (version control, the IDE's and the build tools' own, dependencies, build output outside a
// source tree) in place of IgnoredFolders and FolderWalk.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.History;

/// <summary>What Local History kept of a path: its content as first seen, a change to it, its making, its deletion, its
/// move, or a label (the person's own, or the IDE's).</summary>
public enum HistoryKind
{
    Seen,
    Changed,
    Created,
    Deleted,
    Moved,
    Label,
}

/// <summary>One thing Local History kept, in a change set (what happened together: a save, the changes made elsewhere
/// seen at once, a revert): when, to which path (and where a move took it), its content before and after by hash (null for
/// none: not made yet, or deleted), and the set's name when it has one.</summary>
public sealed record HistoryEvent(long Set, DateTimeOffset Time, HistoryKind Kind, string? Path, string? To, string? Before, string? After,
    string? Name, bool System = false);

/// <summary>How long and how much Local History keeps: 5 days of activity (a pause of 12 hours or more counts for
/// nothing, so a holiday keeps what came before it), and no more content than a size; and its clock.</summary>
public sealed record HistoryKeeping(int Days = 5, long Bytes = 256L * 1024 * 1024)
{
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;
}

/// <summary>The Local History of an open folder, under <c>workspaces/&lt;name&gt;-&lt;hash&gt;/localHistory/</c> of the IDE's
/// state, never in the folder: each version of its text files saved, changed elsewhere, deleted or moved, once per hash,
/// compressed, in <c>blobs/</c>, and what happened a line each in <c>changes.log</c>, labels too. It only reads and copies
/// files, never running anything, so a folder not trusted keeps one as a trusted one does. Recording is queued and done in
/// order off the UI thread as background work, so a save only reads the file it writes over; it is pruned to
/// <see cref="HistoryKeeping"/> as it opens and once a day. Another Wayfarer keeping it in the same state (an agent's, over
/// --mcp) appends to the same log, whose lines this one takes in before it keeps what it heard, so a change is kept once.
/// Thread-safe; <see cref="Changed"/> comes on the UI thread.</summary>
public sealed class LocalHistory
{
    /// <summary>The name changes.log keeps for changes made by another program.</summary>
    public const string ExternalChange = "External change";

    /// <summary>The most files of a folder made or deleted the history looks at at once.</summary>
    private const int WalkLimit = 5000;

    /// <summary>The pause between activities past which the time between counts for nothing.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromHours(12);

    /// <summary>How long after a named activity ends the changes seen elsewhere still take its name.</summary>
    private static readonly TimeSpan Lingering = TimeSpan.FromSeconds(2);

    /// <summary>A blob none of the history names is deleted only once it is this old, since another Wayfarer on the same
    /// folder may have written it for a line it is about to add.</summary>
    private static readonly TimeSpan Orphaned = TimeSpan.FromMinutes(10);

    /// <summary>How long a prune waits for another Wayfarer keeping the history in the same state to let go of it.</summary>
    private static readonly TimeSpan HeldFor = TimeSpan.FromSeconds(10);

    /// <summary>How long after a change another Wayfarer on the same state may hear it and keep it as an external change
    /// before the record of the one that made it comes.</summary>
    private static readonly TimeSpan HeardWithin = TimeSpan.FromMinutes(1);

    /// <summary>How long after a change made elsewhere to a file was kept it waits to be read for the next: a program
    /// writing a file without pause (a log, a database in the open folder) has it read, hashed and kept whole this often
    /// at most, its last write kept this long after it at most, where each of its writes was. Settable for tests.</summary>
    internal static TimeSpan ReadAgainAfter = TimeSpan.FromSeconds(10);

    /// <summary>Folders no one keeps a history of: version control, the IDE's and the build tools' own, and dependencies.</summary>
    private static readonly HashSet<string> PassedOver = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".idea", ".gradle", ".kotlin", ".vscode", "node_modules", ".wayfarer",
    };

    /// <summary>Build output folders, passed over outside a source tree (a package named build is kept).</summary>
    private static readonly HashSet<string> BuildOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "target", "out", "bin",
    };

    private static readonly Dictionary<string, LocalHistory> Stores = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    private readonly object gate = new();
    private readonly List<HistoryEvent> events = [];
    private readonly Dictionary<string, string?> known = new(PathNames.Comparer);

    /// <summary>Each path's last change kept (made, changed, deleted or moved), by which a second record of that same change
    /// is told (<see cref="Twice"/>).</summary>
    private readonly Dictionary<string, HistoryEvent> lastChange = new(PathNames.Comparer);

    /// <summary>How far the log has been taken in, on the queue: the byte after the last line read, and that line with its
    /// break, which a log written again since (pruned) no longer holds there.</summary>
    private long readTo;
    private byte[] readLine = [];

    /// <summary>The lines this store appended where the log could not be read first, on the queue.</summary>
    private readonly HashSet<string> unread = new(StringComparer.Ordinal);

    /// <summary>The saves of each path queued and not yet recorded, whose new content the disk may already hold.</summary>
    private readonly Dictionary<string, int> writing = new(PathNames.Comparer);

    /// <summary>When a change made elsewhere to each file was last kept (<see cref="ReadAgainAfter"/>), a timestamp of
    /// <see cref="Stopwatch.GetTimestamp"/>'s, the files changed since that wait for their turn, and those among them
    /// that came (made, moved in) when noticed, kept with their turn so a rename's two ends are noticed together
    /// again; on the gate.</summary>
    private readonly Dictionary<string, long> readForElsewhere = new(PathNames.Comparer);
    private readonly HashSet<string> waitingTurn = new(PathNames.Comparer);
    private readonly HashSet<string> waitingCome = new(PathNames.Comparer);
    private bool turnComing;

    /// <summary>Which of the files made or changed elsewhere that it does not know are read, on the queue.</summary>
    private readonly BulkArrivals arrivals = new();

    private readonly Queue<Action> jobs = new();
    private readonly string log;
    /// <summary>What the history's lock file is named after (<see cref="Hold"/>), so it is changes.lock beside the log.</summary>
    private readonly string held;
    private readonly string blobs;
    private readonly string stateFolder;
    private bool draining;
    private volatile bool heldElsewhere;
    private bool changed;
    private int users;
    private long lastSet;
    private DateOnly prunedOn;
    private int sincePrune;
    /// <summary>The named activity of the flow now running, if any: an ambient carried with the async flow that
    /// opened it (an agent call, a revert), so overlapping calls each name their own saves and a save made by
    /// anyone else meanwhile — a person's own — is named by neither. Scoped to its paths where it names some.</summary>
    private readonly AsyncLocal<ActivityScope?> currentActivity = new();

    /// <summary>The last ended activity, whose name what the folder watcher sees changed a moment after it still
    /// takes (its paths where it named some).</summary>
    private (long Set, string Name, DateTime Until, HashSet<string>? Paths)? lingering;

    private LocalHistory(string folder, string stateFolder, HistoryKeeping keeping)
    {
        Folder = folder;
        this.stateFolder = stateFolder;
        Keeping = keeping;
        Root = Path.Combine(ProjectState.FolderOf(stateFolder, folder), "localHistory");
        log = Path.Combine(Root, "changes.log");
        held = Path.Combine(Root, "changes");
        blobs = Path.Combine(Root, "blobs");
        lastSet = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        // Read first: what is recorded from now on follows what was kept.
        Enqueue(Load);
        FileText.Wrote += OnWrote;
    }

    /// <summary>The open folder whose files it keeps.</summary>
    public string Folder { get; }

    /// <summary>Where it is kept.</summary>
    public string Root { get; }

    public HistoryKeeping Keeping { get; }

    /// <summary>What it kept changed: a change recorded, or old ones pruned. On the UI thread.</summary>
    public event EventHandler? Changed;

    /// <summary>A folder's history, shared by every window of this process that has the folder open with the same state
    /// folder; let go with <see cref="Release"/>. The state folder is made canonical, as the paths noticed are, so the
    /// history keeps nothing written there.</summary>
    public static LocalHistory Open(string folder, string stateFolder, HistoryKeeping keeping)
    {
        stateFolder = PathNames.Canonical(stateFolder);
        string key = ProjectState.FolderOf(stateFolder, folder);
        lock (Stores)
        {
            if (!Stores.TryGetValue(key, out LocalHistory? history))
            {
                history = new LocalHistory(folder, stateFolder, keeping);
                Stores[key] = history;
            }
            history.users++;
            return history;
        }
    }

    /// <summary>A window no longer has the folder open; the last to let go stops recording (what is queued is still
    /// written).</summary>
    public void Release()
    {
        lock (Stores)
        {
            if (--users > 0)
            {
                return;
            }
            Stores.Remove(ProjectState.FolderOf(stateFolder, Folder));
            FileText.Wrote -= OnWrote;
        }
    }

    /// <summary>Names what is recorded until disposed, one change set (an activity: a revert, an agent's call): the
    /// saves made by the flow that opened it while it is under way, and what the folder watcher sees changed by
    /// them a moment after it ends. Nested in one flow, the innermost names them.</summary>
    public Activity During(string name) => During(name, null);

    /// <summary>Names what is recorded until disposed, for <paramref name="paths"/> alone (a folder among them names
    /// all under it): saves of other paths by the same flow are not this activity's.</summary>
    public Activity During(string name, IEnumerable<string>? paths)
    {
        ActivityScope scope = new(NewSet(), name,
            paths is null ? null : [.. paths.Select(PathNames.Canonical)], currentActivity.Value);
        currentActivity.Value = scope;
        return new Activity(this, scope);
    }

    private void End(ActivityScope scope)
    {
        lock (gate)
        {
            lingering = (scope.Set, scope.Name, DateTime.UtcNow + Lingering, scope.Paths);
        }
        if (ReferenceEquals(currentActivity.Value, scope))
        {
            currentActivity.Value = scope.Previous;
        }
    }

    /// <summary>One named activity: its change set, its name, its paths where it names only some, and the activity
    /// it was opened inside.</summary>
    internal sealed class ActivityScope(long set, string name, HashSet<string>? paths, ActivityScope? previous)
    {
        public long Set { get; } = set;

        public string Name { get; } = name;

        public HashSet<string>? Paths { get; } = paths;

        public ActivityScope? Previous { get; } = previous;
    }

    /// <summary>An activity under way until disposed (<see cref="During"/>).</summary>
    public sealed class Activity : IDisposable
    {
        private readonly LocalHistory history;
        private readonly ActivityScope scope;
        private int ended;

        internal Activity(LocalHistory history, ActivityScope scope)
        {
            this.history = history;
            this.scope = scope;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref ended, 1) == 0)
            {
                history.End(scope);
            }
        }
    }

    /// <summary>A file the editor opened, with the bytes it read: its content is known from now on, so a change made
    /// elsewhere has something to compare with; one changed since the history last saw it is an external change.</summary>
    public void Looked(string path, byte[] bytes)
    {
        path = PathNames.Canonical(path);
        if (Keeps(path))
        {
            DateTimeOffset time = Keeping.Clock();
            Enqueue(() => RecordLook(path, bytes, time));
        }
    }

    /// <summary>Paths the folder watcher saw change, with those that <paramref name="came"/> (made, moved in): a file the
    /// history knows is read and compared with what it knew, kept under the activity under way, else as an external
    /// change; one it does not know is kept only as <see cref="BulkArrivals"/> says, as made where it came (in a folder that
    /// came too), else as first seen. A folder that came is looked in for its files, one deleted takes what the history knew
    /// under it, and a file gone whose content another just made has is a move.</summary>
    public void Noticed(IReadOnlyCollection<string> paths, IReadOnlyCollection<string> came)
    {
        List<string> kept = [.. paths.Select(PathNames.Canonical).Where(Keeps).Distinct(PathNames.Comparer)];
        if (kept.Count == 0)
        {
            return;
        }
        DateTimeOffset time = Keeping.Clock();
        DateTime heard = DateTime.UtcNow;
        HashSet<string> come = new(came.Select(PathNames.Canonical).Where(c => kept.Contains(c, PathNames.Comparer)), PathNames.Comparer);
        (long set, string name) = Seen(kept);
        if (name == ExternalChange)
        {
            kept = InTurn(kept, come);
            if (kept.Count == 0)
            {
                return;
            }
            come.IntersectWith(kept);
        }
        Enqueue(() => RecordNotice(kept, come, set, name, time, heard));
    }

    /// <summary>The files of a change made elsewhere to read now: each but one known (come again too, as a program saving by
    /// putting a new file in its place makes it) whose last such change was kept less than <see cref="ReadAgainAfter"/>
    /// ago, which waits for its turn and is noticed again then, as it stands. A notice carrying a file that came keeps
    /// its came files with any file it defers: a rename's destination read now while its source waits would be kept as
    /// made alone, and the pairing of the two as one move lost.</summary>
    private List<string> InTurn(IEnumerable<string> files, IReadOnlySet<string> come)
    {
        long now = Stopwatch.GetTimestamp();
        List<string> all = [.. files];
        List<string> read = [];
        List<string> deferred = [];
        TimeSpan? turn = null;
        lock (gate)
        {
            foreach (string file in all)
            {
                if ((!come.Contains(file) || known.ContainsKey(file)) && readForElsewhere.TryGetValue(file, out long last) && Stopwatch.GetElapsedTime(last, now) < ReadAgainAfter)
                {
                    deferred.Add(file);
                    if (!turnComing)
                    {
                        turnComing = true;
                        turn = ReadAgainAfter - Stopwatch.GetElapsedTime(last, now);
                    }
                    continue;
                }
                read.Add(file);
            }
            if (deferred.Count > 0 && all.Any(come.Contains))
            {
                foreach (string file in read.Where(come.Contains).ToList())
                {
                    read.Remove(file);
                    deferred.Add(file);
                }
            }
            foreach (string file in deferred)
            {
                waitingTurn.Add(file);
                if (come.Contains(file))
                {
                    waitingCome.Add(file);
                }
            }
            if (readForElsewhere.Count > WalkLimit)
            {
                foreach (string old in readForElsewhere.Where(r => Stopwatch.GetElapsedTime(r.Value, now) >= ReadAgainAfter).Select(r => r.Key).ToList())
                {
                    readForElsewhere.Remove(old);
                }
            }
        }
        if (turn is { } wait)
        {
            // Unheld: a program that never stops writing would keep the window from ever being quiet.
            IdeErrors.Observe(Task.Delay(wait).ContinueWith(_ => TakeTurn(), TaskScheduler.Default));
        }
        return read;
    }

    /// <summary>The files waiting their turn are noticed again, as they stand now, those that came still come; one
    /// whose turn has yet to come waits on with its notice's came files.</summary>
    private void TakeTurn()
    {
        List<string> turn;
        List<string> came;
        lock (gate)
        {
            turnComing = false;
            turn = [.. waitingTurn];
            came = [.. waitingCome];
            waitingTurn.Clear();
            waitingCome.Clear();
        }
        Noticed(turn, came);
    }

    /// <summary>A file or folder moved here (a rename in the Project window): its history follows it.</summary>
    public void Moved(string from, string to)
    {
        (from, to) = (PathNames.Canonical(from), PathNames.Canonical(to));
        if (!Keeps(from) && !Keeps(to))
        {
            return;
        }
        (long set, string? name) = Named(from, to);
        DateTimeOffset time = Keeping.Clock();
        Enqueue(() => Append([new HistoryEvent(set, time, HistoryKind.Moved, from, to, null, null, name)]));
    }

    /// <summary>Put Label: a label across the folder's history, now; a system label is the IDE's own.</summary>
    public void Label(string name, bool system = false)
    {
        long set = NewSet();
        DateTimeOffset time = Keeping.Clock();
        Enqueue(() => Append([new HistoryEvent(set, time, HistoryKind.Label, null, null, null, null, name, system)]));
    }

    /// <summary>Takes in, on the queue, what another Wayfarer keeping the history in the same state has kept since the log
    /// was last read: as a window comes in front, or before an agent reads the history.</summary>
    public void LookAgain() => Enqueue(CatchUp);

    /// <summary>Whether what has happened is still being recorded: an agent's look at the history waits for its own saves.</summary>
    public bool IsRecording
    {
        get
        {
            lock (gate)
            {
                return draining || jobs.Count > 0;
            }
        }
    }

    /// <summary>Whether a change waits for another Wayfarer on the same state to let go of the history.</summary>
    public bool WaitsForAnother => heldElsewhere;

    /// <summary>Everything kept so far, oldest first, and the content each path is known to have now (null for deleted).</summary>
    public (IReadOnlyList<HistoryEvent> Events, IReadOnlyDictionary<string, string?> Known) Snapshot()
    {
        lock (gate)
        {
            return ([.. events], new Dictionary<string, string?>(known, PathNames.Comparer));
        }
    }

    /// <summary>A version's bytes, or null when they are no longer kept.</summary>
    public byte[]? Content(string hash)
    {
        try
        {
            using FileStream stream = new(BlobPath(hash), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using BrotliStream brotli = new(stream, CompressionMode.Decompress);
            using MemoryStream bytes = new();
            brotli.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Whether a version's bytes are still kept (not pruned away).</summary>
    public bool Has(string hash) => File.Exists(BlobPath(hash));

    /// <summary>The content hash Local History names bytes by.</summary>
    public static string Hash(ReadOnlySpan<byte> bytes) => FileNames.Hash(bytes, 32);

    /// <summary>Whether the history keeps a path: a file under the folder, outside the folders it passes over, a drive's
    /// Trash at its top and the state store, and neither a save's temporary file nor the system's own.</summary>
    public bool Keeps(string path) =>
        PathNames.IsUnder(path, Folder) && !PathNames.Within(path, stateFolder) && !FileText.IsSaving(path)
        && !PathNames.IsSystemFile(Path.GetFileName(path.AsSpan())) && !InPassedOver(path) && !FreedesktopTrash.InDriveTrash(path);

    /// <summary>Whether text typed in a file and not saved is kept: a file the history keeps, and a DB Deck console, whose
    /// saves it keeps nothing of.</summary>
    public bool KeepsUnsaved(string path) => Keeps(path) || IsConsole(path);

    /// <summary>Whether a file is a DB Deck console of the folder's (<see cref="Database.DatabaseState.IsConsole"/>).</summary>
    public bool IsConsole(string path) => Database.DatabaseState.IsConsole(path, Folder, Path.GetDirectoryName(Root)!);

    /// <summary>Whether a path lies in a folder the history passes over, from the open folder down.</summary>
    private bool InPassedOver(string path)
    {
        string[] parts = PathNames.Below(path, Folder).ToString().Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        bool inSources = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (PassedOver.Contains(parts[i]) || !inSources && BuildOutputs.Contains(parts[i]))
            {
                return true;
            }
            inSources |= parts[i].Equals("src", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>Whether an activity naming <paramref name="paths"/> (none: every path) names <paramref name="path"/>:
    /// it is one of them, or under a folder among them.</summary>
    private static bool Covers(HashSet<string>? paths, string path) =>
        paths is null || paths.Any(p => PathNames.Within(path, p));

    /// <summary>The set and name a save of <paramref name="path"/> is kept under: the activity of the flow saving
    /// it, where it names the path, else a set of its own.</summary>
    private (long Set, string? Name) Named(string path, string? also = null)
    {
        ActivityScope? scope = currentActivity.Value;
        return scope is not null && (Covers(scope.Paths, path) || also is not null && Covers(scope.Paths, also))
            ? (scope.Set, scope.Name)
            : (NewSet(), null);
    }

    /// <summary>The set and name what the folder watcher saw changed is kept under: the activity of the flow that
    /// noticed it (or just ended, for the changes it made that the watcher hears after), where it names one of
    /// the paths, else an external change.</summary>
    private (long Set, string Name) Seen(IReadOnlyCollection<string> paths)
    {
        ActivityScope? scope = currentActivity.Value;
        if (scope is not null && paths.Any(p => Covers(scope.Paths, p)))
        {
            return (scope.Set, scope.Name);
        }
        lock (gate)
        {
            if (lingering is { } after && DateTime.UtcNow < after.Until && paths.Any(p => Covers(after.Paths, p)))
            {
                return (after.Set, after.Name);
            }
        }
        return (NewSet(), ExternalChange);
    }

    private long NewSet() => Interlocked.Increment(ref lastSet);

    private void OnWrote(string path, byte[]? before, byte[]? after)
    {
        // A file written too large to keep is kept no more than a save of one is.
        if (after is null)
        {
            return;
        }
        try
        {
            string full = PathNames.Canonical(path);
            if (!Keeps(full))
            {
                return;
            }
            (long set, string? name) = Named(full);
            DateTimeOffset time = Keeping.Clock();
            lock (gate)
            {
                writing[full] = writing.GetValueOrDefault(full) + 1;
            }
            Enqueue(() =>
            {
                try
                {
                    RecordWrite(full, before, after, set, name, time);
                }
                finally
                {
                    lock (gate)
                    {
                        if (--writing[full] == 0)
                        {
                            writing.Remove(full);
                        }
                    }
                }
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            IdeErrors.Write($"Local History: a save of {path} was not kept: {error.Message}");
        }
    }

    // What follows runs on the queue, one job at a time, in the order they were asked for.

    private void Enqueue(Action job)
    {
        lock (gate)
        {
            jobs.Enqueue(job);
            if (draining)
            {
                return;
            }
            draining = true;
        }
        IdeErrors.Observe(BackgroundWork.Run(Drain));
    }

    private void Drain()
    {
        while (true)
        {
            Action job;
            lock (gate)
            {
                if (jobs.Count == 0)
                {
                    draining = false;
                    break;
                }
                job = jobs.Dequeue();
            }
            try
            {
                job();
                if (sincePrune > 1000 || DateOnly.FromDateTime(Keeping.Clock().LocalDateTime) != prunedOn)
                {
                    Prune();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                IdeErrors.Write($"Local History of {Folder}: {error.Message}");
            }
            catch (Exception error)
            {
                // A fault in one job is the IDE's to report; the queue goes on, so the history never stops recording.
                IdeErrors.Report(error);
            }
        }
        bool raise;
        lock (gate)
        {
            raise = changed;
            changed = false;
        }
        if (raise)
        {
            UiThread.Post(() => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    private void Load()
    {
        try
        {
            // Its copies of the folder's files (a .env, a properties file) are the person's alone.
            OwnFiles.Made(Root);
            OwnFiles.Tree(Root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Local History of {Folder} could not be made the person's alone: {error.Message}");
        }
        using (Hold())
        {
            TakeLog();
        }
        lock (gate)
        {
            foreach (HistoryEvent kept in events)
            {
                lastSet = Math.Max(lastSet, kept.Set);
            }
        }
        Prune();
    }

    /// <summary>Takes in what another Wayfarer on the same state has kept since the log was last read, when the log's length
    /// says it has changed since.</summary>
    private void CatchUp()
    {
        FileInfo file = new(log);
        if ((file.Exists ? file.Length : 0) != readTo)
        {
            using (Hold())
            {
                TryTakeLog();
            }
        }
    }

    /// <summary>Takes in what the log gained (<see cref="TakeLog"/>); a log the disk refuses is read at the next look. Whether
    /// it was read.</summary>
    private bool TryTakeLog()
    {
        try
        {
            TakeLog();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Local History of {Folder}: {error.Message}");
            return false;
        }
    }

    /// <summary>Takes in the log's complete lines past what was read: all of them as the store opens, or when the log was
    /// written again since (pruned), passing over what is held already. A line this build does not read is passed over and
    /// said.</summary>
    private void TakeLog()
    {
        if (!File.Exists(log))
        {
            (readTo, readLine) = (0, []);
            return;
        }
        long from;
        byte[] bytes;
        using (FileStream stream = new(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            from = readTo > 0 && stream.Length >= readTo && Holds(stream, readTo - readLine.Length, readLine) ? readTo : 0;
            stream.Position = from;
            using MemoryStream rest = new();
            stream.CopyTo(rest);
            bytes = rest.ToArray();
        }
        HashSet<string>? had = null;
        if (from == 0 && readTo > 0)
        {
            lock (gate)
            {
                had = [.. events.Select(Key)];
            }
            unread.Clear();
        }
        int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        List<HistoryEvent> read = [];
        int bad = 0;
        int last = 0;
        for (int start = 0; start < end;)
        {
            int stop = Array.IndexOf(bytes, (byte)'\n', start);
            if (stop > start)
            {
                if (Parse(Encoding.UTF8.GetString(bytes, start, stop - start)) is not { } kept)
                {
                    bad++;
                }
                else if (!unread.Remove(Key(kept)) && had?.Contains(Key(kept)) != true)
                {
                    read.Add(kept);
                }
                last = start;
            }
            start = stop + 1;
        }
        if (end > 0 || from == 0)
        {
            (readTo, readLine) = (from + end, bytes[last..end]);
        }
        if (bad > 0)
        {
            IdeErrors.Write($"Local History: {Numbers.Said(bad)} lines of {log} did not read and were passed over");
        }
        lock (gate)
        {
            foreach (HistoryEvent kept in read)
            {
                TakeIn(kept, logged: true);
            }
        }
    }

    /// <summary>Whether a file holds bytes at a place.</summary>
    private static bool Holds(FileStream stream, long at, byte[] expected)
    {
        if (at < 0)
        {
            return false;
        }
        byte[] there = new byte[expected.Length];
        stream.Position = at;
        stream.ReadExactly(there);
        return there.AsSpan().SequenceEqual(expected);
    }

    /// <summary>Takes an event into what is held, under the gate: false for what is no news, a first look at a file already
    /// seen or a second record of a change held (<see cref="Twice"/>), but where the change held is an external change the
    /// record of what made it takes its place.</summary>
    private bool TakeIn(HistoryEvent kept, bool logged)
    {
        if (kept.Kind == HistoryKind.Seen && known.TryGetValue(kept.Path!, out string? now)
            && (now == kept.After || logged && lastChange.TryGetValue(kept.Path!, out HistoryEvent? since) && since.Time >= kept.Time))
        {
            return false;
        }
        if (Twice(kept) is { } twice)
        {
            if (twice.Name != ExternalChange || kept.Name == ExternalChange)
            {
                return false;
            }
            // In its place: what the paths hold since is as it was.
            events[events.FindLastIndex(e => ReferenceEquals(e, twice))] = kept;
            foreach (string path in new[] { twice.Path, twice.To }.OfType<string>())
            {
                if (lastChange.TryGetValue(path, out HistoryEvent? was) && ReferenceEquals(was, twice))
                {
                    lastChange[path] = kept;
                }
            }
        }
        else
        {
            events.Add(kept);
            Know(kept);
        }
        changed = true;
        return true;
    }

    /// <summary>The change held that an event records a second time, one Wayfarer on the same state having heard what
    /// another made: its path's last change, made the same way; or, for one that does not follow what its path is known to
    /// hold, an external change the same way heard since a moment before it.</summary>
    private HistoryEvent? Twice(HistoryEvent kept)
    {
        if (kept.Kind is HistoryKind.Seen or HistoryKind.Label || !lastChange.TryGetValue(kept.Path!, out HistoryEvent? last))
        {
            return null;
        }
        if (Alike(last, kept))
        {
            return last;
        }
        if (kept.Kind == HistoryKind.Moved || known.TryGetValue(kept.Path!, out string? now) && now == kept.Before)
        {
            return null;
        }
        for (int i = events.Count - 1; i >= 0 && events[i].Time >= kept.Time - HeardWithin; i--)
        {
            if (events[i].Name == ExternalChange && Alike(events[i], kept))
            {
                return events[i];
            }
        }
        return null;
    }

    private static bool Alike(HistoryEvent had, HistoryEvent kept) =>
        had.Kind == kept.Kind && had.Before == kept.Before && had.After == kept.After && PathNames.Same(had.Path!, kept.Path!)
        && (had.To is null ? kept.To is null : kept.To is not null && PathNames.Same(had.To, kept.To));

    /// <summary>The log's lines as they are on disk, each with its event, or null for one this build does not read; read
    /// sharing writes, as another Wayfarer may be appending.</summary>
    private List<(string Line, HistoryEvent? Event)> Logged()
    {
        List<(string Line, HistoryEvent? Event)> logged = [];
        if (!File.Exists(log))
        {
            return logged;
        }
        using FileStream stream = new(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                logged.Add((line, Parse(line)));
            }
        }
        return logged;
    }

    /// <summary>Keeps a save: its change, after an external change where the disk held what the history did not know. A save
    /// whose bytes a notice read before this record came is held already as an external change from the same bytes to the
    /// same, whose place it takes (<see cref="TakeIn"/>), so it is kept once.</summary>
    private void RecordWrite(string path, byte[]? before, byte[] after, long set, string? name, DateTimeOffset time)
    {
        if (!IsText(after))
        {
            return;
        }
        string afterHash = Hash(after);
        if (before is not null && !IsText(before))
        {
            Store(after);
            Append([new HistoryEvent(set, time, HistoryKind.Seen, path, null, null, afterHash, null)]);
            return;
        }
        string? beforeHash = before is null ? null : Hash(before);
        bool isMade = before is null;
        if (before is null)
        {
            lock (gate)
            {
                // No bytes before can mean a file too large to read as well as none: one the history knows held something,
                // so the save changed it from what it knew, never made it (whose revert would delete it).
                if (known.TryGetValue(path, out string? knew) && knew is not null)
                {
                    (beforeHash, isMade) = (knew, false);
                }
            }
        }
        HistoryEvent? change = beforeHash == afterHash ? null
            : new HistoryEvent(set, time, isMade ? HistoryKind.Created : HistoryKind.Changed, path, null, beforeHash, afterHash, name);
        List<HistoryEvent> made = [];
        bool isKnown;
        string? was;
        bool heard;
        lock (gate)
        {
            isKnown = known.TryGetValue(path, out was);
            heard = change is not null && Twice(change) is { Name: ExternalChange };
        }
        if (isKnown && was != beforeHash && !heard)
        {
            // The disk held something else than the history knew: changed elsewhere, and not seen yet.
            if (before is not null)
            {
                Store(before);
            }
            made.Add(External(path, was, beforeHash, time));
        }
        else if (before is not null)
        {
            Store(before);
        }
        if (change is not null)
        {
            Store(after);
            made.Add(change);
        }
        Append(made);
    }

    private void RecordLook(string path, byte[] bytes, DateTimeOffset time)
    {
        if (!IsText(bytes))
        {
            return;
        }
        string hash = Hash(bytes);
        bool isKnown;
        string? was;
        lock (gate)
        {
            isKnown = known.TryGetValue(path, out was);
        }
        if (isKnown && was == hash)
        {
            return;
        }
        Store(bytes);
        Append([isKnown ? External(path, was, hash, time) : new HistoryEvent(NewSet(), time, HistoryKind.Seen, path, null, null, hash, null)]);
    }

    /// <summary>A change made elsewhere, found by comparing what the disk holds with what the history knew.</summary>
    private HistoryEvent External(string path, string? was, string? now, DateTimeOffset time) =>
        new(NewSet(), time, was is null ? HistoryKind.Created : now is null ? HistoryKind.Deleted : HistoryKind.Changed, path, null, was, now, ExternalChange);

    private void RecordNotice(IReadOnlyList<string> paths, IReadOnlySet<string> came, long set, string name, DateTimeOffset time, DateTime heard)
    {
        // What another Wayfarer on the same state made and kept is known, not a change made elsewhere.
        CatchUp();
        List<(string Path, string Hash, byte[] Bytes, bool Made)> found = [];
        List<(string Path, string Hash)> gone = [];
        List<string> later = [];
        List<(string File, bool Come)> unknown = [];
        List<string> folders = [];
        HashSet<string> looked = new(PathNames.Comparer);
        foreach (string path in paths)
        {
            lock (gate)
            {
                if (writing.Keys.Any(w => PathNames.Within(w, path)))
                {
                    // A save here is queued behind this, and the disk may hold what it wrote: looked at once it is kept.
                    later.Add(path);
                    continue;
                }
            }
            if (Directory.Exists(path))
            {
                // A folder whose files it knows has their changes; a link is passed over.
                bool knownUnder;
                lock (gate)
                {
                    knownUnder = known.Keys.Any(k => PathNames.IsUnder(k, path));
                }
                if (!knownUnder && came.Contains(path) && new DirectoryInfo(path).LinkTarget is null)
                {
                    folders.Add(path);
                }
            }
            else if (File.Exists(path))
            {
                Sort(path, came.Contains(path));
            }
            else
            {
                lock (gate)
                {
                    gone.AddRange(known.Where(k => k.Value is not null && PathNames.Within(k.Key, path) && !File.Exists(k.Key)).Select(k => (k.Key, k.Value!)));
                }
            }
        }
        // A file of a bulk arrival named as one gone is read all the same: it may be that file moved.
        HashSet<string> goneNames = new(gone.Select(g => Path.GetFileName(g.Path)), PathNames.Comparer);
        int room = arrivals.Room(heard);
        foreach (string file in Full() ? [] : folders.SelectMany(Walk))
        {
            // Come with its folder.
            Sort(file, come: true);
            if (Full())
            {
                break;
            }
        }
        bool bulk = arrivals.Came(unknown.Count, heard);
        foreach ((string file, bool come) in bulk ? unknown.Where(f => goneNames.Contains(Path.GetFileName(f.File))) : unknown)
        {
            // A bulk arrival's file read is first seen, never made, so reverting a later change never deletes it.
            Look(file, isNew: come && !bulk);
        }
        List<HistoryEvent> made = [];
        HashSet<string> paired = new(PathNames.Comparer);
        foreach ((string path, string hash, byte[] bytes, bool isNew) in found)
        {
            string? was;
            bool isKnown;
            lock (gate)
            {
                isKnown = known.TryGetValue(path, out was);
            }
            // A file gone whose content one made just now has is the same file moved.
            // Only a file heard coming (made, moved in) is a move's end: one changed in place to the same content is not.
            if (!isKnown && isNew && gone.FirstOrDefault(g => g.Hash == hash && !paired.Contains(g.Path)) is { Path: not null } from)
            {
                paired.Add(from.Path);
                made.Add(new HistoryEvent(set, time, HistoryKind.Moved, from.Path, path, null, null, name));
                continue;
            }
            Store(bytes);
            if (name == ExternalChange)
            {
                lock (gate)
                {
                    readForElsewhere[path] = Stopwatch.GetTimestamp();
                }
            }
            made.Add(!isKnown
                ? new HistoryEvent(isNew ? set : NewSet(), time, isNew ? HistoryKind.Created : HistoryKind.Seen, path, null, null, hash, isNew ? name : null)
                : new HistoryEvent(set, time, was is null ? HistoryKind.Created : HistoryKind.Changed, path, null, was, hash, name));
        }
        foreach ((string path, string hash) in gone.Where(g => !paired.Contains(g.Path)))
        {
            made.Add(new HistoryEvent(set, time, HistoryKind.Deleted, path, null, hash, null, name));
        }
        Append(made);
        if (later.Count > 0)
        {
            Enqueue(() => RecordNotice(later, came, set, name, time, heard));
        }

        // Whether the files it does not know are already a bulk arrival's, so the folders come need no more looking in.
        bool Full() => unknown.Count > room && goneNames.Count == 0;

        // A file it knows is read at once; one it does not, once the notice is known to be no bulk arrival.
        void Sort(string file, bool come)
        {
            if (!Keeps(file) || !looked.Add(file))
            {
                return;
            }
            bool isKnown;
            lock (gate)
            {
                isKnown = known.ContainsKey(file);
            }
            if (isKnown)
            {
                Look(file, isNew: false);
            }
            else
            {
                unknown.Add((file, come));
            }
        }

        void Look(string file, bool isNew)
        {
            if (ReadKept(file) is not { } bytes)
            {
                return;
            }
            string hash = Hash(bytes);
            lock (gate)
            {
                if (known.TryGetValue(file, out string? was) && was == hash)
                {
                    return;
                }
            }
            found.Add((file, hash, bytes, isNew));
        }
    }

    /// <summary>Keeps events: in memory, in what each path is known to hold, and as lines of the log, after what another
    /// Wayfarer on the same state kept meanwhile, so a change it kept already is not kept again (<see cref="TakeIn"/>).</summary>
    private void Append(IReadOnlyList<HistoryEvent> made)
    {
        if (made.Count == 0)
        {
            return;
        }
        OwnFiles.Made(Root);
        using FileStream holding = HoldToChange();
        bool caughtUp = TryTakeLog();
        List<HistoryEvent> taken = [];
        lock (gate)
        {
            foreach (HistoryEvent kept in made)
            {
                if (TakeIn(kept, logged: false))
                {
                    taken.Add(kept);
                }
            }
        }
        if (taken.Count == 0)
        {
            return;
        }
        StringBuilder lines = new();
        foreach (HistoryEvent kept in taken)
        {
            lines.Append(Line(kept)).Append('\n');
        }
        using (FileStream appending = OwnFiles.Append(log, FileShare.Read))
        {
            // A line an interrupted write left without its break is ended first, so these lines are not lost with it.
            if (appending.Position > 0 && LastByte(log) != '\n')
            {
                appending.Write("\n"u8);
            }
            appending.Write(Encoding.UTF8.GetBytes(lines.ToString()));
            if (caughtUp)
            {
                // Nothing else was appended since the log was read, held all along: these lines are read.
                (readTo, readLine) = (appending.Position, Encoding.UTF8.GetBytes(Line(taken[^1]) + "\n"));
            }
            else
            {
                unread.UnionWith(taken.Select(Key));
            }
        }
        sincePrune += taken.Count;
    }

    /// <summary>What a path holds after an event, and the last change of the paths it changed, held under the gate.</summary>
    private void Know(HistoryEvent kept)
    {
        switch (kept.Kind)
        {
            case HistoryKind.Seen:
                known[kept.Path!] = kept.After;
                break;
            case HistoryKind.Changed or HistoryKind.Created:
                known[kept.Path!] = kept.After;
                lastChange[kept.Path!] = kept;
                break;
            case HistoryKind.Deleted:
                known[kept.Path!] = null;
                lastChange[kept.Path!] = kept;
                break;
            case HistoryKind.Moved:
                PathNames.MoveKeys(known, kept.Path!, kept.To!);
                lastChange[kept.Path!] = kept;
                lastChange[kept.To!] = kept;
                break;
        }
    }

    /// <summary>The purge, as the store opens and once a day: the change sets older than <see cref="HistoryKeeping.Days"/>
    /// of activity go, counting back from the newest, a pause of 12 hours or more counted as nothing, then the oldest until the
    /// rest needs no more content than <see cref="HistoryKeeping.Bytes"/>; the log is written again without them and content
    /// nothing names is deleted, held against another Wayfarer's appends from its read to its last delete (<see cref="Hold"/>).</summary>
    private void Prune()
    {
        DateTimeOffset now = Keeping.Clock();
        prunedOn = DateOnly.FromDateTime(now.LocalDateTime);
        sincePrune = 0;
        using FileStream? holding = Hold();
        if (holding is null)
        {
            // Held past the wait: the next day's prune, or the next thousand changes', tries again.
            return;
        }
        TakeLog();
        List<(string Line, HistoryEvent? Event)> logged = Logged();
        List<HistoryEvent> all = [.. logged.Select(l => l.Event).OfType<HistoryEvent>()];
        HashSet<string> onDisk = new(all.Select(Key), StringComparer.Ordinal);
        List<HistoryEvent> unlogged;
        lock (gate)
        {
            // What this store recorded that the log lacks (an append the disk refused) is weighed and written too.
            unlogged = [.. events.Where(e => !onDisk.Contains(Key(e)))];
        }
        all.AddRange(unlogged);
        List<(long Set, DateTimeOffset Time, bool Active)> sets = [.. all.GroupBy(e => e.Set)
            .Select(g => (g.Key, g.Min(e => e.Time), g.Any(e => e.Kind != HistoryKind.Seen))).OrderByDescending(s => s.Item2)];
        // Only changes are activity: a file opened is not, though what was seen of it goes with the changes around it.
        DateTimeOffset? cutoff = null;
        TimeSpan period = TimeSpan.FromDays(Keeping.Days);
        TimeSpan active = TimeSpan.Zero;
        DateTimeOffset? newer = null;
        foreach ((_, DateTimeOffset time, _) in sets.Where(s => s.Active))
        {
            if (newer is { } after)
            {
                TimeSpan delta = after - time;
                active += delta < Pause ? delta : TimeSpan.FromMilliseconds(1);
            }
            newer = time;
            if (active >= period)
            {
                cutoff = time;
                break;
            }
        }
        HashSet<long> dropped = cutoff is { } last ? [.. sets.Where(s => s.Time <= last).Select(s => s.Set)] : [];
        Dictionary<string, long> sizes = BlobSizes();
        Dictionary<string, int> references = [];
        foreach (HistoryEvent kept in all.Where(e => !dropped.Contains(e.Set)))
        {
            Refer(references, kept, 1);
        }
        long total = references.Keys.Sum(h => sizes.GetValueOrDefault(h));
        // The newest set always stays, whatever its size.
        foreach ((long set, _, _) in Enumerable.Reverse(sets).Where(s => !dropped.Contains(s.Set)).SkipLast(1))
        {
            if (total <= Keeping.Bytes)
            {
                break;
            }
            dropped.Add(set);
            foreach (HistoryEvent kept in all.Where(e => e.Set == set))
            {
                foreach (string gone in Refer(references, kept, -1))
                {
                    total -= sizes.GetValueOrDefault(gone);
                }
            }
        }
        if (dropped.Count > 0)
        {
            // Each line kept as it was read, one this build does not read too (a later build's).
            IEnumerable<string> left = logged.Where(l => l.Event is not { } read || !dropped.Contains(read.Set)).Select(l => l.Line)
                .Concat(unlogged.Where(e => !dropped.Contains(e.Set)).Select(Line));
            lock (gate)
            {
                events.RemoveAll(e => dropped.Contains(e.Set));
                foreach (string path in lastChange.Where(l => dropped.Contains(l.Value.Set)).Select(l => l.Key).ToList())
                {
                    lastChange.Remove(path);
                }
                changed = true;
            }
            List<string> lines = [.. left];
            OwnFiles.Write(log, Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line + "\n"))));
            readTo = lines.Count == 0 ? 0 : new FileInfo(log).Length;
            readLine = lines.Count == 0 ? [] : Encoding.UTF8.GetBytes(lines[^1] + "\n");
            unread.Clear();
        }
        DateTime old = DateTime.UtcNow - Orphaned;
        foreach (string hash in sizes.Keys.Where(h => !references.ContainsKey(h)))
        {
            string file = BlobPath(hash);
            if (File.GetLastWriteTimeUtc(file) < old)
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>An event as it is told apart from the others whether read from the log or held since it was recorded,
    /// whose times differ in their precision.</summary>
    private static string Key(HistoryEvent kept) => string.Create(CultureInfo.InvariantCulture, $"{kept.Set}|{kept.Kind}|{kept.Before}|{kept.After}|{kept.Path}|{kept.To}");

    /// <summary>Counts an event's content in or out; the hashes no longer named by any.</summary>
    private static List<string> Refer(Dictionary<string, int> references, HistoryEvent kept, int step)
    {
        List<string> unnamed = [];
        foreach (string? hash in new[] { kept.Before, kept.After })
        {
            if (hash is null)
            {
                continue;
            }
            int count = references.GetValueOrDefault(hash) + step;
            if (count <= 0)
            {
                references.Remove(hash);
                unnamed.Add(hash);
            }
            else
            {
                references[hash] = count;
            }
        }
        return unnamed;
    }

    private Dictionary<string, long> BlobSizes()
    {
        Dictionary<string, long> sizes = new(StringComparer.Ordinal);
        if (!Directory.Exists(blobs))
        {
            return sizes;
        }
        foreach (FileInfo blob in new DirectoryInfo(blobs).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (blob.Directory is { } shard && blob.Name.Length == 30 && shard.Name.Length == 2)
            {
                sizes[shard.Name + blob.Name] = blob.Length;
            }
        }
        return sizes;
    }

    /// <summary>Keeps bytes once, compressed, by their hash, written whole so a reader never finds half of them; their
    /// hash.</summary>
    private string Store(byte[] bytes)
    {
        string hash = Hash(bytes);
        string file = BlobPath(hash);
        if (File.Exists(file))
        {
            using (HoldToChange())
            {
                try
                {
                    // Named again: its time says so, so no prune, here or in another Wayfarer, deletes it as long unnamed.
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                    return hash;
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Pruned as unnamed a moment ago: written again.
                }
            }
        }
        OwnFiles.Made(Path.GetDirectoryName(file)!);
        using MemoryStream compressed = new();
        using (BrotliStream brotli = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            brotli.Write(bytes);
        }
        OwnFiles.Write(file, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        return hash;
    }

    /// <summary>The log's last byte, or -1 where it cannot be read.</summary>
    private static int LastByte(string file)
    {
        try
        {
            using FileStream reading = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (reading.Length == 0)
            {
                return -1;
            }
            reading.Seek(-1, SeekOrigin.End);
            return reading.ReadByte();
        }
        catch (IOException)
        {
            return -1;
        }
    }

    private string BlobPath(string hash) => Path.Combine(blobs, hash[..2], hash[2..]);

    /// <summary>The history held against every other Wayfarer keeping it in the same state while this one reads its log or
    /// writes it again: its lock file (<see cref="StateFile.Hold"/>), waited for on the queue (never the UI thread) up to
    /// <see cref="HeldFor"/>; null when not had.</summary>
    private FileStream? Hold()
    {
        try
        {
            return StateFile.Hold(held, HeldFor);
        }
        catch (IOException refused)
        {
            IdeErrors.Write($"Local History of {Folder}: another Wayfarer on the same state held {held}.lock past {Durations.Said(HeldFor)}: {refused.Message}");
            return null;
        }
    }

    /// <summary>The history held for a change to it, a line appended or content named again, however long another Wayfarer
    /// on the same state holds it (said each <see cref="HeldFor"/>). On the queue.</summary>
    private FileStream HoldToChange()
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                FileStream holding = StateFile.Hold(held, HeldFor);
                heldElsewhere = false;
                return holding;
            }
            catch (IOException refused) when (StateFile.HeldElsewhere(refused))
            {
                heldElsewhere = true;
                IdeErrors.Write($"Local History of {Folder}: another Wayfarer on the same state has held {held}.lock for {Durations.Said(System.Diagnostics.Stopwatch.GetElapsedTime(began))}, and what this one keeps waits for it");
            }
        }
    }

    /// <summary>A file's bytes when the history keeps its content: text, and not too large; else null. A binary file is
    /// read only as far as it takes to tell; a FIFO, a device or a socket, whose read may never end, never.</summary>
    internal static byte[]? ReadKept(string file)
    {
        try
        {
            if (FileKinds.Of(file) is not (null or FileKind.File) || new FileInfo(file).Length > FileText.KeptLimit)
            {
                return null;
            }
            using Stream stream = FileText.OpenRead(file);
            Span<byte> start = stackalloc byte[FileText.BinaryProbe];
            int probed = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            if (FileText.LooksBinary(start[..probed]))
            {
                return null;
            }
            byte[] bytes = FileText.ReadRest(stream, start[..probed]);
            return bytes.Length <= FileText.KeptLimit ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Text as the editor takes it (<see cref="FileText.LooksBinary"/>), and not too large to keep.</summary>
    private static bool IsText(byte[] bytes) => bytes.Length <= FileText.KeptLimit && !FileText.LooksBinary(bytes);

    /// <summary>The files under a folder the history keeps, as many as it reads at once, links never followed.</summary>
    private IEnumerable<string> Walk(string top)
    {
        int count = 0;
        Stack<string> folders = new([top]);
        while (folders.Count > 0 && count < WalkLimit)
        {
            string folder = folders.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. new DirectoryInfo(folder).EnumerateFileSystemInfos()];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (FileSystemInfo entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }
                if (entry is DirectoryInfo)
                {
                    if (!FreedesktopTrash.IsDriveTrash(entry.FullName))
                    {
                        folders.Push(entry.FullName);
                    }
                }
                else if (Keeps(entry.FullName) && count++ < WalkLimit)
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    private string Line(HistoryEvent kept)
    {
        JsonObject line = new()
        {
            ["s"] = kept.Set,
            ["t"] = kept.Time.ToUnixTimeMilliseconds(),
            ["k"] = kept.Kind.ToString().ToLowerInvariant(),
        };
        if (kept.Path is { } path)
        {
            line["p"] = Relative(path);
        }
        if (kept.To is { } to)
        {
            line["o"] = Relative(to);
        }
        if (kept.Before is { } before)
        {
            line["b"] = before;
        }
        if (kept.After is { } after)
        {
            line["a"] = after;
        }
        if (kept.Name is { } name)
        {
            line["n"] = name;
        }
        if (kept.System)
        {
            line["y"] = true;
        }
        return line.ToJsonString(Compact);
    }

    /// <summary>A line of the log, or null when it does not read (a later build's kind, a line cut short by a crash).</summary>
    private HistoryEvent? Parse(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject line || line["s"] is not JsonValue set || line["t"] is not JsonValue time
                || !Enum.TryParse(line["k"]?.GetValue<string>(), ignoreCase: true, out HistoryKind kind))
            {
                return null;
            }
            string? path = line["p"]?.GetValue<string>() is { } relative ? Full(relative) : null;
            if (path is null && kind != HistoryKind.Label || kind == HistoryKind.Moved && line["o"] is null)
            {
                return null;
            }
            return new HistoryEvent(set.GetValue<long>(), DateTimeOffset.FromUnixTimeMilliseconds(time.GetValue<long>()).ToLocalTime(), kind, path,
                line["o"]?.GetValue<string>() is { } to ? Full(to) : null, line["b"]?.GetValue<string>(), line["a"]?.GetValue<string>(),
                line["n"]?.GetValue<string>(), line["y"]?.GetValue<bool>() == true);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private string Relative(string path) => PathNames.Relative(path, Folder) ?? path;

    private string Full(string relative) => Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar));
}
