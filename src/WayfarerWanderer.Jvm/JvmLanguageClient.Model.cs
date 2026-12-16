using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A project of the Java server as it stands after a model was applied (<c>Jdtls/WorkspaceModel.java</c>).</summary>
public sealed record JavaProjectState(string Name, string? Location, string? Jdk, int Roots, int Libraries, IReadOnlyList<string> Problems);

/// <summary>What came of a model applied: its revision, the newest Java the server compiles, how many projects were made,
/// changed and removed, and each of them.</summary>
public sealed record JavaModelApplied(long Revision, string NewestJava, int Created, int Changed, int Removed, long Milliseconds,
    IReadOnlyList<JavaProjectState> Projects);

// The Java server's projects, made from Wayfarer's own import of the build: the server imports nothing itself.
public sealed partial class JvmLanguageClient
{
    private const string ModelCommand = "wayfarer.applyWorkspaceModel";
    private const string ModelFile = "wayfarer-model.json";

    /// <summary>Whether Java's projects come of the snapshot and not of m2e's and Buildship's own import. Off until every
    /// build tool's acceptance tests pass on it.</summary>
    internal static bool OwnImport { get; set; } = Environment.GetEnvironmentVariable("WAYFARER_OWN_JAVA_IMPORT") == "1";

    private static readonly JsonSerializerOptions ModelJson = new(JsonSerializerDefaults.Web);

    /// <summary>One model at a time, and each with a revision of its own: a Kotlin compile or a build changes what a snapshot
    /// comes to without a new snapshot.</summary>
    private readonly SemaphoreSlim publishing = new(1);
    private readonly TaskCompletionSource serving = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string modelSession = Guid.NewGuid().ToString("N");
    private long modelRevision;
    private IReadOnlyDictionary<string, string> kotlinClasses = new Dictionary<string, string>(PathNames.Comparer);
    private IReadOnlyList<JavaImportProblem> modelProblems = [];
    private string? lombok;
    private string[] linkedRoots = [];

    /// <summary>Whether this server's projects are made from the snapshot.</summary>
    private bool OwnsModel { get; init; }

    /// <summary>The model the server last took; null before one.</summary>
    internal JavaModelApplied? ModelApplied { get; private set; }

    /// <summary>The snapshot this server was last told of.</summary>
    public WorkspaceSnapshot? Snapshot => snapshot;

    /// <summary>Whether a server started for <paramref name="next"/> would run with another Lombok than this one, which takes
    /// it only as it starts.</summary>
    public bool NeedsRestartFor(WorkspaceSnapshot next) =>
        OwnsModel && !PathNames.Comparer.Equals(JdtlsLombok.Jar(next, JdtlsLombok.Bundled()) ?? "", lombok ?? "");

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
    /// generated, as each is now. What it cannot take is an import problem (<see cref="JavaImportProblems"/>).</summary>
    private async Task PublishModelAsync(CancellationToken cancel)
    {
        await publishing.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (snapshot is not { } current || state is null) return;
            if (BundleProblem is { } missing)
            {
                modelProblems = [new(null, "The Java language server could not load Wayfarer's extension, so it has no projects.", missing)];
                return;
            }
            string file = Path.Combine(state, ModelFile);
            IReadOnlyDictionary<string, string> kotlin = kotlinClasses;
            long next = ++modelRevision;
            IReadOnlyList<JdtProject> projects = await Task.Run(() =>
            {
                IReadOnlyList<JdtProject> made = JdtWorkspaceModels.Projects(current, kotlin);
                string staged = file + ".tmp";
                using (FileStream stream = File.Create(staged))
                    JsonSerializer.Serialize(stream, new JdtWorkspaceModel(next, modelSession, made), ModelJson);
                File.Move(staged, file, overwrite: true);
                return made;
            }, cancel).ConfigureAwait(false);
            JsonElement answer = await RequestAsync("workspace/executeCommand", new { command = ModelCommand, arguments = new[] { file } }, cancel,
                TimeSpan.FromMinutes(30)).ConfigureAwait(false);
            JavaModelApplied applied = answer.Deserialize<JavaModelApplied>(ModelJson) ?? throw new InvalidDataException("The Java server took the model without a word.");
            ModelApplied = applied;
            linkedRoots = [.. projects.SelectMany(project => project.Roots).Select(root => root.Path).Distinct(PathNames.Comparer)];
            modelProblems = Problems(current, projects, applied);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            || error is TimeoutException && !cancel.IsCancellationRequested)
        {
            if (HasExited) throw;
            modelProblems = [new(null, "The Java language server could not take the project's model: " + TextCuts.To(error.Message, 301), error.ToString())];
        }
        finally { publishing.Release(); }
        StatusChanged?.Invoke();
    }

    /// <summary>Each module's problems, as the server had them of its source sets.</summary>
    private static JavaImportProblem[] Problems(WorkspaceSnapshot snapshot, IReadOnlyList<JdtProject> made, JavaModelApplied applied)
    {
        Dictionary<string, JdtProject> projects = made.ToDictionary(project => project.Name, StringComparer.Ordinal);
        return [.. applied.Projects.Where(project => project.Problems.Count > 0 && projects.ContainsKey(project.Name))
            .GroupBy(project => projects[project.Name].ModuleRoot, PathNames.Comparer)
            .Select(module => new JavaImportProblem(module.Key,
                $"The Java language server: {snapshot.Modules.First(m => PathNames.Same(Path.GetFullPath(m.Root), module.Key)).Name}: {module.First().Problems[0]}",
                string.Join(Environment.NewLine, module.SelectMany(project => project.Problems.Select(problem => $"{project.Name}: {problem}")))))];
    }

    /// <summary>The most files a change is told one by one; a branch switched or a build is more, and everything is read again.</summary>
    private const int MostToldApart = 200;

    /// <summary>Tells the server what changed on disk outside the editor (a branch switched, another program's file), which it
    /// does not watch for itself; null where what changed is not known. <paramref name="isOpen"/> says which files the
    /// server was sent: one deleted under its editor stays the editor's.</summary>
    public async Task FilesChangedAsync(IReadOnlyList<string>? paths, Func<string, bool> isOpen, CancellationToken cancel)
    {
        if (!OwnsModel || !IsReady || HasExited || snapshot is not { } current) return;
        List<object> changes = [];
        bool all = paths is null;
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
            else if (java && current.Modules.Any(module => module.SourceRoots.Any(root => PathNames.Within(path, root.Path)))) all = true;
        }
        if (all || changes.Count > MostToldApart) await PublishModelAsync(cancel).ConfigureAwait(false);
        else if (changes.Count > 0) await NotifyAsync("workspace/didChangeWatchedFiles", new { changes }, cancel).ConfigureAwait(false);
    }

    /// <summary>Takes the folders of compiled Kotlin classes, by module root, and answers the modules that have one.</summary>
    internal async Task<IReadOnlyList<string>> TakeKotlinClassesAsync(IReadOnlyDictionary<string, string> folders, CancellationToken cancel)
    {
        kotlinClasses = folders;
        await PublishModelAsync(cancel).ConfigureAwait(false);
        return [.. folders.Keys];
    }
}
