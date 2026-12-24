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

    /// <summary>Whether a folder has a file that Gradle's or Maven's build of it starts at.</summary>
    internal static bool HasBuildFile(string root) => RootFiles.Any(name => File.Exists(Path.Combine(root, name)));

    private readonly List<FileSystemWatcher> watchers = [];
    private readonly Dictionary<string, JvmBuildInput?> watched = new(PathNames.Comparer);
    private readonly TimeSpan debounce;
    private readonly object gate = new();
    private readonly HashSet<string> pending = new(PathNames.Comparer);

    /// <summary>Each changed file as it stood when it was last said. Guarded by itself, as two bursts may be judged at once.</summary>
    private readonly Dictionary<string, (long Written, long Length)> said = new(PathNames.Comparer);

    private Timer? timer;
    private bool disposed;

    public BuildInputWatcher(WorkspaceSnapshot snapshot, TimeSpan? debounce = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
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
    public static bool HaveChanged(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.BuildInputs.Any(input => !WorkspaceModelCache.Stands(input)))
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
            timer ??= new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
            timer.Change(debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        string[] seen;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            seen = [.. pending];
            pending.Clear();
        }
        // Judged once the burst is over: an editor that saves the same bytes, or a touch put back, leaves every stamp
        // the evaluation read. A root build file the evaluation did not read always counts.
        // Nor does a file that stands as when it was last said: whoever heard read it since.
        bool changed = false;
        lock (said)
        {
            foreach (string path in seen)
            {
                if (watched[path] is { } input && WorkspaceModelCache.Stands(input))
                {
                    said.Remove(path);
                    continue;
                }
                FileInfo file = new(path);
                (long Written, long Length) now = file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : (0, -1);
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
