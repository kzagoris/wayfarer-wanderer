using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using static WayfarerWanderer.Tests.UnlinkedJavaModelTests;
using static WayfarerWanderer.Tests.UnlinkedKotlinModelTests;

namespace WayfarerWanderer.Tests;

/// <summary>One workspace for the Kotlin server of several builds, on models made by hand: what each build's modules, libraries and JDKs are called, whose source an entry is, what is
/// left out and what is said of it. How it is written is in <see cref="LinkedWorkspaceTests"/>.</summary>
public sealed class LinkedKotlinModelTests : IDisposable
{
    private static readonly JvmKotlinSettings Plain = new() { PluginVersion = "2.4.20", JvmTarget = "17" };

    private readonly string root = TestFolders.Create("linked-kotlin-");

    public void Dispose() => TestFolders.Delete(root);

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private static KotlinOwner Opens(WorkspaceSnapshot snapshot) => new(Queries(snapshot), new(null, "desk"));

    private static KotlinOwner Links(WorkspaceSnapshot snapshot, string folder = "server") => new(Queries(snapshot), new(folder, folder));

    private KotlinProjection Of(params KotlinOwner[] owners) => KotlinWorkspaceModels.Of(owners, root);

    /// <summary>A build in <paramref name="folder"/> with one module of one set of Java and Kotlin.</summary>
    private WorkspaceSnapshot Build(string folder, string name, JvmKotlinSettings? settings = null, Func<JvmSourceSet, JvmSourceSet>? with = null, params JvmClasspathEntry[] uses)
    {
        string at = folder.Length == 0 ? root : In(folder);
        JvmModuleKey key = new(UnlinkedJavaModelTests.Build(at), ":" + name);
        JvmSourceSet set = KotlinSet(Path.Combine(at, name), key, name + ":main", "main", 17, uses);
        set = with?.Invoke(set) ?? set;
        return Snapshot(at, With(Module(key, name, Path.Combine(at, name), 21, set), In("jdk"), Compile(set, settings ?? Plain)));
    }

    private static JvmSourceSet MainOf(WorkspaceSnapshot snapshot) => snapshot.Modules[0].SourceSets[0];

    private static string Uses(KotlinProjection made, string module) =>
        string.Join(", ", Assert.Single(made.Workspace!.Modules, one => one.Name == module).Dependencies.Select(on => $"{on.Name ?? on.Type} {on.Scope}".Trim()));

