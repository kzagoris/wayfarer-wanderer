using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>
/// Project Structure, as IntelliJ lays it out: a page list in two groups (Project Settings, Platform Settings), each page
/// with its problem count beside it; the project (its JDK, language level and, for an IntelliJ project, its output folder);
/// the modules, a list beside the chosen module's JDK and its Sources, Paths and Dependencies (editable for an IntelliJ
/// project, read-only with where each value came from for Maven or Gradle); the project libraries (IntelliJ projects); the
/// linked builds, where what is done is done at once and is no change of the project's; the JDKs, a list beside the chosen JDK's details and actions; and the problems, each with its fix. What it changes is written
/// at once; <see cref="Changed"/> says the folder needs importing again when it closes.
/// </summary>
public sealed partial class ProjectStructureDialog : IdeWindow
{
    public const string ProjectPage = "Project";
    public const string ModulesPage = "Modules";
    public const string LibrariesPage = "Libraries";
    public const string LinkedBuildsPage = "Linked Builds";
    public const string JdksPage = "JDKs";
    public const string ProblemsPage = "Problems";

    private readonly string root;
    private readonly WorkspaceSnapshot? snapshot;
    private readonly ListBox pages = new() { Classes = { StyleClasses.Tree, StyleClasses.Pages }, [Avalonia.Automation.AutomationProperties.NameProperty] = "Pages" };
    private readonly List<PageRow> pageRows = [];
    private readonly TextBlock heading = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Wide) };
    private readonly ContentControl pageHost = new();
    private readonly StackPanel body = new() { Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Group) };
    private readonly ScrollViewer bodyScroll = new();
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, Gaps.Normal, Gaps.Group, Gaps.Normal) };
    private string? selectedModule;

    /// <summary>Which module it is, as two may have one id.</summary>
    private JvmModuleKey? selectedKey;
    private string? selectedJdk;

    /// <summary>The dialog at <paramref name="page"/>, its Modules page showing <paramref name="module"/> (by id, and by
    /// <paramref name="key"/> where it is known) first.</summary>
    public ProjectStructureDialog(string root, WorkspaceSnapshot? snapshot, string? page = null, string? module = null, JvmModuleKey? key = null)
        : this(root, snapshot, null, page, module, key)
    {
    }

    /// <summary>The same with the Linked Builds page, which shows <paramref name="links"/> as they are while it is open.</summary>
    internal ProjectStructureDialog(string root, WorkspaceSnapshot? snapshot, LinkedBuildsState? links, string? page = null, string? module = null, JvmModuleKey? key = null)
    {
        this.links = links;
        this.root = Path.GetFullPath(root);
        this.snapshot = snapshot;
        (selectedModule, selectedKey) = (module, key);
        Title = "Project Structure";
        Width = 980;
        Height = 660;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormRows.Scope(this);
        problem.Bind(TextBlock.ForegroundProperty, problem.GetResourceObservable(TokenKeys.Error));
        // IntelliJ's two groups: what the project holds, and what this machine gives every project.
        pageRows.Add(new PageRow("Project Settings", heading: true));
        pageRows.Add(new PageRow(ProjectPage));
        pageRows.Add(new PageRow(ModulesPage));
        if (IsIdea)
        {
            pageRows.Add(new PageRow(LibrariesPage));
        }
        if (links is not null)
        {
            pageRows.Add(new PageRow(LinkedBuildsPage));
        }
        pageRows.Add(new PageRow("Platform Settings", heading: true));
        pageRows.Add(new PageRow(JdksPage));
        pageRows.Add(new PageRow(ProblemsPage));
        ReusedRows.Use(pages, PageItem);
        ListRow.Headings(pages, item => item is PageRow { Heading: true });
        pages.ItemsSource = pageRows;
        pages.SelectionChanged += (_, _) =>
        {
            if (pages.SelectedItem is PageRow { Heading: false })
            {
                ShowPage();
            }
        };
        Border left = new() { Width = 180, BorderThickness = Hairlines.After, Child = pages };
        left.Bind(Border.BorderBrushProperty, left.GetResourceObservable(TokenKeys.Divider));
        DockPanel right = new() { Margin = new Thickness(Gaps.Page, Gaps.Group, 0, 0) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(problem, Dock.Bottom);
        right.Children.Add(heading);
        right.Children.Add(problem);
        right.Children.Add(pageHost);
        DockPanel.SetDock(left, Dock.Left);
        Button close = DialogFooter.Default("Close");
        close.Click += (_, _) => Close(Changed);
        Content = DialogFooter.Page(new DockPanel { Children = { left, right } }, DialogFooter.Bar(DialogFooter.Listed(close)));
        Page = page is not null && Pages.Contains(page) ? page : ProjectPage;
        FirstKeys = pages;
    }

    /// <summary>Asked just before the project's files are written, with those an edit may write: why none is; null, or not given, where they may be.</summary>
    internal Func<IEnumerable<string>, string?>? WhyNotEdit { get; init; }

    /// <summary>The last look before a write of the project's files.</summary>
    /// <exception cref="InvalidDataException">They are not to be edited, and why.</exception>
    private void Look()
    {
        if (WhyNotEdit?.Invoke(snapshot is null ? [] : JvmProjectStructure.IdeaFiles(snapshot)) is { } whyNot) throw new InvalidDataException(whyNot);
    }

    /// <summary>The folder of the build it is of.</summary>
    public string Root => root;

    /// <summary>Whether something the import reads changed: the folder is imported again when the dialog closes.</summary>
    public bool Changed { get; private set; }

    /// <summary>Asks the person for a line of text (a name, coordinates, a path variable's value); a test sets another.</summary>
    public Func<string, string, string, Task<string?>> Ask { get; set; } = null!;

    /// <summary>Asks the person to agree before a removal; a test sets another.</summary>
    public Func<string, string, Control?, Task<bool>> Confirm { get; set; } = null!;

    /// <summary>Asks the person to tick some of a list (the modules a new library goes to, the libraries a module takes),
    /// all ticked at first or none; null on Cancel. A test sets another.</summary>
    public Func<string, string, IReadOnlyList<string>, bool, Task<IReadOnlyList<string>?>> Choose { get; set; } = null!;

    /// <summary>Add Library from Maven, told where Add puts the library; null on Cancel. A test sets another.</summary>
    public Func<string, Task<MavenChoice?>> AskMaven { get; set; } = null!;

    /// <summary>Add Library from Disk; null on Cancel. A test sets another.</summary>
    public Func<Task<DiskLibrary?>> AskDiskLibrary { get; set; } = null!;

    /// <summary>Opens a file in the window (a build file); none when the dialog stands alone.</summary>
    public Action<string>? OpenFile { get; set; }

    public bool IsIdea => snapshot?.BuildSystem == JvmBuildSystem.Idea || (snapshot is null && Directory.Exists(Path.Combine(root, ".idea")));

    /// <summary>The pages in the order the list shows them, its group headings left out.</summary>
    public IReadOnlyList<string> Pages => [.. pageRows.Where(r => !r.Heading).Select(r => r.Name)];

    /// <summary>The module the Modules page shows, by id.</summary>
    public string? SelectedModule => selectedModule;

    public string? Page
    {
        get => pages.SelectedItem is PageRow { Heading: false } row ? row.Name : null;
        set => pages.SelectedItem = pageRows.FirstOrDefault(r => !r.Heading && r.Name == value);
    }

    /// <summary>The problem count beside a page in the list (Modules: the modules with a problem; JDKs: the missing ones;
    /// Problems: every problem), zero where it shows none.</summary>
    public int ProblemCount(string page) => pageRows.FirstOrDefault(r => !r.Heading && r.Name == page)?.Problems ?? 0;

    /// <summary>The words the page shows now, for tests and the IDE's log.</summary>
    public IReadOnlyList<string> Shown => pageHost.Content is Control shown ? [.. Texts(shown)] : [];

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Ask ??= (title, label, value) => new AskDialog(title, label, value).ShowDialog<string?>(this);
        Confirm ??= (title, text, detail) => new ConfirmDialog(title, text, "Remove", detail: detail).ShowDialog<bool>(this);
        Choose ??= (title, text, items, ticked) => new ChooseDialog(title, text, items, ticked).ShowDialog<IReadOnlyList<string>?>(this);
        AskMaven ??= where => new MavenLibraryDialog(new MavenCentral(JdkDownloads.Http), where).ShowDialog<MavenChoice?>(this);
        AskDiskLibrary ??= () => new DiskLibraryDialog(root).ShowDialog<DiskLibrary?>(this);
        ConfirmUnlink ??= row => UnlinkQuestion(row).ShowDialog<bool>(this);
        ConfirmTrust ??= row => TrustQuestion(row).ShowDialog<bool>(this);
        if (links is not null)
        {
            AskLink ??= changed => new LinkBuildDialog(links.Root, links.LookAsync, changed).ShowDialog<LinkCandidate?>(this);
        }
    }

    private void ShowPage()
    {
        problem.IsVisible = false;
        heading.Text = Page;
        body.Children.Clear();
        bodyScroll.Content = body;
        pageHost.Content = bodyScroll;
        switch (Page)
        {
            case ProjectPage:
                ShowProject();
                break;
            case ModulesPage:
                ShowModules();
                break;
            case LibrariesPage:
                ShowLibraries();
                break;
            case LinkedBuildsPage:
                ShowLinkedBuilds();
                break;
            case JdksPage:
                ShowJdks();
                break;
            case ProblemsPage:
                ShowProblems();
                break;
        }
        CountProblems();
    }

    /// <summary>Puts each page's problem count beside it in the list, as things stand now.</summary>
    private void CountProblems()
    {
        foreach (PageRow row in pageRows.Where(r => !r.Heading))
        {
            row.Problems = row.Name switch
            {
                ModulesPage => (snapshot?.Modules ?? []).Count(m => JvmProjectStructure.ModuleProblems(m, snapshot).Count > 0),
                JdksPage => JdkEnvironment.Current.Registry.MissingKept().Count,
                ProblemsPage => Problems().Count,
                _ => 0,
            };
        }
    }

    /// <summary>A row of the page list: a group's heading, or a page with its problem count.</summary>
    private sealed class PageRow(string name, bool heading = false) : Observable
    {
        private int problems;

        public string Name => name;

        public bool Heading => heading;

        public int Problems
        {
            get => problems;
            set => Set(ref problems, value);
        }
    }

    private static Control PageItem()
    {
        TextBlock group = ListRow.Heading();
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Border count = ProblemTag(null);
        count.Margin = new Thickness(Gaps.Normal, 0, Gaps.Tight, 0);
        DockPanel.SetDock(count, Dock.Right);
        DockPanel item = new() { Children = { count, name } };
        Panel shown = new() { Children = { group, item } };
        return shown.Showing<PageRow>(row =>
        {
            group.IsVisible = row.Heading;
            item.IsVisible = !row.Heading;
            group.Text = row.Name;
            name.Text = row.Name;
            count.IsVisible = row.Problems > 0;
            Tags.WordsOf(count).Text = row.Problems.ToString(CultureInfo.InvariantCulture);
            ToolTip.SetTip(count, row.Problems == 1 ? "1 problem" : $"{row.Problems} problems");
        });
    }

    /// <summary>The tag that marks something wrong (a count, missing): the badge's words on the error colour.</summary>
    internal static Border ProblemTag(string? words) => Tags.Of(words, TokenKeys.BadgeText, TokenKeys.Editor_Error);

    /// <summary>A tag of plain fact beside a name (a version, the project's JDK): its words on the hover tint.</summary>
    internal static Border FactTag(string words) => Tags.Of(words, TokenKeys.Text, TokenKeys.Hover);

    // ---- Project ----

    private void ShowProject()
    {
        body.Children.Add(FormRows.Of("Name", new TextBlock { Text = Path.GetFileName(root), VerticalAlignment = VerticalAlignment.Center }));
        body.Children.Add(FormRows.Of("Build", new TextBlock { Text = BuildName(), VerticalAlignment = VerticalAlignment.Center }));
        List<Jdk> jdks = [.. JdkEnvironment.Current.Registry.All()];
        ComboBox jdk = new() { MinWidth = 280, ItemsSource = jdks.Select(j => j.Name).ToList(), SelectedItem = ProjectJdkName(), [Avalonia.Automation.AutomationProperties.NameProperty] = "Project JDK" };
        jdk.SelectionChanged += (_, _) =>
        {
            if (jdk.SelectedItem is string name && name != ProjectJdkName())
            {
                Try(() => ChooseProjectJdk(name));
            }
        };
        Button download = new() { Content = "Download JDK…" };
        download.Click += (_, _) => UnawaitedWork.Observe(DownloadJdkAsync(null));
        Button add = new() { Content = "Add JDK from Disk…" };
        add.Click += (_, _) => UnawaitedWork.Observe(AddJdkFromDiskAsync());
        TextBlock version = FormRows.Note(ProjectJdkName() is { } chosen && JdkEnvironment.Current.Registry.Named(chosen) is { } named
            ? $"Java {named.Version} · {JdkRegistry.Distribution(named.Vendor)}"
            : ProjectJdkName() is { } absent ? $"{absent} is not on this machine." : "No JDK chosen.");
        StackPanel jdkField = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { jdk } };
        if (ProjectJdkName() is { } wanted && JdkEnvironment.Current.Registry.Named(wanted) is null)
        {
            jdkField.Children.Add(ProblemTag("missing"));
        }
        jdkField.Children.Add(download);
        jdkField.Children.Add(add);
        body.Children.Add(FormRows.Of("JDK", jdkField, [version]));
        int? level = JvmProjectStructure.LanguageLevel(root, snapshot);
        if (IsIdea)
        {
            int newest = Math.Max(level ?? 8, jdks.Select(j => j.Feature).DefaultIfEmpty(8).Max());
            List<string> levels = [.. Enumerable.Range(8, newest - 7).Reverse().Select(n => n.ToString(CultureInfo.InvariantCulture))];
            ComboBox levelBox = new() { ItemsSource = levels, SelectedItem = level?.ToString(CultureInfo.InvariantCulture), MinWidth = 120, [Avalonia.Automation.AutomationProperties.NameProperty] = "Language level" };
            levelBox.SelectionChanged += (_, _) =>
            {
                if (levelBox.SelectedItem is string chosen && int.TryParse(chosen, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value != level && ProjectJdkName() is { } name)
                {
                    Try(() => SetLanguageLevel(name, value));
                }
            };
            body.Children.Add(FormRows.Of("Language level", new StackPanel { Children = { levelBox } }, [FormRows.Note(level is null && JvmProjectStructure.MixedLevels(snapshot) is { } mixed ? $"{mixed}. One chosen here is every module's that names none."
                : "The Java version the compiler and editor hold the sources to; at most the JDK's own.")]));
            string currentOutput = JvmProjectStructure.OutputRoot(root, snapshot) ?? Path.Combine(root, "out");
            TextBox output = new() { Text = currentOutput, MinWidth = 360 };
            output.LostFocus += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(output.Text) && !PathNames.Same(Path.GetFullPath(output.Text), currentOutput))
                {
                    Try(() =>
                    {
                        Look();
                        IdeaProjectWriter.SetOutput(root, output.Text);
                        Changed = true;
                    });
                }
            };
            body.Children.Add(FormRows.Of("Compiler output", output, [FormRows.Note("Each module's classes go under it, in production and test folders.")]));
        }
        else
        {
            body.Children.Add(FormRows.Of("Language level", new TextBlock
            {
                Text = level?.ToString(CultureInfo.InvariantCulture) ?? JvmProjectStructure.MixedLevels(snapshot) ?? (snapshot is null ? "Not read yet" : "Unknown"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            }));
            if (snapshot?.BuildSystem == JvmBuildSystem.Maven) ShowMavenProfiles();
            body.Children.Add(DialogFooter.Paragraph("The JDK chosen here is this machine's choice for the project. The project's own requirement (.wayfarer/project.json) and its build's toolchains are left as they are."));
        }
    }

    /// <summary>The profiles the project's POMs declare, ticked where active: one turned on or off here is the project's, for
    /// everyone who opens it.</summary>
    private void ShowMavenProfiles()
    {
        IReadOnlyList<MavenProfile> profiles = MavenProfiles.Of(root, snapshot);
        if (profiles.Count == 0)
        {
            return;
        }
        WrapPanel boxes = new() { Orientation = Orientation.Horizontal };
        foreach (MavenProfile profile in profiles)
        {
            CheckBox box = new() { Content = profile.Id, IsChecked = profile.Active, Margin = new Avalonia.Thickness(0, 0, Gaps.Wide, 0) };
            box.IsCheckedChanged += (_, _) => Try(() => ChooseMavenProfile(profile.Id, box.IsChecked == true));
            boxes.Children.Add(box);
        }
        body.Children.Add(FormRows.Of("Maven profiles", boxes, [FormRows.Note("Import, Build, Test and Run use the profiles ticked here. A change is kept in the project's .wayfarer/project.json.")], top: true));
    }

    /// <summary>Turns a Maven profile on or off for the project.</summary>
    public void ChooseMavenProfile(string id, bool active)
    {
        if (MavenProfiles.Of(root, snapshot).FirstOrDefault(profile => profile.Id == id) is { } profile && profile.Active != active)
        {
            Look();
            MavenProfiles.Choose(root, profile, active);
            Changed = true;
        }
    }

    private string BuildName() => snapshot?.BuildSystem switch
    {
        null => "not imported",
        JvmBuildSystem.Idea => "IntelliJ IDEA project",
        { } build => build.ToString(),
    };

    /// <summary>The project's JDK by name: an IntelliJ project's <c>project-jdk-name</c>; for another, this machine's
    /// choice, else the requirement's name, else the name of the JDK it resolved to.</summary>
    public string? ProjectJdkName() => JvmProjectStructure.ProjectJdkName(root, snapshot);

    /// <summary>Chooses the project's JDK: written into an IntelliJ project's misc.xml, else kept as this machine's
    /// choice for the project.</summary>
    public void ChooseProjectJdk(string name)
    {
        Look();
        JvmProjectStructure.ChooseProjectJdk(root, IsIdea, name);
        Changed = true;
    }

    public void SetLanguageLevel(string jdkName, int level)
    {
        Look();
        JvmProjectStructure.SetLanguageLevel(root, jdkName, level);
        Changed = true;
    }

    // ---- Libraries ----

    private void ShowLibraries()
    {
        IReadOnlyList<IdeaProjectLibrary> libraries = IdeaProjectWriter.Libraries(root);
        Button maven = new() { Content = "Add from Maven…" };
        maven.Click += (_, _) => UnawaitedWork.Observe(AddMavenAsync(null, "COMPILE"));
        Button jars = new() { Content = "Add from Disk…" };
        ToolTip.SetTip(jars, "A library of jars and folders on disk");
        jars.Click += (_, _) => UnawaitedWork.Observe(AddJarsAsync(null, "COMPILE"));
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { maven, jars } });
        ColumnTitles titles = ColumnTitles.Of("*,2*,32", ["Library", "Classes"]);
        StackPanel table = new() { Children = { titles } };
        foreach (IdeaProjectLibrary library in libraries)
        {
            string classes = library.MavenId is { } id ? $"Maven: {id}" : string.Join(", ", library.Classes.Select(JvmProjectStructure.RootName));
            string name = library.Name;
            table.Children.Add(titles.Ruled(Cell(library.Name), Cell(classes, muted: true),
                RemoveButton($"Remove {name}", () => UnawaitedWork.Observe(RemoveLibraryAsync(name)))));
        }
        if (libraries.Count == 0)
        {
            table.Children.Add(MutedText.Wrapped("The project has no libraries. Add one from Maven, or from jars and folders on disk."));
        }
        body.Children.Add(table);
        body.Children.Add(FormRows.Note("A library added here is the project's, and goes to the modules you choose next. Add it to another module later from its Dependencies. A Maven library's jars are downloaded into the local repository when the project is imported."));
    }

    /// <summary>The project's libraries as the Libraries page lists them: each name, and its Maven coordinates or the names
    /// of its jars and folders.</summary>
    public IReadOnlyList<string> LibraryRows() =>
        [.. IdeaProjectWriter.Libraries(root).Select(l => l.MavenId is { } id ? $"{l.Name}    (Maven: {id})" : $"{l.Name}    {string.Join(", ", l.Classes.Select(JvmProjectStructure.RootName))}")];

    private async Task RemoveLibraryAsync(string name)
    {
        if (!await Confirm("Remove Library", $"Remove the library {name} from the project and from every module that uses it?", null))
        {
            return;
        }
        Try(() =>
        {
            Look();
            IdeaProjectWriter.RemoveLibrary(root, name, (snapshot?.Modules ?? []).Select(JvmProjectStructure.ImlOf).Where(File.Exists));
            Changed = true;
            ShowPage();
        });
    }

    // ---- Problems ----

    /// <summary>What stands in the project's way: missing JDKs, absent libraries and module problems, typed so each
    /// carries the fix it needs.</summary>
    public IReadOnlyList<ProjectProblem> Problems() => JvmProjectStructure.Problems(snapshot);

    private void ShowProblems()
    {
        IReadOnlyList<ProjectProblem> problems = Problems();
        if (problems.Count == 0)
        {
            body.Children.Add(DialogFooter.Paragraph("No problems: every module has its JDK and libraries."));
            return;
        }
        foreach (ProjectProblem said in problems)
        {
            Border tag = ProblemTag("Problem");
            tag.VerticalAlignment = VerticalAlignment.Top;
            TextBlock words = new() { Text = JvmProjectStructure.Describe(said), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { tag, new Border { MaxWidth = 520, Child = words } } };
            if (said is { Kind: ProjectProblemKind.PathVariable, PathVariable: { } variable })
            {
                Button set = new() { Content = "Set Path Variable…" };
                set.Click += (_, _) => UnawaitedWork.Observe(SetPathVariableAsync(variable));
                row.Children.Add(set);
            }
            else if (said.Kind == ProjectProblemKind.MissingJdk)
            {
                Button download = new() { Content = "Download JDK…" };
                download.Click += (_, _) => UnawaitedWork.Observe(DownloadJdkAsync(said.Requirement));
                row.Children.Add(download);
            }
            body.Children.Add(row);
        }
    }

    public void SetPathVariable(string name, string value)
    {
        IdeaPlatform.Current.SetPathVariable(name, value);
        Changed = true;
        ShowPage();
    }

    private async Task SetPathVariableAsync(string name)
    {
        if (await Ask("Set Path Variable", $"{name}:", IdeaPlatform.Current.PathVariables().GetValueOrDefault(name) ?? string.Empty) is { Length: > 0 } value)
        {
            Try(() => SetPathVariable(name, value));
        }
    }

    // ---- helpers ----

    private void Try(Action change)
    {
        try
        {
            change();
            problem.IsVisible = false;
        }
        catch (Exception refused) when (refused is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problem.Text = refused.Message;
            problem.IsVisible = true;
        }
    }

    private string Relative(string path) => PathNames.Within(path, root) ? Path.GetRelativePath(root, path).Replace('\\', '/') : path;

    /// <summary>A table cell's words, in line with its column's title, cut short where the column is narrow.</summary>
    private static TextBlock Cell(string text, bool muted = false)
    {
        TextBlock cell = new()
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gaps.Normal, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (muted)
        {
            cell.Classes.Add(StyleClasses.Muted);
        }
        ToolTip.SetTip(cell, text);
        return cell;
    }

    /// <summary>A row's own remove button, at its end.</summary>
    private static Button RemoveButton(string tip, Action remove)
    {
        Button button = ToolButtons.Small(IconKeys.Close, tip, remove);
        button.Focusable = true;
        button.HorizontalAlignment = HorizontalAlignment.Center;
        return button;
    }

    private static IEnumerable<string> Texts(Control control) => control switch
    {
        TextBlock { Text: { } text } => [text],
        Button { Content: string content } => [content],
        ComboBox { SelectedItem: string selected } => [selected],
        ListBox { ItemsSource: IEnumerable<string> items } => items,
        ItemsControl { ItemsSource: IEnumerable<Control> items } => items.SelectMany(Texts),
        TextBox { Text: { } text } => [text],
        Panel panel => panel.Children.SelectMany(Texts),
        ContentControl { Content: Control child } => Texts(child),
        Decorator { Child: { } child } => Texts(child),
        _ => [],
    };
}

