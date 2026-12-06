using System.Globalization;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Modules page: the modules in a list, each with its problem count, beside the chosen module's JDK and
/// language level over its Sources, Paths and Dependencies tabs. An IntelliJ module's folders are marked, its JDK chosen
/// and its dependencies added, scoped and removed here; a Maven or Gradle module's are shown with where they came from.</summary>
public sealed partial class ProjectStructureDialog
{
    public const string SourcesTab = "Sources";
    public const string PathsTab = "Paths";
    public const string DependenciesTab = "Dependencies";

    private string moduleTab = SourcesTab;

    /// <summary>The module whose JDK box is open after Use Another JDK…, before a JDK of its own is chosen.</summary>
    private string? choosingJdkFor;

    /// <summary>The folders open in the Sources tab's tree, and the one chosen there.</summary>
    private readonly HashSet<string> openFolders = new(PathNames.Comparer);
    private string? chosenFolder;
    private string? foldersOpenedFor;

    /// <summary>The tab the Modules page shows for its module; Sources at first, as IntelliJ opens it.</summary>
    public string ModuleTab
    {
        get => moduleTab;
        set
        {
            moduleTab = value;
            if (Page == ModulesPage)
            {
                ShowPage();
            }
        }
    }

    private void ShowModules()
    {
        if (snapshot is null || snapshot.Modules.Count == 0)
        {
            body.Children.Add(DialogFooter.Paragraph("The project has not been imported yet. Its modules show here once it is."));
            return;
        }
        ListBox modules = new() { Classes = { StyleClasses.Tree }, [Avalonia.Automation.AutomationProperties.NameProperty] = "Modules" };
        ReusedRows.Use(modules, ModuleItem);
        modules.ItemsSource = snapshot.Modules.ToList();
        ContentControl detail = new();
        modules.SelectionChanged += (_, _) =>
        {
            if (modules.SelectedItem is JvmModule chosen)
            {
                selectedModule = chosen.Id;
                problem.IsVisible = false;
                detail.Content = ModuleDetail(chosen);
            }
        };
        Border list = new() { BorderThickness = Hairlines.After, Child = modules, Margin = new Thickness(0, 0, Gaps.Page, 0) };
        list.Bind(Border.BorderBrushProperty, list.GetResourceObservable(TokenKeys.Divider));
        Grid page = new() { ColumnDefinitions = new ColumnDefinitions("190,*"), Children = { list, detail } };
        Grid.SetColumn(detail, 1);
        pageHost.Content = page;
        modules.SelectedItem = snapshot.Module(selectedModule ?? string.Empty) ?? snapshot.Modules[0];
    }

    /// <summary>A module's row: its name, and its problem count at the end.</summary>
    private static Control ModuleItem()
    {
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Border count = ProblemTag(null);
        count.Margin = new Thickness(Gaps.Normal, 0, Gaps.Tight, 0);
        DockPanel.SetDock(count, Dock.Right);
        DockPanel row = new() { Children = { count, name } };
        return row.Showing<JvmModule>(module =>
        {
            name.Text = module.Name;
            IReadOnlyList<string> problems = ModuleProblems(module);
            count.IsVisible = problems.Count > 0;
            Tags.WordsOf(count).Text = problems.Count.ToString(CultureInfo.InvariantCulture);
            ToolTip.SetTip(count, string.Join("\n", problems));
        });
    }

    /// <summary>What stands in a module's way: its JDK missing, its libraries absent, what its import said.</summary>
    public static IReadOnlyList<string> ModuleProblems(JvmModule module)
    {
        List<string> found = [];
        if (module.CompileToolchain.Missing)
        {
            found.Add($"Its JDK is missing: {module.CompileToolchain.Requirement!.Describe()}");
        }
        found.AddRange(module.AbsentLibraries.Select(library => $"Library {library} is missing"));
        if (module.Problem is { Length: > 0 } said)
        {
            found.AddRange(said.Split("; "));
        }
        return found;
    }

