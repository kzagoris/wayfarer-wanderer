// From Passenger 72f86ac4 src/Passenger.App/Settings/SettingsDialog.cs, MIT (notices/Passenger/LICENSE): its Appearance,
// System Settings, Trusted Folders, Editor, Code Folding, Terminal, Version Control, Keymap, MCP Server and Diagnostics
// pages; the .NET, template, code style and tool pages cut.
// Taken from v0.5.1: Fill icons on plain folders on Appearance; the pages in a tree of groups (ef3d1512b, 586233fda),
// a group's page listing those under it, and a search landing on the first page a setting's row matched before the
// Keymap's shortcuts (f046f5ba8); the consoles' font size on Build, Run and Debug › Run; upstream's split of Editor
// into Typing, Analysis and Hints, and Saving, with its Explorer page; and (Step 7b) its Code Style, Debugger and
// Unit Tests pages; and each page's Restore Defaults (38af4b6eb). Left at the stamp: the pages and settings Wayfarer has not (Build among them), and the move to Words.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>Settings: the pages down the left in a tree under a search box, the chosen page's options on the right, OK,
/// Cancel and Apply below. A search keeps the pages with an option whose words (or its pages' names) match, shown with
/// the pages above them, and shows only those options. The options edit a copy, previewing its visual changes until
/// Apply or OK commits them or closing discards them.</summary>
public sealed partial class SettingsDialog : IdeWindow
{
    public const string Appearance = "Appearance";
    public const string SystemPage = "System Settings";
    public const string AccessibilityPage = "Accessibility";
    public const string EditorPage = "Editor";
    public const string TypingPage = "Typing";
    public const string AnalysisPage = "Analysis and Hints";
    public const string CodeFoldingPage = "Code Folding";
    public const string SavingPage = "Saving";
    public const string CodeStylePage = "Code Style";
    public const string ExplorerPage = "Explorer";
    public const string TerminalPage = "Terminal";
    public const string VersionControlPage = "Version Control";
    public const string DiagnosticsPage = "Diagnostics";
    public const string KeymapPage = "Keymap";
    public const string BuildRunDebugPage = "Build, Run and Debug";
    public const string RunPage = "Run";
    public const string DebuggerPage = "Debugger";
    public const string UnitTestsPage = "Unit Tests";
    public const string LanguagesPage = "Languages and Frameworks";

    /// <summary>The words every Code Folding row is found by.</summary>
    internal const string FoldingWords = "fold by default folding collapse collapsed open opening region";

    /// <summary>Every page under the one it sits under (none at the top), in the order the tree lists them, and, for a page
    /// listed by one with no rows of its own, what it is for: the one declaration of where a page stands, which the tree, a
    /// search and every path to a page follow.</summary>
    private static readonly (string Page, string? Parent, string? About)[] Tree =
    [
        (Appearance, null, null),
        (AccessibilityPage, null, null),
        (SystemPage, null, null),
        (TrustPage, SystemPage, null),
        (DiagnosticsPage, SystemPage, null),
        (KeymapPage, null, null),
        (EditorPage, null, null),
        (TypingPage, EditorPage, null),
        (AnalysisPage, EditorPage, null),
        (CodeFoldingPage, EditorPage, null),
        (SavingPage, EditorPage, null),
        (CodeStylePage, EditorPage, "Kotlin is laid out by kotlin-lsp with IntelliJ's own formatter; Wayfarer has no Kotlin formatter choice."),
        (LiveTemplatesPage, EditorPage, "Live templates: the shortcuts that expand to code, and what Surround With offers around the code chosen."),
        (PostfixCompletionPage, EditorPage, "Postfix templates: an expression, a dot and a name that wraps the expression."),
        (ExplorerPage, null, null),
        (TerminalPage, null, null),
        (VersionControlPage, null, null),
        (BuildRunDebugPage, null, null),
        (RunPage, BuildRunDebugPage, null),
        (DebuggerPage, BuildRunDebugPage, null),
        (UnitTestsPage, BuildRunDebugPage, null),
        (LanguagesPage, null, null),
        (JavaLanguageServerPage, LanguagesPage, "The Java and Kotlin servers: the JDK the Java server runs on, its memory, and what it imports."),
        (AgentsPage, null, null),
    ];

    /// <summary>Every page, in the tree's order.</summary>
    public static IReadOnlyList<string> EveryPage { get; } = [.. Tree.Select(t => t.Page)];

    /// <summary>The page a page sits under; null for one at the top.</summary>
    public static string? ParentOf(string page) => Tree.Single(t => t.Page == page).Parent;

