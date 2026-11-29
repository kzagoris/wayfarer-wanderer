using System.Globalization;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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

    /// <summary>What the module JDK box offers first: the project's own JDK, as IntelliJ's "Project SDK".</summary>
    private const string ProjectJdkChoice = "Project JDK";

    private string moduleTab = SourcesTab;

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

    /// <summary>The module's JDK: an IntelliJ module's to choose (the project's or one of the table's), another's as the
    /// build resolved it; a missing one with Download JDK… beside it.</summary>
    private Control ModuleJdkField(JvmModule module)
    {
        JvmToolchain jdk = module.CompileToolchain;
        StackPanel field = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal };
        if (IsIdea && File.Exists(ImlOf(module)))
        {
            string iml = ImlOf(module);
            string? own = IdeaProjectWriter.ModuleJdk(iml);
            string projectChoice = ProjectJdkName() is { } project ? $"{ProjectJdkChoice} ({project})" : ProjectJdkChoice;
            List<string> choices = [projectChoice, .. JdkRegistry.Current.All().Select(j => j.Name)];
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
                            IdeaProjectWriter.SetModuleJdk(iml, name);
                            Changed = true;
                        });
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
        string name = JdkRegistry.Current.All().FirstOrDefault(j => PathNames.Same(j.Home, jdk.Home))?.Name ?? jdk.Home;
        return jdk.LanguageVersion is int level ? $"{name} (Java {level})" : name;
    }

    private string ModuleJdkNote(JvmModule module)
    {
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
        bool editable = IsIdea && File.Exists(iml);
        ColumnTitles titles = ColumnTitles.Of(editable ? "*,170,32" : "*,170", ["Folder", "Marked as"]);
        StackPanel table = new() { Children = { titles } };
        if (editable)
        {
            Button add = new() { Content = "Mark Folder…" };
            add.Click += (_, _) => UnawaitedWork.Observe(MarkFolderAsync(iml, module.Root));
            tab.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { add } });
            IReadOnlyList<(string Folder, string Kind)> folders = IdeaProjectWriter.SourceFolders(iml);
            foreach ((string folder, string kind) in folders)
            {
                if (kind == "Excluded")
                {
                    table.Children.Add(titles.Ruled(Cell(Relative(folder)), Cell(kind, muted: true)));
                    continue;
                }
                ComboBox box = new() { ItemsSource = IdeaProjectWriter.FolderKinds, SelectedItem = kind, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, Gaps.Hair),
                    [Avalonia.Automation.AutomationProperties.NameProperty] = $"{Relative(folder)} marked as" };
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedItem is string chosen && chosen != kind)
                    {
                        Try(() => MarkFolder(iml, folder, chosen));
                    }
                };
                table.Children.Add(titles.Ruled(Cell(Relative(folder)), box, RemoveButton($"Unmark {Relative(folder)}", () => Try(() => MarkFolder(iml, folder, null)))));
            }
            if (folders.Count == 0)
            {
                table.Children.Add(MutedText.Wrapped("No folder is marked, so the module compiles nothing. Mark its source folder."));
            }
            tab.Children.Add(table);
            return;
        }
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

    private async Task MarkFolderAsync(string iml, string moduleRoot)
    {
        IStorageFolder? start = await StorageProvider.TryGetFolderFromPathAsync(moduleRoot);
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Mark Folder as Sources", SuggestedStartLocation = start });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            Try(() => MarkFolder(iml, folder, "Sources"));
        }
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
        Button jars = new() { Content = "Add Jars or Folder…" };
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
            problem.Text = "Every project library is in this module already. Add one with Add from Maven… or Add Jars or Folder….";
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
    public void AddMavenLibrary(string iml, string coordinates, bool transitive, string scope)
    {
        string name = IdeaProjectWriter.Libraries(root).FirstOrDefault(l => l.MavenId == coordinates.Trim())?.Name
            ?? IdeaProjectWriter.AddMavenLibrary(root, coordinates, transitive).Name;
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

    private async Task AddMavenAsync(string? iml, string scope)
    {
        if (await Ask("Add Library from Maven", "Coordinates (group:artifact:version):", string.Empty) is not { Length: > 0 } coordinates)
        {
            return;
        }
        string? added = null;
        Try(() =>
        {
            if (iml is null)
            {
                added = IdeaProjectWriter.AddMavenLibrary(root, coordinates, transitive: true).Name;
                Changed = true;
            }
            else
            {
                AddMavenLibrary(iml, coordinates, transitive: true, scope);
            }
            ShowPage();
        });
        if (added is not null)
        {
            await OfferToModulesAsync(added);
        }
    }

    private async Task AddJarsAsync(string? iml, string scope)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add Jars",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Jars") { Patterns = ["*.jar"] }],
        });
        List<string> paths = [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
        if (paths.Count == 0)
        {
            IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add Folder of Jars" });
            paths = [.. folders.Select(f => f.TryGetLocalPath()).OfType<string>()];
        }
        if (paths.Count == 0 || await Ask("Add Library", "Library name:", Path.GetFileNameWithoutExtension(paths[0])) is not { Length: > 0 } name)
        {
            return;
        }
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
