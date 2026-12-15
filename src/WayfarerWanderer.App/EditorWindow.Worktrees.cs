// From Passenger 72f86ac4 src/Passenger.App/MainWindow.Worktrees.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; a window of its own is another Wayfarer started on the folder as an agent's attach starts one
// (InstalledApp: the AppImage, a Velopack install's current folder, a Mac bundle), as Wayfarer runs one window a process.
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Git's worktrees, other checkouts of the repository in folders of their own: made in the New Worktree dialog
/// (the Git menu, or New Worktree from… in a branch's or tag's menu in the Git log's branches), opened one way wherever
/// asked (<see cref="OpenWorktree"/>), and removed once the person agrees, told what is lost.</summary>
public sealed partial class EditorWindow
{
    private WorktreeDialog? worktreeDialog;

    /// <summary>The New Worktree dialog while it is open.</summary>
    public WorktreeDialog? WorktreeWindow => worktreeDialog;

    /// <summary>The question before a worktree is removed, while it is asked.</summary>
    public ConfirmDialog? WorktreeQuestion { get; private set; }

    /// <summary>Starts a Wayfarer of its own on a folder, a window apart from this one; why it did not, or null where it
    /// started. A test's own in place of the program.</summary>
    public static Func<string, Task<string?>> StartWindow { get; set; } = StartWayfarerOnAsync;

    /// <summary>Starts a Wayfarer of its own on a folder with a file open in it (Open in New Window, and a folder
    /// opened in a new window): the folder, the file where given and the caret's place where given; why it did not,
    /// or null where it started, the program being started apart from this process, never through a shell string. A
    /// test's own in place of the program, recording the arguments it was given.</summary>
    public static Func<string, string?, Passenger.Text.TextPosition?, Task<string?>> StartWindowWithFile { get; set; } = StartWayfarerOnFileAsync;