    private Control ModuleDetail(JvmModule module)
    {
        StackPanel header = new() { Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Wide) };
        string folder = Relative(module.Root) is "." ? "The project's folder" : Relative(module.Root);
        header.Children.Add(FormRows.Of("Name", new TextBlock { Text = module.Name, VerticalAlignment = VerticalAlignment.Center },
            folder == module.Name ? [] : [FormRows.Note(folder, path: true)]));
        header.Children.Add(FormRows.Of("Module JDK", ModuleJdkField(module), [FormRows.Note(ModuleJdkNote(module))]));
        header.Children.Add(FormRows.Of("Language level", new TextBlock
        {
            Text = module.CompileToolchain.LanguageVersion?.ToString(CultureInfo.InvariantCulture) ?? "as the JDK says",
            VerticalAlignment = VerticalAlignment.Center,
        }));
        Segments<string> tabs = new() { Margin = new Thickness(0, 0, 0, Gaps.Normal) };
        foreach (string tab in (string[])[SourcesTab, PathsTab, DependenciesTab])
        {
            tabs.Add(tab, tab);
        }
        tabs.Choice = moduleTab;
        ScrollViewer content = new() { Content = Tab(module) };
        tabs.Chosen += (_, tab) =>
        {
            moduleTab = tab;
            content.Content = Tab(module);
        };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        return new DockPanel { Children = { header, tabs, content } };
    }

    private Control Tab(JvmModule module)
    {
        StackPanel tab = new() { Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Group) };
        switch (moduleTab)
        {
            case PathsTab:
                ShowModulePaths(tab, module);
                break;
            case DependenciesTab:
                ShowModuleDependencies(tab, module);
                break;
            default:
                ShowModuleSources(tab, module);
                break;
        }
        return tab;
    }

    // ---- the module's JDK ----

    /// <summary>Whether an IntelliJ module takes the project's JDK: it then says so, with Use Another JDK… to give it its own.</summary>
    private bool InheritsJdk(JvmModule module) =>
        IsIdea && File.Exists(ImlOf(module)) && IdeaProjectWriter.ModuleJdk(ImlOf(module)) is null && choosingJdkFor != module.Id;

    /// <summary>The project's JDK in words, as a module that takes it shows it.</summary>
    private string ProjectJdkWords() => ProjectJdkName() is not { } name ? "No project JDK chosen"
        : JdkEnvironment.Current.Registry.Named(name) is { } jdk ? $"{jdk.Name} · Java {jdk.Feature}"
        : $"{name}, not on this machine";

    /// <summary>The module's JDK: an IntelliJ module's the project's (said so, with Use Another JDK…) or its own, chosen in a
    /// box whose first choice is the project's again; another's as the build resolved it; a missing one with Download
    /// JDK… beside it.</summary>
    private Control ModuleJdkField(JvmModule module)
    {
        JvmToolchain jdk = module.CompileToolchain;
        WrapPanel field = new() { Orientation = Orientation.Horizontal, ItemSpacing = Gaps.Normal, LineSpacing = Gaps.Tight };
        if (InheritsJdk(module))
        {
            field.Children.Add(new TextBlock { Text = ProjectJdkWords(), VerticalAlignment = VerticalAlignment.Center });
            field.Children.Add(FactTag("from the project"));
            Button another = new() { Content = "Use Another JDK…" };
            ToolTip.SetTip(another, "Give this module a JDK of its own instead of the project's");
            another.Click += (_, _) =>
            {
                choosingJdkFor = module.Id;
                ShowPage();
            };
            field.Children.Add(another);
        }
        else if (IsIdea && File.Exists(ImlOf(module)))
        {
            string iml = ImlOf(module);
            string? own = IdeaProjectWriter.ModuleJdk(iml);
            string projectChoice = ProjectJdkName() is { } project ? $"The project's JDK ({project})" : "The project's JDK";
            List<string> choices = [projectChoice, .. JdkEnvironment.Current.Registry.All().Select(j => j.Name)];
            if (own is not null && !choices.Contains(own))
            {
                choices.Add(own);
            }
            ComboBox box = new() { MinWidth = 280, ItemsSource = choices, SelectedItem = own ?? projectChoice, [Avalonia.Automation.AutomationProperties.NameProperty] = "Module JDK" };
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is string chosen)
                {
                    string? name = chosen == projectChoice ? null : chosen;
                    if (name != IdeaProjectWriter.ModuleJdk(iml))
                    {
                        Try(() =>
                        {
                            IdeaProjectWriter.SetModuleJdk(iml, name is null ? null : KeptName(name));
                            Changed = true;
                        });
                    }
                    if (name is null)
                    {
                        // Back to the project's: the field says so again.
                        choosingJdkFor = null;
                        Avalonia.Threading.Dispatcher.UIThread.Post(ShowPage);
                    }
                }
            };
            field.Children.Add(box);
        }
        else
        {
            field.Children.Add(new TextBlock { Text = JdkWords(jdk), VerticalAlignment = VerticalAlignment.Center });
        }
        if (jdk.Missing)
        {
            field.Children.Add(ProblemTag("missing"));
            Button download = new() { Content = "Download JDK…" };
            ToolTip.SetTip(download, $"Download {jdk.Requirement!.Describe()}");
            download.Click += (_, _) => UnawaitedWork.Observe(DownloadJdkAsync(jdk.Requirement));
            field.Children.Add(download);
        }
        return field;
    }

    /// <summary>A resolved JDK in words: its name in the table, else its folder, and its Java version.</summary>
    private static string JdkWords(JvmToolchain jdk)
    {
        if (jdk.Home is null)
        {
            return "none on this machine";
        }
        string resolved = JdkRegistry.Resolved(jdk.Home);
        string name = JdkEnvironment.Current.Registry.All().FirstOrDefault(j => PathNames.Same(j.Home, jdk.Home) || PathNames.Same(j.Home, resolved))?.Name ?? jdk.Home;
        return jdk.LanguageVersion is int level ? $"{name} (Java {level})" : name;
    }

    private string ModuleJdkNote(JvmModule module)
    {
        if (InheritsJdk(module))
        {
            return "Set on the Project page. Use another only if this module must build on a different Java.";
        }
        JvmToolchain jdk = module.CompileToolchain;
        string asked = jdk.Requirement is { } requirement ? $"Asked for by {requirement.Source}: {requirement.Describe()}." : "Nothing asks for a particular JDK.";
        if (jdk.Missing)
        {
            return $"{asked} No JDK on this machine meets it.";
        }
        return IsIdea ? $"Resolves to {JdkWords(jdk)}. {asked}" : $"{asked} Change it in the build file.";
    }

    // ---- Sources ----

    private void ShowModuleSources(StackPanel tab, JvmModule module)
    {
        string iml = ImlOf(module);
        if (IsIdea && File.Exists(iml))
        {
            ShowFolderTree(tab, module, iml);
            return;
        }
        ColumnTitles titles = ColumnTitles.Of("*,170", ["Folder", "Marked as"]);
        StackPanel table = new() { Children = { titles } };
        foreach (JvmSourceRoot source in module.SourceRoots)
        {
            table.Children.Add(titles.Ruled(Cell(Relative(source.Path)), Cell(KindWords(source.Kind), muted: true)));
        }
        tab.Children.Add(table);
        tab.Children.Add(FormRows.Note(snapshot is null ? string.Empty : $"From {Path.GetFileName(snapshot.BuildFile)}. Change source folders in the build file."));
    }

    /// <summary>Marks a folder of an IntelliJ module as <paramref name="kind"/> (one of
    /// <see cref="IdeaProjectWriter.FolderKinds"/>), or unmarks it when null.</summary>
    public void MarkFolder(string iml, string folder, string? kind)
    {
        IdeaProjectWriter.SetSourceFolder(iml, folder, kind);
        Changed = true;
        ShowPage();
    }

    /// <summary>A row of the Sources tab's tree: a folder of the module, how deep it is, whether it has folders in it and
    /// is open, and what it is marked as (null for nothing).</summary>
    private sealed record FolderRow(string Path, string Name, int Depth, bool HasFolders, bool Open, string? Kind);

    /// <summary>What each mark means, on its button's tip and in the line under the buttons.</summary>
    public static string MarkMeaning(string kind) => kind switch
    {
        "Sources" => "Java code the module compiles into the program",
        "Tests" => "Test code, compiled apart, with the test-only libraries",
        "Resources" => "Files copied beside the program's classes as they are",
        "Test Resources" => "Files copied beside the tests' classes as they are",
        _ => "Left out of search, indexing and compiling",
    };

    /// <summary>The colour a mark is drawn in, in the tree and on its button.</summary>
    private static string MarkColour(string kind) => kind switch
    {
        "Sources" => TokenKeys.Link,
        "Tests" or "Test Resources" => TokenKeys.Vcs_File_Added,
        "Resources" => TokenKeys.Vcs_File_Unversioned,
        _ => TokenKeys.Warning,
    };

    /// <summary>The Sources tab of an IntelliJ module, as IntelliJ lays it out: Mark as buttons, one per kind, over the
    /// module's folders as a tree, each marked one in its kind's colour. A folder is chosen in the tree, then marked.</summary>
    private void ShowFolderTree(StackPanel tab, JvmModule module, string iml)
    {
        Dictionary<string, string> marks = new(PathNames.Comparer);
        foreach ((string folder, string kind) in IdeaProjectWriter.SourceFolders(iml))
        {
            marks[folder] = kind;
        }
        string top = Path.GetFullPath(module.Root);
        if (foldersOpenedFor != module.Id)
        {
            // Opened at first down to every marked folder, so each mark shows.
            foldersOpenedFor = module.Id;
            openFolders.Clear();
            openFolders.Add(top);
            foreach (string marked in marks.Keys)
            {
                for (string? up = Path.GetDirectoryName(marked); up is not null && PathNames.Within(up, top); up = Path.GetDirectoryName(up))
                {
                    openFolders.Add(up);
                }
            }
            chosenFolder = marks.Keys.FirstOrDefault(k => marks[k] != "Excluded") ?? top;
        }
        WrapPanel buttons = new() { Orientation = Orientation.Horizontal, ItemSpacing = Gaps.Tight, LineSpacing = Gaps.Tight };
        buttons.Children.Add(new TextBlock { Text = "Mark as", Classes = { StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Gaps.Tight, 0) });
        List<Button> markButtons = [];
        foreach (string kind in IdeaProjectWriter.FolderKinds)
        {
            Border swatch = new() { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, Gaps.Tight, 0), VerticalAlignment = VerticalAlignment.Center };
            swatch.Bind(Border.BackgroundProperty, swatch.GetResourceObservable(MarkColour(kind)));
            Button mark = new() { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { swatch, new TextBlock { Text = kind } } } };
            ToolTip.SetTip(mark, $"{kind}: {MarkMeaning(kind)}");
            string chosenKind = kind;
            mark.Click += (_, _) =>
            {
                if (chosenFolder is { } folder)
                {
                    Try(() => MarkFolder(iml, folder, chosenKind));
                }
            };
            buttons.Children.Add(mark);
            markButtons.Add(mark);
        }
        Button unmark = new() { Content = "Unmark" };
        ToolTip.SetTip(unmark, "Take the chosen folder's mark off");
        unmark.Click += (_, _) =>
        {
            if (chosenFolder is { } folder)
            {
                Try(() => MarkFolder(iml, folder, null));
            }
        };
        buttons.Children.Add(unmark);
        tab.Children.Add(buttons);
        tab.Children.Add(FormRows.Note("Marks tell Wayfarer what a folder holds. Sources compile into the program; Tests compile apart, with the test-only libraries; Resources are copied beside the classes; Excluded is left out. A folder that isn't marked isn't compiled."));
        if (!marks.Values.Any(kind => kind == "Sources"))
        {
            tab.Children.Add(MutedText.Wrapped("No folder is marked as Sources, so the module compiles nothing. Choose its source folder below and press Sources."));
        }
        ListBox tree = new() { Classes = { StyleClasses.Tree }, [Avalonia.Automation.AutomationProperties.NameProperty] = "Folders" };
        List<FolderRow> rows = [];
        void Walk(string folder, int depth)
        {
            List<string> inside = SubFolders(folder);
            bool open = openFolders.Contains(folder);
            rows.Add(new FolderRow(folder, depth == 0 ? module.Name : Path.GetFileName(folder), depth, inside.Count > 0, open, marks.GetValueOrDefault(folder)));
            if (open)
            {
                foreach (string sub in inside)
                {
                    Walk(sub, depth + 1);
                }
            }
        }
        Walk(top, 0);
        void Toggle(FolderRow row)
        {
            if (!row.HasFolders)
            {
                return;
            }
            if (!openFolders.Remove(row.Path))
            {
                openFolders.Add(row.Path);
            }
            chosenFolder = row.Path;
            ShowPage();
        }
        ReusedRows.Use(tree, () =>
        {
            TextBlock chevron = new() { Width = 14, VerticalAlignment = VerticalAlignment.Center, Classes = { StyleClasses.Muted } };
            TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock kind = ListRow.DetailText();
            kind.HorizontalAlignment = HorizontalAlignment.Left;
            DockPanel.SetDock(kind, Dock.Left);
            DockPanel.SetDock(chevron, Dock.Left);
            DockPanel.SetDock(name, Dock.Left);
            FolderRow? shown = null;
            chevron.Tapped += (_, e) =>
            {
                if (shown is not null)
                {
                    Toggle(shown);
                    e.Handled = true;
                }
            };
            DockPanel row = new() { LastChildFill = false, Children = { chevron, name, kind } };
            row.DoubleTapped += (_, _) =>
            {
                if (shown is not null)
                {
                    Toggle(shown);
                }
            };
            return row.Showing<FolderRow>(folder =>
            {
                shown = folder;
                row.Margin = new Thickness(folder.Depth * 16, 0, 0, 0);
                chevron.Text = folder.HasFolders ? (folder.Open ? "▾" : "▸") : string.Empty;
                name.Text = folder.Name;
                name.FontWeight = folder.Kind is null ? FontWeight.Normal : FontWeight.SemiBold;
                if (folder.Kind is { } marked)
                {
                    name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable(MarkColour(marked)));
                }
                else
                {
                    name.ClearValue(TextBlock.ForegroundProperty);
                }
                kind.Text = folder.Kind ?? string.Empty;
                ToolTip.SetTip(row, folder.Kind is { } k ? $"{Relative(folder.Path)}: {k}, {MarkMeaning(k).ToLowerInvariant()}" : Relative(folder.Path));
            });
        });
        tree.ItemsSource = rows;
        tree.SelectedItem = rows.FirstOrDefault(r => PathNames.Same(r.Path, chosenFolder ?? top));
        void Enable()
        {
            FolderRow? chosen = tree.SelectedItem as FolderRow;
            foreach (Button mark in markButtons)
            {
                mark.IsEnabled = chosen is not null;
            }
            unmark.IsEnabled = chosen?.Kind is not null;
        }
        tree.SelectionChanged += (_, _) =>
        {
            if (tree.SelectedItem is FolderRow row)
            {
                chosenFolder = row.Path;
            }
            Enable();
        };
        tree.KeyDown += (_, e) =>
        {
            if (tree.SelectedItem is FolderRow row && ((e.Key == Avalonia.Input.Key.Right && !row.Open) || (e.Key == Avalonia.Input.Key.Left && row.Open)))
            {
                Toggle(row);
                e.Handled = true;
            }
        };
        Enable();
        Border box = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = tree };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable(TokenKeys.Divider));
        tab.Children.Add(box);
    }

    /// <summary>The folders in a folder, by name; none where it can't be read.</summary>
    private static List<string> SubFolders(string folder)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(folder).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The folders the Sources tab's tree shows now, each with its depth and mark, for tests.</summary>
    public IReadOnlyList<string> FolderRows(JvmModule module)
    {
        StackPanel tab = new();
        ShowFolderTree(tab, module, ImlOf(module));
        return tab.Children.OfType<Border>().Select(b => b.Child).OfType<ListBox>().SelectMany(l => l.ItemsSource!.Cast<FolderRow>())
            .Select(r => $"{new string(' ', r.Depth * 2)}{r.Name}{(r.Kind is null ? string.Empty : $"    {r.Kind}")}").ToList();
    }

    private static string KindWords(JvmSourceKind kind) => kind switch
    {
        JvmSourceKind.MainJava => "Sources",
        JvmSourceKind.MainKotlin => "Sources (Kotlin)",
        JvmSourceKind.TestJava => "Tests",
        JvmSourceKind.TestKotlin => "Tests (Kotlin)",
        JvmSourceKind.MainResources => "Resources",
        JvmSourceKind.TestResources => "Test Resources",
        _ => "Generated sources",
    };

    // ---- Paths ----

    private void ShowModulePaths(StackPanel tab, JvmModule module)
    {
        ColumnTitles titles = ColumnTitles.Of("140,*", ["Source set", "Compiled into"]);
        StackPanel table = new() { Children = { titles } };
        foreach (JvmSourceSet set in module.SourceSets)
        {
            table.Children.Add(titles.Ruled(Cell(set.Name), Cell(string.Join(", ", set.Outputs.Select(Relative)))));
        }
        tab.Children.Add(table);
        tab.Children.Add(FormRows.Note(IsIdea
            ? "Under the project's compiler output, which the Project page sets."
            : snapshot is null ? string.Empty : $"As {Path.GetFileName(snapshot.BuildFile)} builds it."));
    }

    // ---- Dependencies ----

    /// <summary>The module file an IntelliJ module is kept in.</summary>
    public static string ImlOf(JvmModule module) => Path.Combine(module.Root, module.Id + ".iml");

    private void ShowModuleDependencies(StackPanel tab, JvmModule module)
    {
        if (IsIdea)
        {
            ShowIdeaDependencies(tab, module);
            return;
        }
        Button open = new() { Content = "Open Build File" };
        open.Click += (_, _) =>
        {
            OpenFile?.Invoke(snapshot!.BuildFile);
            Close(Changed);
        };
        tab.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { open } });
        tab.Children.Add(FormRows.Note($"From {Path.GetFileName(snapshot!.BuildFile)}. Change dependencies in the build file; the project is imported again when it changes."));
        ColumnTitles titles = ColumnTitles.Of("*,110", ["Dependency", "Scope"]);
        StackPanel table = new() { Children = { titles } };
        JvmSourceSet? main = module.SourceSet("main");
        foreach (JvmClasspathEntry entry in main?.CompileClasspath ?? [])
        {
            table.Children.Add(titles.Ruled(Cell(entry.Coordinates ?? entry.ModuleRef ?? Path.GetFileName(entry.Path)), Cell("Compile", muted: true)));
        }
        foreach (JvmClasspathEntry entry in (main?.RuntimeClasspath ?? []).Where(e => main!.CompileClasspath.All(c => c.Path != e.Path) && e.ModuleRef != module.Id + ":main"))
        {
            table.Children.Add(titles.Ruled(Cell(entry.Coordinates ?? entry.ModuleRef ?? Path.GetFileName(entry.Path)), Cell("Runtime", muted: true)));
        }
        tab.Children.Add(table);
    }

    private void ShowIdeaDependencies(StackPanel tab, JvmModule module)
    {
        string iml = ImlOf(module);
        Button library = new() { Content = "Add Library…" };
        library.Click += (_, _) => UnawaitedWork.Observe(AddProjectLibrariesAsync(iml, "COMPILE"));
        Button maven = new() { Content = "Add from Maven…" };
        maven.Click += (_, _) => UnawaitedWork.Observe(AddMavenAsync(iml, "COMPILE"));
        Button jars = new() { Content = "Add from Disk…" };
        ToolTip.SetTip(jars, "A library of jars and folders on disk");
        jars.Click += (_, _) => UnawaitedWork.Observe(AddJarsAsync(iml, "COMPILE"));
        tab.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = Gaps.Normal, LineSpacing = Gaps.Normal, Children = { library, maven, jars } });
        ColumnTitles titles = ColumnTitles.Of("*,110,130,32", ["Dependency", "Kind", "Scope"]);
        StackPanel table = new() { Children = { titles } };
        table.Children.Add(titles.Ruled(Cell(IdeaProjectWriter.ModuleJdk(iml) ?? $"{ProjectJdkName() ?? "Project JDK"} (project JDK)"), Cell("JDK", muted: true), Cell("—", muted: true)));
        foreach ((string type, string name, string scope) in OrderEntries(iml))
        {
            Control scopeCell;
            Control end = new Panel();
            if (type is "library" or "module")
            {
                ComboBox box = new() { ItemsSource = IdeaProjectWriter.Scopes, SelectedItem = scope, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, Gaps.Hair),
                    [Avalonia.Automation.AutomationProperties.NameProperty] = $"{name} scope" };
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedItem is string chosen && chosen != scope)
                    {
                        Try(() => SetDependencyScope(iml, type, name, chosen));
                    }
                };
                scopeCell = box;
            }
            else
            {
                scopeCell = Cell(ScopeWords(scope), muted: true);
            }
            if (type == "library")
            {
                end = RemoveButton($"Remove {name} from {module.Name}", () => Try(() =>
                {
                    IdeaProjectWriter.RemoveDependency(iml, name);
                    Changed = true;
                    ShowPage();
                }));
            }
            table.Children.Add(titles.Ruled(Cell(name), Cell(type == "module library" ? "Module library" : type == "module" ? "Module" : "Library", muted: true), scopeCell, end));
        }
        tab.Children.Add(table);
        tab.Children.Add(FormRows.Note("Compile is on every classpath; Test on the tests' only; Runtime when the program runs; Provided to compile but not to run."));
    }

    private static string ScopeWords(string scope) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(scope.ToLowerInvariant());

    /// <summary>Changes the scope of a module's dependency on a library or another module.</summary>
    public void SetDependencyScope(string iml, string type, string name, string scope)
    {
        IdeaProjectWriter.SetDependencyScope(iml, type, name, scope);
        Changed = true;
    }

    /// <summary>The project's libraries a module has no entry for yet, which Add Library… offers it.</summary>
    public IReadOnlyList<string> LibrariesNotIn(string iml)
    {
        HashSet<string> used = [.. OrderEntries(iml).Where(e => e.Type == "library").Select(e => e.Name)];
        return [.. IdeaProjectWriter.Libraries(root).Select(l => l.Name).Distinct().Where(name => !used.Contains(name))];
    }

    /// <summary>The module files of the project's modules, which a new project library can be added to.</summary>
    public IReadOnlyList<string> ModuleFiles() => [.. (snapshot?.Modules ?? []).Select(ImlOf).Where(File.Exists).Distinct()];

    /// <summary>Adds a project library to each of <paramref name="imls"/> with a scope.</summary>
    public void AddLibraryToModules(string library, IEnumerable<string> imls, string scope = "COMPILE")
    {
        foreach (string iml in imls)
        {
            IdeaProjectWriter.AddDependency(iml, library, scope);
        }
        Changed = true;
    }

    /// <summary>Add Library… on the Modules page: the person ticks project libraries the module doesn't use yet.</summary>
    public async Task AddProjectLibrariesAsync(string iml, string scope)
    {
        IReadOnlyList<string> offered = LibrariesNotIn(iml);
        if (offered.Count == 0)
        {
            problem.Text = "Every project library is in this module already. Add one with Add from Maven… or Add from Disk….";
            problem.IsVisible = true;
            return;
        }
        if (await Choose("Choose Libraries", $"Libraries to add to {Path.GetFileNameWithoutExtension(iml)}:", offered, false) is not { Count: > 0 } chosen)
        {
            return;
        }
        Try(() =>
        {
            foreach (string name in chosen)
            {
                IdeaProjectWriter.AddDependency(iml, name, scope);
            }
            Changed = true;
            ShowPage();
        });
    }

    /// <summary>As IntelliJ asks after a library is added on the Libraries page: the modules it goes to, all ticked.
    /// A project of one module still asks, so the person sees where the library went.</summary>
    public async Task OfferToModulesAsync(string library)
    {
        Dictionary<string, string> modules = ModuleFiles().ToDictionary(iml => Path.GetFileNameWithoutExtension(iml), iml => iml);
        if (modules.Count == 0)
        {
            return;
        }
        if (await Choose("Choose Modules", $"Library '{library}' will be added to the selected modules.", [.. modules.Keys], true) is not { Count: > 0 } chosen)
        {
            return;
        }
        Try(() =>
        {
            AddLibraryToModules(library, chosen.Select(name => modules[name]));
            ShowPage();
        });
    }

    /// <summary>A module's order entries as its .iml lists them: library and module entries with their scopes.</summary>
    public static List<(string Type, string Name, string Scope)> OrderEntries(string iml)
    {
        List<(string, string, string)> found = [];
        try
        {
            XmlDocument document = new() { XmlResolver = null };
            using XmlReader reader = XmlReader.Create(iml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
            foreach (XmlElement entry in document.GetElementsByTagName("orderEntry").OfType<XmlElement>())
            {
                string type = entry.GetAttribute("type");
                string scope = entry.GetAttribute("scope") is { Length: > 0 } s ? s : "COMPILE";
                switch (type)
                {
                    case "library":
                        found.Add(("library", entry.GetAttribute("name"), scope));
                        break;
                    case "module":
                        found.Add(("module", entry.GetAttribute("module-name"), scope));
                        break;
                    case "module-library":
                        found.Add(("module library", entry.GetElementsByTagName("library").OfType<XmlElement>().FirstOrDefault()?.GetAttribute("name") is { Length: > 0 } n ? n : "(unnamed)", scope));
                        break;
                }
            }
        }
        catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
        {
            // Nothing to list.
        }
        return found;
    }

    /// <summary>Adds a Maven library to the project and to a module's dependencies.</summary>
    public void AddMavenLibrary(string iml, string coordinates, bool transitive, string scope, bool sources = false, bool javadoc = false)
    {
        string name = IdeaProjectWriter.Libraries(root).FirstOrDefault(l => l.MavenId == coordinates.Trim())?.Name
            ?? IdeaProjectWriter.AddMavenLibrary(root, coordinates, transitive, sources, javadoc).Name;
        IdeaProjectWriter.AddDependency(iml, name, scope);
        Changed = true;
    }

    /// <summary>Adds a library of jars and folders to the project and to a module's dependencies.</summary>
    public void AddJarsLibrary(string iml, string name, IReadOnlyList<string> paths, string scope)
    {
        IdeaProjectWriter.AddJarsLibrary(root, name, paths);
        IdeaProjectWriter.AddDependency(iml, name, scope);
        Changed = true;
    }

    /// <summary>Add from Maven…: the library is the project's, and goes to <paramref name="iml"/>'s module, or with none to
    /// the modules the person ticks next.</summary>
    public async Task AddMavenAsync(string? iml, string scope)
    {
        string where = iml is null ? "to the project, then asks which modules use it" : $"to the project and to {Path.GetFileNameWithoutExtension(iml)}";
        if (await AskMaven(where) is not { } choice)
        {
            return;
        }
        string? added = null;
        Try(() =>
        {
            if (iml is null)
            {
                added = IdeaProjectWriter.AddMavenLibrary(root, choice.Coordinates, choice.Transitive, choice.Sources, choice.Javadoc).Name;
                Changed = true;
            }
            else
            {
                AddMavenLibrary(iml, choice.Coordinates, choice.Transitive, scope, choice.Sources, choice.Javadoc);
            }
            ShowPage();
        });
        if (added is not null)
        {
            await OfferToModulesAsync(added);
        }
    }

    /// <summary>Add from Disk…: a library of jars and folders, the project's, going where Add from Maven's goes.</summary>
    public async Task AddJarsAsync(string? iml, string scope)
    {
        if (await AskDiskLibrary() is not { Paths.Count: > 0 } library)
        {
            return;
        }
        (string name, IReadOnlyList<string> paths) = (library.Name, library.Paths);
        string? added = null;
        Try(() =>
        {
            if (iml is null)
            {
                added = IdeaProjectWriter.AddJarsLibrary(root, name, paths).Name;
                Changed = true;
            }
            else
            {
                AddJarsLibrary(iml, name, paths, scope);
            }
            ShowPage();
        });
        if (added is not null)
        {
            await OfferToModulesAsync(added);
        }
    }
}
