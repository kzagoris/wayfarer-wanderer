using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// What goes wrong, and what comes at once: the installed server is refused a model, replaced, or let go while it reads one. Each ends with a good model in force, or with nothing of the project left.
public sealed partial class KotlinCutoverServerTests
{
    /// <summary>What a server said, listened to beside its client: how often it began to read a model, and how each of those ended.</summary>
    private sealed class Heard
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> raw = [];
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly ConcurrentQueue<string> story = [];
        private int begun, messages, answered, asked = 1_000_000;

        public Heard(ILanguageTransport transport, Action<Heard> beginning)
        {
            Transport = transport;
            Process = ((ProcessLanguageTransport)transport).ProcessId!.Value;
            transport.Received += message =>
            {
                Interlocked.Increment(ref messages);
                if (!message.TryGetProperty("method", out JsonElement method))
                {
                    if (message.TryGetProperty("id", out JsonElement id) && id.TryGetInt32(out int number) && raw.TryRemove(number, out var answer)) answer.TrySetResult(message.Clone());
                    else Interlocked.Increment(ref answered);
                    return;
                }
                if (!message.TryGetProperty("params", out JsonElement said)) return;
                string? tells = method.ValueEquals("intellij/importLog") ? new[] { "started", "succeeded", "failed" }.FirstOrDefault(one => said.TryGetProperty(one, out JsonElement so) && so.ValueKind == JsonValueKind.True)
                    : method.ValueEquals("intellij/workspaceImportState") ? said.GetProperty("phase").GetString() + string.Concat(said.GetProperty("folders").EnumerateArray().Select(one => " " + one.GetProperty("status").GetString())) : null;
                if (tells is not null && story.Count < 200) story.Enqueue($"{clock.Elapsed.TotalSeconds:0.00} {tells}");
                if (method.ValueEquals("intellij/importLog") && said.TryGetProperty("started", out JsonElement started) && started.ValueKind == JsonValueKind.True)
                {
                    Interlocked.Increment(ref begun);
                    beginning(this);
                }
                else if (method.ValueEquals("intellij/workspaceImportState") && said.GetProperty("phase").GetString() == "FINISHED") Ended.Enqueue(string.Join(' ', said.GetProperty("folders").EnumerateArray().Select(one => one.GetProperty("status").GetString())));
            };
        }

        public ILanguageTransport Transport { get; }

        public int Process { get; }

        public int Begun => Volatile.Read(ref begun);

        /// <summary>How many requests of its client's it has answered.</summary>
        public int Answered => Volatile.Read(ref answered);

        public int Messages => Volatile.Read(ref messages);

        public ConcurrentQueue<string> Ended { get; } = [];

        /// <summary>What it said of its imports, each with the second it came in. It watches the folder of its file too: at a change of that it may read it by itself, beside what it is asked for.</summary>
        public string Story => string.Join(", ", story);

