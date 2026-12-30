using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Shape = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The toolbar, which is the window's title bar too, as Passenger's and IntelliJ IDEA's new UI have it: at its
/// left the main menu (<see cref="MainMenuPlace"/>), the project's widget (its recent projects, New, Open, Clone and
/// Close Project) and Git's (the branch, and what Git does next); at its right the run configuration's widget, Build,
/// Run, Debug, Profile and Stop, Find Action, Project Structure and Settings, then the window's own buttons. On Windows and macOS the window extends
/// into its frame and the bar's empty space moves it (Windows told which part is which by roles, so its snap, double
/// click and window menu work on it); on Linux the system's title bar stays above it. The bar's names and buttons follow
/// what the window can do as IDEA's toolbars do, looked at again a few times a second.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The toolbar's height, which the title bar takes where the two are one.</summary>
    private const double ToolbarHeight = 40;

    /// <summary>Room at the bar's left for macOS's traffic lights.</summary>
    private const double MacWindowButtons = 72;

    private readonly Border toolbar = new() { Height = ToolbarHeight, Classes = { StyleClasses.TitleBar } };
    private readonly ToolbarRow toolbarContent = new() { Margin = new Thickness(8, 0) };
    private readonly StackPanel windowButtons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), IsVisible = false };
    private readonly Button maximizeButton = new() { Classes = { StyleClasses.WindowButton } };
    private readonly Shape maximizeGlyph = new() { Data = Geometry.Parse(RestoredGlyph) };
    private readonly TextBlock projectName = new() { Classes = { StyleClasses.ProjectName }, Text = NoProject, VerticalAlignment = VerticalAlignment.Center, MaxWidth = ToolbarRow.WidgetWordsMost, TextTrimming = TextTrimming.CharacterEllipsis };
    // The project's initials, as Shell.axaml's Border.initials.small draws them on the title bar's own colours.
    private readonly TextBlock projectBadgeText = new() { Classes = { StyleClasses.BadgeText } };
    private readonly Border projectBadge = new() { Classes = { StyleClasses.Initials, StyleClasses.Small }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock vcsName = new() { Text = NoVcs, MaxWidth = ToolbarRow.WidgetWordsMost, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock runConfigName = new() { Text = NoConfiguration, VerticalAlignment = VerticalAlignment.Center, MaxWidth = ToolbarRow.WidgetWordsMost, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer toolbarFollows = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private const string NoProject = "No project";
    private const string NoVcs = "Version control";
    private const string NoConfiguration = "No configuration";
    private const string RestoredGlyph = "M0.5,0.5 H9.5 V9.5 H0.5 Z";
    private const string MaximizedGlyph = "M0.5,2.5 H7.5 V9.5 H0.5 Z M2.5,2.5 V0.5 H9.5 V7.5 H7.5";

    /// <summary>The project's widget on the toolbar.</summary>
    public Button ProjectWidget { get; } = new() { Classes = { StyleClasses.Widget }, Margin = new Thickness(0, 0, 2, 0) };

    /// <summary>Git's widget on the toolbar.</summary>
    public Button VcsWidget { get; } = new() { Classes = { StyleClasses.Widget } };

    /// <summary>The run configuration's widget on the toolbar.</summary>
    public Button RunConfigWidget { get; } = new() { Classes = { StyleClasses.Widget } };

    /// <summary>Whether the toolbar is the window's title bar.</summary>
    public bool TitleBarMerged { get; private set; }

    /// <summary>The toolbar made: its groups, its widgets' menus, and the title bar it becomes where the system allows.</summary>
    private Control Toolbar()
    {
        // A trimmed label can measure shorter than its slot. Keep the whole slot for the widget and its content.
        foreach (Button widget in new[] { ProjectWidget, VcsWidget, RunConfigWidget })
        {
            ShrinkingRow.SetLeast(widget, ToolbarRow.ReadableLeast);
            widget.HorizontalAlignment = HorizontalAlignment.Stretch;
            widget.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        AddMainMenu();
        menuButton.Focusable = true;

        projectBadge.Child = projectBadgeText;
        ProjectWidget.Content = new DockPanel { Children = { Docked(projectBadge, Dock.Left), Docked(Chevron(), Dock.Right), projectName } };
        TrimmedTip.Set(ProjectWidget, "Open, make or close a project");
        AutomationProperties.SetLabeledBy(ProjectWidget, projectName);
        ProjectWidget.Click += (_, _) => ShowWidgetMenu(ProjectWidget, ProjectMenu());

        PathIcon branch = IconOf(IconKeys.Branch);
        branch.Margin = new Thickness(0, 0, 6, 0);
        VcsWidget.Content = new DockPanel { Children = { Docked(branch, Dock.Left), Docked(Chevron(), Dock.Right), vcsName } };
        TrimmedTip.Set(VcsWidget, NoVcs);
        VcsWidget.Click += (_, _) => ShowWidgetMenu(VcsWidget, VcsMenu());

        RunConfigWidget.Content = new DockPanel { Children = { Docked(Chevron(), Dock.Right), runConfigName } };
        TrimmedTip.Set(RunConfigWidget, "Run configuration");
        ShrinkingRow.SetGoesWhole(RunConfigWidget, true);
        RunConfigWidget.Click += (_, _) => ShowWidgetMenu(RunConfigWidget, RunConfigurationMenu());

        ShrinkingRow start = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Children = { menuPlace, ProjectWidget, VcsWidget } };
        ShrinkingRow end = new()
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                // Compose Hot Reload's last reload, while a program runs with it (EditorWindow.HotReload.cs).
                HotReloadChip,
                RunConfigWidget,
                ActionButton(EditorActions.Build, IconKeys.Build, "Build project"),
                ActionButton(EditorActions.Run, IconKeys.Run, "Run", StyleClasses.ToolbarRun),
                ActionButton(EditorActions.Debug, IconKeys.Debug, "Debug"),
                ActionButton(AppActions.Profile, IconKeys.Profile, "Profile"),
                ActionButton(EditorActions.Stop, IconKeys.Stop, "Stop", StyleClasses.ToolbarStop),
                new Border { Classes = { StyleClasses.ToolbarRule } },
                ActionButton(AppActions.FindAction, IconKeys.Search, "Find action"),
                // IntelliJ's toolbar icon for Project Structure, beside Settings as IntelliJ has it: the JDK, the
                // libraries (a JDBC driver's jars) and the modules, one click from the window.
                ActionButton(EditorActions.ProjectStructure, IconKeys.PropertiesFolder, "Project Structure"),
                ActionButton(AppActions.ShowSettings, IconKeys.Settings, "Settings"),
            },
        };
        foreach (Control group in new Control[] { start, end })
        {
            WindowDecorationProperties.SetElementRole(group, WindowDecorationsElementRole.User);
        }
        AddWindowButtons();
        toolbarContent.Children.Add(Docked(windowButtons, Dock.Right));
        toolbarContent.Children.Add(Docked(end, Dock.Right));
        toolbarContent.Children.Add(start);
        toolbar.Child = toolbarContent;
        toolbar.PointerPressed += OnToolbarPressed;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                LayOutTitleBar();
            }
        };
        MergeTitleBar(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
        toolbarFollows.Tick += (_, _) => UpdateToolbar();
        Opened += (_, _) => toolbarFollows.Start();
        Closed += (_, _) => toolbarFollows.Stop();
        UpdateToolbar();
        return toolbar;
    }

    private static T Docked<T>(T control, Dock dock)
        where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    private static PathIcon IconOf(string key)
    {
        PathIcon icon = new();
        icon.Bind(PathIcon.DataProperty, icon.GetResourceObservable(key));
        return icon;
    }

    private static PathIcon Chevron()
    {
        PathIcon chevron = IconOf(IconKeys.ChevronDown);
        chevron.Classes.Add(StyleClasses.Chevron);
        chevron.Margin = new Thickness(6, 0, 0, 0);
        return chevron;
    }

    /// <summary>A toolbar button that runs an action as its keys do, showing its work while it runs and greyed while it cannot.</summary>
    private Button ActionButton(string action, string icon, string tip, string? iconClass = null)
    {
        Button button = ToolButtons.Of(icon, tip);
        if (iconClass is not null && button.Content is PathIcon glyph)
        {
            glyph.Classes.Add(iconClass);
        }
        ActionButtons.Bind(button, action, Actions.Registry, id => RunFromMenu(id));
        // Shown greyed, the button says why in its tip (ActionButtons.Follow).
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    /// <summary>The project's widget's menu: making and opening projects, the recent ones but the one open, and Close Project.</summary>
    private IReadOnlyList<object?> ProjectMenu()
    {
        List<object?> items = [EditorActions.NewProject, EditorActions.OpenWorkspace, AppActions.CloneRepository];
        // What it finds is marked as the menu next opens; a folder chosen is looked at again anyway.
        IdeErrors.Observe(LookAtRecentAsync());
        List<Shell.Welcome.RecentRow> recent = [.. RecentProjectRows().Take(10)];
        if (recent.Count > 0)
        {
            items.Add(null);
            items.AddRange(recent.Select(row => (object?)RecentItem(row)));
        }
        if (Session is not null)
        {
            items.Add(null);
            items.Add(AppActions.CloseSolution);
        }
        return items;
    }

    /// <summary>Git's widget's menu: what is done next in a repository, or making or cloning one outside any.</summary>
    private IReadOnlyList<object?> VcsMenu() => Vcs.Repository is null
        ? [AppActions.CreateRepository, AppActions.CloneRepository]
        : [AppActions.Commit, AppActions.Push, AppActions.UpdateProject, AppActions.Fetch, null, AppActions.Branches, null, AppActions.ShowDiff, AppActions.Annotate];

    /// <summary>A widget's menu under it: each action as the main menu shows it, a listed item, or a separator (null).</summary>
    private void ShowWidgetMenu(Button widget, IReadOnlyList<object?> items)
    {
        ActionContext context = barKeysContext ?? Actions.Registry.Context();
        barKeysContext = null;
        MenuFlyout flyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (object? item in items)
        {
            switch (item)
            {
                case null:
                    flyout.Items.Add(new Separator());
                    break;
                case string action when Actions.Registry[action] is not null:
                    flyout.Items.Add(FlyoutEntry(new MenuEntry(action), context));
                    break;
                case ListedItem listed:
                    MenuItem each = new() { Header = listed.Title, IsEnabled = listed.IsEnabled };
                    if (listed is { IsEnabled: true, Tip: { } tip })
                    {
                        ToolTip.SetTip(each, tip);
                    }
                    if (!listed.IsEnabled && listed.WhyNot is { } why)
                    {
                        ToolTip.SetTip(each, why);
                        ToolTip.SetShowOnDisabled(each, true);
                    }
                    each.Click += (_, _) => listed.Run();
                    flyout.Items.Add(each);
                    break;
            }
        }
        flyout.ShowAt(widget);
    }

    /// <summary>The bar's names and buttons as the window stands: the project and its badge, the branch, the configuration
    /// Run and Debug take, and each action button greyed while its action cannot run.</summary>
    public void UpdateToolbar()
    {
        statusBarFrame?.Classes.Set(StyleClasses.Paused, Session?.IsPaused == true);
        string? root = Session?.Root;
        string name = root is null ? NoProject : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root));
        if (projectName.Text != name)
        {
            projectName.Text = name;
            projectBadgeText.Text = Badge(name);
            projectBadge.IsVisible = root is not null;
            TrimmedTip.Set(ProjectWidget, root ?? "Open, make or close a project");
        }
        string vcs = Vcs.Repository is null ? NoVcs : Vcs.Branch ?? "Detached HEAD";
        if (vcsName.Text != vcs)
        {
            vcsName.Text = vcs;
            TrimmedTip.Set(VcsWidget, Vcs.Repository is null ? NoVcs : $"Git branch: {vcs}");
        }
        (SelectedBuild Of, JvmLaunchConfiguration Launch)? current = CurrentRun();
        JvmLaunchConfiguration? launch = current?.Launch;
        GradleRunConfiguration? gradleRun = SelectedGradleRun();
        string? unread = WhyNotChosenRun();
        ShellRunConfiguration? shell = SelectedShellRun();
        string configuration = shell?.Name ?? (gradleRun is not null && Session is { } open ? RunCalled(open, gradleRun) : null) ?? (unread is null && current is { } run && Session is not null
            ? SelectionOwners.LaunchLabel(Session.Linked, run.Of.Snapshot, run.Launch)
            : NoConfiguration);
        if (runConfigName.Text != configuration)
        {
            runConfigName.Text = configuration;
        }
        // The builds shown say which of them the selected configuration is of; two of one name may be of two builds.
        (string, string?) selected = (configuration, shell is not null ? shell.Id.ToString() : gradleRun is not null ? gradleRun.Task + "\n" + gradleRun.Owner : launch?.MainClass + "\n" + launch?.Owner);
        if (selected != shownSelection)
        {
            shownSelection = selected;
            LinkedBuilds?.Ask();
        }
        TrimmedTip.Set(RunConfigWidget, (shell is not null ? $"Shell: {shell.Summary}" : gradleRun?.Task) ?? unread ?? launch?.MainClass ?? "Run configuration");
        FollowActionButtons();
        ShowGradleRunsNotice();
        TakeKeptFilesNews();
        profilerMade?.Memory.OfferSnapshot(WhyNotMemorySnapshot());
        profilerMade?.RefreshRecordingActions();
    }

    /// <summary>The run configuration that <see cref="LinkedBuilds"/> was last told of.</summary>
    private (string, string?) shownSelection;

    /// <summary>The buttons bound to the window's actions, the toolbar's, greyed as their actions are, each tip saying why
    /// (<see cref="ActionButtons.Follow"/>): asked again as what greys a bound action changes (the run, the work, the trust,
    /// the configurations, the projects read), and while the toolbar follows a few times a second.</summary>
    private void FollowActionButtons() => ActionButtons.Follow(Actions.Registry);

    /// <summary>The toolbar's label for <paramref name="launch"/> in one build: the simple class name when unique across the
    /// workspace, or <c>module · SimpleName</c> when another runnable main shares that simple name. Among several builds it is
    /// <see cref="SelectionOwners.LaunchLabel(LinkedImports, WorkspaceSnapshot, JvmLaunchConfiguration)"/>.</summary>
    public static string FormatLaunchLabel(WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(launch);
        return SelectionOwners.LaunchLabel(snapshot, launch);
    }

    /// <summary>A project's badge: the first letters of its name's first two words, or its first two letters.</summary>
    public static string Badge(string name)
    {
        string[] words = [.. name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)];
        string letters = words.Length >= 2 ? $"{Passenger.Core.TextCuts.First(words[0], 1)}{Passenger.Core.TextCuts.First(words[1], 1)}" : Passenger.Core.TextCuts.First(name, 2);
        return letters.ToUpperInvariant();
    }

    // The title bar.

    private void AddWindowButtons()
    {
        Button minimize = WindowButton("Minimize", WindowDecorationsElementRole.MinimizeButton, new Shape { Data = Geometry.Parse("M0,5.5 H10") });
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        maximizeButton.Content = maximizeGlyph;
        WindowDecorationProperties.SetElementRole(maximizeButton, WindowDecorationsElementRole.MaximizeButton);
        maximizeButton.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        Button close = WindowButton("Close", WindowDecorationsElementRole.CloseButton, new Shape { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10") });
        close.Classes.Add(StyleClasses.Close);
        close.Click += (_, _) => Close();
        windowButtons.Children.AddRange([minimize, maximizeButton, close]);
    }

    private static Button WindowButton(string name, WindowDecorationsElementRole role, Shape glyph)
    {
        Button button = new() { Classes = { StyleClasses.WindowButton }, Content = glyph };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        WindowDecorationProperties.SetElementRole(button, role);
        return button;
    }

    /// <summary>The toolbar becomes the title bar, or the system's stays above it.</summary>
    private void MergeTitleBar(bool merged)
    {
        TitleBarMerged = merged;
        if (merged && Application.Current?.TryGetResource("TitleBarDecorations", null, out object? theme) == true && theme is ControlTheme decorations)
        {
            WindowDecorationsTheme = decorations;
        }
        ExtendClientAreaToDecorationsHint = merged;
        ExtendClientAreaTitleBarHeightHint = merged ? ToolbarHeight * SettingsKept.Value.DisplayScale : -1;
        WindowDecorationProperties.SetElementRole(toolbar, merged && OperatingSystem.IsWindows() ? WindowDecorationsElementRole.TitleBar : WindowDecorationsElementRole.None);
        LayOutTitleBar();
    }

    /// <summary>The title bar's height follows the display scale Settings gives the window.</summary>
    private void FollowTitleBar(Shell.Settings.AppSettings settings) =>
        ExtendClientAreaTitleBarHeightHint = TitleBarMerged ? ToolbarHeight * settings.DisplayScale : -1;

    /// <summary>Whether macOS's traffic lights stand on the bar: but in full screen, where macOS hides them.</summary>
    private bool ShowsTrafficLights => TitleBarMerged && OperatingSystem.IsMacOS() && WindowState != WindowState.FullScreen;

    /// <summary>The bar as the window stands: the traffic lights' room, the window's buttons but in full screen, the restore
    /// glyph while maximized.</summary>
    private void LayOutTitleBar()
    {
        bool fullScreen = WindowState == WindowState.FullScreen;
        windowButtons.IsVisible = TitleBarMerged && !OperatingSystem.IsMacOS() && !fullScreen;
        toolbarContent.Margin = new Thickness(ShowsTrafficLights ? MacWindowButtons : 8, 0, windowButtons.IsVisible ? 0 : 8, 0);
        bool maximized = WindowState == WindowState.Maximized;
        maximizeGlyph.Data = Geometry.Parse(maximized ? MaximizedGlyph : RestoredGlyph);
        string name = maximized ? "Restore" : "Maximize";
        ToolTip.SetTip(maximizeButton, name);
        AutomationProperties.SetName(maximizeButton, name);
    }

    /// <summary>A press on the bar's empty space moves the window and a double click maximizes or restores it, as the
    /// system's title bar does. Where Windows has the bar's roles the press never comes here: Windows takes it as its own
    /// caption's.</summary>
    private void OnToolbarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!TitleBarMerged || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        BeginMoveDrag(e);
    }
}
