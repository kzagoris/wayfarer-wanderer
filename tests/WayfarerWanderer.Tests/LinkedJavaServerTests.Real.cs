using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// The same asked of JDT LS itself.
public sealed partial class LinkedJavaServerTests
{
    private string[] Wrong(JvmLanguageClient java) => [.. java.Diagnostics.Where(file => file.Value.Any(problem => problem.Severity == JvmDiagnosticSeverity.Error))
        .Select(file => Path.GetRelativePath(root, file.Key).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private string Said(JvmLanguageClient java, string path) =>
        Assert.Single(Errors(java, path)).Message;

    /// <summary>The errors of a file as they are now.</summary>
    private JvmDiagnostic[] Errors(JvmLanguageClient java, string path) =>
        [.. java.Diagnostics.Where(file => PathNames.Same(file.Key, In(path))).SelectMany(file => file.Value).Where(problem => problem.Severity == JvmDiagnosticSeverity.Error)];

    /// <summary>Waits for exactly these files to have errors.</summary>
    private Task WrongAreAsync(JvmLanguageClient java, params string[] files) => Wait.UntilAsync(() => Wrong(java).SequenceEqual(files.Order(StringComparer.Ordinal)),
        "the files with errors to be " + string.Join(", ", files), () => string.Join("\n", java.Diagnostics.SelectMany(file => file.Value).Where(problem => problem.Severity == JvmDiagnosticSeverity.Error)
            .Select(problem => $"{problem.Path}: {problem.Message}").Concat(java.JavaImportProblems.Select(problem => problem.Details))), TimeSpan.FromMinutes(2));

    /// <summary>The files a name in the last line of a class is declared in.</summary>
    private async Task<string[]> DeclaredAsync(JvmLanguageClient java, string path, string name)
    {
        string[] lines = File.ReadAllLines(In(path));
        int line = Array.FindIndex(lines, text => text.Contains(name, StringComparison.Ordinal));
        return [.. (await java.DefinitionLocationsAsync(In(path), line, lines[line].IndexOf(name, StringComparison.Ordinal) + 1, Cancel))
            .Select(place => place.LocalPath is { } local ? Path.GetRelativePath(root, local).Replace('\\', '/') : place.ToString()!)];
    }

    /// <summary>A link's Lombok would be code in the server from its start. The one here is no jar, so a server that is started with it ends at once.</summary>
    [Theory(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = "JDT LS is not installed.")]
    [InlineData("stays")]
    [InlineData("untrusted")]
    [InlineData("unlinked")]
    public async Task NoServerStartsWithTheLombokOfALinkThatWentMeanwhile(string how)
    {
        Build(".", new Made("core"));
        Build("server", new Made("core", Uses: [Write("server/libs/lombok-99.0.jar", "no jar")]));
        await OpenAsync("server");
        JavaModels first = Models;
        bool isReady = false;
        first.Readying = async () =>
        {
            isReady = true;
            if (how == "untrusted") WorkspaceTrust.Decline(In("server"));
            if (how == "unlinked") Assert.Null(await imports!.UnlinkAsync(Kept("server"), Cancel));
            await Wait.UntilAsync(() => how == "stays" || !(imports!.JavaModels?.Snapshots.Count > 1), "the link to go");
        };
        Task<JvmLanguageClient> StartAsync() => JvmLanguageClient.StartAsync(root, first, Cancel, Path.Combine(state, "server"));
        try
        {
            if (how == "stays") await Assert.ThrowsAnyAsync<Exception>(StartAsync);
            else
            {
                await using JvmLanguageClient java = await StartAsync();
                Assert.Equal(["core.main"], java.ModelApplied!.Projects.Select(project => project.Name));
            }
            Assert.True(isReady);
        }
        finally { WorkspaceTrust.Forget(In("server")); }
    }

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers.")]
    public async Task EachBuildIsReadByItsOwnSettingsAndSeesAnothersOnlyWhereItSaysSo()
    {
        JvmToolchain[] jdks = [.. JdkEnvironment.Current.All().Where(jdk => jdk.Feature is >= 21 and <= 25).DistinctBy(jdk => jdk.Feature).OrderBy(jdk => jdk.Feature).Select(jdk => new JvmToolchain(jdk.Home, jdk.Feature, null))];
        Assert.SkipWhen(jdks.Length < 2, "This needs two JDKs of 21 to 25.");
        Build(".", new Made("core", 21, null, jdks[0]), new Made("app", 21, [In("server", "core", "target", "classes")], jdks[0]), new Made("other", 21, [In("repository", "core-1.jar")], jdks[0]));
        Build("server", new Made("core", 17, null, jdks[1]));
        foreach ((string at, string member) in new[] { ("core", "opened"), ("server/core", "linked") })
        {
            Write(at + "/src/p/Util.java", $"package p;\n\npublic class Util {{\n    public static int {member};\n}}\n");
            Write(at + "/src/p/Uses.java", "package p;\n\nclass Uses {\n    int a = Util.opened;\n    int b = Util.linked;\n}\n");
            Write(at + "/src/p/Newer.java", "package p;\n\nclass Newer {\n    static String of(Object o) {\n        return switch (o) { case String s -> s; default -> \"\"; };\n    }\n}\n");
        }
        foreach (string at in new[] { "app", "other" }) Write(at + "/src/a/Refs.java", "package a;\n\nclass Refs {\n    int n = p.Util.linked;\n}\n");
        Write("server/core/src/p/Late.java", "package p;\n\nclass Late {\n    m.More more;\n}\n");
        Write("server/more/src/m/More.java", "package m;\n\npublic class More { }\n");

        await OpenAsync("server");
        await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, Models, Cancel, state);
        await java.WaitUntilReadyAsync(Cancel);
        Assert.True(java.BundleProblem is null, java.BundleProblem);
        Assert.Empty(java.JavaImportProblems);
        Assert.Equal(["app.main", "core.main", "core.main@server", "other.main"], java.ModelApplied!.Projects.Select(project => project.Name).Order(StringComparer.Ordinal));
        Assert.NotEqual(java.ModelApplied.Projects.Single(project => project.Name == "core.main").Jdk, java.ModelApplied.Projects.Single(project => project.Name == "core.main@server").Jdk);
        // Each core has its own Util; what Java 21 brought is an error at level 17 alone; and equal coordinates make no dependency.
        await WrongAreAsync(java, "core/src/p/Uses.java", "server/core/src/p/Uses.java", "server/core/src/p/Newer.java", "server/core/src/p/Late.java", "other/src/a/Refs.java");
        Assert.StartsWith("linked ", Said(java, "core/src/p/Uses.java"), StringComparison.Ordinal);
        Assert.StartsWith("opened ", Said(java, "server/core/src/p/Uses.java"), StringComparison.Ordinal);
        Assert.Equal(["core/src/p/Util.java"], await DeclaredAsync(java, "core/src/p/Uses.java", "Util"));
        Assert.Equal(["server/core/src/p/Util.java"], await DeclaredAsync(java, "server/core/src/p/Uses.java", "Util"));
        Assert.Equal(["server/core/src/p/Util.java"], await DeclaredAsync(java, "app/src/a/Refs.java", "Util"));
        Assert.Empty(await DeclaredAsync(java, "other/src/a/Refs.java", "Util"));

        // Read again in vain it is as it was; read again with another module, only that build is another.
        long revision = java.ModelApplied.Revision;
        builds.Failing = In("server");
        await imports!.ReloadAsync(Kept("server"), Cancel);
        await Wait.UntilAsync(() => Slice("server")!.Health.State != SliceState.Current, "the reload to have failed");
        await java.ReloadModelAsync(Models, Cancel);
        Assert.Equal(revision, java.ModelApplied.Revision);
        builds.Failing = null;
        Build("server", new Made("core", 17, [In("server", "more", "target", "classes")], jdks[1]), new Made("more", 17, null, jdks[1]));
        WorkspaceSnapshot before = Slice("server")!.Snapshot!;
        await imports.ReloadAsync(Kept("server"), Cancel);
        await Wait.UntilAsync(() => !ReferenceEquals(Slice("server")!.Snapshot, before), "the reload");
        await java.ReloadModelAsync(Models, Cancel);
        // What was made is counted as changed too: beside it, only the core that uses it.
        Assert.Equal((1, 2, 0), (java.ModelApplied.Created, java.ModelApplied.Changed, java.ModelApplied.Removed));
        await WrongAreAsync(java, "core/src/p/Uses.java", "server/core/src/p/Uses.java", "server/core/src/p/Newer.java", "other/src/a/Refs.java");
        Assert.Equal(["server/more/src/m/More.java"], await DeclaredAsync(java, "server/core/src/p/Late.java", "More"));
        Assert.Equal(["core/src/p/Util.java"], await DeclaredAsync(java, "core/src/p/Uses.java", "Util"));

        // Unlinked, its projects and problems are gone, and the others stand as they were; what used its classes has them no more.
        Assert.Null(await imports.UnlinkAsync(Kept("server"), Cancel));
        await java.ReloadModelAsync(imports.Snapshot!, Cancel);
        Assert.Equal((0, 2), (java.ModelApplied.Created, java.ModelApplied.Removed));
        await WrongAreAsync(java, "core/src/p/Uses.java", "app/src/a/Refs.java", "other/src/a/Refs.java");
        Assert.Equal(["core/src/p/Util.java"], await DeclaredAsync(java, "core/src/p/Uses.java", "Util"));
        Assert.Empty(await DeclaredAsync(java, "app/src/a/Refs.java", "Util"));
    }

    /// <summary>Two Maven builds that have a Kotlin file of one name, imported and compiled by their own wrappers: each one's Java has its own function and not the other's.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers.")]
    public async Task JavaOfEachBuildSeesItsOwnKotlinOfOneName()
    {
        foreach ((string at, string member) in new[] { (".", "opened"), ("server", "linked") })
        {
            JvmFixtures.Copy("maven", In(at));
            File.AppendAllText(In(at, "library/src/main/kotlin/example/Greeting.kt"), $"\nfun {member}() = 1\n");
            Write(at + "/service/src/main/java/example/Uses.java", "package example;\n\nclass Uses {\n    int a = GreetingKt.opened();\n    int b = GreetingKt.linked();\n}\n");
        }
        imports = new(root, () => new ProjectHostImporter(), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1));
        try
        {
            await imports.OpenAsync(Cancel);
            Assert.Null((await imports.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => Slice("server")?.Snapshot is not null, "server to be read", limit: TimeSpan.FromMinutes(3));
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, Models, Cancel, state);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            await using JvmLanguageSession session = new(root, "", Cache, (_, _) => Task.FromResult(java), language => language == "java" ? java : null, _ => null);
            Refresh(session, java);
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromMinutes(5) * TestRun.TimeScale, Cancel);
            Assert.Empty(reported);
            const string Own = "service/src/main/java/example/Uses.java", Linked = "server/" + Own;
            // Both files have errors before the classes are there too: every name of Kotlin's is unknown then.
            await Wait.UntilAsync(() => new[] { Own, Linked }.All(path => Errors(java, path).Length == 1), "each file to have the other build's function alone unknown",
                () => string.Join("\n", new[] { Own, Linked }.SelectMany(path => Errors(java, path)).Select(problem => problem.Message)), TimeSpan.FromMinutes(2));
            await WrongAreAsync(java, Own, Linked);
            Assert.Contains("linked()", Said(java, Own), StringComparison.Ordinal);
            Assert.Contains("opened()", Said(java, Linked), StringComparison.Ordinal);
            string[] Classes(string under) => Directory.Exists(Path.Combine(Cache, under)) ? [.. Directory.EnumerateFiles(Path.Combine(Cache, under), "GreetingKt.class", SearchOption.AllDirectories)] : [];
            string own = Assert.Single(Classes("kotlin-classes"));
            Assert.Single(Classes("linked-classes"));
            DateTime made = File.GetCreationTimeUtc(own);

            Assert.Null(await imports.UnlinkAsync(imports.Links.Single(), Cancel));
            await java.ReloadModelAsync(imports.Snapshot!, Cancel);
            Refresh(session, java);
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, Cancel);
            await WrongAreAsync(java, Own);
            Assert.Contains("linked()", Said(java, Own), StringComparison.Ordinal);
            Assert.Equal((own, made), (Assert.Single(Classes("kotlin-classes")), File.GetCreationTimeUtc(own)));
            Assert.Empty(Classes("linked-classes"));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            await ProjectHosts.ReleaseAsync(In("server"));
        }
    }
}
