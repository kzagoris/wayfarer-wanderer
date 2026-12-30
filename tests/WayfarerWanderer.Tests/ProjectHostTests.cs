using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The JVM project host's protocol, proved against the staged host before any evaluator: its first line,
/// partial answers and a result, an error, cancel, a crash mid-request and a hang, and the golden examples.</summary>
public sealed class ProjectHostTests
{
    private static readonly ProjectHostOptions Testing = new()
    {
        PingInterval = TimeSpan.FromMilliseconds(200),
        // A host's collection or a full machine is a silence too.
        MissedPings = 3 * (int)Math.Ceiling(TestRun.TimeScale),
        Environment = new Dictionary<string, string> { ["WAYFARER_HOST_TEST"] = "1" },
    };

    /// <summary>One host, kept running throughout: its first line names the protocol and the tooling JVM, partial answers
    /// arrive before the result, an error fails only its request, a cancel ends a request in the host, and a host with
    /// nothing to do outlasts several missed-ping intervals of silence.</summary>
    [Fact]
    public async Task OneHostNamesItselfAnswersInPartsSurvivesAnErrorAndACancelAndOutlastsSilence()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        ToolingJvm jvm = JdkEnvironment.Current.FindTooling();
        await using JvmProjectHost host = await JvmProjectHost.StartAsync(jvm, Testing, cancel);
        Assert.Equal(HostProtocol.Version, host.Ready.Protocol);
        Assert.True(PathNames.Same(Path.GetFullPath(jvm.Home), Path.GetFullPath(host.Ready.Java.Home)), $"{jvm.Home} vs {host.Ready.Java.Home}");
        Assert.Equal(jvm.Feature, host.Ready.Java.Feature);
        Assert.Equal(host.ProcessId, host.Ready.Pid);

