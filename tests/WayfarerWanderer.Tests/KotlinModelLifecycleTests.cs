using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using Project = WayfarerWanderer.Tests.KotlinExportWritingTests.Project;

namespace WayfarerWanderer.Tests;

/// <summary>How the Kotlin server's model is written, given, refused, put back and let go, by a server made by hand that reads the real file: no build tool and no server runs.</summary>
public sealed class KotlinModelLifecycleTests
{
    private const string Good = "271.3588.0";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <summary>A server by hand: it reads the file as it is asked to and as it starts, and says how that ended.</summary>
    private sealed class Stand : IAsyncDisposable
    {
        private readonly KotlinModelLifecycle models;
        private readonly string root;
        private readonly List<string> reads = [];

        public Stand(KotlinModelLifecycle models, string root, string language = "kotlin")
        {
            (this.models, this.root) = (models, root);
            Transport = new() { Responder = AnswerAsync };
            Client = JvmLanguageClient.Attach(Transport, language, root, ready: false);
        }

        public InMemoryLanguageTransport Transport { get; }

        public JvmLanguageClient Client { get; }

        /// <summary>The libraries that the file named at each time it was read.</summary>
        public string[] Reads { get { lock (reads) return [.. reads]; } }

        /// <summary>What it has now; null for none.</summary>
        public string? Has { get; private set; }

        /// <summary>How the import of a file ends, by its libraries; null where nothing is said of it.</summary>
        public Func<string, string?> Ends { get; set; } = _ => "SUCCESS";

        /// <summary>What an import waits for once it has begun.</summary>
        public Func<string, Task> Reading { get; set; } = _ => Task.CompletedTask;

        /// <summary>What it does with a file in place of the usual, once it has read it: null for the usual.</summary>
        public Func<string, Task>? Instead { get; set; }

        /// <summary>What it answers to anything else.</summary>
        public Func<string, JsonElement, Task<object?>> Answers { get; set; } = (_, _) => Task.FromResult<object?>(null);

        public string[] Asked => [.. Transport.Sent.Where(sent => sent.TryGetProperty("id", out _) && sent.TryGetProperty("method", out _)).Select(sent => sent.GetProperty("method").GetString()!)];

        /// <summary>Starts it with the file; answers why it could not be.</summary>
        public async Task<string?> StartAsync(string? version = Good)
        {
            string? why = await Client.FollowModelAsync(models, version, Cancel).WaitAsync(Longest, Cancel);
            if (why is null) _ = Task.Run(ReadAsync, Cancel);
            return why;
        }

        public async Task<KotlinModelState> StartedAsync()
        {
            Assert.Null(await StartAsync());
            return await SettledAsync(models);
        }

