using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Focused regressions for the Passenger 1.0.0 Git/VCS data-integrity bugfixes ported in Pack 2A.</summary>
[Collection(TrashCollection.Name)]
public sealed class Passenger100VcsTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-p100-vcs-"));
    private readonly List<string> extras = [];

    public Passenger100VcsTests()
    {
        Trash.Folder = Path.Combine(root, "trash");
        Directory.CreateDirectory(Trash.Folder);
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        Trash.Folder = null;
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        foreach (string folder in (string[])[root, .. extras])
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder) ?? folder);
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still releasing its handle.
            }
        }
    }

    private string Extra(string prefix)
    {
        string path = PathNames.Canonical(TestFolders.Create(prefix));
        extras.Add(path);
        WorkspaceTrust.Trust(path);
        return path;
    }

    private static string Write(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task<EditorWindow> OpenAsync(string folder)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        await Wait.UntilAsync(() => !window.Vcs.IsBusy && window.Vcs.Repository is not null);
        return window;
    }

    private static void CloseWindow(EditorWindow window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>#4217: staging/unstaging lines added at one place keeps sibling staged lines and handles no trailing newline.</summary>
    [Fact]
    public void PartialStagingLinesKeepsSiblingStagedLinesAndNoTrailingNewline()
    {
        const string head = "a\nb\n";
        const string file = "a\nx\ny\nb\n";
        FileDiff diff = FileDiff.Compare(head, TextSnapshot.From(file));
        PartialCommit first = new(diff, PartialCommit.LinesChosen(diff, [(1, 1)], []));
        PartialCommit second = new(diff, PartialCommit.LinesChosen(diff, [(2, 2)], []));

        byte[] headBytes = Encoding.UTF8.GetBytes(head);
        byte[] fileBytes = Encoding.UTF8.GetBytes(file);
        byte[] afterFirst = first.Staged(headBytes, headBytes, fileBytes, stages: true)!;
        Assert.Equal("a\nx\nb\n", Encoding.UTF8.GetString(afterFirst));

        byte[] afterSecond = second.Staged(headBytes, afterFirst, fileBytes, stages: true)!;
        Assert.Equal(file, Encoding.UTF8.GetString(afterSecond));

        byte[] afterUnstageFirst = first.Staged(headBytes, afterSecond, fileBytes, stages: false)!;
        Assert.Equal("a\ny\nb\n", Encoding.UTF8.GetString(afterUnstageFirst));

        // No trailing newline: adding two lines at EOF does not inject a blank line between them, and choosing one keeps its own break.
        FileDiff eofDiff = FileDiff.Compare("last", TextSnapshot.From("last\none\ntwo"));
        PartialCommit both = new(eofDiff, eofDiff.Hunks);
        Assert.Equal("last\none\ntwo", both.Content());
        PartialCommit two = new(eofDiff, PartialCommit.LinesChosen(eofDiff, [(2, 2)], []));
        Assert.Equal("last\ntwo", two.Content());
    }

    /// <summary>#4219: pre-commit hook rewriting staged files leaves Git's real index synced with what was committed.</summary>
    [Fact]
    public async Task PreCommitHookChangesStaySyncedInIndex()
    {
        string repo = Extra("wayfarer-p100-hook-");
        const string lines = "one\ntwo\nthree\nfour\nfive\nsix\nseven\n";
        Write(repo, "Whole.txt", lines);
        Write(repo, "Part.txt", lines);
        Write(repo, "Left.txt", lines);
        TestGit.Init(repo);
        string hook = Path.Combine(repo, ".git", "hooks", "pre-commit");
        File.WriteAllText(hook, """
            #!/bin/sh
            for file in $(git diff --cached --name-only --diff-filter=M)
            do
                made=$(git show ":$file" | sed 's/messy/neat/' | git hash-object -w --stdin)
                git update-index --cacheinfo "100644,$made,$file"
                sed 's/messy/neat/' "$file" > formatted.tmp && mv formatted.tmp "$file"
            done
            echo commit >> Count.log
            git add Count.log

            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Git git = (await Git.OpenAsync(repo, TestContext.Current.CancellationToken)).Tree!;
        Write(repo, "Whole.txt", lines.Replace("one", "messy one", StringComparison.Ordinal));
        GitResult whole = await git.CommitAsync([Path.Combine(repo, "Whole.txt")], "Whole");
        Assert.True(whole.Succeeded, whole.Message);
        Assert.Equal(string.Empty, TestGit.Run(repo, "status", "--porcelain"));

        Write(repo, "Left.txt", lines.Replace("one", "messy one", StringComparison.Ordinal));
        TestGit.Run(repo, "add", "Left.txt");
        string changed = lines.Replace("one", "messy one", StringComparison.Ordinal).Replace("seven", "SEVEN", StringComparison.Ordinal);
        Write(repo, "Part.txt", lines.Replace("seven", "SEVEN", StringComparison.Ordinal));
        TestGit.Run(repo, "add", "Part.txt");
        Write(repo, "Part.txt", changed);
        FileDiff diff = FileDiff.Compare(lines, TextSnapshot.From(changed));
        GitResult part = await git.CommitAsync([Path.Combine(repo, "Part.txt")], "Partial",
            partial: new Dictionary<string, PartialCommit> { [Path.Combine(repo, "Part.txt")] = new(diff, [diff.Hunks[0]]) });
        Assert.True(part.Succeeded, part.Message);
        Assert.Equal(lines.Replace("one", "neat one", StringComparison.Ordinal), TestGit.Run(repo, "show", "HEAD:Part.txt"));
        Assert.Equal(lines.Replace("one", "neat one", StringComparison.Ordinal).Replace("seven", "SEVEN", StringComparison.Ordinal), TestGit.Run(repo, "show", ":Part.txt"));
        Assert.Equal(lines.Replace("one", "messy one", StringComparison.Ordinal), TestGit.Run(repo, "show", ":Left.txt"));
        Assert.Equal(string.Empty, TestGit.Run(repo, "diff", "--name-only"));
    }

    /// <summary>#4245: partial staging, unstaging, and commit honor a file's chosen non-UTF-8 encoding.</summary>
    [Fact]
    public async Task PartialStagingAndCommitHonorChosenEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cyrillic = Encoding.GetEncoding(1251);
        string repo = Extra("wayfarer-p100-enc-");
        string path = Path.Combine(repo, "Order.txt");
        const string before = "один\nдва\nтри\nчетыре\n";
        const string after = "ОДИН\nдва\nтри\nЧЕТЫРЕ\n";
        const string first = "ОДИН\nдва\nтри\nчетыре\n";
        Directory.CreateDirectory(repo);
        File.WriteAllBytes(path, cyrillic.GetBytes(before));
        TestGit.Init(repo);
        File.WriteAllBytes(path, cyrillic.GetBytes(after));

        Git git = (await Git.OpenAsync(repo, TestContext.Current.CancellationToken)).Tree!;
        FileDiff diff = FileDiff.Compare(before, TextSnapshot.From(after));
        PartialCommit chosen = new(diff, [diff.Hunks[0]]) { ReadAs = cyrillic };

        GitResult staged = await git.StageChangesAsync(path, chosen);
        Assert.True(staged.Succeeded, staged.Message);
        AssertHash(first, "");

        GitResult unstaged = await git.UnstageChangesAsync(path, chosen);
        Assert.True(unstaged.Succeeded, unstaged.Message);
        AssertHash(before, "");

        GitResult committed = await git.CommitAsync([path], "First change", partial: new Dictionary<string, PartialCommit> { [path] = chosen });
        Assert.True(committed.Succeeded, committed.Message);
        AssertHash(first, "HEAD");
        Assert.Equal(cyrillic.GetBytes(after), File.ReadAllBytes(path));

        void AssertHash(string expected, string rev)
        {
            string probe = Path.Combine(repo, ".git", "expected.txt");
            File.WriteAllBytes(probe, cyrillic.GetBytes(expected));
            Assert.Equal(TestGit.Run(repo, "hash-object", "--no-filters", probe), TestGit.Run(repo, "rev-parse", $"{rev}:Order.txt"));
        }
    }

    /// <summary>#4255: Amend unticks when another branch is checked out and restores what was typed before it.</summary>
    [AvaloniaFact]
    public async Task AmendUnticksWhenBranchChanges()
    {
        string repo = Extra("wayfarer-p100-amend-");
        Write(repo, "Main.txt", "main\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "commit", "-q", "--amend", "-m", "First");
        TestGit.Run(repo, "checkout", "-q", "-b", "other");
        TestGit.Run(repo, "commit", "-q", "--allow-empty", "-m", "Of the other");
        TestGit.Run(repo, "checkout", "-q", "main");

        EditorWindow window = await OpenAsync(repo);
        try
        {
            window.Actions.TryExecute(AppActions.ShowCommit);
            CommitView view = window.CommitView;
            view.Amend = true;
            await Wait.UntilAsync(() => view.Message == "First");

            TestGit.Run(repo, "checkout", "-q", "-b", "same");
            await window.Vcs.RefreshAsync();
            Assert.True(view.Amend && view.Message == "First");

            TestGit.Run(repo, "checkout", "-q", "other");
            await window.Vcs.RefreshAsync();
            await Wait.UntilAsync(() => !view.Amend && view.Message.Length == 0);

            view.Amend = true;
            await Wait.UntilAsync(() => view.Message == "Of the other");
            view.Message = "Mine";
            TestGit.Run(repo, "checkout", "-q", "main");
            await window.Vcs.RefreshAsync();
            await Wait.UntilAsync(() => !view.Amend && view.Message == "Mine");
        }
        finally
        {
            CloseWindow(window);
        }
    }

    /// <summary>#4218: a held-back change survives HEAD moving under an open diff.</summary>
    [AvaloniaFact]
    public async Task HeldBackChangeSurvivesHeadMove()
    {
        string repo = Extra("wayfarer-p100-held-");
        const string before = "one\ntwo\nthree\nfour\nfive\n";
        const string after = "ONE\ntwo\nthree\nfour\nFIVE\n";
        Write(repo, "Notes.txt", before);
        TestGit.Init(repo);
        Write(repo, "Notes.txt", after);

        EditorWindow window = await OpenAsync(repo);
        try
        {
            window.Actions.TryExecute(AppActions.ShowCommit);
            await Wait.UntilAsync(() => window.CommitView.Rows.OfType<CommitRow>().Any(r => r.Change.Name == "Notes.txt"));
            CommitRow row = window.CommitView.Rows.OfType<CommitRow>().Single(r => r.Change.Name == "Notes.txt");
            FileDiff initial = FileDiff.Compare(before, TextSnapshot.From(after));
            Assert.Equal([true, true], row.ChosenIn(initial));
            row.ChooseHunk(initial, 1, take: false);
            Assert.Single(row.Partial!.Hunks);

            // HEAD moves to include the first change; the second change stays held out by its lines.
            const string newHead = "ONE\ntwo\nthree\nfour\nfive\n";
            FileDiff moved = FileDiff.Compare(newHead, TextSnapshot.From(after));
            bool[] chosen = row.ChosenIn(moved);
            Assert.Equal([false], chosen);
            Assert.False(row.IsChosen);

            // A third change added since is taken while the held-out change stays out once the Commit window refreshes.
            const string withThird = "ONE\ntwo\nTHREE\nfour\nFIVE\n";
            Write(repo, "Notes.txt", newHead);
            TestGit.Run(repo, "commit", "-q", "-am", "First change");
            Write(repo, "Notes.txt", withThird);
            await window.Vcs.RefreshAsync();
            FileDiff next = FileDiff.Compare(newHead, TextSnapshot.From(withThird));
            await Wait.UntilAsync(() =>
            {
                CommitRow current = window.CommitView.Rows.OfType<CommitRow>().Single(r => r.Change.Name == "Notes.txt");
                return current.Partial is not null && current.ChosenIn(next).SequenceEqual([true, false]);
            });
        }
        finally
        {
            CloseWindow(window);
        }
    }

    /// <summary>#4223: AbortTakesAsync lists every uncommitted tracked change and unsaved open file on rebase, excluding the picked commit's own staged files.</summary>
    [AvaloniaFact]
    public async Task AbortTakesAsyncListsAllRebaseEditsExceptPickedCommit()
    {
        string repo = Extra("wayfarer-p100-rebase-");
        Write(repo, "Order.cs", "class Order;\n");
        Write(repo, "Stock.cs", "class Stock;\n");
        Write(repo, "Prices.cs", "class Prices;\n");
        Write(repo, "Notes.txt", "one\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "switch", "-q", "-c", "feature");
        Write(repo, "Order.cs", "class Order { } // feature\n");
        Write(repo, "Stock.cs", "class Stock { }\n");
        TestGit.Run(repo, "commit", "-q", "-am", "Feature");
        TestGit.Run(repo, "switch", "-q", "main");
        Write(repo, "Order.cs", "class Order { } // main\n");
        TestGit.Run(repo, "commit", "-q", "-am", "Main");
        TestGit.Run(repo, "switch", "-q", "feature");
        await ChildProcesses.RunAsync(ChildProcesses.Command("git", ["rebase", "main"], repo), limit: TimeSpan.FromMinutes(1), cancel: TestContext.Current.CancellationToken);

        using VcsController vcs = new();
        await vcs.OpenAsync(repo);
        await vcs.RefreshAsync();
        Assert.Equal(MergeOperation.Rebase, vcs.Merge.Operation);
        Write(repo, "Notes.txt", "two\n");
        Write(repo, "New.txt", "untracked\n");
        await vcs.RefreshAsync();
        string prices = PathNames.Canonical(Path.Combine(repo, "Prices.cs"));
        IReadOnlyList<string> taken = await vcs.AbortTakesAsync([prices]);
        Assert.Equal(["Notes.txt", "Prices.cs"], taken.Select(Path.GetFileName));
    }

    /// <summary>#4224: Rollback moves files/folders standing in the way to Trash before restoring, and Undo/Redo preserves them.</summary>
    [AvaloniaFact]
    public async Task RollbackMovesBlockingPathsToTrashAndUndoRestoresThem()
    {
        string repo = Extra("wayfarer-p100-rollback-");
        Write(repo, "Order.cs", "class Order { }\n");
        Write(repo, "local.json", "{}\n");
        Write(repo, "notes", "notes\n");
        Write(repo, "docs/deep/guide.md", "a guide\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "mv", "Order.cs", "OrderBase.cs");
        TestGit.Run(repo, "rm", "-q", "--cached", "local.json");
        File.Delete(Path.Combine(repo, "notes"));
        Directory.Delete(Path.Combine(repo, "docs"), recursive: true);
        Directory.CreateDirectory(Path.Combine(repo, "notes"));
        Write(repo, "Order.cs", "class Order : OrderBase { }\n");
        Write(repo, "local.json", "{ \"mine\": 1 }\n");
        Write(repo, "notes/today.txt", "today\n");
        Write(repo, "docs", "a file now\n");

        using VcsController vcs = new();
        KeptRollback? kept = null;
        vcs.RolledBack += (_, k) => kept = k;
        vcs.MoveToTrash = (_, paths) =>
        {
            List<Trashed> moved = [];
            foreach (string path in paths)
            {
                if (Trash.Move(path) is { } item)
                {
                    moved.Add(item);
                }
            }
            return Task.FromResult<IReadOnlyList<string>>([]).ContinueWith<IReadOnlyList<string>>(
                _ => [], TaskScheduler.Default) is var _ ? Task.FromResult<(IReadOnlyList<string>, IReadOnlyList<Trashed>)>(([], moved)) : throw new InvalidOperationException();
        };
        await vcs.OpenAsync(repo);
        await vcs.RefreshAsync();
        FileChange[] chosen = [.. vcs.Changes.Where(c => c.Kind is not ChangeKind.Unversioned || c.Name is "Order.cs" or "local.json")];
        VcsOutcome outcome = await vcs.RollbackAsync(chosen);
        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Equal(string.Empty, TestGit.Run(repo, "status", "--porcelain"));
        Assert.Equal("class Order { }\n", File.ReadAllText(Path.Combine(repo, "Order.cs")));
        Assert.Equal("notes\n", File.ReadAllText(Path.Combine(repo, "notes")));
        Assert.Equal("a guide\n", File.ReadAllText(Path.Combine(repo, "docs/deep/guide.md")));
        Assert.NotNull(kept);

        Assert.Null(await kept!.PutAsync(redo: false));
        Assert.Equal("class Order : OrderBase { }\n", File.ReadAllText(Path.Combine(repo, "Order.cs")));
        Assert.Equal("today\n", File.ReadAllText(Path.Combine(repo, "notes/today.txt")));
        Assert.Equal("a file now\n", File.ReadAllText(Path.Combine(repo, "docs")));

        Assert.Null(await kept.PutAsync(redo: true));
        Assert.Equal(string.Empty, TestGit.Run(repo, "status", "--porcelain"));
    }

    /// <summary>#4199: MergeView tracks decisions by undo step number and keeps edits across two changes actionable.</summary>
    [AvaloniaFact]
    public void MergeViewUndoRedoAndCrossChangeEditKeepChangesActionable()
    {
        const string lines = "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n";
        string left = lines.Replace("three", "three theirs", StringComparison.Ordinal).Replace("eight", "eight theirs", StringComparison.Ordinal);
        string right = lines.Replace("five", "five mine", StringComparison.Ordinal).Replace("eight", "eight mine", StringComparison.Ordinal);
        ConflictSides sides = MergeState.Idle.Sides(null);
        MergeTexts texts = new("Lines.txt", lines, left, right, sides);
        MergeView view = new(texts, "Lines.txt");
        Window host = new() { Width = 900, Height = 600, Content = view };
        host.Show();
        try
        {
            Assert.Equal((lines, 2, 1), (view.ResultText, view.UnresolvedChanges, view.UnresolvedConflicts));
            view.Result.Focus();
            view.Result.Selections = SelectionSet.Single(new Selection(lines.IndexOf("ree", StringComparison.Ordinal), lines.IndexOf("ve", StringComparison.Ordinal)));
            host.KeyTextInput("X");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(("one\ntwo\nthXve\nsix\nseven\neight\n", 2), (view.ResultText, view.UnresolvedChanges));

            view.ApplyNonConflicting();
            Assert.Equal(("one\ntwo\nthree theirs\nfive mine\nsix\nseven\neight\n", 0, 1), (view.ResultText, view.UnresolvedChanges, view.UnresolvedConflicts));

            view.Result.Document.Undo();
            Assert.Equal(("one\ntwo\nthXve\nsix\nseven\neight\n", 2), (view.ResultText, view.UnresolvedChanges));
            view.Result.Document.Redo();
            Assert.Equal(("one\ntwo\nthree theirs\nfive mine\nsix\nseven\neight\n", 0), (view.ResultText, view.UnresolvedChanges));
            view.Result.Document.Undo();
            Assert.Equal(2, view.UnresolvedChanges);
        }
        finally
        {
            host.Close();
        }
    }

    /// <summary>#3984 & #4132: branch vs tag disambiguation for BranchAsync, UpstreamAsync, PushedToAsync, and CheckoutAndRebaseAsync.</summary>
    [AvaloniaFact]
    public async Task BranchAndTagWithSameNameAreDisambiguated()
    {
        string served = Extra("wayfarer-p100-served-");
        string repo = Extra("wayfarer-p100-tagbranch-");
        string seed = Extra("wayfarer-p100-seed-");
        Write(seed, "Shop.cs", "class Shop { int count; }\n");
        TestGit.Init(seed);
        TestGit.Run(seed, "clone", "-q", "--bare", seed, served);
        TestGit.Run(served, "branch", "1.0", "main");
        TestGit.Run(seed, "clone", "-q", "-c", "core.autocrlf=false", "-b", "1.0", served, repo);
        TestGit.Author(repo);
        TestGit.Run(repo, "tag", "1.0");
        TestGit.Run(repo, "commit", "-q", "--allow-empty", "-m", "Ahead of tag");

        Git git = (await Git.OpenAsync(repo, TestContext.Current.CancellationToken)).Tree!;
        Assert.Equal("1.0", await git.BranchAsync());
        Assert.Contains("1.0", await git.BranchesAsync());
        Assert.Equal("origin/1.0", await git.UpstreamAsync());

        TestGit.Run(repo, "switch", "-q", "-c", "topic", "refs/heads/1.0");
        TestGit.Run(repo, "commit", "-q", "--allow-empty", "-m", "Topic");
        TestGit.Run(repo, "switch", "-q", "1.0");
        using VcsController vcs = new();
        await vcs.OpenAsync(repo);
        await vcs.RefreshAsync();
        BranchInfo topic = (await vcs.BranchTreeAsync()).Branches.Single(b => b.Name == "topic");
        VcsOutcome rebased = await vcs.CheckoutAndRebaseAsync(topic);
        Assert.True(rebased.Succeeded, rebased.Message);
        Assert.Equal(TestGit.Run(repo, "rev-parse", "refs/heads/1.0").Trim(), TestGit.Run(repo, "rev-parse", "topic~1").Trim());
    }

    /// <summary>#4100: WorktreeChangesAsync reports git status failure instead of claiming everything is committed.</summary>
    [Fact]
    public async Task WorktreeChangesAsyncReportsCorruptedIndex()
    {
        string repo = Extra("wayfarer-p100-wt-");
        string beside = Path.Combine(Extra("wayfarer-p100-wt-dir-"), "one");
        Write(repo, "Main.txt", "main\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "worktree", "add", "-b", "one", beside);
        string index = Path.Combine(repo, ".git", "worktrees", "one", "index");
        byte[] intact = File.ReadAllBytes(index);
        try
        {
            File.WriteAllBytes(index, "not an index"u8.ToArray());
            Git git = (await Git.OpenAsync(repo, TestContext.Current.CancellationToken)).Tree!;
            (int? count, Words? unsaid) = await git.WorktreeChangesAsync(beside);
            Assert.Null(count);
            Assert.NotNull(unsaid);
        }
        finally
        {
            File.WriteAllBytes(index, intact);
        }
    }

    /// <summary>#4222: PutBackInConflictAsync identifies auto-stash put-back conflicts and swaps sides so Accept Yours keeps the user's changes.</summary>
    [AvaloniaFact]
    public async Task AutoStashPutBackConflictsAreIdentifiedAndKeepUsersChanges()
    {
        string repo = Extra("wayfarer-p100-putback-");
        string origin = Path.Combine(Extra("wayfarer-p100-origin-"), "origin.git");
        string other = Extra("wayfarer-p100-other-");
        const string mine = "class Order { } // mine\n";
        const string theirs = "class Order { } // upstream\n";
        Write(repo, "Order.cs", "class Order;\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "clone", "-q", "--bare", repo, origin);
        TestGit.Run(repo, "remote", "add", "origin", origin);
        TestGit.Run(repo, "fetch", "-q");
        TestGit.Run(repo, "branch", "-q", "-u", "origin/main");
        TestGit.Run(repo, "clone", "-q", origin, other);
        TestGit.Author(other);
        Write(other, "Order.cs", theirs);
        TestGit.Run(other, "commit", "-q", "-am", "Upstream");
        TestGit.Run(other, "push", "-q");
        Write(repo, "Order.cs", mine);

        using VcsController vcs = new();
        await vcs.OpenAsync(repo);
        await vcs.RefreshAsync();
        VcsOutcome updated = await vcs.UpdateAsync();
        Assert.False(updated.Succeeded);
        Assert.Equal(MergeOperation.None, vcs.Merge.Operation);
        Assert.Contains("your uncommitted changes conflict", updated.Message, StringComparison.Ordinal);
        Assert.Equal("Your uncommitted changes", vcs.Sides.LeftTitle.Shown);
        Assert.Equal("Branch main as it is now", vcs.Sides.RightTitle.Shown);
        Assert.True(vcs.Sides.Swapped);
    }

    /// <summary>#4287: returning stashes follow renamed branches and do not leak to a new branch using the old name.</summary>
    [AvaloniaFact]
    public async Task ReturningStashFollowsRenamedBranch()
    {
        string repo = Extra("wayfarer-p100-stash-");
        Write(repo, "Shop.cs", "class Shop;\n");
        TestGit.Init(repo);
        TestGit.Run(repo, "switch", "-q", "-c", "feature");
        Write(repo, "Shop.cs", "class Shop { int more; }\n");
        TestGit.Run(repo, "stash", "push", "-q", "-m", "WIP");
        Git git = (await Git.OpenAsync(repo, TestContext.Current.CancellationToken)).Tree!;
        StashInfo stash = Assert.Single(await git.StashesAsync());
        TestGit.Run(repo, "switch", "-q", "main");

        using VcsController vcs = new();
        await vcs.OpenAsync(repo);
        await vcs.RefreshAsync();
        vcs.ReturnOnCheckout("feature", stash);
        BranchInfo feature = (await vcs.BranchTreeAsync()).Branches.Single(b => b.Name == "feature");
        Assert.True((await vcs.RenameBranchAsync(feature, "renamed")).Succeeded);
        Assert.True((await vcs.NewBranchAsync("feature")).Succeeded);
        Assert.Null(await vcs.TakeReturningAsync("feature"));
        Assert.Equal(stash.Commit, (await vcs.TakeReturningAsync("renamed"))?.Commit);
    }

    /// <summary>CloneDialog.RemoveAsync clears a cancelled clone without following symlinks inside it.</summary>
    [Fact]
    public async Task CloneCleanupDoesNotFollowSymlinks()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string begun = Path.Combine(root, "begun");
        string beside = Path.Combine(root, "beside");
        string own = Path.Combine(beside, "own.txt");
        Directory.CreateDirectory(begun);
        Directory.CreateDirectory(beside);
        File.WriteAllText(own, "own");
        File.SetAttributes(own, FileAttributes.ReadOnly);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(begun, "linked"), beside);
            await CloneDialog.RemoveAsync(begun, existed: false);
            Assert.False(Directory.Exists(begun));
            Assert.True(File.GetAttributes(own).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(own, FileAttributes.Normal);
        }
    }
}
