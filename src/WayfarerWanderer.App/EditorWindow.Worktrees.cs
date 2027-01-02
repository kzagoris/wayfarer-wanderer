// From Passenger 1724c9bc2 src/Passenger.App/MainWindow.Worktrees.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; a window of its own is another Wayfarer started on the folder as an agent's attach starts one
// (InstalledApp: the AppImage, a Velopack install's current folder, a Mac bundle), as Wayfarer runs one window a process.
// Which worktrees other windows are on, and bringing one forward, go through OpenWorktrees across processes, where
// upstream looks through its own process's windows (IsOn); a launch's worktree is trusted by Program as it opens it.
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
        Actions.Registry.Add(new IdeAction(AppActions.NewWorktree, "New Worktree…", "Git", _ => ObserveGit(ShowNewWorktreeAsync(null)))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : Vcs.WhyNotNewWorktree,
            Words = ["Worktree", "Working tree", "Checkout"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.Worktrees, "Open Worktree…", "Git", _ => ObserveGit(ShowWorktreesAsync()))
        {
            WhyNot = _ => WhyNotOpenWorktree(),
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
        using (Actions.Registry.Work.Begin(AppActions.NewWorktree, "Reading the branches and worktrees…", stoppable: false))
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
            TrustAsRepository(PathNames.Canonical(choice.Plan.Folder), vcs.Repository?.CommonDir);
        }
    }

    /// <summary>Why Open Worktree… has nothing to offer: the open folder's reason, or, its folder gone, none but for one that
    /// was in no working tree.</summary>
    private string? WhyNotOpenWorktree() => LeftTree is not null ? null : Session is null ? Refusals.NoFolder : Vcs.WhyNotOpenWorktree;

    /// <summary>Open Worktree…: the repository's worktrees, or those left of the one a folder now gone was in, to choose from, each by what it has checked out with its folder's
    /// name beside it, this window's first and marked so, then the last used first (opened in Wayfarer, else made), one
    /// another window shows marked so; another chosen opens through <see cref="OpenWorktree"/>, in a window of its own where
    /// asked (<see cref="WorktreesPopup.InNewWindow"/>), and its Delete removes the one chosen as Remove Worktree… does, the
    /// rest read again. Null, said, with no other worktree.</summary>
    public async Task<WorktreesPopup?> ShowWorktreesAsync()
    {
        VcsController vcs = Vcs;
        if (WhyNotOpenWorktree() is { } refused)
        {
            StatusText = refused;
            return null;
        }
        IReadOnlyList<WorktreeInfo> worktrees;
        using (Actions.Registry.Work.Begin(AppActions.Worktrees, "Reading the worktrees…", stoppable: false))
        {
            worktrees = await (LeftTree is { } left ? Git.WorktreesAsync(left.CommonDir) : vcs.WorktreesAsync());
        }
        if (vcs != Vcs)
        {
            return null;
        }
        WorktreesPopup popup = new("Open Worktree", WorktreeRows(worktrees), chosen =>
            vcs == Vcs ? BeginRemovalAsync(chosen.Worktree) : Task.CompletedTask);
        // However it closes, why a worktree stayed was seen.
        popup.DetachedFromVisualTree += (_, _) => vcs.ForgetStayed(popup.Stayed);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is { Here: false })
            {
                OpenWorktree(chosen.Worktree.Folder, popup.InNewWindow);
            }
        });
        return popup;
    }

    /// <summary>The worktrees git lists that are there to open, as Open Worktree… and the Welcome screen show them.</summary>
    private IReadOnlyList<WorktreeRow> WorktreeRows(IReadOnlyList<WorktreeInfo> read)
    {
        // The recent folders as their file has them now: every other window, a process of its own, writes its openings there.
        IReadOnlyDictionary<WorktreeInfo, DateTimeOffset> opened = WorktreeRow.LastOpened(read,
            (RecentKept?.Peek() ?? new()).Folders.Select(recent => KeyValuePair.Create(recent.Key, recent.Value.Opened)));
        return [.. read.Where(w => w.Gone is null && !w.Bare).Select(w => new WorktreeRow(BranchesPanel.CheckedOut(w), BranchesPanel.Named(w, read), w, Vcs.Shows(w),
            Elsewhere: ShownElsewhere(PathNames.Canonical(w.Folder)), Used: opened.TryGetValue(w, out DateTimeOffset at) ? at : w.Made) { Removal = Vcs.RemovalOf(w) })];
    }

    /// <summary>Whether another window is on the worktree in a folder (a canonical path), whatever folder of it that window
    /// shows: another window of this process, or one of another Wayfarer process holding its lock in the shared state folder.
    /// The one rule for Open Worktree…'s mark and choice and the refusal to remove a worktree. Any thread.</summary>
    private bool ShownElsewhere(string worktree) =>
        OpenWorktrees.AnotherWindow(worktree, this) is not null || OpenWorktrees.HeldElsewhere(worktree, KeptStateRoot);

    /// <summary>Brings the other window on a worktree forward (<see cref="ShownElsewhere"/>), or says it did not come.</summary>
    private async Task BringWorktreeForwardAsync(string worktree)
    {
        if (OpenWorktrees.AnotherWindow(worktree, this) is { } other)
        {
            other.BringForward(null, null);
        }
        else if (KeptStateRoot is not { } state || !await OpenWorktrees.AskForwardAsync(worktree, state, null, null))
        {
            StatusText = OpenWorktrees.DidNotCome(worktree);
        }
    }

    /// <summary>This window in front of the rest, the keys its, as another Wayfarer asks (<see cref="OpenWorktrees"/>) on being
    /// asked for the worktree this one shows, with the file it was asked to open, at its caret's place.</summary>
    internal void BringForward(string? file, Passenger.Text.TextPosition? caret)
    {
        UiThread.Check();
        if (!IsVisible)
        {
            return;
        }
        if (WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            WindowState = Avalonia.Controls.WindowState.Normal;
        }
        Activate();
        if (file is not null && File.Exists(file))
        {
            NavigateTo(file, caret ?? new Passenger.Text.TextPosition(0, 0));
        }
    }

    /// <summary>The one way a worktree opens (Open Worktree…, the branches panel's Open, New Worktree…): showing what this
    /// window shows of its repository, the project folder at the same path below the worktree's top where it has one, else
    /// its folder; trusted as the repository is, and in a window of its own with <paramref name="newWindow"/>, else in
    /// this one. One another window shows opens no second time: that window comes forward.</summary>
    public void OpenWorktree(string worktree, bool newWindow)
    {
        string folder = PathNames.Canonical(worktree);
        if (ShownElsewhere(folder))
        {
            ObserveGit(BringWorktreeForwardAsync(folder));
            return;
        }
        // As this window shows or, its folder gone, showed the repository.
        Git? tree = LeftTree ?? Vcs.Repository;
        TrustAsRepository(folder, tree?.CommonDir);
        string opened = SameInWorktree(LeftTree is null ? Session?.Root : goneFolder?.Folder, tree?.Root, folder);
        if (newWindow)
        {
            IdeErrors.Observe(StartApartAsync(opened));
            return;
        }
        UnawaitedWork.Observe(OpenWorkspaceInteractiveAsync(opened));
    }

    /// <summary>What a worktree opens on (<see cref="OpenWorktree"/>, <see cref="WorktreeLaunch"/>): the folder at the same path
    /// below its folder as <paramref name="shown"/> lies below <paramref name="top"/>, the top of the worktree it was opened
    /// in, where the worktree has one, no link out of it; else the worktree's folder. Canonical paths.</summary>
    internal static string SameInWorktree(string? shown, string? top, string worktree)
    {
        string? same = shown is not null && top is not null && PathNames.Relative(shown, top) is { } below
            ? PathNames.Canonical(Path.Combine(worktree, below))
            : null;
        return same is not null && PathNames.Within(same, worktree) && Directory.Exists(same) ? same : worktree;
    }

    /// <summary>Remove Worktree… (<see cref="BeginRemovalAsync"/>) to its end: whether it was agreed to.</summary>
    public async Task<bool> RemoveWorktreeAsync(WorktreeInfo worktree)
    {
        if (await BeginRemovalAsync(worktree) is not { } removal)
        {
            return false;
        }
        await removal.Ended;
        return true;
    }

    /// <summary>A removal the person agreed to, done once the worktree has gone or stayed.</summary>
    private sealed record WorktreeRemovalRun(Task Ended);

    /// <summary>Remove Worktree… in the branches panel, and Delete in Open Worktree…: refused, said, by the one rule
    /// (<see cref="BranchesPanel.WhyNotRemove"/>), before the question and once it is answered; else, the person agreeing,
    /// told what goes to the Trash with its folder (its changes no commit holds, the files git ignores there), its removal
    /// begun (<see cref="VcsController.RemoveWorktreeAsync"/>). That, or null where they did not agree.</summary>
    private async Task<WorktreeRemovalRun?> BeginRemovalAsync(WorktreeInfo worktree)
    {
        VcsController vcs = Vcs;
        if (Refused())
        {
            return null;
        }
        (int? changes, Words? unsaid) = await vcs.WorktreeChangesAsync(worktree);
        int orphaned = await vcs.OrphanedByAsync(worktree);
        string? branch = worktree.BranchName;
        string folder = PathNames.Shown(worktree.Folder, null);
        string stays = branch is not null ? $" The branch {branch} and its commits stay."
            : orphaned > 0 ? $" Its detached HEAD holds {(orphaned == 1 ? "1 commit" : $"{orphaned} commits")} no branch or tag holds, which {(orphaned == 1 ? "goes" : "go")} with it: make a branch there first to keep {(orphaned == 1 ? "it" : "them")}."
            : string.Empty;
        string committed = branch is null && orphaned > 0 ? "Its changes are all committed, but" : "Its changes are all committed;";
        string text = worktree.Gone is not null
            ? $"Forget the worktree {worktree.Name}? Its folder is gone already.{stays}"
            : unsaid is not null
                ? $"Move the folder of the worktree {worktree.Name}, {folder}, to the Trash and have git forget the worktree? Changes that no commit holds may go to the Trash with it, to be found there: git could not say what changed ({unsaid.Shown}).{stays}"
            : changes is int changed and > 0
                ? $"Move the folder of the worktree {worktree.Name}, {folder}, to the Trash and have git forget the worktree? {(changed == 1 ? "1 file changed there that no commit holds goes" : $"{changed} files changed there that no commit holds go")} to the Trash with it, to be found there.{stays}"
                : $"Move the folder of the worktree {worktree.Name}, {folder}, to the Trash and have git forget the worktree? {committed} what git ignores there (build output, local settings) goes to the Trash with it.{stays}";
        ConfirmDialog question = new("Remove Worktree", text, "Remove", lasting: changes > 0 || unsaid is not null);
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
            return null;
        }
        Task<VcsOutcome> ended = vcs.RemoveWorktreeAsync(worktree);
        IdeErrors.Observe(ended);
        return new WorktreeRemovalRun(ended);

        bool Refused()
        {
            if ((vcs.Repository is null ? vcs.NoRepository : BranchesPanel.WhyNotRemove(worktree, vcs, WhyNotRemoveWorktree)) is not { } refused)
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

    /// <summary>Why a worktree cannot be removed while another window is on it (<see cref="ShownElsewhere"/>); null where none
    /// is. A removal asks it again on its worker, immediately before the folder moves.</summary>
    private string? WhyNotRemoveWorktree(WorktreeInfo worktree) =>
        ShownElsewhere(PathNames.Canonical(worktree.Folder)) ? $"A window shows {worktree.Name}: close it there first" : null;

    /// <summary>The one rule a worktree opened as a worktree (Open Worktree…, the branches panel, New Worktree…, a launch's
    /// <c>--worktree</c>) is trusted by: as its repository is, the folder git keeps it in (<paramref name="repository"/>, its
    /// common folder, which trusting the main worktree trusts), never as the worktree it was opened from happens to be; only
    /// where trusting it trusts it alone (beside the repository, in no other), and never one the person said not to trust
    /// (<see cref="WorkspaceTrust.TrustsWorktree"/>).</summary>
    internal void TrustAsRepository(string worktree, string? repository)
    {
        if (repository is not null && !WorkspaceTrust.Trusts(worktree) && WorkspaceTrust.TrustsWorktree(worktree, repository))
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
