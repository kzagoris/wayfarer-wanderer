using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// Importing a workspace through the JVM project host: nothing starts before trust, the model of each fixture matches
/// what its build tool resolves (the fixture's expected-model.json), and the session keeps generations apart.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class WorkspaceImportTests
{
    public static TheoryData<string> Fixtures => ["maven", "gradle", "maven-layouts", "gradle-layouts", "idea/course", "idea/multi"];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task NothingStartsBeforeTrust(string fixture)
    {
        string root = Copy(fixture);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        MarkWrappers(root);
        int starts = 0;
        EventHandler<ChildStart> started = (_, _) => Interlocked.Increment(ref starts);
        ChildProcesses.Started += started;
        int hostsBefore = ProjectHosts.Current.Count;
        try
        {
            WorkspaceImportSession session = new(new ProjectHostImporter());
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.RefreshAsync(root, TestContext.Current.CancellationToken));
            Assert.Null(session.State.Current);
            Assert.Equal(0, starts);
            Assert.Equal(hostsBefore, ProjectHosts.Current.Count);
            Assert.Empty(Directory.EnumerateFiles(root, "wrapper-started.marker", SearchOption.AllDirectories));
        }
        finally
        {
            ChildProcesses.Started -= started;
            TestFolders.Delete(root);
        }
    }

    [Theory]
    [InlineData("maven-layouts", "3.9.11")]
    [InlineData("maven-layouts", "3.10.2")]
    public async Task TheModelIsWhatTheBuildToolResolves(string fixture, string maven)
    {
        string root = Copy(fixture);
        string wrapper = Path.Combine(root, ".mvn", "wrapper", "maven-wrapper.properties");
        string[] lines = [.. File.ReadAllLines(wrapper)
            .Where(line => maven == "3.9.11" || !line.StartsWith("distributionSha256Sum=", StringComparison.Ordinal))
            .Select(line => line.Replace("3.9.11", maven, StringComparison.Ordinal))];
        File.WriteAllLines(wrapper, lines);
        WorkspaceTrust.Trust(root);
        try
        {
            ProjectHostImporter importer = new();
            List<ImportProgress> progress = [];
            importer.Progress += progress.Add;
            WorkspaceSnapshot snapshot = await importer.ImportAsync(root, 7, TestContext.Current.CancellationToken);
            Assert.Equal(7, snapshot.Generation);
            ExpectedModel.Compare(Path.Combine(FixtureFolder(fixture), "expected-model.json"), root, snapshot);
            Assert.Equal(snapshot.Modules.Count, progress.Count);
            Assert.True(snapshot.ImportToolchain().LanguageVersion >= 17, "the import JDK is recorded");
            Assert.NotEmpty(snapshot.BuildInputs);
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>The build's own code is the project's too: buildSrc, and each included build once, however many include it.</summary>
    [Fact]
    public async Task BuildSrcAndEachIncludedBuildAreImportedOnce()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        void Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Write("settings.gradle.kts", "pluginManagement { includeBuild(\"logic\") }\nrootProject.name = \"outer\"\nincludeBuild(\"lib\")\n");
        Write("build.gradle", "plugins { id 'java' }\ntasks.register('made', Made)\n");
        Write("src/main/java/Outer.java", "class Outer { }\n");
        Write("buildSrc/src/main/java/Made.java", "public class Made extends org.gradle.api.DefaultTask { }\n");
        Write("logic/settings.gradle", "rootProject.name = 'logic'\n");
        Write("logic/build.gradle", "plugins { id 'java-gradle-plugin' }\n");
        Write("logic/src/main/java/Logic.java", "class Logic { }\n");
        Write("lib/settings.gradle", "includeBuild('../logic')\n");
        Write("lib/build.gradle", "plugins { id 'java' }\n");
        Write("lib/buildSrc/src/main/java/LibMade.java", "public class LibMade extends org.gradle.api.DefaultTask { }\n");
        Write("lib/src/main/java/Lib.java", "class Lib { }\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.Equal(["", "buildSrc", "lib", "lib/buildSrc", "logic"], snapshot.Modules.Select(module => Path.GetRelativePath(PathNames.Canonical(root), PathNames.Canonical(module.Root)).TrimStart('.').Replace('\\', '/')).Order(StringComparer.Ordinal));
            Assert.Equal(snapshot.Modules.Count, snapshot.Modules.Select(module => module.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            Assert.Equal(5, snapshot.Modules.Select(module => module.Key).Distinct().Count());
            // Each its own build, by its folder, though logic is reached from the root and from lib.
            Assert.All(snapshot.Modules, module => Assert.Equal((":", PathNames.Canonical(module.Root)), (module.Key.Path, module.Key.Build.Root)));
            Assert.Equal([":", ":buildSrc", ":lib", ":lib:buildSrc", ":logic"], snapshot.Builds.Select(build => build.Path).Order(StringComparer.Ordinal));
            JvmModule source = snapshot.Module("buildSrc")!;
            Assert.Contains(source.SourceSet("main")!.CompileClasspath, entry => Path.GetFileName(entry.Path).StartsWith("gradle-api", StringComparison.Ordinal));
            foreach (string module in new[] { source.Id, "lib:buildSrc" })
            {
                ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, module, "classes", []), cancellationToken: cancel);
                Assert.True(built.ExitCode == 0, string.Join("\n", built.Output.Select(line => line.Line)));
            }
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>Where a build allows parallel work its root is still read by itself: a task of the root's may make those of the other projects as it is made, as the Kotlin plugin's
    /// <c>rootPackageJson</c> does, and must not find them being made.</summary>
    [Fact]
    public async Task TheRootOfAParallelGradleBuildIsReadBeforeTheOthers()
    {
        string root = Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        void Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        const string during = "new File(rootDir, 'during.txt')";
        Write("gradle.properties", "org.gradle.parallel=true\norg.gradle.workers.max=4\n");
        Write("settings.gradle.kts", "include(\"one\", \"two\")\n");
        Write("build.gradle", $"plugins {{ id 'java' }}\ntasks.register('ofAll') {{ group = 'build'; {during}.text = ''; Thread.sleep(2000); {during}.delete() }}\n");
        foreach (string name in new[] { "one", "two" })
            Write(name + "/build.gradle", $"plugins {{ id 'java' }}\ntasks.register('own') {{ group = 'build'; for (int at = 0; at < 10; at++) {{ if ({during}.exists()) throw new GradleException('at once'); Thread.sleep(100) }} }}\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            Assert.Equal(3, snapshot.Modules.Count);
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>A project whose script fails is its own problem: the rest of the build is imported whole.</summary>
    [Fact]
    public async Task OneGradleProjectThatFailsLeavesTheOthersImported()
    {
        string root = Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        void Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Write("settings.gradle.kts", "include(\"good\", \"bad\", \"after\", \"worse\")\n");
        Write("good/build.gradle", "plugins { id 'java-library' }\n");
        Write("good/src/main/java/Good.java", "public class Good { }\n");
        Write("bad/build.gradle", "plugins { id 'java' }\nthrow new GradleException('the bad one is broken')\n");
        // Without its JDK nothing of it configures, and the window offers that JDK.
        Write("worse/build.gradle", "plugins { id 'java' }\njavaToolchains.compilerFor { languageVersion = JavaLanguageVersion.of(99) }.get()\n");
        Write("after/build.gradle", "plugins { id 'java' }\ndependencies { implementation project(':good') }\n");
        Write("after/src/main/java/After.java", "class After { }\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            Assert.Contains("the bad one is broken", snapshot.Module("bad")!.Problem, StringComparison.Ordinal);
            Assert.Empty(snapshot.Module("bad")!.SourceSets);
            Assert.Contains(snapshot.BuildInputs, input => PathNames.Same(input.Path, Path.Combine(root, "bad", "build.gradle")) && input.Length > 0);
            Assert.Equal([new MissingJdk("worse", new JdkRequirement(null, 99, null, JdkRequirement.GradleToolchain))], JdkEnvironment.Current.Missing(snapshot));
            Assert.Null(snapshot.Module("good")!.Problem);
            Assert.Null(snapshot.Module("after")!.Problem);
            Assert.Equal("good:main", Assert.Single(snapshot.Module("after")!.SourceSet("main")!.CompileClasspath).ModuleRef);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>A Maven module whose POM Maven refuses is its own problem, as a Gradle project's script is.</summary>
    [Fact]
    public async Task OneMavenModuleThatFailsLeavesTheOthersImported()
    {
        string root = Copy("maven");
        foreach (string folder in Directory.GetDirectories(root).Where(folder => Path.GetFileName(folder) != ".mvn")) Directory.Delete(folder, recursive: true);
        static string Pom(string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>" + body + "</project>";
        const string Parent = "<parent><groupId>g</groupId><artifactId>top</artifactId><version>1</version></parent>";
        void Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Write("pom.xml", Pom("<groupId>g</groupId><artifactId>top</artifactId><version>1</version><packaging>pom</packaging><modules><module>good</module><module>bad</module><module>after</module></modules>"));
        Write("good/pom.xml", Pom(Parent + "<artifactId>good</artifactId>"));
        Write("bad/pom.xml", Pom(Parent + "<artifactId>bad</artifactId><dependencies><dependency><groupId>x</groupId><artifactId>none</artifactId></dependency></dependencies>"));
        Write("after/pom.xml", Pom(Parent + "<artifactId>after</artifactId><dependencies><dependency><groupId>g</groupId><artifactId>good</artifactId><version>1</version></dependency></dependencies>"));
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            Assert.Contains("x:none:jar is missing", snapshot.Module("bad")!.Problem, StringComparison.Ordinal);
            Assert.Empty(snapshot.Module("bad")!.SourceSets);
            Assert.Null(snapshot.Module("good")!.Problem);
            Assert.Null(snapshot.Module("after")!.Problem);
            Assert.Equal("good:main", Assert.Single(snapshot.Module("after")!.SourceSet("main")!.CompileClasspath).ModuleRef);
            Assert.Contains(snapshot.BuildInputs, input => PathNames.Same(input.Path, Path.Combine(root, "bad", "pom.xml")));
            Assert.Equal(["after/pom.xml", "bad/pom.xml", "good/pom.xml", "pom.xml"], snapshot.Modules.Select(module => module.Key.Path).Order(StringComparer.Ordinal));
            Assert.Equal(new JvmSourceSetKey(snapshot.Module("good")!.Key, "main"), snapshot.Module("after")!.SourceSet("main")!.CompileClasspath[0].Target);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>Elasticsearch takes Gradle's warnings as errors: what Wayfarer tells Gradle must give it none, and reach a
    /// Gradle the build starts itself (Spring Framework).</summary>
    [Fact]
    public async Task TheJdksReachAGradleThatFailsOnWarningsAndOneItStarts()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        File.WriteAllText(Path.Combine(root, "gradle.properties"), "org.gradle.warning.mode=fail\n");
        File.WriteAllText(Path.Combine(root, "settings.gradle.kts"), "rootProject.name = \"strict\"\n");
        string sources = Path.Combine(root, "src", "main", "java");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "Strict.java"), "class Strict { }\n");
        // Gradle reads the paths, and warns of how it was told them, only where a toolchain is asked for.
        File.WriteAllText(Path.Combine(root, "build.gradle"), $$"""
            plugins { id 'java' }
            java { toolchain { languageVersion = JavaLanguageVersion.of({{JdkEnvironment.Current.FindTooling().Feature}}) } }
            def windows = System.getProperty('os.name').startsWith('Windows')
            def inner = tasks.register('inner', Exec) {
                workingDir = file('inner')
                commandLine(windows ? ['cmd', '/c', file('gradlew.bat').path, '-q', 'paths'] : ['bash', file('gradlew').path, '-q', 'paths'])
            }
            tasks.named('classes') { dependsOn inner }
            """);
        Directory.CreateDirectory(Path.Combine(root, "inner"));
        File.WriteAllText(Path.Combine(root, "inner", "settings.gradle"), "rootProject.name = 'inner'\n");
        File.WriteAllText(Path.Combine(root, "inner", "build.gradle"), """
            def said = providers.gradleProperty('org.gradle.java.installations.paths')
            tasks.register('paths') { doLast { println "inner sees ${said.orNull}" } }
            """);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.Null(Assert.Single(snapshot.Modules).Problem);
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            string output = string.Join("\n", built.Output.Select(line => line.Line));
            Assert.True(built.ExitCode == 0, output);
            Assert.All(JdkEnvironment.Current.All(), jdk => Assert.Contains(jdk.Home, output, StringComparison.Ordinal));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Theory]
    [InlineData("maven", JvmBuildSystem.Maven, "example.Main")]
    [InlineData("gradle", JvmBuildSystem.Gradle, "example.Service")]
    public async Task ImportsFixtureModulesAfterTrust(string fixture, JvmBuildSystem buildSystem, string main)
    {
        string root = Copy(fixture);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 12, TestContext.Current.CancellationToken);
            Assert.Equal(12, snapshot.Generation);
            Assert.Equal(buildSystem, snapshot.BuildSystem);
            Assert.All(snapshot.Modules, module => Assert.True(Directory.Exists(module.Root)));
            Assert.Contains(snapshot.Modules, module => module.SourceRoots.Count > 0);
            Assert.Contains(snapshot.Modules, module => module.Tasks.Contains("test", StringComparer.Ordinal));
            Assert.Contains(snapshot.MainClasses, candidate => candidate.ClassName == main);
            // The classpaths the reader left empty: every module with sources now has one.
            Assert.All(snapshot.Modules.Where(module => module.SourceSet("main") is not null), module => Assert.NotEmpty(module.Classpath.Runtime));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>What each set of a Gradle build sees, and what it does not: a test set of the build's own, a library for tests
    /// alone, an included build and its private library, Java beside Kotlin, and a release older than the JDK. A second
    /// import, a build that writes sources and a sibling that breaks leave each as it was.</summary>
    [Fact]
    public async Task EachGradleSetHasItsOwnContextWhateverIsBuiltOrBroken()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("gradle");
        WriteScopedGradle(root);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            JvmModule library = snapshot.Module("library")!, app = snapshot.Module("app")!;
            Assert.Equal([("integration", true), ("main", false), ("test", true)], library.SourceSets.Select(set => (set.Name, set.IsTest)));
            // In the order print-classpaths.gradle has of Gradle itself. An included build is compiled with by its classes and run by its jar.
            const string Kit = "tools:kit:main at tools/kit/build/libs/kit-1.jar";
            Assert.Equal(["tools:kit:main"], Uses(snapshot, library.SourceSet("main")!.CompileClasspath));
            Assert.Equal(["library:main", Kit, "org.apache.commons:commons-lang3:3.17.0"], Uses(snapshot, library.SourceSet("main")!.RuntimeClasspath));
            Assert.Equal(["library:main", "tools:kit:main", "org.apache.commons:commons-text:1.12.0", "org.apache.commons:commons-lang3:3.14.0"], Uses(snapshot, library.SourceSet("test")!.CompileClasspath));
            Assert.Equal(["tools:kit:main", "junit:junit:4.13.2", "org.hamcrest:hamcrest-core:1.3", "library:main"], Uses(snapshot, library.SourceSet("integration")!.CompileClasspath));
            Assert.Equal(["library:integration", Kit, "junit:junit:4.13.2", "org.apache.commons:commons-lang3:3.17.0", "org.hamcrest:hamcrest-core:1.3", "library:main"], Uses(snapshot, library.SourceSet("integration")!.RuntimeClasspath));

            // Compiled for 17 by the JDK the build asks for, which is newer.
            Assert.Equal(17, library.SourceSet("main")!.Compiler!.Release);
            Assert.Null(library.SourceSet("test")!.Compiler!.Release);
            Assert.Equal(JdkEnvironment.Current.FindTooling().Feature, JdkRelease.FeatureAt(library.CompileToolchain.Home!));

            Assert.Equal([JvmSourceKind.MainJava, JvmSourceKind.MainKotlin, JvmSourceKind.MainResources], app.SourceSet("main")!.Roots.Select(at => at.Kind));
            const string Stdlib = "org.jetbrains.kotlin:kotlin-stdlib:2.4.20", Annotations = "org.jetbrains:annotations:13.0";
            Assert.Equal([Stdlib, "library:main", Annotations], Uses(snapshot, app.SourceSet("main")!.CompileClasspath));
            Assert.Equal(["app:main", Stdlib, "library:main", Annotations, Kit, "org.apache.commons:commons-lang3:3.17.0"], Uses(snapshot, app.SourceSet("main")!.RuntimeClasspath));

            // The folder a task writes to is the build's from the start, and the Java server's once it is there.
            string generated = Path.Combine(root, "library", "build", "generated", "sources", "version", "java");
            Assert.Contains(library.SourceSet("main")!.Roots, at => at.Kind == JvmSourceKind.Generated && PathNames.Same(at.Path, generated));
            Assert.Equal([":library:writeVersion"], Assert.Single(library.SourceSet("main")!.Generators).Producers);
            IReadOnlyList<string> contexts = EffectiveContexts.Of(snapshot);
            JdtProject Java() => JdtWorkspaceModels.Projects(snapshot).Single(project => project.Set == "library:main");
            Assert.DoesNotContain(Java().Roots, at => PathNames.Same(at.Path, generated));
            IReadOnlyList<string> Said(WorkspaceSnapshot of, bool written) => EffectiveContexts.Of(root, [.. JdtWorkspaceModels.Projects(of)
                .Select(project => written ? project : project with { Roots = [.. project.Roots.Where(at => !PathNames.Same(at.Path, generated))] })]);
            IReadOnlyList<string> projects = Said(snapshot, written: true);
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "library", "classes", []), cancellationToken: cancel);
            Assert.True(built.ExitCode == 0, string.Join("\n", built.Output.Select(line => line.Line)));
            Assert.True(Assert.Single(Java().Roots, at => PathNames.Same(at.Path, generated)).Generated);
            WorkspaceSnapshot again = await new ProjectHostImporter().ImportAsync(root, 2, cancel);
            EffectiveContexts.Same(contexts, EffectiveContexts.Of(again));
            // The Java server's projects gain that folder and nothing else, and are the same of either import.
            EffectiveContexts.Same(projects, Said(snapshot, written: false));
            EffectiveContexts.Same(Said(snapshot, written: true), Said(again, written: true));

            await File.WriteAllTextAsync(Path.Combine(root, "spare", "build.gradle"), "throw new GradleException('the spare one is broken')\n", cancel);
            WorkspaceSnapshot broken = await new ProjectHostImporter().ImportAsync(root, 3, cancel);
            Assert.Contains("the spare one is broken", broken.Module("spare")!.Problem, StringComparison.Ordinal);
            Assert.Empty(broken.Module("spare")!.SourceSets);
            EffectiveContexts.Same(Without(again, "spare"), Without(broken, "spare"));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>What a set uses of an included build is that build's, its root project no less than another, wherever its
    /// folder lies.</summary>
    [Fact]
    public async Task TheRootOfANestedIncludedBuildIsThatBuilds()
    {
        string root = Copy("gradle");
        foreach (string module in new[] { "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        Write(root, "settings.gradle.kts", "rootProject.name = \"outer\"\ninclude(\"library\")\nincludeBuild(\"tools\")\n");
        Write(root, "library/build.gradle", "plugins { id 'java-library' }\ndependencies { implementation 'example:tools:1' }\n");
        Write(root, "tools/settings.gradle", "rootProject.name = 'tools'\n");
        Write(root, "tools/build.gradle", "plugins { id 'java-library' }\ngroup = 'example'\nversion = '1'\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            Assert.NotNull(snapshot.Module("tools")!.SourceSet("main"));
            Assert.Equal(["tools:main"], Uses(snapshot, snapshot.Module("library")!.SourceSet("main")!.CompileClasspath));
            JvmModuleKey library = snapshot.Module("library")!.Key, tools = snapshot.Module("tools")!.Key;
            Assert.Equal((":library", ":"), (library.Path, tools.Path));
            Assert.NotEqual(library.Build, tools.Build);

            // Named anew as a project of the build that includes it is, and listed after another: still the one the library uses.
            Write(root, "settings.gradle.kts", "rootProject.name = \"outer\"\nincludeBuild(\"first\")\ninclude(\"renamed\", \"library\")\nproject(\":renamed\").projectDir = file(\"own\")\nincludeBuild(\"tools\")\n");
            Write(root, "own/build.gradle", "plugins { id 'java-library' }\n");
            Write(root, "first/settings.gradle", "rootProject.name = 'first'\n");
            Write(root, "tools/settings.gradle", "rootProject.name = 'renamed'\n");
            Write(root, "library/build.gradle", "plugins { id 'java-library' }\ndependencies { implementation 'example:renamed:1' }\n");
            WorkspaceSnapshot again = await new ProjectHostImporter().ImportAsync(root, 2, TestContext.Current.CancellationToken);
            Assert.Equal(library, again.Module("library")!.Key);
            Assert.Equal([new JvmModuleKey(library.Build, ":renamed"), tools], again.Modules.Where(module => module.Id == "renamed").Select(module => module.Key));
            Assert.All(again.Module("library")!.SourceSet("main")!.CompileClasspath, entry => Assert.Equal(new(tools, "main"), entry.Target));
            Assert.NotEmpty(again.Module("library")!.SourceSet("main")!.CompileClasspath);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>The same of a Maven build, and of a profile: its library goes as it is turned off and no other with it.</summary>
    [Fact]
    public async Task EachMavenSetHasItsOwnContextWhateverIsBuiltTurnedOffOrBroken()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("maven");
        WriteScopedMaven(root);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            JvmModule library = snapshot.Module("library")!, app = snapshot.Module("app")!;
            Assert.Equal([JvmSourceKind.MainJava, JvmSourceKind.MainKotlin, JvmSourceKind.MainResources], library.SourceSet("main")!.Roots.Select(at => at.Kind));
            Assert.Equal(["inject"], app.ActiveProfiles);
            Assert.Empty(library.ActiveProfiles);
            string[] kotlin = ["org.jetbrains.kotlin:kotlin-stdlib:2.2.20", "org.jetbrains:annotations:13.0"], junit = ["junit:junit:4.13.2", "org.hamcrest:hamcrest-core:1.3"];
            Assert.Equal(kotlin, Uses(snapshot, library.SourceSet("main")!.CompileClasspath));
            Assert.Equal(["library:main", .. kotlin, "org.apache.commons:commons-exec:1.3", "javax.inject:javax.inject:1"], Uses(snapshot, app.SourceSet("main")!.CompileClasspath));
            Assert.Equal(["app:main", "library:main", .. kotlin, "org.apache.commons:commons-lang3:3.17.0", "javax.inject:javax.inject:1"], Uses(snapshot, app.SourceSet("main")!.RuntimeClasspath));
            Assert.Equal(["app:main", "library:main", .. kotlin, "org.apache.commons:commons-exec:1.3", "org.apache.commons:commons-lang3:3.17.0", .. junit, "javax.inject:javax.inject:1"], Uses(snapshot, app.SourceSet("test")!.CompileClasspath));
            Assert.Equal(17, app.SourceSet("main")!.Compiler!.Release);
            Assert.True(JdkRelease.FeatureAt(app.CompileToolchain.Home!) > 17, "the JDK that compiles it is newer than its release");

            // Off, it takes its library with it, and nothing else.
            ProjectJdk.WriteMavenProfiles(root, ["-inject"]);
            WorkspaceSnapshot off = await new ProjectHostImporter().ImportAsync(root, 2, cancel);
            JvmModule without = off.Module("app")!;
            Assert.Empty(without.ActiveProfiles);
            foreach (string set in new[] { "main", "test" })
                Assert.Equal(Uses(snapshot, app.SourceSet(set)!.RuntimeClasspath).Where(use => use != "javax.inject:javax.inject:1"), Uses(off, without.SourceSet(set)!.RuntimeClasspath));
            ProjectJdk.WriteMavenProfiles(root, []);

            string generated = Path.Combine(root, "app", "target", "generated-sources", "version");
            JdtProject Java() => JdtWorkspaceModels.Projects(snapshot).Single(project => project.Set == "app:main");
            Assert.DoesNotContain(Java().Roots, at => PathNames.Same(at.Path, generated));
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "app", "classes", []), cancellationToken: cancel);
            Assert.True(built.ExitCode == 0, string.Join("\n", built.Output.Select(line => line.Line)));
            Assert.Single(Java().Roots, at => PathNames.Same(at.Path, generated));
            // The import takes in the folders it finds in generated-sources, here the one Maven's compiler makes in each module
            // it compiles, whether or not a processor writes to it; a build changes nothing else of it.
            WorkspaceSnapshot again = await new ProjectHostImporter().ImportAsync(root, 3, cancel);
            string[] folders = ["library/target/generated-sources/annotations", "app/target/generated-sources/annotations"];
            Assert.Empty(Generated(snapshot));
            Assert.Equal([("library:main", folders[0]), ("app:main", folders[1])], Generated(again));
            EffectiveContexts.Same(EffectiveContexts.Of(snapshot), EffectiveContexts.Of(WithoutRoots(again, folders)));
            EffectiveContexts.Same(EffectiveContexts.Of(root, JdtWorkspaceModels.Projects(snapshot)), EffectiveContexts.Of(root, JdtWorkspaceModels.Projects(again)));

            await File.WriteAllTextAsync(Path.Combine(root, "spare", "pom.xml"), ScopedPom("spare", "<dependencies><dependency><groupId>x</groupId><artifactId>none</artifactId></dependency></dependencies>"), cancel);
            WorkspaceSnapshot broken = await new ProjectHostImporter().ImportAsync(root, 4, cancel);
            Assert.Contains("x:none:jar is missing", broken.Module("spare")!.Problem, StringComparison.Ordinal);
            Assert.Empty(broken.Module("spare")!.SourceSets);
            EffectiveContexts.Same(Without(again, "spare"), Without(broken, "spare"));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>A profile the project turns on (<c>.wayfarer/project.json</c>, Maven's <c>-P</c>) brings its library to the import
    /// as it does to a build.</summary>
    [Fact]
    public async Task AMavenProfileTurnedOnIsActiveInTheImport()
    {
        string root = Copy("maven");
        WriteScopedMaven(root);
        ProjectJdk.WriteMavenProfiles(root, ["spelled"]);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule app = snapshot.Module("app")!;
            Assert.Contains("spelled", app.ActiveProfiles);
            Assert.Contains("org.apache.commons:commons-text:1.12.0", Uses(snapshot, app.SourceSet("main")!.CompileClasspath));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>A source folder a plugin adds below <c>target</c> is generated, as one in Gradle's build folder is.</summary>
    [Fact(Skip = "The import has such a folder as the project's own sources. See docs/todo.md, \"Maven import: generated folders, and modules beside an unreadable POM\".")]
    public async Task ASourceFolderMavenAddsInItsBuildFolderIsGenerated()
    {
        string root = Copy("maven");
        WriteScopedMaven(root);
        WorkspaceTrust.Trust(root);
        try
        {
            JvmModule app = (await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken)).Module("app")!;
            string generated = Path.Combine(root, "app", "target", "generated-sources", "version");
            Assert.Equal(JvmSourceKind.Generated, Assert.Single(app.SourceSet("main")!.Roots, at => PathNames.Same(at.Path, generated)).Kind);
            Assert.Equal(JvmSourceKind.MainJava, Assert.Single(app.SourceSet("main")!.Roots, at => PathNames.Same(at.Path, Path.Combine(root, "app", "src", "main", "java"))).Kind);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>Two IntelliJ modules of one name are each chosen, built and changed by where they lie. The name alone, as a
    /// configuration saved while there was one has it, chooses neither and says which there are.</summary>
    [Fact]
    public async Task IntelliJModulesOfOneNameAreChosenByWhereTheyLie()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("idea/multi");
        string modules = Path.Combine(root, ".idea", "modules.xml"), text = await File.ReadAllTextAsync(modules, cancel);
        string iml = await File.ReadAllTextAsync(Path.Combine(root, "core", "core.iml"), cancel);
        foreach (string at in new[] { "one", "two" })
        {
            Write(root, $"{at}/util.iml", iml);
            Write(root, $"{at}/src/{at}/Main.java", $"package {at};\n\npublic class Main {{ public static void main(String[] args) {{ }} }}\n");
            text = text.Replace("</modules>", $"<module fileurl=\"file://$PROJECT_DIR$/{at}/util.iml\" filepath=\"$PROJECT_DIR$/{at}/util.iml\" /></modules>", StringComparison.Ordinal);
        }
        await File.WriteAllTextAsync(modules, text, cancel);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.Equal(["app", "core", "one/util.iml", "two/util.iml"], snapshot.Modules.Select(module => module.Id).Order(StringComparer.Ordinal));
            Assert.Null(snapshot.Module("util"));
            const string Candidates = "2 modules have that name: one/util.iml, two/util.iml.";
            Assert.Contains(Candidates, Assert.Throws<ArgumentException>(() => JvmProjectStructure.TargetModules(snapshot, "util", allWhenNull: true)).Message, StringComparison.Ordinal);
            JvmLaunchConfiguration saved = new() { Name = "Main", Module = "util", MainClass = "two.Main" };
            InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => new JvmLaunch().PrepareAsync(snapshot, saved, cancellationToken: cancel));
            Assert.Contains(Candidates, refused.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<InvalidDataException>(() => new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "util", "classes", []), cancellationToken: cancel));

            JvmModule two = Assert.Single(JvmProjectStructure.TargetModules(snapshot, "two/util.iml", allWhenNull: true));
            Assert.Equal(("util", Path.Combine(two.Root, "util.iml")), (two.Name, JvmProjectStructure.ImlOf(two)));
            Assert.True(File.Exists(JvmProjectStructure.ImlOf(two)));
            Assert.Equal(["two.Main"], two.MainClasses.Select(main => main.ClassName));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>What a Maven module uses of the build is a module of the version it asks for, and none where two are of one
    /// version; an execution of the compiler may be called as the module's own sets are.</summary>
    [Fact]
    public async Task AMavenModuleIsTheOneOfTheVersionAskedFor()
    {
        string root = Copy("maven");
        foreach (string folder in Directory.GetDirectories(root).Where(folder => Path.GetFileName(folder) != ".mvn")) Directory.Delete(folder, recursive: true);
        static string Pom(string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>" + body + "</project>";
        static string Uses(params string[] versions) => "<dependencies>" + string.Concat(versions.Select(used => used.Split(':')).Select(used =>
            $"<dependency><groupId>g</groupId><artifactId>{used[0]}</artifactId><version>{used[1]}</version></dependency>")) + "</dependencies>";
        static string Execution(string name) => $"<execution><id>{name}</id><goals><goal>compile</goal></goals><configuration><compileSourceRoots>"
            + $"<compileSourceRoot>${{project.basedir}}/{name}</compileSourceRoot></compileSourceRoots></configuration></execution>";
        Write(root, "pom.xml", Pom("<groupId>g</groupId><artifactId>top</artifactId><version>1</version><packaging>pom</packaging><modules>"
            + string.Concat(new[] { "good", "one", "two", "app", "older" }.Select(module => $"<module>{module}</module>")) + "</modules>"));
        Write(root, "good/pom.xml", Pom("<groupId>g</groupId><artifactId>good</artifactId><version>1</version>"));
        foreach (string same in new[] { "one", "two" }) Write(root, same + "/pom.xml", Pom("<groupId>g</groupId><artifactId>same</artifactId><version>1</version>"));
        Write(root, "app/pom.xml", Pom("<groupId>g</groupId><artifactId>app</artifactId><version>1</version>" + Uses("good:1", "same:1") + "<build><plugins><plugin><artifactId>maven-compiler-plugin</artifactId><executions>"
            + Execution("main") + Execution("execution-main") + "</executions></plugin></plugins></build>"));
        Write(root, "older/pom.xml", Pom("<groupId>g</groupId><artifactId>older</artifactId><version>1</version>" + Uses("good:0.9")));
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule app = snapshot.Module("app")!, good = snapshot.Module("good")!, older = snapshot.Module("older")!;
            Assert.Equal(["app:main", "app:test", "app:main", "app:execution-main"], app.SourceSets.Select(set => set.Id));
            Assert.Equal(["main", "test", "execution:main", "execution:execution-main"], app.SourceSets.Select(set => set.Key.Name));
            JvmSourceSet main = app.SourceSet("main")!;
            const string Why = "2 modules of the build are g:same:1: one/pom.xml, two/pom.xml";
            Assert.Equal([new JvmSourceSetKey(good.Key, "main")], main.CompileClasspath.Select(entry => entry.Target));
            Assert.Equal([new JvmUnresolvedEntry("compile", "g:same:1", Why), new JvmUnresolvedEntry("runtime", "g:same:1", Why)], main.Unresolved);
            Assert.DoesNotContain(main.CompileClasspath.Concat(main.RuntimeClasspath), entry => entry.Path.Contains(Path.Combine(root, "one"), PathNames.Comparison) || entry.Path.Contains(Path.Combine(root, "two"), PathNames.Comparison));
            Assert.Equal([("good", good.Key, null), ("g:same:1", null, Why)], app.Siblings.Select(sibling => (sibling.Module, sibling.Target, sibling.Unresolved)));

            // Another version of a module of the build is the repository's, which has none of this one.
            Assert.Empty(older.Siblings);
            Assert.Empty(older.SourceSet("main")!.CompileClasspath);
            Assert.Contains("good:jar:0.9", older.Problem, StringComparison.Ordinal);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AnIntelliJLibraryIsWhereItsScopePutsIt()
    {
        string root = Copy("idea/multi");
        await WriteScopedIdeaAsync(root);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule app = snapshot.Module("app")!;
            Assert.Null(app.Problem);
            Assert.Equal(["core:main", "lib/all.jar", "lib/provided.jar"], Uses(snapshot, app.SourceSet("main")!.CompileClasspath));
            Assert.Equal(["app:main", "core:main", "lib/all.jar", "lib/runtime.jar"], Uses(snapshot, app.SourceSet("main")!.RuntimeClasspath));
            Assert.Equal(["app:main", "core:main", "lib/all.jar", "lib/test.jar", "lib/provided.jar"], Uses(snapshot, app.SourceSet("test")!.CompileClasspath));
            Assert.Equal(["app:test", "app:main", "core:main", "lib/all.jar", "lib/test.jar", "lib/runtime.jar", "lib/provided.jar"], Uses(snapshot, app.SourceSet("test")!.RuntimeClasspath));
            // The language level is what javac compiles for, whatever JDK the project names.
            Assert.Equal(17, app.SourceSet("main")!.Compiler!.Release);
            EffectiveContexts.Same(EffectiveContexts.Of(snapshot), EffectiveContexts.Of(await new ProjectHostImporter().ImportAsync(root, 2, TestContext.Current.CancellationToken)));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>IntelliJ compiles and runs a module's tests with the test classes of the modules it depends on, and its main
    /// code with none of them.</summary>
    [Fact(Skip = "The import leaves out the test classes of the modules a module depends on. See docs/todo.md, \"IntelliJ projects: tests that use another module's tests\".")]
    public async Task AnIntelliJModulesTestsSeeTheTestsOfTheModulesItUses()
    {
        string root = Copy("idea/multi");
        await WriteScopedIdeaAsync(root);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule app = snapshot.Module("app")!;
            Assert.DoesNotContain(app.SourceSet("main")!.CompileClasspath, entry => entry.ModuleRef == "core:test");
            Assert.DoesNotContain(app.SourceSet("main")!.RuntimeClasspath, entry => entry.ModuleRef == "core:test");
            Assert.Contains("core:test", Uses(snapshot, app.SourceSet("test")!.CompileClasspath));
            Assert.Contains("core:test", Uses(snapshot, app.SourceSet("test")!.RuntimeClasspath));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AMissingWrapperNamesWhatToDo()
    {
        string root = Copy("maven-layouts");
        File.Delete(Path.Combine(root, "mvnw"));
        File.Delete(Path.Combine(root, "mvnw.cmd"));
        WorkspaceTrust.Trust(root);
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            // No wrapper and, with PATH emptied for the host, no Maven installation either.
            ProjectHosts.Options = ProjectHostOptions.Default with { Environment = new Dictionary<string, string> { ["PATH"] = string.Empty } };
            await ProjectHosts.EndServingAsync(root, "a new host with an empty PATH");
            await EndAllHostsAsync();
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(
                () => new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken));
            Assert.Contains("has no Maven wrapper", failed.Reason, StringComparison.Ordinal);
            Assert.Contains("Settings", failed.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("Passenger", failed.Reason, StringComparison.Ordinal);
        }
        finally
        {
            ProjectHosts.Options = ProjectHostOptions.Default;
            await EndAllHostsAsync();
            Environment.SetEnvironmentVariable("PATH", path);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AnAbsentToolingJvmFailsTheImportWithItsRecovery()
    {
        string root = Copy("maven-layouts");
        WorkspaceTrust.Trust(root);
        Func<ToolingJvm> before = ProjectHosts.FindJvm;
        try
        {
            ProjectHosts.FindJvm = () => JdkEnvironment.Current.FindTooling(minimum: 999);
            await EndAllHostsAsync();
            WorkspaceImportSession session = new(new ProjectHostImporter());
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => session.RefreshAsync(root, TestContext.Current.CancellationToken));
            Assert.Contains("needs Java 999 or later", failed.Reason, StringComparison.Ordinal);
            Assert.Contains("Settings", failed.Reason, StringComparison.Ordinal);
            Assert.Null(session.State.Current);
        }
        finally
        {
            ProjectHosts.FindJvm = before;
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AFailedImportKeepsTheLastGoodSnapshotStaleAndARepairRestoresIt()
    {
        string root = Copy("maven-layouts");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
            ProjectHostImporter importer = new();
            CachedWorkspaceModel Kept() => WorkspaceModelCache.Read(cache, root, system => importer.SettingsOf(root, system))!;
            using WorkspaceImportSession session = new(importer, cache);
            WorkspaceSnapshot good = (await session.RefreshAsync(root, TestContext.Current.CancellationToken))!;
            // One module's file half edited: the module stays as it was, and its problem is said.
            string core = Path.Combine(root, "core", "pom.xml");
            string coreText = await File.ReadAllTextAsync(core, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(core, coreText.Replace("</project>", "<broken>", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            WorkspaceSnapshot partly = (await session.RefreshAsync(root, TestContext.Current.CancellationToken))!;
            Assert.NotNull(partly.Module("core")!.Problem);
            foreach (JvmModule module in good.Modules)
            {
                Assert.Equal(module.SourceSets.Select(set => set.Id), partly.Module(module.Id)!.SourceSets.Select(set => set.Id));
                Assert.Equal(module.SourceSets.SelectMany(set => set.CompileClasspath), partly.Module(module.Id)!.SourceSets.SelectMany(set => set.CompileClasspath));
            }
            // Kept as it was accepted, and not taken for a model that stands though no file has changed since.
            EffectiveContexts.Same(EffectiveContexts.Of(partly), EffectiveContexts.Of(Kept().Snapshot));
            Assert.Equal(partly.Retained, Kept().Snapshot.Retained);
            Assert.All(partly.BuildInputs, input => Assert.True(WorkspaceModelCache.Stands(input)));
            Assert.False(Kept().Current);
            await File.WriteAllTextAsync(core, coreText, TestContext.Current.CancellationToken);
            good = (await session.RefreshAsync(root, TestContext.Current.CancellationToken))!;
            Assert.All(good.Modules, module => Assert.Null(module.Problem));

            string pom = Path.Combine(root, "pom.xml");
            string text = await File.ReadAllTextAsync(pom, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(pom, text.Replace("</project>", "<broken>", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => session.RefreshAsync(root, TestContext.Current.CancellationToken));
            Assert.Contains("pom.xml", failed.Reason, StringComparison.Ordinal);
            Assert.Same(good, session.State.Current);
            Assert.True(session.State.IsStale);
            await File.WriteAllTextAsync(pom, text, TestContext.Current.CancellationToken);
            WorkspaceSnapshot repaired = (await session.RefreshAsync(root, TestContext.Current.CancellationToken))!;
            Assert.Same(repaired, session.State.Current);
            Assert.False(session.State.IsStale);

            // It stands for as long as what was chosen for it does.
            EffectiveContexts.Same(EffectiveContexts.Of(repaired), EffectiveContexts.Of(Kept().Snapshot));
            Assert.True(Kept().Current);
            ProjectJdk.WriteMavenProfiles(root, ["another"]);
            Assert.False(Kept().Current);
            ProjectJdk.WriteMavenProfiles(root, []);
            Assert.True(Kept().Current);
            ProjectJdk.Write(root, new JdkRequirement(null, 21, null));
            Assert.False(Kept().Current);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AModuleWhoseDependencyDoesNotResolveCarriesItsProblem()
    {
        string root = Copy("maven-layouts");
        WorkspaceTrust.Trust(root);
        try
        {
            string pom = Path.Combine(root, "app", "pom.xml");
            string text = await File.ReadAllTextAsync(pom, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(pom, text.Replace("<dependencies>",
                "<dependencies><dependency><groupId>org.example.absent</groupId><artifactId>nowhere</artifactId><version>0.0.1</version></dependency>",
                StringComparison.Ordinal), TestContext.Current.CancellationToken);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule app = snapshot.Module("app")!;
            Assert.Contains("org.example.absent:nowhere", app.Problem, StringComparison.Ordinal);
            Assert.Null(snapshot.Module("core")!.Problem);
            Assert.Contains(app.Classpath.Runtime, path => path.Contains("commons-lang3", StringComparison.Ordinal));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AnIntelliJProjectOfSeveralModulesImportsAndCompilesInDependencyOrder()
    {
        string root = Copy("idea/multi");
        WorkspaceTrust.Trust(root);
        try
        {
            // The project names a JDK of this machine that compiles release 17.
            Jdk? jdk = JdkEnvironment.Current.Registry.All().Where(candidate => candidate.Feature >= 17).OrderBy(candidate => candidate.Feature).FirstOrDefault();
            Assert.SkipWhen(jdk is null, "No JDK 17 or later here to compile with.");
            string misc = Path.Combine(root, ".idea", "misc.xml");
            await File.WriteAllTextAsync(misc, (await File.ReadAllTextAsync(misc, TestContext.Current.CancellationToken))
                .Replace("project-jdk-name=\"17\"", $"project-jdk-name=\"{jdk!.Name}\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            Assert.Equal(["app", "core"], snapshot.Modules.Select(module => module.Id));
            JvmModule app = snapshot.Module("app")!;
            string coreClasses = Path.Combine(root, "out", "production", "core");
            Assert.Equal([coreClasses], app.Classpath.Compile);
            Assert.Contains(coreClasses, app.Classpath.Runtime);
            Assert.Equal(["core", "app"], IdeaJvmBuildAdapter.CompileOrder(snapshot, app).Select(module => module.Id));
            IReadOnlyList<JdtProject> java = JdtWorkspaceModels.Projects(snapshot);
            Assert.Equal([Path.Combine(root, "app", "src"), Path.Combine(root, "core", "src")], java.SelectMany(project => project.Roots).Select(source => source.Path));
            Assert.Equal([java.Single(project => project.Module == "core").Name], java.Single(project => project.Module == "app").Entries.Select(entry => entry.Project));
            Assert.NotNull(app.CompileToolchain.Home);

            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "app", "classes", []), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, built.Output.Select(line => line.Line)));
            Assert.True(File.Exists(Path.Combine(coreClasses, "example", "core", "Greeting.class")));
            Assert.True(File.Exists(Path.Combine(root, "out", "production", "app", "example", "app", "Main.class")));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AnIntelliJModuleNamingAnAbsentJdkIsAMissingRequirement()
    {
        string root = Copy("idea/course");
        WorkspaceTrust.Trust(root);
        try
        {
            // The release the name carries is the feature asked for when the name is not in the table, even over a
            // lower language level (JDK_25 in misc.xml): one above any JDK here.
            int absent = Math.Max(Environment.Version.Major, JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max()) + 40;
            string iml = Path.Combine(root, "Course.iml");
            await File.WriteAllTextAsync(iml, (await File.ReadAllTextAsync(iml, TestContext.Current.CancellationToken))
                .Replace("<orderEntry type=\"inheritedJdk\" />", $"<orderEntry type=\"jdk\" jdkName=\"nowhere-jdk-{absent}\" jdkType=\"JavaSDK\" />", StringComparison.Ordinal),
                TestContext.Current.CancellationToken);

            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule module = Assert.Single(snapshot.Modules);
            Assert.True(module.CompileToolchain.Missing);
            Assert.Equal(25, module.CompileToolchain.LanguageVersion);
            Assert.Equal(new JdkRequirement($"nowhere-jdk-{absent}", absent, null, JdkRequirement.Idea), module.CompileToolchain.Requirement);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task OneHostServesTwoWorkspacesAndEndsWithTheLast()
    {
        string first = Copy("maven-layouts");
        string second = Copy("maven-layouts");
        WorkspaceTrust.Trust(first);
        WorkspaceTrust.Trust(second);
        try
        {
            await EndAllHostsAsync();
            JvmProjectHost one = await ProjectHosts.ForAsync(first, TestContext.Current.CancellationToken);
            JvmProjectHost two = await ProjectHosts.ForAsync(second, TestContext.Current.CancellationToken);
            Assert.Same(one, two);
            await ProjectHosts.ReleaseAsync(first);
            Assert.False(one.HasExited);
            await ProjectHosts.ReleaseAsync(second);
            Assert.True(one.HasExited);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(first));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(second));
            TestFolders.Delete(first);
            TestFolders.Delete(second);
        }
    }

    /// <summary>Two sessions on one folder each hold it, however often they import: the host ends with the last, and not with a release
    /// by whoever holds nothing.</summary>
    [Fact]
    public async Task AHostServesAFolderUntilItsLastLeaseIsGivenUp()
    {
        string root = Copy("maven-layouts");
        WorkspaceTrust.Trust(root);
        try
        {
            await EndAllHostsAsync();
            ProjectHosts.HostLease first = ProjectHosts.Lease(root), second = ProjectHosts.Lease(root);
            JvmProjectHost host = await ProjectHosts.ForAsync(root, TestContext.Current.CancellationToken);
            Assert.Same(host, await ProjectHosts.ForAsync(root, TestContext.Current.CancellationToken));
            await first.DisposeAsync();
            await first.DisposeAsync();
            await ProjectHosts.ReleaseAsync(root);
            Assert.False(host.HasExited);
            Assert.Equal([root], host.ServedFolders);
            await second.DisposeAsync();
            Assert.True(host.HasExited);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>A folder with no build is refused in the host's words, asked for once. With a build linked in it the host is asked for that
    /// one alone.</summary>
    [Fact]
    public async Task AFolderWithNoBuildIsRefusedUntilOneIsLinkedInIt()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer-no-build-"), state = TestFolders.Create("wayfarer-no-build-state-"), folder = LinkAdmission.Folder(root);
        Directory.Move(Copy("maven-layouts"), Path.Combine(root, "a"));
        WorkspaceTrust.Trust(root);
        System.Collections.Concurrent.ConcurrentQueue<string> asked = [];
        LinkedImports imports = new(root, () => new Heard(new ProjectHostImporter(), asked), Path.Combine(state, WorkspaceModelCache.FileName));
        try
        {
            ProjectHostFailed refused = await Assert.ThrowsAsync<ProjectHostFailed>(() => imports.OpenAsync(cancel));
            Assert.Equal(folder + " has no Maven build (pom.xml), no Gradle build (settings.gradle or build.gradle) and no IntelliJ module file (.iml).", refused.Message);
            Assert.Equal([folder], asked.Select(LinkAdmission.Folder), PathNames.Comparer);
            Assert.False(imports.IsContainer);

            Assert.Null((await imports.LinkAsync(Path.Combine(root, "a"), null, cancel)).Refusal);
            await Wait.UntilAsync(() => imports.View.At(1) is not null, limit: TimeSpan.FromMinutes(3));
            Assert.Equal(SliceState.Current, imports.View.At(1)!.Health.State);
            Assert.NotEmpty(imports.View.At(1)!.Snapshot!.Modules);
            Assert.Null(await imports.ImportAsync(cancel));
            Assert.True(imports.IsContainer);
            Assert.Equal([folder, Path.Combine(folder, "a")], asked.Select(LinkAdmission.Folder), PathNames.Comparer);
        }
        finally
        {
            await imports.DisposeAsync();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    internal sealed class Heard(IWorkspaceImporter importer, System.Collections.Concurrent.ConcurrentQueue<string> asked) : IWorkspaceImporter, IEvaluationsOutlast, ILooksOnceMore
    {
        public Action? LastLook { set => ((ILooksOnceMore)importer).LastLook = value; }

        public Task WhenOver(long generation) => ((IEvaluationsOutlast)importer).WhenOver(generation);

        public Task<WorkspaceCandidate> EvaluateAloneAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            asked.Enqueue(workspaceRoot);
            return ((IEvaluationsOutlast)importer).EvaluateAloneAsync(workspaceRoot, generation, cancellationToken);
        }

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => importer.SettingsOf(workspaceRoot, system);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            asked.Enqueue(workspaceRoot);
            return importer.EvaluateAsync(workspaceRoot, generation, cancellationToken);
        }
    }

    [Fact]
    public async Task TakingTrustBackEndsTheHostServingTheFolder()
    {
        string root = Copy("maven-layouts");
        WorkspaceTrust.Trust(root);
        try
        {
            await EndAllHostsAsync();
            JvmProjectHost host = await ProjectHosts.ForAsync(root, TestContext.Current.CancellationToken);
            await ProjectHosts.EndServingAsync(root, "trust was taken back");
            Assert.True(host.HasExited || await ExitsAsync(host));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            await Assert.ThrowsAsync<UntrustedFolderException>(() => ProjectHosts.ForAsync(root, TestContext.Current.CancellationToken));
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void DropsOlderImportRepliesAndKeepsGoodSnapshotStale()
    {
        WorkspaceSnapshotState state = new();
        long first = state.BeginImport();
        WorkspaceSnapshot initial = Snapshot("first") with { Generation = first };
        Assert.True(state.Accept(initial));
        long second = state.BeginImport();
        Assert.True(state.IsStale);
        Assert.False(state.Accept(initial));
        Assert.Same(initial, state.Current);
        Assert.True(state.Accept(Snapshot("current") with { Generation = second }));
        Assert.False(state.IsStale);
    }

    [Fact]
    public async Task EveryImportIsToldOnceAsItStartsAndOnceAsItEndsWhateverEndedIt()
    {
        using TrustedFolder folder = new();
        ControlledImporter importer = new();
        WorkspaceImportSession session = new(importer);
        List<long> started = [];
        List<ImportEnding> ended = [];
        session.Started += started.Add;
        session.Ended += ended.Add;

        // Superseded by a newer import, then that one succeeds.
        Task<WorkspaceSnapshot?> first = session.RefreshAsync(folder.Root, TestContext.Current.CancellationToken);
        await importer.FirstStarted.Task;
        Assert.NotNull(await session.RefreshAsync(folder.Root, TestContext.Current.CancellationToken));
        Assert.Null(await first);
        Assert.Equal([1L, 2L], started);
        Assert.Equal([(1L, ImportOutcome.Superseded), (2L, ImportOutcome.Succeeded)], ended.Select(e => (e.Generation, e.Outcome)).Order());
        Assert.Contains("finished in", ended.Single(e => e.Outcome == ImportOutcome.Succeeded).Said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStoppedImportEndsCancelledWithWhatStoppedIt()
    {
        GatedImporter importer = new();
        WorkspaceImportSession session = new(importer);
        List<ImportEnding> ended = [];
        session.Ended += ended.Add;
        Task<WorkspaceSnapshot?> import = session.RefreshAsync("root", TestContext.Current.CancellationToken);
        await importer.Started.Task;
        Assert.True(session.IsImporting);
        await session.CancelAsync("the folder was closed");
        Assert.Null(await import);
        ImportEnding ending = Assert.Single(ended);
        Assert.Equal(ImportOutcome.Cancelled, ending.Outcome);
        Assert.Equal("the folder was closed", ending.Reason);
        Assert.StartsWith("Import of root cancelled after ", ending.Said, StringComparison.Ordinal);
        Assert.EndsWith(": the folder was closed.", ending.Said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedImportEndsFailedWithTheHostsReason()
    {
        WorkspaceImportSession session = new(new FailingImporter());
        List<ImportEnding> ended = [];
        session.Ended += ended.Add;
        await Assert.ThrowsAsync<ProjectHostFailed>(() => session.RefreshAsync("root", TestContext.Current.CancellationToken));
        ImportEnding ending = Assert.Single(ended);
        Assert.Equal(ImportOutcome.Failed, ending.Outcome);
        Assert.Equal("Gradle could not evaluate root: broken on purpose", ending.Reason);
        Assert.IsType<ProjectHostFailed>(ending.Failure);
    }

    [Fact]
    public async Task AReportingImportersStepsAndLinesReachTheSession()
    {
        using TrustedFolder folder = new();
        ReportingImporter importer = new();
        WorkspaceImportSession session = new(importer);
        List<ImportStep> steps = [];
        List<ImportOutput> lines = [];
        session.Stepped += steps.Add;
        session.Printed += lines.Add;
        await session.RefreshAsync(folder.Root, TestContext.Current.CancellationToken);
        Assert.Equal("Downloading gradle-9.7.1-bin.zip from services.gradle.org: 80 / 144 MB", Assert.Single(steps).Shown);
        Assert.Equal("> Task :build-logic:compileKotlin", Assert.Single(lines).Line);
    }

    [Fact]
    public async Task ASwitchWithAReplyInFlightDropsTheOldWorkspacesModel()
    {
        string old = Copy("maven-layouts");
        string next = Copy("gradle");
        WorkspaceTrust.Trust(old);
        WorkspaceTrust.Trust(next);
        try
        {
            WorkspaceImportSession session = new(new ProjectHostImporter());
            Task<WorkspaceSnapshot?> inFlight = session.RefreshAsync(old, TestContext.Current.CancellationToken);
            Task<WorkspaceSnapshot?> switched = session.RefreshAsync(next, TestContext.Current.CancellationToken);
            WorkspaceSnapshot? dropped = await inFlight;
            WorkspaceSnapshot? current = await switched;
            Assert.Null(dropped);
            Assert.NotNull(current);
            Assert.Equal(JvmBuildSystem.Gradle, current.BuildSystem);
            Assert.True(PathNames.Same(Path.GetFullPath(next), current.Root));
            Assert.Same(current, session.State.Current);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(old);
            await ProjectHosts.ReleaseAsync(next);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(old));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(next));
            TestFolders.Delete(old);
            TestFolders.Delete(next);
        }
    }

    [Fact]
    public async Task AKeptModelWhoseInputsStandIsCurrentAndNothingImports()
    {
        string root = TestFolders.Create("wayfarer-warm-");
        WorkspaceTrust.Trust(root);
        CountingImporter importer = new();
        WorkspaceImportSession session = new(importer, KeepModel(root));
        try
        {
            WorkspaceSnapshot? opened = await session.OpenAsync(root, TestContext.Current.CancellationToken);
            Assert.NotNull(opened);
            Assert.Same(opened, session.State.Current);
            Assert.False(session.State.IsStale);
            Assert.Equal(0, importer.Calls);
            Assert.Equal(Path.Combine(root, "pom.xml"), opened.BuildInputs[0].Path);
        }
        finally
        {
            session.Dispose();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>What another version kept, or what does not read, is no model and no error: the folder is imported once. The first is as 0.6.3 wrote it, in <c>WorkspaceModelCache.Write</c>.</summary>
    [Theory]
    [InlineData("0.6.3")]
    [InlineData("newer")]
    [InlineData("damaged")]
    [InlineData("too long")]
    public async Task AModelOfAnotherVersionOrADamagedOneIsImportedAnew(string kept)
    {
        string root = TestFolders.Create("wayfarer-warm-");
        WorkspaceTrust.Trust(root);
        string cache = KeepModel(root);
        JsonNode now = JsonNode.Parse(await File.ReadAllTextAsync(cache, TestContext.Current.CancellationToken))!;
        if (kept == "too long")
        {
            using FileStream file = File.OpenWrite(cache);
            file.SetLength(WorkspaceModelCache.Longest + 1);
        }
        else
        {
            string text = now.ToJsonString();
            if (kept == "newer") now["version"] = WorkspaceModelCache.Version + 1;
            await File.WriteAllTextAsync(cache, kept switch
            {
                "0.6.3" => new JsonObject { ["version"] = 7, ["result"] = now["result"]!.DeepClone(), ["toolingJvm"] = now["toolingJvm"]!.DeepClone() }.ToJsonString(),
                "newer" => now.ToJsonString(),
                _ => text[..(text.Length / 2)],
            }, TestContext.Current.CancellationToken);
        }
        GatedImporter importer = new();
        WorkspaceImportSession session = new(importer, cache);
        try
        {
            Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, TestContext.Current.CancellationToken);
            // An open that takes the file for a model ends without an import.
            Assert.Same(importer.Started.Task, await Task.WhenAny(importer.Started.Task, opening));
            Assert.Null(session.State.Current);
            importer.Release.TrySetResult();
            Assert.NotNull(await opening);
            Assert.Same(await opening, session.State.Current);
            Assert.Equal((1, false), (session.Taken, session.State.IsStale));
        }
        finally
        {
            session.Dispose();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AKeptModelWhoseInputChangedIsStaleWhileItImports()
    {
        string root = TestFolders.Create("wayfarer-warm-");
        WorkspaceTrust.Trust(root);
        string cache = KeepModel(root);
        await File.AppendAllTextAsync(Path.Combine(root, "pom.xml"), "<!-- changed -->", TestContext.Current.CancellationToken);
        GatedImporter importer = new();
        WorkspaceImportSession session = new(importer, cache);
        try
        {
            Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, TestContext.Current.CancellationToken);
            await importer.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(session.State.Current);
            Assert.True(session.State.IsStale);
            Assert.True(session.IsImporting);
            importer.Release.TrySetResult();
            WorkspaceSnapshot? imported = await opening;
            Assert.Same(imported, session.State.Current);
            Assert.False(session.State.IsStale);
        }
        finally
        {
            session.Dispose();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task NoKeptModelIsReadBeforeTrust()
    {
        string root = TestFolders.Create("wayfarer-warm-");
        WorkspaceTrust.Trust(root);
        string cache = KeepModel(root);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        CountingImporter importer = new();
        WorkspaceImportSession session = new(importer, cache);
        try
        {
            Assert.Null(WorkspaceModelCache.Read(cache, root));
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.OpenAsync(root, TestContext.Current.CancellationToken));
            Assert.Null(session.State.Current);
            Assert.Equal(0, importer.Calls);
        }
        finally
        {
            session.Dispose();
            TestFolders.Delete(root);
        }
    }

    /// <summary>An open that waits for the shell's environment has its place from when it was asked for: a folder opened since is
    /// not taken for the older one.</summary>
    [Fact]
    public async Task AnOpenThatWaitsForTheShellGivesWayToTheFolderOpenedSince()
    {
        using TrustedFolder first = new(), second = new();
        GatedImporter importer = new();
        using WorkspaceImportSession session = new(importer, KeepModel(first.Root));
        TaskCompletionSource landed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task before = ShellReady.Landed;
        ShellReady.Landed = landed.Task;
        try
        {
            Task<WorkspaceSnapshot?> opening = session.OpenAsync(first.Root, TestContext.Current.CancellationToken);
            Task<WorkspaceSnapshot?> switched = session.RefreshAsync(second.Root, TestContext.Current.CancellationToken);
            landed.SetResult();
            await Task.WhenAny(opening, importer.Again.Task).WaitAsync(TestContext.Current.CancellationToken);
            importer.Release.TrySetResult();
            Assert.Null(await opening);
            Assert.Equal(second.Root, (await switched)?.Root);
            Assert.Same(await switched, session.State.Current);
        }
        finally
        {
            landed.TrySetResult();
            ShellReady.Landed = before;
        }
    }

    /// <summary>A model evaluated on another JAVA_HOME no longer stands. Nothing else the environment says is kept, as a digest or otherwise,
    /// but where the Android SDK is (<see cref="ProjectJdkTests"/>).</summary>
    [Fact]
    public void OfTheEnvironmentOnlyJavaHomeIsInWhatAModelWentBy()
    {
        using TrustedFolder folder = new();
        string? before = Environment.GetEnvironmentVariable("JAVA_HOME"), options = Environment.GetEnvironmentVariable("MAVEN_OPTS");
        string Said() => string.Join(' ', Enum.GetValues<JvmBuildSystem>().Select(system => new ProjectHostImporter().SettingsOf(folder.Root, system)));
        try
        {
            string said = Said();
            Environment.SetEnvironmentVariable("MAVEN_OPTS", "-Dapi.key=known");
            Assert.Equal(said, Said());
            Environment.SetEnvironmentVariable("JAVA_HOME", folder.Root);
            Assert.NotEqual(said, Said());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAVEN_OPTS", options);
            Environment.SetEnvironmentVariable("JAVA_HOME", before);
        }
    }

    /// <summary>A model has the JDKs found for it: it stands while they are as they were when it was asked for, the host's among them,
    /// and none it lacked has come. One whose version cannot be told is not known to be the same.</summary>
    [Fact]
    public void AKeptModelStandsWithTheJdksItWasGiven()
    {
        string root = TestFolders.Create("wayfarer-jdks-"), jdk = Path.Combine(root, "jdks", "one"), tool = Path.Combine(root, "jdks", "tool");
        static void Install(string at, string version, string more = "")
        {
            Directory.CreateDirectory(Path.Combine(at, "bin"));
            File.WriteAllText(Path.Combine(at, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
            File.WriteAllText(Path.Combine(at, "release"), $"JAVA_VERSION=\"{version}\"\nIMPLEMENTOR=\"Test\"\n{more}");
        }
        WorkspaceTrust.Trust(root);
        JdkEnvironment before = JdkEnvironment.Current;
        JdkEnvironment.Current = new(new JdkRegistry(null, () => [jdk], root), new ProjectJdkChoices(null));
        try
        {
            string cache = KeepModel(root);
            void Keep(HostJvmEnvironment compiles, params HostJdk[] given)
            {
                FileInfo pom = new(Path.Combine(root, "pom.xml"));
                HostWorkspaceResult result = new(1, root, "maven", pom.FullName, null, [new HostBuild(":", root)],
                    [new HostBuildTarget("app", ":", "pom.xml", "app", root, null, compiles, null, [], null, null, null, null, null)],
                    [new(pom.FullName, new DateTimeOffset(pom.LastWriteTimeUtc).ToUnixTimeMilliseconds(), pom.Length)], null);
                HostJvm java = new(tool, "24", 24, null);
                WorkspaceModelCache.Write(cache, new(result, java, string.Empty, WorkspaceModelCache.JdksOf(result, java, given)));
            }
            bool Current() => WorkspaceModelCache.Read(cache, root)!.Current;

            Install(tool, "24.0.2");
            Install(jdk, "23.0.1");
            Keep(new(jdk, 23, "Test"));
            Assert.True(Current());
            Install(jdk, "23.0.2");
            Assert.False(Current());
            Install(jdk, "23.0.1");
            Assert.True(Current());
            Install(tool, "24.0.3");
            Assert.False(Current());
            Install(tool, "24.0.2");
            Directory.Delete(jdk, recursive: true);
            Assert.False(Current());
            // None was there to tell the version of.
            Keep(new(jdk, 23, "Test"));
            Assert.False(Current());

            // One put in another's place while the build was evaluated.
            Install(jdk, "23.0.2");
            Keep(new(jdk, 23, "Test"), new HostJdk("one", jdk, "23.0.1", 23, "Test"));
            Assert.False(Current());
            // One whose release file is no JDK's.
            Install(jdk, "23.0.2", new string(' ', JdkRelease.LongestRelease));
            Assert.Null(JdkRelease.At(jdk));
            Directory.Delete(jdk, recursive: true);

            Keep(new(null, null, null, new(null, 23, null, "gradle")));
            Assert.True(Current());
            Install(jdk, "22");
            Assert.True(Current());
            Install(jdk, "23.0.1");
            Assert.False(Current());
        }
        finally
        {
            JdkEnvironment.Current = before;
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AChangedBuildInputAsksForAReimportOnceAfterTheDebounce()
    {
        string root = TestFolders.Create("wayfarer-watch-");
        WorkspaceTrust.Trust(root);
        WorkspaceImportSession session = new(new CountingImporter(), KeepModel(root), TimeSpan.FromMilliseconds(100));
        int changes = 0;
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.InputsChanged += () =>
        {
            Interlocked.Increment(ref changes);
            changed.TrySetResult();
        };
        try
        {
            await session.OpenAsync(root, TestContext.Current.CancellationToken);
            string pom = Path.Combine(root, "pom.xml");
            // Writing the same bytes back with the same stamp is no change.
            DateTime stamp = File.GetLastWriteTimeUtc(pom);
            await File.WriteAllTextAsync(pom, await File.ReadAllTextAsync(pom, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(pom, stamp);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(400), "a change wrongly raised again would have come");
            Assert.Equal(0, Volatile.Read(ref changes));
            for (int i = 0; i < 3; i++)
            {
                await File.AppendAllTextAsync(pom, $"<!-- {i} -->", TestContext.Current.CancellationToken);
            }
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, TestContext.Current.CancellationToken);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(400), "a change wrongly raised again would have come");
            Assert.Equal(1, Volatile.Read(ref changes));
        }
        finally
        {
            session.Dispose();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task WorkWaitsForTheImportRunningForTheFolder()
    {
        string root = TestFolders.Create("wayfarer-idle-");
        WorkspaceTrust.Trust(root);
        GatedImporter importer = new();
        WorkspaceImportSession session = new(importer);
        try
        {
            Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, TestContext.Current.CancellationToken);
            await importer.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
            Task idle = session.WhenIdleAsync(TestContext.Current.CancellationToken);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "a wait that ended early would have ended");
            Assert.False(idle.IsCompleted);
            using CancellationTokenSource cancel = new();
            Task cancelled = session.WhenIdleAsync(cancel.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            importer.Release.TrySetResult();
            await import;
            await idle.WaitAsync(TimeSpan.FromSeconds(5) * TestRun.TimeScale, TestContext.Current.CancellationToken);
            Assert.False(session.IsImporting);
        }
        finally
        {
            session.Dispose();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>Writes a pom.xml into <paramref name="root"/> and keeps a model of it, evaluated from that file, in a cache
    /// file beside the folder; returns the cache file.</summary>
    private static string KeepModel(string root)
    {
        string pom = Path.Combine(root, "pom.xml");
        File.WriteAllText(pom, "<project/>");
        FileInfo info = new(pom);
        HostBuildInput input = new(pom, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(), info.Length);
        HostWorkspaceResult result = new(3, root, "maven", pom, null, [new HostBuild(":", root)], [], [input, new HostBuildInput(Path.Combine(root, ".mvn", "maven.config"), 0, -1)], null);
        string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
        WorkspaceModelCache.Write(cache, new(result, new HostJvm(root, "21", 21, "test"), string.Empty, []));
        return cache;
    }

    /// <summary>An empty folder trusted for a test: nothing evaluated of one that is not becomes its model.</summary>
    private sealed class TrustedFolder : IDisposable
    {
        public TrustedFolder() => WorkspaceTrust.Trust(Root);

        public string Root { get; } = TestFolders.Create("wayfarer-trusted-");

        public void Dispose()
        {
            WorkspaceTrust.TakeBack(Root);
            TestFolders.Delete(Root);
        }
    }

    private sealed class CountingImporter : IWorkspaceImporter
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new WorkspaceCandidate(Snapshot(workspaceRoot) with { Generation = generation }));
        }
    }

    private sealed class GatedImporter : IWorkspaceImporter
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Asked a second time.</summary>
        public TaskCompletionSource Again { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            if (!Started.TrySetResult()) Again.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new(Snapshot(workspaceRoot) with { Generation = generation });
        }
    }

    /// <summary>A build that is cancelled in the middle of its script says so at once, and the next owner's is asked for only when the
    /// script has ended: Gradle's goes on until the script gives way, Maven's wrapper is ended.</summary>
    [Theory]
    [InlineData("gradle-layouts", false)]
    [InlineData("maven-layouts", true)]
    public async Task TheNextBuildIsAskedForOnceTheCancelledOneHasStopped(string fixture, bool isKilled)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer-turns-"), state = TestFolders.Create("wayfarer-turns-state-"), a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
        Directory.Move(Copy(fixture), a);
        Directory.Move(Copy("maven-layouts"), b);
        Holding held = Hold(a);
        WorkspaceTrust.Trust(root);
        System.Collections.Concurrent.ConcurrentQueue<string> asked = [];
        LinkedImports imports = new(root, () => new Heard(new ProjectHostImporter(), asked), Path.Combine(state, WorkspaceModelCache.FileName));
        try
        {
            Assert.Null((await imports.LinkAsync(a, null, cancel)).Refusal);
            await Wait.UntilAsync(() => held.Beats > 2, limit: TimeSpan.FromMinutes(3));
            Assert.Null((await imports.LinkAsync(b, null, cancel)).Refusal);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(await imports.UnlinkAsync(imports.Links[0], cancel).WaitAsync(TimeSpan.FromSeconds(5) * TestRun.TimeScale, cancel));
            TimeSpan told = clock.Elapsed;
            if (!isKilled)
            {
                int before = held.Beats;
                await Wait.UntilAsync(() => asked.Count > 1 || held.Beats > before + 20);
                int asBegan = held.Beats;
                TimeSpan began = clock.Elapsed;
                if (asked.Count > 1) await Wait.ForAsync(TimeSpan.FromSeconds(1), "whether the script goes on is seen by what it writes", cancel);
                Assert.True(asked.Count == 1, $"b was asked for {began.TotalSeconds:0.0} s after the cancel, and the script of a wrote {asBegan - before} lines until then and {held.Beats - asBegan} in the second after");
                held.Release();
            }
            await Wait.UntilAsync(() => asked.Count > 1, limit: TimeSpan.FromMinutes(1));
            int beats = held.Beats;
            TestContext.Current.TestOutputHelper?.WriteLine($"{fixture}: ended for its session after {told.TotalSeconds:0.00} s, its turn after {clock.Elapsed.TotalSeconds:0.00} s");
            await Wait.UntilAsync(() => imports.View.Slices.Any(slice => slice.Snapshot is not null), limit: TimeSpan.FromMinutes(3));
            Assert.Equal(beats, held.Beats);
            Assert.True(PathNames.Same(LinkAdmission.Folder(b), Assert.Single(imports.View.Slices).Root));
        }
        finally
        {
            held.Release();
            await imports.DisposeAsync();
            await EndAllHostsAsync();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>The host that evaluates a folder is ended for another it served, whose trust was taken back. With a build linked in the folder
    /// the import goes on in a host started anew, and ends with a model; without one it fails in the host's words, as it did before builds
    /// could be linked, and is asked for once.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHostEndedForAnotherFolderEndsNoImportWithALink(bool linked)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("maven-layouts"), other = TestFolders.Create("wayfarer-other-"), state = TestFolders.Create("wayfarer-other-state-");
        Directory.Move(Copy("maven-layouts"), Path.Combine(root, "beside"));
        WorkspaceTrust.Trust(root);
        WorkspaceTrust.Trust(other);
        System.Collections.Concurrent.ConcurrentQueue<string> asked = [];
        System.Collections.Concurrent.ConcurrentQueue<ImportEnding> ended = [];
        LinkedImports imports = new(root, () => new Heard(new ProjectHostImporter(), asked), Path.Combine(state, WorkspaceModelCache.FileName));
        imports.Own.Ended += ended.Enqueue;
        if (linked)
        {
            Assert.Null((await imports.LinkAsync(Path.Combine(root, "beside"), null, cancel)).Refusal);
            await Wait.UntilAsync(() => imports.View.At(1)?.Snapshot is not null, limit: TimeSpan.FromMinutes(2));
            asked.Clear();
        }
        Holding held = Hold(root);
        if (!linked)
        {
            // The wrapper outlives its host here, as it did before (docs/todo.md): it is to end once it is let go, and not run Maven in the folder.
            foreach ((string script, string loop, string end) in new[] { ("mvnw.cmd", "127.0.0.1 >nul)\r\n", "if exist \"%~dp0go.txt\" (echo.>\"%~dp0ended.txt\"& exit /b 1)\r\n"), ("mvnw", "sleep 0.1; done\n", "touch \"$(dirname \"$0\")/ended.txt\"; exit 1\n") })
            {
                string at = Path.Combine(root, script), text = File.ReadAllText(at);
                Assert.Contains(loop, text, StringComparison.Ordinal);
                File.WriteAllText(at, text.Replace(loop, loop + end, StringComparison.Ordinal));
            }
        }
        try
        {
            await EndAllHostsAsync();
            JvmProjectHost first = await ProjectHosts.ForAsync(other, cancel);
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(cancel);
            await Wait.UntilAsync(() => held.Beats > 2, limit: TimeSpan.FromMinutes(1));
            Assert.Contains(first.ServedFolders, folder => PathNames.Same(folder, root));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(other));
            await ProjectHosts.EndServingAsync(other, "trust in the folder was taken back");
            held.Release();
            await Wait.UntilAsync(() => first.HasExited);
            if (linked)
            {
                Assert.NotEmpty((await opening.WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, cancel))!.Modules);
            }
            else
            {
                Assert.Equal("The JVM project host was ended: trust in the folder was taken back.", (await Assert.ThrowsAsync<ProjectHostFailed>(() => opening)).Reason);
                await Wait.UntilAsync(() => File.Exists(Path.Combine(root, "ended.txt")));
            }
            Assert.Equal(linked ? 2 : 1, asked.Count(folder => PathNames.Same(folder, root)));
            Assert.Equal(linked ? ImportOutcome.Succeeded : ImportOutcome.Failed, Assert.Single(ended).Outcome);
        }
        finally
        {
            held.Release();
            await imports.DisposeAsync();
            await EndAllHostsAsync();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(other));
            TestFolders.Delete(root);
            TestFolders.Delete(other);
            TestFolders.Delete(state);
        }
    }

    /// <summary>A build linked in the folder leaves the folder's own model as it is without one, by value, in the kept file too.</summary>
    [Fact]
    public async Task TheOpenedFoldersModelIsTheSameWithALinkAsWithout()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("gradle-layouts"), state = TestFolders.Create("wayfarer-same-state-"), beside = Path.Combine(root, "beside"), cache = Path.Combine(state, WorkspaceModelCache.FileName);
        Directory.Move(Copy("maven-layouts"), beside);
        WorkspaceTrust.Trust(root);
        List<(IReadOnlyList<string> Contexts, string Kept)> models = [];
        try
        {
            foreach (bool linked in new[] { false, true })
            {
                LinkedImports imports = new(root, () => new ProjectHostImporter(), cache);
                await using (imports)
                {
                    if (linked)
                    {
                        Assert.Null((await imports.LinkAsync(beside, null, cancel)).Refusal);
                    }
                    WorkspaceSnapshot own = (await imports.OpenAsync(cancel))!;
                    Assert.NotEmpty(own.Modules);
                    if (linked)
                    {
                        await Wait.UntilAsync(() => imports.View.At(1)?.Health.State == SliceState.Current, limit: TimeSpan.FromMinutes(2));
                        Assert.NotEmpty(imports.View.At(1)!.Snapshot!.Modules);
                        Assert.Same(own, imports.Snapshot);
                    }
                    await Wait.UntilAsync(() => File.Exists(cache));
                    models.Add((EffectiveContexts.Of(own), await File.ReadAllTextAsync(cache, cancel)));
                }
                File.Delete(cache);
            }
            EffectiveContexts.Same(models[0].Contexts, models[1].Contexts);
            Assert.Equal(models[0].Kept, models[1].Kept);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>A build whose script waits until it is let go, and writes a line every now and then meanwhile. It gives way by itself after two minutes.</summary>
    internal sealed class Holding(string beats, string go)
    {
        public int Beats
        {
            get
            {
                try
                {
                    using FileStream stream = new(beats, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return (int)stream.Length;
                }
                catch (IOException)
                {
                    return 0;
                }
            }
        }

        /// <summary>The process that runs the script, where the script says it.</summary>
        public int? Daemon => Path.Combine(Path.GetDirectoryName(beats)!, "daemon.txt") is var said && File.Exists(said) ? int.Parse(File.ReadAllText(said), CultureInfo.InvariantCulture) : null;

        public void Release() => File.WriteAllText(go, "");
    }

    internal static Holding Hold(string root)
    {
        string beats = Path.Combine(root, "beats.txt"), go = Path.Combine(root, "go.txt");
        string settings = Path.Combine(root, "settings.gradle.kts"), cmd = Path.Combine(root, "mvnw.cmd"), sh = Path.Combine(root, "mvnw");
        if (File.Exists(settings))
        {
            File.WriteAllText(settings, File.ReadAllText(settings) + "\nvar beat = 0\nwhile (beat++ < 1200 && !settingsDir.resolve(\"go.txt\").exists()) { settingsDir.resolve(\"beats.txt\").appendText(\".\"); try { Thread.sleep(100) } catch (told: InterruptedException) { settingsDir.resolve(\"interrupted.txt\").appendText(\".\") } }\n");
        }
        if (File.Exists(cmd))
        {
            string text = File.ReadAllText(cmd).ReplaceLineEndings("\r\n");
            Assert.Contains("\r\nsetlocal\r\n", text, StringComparison.Ordinal);
            File.WriteAllText(cmd, text.Replace("\r\nsetlocal\r\n", "\r\nsetlocal\r\nfor /l %%I in (1,1,120) do if not exist \"%~dp0go.txt\" (>>\"%~dp0beats.txt\" <nul set /p=.& ping -n 2 127.0.0.1 >nul)\r\n", StringComparison.Ordinal));
            string script = File.ReadAllText(sh);
            File.WriteAllText(sh, "#!/bin/sh\nn=0; while [ ! -e \"$(dirname \"$0\")/go.txt\" ] && [ $n -lt 1200 ]; do printf . >> \"$(dirname \"$0\")/beats.txt\"; n=$((n+1)); sleep 0.1; done\n" + script[(script.IndexOf('\n') + 1)..]);
        }
        return new(beats, go);
    }

    private static async Task<bool> ExitsAsync(JvmProjectHost host)
    {
        await Wait.UntilAsync(() => host.HasExited);
        return true;
    }

    /// <summary>Whether a file that another process writes is there with something in it and let go of.</summary>
    internal static bool CanBeRead(string path)
    {
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return file.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal static async Task EndAllHostsAsync()
    {
        foreach (JvmProjectHost host in ProjectHosts.Current)
        {
            foreach (string folder in host.ServedFolders)
            {
                await ProjectHosts.ReleaseAsync(folder);
            }
            host.End("a test wants a host of its own");
        }
    }

    internal static WorkspaceSnapshot Snapshot(string root) =>
        new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), new JvmToolchain(null, 21, null), []);

    internal static string FixtureFolder(string fixture) =>
        Path.Combine(Repo.Root, "tests", "fixtures", "jvm", fixture);

    /// <summary>A fixture copied to a folder of its own, without what a build of it left (build, target, .gradle, out).</summary>
    internal static string Copy(string fixture)
    {
        string source = FixtureFolder(fixture);
        string destination = TestFolders.Create("wayfarer-import-");
        string[] skipped = ["build", "target", ".gradle", ".kotlin", "out"];
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => skipped.Contains(part, StringComparer.Ordinal)))
            {
                continue;
            }
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        // Keep the daemon criterion in the build inputs, independent of the app and core toolchains.
        if (fixture == GradleLayouts.Fixture)
            File.WriteAllText(Path.Combine(destination, "gradle", "gradle-daemon-jvm.properties"), $"toolchainVersion={TestRun.GradleJava}\n");
        return destination;
    }

    /// <summary>A classpath in words, in its order and with what is there twice: a library by its coordinates, or by its path in the
    /// project where it has none. The folders another set compiles into, one after the other, are that set by its id; anything
    /// else said to be a set's is told with its path.</summary>
    internal static List<string> Uses(WorkspaceSnapshot snapshot, IReadOnlyList<JvmClasspathEntry> entries)
    {
        List<string> uses = [];
        string? open = null;
        HashSet<string> folders = new(PathNames.Comparer);
        foreach (JvmClasspathEntry entry in entries)
        {
            string path = Path.GetRelativePath(snapshot.Root, entry.Path).Replace('\\', '/');
            JvmSourceSet? set = snapshot.Modules.SelectMany(module => module.SourceSets).FirstOrDefault(set => set.Id == entry.ModuleRef);
            if (set is null || !set.Outputs.Any(output => PathNames.Same(output, entry.Path)))
            {
                uses.Add(entry.ModuleRef is { } named ? $"{named} at {path}" : entry.Coordinates ?? path);
                open = null;
                continue;
            }
            if (open != set.Id || !folders.Add(entry.Path))
            {
                uses.Add(set.Id);
                (open, folders) = (set.Id, new(PathNames.Comparer) { entry.Path });
            }
        }
        return uses;
    }

    /// <summary>The contexts of every module but one, whose files the evaluation read are its own too.</summary>
    private static IReadOnlyList<string> Without(WorkspaceSnapshot snapshot, string module) => EffectiveContexts.Of(snapshot with
    {
        Modules = [.. snapshot.Modules.Where(other => other.Id != module)],
        BuildInputs = [.. snapshot.BuildInputs.Where(input => !PathNames.Within(input.Path, snapshot.Module(module)!.Root))],
    });

    /// <summary>The folders said to be generated, each with the set that has it, by their paths in the project.</summary>
    private static IEnumerable<(string Set, string Folder)> Generated(WorkspaceSnapshot snapshot) => snapshot.Modules.SelectMany(module => module.SourceSets)
        .SelectMany(set => set.Roots.Where(at => at.Kind == JvmSourceKind.Generated).Select(at => (set.Id, Path.GetRelativePath(snapshot.Root, at.Path).Replace('\\', '/'))));

    /// <summary>The model without these generated folders, and with any other.</summary>
    private static WorkspaceSnapshot WithoutRoots(WorkspaceSnapshot snapshot, string[] folders)
    {
        JvmSourceRoot[] Others(IReadOnlyList<JvmSourceRoot> roots) => [.. roots.Where(at => at.Kind != JvmSourceKind.Generated
            || !folders.Contains(Path.GetRelativePath(snapshot.Root, at.Path).Replace('\\', '/'), StringComparer.Ordinal))];
        return snapshot with { Modules = [.. snapshot.Modules.Select(module => module with
        {
            SourceSets = [.. module.SourceSets.Select(set => set with { Roots = Others(set.Roots) })],
        })] };
    }

    private static void Write(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>Makes a copy of the <c>gradle</c> fixture a build whose sets each see something the others do not. <c>library</c>
    /// has a test set of its own, a library for its tests alone, a source its build writes, and a release older than its JDK;
    /// it uses <c>kit</c> of the included build <c>tools</c>. <c>app</c> has Kotlin and Java, <c>spare</c> is there to be broken.</summary>
    internal static void WriteScopedGradle(string root)
    {
        Directory.Delete(Path.Combine(root, "service"), recursive: true);
        const string Repositories = "dependencyResolutionManagement { repositories { mavenCentral() } }\n";
        Write(root, "settings.gradle.kts", "pluginManagement { repositories { gradlePluginPortal(); mavenCentral() } }\n" + Repositories
            + "rootProject.name = \"scopes\"\ninclude(\"library\", \"app\", \"spare\")\nincludeBuild(\"tools\")\n");
        Write(root, "tools/settings.gradle", Repositories + "rootProject.name = 'tools'\ninclude 'kit'\n");
        Write(root, "tools/kit/build.gradle", "plugins { id 'java-library' }\ngroup = 'example'\nversion = '1'\n"
            + "tasks.named('compileJava') { options.release = 17 }\ndependencies { implementation 'org.apache.commons:commons-lang3:3.17.0' }\n");
        Write(root, "tools/kit/src/main/java/tools/Tool.java", "package tools;\n\npublic class Tool { }\n");
        Write(root, "spare/build.gradle", "plugins { id 'java' }\n");
        Write(root, "library/build.gradle", $$"""
            plugins { id 'java-library' }
            java { toolchain { languageVersion = JavaLanguageVersion.of({{JdkEnvironment.Current.FindTooling().Feature}}) } }
            tasks.named('compileJava') { options.release = 17 }
            def written = layout.buildDirectory.dir('generated/sources/version/java')
            def writeVersion = tasks.register('writeVersion') {
                outputs.dir(written)
                doLast {
                    def file = written.get().file('example/Version.java').asFile
                    file.parentFile.mkdirs()
                    file.text = 'package example;\n\npublic final class Version { }\n'
                }
            }
            sourceSets {
                main.java.srcDir(writeVersion)
                integration {
                    compileClasspath += main.output
                    runtimeClasspath += main.output
                }
            }
            configurations { integrationImplementation.extendsFrom implementation }
            tasks.register('integration', Test) {
                testClassesDirs = sourceSets.integration.output.classesDirs
                classpath = sourceSets.integration.runtimeClasspath
            }
            dependencies {
                implementation 'example:kit:1'
                testImplementation 'org.apache.commons:commons-text:1.12.0'
                integrationImplementation 'junit:junit:4.13.2'
            }
            """);
        Write(root, "app/build.gradle.kts", """
            plugins {
                application
                kotlin("jvm") version "2.4.20"
            }
            dependencies {
                implementation(project(":library"))
                testImplementation("org.apache.commons:commons-text:1.12.0")
            }
            application { mainClass.set("example.MainKt") }
            """);
        Write(root, "app/src/main/java/example/Beside.java", "package example;\n\npublic class Beside { }\n");
    }

    private static string ScopedPom(string name, string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>"
        + "<parent><groupId>example</groupId><artifactId>mixed-fixture</artifactId><version>1</version></parent><artifactId>" + name + "</artifactId>" + body + "</project>";

    /// <summary>Makes a copy of the <c>maven</c> fixture a build whose <c>app</c> has a library in each scope, one more in each of
    /// the profiles <c>inject</c>, which is on, and <c>spelled</c>, which is off, and a source its build writes; <c>spare</c> is there to be broken.</summary>
    private static void WriteScopedMaven(string root)
    {
        Directory.Delete(Path.Combine(root, "service"), recursive: true);
        string parent = Path.Combine(root, "pom.xml");
        File.WriteAllText(parent, File.ReadAllText(parent).Replace("<module>service</module>", "<module>spare</module>", StringComparison.Ordinal));
        static string Library(string group, string name, string version, string scope) =>
            $"<dependency><groupId>{group}</groupId><artifactId>{name}</artifactId><version>{version}</version><scope>{scope}</scope></dependency>";
        static string Plugin(string group, string name, string version, string goal, string configuration) =>
            $"<plugin><groupId>{group}</groupId><artifactId>{name}</artifactId><version>{version}</version><executions><execution><id>{goal}</id><phase>generate-sources</phase>"
            + $"<goals><goal>{goal}</goal></goals><configuration>{configuration}</configuration></execution></executions></plugin>";
        const string Written = "${project.build.directory}/generated-sources/version";
        Write(root, "app/pom.xml", ScopedPom("app", "<dependencies>" + Library("example", "library", "1", "compile")
            + Library("org.apache.commons", "commons-exec", "1.3", "provided") + Library("org.apache.commons", "commons-lang3", "3.17.0", "runtime")
            + Library("junit", "junit", "4.13.2", "test") + "</dependencies><build><plugins>"
            + Plugin("org.apache.maven.plugins", "maven-antrun-plugin", "3.1.0", "run",
                $"<target><mkdir dir=\"{Written}/example\"/><echo file=\"{Written}/example/Version.java\">package example; public final class Version {{ }}</echo></target>")
            + Plugin("org.codehaus.mojo", "build-helper-maven-plugin", "3.6.1", "add-source", $"<sources><source>{Written}</source></sources>")
            + "</plugins></build><profiles><profile><id>inject</id><activation><property><name>!plain</name></property></activation><dependencies>"
            + Library("javax.inject", "javax.inject", "1", "compile") + "</dependencies></profile><profile><id>spelled</id><dependencies>"
            + Library("org.apache.commons", "commons-text", "1.12.0", "compile") + "</dependencies></profile></profiles>"));
        Write(root, "spare/pom.xml", ScopedPom("spare", ""));
    }

    /// <summary>Gives <c>app</c> of the <c>idea/multi</c> fixture a library in each of IntelliJ's scopes, and both modules
    /// tests.</summary>
    private static async Task WriteScopedIdeaAsync(string root)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        const string LastEntry = "<orderEntry type=\"module\" module-name=\"core\" />", Sources = "isTestSource=\"false\" />";
        string[] scopes = ["all", "test", "runtime", "provided"];
        Directory.CreateDirectory(Path.Combine(root, "lib"));
        foreach (string scope in scopes) File.Copy(Path.Combine(FixtureFolder("idea/library"), "lib", "demo.jar"), Path.Combine(root, "lib", scope + ".jar"));
        foreach (string module in new[] { "app", "core" })
        {
            string iml = Path.Combine(root, module, module + ".iml");
            string text = await File.ReadAllTextAsync(iml, cancel);
            text = text.Replace(Sources, Sources + "<sourceFolder url=\"file://$MODULE_DIR$/tests\" isTestSource=\"true\" />", StringComparison.Ordinal);
            text = text.Replace(LastEntry, LastEntry + string.Concat(scopes.Select(scope => $"<orderEntry type=\"module-library\"{(scope == "all" ? "" : $" scope=\"{scope.ToUpperInvariant()}\"")}>"
                + $"<library><CLASSES><root url=\"jar://$MODULE_DIR$/../lib/{scope}.jar!/\" /></CLASSES></library></orderEntry>")), StringComparison.Ordinal);
            await File.WriteAllTextAsync(iml, text, cancel);
        }
        Write(root, "core/tests/example/core/CoreFixture.java", "package example.core;\n\npublic class CoreFixture { }\n");
        Write(root, "app/tests/example/app/MainTest.java", "package example.app;\n\nclass MainTest {\n    Object used = new example.core.CoreFixture();\n}\n");
    }

    /// <summary>Puts a marker write at the top of each wrapper script, catching any start outside ChildProcesses.</summary>
    private static void MarkWrappers(string root)
    {
        foreach (string script in new[] { "mvnw", "gradlew" }.Select(name => Path.Combine(root, name)).Where(File.Exists))
        {
            string text = File.ReadAllText(script);
            int firstLine = text.IndexOf('\n', StringComparison.Ordinal) + 1;
            File.WriteAllText(script, text[..firstLine] + "touch \"$(dirname \"$0\")/wrapper-started.marker\"\n" + text[firstLine..]);
        }
        foreach (string script in new[] { "mvnw.cmd", "gradlew.bat" }.Select(name => Path.Combine(root, name)).Where(File.Exists))
        {
            File.WriteAllText(script, "@echo started> \"%~dp0wrapper-started.marker\"\r\n" + File.ReadAllText(script));
        }
    }

    private sealed class FailingImporter : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) =>
            Task.FromException<WorkspaceCandidate>(new ProjectHostFailed($"Gradle could not evaluate {workspaceRoot}: broken on purpose"));
    }

    private sealed class ReportingImporter : IWorkspaceImporter, IImportReporter
    {
        public event Action<ImportStep>? Stepped;

        public event Action<ImportOutput>? Printed;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Stepped?.Invoke(new ImportStep(generation, "Downloading gradle-9.7.1-bin.zip from services.gradle.org", 80L * 1024 * 1024, 144L * 1024 * 1024));
            Printed?.Invoke(new ImportOutput(generation, "> Task :build-logic:compileKotlin"));
            return Task.FromResult(new WorkspaceCandidate(Snapshot(workspaceRoot) with { Generation = generation }));
        }
    }

    private sealed class ControlledImporter : IWorkspaceImporter
    {
        private int calls;

        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                FirstStarted.TrySetResult();
                await Wait.ForAsync(Timeout.InfiniteTimeSpan, "an import that goes on until it is cancelled", cancellationToken);
            }
            return new(Snapshot(workspaceRoot) with { Generation = generation });
        }
    }

    /// <summary>A source folder that a junction leads out of the project: its mains are listed by the path through the link, as the set's folder is, so each is a file of that set
    /// and Run starts it as that set's. By the path behind the link it is no file of the project.</summary>
    [Theory]
    [InlineData("gradle", "kotlin", "example/Main.kt")]
    [InlineData("maven", "java", "example/Main.java")]
    public async Task AMainInALinkedSourceFolderIsItsSets(string fixture, string folder, string file)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has junctions.");
        string root = Copy(fixture), elsewhere = TestFolders.Create("wayfarer-linked-source-"), link = Path.Combine(root, "app", "src", "main", folder);
        Directory.Move(link, Path.Combine(elsewhere, folder));
        WorkspaceDiskTests.LinkFolder(link, Path.Combine(elsewhere, folder), isJunction: true);
        WorkspaceTrust.Trust(root);
        try
        {
            using WorkspaceImportSession session = new(new ProjectHostImporter(), null);
            await session.OpenAsync(root, TestContext.Current.CancellationToken);
            WorkspaceSnapshot snapshot = session.State.Current!;
            JvmMainClass[] listed = [.. snapshot.Modules.SelectMany(module => module.MainClasses).Where(main => main.SourcePath.Length > 0)];
            JvmMainClass its = Assert.Single(listed, main => PathNames.Same(main.SourcePath, Path.GetFullPath(Path.Combine(link, file))));
            Assert.All(listed, main => Assert.NotEmpty(JvmFileOwners.Of(snapshot, main.SourcePath).All));
            Assert.Equal(("app", its.ClassName), App.EditorWindow.LaunchOfFile(snapshot, its.SourcePath) is { } run ? (snapshot.Module(run.Module)!.Name, run.MainClass) : default);
            Assert.Null(App.EditorWindow.LaunchOfFile(snapshot, Path.GetFullPath(Path.Combine(elsewhere, folder, file))));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            Directory.Delete(link);
            TestFolders.Delete(root);
            TestFolders.Delete(elsewhere);
        }
    }
}

/// <summary>Compares a snapshot with a fixture's expected-model.json: module ids, names and roots, compile and runtime
/// JDKs, source sets with their roots in order, ordered classpaths as library coordinates or source sets, tasks,
/// configured mains and active profiles.</summary>
internal static class ExpectedModel
{
    public static void Compare(string expectedFile, string root, WorkspaceSnapshot snapshot)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(expectedFile));
        JsonElement expected = document.RootElement;
        Assert.Equal(expected.GetProperty("buildSystem").GetString(), snapshot.BuildSystem.ToString().ToLowerInvariant());
        List<string> expectedIds = [.. expected.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(expectedIds, [.. snapshot.Modules.Select(m => m.Id).Order(StringComparer.Ordinal)]);
        foreach (JsonElement module in expected.GetProperty("modules").EnumerateArray())
        {
            string id = module.GetProperty("id").GetString()!;
            JvmModule actual = snapshot.Modules.Single(m => m.Id == id);
            string where = $"module {id}";
            Assert.True(module.GetProperty("name").GetString() == actual.Name, $"{where}: name {actual.Name}");
            Assert.True(module.GetProperty("root").GetString() == Relative(root, actual.Root), $"{where}: root {actual.Root}");
            if (module.TryGetProperty("compileJdk", out JsonElement compile))
            {
                Assert.True(compile.GetInt32() == actual.CompileToolchain.LanguageVersion, $"{where}: compile JDK {actual.CompileToolchain.LanguageVersion}");
            }
            if (module.TryGetProperty("runtimeJdk", out JsonElement runtime))
            {
                Assert.True(runtime.GetInt32() == actual.RuntimeToolchain.LanguageVersion, $"{where}: runtime JDK {actual.RuntimeToolchain.LanguageVersion}");
            }
            if (module.TryGetProperty("activeProfiles", out JsonElement profiles))
            {
                Assert.Equal(Strings(profiles), actual.ActiveProfiles);
            }
            Assert.Equal(Strings(module.GetProperty("tasks")).Order(StringComparer.Ordinal), actual.Tasks.Order(StringComparer.Ordinal));
            List<string> configured = [.. module.GetProperty("mains").EnumerateArray()
                .Where(m => m.GetProperty("origin").GetString() == "configured")
                .Select(m => m.GetProperty("className").GetString()!)];
            Assert.Equal(configured, [.. actual.MainClasses.Where(m => m.Configured).Select(m => m.ClassName)]);
            List<JsonElement> sets = [.. module.GetProperty("sourceSets").EnumerateArray()];
            Assert.True(sets.Count == actual.SourceSets.Count, $"{where}: source sets {string.Join(", ", actual.SourceSets.Select(s => s.Id))}");
            foreach (JsonElement set in sets)
            {
                string setId = set.GetProperty("id").GetString()!;
                JvmSourceSet? actualSet = actual.SourceSets.FirstOrDefault(s => s.Id == setId);
                Assert.True(actualSet is not null, $"{where}: no source set {setId} among {string.Join(", ", actual.SourceSets.Select(s => s.Id))}");
                Assert.Equal(set.GetProperty("name").GetString(), actualSet.Name);
                Assert.True(set.GetProperty("test").GetBoolean() == actualSet.IsTest, $"{setId}: test {actualSet.IsTest}");
                Assert.Equal(
                    [.. set.GetProperty("roots").EnumerateArray().Select(r => r.GetProperty("path").GetString() + " " + Kind(r))],
                    [.. actualSet.Roots.Select(r => Relative(root, r.Path) + " " + Kind(r.Kind))]);
                Assert.Equal(Strings(set.GetProperty("compileClasspath")), Entries(actualSet.CompileClasspath));
                Assert.Equal(Strings(set.GetProperty("runtimeClasspath")), Entries(actualSet.RuntimeClasspath));
            }
        }
    }

    private static string Kind(JsonElement root) =>
        root.TryGetProperty("generated", out JsonElement generated) && generated.GetBoolean() ? "generated" : root.GetProperty("kind").GetString()!;

    private static string Kind(JvmSourceKind kind) => kind switch
    {
        JvmSourceKind.Generated => "generated",
        JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin => "kotlin",
        JvmSourceKind.MainResources or JvmSourceKind.TestResources => "resources",
        _ => "java",
    };

    /// <summary>The entries as the expected model writes them: a source set's several output folders count once.</summary>
    private static List<string> Entries(IReadOnlyList<JvmClasspathEntry> entries)
    {
        List<string> said = [];
        foreach (JvmClasspathEntry entry in entries)
        {
            string word = entry.ModuleRef is { } module ? "src:" + module : "lib:" + entry.Coordinates;
            if (entry.ModuleRef is null || said.Count == 0 || said[^1] != word)
            {
                said.Add(word);
            }
        }
        return said;
    }

    private static List<string> Strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private static string Relative(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return relative.Length == 0 ? "." : relative;
    }
}

internal static class SnapshotTestExtensions
{
    /// <summary>The import toolchain the snapshot's modules record (one per workspace).</summary>
    public static JvmToolchain ImportToolchain(this WorkspaceSnapshot snapshot) =>
        snapshot.Modules.FirstOrDefault()?.ImportToolchain ?? new JvmToolchain(null, null, null);
}
