using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.1's window features in Wayfarer's window: Run Anything on Ctrl tapped twice, Help › Report a
/// Problem…'s filled-in and masked issue, the consoles' own font size, Settings' pages in a tree with a search landing on
/// a setting before a shortcut, words typed on a tool window's list going on in its filter, and a greyed action saying why.</summary>
public sealed class WindowFeaturesTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-window-").FullName);

    public WindowFeaturesTests() => File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />\n");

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

    /// <summary>Ctrl tapped twice opens Run Anything over the folder's configurations: Current File, greyed with why where
    /// there is no main class; what is typed is offered last as a command line, which runs in a new Terminal tab and is kept
    /// with the folder, offered again first among the recent, and forgotten by Delete.</summary>
    [AvaloniaFact]
    public async Task RunAnythingOpensOnCtrlTwiceAndRunsACommandLineInTheTerminal()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("Run", MainMenuPlaces.Of(AppActions.RunAnything)[0].Path);
            window.Session!.RecentCommands.Forget("echo wayfarer-run-anything");
            TapTwice(window, Key.LeftCtrl, PhysicalKey.ControlLeft);
            RunOffersPopup popup = Assert.IsType<RunOffersPopup>(window.SearchShown);
            RunOffer current = Assert.Single(popup.Rows);
            Assert.Equal("Current File", current.Label);
            Assert.NotNull(current.Refused);

            popup.Query = "echo wayfarer-run-anything";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new RunOffer("echo wayfarer-run-anything", RunOffersPopup.InTerminal, Command: "echo wayfarer-run-anything"), popup.Rows[^1]);
            popup.Selected = popup.Rows[^1];
            popup.Choose();
            await Until(() => window.Session.RecentCommands.Read().Contains("echo wayfarer-run-anything"));
            Assert.Equal("echo wayfarer-run-anything", window.Session.RecentCommands.Read()[0]);
            Assert.NotNull(window.TerminalPanel.Active);

            RunOffersPopup again = window.ShowRunAnything()!;
            RunOffer recent = again.Rows.Single(r => r.Recent);
            Assert.Equal("echo wayfarer-run-anything", recent.Command);
            again.Selected = recent;
            again.QueryBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, KeyModifiers = KeyModifiers.None });
            Assert.DoesNotContain(again.Rows, r => r.Recent);
            Assert.DoesNotContain("echo wayfarer-run-anything", window.Session.RecentCommands.Read());
            again.GiveUp();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Shift tapped twice still opens Search Everywhere, the double tap heard as its second tap is let go; a
    /// modifier tapped once, or a key between the taps, opens nothing.</summary>
    [AvaloniaFact]
    public async Task ShiftTwiceOpensSearchEverywhereAndAKeyBetweenTheTapsOpensNothing()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
            window.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.SearchShown);

            // A click between the taps ends the double tap begun.
            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            window.MouseDown(new Avalonia.Point(5, 5), MouseButton.Left);
            window.MouseUp(new Avalonia.Point(5, 5), MouseButton.Left);
            window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.SearchShown);

            TapTwice(window, Key.LeftShift, PhysicalKey.ShiftLeft);
            Assert.NotNull(window.SearchShown);
            Assert.IsNotType<RunOffersPopup>(window.SearchShown);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Enter takes the command line typed over a longer one run before that it only begins; a configuration found
    /// comes first, and an entry of the very words typed is taken as it is.</summary>
    [AvaloniaFact]
    public void RunAnythingTakesWhatIsTypedOverALongerRecentCommand()
    {
        RunOffersPopup popup = new("Run Anything", string.Empty,
            [new RunOffer("Hello app", "Gradle: run", Configuration: Guid.NewGuid().ToString()),
                new RunOffer("echo hello world", "Recent", Command: "echo hello world") { Recent = true },
                new RunOffer("echo hi", "Recent", Command: "echo hi") { Recent = true }], "Nothing");
        popup.Query = "echo hello";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("echo hello", popup.Selected?.Command);
        popup.Query = "echo hi";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("echo hi", popup.Selected?.Command);
        Assert.True(popup.Selected?.Recent);
        popup.Query = "hello app";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Hello app", popup.Selected?.Label);
    }

    /// <summary>A command line forgotten while the folder's state could not be written stays forgotten once it can be.</summary>
    [Fact]
    public void ACommandForgottenWhileUnwritableStaysForgotten()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string folder = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
        string file = Path.Combine(folder, "run-commands.json");
        RecentCommands commands = new(file);
        commands.Ran("a");
        commands.Ran("b");
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            commands.Forget("a");
            Assert.Equal(["b"], commands.Read());
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        commands.Ran("c");
        Assert.Equal(["c", "b"], new RecentCommands(file).Read());
    }

    /// <summary>A report names a log inside a state folder WAYFARER_SETTINGS names by its place there alone, as no mask
    /// knows that folder; any other log path is left whole for the masks.</summary>
    [Fact]
    public void AReportNamesALogInANamedStateFolderByItsPlaceThere()
    {
        Assert.Equal("<WAYFARER_SETTINGS>/logs/ide.log", ReportFacts.LogShown("/mnt/clients/orchid/state/logs/ide.log", "/mnt/clients/orchid/state"));
        Assert.Equal("/home/ann/.local/share/Wayfarer/logs/ide.log", ReportFacts.LogShown("/home/ann/.local/share/Wayfarer/logs/ide.log", "/mnt/clients/orchid/state"));
        Assert.Equal("/home/ann/.local/share/Wayfarer/logs/ide.log", ReportFacts.LogShown("/home/ann/.local/share/Wayfarer/logs/ide.log", null));
    }

    /// <summary>Help › Report a Problem… opens Wayfarer's own new-issue page with the form and this build's facts filled in,
    /// and nothing private: the open folder, the home folder, the user's name and a URL's password and query values masked.</summary>
    [AvaloniaFact]
    public async Task ReportAProblemFillsInWayfarersNewIssueWithNothingPrivate()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Equal("Help", MainMenuPlaces.Of(AppActions.ReportProblem)[0].Path);
            Uri address = await window.ProblemReportAddressAsync();
            Assert.StartsWith("https://github.com/kzagoris/wayfarer-wanderer/issues/new?body=", address.AbsoluteUri);
            string body = Uri.UnescapeDataString(address.Query);
            Assert.Contains("**Now:**", body);
            Assert.Contains($"- Version: {OwnVersion.Shown}", body);
            Assert.Contains("- System: ", body);
            Assert.Contains("- Theme: ", body);
            Assert.Contains("nothing is sent until you do", body);
            Assert.DoesNotContain("Passenger", body);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.DoesNotContain(home, body);
            Assert.Contains("- Log: ~", body);

            ReportPrivacy privacy = new("/home/ann", "ann", "anns-laptop", [root]);
            string masked = privacy.Masked($"Ann's {root}/src/A.java, /home/ann/.config and /home/anna, on anns-laptop as ann, "
                + "from https://ann:hunter2@example.com/themes/?token=abc123");
            // A name is masked wherever it stands as a word, in any letter case.
            Assert.Equal($"{ReportPrivacy.UserShown}'s {ReportPrivacy.FolderShown}/src/A.java, ~/.config and /home/anna, on {ReportPrivacy.ComputerShown} as {ReportPrivacy.UserShown}, "
                + $"from https://{ReportPrivacy.UserShown}:••••@example.com/themes/?token=••••", masked);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The consoles' text follows the editor's font size until Settings › Build, Run and Debug › Run › Console
    /// font size gives it one of its own: the Run and Debug consoles, the Build window's output and a test's output take it, the
    /// terminal keeps its own; Same as the editor gives it back.</summary>
    [AvaloniaFact]
    public void ConsolesTakeTheirOwnFontSizeAndFollowTheEditorsUntilGivenOne()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { EditorFontSize = 17, ConsoleFontSize = null, TerminalFontSize = 13 });
            Dispatcher.UIThread.RunJobs();
            Assert.All(Consoles(window), size => Assert.Equal(17, size));
            Assert.Equal(13, window.TerminalPanel.View.FontSize);

            SettingsDialog dialog = window.ShowSettings(SettingsDialog.RunPage);
            Assert.Equal(["Console font size"], dialog.Shown);
            dialog.Change(s => s with { ConsoleFontSize = 18 });
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            Assert.All(Consoles(window), size => Assert.Equal(18, size));
            Assert.Equal(13, window.TerminalPanel.View.FontSize);
            window.SettingsKept.Update(s => s with { EditorFontSize = 20 });
            Dispatcher.UIThread.RunJobs();
            Assert.All(Consoles(window), size => Assert.Equal(18, size));

            window.SettingsKept.Update(s => s with { ConsoleFontSize = null });
            Dispatcher.UIThread.RunJobs();
            Assert.All(Consoles(window), size => Assert.Equal(20, size));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }

        // Each read shown, as a tool window's text follows the size in force while it is in the window.
        static double[] Consoles(EditorWindow window) =>
        [
            Shown(window, ToolWindowIds.Run, () => window.RunTool.Console.View.FontSize),
            Shown(window, ToolWindowIds.Debug, () =>
            {
                window.DebugTool.ShowTab(console: true);
                window.UpdateLayout();
                return window.DebugTool.Console.View.FontSize;
            }),
            Shown(window, ToolWindowIds.Build, () => window.BuildTool.GetLogicalDescendants().OfType<ListBox>().Single().FontSize),
            Shown(window, ToolWindowIds.Tests, () => window.TestsTool.GetLogicalDescendants().OfType<Passenger.Editor.CodeEditor>()
                .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Test output").FontSize),
        ];

        static double Shown(EditorWindow window, string id, Func<double> size)
        {
            window.ToolDock.Show(id);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            return size();
        }
    }

    /// <summary>Settings lists its pages in a tree of groups: the top level at first, a page's group opened as it is
    /// chosen, a group with no rows of its own listing the pages under it; a message names a page by its path. A search
    /// opens the groups over what it keeps and lands on the first page a setting matched, after the Keymap's shortcuts.</summary>
    [AvaloniaFact]
    public void SettingsPagesStandInATreeAndASearchLandsOnASettingBeforeAShortcut()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            Assert.Equal([SettingsDialog.Appearance, SettingsDialog.AccessibilityPage, SettingsDialog.SystemPage, SettingsDialog.KeymapPage,
                SettingsDialog.EditorPage, SettingsDialog.ExplorerPage, SettingsDialog.TerminalPage, SettingsDialog.VersionControlPage, SettingsDialog.BuildRunDebugPage,
                SettingsDialog.LanguagesPage, SettingsDialog.McpServerPage], dialog.Listed);
            Assert.Equal("Settings | System Settings | Trusted Folders", SettingsDialog.PlaceOfPage(SettingsDialog.TrustPage));

            dialog.Page = SettingsDialog.CodeFoldingPage;
            Assert.Contains("  " + SettingsDialog.CodeFoldingPage, dialog.Listed);
            Assert.Equal(SettingsDialog.CodeFoldingPage, dialog.Page);

            dialog.Page = SettingsDialog.LanguagesPage;
            (string page, string said) = Assert.Single(dialog.Links);
            Assert.Equal(SettingsDialog.JavaLanguageServerPage, page);
            Assert.Equal(SettingsDialog.AboutOf(SettingsDialog.JavaLanguageServerPage), said);

            // Soft-Wrap's shortcut on the Keymap page comes first in the tree; the search lands on the Editor's setting.
            dialog.Query = "soft wrap";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(SettingsDialog.KeymapPage, dialog.Pages);
            Assert.Equal(SettingsDialog.EditorPage, dialog.Page);
            Assert.Contains("Soft-wrap these files", dialog.Shown);

            // A group's name finds what is under it.
            dialog.Query = "languages";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([SettingsDialog.JavaLanguageServerPage], dialog.Pages);
            Assert.Contains("  " + SettingsDialog.JavaLanguageServerPage, dialog.Listed);
        }
        finally
        {
            dialog.Close();
            window.Close();
        }
    }

    /// <summary>A tool window's filter over its list: words typed on the list go on in the filter, Down gives the list the
    /// keys on its first row, Enter does what the list's Enter does, and Escape empties the filter.</summary>
    [AvaloniaFact]
    public void WordsTypedOnAToolWindowsListGoOnInItsFilter()
    {
        TextBox filter = SearchBox.Of("Filter");
        ListBox list = new() { ItemsSource = new[] { "alpha", "beta" } };
        int entered = 0;
        ListFilter.Over(filter, list, enter: () => entered++);
        Window host = new() { Content = new DockPanel { Children = { filter, list } } };
        host.Show();
        try
        {
            list.SelectedIndex = 0;
            ListKeys.Hold(list);
            Dispatcher.UIThread.RunJobs();
            Control row = list.ContainerFromIndex(0)!;
            row.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "be", Source = row });
            Assert.Equal("be", filter.Text);
            Assert.True(filter.IsFocused);

            list.SelectedItem = null;
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.None });
            Assert.Equal("alpha", list.SelectedItem);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.Equal(1, entered);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None });
            Assert.Equal(string.Empty, filter.Text);
        }
        finally
        {
            host.Close();
        }
    }

    /// <summary>A greyed toolbar button says why in its tip, after its name, and Find Action's greyed row does too.</summary>
    [AvaloniaFact]
    public void AGreyedActionSaysWhyInItsTip()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.UpdateToolbar();
            Button build = window.GetVisualDescendants().OfType<Button>().First(b => ActionButtons.GetAction(b) == EditorActions.Build);
            Assert.False(build.IsEnabled);
            Assert.Equal($"{ActionTips.Of(build)}: {window.Actions.Registry.WhyNot(EditorActions.Build, window.Actions.Registry.Context())}", ToolTip.GetTip(build));
            Assert.True(ToolTip.GetShowOnDisabled(build));

            ActionPopup find = window.ShowFindAction("Run Anything");
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control row = find.GetVisualDescendants().OfType<ShrinkingRow>().First(p => p.DataContext is IdeAction { Id: AppActions.RunAnything });
            Assert.Equal(Refusals.NoFolder, ToolTip.GetTip(row));
            find.GiveUp();
        }
        finally
        {
            window.Close();
        }
    }

    private static void TapTwice(EditorWindow window, Key key, PhysicalKey physical)
    {
        RawInputModifiers held = key is Key.LeftCtrl or Key.RightCtrl ? RawInputModifiers.Control : RawInputModifiers.Shift;
        for (int tap = 0; tap < 2; tap++)
        {
            window.KeyPress(key, held, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
        Dispatcher.UIThread.RunJobs();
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

    /// <summary>Waits, the UI thread turning, until <paramref name="done"/> holds or ten seconds pass.</summary>
    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
