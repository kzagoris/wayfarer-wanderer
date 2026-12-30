using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>The local branches whose upstream is gone from the remote, as last fetched: marked where branches are listed,
/// deleted from one list and brought back by one Undo; never the one checked out, nor silently one with commits of its own,
/// nor any that git merely could not read.</summary>
public sealed class GoneBranchesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-gone-");
    private readonly string folder;
    private readonly string origin;

    public GoneBranchesTests()
    {
        folder = PathNames.Canonical(Path.Combine(root, "work"));
        origin = Path.Combine(root, "origin.git");
        Directory.CreateDirectory(folder);
        TestGit.Run(root, "init", "-q", "--bare", "-b", "main", origin);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a\n");
        TestGit.Init(folder);
        Git("branch", "-M", "main");
        Git("remote", "add", "origin", origin);
        Git("push", "-q", "-u", "origin", "main");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    /// <summary>done merged, elsewhere in another worktree, squashed and twin holding the same commit of their own: all four gone
    /// from the remote; kept there still.</summary>
    private void Gone()
    {
        Git("branch", "done", "main");
        Git("branch", "elsewhere", "main");
        Git("branch", "kept", "main");
        Git("branch", "untracked", "main");
        Git("switch", "-q", "-c", "squashed", "main");
        Commit("Squashed");
        Git("branch", "twin");
        Git("switch", "-q", "main");
        string[] gone = ["done", "elsewhere", "squashed", "twin"];
        Git(["push", "-q", "-u", "origin", "kept", .. gone]);
        Git("worktree", "add", "-q", Path.Combine(root, "tree"), "elsewhere");
        foreach (string branch in gone)
        {
            TestGit.Run(origin, "branch", "-q", "-D", branch);
        }
        Git("fetch", "-q", "--prune");
    }

    [AvaloniaFact]
    public async Task GoneBranchesAreMarkedAndThoseCheckedInAListGoAsOneUndo()
    {
        Gone();
        await InWindowAsync(async window =>
        {
            window.ToolDock.Show(ToolWindowIds.Git);
            BranchesPanel panel = window.GitWindow.Log.Branches!;
            await panel.LoadAsync();
            await Wait.UntilAsync(() => panel.Branches.Count > 0);
            Assert.Equal(["done", "elsewhere", "squashed", "twin"], panel.Branches.Where(b => b.UpstreamGone).Select(b => b.Name).Order(StringComparer.Ordinal));
            await Wait.UntilAsync(() => Tagged(panel).SequenceEqual(["done", "elsewhere", "squashed", "twin"]), "the tags", () => string.Join(", ", Tagged(panel)));

            string[] before = Locals();
            string squashed = Git("rev-parse", "squashed").Trim();
            GoneBranchesDialog dialog = await ListedAsync(window);
            Assert.Equal([("done", true), ("squashed", false), ("twin", false)], dialog.Choices.Select(c => (c.Name, c.IsChosen)));
            Assert.Equal(["origin/done", "origin/squashed, has commits of its own", "origin/twin, has commits of its own"], dialog.Choices.Select(c => c.Detail));
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "elsewhere is checked out, so it is left out.");
            dialog.Close(null);
            await Wait.UntilAsync(() => window.GoneBranchesWindow is null);
            Assert.Equal(before, Locals());

            dialog = await ListedAsync(window);
            dialog.Choices[0].IsChosen = false;
            Assert.False(dialog.DeleteButton.IsEnabled);
            dialog.Choices[0].IsChosen = dialog.Choices[1].IsChosen = true;
            await DeleteAsync(window, dialog);
            Assert.Equal(before.Except(["done", "squashed"]), Locals());
            Assert.Equal("Deleted 2 branches", window.StatusText);

            CommandHistory.Command command = window.Commands.LatestOwn(redo: false)!;
            Assert.Equal("Delete 2 Branches", command.Name);
            Assert.Null(await PutAsync(window, redo: false));
            Assert.Equal(before, Locals());
            Assert.Equal((squashed, "refs/heads/squashed", "origin"), (Git("rev-parse", "squashed").Trim(), Git("config", "branch.squashed.merge").Trim(), Git("config", "branch.squashed.remote").Trim()));
            Assert.Null(await PutAsync(window, redo: true));
            Assert.Equal(before.Except(["done", "squashed"]), Locals());
            Assert.Null(await PutAsync(window, redo: false));
            Assert.Equal(before, Locals());
        });
    }

    /// <summary>A branch committed on since the list was read stays, saying so; with none left to offer, the action says it.</summary>
    [AvaloniaFact]
    public async Task ABranchThatMovedSinceTheListWasReadStays()
    {
        Git("branch", "done", "main");
        Git("push", "-q", "-u", "origin", "done");
        TestGit.Run(origin, "branch", "-q", "-D", "done");
        Git("fetch", "-q", "--prune");
        await InWindowAsync(async window =>
        {
            GoneBranchesDialog dialog = await ListedAsync(window);
            Commit("Later");
            Git("update-ref", "refs/heads/done", "HEAD");
            await DeleteAsync(window, dialog);
            Assert.Contains("done", Locals());
            Assert.Equal("done names another commit than when the branches were read, so it was not deleted", window.StatusText);
            Assert.Null(window.Commands.LatestOwn(redo: false));

            Git("branch", "-D", "done");
            await window.ShowGoneBranchesAsync();
            Assert.Null(window.GoneBranchesWindow);
            Assert.Equal("No local branch tracks one that is gone from its remote, as last fetched", window.StatusText);
        });
    }

    /// <summary>Delete of a branch asks where it has commits of its own, and not where another has them; Undo brings it back,
    /// and says why not where one of its name was made since.</summary>
    [AvaloniaFact]
    public async Task DeletingABranchAsksOnlyWhereItsCommitsWouldBeLost()
    {
        Git("branch", "done", "main");
        Git("switch", "-q", "-c", "own");
        Commit("Own");
        Git("switch", "-q", "main");
        await InWindowAsync(async window =>
        {
            window.ToolDock.Show(ToolWindowIds.Git);
            BranchesPanel panel = window.GitWindow.Log.Branches!;
            await panel.LoadAsync();
            await Wait.UntilAsync(() => panel.Branches.Count > 0);
            Choose(panel, "own", "Delete");
            await Wait.UntilAsync(() => window.BranchQuestion is { IsVisible: true });
            Assert.StartsWith("Delete own? It has commits of its own, on no other branch, remote or tag.", window.BranchQuestion!.Text);
            window.BranchQuestion.Close(false);
            await Wait.UntilAsync(() => window.BranchQuestion is null);
            Assert.Contains("own", Locals());

            Choose(panel, "done", "Delete");
            await Wait.UntilAsync(() => !Locals().Contains("done") && !window.Vcs.IsBusy && window.Commands.LatestOwn(redo: false) is not null);
            Assert.Null(window.BranchQuestion);
            Git("branch", "done", "own");
            Assert.Equal("done could not be put back: a branch done is there again", await PutAsync(window, redo: false));
            Assert.Equal(Git("rev-parse", "own"), Git("rev-parse", "done"));
            Git("branch", "-D", "done");
            Assert.Null(await PutAsync(window, redo: false));
            Assert.Equal(Git("rev-parse", "main"), Git("rev-parse", "done"));
        });
    }

    /// <summary>Nothing is called gone that is not known to be: a branch with no upstream, one of a remote never fetched, any
    /// while a ref of the remote's could not be read, and any read without the remotes' branches.</summary>
    [Fact]
    public async Task ABranchIsGoneOnlyWhereGitReadEveryRef()
    {
        Gone();
        Git("remote", "add", "never", origin);
        Git("branch", "unfetched", "main");
        Git("config", "branch.unfetched.remote", "never");
        Git("config", "branch.unfetched.merge", "refs/heads/unfetched");
        Git git = await OpenAsync();
        Assert.Equal(["done", "elsewhere", "squashed", "twin"], await GoneAsync(git));
        Assert.Equal(["done", "elsewhere", "squashed", "twin"], (await git.RecentBranchesAsync()).Branches.Where(b => b.UpstreamGone).Select(b => b.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(await git.LocalBranchesAsync(), b => b.UpstreamGone);

        // kept's own is there, but git can't read it and leaves it out with a warning.
        TestGit.Damage(folder, "refs/remotes/origin/kept");
        Assert.Empty(await GoneAsync(git));
    }

    /// <summary>A branch's settings are its own alone: v1's delete keeps none of v1.2's, whose name begins with it.</summary>
    [Fact]
    public async Task ADeletedBranchComesBackWithItsOwnSettingsAlone()
    {
        foreach (string branch in (string[])["v1", "v1.2"])
        {
            Git("branch", branch, "main");
            Git("push", "-q", "-u", "origin", branch);
        }
        Git git = await OpenAsync();
        string before = Git("config", "--local", "--get-regexp", "^branch\\.");
        (GitResult result, DeletedBranch? was) = await git.DeleteBranchAsync("v1", Git("rev-parse", "v1").Trim());
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(["branch.v1.remote", "branch.v1.merge"], was!.Config.Select(c => c.Key));
        Assert.True((await git.RestoreBranchAsync(was)).Succeeded);
        Assert.Equal(before.Split('\n').Order(StringComparer.Ordinal), Git("config", "--local", "--get-regexp", "^branch\\.").Split('\n').Order(StringComparer.Ordinal));
        // There already, as it was: nothing to do.
        Assert.True((await git.RestoreBranchAsync(was)).Succeeded);
    }

    /// <summary>Git that cannot say which commits a branch alone has is no answer that it has none.</summary>
    [Fact]
    public async Task CommitsGitCannotReadAreNotTakenForNone()
    {
        Git("switch", "-q", "-c", "own");
        Commit("First");
        Commit("Second");
        Git("switch", "-q", "main");
        Git git = await OpenAsync();
        BranchInfo own = (await git.LocalBranchesAsync()).Single(b => b.Name == "own");
        Assert.Equal(["refs/heads/own"], await git.WithOwnCommitsAsync([own], TestContext.Current.CancellationToken));
        File.Delete(TestGit.ObjectFile(folder, "own~1"));
        await Assert.ThrowsAsync<GitUnreadException>(() => git.WithOwnCommitsAsync([own], TestContext.Current.CancellationToken));
    }

    private static async Task<IEnumerable<string>> GoneAsync(Git git) =>
        [.. (await git.BranchTreeAsync()).Branches.Where(b => b.UpstreamGone).Select(b => b.Name).Order(StringComparer.Ordinal)];

    /// <summary>The names of the rows shown with a gone tag.</summary>
    private static string[] Tagged(BranchesPanel panel) =>
    [
        .. panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == "gone" && t.IsEffectivelyVisible)
            .Select(t => t.GetVisualAncestors().OfType<ShrinkingRow>().First()).Select(r => ((BranchNode)r.DataContext!).Title).Order(StringComparer.Ordinal),
    ];

    private static void Choose(BranchesPanel panel, string branch, string item) =>
        panel.Menu(panel.Branches.Single(b => b.Name == branch)).OfType<MenuItem>().Single(i => (string?)i.Header == item)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

    private static async Task<GoneBranchesDialog> ListedAsync(EditorWindow window)
    {
        Assert.Null(window.Actions.Registry.Run(A.DeleteGoneBranches, window.Actions.Registry.Context()));
        await Wait.UntilAsync(() => window.GoneBranchesWindow is { IsVisible: true }, "the list of gone branches", () => window.StatusText ?? string.Empty);
        return window.GoneBranchesWindow!;
    }

    private static async Task DeleteAsync(EditorWindow window, GoneBranchesDialog dialog)
    {
        window.StatusText = string.Empty;
        dialog.DeleteButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Wait.UntilAsync(() => window.GoneBranchesWindow is null && !window.Vcs.IsBusy && window.StatusText is { Length: > 0 });
    }

    private static Task<string?> PutAsync(EditorWindow window, bool redo) =>
        window.Commands.PutAsync(window.Commands.LatestOwn(redo)!, redo, (_, _) => Task.FromResult<string?>(null), (_, _) => Task.FromResult<string?>(null));

    private async Task InWindowAsync(Func<EditorWindow, Task> act)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
            await Wait.UntilAsync(() => window.Vcs.Repository is not null && !window.Vcs.IsBusy);
            await act(window);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<Git> OpenAsync() => (await Passenger.Vcs.Git.OpenAsync(folder, TestContext.Current.CancellationToken)).Tree!;

    private string[] Locals() => Git("for-each-ref", "--format=%(refname:short)", "refs/heads").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private void Commit(string subject)
    {
        File.WriteAllText(Path.Combine(folder, $"{subject}.txt"), subject);
        Git("add", ".");
        Git("commit", "-q", "-m", subject);
    }

    private string Git(params string[] args) => TestGit.Run(folder, args);
}
