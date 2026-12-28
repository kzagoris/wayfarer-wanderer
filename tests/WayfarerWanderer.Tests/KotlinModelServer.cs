using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Kotlin server started with a project of the <c>json</c> build tool in place of its own import: the one place that starts it so. The IDE's
/// own start (<see cref="JvmLanguageClient.StartAsync"/>) has no part in it. What it says is kept without its values, and no more than <see cref="MostKept"/>
/// of it; and as it is let go every process it was seen to start has ended, or that fails.</summary>
internal sealed class KotlinModelServer : IAsyncDisposable
{
    private const int MostKept = 400;
    private static readonly TimeSpan Letting = TimeSpan.FromSeconds(30);

    private readonly ConcurrentQueue<Shown> shown = [];
    private readonly ConcurrentDictionary<string, int> versions = new(PathNames.Comparer);
    private readonly ConcurrentDictionary<(int Id, long Started), string> family = [];
    private readonly ConcurrentQueue<string> log = [];
    private readonly Dictionary<(string Path, int Version, long Revision), List<KotlinProblem[]>> right = [];
    private readonly PeriodicTimer looks = new(TimeSpan.FromMilliseconds(250));
    private readonly Process process;
    private readonly int id;
    private readonly object options;
    private Task looking = Task.CompletedTask;
    private volatile bool imported, failedToImport;
    private int disposed;

    /// <summary>What was published of a file with a model in force, with that model, the version of the text, and whether it is shown as it is: else the client asks what is so.</summary>
    private sealed record Shown(string Path, int Version, long Revision, bool IsSure, KotlinProblem[] Problems);

    private KotlinModelServer(Process process, string root, string? folder, string state)
    {
        (this.process, id) = (process, process.Id);
        string indexDir = KotlinServerIndexes.Folder(state);
        options = folder is null ? new { bundles = Array.Empty<string>(), indexDir } : new { bundles = Array.Empty<string>(), projects = new[] { new { type = "json", path = new Uri(folder).AbsoluteUri } }, indexDir };
        ProcessLanguageTransport transport = new(process, "Kotlin language server");
        Client = JvmLanguageClient.Attach(transport, "kotlin", root, ready: false);
        Model = new(folder ?? root, cancel => Client.RequestAsync("intellij/reloadWorkspace", new { initializationOptions = options }, cancel), TimeSpan.FromMinutes(1));
        transport.Received += Take;
    }

    public JvmLanguageClient Client { get; }

    public KotlinServerModel Model { get; }

    public Stopwatch Clock { get; } = Stopwatch.StartNew();

    /// <summary>Whether an import of the server's own ended well, where it was given no model.</summary>
    public bool HasImported => imported;

    /// <summary>Waits for the import that a server given no model makes by itself, and says why where that fails.</summary>
    public async Task ImportsItselfAsync()
    {
        await Wait.UntilAsync(() => HasImported || failedToImport, "the server's own import", () => Said, TimeSpan.FromMinutes(2));
        Assert.True(HasImported, "The server's own import failed: " + Said);
    }

    /// <summary>Told at each look at its processes; for the test that has one fail.</summary>
    public Action? Looking { get; set; }

    /// <summary>What it was seen to start, by name, but for <c>reg</c>, which it asks Windows' registry with, and the console that comes with one. It is looked
    /// for four times a second, so a short one may be missed: whether a build was evaluated is told by the build (<see cref="KotlinExportProjects"/>).</summary>
    public string Started => string.Join(' ', family.Where(one => one.Key.Id != id && one.Value is not ("reg" or "conhost" or "")).Select(one => one.Value).Order(StringComparer.Ordinal));

    /// <summary>What it last said, in short.</summary>
    public string Said => string.Join('\n', log.TakeLast(12));

