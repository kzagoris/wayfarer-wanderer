using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The window's Git, as Passenger's MainWindow.Vcs has it: the Commit and Git tool windows over one
/// <see cref="VcsController"/> that follows the open folder, the Git menu's actions, the change bars of every open file,
/// diffs in a window of their own, git's questions put to the person, and what Git says in the status line.</summary>
public sealed partial class EditorWindow
{
    private CommitView? commitView;
    private GitView? gitView;
    private DiffPanes? diffs;
    private GitWatcher? ownGit;
    private FileSystemWatcher? workingTree;
    private Timer? treeQuiet;

    /// <summary>The folder's paths changed since Git was last asked, which its next read is told: a change of what git
    /// ignores alone asks none.</summary>
    private readonly HashSet<string> treePaths = new(PathNames.Comparer);

    /// <summary>Whether the folder watcher lost changes (its buffer overflowed): the paths it kept meanwhile are
    /// incomplete, so the next read is a full one, told no paths at all. Under <see cref="treePaths"/>' lock.</summary>
    private bool treeOverflow;
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly GitBranchWidget branchButton = new();

    /// <summary>The open folder's Git: in no working tree until a folder in one opens.</summary>
    public VcsController Vcs { get; } = new();

    /// <summary>The Commit tool window, built as it is first shown or asked for.</summary>
    public CommitView CommitView => commitView ?? (CommitView)ToolDock[ToolWindowIds.Commit].Content;

    /// <summary>The Git tool window: its Log and the views opened beside it.</summary>
    public GitView GitWindow => gitView ?? (GitView)ToolDock[ToolWindowIds.Git].Content;

    /// <summary>What the status line says last: Git's outcomes and refusals.</summary>
    public string? StatusText
    {
        get => statusText.Text;
        set => statusText.Text = value;
    }

    /// <summary>Observes an action that asks git first: what git could not say refuses it, in the status line.</summary>
    private void ObserveGit(Task asked) => IdeErrors.Observe(ToldAsync(asked));

    private async Task ToldAsync(Task asked)
    {
        try
        {
            await asked;
        }
        catch (GitUnreadException unread)
        {
            ActionWork.Tell(false, unread.Message);
            StatusText = unread.Message;
        }
    }

    /// <summary>The status line along the window's foot (<see cref="StatusBar"/>): what was said last, the branch, which
    /// opens the branches, and the shown file's widgets.</summary>
    private Control StatusLine()
    {
        branchButton.Click += (_, _) => ObserveGit(ShowBranchPopupAsync());
        statusText.Classes.Add(StyleClasses.Status);
        return StatusBar();
    }

