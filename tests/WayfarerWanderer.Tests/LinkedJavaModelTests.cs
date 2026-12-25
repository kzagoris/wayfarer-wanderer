using System.Text;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using static WayfarerWanderer.Tests.UnlinkedJavaModelTests;

namespace WayfarerWanderer.Tests;

/// <summary>One projection for the Java server of several builds, on models made by hand: what each build's projects are called, whose
/// source an entry is, and what is said of them.</summary>
public sealed class LinkedJavaModelTests : IDisposable
{
    private readonly string root = TestFolders.Create("linked-java-");

    public void Dispose() => TestFolders.Delete(root);

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private static JdtOwner Opens(WorkspaceSnapshot snapshot) => new(Queries(snapshot), new(null, "desk"));

    private static JdtOwner Links(WorkspaceSnapshot snapshot, string folder = "server") => new(Queries(snapshot), new(folder, folder));

    /// <summary>A build in <paramref name="folder"/> with one module of one set, its name and level as given.</summary>
    private WorkspaceSnapshot Of(string folder, string name, int level, Func<JvmSourceSet, JvmSourceSet>? with = null, params JvmClasspathEntry[] uses)
    {
        string at = folder.Length == 0 ? root : In(folder);
        JvmModuleKey key = new(Build(at), ":" + name);
        JvmSourceSet set = Set(Path.Combine(at, name), key, name + ":main", "main", level, uses);
        return Snapshot(at, Module(key, name, Path.Combine(at, name), level, with?.Invoke(set) ?? set));
    }

    private static JvmSourceSet MainOf(WorkspaceSnapshot snapshot) => snapshot.Modules[0].SourceSets[0];

    private static JdtProject Named(JdtProjection made, string name) => Assert.Single(made.Projects, project => project.Name == name);

