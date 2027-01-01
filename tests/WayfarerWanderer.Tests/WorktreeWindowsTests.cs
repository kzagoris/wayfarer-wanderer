using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Welcome;
using WayfarerWanderer.App.Shell.Workspace;
using static WayfarerWanderer.Tests.Passenger054PortTests;

namespace WayfarerWanderer.Tests;

/// <summary>Worktrees across windows, each a process of its own: the order and marks of Open Worktree…, the window on a
/// worktree brought forward when another Wayfarer asks, and <c>--worktree NAME</c>.</summary>
public sealed class WorktreeWindowsTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Top = PathNames.Canonical(Path.Combine(Path.GetTempPath(), "wayfarer-unit-shop"));

    private static WorktreeInfo Tree(string below, bool main = false) => new(below.Length == 0 ? Top : Path.Combine(Top, below), "0285f32", null, main);

    private static WorktreeRow Row(string name, DateTimeOffset? used, bool here = false) => new(name, name, Tree(name), here, Used: used);

    private static string Order(params WorktreeRow[] rows) => string.Join(", ", WorktreeRow.Ordered(rows).Select(r => r.Label));

    [Fact]
    public void ThisWindowsRowIsFirstThenTheLastUsedThenThoseWithNoTimeInGitsOrder()
    {
        Assert.Equal("here, new, old", Order(Row("old", Noon.AddHours(-2)), Row("new", Noon), Row("here", Noon.AddDays(-9), here: true)));
        Assert.Equal("new, old, main, unread", Order(Row("main", null), Row("old", Noon.AddHours(-2)), Row("unread", null), Row("new", Noon)));
        Assert.Equal("later, b, a, c", Order(Row("b", Noon), Row("a", Noon), Row("later", Noon.AddMinutes(1)), Row("c", Noon)));
    }

    [Fact]
    public void AWorktreeOpensOnTheSameFolderInItButNeverThroughALinkOutOfIt()
    {
        string made = TestFolders.Create("wayfarer-wt-same-");
        try
        {
            string folder = PathNames.Canonical(made);
            string top = Path.Combine(folder, "shop"), side = Path.Combine(folder, "side"), outside = Path.Combine(folder, "outside");
            foreach (string each in new[] { Path.Combine(top, "app"), Path.Combine(top, "lib"), Path.Combine(side, "app"), outside })
            {
                Directory.CreateDirectory(each);
            }
            Assert.Equal(Path.Combine(side, "app"), EditorWindow.SameInWorktree(Path.Combine(top, "app"), top, side));
            Assert.Equal(side, EditorWindow.SameInWorktree(Path.Combine(top, "lib"), top, side));
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(Path.Combine(side, "lib"), outside);
                Assert.Equal(side, EditorWindow.SameInWorktree(Path.Combine(top, "lib"), top, side));
            }
        }
        finally
        {
            Directory.Delete(made, recursive: true);
        }
    }

    [Fact]
    public void AnOpeningCountsForTheDeepestWorktreeHoldingItAndTheLatestWins()
    {
        WorktreeInfo main = Tree("", main: true);
        WorktreeInfo nested = Tree(Path.Combine("worktrees", "feature"));
        IReadOnlyDictionary<WorktreeInfo, DateTimeOffset> opened = WorktreeRow.LastOpened([main, nested],
        [
            new(Path.Combine(nested.Folder, "app"), Noon),
            new(nested.Folder, Noon.AddHours(-3)),
            new(Path.Combine(Top, "app"), Noon.AddHours(-1)),
        ]);
        Assert.Equal(Noon, opened[nested]);
        Assert.Equal(Noon.AddHours(-1), opened[main]);
        Assert.Empty(WorktreeRow.LastOpened([main], [new(Top + "-other", Noon), new(Path.GetDirectoryName(Top)!, Noon)]));
    }

    /// <summary>A worktree's lock held as another process holds it.</summary>
    private static FileStream HeldAsElsewhere(string worktree, string state)
    {
        string path = OpenWorktrees.LockPathFor(worktree, state);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    /// <summary>Looking whether a worktree is open elsewhere neither makes its lock nor takes away one that is held.</summary>
    [Fact]
    public void LookingLeavesTheLockAsItWas()
    {
        string state = TestFolders.Create("wayfarer-wt-state-");
        try
        {
            Assert.False(OpenWorktrees.HeldElsewhere(Top, state));
            Assert.False(File.Exists(OpenWorktrees.LockPathFor(Top, state)));
            using (HeldAsElsewhere(Top, state))
            {
                Assert.True(OpenWorktrees.HeldElsewhere(Top, state));
                Assert.True(OpenWorktrees.HeldElsewhere(Top, state));
                Assert.True(File.Exists(OpenWorktrees.LockPathFor(Top, state)));
            }
            Assert.False(OpenWorktrees.HeldElsewhere(Top, state));
        }
        finally
        {
            TestFolders.Delete(state);
        }
    }

    /// <summary>Open Worktree… marks the one another process shows; chosen, it is asked forward, and where nothing answers
    /// that is said, no window opens and the request is taken back.</summary>
    [AvaloniaFact]
    public async Task AWorktreeOpenElsewhereIsMarkedAndNeverOpenedTwice()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        string third = side + "-3";
        GitIn(root, "worktree", "add", "-q", "-b", "third", third);
        List<string> started = [];
        Func<string, Task<string?>> was = EditorWindow.StartWindow;
        TimeSpan limit = OpenWorktrees.AskLimit;
        EditorWindow.StartWindow = folder =>
        {
            started.Add(folder);
            return Task.FromResult<string?>(null);
        };
        OpenWorktrees.AskLimit = TimeSpan.FromMilliseconds(200);
        EditorWindow? window = null;
        FileStream? held = null;
        try
        {
            window = await OpenRepoWindowAsync(root, state);
            held = HeldAsElsewhere(side, state);
            WorktreesPopup popup = (await window.ShowWorktreesAsync())!;
            Assert.True(popup.Rows[0].Here);
            WorktreeRow marked = Assert.Single(popup.Rows, r => r.Elsewhere);
            Assert.Equal("side-check", marked.Worktree.BranchName);
            Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
            {
                using WriteableBitmap? frame = window.CaptureRenderedFrame();
                frame!.Save(Path.Combine(folder, "worktrees.png"), PngBitmapEncoderOptions.Default);
            }

            window.OpenWorktree(side, newWindow: true);
            await Wait.UntilAsync(() => window.StatusText == OpenWorktrees.DidNotCome(side), "said that it did not come");
            Assert.Empty(started);
            Assert.False(File.Exists(OpenWorktrees.AskPathFor(side, state)));

            held.Dispose();
            held = null;
            window.OpenWorktree(side, newWindow: true);
            await Wait.UntilAsync(() => started.Count == 1, "opened once it is free");
            Assert.Equal([side], started);
        }
        finally
        {
            EditorWindow.StartWindow = was;
            OpenWorktrees.AskLimit = limit;
            held?.Dispose();
            window?.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(side));
            CleanRepo(root, side, trash, state);
            TestFolders.Delete(third);
        }
    }

    /// <summary>The real program, started in the repository with <c>--worktree</c> for the worktree this process's window
    /// shows: it asks that window for the file at the caret, and ends without a window of its own. It has no display to open
    /// one on, so it would fail rather than show one.</summary>
    [AvaloniaFact]
    public async Task AnotherWayfarerBringsTheWindowForwardWithTheFile()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        WorkspaceTrust.Trust(side);
        EditorWindow? window = null;
        try
        {
            window = await OpenRepoWindowAsync(side, state);
            (int code, string error) = await StartedAsync(root, state, "--worktree", "side-check", "--file", "Main.java", "--caret", "1:7");
            Assert.True(code == 0, $"exit {code}: {error}");
            await Wait.UntilAsync(() => window.Editor.CaretPosition == new TextPosition(0, 6), "file opened at the caret");
            Assert.Equal(Path.Combine(side, "Main.java"), window.SourcePath);
            Assert.False(File.Exists(OpenWorktrees.AskPathFor(side, state)));

            (code, error) = await StartedAsync(root, state, "--worktree", "nonesuch");
            Assert.Equal(2, code);
            Assert.Contains("no worktree of the repository has the branch or folder 'nonesuch'", error, StringComparison.Ordinal);
            Assert.Contains("side-check", error, StringComparison.Ordinal);
        }
        finally
        {
            window?.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(side));
            CleanRepo(root, side, trash, state);
        }
    }

    private static async Task<(int Code, string Error)> StartedAsync(string from, string state, params string[] arguments)
    {
        string program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App");
        ProcessStartInfo start = new(program, arguments) { WorkingDirectory = from, RedirectStandardError = true, RedirectStandardOutput = true };
        start.Environment[StateStore.Variable] = state;
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        try
        {
            // The UI thread stays free, as the window answers on it.
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        await output;
        return (process.ExitCode, await error);
    }

    /// <summary>A branch is found before another worktree's folder of that name; the folder opened is the recent one's at
    /// the same path in the worktree, where it has one.</summary>
    [Fact]
    public async Task AWorktreeIsFoundByBranchThenFolderAndOpensWhereTheRecentFolderWas()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        string sideName = Path.GetFileName(side);
        string third = side + "-3";
        try
        {
            // The third's branch is named as the side's folder is.
            GitIn(root, "worktree", "add", "-q", "-b", sideName, third);
            Assert.Equal(third, WorktreeLaunch.Find(sideName, root, state).Folder);
            Assert.Equal(third, WorktreeLaunch.Find(Path.GetFileName(third), side, state).Folder);
            WorktreeLaunch.Found found = WorktreeLaunch.Find("side-check", root, state);
            Assert.Equal((side, side), (found.Folder, found.Opens));
            Assert.Equal(PathNames.Canonical(Path.Combine(root, ".git")), PathNames.Canonical(found.Repository));

            string app = Path.Combine(root, "app");
            Directory.CreateDirectory(app);
            new StateDocument<RecentFoldersState>(Path.Combine(state, StateStore.RecentFile)).ChangeNow(r => r.Opened(app, "app", Noon));
            Assert.Equal(side, WorktreeLaunch.Find("side-check", root, state).Opens);
            Directory.CreateDirectory(Path.Combine(side, "app"));
            Assert.Equal(Path.Combine(side, "app"), WorktreeLaunch.Find("side-check", root, state).Opens);

            Assert.Contains("is in none", Assert.Throws<FormatException>(() => WorktreeLaunch.Find("main", state, state)).Message, StringComparison.Ordinal);
        }
        finally
        {
            CleanRepo(root, side, trash, state);
            TestFolders.Delete(third);
        }
    }

    [Fact]
    public void TheFlagTakesANameAndNoOtherPlaceToOpen()
    {
        string folder = Path.GetTempPath();
        Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--worktree"]));
        Assert.Contains("takes no folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse([folder, "--worktree", "side"])).Message, StringComparison.Ordinal);
        foreach (string other in new[] { "--new-window", "--mcp", "--mcp-attach", "--headless" })
        {
            string said = Assert.Throws<FormatException>(() => LaunchArguments.Parse([other, "--worktree", "side"])).Message;
            Assert.Contains(other, said, StringComparison.Ordinal);
        }
    }

    /// <summary>A worktree opened as one is trusted where its repository is, and not where it is not.</summary>
    [AvaloniaFact]
    public async Task AWorktreeIsTrustedAsItsRepositoryIs()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        string repository = Path.Combine(root, ".git");
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            window.TrustAsRepository(side, repository);
            Assert.False(WorkspaceTrust.Trusts(side));
            WorkspaceTrust.Trust(root);
            // A no to the worktree itself stands, whatever its repository is.
            WorkspaceTrust.Decline(side);
            window.TrustAsRepository(side, repository);
            Assert.False(WorkspaceTrust.Trusts(side));
            WorkspaceTrust.Forget(side);
            window.TrustAsRepository(side, repository);
            Assert.True(WorkspaceTrust.Trusts(side));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(side));
            CleanRepo(root, side, trash, state);
        }
    }
}
