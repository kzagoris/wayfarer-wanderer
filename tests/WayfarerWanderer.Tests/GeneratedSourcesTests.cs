using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The sources a build writes: what writes them, as the build has it, where they stand, the notice that they are
/// missing and the run that makes them; and how far Maven goes for what its modules use of each other.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class GeneratedSourcesTests : IDisposable
{
    private static readonly JvmToolchain None = new(null, null, null);

    private readonly string root = TestFolders.Create("wayfarer-generated-");

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    private string Write(string path, string text)
    {
        string full = Path.GetFullPath(Path.Combine(root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private static JvmModule Uses(string id, params JvmSibling[] siblings) =>
        new(id, id, id, [], new JvmClasspath([], [], []), None, None, None, [], []) { Key = TestKeys.Module(id), Siblings = [.. siblings.Select(sibling => sibling with { Target = TestKeys.Module(sibling.Module) })] };

    [Fact]
    public void MavenGoesAsFarAsItsModulesNeedOfEachOther()
    {
        WorkspaceSnapshot snapshot = new(1, "root", JvmBuildSystem.Maven, "pom.xml", None,
        [
            Uses("core"),
            Uses("plain", new JvmSibling("core", "jar", "", "compile"), new JvmSibling("core", "test-jar", "", "test")),
            // guava-gwt.
            Uses("gwt", new JvmSibling("plain", "jar", "", "compile"), new JvmSibling("core", "jar", "tests", "provided")),
            // Keycloak's server, which unpacks another module's zip.
            Uses("themes"),
            Uses("server", new JvmSibling("themes", "zip", "", "compile")),
            Uses("unpacks", new JvmSibling("core", "jar", "tests", "packaged")),
            Uses("top", new JvmSibling("server", "jar", "", "compile")),
            // Its tests' need counts only where tests are compiled.
            Uses("tested", new JvmSibling("themes", "zip", "", "test")),
            Uses("both", new JvmSibling("tested", "jar", "", "compile"), new JvmSibling("core", "test-jar", "", "compile")),
        ]);
        string Phase(params string[] modules) => MavenBuildPlan.For(snapshot, modules).Phase;
        Assert.Equal("process-classes", Phase("core"));
        Assert.Equal("process-classes", Phase("plain"));
        Assert.Equal("test-compile", Phase("gwt"));
        Assert.Equal("package", Phase("server"));
        Assert.Equal("package", Phase("unpacks"));
        Assert.Equal("package", Phase("top"));
        Assert.Equal("process-classes", Phase("tested"));
        Assert.Equal("package", Phase("both"));
        Assert.Equal("package", Phase("."));
        Assert.Equal("test-compile", MavenBuildPlan.For(snapshot, ["core"], tests: true).Phase);

        Write("mvnw", "");
        Write("mvnw.cmd", "");
        TestFolders.MakeExecutable(Path.Combine(root, "mvnw"));
        string[] Arguments(string module, string task, params string[] more) => [.. new MavenJvmBuildAdapter { Registry = new JdkRegistry(null, () => [], root) }
            .Command(snapshot, new JvmBuildRequest(root, module, task, more)).ArgumentList];
        Assert.Equal(["-pl", "gwt", "-am", "test-compile"], Arguments("gwt", "classes"));
        // Packaging passes the phase that runs tests.
        Assert.Equal(["package", "-DskipTests"], Arguments(".", "classes"));
        Assert.Equal(["clean", "package", "-DskipTests"], Arguments(".", "clean", "process-classes"));
        Assert.Equal(["test"], Arguments(".", "test"));
    }

    [Fact]
    public async Task MavensGeneratorsAndSiblingsAreReadWithNoneOfThemRun()
    {
        const string Parent = "<parent><groupId>g</groupId><artifactId>top</artifactId><version>1</version></parent>";
        static string Pom(string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>" + body + "</project>";
        string fixture = WorkspaceImportTests.Copy("maven");
        foreach (string file in Directory.EnumerateFiles(Path.Combine(fixture, ".mvn"), "*", SearchOption.AllDirectories)) Write(Path.GetRelativePath(fixture, file), File.ReadAllText(file));
        foreach (string file in new[] { "mvnw", "mvnw.cmd" }) Write(file, File.ReadAllText(Path.Combine(fixture, file)));
        Write("pom.xml", Pom("<groupId>g</groupId><artifactId>top</artifactId><version>1</version><packaging>pom</packaging><modules><module>maker</module><module>made</module></modules>"));
        // Dubbo's own plugin, a module of its build: only its code says which phase its goal is for.
        Write("maker/pom.xml", Pom(Parent + "<artifactId>maker-maven-plugin</artifactId>"));
        Write("maker/src/main/java/m/Make.java", "package m;\n\n@Mojo(\n    name = \"make\",\n    defaultPhase = LifecyclePhase.GENERATE_SOURCES)\npublic class Make { }\n");
        Write("maker/src/main/java/m/Check.java", "package m;\n\n@Mojo(name = \"check\", defaultPhase = LifecyclePhase.VERIFY)\npublic class Check { }\n");
        Write("made/pom.xml", Pom(Parent + "<artifactId>made</artifactId><dependencies><dependency><groupId>g</groupId><artifactId>maker-maven-plugin</artifactId><version>1</version><type>test-jar</type><scope>test</scope></dependency></dependencies>"
            + "<build><plugins><plugin><groupId>g</groupId><artifactId>maker-maven-plugin</artifactId><version>1</version><executions><execution><goals><goal>make</goal><goal>check</goal></goals></execution>"
            + "<execution><id>tests</id><phase>generate-test-sources</phase><goals><goal>check</goal></goals></execution></executions></plugin></plugins></build>"));
        Write("made/src/main/java/a/A.java", "package a;\n\nclass A { }\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            JvmModule made = snapshot.Module("made")!;
            JvmGenerator main = Assert.Single(made.SourceSet("main")!.Generators);
            Assert.Equal(["maker-maven-plugin:make"], main.Producers);
            Assert.Equal(Path.Combine(root, "made", "target", "generated-sources"), main.Path, PathNames.Comparer);
            Assert.Equal(["maker-maven-plugin:check"], Assert.Single(made.SourceSet("test")!.Generators).Producers);
            Assert.Equal([new JvmSibling("maker", "test-jar", "", "test") { Target = snapshot.Module("maker")!.Key }], made.Siblings);
            Assert.Empty(snapshot.Module("maker")!.SourceSet("main")!.Generators);

            GeneratedSourceRoot State() => GeneratedSources.Of(snapshot).Single(at => at.Set.Id == "made:main");
            Assert.Equal(GeneratedSourceState.Missing, State().State);
            // What an annotation processor wrote is no plugin's.
            Write("made/target/generated-sources/annotations/a/P.java", "package a;\n\nclass P { }\n");
            Assert.Equal(GeneratedSourceState.Missing, State().State);
            string written = Write("made/target/generated-sources/made/a/M.java", "package a;\n\nclass M { }\n");
            Assert.Equal(GeneratedSourceState.Present, State().State);
            File.SetLastWriteTimeUtc(written, DateTime.UtcNow.AddDays(-1));
            Assert.Equal(GeneratedSourceState.Stale, State().State);
            JvmBuildRequest request = GeneratedSources.Request(snapshot, [State()]);
            Assert.Equal(("made", "process-classes"), (request.Module, request.Task));
        }
        finally { await ProjectHosts.ReleaseAsync(root); }
    }

    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    /// <summary>A Maven module by hand whose main set has these folders, of the kind given, and writes its classes to <paramref name="output"/>.</summary>
    private WorkspaceSnapshot Maven(string output, params (string Path, string Kind)[] sources)
    {
        string module = Path.Combine(root, "app");
        HostSourceSet main = new("app:main", "main", "main", false, [.. sources.Select(source => new HostSourceItem(Path.Combine(module, source.Path), source.Kind, false))],
            [Path.Combine(module, output)], null);
        HostBuildTarget app = new("app", ".", "app/pom.xml", "app", module, null, null, null, [main], null, null, null, null, null);
        return HostModel.ToSnapshot(new HostWorkspaceResult(1, root, "maven", Path.Combine(root, "pom.xml"), null, [new(".", root)], [app], null, null), Java);
    }

    /// <summary>What a build wrote since the import is read apart from it, in readings of their own: a file in a folder found there is
    /// compiled by its set's compile, and the answers had before, and the snapshot, stay as they were.</summary>
    [Fact]
    public void WhatABuildWroteIsReadApartFromTheImport()
    {
        WorkspaceSnapshot snapshot = Maven("target/classes", ("src/main/java", "java"));
        JvmModule app = snapshot.Modules[0];
        JvmSourceSet main = app.SourceSets[0];
        WorkspaceSnapshot compiled = snapshot with { Modules = [app with { Compilations = [new JvmCompilation(new(app.Key, "compile@default-compile"), "java", "jvm", false, [main.Key])] }] };
        string file = Write("app/target/generated-sources/made/m/Made.java", "package m;\n\nclass Made { }\n");
        WorkspaceQueries prior = compiled.Queries;
        Assert.False(prior.Has(file));
        Assert.True(prior.InGeneratedFolder(file));

        JvmObserved first = JvmObserved.Read(compiled, classes: new Dictionary<JvmSourceSetKey, string> { [main.Key] = Path.Combine(root, "kotlin-classes") }, cancel: TestContext.Current.CancellationToken);
        Assert.Same(compiled, first.Snapshot);
        Assert.Equal(1, first.Revision);
        Assert.Equal([Path.Combine(root, "app", "target", "generated-sources", "made")], first.Generated[main.Key], PathNames.Comparer);
        WorkspaceQueries observing = prior.Observing(first, TestContext.Current.CancellationToken);
        JvmFileContexts contexts = observing.ContextsFor(file);
        Assert.Equal("compile@default-compile", Assert.Single(contexts.Contexts).Compilation.Key.Name);
        Assert.Equal(JvmFileRole.Observed, Assert.Single(contexts.Members).Role);
        Assert.Equal([Path.Combine(root, "kotlin-classes")], observing.Context(new(app.Key, "compile@default-compile"))!.Classes);
        Assert.False(prior.ContextsFor(file).IsMember);
        Assert.Empty(prior.Context(new(app.Key, "compile@default-compile"))!.Classes);
        Assert.Same(main, compiled.Modules[0].SourceSets[0]);
        Assert.Equal([JvmSourceKind.MainJava], main.Roots.Select(at => at.Kind));

        File.Delete(file);
        JvmObserved second = JvmObserved.Read(compiled, first, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(2, second.Revision);
        Assert.Empty(second.Generated);
        Assert.True(observing.ContextsFor(file).IsMember);
    }

    /// <summary>A project never built: the notice says what its errors come from, and its button has the build write the sources.
    /// A folder that nothing misses is not spoken of.</summary>
    [AvaloniaFact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task TheNoticeOffersToGenerateWhatTheJavaServerMisses()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string fixture = WorkspaceImportTests.Copy("gradle");
        foreach (string file in new[] { "gradlew", "gradlew.bat", "gradle/wrapper/gradle-wrapper.jar", "gradle/wrapper/gradle-wrapper.properties" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
            File.Copy(Path.Combine(fixture, file), Path.Combine(root, file));
        }
        Write("settings.gradle", "include 'made', 'uses', 'idle'\n");
        const string Generates = """
            plugins { id 'java-library' }
            def generate = tasks.register('generate') {
                def out = layout.buildDirectory.dir('generated/sources/mine')
                outputs.dir(out)
                doLast { def f = new File(out.get().asFile, 'made/Made.java'); f.parentFile.mkdirs(); f.text = 'package made; public class Made { }' }
            }
            sourceSets.main.java.srcDir(generate)
            """;
        Write("made/build.gradle", Generates);
        Write("idle/build.gradle", Generates);
        Write("uses/build.gradle", "plugins { id 'java' }\ndependencies { implementation project(':made') }\n");
        string uses = Write("uses/src/main/java/u/Uses.java", "package u;\n\nclass Uses {\n    made.Made made;\n}\n");
        WorkspaceTrust.Trust(root);
        bool servers = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = true;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            WorkspaceSnapshot snapshot = window.Session!.Snapshot!;
            Assert.Equal([":made:generate"], Assert.Single(snapshot.Module("made")!.SourceSet("main")!.Generators).Producers);
            Assert.All(GeneratedSources.Of(snapshot), generated => Assert.Equal(GeneratedSourceState.Missing, generated.State));
            Assert.False(Directory.Exists(Path.Combine(root, "made", "build", "generated")));

            string Said() => $"{window.JavaLanguageClient?.Status} {string.Join("|", window.JavaLanguageClient?.Diagnostics.SelectMany(file => file.Value.Select(problem => problem.Message)) ?? [])}";
            await Wait.UntilAsync(() => window.GeneratedSourcesBanner.IsVisible, "the notice", Said, TimeSpan.FromMinutes(3), cancel: cancel);
            Assert.Equal("The build generates sources for made, and they are not there yet. Types in them show as errors until they are.", window.GeneratedSourcesText.Text);

            await window.GenerateSourcesAsync();
            Assert.True(File.Exists(Path.Combine(root, "made", "build", "generated", "sources", "mine", "made", "Made.java")));
            Assert.False(Directory.Exists(Path.Combine(root, "idle", "build", "generated")));
            Assert.False(window.GeneratedSourcesBanner.IsVisible);
            await Wait.UntilAsync(() => KotlinClassBridgeTests.Errors(window.JavaLanguageClient!, uses).Length == 0, "Java to see the generated class", Said, TimeSpan.FromMinutes(2), cancel: cancel);
        }
        finally
        {
            EditorWindow.StartsLanguageServersOnOpen = servers;
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
        }
    }
}
