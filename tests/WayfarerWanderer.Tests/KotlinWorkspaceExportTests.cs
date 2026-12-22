using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a snapshot is to the Kotlin server, of snapshots made by hand: no build tool and no server runs, and no disk is asked. How that is written
/// is <see cref="KotlinExportWritingTests"/>.</summary>
public sealed class KotlinWorkspaceExportTests
{
    private static readonly string Work = Path.GetFullPath("kotlin-export");
    private static readonly JvmToolchain Jdk = new(Path.Combine(Work, "jdk"), 21, null);
    private static readonly KotlinDisk Everything = new(_ => true, _ => true, _ => null);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string At(params string[] parts) => Path.Combine([Work, .. parts]);

    private static string Jar(string name) => At("jars", name + ".jar");

    private static JvmClasspathEntry Lib(string name) => new(Jar(name), $"g:{name}:1", null);

    private static JvmClasspathEntry Of(string set) => new(At(set.Split(':')[0], "classes", set.Split(':')[1]), null, set) { Target = TestKeys.Set(set) };

    private static JvmKotlinFriend Friend(string set) => new(Of(set).Path, [TestKeys.Set(set)]);

    /// <summary>A set of Kotlin and Java, its own outputs and roots by its name.</summary>
    private static JvmSourceSet Set(string id, JvmClasspathEntry[] compile, JvmClasspathEntry[] runtime)
    {
        string name = id.Split(':')[1];
        bool isTest = name == "test";
        return new(id, name, isTest, [new(At(id.Split(':')[0], "src", name, "kotlin"), isTest ? JvmSourceKind.TestKotlin : JvmSourceKind.MainKotlin)], [Of(id).Path], compile, runtime) { Key = TestKeys.Set(id) };
    }

    private static JvmKotlinSettings Read(HostKotlinCompiler said) => JvmKotlinSettings.From(said, JvmBuildSystem.Gradle, null, out _);

    private static JvmKotlinSettings Kotlin(params JvmKotlinFriend[] friends) => new() { PluginVersion = "2.4.20", JvmTarget = "17", Friends = friends };

    private static JvmCompilation Compile(string set, JvmKotlinSettings? kotlin = null, string? name = null) =>
        new(new(TestKeys.Module(set.Split(':')[0]), name ?? "compile" + set.Split(':')[1]), "kotlin", "jvm", set.EndsWith(":test", StringComparison.Ordinal), [TestKeys.Set(set)]) { Kotlin = kotlin ?? Kotlin() };

    private static JvmModule Module(string name, JvmSourceSet[] sets, params JvmCompilation[] compilations) =>
        new(name, name, At(name), [], new JvmClasspath([], [], []), Jdk, Jdk, Jdk, [], []) { Key = TestKeys.Module(name), SourceSets = sets, Compilations = compilations };

    private static WorkspaceSnapshot Snapshot(params JvmModule[] modules) => Snapshot(1, Work, modules);

