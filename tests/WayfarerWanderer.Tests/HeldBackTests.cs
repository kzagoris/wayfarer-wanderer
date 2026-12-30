using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>The Commit window's one list (Passenger 501166c35 and ab9852973): what is unticked is held back, whole under
/// Held Back or in part under Changes, through a restart, a stash, a move, a put back, a merge and an agent's commit; and
/// git's index moves no file nor box, a staged file only tagged and going in as staged.</summary>
public sealed class HeldBackTests : IDisposable
{
    private const string Before = "one\ntwo\nthree\nfour\nfive\n";
    private const string First = "ONE\ntwo\nthree\nfour\nfive\n";
    private const string After = "ONE\ntwo\nthree\nfour\nFIVE\n";

    private readonly string root = TestFolders.Create("wayfarer-held-");
    private readonly string state = TestFolders.Create("wayfarer-held-state-");

    public HeldBackTests()
    {
        Write("pom.xml", "<project />\n");
        Write("Notes.txt", Before);
        Write("Other.txt", "old\n");
        TestGit.Init(root);
        Write("Notes.txt", After);
        Write("Other.txt", "new\n");
    }

    public void Dispose()
    {
        foreach (string folder in (string[])[root, state])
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
    }

    /// <summary>A file unticked goes under Held Back and ticked again back under Changes; one change unticked leaves its file
    /// under Changes, saying how many go in, and a click on its box, showing part, ticks it whole; a commit takes the change
    /// chosen alone, the rest held back.</summary>
    [AvaloniaFact]
    public Task ABoxMovesItsFileAndACommitTakesOnlyWhatIsTicked() => InWindowAsync(async (window, commit) =>
    {
        Assert.Equal("Changes: Notes.txt+ Other.txt+", Layout(commit));
        Click(window, commit, "Other.txt");
        await LayoutAsync(commit, "Changes: Notes.txt+; Held Back: Other.txt-");
        Click(window, commit, "Other.txt");
        await LayoutAsync(commit, "Changes: Notes.txt+ Other.txt+");
        Assert.Null(window.Session!.HeldBack.Of(Root(window), "Other.txt"));

        FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf(window, "Notes.txt"));
        Assert.Equal(2, diff.Hunks.Count);
        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        await LayoutAsync(commit, "Changes: Notes.txt~ Other.txt+");
        await Wait.UntilAsync(() => Texts(window, commit, "Notes.txt").Contains("1 of 2 changes"), now: () => string.Join('|', Texts(window, commit, "Notes.txt")));
        Click(window, commit, "Notes.txt");
        await LayoutAsync(commit, "Changes: Notes.txt+ Other.txt+");
        await Wait.UntilAsync(() => !Texts(window, commit, "Notes.txt").Contains("1 of 2 changes"));

        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        Click(window, commit, "Other.txt");
        await LayoutAsync(commit, "Changes: Notes.txt~; Held Back: Other.txt-");
        commit.Message = "The first change alone";
        Assert.True(await commit.CommitAsync(false), window.StatusText);
        Assert.Equal(First, Git("show", "HEAD:Notes.txt"));
        Assert.Equal("old\n", Git("show", "HEAD:Other.txt"));
        await LayoutAsync(commit, "Held Back: Notes.txt- Other.txt-");
        Assert.Equal(After, File.ReadAllText(Path.Combine(root, "Notes.txt")));
    });

    /// <summary>What is held back is kept with the folder by hashes alone, none of the files' text, and the next window lists
    /// it so; an agent's own window, which keeps no state, reads it and writes nothing.</summary>
    [AvaloniaFact]
    public Task WhatIsHeldBackIsKeptForTheNextWindowWithoutTheFilesText() => InWindowAsync(async (window, _) =>
    {
        string file = Path.Combine(state, "git-kept.json");
        HeldBack first = new(new KeptFile<GitKept>(file, () => new GitKept()));
        CommitView commit = new(window.Vcs, () => first);
        FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf(window, "Notes.txt"));
        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        Row(commit, "Other.txt").IsChosen = false;
        await Wait.UntilAsync(() => first.Of(Root(window), "Other.txt")?.Made is not null);
        string kept = File.ReadAllText(file);
        Assert.Contains("Other.txt", kept);
        Assert.DoesNotContain("FIVE", kept);

        HeldBack next = new(new KeptFile<GitKept>(file, () => new GitKept()));
        CommitView again = new(window.Vcs, () => next);
        await LayoutAsync(again, "Changes: Notes.txt~; Held Back: Other.txt-");

        kept = File.ReadAllText(file);
        HeldBack agents = new(new KeptFile<GitKept>(null, () => new GitKept()), file);
        Assert.Null(agents.Of(Root(window), "Other.txt"));
        await agents.ReadAgainAsync(window.Vcs);
        Assert.NotNull(agents.Of(Root(window), "Other.txt"));
        agents.Release(Root(window), "Other.txt");
        Assert.Equal(kept, File.ReadAllText(file));
    });

    /// <summary>Holds last through git's own stash and its pop and the window's; a file moved keeps its hold; and one put back
    /// and changed otherwise goes in as any change does.</summary>
    [AvaloniaFact]
    public Task HoldsFollowAStashAMoveAndAPutBack() => InWindowAsync(async (window, commit) =>
    {
        const string Held = "Changes: Notes.txt~; Held Back: Other.txt-";
        FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf(window, "Notes.txt"));
        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        Row(commit, "Other.txt").IsChosen = false;
        await LayoutAsync(commit, Held);
        await Wait.UntilAsync(() => window.Session!.HeldBack.Of(Root(window), "Other.txt")?.Made is not null);

        Git("stash");
        await RefreshedAsync(window, commit, string.Empty);
        Git("stash", "pop");
        await RefreshedAsync(window, commit, Held);

        Write("Other.txt", "newest\n");
        VcsOutcome stashed = await window.Vcs.StashAsync("Held");
        Assert.True(stashed.Succeeded, stashed.Message);
        await LayoutAsync(commit, string.Empty);
        VcsOutcome popped = await window.Vcs.UnstashAsync((await window.Vcs.StashesAsync())[0], pop: true);
        Assert.True(popped.Succeeded, popped.Message);
        await LayoutAsync(commit, Held);

        Git("mv", "Other.txt", "Moved.txt");
        await RefreshedAsync(window, commit, "Changes: Notes.txt~; Held Back: Moved.txt-");

        Git("rm", "-q", "-f", "Moved.txt");
        Git("checkout", "HEAD", "--", "Other.txt");
        await RefreshedAsync(window, commit, "Changes: Notes.txt~");
        Write("Other.txt", "another change\n");
        await RefreshedAsync(window, commit, "Changes: Notes.txt~ Other.txt+");
    });

    /// <summary>What a file held back makes, read before it was written again and told only after, does not take the place of what it makes now.</summary>
    [AvaloniaFact]
    public Task AnOlderReadingOfAFileHeldBackIsNotKeptOverANewer() => InWindowAsync(async (window, commit) =>
    {
        Row(commit, "Other.txt").IsChosen = false;
        HeldBack kept = window.Session!.HeldBack;
        string path = PathOf(window, "Other.txt");
        await Wait.UntilAsync(() => kept.Of(Root(window), "Other.txt")?.Made is not null);
        TaskCompletionSource read = new(), let = new();
        kept.ChangesRead = () =>
        {
            kept.ChangesRead = null;
            read.SetResult();
            return let.Task;
        };
        Write("Other.txt", "between\n");
        Task older = kept.ReadChangesAsync(window.Vcs, [path]);
        await read.Task;
        Write("Other.txt", "newest\n");
        await kept.ReadChangesAsync(window.Vcs, [path]);
        List<string> newest = kept.Of(Root(window), "Other.txt")!.Made!;
        let.SetResult();
        await older;
        Assert.Equal(newest, kept.Of(Root(window), "Other.txt")!.Made);
    });

    /// <summary>A git add made outside of a file whole, one in part and one unticked moves no file and turns no box; the rows
    /// are tagged; and the commit takes the staged part and the ticked files, the index left holding the one unticked.</summary>
    [AvaloniaFact]
    public Task AGitAddOutsideMovesNothingAndTheCommitTakesWhatIsStaged()
    {
        Git("checkout", "--", ".");
        Write("Kept.txt", "kept\n");
        Write("Plain.txt", "plain\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "More");
        Write("Kept.txt", "kept, staged\n");
        Write("Plain.txt", "plain, changed\n");
        Write("Other.txt", "new\n");
        Write("Notes.txt", After);
        return InWindowAsync(async (window, commit) =>
        {
            const string All = "Changes: Kept.txt+ Notes.txt+ Other.txt+ Plain.txt+";
            Assert.Equal(All, Layout(commit));
            Write("Notes.txt", First);
            Git("add", "Notes.txt", "Other.txt", "Kept.txt");
            Write("Notes.txt", After);
            await window.Vcs.RefreshAsync();
            Assert.Equal(3, commit.Rows.OfType<CommitRow>().Count(r => r.Change.HoldsStaged));
            Assert.Equal(All, Layout(commit));
            await Wait.UntilAsync(() => Texts(window, commit, "Notes.txt").Contains("partly staged") && Texts(window, commit, "Other.txt").Contains("staged"));
            Assert.DoesNotContain("staged", Texts(window, commit, "Plain.txt"));

            Click(window, commit, "Kept.txt");
            await LayoutAsync(commit, "Changes: Notes.txt+ Other.txt+ Plain.txt+; Held Back: Kept.txt-");
            Assert.Equal("Kept.txt\nNotes.txt\nOther.txt\n", Git("diff", "--cached", "--name-only"));
            commit.Message = "What is ticked";
            Assert.True(await commit.CommitAsync(false), window.StatusText);
            Assert.Equal(First, Git("show", "HEAD:Notes.txt"));
            Assert.Equal("new\n", Git("show", "HEAD:Other.txt"));
            Assert.Equal("plain, changed\n", Git("show", "HEAD:Plain.txt"));
            Assert.Equal("kept\n", Git("show", "HEAD:Kept.txt"));
            Assert.Equal(After, File.ReadAllText(Path.Combine(root, "Notes.txt")));
            Assert.Equal("Kept.txt\n", Git("diff", "--cached", "--name-only"));
            Assert.Equal("Notes.txt\n", Git("diff", "--name-only"));
        });
    }

    /// <summary>An agent sees what is held back, and its commit naming no file leaves it out and says so; one naming the file
    /// takes it.</summary>
    [AvaloniaFact]
    public Task AnAgentsCommitLeavesOutWhatIsHeldBackUnlessItNamesIt() => InWindowAsync(async (window, commit) =>
    {
        FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf(window, "Notes.txt"));
        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        Row(commit, "Other.txt").IsChosen = false;
        WayfarerTools tools = new(window);
        VcsStatus status = await tools.VcsStatus(cancel: TestContext.Current.CancellationToken);
        Assert.Equal(["Notes.txt part", "Other.txt whole"], status.Changes.Select(c => $"{c.Path} {c.Held}").Order(StringComparer.Ordinal));

        string told = await tools.VcsCommit("The agent's", cancel: TestContext.Current.CancellationToken);
        Assert.Contains("Other.txt (held back in the Commit window)", told);
        Assert.Contains("1 change of Notes.txt (held back in the Commit window)", told);
        Assert.Equal(First, Git("show", "HEAD:Notes.txt"));
        Assert.Equal("old\n", Git("show", "HEAD:Other.txt"));

        await tools.VcsCommit("Named", ["Other.txt"], cancel: TestContext.Current.CancellationToken);
        Assert.Equal("new\n", Git("show", "HEAD:Other.txt"));
    });

    /// <summary>A file held in part that does not read keeps its hold, and an agent's commit naming no file refuses; once it
    /// reads again the hold is as it was.</summary>
    [AvaloniaFact]
    public Task AFileThatDoesNotReadKeepsItsHold() => InWindowAsync(async (window, commit) =>
    {
        FileDiff diff = await window.Vcs.WorkingDiffAsync(PathOf(window, "Notes.txt"));
        Row(commit, "Notes.txt").ChooseHunk(diff, 1, take: false);
        await LayoutAsync(commit, "Changes: Notes.txt~ Other.txt+");
        string head = Git("rev-parse", "HEAD");
        FileChange change = window.Vcs.Changes.Single(c => c.Name == "Notes.txt");
        HeldBack holds = window.Session!.HeldBack;
        using (new FileStream(PathOf(window, "Notes.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<GitUnreadException>(() => holds.NowAsync(window.Vcs, change, whole: false));
            await Assert.ThrowsAnyAsync<Exception>(() => new WayfarerTools(window).VcsCommit("The agent's", cancel: TestContext.Current.CancellationToken));
        }
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.NotNull(holds.Of(Root(window), "Notes.txt"));
        Assert.Single((await holds.NowAsync(window.Vcs, change, whole: false))!.Hunks!);
    });

    /// <summary>An agent's own window finds a file held back before it was moved held where it went, though it reads the
    /// holds after the status; and holds that do not read are an error, those it had kept.</summary>
    [AvaloniaFact]
    public Task AnAgentsWindowFollowsAMoveAndNeverTakesUnreadHoldsForNone() => InWindowAsync(async (window, commit) =>
    {
        string file = Path.Combine(state, "git-kept.json");
        HeldBack persons = new(new KeptFile<GitKept>(file, () => new GitKept()));
        persons.Hold(Root(window), "Notes.txt");
        Git("mv", "Notes.txt", "Moved.txt");
        await RefreshedAsync(window, commit, "Changes: Moved.txt+ Other.txt+");

        HeldBack agents = new(new KeptFile<GitKept>(null, () => new GitKept()), file);
        await agents.ReadAgainAsync(window.Vcs);
        FileChange moved = window.Vcs.Changes.Single(c => c.Name == "Moved.txt");
        Assert.NotNull(await agents.NowAsync(window.Vcs, moved, whole: false));

        File.WriteAllText(file, "{ not json");
        await Assert.ThrowsAsync<GitUnreadException>(() => agents.ReadAgainAsync(window.Vcs));
        await Assert.ThrowsAsync<GitUnreadException>(() => agents.ReadAgainAsync(window.Vcs));
        Assert.NotNull(agents.Of(window.Vcs.Repository!, moved));
        File.Delete(file);
        await agents.ReadAgainAsync(window.Vcs);
        Assert.Null(agents.Of(window.Vcs.Repository!, moved));
    });

    /// <summary>A file held back stays out of a merge's commit whole.</summary>
    [AvaloniaFact]
    public Task AFileHeldBackIsLeftOutOfAMergesCommit() => InWindowAsync(async (window, commit) =>
    {
        Row(commit, "Other.txt").IsChosen = false;
        Git("switch", "-q", "-c", "feature");
        Write("Third.txt", "third\n");
        Git("add", "Third.txt");
        Git("commit", "-q", "-m", "Third");
        Git("switch", "-q", "main");
        Git("merge", "-q", "--no-commit", "--no-ff", "feature");
        await RefreshedAsync(window, commit, "Changes: Notes.txt+ Third.txt+; Held Back: Other.txt-");
        Assert.True(window.Vcs.Merge.CommitsWhole);
        commit.Message = "Merge feature";
        commit.Confirm = (_, _, _) => Task.FromResult(true);
        Assert.True(await commit.CommitAsync(false), window.StatusText);
        Assert.Equal("third\n", Git("show", "HEAD^2:Third.txt"));
        Assert.Equal(After, Git("show", "HEAD:Notes.txt"));
        Assert.Equal("old\n", Git("show", "HEAD:Other.txt"));
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(root, "Other.txt")));
    });

    private async Task InWindowAsync(Func<EditorWindow, CommitView, Task> act)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.ToolDock.Show(ToolWindowIds.Commit);
            await Wait.UntilAsync(() => window.Vcs.Changes.Count >= 2 && window.CommitView.Rows.OfType<CommitRow>().Any());
            window.UpdateLayout();
            await act(window, window.CommitView);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Each group with its files and their boxes: + ticked, - unticked, ~ in part.</summary>
    private static string Layout(CommitView commit) => string.Join("; ", commit.Rows.OfType<CommitGroup>().Select(g =>
        $"{g.Name}: {string.Join(' ', g.Rows.Select(r => r.Change.Name + (r.CheckState switch { true => "+", false => "-", null => "~" })))}"));

    private static Task LayoutAsync(CommitView commit, string expected) => Wait.UntilAsync(() => Layout(commit) == expected, now: () => $"{Layout(commit)}, not {expected}");

    private static async Task RefreshedAsync(EditorWindow window, CommitView commit, string expected)
    {
        await window.Vcs.RefreshAsync();
        await LayoutAsync(commit, expected);
    }

    private static CommitRow Row(CommitView commit, string name) => commit.Rows.OfType<CommitRow>().Single(r => r.Change.Name == name);

    private static ListBoxItem Shown(EditorWindow window, CommitView commit, string name)
    {
        window.UpdateLayout();
        CommitRow row = Row(commit, name);
        return commit.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, row) && i.IsVisible);
    }

    private static string[] Texts(EditorWindow window, CommitView commit, string name) =>
        [.. Shown(window, commit, name).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty)];

    /// <summary>A click on a file's box, by the pointer.</summary>
    private static void Click(EditorWindow window, CommitView commit, string name)
    {
        CheckBox box = Shown(window, commit, name).GetVisualDescendants().OfType<CheckBox>().Single(b => b.IsVisible);
        Point at = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
    }

    private static string Root(EditorWindow window) => window.Vcs.Repository!.Root;

    private static string PathOf(EditorWindow window, string name) => Path.Combine(Root(window), name);

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(root, name), text);

    private string Git(params string[] args) => TestGit.Run(root, args);
}
