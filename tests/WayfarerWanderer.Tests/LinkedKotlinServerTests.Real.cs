using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// The same asked of the installed Kotlin server.
public sealed partial class LinkedKotlinServerTests
{
    /// <summary>More than its first look through a project may take, which its problems wait for (<see cref="KotlinServerInstall.FirstLook"/>).</summary>
    private static readonly TimeSpan LongestOfReal = TimeSpan.FromSeconds(150);

    /// <summary>Kotlin's version, and a line that is wrong wherever its file is known.</summary>
    private const string Kotlin = "2.4.20", Wrong = "private val sure: Int = \"text\"\n";

    private readonly RealBuilds real = new();

    private static string Stored(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository", "org", "jetbrains", "kotlin", name, Kotlin, $"{name}-{Kotlin}.jar");

    private sealed record RealModule(string Name, JvmKotlinSettings Settings, params string[] Uses);

    /// <summary>Builds of modules with a JDK and Kotlin's library, which are on disk.</summary>
    private sealed class RealBuilds : IWorkspaceImporter
    {
        private static readonly JvmToolchain Jdk = new(JdkEnvironment.Current.FindTooling().Home, 21, null);

        public ConcurrentDictionary<string, RealModule[]> Modules { get; } = new(PathNames.Comparer);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            RealModule[] modules = Modules[LinkAdmission.Folder(workspaceRoot)];
            WorkspaceSnapshot made = LinkedWorkspaceTests.Answer(new(workspaceRoot, generation, cancellationToken), modules: [.. modules.Select(module => module.Name)]).Snapshot;
            return Task.FromResult(new WorkspaceCandidate(made with { Modules = [.. made.Modules.Zip(modules, By)] }));
        }

        private static JvmModule By(JvmModule module, RealModule by)
        {
            JvmClasspathEntry[] uses = [new(Stored("kotlin-stdlib"), $"org.jetbrains.kotlin:kotlin-stdlib:{Kotlin}", null), .. by.Uses.Select(use => new JvmClasspathEntry(use, "g:core:1", null))];
            JvmSourceSet main = module.SourceSets[0] with
            {
                Roots = [new(Path.Combine(module.Root, "src"), JvmSourceKind.MainKotlin)], Outputs = [Path.Combine(module.Root, "target", "classes")], CompileClasspath = uses, RuntimeClasspath = uses,
            };
            return module with { ImportToolchain = Jdk, CompileToolchain = Jdk, RuntimeToolchain = Jdk, SourceSets = [main], Compilations = [UnlinkedKotlinModelTests.Compile(main, by.Settings)] };
        }
    }

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(path))!);
        File.WriteAllText(In(path), text);
    }

    /// <summary>A build in a folder, whose core has a member of its own, what asks for those of two builds, and a file for each option that tells one build's from another's.</summary>
    private void RealBuild(string folder, string member, params RealModule[] modules)
    {
        Write(folder + "/pom.xml", "<project/>");
        real.Modules[LinkAdmission.Folder(In(folder))] = modules;
        Write(folder + "/core/src/p/Util.kt", $"package p\n\nobject Util {{\n    val {member} = 1\n}}\n");
        Write(folder + "/core/src/p/Uses.kt", $"package p\n\nval opened = Util.opened\nval linked = Util.linked\n{Wrong}");
        // The all-open plugin opens the class; a record needs a JVM of 16; a guard needs Kotlin 2.2.
        Write(folder + "/core/src/p/Plugin.kt", $"package p\n\nannotation class Open\n@Open class Shape\nclass Round : Shape()\n{Wrong}");
        Write(folder + "/core/src/p/Target.kt", $"package p\n\n@JvmRecord\ndata class Point(val x: Int)\n{Wrong}");
        Write(folder + "/core/src/p/Language.kt", $"package p\n\nfun size(of: Any) = when (of) {{\n    is String if of.length > 1 -> 1\n    else -> 2\n}}\n{Wrong}");
    }

    private async Task<string> ErrorsAsync(string file)
    {
        try
        {
            return await client!.PullDiagnosticsAsync(In(file), Cancel).WaitAsync(LongestOfReal, Cancel) is { } said
                ? $"{file}: {string.Join(", ", KotlinCutoverServerTests.ErrorsOf(said).Select(one => $"{one.Line} {one.Code}"))}" : file + ": not said";
        }
        catch (KotlinAnswerNotCurrentException) { return file + ": not yet"; }
    }

    /// <summary>Waits for the errors of files to be exactly these: a file and its errors each.</summary>
    private async Task SeenAsync(params string[] all)
    {
        string[] now = [];
        long began = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(began) < LongestOfReal)
        {
            now = new string[all.Length];
            for (int at = 0; at < all.Length; at++) now[at] = await ErrorsAsync(all[at].Split(": ")[0]);
            if (now.SequenceEqual(all)) return;
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "between asks of the language server", Cancel);
        }
        Assert.Fail($"{string.Join('\n', now.Except(all))}\nand not\n{string.Join('\n', all.Except(now))}\n{Session.KotlinState}");
    }

    /// <summary>Where a word of a text is, a letter into it.</summary>
    private (int Line, int Column) Place(string file, string text, string word)
    {
        string[] lines = File.ReadAllLines(In(file));
        int line = Array.FindIndex(lines, one => one.Contains(text, StringComparison.Ordinal));
        return (line, lines[line].IndexOf(text, StringComparison.Ordinal) + text.IndexOf(word, StringComparison.Ordinal) + 1);
    }

    /// <summary>The files a word of a text is declared in.</summary>
    private async Task<string> RealDeclaredAsync(string file, string text, string word)
    {
        (int line, int column) = Place(file, text, word);
        return string.Join(' ', (await client!.DefinitionLocationsAsync(In(file), line, column, Cancel).WaitAsync(LongestOfReal, Cancel))
            .Select(place => place.LocalPath is { } local ? Path.GetRelativePath(root, local).Replace('\\', '/') : place.Uri).Distinct());
    }

    /// <summary>Which of all builds' members are offered after <c>Util.</c> in a text.</summary>
    private async Task<string> OfferedAsync(string file, string text)
    {
        (int line, int column) = Place(file, text, "Util.");
        string[] labels = [.. JvmMeasurementTests.Labels(await client!.RequestAsync("textDocument/completion",
            new { textDocument = new { uri = new Uri(In(file)).AbsoluteUri }, position = new { line, character = column - 1 + "Util.".Length } }, Cancel).WaitAsync(LongestOfReal, Cancel))];
        return string.Join(' ', new[] { "opened", "linked", "other" }.Where(member => labels.Any(label => label.StartsWith(member, StringComparison.Ordinal))));
    }

    /// <summary>Two builds with a core each and a third to go: each is read by its own options and has its own classes; one has another's only where it says so; and with a build gone, as the
    /// model with it is in the file or as the server reads that, the same server answers of the others as before.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the Kotlin server.")]
    public async Task TheInstalledServerKeepsTheBuildsApart()
    {
        string library = Stored("kotlin-stdlib"), plugin = Stored("kotlin-allopen-compiler-plugin-embeddable"), jar = In("repository", "core-1.jar");
        Assert.SkipUnless(File.Exists(library) && File.Exists(plugin), $"This needs Kotlin's library and its all-open plugin, both {Kotlin}, in Maven's repository.");
        JvmKotlinSettings newer = new() { PluginVersion = Kotlin, JvmTarget = "17", LanguageVersion = "2.3", ApiVersion = "2.3" },
            older = new() { PluginVersion = Kotlin, JvmTarget = "11", LanguageVersion = "2.1", ApiVersion = "2.1", PluginClasspath = [plugin], PluginOptions = [new("org.jetbrains.kotlin.allopen", "annotation", "p.Open")] };
        Directory.CreateDirectory(In("repository"));
        using (ZipArchive made = ZipFile.Open(jar, ZipArchiveMode.Create)) made.CreateEntry("META-INF/");
        RealBuild(".", "opened", new RealModule("core", older), new("app", newer, In("server", "core", "target", "classes")), new("other", newer, jar));
        foreach (string at in new[] { "app", "other" }) Write(at + "/src/a/Refs.kt", $"package a\n\nval n = p.Util.linked\n{Wrong}");
        RealBuild("server", "linked", new RealModule("core", newer));
        RealBuild("tools", "other", new RealModule("core", newer));

        imports = new(root, () => real, Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1));
        await imports.OpenAsync(Cancel);
        await LinkAsync("server");
        await LinkAsync("tools");
        kotlin = new(root, imports.Own, null, new(Parent: Exports), imports);
        client = await kotlin.StartAsync(state, Cancel).WaitAsync(TimeSpan.FromMinutes(3) * TestRun.TimeScale, Cancel);
        int process = client.ServerProcessId!.Value;
        string[] files = [.. new[] { "", "server/" }.SelectMany(build => new[] { "Uses", "Plugin", "Target", "Language" }.Select(name => $"{build}core/src/p/{name}.kt")), "tools/core/src/p/Uses.kt", "app/src/a/Refs.kt", "other/src/a/Refs.kt"];
        foreach (string file in files)
            await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri = new Uri(In(file)).AbsoluteUri, languageId = "kotlin", version = 1, text = await File.ReadAllTextAsync(In(file), Cancel) } }, Cancel);

        const string unknown = KotlinExportProjects.Unknown, wrong = KotlinExportProjects.WrongType, record = "JVM_RECORDS_ILLEGAL_BYTECODE_TARGET";
        string[] opened = [$"core/src/p/Uses.kt: 4 {unknown}, 5 {wrong}", $"core/src/p/Plugin.kt: 6 {wrong}", $"core/src/p/Target.kt: 3 {record}, 5 {wrong}", $"core/src/p/Language.kt: 4 UNSUPPORTED_FEATURE, 7 {wrong}"];
        string linked = $"server/core/src/p/Uses.kt: 3 {unknown}, 5 {wrong}";
        await SeenAsync([.. opened, linked, $"server/core/src/p/Plugin.kt: 5 {KotlinExportProjects.Final}, 6 {wrong}", $"server/core/src/p/Target.kt: 5 {wrong}", $"server/core/src/p/Language.kt: 7 {wrong}",
            $"tools/core/src/p/Uses.kt: 3 {unknown}, 4 {unknown}, 5 {wrong}", $"app/src/a/Refs.kt: 4 {wrong}", $"other/src/a/Refs.kt: 3 {unknown}, 4 {wrong}"]);
        // Equal package and class names, and a dependency between builds: each has its own, by the same request.
        async Task HasOwnAsync()
        {
            Assert.Equal("core/src/p/Util.kt", await RealDeclaredAsync("core/src/p/Uses.kt", "Util.opened", "Util"));
            Assert.Equal("opened", await OfferedAsync("core/src/p/Uses.kt", "Util.opened"));
        }
        await HasOwnAsync();
        Assert.Equal("server/core/src/p/Util.kt", await RealDeclaredAsync("server/core/src/p/Uses.kt", "Util.linked", "Util"));
        Assert.Equal("linked", await OfferedAsync("server/core/src/p/Uses.kt", "Util.linked"));
        Assert.Equal(("server/core/src/p/Util.kt", ""), (await RealDeclaredAsync("app/src/a/Refs.kt", "Util", "Util"), await RealDeclaredAsync("other/src/a/Refs.kt", "Util", "Util")));

        async Task ReadAgainAsync(string build, params RealModule[] modules)
        {
            WorkspaceSnapshot before = Slice(build)!.Snapshot!;
            real.Modules[LinkAdmission.Folder(In(build))] = modules;
            await imports!.ReloadAsync(imports.Links.Single(kept => PathNames.Same(kept.Build!.Root, LinkAdmission.Folder(In(build)))), Cancel);
            await Wait.UntilAsync(() => !ReferenceEquals(Slice(build)?.Snapshot, before), "the reload of " + build);
        }
        string[] Kept()
        {
            using JsonDocument file = JsonDocument.Parse(File.ReadAllText(Assert.Single(Files, one => Path.GetFileName(one) == "workspace.json")));
            return [.. file.RootElement.GetProperty("modules").EnumerateArray().Select(module => module.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
        }
        void HasNewest(params string[] modules)
        {
            Assert.Equal((Now.Asked, null, process, false), (Now.InForce, client!.WhyNotNewest, client.ServerProcessId!.Value, client.HasExited));
            Assert.Equal(modules, Kept());
        }

        // One goes as the model with it is in the file and the server is about to read it.
        Assert.Equal(["app.main", "core.main", "core.main@server", "core.main@tools", "other.main"], Kept());
        bool isGone = false;
        Models.Asking = () =>
        {
            if (isGone) return;
            isGone = true;
            UnlinkAsync("tools").GetAwaiter().GetResult();
        };
        await ReadAgainAsync("server", new RealModule("core", newer with { JvmTarget = "11" }));
        await FollowAsync(LongestOfReal);
        Assert.True(isGone);
        HasNewest("app.main", "core.main", "core.main@server", "other.main");
        await SeenAsync([.. opened, linked, $"server/core/src/p/Target.kt: 3 {record}, 5 {wrong}", $"app/src/a/Refs.kt: 4 {wrong}"]);
        await HasOwnAsync();
        Assert.Equal("server/core/src/p/Util.kt", await RealDeclaredAsync("app/src/a/Refs.kt", "Util", "Util"));

        // The other as the server reads a model with it.
        TaskCompletionSource asking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Models.Asking = () => asking.TrySetResult();
        await ReadAgainAsync("server", new RealModule("core", newer));
        Task<bool> giving = Session.ReloadKotlinAsync(client, imports.Snapshot!, Cancel);
        await asking.Task.WaitAsync(LongestOfReal, Cancel);
        await UnlinkAsync("server");
        Assert.False(await giving.WaitAsync(LongestOfReal, Cancel));
        await FollowAsync(LongestOfReal);
        HasNewest("app.main", "core.main", "other.main");
        await SeenAsync([.. opened, $"app/src/a/Refs.kt: 3 {unknown}, 4 {wrong}", $"other/src/a/Refs.kt: 3 {unknown}, 4 {wrong}"]);
        await HasOwnAsync();
        Assert.Equal("", await RealDeclaredAsync("app/src/a/Refs.kt", "Util", "Util"));
    }
}
