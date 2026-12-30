// From Passenger 91ab762a src/Passenger.App/Settings/AppSettings.cs, MIT (notices/Passenger/LICENSE): the .NET, web, Godot,
// and Discord settings cut, with C#'s FormatOnType, WhenDebuggerStops, AskBeforeRerun and the Browser (and its
// former debugBrowser name) that came with 0.4.2.
// Taken from v0.5.1: FilledFolderIcons, ConsoleFontSize and ConsoleSize(). Left at the stamp: the settings Wayfarer has not.
using System.Text.Json.Nodes;
using WayfarerWanderer.App.Shell.State;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>What a person has set in Settings: the theme, the editor's and the terminal's font, the shell. Kept in the
/// store's <c>settings.json</c> (only by the window a person uses: a headless IDE starts on the defaults and keeps
/// nothing); a value the file lacks takes its default, and one out of range is brought into it.</summary>
public sealed record AppSettings : IStateDocument<AppSettings>
{
    /// <summary>The smallest font Settings offers; a size read from the file is brought between it and the largest.</summary>
    public const double MinFontSize = ThemeFiles.LeastFontSize;

    public const double MaxFontSize = ThemeFiles.MostFontSize;

    /// <summary>Passenger's own size for the code, where neither the person nor the theme gives one.</summary>
    public const double OwnCodeSize = 13;

    /// <summary>Wayfarer's own size for rendered Markdown's words, where the person gives none.</summary>
    public const double OwnMarkdownSize = 14;

    /// <summary>The names that soft-wrap at first.</summary>
    public const string DefaultSoftWrapFiles = "*.md; *.txt; *.rst; *.adoc";

    /// <summary>Dark or light, or as the system is.</summary>
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The theme, by its source and name, or null for Passenger's own, each in the dark or light <see cref="Theme"/>
    /// says.</summary>
    public SourcedTheme? Look { get; init; }

    /// <summary>The code's colours, a code colour scheme by its source and name (Dark or Light as the theme is, over the
    /// theme's ground, so the areas stay told apart), or null for the theme's own.</summary>
    public SourcedTheme? ColourScheme { get; init; }

    /// <summary>Whether High Contrast shows in the theme's and the scheme's place while the system asks for high contrast.</summary>
    public bool FollowSystemContrast { get; init; } = true;

    /// <summary>The colours of tests', changes' and signatures' states: the theme's own, or the colour-blind safe palette over it.</summary>
    public StatePalette StatePalette { get; init; }

    /// <summary>The theme sources the person added, each as <see cref="ThemeSource"/> keeps it, beside Passenger's themes
    /// repository, which every Passenger lists.</summary>
    public IReadOnlyList<string> ThemeSources { get; init; } = [];

    /// <summary>"Merge main menu with window title", which Linux alone offers: the toolbar is the window's title bar
    /// (its window buttons at its right) rather than a strip under the system's. On at first, since the frame Passenger
    /// draws moves, resizes and maximizes as the window manager's own does on GNOME.</summary>
    public bool MergeMainMenuWithWindowTitle { get; init; } = true;

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>The CLI the Containers window and the checks of Dockerfiles and compose files reach the container engine by.</summary>
    public Containers.EngineCli ContainerEngine { get; init; }

    /// <summary>Whether BuildKit checks an open Dockerfile by its build rules, which reads its base images' metadata from
    /// their registries.</summary>
    public bool BuildKitChecks { get; init; } = true;

    /// <summary>The main menu as a bar of its menus on the toolbar (File, Edit, View…) rather than behind its button,
    /// where the system has no menu bar of its own; those the toolbar has no room for behind the button after
    /// them. On at first: Wayfarer's menus are few enough to stand side by side.</summary>
    public bool MainMenuBar { get; init; } = true;

    /// <summary>The window's typeface by its family's name, <see cref="WindowFontNames.SystemUi"/> for the system's own UI
    /// font, or null for the Inter Passenger carries.</summary>
    public string? WindowFontFamily { get; init; }

    /// <summary>The whole interface's scale, on top of the screen's own DPI scaling.</summary>
    public double DisplayScale { get; init; } = 1;

    /// <summary>Where each editor group's tabs stand as the person set it, or null where they set none: the theme's, else
    /// across the top (<see cref="TabsPlace"/>).</summary>
    public EditorTabsPlace? EditorTabs { get; init; }

    /// <summary>How docked tool windows are named as the person set it, or null where they set none: the theme's, else by
    /// stripe icons alone (<see cref="ToolWindowsAs"/>).</summary>
    public ToolWindowLook? ToolWindowLook { get; init; }

    /// <summary>What closing a tool window does to its stripe icon as the person set it, or null where they set none: the
    /// theme's, else keeps it (<see cref="ClosedWindows"/>).</summary>
    public ClosedToolWindows? ClosedToolWindows { get; init; }

    /// <summary>Where Find in Files' results stay as the person set it, or null where they set none: the theme's, else in
    /// its popup alone (<see cref="FindResultsIn"/>).</summary>
    public FindResults? FindResults { get; init; }

    /// <summary>The code font by its family's name, or null for the one Passenger carries.</summary>
    public string? EditorFontFamily { get; init; }

    /// <summary>The code's size in points as the person set it, or null where they set none: the theme's, else
    /// <see cref="OwnCodeSize"/> (<see cref="CodeSize"/>).</summary>
    public double? EditorFontSize { get; init; }

    /// <summary>The size in points of rendered Markdown's words (What's New, a Markdown file's preview) as the person set it,
    /// by hand or with the wheel's zoom over them, or null where they set none: <see cref="OwnMarkdownSize"/>
    /// (<see cref="MarkdownSize"/>).</summary>
    public double? MarkdownFontSize { get; init; }
    public double EditorLineSpacing { get; init; } = 1.2;

