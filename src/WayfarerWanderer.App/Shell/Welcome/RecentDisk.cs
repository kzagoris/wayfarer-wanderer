// From Passenger b32804b1e src/Passenger.App/Welcome/RecentPlaces.cs, MIT (notices/Passenger/LICENSE): folders alone, each
// with the build it holds; named RecentDisk, as Wayfarer's RecentPlaces are the editor's recent locations.
using System.Collections.Concurrent;
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Welcome;

/// <summary>Where a recent folder stands on disk: whether it is there; the repository it is in, by the folder Git keeps its
/// worktrees' shared state in, and its worktree where that is a linked one, as they were when it last was; whether that
/// worktree is one Git no longer lists, so it was removed rather than is away; and what it opens as.</summary>
public sealed record RecentStanding(bool Missing, string? Repository = null, string? Worktree = null, bool Removed = false, string? Kind = null);

/// <summary>Where the recent folders stand on disk, asked off the window's thread and kept for the process, so every list
/// marks one gone alike (<see cref="RecentRow.Missing"/>) and none waits for a drive or a share: a list shows what the last
/// look found, and is shown again as this one lands. Paths that start alike (a drive, a share, a mounted volume) are asked
/// one after another, and apart from the rest, so a share that answers late holds back its own alone.</summary>
public static class RecentDisk
{
    private static readonly ConcurrentDictionary<string, RecentStanding> Last = new(StringComparer.Ordinal);

    private static readonly SharedWork<string, IReadOnlyDictionary<string, RecentStanding>> Looks = new();

    /// <summary>What the last look found at a path; null for one not looked at yet, which is taken to be there.</summary>
    public static RecentStanding? LastOf(string path) => Last.GetValueOrDefault(path);

    /// <summary>Whether the last look found nothing at a path.</summary>
    public static bool IsMissing(string path) => LastOf(path) is { Missing: true };

    /// <summary>Looks at each: a task for each start, done once its own were asked. One under way for the same start and
    /// paths is waited for rather than begun again.</summary>
    public static IReadOnlyList<Task<IReadOnlyDictionary<string, RecentStanding>>> Look(IEnumerable<(string Path, RecentFolder Entry)> recent) =>
        [.. recent.GroupBy(one => StartOf(one.Path), StringComparer.Ordinal).Select(start =>
        {
            (string Path, RecentFolder Entry)[] asked = [.. start];
            return Looks.Take(string.Join('\n', asked.Select(one => one.Path)), () => Task.FromResult(Ask(asked)));
        })];

    private static IReadOnlyDictionary<string, RecentStanding> Ask((string Path, RecentFolder Entry)[] asked)
    {
        Dictionary<string, RecentStanding> found = new(StringComparer.Ordinal);
        foreach ((string path, RecentFolder entry) in asked)
        {
            Last[path] = found[path] = Of(path, entry);
        }
        return found;
    }

    /// <summary>What the disk says of one now. Off the window's thread.</summary>
    public static RecentStanding Of(string path, RecentFolder entry)
    {
        if (!Directory.Exists(path))
        {
            return new RecentStanding(Missing: true, entry.Repository, entry.Worktree,
                Removed: entry is { Repository: { } kept, Worktree: { } worktree } && Worktrees.Lists(kept, worktree) == false);
        }
        string? top = WorkspaceTrust.WorkTreeOf(path);
        string? repository = top is null ? null : Worktrees.CommonOf(top);
        // A main worktree's own .git is the repository, which goes with it: nothing else says whether it was removed.
        return new RecentStanding(Missing: false, repository, repository is null || PathNames.Same(repository, Path.Combine(top!, ".git")) ? null : top,
            Kind: RecentRow.KindOf(path));
    }

    /// <summary>What a path starts at that may be away or slow on its own: its drive or share on Windows, its first two names
    /// elsewhere (/Volumes/Backup, /mnt/work).</summary>
    private static string StartOf(string path) => OperatingSystem.IsWindows()
        ? (Path.GetPathRoot(path) ?? string.Empty).ToUpperInvariant()
        : string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Take(2));
}
