using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Kotlin server would be given of a multiplatform project and of an Android one: against its own export of each, and against what it
/// answers by it. Each "does not see" is asked in the file and by the request that its positive control is.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinVariantTests
{
    private const string Multiplatform = "kotlin-multiplatform", Android = "kotlin-android";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static void Tell(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    /// <summary>A project for one test, at a path no other has: the server keeps a model by the path, wherever its own state is.</summary>
    private sealed record Opened(string Root, string State, WorkspaceImportSession Session)
    {
        public string At(string file) => Path.Combine(Root, file);

        private int expected;

        /// <summary>Says how many evaluations of the build there were since the last time this was said: exactly so many, whoever made them.</summary>
        public void Counts(int more, string of)
        {
            expected += more;
            string file = At(KotlinExportProjects.Settings);
            int there = File.Exists(file) ? File.ReadAllLines(file).Length : 0;
            Assert.True(there == expected, $"{of} makes {expected} evaluations of the build, and there were {there}.");
        }

        public async Task<WorkspaceSnapshot> ImportAsync()
        {
            WorkspaceSnapshot snapshot = (await Session.RefreshAsync(Root, Cancel))!;
            Counts(1, "Wayfarer's import");
            return snapshot;
        }

        public void Ask(string variant) => KotlinVariantImportTests.Write(Root, ".wayfarer/project.json", $$"""{ "schema": 2, "androidVariant": "{{variant}}" }""");
    }

    private const string NoServer = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the Kotlin server to give it a project's model.";

    /// <param name="hasSdk">Whether an Android project names the machine's SDK, without which the test is skipped.</param>
    private static async Task InAsync(string fixture, Func<Opened, Task> check, bool hasSdk = true)
    {
        string root = fixture == Android && hasSdk ? KotlinVariantImportTests.Copy(fixture) : WorkspaceImportTests.Copy(fixture), state = TestFolders.Create("wayfarer-kotlin-state-");
        string settings = Path.Combine(root, "settings.gradle.kts");
        KotlinVariantImportTests.Edit(settings, "rootProject.name", $"rootDir.resolve(\"{KotlinExportProjects.Settings}\").appendText(\"once\\n\")\nrootProject.name");
        WorkspaceTrust.Trust(root);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        try { await check(new(root, state, session)); }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    private static KotlinProjection Of(WorkspaceSnapshot snapshot) => KotlinWorkspaceModels.Of(snapshot.Queries.Observing(JvmObserved.Read(snapshot)));

    private const string Paid = "android-paid", Preferred = "\nlsp.android.variant=paidRelease\n";

    /// <summary>Every field of every module against the server's own export: each difference is named (<see cref="KotlinExportDifferences"/>), and one that is no longer
    /// there fails too. Android's is of the variant the server takes by itself, and of one that is asked for.</summary>
    [Theory]
    [InlineData("multiplatform")]
    [InlineData("android")]
    [InlineData(Paid)]
    public Task WhatIsMadeOfAnImportIsWhatTheServersOwnImportHas(string kept) => InAsync(kept == "multiplatform" ? Multiplatform : Android, async project =>
    {
        // Asked for once, where the server's own import was told of it: Wayfarer is told nothing apart from that.
        if (kept == Paid) await File.AppendAllTextAsync(project.At("gradle.properties"), Preferred, Cancel);
        WorkspaceSnapshot snapshot = await project.ImportAsync();
        Assert.Equal(kept switch { Paid => ("paidRelease", "gradleProperty"), "android" => ("freeDebug", null), _ => default }, (snapshot.Module("app")?.Platforms?.Android?.Selected, snapshot.Module("app")?.Platforms?.Android?.Asked));
        KotlinProjection made = Of(snapshot);
        KotlinExportProjects.HasOnly(kept switch { "android" => KotlinExportDifferences.Android, Paid => KotlinExportDifferences.AndroidPaid, _ => KotlinExportDifferences.Multiplatform }, kept, made, project.Root);
        Assert.Empty(made.Gaps);
    });

    /// <summary>The kept examples are what the installed server writes of the same projects.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("multiplatform")]
    [InlineData("android")]
    [InlineData(Paid)]
    public Task TheServersOwnExportIsTheOneKept(string kept) => InAsync(kept == "multiplatform" ? Multiplatform : Android, async project =>
    {
        if (kept == Paid) await File.AppendAllTextAsync(project.At("gradle.properties"), Preferred, Cancel);
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(project.Root, null, project.State, 0, Cancel);
        await server.ImportsItselfAsync();
        project.Counts(1, "the server's own import");
        (_, string text) = await KotlinExportProjects.ExportedAsync(server, project.Root, kept, Cancel);
        Assert.Equal(await File.ReadAllTextAsync(KotlinExportProjects.Kept(kept), Cancel), text);
    });

    // ---- what the server answers

    /// <summary>What a probe asks: an expression of a line of its own, and what the server says of it where it is out of reach.</summary>
    private sealed record Asked(string What, string Expression, string Not = KotlinExportProjects.Unknown);

    private static readonly Asked[] Shared =
    [
        new("platformName", "platformName()"), new("commonSecret", "commonSecret()"), new("atomic", "kotlinx.atomicfu.atomic(0)"), new("onlyJvm", "onlyJvm()"), new("onlyWeb", "onlyWeb()"),
        new("onlyJs", "onlyJs()"), new("onlyWasm", "onlyWasm()"), new("Thread", "java.lang.Thread.currentThread()"), new("FilenameUtils", "org.apache.commons.io.FilenameUtils.getName(\"\")"), new("window", "kotlinx.browser.window"),
    ];

    private static readonly Asked[] Variants =
    [
        new("OnlyFree", "OnlyFree()"), new("OnlyPaid", "OnlyPaid()"), new("OnlyDebug", "OnlyDebug()"), new("OnlyRelease", "OnlyRelease()"),
        new("MadeFreeDebug", "MadeFreeDebug()"), new("MadeFreeRelease", "MadeFreeRelease()"), new("MadePaidDebug", "MadePaidDebug()"), new("MadePaidRelease", "MadePaidRelease()"),
        new("io", "org.apache.commons.io.FilenameUtils.getName(\"\")"), new("lang3", "org.apache.commons.lang3.StringUtils.EMPTY"), new("codec", "org.apache.commons.codec.digest.DigestUtils.md5Hex(\"\")"),
        new("Activity", "android.app.Activity()"), new("Trace", "androidx.tracing.Trace.isEnabled()"), new("BuildConfig", "example.app.BuildConfig.FLAVOR"), new("R", "example.app.R.string.title"), new("library", "example.library.LibraryBuild.NAME"),
    ];

    /// <summary>The types that the generated value has in one variant each.</summary>
    private static readonly string[] Types = ["String", "Int", "Boolean", "Long"];

    /// <summary>A file with a line for each, and a last one that is wrong by any model: one with no errors was not looked at.</summary>
    private static string Probe(Asked[] asked, params string[] types) =>
        "package example\n" + string.Concat(asked.Select((one, at) => $"val p{at} = {one.Expression}\n")) + string.Concat(types.Select(type => $"val of{type}: {type} = Made.value\n")) + "val sure: Int = \"text\"\n";

    /// <summary>The errors a probe has where <paramref name="seen"/> is in reach and all else is not; each of the two is of one file and one answer.</summary>
    private static KotlinProblem[] Errors(Asked[] asked, string[] seen, string[]? types = null, string? type = null, params (string What, string Code)[] otherwise)
    {
        Assert.All(seen, what => Assert.Contains(asked, one => one.What == what));
        Assert.NotEmpty(seen);
        List<KotlinProblem> errors = [.. asked.Select((one, at) => (one, at)).Where(pair => !seen.Contains(pair.one.What))
            .Select(pair => new KotlinProblem(pair.at + 2, otherwise.FirstOrDefault(other => other.What == pair.one.What).Code ?? pair.one.Not))];
        // With no such class there is no type of its value to be wrong.
        errors.AddRange((types ?? []).Select((one, at) => (one, at)).Where(pair => pair.one != type).Select(pair => new KotlinProblem(asked.Length + 2 + pair.at, type is null ? KotlinExportProjects.Unknown : KotlinExportProjects.WrongType)));
        errors.Add(new(asked.Length + (types?.Length ?? 0) + 2, KotlinExportProjects.WrongType));
        return [.. errors];
    }

    /// <summary>The one file an answer names, by its place in the project; or several, in their order.</summary>
    private static string Files(Opened project, string answer) => string.Join(" ", (JsonSerializer.Deserialize<JsonElement[]>(answer) ?? [])
        .Select(place => (place.TryGetProperty("uri", out JsonElement uri) ? uri : place.GetProperty("targetUri")).GetString()!).Select(uri =>
            new Uri(uri) is { IsFile: true } file ? PathNames.Slashed(Path.GetRelativePath(PathNames.Canonical(project.Root), PathNames.Canonical(file.LocalPath))) : uri).Order(StringComparer.Ordinal));

    private static async Task<KotlinWritten> WriteAsync(Opened project, KotlinWorkspaceExport export)
    {
        KotlinWritten written = await export.WriteAsync(project.Session.Hold()!, cancel: Cancel);
        Assert.True(written.Written, written.Why);
        return written;
    }

    private static async Task AppliedAsync(Opened project, KotlinModelServer server, KotlinWritten written, string what)
    {
        (KotlinApplied how, TimeSpan took) = await server.ApplyAsync(written.Revision, Cancel);
        Assert.Equal((KotlinApplied.InForce, written.Revision, null), (how, server.Model.InForce, server.Model.Problem));
        project.Counts(0, "a reload of the server's");
        Tell($"{what}: in force after {took.TotalSeconds:0.0} s");
    }

    private const string Consumer = "consumer/src/main/kotlin/example/Probe.kt", Common = "shared/src/commonMain/kotlin/example/Platform.kt", Jvm = "shared/src/jvmMain/kotlin/example/Platform.jvm.kt",
        Js = "shared/src/jsMain/kotlin/example/Platform.js.kt", Wasm = "shared/src/wasmJsMain/kotlin/example/Platform.wasmJs.kt", Web = "shared/src/webMain/kotlin/example/Host.web.kt", Use = "consumer/src/main/kotlin/consumer/Use.kt";

    /// <summary>What each set sees, and by definition: what goes to a file, and what goes nowhere.</summary>
    private static readonly (string Set, string Seen, string Goes, string To, string Not)[] Sets =
    [
        ("commonMain", "platformName commonSecret atomic", "platformName", Common, "onlyJvm"), ("commonTest", "platformName commonSecret atomic", "commonSecret", Common, "onlyJvm"),
        ("jvmMain", "platformName commonSecret atomic onlyJvm Thread FilenameUtils", "onlyJvm", Jvm, "onlyWeb"), ("jvmTest", "platformName commonSecret atomic onlyJvm Thread FilenameUtils", "onlyJvm", Jvm, "onlyJs"),
        ("webMain", "platformName commonSecret atomic onlyWeb window", "onlyWeb", Web, "onlyJvm"), ("jsMain", "platformName commonSecret atomic onlyWeb onlyJs window", "onlyJs", Js, "onlyWasm"),
        ("jsTest", "platformName commonSecret atomic onlyWeb onlyJs window", "onlyJs", Js, "onlyWasm"), ("wasmJsMain", "platformName commonSecret atomic onlyWeb onlyWasm window", "onlyWasm", Wasm, "onlyJs"),
    ];

    /// <summary>Two declarations that the compilers of the platforms find different faults with, and an error that every one does.</summary>
    private static string Bare(string set) => $"package example\nvalue class Bare{set}(val of: Int)\nexternal fun outside{set}(): Int = 1\nval bare{set}: Int = \"text\"\n";

    /// <summary>What a set's own platforms find wrong in it, which is told by nothing but what the set is said to be for.</summary>
    private static KotlinProblem[] BareErrors(string set, params KotlinProblem[] more) =>
    [
        .. set[..3] switch
        {
            "com" or "jvm" => new KotlinProblem[] { new(2, "VALUE_CLASS_WITHOUT_JVM_INLINE_ANNOTATION"), new(3, "EXTERNAL_DECLARATION_CANNOT_HAVE_BODY") },
            "web" => [],
            _ => [new(3, "WRONG_BODY_OF_EXTERNAL_DECLARATION")],
        }, .. more, new(4, KotlinExportProjects.WrongType),
    ];

    /// <summary>Each source set by Wayfarer's model sees what its own targets have, in one file with what it does not; what is expected goes to the actual ones, and
    /// a module that uses the JVM's to the JVM's. The build is never evaluated for it.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task EachSourceSetSeesWhatItsTargetsHave() => InAsync(Multiplatform, async project =>
    {
        static string At(string set) => $"shared/src/{set}/kotlin/example/Probe{set}.kt";
        static string BareAt(string set) => $"shared/src/{set}/kotlin/example/Bare{set}.kt";
        foreach (string file in Sets.Select(one => At(one.Set)).Append(Consumer)) KotlinVariantImportTests.Write(project.Root, file, Probe(Shared));
        foreach (string set in Sets.Select(one => one.Set)) KotlinVariantImportTests.Write(project.Root, BareAt(set), Bare(set));
        await project.ImportAsync();
        using KotlinWorkspaceExport export = new(project.Root);
        KotlinWritten first = await WriteAsync(project, export);
        Assert.Empty(first.Projection!.Gaps);
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(project.Root, export.Folder, project.State, first.Revision, Cancel);
        async Task EditAsync(string file) => await server.EditAsync(project.At(file), await File.ReadAllTextAsync(project.At(file), Cancel), Cancel);
        foreach ((string set, _, _, _, _) in Sets)
        {
            await EditAsync(At(set));
            await EditAsync(BareAt(set));
        }
        await EditAsync(Consumer);
        await server.InForceAsync(first.Revision);
        Assert.Null(server.Model.Problem);
        Task BareAsync(string set, params KotlinProblem[] more) => server.ErrsAsync(project.At(BareAt(set)), BareErrors(set, more), Cancel);
        async Task SeenAsync()
        {
            foreach ((string set, string seen, _, _, _) in Sets) await server.ErrsAsync(project.At(At(set)), Errors(Shared, seen.Split(' ')), Cancel);
            foreach ((string set, _, _, _, _) in Sets) await BareAsync(set);
            await server.ErrsAsync(project.At(Consumer), Errors(Shared, ["platformName", "onlyJvm", "Thread"], null, null, ("commonSecret", KotlinExportProjects.Forbidden)), Cancel);
        }
        await SeenAsync();
        async Task GoesAsync(string file, int line, string word, string to) => Assert.Equal(to, Files(project, await server.DeclaredAsync(project.At(file), line, word, Cancel)));
        foreach (string file in new[] { Common, Use, Web }) await EditAsync(file);
        // By definition as by errors: in one file, one that goes to its declaration and one that goes nowhere.
        foreach ((string file, string goes, string to, string not) in Sets.Select(one => (At(one.Set), one.Goes, one.To, one.Not)).Append((Consumer, "onlyJvm", Jvm, "onlyWeb")))
        {
            await GoesAsync(file, Array.FindIndex(Shared, one => one.What == goes) + 2, goes, to);
            await GoesAsync(file, Array.FindIndex(Shared, one => one.What == not) + 2, not, "");
        }
        await GoesAsync(Consumer, 2, "platformName", Jvm);
        await GoesAsync(Use, 7, "platformName", Jvm);
        await GoesAsync(Use, 7, "onlyJvm", Jvm);
        await GoesAsync(Use, 7, "greeting", Common);
        foreach ((string set, string to) in new[] { ("commonMain", Common), ("jvmMain", Jvm), ("jsMain", Js), ("wasmJsMain", Wasm) }) await GoesAsync(At(set), 2, "platformName", to);
        Assert.Contains("commons-io-2.16.1", await server.DeclaredAsync(project.At(At("jvmMain")), 10, "FilenameUtils", Cancel), StringComparison.Ordinal);
        Assert.Contains("kotlinx-browser", await server.DeclaredAsync(project.At(At("webMain")), 11, "window", Cancel), StringComparison.Ordinal);
        Assert.Equal($"{Js} {Jvm} {Wasm}", Files(project, await server.ImplementedAsync(project.At(Common), 6, "platformName", Cancel)));
        Assert.Equal($"{Jvm} {Web}", Files(project, await server.ImplementedAsync(project.At(Common), 9, "Host", Cancel)));
        string[] web = [.. new[] { "jsMain", "jsTest", "wasmJsMain", "webMain" }.Select(At)];
        async Task<string> UsedAsync() => Files(project, await server.UsedAsync(project.At(Web), 9, "onlyWeb", Cancel));
        Assert.Equal(string.Join(" ", web), await UsedAsync());
        Assert.Empty(server.Published().Wrong);

        // Faults that no row sees, each put into the file alone: what a set is for by what is wrong in it, and what it depends on by where a name is used.
        async Task FaultAsync(string what, Action<JsonNode> fault)
        {
            KotlinWritten written = await WriteAsync(project, export);
            JsonNode whole = JsonNode.Parse(await File.ReadAllTextAsync(export.File, Cancel))!;
            fault(whole);
            await File.WriteAllTextAsync(export.File, whole.ToJsonString(), Cancel);
            await AppliedAsync(project, server, written, what);
        }
        await FaultAsync("commonMain for the JVM alone", whole => Assert.Single(whole["kotlinSettings"]!.AsArray(), one => one!["module"]!.GetValue<string>() == "shared.commonMain")!["targetPlatform"] = "JVM [17]");
        await BareAsync("commonMain", new KotlinProblem(3, "WASI_EXTERNAL_FUNCTION_WITHOUT_IMPORT"));
        await BareAsync("commonTest");
        await FaultAsync("jsMain without webMain among its dependencies", whole =>
            Assert.Equal(1, Assert.Single(whole["modules"]!.AsArray(), one => one!["name"]!.GetValue<string>() == "shared.jsMain")!["dependencies"]!.AsArray().RemoveAll(on => on!["name"]?.GetValue<string>() == "shared.webMain")));
        await BareAsync("commonMain");
        Assert.Equal(string.Join(" ", web.Skip(1)), await UsedAsync());
        project.Counts(0, "all of it");
        Tell($"kotlin-lsp {Path.GetFileName(JvmLanguageServers.KotlinHome())}, processes seen to start: \"{server.Started}\"");
    });

    private const string Main = "app/src/main/kotlin/example/Main.kt", Probed = "app/src/main/kotlin/example/Probe.kt";

    /// <summary>What each variant's row sees, but for what a build has yet to make.</summary>
    private static readonly Dictionary<string, (string Type, string Seen)> Rows = new()
    {
        ["freeDebug"] = ("String", "OnlyFree OnlyDebug MadeFreeDebug io"), ["paidRelease"] = ("Long", "OnlyPaid OnlyRelease MadePaidRelease lang3 codec"),
        ["freeRelease"] = ("Int", "OnlyFree OnlyRelease MadeFreeRelease"), ["paidDebug"] = ("Boolean", "OnlyPaid OnlyDebug MadePaidDebug io lang3"),
    };

    private const string Always = "Activity Trace library", Built = "BuildConfig R";

    /// <summary>The selected variant's own code, generated sources and libraries by Wayfarer's model, and of the others nothing: as one variant takes the place of
    /// another in one session, there and back. What a build makes is seen once it has, and the server evaluates no build.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task TheSelectedVariantIsWhatTheServerAnswersBy() => InAsync(Android, async project =>
    {
        string main = project.At(Main), probe = project.At(Probed);
        KotlinVariantImportTests.Write(project.Root, Probed, Probe(Variants, Types));
        const string Own = "library/src/main/kotlin/example/library/Own.kt";
        KotlinVariantImportTests.Write(project.Root, Own, "package example.library\n\nval own = R.string.library_title\n");
        using KotlinWorkspaceExport export = new(project.Root);
        await project.ImportAsync();
        KotlinWritten first = await WriteAsync(project, export);
        Assert.Empty(first.Projection!.Gaps);
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(project.Root, export.Folder, project.State, first.Revision, Cancel);
        await server.EditAsync(probe, await File.ReadAllTextAsync(probe, Cancel), Cancel);
        await server.EditAsync(main, await File.ReadAllTextAsync(main, Cancel), Cancel);
        await server.InForceAsync(first.Revision);
        Assert.Null(server.Model.Problem);
        // Before a build has made anything of it.
        await server.ErrsAsync(probe, Errors(Variants, $"OnlyFree OnlyDebug io {Always}".Split(' '), Types), Cancel);
        static int Line(string what) => Array.FindIndex(Variants, one => one.What == what) + 2;
        async Task<string> ProbedAsync(string what, string word) => await server.DeclaredAsync(probe, Line(what), word, Cancel);
        Assert.Contains("android.jar", await ProbedAsync("Activity", "Activity"), StringComparison.Ordinal);
        Assert.Equal("", Files(project, await ProbedAsync("R", "title")));

        // The tasks that make what is awaited of the selected variant, which the projection names.
        async Task<KotlinWritten> BuildAsync(string variant, KotlinWritten before)
        {
            string of = char.ToUpperInvariant(variant[0]) + variant[1..];
            string[] tasks = [$":app:generate{of}Made", $":app:generate{of}BuildConfig", $":app:process{of}Resources"];
            Assert.All(tasks, task => Assert.Contains(before.Projection!.Awaited, one => one.Producers.Contains(task)));
            ProcessResult built = await new JvmBuild().RunAsync(project.Session.State.Current!, new JvmBuildRequest(project.Root, "app", $"generate{of}Made", tasks[1..]), cancellationToken: Cancel);
            Assert.True(built.ExitCode == 0, string.Join("\n", built.Output.Select(line => line.Line)));
            project.Counts(1, "the build that generates");
            KotlinWritten after = await WriteAsync(project, export);
            Assert.DoesNotContain(after.Projection!.Awaited, one => one.Producers.Any(tasks.Contains));
            return after;
        }
        async Task SeenAsync(string variant)
        {
            (string type, string seen) = Rows[variant];
            await server.ErrsAsync(probe, Errors(Variants, $"{seen} {Always} {Built}".Split(' '), Types, type), Cancel);
            string flavor = variant.StartsWith("free", StringComparison.Ordinal) ? "free" : "paid", kind = variant.EndsWith("Debug", StringComparison.Ordinal) ? "debug" : "release", of = char.ToUpperInvariant(variant[0]) + variant[1..];
            async Task GoesAsync(int line, string word, string to, string? file = null) => Assert.Equal(to, Files(project, await server.DeclaredAsync(file ?? main, line, word, Cancel)));
            await GoesAsync(14, "Price", $"app/src/{flavor}/kotlin/example/Price.kt");
            await GoesAsync(14, "Kind", $"app/src/{kind}/kotlin/example/Kind.kt");
            await GoesAsync(14, "Made", $"app/build/generated/kotlin/generate{of}Made/example/Made.kt");
            await GoesAsync(13, "BuildConfig", $"app/build/generated/source/buildConfig/{flavor}/{kind}/example/app/BuildConfig.java");
            await GoesAsync(14, "libraryName", "library/src/main/kotlin/example/library/Library.kt");
            foreach (string only in new[] { "Free", "Paid", "Debug", "Release" })
                await GoesAsync(Line("Only" + only), "Only" + only, !variant.Contains(only, StringComparison.OrdinalIgnoreCase) ? "" : only is "Free" or "Paid" ? $"app/src/{flavor}/kotlin/example/Price.kt" : $"app/src/{kind}/kotlin/example/Kind.kt", probe);
            foreach ((string library, string word) in new[] { ("io", "FilenameUtils"), ("lang3", "StringUtils"), ("codec", "DigestUtils") })
                Assert.Equal(seen.Split(' ').Contains(library), (await ProbedAsync(library, word)).Contains("commons-" + library, StringComparison.Ordinal));
            Assert.Contains("R.jar", await ProbedAsync("R", "title"), StringComparison.Ordinal);
            // The library's own, which another task writes.
            Assert.Contains($"library/build/intermediates/compile_r_class_jar/{kind}/", await server.DeclaredAsync(project.At(Own), 3, "R", Cancel), StringComparison.Ordinal);
            Assert.Contains("android.jar", await ProbedAsync("Activity", "Activity"), StringComparison.Ordinal);
            await GoesAsync(Line("library"), "LibraryBuild", $"library/src/{kind}/kotlin/example/library/LibraryBuild.kt", probe);
            Assert.Contains("android.jar", await server.DeclaredAsync(main, 10, "Activity", Cancel), StringComparison.Ordinal);
            // Nor is there anything of another in the file: the tasks and folders of each have its name, and its libraries theirs.
            string whole = await File.ReadAllTextAsync(export.File, Cancel);
            Assert.Contains(variant, whole, StringComparison.OrdinalIgnoreCase);
            Assert.All(Rows.Keys.Where(other => other != variant), other => Assert.DoesNotContain(other, whole, StringComparison.OrdinalIgnoreCase));
            foreach ((string library, string name) in new[] { ("io", "commons-io"), ("lang3", "commons-lang3"), ("codec", "commons-codec") }) Assert.Equal(seen.Split(' ').Contains(library), whole.Contains(name, StringComparison.Ordinal));
        }
        await AppliedAsync(project, server, await BuildAsync("freeDebug", first), "freeDebug, built");
        await SeenAsync("freeDebug");
        foreach (string variant in new[] { "paidRelease", "freeDebug", "freeRelease", "paidDebug" })
        {
            project.Ask(variant);
            await project.ImportAsync();
            KotlinWritten changed = await WriteAsync(project, export);
            Assert.Empty(changed.Projection!.Gaps);
            if (!File.Exists(project.At($"app/build/generated/kotlin/generate{char.ToUpperInvariant(variant[0]) + variant[1..]}Made/example/Made.kt"))) changed = await BuildAsync(variant, changed);
            await AppliedAsync(project, server, changed, variant);
            await SeenAsync(variant);
        }

        // One there is none of: none is told, and the server has nothing of the one before. The question it answers with nothing it answers before and after.
        async Task<string> PriceAsync() => Files(project, await server.DeclaredAsync(main, 14, "Price", Cancel));
        Assert.Equal("app/src/paid/kotlin/example/Price.kt", await PriceAsync());
        project.Ask("paidReleese");
        await project.ImportAsync();
        KotlinWritten none = await WriteAsync(project, export);
        Assert.Contains("no variant is called paidReleese: there are freeDebug, paidDebug, freeRelease, paidRelease", none.Why, StringComparison.Ordinal);
        await AppliedAsync(project, server, none, "no variant");
        // A server that has only just read a model may answer with nothing too, so it is asked for as long as another took to answer.
        for (System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(4);)
        {
            Assert.Equal("", await PriceAsync());
            await Wait.ForAsync(TimeSpan.FromMilliseconds(250), "between asks of a server that has nothing to answer by", Cancel);
        }
        project.Ask("freeDebug");
        await project.ImportAsync();
        await AppliedAsync(project, server, await WriteAsync(project, export), "freeDebug again");
        await SeenAsync("freeDebug");
        Assert.Equal("app/src/free/kotlin/example/Price.kt", await PriceAsync());
        project.Counts(0, "all of it");
        Assert.Empty(server.Published().Wrong);
        Tell($"processes seen to start: \"{server.Started}\"");
    });

    // ---- what cannot be had

    private static KotlinModule ModuleOf(KotlinProjection made, string name) => Assert.Single(made.Workspace!.Modules, module => module.Name == name);

    private static bool Uses(KotlinProjection made, string module, string library) => ModuleOf(made, module).Dependencies.Any(on => on.Type == "library" && on.Name!.StartsWith(library, StringComparison.Ordinal));

    private static KotlinGap Gap(KotlinProjection made, string says) => Assert.Single(made.Gaps, gap => gap.Why.Contains(says, StringComparison.Ordinal));

    [Fact]
    public Task WithoutAnSdkAGapSaysWhatToSetAndTheRestIsTold() => WithoutAnSdkAsync(isServed: false, isNamedThen: false);

    [Fact]
    public Task OnceTheSdkIsNamedItsGapIsGone() => WithoutAnSdkAsync(isServed: false, isNamedThen: true);

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task WithoutAnSdkTheServerKnowsAllButAndroidsOwn() => WithoutAnSdkAsync(isServed: true, isNamedThen: true);

    /// <summary>With no SDK, and offline with a library that is not to be had: each is a gap with its reason, and all else is told. With the SDK named the
    /// first is gone, which a machine with none cannot be asked (<paramref name="isNamedThen"/>).</summary>
    private static Task WithoutAnSdkAsync(bool isServed, bool isNamedThen) => InAsync(Android, async project =>
    {
        string? named = isNamedThen ? await File.ReadAllTextAsync(project.At("local.properties"), Cancel) : null;
        string probe = project.At(Probed);
        string[] names = ["ANDROID_HOME", "ANDROID_SDK_ROOT"];
        string?[] before = [.. names.Select(Environment.GetEnvironmentVariable)];
        await WorkspaceImportTests.EndAllHostsAsync();
        try
        {
            foreach (string name in names) Environment.SetEnvironmentVariable(name, null);
            File.Delete(project.At("local.properties"));
            KotlinVariantImportTests.Edit(project.At("settings.gradle.kts"), "rootProject.name", "gradle.startParameter.isOffline = true\nrootProject.name");
            KotlinVariantImportTests.Edit(project.At("app/build.gradle.kts"), "    debugImplementation(", "    implementation(\"example.none:absent:1.0\")\n    debugImplementation(");
            KotlinVariantImportTests.Write(project.Root, Probed, Probe(Variants, Types));
            await project.ImportAsync();
            using KotlinWorkspaceExport export = new(project.Root);
            KotlinWritten without = await WriteAsync(project, export);
            KotlinProjection lacking = without.Projection!;
            foreach (string module in new[] { ":app", ":library" })
                Assert.Contains(lacking.Gaps, gap => gap.Module.Path == module && gap.Why == "Android's own classes are not known, so the server has none of them: no Android SDK is found: set ANDROID_HOME, or sdk.dir in local.properties");
            void Offline(KotlinProjection made)
            {
                Assert.Contains(made.Gaps, gap => gap.Of == "app:freeDebug" && gap.Why.Contains("(example.none:absent:1.0)", StringComparison.Ordinal) && gap.Why.Contains("offline", StringComparison.Ordinal));
                Assert.True(Uses(made, "app.freeDebug", "commons-io:commons-io:2.16.1"));
                Assert.False(Uses(made, "app.freeDebug", "example.none"));
                Assert.Equal(["app/src/debug/kotlin", "app/src/free/kotlin", "app/src/main/kotlin"], ModuleOf(made, "app.freeDebug").ContentRoots.Select(root => Path.GetRelativePath(project.Root, root.Path).Replace('\\', '/')).Order(StringComparer.Ordinal));
            }
            Offline(lacking);
            Assert.False(Uses(lacking, "app.freeDebug", "android:android-sdk"));
            await using KotlinModelServer? server = isServed ? await KotlinModelServer.StartAsync(project.Root, export.Folder, project.State, without.Revision, Cancel) : null;
            if (server is not null)
            {
                await server.EditAsync(probe, await File.ReadAllTextAsync(probe, Cancel), Cancel);
                await server.InForceAsync(without.Revision);
                await server.ErrsAsync(probe, Errors(Variants, ["OnlyFree", "OnlyDebug", "io", "Trace", "library"], Types), Cancel);
            }

            if (named is null) return;
            await File.WriteAllTextAsync(project.At("local.properties"), named, Cancel);
            await project.ImportAsync();
            KotlinWritten with = await WriteAsync(project, export);
            Offline(with.Projection!);
            Assert.True(Uses(with.Projection!, "app.freeDebug", "android:android-sdk"));
            Assert.DoesNotContain(with.Projection!.Gaps, gap => gap.Why.Contains("SDK", StringComparison.Ordinal));
            if (server is null) return;
            await AppliedAsync(project, server, with, "with the SDK");
            await server.ErrsAsync(probe, Errors(Variants, $"OnlyFree OnlyDebug io {Always}".Split(' '), Types), Cancel);
            Assert.Empty(server.Published().Wrong);
        }
        finally
        {
            for (int at = 0; at < names.Length; at++) Environment.SetEnvironmentVariable(names[at], before[at]);
        }
    }, hasSdk: isNamedThen);

    [Fact]
    public Task OfflineAGapHasTheLibrarysCoordinatesAndTheReason() => InAsync(Multiplatform, async project =>
    {
        KotlinVariantImportTests.Edit(project.At("settings.gradle.kts"), "rootProject.name", "gradle.startParameter.isOffline = true\nrootProject.name");
        KotlinVariantImportTests.Edit(project.At("shared/build.gradle.kts"), "jvmMain.dependencies { ", "jvmMain.dependencies { implementation(\"example.none:absent:1.0\"); ");
        KotlinProjection made = Of(await project.ImportAsync());
        KotlinGap gap = Assert.Single(made.Gaps, one => one.Of == "shared:jvmMain");
        Assert.Contains("(example.none:absent:1.0)", gap.Why, StringComparison.Ordinal);
        Assert.Contains("offline", gap.Why, StringComparison.Ordinal);
        Assert.True(Uses(made, "shared.jvmMain", "commons-io:commons-io:2.16.1"));
        Assert.False(Uses(made, "shared.jvmMain", "example.none"));
        Assert.True(Uses(made, "shared.jsMain", "org.jetbrains.kotlinx:kotlinx-browser-js"));
        Assert.DoesNotContain(made.Gaps, one => one.Of == "shared:jsMain");
    });

    /// <summary>A plugin there is no such version of ends the import: it is said by its name and version, and the last good model stands, said to be old.</summary>
    [Theory]
    [InlineData(Multiplatform, "kotlin(\"multiplatform\") version \"2.4.20\"", "2.4.9999", "org.jetbrains.kotlin.multiplatform")]
    [InlineData(Android, "id(\"com.android.application\") version \"9.5.3\"", "9.5.9999", "com.android.application")]
    public Task OfAnUnknownPluginVersionTheLastGoodModelStands(string fixture, string plugin, string version, string id) => InAsync(fixture, async project =>
    {
        WorkspaceSnapshot good = await project.ImportAsync();
        using KotlinWorkspaceExport export = new(project.Root);
        Assert.NotEmpty((await WriteAsync(project, export)).Projection!.Workspace!.Modules);
        string whole = await File.ReadAllTextAsync(export.File, Cancel);
        Assert.False(project.Session.State.IsStale);
        KotlinVariantImportTests.Edit(project.At("build.gradle.kts"), plugin, plugin[..(plugin.LastIndexOf(' ') + 1)] + $"\"{version}\"");
        ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => project.Session.RefreshAsync(project.Root, Cancel));
        Assert.Contains(id, failed.Reason, StringComparison.Ordinal);
        Assert.Contains(version, failed.Reason, StringComparison.Ordinal);
        Assert.Same(good, project.Session.State.Current);
        Assert.True(project.Session.State.IsStale);
        Assert.Equal(whole, await File.ReadAllTextAsync(export.File, Cancel));
        // Written again, as for a folder a build made, it is the same.
        await WriteAsync(project, export);
        Assert.Equal(whole, await File.ReadAllTextAsync(export.File, Cancel));
    });

    [Fact]
    public Task OfAnUnknownVariantTheFourAreSaidAndNoneIsTold() => InAsync(Android, async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root);
        await project.ImportAsync();
        KotlinWritten good = await WriteAsync(project, export);
        Assert.Null(good.Why);
        Assert.Contains("app.freeDebug", await File.ReadAllTextAsync(export.File, Cancel), StringComparison.Ordinal);
        project.Ask("paidReleese");
        await project.ImportAsync();
        KotlinWritten none = await WriteAsync(project, export);
        Gap(none.Projection!, "no variant is called paidReleese: there are freeDebug, paidDebug, freeRelease, paidRelease");
        Assert.Contains("no variant is called paidReleese: there are freeDebug, paidDebug, freeRelease, paidRelease", none.Why, StringComparison.Ordinal);
        Assert.Empty(none.Projection!.Workspace!.Modules);
        Assert.DoesNotContain("freeDebug", await File.ReadAllTextAsync(export.File, Cancel), StringComparison.Ordinal);
    });

    // ---- made by hand

    private static readonly string Work = Path.Combine(Path.GetTempPath(), "wayfarer-platforms");

    private static readonly JvmToolchain Jdk = new(Path.Combine(Work, "jdk"), 21, null);

    private static readonly KotlinDisk Everything = new(_ => true, _ => true, _ => null) { FeatureOf = _ => null, Canonical = folder => folder };

    private static JvmKotlinSettings Kotlin(string? java = null) => new() { PluginVersion = "2.4.20", JvmTarget = java };

    private static JvmSourceSet Set(string id, JvmKotlinSet kotlin, params JvmClasspathEntry[] compile)
    {
        string name = id.Split(':')[1];
        return new(id, name, false, [new(Path.Combine(Work, id.Split(':')[0], name, "kotlin"), JvmSourceKind.MainKotlin)], [], compile, []) { Key = TestKeys.Set(id), Kotlin = kotlin };
    }

    private static JvmKotlinSet Own(string task, string target, params string[] refines) => new() { Owners = [new(TestKeys.Module("shared"), task, target)], DependsOn = [.. refines.Select(name => TestKeys.Set("shared:" + name))] };

    private static JvmCompilation Compiled(string task, string target, JvmKotlinSettings? kotlin, params string[] sets) =>
        new(new(TestKeys.Module("shared"), task, target), "kotlin", target, false, [.. sets.Select(name => TestKeys.Set("shared:" + name))]) { Kotlin = kotlin };

    private static JvmModule Module(string name, JvmPlatforms? platforms) => new(name, name, Path.Combine(Work, name), [], new JvmClasspath([], [], []), Jdk, Jdk, Jdk, [], []) { Key = TestKeys.Module(name), Platforms = platforms };

    private static KotlinProjection Of(params JvmModule[] modules) => KotlinWorkspaceModels.Of(new WorkspaceSnapshot(1, Work, JvmBuildSystem.Gradle, Path.Combine(Work, "settings.gradle"), Jdk, modules).Queries, Everything);

    private static KotlinModuleSettings Settings(KotlinProjection made, string module) => Assert.Single(made.Workspace!.KotlinSettings, one => one.Module == module);

    private static string[] Names(KotlinProjection made) => [.. made.Workspace!.Modules.Select(module => module.Name).Order(StringComparer.Ordinal)];

    /// <summary>For the JVM and for JavaScript, with a set they share.</summary>
    private static JvmPlatforms Two { get; } = new([new("jvm", "jvm"), new("js", "js")],
        [Set("shared:commonMain", new() { Settings = Kotlin() }), Set("shared:jvmMain", Own("compileKotlinJvm", "jvm", "commonMain")), Set("shared:jsMain", Own("compileKotlinJs", "js", "commonMain"))],
        [Compiled("compileKotlinJvm", "jvm", Kotlin("17"), "jvmMain", "commonMain"), Compiled("compileKotlinJs", "js", Kotlin(), "jsMain", "commonMain")]);

    private static JvmPlatforms With(string set, Func<JvmSourceSet, JvmSourceSet> change) => Two with { SourceSets = [.. Two.SourceSets.Select(one => one.Name == set ? change(one) : one)] };

    [Fact]
    public void WhatIsKnownOfEachSetIsToldInTheServersWords()
    {
        KotlinProjection made = Of(Module("shared", Two));
        Assert.Empty(made.Gaps);
        Assert.Equal(["shared.commonMain", "shared.jsMain", "shared.jvmMain"], Names(made));
        KotlinModuleSettings common = Settings(made, "shared.commonMain"), jvm = Settings(made, "shared.jvmMain"), js = Settings(made, "shared.jsMain");
        Assert.Equal(("JS []/JVM [17]", "M", "source_set_holder"), (common.TargetPlatform, common.CompilerArguments[..1], common.Kind));
        Assert.Equal(("JVM [17]", "J", "compilation_and_source_set_holder"), (jvm.TargetPlatform, jvm.CompilerArguments[..1], jvm.Kind));
        Assert.Equal(("JS []", "S", "compilation_and_source_set_holder"), (js.TargetPlatform, js.CompilerArguments[..1], js.Kind));
        Assert.Contains("jvmTarget", jvm.CompilerArguments, StringComparison.Ordinal);
        Assert.All(new[] { common, js }, one => Assert.DoesNotContain("jvmTarget", one.CompilerArguments, StringComparison.Ordinal));
        Assert.All(new[] { js.DependsOnModuleNames, js.SourceSetNames, common.DependsOnModuleNames.Concat(jvm.DependsOnModuleNames) }, names => Assert.Equal(["shared.commonMain"], names));
        Assert.Equal(("kotlin-source", "java-source"), (ModuleOf(made, js.Module).ContentRoots[0].SourceRoots[0].Type, ModuleOf(made, jvm.Module).ContentRoots[0].SourceRoots[0].Type));
    }

    [Fact]
    public void ASetThatIsRefinedAndNotReadIsAGap()
    {
        KotlinProjection made = Of(Module("shared", With("jsMain", set => set with { Kotlin = Own("compileKotlinJs", "js", "webMain", "commonMain") })));
        Assert.Equal((":shared", "shared:jsMain", "it refines the source set webMain, which the server is not told of"), (Assert.Single(made.Gaps).Module.Path, made.Gaps[0].Of, made.Gaps[0].Why));
        Assert.Equal(["shared.commonMain"], Settings(made, "shared.jsMain").DependsOnModuleNames);
    }

    /// <summary>What a set is for is never made up: one of no known target, or of one the server has no word for, is left out and said, as the server would take
    /// it for the JVM's; and of a set with others beside it only those are told.</summary>
    [Fact]
    public void ATargetThatIsNotKnownIsAGapAndNeverTheJvm()
    {
        KotlinProjection none = Of(Module("shared", Two with { Compilations = [Compiled("compileKotlinJvm", "jvm", Kotlin("17"), "jvmMain", "commonMain")] }));
        Assert.Equal(["shared.commonMain", "shared.jvmMain"], Names(none));
        Assert.Equal("shared:jsMain", Gap(none, "what it is for is not known, and the server has none of it").Of);
        foreach ((JvmKotlinTarget target, string? word, string says) in new (JvmKotlinTarget, string?, string)[]
        {
            (new JvmKotlinTarget("js", "vision"), null, "no word for the platform vision"), (new("js", "wasm"), null, "no word for a Wasm of no known kind"),
            (new("js", "native"), "Native [general]", "it is for Kotlin/Native alone"),
        })
        {
            KotlinProjection made = Of(Module("shared", Two with { Targets = [new("jvm", "jvm"), target] }));
            Assert.Equal(["shared.commonMain", "shared.jvmMain"], Names(made));
            Assert.Contains(made.Gaps, gap => gap.Of == "shared:jsMain" && gap.Why.Contains(says, StringComparison.Ordinal));
            Assert.Equal(word is null ? "JVM [17]" : "JVM [17]/" + word, Settings(made, "shared.commonMain").TargetPlatform);
            Assert.Equal(word is null, made.Gaps.Any(gap => gap.Of == "shared:commonMain"));
            // Left out is what the server has none of, and not what it has with less said of it.
            Assert.Equal(["shared:jsMain"], made.Gaps.Where(gap => gap.LeavesOut is not null).Select(gap => gap.Of));
        }
        KotlinProjection wasi = Of(Module("shared", Two with { Targets = [new("jvm", "jvm"), new("js", "wasm", "wasi")] }));
        Assert.Empty(wasi.Gaps);
        Assert.Equal(("Wasm [WASI]", "W"), (Settings(wasi, "shared.jsMain").TargetPlatform, Settings(wasi, "shared.jsMain").CompilerArguments[..1]));
        // The Java of the JVM's is not known: no version is made up, of it or of what is shared.
        KotlinProjection java = Of(Module("shared", Two with { Compilations = [Compiled("compileKotlinJvm", "jvm", Kotlin(), "jvmMain", "commonMain"), Two.Compilations[1]] }));
        Assert.Equal(["shared:commonMain", "shared:jvmMain"], java.Gaps.Where(gap => gap.Why == "the Java that its target jvm is compiled for is not known").Select(gap => gap.Of).Order(StringComparer.Ordinal));
        Assert.All(java.Gaps, gap => Assert.Null(gap.LeavesOut));
        Assert.Equal((null, "JS []"), (Settings(java, "shared.jvmMain").TargetPlatform, Settings(java, "shared.commonMain").TargetPlatform));
    }

    /// <summary>Settings, friends and used sets that were not read are said with the reason, without a secret in it, and the set is told with what it is for.</summary>
    [Fact]
    public void WhatWasNotReadOfASetIsSaidWithItsReason()
    {
        const string Secret = "hunter2", Why = $"https://someone:{Secret}@repository.example/kept failed";
        KotlinProjection shared = Of(Module("shared", With("commonMain", set => set with { Kotlin = new() { Unknown = Why } })));
        Assert.Equal("shared:commonMain", Gap(shared, "nothing of how it is compiled is known, and the server has its own defaults: ").Of);
        Assert.Equal("JS []/JVM [17]", Settings(shared, "shared.commonMain").TargetPlatform);
        KotlinProjection own = Of(Module("shared", With("jsMain", set => set with { Kotlin = Own("compileOther", "js", "commonMain") })));
        Assert.Equal("shared:jsMain", Gap(own, "its compilation compileOther is not in the model").Of);
        Assert.Equal("JS []", Settings(own, "shared.jsMain").TargetPlatform);
        JvmUsedSet common = new(TestKeys.Set("shared:commonMain"), null);
        KotlinProjection used = Of(Module("shared", With("jsMain", set => set with { Kotlin = set.Kotlin! with { Friends = [common, new(null, Why)], Uses = [new(TestKeys.Set("other:commonMain"), null)] } })));
        Assert.Equal(["shared.commonMain"], Settings(used, "shared.jsMain").AdditionalVisibleModuleNames);
        Assert.Contains(" failed", Gap(used, "a source set whose internal declarations it sees is not known").Why, StringComparison.Ordinal);
        Gap(used, "a source set it is compiled with is not known: the server is not told of commonMain of :other");
        foreach (KotlinProjection made in new[] { shared, used }) Assert.DoesNotContain(Secret, JsonSerializer.Serialize(made), StringComparison.Ordinal);
    }

    /// <summary>A jar that a compilation of another module made is all the sets that has, and one of a compilation that is not in the model is a gap.</summary>
    [Fact]
    public void AModulesOwnJarIsTheSetsOfTheCompilationThatMadeIt()
    {
        JvmClasspathEntry jar = new(Path.Combine(Work, "shared", "shared-jvm.jar"), null, "shared") { Unresolved = "it is of a platform" };
        JvmModule Consumer(JvmCompilationKey? by) => Module("consumer", null) with
        {
            SourceSets = [Set("consumer:main", new(), jar with { MadeBy = by }) with { Kotlin = null }], Compilations = [new(new(TestKeys.Module("consumer"), "compileKotlin"), "kotlin", "jvm", false, [TestKeys.Set("consumer:main")]) { Kotlin = Kotlin("17") }],
        };
        KotlinProjection made = Of(Module("shared", Two), Consumer(Two.Compilations[0].Key));
        Assert.Empty(made.Gaps);
        Assert.Equal(["shared.jvmMain", "shared.commonMain"], ModuleOf(made, "consumer.main").Dependencies.Where(on => on.Type == "module").Select(on => on.Name));
        KotlinProjection gone = Of(Module("shared", Two), Consumer(new(TestKeys.Module("shared"), "compileKotlinDesktop", "desktop")));
        Assert.Contains("shared-jvm.jar on its classpath is not known for what it is", Assert.Single(gone.Gaps).Why, StringComparison.Ordinal);
        Assert.DoesNotContain(ModuleOf(gone, "consumer.main").Dependencies, on => on.Type is "module" or "library");
        KotlinProjection unsaid = Of(Module("shared", Two), Consumer(null) is var consumer ? consumer with { SourceSets = [.. consumer.SourceSets.Select(set => set with { CompileClasspath = [jar with { MadeByUnknown = "it is of an earlier import" }] })] } : null!);
        Assert.Contains("shared-jvm.jar on its classpath is not known for what it is: it is of an earlier import", Assert.Single(unsaid.Gaps).Why, StringComparison.Ordinal);
    }

    private static JvmPlatforms Reversed(JvmPlatforms of) => of with { Targets = [.. of.Targets.Reverse()], SourceSets = [.. of.SourceSets.Reverse()], Compilations = [.. of.Compilations.Reverse()] };

    /// <summary>A set has one way to be read. Each other compilation that has it otherwise is a gap that says in what, whichever comes first, and what is told is the
    /// owning one's. That the JVM's and JavaScript's share a set is none.</summary>
    [Fact]
    public void EachCompilationThatReadsASetOtherwiseIsAGap()
    {
        JvmCompilation bench = Compiled("aBenchKotlinJvm", "jvm", Kotlin("21") with { OptIn = ["example.Careful"], LanguageVersion = "2.1" }, "benchMain", "jvmMain", "commonMain");
        JvmPlatforms benched = Two with { SourceSets = [.. Two.SourceSets, Set("shared:benchMain", Own("aBenchKotlinJvm", "jvm", "jvmMain"))], Compilations = [bench, .. Two.Compilations] };
        foreach (JvmPlatforms platforms in new[] { benched, Reversed(benched) })
        {
            KotlinProjection made = Of(Module("shared", platforms));
            Assert.Equal(new[]
            {
                "it compiles shared:commonMain with another language or API version than the source set has, by which the server reads it",
                "it compiles shared:jvmMain too with another language or API version, JVM target, opt-in, which the server reads as compileKotlinJvm compiles it",
                "it compiles shared:commonMain for the target jvm with another language or API version, JVM target, opt-in than compileKotlinJvm, and the server has it once for each target",
            }.Order(StringComparer.Ordinal), made.Gaps.Select(gap => gap.Why.Replace("than aBenchKotlinJvm", "than compileKotlinJvm", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.Equal(("JVM [17]", "JVM [21]", "JS []/JVM [17]"), (Settings(made, "shared.jvmMain").TargetPlatform, Settings(made, "shared.benchMain").TargetPlatform, Settings(made, "shared.commonMain").TargetPlatform));
            Assert.Contains("\"jvmTarget\":\"17\"", Settings(made, "shared.jvmMain").CompilerArguments, StringComparison.Ordinal);
            Assert.Contains("example.Careful", Settings(made, "shared.benchMain").CompilerArguments, StringComparison.Ordinal);
        }
        // Another that has it as the owner does is said, as it has libraries of its own, and in no other way.
        KotlinProjection same = Of(Module("shared", benched with { Compilations = [bench with { Kotlin = Kotlin("17") }, .. Two.Compilations] }));
        Assert.Equal("it compiles shared:jvmMain too, which the server reads as compileKotlinJvm compiles it", Assert.Single(same.Gaps).Why);

        // One for an older Java: the owner's stands, and a shared set has the older.
        KotlinProjection older = Of(Module("shared", benched with { Compilations = [bench with { Kotlin = Kotlin("1.8") }, .. Two.Compilations] }));
        Assert.Equal(("JVM [17]", "JS []/JVM [1.8]"), (Settings(older, "shared.jvmMain").TargetPlatform, Settings(older, "shared.commonMain").TargetPlatform));

        // Several have it as their own: none of them is chosen.
        JvmKotlinSet both = new() { Owners = [new(TestKeys.Module("shared"), "compileKotlinJvm", "jvm"), new(TestKeys.Module("shared"), "compileKotlinDesktop", "desktop")], DependsOn = [TestKeys.Set("shared:commonMain")], Settings = Kotlin() };
        JvmPlatforms owned = With("jvmMain", set => set with { Kotlin = both }) with { Targets = [.. Two.Targets, new("desktop", "jvm")], Compilations = [Compiled("compileKotlinDesktop", "desktop", Kotlin("21"), "jvmMain", "commonMain"), .. Two.Compilations] };
        string[] either = [.. new[] { owned, Reversed(owned) }.Select(platforms =>
        {
            KotlinProjection made = Of(Module("shared", platforms));
            Assert.Equal(["compileKotlinDesktop", "compileKotlinJvm"], made.Gaps.Select(gap => gap.Of).Order(StringComparer.Ordinal));
            Assert.All(made.Gaps, gap => Assert.Contains("with another JVM target, and the server reads it by the source set's settings alone", gap.Why, StringComparison.Ordinal));
            KotlinModuleSettings jvm = Settings(made, "shared.jvmMain");
            return $"{jvm.TargetPlatform} {jvm.Kind} {jvm.CompilerArguments}";
        })];
        Assert.StartsWith("JVM [17]/JVM [21] source_set_holder M", either[0], StringComparison.Ordinal);
        Assert.Equal(either[0], either[1]);
    }

    /// <summary>Sets that a compilation has beside its own and what that refines are together in the build alone, and so are two of Java over one set.</summary>
    [Fact]
    public void WhatACompilationHasBesideItsOwnSetIsAGap()
    {
        KotlinProjection apart = Of(Module("shared", With("jsMain", set => set with { Kotlin = Own("compileKotlinJs", "js") })));
        Assert.Equal(("compileKotlinJs", "it compiles commonMain with jsMain, which does not refine it, and the server has each by itself"), (Assert.Single(apart.Gaps).Of, apart.Gaps[0].Why));
        KotlinProjection nobodys = Of(Module("shared", With("jsMain", set => set with { Kotlin = set.Kotlin! with { Owners = [], Settings = Kotlin() } })));
        Assert.Equal(("compileKotlinJs", "which of its source sets is its own is not known, so the server has each as one that is shared"), (Assert.Single(nobodys.Gaps).Of, nobodys.Gaps[0].Why));

        JvmCompilation Java(string name, int level) => new(new(TestKeys.Module("shared"), name), "java", "jvm", false, [TestKeys.Set("shared:jvmMain")]) { Options = new() { Release = level } };
        foreach (bool isFirst in new[] { true, false })
        {
            JvmCompilation[] java = [Java("compileJvmMainJava", 17), Java("compileJvmMainOldJava", 11)];
            KotlinProjection made = Of(Module("shared", Two with { Compilations = [.. isFirst ? java : java.Reverse(), .. Two.Compilations] }));
            Assert.Equal(("compileJvmMainOldJava", "it compiles the Java of shared:jvmMain too, for another Java or with another JDK, and the server reads it as compileJvmMainJava compiles it"), (Assert.Single(made.Gaps).Of, made.Gaps[0].Why));
            Assert.Equal("JDK_17", Assert.Single(made.Workspace!.JavaSettings, one => one.Module == "shared.jvmMain").LanguageLevelId);
        }
        Assert.Empty(Of(Module("shared", Two with { Compilations = [Java("compileJvmMainJava", 17), .. Two.Compilations] })).Gaps);
    }

    /// <summary>What the import could not read is said by the set or the module it is of, once each, and the rest is told.</summary>
    [Fact]
    public void WhatTheImportCouldNotReadIsSaidOnce()
    {
        const string Why = "it could not be read (IllegalStateException)", Note = "the SDK of Android: https://someone:hunter2@host.invalid is not read";
        JvmPlatforms lacking = With("jsMain", set => set with { Kotlin = set.Kotlin! with { Unread = new Dictionary<string, string> { ["friends"] = Why, ["sources"] = Why } } })
            with { Problems = [$"the source set jsMain: its friends: {Why}", $"the source set jsMain: its sources: {Why}", Note], IsRetained = true };
        KotlinProjection made = Of(Module("shared", lacking));
        Assert.Equal(["whose internal declarations it sees is not known, or not all: " + Why, "its source folders are not known, or not all: " + Why], made.Gaps.Where(gap => gap.Of == "shared:jsMain").Select(gap => gap.Why));
        Gap(made, "Kotlin is compiled for is as an earlier import had it");
        Assert.DoesNotContain("hunter2", Gap(made, "could be read: the SDK of Android: ").Why, StringComparison.Ordinal);
        Assert.Equal(4, made.Gaps.Count);
        Assert.Equal(["shared.commonMain", "shared.jsMain", "shared.jvmMain"], Names(made));
        // All of it is there, and that is said of nothing but a module that is not.
        Assert.Null(KotlinLeftOutWords.Of(made.Gaps));
        KotlinProjection beside = Of(Module("shared", Two), Module("lost", new JvmPlatforms([], [], []) { Problems = [Why] }));
        Assert.Equal((3, "The Kotlin language server does not have all of the Kotlin of :lost (what it is compiled for could not be read)."), (Names(beside).Length, KotlinLeftOutWords.Of(beside.Gaps)));
    }

    /// <summary>What the host says of an application, and of a library it is compiled with, as it comes over the wire and is kept.</summary>
    private static KotlinProjection Received(Action<JsonNode> app, Action<JsonNode>? library = null)
    {
        JsonNode Target() => JsonNode.Parse(File.ReadAllText(ProjectHostTests.Example("partial-target-android.json")))!["partial"]!["target"]!;
        JsonNode one = Target(), other = Target();
        app(one["platforms"]!);
        (other["id"], other["path"], other["displayName"], other["baseDirectory"]) = ("library", ":library", "library", "/work/android/library");
        other["platforms"]!["sourceSets"] = new JsonArray();
        other["platforms"]!["compilations"] = new JsonArray();
        JsonNode android = other["platforms"]!["android"]!;
        (android["variants"], android["selected"], android["selectedBy"], android["unselected"]) = (new JsonArray("debug", "release"), null, null, "it is used in more than one variant: debug by :app, release by :other");
        library?.Invoke(other["platforms"]!);
        HostBuildTarget Read(JsonNode target) => JsonSerializer.Deserialize<HostBuildTarget>(target.ToJsonString(), HostProtocol.Json)!;
        HostWorkspaceResult answer = new(1, Work, "gradle", Path.Combine(Work, "settings.gradle"), null, [new(":", Work)], [Read(one), Read(other)], null, null);
        return KotlinWorkspaceModels.Of(HostModel.ToSnapshot(JsonSerializer.Deserialize<HostWorkspaceResult>(JsonSerializer.Serialize(answer, HostProtocol.Json), HostProtocol.Json)!, new("/jdk", "24", 24, null)).Queries, Everything);
    }

    /// <summary>Android's own classes that are not known are a gap in whatever form that is said, from the host's answer to the projection; an empty list is no answer.</summary>
    [Fact]
    public void AnUnknownBootClasspathIsAGapAfterTheWholeRoundTrip()
    {
        const string Says = "Android's own classes are not known, so the server has none of them: ";
        KotlinProjection known = Received(_ => { }), unknown = Received(app => (app["android"]!["bootClasspath"], app["android"]!["unknown"]) = (null, "no Android SDK is found"));
        Assert.DoesNotContain(known.Gaps, gap => gap.Why.Contains(Says, StringComparison.Ordinal));
        Assert.Equal((":app", Says + "no Android SDK is found"), (Gap(unknown, Says).Module.Path, Gap(unknown, Says).Why));
        Assert.Throws<InvalidDataException>(() => Received(app => (app["android"]!["bootClasspath"], app["android"]!["unknown"]) = (new JsonArray(), "no Android SDK is found")));
        Assert.Throws<InvalidDataException>(() => Received(app => app["android"]!["bootClasspath"] = new JsonArray()));
    }

    /// <summary>Of a library that is not read in the variant an application is compiled with there is a gap that names the application, and no path of any variant.</summary>
    [Fact]
    public void ALibraryWithNoVariantIsAGapThatNamesWhatUsesIt()
    {
        KotlinProjection made = Received(_ => { });
        Assert.Equal(":library", Gap(made, "no variant of it is selected, so the server has none of it, though :app is compiled with it: it is used in more than one variant: debug by :app, release by :other").Module.Path);
        Assert.Contains(made.Gaps, gap => gap.Of == "app:freeDebug" && gap.Why == "full.jar on its classpath is not known for what it is: it is the variant debug of module library, of which none is read");
        string text = JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json);
        Assert.Contains("app.freeDebug", text, StringComparison.Ordinal);
        Assert.DoesNotContain("library/", text, StringComparison.Ordinal);
        Assert.DoesNotContain("full.jar", text, StringComparison.Ordinal);
        // Of a build that is asked for a variant there is none of, once for all.
        void None(JsonNode platforms)
        {
            JsonNode android = platforms["android"]!;
            (platforms["sourceSets"], platforms["compilations"]) = (new JsonArray(), new JsonArray());
            (android["selected"], android["selectedBy"], android["asked"], android["absent"], android["unselected"]) = (null, null, "request", true, "no variant is called gone: there are freeDebug");
        }
        KotlinProjection none = Received(None, None);
        Assert.Equal((":app", "no variant of it is selected, nor of :library, so the server has none of them: no variant is called gone: there are freeDebug"), (Assert.Single(none.Gaps).Module.Path, none.Gaps[0].Why));
        Assert.Empty(none.Workspace!.Modules);
    }

    [Fact]
    public void AndroidsOwnClassesThatWereNotReadAreAGap()
    {
        string[] boot = [Path.Combine(Work, "sdk", "android.jar"), Path.Combine(Work, "sdk", "stubs.jar")];
        JvmPlatforms app = new([new("android", "androidJvm")], [Set("shared:freeDebug", new() { Owners = [new(TestKeys.Module("shared"), "compileFreeDebugKotlin", "android", "freeDebug")] })],
            [new(new(TestKeys.Module("shared"), "compileFreeDebugKotlin", "android", "freeDebug"), "kotlin", "android", false, [TestKeys.Set("shared:freeDebug")]) { Kotlin = Kotlin("11") }])
        { Android = new(["freeDebug", "paidRelease"]) { Selected = "freeDebug", SelectedBy = JvmOptionOrigin.Inferred, BootClasspath = boot } };
        KotlinProjection known = Of(Module("shared", app)), unknown = Of(Module("shared", app with { Android = app.Android with { BootClasspath = null, Unknown = "it could not be read" } })),
            silent = Of(Module("shared", app with { Android = app.Android with { BootClasspath = null } })), empty = Of(Module("shared", app with { Android = app.Android with { BootClasspath = [], Unknown = "it could not be read" } }));
        Assert.Empty(known.Gaps);
        Assert.Equal(boot.Select(PathNames.Slashed), Assert.Single(known.Workspace!.Libraries).Roots.Select(root => root.Path));
        Assert.Equal(["library android:android-sdk provided", "moduleSource  ", "sdk 21 "], ModuleOf(known, "shared.freeDebug").Dependencies.Select(on => $"{on.Type} {on.Name} {on.Scope}"));
        Assert.Equal(("default", "JVM [11]", false), (Settings(known, "shared.freeDebug").Kind, Settings(known, "shared.freeDebug").TargetPlatform, Settings(known, "shared.freeDebug").IsTestModule));
        Assert.Equal("Android's own classes are not known, so the server has none of them: it could not be read", Assert.Single(unknown.Gaps).Why);
        Assert.Equal("Android's own classes are not known, so the server has none of them: the import does not say why", Assert.Single(silent.Gaps).Why);
        Assert.Equal(unknown.Gaps, empty.Gaps);
        Assert.Empty(unknown.Workspace!.Libraries);
    }

    /// <summary>All that the import has of a platform is told, needs no telling or is a gap: what is new there is to be thought of.</summary>
    [Fact]
    public void WhatBecomesOfAllThatIsKnownOfPlatformsIsSaid()
    {
        Type[] records = [typeof(JvmPlatforms), typeof(JvmKotlinTarget), typeof(JvmKotlinSet), typeof(JvmUsedSet), typeof(JvmAndroid)];
        Assert.Equal(records.SelectMany(type => type.GetProperties().Select(property => $"{type.Name}.{property.Name}")).Order(StringComparer.Ordinal), KotlinWorkspaceModels.PlatformTellings.Keys.Order(StringComparer.Ordinal));
        Assert.All(KotlinWorkspaceModels.PlatformTellings.Values, one => Assert.NotEmpty(one.Why));
    }
}