        public async Task ReadAsync()
        {
            string named;
            using (JsonDocument file = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(models.Folder, "workspace.json"), Cancel)))
                named = string.Join(',', file.RootElement.GetProperty("libraries").EnumerateArray().Select(library => library.GetProperty("name").GetString()!.Split(':')[1]));
            lock (reads) reads.Add(named);
            if (Instead is { } other)
            {
                await other(named);
                return;
            }
            Says('B');
            await Reading(named);
            if (Ends(named) is not { } status) return;
            Has = status == "SUCCESS" ? named : null;
            Finishes(status, $"{named} at https://me:hunter2@host/x");
        }

        /// <summary>One word of its imports, by itself or not: B as one begins, C as one is given up, S and F as one ends well or not. What it has is then of the libraries last read.</summary>
        public void Says(char word)
        {
            if (word == 'B') Transport.RaiseNotification("intellij/importLog", new { message = "Importing with Json", started = true });
            else if (word == 'C') Transport.RaiseNotification("intellij/workspaceImportState", new { phase = "CANCELLED", folders = Array.Empty<object>() });
            else Finishes(word == 'S' ? "SUCCESS" : "FAILED", "it fails");
        }

        public void Finishes(string status, string? message = null) => Transport.RaiseNotification("intellij/workspaceImportState",
            new { phase = "FINISHED", folders = new[] { new { folderUri = new Uri(models.Folder).AbsoluteUri, tool = "json", status, message } } });

        private async Task<JsonElement?> AnswerAsync(string method, JsonElement message, CancellationToken cancel)
        {
            if (method == "intellij/reloadWorkspace")
            {
                Assert.Equal($$$"""{"initializationOptions":{"bundles":[],"projects":[{"type":"json","path":"{{{new Uri(models.Folder).AbsoluteUri}}}"}]}}""", message.GetProperty("params").GetRawText());
                await ReadAsync();
                return null;
            }
            return await Answers(method, message).WaitAsync(cancel) is { } said ? JsonSerializer.SerializeToElement(said) : null;
        }

        public string At(string name) => Path.Combine(root, name);

        public Task EditAsync(string path, int version) => Client.NotifyAsync(version == 1 ? "textDocument/didOpen" : "textDocument/didChange",
            new { textDocument = new { uri = new Uri(path).AbsoluteUri, version, text = "" } }, Cancel);

        public void Publishes(string path, int? version, params string[] problems) =>
            Transport.RaiseNotification("textDocument/publishDiagnostics", new { uri = new Uri(path).AbsoluteUri, version, diagnostics = Problems(problems) });

        public static object[] Problems(params string[] problems) => [.. problems.Select(message => new { severity = 1, message, range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } } })];

        public string[] Shown(string path) => [.. Client.Diagnostics.GetValueOrDefault(PathNames.Canonical(path), []).Select(one => one.Message)];

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>A project with the owner of its Kotlin model and the export that makes.</summary>
    private sealed class Setting(Project project, TimeSpan? longest) : IAsyncDisposable
    {
        private KotlinWorkspaceExport? export;

        public Project Project => project;

        public KotlinWorkspaceExport? Export => export;

        public Action<KotlinWorkspaceExport>? Made { get; set; }

        public KotlinModelLifecycle Models => field ??= new(() =>
        {
            export = new(project.Root, project.Exports, most: 1024 * 1024);
            Made?.Invoke(export);
            return export;
        }, longest);

        public async Task<KotlinModelState> GiveAsync(params string[] libraries) => await Models.GiveAsync(await project.ImportAsync(libraries), cancel: Cancel).WaitAsync(Longest, Cancel);

        public Stand Server() => new(Models, project.Root);

        /// <summary>Every file there is of the exports, but for what says whose a folder is.</summary>
        public string[] Files => [.. Directory.EnumerateFiles(project.Exports, "*", SearchOption.AllDirectories).Select(file => Path.GetFileName(file)).Where(name => name != "owner").Order(StringComparer.Ordinal)];

        public ValueTask DisposeAsync() => Models.DisposeAsync();
    }

    private static Task InAsync(Func<Setting, Task> check, TimeSpan? longest = null) => KotlinExportWritingTests.InAsync(async project =>
    {
        await using Setting setting = new(project, longest);
        await check(setting);
    });

    private static async Task<KotlinModelState> SettledAsync(KotlinModelLifecycle models)
    {
        await Wait.UntilAsync(() => !models.State.IsWorking, "the Kotlin model to be settled", () => models.State.ToString());
        return models.State;
    }

    private static TaskCompletionSource Hold() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Is(KotlinModelState state, long inForce, long asked, bool isStale, string? reason)
    {
        Assert.Equal((inForce, asked, isStale, false, false), (state.InForce, state.Asked, state.IsStale, state.IsWorking, state.NeedsRestart));
        if (reason is null) Assert.Null(state.Reason);
        else Assert.Contains(reason, state.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", state.Reason ?? "", StringComparison.Ordinal);
    }

    // ---- 1, 2: write, then start or reload; what the import's state says ----------------------------

    /// <summary>What is asked once a newer model was given is answered by that one, though the server has not been asked to read it yet.</summary>
    [Fact]
    public Task WhatIsAskedWhileAModelIsWrittenIsAnsweredByIt() => InAsync(async setting =>
    {
        await setting.GiveAsync("one");
        await using Stand server = setting.Server();
        await server.StartedAsync();
        string file = Path.Combine(TestFolders.Create("wayfarer-asked-"), "Main.kt");
        server.Answers = (method, _) => Task.FromResult<object?>(method == "textDocument/definition" && server.Has == "two"
            ? new[] { new { uri = new Uri(file).AbsoluteUri, range = new { start = new { line = 2, character = 0 }, end = new { line = 2, character = 1 } } } } : Array.Empty<object>());
        Assert.Empty(await server.Client.DefinitionLocationsAsync(file, 0, 0, Cancel).WaitAsync(Longest, Cancel));
        Task<IReadOnlyList<JvmLocation>>? asked = null;
        setting.Models.Asking = () => asked ??= server.Client.DefinitionLocationsAsync(file, 0, 0, Cancel);
        await setting.GiveAsync("two");
        Assert.Equal(2, Assert.Single(await asked!.WaitAsync(Longest, Cancel)).Line);
    });

    [Fact]
    public Task AServerIsStartedAndAskedOnlyWithAFileThatIsThere() => InAsync(async setting =>
    {
        await using Stand none = setting.Server(), old = setting.Server(), server = setting.Server();
        Assert.Contains("no model", await none.StartAsync(), StringComparison.Ordinal);
        Is(await setting.GiveAsync("one"), 0, 1, false, null);
        Assert.Contains("too old", await old.StartAsync("271.2085.0"), StringComparison.Ordinal);
        Assert.Equal((0, 0), (none.Reads.Length, old.Reads.Length));

        Is(await server.StartedAsync(), 1, 1, false, null);
        Assert.True(server.Client.IsReady);
        Is(await setting.GiveAsync("two"), 2, 2, false, null);
        Assert.Equal(["one", "two"], server.Reads);
        Assert.Equal(["intellij/reloadWorkspace"], server.Asked);
        // The file is taken away: there is nothing to start with, and an earlier session's model is not to be answered by.
        File.Delete(setting.Export!.File);
        await using Stand late = setting.Server();
        Assert.Contains("no model", await late.StartAsync(), StringComparison.Ordinal);
        Assert.Equal(0, setting.Models.State.InForce);
    });

    // ---- 3: refused ----------------------------------------------------------------------------------

    [Fact]
    public Task WhatItTookLastIsGivenAgainOnceWhereItRefusesTheNext() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        server.Ends = named => named.StartsWith("bad", StringComparison.Ordinal) ? "FAILED" : "SUCCESS";
        await setting.GiveAsync("one");
        await server.StartedAsync();
        await setting.GiveAsync("two");
        string two = File.ReadAllText(setting.Export!.File);
        // Its request is answered as a good one's is.
        Is(await setting.GiveAsync("bad"), 2, 3, true, "could not read the project's model.");
        Assert.Equal(["one", "two", "bad", "two"], server.Reads);
        Assert.Equal(("two", two), (server.Has, File.ReadAllText(setting.Export.File)));
        // Another that is refused: it goes back to the same.
        Is(await setting.GiveAsync("bad2"), 2, 4, true, "could not read the project's model.");
        Assert.Equal(["one", "two", "bad", "two", "bad2", "two"], server.Reads);
        // Then a good one, and nothing is left to say.
        Is(await setting.GiveAsync("three"), 5, 5, false, null);
        Assert.Equal("three", server.Has);
        Assert.Equal(["kept.json", "workspace.json"], setting.Files);
    });

    [Fact]
    public Task WhereTheOneBeforeIsRefusedTooThereIsNoneAndNoMoreIsAsked() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        server.Ends = named => named == "good" ? "SUCCESS" : "FAILED";
        KotlinModelState state = await setting.GiveAsync("bad");
        Is(state, 0, 2, false, "could not read the project's model.");
        Assert.Contains("given to it again, and it has none now", state.Reason, StringComparison.Ordinal);
        Assert.Equal(["one", "bad", "one"], server.Reads);
        Assert.Empty(setting.Files);
        // A write that gives nothing has nothing to put back either.
        setting.Project.Models.As = snapshot => snapshot with { Modules = [] };
        Is(await setting.GiveAsync(), 0, 3, false, "no Kotlin");
        Assert.Equal(3, server.Reads.Length);
        setting.Project.Models.As = snapshot => snapshot;
        Is(await setting.GiveAsync("good"), 4, 4, false, null);
        Assert.Equal(["one", "bad", "one", "good"], server.Reads);
    });

    [Fact]
    public Task WhereNothingWasEverTakenThereIsNoneAndItIsSaid() => InAsync(async setting =>
    {
        await using Stand server = setting.Server(), next = setting.Server();
        server.Ends = named => named == "good" ? "SUCCESS" : "FAILED";
        await setting.GiveAsync("bad");
        KotlinModelState state = await server.StartedAsync();
        Is(state, 0, 1, false, "could not read the project's model.");
        Assert.Contains("has no model of the project", state.Reason, StringComparison.Ordinal);
        Assert.Equal(["bad"], server.Reads);
        Assert.DoesNotContain("intellij/reloadWorkspace", server.Asked);
        // Nor is another started with what was refused.
        Assert.Contains("could not read the project's model.", await next.StartAsync(), StringComparison.Ordinal);
        Assert.Empty(next.Reads);
        await setting.GiveAsync("good");
        Is(await next.StartedAsync(), 2, 2, false, null);
    });

    /// <summary>What the server before took, and this one does not, is not given to this one twice.</summary>
    [Fact]
    public Task WhatANewServerRefusesIsNotGivenToItAgain() => InAsync(async setting =>
    {
        await using Stand old = setting.Server(), server = setting.Server();
        await setting.GiveAsync("one");
        Is(await old.StartedAsync(), 1, 1, false, null);
        server.Ends = named => named == "one" ? "FAILED" : "SUCCESS";
        Is(await server.StartedAsync(), 0, 1, false, "could not read the project's model.");
        Assert.Equal(["one"], server.Reads);
        Is(await setting.GiveAsync("two"), 2, 2, false, null);
    });

    /// <summary>A server that reads its file again with nobody asking, and loses it, is given it again once.</summary>
    [Fact]
    public Task AModelThatIsLostIsGivenAgainOnce() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        server.Finishes("FAILED", "gone");
        Is(await SettledAsync(setting.Models), 1, 1, false, null);
        Assert.Equal(["one", "one"], server.Reads);
        server.Finishes("FAILED", "gone again");
        Is(await SettledAsync(setting.Models), 0, 1, false, "could not read the project's model.");
        Assert.Equal(2, server.Reads.Length);
        Is(await setting.GiveAsync("two"), 2, 2, false, null);
    });

    // ---- 4: a write that gives nothing ----------------------------------------------------------------

    [Fact]
    public Task WhereNothingIsWrittenTheServerKeepsWhatItHas() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        Is(await setting.GiveAsync([.. Enumerable.Range(0, 9000).Select(at => $"library-of-a-long-name-{at}")]), 1, 2, true, "larger than the 1 MB");
        setting.Project.Models.As = snapshot => snapshot with { Modules = [] };
        Is(await setting.GiveAsync(), 1, 3, true, "The project has no Kotlin");
        // Whoever has no model to give, where the session has the one last given, looked before that was accepted.
        Is(await setting.Models.GiveAsync(null, cancel: Cancel), 1, 3, true, "The project has no Kotlin");
        await using (Setting other = new(setting.Project, null)) Is(await other.Models.GiveAsync(null, cancel: Cancel), 0, 1, false, "no model that may be given");
        Assert.Equal(["one"], server.Reads);

        // Empty on purpose: it is given, and why is said.
        JvmAndroid gone = new(["debug"]) { Asked = "gradleProperty", IsAbsent = true, Unselected = "no variant is called gone", Unknown = "it was not asked for" };
        setting.Project.Models.As = snapshot => snapshot with
        {
            Modules = [snapshot.Modules[0] with { SourceSets = [], Compilations = [], Platforms = new([new("android", "androidJvm")], [], []) { Android = gone, Problems = [gone.Unselected!] } }],
        };
        KotlinModelState empty = await setting.GiveAsync();
        Is(empty, 4, 4, false, "no variant is called gone");
        Assert.NotEmpty(empty.Gaps);
        Assert.Equal(["one", ""], server.Reads);
    });

    [Fact]
    public Task AWriteThatIsGivenUpLeavesTheServerWhatItHas() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        using CancellationTokenSource stop = new();
        WorkspaceImportSession.ModelHold hold = await setting.Project.ImportAsync("two");
        setting.Export!.Filling = _ => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => setting.Models.GiveAsync(hold, cancel: stop.Token));
        Is(await SettledAsync(setting.Models), 1, 2, true, "was cancelled");
        Assert.Equal(["one"], server.Reads);
        setting.Export.Filling = null;
        Is(await setting.Models.GiveAsync(hold, cancel: Cancel), 3, 3, false, null);
        Assert.Equal(["one", "two"], server.Reads);
    });

    // ---- 5: order --------------------------------------------------------------------------------------

    [Fact]
    public Task OfSeveralTheNewestAloneEndsInForce() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        TaskCompletionSource go = Hold();
        server.Reading = named => named == "two" ? go.Task : Task.CompletedTask;
        WorkspaceImportSession.ModelHold older = await setting.Project.ImportAsync("two");
        Task<KotlinModelState> two = setting.Models.GiveAsync(older, cancel: Cancel);
        await Wait.UntilAsync(() => server.Reads.Length == 2, "the second to be read");
        Task<KotlinModelState> three = setting.GiveAsync("three");
        await Wait.UntilAsync(() => setting.Models.State.Asked == 3, "the third to be asked for");
        Task<KotlinModelState> four = setting.GiveAsync("four");
        await Wait.UntilAsync(() => setting.Models.State.Asked == 4, "the fourth to be asked for");
        // The file is not another while it is read.
        Assert.Contains("g:two:1", File.ReadAllText(setting.Export!.File), StringComparison.Ordinal);
        Assert.False(setting.Models.State.IsStale);
        go.SetResult();
        await Task.WhenAll(two, three, four).WaitAsync(Longest, Cancel);
        Is(await SettledAsync(setting.Models), 4, 4, false, null);
        Assert.Equal(["one", "two", "four"], server.Reads);
        // One that comes late changes nothing.
        Is(await setting.Models.GiveAsync(older, cancel: Cancel), 4, 4, false, null);
        Assert.Equal((3, "four"), (server.Reads.Length, server.Has));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PuttingBackGivesWayToANewerOne(bool isAsked) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        TaskCompletionSource go = Hold();
        // The newer one comes as the bad one is read, or as the one before is read again.
        server.Reading = named => named == (isAsked ? "one" : "bad") ? go.Task : Task.CompletedTask;
        Task<KotlinModelState> bad = setting.GiveAsync("bad");
        await Wait.UntilAsync(() => server.Reads.Length == (isAsked ? 3 : 2), "the server to read");
        Task<KotlinModelState> newer = setting.GiveAsync("newer");
        await Wait.UntilAsync(() => setting.Models.State.Asked == 3, "the newer one to be asked for");
        go.SetResult();
        await Task.WhenAll(bad, newer).WaitAsync(Longest, Cancel);
        Is(await SettledAsync(setting.Models), 3, 3, false, null);
        Assert.Equal(isAsked ? ["one", "bad", "one", "newer"] : ["one", "bad", "newer"], server.Reads);
    });

    /// <summary>The newer one comes to nothing as the server has none: what it took last is put back after all.</summary>
    [Fact]
    public Task ANewerOneThatComesToNothingLeavesTheOneBefore() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        TaskCompletionSource go = Hold();
        server.Reading = named => named == "bad" ? go.Task : Task.CompletedTask;
        Task<KotlinModelState> bad = setting.GiveAsync("bad");
        await Wait.UntilAsync(() => server.Reads.Length == 2, "the server to read");
        setting.Project.Models.As = snapshot => snapshot with { Modules = [] };
        Task<KotlinModelState> none = setting.GiveAsync();
        await Wait.UntilAsync(() => setting.Models.State.Asked == 3, "the newer one to be asked for");
        go.SetResult();
        await Task.WhenAll(bad, none).WaitAsync(Longest, Cancel);
        Is(await SettledAsync(setting.Models), 1, 3, true, "The project has no Kotlin");
        Assert.Equal(["one", "bad", "one"], server.Reads);
    });

    /// <summary>Which of two is the newer is told by when the session accepted them, not by which comes last: the older cancels nothing. The newer one, given last, takes the place of the older.</summary>
    [Theory]
    [InlineData("older")]
    [InlineData("none")]
    [InlineData("newer")]
    public Task OneThatComesLateDoesNotTakeThePlaceOfANewerOne(string late) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        WorkspaceImportSession.ModelHold two = await setting.Project.ImportAsync("two"), three = await setting.Project.ImportAsync("three");
        using ManualResetEventSlim go = new();
        TaskCompletionSource reached = Hold();
        setting.Export!.Filling = _ =>
        {
            if (reached.TrySetResult()) Assert.True(go.Wait(Longest, Cancel));
        };
        Task<KotlinModelState> given = setting.Models.GiveAsync(three, cancel: Cancel);
        await reached.Task.WaitAsync(Longest, Cancel);
        // The session has another by now, which is not given yet: neither of the two is its own any more.
        WorkspaceImportSession.ModelHold? four = late == "none" ? null : await setting.Project.ImportAsync("four");
        Task<KotlinModelState> other = setting.Models.GiveAsync(late switch { "older" => two, "newer" => four, _ => null }, cancel: Cancel);
        Assert.Equal(late == "newer" ? 3 : 2, setting.Models.State.Asked);
        go.Set();
        await Task.WhenAll(given, other).WaitAsync(Longest, Cancel);
        Assert.Equal(late switch { "older" => ["one"], "newer" => ["one", "four"], _ => new[] { "one", "three" } }, server.Reads);
        if (late == "older") Is(await setting.Models.GiveAsync(four, cancel: Cancel), 3, 3, false, null);
        else Is(setting.Models.State, late == "newer" ? 3 : 2, late == "newer" ? 3 : 2, false, null);
    });

    // ---- the server reads its file by itself -------------------------------------------------------------

    /// <summary>The server watches the file, so it reads it before it is asked to, as it was asked, and after: B is an import that begins, C one given up, S and F the ends, | where it is asked and
    /// A where it answers. One reload is asked for, and by whichever import the server has the model it is in force; where none is good the one before is given again.</summary>
    [Theory]
    [InlineData("B|CBSA", true)]
    [InlineData("B|FBSA", true)]
    [InlineData("B|SBSA", true)]
    [InlineData("B|BCSA", true)]
    [InlineData("B|BFSA", true)]
    [InlineData("BF|BSA", true)]
    [InlineData("|CBSA", true)]
    [InlineData("B|BAFS", true)]
    [InlineData("|BCBSA", true)]
    [InlineData("|BBCSA", true)]
    [InlineData("|BFBSA", true)]
    [InlineData("|BFBAS", true)]
    [InlineData("|BFBACBS", true)]
    [InlineData("|BABCS", true)]
    [InlineData("|BSABCBS", true)]
    [InlineData("|BSBAS", true)]
    [InlineData("B|SBFA", false)]
    [InlineData("B|BASF", false)]
    [InlineData("|BFBAF", false)]
    public Task WhatTheServerReadsByItselfIsOfTheFileThereIs(string says, bool isTaken) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        string before = says[..says.IndexOf('|')], asked = says[(before.Length + 1)..says.IndexOf('A')], after = says[(says.IndexOf('A') + 1)..];
        setting.Models.Asking = () =>
        {
            setting.Models.Asking = null;
            foreach (char word in before) server.Says(word);
        };
        server.Instead = named =>
        {
            foreach (char word in named == "two" ? asked : "BS") server.Says(word);
            return Task.CompletedTask;
        };
        Task<KotlinModelState> given = setting.GiveAsync("two");
        await Wait.UntilAsync(() => server.Reads.Length > 1, "the server to be asked");
        // It has answered: the answer was sent as this was read, or is on its way.
        await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "for the answer", Cancel);
        foreach (char word in after) server.Says(word);
        await given.WaitAsync(Longest, Cancel);
        Is(await SettledAsync(setting.Models), isTaken ? 2 : 1, 2, !isTaken, isTaken ? null : "could not read the project's model");
        Assert.Equal(isTaken ? ["one", "two"] : new[] { "one", "two", "one" }, server.Reads);
        Assert.Contains(isTaken ? "g:two:1" : "g:one:1", File.ReadAllText(setting.Export!.File), StringComparison.Ordinal);
    });

    /// <summary>It loses its model by itself and has it again by itself, or its first try at a start fails: nothing is asked of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WhatItReadsAgainByItselfIsWaitedFor(bool isStart) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        if (isStart) server.Instead = _ =>
        {
            foreach (char word in "BBF") server.Says(word);
            return Task.CompletedTask;
        };
        Assert.Null(await server.StartAsync());
        if (isStart) await Wait.UntilAsync(() => server.Reads.Length == 1, "the start");
        else
        {
            await SettledAsync(setting.Models);
            foreach (char word in "BBF") server.Says(word);
        }
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "for a request that is not to be made", Cancel);
        Assert.Equal((0L, true), (setting.Models.State.InForce, setting.Models.State.IsWorking));
        server.Says('S');
        Is(await SettledAsync(setting.Models), 1, 1, false, null);
        Assert.Single(server.Reads);
        Assert.Contains("g:one:1", File.ReadAllText(setting.Export!.File), StringComparison.Ordinal);
    });

    /// <summary>A model that is in the file when a newer one is asked for is the server's, which may have read it: also where nothing comes of the newer one. One not there yet is not put there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AModelThatGivesWayIsAskedForOrIsNotInTheFile(bool isInFile) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        WorkspaceImportSession.ModelHold two = await setting.Project.ImportAsync("two");
        Task<KotlinModelState>? none = null;
        void Newer()
        {
            if (none is not null) return;
            setting.Project.Models.As = snapshot => snapshot with { Modules = [] };
            none = Task.Run(() => setting.GiveAsync(), Cancel);
            Assert.True(SpinWait.SpinUntil(() => setting.Models.State.Asked == 3, Longest));
        }
        if (isInFile) setting.Models.Asking = Newer;
        else setting.Export!.Replacing = _ => Newer();
        await setting.Models.GiveAsync(two, cancel: Cancel).WaitAsync(Longest, Cancel);
        await none!.WaitAsync(Longest, Cancel);
        Is(await SettledAsync(setting.Models), isInFile ? 2 : 1, 3, true, "The project has no Kotlin");
        Assert.Equal(isInFile ? ["one", "two"] : new[] { "one" }, server.Reads);
        Assert.Contains(isInFile ? "g:two:1" : "g:one:1", File.ReadAllText(setting.Export!.File), StringComparison.Ordinal);
    });

    // ---- the copy that is kept ----------------------------------------------------------------------------

    /// <summary>What is given back is what the server took, though the file was changed by another since.</summary>
    [Fact]
    public Task WhatIsGivenBackIsWhatWasTaken() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        await setting.GiveAsync("one");
        await server.StartedAsync();
        string file = setting.Export!.File, one = File.ReadAllText(file), other = one.Replace("g:one:1", "g:other:1", StringComparison.Ordinal);
        Assert.NotEqual(one, other);
        File.WriteAllText(file, other);
        Is(await setting.GiveAsync("bad"), 1, 2, true, "could not read the project's model.");
        Assert.Equal(["one", "bad", "one"], server.Reads);
        Assert.Equal(one, File.ReadAllText(file));
        // Changed by another and read by itself: it is put right, and asked for.
        File.WriteAllText(file, other);
        await setting.GiveAsync("three");
        File.WriteAllText(file, other);
        server.Says('B');
        server.Says('S');
        await Wait.UntilAsync(() => server.Reads.Length == 5, "the model to be given again");
        Is(await SettledAsync(setting.Models), 3, 3, false, null);
        Assert.Equal(["one", "bad", "one", "three", "three"], server.Reads);
    });

    /// <summary>Where what the server has cannot be kept nothing takes its place; where that is gone already there is nothing to lose.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WhatCannotBeKeptIsNotWrittenOver(bool isGone) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        string file = setting.Export!.File, one = File.ReadAllText(file), kept = Path.Combine(Path.GetDirectoryName(setting.Export.Folder)!, "kept.json");
        Assert.Equal(one, File.ReadAllText(kept));
        File.Delete(kept);
        Directory.CreateDirectory(kept);
        if (isGone) File.WriteAllText(file, one + " ");
        if (!isGone)
        {
            Is(await setting.GiveAsync("two"), 1, 2, true, "could not be kept");
            Assert.Equal(["one"], server.Reads);
            Assert.Equal(one, File.ReadAllText(file));
        }
        else Is(await setting.GiveAsync("two"), 2, 2, false, null);
        Directory.Delete(kept);
        Is(await setting.GiveAsync("three"), 3, 3, false, null);
        Assert.Equal(File.ReadAllText(file), File.ReadAllText(kept));
    });

    // ---- 6: trust --------------------------------------------------------------------------------------

    [Fact]
    public Task AProjectThatIsNotTrustedHasNoFileAndNoRequest() => InAsync(async setting =>
    {
        WorkspaceImportSession.ModelHold hold = await setting.Project.ImportAsync("one");
        WorkspaceTrust.TakeBack(setting.Project.Root);
        Is(await setting.Models.GiveAsync(hold, cancel: Cancel), 0, 1, false, "not trusted");
        await using Stand none = setting.Server(), server = setting.Server();
        Assert.Contains("not trusted", await none.StartAsync(), StringComparison.Ordinal);
        Assert.Empty(setting.Files);

        WorkspaceTrust.Trust(setting.Project.Root);
        await setting.GiveAsync("one");
        Is(await server.StartedAsync(), 2, 2, false, null);
        // Between the write and the request.
        hold = await setting.Project.ImportAsync("two");
        int asking = 0;
        setting.Models.Asking = () =>
        {
            asking++;
            Assert.Contains("g:two:1", File.ReadAllText(setting.Export!.File), StringComparison.Ordinal);
            WorkspaceTrust.TakeBack(setting.Project.Root);
        };
        KotlinModelState state = await setting.Models.GiveAsync(hold, cancel: Cancel);
        Assert.Equal((1, 0L, true, "The project is not trusted."), (asking, state.InForce, state.NeedsRestart, state.Reason));
        Assert.Empty(setting.Files);
        Assert.Equal(["one"], server.Reads);
    });

    /// <summary>Trust taken back between the last look for a model and the server's start, with nobody told of it yet: it is told nothing.</summary>
    [Fact]
    public Task TrustThatIsTakenAwayAsAServerStartsStartsNone() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        string file = Path.Combine(setting.Models.Folder, "workspace.json");
        Assert.True(File.Exists(file));
        setting.Models.Asking = () => WorkspaceTrust.TakeBack(setting.Project.Root);
        Assert.Equal("The project is not trusted.", await server.StartAsync());
        Assert.Equal((0, false), (server.Reads.Length, File.Exists(file)));
    });

    [Fact]
    public Task TrustThatIsTakenAwayAsAModelIsTakenLeavesNoFile() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        Assert.NotEmpty(setting.Files);
        server.Ends = _ =>
        {
            WorkspaceTrust.TakeBack(setting.Project.Root);
            return "SUCCESS";
        };
        KotlinModelState state = await setting.GiveAsync("two");
        Assert.Equal((0L, true, "The project is not trusted."), (state.InForce, state.NeedsRestart, state.Reason));
        Assert.Empty(setting.Files);
        Assert.Equal(["one", "two"], server.Reads);
    });

    [Fact]
    public Task TrustThatIsTakenAwayAsAModelIsRefusedPutsNothingBack() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        await setting.GiveAsync("one");
        await server.StartedAsync();
        server.Ends = named =>
        {
            if (named == "bad") WorkspaceTrust.TakeBack(setting.Project.Root);
            return named == "bad" ? "FAILED" : "SUCCESS";
        };
        Assert.Equal((0L, true), (await setting.GiveAsync("bad")) is var state ? (state.InForce, state.NeedsRestart) : default);
        Assert.Contains("not trusted", setting.Models.State.Reason, StringComparison.Ordinal);
        Assert.Equal(["one", "bad"], server.Reads);
        Assert.Empty(setting.Files);
    });

    // ---- 7: close --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("a write")]
    [InlineData("a request")]
    [InlineData("a restore")]
    [InlineData("a start")]
    public Task ClosingEndsWhatIsUnderWay(string what) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        TaskCompletionSource reached = Hold(), never = Hold();
        using ManualResetEventSlim go = new();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        Task Stops()
        {
            reached.TrySetResult();
            return never.Task;
        }
        await setting.GiveAsync("one");
        if (what == "a start") server.Reading = _ => Stops();
        Assert.Null(await server.StartAsync());
        Task<KotlinModelState>? given = null;
        if (what != "a start")
        {
            await SettledAsync(setting.Models);
            server.Reading = named => what == "a request" || what == "a restore" && named == "one" ? Stops() : Task.CompletedTask;
            if (what == "a write") setting.Export!.Replacing = _ =>
            {
                reached.TrySetResult();
                Assert.True(go.Wait(Longest, Cancel));
            };
            given = setting.GiveAsync("bad");
        }
        await reached.Task.WaitAsync(Longest, Cancel);
        int told = 0;
        setting.Models.Changed += () => told++;
        Task closing = setting.Models.DisposeAsync().AsTask();
        go.Set();
        await closing.WaitAsync(Longest, Cancel);
        if (given is not null) Assert.Equal((0L, "The project was closed."), (await given.WaitAsync(Longest, Cancel)) is var state ? (state.InForce, state.Reason) : default);
        // Whatever the server says after it.
        int reads = server.Reads.Length;
        never.SetResult();
        server.Finishes("SUCCESS");
        Assert.Equal((0, reads, "The project was closed."), (told, server.Reads.Length, setting.Models.State.Reason));
        Assert.Empty(Directory.EnumerateFileSystemEntries(setting.Project.Exports));
        Assert.Equal(0, (await setting.GiveAsync("late")).InForce);
        await using Stand late = setting.Server();
        Assert.Equal("The project was closed.", await late.StartAsync());
        Assert.Empty(Directory.EnumerateFileSystemEntries(setting.Project.Exports));
    });

    /// <summary>Closed at the moments between what is under way: before a server is there, before it is started, and before it is asked.</summary>
    [Theory]
    [InlineData("before there is a server")]
    [InlineData("before the start")]
    [InlineData("before the request")]
    [InlineData("before the restore")]
    public Task ClosingBetweenEndsAllTheSame(string when) => InAsync(async setting =>
    {
        TimeSpan soon = TimeSpan.FromSeconds(10);
        await using Stand server = setting.Server();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        await setting.GiveAsync("one");
        Task? closing = null;
        Task ending;
        if (when == "before there is a server")
        {
            TaskCompletionSource reached = Hold();
            using ManualResetEventSlim go = new();
            setting.Export!.Replacing = _ =>
            {
                reached.TrySetResult();
                Assert.True(go.Wait(Longest, Cancel));
            };
            Task given = setting.GiveAsync("two");
            await reached.Task.WaitAsync(Longest, Cancel);
            Task<string?> starting = server.StartAsync();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "for the start to wait", Cancel);
            Assert.False(starting.IsCompleted);
            closing = setting.Models.DisposeAsync().AsTask();
            go.Set();
            Assert.Equal("The project was closed.", await starting.WaitAsync(soon, Cancel));
            ending = given;
        }
        else
        {
            int left = when == "before the restore" ? 2 : 1;
            void Closes()
            {
                if (--left == 0) closing = setting.Models.DisposeAsync().AsTask();
            }
            if (when == "before the start")
            {
                setting.Models.Asking = Closes;
                Assert.Equal("The project was closed.", await server.StartAsync().WaitAsync(soon, Cancel));
                ending = Task.CompletedTask;
            }
            else
            {
                await server.StartedAsync();
                setting.Models.Asking = Closes;
                ending = setting.GiveAsync("bad");
            }
        }
        await ending.WaitAsync(soon, Cancel);
        await closing!.WaitAsync(soon, Cancel);
        Assert.Equal((0L, "The project was closed."), (setting.Models.State.InForce, setting.Models.State.Reason));
        Assert.Equal(when switch { "before the request" => ["one"], "before the restore" => ["one", "bad"], _ => Array.Empty<string>() }, server.Reads);
        Assert.Empty(Directory.EnumerateFileSystemEntries(setting.Project.Exports));
    });

    [Fact]
    public Task TheSessionClosesTheModelItOwns() => KotlinExportWritingTests.InAsync(async project =>
    {
        JvmLanguageSession session = new(project.Root, project.Exports, null, (_, _) => throw new InvalidOperationException(), _ => null, _ => null);
        KotlinModelLifecycle models = session.KotlinModel;
        Assert.Same(models, session.KotlinModel);
        await models.GiveAsync(await project.ImportAsync("one"), cancel: Cancel);
        await using Stand server = new(models, project.Root);
        Is(await server.StartedAsync(), 1, 1, false, null);
        string folder = models.Folder;
        Assert.True(File.Exists(Path.Combine(folder, "workspace.json")));
        await session.DisposeAsync();
        Assert.False(Directory.Exists(Path.GetDirectoryName(folder)));
        Assert.Throws<ObjectDisposedException>(() => session.KotlinModel);
    });

    // ---- 8, 9: another server, a silent one ------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnotherServerGoesOnWithTheFileAndTheOldOneIsNotHeard(bool isReading) => InAsync(async setting =>
    {
        await using Stand old = setting.Server(), server = setting.Server();
        await setting.GiveAsync("one");
        await old.StartedAsync();
        string file = old.At("Main.kt");
        await old.EditAsync(file, 1);
        old.Publishes(file, 1, "old");
        Assert.Equal(["old"], old.Shown(file));
        TaskCompletionSource go = Hold();
        Task given = Task.CompletedTask;
        if (isReading)
        {
            old.Reading = _ => go.Task;
            given = setting.GiveAsync("two");
            await Wait.UntilAsync(() => old.Reads.Length == 2, "the old server to read");
        }
        KotlinModelState state = await server.StartedAsync();
        await given.WaitAsync(Longest, Cancel);
        long now = isReading ? 2 : 1;
        Is(state, now, now, false, null);
        Assert.Equal([isReading ? "two" : "one"], server.Reads);
        await server.EditAsync(file, 1);
        // The old one says that it lost its model, then that it has another, then a problem.
        go.SetResult();
        old.Finishes("FAILED", "gone");
        old.Publishes(file, 1, "late");
        server.Publishes(file, 1, "new");
        Is(await SettledAsync(setting.Models), now, now, false, null);
        Assert.Equal(["old"], old.Shown(file));
        Assert.Equal(["new"], server.Shown(file));
        Assert.Single(server.Reads);
        KotlinAnswerNotCurrentException gone = await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => old.Client.DefinitionLocationsAsync(file, 0, 0, Cancel));
        Assert.Equal("The Kotlin language server was let go.", gone.Message);
        Assert.Empty(await server.Client.DefinitionLocationsAsync(file, 0, 0, Cancel));
        // One that ends says so, and is not the state's any more.
        server.Transport.Exit();
        Is(setting.Models.State, 0, now, false, "The Kotlin language server ended.");
    });

    [Fact]
    public Task AServerThatDoesNotSayHasToBeStartedAgain() => InAsync(async setting =>
    {
        await using Stand silent = setting.Server(), server = setting.Server();
        silent.Ends = _ => null;
        await setting.GiveAsync("one");
        KotlinModelState state = await silent.StartedAsync();
        Assert.Equal((0L, true), (state.InForce, state.NeedsRestart));
        Assert.Contains("has to be started again", state.Reason, StringComparison.Ordinal);
        state = await setting.GiveAsync("two");
        Assert.Equal((0L, 2L, true, 1), (state.InForce, state.Asked, state.NeedsRestart, silent.Reads.Length));
        Is(await server.StartedAsync(), 2, 2, false, null);
        Assert.Equal(["two"], server.Reads);
    }, TimeSpan.FromSeconds(2));

    // ---- 10: what the client passes on -----------------------------------------------------------------

    [Fact]
    public Task WhatIsPublishedIsOfTheModelInForceAndOfTheTextThereIs() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        string file = server.At("Main.kt");
        // It answers of a file by the model it has.
        server.Answers = (method, _) => Task.FromResult<object?>(method == "textDocument/diagnostic" ? new { kind = "full", items = Stand.Problems("by " + server.Has) } : null);
        System.Collections.Concurrent.ConcurrentQueue<(int? Version, string Said)> told = [];
        server.Client.DiagnosticsChanged += (_, version, list) => told.Enqueue((version, string.Join(',', list.Select(one => one.Message))));
        TaskCompletionSource go = Hold();
        server.Reading = _ => go.Task;
        await setting.GiveAsync("one");
        Assert.Null(await server.StartAsync());
        await Wait.UntilAsync(() => server.Reads.Length == 1, "the server to read");
        await server.EditAsync(file, 1);
        server.Publishes(file, 1, "before there is a model");
        go.SetResult();
        await SettledAsync(setting.Models);
        Assert.Empty(server.Shown(file));
        // Of a text it had before the model: it may be late, so it is asked.
        server.Publishes(file, 1, "late, by no model");
        // The pull updates the cache before it raises DiagnosticsChanged. Let the listener see it before the next edit.
        await Wait.UntilAsync(() => !told.IsEmpty, "the first diagnostic publication");
        Assert.Equal(["by one"], server.Shown(file));
        // Of a text given since it is sure, and one of another text is not shown.
        await server.EditAsync(file, 2);
        server.Publishes(file, 1, "of the text before");
        Assert.Equal(["by one"], server.Shown(file));
        server.Publishes(file, 2, "as published");
        Assert.Equal(["as published"], server.Shown(file));
        // The next model: late words of the one before, of the same text, are not shown as the new one's.
        await setting.GiveAsync("two");
        server.Publishes(file, 2, "late, by one");
        await Wait.UntilAsync(() => told.Count >= 3, "the problems by the second", () => string.Join(',', told));
        Assert.Equal([(1, "by one"), (2, "as published"), (2, "by two")], told);
        // Closed, it has no version, and nothing tells of which model or text it speaks: it is asked.
        await server.Client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri = new Uri(file).AbsoluteUri } }, Cancel);
        server.Publishes(file, 2, "of the text that was open");
        Assert.Equal(["by two"], server.Shown(file));
        string? found = null;
        server.Answers = (method, _) => method != "textDocument/diagnostic" ? Task.FromResult<object?>(null) : found is "none" ? throw new InvalidOperationException("busy")
            : Task.FromResult<object?>(new { kind = "full", items = found is null ? [] : Stand.Problems(found) });
        server.Publishes(file, null, "of no text in particular");
        await Wait.UntilAsync(() => server.Shown(file).Length == 0, "the file to have none");
        // Opened again its versions begin anew: one it had before may be of the text of then.
        found = "of the text there is";
        await server.EditAsync(file, 1);
        server.Publishes(file, 1, "of when it was open before");
        await Wait.UntilAsync(() => server.Shown(file).Length > 0, "the problems asked for");
        Assert.Equal([found], server.Shown(file));
        // What cannot be confirmed leaves what is known, however often it is said.
        found = "none";
        int asked = server.Asked.Count(method => method == "textDocument/diagnostic");
        server.Publishes(file, 1, "of when it was open before");
        await Wait.UntilAsync(() => server.Asked.Count(method => method == "textDocument/diagnostic") >= asked + 4, "it to be asked again");
        Assert.Equal(["of the text there is"], server.Shown(file));
        // Of a version it never had before it is sure.
        await server.EditAsync(file, 3);
        server.Publishes(file, 3, "as published");
        Assert.Equal(["as published"], server.Shown(file));
    });

    [Fact]
    public Task AnAnswerIsOfTheNewestModelOrIsNone() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        string file = server.At("Main.kt");
        TaskCompletionSource<object?>? held = null;
        server.Answers = (method, _) => held is { } waits ? waits.Task : Task.FromResult<object?>(method switch
        {
            "textDocument/definition" => new[] { new { uri = new Uri(server.At($"{server.Has ?? "none"}.kt")).AbsoluteUri, range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } } } },
            "textDocument/documentSymbol" => new[] { "outline" },
            "textDocument/diagnostic" => new { kind = "full", items = Stand.Problems("by " + server.Has) },
            _ => null,
        });
        async Task<string> DeclaredAsync() => Path.GetFileName((await server.Client.DefinitionLocationsAsync(file, 0, 0, Cancel).WaitAsync(Longest, Cancel)).Single().LocalPath!);
        TaskCompletionSource go = Hold();
        server.Reading = _ => go.Task;
        await setting.GiveAsync("one");
        Assert.Null(await server.StartAsync());
        // Asked before there is a model: it waits for that, and the file's own outline does not.
        Task<string> early = DeclaredAsync();
        Assert.Equal("""["outline"]""", (await server.Client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = new Uri(file).AbsoluteUri } }, Cancel)).GetRawText());
        Assert.False(early.IsCompleted);
        Assert.Equal(["textDocument/documentSymbol"], server.Asked);
        go.SetResult();
        Assert.Equal("one.kt", await early);

        // Another model comes while it is asked: it is asked again by that.
        await server.EditAsync(file, 1);
        held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<object?> first = held;
        Task<string> asked = DeclaredAsync();
        await Wait.UntilAsync(() => server.Asked.Count(method => method == "textDocument/definition") == 2, "the question");
        held = null;
        await setting.GiveAsync("two");
        Assert.Equal("two.kt", await asked);
        first.SetResult(null);

        // Another text: it is no answer, and no empty one.
        held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        asked = DeclaredAsync();
        Task<IReadOnlyList<JvmDiagnostic>?> pulled = server.Client.PullDiagnosticsAsync(file, Cancel);
        await Wait.UntilAsync(() => server.Asked.Count(method => method is "textDocument/definition" or "textDocument/diagnostic") == 5, "the questions");
        await server.EditAsync(file, 2);
        held.SetResult(Array.Empty<object>());
        held = null;
        Assert.Contains("Main.kt changed", (await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => asked)).Message, StringComparison.Ordinal);
        Assert.Null(await pulled.WaitAsync(Longest, Cancel));
        Assert.Empty(server.Shown(file));
        Assert.Equal(["by two"], (await server.Client.PullDiagnosticsAsync(file, Cancel))!.Select(one => one.Message));

        // A command that is run is not asked twice, nor held back; the caller's giving up is the caller's.
        Assert.Equal(JsonValueKind.Null, (await server.Client.ExecuteCommandAsync("x", null, Cancel)).ValueKind);
        using CancellationTokenSource stop = new();
        held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task given = server.Client.DefinitionLocationsAsync(file, 0, 0, stop.Token);
        await stop.CancelAsync();
        held.SetResult(null);
        held = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given);

        // No model at all: why is said.
        server.Ends = _ => "FAILED";
        await setting.GiveAsync("bad");
        Assert.Contains("could not read the project's model.", (await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(DeclaredAsync)).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => server.Client.PullDiagnosticsAsync(file, Cancel));
        Assert.Single((await server.Client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = new Uri(file).AbsoluteUri } }, Cancel)).EnumerateArray());
        server.Ends = _ => "SUCCESS";
        await setting.GiveAsync("three");
        Assert.Equal("three.kt", await DeclaredAsync());
    });

    /// <summary>A server with no model of Wayfarer's is sent and believed what it was before there was one: pinned by value, as the base (36acaaca) has it.</summary>
    [Theory]
    [InlineData("java")]
    [InlineData("kotlin")]
    public async Task AServerWithoutAModelIsAskedAndHeardAsBefore(string language)
    {
        string root = Path.GetFullPath("plain"), file = Path.Combine(root, "Main." + (language == "java" ? "java" : "kt")), uri = new Uri(file).AbsoluteUri;
        InMemoryLanguageTransport transport = new();
        await using JvmLanguageClient client = JvmLanguageClient.Attach(transport, language, root);
        List<(int? Version, int Count)> told = [];
        int hints = 0;
        client.DiagnosticsChanged += (_, version, list) => told.Add((version, list.Count));
        client.HintsChanged += () => hints++;
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 2 } }, Cancel);
        void Publishes(int? version) => transport.RaiseNotification("textDocument/publishDiagnostics", new { uri, version, diagnostics = Stand.Problems("one") });
        // Whatever version it names.
        Publishes(1);
        Publishes(null);
        transport.RaiseNotification("intellij/importLog", new { succeeded = true });
        TaskCompletionSource<JsonElement?> held = new();
        transport.Responder = (_, _, _) => held.Task;
        Task<IReadOnlyList<JvmLocation>> asked = client.DefinitionLocationsAsync(file, 3, 4, Cancel);
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 3 } }, Cancel);
        held.SetResult(JsonSerializer.SerializeToElement(new[] { new { uri, range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } } } }));
        Assert.Single(await asked);
        Assert.Equal([(1, 1), (null, 1)], told);
        Assert.Equal(1, hints);
        Assert.Equal([$$$$"""{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"{{{{uri}}}}","version":2}}}""",
            $$$$"""{"jsonrpc":"2.0","id":1,"method":"textDocument/definition","params":{"textDocument":{"uri":"{{{{uri}}}}"},"position":{"line":3,"character":4}}}""",
            $$$$"""{"jsonrpc":"2.0","method":"textDocument/didChange","params":{"textDocument":{"uri":"{{{{uri}}}}","version":3}}}"""], transport.Sent.Select(sent => sent.GetRawText()));
    }

    // ---- 11: what a build makes ------------------------------------------------------------------------

    [Fact]
    public Task WhatABuildMadeIsGivenOnceItIsThere() => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        string generated = Path.Combine(setting.Project.Root, "build", "generated");
        setting.Project.Models.As = made => made with { Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(generated, JvmSourceKind.Generated)] }] }] };
        await setting.GiveAsync("one");
        await server.StartedAsync();
        bool Tells() => File.ReadAllText(setting.Export!.File).Contains("generated", StringComparison.Ordinal);
        Assert.False(Tells());
        Is(await setting.Models.TakeWhatWasMadeAsync(Cancel), 1, 1, false, null);
        Assert.Equal(["one"], server.Reads);
        Directory.CreateDirectory(generated);
        Is(await setting.Models.TakeWhatWasMadeAsync(Cancel), 2, 2, false, null);
        Assert.Equal((2, true), (server.Reads.Length, Tells()));
        Is(await setting.Models.TakeWhatWasMadeAsync(Cancel), 2, 2, false, null);
        Assert.Equal(2, server.Reads.Length);
    });

    /// <summary>What was made and changes nothing of the workspace is not given: neither where the server has it, nor where it refused it, which it is not given again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WhatWasMadeAndIsNoOtherModelIsNotGiven(bool isRefused) => InAsync(async setting =>
    {
        await using Stand server = setting.Server();
        server.Ends = named => named == "bad" ? "FAILED" : "SUCCESS";
        string generated = Path.Combine(setting.Project.Root, "generated");
        setting.Project.Models.As = made => made with { Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(generated, JvmSourceKind.Generated)] }] }] };
        await setting.GiveAsync("one");
        await server.StartedAsync();
        await setting.GiveAsync(isRefused ? "bad" : "two");
        string[] reads = server.Reads;
        string file = File.ReadAllText(setting.Export!.File);
        // A file where a folder of sources is waited for.
        File.WriteAllText(generated, "");
        Is(await setting.Models.TakeWhatWasMadeAsync(Cancel), isRefused ? 1 : 3, 3, isRefused, isRefused ? "could not read the project's model." : null);
        Assert.Equal(reads, server.Reads);
        Assert.Equal(file, File.ReadAllText(setting.Export.File));
        Is(await setting.GiveAsync("four"), 4, 4, false, null);
    });
}