/// <summary>Asks the person to tick items of a list (IntelliJ's Choose Modules and Choose Libraries), closing with those
/// ticked in the list's order, or null on Cancel.</summary>
public sealed class ChooseDialog : IdeWindow
{
    public ChooseDialog(string title, string text, IReadOnlyList<string> items, bool ticked)
    {
        Title = title;
        Width = 480;
        List<CheckBox> boxes = [.. items.Select(item => new CheckBox { Content = item, IsChecked = ticked })];
        StackPanel rows = new() { Spacing = 4 };
        rows.Children.AddRange(boxes);
        ScrollViewer list = new() { MaxHeight = 280, Content = rows };
        Button ok = DialogFooter.Default();
        ok.Click += (_, _) => Close((IReadOnlyList<string>)[.. boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content!)]);
        DialogFooter.Question(this, title, [DialogFooter.Paragraph(text), list], DialogFooter.Of(ok, DialogFooter.Cancel(() => Close(null))));
        FirstKeys = boxes.FirstOrDefault();
    }
}

/// <summary>Asks for one line of text, closing with it, or null.</summary>
public sealed class AskDialog : IdeWindow
{
    public AskDialog(string title, string label, string value)
    {
        Title = title;
        Width = 480;
        TextBox box = new() { Text = value };
        Button ok = DialogFooter.Default();
        ok.Click += (_, _) => Close(box.Text?.Trim());
        DialogFooter.Question(this, title, [FormRows.Of(label, box)], DialogFooter.Of(ok, DialogFooter.Cancel(() => Close(null))));
        FirstKeys = box;
    }
}
