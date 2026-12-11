using System.Diagnostics;
using System.Text;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>The VCS and tool-window leftovers: a diff following HEAD, Choose Run/Debug Configuration,
/// Commit and Push, VCS Operations, Skip Commit, standalone New Branch, Problems' filter, the wide layout,
/// plain folders' icons, and VS Code file icon themes (their JSON read and matched, and a theme file naming
/// one).</summary>
public sealed class VcsLeftoversTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-vcs-leftovers-").FullName);

    public VcsLeftoversTests()
    {
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Write("pom.xml", "<project />\n");
        Write("Main.java", "a\nb\nc\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Git(params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd() + git.StandardError.ReadToEnd();
        git.WaitForExit();
        return output;
    }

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

    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void AVsCodeIconThemeMatchesFilesAndFoldersByNameExtensionAndLanguage()
    {
        const string json = """
            {
              "iconDefinitions": {
                "file": { "iconPath": "../icons/file.svg" },
                "folder": { "iconPath": "../icons/folder.svg" },
                "folderOpen": { "iconPath": "../icons/folder-open.svg" },
                "java": { "iconPath": "../icons/java.svg" },
                "srcFolder": { "iconPath": "../icons/src.svg" }
              },
              "file": "file",
              "folder": "folder",
              "folderExpanded": "folderOpen",
              "fileExtensions": { "java": "java", "d.ts": "java" },
              "folderNames": { "src": "srcFolder" },
              "languageIds": { "java": "java" },
              "light": { "fileExtensions": { "java": "file" } }
            }
            """;
        ThemeRead<VsCodeIconTheme> read = VsCodeIconThemes.ReadTheme("icons/theme.json", "Test Icons", Encoding.UTF8.GetBytes(json));
        VsCodeIconTheme theme = Assert.IsType<VsCodeIconTheme>(read.Read);
        Assert.Equal("icons/java.svg", theme.Icons["java"]);
        Assert.Equal(new VsCodeIconMatch("java", true), theme.FileIcon("Main.java", null, dark: true, () => "java"));
        Assert.Equal(new VsCodeIconMatch("file", true), theme.FileIcon("Main.java", null, dark: false, () => "java"));
        Assert.Equal(new VsCodeIconMatch("java", true), theme.FileIcon("types.d.ts", null, dark: true, () => null));
        Assert.Equal(new VsCodeIconMatch("file", false), theme.FileIcon("notes.txt", null, dark: true, () => "text"));
        Assert.Equal(new VsCodeIconMatch("srcFolder", true), theme.FolderIcon("src", open: false, dark: true));
        Assert.Equal(new VsCodeIconMatch("folderOpen", false), theme.FolderIcon("other", open: true, dark: true));
    }

    [Fact]
    public void AnIconThemesSvgsTogetherAreHeldToTheirBudgetAndReadingStopsThere()
    {
        Dictionary<string, string> icons = [];
        for (int i = 0; i < 500; i++)
        {
            icons[$"icon{i}"] = $"icons/{i}.svg";
        }
        VsCodeIconAssociations empty = new(null, null, null, new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>());
        VsCodeIconTheme theme = new("Big", icons, empty, empty);
        byte[] big = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\">" + new string('x', 200_000) + "</svg>");
        int reads = 0;
        (Dictionary<string, byte[]> svgs, IReadOnlyList<string> passed) = VsCodeIconThemes.Svgs(theme, _ =>
        {
            reads++;
            return (big, null);
        });
        Assert.True(svgs.Values.Sum(v => (long)v.Length) <= ThemeFiles.MostThemeIconBytes);
        Assert.True(reads < icons.Count, reads.ToString());
        Assert.Contains(passed, p => p.Contains("together", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void AThemeFileNamesItsIconsAndItsIconThemes()
    {
        const string json = """
            {
              "format": 1,
              "name": "Test Icons",
              "icons": { "FileIcon.Java": "icons/java.svg", "FileIcon.Folder": { "dark": "icons/folder-dark.svg", "light": "icons/folder-light.svg" } },
              "iconTheme": {
                "dark": { "file": "icons/dark-icons.json" },
                "light": { "id": "publisher.icons", "theme": "Light Icons", "version": "1.2.3" }
              }
            }
            """;
        ThemeRead<ThemeFile> read = ThemeFiles.ReadTheme("theme.json", Encoding.UTF8.GetBytes(json), ThemeResources.Kinds);
        ThemeFile theme = Assert.IsType<ThemeFile>(read.Read);
        Assert.Equal("icons/java.svg", theme.DarkIcons["FileIcon.Java"]);
        Assert.Equal("icons/java.svg", theme.LightIcons["FileIcon.Java"]);
        Assert.Equal("icons/folder-dark.svg", theme.DarkIcons["FileIcon.Folder"]);
        Assert.Equal("icons/folder-light.svg", theme.LightIcons["FileIcon.Folder"]);
        Assert.Equal("icons/dark-icons.json", theme.DarkIconTheme?.File);
        Assert.Equal("publisher.icons", theme.LightIconTheme?.Id);
        Assert.Equal("1.2.3", theme.LightIconTheme?.Version);
        Assert.Equal(2, theme.IconThemes.Count());
    }

    [AvaloniaFact]
    public async Task ADiffFollowsHeadWhenHeadMoves()
    {
        TextDocument mine = new("one\ntwo\n");
        FileDiff diff = FileDiff.Compare("one\n", mine.Snapshot);
        DiffView view = new("Main.java", diff, mine, editable: false);
        Assert.Single(view.Hunks);
        view.FollowHead("one\ntwo\n");
        await Until(() => view.Hunks.Count == 0);
        Assert.Equal("No differences", view.Said);
    }

    [AvaloniaFact]
    public async Task AHeadChangeDuringAnEditIsComparedOfBothSidesAsTheyStandAndNoStaleRollbackRuns()
    {
        TextDocument mine = new("one\ntwo\nthree\n");
        FileDiff diff = FileDiff.Compare("one\ntwo\n", mine.Snapshot);
        DiffView view = new("Main.java", diff, mine, editable: true);
        DiffHunk stale = view.Hunks[0];

        // HEAD moves and the file is edited before any comparison of the new sides can land.
        view.FollowHead("one\nTWO\nthree\n");
        mine.SetText("one\ntwo\nthree\nfour\n", SelectionSet.Single(0));

        // The differences shown are of neither side as it stands: rollback is refused, nothing written.
        Assert.False(view.RollsBack);
        Assert.NotNull(await view.RevertAsync(stale));
        Assert.Equal("one\ntwo\nthree\nfour\n", mine.Snapshot.ToString());

        await Until(() => view.Compared.Head == "one\nTWO\nthree\n"
            && ReferenceEquals(view.Compared.Text, mine.Snapshot));
        Assert.Equal("one\nTWO\nthree\n", view.Left.Document.Snapshot.ToString());
        Assert.Equal("one\ntwo\nthree\nfour\n", view.Right.Document.Snapshot.ToString());
        Assert.True(view.Hunks.Count >= 2, view.Said);
        Assert.True(view.RollsBack);
    }

    [AvaloniaFact]
    public async Task ADiffRefreshesItsMissingFilePaneAsHeadGainsAndLosesTheFile()
    {
        TextDocument mine = new("one\n");
        FileDiff diff = FileDiff.Compare("", mine.Snapshot);
        DiffView view = new("Main.java", diff, mine, editable: false, noFile: MergeSide.Left);
        Assert.Equal(MergeSide.Left, view.NoFile);
        Assert.False(view.Left.IsVisible);

        view.FollowHead("one\n");
        await Until(() => view.NoFile is null && view.Hunks.Count == 0);
        Assert.True(view.Left.IsVisible);

        view.FollowHead(null);
        await Until(() => view.NoFile == MergeSide.Left && view.Hunks.Count == 1);
        Assert.False(view.Left.IsVisible);
        Assert.Single(view.Hunks);
    }

    [AvaloniaFact]
    public async Task TheWindowChooserCommitAndPushVcsOperationsAndNewBranchRun()
    {
        Write("Main.java", "a\nB\nc\n");
        EditorWindow window = await OpenAsync();
        try
        {
            await Until(() => window.Vcs.Changes.Count == 1);

            // Choose Run Configuration: Current File first, Edit Configurations last, no command line typed.
            RunOffersPopup chosen = window.ShowConfigurationChoice(debug: false)!;
            Assert.NotNull(chosen);
            Assert.Contains(chosen.Rows, r => r.Label == "Current File");
            Assert.Contains(chosen.Rows, r => r.Label == "Edit Configurations…");
            Assert.DoesNotContain(chosen.Rows, r => r.Command is not null);
            chosen.Choose();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.SearchShown);

            // VCS Operations: the Git menu's actions that can run here, itself not among them.
            VcsOperationsPopup operations = window.ShowVcsOperations(window.Actions.Registry.Context())!;
            Assert.NotNull(operations);
            Assert.Contains(operations.Operations, a => a.Id == AppActions.Commit);
            Assert.Contains(operations.Operations, a => a.Id == AppActions.NewBranch);
            // No remote is configured, so Push cannot run here and is not offered.
            Assert.DoesNotContain(operations.Operations, a => a.Id == AppActions.Push);
            Assert.DoesNotContain(operations.Operations, a => a.Id == AppActions.VcsOperations);
            operations.Choose();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Commit));

            // Commit and Push outside the Commit window shows it instead.
            Assert.NotNull(window.Actions.Registry[A.CommitAndPush]);

            // New Branch from the head, checked out (the change committed first, so no checkout question).
            Git("add", ".");
            Git("commit", "-q", "-m", "change");
            await Until(() => window.Vcs.Changes.Count == 0);
            window.ShowNewBranch(window.Actions.Registry.Context());
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            popup.Text = "feature2";
            await popup.SubmitAsync();
            await Until(() => window.BranchShown == "feature2");
            Assert.Equal("feature2", window.BranchShown);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task SkipCommitLeavesTheConflictedCommitOutOfTheRebase()
    {
        Git("checkout", "-q", "-b", "feature");
        Write("Main.java", "a\nfeature\nc\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "feature");
        Git("checkout", "-q", "main");
        Write("Main.java", "a\nmain\nc\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "main");
        Git("checkout", "-q", "feature");
        Git("rebase", "main");

        EditorWindow window = await OpenAsync();
        try
        {
            await Until(() => window.Vcs.Merge.Operation == MergeOperation.Rebase);
            Assert.Equal(MergeOperation.Rebase, window.Vcs.Merge.Operation);
            Assert.Null(window.Vcs.WhyNotSkip);
            VcsOutcome skipped = await window.Vcs.SkipRebaseAsync();
            Assert.True(skipped.Succeeded, skipped.Message);
            await Until(() => window.Vcs.Merge.Operation != MergeOperation.Rebase);
            Assert.NotEqual(MergeOperation.Rebase, window.Vcs.Merge.Operation);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task ProblemsFilterNarrowsAndWideLayoutAndPlainFoldersFollowSettings()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ProblemsTool.Update([
                new JvmDiagnostic(Path.Combine(root, "Main.java"), 0, 0, 0, 1, JvmDiagnosticSeverity.Error, "broken one"),
                new JvmDiagnostic(Path.Combine(root, "Other.java"), 1, 0, 1, 1, JvmDiagnosticSeverity.Warning, "slow two"),
            ], root);
            Assert.Equal(2, window.ProblemsTool.Shown.Count());
            window.ProblemsTool.Filter.Text = "broken";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.ProblemsTool.Shown);
            window.ProblemsTool.Filter.Text = string.Empty;

            window.SettingsKept.Update(s => s with { WideLayout = WideLayout.Always });
            await Until(() => window.ToolDock.IsWide);
            Assert.True(window.ToolDock.IsWide);
            Assert.NotNull(window.ToolDock.Capture().Wide);

            window.SettingsKept.Update(s => s with { WideLayout = WideLayout.Never, PlainFolderIcons = false });
            await Until(() => !window.ToolDock.IsWide && !FileIcons.ShowsPlainFolders);
            Assert.False(window.ToolDock.IsWide);
            Assert.False(FileIcons.ShowsPlainFolders);
        }
        finally
        {
            window.SettingsKept.Update(s => new AppSettings());
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }
}