    private static WorkspaceSnapshot Snapshot(long generation, string root, params JvmModule[] modules) => new(generation, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle"), Jdk, modules);

    private static KotlinProjection Of(WorkspaceSnapshot snapshot, KotlinDisk? disk = null) => KotlinWorkspaceModels.Of(snapshot.Queries, disk ?? Everything);

    private static string Uses(KotlinProjection made, string module) => string.Join(", ", made.Workspace!.Modules.Single(one => one.Name == module).Dependencies.Select(on => $"{on.Name ?? on.Type} {on.Scope}".Trim()));

    private static KotlinModuleSettings Settings(KotlinProjection made, string module) => made.Workspace!.KotlinSettings.Single(one => one.Module == module);

    private static string Gaps(KotlinProjection made) => string.Join("\n", made.Gaps.Select(gap => $"{gap.Module.Path} {gap.Of}: {gap.Why}"));

    /// <summary>What is compiled with, run with and both are told apart, in the build's order, and the internals seen are those the build gives.</summary>
    [Fact]
    public void ASetHasWhatItsBuildGivesItInOrder()
    {
        JvmClasspathEntry[] main = [Lib("z"), Of("lib:main"), Lib("only-compiled"), Lib("a")];
        WorkspaceSnapshot snapshot = Snapshot(
            Module("lib", [Set("lib:main", [], [])], Compile("lib:main")),
            Module("app", [Set("app:main", main, [Of("app:main"), Lib("z"), Of("lib:main"), Lib("a"), Lib("only-run")]),
                Set("app:test", [Of("app:main"), Lib("tests"), Of("lib:main")], [Of("app:main"), Lib("tests"), Of("lib:main")]), Set("app:extra", [Of("app:main")], [Of("app:main")])],
                Compile("app:main"), Compile("app:test", Kotlin(Friend("app:main"), new(At("app", "libs", "app.jar"), []))), Compile("app:extra")));
        KotlinProjection made = Of(snapshot);
        Assert.Equal("g:z:1 compile, lib.main compile, g:only-compiled:1 provided, g:a:1 compile, g:only-run:1 runtime, moduleSource, 21", Uses(made, "app.main"));
        Assert.Equal("app.main compile, g:tests:1 compile, lib.main compile, moduleSource, 21", Uses(made, "app.test"));
        Assert.Equal("app.main compile, moduleSource, 21", Uses(made, "app.extra"));
        // Main's jar is covered by main. A set that only uses main is no friend of it.
        Assert.Equal(["app.main"], Settings(made, "app.test").AdditionalVisibleModuleNames);
        Assert.Equal([false, true, false], new[] { "app.main", "app.test", "app.extra" }.Select(module => Settings(made, module).IsTestModule));
        Assert.Empty(Settings(made, "app.extra").AdditionalVisibleModuleNames);
        Assert.Empty(Settings(made, "app.main").AdditionalVisibleModuleNames);
        Assert.Equal("", Gaps(made));
        // Another jar beneath the module of a friend is not the friend's for lying there.
        JvmModule app = snapshot.Modules[1];
        foreach (string other in new[] { At("app", "libs", "other.jar"), At("app", "libs", "app-extra.jar"), At("app", "app.jar") })
            Assert.Equal($":app compiletest: it sees the internal declarations of {Path.GetFileName(other)}, which is no source set's",
                Gaps(Of(Snapshot(snapshot.Modules[0], app with { Compilations = [app.Compilations[0], Compile("app:test", Kotlin(Friend("app:main"), new(other, []))), app.Compilations[2]] }))));
        // A dependency more changes that module and no other, and leaves the rest in their order.
        KotlinProjection more = Of(Snapshot(snapshot.Modules[0], snapshot.Modules[1] with { SourceSets = [Set("app:main", [main[0], Lib("new"), .. main[1..]], [Lib("z"), Of("lib:main"), Lib("a"), Lib("new")]), .. snapshot.Modules[1].SourceSets.Skip(1)] }));
        Assert.Equal("g:z:1 compile, g:new:1 compile, lib.main compile, g:only-compiled:1 provided, g:a:1 compile, moduleSource, 21", Uses(more, "app.main"));
        foreach (string same in new[] { "app.test", "app.extra", "lib.main" }) Assert.Equal(Uses(made, same), Uses(more, same));
        Assert.Equal(JsonSerializer.Serialize(made.Workspace!.KotlinSettings), JsonSerializer.Serialize(more.Workspace!.KotlinSettings));
    }

    [Fact]
    public void TheCompilersSettingsAreTheBuildsWithItsDefaultsSaid()
    {
        KotlinProjection made = Of(Snapshot(Module("app", [Set("app:main", [], []), Set("app:test", [], [])],
            Compile("app:main", Read(new("effective") { PluginVersion = "2.3.10", JvmTarget = "1.8", OptIn = ["b.B", "a.A"], PluginClasspath = ["x.jar"], PluginOptions = [new("p", "k", "v"), new("p", "k", "")],
                Arguments = ["-Xcontext-parameters", "-XXLanguage", "+With Space", "-progressive", "-Xjvm-default=all"] })),
            Compile("app:test", Read(new("effective") { PluginVersion = "2.4.20", LanguageVersion = "2.2", ApiVersion = "2.1" })))));
        KotlinModuleSettings main = Settings(made, "app.main");
        // The build's compiler has its own language where nothing names one; the server's would be another.
        Assert.Equal(("2.3", "2.3", "1.8", "JVM [1.8]"), (main.Compiler.LanguageVersion, main.Compiler.ApiVersion, main.Compiler.JvmTarget, main.TargetPlatform));
        Assert.Equal(["plugin:p:k=v", "plugin:p:k="], main.Compiler.PluginOptions);
        Assert.Equal(["b.B", "a.A"], main.Compiler.OptIn);
        Assert.Equal("-progressive -Xjvm-default=all -Xcontext-parameters -XXLanguage \"+With Space\"", main.AdditionalArguments);
        Assert.Equal("J{\"apiVersion\":\"2.3\",\"languageVersion\":\"2.3\",\"jvmTarget\":\"1.8\",\"pluginOptions\":[\"plugin:p:k=v\",\"plugin:p:k=\"],\"pluginClasspaths\":[\"x.jar\"],\"optIn\":[\"b.B\",\"a.A\"]}", main.CompilerArguments);
        KotlinModuleSettings test = Settings(made, "app.test");
        Assert.Equal(("2.2", "2.1", null, null), (test.Compiler.LanguageVersion, test.Compiler.ApiVersion, test.Compiler.JvmTarget, test.TargetPlatform));
        Assert.Equal(":app compiletest: the Java it is compiled for is not known", Gaps(made));
    }

    /// <summary>What the format has no place for, or the import does not know, is said of the compilation it is of, and no secret with it.</summary>
    [Fact]
    public void WhatCannotBeToldIsSaid()
    {
        JvmCompilation part = Compile("app:main", name: "again") with { Unknown = "its arguments could not be read" };
        JvmCompilation unread = Compile("app:main", new() { PluginOptions = [new("p", "password", "hunter2"), new("", "k", "hunter3")], JvmTarget = "17", PluginVersion = null, Friends = [new(At("else", "other.jar"), [])] })
            with { Unknown = "its optIn could not be read" };
        JvmCompilation arguments = Compile("app:test", Read(new("effective") { PluginVersion = "2.4.20", JvmTarget = "17", Arguments = ["-Xdb.password=hunter2", "-Xa", "--auth-token", "hunter2", "-Xsaid=\"hunter4\""] }));
        JvmSourceSet main = Set("app:main", [new(At("lost"), null, "gone:main") { Unresolved = "two modules have that name" }], []) with
        {
            Unresolved = [new("compile", "g:h:1", "two modules are it")], Compiler = new() { Release = 17, Excludes = ["**/x/**"] },
        };
        JvmSourceSet shared = Set("app:extra", [], []) with { Roots = main.Roots };
        KotlinProjection made = Of(Snapshot(Module("app", [main, Set("app:test", [Lib("absent")], []), shared], unread, arguments,
            part, Compile("app:extra") with { Target = "js" }, part with { Key = new(TestKeys.Module("app"), "both"), Sets = [TestKeys.Set("app:main"), TestKeys.Set("app:test")] })),
            Everything with { HasFile = file => !file.Contains("absent", StringComparison.Ordinal), HasFolder = folder => !folder.Contains("absent", StringComparison.Ordinal) });
        string said = Gaps(made);
        foreach (string gap in new[]
        {
            ":app compilemain: not all of how it is compiled is known, and what is not is the server's own default: its optIn could not be read",
            ":app compilemain: neither its language version nor its compiler's is known, so it is read as the server's own newest",
            ":app compilemain: 1 of the options of its compiler plugins may hold a secret and is withheld",
            ":app compilemain: 1 of the options of its compiler plugins names no plugin, for which there is no place",
            ":app compilemain: it sees the internal declarations of other.jar, which is no source set's",
            ":app compiletest: 2 of its arguments may hold a secret and are withheld",
            ":app compiletest: 1 of its arguments has a quotation mark, which cannot be told",
            ":app again: it compiles app:main too, which the server reads as compilemain compiles it",
            ":app compileextra: it compiles for js, and only what is for the JVM is told",
            ":app app:extra: none of what compiles its Kotlin can be told, so the server has no Kotlin settings of it",
            ":app both: it compiles 2 source sets as one (main, test), and the server has each by itself",
            ":app app:main: lost on its classpath is not known for what it is: two modules have that name",
            ":app app:main: a dependency to compile it with (g:h:1) is not known: two modules are it",
            ":app app:main: it leaves out some of its files by patterns, and the server is told of whole folders",
            $":app app:extra: its folder {main.Roots[0].Path} is in app:main too, and the server has its files there alone",
            ":app app:test: absent.jar on its classpath is not there",
        }) Assert.Contains(gap, said.Split('\n'));
        string written = JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json);
        Assert.DoesNotContain("hunter", said + written, StringComparison.Ordinal);
        Assert.Equal("-Xa", Settings(made, "app.test").AdditionalArguments);
        Assert.Equal(["app.main", "app.test"], made.Workspace!.KotlinSettings.Select(one => one.Module));
    }

