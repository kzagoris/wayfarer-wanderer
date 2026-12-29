using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.State;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Welcome;

namespace WayfarerWanderer.Tests;

/// <summary>The window's start as Wayfarer's own: the Welcome screen while nothing is open, the first start's question of
/// the theme, Settings' pages, and the recent folders kept.</summary>
public class WelcomeTests
{
    private static string Fixture(string relative) =>
        Repo.At("tests/fixtures/jvm", relative);

    [AvaloniaFact]
    public void WelcomeShowsWhileNothingIsOpenAndSaysWayfarer()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.True(window.Welcome.IsEffectivelyVisible);
            Assert.False(window.Editor.IsVisible);
            Assert.Contains("Welcome to Wayfarer Wanderer", window.Welcome.Heading);
            Assert.DoesNotContain("Passenger", window.Welcome.Heading);
            // Wayfarer's own version, as Directory.Build.props declares it, not the vendored libraries'.
            var declared = System.Xml.Linq.XDocument.Load(Repo.At("Directory.Build.props")).Descendants("Version").Single().Value;
            Assert.Equal(declared, OwnVersion.Shown);
            Assert.Contains($"Version {OwnVersion.Shown}.", window.Welcome.Heading);
            Assert.Equal("New Project", Words(window.Welcome.NewProjectButton).First());
            Assert.Equal("Open", Words(window.Welcome.OpenFolderButton).First());