    /// <summary>How broad the editor's caret is, and the terminal's line and underline cursors, in the window's units.</summary>
    public double CaretWidth { get; init; } = Passenger.Editor.Carets.DefaultWidth;
    public bool Ligatures { get; init; }

    /// <summary>How the gutter numbers the lines: not at all (and no gutter), each by its own number, or each by how far it
    /// stands from the caret's line.</summary>
    public Passenger.Editor.LineNumbering LineNumbers { get; init; } = Passenger.Editor.LineNumbering.On;

    /// <summary>The navigation bar over the editor, naming where its caret is.</summary>
    public bool ShowNavigationBar { get; init; } = true;

    /// <summary>Rainbow braces: brackets coloured by how deeply they nest.</summary>
    public bool RainbowBraces { get; init; } = true;

    // From 24ddc10d3. Zero leaves the ruler column to .editorconfig.
    public Passenger.Editor.GuideStyle IndentGuides { get; init; } = Passenger.Editor.GuideStyle.Levels;

    public bool ShowRuler { get; init; } = true;

    public int RulerColumn { get; init; }

    /// <summary>"Show sticky lines": the headings of the blocks the first line in sight is inside stay at the editor's top as
    /// it scrolls, on at first.</summary>
    public bool StickyLines { get; init; } = true;

    /// <summary>"Maximum sticky lines": the member's heading and the innermost of the others, never more than a third of the view.</summary>
    public int StickyLineCount { get; init; } = 3;

    /// <summary>"Show code map": the lines drawn as coloured blocks beside the scroll bar, off at first.</summary>
    public bool ShowCodeMap { get; init; }

    /// <summary>The code map's width, in pixels, which a drag of its left edge sets too.</summary>
    public double CodeMapWidth { get; init; } = Passenger.Editor.CodeEditor.DefaultCodeMapWidth;

    /// <summary>Vim mode: the code editors take keys by Vim's normal and insert modes before the keymap.</summary>
    public bool VimMode { get; init; }

    /// <summary>Vim mode's Ctrl keys (<see cref="Passenger.Editor.Vim.CtrlKeys"/>) the keymap takes instead, by Vim's names ("&lt;C-r&gt;"),
    /// a space between each; Vim mode takes those not named (<see cref="Declared.VimKeysToKeymap"/>).</summary>
    public string VimKeysToKeymap { get; init; } = string.Empty;

    /// <summary>In XAML, XML, MSBuild's files and HTML, a start tag's '>' writes its end tag after the caret, and "&lt;/"
    /// the open element's name.</summary>
    public bool CloseTags { get; init; } = true;

    /// <summary>Tab right before a closing bracket or quote the editor typed for you steps over it, rather than indenting
    /// (Passenger.Editor's <c>CodeEditor.TabStepsOverClosers</c>).</summary>
    public bool TabStepsOverClosers { get; init; } = true;

    /// <summary>A pasted block's lines move together to the level of the line it is pasted at, in the paste's step of Undo; off, or
    /// by Paste as Plain Text, they stand as they came.</summary>
    public bool IndentPasted { get; init; } = true;

    /// <summary>In C#, a method chosen from the completion list by Enter, Tab or a click is written called, its parentheses
    /// after it and the caret between them where it takes arguments; off, its name alone.</summary>
    public bool CompletionParentheses { get; init; } = true;

    /// <summary>The live templates a person changed or added, by their key, as differences from the built-in
    /// ones (<see cref="TemplateChange"/>).</summary>
    public Dictionary<string, TemplateChange> LiveTemplates { get; init; } = [];

    /// <summary>Postfix Completion: the postfix templates turned off (false), by language and name; one not
    /// named is on.</summary>
    public Dictionary<string, bool> PostfixTemplates { get; init; } = [];

    /// <summary>Postfix Completion itself: the templates after an expression's dot, typed and Tabbed into place.</summary>
    public bool PostfixCompletion { get; init; } = true;

    /// <summary>Show postfix templates in completion autopopup: whether the list after a dot offers them, which
    /// Tab expands either way.</summary>
    public bool PostfixInCompletion { get; init; } = true;


    /// <summary>Parameter name hints: an argument's parameter shown before it where the call does not say it.</summary>
    public bool ParameterHints { get; init; } = true;

    /// <summary>Parameter Info while typing: typing '(' or ',' in a Java or Kotlin file asks the language server for the
    /// call's signature at once, and the card follows the caret inside the call's parentheses.</summary>
    public bool ParameterInfoOnTyping { get; init; } = true;

    /// <summary>Type name hints: the type of a Java <c>var</c> or a Kotlin <c>val</c>, a lambda's parameter or an
    /// expression-bodied function shown after it where the code does not say it.</summary>
    public bool TypeHints { get; init; } = true;

    /// <summary>Usage counts over declarations: above each type and method of a Java or Kotlin file, how many
    /// places use it (its declaration not counted) and, where it can be implemented or overridden, how many
    /// implementations it has. Only declarations near what is on screen are counted, only while the file's
    /// language server is already running, and a count is kept until the file changes.</summary>
    public bool ShowUsageCounts { get; init; } = true;

    /// <summary>The light bulb in the gutter beside the caret's line where Show Context Actions lists something: wherever
    /// it does, at first; only where it lists a fix; or never.</summary>
    public FixesMarked MarkFixes { get; init; }

    /// <summary>How long typing pauses, in milliseconds, before new errors and warnings from the language server show in the
    /// file typed in; those it no longer finds clear at once. 0 shows them as they come.</summary>
    public int DiagnosticsDelay { get; init; } = DefaultDiagnosticsDelay;

