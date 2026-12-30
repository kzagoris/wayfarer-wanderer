using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

/// <summary>Unsaved changes before a project or a window goes: Close Project, a window's close, Exit, the system's Quit and
/// Restart to Update each ask Save All, Don't Save or Cancel before anything is let go of, every window before the first
/// closes; a save for a leave never writes over another program's change; and the system's shutdown, which waits for no
/// answer, saves what autosave may.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class UnsavedOnLeavingTests : IDisposable
{
    private const string Typed = "// mine\n";

    private readonly string root = TestFolders.Create("wayfarer-leaving-");
    private readonly string state = TestFolders.Create("wayfarer-leaving-state-");
    private readonly string folderA;
    private readonly string folderB;
    private readonly List<TaskCompletionSource<UnsavedChoice>> unanswered = [];
    private StateStore? kept;

    public UnsavedOnLeavingTests()
    {
        folderA = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
        folderB = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
        foreach (string folder in new[] { folderA, folderB })
        {
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project />\n");
            File.WriteAllText(Path.Combine(folder, "Notes.txt"), "notes\n");
            File.WriteAllText(Path.Combine(folder, "Other.txt"), "other\n");
        }
    }

    public void Dispose()
    {
        // A quit a failed test left asking would shut out every later test's.
        foreach (TaskCompletionSource<UnsavedChoice> answer in unanswered)
        {
            answer.TrySetResult(UnsavedChoice.Cancel);
        }
        Dispatcher.UIThread.RunJobs();
        SystemEnd.Forget();
        EditorWindow.WindowsInstead = null;
        EditorWindow.ForgetUpdates();
        KeepState(null);
        kept?.Release();
        foreach (string folder in new[] { folderA, folderB })
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
        }
        foreach (string folder in new[] { root, state })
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

    // Close Project and the window's close, each answer.

    public enum Way
    {
        Project,
        Window,
    }

    [AvaloniaTheory]
    [InlineData(Way.Project, UnsavedChoice.SaveAll)]
    [InlineData(Way.Project, UnsavedChoice.DontSave)]
    [InlineData(Way.Project, UnsavedChoice.Cancel)]
    [InlineData(Way.Window, UnsavedChoice.SaveAll)]
    [InlineData(Way.Window, UnsavedChoice.DontSave)]
    [InlineData(Way.Window, UnsavedChoice.Cancel)]
    public async Task LeavingAsksOnceAndDoesAsAnswered(Way way, UnsavedChoice choice)
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument open = EditNotes(window, folderA);
        ProjectSession? session = window.Session;
        List<string> asked = Answer(window, choice);

        await LeaveAsync(window, way, goes: choice != UnsavedChoice.Cancel);

        string before = way == Way.Project ? "before closing a?" : "before closing this window?";
        Assert.Equal([$"Notes.txt has unsaved changes. Save it {before}"], asked);
        Assert.Equal(choice == UnsavedChoice.SaveAll ? Typed + "notes\n" : "notes\n", Notes(folderA));
        if (choice == UnsavedChoice.Cancel)
        {
            Assert.Same(session, window.Session);
            Assert.True(open.IsModified);
            Assert.Same(open, window.ShownDocument);
            // Nothing was let go of: autosave still writes it.
            window.Autosaves = true;
            window.Autosave();
            Assert.Equal(Typed + "notes\n", Notes(folderA));
        }
        else
        {
            Assert.Null(window.Session);
            Assert.Equal(way == Way.Project, window.IsVisible);
        }
    }

    [AvaloniaTheory]
    [InlineData(Way.Project)]
    [InlineData(Way.Window)]
    public async Task NothingModifiedAsksNothing(Way way)
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenNotes(window, folderA);
        List<string> asked = Answer(window, UnsavedChoice.Cancel);
        await LeaveAsync(window, way, goes: true);
        Assert.Empty(asked);
    }

    [AvaloniaTheory]
    [InlineData(Way.Project)]
    [InlineData(Way.Window)]
    public async Task AWindowNobodyIsAtAsksNothingAndGoesOn(Way way)
    {
        EditorWindow window = await OpenAsync(folderA);
        EditNotes(window, folderA);
        await LeaveAsync(window, way, goes: true);
        Assert.Equal("notes\n", Notes(folderA));
    }

    [AvaloniaTheory]
    [InlineData(Way.Project)]
    [InlineData(Way.Window)]
    public async Task AFileEditedWhileTheQuestionStandsIsAskedAboutAgain(Way way)
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument open = EditNotes(window, folderA);
        int asked = 0;
        window.UnsavedChangesPromptRunner = _ =>
        {
            if (++asked == 1)
            {
                Type(open, "// more\n");
                return Task.FromResult(UnsavedChoice.DontSave);
            }
            return Task.FromResult(UnsavedChoice.Cancel);
        };
        await LeaveAsync(window, way, goes: false);
        Assert.Equal(2, asked);
        Assert.Equal("// more\n" + Typed + "notes\n", open.Text.Snapshot.ToString());
        Assert.True(open.IsModified);
        Assert.NotNull(window.Session);
    }

    [AvaloniaTheory]
    [InlineData(Way.Project, "read-only")]
    [InlineData(Way.Project, "changed")]
    [InlineData(Way.Project, "deleted")]
    [InlineData(Way.Window, "read-only")]
    [InlineData(Way.Window, "changed")]
    [InlineData(Way.Window, "deleted")]
    public async Task AFileThatCannotBeSavedKeepsItOpenAndIsNamed(Way way, string what)
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument open = EditNotes(window, folderA);
        string path = open.Path;
        string other = Path.Combine(folderA, "Other.txt");
        window.OpenSource(other);
        Type(window.ShownDocument!, Typed);
        switch (what)
        {
            case "read-only": File.SetAttributes(path, FileAttributes.ReadOnly); break;
            case "changed": File.WriteAllText(path, "theirs\n"); break;
            default: File.Delete(path); break;
        }
        try
        {
            Answer(window, UnsavedChoice.SaveAll);
            await LeaveAsync(window, way, goes: false);

            Assert.True(open.IsModified);
            Assert.NotNull(window.Session);
            Assert.Contains("Notes.txt", window.StatusText, StringComparison.Ordinal);
            Assert.EndsWith(way == Way.Project ? "a was not closed" : "the window was not closed", window.StatusText, StringComparison.Ordinal);
            if (what != "read-only")
            {
                Assert.Contains("changed on disk", window.StatusText, StringComparison.Ordinal);
                Assert.Equal(what == "changed" ? "theirs\n" : null, File.Exists(path) ? File.ReadAllText(path) : null);
                // Nothing at all is written where one of them may not be.
                Assert.Equal("other\n", File.ReadAllText(other));
            }

            // Don't Save goes on, writing nothing.
            Answer(window, UnsavedChoice.DontSave);
            await LeaveAsync(window, way, goes: true);
            if (what == "changed")
            {
                Assert.Equal("theirs\n", File.ReadAllText(path));
            }
        }
        finally
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }
    }

    [AvaloniaFact]
    public async Task OpeningAFolderNeverSavesOverAnotherProgramsChangeEither()
    {
        EditorWindow window = await OpenAsync(folderA);
        window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
        window.TrustAndKeep(folderB);
        OpenDocument open = EditNotes(window, folderA);
        File.WriteAllText(open.Path, "theirs\n");
        Answer(window, UnsavedChoice.SaveAll);
        Assert.False(await window.OpenWorkspaceInteractiveAsync(folderB, Cancel));
        Assert.Equal("theirs\n", File.ReadAllText(open.Path));
        Assert.True(open.IsModified);
        Assert.EndsWith("b was not opened", window.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ASecondCloseOrAnOpenIsRefusedWhileCloseProjectAsks()
    {
        EditorWindow window = await OpenAsync(folderA);
        window.TrustAndKeep(folderB);
        EditNotes(window, folderA);
        TaskCompletionSource<UnsavedChoice> answer = new();
        int asked = 0;
        window.UnsavedChangesPromptRunner = _ =>
        {
            asked++;
            return answer.Task;
        };
        Task closing = window.CloseProjectAsync();
        Assert.NotNull(window.AskingUnsaved);

        await window.CloseProjectAsync();
        Assert.Contains("already closing", window.StatusText, StringComparison.Ordinal);
        Assert.False(await window.OpenWorkspaceInteractiveAsync(folderB, Cancel));
        Assert.Contains("this open was not started", window.StatusText, StringComparison.Ordinal);
        // The window's own close waits on the question that stands.
        window.Close();
        Assert.True(window.IsVisible);
        Assert.Equal(1, asked);

        answer.SetResult(UnsavedChoice.DontSave);
        await closing;
        Assert.Null(window.Session);
        Assert.Equal("notes\n", Notes(folderA));
    }

    [AvaloniaTheory]
    [InlineData(Way.Project)]
    [InlineData(Way.Window)]
    public async Task TheDialogItselfAsksWhereThePersonsStateIsKept(Way way)
    {
        EditorWindow window = await OpenAsync(folderA);
        window.SettingsKept.Update(s => s with { ConfirmBeforeClosing = ConfirmClosing.Never });
        OpenDocument open = EditNotes(window, folderA);
        KeepState(kept = StateStore.Open(Path.Combine(state, "kept")));
        foreach (bool save in new[] { false, true })
        {
            Task leaving = way == Way.Project ? window.CloseProjectAsync() : Task.CompletedTask;
            if (way == Way.Window)
            {
                window.Close();
            }
            UnsavedChangesDialog dialog = Assert.Single(window.OwnedWindows.OfType<UnsavedChangesDialog>());
            Assert.Same(dialog, window.AskingUnsaved);
            if (!save)
            {
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            else
            {
                dialog.SaveAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await leaving;
            await SettleAsync();
            Assert.Equal(!save, open.IsModified);
            Assert.Equal(save ? Typed + "notes\n" : "notes\n", Notes(folderA));
        }
        await Wait.UntilAsync(() => window.Session is null && window.IsVisible == (way == Way.Project));
    }

    // Files only a diff has open.

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileOnlyADiffHasOpenIsSavedFirstAndAskedAboutOnlyWhereItCannotBe(bool changedOnDisk)
    {
        EditorWindow window = await OpenAsync(folderA);
        window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Window });
        string notes = Path.Combine(folderA, "Notes.txt");
        DiffWindow diff = (await window.CompareFilesAsync(Path.Combine(folderA, "Other.txt"), notes))!;
        diff.View.Right.Document.Edit([new TextEdit(0, 0, Typed)], diff.View.Right.Selections, diff.View.Right.Selections);
        if (changedOnDisk)
        {
            File.WriteAllText(notes, "theirs\n");
        }
        List<string> asked = Answer(window, UnsavedChoice.Cancel);
        if (!changedOnDisk)
        {
            await LeaveAsync(window, Way.Window, goes: true);
            Assert.Empty(asked);
            Assert.Equal(Typed + "notes\n", Notes(folderA));
            return;
        }
        await LeaveAsync(window, Way.Window, goes: false);
        Assert.Single(asked);
        Assert.True(diff.IsVisible);
        Assert.Equal("theirs\n", Notes(folderA));

        // Don't Save: the diff closing with the window writes nothing either.
        Answer(window, UnsavedChoice.DontSave);
        await LeaveAsync(window, Way.Window, goes: true);
        Assert.Equal("theirs\n", Notes(folderA));
    }

    // A save still landing (Windows).

    [AvaloniaFact]
    public async Task AWindowWaitsForASaveStillLandingAndAsksWhereItNeverDoes()
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument open = EditNotes(window, folderA);
        TaskCompletionSource<Exception?> landing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.LandingOverride = _ => landing.Task;
        Assert.Null(window.Actions.Registry.Run(AppActions.Save));
        Assert.False(open.IsModified);
        List<string> asked = Answer(window, UnsavedChoice.Cancel);

        window.Close();
        await SettleAsync();
        Assert.True(window.IsVisible);
        Assert.NotNull(window.Session);
        Assert.Empty(asked);

        landing.SetResult(new IOException("held"));
        await Wait.UntilAsync(() => asked.Count == 1);
        await SettleAsync();
        Assert.True(window.IsVisible);
        Assert.True(open.IsModified);

        window.LandingOverride = null;
        // What the save stood in for never did on Windows: here it was written, and the file is put back as it was.
        File.WriteAllText(open.Path, "notes\n");
        Answer(window, UnsavedChoice.SaveAll);
        await LeaveAsync(window, Way.Window, goes: true);
        Assert.Equal(Typed + "notes\n", Notes(folderA));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileClosedWhileItsSaveLandsIsAskedAboutWhereItNeverDoes(bool inADiff)
    {
        EditorWindow window = await OpenAsync(folderA);
        TaskCompletionSource<Exception?> landing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.LandingOverride = _ => landing.Task;
        Action close = await EditAsync(window, folderA, inADiff);
        if (!inADiff)
        {
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
        }
        List<string> asked = Answer(window, UnsavedChoice.Cancel);

        window.Close();
        await SettleAsync();
        Assert.Empty(asked);
        close();
        await SettleAsync();
        Assert.True(window.IsVisible);

        landing.SetResult(new IOException("held"));
        await Wait.UntilAsync(() => asked.Count == 1 || !window.IsVisible);
        await SettleAsync();
        Assert.Single(asked);
        Assert.True(window.IsVisible);
        // Cancelled, it is back in a tab with its edits.
        Assert.Equal(Path.Combine(folderA, "Notes.txt"), window.ShownDocument?.Path);
        Assert.True(window.ShownDocument!.IsModified);
        Assert.Contains("Notes.txt stays open", window.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AFileClosedDuringALeaveGivenUpIsLetGoOfWhereNothingIsUnsaved()
    {
        EditorWindow window = await OpenAsync(folderA);
        EditNotes(window, folderA);
        window.OpenSource(Path.Combine(folderA, "Other.txt"));
        OpenDocument other = window.ShownDocument!;
        TaskCompletionSource<UnsavedChoice> answer = new();
        window.UnsavedChangesPromptRunner = _ => answer.Task;
        window.Close();
        Assert.True(window.CloseTab(other));
        answer.SetResult(UnsavedChoice.Cancel);
        await SettleAsync();
        Assert.True(window.IsVisible);
        Assert.Null(window.FindOpenDocument(other.Path));
    }

    // Another program's change between the check of every file and a file's own write.

    [AvaloniaTheory]
    [InlineData(Way.Project)]
    [InlineData(Way.Window)]
    public async Task AFileChangedWhileSaveAllWritesTheOthersIsNotWrittenOver(Way way)
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument notes = EditNotes(window, folderA);
        string other = Path.Combine(folderA, "Other.txt");
        window.OpenSource(other);
        OpenDocument late = window.ShownDocument!;
        Type(late, Typed);
        window.LandingOverride = path =>
        {
            if (path == notes.Path)
            {
                File.WriteAllText(other, "theirs\n");
            }
            return null;
        };
        Answer(window, UnsavedChoice.SaveAll);
        await LeaveAsync(window, way, goes: false);
        Assert.Equal("theirs\n", File.ReadAllText(other));
        Assert.True(late.IsModified);
        Assert.NotNull(window.Session);
        Assert.Contains("Other.txt changed on disk", window.StatusText, StringComparison.Ordinal);

        // Save All itself, asked for directly, asks about it, and writes over it as told.
        int asked = 0;
        window.ChangedOnDiskPromptRunner = _ =>
        {
            asked++;
            return Task.FromResult(ChangedOnDiskChoice.Overwrite);
        };
        Assert.Null(window.Actions.Registry.Run(AppActions.SaveAll));
        Assert.Equal(1, asked);
        Assert.Equal(Typed + "other\n", File.ReadAllText(other));
    }

    // The idle autosave.

    [AvaloniaTheory]
    [InlineData(Way.Project, false)]
    [InlineData(Way.Window, false)]
    [InlineData(Way.Window, true)]
    public async Task TheIdleSaveWaitsAgainOnceALeaveIsGivenUp(Way way, bool landing)
    {
        EditorWindow window = await OpenAsync(folderA);
        window.SettingsKept.Update(s => s with { SaveWhenIdle = true });
        window.Autosaves = true;
        OpenDocument open = EditNotes(window, folderA);
        // What the edit itself restarts the wait with comes first.
        await SettleAsync();
        Assert.True(window.IdleSaveRunning);
        window.UnsavedChangesPromptRunner = _ =>
        {
            if (!landing)
            {
                window.OnIdleSaveElapsed();
            }
            return Task.FromResult(UnsavedChoice.Cancel);
        };
        if (landing)
        {
            TaskCompletionSource<Exception?> lands = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.LandingOverride = _ => lands.Task;
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            window.Close();
            await SettleAsync();
            window.OnIdleSaveElapsed();
            lands.SetResult(new IOException("held"));
            await Wait.UntilAsync(() => open.IsModified);
            await SettleAsync();
        }
        else
        {
            await LeaveAsync(window, way, goes: false);
            Assert.Equal("notes\n", Notes(folderA));
        }
        Assert.True(window.IsVisible);
        Assert.True(open.IsModified);
        Assert.True(window.IdleSaveRunning);
    }

    // Every window: Exit, the system's Quit, Restart to Update.

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneCancelKeepsEveryWindowOpenAndItsAnswersHoldForNoLaterClose(bool systemsQuit)
    {
        (EditorWindow first, EditorWindow second) = await TwoWindowsAsync();
        EditNotes(first, folderA);
        EditNotes(second, folderB);
        first.Autosaves = true;
        List<string> order = [];
        first.UnsavedChangesPromptRunner = dialog => Said("first", dialog, UnsavedChoice.DontSave);
        second.UnsavedChangesPromptRunner = dialog =>
        {
            // The first's answer stands while the second is asked: no autosave writes what it left unsaved.
            first.Autosave();
            return Said("second", dialog, UnsavedChoice.Cancel);
        };

        Quit();
        await Wait.UntilAsync(() => order.Count == 2);
        await SettleAsync();
        string before = $"Notes.txt has unsaved changes. Save it before Wayfarer {(OperatingSystem.IsMacOS() ? "quits" : "exits")}?";
        Assert.Equal([$"first: {before}", $"second: {before}"], order);
        Assert.True(first.IsVisible && second.IsVisible);
        Assert.True(first.Session is not null && second.Session is not null);
        Assert.Equal(["notes\n", "notes\n"], [Notes(folderA), Notes(folderB)]);

        // The first window's own close asks anew.
        order.Clear();
        first.UnsavedChangesPromptRunner = dialog => Said("first", dialog, UnsavedChoice.Cancel);
        await LeaveAsync(first, Way.Window, goes: false);
        Assert.Single(order);

        // Both answered, both close.
        first.UnsavedChangesPromptRunner = dialog => Said("first", dialog, UnsavedChoice.DontSave);
        second.UnsavedChangesPromptRunner = dialog => Said("second", dialog, UnsavedChoice.SaveAll);
        Quit();
        await Wait.UntilAsync(() => !first.IsVisible && !second.IsVisible);
        Assert.Equal(["notes\n", Typed + "notes\n"], [Notes(folderA), Notes(folderB)]);

        Task<UnsavedChoice> Said(string who, UnsavedChangesDialog dialog, UnsavedChoice choice)
        {
            order.Add($"{who}: {dialog.Question}");
            return Task.FromResult(choice);
        }

        void Quit()
        {
            if (!systemsQuit)
            {
                Assert.Null(first.Actions.Registry.Run(AppActions.Exit));
                return;
            }
            // As the application's lifetime does: every window told to close, one after another.
            Close(first, WindowCloseReason.ApplicationShutdown);
            Close(second, WindowCloseReason.ApplicationShutdown);
        }
    }

    [AvaloniaTheory]
    [InlineData(true, UnsavedChoice.DontSave)]
    [InlineData(true, UnsavedChoice.Cancel)]
    [InlineData(false, UnsavedChoice.DontSave)]
    [InlineData(false, UnsavedChoice.Cancel)]
    public async Task AFileLeftUnsavedIsNotSavedAsItIsClosedWhileAnotherWindowIsAsked(bool inADiff, UnsavedChoice second)
    {
        (EditorWindow first, EditorWindow other) = await TwoWindowsAsync();
        Action close = await EditAsync(first, folderA, inADiff);
        File.WriteAllText(Path.Combine(folderA, "Notes.txt"), "theirs\n");
        EditNotes(other, folderB);
        Answer(first, UnsavedChoice.DontSave);
        TaskCompletionSource<UnsavedChoice> answer = AnswerLater(other);

        Assert.Null(first.Actions.Registry.Run(AppActions.Exit));
        await Wait.UntilAsync(() => other.AskingUnsaved is not null);
        close();
        await SettleAsync();
        Assert.Equal("theirs\n", Notes(folderA));
        answer.SetResult(second);

        if (second == UnsavedChoice.DontSave)
        {
            await Wait.UntilAsync(() => !first.IsVisible && !other.IsVisible);
        }
        else
        {
            await SettleAsync();
            Assert.True(first.IsVisible && other.IsVisible);
            Assert.Equal(Path.Combine(folderA, "Notes.txt"), first.ShownDocument?.Path);
            Assert.True(first.ShownDocument!.IsModified);
            Assert.Contains("Notes.txt stays open", first.StatusText, StringComparison.Ordinal);
        }
        Assert.Equal("theirs\n", Notes(folderA));
    }

    [AvaloniaTheory]
    [InlineData(AppActions.Exit, UnsavedChoice.Cancel)]
    [InlineData(AppActions.Exit, UnsavedChoice.SaveAll)]
    [InlineData(AppActions.Exit, null)]
    [InlineData(AppActions.RestartToUpdate, UnsavedChoice.Cancel)]
    [ExpectsIdeError("a test's question that fails")]
    public async Task AWindowIsNotClosedOnItsOwnWhileAQuitAsksAndCanBeOnceItIsGivenUp(string action, UnsavedChoice? second)
    {
        (EditorWindow first, EditorWindow other) = await TwoWindowsAsync();
        if (action == AppActions.RestartToUpdate)
        {
            first.WatchUpdates(state, new ReadyUpdater("9.9.9"));
            EditorWindow.Available = new LatestRelease("9.9.9", "v9.9.9", new Uri("https://example.com/v9.9.9"), null);
        }
        EditNotes(first, folderA);
        OpenDocument open = EditNotes(other, folderB);
        Answer(first, UnsavedChoice.DontSave);
        TaskCompletionSource<UnsavedChoice> answer = AnswerLater(other);

        Assert.Null(first.Actions.Registry.Run(action));
        await Wait.UntilAsync(() => other.AskingUnsaved is not null);
        await LeaveAsync(first, Way.Window, goes: false);
        Assert.NotNull(first.Session);
        Assert.Contains("this window was not closed", first.StatusText, StringComparison.Ordinal);

        // Cancelled, a save refused, or the question itself failing.
        switch (second)
        {
            case null:
                answer.SetException(new InvalidOperationException("a test's question that fails"));
                break;
            case { } choice:
                File.WriteAllText(open.Path, "theirs\n");
                answer.SetResult(choice);
                break;
        }
        await SettleAsync();
        Assert.True(first.IsVisible && other.IsVisible);
        foreach (EditorWindow window in new[] { first, other })
        {
            List<string> asked = Answer(window, UnsavedChoice.DontSave);
            await LeaveAsync(window, Way.Window, goes: true);
            Assert.Equal(["Notes.txt has unsaved changes. Save it before closing this window?"], asked);
        }
    }

    [AvaloniaFact]
    public async Task TheSystemsShutdownClosesEveryWindowWhileAQuitAsks()
    {
        (EditorWindow first, EditorWindow other) = await TwoWindowsAsync();
        EditNotes(first, folderA);
        EditNotes(other, folderB);
        Answer(first, UnsavedChoice.DontSave);
        TaskCompletionSource<UnsavedChoice> answer = AnswerLater(other);
        Assert.Null(first.Actions.Registry.Run(AppActions.Exit));
        await Wait.UntilAsync(() => other.AskingUnsaved is not null);

        Close(first, WindowCloseReason.OSShutdown);
        Close(other, WindowCloseReason.OSShutdown);
        await Wait.UntilAsync(() => !first.IsVisible && !other.IsVisible);
        answer.SetResult(UnsavedChoice.Cancel);
        await SettleAsync();
        Assert.Equal(["notes\n", Typed + "notes\n"], [Notes(folderA), Notes(folderB)]);
    }

    [AvaloniaFact]
    public async Task AWindowEditedWhileAnotherIsAskedIsAskedAgainBeforeAnyCloses()
    {
        (EditorWindow first, EditorWindow second) = await TwoWindowsAsync();
        OpenDocument open = EditNotes(first, folderA);
        EditNotes(second, folderB);
        int firstAsked = 0;
        first.UnsavedChangesPromptRunner = _ => Task.FromResult(++firstAsked == 1 ? UnsavedChoice.DontSave : UnsavedChoice.SaveAll);
        second.UnsavedChangesPromptRunner = _ =>
        {
            Type(open, "// more\n");
            return Task.FromResult(UnsavedChoice.DontSave);
        };
        Assert.Null(first.Actions.Registry.Run(AppActions.Exit));
        await Wait.UntilAsync(() => !first.IsVisible && !second.IsVisible);
        Assert.Equal(2, firstAsked);
        Assert.Equal("// more\n" + Typed + "notes\n", Notes(folderA));
    }

    [AvaloniaFact]
    public async Task RestartToUpdateCancelledRestartsNothingAndPutsTheNoticeBack()
    {
        (EditorWindow first, EditorWindow second) = await TwoWindowsAsync();
        EditNotes(second, folderB);
        ReadyUpdater updater = new("9.9.9");
        first.WatchUpdates(state, updater);
        EditorWindow.Available = new LatestRelease("9.9.9", "v9.9.9", new Uri("https://example.com/v9.9.9"), null);
        var notice = first.UpdateNotice;
        List<string> asked = Answer(second, UnsavedChoice.Cancel);

        Assert.Null(first.Actions.Registry.Run(AppActions.RestartToUpdate));
        await Wait.UntilAsync(() => asked.Count == 1 && !first.UpdateNotice.Turning);
        Assert.Equal(["Notes.txt has unsaved changes. Save it before installing version 9.9.9?"], asked);
        Assert.Equal(notice, first.UpdateNotice);
        Assert.Equal(notice, second.UpdateNotice);
        Assert.Equal("Did not restart to update to version 9.9.9.", first.StatusText);
        Assert.True(first.IsVisible && second.IsVisible);
        Assert.True(first.Session is not null && second.Session is not null);
        Assert.Equal(0, updater.Installs);
        Assert.Equal("notes\n", Notes(folderB));

        // Answered, it goes on.
        Answer(second, UnsavedChoice.SaveAll);
        Assert.Null(first.Actions.Registry.Run(AppActions.RestartToUpdate));
        await Wait.UntilAsync(() => !first.IsVisible && !second.IsVisible);
        Assert.Equal(Typed + "notes\n", Notes(folderB));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmBeforeClosingAsksFirstThenTheUnsavedFilesEachOnce(bool exit)
    {
        EditorWindow window = await OpenAsync(folderA);
        EditorWindow.WindowsInstead = () => window.IsVisible ? [window] : [];
        EditNotes(window, folderA);
        window.SettingsKept.Update(s => s with { ConfirmBeforeClosing = ConfirmClosing.EveryWindow });
        KeepState(kept = StateStore.Open(Path.Combine(state, "kept")));
        List<string> order = [];
        UnsavedChoice choice = UnsavedChoice.Cancel;
        window.UnsavedChangesPromptRunner = _ =>
        {
            order.Add("unsaved");
            return Task.FromResult(choice);
        };

        await AskedBothAsync();
        await SettleAsync();
        Assert.Equal(["confirm", "unsaved"], order);
        Assert.True(window.IsVisible);

        // Cancelled, the next close asks both anew.
        order.Clear();
        choice = UnsavedChoice.DontSave;
        await AskedBothAsync();
        await Wait.UntilAsync(() => !window.IsVisible);
        Assert.Equal(["confirm", "unsaved"], order);
        Assert.Equal("notes\n", Notes(folderA));

        async Task AskedBothAsync()
        {
            if (exit)
            {
                Assert.Null(window.Actions.Registry.Run(AppActions.Exit));
            }
            else
            {
                window.Close();
            }
            await Wait.UntilAsync(() => window.OwnedWindows.OfType<ConfirmDialog>().Any());
            Assert.Empty(order);
            order.Add("confirm");
            window.OwnedWindows.OfType<ConfirmDialog>().Single().Close(true);
            await Wait.UntilAsync(() => order.Count == 2);
        }
    }

    // The system's shutdown.

    [AvaloniaFact]
    public async Task TheSystemsShutdownAsksNothingAndSavesWhatAutosaveMay()
    {
        EditorWindow window = await OpenAsync(folderA);
        EditNotes(window, folderA);
        string other = Path.Combine(folderA, "Other.txt");
        window.OpenSource(other);
        Type(window.ShownDocument!, Typed);
        File.WriteAllText(other, "theirs\n");
        List<string> asked = Answer(window, UnsavedChoice.Cancel);

        Close(window, WindowCloseReason.OSShutdown);
        await Wait.UntilAsync(() => !window.IsVisible);
        Assert.Empty(asked);
        Assert.Equal(Typed + "notes\n", Notes(folderA));
        Assert.Equal("theirs\n", File.ReadAllText(other));
    }

    [AvaloniaFact]
    public async Task AnAnswerAfterTheSystemClosedTheWindowWritesNothing()
    {
        EditorWindow window = await OpenAsync(folderA);
        OpenDocument open = EditNotes(window, folderA);
        File.WriteAllText(open.Path, "theirs\n");
        TaskCompletionSource<UnsavedChoice> answer = new();
        window.UnsavedChangesPromptRunner = _ => answer.Task;
        window.Close();
        Assert.NotNull(window.AskingUnsaved);
        Close(window, WindowCloseReason.OSShutdown);
        await Wait.UntilAsync(() => !window.IsVisible);
        answer.SetResult(UnsavedChoice.SaveAll);
        await SettleAsync();
        Assert.Equal("theirs\n", Notes(folderA));
    }

    // The system's request to end (SIGTERM).

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSystemsRequestToEndClosesEveryWindowAskingNothing(bool whileAQuitAsks)
    {
        (EditorWindow first, EditorWindow other) = await TwoWindowsAsync();
        EditNotes(first, folderA);
        EditNotes(other, folderB);
        string theirs = Path.Combine(folderB, "Other.txt");
        other.OpenSource(theirs);
        Type(other.ShownDocument!, Typed);
        File.WriteAllText(theirs, "theirs\n");
        List<string> asked = Answer(other, UnsavedChoice.Cancel);
        TaskCompletionSource<UnsavedChoice>? answer = null;
        if (whileAQuitAsks)
        {
            answer = AnswerLater(first);
            Assert.Null(first.Actions.Registry.Run(AppActions.Exit));
            await Wait.UntilAsync(() => first.AskingUnsaved is not null);
        }
        else
        {
            // The person would be asked before a quit, and of each window's files.
            KeepState(kept = StateStore.Open(state));
            first.SettingsKept.Update(s => s with { ConfirmBeforeClosing = ConfirmClosing.EveryWindow });
            asked.AddRange(Answer(first, UnsavedChoice.Cancel));
        }

        SystemEnd.CloseWindows();
        // Written before anything is waited for, as the system may give no longer.
        Assert.Equal([Typed + "notes\n", Typed + "notes\n"], [Notes(folderA), Notes(folderB)]);
        await Wait.UntilAsync(() => !first.IsVisible && !other.IsVisible);
        answer?.SetResult(UnsavedChoice.DontSave);
        await SettleAsync();
        Assert.Empty(asked);
        Assert.Empty(first.OwnedWindows);
        Assert.Equal("theirs\n", File.ReadAllText(theirs));
    }

    // Agents.

    [AvaloniaFact]
    public async Task AnAgentNeitherClosesTheProjectNorQuitsOverUnsavedFiles()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Show();
        await window.OpenWorkspaceAsync(folderA, Cancel);
        OpenDocument open = EditNotes(window, folderA);
        await using McpClient agent = await McpWindowTests.ConnectAsync(window);
        foreach (string action in new[] { AppActions.CloseSolution, AppActions.Exit, AppActions.RestartToUpdate })
        {
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action });
            Assert.Contains("unsaved changes (Notes.txt)", McpWindowTests.Text(refused), StringComparison.Ordinal);
        }
        Assert.True(open.IsModified);
        Assert.NotNull(window.Session);

        Assert.Null(window.Actions.Registry.Run(AppActions.SaveAll));
        await McpWindowTests.CallAsync(agent, McpTools.IdeAction, new() { ["action"] = AppActions.CloseSolution });
        await Wait.UntilAsync(() => window.Session is null);
    }

    [AvaloniaFact]
    public async Task AnAgentDoesNotQuitOverUnsavedFilesOfAnotherWindow()
    {
        (EditorWindow first, EditorWindow other) = await TwoWindowsAsync();
        first.AgentsUnattended = true;
        OpenDocument open = EditNotes(other, folderB);
        await using McpClient agent = await McpWindowTests.ConnectAsync(first);
        foreach (string action in new[] { AppActions.Exit, AppActions.RestartToUpdate })
        {
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action });
            Assert.Contains($"open in {folderB} has unsaved changes (Notes.txt)", McpWindowTests.Text(refused), StringComparison.Ordinal);
        }
        Assert.True(first.IsVisible && other.IsVisible);
        Assert.True(open.IsModified);
    }

    // What the tests share.

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<EditorWindow> OpenAsync(string folder)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        window.TrustAndKeep(folder);
        await window.OpenWorkspaceAsync(folder, Cancel);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private async Task<(EditorWindow First, EditorWindow Second)> TwoWindowsAsync()
    {
        EditorWindow first = await OpenAsync(folderA);
        EditorWindow second = await OpenAsync(folderB);
        EditorWindow.WindowsInstead = () => [.. new[] { first, second }.Where(w => w.IsVisible)];
        return (first, second);
    }

    private static string Notes(string folder) => File.ReadAllText(Path.Combine(folder, "Notes.txt"));

    private static OpenDocument OpenNotes(EditorWindow window, string folder)
    {
        window.OpenSource(Path.Combine(folder, "Notes.txt"));
        return window.ShownDocument!;
    }

    private static OpenDocument EditNotes(EditorWindow window, string folder)
    {
        OpenDocument open = OpenNotes(window, folder);
        Type(open, Typed);
        return open;
    }

    /// <summary>Edits the folder's Notes.txt in a tab, or in a diff that alone has it open; what closes that.</summary>
    private static async Task<Action> EditAsync(EditorWindow window, string folder, bool inADiff)
    {
        if (!inADiff)
        {
            OpenDocument open = EditNotes(window, folder);
            return () => window.CloseTab(open);
        }
        window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Window });
        DiffWindow diff = (await window.CompareFilesAsync(Path.Combine(folder, "Other.txt"), Path.Combine(folder, "Notes.txt")))!;
        diff.View.Right.Document.Edit([new TextEdit(0, 0, Typed)], diff.View.Right.Selections, diff.View.Right.Selections);
        return diff.Close;
    }

    private static void Type(OpenDocument open, string text) =>
        open.Text.Edit([new TextEdit(0, 0, text)], SelectionSet.Single(0), SelectionSet.Single(0));

    /// <summary>Answers the window's unsaved changes question so from now on; the questions asked.</summary>
    private static List<string> Answer(EditorWindow window, UnsavedChoice choice)
    {
        List<string> asked = [];
        window.UnsavedChangesPromptRunner = dialog =>
        {
            asked.Add(dialog.Question);
            return Task.FromResult(choice);
        };
        return asked;
    }

    /// <summary>Holds the window's unsaved changes question open until the answer returned is given.</summary>
    private TaskCompletionSource<UnsavedChoice> AnswerLater(EditorWindow window)
    {
        TaskCompletionSource<UnsavedChoice> answer = new();
        unanswered.Add(answer);
        window.UnsavedChangesPromptRunner = _ => answer.Task;
        return answer;
    }

    private static async Task LeaveAsync(EditorWindow window, Way way, bool goes)
    {
        if (way == Way.Project)
        {
            await window.CloseProjectAsync();
            Assert.Equal(goes, window.Session is null);
            return;
        }
        window.Close();
        if (goes)
        {
            await Wait.UntilAsync(() => !window.IsVisible);
            return;
        }
        await SettleAsync();
        Assert.True(window.IsVisible);
    }

    private static async Task SettleAsync()
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(20), "a window wrongly closing would have begun to");
        }
    }

    /// <summary>Closes a window as Avalonia's lifetime does for the system, which no public call gives a reason to.</summary>
    internal static void Close(EditorWindow window, WindowCloseReason reason) =>
        typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [reason, false, false]);

    /// <summary>The person's state, which only the desktop app opens, and without which Confirm before closing asks
    /// nothing.</summary>
    private static void KeepState(StateStore? store) =>
        typeof(EditorApplication).GetProperty(nameof(EditorApplication.State))!.SetValue(null, store);

    private sealed class ReadyUpdater : Updater
    {
        public ReadyUpdater(string version) => Ready = version;

        public int Installs { get; private set; }

        public override string Installed => "a test's install";

        protected override Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel) =>
            Task.FromResult<UpdateOutcome>(new UpdateOutcome.Ready("ready"));

        public override void Install(bool restart) => Installs++;

        public override Task DiscardAsync() => Task.CompletedTask;

        public override IReadOnlyList<int> OtherProcesses() => [];
    }
}