    private static string[] RootsOf(KotlinProjection made, string module) => [.. Assert.Single(made.Workspace!.Modules, one => one.Name == module).ContentRoots.Select(at => at.Path)];

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, KotlinWorkspace.Json);

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    [Fact]
    public void TheOpenedBuildsModulesAreAsTheyAreAloneBesideALink()
    {
        WorkspaceSnapshot opened = Snapshot(root, [.. OpenedKotlin(root)]);
        KotlinWorkspace alone = KotlinWorkspaceModels.Of(Queries(opened), cancel: TestContext.Current.CancellationToken).Workspace!;
        Assert.Equal(6, alone.Modules.Count);
        // The link comes first, has a library and a JDK of the names the opened build's have, and is not asked before it.
        JvmClasspathEntry library = new(FileAt(In("server", "library.jar")), "g:library:1", null);
        KotlinProjection made = Of(Links(Build("server", "core", null, null, library)), Opens(opened));
        KotlinWorkspace both = made.Workspace!;
        Assert.Equal([.. alone.Modules.Select(Json), Json(both.Modules[^1])], both.Modules.Select(Json));
        Assert.Equal(alone.KotlinSettings.Select(Json), both.KotlinSettings.SkipLast(1).Select(Json));
        Assert.Equal(alone.JavaSettings.Select(Json), both.JavaSettings.SkipLast(1).Select(Json));
        Assert.Equal(alone.Libraries.Select(Json), both.Libraries.SkipLast(1).Select(Json));
        Assert.Equal(alone.Sdks, both.Sdks);
        Assert.Equal(("core.main@server", "core.main@server", "core.main@server"), (both.Modules[^1].Name, both.KotlinSettings[^1].Module, both.JavaSettings[^1].Module));
        Assert.Equal($"g:library:1~{Hash(library.Path)} compile, moduleSource, 21", Uses(made, "core.main@server"));
    }

    [Fact]
    public void EachOfTwoModulesOfOneNameHasItsOwnSourcesAndSettings()
    {
        KotlinProjection made = Of(Opens(Build("", "core", Plain with { LanguageVersion = "2.1", JvmTarget = "11", PluginClasspath = [In("one.jar")], PluginOptions = [new("p", "k", "v")] })),
            Links(Build("server", "core", Plain with { LanguageVersion = "2.3", JvmTarget = "21" })));
        Assert.Equal(["core.main", "core.main@server"], made.Workspace!.Modules.Select(module => module.Name));
        string Source(string build, string language) => PathNames.Slashed(Path.GetFullPath(In(build, "core", "src", "main", language)));
        Assert.Equal([Source("", "java"), Source("", "kotlin")], RootsOf(made, "core.main"));
        Assert.Equal([Source("server", "java"), Source("server", "kotlin")], RootsOf(made, "core.main@server"));
        KotlinModuleSettings own = made.Workspace.KotlinSettings[0], other = made.Workspace.KotlinSettings[1];
        Assert.Equal(("core.main", "2.1", "JVM [11]", 1, 1), (own.Module, own.Compiler.LanguageVersion, own.TargetPlatform, own.Compiler.PluginClasspaths.Count, own.Compiler.PluginOptions.Count));
        Assert.Equal(("core.main@server", "2.3", "JVM [21]", 0, 0), (other.Module, other.Compiler.LanguageVersion, other.TargetPlatform, other.Compiler.PluginClasspaths.Count, other.Compiler.PluginOptions.Count));
        Assert.Equal([Source("server", "kotlin")], other.SourceRoots);
        Assert.Empty(made.Gaps);
    }

    [Fact]
    public void AnEntryIsAnotherOwnersModuleWhereThatOwnerDeclaresItsPath()
    {
        WorkspaceSnapshot library = Build("server", "core");
        JvmSourceSet core = MainOf(library);
        string jar = FileAt(In("server", "core", "build", "libs", "core.jar")), undeclared = FileAt(In("server", "core", "build", "libs", "core-fat.jar")), stored = FileAt(In("repository", "core-1.jar"));
        // The link's own app is made of the core's jar, which is how its model says whose that is.
        JvmModuleKey user = new(UnlinkedJavaModelTests.Build(In("server")), ":user");
        library = library with { Modules = [.. library.Modules, Module(user, "user", In("server", "user"), 17, Set(In("server", "user"), user, "user:main", "main", 17, UnlinkedJavaModelTests.Uses(core, jar)))] };

        string Entries(params JvmClasspathEntry[] uses) => Uses(Of(Opens(Build("", "app", null, null, uses)), Links(library)), "app.main");
        const string module = "core.main@server compile, moduleSource, 21";
        Assert.Equal(module, Entries(new JvmClasspathEntry(core.Outputs[0], null, null)));
        Assert.Equal(module, Entries(new JvmClasspathEntry(core.Outputs[1], null, null), new JvmClasspathEntry(jar, "g:core:1", null)));
        // Its name, its coordinates and its folder make none: such a file is a library, beside the one that is declared.
        Assert.Equal("g:core:1 compile, g:core:1:fat compile, " + module, Entries(new(stored, "g:core:1", null), new(undeclared, "g:core:1:fat", null), new(core.Outputs[1], null, null)));
        // Compiled with alone, it is no part of what is run.
        WorkspaceSnapshot compiled = Build("", "app", null, set => set with { CompileClasspath = [new(jar, null, null)] });
        Assert.Equal("core.main@server provided, moduleSource, 21", Uses(Of(Opens(compiled), Links(library)), "app.main"));

        // The other way round, and only to run with.
        WorkspaceSnapshot opened = Build("", "app");
        WorkspaceSnapshot running = Build("server", "core", null, set => set with { RuntimeClasspath = [new(MainOf(opened).Outputs[1], null, null)] });
        KotlinProjection made = Of(Opens(opened), Links(running));
        Assert.Equal("app.main runtime, moduleSource, 21", Uses(made, "core.main@server"));
        Assert.Equal("moduleSource, 21", Uses(made, "app.main"));
        Assert.Empty(made.Gaps);
    }

    /// <summary>A jar in a repository is no build's own, though a model says of which of its sets it is: another may have it there of any build.</summary>
    [Theory]
    [InlineData("server/core/build/libs/core-1.jar", true)]
    [InlineData("repository/g/core/1/core-1.jar", false)]
    public void AJarOfARepositoryIsNobodysModule(string path, bool isMade)
    {
        WorkspaceSnapshot library = Build("server", "core");
        string jar = FileAt(Path.GetFullPath(In(path)));
        JvmModuleKey user = new(UnlinkedJavaModelTests.Build(In("server")), ":user");
        library = library with { Modules = [.. library.Modules, Module(user, "user", In("server", "user"), 17, Set(In("server", "user"), user, "user:main", "main", 17, UnlinkedJavaModelTests.Uses(MainOf(library), jar)))] };
        Assert.Equal((isMade ? "core.main@server" : "g:core:1") + " compile, moduleSource, 21", Uses(Of(Opens(Build("", "app", null, null, new JvmClasspathEntry(jar, "g:core:1", null))), Links(library)), "app.main"));
    }

    /// <summary>What a link's libraries and JDK are called does not change as another link goes.</summary>
    [Fact]
    public void ALinksLibrariesAndJdkKeepTheirNamesAsAnotherLinkGoes()
    {
        KotlinOwner Using(string folder)
        {
            WorkspaceSnapshot made = Build(folder, "core", null, null, new JvmClasspathEntry(FileAt(In("jars", folder + ".jar")), "g:z:1", null));
            return Links(made with { Modules = [With(made.Modules[0], In("jdk-" + folder), [.. made.Modules[0].Compilations])] }, folder);
        }
        KotlinOwner a = Using("a"), b = Using("b");
        KotlinProjection both = Of(a, b), left = Of(b);
        Assert.Equal((2, 2), (both.Workspace!.Libraries.Select(library => library.Name).Distinct().Count(), both.Workspace.Sdks.Select(sdk => sdk.Name).Distinct().Count()));
        Assert.Equal(Uses(both, "core.main@b"), Uses(left, "core.main@b"));
    }

    /// <summary>What two sets declare theirs is neither's, and what has no source stays the file it is.</summary>
    [Fact]
    public void AnEntryOfNoOneModuleStaysAFile()
    {
        WorkspaceSnapshot library = Build("server", "core"), other = Build("tools", "core");
        string folder = Directory.CreateDirectory(MainOf(library).Outputs[1]).FullName, file = $"{PathNames.Slashed(folder)} compile, moduleSource, 21";
        WorkspaceSnapshot opened = Build("", "app", null, null, new JvmClasspathEntry(folder, null, null));
        string Entries(params KotlinOwner[] links) => Uses(Of([Opens(opened), .. links]), "app.main");
        Assert.Equal("core.main@server compile, moduleSource, 21", Entries(Links(library), Links(other, "tools")));
        WorkspaceSnapshot both = other with { Modules = [other.Modules[0] with { SourceSets = [MainOf(other) with { Outputs = [folder] }] }] };
        Assert.Equal(file, Entries(Links(library), Links(both, "tools")));
        Directory.Delete(In("server", "core", "src"), recursive: true);
        Assert.Equal(file, Entries(Links(library)));
    }

    [Fact]
    public void LibrariesAndJdksAreSharedWhereAllThatIsSaidOfThemIsTheSame()
    {
        string one = FileAt(In("jars", "one.jar")), two = FileAt(In("jars", "two.jar")), slashed = PathNames.Slashed(one);
        WorkspaceSnapshot Using(string folder, string jar, string? coordinates, string jdk)
        {
            WorkspaceSnapshot made = Build(folder, "core", null, null, new JvmClasspathEntry(jar, coordinates, null));
            return made with { Modules = [With(made.Modules[0], In(jdk), [.. made.Modules[0].Compilations])] };
        }
        KotlinOwner opened = Opens(Using("", one, "g:z:1", "jdk")), same = Links(Using("a", one, "g:z:1", "jdk"), "a"), named = Links(Using("b", two, "g:z:1", "jdk-b"), "b"), nameless = Links(Using("c", one, null, "jdk"), "c");
        KotlinProjection made = Of(opened, same, named, nameless);
        string its = "g:z:1~" + Hash(two), jdk = "21~" + Hash(PathNames.Canonical(In("jdk-b")));
        Assert.Equal([("g:z:1", slashed), (its, PathNames.Slashed(two)), (slashed, slashed)], made.Workspace!.Libraries.Select(library => (library.Name, Assert.Single(library.Roots).Path)));
        Assert.Equal(["21", jdk], made.Workspace.Sdks.Select(sdk => sdk.Name));
        Assert.Equal(["g:z:1 compile, moduleSource, 21", "g:z:1 compile, moduleSource, 21", $"{its} compile, moduleSource, {jdk}", $"{slashed} compile, moduleSource, 21"],
            new[] { "core.main", "core.main@a", "core.main@b", "core.main@c" }.Select(module => Uses(made, module)));
        // The other links have no say in it.
        Assert.Equal($"{its} compile, moduleSource, {jdk}", Uses(Of(opened, named), "core.main@b"));
    }

    [Fact]
    public void AFolderOfTwoOwnersIsTheOpenedBuildsAndTheGapSaysWhose()
    {
        string shared = Directory.CreateDirectory(In("shared", "kotlin")).FullName;
        JvmSourceSet Sharing(JvmSourceSet set) => set with { Roots = [.. set.Roots, new(shared, set.IsTest ? JvmSourceKind.TestKotlin : JvmSourceKind.MainKotlin)] };
        KotlinProjection made = Of(Opens(Build("", "core", null, Sharing)), Links(Build("server", "core", null, Sharing)));
        Assert.Equal((3, 2), (RootsOf(made, "core.main").Length, RootsOf(made, "core.main@server").Length));
        Assert.Equal([$":core (server) core:main: its folder {shared} is in core:main (desk) too, and the server has its files there alone"], made.Gaps.Select(gap => gap.ToString()));
        // A link whose name comes first takes none from it either.
        made = Of(Opens(Build("", "core", null, Sharing)), Links(Build("server", "app", null, Sharing)));
        Assert.Equal((3, 2), (RootsOf(made, "core.main").Length, RootsOf(made, "app.main@server").Length));
        Assert.Equal([$":app app:main: its folder {shared} is in core:main too, and the server has its files there alone"], made.Gaps.Select(gap => gap.ToString()));
        // Production comes before tests, whoever's.
        made = Of(Opens(Build("", "app", null, set => Sharing(set with { IsTest = true }))), Links(Build("server", "core", null, Sharing)));
        Assert.Equal((2, 3), (RootsOf(made, "app.main").Length, RootsOf(made, "core.main@server").Length));
    }

    [Fact]
    public void WhatIsLackingNamesTheOwnerWhereTwoModulesReadAlike()
    {
        static WorkspaceSnapshot Unread(WorkspaceSnapshot made) => made with { Modules = [.. made.Modules.Select(module => module with { Compilations = [Compile(module.SourceSets[0], null) with { Unknown = "no reason" }] })] };
        const string why = "compilemain: nothing of how it is compiled is known: no reason";
        string[] Said(params KotlinOwner[] owners) => [.. Of(owners).Gaps.Select(gap => gap.ToString()).Where(gap => gap.EndsWith(why, StringComparison.Ordinal))];
        KotlinOwner opened = Opens(Unread(Build("", "core")));
        Assert.Equal([":core (desk) " + why, ":core (server) " + why], Said(opened, Links(Unread(Build("server", "core")))));
        Assert.Equal([":core " + why, ":app " + why], Said(opened, Links(Unread(Build("server", "app")))));
        KotlinGap Gap(string at, string owner) => new(new(UnlinkedJavaModelTests.Build(at), ":core"), "iosMain", why) { LeavesOut = KotlinLeftOut.NativeAlone, Owner = owner };
        Assert.Equal("The Kotlin language server does not have all of the Kotlin of :core (desk) (iosMain is for Kotlin/Native alone), :core (server) (iosMain is for Kotlin/Native alone).",
            KotlinLeftOutWords.Of([Gap(root, "desk"), Gap(In("server"), "server")]));
    }

    [Fact]
    public void ALinkThatIntelliJBuildsIsLeftOutSayingSo()
    {
        static WorkspaceSnapshot Idea(WorkspaceSnapshot made) => made with { BuildSystem = JvmBuildSystem.Idea, Modules = [.. made.Modules.Select(module => module with { Compilations = [] })] };
        KotlinOwner opened = Opens(Build("", "core")), idea = Links(Idea(Build("tools", "core")), "tools");
        KotlinProjection made = Of(opened, Links(Build("server", "core")), idea);
        Assert.Equal(["core.main", "core.main@server"], made.Workspace!.Modules.Select(module => module.Name));
        Assert.Equal(["the build in tools: IntelliJ builds it itself, and Wayfarer does not have all that this tells the Kotlin compiler, so the server has none of it"], made.Gaps.Select(gap => gap.ToString()));
        Assert.Equal("The Kotlin language server does not have all of the Kotlin of the build in tools (IntelliJ builds it itself).", KotlinLeftOutWords.Of(made.Gaps));
        // One of Java alone lacks nothing.
        JvmModuleKey only = new(UnlinkedJavaModelTests.Build(In("java")), ":only");
        WorkspaceSnapshot java = Snapshot(In("java"), Module(only, "only", In("java", "only"), 21, Set(In("java", "only"), only, "only:main", "main", 17)));
        made = Of(opened, Links(Idea(java), "java"));
        Assert.Equal((1, 0), (made.Workspace!.Modules.Count, made.Gaps.Count));
        // Beside Kotlin its Java is told, where the build tool is one that Wayfarer reads.
        Assert.Equal(["core.main", "only.main@java"], Of(opened, Links(java, "java")).Workspace!.Modules.Select(module => module.Name));
        Assert.Null(Of(Opens(java)).Workspace);
    }

    [Theory]
    [InlineData(JvmBuildSystem.Gradle, JvmBuildSystem.Idea, true, null, null)]
    [InlineData(JvmBuildSystem.Idea, JvmBuildSystem.Gradle, false, "It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler.",
        "The Kotlin language server does not have the Kotlin of the linked build server, as it reads the opened folder itself.")]
    [InlineData(null, JvmBuildSystem.Gradle, true, null, null)]
    [InlineData(null, JvmBuildSystem.Maven, true, null, null)]
    [InlineData(null, JvmBuildSystem.Idea, false, "It reads this folder itself: there is no Gradle or Maven build in it.",
        "The Kotlin language server does not have the Kotlin of the linked build server, as it reads the opened folder itself.")]
    public void TheOpenedFoldersOwnBuildDecidesTheRoute(JvmBuildSystem? own, JvmBuildSystem link, bool isGiven, string? why, string? leftOut)
    {
        WorkspaceSnapshot? opened = own is { } system ? Build("", "core") with { BuildSystem = system } : null;
        JvmOwnerKey key = new(link, In("server"), "settings.gradle");
        LinkedWorkspace Of(WorkspaceSnapshot? linked) => new LinkedWorkspace(1, root, linked is null ? [] : [new WorkspaceSlice(1, key, linked, new(SliceState.Current))]).Linking([key]);
        KotlinModelRoute route = KotlinModelRoute.Of(opened, Of(Build("server", "core") with { BuildSystem = link }), own is null);
        Assert.Equal((isGiven, why, leftOut), (route.IsGiven, route.Why, route.LeftOut));
        // The route is by what the link is, model or none; and nothing is said to be left out that is not known to be there.
        route = KotlinModelRoute.Of(opened, Of(null), own is null);
        Assert.Equal((isGiven, why, null), (route.IsGiven, route.Why, route.LeftOut));
        // A folder that is no container is not one for having no model yet.
        if (own is null) Assert.False(KotlinModelRoute.Of(null, Of(null), isContainer: false).IsGiven);
    }
}
