using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>Project Structure on an IntelliJ project of two modules: its pages, a library added to a module in test scope
/// (its .iml and .idea/libraries written), an unset path variable shown as a problem and set from there, the JDK table with
/// a missing JDK, and the folder imported again when the dialog closes having changed something.</summary>
[Collection(JvmTrustCollection.Name)]
public class ProjectStructureDialogTests
{
    /// <summary>A library goes to the one chosen of two modules of one name, which are offered by where they lie.</summary>
    [AvaloniaFact]
    public async Task ALibraryGoesToTheModuleChosenOfTwoOfOneName()
    {
        string root = TestFolders.Create("wayfarer-structure-names-");
        try
        {
            JvmToolchain none = new(null, null, null);
            JvmModule[] modules = [.. new[] { "one", "two" }.Select(at =>
            {
                string folder = Directory.CreateDirectory(Path.Combine(root, at)).FullName;
                File.Copy(Path.Combine(WorkspaceImportTests.FixtureFolder("idea/multi"), "core", "core.iml"), Path.Combine(folder, "util.iml"));
                return new JvmModule(at + "/util.iml", "util", folder, [], new JvmClasspath([], [], []), none, none, none, [], []) { Key = TestKeys.Module(at) };
            })];
            ProjectStructureDialog dialog = new(root, new WorkspaceSnapshot(1, root, JvmBuildSystem.Idea, Path.Combine(root, ".idea", "modules.xml"), none, modules));
            dialog.Choose = (_, _, items, _) =>
            {
                Assert.Equal(["one/util.iml", "two/util.iml"], items);
                return Task.FromResult<IReadOnlyList<string>?>(["two/util.iml"]);
            };
            await dialog.OfferToModulesAsync("tools");
            Assert.DoesNotContain(JvmProjectStructure.OrderEntries(Path.Combine(root, "one", "util.iml")), entry => entry.Name == "tools");
            Assert.Contains(JvmProjectStructure.OrderEntries(Path.Combine(root, "two", "util.iml")), entry => entry.Name == "tools");
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    /// <summary>Two modules of one id are two: the one asked for by its key is shown, and a library's choice tells them apart by where they lie.</summary>
    [AvaloniaFact]
    public async Task TwoModulesOfOneIdAreTwo()
    {
        string root = TestFolders.Create("wayfarer-structure-ids-");
        try
        {
            JvmModule[] modules = [.. new[] { "one", "two" }.Select(at =>
            {
                string folder = Directory.CreateDirectory(Path.Combine(root, at)).FullName;
                File.Copy(Path.Combine(WorkspaceImportTests.FixtureFolder("idea/multi"), "core", "core.iml"), Path.Combine(folder, "util.iml"));
                return HandModels.Module(at, folder, [HandModels.Set(at, "main", false, new JvmSourceRoot(Path.Combine(folder, "src"), JvmSourceKind.MainJava))]) with { Id = "util.iml", Name = "util" };
            })];
            ProjectStructureDialog dialog = new(root, new WorkspaceSnapshot(1, root, JvmBuildSystem.Idea, Path.Combine(root, ".idea", "modules.xml"), HandModels.None, modules),
                ProjectStructureDialog.ModulesPage, "util.iml", TestKeys.Module("two"));
            dialog.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Avalonia.Controls.ListBox list = dialog.GetVisualDescendants().OfType<Avalonia.Controls.ListBox>().Single(box => box.ItemsSource is IEnumerable<JvmModule>);
            Assert.Equal(TestKeys.Module("two"), (list.SelectedItem as JvmModule)?.Key);
            list.SelectedItem = modules[0];
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(TestKeys.Module("one"), (list.SelectedItem as JvmModule)?.Key);
            dialog.Choose = (_, _, items, _) =>
            {
                Assert.Equal(["util.iml (one)", "util.iml (two)"], items);
                return Task.FromResult<IReadOnlyList<string>?>(["util.iml (two)"]);
            };
            await dialog.OfferToModulesAsync("tools");
            Assert.DoesNotContain(JvmProjectStructure.OrderEntries(Path.Combine(root, "one", "util.iml")), entry => entry.Name == "tools");
            Assert.Contains(JvmProjectStructure.OrderEntries(Path.Combine(root, "two", "util.iml")), entry => entry.Name == "tools");
            dialog.Close();
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task AnIntelliJProjectsStructureIsShownChangedAndImportedAgain()
    {
        string root = WorkspaceImportTests.Copy("idea/multi");
        string variable = "WAYFARER_TEST_LIBS_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        string libs = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        File.WriteAllText(Path.Combine(libs, "shared.jar"), string.Empty);
        Directory.CreateDirectory(Path.Combine(root, ".idea", "libraries"));
        File.WriteAllText(Path.Combine(root, ".idea", "libraries", "shared.xml"),
            $"<component name=\"libraryTable\"><library name=\"shared\"><CLASSES><root url=\"jar://${variable}$/shared.jar!/\" /></CLASSES></library></component>");
        IdeaProjectWriter.AddDependency(Path.Combine(root, "core", "core.iml"), "shared");
        string gone = TestFolders.Create("wayfarer-gone-jdk-");
        Directory.CreateDirectory(Path.Combine(gone, "bin"));
        File.WriteAllText(Path.Combine(gone, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(gone, "release"), "JAVA_VERSION=\"11.0.99\"\nIMPLEMENTOR=\"Azul Systems, Inc.\"\n");
        string goneName = "gone-" + Guid.NewGuid().ToString("N")[..6];
        JdkEnvironment.Current.Registry.Add(gone, goneName);
        TestFolders.Delete(gone);
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            WorkspaceSnapshot before = window.Session!.Snapshot!;
            ProjectStructureDialog dialog = new(root, before);
            Assert.Equal([ProjectStructureDialog.ProjectPage, ProjectStructureDialog.ModulesPage, ProjectStructureDialog.LibrariesPage,
                ProjectStructureDialog.JdksPage, ProjectStructureDialog.ProblemsPage], dialog.Pages);
            Assert.Equal("17", dialog.ProjectJdkName());

            dialog.Page = ProjectStructureDialog.ProblemsPage;
            Assert.Contains(dialog.Problems(), said => said.Message.Contains($"path variable {variable} is not set", StringComparison.Ordinal));
            Assert.Contains("Set Path Variable…", dialog.Shown);
            dialog.SetPathVariable(variable, libs);

            JvmModule app = before.Module("app")!;
            string tools = Path.Combine(root, "tools.jar");
            File.WriteAllText(tools, string.Empty);
            // Add from Disk… opens one dialog for jars and folders together; Cancel there adds nothing.
            dialog.AskDiskLibrary = () => Task.FromResult<DiskLibrary?>(null);
            await dialog.AddJarsAsync(JvmProjectStructure.ImlOf(app), "TEST");
            Assert.DoesNotContain(IdeaProjectWriter.Libraries(root), library => library.Name == "tools");
            dialog.AskDiskLibrary = () => Task.FromResult<DiskLibrary?>(new DiskLibrary("tools", [tools]));
            await dialog.AddJarsAsync(JvmProjectStructure.ImlOf(app), "TEST");
            Assert.Contains(JvmProjectStructure.OrderEntries(JvmProjectStructure.ImlOf(app)), entry => (entry.Type, entry.Name, entry.Scope) == ("library", "tools", "TEST"));

            // Add from Maven… on the Libraries page: told where the library goes, it adds what the search chose, with
            // its sources listed; none of the modules ticked, it stays the project's alone.
            string? toldWhere = null;
            dialog.AskMaven = where =>
            {
                toldWhere = where;
                return Task.FromResult<MavenChoice?>(new MavenChoice("com.google.code.gson:gson:2.11.0", Transitive: false, Sources: true, Javadoc: false));
            };
            dialog.Choose = (_, _, _, _) => Task.FromResult<IReadOnlyList<string>?>([]);
            await dialog.AddMavenAsync(null, "COMPILE");
            Assert.Equal("to the project, then asks which modules use it", toldWhere);
            IdeaProjectLibrary gson = IdeaProjectWriter.Libraries(root).Single(library => library.MavenId == "com.google.code.gson:gson:2.11.0");
            Assert.Contains("gson-2.11.0-sources.jar", File.ReadAllText(gson.File), StringComparison.Ordinal);
            IdeaProjectWriter.RemoveLibrary(root, gson.Name, dialog.ModuleFiles());
            // Libraries › + › Java, as lecture slides tell students: the jars become a project library, then Choose
            // Modules (all ticked) puts it on the chosen modules' classpath, as IntelliJ does.
            string driver = Path.Combine(root, "sqlite-jdbc.jar");
            File.WriteAllText(driver, string.Empty);
            IdeaProjectWriter.AddJarsLibrary(root, "sqlite-jdbc", [driver]);
            dialog.Choose = (title, _, items, ticked) =>
            {
                Assert.Equal(("Choose Modules", true), (title, ticked));
                Assert.Equal(["app", "core"], items.Order(StringComparer.Ordinal));
                return Task.FromResult<IReadOnlyList<string>?>(["app"]);
            };
            await dialog.OfferToModulesAsync("sqlite-jdbc");
            Assert.Contains(JvmProjectStructure.OrderEntries(JvmProjectStructure.ImlOf(app)), entry => (entry.Type, entry.Name, entry.Scope) == ("library", "sqlite-jdbc", "COMPILE"));
            string coreIml = JvmProjectStructure.ImlOf(before.Module("core")!);
            Assert.DoesNotContain(JvmProjectStructure.OrderEntries(coreIml), entry => entry.Name == "sqlite-jdbc");

            // Modules › Add Library… offers the project's libraries the module lacks, none ticked.
            Assert.Equal(["sqlite-jdbc", "tools"], dialog.LibrariesNotIn(coreIml).Order(StringComparer.Ordinal));
            dialog.Choose = (title, _, items, ticked) =>
            {
                Assert.Equal(("Choose Libraries", false), (title, ticked));
                return Task.FromResult<IReadOnlyList<string>?>(["sqlite-jdbc"]);
            };
            await dialog.AddProjectLibrariesAsync(coreIml, "RUNTIME");
            Assert.Contains(JvmProjectStructure.OrderEntries(coreIml), entry => (entry.Type, entry.Name, entry.Scope) == ("library", "sqlite-jdbc", "RUNTIME"));

            dialog.Page = ProjectStructureDialog.LibrariesPage;
            Assert.Contains("sqlite-jdbc    sqlite-jdbc.jar", dialog.LibraryRows());
            Assert.Contains("sqlite-jdbc", dialog.Shown);
            Assert.Equal("lib", JvmProjectStructure.RootName("file://$PROJECT_DIR$/lib"));

            // Modules: Sources first, as IntelliJ opens it; a dependency's scope changed in its row, a module given its
            // own JDK and the project's again, a folder marked as tests and unmarked.
            dialog.Page = ProjectStructureDialog.ModulesPage;
            Assert.Equal(ProjectStructureDialog.SourcesTab, dialog.ModuleTab);
            Assert.Contains("Mark as", dialog.Shown);
            Assert.Contains("Excluded", dialog.Shown);
            // A module taking the project's JDK says so, with a way to give it its own.
            Assert.Contains("from the project", dialog.Shown);
            Assert.Contains("Use Another JDK…", dialog.Shown);
            dialog.ModuleTab = ProjectStructureDialog.DependenciesTab;
            Assert.Contains("Add Library…", dialog.Shown);
            Assert.Contains("Add from Maven…", dialog.Shown);
            Assert.DoesNotContain("Open Build File", dialog.Shown);
            dialog.SetDependencyScope(coreIml, "library", "sqlite-jdbc", "PROVIDED");
            Assert.Contains(JvmProjectStructure.OrderEntries(coreIml), entry => (entry.Type, entry.Name, entry.Scope) == ("library", "sqlite-jdbc", "PROVIDED"));
            string appIml = JvmProjectStructure.ImlOf(app);
            dialog.SetDependencyScope(appIml, "module", "core", "TEST");
            Assert.Contains(JvmProjectStructure.OrderEntries(appIml), entry => (entry.Type, entry.Name, entry.Scope) == ("module", "core", "TEST"));
            IdeaProjectWriter.SetModuleJdk(appIml, "17");
            Assert.Equal("17", IdeaProjectWriter.ModuleJdk(appIml));
            IdeaProjectWriter.SetModuleJdk(appIml, null);
            Assert.Null(IdeaProjectWriter.ModuleJdk(appIml));
            Assert.Contains("<orderEntry type=\"inheritedJdk\" />", File.ReadAllText(appIml), StringComparison.Ordinal);
            string tests = Directory.CreateDirectory(Path.Combine(app.Root, "test")).FullName;
            dialog.MarkFolder(appIml, tests, "Tests");
            Assert.Contains(IdeaProjectWriter.SourceFolders(appIml), folder => PathNames.Same(folder.Folder, tests) && folder.Kind == "Tests");
            Assert.Contains(IdeaProjectWriter.SourceFolders(appIml), folder => folder.Folder.EndsWith("src", StringComparison.Ordinal) && folder.Kind == "Sources");
            // The Sources tab's tree: the module's folders, each mark beside its folder.
            IReadOnlyList<string> rows = dialog.FolderRows(app);
            Assert.Equal("app", rows[0]);
            Assert.Contains("  src    Sources", rows);
            Assert.Contains("  test    Tests", rows);
            dialog.MarkFolder(appIml, tests, "Excluded");
            Assert.Contains("  test    Excluded", dialog.FolderRows(app));
            dialog.MarkFolder(appIml, tests, null);
            Assert.DoesNotContain(IdeaProjectWriter.SourceFolders(appIml), folder => PathNames.Same(folder.Folder, tests));
            dialog.SetDependencyScope(appIml, "module", "core", "COMPILE");

            dialog.Page = ProjectStructureDialog.JdksPage;
            // The JDK Wayfarer runs on is one box over the page; JDKs only found are offered under Add, not listed.
            Assert.Contains("Wayfarer runs on", dialog.Shown);
            Assert.Contains("Add ▾", dialog.Shown);
            Assert.DoesNotContain("Keep", dialog.Shown);
            Assert.DoesNotContain("Found on this machine", dialog.Shown);
            Assert.Contains(dialog.JdkRows(), row => row.StartsWith($"{goneName}    missing", StringComparison.Ordinal));
            Assert.True(dialog.ProblemCount(ProjectStructureDialog.JdksPage) >= 1);
            dialog.RemoveJdk(goneName, deleteFiles: false);
            Assert.DoesNotContain(dialog.JdkRows(), row => row.StartsWith(goneName, StringComparison.Ordinal));
            Assert.True(dialog.Changed);

            // The window imports again as the dialog closes having changed something.
            IReadOnlyList<string> pages = [];
            window.ShowStructure = shown =>
            {
                pages = shown.Pages;
                return Task.FromResult(dialog.Changed);
            };
            await window.ShowProjectStructureAsync();
            // The window's own has the linked builds too, with none linked.
            Assert.Equal([ProjectStructureDialog.ProjectPage, ProjectStructureDialog.ModulesPage, ProjectStructureDialog.LibrariesPage, ProjectStructureDialog.LinkedBuildsPage,
                ProjectStructureDialog.JdksPage, ProjectStructureDialog.ProblemsPage], pages);
            // The build-input watcher may have started its own import of the changed files, which then wins.
            await Wait.UntilAsync(() => !(window.Session!.IsStale || window.Session.Snapshot!.Generation <= before.Generation));
            WorkspaceSnapshot after = window.Session!.Snapshot!;
            Assert.True(after.Generation > before.Generation);
            Assert.True(after.Module("core")!.Classpath.Compile.Any(path => PathNames.Same(path, Path.Combine(libs, "shared.jar"))),
                $"{after.Module("core")!.Problem} | {string.Join(",", after.Module("core")!.Classpath.Compile)} | {string.Join(",", after.Module("core")!.AbsentLibraries)}");
            Assert.Null(after.Module("core")!.Problem);
            // The library chosen for app is on its classpath, so DriverManager finds the driver when it runs.
            Assert.Contains(after.Module("app")!.Classpath.Compile, path => PathNames.Same(path, driver));
            Assert.Contains(after.Module("app")!.Classpath.Runtime, path => PathNames.Same(path, driver));
            // A test library: on no main classpath (app has no test folder, so no test classpath either).
            Assert.DoesNotContain(after.Module("app")!.Classpath.Compile, path => PathNames.Same(path, tools));
            Assert.DoesNotContain(after.Module("app")!.Classpath.Runtime, path => PathNames.Same(path, tools));
        }
        finally
        {
            window.Close();
            IdeaPlatform.Current.SetPathVariable(variable, null);
            JdkEnvironment.Current.Registry.Remove(goneName);
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        }
    }
}