        List<int> partials = [];
        JsonElement result = await host.RequestAsync("test.partials", new { count = 3 }, partial => partials.Add(partial.GetInt32()), cancel);
        Assert.Equal([0, 1, 2], partials);
        Assert.Equal(3, result.GetInt32());

        ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(
            () => host.RequestAsync("test.fail", new { reason = "no build here" }, cancel: cancel));
        Assert.Equal("no build here", failed.Reason);
        Assert.False(failed.HostEnded);
        // Of its own words only what surely is a secret is withheld.
        const string words = "primary key = customer_id2, a missing key: name2, see https://docs.example.org/guide.html#sec and -Drevision=3";
        failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => host.RequestAsync("test.fail", new { reason = words + " -Dpassword=hunter2" }, cancel: cancel));
        Assert.Equal(words + " -Dpassword=(withheld)", failed.Reason);
        Assert.Equal(0, (await host.RequestAsync("test.partials", new { count = 0 }, cancel: cancel)).GetInt32());

        using (CancellationTokenSource cancelling = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? outlasting = null;
            Task<JsonElement> request = host.RequestAsync("test.wait", null, _ => waiting.TrySetResult(), cancelling.Token, over => outlasting = over);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, cancel);
            await cancelling.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            // The wait ended with the cancel; the host says a moment later that the work has.
            Assert.NotNull(outlasting);
            await outlasting.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, cancel);
        }
        Assert.Equal(1, (await host.RequestAsync("test.partials", new { count = 1 }, cancel: cancel)).GetInt32());
        Assert.False(host.HasExited);

        await Wait.ForAsync(Testing.PingInterval * (Testing.MissedPings + 3), "a host that missed its pings would have ended itself", cancel);
        Assert.False(host.HasExited);
        Assert.Equal(0, (await host.RequestAsync("test.partials", new { count = 0 }, cancel: cancel)).GetInt32());
    }

    [Fact]
    public async Task ACrashMidRequestFailsItWithTheHostsLastWords()
    {
        // Not taken for hung while it crashes, which takes a busy machine longer than a few of the short pings.
        await using JvmProjectHost host = await JvmProjectHost.StartAsync(JdkEnvironment.Current.FindTooling(), Testing with { MissedPings = 600 }, TestContext.Current.CancellationToken);
        ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(
            () => host.RequestAsync("test.crash", null, cancel: TestContext.Current.CancellationToken));
        Assert.True(failed.HostEnded);
        Assert.Contains("wayfarer host test crash", failed.Reason, StringComparison.Ordinal);
        Assert.True(host.HasExited);
        await Assert.ThrowsAsync<ProjectHostFailed>(() => host.RequestAsync("test.partials", new { count = 1 }, cancel: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AHostThatStopsAnsweringIsEnded()
    {
        await using JvmProjectHost host = await StartAsync();
        Stopwatch waited = Stopwatch.StartNew();
        ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(
            () => host.RequestAsync("test.hang", null, cancel: TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, TestContext.Current.CancellationToken));
        Assert.True(failed.HostEnded);
        Assert.Contains("stopped answering", failed.Reason, StringComparison.Ordinal);
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10) * TestRun.TimeScale, $"took {waited.Elapsed}");
        await Wait.UntilAsync(() => host.HasExited);
    }

    [Fact]
    public async Task StartsFromAnotherWorkingDirectory()
    {
        string elsewhere = TestFolders.Create("wayfarer-host-cwd-");
        string before = Environment.CurrentDirectory;
        Environment.CurrentDirectory = elsewhere;
        try
        {
            string? jar = JvmProjectHost.Locate();
            Assert.NotNull(jar);
            Assert.True(File.Exists(jar));
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(jar)!, "lib", "gradle-tooling-api-9.7.1.jar")));
            await using JvmProjectHost host = await StartAsync();
            Assert.Equal(HostProtocol.Version, host.Ready.Protocol);
        }
        finally
        {
            Environment.CurrentDirectory = before;
            TestFolders.Delete(elsewhere);
        }
    }

    [Fact]
    public async Task AJvmTooOldIsRefusedWithItsReason()
    {
        ToolingJvm? old = JdkEnvironment.Current.ToolingJvms().FirstOrDefault(jvm => jvm.Feature < JdkEnvironment.Minimum);
        Assert.SkipWhen(old is null, "no JVM older than Java 21 is installed to refuse");
        ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(
            () => JvmProjectHost.StartAsync(old!, Testing, TestContext.Current.CancellationToken));
        Assert.Contains($"is Java {old!.Feature}", failed.Reason, StringComparison.Ordinal);
        Assert.Contains("needs Java 21 or later", failed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAbsentToolingJvmSaysWhatWasFoundAndWhatToDo()
    {
        ToolingJvmMissingException missing = Assert.Throws<ToolingJvmMissingException>(() => JdkEnvironment.Current.FindTooling(minimum: 999));
        Assert.Contains("needs Java 999 or later", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Settings", missing.Message, StringComparison.Ordinal);
        Assert.NotEmpty(missing.Found);
    }

    [Fact]
    public void GoldenExamplesReadIntoTheClientRecords()
    {
        HostReady ready = Value("ready.json", "result").Deserialize<HostReady>(HostProtocol.Json)!;
        Assert.Equal(HostProtocol.Version, ready.Protocol);
        Assert.Equal(24, ready.Java.Feature);

        HostImportPartial partial = Value("partial-target.json", "partial").Deserialize<HostImportPartial>(HostProtocol.Json)!;
        HostWorkspaceResult result = Value("result-import.json", "result").Deserialize<HostWorkspaceResult>(HostProtocol.Json)!;
        WorkspaceSnapshot whole = HostModel.ToSnapshot(result with { Targets = [.. result.Targets, partial.Target!] }, ready.Java);
        JvmModule app = whole.Module("app")!;
        Assert.Equal((":app", ":core"), (app.Key.Path, whole.Modules[0].Key.Path));
        Assert.Equal([":", ":tools"], whole.Builds.Select(build => build.Path));
        Assert.Equal("settings.gradle.kts", app.Key.Build.Owner.EntryFile);
        Assert.Equal(whole.Modules[0].SourceSet("main")!.Key, app.SourceSet("main")!.CompileClasspath[0].Target);
        Assert.Equal([app.Key], whole.Modules[0].Siblings.Select(sibling => sibling.Target));
        Assert.Equal("app", app.Id);
        Assert.Equal(22, app.CompileToolchain.LanguageVersion);
        JvmCompilerSettings compiler = app.SourceSet("main")!.Compiler!;
        Assert.Equal((17, true, JvmProcessing.On), (compiler.Release, compiler.Parameters, compiler.Processing));
        Assert.Equal(["module-info.java"], compiler.Excludes);
        Assert.Equal(["java.base/sun.nio.ch=ALL-UNNAMED"], compiler.AddExports);
        Assert.Equal(["/work/layouts/core/build/classes/java/main", "/m2/org/apache/commons/commons-lang3/3.17.0/commons-lang3-3.17.0.jar"], app.Classpath.Compile);
        Assert.Equal("core:main", app.SourceSet("main")!.CompileClasspath[0].ModuleRef);
        Assert.Equal("org.apache.commons:commons-lang3:3.17.0", app.SourceSet("main")!.CompileClasspath[1].Coordinates);
        Assert.Contains(app.SourceRoots, root => root.Kind == JvmSourceKind.MainResources);
        Assert.True(Assert.Single(app.MainClasses).Configured);
        Assert.Equal("main", app.MainClasses[0].SourceSet);

        HostImportPartial step = Value("partial-step.json", "partial").Deserialize<HostImportPartial>(HostProtocol.Json)!;
        Assert.Null(step.Target);
        Assert.Equal("Downloading OpenJDK26U-jdk_x64_windows_hotspot_26.0.2_1.zip from api.foojay.io: 80 / 138 MB",
            new ImportStep(1, step.Step!.Text, step.Step.Done, step.Step.Total).Shown);
        HostImportPartial output = Value("partial-output.json", "partial").Deserialize<HostImportPartial>(HostProtocol.Json)!;
        Assert.Equal("> Task :build-logic:compileKotlin", output.Output);
        Assert.Null(output.Step);
        Assert.Equal("app", Value("partial-target.json", "partial").Deserialize<HostImportPartial>(HostProtocol.Json)!.Target!.Id);

        WorkspaceSnapshot snapshot = HostModel.ToSnapshot(result, ready.Java);
        Assert.Equal(12, snapshot.Generation);
        Assert.Equal(JvmBuildSystem.Gradle, snapshot.BuildSystem);
        Assert.Equal(24, snapshot.Modules[0].ImportToolchain.LanguageVersion);
        Assert.Equal(8, snapshot.Modules[0].CompileToolchain.LanguageVersion);
        Assert.Equal("Could not resolve org.example:missing:1.0", snapshot.Modules[0].Problem);
        Assert.Equal(new JdkRequirement(null, 8, null, JdkRequirement.GradleToolchain), snapshot.Modules[0].CompileToolchain.Requirement);
        Assert.False(snapshot.Modules[0].CompileToolchain.Missing);
        Assert.True(snapshot.Modules[0].RuntimeToolchain.Missing);
        Assert.Equal(new JdkRequirement(null, 11, "temurin", JdkRequirement.GradleToolchain), snapshot.Modules[0].RuntimeToolchain.Requirement);
        Assert.Null(app.CompileToolchain.Requirement);
        Assert.Null(app.SourceSet("main")!.Jdk);
        JvmModule core = snapshot.Modules[0];
        Assert.Equal(["compileJava", "compileJava21Java", "compileKotlin", "compileProbeKotlin", "kotlin:shared"], core.Compilations.Select(one => one.Key.Name));
        Assert.Equal(core.Compilations[0].Key, core.SourceSet("main")!.Compile);
        Assert.Same(core.Compilations[0].Options, core.SourceSet("main")!.Compiler);
        Assert.Equal([core.SourceSet("main")!.Key], core.Compilations[1].Sets);
        Assert.Equal((21, JvmProcessing.Off, null), (core.Compilations[1].Options!.Release, core.Compilations[1].Options!.Processing, core.Compilations[1].Options!.ProcessorPath));
        Assert.Equal(["-Xplugin:Gen"], core.Compilations[1].Options!.OtherArguments);
        Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Unknown), core.Compilations[1].Options!.OriginOf(JvmOption.Arguments));
        Assert.Equal(new JvmToolchain(null, null, null), core.Compilations[1].Jdk);
        Assert.Equal((false, true), (core.Compilations[0].Observed, core.Compilations[1].Observed));
        JvmKotlinSettings full = core.Compilations[2].Kotlin!, probe = core.Compilations[3].Kotlin!;
        Assert.Equal(("kotlin", null, null), (core.Compilations[2].Language, core.Compilations[2].Options, core.Compilations[2].Unknown));
        Assert.Equal(("2.4.21", "2.3", "2.2", "17", "core", "/jdks/corretto-8", "8", "no-compatibility"),
            (full.PluginVersion, full.LanguageVersion, full.ApiVersion, full.JvmTarget, full.ModuleName, full.JdkHome, full.JdkRelease, full.JvmDefault));
        Assert.Equal((false, true, true, true, false, true), (full.NoJdk, full.NoStdlib, full.NoReflect, full.JavaParameters, full.Progressive, full.AllWarningsAsErrors));
        Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Effective, "jvmTarget 1.8"), full.SourceOf(JvmKotlinOption.JvmTarget));
        Assert.Equal(["example.Risky", "example.Risky"], full.OptIn!);
        Assert.Equal(["-Xcontext-parameters"], full.OtherArguments);
        Assert.Equal([new("org.jetbrains.kotlin.allopen", "annotation", "example.Open"), new("org.jetbrains.kotlin.allopen", "annotation", "example.Free")], full.PluginOptions!);
        Assert.Equal([1, 0], full.Friends!.Select(friend => friend.Sets.Count));
        Assert.Equal(core.SourceSet("main")!.Key, full.Friends![0].Sets[0]);
        Assert.Single(full.PluginClasspath!);
        Assert.Single(full.Generated!);
        Assert.Single(full.JavaOutputs!);
        Assert.Equal(("", 0, 0, 0), (probe.ApiVersion, probe.OptIn!.Count, probe.Arguments!.Count, probe.PluginOptions!.Count));
        Assert.Equal((null, JvmOptionOrigin.Unsupported, JvmOptionOrigin.Unknown), (probe.SourceOf(JvmKotlinOption.JvmTarget), probe.SourceOf(JvmKotlinOption.JdkRelease)!.Origin,
            probe.SourceOf(JvmKotlinOption.PluginClasspath)!.Origin));
        Assert.Equal((null, null, "the task that compiles its Kotlin is not known"), (core.Compilations[4].Kotlin, core.Compilations[4].Options, core.Compilations[4].Unknown));
        Assert.Empty(core.Compilations[4].Sets);
        Assert.Contains("in no source set", core.Compilations[4].Unplaced, StringComparison.Ordinal);
        Assert.Empty(app.SourceSet("main")!.Languages);
        Assert.Equal([":core:generateVersion"], Assert.Single(snapshot.Modules[0].SourceSet("main")!.Generators).Producers);
        Assert.Equal([new JvmSibling("app", "test-jar", "tests", "test") { Unresolved = "the build : has no module :app" }], snapshot.Modules[0].Siblings);
        JvmLanguageSources aspects = Assert.Single(snapshot.Modules[0].SourceSet("main")!.Languages);
        Assert.Equal(("aspectj", ":core:compileAspectj", "/work/layouts/core/src/main/java"), (aspects.Language, aspects.Task, Assert.Single(aspects.Folders)));
        Assert.Equal(new JdkRequirement(null, 22, "temurin", JdkRequirement.GradleToolchain), snapshot.Modules[0].SourceSet("main")!.Jdk!.Requirement);
        Assert.Contains(new MissingJdk(snapshot.Modules[0].Name, new JdkRequirement(null, 22, "temurin", JdkRequirement.GradleToolchain)), JdkEnvironment.Current.Missing(snapshot));
        Assert.False(snapshot.Modules[0].ImportToolchain.Missing);
        Assert.Contains(snapshot.Modules[0].SourceRoots, root => root.Kind == JvmSourceKind.Generated);
        Assert.Equal(3, snapshot.BuildInputs.Count);
        Assert.Equal(-1, snapshot.BuildInputs[2].Length);

        Assert.Equal("cancelled", HostReply.Read(File.ReadAllText(Example("error-cancelled.json")))!.Error);
        HostReply lacks = HostReply.Read(File.ReadAllText(Example("error-missing-jdk.json")))!;
        Assert.Contains("no JDK 21 was found", lacks.Error, StringComparison.Ordinal);
        Assert.Equal(new JdkRequirement(null, 21, "adoptium", JdkRequirement.GradleDaemon), lacks.Failure!.MissingJdk);
        Assert.Equal((null, "words"), (HostReply.Read("{\"id\":7,\"error\":\"words\",\"failure\":3}") is { } other ? (other.Failure, other.Error) : default));
        Assert.Equal("failed", HostReply.Read("{\"id\":7,\"error\":3}")!.Error);
        Assert.Contains("needs Java 21 or later", HostReply.Read(File.ReadAllText(Example("refused.json")))!.Error, StringComparison.Ordinal);
    }

    /// <summary>An answer too long to be read fails its request alone and is not held, and what the host logs is read on however long
    /// its lines are: one left unread would stop the host.</summary>
    [Fact]
    public async Task AnAnswerTooLongEndsItsRequestAndTheHostGoesOn()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        // Pings at their usual pace: writing two million characters may take the host more than the tests' one second on a busy machine.
        await using JvmProjectHost host = await JvmProjectHost.StartAsync(JdkEnvironment.Current.FindTooling(),
            Testing with { LongestAnswer = 50_000, PingInterval = TimeSpan.FromSeconds(5) }, cancel);
        System.Collections.Concurrent.ConcurrentQueue<string> logged = [];
        void Log(int process, string line) { if (process == host.ProcessId) logged.Enqueue(line); }
        JvmProjectHost.ErrorLine += Log;
        try
        {
            Task<JsonElement> waiting = host.RequestAsync("test.wait", null, cancel: cancel);
            foreach (object count in new object[] { new { count = 2_000_000 }, new { count = 2_000_000, partial = true } })
            {
                ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => host.RequestAsync("test.long", count, cancel: cancel));
                Assert.Equal("The JVM project host was not understood: an answer is longer than the 50000 characters Wayfarer reads.", failed.Reason);
                Assert.False(failed.HostEnded);
                Assert.Equal(1, (await host.RequestAsync("test.partials", new { count = 1 }, cancel: cancel)).GetInt32());
            }
            Assert.Equal(40_000, (await host.RequestAsync("test.long", new { count = 40_000 }, cancel: cancel)).GetString()!.Length);
            Assert.False(waiting.IsCompleted);
            Assert.False(host.HasExited);
            await Wait.UntilAsync(() => logged.Count(line => line.StartsWith("yyy", StringComparison.Ordinal)) == 3);
            Assert.All(logged, line => Assert.InRange(line.Length, 0, BoundedLineReader.Head));
        }
        finally
        {
            JvmProjectHost.ErrorLine -= Log;
        }
    }

    /// <summary>A host staged by another version is told by its first line, whatever else that says.</summary>
    [Theory]
    [InlineData("""{"id":0,"result":{"protocol":3,"java":{"home":"/jdk","version":"24","feature":24,"vendor":null},"pid":1}}""", "speaks protocol 3, and Wayfarer speaks 6")]
    [InlineData("""{"id":0,"result":{"protocol":5,"runtime":"/jdk"}}""", "speaks protocol 5, and Wayfarer speaks 6")]
    [InlineData("""{"id":0,"result":{"protocol":7,"runtime":"/jdk"}}""", "speaks protocol 7, and Wayfarer speaks 6")]
    [InlineData("""{"id":0,"result":{"java":null}}""", "did not say which protocol it speaks")]
    [InlineData("""{"id":0,"result":{"protocol":6}}""", "did not say which JVM it runs on")]
    [InlineData("""{"id":0,"result":{"protocol":6,"java":7}}""", "first line does not read")]
    [InlineData("""{"id":0,"result":{"proto""", "first line does not read")]
    public void AFirstLineThatIsNotThisVersionsSaysSo(string line, string said) =>
        Assert.Contains(said, Assert.Throws<ProjectHostFailed>(() => JvmProjectHost.ReadReady(line)).Reason, StringComparison.Ordinal);

    [Theory]
    [InlineData("""{"id":7,"result":{"targ""", 7)]
    [InlineData("""{ "id": 12 }""", 12)]
    [InlineData("""{"id":7""", null)]
    [InlineData("""{"result":{"id":7}}""", null)]
    [InlineData("Picked up JAVA_TOOL_OPTIONS", null)]
    public void WhoseALineIsThatDoesNotReadIsKnownByItsStart(string line, int? id) => Assert.Equal(id, HostReply.IdOf(line));

    [Fact]
    public void RequestsAreWrittenAsTheExamplesSay()
    {
        HostRequest request = new(7, HostProtocol.Import, new HostImportParams("/work/layouts", 12, null,
            new HostRequirement("temurin-24", 24, "temurin", JdkRequirement.Project), ["-slow"], null,
            [new HostJdk("temurin-24", "/jdks/temurin-24.0.2", "24.0.2", 24, "Eclipse Adoptium")],
            new Dictionary<string, string> { ["SHARED_LIBS"] = "/libs" }, [new HostLibrary("Shared", ["jar://$SHARED_LIBS$/shared.jar!/"], null, null)], "paidRelease"));
        JsonElement written = JsonSerializer.SerializeToElement(request, HostProtocol.Json);
        using JsonDocument expected = JsonDocument.Parse(File.ReadAllText(Example("request-import.json")));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, written), written.GetRawText());
        JsonElement cancel = JsonSerializer.SerializeToElement(new HostRequest(8, HostProtocol.Cancel, new HostCancelParams(7)), HostProtocol.Json);
        using JsonDocument expectedCancel = JsonDocument.Parse(File.ReadAllText(Example("request-cancel.json")));
        Assert.True(JsonElement.DeepEquals(expectedCancel.RootElement, cancel), cancel.GetRawText());
    }

    [Fact]
    public void AMissingJdkRequirementSurvivesAWarmReopen()
    {
        string root = TestFolders.Create("wayfarer-cache-jdk-");
        WorkspaceTrust.Trust(root);
        try
        {
            HostWorkspaceResult result = Value("result-import.json", "result").Deserialize<HostWorkspaceResult>(HostProtocol.Json)! with { Root = root };
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
            WorkspaceModelCache.Write(cache, new(result, new HostJvm(root, "21", 21, null), string.Empty, []));

            JvmModule module = Assert.Single(WorkspaceModelCache.Read(cache, root)!.Snapshot.Modules);
            Assert.True(module.RuntimeToolchain.Missing);
            Assert.Equal(new JdkRequirement(null, 11, "temurin", JdkRequirement.GradleToolchain), module.RuntimeToolchain.Requirement);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    private static Task<JvmProjectHost> StartAsync() =>
        JvmProjectHost.StartAsync(JdkEnvironment.Current.FindTooling(), Testing, TestContext.Current.CancellationToken);

    private static JsonElement Value(string file, string kind)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Example(file)));
        return document.RootElement.GetProperty(kind).Clone();
    }

    internal static string Example(string file) =>
        Repo.At("jvm", "project-host", "protocol", file);

}
