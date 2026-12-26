using System.Security.Cryptography;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// Watches the files a workspace's evaluation read (<see cref="WorkspaceSnapshot.BuildInputs"/>), plus the root build
/// files, and says once, a debounce after the last change, that the model may no longer stand. A file that comes, goes
/// or is written counts; one only touched (written with the same stamp) does not, nor one told of again as it was last said:
/// the system tells of one write more than once, on a busy machine long after the first.
/// </summary>
public sealed class BuildInputWatcher : IDisposable
{
    private static readonly string[] RootFiles = ["pom.xml", "settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts"];

    /// <summary>What an evaluation of either tool names of the opened folder whether or not it is there. Looked at before it begins, one that was not there and is not is no doubt.</summary>
    private static readonly string[] NamedAnyway =
    [
        ".mvn/maven.config", ".mvn/jvm.config", ".mvn/extensions.xml", ".mvn/wrapper/maven-wrapper.properties",
        "gradle.properties", "gradle/libs.versions.toml", "gradle/wrapper/gradle-wrapper.properties", "gradle/gradle-daemon-jvm.properties",
        "local.properties", ".wayfarer/project.json",
    ];

    /// <summary>Whether a folder has a file that Gradle's or Maven's build of it starts at.</summary>
    internal static bool HasBuildFile(string root) => RootFiles.Any(name => File.Exists(Path.Combine(root, name)));

    private readonly List<FileSystemWatcher> watchers = [];
    private readonly Dictionary<string, JvmBuildInput?> watched = new(PathNames.Comparer);
    private readonly TimeSpan debounce;
    private readonly object gate = new();
    private readonly HashSet<string> pending = new(PathNames.Comparer);

    /// <summary>Each changed file as it stood when it was last said. Guarded by itself, as two bursts may be judged at once.</summary>
    private readonly Dictionary<string, (long Written, long Length)> said = new(PathNames.Comparer);

    /// <summary>A burst that goes on is said after this many waits, and what comes later is another.</summary>
    private const int MostWaits = 20;

    /// <summary>The most bytes of one build file that are read to tell whether it was only written again. Of a larger one its time and length count.</summary>
    internal const int MostHashed = 4 << 20;

    /// <summary>The most that are read of all of them as an evaluation begins.</summary>
    private const long MostHashedOfAll = 64L << 20;

    /// <summary>When the burst there is began; null for none.</summary>
    private long? since;

    /// <summary>Whether a change is to be said that this did not hear of itself, or said already (<see cref="SayMissed"/>).</summary>
    private bool isMissed;

    /// <summary>Until when nothing is said, however quiet the files are; null for no such time.</summary>
    private long? notBefore;

    /// <summary>Whether what is heard is kept and not said yet (<see cref="Begin"/>).</summary>
    private bool isHeld;

    private Timer? timer;
    private bool disposed;

    public BuildInputWatcher(WorkspaceSnapshot snapshot, TimeSpan? debounce = null)
        : this(snapshot, debounce, isHeld: false)
    {
    }

