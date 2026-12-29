using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Text typed in any file and never saved is offered at the next start: after a kill and after the system's
/// shutdown, in a folder nobody trusts too, put back as one step of Undo, never over a file changed or gone since, kept for
/// the person's eyes alone, and gone once saved, undone or given up.</summary>
public sealed class UnsavedTextTests : IDisposable
{
    private const string Saved = "class Shop {\n}\n";
    private const string Typed = "class Shop {\n    int sold = 3; // Αθήνα \"quoted\"\n}\n";

    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-unsaved-"));
    private readonly string stateRoot = PathNames.Canonical(TestFolders.Create("wayfarer-unsaved-state-"));
    private readonly string shop;
    private int process = 100000;

    public UnsavedTextTests()
    {
        shop = Path.Combine(root, "Shop.java");
        File.WriteAllText(shop, Saved);
    }

    public void Dispose()
    {
        if (File.Exists(shop))
        {
            File.SetAttributes(shop, FileAttributes.Normal);
        }
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        TestFolders.Delete(root);
        TestFolders.Delete(stateRoot);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Drafts => Path.Combine(ProjectState.FolderOf(stateRoot, root), UnsavedTexts.DraftsFolder);

    /// <summary>Killed with text typed: it is offered over the file at the next start, goes back as one step of Undo, and
    /// once it is saved nothing is offered or kept. The folder is not trusted throughout.</summary>
    [AvaloniaFact]
    public async Task TextTypedIsOfferedAfterAKillAndPutBackAsOneStep()
    {
        await KilledWithAsync(Typed);
        Assert.Equal(Saved, File.ReadAllText(shop));
        Assert.DoesNotContain(Directory.GetFiles(root), f => File.ReadAllText(f).Contains("sold", StringComparison.Ordinal));
        string draft = Assert.Single(Directory.GetFiles(Drafts));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(draft));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Drafts));
        }

        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.UnsavedTextSaid is not null);
            Assert.StartsWith("Text typed in Shop.java at ", window.UnsavedTextSaid);
            window.OpenSource(shop);
            Assert.Null(window.UnsavedTextSaid);
            Banner banner = window.Splits.Active.RecoveryBanner;
            Assert.EndsWith("was not saved", banner.Said);
            Assert.Equal(Saved, Text(window));

            Click(banner, "PutUnsavedBackLink");
            Assert.Equal(Typed, Text(window));
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Null(banner.Said);
            Assert.Equal(Saved, File.ReadAllText(shop));
            // This window keeps it in the other's place at once, so a second kill takes nothing.
            await Wait.UntilAsync(() => !File.Exists(draft) && Directory.GetFiles(Drafts).Length == 1);

            window.ShownDocument!.Text.Undo();
            Assert.Equal(Saved, Text(window));
            window.ShownDocument!.Text.Redo();
            Assert.True(window.RunFromMenu(AppActions.SaveAll));
            await Wait.UntilAsync(() => !window.ShownDocument!.IsModified);
            await window.FlushUnsavedTextsAsync();
            Assert.Equal(Typed, File.ReadAllText(shop));
            Assert.Empty(Directory.GetFiles(Drafts));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A file no save could take as the system ends Wayfarer (made read-only) was lost, named in the log alone.</summary>
    [AvaloniaFact]
    public async Task TheSystemsShutdownKeepsWhatItCannotSave()
    {
        EditorWindow window = await OpenAsync();
        window.OpenSource(shop);
        File.SetAttributes(shop, FileAttributes.ReadOnly);
        Type(window, Typed);
        Shutdown(window);
        await Wait.UntilAsync(() => !window.IsVisible);
        Assert.Equal(Saved, File.ReadAllText(shop));

        EditorWindow next = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => next.RecoveredTexts.Count == 1);
            Assert.Equal(Typed, next.RecoveredTexts[0].Text);
        }
        finally
        {
            next.Close();
        }
    }

    /// <summary>What the shutdown saves is kept no more by the time it returns: the process may end there, and a text older
    /// than the file would be offered over it.</summary>
    [AvaloniaFact]
    public async Task TheSystemsShutdownLeavesNoOlderTextOfWhatItSaved()
    {
        // Autosave writes in a trusted folder alone.
        WorkspaceTrust.Trust(root);
        EditorWindow window = await OpenAsync();
        window.OpenSource(shop);
        Type(window, Typed);
        await window.FlushUnsavedTextsAsync();
        Assert.Single(Directory.GetFiles(Drafts));
        Type(window, "class More {\n}\n");
        Shutdown(window);
        Assert.Contains("class More", File.ReadAllText(shop));
        Assert.Empty(Directory.GetFiles(Drafts));
        await Wait.UntilAsync(() => !window.IsVisible);
    }

    /// <summary>The disk does not take the text put back: the one the last Wayfarer left stays there.</summary>
    [AvaloniaFact]
    public async Task PutItBackKeepsTheOldTextWhereTheDiskTakesNoNewOne()
    {
        await KilledWithAsync(Typed);
        string left = Assert.Single(Directory.GetFiles(Drafts));
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.RecoveredTexts.Count == 1);
            // A folder stands where this window would keep Shop.java's text.
            string name = Path.GetFileNameWithoutExtension(left);
            Directory.CreateDirectory(Path.Combine(Drafts, $"{name[..name.LastIndexOf('-')]}-{FileNames.Hash($"{process}-1", 8)}.json", "taken"));
            window.OpenSource(shop);
            Click(window.Splits.Active.RecoveryBanner, "PutUnsavedBackLink");
            Assert.Equal(Typed, Text(window));
            await window.PuttingBack;
            Assert.True(File.Exists(left));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Over a file changed on disk since, putting the text back would take away what came after: Compare alone.</summary>
    [AvaloniaFact]
    public async Task OverAFileChangedSincePutItBackIsNotOffered()
    {
        await KilledWithAsync(Typed);
        File.WriteAllText(shop, "class Shop { /* theirs */ }\n");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.RecoveredTexts.Count == 1);
            window.OpenSource(shop);
            Banner banner = window.Splits.Active.RecoveryBanner;
            Assert.Contains("the file changed on disk since", banner.Said);
            Assert.False(Link(banner, "PutUnsavedBackLink").IsVisible);
            Click(banner, "HideUnsavedLink");
            Assert.Null(banner.Said);
            await window.FlushUnsavedTextsAsync();
            Assert.Empty(Directory.GetFiles(Drafts));
            Assert.Equal("class Shop { /* theirs */ }\n", File.ReadAllText(shop));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A file changed on disk between the folder's opening and the click is as little written over.</summary>
    [AvaloniaFact]
    public async Task PutItBackLooksAtTheTextAgain()
    {
        await KilledWithAsync(Typed);
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.RecoveredTexts.Count == 1);
            File.WriteAllText(shop, "class Shop { /* theirs */ }\n");
            window.OpenSource(shop);
            Click(window.Splits.Active.RecoveryBanner, "PutUnsavedBackLink");
            Assert.Equal("class Shop { /* theirs */ }\n", Text(window));
            Assert.Single(window.RecoveredTexts);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A file deleted since is not made again: its text is offered to copy or compare.</summary>
    [AvaloniaFact]
    public async Task TheTextOfAFileGoneIsOfferedToCopy()
    {
        await KilledWithAsync(Typed);
        File.Delete(shop);
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.UnsavedTextSaid is not null);
            Assert.EndsWith("was not saved, and the file is gone", window.UnsavedTextSaid);
            Assert.False(Link(window.UnsavedTextBanner, "OpenUnsavedLink").IsVisible);
            Click(window.UnsavedTextBanner, "CopyUnsavedLink");
            await Wait.UntilAsync(() => window.StatusText == "Copied the text typed in Shop.java");
            Assert.False(File.Exists(shop));
            Assert.Single(window.RecoveredTexts);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A file open in a tab that is renamed is kept under the name it has, no more under the one it had.</summary>
    [AvaloniaFact]
    public async Task ARenamedFilesTextFollowsIt()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(shop);
            Type(window, Typed);
            await window.FlushUnsavedTextsAsync();
            string now = Path.Combine(root, "Store.java");
            File.Move(shop, now);
            window.ShownDocument!.Path = now;
            await window.FlushUnsavedTextsAsync();
            UnsavedText kept = Assert.Single(Reader().ReadOrphaned(Cancel));
            Assert.Equal(now, kept.Path);
            // Undone, there is nothing to keep.
            window.ShownDocument!.Text.Undo();
            await window.FlushUnsavedTextsAsync();
            Assert.Empty(Directory.GetFiles(Drafts));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Two windows (or processes) that typed in the same file each have their text offered, the newest first; one
    /// closing takes only its own; a record that does not read now is left; and one no text could be is not kept.</summary>
    [Fact]
    public async Task EachWindowsTextIsItsOwn()
    {
        string kept = ProjectState.FolderOf(stateRoot, root);
        DateTimeOffset now = new(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);
        UnsavedTexts first = new(root, kept, clock: () => now);
        UnsavedTexts second = new(root, kept, clock: () => now.AddMinutes(1));
        Assert.True(first.Keep(shop, "first\n", Saved));
        Assert.True(await second.KeepAsync(shop, "second\n", Saved));
        // This process runs, so neither is anybody else's yet.
        Assert.Empty(new UnsavedTexts(root, kept).ReadOrphaned(Cancel));
        Assert.Equal(["second\n", "first\n"], Reader().ReadOrphaned(Cancel).Select(t => t.Text));
        second.ForgetAll();
        Assert.Equal(["first\n"], Reader().ReadOrphaned(Cancel).Select(t => t.Text));
        Assert.False(first.Keep(Path.Combine(root, "Huge.txt"), new string('x', FileText.KeptLimit + 1), Saved));
        // Every character escaped is still read back.
        string escaped = new('\u0001', 4 * 1024 * 1024);
        Assert.True(second.Keep(Path.Combine(root, "Odd.txt"), escaped, Saved));
        Assert.Contains(Reader().ReadOrphaned(Cancel), t => t.Text == escaped && t.Gone);
    }

    /// <summary>A reader for whom no other process runs, as at the next start.</summary>
    private UnsavedTexts Reader() => new(root, ProjectState.FolderOf(stateRoot, root), processTag: "9-9", processStarted: _ => null);

    /// <summary>A window that ended with this typed in Shop.java and not saved, as a kill leaves it: what it kept is on disk
    /// still, though closing the window here would take it.</summary>
    private async Task KilledWithAsync(string text)
    {
        EditorWindow window = await OpenAsync();
        window.OpenSource(shop);
        Type(window, text);
        await window.FlushUnsavedTextsAsync();
        string draft = Assert.Single(Directory.GetFiles(Drafts));
        byte[] kept = File.ReadAllBytes(draft);
        window.ShownDocument!.Text.MarkSaved();
        window.Close();
        await Wait.UntilAsync(() => !window.IsVisible);
        Assert.False(File.Exists(draft));
        AtomicFile.Write(draft, kept, OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = stateRoot;
        string tag = $"{++process}-1";
        window.UnsavedTextsFactory = (folder, kept) => new UnsavedTexts(folder, kept, processTag: tag, processStarted: _ => null);
        (window.Width, window.Height) = (1000, 700);
        window.Show();
        await window.OpenWorkspaceAsync(root, Cancel);
        return window;
    }

    private static string Text(EditorWindow window) => window.ShownDocument!.Text.Snapshot.ToString();

    private static void Type(EditorWindow window, string text) =>
        window.ShownDocument!.Text.Edit([new TextEdit(0, window.ShownDocument.Text.Snapshot.Length, text)], SelectionSet.Single(0), SelectionSet.Single(0));

    private static Button Link(Banner banner, string name)
    {
        Dispatcher.UIThread.RunJobs();
        return banner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
    }

    private static void Click(Banner banner, string name) => Link(banner, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Shutdown(EditorWindow window) => UnsavedOnLeavingTests.Close(window, WindowCloseReason.OSShutdown);
}