    /// <summary>"Hold new problems where you are typing": whether new errors and warnings where the caret types wait until
    /// the caret leaves (or an explicit Save), wait at most <see cref="EditedLineDiagnosticsDelay"/>, or wait no longer than
    /// the rest of the file.</summary>
    public ProblemHoldWait ProblemsHeldUntil { get; init; } = ProblemHoldWait.UntilLeave;

    /// <summary>How long, in milliseconds, new errors and warnings where the caret types wait after typing there when
    /// <see cref="ProblemsHeldUntil"/> is <see cref="ProblemHoldWait.AfterDelay"/>, unless the caret leaves first: a
    /// statement half written is not yet a mistake. Other lines wait only <see cref="DiagnosticsDelay"/>. 0 holds the line
    /// no longer than the rest of the file.</summary>
    public int EditedLineDiagnosticsDelay { get; init; } = DefaultEditedLineDiagnosticsDelay;

    /// <summary>"Hold new problems while typing in": where new problems wait while the caret types: the line typed on
    /// alone, or the block of a method typed in (an <c>if</c>'s, a lambda's). While the file's brackets don't balance,
    /// new syntax errors anywhere wait too.</summary>
    public ProblemHoldScope ProblemsHeldIn { get; init; } = ProblemHoldScope.Line;

    /// <summary>"What waits there": the whole problem, or only its message after the line's code, its underline showing
    /// after <see cref="DiagnosticsDelay"/>.</summary>
    public ProblemHoldPart ProblemsHeldPart { get; init; } = ProblemHoldPart.Problems;

    /// <summary>"Show problems at the end of the line": the message of a line's most severe error (or warning) written
    /// after its code, as VS Code's Error Lens and Zed do.</summary>
    public Passenger.Editor.LineEndMessages ProblemsAtLineEnd { get; init; } = Passenger.Editor.LineEndMessages.ErrorsAndWarnings;

    /// <summary>How opaque, in percent, the messages <see cref="ProblemsAtLineEnd"/> writes after the code are: below 100
    /// they recede behind the code they follow.</summary>
    public int ProblemsAtLineEndOpacity { get; init; } = DefaultProblemsAtLineEndOpacity;

    /// <summary>The opacity <see cref="ProblemsAtLineEndOpacity"/> starts at: readable, yet quieter than the code.</summary>
    public const int DefaultProblemsAtLineEndOpacity = 60;

    /// <summary>The pause <see cref="DiagnosticsDelay"/> waits at first: long enough for a name being typed, short enough to
    /// follow a mistake left behind.</summary>
    public const int DefaultDiagnosticsDelay = 800;

    /// <summary>The wait <see cref="EditedLineDiagnosticsDelay"/> starts at: long enough to stop and think mid-statement.</summary>
    public const int DefaultEditedLineDiagnosticsDelay = 3000;

    /// <summary>"Soft-wrap these files": a file whose name matches <see cref="SoftWrapFiles"/> opens with its lines
    /// wrapped at the editor's width (View, Active Editor, Soft-Wrap turns it on and off for one file).</summary>
    public bool SoftWrap { get; init; } = true;

    /// <summary>The names that soft-wrap, as masks: <c>*</c> and <c>?</c> as wildcards, <c>;</c> between
    /// them.</summary>
    public string SoftWrapFiles { get; init; } = DefaultSoftWrapFiles;

    /// <summary>"Use the original line's indent for wrapped fragments": a wrapped line's rows after its first start
    /// where its text does.</summary>
    public bool SoftWrapIndent { get; init; } = true;

    /// <summary>Show whitespaces: spaces drawn as dots and tabs as arrows (View, Active Editor, Show Whitespaces turns
    /// it on and off for one file).</summary>
    public bool ShowWhitespaces { get; init; }

    /// <summary>"Change font size with Ctrl+Mouse Wheel" (Command on macOS): off at first, so the wheel only
    /// scrolls.</summary>
    public bool WheelZoom { get; init; }

    /// <summary>The lines a notch of the mouse wheel scrolls as the person set them, or null for the system's
    /// (<see cref="SystemWheel"/>).</summary>
    public int? WheelLines { get; init; }

    /// <summary>"Middle click": what a middle click on the editor's text does with no modifier held, the keymap's gesture at
    /// first (Go to Declaration, a column's drag), or autoscroll.</summary>
    public MiddleClick MiddleClick { get; init; }

    /// <summary>Reformat changed Java and Kotlin files before an explicit Save or Save All.</summary>
    public bool ReformatOnSave { get; init; }

    /// <summary>"Ensure a final line break on save": every save, autosave too, ends a file with a line break where no
    /// .editorconfig sets <c>insert_final_newline</c> for it.</summary>
    public bool EnsureFinalLineBreak { get; init; }

    /// <summary>The class patterns stepping never enters: each a class name pattern for the debug adapter's
    /// exclusions (<see cref="Jvm.JvmStepFilters"/>), the defaults until changed; an empty list enters every
    /// class, and Force Step Into ignores the list either way.</summary>
    public IReadOnlyList<string> StepFilters { get; init; } = Jvm.JvmStepFilters.Defaults;

    /// <summary>Whether a breakpoint condition that cannot be evaluated stops the program, with its error in
    /// the Debug console; off, the error is still said there and the program goes on. A log expression's error
    /// stops it either way, as it always has.</summary>
    public bool StopOnConditionError { get; init; } = true;

    /// <summary>Whether editing a method breakpoint warns that method entry events can slow HotSpot.</summary>
    public bool WarnMethodBreakpointsCanBeSlow { get; init; } = true;

    /// <summary>Whether the Tests window's tree shows passed tests; its toolbar toggle changes it too.</summary>
    public bool ShowPassedTests { get; init; } = true;

    /// <summary>Whether the Tests window's tree shows ignored (skipped) tests; its toolbar toggle changes it too.</summary>
    public bool ShowIgnoredTests { get; init; } = true;

