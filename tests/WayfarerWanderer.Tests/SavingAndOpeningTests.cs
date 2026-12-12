using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Saving and opening against the races between them: autosave saving at once through the Save path
/// (real typing and its undo and redo across a save, a tab's closing and a move saving or following, a disk
/// copy that cannot be read as text, the untrusted-folder check by canonical path, a closing window's autosave
/// off), a save still landing on Windows leaving its file modified when it never lands, and the unsaved
/// question guarding every reset of the open files (the folder already open, standalone files, a set changed
/// while it stood, autosave held while it stands, Don't Save writing nothing, one interactive open at a time,
/// cancellation rechecked before the reset); the idle save restarted by keys, pointer presses and Settings,
/// its per-file handler let go of at the file's closing; and an agent refused over unsaved files, standalone
/// or edited while its trust question stood.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SavingAndOpeningTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-saving-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-saving-state-").FullName);
    private readonly string folderA;
    private readonly string folderB;
    private readonly string folderC;

    public SavingAndOpeningTests()
    {
        folderA = Path.Combine(root, "a");
        folderB = Path.Combine(root, "b");
        folderC = Path.Combine(root, "c");
        foreach (string folder in new[] { folderA, folderB, folderC })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project />\n");
        }
    }

    public void Dispose()
    {
        foreach (string folder in new[] { folderA, folderB, folderC, Path.Combine(root, "real") })
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
        }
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

    private async Task<EditorWindow> OpenWindowAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        if (folder is not null)
        {
            window.TrustAndKeep(folder);
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        }
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private string WriteIn(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static OpenDocument OpenFile(EditorWindow window, string path)
    {
        window.OpenSource(path);
        Dispatcher.UIThread.RunJobs();
        return window.ShownDocument!;
    }

    private static void Edit(EditorWindow window, string inserted)
    {
        TextDocument document = window.Editor.Document;
        document.Edit([new TextEdit(0, 0, inserted)], window.Editor.Selections, window.Editor.Selections);
    }

    private static async Task Await(Task task) =>
        await task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

    private static async Task<T> Await<T>(Task<T> task) =>
        await task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

    private static void Close(EditorWindow window)
    {
        window.SettingsKept.Update(_ => new AppSettings());
        window.Close();
    }

    // Autosave through the Save path, with real typing across it.

    [AvaloniaFact]
    public async Task TypingAcrossAnAutosaveUndoesAndRedoesRight()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenFile(window, path);

            // Real typing, so the two letters coalesce into one undo step: the save between them lies inside
            // that step, where no undo or redo stops, and redoing must not lose the second letter.
            window.Editor.Type("a");
            Assert.Equal("anotes\n", window.Editor.Document.Snapshot.ToString());
            Assert.True(window.ShownDocument!.IsModified);

            window.Autosave();
            Assert.Equal("anotes\n", File.ReadAllText(path));
            Assert.False(window.ShownDocument!.IsModified);

            window.Editor.Type("b");
            Assert.Equal("abnotes\n", window.Editor.Document.Snapshot.ToString());
            Assert.True(window.ShownDocument!.IsModified);

            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.Undo));
            Assert.Equal("notes\n", window.Editor.Document.Snapshot.ToString());
            Assert.True(window.ShownDocument!.IsModified);

            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.Redo));
            Assert.Equal("abnotes\n", window.Editor.Document.Snapshot.ToString());
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Equal("anotes\n", File.ReadAllText(path));

            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            Assert.Equal("abnotes\n", File.ReadAllText(path));
            Assert.False(window.ShownDocument!.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingAModifiedTabSavesItThroughTheSavePath()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// A\n");

            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            Assert.Equal("// A\nnotes\n", File.ReadAllText(path));
            Assert.Null(window.SourcePath);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task MovingAModifiedFileKeepsItsEditsAtItsNewPath()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            string path = WriteIn(root, "Notes.txt", "notes\n");
            string moved = Path.Combine(root, "Moved.txt");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// A\n");
            Edit(window, "// B\n");
            object? refused = typeof(EditorWindow)
                .GetMethod("MoveOnDisk", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [path, moved]);
            Assert.Null(refused);
            Assert.Equal(moved, open.Path);

            // The moved file keeps the text it had on disk at the move, the editor's newer text still
            // modified at its new path; an autosave then writes there and puts nothing back at the old path.
            Assert.False(File.Exists(path));
            Assert.Equal("notes\n", File.ReadAllText(moved));
            Assert.True(open.IsModified);
            Assert.Equal("// B\n// A\nnotes\n", open.Text.Snapshot.ToString());

            window.Autosave();
            Assert.Equal("// B\n// A\nnotes\n", File.ReadAllText(moved));
            Assert.False(File.Exists(path));
            Assert.False(open.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task AutosaveRefusesAFileThatCannotBeReadAsText()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// mine\n");
            byte[] binary = [0x01, 0x00, 0x02, 0x03];
            File.WriteAllBytes(path, binary);

            window.Autosave();

            Assert.Equal(binary, File.ReadAllBytes(path));
            Assert.True(open.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task AutosaveDoesNotWriteThroughASymlinkedUntrustedFolder()
    {
        string real = Path.Combine(root, "real");
        Directory.CreateDirectory(real);
        string link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, real);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(PathNames.Canonical(real)));

        EditorWindow window = await OpenWindowAsync();
        try
        {
            await window.OpenWorkspaceAsync(link, TestContext.Current.CancellationToken);
            Assert.NotNull(window.Session);
            Assert.False(window.Session!.IsTrusted);

            window.Autosaves = true;
            string path = WriteIn(real, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, PathNames.Canonical(path));
            Edit(window, "// mine\n");

            window.Autosave();

            // The session's root is spelled through the link, the file reached by its real path: canonical
            // paths still put the file in the untrusted folder.
            Assert.Equal("notes\n", File.ReadAllText(path));
            Assert.True(open.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheWindowTurnsAutosaveOff()
    {
        EditorWindow window = await OpenWindowAsync();
        window.Autosaves = true;
        string path = WriteIn(root, "Notes.txt", "notes\n");
        OpenFile(window, path);
        Edit(window, "// A\n");

        window.Close();
        Assert.False(window.Autosaves);
        window.Autosave();
        Assert.Equal("notes\n", File.ReadAllText(path));
    }

    [AvaloniaFact]
    public async Task AFailedDeferredWriteLeavesTheDocumentModifiedAndSaysSo()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// mine\n");

            // On Windows a save another program holds its file against lands later, off this thread; its
            // landing is stood in for here, as Linux lands every save at once and has no landing to fail.
            TaskCompletionSource<Exception?> landing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.LandingOverride = _ => landing.Task;
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            Assert.Equal("// mine\nnotes\n", File.ReadAllText(path));
            Assert.False(open.IsModified);

            landing.SetResult(new IOException("another program holds the file"));
            for (int i = 0; i < 200 && !open.IsModified; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.True(open.IsModified);
            Assert.Contains("Notes.txt could not be saved", window.StatusText ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(true, false, "B")]
    [InlineData(false, false, "A")]
    [InlineData(false, true, "C")]
    [InlineData(true, true, "C")]
    public async Task TwoSavesLandingInARowLeaveTheSavedTextTheFileReallyHolds(bool firstLands, bool secondLands, string holds)
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            string path = WriteIn(root, "Notes.txt", "A");
            OpenDocument open = OpenFile(window, path);
            TaskCompletionSource<Exception?>[] landings = [new(), new()];
            int save = 0;
            window.LandingOverride = _ => landings[save++].Task;
            foreach (string text in new[] { "B", "C" })
            {
                open.Text.Edit([new TextEdit(0, 1, text)], SelectionSet.Single(0), SelectionSet.Single(0));
                Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            }

            landings[0].SetResult(firstLands ? null : new IOException("held"));
            landings[1].SetResult(secondLands ? null : new IOException("held"));
            await Await(open.Landing);

            Assert.Equal(holds, open.Text.Saved.ToString());
            Assert.Equal(!secondLands, open.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task SaveAllWhoseWriteNeverLandsAsksAgainRatherThanLettingTheFileGo()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// mine\n");
            ProjectSession? before = window.Session;
            window.OpenProjectPromptRunner = _ => Task.FromResult<OpenProjectWhere?>(OpenProjectWhere.ThisWindow);
            window.TrustAndKeep(folderB);
            TaskCompletionSource<Exception?> landing = new();
            window.LandingOverride = _ => landing.Task;
            int asked = 0;
            window.UnsavedChangesPromptRunner = _ =>
                Task.FromResult(++asked == 1 ? UnsavedChoice.SaveAll : UnsavedChoice.Cancel);

            Task<bool> opening = window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, asked);
            Assert.False(opening.IsCompleted);
            landing.SetResult(new IOException("held"));

            Assert.False(await Await(opening));
            Assert.Equal(2, asked);
            Assert.Same(before, window.Session);
            Assert.True(open.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    // The unsaved question guarding the reset.

    [AvaloniaFact]
    public async Task ReopeningTheSameFolderAsksAboutUnsavedFiles()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// mine\n");
            ProjectSession? before = window.Session;
            window.OpenProjectPromptRunner = _ => throw new InvalidOperationException("asked where");

            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.Cancel);
            Assert.False(await Await(window.OpenWorkspaceInteractiveAsync(folderA, TestContext.Current.CancellationToken)));
            Assert.Same(before, window.Session);
            Assert.True(window.ShownDocument!.IsModified);

            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
            Assert.True(await Await(window.OpenWorkspaceInteractiveAsync(folderA, TestContext.Current.CancellationToken)));
            Assert.NotSame(before, window.Session);
            Assert.Null(window.SourcePath);
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task OpeningAFolderOverStandaloneFilesAsksAboutUnsavedFiles()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.TrustAndKeep(folderB);
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// mine\n");
            window.OpenProjectPromptRunner = _ => throw new InvalidOperationException("asked where");

            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.Cancel);
            Assert.False(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));
            Assert.Null(window.Session);
            Assert.True(window.ShownDocument!.IsModified);

            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
            Assert.True(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));
            Assert.True(PathNames.Same(window.Session!.Root, folderB));
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task AFileChangedWhileTheUnsavedQuestionStandsIsAskedAboutAgain()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// first\n");

            int asked = 0;
            window.UnsavedChangesPromptRunner = _ =>
            {
                asked++;
                if (asked == 1)
                {
                    Edit(window, "// second\n");
                    return Task.FromResult(UnsavedChoice.DontSave);
                }
                return Task.FromResult(UnsavedChoice.Cancel);
            };
            Assert.False(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));

            Assert.Equal(2, asked);
            Assert.True(PathNames.Same(window.Session!.Root, folderA));
            Assert.Equal("// second\n// first\nnotes\n", open.Text.Snapshot.ToString());
            Assert.True(open.IsModified);
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task AutosaveIsHeldWhileTheUnsavedQuestionStands()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// mine\n");

            string? duringQuestion = null;
            window.UnsavedChangesPromptRunner = _ =>
            {
                window.Autosave();
                duringQuestion = File.ReadAllText(path);
                return Task.FromResult(UnsavedChoice.Cancel);
            };
            Assert.False(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));
            Assert.Equal("notes\n", duringQuestion);
            Assert.True(window.ShownDocument!.IsModified);

            // The hold lifted with the question: autosave saves again.
            window.Autosave();
            Assert.Equal("// mine\nnotes\n", File.ReadAllText(path));
            Assert.False(window.ShownDocument!.IsModified);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task DontSaveWithTwoModifiedFilesWritesNeitherWithAutosaveTriggeredWhileTheQuestionStands()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            string first = WriteIn(folderA, "First.txt", "first\n");
            string second = WriteIn(folderA, "Second.txt", "second\n");
            OpenFile(window, first);
            Edit(window, "// one\n");
            OpenFile(window, second);
            Edit(window, "// two\n");

            string[]? duringQuestion = null;
            window.UnsavedChangesPromptRunner = _ =>
            {
                window.Autosave();
                duringQuestion = [File.ReadAllText(first), File.ReadAllText(second)];
                return Task.FromResult(UnsavedChoice.DontSave);
            };
            Assert.True(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));

            Assert.Equal(["first\n", "second\n"], duringQuestion!);
            Assert.Equal(["first\n", "second\n"], [File.ReadAllText(first), File.ReadAllText(second)]);
            Assert.True(PathNames.Same(window.Session!.Root, folderB));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task ASecondInteractiveOpenIsRefusedWhileOneIsRunning()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folderB));
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int prompts = 0;
            window.TrustPromptRunner = async _ =>
            {
                prompts++;
                entered.TrySetResult();
                await gate.Task;
                return ProjectTrustDecision.Cancel;
            };
            Task<bool> first = window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken);
            await Await(entered.Task);

            Assert.False(await Await(window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken)));
            Assert.Equal(1, prompts);
            Assert.Contains("already opening", window.StatusText, StringComparison.Ordinal);

            gate.TrySetResult();
            Assert.False(await Await(first));
            Assert.True(PathNames.Same(window.Session!.Root, folderA));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task CancellingWhileTheUnsavedQuestionStandsOpensNothing()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// mine\n");
            ProjectSession? before = window.Session;

            using CancellationTokenSource cancel = new();
            window.UnsavedChangesPromptRunner = _ =>
            {
                cancel.Cancel();
                return Task.FromResult(UnsavedChoice.DontSave);
            };
            bool opened = true;
            try
            {
                opened = await Await(window.OpenWorkspaceInteractiveAsync(folderB, cancel.Token));
            }
            catch (OperationCanceledException)
            {
                opened = false;
            }

            Assert.False(opened);
            Assert.Same(before, window.Session);
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }

    // The idle save's restart.

    private static void StopIdleSave(EditorWindow window) =>
        ((DispatcherTimer)typeof(EditorWindow).GetField("idleSave", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!).Stop();

    [AvaloniaFact]
    public async Task TheIdleSaveRestartsOnSettingsKeysAndPointerPressesAndLetsGoOfClosedFiles()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { SaveWhenIdle = true, IdleSeconds = 30 });
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenDocument open = OpenFile(window, path);
            Edit(window, "// mine\n");
            Assert.True(window.IdleSaveRunning);
            Assert.Equal(TimeSpan.FromSeconds(30), window.IdleSaveInterval);

            // A changed interval reschedules the running wait.
            window.SettingsKept.Update(s => s with { IdleSeconds = 5 });
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IdleSaveRunning);
            Assert.Equal(TimeSpan.FromSeconds(5), window.IdleSaveInterval);

            // Turning idle save off stops it; on again starts it for the still-modified file.
            window.SettingsKept.Update(s => s with { SaveWhenIdle = false });
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IdleSaveRunning);
            window.SettingsKept.Update(s => s with { SaveWhenIdle = true });
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IdleSaveRunning);

            // A key in the window restarts the wait (the timer stopped by hand, the file still modified).
            StopIdleSave(window);
            Assert.False(window.IdleSaveRunning);
            window.Editor.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.A,
                Source = window.Editor,
            });
            Assert.True(window.IdleSaveRunning);

            // A pointer press in the window restarts it too.
            StopIdleSave(window);
            Assert.False(window.IdleSaveRunning);
            window.MouseDown(new Point(5, 5), MouseButton.Left);
            Assert.True(window.IdleSaveRunning);

            // The closed file's handler went with it: editing its text after its tab closed (another file's
            // edit keeping the timer stopped by hand) does not restart the wait.
            Assert.True(window.CloseTab(open));
            string second = WriteIn(root, "Second.txt", "second\n");
            OpenFile(window, second);
            Edit(window, "// mine\n");
            StopIdleSave(window);
            Assert.False(window.IdleSaveRunning);
            open.Text.Edit([new TextEdit(0, 0, "// closed\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.False(window.IdleSaveRunning);
        }
        finally
        {
            Close(window);
        }
    }

    // An agent's open over standalone files.

    [AvaloniaFact]
    public async Task AnAgentsOpenRefusesOverStandaloneUnsavedFiles()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            string path = WriteIn(root, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Edit(window, "// mine\n");
            Assert.Null(window.Session);

            AgentConnection agent = new(CancellationToken.None, attached: false);
            Assert.NotNull(window.UnsavedForAgent(folderB));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                window.OpenForAgentAsync(folderB, agent, TestContext.Current.CancellationToken));
            Assert.Null(window.Session);
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentsOpenEditedWhileItsTrustQuestionStoodIsRefused()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folderB));
            ProjectSession? before = window.Session;
            string path = WriteIn(folderA, "Notes.txt", "notes\n");
            OpenFile(window, path);
            Assert.False(window.ShownDocument!.IsModified);

            // The file is clean when the agent's open begins and edited while its trust question stands:
            // checked again where the open commits, the open is refused and the edit stays where it was.
            window.TrustPromptRunner = _ =>
            {
                Edit(window, "// mine\n");
                return Task.FromResult(ProjectTrustDecision.TrustProject);
            };
            AgentConnection agent = new(CancellationToken.None, attached: false);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                window.OpenForAgentAsync(folderB, agent, TestContext.Current.CancellationToken));
            Assert.Same(before, window.Session);
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Equal("notes\n", File.ReadAllText(path));
        }
        finally
        {
            Close(window);
        }
    }
}
