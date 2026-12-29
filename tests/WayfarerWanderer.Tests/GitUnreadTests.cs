using Avalonia.Headless.XUnit;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Real repositories git cannot read in part (a damaged branch, an object gone, a partial clone whose remote is
/// gone): what git could not say is refused or said, never taken for "not there", so nothing is deleted, committed,
/// pushed or merged by mistake.</summary>
public sealed class GitUnreadTests : IDisposable
{
    private const string First = "one\ntwo\nthree\nfour\nfive\n";
    private const string Both = "ONE\ntwo\nthree\nfour\nFIVE\n";
    private const string CouldNotRead = "Git could not read this: ";

    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-git-unread-"));

    // Git reaches no remote from a folder not trusted.
    public GitUnreadTests() => WorkspaceTrust.Trust(root);

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        TestFolders.Delete(root);
    }

    /// <summary>A clone made with --filter=blob:none has another branch's files only once it fetches them, which it cannot
    /// with its remote gone; and a branch whose own file is damaged has files nobody can list.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetFromBranchLeavesTheFileWhereTheBranchCannotBeRead(bool partialClone)
    {
        string folder = Branched("repository");
        string revision = "feature";
        if (partialClone)
        {
            TestGit.Run(folder, "config", "uploadpack.allowFilter", "true");
            string clone = Path.Combine(root, "clone");
            TestGit.Run(root, "clone", "-q", "--filter=blob:none", new Uri(folder).AbsoluteUri, clone);
            Directory.Move(folder, folder + "-gone");
            (folder, revision) = (clone, "origin/feature");
        }
        else
        {
            TestGit.Damage(folder, "refs/heads/feature");
        }
        string shop = Path.Combine(folder, "Shop.txt");
        await InWindowAsync(folder, async window =>
        {
            VcsOutcome taken = await window.GetFromAsync(revision, revision, [(shop, shop)]);
            Assert.False(taken.Succeeded, taken.Message);
            Assert.True(File.Exists(shop), taken.Message);
            Assert.Equal(First, File.ReadAllText(shop));
        });
    }

    /// <summary>Unstaging as if there were no commit yet would take the file out of the index.</summary>
    [AvaloniaFact]
    public async Task UnstagingWhereTheBranchCannotBeReadLeavesTheIndex()
    {
        string folder = Branched("repository");
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), Both + "six\n");
        TestGit.Run(folder, "add", "Shop.txt");
        await InWindowAsync(folder, async window =>
        {
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            FileChange[] staged = [.. window.Vcs.Changes];
            string index = TestGit.Run(folder, "ls-files", "--stage");
            TestGit.Damage(folder, "refs/heads/main");
            VcsOutcome unstaged = await window.Vcs.StageAsync(staged, stage: false);
            Assert.False(unstaged.Succeeded, unstaged.Message);
            Assert.Equal(index, TestGit.Run(folder, "ls-files", "--stage"));
        });
    }

    /// <summary>The index does not read while a commit of a file staged and one ticked runs: a clean filter, which git runs
    /// as it adds the ticked one, leaves the index half written. Committing on would delete the staged file.</summary>
    [AvaloniaFact]
    public async Task ACommitKeepsAStagedFileWhereTheIndexCannotBeReadAsItRuns()
    {
        string folder = Path.Combine(root, "repository");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), First);
        File.WriteAllText(Path.Combine(folder, "Other.kept"), "old\n");
        File.WriteAllText(Path.Combine(folder, ".gitattributes"), "*.kept filter=kept\n");
        TestGit.Init(folder);
        string git = Path.Combine(folder, ".git");
        File.WriteAllText(Path.Combine(git, "filter.sh"),
            "if [ -n \"$GIT_INDEX_FILE\" ] && [ ! -f .git/index-whole ]; then cp .git/index .git/index-whole; printf junk > .git/index; fi\ncat\n");
        TestGit.Run(folder, "config", "filter.kept.clean", "sh .git/filter.sh");
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), Both);
        TestGit.Run(folder, "add", "Shop.txt");
        File.WriteAllText(Path.Combine(folder, "Other.kept"), "new\n");
        string head = TestGit.Run(folder, "rev-parse", "HEAD");
        // The window commits what is staged where something is, so this is the library's own way: some files by name, one as staged.
        string shop = Path.Combine(folder, "Shop.txt");
        Git repository = (await Git.OpenAsync(folder, TestContext.Current.CancellationToken)).Tree!;
        GitResult made = await repository.CommitAsync([shop, Path.Combine(folder, "Other.kept")], "Both", asStaged: [shop]);
        Assert.True(File.Exists(Path.Combine(git, "index-whole")), $"The index was read whole throughout, so nothing was tried: {made.Message}");
        File.Copy(Path.Combine(git, "index-whole"), Path.Combine(git, "index"), overwrite: true);
        Assert.False(made.Succeeded, made.Message);
        Assert.Equal(head, TestGit.Run(folder, "rev-parse", "HEAD"));
        Assert.Equal(Both, TestGit.Run(folder, "show", ":Shop.txt"));
    }

    /// <summary>A push as if main tracked nothing would make a main on the remote and track that.</summary>
    [AvaloniaFact]
    public async Task APushWhoseUpstreamCannotBeReadPushesNowhere()
    {
        string folder = Branched("repository");
        string origin = Origin(folder, "main:trunk");
        await InWindowAsync(folder, async window =>
        {
            TestGit.Damage(folder, "refs/remotes/origin/trunk");
            VcsOutcome pushed = await window.Vcs.PushAsync(ask: false);
            Assert.False(pushed.Succeeded, pushed.Message);
            Assert.Equal("refs/heads/trunk", TestGit.Run(origin, "for-each-ref", "--format=%(refname)").Trim());
            Assert.Equal("refs/heads/trunk", TestGit.Run(folder, "config", "branch.main.merge").Trim());
        });
    }

    /// <summary>An empty side could be accepted and written: the merge window opens only once each side reads.</summary>
    [AvaloniaFact]
    public async Task AConflictWithASideThatCannotBeReadOpensNoMerge()
    {
        string folder = Branched("repository");
        string shop = Path.Combine(folder, "Shop.txt");
        File.WriteAllText(shop, First.Replace("one", "1", StringComparison.Ordinal));
        TestGit.Run(folder, "commit", "-q", "-a", "-m", "Mine");
        string Blob(string revision) => TestGit.Run(folder, "rev-parse", revision + ":Shop.txt").Trim();
        // As git merge leaves it: each version at its stage, the markers in the file.
        TestGit.Feed(folder, $"0 {new string('0', 40)}\tShop.txt\n100644 {Blob("HEAD~1")} 1\tShop.txt\n100644 {Blob("HEAD")} 2\tShop.txt\n100644 {Blob("feature")} 3\tShop.txt\n",
            "update-index", "--index-info");
        File.WriteAllText(Path.Combine(folder, ".git", "MERGE_HEAD"), TestGit.Run(folder, "rev-parse", "feature"));
        File.WriteAllText(shop, "<<<<<<< HEAD\n1\n=======\nONE\n>>>>>>> feature\ntwo\nthree\nfour\nfive\n");
        string stored = TestGit.ObjectFile(folder, "feature:Shop.txt");
        File.Move(stored, stored + "-aside");
        await InWindowAsync(folder, async window =>
        {
            await Wait.UntilAsync(() => window.Vcs.Conflicts.Count == 1);
            Assert.False(await window.MergeAsync(window.Vcs.Conflicts[0].Path));
            Assert.Contains("could not be read", window.StatusText);

            File.Move(stored + "-aside", stored);
            Task<bool> merging = window.MergeAsync(window.Vcs.Conflicts[0].Path);
            await Wait.UntilAsync(() => window.OwnedWindows.OfType<MergeWindow>().Any());
            window.OwnedWindows.OfType<MergeWindow>().Single().Close();
            Assert.False(await merging);
        });
    }

    /// <summary>The stash's own file damaged just after git wrote it, by the hook git tells of it: going on would leave the
    /// changes in a stash nobody named.</summary>
    [AvaloniaFact]
    public async Task ACheckoutWhoseStashCannotBeFoundAgainStopsAndSaysWhereTheChangesAre()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The hook is a shell script made executable");
        string folder = Branched("repository");
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), First + "mine\n");
        string hook = Path.Combine(folder, ".git", "hooks", "reference-transaction");
        await InWindowAsync(folder, async window =>
        {
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
            File.WriteAllText(hook, "#!/bin/sh\nif [ \"$1\" = committed ] && grep -q refs/stash; then cp .git/refs/stash .git/stash-whole; echo junk > .git/refs/stash; fi\nexit 0\n");
#pragma warning disable CA1416 // Skipped on Windows above.
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
            (VcsOutcome gone, StashInfo? stash) = await window.Vcs.StashedCheckoutAsync("feature", () => window.Vcs.CheckoutAsync("feature"));
            Assert.True(File.Exists(Path.Combine(folder, ".git", "stash-whole")), $"The stash was read whole throughout: {gone.Message}");
            Assert.False(gone.Succeeded, gone.Message);
            Assert.Null(stash);
            Assert.Contains("stash", gone.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("main", TestGit.Run(folder, "branch", "--show-current").Trim());
        });
        File.Delete(hook);
        File.Copy(Path.Combine(folder, ".git", "stash-whole"), Path.Combine(folder, ".git", "refs", "stash"), overwrite: true);
        TestGit.Run(folder, "stash", "pop", "-q");
        Assert.Equal(First + "mine\n", File.ReadAllText(Path.Combine(folder, "Shop.txt")));
    }

    /// <summary>The repository's config half written as Commit and Push is pressed: nothing is committed, and what was
    /// written stays in the box.</summary>
    [AvaloniaFact]
    public async Task ACommitAndPushThatCannotListTheRemotesCommitsNothing()
    {
        string folder = Branched("repository");
        TestGit.Run(folder, "remote", "add", "origin", Path.Combine(root, "origin.git"));
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), Both);
        await InWindowAsync(folder, async window =>
        {
            CommitView commit = window.CommitView;
            await Wait.UntilAsync(() => commit.Chosen.Count == 1);
            commit.Message = "Both";
            string head = TestGit.Run(folder, "rev-parse", "HEAD");
            string config = Path.Combine(folder, ".git", "config");
            string whole = File.ReadAllText(config);
            File.WriteAllText(config, whole + "[remote\n");
            bool made = await commit.CommitAsync(push: true);
            File.WriteAllText(config, whole);
            Assert.False(made, window.StatusText);
            Assert.Equal(head, TestGit.Run(folder, "rev-parse", "HEAD"));
            Assert.Equal("Both", commit.Message);
            Assert.True(await commit.CommitAsync(push: false), window.StatusText);
        });
    }

    /// <summary>Before its first commit a branch lacks all its upstream has, which is known: nothing there is a read that failed.</summary>
    [AvaloniaFact]
    public async Task ACloneOfAnEmptyRepositoryTakesTheFirstCommitsAsAnUpdate()
    {
        string origin = Path.Combine(root, "origin.git");
        string clone = Path.Combine(root, "clone");
        TestGit.Run(root, "init", "-q", "--bare", "-b", "main", origin);
        TestGit.Run(root, "clone", "-q", origin, clone);
        TestGit.Author(clone);
        TestGit.Run(Branched("source"), "push", "-q", new Uri(origin).AbsoluteUri, "main");
        TestGit.Run(clone, "fetch", "-q");
        await InWindowAsync(clone, async window =>
        {
            VcsOutcome updated = await window.Vcs.UpdateAsync();
            Assert.True(updated.Succeeded, updated.Message);
            Assert.Equal(First, File.ReadAllText(Path.Combine(clone, "Shop.txt")));
        });
    }

    /// <summary>The Stashes tab and an agent's list, with the stash's file damaged, say so in place of "no stashes".</summary>
    [AvaloniaFact]
    public async Task TheStashesSayTheyCouldNotBeRead()
    {
        string folder = Branched("repository");
        File.WriteAllText(Path.Combine(folder, "Shop.txt"), Both);
        TestGit.Run(folder, "stash", "-q");
        TestGit.Damage(folder, "refs/stash");
        await InWindowAsync(folder, async window =>
        {
            StashesView stashes = window.ShowStashes();
            await stashes.LoadAsync();
            Assert.StartsWith(CouldNotRead, stashes.Placeholder);
            WayfarerTools agent = new(window);
            await Assert.ThrowsAnyAsync<Exception>(() => agent.VcsStash());
        });
    }

    /// <summary>A file whose older versions a partial clone could not fetch is not said to be untracked.</summary>
    [AvaloniaFact]
    public async Task AnnotateSaysTheOlderVersionsCouldNotBeRead()
    {
        string source = Branched("source");
        File.WriteAllText(Path.Combine(source, "Shop.txt"), Both);
        TestGit.Run(source, "commit", "-q", "-a", "-m", "Later");
        TestGit.Run(source, "config", "uploadpack.allowFilter", "true");
        string clone = Path.Combine(root, "clone");
        TestGit.Run(root, "clone", "-q", "--filter=blob:none", new Uri(source).AbsoluteUri, clone);
        Directory.Move(source, source + "-gone");
        await InWindowAsync(clone, async window =>
        {
            window.OpenSource(Path.Combine(clone, "Shop.txt"));
            OpenDocument document = window.ShownDocument!;
            await window.Vcs.AnnotateAsync(document);
            Assert.Equal("The file's text is not on this computer yet, and the repository it is fetched from could not be reached", window.StatusText);
            Assert.False(window.Vcs.IsAnnotated(document));
        });
    }

    /// <summary>A branch's last commit gone, which git exits 128 for: the log says so in place of "no commits yet".</summary>
    [AvaloniaFact]
    public async Task TheLogSaysItCouldNotBeRead()
    {
        string folder = Branched("repository");
        File.Delete(TestGit.ObjectFile(folder, "feature"));
        await InWindowAsync(folder, async window =>
        {
            GitLogView log = new(window.Vcs);
            await log.LoadAsync();
            Assert.Empty(log.Rows);
            Assert.StartsWith(CouldNotRead, log.Placeholder);
            log.Close();
        });
    }

    /// <summary>A repository whose feature branch has Shop.txt otherwise than main, which is checked out.</summary>
    private string Branched(string name)
    {
        string folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        string shop = Path.Combine(folder, "Shop.txt");
        File.WriteAllText(shop, First);
        TestGit.Init(folder);
        TestGit.Run(folder, "switch", "-q", "-c", "feature");
        File.WriteAllText(shop, Both);
        TestGit.Run(folder, "commit", "-q", "-a", "-m", "Both");
        TestGit.Run(folder, "switch", "-q", "main");
        return folder;
    }

    private string Origin(string folder, string pushed)
    {
        string origin = Path.Combine(root, "origin.git");
        TestGit.Run(root, "init", "-q", "--bare", "-b", "main", origin);
        TestGit.Run(folder, "remote", "add", "origin", origin);
        TestGit.Run(folder, "push", "-q", "-u", "origin", pushed);
        return origin;
    }

    private static async Task InWindowAsync(string folder, Func<EditorWindow, Task> check)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.Width, window.Height) = (1000, 700);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            await check(window);
        }
        finally
        {
            window.Close();
        }
    }
}
