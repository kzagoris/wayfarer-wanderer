using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger's Git features in Wayfarer's window: the status bar's branch, staging a change or just its selected
/// lines from a diff, rolling back the change at a diff's caret in a file not open, Group by Directory, Show Diff with
/// Working Tree of a file the branch lacks, and a stash's files shown beside the working tree without unstashing.</summary>
public sealed class GitUiTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-git-");

    public GitUiTests()
    {
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Write("pom.xml", "<project />\n");
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [Fact]
    public void TheBranchPopupListsTheCurrentBranchThenFavouritesThenTheRest()
    {
        BranchInfo current = Branch("feature", current: true);
        BranchInfo main = Branch("main");
        BranchInfo other = Branch("other");
        List<BranchInfo> listed = GitBranchWidget.Listed([other, main, current], new App.Shell.ToolWindows.GitBranchesState());
        Assert.Equal(["feature", "main", "other"], listed.Select(b => b.Name));
    }

    [AvaloniaFact]
    public async Task TheStatusBarShowsTheBranchCheckedOut()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.BranchShown == "main");
            Assert.Equal("main", window.BranchShown);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DiffHonorsOpenDiffsInSettingForInlineTabAndSeparateWindow()
    {
        Write("Main.java", Lines("a", "B", "c", "d", "e", "f", "g", "h", "I", "j"));
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            window.SettingsKept.Update(s => s with { OpenDiffsIn = App.Shell.Settings.DiffPlace.Tab });
            Assert.Null(await window.ShowDiffAsync(Path.Combine(root, "Main.java")));
            Assert.NotNull(window.InlineDiffView);
            window.CloseInlineDiff();
            Assert.Null(window.InlineDiffView);
        }
        finally
        {
            window.SettingsKept.Update(s => new App.Shell.Settings.AppSettings());
            window.Close();
        }
    }

    /// <summary>One diff of three changes: Stage at the caret takes the change there alone, then Stage on a selection takes
    /// only the selected one of two added lines, and the third change stays out of the index throughout.</summary>
    [AvaloniaFact]
    public async Task StageInADiffTakesOnlyTheChangeAtTheCaretOrTheSelectedLinesIntoTheIndex()
    {
        Write("Main.java", Lines("a", "B", "c", "d", "e", "f", "new1", "new2", "g", "h", "I", "j"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { OpenDiffsIn = App.Shell.Settings.DiffPlace.Window });
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            DiffWindow diffs = (await window.ShowDiffAsync(Path.Combine(root, "Main.java")))!;
            DiffView view = diffs.View;
            await Wait.UntilAsync(() => view.Stages && view.HeldAt(0) is not null);

            view.Right.Selections = SelectionSet.Single(view.Right.Document.Snapshot.GetOffset(new TextPosition(1, 0)));
            Assert.Null(window.Actions.Registry.Run(A.Stage, new ActionContext(window.Editor, view.Right)));
            // Said once the staging is over, before which another is refused. Git is asked only then: asked again and again it holds up the window's thread.
            await Wait.UntilAsync(() => window.StatusText?.StartsWith("Staged change 1") == true, now: () => window.StatusText ?? "");
            string staged = Git("diff", "--cached");
            Assert.Contains("+B", staged);
            Assert.DoesNotContain("+new1", staged);
            Assert.DoesNotContain("+I", staged);
            await Wait.UntilAsync(() => view.HeldAt(0) == true);
            Assert.True(view.HeldAt(0));
            Assert.False(view.HeldAt(1));

            TextSnapshot text = view.Right.Document.Snapshot;
            // The first added line alone, ending at the next line's start.
            view.Right.Selections = SelectionSet.Single(new Selection(text.GetOffset(new TextPosition(6, 0)), text.GetOffset(new TextPosition(7, 0))));
            Assert.Null(window.Actions.Registry.Run(A.Stage, new ActionContext(window.Editor, view.Right)));
            await Wait.UntilAsync(() => window.StatusText?.StartsWith("Staged 1 line") == true, now: () => window.StatusText ?? "");
            staged = Git("diff", "--cached");
            Assert.Contains("+B", staged);
            Assert.Contains("+new1", staged);
            Assert.DoesNotContain("+new2", staged);
            Assert.DoesNotContain("+I", staged);
            diffs.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RollbackLinesInADiffOfAFileNotOpenIsItsEditSavedAsTheDiffCloses()
    {
        string main = Write("Main.java", Lines("a", "B", "c", "d", "e", "f", "g", "h", "i", "j"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { OpenDiffsIn = App.Shell.Settings.DiffPlace.Window });
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            DiffWindow diffs = (await window.ShowDiffAsync(main))!;
            DiffView view = diffs.View;
            Assert.True(view.IsEditable);
            string changed = File.ReadAllText(main), first = Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "j");
            view.Right.Selections = SelectionSet.Single(view.Right.Document.Snapshot.GetOffset(new TextPosition(1, 0)));
            Assert.Null(window.Actions.Registry.Run(A.RollbackLines, new ActionContext(window.Editor, view.Right)));
            await Wait.UntilAsync(() => view.Right.Document.Snapshot.ToString() == first);
            Assert.Equal(first, view.Right.Document.Snapshot.ToString());
            Assert.Equal(changed, File.ReadAllText(main));
            Assert.True(view.Right.Document.CanUndo);
            diffs.Close();
            Assert.Equal(first, File.ReadAllText(main));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GroupByDirectoryTurnsAndIsTickedWhileOn()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            bool was = window.Vcs.GroupsByDirectory;
            Assert.Null(window.Actions.Registry.Run(A.GroupByDirectory));
            Assert.Equal(!was, window.Vcs.GroupsByDirectory);
            Assert.Equal(!was, window.Actions.Registry[A.GroupByDirectory]!.IsChecked!(window.Actions.Registry.Context()));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ComparingAFileTheBranchLacksShowsItBesideAnEmptySide()
    {
        string added = Write("Added.java", Lines("class Added {}"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { OpenDiffsIn = App.Shell.Settings.DiffPlace.Window });
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Assert.Null(await window.CompareWithAsync(added, "refs/heads/main", "main", added));
            DiffWindow? shown = await window.CompareWithAsync(added, "refs/heads/main", "main", added, added: true);
            Assert.NotNull(shown);
            Assert.Equal(string.Empty, shown.View.Left.Document.Snapshot.ToString());
            Assert.Equal(MergeSide.Left, shown.View.NoFile);
            Assert.False(shown.View.Left.IsVisible);
            Assert.Same(shown.View.Right, shown.View.Keyed);
            shown.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EnterOnAStashShowsItsFilesBesideTheWorkingTreeAndUnstashesNothing()
    {
        string main = Path.Combine(root, "Main.java");
        Write("Main.java", Lines("a", "b", "stashed", "d", "e", "f", "g", "h", "i", "j"));
        Git("stash", "push", "-q", "-m", "half done");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            UnstashPopup? popup = await window.ShowUnstashAsync();
            Assert.NotNull(popup);
            popup.ShowFiles();
            App.Shell.ToolWindows.WorkingTreeDiffView? files = window.GitWindow.Shown as App.Shell.ToolWindows.WorkingTreeDiffView;
            Assert.NotNull(files);
            Assert.Equal("stash@{0}", files.Compared.Name);
            await Wait.UntilAsync(() => files.Files.Count > 0);
            Assert.Equal([main], files.Files.Select(f => f.Path));
            Assert.Equal(Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "j"), File.ReadAllText(main));
            Assert.Equal("stash@{0}", Git("stash", "list", "--format=%gd").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    private static BranchInfo Branch(string name, bool current = false) =>
        new(new GitRef($"refs/heads/{name}", name, RefKind.Local), "0000000000000000000000000000000000000000", current);

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>In a folder not trusted, git is asked for the repository's settings before it is asked anything else. A lookup
    /// left meanwhile (its window closed) ends that git and starts no other, however slow each is to start.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALookupThatIsLeftStartsNoMoreGits(bool begun)
    {
        Assert.False(WorkspaceTrust.Trusts(root));
        using CancellationTokenSource left = new();
        ConcurrentQueue<string> gits = [];
        EventHandler<ChildStart> started = (_, start) =>
        {
            if (PathNames.Same(start.Folder, root))
            {
                gits.Enqueue(start.Command);
                left.Cancel();
            }
        };
        ChildProcesses.Started += started;
        try
        {
            if (!begun)
            {
                await left.CancelAsync();
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Passenger.Vcs.Git.OpenAsync(root, left.Token));
        }
        finally
        {
            ChildProcesses.Started -= started;
        }
        Assert.Equal(begun ? 1 : 0, gits.Count);
    }

    private string Git(params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return output;
    }
}
