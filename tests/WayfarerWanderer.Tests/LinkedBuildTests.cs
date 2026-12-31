using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using Holding = WayfarerWanderer.Tests.WorkspaceImportTests.Holding;

namespace WayfarerWanderer.Tests;

/// <summary>Builds linked in a folder, imported by the real Gradle and Maven through the project host, one at a time. What needs no build tool
/// is in <see cref="LinkedWorkspaceTests"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedBuildTests : IAsyncLifetime
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(2);

    private readonly string root = TestFolders.Create("linked-builds-"), state = TestFolders.Create("linked-builds-state-");
    private readonly ConcurrentQueue<string> asked = [], said = [];
    private readonly ConcurrentQueue<BuildInputWatcher> watchers = [];
    private readonly List<LinkedImports> opened = [];

    public async ValueTask InitializeAsync()
    {
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.Trust(root);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (LinkedImports imports in opened) await imports.DisposeAsync();
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private string[] Caches => [.. Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*").Order(StringComparer.Ordinal)];

    private int Watchers => watchers.Count(watcher => !watcher.IsDisposed);

    /// <summary>What was evaluated since the last look, by its route in the opened folder.</summary>
    private string[] Asked()
    {
        List<string> since = [];
        while (asked.TryDequeue(out string? one)) since.Add(PathNames.Route(LinkAdmission.Folder(one), root));
        return [.. since];
    }

    private LinkedImports Imports()
    {
        LinkedImports imports = new(root, () => new WorkspaceImportTests.Heard(new ProjectHostImporter(), asked), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(100))
        {
            Made = session => session.Watching = watchers.Enqueue,
        };
        imports.Said += said.Enqueue;
        opened.Add(imports);
        return imports;
    }

    internal static void Write(string folder, string file, string text)
    {
        string full = Path.Combine(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    internal static void CopyTool(string fixture, string folder, params string[] parts)
    {
        string source = WorkspaceImportTests.FixtureFolder(fixture);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string route = PathNames.Slashed(Path.GetRelativePath(source, file));
            if (!parts.Any(part => route == part || route.StartsWith(part + "/", StringComparison.Ordinal))) continue;
            string target = Path.Combine(folder, route);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>A Gradle build with a wrapper, which resolves nothing from any repository.</summary>
    internal static void Gradle(string folder, string settings, string? build = null)
    {
        CopyTool("gradle", folder, "gradlew", "gradlew.bat", "gradle");
        Write(folder, "settings.gradle", settings);
        if (build is not null) Write(folder, "build.gradle", build);
    }

    internal static string Pom(string name, string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>"
        + $"<groupId>example</groupId><artifactId>{name}</artifactId><version>1</version>{body}</project>";

    /// <summary>A Maven build with a wrapper and modules with a class each, or with one of its own.</summary>
    private static void Maven(string folder, params string[] modules)
    {
        CopyTool("maven-layouts", folder, "mvnw", "mvnw.cmd", ".mvn");
        string name = Path.GetFileName(folder);
        Write(folder, "pom.xml", modules.Length == 0 ? Pom(name, "")
            : Pom(name, $"<packaging>pom</packaging><modules>{string.Concat(modules.Select(module => $"<module>{module}</module>"))}</modules>"));
        foreach (string module in modules)
        {
            Write(folder, module + "/pom.xml", Pom(module, ""));
            Write(folder, module + "/src/main/java/example/Main.java", "package example;\n\npublic class Main { }\n");
            Write(folder, module + "/src/test/java/example/MainTest.java", "package example;\n\nclass MainTest { }\n");
        }
    }

    private WorkspaceSlice? Slice(LinkedImports imports, string route) =>
        imports.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(In(route))));

    private KeptLink Kept(LinkedImports imports, string route) => imports.Links.Single(link => PathNames.Same(link.Build!.Root, LinkAdmission.Folder(In(route))));

    private Task UntilAsync(LinkedImports imports, string route, SliceState wanted, Func<WorkspaceSlice, bool>? also = null) =>
        Wait.UntilAsync(() => Slice(imports, route) is { } slice && slice.Health.State == wanted && also?.Invoke(slice) != false, $"{route} to be {wanted}",
            () => $"{Slice(imports, route)?.Health}\n{string.Join('\n', said)}", Long);

    private async Task<WorkspaceSlice> LinkAsync(LinkedImports imports, string route)
    {
        Assert.Null((await imports.LinkAsync(In(route), null, Cancel)).Refusal?.Reason);
        await UntilAsync(imports, route, SliceState.Current);
        return Slice(imports, route)!;
    }

    /// <summary>Until an evaluation was asked for. A link's import begins on a thread of its own, so of two links made one right after the
    /// other the second may be evaluated first.</summary>
    private Task EvaluatedAsync() => Wait.UntilAsync(() => !asked.IsEmpty, "the first link's evaluation", limit: Long);

    private static Dictionary<string, string> Bytes(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => file, file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), StringComparer.Ordinal);

    private static IEnumerable<string> Paths(WorkspaceSnapshot model, Func<JvmSourceSet, bool> sets) => model.Modules.SelectMany(module => module.SourceSets).Where(sets)
        .SelectMany(set => set.CompileClasspath.Concat(set.RuntimeClasspath)).Select(entry => PathNames.Slashed(entry.Path));

    /// <summary>A folder with no build of its own has two with a module <c>core</c> each. One is seen, breaks, is reloaded and is unlinked
    /// without the other.</summary>
    [Fact]
    public async Task TwoBuildsWithACoreEachStandSideBySide()
    {
        Gradle(In("desktop"), "rootProject.name = 'desktop'\ninclude 'core', 'app'\n");
        Write(In("desktop"), "core/build.gradle", "plugins { id 'java-library'; id 'java-test-fixtures' }\n");
        Write(In("desktop"), "core/src/testFixtures/java/example/Fixture.java", "package example;\n\npublic class Fixture { }\n");
        Write(In("desktop"), "app/build.gradle", "plugins { id 'java' }\ndependencies {\n    implementation project(':core')\n    testImplementation testFixtures(project(':core'))\n}\n");
        Maven(In("server"), "core");
        LinkedImports imports = Imports();
        // The first import discovers the subproject scripts. A timestamp within the watcher's
        // clock tolerance makes it read desktop again to rule out a concurrent edit.
        DateTime beforeImport = DateTime.UtcNow.AddMinutes(-1);
        foreach (string module in new[] { "core", "app" })
        {
            File.SetLastWriteTimeUtc(In("desktop", module, "build.gradle"), beforeImport);
            Directory.SetLastWriteTimeUtc(In("desktop", module), beforeImport);
        }
        Assert.Null((await imports.LinkAsync(In("desktop"), null, Cancel)).Refusal?.Reason);
        await EvaluatedAsync();
        WorkspaceSlice server = await LinkAsync(imports, "server"), desktop = Slice(imports, "desktop")!;
        Assert.Equal(["desktop", "server"], Asked());
        Assert.Null(await imports.OpenAsync(Cancel));
        Assert.True(imports.IsContainer);

        JvmModule[] cores = [.. imports.View.Slices.Select(slice => Assert.Single(slice.Snapshot!.Modules, module => Path.GetFileName(module.Root) == "core"))];
        Assert.Equal([JvmBuildSystem.Gradle, JvmBuildSystem.Maven], cores.Select(core => core.Key.Build.Owner.System));
        Assert.NotEqual(cores[0].Key, cores[1].Key);

        // Of all the classpaths of both, the fixtures are on those of desktop's tests alone.
        static bool IsFixture(string path) => path.Contains("testFixtures", StringComparison.Ordinal) || path.Contains("test-fixtures", StringComparison.Ordinal);
        JvmSourceSet SetOf(WorkspaceSlice of, string module, string set) => of.Snapshot!.Modules.Single(one => Path.GetFileName(one.Root) == module).SourceSets.Single(one => one.Name == set);
        static string[] Slashed(IEnumerable<JvmClasspathEntry> entries) => [.. entries.Select(entry => PathNames.Slashed(entry.Path))];
        // The fixtures, as Gradle gives another project of the build what goes in their JAR, are on each classpath of the tests that ask for them, and on neither of the
        // same module's main.
        JvmSourceSet tests = SetOf(desktop, "app", "test"), main = SetOf(desktop, "app", "main");
        Assert.Single(Slashed(tests.CompileClasspath), path => path.EndsWith("/desktop/core/build/classes/java/testFixtures", StringComparison.Ordinal));
        Assert.Single(Slashed(tests.RuntimeClasspath), path => path.EndsWith("/desktop/core/build/classes/java/testFixtures", StringComparison.Ordinal));
        foreach (IEnumerable<JvmClasspathEntry> none in new[] { main.CompileClasspath, main.RuntimeClasspath })
        {
            Assert.Contains(Slashed(none), path => path.Contains("/desktop/core/build/", StringComparison.Ordinal));
            Assert.DoesNotContain(Slashed(none), IsFixture);
        }
        foreach (string set in new[] { "main", "test" })
        {
            Assert.DoesNotContain(Slashed(SetOf(server, "core", set).CompileClasspath), IsFixture);
            Assert.DoesNotContain(Slashed(SetOf(server, "core", set).RuntimeClasspath), IsFixture);
        }
        Assert.Contains(Paths(desktop.Snapshot!, set => set.Name == "main"), path => path.Contains("/core/build/", StringComparison.Ordinal));
        Assert.DoesNotContain(Paths(desktop.Snapshot!, set => set.Name == "main"), IsFixture);
        Assert.Contains(Paths(server.Snapshot!, _ => true), path => path.EndsWith("/server/core/target/classes", StringComparison.Ordinal));
        Assert.DoesNotContain(Paths(server.Snapshot!, _ => true), IsFixture);

        // Its watcher sees that the POM is broken.
        await Wait.UntilAsync(() => Watchers == 2 && Caches.Length == 2);
        string pom = File.ReadAllText(In("server", "pom.xml"));
        File.WriteAllText(In("server", "pom.xml"), pom.Replace("<module>core</module>", "<module>core</module><module>gone</module>", StringComparison.Ordinal));
        await UntilAsync(imports, "server", SliceState.Stale);
        WorkspaceSlice stale = Slice(imports, "server")!;
        Assert.Same(server.Snapshot, stale.Snapshot);
        Assert.Contains("gone", stale.Health.Reason, StringComparison.Ordinal);
        Assert.Same(desktop, Slice(imports, "desktop"));
        Assert.Equal(["server"], Asked().Distinct());

        // Read again and found the same, it stays as it is.
        JvmOwnerKey read = Kept(imports, "desktop").Build!.Key;
        ImportsTaken taken = imports.TakenOf(read)!;
        await imports.ReloadAsync(Kept(imports, "desktop"), Cancel);
        await UntilAsync(imports, "desktop", SliceState.Current, _ => !imports.TakenOf(read)!.IsSame(taken));
        await imports.SettleAsync(Cancel);
        Assert.Same(desktop, Slice(imports, "desktop"));
        Assert.Same(stale, Slice(imports, "server"));
        Assert.Equal(["desktop"], Asked());

        desktop = Slice(imports, "desktop")!;
        await Wait.UntilAsync(() => Watchers == 2);
        Dictionary<string, string> before = Bytes(In("server"));
        Assert.Null(await imports.UnlinkAsync(Kept(imports, "server"), Cancel));
        Assert.Same(desktop, Assert.Single(imports.View.Slices));
        Assert.Equal((1, 1), (Watchers, Caches.Length));
        Assert.Equal(before, Bytes(In("server")));
        Assert.Equal(["desktop"], imports.Links.Select(link => link.Name));
    }

    /// <summary>Each of two builds breaks and is repaired by itself: neither is ever without a model, nor takes the other's.</summary>
    [Fact]
    public async Task ABrokenBuildErasesNeitherItselfNorTheOther()
    {
        const string Settings = "rootProject.name = 'g'\n";
        Gradle(In("g"), Settings, "plugins { id 'java' }\n");
        Maven(In("m"));
        LinkedImports imports = Imports();
        ConcurrentQueue<LinkedWorkspace> changes = [];
        await LinkAsync(imports, "g");
        await LinkAsync(imports, "m");
        imports.Changed += changes.Enqueue;
        WorkspaceSnapshot g = Slice(imports, "g")!.Snapshot!, m = Slice(imports, "m")!.Snapshot!;

        void Are(SliceState ofG, SliceState ofM)
        {
            Assert.Equal((ofG, ofM), (Slice(imports, "g")!.Health.State, Slice(imports, "m")!.Health.State));
            Assert.Same(g, Slice(imports, "g")!.Snapshot);
            Assert.Same(m, Slice(imports, "m")!.Snapshot);
        }

        await Wait.UntilAsync(() => Watchers == 2);
        Write(In("g"), "settings.gradle", "throw new GradleException('broken on purpose')\n");
        await UntilAsync(imports, "g", SliceState.Stale);
        Assert.Contains("broken on purpose", Slice(imports, "g")!.Health.Reason, StringComparison.Ordinal);
        Are(SliceState.Stale, SliceState.Current);

        Write(In("m"), "pom.xml", "<project>");
        await UntilAsync(imports, "m", SliceState.Stale);
        Assert.NotEmpty(Slice(imports, "m")!.Health.Reason!);
        Assert.DoesNotContain("broken on purpose", Slice(imports, "m")!.Health.Reason, StringComparison.Ordinal);
        Are(SliceState.Stale, SliceState.Stale);

        Write(In("g"), "settings.gradle", Settings);
        await UntilAsync(imports, "g", SliceState.Current);
        g = Slice(imports, "g")!.Snapshot!;
        Are(SliceState.Current, SliceState.Stale);

        Write(In("m"), "pom.xml", Pom("m", "<properties><repaired>yes</repaired></properties>"));
        await UntilAsync(imports, "m", SliceState.Current);
        m = Slice(imports, "m")!.Snapshot!;
        Are(SliceState.Current, SliceState.Current);
        Assert.NotEmpty(changes);
        Assert.All(changes, view => Assert.All(view.Slices, slice => Assert.NotEmpty(slice.Snapshot!.Modules)));
        Assert.All(changes, view => Assert.Equal(2, view.Slices.Count));
    }

    /// <summary>What the opened build has already, however deep, is not linked; a build beside it is, until the opened one comes to include it.</summary>
    [Fact]
    public async Task APartOfTheOpenedBuildIsNoLinkOfItsOwn()
    {
        const string Settings = "rootProject.name = 'outer'\nincludeBuild 'first'\n";
        Gradle(root, Settings, "plugins { id 'java' }\n");
        Write(root, "buildSrc/build.gradle", "plugins { id 'java' }\n");
        Write(root, "buildSrc/src/main/java/Made.java", "public class Made { }\n");
        Write(root, "first/settings.gradle", "rootProject.name = 'first'\nincludeBuild 'second'\n");
        Write(root, "first/build.gradle", "plugins { id 'java' }\n");
        Write(root, "first/second/settings.gradle", "rootProject.name = 'second'\n");
        Write(root, "first/second/build.gradle", "plugins { id 'java' }\n");
        Gradle(In("apart"), "rootProject.name = 'apart'\n", "plugins { id 'java' }\n");
        LinkedImports imports = Imports();
        Assert.NotNull(await imports.OpenAsync(Cancel));
        foreach (string part in new[] { "first", "first/second", "buildSrc" })
        {
            LinkRefusal refusal = (await imports.LinkAsync(In(part), null, Cancel)).Refusal!;
            Assert.Equal(LinkRefusalKind.Covered, refusal.Kind);
            Assert.Equal($"{part} is imported already: it is a build that belongs to the Gradle build in the opened folder.", refusal.Reason);
        }
        WorkspaceSnapshot apart = (await LinkAsync(imports, "apart")).Snapshot!;
        Assert.Equal(["", "apart"], Asked().Select(route => route.TrimStart('.')));

        Write(root, "settings.gradle", Settings + "includeBuild 'apart'\n");
        Assert.NotNull(await imports.ImportAsync(Cancel));
        await UntilAsync(imports, "apart", SliceState.Conflict);
        Assert.Null(Slice(imports, "apart")!.Snapshot);
        Assert.Equal("apart is imported already: it is a build that belongs to the Gradle build in the opened folder.", Slice(imports, "apart")!.Health.Reason);
        Assert.Contains(imports.Snapshot!.Builds, build => PathNames.Same(build.Key.Root, In("apart")));

        Write(root, "settings.gradle", Settings);
        Assert.NotNull(await imports.ImportAsync(Cancel));
        await UntilAsync(imports, "apart", SliceState.Current);
        Assert.Same(apart, Slice(imports, "apart")!.Snapshot);
        Assert.DoesNotContain(imports.Snapshot!.Builds, build => PathNames.Same(build.Key.Root, In("apart")));
    }

    /// <summary>A build is linked once whatever it is called, and none outside the folder. A junction led to another build while the folder was
    /// closed is not followed there; one that was not is restored with its model.</summary>
    [Fact]
    public async Task ABuildIsWhereItsFolderIsWhateverLeadsThere()
    {
        string outside = TestFolders.Create("linked-outside-");
        try
        {
            foreach (string build in new[] { "one", "two", "three" }) Maven(In("real", build));
            Maven(outside);
            ModelWindow.LinkFolder(In("still"), In("real", "one"));
            ModelWindow.LinkFolder(In("turned"), In("real", "two"));
            ModelWindow.LinkFolder(In("out"), outside);
            LinkedImports imports = Imports();
            await LinkAsync(imports, "still");
            List<string> names = ["still", "real/one", "real/two/../one"];
            if (OperatingSystem.IsWindows()) names.Add("REAL/One");
            foreach (string name in names) Assert.Equal((name, LinkRefusalKind.Duplicate), (name, (await imports.LinkAsync(In(name), null, Cancel)).Refusal!.Kind));
            foreach (string name in new[] { In("out"), outside, In("..", Path.GetFileName(outside)) })
            {
                Assert.Equal((name, LinkRefusalKind.Outside), (name, (await imports.LinkAsync(name, null, Cancel)).Refusal!.Kind));
            }
            await LinkAsync(imports, "turned");
            Assert.Equal(["still", "turned"], imports.Links.Select(link => link.Name));
            Assert.Equal(["real/one", "real/two"], Asked());
            await Wait.UntilAsync(() => Caches.Length == 2);
            await imports.DisposeAsync();

            Directory.Delete(In("turned"));
            ModelWindow.LinkFolder(In("turned"), In("real", "three"));
            imports = Imports();
            await imports.OpenAsync(Cancel);
            await UntilAsync(imports, "real/one", SliceState.Current);
            await UntilAsync(imports, "real/two", SliceState.Failed);
            Assert.NotEmpty(Slice(imports, "real/one")!.Snapshot!.Modules);
            Assert.Null(Slice(imports, "real/two")!.Snapshot);
            Assert.StartsWith("turned leads to another folder than the one that was linked.", Slice(imports, "real/two")!.Health.Reason, StringComparison.Ordinal);
            Assert.Null(Slice(imports, "real/three"));
            Assert.Empty(Asked());
        }
        finally
        {
            foreach (string link in new[] { "still", "turned", "out" }) if (Directory.Exists(In(link))) Directory.Delete(In(link));
            TestFolders.Delete(outside);
        }
    }

    /// <summary>Of two refreshes that end at once, one evaluated and one read from what was kept, either is held just before its merge until the
    /// other has ended too: both are in one view then. Two evaluations never wait for their merge together, as the turn is given on after it:
    /// the second is asked for once the first is merged, and takes nothing from it.</summary>
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public async Task RefreshesThatEndAtOnceAreBothSeen(string held, string other)
    {
        Maven(In("a"));
        Maven(In("b"));
        LinkedImports imports = Imports();
        await LinkAsync(imports, "a");
        await LinkAsync(imports, "b");
        await Wait.UntilAsync(() => Caches.Length == 2);
        await imports.DisposeAsync();
        Write(In("a"), "pom.xml", Pom("changed", ""));
        Asked();

        imports = Imports();
        using ManualResetEventSlim go = new();
        int holding = 0, place = held == "a" ? 1 : 2;
        // The kept model of a is shown as out of date before it is evaluated: it is the merge after that one.
        Func<bool> isNow = () => held == "b" || Slice(imports, "a") is not null;
        imports.Merging = at =>
        {
            if (at == place && isNow() && Interlocked.Exchange(ref holding, 1) == 0) go.Wait(Long);
        };
        try
        {
            await imports.OpenAsync(Cancel);
            await Wait.UntilAsync(() => Volatile.Read(ref holding) == 1, limit: Long);
            await UntilAsync(imports, other, SliceState.Current);
            Assert.Equal(held == "a" ? SliceState.Stale : null, Slice(imports, held)?.Health.State);
            WorkspaceSnapshot first = Slice(imports, other)!.Snapshot!;
            Assert.Equal(["a"], Asked());
            go.Set();
            await UntilAsync(imports, held, SliceState.Current);
            Assert.Same(first, Slice(imports, other)!.Snapshot);
            Assert.Equal(["changed", "b"], imports.View.Slices.Select(slice => slice.Snapshot!.Modules[0].Name));

            isNow = () => true;
            go.Reset();
            said.Clear();
            Volatile.Write(ref holding, 0);
            JvmOwnerKey[] both = [Kept(imports, held).Build!.Key, Kept(imports, other).Build!.Key];
            ImportsTaken[] taken = [.. both.Select(owner => imports.TakenOf(owner)!)];
            WorkspaceSnapshot ofHeld = Slice(imports, held)!.Snapshot!;
            Task one = imports.ReloadAsync(Kept(imports, held), Cancel);
            await Wait.UntilAsync(() => Volatile.Read(ref holding) == 1, limit: Long);
            Assert.All(imports.View.Slices, slice => Assert.Equal(SliceState.Current, slice.Health.State));
            Task two = imports.ReloadAsync(Kept(imports, other), Cancel);
            await Wait.UntilAsync(() => said.Any(line => line.StartsWith($"Importing {In(other)} ", StringComparison.Ordinal)));
            Assert.Equal([held], Asked());
            go.Set();
            await Task.WhenAll(one, two).WaitAsync(Long, Cancel);
            Assert.Equal([other], Asked());
            Assert.All(imports.View.Slices, slice => Assert.Equal(SliceState.Current, slice.Health.State));
            // Both were taken, and each found the model it had.
            Assert.Equal([false, false], both.Zip(taken, (owner, before) => imports.TakenOf(owner)!.IsSame(before)));
            Assert.Same(ofHeld, Slice(imports, held)!.Snapshot);
            Assert.Same(first, Slice(imports, other)!.Snapshot);
        }
        finally
        {
            go.Set();
        }
    }

    /// <summary>Opened again, a folder has its links and their models with nothing evaluated, or that one alone whose build file changed.</summary>
    [Fact]
    public async Task AFolderOpenedAgainEvaluatesOnlyWhatChanged()
    {
        Maven(root);
        Gradle(In("g"), "rootProject.name = 'g'\n", "plugins { id 'java' }\n");
        Maven(In("m"));
        LinkedImports imports = Imports();
        Assert.NotNull(await imports.OpenAsync(Cancel));
        await LinkAsync(imports, "g");
        await LinkAsync(imports, "m");
        Assert.Equal(["", "g", "m"], Asked().Select(route => route.TrimStart('.')));
        IReadOnlyList<string>[] before = [.. imports.View.Slices.Select(slice => EffectiveContexts.Of(slice.Snapshot!))];
        await Wait.UntilAsync(() => Caches.Length == 2 && File.Exists(Path.Combine(state, WorkspaceModelCache.FileName)));
        await imports.DisposeAsync();
        Assert.Equal(0, Watchers);
        Assert.Empty(ProjectHosts.Current);

        imports = Imports();
        Assert.NotNull(await imports.OpenAsync(Cancel));
        await UntilAsync(imports, "g", SliceState.Current);
        await UntilAsync(imports, "m", SliceState.Current);
        foreach ((IReadOnlyList<string> was, WorkspaceSlice now) in before.Zip(imports.View.Slices)) EffectiveContexts.Same(was, EffectiveContexts.Of(now.Snapshot!));
        Assert.Empty(Asked());
        Assert.Empty(ProjectHosts.Current);
        await imports.DisposeAsync();

        Write(In("m"), "pom.xml", Pom("renamed", ""));
        imports = Imports();
        Assert.NotNull(await imports.OpenAsync(Cancel));
        await UntilAsync(imports, "g", SliceState.Current);
        await UntilAsync(imports, "m", SliceState.Current, slice => slice.Snapshot!.Modules[0].Name == "renamed");
        Assert.Equal(["m"], Asked());
        EffectiveContexts.Same(before[1], EffectiveContexts.Of(Slice(imports, "g")!.Snapshot!));
    }

    /// <summary>A link is taken away, or the folder closed, as the link is evaluated, waits for its turn or has its model written: that ends,
    /// nothing comes of it later, and nothing holds the folder. The other link's import goes on where it was not closed.</summary>
    [Theory]
    [InlineData("evaluating", true, false)]
    [InlineData("evaluating", false, false)]
    [InlineData("evaluating", false, true)]
    [InlineData("waiting", true, false)]
    [InlineData("waiting", false, false)]
    [InlineData("writing", true, false)]
    [InlineData("writing", false, false)]
    public async Task NothingComesOfAnImportWhoseLinkOrFolderIsGone(string moment, bool unlinked, bool gradle)
    {
        if (gradle) Gradle(In("going"), "rootProject.name = 'going'\n", "plugins { id 'java' }\n");
        else Maven(In("going"));
        Maven(In("other"));
        Holding? held = moment switch
        {
            "evaluating" when gradle => HoldGradle(In("going")),
            "evaluating" => WorkspaceImportTests.Hold(In("going")),
            "waiting" => WorkspaceImportTests.Hold(In("other")),
            _ => null,
        };
        using ManualResetEventSlim writing = new(), write = new();
        LinkedImports imports = Imports();
        imports.Made = session =>
        {
            session.Watching = watchers.Enqueue;
            session.Replacing = model =>
            {
                if (moment != "writing" || !PathNames.Same(model.Root, In("going"))) return;
                writing.Set();
                write.Wait(Long);
            };
        };
        ConcurrentQueue<LinkedWorkspace> changes = [];
        imports.Changed += changes.Enqueue;
        try
        {
            string first = moment == "waiting" ? "other" : "going", second = moment == "waiting" ? "going" : "other";
            Assert.Null((await imports.LinkAsync(In(first), null, Cancel)).Refusal?.Reason);
            await EvaluatedAsync();
            if (held is not null) await Wait.UntilAsync(() => held.Beats > 2, limit: Long);
            Assert.Null((await imports.LinkAsync(In(second), null, Cancel)).Refusal?.Reason);
            if (moment == "writing")
            {
                await Wait.UntilAsync(() => writing.IsSet, limit: Long);
                await Wait.UntilAsync(() => Slice(imports, "other")?.Snapshot is not null && Caches.Length == 1, limit: Long);
            }
            else
            {
                Assert.Equal([first], Asked());
            }
            JvmProjectHost host = Assert.Single(ProjectHosts.Current);
            // Told of before the end is asked for: the import of the second link has the links told of on a thread of its own, whenever that comes to run.
            await Wait.UntilAsync(() => changes.LastOrDefault() is { } last && ReferenceEquals(last, imports.View), limit: Long);
            changes.Clear();

            LinkedWorkspace before = imports.View;
            Task ending = unlinked ? imports.UnlinkAsync(Kept(imports, "going"), Cancel) : imports.DisposeAsync().AsTask();
            if (moment == "writing")
            {
                // The write is let go once the end was asked for, and is not to come into its place.
                await Wait.UntilAsync(() => unlinked ? Slice(imports, "going") is null : imports.IsClosed && Watchers == 0);
                if (!unlinked) Assert.False(ending.IsCompleted);
                write.Set();
            }
            await ending.WaitAsync(Long, Cancel);
            if (moment == "evaluating") await StopsAsync(held!);

            if (unlinked)
            {
                held?.Release();
                await UntilAsync(imports, "other", SliceState.Current);
                Assert.Null(Slice(imports, "going"));
                Assert.Equal("other", Assert.Single(imports.Links).Name);
                await Wait.UntilAsync(() => Watchers == 1 && Caches.Length == 1);
                Assert.Equal(moment switch { "evaluating" => ["other"], "waiting" => [], _ => ["going", "other"] }, Asked());
                Directory.Delete(In("going"), recursive: true);
                await imports.DisposeAsync();
            }
            else
            {
                held?.Release();
                Assert.Same(before, imports.View);
                Assert.Empty(changes);
                Assert.Equal(moment == "writing" ? 1 : 0, Caches.Length);
                Assert.Empty(moment == "writing" ? [] : Asked());
            }
            Assert.DoesNotContain(changes, view => view.Slices.Any(slice => PathNames.Same(slice.Root, In("going"))));
            Assert.Equal(0, Watchers);
            Assert.Empty(ProjectHosts.Current);
            Assert.True(host.HasExited);
            // Nothing is held of either folder.
            held = null;
            Directory.Delete(root, recursive: true);
            Directory.CreateDirectory(root);
        }
        finally
        {
            write.Set();
            held?.Release();
        }
    }

    /// <summary>What a wrapper prints as it fails reaches the health of its link, the log's lines and the host's own error stream without its secrets, and
    /// what is no secret whole.</summary>
    [Fact]
    public async Task WhatAWrapperPrintsIsToldWithoutItsSecrets()
    {
        Maven(In("telling"));
        string[] lines = ["Apache Maven 3.9.9 cannot start: exit code 1", "[ERROR] mvn -Dpassword=hunter2one -Drevision=3 verify", "[ERROR] Could not transfer from https://me:hunter2two@repo.example/m2?sig=hunter2three", "[ERROR] --auth-token hunter2four with ghp_hunter2fiveABCDEFGH0123"];
        File.WriteAllText(In("telling", "mvnw.cmd"), "@echo off\r\n" + string.Concat(lines.Select(line => "echo " + line + "\r\n")) + "exit /b 1\r\n");
        File.WriteAllText(In("telling", "mvnw"), "#!/bin/sh\n" + string.Concat(lines.Select(line => "echo '" + line + "'\n")) + "exit 1\n");
        ConcurrentQueue<string> errors = [];
        void Heard(int process, string line) => errors.Enqueue(line);
        JvmProjectHost.ErrorLine += Heard;
        try
        {
            LinkedImports imports = Imports();
            Assert.Null((await imports.LinkAsync(In("telling"), null, Cancel)).Refusal?.Reason);
            await UntilAsync(imports, "telling", SliceState.Failed);
            string reason = Slice(imports, "telling")!.Health.Reason!;
            await Wait.UntilAsync(() => said.Any(line => line.Contains("--auth-token", StringComparison.Ordinal)) && errors.Any(line => line.Contains("--auth-token", StringComparison.Ordinal)));
            foreach (string told in new[] { reason, string.Join('\n', said), string.Join('\n', errors) })
            {
                Assert.DoesNotContain("hunter2", told, StringComparison.Ordinal);
                Assert.Contains(lines[0], told, StringComparison.Ordinal);
                Assert.Contains("https://repo.example/m2", told, StringComparison.Ordinal);
                Assert.Contains("-Dpassword=(withheld)", told, StringComparison.Ordinal);
            }
        }
        finally
        {
            JvmProjectHost.ErrorLine -= Heard;
        }
    }

    /// <summary>A build that runs as its folder's trust is taken back stops: the linked one's, with the trust of its own folder alone or of the
    /// opened one, and the opened folder's own. Another owner that is trusted has its model afterwards, and no two builds run at once.</summary>
    [Theory]
    [InlineData(false, "link")]
    [InlineData(true, "link")]
    [InlineData(false, "whole")]
    [InlineData(true, "whole")]
    [InlineData(false, "own")]
    [InlineData(true, "own")]
    public async Task ABuildStopsWithTheTrustOfItsFolder(bool gradle, string what)
    {
        string running = what == "own" ? root : In("a");
        if (gradle) Gradle(running, "rootProject.name = 'running'\n", "plugins { id 'java' }\n");
        else Maven(running);
        if (what != "own") Maven(root);
        else Maven(In("a"));
        LinkedImports imports = Imports();
        using ProjectTrustTests.Everything? everything = what == "link" ? new() : null;
        if (what == "link") WorkspaceTrust.TakeBack(root);
        if (what != "own") Assert.NotNull(await imports.OpenAsync(Cancel));
        else await LinkAsync(imports, "a");
        Asked();
        Holding held = gradle ? HoldGradle(running) : WorkspaceImportTests.Hold(running);
        IDisposable? asking = null;
        try
        {
            Task<WorkspaceSnapshot?>? own = null;
            if (what == "own") own = imports.ImportAsync(Cancel);
            else Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => held.Beats > 2, limit: Long);
            JvmProjectHost host = Assert.Single(ProjectHosts.Current);
            Assert.False(host.HasExited);
            Task<WorkspaceSnapshot?>? healthy = what == "link" ? imports.ImportAsync(Cancel) : null;

            if (what == "link")
            {
                asking = WorkspaceTrust.Ask(In("a"));
                await Wait.UntilAsync(() => host.HasExited);
            }
            else
            {
                WorkspaceTrust.TakeBack(root);
                // As the window does for the folder it has open.
                Task cancelling = imports.CancelAsync("trust in the folder was taken back");
                await ProjectHosts.EndServingAsync(root, "trust in the folder was taken back").WaitAsync(Long, Cancel);
                await cancelling;
                Assert.True(host.HasExited);
            }
            await StopsAsync(held);
            if (healthy is not null)
            {
                int beats = held.Beats;
                Assert.NotEmpty((await healthy.WaitAsync(Long, Cancel))!.Modules);
                Assert.Equal(beats, held.Beats);
                Assert.Equal(["a", ""], Asked().Select(route => route.TrimStart('.')));
                Assert.Equal(SliceState.Untrusted, Slice(imports, "a")!.Health.State);
            }
            if (own is not null) Assert.Null(await own);
            if (what != "link") Assert.DoesNotContain(imports.View.Slices, slice => slice.Snapshot is not null);
        }
        finally
        {
            held.Release();
            asking?.Dispose();
            // With the trust that was there before still to be put back.
            await imports.DisposeAsync();
        }
    }

    /// <summary>A host whose build does not stop in time is ended with the processes it started.</summary>
    [Fact]
    public async Task AHostThatDoesNotAnswerIsEndedWithWhatItStarted()
    {
        Maven(In("a"));
        Holding held = WorkspaceImportTests.Hold(In("a"));
        try
        {
            Task<WorkspaceSnapshot> asking = new ProjectHostImporter().ImportAsync(In("a"), 1, Cancel);
            await Wait.UntilAsync(() => held.Beats > 2, limit: Long);
            JvmProjectHost host = Assert.Single(ProjectHosts.Current);
            await host.StopAsync("a test has it end", TimeSpan.Zero);
            Assert.True((await Assert.ThrowsAsync<ProjectHostFailed>(() => asking)).TrustEnded);
            await Wait.UntilAsync(() => host.HasExited);
            await StopsAsync(held);
        }
        finally
        {
            held.Release();
        }
    }

    /// <summary>Without a link a cancelled Gradle import ends at once for whoever asked, though its script goes on; the next import of the folder begins beside it, and a
    /// close waits for neither. The host of 744fd49a gave the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithNoLinkACancelledImportHoldsNothingUp(bool close)
    {
        Gradle(root, "rootProject.name = 'alone'\n", "plugins { id 'java' }\n");
        File.AppendAllText(In("settings.gradle"), "\nif (!new File(settingsDir, 'first.txt').exists()) { new File(settingsDir, 'first.txt') << '.'\n");
        Holding held = HoldGradle(root);
        File.AppendAllText(In("settings.gradle"), "}\n");
        LinkedImports imports = Imports();
        ConcurrentQueue<string> events = [];
        imports.Own.Started += generation => events.Enqueue($"started {generation}");
        imports.Own.Ended += ending => events.Enqueue($"{ending.Outcome} {ending.Generation} {ending.Reason}");
        try
        {
            Task<WorkspaceSnapshot?> first = imports.ImportAsync(Cancel);
            await Wait.UntilAsync(() => held.Beats > 2, limit: Long);
            JvmProjectHost host = Assert.Single(ProjectHosts.Current);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            if (close) await imports.DisposeAsync().AsTask().WaitAsync(Long, Cancel);
            else await imports.CancelAsync("Stop was pressed");
            Assert.Null(await first.WaitAsync(Long, Cancel));
            TimeSpan ended = clock.Elapsed;
            Assert.InRange(ended, TimeSpan.Zero, TimeSpan.FromSeconds(4) * TestRun.TimeScale);
            Assert.Equal(["started 1", close ? "Cancelled 1 the folder was closed" : "Cancelled 1 Stop was pressed"], events);
            Assert.Equal(close, host.HasExited);
            if (!close)
            {
                int beats = held.Beats;
                Task<WorkspaceSnapshot?> second = imports.ImportAsync(Cancel);
                await Wait.UntilAsync(() => held.Beats > beats, "the first script to go on beside the second import");
                Assert.False(host.HasExited);
                Assert.NotEmpty((await second.WaitAsync(Long, Cancel))!.Modules);
                Assert.Equal(["started 2", "Succeeded 2 "], events.Skip(2));
            }
            TestContext.Current.TestOutputHelper!.WriteLine($"ended after {ended.TotalSeconds:0.00} s, again after {(clock.Elapsed - ended).TotalSeconds:0.00} s");
        }
        finally
        {
            held.Release();
        }
    }

    /// <summary>A cancelled Gradle import whose script heeds nothing has its daemon ended after ten seconds. The next import, which goes on by then in a daemon of its own, is left alone.</summary>
    [Fact]
    public async Task TheEndOfACancelledImportsDaemonIsNotTheNextOnes()
    {
        Gradle(root, "rootProject.name = 'alone'\n", "plugins { id 'java' }\n");
        // The first writes who runs it and goes on; the next goes on until the first one's daemon is gone, and for longer than its end is waited for.
        File.AppendAllText(In("settings.gradle"), """

            def first = new File(settingsDir, 'first.txt')
            if (!first.exists()) {
                first.text = ProcessHandle.current().pid()
                for (int beat = 0; beat < 1200; beat++) { new File(settingsDir, 'beats.txt') << '.'; Thread.sleep(100) }
            } else {
                new File(settingsDir, 'second.txt').text = ProcessHandle.current().pid()
                for (int beat = 0; beat < 1200 && ProcessHandle.of(first.text as long).present; beat++) Thread.sleep(100)
                Thread.sleep(4000)
            }

            """);
        LinkedImports imports = Imports();
        Task<WorkspaceSnapshot?> first = imports.ImportAsync(Cancel);
        await Wait.UntilAsync(() => File.Exists(In("beats.txt")), limit: Long);
        await imports.CancelAsync("Stop was pressed");
        Assert.Null(await first.WaitAsync(Long, Cancel));
        WorkspaceSnapshot second = (await imports.ImportAsync(Cancel).WaitAsync(Long, Cancel))!;
        Assert.Null(Assert.Single(second.Modules).Problem);
        Assert.NotEqual(File.ReadAllText(In("first.txt")), File.ReadAllText(In("second.txt")));
        Assert.False(IsRunning(int.Parse(File.ReadAllText(In("first.txt")), System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>A link's folder makes way for a junction to a build elsewhere while its host starts, once it was judged: nothing there is run. Left alone, its own wrapper is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NothingRunsOfAFolderThatIsReplacedAsTheHostStarts(bool replaced)
    {
        string outside = TestFolders.Create("linked-replaced-");
        Func<ToolingJvm> before = ProjectHosts.FindJvm;
        int swapped = 0;
        try
        {
            foreach (string folder in new[] { In("a"), outside })
            {
                Write(folder, "pom.xml", Pom("a", ""));
                Write(folder, ".mvn/wrapper/maven-wrapper.properties", "distributionUrl=none\n");
                Write(folder, "mvnw.cmd", "@echo ran> \"%~dp0ran.txt\"\r\n@exit /b 1\r\n");
                Write(folder, "mvnw", "echo ran > \"$(dirname \"$0\")/ran.txt\"\nexit 1\n");
            }
            ProjectHosts.FindJvm = () =>
            {
                if (replaced && Interlocked.Exchange(ref swapped, 1) == 0)
                {
                    Directory.Move(In("a"), In("was"));
                    ModelWindow.LinkFolder(In("a"), outside);
                }
                return before();
            };
            LinkedImports imports = Imports();
            Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal);
            await Wait.UntilAsync(() => imports.View.At(1)?.Health.State == SliceState.Failed, "the import to fail", null, Long);
            Assert.Equal(replaced ? 1 : 0, swapped);
            Assert.Contains(replaced ? "is not inside the opened folder" : "did not start Maven", imports.View.At(1)!.Health.Reason, StringComparison.Ordinal);
            Assert.Equal((false, !replaced), (File.Exists(Path.Combine(outside, "ran.txt")), File.Exists(In("a", "ran.txt"))));
        }
        finally
        {
            ProjectHosts.FindJvm = before;
            if (swapped == 1) Directory.Delete(In("a"));
            TestFolders.Delete(outside);
        }
    }

    private static ProjectHostOptions Testing => ProjectHosts.Options with
    {
        PingInterval = TimeSpan.FromMinutes(1), StopLimit = TimeSpan.FromSeconds(4), Environment = new Dictionary<string, string> { ["WAYFARER_HOST_TEST"] = "1" },
    };

    /// <summary>A host that reads nothing more is out of service from the moment it is stopped, and gone once its time is up: another folder has a host meanwhile.</summary>
    [Fact]
    public async Task AHostThatReadsNothingKeepsNobodyWaiting()
    {
        ProjectHostOptions before = ProjectHosts.Options;
        ProjectHosts.Options = Testing;
        await using ProjectHosts.HostLease lease = ProjectHosts.Lease(In("a"), linkedIn: root);
        try
        {
            Directory.CreateDirectory(In("a"));
            Directory.CreateDirectory(In("b"));
            JvmProjectHost host = await ProjectHosts.ForAsync(In("a"), Cancel);
            Task hung = host.RequestAsync("test.hang", null, cancel: CancellationToken.None);
            // More than the pipe takes: whoever writes it is kept, and with them all who write after.
            Task writing = Task.Factory.StartNew(() => host.RequestAsync("test.wait", new { text = new string('x', 1 << 22) }, cancel: CancellationToken.None), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            await Wait.ForAsync(TimeSpan.FromSeconds(0.5), "the pipe fills, which nobody tells of", Cancel);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Task ending = Task.Run(() => ProjectHosts.EndServingAsync(In("a"), "a test has it end"), Cancel);
            await Wait.UntilAsync(() => host.IsStopping);
            JvmProjectHost other;
            try
            {
                other = await ProjectHosts.ForAsync(In("b"), Cancel).WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, Cancel);
            }
            catch
            {
                // Whoever holds the hosts' gate gives it back.
                host.End("the test failed");
                throw;
            }
            Assert.NotEqual(host.ProcessId, other.ProcessId);
            await ending.WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, Cancel);
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(9));
            await Wait.UntilAsync(() => host.HasExited);
            foreach (Task asked in new[] { hung, writing }) Assert.True((await Assert.ThrowsAsync<ProjectHostFailed>(() => asked.WaitAsync(Long, Cancel))).TrustEnded);
            Assert.False(other.HasExited);
        }
        finally
        {
            ProjectHosts.Options = before;
        }
    }

    /// <summary>What is asked of a host as it is stopped is refused, or has its cancel after it: none goes on until the time for it is up.</summary>
    [Fact]
    public async Task NothingBeginsInAHostThatIsStopped()
    {
        ProjectHostOptions before = ProjectHosts.Options;
        ProjectHosts.Options = Testing;
        try
        {
            JvmProjectHost host = await ProjectHosts.ForAsync(root, Cancel);
            Task? stopping = null;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            host.Starting = () =>
            {
                stopping = host.StopAsync("a test has it end", TimeSpan.FromSeconds(20));
                // Time for the cancel of what is not written yet, which the host then knows nothing of.
                SpinWait.SpinUntil(() => stopping.IsCompleted, TimeSpan.FromMilliseconds(300));
            };
            ProjectHostFailed refused = await Assert.ThrowsAsync<ProjectHostFailed>(() => host.RequestAsync("test.wait", null, cancel: CancellationToken.None).WaitAsync(Long, Cancel));
            Assert.True(refused.HostEnded);
            await stopping!.WaitAsync(Long, Cancel);
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        }
        finally
        {
            ProjectHosts.Options = before;
        }
    }

    /// <summary>An evaluation that ends its host each time has failed, and one that only shared the first host with it has its answer.</summary>
    [Fact]
    public async Task ABuildThatEndsItsHostEachTimeFailsAlone()
    {
        ProjectHostOptions before = ProjectHosts.Options;
        ProjectHosts.Options = Testing;
        try
        {
            foreach (string folder in new[] { "a", "b" }) Write(In(folder), "pom.xml", "<project/>");
            TaskCompletionSource shared = new(TaskCreationOptions.RunContinuationsAsynchronously), over = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ImportTurns turns = new(), others = new();
            Crashing broken = new(async (host, alone) =>
            {
                if (!alone) await shared.Task;
                await host.RequestAsync("test.crash", null, cancel: Cancel);
            }), healthy = new(async (host, alone) =>
            {
                if (!alone) await host.RequestAsync("test.wait", null, _ => shared.TrySetResult(), Cancel);
                await over.Task;
                await host.RequestAsync("test.long", new { count = 1 }, cancel: Cancel);
            });
            TurnLimit limit = new(Long, _ => { }, Cancel);
            Task<WorkspaceCandidate> one = new TurnedImporter(broken, new(turns, first: false), limit).EvaluateAsync(In("a"), 1, Cancel);
            Task<WorkspaceCandidate> two = new TurnedImporter(healthy, new(others, first: false), limit).EvaluateAsync(In("b"), 1, Cancel);
            Assert.True((await Assert.ThrowsAsync<ProjectHostFailed>(() => one.WaitAsync(Long, Cancel))).HostEnded);
            over.SetResult();
            await two.WaitAsync(Long, Cancel);
            Assert.Equal((2, 2), (broken.Asks, healthy.Asks));

            // Handed back it is everybody's, and a second one beside that ends.
            JvmProjectHost kept = Assert.Single(ProjectHosts.Current), further = await ProjectHosts.ForAsync(In("a"), alone: true, Cancel);
            await ProjectHosts.HandBackAsync(kept);
            Assert.Same(kept, await ProjectHosts.ForAsync(In("a"), Cancel));
            await ProjectHosts.HandBackAsync(further);
            Assert.Same(kept, Assert.Single(ProjectHosts.Current));
        }
        finally
        {
            ProjectHosts.Options = before;
        }
    }

    /// <summary>A real build is held as it is evaluated, with another waiting, and one of the two is cancelled: that one alone stops, and is no failure.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelOfOneBuildStopsNoOther(bool waiting)
    {
        Maven(In("going"));
        Maven(In("other"));
        Holding held = WorkspaceImportTests.Hold(In("going"));
        LinkedImports imports = Imports();
        try
        {
            Assert.Null(await imports.LinkBuildAsync(In("going"), Cancel));
            await EvaluatedAsync();
            await Wait.UntilAsync(() => held.Beats > 2, limit: Long);
            Assert.Null(await imports.LinkBuildAsync(In("other"), Cancel));
            BuildStatus Of(string name) => imports.Statuses.Single(one => one.Called == name);
            await Wait.UntilAsync(() => Of("other").ImportingSince is not null, limit: Long);
            string cancelled = waiting ? "other" : "going", goesOn = waiting ? "going" : "other";
            await imports.CancelAsync(Of(cancelled).Owner, "Cancel was pressed");
            await Wait.UntilAsync(() => !Of(cancelled).IsImporting, limit: Long);
            Assert.Equal((BuildCondition.NotImported, false), (Of(cancelled).Condition, Of(cancelled).HasFailed));
            Assert.True(!waiting || Of(goesOn).IsImporting);
            if (!waiting) await StopsAsync(held);
            held.Release();
            await UntilAsync(imports, goesOn, SliceState.Current);
            Assert.Equal(waiting ? ["going"] : ["going", "other"], Asked());
            Assert.Null(Slice(imports, cancelled)?.Snapshot);
        }
        finally
        {
            held.Release();
        }
    }

    private sealed class Crashing(Func<JvmProjectHost, bool, Task> ask) : IWorkspaceImporter, IEvaluationsOutlast
    {
        public int Asks { get; private set; }

        public Task WhenOver(long generation) => Task.CompletedTask;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) => AskAsync(workspaceRoot, generation, false, cancellationToken);

        public Task<WorkspaceCandidate> EvaluateAloneAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) => AskAsync(workspaceRoot, generation, true, cancellationToken);

        private async Task<WorkspaceCandidate> AskAsync(string folder, long generation, bool alone, CancellationToken cancel)
        {
            Asks++;
            await ask(await ProjectHosts.ForAsync(folder, alone, cancel), alone);
            return LinkedWorkspaceTests.Answer(new(folder, generation, cancel));
        }
    }

    /// <summary>A Gradle script that is held as <see cref="WorkspaceImportTests.Hold"/> has it.</summary>
    private static Holding HoldGradle(string folder)
    {
        string settings = Path.Combine(folder, "settings.gradle");
        File.AppendAllText(settings, "\nnew File(settingsDir, 'daemon.txt').text = ProcessHandle.current().pid().toString()\nfor (int beat = 0; beat < 1200 && !new File(settingsDir, 'go.txt').exists(); beat++) { new File(settingsDir, 'beats.txt') << '.'; Thread.sleep(100) }\n");
        return new(Path.Combine(folder, "beats.txt"), Path.Combine(folder, "go.txt"));
    }

    private static bool IsRunning(int process)
    {
        try
        {
            using Process running = Process.GetProcessById(process);
            return !running.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>What was running writes no more. It wrote ten times a second, or once. Gradle's daemon, which ran the script and is
    /// stopped as the script heeds no cancel, is gone already: as long as it is there, so may the script be.</summary>
    private static async Task StopsAsync(Holding held)
    {
        // Killed, its last process takes a busy system a moment more to go. A build left to run writes for two minutes, so it is still told from one that ends.
        if (held.Daemon is { } daemon) await Wait.UntilAsync(() => !IsRunning(daemon), $"the build's daemon {daemon} to be gone", limit: TimeSpan.FromSeconds(10));
        System.Diagnostics.Stopwatch since = System.Diagnostics.Stopwatch.StartNew();
        int beats = held.Beats, late = 0;
        Assert.True(beats > 2);
        while (true)
        {
            await Wait.ForAsync(TimeSpan.FromSeconds(2.5), "whether a script goes on is seen by what it writes", Cancel);
            int now = held.Beats;
            if (now == beats) return;
            (late, beats) = (late + now - beats, now);
            Assert.True(since.Elapsed < TimeSpan.FromSeconds(10), $"the build wrote {late} times after it was to have stopped");
        }
    }

    /// <summary>Two real builds as they were read: the core chosen of either is built by its own wrapper and launched by the product's launcher on the JDK and class path its model gives. A
    /// build that no longer reads is worked on as it last read, saying so. A launch that was made ready before its model was replaced still runs, and once its build is unlinked it is refused
    /// with nothing started, as a new selection is; a plain name is the other's, whose own launch of then runs.</summary>
    [Fact]
    [Trait("Category", "JVM")]
    public async Task TheCoreChosenIsBuiltAndRunAsItsOwnModelSays()
    {
        int[] jdks = RealBuilds.Jdks();
        string real = PathNames.Canonical(root);
        RealBuilds.Make(real, jdks[0], jdks[1]);
        LinkedImports imports = Imports();
        RecordedRuns runs = new() { Real = new ChildProcessRunner() };
        JvmBuild builds = new(runs);
        JvmLaunch launch = new(builds);
        await LinkAsync(imports, "desktop");
        await LinkAsync(imports, "server");
        JvmOwnerKey desktop = Kept(imports, "desktop").Build!.Key, server = Kept(imports, "server").Build!.Key;
        (SelectedBuild? none, string? which) = imports.Selected(WorkSelection.OfModule(null, "core"));
        Assert.Null(none);
        Assert.Contains("2 builds have it: desktop (Gradle), server (Maven)", which, StringComparison.Ordinal);
        await WorksAsync(desktop, "desktop", "server", "classes", jdks[0], isOld: false);
        await WorksAsync(server, "server", "desktop", "compile", jdks[1], isOld: false);
        Made ofDesktop = await MadeAsync(desktop), ofServer = await MadeAsync(server);

        string pom = In("server", "pom.xml"), reads = File.ReadAllText(pom);
        File.WriteAllText(pom, reads.Replace("<module>core</module>", "<module>core</module><module>gone</module>", StringComparison.Ordinal));
        await UntilAsync(imports, "server", SliceState.Stale);
        Made old = await MadeAsync(server);
        Assert.Contains("server", old.Of.Older, StringComparison.Ordinal);
        // Maven itself does not read it now, so the program is started without a build: with the product's own command of the older model.
        ProcessResult ran = await runs.RunAsync(new DirectJvmLaunchAdapter { Jdks = JdkEnvironment.Current }.Command(old.Target, old.Launch), JvmLaunch.Ready(old.Target, old.Launch, direct: true, old.Of.Now, Cancel), null, Cancel);
        Runs(Seen(ran), "server", "desktop", jdks[1]);
        await WorksAsync(desktop, "desktop", "server", "classes", jdks[0], isOld: false);

        // Replaced by a model that reads: what was made ready of the first one is still the same launch.
        File.WriteAllText(pom, reads.Replace("</modules>", "</modules><properties><replaced>1</replaced></properties>", StringComparison.Ordinal));
        await UntilAsync(imports, "server", SliceState.Current);
        Assert.NotSame(ofServer.Of.Snapshot, (await MadeAsync(server)).Of.Snapshot);
        await LaunchedAsync(ofServer, "server", "desktop", jdks[1]);

        Assert.Null(await imports.UnlinkAsync(Kept(imports, "server"), Cancel));
        (SelectedBuild? gone, string? why) = imports.Selected(WorkSelection.OfModule(server, "core"));
        Assert.Null(gone);
        Assert.Contains("The build in server is not linked now", why, StringComparison.Ordinal);
        int[] before = Counts();
        runs.Starts.Clear();
        TargetChangedException refused = await Assert.ThrowsAsync<TargetChangedException>(() => launch.RunAsync(ofServer.Target, ofServer.Launch, null, ofServer.Of.Now, Cancel));
        Assert.Contains("The build in server is not linked now", refused.Message, StringComparison.Ordinal);
        Assert.Empty(runs.Starts);
        Assert.Equal(before, Counts());
        Assert.Equal(desktop, imports.Selected(WorkSelection.OfModule(null, "core")).Build!.Owner);
        await LaunchedAsync(ofDesktop, "desktop", "server", jdks[0]);
        Assert.NotEmpty(runs.Starts);

        int[] Counts() => [RealBuilds.Ran(real, "desktop"), RealBuilds.Ran(real, "server"), RealBuilds.Mains(real, "desktop"), RealBuilds.Mains(real, "server")];

        async Task<Made> MadeAsync(JvmOwnerKey owner)
        {
            JvmLaunchConfiguration main = new() { Name = "Main", Module = "core", MainClass = "example.Main", Owner = owner };
            SelectedBuild of = imports.Selected(WorkSelection.Of(main)).Build!;
            return new(of, await JvmTarget.ResolveAsync(of.Snapshot, main, Cancel), main);
        }

        async Task WorksAsync(JvmOwnerKey owner, string build, string other, string task, int jdk, bool isOld)
        {
            Made made = await MadeAsync(owner);
            SelectedBuild of = made.Of;
            Assert.Equal(isOld, of.Older is not null);
            (int, int) before = (RealBuilds.Ran(real, build) + 1, RealBuilds.Ran(real, other));
            ProcessResult built = await builds.RunAsync(of.Snapshot, new JvmBuildRequest(of.Snapshot.Root, "core", task, []), cancellationToken: Cancel);
            Assert.True(built.ExitCode == 0, string.Join('\n', built.Output.Select(line => line.Line)));
            Assert.Equal(before, (RealBuilds.Ran(real, build), RealBuilds.Ran(real, other)));
            await LaunchedAsync(made, build, other, jdk);
        }

        async Task LaunchedAsync(Made made, string build, string other, int jdk)
        {
            int[] before = Counts();
            int own = build == "desktop" ? 0 : 1;
            Runs(Seen(await launch.RunAsync(made.Target, made.Launch, null, made.Of.Now, Cancel)), build, other, jdk);
            before[own]++;
            before[own + 2]++;
            Assert.Equal(before, Counts());
        }

        void Runs(RealBuilds.Seen seen, string build, string other, int jdk) => RealBuilds.Is(seen, imports, real, build, other, jdk);

        static RealBuilds.Seen Seen(ProcessResult ran)
        {
            string output = string.Join('\n', ran.Output.Select(line => line.Line));
            Assert.True(ran.ExitCode == 0, output);
            return RealBuilds.Said(output);
        }
    }

    /// <summary>A launch as it was made ready: its build, what it resolved to there, and what was asked for.</summary>
    private sealed record Made(SelectedBuild Of, JvmTarget Target, JvmLaunchConfiguration Launch);

    /// <summary>The same in a window: Run and Rerun of server, whose model is replaced between, and once it is unlinked neither Rerun nor its saved run starts anything, in its own build or
    /// the other's; Run and Rerun of the other go on.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task RerunOfABuildThatWasReplacedAndUnlinkedStartsNothing() => RealBuilds.InAsync(async (real, kept) =>
    {
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(real, jdks[0], jdks[1]);
        EditorWindow window = await RealBuilds.OpenAsync(real, kept, link: true, "desktop", "server");
        try
        {
            ProjectSession session = window.Session!;
            WorkspaceSlice Server() => session.Linked.View.Slices.Single(slice => PathNames.Same(slice.Root, Path.Combine(real, "server")));
            Open("server");
            await RunsAsync(EditorActions.Run, "server", "desktop", jdks[1]);

            WorkspaceSnapshot first = Server().Snapshot!;
            string pom = Path.Combine(real, "server", "pom.xml");
            File.WriteAllText(pom, File.ReadAllText(pom).Replace("</modules>", "</modules><properties><replaced>1</replaced></properties>", StringComparison.Ordinal));
            await Wait.UntilAsync(() => Server() is { Health.State: SliceState.Current, Snapshot: { } now } && now != first, "server to be read again", () => $"{Server().Health}", Long);
            Open("desktop");
            await RunsAsync(EditorActions.Rerun, "server", "desktop", jdks[1]);

            JvmLaunchConfiguration saved = new() { Name = "Main", Module = "core", MainClass = "example.Main", Owner = RealBuilds.Owner(session.Linked, real, "server") };
            Assert.Null(await RealBuilds.UnlinkAsync(session.Linked, real, "server"));
            int[] before = Counts();
            await window.RerunAsync();
            Assert.Equal(before, Counts());
            Assert.Contains("The build in server is not linked now", window.Actions.Registry.WhyNot(EditorActions.Rerun, window.Actions.Registry.Context()), StringComparison.Ordinal);
            Assert.Contains("The build in server is not linked now", window.StatusText, StringComparison.Ordinal);
            Assert.NotEqual(0, (await session.RunAsync(saved, Cancel)).ExitCode);
            Assert.False(session.IsRunning);
            Assert.Equal(before, Counts());

            await RunsAsync(EditorActions.Run, "desktop", "server", jdks[0]);
            await RunsAsync(EditorActions.Rerun, "desktop", "server", jdks[0]);
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }

        int[] Counts() => [RealBuilds.Ran(real, "desktop"), RealBuilds.Ran(real, "server"), RealBuilds.Mains(real, "desktop"), RealBuilds.Mains(real, "server")];
        void Open(string build) => window.OpenSource(Path.Combine(real, build, "core", "src", "main", "java", "example", "Main.java"));

        // Each start is one of the build's own wrapper and one of its program, and none of the other's.
        async Task RunsAsync(string action, string build, string other, int jdk)
        {
            int[] expected = Counts();
            int own = build == "desktop" ? 0 : 1;
            expected[own]++;
            expected[own + 2]++;
            Assert.Null(window.Actions.Registry.Run(action));
            await Wait.UntilAsync(() => Counts()[own + 2] == expected[own + 2] && !window.Session!.IsRunning, $"{action} of {build} to have run",
                () => $"{window.StatusText}\n{string.Join('\n', window.BuildTool.Output)}\n{window.RunTool.Console.Text}", Long);
            Assert.Equal(expected, Counts());
            RealBuilds.Is(RealBuilds.Said(window.RunTool.Console.Text), window.Session!.Linked, real, build, other, jdk);
        }
    });
}
