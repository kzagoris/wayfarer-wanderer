using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.2's Git completeness in Wayfarer's window (Item 1): worktrees made, listed, opened and removed;
/// the Git window's Stashes tab; interactive rebase planned and run; Group By › Directory over a commit's and a branch's
/// files; Update Submodules' refusals; Get from Branch; the commit message history; and a checkout's returning stashes kept
/// across windows.</summary>
[Collection(TrashCollection.Name)]
public sealed class GitCompletenessTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-git-");
    private readonly string trash = TestFolders.Create("wayfarer-trash-");
    private readonly List<string> others = [];

    public GitCompletenessTests()
    {
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Git("config", "commit.gpgsign", "false");
        Write("pom.xml", "<project />\n");
        Write("Main.java", Lines("a", "b", "c"));
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
        WorkspaceTrust.Trust(root);
        Trash.Folder = trash;
    }

    public void Dispose()
    {
        Trash.Folder = null;
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        foreach (string folder in (string[])[root, trash, .. others])
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    /// <summary>New Worktree… of a branch checked out nowhere: the dialog names the folder beside the repository for it and
    /// says what it will do in words and in git's; Create Worktree checks the branch out there, trusted as the repository
    /// is, and opens it in a window of its own. A folder holding files and a branch name taken are refused, saying why.</summary>
    [AvaloniaFact]
    public async Task NewWorktreeChecksABranchOutBesideTheRepositoryAndOpensItApart()
    {
        Git("branch", "feature");
        string beside = Worktrees.Beside(root, "feature");
        others.Add(beside);
        List<string> started = [];
        Func<string, Task<string?>> was = EditorWindow.StartWindow;
        EditorWindow.StartWindow = folder =>
        {
            started.Add(folder);
            return Task.FromResult<string?>(null);
        };
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("Git", MainMenuPlaces.Of(AppActions.NewWorktree)[0].Path);
            BranchInfo feature = (await window.Vcs.BranchTreeAsync()).Branches.Single(b => b.Name == "feature");
            Task making = window.ShowNewWorktreeAsync(feature);
            await Wait.UntilAsync(() => window.WorktreeWindow is not null);
            WorktreeDialog dialog = window.WorktreeWindow!;
            Assert.False(dialog.KindBox.Choice);
            Assert.Equal("feature", dialog.ExistingBox.SelectedItem);
            Assert.Equal(beside, dialog.FolderBox.Text);
            Assert.Equal($"git worktree add ../{Path.GetFileName(beside)} feature", dialog.GitWords);
            Assert.Contains(dialog.WhatItDoes, s => s.StartsWith("Checks feature out in", StringComparison.Ordinal));
            Assert.True(dialog.CreateButton.IsEnabled);

            // A new branch of a name the repository has is refused; a folder that holds files too.
            dialog.KindBox.Choice = true;
            dialog.NameBox.Text = "main";
            await Wait.UntilAsync(() => dialog.Problem.Length > 0);
            Assert.Contains("main is a branch already", dialog.Problem);
            dialog.KindBox.Choice = false;
            dialog.FolderBox.Text = root;
            await Wait.UntilAsync(() => dialog.Problem.Contains("holds files already"));
            Assert.False(dialog.CreateButton.IsEnabled);
            dialog.FolderBox.Text = beside;
            await Wait.UntilAsync(() => dialog.CreateButton.IsEnabled);

            await dialog.StartAsync();
            await making;
            await Wait.UntilAsync(() => started.Count == 1);
            Assert.True(File.Exists(Path.Combine(beside, "Main.java")));
            Assert.Equal("feature", GitIn(beside, "branch", "--show-current").Trim());
            Assert.True(WorkspaceTrust.Trusts(PathNames.Canonical(beside)));
            Assert.Equal([PathNames.Canonical(beside)], started);
        }
        finally
        {
            EditorWindow.StartWindow = was;
            window.Close();
        }
    }

    /// <summary>The branches panel lists the repository's worktrees under Worktrees, this window's marked, a branch checked
    /// out in another worktree saying so and refused its Delete; Open Worktree… offers the other first after this one, and
    /// Ctrl+Enter opens it apart; Remove Worktree… is greyed on the main one and, agreed to, moves the folder to the Trash
    /// and has git forget it, the branch staying.</summary>
    [AvaloniaFact]
    public async Task WorktreesAreListedOpenedApartAndRemovedOnceAgreed()
    {
        string side = PathNames.Canonical(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-side"));
        others.Add(side);
        Git("worktree", "add", "-q", "-b", "side", side);
        List<string> started = [];
        Func<string, Task<string?>> was = EditorWindow.StartWindow;
        EditorWindow.StartWindow = folder =>
        {
            started.Add(folder);
            return Task.FromResult<string?>(null);
        };
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Git);
            BranchesPanel branches = window.GitWindow.Log.Branches!;
            await branches.LoadAsync();
            await Wait.UntilAsync(() => branches.Worktrees.Count == 2);
            Assert.Equal(2, branches.Worktrees.Count);
            BranchNode here = branches.Rows.Single(r => r.Worktree is { IsMain: true });
            BranchNode other = branches.Rows.Single(r => r.Worktree is { IsMain: false });
            Assert.Equal("main, this window", branches.Detail(here));
            Assert.Equal("side", branches.Detail(other));
            BranchNode sideBranch = branches.Rows.Single(r => r.Branch?.Name == "side");
            Assert.Equal($"in worktree {Path.GetFileName(side)}", branches.Detail(sideBranch));
            Assert.DoesNotContain(branches.Menu(sideBranch.Branch!).OfType<MenuItem>(), i => (string?)i.Header == "Delete");

            IReadOnlyList<Control> mainMenu = branches.WorktreeMenu(here.Worktree!);
            Assert.All(mainMenu.OfType<MenuItem>(), i => Assert.False(i.IsEnabled));
            MenuItem remove = branches.WorktreeMenu(other.Worktree!).OfType<MenuItem>().Single(i => (string?)i.Header == "Remove Worktree…");
            Assert.True(remove.IsEnabled);

            WorktreesPopup popup = (await window.ShowWorktreesAsync())!;
            Assert.Equal([true, false], popup.Rows.Select(r => r.Here));
            Assert.Same(popup.Rows[1], popup.Selected);
            popup.QueryBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = Passenger.Editor.Keystroke.Command });
            await Wait.UntilAsync(() => started.Count == 1);
            Assert.Equal([side], started);

            Task removing = window.RemoveWorktreeAsync(other.Worktree!);
            await Wait.UntilAsync(() => window.WorktreeQuestion is not null);
            Assert.Contains("goes to the Trash with it", window.WorktreeQuestion!.Text);
            Assert.Contains("The branch side and its commits stay.", window.WorktreeQuestion.Text);
            window.WorktreeQuestion.Close(true);
            await removing;
            Assert.False(Directory.Exists(side));
            Assert.DoesNotContain(side.Replace('\\', '/'), Git("worktree", "list", "--porcelain").Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("side", Git("branch", "--list", "side"));
        }
        finally
        {
            EditorWindow.StartWindow = was;
            window.Close();
        }
    }

    /// <summary>A bare repository worked in through its linked worktrees is no worktree itself: neither the branches panel
    /// nor Open Worktree… lists it, as it has no files to open.</summary>
    [AvaloniaFact]
    public async Task ABareRepositoryIsNotListedAmongItsWorktrees()
    {
        string bare = TestFolders.Create("wayfarer-bare-");
        others.Add(bare);
        string side = Path.Combine(bare, "side");
        GitIn(bare, "clone", "-q", "--bare", root, "repository.git");
        GitIn(Path.Combine(bare, "repository.git"), "worktree", "add", "-q", "-b", "side", side);
        WorkspaceTrust.Trust(side);
        EditorWindow window = await OpenAsync(side);
        try
        {
            window.ToolDock.Show(ToolWindowIds.Git);
            BranchesPanel branches = window.GitWindow.Log.Branches!;
            await branches.LoadAsync();
            await Wait.UntilAsync(() => branches.Worktrees.Count > 0);
            Assert.Equal([side], branches.Worktrees.Select(w => PathNames.Canonical(w.Folder)));

            WorktreesPopup popup = (await window.ShowWorktreesAsync())!;
            Assert.Equal([side], popup.Rows.Select(r => PathNames.Canonical(r.Worktree.Folder)));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(side));
        }
    }

    /// <summary>A folder not trusted makes no worktree (checking out runs the repository's filters and hooks), and with
    /// no other worktree Open Worktree… has nothing to offer: both said.</summary>
    [AvaloniaFact]
    public async Task UntrustedFolderMakesNoWorktreeAndOpenWorktreeNeedsAnother()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("The repository has no other worktree", window.Actions.Registry.Run(AppActions.Worktrees));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            Assert.Equal(Refusals.Untrusted, window.Vcs.WhyNotNewWorktree);
            await window.ShowNewWorktreeAsync(null);
            Assert.Null(window.WorktreeWindow);
            Assert.Equal(Refusals.Untrusted, window.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The Git window's Stashes tab lists each stash by its message and branch, opens to its files (a new file among
    /// them), says what Pop, Apply and Drop do with the stash chosen in words and in git's; Apply keeps the stash, Drop asks
    /// first, and a stash's file opens beside what it was before the stash.</summary>
    [AvaloniaFact]
    public async Task StashesTabListsStashesTheirFilesAndAppliesPopsAndDrops()
    {
        string main = Write("Main.java", Lines("a", "B", "c"));
        Write("New.java", "class New {}\n");
        Git("stash", "push", "-q", "-u", "-m", "half done");
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { OpenDiffsIn = WayfarerWanderer.App.Shell.Settings.DiffPlace.Window });
            Assert.Contains(GitView.StashesTitle, window.GitWindow.Titles);
            StashesView stashes = window.ShowStashes();
            await stashes.LoadAsync();
            await Wait.UntilAsync(() => stashes.Rows.Count == 1);
            StashNode stash = Assert.Single(stashes.Rows);
            Assert.Equal("half done", stash.Said.Message);
            Assert.Equal("main", stash.Said.Branch);
            Assert.Same(stash.Stash, stashes.Chosen);
            Assert.Equal("git stash pop stash@{0}\ngit stash apply stash@{0}\ngit stash drop stash@{0}", stashes.GitWords);

            await stashes.ChooseAsync(0, "Main.java");
            Assert.Equal(["Main.java", "New.java"], stashes.Rows.Where(r => r.File is not null).Select(r => r.File!.Name).Order());
            Assert.Contains(stashes.WhatItDoes, s => s.Contains("the changes to Main.java and the new file New.java"));
            DiffWindow? diff = await window.ShowStashDiffAsync(stash.Stash, stashes.Rows.First(r => r.File?.Name == "Main.java").File!);
            Assert.NotNull(diff);
            Assert.Equal(Lines("a", "b", "c"), diff.View.Left.Document.Snapshot.ToString());
            Assert.Equal(Lines("a", "B", "c"), diff.View.Right.Document.Snapshot.ToString());
            diff.Close();

            await Wait.UntilAsync(() => stashes.ApplyButton.IsEnabled);
            stashes.ApplyButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => File.Exists(Path.Combine(root, "New.java")) && Read(main) == Lines("a", "B", "c"));
            Assert.Equal(Lines("a", "B", "c"), Read(main));
            Assert.True(File.Exists(Path.Combine(root, "New.java")), window.StatusText);
            Assert.Equal("stash@{0}", Git("stash", "list", "--format=%gd").Trim());

            await Wait.UntilAsync(() => stashes.ApplyButton.IsEnabled);
            await window.Vcs.Idle;
            Task dropping = window.AskDropStashAsync(stash.Stash);
            await Wait.UntilAsync(() => window.DropStashQuestion is not null);
            Assert.Contains("half done", window.DropStashQuestion!.Text);
            window.DropStashQuestion.Close(true);
            await dropping;
            Assert.Equal(string.Empty, Git("stash", "list").Trim());
            await stashes.LoadAsync();
            await Wait.UntilAsync(() => stashes.Rows.Count == 0);
            Assert.Empty(stashes.Rows);
            Assert.Equal("Nothing is stashed", stashes.Placeholder);
        }
        finally
        {
            window.SettingsKept.Update(s => new WayfarerWanderer.App.Shell.Settings.AppSettings());
            window.Close();
        }
    }

    /// <summary>A stash opened while the list is read again stays open with its files, and the file asked for is chosen,
    /// though the list's rows were made anew before its files came.</summary>
    [AvaloniaFact]
    public async Task AStashOpenedAsTheListIsReadAgainKeepsItsFilesAndTheOneChosen()
    {
        Write("Main.java", Lines("a", "B", "c"));
        Write("New.java", "class New {}\n");
        Git("stash", "push", "-q", "-u", "-m", "half done");
        EditorWindow window = await OpenAsync();
        using HeldGit held = new(root, $"{Git("rev-parse", "stash@{0}").Trim()}^1");
        try
        {
            StashesView stashes = window.ShowStashes();
            await Wait.UntilAsync(() => stashes.Rows.Count == 1);
            StashNode before = stashes.Rows[0];
            Task choosing = stashes.ChooseAsync(0, "Main.java");
            await Wait.UntilAsync(() => held.Holds);
            await stashes.LoadAsync();
            Assert.NotSame(before, Assert.Single(stashes.Rows));
            held.LetGo();
            await choosing;
            Assert.Equal([null, "Main.java", "New.java"], stashes.Rows.Select(r => r.File?.Name));
            Assert.Equal("Main.java", Assert.IsType<StashNode>(stashes.List.SelectedItem).File?.Name);
        }
        finally
        {
            held.LetGo();
            window.Close();
        }
    }

    /// <summary>What is opened and closed while the stashes and an open one's files are read again is as the person left it
    /// once they are.</summary>
    [AvaloniaFact]
    public async Task StashesOpenedAndClosedAsTheListIsReadAgainStaySo()
    {
        Write("Main.java", Lines("a", "B", "c"));
        Git("stash", "push", "-q", "-m", "older");
        Write("pom.xml", "<project></project>\n");
        Git("stash", "push", "-q", "-m", "newer");
        EditorWindow window = await OpenAsync();
        HeldGit? held = null;
        try
        {
            StashesView stashes = window.ShowStashes();
            await Wait.UntilAsync(() => stashes.Rows.Count == 2);
            await stashes.ChooseAsync(1, "Main.java");
            Assert.Equal([null, null, "Main.java"], stashes.Rows.Select(r => r.File?.Name));
            held = new HeldGit(root, $"{Git("rev-parse", "stash@{1}").Trim()}^1");
            Task loading = stashes.LoadAsync();
            await Wait.UntilAsync(() => held.Holds);
            stashes.Toggle(stashes.Rows[1]);
            await stashes.ChooseAsync(0, "pom.xml");
            Assert.Equal([null, "pom.xml", null], stashes.Rows.Select(r => r.File?.Name));
            StashNode before = stashes.Rows[0];
            held.LetGo();
            await loading;
            await Wait.UntilAsync(() => !ReferenceEquals(before, stashes.Rows[0]));
            Assert.Equal([null, "pom.xml", null], stashes.Rows.Select(r => r.File?.Name));
            Assert.Equal("pom.xml", Assert.IsType<StashNode>(stashes.List.SelectedItem).File?.Name);
        }
        finally
        {
            held?.Dispose();
            window.Close();
        }
    }

    /// <summary>A stash opened and closed again by the person while an earlier opening of it still reads its files stays closed, and
    /// chosen itself, whether the list was read again in between or not.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AStashClosedAfterAnEarlierOpeningOfItBeganStaysClosed(bool readAgain) => WhileAStashOpensAsync(async (stashes, opening, letGo) =>
    {
        if (readAgain)
        {
            StashNode before = stashes.Rows[1];
            await stashes.LoadAsync();
            Assert.NotSame(before, stashes.Rows[1]);
        }
        stashes.Toggle(stashes.Rows[1]);
        await Wait.UntilAsync(() => stashes.Rows.Count == 3);
        stashes.Toggle(stashes.Rows[1]);
        Assert.Equal(2, stashes.Rows.Count);
        letGo();
        await opening;
        Assert.Equal([null, null], stashes.Rows.Select(r => r.File?.Name));
        Assert.False(stashes.Rows[1].IsExpanded);
        Assert.Same(stashes.Rows[1], stashes.List.SelectedItem);

        // Asked for anew, it opens.
        await stashes.ChooseAsync(1, "Main.java");
        Assert.Equal([null, null, "Main.java"], stashes.Rows.Select(r => r.File?.Name));
        Assert.Equal("Main.java", Assert.IsType<StashNode>(stashes.List.SelectedItem).File?.Name);
    });

    /// <summary>Another stash chosen while one opens stays chosen; the one opening opens all the same.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AStashChosenWhileAnotherOpensStaysChosen(bool readAgain) => WhileAStashOpensAsync(async (stashes, opening, letGo) =>
    {
        stashes.List.SelectedItem = stashes.Rows[0];
        if (readAgain)
        {
            await stashes.LoadAsync();
        }
        letGo();
        await opening;
        Assert.Equal([null, null, "Main.java"], stashes.Rows.Select(r => r.File?.Name));
        Assert.Same(stashes.Rows[0], stashes.List.SelectedItem);
    });

    /// <summary>The same for a stash opened by its row, which is chosen as it is pressed.</summary>
    [AvaloniaFact]
    public Task AStashChosenWhileAnotherOpensByItsRowStaysChosen() => WhileAStashOpensAsync(async (stashes, _, letGo) =>
    {
        Assert.Same(stashes.Rows[1], stashes.List.SelectedItem);
        stashes.List.SelectedItem = stashes.Rows[0];
        letGo();
        await Wait.UntilAsync(() => stashes.Rows.Count == 3);
        Assert.Same(stashes.Rows[0], stashes.List.SelectedItem);
    }, byRow: true);

    /// <summary>A stash dropped while it opens is gone: its files come to no row, and the stash left is chosen and closed.</summary>
    [AvaloniaFact]
    public Task AStashDroppedWhileItOpensLeavesTheOthersAsTheyAre() => WhileAStashOpensAsync(async (stashes, opening, letGo) =>
    {
        Git("stash", "drop", "-q", "stash@{1}");
        await stashes.LoadAsync();
        await Wait.UntilAsync(() => stashes.Rows.Count == 1);
        letGo();
        await opening;
        Assert.Equal("newer", Assert.Single(stashes.Rows).Said.Message);
        Assert.False(stashes.Rows[0].IsExpanded);
        Assert.Same(stashes.Rows[0], stashes.List.SelectedItem);
    });

    /// <summary>Two stashes, the older one's files on their way: asked for with one of them to choose, or by its row pressed.</summary>
    private async Task WhileAStashOpensAsync(Func<StashesView, Task, Action, Task> then, bool byRow = false)
    {
        Write("Main.java", Lines("a", "B", "c"));
        Git("stash", "push", "-q", "-m", "older");
        Write("pom.xml", "<project></project>\n");
        Git("stash", "push", "-q", "-m", "newer");
        EditorWindow window = await OpenAsync();
        using HeldGit held = new(root, $"{Git("rev-parse", "stash@{1}").Trim()}^1");
        try
        {
            StashesView stashes = window.ShowStashes();
            await Wait.UntilAsync(() => stashes.Rows.Count == 2);
            Task opening = Task.CompletedTask;
            if (byRow)
            {
                stashes.Toggle(stashes.Rows[1]);
            }
            else
            {
                opening = stashes.ChooseAsync(1, "Main.java");
            }
            await Wait.UntilAsync(() => held.Holds);
            await then(stashes, opening, held.LetGo);
        }
        finally
        {
            held.LetGo();
            window.Close();
        }
    }

    /// <summary>Holds the first git started in a folder with a word in its command line, its answer unread until let go.</summary>
    private sealed class HeldGit : IDisposable
    {
        private readonly string folder;
        private readonly string word;
        private readonly int window = Environment.CurrentManagedThreadId;
        private readonly TaskCompletionSource go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int holds;

        public HeldGit(string folder, string word)
        {
            (this.folder, this.word) = (folder, word);
            ChildProcesses.Started += OnStarted;
        }

        public bool Holds => Volatile.Read(ref holds) == 1;

        public void LetGo() => go.TrySetResult();

        public void Dispose()
        {
            ChildProcesses.Started -= OnStarted;
            LetGo();
        }

        private void OnStarted(object? sender, ChildStart start)
        {
            // The window's own thread is never held: the test would wait for itself.
            if (Environment.CurrentManagedThreadId != window && PathNames.Same(start.Folder, folder)
                && start.Start?.ArgumentList.Contains(word) == true && Interlocked.Exchange(ref holds, 1) == 0)
            {
                go.Task.Wait(TimeSpan.FromSeconds(30));
            }
        }
    }

    /// <summary>Interactively Rebase from Here plans the commit chosen and those after it, newest first; a squash folds a
    /// commit into the one under it, a drop leaves one out and a message typed rewords one, the preview saying so before
    /// anything runs; Start Rebasing makes that history.</summary>
    [AvaloniaFact]
    public async Task InteractiveRebaseSquashesDropsAndRewordsAsPlanned()
    {
        string firstOfThem = Commit("A.java", "class A {}\n", "add A");
        Commit("B.java", "class B {}\n", "add B");
        Commit("C.java", "class C {}\n", "add C");
        EditorWindow window = await OpenAsync();
        try
        {
            CommitInfo from = (await window.Vcs.CommitAtAsync(firstOfThem))!;
            Task rebasing = window.InteractiveRebaseAsync(from);
            await Wait.UntilAsync(() => window.InteractiveRebaseWindow is not null);
            InteractiveRebaseDialog dialog = window.InteractiveRebaseWindow!;
            Assert.Equal(["add C", "add B", "add A"], dialog.Rows.Select(r => r.Step.Commit.Subject));
            Assert.Equal("first", dialog.History[^1].Subject.Split(' ', 2)[1]);

            dialog.Chosen = dialog.RowOf("add B");
            dialog.Give(RebaseCommand.Squash);
            Assert.Equal(dialog.RowOf("add A").Step.Commit.Short, dialog.RowOf("add B").Into);
            dialog.Chosen = dialog.RowOf("add C");
            dialog.Give(RebaseCommand.Drop);
            Assert.StartsWith("Left out: ", dialog.LeftOut);
            dialog.Chosen = dialog.RowOf("add A");
            dialog.MessageBox.Text = "add A and B";
            await Wait.UntilAsync(() => dialog.History[0].Subject == "add A and B");
            Assert.Equal("add A and B", dialog.History[0].Subject);
            Assert.Contains("1 folded in", dialog.History[0].Tags);
            Assert.True(dialog.StartButton.IsEnabled);

            dialog.Start();
            await rebasing;
            await window.Vcs.Idle;
            Assert.Equal(["add A and B", "first"], Git("log", "--format=%s").Trim().Split('\n'));
            Assert.True(File.Exists(Path.Combine(root, "B.java")));
            Assert.False(File.Exists(Path.Combine(root, "C.java")));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Group By › Directory lists a commit's files, and a branch's beside the working tree, under their folders, a
    /// folder holding one folder alone one row with it; turned off, flat again.</summary>
    [AvaloniaFact]
    public async Task GroupByDirectoryListsCommitAndBranchFilesUnderTheirFolders()
    {
        Git("checkout", "-q", "-b", "feature");
        Write("src/app/One.java", "class One {}\n");
        Write("src/app/Two.java", "class Two {}\n");
        Write("docs/Read.md", "read\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "files");
        Git("checkout", "-q", "main");
        EditorWindow window = await OpenAsync();
        bool was = window.Vcs.GroupsByDirectory;
        try
        {
            window.Vcs.GroupsByDirectory = false;
            BranchInfo feature = (await window.Vcs.BranchTreeAsync()).Branches.Single(b => b.Name == "feature");
            WorkingTreeDiffView files = window.ShowWorkingTreeDiff(WorkingTreeComparison.Of(feature))!;
            await Wait.UntilAsync(() => files.Files.Count == 3);
            Assert.All(files.Rows, r => Assert.NotNull(ChangedFileList.FileOf(r)));

            Assert.Null(window.Actions.Registry.Run(AppActions.GroupByDirectory));
            Assert.True(window.Vcs.GroupsByDirectory);
            await Wait.UntilAsync(() => files.Rows.Any(r => ChangedFileList.FolderOf(r) is not null));
            Assert.Equal(["docs", "Read.md", "src/app", "One.java", "Two.java"],
                files.Rows.Select(r => ChangedFileList.FolderOf(r) ?? ChangedFileList.FileOf(r)!.Name));

            window.GitWindow.ShowLog();
            GitLogView log = window.GitWindow.Log;
            await log.LoadAsync();
            await log.SelectHashAsync(Git("rev-parse", "feature").Trim());
            await Wait.UntilAsync(() => log.Files.Count == 3);
            await Wait.UntilAsync(() => log.FileRows.Count == 5);
            Assert.Equal("docs", ChangedFileList.FolderOf(log.FileRows[0]));

            window.Vcs.GroupsByDirectory = false;
            await Wait.UntilAsync(() => log.FileRows.Count == 3);
        }
        finally
        {
            window.Vcs.GroupsByDirectory = was;
            window.Close();
        }
    }

    /// <summary>Update Submodules is refused with no submodule declared, saying so; with one declared (read from
    /// .gitmodules), only in a folder not trusted.</summary>
    [AvaloniaFact]
    public async Task UpdateSubmodulesIsRefusedWithoutSubmodulesAndInAFolderNotTrusted()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("Git", MainMenuPlaces.Of(AppActions.UpdateSubmodules)[0].Path);
            Assert.Equal("The repository has no submodules", window.Vcs.WhyNotUpdateSubmodules);
            Assert.False((await window.Vcs.UpdateSubmodulesAsync()).Succeeded);
            Write(".gitmodules", "[submodule \"lib\"]\n\tpath = lib\n\turl = ../lib\n");
            await window.Vcs.RefreshAsync();
            Assert.Equal([Path.Combine(root, "lib")], window.Vcs.Submodules.Select(PathNames.Canonical));
            Assert.Null(window.Vcs.WhyNotUpdateSubmodules);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            Assert.Equal(Refusals.Untrusted, window.Vcs.WhyNotUpdateSubmodules);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Get from Branch: once agreed to, a file takes the branch's version whole and one the branch has not goes to
    /// the Trash; given up, nothing is written.</summary>
    [AvaloniaFact]
    public async Task GetFromBranchTakesTheBranchsVersionOnceAgreed()
    {
        Git("checkout", "-q", "-b", "feature");
        Write("Main.java", Lines("feature's"));
        Git("commit", "-q", "-am", "feature's");
        Git("checkout", "-q", "main");
        string main = Path.Combine(root, "Main.java");
        string extra = Write("Extra.java", "class Extra {}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            Task<VcsOutcome> declined = window.GetFromAsync("refs/heads/feature", "feature", [(main, main)]);
            await Wait.UntilAsync(() => window.GetFromQuestion is not null);
            window.GetFromQuestion!.Close(false);
            Assert.False((await declined).Succeeded);
            Assert.Equal(Lines("a", "b", "c"), File.ReadAllText(main));

            Task<VcsOutcome> taking = window.GetFromAsync("refs/heads/feature", "feature", [(main, main), (extra, extra)]);
            await Wait.UntilAsync(() => window.GetFromQuestion is not null);
            Assert.Contains("Extra.java is not in feature and goes to the Trash.", window.GetFromQuestion!.Text);
            window.GetFromQuestion.Close(true);
            VcsOutcome taken = await taking;
            Assert.True(taken.Succeeded, taken.Message);
            Assert.Equal(Lines("feature's"), File.ReadAllText(main));
            Assert.False(File.Exists(extra));
            Assert.True(File.Exists(Path.Combine(trash, "Extra.java")));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A message committed from the Commit window is offered by Commit Message History, newest first, and the one
    /// chosen goes into the message whole; with none yet, the action says so.</summary>
    [AvaloniaFact]
    public async Task CommitMessageHistoryOffersWhatWasCommittedHere()
    {
        Write("Main.java", Lines("a", "b", "c", "d"));
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("No message has been committed from the Commit window yet", window.Actions.Registry.Run(AppActions.CommitMessageHistory));
            window.ToolDock.Show(ToolWindowIds.Commit);
            await Wait.UntilAsync(() => window.CommitView.Chosen.Count == 1);
            window.CommitView.Message = "Add d\n\nThe fourth letter.";
            Assert.True(await window.CommitView.CommitAsync(push: false));
            Assert.Equal(string.Empty, window.CommitView.Message);

            MessageHistoryPopup popup = window.ShowCommitMessageHistory()!;
            Assert.Equal(["Add d\n\nThe fourth letter."], popup.Rows);
            Assert.Equal("2 more lines", MessageHistoryPopup.More(popup.Rows[0]));
            popup.Choose();
            Assert.Equal("Add d\n\nThe fourth letter.", window.CommitView.Message);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>What a folder keeps of its Git is read again by the next window: a checkout's returning stash and the
    /// messages committed, each repository's newest first and once; a returning stash kept is unstashed as its branch is
    /// checked out again.</summary>
    [AvaloniaFact]
    public async Task ReturningStashesAndMessagesAreKeptAcrossWindows()
    {
        string kept = Path.Combine(trash, "git-kept.json");
        KeptFile<GitKept> first = new(kept, () => new GitKept());
        CommitMessages messages = new(first);
        messages.Committed(root, "one\n\n");
        messages.Committed(root, "two");
        messages.Committed(root, "one");
        first.Change(k => k with { Returning = [new ReturningStash(root, "main", "abc")] });
        KeptFile<GitKept> again = new(kept, () => new GitKept());
        Assert.Equal(["one", "two"], new CommitMessages(again).Of(root));
        Assert.Equal([new ReturningStash(root, "main", "abc")], again.Value.Clamped().Returning);

        // A stash a checkout made, kept by an earlier window, is unstashed as main is checked out again.
        Git("branch", "feature");
        Write("Main.java", Lines("a", "b", "mine"));
        Git("stash", "push", "-q", "-m", "On main: Changes left as feature was checked out");
        string stash = Git("rev-parse", "stash@{0}").Trim();
        Git("checkout", "-q", "feature");
        EditorWindow window = await OpenAsync();
        try
        {
            window.Vcs.KeepReturning([(window.Vcs.Repository!.Root, "main", stash)]);
            IReadOnlyList<BranchInfo> all = (await window.Vcs.BranchTreeAsync()).Branches;
            VcsOutcome? outcome = await window.CheckoutAsync(all.Single(b => b.Name == "main"), all);
            Assert.True(outcome?.Succeeded, outcome?.Message);
            Assert.Equal(Lines("a", "b", "mine"), File.ReadAllText(Path.Combine(root, "Main.java")));
            Assert.Empty(window.Vcs.Returning);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A worktree locked while its removal was asked about stays, said; a detached one whose HEAD holds a commit no
    /// branch or tag holds is said to lose it, not to have everything committed.</summary>
    [AvaloniaFact]
    public async Task RemoveWorktreeReadsItAgainAndWarnsOfCommitsOnlyItsHeadHolds()
    {
        string side = PathNames.Canonical(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-loose"));
        others.Add(side);
        Git("worktree", "add", "-q", "--detach", side);
        File.WriteAllText(Path.Combine(side, "Loose.java"), "class Loose {}\n");
        GitIn(side, "add", ".");
        GitIn(side, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-q", "-m", "loose");
        EditorWindow window = await OpenAsync();
        try
        {
            WorktreeInfo loose = (await window.Vcs.WorktreesAsync()).Single(w => !w.IsMain);
            Assert.Equal(1, await window.Vcs.OrphanedByAsync(loose));
            Task removing = window.RemoveWorktreeAsync(loose);
            await Wait.UntilAsync(() => window.WorktreeQuestion is not null);
            Assert.Contains("holds 1 commit no branch or tag holds", window.WorktreeQuestion!.Text);
            Assert.DoesNotContain("Its changes are all committed;", window.WorktreeQuestion.Text);
            Git("worktree", "lock", "--reason", "on a stick", side);
            window.WorktreeQuestion.Close(true);
            await removing;
            Assert.True(Directory.Exists(side));
            Assert.Equal($"{Path.GetFileName(side)} is locked: on a stick", window.StatusText);
            Git("worktree", "unlock", side);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Get from Branch takes nothing from a branch gone since it was chosen, nor for a file outside the repository,
    /// each said.</summary>
    [AvaloniaFact]
    public async Task GetFromBranchRefusesAGoneBranchAndAFileOutsideTheRepository()
    {
        string outside = Path.Combine(trash, "Elsewhere.java");
        File.WriteAllText(outside, "class Elsewhere {}\n");
        string main = Path.Combine(root, "Main.java");
        EditorWindow window = await OpenAsync();
        try
        {
            VcsOutcome gone = await window.GetFromAsync("refs/heads/gone", "gone", [(main, main)]);
            Assert.False(gone.Succeeded);
            Assert.Equal("gone names no commit any more", gone.Message);
            VcsOutcome far = await window.GetFromAsync("refs/heads/main", "main", [(outside, outside)]);
            Assert.False(far.Succeeded);
            Assert.StartsWith("Elsewhere.java is not in the repository", far.Message);
            Assert.Null(window.GetFromQuestion);
            Assert.True(File.Exists(outside));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A rebase planned on main runs nothing once another branch is checked out before Start Rebasing.</summary>
    [AvaloniaFact]
    public async Task InteractiveRebaseRefusesOnceAnotherBranchIsCheckedOut()
    {
        string from = Commit("A.java", "class A {}\n", "add A");
        Commit("B.java", "class B {}\n", "add B");
        EditorWindow window = await OpenAsync();
        try
        {
            Task rebasing = window.InteractiveRebaseAsync((await window.Vcs.CommitAtAsync(from))!);
            await Wait.UntilAsync(() => window.InteractiveRebaseWindow is not null);
            InteractiveRebaseDialog dialog = window.InteractiveRebaseWindow!;
            dialog.Chosen = dialog.RowOf("add B");
            dialog.Give(RebaseCommand.Drop);
            Git("checkout", "-q", "-b", "other");
            dialog.Start();
            await rebasing;
            Assert.Contains("is checked out now, not main", window.StatusText);
            Assert.Equal(["add B", "add A", "first"], Git("log", "--format=%s", "main").Trim().Split('\n'));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Each returning stash added or taken is made over what the folder keeps then, so two windows' stashes both
    /// stay, and taking one leaves the other's.</summary>
    [AvaloniaFact]
    public void ReturningStashChangesAreMadeOverWhatIsKeptNow()
    {
        string kept = Path.Combine(trash, "git-kept.json");
        KeptFile<GitKept> one = new(kept, () => new GitKept());
        KeptFile<GitKept> two = new(kept, () => new GitKept());
        one.Change(k => k with { Returning = new ReturningChange(root, "main", "aaa", Added: true).Over(k.Returning) });
        two.Change(k => k with { Returning = new ReturningChange(root, "feature", "bbb", Added: true).Over(k.Returning) });
        one.Change(k => k with { Returning = new ReturningChange(root, "main", "aaa", Added: false).Over(k.Returning) });
        Assert.Equal([new ReturningStash(root, "feature", "bbb")], new KeptFile<GitKept>(kept, () => new GitKept()).Value.Returning);
        // A newer stash for the same branch takes the older's place.
        List<ReturningStash> replaced = new ReturningChange(root, "feature", "ccc", Added: true).Over([new ReturningStash(root, "feature", "bbb")]);
        Assert.Equal([new ReturningStash(root, "feature", "ccc")], replaced);
    }

    private string Commit(string file, string text, string message)
    {
        Write(file, text);
        Git("add", file);
        Git("commit", "-q", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private async Task<EditorWindow> OpenAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(folder ?? root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        await Wait.UntilAsync(() => window.Vcs.Repository is not null);
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Git(params string[] args) => GitIn(root, args);

    /// <summary>A file's text, or null while git has it away (an unstash writes it anew).</summary>
    private static string? Read(string path) => Wait.TextOf(path);

    private static string GitIn(string folder, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.StandardError.ReadToEnd();
        git.WaitForExit();
        return output;
    }
}
