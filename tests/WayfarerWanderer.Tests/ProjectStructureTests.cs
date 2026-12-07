using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What Project Structure changes: the JDK table (rename, remove with what uses a JDK, a missing home located
/// again, sources roots, two windows' changes both kept) and an IntelliJ project's own files (libraries, a module's
/// order entries, the project JDK), written as IntelliJ writes them and read back by the host.</summary>
public sealed class ProjectStructureTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-structure-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void RenameUpdatesTheChoicesAndTheToolingJdkButNeverTheProjectsFiles()
    {
        string file = Path.Combine(root, "state", "jdks.json");
        JdkRegistry registry = Isolated(file);
        ProjectJdkChoices choices = new(Path.Combine(root, "state", "project-jdks.json"));
        string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        Jdk jdk = registry.Add(FakeJdk("t21", "21.0.5", "Eclipse Adoptium", sources: true));
        choices.Choose(project, jdk.Name);
        registry.ToolingName = jdk.Name;

        Jdk renamed = registry.Rename("temurin-21", "work-21", choices);
        Assert.Equal("work-21", renamed.Name);
        Assert.Equal("work-21", choices.Chosen(project));
        Assert.Equal("work-21", registry.ToolingName);
        Assert.Equal(Path.Combine(jdk.Home, "lib", "src.zip"), renamed.Sources);
        Assert.Equal([project, "Wayfarer's project host"], registry.Users("work-21", choices));
        Assert.False(File.Exists(ProjectJdk.FileOf(project)));

        Assert.True(registry.Remove("work-21", choices));
        Assert.Null(choices.Chosen(project));
        Assert.Null(registry.ToolingName);
        Assert.Empty(registry.All());
    }

    [Fact]
    public void AKeptJdkWhoseHomeIsGoneIsListedAsMissingAndCanBeLocated()
    {
        JdkRegistry registry = Isolated(Path.Combine(root, "jdks.json"));
        string home = FakeJdk("gone", "17.0.12", "Amazon.com Inc.");
        registry.Add(home, "work-17");
        Directory.Delete(home, recursive: true);

        Assert.Empty(registry.All());
        MissingKeptJdk missing = Assert.Single(registry.MissingKept());
        Assert.Equal(("work-17", Path.GetFullPath(home)), (missing.Name, missing.Home));

        string moved = FakeJdk("moved", "17.0.13", "Amazon.com Inc.");
        Jdk located = registry.Locate("work-17", moved);
        Assert.Equal(("work-17", Path.GetFullPath(moved)), (located.Name, located.Home));
        Assert.Empty(registry.MissingKept());
        Assert.Null(located.Sources);
    }

    [Fact]
    public void TwoWindowsChangesToTheTableBothStand()
    {
        string file = Path.Combine(root, "jdks.json");
        JdkRegistry one = Isolated(file);
        JdkRegistry two = Isolated(file);
        one.Add(FakeJdk("a", "17.0.12", "Amazon.com Inc."));
        two.Add(FakeJdk("b", "21.0.5", "Eclipse Adoptium"));
        Assert.Equal(["corretto-17", "temurin-21"], Isolated(file).All().Select(jdk => jdk.Name));
        Assert.Equal(["corretto-17", "temurin-21"], one.All().Select(jdk => jdk.Name));
    }

    [Fact]
    public void OnlyADownloadedJdkUnderTheJdksFolderMayHaveItsFilesDeleted()
    {
        string jdks = Path.Combine(root, "jdks");
        Jdk downloaded = new("temurin-21", Path.Combine(jdks, "temurin-21.0.5", "Contents", "Home"), "21.0.5", 21, null, JdkOrigin.Downloaded);
        Assert.Equal(Path.Combine(jdks, "temurin-21.0.5"), JdkRegistry.DeletableFolder(downloaded, jdks));
        Assert.Null(JdkRegistry.DeletableFolder(downloaded with { Origin = JdkOrigin.IntelliJ }, jdks));
        Assert.Null(JdkRegistry.DeletableFolder(downloaded with { Home = Path.Combine(root, "elsewhere") }, jdks));
    }

    [Fact]
    public void LibrariesAndOrderEntriesAreWrittenAsIntelliJWritesThem()
    {
        string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".idea"));
        File.WriteAllText(Path.Combine(project, ".idea", "misc.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="ProjectRootManager" version="2" languageLevel="JDK_17" project-jdk-name="17" project-jdk-type="JavaSDK" custom="kept">
                <output url="file://$PROJECT_DIR$/out" />
              </component>
            </project>
            """);
        string iml = Path.Combine(project, "app.iml");
        File.WriteAllText(iml, """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <content url="file://$MODULE_DIR$" />
                <orderEntry type="inheritedJdk" />
                <orderEntry type="sourceFolder" forTests="false" />
              </component>
              <component name="Unknown"><kept /></component>
            </module>
            """);
        string lib = Directory.CreateDirectory(Path.Combine(project, "lib")).FullName;
        File.WriteAllText(Path.Combine(lib, "a.jar"), string.Empty);

        IdeaProjectWriter.AddMavenLibrary(project, "org.junit.jupiter:junit-jupiter:5.11.0", transitive: true);
        IdeaProjectWriter.AddJarsLibrary(project, "local", [Path.Combine(lib, "a.jar"), lib]);
        IdeaProjectWriter.AddDependency(iml, "org.junit.jupiter:junit-jupiter:5.11.0", "TEST");
        IdeaProjectWriter.AddDependency(iml, "local");
        IdeaProjectWriter.SetProjectJdk(project, "temurin-21", 21);

        IReadOnlyList<IdeaProjectLibrary> libraries = IdeaProjectWriter.Libraries(project);
        Assert.Equal(["local", "org.junit.jupiter:junit-jupiter:5.11.0"], libraries.Select(l => l.Name).Order(StringComparer.Ordinal));
        IdeaProjectLibrary junit = libraries.Single(l => l.MavenId is not null);
        Assert.Equal(["jar://$MAVEN_REPOSITORY$/org/junit/jupiter/junit-jupiter/5.11.0/junit-jupiter-5.11.0.jar!/"], junit.Classes);
        Assert.Equal(["jar://$PROJECT_DIR$/lib/a.jar!/", "file://$PROJECT_DIR$/lib"], libraries.Single(l => l.Name == "local").Classes);
        string module = File.ReadAllText(iml);
        Assert.Contains("<orderEntry type=\"library\" scope=\"TEST\" name=\"org.junit.jupiter:junit-jupiter:5.11.0\" level=\"project\" />", module, StringComparison.Ordinal);
        Assert.Contains("<orderEntry type=\"library\" name=\"local\" level=\"project\" />", module, StringComparison.Ordinal);
        Assert.Contains("<component name=\"Unknown\"><kept /></component>", module, StringComparison.Ordinal);
        Assert.Contains("\n    <orderEntry type=\"library\" name=\"local\"", module, StringComparison.Ordinal);
        string misc = File.ReadAllText(Path.Combine(project, ".idea", "misc.xml"));
        Assert.Contains("project-jdk-name=\"temurin-21\"", misc, StringComparison.Ordinal);
        Assert.Contains("languageLevel=\"JDK_21\"", misc, StringComparison.Ordinal);
        Assert.Contains("custom=\"kept\"", misc, StringComparison.Ordinal);
        Assert.StartsWith("<?xml", misc, StringComparison.Ordinal);

        IdeaProjectWriter.RemoveLibrary(project, "local", [iml]);
        Assert.DoesNotContain("name=\"local\"", File.ReadAllText(iml), StringComparison.Ordinal);
        Assert.Single(IdeaProjectWriter.Libraries(project));
        Assert.Throws<ArgumentException>(() => IdeaProjectWriter.AddMavenLibrary(project, "org.junit.jupiter:junit-jupiter:5.11.0", true));
        Assert.Throws<ArgumentException>(() => IdeaProjectWriter.AddMavenLibrary(project, "not-coordinates", true));

        // Sources and Javadoc are listed as IntelliJ lists them, beside the classes in the local repository.
        IdeaProjectLibrary gson = IdeaProjectWriter.AddMavenLibrary(project, "com.google.code.gson:gson:2.11.0", transitive: false, sources: true, javadoc: true);
        string written = File.ReadAllText(gson.File);
        Assert.Contains("<JAVADOC>\n      <root url=\"jar://$MAVEN_REPOSITORY$/com/google/code/gson/gson/2.11.0/gson-2.11.0-javadoc.jar!/\" />\n    </JAVADOC>", written, StringComparison.Ordinal);
        Assert.Contains("<SOURCES>\n      <root url=\"jar://$MAVEN_REPOSITORY$/com/google/code/gson/gson/2.11.0/gson-2.11.0-sources.jar!/\" />\n    </SOURCES>", written, StringComparison.Ordinal);
        Assert.Contains("include-transitive-deps=\"false\"", written, StringComparison.Ordinal);
        Assert.Equal(["jar://$MAVEN_REPOSITORY$/com/google/code/gson/gson/2.11.0/gson-2.11.0.jar!/"], IdeaProjectWriter.Libraries(project).Single(l => l.Name == gson.Name).Classes);
    }

    [Fact]
    public void AFolderIsMarkedExcludedAndBackAsIntelliJWritesIt()
    {
        string project = Directory.CreateDirectory(Path.Combine(root, "marks")).FullName;
        string iml = Path.Combine(project, "marks.iml");
        File.WriteAllText(iml, """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <content url="file://$MODULE_DIR$">
                  <sourceFolder url="file://$MODULE_DIR$/src" isTestSource="false" />
                </content>
                <orderEntry type="inheritedJdk" />
              </component>
            </module>
            """);
        string output = Directory.CreateDirectory(Path.Combine(project, "out")).FullName;
        string src = Path.Combine(project, "src");

        IdeaProjectWriter.SetSourceFolder(iml, output, "Excluded");
        Assert.Contains("<excludeFolder url=\"file://$MODULE_DIR$/out\" />", File.ReadAllText(iml), StringComparison.Ordinal);
        Assert.Contains(IdeaProjectWriter.SourceFolders(iml), f => PathNames.Same(f.Folder, output) && f.Kind == "Excluded");
        // Excluding a source folder takes its source mark off; marking it again takes the exclusion off.
        IdeaProjectWriter.SetSourceFolder(iml, src, "Excluded");
        Assert.DoesNotContain("<sourceFolder", File.ReadAllText(iml), StringComparison.Ordinal);
        IdeaProjectWriter.SetSourceFolder(iml, src, "Tests");
        Assert.Equal([(src, "Tests"), (output, "Excluded")], IdeaProjectWriter.SourceFolders(iml).Select(f => (f.Folder, f.Kind)));
        IdeaProjectWriter.SetSourceFolder(iml, output, null);
        Assert.DoesNotContain("excludeFolder", File.ReadAllText(iml), StringComparison.Ordinal);
    }

    [Fact]
    public void AnIntelliJProjectsSettingsAndOrderEntriesAreReadWithoutAWindow()
    {
        string project = Directory.CreateDirectory(Path.Combine(root, "idea")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".idea"));
        File.WriteAllText(Path.Combine(project, ".idea", "misc.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="ProjectRootManager" version="2" languageLevel="JDK_1_8" project-jdk-name="17" project-jdk-type="JavaSDK">
                <output url="file://$PROJECT_DIR$/out" />
              </component>
            </project>
            """);
        string iml = Path.Combine(project, "app.iml");
        File.WriteAllText(iml, """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <orderEntry type="inheritedJdk" />
                <orderEntry type="library" name="junit" level="project" scope="TEST" />
                <orderEntry type="module" module-name="core" />
                <orderEntry type="module-library">
                  <library name="local">
                    <CLASSES />
                  </library>
                </orderEntry>
              </component>
            </module>
            """);
        WorkspaceSnapshot snapshot = Snapshot(project, JvmBuildSystem.Idea, Module(project));

        Assert.Equal(new IdeaProjectSettings("17", 8, Path.Combine(project, "out")), IdeaProjectWriter.Settings(project));
        Assert.Equal(new[] { ("library", "junit", "TEST"), ("module", "core", "COMPILE"), ("module library", "local", "COMPILE") },
            IdeaProjectWriter.OrderEntries(iml).Select(e => (e.Type, e.Name, e.Scope)));
        Assert.Equal("17", JvmProjectStructure.ProjectJdkName(project, snapshot));
        Assert.Equal(8, JvmProjectStructure.LanguageLevel(project, snapshot));
        Assert.Equal(Path.Combine(project, "out"), JvmProjectStructure.OutputRoot(project, snapshot));
        Assert.True(JvmProjectStructure.IsIdea(project, snapshot));

        // The same reads through the module, and a write goes through the deep module too.
        string chosen = "test-jdk-" + Guid.NewGuid().ToString("N")[..6];
        JvmProjectStructure.ChooseProjectJdk(project, true, chosen, 21);
        Assert.Equal(new IdeaProjectSettings(chosen, 21, Path.Combine(project, "out")), IdeaProjectWriter.Settings(project));
    }

    [Fact]
    public void ModuleProblemsAreTypedSoEachCarriesWhatFixesIt()
    {
        JdkRequirement requirement = new("jdk-25", 25, null, JdkRequirement.Idea);
        JvmToolchain missing = new(null, null, null) { Requirement = requirement };
        JvmModule module = Module(root, toolchain: missing) with
        {
            AbsentLibraries = ["shared"],
            Problem = "path variable LIBS is not set; could not resolve com.example:thing:1.0",
        };

        IReadOnlyList<ProjectProblem> problems = JvmProjectStructure.ModuleProblems(module);

        Assert.Equal(requirement, problems.Single(p => p.Kind == ProjectProblemKind.MissingJdk).Requirement);
        Assert.Equal("shared", problems.Single(p => p.Kind == ProjectProblemKind.MissingLibrary).Library);
        ProjectProblem variable = problems.Single(p => p.Kind == ProjectProblemKind.PathVariable);
        Assert.Equal("LIBS", variable.PathVariable);
        Assert.Contains(problems, p => p.Kind == ProjectProblemKind.Import && p.Message.Contains("could not resolve", StringComparison.Ordinal));
        Assert.All(problems, p => Assert.Equal("app", p.Module));
        Assert.StartsWith("Module 'app': ", JvmProjectStructure.Describe(variable), StringComparison.Ordinal);
    }

    [Fact]
    public void ADependencyIsPlannedAndWrittenForEachBuildSystem()
    {
        // Maven: the module's pom is the file, the scope Maven's own, and the text gains the dependency.
        string maven = Directory.CreateDirectory(Path.Combine(root, "maven")).FullName;
        File.WriteAllText(Path.Combine(maven, "pom.xml"), "<project><modelVersion>4.0.0</modelVersion></project>");
        WorkspaceSnapshot mavenSnapshot = Snapshot(maven, JvmBuildSystem.Maven, Module(maven));
        DependencyAddition pom = JvmProjectStructure.PlanDependencyAddition(mavenSnapshot, "com.google.code.gson:gson:2.11.0", null, "TEST", transitive: true, sources: false, javadoc: false);
        Assert.Equal((JvmBuildSystem.Maven, "test", Path.Combine(maven, "pom.xml")), (pom.BuildSystem, pom.Scope, pom.File));
        string pomText = JvmProjectStructure.ApplyToBuildFile(pom, File.ReadAllText(pom.File));
        Assert.Contains("<artifactId>gson</artifactId>", pomText, StringComparison.Ordinal);
        Assert.Contains("<scope>test</scope>", pomText, StringComparison.Ordinal);

        // Gradle: the Kotlin DSL's file when it is there, its configuration, and the statement it writes.
        string gradle = Directory.CreateDirectory(Path.Combine(root, "gradle")).FullName;
        File.WriteAllText(Path.Combine(gradle, "build.gradle.kts"), "dependencies {\n}\n");
        WorkspaceSnapshot gradleSnapshot = Snapshot(gradle, JvmBuildSystem.Gradle, Module(gradle));
        DependencyAddition kts = JvmProjectStructure.PlanDependencyAddition(gradleSnapshot, "com.google.code.gson:gson:2.11.0", null, "TEST", transitive: false, sources: false, javadoc: false);
        Assert.Equal((JvmBuildSystem.Gradle, true, "testImplementation", Path.Combine(gradle, "build.gradle.kts")), (kts.BuildSystem, kts.KotlinDsl, kts.Scope, kts.File));
        string gradleText = JvmProjectStructure.ApplyToBuildFile(kts, File.ReadAllText(kts.File));
        Assert.Contains("testImplementation(\"com.google.code.gson:gson:2.11.0\") { isTransitive = false }", gradleText, StringComparison.Ordinal);

        // IntelliJ: the library is the project's and each module takes an entry for it.
        string idea = Directory.CreateDirectory(Path.Combine(root, "idea-project")).FullName;
        Directory.CreateDirectory(Path.Combine(idea, ".idea"));
        string appIml = Path.Combine(idea, "app.iml");
        File.WriteAllText(appIml, """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <orderEntry type="inheritedJdk" />
              </component>
            </module>
            """);
        WorkspaceSnapshot ideaSnapshot = Snapshot(idea, JvmBuildSystem.Idea, Module(idea));
        DependencyAddition ideaPlan = JvmProjectStructure.PlanDependencyAddition(ideaSnapshot, "com.google.code.gson:gson:2.11.0", null, "RUNTIME", transitive: true, sources: false, javadoc: false);
        Assert.Equal((JvmBuildSystem.Idea, "RUNTIME"), (ideaPlan.BuildSystem, ideaPlan.Scope));
        IdeaProjectLibrary library = JvmProjectStructure.ApplyToIdea(idea, ideaPlan, [appIml]);
        Assert.Equal("com.google.code.gson:gson:2.11.0", library.MavenId);
        Assert.Contains(IdeaProjectWriter.OrderEntries(appIml), entry => (entry.Type, entry.Name, entry.Scope) == ("library", library.Name, "RUNTIME"));
        // Added again as it was written, the library is reused; asked for what it lacks, it is refused and no module changes.
        DependencyAddition same = JvmProjectStructure.PlanDependencyAddition(ideaSnapshot, "com.google.code.gson:gson:2.11.0", null, "RUNTIME", transitive: true, sources: false, javadoc: false);
        Assert.Equal(library.File, JvmProjectStructure.ApplyToIdea(idea, same, [appIml]).File);
        string imlBefore = File.ReadAllText(appIml);
        DependencyAddition withSources = JvmProjectStructure.PlanDependencyAddition(ideaSnapshot, "com.google.code.gson:gson:2.11.0", null, "COMPILE", transitive: true, sources: true, javadoc: false);
        Assert.Contains("has no sources", Assert.Throws<InvalidOperationException>(() => JvmProjectStructure.ApplyToIdea(idea, withSources, [appIml])).Message, StringComparison.Ordinal);
        DependencyAddition intransitive = JvmProjectStructure.PlanDependencyAddition(ideaSnapshot, "com.google.code.gson:gson:2.11.0", null, "COMPILE", transitive: false, sources: false, javadoc: false);
        Assert.Contains("takes its transitive dependencies", Assert.Throws<InvalidOperationException>(() => JvmProjectStructure.ApplyToIdea(idea, intransitive, [appIml])).Message, StringComparison.Ordinal);
        Assert.Equal(imlBefore, File.ReadAllText(appIml));
    }

    private static JvmModule Module(string root, string id = "app", JvmToolchain? toolchain = null) =>
        new(id, id, root, [], new JvmClasspath([], [], []), toolchain ?? NoToolchain, toolchain ?? NoToolchain, toolchain ?? NoToolchain, [], []);

    private static WorkspaceSnapshot Snapshot(string root, JvmBuildSystem build, params JvmModule[] modules) =>
        new(1, root, build, build == JvmBuildSystem.Idea ? Path.Combine(root, ".idea") : Path.Combine(root, build == JvmBuildSystem.Maven ? "pom.xml" : "build.gradle"), NoToolchain, modules);

    private static JvmToolchain NoToolchain => new(null, null, null);

    private JdkRegistry Isolated(string? file) => new(file, () => [], Path.Combine(root, "no-intellij"));

    private string FakeJdk(string name, string version, string vendor, bool sources = false)
    {
        string home = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\nIMPLEMENTOR=\"{vendor}\"\n");
        if (sources)
        {
            Directory.CreateDirectory(Path.Combine(home, "lib"));
            File.WriteAllText(Path.Combine(home, "lib", "src.zip"), string.Empty);
        }
        return home;
    }
}
