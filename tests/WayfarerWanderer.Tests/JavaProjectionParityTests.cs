using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Java server's projects against those kept in <c>fixtures/jvm/java-projection</c>: each fixture imported, then built, then with the classes of its other
/// languages, and models made by hand. The pins of the fixtures were made while the projection of before phase 5 of the workspace model still stood beside this one and made the
/// same. Where the two differed on purpose, a model made by hand says what is right, each difference once:
/// <list type="number">
/// <item>A set is the one its reference's key names, not the first of its id: sets of two builds may have one id.</item>
/// <item>A module's build is its key's, not what comes before a colon in its id: a jar of another build is the project, and a shaded
/// jar of a project of this build is that jar, whatever the projects are called.</item>
/// <item>A folder two sets declare their output is neither of them, but the folder.</item>
/// <item>Projects of sets whose ids are alike are told apart by their keys, and no two have one name.</item>
/// <item>Other languages' classes are given by set key, and a set whose id differs from another's by case alone takes only its own.</item>
/// <item>Of sets that share a folder, a production main set owns it, then another production set, then the first by key, not by the
/// order of the modules.</item>
/// <item>An entry at the one output of a set is that set, though the build gave it coordinates and no set: the old projection matched
/// outputs only of entries with no coordinates.</item>
/// <item>A folder nested in another is excluded from it in the order the sets own folders (rank, then key), not the order of the modules,
/// shared or not.</item>
/// <item>An output named through a link is its set: the old projection compared paths as they were spelled, and took it for a folder.</item>
/// </list>
/// A file named both as a project's and as a plain file is had once, where it came first
/// (<see cref="AJarNamedTwiceIsHadOnceWhereItCameFirst"/>): with difference 2 it came up in Elasticsearch, and the old projection had it
/// already in three of its projects (build-tools' reaper jar), which now have it once.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JavaProjectionParityTests
{
    public static TheoryData<string> Fixtures => ["maven", "gradle", "maven-layouts", "gradle-layouts", "idea/course", "idea/multi", "idea/library", "idea/forms"];

    /// <summary>The fixtures that build on any machine: gradle-layouts asks for a Java 8 toolchain.</summary>
    private static readonly string[] Built = ["maven", "gradle", "maven-layouts"];

    private static readonly string MavenRepository = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository");

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task AFixturesProjectsAreAsTheyAreKept(string fixture)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy(fixture);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            if (fixture == GradleLayouts.Fixture)
            {
                // What it holds goes by the machine's JDKs: kept for a machine without Java 8, and checked by what is expected of it on one that has both.
                if (GradleLayouts.LacksJava8Alone(root, snapshot)) Same(GradleLayouts.WithoutJava8, "imported", snapshot);
                return;
            }
            Same(fixture, "imported", snapshot);
            if (fixture == "gradle") SameInAnotherCache(fixture + "-imported", snapshot);
            if (!Built.Contains(fixture)) return;
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, built.Output.TakeLast(20).Select(line => line.Line)));
            Same(fixture, "built", snapshot);
            // A folder of classes for every set that has Kotlin, as the bridge gives them.
            JvmSourceSet[] kotlin = [.. snapshot.Modules.SelectMany(module => module.SourceSets).Where(set => set.Roots.Any(at => at.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin))];
            if (kotlin.Length == 0) return;
            Dictionary<JvmSourceSet, string> classes = [];
            foreach (JvmSourceSet set in kotlin) classes[set] = Directory.CreateDirectory(Path.Combine(root, ".bridge", classes.Count.ToString(CultureInfo.InvariantCulture))).FullName;
            Same(fixture, "bridged", snapshot, classes);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>gradle-layouts whole, whichever JDKs are here: a copy that asks for one that is.</summary>
    [Fact]
    public async Task TheLayoutsProjectsAreWholeWhereTheirJdkIsHere()
    {
        (string root, int java) = GradleLayouts.CopyForAJdkThatIsHere();
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken);
            GradleLayouts.IsWhole(root, snapshot);
            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot);
            Assert.All(projects, project => Assert.Equal(java, project.Level));
            JdtEntry[] uses = [.. Of(projects, Path.Combine(root, "app"), "app:main").Entries];
            Assert.Equal(2, uses.Length);
            Assert.Equal(Of(projects, Path.Combine(root, "core"), "core:main").Name, uses[0].Project);
            Assert.Equal("commons-lang3-3.17.0.jar", Path.GetFileName(uses[1].Path));
            Pinned(GradleLayouts.Whole + "-imported", snapshot, projects, javaOfTheMachine: true);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>The same model on a machine whose Gradle has the same libraries and none of their sources, and then those of one: the very same pin. This machine's cache is only read.</summary>
    private static void SameInAnotherCache(string name, WorkspaceSnapshot snapshot)
    {
        string home = TestFolders.Create("wayfarer-gradle-home-"), kept = Path.DirectorySeparatorChar + "files-2.1" + Path.DirectorySeparatorChar;
        string Moved(string path)
        {
            int at = path.IndexOf(kept, StringComparison.Ordinal);
            if (at < 0) return path;
            string to = Path.Combine(home, "caches", "modules-2", path[(at + 1)..]);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (!File.Exists(to)) File.Copy(path, to);
            return to;
        }
        JvmClasspathEntry[] Entries(IReadOnlyList<JvmClasspathEntry> entries) => [.. entries.Select(entry => entry with { Path = Moved(entry.Path) })];
        JvmCompilerSettings? Settings(JvmCompilerSettings? of) => of is null ? null : of with { ModulePath = of.ModulePath?.Select(Moved).ToArray(), ProcessorPath = of.ProcessorPath?.Select(Moved).ToArray() };
        try
        {
            WorkspaceSnapshot there = snapshot with
            {
                Modules = [.. snapshot.Modules.Select(module => module with
                {
                    SourceSets = [.. module.SourceSets.Select(set => set with { CompileClasspath = Entries(set.CompileClasspath), RuntimeClasspath = Entries(set.RuntimeClasspath), Compiler = Settings(set.Compiler) })],
                    Compilations = [.. module.Compilations.Select(one => one with { Options = Settings(one.Options) })],
                })],
            };
            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(there);
            JdtEntry[] libraries = [.. projects.SelectMany(project => project.Entries).Where(entry => entry.Path is { } path && PathNames.IsUnder(path, home))];
            Assert.NotEmpty(libraries);
            Assert.All(libraries, entry => Assert.False(entry.Sources is { } sources && PathNames.IsUnder(sources, home)));
            Pinned(name, there, projects, javaOfTheMachine: true, home);

            // Once somebody asked for the sources of one, in a folder of their own as Gradle keeps them.
            string jar = libraries[0].Path!, fetched = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(jar))!, "0123456789abcdef", Path.GetFileNameWithoutExtension(jar) + "-sources.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(fetched)!);
            File.WriteAllBytes(fetched, []);
            projects = JdtWorkspaceModels.Projects(there with { });
            Assert.All(projects.SelectMany(project => project.Entries).Where(entry => entry.Path == jar), entry => Assert.Equal(fetched, entry.Sources));
            Pinned(name, there, projects, javaOfTheMachine: true, home);
        }
        finally { TestFolders.Delete(home); }
    }

    private static void Same(string fixture, string stage, WorkspaceSnapshot snapshot, IReadOnlyDictionary<JvmSourceSet, string>? classes = null) =>
        Pinned(fixture + "-" + stage, snapshot, JdtWorkspaceModels.Projects(snapshot, classes?.ToDictionary(pair => pair.Key.Key, pair => pair.Value)), javaOfTheMachine: fixture == "gradle");

    /// <summary>The projects are those kept in <c>fixtures/jvm/java-projection</c>. Which JDK and which sources Maven or Gradle has fetched are the machine's, so a pin says only that they are what
    /// they have to be: the set's own JDK, else the module's, else the import's, the first that is there; and the sources beside a jar in Maven's repository, or
    /// in a folder of the same version in Gradle's cache, where there are any. <paramref name="gradle"/> is Gradle's folder where it is not this machine's.
    /// The Gradle fixture names no Java, so its level is <paramref name="javaOfTheMachine"/>. A hash in a name may be of a folder's path, and is told by its place.</summary>
    private static void Pinned(string name, WorkspaceSnapshot snapshot, IReadOnlyList<JdtProject> projects, bool javaOfTheMachine = false, string? gradle = null)
    {
        foreach (JdtProject project in projects)
        {
            (JvmModule module, JvmSourceSet set) = Assert.Single(snapshot.Modules.Where(module => PathNames.Same(module.Root, project.ModuleRoot))
                .SelectMany(module => module.SourceSets.Where(set => set.Id == project.Set).Select(set => (module, set))));
            Assert.Equal(new[] { set.Jdk?.Home, module.CompileToolchain.Home, module.ImportToolchain.Home }.FirstOrDefault(home => home is { Length: > 0 } && Directory.Exists(home)), project.Jdk);
            if (javaOfTheMachine) Assert.Equal(JdkRelease.FeatureAt(project.Jdk!), project.Level);
            foreach (JdtEntry entry in project.Entries) SourcesAreTheDisks(entry);
        }
        List<string> hashes = [];
        string Told(Match hash)
        {
            if (!hashes.Contains(hash.Value)) hashes.Add(hash.Value);
            return $"~<{hashes.IndexOf(hash.Value) + 1}>";
        }
        JvmPins.Same("java-projection", name, snapshot.Root, EffectiveContexts.Of(snapshot.Root, projects).Select(line =>
        {
            line = Regex.Replace(line, @"(?<= compiler: JDK )(?!- level).+?(?= level )", "<jdk>");
            if (javaOfTheMachine) line = Regex.Replace(line, @"(?<= compiler: JDK <jdk> level )\d+", "<jdk>");
            if (Regex.Match(line, @" entry\[\d+\]: (.+) sources ") is { Success: true } entry && Keeper(entry.Groups[1].Value) is { } keeper)
                line = Regex.Replace(line, @"(?<= sources ).+?(?=( closed)?( module)?$)", keeper);
            if (gradle is not null) line = line.Replace(gradle, "<gradle>", PathNames.Comparison);
            return Regex.Replace(line, "~[0-9a-f]{8}", Told);
        }));
    }

    /// <summary>Whose cache a jar is in, as a pin says it; null for a jar of neither.</summary>
    private static string? Keeper(string jar) => PathNames.IsUnder(jar, MavenRepository) ? "<maven>" : PathNames.Slashed(jar).Contains("/files-2.1/", StringComparison.Ordinal) ? "<gradle>" : null;

    /// <summary>A library's sources are those that are there: beside it in Maven's repository; in Gradle's cache in any folder of its version, else those that Maven's repository has of it.</summary>
    private static void SourcesAreTheDisks(JdtEntry entry)
    {
        if (entry.Path is not { } jar || Keeper(jar) is not { } keeper) return;
        string name = Path.GetFileNameWithoutExtension(jar) + "-sources.jar", folder = Path.GetDirectoryName(jar)!;
        string there = Path.Combine(folder, name);
        if (keeper == "<gradle>")
        {
            // group/artifact/version/hash
            string version = Path.GetDirectoryName(folder)!;
            string[] of = PathNames.Slashed(version).Split('/')[^3..], cached = Directory.GetFiles(version, name, SearchOption.AllDirectories);
            if (cached.Length > 0)
            {
                Assert.Contains(entry.Sources, cached);
                return;
            }
            there = Path.Combine([MavenRepository, .. of[0].Split('.'), of[1], of[2], name]);
        }
        Assert.Equal(File.Exists(there) ? there : null, entry.Sources);
    }

    private static readonly JvmToolchain Jdk = new(null, 21, null);

    /// <summary>A build of an owner in <paramref name="root"/>, which is <paramref name="owner"/> for the build opened.</summary>
    private static JvmBuildKey Build(string root, string owner) => new(new JvmOwnerKey(JvmBuildSystem.Gradle, owner, "settings.gradle"), root);

    /// <summary>A set of Gradle's layout in <paramref name="folder"/>, with a class on disk, its output and classpath as given.</summary>
    private static JvmSourceSet Set(string folder, JvmModuleKey module, string id, string name, params JvmClasspathEntry[] uses)
    {
        bool test = name == "test";
        string sources = Path.Combine(folder, "src", name, "java");
        Directory.CreateDirectory(Path.Combine(sources, "p"));
        File.WriteAllText(Path.Combine(sources, "p", $"C{Math.Abs(StringComparer.Ordinal.GetHashCode(id + folder))}.java"), "package p; class C { }\n");
        return new JvmSourceSet(id, name, test, [new(sources, test ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [Path.Combine(folder, "build", "classes", "java", name)], uses, uses)
        { Key = new(module, name), Compiler = new JvmCompilerSettings { Release = 17 } };
    }

    private static JvmModule Module(JvmModuleKey key, string id, string folder, params JvmSourceSet[] sets) =>
        new(id, id.Split(':')[^1], folder, Jdk, Jdk, Jdk, [], []) { Key = key, SourceSets = sets };

    /// <summary>An entry of a set's, as an import names it: by id and key, at its output or another path.</summary>
    private static JvmClasspathEntry Uses(JvmSourceSet set, string? path = null) => new(path ?? set.Outputs[0], null, set.Id) { Target = set.Key };

    private static WorkspaceSnapshot Snapshot(string root, params JvmModule[] modules) =>
        new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle"), Jdk, modules);

    /// <summary>The projects and notes of a snapshot as its disk is now.</summary>
    private static JdtProjection Projection(WorkspaceSnapshot snapshot)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        return JdtWorkspaceModels.Of(snapshot.Queries.Observing(JvmObserved.Read(snapshot, cancel: cancel), cancel));
    }

    private static JdtProject Of(IReadOnlyList<JdtProject> projects, string folder, string set) =>
        projects.Single(project => PathNames.Same(project.ModuleRoot, folder) && project.Set == set);

    /// <summary>A composite build whose own project <c>tools</c> and the included build <c>tools</c>, whose root project the import names
    /// without a colon, use each other: each has the other's set, by key. The old projection took both for the first, which then had
    /// itself, left out, and a reference the build could not tell (two modules of one name) took the first's project too.</summary>
    [Fact]
    public void ASetIsTheOneItsKeyNames()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root), included = Build(Path.Combine(root, "included"), root);
            string mine = Path.Combine(root, "tools"), theirs = Path.Combine(root, "included");
            JvmModuleKey toolsKey = new(own, ":tools"), includedKey = new(included, ":");
            JvmSourceSet theirMain = Set(theirs, includedKey, "tools:main", "main");
            JvmSourceSet myMain = Set(mine, toolsKey, "tools:main", "main", Uses(theirMain));
            theirMain = theirMain with { CompileClasspath = [Uses(myMain)], RuntimeClasspath = [Uses(myMain)] };
            // A folder the build says is a project's, and cannot tell whose.
            string unknown = Directory.CreateDirectory(Path.Combine(root, "unknown")).FullName;
            JvmSourceSet test = Set(mine, toolsKey, "tools:test", "test", Uses(myMain), new JvmClasspathEntry(unknown, null, "tools:main") { Unresolved = "2 modules are named tools" });
            WorkspaceSnapshot snapshot = Snapshot(root, Module(toolsKey, "tools", mine, myMain, test), Module(includedKey, "tools", theirs, theirMain));

            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot);
            Pinned(nameof(ASetIsTheOneItsKeyNames), snapshot, projects);
            JdtProject mineMain = Of(projects, mine, "tools:main"), theirsMain = Of(projects, theirs, "tools:main");
            Assert.Equal([new JdtEntry(theirsMain.Name, null)], mineMain.Entries);
            Assert.Equal([new JdtEntry(mineMain.Name, null)], theirsMain.Entries);
            Assert.Equal([new JdtEntry(mineMain.Name, null), new JdtEntry(null, unknown), new JdtEntry(theirsMain.Name, null, Closed: true)], Of(projects, mine, "tools:test").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>The project <c>tools:x</c> of the build opened and the build <c>tools</c> it includes: the shaded jar of the first is that
    /// jar to <c>app</c>, of the same build, and the jar of the included build's <c>lib</c> is that project to <c>tools:x</c>. The old
    /// projection told a build by what comes before a colon in a module's id, and had each the other way round.</summary>
    [Fact]
    public void ABuildIsToldByItsKeyAndNotByItsId()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root), tools = Build(Path.Combine(root, "tools-build"), root);
            string app = Path.Combine(root, "app"), x = Path.Combine(root, "tools", "x"), lib = Path.Combine(root, "tools-build", "lib");
            JvmModuleKey appKey = new(own, ":app"), xKey = new(own, ":tools:x"), libKey = new(tools, ":lib");
            string shaded = Path.Combine(x, "build", "libs", "x-all.jar"), plain = Path.Combine(lib, "build", "libs", "lib.jar");
            foreach (string jar in new[] { shaded, plain })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
                File.WriteAllBytes(jar, []);
            }
            JvmSourceSet libMain = Set(lib, libKey, "tools:lib:main", "main");
            JvmSourceSet xMain = Set(x, xKey, "tools:x:main", "main", Uses(libMain, plain));
            JvmSourceSet appMain = Set(app, appKey, "app:main", "main", Uses(xMain, shaded));
            WorkspaceSnapshot snapshot = Snapshot(root, Module(appKey, "app", app, appMain), Module(xKey, "tools:x", x, xMain), Module(libKey, "tools:lib", lib, libMain));

            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot);
            Pinned(nameof(ABuildIsToldByItsKeyAndNotByItsId), snapshot, projects);
            JdtEntry shadedJar = new(null, shaded), libProject = new(Of(projects, lib, "tools:lib:main").Name, null);
            Assert.Equal([shadedJar], Of(projects, app, "app:main").Entries);
            Assert.Equal([libProject], Of(projects, x, "tools:x:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A folder two sets declare their output is a folder of classes: the old projection took it for the first set's project.</summary>
    [Fact]
    public void AFolderTwoSetsCompileIntoIsNeitherOfThem()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root);
            string shared = Directory.CreateDirectory(Path.Combine(root, "classes")).FullName;
            JvmSourceSet Into(string module) => Set(Path.Combine(root, module), new(own, ":" + module), module + ":main", "main") with { Outputs = [shared] };
            JvmSourceSet a = Into("a"), b = Into("b");
            JvmSourceSet c = Set(Path.Combine(root, "c"), new(own, ":c"), "c:main", "main", new JvmClasspathEntry(shared, null, null));
            WorkspaceSnapshot snapshot = Snapshot(root, Module(new(own, ":a"), "a", Path.Combine(root, "a"), a), Module(new(own, ":b"), "b", Path.Combine(root, "b"), b),
                Module(new(own, ":c"), "c", Path.Combine(root, "c"), c));
            Pinned(nameof(AFolderTwoSetsCompileIntoIsNeitherOfThem), snapshot, JdtWorkspaceModels.Projects(snapshot));

            Assert.Equal([new JdtEntry(null, shared)], Of(JdtWorkspaceModels.Projects(snapshot), Path.Combine(root, "c"), "c:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A folder one set declares its output is that set, whatever else the build said of it; the old projection took one with
    /// coordinates for a library's folder.</summary>
    [Fact]
    public void AnEntryAtOneSetsOutputIsThatSet()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root);
            string a = Path.Combine(root, "a"), c = Path.Combine(root, "c");
            JvmSourceSet main = Set(a, new(own, ":a"), "a:main", "main");
            Directory.CreateDirectory(main.Outputs[0]);
            JvmSourceSet uses = Set(c, new(own, ":c"), "c:main", "main", new JvmClasspathEntry(main.Outputs[0], "example:a:1", null));
            WorkspaceSnapshot snapshot = Snapshot(root, Module(new(own, ":a"), "a", a, main), Module(new(own, ":c"), "c", c, uses));
            Pinned(nameof(AnEntryAtOneSetsOutputIsThatSet), snapshot, JdtWorkspaceModels.Projects(snapshot));

            Assert.Equal([new JdtEntry("a.main", null)], Of(JdtWorkspaceModels.Projects(snapshot), c, "c:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>Three builds each with a set <c>x:main</c>: three names. The old projection gave the second and the third one.</summary>
    [Fact]
    public void SetsOfOneIdAreProjectsOfThreeNames()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmModule[] modules = [.. new[] { "one", "two", "three" }.Select(build =>
            {
                string folder = Path.Combine(root, build);
                JvmModuleKey key = new(Build(folder, root), ":");
                return Module(key, "x", folder, Set(folder, key, "x:main", "main"));
            })];
            WorkspaceSnapshot snapshot = Snapshot(root, modules);
            Pinned(nameof(SetsOfOneIdAreProjectsOfThreeNames), snapshot, JdtWorkspaceModels.Projects(snapshot));
            string[] names = [.. JdtWorkspaceModels.Projects(snapshot).Select(project => project.Name)];
            Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal("x.main", names[0]);
            Assert.Equal("x.main~17a41a55", names[1]);
            // Stable: the same model makes the same names.
            Assert.Equal(names, JdtWorkspaceModels.Projects(snapshot with { }).Select(project => project.Name));
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>Classes compiled of other languages go to the set whose key they are given by: of two whose ids differ by case alone, one.
    /// The client took them by an id compared without case where the platform compares paths so.</summary>
    [Fact]
    public void OtherLanguagesClassesGoToTheSetOfTheirKey()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root);
            string upper = Path.Combine(root, "Upper"), lower = Path.Combine(root, "lower");
            JvmModuleKey upperKey = new(own, ":App"), lowerKey = new(own, ":app");
            JvmSourceSet big = Set(upper, upperKey, "App:main", "main"), small = Set(lower, lowerKey, "app:main", "main");
            WorkspaceSnapshot snapshot = Snapshot(root, Module(upperKey, "App", upper, big), Module(lowerKey, "app", lower, small));
            string classes = Directory.CreateDirectory(Path.Combine(root, "kotlin-classes")).FullName;

            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot, new Dictionary<JvmSourceSetKey, string> { [small.Key] = classes });
            Pinned(nameof(OtherLanguagesClassesGoToTheSetOfTheirKey), snapshot, projects);
            Assert.Equal([new JdtEntry(null, classes)], Of(projects, lower, "app:main").Entries);
            Assert.Empty(Of(projects, upper, "App:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>Of a folder two production sets of one module share, the first by key owns it whichever order the module lists them in;
    /// the old projection took the first listed.</summary>
    [Fact]
    public void AFolderSharedBySetsOfOneRankIsOwnedByTheFirstByKey()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmModuleKey key = new(Build(root, root), ":");
            JvmSourceSet alpha = Set(root, key, "m:alpha", "alpha"), zeta = Set(root, key, "m:zeta", "zeta") with { Roots = alpha.Roots };
            WorkspaceSnapshot snapshot = Snapshot(root, Module(key, "m", root, zeta, alpha));
            JdtProjection projection = Projection(snapshot);
            Pinned(nameof(AFolderSharedBySetsOfOneRankIsOwnedByTheFirstByKey), snapshot, projection.Projects);
            Assert.Equal((true, false), (Of(projection.Projects, root, "m:zeta").Roots[0].Shared, Of(projection.Projects, root, "m:alpha").Roots[0].Shared));
            Assert.Equal([$"The folder {alpha.Roots[0].Path} is in 2 source sets (m:alpha, m:zeta): the Java server opens its files in m:alpha."], projection.Notes);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A set compiled again for a newer Java (a multi-release jar's sources) is read as its own compilation compiles it, on that
    /// compilation's JDK, and the other is a note; a compilation that only runs processors is none. Notes are bounded.</summary>
    [Fact]
    public void ASetCompiledTwiceIsReadAsItsOwnCompilationAndTheOtherIsNoted()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            string home = JdkEnvironment.Current.FindTooling().Home;
            JvmModule Twice(string name)
            {
                string folder = Path.Combine(root, name);
                JvmModuleKey key = new(Build(root, root), ":" + name);
                JvmSourceSet main = Set(folder, key, name + ":main", "main");
                JvmCompilation own = new(new(key, "compileJava"), "java", "jvm", false, [main.Key]) { Options = new JvmCompilerSettings { Release = 17 }, Jdk = new JvmToolchain(home, 21, null) };
                JvmCompilation newer = new(new(key, "compileJava21Java"), "java", "jvm", false, [main.Key]) { Options = new JvmCompilerSettings { Release = 21 } };
                JvmCompilation processing = new(new(key, "compileGenJava"), "java", "jvm", false, [main.Key]) { Options = new JvmCompilerSettings { Processing = JvmProcessing.Only } };
                JvmCompilation kotlin = new(new(key, "compileKotlin"), "kotlin", "jvm", false, [main.Key]);
                return Module(key, name, folder, main with { Compile = own.Key }) with { Compilations = [own, newer, processing, kotlin] };
            }
            WorkspaceSnapshot snapshot = Snapshot(root, Twice("mr"));
            JdtProjection projection = Projection(snapshot);
            Pinned(nameof(ASetCompiledTwiceIsReadAsItsOwnCompilationAndTheOtherIsNoted), snapshot, projection.Projects);
            JdtProject main = Assert.Single(projection.Projects);
            Assert.Equal((home, 17, true), (main.Jdk, main.Level, main.Release));
            Assert.Equal(["The Java server reads mr:main as compileJava (Java 17) compiles it, and not as compileJava21Java (Java 21) does."], projection.Notes);

            WorkspaceSnapshot many = Snapshot(root, [.. Enumerable.Range(0, JdtWorkspaceModels.MostNotes + 5).Select(at => Twice("mr" + at.ToString(CultureInfo.InvariantCulture)))]);
            IReadOnlyList<string> notes = Projection(many).Notes;
            Assert.Equal(JdtWorkspaceModels.MostNotes + 1, notes.Count);
            Assert.Equal("5 more such choices are not said.", notes[^1]);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>An included build's jar a set names as a plain file and a set it uses names as that build's project: the plain file, in its
    /// place, and not the project too; and named first as the project, the project alone. Elasticsearch's build-tools-internal does both.</summary>
    [Fact]
    public void AJarNamedTwiceIsHadOnceWhereItCameFirst()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root), other = Build(Path.Combine(root, "lib-build"), root);
            string lib = Path.Combine(root, "lib-build", "lib"), x = Path.Combine(root, "x"), app = Path.Combine(root, "app"), app2 = Path.Combine(root, "app2");
            string jar = Path.Combine(lib, "build", "libs", "lib.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
            File.WriteAllBytes(jar, []);
            JvmModuleKey libKey = new(other, ":"), xKey = new(own, ":x"), appKey = new(own, ":app"), app2Key = new(own, ":app2");
            JvmSourceSet libMain = Set(lib, libKey, "lib:main", "main");
            JvmSourceSet xMain = Set(x, xKey, "x:main", "main", Uses(libMain, jar));
            JvmSourceSet appMain = Set(app, appKey, "app:main", "main", new JvmClasspathEntry(jar, null, null), Uses(xMain));
            JvmSourceSet app2Main = Set(app2, app2Key, "app2:main", "main", Uses(libMain, jar), new JvmClasspathEntry(jar, null, null));
            WorkspaceSnapshot snapshot = Snapshot(root, Module(libKey, "lib", lib, libMain), Module(xKey, "x", x, xMain), Module(appKey, "app", app, appMain), Module(app2Key, "app2", app2, app2Main));

            IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(snapshot);
            Pinned(nameof(AJarNamedTwiceIsHadOnceWhereItCameFirst), snapshot, projects);
            Assert.Equal([new JdtEntry(null, jar), new JdtEntry("x.main", null)], Of(projects, app, "app:main").Entries);
            Assert.Equal([new JdtEntry("lib.main", null)], Of(projects, app2, "app2:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A folder nested in two others' is excluded from the outer in the order the sets own folders: alpha's before zeta's, whichever
    /// the module lists first. The old projection went by the module's order.</summary>
    [Fact]
    public void NestedFoldersAreExcludedInTheOrderTheSetsOwnThem()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmModuleKey key = new(Build(root, root), ":");
            JvmSourceSet main = Set(root, key, "m:main", "main");
            string outer = main.Roots[0].Path;
            JvmSourceSet Inner(string name)
            {
                string folder = Directory.CreateDirectory(Path.Combine(outer, name)).FullName;
                return Set(root, key, "m:" + name, name) with { Roots = [new(folder, JvmSourceKind.MainJava)] };
            }
            WorkspaceSnapshot snapshot = Snapshot(root, Module(key, "m", root, main, Inner("zeta"), Inner("alpha")));
            Pinned(nameof(NestedFoldersAreExcludedInTheOrderTheSetsOwnThem), snapshot, JdtWorkspaceModels.Projects(snapshot));
            Assert.Equal(["alpha/", "zeta/"], Of(JdtWorkspaceModels.Projects(snapshot), root, "m:main").Roots[0].Excludes);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A set's output named through a link to it is that set, as the workspace's answers make each output canonical; the old
    /// projection compared spellings and took the link for a folder of classes.</summary>
    [Fact]
    public void AnOutputNamedThroughALinkIsItsSet()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        try
        {
            JvmBuildKey own = Build(root, root);
            string a = Path.Combine(root, "a"), c = Path.Combine(root, "c"), link = Path.Combine(root, "linked");
            JvmSourceSet main = Set(a, new(own, ":a"), "a:main", "main");
            Directory.CreateDirectory(main.Outputs[0]);
            try
            {
                Directory.CreateSymbolicLink(link, main.Outputs[0]);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This system lets no one without the right make a link.");
            }
            JvmSourceSet uses = Set(c, new(own, ":c"), "c:main", "main", new JvmClasspathEntry(link, null, null));
            WorkspaceSnapshot snapshot = Snapshot(root, Module(new(own, ":a"), "a", a, main), Module(new(own, ":c"), "c", c, uses));
            Pinned(nameof(AnOutputNamedThroughALinkIsItsSet), snapshot, JdtWorkspaceModels.Projects(snapshot));

            Assert.Equal([new JdtEntry("a.main", null)], Of(JdtWorkspaceModels.Projects(snapshot), c, "c:main").Entries);
        }
        finally { TestFolders.Delete(root); }
    }

    /// <summary>A publish stopped while it waits for the snapshot's answers waits no longer, leaves the answers being made to finish, makes
    /// none again and writes no model; stopped while it makes them itself, it makes them once. One not stopped writes the model.</summary>
    [Fact]
    public async Task AStoppedPublishWaitsNoLongerMakesNothingAgainAndWritesNoModel()
    {
        string root = TestFolders.Create("wayfarer-parity-");
        using ManualResetEventSlim started = new(), release = new();
        try
        {
            JvmModuleKey key = new(Build(root, root), ":");
            WorkspaceSnapshot snapshot = Snapshot(root, Module(key, "m", root, Set(root, key, "m:main", "main")));
            string file = Path.Combine(root, "model.json");
            Dictionary<JvmSourceSetKey, string> none = [];
            StrongBox<int> made = new();
            WorkspaceQueries.Counting.Value = made;
            WorkspaceQueries.Starting.Value = _ =>
            {
                started.Set();
                release.Wait(TimeSpan.FromMinutes(1));
            };
            // The session's, which the publish waits for.
            Task<WorkspaceQueries?> session = snapshot.PrepareQueriesAsync(CancellationToken.None);
            Assert.True(started.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
            using (CancellationTokenSource stop = new())
            {
                Task publishing = JvmLanguageClient.WriteModelAsync(snapshot, null, none, file, 1, "s", stop.Token);
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
            }
            Assert.False(File.Exists(file));
            Assert.Equal(1, made.Value);
            release.Set();
            Assert.NotNull(await session);
            Assert.Equal(1, made.Value);

            // Its own, which its stop stops.
            WorkspaceSnapshot again = snapshot with { };
            started.Reset();
            WorkspaceQueries.Starting.Value = cancel =>
            {
                started.Set();
                cancel.WaitHandle.WaitOne(TimeSpan.FromMinutes(1));
            };
            using (CancellationTokenSource stop = new())
            {
                Task publishing = JvmLanguageClient.WriteModelAsync(again, null, none, file, 2, "s", stop.Token);
                Assert.True(started.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
            }
            Assert.Equal(2, made.Value);
            Assert.Null(again.ReadyQueries);
            Assert.False(File.Exists(file) || File.Exists(file + ".tmp"));

            WorkspaceQueries.Starting.Value = null;
            (JdtProjection projection, _) = await JvmLanguageClient.WriteModelAsync(again, null, none, file, 3, "s", TestContext.Current.CancellationToken);
            Assert.Single(projection.Projects);
            Assert.True(File.Exists(file));
            Assert.Equal(3, made.Value);
        }
        finally
        {
            release.Set();
            WorkspaceQueries.Starting.Value = null;
            WorkspaceQueries.Counting.Value = null;
            TestFolders.Delete(root);
        }
    }

    /// <summary>A snapshot is older than another of the same folder with a higher generation, and of no other folder.</summary>
    [Fact]
    public void ASnapshotIsOlderOnlyThanALaterOneOfItsFolder()
    {
        WorkspaceSnapshot two = Snapshot(Path.GetFullPath("one")) with { Generation = 2 };
        Assert.True(JvmLanguageClient.IsOlder(two with { Generation = 1 }, two));
        Assert.False(JvmLanguageClient.IsOlder(two with { Generation = 3 }, two));
        Assert.False(JvmLanguageClient.IsOlder(two, two));
        Assert.False(JvmLanguageClient.IsOlder(two with { Generation = 1, Root = Path.GetFullPath("other") }, two));
        Assert.False(JvmLanguageClient.IsOlder(two, null));
    }
}