    private void AddWorktrees()
    {
        Actions.Registry.Add(new IdeAction(AppActions.NewWorktree, "New Worktree…", "Git", _ => IdeErrors.Observe(ShowNewWorktreeAsync(null)))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : Vcs.WhyNotNewWorktree,
            Words = ["Worktree", "Working tree", "Checkout"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.Worktrees, "Open Worktree…", "Git", _ => IdeErrors.Observe(ShowWorktreesAsync()))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : Vcs.WhyNotOpenWorktree,
            Words = ["Worktree", "Working tree"],
        });
    }

    /// <summary>New Worktree… from a branch or tag (null for HEAD): the dialog over the window, then the worktree it closes
    /// with made, trusted as the repository is and opened in a window of its own where asked.</summary>
    public async Task ShowNewWorktreeAsync(BranchInfo? from)
    {
        VcsController vcs = Vcs;
        if (vcs.WhyNotNewWorktree is { } refused)
        {
            StatusText = refused;
            return;
        }
        WorktreeStart start;
        using (Actions.Registry.Work.Begin(AppActions.NewWorktree, "Reading the branches and worktrees…"))
        {
            (IReadOnlyList<BranchInfo> branches, _) = await vcs.BranchTreeAsync();
            IReadOnlyList<WorktreeInfo> worktrees = await vcs.WorktreesAsync();
            start = new WorktreeStart(from, branches, worktrees.FirstOrDefault(w => w.IsMain)?.Folder ?? vcs.Repository!.Root);
        }
        WorktreeDialog dialog = new(start, vcs.CommitAtAsync);
        worktreeDialog = dialog;
        dialog.Closed += (_, _) => worktreeDialog = worktreeDialog == dialog ? null : worktreeDialog;
        if (await dialog.ShowDialog<WorktreeChoice?>(this) is not { } choice || vcs != Vcs || !(await vcs.AddWorktreeAsync(choice.Plan)).Succeeded)
        {
            return;
        }
        if (choice.Open)
        {
            OpenWorktree(choice.Plan.Folder, newWindow: true);
        }
        else
        {
            TrustAsRepository(PathNames.Canonical(choice.Plan.Folder));
        }
    }

    /// <summary>Open Worktree…: the repository's worktrees to choose from, each by what it has checked out with its folder's
    /// name beside it, this window's first and marked so; another chosen opens through <see cref="OpenWorktree"/>, in a
    /// window of its own where asked (<see cref="WorktreesPopup.InNewWindow"/>), and its Delete removes the one chosen as
    /// Remove Worktree… does, the rest read again. Null, said, with no other worktree.</summary>
    public async Task<WorktreesPopup?> ShowWorktreesAsync()
    {
        VcsController vcs = Vcs;
        if (vcs.WhyNotOpenWorktree is { } refused)
        {
            StatusText = refused;
            return null;
        }
        IReadOnlyList<WorktreeInfo> worktrees;
        using (Actions.Registry.Work.Begin(AppActions.Worktrees, "Reading the worktrees…"))
        {
            worktrees = await vcs.WorktreesAsync();
        }
        if (vcs != Vcs)
        {
            return null;
        }
        WorktreesPopup popup = new("Open Worktree", Listed(worktrees), async chosen =>
            vcs == Vcs && await RemoveWorktreeAsync(chosen.Worktree) ? Listed(await vcs.WorktreesAsync()) : null);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is { Here: false })
            {
                OpenWorktree(chosen.Worktree.Folder, popup.InNewWindow);
            }
        });
        return popup;

        IReadOnlyList<WorktreeRow> Listed(IReadOnlyList<WorktreeInfo> read) => [.. read.Where(w => w.Gone is null && !w.Bare)
            .Select(w => new WorktreeRow(BranchesPanel.CheckedOut(w), BranchesPanel.Named(w, read), w, vcs.Shows(w)))];
    }

    /// <summary>The one way a worktree opens (Open Worktree…, the branches panel's Open, New Worktree…): showing what this
    /// window shows of its repository, the project folder at the same path below the worktree's top where it has one, else
    /// its folder; trusted as the repository is, and in a window of its own with <paramref name="newWindow"/>, else in
    /// this one.</summary>
    public void OpenWorktree(string worktree, bool newWindow)
    {
        string folder = PathNames.Canonical(worktree);
        TrustAsRepository(folder);
        string? same = Session is { } open && Vcs.Repository is { } repository && PathNames.Relative(open.Root, repository.Root) is { } below
            ? PathNames.Canonical(Path.Combine(folder, below))
            : null;
        string opened = same is not null && Directory.Exists(same) ? same : folder;
        if (newWindow)
        {
            IdeErrors.Observe(StartApartAsync(opened));
            return;
        }
        UnawaitedWork.Observe(OpenWorkspaceInteractiveAsync(opened));
    }

    /// <summary>Remove Worktree… in the branches panel, and Delete in Open Worktree…: refused, said, by the one rule
    /// (<see cref="BranchesPanel.WhyNotRemove"/>) or while another removal is under way, before the question and once it is
    /// answered; else, the person agreeing, told what goes to the Trash with its folder (its changes no commit holds, the
    /// files git ignores there), the folder moved there and the worktree forgotten by git. Whether it went.</summary>
    public async Task<bool> RemoveWorktreeAsync(WorktreeInfo worktree)
    {
        VcsController vcs = Vcs;
        if (Refused())
        {
            return false;
        }
        int? changes = await vcs.WorktreeChangesAsync(worktree);
        int orphaned = await vcs.OrphanedByAsync(worktree);
        string? branch = worktree.BranchName;
        string folder = PathNames.Shown(worktree.Folder, null);
        string stays = branch is not null ? $" The branch {branch} and its commits stay."
            : orphaned > 0 ? $" Its detached HEAD holds {(orphaned == 1 ? "1 commit" : $"{orphaned} commits")} no branch or tag holds, which {(orphaned == 1 ? "goes" : "go")} with it: make a branch there first to keep {(orphaned == 1 ? "it" : "them")}."
            : string.Empty;
        string committed = branch is null && orphaned > 0 ? "Its changes are all committed, but" : "Its changes are all committed;";
        string text = worktree.Gone is not null
            ? $"Forget the worktree {worktree.Name}? Its folder is gone already.{stays}"
            : changes is int changed and > 0
                ? $"Move the folder of the worktree {worktree.Name}, {folder}, to the Trash and have git forget the worktree? {(changed == 1 ? "1 file changed there that no commit holds goes" : $"{changed} files changed there that no commit holds go")} to the Trash with it, to be found there.{stays}"
                : $"Move the folder of the worktree {worktree.Name}, {folder}, to the Trash and have git forget the worktree? {committed} what git ignores there (build output, local settings) goes to the Trash with it.{stays}";
        ConfirmDialog question = new("Remove Worktree", text, "Remove");
        WorktreeQuestion = question;
        bool agreed;
        try
        {
            agreed = await question.ShowDialog<bool>(this);
        }
        finally
        {
            WorktreeQuestion = null;
        }
        // Asked again once answered: a window may have opened the worktree while the question stood.
        if (!agreed || vcs != Vcs || Refused())
        {
            return false;
        }
        await vcs.RemoveWorktreeAsync(worktree);
        return true;

        bool Refused()
        {
            if ((Actions.Registry.Work.Of(AppActions.Worktrees) is { } under ? ActionWork.Busy(under) : BranchesPanel.WhyNotRemove(worktree, vcs, WhyNotRemoveWorktree)) is not { } refused)
            {
                return false;
            }
            StatusText = refused;
            return true;
        }
    }

    /// <summary>This window's hold on the working tree its folder belongs to, while a folder is open
    /// (<see cref="OpenWorktrees"/>).</summary>
    private IDisposable? worktreeHold;

    /// <summary>This window now shows <paramref name="session"/>'s folder (or none): held as its working tree in this
    /// process and, where a state folder is kept, against every other Wayfarer process, until it shows another.</summary>
    private void FollowWorktreeHold(ProjectSession? session)
    {
        worktreeHold?.Dispose();
        worktreeHold = session is null ? null : OpenWorktrees.Hold(this, session.Root, KeptStateRoot);
    }

    /// <summary>Why a worktree cannot be removed while a window shows it: another window of this process, or a window
    /// of another Wayfarer process holding its lock in the shared state folder; null where none does. Thread-safe
    /// (<see cref="OpenWorktrees"/>): a removal asks it again on its worker, immediately before the folder moves.</summary>
    private string? WhyNotRemoveWorktree(WorktreeInfo worktree)
    {
        string root = PathNames.Canonical(worktree.Folder);
        return OpenWorktrees.AnotherWindowShows(root, this) || OpenWorktrees.HeldElsewhere(root, KeptStateRoot)
            ? $"A window shows {worktree.Name}: close it there first"
            : null;
    }

    /// <summary>A worktree of a trusted repository trusted as it is, where trusting it trusts it alone (beside the
    /// repository, in no other): its files are the repository's own, checked out elsewhere.</summary>
    private void TrustAsRepository(string worktree)
    {
        if (Vcs.Repository is { } repository && WorkspaceTrust.Trusts(repository.Root) && !WorkspaceTrust.Trusts(worktree) && WorkspaceTrust.TrustsAlone(worktree))
        {
            TrustAndKeep(worktree);
        }
    }

    /// <summary>A window apart started on a folder, or why not said.</summary>
    private async Task StartApartAsync(string folder)
    {
        if (await StartWindow(folder) is { } why)
        {
            StatusText = $"Wayfarer could not start a window on {PathNames.Shown(folder, null)}: {why}";
        }
    }

    /// <summary>The Wayfarer the person would start (<see cref="Mcp.InstalledApp"/>), started on a folder apart from this
    /// process; why not, or null.</summary>
    private static async Task<string?> StartWayfarerOnAsync(string folder) =>
        await StartWayfarerOnFileAsync(folder, null, null);

    /// <summary>The Wayfarer the person would start, started on a folder with a file open apart from this process;
    /// why not, or null.</summary>
    private static async Task<string?> StartWayfarerOnFileAsync(string folder, string? file, Passenger.Text.TextPosition? caret)
    {
        try
        {
            await Mcp.InstalledApp.StartAsync(folder, file, caret, new Dictionary<string, string>(), CancellationToken.None);
            return null;
        }
        catch (Exception refused) when (ChildFailures.Of(refused) || refused is InvalidOperationException)
        {
            IdeLog.Write(IdeLog.Ide, $"Could not start Wayfarer on {folder}: {refused.Message}");
            return refused.Message;
        }
    }
}