    /// <summary>Which Java formatter JDT LS lays Java out with: Wayfarer's IntelliJ IDEA profile at first,
    /// Eclipse's built-in one, or a profile in the Eclipse formatter XML file named by
    /// <see cref="JavaFormatterFile"/>.</summary>
    public Jvm.JavaFormatterChoice JavaFormatter { get; init; } = Jvm.JavaFormatterChoice.IntelliJ;

    /// <summary>The Eclipse formatter XML file the File choice reads, by its path; null until one is picked.</summary>
    public string? JavaFormatterFile { get; init; }

    /// <summary>The profile named in <see cref="JavaFormatterFile"/> to use, where the file has several; null
    /// for the file's only profile.</summary>
    public string? JavaFormatterProfile { get; init; }

    public double TerminalFontSize { get; init; } = 13;
    /// <summary>The terminal's own font by its family's name, or null for the code font in force.</summary>
    public string? TerminalFontFamily { get; init; }
    public bool TerminalCopyOnSelection { get; init; }
    public bool TerminalCursorBlinking { get; init; }
    public Passenger.Terminal.CursorShape TerminalCursorStyle { get; init; } = Passenger.Terminal.CursorShape.Block;

    /// <summary>Code Folding, Fold by default: the comments a file begins with fold as it opens (a file keeps the folds
    /// it closed with instead, once it has some).</summary>
    public bool FoldFileHeader { get; init; } = true;

    /// <summary>Fold by default: the usings.</summary>
    public bool FoldImports { get; init; } = true;

    /// <summary>Fold by default: documentation comments.</summary>
    public bool FoldDocComments { get; init; }

    /// <summary>Fold by default: the members' bodies.</summary>
    public bool FoldMethodBodies { get; init; }

    /// <summary>Fold by default: #region to #endregion (Preprocessor regions).</summary>
    public bool FoldPreprocessorRegions { get; init; } = true;

    /// <summary>Fold by default: block comments over several lines.</summary>
    public bool FoldComments { get; init; }

    /// <summary>Fold by default: XML elements, in the project files too.</summary>
    public bool FoldXmlTags { get; init; }






    /// <summary>"Tool Window: when build is explicitly invoked, open the build progress view in a tool window": the
    /// Build menu's builds, rebuilds and cleans open the Build window as they start.</summary>
    public bool OpenBuildWindowOnBuild { get; init; } = true;

    /// <summary>"Tool Window: open the build progress view even when the build is invoked implicitly (i.e. Run/Debug)":
    /// the build before Run, Debug or Profile opens it too, while the setting above is on. Off at first, so a run's
    /// build leaves the bottom panel as it was. A test run's build never opens it.</summary>
    public bool OpenBuildWindowOnImplicitBuild { get; init; }

    /// <summary>"Showing build results after build completed": which builds bring the Build window forward as they end,
    /// whatever started them.</summary>
    public BuildResultsMode ShowBuildResults { get; init; } = BuildResultsMode.ForErrors;


    /// <summary>Autosave on frame deactivation: every changed file saved when the focus goes to another program or to
    /// the terminal.</summary>
    public bool SaveOnDeactivation { get; init; } = true;

    /// <summary>"Save files if the IDE is idle": every changed file saved once no key or click has come for <see
    /// cref="IdleSeconds"/>.</summary>
    public bool SaveWhenIdle { get; init; }

    public int IdleSeconds { get; init; } = 15;

    /// <summary>How long the first key of a shortcut of two keys waits for its second before it is forgotten, in seconds.</summary>
    public double ChordWaitSeconds { get; init; } = 2;

    /// <summary>"Reopen projects on startup": started with nothing named, the window opens the folder or solution
    /// opened last, rather than the Welcome screen.</summary>
    public bool ReopenProjectsOnStartup { get; init; } = true;

    /// <summary>"Open project in": where a solution or folder opened from a window that has one goes, a window of its
    /// own, that window's place, or asked each time (Open Solution's This Window and New Window).</summary>
    public OpenProjectIn OpenProjectIn { get; init; } = OpenProjectIn.Ask;

    /// <summary>"Confirm before closing": whether Wayfarer asks the person before it quits (Exit, the system's Quit, the last
    /// window's close) or before any of its windows closes; never at first.</summary>
    public ConfirmClosing ConfirmBeforeClosing { get; init; } = ConfirmClosing.Never;


    /// <summary>How much of a Run, Build or Debug console's text is kept, in KB, the oldest lines dropped past
    /// it.</summary>
    public int ConsoleBufferKb { get; init; } = 1024;

    /// <summary>The consoles' text size in points as the person set it, or null where they set none: the code's
    /// (<see cref="ConsoleSize"/>).</summary>
    public double? ConsoleFontSize { get; init; }

    /// <summary>The keymap the person's keys follow, Settings' Keymap: Visual Studio's at first, so a settings.json
    /// without one keeps the keys it had.</summary>
    public Passenger.Editor.KeymapPreset Keymap { get; init; } = Passenger.Editor.KeymapPreset.VisualStudio;

    /// <summary>The person's shortcuts over the Visual Studio keymap's, by action, in keymap notation ("meta shift K"); an
    /// empty list unbinds the action.</summary>
    public Dictionary<string, string[]> Shortcuts { get; init; } = [];

    /// <summary>The person's shortcuts over the VS Code keymap's, kept apart from Visual Studio's, so a shortcut set over
    /// one keymap is never put over the other.</summary>
    public Dictionary<string, string[]> VSCodeShortcuts { get; init; } = [];

    /// <summary>The person's shortcuts over the IntelliJ IDEA keymap's, kept apart from the others' as VS Code's are.</summary>
    public Dictionary<string, string[]> IntelliJShortcuts { get; init; } = [];

