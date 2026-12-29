using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using static WayfarerWanderer.Tests.Passenger054PortTests;

namespace WayfarerWanderer.Tests;

/// <summary>The open folder gone from disk: left for the Welcome screen once a second look finds it gone too, its unsaved
/// files kept open to be saved elsewhere, and the repository's other worktrees offered in place of a removed one.</summary>
public sealed class FolderGoneTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-folder-gone-");
    private readonly StateStore kept;
    private readonly StateStore? before = EditorApplication.State;
    private readonly TimeSpan comesBack = EditorWindow.FolderComesBack;
    private readonly List<string> trusted = [];

    public FolderGoneTests()
    {
        kept = StateStore.Open(Path.Combine(root, "state"));
        KeepState(kept);
        EditorWindow.FolderComesBack = TimeSpan.FromMilliseconds(50);
    }

    public void Dispose()
    {
        EditorWindow.FolderComesBack = comesBack;
        foreach (string folder in trusted)
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
        }
        KeepState(before);
        kept.Release();
        TestFolders.Delete(root);
    }

    private static void KeepState(StateStore? store) =>
        typeof(EditorApplication).GetProperty(nameof(EditorApplication.State), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, store);

    /// <summary>A folder with one file, trusted, so opening it asks nothing.</summary>
    private string Project(string name)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "first\n");
        WorkspaceTrust.Trust(folder);
        trusted.Add(folder);
        return folder;
    }

    private static async Task<EditorWindow> OpenAsync(string folder)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Autosaves = true;
        window.Show();
        await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        return window;
    }

    private static OpenDocument Typed(EditorWindow window, string path, string text)
    {
        window.OpenSource(path);
        OpenDocument document = window.ShownFile!;
        document.Text.Edit([new TextEdit(0, 0, text)], SelectionSet.Single(0), SelectionSet.Single(0));
        Assert.True(document.IsModified);
        return document;
    }

    private static Task LeftAsync(EditorWindow window) => Wait.UntilAsync(() => window.Session is null && window.Welcome.Left is not null, "left the folder gone");

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderDeletedOrMovedIsLeftForTheWelcomeScreenThatSaysSo(bool moved)
    {
        string folder = Project("shop");
        EditorWindow window = await OpenAsync(folder);
        try
        {
            window.OpenSource(Path.Combine(folder, "notes.txt"));
            if (moved)
            {
                Directory.Move(folder, folder + "-moved");
            }
            else
            {
                Directory.Delete(folder, recursive: true);
            }
            await LeftAsync(window);
            Assert.True(window.Welcome.IsVisible);
            Assert.Contains("shop no longer exists", window.Welcome.Left);
            Assert.Equal(window.Welcome.Left, window.StatusText);
            Assert.Empty(window.Welcome.Offered);
            Assert.Null(window.KeptUnsavedSaid);
            Assert.Null(window.ShownFile);
            Assert.Equal("Wayfarer Wanderer", window.Title);
            // The folder has no build, which was said: nothing is left to try again.
            Assert.False(window.ImportBanner.IsVisible);
            // Not reopened by the next start, and marked in the list.
            Assert.False(kept.Recent.Value.Folders[folder].Open);
            await window.LookAtRecentAsync();
            Assert.True(Assert.Single(window.Welcome.Rows).Missing);
            Assert.False(Directory.Exists(folder));

            // Another opened, it is said no more.
            await window.OpenWorkspaceAsync(Project("ledger"), TestContext.Current.CancellationToken);
            Assert.Null(window.Welcome.Left);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFolderBackAMomentLaterStaysOpenAndIsWatchedAgain()
    {
        EditorWindow.FolderComesBack = TimeSpan.FromSeconds(1);
        string folder = Project("shop");
        EditorWindow window = await OpenAsync(folder);
        try
        {
            ProjectSession session = window.Session!;
            string file = Path.Combine(folder, "notes.txt");
            window.OpenSource(file);
            Directory.Move(folder, folder + "-aside");
            await Wait.UntilAsync(() => window.AwaitsFolder, "found it gone");
            Directory.Move(folder + "-aside", folder);
            await Wait.UntilAsync(() => !window.AwaitsFolder, "looked again");
            Assert.Same(session, window.Session);
            Assert.Null(window.Welcome.Left);
            Assert.Equal(file, window.ShownFile?.Path);

            // The watch made anew hears it go for good.
            EditorWindow.FolderComesBack = TimeSpan.FromMilliseconds(50);
            Directory.Delete(folder, recursive: true);
            await LeftAsync(window);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileWithChangesStaysOpenAndIsSavedElsewhere()
    {
        string folder = Project("shop");
        string saved = Path.Combine(folder, "saved.txt");
        File.WriteAllText(saved, "kept nowhere\n");
        string elsewhere = Path.Combine(root, "rescued.txt");
        EditorWindow window = await OpenAsync(folder);
        try
        {
            window.OpenSource(saved);
            OpenDocument document = Typed(window, Path.Combine(folder, "notes.txt"), "typed ");
            Directory.Delete(folder, recursive: true);
            await LeftAsync(window);
            // Open still, alone, over the Welcome screen, and written nowhere by an autosave.
            Assert.Same(document, window.ShownFile);
            Assert.True(document.IsModified);
            Assert.Null(window.FindOpenDocument(saved));
            Assert.False(window.Welcome.IsVisible);
            Assert.Contains("A file still open here has changes that were not saved", window.KeptUnsavedSaid);
            window.Autosave();
            Assert.False(Directory.Exists(folder));
            Assert.True(document.IsModified);
            // Its tab does not close over changes that can be saved nowhere.
            Assert.False(window.CloseTab(document));
            Assert.Contains("no longer exists", window.StatusText);

            window.PickSaveElsewhere = _ => Task.FromResult<string?>(null);
            await window.SaveElsewhereAsync();
            Assert.Same(document, window.ShownFile);

            window.PickSaveElsewhere = _ => Task.FromResult<string?>(elsewhere);
            await window.SaveElsewhereAsync();
            Assert.Equal("typed first\n", File.ReadAllText(elsewhere));
            Assert.Equal(elsewhere, window.ShownFile?.Path);
            Assert.False(window.ShownFile!.IsModified);
            Assert.Null(window.KeptUnsavedSaid);
            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CloseWithoutSavingAsksAndTakesOneFileAtATime()
    {
        string folder = Project("shop");
        File.WriteAllText(Path.Combine(folder, "other.txt"), "other\n");
        EditorWindow window = await OpenAsync(folder);
        try
        {
            Typed(window, Path.Combine(folder, "notes.txt"), "typed ");
            Typed(window, Path.Combine(folder, "other.txt"), "typed ");
            Directory.Delete(folder, recursive: true);
            await LeftAsync(window);
            Assert.Contains("2 files still open here", window.KeptUnsavedSaid);
            Assert.Equal("other.txt", window.ShownFile?.Name);

            window.CloseKeptAnswer = () => Task.FromResult(false);
            await window.CloseKeptAsync();
            Assert.Contains("2 files still open here", window.KeptUnsavedSaid);

            window.CloseKeptAnswer = () => Task.FromResult(true);
            await window.CloseKeptAsync();
            Assert.Equal("notes.txt", window.ShownFile?.Name);
            Assert.Contains("A file still open here", window.KeptUnsavedSaid);
            await window.CloseKeptAsync();
            Assert.Null(window.ShownFile);
            Assert.Null(window.KeptUnsavedSaid);
            Assert.True(window.Welcome.IsVisible);
            // On a page too short for all of it, why the folder was left is what shows.
            window.Height = 420;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(window.Welcome.LeftAt!.Value, 0, window.Welcome.Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Opening another folder over a file kept asks about it as about any unsaved file; Save All cannot save it, says
    /// why and leaves it.</summary>
    [AvaloniaFact]
    public async Task OpeningAnotherFolderAsksAboutTheFileKept()
    {
        string folder = Project("shop");
        string next = Project("ledger");
        EditorWindow window = await OpenAsync(folder);
        try
        {
            OpenDocument document = Typed(window, Path.Combine(folder, "notes.txt"), "typed ");
            Directory.Delete(folder, recursive: true);
            await LeftAsync(window);
            UnsavedChoice choice = UnsavedChoice.SaveAll;
            window.UnsavedChangesPromptRunner = _ => Task.FromResult(choice);
            await window.OpenWorkspaceInteractiveAsync(next, TestContext.Current.CancellationToken);
            Assert.Null(window.Session);
            Assert.Same(document, window.ShownFile);
            Assert.StartsWith("notes.txt could not be saved: ", window.StatusText);

            choice = UnsavedChoice.DontSave;
            await window.OpenWorkspaceInteractiveAsync(next, TestContext.Current.CancellationToken);
            Assert.Equal(next, window.Session?.Root);
            Assert.Null(window.KeptUnsavedSaid);
            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A save still on its way to the disk as the folder goes went nowhere: its file is kept as unsaved.</summary>
    [AvaloniaFact]
    public async Task AFileWhoseSaveWasStillLandingIsKept()
    {
        string folder = Project("shop");
        EditorWindow window = await OpenAsync(folder);
        TaskCompletionSource<Exception?> landing = new();
        try
        {
            OpenDocument document = Typed(window, Path.Combine(folder, "notes.txt"), "typed ");
            window.LandingOverride = _ => landing.Task;
            window.Autosave();
            Assert.False(document.IsModified);
            Directory.Delete(folder, recursive: true);
            await LeftAsync(window);
            Assert.Same(document, window.ShownFile);
            Assert.True(document.IsModified);
            Assert.NotNull(window.KeptUnsavedSaid);
        }
        finally
        {
            landing.TrySetResult(null);
            // Unsaved still, it is asked about as the window closes.
            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARemovedWorktreeOffersTheRepositorysOthersMainFirst()
    {
        (string main, string side, string state, string trash) = await RepoWithSideAsync();
        string third = side + "-third";
        EditorWindow? window = null;
        try
        {
            GitIn(main, "worktree", "add", "-q", "-b", "third", third);
            WorkspaceTrust.Trust(side);
            trusted.Add(side);
            window = await OpenRepoWindowAsync(side, state);
            GitIn(main, "worktree", "remove", "--force", side);
            await LeftAsync(window);
            Assert.Equal($"The worktree {Path.GetFileName(side)} is gone: {App.Shell.Welcome.RecentRow.Home(side)} no longer exists", window.Welcome.Left);
            await Wait.UntilAsync(() => window.Welcome.Offered.Count > 0, "offered the others");
            Assert.Equal([main, third], window.Welcome.Offered.Select(row => PathNames.Canonical(row.Worktree.Folder)));
            // Open Worktree… offers them too, though no folder is open.
            WorktreesPopup popup = (await window.ShowWorktreesAsync())!;
            Assert.Equal(["main", "third"], popup.Rows.Select(row => row.Label));

            window.OpenWorktree(window.Welcome.Offered[0].Worktree.Folder, newWindow: false);
            await Wait.UntilAsync(() => window.Session is not null, "opened the main worktree");
            Assert.Equal(main, window.Session!.Root);
            Assert.Empty(window.Welcome.Offered);
            await window.WorkspaceOpened;
        }
        finally
        {
            window?.Close();
            CleanRepo(main, side, trash, state);
            TestFolders.Delete(third);
        }
    }
}