    /// <param name="snapshot">The model.</param>
    /// <param name="debounce">How long the files must be quiet.</param>
    /// <param name="isHeld">Whether nothing is said until <see cref="Begin"/>, as nobody listens yet.</param>
    internal BuildInputWatcher(WorkspaceSnapshot snapshot, TimeSpan? debounce, bool isHeld)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        this.isHeld = isHeld;
        this.debounce = debounce ?? TimeSpan.FromMilliseconds(500);
        foreach (JvmBuildInput input in snapshot.BuildInputs)
        {
            watched[Path.GetFullPath(input.Path)] = input;
        }
        foreach (string name in RootFiles)
        {
            watched.TryAdd(Path.GetFullPath(Path.Combine(snapshot.Root, name)), null);
        }
        try
        {
            foreach (IGrouping<string, string> folder in watched.Keys.GroupBy(path => Path.GetDirectoryName(path)!, PathNames.Comparer))
            {
                Watch(folder.Key);
            }
        }
        catch
        {
            // One folder that cannot be watched leaves none watched by a watcher nobody has.
            Dispose();
            throw;
        }
    }

    /// <summary>Raised on a timer's thread, once per burst of changes.</summary>
    public event Action? Changed;

    public IReadOnlyCollection<string> Files => watched.Keys;

    internal bool IsDisposed
    {
        get
        {
            lock (gate)
            {
                return disposed;
            }
        }
    }

    /// <summary>Whether any file <paramref name="snapshot"/>'s build evaluation read has changed on disk since, or a root
    /// build file that was absent has appeared.</summary>
    /// <param name="snapshot">The model.</param>
    /// <param name="read">The files as the import that found the model last had them; null for the model's own.</param>
    public static bool HaveChanged(WorkspaceSnapshot snapshot, IReadOnlyList<JvmBuildInput>? read = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if ((read ?? snapshot.BuildInputs).Any(input => !WorkspaceModelCache.Stands(input)))
        {
            return true;
        }
        HashSet<string> known = new(snapshot.BuildInputs.Select(input => Path.GetFullPath(input.Path)), PathNames.Comparer);
        foreach (string name in RootFiles)
        {
            string rootFile = Path.GetFullPath(Path.Combine(snapshot.Root, name));
            if (!known.Contains(rootFile) && File.Exists(rootFile))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A build file as an evaluation began.</summary>
    /// <param name="Hash">Of its bytes; null where they were not read: it is not there, is too large or could not be.</param>
    internal readonly record struct Before(long Written, long Length, byte[]? Hash);

    /// <summary>What was there as an evaluation began.</summary>
    /// <param name="Began">When that was, before the first file was looked at.</param>
    /// <param name="Root">The folder.</param>
    /// <param name="Files">The build files, as far as they were known.</param>
    /// <param name="Names">What the folder itself had in it; null where it has too much, or could not be read.</param>
    internal sealed record Outset(DateTime Began, string Root, IReadOnlyDictionary<string, Before> Files, IReadOnlySet<string>? Names);

    /// <summary>The most names of the folder that are kept.</summary>
    private const int MostNames = 10_000;

    /// <summary>Called as <see cref="Look"/> begins, in the flow that sets it: a seam for tests.</summary>
    internal static AsyncLocal<Action?> Looking { get; } = new();

    /// <summary>The build files an evaluation of <paramref name="root"/> is about to read, as far as they are known, each as it stands.</summary>
    internal static Outset Look(string root, IReadOnlyList<JvmBuildInput> known, CancellationToken cancel)
    {
        DateTime began = DateTime.UtcNow;
        Looking.Value?.Invoke();
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Dictionary<string, Before> seen = new(PathNames.Comparer);
        long left = MostHashedOfAll;
        foreach (string path in known.Select(input => input.Path).Concat(RootFiles.Concat(NamedAnyway).Select(name => Path.Combine(root, name))).Select(Path.GetFullPath).Distinct(PathNames.Comparer))
        {
            cancel.ThrowIfCancellationRequested();
            // The stamp first: written between the two, the file is held to have changed or is read by the evaluation as it was hashed.
            (long written, long length) = StampOf(path);
            byte[]? hash = length <= left ? HashOf(path, length) : null;
            if (hash is not null) left -= length;
            seen[path] = new(written, length, hash);
        }
        return new(began, folder, seen, NamesIn(folder));
    }

    private static HashSet<string>? NamesIn(string folder)
    {
        try
        {
            HashSet<string> names = new(Directory.EnumerateFileSystemEntries(folder).Take(MostNames + 1).Select(path => Path.GetFileName(path)), PathNames.Comparer);
            return names.Count > MostNames ? null : names;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Of a file's bytes where it has just so many; null where it has not, has too many or cannot be read.</summary>
    private static byte[]? HashOf(string path, long length)
    {
        if (length is < 0 or > MostHashed) return null;
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> buffer = stackalloc byte[16 << 10];
            long read = 0;
            for (int count; read <= length && (count = file.Read(buffer)) > 0; read += count) hash.AppendData(buffer[..count]);
            return read == length ? hash.GetHashAndReset() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (long Written, long Length) StampOf(string path)
    {
        FileInfo file = new(path);
        return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : (0, -1);
    }

    /// <summary>What the clock that files are stamped by may be behind.</summary>
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(20);

    /// <summary>The files that may be other than an evaluation read them. The model's own stamps do not say: the build tool may have read a file before it was written, and its stamp been taken after.
    /// One that has the bytes it had was only written again, as a build does with a lock file of its own.</summary>
    /// <param name="outset">What was there as the evaluation began (<see cref="Look"/>).</param>
    /// <param name="cancel">Stops it, between two files.</param>
    internal HashSet<string> Missed(Outset outset, CancellationToken cancel = default)
    {
        HashSet<string> missed = new(PathNames.Comparer);
        foreach ((string path, JvmBuildInput? input) in watched)
        {
            cancel.ThrowIfCancellationRequested();
            // Nobody asks any more.
            if (IsDisposed) break;
            if (outset.Files.TryGetValue(path, out Before had) ? IsOther(path, had) : IsInDoubt(path, input, outset)) missed.Add(path);
        }
        return missed;
    }

    private static bool IsOther(string path, Before had)
    {
        (long written, long length) = StampOf(path);
        return (written, length) != (had.Written, had.Length)
            && (length != had.Length || had.Hash is not { } bytes || HashOf(path, length) is not { } now || !bytes.AsSpan().SequenceEqual(now));
    }

    /// <summary>Whether a file that was not looked at before the evaluation, as nothing named it, may have been written or deleted since. Doubt costs one evaluation more, which has looked at it.</summary>
    private static bool IsInDoubt(string path, JvmBuildInput? input, Outset outset)
    {
        long began = (outset.Began - ClockStep).Ticks;
        (long written, long length) = StampOf(path);
        if (length >= 0) return written > began || input is not null && !WorkspaceModelCache.Stands(input);
        if (input is { Length: >= 0 }) return true;
        // It is not there, nor was as it was stamped. It may have been until then: only its folder tells, or the nearest there is of it.
        string at = path;
        while (Path.GetDirectoryName(at) is { } folder)
        {
            DirectoryInfo around = new(folder);
            if (around.Exists)
            {
                return around.LastWriteTimeUtc.Ticks > began && !(PathNames.Same(folder, outset.Root) && outset.Names?.Contains(Path.GetFileName(at)) == false);
            }
            at = folder;
        }
        return false;
    }

    /// <summary>Has what was heard so far said, and from now on what is heard: whoever listens is there.</summary>
    internal void Begin()
    {
        lock (gate)
        {
            if (disposed || !isHeld) return;
            isHeld = false;
            if (pending.Count > 0) Await();
        }
    }

    /// <summary>Says once, after the wait for others, that a file was written which this did not hear of, or whose word came to nothing.</summary>
    /// <param name="waits">After how many such waits, at the least.</param>
    internal void SayMissed(int waits = 1)
    {
        lock (gate)
        {
            if (disposed) return;
            isMissed = true;
            if (waits > 1) notBefore = Environment.TickCount64 + (long)(debounce * waits).TotalMilliseconds;
            Await();
        }
    }

    /// <summary>Waits for the files to be quiet, with the gate held, and not for ever.</summary>
    private void Await()
    {
        if (isHeld) return;
        long now = Environment.TickCount64;
        since ??= now;
        TimeSpan left = debounce * MostWaits - TimeSpan.FromMilliseconds(now - since.Value);
        timer ??= new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        TimeSpan wait = left < TimeSpan.Zero ? TimeSpan.Zero : left < debounce ? left : debounce;
        if (notBefore is { } until && TimeSpan.FromMilliseconds(until - now) is var least && least > wait) wait = least;
        timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    private void Watch(string folder)
    {
        // The nearest folder that exists, so a file whose folder comes later (gradle/libs.versions.toml) is still seen.
        string existing = folder;
        bool deep = false;
        while (!Directory.Exists(existing))
        {
            string? parent = Path.GetDirectoryName(existing);
            if (parent is null)
            {
                return;
            }
            existing = parent;
            deep = true;
        }
        if (watchers.Any(w => PathNames.Same(w.Path, existing) && (w.IncludeSubdirectories || !deep)))
        {
            return;
        }
        FileSystemWatcher watcher = new(existing)
        {
            IncludeSubdirectories = deep,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
        };
        watcher.Changed += (_, change) => Seen(change.FullPath);
        watcher.Created += (_, change) => Seen(change.FullPath);
        watcher.Deleted += (_, change) => Seen(change.FullPath);
        watcher.Renamed += (_, change) =>
        {
            Seen(change.OldFullPath);
            Seen(change.FullPath);
        };
        watcher.EnableRaisingEvents = true;
        watchers.Add(watcher);
    }

    /// <summary>The system told of a file; a test tells of one again, as a busy system does.</summary>
    internal void Seen(string path)
    {
        string full = Path.GetFullPath(path);
        if (!watched.ContainsKey(full))
        {
            return;
        }
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            pending.Add(full);
            Await();
        }
    }

    private void Fire()
    {
        string[] seen;
        bool changed;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            seen = [.. pending];
            pending.Clear();
            (changed, isMissed, since, notBefore) = (isMissed, false, null, null);
        }
        // Judged once the burst is over: an editor that saves the same bytes, or a touch put back, leaves every stamp
        // the evaluation read. A root build file the evaluation did not read always counts.
        // Nor does a file that stands as when it was last said: whoever heard read it since.
        lock (said)
        {
            foreach (string path in seen)
            {
                if (watched[path] is { } input && WorkspaceModelCache.Stands(input))
                {
                    said.Remove(path);
                    continue;
                }
                (long Written, long Length) now = StampOf(path);
                changed |= !said.TryGetValue(path, out (long Written, long Length) last) || last != now;
                said[path] = now;
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            timer?.Dispose();
        }
        foreach (FileSystemWatcher watcher in watchers)
        {
            watcher.Dispose();
        }
    }
}