    /// <summary>Which of its compilations a set is read by is chosen of those that can be told, each looked at by itself: one that is known whole first.</summary>
    [Fact]
    public void ASetIsReadByACompilationThatCanBeTold()
    {
        JvmCompilation js = Compile("app:main", name: "js") with { Target = "js" }, unknown = Compile("app:main", name: "unknown") with { Kotlin = null, Unknown = "its settings could not be read" },
            part = Compile("app:main", Kotlin() with { JvmTarget = "11" }, "part") with { Unknown = "its optIn could not be read" }, whole = Compile("app:main", name: "whole");
        KotlinProjection Made(params JvmCompilation[] compilations) => Of(Snapshot(Module("app", [Set("app:main", [], [])], compilations)));
        const string Js = ":app js: it compiles for js, and only what is for the JVM is told", Unread = ":app unknown: nothing of how it is compiled is known: its settings could not be read",
            Part = ":app part: not all of how it is compiled is known, and what is not is the server's own default: its optIn could not be read", None = ":app app:main: none of what compiles its Kotlin can be told, so the server has no Kotlin settings of it";
        foreach (JvmCompilation[] order in new JvmCompilation[][] { [js, unknown, part, whole], [whole, part, unknown, js] })
        {
            KotlinProjection made = Made(order);
            Assert.Equal("17", Settings(made, "app.main").Compiler.JvmTarget);
            Assert.Equal(new[] { Js, Part, Unread, ":app part: it compiles app:main too, which the server reads as whole compiles it" }.Order(StringComparer.Ordinal), Gaps(made).Split('\n').Order(StringComparer.Ordinal));
        }
        Assert.Equal("11", Settings(Made(js, part), "app.main").Compiler.JvmTarget);
        KotlinProjection none = Made(js, unknown);
        Assert.Empty(none.Workspace!.KotlinSettings);
        // Its code is there for what uses it, and what of it is Java.
        Assert.Equal((1, 1), (none.Workspace.Modules.Count, none.Workspace.JavaSettings.Count));
        Assert.Equal($"{Js}\n{Unread}\n{None}", Gaps(none));
    }

