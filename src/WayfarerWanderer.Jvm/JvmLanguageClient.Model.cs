using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A project of the Java server as it stands after a model was applied (<c>Jdtls/WorkspaceModel.java</c>);
/// <paramref name="Kept"/> where the server could not take it and it has the classpath it had.</summary>
public sealed record JavaProjectState(string Name, string? Location, string? Jdk, int Roots, int Libraries, IReadOnlyList<string> Problems, bool Kept = false);

/// <summary>What came of a model applied: its revision, the newest Java the server compiles, how many projects were made,
/// changed and removed, and each of them.</summary>
public sealed record JavaModelApplied(long Revision, string NewestJava, int Created, int Changed, int Removed, long Milliseconds,
    IReadOnlyList<JavaProjectState> Projects);

// The Java server's projects, made from Wayfarer's own import of the build: the server imports nothing itself.
public sealed partial class JvmLanguageClient
{
    private const string ModelCommand = "wayfarer.applyWorkspaceModel";
    private const string RefreshCommand = "wayfarer.refreshDiagnostics";
    private const string ModelFile = "wayfarer-model.json";

    private static readonly JsonSerializerOptions ModelJson = new(JsonSerializerDefaults.Web);

    /// <summary>One model at a time, and each with a revision of its own: a Kotlin compile or a build changes what a snapshot
    /// comes to without a new snapshot.</summary>
    private readonly SemaphoreSlim publishing = new(1);
    private readonly TaskCompletionSource serving = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string modelSession = Guid.NewGuid().ToString("N");
    private long modelRevision;
    private IReadOnlyDictionary<JvmSourceSetKey, string> languageClasses = new Dictionary<JvmSourceSetKey, string>();
    private JvmObserved? observed;
    private IReadOnlyList<string> contextNotes = [];
    private IReadOnlyList<JavaImportProblem> modelProblems = [];
    private string? lombok;
    private string[] linkedRoots = [];

    /// <summary>The build's Java source folders, and whether each was there when the server was last given its projects.</summary>
    private IReadOnlyDictionary<string, bool> javaRoots = new Dictionary<string, bool>(PathNames.Comparer);

    /// <summary>The errors the server has of its projects themselves (a build path it finds incomplete), by project name.</summary>
    private readonly ConcurrentDictionary<string, string[]> projectProblems = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, JdtProject> madeProjects = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the Java server's projects were given a choice of and which they took, as the last model said it
    /// (<see cref="JdtProjection.Notes"/>); each time that changes it is told (<see cref="ContextsNoted"/>).</summary>
    internal IReadOnlyList<string> ContextNotes => contextNotes;

    /// <summary>A note of what a Java server's projects were given a choice of, told once each time the notes of its models change,
    /// for the IDE's log.</summary>
    public static event Action<string>? ContextsNoted;

    /// <summary>The model the server last took; null before one.</summary>
    internal JavaModelApplied? ModelApplied { get; private set; }

    /// <summary>The snapshot this server was last told of.</summary>
    public WorkspaceSnapshot? Snapshot => snapshot;

    /// <summary>The newest Java the server's compiler knows, as it said with the last model; null before one.</summary>
    public int? NewestJava => ModelApplied is { } applied && int.TryParse(applied.NewestJava, NumberStyles.None, CultureInfo.InvariantCulture, out int newest) ? newest : null;

    /// <summary>Whether a server started for <paramref name="next"/> would run with another Lombok than this one, which takes
    /// it only as it starts.</summary>
    public bool NeedsRestartFor(WorkspaceSnapshot next) =>
        language == "java" && !PathNames.Comparer.Equals(JdtlsLombok.Jar(next, JdtlsLombok.Bundled()) ?? "", lombok ?? "");

    /// <summary>Waits for the server to be up and gives it its projects, before any file is opened in it: one opened sooner
    /// is in no project. A server that cannot take them still answers for a file by itself, its import said to have failed.</summary>
    private async Task StartModelAsync(CancellationToken cancel)
    {
        Task first = await Task.WhenAny(serving.Task, ready.Task).WaitAsync(TimeSpan.FromMinutes(5), cancel).ConfigureAwait(false);
        await first.ConfigureAwait(false);
        await PublishModelAsync(cancel).ConfigureAwait(false);
        ready.TrySetResult();
        StatusChanged?.Invoke();
    }

