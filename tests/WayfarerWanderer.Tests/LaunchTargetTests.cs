using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>What a name, a saved configuration or a test's selector comes to in a snapshot, seen by the processes it would start: the module
/// and the source set that are meant and no other of the name, or a refusal in words.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LaunchTargetTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-targets-");
    private readonly RecordedRuns runs = new();
    private readonly JvmToolchain jdk;

    public LaunchTargetTests()
    {
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd", "gradlew", "gradlew.bat" }) File.WriteAllText(Path.Combine(root, wrapper), "");
        TestFolders.MakeExecutable(Path.Combine(root, "mvnw"), Path.Combine(root, "gradlew"));
        jdk = new(Directory.CreateDirectory(Path.Combine(root, "jdk")).FullName, 21, null);
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(params string[] parts) => Path.Combine([root, .. parts]);

    /// <summary>A source set with a folder of its own and one output, that runs on it and <paramref name="uses"/>.</summary>
    private JvmSourceSet Set(string module, string name, params JvmClasspathEntry[] uses)
    {
        string source = Directory.CreateDirectory(At(module, "src", name)).FullName, output = At(module, "out", name);
        JvmSourceSetKey key = new(TestKeys.Module(module), name);
        return new($"{module}:{name}", name, name.EndsWith("est", StringComparison.Ordinal), [new(source, name.EndsWith("est", StringComparison.Ordinal) ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [output], uses,
            [new(output, null, $"{module}:{name}") { Target = key }, .. uses]) { Key = key };
    }

    private JvmModule Module(string id, string name, params JvmSourceSet[] sets) =>
        new(id, name, At(id), jdk, jdk, jdk, ["classes", "test"], [new JvmMainClass("demo.App", "")])
            { Key = TestKeys.Module(id), SourceSets = sets.Length > 0 ? sets : [Set(id, "main")] };

    private WorkspaceSnapshot Of(JvmBuildSystem system, params JvmModule[] modules) => new(1, root, system, At("build"), jdk, modules);

    private static JvmLaunchConfiguration App(string module, string set = "") => new() { Name = "App", Module = module, MainClass = "demo.App", SourceSet = set };

    private async Task<ProcessStartInfo> RunAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        JvmPreparedLaunch prepared = await new JvmLaunch(runs).PrepareAsync(snapshot, configuration, cancellationToken: Cancel);
        return prepared.Start!;
    }

    private static JsonElement Handed(ProcessStartInfo start)
    {
        const string property = "-Dwayfarer.run=";
        string encoded = Assert.Single(start.ArgumentList, argument => argument.StartsWith(property, StringComparison.Ordinal))[property.Length..];
        return JsonDocument.Parse(Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(encoded))).RootElement.Clone();
    }

    /// <summary>Maven's arguments without what tells it of this machine's JDKs.</summary>
    private static IEnumerable<string> Maven(ProcessStartInfo start) => start.ArgumentList.SkipWhile(argument => argument == "--global-toolchains" || argument.EndsWith(".xml", StringComparison.Ordinal));

    private static string Classpath(ProcessStartInfo start) => start.ArgumentList[start.ArgumentList.IndexOf("-cp") + 1];

    /// <summary>A configuration saved by a module's name, or its id in another case, is of the one module so called.</summary>
    [Theory]
    [InlineData("Shop")]
    [InlineData("APPS/shop")]
    public async Task AnOlderSavedNameIsTheOneModuleItCanMean(string saved)
    {
        JvmModule shop = Module("apps/shop", "Shop"), other = Module("core", "core");
        ProcessStartInfo java = await RunAsync(Of(JvmBuildSystem.Maven, other, shop), App(saved));
        Assert.Equal(["-pl", "apps/shop", "-am", "process-classes"], Maven(Assert.Single(runs.Starts)));
        Assert.Equal(At("apps/shop", "out", "main"), Classpath(java));

        runs.Starts.Clear();
        await new JvmBuild(runs).RunAsync(Of(JvmBuildSystem.Gradle, other, shop with { Id = "apps:shop" }), new JvmBuildRequest(root, saved.Replace('/', ':'), "classes", []), cancellationToken: Cancel);
        Assert.Contains(":apps:shop:classes", Assert.Single(runs.Starts).ArgumentList);
        Assert.Null(JvmProfilingLaunch.WhyNot(Of(JvmBuildSystem.Maven, other, shop), App(saved)));
    }

    /// <summary>Two modules of one id, or of one name, are never chosen between: every request says so, and names them.</summary>
    [Theory]
    [InlineData("tools", "tools", "tools", JvmBuildSystem.Maven)]
    [InlineData("tools", "tools", "tools", JvmBuildSystem.Gradle)]
    [InlineData("one", "two", "Util", JvmBuildSystem.Maven)]
    [InlineData("one", "two", "Util", JvmBuildSystem.Gradle)]
    public async Task ModulesOfOneNameAreRefusedAndNamed(string first, string second, string asked, JvmBuildSystem system)
    {
        JvmModule one = Module(first, "Util"), two = Module(second, "Util") with { Root = At("elsewhere"), Key = new(TestKeys.Build with { Root = "/other" }, ":") };
        WorkspaceSnapshot snapshot = Of(system, one, two);
        string run = (await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, App(asked)))).Message;
        Assert.Contains($"2 modules have that name: {first}", run, StringComparison.Ordinal);
        Assert.Contains(second, run, StringComparison.Ordinal);
        InvalidDataException built = await Assert.ThrowsAsync<InvalidDataException>(() => new JvmBuild(runs).RunAsync(snapshot, new JvmBuildRequest(root, asked, "classes", []), cancellationToken: Cancel));
        Assert.Equal(run, built.Message);
        // The menu's reason and the launch's are one.
        Assert.Equal(run.TrimEnd('.'), JvmProfilingLaunch.WhyNot(snapshot, App(asked)));
        Assert.Equal(run.TrimEnd('.'), JvmProfilingLaunch.WhyNotTests(snapshot, TestSelector.ForClass(system, asked, "demo.AppTest")));
        Assert.Empty(runs.Starts);
    }

    [Fact]
    public async Task AModuleThatCouldNotBeReadSaysWhy()
    {
        JvmModule torn = Module("app", "app") with { SourceSets = [], Problem = "the POM ends too soon" };
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, torn);
        Assert.Contains("the POM ends too soon", (await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, App("app")))).Message, StringComparison.Ordinal);
        Assert.Contains("the POM ends too soon", (await Assert.ThrowsAsync<InvalidDataException>(() =>
            new JvmBuild(runs).RunAsync(snapshot, new JvmBuildRequest(root, "app", "classes", []), cancellationToken: Cancel))).Message, StringComparison.Ordinal);
        Assert.Contains("the POM ends too soon", JvmProfilingLaunch.WhyNot(snapshot, App("app")), StringComparison.Ordinal);
        Assert.Empty(runs.Starts);
        // The whole project is the build tool's to judge.
        await new JvmBuild(runs).RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: Cancel);
        Assert.Single(runs.Starts);
    }

    /// <summary>A class that two sets have runs of the set that is named, with that set's classes and what it runs on; with none named it is
    /// refused, but for a configuration saved before one could be, which runs main's as it did.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClassOfTwoSetsRunsOfTheOneNamed(bool listed)
    {
        JvmClasspathEntry library = new(At("jmh.jar"), "org.openjdk.jmh:jmh-core:1.37", null);
        JvmSourceSet main = Set("app", "main"), jmh = Set("app", "jmh", library);
        // The import lists a class once, in the first set it finds it in: the other set has the file all the same.
        string source = Path.Combine(main.Roots[0].Path, "demo", "App.java"), shadow = Path.Combine(jmh.Roots[0].Path, "demo", "App.java");
        foreach (string file in new[] { source, shadow })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "package demo;\n\nclass App {\n    public static void main(String[] args) { }\n}\n");
        }
        JvmMainClass[] mains = listed ? [new("demo.App", source), new("demo.App", shadow) { SourceSet = "jmh" }] : [new("demo.App", source)];
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("app", "app", main, jmh) with { MainClasses = mains });

        string refused = (await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, App("app")))).Message;
        Assert.Contains("main, jmh", refused, StringComparison.Ordinal);
        // The menu asks the model alone, which has the class where it is listed.
        Assert.Equal(listed ? refused.TrimEnd('.') : null, JvmProfilingLaunch.WhyNot(snapshot, App("app")));
        Assert.Equal("jmh", Handed(await RunAsync(snapshot, App("app", "jmh"))).GetProperty("sourceSet").GetString());
        Assert.Equal("main", Handed(await RunAsync(snapshot, App("app", "main"))).GetProperty("sourceSet").GetString());

        // Begun from a file, a run is of the file's own set, though the import lists the class in another.
        Assert.Equal(("demo.App", "main"), EditorWindow.SelectLaunch(snapshot, source) is { } first ? (first.MainClass, first.SourceSet) : default);
        Assert.Equal(("demo.App", "jmh"), EditorWindow.SelectLaunch(snapshot, shadow) is { } second ? (second.MainClass, second.SourceSet) : default);

        // Hot Reload's task runs the main set, whichever class it is given.
        JvmTarget hot = JvmTarget.Resolve(snapshot, App("app", "jmh"));
        Assert.Contains("'jmh'", ComposeHotReload.WhyNot(hot, "demo.App"), StringComparison.Ordinal);
        Assert.Equal(ComposeHotReload.WhyNot(hot, "demo.App") + ".", Assert.Throws<InvalidDataException>(() => ComposeHotReload.RunCommand(hot, "demo.App", [])).Message);

        // An agent names the set as it is shown.
        Assert.Equal("jmh", EditorWindow.MainCalled(snapshot, "app:jmh: App")?.SourceSet);
        if (listed) Assert.Contains("app:main: demo.App, app:jmh: demo.App", Assert.Throws<ArgumentException>(() => EditorWindow.MainCalled(snapshot, "app: demo.App")).Message, StringComparison.Ordinal);
        else Assert.Equal(("app", "main"), EditorWindow.MainCalled(snapshot, "app: demo.App") is { } called ? (called.Module, called.SourceSet) : default);
        // What is picked with no file is of the set the import lists it in, and never refused.
        Assert.Equal("main", EditorWindow.SelectLaunch(snapshot, null)?.SourceSet);
        Assert.Equal("main", Handed(await RunAsync(snapshot, EditorWindow.SelectLaunch(snapshot, null)!)).GetProperty("sourceSet").GetString());
        Assert.Equal("lib:core", EditorWindow.MainCalled(Of(JvmBuildSystem.Gradle, Module("core", "core"), Module("lib/core", "core") with { Id = "lib:core" }), "lib:core:demo.App")?.Module);

        LaunchConfigurationStore store = new(At("launches"));
        await store.SaveAsync(App("app"), Cancel);
        Assert.Equal("main", Handed(await RunAsync(snapshot, Assert.Single(await store.ListAsync(Cancel)))).GetProperty("sourceSet").GetString());
        Assert.Equal("main", Handed(await RunAsync(snapshot, store.Find("app", "demo.App")!)).GetProperty("sourceSet").GetString());

        // Launched directly, as one that names its JDK is: compiled by the set's own task, and run on the set's own classpath.
        JdkRegistry registry = new(null, () => [], At("no-intellij"));
        registry.Add(FakeJdk("named", "21.0.5"), "named-21");
        JvmLaunch launch = new(runs, environment: new JdkEnvironment(registry, new ProjectJdkChoices(null)));
        runs.Starts.Clear();
        ProcessStartInfo java = (await launch.PrepareAsync(snapshot, App("app", "jmh") with { Jdk = "named-21", WorkingDirectory = At("work") }, cancellationToken: Cancel)).Start!;
        Assert.Contains(":app:jmhClasses", Assert.Single(runs.Starts).ArgumentList);
        Assert.Equal(string.Join(Path.PathSeparator, jmh.Outputs[0], library.Path), Classpath(java));
        Assert.StartsWith(At("named"), java.FileName, StringComparison.Ordinal);
        Assert.Equal(At("work"), java.WorkingDirectory);
    }

    /// <summary>A configuration without a set is kept as one always was, and an older file is one; which of them a run takes goes by the set.</summary>
    [Fact]
    public async Task AConfigurationIsKeptWithTheSetItNamesAndNoOther()
    {
        LaunchConfigurationStore store = new(At("launches"));
        await store.SaveAsync(App("app") with { Id = "older", Arguments = ["kept"] }, Cancel);
        string text = await File.ReadAllTextAsync(At("launches", "older.json"), Cancel);
        Assert.DoesNotContain("sourceSet", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("saved", text, StringComparison.OrdinalIgnoreCase);
        JvmLaunchConfiguration older = Assert.Single(await store.ListAsync(Cancel));
        Assert.Equal(("", true), (older.SourceSet, older.IsSaved));
        await store.SaveAsync(App("app", "jmh") with { Id = "newer" }, Cancel);
        Assert.Equal("jmh", (await store.LoadAsync("newer", Cancel))!.SourceSet);

        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("app", "Shop", Set("app", "main"), Set("app", "jmh")));
        IReadOnlyList<JvmLaunchConfiguration> saved = await store.ListAsync(Cancel);
        JvmLaunchConfiguration? Taken(string module, string set) => JvmTarget.Saved(saved, snapshot, App(module, set));
        Assert.Equal("newer", Taken("shop", "jmh")!.Id);
        // One that names no set goes on being the class's, of the set that is asked for.
        Assert.Equal(("older", "main"), (Taken("app", "main")!.Id, Taken("app", "main")!.SourceSet));
        Assert.Equal("older", Taken("app", "")!.Id);
        saved = [.. saved.Where(item => item.Id == "newer")];
        Assert.Equal("newer", Taken("app", "")!.Id);
        Assert.Null(Taken("app", "main"));
        saved = [.. saved, saved[0] with { Id = "third", SourceSet = "main" }];
        Assert.Null(Taken("app", ""));
        Assert.Equal("third", Taken("app", "main")!.Id);
        Assert.Null(Taken("gone", "jmh"));
    }

    /// <summary>Read again since, the project's own build tool needs only that the target is there and to be told from others; the command Wayfarer
    /// made has to be the same made again, on the JDK and in the folder the configuration gives, or else the module's.</summary>
    [Fact]
    public void ATargetIsLookedForAgainByItsKeys()
    {
        JdkRegistry registry = new(null, () => [], At("no-intellij"));
        registry.Add(FakeJdk("named", "21.0.5"), "named-21");
        JdkEnvironment environment = new(registry, new ProjectJdkChoices(null));
        JvmSourceSet main = Set("app", "main"), jmh = Set("app", "jmh");
        JvmModule app = Module("app", "app", main, jmh);
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, app);
        string? Said(WorkspaceSnapshot? now, bool own, JvmLaunchConfiguration? of = null)
        {
            JvmLaunchConfiguration configuration = of ?? App("app", "jmh");
            return Record.Exception(JvmLaunch.Ready(JvmTarget.Resolve(snapshot, configuration), configuration, own, () => now, Cancel, environment))?.Message;
        }
        JvmModule Other(Func<JvmSourceSet, JvmSourceSet> change) => app with { SourceSets = [main, change(jmh)] };
        const string Changed = "The project changed while 'app' was building. Run it again.";

        JvmToolchain newer = new(At("newer"), 22, null);
        foreach (WorkspaceSnapshot same in new[] { snapshot, Of(JvmBuildSystem.Gradle, Module("core", "core"), app with { Name = "Renamed" }),
            // What the program is no part of: what the build tool compiles it with, and the main set beside its own.
            Of(JvmBuildSystem.Gradle, Other(set => set with { Jdk = newer })), Of(JvmBuildSystem.Gradle, app with { SourceSets = [jmh] }) })
        {
            Assert.Null(Said(same, own: true));
            Assert.Null(Said(same, own: false));
        }
        // A provider that has no model is not the same as none being asked.
        Assert.Contains("no model now", Said(null, own: false), StringComparison.Ordinal);
        foreach (JvmModule changed in new[]
        {
            Other(set => set with { RuntimeClasspath = [.. set.RuntimeClasspath, new(At("more.jar"), null, null)] }),
            app with { RuntimeToolchain = newer },
            app with { Root = At("moved") },
        })
        {
            Assert.Equal(Changed, Said(Of(JvmBuildSystem.Gradle, changed), own: true));
            Assert.Null(Said(Of(JvmBuildSystem.Gradle, changed), own: false));
        }
        foreach (WorkspaceSnapshot gone in new[]
        {
            Of(JvmBuildSystem.Gradle, Module("core", "core")),
            Of(JvmBuildSystem.Gradle, app with { SourceSets = [main] }),
            Of(JvmBuildSystem.Gradle, app with { SourceSets = [], Problem = "its build file is wrong" }),
            Of(JvmBuildSystem.Gradle, app, app with { Key = TestKeys.Module("another") }),
        })
        {
            Assert.Contains("not in it as it was", Said(gone, own: true), StringComparison.Ordinal);
            Assert.Contains("not in it as it was", Said(gone, own: false), StringComparison.Ordinal);
        }

        // On a JDK and in a folder of the configuration's own, what the module has of them is nothing to it.
        JvmLaunchConfiguration given = App("app", "jmh") with { Jdk = "named-21", WorkingDirectory = app.Root };
        Assert.Null(Said(Of(JvmBuildSystem.Gradle, app with { RuntimeToolchain = newer, Root = At("moved") }), own: true, given));
        // But one that is too old by now for what the module compiles for runs nothing.
        Assert.Equal(Changed, Said(Of(JvmBuildSystem.Gradle, app with { CompileToolchain = newer }), own: true, given));
        // What Wayfarer compiled an IntelliJ module with is part of what it runs.
        JvmModule Compiled(string argument) => app with
        {
            SourceSets = [main with { Compile = new(app.Key, "main") }],
            Compilations = [new(new(app.Key, "main"), "java", "jvm", false, [main.Key]) { Options = JvmCompilerSettings.From(new HostCompiler(Release: "17", Arguments: [argument])) }],
        };
        JvmTarget idea = JvmTarget.Resolve(Of(JvmBuildSystem.Idea, Compiled("-g")), App("app"));
        Assert.Null(Record.Exception(JvmLaunch.Ready(idea, App("app"), true, () => Of(JvmBuildSystem.Idea, Compiled("-g")), Cancel)));
        Assert.Equal(Changed, Record.Exception(JvmLaunch.Ready(idea, App("app"), true, () => Of(JvmBuildSystem.Idea, Compiled("-parameters")), Cancel))?.Message);
    }

    /// <summary>A build goes on with exactly what it was asked for: its own set and task, whatever became of the module's others.</summary>
    [Theory]
    [InlineData("jmh", "", true)]
    [InlineData("main", "", false)]
    [InlineData("main jmh", "", true)]
    [InlineData("main integration", "integration", true)]
    [InlineData("main integration", "", false)]
    public async Task ABuildIsOfTheSetAndTaskItWasAskedFor(string sets, string tasks, bool starts)
    {
        JvmSourceSet[] Sets(string names) => [.. names.Split(' ').Select(name => Set("app", name) with { IsTest = name == "integration" })];
        bool tests = sets.Contains("integration", StringComparison.Ordinal);
        WorkspaceSnapshot before = Of(JvmBuildSystem.Gradle, Module("app", "app", Sets(tests ? "main integration" : "main jmh")) with { Tasks = ["integration"] });
        WorkspaceSnapshot now = Of(JvmBuildSystem.Gradle, Module("app", "app", Sets(sets)) with { Tasks = tasks.Split(' ') });
        JvmBuildRequest request = JvmBuildRequest.Of(tests ? JvmTarget.ForTests(before, TestSelector.ForClass(JvmBuildSystem.Gradle, "app", "demo.Flow") with { SourceSet = "integration" }).Target!
            : JvmTarget.Resolve(before, App("app", "jmh")));
        Task<ProcessResult> asked = runs.WithoutLocalJdks(root).RunAsync(before, request, cancellationToken: Cancel, now: () => now);
        if (starts) await asked;
        else await Assert.ThrowsAsync<TargetChangedException>(() => asked);
        Assert.Equal(starts ? [tests ? ":app:integration" : ":app:jmhClasses"] : [], runs.Starts.Select(start => start.ArgumentList[0]));
    }

    /// <summary>Two modules Gradle's command line would name alike are neither of them run; a module that says no path has its id for it.</summary>
    [Fact]
    public async Task ModulesOfOneGradlePathAreRefused()
    {
        JvmModule Compiled(JvmModule module, string selector) => module with
        {
            Compilations = [new(new(module.Key, "compileJava"), "java", "jvm", false, [module.SourceSets[0].Key]) { Selector = selector }],
        };
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Compiled(Module("kit", "kit"), ":tools:compileJava"), Module("tools", "tools"), Module("app", "app"));
        foreach (string module in new[] { "kit", "tools" })
            Assert.Contains("Gradle would take 'tools'", (await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, App(module)))).Message, StringComparison.Ordinal);
        Assert.Contains(":app:wayfarerRun", (await RunAsync(snapshot, App("app"))).ArgumentList);
    }

    /// <summary>What makes other languages' classes, and generated sources, is of the sets it makes them for: gone as the build is about to start,
    /// no obsolete task is run for them.</summary>
    [Fact]
    public async Task ABuildForSeveralSetsIsOfThem()
    {
        JvmSourceSet Kotlin(string module)
        {
            JvmSourceSet set = Set(module, "main");
            File.WriteAllText(Path.Combine(set.Roots[0].Path, "A.kt"), "class A");
            return set with { Roots = [new(set.Roots[0].Path, JvmSourceKind.MainKotlin)], Generators = [new(At(module, "made"), [$":{module}:generate"])] };
        }
        JvmModule app = Module("app", "app", Kotlin("app")), core = Module("core", "core", Kotlin("core"));
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, app, core);
        JvmBuildRequest bridge = LanguageClassBridge.CompileRequest(snapshot, LanguageClassBridge.Parts(snapshot))!;
        IReadOnlyList<GeneratedSourceRoot> missing = GeneratedSources.Of(snapshot);
        foreach (JvmBuildRequest request in new[] { bridge, GeneratedSources.Request(snapshot, missing) })
        {
            await Assert.ThrowsAsync<TargetChangedException>(() => new JvmBuild(runs).RunAsync(snapshot, request, cancellationToken: Cancel, now: () => Of(JvmBuildSystem.Gradle, app)));
            Assert.Empty(runs.Starts);
            await new JvmBuild(runs).RunAsync(snapshot, request, cancellationToken: Cancel, now: () => Of(JvmBuildSystem.Gradle, core, app));
            Assert.Single(runs.Starts);
            runs.Starts.Clear();
        }
        // A generator that writes the folder no more, of a set that is there, is asked for nothing; one that has another task now, for that.
        WorkspaceSnapshot now = Of(JvmBuildSystem.Gradle, app with { SourceSets = [app.SourceSets[0] with { Generators = [] }] },
            core with { SourceSets = [core.SourceSets[0] with { Generators = [new(At("core", "made"), [":core:write"])] }] });
        JvmBuildRequest again = GeneratedSources.Request(now, missing);
        Assert.Equal((":core:write", "--continue"), (again.Task, string.Join(' ', again.AdditionalArguments)));
        Assert.Contains("'app'", Assert.Throws<InvalidDataException>(() => GeneratedSources.Request(now, [missing[0]])).Message, StringComparison.Ordinal);
    }

    /// <summary>Wayfarer's compile writes to the folder the main set declares, and to none that another has a part in: not one is cleaned.</summary>
    [Theory]
    [InlineData("none", "has no output directory")]
    [InlineData("another", "is where module 'core' writes to")]
    [InlineData("around", "is where module 'core' writes to")]
    [InlineData("spelled", "is where module 'core' writes to")]
    public async Task AFolderThatIsNotTheModulesOwnIsNotCompiledTo(string where, string why)
    {
        string shared = Directory.CreateDirectory(At("classes", "core")).FullName;
        JvmSourceSet core = Set("core", "main") with { Outputs = [shared] };
        string? output = where switch
        {
            "none" => null,
            "another" => shared,
            "around" => At("classes"),
            _ => OperatingSystem.IsWindows() ? shared.ToUpperInvariant() : Directory.CreateSymbolicLink(At("link"), shared).FullName,
        };
        // Its programs run on the other's classes first: that is no folder of its own.
        JvmSourceSet main = Set("app", "main") with { Outputs = output is null ? [] : [output], RuntimeClasspath = [new(shared, null, "core:main") { Target = core.Key }] };
        File.WriteAllText(Path.Combine(main.Roots[0].Path, "A.java"), "class A { }");
        string kept = Path.Combine(shared, "Kept.class");
        File.WriteAllText(kept, "");
        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => new JvmBuild(runs).RunAsync(Of(JvmBuildSystem.Idea, Module("app", "app", main), Module("core", "core", core)),
            new JvmBuildRequest(root, "app", "classes", []), cancellationToken: Cancel));
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(kept));
        Assert.Empty(runs.Starts);
    }

    /// <summary>A module whose output folder has the project, itself or its sources in it is compiled there, and no class there is cleaned away.</summary>
    [Theory]
    [InlineData("project")]
    [InlineData("module")]
    [InlineData("sources")]
    [InlineData("own")]
    public async Task ClassesAreCleanedOnlyOutOfAFolderOfTheirOwn(string where)
    {
        string output = where switch { "project" => root, "module" => At("app"), "sources" => At("app", "src"), _ => At("classes", "app") };
        JvmSourceSet main = Set("app", "main") with { Outputs = [output] };
        File.WriteAllText(Path.Combine(main.Roots[0].Path, "A.java"), "class A { }");
        string kept = Path.Combine(Directory.CreateDirectory(output).FullName, "Kept.class");
        File.WriteAllText(kept, "");
        await new JvmBuild(runs).RunAsync(Of(JvmBuildSystem.Idea, Module("app", "app", main)), new JvmBuildRequest(root, "app", "classes", []), cancellationToken: Cancel);
        Assert.Single(runs.Starts);
        Assert.Equal(where != "own", File.Exists(kept));
    }

    /// <summary>Stopped as it goes through an IntelliJ module's files, a build leaves the classes there.</summary>
    [Fact]
    public async Task ACompileStoppedAmongItsFilesCleansNothingMore()
    {
        JvmSourceSet main = Set("app", "main");
        File.WriteAllText(Path.Combine(main.Roots[0].Path, "A.java"), "class A { }");
        string kept = Path.Combine(Directory.CreateDirectory(main.Outputs[0]).FullName, "Kept.class");
        File.WriteAllText(kept, "");
        using CancellationTokenSource stop = new();
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Idea, Module("app", "app", main));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new JvmBuild(runs).RunAsync(snapshot, new JvmBuildRequest(root, "app", "classes", []), cancellationToken: stop.Token, now: () =>
        {
            stop.Cancel();
            return snapshot;
        }));
        Assert.True(File.Exists(kept));
        Assert.Empty(runs.Starts);
    }

    /// <summary>A file is of the set that compiles it: one a set's patterns leave out is not that set's, whichever comes first, and the answer is one
    /// whether the snapshot's own are made yet or not. Where two have it alike it is drawn of the first, and run of neither.</summary>
    [Fact]
    public async Task AFileIsRunOfTheOneSetThatCompilesIt()
    {
        JvmSourceSet main = Set("app", "main"), other = Set("app", "other") with { Roots = main.Roots };
        string file = Path.Combine(main.Roots[0].Path, "demo", "App.java");
        JvmModule Compiled(params string[] excluded)
        {
            JvmCompilation One(JvmSourceSet set, string[] excludes) => new(new(TestKeys.Module("app"), $"compile-{set.Name}"), "java", "jvm", false, [set.Key])
                { Options = JvmCompilerSettings.From(new HostCompiler(Excludes: excludes)) };
            return Module("app", "app", main, other) with { Compilations = [One(main, excluded), One(other, [])], MainClasses = [new("demo.App", file)] };
        }
        foreach (bool ready in new[] { false, true })
        {
            async Task<WorkspaceSnapshot> Having(JvmModule module)
            {
                WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, module);
                if (ready) await snapshot.PrepareQueriesAsync(Cancel);
                return snapshot;
            }
            WorkspaceSnapshot excluding = await Having(Compiled("demo/**"));
            Assert.Equal("other", JvmTarget.OfFile(excluding, file)!.SetName);
            Assert.Equal("other", JvmTarget.ForFile(excluding, file).Target!.SetName);
            Assert.Equal("other", EditorWindow.SelectLaunch(excluding, file)!.SourceSet);

            WorkspaceSnapshot alike = await Having(Compiled());
            Assert.Equal("main", JvmTarget.OfFile(alike, file)!.SetName);
            (JvmTarget? none, string? whyNot) = JvmTarget.ForFile(alike, file);
            Assert.Null(none);
            Assert.Contains("app:main, app:other", whyNot, StringComparison.Ordinal);
        }
        // A module chosen before that is not there now is not replaced by another with the class.
        TestCaretTarget chosen = new(null, "demo.App", "gone", null);
        Assert.Contains("'gone' is not in this project", EditorWindow.ModuleOf(Of(JvmBuildSystem.Gradle, Compiled()), chosen).WhyNot, StringComparison.Ordinal);
    }

    /// <summary>A file asked of as the snapshot's answers are being made has its set all the same, by them or without them.</summary>
    [Fact]
    public async Task AFileHasItsSetWhileTheAnswersAreMade()
    {
        JvmModule app = Module("app", "app", Set("app", "main"), Set("app", "other"));
        string file = At("app", "src", "other", "A.java");
        for (int again = 0; again < 300; again++)
        {
            WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, app);
            Task<WorkspaceQueries?> made = snapshot.PrepareQueriesAsync(Cancel);
            do Assert.Equal("other", JvmTarget.OfFile(snapshot, file)!.SetName);
            while (!made.IsCompleted);
            await made;
        }
    }

    /// <summary>Where another execution's set is called <c>main</c> too and is listed first, the module's own main set, the one of that key, gives the target's outputs and
    /// its classpath, a program's and a preview's: with what it is compiled with where the build resolved nothing to run it on. A preview's is the set's in the set's own order, what is there twice
    /// included, after the previewer's jar; an output that the set's lacks comes last, as in a program's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheMainSetsOutputsAndClasspathAreOfOneSet(bool resolved)
    {
        string own = At("own.jar"), shared = At("shared.jar"), theirs = At("theirs.jar"), output = Directory.CreateDirectory(At("app", "out", "main")).FullName;
        Directory.CreateDirectory(At("app", "out", "extra"));
        JvmSourceSet main = Set("app", "main", new(own, "demo:own:1", null), new(shared, "demo:shared:1", null), new(own, "demo:own:1", null)), extra = Set("app", "extra", new JvmClasspathEntry(theirs, "demo:theirs:1", null))
            with { Name = "main", Key = new(TestKeys.Module("app"), "execution:main") };
        if (!resolved) main = main with { RuntimeClasspath = [] };
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, Module("app", "app", extra, main));
        JvmModule app = snapshot.Modules[0];

        JvmTarget target = JvmTarget.To(snapshot, app);
        Assert.Equal(main.Key, target.Set);
        Assert.Equal((main.Key, extra.Key), (app.SourceSet("main")!.Key, app.SourceSet("execution:main")!.Key));
        Assert.Equal([output], target.Outputs);
        Assert.Equal(resolved ? [output, own, shared, own] : [], target.Runtime);
        Assert.Equal(resolved ? [output, own, shared, own] : [own, shared, own], target.Classpath);
        // A program is not started on what a set is compiled with, nor on the other set's.
        if (resolved) Assert.Equal(string.Join(Path.PathSeparator, output, own, shared, own), Classpath(await RunAsync(snapshot, App("app", "main"))));
        else Assert.Contains("has no runtime classpath", (await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, App("app", "main")))).Message, StringComparison.Ordinal);
        foreach (JvmSourceSet? asked in new[] { target.In, null })
        {
            ProcessStartInfo preview = Previewer.Fxml.Command(app, asked, "previewer.jar").Start!;
            string[] expected = resolved ? ["previewer.jar", output, own, shared, own] : ["previewer.jar", own, shared, own, output];
            Assert.Equal(expected, Classpath(preview).Split(Path.PathSeparator));
            Assert.Equal(expected[1..], DirectJvmLaunchAdapter.LaunchClasspath(target));
        }
        // The other execution's set, asked for by its own key, is as whole.
        JvmTarget other = JvmTarget.To(snapshot, app, app.SourceSets[0]);
        Assert.Equal((extra.Key, At("app", "out", "extra")), (other.Set, other.Output));
        Assert.Equal([At("app", "out", "extra"), theirs], other.Classpath);
        Assert.Equal(["previewer.jar", At("app", "out", "extra"), theirs], Classpath(Previewer.Fxml.Command(app, other.In, "previewer.jar").Start!).Split(Path.PathSeparator));
    }

    /// <summary>What takes a module whole goes by that same main set: its classpath, whether it draws with Compose, Wayfarer's own compile of it with its forms, and which modules are compiled before it.</summary>
    [Fact]
    public void AModuleTakenWholeHasTheClasspathOfItsOwnMainSet()
    {
        string compose = At("androidx.compose.runtime", "runtime-desktop-1.12.1.jar"), own = At("own.jar");
        JvmModule core = Module("core", "core");
        JvmClasspathEntry usesCore = new(core.SourceSets[0].Outputs[0], null, "core:main") { Target = core.SourceSets[0].Key };
        JvmSourceSet main = Set("app", "main", new(own, "demo:own:1", null), usesCore), extra = Set("app", "extra", new JvmClasspathEntry(compose, null, null))
            with { Name = "main", Key = new(TestKeys.Module("app"), "execution:main") };
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Idea, Module("app", "app", extra, main), core);
        JvmModule app = snapshot.Modules[0];

        Assert.Equal([own, usesCore.Path], app.Classpath.Compile);
        Assert.Equal([main.Outputs[0], own, usesCore.Path], app.Classpath.Runtime);
        Assert.Equal(["core", "app"], IdeaJvmBuildAdapter.CompileOrder(snapshot, app).Select(module => module.Id));
        Assert.False(ComposeHotReload.UsesCompose(app));
        Assert.Equal(["--output", main.Outputs[0], "--classpath", own, "--classpath", usesCore.Path], FormCompiler.Arguments(snapshot, app, []).Take(6));
        string[] made = [.. IdeaJvmBuildAdapter.Made(JvmTarget.To(snapshot, app))];
        Assert.Contains(own, made);
        Assert.DoesNotContain(compose, made);
        // The other way about, Compose is the main set's own.
        Assert.True(ComposeHotReload.UsesCompose(Module("app", "app", extra with { CompileClasspath = [], RuntimeClasspath = [] }, main with { RuntimeClasspath = extra.RuntimeClasspath })));
    }

    /// <summary>A saved configuration names the main set, and its module builds nothing now, so it has no sets. The name is taken as it is where none is named, and any other is refused for what it
    /// is; a module that could not be read is refused for that, whatever is named.</summary>
    [Fact]
    public void TheMainSetMayBeNamedOfAModuleThatHasNoSets()
    {
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("app", "app") with { SourceSets = [] });
        (JvmTarget? named, string? whyNot) = JvmTarget.ForLaunch(snapshot, App("app", "main"));
        Assert.Null(whyNot);
        Assert.Equal((snapshot.Modules[0].Key, null, "main"), (named!.Module, named.Set, named.SetName));
        Assert.NotNull(JvmTarget.ForLaunch(snapshot, App("app")).Target);
        (JvmTarget? wrong, string? refused) = JvmTarget.ForLaunch(snapshot, App("app", "mian"));
        Assert.Null(wrong);
        Assert.Equal("Module 'app' has no source set 'mian' now. It has none.", refused);
        WorkspaceSnapshot failed = Of(JvmBuildSystem.Gradle, snapshot.Modules[0] with { Problem = "its build file is wrong" });
        foreach (string set in new[] { "", "main", "mian" })
            Assert.Equal((null, "Module 'app' could not be read: its build file is wrong"), JvmTarget.ForLaunch(failed, App("app", set)));
    }

    /// <summary>An execution of Maven's compiler may be called as the module's own main set is: a main in its folder is run of it.</summary>
    [Fact]
    public async Task AMainOfAnExecutionCalledMainIsRunOfTheExecution()
    {
        JvmSourceSet main = Set("app", "main"), extra = Set("app", "extra") with { Name = "main", Key = new(TestKeys.Module("app"), "execution:main") };
        string file = Path.Combine(extra.Roots[0].Path, "demo", "App.java");
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, Module("app", "app", main, extra) with { MainClasses = [new("demo.App", file)] });
        foreach (JvmLaunchConfiguration launch in new[] { EditorWindow.SelectLaunch(snapshot, file)!, EditorWindow.SelectLaunch(snapshot, null)!, EditorWindow.MainCalled(snapshot, "demo.App")! })
        {
            Assert.Equal("execution:main", launch.SourceSet);
            Assert.Equal(extra.Outputs[0], Classpath(await RunAsync(snapshot, launch)));
        }
        // Named by nothing but the class, it is found where it is listed.
        Assert.Equal(extra.Outputs[0], Classpath(await RunAsync(snapshot, App("app"))));
        Assert.Equal("main", JvmTarget.Resolve(snapshot, App("app", "main")).Set!.Name);
    }

    /// <summary>A configuration saved with the name that an execution's set is shown by is the one of its main class still, with what it was given; one saved of the module's own
    /// main set is not taken for that of an execution called <c>main</c>.</summary>
    [Fact]
    public void AConfigurationSavedByASetsShownNameIsStillItsOwn()
    {
        JvmSourceSet Execution(string name) => Set("app", name) with { Key = new(TestKeys.Module("app"), "execution:" + name) };
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, Module("app", "app", Set("app", "main"), Execution("extra"), Execution("again") with { Name = "main", Key = new(TestKeys.Module("app"), "execution:main") }));
        JvmLaunchConfiguration extra = App("app", "extra") with { Id = "extra", Arguments = ["kept"] }, main = App("app", "main") with { Id = "main", Arguments = ["main's"] };

        JvmLaunchConfiguration found = JvmTarget.Saved([main, extra], snapshot, App("app", "execution:extra"))!;
        Assert.Equal(("extra", "extra"), (found.Id, found.SourceSet));
        Assert.Equal(["kept"], found.Arguments);
        Assert.Equal("execution:extra", JvmTarget.Resolve(snapshot, found).Set!.Name);
        // One that says the key is before one that says the name.
        Assert.Equal("key", JvmTarget.Saved([extra, App("app", "execution:extra") with { Id = "key" }], snapshot, App("app", "execution:extra"))!.Id);
        // Two that say one set in two ways are of one set.
        Assert.Equal("extra", JvmTarget.Saved([extra, App("app", "execution:extra") with { Id = "key" }], snapshot, App("app"))!.Id);
        Assert.Null(JvmTarget.Saved([main, extra], snapshot, App("app")));

        Assert.Null(JvmTarget.Saved([main, extra], snapshot, App("app", "execution:main")));
        Assert.Equal("main", JvmTarget.Saved([main, extra], snapshot, App("app", "main"))!.Id);
        Assert.Equal("main", JvmTarget.Resolve(snapshot, main).Set!.Name);
    }

    /// <summary>A folder that a module's main set shares with an execution called <c>main</c> is opened by the Java server in the module's own main set.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASharedFolderIsTheMainSetsOwn(bool mainFirst)
    {
        JvmSourceSet main = Set("app", "main"), extra = Set("app", "extra") with { Name = "main", Key = new(TestKeys.Module("app"), "execution:main"), Roots = main.Roots };
        File.WriteAllText(Path.Combine(main.Roots[0].Path, "App.java"), "class App { }\n");
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, mainFirst ? Module("app", "app", main, extra) : Module("app", "app", extra, main));
        string note = Assert.Single(JdtWorkspaceModels.Of(snapshot.Queries.Observing(JvmObserved.Read(snapshot, cancel: Cancel), Cancel)).Notes);
        Assert.Contains("is in 2 source sets", note, StringComparison.Ordinal);
        Assert.EndsWith("opens its files in app:main.", note, StringComparison.Ordinal);
    }

    /// <summary>Tests chosen of a Gradle source set are not run by the task <c>test</c> once their module has no sets: it is said, and nothing runs. Those that name no set go on as they did.</summary>
    [Theory]
    [InlineData("integration")]
    [InlineData("test")]
    [InlineData("main")]
    public async Task TestsOfASetOfAModuleWithoutSetsAreRefused(string set)
    {
        WorkspaceSnapshot had = Of(JvmBuildSystem.Gradle, Module("app", "app", Set("app", "main"), Set("app", "test"), Set("app", "integration") with { IsTest = true }) with { Tasks = ["test", "integration"] });
        WorkspaceSnapshot snapshot = had with { Modules = [had.Modules[0] with { SourceSets = [] }] };
        TestSelector flow = TestSelector.ForClass(JvmBuildSystem.Gradle, "app", "demo.FlowTest");
        foreach (TestSelector named in new[] { flow with { SourceSet = set }, TestSelector.ForModule(JvmBuildSystem.Gradle, "app") with { SourceSet = set } })
        {
            Assert.Equal(set == "integration" ? set : "test", JvmTarget.ForTests(had, named).Target!.Task);
            Assert.Equal((null, $"Module 'app' has no source set '{set}' now. It has none."), JvmTarget.ForTests(snapshot, named));
            Assert.Equal((null, $"Module 'app' has no source set '{set}' now. It has none."), await JvmTarget.ForTestsAsync(snapshot, named, Cancel));
        }
        Assert.Equal("test", (await JvmTarget.ForTestsAsync(snapshot, flow, Cancel)).Target!.Task);
        // Maven's tests are its own to find: the set is not asked for there.
        Assert.Null(JvmTarget.ForTests(snapshot with { BuildSystem = JvmBuildSystem.Maven }, flow with { SourceSet = set }).WhyNot);
    }

    /// <summary>A file at the same place in another set makes the class that set's only where it declares it.</summary>
    [Theory]
    [InlineData("package other;\n\nclass App {\n    public static void main(String[] args) { }\n}\n")]
    [InlineData("package demo;\n\nclass App {\n}\n")]
    [InlineData("long")]
    public async Task AFileOfTheNameThatDeclaresNoSuchMainIsNoShadow(string text)
    {
        JvmSourceSet main = Set("app", "main"), jmh = Set("app", "jmh");
        const string Declares = "package demo;\n\nclass App {\n    public static void main(String[] args) { }\n}\n";
        string source = Path.Combine(main.Roots[0].Path, "demo", "App.java"), beside = Path.Combine(jmh.Roots[0].Path, "demo", "App.java");
        foreach (string file in new[] { source, beside }) Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(source, Declares);
        File.WriteAllText(beside, text == "long" ? Declares + new string(' ', 1 << 20) : text);
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("app", "app", main, jmh) with { MainClasses = [new("demo.App", source)] });
        Assert.Equal("main", Handed(await RunAsync(snapshot, App("app"))).GetProperty("sourceSet").GetString());
    }

    /// <summary>An agent's words mean the module of that exact id before any other, and one class of one set, or are refused with what there is.</summary>
    [Fact]
    public void AnAgentsWordsMeanOneModuleSetAndClass()
    {
        // One module is called as another's id is.
        JvmModule core = Module("core", "Server"), named = Module("apps/core", "core");
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, named, core, Module("app", "app", Set("app", "main"), Set("app", "test"), Set("app", "slowTest")));
        Assert.Equal("core", EditorWindow.MainCalled(snapshot, "core: App")?.Module);
        Assert.Contains("core: demo.App, app: demo.App", Assert.Throws<ArgumentException>(() => EditorWindow.MainCalled(snapshot, "demo.App")).Message, StringComparison.Ordinal);
        Assert.Null(EditorWindow.MainCalled(snapshot, "none: App"));

        JunitTestSource Test(string module, string set, string name, string method) => new(module, name, method, At("app", "src", set, "demo", "X.java"), 1);
        TestSelector Called(string filter, params JunitTestSource[] found) => WayfarerTools.TestsCalled(snapshot, null, filter, found);
        TestSelector flow = Called("FlowTest#runs", Test("app", "slowTest", "demo.FlowTest", "runs"), Test("app", "test", "demo.OtherTest", "runs"));
        Assert.Equal(("app", "slowTest", "demo.FlowTest", "runs"), (flow.Module, flow.SourceSet, flow.ClassName, flow.MethodName));
        foreach (string filter in new[] { "FlowTest#runs", "FlowTest", "demo.FlowTest.runs" })
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => Called(filter, Test("app", "slowTest", "demo.FlowTest", "runs"), Test("app", "test", "demo.FlowTest", "runs")));
            Assert.Contains("app:slowTest: demo.FlowTest, app:test: demo.FlowTest", refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A test class that two test sets have is run of neither, <c>test</c> being one of them or not, but of the one that is named.</summary>
    [Fact]
    public async Task ATestClassOfTwoSetsIsRunOfTheOneNamed()
    {
        JvmSourceSet test = Set("app", "test"), slow = Set("app", "slowTest");
        foreach (JvmSourceSet set in new[] { test, slow })
        {
            string file = Path.Combine(set.Roots[0].Path, "demo", "FlowTest.java");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
        }
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("app", "app", Set("app", "main"), test, slow) with { Tasks = ["test", "slowTest"] });
        TestSelector flow = TestSelector.ForClass(JvmBuildSystem.Gradle, "app", "demo.FlowTest");
        Assert.Contains("test, slowTest", (await JvmTarget.ForTestsAsync(snapshot, flow, Cancel)).WhyNot, StringComparison.Ordinal);
        foreach (string set in new[] { "test", "slowTest" })
            Assert.Equal(set, (await JvmTarget.ForTestsAsync(snapshot, flow with { SourceSet = set }, Cancel)).Target!.Task);
        // One of several tests, too: a rerun of what failed of one set.
        Assert.Equal("slowTest", (await JvmTarget.ForTestsAsync(snapshot, TestSelector.ForTargets(JvmBuildSystem.Gradle, "app", [new("demo.FlowTest", "a"), new("demo.Elsewhere", "b")]) with { SourceSet = "slowTest" }, Cancel)).Target!.Task);
    }

    /// <summary>What says that a process may not start is asked where it starts, by each that starts one: none does.</summary>
    [Fact]
    public async Task WhatStartsAProcessAsksJustBefore()
    {
        int started = 0;
        EventHandler<ChildStart> counted = (_, _) => Interlocked.Increment(ref started);
        ProcessStartInfo Start() => ChildProcesses.Command(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh", OperatingSystem.IsWindows() ? ["/c", "exit"] : ["-c", "exit"], root);
        static void No() => throw new TargetChangedException("not now");
        ChildProcesses.Started += counted;
        try
        {
            await Assert.ThrowsAsync<TargetChangedException>(() => new ChildProcessRunner().RunAsync(Start(), No, null, Cancel));
            await Assert.ThrowsAsync<TargetChangedException>(() => new PipedProgramHost(_ => { }).StartAsync(Start(), No, Cancel));
            await Assert.ThrowsAsync<TargetChangedException>(() => new DebugAdapterTransportFactory().StartAsync(Of(JvmBuildSystem.Maven), No, _ => { }, Cancel));
            await Assert.ThrowsAsync<TargetChangedException>(() => JvmUiInspector.EnsureAgentJarAsync(JdkEnvironment.Current.FindTooling().Home, Cancel, No, At("cache")));
            Previewer previewer = new("previewer", () => "previewer.jar", (_, _, _) => (Start(), null));
            foreach (Action refusing in new Action[] { No, () => throw new UntrustedFolderException(root) })
            {
                (IPreviewTransport<FxmlPreviewRequest>? none, string? whyNot) = PreviewProcess<FxmlPreviewRequest>.Start(previewer, new PreviewTarget("a.fxml", root, Module("app", "app")) { Ready = refusing });
                Assert.Null(none);
                Assert.NotNull(whyNot);
            }
            Assert.Equal(0, started);
            Assert.Equal(0, (await new ChildProcessRunner().RunAsync(Start(), () => { }, null, Cancel)).ExitCode);
            Assert.Equal(1, started);
        }
        finally
        {
            ChildProcesses.Started -= counted;
        }
    }

    /// <summary>What ends a run ends it where its inspector is made ready too, and is not taken for an inspector that cannot be had.</summary>
    [Fact]
    public async Task TheInspectorHidesNoRefusal()
    {
        JvmToolchain java = new(FakeJdk("seventeen", "17.0.1"), 17, null);
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, Module("app", "app") with { RuntimeToolchain = java }) with { ToolingToolchain = new(JdkEnvironment.Current.FindTooling().Home, 24, null) };
        JvmTarget target = JvmTarget.Resolve(snapshot, App("app"));
        await Assert.ThrowsAsync<UntrustedFolderException>(() => ProjectSession.PrepareUiInspectorAsync(target, App("app"), () => throw new UntrustedFolderException(root), Cancel));
        await Assert.ThrowsAsync<TargetChangedException>(() => ProjectSession.PrepareUiInspectorAsync(target, App("app"), () => throw new TargetChangedException("another"), Cancel));
    }

    /// <summary>A debugger looks for a class first in the set that runs, then in those it runs on in their order, then anywhere: the source it
    /// shows of a class that several have is the one that runs.</summary>
    [Fact]
    public void TheSourcesThatRunAreLookedInFirst()
    {
        JvmSourceSet core = Set("core", "main"), kit = Set("kit", "main"), main = Set("app", "main"), other = Set("other", "main");
        JvmClasspathEntry Uses(JvmSourceSet set) => new(set.Outputs[0], null, set.Id) { Target = set.Key };
        // One that is told by its output alone, and a library.
        JvmSourceSet jmh = Set("app", "jmh", Uses(kit), new(core.Outputs[0], null, null), new(At("lib.jar"), "a:lib:1", null));
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, Module("other", "other", other), Module("core", "core", core), Module("kit", "kit", kit), Module("app", "app", main, jmh));
        JvmTarget target = JvmTarget.Resolve(snapshot, App("app", "jmh"));
        Assert.Equal(new[] { jmh, kit, core, main, other }.Select(set => set.Roots[0].Path), target.SourceFolders());
    }

    /// <summary>A configuration that names a set the module no longer has does not run main's in its place.</summary>
    [Theory]
    [InlineData(JvmBuildSystem.Maven)]
    [InlineData(JvmBuildSystem.Gradle)]
    [InlineData(JvmBuildSystem.Idea)]
    public async Task ASetThatIsGoneIsSaid(JvmBuildSystem system)
    {
        WorkspaceSnapshot snapshot = Of(system, Module("app", "app"));
        foreach (JvmLaunchConfiguration asked in new[] { App("app", "jmh"), App("app", "jmh") with { IsSaved = true } })
        {
            InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(snapshot, asked));
            Assert.Contains("no source set 'jmh'", refused.Message, StringComparison.Ordinal);
        }
        Assert.Empty(runs.Starts);
    }

    /// <summary>A main in a Maven module's tests, run from its file, is compiled with the tests and runs on what they do.</summary>
    [Fact]
    public async Task AMainOfMavensTestsIsCompiledWithThem()
    {
        JvmSourceSet main = Set("app", "main"), test = Set("app", "test", new JvmClasspathEntry(main.Outputs[0], null, "app:main") { Target = main.Key });
        ProcessStartInfo java = await RunAsync(Of(JvmBuildSystem.Maven, Module("app", "app", main, test)), App("app", "test") with { MainClass = "demo.Trial" });
        Assert.Contains("test-compile", Assert.Single(runs.Starts).ArgumentList);
        Assert.Equal(string.Join(Path.PathSeparator, test.Outputs[0], main.Outputs[0]), Classpath(java));
        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(Of(JvmBuildSystem.Idea, Module("app", "app", main, test)), App("app", "test")));
        Assert.Contains("does not compile", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A program runs on the module's runtime JDK, else the one that compiles it, else the build's; the wrapper on the build's.</summary>
    [Theory]
    [InlineData("runtime", "compile", "runtime")]
    [InlineData(null, "compile", "compile")]
    [InlineData(null, null, "wrapper")]
    public async Task EachProcessRunsOnItsOwnJdk(string? runtime, string? compile, string expected)
    {
        JvmToolchain Home(string? name) => new(name is null ? null : At(name), 21, null);
        JvmModule app = Module("app", "app") with { ImportToolchain = Home("wrapper"), CompileToolchain = Home(compile), RuntimeToolchain = Home(runtime) };
        ProcessStartInfo java = await RunAsync(Of(JvmBuildSystem.Maven, app), App("app"));
        Assert.Equal(At("wrapper"), Assert.Single(runs.Starts).Environment["JAVA_HOME"]);
        Assert.StartsWith(At(expected) + Path.DirectorySeparatorChar, java.FileName, StringComparison.Ordinal);
        Assert.Equal(app.Root, java.WorkingDirectory);
    }

    /// <summary>Maven goes as far as the modules a module names by their keys need, not those that are only called so.</summary>
    [Fact]
    public async Task ASiblingIsFollowedToTheModuleItIs()
    {
        // Two modules say "kit" of theirs: the one the app uses needs a test jar, the other a packaged zip.
        JvmModule kit = Module("kit", "kit") with { Key = new(TestKeys.Build with { Root = "/other" }, "pom.xml"), Siblings = [new("themes", "zip", "", "compile") { Target = TestKeys.Module("themes") }] };
        JvmModule used = Module("libs/kit", "kit") with { Siblings = [new("core", "test-jar", "", "compile") { Target = TestKeys.Module("core") }] };
        JvmModule app = Module("app", "app") with { Siblings = [new("kit", "jar", "", "compile") { Target = used.Key }] };
        await RunAsync(Of(JvmBuildSystem.Maven, kit, used, Module("core", "core"), Module("themes", "themes"), app), App("app"));
        Assert.Equal(["-pl", "app", "-am", "test-compile"], Maven(Assert.Single(runs.Starts)));

        // Which module it is is not known: nothing is followed for its name.
        runs.Starts.Clear();
        JvmModule unsure = app with { Siblings = [new("kit", "jar", "", "compile") { Unresolved = "2 modules are kit" }] };
        await RunAsync(Of(JvmBuildSystem.Maven, kit, used, Module("core", "core"), Module("themes", "themes"), unsure), App("app"));
        Assert.Contains("process-classes", Assert.Single(runs.Starts).ArgumentList);
    }

    /// <summary>A project of an included build is run by its path in the tree of builds, as the build says it, though the build that includes it has
    /// one of the same name.</summary>
    [Fact]
    public async Task AnIncludedBuildsModuleIsRunByItsOwnPath()
    {
        JvmModule Compiled(JvmModule module, string selector) => module with
        {
            SourceSets = [.. module.SourceSets.Select(set => set with { Compile = new(module.Key, "compileJava") })],
            Compilations = [new(new(module.Key, "compileJava"), "java", "jvm", false, [module.SourceSets[0].Key]) { Selector = selector }],
        };
        JvmModule core = Compiled(Module("core", "core"), ":core:compileJava"), included = Compiled(Module("lib/core", "core") with { Id = "lib:core" }, ":lib:core:compileJava");
        JvmModule tools = Compiled(Module("tools", "tools"), ":tools:compileJava");
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Gradle, core, included, tools);
        foreach ((string id, string path) in new[] { ("core", ":core"), ("lib:core", ":lib:core"), ("tools", ":tools") })
        {
            ProcessStartInfo run = await RunAsync(snapshot, App(id));
            Assert.Contains(path + ":wayfarerRun", run.ArgumentList);
            Assert.Equal(path, Handed(run).GetProperty("project").GetString());
        }
    }

    /// <summary>A module is not compiled under a program that runs on its classes: those of a module both use are such, and those of one that neither uses are not.</summary>
    [Fact]
    public void CompilingWritesTheClassesOfWhatAModuleUses()
    {
        static JvmClasspathEntry Uses(JvmSourceSet set) => new(set.Outputs[0], null, set.Id) { Target = set.Key };
        JvmSourceSet core = Set("core", "main"), app = Set("app", "main", Uses(core), new JvmClasspathEntry(At("lib.jar"), "a:lib:1", null)),
            server = Set("server", "main", Uses(core), new JvmClasspathEntry(At("lib.jar"), "a:lib:1", null)), alone = Set("alone", "main", new JvmClasspathEntry(At("lib.jar"), "a:lib:1", null));
        foreach (JvmBuildSystem system in new[] { JvmBuildSystem.Gradle, JvmBuildSystem.Maven, JvmBuildSystem.Idea })
        {
            WorkspaceSnapshot snapshot = Of(system, Module("core", "core", core), Module("app", "app", app), Module("server", "server", server), Module("alone", "alone", alone));
            JvmTarget To(string module) => JvmTarget.To(snapshot, module);
            Assert.True(To("app").WritesClassesOf(To("app")));
            Assert.True(To("server").WritesClassesOf(To("app")));
            Assert.True(To("core").WritesClassesOf(To("app")));
            Assert.True(To("app").WritesClassesOf(To("core")));
            Assert.False(To("alone").WritesClassesOf(To("app")));
            Assert.False(To("app").WritesClassesOf(To("alone")));
        }
    }

    /// <summary>An IntelliJ module's needs are compiled first by which modules they are, once each, though they need each other.</summary>
    [Fact]
    public async Task IntelliJModulesAreCompiledInTheOrderOfTheirKeys()
    {
        static JvmClasspathEntry Uses(JvmSourceSet set, string said) => new(set.Outputs[0], null, said) { Target = set.Key };
        JvmSourceSet deep = Set("deep", "main"), core = Set("core", "main"), namesake = Set("other", "main"), app = Set("app", "main");
        // What the entry shows is another module's id by now; the two that need each other end where they began.
        core = core with { CompileClasspath = [Uses(deep, "other:main"), Uses(app, "app:main")] };
        app = app with { CompileClasspath = [Uses(core, "other:main")] };
        foreach (JvmSourceSet set in new[] { deep, core, namesake, app }) File.WriteAllText(Path.Combine(set.Roots[0].Path, "A.java"), "class A { }");
        await RunAsync(Of(JvmBuildSystem.Idea, Module("other", "other", namesake), Module("app", "app", app), Module("core", "core", core), Module("deep", "deep", deep)), App("app"));
        Assert.Equal([deep.Outputs[0], core.Outputs[0], app.Outputs[0]], runs.Starts.Select(start => start.ArgumentList[start.ArgumentList.IndexOf("-d") + 1]));
    }

    /// <summary>What javac is given is what the model says the main compile is: its level, encoding, arguments and own first output.</summary>
    [Fact]
    public async Task JavacIsGivenTheMainCompilationsOptions()
    {
        JvmSourceSet main = Set("app", "main") with { Outputs = [At("classes"), At("more")], Compile = new(TestKeys.Module("app"), "main") };
        File.WriteAllText(Path.Combine(main.Roots[0].Path, "A.java"), "class A { }");
        JvmModule app = Module("app", "app", main) with
        {
            Compilations = [new(new(TestKeys.Module("app"), "main"), "java", "jvm", false, [main.Key])
            {
                Outputs = main.Outputs,
                Options = JvmCompilerSettings.From(new HostCompiler(Release: "17", Encoding: "ISO-8859-1", Arguments: ["-g", "-parameters"])),
            }],
        };
        ProcessStartInfo java = await RunAsync(Of(JvmBuildSystem.Idea, app), App("app"));
        Assert.Equal(["--release", "17", "-encoding", "ISO-8859-1", "-g", "-parameters", "-d", At("classes"), Path.Combine(main.Roots[0].Path, "A.java")], Assert.Single(runs.Starts).ArgumentList);
        // Both outputs are on the program's classpath: the one it names, and the other that is there.
        Assert.Contains(At("classes"), Classpath(java).Split(Path.PathSeparator));
    }

    /// <summary>What the Java server is given in place of the build's own (closed entries, other languages' classes in folders of Wayfarer's) is on
    /// no program's classpath.</summary>
    [Fact]
    public async Task NothingMadeForTheJavaServerIsLaunched()
    {
        JvmSourceSet core = Set("core", "main"), app = Set("app", "main", new JvmClasspathEntry(core.Outputs[0], null, "core:main") { Target = core.Key }, new JvmClasspathEntry(At("lib.jar"), "a:lib:1", null));
        WorkspaceSnapshot snapshot = Of(JvmBuildSystem.Maven, Module("core", "core", core), Module("app", "app", app));
        string bridged = Directory.CreateDirectory(At("bridge", "0")).FullName;
        ProcessStartInfo before = await RunAsync(snapshot, App("app"));
        IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot, new Dictionary<JvmSourceSetKey, string> { [core.Key] = bridged, [app.Key] = bridged });
        Assert.Contains(projects.SelectMany(project => project.Entries), entry => entry.Path is { } path && PathNames.Same(path, bridged));
        ProcessStartInfo after = await RunAsync(snapshot, App("app"));
        Assert.Equal(before.ArgumentList, after.ArgumentList);
        Assert.Equal(string.Join(Path.PathSeparator, app.RuntimeClasspath.Select(entry => entry.Path)), Classpath(after));
    }

    private string FakeJdk(string name, string version)
    {
        string home = At(name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\n");
        return home;
    }
}

