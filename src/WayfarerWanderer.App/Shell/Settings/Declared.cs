// From Passenger 91ab762a src/Passenger.App/Settings/Declared.cs, MIT (notices/Passenger/LICENSE): the settings Wayfarer's
// Settings shows, its Code Folding page XML's and JSON's two; the rest cut.
// Taken from v0.5.1: Display scale down to 75%, Fill icons on plain folders, and Console font size (090c561d2). Left at the stamp: the settings for
// what Wayfarer has not (language, wide layout, signposts and the rest), and the move to Words.
using Passenger.Core;
using Passenger.Editor;
using Passenger.Vcs;
using D =WayfarerWanderer.App.Shell.Settings.SettingsDialog;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>Every setting of one value, each declared once: its own row in Settings (none where the dialog builds the row
/// round it), its range or its choices. <see cref="AppSettings.Clamped"/> brings each into what it allows, and the
/// dialog makes each row from here.</summary>
public static class Declared
{
    /// <summary>Every declaration, each adding itself as it is made, so this comes before them.</summary>
    internal static readonly List<Setting> All = [];

    /// <summary>Every declaration, in the order made.</summary>
    public static IReadOnlyList<Setting> Every => All;

    /// <summary>The settings with every value a theme gives filled in as it stands where the person gave none.</summary>
    public static AppSettings InForce(AppSettings settings) => All.Aggregate(settings, (filled, setting) => setting.FilledIn(filled));

    public static readonly ThemeSetting Look = new(code: false, s => s.Look, (s, v) => s with { Look = v },
        new(D.Appearance, "Theme", "colour color theme look palette source repository passenger-themes " + string.Join(" ", ThemeSource.FormerlyCarried.Select(n => n.ToLowerInvariant())))
        {
            When = new(s => !(s.FollowSystemContrast && SystemContrast.InForce.High), $"The system asks for high contrast, so {ThemeSource.HighContrast} shows in its place"),
        });

    public static readonly ToggleSetting FollowSystemContrast = new(s => s.FollowSystemContrast, (s, v) => s with { FollowSystemContrast = v },
        new(D.AccessibilityPage, "Use High Contrast while the system asks for it", "high contrast accessibility increase contrast contrast themes low vision aaa colour color blind windows macos gnome",
            $"While the system asks for high contrast (a Windows contrast theme, macOS's Increase contrast, GNOME's High Contrast), {ThemeSource.HighContrast} "
            + "shows in the chosen theme's and colour scheme's place, dark or light as the system is, and they come back once it no longer asks."));

    public static readonly ChoiceSetting<ThemeChoice> Theme = new(s => s.Theme, (s, v) => s with { Theme = v },
        [(ThemeChoice.System, "System"), (ThemeChoice.Dark, "Dark"), (ThemeChoice.Light, "Light")],
        new(D.Appearance, "Dark or light", "colour color theme dark light system sync os appearance mode"));

    public static readonly FontSetting WindowFontFamily = new(nameof(AppSettings.WindowFontFamily), s => s.WindowFontFamily, (s, v) => s with { WindowFontFamily = v }, null,
        FontChoices.Window, new(D.Appearance, "Font family", "font family typeface ui interface window words system segoe san francisco inter",
            "The font of the window's words: menus, tool windows, tabs, dialogs and popups. The system font is Segoe UI on Windows, "
            + "San Francisco on macOS and the desktop's sans-serif on Linux. Code keeps the editor's font."));

    /// <summary>The least display scale: there, on a screen the system draws at 100%, the lowercase of the type ramp's
    /// smallest steps (<see cref="TypeRamp.Badge"/>'s bold m, <see cref="TypeRamp.Caption"/>'s e, a and s) still stands five
    /// pixels high, each stroke and counter a pixel of its own; any smaller and their counters fill in.</summary>
    public const double LeastDisplayScale = 0.75;

    public static readonly SizeSetting DisplayScale = new(s => s.DisplayScale, (s, v) => s with { DisplayScale = double.IsFinite(v) ? v : 1 },
        [LeastDisplayScale, 0.8, 0.9, 1, 1.25, 1.5, 1.75, 2, 2.5, 3],
        new(D.Appearance, "Display scale", "display scale zoom font size bigger larger smaller interface ui accessibility dpi hidpi 4k monitor percent",
            "How large the window draws everything: menus, tool windows, tabs, dialogs, popups, editors and icons, on top of the "
            + "system's own display scaling. 100% is Wayfarer's own size; 125% or 150% suits a dense screen, and 80% or 90% fits "
            + $"more on a large one. It {BelowLeastScale}."), BelowLeastScale);

    /// <summary>Why the display scale goes no lower than the type ramp's least, which its note and its refusal both say.</summary>
    private static string BelowLeastScale =>
        $"goes no lower than {SizeSetting.Percent(LeastDisplayScale)}: below it the smallest words lose their letters' shapes on a screen the system does not scale";

    public static readonly ToggleSetting CheckForUpdates = new(s => s.CheckForUpdates, (s, v) => s with { CheckForUpdates = v },
        new(D.SystemPage, "Check for updates automatically", "release update download restart startup launch",
            "Checks for new releases at startup and periodically while Wayfarer is open."));

    public static readonly ToggleSetting MainMenuBar = new(s => s.MainMenuBar, (s, v) => s with { MainMenuBar = v },
        new(D.Appearance, "Show main menu as a menu bar", "main menu bar hamburger file edit view toolbar ribbon menus",
            "File, Edit, View and the rest side by side on the toolbar rather than behind its button. Those the toolbar has no room for go behind the button after them."));

    public static readonly ThemedChoiceSetting<EditorTabsPlace> EditorTabs = new(s => s.EditorTabs, s => s.TabsPlace(), (s, v) => s with { EditorTabs = v },
        [(EditorTabsPlace.Top, "Top"), (EditorTabsPlace.Left, "Left"), (EditorTabsPlace.Right, "Right")],
        new(D.Appearance, "Editor tabs", "editor tabs tab well strip placement position vertical side left right top layout arrangement",
            "Where the editor's tabs stand: a row across its top, or a column down its left or right side, which fits more of them."));

    public static readonly ChoiceSetting<StatePalette> StatePalette = new(s => s.StatePalette, (s, v) => s with { StatePalette = v },
        [(Shell.StatePalette.Theme, "The theme's own"), (Shell.StatePalette.ColourBlindSafe, "Colour-blind safe")],
        new(D.AccessibilityPage, "Colours of states", "colour color blind blindness deuteranopia protanopia tritanopia red green palette diff test passed failed added changed conflict git accessibility",
            "The colours tests' results, changes (in a diff, the gutter and the lists of changed files) and signatures take. Colour-blind safe: passed "
            + "and added in blue, changed and running in orange, failed and conflicts in vermilion, new files in purple, told apart without red and green, "
            + "each as clear on its ground as the theme's own. Each state has a shape, sign or letter of its own as well."));

    public static readonly ChoiceSetting<SoundCuesPlayed> SoundCues = new(s => s.SoundCues, (s, v) => s with { SoundCues = v },
        [(SoundCuesPlayed.WithScreenReader, "While a screen reader runs"), (SoundCuesPlayed.Always, "Always"), (SoundCuesPlayed.Never, "Never")],
        new(D.AccessibilityPage, "Play sound cues", "sound cue audio signal beep tone screen reader voiceover narrator nvda jaws orca accessibility blind",
            "Short sounds for what the caret comes to and for what ends, each turned on below. While a screen reader runs, they play only while the "
            + "system says one does (VoiceOver, Narrator, NVDA, JAWS or Orca), so a person who sees the screen hears none."));

    public static readonly ToggleSetting SoundOnErrorLine = Cue(s => s.SoundOnErrorLine, (s, v) => s with { SoundOnErrorLine = v },
        "An error on the caret's line", "error problem line caret");

    public static readonly ToggleSetting SoundOnWarningLine = Cue(s => s.SoundOnWarningLine, (s, v) => s with { SoundOnWarningLine = v },
        "A warning on the caret's line", "warning problem line caret");

    public static readonly ToggleSetting SoundOnBreakpointLine = Cue(s => s.SoundOnBreakpointLine, (s, v) => s with { SoundOnBreakpointLine = v },
        "A breakpoint on the caret's line", "breakpoint debugger line caret");

    public static readonly ToggleSetting SoundOnFoldedLine = Cue(s => s.SoundOnFoldedLine, (s, v) => s with { SoundOnFoldedLine = v },
        "A folded region at the caret's line", "fold folded folding collapsed region line caret");

    public static readonly ToggleSetting SoundOnChangedLine = Cue(s => s.SoundOnChangedLine, (s, v) => s with { SoundOnChangedLine = v },
        "A line changed since the last commit", "change changed modified added git diff line caret");

    public static readonly ToggleSetting SoundOnBuildEnd = Cue(s => s.SoundOnBuildEnd, (s, v) => s with { SoundOnBuildEnd = v },
        "A build passing or failing", "build passed failed succeeded end finished");

    public static readonly ToggleSetting SoundOnTestsEnd = Cue(s => s.SoundOnTestsEnd, (s, v) => s with { SoundOnTestsEnd = v },
        "A test run passing or failing", "tests test run passed failed end finished");

    public static readonly ToggleSetting SoundOnDebuggerStop = Cue(s => s.SoundOnDebuggerStop, (s, v) => s with { SoundOnDebuggerStop = v },
        "The debugger stopping", "debugger stop stopped breakpoint hit exception step paused");

    public static readonly ToggleSetting SoundOnTerminalFailure = Cue(s => s.SoundOnTerminalFailure, (s, v) => s with { SoundOnTerminalFailure = v },
        "A command in the terminal failing", "terminal shell command failed exit status code error");

    public static readonly ToggleSetting SoundOnSaveRefused = Cue(s => s.SoundOnSaveRefused, (s, v) => s with { SoundOnSaveRefused = v },
        "A save refused", "save saving refused read-only held locked write failed");

    /// <summary>A sound cue's row on the Accessibility page, voided while the cues play never.</summary>
    private static ToggleSetting Cue(Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set, string label, string words) =>
        new(get, set, new(D.AccessibilityPage, label, $"sound cue audio signal {words}")
        {
            When = new(s => s.SoundCues != SoundCuesPlayed.Never, "Play sound cues is Never"),
        });

    public static readonly ToggleSetting ReopenProjectsOnStartup = new(s => s.ReopenProjectsOnStartup, (s, v) => s with { ReopenProjectsOnStartup = v },
        new(D.SystemPage, "Reopen projects on startup", "reopen last project folder startup start launch welcome screen recent"));

    /// <summary>Where a folder opened from a window that has one goes: a window of its own, that window, or asked
    /// each time, in upstream's order and words.</summary>
    public static readonly ChoiceSetting<OpenProjectIn> OpenProjectIn = new(s => s.OpenProjectIn, (s, v) => s with { OpenProjectIn = v },
        [(global::WayfarerWanderer.App.Shell.Settings.OpenProjectIn.NewWindow, "New window"), (global::WayfarerWanderer.App.Shell.Settings.OpenProjectIn.CurrentWindow, "Current window"), (global::WayfarerWanderer.App.Shell.Settings.OpenProjectIn.Ask, "Ask")],
        new(D.SystemPage, "Open project in", "open solution project folder new window current window this window ask confirm where frame",
            "Where a folder opened while another is open goes: a new window, this window in its place, or asked each time. "
            + "The question's Don't ask again sets this to the answer chosen."));

    public static readonly ChoiceSetting<ConfirmClosing> ConfirmBeforeClosing = new(s => s.ConfirmBeforeClosing, (s, v) => s with { ConfirmBeforeClosing = v },
        [(ConfirmClosing.Never, "Never"), (ConfirmClosing.WhenQuitting, "When quitting"), (ConfirmClosing.EveryWindow, "Every window")],
        new(D.SystemPage, "Confirm before closing", "confirm ask prompt question before closing close quit exit window are you sure accidental",
            $"Whether {Product.Name} asks you before it quits ({(OperatingSystem.IsMacOS() ? $"Quit {Product.Name}" : "File | Exit")} or closing its last "
            + "window) or before any of its windows closes. The question's Don't ask again sets this back to Never."));

    public static readonly ThemeSetting ColourScheme = new(code: true, s => s.ColourScheme, (s, v) => s with { ColourScheme = v },
        new(D.Appearance, "Colour scheme", "colour color scheme syntax highlighting code colours editor keywords strings comments " + ThemeSource.FormerScheme.ToLowerInvariant(),
            "The colours the code is drawn in: the theme's own, or a code colour scheme's, Dark or Light as the theme is. The editor keeps the theme's background."));

    public static readonly FontSetting EditorFontFamily = new(nameof(AppSettings.EditorFontFamily), s => s.EditorFontFamily, (s, v) => s with { EditorFontFamily = v }, null,
        FontChoices.Code, new(D.EditorPage, "Font family", "font family typeface monospace monospaced code",
            "The font code is shown in: the editor's, the terminal's unless it has its own, and code's in popups and tool windows."));

    public static readonly NumberSetting CaretWidth = new(s => s.CaretWidth, (s, v) => s with { CaretWidth = v }, 1, 8, 1,
        new(D.EditorPage, "Caret width", "caret cursor insertion point text cursor width thickness thick broad bold visibility accessibility terminal",
            "How broad the editor's caret is, and the terminal's Line and Underline cursors."), "px");

    public static readonly ToggleSetting ShowNavigationBar = new(s => s.ShowNavigationBar, (s, v) => s with { ShowNavigationBar = v },
        new(D.EditorPage, "Show navigation bar", "breadcrumbs path package namespace type member outline structure jump appearance",
            "Over the editor, where its caret is: a Java or Kotlin file's package, type and member, each listing what stands beside it."));

    public static readonly ThemedChoiceSetting<ToolWindowLook> ToolWindowLook = new(s => s.ToolWindowLook, s => s.ToolWindowsAs(), (s, v) => s with { ToolWindowLook = v },
        [(Shell.ToolWindowLook.StripeIcons, "Stripe icons"), (Shell.ToolWindowLook.TitledTabs, "Titled tabs")],
        new(D.Appearance, "Tool windows", "tool windows docked tabs titles names stripe icons wells side bottom panels layout arrangement",
            "How tool windows are named and gone between: by their icons on the stripes down the window's sides, or by tabs with "
            + "their names, no stripe standing. A drag on an icon, a tab or a header moves the window."));

    public static readonly ChoiceSetting<WideLayout> WideLayout = new(s => s.WideLayout, (s, v) => s with { WideLayout = v },
        [(Shell.WideLayout.OnceWide, "Once the window is wide enough"), (Shell.WideLayout.Always, "Always"), (Shell.WideLayout.Never, "Never")],
        new(D.Appearance, "Wide layout", "wide layout ultrawide side tool windows bottom height full height between sides arrangement layout",
            $"When the side tool windows run the whole height of the window, the bottom ones between them: once the window is wide for its height ({Docking.DockHost.WideFrom}× wide until {Docking.DockHost.WideUntil}×), always, or never. Each layout keeps its own sizes for the sides and the bottom."));

    public static readonly ThemedChoiceSetting<ClosedToolWindows> ClosedToolWindows = new(s => s.ClosedToolWindows, s => s.ClosedWindows(),
        (s, v) => s with { ClosedToolWindows = v },
        [(Shell.ClosedToolWindows.KeepIcons, "Keep their icons or tabs"), (Shell.ClosedToolWindows.LeaveStripe, "Leave until opened again")],
        new(D.Appearance, "Closed tool windows", "tool windows close closed hide remove declutter stripe icons wells view menu reopen layout arrangement",
            "Whether a tool window closed by its × keeps its icon on the stripe (or its tab, under titled tabs), or leaves until it is "
            + "opened again from View | Tool Windows, Find Action or its keys. Hide always keeps it."));

    public static readonly ThemedChoiceSetting<FindResults> FindResults = new(s => s.FindResults, s => s.FindResultsIn(), (s, v) => s with { FindResults = v },
        [(Shell.FindResults.Popup, "In its popup"), (Shell.FindResults.FindWindow, "Kept in the Find window")],
        new(D.Appearance, "Find in Files results", "find in files search results matches occurrences find window docked keep kept popup tool window layout arrangement",
            "Where Find in Files' matches stay once one is gone to: in its popup, which closes, or kept in the Find window as well, "
            + "a tab of their own to go back to."));

    public static readonly ToggleSetting AlwaysSelectOpenedFile = new(s => s.AlwaysSelectOpenedFile, (s, v) => s with { AlwaysSelectOpenedFile = v },
        new(D.ExplorerPage, "Always select opened file", "project explorer tree follow track sync locate active file tab autoscroll from source",
            "The Project tool window selects the active file as a tab is switched to or a file opened. Off, it keeps the chosen row until "
            + "Select Opened File asks for the active file. The Project window's options menu turns this on and off too."));

    public static readonly ToggleSetting PlainFolderIcons = new(s => s.PlainFolderIcons, (s, v) => s with { PlainFolderIcons = v },
        new(D.ExplorerPage, "Show icons on plain folders", "folder folders plain icon icons chevron alone beside project explorer tree shown hidden",
            "Whether a plain folder, one Wayfarer draws nothing apart for, shows a folder's icon beside its chevron in the Project window, "
            + "or its chevron alone. Folders Wayfarer draws apart (.git, node_modules, a module's) keep theirs either way."));

    public static readonly ToggleSetting FilledFolderIcons = new(s => s.FilledFolderIcons, (s, v) => s with { FilledFolderIcons = v },
        new(D.ExplorerPage, "Fill icons on plain folders", "folder folders icon icons filled fill solid outline outlined plain module project explorer tree commit",
            "A plain folder's icon is drawn filled rather than outlined in the Project window and the Commit window, and a module's "
            + "folder's, filled otherwise, outlined, so neither passes for the other."));

    public static readonly NumberSetting EditorFontSize = new(s => s.CodeSize(), (s, v) => s with { EditorFontSize = v },
        AppSettings.MinFontSize, AppSettings.MaxFontSize, 1, new(D.EditorPage, "Font size", "font size text zoom",
            "The code's size in points. Until you set one, the theme's size, else 13; View | Active Editor | Reset Font Size goes back to it."),
        given: s => s.EditorFontSize is not null);

    public static readonly NumberSetting ConsoleFontSize = new(s => s.ConsoleSize(), (s, v) => s with { ConsoleFontSize = v },
        AppSettings.MinFontSize, AppSettings.MaxFontSize, 1, new(D.RunPage, "Console font size",
            "console output font size text zoom larger smaller run build debug tests logs",
            "The size in points of the text in the Run, Build and Debug consoles and a test's output. Same as the editor, it "
            + "follows the editor's font size; the terminal has its own."),
        given: s => s.ConsoleFontSize is not null, same: ("Same as the editor", s => s with { ConsoleFontSize = null }));

    public static readonly ChoiceSetting<Containers.EngineCli> ContainerEngine = new(s => s.ContainerEngine, (s, v) => s with { ContainerEngine = v },
        [(Containers.EngineCli.Automatic, "Docker's CLI, else WSL Containers"), (Containers.EngineCli.Docker, "Docker's CLI (docker)"), (Containers.EngineCli.Wslc, "WSL Containers (wslc)")],
        new(D.RunPage, "Container engine", "container containers engine docker podman wsl wslc windows cli context runtime compose",
            "The command the Containers window and the checks of Dockerfiles and compose files use: docker, through its current context (Docker Desktop, "
            + "Rancher Desktop, Podman), or wslc, which comes with WSL. WSL Containers has no Compose, Buildx or Docker Scout."));

    public static readonly ToggleSetting BuildKitChecks = new(s => s.BuildKitChecks, (s, v) => s with { BuildKitChecks = v },
        new(D.RunPage, "Check Dockerfiles with BuildKit", "buildkit buildx build check checks lint rules warnings dockerfile containerfile base image metadata registry docker engine container",
            "As a Dockerfile opens and is saved, BuildKit checks it by its build rules, building nothing. It reads each base image's metadata from its registry. "
            + "Off, no registry is asked. Compose files are still checked, on this computer alone."));

    public static readonly NumberSetting EditorLineSpacing = new(s => s.EditorLineSpacing, (s, v) => s with { EditorLineSpacing = v }, 0.8, 3, 0.1,
        new(D.EditorPage, "Line spacing", "font line height"));

    public static readonly ToggleSetting Ligatures = new(s => s.Ligatures, (s, v) => s with { Ligatures = v }, new(D.EditorPage, "Enable ligatures", "font arrows"));

    public static readonly ChoiceSetting<Passenger.Editor.LineNumbering> LineNumbers = new(s => s.LineNumbers, (s, v) => s with { LineNumbers = v },
        [(Passenger.Editor.LineNumbering.Off, "Off"), (Passenger.Editor.LineNumbering.On, "On"), (Passenger.Editor.LineNumbering.Relative, "Relative")],
        new(D.EditorPage, "Line numbers", "gutter appearance relative"));

    public static readonly ToggleSetting RainbowBraces = new(s => s.RainbowBraces, (s, v) => s with { RainbowBraces = v },
        new(D.EditorPage, "Rainbow braces", "brackets parentheses colour color nesting"));

    public static readonly ChoiceSetting<GuideStyle> IndentGuides = new(s => s.IndentGuides, (s, v) => s with { IndentGuides = v },
        [(GuideStyle.Off, "Off"), (GuideStyle.Plain, "Plain"), (GuideStyle.Levels, "Colour by level")],
        new(D.EditorPage, "Indentation guides", "indent lines nesting blocks rainbow color"));

    public static readonly ToggleSetting ShowRuler = new(s => s.ShowRuler, (s, v) => s with { ShowRuler = v },
        new(D.EditorPage, "Show line length guide", "ruler right margin column max_line_length"));

    public static readonly NumberSetting RulerColumn = new(s => s.RulerColumn, (s, v) => s with { RulerColumn = (int)v }, 0, 1000, 1,
        new(D.EditorPage, "Line length", "ruler right margin column max_line_length",
            "A file’s .editorconfig max_line_length takes precedence. Set 0 to show the guide only when the file specifies a length.")
        {
            When = new(s => s.ShowRuler, "Show line length guide is off"),
        }, "columns");

    public static readonly ToggleSetting StickyLines = new(s => s.StickyLines, (s, v) => s with { StickyLines = v },
        new(D.EditorPage, "Show sticky lines", "sticky lines scroll pinned headers scope enclosing blocks class method top",
            "The type, member and blocks you are inside stay at the editor's top as you scroll. Click one to go to it."));

    public static readonly NumberSetting StickyLineCount = new(s => s.StickyLineCount, (s, v) => s with { StickyLineCount = (int)v }, 1, Passenger.Editor.CodeEditor.MostStickyLines, 1,
        new(D.EditorPage, "Maximum sticky lines", "sticky lines scroll limit number pinned headers",
            "The member you are in always shows, then the innermost blocks. They never take more than a third of the editor.")
        {
            When = new(s => s.StickyLines, "Sticky lines are off"),
        });

    public static readonly ToggleSetting ShowCodeMap = new(s => s.ShowCodeMap, (s, v) => s with { ShowCodeMap = v },
        new(D.EditorPage, "Show code map", "code map minimap overview scroll bar scrollbar blocks",
            "The file's lines drawn as coloured blocks beside the scroll bar: a click takes the editor there."));

    public static readonly NumberSetting CodeMapWidth = new(s => s.CodeMapWidth, (s, v) => s with { CodeMapWidth = v },
        Passenger.Editor.CodeEditor.LeastCodeMapWidth, Passenger.Editor.CodeEditor.MostCodeMapWidth, 10,
        new(D.EditorPage, "Code map width", "code map minimap width size pixels")
        {
            When = new(s => s.ShowCodeMap, "The code map is off"),
        }, "pixels");

    public static readonly ToggleSetting CloseTags = new(s => s.CloseTags, (s, v) => s with { CloseTags = v },
        new(D.TypingPage, "Close tags on '>' and '</'", "auto close closing end tags markup xml pom maven elements",
            "In XML (a POM, an .iml, a JavaFX layout), a start tag's '>' writes its end tag after the caret, and '</' the open element's name."));

    public static readonly ToggleSetting TabStepsOverClosers = new(s => s.TabStepsOverClosers, (s, v) => s with { TabStepsOverClosers = v },
        new(D.TypingPage, "Tab steps over a typed closing bracket or quote", "tab jump out closing bracket brace parenthesis quote auto close pair typed step over",
            "Tab right before a ')' ']' '}' or quote the editor typed for you moves past it instead of indenting."));

    public static readonly ToggleSetting IndentPasted = new(s => s.IndentPasted, (s, v) => s with { IndentPasted = v },
        new(D.TypingPage, "Indent pasted code to where it lands", "paste reindent indentation level block format on paste clipboard",
            "The lines of a pasted block move together to the level of the line it is pasted at. Undo takes the paste and the move back at once. Paste as Plain Text never moves them."));

    public static readonly ToggleSetting ParameterHints = new(s => s.ParameterHints, (s, v) => s with { ParameterHints = v },
        new(D.AnalysisPage, "Show parameter name hints", "inlay hints parameter names arguments literals java kotlin",
            "A parameter's name before an argument that does not say it: in Java before a literal, in Kotlin as the call's named argument would read."));

    public static readonly ToggleSetting ParameterInfoOnTyping = new(s => s.ParameterInfoOnTyping, (s, v) => s with { ParameterInfoOnTyping = v },
        new(D.TypingPage, "Show Parameter Info while typing", "parameter info signature help call arguments parentheses java kotlin typing automatic popup card",
            "Typing '(' or ',' in a Java or Kotlin file shows Parameter Info for the call at once; the card follows the caret inside the call's parentheses and goes when it leaves them."));

    public static readonly ToggleSetting TypeHints = new(s => s.TypeHints, (s, v) => s with { TypeHints = v },
        new(D.AnalysisPage, "Show type name hints", "inlay hints type names var val inferred lambda parameters it return java kotlin",
            "The type of a name that does not write it: a Java var or lambda parameter, a Kotlin val, var, lambda parameter or expression-bodied function."));

    public static readonly ToggleSetting ShowUsageCounts = new(s => s.ShowUsageCounts, (s, v) => s with { ShowUsageCounts = v },
        new(D.AnalysisPage, "Show usage counts over declarations", "signposts code vision usages implementations counts inline above declarations types methods java kotlin references",
            "Above each type and method in a Java or Kotlin file, how many places use it (its declaration not counted) and, for an interface "
            + "or a method that can be implemented or overridden, how many implementations it has. Only declarations near what is on screen are "
            + "counted, only while the file's language server is already running, and a count is kept until the file changes. Clicking a count lists its usages or implementations."));

    public static readonly ChoiceSetting<FixesMarked> MarkFixes = new(s => s.MarkFixes, (s, v) => s with { MarkFixes = v },
        [(FixesMarked.FixesAndRefactorings, "For fixes and refactorings"), (FixesMarked.Fixes, "For fixes only"), (FixesMarked.Never, "Never")],
        new(D.AnalysisPage, "Show a light bulb beside the caret's line", "light bulb bulb gutter caret line fixes refactorings context actions quick fix intention lightbulb java kotlin",
            "A bulb in the gutter beside the caret's line where Show Context Actions lists something: lit where one fixes a problem there, "
            + "a quiet outline where there are refactorings alone, or only where it lists a fix, or never. Clicking it opens that list."));

    public static readonly NumberSetting DiagnosticsDelay = new(s => s.DiagnosticsDelay, (s, v) => s with { DiagnosticsDelay = (int)Math.Round(v) }, 0, 5000, 100,
        new(D.AnalysisPage, "Error highlighting delay", "errors warnings diagnostics problems squiggles underline red wavy highlighting typing pause delay wait debounce autoreparse java kotlin",
            "How long typing must pause before new errors and warnings are underlined in the file you are typing in. "
            + "Those you fix clear at once. 0 underlines them as soon as the language server finds them."), "ms");

    public static readonly ChoiceSetting<ProblemHoldWait> ProblemsHeldUntil = new(s => s.ProblemsHeldUntil, (s, v) => s with { ProblemsHeldUntil = v },
        [(ProblemHoldWait.UntilLeave, "Until you leave"), (ProblemHoldWait.AfterDelay, "After a delay"), (ProblemHoldWait.Off, "Same as the rest of the file")],
        new(D.AnalysisPage, "Hold new problems where you are typing", "errors warnings diagnostics problems squiggles underline red wavy highlighting typing hold wait leave caret cursor edited line save noise java kotlin",
            "When new errors and warnings where you are typing show: after the caret leaves the line (or block) or you explicitly save, after the delay below, or after the error highlighting delay like the rest of the file."));

    public static readonly NumberSetting EditedLineDiagnosticsDelay = new(s => s.EditedLineDiagnosticsDelay,
        (s, v) => s with { EditedLineDiagnosticsDelay = (int)Math.Round(v) }, 0, 10000, 500,
        new(D.AnalysisPage, "Error highlighting delay where you are typing", "errors warnings diagnostics problems squiggles underline red wavy highlighting typing pause delay wait debounce current line block caret cursor edited noise java kotlin",
            "How long new errors and warnings where you are typing (the line, or the block) wait after you stop typing, unless you move out first. "
            + "The rest of the file waits only the error highlighting delay. 0 treats where you type like the rest of the file.")
        {
            When = new(s => s.ProblemsHeldUntil == ProblemHoldWait.AfterDelay, "Hold new problems where you are typing is not After a delay"),
        }, "ms");

    public static readonly ChoiceSetting<ProblemHoldScope> ProblemsHeldIn = new(s => s.ProblemsHeldIn, (s, v) => s with { ProblemsHeldIn = v },
        [(ProblemHoldScope.Line, "The line you are typing on"), (ProblemHoldScope.Block, "The block you are typing in")],
        new(D.AnalysisPage, "Hold new problems while typing in", "errors warnings diagnostics problems squiggles typing hold wait block scope braces if for while try catch lambda line caret noise java kotlin",
            "On the line alone, or across a block inside a method (an if, a for, a try, a lambda) until the caret leaves it. "
            + "While the file's braces don't balance, new syntax errors anywhere wait too.")
        {
            When = new(s => s.ProblemsHeldUntil != ProblemHoldWait.Off, "Hold new problems where you are typing is Same as the rest of the file"),
        });

    public static readonly ChoiceSetting<ProblemHoldPart> ProblemsHeldPart = new(s => s.ProblemsHeldPart, (s, v) => s with { ProblemsHeldPart = v },
        [(ProblemHoldPart.Problems, "The whole problem"), (ProblemHoldPart.Messages, "Only its message at the end of the line")],
        new(D.AnalysisPage, "What waits where you are typing", "errors warnings diagnostics problems squiggles underline message end of line error lens hold wait typing noise java kotlin",
            "The whole problem: no underline, stripe mark or Problems entry until it shows. "
            + "Only its message: the underline shows after the error highlighting delay, and the words after the code wait.")
        {
            When = new(s => s.ProblemsHeldUntil != ProblemHoldWait.Off, "Hold new problems where you are typing is Same as the rest of the file"),
        });

    public static readonly ChoiceSetting<Passenger.Editor.LineEndMessages> ProblemsAtLineEnd = new(s => s.ProblemsAtLineEnd, (s, v) => s with { ProblemsAtLineEnd = v },
        [(Passenger.Editor.LineEndMessages.ErrorsAndWarnings, "Errors and warnings"), (Passenger.Editor.LineEndMessages.Errors, "Errors"),
            (Passenger.Editor.LineEndMessages.Off, "Off")],
        new(D.AnalysisPage, "Show problems at the end of the line", "errors warnings diagnostics problems messages inline end of line error lens virtual text squiggles java kotlin",
            "The message of a line's most severe problem, written after its code. Hover a squiggle or the message for all of them."));

    public static readonly NumberSetting ProblemsAtLineEndOpacity = new(s => s.ProblemsAtLineEndOpacity,
        (s, v) => s with { ProblemsAtLineEndOpacity = (int)Math.Round(v) }, 10, 100, 10,
        new(D.AnalysisPage, "Opacity of problems at the end of the line", "errors warnings diagnostics problems messages inline end of line error lens virtual text opacity transparency fade dim faded java kotlin",
            "How strongly the messages written after the code show. Lower fades them so they draw the eye less than the code."), "%");

    public static readonly ToggleSetting ReformatOnSave = new(s => s.ReformatOnSave, (s, v) => s with { ReformatOnSave = v },
        new(D.SavingPage, "Reformat on save", "format code java kotlin save all",
            "Reformat changed Java and Kotlin files when you choose Save or Save All. Autosave never reformats."));

    public static readonly ToggleSetting SaveOnDeactivation = new(s => s.SaveOnDeactivation, (s, v) => s with { SaveOnDeactivation = v },
        new(D.SavingPage, "Save when leaving the IDE", "autosave automatic save save files deactivation leaving focus other application terminal window",
            "Every changed file is saved when the focus goes to another program or to the terminal. A file changed on disk meanwhile, "
            + "a read-only file and a file in a folder that is not trusted are left unsaved."));

    /// <summary>Whether changed files save once the person has been idle; its row is the dialog's, built round
    /// <see cref="IdleSeconds"/>'s box.</summary>
    public static readonly ToggleSetting SaveWhenIdle = new(s => s.SaveWhenIdle, (s, v) => s with { SaveWhenIdle = v });

    /// <summary>How long, in seconds, no key or click waits before idle saving; its row is the dialog's, with
    /// <see cref="SaveWhenIdle"/>'s check.</summary>
    public static readonly NumberSetting IdleSeconds = new(s => s.IdleSeconds, (s, v) => s with { IdleSeconds = (int)v }, 1, 3600, 1);

    public static readonly ToggleSetting EnsureFinalLineBreak = new(s => s.EnsureFinalLineBreak, (s, v) => s with { EnsureFinalLineBreak = v },
        new(D.SavingPage, "Ensure a final line break on save", "final line break newline end of file eol insert_final_newline save autosave editorconfig",
            "Every save, autosave too, ends a file with a line break. A .editorconfig whose insert_final_newline is false saves it with none."));

    public static readonly StepFiltersSetting StepFilters = new(s => s.StepFilters, (s, v) => s with { StepFilters = v },
        new(D.DebuggerPage, "Classes stepping never enters", "step filters stepping debugger exclude excluded class patterns enter into java jdk libraries force step into",
            "Each pattern is a class name, with one * at its start or end, such as java.*. Force Step Into ignores this list. "
            + "No patterns entered: stepping enters every class."));

    public static readonly ToggleSetting StopOnConditionError = new(s => s.StopOnConditionError, (s, v) => s with { StopOnConditionError = v },
        new(D.DebuggerPage, "Stop when a breakpoint condition fails", "debugger breakpoint condition error failed stops suspend evaluation exception continue resume java kotlin",
            "On, a condition that cannot be evaluated stops the program and its error is shown in the Debug console. "
            + "Off, the error is still shown there and the program goes on. A log expression that fails still stops the program."));

    public static readonly ToggleSetting WarnMethodBreakpointsCanBeSlow = new(s => s.WarnMethodBreakpointsCanBeSlow, (s, v) => s with { WarnMethodBreakpointsCanBeSlow = v },
        new(D.DebuggerPage, "Warn that method breakpoints can slow HotSpot", "debugger method breakpoint warning slow hotspot performance entry events",
            "Shown when you edit a method breakpoint."));

    public static readonly ToggleSetting ShowPassedTests = new(s => s.ShowPassedTests, (s, v) => s with { ShowPassedTests = v },
        new(D.UnitTestsPage, "Show passed tests", "tests junit passed successes tree toolbar filter shown hidden",
            "The Tests window's Show Passed toggle changes this too."));

    public static readonly ToggleSetting ShowIgnoredTests = new(s => s.ShowIgnoredTests, (s, v) => s with { ShowIgnoredTests = v },
        new(D.UnitTestsPage, "Show ignored tests", "tests junit ignored skipped disabled tree toolbar filter shown hidden",
            "Skipped tests. The Tests window's Show Ignored toggle changes this too."));

    public static readonly ChoiceSetting<Jvm.JavaFormatterChoice> JavaFormatter = new(s => s.JavaFormatter, (s, v) => s with { JavaFormatter = v },
        [(Jvm.JavaFormatterChoice.IntelliJ, "IntelliJ IDEA's style (Wayfarer's profile)"), (Jvm.JavaFormatterChoice.Eclipse, "Eclipse's built-in style"),
            (Jvm.JavaFormatterChoice.File, "An Eclipse formatter XML file")],
        new(D.CodeStylePage, "Java formatter", "java format formatter code style eclipse intellij profile xml reformat layout",
            "How Java files are laid out. A running Java language server is told of a change at once (a starting one, when it registers). A file that is gone or "
            + "unreadable later leaves IntelliJ IDEA's style in its place — checked again before each reformat, and said once in the status bar."));

    public static readonly FormatterFileSetting JavaFormatterFile = new(s => s.JavaFormatterFile, (s, v) => s with { JavaFormatterFile = v },
        new(D.CodeStylePage, "Eclipse formatter file", "java format formatter eclipse xml file profile browse path")
        {
            When = new(s => s.JavaFormatter == Jvm.JavaFormatterChoice.File, "Java formatter is not An Eclipse formatter XML file"),
        });

    public static readonly TextSetting JavaFormatterProfile = new(s => s.JavaFormatterProfile, (s, v) => s with { JavaFormatterProfile = v },
        new(D.CodeStylePage, "Profile in that file", "java format formatter eclipse xml profile name several",
            "Needed only where the file has several profiles. Blank uses its only profile.")
        {
            When = new(s => s.JavaFormatter == Jvm.JavaFormatterChoice.File, "Java formatter is not An Eclipse formatter XML file"),
        },
        refused: s => s.JavaFormatter == Jvm.JavaFormatterChoice.File
            && s.JavaFormatterFile is { } file && Path.IsPathRooted(file) && Jvm.JavaFormatterFiles.TryProfiles(file, null, out _, out _)
            ? Jvm.JavaFormatterFiles.WhyNot(new(s.JavaFormatter, s.JavaFormatterFile, s.JavaFormatterProfile))
            : null);

    public static readonly ToggleSetting SoftWrapIndent = new(s => s.SoftWrapIndent, (s, v) => s with { SoftWrapIndent = v },
        new(D.EditorPage, "Use the original line's indent for wrapped fragments", "soft wrap wrapped indent indentation fragments"));

    public static readonly ToggleSetting ShowWhitespaces = new(s => s.ShowWhitespaces, (s, v) => s with { ShowWhitespaces = v },
        new(D.EditorPage, "Show whitespaces", "whitespace spaces tabs dots arrows invisible characters appearance",
            "Spaces drawn as dots and tabs as arrows in every file; View | Active Editor | Show Whitespaces turns it on or off for one."));

    public static readonly NumberSetting WheelLines = new(s => s.WheelLines ?? SystemWheel.System.Lines, (s, v) => s with { WheelLines = (int)v },
        1, SystemWheel.Most, 1,
        new(D.EditorPage, "Lines a wheel notch scrolls", "mouse wheel scroll lines notch speed system",
            "How far a notch scrolls the editor, the Terminal, consoles, tables, completion's list and the tabs: as the system's mouse settings say (3 lines where they say nothing), or the lines set here."),
        given: s => s.WheelLines is not null, same: ("From the system", s => s with { WheelLines = null }));

    public static readonly ToggleSetting WheelZoom = new(s => s.WheelZoom, (s, v) => s with { WheelZoom = v },
        new(D.EditorPage, $"Change font size with {KeyWords.Held(Passenger.Editor.Keystroke.Command, "Mouse Wheel")}",
            "zoom font size mouse wheel scroll ctrl control command cmd"));

    public static readonly NumberSetting MarkdownFontSize = new(s => s.MarkdownSize(), (s, v) => s with { MarkdownFontSize = v },
        AppSettings.MinFontSize, AppSettings.MaxFontSize, 1,
        new(D.EditorPage, "Markdown font size", "markdown preview what's new release notes font size text zoom larger smaller reading",
            $"The size in points of the words in a Markdown file's preview and in What's New, their headings and code keeping their proportions. Where {KeyWords.Held(Passenger.Editor.Keystroke.Command, "Mouse Wheel")} changes the font size, it changes this over them."),
        given: s => s.MarkdownFontSize is not null);

    public static readonly ChoiceSetting<MiddleClick> MiddleClick = new(s => s.MiddleClick, (s, v) => s with { MiddleClick = v },
        [(WayfarerWanderer.App.Shell.Settings.MiddleClick.Gesture, "Keymap's gesture"), (WayfarerWanderer.App.Shell.Settings.MiddleClick.Autoscroll, "Autoscroll")],
        new(D.EditorPage, "Middle click", "middle click mouse button autoscroll auto scroll pan go to declaration column selection gesture",
            "Autoscroll marks where you press and scrolls the text toward the pointer, faster the farther it goes, until a click or a key; "
            + "held and dragged, until you let go. A middle click with a modifier key held does what the keymap gives it either way."));

    public static readonly ToggleSetting FoldComments = new(s => s.FoldComments, (s, v) => s with { FoldComments = v },
        new(D.CodeFoldingPage, "Comments", $"{D.FoldingWords} block comments xml json",
            "Fold by default: what folds as a file opens. Comments over several lines, in XML and JSON."));

    public static readonly ToggleSetting FoldXmlTags = new(s => s.FoldXmlTags, (s, v) => s with { FoldXmlTags = v },
        new(D.CodeFoldingPage, "XML tags", $"{D.FoldingWords} xml elements tags pom maven iml fxml"));

    public static readonly NumberSetting TerminalFontSize = new(s => s.TerminalFontSize, (s, v) => s with { TerminalFontSize = v },
        AppSettings.MinFontSize, AppSettings.MaxFontSize, 1, new(D.TerminalPage, "Font size", "font size shell"));

    public static readonly FontSetting TerminalFontFamily = new(nameof(AppSettings.TerminalFontFamily), s => s.TerminalFontFamily, (s, v) => s with { TerminalFontFamily = v },
        "Same as the editor", FontChoices.Code, new(D.TerminalPage, "Font family", "font family typeface monospace monospaced shell"));

    public static readonly ProgramSetting TerminalShell = new(s => s.TerminalShell, (s, v) => s with { TerminalShell = v },
        () => Passenger.Terminal.TerminalSession.DefaultShell().App, new(D.TerminalPage, "Shell path", "shell zsh bash powershell pwsh cmd program",
            "The program a new terminal tab starts, its arguments after it. Empty, your login shell."));

    public static readonly ToggleSetting TerminalCopyOnSelection = new(s => s.TerminalCopyOnSelection, (s, v) => s with { TerminalCopyOnSelection = v },
        new(D.TerminalPage, "Copy on selection", "copy selection clipboard mouse drag word"));

    public static readonly ToggleSetting TerminalCursorBlinking = new(s => s.TerminalCursorBlinking, (s, v) => s with { TerminalCursorBlinking = v },
        new(D.TerminalPage, "Cursor blinking", "cursor caret blink blinking", "Programs can override this setting until the terminal is reset."));

    public static readonly ChoiceSetting<Passenger.Terminal.CursorShape> TerminalCursorStyle = new(s => s.TerminalCursorStyle, (s, v) => s with { TerminalCursorStyle = v },
        [(Passenger.Terminal.CursorShape.Block, "Block"), (Passenger.Terminal.CursorShape.Bar, "Line"), (Passenger.Terminal.CursorShape.Underline, "Underline")],
        new(D.TerminalPage, "Cursor style", "cursor caret type style shape block line bar underline",
            "Programs can override this setting until the terminal is reset. Caret width (Editor) sets how broad Line and Underline are."));

    public static readonly ChoiceSetting<DiffPlace> OpenDiffsIn = new(s => s.OpenDiffsIn, (s, v) => s with { OpenDiffsIn = v },
        [(DiffPlace.Tab, "An editor tab"), (DiffPlace.Window, "A separate window")],
        new(D.VersionControlPage, "Open diffs in", "diff diffs show diff compare with revision branch commit log files window tab editor separate git vcs",
            "Where Show Diff, Compare With and a commit's file in the Git log show the two versions."));

    public static readonly ChoiceSetting<DiffHighlighting> DiffHighlighting = new(s => s.DiffHighlighting, (s, v) => s with { DiffHighlighting = v },
        Vcs.DiffView.HighlightingWays,
        new(D.VersionControlPage, "Highlighting differences", "diff highlight highlighting differences words characters lines inline changed git vcs",
            "What a diff marks inside the lines that changed. A diff's own Settings changes it too."));

    public static readonly ToggleSetting DiffSoftWrap = new(s => s.DiffSoftWrap, (s, v) => s with { DiffSoftWrap = v },
        new(D.VersionControlPage, "Soft-wrap diffs and merges", "diff merge soft wrap wrapping wrapped long lines conflicts git vcs",
            "Whether a new diff or merge wraps the lines wider than its panes. A diff's or a merge's own Settings turns it for that one alone."));

    public static readonly ToggleSetting ShowChangedLines = new(s => s.ShowChangedLines, (s, v) => s with { ShowChangedLines = v },
        new(D.VersionControlPage, "Show how many lines each change adds and removes", "lines added removed changed count number size diff stat numstat commit files git vcs plus minus",
            "As “+12 −3” beside each file in the Commit window, in a commit's and a stash's files, and in a diff's bar. A file that isn't text says none."));

    public static readonly ChoiceSetting<CheckoutChanges> ChangesAtCheckout = new(s => s.ChangesAtCheckout, (s, v) => s with { ChangesAtCheckout = v },
        [(CheckoutChanges.Ask, "Ask"), (CheckoutChanges.Bring, "Bring them along"), (CheckoutChanges.StashAndReturn, "Stash them, unstashed on return"),
            (CheckoutChanges.Stash, "Stash them")],
        new(D.VersionControlPage, "Uncommitted changes at a checkout",
            "checkout check out switch branch revision uncommitted changes local modifications stash shelve discard bring carry keep smart git vcs",
            "What checking out a branch or a commit does with changes not yet committed: you are asked, or they are brought along, or stashed, then "
            + "unstashed as the branch they were left on is checked out again, or left in the stash list. Where the branch checked out changes a file "
            + "they change too, git cannot bring them, and you are asked. The question's Don't ask again sets this."));

    public static readonly ToggleSetting TraceProtocols = new(s => s.TraceProtocols, (s, v) => s with { TraceProtocols = v },
        new(D.DiagnosticsPage, "Trace protocol messages", "trace log dap json-rpc debugger adapter messages verbose",
            "Every message to and from the debugger is written to dap.log in the logs folder."));

    public static readonly ToggleSetting LogEveryProgram = new(s => s.LogEveryProgram, (s, v) => s with { LogEveryProgram = v },
        new(D.DiagnosticsPage, "Log every program started", "debug log processes programs commands git java gradle maven exit code time",
            $"Each program the IDE runs (git, the JDK's tools, the servers) is written to {IdeLog.Ide}.log with its exit code and time. "
            + "Otherwise only those that fail or take a second or more are."));

    public static readonly ChoiceSetting<Jvm.JavaLanguageServerChoice> JavaLanguageServer = new(s => s.JavaLanguageServer, (s, v) => s with { JavaLanguageServer = v },
        [(Jvm.JavaLanguageServerChoice.Automatic, "Automatic"), (Jvm.JavaLanguageServerChoice.Wayfarer, "Wayfarer's own copy"),
         (Jvm.JavaLanguageServerChoice.VsCode, "VS Code's redhat.java"), (Jvm.JavaLanguageServerChoice.Folder, "A folder")],
        new(D.JavaLanguageServerPage, "Use", D.JavaServerWords,
            $"Automatic starts the newer of Wayfarer's own copy and VS Code's redhat.java. {Jvm.JdtlsInstalls.Variable}, where set, wins over this. "
            + "A change takes effect when Java's server starts next: Retry Java Import, or reopen the folder."));

    public static readonly ToggleSetting OfferAgents = new(s => s.OfferAgents, (s, v) => s with { OfferAgents = v },
        new(D.AgentsPage, "Offer to connect installed agents", D.McpWords,
            $"When a trusted folder with projects opens, {Product.Name} looks for the AI agents installed on this computer, by their commands and their own settings files, "
            + $"and offers once to connect those that aren't. It reads those files alone and sends nothing anywhere. Off, {Product.Name} doesn't look, and this page lists no agents."));

    public static readonly ToggleSetting McpServer = new(s => s.McpServer, (s, v) => s with { McpServer = v },
        new(D.AgentsPage, "Enable MCP server", D.McpWords,
            "Agents started with --mcp-attach can join this window without asking to read and search files, inspect symbols, problems, Git history and settings, and see the window. "
            + "Off, the window asks before letting each agent in. Either way, the window asks before an agent changes files, builds, runs, tests, debugs, uses Git or the terminal, changes settings, drives the window, or opens another folder here. A tool, or every tool at the agent's request, you may allow once, until the window closes or always; opening another folder asks each time."));
}