    /// <summary>The person's shortcuts over the Emacs keymap's, kept apart from the others' as VS Code's are.</summary>
    public Dictionary<string, string[]> EmacsShortcuts { get; init; } = [];

    /// <summary>The person's shortcuts over the keymap they chose (a method, so the settings agents list leave it out).</summary>
    public Dictionary<string, string[]> OwnShortcuts() => Keymap switch
    {
        Passenger.Editor.KeymapPreset.VSCode => VSCodeShortcuts,
        Passenger.Editor.KeymapPreset.IntelliJ => IntelliJShortcuts,
        Passenger.Editor.KeymapPreset.Emacs => EmacsShortcuts,
        _ => Shortcuts,
    };

    /// <summary>These settings with these as the person's shortcuts over the keymap they chose.</summary>
    public AppSettings WithOwnShortcuts(Dictionary<string, string[]> shortcuts) => Keymap switch
    {
        Passenger.Editor.KeymapPreset.VSCode => this with { VSCodeShortcuts = shortcuts },
        Passenger.Editor.KeymapPreset.IntelliJ => this with { IntelliJShortcuts = shortcuts },
        Passenger.Editor.KeymapPreset.Emacs => this with { EmacsShortcuts = shortcuts },
        _ => this with { Shortcuts = shortcuts },
    };





    /// <summary>The terminal's shell, or null for the user's own login shell.</summary>
    public string? TerminalShell { get; init; }








    /// <summary>ESLint's "Run for files" at first.</summary>
    /// <summary>Remote JSON Schemas, "Allow downloading JSON Schemas from remote sources": a JSON file's own
    /// <c>$schema</c> on the web is downloaded to check and complete it. Those Passenger carries never are.</summary>
    public bool DownloadJsonSchemas { get; init; } = true;










    /// <summary>Enable MCP Server: agents reaching the window through its socket (<c>--mcp-attach</c>) are
    /// let in without asking. Off until the person turns it on, since any program running as them could then act with
    /// the IDE's permissions; off, the window asks the person before each agent's first call goes on.</summary>
    public bool McpServer { get; init; }

    /// <summary>The folders whose window lets agents in without asking (the question's Always for this folder), whatever
    /// <see cref="McpServer"/> says; Settings › MCP Server lists them, each taken back by Remove. The person's alone:
    /// settings_set refuses it, as it refuses <see cref="McpServer"/>.</summary>
    public IReadOnlyList<string> AgentFolders { get; init; } = [];

    /// <summary>The tools any agent uses unasked in a folder (Allow Always, in the tool's question), each with its folder;
    /// Settings › Agents lists them, each taken back by Remove. The person's alone: settings_set refuses it, as it refuses
    /// <see cref="AgentFolders"/>.</summary>
    public IReadOnlyList<Mcp.AllowedAgentTool> AgentTools { get; init; } = [];

    /// <summary>Offer to connect installed agents: as a trusted folder with projects opens, the window looks for the AI agents
    /// installed on this computer, by their commands and their own settings files, and offers once to connect those that
    /// aren't; Settings › Agents lists them. Off, nothing looks, and the page lists none.</summary>
    public bool OfferAgents { get; init; } = true;

    /// <summary>A client's verbose protocol trace: every message to and from the C# language servers, the debugger and
    /// VSTest written to lsp.log, dap.log and vstest.log in the logs folder (<see cref="IdeLog.Traces"/>).</summary>
    public bool TraceProtocols { get; init; }

    /// <summary>Every program the IDE runs logged in passenger.log with its exit code and time, not only those that
    /// fail or take a while (<see cref="IdeLog.Programs"/>).</summary>
    public bool LogEveryProgram { get; init; }

    /// <summary>Which Eclipse JDT LS serves Java (<see cref="Jvm.JdtlsInstalls.Preference"/>): the newer of Wayfarer's own copy
    /// and VS Code's, either of them, or the one in <see cref="JavaLanguageServerFolder"/>. WAYFARER_JDTLS_HOME still wins.</summary>
    public Jvm.JavaLanguageServerChoice JavaLanguageServer { get; init; } = Jvm.JavaLanguageServerChoice.Automatic;

    /// <summary>The unpacked JDT LS <see cref="JavaLanguageServer"/>'s Folder choice starts.</summary>
    public string? JavaLanguageServerFolder { get; init; }

    /// <summary>The diff's Highlighting Differences: the words that changed inside changed lines marked, at first; the
    /// diff's Settings changes it for every diff after.</summary>
    public DiffHighlighting DiffHighlighting { get; init; } = DiffHighlighting.Words;

    /// <summary>Whether a diff or a merge opens with its lines soft-wrapped, off at first: what a new one starts with, its
    /// own Settings and Soft-Wrap's keys turning it for that view alone.</summary>
    public bool DiffSoftWrap { get; init; }

    /// <summary>Whether the lists of changed files and the diffs say how many lines each change adds and removes ("+12 −3"),
    /// on at first; off, none are counted for a list.</summary>
    public bool ShowChangedLines { get; init; } = true;

    /// <summary>Where a diff opens (Show Diff, Compare With, a commit's file in the log, Compare Files): a tab of the
    /// editors at first, or a window of its own over the IDE's.</summary>
    public DiffPlace OpenDiffsIn { get; init; } = DiffPlace.Tab;

    /// <summary>What the person's checkout does with changes not yet committed: asked at first, or brought along as git
    /// carries them, or stashed (unstashed again on returning, or left in the stash list); asked wherever git cannot bring
    /// them. The question's Don't ask again sets it to the way chosen.</summary>
    public CheckoutChanges ChangesAtCheckout { get; init; } = CheckoutChanges.Ask;

