// From Passenger 04f94b027 src/Passenger.App/Vcs/WorktreeRow.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words.
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>One worktree Open Worktree… offers: what it has checked out, what it says beside that, whether it is this
/// window's or another window has it open, and when it was last used: opened in Wayfarer, else made, null where neither
/// is known.</summary>
public sealed record WorktreeRow(string Label, string Detail, WorktreeInfo Worktree, bool Here, bool Elsewhere = false, DateTimeOffset? Used = null)
{
    /// <summary>When Wayfarer last opened each worktree, from the paths the recent list keeps with when each was opened: the
    /// latest opening of its folder or of a folder inside it, one inside a worktree nested in another counting for the
    /// nested one alone.</summary>
    public static IReadOnlyDictionary<WorktreeInfo, DateTimeOffset> LastOpened(IReadOnlyList<WorktreeInfo> worktrees, IEnumerable<KeyValuePair<string, DateTimeOffset>> openings)
    {
        Dictionary<string, WorktreeInfo> byFolder = new(PathNames.Comparer);
        foreach (WorktreeInfo worktree in worktrees)
        {
            byFolder.TryAdd(PathNames.Canonical(worktree.Folder), worktree);
        }
        Dictionary<WorktreeInfo, DateTimeOffset> opened = [];
        foreach ((string path, DateTimeOffset at) in openings)
        {
            if (Worktrees.Holding(path, byFolder.Keys) is { } folder)
            {
                WorktreeInfo worktree = byFolder[folder];
                opened[worktree] = opened.TryGetValue(worktree, out DateTimeOffset before) && before > at ? before : at;
            }
        }
        return opened;
    }

    /// <summary>Rows in the order the list shows them: this window's first, then the last used first, those with no time
    /// known last, as git lists them.</summary>
    public static IReadOnlyList<WorktreeRow> Ordered(IEnumerable<WorktreeRow> rows) => [.. rows.OrderByDescending(w => w.Here).ThenByDescending(w => w.Used)];
}
