using System.ComponentModel;
using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A memory snapshot of a running JVM: its heap dumped by <c>jcmd</c> to a folder of the user's alone, read, and
/// the dump deleted whatever came of it, since it holds all the program's data in the clear.</summary>
public sealed class JvmHeapCapture(JcmdClient jcmd, string stateRoot)
{
    private static readonly Lock pendingGate = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly HashSet<string> pendingFolders = new(PathComparer);

    /// <summary>What the person is told before and while one is taken.</summary>
    public const string Notice = "The program collects all its garbage and stands still until its heap is written to disk.";

    /// <summary>Left free on the disk beside the dump.</summary>
    internal const long SpareBytes = 256L * 1024 * 1024;

    /// <summary>The bytes free where a folder is; a test gives its own.</summary>
    internal Func<string, long> FreeBytes { get; init; } = folder =>
        new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(folder))! : folder).AvailableFreeSpace;

    /// <summary>Deletes a temporary dump folder; a test replaces it to simulate a file held open by the target JVM.</summary>
    internal Action<string> DeleteFolder { get; init; } = folder => Directory.Delete(folder, recursive: true);

    /// <summary>How many extra times immediate deletion retries before queuing the folder for deferred cleanup.</summary>
    internal int DeleteRetries { get; init; } = 10;

    /// <summary>Pause between immediate delete retries.</summary>
    internal TimeSpan DeleteRetryDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Told in words what is done now, from any thread.</summary>
    public IProgress<string>? Progress { get; init; }

    /// <summary>The folder each dump is written to a folder of its own in: on the state's disk, for a heap may well not fit
    /// in a temporary folder held in memory.</summary>
    internal string Folder { get; } = Path.Combine(stateRoot, "heap-dumps");

    /// <summary>Folders whose temporary heap dumps could not yet be deleted and remain queued for deferred cleanup.</summary>
    internal static IReadOnlyList<string> PendingCleanupPaths
    {
        get
        {
            lock (pendingGate)
            {
                return [.. pendingFolders];
            }
        }
    }

    /// <summary>Retries deleting every queued temporary dump folder. Returns those that still could not be removed.</summary>
    internal static IReadOnlyList<string> RetryPendingDeletions(Action<string>? delete = null)
    {
        Action<string> remover = delete ?? (folder => Directory.Delete(folder, recursive: true));
        List<string> snapshot;
        lock (pendingGate)
        {
            snapshot = [.. pendingFolders];
        }
        foreach (string folder in snapshot)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    remover(folder);
                }
                lock (pendingGate)
                {
                    pendingFolders.Remove(folder);
                }
            }
            catch (DirectoryNotFoundException)
            {
                lock (pendingGate)
                {
                    pendingFolders.Remove(folder);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Still held open: leave in the deferred cleanup queue for the next retry.
                PassengerLog.Write($"Deferred heap dump cleanup still waiting for {folder}: {error.Message}");
            }
        }
        return PendingCleanupPaths;
    }

    /// <summary>Removes leftover heap-dump folders from dead processes under <paramref name="stateRoot"/> and retries any
    /// queued deletions.</summary>
    public static void CleanupFolderLeftovers(string stateRoot)
    {
        try
        {
            string heapDumps = Path.Combine(stateRoot, "heap-dumps");
            if (Directory.Exists(heapDumps))
            {
                UserTemporary.OfThisProcess(heapDumps);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PassengerLog.Write($"Could not clean leftover heap dumps under {stateRoot}: {error.Message}");
        }
        RetryPendingDeletions();
    }

    /// <summary>A persistent warning if any temporary heap dump under <paramref name="stateRoot"/> is still awaiting deletion.</summary>
    public static string? CleanupWarningFor(string stateRoot)
    {
        string heapDumps = Path.Combine(stateRoot, "heap-dumps");
        string[] left = [.. PendingCleanupPaths.Where(path => path.StartsWith(heapDumps, PathComparison))];
        return left.Length == 0 ? null
            : left.Length == 1
                ? $"A temporary heap dump could not be deleted yet and may still hold program data on disk: {left[0]}"
                : $"{left.Length} temporary heap dumps could not be deleted yet and may still hold program data on disk (under {heapDumps}).";
    }

    /// <summary>Clears the deferred cleanup queue; used by tests after releasing simulated locks.</summary>
    internal static void ResetPendingForTest()
    {
        lock (pendingGate)
        {
            pendingFolders.Clear();
        }
    }

    /// <summary>Takes a snapshot of a JVM's heap.</summary>
    /// <exception cref="ProfilerFailure">None could be taken, and why.</exception>
    public async Task<MemorySnapshot> TakeAsync(VerifiedJvmTarget target, HeapReferencePolicy policy, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        int pid = target.RequireLivePid();
        long began = TimeProvider.System.GetTimestamp();
        string? folder = null;
        try
        {
            // Opportunistically retry any previously deferred deletions before creating a new dump.
            RetryPendingDeletions(DeleteFolder);
            try
            {
                Directory.CreateDirectory(stateRoot);
                string mine = UserTemporary.OfThisProcess(UserTemporary.Own(Folder));
                folder = UserTemporary.Own(Path.Combine(mine, Guid.NewGuid().ToString("N")));
                CheckSpace(pid, folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new ProfilerFailure($"The memory snapshot could not be taken: there is no folder to write it in. {error.Message}", error);
            }
            string file = Path.Combine(folder, "heap.hprof");
            Progress?.Report($"Writing the heap of {target.Name}… {Notice}");
            await jcmd.HeapDumpAsync(target.RequireLivePid(), file, cancel).ConfigureAwait(false);
            MemorySnapshot taken = await HprofReader.ReadAsync(file, target.Name, policy, Progress is { } told ? new Said(told) : null, cancel).ConfigureAwait(false);
            taken.Took = TimeProvider.System.GetElapsedTime(began);
            return taken;
        }
        finally
        {
            if (folder is not null)
            {
                await DeleteAsync(folder).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Preflight estimate: refuses where the disk may not hold the dump. Uses process working set as an estimate
    /// (actual heap dump size may be smaller or larger, e.g. with compressed oops, memory-mapped files or native memory).</summary>
    private void CheckSpace(int pid, string folder)
    {
        long heap = 0;
        try
        {
            using Process process = Process.GetProcessById(pid);
            heap = process.WorkingSet64;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // It has ended, or does not say: jcmd tells which.
        }
        long free = FreeBytes(folder);
        if (free < heap + SpareBytes)
        {
            throw new ProfilerFailure($"There is too little free space for a memory snapshot (estimated from process working set): the dump may take about {Sizes.Said(heap + SpareBytes)} on disk, "
                + $"and {Sizes.Said(free)} is free where '{Folder}' is. Free some space and try again.");
        }
    }

    /// <summary>Deletes a dump and its folder. If the target JVM still holds the file open (for example, after cancellation or
    /// timeout), queues the folder for deferred cleanup on subsequent captures, session disposal, and startup recovery.</summary>
    private async Task DeleteAsync(string folder)
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                DeleteFolder(folder);
                lock (pendingGate)
                {
                    pendingFolders.Remove(folder);
                }
                return;
            }
            catch (DirectoryNotFoundException)
            {
                lock (pendingGate)
                {
                    pendingFolders.Remove(folder);
                }
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (tries >= DeleteRetries)
                {
                    lock (pendingGate)
                    {
                        pendingFolders.Add(folder);
                    }
                    PassengerLog.Write($"A heap dump could not be deleted yet and was queued for deferred cleanup, {folder}: {error.Message}");
                    return;
                }
                if (DeleteRetryDelay > TimeSpan.Zero)
                {
                    await Task.Delay(DeleteRetryDelay).ConfigureAwait(false);
                }
            }
        }
    }

    private sealed class Said(IProgress<string> told) : IProgress<HprofReadProgress>
    {
        private string? last;

        public void Report(HprofReadProgress value)
        {
            if (value.Text != last)
            {
                told.Report(last = value.Text);
            }
        }
    }
}