    /// <summary>When the sound cues play (<see cref="SoundCues"/>): while the system says a screen reader runs, at first, so
    /// a person who sees the screen hears none; always; or never.</summary>
    public SoundCuesPlayed SoundCues { get; init; } = SoundCuesPlayed.WithScreenReader;

    /// <summary>A sound as the caret comes to a line holding an error.</summary>
    public bool SoundOnErrorLine { get; init; } = true;

    /// <summary>A sound as the caret comes to a line holding a warning and no error.</summary>
    public bool SoundOnWarningLine { get; init; } = true;

    /// <summary>A sound as the caret comes to a line holding a breakpoint.</summary>
    public bool SoundOnBreakpointLine { get; init; } = true;

    /// <summary>A sound as the caret comes to a line that begins a folded region.</summary>
    public bool SoundOnFoldedLine { get; init; } = true;

    /// <summary>A sound as the caret comes to a line changed since the last commit.</summary>
    public bool SoundOnChangedLine { get; init; } = true;

    /// <summary>A sound as a build passes or fails, each its own.</summary>
    public bool SoundOnBuildEnd { get; init; } = true;

    /// <summary>A sound as a test run passes or fails, each its own.</summary>
    public bool SoundOnTestsEnd { get; init; } = true;

    /// <summary>A sound as the debugger stops the program the person debugs.</summary>
    public bool SoundOnDebuggerStop { get; init; } = true;

    /// <summary>A sound as a command the person ran in the terminal fails, where its shell tells.</summary>
    public bool SoundOnTerminalFailure { get; init; } = true;

    /// <summary>A sound as a save the person asked for is refused (a read-only file, one another program holds, a write
    /// the system refused).</summary>
    public bool SoundOnSaveRefused { get; init; } = true;

    /// <summary>Highlight Words in a change bar's popup: the words that changed marked in what the lines were and in
    /// the file while the popup is open; the popup's toggle changes it.</summary>
    public bool ChangePopupWords { get; init; } = true;

    /// <summary>"Show files with the same names as nested": the Solution view nests files by their nesting rules
    /// (Counter.razor.cs under Counter.razor), on until the Explorer's File Nesting... turns it off.</summary>
    public bool NestFiles { get; init; } = true;

    /// <summary>When the side tool windows run the window's whole height, the bottom ones between them: once the
    /// window is wide for its height, always, or never. Each layout keeps its own sizes.</summary>
    public WideLayout WideLayout { get; init; }

    /// <summary>Whether a plain folder, one Wayfarer draws nothing apart for, shows a folder's icon beside its chevron, or
    /// its chevron alone.</summary>
    public bool PlainFolderIcons { get; init; } = true;

    /// <summary>Whether a plain folder's icon is drawn filled rather than as an outline, a module's folder's then as the
    /// outline, so neither passes for the other.</summary>
    public bool FilledFolderIcons { get; init; }

    /// <summary>The Explorer's Always Select Opened File: the file shown chosen in it as another is shown or opened, on
    /// until its options turn it off.</summary>
    public bool AlwaysSelectOpenedFile { get; init; } = true;