    /// <summary>Starts it on <paramref name="root"/>. With a <paramref name="folder"/> its workspace is read there, of <paramref name="revision"/>, and a server that is not
    /// known to read one is refused before it is started; with none it imports by itself.</summary>
    public static async Task<KotlinModelServer> StartAsync(string root, string? folder, string state, long revision, CancellationToken cancel, string? home = null)
    {
        WorkspaceTrust.Check(root);
        home ??= JvmLanguageServers.KotlinHome();
        if (folder is not null && KotlinWorkspaceFormat.Refusal(Path.GetFileName(home)) is { } refusal) throw new NotSupportedException(refusal);
        ProcessStartInfo start = ChildProcesses.Command(KotlinServerInstalls.Launcher(home), ["--stdio", "--system-path", state], root);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        Process process = await ChildProcesses.StartAsync(start);
        ChildProcesses.HoldFamily(process);
        KotlinModelServer server;
        try { server = new(process, root, folder, state); }
        catch
        {
            ChildProcesses.Kill(process);
            throw;
        }
        try
        {
            if (folder is not null) _ = server.Model.StartAsync(revision);
            server.looking = Task.Run(server.LookAsync, CancellationToken.None);
            await server.Client.RequestAsync("initialize", new
            {
                processId = Environment.ProcessId, rootUri = new Uri(root).AbsoluteUri, rootPath = root, workspaceFolders = new[] { new { uri = new Uri(root).AbsoluteUri, name = "project" } }, initializationOptions = server.options,
                capabilities = new { workspace = new { configuration = true, workspaceFolders = true }, textDocument = new { publishDiagnostics = new { versionSupport = true }, completion = new { completionItem = new { snippetSupport = true } } } },
            }, cancel).WaitAsync(TimeSpan.FromMinutes(1) * TestRun.TimeScale, cancel);
            await server.Client.NotifyAsync("initialized", new { }, cancel);
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private async Task LookAsync()
    {
        while (await looks.WaitForNextTickAsync())
        {
            Looking?.Invoke();
            See();
        }
    }

    /// <summary>Looks at the processes there are for those of its family, each by its number and the moment it started, as a number is given again.</summary>
    private void See()
    {
        Queue<int> next = new([id]);
        HashSet<int> seen = [id];
        while (next.TryDequeue(out int parent))
        {
            foreach (int child in parent == id || Runs(parent) ? DotnetProcesses.StartedBy(parent) : [])
            {
                if (!seen.Add(child)) continue;
                next.Enqueue(child);
                if (Known(child) is { } known) family.TryAdd(known.Key, known.Name);
            }
        }
        if (Known(id) is { } own) family.TryAdd(own.Key, own.Name);
    }

    private bool Runs(int parent) => family.Keys.Any(one => one.Id == parent) && DotnetProcesses.Runs(parent);

    private static ((int Id, long Started) Key, string Name)? Known(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return ((id, process.StartTime.Ticks), process.ProcessName);
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Those of its family that still run.</summary>
    private string[] Left() => [.. family.Where(one => Known(one.Key.Id)?.Key == one.Key && DotnetProcesses.Runs(one.Key.Id)).Select(one => $"{one.Value} ({one.Key.Id})")];

    private void Take(JsonElement message)
    {
        if (message.TryGetProperty("id", out _) || !message.TryGetProperty("method", out JsonElement method) || !message.TryGetProperty("params", out JsonElement said)) return;
        string name = method.GetString()!;
        if (name.StartsWith("intellij/", StringComparison.Ordinal))
        {
            string words = string.Join(' ', new[] { "phase", "started", "succeeded", "failed" }.Where(key => said.TryGetProperty(key, out _)).Select(key => $"{key} {said.GetProperty(key)}"));
            if (said.TryGetProperty("folders", out JsonElement folders)) words += string.Concat(folders.EnumerateArray().Select(one => $" {(one.TryGetProperty("tool", out JsonElement tool) ? tool.ToString() : "-")} {one.GetProperty("status")}"));
            // Why its own import of a test's project ended, in part: elsewhere its words are not repeated.
            if (said.TryGetProperty("failed", out JsonElement failed) && failed.ValueKind == JsonValueKind.True)
            {
                failedToImport = true;
                if (said.TryGetProperty("message", out JsonElement why)) words += " " + TextCuts.To(why.ToString(), 4000);
            }
            Keep(log, $"{Clock.Elapsed.TotalSeconds:0.0} {name} {words}");
            if (name == "intellij/importLog" && said.TryGetProperty("succeeded", out JsonElement succeeded) && succeeded.ValueKind == JsonValueKind.True) imported = true;
        }
        Model.Take(message);
        if (name == "textDocument/publishDiagnostics" && JvmDiagnostic.ParseNotification(said) is { } published && Model.Shows(published.Path, published.Version))
            Keep(shown, new Shown(published.Path, published.Version ?? 0, Model.InForce, Model.IsSure(published.Path), Problems(said.GetProperty("diagnostics"))));
    }

    private static void Keep<T>(ConcurrentQueue<T> all, T one)
    {
        all.Enqueue(one);
        while (all.Count > MostKept) all.TryDequeue(out _);
    }

    private static KotlinProblem[] Problems(JsonElement items) => [.. items.EnumerateArray().Where(item => item.TryGetProperty("severity", out JsonElement severity) && severity.GetInt32() == 1)
        .Select(item => new KotlinProblem(item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32() + 1, item.TryGetProperty("code", out JsonElement code) ? code.ToString() : "-"))
        .Distinct().OrderBy(one => one.Line).ThenBy(one => one.Code, StringComparer.Ordinal)];

    /// <summary>Opens a file with a text that may be another than the disk's, or gives an open one a new text.</summary>
    public Task EditAsync(string path, string text, CancellationToken cancel)
    {
        int version = versions.AddOrUpdate(path, 1, (_, before) => before + 1);
        Model.Edited(path, version);
        string uri = new Uri(path).AbsoluteUri;
        return version == 1 ? Client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "kotlin", version, text } }, cancel)
            : Client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version }, contentChanges = new[] { new { text } } }, cancel);
    }

    /// <summary>Has the server read its file again, which has <paramref name="revision"/>, and waits until that is in force, refused or given up for another.</summary>
    public async Task<(KotlinApplied How, TimeSpan Took)> ApplyAsync(long revision, CancellationToken cancel)
    {
        Stopwatch took = Stopwatch.StartNew();
        return (await Model.ApplyAsync(revision, cancel).WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, cancel), took.Elapsed);
    }

    /// <summary>Asks as <see cref="ApplyAsync"/> does and gives up at once: the server says so, and may read the file all the same.</summary>
    public async Task CancelAsync(long revision)
    {
        using CancellationTokenSource stop = new();
        Task<KotlinApplied> asked = Model.ApplyAsync(revision, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
    }

    /// <summary>A file's errors as the server has them now, whichever model that is by; null where it gave no full answer: none, or that nothing changed.</summary>
    public async Task<KotlinProblem[]?> PullAsync(string path, CancellationToken cancel)
    {
        JsonElement report = await Client.RequestAsync("textDocument/diagnostic", new { textDocument = new { uri = new Uri(path).AbsoluteUri } }, cancel);
        return report.ValueKind == JsonValueKind.Object && report.TryGetProperty("kind", out JsonElement kind) && kind.ValueEquals("full") && report.TryGetProperty("items", out JsonElement items) ? Problems(items) : null;
    }

    public Task InForceAsync(long revision) => Wait.UntilAsync(() => Model.IsCurrent && Model.InForce >= revision || Model.Problem is not null, $"revision {revision} to be in force", () => Said, TimeSpan.FromSeconds(60));

    /// <summary>Waits for a file's errors to be exactly these, by what the server answers of the newest model and the newest text. None is not to be waited for: the
    /// server also has none while it reads, and of a file it did not look at, so a file whose being right matters has an error of its own.</summary>
    public async Task ErrsAsync(string path, KotlinProblem[] problems, CancellationToken cancel, int seconds = 120)
    {
        Assert.NotEmpty(problems);
        string last = "no full answer";
        Stopwatch clock = Stopwatch.StartNew();
        lock (right)
        {
            (string, int, long) key = (PathNames.Canonical(path), versions.GetValueOrDefault(path), Model.Asked);
            if (!right.TryGetValue(key, out List<KotlinProblem[]>? all)) right[key] = all = [];
            all.Add(problems);
        }
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            (bool isCurrent, KotlinProblem[]? now) = await Model.AskAsync(path, either => PullAsync(path, either), cancel);
            if (isCurrent && now is not null)
            {
                if (now.SequenceEqual(problems)) return;
                last = string.Join(", ", now);
            }
            await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "between asks of the language server", cancel);
        }
        Assert.Fail($"The errors of {Path.GetFileName(path)} are {last}, not {string.Join(", ", problems)}.\n{Said}");
    }

    /// <summary>What was published after a model was in force, of the files and texts whose errors by that model are known: how many, how many of them said no error, how many said
    /// others than the right ones where that may be a late one of the model before, which the client asks about and does not show (<see cref="KotlinServerModel.IsSure"/>), and each
    /// that did where it would be shown.</summary>
    public (int Shown, int Empty, int Late, string[] Wrong) Published()
    {
        lock (right)
        {
            Shown[] known = [.. shown.Where(one => right.ContainsKey((one.Path, one.Version, one.Revision)))];
            Shown[] others = [.. known.Where(one => one.Problems.Length > 0 && !right[(one.Path, one.Version, one.Revision)].Any(one.Problems.SequenceEqual))];
            return (known.Length, known.Count(one => one.Problems.Length == 0), others.Count(one => !one.IsSure), [.. others.Where(one => one.IsSure).Select(one => $"{Path.GetFileName(one.Path)} by {one.Revision}: {string.Join(", ", one.Problems)}")]);
        }
    }

    public async Task<string[]> CompletesAsync(string path, int line, int column, CancellationToken cancel) => [.. JvmMeasurementTests.Labels(await Client.RequestAsync("textDocument/completion",
        new { textDocument = new { uri = new Uri(path).AbsoluteUri }, position = new { line = line - 1, character = column } }, cancel).WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, cancel))];

    /// <summary>Where the word <paramref name="word"/> of a line is declared, as the server gives it.</summary>
    public Task<string> DeclaredAsync(string path, int line, string word, CancellationToken cancel) => PlacesAsync("definition", path, line, word, cancel);

    /// <summary>Where the word <paramref name="word"/> of a line is implemented: of what is expected of each platform, its actual ones.</summary>
    public Task<string> ImplementedAsync(string path, int line, string word, CancellationToken cancel) => PlacesAsync("implementation", path, line, word, cancel);

    /// <summary>Where what the word <paramref name="word"/> of a line declares is used, its declaration left out.</summary>
    public Task<string> UsedAsync(string path, int line, string word, CancellationToken cancel) => PlacesAsync("references", path, line, word, cancel);

    private async Task<string> PlacesAsync(string what, string path, int line, string word, CancellationToken cancel)
    {
        string text = File.ReadAllLines(path)[line - 1];
        JsonElement answer = await Client.RequestAsync("textDocument/" + what, new { textDocument = new { uri = new Uri(path).AbsoluteUri }, position = new { line = line - 1, character = text.LastIndexOf(word, StringComparison.Ordinal) + 1 }, context = new { includeDeclaration = false } }, cancel)
            .WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, cancel);
        return Uri.UnescapeDataString(answer.GetRawText()).Replace('\\', '/');
    }

    /// <summary>Lets the server go whatever failed before: its end is asked for, then made, and each process it was seen to start is waited for. A fault of the
    /// looks is told after that.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        List<Exception> faults = [];
        async Task TryAsync(Func<Task> step)
        {
            try { await step(); }
            catch (Exception error) { faults.Add(error); }
        }
        Model.Close();
        looks.Dispose();
        await TryAsync(() => looking.WaitAsync(Letting));
        await TryAsync(() => { See(); return Task.CompletedTask; });
        await TryAsync(() => Client.DisposeAsync().AsTask().WaitAsync(Letting));
        await TryAsync(() => { ChildProcesses.Kill(process); ChildProcesses.KillLeft(id); return Task.CompletedTask; });
        await TryAsync(async () =>
        {
            for (Stopwatch clock = Stopwatch.StartNew(); Left() is { Length: > 0 } left; await Task.Yield())
            {
                if (clock.Elapsed > Letting) throw new InvalidOperationException("The Kotlin server is let go, and these of its processes still run: " + string.Join(", ", left));
                await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "between looks at what still runs", CancellationToken.None);
            }
        });
        if (faults.Count > 0) throw new AggregateException("The Kotlin server was let go with faults.", faults);
    }
}