    /// <summary>The Commit window at the left and the Git window at the bottom, each built as it is first shown.</summary>
    private void AddVcsToolWindows()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Commit, "Commit", IconKeys.Commit, MakeCommit, ToolAnchor.LeftTop)
        {
            Action = AppActions.ShowCommit,
            ActionTitle = "Commit Tool Window",
        });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Git, "Git", IconKeys.Branch, MakeGit, ToolAnchor.BottomLeft)
        {
            Action = AppActions.ShowGit,
            ActionTitle = "Git Tool Window",
            Tools = () => gitView?.Tabs,
            TabNames = ["Log"],
        });
    }

    /// <summary>Git's actions and what the window does with what Git says, before the menus are made.</summary>
    private void AddVcs()
    {
        treeQuiet = new Timer(_ => AfterFolderLook(() =>
        {
            List<string>? paths;
            bool overflow;
            lock (treePaths)
            {
                // Changes lost to an overflow: what was kept is not what changed, so Git reads the whole tree.
                overflow = treeOverflow;
                paths = overflow ? null : [.. treePaths];
                treePaths.Clear();
                treeOverflow = false;
            }
            IdeErrors.Observe(Vcs.FolderChangedAsync(gitMoved: overflow, paths, lost: overflow));
            DatabaseFilesChanged(paths);
            TableFilesChanged(paths);
            HttpFilesChanged(paths);
            if (languageClients.GetValueOrDefault("java") is { HasExited: false } java)
            {
                UnawaitedWork.Observe(java.FilesChangedAsync(paths, sentSources.ContainsKey, semanticLifetime.Token));
            }
            // What a program that the build tool runs, or a terminal, has generated: a build of the IDE's own tells of that as it ends.
            if (Session is { IsBuilding: false }) UnawaitedWork.Observe(TakeKotlinBuiltAsync());
        }));
        Vcs.SaveFirst = SaveAllFirstAsync;
        Vcs.WhyNotRemoveElsewhere = WhyNotRemoveWorktree;
        Vcs.MoveToTrash = TrashForGitAsync;
        Vcs.RolledBack += (_, kept) => Commands.Keep(kept.Name, kept);
        Vcs.ChooseRemote = ChooseRemoteAsync;
        Vcs.AskGit = AskGitAsync;
        Vcs.Work = Actions.Registry.Work;
        Vcs.Message += (_, message) => StatusText = message;
        // The holds of files held back whole learn their changes before a stash or a checkout takes them away.
        Vcs.LookFirst = async paths =>
        {
            if (Session is { } session)
            {
                Task read = session.HeldBack.ReadChangesAsync(Vcs, paths);
                IdeErrors.Observe(read);
                await read.Ended();
            }
        };
        Vcs.Changed += (_, _) =>
        {
            // Before the Commit window lists the files, which it does by what is held back.
            Session?.HeldBack.Follow(Vcs);
            OnVcsChanged();
            FollowTree();
        };
        Vcs.ConflictsFound += (_, _) => ShowConflicts();
        // A worktree made or removed: a recent folder in it is kept with its repository, or forgotten.
        Vcs.HistoryChanged += (_, _) => IdeErrors.Observe(LookAtRecentAsync());
        Vcs.RemovalsChanged += (_, _) =>
        {
            gitView?.Log.Branches?.FollowRemovals();
            (SearchShown as WorktreesPopup)?.Follow(Vcs.RemovalOf);
        };
        // The stashes a checkout left to unstash on the way back are kept with the folder, so a restart still unstashes them.
        Vcs.ReturningChanged += (_, change) => Session?.GitKept.Change(kept => kept with { Returning = change.Over(kept.Clamped().Returning) });
        AddVcsActions();
        AddFolderGone();
        AddWorktrees();
        AddStashes();
        AddGetFromBranch();
        AddHistoryActions();
        // Back from another program, the open files take what it changed on disk, and Git is read again.
        Activated += (_, _) =>
        {
            Vcs.ReloadOpenFiles();
            IdeErrors.Observe(Vcs.RefreshAsync());
        };
        // As the window starts to close, before its session ends: nothing of Git holds the folder from then on.
        Closing += (_, _) =>
        {
            closingGitRoot = Vcs.Repository?.Root ?? closingGitRoot;
            vcsClosed = true;
            Unwatch();
            IdeErrors.Observe(Vcs.CloseAsync());
        };
        Closed += (_, _) =>
        {
            treeQuiet?.Dispose();
            Vcs.Dispose();
        };
    }

    /// <summary>The Commit window's view, as it is first shown or asked for.</summary>
    private CommitView MakeCommit()
    {
        CommitView view = commitView = new CommitView(Vcs, () => Session?.HeldBack);
        view.OpenRequested += (_, path) => OpenFromExplorer(path);
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        view.DiffRequested += (_, path) => ObserveGit(ShowDiffAsync(path));
        view.RollbackRequested += (_, changes) => ObserveGit(RollbackAsync(changes));
        view.RollbackRefused += (_, why) => StatusText = why;
        view.DeleteRequested += (_, path) => IdeErrors.Observe(DeleteAsync(path));
        view.IgnoreRequested += (_, path) => ObserveGit(IgnoreAsync(path));
        view.ResolveRequested += (_, _) => ShowConflicts();
        // Fetched by now: the Push dialog, which lists what the remote has and offers Update and Push.
        view.PushRefusedAsBehind += (_, why) => ObserveGit(ShowPushAsync(null, elsewhere: false, why));
        view.MergeRequested += (_, path) => ObserveGit(MergeAsync(path));
        view.ReopenRequested += (_, path) => ObserveGit(ReopenConflictAsync(path));
        view.StageRequested += (_, asked) => ObserveGit(StageFilesAsync(asked.Changes, asked.Stage));
        view.Confirm = (title, text, yes) => new ConfirmDialog(title, text, yes).ShowDialog<bool>(this);
        view.Committed += (_, made) => Session?.CommitMessages.Committed(made.Repository, made.Message);
        return view;
    }

    /// <summary>The Git window's view, as it is first shown or asked for.</summary>
    private GitView MakeGit()
    {
        GitView view = gitView = new GitView(Vcs);
        view.DiffRequested += (_, chosen) => ObserveGit(ShowCommitDiffAsync(chosen.Commit, chosen.File));
        view.CompareRequested += (_, chosen) => ObserveGit(CompareWithAsync(chosen.Local, chosen.Commit.Hash, chosen.Commit.Short, chosen.File.Path));
        view.WorkingTreeDiffRequested += (_, chosen) => ObserveGit(CompareWithWorkingTreeAsync(chosen.Compared, chosen.File));
        view.OpenRequested += (_, path) => OpenFromExplorer(path);
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        view.NewBranchRequested += (_, commit) =>
            Ask(ClosingAsking(new NamePopup($"New Branch from {commit.Short}", string.Empty, async name => (await NewBranchAtAsync(name, commit))?.Problem)));
        view.ResetRequested += (_, reset) => ObserveGit(ResetToAsync(reset));
        view.CheckoutRequested += (_, commit) => ObserveGit(CheckoutRevisionAsync(commit));
        view.CherryPickRequested += (_, commit) => ObserveGit(CherryPickAsync(commit));
        view.RevertRequested += (_, commit) => ObserveGit(RevertCommitAsync(commit));
        view.NewTagRequested += (_, commit) => ObserveGit(ShowNewTagAsync(commit.Hash));
        view.InteractiveRebaseRequested += (_, commit) => ObserveGit(InteractiveRebaseAsync(commit));
        view.StashDiffRequested += (_, asked) => ObserveGit(ShowStashDiffAsync(asked.Stash, asked.File));
        view.DropStash = AskDropStashAsync;
        view.GetFromRequested += (_, chosen) => ObserveGit(GetFromAsync(chosen.Compared.Revision, chosen.Compared.Name, [(chosen.File.Path, chosen.File.From ?? chosen.File.Path)]));
        if (view.Log.Branches is { } branches)
        {
            branches.NewWorktreeRequested += (_, from) => ObserveGit(ShowNewWorktreeAsync(from));
            branches.OpenWorktreeRequested += (_, asked) => OpenWorktree(asked.Worktree.Folder, asked.NewWindow);
            branches.RemoveWorktreeRequested += (_, worktree) => ObserveGit(RemoveWorktreeAsync(worktree));
            branches.WhyNotRemoveWorktree = WhyNotRemoveWorktree;
            branches.NewBranchRequested += (_, from) =>
                Ask(ClosingAsking(new NamePopup($"New Branch from {from.Name}", from.Kind == RefKind.Remote ? from.Name[(from.Name.IndexOf('/') + 1)..] : string.Empty,
                    async name => (await NewBranchFromAsync(name, from))?.Problem)));
            branches.CheckoutRequested += (_, asked) => ObserveGit(CheckoutAsync(asked.Branch, asked.All));
            branches.MergeRequested += (_, branch) => ObserveGit(MergeBranchAsync(branch));
            branches.PushRequested += (_, branch) => ObserveGit(ShowPushAsync(branch, elsewhere: false));
            branches.RemotesRequested += (_, _) => ShowRemotes();
            // The branch by its full name, which a tag of the same name never stands for; a moved tag to HEAD at first.
            branches.NewTagRequested += (_, branch) => ObserveGit(ShowNewTagAsync(branch.Ref.GitName ?? branch.Ref.FullName));
            branches.MoveTagRequested += (_, tag) => ObserveGit(ShowNewTagAsync("HEAD", tag.Name));
            branches.PushTagRequested += (_, tag) => ObserveGit(PushTagAsync(tag));
            branches.DeleteRemoteTagRequested += (_, tag) => ObserveGit(DeleteRemoteTagAsync(tag));
            branches.RenameRequested += (_, branch) =>
                Ask(ClosingAsking(new NamePopup($"Rename {branch.Name}", branch.Name, async name => (await Vcs.RenameBranchAsync(branch, name)).Problem)));
            branches.DeleteRequested += (_, branch) => ObserveGit(DeleteBranchAsync(branch));
            branches.DeleteGoneRequested += (_, _) => ObserveGit(ShowGoneBranchesAsync());
            branches.WorkingTreeDiffRequested += (_, branch) => ShowWorkingTreeDiff(WorkingTreeComparison.Of(branch));
        }
        return view;
    }

    /// <summary>Show Diff with Working Tree: a tab of the Git window listing the files that differ between a branch and the
    /// working tree, or those a stash holds (nothing applied), each opening as the branch or stash has it beside the file,
    /// where Settings opens diffs.</summary>
    public WorkingTreeDiffView? ShowWorkingTreeDiff(WorkingTreeComparison compared)
    {
        if (Vcs.Repository is null)
        {
            StatusText = Vcs.NoRepository;
            return null;
        }
        ToolDock.Show(ToolWindowIds.Git);
        return GitWindow.ShowWorkingTreeDiff(compared);
    }

    /// <summary>A file of a Show Diff with Working Tree tab beside the file now, as the branch or stash has it; an empty side
    /// where it has none of the file (a branch's file added since, one a stash deleted). A file a stash renamed is beside
    /// where the working tree still has it.</summary>
    private Task<DiffWindow?> CompareWithWorkingTreeAsync(WorkingTreeComparison compared, FileChange file)
    {
        if (compared.Stash is null)
        {
            return CompareWithAsync(file.Path, compared.Revision, compared.Name, file.From ?? file.Path, added: file.Kind == ChangeKind.Added);
        }
        return CompareWithAsync(compared.LocalOf(file), compared.RevisionOf(file), compared.Name, file.Path, added: file.Kind == ChangeKind.Deleted);
    }

    /// <summary>A popup that closes the window's asking popup once it is done.</summary>
    private NamePopup ClosingAsking(NamePopup popup)
    {
        popup.Done += (_, _) => CloseAsking();
        return popup;
    }

    /// <summary>The open folder's Git looked for and read as the folder opens; the watchers follow it.</summary>
    private async Task OpenVcsAsync(string root)
    {
        Unwatch();
        await Vcs.OpenAsync(root);
        if (Session is { } opened && PathNames.Same(opened.Root, root))
        {
            Vcs.KeepReturning(opened.GitKept.Value.Clamped().Returning.Select(r => (r.Repository, r.Branch, r.Stash)));
        }
        // A window closing, or gone on to another folder, while Git looked: nothing is watched for it.
        if (!vcsClosed && Session is { } session && PathNames.Same(session.Root, root))
        {
            Watch(root);
        }
    }

    /// <summary>Whether the window has begun to close, after which Git watches nothing.</summary>
    private bool vcsClosed;

    /// <summary>The branch in the status line, the change bars and the Explorer follow what Git read.</summary>
    private void OnVcsChanged()
    {
        branchButton.Show(Vcs);
        // What a .gitignore's lines ignore is read against the working tree, which may have changed.
        CheckAllFileMarks();
    }

    /// <summary>The branch the status bar shows, null while it shows none (outside a working tree).</summary>
    public string? BranchShown => branchButton.Shown;

    /// <summary>The status bar's branch popup: what is done next, then the local branches, each with its own menu.</summary>
    private async Task ShowBranchPopupAsync()
    {
        ActionContext context = Actions.Registry.Context();
        BranchesPanel? branches = GitWindow.Log.Branches;
        IReadOnlyList<Control> items = await GitBranchWidget.PopupAsync(Vcs, action => FlyoutEntry(new MenuEntry(action), context),
            () => Ask(ClosingAsking(new NamePopup("Create New Branch", string.Empty, async name => (await Vcs.NewBranchAsync(name)).Problem))),
            ShowAllBranches, (branch, all) => branches?.Menu(branch, all) ?? [], branches?.Favorites ?? new GitBranchesState());
        ShowOver(branchButton, items);
    }

    // Watching the folder: what changes on disk (a build, a terminal's commit) is read again once it pauses.

    /// <summary>Watches the open folder for files changing and the Git folder in it for Git's own state moving, both read
    /// again once changes pause; a Git folder elsewhere the controller watches itself.</summary>
    private void Watch(string root)
    {
        if (Vcs.Repository is { } repository && PathNames.Same(repository.GitDir, Path.Join(root, ".git")))
        {
            ownGit = new GitWatcher(repository.GitDir);
            ownGit.Moved += (_, lost) => IdeErrors.Observe(Vcs.FolderChangedAsync(gitMoved: true, lost: lost));
        }
        try
        {
            workingTree = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler heard = (_, e) =>
            {
                TreeChanged(e.FullPath, root);
                HeardForHistory(e.FullPath, came: e.ChangeType == WatcherChangeTypes.Created);
            };
            workingTree.Changed += heard;
            workingTree.Created += heard;
            workingTree.Deleted += heard;
            workingTree.Renamed += (_, e) =>
            {
                // Both ends: the destination alone may sit in a folder git ignores while the tracked source's
                // leaving it is the change Git must read.
                TreeChanged(e.OldFullPath, root);
                TreeChanged(e.FullPath, root);
                // Local History hears a move as its old path gone and its new one come.
                HeardForHistory(e.OldFullPath, came: false);
                HeardForHistory(e.FullPath, came: true);
            };
            workingTree.Error += (_, _) =>
            {
                lock (treePaths)
                {
                    treeOverflow = true;
                }
                treeQuiet?.Change(TreeQuiet, Timeout.InfiniteTimeSpan);
            };
            workingTree.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            workingTree?.Dispose();
            workingTree = null;
        }
    }

    /// <summary>How long the folder's changes pause before Git reads it again: a build writes many files at once.</summary>
    private static readonly TimeSpan TreeQuiet = TimeSpan.FromMilliseconds(400);

    /// <summary>A change in the open folder: one in its .git folder is the Git watcher's, one in a drive's Trash is nobody's,
    /// the rest read Git again once they pause.</summary>
    private void TreeChanged(string path, string root)
    {
        if (!PathNames.Within(path, Path.Join(root, ".git")) && !FreedesktopTrash.InDriveTrash(path))
        {
            lock (treePaths)
            {
                treePaths.Add(path);
            }
            treeQuiet?.Change(TreeQuiet, Timeout.InfiniteTimeSpan);
        }
    }

    private void Unwatch()
    {
        ownGit?.Dispose();
        ownGit = null;
        workingTree?.Dispose();
        workingTree = null;
        treeQuiet?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // The open files: each followed by Git for its change bars, and told of a move.

    /// <summary>Each open file's idle-save restart, kept so the file's closing takes it away with the rest.</summary>
    private readonly Dictionary<OpenDocument, EventHandler<DocumentChangedEventArgs>> idleRestarters =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>A file opened in the window: Git follows its text for its change bars.</summary>
    private void DocumentOpened(OpenDocument document)
    {
        EventHandler<DocumentChangedEventArgs> restart = (_, _) => RestartIdleSave();
        idleRestarters[document] = restart;
        document.Text.Changed += restart;
        Vcs.Attach(document);
        FollowFileMarks(document);
        FollowBookmarks(document);
        LookAt(document);
        history.Places.Attach(document.Path, document.Document);
        history.Attach(document.Path, document.Document);
        CheckContainerFile(document);
        TrackUnsavedText(document);
        WatchTableFile(document);
    }

    /// <summary>A file the window let go of: Git follows it no more and its idle-save restart is taken away.</summary>
    private void DocumentClosed(OpenDocument document)
    {
        ForgetLeftBehind(document);
        if (idleRestarters.Remove(document, out EventHandler<DocumentChangedEventArgs>? restart))
        {
            document.Text.Changed -= restart;
        }
        ForgetSignposts(document);
        Vcs.Detach(document);
        ForgetFileMarks(document);
        ForgetBookmarks(document);
        history.Places.Release(document.Document);
        history.Release(document.Document);
        containerChecks?.Detach(document);
        ForgetUnsavedText(document);
        DisposeTable(document);
    }

    private async Task<string?> ChooseRemoteAsync(string title, IReadOnlyList<string> remotes)
    {
        if (remotes.Count == 0)
        {
            return null;
        }
        if (remotes.Count == 1)
        {
            return remotes[0];
        }
        ListBox picker = new()
        {
            ItemsSource = remotes,
            SelectedItem = remotes.Contains("origin", StringComparer.Ordinal) ? "origin" : remotes[0],
        };
        Window dialog = ChoiceDialog(title, picker, "OK", out _);
        return await dialog.ShowDialog<bool>(this) ? picker.SelectedItem as string : null;
    }

    /// <summary>Every open file with changes written before Git, Build, Test, Run or Debug acts on the disk: the reason it
    /// could not be, else null. One something else changed on disk is left unsaved, and said once the others are written;
    /// <paramref name="outside"/>, given, has them instead.</summary>
    private string? SaveAllModified(List<OpenDocument>? outside = null)
    {
        List<(string Name, DiskState State)> changed = [];
        TakeTyped();
        bool savedKotlin = false;
        // One left behind by a folder gone is none a build or Git here would read; its banner says that it is not saved.
        foreach ((string path, OpenDocument open) in documents.Where(d => d.Value.IsModified && !keptBehind.ContainsKey(d.Value)).ToList())
        {
            try
            {
                WriteDocument(open);
                if (LanguageClassBridge.Compiles(path))
                {
                    savedKotlin = true;
                }
            }
            catch (ChangedOnDiskException refused)
            {
                outside?.Add(open);
                changed.Add((open.Name, refused.Look.State));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"{Path.GetFileName(path)} could not be saved: {error.Message}";
            }
        }
        if (savedKotlin)
        {
            RefreshLanguageClasses(forceCompile: true, saved: true);
        }
        return changed.Count > 0 && outside is null ? LeftAsChanged(changed) : null;
    }

    private static string LeftAsChanged(IReadOnlyList<(string Name, DiskState State)> changed) =>
        $"{DiskLook.Said(changed)} and {(changed.Count == 1 ? "was" : "were")} left unsaved: Save asks what to do{(changed.Count == 1 ? string.Empty : " with each")}";

    private Task<string?> SaveAllFirstAsync(Working? work, CancellationToken cancel) =>
        Task.FromResult(SaveAllModified());

    // The Git menu's actions.

    private void AddVcsActions()
    {
        Add(AppActions.Commit, "Commit…", () =>
        {
            ToolDock.Show(ToolWindowIds.Commit);
            IdeErrors.Observe(Vcs.RefreshAsync());
            CommitView.FocusMessage();
        });
        Add(AppActions.Push, "Push…", () => ObserveGit(ShowPushAsync(null, elsewhere: false)), remote: true);
        Add(AppActions.PushTo, "Push to…", () => ObserveGit(ShowPushAsync(null, elsewhere: true)), () => Vcs.Branch is null ? Refusals.Detached : null, remote: true);
        Add(AppActions.ManageRemotes, "Manage Remotes…", () => ShowRemotes());
        Add(AppActions.UpdateProject, "Update Project…", () => IdeErrors.Observe(Vcs.UpdateAsync()), remote: true);
        Add(AppActions.Fetch, "Fetch", () => IdeErrors.Observe(Vcs.FetchAsync()), remote: true);
        Add(AppActions.UpdateSubmodules, "Update Submodules", () => IdeErrors.Observe(Vcs.UpdateSubmodulesAsync()), () => Vcs.WhyNotUpdateSubmodules, remote: true);
        Add(AppActions.Branches, "Branches…", ShowAllBranches);
        Add(AppActions.DeleteGoneBranches, "Delete Local Branches Gone from Remote…", () => ObserveGit(ShowGoneBranchesAsync()));
        // At the commit chosen in the Git log where the log has the keys, else at HEAD; the dialog takes any other.
        Add(AppActions.NewTag, "New Tag…", () => ObserveGit(ShowNewTagAsync(
            (FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<GitLogView>(includeSelf: true)?.Selected?.Hash ?? "HEAD")));
        Add(AppActions.Stash, "Stash Changes…", () =>
            Ask(ClosingAsking(new NamePopup("Stash Changes", string.Empty, async message => (await Vcs.StashAsync(message)).Problem))), () => Vcs.WhyNotStash);
        Add(AppActions.Unstash, "Unstash Changes…", () => ObserveGit(ShowUnstashAsync()));
        Add(AppActions.ShowDiff, "Show Diff", () => ObserveGit(ShowDiffAsync(SourcePath!)), onFile: true);
        Add(AppActions.Annotate, "Annotate with Git Blame", () => ObserveGit(ToggleAnnotationsAsync()), onFile: true);
        // In a diff, the change at the caret of the side with the keys, as its band's arrow puts it back.
        Actions.Registry.Add(new IdeAction(AppActions.RollbackLines, "Rollback Lines", "Git", context =>
            ObserveGit(DiffWithKeys(context) is { } diff ? RollBackInDiffAsync(diff) : RollbackLinesAsync()))
        {
            WhyNot = context => DiffWithKeys(context) is { } diff ? diff.WhyNotRollBack : WhyNotGit(onFile: true, remote: false, null),
        });
        // In a diff, the changes (or lines) at its carets; in the Commit window, the files chosen there.
        Actions.Registry.Add(new IdeAction(AppActions.Stage, "Stage", "Git", context => Staging(context, stage: true))
        {
            WhyNot = context => WhyNotStaging(context, stage: true),
        });
        Actions.Registry.Add(new IdeAction(AppActions.Unstage, "Unstage", "Git", context => Staging(context, stage: false))
        {
            WhyNot = context => WhyNotStaging(context, stage: false),
        });
        // The Commit window's Group By › Directory: its files under their folders, else listed flat.
        Actions.Registry.Add(new IdeAction(AppActions.GroupByDirectory, "Group by Directory", "Git", _ => Vcs.GroupsByDirectory = !Vcs.GroupsByDirectory)
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : null,
            IsChecked = _ => Vcs.GroupsByDirectory,
        });
        Add(AppActions.NextChange, "Next Change", () => GoToChange(1), onFile: true);
        Add(AppActions.PreviousChange, "Previous Change", () => GoToChange(-1), onFile: true);
        Add(AppActions.ResolveConflicts, "Resolve Conflicts…", () => ShowConflicts(), () => Vcs.Conflicts.Count == 0 ? "No files are in conflict" : null);
        Actions.Registry.Add(new IdeAction(AppActions.ReopenConflict, "Reopen Conflict…", "Git",
            context => ObserveGit(ReopenConflictAsync(SolvedConflictOf(context)!)))
        {
            WhyNot = context => WhyNotGit(onFile: false, remote: false, () => WhyNotReopenConflict(context)),
        });
        Actions.Registry.Add(new IdeAction(AppActions.CreateRepository, VcsController.CreateRepository, "Git", _ => IdeErrors.Observe(Vcs.InitAsync()))
        {
            WhyNot = _ => Vcs.WhyNotCreate,
        });
        Actions.Registry.Add(new IdeAction(AppActions.CommitSigning, SigningFailure.SetUp.Shown, "Git", _ => ObserveGit(ShowCommitSigningAsync()))
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : null,
        });
        Actions.Registry.Add(new IdeAction(AppActions.CommitRefresh, "Refresh Changes", "Git", _ => IdeErrors.Observe(Vcs.RefreshAsync()))
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : null,
        });
        // In the Commit window the commit is made and pushed; elsewhere the window is shown to write its message.
        Actions.Registry.Add(new IdeAction(AppActions.CommitAndPush, "Commit and Push…", "Git", context =>
        {
            if (ToolWindowWithKeys(context)?.Id == ToolWindowIds.Commit)
            {
                ObserveGit(CommitAndPushAsync());
            }
            else
            {
                ToolDock.Show(ToolWindowIds.Commit);
                IdeErrors.Observe(Vcs.RefreshAsync());
                CommitView.FocusMessage();
            }
        })
        {
            WhyNot = _ => WhyNotGit(onFile: false, remote: true, null),
        });
        Actions.Registry.Add(new IdeAction(AppActions.VcsOperations, "VCS Operations…", "Git", context => ShowVcsOperations(context))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : null,
            Words = ["Git Operations", "Quick List", "Version Control"],
        });
        // From the branch chosen in the branches panel where it has the keys, else from the head.
        Actions.Registry.Add(new IdeAction(AppActions.NewBranch, "New Branch…", "Git", context => ShowNewBranch(context))
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : null,
        });
        Actions.Registry.Add(new IdeAction(AppActions.ContinueRebase, "Continue Rebase", "Git", _ => ObserveGit(ContinueRebase()))
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : Vcs.WhyNotContinueRebase,
        });
        Actions.Registry.Add(new IdeAction(AppActions.SkipRebase, "Skip Commit", "Git", _ => ObserveGit(SkipRebase()))
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : Vcs.WhyNotSkip,
        });
        foreach ((string id, string title, MergeOperation operation) in new[]
        {
            (AppActions.AbortRebase, "Abort Rebase", MergeOperation.Rebase),
            (AppActions.AbortMerge, "Abort Merge", MergeOperation.Merge),
            (AppActions.AbortCherryPick, "Abort Cherry-Pick", MergeOperation.CherryPick),
            (AppActions.AbortRevert, "Abort Revert", MergeOperation.Revert),
        })
        {
            string abortTitle = title;
            MergeOperation abortOperation = operation;
            Actions.Registry.Add(new IdeAction(id, title, "Git", _ => ObserveGit(AbortUnderWayAsync()))
            {
                WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository
                    : Vcs.Merge.Operation != abortOperation ? $"{abortTitle}: nothing is under way to abort" : Vcs.WhyNotAbort,
            });
        }
        // The Commit window's message history: the messages committed here, the one chosen taken into the message.
        Actions.Registry.Add(new IdeAction(AppActions.CommitMessageHistory, "Commit Message History", "Git", _ => ShowCommitMessageHistory())
        {
            WhyNot = _ => WhyNoCommitMessages(),
        });
        // From the commit chosen in the Git log, the commits after it up to HEAD planned in the Interactive Rebase dialog.
        Actions.Registry.Add(new IdeAction(AppActions.InteractiveRebase, "Interactively Rebase from Here…", "Git", _ => ObserveGit(InteractiveRebaseAsync(gitView!.Log.Selected!)))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : Vcs.WhyNotInteractiveRebase
                ?? (gitView?.Log.Selected is null ? "Choose the oldest commit to rebase in the Git log first" : null),
            Words = ["Rebase", "Squash", "Reword", "Fixup"],
        });
        // The arrow of a line the log's graph cuts short, followed from the commit chosen, as a click on it follows it.
        Actions.Registry.Add(new IdeAction(AppActions.GitLogOtherEnd, GitLogView.OtherEndTitle, "Git", context => GoToOtherEnd(LogWithKeys(context)!))
        {
            WhyNot = context => Session is null ? Refusals.NoFolder : Vcs.Repository is null ? Vcs.NoRepository
                : LogWithKeys(context) is { OtherEnds.Count: > 0 } ? null : GitLogView.NoLineCutShort,
        });
        Actions.Registry.Add(new IdeAction(AppActions.GitLogRefresh, "Refresh Git Log", "Git", _ =>
        {
            Vcs.Signatures.Forget();
            IdeErrors.Observe(GitWindow.RefreshAsync());
        })
        {
            WhyNot = _ => Vcs.Repository is null ? Vcs.NoRepository : null,
        });
        // A diff's own, whatever it compares, and a merge's: how its differences are highlighted, whether its lines wrap; and
        // the diff's file shown.
        Actions.Registry.Add(new IdeAction(AppActions.DiffSettings, "Diff Settings", "Git", context =>
        {
            if (DiffWithKeys(context) is { } diff)
            {
                diff.ShowSettings();
            }
            else
            {
                MergeWithKeys(context)!.ShowSettings();
            }
        })
        {
            WhyNot = context => DiffWithKeys(context) is null && MergeWithKeys(context) is null ? NoDiff : null,
        });
        Actions.Registry.Add(new IdeAction(AppActions.DiffJumpToSource, "Jump to Source", "Git", context => DiffWithKeys(context)!.AskForSource())
        {
            WhyNot = context => DiffWithKeys(context) is { } diff ? WhyNotJump(diff) : NoDiff,
        });

        void Add(string id, string title, Action run, Func<string?>? whyNot = null, bool onFile = false, bool remote = false) =>
            Actions.Add(new EditorAction(id, title, () => WhyNotGit(onFile, remote, whyNot) is null, () =>
            {
                if (WhyNotGit(onFile, remote, whyNot) is { } refused)
                {
                    StatusText = refused;
                    return;
                }
                run();
            }));
    }

    /// <summary>Why a Git action cannot run now: no folder in a repository, no file open where it acts on one, a remote
    /// unreachable from a folder not trusted, or its own reason.</summary>
    private string? WhyNotGit(bool onFile, bool remote, Func<string?>? whyNot) =>
        Session is null ? Refusals.NoFolder
        : Vcs.Repository is null ? Vcs.NoRepository
        : onFile && SourcePath is null ? "No file is open"
        : remote ? Vcs.WhyNotRemote
        : whyNot?.Invoke();

    /// <summary>The file whose solved conflict Reopen Conflict acts on: the one chosen in Commit or shown in the editor,
    /// else the only one solved in this merge.</summary>
    private string? SolvedConflictOf(ActionContext context) =>
        (commitView is not null && (context.Focused as Visual)?.FindAncestorOfType<CommitView>(includeSelf: true) == commitView
            && commitView.SelectedChanges is [var selected]
            ? Vcs.SolvedConflicts.FirstOrDefault(path => PathNames.Same(path, selected.Path))
            : null)
        ?? (SourcePath is { } open ? Vcs.SolvedConflicts.FirstOrDefault(path => PathNames.Same(path, open)) : null)
        ?? (Vcs.SolvedConflicts is [var only] ? only : null);

    private string? WhyNotReopenConflict(ActionContext context) =>
        Vcs.SolvedConflicts.Count == 0 ? "No conflict solved in this merge to open again"
        : SolvedConflictOf(context) is null ? "Open the file whose conflict to open again first"
        : null;

    /// <summary>The Git log with the keys, else the Git window's Log.</summary>
    private GitLogView? LogWithKeys(ActionContext context) =>
        (context.Focused as Visual)?.FindAncestorOfType<GitLogView>(includeSelf: true) ?? gitView?.Log;

    /// <summary>The commit at the other end of the chosen commit's line cut short chosen; of several, the one the person
    /// picks.</summary>
    private void GoToOtherEnd(GitLogView log)
    {
        IReadOnlyList<string> ends = log.OtherEnds;
        if (ends.Count == 1)
        {
            log.GoToOtherEnd(ends[0]);
            return;
        }
        OtherEndsPopup popup = new(GitLogView.OtherEndTitle, [.. ends.Select(hash => new OtherEnd(hash, log.Read(hash)))]);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                log.GoToOtherEnd(chosen.Hash);
            }
        });
    }

    private const string NoDiff = "No diff has the keys";

    private static DiffView? DiffWithKeys(ActionContext context) => (context.Focused as Visual)?.FindAncestorOfType<DiffView>(includeSelf: true);

    /// <summary>The merge whose window has the keys, wherever in it they are.</summary>
    private static MergeView? MergeWithKeys(ActionContext context) => context.Focused is Visual focused ? (TopLevel.GetTopLevel(focused) as MergeWindow)?.View : null;

    /// <summary>Stage or Unstage: in a diff that stages, the changes at its carets (Stage's keys turning to Unstage where the
    /// index holds them whole already, as the change's own button turns); in the Commit window, the files chosen there.</summary>
    private void Staging(ActionContext context, bool stage)
    {
        if (DiffWithKeys(context) is { } diff)
        {
            if (diff.StageAtCarets(stage ? null : false) is { } refused)
            {
                StatusText = refused;
            }
            return;
        }
        ObserveGit(StageFilesAsync(CommitView.SelectedChanges, stage && !CommitView.SelectedStaged));
    }

    /// <summary>Why Stage (or Unstage) can't run: no diff that stages nor the Commit window has the keys, or nothing chosen
    /// there can be.</summary>
    private string? WhyNotStaging(ActionContext context, bool stage) =>
        Session is null ? Refusals.NoFolder
        : DiffWithKeys(context) is { } diff ? diff.Stages ? null : "Only a diff of the working tree against the last commit stages its changes"
        : commitView is { } commit && (context.Focused as Visual)?.FindAncestorOfType<CommitView>(includeSelf: true) == commit
            ? commit.WhyNotStage(commit.SelectedChanges, stage)
        : $"No diff or Commit window has the keys to {(stage ? "stage" : "unstage")} what they show";

    private static string? WhyNotJump(DiffView diff) => diff.Source is { } file && File.Exists(file) ? null : $"{Path.GetFileName(diff.Source)} is not on disk";

    // Branches, stashes and resets.

    /// <summary>Why the message history has nothing to offer: no repository, or nothing committed from the Commit window yet.</summary>
    private string? WhyNoCommitMessages() =>
        Session is not { } session ? Refusals.NoFolder
        : Vcs.Repository is not { } repository ? Vcs.NoRepository
        : session.CommitMessages.Of(repository.Root).Count == 0 ? "No message has been committed from the Commit window yet"
        : null;

    /// <summary>Commit and Push from the Commit window: every open file saved, then its commit made and pushed.</summary>
    private async Task CommitAndPushAsync()
    {
        if (SaveAllModified() is { } unsaved)
        {
            StatusText = unsaved;
            return;
        }
        await CommitView.CommitAsync(push: true);
    }

    /// <summary>Continue Rebase, Skip Commit and the Aborts, said in the status line once done.</summary>
    private async Task ContinueRebase() => StatusText = (await Vcs.ContinueRebaseAsync()).Message;

    /// <summary>The question before Skip Commit leaves out a commit that loses work, while it is asked.</summary>
    public ConfirmDialog? SkipQuestion { get; private set; }

    private async Task SkipRebase()
    {
        (string[] solved, string[] edited) = await TakenByAbortOrSkipAsync();
        if (solved.Length + edited.Length > 0)
        {
            string commit = $"{Vcs.Merge.Commit} {Vcs.Merge.Subject}".Trim();
            string header = commit.Length > 0 ? $"Skip commit {commit}?" : "Skip this commit?";
            string lost = solved.Length == 0
                ? $"What you changed in {FewFiles(edited)} goes with it."
                : $"{Plural.Of(solved.Length, "solved conflict")}, in {FewFiles(solved)}, {(solved.Length == 1 ? "goes" : "go")} with it{(edited.Length == 0 ? string.Empty : $", and so does what you changed in {FewFiles(edited)}")}.";
            ConfirmDialog question = new("Skip Commit", $"{header}\n\n{lost} This cannot be undone.", "Skip Commit", lasting: true);
            SkipQuestion = question;
            try
            {
                if (!await question.ShowDialog<bool>(this))
                {
                    return;
                }
            }
            finally
            {
                SkipQuestion = null;
            }
        }
        StatusText = (await Vcs.SkipRebaseAsync()).Message;
    }

    /// <summary>The question before a merge, rebase, cherry-pick or revert is aborted, while it is asked.</summary>
    public ConfirmDialog? AbortQuestion { get; private set; }

    /// <summary>Abort, once the person agrees to what goes with it: the conflicts solved, and what was changed besides that it
    /// takes (<see cref="VcsController.AbortTakesAsync"/>), saved or not.</summary>
    private async Task AbortUnderWayAsync()
    {
        MergeOperation operation = Vcs.Merge.Operation;
        string? root = Vcs.Repository?.Root;
        if (operation.Command() is { } name)
        {
            ConfirmDialog question = new(operation switch
            {
                MergeOperation.Rebase => "Abort Rebase",
                MergeOperation.CherryPick => "Abort Cherry-Pick",
                MergeOperation.Revert => "Abort Revert",
                _ => "Abort Merge",
            }, await AbortLosesAsync(name), "Abort");
            AbortQuestion = question;
            try
            {
                if (!await question.ShowDialog<bool>(this))
                {
                    return;
                }
            }
            finally
            {
                AbortQuestion = null;
            }
            if (Vcs.Merge.Operation != operation || Vcs.Repository?.Root != root)
            {
                StatusText = $"The {name} asked about is no longer under way";
                return;
            }
        }
        StatusText = (await Vcs.AbortAsync()).Message;
    }

    /// <summary>The person's files an abort, and a skip of a rebase's commit, puts back: those whose conflicts are solved, and the others changed.</summary>
    private async Task<(string[] Solved, string[] Edited)> TakenByAbortOrSkipAsync()
    {
        string[] solved = [.. Vcs.SolvedConflicts];
        string[] unsaved = [.. documents.Values.Where(d => d.IsModified).Select(d => d.Path)];
        return (solved, [.. (await Vcs.AbortTakesAsync(unsaved)).Except(solved, PathNames.Comparer)]);
    }

    private async Task<string> AbortLosesAsync(string name)
    {
        (string[] solved, string[] edited) = await TakenByAbortOrSkipAsync();
        string asked = $"Abort the {name}? Its files go back to how they were before it began.";
        if (solved.Length + edited.Length == 0)
        {
            return asked;
        }
        string gone = solved.Length == 0 ? $"What you changed since in {FewFiles(edited)}"
            : $"{Plural.Of(solved.Length, "solved conflict")}, in {FewFiles(solved)}{(edited.Length == 0 ? string.Empty : $", and what you changed since in {FewFiles(edited)}")}";
        return $"{asked}\n\n{gone}, {(solved.Length + edited.Length == 1 ? "is" : "are")} lost. This cannot be undone.";
    }

    private static string FewFiles(string[] paths) => FilesNamed([.. paths.Select(p => Path.GetFileName(p))]);

    /// <summary>VCS Operations: the Git menu's actions that can run where it was asked, in the menu's order with
    /// their keys, in a popup narrowed as words are typed; the one chosen runs there. The popup shown, for
    /// tests.</summary>
    public VcsOperationsPopup? ShowVcsOperations(ActionContext context)
    {
        IdeAction[] offered =
        [
            .. Actions.Registry.All
                .Where(a => a.Id != AppActions.VcsOperations
                    && a.Menus.Any(m => m.Path == "Git" || m.Path.StartsWith("Git/", StringComparison.Ordinal))
                    && a.CanRun(context))
                .OrderBy(a => a.Menus.Where(m => m.Path.StartsWith("Git", StringComparison.Ordinal)).Min(m => (m.Group, m.Order)))
                .ThenBy(a => a.Title, StringComparer.Ordinal),
        ];
        if (offered.Length == 0)
        {
            StatusText = "No VCS operations available here";
            return null;
        }
        VcsOperationsPopup popup = new(offered, id => Actions.Registry.Shortcut(id));
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                RunFromMenu(chosen.Id, context);
            }
        });
        return popup;
    }

    /// <summary>Create New Branch: from the branch chosen in the branches panel where it has the keys, else
    /// from the head, checked out at once.</summary>
    public void ShowNewBranch(ActionContext context)
    {
        if ((context.Focused as Visual)?.FindAncestorOfType<BranchesPanel>(includeSelf: true)?.Selected?.Branch is { } from)
        {
            Ask(ClosingAsking(new NamePopup($"New Branch from {from.Name}", string.Empty,
                async name => (await NewBranchFromAsync(name, from))?.Problem)));
            return;
        }
        Ask(ClosingAsking(new NamePopup("Create New Branch", string.Empty,
            async name => (await NewBranchAtHeadAsync(name))?.Problem)));
    }

    /// <summary>New Branch made at the head, checked out.</summary>
    private async Task<VcsOutcome?> NewBranchAtHeadAsync(string name)
    {
        string trimmed = name.Trim();
        if (await WhyNotNewBranchAsync(trimmed) is { } refused)
        {
            return RefusedChange(refused);
        }
        if (await Vcs.CommitAtAsync("HEAD") is not { } head)
        {
            return RefusedChange("HEAD is not known yet");
        }
        return await NewBranchAtAsync(trimmed, head);
    }

    /// <summary>Commit Message History: the messages committed in the repository, newest first, the one chosen put in the
    /// Commit window's message whole; null, said, where none was committed yet.</summary>
    public MessageHistoryPopup? ShowCommitMessageHistory()
    {
        if (WhyNoCommitMessages() is { } refused)
        {
            StatusText = refused;
            return null;
        }
        MessageHistoryPopup popup = new(Session!.CommitMessages.Of(Vcs.Repository!.Root));
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                ToolDock.Show(ToolWindowIds.Commit);
                CommitView.TakeMessage(chosen);
            }
        });
        return popup;
    }

    private InteractiveRebaseDialog? interactiveRebaseDialog;

    /// <summary>The Interactive Rebase dialog while it is open.</summary>
    public InteractiveRebaseDialog? InteractiveRebaseWindow => interactiveRebaseDialog;

    /// <summary>Interactively Rebase from Here: the commits from <paramref name="from"/> up to HEAD planned in the Interactive
    /// Rebase dialog, and the plan it closes with run, stopping where git stops.</summary>
    public async Task InteractiveRebaseAsync(CommitInfo from)
    {
        VcsController vcs = Vcs;
        RebasePlan? plan;
        RebaseTarget? target;
        string? onto = null;
        using (Actions.Registry.Work.Begin(AppActions.InteractiveRebase, "Reading the commits…", stoppable: false))
        {
            (plan, target, string? why) = await vcs.RebasePlanAsync(from);
            if (plan is null || target is null)
            {
                StatusText = why ?? "No commits to rebase";
                return;
            }
            if (plan.Base is { } upon && vcs.Repository is { } repository)
            {
                onto = $"{GitHashes.Short(upon)} {(await repository.MessageAsync(upon)).Split('\n')[0]}";
            }
        }
        InteractiveRebaseDialog dialog = new(plan, vcs.Branch ?? "Detached HEAD", onto, vcs.ConflictsAheadAsync);
        interactiveRebaseDialog = dialog;
        dialog.Closed += (_, _) => interactiveRebaseDialog = interactiveRebaseDialog == dialog ? null : interactiveRebaseDialog;
        if (await dialog.ShowDialog<RebasePlan?>(this) is { } planned && vcs == Vcs)
        {
            await vcs.InteractiveRebaseAsync(planned, target);
        }
    }

    /// <summary>Branches…: the Git window's branches panel, its search box given the keys.</summary>
    private void ShowAllBranches()
    {
        ToolDock.Show(ToolWindowIds.Git);
        GitWindow.ShowLog();
        GitWindow.Log.Branches?.FocusSearch();
    }

    /// <summary>Unstash Changes: the stashes to pop, apply or drop (once the person agrees), or to look at beside the
    /// working tree.</summary>
    public async Task<UnstashPopup?> ShowUnstashAsync()
    {
        UnstashPopup popup = new(await Vcs.StashesAsync(), async (stash, pop) => (await Vcs.UnstashAsync(stash, pop)).Succeeded,
            async stash => (await Vcs.DropStashAsync(stash)).Succeeded, (title, text, yes) => new ConfirmDialog(title, text, yes).ShowDialog<bool>(this),
            stash => ShowWorkingTreeDiff(WorkingTreeComparison.Of(stash)));
        popup.Done += (_, _) =>
        {
            if (Asking == popup)
            {
                CloseAsking();
            }
        };
        Ask(popup);
        return popup;
    }

    /// <summary>The Git window's Reset Current Branch to Here: a hard reset, which drops changes, only once confirmed.</summary>
    private async Task ResetToAsync((CommitInfo Commit, ResetMode Mode) reset)
    {
        if (reset.Mode == ResetMode.Hard && !await new ConfirmDialog("Reset Current Branch to Here",
            $"Move {Vcs.Branch ?? "HEAD"} to {reset.Commit.Short} and drop every change since, committed or not?", "Reset").ShowDialog<bool>(this))
        {
            return;
        }
        await Vcs.ResetAsync(reset.Commit.Hash, reset.Mode);
    }

    /// <summary>The question before a rollback, while it is asked.</summary>
    public ConfirmDialog? RollbackQuestion { get; private set; }

    /// <summary>Rollback: the files listed, so what goes back is seen before it does, and done once the person agrees.</summary>
    internal async Task RollbackAsync(IReadOnlyList<FileChange> changes)
    {
        if ((changes.Count == 0 ? "No files are chosen to roll back" : Vcs.WhyNotRollback(changes)) is { } refused)
        {
            StatusText = refused;
            return;
        }
        string what = changes.Count == 1 ? changes[0].Name : $"these {changes.Count} files";
        string[] lost = [.. KeptRollback.LostWords(changes)];
        string asked = string.Join(' ', [$"Roll back the changes to {what}?", .. lost]);
        ConfirmDialog question = new("Rollback Changes", asked, "Rollback", detail: CommitView.FileList(changes, Vcs));
        RollbackQuestion = question;
        try
        {
            if (!await question.ShowDialog<bool>(this))
            {
                return;
            }
        }
        finally
        {
            RollbackQuestion = null;
        }
        // Agreed to with an Undo that a file grown too large since would not have.
        if (!lost.SequenceEqual(KeptRollback.LostWords(changes)))
        {
            StatusText = "Nothing was rolled back: the files changed while you were asked";
            return;
        }
        await Vcs.RollbackAsync(changes);
    }

    /// <summary>Files Git's operation takes away that git has nothing of (a rollback's unversioned files), moved to the
    /// Trash: each that stayed, saying why.</summary>
    private static async Task<(IReadOnlyList<string> Left, IReadOnlyList<Trashed> Moved)> TrashForGitAsync(string command, IReadOnlyList<string> paths)
    {
        List<string> left = [];
        List<Trashed> moved = [];
        foreach (string path in paths)
        {
            try
            {
                if (await BackgroundWork.Run(() => Trash.Move(path)) is { } item)
                {
                    moved.Add(item);
                }
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                left.Add($"{Path.GetFileName(path)} could not be moved to the Trash: {refused.Message}");
            }
        }
        return (left, moved);
    }

    /// <summary>A changed file the Commit window asks to delete: to the Trash, once the person agrees.</summary>
    private async Task DeleteAsync(string path)
    {
        if (await new ConfirmDialog("Delete", $"Move {Path.GetFileName(path)} to the Trash?", "Delete").ShowDialog<bool>(this))
        {
            if (await TrashForGitAsync("Delete", [path]) is { Left: [var why, ..] })
            {
                StatusText = why;
            }
            Forget(path);
            await Vcs.RefreshAsync();
        }
    }

    /// <summary>Commit Signing…: how commits are signed, set up in the dialog as git's config has it now, then written to
    /// git's config as chosen.</summary>
    private async Task ShowCommitSigningAsync()
    {
        SigningSetup setup = await Vcs.SigningAsync();
        CommitSigningDialog dialog = new(setup, Vcs.Repository, VcsController.GlobalAllowedSigners);
        await dialog.ShowDialog(this);
        if (dialog.Choice is { } choice)
        {
            await Vcs.SetUpSigningAsync(choice);
        }
    }

    // What git asks.

    /// <summary>The question git asked last while it reached a remote, while the window asks it; null once answered.</summary>
    public GitQuestionDialog? GitQuestion { get; private set; }

    /// <summary>What git asks while it reaches a remote (a login, a key's passphrase), put to the person at once, Stop
    /// taking the question away.</summary>
    private async Task<GitAnswer> AskGitAsync(GitQuestion question, CancellationToken stop)
    {
        UiThread.Check();
        GitQuestionDialog dialog = new(question);
        GitQuestion = dialog;
        IdeErrors.Write($"Git: asks the person for {question.Asks}");
        try
        {
            using CancellationTokenRegistration closing = stop.Register(() => UiThread.Post(() =>
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }
            }));
            await dialog.ShowDialog(this);
            if (dialog.Answer is { Text: not null } answer)
            {
                IdeErrors.Write($"Git: {question.Asks} given");
                return answer;
            }
            string why = stop.IsCancellationRequested ? $"{question.Asks} was not given: the operation was stopped" : $"{question.Asks} was cancelled";
            IdeErrors.Write($"Git: {why}");
            return GitAnswer.No(why);
        }
        finally
        {
            if (GitQuestion == dialog)
            {
                GitQuestion = null;
            }
        }
    }
}