    /// <summary>Every setting there is has its place, its reason to have none, or its gap: one that is new fails here until someone has thought of it.</summary>
    [Fact]
    public void EverySettingIsToldOrNeedsNoTellingOrIsAGap()
    {
        JvmKotlinSettings before = Kotlin() with { LanguageVersion = "2.1", ApiVersion = "2.1" };
        JvmKotlinSettings With(JvmKotlinOption option) => option switch
        {
            JvmKotlinOption.PluginVersion => before with { LanguageVersion = null, PluginVersion = "2.3.10" },
            JvmKotlinOption.LanguageVersion => before with { LanguageVersion = "2.2" },
            JvmKotlinOption.ApiVersion => before with { ApiVersion = "2.0" },
            JvmKotlinOption.JvmTarget => before with { JvmTarget = "11" },
            JvmKotlinOption.ModuleName => before with { ModuleName = "app_main" },
            JvmKotlinOption.JdkHome => before with { JdkHome = At("jdk11") },
            JvmKotlinOption.JdkRelease => before with { JdkRelease = "11" },
            JvmKotlinOption.NoJdk => before with { NoJdk = true },
            JvmKotlinOption.NoStdlib => before with { NoStdlib = false },
            JvmKotlinOption.NoReflect => before with { NoReflect = false },
            JvmKotlinOption.JavaParameters => before with { JavaParameters = true },
            JvmKotlinOption.Progressive => before with { Progressive = true },
            JvmKotlinOption.JvmDefault => before with { JvmDefault = "enable" },
            JvmKotlinOption.AllWarningsAsErrors => before with { AllWarningsAsErrors = true },
            JvmKotlinOption.OptIn => before with { OptIn = ["a.A"] },
            JvmKotlinOption.Arguments => before with { OtherArguments = ["-Xa"] },
            JvmKotlinOption.PluginClasspath => before with { PluginClasspath = [Jar("plugin")] },
            JvmKotlinOption.PluginOptions => before with { PluginOptions = [new("p", "k", "v")] },
            JvmKotlinOption.Friends => before with { Friends = [Friend("app:main")] },
            JvmKotlinOption.Generated => before with { Generated = [At("made")] },
            JvmKotlinOption.JavaOutputs => before with { JavaOutputs = [At("elsewhere", "classes")] },
            _ => throw new NotSupportedException($"{option} is new: say in KotlinWorkspaceModels.Tellings what becomes of it."),
        };
        KotlinProjection Made(JvmKotlinSettings kotlin, params JvmClasspathEntry[] uses) => Of(Snapshot(Module("app", [Set("app:main", [], []), Set("app:test", uses, uses)], Compile("app:main"), Compile("app:test", kotlin))));
        static string Json(KotlinProjection made) => JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json);
        Assert.Equal(Enum.GetValues<JvmKotlinOption>(), KotlinWorkspaceModels.Tellings.Keys.Order());
        foreach ((JvmKotlinOption option, (KotlinTold how, string why)) in KotlinWorkspaceModels.Tellings)
        {
            KotlinProjection made = Made(With(option));
            Assert.True(why.Length > 10, $"{option} has no reason");
            Assert.True((how == KotlinTold.Told) == (Json(made) != Json(Made(before))), $"{option} is {how}, and the workspace is {(Json(made) == Json(Made(before)) ? "as without it" : "another")}");
            Assert.True((how == KotlinTold.Gap) == (made.Gaps.Count > 0), $"{option} is {how}, and the gaps are: {Gaps(made)}");
        }
        Assert.Equal("-module-name app_main", Settings(Made(before with { ModuleName = "app_main" }), "app.test").AdditionalArguments);
        // Where it makes no difference there is no gap: a library that is on the classpath, and Java's classes that are a set's.
        Assert.Equal("", Gaps(Made(before with { NoStdlib = false, NoReflect = false, JavaOutputs = [Of("app:test").Path, Path.Combine(Of("app:test").Path, "META-INF", "versions", "21"), Of("app:main").Path] }, Lib("kotlin-stdlib-2.4.20"), Lib("kotlin-reflect-2.4.20"))));
    }

    /// <summary>What a file is run with is told of that very file: a jar that a set is only compiled with is not run with for another output of its set that is.</summary>
    [Fact]
    public void AScopeIsOfAnEntryAndTheOrderIsTheCompileClasspaths()
    {
        JvmModule lib = Module("lib", [Set("lib:main", [], [])], Compile("lib:main"));
        JvmClasspathEntry shaded = new(At("lib", "libs", "lib-all.jar"), null, "lib:main") { Target = TestKeys.Set("lib:main") };
        string All(JvmClasspathEntry[] compile, JvmClasspathEntry[] runtime) => Uses(Of(Snapshot(lib, Module("app", [Set("app:main", compile, runtime)], Compile("app:main")))), "app.main");
        string jar = PathNames.Slashed(shaded.Path);
        Assert.Equal($"lib.main compile, {jar} provided, moduleSource, 21", All([shaded], [Of("lib:main")]));
        Assert.Equal($"lib.main compile, {jar} compile, moduleSource, 21", All([shaded], [shaded]));
        Assert.Equal($"lib.main compile, {jar} runtime, moduleSource, 21", All([Of("lib:main")], [shaded]));
        Assert.Equal($"lib.main provided, {jar} provided, moduleSource, 21", All([shaded], []));
        // The rule for the runtime's order, which has no place where it is another: the compile classpath's, then what is only run with in the runtime's own.
        Assert.Equal("g:a:1 compile, g:b:1 provided, g:c:1 compile, g:y:1 runtime, g:x:1 runtime, moduleSource, 21", All([Lib("a"), Lib("b"), Lib("c")], [Lib("y"), Lib("c"), Lib("x"), Lib("a")]));
        // One that is there twice is where it is first, as a compiler finds it.
        Assert.Equal("g:a:1 compile, g:b:1 compile, moduleSource, 21", All([Lib("a"), Lib("b"), Lib("a")], [Lib("b"), Lib("a")]));
        // Maven's own import has the JDK and the module's own code before the classpath.
        WorkspaceSnapshot maven = Snapshot(Module("app", [Set("app:main", [Lib("a")], [])], Compile("app:main"))) with { BuildSystem = JvmBuildSystem.Maven };
        Assert.Equal("21, moduleSource, g:a:1 provided", Uses(Of(maven), "app.main"));
    }

    /// <summary>A set's JDK is the one its compile asks for. Another in its place is said with both, and so are a Java and a Kotlin of two JDKs.</summary>
    [Fact]
    public void TheJdkIsTheCompilationsOwnOrItIsSaid()
    {
        string seventeen = At("jdk17"), eleven = At("jdk11"), current = At("jdk", "current");
        Dictionary<string, int> there = new(PathNames.Comparer) { [Jdk.Home!] = 21, [eleven] = 11, [current] = 21 };
        KotlinDisk disk = Everything with
        {
            HasFolder = folder => !folder.Contains("jdk", StringComparison.Ordinal) || there.ContainsKey(folder), FeatureOf = home => there.GetValueOrDefault(home) is > 0 and var feature ? feature : null,
            Canonical = folder => PathNames.Same(folder, current) ? Jdk.Home! : folder,
        };
        KotlinProjection Made(JvmToolchain compile, JvmKotlinSettings? kotlin = null, JvmToolchain? own = null, JvmCompilerSettings? java = null, JvmToolchain? javas = null) => Of(Snapshot(
            Module("app", [Set("app:main", [], []) with { Compiler = java, Jdk = javas }], Compile("app:main", kotlin) with { Jdk = own }) with { CompileToolchain = compile }), disk);
        static string Told(KotlinProjection made) => $"{string.Join(", ", made.Workspace!.Sdks.Select(sdk => $"{sdk.Version} {Path.GetFileName(sdk.HomePath)}"))}; {Assert.Single(made.Workspace.JavaSettings).LanguageLevelId}";
        JvmToolchain missing = new(seventeen, 17, null), old = new(eleven, 11, null), sought = new(null, null, null) { Requirement = new(null, 17, null) };

        Assert.Equal(("JDK_21 jdk; JDK_21", ""), (Told(Made(Jdk)), Gaps(Made(Jdk))));
        // A JDK 17 that is not there, beside a 21 that is: the level stays what the build has.
        KotlinProjection other = Made(missing);
        Assert.Equal(("JDK_21 jdk; JDK_17", $":app compilemain: it is compiled with JDK 17 ({seventeen}), which is not on this machine, and is read with JDK 21 ({Jdk.Home})"), (Told(other), Gaps(other)));
        Assert.Equal($":app compilemain: it is compiled with JDK 17, which is not on this machine, and is read with JDK 21 ({Jdk.Home})", Gaps(Made(sought)));
        Assert.Equal($":app compilemain: it is compiled with a JDK of no known version, which is not on this machine, and is read with JDK 21 ({Jdk.Home})", Gaps(Made(new(null, null, null))));
        KotlinProjection asked = Made(Jdk, Kotlin() with { JdkHome = seventeen });
        Assert.Equal(("JDK_21 jdk; JDK_21", $":app compilemain: it is compiled with a JDK of no known version ({seventeen}), which is not on this machine, and is read with JDK 21 ({Jdk.Home})"), (Told(asked), Gaps(asked)));
        // The one the import ran on is not the one it compiles with.
        Assert.Equal(("JDK_11 jdk11; JDK_11", ""), (Told(Made(old)), Gaps(Made(old))));
        // Kotlin's and Java's of one set.
        KotlinProjection two = Made(Jdk, own: old, java: new() { Release = 21 });
        Assert.Equal(("JDK_11 jdk11; JDK_21", ":app compilemain: it is compiled with JDK 11 and the Java beside it with JDK 21, and the server has the first for both\n:app app:main: its Java is of level 21, and the JDK it is read with is 11's"), (Told(two), Gaps(two)));
        Assert.Equal("", Gaps(Made(Jdk, own: new(current, 21, null), java: new() { Release = 17 })));
        // One JDK by two names is one.
        KotlinProjection twice = Of(Snapshot(Module("app", [Set("app:main", [], [])], Compile("app:main")), Module("lib", [Set("lib:main", [], [])], Compile("lib:main")) with { CompileToolchain = new(current, 21, null) }), disk);
        Assert.Equal((PathNames.Slashed(Jdk.Home!), ""), (Assert.Single(twice.Workspace!.Sdks).HomePath, Gaps(twice)));
        // None at all, and none asked for.
        KotlinProjection none = Of(Snapshot(Module("app", [Set("app:main", [], [])], Compile("app:main"))), disk with { HasFolder = folder => !folder.Contains("jdk", StringComparison.Ordinal) });
        Assert.Equal((0, $":app compilemain: it is compiled with JDK 21 ({Jdk.Home}), which is not on this machine, and there is no other"), (none.Workspace!.Sdks.Count, Gaps(none)));
        KotlinProjection without = Made(Jdk, Kotlin() with { NoJdk = true });
        Assert.Equal((0, "", "moduleSource"), (without.Workspace!.Sdks.Count, Gaps(without), Uses(without, "app.main")));
    }

    /// <summary>Sets of two builds that are called alike have names of their own, by what they are and not by which comes first.</summary>
    [Fact]
    public void SetsThatAreCalledAlikeAreNamedByTheirKeysInAnyOrder()
    {
        static JvmModule In(string build, string name)
        {
            JvmSourceSetKey key = new(new(TestKeys.Build with { Root = "/work/" + build }, ":" + name), "main");
            return Module(name, [Set(name + ":main", [], []) with { Key = key }]) with { Key = key.Module, Root = At(build, name), Compilations = [new(new(key.Module, "compileKotlin"), "kotlin", "jvm", false, [key]) { Kotlin = Kotlin() }] };
        }
        JvmModule one = In("one", "core"), two = In("two", "Core"), alone = In("one", "alone");
        Dictionary<string, string> Names(params JvmModule[] modules) => modules.Zip(Of(Snapshot(modules)).Workspace!.Modules).ToDictionary(pair => pair.First.Root, pair => pair.Second.Name);
        Dictionary<string, string> forth = Names(one, two, alone), back = Names(alone, two, one);
        Assert.Equal(forth.OrderBy(pair => pair.Key), back.OrderBy(pair => pair.Key));
        Assert.Equal("alone.main", forth[alone.Root]);
        Assert.Matches("^core\\.main~[0-9a-f]{8}$", forth[one.Root]);
        Assert.Matches("^Core\\.main~[0-9a-f]{8}$", forth[two.Root]);
        Assert.NotEqual(forth[one.Root][^8..], forth[two.Root][^8..]);
        Assert.Equal("core.main", Names(one, alone)[one.Root]);
    }

    /// <summary>A secret, in every word that a build can give: none of it is in what the server is told nor in what is said of that, and each time something is said.</summary>
    [Theory]
    [MemberData(nameof(Words))]
    public void ASecretIsNowhereWhateverWordItIsIn(string word)
    {
        foreach (string secret in new[] { "https://me:hunter2@host/x", "password=hunter2", "a1B2c3D4e5F6hunter2G7h8I9j0K" })
        {
            // A path is no token, however its folders are called.
            if (word.StartsWith("path ", StringComparison.Ordinal) && !secret.Contains('=', StringComparison.Ordinal) || word is "friend" or "Java's classes" && secret.Contains('/', StringComparison.Ordinal)) continue;
            JvmKotlinSettings kotlin = Kotlin();
            JvmSourceSet main = Set("app:main", [], []);
            JvmCompilation compile = Compile("app:main");
            JvmModule module = Module("app", []);
            string path = At(secret, "x.jar");
            switch (word)
            {
                case "opt-in": kotlin = kotlin with { OptIn = [secret] }; break;
                case "plugin file": kotlin = kotlin with { PluginClasspath = [secret] }; break;
                case "plugin": kotlin = kotlin with { PluginOptions = [new(secret, "k", "v")] }; break;
                case "plugin key": kotlin = kotlin with { PluginOptions = [new("p", secret, "v")] }; break;
                case "plugin value": kotlin = kotlin with { PluginOptions = [new("p", "k", secret)] }; break;
                case "language": kotlin = kotlin with { LanguageVersion = secret }; break;
                case "API": kotlin = kotlin with { ApiVersion = secret }; break;
                case "target": kotlin = kotlin with { JvmTarget = secret }; break;
                case "plugin version": kotlin = kotlin with { PluginVersion = secret }; break;
                case "module name": kotlin = kotlin with { ModuleName = secret }; break;
                case "JDK release": kotlin = kotlin with { JdkRelease = secret }; break;
                case "JVM default": kotlin = kotlin with { JvmDefault = secret }; break;
                case "JDK home": kotlin = kotlin with { JdkHome = secret }; break;
                case "path of the JDK": kotlin = kotlin with { JdkHome = path }; break;
                case "argument": kotlin = kotlin with { OtherArguments = ["-Xa=" + secret] }; break;
                case "friend": kotlin = kotlin with { Friends = [new(At("x", secret), [])] }; break;
                case "path of the generated": kotlin = kotlin with { Generated = [path] }; break;
                case "Java's classes": kotlin = kotlin with { JavaOutputs = [At("x", secret)] }; break;
                case "path of a folder": main = main with { Roots = [new(path, JvmSourceKind.MainKotlin)] }; break;
                case "path of an output": main = main with { Outputs = [path] }; break;
                case "path of a library": main = main with { CompileClasspath = [new(path, null, null)] }; break;
                case "library": main = main with { CompileClasspath = [new(Jar("x"), secret, null)] }; break;
                case "set": main = main with { Id = secret + ":main" }; break;
                case "unresolved": main = main with { Unresolved = [new("compile", null, "there is " + secret)] }; break;
                case "unresolved coordinates": main = main with { Unresolved = [new("compile", secret, "it is not there")] }; break;
                case "entry": main = main with { CompileClasspath = [new(At("lost"), null, "gone:main") { Unresolved = "there is " + secret }] }; break;
                case "unknown": compile = compile with { Unknown = "its optIn: " + secret }; break;
                case "compilation": compile = compile with { Key = new(TestKeys.Module("app"), secret), Unknown = "it is" }; break;
                case "compiled for": compile = compile with { Target = secret }; break;
                case "problem": module = module with { Problem = secret }; break;
                default: Assert.Fail(word); break;
            }
            KotlinDisk disk = Everything with { HasFile = file => !file.EndsWith("lost", StringComparison.Ordinal), HasFolder = folder => !folder.Contains("hunter2", StringComparison.Ordinal) || !word.Contains("JDK", StringComparison.Ordinal) };
            KotlinProjection made = Of(Snapshot(module with { SourceSets = [main], Compilations = [compile with { Kotlin = kotlin }] }), disk);
            string all = JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json) + Gaps(made) + string.Join('\n', made.Gaps) + string.Join('\n', made.Awaited.Select(one => $"{one.Path} {string.Join(' ', one.Producers)}"));
            Assert.DoesNotContain("hunter2", all, StringComparison.Ordinal);
            // A library has its file's name in place of its own, which says nothing less.
            Assert.True(made.Gaps.Count > 0 || word == "library", $"{word}: {secret} is left out without a word");
        }
    }

    public static TheoryData<string> Words => [.. new[] { "opt-in", "plugin file", "plugin", "plugin key", "plugin value", "language", "API", "target", "plugin version", "module name", "JDK release", "JVM default", "JDK home", "path of the JDK", "argument", "friend",
        "path of the generated", "Java's classes", "path of a folder", "path of an output", "path of a library", "library", "set", "unresolved", "unresolved coordinates", "entry", "unknown", "compilation", "compiled for", "problem" }];

    [Theory]
    [InlineData("it is at https://me:hunter2@host/x, there", "it is at (withheld) there")]
    [InlineData("--auth-token hunter2 -Xa", "--auth-token (withheld) -Xa")]
    [InlineData("its password: hunter2 was wrong", "its password: (withheld) was wrong")]
    [InlineData("db.password=hunter2", "(withheld)")]
    [InlineData("its password could not be read:\n  C:/a b/c.jar", "its password could not be read:\n  C:/a b/c.jar")]
    [InlineData("", "")]
    public void WordsAreSaidWithoutTheirSecrets(string said, string told) => Assert.Equal(told, Secrets.WithoutAny(said));

    /// <summary>What names no place is left out and said, and the rest is as it would be.</summary>
    [Fact]
    public void WhatNamesNoPlaceIsLeftOutAndSaid()
    {
        JvmSourceSet main = Set("app:main", [new("", null, null), new("a\0b.jar", null, null), Lib("good")], []) with { Outputs = ["classes", At("out")] };
        main = main with { Roots = [new("src/main/kotlin", JvmSourceKind.MainKotlin), .. main.Roots, new(" ", JvmSourceKind.MainJava)] };
        KotlinProjection made = Of(Snapshot(Module("app", [main, Set("app:test", [], []) with { Id = "\ud800" }], Compile("app:main", Kotlin() with { Generated = ["\0"], JavaOutputs = [""], JdkHome = "\0", OptIn = ["\ud800"] }))));
        Assert.Equal("g:good:1 provided, moduleSource, 21", Uses(made, "app.main"));
        Assert.Equal((1, 1), (made.Workspace!.Modules[0].ContentRoots.Count, made.Workspace.JavaSettings[0].CompilerOutputs.Count));
        foreach (string gap in new[]
        {
            ":app app:main: 1 of the folders of its sources names no place on a disk", ":app app:main: 1 of the files on its classpath names no place on a disk", ":app app:main: 1 of the folders its classes go to names no place on a disk",
            ":app compilemain: 1 of the folders its generators write to names no place on a disk", ":app compilemain: it is compiled with the classes in a folder with no name, which are no source set's",
        }) Assert.Contains(gap, Gaps(made).Split('\n'));
        // Half a letter in a name is written as a letter that is none, and the file is JSON still.
        Assert.NotNull(JsonNode.Parse(JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json)));
    }

    /// <summary>What an import has in part, of an earlier one or not at all is said; a project with no Kotlin gives the server nothing.</summary>
    [Fact]
    public void AModuleThatIsNotWholeIsSaidToBeSo()
    {
        JvmModule app = Module("app", [Set("app:main", [], [])], Compile("app:main")), java = Module("java", [Set("java:main", [], [])]);
        Assert.Null(Of(Snapshot()).Workspace);
        Assert.Null(Of(Snapshot(java)).Workspace);
        KotlinProjection failed = Of(Snapshot(app, Module("bad", []) with { Problem = "https://me:hunter2@host is wrong" }));
        Assert.Equal((":bad : it could not be imported, so the server has none of it", 1), (Gaps(failed), failed.Workspace!.Modules.Count));
        Assert.Equal(":app : it could be imported in part only, and what is missing is not known", Gaps(Of(Snapshot(app with { Problem = "x" }))));
        Assert.Equal(":app : it is as an earlier import had it, as its build file is wrong now", Gaps(Of(Snapshot(app with { Problem = "x" }) with { Retained = new HashSet<JvmModuleKey> { app.Key } })));
        Assert.Equal(":app : 2 of the files of its libraries are not there", Gaps(Of(Snapshot(app with { AbsentLibraries = ["a.jar", "b.jar"] }))));
        // The Java a Kotlin module uses is there, with no Kotlin of its own.
        KotlinProjection both = Of(Snapshot(app, java));
        Assert.Equal((2, "app.main"), (both.Workspace!.Modules.Count, Assert.Single(both.Workspace.KotlinSettings).Module));
    }

    /// <summary>A generated folder is told of once it is there and awaited until then, by a new projection of the same import.</summary>
    [Fact]
    public void AGeneratedFolderIsToldOfOnceItIsThere()
    {
        string generated = At("app", "build", "made"), classes = At("bridge");
        JvmSourceSet main = Set("app:main", [], []), test = Set("app:test", [Of("app:main")], []);
        WorkspaceSnapshot snapshot = Snapshot(Module("app", [main with { Roots = [.. main.Roots, new(generated, JvmSourceKind.MainKotlin)], Languages = [new("groovy", [At("app", "src", "main", "groovy")], null)] }, test],
            Compile("app:main", Kotlin() with { Generated = [generated] }), Compile("app:test")));
        bool there = false;
        KotlinDisk disk = Everything with { HasFolder = folder => there || !PathNames.Same(folder, generated) };
        KotlinProjection before = Of(snapshot, disk);
        there = true;
        KotlinProjection after = Of(snapshot, disk);
        Assert.Equal([generated], before.Awaited.Select(one => one.Path));
        Assert.Single(before.Workspace!.Modules[0].ContentRoots);
        Assert.Empty(after.Awaited);
        Assert.Equal([false, true], after.Workspace!.Modules[0].ContentRoots.Select(root => Assert.Single(root.SourceRoots).Generated));
        Assert.Equal([.. main.Roots.Select(root => PathNames.Slashed(root.Path)), PathNames.Slashed(generated)], Settings(after, "app.main").SourceRoots);
        // The classes of a set's other languages, as a compile since the import gave them, to it and to what uses it.
        KotlinProjection bridged = KotlinWorkspaceModels.Of(snapshot.Queries.Observing(new(snapshot, 1) { Classes = new Dictionary<JvmSourceSetKey, string> { [main.Key] = classes } }, Cancel), disk, Cancel);
        Assert.Equal(($"{PathNames.Slashed(classes)} compile, moduleSource, 21", $"app.main provided, {PathNames.Slashed(classes)} provided, moduleSource, 21"), (Uses(bridged, "app.main"), Uses(bridged, "app.test")));
    }

    /// <summary>A comparison with a server's export sees one file in the place of another that is called the same: of two variants of a library, of the project's own and a
    /// library's, and of two versions or two groups.</summary>
    [Theory]
    [InlineData("android-paid", "createFullJarDebug/full.jar", "createFullJarRelease/full.jar")]
    [InlineData("android", "bundleFreeDebugClassesToCompileJar/classes.jar", "tracing-1.2.0/jars/classes.jar")]
    [InlineData("gradle", "commons-lang3-3.14.0.jar", "commons-lang3-3.17.0.jar")]
    public void AComparisonTellsTwoFilesOfOneName(string kept, string one, string other)
    {
        string text = File.ReadAllText(KotlinExportProjects.Kept(kept));
        SortedDictionary<(string Module, string Field), string> Told(Action<JsonNode>? change = null)
        {
            JsonNode whole = JsonNode.Parse(text)!;
            change?.Invoke(whole);
            return KotlinExportProjects.Described(whole, Work, isFolded: false);
        }
        static JsonNode Library(JsonNode whole, string file) => Assert.Single(whole["libraries"]!.AsArray(), library => library!["roots"]![0]!["path"]!.GetValue<string>().EndsWith(file, StringComparison.Ordinal))!;
        string[] Changed(Action<JsonNode> change)
        {
            var (before, after) = (Told(), Told(change));
            Assert.Equal(before.Keys, after.Keys);
            return [.. before.Keys.Where(key => before[key] != after[key]).Select(key => key.Field).Distinct()];
        }
        Assert.Empty(Changed(_ => { }));
        // The files change places, and then what uses the one uses the other.
        Assert.Contains("uses", Changed(whole =>
        {
            JsonNode a = Library(whole, one)["roots"]![0]!, b = Library(whole, other)["roots"]![0]!;
            (a["path"], b["path"]) = (b["path"]!.GetValue<string>(), a["path"]!.GetValue<string>());
        }));
        Assert.Equal(["uses"], Changed(whole =>
        {
            string first = Library(whole, one)["name"]!.GetValue<string>(), second = Library(whole, other)["name"]!.GetValue<string>();
            foreach (JsonNode? on in whole["modules"]!.AsArray().SelectMany(module => module!["dependencies"]!.AsArray()))
                if (on!["name"]?.GetValue<string>() is { } name && (name == first || name == second)) on["name"] = name == first ? second : first;
        }));
        // One that is another file altogether.
        Assert.Equal(["libraries", "uses"], Changed(whole => Library(whole, other)["roots"]![0]!["path"] = Library(whole, other)["roots"]![0]!["path"]!.GetValue<string>().Replace(".jar", "-other.jar", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }
}
