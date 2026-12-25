using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// The snapshot and both language servers agree on what a module sees: a dependency added to the build reaches the
/// snapshot, JDT LS's effective classpath and the Kotlin server's resolution, and leaves all three when removed. JDT LS
/// is compared on its own model (libraries, the modules on the classpath, source roots and language level); the Kotlin
/// server exposes no model query, so it is compared by what it resolves.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LanguageServerModelTests
{
    private const string Library = "commons-text-1.12.0.jar";
    private const string ProbeLine = "fun probeWords() = org.apache.commons.text.WordUtils.capitalize(\"a\")";
    private const string ProbePrefix = "fun probeWords() = org.apache.commons.text.";

    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to compare their model with the snapshot.")]
    // The dependency goes on the Kotlin module; service, a Java module, sees it through that module.
    [InlineData("maven", "java")]
    [InlineData("gradle", "java")]
    [InlineData("maven", "kotlin")]
    [InlineData("gradle", "kotlin")]
    public async Task ADependencyAddedAndRemovedReachesTheSnapshotAndTheServer(string fixture, string language)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string kotlinModule, string buildFile, string kotlinFile) = fixture == "maven"
            ? ("library", "library/pom.xml", "library/src/main/kotlin/example/Greeting.kt")
            : ("app", "app/build.gradle.kts", "app/src/main/kotlin/example/Main.kt");
        string root = WorkspaceImportTests.Copy(fixture);
        WorkspaceTrust.Trust(root);
        string build = Path.Combine(root, buildFile);
        string original = await File.ReadAllTextAsync(build, cancel);
        string kotlinSource = Path.Combine(root, kotlinFile);
        await File.AppendAllTextAsync(kotlinSource, Environment.NewLine + ProbeLine + Environment.NewLine, cancel);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        await using KotlinOfSession kotlin = new(root, session);
        JvmLanguageClient? server = null;
        try
        {
            WorkspaceSnapshot before = (await session.RefreshAsync(root, cancel))!;
            Assert.DoesNotContain(before.Module("service")!.Classpath.Runtime, path => path.EndsWith(Library, StringComparison.Ordinal));
            server = language == "kotlin" ? await kotlin.StartAsync(null, cancel) : await JvmLanguageClient.StartAsync(root, language, cancel, before);
            if (language == "java")
            {
                await server.WaitUntilReadyAsync(cancel);
                await AgreesAsync(server, before, "service", cancel);
            }
            else
            {
                await server.NotifyAsync("textDocument/didOpen", new
                {
                    textDocument = new { uri = new Uri(kotlinSource).AbsoluteUri, languageId = "kotlin", version = 1, text = await File.ReadAllTextAsync(kotlinSource, cancel) }
                }, cancel);
                await KotlinResolvesAsync(server, kotlinSource, expected: false, cancel);
            }

            await File.WriteAllTextAsync(build, AddDependency(fixture, original), cancel);
            WorkspaceSnapshot added = (await session.RefreshAsync(root, cancel))!;
            Assert.Contains(added.Module(Id(added, kotlinModule))!.Classpath.Compile, path => path.EndsWith(Library, StringComparison.Ordinal));
            Assert.Contains(added.Module("service")!.Classpath.Runtime, path => path.EndsWith(Library, StringComparison.Ordinal));
            await (language == "kotlin" ? kotlin.ReloadAsync(server, added, cancel) : server.ReloadModelAsync(added, cancel));
            await (language == "java" ? AgreesAsync(server, added, "service", cancel) : KotlinResolvesAsync(server, kotlinSource, expected: true, cancel));

            await File.WriteAllTextAsync(build, original, cancel);
            WorkspaceSnapshot removed = (await session.RefreshAsync(root, cancel))!;
            Assert.DoesNotContain(removed.Module("service")!.Classpath.Runtime, path => path.EndsWith(Library, StringComparison.Ordinal));
            await (language == "kotlin" ? kotlin.ReloadAsync(server, removed, cancel) : server.ReloadModelAsync(removed, cancel));
            await (language == "java" ? AgreesAsync(server, removed, "service", cancel) : KotlinResolvesAsync(server, kotlinSource, expected: false, cancel));
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    /// <summary>In each scope of an imported build the Java server resolves what the build gives the set and has an error for
    /// what it does not, on the line that asks for it; and a source the build writes is there once it is written.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to compare their model with the snapshot.")]
    public async Task TheJavaServerResolvesWhatEachScopeHasAndNoMore()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle");
        WorkspaceImportTests.WriteScopedGradle(root);
        const string Tests = "org.apache.commons.text.WordUtils", Private = "org.apache.commons.lang3.StringUtils", Integration = "org.junit.Assert",
            Newer = "java.util.SequencedCollection<String>";
        string Write(string set, string name, params string[] types)
        {
            string file = Path.Combine(root, "library", "src", set, "java", "example", name + ".java");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"package example;\n\npublic class {name} {{\n{string.Concat(types.Select((type, at) => $"    {type} f{at};\n"))}}}\n");
            return file;
        }
        // The first field is on line 4.
        string main = Write("main", "MainUses", "tools.Tool", "Greeting", "Version", Tests, Private, Integration, Newer, "TestUses");
        Write("test", "TestUses", "tools.Tool", "MainUses", "Version", Tests, Private, Newer, Integration, "IntegrationUses");
        Write("integration", "IntegrationUses", "tools.Tool", "MainUses", Integration, Newer, Tests, Private, "TestUses");
        string[] forbidden = ["IntegrationUses:10", "IntegrationUses:8", "IntegrationUses:9", "MainUses:10", "MainUses:11", "MainUses:7", "MainUses:8", "MainUses:9", "TestUses:10", "TestUses:11"];
        WorkspaceTrust.Trust(root);
        JvmLanguageClient? java = null;
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            await java.WaitUntilReadyAsync(cancel);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            await ErrsAsync(java, [.. forbidden, "MainUses:6", "TestUses:6"]);
            Assert.EndsWith("Tool.java", Assert.Single(await java.DefinitionLocationsAsync(main, 3, 10, cancel)).LocalPath, StringComparison.Ordinal);

            ProcessResult written = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "library", "writeVersion", []), cancellationToken: cancel);
            Assert.True(written.ExitCode == 0, string.Join("\n", written.Output.Select(line => line.Line)));
            await java.TakeGeneratedSourcesAsync(cancel);
            await ErrsAsync(java, forbidden);
        }
        finally
        {
            if (java is not null) await java.DisposeAsync();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    /// <summary>Waits for the Java server's errors to be on exactly these lines, each <c>File:line</c>.</summary>
    private static Task ErrsAsync(JvmLanguageClient java, string[] expected)
    {
        IEnumerable<JvmDiagnostic> Errors() => java.Diagnostics.SelectMany(file => file.Value).Where(problem => problem.Severity == JvmDiagnosticSeverity.Error);
        string[] sorted = [.. expected.Order(StringComparer.Ordinal)];
        return Wait.UntilAsync(() => Errors().Select(problem => $"{Path.GetFileNameWithoutExtension(problem.Path)}:{problem.StartLine + 1}").Distinct().Order(StringComparer.Ordinal).SequenceEqual(sorted),
            "the errors to be at " + string.Join(", ", sorted),
            () => string.Join("\n", Errors().Select(problem => $"{Path.GetFileName(problem.Path)}:{problem.StartLine + 1}: {problem.Message}").Order(StringComparer.Ordinal)), TimeSpan.FromMinutes(2));
    }

    /// <summary>Of a library for tests alone the Kotlin server completes in the tests, and not in the main code beside them.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to compare their model with the snapshot.")]
    public async Task TheKotlinServerKeepsATestLibraryToTheTests()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle");
        WorkspaceImportTests.WriteScopedGradle(root);
        string main = Path.Combine(root, "app", "src", "main", "kotlin", "example", "Main.kt"), test = Path.Combine(root, "app", "src", "test", "kotlin", "example", "Probe.kt");
        await File.AppendAllTextAsync(main, Environment.NewLine + ProbeLine + Environment.NewLine, cancel);
        Directory.CreateDirectory(Path.GetDirectoryName(test)!);
        await File.WriteAllTextAsync(test, "package example.probe\n\n" + ProbeLine + "\n", cancel);
        WorkspaceTrust.Trust(root);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        await using KotlinOfSession starts = new(root, session);
        JvmLanguageClient? kotlin = null;
        try
        {
            Assert.NotNull(await session.RefreshAsync(root, cancel));
            kotlin = await starts.StartAsync(null, cancel);
            foreach (string file in new[] { main, test })
                await kotlin.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri = new Uri(file).AbsoluteUri, languageId = "kotlin", version = 1, text = await File.ReadAllTextAsync(file, cancel) } }, cancel);
            // Once the tests resolve it the import is done, and its absence from the main code is no server still at work.
            await KotlinResolvesAsync(kotlin, test, expected: true, cancel);
            await KotlinResolvesAsync(kotlin, main, expected: false, cancel);
        }
        finally
        {
            if (kotlin is not null) await kotlin.DisposeAsync();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    private static string Id(WorkspaceSnapshot snapshot, string name) => snapshot.Modules.Single(module => module.Name == name).Id;

    private static string AddDependency(string fixture, string text) => fixture == "maven"
        ? text.Replace("<dependencies>",
            "<dependencies><dependency><groupId>org.apache.commons</groupId><artifactId>commons-text</artifactId><version>1.12.0</version></dependency>",
            StringComparison.Ordinal)
        : text.Replace("dependencies { implementation(project(\":library\")) }",
            "dependencies { implementation(project(\":library\")); implementation(\"org.apache.commons:commons-text:1.12.0\") }",
            StringComparison.Ordinal);

    /// <summary>Waits for JDT LS to settle on the snapshot's model of <paramref name="module"/>'s main code, failing with both sides.</summary>
    private static async Task AgreesAsync(JvmLanguageClient java, WorkspaceSnapshot snapshot, string module, CancellationToken cancel, string of = "")
    {
        JvmSourceSet set = snapshot.Module(module)!.SourceSet("main")!;
        SetView wanted = FromSnapshot(snapshot, set), seen = await FromJdtAsync(java, module, cancel, of);
        Stopwatch clock = Stopwatch.StartNew();
        while (!wanted.Equals(seen) && clock.Elapsed < TimeSpan.FromMinutes(1))
        {
            await Wait.ForAsync(TimeSpan.FromMilliseconds(1000), "between asks of the language server", cancel);
            seen = await FromJdtAsync(java, module, cancel, of);
        }
        Assert.True(wanted.Equals(seen), $"JDT LS and the snapshot differ on {module}:\n{wanted.Difference(seen)}");
    }

    /// <summary>JDT LS keeps one classpath for compiling and running alike, so it is compared with the union of the set's
    /// two: Gradle's compile-only API jars (annotations a library compiles against) are on the first and not the second.</summary>
    private static SetView FromSnapshot(WorkspaceSnapshot snapshot, JvmSourceSet set)
    {
        JvmClasspathEntry[] entries = [.. set.CompileClasspath, .. set.RuntimeClasspath];
        // A set of Kotlin alone has no project: its classes are the bridge's to give.
        string[] java = [.. snapshot.Modules.SelectMany(module => module.SourceSets).Where(HasJava).Select(other => other.Id)];
        return new(Sorted(entries.Where(entry => entry.ModuleRef is null && entry.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Path)),
            Sorted(entries.Select(entry => entry.ModuleRef).OfType<string>().Where(id => id != set.Id && java.Contains(id)).Select(id => id.Trim(':').Split(':')[0])),
            Sorted(set.Roots.Where(root => root.Kind == JvmSourceKind.MainJava && Directory.Exists(root.Path)).Select(root => root.Path)), set.Compiler!.Level);
    }

    private static bool HasJava(JvmSourceSet set) =>
        set.Roots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava && Directory.Exists(root.Path));

    private static async Task<SetView> FromJdtAsync(JvmLanguageClient java, string module, CancellationToken cancel, string of = "")
    {
        const string Entries = "org.eclipse.jdt.ls.core.classpathEntries", Compliance = "org.eclipse.jdt.core.compiler.compliance";
        string project = java.ModelApplied!.Projects.Single(state => state.Name == module + ".main" + of).Location!;
        JsonElement settings = await java.RequestAsync("workspace/executeCommand", new
        {
            command = "java.project.getSettings",
            arguments = new object[] { new Uri(project).AbsoluteUri, new[] { Entries, Compliance } },
        }, cancel);
        // Eclipse's IClasspathEntry kinds.
        const int Library = 1, Project = 2, Source = 3;
        ILookup<int, string> paths = settings.GetProperty(Entries).EnumerateArray()
            .ToLookup(entry => entry.GetProperty("kind").GetInt32(), entry => entry.GetProperty("path").GetString()!);
        return new(Sorted(paths[Library]), Sorted(paths[Project].Select(path => Path.GetFileName(path).Split('.')[0])), Sorted(paths[Source]),
            int.TryParse(settings.GetProperty(Compliance).GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int level) ? level : null);
    }

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static async Task KotlinResolvesAsync(JvmLanguageClient kotlin, string source, bool expected, CancellationToken cancel)
    {
        string[] lines = await File.ReadAllLinesAsync(source, cancel);
        int line = Array.FindIndex(lines, text => text.StartsWith(ProbeLine, StringComparison.Ordinal));
        var request = new { textDocument = new { uri = new Uri(source).AbsoluteUri }, position = new { line, character = ProbePrefix.Length } };
        Stopwatch clock = Stopwatch.StartNew();
        int agreeing = 0;
        while (clock.Elapsed < TimeSpan.FromMinutes(5))
        {
            bool resolves = JvmMeasurementTests.Labels(await kotlin.RequestAsync("textDocument/completion", request, cancel))
                .Any(label => label.StartsWith("WordUtils", StringComparison.Ordinal));
            // Absence is only believed once it holds for a few seconds after the reload.
            agreeing = resolves == expected ? agreeing + 1 : 0;
            if (agreeing >= (expected ? 1 : 5))
            {
                return;
            }
            await Wait.ForAsync(TimeSpan.FromMilliseconds(1000), "between asks of the language server", cancel);
        }
        Assert.Fail(expected ? "The Kotlin server never resolved org.apache.commons.text.WordUtils after the dependency was added."
            : "The Kotlin server still resolved org.apache.commons.text.WordUtils after the dependency was removed.");
    }

    private sealed record SetView(string[] Jars, string[] Modules, string[] Roots, int? Level)
    {
        public bool Equals(SetView? other) => other is not null && Jars.SequenceEqual(other.Jars, StringComparer.OrdinalIgnoreCase)
            && Modules.SequenceEqual(other.Modules) && Roots.SequenceEqual(other.Roots, StringComparer.OrdinalIgnoreCase) && Level == other.Level;

        public override int GetHashCode() => Level.GetHashCode();

        public string Difference(SetView seen) => string.Join("\n", Side("jars", Jars, seen.Jars), Side("modules", Modules, seen.Modules),
            Side("source roots", Roots, seen.Roots), $"language level: snapshot {Level}, JDT LS {seen.Level}");

        private static string Side(string what, string[] snapshot, string[] jdt) =>
            $"{what}: only in the snapshot [{string.Join(", ", snapshot.Except(jdt, StringComparer.OrdinalIgnoreCase))}], " +
            $"only in JDT LS [{string.Join(", ", jdt.Except(snapshot, StringComparer.OrdinalIgnoreCase))}]";
    }

    /// <summary>Two real builds linked, each with a core: the one Java server has of either what its own model says, on its JDK and at its level, and a library that one of them has on
    /// that one alone. A build that no longer reads stays as it last read, and once unlinked is gone, the other as it was.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to compare their model with the snapshot.")]
    public Task TheJavaServerHasTheCoreOfEachLinkedBuildAsItsModelSays() => RealBuilds.InAsync(async (root, state) =>
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(root, jdks[0], jdks[1]);
        File.AppendAllText(Path.Combine(root, "desktop", "core", "build.gradle"), "\ndependencies { implementation 'org.apache.commons:commons-text:1.12.0' }\n");
        await using LinkedImports imports = new(root, () => new ProjectHostImporter(), Path.Combine(state, WorkspaceModelCache.FileName));
        WorkspaceSlice? Found(string build) => imports.View.Slices.SingleOrDefault(slice => Passenger.Core.PathNames.Same(slice.Root, Path.Combine(root, build)));
        WorkspaceSlice Slice(string build) => Found(build)!;
        foreach (string build in new[] { "desktop", "server" })
        {
            Assert.Null((await imports.LinkAsync(Path.Combine(root, build), null, cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => Found(build)?.Health.State == SliceState.Current, build + " to be read", () => $"{Found(build)?.Health}", TimeSpan.FromMinutes(3));
        }
        Assert.Null(await imports.OpenAsync(cancel));
        await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, imports.JavaModels!, cancel, state);
        await java.WaitUntilReadyAsync(cancel);
        Assert.True(java.BundleProblem is null, java.BundleProblem);
        await BothAsync();
        SetView desktop = FromSnapshot(Slice("desktop").Snapshot!, Slice("desktop").Snapshot!.Module("core")!.SourceSet("main")!), server = FromSnapshot(Slice("server").Snapshot!, Slice("server").Snapshot!.Module("core")!.SourceSet("main")!);
        Assert.Contains(desktop.Jars, jar => jar.EndsWith(Library, StringComparison.Ordinal));
        Assert.DoesNotContain(server.Jars, jar => jar.EndsWith(Library, StringComparison.Ordinal));
        Assert.Equal((jdks[0], 17), (desktop.Level, server.Level));

        // It no longer reads: what the server has of it is what was last read.
        WorkspaceSnapshot last = Slice("server").Snapshot!;
        string pom = Path.Combine(root, "server", "pom.xml");
        File.WriteAllText(pom, File.ReadAllText(pom).Replace("<module>core</module>", "<module>core</module><module>gone</module>", StringComparison.Ordinal));
        await Wait.UntilAsync(() => Slice("server").Health.State == SliceState.Stale, "server to be stale", () => $"{Slice("server").Health}", TimeSpan.FromMinutes(2));
        Assert.Same(last, Slice("server").Snapshot);
        await java.ReloadModelAsync(imports.JavaModels!, cancel);
        await BothAsync();

        Assert.Null(await RealBuilds.UnlinkAsync(imports, root, "server"));
        await java.ReloadModelAsync(imports.JavaModels!, cancel);
        Assert.DoesNotContain(java.ModelApplied!.Projects, project => project.Name.EndsWith("@server", StringComparison.Ordinal));
        await AgreesAsync(java, Slice("desktop").Snapshot!, "core", cancel, "@desktop");

        async Task BothAsync()
        {
            await AgreesAsync(java, Slice("desktop").Snapshot!, "core", cancel, "@desktop");
            await AgreesAsync(java, Slice("server").Snapshot!, "core", cancel, "@server");
            foreach ((string build, int jdk) in new[] { ("desktop", jdks[0]), ("server", jdks[1]) })
                Assert.Contains(jdk.ToString(CultureInfo.InvariantCulture), java.ModelApplied!.Projects.Single(project => project.Name == "core.main@" + build).Jdk, StringComparison.Ordinal);
        }
    });
}