    /// <summary>The pages from the top down to a page, itself last.</summary>
    public static IReadOnlyList<string> PathOf(string page)
    {
        List<string> path = [page];
        for (string? above = ParentOf(page); above is not null; above = ParentOf(above))
        {
            path.Insert(0, above);
        }
        return path;
    }

    /// <summary>A page as a message sends a person to it, by its path in the tree: "Settings | System Settings | Trusted
    /// Folders".</summary>
    public static string PlaceOfPage(string page) => string.Join(" | ", ["Settings", .. PathOf(page)]);

    /// <summary>What a page is for, as the page above it lists it where that one has no rows of its own; null for a page
    /// listed only by a search.</summary>
    public static string? AboutOf(string page) => Tree.Single(t => t.Page == page).About;

    /// <summary>Puts what the options changed in force: from the settings as they were applied last, to the options'.</summary>
    private readonly Action<AppSettings, AppSettings> apply;
    private readonly SettingsPreview? preview;

    /// <summary>The settings as the dialog opened on them or last applied them, which what is changed since is told
    /// from, so another window's change meanwhile is not undone.</summary>
    private AppSettings applied;

    /// <summary>The window's actions, which the keymap page lists.</summary>
    private readonly ActionRegistry actions;
    private readonly Mcp.AgentSetup agents;
    private readonly JavaServerFacts? javaServer;
    private readonly List<Option> options = [];
    private readonly TextBox search;
    private readonly TreeList pages;

    /// <summary>The tree's rows as listed: every page's row under each open one, or, while a search keeps some, those it keeps
    /// and the pages above them, open.</summary>
    private readonly TreeRows<PageRow> pageRows = [];

    /// <summary>Each page's row, by its page.</summary>
    private readonly Dictionary<string, PageRow> rowOf = Tree.ToDictionary(t => t.Page, t => new PageRow(t.Page, PathOf(t.Page).Count - 1));

    /// <summary>The pages a search keeps options of (or the Keymap page's own finds), in the tree's order; every page while
    /// there is no search.</summary>
    private string[] kept = [];

    /// <summary>What the link under "Nothing matches" asks for: the search emptied.</summary>
    private const string ClearSearchId = "settings.clearSearch";

    /// <summary>Whether a search (or Find Actions by Shortcut) narrows the pages.</summary>
    private bool searching;

    /// <summary>The pages open as the person left them, kept while a search opens those above what it keeps.</summary>
    private HashSet<string>? openBeforeSearch;
    private readonly TextBlock heading;

