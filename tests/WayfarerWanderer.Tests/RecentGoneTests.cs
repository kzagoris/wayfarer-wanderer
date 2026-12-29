using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Welcome;
using static WayfarerWanderer.Tests.Passenger054PortTests;

namespace WayfarerWanderer.Tests;

/// <summary>Recent folders gone from disk: marked alike in every list, removed together, those of a removed worktree
/// forgotten, and one gone neither opened nor reopened as Wayfarer starts.</summary>
public sealed class RecentGoneTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-recent-gone-");
    private readonly StateStore kept;
    private readonly StateStore? before = EditorApplication.State;

    public RecentGoneTests()
    {
        kept = StateStore.Open(Path.Combine(root, "state"));
        KeepState(kept);
    }

    public void Dispose()
    {
        KeepState(before);
        kept.Release();
        TestFolders.Delete(root);
    }

    private static void KeepState(StateStore? store) =>
        typeof(EditorApplication).GetProperty(nameof(EditorApplication.State), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, store);

    private string Made(params string[] below) => Directory.CreateDirectory(Path.Combine([root, .. below])).FullName;

    /// <summary>Kept as opened one after another, the last the newest.</summary>
    private void Recent(params (string Path, bool Open)[] folders)
    {
        RecentFoldersState recent = new();
        DateTimeOffset at = DateTimeOffset.UtcNow.AddHours(-1);
        foreach ((string path, bool open) in folders)
        {
            at = at.AddMinutes(1);
            recent = recent.Opened(path, Path.GetFileName(path), at);
            recent = open ? recent : recent.Closed(path);
        }
        kept.Recent.Set(recent);
    }

    [AvaloniaFact]
    public async Task OneGoneIsMarkedInEveryListAndRemoveMissingTakesThemOffTogether()
    {
        string here = Made("a", "shop");
        string alike = Path.Combine(root, "b", "shop");
        string gone = Path.Combine(root, "ledger");
        Recent((gone, false), (alike, false), (here, false));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.LookAtRecentAsync();
            Assert.Equal([(here, false), (alike, true), (gone, true)], window.Welcome.Rows.Select(row => (row.Path, row.Missing)));
            // Named alike, each says which it is; the others go by their names alone.
            Assert.All(window.Welcome.Rows.Take(2), row => Assert.StartsWith("shop – ", row.Title));
            Assert.NotEqual(window.Welcome.Rows[0].Title, window.Welcome.Rows[1].Title);
            Assert.Equal("ledger (missing)", window.Welcome.Rows[2].Line);
            Assert.Equal("Folder", window.Welcome.Rows[0].Kind);
            Assert.True(window.Welcome.RemoveMissingButton.IsVisible);

            window.Welcome.RemoveMissingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal([here], kept.Recent.Value.Folders.Keys);
            Assert.Equal("shop", Assert.Single(window.Welcome.Rows).Title);
            Assert.False(window.Welcome.RemoveMissingButton.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OneBackOnDiskIsNoLongerMarked()
    {
        string away = Path.Combine(root, "away");
        Recent((away, false));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.LookAtRecentAsync();
            Assert.True(Assert.Single(window.Welcome.Rows).Missing);
            Made("away");
            await window.LookAtRecentAsync();
            Assert.False(Assert.Single(window.Welcome.Rows).Missing);
            Assert.False(window.Welcome.RemoveMissingButton.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpeningOneGoneSaysSoAndOpensNothing()
    {
        string gone = Path.Combine(root, "gone");
        Recent((gone, false));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenRecent(gone);
            await Wait.UntilAsync(() => window.Welcome.Notice is not null, "said that it is gone");
            Assert.Contains("no longer exists: it was moved or deleted", window.Welcome.Notice);
            Assert.Equal(window.Welcome.Notice, window.StatusText);
            Assert.Null(window.Session);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStartReopensTheNewestStillThereAndSaysWhichIsGone()
    {
        string there = Made("there");
        string gone = Path.Combine(root, "gone");
        Recent((there, true), (gone, true));
        // Not trusted, it would ask first.
        WorkspaceTrust.Trust(there);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // StillOpen gives the oldest first: the start asks from the newest.
            Task reopening = window.ReopenLastAsync();
            Assert.False(window.Welcome.IsVisible);
            await reopening;
            Assert.Equal(there, window.Session?.Root);
            Assert.Contains("gone was not reopened", window.Welcome.Notice);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(there));
        }
    }

    [AvaloniaFact]
    public async Task AStartWithAllGoneShowsTheWelcomeScreen()
    {
        Recent((Path.Combine(root, "gone"), true));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.ReopenLastAsync();
            Assert.Null(window.Session);
            Assert.True(window.Welcome.IsVisible);
            Assert.Contains("gone was not reopened", window.Welcome.Notice);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARemovedWorktreeIsForgottenAndOneOnlyAwayIsKept()
    {
        (string main, string side, string state, string trash) = await RepoWithSideAsync();
        string away = side + "-away";
        EditorWindow? window = null;
        try
        {
            GitIn(main, "worktree", "add", "-q", "-b", "away", away);
            Recent((main, false), (side, false), (away, false));
            window = EditorApplication.CreateWindow(null);
            window.Show();
            await window.LookAtRecentAsync();
            Assert.Equal(side, kept.Recent.Value.Folders[side].Worktree);
            Assert.Null(kept.Recent.Value.Folders[main].Worktree);
            Assert.NotNull(kept.Recent.Value.Folders[main].Repository);

            GitIn(main, "worktree", "remove", "--force", side);
            // Its folder gone while Git still lists it, as on a drive unplugged.
            Directory.Delete(away, recursive: true);
            await window.LookAtRecentAsync();
            Assert.Equal([away, main], window.Welcome.Rows.Select(row => row.Path));
            Assert.True(window.Welcome.Rows[0].Missing);
        }
        finally
        {
            window?.Close();
            CleanRepo(main, side, trash, state);
        }
    }

    // The store the class opens is the window's thread's.
    [AvaloniaFact]
    public void AWorktreeAWindowHasOpenIsNotForgotten()
    {
        RecentFoldersState recent = new RecentFoldersState().Opened("/work/open", "open", DateTimeOffset.UtcNow).Opened("/work/closed", "closed", DateTimeOffset.UtcNow).Closed("/work/closed");
        RecentStanding removed = new(Missing: true, "/work/shop/.git", "/work", Removed: true);
        RecentFoldersState found = recent.Found(new Dictionary<string, RecentStanding> { ["/work/open"] = removed, ["/work/closed"] = removed });
        Assert.Equal(["/work/open"], found.Folders.Keys);
        Assert.Same(found, found.Found(new Dictionary<string, RecentStanding> { ["/work/open"] = removed }));
    }
}
