using System.Collections.Concurrent;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>How many lines a change adds and removes, said beside each changed file: in the Commit window, of
/// what goes into the commit, with its groups' totals; in a diff's bar; and in a commit's, a stash's and a branch's
/// files. A file git holds as other bytes counts as its diff does, and one git could not read says nothing rather than an
/// old number.</summary>
public sealed class ChangedLinesTests : IDisposable
{
    private static readonly IReadOnlyDictionary<string, OpenText> NoneOpen = new Dictionary<string, OpenText>();

    private readonly string folder = TestFolders.Create("wayfarer-lines-");

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(folder);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private void Changed()
    {
        Write("Shop.java", "one\ntwo\nthree\nfour\nfive\n");
        Write("Gone.txt", "a\nb\nc\n");
        Write("src/Old.txt", "1\n2\n3\n4\n5\n6\n");
        File.WriteAllBytes(Path.Combine(folder, "asset.bin"), [1, 0, 2]);
        TestGit.Init(folder);
        Write("Shop.java", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\n");
        File.Delete(Path.Combine(folder, "Gone.txt"));
        Git("mv", "src/Old.txt", "src/New.txt");
        Write("src/New.txt", "1\n2\n3\n4\n5\n6\n7\n");
        Write("Fresh.txt", "x\ny");
        File.WriteAllBytes(Path.Combine(folder, "asset.bin"), [1, 0, 3]);
    }

    [AvaloniaFact]
    public async Task TheCommitWindowSaysEachFilesLinesAndTheTotalOfThoseTicked()
    {
        Changed();
        await InWindowAsync(async window =>
        {
            CommitView commit = await CountedAsync(window, "Changes");
            Assert.Equal(new LinesChanged(3, 1), Row(commit, "Shop.java").Lines);
            Assert.Equal(new LinesChanged(0, 3), Row(commit, "Gone.txt").Lines);
            Assert.Equal(new LinesChanged(1, 0), Row(commit, "New.txt").Lines);
            Assert.Equal(new LinesChanged(2, 0), Row(commit, "Fresh.txt").Lines);
            Assert.Null(Row(commit, "asset.bin").Lines);
            Assert.Equal(new LinesChanged(4, 4), Group(commit, "Changes").Lines);
            Assert.Null(Group(commit, "Unversioned Files").Lines);

            LinesText said = Said(commit, Row(commit, "Shop.java"))!;
            Assert.Equal("+3 −1", said.Text);
            Assert.Equal("3 lines added, 1 removed", AutomationProperties.GetName(said));
            Assert.Equal("3 lines added, 1 removed", ToolTip.GetTip(said));
            Assert.Null(Said(commit, Row(commit, "asset.bin")));
            Assert.Equal("+4 −4", Said(commit, Group(commit, "Changes"))?.Text);

            Row(commit, "Gone.txt").IsChosen = false;
            Assert.Equal(new LinesChanged(4, 1), Group(commit, "Changes").Lines);
            Row(commit, "Fresh.txt").IsChosen = true;
            Assert.Equal(new LinesChanged(2, 0), Group(commit, "Unversioned Files").Lines);

            Write("Shop.java", "one\ntwo\nthree\n");
            await Wait.UntilAsync(() => Row(commit, "Shop.java").Lines == new LinesChanged(0, 2), now: () => $"{Row(commit, "Shop.java").Lines}");
        });
    }

    /// <summary>A file staged in part says what git's index holds of it, as the commit takes that alone: whatever is typed in it
    /// since, or though the disk has it no more. One staged whole and typed in stands at what is staged until it is saved.</summary>
    [AvaloniaFact]
    public async Task AFileThatGoesInAsStagedSaysWhatIsStaged()
    {
        Write("Shop.java", "one\ntwo\nthree\nfour\nfive\n");
        Write("Whole.txt", "a\n");
        Write("Dropped.txt", "a\nb\n");
        TestGit.Init(folder);
        Write("Shop.java", "ONE\ntwo\nthree\nfour\nfive\n");
        Write("Whole.txt", "a\nb\n");
        Write("Added.txt", "1\n2\n");
        Write("Dropped.txt", "a\nb\nc\n");
        Git("add", "-A");
        Write("Shop.java", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\n");
        Write("Added.txt", "1\n2\n3\n");
        File.Delete(Path.Combine(folder, "Dropped.txt"));
        await InWindowAsync(async window =>
        {
            CommitView commit = await CountedAsync(window, CommitView.ChangesGroup);
            Assert.Equal(new LinesChanged(1, 1), Row(commit, "Shop.java").Lines);
            Assert.Equal(new LinesChanged(1, 0), Row(commit, "Whole.txt").Lines);
            Assert.Equal(new LinesChanged(2, 0), Row(commit, "Added.txt").Lines);
            Assert.Equal(new LinesChanged(1, 0), Row(commit, "Dropped.txt").Lines);
            Assert.Equal(new LinesChanged(5, 1), Group(commit, CommitView.ChangesGroup).Lines);

            foreach (string name in (string[])["Shop.java", "Whole.txt"])
            {
                window.OpenSource(Path.Combine(folder, name));
                window.Editor.Document.Edit([new TextEdit(0, 0, "zero\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            }
            await window.Vcs.RefreshAsync();
            FileVersions staged = window.Vcs.ToCommit(Row(commit, "Whole.txt").Change)!.Value;
            Assert.Equal(FileVersions.Index, staged.After);
            await Wait.UntilAsync(() => window.Vcs.Lines.Of(staged) is not null);
            Assert.Equal(new LinesChanged(1, 1), Row(commit, "Shop.java").Lines);
            Assert.Equal(new LinesChanged(1, 0), Row(commit, "Whole.txt").Lines);
            Assert.Equal(new LinesChanged(5, 1), Group(commit, CommitView.ChangesGroup).Lines);
        });
    }

    /// <summary>A file some of whose changes are held back says the lines of those that go in, its group with it; one held back
    /// whole still says its own, and no group counts it.</summary>
    [AvaloniaFact]
    public async Task WhatIsHeldBackIsNotCountedAmongWhatGoesIn()
    {
        Changed();
        Write("Shop.java", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\n");
        await InWindowAsync(async window =>
        {
            CommitView commit = await CountedAsync(window, CommitView.ChangesGroup);
            Assert.Equal(new LinesChanged(4, 4), Group(commit, CommitView.ChangesGroup).Lines);
            FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf("Shop.java"));
            Row(commit, "Shop.java").ChooseHunk(diff, 1, take: false);
            Assert.Equal(new LinesChanged(1, 1), Row(commit, "Shop.java").Lines);
            Assert.Equal(new LinesChanged(2, 4), Group(commit, CommitView.ChangesGroup).Lines);
            await Wait.UntilAsync(() => Said(commit, Row(commit, "Shop.java"))?.Text == "+1 −1");

            Row(commit, "Gone.txt").IsChosen = false;
            await Wait.UntilAsync(() => commit.Rows.OfType<CommitGroup>().Any(g => g.Name == CommitView.HeldBackGroup));
            Assert.Equal(new LinesChanged(2, 1), Group(commit, CommitView.ChangesGroup).Lines);
            Assert.Null(Group(commit, CommitView.HeldBackGroup).Lines);
            Assert.Equal("−3", Said(commit, Row(commit, "Gone.txt"))?.Text);

            Row(commit, "Shop.java").IsChosen = true;
            Assert.Equal(new LinesChanged(3, 1), Row(commit, "Shop.java").Lines);
        });
    }

    [AvaloniaFact]
    public async Task ADiffSaysItsRowsOwnAndWhatIsTypedCountsThatFileAlone()
    {
        Changed();
        await InWindowAsync(async window =>
        {
            window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Window });
            CommitView commit = await CountedAsync(window, "Changes");
            window.OpenSource(Path.Combine(folder, "Shop.java"));
            DiffWindow shown = (await window.ShowDiffAsync(Path.Combine(folder, "Shop.java")))!;
            Assert.Equal(new LinesChanged(3, 1), InBar(shown.View)?.Lines);
            await Wait.UntilAsync(() => window.Vcs.Lines.Of(window.Vcs.ToCommit(Row(commit, "Shop.java").Change)!.Value)?.Lines == new LinesChanged(3, 1));
            // The window asks as it is shown and again as the status reads: both are counted first.
            await Wait.UntilAsync(() => !window.Vcs.Lines.IsCounting);
            int passes = window.Vcs.Lines.Passes;

            shown.View.Right.Document.Edit([new TextEdit(0, 0, "zero\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => Row(commit, "Shop.java").Lines == new LinesChanged(4, 1) && InBar(shown.View)?.Lines == new LinesChanged(4, 1),
                now: () => $"{Row(commit, "Shop.java").Lines} and {InBar(shown.View)?.Lines}");
            Assert.Equal(new LinesChanged(5, 4), Group(commit, "Changes").Lines);
            Assert.Equal(passes, window.Vcs.Lines.Passes);
            shown.Close();
        });
    }

    [AvaloniaFact]
    public async Task ACommitsAStashsAndABranchsFilesSayTheirs()
    {
        Changed();
        Git("add", "-A");
        Git("commit", "-q", "-m", "Second");
        Write("Shop.java", "ONE\n");
        Write("Made.txt", "m\n");
        Git("stash", "push", "-q", "-u", "-m", "Kept");
        Write("Fresh.txt", "x\ny\nz\n");
        await InWindowAsync(async window =>
        {
            Assert.Null(window.Actions.Registry.Run(A.ShowGit, window.Actions.Registry.Context()));
            GitLogView log = window.GitWindow.Log;
            await Wait.UntilAsync(() => log.Rows.Any(r => r.Commit.Subject == "Second"));
            log.Select(log.Rows.First(r => r.Commit.Subject == "Second").Commit);
            await Wait.UntilAsync(() => log.Files.Count == 5);
            ListBox files = log.GetVisualDescendants().OfType<ListBox>().Single(l => ReferenceEquals(l.ItemsSource, log.FileRows));
            LinesChanged? Of(string name) => Said(files, log.FileRows.Single(r => ChangedFileList.FileOf(r)?.Name == name))?.Lines;
            await Wait.UntilAsync(() => Of("Shop.java") is not null);
            Assert.Equal(new LinesChanged(3, 1), Of("Shop.java"));
            Assert.Equal(new LinesChanged(0, 3), Of("Gone.txt"));
            Assert.Equal(new LinesChanged(1, 0), Of("New.txt"));
            Assert.Null(Of("asset.bin"));

            WorkingTreeDiffView beside = window.ShowWorkingTreeDiff(new WorkingTreeComparison("HEAD", "HEAD"))!;
            await Wait.UntilAsync(() => beside.Files.Count == 1);
            await Wait.UntilAsync(() => Said(beside.List, beside.Rows[0])?.Lines == new LinesChanged(1, 0));

            StashesView stashes = window.ShowStashes();
            await Wait.UntilAsync(() => stashes.Rows.Count > 0);
            // A file only the stash has is beside nothing, as its diff shows it.
            WorkingTreeDiffView kept = window.ShowWorkingTreeDiff(WorkingTreeComparison.Of(stashes.Rows[0].Stash))!;
            await Wait.UntilAsync(() => kept.Rows.Any(r => ChangedFileList.FileOf(r)?.Name == "Made.txt"));
            await Wait.UntilAsync(() => Said(kept.List, kept.Rows.First(r => ChangedFileList.FileOf(r)?.Name == "Made.txt"))?.Lines == new LinesChanged(0, 1));
            window.ShowStashes();
            await stashes.ChooseAsync(0, "Shop.java");
            ListBox list = stashes.GetVisualDescendants().OfType<ListBox>().First();
            await Wait.UntilAsync(() => Said(list, stashes.Rows.First(r => r.File?.Name == "Shop.java"))?.Lines == new LinesChanged(0, 6));
            await Wait.UntilAsync(() => Said(list, stashes.Rows.First(r => r.File?.Name == "Made.txt"))?.Lines == new LinesChanged(1, 0));
        });
    }

    [AvaloniaFact]
    public async Task SettingsHidesThemEverywhereAndNothingIsCounted()
    {
        Changed();
        await InWindowAsync(async window =>
        {
            CommitView commit = await CountedAsync(window, "Changes");
            window.SettingsKept.Update(s => s with { ShowChangedLines = false });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Null(Said(commit, Row(commit, "Shop.java")));
            Assert.Null(Said(commit, Group(commit, "Changes")));
            int passes = window.Vcs.Lines.Passes;
            Write("Fresh.txt", "x\ny\nz\n");
            await window.Vcs.RefreshAsync();
            Assert.Equal(passes, window.Vcs.Lines.Passes);

            window.SettingsKept.Update(s => s with { ShowChangedLines = true });
            await Wait.UntilAsync(() => Row(commit, "Fresh.txt").Lines == new LinesChanged(3, 0) && Said(commit, Row(commit, "Fresh.txt")) is not null);
        });
    }

    /// <summary>What git holds otherwise than the working tree, or has no lines of: each counted as its diff shows it, or not
    /// at all; and of files counted once only one written since is counted again.</summary>
    [Fact]
    public async Task OtherEncodingsAndBreaksCountAsTheirDiffsAndThoseWithoutLinesNotAtAllEachOnceForItsContents()
    {
        Write(".gitattributes", "told.txt -diff\nstored.txt filter=gone\nwide.txt working-tree-encoding=UTF-16LE-BOM eol=crlf\n*.id ident\n");
        Write("told.txt", "a\n");
        Write("stored.txt", "a\n");
        Write("breaks.txt", "a\nb\n");
        Write("end.txt", "a\nb\n");
        Write("made.id", "$Id$\nb\n");
        WriteWide("utf16.txt", "a\nb\n");
        WriteWide("wide.txt", "a\r\nb\r\n");
        TestGit.Init(folder);
        Write("told.txt", "b\n");
        Write("stored.txt", "b\n");
        Write("breaks.txt", "a\r\nb\r\nc\r\n");
        Write("end.txt", "a\nb");
        File.Delete(Path.Combine(folder, "made.id"));
        Git("checkout", "--", "made.id");
        File.AppendAllText(Path.Combine(folder, "made.id"), "c\n");
        WriteWide("utf16.txt", "a\nB\nc\n");
        WriteWide("wide.txt", "a\r\nb\r\nc\r\n");
        string[] names = ["told.txt", "stored.txt", "breaks.txt", "end.txt", "made.id", "utf16.txt", "wide.txt"];
        foreach (string name in names)
        {
            // Long enough ago that the file's stamp tells it from any write to come.
            File.SetLastWriteTimeUtc(Path.Combine(folder, name), DateTime.UtcNow.AddMinutes(-5));
        }
        (Git git, string? head) = await OpenAsync();
        FileVersions[] files = [.. names.Select(Working)];
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        await git.CountLinesAsync(head, files, counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        LinesChanged?[] expected = [null, null, new(1, 0), new(0, 0), new(1, 0), new(2, 1), new(1, 0)];
        Assert.Equal(names.Zip(expected).Select(e => $"{e.First} {e.Second}"), files.Zip(names).Select(f => $"{f.Second} {counted[f.First].Lines}"));

        Dictionary<FileVersions, LinesCounted> before = new(counted);
        Write("end.txt", "z\n");
        await git.CountLinesAsync(head, files, counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        Assert.Equal(new LinesChanged(1, 2), counted[files[3]].Lines);
        Assert.Equal(["end.txt"], files.Zip(names).Where(f => !ReferenceEquals(before[f.First], counted[f.First])).Select(f => f.Second));
    }

    /// <summary>A commit git cannot read, or a revision it has none of, is no side without a file: nothing is counted, and what
    /// was counted before is no longer said.</summary>
    [Fact]
    public async Task WhatGitCouldNotReadIsForgottenRatherThanSaidAsItWas()
    {
        Write("a.txt", "a\n");
        TestGit.Init(folder);
        Write("a.txt", "a\nb\n");
        (Git git, string? head) = await OpenAsync();
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        FileVersions file = Working("a.txt");
        await git.CountLinesAsync(head, [file], counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        Assert.Equal(new LinesChanged(1, 0), counted[file].Lines);

        FileVersions gone = new("refs/heads/no-such", file.Path, FileVersions.WorkingTree, file.Path);
        await Assert.ThrowsAsync<GitUnreadException>(() => git.CountLinesAsync(head, [gone], counted, NoneOpen, () => { }, TestContext.Current.CancellationToken));
        Assert.False(counted.ContainsKey(gone));

        File.Delete(TestGit.ObjectFile(folder, "HEAD"));
        Write("a.txt", "a\nb\nc\n");
        await git.CountLinesAsync(head, [file], counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        Assert.False(counted.ContainsKey(file));
    }

    /// <summary>A huge file, a link and one in a repository with no commit: the first two say none, a new one all its lines.</summary>
    [Fact]
    public async Task AHugeFileAndALinkSayNoneAndBeforeTheFirstCommitAllLinesAreAdded()
    {
        Git("init", "-q", "-b", "main");
        TestGit.Author(folder);
        Write("staged.txt", "a\nb\n");
        Git("add", ".");
        Write("huge.txt", new string('\n', 17 * 1024 * 1024));
        string[] names = ["huge.txt", "staged.txt"];
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(folder, "link.txt"), Path.Combine(folder, "staged.txt"));
            names = [.. names, "link.txt"];
        }
        (Git git, string? head) = await OpenAsync();
        Assert.Null(head);
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        FileVersions index = new(FileVersions.Head, PathOf("staged.txt"), FileVersions.Index, PathOf("staged.txt"));
        FileVersions[] files = [.. names.Select(Working), index];
        await git.CountLinesAsync(head, files, counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        Assert.Null(counted[files[0]].Lines);
        Assert.Equal(new LinesChanged(2, 0), counted[files[1]].Lines);
        Assert.Equal(new LinesChanged(2, 0), counted[index].Lines);
        if (names.Length == 3)
        {
            Assert.Null(counted[files[2]].Lines);
        }
    }

    /// <summary>A file git stores as other bytes is held to the same length as any: one longer in git says none, though what the
    /// disk has now is short.</summary>
    [Fact]
    public async Task AHugeFileGitConvertsSaysNone()
    {
        Write(".gitattributes", "*.id ident\n");
        Write("huge.id", new string('\n', 17 * 1024 * 1024));
        Write("small.id", "a\n");
        TestGit.Init(folder);
        Write("huge.id", "a\n");
        Write("small.id", "a\nb\n");
        (Git git, string? head) = await OpenAsync();
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        await git.CountLinesAsync(head, [Working("huge.id"), Working("small.id")], counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        Assert.Null(counted[Working("huge.id")].Lines);
        Assert.Equal(new LinesChanged(1, 0), counted[Working("small.id")].Lines);
    }

    /// <summary>Thousands of changes are told of a few times as they land, not once each, and none again where none changed.</summary>
    [Fact]
    public async Task ThousandsOfChangesAreToldOfAFewTimesAndCountedOnce()
    {
        Write("a.txt", "a\n");
        TestGit.Init(folder);
        string[] names = [.. Enumerable.Range(0, 3000).Select(i => $"New{i:D4}.txt")];
        foreach (string name in names)
        {
            Write(name, "x\ny\n");
            File.SetLastWriteTimeUtc(PathOf(name), DateTime.UtcNow.AddMinutes(-5));
        }
        (Git git, string? head) = await OpenAsync();
        FileVersions[] files = [.. names.Select(n => new FileVersions(null, PathOf(n), FileVersions.WorkingTree, PathOf(n)))];
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        int told = 0;
        await git.CountLinesAsync(head, files, counted, NoneOpen, () => told++, TestContext.Current.CancellationToken);
        Assert.All(files, f => Assert.Equal(new LinesChanged(2, 0), counted[f].Lines));
        Assert.InRange(told, 1, 12);
        told = 0;
        await git.CountLinesAsync(head, files, counted, NoneOpen, () => told++, TestContext.Current.CancellationToken);
        Assert.Equal(0, told);
    }

    /// <summary>The numbers of a file changed at random are git's own, as --numstat counts them.</summary>
    [Fact]
    public async Task CountsAgreeWithGitsOwn()
    {
        Random random = new(3728);
        string[] names = [.. Enumerable.Range(0, 40).Select(i => $"f{i}.txt")];
        foreach (string name in names)
        {
            Write(name, Text());
        }
        TestGit.Init(folder);
        foreach (string name in names)
        {
            Write(name, Text());
        }
        (Git git, string? head) = await OpenAsync();
        ConcurrentDictionary<FileVersions, LinesCounted> counted = [];
        await git.CountLinesAsync(head, [.. names.Select(Working)], counted, NoneOpen, () => { }, TestContext.Current.CancellationToken);
        foreach (string line in Git("diff", "--numstat", "--minimal", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] field = line.Split('\t');
            Assert.Equal($"{field[2]} {new LinesChanged(int.Parse(field[0]), int.Parse(field[1]))}", $"{field[2]} {counted[Working(field[2])].Lines}");
        }

        string Text() => string.Concat(Enumerable.Range(0, 1 + random.Next(12)).Select(_ => "abcd"[random.Next(4)] + "\n"));
    }

    private async Task InWindowAsync(Func<EditorWindow, Task> act)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 760;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
            await act(window);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    private static async Task<CommitView> CountedAsync(EditorWindow window, string group)
    {
        Assert.Null(window.Actions.Registry.Run(A.Commit, window.Actions.Registry.Context()));
        CommitView commit = window.CommitView;
        await Wait.UntilAsync(() => commit.Rows.OfType<CommitGroup>().Any(g => g.Name == group && g.Lines is not null));
        return commit;
    }

    private static CommitGroup Group(CommitView commit, string name) => commit.Rows.OfType<CommitGroup>().Single(g => g.Name == name);

    private static CommitRow Row(CommitView commit, string name) => commit.Rows.OfType<CommitGroup>().SelectMany(g => g.Rows).Single(r => r.Change.Name == name);

    /// <summary>The lines a row of a list shows; null where it shows none.</summary>
    private static LinesText? Said(Control view, object row)
    {
        ListBox list = view as ListBox ?? view.GetVisualDescendants().OfType<ListBox>().First();
        list.ScrollIntoView(row);
        list.UpdateLayout();
        return list.ContainerFromItem(row)?.GetVisualDescendants().OfType<LinesText>().SingleOrDefault(l => l.IsEffectivelyVisible);
    }

    private static LinesText? InBar(DiffView view) => view.GetVisualDescendants().OfType<LinesText>().SingleOrDefault(l => l.IsEffectivelyVisible);

    private async Task<(Git Git, string? Head)> OpenAsync()
    {
        Git git = (await Passenger.Vcs.Git.OpenAsync(folder, TestContext.Current.CancellationToken)).Tree!;
        return (git, (await git.StatusAsync()).Head);
    }

    private string PathOf(string name) => Path.Combine(folder, name);

    private FileVersions Working(string name) => new(FileVersions.Head, PathOf(name), FileVersions.WorkingTree, PathOf(name));

    private void WriteWide(string name, string text) => File.WriteAllBytes(PathOf(name), [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]);

    private void Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllText(PathOf(name), text);
    }

    private string Git(params string[] arguments) => TestGit.Run(folder, arguments);
}