    /// <summary>Restore Defaults, at the page's heading: the settings of the rows the page shows back as a fresh Wayfarer
    /// has them, unapplied until Apply or OK as any change is; greyed, saying so, while none of them differs, and shown only
    /// on a page of settings (<see cref="RestoreDefaults"/>).</summary>
    public Button RestoreDefaultsButton { get; } = new() { Content = "Restore Defaults", VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Why Restore Defaults is greyed on a page as a fresh Wayfarer has it.</summary>
    public const string NothingToRestore = "Every setting on this page is at its default";

    /// <summary>Why Restore Defaults is greyed on the Keymap page while it lists some of its actions.</summary>
    public const string KeymapNarrowed = "Clear the search to restore the whole keymap";

    private readonly StackPanel body;
    private readonly ToolWindows.EmptyState nothing;

    /// <summary>The page's room at its right: its gutter, where its scroll bar shows over the page, clear of what it shows.</summary>
    private const double Gutter = Gaps.Page;

    /// <summary>The search field's room in the pages' column, the pages' bands as wide as it below.</summary>
    private static readonly Thickness PagesInset = new(Gaps.Normal);

    /// <summary>What a page keeps above its options as they scroll (the Keymap page's toolbar).</summary>
    private readonly Decorator pageTop = new() { Margin = new Thickness(0, 0, Gutter, 0) };

    /// <summary>OK and Apply, which put the options in force: greyed while an option holds a value Settings refuses.</summary>
    private readonly Button ok = DialogFooter.Default();
    private readonly Button applyButton = new() { Content = "Apply" };

    /// <param name="preview">An optional temporary visual overlay, released when this dialog closes.</param>
    /// <param name="trust">The folders the person answered for, which the Trusted Folders page shows, where the window keeps them.</param>
    /// <param name="agents">How an agent connects to this copy of Wayfarer, for the Agents page.</param>
    /// <param name="javaServer">The window's Java server and its import's advice, for the Java Language Server page.</param>
    /// <param name="connector">The window's connecting of agents, for the Agents page's agents on this computer.</param>
    public SettingsDialog(AppSettings current, ActionRegistry actions, Action<AppSettings, AppSettings> apply, SettingsPreview? preview = null, TrustAnswers? trust = null, Mcp.AgentSetup? agents = null,
        JavaServerFacts? javaServer = null, Agents.AgentConnector? connector = null)
    {
        this.javaServer = javaServer;
        this.connector = connector;
        this.apply = apply;
        this.trust = trust;
        this.preview = preview;
        this.agents = agents ?? Mcp.AgentSetup.Here(null, current.TerminalShell);
        Closed += (_, _) => preview?.Dispose();
        this.actions = actions;
        Working = current;
        applied = current;
        Title = "Settings";
        Width = DialogWidths.Workspace;
        Height = 700;
        MinWidth = 640;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        AddOptions();
        search = SearchBox.Of("Search settings");
        search.Margin = new Thickness(PagesInset.Left, PagesInset.Top, PagesInset.Right, Gaps.Small);
        search.TextChanged += (_, _) => Filter();
        pages = new TreeList { Classes = { StyleClasses.Tree, StyleClasses.Pages }, Padding = new Thickness(PagesInset.Left, 0), ItemsSource = pageRows };
        ReusedRows.Use(pages, PageRowView);
        TreeKeys.Attach<PageRow>(pages, Toggle);
        pages.SelectionChanged += (_, _) => ShowPage();
        heading = new TextBlock { Classes = { StyleClasses.PageTitle }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        RestoreDefaultsButton.Click += (_, _) => RestoreDefaults();
        // The scroll bar shows over the scrolled page's right, so the gutter is inside it: the bar stands there, beside the rows.
        body = new StackPanel { Spacing = Gaps.Wide, Margin = new Thickness(0, 0, Gutter, 0) };
        nothing = new ToolWindows.EmptyState("Nothing matches") { IsVisible = false };
        nothing.Offer(ClearSearchId, "Clear Search");
        nothing.ActionRequested += (_, _) =>
        {
            Query = string.Empty;
            search.Focus();
        };

        ok.Click += (_, _) => Ok();
        applyButton.Click += (_, _) => Apply();

        Border leftPane = DialogSide.Of(search, pages, 240);
        DockPanel right = new() { Margin = new Thickness(Gaps.Page, Gaps.Group, 0, 0) };
        DockPanel.SetDock(RestoreDefaultsButton, Dock.Right);
        DockPanel headingRow = new() { HorizontalSpacing = Gaps.Normal, Margin = new Thickness(0, 0, Gutter, Gaps.Wide), Children = { RestoreDefaultsButton, heading } };
        DockPanel.SetDock(headingRow, Dock.Top);
        DockPanel.SetDock(pageTop, Dock.Top);
        right.Children.Add(headingRow);
        right.Children.Add(pageTop);
        ScrollViewer rows = new() { Content = body };
        // Where a search keeps nothing, it says so in the page's place, where the eye goes for what it found.
        right.Children.Add(new Panel { Children = { rows, nothing } });
        Content = DialogFooter.Page(new DockPanel { Children = { leftPane, right } }, DialogFooter.OkCancel(ok, () => Close(false), more: applyButton));
        Filter();
        FirstKeys = search;
    }

    /// <summary>The settings as the options now stand.</summary>
    public AppSettings Working { get; private set; }

    public string Query
    {
        get => search.Text ?? string.Empty;
        set => search.Text = value;
    }

    /// <summary>The pages a search keeps options of, in the tree's order; every page with options of its own while there is
    /// no search.</summary>
    public IReadOnlyList<string> Pages => [.. kept.Where(p => options.Any(o => o.Page == p) || p == KeymapPage)];

    /// <summary>The tree's rows as listed, each page's name indented two spaces a level below the top.</summary>
    public IReadOnlyList<string> Listed => [.. pageRows.Select(r => new string(' ', r.Depth * 2) + r.Page)];

    /// <summary>The page chosen; set, the pages above it open so its row shows.</summary>
    public string? Page
    {
        get => (pages.SelectedItem as PageRow)?.Page;
        set
        {
            if (value is not null && rowOf.ContainsKey(value))
            {
                foreach (string above in PathOf(value).SkipLast(1))
                {
                    rowOf[above].IsExpanded = true;
                }
                ListRows();
            }
            pages.SelectedItem = value is null ? null : rowOf.GetValueOrDefault(value);
        }
    }

    /// <summary>Opens or closes a page's row; one closed over the page chosen takes the choice.</summary>
    private void Toggle(PageRow row)
    {
        if (!row.Expands)
        {
            return;
        }
        bool hid = row.IsExpanded && Page is { } chosen && PathOf(chosen).SkipLast(1).Contains(row.Page);
        row.IsExpanded = !row.IsExpanded;
        ListRows();
        if (hid)
        {
            pages.SelectedItem = row;
        }
        pages.Retell();
    }

    /// <summary>Lists the rows: under each open page those the search keeps (every one without a search), a page opening
    /// only where it has some.</summary>
    private void ListRows()
    {
        HashSet<string> listed = [.. kept.SelectMany(PathOf)];
        IEnumerable<PageRow> Under(string? parent) => Tree.Where(t => t.Parent == parent && listed.Contains(t.Page)).Select(t => rowOf[t.Page]);
        foreach (PageRow row in rowOf.Values)
        {
            row.Expands = Under(row.Page).Any();
        }
        pageRows.Show([.. TreeRows<PageRow>.Shown(Under(null), row => row.IsExpanded ? Under(row.Page) : null)]);
    }

    /// <summary>The options the chosen page shows now, by their labels.</summary>
    public IReadOnlyList<string> Shown => [.. options.Where(o => o.Page == Page && o.Kept).Select(o => o.Label)];

    /// <summary>The pages the page chosen lists, each with the words under its link.</summary>
    public IReadOnlyList<(string Page, string Said)> Links =>
        [.. body.Children.OfType<StackPanel>().Select(p => p.Children is [Button { Tag: string page } go, TextBlock said] && go.Classes.Contains(StyleClasses.Link)
            ? (page, said.Text ?? string.Empty) : (null, null)).Where(l => l.Item1 is not null).Select(l => (l.Item1!, l.Item2!))];

    /// <summary>Why the options as they stand cannot be put in force, naming the setting whose value Settings refuses;
    /// null when they can.</summary>
    public string? Refused => Declared.All.Select(s => s.Refused(applied, Working)).FirstOrDefault(r => r is not null);

    /// <summary>OK: the settings applied, and the dialog closed; nothing while a value is refused.</summary>
    public void Ok()
    {
        if (Refused is null)
        {
            Apply();
            Close(true);
        }
    }

    /// <summary>Apply: what the options changed put in force, the dialog kept open; nothing while a value is refused.</summary>
    public void Apply()
    {
        if (Refused is null)
        {
            apply(applied, Working);
            applied = Working;
            preview?.Update(applied, Working);
            ApplyTrust();
        }
    }

    /// <summary>Changes one setting, as its option does, OK and Apply greyed while a value it holds is refused.</summary>
    public void Change(Func<AppSettings, AppSettings> change)
    {
        Working = change(Working);
        ok.IsEnabled = applyButton.IsEnabled = Refused is null;
        preview?.Update(applied, Working);
        foreach ((_, Control editor, SettingWhen when) in dependents)
        {
            Follow(editor, when);
        }
        FollowDefaults();
    }

    /// <summary>The settings the page's Restore Defaults puts back, each with how its row shows it again: those of the rows
    /// the page shows, and the Keymap page's keymap and shortcuts.</summary>
    private IEnumerable<(IReadOnlyList<IReadOnlyList<string>> Members, Action ShowAgain)> Restorable()
    {
        foreach (Option option in options.Where(o => o.Page == Page && o.Kept && o.Members.Count > 0))
        {
            yield return (option.Members, option.ShowAgain);
        }
        if (Page == KeymapPage)
        {
            yield return (KeymapMembers, ShowKeymapAgain);
        }
    }

    /// <summary>Restore Defaults shown on a page of settings, greyed, saying why, while none of its settings differs from a
    /// fresh Wayfarer's; on the Keymap page also while a search keeps some of its actions out of sight.</summary>
    private void FollowDefaults()
    {
        (IReadOnlyList<IReadOnlyList<string>> Members, Action ShowAgain)[] here = [.. Restorable()];
        RestoreDefaultsButton.IsVisible = here.Length > 0;
        string? why = here.Length == 0 ? null
            : !SettingMembers.FromDefaults(Working, here.SelectMany(r => r.Members)) ? NothingToRestore
            : Page == KeymapPage && searching ? KeymapNarrowed : null;
        bool held = why is not null && RestoreDefaultsButton.IsFocused;
        ToolButtons.Grey(RestoreDefaultsButton, why, Page == LiveTemplatesPage ? "Every built-in template as it came, and those you added taken out" : null);
        if (held)
        {
            // Greyed, it would leave the keyboard nowhere.
            pages.Focus();
        }
    }

    /// <summary>Restore Defaults: the settings of the rows the page shows back as a fresh Wayfarer has them, as one change,
    /// unapplied until Apply or OK; each row shows them again.</summary>
    public void RestoreDefaults()
    {
        (IReadOnlyList<IReadOnlyList<string>> Members, Action ShowAgain)[] here = [.. Restorable()];
        if (here.Length == 0 || !RestoreDefaultsButton.IsEnabled)
        {
            return;
        }
        Change(s => SettingMembers.Restored(s, here.SelectMany(r => r.Members)));
        foreach ((_, Action showAgain) in here)
        {
            showAgain();
        }
        ShowPage();
    }

    private void Filter()
    {
        string[] words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Func<Option, bool> byShortcut = ShortcutFiltered();
        foreach (Option option in options)
        {
            option.Kept = words.All(w => option.Words.Contains(w, StringComparison.OrdinalIgnoreCase)
                || PathOf(option.Page).Any(p => p.Contains(w, StringComparison.OrdinalIgnoreCase))) && byShortcut(option);
            if (option.Row is { } row)
            {
                row.IsVisible = option.Kept;
            }
        }
        string? was = Page;
        searching = words.Length > 0 || shortcutFilter is not null;
        bool keymapsOwn = shortcutFilter is not null || FindsKeymapChoice(words);
        kept = !searching ? [.. EveryPage] : [.. EveryPage.Where(p => options.Any(o => o.Page == p && o.Kept) || (p == KeymapPage && keymapsOwn))];
        // A search opens the pages above what it keeps, the person's own opening coming back once it is cleared.
        if (searching)
        {
            openBeforeSearch ??= [.. rowOf.Values.Where(r => r.IsExpanded).Select(r => r.Page)];
            foreach (string above in kept.SelectMany(p => PathOf(p).SkipLast(1)))
            {
                rowOf[above].IsExpanded = true;
            }
        }
        else if (openBeforeSearch is { } open)
        {
            openBeforeSearch = null;
            foreach (PageRow row in rowOf.Values)
            {
                row.IsExpanded = open.Contains(row.Page);
            }
        }
        // The rows kept stay the same rows, so a page still listed stays chosen, the Keymap page's top, Find Shortcut with it, kept.
        ListRows();
        nothing.IsVisible = kept.Length == 0;
        // A search lands on the first page a setting's row is kept on; the keymap's actions rank after.
        Page = was is not null && kept.Contains(was) && (!searching || Pages.Contains(was)) ? was
            : searching ? Pages.FirstOrDefault(p => p == KeymapPage ? keymapsOwn : options.Any(o => o.Page == p && o.Kept && o.Action is null)) ?? Pages.FirstOrDefault()
            : was ?? EveryPage[0];
        ShowPage();
    }

    private void ShowPage()
    {
        body.Children.Clear();
        heading.Text = Page ?? string.Empty;
        pageTop.Child = Page == KeymapPage ? keymapHeader : null;
        SaySearch();
        Option[] keeps = [.. options.Where(o => o.Page == Page && o.Kept)];
        foreach (Option option in keeps.Where(o => o.Action is null))
        {
            if (option.Row is { } row)
            {
                body.Children.Add(row);
            }
        }
        if (ListActions([.. keeps.Select(o => o.Action).OfType<string>()]))
        {
            body.Children.Add(keymapTable);
        }
        // A page of its own rows says first what it is for, as the page above it says under its link.
        if (!searching && body.Children.Count > 0 && Page is { } own && AboutOf(own) is { } about)
        {
            body.Children.Insert(0, MutedText.Wrapped(about));
        }
        // A page with nothing of its own to show (a group of pages) lists the pages under it.
        if (Page is { } page && !options.Any(o => o.Page == page) && page != KeymapPage)
        {
            foreach (string under in Tree.Where(t => t.Parent == page && kept.Contains(t.Page)).Select(t => t.Page))
            {
                body.Children.Add(PageLink(under));
            }
        }
        FollowDefaults();
    }

    /// <summary>A page under the one shown, as that one lists it: its name, going to it, and what it is for, or, while a
    /// search narrows the pages, the first of what the search kept of it.</summary>
    private Control PageLink(string page)
    {
        Button go = new() { Content = page, Tag = page, Classes = { StyleClasses.Link }, HorizontalAlignment = HorizontalAlignment.Left };
        go.Click += (_, _) => Page = page;
        string? about = searching ? null : AboutOf(page);
        string[] holds = about is not null ? [about]
            : [.. options.Where(o => o.Kept && PathOf(o.Page).Contains(page)).Select(o => o.Label).Distinct().Take(4)];
        TextBlock said = new() { Text = holds.Length == 0 ? null : string.Join(", ", holds), TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
        return new StackPanel { Spacing = Gaps.Tight, Children = { go, said } };
    }

    /// <summary>A page's row in the tree: its chevron where pages sit under it, and its name, indented by its level, ending in
    /// an ellipsis where the column is too narrow for it.</summary>
    private Control PageRowView()
    {
        RowExpander chevron = RowExpander.Of<PageRow>(Toggle);
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Children = { chevron, name } };
        return row.Showing<PageRow>(page =>
        {
            row.Margin = new Thickness(page.Depth * Gaps.Indent, 0, 0, 0);
            chevron.Expands = page.Expands;
            chevron.IsOpen = page.IsExpanded;
            name.Text = page.Page;
            ToolTip.SetTip(name, page.Page);
        });
    }

    /// <summary>A page's row in the tree.</summary>
    public sealed class PageRow(string page, int depth) : Observable, ITreeRow
    {
        private bool isExpanded;
        private bool expands;

        public string Page { get; } = page;

        public int Depth { get; } = depth;

        /// <summary>Whether pages are listed under it: any at all, or, while a search keeps some, any it keeps.</summary>
        public bool Expands
        {
            get => expands;
            set => Set(ref expands, value);
        }

        public bool IsExpanded
        {
            get => isExpanded;
            set => Set(ref isExpanded, value);
        }
    }

    private void AddOptions()
    {
        AddThemes();
        Add(Declared.WindowFontFamily);
        Add(Declared.DisplayScale);
        Add(Declared.MainMenuBar);
        Add(Declared.EditorTabs);
        Add(Declared.ToolWindowLook);
        Add(Declared.WideLayout);
        Add(Declared.ClosedToolWindows);
        Add(Declared.FindResults);
        Add(Declared.AlwaysSelectOpenedFile);
        Add(Declared.PlainFolderIcons);
        Add(Declared.FilledFolderIcons);

        Add(Declared.EditorFontFamily);
        Add(Declared.EditorFontSize);
        Add(Declared.EditorLineSpacing);
        Add(Declared.CaretWidth);
        Add(Declared.Ligatures);
        Add(Declared.LineNumbers);
        Add(Declared.ShowNavigationBar);
        Add(Declared.RainbowBraces);
        Add(Declared.IndentGuides);
        Add(Declared.ShowRuler);
        Add(Declared.RulerColumn);
        Add(Declared.StickyLines);
        Add(Declared.StickyLineCount);
        Add(Declared.ShowCodeMap);
        Add(Declared.CodeMapWidth);
        Add(Declared.CloseTags);
        Add(Declared.TabStepsOverClosers);
        Add(Declared.IndentPasted);
        Add(Declared.ParameterInfoOnTyping);
        Add(Declared.ParameterHints);
        Add(Declared.TypeHints);
        Add(Declared.ShowUsageCounts);
        Add(Declared.MarkFixes);
        Add(Declared.DiagnosticsDelay);
        Add(Declared.ProblemsHeldUntil);
        Add(Declared.EditedLineDiagnosticsDelay);
        Add(Declared.ProblemsHeldIn);
        Add(Declared.ProblemsHeldPart);
        Add(Declared.ProblemsAtLineEnd);
        Add(Declared.ProblemsAtLineEndOpacity);
        TextBox masks = new() { Text = Working.SoftWrapFiles, PlaceholderText = "No files" };
        // Greyed while the check is off, it says so in its tip.
        ToolTip.SetShowOnDisabled(masks, true);
        void Masks(bool on)
        {
            masks.IsEnabled = on;
            ToolTip.SetTip(masks, on ? "Use * and ? as wildcards and ; to separate patterns" : "Check Soft-wrap these files to wrap the files these patterns match");
        }
        Masks(Working.SoftWrap);
        masks.TextChanged += (_, _) => Change(s => s with { SoftWrapFiles = masks.Text ?? string.Empty });
        CheckBox wrapFiles = Check(Working.SoftWrap, v =>
        {
            Change(s => s with { SoftWrap = v });
            Masks(v);
        });
        DockPanel.SetDock(wrapFiles, Dock.Left);
        Add(EditorPage, "Soft-wrap these files", new DockPanel { HorizontalSpacing = 8, MaxWidth = OptionRow.EditorWidth, Children = { wrapFiles, masks } },
            "soft wrap wrapping long lines width markdown text files masks",
            "A file whose name matches opens with its lines wrapped at the editor's width; View | Active Editor | Soft-Wrap turns it on or off for one.",
            restores: [nameof(AppSettings.SoftWrap), nameof(AppSettings.SoftWrapFiles)], again: () =>
            {
                masks.Text = Working.SoftWrapFiles;
                wrapFiles.IsChecked = Working.SoftWrap;
            });
        Add(Declared.SoftWrapIndent);
        Add(Declared.ReformatOnSave);
        Add(Declared.SaveOnDeactivation);
        AddSaveWhenIdle();
        Add(Declared.EnsureFinalLineBreak);
        Add(Declared.JavaFormatter);
        Add(Declared.JavaFormatterFile);
        Add(Declared.JavaFormatterProfile);
        Add(Declared.StepFilters);
        Add(Declared.StopOnConditionError);
        Add(Declared.WarnMethodBreakpointsCanBeSlow);
        Add(Declared.ShowPassedTests);
        Add(Declared.ShowIgnoredTests);
        Add(Declared.ShowWhitespaces);
        Add(Declared.WheelLines);
        Add(Declared.WheelZoom);
        Add(Declared.MarkdownFontSize);
        Add(Declared.MiddleClick);

        Add(Declared.FoldComments);
        Add(Declared.FoldXmlTags);

        Add(Declared.ConsoleFontSize);
        Add(Declared.ContainerEngine);
        Add(Declared.BuildKitChecks);

        Add(Declared.TerminalFontSize);
        Add(Declared.TerminalFontFamily);
        Add(Declared.TerminalCursorStyle);
        Add(Declared.TerminalCursorBlinking);
        Add(Declared.TerminalCopyOnSelection);
        Add(Declared.TerminalShell);

        Add(Declared.OpenDiffsIn);
        Add(Declared.DiffHighlighting);
        Add(Declared.DiffSoftWrap);
        Add(Declared.ShowChangedLines);
        Add(Declared.ChangesAtCheckout);

        Add(Declared.TraceProtocols);
        Add(Declared.LogEveryProgram);

        Add(Declared.FollowSystemContrast);
        Add(Declared.StatePalette);
        Add(Declared.SoundCues);
        Add(Declared.SoundOnErrorLine);
        Add(Declared.SoundOnWarningLine);
        Add(Declared.SoundOnBreakpointLine);
        Add(Declared.SoundOnFoldedLine);
        Add(Declared.SoundOnChangedLine);
        Add(Declared.SoundOnBuildEnd);
        Add(Declared.SoundOnTestsEnd);
        Add(Declared.SoundOnDebuggerStop);
        Add(Declared.SoundOnTerminalFailure);
        Add(Declared.SoundOnSaveRefused);

        Add(Declared.ReopenProjectsOnStartup);
        Add(Declared.OpenProjectIn);
        Add(Declared.ConfirmBeforeClosing);
        Add(Declared.CheckForUpdates);

        AddTrust();

        AddJavaLanguageServer(javaServer);

        AddAgents(agents);

        AddLiveTemplates();
        AddPostfixTemplates();
        AddKeymap();
    }

    /// <summary>A declared setting's own row, on its page, its editor made from the declaration.</summary>
    private void Add(Setting setting) => Add(setting, () => setting.Editor(Working, Change));

    /// <summary>A declared setting's own row, its editor made once by the dialog round what only the dialog knows, which
    /// shows the setting again through <paramref name="again"/>.</summary>
    private void Add(Setting setting, Control editor, Action again) => Add(setting, () => editor, again);

    /// <summary>A declared setting's own row, its editor made again where Restore Defaults puts the setting back, unless it
    /// shows it <paramref name="again"/> in place.</summary>
    private void Add(Setting setting, Func<Control> editor, Action? again = null)
    {
        SettingRow row = setting.Row ?? throw new ArgumentException("A setting with no row of its own goes in a row the dialog builds", nameof(setting));
        options.Add(new Option(row.Page, row.Label, () =>
        {
            Control made = editor();
            if (row.When is { } when)
            {
                // Greyed, saying why, while the setting it follows leaves it no effect.
                ToolTip.SetShowOnDisabled(made, true);
                dependents.RemoveAll(d => d.Label == row.Label && d.When == when);
                dependents.Add((row.Label, made, when));
                Follow(made, when);
            }
            return Row(row.Label, made, row.NoteShown);
        }, $"{row.Page} {row.Label} {row.Words}") { Members = [[setting.Member]], Again = again });
    }

    /// <summary>The rows another setting greys, each with what it takes effect under.</summary>
    private readonly List<(string Label, Control Editor, SettingWhen When)> dependents = [];

    private void Follow(Control editor, SettingWhen when)
    {
        bool holds = when.Holds(Working);
        editor.IsEnabled = holds;
        ToolTip.SetTip(editor, holds ? null : when.Why);
    }

    /// <summary>Why a row is greyed as the settings stand; null where it takes effect, or is no row another greys.</summary>
    public string? WhyGreyed(string label) =>
        dependents.FirstOrDefault(d => d.Label == label) is { Editor: { } editor, When: { } when } && !when.Holds(Working) && !editor.IsEnabled ? when.Why : null;

    /// <summary>A page that is one control of its own (the live templates' list and editor), the whole of its width, found
    /// by a search for any of its words, and made again where Restore Defaults puts back the settings it edits.</summary>
    private void AddPage(string page, Func<Control> content, string keywords, params string[] restores) =>
        options.Add(new Option(page, page, content, $"{page} {keywords}") { Members = [.. restores.Select(p => (string[])[MemberOf(p)])] });

    /// <summary>A setting's member in settings.json, by its property.</summary>
    private static string MemberOf(string property) => State.StateFile.Options.PropertyNamingPolicy!.ConvertName(property);

    /// <summary>An option's row: its label, what edits it, and a note under the editor when it needs saying what it
    /// does. Restore Defaults puts back the settings named in <paramref name="restores"/>, which the editor shows
    /// <paramref name="again"/> in place; a row naming none is left as it is.</summary>
    private void Add(string page, string label, Control editor, string keywords, string? note = null, IReadOnlyList<string>? restores = null, Action? again = null)
    {
        Control row = Row(label, editor, note);
        options.Add(new Option(page, label, () => row, $"{page} {label} {keywords}")
        {
            Members = [.. (restores ?? []).Select(p => (string[])[MemberOf(p)])], Again = again,
        });
    }

    private static OptionRow Row(string label, Control editor, string? note)
    {
        // Beside an editor of several lines the label stands level with its first line.
        double firstLine = editor switch
        {
            TextBox { AcceptsReturn: true } => 5,
            StackPanel { Orientation: Orientation.Vertical, Children: [TextBox, ..] } => 5,
            StackPanel { Orientation: Orientation.Vertical, Children: [RadioButton or Border { Classes: [StyleClasses.Framed] }, ..] } => 6,
            _ => -1,
        };
        TextBlock name = new()
        {
            Text = label,
            Padding = new Thickness(0, 0, Gaps.Group, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        FormRows.Label(editor, name);
        TextBlock? said = note is null ? null : new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left, Classes = { StyleClasses.Muted } };
        return new OptionRow(name, editor, said, firstLine, null);
    }

    /// <summary>Whether files save once the person is idle, and after how many seconds idle, the seconds greyed
    /// (saying why) while it is off, as upstream's row joins them.</summary>
    private void AddSaveWhenIdle()
    {
        NumericUpDown seconds = Declared.IdleSeconds.Box(Working, Change);
        ToolTip.SetShowOnDisabled(seconds, true);
        void Idle(bool on)
        {
            seconds.IsEnabled = on;
            ToolTip.SetTip(seconds, on ? null : "Save when idle is off");
        }
        Idle(Working.SaveWhenIdle);
        CheckBox idle = Check(Working.SaveWhenIdle, v =>
        {
            Change(s => s with { SaveWhenIdle = v });
            Idle(v);
        });
        Add(SavingPage, "Save when idle for",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { idle, NumberSetting.WithUnit(seconds, "seconds") } },
            "autosave automatic save files idle inactive seconds deactivation",
            "Every changed file is saved once no key or click has come for that long. A file changed on disk meanwhile, a "
            + "read-only file and a file in a folder that is not trusted are left unsaved.",
            restores: [nameof(AppSettings.SaveWhenIdle), nameof(AppSettings.IdleSeconds)], again: () =>
            {
                seconds.Value = Working.IdleSeconds;
                idle.IsChecked = Working.SaveWhenIdle;
            });
    }

    /// <summary>An action of the Keymap page's list, found by a search from its title and words as an option is.</summary>
    private Option AddListed(string label, string keywords, string action)
    {
        Option option = new(KeymapPage, label, null, $"{KeymapPage} {label} {keywords}", action);
        options.Add(option);
        return option;
    }

    private static CheckBox Check(bool value, Action<bool> changed)
    {
        CheckBox box = new() { IsChecked = value };
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    private sealed class Option(string page, string label, Func<Control>? make, string words, string? action = null)
    {
        public string Page { get; } = page;

        public string Label { get; } = label;

        public Control? Row { get; private set; } = make?.Invoke();

        /// <summary>The settings.json members its row changes, each by its path, which its page's Restore Defaults puts back;
        /// none for a row of no setting, or of one that is no preference (the folders agents join unasked).</summary>
        public IReadOnlyList<IReadOnlyList<string>> Members { get; init; } = [];

        /// <summary>How a row made once (an editor the dialog keeps) shows the settings again; null for one made again.</summary>
        public Action? Again { get; init; }

        /// <summary>Its row showing the settings as they now stand: in place where it is made once, else made again.</summary>
        public void ShowAgain()
        {
            if (Again is { } again)
            {
                again();
            }
            else
            {
                Row = make?.Invoke();
            }
        }

        public string Words { get; set; } = words;

        public string? Action { get; } = action;

        public bool Kept { get; set; } = true;
    }
}
