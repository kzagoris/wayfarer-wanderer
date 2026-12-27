using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the build compiles, over which source sets, with which options and where each of them is from: read of Gradle's
/// tasks, Maven's executions and IntelliJ's modules, and carried whole through the host's answer, a failure and the cache.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class CompilationModelTests
{
    private const string Secret = "-Adb.password=hunter2";

    private static readonly string Work = Path.GetFullPath("compiled");
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    private static HostCompilation Compile(string name, params string[] sets) => new(name, "java", "jvm", false, sets, Compiler: new(Release: "17", Arguments: ["-parameters"], Origin: "declared"));

    private static HostBuildTarget Module(string id, IReadOnlyList<HostCompilation>? compilations, string? own = null) => new(id, ":", ":" + id, id, Path.Combine(Work, id), null, null, null,
        [new HostSourceSet(id + ":main", "main", "main", false, null, null, null, Compile: own)], null, null, null, null, null, Compilations: compilations);

    private static HostWorkspaceResult Answer(params HostBuildTarget[] modules) =>
        new(1, Work, "gradle", Path.Combine(Work, "settings.gradle"), null, [new(":", Work)], modules, null, null);

    private static WorkspaceSnapshot Snapshot(HostWorkspaceResult answer) => HostModel.ToSnapshot(answer, Java);

    private static JvmCompilation Named(JvmModule module, string name) => Assert.Single(module.Compilations, one => one.Key.Name == name);

    private static string SetsOf(JvmModule module, string name) => string.Join(" ", Named(module, name).Sets.Select(set => set.Name));

    private static JvmOptionOrigin Origin(JvmCompilation compilation, JvmOption option) => compilation.Options!.OriginOf(option).Origin;

    /// <summary>A set's options and JDK are its own compilation's, and there is no saying one and not the other: not in a copy of
    /// the module with other sets either, nor in one with other compilations.</summary>
    [Fact]
    public void ASetIsCompiledAsItsOwnCompilationIs()
    {
        JvmModule module = Snapshot(Answer(Module("app", [Compile("compileJava", "main") with { Jdk = new("/jdks/21", 21, null) },
            Compile("compileJava21Java", "main") with { Compiler = new(Release: "21") }], "compileJava"))).Modules[0];
        JvmSourceSet main = module.SourceSets[0];
        JvmCompilation own = module.Compilations[0], newer = module.Compilations[1];
        Assert.Equal(new JvmCompilationKey(module.Key, "compileJava"), main.Compile);
        Assert.Same(own.Options, main.Compiler);
        Assert.Same(own.Jdk, main.Jdk);
        Assert.Equal((17, 21), (main.Compiler!.Release, main.Jdk!.LanguageVersion));
        // One set, compiled twice.
        Assert.Equal([main.Key], own.Sets);
        Assert.Equal([main.Key], newer.Sets);
        Assert.Equal(21, newer.Options!.Release);

        JvmModule copied = module with { SourceSets = [main with { Compiler = new JvmCompilerSettings { Release = 8 }, Jdk = null }] };
        Assert.Same(own.Options, copied.SourceSets[0].Compiler);
        Assert.Same(own.Jdk, copied.SourceSets[0].Jdk);
        JvmModule changed = module with { Compilations = [own with { Options = own.Options! with { Release = 11 }, Jdk = null }] };
        Assert.Equal(11, changed.SourceSets[0].Compiler!.Release);
        Assert.Null(changed.SourceSets[0].Jdk);
        // One of which no compilation is known says how it would be compiled, and is told from one that is.
        JvmSourceSet none = Snapshot(Answer(Module("app", null) with { SourceSets = [new("app:main", "main", "main", false, null, null, null, new(Release: "17"))] })).Modules[0].SourceSets[0];
        Assert.Null(none.Compile);
        Assert.Equal(17, none.Compiler!.Release);
    }

    /// <summary>A module's folders and classpaths are its sets', in their order, in a copy with other sets too: a folder that two sets have is there
    /// twice, and a module without sets has none.</summary>
    [Fact]
    public void AModulesFoldersAndClasspathsAreItsSets()
    {
        static JvmClasspathEntry At(string path) => new(path, null, null);
        JvmSourceSet Set(string name, bool test) => new($"app:{name}", name, test, [new(name + "/java", test ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [name], [At(name + "-compile.jar")], [At(name), At(name + "-run.jar")])
            { Key = TestKeys.Set($"app:{name}") };
        JvmToolchain jdk = new(null, null, null);
        JvmModule bare = new("app", "app", Work, jdk, jdk, jdk, [], []) { Key = TestKeys.Module("app") };
        void HasNone(JvmModule none)
        {
            Assert.Empty(none.SourceRoots);
            Assert.Empty(none.Classpath.Compile.Concat(none.Classpath.Runtime));
        }
        HasNone(bare);

        JvmModule module = bare with { SourceSets = [Set("extra", false), Set("main", false), Set("slow", true)] };
        Assert.Equal(["extra/java", "main/java", "slow/java"], module.SourceRoots.Select(source => source.Path));
        Assert.Equal(["main-compile.jar"], module.Classpath.Compile);
        Assert.Equal(["main", "main-run.jar"], module.Classpath.Runtime);
        // A set of tests has its own, whatever it is called.
        Assert.Equal(["slow", "slow-run.jar"], module.SourceSet("slow")!.RuntimeClasspath.Select(entry => entry.Path));
        Assert.Null(module.SourceSet("test"));
        Assert.Equal(["test", "test-run.jar"], (module with { SourceSets = [.. module.SourceSets, Set("test", true)] }).SourceSet("test")!.RuntimeClasspath.Select(entry => entry.Path));
        Assert.Equal(module.SourceRoots, (module with { Name = "other" }).SourceRoots);
        Assert.Equal(["extra/java", "main/java", "extra/java"], (module with { SourceSets = [module.SourceSets[0], module.SourceSets[1], Set("slow", true) with { Roots = module.SourceSets[0].Roots }] }).SourceRoots.Select(source => source.Path));
        // With no sets again, none.
        HasNone(module with { SourceSets = [] });
    }

    /// <summary>However a copy changes the sets or the compilations, and in whichever order it gives them, what is read is whole: no set
    /// has the options of a compilation that is gone, or that no longer compiles it, and no compilation names a set that is gone.</summary>
    [Fact]
    public void ACopyNeverHasAStaleCompilation()
    {
        HostSourceSet test = new("app:test", "test", "test", true, null, null, null, Compile: "compileTestJava");
        JvmModule module = Snapshot(Answer(Module("app", [Compile("compileJava", "main"), Compile("compileTestJava", "test") with { Compiler = new(Release: "21") },
            Compile("compileBoth", "main", "test")], "compileJava") with { SourceSets = [Module("app", null, "compileJava").SourceSets![0], test] })).Modules[0];
        JvmSourceSet main = module.SourceSet("main")!;
        JvmCompilation own = module.Compilations[0], tests = module.Compilations[1], both = module.Compilations[2];
        // The compilation gone, a set has what it was given: here nothing, as its compilation said how.
        JvmModule removed = module with { Compilations = [tests, both] };
        Assert.Equal((null, null, null), (removed.SourceSet("main")!.Compile, removed.SourceSet("main")!.Compiler, removed.SourceSet("main")!.Jdk));
        JvmSourceSet given = main with { Compiler = new JvmCompilerSettings { Release = 8 } };
        Assert.Equal(8, (module with { SourceSets = [given, module.SourceSet("test")!], Compilations = [tests] }).SourceSet("main")!.Compiler!.Release);
        Assert.Equal(17, (module with { SourceSets = [given, module.SourceSet("test")!] }).SourceSet("main")!.Compiler!.Release);
        // Another compilation of that name, whichever order the copy gives the two in.
        JvmCompilation other = own with { Options = new JvmCompilerSettings { Release = 11 } };
        Assert.Equal(11, (module with { Compilations = [other, tests], SourceSets = [given] }).SourceSet("main")!.Compiler!.Release);
        Assert.Equal(11, (module with { SourceSets = [given], Compilations = [other, tests] }).SourceSet("main")!.Compiler!.Release);
        // One that no longer compiles the set.
        JvmModule moved = module with { Compilations = [own with { Sets = [tests.Sets[0]] }, tests] };
        Assert.Equal((null, null), (moved.SourceSet("main")!.Compile, moved.SourceSet("main")!.Compiler));
        // A set gone: the compilations name only the sets there are, and say what they lost.
        JvmModule fewer = module with { SourceSets = [main] };
        Assert.Equal([main.Key], fewer.Compilations.Single(one => one.Key.Name == "compileBoth").Sets);
        Assert.Empty(fewer.Compilations.Single(one => one.Key.Name == "compileTestJava").Sets);
        Assert.NotNull(fewer.Compilations.Single(one => one.Key.Name == "compileTestJava").Unplaced);
        Assert.Equal(21, (fewer with { SourceSets = module.SourceSets }).SourceSet("test")!.Compiler!.Release);
        Assert.Equal(module, module with { });
    }

    public static TheoryData<string, string> Malformed => new()
    {
        { "same", "module app has two compilations compileJava" },
        { "no set", "compilation compileJava is of the source set gone, which module app does not have" },
        { "null set", "the answer lacks the key of a source set of compilation compileJava" },
        { "no own", "module app has no compilation compileGone of the source set main" },
        { "not its own", "module app has no compilation compileJava of the source set main" },
        { "no name", "the answer lacks the name of a compilation of module app" },
        { "no sets", "the answer lacks the source sets of compilation compileJava of module app" },
        { "no language", "the answer lacks the language of compilation compileJava of module app" },
        { "blank", "a compilation of module app has a blank name" },
        { "twice", "compilation compileJava of module app names the source set main twice" },
        { "language", "compilation compileJava of module app is of an unknown language scala" },
        { "target", "compilation compileJava of module app is for an unknown target js" },
        { "no reason", "compilation compileJava of module app is of no source set, and does not say why" },
        { "no options", "compilation compileJava of module app has no options, and does not say why" },
        { "kotlin own", "the source set main of module app names compileKotlin, which compiles kotlin and not its Java" },
        { "kotlin of java", "compilation compileJava of module app compiles java, and has the options of Kotlin" },
        { "java of kotlin", "compilation compileJava of module app compiles kotlin, and has the options of Java" },
        { "null argument", "an argument of the compiler of compilation compileJava of module app is null" },
        { "null set argument", "an argument of the compiler of the source set main of module app is null" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void AnAnswerWhoseCompilationsDoNotAddUpIsRefused(string what, string said)
    {
        HostCompilation compile = Compile("compileJava", "main");
        HostWorkspaceResult answer = Answer(what switch
        {
            "same" => Module("app", [compile, compile]),
            "no set" => Module("app", [Compile("compileJava", "main", "gone")]),
            "null set" => Module("app", [Compile("compileJava", "main", null!)]),
            "no own" => Module("app", [compile], "compileGone"),
            "not its own" => Module("app", [Compile("compileJava") with { Unplaced = "its files are elsewhere" }], "compileJava"),
            "blank" => Module("app", [compile with { Name = " " }]),
            "twice" => Module("app", [Compile("compileJava", "main", "main")]),
            "language" => Module("app", [compile with { Language = "scala" }]),
            "target" => Module("app", [compile with { Target = "js" }]),
            "no reason" => Module("app", [Compile("compileJava")]),
            "no options" => Module("app", [compile with { Compiler = null }]),
            "kotlin own" => Module("app", [Compile("compileKotlin", "main") with { Language = "kotlin", Compiler = null, Kotlin = new() }], "compileKotlin"),
            "kotlin of java" => Module("app", [compile with { Kotlin = new() }]),
            "java of kotlin" => Module("app", [compile with { Language = "kotlin" }]),
            "null argument" => Module("app", [compile with { Compiler = new(Arguments: ["-parameters", null!]) }]),
            "null set argument" => Module("app", null) with { SourceSets = [new("app:main", "main", "main", false, null, null, null, new(Arguments: [null!]))] },
            "no name" => Module("app", [compile with { Name = null! }]),
            "no sets" => Module("app", [compile with { SourceSets = null! }]),
            _ => Module("app", [compile with { Language = null! }]),
        });
        Assert.Contains(said, Assert.Throws<InvalidDataException>(() => Snapshot(answer)).Message, StringComparison.Ordinal);
    }

    /// <summary>A module whose build file is wrong now is as the last import had it, with what it compiles.</summary>
    [Fact]
    public void AModuleKeptKeepsItsCompilations()
    {
        WorkspaceSnapshot last = Snapshot(Answer(Module("app", [Compile("compileJava", "main")], "compileJava")));
        WorkspaceSnapshot now = Snapshot(Answer(Module("app", null) with { SourceSets = [], Problem = "its script is wrong" })).KeepingWhatFailed(last);
        JvmModule kept = Assert.Single(now.Modules);
        Assert.Contains(kept.Key, now.Retained);
        Assert.Equal(["compileJava"], kept.Compilations.Select(one => one.Key.Name));
        Assert.Same(kept.Compilations[0].Options, kept.SourceSets[0].Compiler);
    }

    /// <summary>A secret among a compilation's arguments is in the model that was imported and nowhere that is written or shown: the
    /// cache, which is then not whole, a dump, or the words of any record it is in.</summary>
    [Fact]
    public void ASecretArgumentOfACompilationIsLiveAndNotKept()
    {
        string root = TestFolders.Create("wayfarer-compilations-cache-");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName), settings = Path.Combine(root, "settings.gradle");
            File.WriteAllText(settings, "");
            HostWorkspaceResult Of(params string[] arguments) => Answer(Module("app", [Compile("compileJava", "main"), Compile("compileMore", "main") with
            {
                Compiler = new(Release: "21", Arguments: ["-Xlint:all", .. arguments]), Unknown = "no https://me:hunter2@host/x", Unplaced = "nor https://me:hunter2@host/y",
            }], "compileJava")) with
            {
                Root = root, BuildFile = settings, Builds = [new(":", root)],
                BuildInputs = [new(settings, new DateTimeOffset(File.GetLastWriteTimeUtc(settings)).ToUnixTimeMilliseconds(), 0)],
            };
            CachedWorkspaceModel Kept(HostWorkspaceResult answer)
            {
                WorkspaceModelCache.Write(cache, new(answer, Java, string.Empty, []));
                return WorkspaceModelCache.Read(cache, root)!;
            }
            Assert.True(Kept(Of()).Current);
            HostWorkspaceResult answer = Of(Secret, "--store-token", "hunter2");
            JvmModule live = Snapshot(answer).Modules[0];
            Assert.Equal(["-Xlint:all", Secret, "--store-token", "hunter2"], live.Compilations[1].Options!.Arguments);
            Assert.Equal(["-Xlint:all", "--store-token", "hunter2"], live.Compilations[1].Options!.OtherArguments);
            Assert.Equal("hunter2", live.Compilations[1].Options!.ProcessorOptions["db.password"]);

            CachedWorkspaceModel kept = Kept(answer);
            Assert.False(kept.Current);
            Assert.Equal((17, 21), (kept.Snapshot.Modules[0].SourceSets[0].Compiler!.Release, kept.Snapshot.Modules[0].Compilations[1].Options!.Release));
            Assert.Contains("-Xlint:all", kept.Snapshot.Modules[0].Compilations[1].Options!.Arguments!);
            Assert.DoesNotContain("hunter2", File.ReadAllText(cache), StringComparison.Ordinal);
            Assert.All(EffectiveContexts.Of(Snapshot(answer)), line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
            foreach (object said in new object[] { live, live.Compilations[1], live.Compilations[1].Options!, live.SourceSets[0], answer.Targets[0].Compilations![1].Compiler! })
                Assert.DoesNotContain("hunter2", said.ToString()!, StringComparison.Ordinal);

            // One the version before kept has no compilations to miss: it is no cache.
            JsonNode old = JsonNode.Parse(File.ReadAllText(cache))!;
            old["version"] = 10;
            File.WriteAllText(cache, old.ToJsonString());
            Assert.Null(WorkspaceModelCache.Read(cache, root));
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>Every JavaCompile task is a compilation, a source set's own or not: what it compiles is told by its sources. What one
    /// lacks is said and leaves the others, no task runs, and no JDK is looked for that Gradle would have to download.</summary>
    [Fact]
    public async Task GradlesCompileTasksAreEachACompilation()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Jdk? toolchain = JdkEnvironment.Current.All().Where(one => one.Feature >= 21).OrderBy(one => one.Feature).FirstOrDefault();
        Assert.SkipWhen(toolchain is null, "No JDK 21 or later is here.");
        int jdk = toolchain!.Feature;
        string root = WorkspaceImportTests.Copy("gradle");
        foreach (string folder in new[] { "app", "library", "service" }) Directory.Delete(Path.Combine(root, folder), true);
        void Write(string path, string text) => WriteFile(root, path, text);
        Write("settings.gradle.kts", $$"""
            import org.gradle.jvm.toolchain.*
            abstract class Asked : JavaToolchainResolver {
                override fun resolve(request: JavaToolchainRequest): java.util.Optional<JavaToolchainDownload> {
                    java.io.File("{{root.Replace('\\', '/')}}/asked.txt").appendText("asked ")
                    return java.util.Optional.empty()
                }
            }
            abstract class Resolving @Inject constructor(private val registry: JavaToolchainResolverRegistry) : Plugin<Settings> {
                override fun apply(settings: Settings) {
                    settings.plugins.apply("jvm-toolchain-management")
                    registry.register(Asked::class.java)
                    settings.toolchainManagement { (this as ExtensionAware).extensions.getByType<JvmToolchainManagement>().javaRepositories { repository("asked") { resolverClass.set(Asked::class.java) } } }
                }
            }
            apply<Resolving>()
            include("levels", "twice", "broken", "own", "processing", "odd", "tools", "delayed")
            includeBuild("included")
            """);
        Write("included/settings.gradle", "rootProject.name = 'tools'\n");
        Write("included/build.gradle", "plugins { id 'java' }\ncompileJava { options.release = 11 }\n");
        Write("buildSrc/build.gradle", "plugins { id 'java' }\ncompileJava { options.release = 17 }\n");
        Write("tools/build.gradle", "plugins { id 'java' }\ncompileJava { options.release = 8 }\n");
        Write("levels/build.gradle.kts", $$"""
            plugins { java }
            java { toolchain { languageVersion = JavaLanguageVersion.of({{jdk}}) } }
            tasks.compileJava { options.release = 17 }
            tasks.compileTestJava { options.compilerArgs.addAll(listOf("-source", "19", "-target", "20")); options.encoding = "ISO-8859-1" }
            """);
        Write("twice/src/main/java/example/One.java", "package example; class One { }");
        Write("twice/src/main/java/example/Left.java", "package example; class Left { }");
        Write("twice/src/more/java/example/More.java", "package example; class More { }");
        Write("twice/elsewhere/Stray.java", "class Stray { }");
        Write("twice/build.gradle.kts", """
            plugins { java }
            val more by sourceSets.creating
            sourceSets.main { java.exclude("**/Left.java") }
            tasks.compileJava { options.release = 17 }
            tasks.register<JavaCompile>("compileJava21Java") {
                source = sourceSets.main.get().java
                classpath = sourceSets.main.get().compileClasspath
                destinationDirectory = layout.buildDirectory.dir("classes/java/main/META-INF/versions/21")
                options.release = 21
                javaCompiler = javaToolchains.compilerFor { languageVersion = JavaLanguageVersion.of(99) }
            }
            tasks.register<JavaCompile>("compileBoth") {
                source(more.java, sourceSets.main.get().java, "elsewhere")
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("both")
            }
            tasks.register<JavaCompile>("compileStray") {
                source("elsewhere")
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("stray")
            }
            tasks.register<JavaCompile>("compileLater") {
                source(layout.buildDirectory.dir("written"))
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("later")
            }
            tasks.register<JavaCompile>("compileMany") {
                source("many")
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("many")
            }
            tasks.register<JavaCompile>("compileZipped") {
                source(zipTree("sources.zip"))
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("zipped")
            }
            tasks.register<JavaCompile>("compileOnlyProcessors") {
                source = sourceSets.main.get().java
                classpath = files()
                destinationDirectory = layout.buildDirectory.dir("processed")
                options.compilerArgs.add("-proc:only")
            }
            """);
        Write("delayed/build.gradle.kts", """
            plugins { java }
            tasks.compileJava { options.release.set(provider<Int> { throw GradleException("only when it is asked for") }) }
            """);
        for (int at = 0; at <= 10_000; at++) Write($"twice/many/Many{at}.java", "class Many { }");
        using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.Open(Path.Combine(root, "twice", "sources.zip"), System.IO.Compression.ZipArchiveMode.Create))
        using (StreamWriter entry = new(zip.CreateEntry("Zipped.java").Open())) entry.Write("class Zipped { }");
        Write("processing/src/full/java/Full.java", "class Full { }");
        Write("broken/build.gradle.kts", """
            plugins { java }
            tasks.register<JavaCompile>("compileWrong") { throw GradleException("the wrong one is wrong -Adb.password=hunter2") }
            tasks.compileJava { options.release = 17 }
            """);
        Write("own/build.gradle.kts", """
            plugins { java }
            tasks.compileTestJava { throw GradleException("the tests' own is wrong") }
            tasks.compileJava { options.release = 17 }
            """);
        Write("processing/build.gradle.kts", """
            plugins { java }
            dependencies { annotationProcessor(files("processor.jar")); testAnnotationProcessor(files("processor.jar")) }
            val empty by sourceSets.creating
            val absent by sourceSets.creating
            val full by sourceSets.creating
            tasks.compileTestJava { options.compilerArgs.add("-proc:none") }
            tasks.named<JavaCompile>("compileAbsentJava") { options.annotationProcessorPath = null }
            tasks.named<JavaCompile>("compileFullJava") { options.annotationProcessorPath = null; options.compilerArgs.add("-proc:full") }
            """);
        Write("odd/build.gradle.kts", """
            plugins { java }
            tasks.compileJava { options.compilerArgs.addAll(listOf("-Xplugin:Gen level=3", "-parameters", "-XDfoo", "-Adb.password=hunter2", "-d", "there")) }
            tasks.compileTestJava {
                options.compilerArgs.add("-parameters")
                options.compilerArgumentProviders.add(CommandLineArgumentProvider { throw GradleException("only as it runs") })
            }
            """);
        await ImportedAsync(root, (snapshot, cache) =>
        {
            JvmModule Of(string id) => snapshot.Module(id)!;
            Assert.All(snapshot.Modules, module => Assert.True(module.Id is "broken" or "own" or "delayed" == module.Problem is not null, $"{module.Id}: {module.Problem}"));
            // What the build's exceptions say is shown nowhere and kept nowhere: one may hold a secret.
            Assert.DoesNotContain("hunter2", cache, StringComparison.Ordinal);
            Assert.All(EffectiveContexts.Of(snapshot), line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
            Assert.All(snapshot.Modules, module => Assert.DoesNotContain("hunter2", module.Problem ?? "", StringComparison.Ordinal));

            JvmModule levels = Of("levels");
            JvmCompilation main = Named(levels, "compileJava"), test = Named(levels, "compileTestJava");
            Assert.Equal([main.Key, test.Key], levels.SourceSets.Select(set => set.Compile));
            Assert.Equal((":levels:compileJava", "java", "jvm", false), (main.Selector, main.Language, main.Target, main.IsTest));
            Assert.Equal((":levels:compileTestJava", true), (test.Selector, test.IsTest));
            Assert.Equal((jdk, 17, null, null), (main.Jdk!.LanguageVersion, main.Options!.Release, main.Options.Source, main.Options.Target));
            Assert.Equal(jdk, levels.CompileToolchain.LanguageVersion);
            Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Effective), main.Options.OriginOf(JvmOption.Level));
            Assert.Equal((19, 20, null), (test.Options!.Source, test.Options.Target, test.Options.Release));
            Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Effective, $"source {jdk}"), test.Options.OriginOf(JvmOption.Source));
            Assert.Equal("ISO-8859-1", test.Options.Encoding);
            Assert.Equal((null, JvmOptionOrigin.Unknown), (main.Options.Encoding, Origin(main, JvmOption.Encoding)));
            Assert.Equal(Path.Combine(PathNames.Canonical(root), "levels", "build", "classes", "java", "main"), PathNames.Canonical(Assert.Single(main.Outputs)), PathNames.Comparer);

            JvmModule twice = Of("twice");
            Assert.Equal(["compileBoth", "compileJava", "compileJava21Java", "compileLater", "compileMany", "compileMoreJava", "compileOnlyProcessors", "compileStray", "compileTestJava", "compileZipped"],
                twice.Compilations.Select(one => one.Key.Name).Order(StringComparer.Ordinal));
            JvmCompilation newer = Named(twice, "compileJava21Java"), stray = Named(twice, "compileStray");
            Assert.Equal(("main", 21, null), (SetsOf(twice, "compileJava21Java"), newer.Options!.Release, newer.Unplaced));
            Assert.Equal(17, twice.SourceSet("main")!.Compiler!.Release);
            Assert.Equal(["**/Left.java"], newer.Options.Excludes);
            Assert.EndsWith(Path.Combine("META-INF", "versions", "21"), Assert.Single(newer.Outputs), StringComparison.Ordinal);
            // Gradle would look for it where JDKs are downloaded from: it is not asked, and which it is is not known.
            Assert.Equal((null, null, false), (newer.Jdk!.Home, newer.Jdk.Requirement, newer.Jdk.Missing));
            Assert.Equal("main more", SetsOf(twice, "compileBoth"));
            Assert.Contains("Stray.java", Named(twice, "compileBoth").Unplaced, StringComparison.Ordinal);
            Assert.Empty(stray.Sets);
            Assert.Contains("in no source set", stray.Unplaced, StringComparison.Ordinal);
            Assert.NotNull(stray.Options);
            Assert.Empty(Named(twice, "compileLater").Sets);
            Assert.Contains("none of its sources is there", Named(twice, "compileLater").Unplaced, StringComparison.Ordinal);
            // Told of by the files there at import, and no further than so many of them; an archive is not opened.
            Assert.Equal((true, false), (newer.Observed, Named(twice, "compileJava").Observed));
            Assert.Empty(Named(twice, "compileMany").Sets);
            Assert.Contains("more than 10000", Named(twice, "compileMany").Unplaced, StringComparison.Ordinal);
            Assert.Empty(Named(twice, "compileZipped").Sets);
            Assert.Contains("archive", Named(twice, "compileZipped").Unplaced, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "twice", "build")), "an archive was opened");
            // Processors alone write no classes.
            JvmCompilation processorsOnly = Named(twice, "compileOnlyProcessors");
            Assert.Equal((JvmProcessing.Only, 0), (processorsOnly.Options!.Processing, processorsOnly.Outputs.Count));

            // What runs each compile from the build opened, where that is one; none where two would share it.
            JvmCompilation[] all = [.. snapshot.Modules.SelectMany(module => module.Compilations)];
            Assert.Equal(all.Count(one => one.Selector is not null), all.Select(one => one.Selector).OfType<string>().Distinct().Count());
            Assert.Equal((":twice:compileJava21Java", ":buildSrc:compileJava"), (newer.Selector, Named(Assert.Single(snapshot.Modules, module => PathNames.Same(module.Root, Path.Combine(root, "buildSrc"))), "compileJava").Selector));

            // A setting that fails only as it is asked for leaves the rest of the module.
            JvmModule delayed = Of("delayed");
            Assert.Null(Named(delayed, "compileJava").Options);
            Assert.Contains(":delayed:compileJava: a setting of it could not be read", Named(delayed, "compileJava").Unknown, StringComparison.Ordinal);
            Assert.NotNull(Named(delayed, "compileTestJava").Options);
            Assert.Equal(["main", "test"], delayed.SourceSets.Select(set => set.Name));

            JvmModule broken = Of("broken"), own = Of("own");
            Assert.Contains("task :broken:compileWrong: its configuration failed (", broken.Problem, StringComparison.Ordinal);
            Assert.Equal(["compileJava", "compileTestJava"], broken.Compilations.Where(one => one.Options is not null).Select(one => one.Key.Name));
            JvmCompilation wrong = Named(broken, "compileWrong");
            Assert.Contains("compileWrong", wrong.Unknown, StringComparison.Ordinal);
            Assert.NotNull(wrong.Unplaced);
            Assert.Contains("build", broken.Tasks);
            // The first to ask for the task was not its own reading: what is had of it after is not what it is configured to be.
            Assert.Contains("task :own:compileTestJava: its configuration failed", own.Problem, StringComparison.Ordinal);
            Assert.Equal(17, own.SourceSet("main")!.Compiler!.Release);
            Assert.Null(Named(own, "compileTestJava").Options);

            JvmModule processing = Of("processing");
            (JvmProcessing, int?, JvmOptionOrigin) Processed(string task)
            {
                JvmCompilerSettings options = Named(processing, task).Options!;
                return (options.Processing, options.ProcessorPath?.Count, options.OriginOf(JvmOption.Processing).Origin);
            }
            Assert.Equal((JvmProcessing.On, 1, JvmOptionOrigin.Effective), Processed("compileJava"));
            Assert.Equal((JvmProcessing.Off, 1, JvmOptionOrigin.Effective), Processed("compileTestJava"));
            Assert.Equal("the processor path", Named(processing, "compileTestJava").Options!.OriginOf(JvmOption.Processing).Overrides);
            // Gradle runs none for a path with nothing on it or for no path, and which of the two it is is told by its origin.
            Assert.Equal((JvmProcessing.Off, 0, JvmOptionOrigin.Effective), Processed("compileEmptyJava"));
            Assert.Equal((JvmProcessing.Off, 0, JvmOptionOrigin.Inferred), Processed("compileAbsentJava"));
            Assert.Equal(JvmOptionOrigin.Effective, Origin(Named(processing, "compileEmptyJava"), JvmOption.ProcessorPath));
            // Asked for all the same, they are still none of the classpath's, as before phase 3: the Java server runs none.
            Assert.Equal((JvmProcessing.On, 0, JvmOptionOrigin.Effective), Processed("compileFullJava"));
            Assert.Null(JdtWorkspaceModels.Projects(snapshot).Single(project => project.Set == "processing:full").Processing);

            JvmCompilation odd = Named(Of("odd"), "compileJava"), half = Named(Of("odd"), "compileTestJava");
            Assert.Equal(["-Xplugin:Gen level=3", "-parameters", "-XDfoo", Secret, "-d", "there"], odd.Options!.Arguments);
            Assert.Equal(["-Xplugin:Gen level=3", "-XDfoo", "-d", "there"], odd.Options.OtherArguments);
            Assert.Equal(JvmOptionOrigin.Effective, Origin(odd, JvmOption.Arguments));
            Assert.Equal(["-parameters"], half.Options!.Arguments);
            Assert.Equal(JvmOptionOrigin.Unknown, Origin(half, JvmOption.Arguments));

            // A project, an included build and a buildSrc, each with a compileJava of its own.
            JvmCompilation[] same = [.. snapshot.Modules.SelectMany(module => module.Compilations).Where(one => one.Key.Name == "compileJava")];
            Assert.Equal(same.Length, same.Select(one => one.Key).Distinct().Count());
            int? Release(string folder) => Named(Assert.Single(snapshot.Modules, module => PathNames.Same(module.Root, Path.Combine(module.Key.Build.Owner.Root, folder))), "compileJava").Options!.Release;
            Assert.Equal((8, 11, 17), (Release("tools"), Release("included"), Release("buildSrc")));

            Assert.False(File.Exists(Path.Combine(root, "asked.txt")), "Gradle looked for a JDK to download.");
            Assert.All(new[] { "levels", "twice", "odd" }, module => Assert.False(Directory.Exists(Path.Combine(root, module, "build")), $"{module} was built."));
        }, cancel);
    }

    /// <summary>A Kotlin compile is there where its plugin has a task for it, with its own settings and none of Java's.</summary>
    [Fact]
    public async Task KotlinsCompileIsKnownWithItsOwnSettings()
    {
        string root = WorkspaceImportTests.Copy("gradle");
        await ImportedAsync(root, (snapshot, _) =>
        {
            JvmModule app = snapshot.Module("app")!, library = snapshot.Module("library")!;
            JvmCompilation kotlin = Named(app, "compileKotlin");
            Assert.Equal((":app:compileKotlin", "kotlin", "jvm", "main"), (kotlin.Selector, kotlin.Language, kotlin.Target, SetsOf(app, "compileKotlin")));
            Assert.Equal((null, null, "2.4.20"), (kotlin.Options, kotlin.Unknown, kotlin.Kotlin!.PluginVersion));
            Assert.EndsWith(Path.Combine("classes", "kotlin", "main"), Assert.Single(kotlin.Outputs), StringComparison.Ordinal);
            // The set's own is its Java's.
            Assert.Equal("compileJava", app.SourceSet("main")!.Compile!.Name);
            Assert.NotEmpty(library.Compilations);
            Assert.All(library.Compilations, one => Assert.Equal("java", one.Language));
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>Every execution of Maven's compiler that runs is a compilation, over sets that are as they were: one that compiles the
    /// same folder again for a newer Java, one that only processes annotations, two of the tests. One that never runs is none.</summary>
    [Fact]
    public async Task MavensExecutionsAreEachACompilation()
    {
        string root = TestFolders.Create("wayfarer executions ");
        JvmFixtures.Copy("maven-layouts", root);
        Directory.Delete(Path.Combine(root, "core"), true);
        Directory.Delete(Path.Combine(root, "app"), true);
        const string Head = "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>";
        List<string> modules = [];
        void Module(string name, string properties = "", string configuration = "", string executions = "", string version = "3.14.0", string plugins = "", string rest = "")
        {
            modules.Add(name);
            WriteFile(root, $"{name}/pom.xml", $"{Head}<parent><groupId>example</groupId><artifactId>parent</artifactId><version>1</version></parent><artifactId>{name}</artifactId>"
                + $"<properties>{properties}</properties>{rest}<build><plugins><plugin><artifactId>maven-compiler-plugin</artifactId><version>{version}</version><configuration>{configuration}</configuration>"
                + $"<executions>{executions}</executions></plugin>{plugins}</plugins></build></project>");
        }
        static string Execution(string id, string goals, string configuration = "") => $"<execution><id>{id}</id><goals>"
            + string.Concat(goals.Split(',').Select(goal => $"<goal>{goal}</goal>")) + $"</goals><configuration>{configuration}</configuration></execution>";
        const string NoDefault = "<execution><id>default-compile</id><phase>none</phase></execution>";
        const string Kotlin = "<plugin><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-plugin</artifactId><version>2.2.20</version><executions>"
            + "<execution><id>compile</id><goals><goal>compile</goal></goals></execution><execution><id>off</id><phase>none</phase><goals><goal>compile</goal></goals></execution></executions></plugin>";
        Module("twice", configuration: "<source>1.8</source><target>1.8</target>", executions: Execution("java9", "compile", "<release>9</release><multiReleaseOutput>true</multiReleaseOutput>")
            + Execution("gen", "compile", "<proc>only</proc>") + Execution("argued-only", "compile", "<compilerArgs><arg>-proc:only</arg></compilerArgs>")
            + Execution("undone", "compile", "<proc>only</proc><compilerArgs><arg>-proc:none</arg></compilerArgs>"));
        // Its processor path is had by no compile before it: resolving it would ask a repository, which is not there.
        Module("resolving", executions: Execution("processed", "compile", "<annotationProcessorPaths><path><groupId>example</groupId><artifactId>not-there</artifactId>"
            + "<version>1</version></path></annotationProcessorPaths>"), rest: "<repositories><repository><id>none</id><url>http://127.0.0.1:9/</url></repository></repositories>");
        Module("both", configuration: "<release>17</release>", executions: Execution("again", "compile,testCompile") + Execution("slow-tests", "testCompile", "<testRelease>21</testRelease>")
            + Execution("folders", "compile", "<compileSourceRoots><compileSourceRoot>src/main/java</compileSourceRoot><compileSourceRoot>src/main/java11</compileSourceRoot></compileSourceRoots>")
            + Execution("other-tests", "testCompile", "<compileSourceRoots><compileSourceRoot>src/slow/java</compileSourceRoot></compileSourceRoots>"));
        Module("handed", executions: NoDefault + Execution("java-compile", "compile", "<release>17</release>"));
        Module("skipped", properties: "<maven.test.skip>true</maven.test.skip>", configuration: "<skipMain>true</skipMain><release>17</release>");
        Module("four", version: "4.0.0-beta-2");
        Module("line", properties: "<maven.compiler.source>11</maven.compiler.source><maven.compiler.parameters>false</maven.compiler.parameters>");
        Module("argued", configuration: "<source>21</source><target>21</target><encoding>UTF-8</encoding><compilerArgs><arg>--release</arg><arg>17</arg><arg>-Xplugin:Gen</arg><arg>-XDfoo</arg><arg>-proc:none</arg></compilerArgs>");
        Module("mixed", executions: NoDefault + Execution("compile", "compile"), plugins: Kotlin);
        WriteFile(root, "pom.xml", Head + "<groupId>example</groupId><artifactId>parent</artifactId><version>1</version><packaging>pom</packaging><modules>"
            + string.Concat(modules.Select(name => $"<module>{name}</module>")) + "</modules></project>");
        WriteFile(root, ".mvn/maven.config", "-Dmaven.compiler.parameters=true\n");
        await ImportedAsync(root, (snapshot, _) =>
        {
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            JvmModule Of(string id) => snapshot.Module(id)!;
            Assert.Empty(Of(".").Compilations);

            JvmModule twice = Of("twice");
            Assert.Equal(["main", "test"], twice.SourceSets.Select(set => set.Name));
            Assert.Equal(["compile@argued-only", "compile@default-compile", "compile@gen", "compile@java9", "compile@undone", "testCompile@default-testCompile"],
                twice.Compilations.Select(one => one.Key.Name).Order(StringComparer.Ordinal));
            JvmCompilation own = Named(twice, "compile@default-compile"), newer = Named(twice, "compile@java9"), gen = Named(twice, "compile@gen");
            Assert.All(new[] { own, newer, gen }, one => Assert.Equal("main", SetsOf(twice, one.Key.Name)));
            Assert.Equal(own.Key, twice.SourceSet("main")!.Compile);
            Assert.Equal((8, 9), (own.Options!.Level, newer.Options!.Release));
            Assert.Equal("compiler:compile@java9", newer.Selector);
            Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Declared, "source 8, target 8"), newer.Options.OriginOf(JvmOption.Release));
            Assert.EndsWith(Path.Combine("classes", "META-INF", "versions", "9"), Assert.Single(newer.Outputs), StringComparison.Ordinal);
            // It writes no classes, as the processing its arguments leave says, whatever its settings say.
            Assert.Equal((JvmProcessing.Only, 0), (gen.Options!.Processing, gen.Outputs.Count));
            Assert.Equal((JvmProcessing.Only, 0), (Named(twice, "compile@argued-only").Options!.Processing, Named(twice, "compile@argued-only").Outputs.Count));
            Assert.Equal((JvmProcessing.Off, 1), (Named(twice, "compile@undone").Options!.Processing, Named(twice, "compile@undone").Outputs.Count));

            JvmCompilation processed = Named(Of("resolving"), "compile@processed");
            Assert.Equal((null, JvmOptionOrigin.Unknown), (processed.Options!.ProcessorPath, Origin(processed, JvmOption.ProcessorPath)));
            Assert.Contains("not resolved", processed.Unknown, StringComparison.Ordinal);
            Assert.Equal((JvmProcessing.Default, null, null), (own.Options.Processing, own.Options.ProcessorPath, own.Options.Arguments));
            Assert.Equal((JvmOptionOrigin.Unknown, JvmOptionOrigin.Declared), (Origin(own, JvmOption.Processing), Origin(gen, JvmOption.Processing)));

            JvmModule both = Of("both");
            Assert.Equal(["main", "test", "folders"], both.SourceSets.Select(set => set.Name));
            Assert.Equal(("main", "test"), (SetsOf(both, "compile@again"), SetsOf(both, "testCompile@again")));
            JvmCompilation slow = Named(both, "testCompile@slow-tests"), folders = Named(both, "compile@folders");
            Assert.Equal(("test", 21, true), (SetsOf(both, "testCompile@slow-tests"), slow.Options!.Release, slow.IsTest));
            Assert.Equal(17, both.SourceSet("test")!.Compiler!.Release);
            Assert.Equal("main execution:folders", SetsOf(both, "compile@folders"));
            Assert.Equal(folders.Key, both.SourceSet("folders")!.Compile);
            Assert.Empty(Named(both, "testCompile@other-tests").Sets);
            Assert.Contains(Path.Combine("src", "slow", "java"), Named(both, "testCompile@other-tests").Unplaced, StringComparison.Ordinal);

            JvmModule handed = Of("handed");
            Assert.Equal(["compile@java-compile", "testCompile@default-testCompile"], handed.Compilations.Select(one => one.Key.Name).Order(StringComparer.Ordinal));
            Assert.Equal((17, "compile@java-compile"), (handed.SourceSet("main")!.Compiler!.Release, handed.SourceSet("main")!.Compile!.Name));

            // Maven runs neither, and the editor still reads the sources by the level the POM says.
            JvmModule skipped = Of("skipped");
            Assert.Empty(skipped.Compilations);
            Assert.All(skipped.SourceSets, set => Assert.Equal((null, 17), (set.Compile, set.Compiler!.Release)));

            // Said on the command line, over the POM's.
            JvmCompilation line = Named(Of("line"), "compile@default-compile");
            Assert.Equal((11, true), (line.Options!.Source, line.Options.Parameters));
            Assert.Equal((JvmOptionOrigin.Declared, JvmOptionOrigin.Inferred), (Origin(line, JvmOption.Source), Origin(line, JvmOption.Target)));
            // A plugin of 3.x has a level of its own, and one of 4.x has none.
            JvmCompilation four = Named(Of("four"), "compile@default-compile"), bare = Named(Of("mixed"), "compile@compile");
            Assert.Equal((null, JvmOptionOrigin.Unknown), (four.Options!.Level, Origin(four, JvmOption.Level)));
            Assert.Equal((8, JvmOptionOrigin.Inferred), (bare.Options!.Level, Origin(bare, JvmOption.Level)));
            Assert.Equal((JvmOptionOrigin.Inferred, JvmOptionOrigin.Unknown), (Origin(bare, JvmOption.GeneratedSources), Origin(bare, JvmOption.Encoding)));

            JvmCompilerSettings argued = Named(Of("argued"), "compile@default-compile").Options!;
            Assert.Equal((17, null, null), (argued.Release, argued.Source, argued.Target));
            Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Declared, "source 21, target 21"), argued.OriginOf(JvmOption.Level));
            Assert.Equal(["-Xplugin:Gen", "-XDfoo"], argued.OtherArguments);
            Assert.Equal((JvmProcessing.Off, JvmOptionOrigin.Declared), (argued.Processing, argued.OriginOf(JvmOption.Processing).Origin));

            // The Java one and the Kotlin one are both called compile.
            JvmCompilation kotlin = Named(Of("mixed"), "kotlin:compile@compile");
            Assert.Equal(("kotlin", null, "main", "2.2.20", null), (kotlin.Language, kotlin.Options, SetsOf(Of("mixed"), "kotlin:compile@compile"), kotlin.Kotlin!.PluginVersion, kotlin.Unknown));
            Assert.DoesNotContain(Of("mixed").Compilations, one => one.Key.Name.EndsWith("@off", StringComparison.Ordinal));
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>An IntelliJ module's compile is Wayfarer's own, for its language level; one with nothing for it to compile has none.</summary>
    [Fact]
    public async Task AnIntelliJModuleIsCompiledForItsLevelWhereItHasJava()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("idea/multi");
        void Module(string name, string manager, string content, string rest = "") => WriteFile(root, $"{name}/{name}.iml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<module type=\"JAVA_MODULE\" version=\"4\">"
            + $"{rest}<component name=\"NewModuleRootManager\" inherit-compiler-output=\"true\" {manager}><content url=\"file://$MODULE_DIR$\">{content}</content>"
            + "<orderEntry type=\"inheritedJdk\" /><orderEntry type=\"sourceFolder\" forTests=\"false\" /></component></module>");
        const string Main = "<sourceFolder url=\"file://$MODULE_DIR$/src\" isTestSource=\"false\" />", Tests = "<sourceFolder url=\"file://$MODULE_DIR$/src/tests\" isTestSource=\"true\" />";
        Module("old", "LANGUAGE_LEVEL=\"JDK_11\"", Main + Tests);
        Module("tests", "", Tests);
        Module("nested", "", Main + Tests);
        Module("resources", "", "<sourceFolder url=\"file://$MODULE_DIR$/res\" type=\"java-resource\" />");
        Module("absent", "", Main);
        Module("mixed", "", Main, "<component name=\"FacetManager\"><facet type=\"kotlin-language\" name=\"Kotlin\" /></component>");
        WriteFile(root, "old/src/Old.java", "class Old { }");
        WriteFile(root, "old/src/tests/OldTest.java", "class OldTest { }");
        WriteFile(root, "tests/src/tests/OnlyTest.java", "class OnlyTest { }");
        WriteFile(root, "nested/src/tests/NestedTest.java", "class NestedTest { }");
        WriteFile(root, "resources/res/words.properties", "a=b");
        WriteFile(root, "mixed/src/Mixed.kt", "class Mixed");
        string list = Path.Combine(root, ".idea", "modules.xml"), text = await File.ReadAllTextAsync(list, cancel);
        string added = string.Concat(new[] { "old", "tests", "nested", "resources", "absent", "mixed" }
            .Select(name => $"<module fileurl=\"file://$PROJECT_DIR$/{name}/{name}.iml\" filepath=\"$PROJECT_DIR$/{name}/{name}.iml\" />"));
        await File.WriteAllTextAsync(list, text.Replace("</modules>", added + "</modules>", StringComparison.Ordinal), cancel);
        await ImportedAsync(root, (snapshot, _) =>
        {
            // By the folders and facets the module declares, never by the files in them: a file added or deleted leaves a kept model true.
            string Names(string module) => string.Join(" ", snapshot.Module(module)!.Compilations.Select(one => one.Key.Name));
            Assert.Equal(("main test", "test", "main test"), (Names("old"), Names("tests"), Names("nested")));
            Assert.Equal(("", "main", "main kotlin:main"), (Names("resources"), Names("absent"), Names("mixed")));

            JvmModule old = snapshot.Module("old")!;
            JvmCompilation main = Named(old, "main"), test = Named(old, "test");
            Assert.Equal((11, JvmOptionOrigin.Inferred, "classes"), (main.Options!.Release, Origin(main, JvmOption.Level), main.Selector));
            Assert.Equal(("UTF-8", JvmOptionOrigin.Inferred), (main.Options.Encoding, Origin(main, JvmOption.Encoding)));
            Assert.Equal((JvmProcessing.Default, JvmOptionOrigin.Unknown), (main.Options.Processing, Origin(main, JvmOption.Processing)));
            Assert.Equal(["-g"], main.Options.Arguments);
            Assert.Equal(old.Classpath.Runtime[0], Assert.Single(main.Outputs));
            // Nothing in Wayfarer compiles an IntelliJ module's tests.
            Assert.Null(test.Selector);
            Assert.Equal((11, true), (test.Options!.Release, test.IsTest));
            int? projects = Named(snapshot.Module("core")!, "main").Options!.Release;
            Assert.NotEqual(11, projects);

            // What the adapter gives javac is what the model says of it.
            WorkspaceSnapshot here = snapshot with { Modules = [old with { CompileToolchain = old.CompileToolchain with { Home = JdkEnvironment.Current.FindTooling().Home } }] };
            IReadOnlyList<string> given = new IdeaJvmBuildAdapter().Command(here, new JvmBuildRequest(root, "old", "classes", [])).ArgumentList;
            Assert.Equal(["--release", "11", "-encoding", "UTF-8", "-g", "-d", main.Outputs[0]], given.Take(7));
            Assert.DoesNotContain(given, argument => argument.StartsWith("-proc", StringComparison.Ordinal));

            JvmSourceSet none = snapshot.Module("absent")!.SourceSet("main")!;
            Assert.Equal("main", none.Compile!.Name);
            Assert.Equal(projects, none.Compiler!.Release);
            Assert.Equal(17, Assert.Single(snapshot.Module("resources")!.SourceSets).Compiler!.Release);
            JvmCompilation kotlin = Named(snapshot.Module("mixed")!, "kotlin:main");
            Assert.Equal((null, null, null), (kotlin.Selector, kotlin.Options, kotlin.Unknown));
            Assert.Null(kotlin.Kotlin!.SourceOf(JvmKotlinOption.JvmTarget));
        }, cancel);
    }

    private static void WriteFile(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>Imports a copy and hands what was imported to <paramref name="check"/>, with the text of the cache it would be kept in.</summary>
    private static async Task ImportedAsync(string root, Action<WorkspaceSnapshot, string> check, CancellationToken cancel)
    {
        WorkspaceTrust.Trust(root);
        string state = TestFolders.Create("wayfarer-compilations-state-");
        try
        {
            WorkspaceCandidate candidate = await new ProjectHostImporter().EvaluateAsync(root, 1, cancel);
            string cache = Path.Combine(state, WorkspaceModelCache.FileName);
            WorkspaceModelCache.Write(cache, candidate.Payload!);
            check(candidate.Snapshot, File.ReadAllText(cache));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }
}
