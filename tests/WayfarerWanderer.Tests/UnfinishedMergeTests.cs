using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>A merge begun and not applied, before anything leaves it: asked about with the unsaved files, and kept as they are where nothing is
/// asked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class UnfinishedMergeTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-merging-");
    private readonly string folder;
    private readonly string other;
    private readonly string state;
    private readonly string file;
    private readonly string marked;

    public UnfinishedMergeTests()
    {
        folder = Directory.CreateDirectory(Path.Combine(root, "shop")).FullName;
        other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
        file = Path.Combine(folder, "Notes.txt");
        File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project />\n");
        File.WriteAllText(Path.Combine(other, "pom.xml"), "<project />\n");
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Commit("a\nb\nc\n", "Base");
        Git("switch", "-q", "-c", "feature");
        Commit("a\ntheirs\nc\n", "Theirs");
        Git("switch", "-q", "main");
        Commit("a\nmine\nc\n", "Mine");
        Assert.NotEqual(0, Run("merge", "feature").Code);
        marked = File.ReadAllText(file);
    }

    public void Dispose()
    {
        EditorWindow.WindowsInstead = null;
        foreach (string trusted in new[] { folder, other }) WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(trusted));
        foreach (string each in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(each, FileAttributes.Normal);
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    public enum Way
    {
        Project,
        Window,
        Exit,
    }

    [AvaloniaTheory]
    [InlineData(Way.Project, UnsavedChoice.SaveAll)]
    [InlineData(Way.Project, UnsavedChoice.DontSave)]
    [InlineData(Way.Project, UnsavedChoice.Cancel)]
    [InlineData(Way.Window, UnsavedChoice.SaveAll)]
    [InlineData(Way.Window, UnsavedChoice.DontSave)]
    [InlineData(Way.Window, UnsavedChoice.Cancel)]
    [InlineData(Way.Exit, UnsavedChoice.SaveAll)]
    [InlineData(Way.Exit, UnsavedChoice.DontSave)]
    [InlineData(Way.Exit, UnsavedChoice.Cancel)]
    public async Task LeavingAsksAboutTheMergeAndDoesAsAnswered(Way way, UnsavedChoice choice)
    {
        EditorWindow window = await OpenAsync();
        EditorWindow.WindowsInstead = () => window.IsVisible ? [window] : [];
        (MergeWindow merge, Task<bool> merging) = await MergingAsync(window);
        merge.View.Accept(0, MergeSide.Left, resolve: true);
        // Gone before the window's session has ended, so that nothing asks of it again.
        bool? mergeWentFirst = null;
        merge.Closed += (_, _) => mergeWentFirst = window.IsVisible;
        List<string> asked = [];
        window.UnsavedChangesPromptRunner = dialog =>
        {
            asked.Add(dialog.Question);
            return Task.FromResult(choice);
        };
        switch (way)
        {
            case Way.Project:
                await window.CloseProjectAsync();
                break;
            case Way.Window:
                window.Close();
                break;
            default:
                Assert.Null(window.Actions.Registry.Run(AppActions.Exit));
                break;
        }
        if (choice == UnsavedChoice.Cancel)
        {
            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "a window wrongly closing would have begun to");
            Assert.True(merge.IsVisible && window.IsVisible);
            Assert.NotNull(window.Session);
            Assert.False(merging.IsCompleted);
            Assert.Equal((marked, "a\nmine\nc\n"), (File.ReadAllText(file), merge.View.ResultText));
            // Nothing was let go of: it is applied as ever.
            Assert.True(await merge.ApplyAsync());
            Assert.Equal("a\nmine\nc\n", File.ReadAllText(file));
            await merging;
            window.UnsavedChangesPromptRunner = null;
            window.Close();
        }
        else
        {
            await merging;
            await Wait.UntilAsync(() => way == Way.Project ? window.Session is null : !window.IsVisible);
            Assert.False(merge.IsVisible);
            Assert.True(mergeWentFirst);
            Assert.Equal(choice == UnsavedChoice.SaveAll ? "a\nmine\nc\n" : marked, File.ReadAllText(file));
            if (way == Way.Project) window.Close();
        }
        string before = way switch
        {
            Way.Project => "closing shop",
            Way.Window => "closing this window",
            _ => OperatingSystem.IsMacOS() ? "Wayfarer quits" : "Wayfarer exits",
        };
        Assert.Equal([$"Notes.txt (merge result) has unsaved changes. Save it before {before}?"], asked);
        Assert.Empty(Left());
    }

    [AvaloniaFact]
    public async Task AnotherFolderIsOpenedOnlyOnceTheMergeIsAnsweredAbout()
    {
        EditorWindow window = await OpenAsync();
        (MergeWindow merge, Task<bool> merging) = await MergingAsync(window);
        merge.View.Accept(0, MergeSide.Right, resolve: true);
        Assert.Contains("Notes.txt (merge result)", window.UnsavedForAgent(other), StringComparison.Ordinal);
        UnsavedChoice choice = UnsavedChoice.Cancel;
        int asked = 0;
        window.UnsavedChangesPromptRunner = _ =>
        {
            // Changed while the question stands, the merge is asked about again as it is now.
            if (++asked == 2) TypeOver(merge);
            return Task.FromResult(choice);
        };
        window.TrustAndKeep(other);
        await window.OpenWorkspaceInteractiveAsync(other, TestContext.Current.CancellationToken);
        Assert.Equal((folder, 1), (window.Session!.Root, asked));
        Assert.True(merge.IsVisible);

        choice = UnsavedChoice.DontSave;
        await window.OpenWorkspaceInteractiveAsync(other, TestContext.Current.CancellationToken);
        await merging;
        Assert.Equal((other, 3), (window.Session!.Root, asked));
        Assert.False(merge.IsVisible);
        Assert.Equal(marked, File.ReadAllText(file));
        Assert.Empty(Left());
        window.Close();
    }

    [AvaloniaFact]
    public async Task SaveAllOverAConflictLeftOpenAsksOfItAndStaysWhereToldTo()
    {
        EditorWindow window = await OpenAsync();
        (MergeWindow merge, _) = await MergingAsync(window);
        TypeOver(merge);
        window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.SaveAll);
        window.Close();
        await Wait.UntilAsync(() => merge.OwnedWindows.OfType<ConfirmDialog>().Any());
        ConfirmDialog question = Assert.Single(merge.OwnedWindows.OfType<ConfirmDialog>());
        question.GetVisualDescendants().OfType<Button>().First(button => Equals(button.Content, "Go to the Conflict")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait.UntilAsync(() => window.StatusText?.Contains("the window was not closed", StringComparison.Ordinal) == true);
        Assert.Equal("Notes.txt (merge result) was not saved; the window was not closed", window.StatusText);
        Assert.True(window.IsVisible && merge.IsVisible);
        Assert.Equal(marked, File.ReadAllText(file));

        window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
        window.Close();
        await Wait.UntilAsync(() => !window.IsVisible);
    }

    /// <summary>The result is kept while it is worked on, and as the system ends Wayfarer; the next start offers it over the conflicted file.</summary>
    [AvaloniaFact]
    public async Task AResultLeftWithNoAnswerIsOfferedAtTheNextStart()
    {
        EditorWindow window = await OpenAsync();
        (MergeWindow merge, Task<bool> merging) = await MergingAsync(window);
        merge.View.Accept(0, MergeSide.Left, resolve: true);
        await window.FlushMergesAsync();
        // As a crash would leave it.
        Assert.Equal((file, "a\nmine\nc\n", true), Only());
        TypeOver(merge);
        UnsavedOnLeavingTests.Close(window, WindowCloseReason.OSShutdown);
        await merging;
        Assert.Equal((file, "typed\na\nmine\nc\n", true), Only());
        Assert.Equal(marked, File.ReadAllText(file));

        EditorWindow again = await OpenAsync(new Func<string, string, UnsavedTexts>((at, kept) => new(at, kept, processStarted: _ => null)));
        await Wait.UntilAsync(() => again.RecoveredTexts.Count == 1);
        again.OpenSource(file);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("was not saved", again.Splits.Active.RecoveryBanner.Said, StringComparison.Ordinal);
        again.Close();

        (string, string, bool) Only()
        {
            UnsavedText text = Assert.Single(Left());
            return (text.Path, text.Text, text.AsTyped);
        }
    }

    private static void TypeOver(MergeWindow merge) =>
        merge.View.Result.Document.Edit([new TextEdit(0, 0, "typed\n")], SelectionSet.Single(0), SelectionSet.Single(0));

    /// <summary>What is kept of the folder, read as after this process.</summary>
    private IReadOnlyList<UnsavedText> Left() =>
        new UnsavedTexts(folder, WayfarerWanderer.App.Shell.State.ProjectState.FolderOf(state, folder), "0-0-test", processStarted: _ => null).ReadOrphaned();

    private async Task<EditorWindow> OpenAsync(Func<string, string, UnsavedTexts>? texts = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.UnsavedTextsFactory = texts;
        window.Show();
        window.TrustAndKeep(folder);
        await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        await Wait.UntilAsync(() => window.Vcs.Conflicts.Any(conflict => PathNames.Same(conflict.Path, PathNames.Canonical(file))));
        return window;
    }

    private async Task<(MergeWindow Window, Task<bool> Merging)> MergingAsync(EditorWindow window)
    {
        Task<bool> merging = window.MergeAsync(window.Vcs.Conflicts[0].Path);
        await Wait.UntilAsync(() => window.OwnedWindows.OfType<MergeWindow>().Any());
        return (Assert.Single(window.OwnedWindows.OfType<MergeWindow>()), merging);
    }

    private void Commit(string text, string message)
    {
        File.WriteAllText(file, text);
        Git("add", ".");
        Git("commit", "-q", "-m", message);
    }

    private void Git(params string[] args)
    {
        (int code, string said) = Run(args);
        Assert.True(code == 0, said);
    }

    private (int Code, string Said) Run(params string[] args)
    {
        ProcessStartInfo start = new("git", args) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using Process git = Process.Start(start)!;
        string said = git.StandardOutput.ReadToEnd() + git.StandardError.ReadToEnd();
        git.WaitForExit();
        return (git.ExitCode, said);
    }
}