    /// <summary>A file at a path, as a jar that was built.</summary>
    private static string Built(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    [Fact]
    public void TheOpenedBuildsProjectsAreAsTheBaseMadeThemBesideALink()
    {
        WorkspaceSnapshot opened = Opened(root), linked = Of("server", "core", 11);
        JdtProjection made = JdtWorkspaceModels.Of([Opens(opened), Links(linked)]);
        string[] alone = AtTheBase.Split('\n')[..7];
        Assert.Equal(alone, Said(root, opened, made).Split('\n')[..7]);
        Assert.Equal([.. JdtWorkspaceModels.Of(Queries(opened)).Projects.Select(project => project.Name), "core.main@server"], made.Projects.Select(project => project.Name));
        // Each core has its own folder, module and level.
        JdtProject own = Named(made, "core.main"), other = Named(made, "core.main@server");
        Assert.Equal([In("core", "src", "main", "java")], own.Roots.Select(at => at.Path));
        Assert.Equal([In("server", "core", "src", "main", "java")], other.Roots.Select(at => at.Path));
        Assert.Equal((17, 11), (own.Level, other.Level));
        Assert.Equal((In("core"), In("server", "core")), (own.ModuleRoot, other.ModuleRoot));
        Assert.Empty(other.Entries);
    }

    /// <summary>With one owner alone, the projection is that of its answers, notes and problems too.</summary>
    [Fact]
    public void OneOwnerAloneIsAsTheBaseMadeIt()
    {
        WorkspaceSnapshot opened = Opened(root);
        Assert.Equal(AtTheBase, Said(root, opened, JdtWorkspaceModels.Of([Opens(opened)])));
    }

    [Fact]
    public void AnEntryIsAnotherOwnersProjectWhereThatOwnerDeclaresItsPath()
    {
        WorkspaceSnapshot library = Of("server", "core", 17);
        JvmSourceSet core = MainOf(library);
        string jar = In("server", "core", "build", "libs", "core.jar"), undeclared = Built(In("server", "core", "build", "libs", "core-fat.jar")), stored = Built(In("repository", "core-1.jar"));
        // The link's own app is made of the core's jar, which is how its model says whose that is.
        JvmModuleKey user = new(Build(In("server")), ":user");
        library = library with { Modules = [.. library.Modules, Module(user, "user", In("server", "user"), 17, Set(In("server", "user"), user, "user:main", "main", 17, Uses(core, jar)))] };

        JdtEntry[] Entries(params JvmClasspathEntry[] uses) => [.. Named(JdtWorkspaceModels.Of([Opens(Of("", "app", 21, null, uses)), Links(library)]), "app.main").Entries];
        JdtEntry project = new("core.main@server", null);
        Assert.Equal([project], Entries(new JvmClasspathEntry(core.Outputs[0], null, null)));
        Assert.Equal([project], Entries(new JvmClasspathEntry(jar, null, null)));
        Assert.Equal([project], Entries(new JvmClasspathEntry(core.Outputs[0], null, null), new JvmClasspathEntry(jar, null, null)));
        // Its name, its coordinates and its folder make none: a file is itself, and one that is not there is nothing.
        Assert.Equal([new JdtEntry(null, stored), new JdtEntry(null, undeclared), project], Entries(new(stored, "g:core:1", null), new(undeclared, "g:core:1:fat", null),
            new(In("repository", "core-2.jar"), "g:core:2", null), new(core.Outputs[0], null, null)));

        // The other way round, and only to run with.
        WorkspaceSnapshot opened = Of("", "app", 21);
        WorkspaceSnapshot running = Of("server", "core", 17, set => set with { RuntimeClasspath = [new(MainOf(opened).Outputs[0], null, null)] });
        Assert.Equal([new JdtEntry("app.main", null, Closed: true)], Named(JdtWorkspaceModels.Of([Opens(opened), Links(running)]), "core.main@server").Entries);
    }

    /// <summary>A jar in a repository is no build's own, though a model says of which of its sets it is: another may have it there of any build.</summary>
    [Theory]
    [InlineData("server/core/build/libs/core-1.jar", true)]
    [InlineData("repository/g/core/1/core-1.jar", false)]
    [InlineData("server/core/build/repository/g/core/1-SNAPSHOT/core-1-20260101.120000-1.jar", false)]
    [InlineData("server/libs/core-1.jar", false)]
    public void AJarOfARepositoryIsNobodysProject(string path, bool isMade)
    {
        WorkspaceSnapshot library = Of("server", "core", 17);
        string jar = Built(Path.GetFullPath(In(path)));
        JvmModuleKey user = new(Build(In("server")), ":user");
        library = library with { Modules = [.. library.Modules, Module(user, "user", In("server", "user"), 17, Set(In("server", "user"), user, "user:main", "main", 17, Uses(MainOf(library), jar)))] };
        JdtProjection made = JdtWorkspaceModels.Of([Opens(Of("", "app", 21, null, new JvmClasspathEntry(jar, "g:core:1", null))), Links(library)]);
        Assert.Equal([isMade ? new JdtEntry("core.main@server", null) : new JdtEntry(null, jar)], Named(made, "app.main").Entries);
    }

    /// <summary>What two sets declare theirs is neither's, and what has no project stays the file it is.</summary>
    [Fact]
    public void AnEntryOfNoOneProjectStaysAFile()
    {
        WorkspaceSnapshot library = Of("server", "core", 17), other = Of("tools", "core", 17);
        string folder = Directory.CreateDirectory(MainOf(library).Outputs[0]).FullName;
        WorkspaceSnapshot opened = Of("", "app", 21, null, new JvmClasspathEntry(folder, null, null));
        IReadOnlyList<JdtEntry> Entries(params JdtOwner[] links) => Named(JdtWorkspaceModels.Of([Opens(opened), .. links]), "app.main").Entries;
        Assert.Equal([new JdtEntry("core.main@server", null)], Entries(Links(library), Links(other, "tools")));
        WorkspaceSnapshot both = other with { Modules = [other.Modules[0] with { SourceSets = [MainOf(other) with { Outputs = [folder] }] }] };
        Assert.Equal([new JdtEntry(null, folder)], Entries(Links(library), Links(both, "tools")));
        File.Delete(Path.Combine(MainOf(library).Roots[0].Path, "p", "Util.java"));
        Directory.Delete(MainOf(library).Roots[0].Path, recursive: true);
        Assert.Equal([new JdtEntry(null, folder)], Entries(Links(library)));
    }

    [Fact]
    public void AFolderOfTwoOwnersIsOpenedInOneByTheRuleForSharedFolders()
    {
        string shared = Directory.CreateDirectory(In("shared", "java")).FullName;
        JvmSourceSet Sharing(JvmSourceSet set) => set with { Roots = [.. set.Roots, new(shared, set.IsTest ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)] };
        JdtProjection made = JdtWorkspaceModels.Of([Opens(Of("", "core", 17, Sharing)), Links(Of("server", "core", 17, Sharing))]);
        Assert.Equal((false, true), (Named(made, "core.main").Roots[1].Shared, Named(made, "core.main@server").Roots[1].Shared));
        Assert.Equal([$"The folder {shared} is in 2 source sets (core:main (desk), core:main (server)): the Java server opens its files in core:main (desk)."], made.Notes);
        // Production comes before tests, whoever's; a set whose name no other owner has is said as it is.
        made = JdtWorkspaceModels.Of([Opens(Of("", "app", 17, set => Sharing(set with { IsTest = true }))), Links(Of("server", "core", 17, Sharing))]);
        Assert.Equal((true, false), (Named(made, "app.main").Roots[1].Shared, Named(made, "core.main@server").Roots[1].Shared));
        Assert.Equal([$"The folder {shared} is in 2 source sets (core:main, app:main): the Java server opens its files in core:main."], made.Notes);
    }

    [Fact]
    public void AProblemNamesTheOwnerWhereTwoModulesReadAlike()
    {
        JvmModuleKey only = new(Build(In("server")), ":only");
        WorkspaceSnapshot linked = Of("server", "core", 25);
        linked = linked with { Modules = [.. linked.Modules, Module(only, "only", In("server", "only"), 25, Set(In("server", "only"), only, "only:main", "main", 25))] };
        JdtProjection made = JdtWorkspaceModels.Of([Opens(Of("", "core", 17)), Links(linked)]);
        JavaModelApplied applied = new(1, "21", 0, 0, 0, 0, [new("core.main", null, null, 1, 0, ["it is incomplete"])]);
        Assert.Equal(["The Java language server has core (desk) only in part: it is incomplete", "core (server) is compiled as Java 25, and the Java language server knows Java up to 21.",
            "only is compiled as Java 25, and the Java language server knows Java up to 21."], JvmLanguageClient.Problems(made, applied, 21).Select(problem => problem.Summary));
    }

    [Fact]
    public void ALinksNameIsItsOwnWhoeverElseThereIs()
    {
        WorkspaceSnapshot opened = Of("", "core", 17), one = Of("one", "core", 17), two = Of("two", "core", 17);
        string[] Names(params JdtOwner[] owners) => [.. JdtWorkspaceModels.Of(owners).Projects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(["core.main", "core.main@a.b~" + Hash("a/b"), "core.main@a.b"], new[] { Names(Opens(opened))[0], Names(Links(one, "a/b"))[0], Names(Links(two, "a.b"))[0] });
        string[] all = Names(Links(two, "a.b"), Links(one, "a/b"), Opens(opened));
        Assert.Equal(["core.main", "core.main@a.b", "core.main@a.b~" + Hash("a/b")], all);
        Assert.Equal(all, Names(Opens(opened), Links(one, "a/b"), Links(two, "a.b")));
    }

    private static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    [Theory]
    [InlineData("server", "Server")]
    [InlineData("a/b", "a.b")]
    [InlineData("a b", "a_b")]
    [InlineData("a@b", "a.b")]
    [InlineData("a~b", "a.b")]
    [InlineData(".a", "a")]
    [InlineData("ä", "Ä")]
    public void TwoFoldersMakeTwoNamesWhateverTheCase(string one, string other)
    {
        string first = new OwnerName(one, one).Project("core.main"), second = new OwnerName(other, other).Project("core.main");
        Assert.NotEqual(first, second, StringComparer.OrdinalIgnoreCase);
        foreach (string name in new[] { first, second })
        {
            Assert.StartsWith("core.main@", name, StringComparison.Ordinal);
            Assert.Equal(1, name.Count(letter => letter == '@'));
            Assert.Matches(@"^[\w\-.~@]+$", name);
        }
        Assert.Equal("core.main", new OwnerName(null, "desk").Project("core.main"));
        Assert.Equal("core.main@server", new OwnerName("server", "server").Project("core.main"));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("φάκελος")]
    public void ALongNameIsCutAndStillItsOwn(string part)
    {
        string deep = string.Join('/', Enumerable.Repeat(part, 40)), wide = string.Concat(Enumerable.Repeat(part, 40));
        string[] names = [.. from folder in new[] { deep + "/one", deep + "/two", "server" } from plain in new[] { "core.main", wide + "1", wide + "2" } select new OwnerName(folder, folder).Project(plain)];
        Assert.Equal(9, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.InRange(Encoding.UTF8.GetByteCount(name), 1, OwnerName.Longest));
        Assert.Contains("core.main@server", names);
    }
}
