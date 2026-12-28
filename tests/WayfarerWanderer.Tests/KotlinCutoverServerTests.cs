using System.Collections.Concurrent;
using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The installed Kotlin server as production starts it: a session that imports the project, and the server that is given what came of it. How often the build was
/// evaluated is counted by the build itself, whoever had it evaluated (<see cref="KotlinExportProjects"/>).</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class KotlinCutoverServerTests
{
    private const string NoServer = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the Kotlin server to give it a project's model.";

    /// <summary>How long one answer may take, and how long the right errors of a file.</summary>
    /// <summary>More than a server's first look through a project may take (<see cref="KotlinServerInstall.FirstLook"/>), which its problems wait for: 23 s alone, over a minute on a busy machine.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(150);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static void Tell(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static async Task<T> InTimeAsync<T>(Task<T> asked, string what)
    {
        try { return await asked.WaitAsync(Longest, Cancel); }
        catch (TimeoutException) { throw new TimeoutException($"No answer in {Longest.TotalSeconds:0} seconds: {what}."); }
    }

    /// <summary>A project for one test, at a path no other has: the server keeps a model by the path. With it, where Wayfarer keeps what it knows of it between two sessions.</summary>
    private sealed record Opened(string System, string Root, string State, KotlinCountedRepository Repository)
    {
        private int expected;

        private int Evaluated => System == "maven" ? Repository.Asked : File.Exists(At(KotlinExportProjects.Settings)) ? File.ReadAllLines(At(KotlinExportProjects.Settings)).Length : 0;

        public string At(string file) => Path.Combine(Root, file);

        /// <summary>How many evaluations there were since the last time this was asked or said, where imports that were given up may or may not have come to one.</summary>
        public int CountsAnew()
        {
            int more = Evaluated - expected;
            expected = Evaluated;
            return more;
        }

        /// <summary>Says how many evaluations of the build there were since the last time this was said: exactly so many.</summary>
        public void Counts(int more, string of)
        {
            expected += more;
            Assert.True(Evaluated == expected, $"{System}: {of} makes {expected} evaluations of the build, and there were {Evaluated}.");
        }

        public void Write(string file, string text) => KotlinVariantImportTests.Write(Root, file, text);
    }

    private static async Task InAsync(string system, Func<Opened, Task> check, Func<KotlinCountedRepository, string>? create = null)
    {
        using KotlinCountedRepository repository = new();
        string root = create?.Invoke(repository) ?? KotlinExportProjects.Create(system, repository, "wayfarer kotlin cutover "), state = TestFolders.Create("wayfarer-cutover-state-");
        WorkspaceTrust.Trust(root);
        try { await check(new(system, root, state, repository)); }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    internal static KotlinProblem[] ErrorsOf(IReadOnlyList<JvmDiagnostic> of) => [.. of.Where(one => one.Severity == JvmDiagnosticSeverity.Error).Select(one => new KotlinProblem(one.StartLine + 1, one.Code ?? "-"))
        .Distinct().OrderBy(one => one.Line).ThenBy(one => one.Code, StringComparer.Ordinal)];

    /// <summary>One session on a project with its Kotlin server, from its opening to its close.</summary>
    private sealed class Running : IAsyncDisposable
    {
        private readonly Opened project;
        private readonly KotlinOfSession kotlin;
        private readonly Dictionary<string, (int Version, string Text)> texts = [];
        private int process;

        private Running(Opened project, Func<KotlinServerInstall>? server = null, KotlinModelOptions? options = null)
        {
            this.project = project;
            Imports = new(new ProjectHostImporter(), Path.Combine(project.State, WorkspaceModelCache.FileName));
            kotlin = new(project.Root, Imports, server, options);
        }

        /// <summary>A session that is not opened yet, whose servers are listened to, and whose models are written where a test sees them.</summary>
        public static Running Watched(Opened project, Watch watch) => new(project, watch.Install, new(Parent: watch.Models));

        public WorkspaceImportSession Imports { get; }

        public JvmLanguageSession Session => kotlin.Session;

        public JvmLanguageClient Client { get; private set; } = null!;

        /// <summary>Opens the project and starts the server at once, as the window does with a Kotlin file in front: what is accepted while it starts it is given then.</summary>
        public static async Task<Running> OpenAsync(Opened project, params string[] files)
        {
            Running made = new(project);
            try
            {
                await made.OpenAsync(files);
                return made;
            }
            catch
            {
                await made.DisposeAsync();
                throw;
            }
        }

        public async Task OpenAsync(params string[] files)
        {
            Stopwatch clock = Stopwatch.StartNew();
            Task<WorkspaceSnapshot?> opening = Imports.OpenAsync(project.Root, Cancel);
            await LaunchAsync();
            WorkspaceSnapshot snapshot = (await opening)!;
            Assert.False(Imports.State.IsStale);
            foreach (string file in files) await EditAsync(file, await File.ReadAllTextAsync(project.At(file), Cancel));
            if (Session.KotlinIsBehind(Client)) await kotlin.ReloadAsync(Client, snapshot, Cancel);
            if (Client.HasGivenModel) await HasNewestAsync();
            Tell($"{project.System}: opened, with the model in force, after {clock.Elapsed.TotalSeconds:0.0} s");
        }

        /// <summary>Starts a server, in the place of the one there was: it knows no text yet, and what became of its model is not waited for.</summary>
        public async Task LaunchAsync(CancellationToken? cancel = null)
        {
            Client = await kotlin.StartAsync(project.State, cancel ?? Cancel).WaitAsync(TimeSpan.FromMinutes(3) * TestRun.TimeScale, Cancel);
            process = Client.ServerProcessId!.Value;
            texts.Clear();
        }

        /// <summary>Ends the session alone, as the window does before it lets the server go.</summary>
        public ValueTask CloseSessionAsync()
        {
            Imports.Dispose();
            return kotlin.DisposeAsync();
        }

        /// <summary>The server answers by the newest model, and nothing is wrong with it.</summary>
        public async Task HasNewestAsync()
        {
            await Client.WaitForModelAsync(Cancel).WaitAsync(Longest, Cancel);
            await Wait.UntilAsync(() => Session.KotlinState is { IsWorking: false }, "the model to be settled", () => $"{Session.KotlinState}", Longest);
            KotlinModelState state = Session.KotlinState!;
            Assert.True(state is { InForce: > 0, IsStale: false, NeedsRestart: false, Reason: null } && state.InForce == state.Asked, $"{state}");
        }

        public async Task<WorkspaceSnapshot> ImportAsync()
        {
            WorkspaceSnapshot snapshot = (await Imports.RefreshAsync(project.Root, Cancel))!;
            Assert.False(Imports.State.IsStale);
            project.Counts(1, "an import");
            return snapshot;
        }

        /// <summary>Has the server given what was imported last; not waited for here.</summary>
        public Task ReloadAsync() => kotlin.ReloadAsync(Client, Imports.State.Current!, Cancel);

        public async Task ImportAndReloadAsync(string what)
        {
            await ImportAsync();
            Stopwatch clock = Stopwatch.StartNew();
            await ReloadAsync();
            await HasNewestAsync();
            Tell($"{project.System}: {what} in force after {clock.Elapsed.TotalSeconds:0.0} s");
        }

        /// <summary>Opens a file with a text that may be another than the disk's, or gives an open one a new text.</summary>
        public Task EditAsync(string file, string text)
        {
            int version = texts.GetValueOrDefault(file).Version + 1;
            texts[file] = (version, text);
            string uri = new Uri(project.At(file)).AbsoluteUri;
            return version == 1 ? Client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "kotlin", version, text } }, Cancel)
                : Client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version }, contentChanges = new[] { new { text } } }, Cancel);
        }

        /// <summary>Closes a file: the server is to have it as the disk does.</summary>
        public Task CloseAsync(string file)
        {
            texts.Remove(file);
            return Client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri = new Uri(project.At(file)).AbsoluteUri } }, Cancel);
        }

        public static KotlinProblem[] Errors(IReadOnlyList<JvmDiagnostic> of) => ErrorsOf(of);

        /// <summary>A file's errors as they are now; null where there is no full answer.</summary>
        public async Task<KotlinProblem[]?> PullAsync(string file) =>
            await InTimeAsync(Client.PullDiagnosticsAsync(project.At(file), Cancel), $"the errors of {file}") is { } said ? Errors(said) : null;

        /// <summary>Waits for a file's errors to be exactly these. None is not to be waited for: a file that was not looked at has none either.</summary>
        public async Task ErrsAsync(string file, params KotlinProblem[] problems)
        {
            Assert.NotEmpty(problems);
            string last = "";
            for (Stopwatch clock = Stopwatch.StartNew(); clock.Elapsed < Longest;)
            {
                KotlinProblem[]? now = await PullAsync(file);
                if (now?.SequenceEqual(problems) == true) return;
                last = now is null ? "not said" : now.Length == 0 ? "none" : string.Join(", ", now);
                await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "between asks of the language server", Cancel);
            }
            Assert.Fail($"The errors of {file} are {last}, not {string.Join(", ", problems)}. {Session.KotlinState}");
        }

        private (int Line, int Column) Place(string file, int line, string word)
        {
            string text = texts[file].Text.Split('\n')[line - 1];
            Assert.Contains(word, text, StringComparison.Ordinal);
            return (line - 1, text.LastIndexOf(word, StringComparison.Ordinal) + 1);
        }

        /// <summary>Where the last <paramref name="word"/> of a line is declared: the addresses, with a space between two; empty for nowhere.</summary>
        public async Task<string> DeclaredAsync(string file, int line, string word)
        {
            (int at, int column) = Place(file, line, word);
            return string.Join(' ', (await InTimeAsync(Client.DefinitionLocationsAsync(project.At(file), at, column, Cancel), $"the declaration of {word}")).Select(one => Uri.UnescapeDataString(one.Uri)));
        }

        /// <summary>What is offered after the first <paramref name="letters"/> letters of the last <paramref name="word"/> of a line.</summary>
        public async Task<string[]> CompletesAsync(string file, int line, string word, int letters)
        {
            (int at, int column) = Place(file, line, word);
            return [.. JvmMeasurementTests.Labels(await InTimeAsync(Client.RequestAsync("textDocument/completion",
                new { textDocument = new { uri = new Uri(project.At(file)).AbsoluteUri }, position = new { line = at, character = column - 1 + letters } }, Cancel), $"what completes {word}"))];
        }

        public async ValueTask DisposeAsync()
        {
            try { if (Client is not null) await Client.DisposeAsync(); }
            catch (ObjectDisposedException)
            {
                // The test let it go already.
            }
            finally
            {
                await kotlin.DisposeAsync();
                await Imports.WhenWrittenAsync();
                Imports.Dispose();
            }
            if (process != 0) await Wait.UntilAsync(() => !DotnetProcesses.Runs(process), "the server to end");
        }
    }

    // ---- the build is evaluated once --------------------------------------------------------------------

    /// <summary>A project opened for the first time is evaluated once, by Wayfarer; opened again, not at all, with the same answers; and once where a build file changed between the two,
    /// by which what it no longer has is an error.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task AProjectIsEvaluatedOnceAndNotAgainWhileItsModelHolds(string system) => InAsync(system, async project =>
    {
        const string Main = KotlinExportProjects.Main, Test = KotlinExportProjects.Test;
        async Task SeenAsync(Running on)
        {
            await on.ErrsAsync(Main, KotlinExportProjects.MainErrors);
            await on.ErrsAsync(Test, KotlinExportProjects.TestErrors);
            Assert.EndsWith("/lib/src/main/kotlin/lib/Lib.kt", await on.DeclaredAsync(Main, 7, "Pub"), StringComparison.Ordinal);
            Assert.Contains("commons-text-1.12.0", await on.DeclaredAsync(Test, 4, "WordUtils"), StringComparison.Ordinal);
            Assert.Contains(await on.CompletesAsync(Test, 4, "WordUtils", 2), label => label.StartsWith("WordUtils", StringComparison.Ordinal));
        }
        project.Counts(0, "making the project");
        await using (Running cold = await Running.OpenAsync(project, Main, Test))
        {
            await SeenAsync(cold);
            project.Counts(1, "the first opening, with the server's start and its answers,");
            // The counter counts: one more that is asked for is one more.
            KotlinExportProjects.OneMoreOptIn(project.Root, system);
            long asked = cold.Session.KotlinModel.Requests;
            await cold.ImportAndReloadAsync("another option");
            Assert.Equal(asked + 1, cold.Session.KotlinModel.Requests);
            await SeenAsync(cold);
            project.Counts(0, "a reload of the server's");
        }
        await ProjectHosts.ReleaseAsync(project.Root);

        await using (Running warm = await Running.OpenAsync(project, Main, Test))
        {
            await SeenAsync(warm);
            // Longer than an import that the server began at its start would take to come to the build.
            await Wait.ForAsync(TimeSpan.FromSeconds(10), "for an evaluation that nobody asked for", Cancel);
            project.Counts(0, "opening it again");
        }
        await ProjectHosts.ReleaseAsync(project.Root);

        string file = project.At(system == "gradle" ? "app/build.gradle.kts" : "app/pom.xml");
        KotlinVariantImportTests.Edit(file, system == "gradle" ? "testImplementation(\"org.apache.commons:commons-text:1.12.0\")" : "<dependency><groupId>org.apache.commons</groupId><artifactId>commons-text</artifactId><version>1.12.0</version><scope>test</scope></dependency>", "");
        await using Running stale = await Running.OpenAsync(project, Main, Test);
        await stale.ErrsAsync(Test, [new(4, KotlinExportProjects.Unknown), .. KotlinExportProjects.TestErrors]);
        await stale.ErrsAsync(Main, KotlinExportProjects.MainErrors);
        Assert.Equal("", await stale.DeclaredAsync(Test, 4, "WordUtils"));
        Assert.EndsWith("/" + Main, await stale.DeclaredAsync(Test, 3, "Secret"), StringComparison.Ordinal);
        project.Counts(1, "opening it with a build file that changed");
    });

    // ---- another selection ------------------------------------------------------------------------------

    private const string Probe = "lib/src/main/kotlin/lib/Probe.kt", Variant = "app/src/main/kotlin/example/Probe.kt";

    /// <summary>Another profile of Maven's, or another variant of Android's, is one evaluation, and then the server has what that one has and nothing of the one before, there and back.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("android")]
    [InlineData("maven")]
    public Task AnotherSelectionIsWhatTheServerAnswersBy(string system) => InAsync(system, async project =>
    {
        bool isMaven = system == "maven";
        string probe = isMaven ? Probe : Variant;
        void Choose(bool isFirst)
        {
            if (isMaven) ProjectJdk.WriteMavenProfiles(project.Root, [isFirst ? "text" : "codec"]);
            else project.Write(".wayfarer/project.json", $$"""{ "schema": 2, "androidVariant": "{{(isFirst ? "freeDebug" : "freeRelease")}}" }""");
        }
        if (isMaven)
        {
            static string Of(string id, string group, string version) => $"<profile><id>{id}</id><dependencies><dependency><groupId>{group}</groupId><artifactId>commons-{id}</artifactId><version>{version}</version></dependency></dependencies></profile>";
            KotlinVariantImportTests.Edit(project.At("lib/pom.xml"), "</project>", $"<profiles>{Of("text", "org.apache.commons", "1.12.0")}{Of("codec", "commons-codec", "1.17.1")}</profiles>\n</project>");
            project.Write(probe, "package lib\nval text = org.apache.commons.text.WordUtils.capitalize(\"a\")\nval codec = org.apache.commons.codec.digest.DigestUtils.md5Hex(\"a\")\nval sure: Int = \"text\"\n");
        }
        else project.Write(probe, "package example\nval debug = OnlyDebug()\nval release = OnlyRelease()\nval sure: Int = \"text\"\n");
        (string word, string to)[] lines = isMaven ? [("WordUtils", "commons-text-1.12.0"), ("DigestUtils", "commons-codec-1.17.1")] : [("OnlyDebug", "app/src/debug/kotlin/example/Kind.kt"), ("OnlyRelease", "app/src/release/kotlin/example/Kind.kt")];
        Choose(isFirst: true);
        await using Running on = await Running.OpenAsync(project, probe);
        async Task SeenAsync(bool isFirst)
        {
            await on.ErrsAsync(probe, new(isFirst ? 3 : 2, KotlinExportProjects.Unknown), new(4, KotlinExportProjects.WrongType));
            foreach (bool first in new[] { true, false })
            {
                (string word, string to) = lines[first ? 0 : 1];
                string declared = await on.DeclaredAsync(probe, first ? 2 : 3, word);
                if (first == isFirst) Assert.Contains(to, declared, StringComparison.Ordinal);
                else Assert.Equal("", declared);
            }
        }
        await SeenAsync(isFirst: true);
        project.Counts(1, "the first opening");
        foreach (bool isFirst in new[] { false, true })
        {
            Choose(isFirst);
            await on.ImportAndReloadAsync(isFirst ? "the first selection" : "the second selection");
            await SeenAsync(isFirst);
            project.Counts(0, "a reload of the server's");
        }
    }, system == "maven" ? null : _ =>
    {
        string root = KotlinVariantImportTests.Copy("kotlin-android");
        KotlinVariantImportTests.Edit(Path.Combine(root, "settings.gradle.kts"), "rootProject.name", $"rootDir.resolve(\"{KotlinExportProjects.Settings}\").appendText(\"once\\n\")\nrootProject.name");
        return root;
    });

    // ---- a reload ---------------------------------------------------------------------------------------

    private const string Other = "app/src/main/kotlin/app/Other.kt", Uses = "package app\n\nval calls = unsaved()\nval text = org.apache.commons.text.WordUtils.capitalize(\"a\")\nval sure: Int = \"text\"\n";

    private static readonly KotlinProblem NoCall = new(3, KotlinExportProjects.Unknown), NoText = new(4, KotlinExportProjects.Unknown), Sure = new(5, KotlinExportProjects.WrongType);

    /// <summary>A text that is not saved is what the server answers by before and after it is given a new model, in the same process; and what is asked while it takes that is answered by the
    /// new one, or not at all.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task AReloadKeepsUnsavedTextAndNavigation(string system) => InAsync(system, async project =>
    {
        const string Main = KotlinExportProjects.Main;
        project.Write(Other, Uses);
        string saved = await File.ReadAllTextAsync(project.At(Main), Cancel);
        await using Running on = await Running.OpenAsync(project, Main, Other);
        int? process = on.Client.ServerProcessId;
        await on.ErrsAsync(Other, NoCall, NoText, Sure);
        await on.EditAsync(Main, saved + "fun unsaved() = 1\nval late: Int = \"buffer\"\n");
        async Task UnsavedAsync(params KotlinProblem[] others)
        {
            await on.ErrsAsync(Other, others);
            Assert.EndsWith("/" + Main, await on.DeclaredAsync(Other, 3, "unsaved"), StringComparison.Ordinal);
            Assert.Contains(await on.CompletesAsync(Other, 3, "unsaved", 3), label => label.StartsWith("unsaved", StringComparison.Ordinal));
            Assert.Equal(saved, await File.ReadAllTextAsync(project.At(Main), Cancel));
        }
        KotlinProblem late = new(20, KotlinExportProjects.WrongType);
        await on.ErrsAsync(Main, [.. KotlinExportProjects.MainErrors, late]);
        await UnsavedAsync(NoText, Sure);
        Assert.Equal("", await on.DeclaredAsync(Other, 4, "WordUtils"));

        KotlinExportProjects.UseText(project.Root, system, use: true);
        project.Counts(1, "the first opening");
        await on.ImportAsync();
        Task reload = on.ReloadAsync();
        // Asked from the first moment on, again and again: what only the new model has, and what only the text that is not saved has.
        List<string> early = [];
        for (int at = 0; at < 400 && (!reload.IsCompleted || at < 10); at++)
        {
            foreach ((int line, string word, string to) in new[] { (4, "WordUtils", "commons-text-1.12.0"), (3, "unsaved", "/" + Main) })
            {
                string said;
                try { said = await on.DeclaredAsync(Other, line, word); }
                catch (KotlinAnswerNotCurrentException notYet) { said = notYet.Message.Length > 0 ? "not yet" : ""; }
                early.Add(said == "not yet" ? said : said.Contains(to, StringComparison.Ordinal) ? "right" : $"{word}: \"{said}\"");
            }
        }
        await reload;
        Tell($"{system}: asked from the reload on, {string.Join("; ", early.GroupBy(one => one).Select(one => $"{one.Count()} times {one.Key}"))}");
        Assert.All(early, said => Assert.True(said is "right" or "not yet", said));
        Assert.Contains("right", early);
        await on.HasNewestAsync();
        KotlinProblem[] withText = [.. KotlinExportProjects.MainErrors.Where(one => one.Line != 10)];
        await on.ErrsAsync(Main, [.. withText, late]);
        await UnsavedAsync(Sure);
        Assert.Contains("commons-text-1.12.0", await on.DeclaredAsync(Other, 4, "WordUtils"), StringComparison.Ordinal);

        // As it was saved.
        await on.EditAsync(Main, saved);
        await on.ErrsAsync(Main, withText);
        await on.ErrsAsync(Other, NoCall, Sure);
        Assert.Equal("", await on.DeclaredAsync(Other, 3, "unsaved"));
        Assert.Contains("commons-text-1.12.0", await on.DeclaredAsync(Other, 4, "WordUtils"), StringComparison.Ordinal);
        Assert.Equal(process, on.Client.ServerProcessId);
        Assert.False(on.Client.HasExited);
        project.Counts(0, "all of it");
    });

    /// <summary>A file that is wrong by the model before and by the next never reads as clean: not when asked, from the moment the next is given until 5 seconds after it is in force,
    /// nor by what is shown of it unasked.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task AFileThatIsWrongNeverReadsAsCleanAroundAReload(string system) => InAsync(system, async project =>
    {
        project.Write(Other, Uses);
        await using Running on = await Running.OpenAsync(project, Other);
        project.Counts(1, "the first opening");
        await on.ErrsAsync(Other, NoCall, NoText, Sure);
        ConcurrentQueue<string> shown = [];
        List<string> wrong = [];
        string path = PathNames.Canonical(project.At(Other));
        on.Client.DiagnosticsChanged += (of, _, said) => { if (PathNames.Same(of, path)) shown.Enqueue(string.Join(", ", Running.Errors(said))); };
        foreach (string what in new[] { "a dependency more", "the same again", "an option more", "a dependency fewer" })
        {
            bool isMore = what != "a dependency fewer";
            // Before the import: from then on whoever asks has the server given the next.
            string before = string.Join(", ", (await on.PullAsync(Other))!), after = string.Join(", ", isMore ? new[] { NoCall, Sure } : [NoCall, NoText, Sure]);
            if (what != "the same again")
            {
                if (what == "an option more") KotlinExportProjects.OneMoreOptIn(project.Root, system);
                else KotlinExportProjects.UseText(project.Root, system, use: isMore);
                await on.ImportAsync();
            }
            Dictionary<string, int> asked = [], settled = [];
            Task reload = on.ReloadAsync();
            async Task AskAsync(Dictionary<string, int> into)
            {
                string said;
                try { said = await on.PullAsync(Other) is { } now ? now.Length == 0 ? "none" : string.Join(", ", now) : "not said"; }
                catch (KotlinAnswerNotCurrentException) { said = "not yet"; }
                into[said] = into.GetValueOrDefault(said) + 1;
                await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "between asks of the language server", Cancel);
            }
            while (!reload.IsCompleted) await AskAsync(asked);
            await reload;
            await on.HasNewestAsync();
            for (Stopwatch clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(5);) await AskAsync(settled);
            static string Said(Dictionary<string, int> of) => string.Join("; ", of.Select(one => $"{one.Value} times {one.Key}"));
            Tell($"{system}: {what}: while it was read {Said(asked)}. After: {Said(settled)}. Shown unasked: {string.Join("; ", shown.Distinct())}");
            wrong.AddRange(asked.Keys.Except([before, after, "not yet", "not said"]).Select(said => $"{what}, while it was read: {said}"));
            wrong.AddRange(settled.Keys.Except([after, "not said"]).Select(said => $"{what}, once it was in force: {said}"));
            wrong.AddRange(shown.Except([before, after]).Select(said => $"{what}, shown unasked: \"{said}\""));
            Assert.Contains(after, settled.Keys);
            if (shown.LastOrDefault() is { } last && last != after) wrong.Add($"{what}, shown at last: \"{last}\"");
            shown.Clear();
        }
        Assert.Empty(wrong);
        project.Counts(0, "the reloads");
    });

    /// <summary>What an agent is told of a file's problems, which it asks of files that are not open too: the errors there are, and "none" only of a file that has none. The same before and after a reload.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task TheProblemsOfAFileAreKnownWhetherItIsOpenOrNot() => InAsync("maven", async project =>
    {
        const string Clean = "app/src/main/kotlin/app/Clean.kt", Text = "package app\n\nval clean: Int = 1\n";
        project.Write(Other, Uses);
        project.Write(Clean, Text);
        await using Running on = await Running.OpenAsync(project);
        project.Counts(1, "the first opening");
        List<string> wrong = [];
        static string Said(KotlinProblem[] errors) => errors.Length == 0 ? "no error" : string.Join(", ", errors);
        async Task AskAsync(string file, string when, params KotlinProblem[] problems)
        {
            string said;
            Stopwatch clock = Stopwatch.StartNew();
            try { said = await InTimeAsync(on.Client.SureDiagnosticsAsync(project.At(file), Cancel), $"the problems of {file}") is { } list ? Said(Running.Errors(list)) : "not asked"; }
            catch (Exception error) when (error is InvalidOperationException) { said = error.GetType().Name + " " + error.Message; }
            Tell($"{Path.GetFileName(file)}, {when}: {said} ({clock.Elapsed.TotalSeconds:0.00} s)");
            string right = Said(problems);
            if (said != right) wrong.Add($"{Path.GetFileName(file)}, {when}: {said}, not {right}");
        }
        async Task AllAsync(string when)
        {
            await AskAsync(Other, when + ", closed", NoCall, NoText, Sure);
            await AskAsync(Clean, when + ", closed");
            await on.EditAsync(Other, Uses);
            await on.EditAsync(Clean, Text);
            await AskAsync(Other, when + ", open", NoCall, NoText, Sure);
            await AskAsync(Clean, when + ", open");
            await on.CloseAsync(Other);
            await on.CloseAsync(Clean);
        }
        await AllAsync("at first");
        long asked = on.Session.KotlinModel.Requests;
        WorkspaceSnapshot had = on.Imports.State.Current!;
        await on.ImportAndReloadAsync("the same again");
        Assert.Same(had, on.Imports.State.Current);
        Assert.Equal(asked, on.Session.KotlinModel.Requests);
        await AllAsync("after the same model");
        KotlinExportProjects.OneMoreOptIn(project.Root, "maven");
        await on.ImportAndReloadAsync("another option");
        Assert.Equal(asked + 1, on.Session.KotlinModel.Requests);
        await AllAsync("after a reload");
        // Written by the agent itself a moment ago: closed, the server answers by what it read of it before, as it hears of the disk by itself and later. So the window gives it the text for the question.
        const string Wrong = "package app\n\nval clean: Int = \"text\"\n";
        project.Write(Clean, Wrong);
        await on.EditAsync(Clean, Wrong);
        await AskAsync(Clean, "written on the disk, opened for the question", new KotlinProblem(3, KotlinExportProjects.WrongType));
        await on.CloseAsync(Clean);
        Assert.Empty(wrong);
    });

    // ---- what a build makes -----------------------------------------------------------------------------

    /// <summary>Kotlin that a task writes into a folder that was not there at the import is known once Wayfarer has built it, with the build evaluated for that build alone.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task WhatABuildGeneratesIsKnownAfterIt() => InAsync("gradle", async project =>
    {
        const string Main = KotlinExportProjects.Main;
        await using Running on = await Running.OpenAsync(project, Main);
        project.Counts(1, "the first opening");
        string generated = KotlinExportProjects.Generated(project.Root, "gradle");
        Assert.False(Directory.Exists(generated));
        await on.ErrsAsync(Main, KotlinExportProjects.MainErrors);
        Assert.Equal("", await on.DeclaredAsync(Main, 12, "Made"));
        // A build that made nothing it waits for: nothing is given again.
        long asked = on.Session.KotlinState!.Asked;
        Assert.False(await on.Session.TakeBuiltAsync(Cancel));
        Assert.Equal(asked, on.Session.KotlinState!.Asked);

        ProcessResult built = await new JvmBuild().RunAsync(on.Imports.State.Current!, new JvmBuildRequest(project.Root, "app", "generate", []), cancellationToken: Cancel);
        Assert.True(built.ExitCode == 0, $"The build ended with {built.ExitCode}.");
        project.Counts(1, "the build that generates");
        Assert.False(await on.Session.TakeBuiltAsync(Cancel));
        await on.HasNewestAsync();
        await on.ErrsAsync(Main, [.. KotlinExportProjects.MainErrors.Where(one => one.Line != 12)]);
        Assert.EndsWith("/app/build/generated/probe/Made.kt", await on.DeclaredAsync(Main, 12, "Made"), StringComparison.Ordinal);
        project.Counts(0, "what the server was given after it");
    });

    // ---- a project IntelliJ builds itself ---------------------------------------------------------------

    /// <summary>A project of IntelliJ's own is read by the server itself, and the session says so.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task AProjectOfIntelliJsIsReadByTheServerItself() => InAsync("idea", async project =>
    {
        const string Use = "app/src/example/app/Use.kt";
        await using Running on = await Running.OpenAsync(project, Use);
        Assert.Equal(JvmBuildSystem.Idea, on.Imports.State.Current!.BuildSystem);
        Assert.Equal((false, null), (on.Client.HasGivenModel, on.Session.KotlinState));
        Assert.Equal(new(false, "It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler."), on.Session.KotlinRoute);
        // For its first 20 seconds or so it finds nothing wrong in any file, and says so.
        await on.ErrsAsync(Use, new KotlinProblem(4, KotlinExportProjects.WrongType));
        Assert.EndsWith("/core/src/example/core/Core.kt", await on.DeclaredAsync(Use, 3, "Core"), StringComparison.Ordinal);
    }, _ =>
    {
        string root = WorkspaceImportTests.Copy("idea/multi");
        KotlinVariantImportTests.Write(root, "core/src/example/core/Core.kt", "package example.core\n\nclass Core\n");
        KotlinVariantImportTests.Write(root, "app/src/example/app/Use.kt", "package example.app\n\nval core = example.core.Core()\nval wrong: Int = \"text\"\n");
        return root;
    });
}
