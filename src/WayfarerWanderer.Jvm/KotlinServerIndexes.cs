using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Where the Kotlin server keeps its index of a project: in the state Wayfarer keeps for it, so a private state's goes with it. Not told where
/// (<c>indexDir</c> in the options of <c>initialize</c>), the server puts it under the user's caches, whatever <c>--system-path</c> says, and nothing removes it there.
/// <para>A project's kept index, some hundred megabytes, is cleared once the project's folder is gone or no Kotlin server ran for it in <see cref="Unused"/>: opened again, it is indexed again.</para></summary>
public static class KotlinServerIndexes
{
    /// <summary>How long an index is kept that no server uses.</summary>
    public static readonly TimeSpan Unused = TimeSpan.FromDays(30);

    /// <summary>The file beside an index that names its project's folder; written at each start, so its time is that of the last.</summary>
    internal const string OwnerFile = "index-of.txt";

    /// <summary>The name an index is given as it is cleared: half of one is never taken for a whole.</summary>
    internal const string Cleared = "index-cleared";

    /// <summary>The most of <see cref="OwnerFile"/> that is read: a path is shorter.</summary>
    private const int LongestOwner = 64 * 1024;

    /// <summary>The index in a server's state folder: an absolute path, as the server refuses an address.</summary>
    public static string Folder(string state) => Path.Combine(Path.GetFullPath(state), "index");

    /// <summary>Notes that a server starts now for the project at <paramref name="root"/> with this state, whose lock the caller holds.</summary>
    internal static void Note(string state, string root)
    {
        try { File.WriteAllText(Path.Combine(state, OwnerFile), Path.GetFullPath(root)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PassengerLog.Write($"The Kotlin index's project could not be noted: {error.Message}");
        }
    }

    /// <summary>The folder of all projects' states that <paramref name="cacheRoot"/>, one project's, is in; null where it is not in such a one.</summary>
    internal static string? AllOf(string? cacheRoot) =>
        cacheRoot is not null && Path.GetDirectoryName(Path.GetFullPath(cacheRoot)) is { } all && Path.GetFileName(all) == "workspaces" ? all : null;

    /// <summary>Clears the indexes under <paramref name="all"/> that are no longer used. One whose state a window holds is left, as is one that does not say whose it is, and what cannot be
    /// deleted now is left for the next time. Answers how many went.</summary>
    internal static int ClearUnused(string all, DateTime now, CancellationToken cancel)
    {
        int cleared = 0;
        try
        {
            foreach (DirectoryInfo project in new DirectoryInfo(all).EnumerateDirectories())
            {
                cancel.ThrowIfCancellationRequested();
                // A link may lead to a folder that is not Wayfarer's.
                if (project.LinkTarget is null && ClearIfUnused(Path.Combine(project.FullName, "lsp", "kotlin"), now, cancel)) cleared++;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The next server started goes on with it.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PassengerLog.Write($"Unused Kotlin indexes could not be looked for: {error.Message}");
        }
        return cleared;
    }

    private static bool ClearIfUnused(string state, DateTime now, CancellationToken cancel)
    {
        string gone = Path.Combine(state, Cleared);
        try
        {
            // Looked at before the lock is taken: a window that opens one in use is never kept from its state.
            if (!Directory.Exists(gone) && !IsUnused(state, now)) return false;
            using FileStream held = new(Path.Combine(state, ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (Directory.Exists(gone)) Delete(gone, cancel);
            if (!IsUnused(state, now)) return false;
            Directory.Move(Folder(state), gone);
            Delete(gone, cancel);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A window holds it, or a file of it: the next time.
            return false;
        }
    }

    private static bool IsUnused(string state, DateTime now)
    {
        FileInfo owner = new(Path.Combine(state, OwnerFile));
        if (!Directory.Exists(Folder(state)) || !owner.Exists || owner.Length is 0 or > LongestOwner) return false;
        if (now - owner.LastWriteTimeUtc > Unused) return true;
        string root = File.ReadAllText(owner.FullName);
        // Of a drive that is not there now, nothing is known.
        return Path.IsPathFullyQualified(root) && !Directory.Exists(root) && Directory.Exists(Path.GetPathRoot(root));
    }

    /// <summary>File by file, so a window that closes meanwhile does not wait for all of it. A link in it is removed, never what it leads to.</summary>
    private static void Delete(string folder, CancellationToken cancel)
    {
        EnumerationOptions own = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(folder, "*", own))
        {
            cancel.ThrowIfCancellationRequested();
            File.Delete(file);
        }
        Directory.Delete(folder, true);
    }
}