    /// <summary>Has the server make its projects again of the snapshot, the Kotlin classes and the sources builds have
    /// generated, as each is now. What it cannot take is an import problem (<see cref="JavaImportProblems"/>). Answers
    /// whether every project is now as the model has it, none left on what it had.</summary>
    private async Task<bool> PublishModelAsync(CancellationToken cancel)
    {
        await publishing.WaitAsync(cancel).ConfigureAwait(false);
        using IDisposable checking = BeginChecking();
        bool taken = false;
        try
        {
            if (snapshot is not { } current || state is null) return false;
            if (BundleProblem is { } missing)
            {
                modelProblems = [new(null, "The Java language server could not load Wayfarer's extension, so it has no projects.", missing)];
                return false;
            }
            string file = Path.Combine(state, ModelFile);
            IReadOnlyDictionary<JvmSourceSetKey, string> compiled = languageClasses;
            JvmObserved? last = observed;
            long next = ++modelRevision;
            Dictionary<string, bool> there = new(PathNames.Comparer);
            (JdtProjection projection, JvmObserved reading) = await Task.Run(async () =>
            {
                foreach (JvmSourceRoot root in current.Modules.SelectMany(module => module.SourceRoots).Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava))
                    there[Path.GetFullPath(root.Path)] = Directory.Exists(root.Path);
                return await WriteModelAsync(current, last, compiled, file, next, modelSession, cancel).ConfigureAwait(false);
            }, cancel).ConfigureAwait(false);
            IReadOnlyList<JdtProject> projects = projection.Projects;
            observed = reading;
            JsonElement answer = await RequestAsync("workspace/executeCommand", new { command = ModelCommand, arguments = new[] { file } }, cancel,
                TimeSpan.FromMinutes(30)).ConfigureAwait(false);
            JavaModelApplied applied = answer.Deserialize<JavaModelApplied>(ModelJson) ?? throw new InvalidDataException("The Java server took the model without a word.");
            ModelApplied = applied;
            javaRoots = there;
            taken = !applied.Projects.Any(project => project.Kept);
            madeProjects = projects.ToDictionary(project => project.Name, StringComparer.OrdinalIgnoreCase);
            foreach (string gone in projectProblems.Keys.Where(name => !madeProjects.ContainsKey(name))) projectProblems.TryRemove(gone, out _);
            string[] left = linkedRoots;
            linkedRoots = [.. projects.SelectMany(project => project.Roots).Select(root => root.Path).Distinct(PathNames.Comparer)];
            ForgetProblemsOf([.. left.Except(linkedRoots, PathNames.Comparer)]);
            modelProblems = Problems(current, projects, applied, NewestJava);
            if (!projection.Notes.SequenceEqual(contextNotes, StringComparer.Ordinal))
            {
                contextNotes = projection.Notes;
                foreach (string note in contextNotes) ContextsNoted?.Invoke(note);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            || error is TimeoutException && !cancel.IsCancellationRequested)
        {
            if (HasExited) throw;
            modelProblems = [new(null, "The Java language server could not take the project's model: " + TextCuts.To(error.Message, 301), error.ToString())];
        }
        finally { publishing.Release(); }
        StatusChanged?.Invoke();
        return taken;
    }

    /// <summary>Makes the model of <paramref name="current"/> as its disk is now and writes it to <paramref name="file"/>: what the disk has
    /// is read once, so the whole model is of one reading. The snapshot's answers are waited for as long as <paramref name="cancel"/> lets,
    /// and a cancelled publish writes nothing and replaces no model. Not for the window's thread.</summary>
    internal static async Task<(JdtProjection Projection, JvmObserved Reading)> WriteModelAsync(WorkspaceSnapshot current, JvmObserved? last,
        IReadOnlyDictionary<JvmSourceSetKey, string> classes, string file, long revision, string session, CancellationToken cancel)
    {
        WorkspaceQueries queries = await QueriesAsync(current, cancel).ConfigureAwait(false);
        JvmObserved now = JvmObserved.Read(current, ReferenceEquals(last?.Snapshot, current) ? last : null, classes, cancel);
        JdtProjection made = JdtWorkspaceModels.Of(queries.Observing(now, cancel));
        cancel.ThrowIfCancellationRequested();
        string staged = file + ".tmp";
        using (FileStream stream = File.Create(staged))
            JsonSerializer.Serialize(stream, new JdtWorkspaceModel(revision, session, made.Projects), ModelJson);
        cancel.ThrowIfCancellationRequested();
        File.Move(staged, file, overwrite: true);
        return (made, now);
    }

    /// <summary>The snapshot's answers: those being made (the session's) are waited for as long as <paramref name="cancel"/> lets, and
    /// left to finish when it stops the wait; those that stopped or failed are made again, stopped by <paramref name="cancel"/> alone.
    /// Answers that cannot be made at all are an <see cref="InvalidOperationException"/>.</summary>
    internal static async Task<WorkspaceQueries> QueriesAsync(WorkspaceSnapshot snapshot, CancellationToken cancel)
    {
        if (snapshot.ReadyQueries is { } ready) return ready;
        for (int tries = 0; tries < 2; tries++)
        {
            if (await snapshot.PrepareQueriesAsync(cancel).WaitAsync(cancel).ConfigureAwait(false) is { } made) return made;
            cancel.ThrowIfCancellationRequested();
        }
        throw new InvalidOperationException("The workspace's answers could not be made: see the IDE's log.");
    }