            window.OpenSource(Fixture("maven/app/src/main/java/example/Main.java"));
            Assert.False(window.Welcome.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpeningAFolderPutsTheWelcomeAway()
    {
        string folder = TestFolders.Create("wayfarer-welcome-");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder);
            Assert.NotNull(window.Session);
            Assert.False(window.Welcome.IsVisible);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public void FirstStartAsksTheThemeInWayfarerAndKeepsTheAnswers()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            FirstStartView page = window.ShowFirstStart();
            window.UpdateLayout();
            Assert.Equal(FirstStartView.Screen.Theme, page.Shown);
            Assert.Equal([Themes.OwnName, "Cubicle", ThemeSource.HighContrast, "Tokyo Night", "Dracula", "Catppuccin"], page.Looks.Select(l => l.Name));
            foreach (FirstStartView.Look look in page.Looks)
            {
                Assert.True(AssetLoader.Exists(look.Picture(dark: true)), look.Name);
                Assert.True(AssetLoader.Exists(look.Picture(dark: false)), look.Name);
            }
            Assert.All(page.Tiles, tile => Assert.Equal(2, tile.GetVisualDescendantsOfType<Image>().Count()));
            string said = string.Join("\n", page.GetVisualDescendantsOfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("Welcome to Wayfarer Wanderer", said);
            Assert.DoesNotContain("Passenger", said);

            // The window under the page takes no keys: Find Action does not open.
            Assert.False(window.Welcome.IsEffectivelyEnabled);
            window.KeyPress(Key.A, (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift, PhysicalKey.A, "A");
            Assert.NotNull(window.FirstStart);

            page.ChooseLook(page.Looks.Single(l => l.Name == "Dracula"));
            Assert.Equal("Dracula", window.SettingsKept.Value.Look?.Name);
            Assert.Equal(FirstStartView.Screen.DarkOrLight, page.Shown);
            page.ChooseVariant(ThemeChoice.Dark);
            window.UpdateLayout();
            Assert.Equal(ThemeChoice.Dark, window.SettingsKept.Value.Theme);
            Assert.Equal(FirstStartView.Screen.Keymap, page.Shown);
            Assert.Equal(["Visual Studio", "VS Code", "IntelliJ IDEA", "Emacs"],
                page.Tiles.Select(t => Avalonia.Automation.AutomationProperties.GetName(t)));
            Assert.Contains(Passenger.Editor.Shortcut.Parse("control X , control F").Display().Shown,
                page.Tiles[3].GetVisualDescendantsOfType<TextBlock>().Select(t => t.Text));
            page.ChooseKeymap(Passenger.Editor.KeymapPreset.Emacs);
            Assert.Null(window.FirstStart);
            Assert.Equal(Passenger.Editor.KeymapPreset.Emacs, window.SettingsKept.Value.Keymap);
            Assert.True(window.Welcome.IsEffectivelyEnabled);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsListsWayfarersPagesAndItsOwnTheme()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            // In the tree's order, the pages with rows of their own (a group's own, Languages and Frameworks, lists those under it).
            Assert.Equal([SettingsDialog.Appearance, SettingsDialog.AccessibilityPage, SettingsDialog.SystemPage, SettingsDialog.DiagnosticsPage,
                SettingsDialog.KeymapPage, SettingsDialog.EditorPage, SettingsDialog.TypingPage, SettingsDialog.AnalysisPage, SettingsDialog.CodeFoldingPage, SettingsDialog.SavingPage, SettingsDialog.CodeStylePage, SettingsDialog.LiveTemplatesPage, SettingsDialog.PostfixCompletionPage, SettingsDialog.ExplorerPage, SettingsDialog.TerminalPage, SettingsDialog.VersionControlPage,
                SettingsDialog.RunPage, SettingsDialog.DebuggerPage, SettingsDialog.UnitTestsPage, SettingsDialog.JavaLanguageServerPage, SettingsDialog.McpServerPage], dialog.Pages);
            Assert.Contains(Themes.OwnName, dialog.ThemePicker.Listed);
            Assert.DoesNotContain("Passenger", dialog.ThemePicker.Listed);
            Assert.Contains("Check for updates automatically", ShownOn(dialog, SettingsDialog.SystemPage));
            Assert.Contains("Reopen projects on startup", ShownOn(dialog, SettingsDialog.SystemPage));

            // The keymap page lists the window's own actions with their keys.
            dialog.Page = SettingsDialog.KeymapPage;
            Assert.Contains("F9", dialog.ShortcutsShown(EditorActions.ToggleBreakpoint).Single());
            dialog.Rebind(EditorActions.ToggleBreakpoint, "shift F9");
            dialog.Ok();
            Assert.Equal(EditorActions.ToggleBreakpoint, AppActions.Keymap().ActionFor(new Passenger.Editor.Shortcut(new Passenger.Editor.Keystroke(Key.F9, KeyModifiers.Shift))));
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MenusShowTheirShortcutsAndEveryActionHasItsOwnName()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            MenuItem file = MenuNamed(window, "File");
            MenuItem settings = file.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == AppActions.ShowSettings);
            var expected = AppActions.Keymap().ShortcutsFor(AppActions.ShowSettings).First(s => s.Second is null).First;
            Assert.Equal(new KeyGesture(expected.Key, expected.Modifiers), settings.InputGesture);
            MenuItem toggle = MenuNamed(window, "Run").Items.OfType<MenuItem>().Single(i => (string?)i.Tag == EditorActions.ToggleBreakpoint);
            Assert.Equal(Key.F9, toggle.InputGesture?.Key);

            // Find Action and Settings' Keymap page list each action by a name no other action has.
            string[] titles = [.. window.Actions.Registry.Find("").Select(a => a.Title)];
            Assert.Empty(titles.GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key));
            Assert.Contains("Debug Tool Window", titles);
        }
        finally
        {
            window.Close();
        }
    }

    private static MenuItem MenuNamed(EditorWindow window, string header) => window.MainMenuNamed(header);

    private static string[] Ids(MenuItem menu) => [.. menu.Items.Select(i => i is MenuItem item ? item.Tag as string ?? (string)item.Header! : "-")];

    [AvaloniaFact]
    public void MainMenuFollowsIdeasMenusAndGreysWhatCannotRun()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // The menus the actions name a place in, in IntelliJ IDEA's order; none empty.
            Assert.Equal(["File", "Edit", "View", "Navigate", "Code", "Refactor", "Build", "Run", "Tests", "Tools", "Git", "Window", "Help"],
                window.MainMenuEntries.Select(m => m.Title));
            // Window: Editor Tabs (the tabs and the splits), then Move to Opposite Group and Open in New Window,
            // then Next and Previous Region.
            Assert.Equal(["Editor Tabs", "-", AppActions.MoveToOppositeGroup, AppActions.OpenInNewWindow, "-", AppActions.NextRegion, AppActions.PreviousRegion], Ids(MenuNamed(window, "Window")));
            MenuItem editorTabs = MenuNamed(window, "Window").Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Editor Tabs");
            Assert.Equal([AppActions.NextTab, AppActions.PreviousTab, AppActions.PinTab, "-", AppActions.CloseTab, AppActions.CloseOtherTabs,
                AppActions.CloseAllTabs, AppActions.CloseUnpinned, AppActions.CloseTabsLeft, AppActions.CloseTabsRight, "-", AppActions.ReopenClosedTab,
                AppActions.SplitRight, AppActions.SplitDown, AppActions.Unsplit, AppActions.UnsplitAll, AppActions.NextSplit, AppActions.PreviousSplit],
                Ids(editorTabs));
            // File: projects (Recent Projects among them, then Close Project), saving and the file's properties, settings,
            // Exit; split by separators. Of the linked builds only the two that lead to a first one.
            Assert.Equal([EditorActions.NewProject, EditorActions.OpenWorkspace, EditorActions.OpenSource, AppActions.CloneRepository,
                MainMenu.RecentProjects, AppActions.CloseSolution, "-", EditorActions.SaveSource, AppActions.SaveAll, "File Properties", "-",
                AppActions.ShowSettings, EditorActions.ProjectStructure, EditorActions.LinkBuild, EditorActions.LinkedBuilds, "Local History", "-", AppActions.Exit], Ids(MenuNamed(window, "File")));
            MenuItem file = MenuNamed(window, "File");
            // Local History, as IntelliJ IDEA's: Show History, then the project's, Recent Changes and Put Label.
            MenuItem localHistory = file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Local History");
            Assert.Equal([AppActions.ShowLocalHistory, "-", AppActions.ShowProjectHistory, AppActions.RecentChanges, AppActions.PutLabel], Ids(localHistory));
            Assert.Equal(["Open…", "Save"], file.Items.OfType<MenuItem>()
                .Where(i => (string?)i.Tag is EditorActions.OpenWorkspace or EditorActions.SaveSource).Select(i => (string?)i.Header));
            // File Properties holds the status bar widgets' menus, as IntelliJ IDEA's does.
            MenuItem properties = file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "File Properties");
            Assert.Equal([AppActions.FileEncoding, "Line Separators", AppActions.FileIndentation], Ids(properties));
            // Build: the project and the open file's module, packaging, then the build tool's own; with nothing open, each is
            // greyed, and the build tool's are named for none.
            MenuItem build = MenuNamed(window, "Build");
            Assert.Equal([EditorActions.Build, EditorActions.BuildModule, EditorActions.Rebuild, EditorActions.Clean, "-", EditorActions.Package, "-",
                EditorActions.ReloadProject, EditorActions.ExecuteBuildTask], Ids(build));
            Assert.Equal(["Build Project", "Build Module", "Rebuild Project", "Clean Project", "Package Project", "Reload Project", "Execute Build Task…"],
                build.Items.OfType<MenuItem>().Select(i => (string?)i.Header));
            Assert.All(build.Items.OfType<MenuItem>(), item => Assert.False(item.IsEnabled));
            Assert.Equal(Refusals.NoFolder, ToolTip.GetTip(build.Items.OfType<MenuItem>().First()));
            // Nothing is open: Close Project is greyed and says why.
            MenuItem close = MenuNamed(window, "File").Items.OfType<MenuItem>().Single(i => (string?)i.Tag == AppActions.CloseSolution);
            Assert.Equal("Close Project", close.Header);
            Assert.False(close.IsEnabled);
            Assert.Equal(Refusals.NoFolder, ToolTip.GetTip(close));
            // View lists every tool window.
            MenuItem toolWindows = MenuNamed(window, "View").Items.OfType<MenuItem>().Single(i => (string?)i.Header == MainMenu.ToolWindows);
            Assert.Contains("Project", toolWindows.Items.OfType<MenuItem>().Select(i => (string?)i.Header));
            // Settings' Keymap page says where the menu lists an action.
            Assert.Equal("File", window.Actions.Registry[AppActions.CloseSolution]!.Menus.Single().Path);
            // The toolbar's widgets say nothing is open.
            Assert.Equal("No project", Assert.IsType<DockPanel>(window.ProjectWidget.Content).Children.OfType<TextBlock>().Single().Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HelpAboutShowsTheBuildAndLinksTheWebsiteAndTheRepository()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // Help: Find Action and Report a Problem…, the updates, then About on its own.
            Assert.Equal([AppActions.FindAction, AppActions.ReportProblem, "-", AppActions.CheckForUpdates, AppActions.RestartToUpdate, AppActions.WhatsNew, "-", AppActions.About],
                Ids(MenuNamed(window, "Help")));
            window.Actions.Registry.Run(AppActions.About);
            AboutDialog shown = Assert.Single(window.OwnedWindows.OfType<AboutDialog>());
            Assert.Equal("About Wayfarer Wanderer", shown.Title);
            // Clicking "What's new" in About closes About and opens the What's New editor tab (not GitHub).
            shown.WhatsNewLink.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(window.OwnedWindows.OfType<AboutDialog>());
            Assert.NotNull(window.WhatsNewShown);
            Assert.Equal($"What's New in {OwnVersion.Shown}", window.EditorTabs.Active?.Title);
            Assert.False(window.Editor.IsVisible);
            Assert.False(window.Welcome.IsVisible);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            Assert.Null(window.WhatsNewShown);
            Assert.True(window.Welcome.IsVisible);

            bool whatsNewOpened = false;
            AboutDialog about = new(() => whatsNewOpened = true);
            List<Uri> opened = [];
            about.Opening = opened.Add;
            about.Show(window);
            foreach (Button link in new[] { about.WebsiteLink, about.RepositoryLink, about.LicenseLink })
            {
                link.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            Assert.Equal([new Uri("https://wayfarer-wanderer-ide.net/"), new Uri("https://github.com/kzagoris/wayfarer-wanderer"),
                new Uri("https://github.com/kzagoris/wayfarer-wanderer/blob/main/LICENSE")], opened);
            Assert.True(Directory.Exists(AboutDialog.Notices));
            Assert.Contains(Product.Runtime, about.Facts.Text);
            Assert.StartsWith($"Wayfarer Wanderer {OwnVersion.Shown}\nCommit: ", AboutDialog.Details);
            Assert.Equal(AboutDialog.Details, about.CopyDetails.Text);
            about.WhatsNewLink.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(whatsNewOpened);
            about.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CloseProjectLeavesTheFolderForTheWelcomeScreen()
    {
        string folder = TestFolders.Create("wayfarer-close-");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder);
            window.UpdateToolbar();
            Assert.Equal(Path.GetFileName(folder), Assert.IsType<DockPanel>(window.ProjectWidget.Content).Children.OfType<TextBlock>().Single().Text);
            Assert.True(MenuNamed(window, "File").Items.OfType<MenuItem>().Single(i => (string?)i.Tag == AppActions.CloseSolution).IsEnabled);

            await window.CloseProjectAsync();
            Assert.Null(window.Session);
            Assert.True(window.Welcome.IsVisible);
            Assert.Equal("Wayfarer Wanderer", window.Title);
            Assert.Equal("No project", Assert.IsType<DockPanel>(window.ProjectWidget.Content).Children.OfType<TextBlock>().Single().Text);
            Assert.False(MenuNamed(window, "File").Items.OfType<MenuItem>().Single(i => (string?)i.Tag == AppActions.CloseSolution).IsEnabled);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task ToolbarHasProjectStructureBesideSettingsOnceAProjectIsOpen()
    {
        string folder = TestFolders.Create("wayfarer-structure-");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            List<Button> bound = [.. Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Button>().Where(b => ActionButtons.GetAction(b) is not null)];
            Button structure = bound.Single(b => ActionButtons.GetAction(b) == EditorActions.ProjectStructure);
            Assert.Equal(AppActions.ShowSettings, ActionButtons.GetAction(bound[bound.IndexOf(structure) + 1]));
            Assert.StartsWith("Project Structure", ToolTip.GetTip(structure) as string);
            window.UpdateToolbar();
            Assert.False(structure.IsEnabled);

            await window.OpenWorkspaceAsync(folder);
            window.UpdateToolbar();
            Assert.True(structure.IsEnabled);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public void ProjectBadgeTakesTheFirstLettersOfItsWords() =>
        Assert.Equal(["WW", "TE", "A"], new[] { "wayfarer-wanderer", "test", "a" }.Select(EditorWindow.Badge));

    [Fact]
    public void TrustTakenBackInSettingsEndsTheRepositorysTrustAndKeepsOtherAnswers()
    {
        string repository = TestFolders.Create("wayfarer-trust-");
        string project = Path.Combine(repository, "app");
        string other = TestFolders.Create("wayfarer-other-");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        Directory.CreateDirectory(project);
        try
        {
            // Trusting the project trusts its repository, and that is what is kept.
            WorkspaceTrust.Trust(project);
            string keptFolder = EditorWindow.TrustKeptFor(project);
            Assert.True(PathNames.Same(repository, keptFolder));
            TrustState shown = new TrustState().With(keptFolder);

            // Another Wayfarer declined a folder after the page opened: Apply keeps that answer.
            TrustState keptNow = shown.Declined(other);
            TrustState applied = EditorWindow.PutInForce(keptNow, shown, shown.Forgotten(keptFolder));
            Assert.False(WorkspaceTrust.Trusts(project));
            Assert.Empty(applied.Trusted);
            Assert.Equal([other], applied.Untrusted);
        }
        finally
        {
            WorkspaceTrust.TakeBack(repository);
            TestFolders.Delete(repository);
            TestFolders.Delete(other);
        }
    }

    [Fact]
    public void RecentFoldersKeepTheNewestFirstAndWhichWasOpen()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // Two opened on a clock that has not moved: the second is kept as the later one.
        RecentFoldersState one = new RecentFoldersState().Opened("/work/one", "one", now);
        RecentFoldersState kept = one
            .Opened("/work/two", "two", one.Next(now, DateTimeOffset.MinValue))
            .Closed("/work/one");
        Assert.Equal(["/work/two", "/work/one"], kept.Newest().Select(r => r.Path));
        Assert.Equal(["/work/two"], kept.StillOpen().Select(r => r.Path));
        Assert.Equal(["/work/one"], kept.Without("/work/two").Newest().Select(r => r.Path));

        Assert.Equal("Maven", RecentRow.KindOf(Fixture("maven")));
        Assert.Equal("Gradle", RecentRow.KindOf(Fixture("gradle")));
        Assert.Equal("Folder", RecentRow.KindOf(Fixture("maven/app/src")));
        Assert.Equal("WW", WelcomeView.Initials("wayfarer-wanderer"));
    }

    public static bool TakePictures => Environment.GetEnvironmentVariable(PicturesVariable) is { Length: > 0 };

    private const string PicturesVariable = "WAYFARER_FIRST_START_PICTURES";

    /// <summary>The first start's pictures of Wayfarer in each theme it offers, dark and light: a Maven folder open with a Java
    /// file and Build showing, rendered at <see cref="FirstStartPictures.Sharpest"/> pixels a unit of a tile's widest and
    /// written as WebP where tools/first-start-pictures.py asks.</summary>
    [AvaloniaFact(SkipUnless = nameof(TakePictures), Skip = "Set WAYFARER_FIRST_START_PICTURES to a folder to take the first start's pictures.")]
    public async Task TakeFirstStartPictures()
    {
        string folder = Environment.GetEnvironmentVariable(PicturesVariable)!;
        Directory.CreateDirectory(folder);
        var window = EditorApplication.CreateWindow(null);
        // The window's units as wide as a tile's widest picture times the pixels it holds a unit; drawn at the window's own
        // scale, as the editor clips its lines to the window's pixels.
        const double Scale = 1;
        int width = (int)(FirstStartPictures.Widest * FirstStartPictures.Sharpest);
        int height = (int)Math.Round(width * 10 / 16.0);
        window.Width = width / Scale;
        window.Height = height / Scale;
        window.Show();
        // A copy outside the repository, so the pictures name no branch of the repository they were taken in.
        string maven = Path.Combine(TestFolders.Create("wayfarer-pictures-"), "maven");
        CopyFolder(Fixture("maven"), maven);
        try
        {
            await window.OpenWorkspaceAsync(maven);
            window.TrustBanner.IsVisible = false;
            window.OpenSource(Path.Combine(maven, "app", "src", "main", "java", "example", "Main.java"));
            foreach (FirstStartView.Look look in FirstStartView.Candidates())
            {
                foreach (bool dark in (bool[])[true, false])
                {
                    window.SettingsKept.Update(s => s with { Look = look.Theme, Theme = dark ? ThemeChoice.Dark : ThemeChoice.Light });
                    window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    // A theme's layout is laid as it comes: Build shows over it.
                    window.ToolDock.ShowBehind(ToolWindowIds.Build);
                    // The code's colours come a moment after the theme changes: a frame drawn first lets them land.
                    for (int settle = 0; settle < 3; settle++)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        window.CaptureRenderedFrame()?.Dispose();
                        await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "the code's colours land after the theme changes");
                    }
                    using RenderTargetBitmap shot = new(new PixelSize(width, height), new Vector(96 * Scale, 96 * Scale));
                    shot.Render(window);
                    using MemoryStream png = new();
                    shot.Save(png, PngBitmapEncoderOptions.Default);
                    using SKBitmap pixels = SKBitmap.Decode(png.ToArray());
                    using SKData webp = pixels.Encode(SKEncodedImageFormat.Webp, 82);
                    string path = Path.Combine(folder, FirstStartPictures.FileOf(look.Name, dark));
                    File.WriteAllBytes(path, webp.ToArray());
                }
            }
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.RequestedThemeVariant = null;
            window.Close();
            TestFolders.Delete(Path.GetDirectoryName(maven)!);
        }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    private static IEnumerable<string?> Words(Control control) => control.GetVisualDescendantsOfType<TextBlock>().Select(t => t.Text);

    private static IReadOnlyList<string> ShownOn(SettingsDialog dialog, string page)
    {
        dialog.Page = page;
        return dialog.Shown;
    }
}

internal static class VisualSearch
{
    public static IEnumerable<T> GetVisualDescendantsOfType<T>(this Visual root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