/// <summary>A runner that starts nothing: it keeps what it was asked to start, and answers as it is told to, success by itself.</summary>
internal sealed class RecordedRuns : IChildProcessRunner
{
    /// <summary>Keep machine-specific JDK arguments out of tests that assert the requested tasks.</summary>
    public JvmBuild WithoutLocalJdks(string root)
    {
        JdkRegistry empty = new(null, () => [], Path.Combine(root, "no-intellij"));
        return new JvmBuild(this, [new MavenJvmBuildAdapter { Registry = empty },
            new GradleJvmBuildAdapter { Registry = empty }, new IdeaJvmBuildAdapter()]);
    }

    public List<ProcessStartInfo> Starts { get; } = [];

    /// <summary>What each start comes to, in place of a success.</summary>
    public Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>>? Answer { get; set; }

    /// <summary>A line each start prints first; null for none.</summary>
    public string? Prints { get; set; }

    /// <summary>What a start waits for before it is asked whether it may.</summary>
    public Func<ProcessStartInfo, Task>? Held { get; set; }

    /// <summary>What really runs each start; null for nothing.</summary>
    public IChildProcessRunner? Real { get; init; }

    public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action? ready, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        if (Held is { } held) await held(start);
        if (Real is null)
        {
            ready?.Invoke();
            return await RunAsync(start, output, cancellationToken);
        }
        return await Real.RunAsync(start, () =>
        {
            ready?.Invoke();
            lock (Starts) Starts.Add(start);
        }, output, cancellationToken);
    }

    public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
    {
        lock (Starts) Starts.Add(start);
        if (Prints is { } line) output?.Invoke(new ProcessOutput(ProcessOutputStream.StandardOutput, line));
        return Answer is { } answer ? await answer(start, cancellationToken) : new ProcessResult(0, [], TimeSpan.Zero);
    }
}