    /// <summary>The Explorer's Open Files with Single Click: a plain click on a file's row opens it, the keys left on the
    /// row; off until its options turn it on.</summary>
    public bool OpenFilesWithSingleClick { get; init; }




    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned, MouseShortcutsKept, ThemesFromTheirRepository, CodeSizeOwnOnlyWhereSet];

    /// <summary><see cref="AgentFolders"/>, <see cref="AgentTools"/> and <see cref="ThemeSources"/> are sets: a folder let in always (a tool allowed, a source added)
    /// from one window while another's Settings takes back a different one stays.</summary>
    public static IReadOnlyList<string> Sets { get; } = [nameof(AgentFolders), nameof(AgentTools), nameof(ThemeSources)];

    /// <summary>The settings naming a program the IDE runs (the terminal's shell, the Java language server it launches): the person's alone to change, which
    /// settings_set refuses an agent.</summary>
    public static IReadOnlySet<string> NamingPrograms { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(TerminalShell),
        nameof(JavaLanguageServer),
        nameof(JavaLanguageServerFolder),
    };

    /// <summary>Why a setting (a property's name) is the person's alone to change, in Refusals' words naming it as
    /// settings.json does (<paramref name="name"/>), which settings_set refuses an agent: whether agents are let in and
    /// where, whether the IDE hears of its own releases (security releases among them), or a program the IDE runs
    /// (<see cref="NamingPrograms"/>); null for one an agent may change.</summary>
    public static string? PersonsAlone(string property, string name) =>
        property == nameof(McpServer) ? Refusals.McpServerIsThePersons
        : property == nameof(AgentFolders) ? Refusals.AgentFoldersAreThePersons
        : property == nameof(AgentTools) ? Refusals.AgentToolsAreThePersons
        : property == nameof(CheckForUpdates) ? Refusals.UpdateChecksAreThePersons
        : NamingPrograms.Contains(property) ? Refusals.SettingNamesProgram(name)
        : null;

    /// <summary>The name <see cref="LineNumbers"/> was kept under while the numbers were only shown or not.</summary>
    private const string FormerLineNumbers = "showLineNumbers";

    /// <summary>A shortcut kept under an action's former id is kept under its id now, unless one is there already, as
    /// <see cref="Clamped"/> reads them: written so, the former id leaves the file, and an action's shortcuts reset stay so.
    /// Line numbers kept shown or not are the numbering On or Off, unless one is kept there already.</summary>
    public static void Renamed(JsonObject settings)
    {
        if (settings.ContainsKey(FormerLineNumbers))
        {
            JsonNode? shown = settings[FormerLineNumbers];
            settings.Remove(FormerLineNumbers);
            string numbers = StateFile.Options.PropertyNamingPolicy!.ConvertName(nameof(LineNumbers));
            if (shown is JsonValue kept && kept.TryGetValue(out bool on) && settings[numbers] is null)
            {
                settings[numbers] = (on ? Passenger.Editor.LineNumbering.On : Passenger.Editor.LineNumbering.Off).ToString();
            }
        }
        foreach (string property in new[] { nameof(Shortcuts), nameof(VSCodeShortcuts), nameof(IntelliJShortcuts), nameof(EmacsShortcuts) })
        {
            if (settings[StateFile.Options.PropertyNamingPolicy!.ConvertName(property)] is not JsonObject shortcuts)
            {
                continue;
            }
            HashSet<string> own = [.. shortcuts.Where(s => s.Value is not null && !AppActions.Formerly.ContainsKey(s.Key)).Select(s => s.Key)];
            foreach (string former in shortcuts.Select(s => s.Key).Where(AppActions.Formerly.ContainsKey).ToList())
            {
                JsonNode? keys = shortcuts[former];
                shortcuts.Remove(former);
                if (keys is not null && !own.Contains(AppActions.Formerly[former]))
                {
                    shortcuts[AppActions.Formerly[former]] = keys;
                }
            }
        }
    }

    /// <summary>Version 2 to 3: an action's own shortcuts, which now give it its mouse shortcuts too, keep those its keymap
    /// gives it, as version 2 kept them beside the person's keys.</summary>
    private static void MouseShortcutsKept(JsonObject settings)
    {
        foreach ((string property, Passenger.Editor.KeymapPreset preset) in new[]
        {
            (nameof(Shortcuts), Passenger.Editor.KeymapPreset.VisualStudio),
            (nameof(VSCodeShortcuts), Passenger.Editor.KeymapPreset.VSCode),
            (nameof(IntelliJShortcuts), Passenger.Editor.KeymapPreset.IntelliJ),
            (nameof(EmacsShortcuts), Passenger.Editor.KeymapPreset.Emacs),
        })
        {
            if (settings[StateFile.Options.PropertyNamingPolicy!.ConvertName(property)] is not JsonObject shortcuts)
            {
                continue;
            }
            Passenger.Editor.Keymap keymap = AppActions.Keymap(preset, new Dictionary<string, string[]>());
            foreach ((string action, JsonNode? keys) in shortcuts)
            {
                if (keys is JsonArray list)
                {
                    foreach (Passenger.Editor.MouseShortcut gesture in keymap.MouseShortcutsFor(AppActions.Now(action)))
                    {
                        list.Add(gesture.Notation());
                    }
                }
            }
        }
    }

    /// <summary>Version 3 to 4: a theme and a code colour scheme chosen when Passenger carried them are the same from
    /// Passenger's themes repository, where they moved.</summary>
    private static void ThemesFromTheirRepository(JsonObject settings) => ThemeSource.MoveFormerChoices(settings,
        StateFile.Options.PropertyNamingPolicy!.ConvertName(nameof(Look)), StateFile.Options.PropertyNamingPolicy.ConvertName(nameof(ColourScheme)));

    /// <summary>Version 4 to 5: the code's size kept as 13, which every earlier version wrote whether or not the person set
    /// it, is left unset, so a theme's size shows; any other size stays the person's.</summary>
    private static void CodeSizeOwnOnlyWhereSet(JsonObject settings)
    {
        string name = StateFile.Options.PropertyNamingPolicy!.ConvertName(nameof(EditorFontSize));
        if (settings[name] is JsonValue size && size.TryGetValue(out double points) && points == OwnCodeSize)
        {
            settings.Remove(name);
        }
    }

    /// <summary>The code's size in force: the person's, else the theme's, else Passenger's own.</summary>
    public double CodeSize() => EditorFontSize ?? Themes.Fonts.CodeSize ?? OwnCodeSize;

    /// <summary>Rendered Markdown's words' size in force: the person's, else Wayfarer's own.</summary>
    public double MarkdownSize() => MarkdownFontSize ?? OwnMarkdownSize;

    /// <summary>The consoles' text size in force: the person's, else the code's.</summary>
    public double ConsoleSize() => ConsoleFontSize ?? CodeSize();

    /// <summary>Where the editor's tabs stand: the person's place, else the theme's, else across the top.</summary>
    public EditorTabsPlace TabsPlace() => EditorTabs ?? Themes.Layout?.EditorTabs ?? EditorTabsPlace.Top;

    /// <summary>How docked tool windows are named: the person's choice, else the theme's, else by stripe icons alone.</summary>
    public ToolWindowLook ToolWindowsAs() => ToolWindowLook ?? Themes.Layout?.ToolWindows ?? WayfarerWanderer.App.Shell.ToolWindowLook.StripeIcons;

    /// <summary>What closing a tool window does to its stripe icon: the person's choice, else the theme's, else keeps it.</summary>
    public ClosedToolWindows ClosedWindows() => ClosedToolWindows ?? Themes.Layout?.ClosedWindows ?? WayfarerWanderer.App.Shell.ClosedToolWindows.KeepIcons;

    /// <summary>Where Find in Files' results stay: the person's choice, else the theme's, else in its popup alone.</summary>
    public FindResults FindResultsIn() => FindResults ?? Themes.Layout?.FindResults ?? WayfarerWanderer.App.Shell.FindResults.Popup;

    /// <summary>A hand-edited or later build's value this build cannot use is brought into range, or back to its default
    /// (each setting of one value as <see cref="Declared"/> says); a shortcut that does not parse is the keymap's to pass over.</summary>
    public AppSettings Clamped()
    {
        AppSettings defaults = new();
        AppSettings clamped = this with
        {
            Shortcuts = Readable(Shortcuts),
            VSCodeShortcuts = Readable(VSCodeShortcuts),
            IntelliJShortcuts = Readable(IntelliJShortcuts),
            EmacsShortcuts = Readable(EmacsShortcuts),
            SoftWrapFiles = SoftWrapFiles ?? defaults.SoftWrapFiles,
            AgentFolders = [.. (AgentFolders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(Passenger.Core.PathNames.Comparer)],
            AgentTools = Mcp.AllowedAgentTool.Readable(AgentTools),
            Look = Named(Look),
            ColourScheme = Named(ColourScheme),
            ThemeSources = [.. (ThemeSources ?? []).Where(s => s is not null && ThemeSource.Of(s, out _) is { Kind: ThemeSourceKind.Folder or ThemeSourceKind.GitHub or ThemeSourceKind.Web } source
                && source != ThemeSource.Repository).Distinct(StringComparer.Ordinal)],
            LiveTemplates = (LiveTemplates ?? []).Where(t => t.Value is not null).ToDictionary(t => t.Key, t => t.Value.Clamped()),
            PostfixTemplates = PostfixTemplates ?? [],
        };
        foreach (Setting setting in Declared.All)
        {
            clamped = setting.Clamp(clamped);
        }
        return clamped;

        // A theme named by nothing, or by no name, is the carried default.
        static SourcedTheme? Named(SourcedTheme? theme) => theme is { Source: { Length: > 0 }, Name: { Length: > 0 } } ? theme : null;

        // A shortcut kept under an action's former id is the action's now (one kept under its id now winning).
        static Dictionary<string, string[]> Readable(Dictionary<string, string[]>? shortcuts) =>
            (shortcuts ?? []).Where(s => s.Value is not null).OrderBy(s => AppActions.Formerly.ContainsKey(s.Key) ? 0 : 1)
                .GroupBy(s => AppActions.Now(s.Key), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Value.Where(k => k is not null).ToArray());
    }

    /// <summary>Whether a region of a kind folds as its file opens, as Fold by default says.</summary>
    public bool FoldsByDefault(Passenger.Editor.FoldKind kind) => kind switch
    {
        Passenger.Editor.FoldKind.FileHeader => FoldFileHeader,
        Passenger.Editor.FoldKind.Imports => FoldImports,
        Passenger.Editor.FoldKind.DocComment => FoldDocComments,
        Passenger.Editor.FoldKind.Body => FoldMethodBodies,
        Passenger.Editor.FoldKind.Region => FoldPreprocessorRegions,
        Passenger.Editor.FoldKind.Comment => FoldComments,
        Passenger.Editor.FoldKind.Tag => FoldXmlTags,
        _ => false,
    };

    /// <summary>Whether a file opens soft-wrapped: its name matches one of <see cref="SoftWrapFiles"/>, ignoring case, while
    /// <see cref="SoftWrap"/> is on.</summary>
    public bool WrapsFile(string path)
    {
        if (!SoftWrap)
        {
            return false;
        }
        string name = Path.GetFileName(path);
        foreach (string mask in SoftWrapFiles.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Matches(mask, name))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether a name matches a mask whose <c>*</c> stands for any run of characters and <c>?</c> for one.</summary>
    private static bool Matches(ReadOnlySpan<char> mask, ReadOnlySpan<char> name)
    {
        while (mask.Length > 0)
        {
            if (mask[0] == '*')
            {
                for (int skip = 0; skip <= name.Length; skip++)
                {
                    if (Matches(mask[1..], name[skip..]))
                    {
                        return true;
                    }
                }
                return false;
            }
            if (name.Length == 0 || (mask[0] != '?' && char.ToUpperInvariant(mask[0]) != char.ToUpperInvariant(name[0])))
            {
                return false;
            }
            mask = mask[1..];
            name = name[1..];
        }
        return name.Length == 0;
    }
}

/// <summary>The choices for "Showing build results after build completed", in the order Settings lists them.</summary>
public enum BuildResultsMode
{
    Always,
    ForWarningsOrErrors,
    ForErrors,
    Never,
}

/// <summary>The choices for "Hold new problems where you are typing", in the order Settings lists them.</summary>
public enum ProblemHoldWait
{
    UntilLeave,
    AfterDelay,
    Off,
}

/// <summary>The choices for "Hold new problems while typing in", in the order Settings lists them.</summary>
public enum ProblemHoldScope
{
    Line,
    Block,
}

/// <summary>The choices for what of a problem waits where the caret types, in the order Settings lists them.</summary>
public enum ProblemHoldPart
{
    Problems,
    Messages,
}

/// <summary>The choices for "Open project in", in the order Settings lists them.</summary>
public enum OpenProjectIn
{
    NewWindow,
    CurrentWindow,
    Ask,
}

/// <summary>The choices for "Confirm before closing", in the order Settings lists them.</summary>
public enum ConfirmClosing
{
    Never,
    WhenQuitting,
    EveryWindow,
}

/// <summary>What a checkout does with changes not yet committed, in the order Settings lists them.</summary>
public enum CheckoutChanges
{
    Ask,
    Bring,
    StashAndReturn,
    Stash,
}

/// <summary>Where a diff opens, in the order Settings lists them.</summary>
public enum DiffPlace
{
    Window,
    Tab,
}

/// <summary>What a middle click on the editor's text does with no modifier held, in the order Settings lists them.</summary>
public enum MiddleClick
{
    Gesture,
    Autoscroll,
}

/// <summary>The lines the light bulb stands beside, in the order Settings lists them.</summary>
public enum FixesMarked
{
    FixesAndRefactorings,
    Fixes,
    Never,
}

/// <summary>When the sound cues play, in the order Settings lists them.</summary>
public enum SoundCuesPlayed
{
    WithScreenReader,
    Always,
    Never,
}

