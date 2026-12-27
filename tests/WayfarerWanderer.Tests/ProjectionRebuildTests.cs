using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>All that the IDE makes of a model can be made again of what is kept of it: the saved model read back, the same disk, the machine's JDKs and the classes that
/// a build made of other languages. The answers of the live session are kept as text, its cache is written and read by the product's own code, and before anything is made again the live model, its answers and
/// what was imported are shown to be gone from memory: no static, cache or older projection had them to give.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ProjectionRebuildTests : IAsyncLifetime
{
    private const string Contexts = "contexts", Queries = "queries", Owners = "file owners", Java = "java", Kotlin = "kotlin", Structure = "structure", Commands = "commands";

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Lines = new() { WriteIndented = true };

    /// <summary>The machine's JDKs, given to both sides.</summary>
    private readonly JdkEnvironment jdks = JdkEnvironment.Current;
    private readonly string state = TestFolders.Create("wayfarer-rebuild-state-");
    private string root = "";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Cache => Path.Combine(state, WorkspaceModelCache.FileName);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (root.Length > 0)
        {
            await WorkspaceImportTests.EndAllHostsAsync();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
        TestFolders.Delete(state);
    }

    /// <summary>Each fixture, with what a library changed in the kept file makes another: every answer that a classpath is in, and never whose a file is.
    /// Nothing where its main sets have no library; null where that goes by whether the machine has its Java 8.</summary>
    [Theory]
    [InlineData("gradle", "contexts, queries, java, kotlin, structure, commands")]
    [InlineData("gradle-layouts", null)]
    [InlineData("maven", "contexts, queries, java, kotlin, structure, commands")]
    [InlineData("maven-layouts", "contexts, queries, java, structure, commands")]
    [InlineData("idea/course", "")]
    [InlineData("idea/multi", "")]
    [InlineData("idea/library", "contexts, queries, java, structure, commands")]
    [InlineData("idea/forms", "")]
    // The set that has it, consumer's, is Kotlin alone: the Java server has no project of it.
    [InlineData("kotlin-multiplatform", "contexts, queries, kotlin, structure, commands")]
    // Skipped without an Android SDK. Its sets are variants', and none is a main set.
    [InlineData("kotlin-android", "")]
    public async Task EveryAnswerIsMadeAgainOfTheSavedModel(string fixture, string? concerned)
    {
        Open(fixture == "kotlin-android" ? KotlinVariantImportTests.Copy(fixture) : WorkspaceImportTests.Copy(fixture));
        string[] files = Files();
        Live live = await ImportedAsync(files, (now, read) =>
        {
            Assert.Equal(now.Modules.All(module => module.Problem is null), read.Current);
            Assert.Equal((0, false), (read.Snapshot.Generation, read.Snapshot.IsPartlyOld));
            None(now, read.Snapshot);
        });
        await GoneAsync(live);

        WorkspaceSnapshot again = Read().Snapshot;
        IReadOnlyDictionary<string, IReadOnlyList<string>> made = await AnswersAsync(again, files);
        Same(live.Answers, made);
        Assert.All(new[] { Contexts, Queries, Owners, Structure, Commands }, what => Assert.NotEmpty(made[what]));
        // The Java server has no project of a variant's Kotlin.
        Assert.Equal(fixture == "kotlin-android", made[Java].Count == 0);
        Assert.Equal(fixture is "gradle" or "maven" or "kotlin-multiplatform" or "kotlin-android", made[Kotlin].Any(line => line.Contains("\"SourceRoots\": [", StringComparison.Ordinal)));

        bool compiles = fixture is "gradle" or "maven" or "kotlin-multiplatform";
        Assert.Equal(compiles, Bridged(again).Count > 0);
        // consumer's Kotlin has no Java project beside it.
        if (compiles && fixture != "kotlin-multiplatform") ClassesAreOfTheirSet(again);

        string? changed = ChangeALibrary(Cache);
        WorkspaceSnapshot other = Read().Snapshot;
        Assert.Equal(changed is null, WorkspaceChanges.Between(again, other).IsNone);
        if (concerned is not null) Assert.Equal(concerned.Length == 0, changed is null);
        if (concerned is not null) Assert.Equal(concerned, string.Join(", ", Differing(live.Answers, await AnswersAsync(other, files))));
        Assert.Same(jdks, JdkEnvironment.Current);
    }

    /// <summary>A module whose script is wrong as the folder is opened again is the last import's, and is so again from what is kept.</summary>
    [Fact]
    public async Task AModuleKeptOfAnEarlierImportIsMadeAgainToo()
    {
        // With the JDK it asks for, so that nothing but the script is wrong.
        Open(GradleLayouts.CopyForAJdkThatIsHere().Root);
        await ImportOnceAsync();
        File.AppendAllText(Path.Combine(root, "app", "build.gradle.kts"), "\nthis is no Kotlin\n");
        string[] files = Files();
        Live live = await ImportedAsync(files, (now, read) =>
        {
            JvmModule app = Assert.Single(now.Modules, module => module.Name == "app");
            Assert.Equal([app.Key], now.Retained);
            Assert.NotNull(app.Problem);
            Assert.NotEmpty(app.SourceSets);
            Assert.Equal([app.Key], read.Snapshot.Retained);
            Assert.True(now.IsPartlyOld && read.Snapshot.IsPartlyOld);
            Assert.False(read.Current);
            None(now, read.Snapshot);
        });
        await GoneAsync(live);
        IReadOnlyDictionary<string, IReadOnlyList<string>> made = await AnswersAsync(Read().Snapshot, files);
        Same(live.Answers, made);
        Assert.Contains(made[Queries], line => line.Contains(":app", StringComparison.Ordinal) && line.Contains($" {JvmFreshness.Retained} of [", StringComparison.Ordinal));
        Assert.Contains(made[Queries], line => line.Contains(":core", StringComparison.Ordinal) && line.Contains($" {JvmFreshness.Current} of [", StringComparison.Ordinal));
    }

    /// <summary>A folder that two sets compile into is on a third's classpath: which of the two it is stays unknown, and the two it may be are named again.</summary>
    [Fact]
    public async Task AnEntryOfTwoSetsHasBothForCandidatesAgain()
    {
        Open(TestFolders.Create("wayfarer-rebuild-"));
        LinkedBuildTests.Gradle(root, "rootProject.name = 'shared'\ninclude 'a', 'b', 'c'\n");
        foreach (string module in new[] { "a", "b", "c" })
        {
            LinkedBuildTests.Write(root, module + "/build.gradle", "plugins { id 'java-library' }\n" + (module == "c" ? "dependencies { implementation files(\"$rootDir/classes\") }\n"
                : "sourceSets.main.java.destinationDirectory = rootProject.file('classes')\n"));
            LinkedBuildTests.Write(root, $"{module}/src/main/java/example/{module.ToUpperInvariant()}.java", $"package example;\n\npublic class {module.ToUpperInvariant()} {{ }}\n");
        }
        string[] files = Files();
        Live live = await ImportedAsync(files, (now, read) => None(now, read.Snapshot));
        await GoneAsync(live);
        WorkspaceSnapshot again = Read().Snapshot;
        IReadOnlyDictionary<string, IReadOnlyList<string>> made = await AnswersAsync(again, files);
        Same(live.Answers, made);
        JvmSourceSetKey Main(string module) => Assert.Single(again.Modules, one => one.Name == module).SourceSet("main")!.Key;
        JvmReference shared = Assert.Single(again.Queries.References(Main("c"), "compile"));
        Assert.Equal((JvmReferenceKind.Unresolved, null), (shared.Kind, shared.Set));
        Assert.Equal([Main("a"), Main("b")], shared.Candidates);
        Assert.Contains(made[Queries], line => line.EndsWith(Reference(shared), StringComparison.Ordinal));
        Assert.Contains(Main("c"), again.Queries.DependentsOf(Path.Combine(root, "classes")));
    }

    /// <summary>A compiler's argument that may be a secret is not kept, and that is all that the model read back lacks.</summary>
    [Fact]
    public async Task AWithheldArgumentIsTheOnlyDifference()
    {
        const string Secret = "-Adb.password=hunter2";
        Open(TestFolders.Create("wayfarer-rebuild-"));
        LinkedBuildTests.Gradle(root, "rootProject.name = 'secret'\n", $"plugins {{ id 'application' }}\napplication {{ mainClass = 'example.Main' }}\ncompileJava.options.compilerArgs += ['-Averbose=true', '{Secret}']\n");
        LinkedBuildTests.Write(root, "src/main/java/example/Main.java", "package example;\n\npublic class Main { public static void main(String[] args) { } }\n");
        string[] files = Files();
        Live live = await ImportedAsync(files, (now, read) =>
        {
            Assert.False(read.Current);
            Assert.False(WorkspaceChanges.Between(now, read.Snapshot).IsNone);
            Assert.Contains(now.Modules.SelectMany(module => module.Compilations), one => one.Options?.Arguments?.Contains(Secret) == true);
            None(Without(now, Secret), read.Snapshot);
        });
        Assert.DoesNotContain("hunter2", File.ReadAllText(Cache), StringComparison.Ordinal);
        await GoneAsync(live);
        IReadOnlyDictionary<string, IReadOnlyList<string>> made = await AnswersAsync(Read().Snapshot, files);
        Assert.Equal([Contexts], Differing(live.Answers, made));
        string[] gone = [.. live.Answers[Contexts].Except(made[Contexts])];
        Assert.NotEmpty(gone);
        Assert.All(gone.Concat(made[Contexts].Except(live.Answers[Contexts])), line => Assert.Matches(" (argument|processor option)", line));
    }

    /// <summary>A build linked in the folder: each owner's answers, and what both servers are given of the two, are made again of the two files kept, with no import.</summary>
    [Fact]
    public async Task EachOwnerIsMadeAgainOfItsOwnFile()
    {
        Open(WorkspaceImportTests.Copy("gradle"));
        string server = Path.Combine(root, "server"), copy = WorkspaceImportTests.Copy("maven");
        foreach (string file in Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories))
            LinkedBuildTests.Write(server, Path.GetRelativePath(copy, file), "");
        foreach (string file in Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(server, Path.GetRelativePath(copy, file)), overwrite: true);
        TestFolders.Delete(copy);
        string[] files = Files();
        LinkedLive live = await LinkedAsync(files);
        await GoneAsync(live.Held);

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> made = await ReopenedAsync(files);
        Assert.Equal(["", "both", "server"], made.Keys.Order(StringComparer.Ordinal));
        foreach (string owner in live.Answers.Keys) Same(live.Answers[owner], made[owner]);

        // A library changed in the link's file is the link's alone, and what the servers have of the two.
        string kept = Assert.Single(Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*"));
        Assert.NotNull(ChangeALibrary(kept));
        made = await ReopenedAsync(files);
        Assert.Empty(Differing(live.Answers[""], made[""]));
        Assert.Equal([Contexts, Queries, Java, Kotlin, Structure, Commands], Differing(live.Answers["server"], made["server"]));
        Assert.Equal([Java, Kotlin], Differing(live.Answers["both"], made["both"]));
    }

    /// <summary>Modules kept because their scripts are wrong, while in the same import an included build of some name came to be in another folder: one that has nothing to do with
    /// that build is in the saved model as the session has it. One that uses the build is not, as its name is another folder's now, and neither is one that uses that one.</summary>
    [Fact]
    public async Task AModuleKeptWhileAnotherBuildMovesIsSaved()
    {
        Open(TestFolders.Create("wayfarer-rebuild-"));
        string Settings(string at) => $"rootProject.name = 'whole'\ninclude 'app', 'core', 'web', 'top'\nincludeBuild '{at}/tools'\n";
        LinkedBuildTests.Gradle(root, Settings("one"));
        foreach ((string module, string uses) in new[] { ("app", "project(':core')"), ("core", ""), ("web", "'example:tools:1'"), ("top", "project(':web')"), ("one/tools", ""), ("two/tools", "") })
        {
            LinkedBuildTests.Write(root, module + "/build.gradle", $"plugins {{ id 'java-library' }}\ngroup = 'example'\nversion = '1'\n{(uses.Length > 0 ? $"dependencies {{ implementation {uses} }}\n" : "")}");
            LinkedBuildTests.Write(root, module + "/src/main/java/example/Main.java", "package example;\n\npublic class Main { }\n");
        }
        foreach (string at in new[] { "one", "two" }) LinkedBuildTests.Write(root, at + "/tools/settings.gradle", "rootProject.name = 'tools'\n");
        string file = Path.Combine(root, "app", "src", "main", "java", "example", "Main.java");
        static JvmModule Named(WorkspaceSnapshot of, string name) => Assert.Single(of.Modules, module => module.Name == name);
        static string[] Kept(WorkspaceSnapshot of) => [.. of.Modules.Where(module => of.Retained.Contains(module.Key)).Select(module => module.Name).Order(StringComparer.Ordinal)];
        string[] Of(WorkspaceSnapshot of, string module) => [.. EffectiveContexts.Of(of).Where(line => line.StartsWith(module, StringComparison.Ordinal))];
        await ImportOnceAsync();
        foreach (string module in new[] { "app", "web", "top" }) File.AppendAllText(Path.Combine(root, module, "build.gradle"), "this is no Groovy (\n");
        await ImportedAsync([], (now, read) =>
        {
            // While nothing moved all of them are kept, and web is of the tools it was made with.
            Assert.Equal(["app", "top", "web"], Kept(now));
            Assert.Equal(["app", "top", "web"], Kept(read.Snapshot));
            Assert.Contains(Named(read.Snapshot, "web").SourceSet("main")!.CompileClasspath, entry => entry.Target is { } used && PathNames.Same(used.Module.Build.Root, Path.Combine(root, "one", "tools")));
        });

        File.WriteAllText(Path.Combine(root, "settings.gradle"), Settings("two"));
        await ImportedAsync([], (now, read) =>
        {
            Assert.Contains(now.Builds, build => PathNames.Same(build.Key.Root, Path.Combine(root, "two", "tools")));
            Assert.Equal(["app", "top", "web"], Kept(now));
            Assert.Equal(["app"], Kept(read.Snapshot));
            Assert.All(new[] { "top", "web" }, module => Assert.True(Named(read.Snapshot, module).Failed));
            Assert.NotEmpty(Named(read.Snapshot, "app").SourceSets);
            Assert.NotEmpty(Of(now, "app"));
            Assert.Equal(Of(now, "app"), Of(read.Snapshot, "app"));
            Assert.Equal(new JvmSourceSetKey(Named(read.Snapshot, "core").Key, "main"), Assert.Single(Named(read.Snapshot, "app").SourceSet("main")!.CompileClasspath).Target);
            Assert.Equal("app", JvmFileOwners.Of(read.Snapshot, file).First!.Module.Name);
            Assert.Contains(JdtWorkspaceModels.Projects(read.Snapshot), project => project.Set == "app:main");
            // No answer of the old folder is given for the new one.
            Assert.DoesNotContain(read.Snapshot.Modules.SelectMany(module => module.SourceSets).SelectMany(set => set.CompileClasspath), entry => PathNames.IsUnder(entry.Path, Path.Combine(root, "one")));
            Assert.False(read.Current);
        });
    }

    // ---- the two sides

    /// <summary>What a live model answered, as text, and what it was, held by nothing here.</summary>
    private sealed record Live(IReadOnlyDictionary<string, IReadOnlyList<string>> Answers, WeakReference[] Held);

    private sealed record LinkedLive(IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Answers, WeakReference[] Held);

    private void Open(string folder)
    {
        root = folder;
        // As a project that is opened has them: a file written as its import begins leaves the model in doubt, and so not current.
        DateTime before = DateTime.UtcNow.AddHours(-1);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, before);
        foreach (string at in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Append(root)) Directory.SetLastWriteTimeUtc(at, before);
        WorkspaceTrust.Trust(root);
    }

    /// <summary>The project's files before any answer: what an answer's making writes is asked of on neither side.</summary>
    private string[] Files() => [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(file => !PathNames.Slashed(Path.GetRelativePath(root, file)).Split('/').Any(part => part is ".gradle" or ".kotlin" or "build")).Order(StringComparer.Ordinal)];

    private CachedWorkspaceModel Read()
    {
        ProjectHostImporter importer = new();
        return WorkspaceModelCache.Read(Cache, root, system => importer.SettingsOf(root, system))!;
    }

    private async Task ImportOnceAsync()
    {
        try
        {
            using WorkspaceImportSession session = new(new ProjectHostImporter(), Cache);
            await session.OpenAsync(root, Cancel);
            await session.WhenWrittenAsync();
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
        }
    }

    /// <summary>Opens the folder in a session of its own, which writes its cache, and asks the live model everything. A method of its own, so that no local of the test keeps the model.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<Live> ImportedAsync(string[] files, Action<WorkspaceSnapshot, CachedWorkspaceModel> check)
    {
        try
        {
            using WorkspaceImportSession session = new(new ProjectHostImporter(), Cache);
            await session.OpenAsync(root, Cancel);
            await session.WhenWrittenAsync();
            WorkspaceSnapshot now = session.State.Current!;
            check(now, Read());
            WeakReference[] held = [new(now), new(now.Queries), new(now.Modules[0])];
            await CompiledAsync(now);
            // While the session has the model a collection leaves it: what is seen gone later was let go.
            GC.Collect();
            Assert.All(held, one => Assert.True(one.IsAlive));
            return new(files.Length == 0 ? new Dictionary<string, IReadOnlyList<string>>() : await AnswersAsync(now, files), held);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
        }
    }

    private LinkedImports Imports(Func<IWorkspaceImporter> importers) => new(root, importers, Cache, TimeSpan.FromMilliseconds(100));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<LinkedLive> LinkedAsync(string[] files)
    {
        await using LinkedImports imports = Imports(() => new ProjectHostImporter());
        await imports.OpenAsync(Cancel);
        Assert.Null((await imports.LinkAsync(Path.Combine(root, "server"), null, Cancel)).Refusal?.Reason);
        await StandsAsync(imports);
        await imports.WhenWrittenAsync();
        WorkspaceHold hold = imports.Hold()!;
        foreach (var owner in hold.Owners) await CompiledAsync(owner.Snapshot);
        return new(await AnswersAsync(hold, files), [.. hold.Owners.SelectMany(owner => new WeakReference[] { new(owner.Snapshot), new(owner.Snapshot.Queries) })]);
    }

    /// <summary>The answers of the folder opened again by what is kept alone: an import would fail, and is counted.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>> ReopenedAsync(string[] files)
    {
        NoImport none = new();
        await using LinkedImports imports = Imports(() => none);
        await imports.OpenAsync(Cancel);
        await StandsAsync(imports);
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> made = await AnswersAsync(imports.Hold()!, files);
        Assert.Equal(0, none.Asked);
        return made;
    }

    private static Task StandsAsync(LinkedImports imports) => Wait.UntilAsync(() => imports.View.Slices is { Count: 2 } slices && slices.All(slice => slice.Health.State == SliceState.Current),
        "both builds to be current", () => string.Join('\n', imports.View.Slices.Select(slice => slice.Health)), Long);

    private sealed class NoImport : IWorkspaceImporter
    {
        private readonly ProjectHostImporter real = new();
        private int asked;

        public int Asked => Volatile.Read(ref asked);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref asked);
            throw new InvalidOperationException("Nothing is imported here.");
        }

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => real.SettingsOf(workspaceRoot, system);
    }

    private Task GoneAsync(Live live) => GoneAsync(live.Held);

    /// <summary>Until nothing in this process has the live model: what is made after that is made of something else.</summary>
    private async Task GoneAsync(WeakReference[] held)
    {
        Assert.NotEmpty(held);
        await WorkspaceImportTests.EndAllHostsAsync();
        await Wait.UntilAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return held.All(one => !one.IsAlive);
        }, "the live model to be gone", () => string.Join(", ", held.Select(one => one.IsAlive ? one.Target?.GetType().Name : "gone")), TimeSpan.FromSeconds(30));
    }

    // ---- the answers

    private async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>> AnswersAsync(WorkspaceHold hold, string[] files)
    {
        Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> all = [];
        foreach (var owner in hold.Owners) all[owner.Name.Folder ?? ""] = await AnswersAsync(owner.Snapshot, files);
        all["both"] = new Dictionary<string, IReadOnlyList<string>>
        {
            [Java] = JavaOf(root, [.. hold.Owners.Select(owner => (owner.Snapshot, owner.Name))]),
            [Kotlin] = KotlinOf(KotlinWorkspaceModels.Of([.. hold.Owners.Select(owner => new KotlinOwner(owner.Snapshot.Queries, owner.Name))], root, cancel: Cancel)),
        };
        return all;
    }

    /// <summary>All that is made of a model, of its own new answers and nothing made before.</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> AnswersAsync(WorkspaceSnapshot snapshot, string[] files) => new Dictionary<string, IReadOnlyList<string>>
    {
        [Contexts] = EffectiveContexts.Of(snapshot),
        [Queries] = QueriesOf(snapshot, [.. files.Concat(Asked(snapshot))]),
        [Owners] = [.. files.Concat(Asked(snapshot)).Select(file => OwnersOf(snapshot, file))],
        [Java] = JavaOf(snapshot.Root, [(snapshot, OwnerName.Alone)]),
        [Kotlin] = KotlinOf(KotlinWorkspaceModels.Of(snapshot.Queries, cancel: Cancel)),
        [Structure] = StructureOf(snapshot),
        // Last, as what it asks may write to a folder of the state.
        [Commands] = await LaunchCommandParityTests.LinesOfAsync(snapshot, jdks),
    };

    /// <summary>A source in each folder the model names, there or not.</summary>
    private static IEnumerable<string> Asked(WorkspaceSnapshot snapshot) => snapshot.Modules.SelectMany(module => module.SourceSets.Concat(module.Platforms?.SourceSets ?? [])
            .SelectMany(set => set.Roots.Select(at => at.Path).Concat(set.Outputs).Concat(set.Generators.Select(at => at.Path))).Append(module.Root))
        .SelectMany(folder => new[] { "demo/Asked.java", "demo/Asked.kt" }.Select(name => Path.GetFullPath(Path.Combine(folder, name)))).Distinct(PathNames.Comparer);

    private static string OwnersOf(WorkspaceSnapshot snapshot, string file)
    {
        JvmFileOwners of = JvmFileOwners.Of(snapshot, file);
        (JvmTarget? target, string? whyNot) = JvmTarget.ForFile(snapshot, file);
        return $"{file}: of {of.Module?.Id ?? "-"} [{string.Join(", ", of.All.Select(one => $"{one.Module.Id} {one.Set.Key}"))}] left out {of.IsLeftOut} compiled by "
            + $"[{string.Join(", ", snapshot.Queries.ContextsFor(file).Contexts.Select(context => context.Compilation.Key))}] runs {target?.Selector ?? "-"} {target?.SetName ?? "-"} {whyNot}";
    }

    /// <summary>What the workspace's own answers say: of every compilation what it compiles and runs with, in order and what each entry is, and how fresh it is; of every set its classpaths and who uses it,
    /// at once and by others; of every output whose it is and who names it; and of every file what it is a member of and the compilations it is in, each with all of that.</summary>
    private static List<string> QueriesOf(WorkspaceSnapshot snapshot, string[] files)
    {
        WorkspaceQueries queries = snapshot.Queries;
        List<string> lines = [];
        static IEnumerable<string> References(string of, IReadOnlyList<JvmReference> all) => all.Select((one, at) => $"{of}[{at}] of {all.Count}: {Reference(one)}");
        static string Sets(IEnumerable<JvmSourceSetKey> sets) => $"[{string.Join(", ", sets)}]";
        static string[] Told(JvmContext context) =>
        [
            $"{context.Compilation.Key}: {context.Freshness} of {Sets(context.Sets.Select(set => set.Key))} classes [{string.Join(", ", context.Classes)}] in {context.Module.Id}",
            .. References($"{context.Compilation.Key} compile", context.Compile), .. References($"{context.Compilation.Key} runtime", context.Runtime),
        ];
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmCompilation compilation in module.Compilations.Concat(module.Platforms?.Compilations ?? []))
                lines.AddRange(queries.Context(compilation.Key) is { } context ? Told(context) : [$"{compilation.Key}: none"]);
            foreach (JvmSourceSet set in module.SourceSets.Concat(module.Platforms?.SourceSets ?? []))
            {
                foreach (string scope in new[] { "compile", "runtime" }) lines.AddRange(References($"{set.Key} {scope}", queries.References(set.Key, scope)));
                foreach (bool transitive in new[] { false, true })
                    lines.Add($"{set.Key} used{(transitive ? " in the end" : "")} by [{string.Join(", ", queries.DependentsOf(set.Key, transitive).Select(one => $"{one.Set} {string.Join('+', one.Scopes)}"))}]");
                foreach (string output in set.Outputs) lines.Add($"{output} of {Sets(queries.OwnersOf(output))} named by {Sets(queries.DependentsOf(output))}");
            }
        }
        foreach (string file in files)
        {
            JvmFileContexts of = queries.ContextsFor(file);
            lines.Add($"{file}: {of.Uncompiled?.ToString() ?? "compiled"} member of [{string.Join(", ", of.Members.Select(one => $"{one.Module.Key} {one.Set?.Key.ToString() ?? "-"} {one.Folder} {one.Role}"))}]");
            // The lines of each are long, and are those of the compilation: told by a hash.
            lines.AddRange(of.Contexts.Select(context => $"{file} in {context.Compilation.Key} {context.Freshness} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Told(context)))))}"));
        }
        return lines;
    }

    private static string Reference(JvmReference one) =>
        $"{one.Entry.Path} {one.Entry.Coordinates ?? "-"} is {one.Kind} {one.Set?.ToString() ?? "-"} packaged {one.Packaged} candidates [{string.Join(", ", one.Candidates)}] {one.Unresolved ?? "-"}";

    // ---- other languages' classes

    /// <summary>Has the project's own build compile its other languages, as the class bridge asks it to.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task CompiledAsync(WorkspaceSnapshot snapshot)
    {
        if (!LanguageClassBridge.Applies(snapshot) || LanguageClassBridge.CompileRequest(snapshot, LanguageClassBridge.Parts(snapshot)) is not { } request) return;
        ProcessResult built = await new JvmBuild().RunAsync(snapshot, request, cancellationToken: Cancel);
        Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, built.Output.TakeLast(20).Select(line => line.Line)));
    }

    /// <summary>The folders the class bridge gives for a model, read now of what the build wrote: one for each set in whose own outputs there are classes of another language, with those, and none for the rest.
    /// A folder is named by what is in it, so classes given to another set, or others, are another line.</summary>
    private Dictionary<JvmSourceSetKey, string> Bridged(WorkspaceSnapshot snapshot)
    {
        Dictionary<JvmSourceSetKey, string> given = [];
        if (!LanguageClassBridge.Applies(snapshot)) return given;
        foreach (LanguageClassBridge.Part part in LanguageClassBridge.Parts(snapshot))
        {
            SortedDictionary<string, byte[]> classes = new(StringComparer.Ordinal);
            foreach (string output in part.Set.Outputs.Where(Directory.Exists))
                foreach (string file in Directory.EnumerateFiles(output, "*.class", SearchOption.AllDirectories))
                    if (File.ReadAllBytes(file) is var read && LanguageClassBridge.IsOther(read)) classes[Path.GetRelativePath(output, file)] = read;
            if (classes.Count == 0) continue;
            string print = string.Join('\n', classes.Select(one => one.Key + " " + Convert.ToHexString(SHA256.HashData(one.Value))));
            string folder = Path.Combine(state, "classes", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(print)))[..16]);
            foreach ((string name, byte[] bytes) in classes)
            {
                string to = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (!File.Exists(to)) File.WriteAllBytes(to, bytes);
            }
            given[part.Set.Key] = folder;
        }
        return given;
    }

    /// <summary>Java's projects with the classes that are there, and once more with those of the first set that has any missing, as before its build.</summary>
    private IReadOnlyList<string> JavaOf(string of, (WorkspaceSnapshot Snapshot, OwnerName Name)[] owners)
    {
        List<string> lines = [.. ProjectsOf(of, owners, Bridged)];
        if (owners.SelectMany(owner => Bridged(owner.Snapshot).Keys.Select(key => owner.Snapshot.Queries.Set(key)!.Value.Set)).FirstOrDefault() is not { } first) return lines;
        string[] outputs = [.. first.Outputs.Where(Directory.Exists)];
        foreach (string output in outputs) Directory.Move(output, output + ".aside");
        try
        {
            lines.Add("without the classes of " + first.Key);
            lines.AddRange(ProjectsOf(of, owners, snapshot =>
            {
                Dictionary<JvmSourceSetKey, string> left = Bridged(snapshot);
                Assert.DoesNotContain(first.Key, left.Keys);
                return left;
            }));
        }
        finally
        {
            foreach (string output in outputs) Directory.Move(output + ".aside", output);
        }
        return lines;
    }

    private static IReadOnlyList<string> ProjectsOf(string of, (WorkspaceSnapshot Snapshot, OwnerName Name)[] owners, Func<WorkspaceSnapshot, Dictionary<JvmSourceSetKey, string>> given)
    {
        JdtProjection made = JdtWorkspaceModels.Of([.. owners.Select(owner =>
            new JdtOwner(owner.Snapshot.Queries.Observing(JvmObserved.Read(owner.Snapshot, classes: given(owner.Snapshot), cancel: Cancel), Cancel), owner.Name))]);
        return [.. EffectiveContexts.Of(of, made.Projects), .. made.Notes, .. made.Modules.OrderBy(one => one.Key, StringComparer.Ordinal).Select(one => $"{one.Key} is {one.Value}")];
    }

    /// <summary>The control of the classes: Java's projects have them, are others without them, and others again where they are given to a set of another module.</summary>
    private void ClassesAreOfTheirSet(WorkspaceSnapshot snapshot)
    {
        IReadOnlyList<string> With(Dictionary<JvmSourceSetKey, string> classes) => ProjectsOf(snapshot.Root, [(snapshot, OwnerName.Alone)], _ => classes);
        Dictionary<JvmSourceSetKey, string> given = Bridged(snapshot);
        (JvmSourceSetKey owner, string folder) = given.First();
        IReadOnlyList<string> right = With(given), without = With([]);
        Assert.Contains(right, line => line.Contains(Path.GetFileName(folder), StringComparison.Ordinal));
        Assert.DoesNotContain(without, line => line.Contains(Path.GetFileName(folder), StringComparison.Ordinal));
        JvmSourceSetKey wrong = snapshot.Modules.SelectMany(module => module.SourceSets).First(set => set.Key.Module != owner.Module && !given.ContainsKey(set.Key) && set.Roots.Any(at => at.Kind == JvmSourceKind.MainJava && Directory.Exists(at.Path))).Key;
        Assert.NotNull(EffectiveContexts.FirstDivergence(right, With(new() { [wrong] = folder })));
        Assert.NotNull(EffectiveContexts.FirstDivergence(right, without));
    }

    /// <summary>What the Kotlin server's file has, with the compiler's settings that it has in another form, and what is said to be lacking or awaited.</summary>
    private static IReadOnlyList<string> KotlinOf(KotlinProjection made) => Json(new { made.Workspace, Compilers = made.Workspace?.KotlinSettings.Select(one => one.Compiler), made.Gaps, made.Awaited });

    private IReadOnlyList<string> StructureOf(WorkspaceSnapshot snapshot) => Json(new
    {
        Jdk = JvmProjectStructure.ProjectJdkName(snapshot.Root, snapshot, jdks),
        Level = JvmProjectStructure.LanguageLevel(snapshot.Root, snapshot),
        Mixed = JvmProjectStructure.MixedLevels(snapshot),
        Output = JvmProjectStructure.OutputRoot(snapshot.Root, snapshot),
        Problems = JvmProjectStructure.Problems(snapshot, jdks).Select(JvmProjectStructure.Describe),
        Modules = snapshot.Modules.Select(module => new
        {
            module.Id, module.Name, module.Root,
            Level = JvmProjectStructure.LevelWords(module), Origin = JvmProjectStructure.LevelOrigin(module), Dependencies = JvmProjectStructure.Dependencies(module),
            Problems = JvmProjectStructure.ModuleProblems(module, snapshot).Select(JvmProjectStructure.Describe),
        }),
    });

    private static string[] Json(object made) => JsonSerializer.Serialize(made, Lines).ReplaceLineEndings("\n").Split('\n');

    // ---- comparing

    private static void None(WorkspaceSnapshot live, WorkspaceSnapshot read)
    {
        WorkspaceChanges changes = WorkspaceChanges.Between(live, read);
        Assert.True(changes.IsNone, changes.ToString());
    }

    private static void Same(IReadOnlyDictionary<string, IReadOnlyList<string>> live, IReadOnlyDictionary<string, IReadOnlyList<string>> made)
    {
        foreach ((string what, IReadOnlyList<string> lines) in live)
            if (EffectiveContexts.FirstDivergence(lines, made[what]) is { } said) Assert.Fail($"{what}: {said}");
    }

    private static string[] Differing(IReadOnlyDictionary<string, IReadOnlyList<string>> live, IReadOnlyDictionary<string, IReadOnlyList<string>> made) =>
        [.. live.Where(one => EffectiveContexts.FirstDivergence(one.Value, made[one.Key]) is not null).Select(one => one.Key)];

    private static WorkspaceSnapshot Without(WorkspaceSnapshot snapshot, string argument) => snapshot with
    {
        Modules = [.. snapshot.Modules.Select(module => module with
        {
            Compilations = [.. module.Compilations.Select(one => one.Options is { Arguments: { } arguments } options ? one with { Options = options with
            {
                Arguments = [.. arguments.Where(each => each != argument)], ProcessorOptions = options.ProcessorOptions.Where(each => $"-A{each.Key}={each.Value}" != argument).ToDictionary(),
            } } : one)],
        })],
    };

    /// <summary>Makes one library, no other module's jar, of the first main set that has any another jar, in the kept file, wherever that set has it; null where no main set has one.</summary>
    private string? ChangeALibrary(string file)
    {
        string other = Path.Combine(state, "changed.jar");
        File.WriteAllBytes(other, []);
        JsonNode kept = JsonNode.Parse(File.ReadAllText(file))!;
        foreach (JsonNode? target in kept["result"]!["targets"]!.AsArray())
        {
            JsonNode[] entries = [.. new[] { target!["sourceSets"], target["platforms"]?["sourceSets"] }.OfType<JsonArray>().SelectMany(sets => sets)
                .Where(set => set!["name"]!.GetValue<string>() is "main" or "jvmMain").SelectMany(set => set!["dependencyModules"]?.AsObject().SelectMany(scope => scope.Value!.AsArray()) ?? []).OfType<JsonNode>()];
            if (entries.Where(entry => entry["target"] is null).Select(entry => (string?)entry["path"]).FirstOrDefault(path => path?.EndsWith(".jar", StringComparison.Ordinal) == true) is not { } library) continue;
            foreach (JsonNode entry in entries.Where(entry => (string?)entry["path"] == library)) (entry["path"], entry["coordinates"]) = (other, "changed:library:1");
            File.WriteAllText(file, kept.ToJsonString());
            return library;
        }
        return null;
    }
}
