using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModelContextProtocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Who builds the project now, what every run of its build tool makes, whose words are shown, and how long a server may keep someone waiting.</summary>
public sealed partial class KotlinCutoverTests
{
    // ---- the route --------------------------------------------------------------------------------------

    /// <summary>A project of IntelliJ's that has a Gradle build by now is not given to a server to read itself, whether the import of that has begun or not: the start waits for it, or says so, and the
    /// server starts with what comes of it.</summary>
    [AvaloniaFact]
    public async Task AFolderThatBecameABuildIsNotReadByTheServerItself()
    {
        await using Setting on = new(buildFile: null);
        on.Models.Is(JvmBuildSystem.Idea);
        await on.OpenAsync("good");
        TaskCompletionSource read = new();
        on.Models.Before = () => read.Task;
        on.Models.Is(JvmBuildSystem.Gradle);
        on.Models.Answers.Libraries = ["built"];
        await File.WriteAllTextAsync(Path.Combine(on.Root, "settings.gradle"), "", Cancel);
        // Nothing may have been heard of the file yet: then it is an error with the reason.
        Exception? early = null;
        if (!on.Window.Session!.IsImporting) early = await Record.ExceptionAsync(() => on.AskAsync().WaitAsync(TimeSpan.FromSeconds(1) * TestRun.TimeScale, Cancel));
        Assert.True(early is null or TimeoutException || early is KotlinAnswerNotCurrentException && early.Message.Contains("a Gradle or Maven build in the project now", StringComparison.Ordinal), $"{early}");
        await Wait.UntilAsync(() => on.Window.Session!.IsImporting, "the import of the new build", cancel: Cancel);
        Task<JvmLanguageClient> asked = on.AskAsync();
        await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "for a server that starts too early", Cancel);
        Assert.Equal((0, false), (on.Stand.Count, asked.IsCompletedSuccessfully));
        read.SetResult();
        await on.HasAsync("built", "the server to have the build's model");
        Assert.Equal(1, on.Stand.Count);
        Assert.NotNull(KotlinStandIn.FolderIn(on.Stand.Options(0)[0]));
        await Record.ExceptionAsync(() => asked);
    }

    /// <summary>Beside it, a project that is IntelliJ's still: read by the server itself, at once where nothing is being read, and after that where something is.</summary>
    [Fact]
    public Task AProjectOfIntelliJsStartsAtOnce() => KotlinExportWritingTests.InAsync(async project =>
    {
        project.Models.As = made => made with { BuildSystem = JvmBuildSystem.Idea };
        await project.ImportAsync("good");
        KotlinStandIn stand = new();
        await using JvmLanguageSession session = SessionOf(project, stand);
        await using (await session.StartKotlinAsync(null, Cancel)) Assert.Equal((1, "own"), (stand.Count, stand.Has));
        await File.WriteAllTextAsync(Path.Combine(project.Root, "pom.xml"), "", Cancel);
        Task<JvmLanguageClient> next = session.StartKotlinAsync(null, Cancel);
        Exception? none = await Record.ExceptionAsync(() => next.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        Assert.True(none is KotlinAnswerNotCurrentException, $"{none}");
        Assert.Equal(1, stand.Count);
    });

    private static JvmLanguageSession SessionOf(KotlinExportWritingTests.Project project, KotlinStandIn stand) =>
        new(project.Root, TestFolders.Create("wayfarer-cutover-cache-"), null, (_, _) => throw new InvalidOperationException(), _ => null, _ => null, project.Session) { KotlinServer = stand.Install };

    // ---- what every run of the build tool makes ---------------------------------------------------------

    /// <summary>A wrapper that makes a folder, and then goes on until it is told to stop, as a program that it runs.</summary>
    private static void Wrapper(string root, bool goesOn)
    {
        File.WriteAllText(Path.Combine(root, "gradlew.bat"), "@echo off\r\nmkdir \"%~dp0build\\generated\"\r\n" + (goesOn ? ":again\r\nif exist \"%~dp0stop\" exit /b 0\r\nping -n 2 127.0.0.1 > nul\r\ngoto again\r\n" : "exit /b 0\r\n"));
        string shell = Path.Combine(root, "gradlew");
        File.WriteAllText(shell, "#!/bin/sh\ncd \"$(dirname \"$0\")\"\nmkdir -p build/generated\n" + (goesOn ? "while [ ! -e stop ]; do sleep 1; done\n" : ""));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static WorkspaceSnapshot Generating(WorkspaceSnapshot made) => made with
    {
        Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(Path.Combine(made.Root, "src"), JvmSourceKind.MainKotlin), new(Path.Combine(made.Root, "build", "generated"), JvmSourceKind.Generated)] }] }],
    };

    /// <summary>A program that the build tool runs is built by it first: the server has what that made while the program still runs, once, and nothing is asked of it as it ends.</summary>
    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("bootRun")]
    public async Task WhatARunOfTheBuildToolMakesIsTaken(string task)
    {
        await using Setting on = new();
        on.Models.Answers.As = Generating;
        Wrapper(on.Root, goesOn: true);
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        Task<ProcessResult> run = on.Window.Session!.RunAsync(new JvmLaunchConfiguration { Module = "app", MainClass = "MainKt", BuildTask = task }, Cancel);
        await Wait.UntilAsync(() => on.Stand.Options(0).Length == 2 || run.IsCompleted, "the server to be told of the folder", now: () => $"{Directory.Exists(Path.Combine(on.Root, "build", "generated"))}", cancel: Cancel);
        Assert.False(run.IsCompleted, run.IsCompleted ? $"{(await run).ExitCode} {string.Join(' ', (await run).Output.Select(line => line.Line))}" : "");
        await File.WriteAllTextAsync(Path.Combine(on.Root, "stop"), "", Cancel);
        await run;
        await on.HasAsync("good", "the model again");
        await on.Window.LanguageSession.TakeBuiltAsync(Cancel);
        Assert.Equal((2, 1), (on.Stand.Options(0).Length, on.Stand.Count));
    }

    /// <summary>The build that makes Kotlin's classes for the Java server, where there are none kept: nobody forced it, and it makes what any other does. The next has nothing to build, and asks nothing.</summary>
    [Fact]
    public Task WhatTheClassesForJavaAreBuiltWithIsTaken() => KotlinExportWritingTests.InAsync(async project =>
    {
        project.Models.As = Generating;
        Directory.CreateDirectory(Path.Combine(project.Root, "src"));
        await File.WriteAllTextAsync(Path.Combine(project.Root, "src", "Main.kt"), Text, Cancel);
        Wrapper(project.Root, goesOn: false);
        WorkspaceSnapshot snapshot = (await project.ImportAsync("good")).Snapshot;
        KotlinStandIn stand = new();
        await using JvmLanguageSession session = SessionOf(project, stand);
        await using JvmLanguageClient kotlin = await session.StartKotlinAsync(null, Cancel);
        await using JvmLanguageClient java = JvmLanguageClient.Attach(new InMemoryLanguageTransport(), "java", project.Root, snapshot);
        List<Exception> failed = [];
        async Task RefreshAsync()
        {
            session.RefreshLanguageClasses(snapshot, java, false, Cancel, failed.Add);
            await session.KotlinRefresh;
        }
        await RefreshAsync();
        Assert.True(Directory.Exists(Path.Combine(project.Root, "build", "generated")), string.Join(' ', failed.Select(one => one.Message)));
        await Wait.UntilAsync(() => stand.Options(0).Length == 2, "the server to be told of the folder", cancel: Cancel);
        await RefreshAsync();
        await session.TakeBuiltAsync(Cancel);
        Assert.Equal(2, stand.Options(0).Length);
    });

    // ---- a server that does not read --------------------------------------------------------------------

    /// <summary>A server by hand that reads what it is sent until it is told not to, and answers requests with an error.</summary>
    private sealed class Deaf : ILanguageTransport
    {
        private readonly TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Reads { get; set; } = true;

        public bool HasExited { get; private set; }

        public string LastError => "";

        public event Action<JsonElement>? Received;
        public event Action<string>? ErrorLine;
        public event Action? Ended;

        public void Says(string line) => ErrorLine?.Invoke(line);

        // As a process's: once begun, a message is not given up.
        public Task SendAsync(JsonElement message, CancellationToken cancel)
        {
            if (!Reads) return never.Task;
            if (message.TryGetProperty("id", out JsonElement id)) Received?.Invoke(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32603, message = Sentinels } }));
            return Task.CompletedTask;
        }

        public Task WaitForExitAsync(CancellationToken cancel = default) => Task.CompletedTask;

        public void Kill()
        {
            if (HasExited) return;
            HasExited = true;
            never.TrySetException(new IOException("closed"));
            Ended?.Invoke();
        }

        public ValueTask DisposeAsync()
        {
            Kill();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A Kotlin server that stops reading is stopped, whoever waits for it is told, and who gave up has not waited for that. Java's is left alone, as it was.</summary>
    [Theory]
    [InlineData("kotlin", false)]
    [InlineData("kotlin", true)]
    [InlineData("java", false)]
    public async Task AServerThatStopsReadingKeepsNobodyWaiting(string language, bool isGivenUp)
    {
        Deaf server = new() { Reads = false };
        JvmLanguageClient client = JvmLanguageClient.Attach(server, language, TestFolders.Create("wayfarer-deaf-"));
        client.LongestSend = TimeSpan.FromMilliseconds(400);
        using CancellationTokenSource giveUp = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task told = client.NotifyAsync("textDocument/didClose", new { }, giveUp.Token);
        if (isGivenUp)
        {
            await giveUp.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => told.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        }
        if (language == "java")
        {
            await Wait.ForAsync(TimeSpan.FromSeconds(1), "for a server that is stopped", Cancel);
            Assert.Equal((false, false), (told.IsCompleted, server.HasExited));
            server.Kill();
            await Assert.ThrowsAsync<IOException>(() => told);
            return;
        }
        if (!isGivenUp) Assert.Contains("read nothing for too long", (await Assert.ThrowsAsync<IOException>(() => told.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel))).Message, StringComparison.Ordinal);
        await Wait.UntilAsync(() => server.HasExited, "the server to be stopped", cancel: Cancel);
    }

    /// <summary>Nor does it keep the window from closing.</summary>
    [Fact]
    public async Task AServerThatStopsReadingIsClosedAllTheSame()
    {
        Deaf server = new() { Reads = false };
        JvmLanguageClient client = JvmLanguageClient.Attach(server, "kotlin", TestFolders.Create("wayfarer-deaf-"));
        await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.True(server.HasExited);
    }

    // ---- whose words are shown --------------------------------------------------------------------------

    private const string Address = "repo.internal.invalid", Password = "hunter2", Argument = "-Pvendor.plan=redwood", Token = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";

    private const string Sentinels = $"Could not get https://{Address}/maven/a.pom nor https://me:{Password}@{Address}/b.pom with {Argument} and {Token}";

    private static void HasNone(string? said, string where)
    {
        foreach (string one in new[] { Address, Password, "redwood", Token }) Assert.False(said?.Contains(one, StringComparison.Ordinal) == true, $"{where} has {one}");
    }

    /// <summary>What a build has said through the Kotlin server is in nothing that is shown, told to an agent or kept as the state: the IDE says it in its own words.</summary>
    [AvaloniaFact]
    public async Task WhatABuildSaidThroughTheServerIsNotRepeated()
    {
        List<string?> shown = [];
        await using Setting on = await WithoutModelAsync(on =>
        {
            on.Stand.Says = Sentinels;
            on.Window.LanguageSession.KotlinModelChanged += () => shown.Add($"{on.Window.LanguageSession.KotlinState}");
        });
        Assert.StartsWith(NoModel, on.Window.LanguageSession.KotlinState!.Reason, StringComparison.Ordinal);
        Assert.Contains(NoModel, on.Window.LanguageTip, StringComparison.Ordinal);
        shown.AddRange([on.State, on.Window.LanguageTip, on.Window.StatusText, on.Window.LanguageSession.Running("kotlin")!.Status, .. on.Window.LanguageServerStates()]);
        shown.Add((await Assert.ThrowsAsync<McpException>(() => new WayfarerTools(on.Window).SymbolInfo(on.Source, 1, 6, cancel: Cancel))).Message);
        Assert.True(shown.Count > 5);
        foreach (string? one in shown) HasNone(one, "what is shown");
    }

    /// <summary>A server that imports by itself, on its way and as it ends: its log, an error it answers, and its last words.</summary>
    [Theory]
    [InlineData("kotlin")]
    [InlineData("java")]
    public async Task TheKotlinServersErrorsAreInTheIdesWords(string language)
    {
        Deaf server = new();
        JvmLanguageClient client = JvmLanguageClient.Attach(server, language, TestFolders.Create("wayfarer-words-"));
        string answered = (await Assert.ThrowsAsync<InvalidOperationException>(() => client.RequestAsync("textDocument/hover", new { }, Cancel))).Message;
        server.Says(Sentinels);
        server.Kill();
        string ended = (await Assert.ThrowsAsync<IOException>(() => client.RequestAsync("textDocument/hover", new { }, Cancel))).Message;
        if (language == "kotlin")
        {
            Assert.Equal("The Kotlin language server could not do that (error -32603).", answered);
            Assert.StartsWith("Language server exited.", ended, StringComparison.Ordinal);
            HasNone(ended, "its end");
        }
        // Java's as they were.
        else Assert.All(new[] { answered, ended }, said => Assert.Contains(Argument, said, StringComparison.Ordinal));
        await client.DisposeAsync();
    }

    // ---- what is out of date ----------------------------------------------------------------------------

    /// <summary>Platforms alone that are an earlier import's, or were not all read, are told of the server; that no variant is selected is said as what is left out.</summary>
    [AvaloniaTheory]
    [InlineData("retained", true)]
    [InlineData("problem", true)]
    [InlineData("whole", false)]
    [InlineData("unselected", false)]
    public async Task PlatformsThatAreOldOrNotReadAreOutOfDate(string what, bool isOld)
    {
        await using Setting on = new();
        JvmPlatforms platforms = new([], [], []);
        platforms = what switch
        {
            "retained" => platforms with { IsRetained = true },
            "problem" => platforms with { Problems = ["the SDK could not be read"] },
            "unselected" => platforms with { Problems = ["no such variant"], Android = new JvmAndroid([]) { Unselected = "no such variant" } },
            _ => platforms,
        };
        on.Models.Answers.As = made => made with { Modules = [.. made.Modules, Beside(made, platforms)] };
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        await Wait.UntilAsync(() => on.State == (isOld ? "Kotlin · Out of date" : "Kotlin"), "the state", now: () => $"{on.State} {on.Window.LanguageTip}", cancel: Cancel);
        Assert.False(on.Window.Session!.Snapshot!.IsPartlyOld);
    }

    // ---- the server's first look through the project ----------------------------------------------------

    /// <summary>Until the server has looked through the project it says that a file with an error has none, while it finds declarations already. So its problems are asked for once it has, or once
    /// that took as long as it may, and nothing found is no answer before.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NothingIsBelievedBeforeTheServersFirstLook(bool isSaid)
    {
        await using Setting on = new();
        on.Stand.FirstLook = isSaid ? TimeSpan.FromMinutes(1) : TimeSpan.FromSeconds(4);
        bool isOver = false;
        string uri = new Uri(on.Source).AbsoluteUri;
        on.Stand.Capabilities = new { definitionProvider = true, implementationProvider = true, diagnosticProvider = new { } };
        on.Stand.Answers = (method, _) => method switch
        {
            "textDocument/definition" => JsonSerializer.SerializeToElement(new[] { new { uri, range = Range(0, 4, 8) } }),
            "textDocument/implementation" => JsonSerializer.SerializeToElement(isOver ? [new { uri, range = Range(0, 4, 8) }] : Array.Empty<object>()),
            "textDocument/diagnostic" => JsonSerializer.SerializeToElement(new { kind = "full", items = isOver ? [new { range = Range(0, 4, 8), severity = 1, code = "WRONG", message = "wrong" }] : Array.Empty<object>() }),
            _ => null,
        };
        await on.OpenAsync("good");
        JvmLanguageClient client = await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        // What it finds is an answer at once, and says nothing of what it does not find yet.
        Assert.Single(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        Task<IReadOnlyList<JvmDiagnostic>?> problems = client.SureDiagnosticsAsync(on.Source, Cancel);
        Task<JsonElement> implementation = client.RequestAsync("textDocument/implementation", new { textDocument = new { uri }, position = new { line = 0, character = 5 } }, Cancel);
        await Wait.UntilAsync(() => on.Stand.Asked("textDocument/implementation") > 1, "nothing found to be asked again", cancel: Cancel);
        Assert.Equal((false, false, 0), (problems.IsCompleted, implementation.IsCompleted, on.Stand.Asked("textDocument/diagnostic")));
        isOver = true;
        if (isSaid) on.Stand.HasLooked();
        Assert.Equal("wrong", Assert.Single((await problems.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel))!).Message);
        Assert.Equal(1, (await implementation.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel)).GetArrayLength());
    }

    // ---- how often a server is asked --------------------------------------------------------------------

    /// <summary>Many that find nothing right after a model ask as one does, and all ask again once the server is seen to find something. What found something is not asked again.</summary>
    [AvaloniaFact]
    public async Task ManyThatFindNothingAskAsOne()
    {
        await using Setting on = new();
        on.Stand.Settling = TimeSpan.FromSeconds(3);
        bool isAwake = false;
        string uri = new Uri(on.Source).AbsoluteUri;
        on.Stand.Capabilities = new { definitionProvider = true, implementationProvider = true };
        // An implementation there is none of, whenever it is asked for.
        on.Stand.Answers = (method, _) => method switch
        {
            "textDocument/definition" => JsonSerializer.SerializeToElement(isAwake ? [new { uri, range = Range(0, 4, 8) }] : Array.Empty<object>()),
            "textDocument/implementation" => JsonSerializer.SerializeToElement(Array.Empty<object>()),
            _ => null,
        };
        await on.OpenAsync("good");
        JvmLanguageClient client = await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        const int Many = 8;
        int Asked() => on.Stand.Asked("textDocument/implementation");
        Task<JsonElement> NoneAsync() => client.RequestAsync("textDocument/implementation", new { textDocument = new { uri }, position = new { line = 0, character = 5 } }, Cancel);
        await Task.WhenAll(Enumerable.Range(0, Many).Select(_ => NoneAsync()));
        // Once each, then one at a time each quarter of a second for three, then once each: by itself each would have asked 12 times more.
        Assert.InRange(Asked(), Many + 1, 2 * Many + 14);
        // The same with the next model, that finds something at once.
        isAwake = true;
        await on.ImportAsync("better");
        await on.HasAsync("better", "the next model");
        int before = Asked(), found = on.Stand.Asked("textDocument/definition");
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Task<JsonElement[]> none = Task.WhenAll(Enumerable.Range(0, Many).Select(_ => NoneAsync()));
        Assert.Single(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        await none.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.Equal(1, on.Stand.Asked("textDocument/definition") - found);
        Assert.InRange(Asked() - before, Many, 2 * Many + 2);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2.5));
    }

    // ---- the problems of a file -------------------------------------------------------------------------

    /// <summary>A file that is not open is given to the server as the disk has it for the question, and closed again: it may have been written a moment ago. What is said of it stands afterwards.</summary>
    [AvaloniaFact]
    public async Task AFileThatIsNotOpenIsAskedAboutAsTheDiskHasIt()
    {
        string file = "";
        await using Setting on = await WithoutModelAsync(on =>
        {
            Diagnosing(on, () => null);
            Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
            // It has the text it was given of an open file, and of a closed one an older.
            on.Stand.Answers = (method, asked) =>
            {
                if (method != "textDocument/diagnostic") return others(method, asked);
                string uri = new Uri(file).AbsoluteUri;
                JsonElement? last = on.Stand.Server(on.Stand.Count - 1).Sent.LastOrDefault(sent => sent.TryGetProperty("method", out JsonElement of) && of.GetString() is "textDocument/didOpen" or "textDocument/didClose"
                    && sent.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString() == uri);
                bool isWrong = last is { ValueKind: JsonValueKind.Object } given && given.GetProperty("params").GetProperty("textDocument").TryGetProperty("text", out JsonElement text) && text.GetString()!.Contains("wrong", StringComparison.Ordinal);
                return Report(isWrong ? "It is wrong." : null);
            };
        });
        await TakeAsync(on, "good");
        file = Path.Combine(on.Root, "src", "Other.kt");
        WayfarerTools tools = new(on.Window);
        async Task<string> AskedAsync(string? of) => JsonSerializer.Serialize(await tools.Diagnostics(of, cancel: Cancel));
        await File.WriteAllTextAsync(file, Text, Cancel);
        Assert.Equal("[]", await AskedAsync(file));
        await File.WriteAllTextAsync(file, Text + "wrong\n", Cancel);
        Assert.Contains("It is wrong.", await AskedAsync(file), StringComparison.Ordinal);
        Assert.Contains("It is wrong.", await AskedAsync(null), StringComparison.Ordinal);
        int Told(string method) => on.Stand.Server(0).Sent.Count(sent => sent.TryGetProperty("method", out JsonElement of) && of.GetString() == method && sent.GetRawText().Contains("Other.kt", StringComparison.Ordinal));
        Assert.Equal(Told("textDocument/didOpen"), Told("textDocument/didClose"));
    }

    /// <summary>Problems on their way to the window, or held back while someone types, are not shown once the server lost the model or the file has another text; else they are.</summary>
    [AvaloniaTheory]
    [InlineData("queued", "nothing")]
    [InlineData("queued", "model")]
    [InlineData("queued", "text")]
    [InlineData("held", "nothing")]
    [InlineData("held", "model")]
    public async Task ProblemsThatWaitAreDroppedWithWhatTheyAreOf(string where, string changed)
    {
        await using Setting on = await WithoutModelAsync(on => Diagnosing(on, () => "It is so now."));
        await TakeAsync(on, "good");
        EditorWindow window = on.Window;
        InMemoryLanguageTransport server = on.Stand.Server(on.Stand.Count - 1);
        JvmLanguageClient client = window.LanguageSession.Running("kotlin")!;
        string uri = new Uri(on.Source).AbsoluteUri;
        using IDisposable pause = window.HoldDiagnosticsPause();
        // Unsaved: a text that counts as saved would be read from the disk again once the window hears, late, that its file was written as the test began.
        window.Editor.Document.Edit([new Passenger.Text.TextEdit(0, 0, " ")], window.Editor.Selections, window.Editor.Selections);
        await on.AskAsync();
        int version = server.Sent.Where(sent => sent.TryGetProperty("method", out JsonElement of) && of.GetString() is "textDocument/didChange" or "textDocument/didOpen").Max(sent => sent.GetProperty("params").GetProperty("textDocument").GetProperty("version").GetInt32());
        // What anyone is shown, but for what is held.
        string Shown() => string.Join(',', window.ProblemsTool.Items.Select(one => one.Message).Append(window.HoldsDiagnostics ? "held" : ""));
        if (where == "queued") pause.Dispose();
        List<string> told = [];
        window.DiagnosticsPublished += (_, _) => told.Add(string.Join(',', window.AgentDiagnosticsFor(on.Source).Select(one => one.Message)) + Shown());
        // Of the text the server was given since it has the model: told with no question.
        server.RaiseNotification("textDocument/publishDiagnostics", new { uri, version, diagnostics = Problems("It was so.") });
        if (where == "held") await Wait.UntilAsync(() => window.HoldsDiagnostics, "the problems to be held", now: Shown, cancel: Cancel);
        else Assert.Empty(told);
        if (changed == "model")
        {
            // It reads its file again by itself.
            server.RaiseNotification("intellij/importLog", new { message = "Importing", started = true });
            server.RaiseNotification("intellij/workspaceImportState", new { phase = "FINISHED", folders = new[] { new { folderUri = new Uri(KotlinStandIn.FolderIn(on.Stand.Options(on.Stand.Count - 1)[^1])!).AbsoluteUri, tool = "json", status = "SUCCESS" } } });
        }
        else if (changed == "text") await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = version + 1 }, contentChanges = new[] { new { text = Text } } }, Cancel);
        pause.Dispose();
        string right = changed == "nothing" ? "It was so." : "It is so now.", seen = "";
        await Wait.UntilAsync(() =>
        {
            seen += Shown();
            return Shown().Contains(right, StringComparison.Ordinal);
        }, "what is so", now: Shown, cancel: Cancel);
        if (changed != "nothing") Assert.DoesNotContain("It was so.", seen + (where == "queued" ? string.Concat(told) : ""), StringComparison.Ordinal);
    }

    // ---- the small ones ---------------------------------------------------------------------------------

    /// <summary>Files that match do not hide that Kotlin's classes and members could not be looked for. It is said in the status bar, where the next message takes its place, and under the files as long as they are listed.</summary>
    [AvaloniaFact]
    public async Task SearchEverywhereSaysThatKotlinIsMissingBesideTheFilesItFound()
    {
        await using Setting on = await WithoutModelAsync();
        List<string> told = [];
        on.Window.StatusText = "the status bar's own words";
        on.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == on.Window.StatusText).PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty && change.NewValue is string said) told.Add(said);
        };
        string Now() => $"under the files: {on.Window.SearchShown switch { SymbolPopup shown => shown.SaidUnder, _ => "no list" }}; status bar: {string.Join(" | ", told)}; builds: {string.Join(" | ", on.Window.BuildTool.Output)}";
        async Task<SymbolPopup> SearchAsync()
        {
            told.Clear();
            SymbolPopup popup = on.Window.ShowSearchEverywhere()!;
            popup.QueryBox.Text = "Main";
            await Wait.UntilAsync(() => popup.IsSettled && popup.Rows.Any(row => row.Path.EndsWith("Main.kt", StringComparison.Ordinal) && row.Name == "Main.kt"), "the file", now: Now, cancel: Cancel);
            return popup;
        }
        SymbolPopup found = await SearchAsync();
        Assert.True(found.SaidUnder?.Contains(NoModel, StringComparison.Ordinal) == true && told.Any(said => said.Contains(NoModel, StringComparison.Ordinal)), Now());
        // The project is read again, as it is once a build file was written, and the status bar says that instead.
        await on.ImportAsync("bad");
        await Wait.UntilAsync(() => on.Window.StatusText?.StartsWith("Imported ", StringComparison.Ordinal) == true, "the import to be told of", now: Now, cancel: Cancel);
        Assert.Contains(NoModel, found.SaidUnder, StringComparison.Ordinal);
        await TakeAsync(on, "good");
        Assert.Null((await SearchAsync()).SaidUnder);
        Assert.DoesNotContain(told, said => said.Contains("model", StringComparison.Ordinal));
    }

    [Fact]
    public void AServersTimeForAModelHasALimit()
    {
        Assert.Equal((null, TimeSpan.FromSeconds(1)), (new KotlinModelOptions().Longest, new KotlinModelOptions(TimeSpan.FromSeconds(1)).Longest!.Value));
        foreach (TimeSpan wrong in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromDays(1) }) Assert.Throws<ArgumentOutOfRangeException>(() => new KotlinModelOptions(wrong));
    }
}