    /// <summary>Takes back what was said of the files of source folders no project has any more: the server takes such a
    /// project out without a word of its files.</summary>
    private void ForgetProblemsOf(string[] roots)
    {
        if (roots.Length == 0) return;
        string[] gone = [.. roots.Select(PathNames.Canonical)], stand = [.. linkedRoots.Select(PathNames.Canonical)];
        foreach (string path in diagnostics.Keys.Where(path => gone.Any(root => PathNames.Within(path, root)) && !stand.Any(root => PathNames.Within(path, root))))
            if (diagnostics.TryRemove(path, out _)) DiagnosticsChanged?.Invoke(path, null, []);
    }

    /// <summary>Each module's problems, as the server had them of its source sets, and where the build's Java is newer than
    /// its compiler, which then reads the code as its own newest.</summary>
    internal static JavaImportProblem[] Problems(WorkspaceSnapshot snapshot, IReadOnlyList<JdtProject> made, JavaModelApplied applied, int? newest)
    {
        ILookup<string, string> said = applied.Projects.SelectMany(project => project.Problems.Select(problem => (project.Name, problem)))
            .ToLookup(pair => pair.Name, pair => pair.problem, StringComparer.Ordinal);
        List<JavaImportProblem> problems = [];
        foreach (IGrouping<string, JdtProject> module in made.GroupBy(project => project.ModuleRoot, PathNames.Comparer))
        {
            string name = NameOf(snapshot, module.Key);
            string[] own = [.. module.SelectMany(project => said[project.Name].Select(problem => $"{project.Name}: {problem}"))];
            if (own.Length > 0)
                problems.Add(new(module.Key, $"The Java language server has {name} only in part: {said[module.First(project => said[project.Name].Any()).Name].First()}",
                    string.Join(Environment.NewLine, own)));
            else if (module.Max(project => project.Level) is int level && newest is int known && level > known)
            {
                string summary = $"{name} is compiled as Java {level}, and the Java language server knows Java up to {known}.";
                problems.Add(new(module.Key, summary, summary, new ServerTooOldForJava(level, known)));
            }
        }
        return [.. problems];
    }

    private static string NameOf(WorkspaceSnapshot snapshot, string moduleRoot) =>
        snapshot.Modules.FirstOrDefault(module => PathNames.Same(Path.GetFullPath(module.Root), moduleRoot))?.Name ?? Path.GetFileName(moduleRoot);

    /// <summary>Takes what the server says of a project itself, which it says of the project's folder: that lies in the
    /// server's own workspace, and no editor shows it. Its errors are the module's import problems. Answers whether
    /// <paramref name="path"/> was such a folder.</summary>
    private bool TakeProjectProblems(string path, IReadOnlyList<JvmDiagnostic> problems)
    {
        if (language != "java" || state is null
            || !PathNames.Same(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? "", PathNames.Canonical(Path.Combine(state, "workspace")))) return false;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string[] errors = [.. problems.Where(problem => problem.Severity == JvmDiagnosticSeverity.Error).Select(problem => problem.Message).Distinct(StringComparer.Ordinal)];
        string[] before = projectProblems.GetValueOrDefault(name) ?? [];
        if (errors.Length == 0) projectProblems.TryRemove(name, out _);
        else projectProblems[name] = errors;
        if (!errors.SequenceEqual(before, StringComparer.Ordinal)) StatusChanged?.Invoke();
        return true;
    }

    /// <summary>What the server could not take of the project: as it answered the model, then as it has said since.</summary>
    public IReadOnlyList<JavaImportProblem> JavaImportProblems
    {
        get
        {
            if (projectProblems.IsEmpty || snapshot is not { } current) return modelProblems;
            Dictionary<string, JdtProject> made = madeProjects;
            return [.. modelProblems, .. projectProblems.OrderBy(project => project.Key, StringComparer.Ordinal).Where(project => made.ContainsKey(project.Key))
                .GroupBy(project => made[project.Key].ModuleRoot, PathNames.Comparer)
                .Where(module => !modelProblems.Any(problem => problem.ModuleRoot is { } root && PathNames.Same(root, module.Key)))
                .Select(module => new JavaImportProblem(module.Key, $"The Java language server could not build {NameOf(current, module.Key)}: {module.First().Value[0]}",
                    string.Join(Environment.NewLine, module.SelectMany(project => project.Value.Select(problem => $"{project.Key}: {problem}")))))];
        }
    }