        /// <summary>Asks the server past its client, which keeps to itself what is not to be shown.</summary>
        public async Task<string> AskAsync(string method, object parameters)
        {
            int id = Interlocked.Increment(ref asked);
            TaskCompletionSource<JsonElement> answer = raw[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Transport.SendAsync(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id, method, @params = parameters }), Cancel);
            return Uri.UnescapeDataString((await InTimeAsync(answer.Task, method)).GetRawText());
        }

        public Task<string> DeclaredAsync(string path, int line, int column) =>
            AskAsync("textDocument/definition", new { textDocument = new { uri = new Uri(path).AbsoluteUri }, position = new { line, character = column } });
    }

    /// <summary>The servers a session starts, in their order, and where its models are written.</summary>
    private sealed class Watch(string models)
    {
        private readonly List<Heard> servers = [];

        public string Models => models;

        /// <summary>The server to start next: its folder and version, where it is not the installed one.</summary>
        public KotlinServerInstall Server { get; set; } = KotlinServerInstall.Find();

        /// <summary>Told as a server begins to read a model, before its client hears of it.</summary>
        public Action<Heard>? Beginning { get; set; }

        public int Count { get { lock (servers) return servers.Count; } }

        public Heard this[int at] { get { lock (servers) return servers[at]; } }

        public KotlinServerInstall Install() => Server with
        {
            Reached = transport =>
            {
                Heard made = new(transport, one => Beginning?.Invoke(one));
                lock (servers) servers.Add(made);
            },
        };

        /// <summary>The files there are of the session's models, but for the one that says whose they are.</summary>
        public string[] Files => Directory.Exists(models) ? [.. Directory.EnumerateFiles(models, "*", SearchOption.AllDirectories).Select(file => Path.GetFileName(file)).Where(name => name != "owner").Order(StringComparer.Ordinal)] : [];

        public static Watch On(Opened project) => new(Path.Combine(project.State, "models"));
    }

    /// <summary>One module's library is another each time: the names of all three are used, so two of them are wrong by any model.</summary>
    private static class Library
    {
        public const string Text = "org.apache.commons:commons-text:1.12.0", Codec = "commons-codec:commons-codec:1.17.1", Io = "commons-io:commons-io:2.16.1";

        private static readonly (string Library, int Line, string Word)[] All = [(Text, 2, "WordUtils"), (Codec, 3, "DigestUtils"), (Io, 4, "FilenameUtils")];

        public const string Source = "package lib\nval text = org.apache.commons.text.WordUtils.capitalize(\"a\")\nval codec = org.apache.commons.codec.digest.DigestUtils.md5Hex(\"a\")\nval io = org.apache.commons.io.FilenameUtils.getName(\"a\")\nval sure: Int = \"text\"\n";

        public static string File(Opened project) => project.At(project.System == "gradle" ? "lib/build.gradle.kts" : "lib/pom.xml");

        /// <summary>Has the module need one of them and none of the others.</summary>
        public static void Needs(Opened project, string library)
        {
            const string Begin = "/*library*/", MavenBegin = "<!--library-->";
            bool isGradle = project.System == "gradle";
            string file = File(project), text = System.IO.File.ReadAllText(file);
            string[] named = library.Split(':');
            string mark = isGradle ? Begin : MavenBegin;
            string one = mark + (isGradle ? $"dependencies {{ implementation(\"{library}\") }}" : $"<dependency><groupId>{named[0]}</groupId><artifactId>{named[1]}</artifactId><version>{named[2]}</version></dependency>") + mark;
            string[] parts = text.Split(mark);
            if (parts.Length == 3) text = parts[0] + one + parts[2];
            else if (isGradle) text += "\n" + one + "\n";
            else
            {
                Assert.Contains("<dependencies>", text, StringComparison.Ordinal);
                text = text.Replace("<dependencies>", "<dependencies>" + one, StringComparison.Ordinal);
            }
            System.IO.File.WriteAllText(file, text);
        }

        /// <summary>The server answers by a model that has this one and none of the others: its errors, and where each name is declared.</summary>
        public static async Task IsKnownAsync(Running on, string library)
        {
            await on.ErrsAsync(Probe, [.. All.Where(one => one.Library != library).Select(one => new KotlinProblem(one.Line, KotlinExportProjects.Unknown)), new(5, KotlinExportProjects.WrongType)]);
            foreach ((string each, int line, string word) in All)
            {
                string declared = await on.DeclaredAsync(Probe, line, word);
                if (each == library) Assert.Contains(Jar(each), declared, StringComparison.Ordinal);
                else Assert.Equal("", declared);
            }
        }

        public static string Jar(string library) => string.Join('-', library.Split(':')[1..]);
    }

    private static Task WithLibraryAsync(string system, string library, Func<Opened, Task> check) => InAsync(system, project =>
    {
        project.Write(Probe, Library.Source);
        Library.Needs(project, library);
        return check(project);
    });

    /// <summary>The words for no answer that a question gets; fails where it gets an answer.</summary>
    private static async Task<string> NoAnswerAsync(Task<string> asked) => (await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => asked)).Message;

    private static async Task ReadsAsync(Heard server, int begun) => await Wait.UntilAsync(() => server.Begun >= begun, "the server to read a model", () => $"{server.Begun} read, ended {string.Join(", ", server.Ended)}", Longest);

    private static async Task SettledAsync(Running on) => await Wait.UntilAsync(() => on.Session.KotlinState is { IsWorking: false }, "the model to be settled", () => $"{on.Session.KotlinState}", Longest);

    // ---- several at once --------------------------------------------------------------------------------

    /// <summary>Of three imports asked for at once, beside a build, the newest alone ends in force; and of three models that came one after the other while the first was about to be read,
    /// the server is given that first one, which is in its file by then, and the newest: never the one between.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task OfSeveralImportsTheNewestAloneEndsInForce(string system) => WithLibraryAsync(system, Library.Text, async project =>
    {
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        await on.OpenAsync(Probe);
        await Library.IsKnownAsync(on, Library.Text);
        project.Counts(1, "the first opening");

        Task<ProcessResult> built = new JvmBuild().RunAsync(on.Imports.State.Current!, system == "gradle" ? new(project.Root, "app", "generate", []) : new(project.Root, "plain", "compile", []), cancellationToken: Cancel);
        async Task<bool> ImportAsync(string library)
        {
            Library.Needs(project, library);
            if (await on.Imports.RefreshAsync(project.Root, Cancel) is null) return false;
            await on.ReloadAsync();
            return true;
        }
        long given = on.Client.AnswersBy.Model;
        bool[] accepted = await Task.WhenAll(ImportAsync(Library.Codec), ImportAsync(Library.Text), ImportAsync(Library.Io)).WaitAsync(TimeSpan.FromMinutes(3) * TestRun.TimeScale, Cancel);
        ProcessResult ended = await built;
        Assert.True(ended.ExitCode == 0, $"The build ended with {ended.ExitCode}.");
        Assert.True(accepted[2]);
        Assert.False(on.Imports.State.IsStale);
        await on.HasNewestAsync();
        await Library.IsKnownAsync(on, Library.Io);
        Tell($"{system}: imports accepted: {string.Join(", ", accepted)}; models the server was given for them: {on.Client.AnswersBy.Model - given}; evaluations, with the build's: {project.CountsAnew()}");
        Assert.InRange(on.Client.AnswersBy.Model - given, 1, accepted.Count(one => one));
        Tell($"The server's imports: {watch[0].Story}");

        // Each accepted, one after the other, while the server is about to be asked for the first of them.
        TaskCompletionSource go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> files = [];
        string file = Path.Combine(on.Session.KotlinModel.Folder, "workspace.json");
        on.Session.KotlinModel.Asking = () =>
        {
            string text = File.ReadAllText(file);
            files.Enqueue(string.Join(' ', new[] { Library.Text, Library.Codec, Library.Io }.Where(library => text.Contains(Library.Jar(library), StringComparison.Ordinal))));
            Assert.True(go.Task.Wait(Longest));
        };
        long asked = on.Session.KotlinState!.Asked, model = on.Client.AnswersBy.Model;
        List<Task> reloads = [];
        foreach (string library in new[] { Library.Text, Library.Io, Library.Codec })
        {
            Library.Needs(project, library);
            await on.ImportAsync();
            reloads.Add(on.ReloadAsync());
            await Wait.UntilAsync(() => on.Session.KotlinState!.Asked == asked + reloads.Count, "the model to be asked for", () => $"{on.Session.KotlinState}");
            if (reloads.Count == 1) await Wait.UntilAsync(() => files.Count == 1, "the first to be written");
        }
        go.SetResult();
        await Task.WhenAll(reloads).WaitAsync(Longest, Cancel);
        on.Session.KotlinModel.Asking = null;
        await on.HasNewestAsync();
        await Library.IsKnownAsync(on, Library.Codec);
        // The second of them was never written. The first was in the file already, which the server watches, so it is asked for too: the number a model is asked for by is one more each time.
        Assert.Equal((2, model + 2), (files.Count, on.Client.AnswersBy.Model));
        Assert.Contains(Library.Codec, files.Last(), StringComparison.Ordinal);
        Assert.Contains(Library.Text, files.First(), StringComparison.Ordinal);
        Assert.DoesNotContain(Library.Codec, files.First(), StringComparison.Ordinal);
        project.Counts(0, "what the server was given");
    });

    // ---- another server ---------------------------------------------------------------------------------

    private static void Copy(string from, string to)
    {
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories).Prepend(from)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        Parallel.ForEach(Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories), file => File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file))));
    }

    /// <summary>A server of another folder and version takes the place of the running one in the middle of a reload, and then that one's place is taken in turn: what
    /// either says late changes nothing. The other is a copy of the one that is installed; its version is a stand-in, as no second that takes the format is there.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task AnotherServerGoesOnWithTheNewestModel() => WithLibraryAsync("maven", Library.Text, async project =>
    {
        KotlinServerInstall installed = KotlinServerInstall.Find();
        string home = Path.Combine(TestFolders.Create("wayfarer kotlin copy "), "server");
        Copy(installed.Home, home);
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        await on.OpenAsync(Probe);
        await Library.IsKnownAsync(on, Library.Text);
        project.Counts(1, "the first opening");
        async Task<string> RunsFromAsync(Heard server)
        {
            using Process process = Process.GetProcessById(server.Process);
            await Task.CompletedTask;
            return process.MainModule!.FileName;
        }
        Assert.StartsWith(installed.Home, await RunsFromAsync(watch[0]), StringComparison.OrdinalIgnoreCase);

        // Each is let go as it begins to read the next model, so it says the rest of that afterwards. The next waits for its process to end, as the window has it: two at once cannot have one project.
        int late = 0;
        foreach ((KotlinServerInstall next, string library) in new[] { (installed with { Home = home, Version = "271.3589.0" }, Library.Codec), (installed, Library.Io) })
        {
            JvmLanguageClient old = on.Client;
            Heard server = watch[watch.Count - 1];
            string was = on.Session.KotlinState!.ToString();
            Library.Needs(project, library);
            WorkspaceSnapshot snapshot = await on.ImportAsync();
            TaskCompletionSource<Task> letGo = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int messages = 0;
            on.Client.DiagnosticsChanged += (_, _, _) => { if (messages > 0) Interlocked.Increment(ref late); };
            Task<string>? asked = null;
            watch.Beginning = _ =>
            {
                watch.Beginning = null;
                asked = on.DeclaredAsync(Probe, 3, "DigestUtils");
                messages = server.Messages;
                letGo.SetResult(old.DisposeAsync().AsTask());
            };
            Task<bool> reload = on.Session.ReloadKotlinAsync(old, snapshot, Cancel);
            await InTimeAsync(letGo.Task.Unwrap().ContinueWith(ended => ended.IsCompletedSuccessfully, TaskScheduler.Default), "the end of the server that was let go");
            await InTimeAsync(reload, "the reload of the server that was let go");
            Assert.NotEmpty(await NoAnswerAsync(asked!));
            Assert.False(DotnetProcesses.Runs(server.Process));
            Assert.Equal(0L, on.Session.KotlinState!.InForce);
            Tell($"Before it was let go: {was}. After it, it said {server.Messages - messages} things; its imports: {server.Story}");

            watch.Server = next;
            await on.LaunchAsync();
            await on.EditAsync(Probe, Library.Source);
            await on.HasNewestAsync();
            Assert.StartsWith(next.Home, await RunsFromAsync(watch[watch.Count - 1]), StringComparison.OrdinalIgnoreCase);
            await Library.IsKnownAsync(on, library);
            Assert.NotEmpty(await NoAnswerAsync(InTimeAsync(old.DefinitionLocationsAsync(project.At(Probe), 1, 40, Cancel), "the server that was let go").ContinueWith(said => string.Join(' ', said.GetAwaiter().GetResult()), TaskScheduler.Default)));
            Assert.DoesNotContain("FAILED", watch[watch.Count - 1].Ended);
        }
        Assert.Equal((0, 3), (Volatile.Read(ref late), watch.Count));
        project.Counts(0, "the start of two more servers");
    });

    /// <summary>A server older than the format is refused before a process is started or a folder is made for it, whichever is installed; one that takes it starts. Its words are the banner's
    /// (<see cref="KotlinCutoverTests.AServerTooOldIsNotStartedAndAnotherIsOffered"/>).</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task AServerTooOldIsRefusedBeforeItIsStarted() => WithLibraryAsync("maven", Library.Text, async project =>
    {
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        KotlinServerInstall good = watch.Server;
        Assert.NotNull(await on.Imports.OpenAsync(project.Root, Cancel));
        KotlinServerInstall[] all = [.. Directory.EnumerateDirectories(KotlinServerInstalls.Folder).Where(KotlinServerInstalls.IsInstall)
            .Select(home => new KotlinServerInstall(home, LanguageServerCatalogue.InstalledKotlinVersion(home, KotlinServerInstalls.Folder)?.ToString())), good with { Version = "271.3587.9" }, good with { Version = null }];
        KotlinServerInstall[] old = [.. all.Where(one => one.Version is null || Version.Parse(one.Version) < KotlinWorkspaceFormat.Oldest)];
        foreach (KotlinServerInstall one in old)
        {
            watch.Server = one;
            KotlinLanguageServerUnusableException refused = await Assert.ThrowsAsync<KotlinLanguageServerUnusableException>(() => on.LaunchAsync());
            Assert.Equal((one.Home, one.Version is null ? "The Kotlin language server does not say its version, so it is not known to take a project's model from Wayfarer."
                : $"The Kotlin language server {one.Version} is too old to take a project's model from Wayfarer. It needs 271.3588 or later."), (refused.Home, refused.Message));
        }
        Assert.Equal((0, 0), (watch.Count, watch.Files.Length));
        string own = Path.Combine(project.State, "lsp", "kotlin");
        Assert.False(Directory.Exists(own));
        Tell($"Installed: {string.Join(", ", all[..^2].Select(one => one.Version))}. Refused: {string.Join(", ", old.Select(one => one.Version ?? "one that does not say"))}. Started: {good.Version}");
        watch.Server = good;
        await on.OpenAsync(Probe);
        await Library.IsKnownAsync(on, Library.Text);
        Assert.True(Directory.Exists(own));
        Assert.Equal((1, "kept.json workspace.json"), (watch.Count, string.Join(' ', watch.Files)));
    });

    // ---- closed meanwhile -------------------------------------------------------------------------------

    /// <summary>A folder closed while its server starts, or reads a model, leaves no answer, process, file or handle, and another opened at once is not held up by it.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("a start")]
    [InlineData("a reload")]
    public Task AFolderClosedMeanwhileLeavesNothing(string during) => WithLibraryAsync("maven", Library.Text, project => WithLibraryAsync("maven", Library.Io, async other =>
    {
        Watch watch = Watch.On(project);
        Running on = Running.Watched(project, watch);
        try { await ClosedAsync(); }
        catch
        {
            // As far as it still can be.
            await Record.ExceptionAsync(async () => await on.DisposeAsync());
            throw;
        }
        async Task ClosedAsync()
        {
            int told = 0;
            Task closing, asked;
            if (during == "a start")
            {
                Assert.NotNull(await on.Imports.OpenAsync(project.Root, Cancel));
                using CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
                asked = on.LaunchAsync(leave.Token);
                await Wait.UntilAsync(() => watch.Count == 1, "the server's process", limit: Longest);
                Assert.False(asked.IsCompleted);
                Assert.Equal(["next.json", "workspace.json"], watch.Files);
                await leave.CancelAsync();
                closing = on.CloseSessionAsync().AsTask();
            }
            else
            {
                await on.OpenAsync(Probe);
                await Library.IsKnownAsync(on, Library.Text);
                project.Counts(1, "the first opening");
                Library.Needs(project, Library.Codec);
                WorkspaceSnapshot next = await on.ImportAsync();
                UnawaitedWork.Observe(on.Session.ReloadKotlinAsync(on.Client, next, Cancel));
                await ReadsAsync(watch[0], 2);
                asked = on.DeclaredAsync(Probe, 3, "DigestUtils");
                Assert.NotEmpty(watch.Files);
                closing = Task.WhenAll(on.CloseSessionAsync().AsTask(), on.Client.DisposeAsync().AsTask());
            }
            int process = watch[0].Process;
            on.Session.KotlinModelChanged += () => Interlocked.Increment(ref told);
            // At once: nothing of the first is waited for.
            await using (Running opened = await Running.OpenAsync(other, Probe))
            {
                await Library.IsKnownAsync(opened, Library.Io);
                await closing.WaitAsync(Longest, Cancel);
                Exception none = await Assert.ThrowsAnyAsync<Exception>(() => asked.WaitAsync(Longest, Cancel));
                Assert.True(during == "a start" ? none is OperationCanceledException : none is KotlinAnswerNotCurrentException or OperationCanceledException, $"{none}");
                await Wait.UntilAsync(() => !DotnetProcesses.Runs(process), "the server to end", limit: Longest);
                Assert.Empty(watch.Files);
                Assert.Empty(Directory.EnumerateFileSystemEntries(watch.Models));
                Assert.Equal((0, 1, 0L), (Volatile.Read(ref told), watch.Count, on.Session.KotlinState!.InForce));
                await on.Imports.WhenWrittenAsync();
                await ProjectHosts.ReleaseAsync(project.Root);
                foreach (string folder in new[] { project.State, project.Root })
                {
                    string? held = null;
                    await Wait.UntilAsync(() =>
                    {
                        try { Directory.Delete(folder, recursive: true); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { held = error.Message; }
                        return !Directory.Exists(folder);
                    }, "the folder to be let go", () => held ?? "");
                }
                await Library.IsKnownAsync(opened, Library.Io);
            }
        }
    }));

    // ---- a file the server cannot read ------------------------------------------------------------------

    private static string Broken(string text, string how)
    {
        string broken = how == "cut short" ? text[..(text.Length / 2)] : text[..(text.IndexOf('{', StringComparison.Ordinal) + 1)] + "\"wayfarerUnknown\": 1," + text[(text.IndexOf('{', StringComparison.Ordinal) + 1)..];
        Assert.NotEqual(text, broken);
        return broken;
    }

    /// <summary>A model the server refuses leaves the one before in force, given to it again, and is a problem for as long as no newer one is.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("cut short")]
    [InlineData("a key it does not know")]
    public Task AFileItCannotReadLeavesTheModelBefore(string how) => WithLibraryAsync("maven", Library.Text, async project =>
    {
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        await on.OpenAsync(Probe);
        await Library.IsKnownAsync(on, Library.Text);
        project.Counts(1, "the first opening");
        long good = on.Session.KotlinState!.InForce;

        Library.Needs(project, Library.Codec);
        WorkspaceSnapshot next = await on.ImportAsync();
        int asked = 0;
        string file = Path.Combine(on.Session.KotlinModel.Folder, "workspace.json"), before = await File.ReadAllTextAsync(file, Cancel);
        on.Session.KotlinModel.Asking = () =>
        {
            string text = File.ReadAllText(file);
            if (++asked == 1) File.WriteAllText(file, Broken(text, how));
            else Assert.Equal(before, text);
        };
        Assert.False(await on.Session.ReloadKotlinAsync(on.Client, next, Cancel).WaitAsync(Longest, Cancel));
        on.Session.KotlinModel.Asking = null;
        KotlinModelState state = on.Session.KotlinState!;
        Tell($"{how}: {state}");
        Assert.Equal((good, good + 1, true, false, 2), (state.InForce, state.Asked, state.IsStale, state.NeedsRestart, asked));
        Assert.StartsWith("The Kotlin language server could not read the project's model.", state.Reason, StringComparison.Ordinal);
        Assert.Equal(("SUCCESS", "SUCCESS"), (watch[0].Ended.First(), watch[0].Ended.Last()));
        Assert.Contains("FAILED", watch[0].Ended);
        await Library.IsKnownAsync(on, Library.Text);
        // It stays, whatever is asked, and nothing else is read: not the build, by the server itself.
        await Wait.ForAsync(TimeSpan.FromSeconds(10), "for an evaluation that nobody asked for", Cancel);
        await Library.IsKnownAsync(on, Library.Text);
        Assert.Equal(state, on.Session.KotlinState);
        Tell($"The server's imports: {watch[0].Story}");
        project.Counts(0, "a file it cannot read");

        Library.Needs(project, Library.Io);
        await on.ImportAndReloadAsync("the next good model");
        await Library.IsKnownAsync(on, Library.Io);
        project.Counts(0, "the next good model");
        Assert.Equal(1, watch.Count);
    });

    /// <summary>A server whose first model cannot be read has none, says so, and does not read the build instead; the next good one is taken by the same server.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task AFirstFileItCannotReadLeavesNoModel() => WithLibraryAsync("maven", Library.Text, async project =>
    {
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        Assert.NotNull(await on.Imports.OpenAsync(project.Root, Cancel));
        int asked = 0;
        on.Session.KotlinModel.Asking = () =>
        {
            asked++;
            string file = Path.Combine(on.Session.KotlinModel.Folder, "workspace.json");
            File.WriteAllText(file, Broken(File.ReadAllText(file), "cut short"));
        };
        await on.LaunchAsync();
        await SettledAsync(on);
        on.Session.KotlinModel.Asking = null;
        await on.EditAsync(Probe, Library.Source);
        KotlinModelState state = on.Session.KotlinState!;
        Tell($"{state}");
        Assert.Equal((0L, 1L, false, 1), (state.InForce, state.Asked, state.NeedsRestart, asked));
        Assert.Contains("The Kotlin server has no model of the project.", state.Reason, StringComparison.Ordinal);
        Assert.Contains("The Kotlin language server could not read the project's model.", state.Reason, StringComparison.Ordinal);
        Assert.Equal(state.Reason, await NoAnswerAsync(on.DeclaredAsync(Probe, 2, "WordUtils")));
        await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => on.PullAsync(Probe));
        await Wait.ForAsync(TimeSpan.FromSeconds(10), "for an evaluation that nobody asked for", Cancel);
        project.Counts(1, "the first opening, with a file the server cannot read,");
        // Nor has the server anything of the project, by whatever it did.
        Assert.DoesNotContain("commons-text", await watch[0].DeclaredAsync(project.At(Probe), 1, 40), StringComparison.Ordinal);
        Assert.Equal((state, 0), (on.Session.KotlinState, watch.Files.Length));

        Library.Needs(project, Library.Codec);
        await on.ImportAndReloadAsync("the next good model");
        await Library.IsKnownAsync(on, Library.Codec);
        project.Counts(0, "the next good model");
        Assert.Equal((1, "FAILED", "SUCCESS"), (watch.Count, watch[0].Ended.First(), watch[0].Ended.Last()));
    });

    /// <summary>The server keeps a project's model from one session to the next, and answers by it where there is no file: nothing of that is shown. Where no file can be written it is not started.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task WhatAnEarlierSessionLeftIsNotShown() => WithLibraryAsync("maven", Library.Text, async project =>
    {
        await using (Running earlier = await Running.OpenAsync(project, Probe)) await Library.IsKnownAsync(earlier, Library.Text);
        project.Counts(1, "the earlier session");
        Library.Needs(project, Library.Codec);

        string taken = Path.Combine(project.State, "taken");
        await File.WriteAllTextAsync(taken, "a file where the folder is to be", Cancel);
        Watch none = new(taken);
        await using (Running unable = Running.Watched(project, none))
        {
            Assert.NotNull(await unable.Imports.OpenAsync(project.Root, Cancel));
            Assert.StartsWith("The Kotlin server's workspace could not be written: ", (await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => unable.LaunchAsync())).Message, StringComparison.Ordinal);
            Assert.Equal((0, 0L), (none.Count, unable.Session.KotlinState!.InForce));
        }
        project.Counts(1, "a session that can write no model");

        // Gone as the server is on its way.
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        Assert.NotNull(await on.Imports.OpenAsync(project.Root, Cancel));
        on.Session.KotlinModel.Asking = () => File.Delete(Path.Combine(on.Session.KotlinModel.Folder, "workspace.json"));
        ConcurrentQueue<string> shown = [];
        await on.LaunchAsync();
        on.Client.DiagnosticsChanged += (of, _, said) => shown.Enqueue($"{of}: {said.Count}");
        on.Session.KotlinModel.Asking = null;
        await on.EditAsync(Probe, Library.Source);
        await SettledAsync(on);
        // The server does answer by the old one.
        string old = "";
        await Wait.UntilAsync(() => old.Contains("commons-text-1.12.0", StringComparison.Ordinal), "the server to answer by the earlier session's model", () => old, Longest,
            each: () => old = watch[0].DeclaredAsync(project.At(Probe), 1, 40).GetAwaiter().GetResult());
        KotlinModelState state = on.Session.KotlinState!;
        Tell($"{state}. Asked past its client: {old}");
        Assert.Equal((0L, false), (state.InForce, state.NeedsRestart));
        Assert.Contains("The Kotlin server has no model of the project.", state.Reason, StringComparison.Ordinal);
        Assert.Equal(state.Reason, await NoAnswerAsync(on.DeclaredAsync(Probe, 2, "WordUtils")));
        await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => on.PullAsync(Probe));
        Assert.Empty(shown);
        project.Counts(0, "a server with no file");

        await on.ImportAndReloadAsync("a model of now");
        await Library.IsKnownAsync(on, Library.Codec);
        Assert.Equal(1, watch.Count);
    });

    // ---- a build file that is wrong ---------------------------------------------------------------------

    /// <summary>In the window, all as the app starts it: a build file that cannot be read leaves the model before, which is said to be out of date and why; mended, that is said no more.</summary>
    [AvaloniaTheory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task AFailedRefreshKeepsTheModelBeforeAndSaysSo(string system) => WithLibraryAsync(system, Library.Text, async project =>
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        int process = 0;
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(project.Root, Cancel);
            await Wait.UntilAsync(() => window.Session is { IsImporting: false, Snapshot: not null }, "the project to be read", limit: TimeSpan.FromMinutes(2));
            string source = project.At(Probe);
            window.OpenSource(source);
            JvmLanguageClient client = await window.LanguageSession.ClientAsync(source, Cancel).WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, Cancel);
            process = client.ServerProcessId!.Value;
            async Task ShowsAsync(string state) => await Wait.UntilAsync(() => window.LanguageShown == state, state, () => $"{window.LanguageShown}: {window.LanguageTip}", Longest);
            // The window imports by itself too, as a build file changed: the one asked for here may have given way to that.
            async Task ReadAsync(bool isRight)
            {
                await Record.ExceptionAsync(() => window.Session!.ReimportAsync());
                await Wait.UntilAsync(() => window.Session is { IsImporting: false } session && (session.IsStale || session.Snapshot!.IsPartlyOld) == !isRight
                    && (!isRight || ReferenceEquals(client.Snapshot, session.Snapshot)) && window.LanguageSession.KotlinState is { IsWorking: false }, "the project to be read", () => $"{window.LanguageShown}: {window.LanguageTip}", Longest);
            }
            async Task KnowsAsync(string library)
            {
                foreach ((string each, int line, string word) in new[] { (Library.Text, 1, "WordUtils"), (Library.Codec, 2, "DigestUtils") })
                {
                    int column = Library.Source.Split('\n')[line].IndexOf(word, StringComparison.Ordinal) + 1;
                    string declared = string.Join(' ', (await InTimeAsync(window.LanguageSession.DefinitionsAsync(source, line, column, Cancel), word)).Select(one => Uri.UnescapeDataString(one.Uri)));
                    if (each == library) Assert.Contains(Library.Jar(each), declared, StringComparison.Ordinal);
                    else Assert.Equal("", declared);
                }
            }
            await ShowsAsync("Kotlin");
            await KnowsAsync(Library.Text);

            // The module's own, by which the rest is read; then the whole project's, by which nothing is.
            (string File, string Why)[] wrong = [(Library.File(project), "Part of the project could not be read, so it has that as an earlier import had it."),
                (project.At(system == "gradle" ? "settings.gradle.kts" : "pom.xml"), "The project's last import failed, so it answers by the one before.")];
            string known = Library.Text;
            foreach ((string file, string why) in wrong)
            {
                string text = await File.ReadAllTextAsync(file, Cancel);
                await File.WriteAllTextAsync(file, system == "gradle" ? "plugins { this is no build file" : "<project><this is no build file", Cancel);
                await ReadAsync(isRight: false);
                await ShowsAsync("Kotlin · Out of date");
                Tell($"{system}: {window.LanguageTip}");
                Assert.Contains(why, window.LanguageTip, StringComparison.Ordinal);
                await KnowsAsync(known);

                await File.WriteAllTextAsync(file, text, Cancel);
                known = known == Library.Text ? Library.Codec : Library.Text;
                Library.Needs(project, known);
                await ReadAsync(isRight: true);
                await ShowsAsync("Kotlin");
                Assert.DoesNotContain(why, window.LanguageTip, StringComparison.Ordinal);
                await KnowsAsync(known);
            }
            Assert.Equal(process, window.LanguageSession.Running("kotlin")?.ServerProcessId);
        }
        finally { window.Close(); }
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(process), "the server to end with its window", limit: Longest);
    });

    // ---- trust ------------------------------------------------------------------------------------------

    /// <summary>Of a folder that is not trusted there is no file, process or evaluation, and of the same one trusted each; and trust taken back while the server reads a model ends all of it.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    public Task AFolderThatIsNotTrustedHasNothing() => WithLibraryAsync("maven", Library.Text, async project =>
    {
        Watch watch = Watch.On(project);
        await using Running on = Running.Watched(project, watch);
        WorkspaceTrust.TakeBack(project.Root);
        await Assert.ThrowsAsync<UntrustedFolderException>(() => on.Imports.OpenAsync(project.Root, Cancel));
        await Assert.ThrowsAsync<UntrustedFolderException>(() => on.LaunchAsync());
        Assert.Equal((0, 0, false), (watch.Files.Length, watch.Count, Directory.EnumerateFileSystemEntries(project.State).Any()));
        project.Counts(0, "a folder that is not trusted");

        WorkspaceTrust.Trust(project.Root);
        await on.OpenAsync(Probe);
        await Library.IsKnownAsync(on, Library.Text);
        int answered = watch[0].Answered;
        Assert.True(answered > 0);
        Assert.Equal((1, true), (watch.Count, DotnetProcesses.Runs(watch[0].Process)));
        Assert.Equal(["kept.json", "workspace.json"], watch.Files);
        project.Counts(1, "the same folder, trusted,");

        Library.Needs(project, Library.Codec);
        WorkspaceSnapshot next = await on.ImportAsync();
        watch.Beginning = _ => WorkspaceTrust.TakeBack(project.Root);
        Assert.True(await on.Session.ReloadKotlinAsync(on.Client, next, Cancel).WaitAsync(Longest, Cancel));
        watch.Beginning = null;
        // The server ends with the trust, as it had the project's files read, and its file goes.
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(watch[0].Process), "the server to end with the trust in its folder", limit: Longest);
        await Wait.UntilAsync(() => watch.Files.Length == 0, "the server's file to go", limit: Longest);
        answered = watch[0].Answered;
        KotlinModelState state = on.Session.KotlinState!;
        Assert.Equal((0L, true, "The project is not trusted."), (state.InForce, state.NeedsRestart, state.Reason));
        Assert.Equal("The project is not trusted.", await NoAnswerAsync(on.DeclaredAsync(Probe, 3, "DigestUtils")));
        await Assert.ThrowsAsync<UntrustedFolderException>(() => on.Imports.RefreshAsync(project.Root, Cancel));
        await Assert.ThrowsAsync<UntrustedFolderException>(() => on.LaunchAsync());
        Assert.False(await on.Session.TakeBuiltAsync(Cancel));
        await Wait.ForAsync(TimeSpan.FromSeconds(3), "for a request that nobody may make", Cancel);
        Tell($"The server's imports: {watch[0].Story}");
        Assert.Equal((answered, 1), (watch[0].Answered, watch.Count));
        Assert.Empty(watch.Files);
        project.Counts(0, "a folder whose trust was taken back");
    });
}
