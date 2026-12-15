// From Passenger 1724c9bc2 src/Passenger.App/WorktreeLaunch.cs, MIT (notices/Passenger/LICENSE): English literals in place
// of Words. Wayfarer runs one window a process, so a launch never opens a worktree through a running window: it opens the
// folder Recent Folders last had for the repository, at the same path in the worktree, and asks the window of another
// process that has the worktree open already to come forward (OpenWorktrees.AskForwardAsync).
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Welcome;

namespace WayfarerWanderer.App;

/// <summary><c>--worktree NAME</c>: the worktree of the repository Wayfarer is started in whose branch, else whose folder, is
/// named NAME, opened as Open Worktree… opens one: on the folder Recent Folders last had for the repository, where the
/// worktree has it (<see cref="Found.Opens"/>), else on its own.</summary>
public static class WorktreeLaunch
{
    /// <summary>A worktree found: its folder, the folder in it to open, and the folder git keeps the repository in (its
    /// common folder), whose trust it opens with; canonical paths.</summary>
    public sealed record Found(string Folder, string Opens, string Repository);

    /// <summary>The worktree named in the repository <paramref name="from"/> is in, refused, saying why, where it is in no
    /// repository git reads or none of its worktrees is named so. <paramref name="stateFolder"/> keeps the recent
    /// folders.</summary>
    public static Found Find(string name, string from, string stateFolder) =>
        // Main's thread, before any window, as the command line is read: nothing else waits on it.
        Task.Run(() => FindAsync(name, from, stateFolder)).GetAwaiter().GetResult();

    private static async Task<Found> FindAsync(string name, string from, string stateFolder)
    {
        GitLookup lookup = await Git.OpenAsync(from);
        if (lookup.Tree is not { } git)
        {
            throw new FormatException(lookup.Refused is { } why
                ? $"{LaunchArguments.WorktreeFlag} could not read the repository '{from}' is in: {why.Shown}"
                : $"{LaunchArguments.WorktreeFlag} opens a worktree of the repository Wayfarer is started in, and '{from}' is in none");
        }
        (IReadOnlyList<WorktreeInfo> listed, Words? unread) = await git.WorktreesListedAsync();
        if (unread is not null)
        {
            throw new FormatException($"{LaunchArguments.WorktreeFlag} could not read the repository '{from}' is in: {unread.Shown}");
        }
        WorktreeInfo[] there = [.. listed.Where(w => w.Gone is null && !w.Bare)];
        // A branch is what the worktree is for, so it wins over another worktree's folder of the same name.
        WorktreeInfo named = there.FirstOrDefault(w => w.BranchName == name) ?? there.FirstOrDefault(w => w.Name == name)
            ?? throw new FormatException($"no worktree of the repository has the branch or folder '{name}'; its worktrees are {Listed([.. there.Select(w => Named(w, there))])}");
        string folder = PathNames.Canonical(named.Folder);
        IReadOnlyList<string> worktrees = [.. there.Select(w => PathNames.Canonical(w.Folder))];
        RecentFoldersState recent = new StateDocument<RecentFoldersState>(Path.Combine(stateFolder, StateStore.RecentFile)).Peek();
        return new Found(folder, FromRecent(folder, worktrees, recent), git.CommonDir);
    }

    /// <summary>A worktree as a refusal lists it, as Open Worktree… names its row: what it has checked out, its folder's
    /// name beside it.</summary>
    private static string Named(WorktreeInfo worktree, IReadOnlyList<WorktreeInfo> all) =>
        $"{BranchesPanel.CheckedOut(worktree)} ({BranchesPanel.Named(worktree, all)})";

    /// <summary>Names as a sentence lists them: "a", "a and b", "a, b and c".</summary>
    private static string Listed(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    /// <summary>The folder in <paramref name="worktree"/> at the path of the newest recent one in a worktree of the
    /// repository, or the worktree's own where none is recent or the worktree has none there.</summary>
    private static string FromRecent(string worktree, IReadOnlyList<string> worktrees, RecentFoldersState recent)
    {
        foreach ((string path, RecentFolder _) in recent.Newest())
        {
            if (Worktrees.Holding(path, worktrees) is { } top)
            {
                return EditorWindow.SameInWorktree(path, top, worktree);
            }
        }
        return worktree;
    }
}
