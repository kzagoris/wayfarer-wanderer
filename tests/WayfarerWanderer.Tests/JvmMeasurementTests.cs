using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Shared language-server completion helpers used by language acceptance tests, and one trial of opening a workspace,
/// which <c>tools/measure-workspace.py</c> runs and sums up.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmMeasurementTests(ITestOutputHelper said)
{
    private const string TrialVariable = "WAYFARER_MEASURE_TRIAL";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static bool HasTrial => File.Exists(Environment.GetEnvironmentVariable(TrialVariable));

    /// <summary>What the script's folder for a trial is called, before what tells it apart.</summary>
    private const string WorkFolder = "wayfarer-measure-";

    /// <summary>One trial: a disposable <paramref name="Folder"/>, an empty <paramref name="State"/> folder, where to write
    /// the report and the contexts, the file the build adds a line to at each evaluation (null where none can be told),
    /// whether to build, and a place to go to the declaration of in each language.</summary>
    private sealed record Trial(string Folder, string State, string Report, string Contexts, string? Evaluations, bool Build, IReadOnlyList<Place> Places);

    /// <summary>A place, counted from zero, and the file its declaration is in.</summary>
    private sealed record Place(string Language, string File, int Line, int Column, string Declaration);

    private sealed class Counted(ProjectHostImporter importer) : IWorkspaceImporter
    {
        public int Calls { get; private set; }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Calls++;
            return importer.EvaluateAsync(workspaceRoot, generation, cancellationToken);
        }

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => importer.SettingsOf(workspaceRoot, system);
    }

    /// <summary>Opens a workspace never seen and then one kept, as a window does: the import, then each language's server until it
    /// first goes to the right declaration.</summary>
    [Fact(SkipUnless = nameof(HasTrial), Skip = "Run by tools/measure-workspace.py, which writes the trial " + TrialVariable + " names.")]
    public async Task AWorkspaceIsOpenedColdAndWarm()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Trial trial = JsonSerializer.Deserialize<Trial>(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable(TrialVariable)!, cancel), Json)!;
        string root = DisposableCopy(trial);
        Dictionary<string, object?> report = new() { ["jdtls"] = JdtlsInstalls.Find()?.Description, ["toolingJava"] = JdkEnvironment.Current.FindTooling().Feature };
        if (JvmLanguageServers.TryFindHome("kotlin") is { } kotlin)
        {
            string build = Path.Combine(kotlin, "build.txt");
            (report["kotlinLsp"], report["kotlinLspSource"]) = File.Exists(build) ? ((await File.ReadAllTextAsync(build, cancel)).Trim(), build) : (Path.GetFileName(kotlin), "the name of " + kotlin);
        }
        IReadOnlyList<string>? contexts = null, projects = null;
        WorkspaceSnapshot? cold = null;
        ConcurrentDictionary<int, string> started = new();
        EventHandler<ChildStart> starts = (_, child) => started[child.ProcessId] = Path.GetFileNameWithoutExtension(child.Command);
        DateTime began = DateTime.Now;
        ChildProcesses.Started += starts;
        WorkspaceTrust.Trust(root);
        try
        {
            foreach (string opening in new[] { "cold", "warm" })
            {
                Counted importer = new(new ProjectHostImporter());
                using WorkspaceImportSession session = new(importer, Path.Combine(trial.State, WorkspaceModelCache.FileName));
                int before = Evaluations(trial), processes = started.Count;
                Stopwatch clock = Stopwatch.StartNew();
                WorkspaceSnapshot snapshot = (await session.OpenAsync(root, cancel))!;
                report[opening + "OpenMs"] = clock.ElapsedMilliseconds;
                report[opening + "HostCalls"] = importer.Calls;
                report[opening + "ProcessesStarted"] = started.Count - processes;
                if (trial.Evaluations is not null) report[opening + "ImportEvaluations"] = Evaluations(trial) - before;
                if (opening == "cold")
                {
                    // The one Java the host started in its turn, which ends by itself soon after: Gradle's daemon. Maven's import has none.
                    long[] daemons = [.. Process.GetProcessesByName("java").Where(process => !started.ContainsKey(process.Id) && StartedAfter(process, began)).Select(process => PeakMiB(process.Id))];
                    if (daemons.Length > 0) report["importDaemonPeakMiB"] = daemons.Max();
                    report["buildSystem"] = snapshot.BuildSystem.ToString();
                    report["modules"] = snapshot.Modules.Count;
                    report["moduleProblems"] = snapshot.Modules.Where(module => module.Problem is not null).Select(module => $"{module.Id}: {module.Problem}").ToArray();
                    contexts = EffectiveContexts.Of(snapshot);
                    await File.WriteAllLinesAsync(trial.Contexts, contexts, cancel);
                    cold = snapshot;
                }
                else EffectiveContexts.Same(contexts!, EffectiveContexts.Of(snapshot));
                // Making the Java server's projects reads the libraries it is about to read: left to a trial that starts none.
                if (trial.Places.Count == 0)
                {
                    IReadOnlyList<string> made = EffectiveContexts.Of(root, JdtWorkspaceModels.Projects(snapshot));
                    if (projects is null) await File.AppendAllLinesAsync(trial.Contexts, made, cancel);
                    else EffectiveContexts.Same(projects, made);
                    projects = made;
                }
                foreach (Place place in trial.Places) await GoAsync(trial, root, session, snapshot, place, opening, report, cancel);
                // The host is asked for its memory while it still runs; a warm opening starts none.
                foreach (JvmProjectHost host in ProjectHosts.Current) report["hostPeakMiB"] = PeakMiB(host.ProcessId);
                await ProjectHosts.ReleaseAsync(root);
            }
            // After both openings, as it collects garbage, which would spare the warm one its own.
            if (cold is not null) Indexing(cold, report);
        }
        finally
        {
            ChildProcesses.Started -= starts;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            string text = JsonSerializer.Serialize(report, Json);
            await File.WriteAllTextAsync(trial.Report, text, CancellationToken.None);
            said.WriteLine(text);
        }
    }

    /// <summary>What making a snapshot's answers (<see cref="WorkspaceQueries"/>) takes, on a copy not asked before once the session's
    /// own are made: the time, what it allocates and what it keeps, then the time to resolve every classpath and index what uses what;
    /// and how many entries the build left unresolved the one owner of their path settles.</summary>
    private static void Indexing(WorkspaceSnapshot snapshot, Dictionary<string, object?> report)
    {
        _ = snapshot.Queries;
        WorkspaceSnapshot fresh = snapshot with { };
        long kept = GC.GetTotalMemory(forceFullCollection: true), allocated = GC.GetAllocatedBytesForCurrentThread();
        Stopwatch clock = Stopwatch.StartNew();
        WorkspaceQueries queries = fresh.Queries;
        report["indexMicroseconds"] = clock.Elapsed.Ticks / 10;
        report["indexAllocatedKiB"] = (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024;
        report["indexKeptKiB"] = (GC.GetTotalMemory(forceFullCollection: true) - kept) / 1024;
        // Every set's classpaths resolved, and what uses each, made when first asked for.
        clock.Restart();
        if (snapshot.Modules.SelectMany(module => module.SourceSets).FirstOrDefault() is { } first) _ = queries.DependentsOf(first.Key);
        report["reverseMicroseconds"] = clock.Elapsed.Ticks / 10;
        int unresolved = 0, settled = 0;
        foreach (JvmSourceSet set in snapshot.Modules.SelectMany(module => module.SourceSets))
            foreach (JvmReference reference in queries.References(set.Key, "compile").Concat(queries.References(set.Key, "runtime")).Where(reference => reference.Entry.Unresolved is not null))
            {
                unresolved++;
                if (reference.Kind == JvmReferenceKind.Output) settled++;
            }
        report["unresolvedEntries"] = unresolved;
        report["settledByOutput"] = settled;
        GC.KeepAlive(queries);
    }

    /// <summary>Starts a language's server and asks for a declaration until it is the right one; of the Java server's first
    /// start, its errors too once it is done, before and after a build.</summary>
    private static async Task GoAsync(Trial trial, string root, WorkspaceImportSession imports, WorkspaceSnapshot snapshot, Place place, string opening, Dictionary<string, object?> report, CancellationToken cancel)
    {
        string name = opening + char.ToUpperInvariant(place.Language[0]) + place.Language[1..], file = Path.Combine(root, place.File), declaration = PathNames.Canonical(Path.Combine(root, place.Declaration));
        Assert.True(File.Exists(declaration) && PathNames.Within(declaration, root), declaration + " is not a file of the copy.");
        int before = Evaluations(trial);
        Stopwatch clock = Stopwatch.StartNew();
        // As the window starts each.
        await using KotlinOfSession kotlin = new(root, imports);
        await using JvmLanguageClient server = place.Language == "kotlin" ? await kotlin.StartAsync(trial.State, cancel)
            : await JvmLanguageClient.StartAsync(root, place.Language, cancel, snapshot, trial.State);
        Assert.True(server.BundleProblem is null, server.BundleProblem);
        await server.NotifyAsync("textDocument/didOpen",
            new { textDocument = new { uri = new Uri(file).AbsoluteUri, languageId = place.Language, version = 1, text = await File.ReadAllTextAsync(file, cancel) } }, cancel);
        while (true)
        {
            IReadOnlyList<JvmLocation> found = await server.DefinitionLocationsAsync(file, place.Line, place.Column, cancel);
            if (found.Any(at => FileOf(at.Uri) is { } path && PathNames.Same(PathNames.Canonical(path), declaration))) break;
            if (clock.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException($"{place.Language} never went to {place.Declaration}, but to [{string.Join(", ", found.Select(at => at.Uri))}].");
            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "between asks of the language server", cancel);
        }
        report[name + "FirstNavigationMs"] = clock.ElapsedMilliseconds;
        // It may answer of what it kept while it still imports.
        await server.WaitUntilReadyAsync(cancel);
        bool counts = place.Language == "java" && opening == "cold";
        // The server's own, before anything is compiled for it.
        if (counts) report["errorsBeforeBridge"] = await ErrorsAsync(server, root, cancel);
        if (trial.Evaluations is not null) report[name + "ServerEvaluations"] = Evaluations(trial) - before;
        if (counts)
        {
            using LanguageClassBridge bridge = new(cacheRoot: trial.State);
            if (LanguageClassBridge.Applies(snapshot))
            {
                await bridge.RefreshAsync(server, snapshot, cancel: cancel);
                report["errorsAfterBridge"] = await ErrorsAsync(server, root, cancel);
            }
            if (trial.Build)
            {
                ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
                report["buildExit"] = built.ExitCode;
                await server.TakeGeneratedSourcesAsync(cancel);
                report["errorsAfterBuild"] = await ErrorsAsync(server, root, cancel);
            }
        }
        report[name + "PeakMiB"] = PeakMiB(server.ServerProcessId!.Value);
    }

    /// <summary>The Java server's errors once it is done, or those it had when it was given up on, which says so.</summary>
    private static async Task<object> ErrorsAsync(JvmLanguageClient java, string root, CancellationToken cancel)
    {
        (_, bool settled) = await RealRepositoryTests.SettledAsync(java, cancel);
        return new
        {
            settled,
            errors = java.Diagnostics.SelectMany(file => file.Value).Where(problem => problem.Severity == JvmDiagnosticSeverity.Error)
                .Select(problem => $"{Path.GetRelativePath(root, problem.Path).Replace('\\', '/')}:{problem.StartLine + 1}: {problem.Message}").Order(StringComparer.Ordinal).ToArray(),
        };
    }

    /// <summary>The trial's folder by its canonical path. It is trusted, imported and built, so it has to be the copy the script
    /// made: beside the trial's file in the script's own new folder, itself in the temporary folder, by links or without.</summary>
    private static string DisposableCopy(Trial trial)
    {
        string root = PathNames.Canonical(trial.Folder), work = PathNames.Canonical(Path.GetDirectoryName(Path.GetFullPath(Environment.GetEnvironmentVariable(TrialVariable)!))!);
        Assert.True(Path.GetFileName(work).StartsWith(WorkFolder, StringComparison.Ordinal) && PathNames.Same(Path.GetDirectoryName(work)!, PathNames.Canonical(Path.TrimEndingDirectorySeparator(Path.GetTempPath())))
            && PathNames.Same(Path.GetDirectoryName(root)!, work) && PathNames.Within(PathNames.Canonical(trial.State), work), $"{root} is no copy made by tools/measure-workspace.py.");
        return root;
    }

    /// <summary>The path of a file's URI, whose drive kotlin-lsp escapes (<c>file:///c%3A/…</c>); null for one in a jar.</summary>
    private static string? FileOf(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) || !parsed.IsFile) return null;
        string path = Uri.UnescapeDataString(parsed.AbsolutePath);
        return Path.GetFullPath(OperatingSystem.IsWindows() ? path.TrimStart('/') : path);
    }

    private static int Evaluations(Trial trial) => trial.Evaluations is { } log && File.Exists(log) ? File.ReadAllLines(log).Length : 0;

    private static long PeakMiB(int process)
    {
        using Process running = Process.GetProcessById(process);
        return running.PeakWorkingSet64 / (1024 * 1024);
    }

    private static bool StartedAfter(Process process, DateTime time)
    {
        try { return process.StartTime > time; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static async Task<object> CompleteAsync(JvmLanguageClient client, string language, string path,
        int line, int column, string expected, CancellationToken cancel)
    {
        string uri = new Uri(path).AbsoluteUri;
        await client.NotifyAsync("textDocument/didOpen",
            new { textDocument = new { uri, languageId = language, version = 1, text = await File.ReadAllTextAsync(path, cancel) } }, cancel);
        var request = new { textDocument = new { uri }, position = new { line, character = column } };
        var clock = Stopwatch.StartNew();
        int attempts = 0;
        while (true)
        {
            attempts++;
            if (Labels(await client.RequestAsync("textDocument/completion", request, cancel)).Any(l => l.StartsWith(expected, StringComparison.Ordinal)))
                break;
            if (clock.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException($"{language} never completed '{expected}' in {path}.");
            await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "between asks of the language server", cancel);
        }
        TimeSpan first = clock.Elapsed;
        List<long> warm = [];
        for (int i = 0; i < 5; i++)
        {
            clock.Restart();
            await client.RequestAsync("textDocument/completion", request, cancel);
            warm.Add((long)clock.Elapsed.TotalMilliseconds);
        }
        warm.Sort();
        return new { firstUsefulMs = (long)first.TotalMilliseconds, attempts, warmMedianMs = warm[warm.Count / 2], warmMs = warm };
    }

    internal static IEnumerable<string> Labels(JsonElement result)
    {
        JsonElement items = result.ValueKind == JsonValueKind.Object ? result.GetProperty("items") : result;
        return items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(item => item.GetProperty("label").GetString() ?? "")
            : [];
    }
}
