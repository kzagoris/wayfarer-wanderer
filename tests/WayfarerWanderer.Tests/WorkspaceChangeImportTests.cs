using System.Collections.Concurrent;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// What a change of a real build comes to, from the build tool to the servers: a Gradle and a Maven build, either linked in the other. A reload with no change is no change to anybody, each
/// change is named for what it is, and none has the other build evaluated.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class WorkspaceChangeImportTests : IAsyncLifetime
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(2);

    private readonly string root = TestFolders.Create("change-imports-"), state = TestFolders.Create("change-imports-state-");
    private readonly ConcurrentQueue<string> asked = [], said = [];

    public async ValueTask InitializeAsync()
    {
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.Trust(root);
    }

    public async ValueTask DisposeAsync()
    {
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly (int, int, int, int, int) Once = (1, 1, 1, 1, 1), Made = (1, 0, 0, 1, 0);

    /// <summary>What a build file is changed to, step upon step, and what the comparison names: each part with its kinds, without a word of the values. <see cref="Given"/> is what Java's
    /// server costs (projections, files, requests) and Kotlin's (projections, files).</summary>
    private sealed record Change(string What, string File, string From, string To, (int, int, int, int, int) Given, string[] Names);

    private const string GradleCore = "plugins { id 'java' }\ndependencies { implementation files('../libs/one.jar') }\n";

    private const string Uses = "CompileDependencies, RuntimeDependencies";

    private static readonly Change[] OfGradle =
    [
        // Of core's own (implementation) others get what runs, not what compiles.
        new("a dependency", "core/build.gradle", "files('../libs/one.jar')", "files('../libs/one.jar', '../libs/two.jar')", Once,
            [$"set :core main {Uses}", $"set :core test {Uses}", "set :app main RuntimeDependencies", "set :app test RuntimeDependencies", "set :tool main RuntimeDependencies", "set :tool test RuntimeDependencies"]),
        new("a source root", "core/build.gradle", "dependencies {", "sourceSets.main.java.srcDir 'more'\ndependencies {", Once, ["set :core main Roots"]),
        new("a compiler option", "core/build.gradle", "dependencies {", "compileJava.options.release = 17\ndependencies {", Once, ["module :core Settings", "compilation :core compileJava Settings"]),
        new("a compiler option that no server reads", "core/build.gradle", "dependencies {", "compileJava.options.compilerArgs << '-Xlint:all'\ndependencies {", Made, ["compilation :core compileJava Settings"]),
        // A set runs with its own output, too.
        new("an output", "core/build.gradle", "dependencies {", "sourceSets.main.java.destinationDirectory = file('elsewhere')\ndependencies {", Once,
            ["set :core main RuntimeDependencies, Outputs", $"set :core test {Uses}", $"set :app main {Uses}", $"set :app test {Uses}", $"set :tool main {Uses}", $"set :tool test {Uses}", "compilation :core compileJava Outputs"]),
    ];

    private static string Library(string name) =>
        $"<dependency><groupId>local</groupId><artifactId>{name}</artifactId><version>1</version><scope>system</scope><systemPath>${{project.basedir}}/../libs/{name}.jar</systemPath></dependency>";

    private static readonly Change[] OfMaven =
    [
        // Maven hands a system library on, and runs only tests with it.
        new("a dependency", "core/pom.xml", "</dependencies>", Library("two") + "</dependencies>", Once,
            ["set core/pom.xml main CompileDependencies", $"set core/pom.xml test {Uses}", "set app/pom.xml main CompileDependencies", $"set app/pom.xml test {Uses}"]),
        new("a source root", "core/pom.xml", "<build>", "<build><sourceDirectory>more</sourceDirectory>", Once, ["set core/pom.xml main Roots"]),
        new("a compiler option", "core/pom.xml", "<properties>", "<properties><maven.compiler.release>17</maven.compiler.release>", Once,
            ["module core/pom.xml Settings", "compilation core/pom.xml compile@default-compile Settings", "compilation core/pom.xml testCompile@default-testCompile Settings"]),
        new("an output", "core/pom.xml", "<build>", "<build><outputDirectory>elsewhere</outputDirectory>", Once,
            ["set core/pom.xml main RuntimeDependencies, Outputs", $"set core/pom.xml test {Uses}", $"set app/pom.xml main {Uses}", $"set app/pom.xml test {Uses}", "compilation core/pom.xml compile@default-compile Outputs"]),
    ];

    private static void Put(string folder, bool isGradle)
    {
        foreach (string library in new[] { "one", "two" })
        {
            Directory.CreateDirectory(Path.Combine(folder, "libs"));
            File.WriteAllBytes(Path.Combine(folder, "libs", library + ".jar"), [0x50, 0x4b, 5, 6, .. new byte[18]]);
        }
        foreach (string module in new[] { "core", "app" })
        {
            LinkedBuildTests.Write(folder, module + "/src/main/java/example/Main.java", "package example;\n\npublic class Main { }\n");
            LinkedBuildTests.Write(folder, module + "/src/test/java/example/MainTest.java", "package example;\n\nclass MainTest { }\n");
            LinkedBuildTests.Write(folder, module + "/more/example/More.java", "package example;\n\npublic class More { }\n");
        }
        if (isGradle)
        {
            LinkedBuildTests.Gradle(folder, "dependencyResolutionManagement { repositories { mavenCentral() } }\nrootProject.name = 'desktop'\ninclude 'core', 'app', 'tool'\n");
            // The Kotlin server is given nothing of a workspace without any.
            LinkedBuildTests.Write(folder, "tool/build.gradle", $"plugins {{ id 'org.jetbrains.kotlin.jvm' version '{KotlinExportProjects.GradleKotlin}' }}\ndependencies {{ implementation project(':core') }}\n");
            LinkedBuildTests.Write(folder, "tool/src/main/kotlin/example/Tool.kt", "package example\n\nclass Tool\n");
            LinkedBuildTests.Write(folder, "core/build.gradle", GradleCore);
            LinkedBuildTests.Write(folder, "app/build.gradle", "plugins { id 'java' }\ndependencies { implementation project(':core') }\n");
            return;
        }
        LinkedBuildTests.CopyTool("maven-layouts", folder, "mvnw", "mvnw.cmd", ".mvn");
        LinkedBuildTests.Write(folder, "pom.xml", LinkedBuildTests.Pom("server", "<packaging>pom</packaging><modules><module>core</module><module>app</module></modules>"));
        LinkedBuildTests.Write(folder, "core/pom.xml", LinkedBuildTests.Pom("core", $"<properties></properties><dependencies>{Library("one")}</dependencies><build></build>"));
        LinkedBuildTests.Write(folder, "app/pom.xml", LinkedBuildTests.Pom("app", "<dependencies><dependency><groupId>example</groupId><artifactId>core</artifactId><version>1</version></dependency></dependencies>"));
    }

    /// <summary>What the comparison names, one line for each part.</summary>
    internal static string[] Named(WorkspaceChanges changes)
    {
        List<string> lines = [];
        void Of<TKey>(string kind, WorkspacePartChanges<TKey> parts, Func<TKey, string> name) where TKey : notnull
        {
            lines.AddRange(parts.Added.Select(key => $"{kind} {name(key)} added"));
            lines.AddRange(parts.Removed.Select(key => $"{kind} {name(key)} removed"));
            lines.AddRange(parts.Changed.Select(one => $"{kind} {name(one.Key)} {one.Kinds}"));
            lines.AddRange(parts.Reordered.Select(key => $"{kind} {name(key)} moved"));
        }
        if (changes.IsWhole) lines.Add("whole");
        if (changes.Owner != WorkspaceOwnerChanges.None) lines.Add($"owner {changes.Owner}");
        Of("module", changes.Modules, key => key.Path);
        Of("set", changes.SourceSets, key => $"{key.Module.Path} {key.Name}");
        Of("compilation", changes.Compilations, key => $"{key.Module.Path} {key.Name}");
        Of("platform", changes.Platforms, key => key.Path);
        Of("platform set", changes.PlatformSourceSets, key => $"{key.Module.Path} {key.Name}");
        Of("platform compilation", changes.PlatformCompilations, key => $"{key.Module.Path} {key.Name}");
        return [.. lines.Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AChangeIsNamedAndNothingElseIsDone(bool isOfGradle, bool isLinked)
    {
        string other = Path.Combine(root, "other"), of = isLinked ? other : root;
        Put(of, isOfGradle);
        Put(isLinked ? root : other, !isOfGradle);
        // No watcher asks for an import of itself.
        await using LinkedImports imports = new(root, () => new WorkspaceImportTests.Heard(new ProjectHostImporter(), asked), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromHours(1));
        imports.Said += said.Enqueue;
        WorkspaceSlice Slice(string folder) => imports.View.Slices.Single(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(folder)));
        Assert.NotNull(await imports.OpenAsync(Cancel));
        Assert.Null((await imports.LinkAsync(other, null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => imports.View.Slices.Count == 2 && imports.View.Slices.All(slice => slice.Health.State == SliceState.Current), "both builds to be read", () => string.Join('\n', said), Long);
        await imports.SettleAsync(Cancel);

        await using LinkedJavaServerTests.Server java = new(root);
        KotlinStandIn stand = new();
        await using KotlinOfSession kotlin = new(root, imports.Own, stand.Install, new(Parent: Path.Combine(state, "server")), imports);
        int javaMade = 0, javaPut = 0, kotlinMade = 0, kotlinPut = 0;
        JvmLanguageClient kotlinClient = await kotlin.StartAsync(null, Cancel);
        await using var kotlinEnds = kotlinClient;
        (java.Client.Projected, java.Client.Giving) = (() => javaMade++, () => javaPut++);
        KotlinModelLifecycle models = kotlin.Session.KotlinModel;
        (models.Projected, models.Asking) = (() => Interlocked.Increment(ref kotlinMade), () => Interlocked.Increment(ref kotlinPut));
        async Task<(int, int, int, int, int)> GivenAsync()
        {
            (int, int, int, int, int) before = (javaMade, javaPut, java.Times, Volatile.Read(ref kotlinMade), Volatile.Read(ref kotlinPut));
            await java.Client.ReloadModelAsync(imports.JavaModels!, Cancel);
            Assert.False(await kotlin.Session.ReloadKotlinAsync(kotlinClient, imports.Snapshot, Cancel));
            await Wait.UntilAsync(() => kotlin.Session.KotlinState is { IsWorking: false }, "the Kotlin server to have its model");
            return (javaMade - before.Item1, javaPut - before.Item2, java.Times - before.Item3, Volatile.Read(ref kotlinMade) - before.Item4, Volatile.Read(ref kotlinPut) - before.Item5);
        }
        await GivenAsync();

        string evaluated = PathNames.Route(LinkAdmission.Folder(of), root);
        // Reads the changed build alone, and says what it was before.
        async Task<WorkspaceSnapshot> ReadAsync(bool fails = false)
        {
            WorkspaceSnapshot before = Slice(of).Snapshot!, others = Slice(isLinked ? root : other).Snapshot!;
            asked.Clear();
            if (isLinked) await imports.ReloadAsync(imports.Links.Single(), Cancel).WaitAsync(Long, Cancel);
            else if (fails) await Assert.ThrowsAnyAsync<Exception>(() => imports.ImportAsync(Cancel).WaitAsync(Long, Cancel));
            else Assert.NotNull(await imports.ImportAsync(Cancel).WaitAsync(Long, Cancel));
            await imports.SettleAsync(Cancel);
            Assert.Equal([evaluated], asked.Select(one => PathNames.Route(LinkAdmission.Folder(one), root)));
            Assert.Same(others, Slice(isLinked ? root : other).Snapshot);
            return before;
        }

        WorkspaceSnapshot first = Slice(of).Snapshot!;
        for (int time = 0; time < 2; time++)
        {
            Assert.Same(await ReadAsync(), Slice(of).Snapshot);
            Assert.Equal((SliceState.Current, null), (Slice(of).Health.State, Slice(of).Health.Reason));
            Assert.Equal((0, 0, 0, 0, 0), await GivenAsync());
        }
        // The importer itself, with nothing there to keep: its answers are equal, and not one object.
        WorkspaceSnapshot anew = (await new ProjectHostImporter().EvaluateAsync(of, 77, Cancel)).Snapshot;
        Assert.NotSame(first, anew);
        Assert.Equal([], Named(WorkspaceChanges.Between(first, anew)));

        Dictionary<string, string> had = [];
        List<string> wrong = [];
        foreach (Change change in isOfGradle ? OfGradle : OfMaven)
        {
            string file = Path.Combine(of, change.File), text = File.ReadAllText(file);
            had.TryAdd(file, text);
            Assert.True(text.Contains(change.From, StringComparison.Ordinal), "the build file has not what is to be changed");
            File.WriteAllText(file, text.Replace(change.From, change.To, StringComparison.Ordinal));
            string[] names = Named(WorkspaceChanges.Between(await ReadAsync(), Slice(of).Snapshot!));
            Assert.Equal((SliceState.Current, null), (Slice(of).Health.State, Slice(of).Health.Reason));
            if (!names.SequenceEqual(change.Names.Order(StringComparer.Ordinal))) wrong.Add($"{change.What}:\n  {string.Join("\n  ", names)}");
            (int, int, int, int, int) given = await GivenAsync();
            if (given != change.Given) wrong.Add($"{change.What}: given {given}");
            Assert.Equal((0, 0, 0, 0, 0), await GivenAsync());
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));

        // A build whose own file does not read leaves the model, and says so; mended, it is the very model again.
        string broken = isOfGradle ? "\nthis is no script {\n" : "<unclosed>", script = Path.Combine(of, isOfGradle ? "settings.gradle" : "pom.xml"), last = File.ReadAllText(script);
        File.WriteAllText(script, last + broken);
        Assert.Same(await ReadAsync(fails: true), Slice(of).Snapshot);
        Assert.Equal(SliceState.Stale, Slice(of).Health.State);
        Assert.False(string.IsNullOrWhiteSpace(Slice(of).Health.Reason));
        Assert.Equal((0, 0, 0, 0, 0), await GivenAsync());
        File.WriteAllText(script, last);
        Assert.Same(await ReadAsync(), Slice(of).Snapshot);
        Assert.Equal((SliceState.Current, null), (Slice(of).Health.State, Slice(of).Health.Reason));
        Assert.Equal((0, 0, 0, 0, 0), await GivenAsync());

        // Where one module's alone does not, that module is as it was read last, which is told too; mended, nothing is another than before.
        (script, WorkspaceSnapshot whole) = (Path.Combine(of, isOfGradle ? "core/build.gradle" : "core/pom.xml"), Slice(of).Snapshot!);
        last = File.ReadAllText(script);
        File.WriteAllText(script, last + broken);
        await ReadAsync();
        Assert.Equal(SliceState.Retained, Slice(of).Health.State);
        Assert.False(string.IsNullOrWhiteSpace(Slice(of).Health.Reason));
        Assert.Contains(Named(WorkspaceChanges.Between(whole, Slice(of).Snapshot!)), line => line.StartsWith(isOfGradle ? "module :core " : "module core/pom.xml ", StringComparison.Ordinal) && line.Contains("Health", StringComparison.Ordinal));
        File.WriteAllText(script, last);
        await ReadAsync();
        Assert.Equal((SliceState.Current, null), (Slice(of).Health.State, Slice(of).Health.Reason));
        Assert.Equal([], Named(WorkspaceChanges.Between(whole, Slice(of).Snapshot!)));

        // Put back, all of it, it is as it was first: another object, and no other in meaning.
        foreach ((string file, string text) in had) File.WriteAllText(file, text);
        Assert.NotEmpty(Named(WorkspaceChanges.Between(await ReadAsync(), Slice(of).Snapshot!)));
        Assert.Equal([], Named(WorkspaceChanges.Between(first, Slice(of).Snapshot!)));
        EffectiveContexts.Same(EffectiveContexts.Of(first), EffectiveContexts.Of(Slice(of).Snapshot!));
    }
}