    /// <summary>The problem that bears on a file, or null.</summary>
    public JavaImportProblem? JavaImportProblemFor(string path) =>
        snapshot is { } current ? JavaImportProblem.For(current, JavaImportProblems, path) : null;

    /// <summary>The JDT LS this client started, read when it started; null for another language's server.</summary>
    public JdtlsInstall? JdtlsInstall { get; private set; }

    /// <summary>JDT LS's own log, which holds every entry it forwarded and those it did not; null for another server.</summary>
    public string? ServerLogPath => language == "java" && state is { } workspace ? Path.Combine(workspace, "workspace", ".metadata", ".log") : null;

    /// <summary>The most files a change is told one by one; a branch switched or a build is more, and everything is read again.</summary>
    private const int MostToldApart = 200;

    /// <summary>Tells the server what changed on disk outside the editor (a branch switched, another program's file), which it
    /// does not watch for itself; null where what changed is not known. <paramref name="isOpen"/> says which files the
    /// server was sent: one deleted under its editor stays the editor's.</summary>
    public async Task FilesChangedAsync(IReadOnlyList<string>? paths, Func<string, bool> isOpen, CancellationToken cancel)
    {
        if (language != "java" || !IsReady || HasExited || snapshot is not { } current) return;
        List<object> changes = [];
        bool all = paths is null;
        // Asked on the window's thread: the snapshot's answers once made, and until then a look through its folders, which reads no disk.
        WorkspaceQueries? queries = current.ReadyQueries;
        foreach (string path in paths ?? [])
        {
            bool java = path.EndsWith(".java", StringComparison.OrdinalIgnoreCase);
            if (linkedRoots.Any(root => PathNames.Within(path, root)))
            {
                if (!java)
                {
                    // A folder moved in or away is told of alone; one that only holds what changed is told with it.
                    bool folder = Directory.Exists(path) || !File.Exists(path) && !Path.HasExtension(path);
                    all |= folder && !paths!.Any(inside => PathNames.IsUnder(inside, path));
                    continue;
                }
                bool there = File.Exists(path);
                if (!there && isOpen(path)) continue;
                changes.Add(new { uri = new Uri(path).AbsoluteUri, type = there ? 2 : 3 });
            }
            // The first file of a source folder that was not there: its source set has no project yet.
            else if (java && (queries?.InSourceFolder(path) ?? current.Modules.Any(module => module.SourceRoots.Any(root => PathNames.Within(path, root.Path))))) all = true;
            // What a generator wrote, in whatever way the build was started: a run, a test or a terminal.
            else if (java && !all && (queries?.InGeneratedFolder(path) ?? GeneratedRoots.Holds(current, path))) all = true;
            // A folder above one moved in or away, which is told of alone.
            else if (javaRoots.Any(root => PathNames.Within(root.Key, path) && Directory.Exists(root.Key) != root.Value)) all = true;
        }
        if (all || changes.Count > MostToldApart) await PublishModelAsync(cancel).ConfigureAwait(false);
        else if (changes.Count > 0) await NotifyAsync("workspace/didChangeWatchedFiles", new { changes }, cancel).ConfigureAwait(false);
    }

    /// <summary>Refreshes every Java project's disk files, performs a full workspace rebuild so closed-file diagnostics
    /// reflect disk state, and re-analyses open working copies while preserving unsaved text. Falls back to
    /// <c>java/buildWorkspace</c> when Wayfarer's JDT LS bundle is absent (or over an in-memory test transport).</summary>
    public async Task RefreshJavaDiagnosticsAsync(bool modelJustReloaded, CancellationToken cancel)
    {
        if (language != "java" || HasExited)
        {
            return;
        }
        if (!IsReady)
        {
            await WaitUntilReadyAsync(cancel).ConfigureAwait(false);
        }
        using IDisposable checking = BeginChecking();
        if (state is not null && BundleProblem is null)
        {
            // Link any newly created or removed source roots before rebuilding.
            if (!modelJustReloaded && snapshot is not null && javaRoots.Any(root => Directory.Exists(root.Key) != root.Value))
            {
                await PublishModelAsync(cancel).ConfigureAwait(false);
            }
            await RequestAsync("workspace/executeCommand", new { command = RefreshCommand }, cancel, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
        }
        else
        {
            await RequestAsync("java/buildWorkspace", true, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Takes the folders of classes compiled of other languages than Java, by their source set. Answers whether every project has them: one
    /// that could not be given them still reads the folder it had.</summary>
    internal async Task<bool> TakeLanguageClassesAsync(IReadOnlyDictionary<JvmSourceSetKey, string> folders, CancellationToken cancel)
    {
        languageClasses = folders;
        return await PublishModelAsync(cancel).ConfigureAwait(false);
    }
}
