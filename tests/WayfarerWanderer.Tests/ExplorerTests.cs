using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

public sealed class ExplorerTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-explorer-").FullName);

    public ExplorerTests()
    {
        Write("pom.xml", "<project />");
        Write("app/pom.xml", "<project />");
        Write("app/src/main/java/demo/Main.java", "class Main {}");
        Write("app/src/test/java/demo/MainTest.java", "class MainTest {}");
        Write("app/target/classes/demo/Main.class", "");
        Write(".git/HEAD", "ref: refs/heads/main");
        Write("README.md", "# demo");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public void TreeShowsTheFolderWithModulesAndSourceRootsMarked()
    {
        ExplorerTree tree = new();
        tree.Load(root, Snapshot());

        ExplorerNode top = tree.Rows[0];
        Assert.Equal(Path.GetFileName(root), top.Name);
        Assert.True(top.IsExpanded);
        // Folders first, then files, each by name; version control's store never listed.
        Assert.Equal(["app", "pom.xml", "README.md"], tree.Rows.Skip(1).Select(r => r.Name));
        Assert.DoesNotContain(tree.Rows, r => r.Name == ".git");
        Assert.Equal(JvmFolder.Module, top.JvmFolder);

        ExplorerNode app = tree.Rows.Single(r => r.Name == "app");
        Assert.Equal(JvmFolder.Module, app.JvmFolder);
        Assert.Equal("demo-app", app.Detail);

        ExplorerNode main = tree.Reveal(Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java"))!;
        Assert.True(main.IsFile);
        ExplorerNode sources = tree.Rows.Single(r => r.Path == Path.Combine(root, "app", "src", "main", "java"));
        Assert.Equal(JvmFolder.SourceRoot, sources.JvmFolder);
        Assert.Equal("sources", sources.Detail);
        Assert.Equal("tests", tree.Reveal(Path.Combine(root, "app", "src", "test", "java"))!.Detail);

        ExplorerNode target = tree.Rows.Single(r => r.Path == Path.Combine(root, "app", "target"));
        Assert.True(target.IsDimmed);
        Assert.False(app.IsDimmed);
        Assert.NotNull(main.Icon);
    }

    [Fact]
    public void IndexPassesOverVersionControlAndBuildOutput()
    {
        ExplorerTree tree = new();
        tree.Take(Snapshot());
        IReadOnlyList<string> files = ExplorerView.Index(root, tree.IsOutput);
        Assert.Contains(Path.Combine("app", "src", "main", "java", "demo", "Main.java"), files);
        Assert.DoesNotContain(files, f => f.StartsWith(".git", StringComparison.Ordinal));
        Assert.DoesNotContain(files, f => f.EndsWith(".class", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task FilterNarrowsTheRowsToMatchingFiles()
    {
        ExplorerView view = new();
        Window host = new() { Content = view, Width = 400, Height = 600 };
        host.Show();
        try
        {
            view.Load(root, Snapshot());
            view.FilterText = "maintest";
            await view.FilterNowAsync();
            Assert.True(view.Tree.IsFiltered);
            Assert.Equal(["MainTest.java"], view.Tree.Rows.Where(r => r.IsFile).Select(r => r.Name));

            view.FilterText = "";
            await view.FilterNowAsync();
            Assert.False(view.Tree.IsFiltered);
            Assert.Contains(view.Tree.Rows, r => r.Name == "README.md");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task RowsFollowFilesMadeOnDisk()
    {
        ExplorerView view = new();
        Window host = new() { Content = view, Width = 400, Height = 600 };
        host.Show();
        try
        {
            view.Load(root, null);
            Write("NOTES.txt", "later");
            DateTime until = DateTime.UtcNow.AddSeconds(10);
            while (!view.Tree.Rows.Any(r => r.Name == "NOTES.txt") && DateTime.UtcNow < until)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Contains(view.Tree.Rows, r => r.Name == "NOTES.txt");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task EnterOnAFileOpensItInTheEditor()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("class Scratch {}"));
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Explorer));
            string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
            Assert.True(window.Explorer.Reveal(main));
            window.Explorer.FocusRows();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(main, window.SourcePath);
            Assert.Equal("class Main {}", window.Editor.Document.Snapshot.ToString());

            using var frame = window.CaptureRenderedFrame();
            string folder = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") ??
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../test-results"));
            Directory.CreateDirectory(folder);
            frame!.Save(Path.Combine(folder, "explorer.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FocusExplorerShowsTheProjectWindow()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        try
        {
            window.ToolDock.Hide(ToolWindowIds.Explorer);
            Assert.False(window.ToolDock.IsShown(ToolWindowIds.Explorer));
            EditorAction show = Assert.Single(window.Actions.Find("Project"), a => a.Id == AppActions.FocusExplorer);
            Assert.True(show.TryExecute());
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Explorer));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpeningAndSwitchingFilesTracksCurrentFileWhenEnabled()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.True(window.SettingsKept.Value.AlwaysSelectOpenedFile);

            string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
            string test = Path.Combine(root, "app", "src", "test", "java", "demo", "MainTest.java");
            string readme = Path.Combine(root, "README.md");

            // Opening a deeply nested file expands its parent folders and selects it without stealing focus.
            window.OpenSource(main);
            Assert.Equal(main, window.Explorer.Selected?.Path);

            // A manual row selection in the tree stays put until the active editor file actually changes.
            ExplorerNode readmeNode = window.Explorer.Tree.Rows.Single(r => r.Path == readme);
            window.Explorer.RowList.SelectedItem = readmeNode;
            window.OpenSource(main);
            Assert.Equal(readme, window.Explorer.Selected?.Path);

            // Switching to another file reveals and selects it in the Project tree.
            window.OpenSource(test);
            Assert.Equal(test, window.Explorer.Selected?.Path);

            // Closing that tab switches back to Main.java, which the tree follows.
            Assert.Null(window.Actions.Registry.Run(AppActions.CloseTab));
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(main, window.Explorer.Selected?.Path);

            // Toggling Always Select Opened File off from the Project options menu stops auto-tracking.
            MenuItem toggle = Assert.IsType<MenuItem>(Assert.Single(window.ToolDock[ToolWindowIds.Explorer].Options!()));
            Assert.Equal("Always Select Opened File", toggle.Header);
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.SettingsKept.Value.AlwaysSelectOpenedFile);

            window.OpenSource(readme);
            Assert.Equal(main, window.Explorer.Selected?.Path);

            // Toggling it back on immediately reveals the currently active file.
            MenuItem toggleBack = Assert.IsType<MenuItem>(Assert.Single(window.ToolDock[ToolWindowIds.Explorer].Options!()));
            toggleBack.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.SettingsKept.Value.AlwaysSelectOpenedFile);
            Assert.Equal(readme, window.Explorer.Selected?.Path);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SelectOpenedFileShowsHiddenProjectPaneHandlesFilterAndOutsideFiles()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"wayfarer-outside-{Guid.NewGuid():N}.java");
        File.WriteAllText(outside, "class Outside {}");
        var window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
            string readme = Path.Combine(root, "README.md");

            window.SettingsKept.Update(s => s with { AlwaysSelectOpenedFile = false });
            Dispatcher.UIThread.RunJobs();
            window.OpenSource(main);
            Assert.NotEqual(main, window.Explorer.Selected?.Path);

            // Running Select Opened File opens the hidden Project window and selects the active file.
            window.ToolDock.Hide(ToolWindowIds.Explorer);
            Assert.False(window.ToolDock.IsShown(ToolWindowIds.Explorer));
            Assert.Null(window.Actions.Registry.Run(AppActions.SelectOpenedFile));
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Explorer));
            Assert.Equal(main, window.Explorer.Selected?.Path);

            // Collapse All closes nested folders; the header Locate button reveals the active file again.
            Button collapseButton = Assert.Single(window.ToolDock.GetVisualDescendants().OfType<Button>(), b => b.Name == AppActions.CollapseAll && b.IsEffectivelyVisible);
            collapseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.DoesNotContain(window.Explorer.Tree.Rows, r => r.Path == main);

            Button locateButton = Assert.Single(window.ToolDock.GetVisualDescendants().OfType<Button>(), b => b.Name == AppActions.SelectOpenedFile && b.IsEffectivelyVisible);
            locateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(main, window.Explorer.Selected?.Path);

            // Auto-tracking leaves an active filter untouched; explicit Select Opened File clears it to reveal the file.
            window.Explorer.FilterText = "maintest";
            await window.Explorer.FilterNowAsync();
            Assert.True(window.Explorer.Tree.IsFiltered);

            window.SettingsKept.Update(s => s with { AlwaysSelectOpenedFile = true });
            Dispatcher.UIThread.RunJobs();
            window.OpenSource(readme);
            Assert.True(window.Explorer.Tree.IsFiltered);
            Assert.DoesNotContain(window.Explorer.Tree.Rows, r => r.Path == readme);

            Assert.Null(window.Actions.Registry.Run(AppActions.SelectOpenedFile));
            Assert.False(window.Explorer.Tree.IsFiltered);
            Assert.Equal(readme, window.Explorer.Selected?.Path);

            // A file outside the opened folder reports cleanly in the status bar.
            window.OpenSource(outside);
            Assert.Null(window.Actions.Registry.Run(AppActions.SelectOpenedFile));
            Assert.Contains("is not in the opened folder", window.StatusText);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            File.Delete(outside);
        }
    }

    /// <summary>Passenger 0.5.1: a file with errors and every folder over it are marked, and the marks go as the errors do.</summary>
    [AvaloniaFact]
    public void FilesWithErrorsAndTheFoldersHoldingThemAreMarked()
    {
        ExplorerTree tree = new();
        ErrorFiles errors = new();
        tree.FollowErrors(errors);
        tree.Load(root, Snapshot());
        string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
        tree.Expand(tree.Rows.Single(r => r.Name == "app"));

        errors.Set([(main, true)]);
        Assert.True(tree.Rows[0].HasErrors);
        Assert.True(tree.Rows.Single(r => r.Name == "app").HasErrors);
        Assert.False(tree.Rows.Single(r => r.Name == "pom.xml" && r.Depth == 1).HasErrors);
        Assert.True(errors.Holds(main));
        Assert.True(errors.Above(Path.Combine(root, "app", "src")));

        errors.Set([(main, false)]);
        Assert.DoesNotContain(tree.Rows, r => r.HasErrors);
        Assert.False(errors.Above(root));

        // A folder closed as the errors change shows them once it opens again.
        ExplorerNode app = tree.Rows.Single(r => r.Name == "app");
        tree.Collapse(app);
        errors.Set([(main, true)]);
        tree.Expand(app);
        Assert.True(tree.Rows.Single(r => r.Name == "src" && r.Depth == 2).HasErrors);
        tree.Collapse(app);
        errors.Set([(main, false)]);
        tree.Expand(app);
        Assert.False(tree.Rows.Single(r => r.Name == "src" && r.Depth == 2).HasErrors);
    }

    /// <summary>Passenger 0.5.1 (#2295): Settings fills plain folders' icons, a module's folder then outlined.</summary>
    [AvaloniaFact]
    public void PlainFoldersAreFilledWhereSettingsSays()
    {
        ExplorerTree tree = new();
        tree.Load(root, Snapshot());
        ExplorerNode module = tree.Rows.Single(r => r.Name == "app");
        tree.Expand(module);
        ExplorerNode plain = tree.Rows.Single(r => r.Name == "src");
        Geometry Icon(string key) => (Geometry)Application.Current!.FindResource(key)!;
        try
        {
            Assert.Same(Icon(Passenger.IconKeys.Explorer), plain.Icon);
            Assert.Same(Icon(Passenger.IconKeys.SolutionFolderOpen), module.Icon);
            int redrawn = 0;
            plain.PropertyChanged += (_, e) => redrawn += e.PropertyName == nameof(ExplorerNode.Icon) ? 1 : 0;
            FileIcons.FillPlainFolders(true);
            tree.RedrawFolderIcons();
            Assert.True(redrawn > 0);
            Assert.Same(Icon(Passenger.IconKeys.SolutionFolder), plain.Icon);
            Assert.Same(Icon(Passenger.IconKeys.FolderOpen), module.Icon);
        }
        finally
        {
            FileIcons.FillPlainFolders(false);
        }
    }

    private WorkspaceSnapshot Snapshot()
    {
        JvmToolchain none = new(null, null, null);
        JvmClasspath empty = new([], [], []);
        string app = Path.Combine(root, "app");
        return new WorkspaceSnapshot(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), none,
        [
            new JvmModule(".", Path.GetFileName(root), root, [], empty, none, none, none, [], []),
            new JvmModule("app", "demo-app", app,
            [
                new JvmSourceRoot(Path.Combine(app, "src", "main", "java"), JvmSourceKind.MainJava),
                new JvmSourceRoot(Path.Combine(app, "src", "test", "java"), JvmSourceKind.TestJava),
            ], empty, none, none, none, [], []),
        ]);
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
