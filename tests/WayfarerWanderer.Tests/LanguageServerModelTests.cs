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
        JvmLanguageClient? server = null;
        try
        {
            WorkspaceSnapshot before = (await session.RefreshAsync(root, cancel))!;
            Assert.DoesNotContain(before.Module("service")!.Classpath.Runtime, path => path.EndsWith(Library, StringComparison.Ordinal));
            server = await JvmLanguageClient.StartAsync(root, language, cancel, before);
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
            await server.ReloadModelAsync(added, cancel);
            await (language == "java" ? AgreesAsync(server, added, "service", cancel) : KotlinResolvesAsync(server, kotlinSource, expected: true, cancel));

            await File.WriteAllTextAsync(build, original, cancel);
            WorkspaceSnapshot removed = (await session.RefreshAsync(root, cancel))!;
            Assert.DoesNotContain(removed.Module("service")!.Classpath.Runtime, path => path.EndsWith(Library, StringComparison.Ordinal));
            await server.ReloadModelAsync(removed, cancel);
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

    private static string Id(WorkspaceSnapshot snapshot, string name) => snapshot.Modules.Single(module => module.Name == name).Id;

    private static string AddDependency(string fixture, string text) => fixture == "maven"
        ? text.Replace("<dependencies>",
            "<dependencies><dependency><groupId>org.apache.commons</groupId><artifactId>commons-text</artifactId><version>1.12.0</version></dependency>",
            StringComparison.Ordinal)
        : text.Replace("dependencies { implementation(project(\":library\")) }",
            "dependencies { implementation(project(\":library\")); implementation(\"org.apache.commons:commons-text:1.12.0\") }",
            StringComparison.Ordinal);

    /// <summary>Waits for JDT LS to settle on the snapshot's model of <paramref name="module"/>'s main code, failing with both sides.</summary>
    private static async Task AgreesAsync(JvmLanguageClient java, WorkspaceSnapshot snapshot, string module, CancellationToken cancel)
    {
        JvmSourceSet set = snapshot.Module(module)!.SourceSet("main")!;
        SetView wanted = FromSnapshot(snapshot, set), seen = await FromJdtAsync(java, module, cancel);
        Stopwatch clock = Stopwatch.StartNew();
        while (!wanted.Equals(seen) && clock.Elapsed < TimeSpan.FromMinutes(1))
        {
            await Wait.ForAsync(TimeSpan.FromMilliseconds(1000), "between asks of the language server", cancel);
            seen = await FromJdtAsync(java, module, cancel);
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

    private static async Task<SetView> FromJdtAsync(JvmLanguageClient java, string module, CancellationToken cancel)
    {
        const string Entries = "org.eclipse.jdt.ls.core.classpathEntries", Compliance = "org.eclipse.jdt.core.compiler.compliance";
        string project = java.ModelApplied!.Projects.Single(state => state.Name == module + ".main").Location!;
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
}
