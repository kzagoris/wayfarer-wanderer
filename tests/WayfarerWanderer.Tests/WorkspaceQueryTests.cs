using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The answers of one snapshot (<see cref="WorkspaceQueries"/>) against a plain scan of every module, set and folder, on
/// snapshots made by hand and on every JVM fixture's import: which folders hold a file and which compilations compile it, how a
/// classpath entry is known and what uses a set, read off indexes made once, with no disk read at a question.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class WorkspaceQueryTests : IDisposable
{
    private static readonly JvmToolchain None = new(null, null, null);

    private readonly string root = TestFolders.Create("wayfarer-queries-");

    public void Dispose() => TestFolders.Delete(root);

    private string At(string path) => Path.GetFullPath(Path.Combine(root, path));

    private JvmBuildKey Build => new(new JvmOwnerKey(JvmBuildSystem.Gradle, root, "settings.gradle"), root);

    private JvmModuleKey ModuleKey(string id) => new(Build, ":" + id);

    private JvmSourceSetKey SetKey(string module, string name) => new(ModuleKey(module), name);

    private JvmCompilationKey CompilationKey(string module, string name) => new(ModuleKey(module), name);

    private JvmSourceSet Set(string module, string name, bool test, JvmSourceRoot[] roots, string[]? outputs = null, JvmClasspathEntry[]? compile = null,
        JvmClasspathEntry[]? runtime = null, string? own = null) =>
        new($"{module}:{name}", name, test, roots, outputs ?? [At($"{module}/build/classes/{name}")], compile ?? [], runtime ?? compile ?? [])
        {
            Key = SetKey(module, name),
            Compile = own is null ? null : CompilationKey(module, own),
        };

    private JvmCompilation Compilation(string module, string name, bool test, string[] sets, string language = "java", string[]? includes = null, string[]? excludes = null) =>
        new(CompilationKey(module, name), language, "jvm", test, [.. sets.Select(set => SetKey(module, set))])
        {
            Options = new JvmCompilerSettings { Includes = includes ?? [], Excludes = excludes ?? [] },
        };

    private JvmModule Module(string id, string folder, JvmSourceSet[] sets, JvmCompilation[]? compilations = null, string? problem = null) =>
        new(id, id, At(folder), [], new JvmClasspath([], [], []), None, None, None, [], []) { Key = ModuleKey(id), SourceSets = sets, Compilations = compilations ?? [], Problem = problem };

    private WorkspaceSnapshot Snapshot(params JvmModule[] modules) => new(1, root, JvmBuildSystem.Gradle, At("settings.gradle"), None, modules);

    private JvmSourceRoot Root(string path, JvmSourceKind kind = JvmSourceKind.MainJava) => new(At(path), kind);

    /// <summary>Every case of the plan's list in one build: nested roots of two modules, one root in two sets and in two
    /// compilations, a nested exclusion, include-only patterns, resources in a source folder, a root that is a file or missing,
    /// one given with a trailing separator or <c>..</c>, a folder whose name starts as another's does, a module below another,
    /// a failed module holding a healthy one, a module kept from the last import and one evaluated in part.</summary>
    private WorkspaceSnapshot Layout()
    {
        string slash = Path.DirectorySeparatorChar.ToString();
        JvmModule app = Module("app", "app",
        [
            Set("app", "main", false, [Root("app/src/main/java"), Root("app/src/main/java", JvmSourceKind.MainResources), Root("app/src/main/kotlin", JvmSourceKind.MainKotlin),
                Root("app/src/main/resources", JvmSourceKind.MainResources), Root("app/src/shared/java")], own: "compileJava"),
            Set("app", "java11", false, [Root("app/src/main/java11")], own: "compileJava11Java"),
            Set("app", "gen", false, [Root("app/src/main/java/gen")], own: "compileGenJava"),
            Set("app", "test", true, [new(At("app/src/test/java") + slash, JvmSourceKind.TestJava), Root("app/src/shared/java", JvmSourceKind.TestJava)], own: "compileTestJava"),
            Set("app", "single", false, [Root("app/Single.java")], own: "compileSingleJava"),
            Set("app", "missing", false, [Root("app/src/missing/java")], own: "compileMissingJava"),
            Set("app", "extra", false, [new(Path.Combine(root, "app", "src", "x", "..", "extra", "java"), JvmSourceKind.MainJava)], own: "compileExtraJava"),
            Set("app", "docs", false, [Root("app/src/docs/java")]),
            Set("app", "only", false, [Root("app/src/only/java")], own: "compileOnlyJava"),
        ],
        [
            Compilation("app", "compileJava", false, ["main"], excludes: ["gen/**"]),
            Compilation("app", "compileJava21Java", false, ["main"], includes: ["**/v21/**"]),
            Compilation("app", "compileKotlin", false, ["main"], language: "kotlin"),
            Compilation("app", "compileJava11Java", false, ["java11"]),
            Compilation("app", "compileGenJava", false, ["gen"]),
            Compilation("app", "compileTestJava", true, ["test"]),
            Compilation("app", "compileSingleJava", false, ["single"]),
            Compilation("app", "compileMissingJava", false, ["missing"]),
            Compilation("app", "compileExtraJava", false, ["extra"]),
            Compilation("app", "compileOnlyJava", false, ["only"], includes: ["**/Keep.java"]),
        ]);
        JvmModule top = Module("top", "top", [Set("top", "main", false, [Root("top/src")], own: "compileJava")], [Compilation("top", "compileJava", false, ["main"])]);
        JvmModule sub = Module("sub", "top/src/sub", [Set("sub", "main", false, [Root("top/src/sub/java")], own: "compileJava")], [Compilation("sub", "compileJava", false, ["main"])]);
        JvmModule broken = Module("broken", "broken", [], problem: "its build file is wrong");
        JvmModule ok = Module("ok", "broken/ok", [Set("ok", "main", false, [Root("broken/ok/src/main/java")], own: "compileJava")], [Compilation("ok", "compileJava", false, ["main"])]);
        JvmModule kept = Module("kept", "kept", [Set("kept", "main", false, [Root("kept/src/main/java")], own: "compileJava")], [Compilation("kept", "compileJava", false, ["main"])], problem: "its build file is wrong");
        JvmModule part = Module("part", "part", [Set("part", "main", false, [Root("part/src/main/java")], own: "compileJava")], [Compilation("part", "compileJava", false, ["main"])], problem: "a library does not resolve");
        foreach (string folder in new[] { "app/src/main/java/gen", "app/src/main/java/v21", "app/src/main/java11", "app/src/main/kotlin", "app/src/main/resources", "app/src/shared/java", "app/src/test/java",
            "app/src/extra/java", "app/src/docs/java", "app/src/only/java", "top/src/sub/java", "broken/ok/src/main/java", "broken/other", "kept/src/main/java", "part/src/main/java" })
            Directory.CreateDirectory(At(folder));
        File.WriteAllText(At("app/Single.java"), "class Single { }\n");
        return Snapshot(app, top, sub, broken, ok, kept, part) with { Retained = new HashSet<JvmModuleKey> { kept.Key } };
    }

    /// <summary>The files to ask of: in each folder of the build and beside it, of each kind, at its very root, below it, and in a
    /// folder whose name starts as its does.</summary>
    private static List<string> Probes(WorkspaceSnapshot snapshot, IEnumerable<string>? more = null)
    {
        List<string> folders = [];
        foreach (JvmModule module in snapshot.Modules)
        {
            folders.Add(module.Root);
            foreach (JvmSourceSet set in module.SourceSets)
            {
                folders.AddRange(set.Roots.Select(root => root.Path));
                folders.AddRange(set.Languages.SelectMany(language => language.Folders));
                folders.AddRange(set.Generators.Select(generator => generator.Path));
                folders.AddRange(set.Outputs);
                if (set.Compiler?.GeneratedSources is { } generated) folders.Add(generated);
            }
        }
        List<string> probes = [.. more ?? []];
        foreach (string folder in folders.Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))).Distinct(PathNames.Comparer))
        {
            probes.Add(folder);
            foreach (string file in new[] { "A.java", "A.kt", "a.properties", "p/B.java", "gen/G.java", "v21/V.java", "Keep.java", "x/Keep.java", "sub/java/S.java", "inner/src/I.java" })
                probes.Add(Path.Combine(folder, file));
            probes.Add(folder + "11" + Path.DirectorySeparatorChar + "A.java");
            probes.Add(Path.Combine(Path.GetDirectoryName(folder) ?? folder, "elsewhere", "A.java"));
        }
        return [.. probes.Distinct(StringComparer.Ordinal)];
    }

    // The plain scan the indexes are held to: every module, every set, every folder, by path alone, with the build's rules read off the
    // snapshot's own data: a root feeds the compilations of its language (a generated one any), another language's folder those of its
    // language, the folder processors write to the set's own compilation, a generator's folder none; patterns hold for roots and
    // language folders, matched here by a matcher of the test's own.

    private sealed record Said(IReadOnlyList<string> Members, IReadOnlyList<JvmCompilationKey> Contexts, JvmUncompiled? Uncompiled);

    /// <summary>Whether an Ant pattern takes a path below its root, in forward slashes.</summary>
    private static bool Glob(string path, string pattern)
    {
        pattern = pattern.Replace('\\', '/').TrimStart('/');
        if (pattern.EndsWith('/')) pattern += "**";
        return Segments(path.Split('/'), 0, pattern.Split('/'), 0);

        static bool Segments(string[] names, int at, string[] globs, int on) =>
            on == globs.Length ? at == names.Length
            : globs[on] == "**" ? Enumerable.Range(at, names.Length - at + 1).Any(next => Segments(names, next, globs, on + 1))
            : at < names.Length && Name(names[at], 0, globs[on], 0) && Segments(names, at + 1, globs, on + 1);

        static bool Name(string name, int at, string glob, int on) =>
            on == glob.Length ? at == name.Length
            : glob[on] == '*' ? Enumerable.Range(at, name.Length - at + 1).Any(next => Name(name, next, glob, on + 1))
            : at < name.Length && (glob[on] == '?' || glob[on] == name[at]) && Name(name, at + 1, glob, on + 1);
    }

    private static bool Taken(string relative, JvmCompilation compilation)
    {
        string[] includes = [.. (compilation.Options?.Includes ?? []).Where(pattern => pattern.Trim('/', '\\').Length > 0)];
        string[] excludes = [.. (compilation.Options?.Excludes ?? []).Where(pattern => pattern.Trim('/', '\\').Length > 0)];
        return (includes.Length == 0 || includes.Any(pattern => Glob(relative, pattern))) && !excludes.Any(pattern => Glob(relative, pattern));
    }

    private static Said Naive(WorkspaceSnapshot snapshot, string path)
    {
        string file = Path.GetFullPath(path);
        string? language = Path.GetExtension(file) switch { ".java" => "java", ".kt" => "kotlin", _ => null };
        List<(string Folder, JvmModule Module, JvmSourceSet? Set, JvmFileRole Role, int Depth)> members = [];
        List<(JvmCompilation Compilation, int Depth)> compiling = [];
        bool excluded = false;
        foreach (JvmModule module in snapshot.Modules)
        {
            string moduleRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(module.Root));
            if (module.Failed && PathNames.Within(file, moduleRoot)) members.Add((moduleRoot, module, null, JvmFileRole.FailedModule, moduleRoot.Length));
            foreach (JvmSourceSet set in module.SourceSets)
            {
                // Each folder with its role, the language whose compilations it feeds ("any", "none" or one), and whether patterns hold in it.
                List<(string Folder, JvmFileRole Role, string Feeds, bool Patterned, bool Root)> folders = [];
                foreach (JvmSourceRoot root in set.Roots)
                    folders.Add(root.Kind switch
                    {
                        JvmSourceKind.MainResources or JvmSourceKind.TestResources => (root.Path, JvmFileRole.Resources, "none", true, true),
                        JvmSourceKind.Generated => (root.Path, JvmFileRole.Generated, "any", true, true),
                        JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin => (root.Path, JvmFileRole.Sources, "kotlin", true, true),
                        _ => (root.Path, JvmFileRole.Sources, "java", true, true),
                    });
                foreach (JvmLanguageSources other in set.Languages) folders.AddRange(other.Folders.Select(folder => (folder, JvmFileRole.OtherLanguage, other.Language, true, false)));
                folders.AddRange(set.Generators.Select(generator => (generator.Path, JvmFileRole.Generator, "none", false, false)));
                if (set.Compiler?.GeneratedSources is { } processed) folders.Add((processed, JvmFileRole.Processed, "own", false, false));
                if (set.Compiler?.SourceOutput is { } written) folders.Add((Path.GetFullPath(written, Path.GetFullPath(module.Root)), JvmFileRole.Processed, "own", false, false));
                // A root is had once in each role and language; another folder once, and not where a root is.
                List<(string Folder, string Mark)> taken = [];
                foreach ((string given, JvmFileRole role, string feeds, bool patterned, bool root) in folders)
                {
                    string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(given)), mark = $"{role}/{feeds}";
                    bool had = taken.Any(one => PathNames.Same(one.Folder, folder) && (!root || one.Mark == mark));
                    taken.Add((folder, mark));
                    if (had || !PathNames.Within(file, folder)) continue;
                    members.Add((folder, module, set, role, folder.Length));
                    string relative = PathNames.Same(file, folder) ? Path.GetFileName(file) : PathNames.Slashed(Path.GetRelativePath(folder, file));
                    foreach (JvmCompilation compilation in module.Compilations.Where(one => one.Sets.Contains(set.Key)))
                    {
                        bool feeding = feeds switch { "none" => false, "any" => true, "own" => compilation.Key == set.Compile, _ => compilation.Language == feeds };
                        if (!feeding || compilation.Language != language) continue;
                        if (patterned && !Taken(relative, compilation))
                        {
                            excluded = true;
                            continue;
                        }
                        compiling.Add((compilation, folder.Length));
                    }
                }
            }
        }
        static int Rank(JvmCompilation compilation) => compilation.IsTest ? 2 : compilation.Sets.Any(set => set.Name == "main") ? 0 : 1;
        static int SetRank(JvmSourceSet? set) => set is null ? 3 : set.IsTest ? 2 : set.Name == "main" ? 0 : 1;
        static string Id(JvmModuleKey module, string name) => $"{module.Build.Root}\n{module.Path}\n{name}";
        JvmCompilationKey[] contexts = [.. compiling.GroupBy(one => one.Compilation.Key).Select(group => group.MaxBy(one => one.Depth))
            .OrderByDescending(one => one.Depth).ThenBy(one => Rank(one.Compilation)).ThenBy(one => Id(one.Compilation.Key.Module, one.Compilation.Key.Name), StringComparer.Ordinal)
            .Select(one => one.Compilation.Key)];
        string[] said = [.. members.OrderByDescending(one => one.Depth).ThenBy(one => SetRank(one.Set)).ThenBy(one => one.Set is { } set ? Id(set.Key.Module, set.Key.Name) : "", StringComparer.Ordinal)
            .Select(one => $"{one.Folder} {one.Module.Key.Path} {one.Set?.Key.Name} {one.Role}")];
        bool code = members.Any(one => one.Role is not (JvmFileRole.Resources or JvmFileRole.FailedModule)), resources = members.Any(one => one.Role == JvmFileRole.Resources);
        JvmUncompiled? uncompiled = contexts.Length > 0 || members.Count == 0 ? null : excluded ? JvmUncompiled.Excluded : resources && language is null ? JvmUncompiled.Resource
            : code ? JvmUncompiled.NoCompilation : resources ? JvmUncompiled.Resource : JvmUncompiled.FailedModule;
        return new(said, contexts, uncompiled);
    }

    private static Said Indexed(WorkspaceQueries queries, string path, JvmCompilationKey? active = null)
    {
        JvmFileContexts contexts = queries.ContextsFor(path, active);
        return new([.. contexts.Members.Select(one => $"{Path.TrimEndingDirectorySeparator(one.Folder)} {one.Module.Key.Path} {one.Set?.Key.Name} {one.Role}")],
            [.. contexts.Contexts.Select(context => context.Compilation.Key)], contexts.Uncompiled);
    }

    private static void SameAsNaive(WorkspaceSnapshot snapshot, IEnumerable<string> probes)
    {
        foreach (string probe in probes)
        {
            Said expected = Naive(snapshot, probe), actual = Indexed(snapshot.Queries, probe);
            Assert.True(expected.Members.SequenceEqual(actual.Members), $"{probe}: members\n  expected {string.Join(" | ", expected.Members)}\n  actual   {string.Join(" | ", actual.Members)}");
            Assert.True(expected.Contexts.SequenceEqual(actual.Contexts), $"{probe}: contexts\n  expected {string.Join(" ", expected.Contexts.Select(key => key.Module.Path + key.Name))}\n  actual   {string.Join(" ", actual.Contexts.Select(key => key.Module.Path + key.Name))}");
            Assert.True(expected.Uncompiled == actual.Uncompiled, $"{probe}: uncompiled expected {expected.Uncompiled}, actual {actual.Uncompiled}");
            Assert.Equal(expected.Members.Count > 0, snapshot.Queries.Has(probe));
        }
    }

    private string[] Names(JvmFileContexts contexts) => [.. contexts.Contexts.Select(context => $"{context.Module.Id}.{context.Compilation.Key.Name}")];

    [Fact]
    public void TheIndexAnswersAsAPlainScanOfAHandMadeBuild()
    {
        WorkspaceSnapshot snapshot = Layout();
        SameAsNaive(snapshot, Probes(snapshot));
    }

    /// <summary>What each case comes to, said outright rather than by the scan.</summary>
    [Fact]
    public void EachCaseHasTheContextsTheBuildGivesIt()
    {
        WorkspaceQueries queries = Layout().Queries;
        JvmFileContexts Of(string path) => queries.ContextsFor(At(path));
        // An exclusion of the outer compile leaves the file to the inner folder's.
        Assert.Equal(["app.compileGenJava"], Names(Of("app/src/main/java/gen/G.java")));
        // Two compilations of one set, one taking a part of it.
        Assert.Equal(["app.compileJava", "app.compileJava21Java"], Names(Of("app/src/main/java/v21/V.java")));
        Assert.Equal(["app.compileJava"], Names(Of("app/src/main/java/p/A.java")));
        Assert.Equal(["app.compileKotlin"], Names(Of("app/src/main/kotlin/A.kt")));
        // A folder whose name starts as another's is its own.
        Assert.Equal(["app.compileJava11Java"], Names(Of("app/src/main/java11/A.java")));
        // One folder in two sets: production main first.
        Assert.Equal(["app.compileJava", "app.compileTestJava"], Names(Of("app/src/shared/java/S.java")));
        Assert.Equal(["app.compileTestJava", "app.compileJava"], Names(queries.ContextsFor(At("app/src/shared/java/S.java"), CompilationKey("app", "compileTestJava"))));
        Assert.Equal(["app.compileJava", "app.compileTestJava"], Names(queries.ContextsFor(At("app/src/shared/java/S.java"), CompilationKey("app", "compileGenJava"))));
        // A root that is a file, one missing, one given with a separator after it or through "..".
        Assert.Equal(["app.compileSingleJava"], Names(Of("app/Single.java")));
        Assert.Equal(["app.compileMissingJava"], Names(Of("app/src/missing/java/M.java")));
        Assert.Equal(["app.compileTestJava"], Names(Of("app/src/test/java/T.java")));
        Assert.Equal(["app.compileExtraJava"], Names(Of("app/src/extra/java/E.java")));
        // Roots of two modules, one inside the other: the nearer first, both kept.
        Assert.Equal(["sub.compileJava", "top.compileJava"], Names(Of("top/src/sub/java/S.java")));
        // A healthy module below one that failed.
        JvmFileContexts healthy = Of("broken/ok/src/main/java/A.java");
        Assert.Equal(["ok.compileJava"], Names(healthy));
        Assert.Equal([JvmFileRole.Sources, JvmFileRole.FailedModule], healthy.Members.Select(member => member.Role));
        Assert.Equal(JvmFreshness.Current, healthy.Contexts[0].Freshness);
        Assert.Equal(JvmFreshness.Retained, Assert.Single(Of("kept/src/main/java/A.java").Contexts).Freshness);
        Assert.Equal(JvmFreshness.Failed, Assert.Single(Of("part/src/main/java/A.java").Contexts).Freshness);
        Assert.Equal(new JvmBuildKey(Build.Owner, root), healthy.Contexts[0].Build);
    }

    /// <summary>A file the build has is not always compiled, and what keeps it out is said.</summary>
    [Fact]
    public void MembershipIsToldApartFromCompilation()
    {
        WorkspaceQueries queries = Layout().Queries;
        JvmFileContexts Of(string path) => queries.ContextsFor(At(path));
        (bool, JvmUncompiled?) Said(string path) => (Of(path).IsMember, Of(path).Uncompiled);
        Assert.Equal((true, JvmUncompiled.Excluded), Said("app/src/only/java/Other.java"));
        Assert.Equal((true, null), Said("app/src/only/java/x/Keep.java"));
        Assert.Equal((true, JvmUncompiled.Resource), Said("app/src/main/java/a.properties"));
        Assert.Equal((true, JvmUncompiled.Resource), Said("app/src/main/resources/A.java"));
        Assert.Equal((true, JvmUncompiled.NoCompilation), Said("app/src/docs/java/D.java"));
        Assert.Equal((true, JvmUncompiled.FailedModule), Said("broken/other/A.java"));
        Assert.Equal((false, null), Said("app/src/elsewhere/A.java"));
        Assert.Equal((false, null), Said("outside/A.java"));
        Assert.Empty(Of("broken/other/A.java").Contexts);
    }

    /// <summary>A folder spelled in another case is the folder where its volume ignores case, and finding it asks nothing of the disk.</summary>
    [Fact]
    public void AnotherCaseNamesTheSameFolderWithNothingAskedOfTheDisk()
    {
        WorkspaceQueries queries = Layout().Queries;
        Assert.SkipUnless(PathNames.CaseIgnoredIn(root), "The volume tells case apart.");
        int asked = PathNames.ResolvedOnThisThread;
        Assert.Equal(["app.compileJava"], Names(queries.ContextsFor(Path.Combine(At("app/src/main/java").ToUpperInvariant(), "p", "A.java"))));
        Assert.True(queries.Has(At("app/src/main/java").ToLowerInvariant()));
        Assert.Equal(asked, PathNames.ResolvedOnThisThread);
    }

    /// <summary>The contract for links: a question takes the path as given and asks the disk nothing; only
    /// <see cref="WorkspaceQueries.ContextsThroughLinks"/> makes it canonical, and only where the path as given is in no folder of the
    /// build. So a link inside one module's folder to another module's root is answered as the first module's file, and the second's
    /// compile is not among its contexts. A folder the build names through a link is found by its real path too, as it was made
    /// canonical with the index.</summary>
    [Fact]
    public void ALinkIsFollowedOnlyWhereAskedAndOnlyWhereThePathAsGivenIsNoFolderOfTheBuild()
    {
        WorkspaceSnapshot snapshot = Layout();
        WorkspaceQueries queries = snapshot.Queries;
        string link = At("link"), inside = At("top/src/tojava11");
        try
        {
            Directory.CreateSymbolicLink(link, At("app"));
            Directory.CreateSymbolicLink(inside, At("app/src/main/java11"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system lets no one without the right make a link.");
        }
        string through = Path.Combine(link, "src", "main", "java", "p", "A.java");
        int asked = PathNames.ResolvedOnThisThread;
        Assert.False(queries.ContextsFor(through).IsMember);
        Assert.False(queries.Has(through));
        Assert.Equal(asked, PathNames.ResolvedOnThisThread);
        Assert.Equal(["app.compileJava"], Names(queries.ContextsThroughLinks(through)));
        Assert.Equal(through, queries.ContextsThroughLinks(through).Path);

        // Inside top's folder the path as given answers: top's compile, and not java11's that the link leads to.
        Assert.Equal(["top.compileJava"], Names(queries.ContextsThroughLinks(Path.Combine(inside, "X.java"))));
        Assert.Equal(["app.compileJava11Java"], Names(queries.ContextsFor(At("app/src/main/java11/X.java"))));

        WorkspaceSnapshot linked = Snapshot(Module("linked", "link", [Set("linked", "main", false, [new(Path.Combine(link, "src", "docs", "java"), JvmSourceKind.MainJava)], own: "compileJava")],
            [Compilation("linked", "compileJava", false, ["main"])]));
        WorkspaceQueries answers = linked.Queries;
        asked = PathNames.ResolvedOnThisThread;
        Assert.Equal(["linked.compileJava"], Names(answers.ContextsFor(At("app/src/docs/java/D.java"))));
        Assert.Equal(["linked.compileJava"], Names(answers.ContextsFor(Path.Combine(link, "src", "docs", "java", "D.java"))));
        Assert.Equal(asked, PathNames.ResolvedOnThisThread);
    }

    /// <summary>With the project gone from the disk before the first question, every answer is the plain scan's, a miss's and another
    /// case's too, and no question asks the file system anything: no name resolved, no folder asked whether it tells case apart.</summary>
    [Fact]
    public void QuestionsAskNothingOfTheDiskHitOrMiss()
    {
        WorkspaceSnapshot snapshot = Layout();
        List<string> probes = Probes(snapshot);
        if (PathNames.CaseIgnoredIn(root)) probes.AddRange([.. probes.Select(probe => probe.ToUpperInvariant())]);
        Dictionary<string, Said> expected = probes.Distinct(StringComparer.Ordinal).ToDictionary(probe => probe, probe => Naive(snapshot, probe), StringComparer.Ordinal);
        WorkspaceQueries queries = snapshot.Queries;
        File.Delete(At("app/Single.java"));
        foreach (string folder in Directory.GetDirectories(root)) Directory.Delete(folder, recursive: true);
        int misses = 0;
        foreach ((string probe, Said said) in expected)
        {
            int asked = PathNames.ResolvedOnThisThread;
            Said now = Indexed(queries, probe);
            bool member = queries.Has(probe);
            Assert.True(asked == PathNames.ResolvedOnThisThread, $"{probe}: {PathNames.ResolvedOnThisThread - asked} questions to the file system");
            Assert.True(said.Members.SequenceEqual(now.Members), $"{probe}: members\n  expected {string.Join(" | ", said.Members)}\n  actual   {string.Join(" | ", now.Members)}");
            Assert.Equal(said.Contexts, now.Contexts);
            Assert.Equal(said.Members.Count > 0, member);
            if (!member) misses++;
        }
        Assert.True(misses > 10, $"only {misses} misses were asked");
    }

    /// <summary>On the window's thread a snapshot answers whether it has a file without making its answers or waiting for them, by a
    /// look through its folders that reads no disk; once they are made elsewhere it takes them.</summary>
    [AvaloniaFact]
    public async Task TheWindowsThreadNeverMakesTheAnswersNorWaitsForThem()
    {
        Assert.True(Dispatcher.UIThread.CheckAccess());
        WorkspaceSnapshot snapshot = Layout();
        StrongBox<int> made = new();
        WorkspaceQueries.Counting.Value = made;
        Assert.Null(snapshot.ReadyQueries);
        Assert.True(snapshot.Has(At("app/src/main/java/p/A.java")));
        Assert.True(snapshot.Has(At("broken/other/A.java")));
        Assert.False(snapshot.Has(At("app/src/elsewhere/A.java")));
        Assert.Equal(0, made.Value);
        Assert.Null(snapshot.ReadyQueries);

        WorkspaceQueries? prepared = await snapshot.PrepareQueriesAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(prepared);
        Assert.Same(prepared, snapshot.ReadyQueries);
        Assert.Same(prepared, snapshot.Queries);
        Assert.Equal(1, made.Value);
        Assert.True(snapshot.Has(At("app/src/main/java/p/A.java")));
    }

    /// <summary>Answers that cannot be made are said, crash nothing and are not kept failed: the snapshot answers by its folders, and a
    /// later ask tries again. One stopped is not kept either.</summary>
    [Fact]
    public async Task AFailedOrStoppedMakingIsSaidAndTriedAgain()
    {
        WorkspaceSnapshot good = Layout();
        JvmModule app = good.Modules[0];
        WorkspaceSnapshot broken = good with { Modules = [app with { Compilations = [.. app.Compilations.Select(one => one with { Options = one.Options! with { Includes = [null!] } })] }, .. good.Modules.Skip(1)] };
        StrongBox<int> made = new();
        WorkspaceQueries.Counting.Value = made;
        ConcurrentBag<string> said = [];
        void Heard(string text) => said.Add(text);
        WorkspaceQueries.Failed += Heard;
        try
        {
            Assert.Null(await broken.PrepareQueriesAsync(TestContext.Current.CancellationToken));
            Assert.Null(broken.ReadyQueries);
            Assert.Contains(said, text => text.Contains(nameof(NullReferenceException), StringComparison.Ordinal));
            Assert.True(broken.Has(At("app/src/main/java/p/A.java")));
            Assert.Null(await broken.PrepareQueriesAsync(TestContext.Current.CancellationToken));
            Assert.Equal(2, made.Value);
            Assert.Throws<NullReferenceException>(() => broken.Queries);
        }
        finally
        {
            WorkspaceQueries.Failed -= Heard;
        }

        using CancellationTokenSource stopped = new();
        await stopped.CancelAsync();
        Assert.Null(await good.PrepareQueriesAsync(stopped.Token));
        Assert.Null(good.ReadyQueries);
        Assert.NotNull(await good.PrepareQueriesAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(good.ReadyQueries);
    }

    /// <summary>An importer that answers with a snapshot made by hand.</summary>
    private sealed class Given(WorkspaceSnapshot snapshot) : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) =>
            Task.FromResult(new WorkspaceCandidate(snapshot with { Generation = generation }));

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => string.Empty;
    }

    /// <summary>The session makes a published snapshot's answers on a pool thread and stops them when a newer snapshot comes or the
    /// folder is closed: what was being made of the one before is never published.</summary>
    [Fact]
    public async Task TheSessionStopsTheAnswersOfASnapshotNoLongerWanted()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using ManualResetEventSlim started = new(), release = new();
        WorkspaceQueries.Starting.Value = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromMinutes(1));
        };
        WorkspaceTrust.Trust(root);
        try
        {
            using (WorkspaceImportSession session = new(new Given(Layout())))
            {
                WorkspaceSnapshot first = (await session.OpenAsync(root, cancel))!;
                Assert.True(started.Wait(TimeSpan.FromMinutes(1), cancel));
                WorkspaceSnapshot second = (await session.RefreshAsync(root, cancel))!;
                release.Set();
                WorkspaceQueries? prepared = await session.WhenPreparedAsync();
                Assert.Same(second, prepared!.Snapshot);
                Assert.Same(prepared, second.ReadyQueries);
                Assert.Null(first.ReadyQueries);
            }

            started.Reset();
            release.Reset();
            WorkspaceSnapshot closed;
            Task<WorkspaceQueries?> preparing;
            using (WorkspaceImportSession session = new(new Given(Layout())))
            {
                closed = (await session.OpenAsync(root, cancel))!;
                Assert.True(started.Wait(TimeSpan.FromMinutes(1), cancel));
                preparing = session.WhenPreparedAsync();
            }
            release.Set();
            Assert.Null(await preparing);
            Assert.Null(closed.ReadyQueries);
        }
        finally
        {
            release.Set();
            WorkspaceQueries.Starting.Value = null;
            WorkspaceTrust.TakeBack(root);
        }
    }

    /// <summary>A root feeds only the compilations of its language, and a generator's folder none: a file there is compiled only where a
    /// root of the set holds it, and the root's patterns hold.</summary>
    [Fact]
    public void ARootFeedsItsOwnLanguageAndAGeneratorsFolderFeedsNothing()
    {
        JvmSourceSet main = Set("k", "main", false, [Root("k/src/main/kotlin", JvmSourceKind.MainKotlin), Root("k/src/main/java"), Root("k/target/generated-sources/proto", JvmSourceKind.Generated)],
            own: "compileJava") with { Generators = [new JvmGenerator(At("k/target/generated-sources"), ["protobuf-maven-plugin:compile"])] };
        WorkspaceQueries queries = Snapshot(Module("k", "k", [main],
            [Compilation("k", "compileJava", false, ["main"], excludes: ["**/Skip.java"]), Compilation("k", "compileKotlin", false, ["main"], language: "kotlin")])).Queries;
        JvmFileContexts Of(string path) => queries.ContextsFor(At(path));
        Assert.Equal(["k.compileKotlin"], Names(Of("k/src/main/kotlin/K.kt")));
        Assert.Empty(Of("k/src/main/kotlin/J.java").Contexts);
        Assert.Equal(JvmUncompiled.NoCompilation, Of("k/src/main/kotlin/J.java").Uncompiled);
        Assert.Empty(Of("k/src/main/java/K.kt").Contexts);
        Assert.Equal(["k.compileJava"], Names(Of("k/target/generated-sources/proto/x/Ok.java")));
        // Excluded by the root, and not compiled for being below the generator's folder either.
        Assert.Equal((true, JvmUncompiled.Excluded), (Of("k/target/generated-sources/proto/x/Skip.java").IsMember, Of("k/target/generated-sources/proto/x/Skip.java").Uncompiled));
        JvmFileContexts sample = Of("k/target/generated-sources/samples/S.java");
        Assert.Equal((JvmFileRole.Generator, JvmUncompiled.NoCompilation), (Assert.Single(sample.Members).Role, sample.Uncompiled));
    }

    /// <summary>Every spelling of one output folder, below a link whose last folder is not there, is one output with all its owners:
    /// declared one way and used the other, it is that set's, and used by either spelling it has the same dependents.</summary>
    [Fact]
    public void EverySpellingOfAnOutputIsOneOutput()
    {
        string link = At("out"), real = At("real");
        Directory.CreateDirectory(real);
        try
        {
            Directory.CreateSymbolicLink(link, real);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system lets no one without the right make a link.");
        }
        string viaLink = Path.Combine(link, "classes"), viaReal = Path.Combine(real, "classes");
        WorkspaceSnapshot Owning(string[] a, string[] b, string used) => Snapshot(
            Module("a", "a", [Set("a", "main", false, [Root("a/src")], a)]),
            Module("b", "b", [Set("b", "main", false, [Root("b/src")], b)]),
            Module("c", "c", [Set("c", "main", false, [Root("c/src")], compile: [new JvmClasspathEntry(used, null, null)])]));

        WorkspaceQueries both = Owning([viaLink], [viaReal], viaLink).Queries;
        Assert.Equal([SetKey("a", "main"), SetKey("b", "main")], both.OwnersOf(viaLink));
        Assert.Equal([SetKey("a", "main"), SetKey("b", "main")], both.OwnersOf(viaReal));
        JvmReference ambiguous = both.References(SetKey("c", "main"), "compile")[0];
        Assert.Equal(JvmReferenceKind.Unresolved, ambiguous.Kind);
        Assert.Equal([SetKey("a", "main"), SetKey("b", "main")], ambiguous.Candidates);

        WorkspaceQueries onlyReal = Owning([], [viaReal], viaLink).Queries;
        Assert.Equal(SetKey("b", "main"), onlyReal.References(SetKey("c", "main"), "compile")[0].Set);
        Assert.Equal([SetKey("c", "main")], onlyReal.DependentsOf(viaReal));
        Assert.Equal([SetKey("c", "main")], onlyReal.DependentsOf(viaLink));
        Assert.Equal([SetKey("c", "main")], onlyReal.DependentsOf(SetKey("b", "main")).Select(dependent => dependent.Set));

        WorkspaceQueries linked = Owning([viaLink], [], viaReal).Queries;
        Assert.Equal(SetKey("a", "main"), linked.References(SetKey("c", "main"), "compile")[0].Set);
        Assert.Equal([SetKey("a", "main")], linked.OwnersOf(viaReal));
    }

    /// <summary>Many threads asking a snapshot never asked before get one index, made once.</summary>
    [Fact]
    public void ManyThreadsAskingAFreshSnapshotGetOneIndex()
    {
        WorkspaceSnapshot snapshot = Layout();
        WorkspaceQueries.Counting.Value = new StrongBox<int>();
        ConcurrentBag<WorkspaceQueries> got = [];
        using Barrier together = new(16);
        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
        {
            together.SignalAndWait(TestContext.Current.CancellationToken);
            got.Add(snapshot.Queries);
        });
        Assert.Single(got.Distinct());
        Assert.Equal(1, WorkspaceQueries.Counting.Value!.Value);
    }

    /// <summary>What a reading of the disk adds, and a snapshot kept or changed since, leave the answers already had as they were.</summary>
    [Fact]
    public void APriorViewIsUnchangedByARefreshAndByKeepingWhatFailed()
    {
        WorkspaceSnapshot snapshot = Layout();
        WorkspaceQueries prior = snapshot.Queries;
        string written = At("app/build/generated/sources/found/Found.java");
        Assert.False(prior.ContextsFor(written).IsMember);
        Dictionary<JvmSourceSetKey, string> classes = new() { [SetKey("app", "main")] = At("app/build/kotlin") };
        WorkspaceQueries observing = prior.Observing(new JvmObserved(snapshot, 1)
        {
            Generated = new Dictionary<JvmSourceSetKey, IReadOnlyList<string>> { [SetKey("app", "main")] = [At("app/build/generated/sources/found")] },
            Classes = classes,
        }, TestContext.Current.CancellationToken);
        // What it was given is copied: a change to it changes no answer had.
        classes[SetKey("app", "main")] = At("elsewhere");
        Assert.Equal([At("app/build/kotlin")], observing.Context(CompilationKey("app", "compileJava"))!.Classes);
        Assert.Throws<ArgumentException>(() => prior.Observing(new JvmObserved(snapshot with { }, 1), TestContext.Current.CancellationToken));
        Assert.Equal(["app.compileJava"], Names(observing.ContextsFor(written)));
        Assert.Equal(JvmFileRole.Observed, Assert.Single(observing.ContextsFor(written).Members).Role);
        Assert.False(prior.ContextsFor(written).IsMember);
        Assert.Same(snapshot, observing.Snapshot);
        Assert.Same(prior, snapshot.Queries);

        // A copy is another snapshot, with answers of its own, and still equal to the one it was made of where nothing changed.
        WorkspaceSnapshot copy = snapshot with { };
        Assert.NotSame(prior, copy.Queries);
        Assert.Same(copy, copy.Queries.Snapshot);
        Assert.Equal(snapshot, copy);

        JvmModule app = snapshot.Modules[0];
        WorkspaceSnapshot failed = snapshot with { Generation = 2, Modules = [app with { SourceSets = [], Compilations = [], Problem = "its build file is wrong" }, .. snapshot.Modules.Skip(1)], Retained = new HashSet<JvmModuleKey>() };
        Assert.Equal(JvmUncompiled.FailedModule, failed.Queries.ContextsFor(At("app/src/main/java/p/A.java")).Uncompiled);
        WorkspaceSnapshot kept = failed.KeepingWhatFailed(snapshot);
        Assert.Equal(JvmFreshness.Retained, kept.Queries.ContextsFor(At("app/src/main/java/p/A.java")).Contexts[0].Freshness);
        Assert.Equal(JvmFreshness.Current, prior.ContextsFor(At("app/src/main/java/p/A.java")).Contexts[0].Freshness);
        Assert.Same(prior, snapshot.Queries);
    }

    /// <summary>An entry is the set the build names, else the one set whose declared output it is; one that several sets declare stays
    /// unresolved with them, and a jar no set declares is an archive, a project's own too. Order and duplicates stay, a cycle ends.</summary>
    [Fact]
    public void ReferencesAreTheTargetThenTheOneOwnerOfTheirOutput()
    {
        string Output(string set) => At($"{set.Replace(':', '/')}/classes");
        JvmClasspathEntry To(string path, string? target = null, string? why = null) =>
            new(path, null, target) { Target = target is null ? null : SetKey(target.Split(':')[0], target.Split(':')[1]), Unresolved = why };
        JvmClasspathEntry library = new(At("repository/lib.jar"), "g:lib:1", null);
        JvmClasspathEntry[] uses =
        [
            To(Output("b:testFixtures"), "b:testFixtures"),
            To(Output("a:main")),
            To(At("b/build/libs/b.jar"), "b:main"),
            To(At("b/build/libs/b-tests.jar")),
            To(At("c/target/classes")),
            To(At("x/classes"), "x:main"),
            library,
            library,
            To(Output("b:main"), why: "2 modules are named b"),
        ];
        WorkspaceSnapshot snapshot = Snapshot(
            Module("a", "a", [Set("a", "main", false, [Root("a/src/main/java")], [Output("a:main")], uses, own: "compileJava"),
                Set("a", "test", true, [Root("a/src/test/java", JvmSourceKind.TestJava)], [Output("a:test")], [To(Output("a:main"), "a:main")])], [Compilation("a", "compileJava", false, ["main"])]),
            Module("b", "b", [Set("b", "main", false, [Root("b/src/main/java")], [Output("b:main")]),
                Set("b", "testFixtures", false, [Root("b/src/testFixtures/java")], [Output("b:testFixtures")], [To(Output("a:main"), "a:main")])]),
            Module("c", "c", [Set("c", "main", false, [Root("c/src/main/java")], [At("c/target/classes")]), Set("c", "java9", false, [Root("c/src/main/java9")], [At("c/target/classes")])]));
        WorkspaceQueries queries = snapshot.Queries;
        IReadOnlyList<JvmReference> compile = queries.References(SetKey("a", "main"), "compile");
        Assert.Equal([JvmReferenceKind.Target, JvmReferenceKind.Output, JvmReferenceKind.Target, JvmReferenceKind.Archive, JvmReferenceKind.Unresolved, JvmReferenceKind.Unresolved,
            JvmReferenceKind.Archive, JvmReferenceKind.Archive, JvmReferenceKind.Output], compile.Select(reference => reference.Kind));
        Assert.Equal(uses, compile.Select(reference => reference.Entry));
        Assert.Equal(SetKey("a", "main"), compile[1].Set);
        Assert.True(compile[2].Packaged);
        Assert.False(compile[0].Packaged);
        Assert.Null(compile[3].Set);
        Assert.Equal([SetKey("c", "main"), SetKey("c", "java9")], compile[4].Candidates);
        Assert.Equal("2 source sets declare it their output", compile[4].Unresolved);
        Assert.Equal("the source set main of :x is not in the model", compile[5].Unresolved);
        Assert.Equal(SetKey("b", "main"), compile[8].Set);
        Assert.Equal([SetKey("c", "main"), SetKey("c", "java9")], queries.OwnersOf(At("c/target/classes") + Path.DirectorySeparatorChar));
        Assert.Equal([SetKey("a", "main")], queries.DependentsOf(At("c/target/classes")));
        Assert.Same(compile, queries.Context(CompilationKey("a", "compileJava"))!.Compile);
        Assert.Null(queries.Context(CompilationKey("a", "compileGone")));

        // a:main uses b's test fixtures, which use a:main: each the other's dependent, and neither its own.
        Assert.Equal([new JvmDependent(SetKey("a", "main"), ["compile", "runtime"])], queries.DependentsOf(SetKey("b", "testFixtures")), Equivalent);
        Assert.Equal([SetKey("a", "test"), SetKey("b", "testFixtures")], queries.DependentsOf(SetKey("a", "main")).Select(dependent => dependent.Set));
        Assert.Equal([SetKey("a", "main"), SetKey("a", "test")], queries.DependentsOf(SetKey("b", "testFixtures"), transitive: true).Select(dependent => dependent.Set));
        Assert.Equal([SetKey("a", "main"), SetKey("a", "test"), SetKey("b", "testFixtures")], queries.DependentsOf(SetKey("b", "main"), transitive: true).Select(dependent => dependent.Set));
    }

    private static readonly IEqualityComparer<JvmDependent> Equivalent = EqualityComparer<JvmDependent>.Create((x, y) => x!.Set == y!.Set && x.Scopes.SequenceEqual(y.Scopes), dependent => dependent.Set.GetHashCode());

    public static TheoryData<string> Fixtures => ["gradle", "maven", "gradle-layouts", "maven-layouts", "idea/course", "idea/forms", "idea/library", "idea/multi"];

    /// <summary>Each fixture's import, every file in it and the probes beside them: the index answers as the plain scan, and as the
    /// members it replaced did (<see cref="WorkspaceSnapshot.Has"/>, the generated folders and source folders the Java server is told of).</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task TheIndexAnswersAsAPlainScanOfEveryFixture(string fixture)
    {
        string copy = WorkspaceImportTests.Copy(fixture);
        WorkspaceTrust.Trust(copy);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(copy, 1, TestContext.Current.CancellationToken);
            List<string> probes = Probes(snapshot, Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories));
            SameAsNaive(snapshot, probes);
            foreach (string probe in probes)
            {
                Assert.True(HadIt(snapshot, probe) == snapshot.Has(probe), $"{probe}: Has");
                Assert.True(WasGenerated(snapshot, probe) == snapshot.Queries.InGeneratedFolder(probe), $"{probe}: generated");
                Assert.True(snapshot.Modules.Any(module => module.SourceRoots.Any(root => PathNames.Within(probe, root.Path))) == snapshot.Queries.InSourceFolder(probe), $"{probe}: source folder");
            }
            int unresolved = 0, settled = 0;
            foreach (JvmSourceSet set in snapshot.Modules.SelectMany(module => module.SourceSets))
                foreach (string scope in new[] { "compile", "runtime" })
                    foreach (JvmReference reference in snapshot.Queries.References(set.Key, scope).Where(reference => reference.Entry.Unresolved is not null))
                    {
                        unresolved++;
                        if (reference.Kind == JvmReferenceKind.Output) settled++;
                    }
            TestContext.Current.TestOutputHelper?.WriteLine($"{fixture}: {probes.Count} probes, {unresolved} unresolved entries, {settled} settled by their one owner");
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(copy);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(copy) ?? copy);
            TestFolders.Delete(copy);
        }
    }

    /// <summary><see cref="WorkspaceSnapshot.Has"/> as it was before the index.</summary>
    private static bool HadIt(WorkspaceSnapshot snapshot, string path) => snapshot.Modules.Any(module => module.Failed && PathNames.Within(path, module.Root)
        || module.SourceSets.Any(set => set.Roots.Select(root => root.Path).Concat(set.Languages.SelectMany(language => language.Folders))
            .Concat(set.Generators.Select(generator => generator.Path)).Append(set.Compiler?.GeneratedSources)
            .Append(set.Compiler?.SourceOutput is { } written ? Path.GetFullPath(written, Path.GetFullPath(module.Root)) : null)
            .OfType<string>().Any(folder => PathNames.Within(path, Path.GetFullPath(folder)))));

    /// <summary>What the Java server took for a folder generators write to before the index.</summary>
    private static bool WasGenerated(WorkspaceSnapshot snapshot, string path) => snapshot.Modules.Any(module => module.SourceSets.Any(set =>
        set.Compiler?.GeneratedSources is { } folder && PathNames.Within(path, folder)
        || set.Compiler?.SourceOutput is { } written && PathNames.Within(path, Path.GetFullPath(written, Path.GetFullPath(module.Root)))
        || snapshot.BuildSystem == JvmBuildSystem.Maven && set.Outputs.Count > 0 && Path.GetDirectoryName(Path.GetFullPath(set.Outputs[0])) is { } target
            && PathNames.Within(path, Path.Combine(target, set.IsTest ? "generated-test-sources" : "generated-sources"))));
}
