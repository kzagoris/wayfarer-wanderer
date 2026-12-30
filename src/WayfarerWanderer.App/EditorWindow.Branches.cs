// From Passenger 9fdc93e39 src/Passenger.App/MainWindow.Branches.cs (DeleteBranchAsync, DeleteBranchesAsync,
// ShowGoneBranchesAsync), MIT (notices/Passenger/LICENSE): English literals in place of Words, the undo over Wayfarer's
// own command history, and a delete tied to the folder and repository it was asked in.
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    /// <summary>The dialog of <see cref="ShowGoneBranchesAsync"/> while it is open.</summary>
    public GoneBranchesDialog? GoneBranchesWindow { get; private set; }

    /// <summary>The question before a branch or a tag is deleted, while it is asked.</summary>
    public ConfirmDialog? BranchQuestion { get; private set; }

    /// <summary>A branch or tag deleted: a local branch at once where another branch, a remote or a tag has all its commits,
    /// else once the person agrees, either way one command of Undo (<see cref="DeleteBranchesAsync"/>); a remote's branch, on
    /// the remote, or a tag once they agree.</summary>
    private async Task DeleteBranchAsync(BranchInfo branch)
    {
        if (branch.Kind == RefKind.Local)
        {
            string? asked = Vcs.Repository?.Root;
            if ((await Vcs.WithOwnCommitsAsync([branch])).Count > 0
                && !await AgreedAsync($"Delete {branch.Name}? It has commits of its own, on no other branch, remote or tag. Undo brings it back while git keeps them."))
            {
                return;
            }
            if (asked == Vcs.Repository?.Root)
            {
                await DeleteBranchesAsync([branch]);
            }
            return;
        }
        if (await AgreedAsync($"Delete the {(branch.Kind == RefKind.Tag ? "tag" : "remote branch")} {branch.Name}?"))
        {
            await Vcs.DeleteRefAsync(branch);
        }

        async Task<bool> AgreedAsync(string text)
        {
            ConfirmDialog question = new($"Delete {branch.Name}", text, "Delete");
            BranchQuestion = question;
            question.Closed += (_, _) => BranchQuestion = BranchQuestion == question ? null : BranchQuestion;
            return await question.ShowDialog<bool>(this);
        }
    }

    /// <summary>Local branches deleted, those that went one command of Undo, which makes each again at its commit with its
    /// upstream, and whose Redo deletes them again.</summary>
    private async Task DeleteBranchesAsync(IReadOnlyList<BranchInfo> branches)
    {
        string? repository = Vcs.Repository?.Root;
        IReadOnlyList<DeletedBranch> deleted = (await Vcs.DeleteBranchesAsync([.. branches.Select(b => (b.Name, b.Hash))])).Deleted;
        if (deleted.Count > 0 && repository is not null && repository == Vcs.Repository?.Root)
        {
            DeletedBranches gone = new(Vcs, repository, deleted);
            Commands.Keep(gone.Name, gone);
        }
    }

    /// <summary>Delete Local Branches Gone from Remote…: the branches whose upstream is gone listed, but those checked out here
    /// or in another worktree, and the ones the person leaves checked deleted once they agree to the list; with none, said.</summary>
    public async Task ShowGoneBranchesAsync()
    {
        string? repository = Vcs.Repository?.Root;
        GoneBranchesDialog dialog;
        using (Working? reading = Actions.Registry.Work.Begin(AppActions.DeleteGoneBranches, "Reading the branches…", stoppable: false))
        {
            if (reading is null || GoneBranchesWindow is not null)
            {
                return;
            }
            BranchInfo[] gone = [.. (await Vcs.BranchTreeAsync()).Branches.Where(b => b.UpstreamGone).OrderBy(b => b.Name, NameOrder.Instance)];
            BranchInfo[] free = [.. gone.Where(b => b is { IsCurrent: false, CheckedOutElsewhere: null })];
            string[] checkedOut = [.. gone.Except(free).Select(b => b.Name)];
            if (free.Length == 0)
            {
                string none = checkedOut.Length == 0 ? "No local branch tracks one that is gone from its remote, as last fetched" : GoneBranchesDialog.LeftOut(checkedOut);
                reading.Tell(false, none);
                StatusText = none;
                return;
            }
            IReadOnlySet<string> own = await Vcs.WithOwnCommitsAsync(free);
            if (repository != Vcs.Repository?.Root)
            {
                return;
            }
            dialog = new GoneBranchesDialog(free, own, checkedOut);
        }
        GoneBranchesWindow = dialog;
        dialog.Closed += (_, _) => GoneBranchesWindow = GoneBranchesWindow == dialog ? null : GoneBranchesWindow;
        if (await dialog.ShowDialog<IReadOnlyList<BranchInfo>?>(this) is { Count: > 0 } chosen && repository == Vcs.Repository?.Root)
        {
            await DeleteBranchesAsync(chosen);
        }
    }

    /// <summary>Local branches deleted together, as one command of Undo in the repository they were deleted in.</summary>
    private sealed class DeletedBranches(VcsController vcs, string repository, IReadOnlyList<DeletedBranch> deleted) : CommandHistory.IPart
    {
        private readonly string named = GoneBranchesDialog.Few([.. deleted.Select(b => b.Name)]);

        public string Name => deleted.Count == 1 ? $"Delete Branch {deleted[0].Name}" : $"Delete {deleted.Count} Branches";

        public IReadOnlyList<string> Paths => [];

        public long Size => 0;

        public string Asked(bool redo) => redo
            ? $"Redo {Name}? {named} {(deleted.Count == 1 ? "is" : "are")} deleted again."
            : $"Undo {Name}? {named} {(deleted.Count == 1 ? "comes" : "come")} back at the {(deleted.Count == 1 ? "commit it" : "commits they")} named.";

        public async Task<string?> PutAsync(bool redo)
        {
            if (vcs.Repository?.Root != repository)
            {
                return "it was made in another repository";
            }
            try
            {
                if (!redo)
                {
                    return await vcs.RestoreBranchesAsync(deleted);
                }
                // One deleted meanwhile, by a Redo that git stopped halfway or elsewhere, is gone already.
                HashSet<string> there = [.. (await vcs.LocalBranchesAsync()).Select(b => b.Name)];
                (string Name, string Hash)[] left = [.. deleted.Where(b => there.Contains(b.Name)).Select(b => (b.Name, b.Hash))];
                return left.Length == 0 ? null : (await vcs.DeleteBranchesAsync(left)).Outcome.Problem;
            }
            catch (GitUnreadException unread)
            {
                return unread.Message;
            }
        }
    }
}
