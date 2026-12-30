// After Passenger 464b9ec64 tests/Passenger.Tests/TerminalTests.cs, tests/Passenger.UnitTests/Core/TerminalProgramsTests.cs and Terminal/TerminalScreenTests.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Terminal;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a tab of the Terminal is called: what runs in its shell, its folder at a prompt, or the person's name for it, which comes back with the folder.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class TerminalTabNamesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer names ");
    private readonly string other = TestFolders.Create("wayfarer-names-other-");
    private readonly string state = TestFolders.Create("wayfarer-names-state-");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public TerminalTabNamesTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "inner"));
        WorkspaceTrust.Trust(root);
        WorkspaceTrust.Trust(other);
    }

    public void Dispose()
    {
        foreach (string folder in new[] { root, other })
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder) ?? folder);
            TestFolders.Delete(folder);
        }
        TestFolders.Delete(state);
    }

    /// <summary>What a folder keeps lies in a folder of its own, as in the state's.</summary>
    private string CacheOf(string folder) => Path.Combine(Directory.CreateDirectory(Path.Combine(state, Path.GetFileName(folder))).FullName, WorkspaceModelCache.FileName);

    private async Task<EditorWindow> OpenAsync(string folder, (string App, string[] Arguments) shell)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.Width, window.Height) = (1200, 800);
        window.TerminalPanel.Shell = shell;
        window.WorkspaceCache = CacheOf(folder);
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        return window;
    }

    private static Task TitledAsync(EditorWindow window, string expected, string what) => Wait.UntilAsync(() => window.TerminalPanel.ActiveTab?.Title == expected, $"{what} to be called '{expected}'",
        () => $"The tabs are [{string.Join(", ", window.TerminalPanel.Tabs.Select(tab => tab.Title))}]", TimeSpan.FromSeconds(20), cancel: Cancel);

    private static void Run(EditorWindow window, string command)
    {
        TerminalSession shell = window.TerminalPanel.Active!;
        shell.Write(command + "\r");
        shell.Screen.Entered();
    }

    public static TheoryData<string> Shells => [.. new[] { "/bin/zsh", "/bin/bash" }.Where(File.Exists)];

    [AvaloniaTheory]
    [MemberData(nameof(Shells))]
    public async Task AShellsTabIsCalledAfterWhatRunsInItThenItsFolderOrThePersonsNameForIt(string shell)
    {
        (string, string[]) started = (shell, shell.EndsWith("zsh", StringComparison.Ordinal) ? ["-i"] : ["--norc", "-i"]);
        string called = Path.GetFileName(root);
        EditorWindow window = await OpenAsync(root, started);
        try
        {
            TerminalPanel panel = window.TerminalPanel;
            window.ToolDock.Show(ToolWindowIds.Terminal);
            await Wait.UntilAsync(() => panel.Active?.Screen.AtOwnPrompt == true, "the first prompt", limit: TimeSpan.FromSeconds(20), cancel: Cancel);
            await TitledAsync(window, called, "a shell at its prompt");
            Run(window, "sleep 600");
            await TitledAsync(window, "sleep", "a shell running sleep");
            panel.Active!.Write("\x03");
            await TitledAsync(window, called, "a shell back at its prompt");
            Run(window, "cd inner");
            await TitledAsync(window, "inner", "a shell in another folder");
            // Links to paths look there too.
            Assert.Equal(Path.Combine(root, "inner"), panel.ActiveFolder);

            await panel.NewSessionAsync(Path.Combine(root, "inner"));
            await TitledAsync(window, "inner (2)", "a second shell in the folder");
            Assert.True(panel.CloseTab());
            await TitledAsync(window, "inner", "the first shell");

            Assert.True(window.Actions.TryExecute(AppActions.RenameTerminalTab));
            await Wait.UntilAsync(() => window.Asking is not null, "the name to be asked for");
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            TerminalTab mine = panel.ActiveTab!;
            popup.Text = "api server";
            await popup.SubmitAsync();
            Assert.Equal("api server", mine.Title);
            Run(window, "sleep 600");
            await Wait.UntilAsync(() => mine.Running == "sleep", "sleep to be seen", limit: TimeSpan.FromSeconds(20), cancel: Cancel);
            Assert.Equal("api server", mine.Title);
            panel.Active!.Write("\x03");
            await Wait.UntilAsync(() => mine.Running is null, "sleep to end", cancel: Cancel);

            // Another folder's shells do not take the name, and it is not kept with that folder.
            window.WorkspaceCache = CacheOf(other);
            await window.OpenWorkspaceAsync(other, Cancel);
            Assert.Empty(panel.GivenNames);
            await panel.NewSessionAsync();
            panel.Rename(panel.ActiveTab!, "elsewhere");
            Assert.Equal(["elsewhere"], window.Session!.TerminalNames.Names);
        }
        finally
        {
            window.Close();
        }

        window = await OpenAsync(root, started);
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            await Wait.UntilAsync(() => window.TerminalPanel.Active is { IsRunning: true }, "the named tab's shell", limit: TimeSpan.FromSeconds(20), cancel: Cancel);
            Assert.Equal(["api server"], window.TerminalPanel.Tabs.Select(tab => tab.Title));
            window.TerminalPanel.Rename(window.TerminalPanel.ActiveTab!, "");
            Assert.Equal(called, window.TerminalPanel.ActiveTab!.Title);
            Assert.Empty(window.Session!.TerminalNames.Names);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATerminalShownWhileItsFolderOpensWaitsForTheNamesItKeeps()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Started with sh");
        EditorWindow window = await OpenAsync(root, ("/bin/sh", []));
        window.Session!.TerminalNames.Names = ["kept", "also"];
        window.Close();

        window = EditorApplication.CreateWindow(null);
        try
        {
            window.TerminalPanel.Shell = ("/bin/sh", []);
            window.WorkspaceCache = CacheOf(root);
            window.Show();
            Task opening = window.OpenWorkspaceAsync(root, Cancel);
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await opening;
            await Wait.UntilAsync(() => window.TerminalPanel.Tabs.Count > 0 && window.TerminalPanel.Active is not null, "the tabs", cancel: Cancel);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["kept", "also"], window.TerminalPanel.Tabs.Select(tab => tab.Title));

            // Its menu closes the others, which the folder then keeps no more.
            Control tab = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(each => each.DataContext is TerminalTab { Given: "also" });
            tab.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
            MenuItem[] items = [.. tab.ContextMenu!.ItemsSource!.OfType<MenuItem>()];
            Assert.Equal(["Rename…", "Close", "Close Other Tabs", "New Terminal Session"], items.Select(item => item.Header?.ToString()));
            items[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            tab.ContextMenu.Close();
            Assert.Equal(["also"], window.TerminalPanel.Tabs.Select(each => each.Title));
            Assert.Equal(["also"], window.Session!.TerminalNames.Names);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ALineTypedAtAShellIsCalledByItsProgramAndThePlainWordsAfterIt()
    {
        foreach ((string line, string? called) in (ReadOnlySpan<(string, string?)>)
        [
            ("vim notes.txt", "vim"), ("npm run dev -- --port 3000", "npm run dev"), ("NODE_ENV=test PORT=1 npm test", "npm test"),
            ("./gradlew bootRun --info", "gradlew bootRun"), ("mysql -u root -psecret", "mysql"), ("git commit -m \"a b\"", "git commit"), ("ssh pat@host", "ssh"),
            ("cat log | less", "cat log"), ("", null), ("A=1", null), ("one two three four", "one two three"), (@"C:\Windows\System32\PING.EXE", "ping"), (@"C:\R\bin\R.exe", "R"),
        ])
        {
            Assert.Equal((line, called), (line, TerminalPrograms.CommandOf(line)));
        }
    }

    [Fact]
    public void APromptsMarkGivesTheFolderOfThisMachinesShellAlone()
    {
        TerminalScreen screen = new(80, 5) { OwnMark = "77" };
        int prompts = 0;
        screen.Prompted += () => prompts++;
        screen.Feed("\e]133;A;aid=4242;cwd=/far\a\r\n");
        Assert.Equal((0, null), (prompts, screen.WorkingDirectory));
        screen.Feed("\e]133;A;aid=77;cwd=/tmp/a;b\a");
        Assert.Equal((1, "/tmp/a;b"), (prompts, screen.WorkingDirectory));
        screen.Feed("\e]133;C;cmdline=npm run dev; ls\a");
        Assert.Equal("npm run dev; ls", screen.Command?.Line);
        // Made wider at a prompt, a terminal forgets the prompt's line, never whose shell runs what is typed next.
        screen.Feed("\r\n\e]133;A;aid=77\a");
        screen.Resize(85, 5);
        screen.Entered();
        Assert.True(screen.Command is { Own: true });
    }
}
