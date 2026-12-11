using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Bookmarks and Local History, from Passenger v0.5.2: a bookmark set on the caret's line (numbered or not), its
/// ribbon following the lines as they are edited, gone to, listed and kept with the folder; each save and change on disk
/// kept in the history outside the folder, shown beside the file now, put back as an undoable step, labelled, and pruned.</summary>
public sealed class BookmarksAndLocalHistoryTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-marks-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-marks-state-").FullName);
    private readonly string main;
    private readonly string helper;

    public BookmarksAndLocalHistoryTests()
    {
        Write("pom.xml", "<project />");
        main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    void run() {\n    }\n}\n");
        helper = Write("src/main/java/demo/Helper.java", "package demo;\n\nclass Helper {}\n");
    }

    public void Dispose()
    {
        foreach (string folder in new[] { root, state })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    [AvaloniaFact]
    public async Task ToggleBookmarkAndTheNumberedOnesMarkTheCaretsLineAndAreListedAndKeptWithTheFolder()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.False(window.RunFromMenu(AppActions.ToggleBookmark));
            window.OpenSource(main);
            Caret(window, 2);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark));
            Caret(window, 3);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark3));
            Assert.Equal([2, 3], window.Bookmarks.LinesIn(main));
            Assert.Equal('3', window.Bookmarks.Numbered('3')!.Mnemonic);
            Assert.Equal(3, window.Bookmarks.Numbered('3')!.Line);

            // The Bookmarks window lists both, the numbered one with its digit.
            window.ToolDock.Show(ToolWindowIds.Bookmarks);
            Assert.Equal(2, window.BookmarksWindow.Rows.Count);
            Assert.Null(window.BookmarksWindow.Placeholder);

            // The same digit elsewhere moves it there; toggled again where it is, it goes.
            window.OpenSource(helper);
            Caret(window, 2);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark3));
            Assert.Equal(helper, window.Bookmarks.Numbered('3')!.Path, PathNames.Comparer);
            Assert.Equal([2], window.Bookmarks.LinesIn(main));
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark3));
            Assert.Null(window.Bookmarks.Numbered('3'));
            Assert.False(window.RunFromMenu(AppActions.GoToBookmark3));
            Caret(window, 0);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark7));
        }
        finally
        {
            window.Close();
        }

        // Opened again, the folder has the bookmarks it kept.
        EditorWindow again = await OpenAsync();
        try
        {
            Assert.Equal([2], again.Bookmarks.LinesIn(main));
            Assert.Equal(helper, again.Bookmarks.Numbered('7')!.Path, PathNames.Comparer);
            Assert.True(again.RunFromMenu(AppActions.GoToBookmark7));
            Assert.Equal(helper, again.SourcePath, PathNames.Comparer);
            Assert.Equal(0, again.Editor.CaretPosition.Line);
        }
        finally
        {
            again.Close();
        }
    }

    [AvaloniaFact]
    public async Task ABookmarkFollowsItsLineAsTheFileIsEditedAndNextAndPreviousStepThroughThem()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            Caret(window, 3);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark));
            window.OpenSource(helper);
            Caret(window, 2);
            Assert.True(window.RunFromMenu(AppActions.ToggleBookmark1));

            window.OpenSource(main);
            window.Editor.Selections = SelectionSet.Single(0);
            window.Editor.Type("// one\n// two\n");
            Assert.Equal([5], window.Bookmarks.LinesIn(main));
            // A line taken away above it carries it up.
            window.Editor.Document.Edit([new TextEdit(0, "// one\n".Length, string.Empty)], window.Editor.Selections, SelectionSet.Single(0));
            Assert.Equal([4], window.Bookmarks.LinesIn(main));

            Caret(window, 0);
            Assert.True(window.RunFromMenu(AppActions.NextBookmark));
            Assert.Equal(4, window.Editor.CaretPosition.Line);
            Assert.True(window.RunFromMenu(AppActions.NextBookmark));
            Assert.Equal(helper, window.SourcePath, PathNames.Comparer);
            Assert.Equal(2, window.Editor.CaretPosition.Line);
            Assert.True(window.RunFromMenu(AppActions.PreviousBookmark));
            Assert.Equal(main, window.SourcePath, PathNames.Comparer);
            Assert.Equal(4, window.Editor.CaretPosition.Line);
            Assert.True(window.RunFromMenu(AppActions.GoToBookmark1));
            Assert.Equal(helper, window.SourcePath, PathNames.Comparer);

            // Taken away in the Bookmarks window, it goes from the file too.
            window.ToolDock.Show(ToolWindowIds.Bookmarks);
            Bookmark first = window.BookmarksWindow.Rows.First(b => PathNames.Same(b.Path, main));
            window.BookmarksWindow.Select(first);
            window.BookmarksWindow.RemoveChosen();
            Assert.Empty(window.Bookmarks.LinesIn(main));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachSaveIsKeptAndTheFilesHistoryShowsItsVersionBesideTheFileNow()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            LocalHistory history = Assert.IsType<LocalHistory>(window.LocalHistory);
            Assert.False(PathNames.Within(history.Root, root));
            window.OpenSource(main);
            await SettledAsync(history);
            Edit(window, "// first\n");
            Assert.True(window.Actions.TryExecute(EditorActions.SaveSource));
            await UntilAsync(history, () => Changes(history, main) >= 1);
            Edit(window, "// second\n");
            Assert.True(window.Actions.TryExecute(EditorActions.SaveSource));
            await UntilAsync(history, () => Changes(history, main) >= 2);

            HistoryTab tab = Assert.IsType<HistoryTab>(window.ShowLocalHistory(main));
            await tab.LoadAsync();
            Assert.Equal(["Change", "Change"], tab.Rows.Take(2).Select(r => r.Title));
            // The newest row's version is the text before its save, beside the file now.
            Assert.Same(tab.Rows[0], tab.Selected);
            Assert.NotNull(tab.Diff);
            Assert.StartsWith("// first\npackage", tab.Diff!.Left.Document.Snapshot.ToString());
            Assert.Same(window.ShownDocument!.Text, tab.Diff.Right.Document);
            Assert.Equal(["Main.java"], window.LocalHistoryWindow.Titles);

            // Searching by content keeps the versions holding the text.
            tab.FilterText = "second";
            await UntilAsync(history, () => tab.Rows.Count == 0);
            Assert.Equal("No matching activity in Main.java detected", tab.Placeholder);
            tab.FilterText = string.Empty;
            await UntilAsync(history, () => tab.Rows.Count >= 2);

            // Show History again goes back to its tab; the folder closed takes the tabs.
            Assert.Same(tab, window.ShowLocalHistory(main));
            Assert.Null(window.ShowLocalHistory(Path.GetTempPath()));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AChangeMadeElsewhereIsKeptAsAnExternalChangeAndALabelInTheProjectsHistory()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            LocalHistory history = window.LocalHistory!;
            window.OpenSource(helper);
            await SettledAsync(history);
            window.OpenSource(main);
            File.WriteAllText(helper, "package demo;\n\nclass Helper { int changed; }\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Name == LocalHistory.ExternalChange && PathNames.Same(e.Path!, helper)));
            history.Label("Before the refactoring");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Label));

            HistoryTab project = Assert.IsType<HistoryTab>(window.ShowLocalHistory(root));
            await project.LoadAsync();
            Assert.True(project.IsFolder);
            Assert.Equal("Before the refactoring", project.Rows[0].Title);
            Assert.True(project.Rows[0].IsLabel);
            HistoryRow external = project.Rows.First(r => r.Title == LocalHistory.ExternalChange);
            project.Select(external);
            await UntilAsync(history, () => project.Files.Count == 1);
            Assert.Equal(helper, project.Files[0].Path, PathNames.Comparer);

            // Recent Changes lists the sets, the newest first.
            RecentChangesPopup popup = Assert.IsType<RecentChangesPopup>(await window.ShowRecentChangesAsync());
            Assert.Equal("Before the refactoring", popup.Rows[0].Title);
            Assert.Contains(popup.Rows, r => r.Title == LocalHistory.ExternalChange);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RevertPutsAnOpenFileBackAsOneUndoableStepAndAClosedFileOnDisk()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            LocalHistory history = window.LocalHistory!;
            window.OpenSource(main);
            await SettledAsync(history);
            string original = File.ReadAllText(main);
            Edit(window, "// edited\n");
            Assert.True(window.Actions.TryExecute(EditorActions.SaveSource));
            await UntilAsync(history, () => Changes(history, main) >= 1);

            HistoryTab tab = window.ShowLocalHistory(main)!;
            await tab.LoadAsync();
            Assert.Null(tab.WhyNotRevert);
            await tab.RevertAsync();
            Assert.Equal(original, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(original, File.ReadAllText(main));
            Assert.False(window.ShownDocument!.IsModified);
            // The revert is its own change set, named for when it went back to.
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Name?.StartsWith("Revert to ", StringComparison.Ordinal) == true));
            // One Undo takes it back, and writes the file again.
            Assert.NotNull(window.Editor.Document.Undo());
            Assert.StartsWith("// edited\n", window.Editor.Document.Snapshot.ToString());
            Assert.StartsWith("// edited\n", File.ReadAllText(main));

            // A file not open is written as it was.
            window.OpenSource(helper);
            await SettledAsync(history);
            string helperText = File.ReadAllText(helper);
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            File.WriteAllText(helper, "package demo;\n\nclass Helper { int gone; }\n");
            await UntilAsync(history, () => Changes(history, helper) >= 1);
            HistoryTab closed = window.ShowLocalHistory(helper)!;
            await closed.LoadAsync();
            await closed.RevertAsync();
            Assert.Equal(helperText, File.ReadAllText(helper));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PutLabelAsksForANameAndTheActionsNeedAFolder()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Show();
        try
        {
            Assert.False(window.RunFromMenu(AppActions.ShowProjectHistory));
            Assert.False(window.RunFromMenu(AppActions.PutLabel));
            Assert.False(window.RunFromMenu(AppActions.RecentChanges));
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            NamePopup popup = Assert.IsType<NamePopup>(window.ShowPutLabel());
            Assert.NotNull(popup);
            Assert.True(window.RunFromMenu(AppActions.ShowProjectHistory));
            Assert.NotNull(window.LocalHistoryWindow.Shown);
            Assert.True(window.LocalHistoryWindow.Shown!.IsFolder);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task TheHistoryIsPrunedToTheDaysOfActivityItKeepsAndAPauseCountsForNothing()
    {
        DateTimeOffset now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        HistoryKeeping keeping = new(Days: 2) { Clock = () => now };
        LocalHistory history = LocalHistory.Open(root, state, keeping);
        try
        {
            // A label a week before, then a pause of days, which counts for nothing: it stays with what came after it.
            history.Label("Before the holiday");
            await DrainedAsync(history);
            now = now.AddDays(7);
            // Then six days of work, a label every 6 hours.
            for (int step = 0; step < 24; step++)
            {
                history.Label($"Step {step}");
                await DrainedAsync(history);
                now = now.AddHours(6);
            }
            // Pruned once a day as it records, as well as as it opens.
            Assert.InRange(history.Snapshot().Events.Count, 7, 12);
        }
        finally
        {
            history.Release();
        }

        // Opened again, only the last 2 days of activity are kept: some 8 labels, the newest last.
        LocalHistory again = LocalHistory.Open(root, state, keeping);
        try
        {
            await DrainedAsync(again);
            string[] kept = [.. again.Snapshot().Events.Select(e => e.Name!)];
            Assert.InRange(kept.Length, 7, 9);
            Assert.Equal("Step 23", kept[^1]);
            Assert.DoesNotContain("Step 0", kept);
            Assert.DoesNotContain("Before the holiday", kept);
        }
        finally
        {
            again.Release();
        }
    }

    [Fact]
    public async Task AHolidayKeepsWhatCameBeforeIt()
    {
        DateTimeOffset now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        HistoryKeeping keeping = new(Days: 2) { Clock = () => now };
        LocalHistory history = LocalHistory.Open(root, state, keeping);
        try
        {
            history.Label("Before the holiday");
            await DrainedAsync(history);
            // Ten days away, then an hour's work: far less than 2 days of activity in all.
            now = now.AddDays(10);
            history.Label("Back");
            await DrainedAsync(history);
        }
        finally
        {
            history.Release();
        }
        LocalHistory again = LocalHistory.Open(root, state, keeping);
        try
        {
            await DrainedAsync(again);
            Assert.Equal(["Before the holiday", "Back"], again.Snapshot().Events.Select(e => e.Name!));
        }
        finally
        {
            again.Release();
        }
    }

    [AvaloniaFact]
    public async Task RevertingAFilesMakingLeavesItWithUnsavedEditsOrAFolderInItsPlaceAndAnExplorerDeleteKeepsAFileNeverOpened()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            LocalHistory history = window.LocalHistory!;
            // A file made in the folder, then opened and edited without a save.
            string made = Write("src/main/java/demo/Made.java", "package demo;\n\nclass Made {}\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Created && PathNames.Same(e.Path!, made)));
            window.OpenSource(made);
            Edit(window, "// unsaved\n");
            HistoryTab tab = window.ShowLocalHistory(made)!;
            await tab.LoadAsync();
            HistoryRow making = tab.Rows.Last();
            Assert.Null(making.Version);
            tab.Select(making);
            await tab.RevertAsync();
            Assert.True(File.Exists(made));
            Assert.StartsWith("// unsaved\n", window.Editor.Document.Snapshot.ToString());
            Assert.Contains("it has unsaved changes", window.StatusText);

            // A folder standing where a file was made is no file to delete.
            string other = Write("src/main/java/demo/Gone.java", "package demo;\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Created && PathNames.Same(e.Path!, other)));
            File.Delete(other);
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "Inside.txt"), "kept");
            Assert.Equal("Not reverted: Gone.java: a folder stands where the file was", await window.RevertAsync([(other, null)], "Revert"));
            Assert.True(File.Exists(Path.Combine(other, "Inside.txt")));

            // A file never opened nor changed, deleted in the Explorer, keeps its content to put back.
            string text = File.ReadAllText(helper);
            Assert.True(await window.DeleteAsync([helper]));
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Deleted && PathNames.Same(e.Path!, helper)));
            HistoryEvent deleted = history.Snapshot().Events.Last(e => e.Kind == HistoryKind.Deleted && PathNames.Same(e.Path!, helper));
            Assert.Equal(text, System.Text.Encoding.UTF8.GetString(history.Content(deleted.Before!)!));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task OverlappingCallsNameOnlyTheirOwnSavesInTheHistory()
    {
        string a = Write("src/A.java", "a\n");
        string b = Write("src/B.java", "b\n");
        string c = Write("src/C.java", "c\n");
        LocalHistory history = LocalHistory.Open(root, state, new HistoryKeeping());
        try
        {
            foreach (string path in new[] { a, b, c })
            {
                history.Looked(path, File.ReadAllBytes(path));
            }
            await DrainedAsync(history);

            Task first = Task.Run(async () =>
            {
                using (history.During("agent-one"))
                {
                    await Task.Delay(300, TestContext.Current.CancellationToken);
                    FileText.Save(a, "a changed\n", System.Text.Encoding.UTF8, bom: false);
                }
            }, TestContext.Current.CancellationToken);
            await Task.Delay(60, TestContext.Current.CancellationToken);
            using (history.During("agent-two"))
            {
                FileText.Save(b, "b changed\n", System.Text.Encoding.UTF8, bom: false);
            }
            // A save by nobody (as a person's own) while the first call is still under way.
            FileText.Save(c, "c changed\n", System.Text.Encoding.UTF8, bom: false);
            await first;
            await DrainedAsync(history);

            HistoryEvent Changed(string path) =>
                history.Snapshot().Events.Last(e => e.Kind == HistoryKind.Changed && PathNames.Same(e.Path!, path));
            Assert.Equal("agent-one", Changed(a).Name);
            Assert.Equal("agent-two", Changed(b).Name);
            Assert.Null(Changed(c).Name);
        }
        finally
        {
            history.Release();
        }
    }

    [AvaloniaFact]
    public async Task ARevertThroughALinkOutOfTheFolderIsRefusedACancelledOneWritesNothingAndAStaleWorkspaceOneIsRefused()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            LocalHistory history = window.LocalHistory!;
            string target = Write("src/main/java/demo/Linked.java", "package demo;\n\nclass Linked {}\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => PathNames.Same(e.Path!, target) && e.After is not null));
            string before = history.Snapshot().Events.First(e => PathNames.Same(e.Path!, target) && e.After is not null).After!;
            File.WriteAllText(target, "changed\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Changed && PathNames.Same(e.Path!, target)));

            // The file replaced by a link out of the folder: reverting through it writes nothing outside.
            string outsideFolder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-history-outside-").FullName);
            string outside = Path.Combine(outsideFolder, "Outside.java");
            File.WriteAllText(outside, "outside\n");
            File.Delete(target);
            File.CreateSymbolicLink(target, outside);
            string? refused = await window.RevertAsync([(target, before)], "Revert");
            Assert.Contains("leads outside", refused, StringComparison.Ordinal);
            Assert.Equal("outside\n", File.ReadAllText(outside));

            // A cancelled revert writes nothing.
            string other = Write("src/main/java/demo/Other.java", "package demo;\n\nclass Other {}\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => PathNames.Same(e.Path!, other) && e.After is not null));
            string otherBefore = history.Snapshot().Events.First(e => PathNames.Same(e.Path!, other) && e.After is not null).After!;
            File.WriteAllText(other, "other changed\n");
            await UntilAsync(history, () => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Changed && PathNames.Same(e.Path!, other)));
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => window.RevertAsync([(other, otherBefore)], "Revert", cancelled.Token));
            Assert.Equal("other changed\n", File.ReadAllText(other));

            // A revert bound to the workspace it started in stands down once the folder has changed.
            ProjectSession startedSession = window.Session!;
            long startedGeneration = window.WorkspaceGeneration;
            string second = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-history-second-").FullName);
            File.WriteAllText(Path.Combine(second, "pom.xml"), "<project />\n");
            await window.OpenWorkspaceAsync(second, TestContext.Current.CancellationToken);
            string? stale = await window.RevertAsync([(other, otherBefore)], "Revert", default, startedSession, startedGeneration);
            Assert.Contains("open folder changed", stale, StringComparison.Ordinal);
            Assert.Equal("other changed\n", File.ReadAllText(other));
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void AFoldersRowIsOneASetEvenWhereItsEventsLieApart()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        string a = Path.Combine(root, "A.java"), b = Path.Combine(root, "B.java");
        HistoryEvent[] events =
        [
            new(1, now, HistoryKind.Changed, a, null, "h1", "h2", "Revert to 10:00"),
            new(2, now, HistoryKind.Label, null, null, null, null, "Between"),
            new(1, now, HistoryKind.Deleted, b, null, "h3", null, "Revert to 10:00"),
        ];
        IReadOnlyList<HistoryRow> rows = HistoryRows.OfFolder(events, root);
        Assert.Equal(["Revert to 10:00", "Between"], rows.Select(r => r.Title));
        Assert.Equal(2, rows[0].Files.Count);
    }

    private static int Changes(LocalHistory history, string path) =>
        history.Snapshot().Events.Count(e => e.Kind == HistoryKind.Changed && PathNames.Same(e.Path!, path));

    private static void Caret(EditorWindow window, int line) =>
        window.Editor.Selections = SelectionSet.Single(window.Editor.Document.Snapshot.GetLineStart(line));

    private static void Edit(EditorWindow window, string text)
    {
        window.Editor.Selections = SelectionSet.Single(0);
        window.Editor.Type(text);
    }

    /// <summary>What the history was asked to record written, the window's jobs run meanwhile.</summary>
    private static Task SettledAsync(LocalHistory history) => UntilAsync(history, () => !history.IsRecording);

    private static async Task DrainedAsync(LocalHistory history)
    {
        for (int i = 0; i < 200 && history.IsRecording; i++)
        {
            await Task.Delay(25);
        }
        Assert.False(history.IsRecording);
    }

    private static async Task UntilAsync(LocalHistory history, Func<bool> done)
    {
        for (int i = 0; i < 400; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (!history.IsRecording && done())
            {
                return;
            }
            await Task.Delay(25);
        }
        Assert.True(done());
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return PathNames.Canonical(path);
    }
}
