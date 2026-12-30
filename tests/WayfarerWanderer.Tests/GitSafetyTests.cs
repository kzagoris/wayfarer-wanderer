using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Git's questions that say what goes, and the way back: Undo of a Rollback (files, index, modes, new files out of
/// the Trash), Abort Merge naming what it loses and taking where a solved file was edited since, Amend's warning of a
/// commit already pushed, and a push refused as the remote is ahead offering the update.</summary>
[Collection(TrashCollection.Name)]
public sealed class GitSafetyTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-git-safety-"));
    private readonly string folder;

    public GitSafetyTests()
    {
        folder = Path.Combine(root, "repository");
        Directory.CreateDirectory(folder);
        Trash.Folder = Path.Combine(root, "trash");
        Directory.CreateDirectory(Trash.Folder);
        // Git reaches no remote from a folder not trusted.
        WorkspaceTrust.Trust(root);
        Write("Main.txt", "a\nb\nc\n");
        Write("Gone.txt", "gone\n");
        Write("Old.txt", "moved\nalong\nwhole\n");
        Write("run.sh", "#!/bin/sh\n");
        TestGit.Init(folder);
    }

    public void Dispose()
    {
        Trash.Folder = null;
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        TestFolders.Delete(root);
    }

    /// <summary>Every kind of change at once: edited (part of it staged), deleted, moved, added, its mode changed, and new. The
    /// question says Undo brings it back, Undo does, the index too, Redo rolls back again, and Undo once more.</summary>
    [AvaloniaFact]
    public async Task UndoBringsBackWhatARollbackTook()
    {
        Write("Main.txt", "a\nB\nc\n");
        Git("add", "Main.txt");
        string main = Write("Main.txt", "a\nB\nC\n");
        File.Delete(At("Gone.txt"));
        Git("mv", "Old.txt", "New.txt");
        Write("Added.txt", "added\n");
        Git("add", "Added.txt");
        Write("Fresh.txt", "fresh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(At("run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        string status = Git("status", "--porcelain");
        string index = Git("ls-files", "--stage");
        await InWindowAsync(async window =>
        {
            window.OpenSource(main);
            await RollbackAllAsync(window, "Undo brings it all back.");
            Assert.Equal("?? Added.txt", Git("status", "--porcelain").Trim());
            Assert.Equal("a\nb\nc\n", window.ShownDocument!.Text.Snapshot.ToString());

            CommandHistory.Command command = window.Commands.LatestOwn(redo: false)!;
            Assert.Same(command, window.Commands.Reaching(window.ShownDocument!, redo: false));
            await PutAsync(window, redo: false);
            Assert.Equal(status, Git("status", "--porcelain"));
            Assert.Equal(index, Git("ls-files", "--stage"));
            Assert.Equal("a\nB\nC\n", File.ReadAllText(main));
            Assert.Equal("a\nB\nC\n", window.ShownDocument!.Text.Snapshot.ToString());
            Assert.Equal("fresh\n", File.ReadAllText(At("Fresh.txt")));

            await PutAsync(window, redo: true);
            Assert.Equal("?? Added.txt", Git("status", "--porcelain").Trim());
            await PutAsync(window, redo: false);
            Assert.Equal(status, Git("status", "--porcelain"));
        });
    }

    /// <summary>A file changed since the rollback, or one with changes not saved, is never written over: Undo refuses whole.</summary>
    [AvaloniaFact]
    public async Task UndoOfARollbackIsRefusedOverAFileChangedSince()
    {
        string main = Write("Main.txt", "a\nB\nc\n");
        File.Delete(At("Gone.txt"));
        await InWindowAsync(async window =>
        {
            await RollbackAllAsync(window, "Undo brings it all back.");
            window.OpenSource(main);
            window.ShownDocument!.Text.Edit([new TextEdit(0, 0, "typed ")], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.Contains("not saved", await PutAsync(window, redo: false, done: false));
            Assert.Equal("a\nb\nc\n", File.ReadAllText(main));

            File.WriteAllText(At("Gone.txt"), "elsewhere\n");
            window.ShownDocument!.Text.Undo();
            Assert.Contains("Gone.txt changed since", await PutAsync(window, redo: false, done: false));
            Assert.Equal("a\nb\nc\n", File.ReadAllText(main));
            Assert.Equal("elsewhere\n", File.ReadAllText(At("Gone.txt")));
        });
    }

    /// <summary>A new file edited once Undo brought it back is newer than what the rollback took: Redo leaves it.</summary>
    [AvaloniaFact]
    public async Task RedoOfARollbackLeavesANewFileEditedSince()
    {
        string fresh = Write("Fresh.txt", "fresh\n");
        await InWindowAsync(async window =>
        {
            await RollbackAllAsync(window, "Undo brings it all back.");
            Assert.False(File.Exists(fresh));
            await PutAsync(window, redo: false);
            File.WriteAllText(fresh, "fresh, and more\n");
            Assert.Contains("Fresh.txt changed since", await PutAsync(window, redo: true, done: false));
            Assert.Equal("fresh, and more\n", File.ReadAllText(fresh));
        });
    }

    /// <summary>A moved link's folder goes with it as it is rolled back: Undo makes both again.</summary>
    [AvaloniaFact]
    public async Task UndoOfARollbackMakesALinkAndItsFolderAgain()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need a right there");
        File.CreateSymbolicLink(At("link"), "Main.txt");
        Git("add", "link");
        Git("commit", "-q", "-m", "Link");
        Directory.CreateDirectory(At("sub"));
        Git("mv", "link", "sub/link");
        await InWindowAsync(async window =>
        {
            await RollbackAllAsync(window, "Undo brings it all back.");
            Assert.False(Directory.Exists(At("sub")));
            await PutAsync(window, redo: false);
            Assert.Equal("Main.txt", new FileInfo(At("sub/link")).LinkTarget);
            Assert.Null(new FileInfo(At("link")).LinkTarget);
        });
    }

    /// <summary>A folder over a file made a link since: what Undo writes would land outside the repository.</summary>
    [AvaloniaFact]
    public async Task UndoOfARollbackWritesThroughNoLink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need a right there");
        Write("sub/Deep.txt", "deep\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "Deep");
        Write("sub/Deep.txt", "deeper\n");
        await InWindowAsync(async window =>
        {
            await RollbackAllAsync(window, "Undo brings it all back.");
            string outside = Path.Combine(root, "outside");
            Directory.Move(At("sub"), outside);
            Directory.CreateSymbolicLink(At("sub"), outside);
            Assert.Contains("behind a link", await PutAsync(window, redo: false, done: false));
            Assert.Equal("deep\n", File.ReadAllText(Path.Combine(outside, "Deep.txt")));
        });
    }

    /// <summary>The solved conflict edited since, for which git refuses its abort: the question names it, and the abort takes.</summary>
    [AvaloniaFact]
    public async Task AbortMergeSaysWhatGoesAndTakesWithASolvedFileEditedSince()
    {
        string main = Conflicted();
        await InWindowAsync(async window =>
        {
            await Wait.UntilAsync(() => window.Vcs.Conflicts.Count == 1);
            File.WriteAllText(main, "a\nboth\nc\n");
            Git("add", "Main.txt");
            File.WriteAllText(main, "a\nboth, better\nc\n");
            await window.Vcs.RefreshAsync();
            await Wait.UntilAsync(() => window.Vcs.SolvedConflicts.Count == 1);

            ConfirmDialog question = await AbortAsync(window);
            string said = Said(question);
            Assert.Contains("1 solved conflict, in Main.txt, is lost. This cannot be undone.", said);
            question.Close(false);
            await Wait.UntilAsync(() => window.AbortQuestion is null);
            Assert.Equal("a\nboth, better\nc\n", File.ReadAllText(main));

            question = await AbortAsync(window);
            question.Close(true);
            await Wait.UntilAsync(() => window.Vcs.Merge.Operation is MergeOperation.None);
            Assert.Equal("a\nmine\nc\n", File.ReadAllText(main));
            Assert.Equal(string.Empty, Git("status", "--porcelain"));
        });
    }

    /// <summary>Amend of a commit a remote has warns of the force push it means; of one it lacks, nothing.</summary>
    [AvaloniaFact]
    public async Task AmendWarnsOfACommitAlreadyPushed()
    {
        Origin();
        await InWindowAsync(async window =>
        {
            window.CommitView.Amend = true;
            await Wait.UntilAsync(() => window.CommitView.AmendsPushed is not null);
            Assert.Equal("Already on origin/main: changing it means a force push", window.CommitView.AmendsPushed);
            Write("Main.txt", "a\nb\nc\nd\n");
            Git("commit", "-q", "-am", "Not pushed");
            await window.Vcs.RefreshAsync();
            await Wait.UntilAsync(() => window.CommitView.AmendsPushed is null);
            window.CommitView.Amend = false;
        });
    }

    /// <summary>Somebody pushed since the last fetch: the push says the remote has a commit more and sends nothing, the Push
    /// dialog lists it and offers Update and Push, which brings it in and pushes both.</summary>
    [AvaloniaFact]
    public async Task APushTheRemoteIsAheadOfOffersTheUpdate()
    {
        string origin = Origin();
        PushElsewhere(origin);
        Write("Main.txt", "a\nb\nc\nmine\n");
        Git("commit", "-q", "-am", "Mine");
        await InWindowAsync(async window =>
        {
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog first = window.PushWindow!;
            Assert.Equal("Push", first.PushButton.Content);
            await first.StartAsync();
            await Wait.UntilAsync(() => window.PushWindow is { } again && again != first);
            Assert.Equal("origin/main has 1 commit you don't have: update first", window.StatusText);
            PushDialog dialog = window.PushWindow!;
            Assert.Equal(["Theirs"], dialog.Replaces.Select(c => c.Subject));
            Assert.Equal("Update and Push", dialog.PushButton.Content);
            Assert.True(dialog.PushButton.IsDefault);
            await dialog.StartAsync();
            await showing;
            Assert.Equal(Git("rev-parse", "HEAD"), TestGit.Run(origin, "rev-parse", "main"));
            Assert.Contains("Theirs", Git("log", "--format=%s"));
        });
    }

    /// <summary>What the remote's branch has does not read: neither Push nor Force Push goes there on a guess.</summary>
    [AvaloniaFact]
    public async Task APushWhereWhatIsThereCannotBeReadIsNotOffered()
    {
        Origin();
        await InWindowAsync(async window =>
        {
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            Assert.True(dialog.PushButton.IsEnabled);
            TestGit.Damage(folder, "refs/remotes/origin/other");
            dialog.BranchBox.Text = "other";
            await dialog.StartAsync(force: true);
            Assert.Null(dialog.Plan);
            Assert.False(dialog.PushButton.IsEnabled);
            Assert.False(dialog.ForceButton.IsEnabled);
            Assert.NotEqual(string.Empty, dialog.Problem);
            dialog.Close(null);
            await showing;
        });
    }

    /// <summary>The branch's pushes go to another remote than the one it tracks, which is ahead: that one is fetched and named,
    /// and no update offered, as it would bring in the other's.</summary>
    [AvaloniaFact]
    public async Task APushRefusedByTheRemoteThatTakesPushesNamesIt()
    {
        string origin = Origin();
        string upstream = Path.Combine(root, "upstream.git");
        TestGit.Run(root, "clone", "-q", "--bare", origin, upstream);
        Git("remote", "add", "upstream", upstream);
        Git("fetch", "-q", "upstream");
        Git("branch", "-q", "--set-upstream-to=upstream/main", "main");
        Git("config", "branch.main.pushRemote", "origin");
        PushElsewhere(origin);
        Write("Main.txt", "a\nb\nc\nmine\n");
        Git("commit", "-q", "-am", "Mine");
        await InWindowAsync(async window =>
        {
            VcsOutcome pushed = await window.Vcs.PushAsync(ask: false);
            Assert.False(pushed.Succeeded);
            Assert.Equal("origin/main has 1 commit you don't have: update first", pushed.Message);
            Assert.False(pushed.UpdateFirst);
            Assert.Equal(TestGit.Run(origin, "rev-parse", "main"), Git("rev-parse", "origin/main"));
        });
    }

    /// <summary>The person's own commit amended after its push is no reason to bring the old one back: no default button.</summary>
    [AvaloniaFact]
    public async Task APushOverTheirOwnAmendedCommitHasNoDefault()
    {
        Origin();
        Git("commit", "-q", "--amend", "-m", "Second thoughts");
        await InWindowAsync(async window =>
        {
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            Assert.False(dialog.PushButton.IsDefault);
            Assert.Contains(dialog.WhatItDoes, s => s.Contains("all yours, as after a rebase or an amend", StringComparison.Ordinal));
            Assert.True(dialog.ForceButton.IsEnabled);
            dialog.Close(null);
            await showing;
        });
    }

    private static string Said(ConfirmDialog question) =>
        string.Join('\n', question.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static async Task<ConfirmDialog> AbortAsync(EditorWindow window)
    {
        Assert.Null(window.Actions.Registry.Run(AppActions.AbortMerge));
        await Wait.UntilAsync(() => window.AbortQuestion is not null);
        return window.AbortQuestion!;
    }

    private static async Task RollbackAllAsync(EditorWindow window, string says)
    {
        await window.Vcs.RefreshAsync();
        Task rolling = window.RollbackAsync([.. window.Vcs.Changes]);
        await Wait.UntilAsync(() => window.RollbackQuestion is not null);
        Assert.Contains(says, Said(window.RollbackQuestion!));
        window.RollbackQuestion!.Close(true);
        await rolling;
        Assert.StartsWith("Rolled back", window.StatusText);
    }

    /// <summary>Undo (or Redo) of the last rollback, without its question: why not, or null once done.</summary>
    private static async Task<string> PutAsync(EditorWindow window, bool redo, bool done = true)
    {
        CommandHistory.Command command = window.Commands.LatestOwn(redo)!;
        string? failed = await window.Commands.PutAsync(command, redo, (_, _) => Task.FromResult<string?>(null), (_, _) => Task.FromResult<string?>(null));
        Assert.True(done == failed is null, failed ?? "It was done");
        return failed ?? string.Empty;
    }

    /// <summary>main and feature apart on one line, a merge of feature stopped for it.</summary>
    private string Conflicted()
    {
        Git("switch", "-q", "-c", "feature");
        Write("Main.txt", "a\ntheirs\nc\n");
        Git("commit", "-q", "-am", "Theirs");
        Git("switch", "-q", "main");
        string main = Write("Main.txt", "a\nmine\nc\n");
        Git("commit", "-q", "-am", "Mine");
        TestGit.MayFail(folder, "merge", "feature");
        return main;
    }

    private string Origin()
    {
        string origin = Path.Combine(root, "origin.git");
        TestGit.Run(root, "init", "-q", "--bare", "-b", "main", origin);
        Git("remote", "add", "origin", origin);
        Git("push", "-q", "-u", "origin", "main");
        return origin;
    }

    /// <summary>A commit of somebody else's pushed to origin's main from a clone of their own.</summary>
    private void PushElsewhere(string origin)
    {
        string other = Path.Combine(root, "other");
        TestGit.Run(root, "clone", "-q", origin, other);
        TestGit.Author(other);
        TestGit.Run(other, "config", "user.email", "other@example.invalid");
        File.WriteAllText(Path.Combine(other, "Theirs.txt"), "theirs\n");
        TestGit.Run(other, "add", ".");
        TestGit.Run(other, "commit", "-q", "-m", "Theirs");
        TestGit.Run(other, "push", "-q");
    }

    private string Git(params string[] args) => TestGit.Run(folder, args);

    private string At(string relative) => Path.Combine(folder, relative);

    private string Write(string relative, string text)
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task InWindowAsync(Func<EditorWindow, Task> check)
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
