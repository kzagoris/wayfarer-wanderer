using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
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
    private readonly Lock modelGate = new();

    /// <summary><see cref="languageClasses"/> by the folder of the build they were compiled of.</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<JvmSourceSetKey, string>> classesOf = new(PathNames.Comparer);

    /// <summary>The models of several builds, where the server is given those; <see cref="snapshot"/> is the opened folder's own then, or null.</summary>
    private JavaModels? linked;

    /// <summary>Of <see cref="linked"/> those the server has taken.</summary>
    private JavaModels? landed;

    /// <summary>Of <see cref="linked"/> those the server could not take, which it was not asked again to.</summary>
    private JavaModels? untaken;
    private IReadOnlyList<JvmObserved> observed = [];

    /// <summary>The session whose model the server is given where there is one build; null for a client that was given a model by itself.</summary>
    private volatile WorkspaceImportSession? importing;

    /// <summary>What the server has: the last model where it took all of it without a problem, and null where it did not, or is being given another.</summary>
    private JavaGiven? had;

    /// <summary>A model the server took whole.</summary>
    /// <param name="Of">The models of several builds; null for one.</param>
    /// <param name="Snapshots">Those of the builds.</param>
    /// <param name="Classes">The classes of other languages it was made with.</param>
    /// <param name="Disk">What the disk had before it was made.</param>
    /// <param name="Print">What stands for the projects, without the revision.</param>
    /// <param name="Trust">The trust of the builds' folders since before it was made.</param>
    private sealed record JavaGiven(JavaModels? Of, WorkspaceSnapshot[] Snapshots, IReadOnlyDictionary<JvmSourceSetKey, string> Classes, WorkspaceDisk Disk, string Print, WorkspaceTrust.TrustWatch Trust)
    {
        /// <summary>Whether these are the very models and classes it was made of.</summary>
        public bool IsOf(JavaModels? of, WorkspaceSnapshot[] snapshots, IReadOnlyDictionary<JvmSourceSetKey, string> classes) =>
            (Of is null ? of is null && ReferenceEquals(snapshots[0], Snapshots[0]) : of is not null && Of.IsSame(of))
            && Classes.Count == classes.Count && Classes.All(one => classes.TryGetValue(one.Key, out string? folder) && folder == one.Value);

        /// <summary>Whether it may stay the server's beside these: no build of it went or lost its trust since, though it be linked or trusted again by now, and these stand too.</summary>
        public bool MayStayFor(JavaModels? of) => (Of is null) == (of is null) && !Trust.IsLost && Of?.Hold.HasGone != true
            && (of is null || of.Hold.Put(static () => { }) == HoldEnd.None);
    }

    /// <summary>What the modules are called where there are several builds; null for one.</summary>
    private IReadOnlyDictionary<string, string>? moduleNames;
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

    /// <summary>The same of the models of several builds, which share the server and its Lombok.</summary>
    public bool NeedsRestartFor(JavaModels next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return language == "java" && !PathNames.Comparer.Equals(JdtlsLombok.JarOf(next.Snapshots, JdtlsLombok.Bundled()) ?? "", lombok ?? "");
    }

    /// <summary>Whether the server is of the models of several builds.</summary>
    public bool HasLinked => linked is not null;

    /// <summary>Whether those are the models the server's projects are to be of, given or about to be; not where it could not take them.</summary>
    public bool Has(JavaModels models) => linked is { } now && now.IsSame(models) && untaken?.IsSame(models) != true;

    /// <summary>Told each time the server's projects are worked out of the models, on any thread; for tests.</summary>
    internal Action? Projected { get; set; }

    /// <summary>Told each time it is looked at what the disk has, on any thread; for tests.</summary>
    internal Action? Looked { get; set; }

    /// <summary>Whether the server is being given a model, or it is being looked at whether it needs one; for tests.</summary>
    internal bool IsPublishing => publishing.CurrentCount == 0;

    /// <summary>Done as projects are made ready, just before the last look at whether what they are of still stands: for tests.</summary>
    internal Action? Giving { get; set; }

    /// <summary>Done as the server is about to be asked to take the models of several builds, which are held no more by then: for tests.</summary>
    internal Action? Asking { get; set; }

    /// <summary>Has the server make its projects of the models of several builds: nothing where it has newer ones, or those already and the disk is as it was, and nothing of what does not stand any more by the time
    /// it would be given.</summary>
    public async Task ReloadModelAsync(JavaModels next, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (Take(next)) await PublishModelAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>Takes these for what the server's projects are to be of; not where it has newer ones.</summary>
    private bool Take(JavaModels next)
    {
        lock (modelGate)
        {
            if (linked is { } now && next.Hold.IsBefore(now.Hold)) return false;
            (snapshot, linked) = (next.Own, next);
            configuration = new(snapshot, language, formatterChoice: formatterChoice, folder: root);
            return true;
        }
    }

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
    /// whether every project is now as the model has it, none left on what it had. The server is not asked where it took the
    /// very projects already without a problem and the disk is as it was then (<see cref="WorkspaceDisk"/>): it would read the same again.</summary>
    private async Task<bool> PublishModelAsync(CancellationToken cancel)
    {
        await publishing.WaitAsync(cancel).ConfigureAwait(false);
        using IDisposable checking = BeginChecking();
        bool taken = false;
        JavaModels? of = null;
        WorkspaceTrust.TrustWatch? trust = null;
        try
        {
            (IReadOnlyList<(WorkspaceSnapshot Snapshot, OwnerName Name)> builds, of) = Given();
            if (builds.Count == 0 || state is null) return false;
            if (BundleProblem is { } missing)
            {
                untaken = null;
                LetGivenGo();
                modelProblems = [new(null, "The Java language server could not load Wayfarer's extension, so it has no projects.", missing)];
                return false;
            }
            string file = Path.Combine(state, ModelFile);
            IReadOnlyDictionary<JvmSourceSetKey, string> compiled = languageClasses;
            JdtProjection projection;
            Dictionary<string, bool> there;
            Task<JsonElement>? asking;
            JsonElement answer = default;
            WorkspaceSnapshot[] snapshots;
            WorkspaceDisk disk;
            string print;
            bool isHad;
            while (true)
            {
                // Of one build it is held as its session has it. What took its place is given instead; where the folder was closed or lost its trust, nothing is.
                WorkspaceHold? alone = null;
                if (of is null && importing is { } session)
                {
                    alone = session.Hold();
                    if (alone is null || !PathNames.Same(alone.Opened, builds[0].Snapshot.Root)) return false;
                    if (alone.Owners[0].Snapshot is var newer && !ReferenceEquals(newer, builds[0].Snapshot))
                    {
                        lock (modelGate)
                        {
                            if (linked is null)
                            {
                                snapshot = newer;
                                configuration = new(newer, language, formatterChoice: formatterChoice, folder: root);
                            }
                        }
                        (builds, of) = Given();
                        continue;
                    }
                }
                (snapshots, print, isHad) = ([.. builds.Select(build => build.Snapshot)], "", false);
                trust?.Dispose();
                trust = WorkspaceTrust.Watch([.. snapshots.Select(one => one.Root)]);
                WorkspaceTrust.TrustWatch watch = trust;
                JavaModels? asked = of;
                // Before anything is read for the projects: what is written meanwhile is another disk the next time.
                (disk, bool isKnown) = await Task.Run(() =>
                {
                    Looked?.Invoke();
                    WorkspaceDisk now = WorkspaceDisk.Read(snapshots, compiled, cancel);
                    return (now, had is { } last && projectProblems.IsEmpty && last.IsOf(asked, snapshots, compiled) && now.IsSame(last.Disk) && last.MayStayFor(asked));
                }, cancel).ConfigureAwait(false);
                if (isKnown) return true;
                // The projects made of another model, where they are the ones the server has: nothing is written then.
                bool Has(JdtProjection made)
                {
                    print = PrintOf(made);
                    return isHad = had is { } last && projectProblems.IsEmpty && print == last.Print && disk.IsSame(last.Disk) && last.MayStayFor(asked);
                }
                IReadOnlyList<JvmObserved> last = observed;
                long next = ++modelRevision;
                there = new(PathNames.Comparer);
                asking = null;
                Task<JsonElement> AskAsync() => RequestAsync("workspace/executeCommand", new { command = ModelCommand, arguments = new[] { file } }, cancel, TimeSpan.FromMinutes(30));
                WorkspaceHold? held = of?.Hold ?? alone;
                bool HasGone() => asked is not null ? asked.Hold.HasGone : watch.IsLost || alone?.End is HoldEnd.Closed or HoldEnd.Untrusted or HoldEnd.Left;
                // Nothing is given once one of them went, was replaced or lost its trust: looked at as they are held, with the server asked in the same breath.
                HoldEnd Put(Action write)
                {
                    Giving?.Invoke();
                    LetGivenGo();
                    cancel.ThrowIfCancellationRequested();
                    HoldEnd refused = HoldEnd.None;
                    void Give()
                    {
                        // One build that was not trusted for a moment since is not given, though it be trusted again.
                        if (asked is null && watch.IsLost)
                        {
                            refused = HoldEnd.Untrusted;
                            return;
                        }
                        write();
                        asking = Task.Run(() =>
                        {
                            Asking?.Invoke();
                            cancel.ThrowIfCancellationRequested();
                            // Held no more by now: of a build that went since nothing is asked.
                            return HasGone() ? Task.FromResult(default(JsonElement)) : AskAsync();
                        }, CancellationToken.None);
                    }
                    if (held is null)
                    {
                        Give();
                        return refused;
                    }
                    HoldEnd over = held.Put(Give);
                    return over != HoldEnd.None ? over : refused;
                }
                (projection, IReadOnlyList<JvmObserved> readings, HoldEnd end) = await Task.Run(async () =>
                {
                    foreach (JvmSourceRoot root in builds.SelectMany(build => build.Snapshot.Modules).SelectMany(module => module.SourceRoots).Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava))
                        there[Path.GetFullPath(root.Path)] = Directory.Exists(root.Path);
                    return await WriteModelAsync(builds, last, compiled, file, next, modelSession, Put, cancel, Projected, Has).ConfigureAwait(false);
                }, cancel).ConfigureAwait(false);
                if (end == HoldEnd.None)
                {
                    observed = readings;
                    if (isHad) break;
                    answer = await (asking ?? AskAsync()).ConfigureAwait(false);
                    if (!HasGone()) break;
                    // The opened folder's own went, and nothing is left to give.
                    if (of is null) return false;
                    // A build went as the server took it: that is no answer of the workspace as it is, and what is left is given at once.
                    landed = null;
                    linkedRoots = [.. linkedRoots.Union(projection.Projects.SelectMany(project => project.Roots).Select(root => root.Path), PathNames.Comparer)];
                    end = HoldEnd.Replaced;
                }
                // Those that took their place are given instead. Where they are yet to be merged, whoever hears of that gives them.
                if (end != HoldEnd.Replaced || of is not null && (of.Newest() is not { } newest || !Take(newest))) return false;
                (builds, of) = Given();
            }
            IReadOnlyList<JdtProject> projects = projection.Projects;
            JavaModelApplied applied = isHad ? ModelApplied! : answer.Deserialize<JavaModelApplied>(ModelJson) ?? throw new InvalidDataException("The Java server took the model without a word.");
            ModelApplied = applied;
            (landed, untaken) = (of, null);
            moduleNames = of is null ? null : projection.Modules;
            javaRoots = there;
            // One it says nothing of is not known to be taken.
            bool isWhole = applied.Projects.Select(project => project.Name).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(projects.Select(project => project.Name).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            taken = isWhole && !applied.Projects.Any(project => project.Kept);
            // One it had a problem with is asked for again, whatever the model.
            if (isHad || applied.Revision == modelRevision && isWhole && applied.Projects.All(project => project is { Kept: false, Problems.Count: 0 }))
            {
                LetGivenGo();
                had = new(of, snapshots, compiled, disk, print, trust);
                trust = null;
                // Closed meanwhile: nobody lets go of it after this.
                if (lifetime.IsCancellationRequested) LetGivenGo();
            }
            madeProjects = projects.ToDictionary(project => project.Name, StringComparer.OrdinalIgnoreCase);
            foreach (string gone in projectProblems.Keys.Where(name => !madeProjects.ContainsKey(name))) projectProblems.TryRemove(gone, out _);
            string[] left = linkedRoots;
            linkedRoots = [.. projects.SelectMany(project => project.Roots).Select(root => root.Path).Distinct(PathNames.Comparer)];
            ForgetProblemsOf([.. left.Except(linkedRoots, PathNames.Comparer)]);
            modelProblems = of is null ? Problems(builds[0].Snapshot, projects, applied, NewestJava) : Problems(projection, applied, NewestJava);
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
            LetGivenGo();
            (landed, untaken) = (null, of);
            modelProblems = [new(null, "The Java language server could not take the project's model: " + TextCuts.To(error.Message, 301), error.ToString())];
        }
        finally
        {
            trust?.Dispose();
            publishing.Release();
        }
        StatusChanged?.Invoke();
        return taken;
    }

    /// <summary>The server has nothing that may stand for another model any more.</summary>
    private void LetGivenGo() => Interlocked.Exchange(ref had, null)?.Trust.Dispose();

    /// <summary>What stands for the projects of a projection, whatever revision they are given as.</summary>
    private static string PrintOf(JdtProjection made)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (JdtProject project in made.Projects)
        {
            byte[] one = JsonSerializer.SerializeToUtf8Bytes(project, ModelJson);
            hash.AppendData(BitConverter.GetBytes(one.Length));
            hash.AppendData(one);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The builds the server's projects are to be of, as they are now, and what holds them where they are several.</summary>
    private (IReadOnlyList<(WorkspaceSnapshot Snapshot, OwnerName Name)> Builds, JavaModels? Of) Given()
    {
        lock (modelGate)
        {
            return linked is { } several ? ([.. several.Hold.Owners.Select(owner => (owner.Snapshot, owner.Name))], several) : (snapshot is { } one ? [(one, OwnerName.Alone)] : [], null);
        }
    }

    /// <summary>Makes the model of <paramref name="current"/> as its disk is now and writes it to <paramref name="file"/>: what the disk has
    /// is read once, so the whole model is of one reading. The snapshot's answers are waited for as long as <paramref name="cancel"/> lets,
    /// and a cancelled publish writes nothing and replaces no model. Not for the window's thread.</summary>
    internal static async Task<(JdtProjection Projection, JvmObserved Reading)> WriteModelAsync(WorkspaceSnapshot current, JvmObserved? last,
        IReadOnlyDictionary<JvmSourceSetKey, string> classes, string file, long revision, string session, CancellationToken cancel)
    {
        (JdtProjection made, IReadOnlyList<JvmObserved> readings, _) = await WriteModelAsync([(current, OwnerName.Alone)], last is null ? [] : [last], classes, file, revision, session, write =>
        {
            write();
            return HoldEnd.None;
        }, cancel).ConfigureAwait(false);
        return (made, readings[0]);
    }

    /// <summary>The same for the builds of one server together. The file is put in its place by <paramref name="put"/>, which does it where they still stand; else it is as it was, and
    /// the answer says why. Nothing is written where <paramref name="isHad"/> says that the server has those projects.</summary>
    private static async Task<(JdtProjection Projection, IReadOnlyList<JvmObserved> Readings, HoldEnd End)> WriteModelAsync(IReadOnlyList<(WorkspaceSnapshot Snapshot, OwnerName Name)> builds,
        IReadOnlyList<JvmObserved> last, IReadOnlyDictionary<JvmSourceSetKey, string> classes, string file, long revision, string session, Func<Action, HoldEnd> put, CancellationToken cancel, Action? projected = null,
        Func<JdtProjection, bool>? isHad = null)
    {
        List<JdtOwner> owners = [];
        List<JvmObserved> readings = [];
        foreach ((WorkspaceSnapshot current, OwnerName name) in builds)
        {
            WorkspaceQueries queries = await QueriesAsync(current, cancel).ConfigureAwait(false);
            JvmObserved now = JvmObserved.Read(current, last.FirstOrDefault(reading => ReferenceEquals(reading.Snapshot, current)), classes, cancel);
            readings.Add(now);
            owners.Add(new(queries.Observing(now, cancel), name));
        }
        projected?.Invoke();
        JdtProjection made = JdtWorkspaceModels.Of(owners);
        cancel.ThrowIfCancellationRequested();
        if (isHad?.Invoke(made) == true) return (made, readings, HoldEnd.None);
        string staged = file + ".tmp";
        // With nothing linked what is left of a cancelled one stays for the next to write over, as ever.
        bool isLeft = builds.Any(build => build.Name.Folder is not null);
        try
        {
            using (FileStream stream = File.Create(staged))
                JsonSerializer.Serialize(stream, new JdtWorkspaceModel(revision, session, made.Projects), ModelJson);
            cancel.ThrowIfCancellationRequested();
            HoldEnd end = put(() => File.Move(staged, file, overwrite: true));
            isLeft = end != HoldEnd.None;
            return (made, readings, end);
        }
        finally
        {
            if (isLeft)
                try { File.Delete(staged); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* the next writes over it */ }
        }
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
    internal static JavaImportProblem[] Problems(WorkspaceSnapshot snapshot, IReadOnlyList<JdtProject> made, JavaModelApplied applied, int? newest) =>
        Problems(root => NameOf(snapshot, root), made, applied, newest);

    /// <summary>The same of the projects of several owners, whose modules are called as the projection has them (<see cref="JdtProjection.Modules"/>).</summary>
    internal static JavaImportProblem[] Problems(JdtProjection made, JavaModelApplied applied, int? newest) =>
        Problems(root => made.Modules.GetValueOrDefault(root) ?? Path.GetFileName(root), made.Projects, applied, newest);

    private static JavaImportProblem[] Problems(Func<string, string> nameOf, IReadOnlyList<JdtProject> made, JavaModelApplied applied, int? newest)
    {
        ILookup<string, string> said = applied.Projects.SelectMany(project => project.Problems.Select(problem => (project.Name, problem)))
            .ToLookup(pair => pair.Name, pair => pair.problem, StringComparer.Ordinal);
        List<JavaImportProblem> problems = [];
        foreach (IGrouping<string, JdtProject> module in made.GroupBy(project => project.ModuleRoot, PathNames.Comparer))
        {
            string name = nameOf(module.Key);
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
            WorkspaceSnapshot? current = snapshot;
            IReadOnlyDictionary<string, string>? names = moduleNames;
            if (projectProblems.IsEmpty || current is null && names is null) return modelProblems;
            Dictionary<string, JdtProject> made = madeProjects;
            string Called(string moduleRoot) => names is null ? NameOf(current!, moduleRoot) : names.GetValueOrDefault(moduleRoot) ?? Path.GetFileName(moduleRoot);
            return [.. modelProblems, .. projectProblems.OrderBy(project => project.Key, StringComparer.Ordinal).Where(project => made.ContainsKey(project.Key))
                .GroupBy(project => made[project.Key].ModuleRoot, PathNames.Comparer)
                .Where(module => !modelProblems.Any(problem => problem.ModuleRoot is { } root && PathNames.Same(root, module.Key)))
                .Select(module => new JavaImportProblem(module.Key, $"The Java language server could not build {Called(module.Key)}: {module.First().Value[0]}",
                    string.Join(Environment.NewLine, module.SelectMany(project => project.Value.Select(problem => $"{project.Key}: {problem}")))))];
        }
    }

    /// <summary>The problem that bears on a file, or null.</summary>
    public JavaImportProblem? JavaImportProblemFor(string path) =>
        Given().Builds is { Count: > 0 } builds ? JavaImportProblem.For([.. builds.Select(build => build.Snapshot)], JavaImportProblems, path) : null;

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
        if (language != "java" || !IsReady || HasExited) return;
        WorkspaceSnapshot[] builds = [.. Given().Builds.Select(build => build.Snapshot)];
        if (builds.Length == 0) return;
        List<object> changes = [];
        bool all = paths is null;
        // Asked on the window's thread: the snapshot's answers once made, and until then a look through its folders, which reads no disk.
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
            else if (java && builds.Any(build => build.ReadyQueries?.InSourceFolder(path) ?? build.Modules.Any(module => module.SourceRoots.Any(root => PathNames.Within(path, root.Path))))) all = true;
            // What a generator wrote, in whatever way the build was started: a run, a test or a terminal.
            else if (java && !all && builds.Any(build => build.ReadyQueries?.InGeneratedFolder(path) ?? GeneratedRoots.Holds(build, path))) all = true;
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
            if (!modelJustReloaded && Given().Builds.Count > 0 && javaRoots.Any(root => Directory.Exists(root.Key) != root.Value))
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
    /// <param name="build">The folder of the build they are of, where there are others whose classes stay; null for the opened folder's alone.</param>
    internal async Task<bool> TakeLanguageClassesAsync(IReadOnlyDictionary<JvmSourceSetKey, string> folders, CancellationToken cancel, string? build = null)
    {
        lock (modelGate)
        {
            if (build is null) classesOf.Clear();
            classesOf[PathNames.Canonical(build ?? root)] = folders;
            languageClasses = Together();
        }
        return await PublishModelAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>Forgets the classes of a build that went. Done once no model that names them is being given: the one without the build was asked for before.</summary>
    internal async Task ForgetLanguageClassesAsync(string build, CancellationToken cancel)
    {
        lock (modelGate)
        {
            if (classesOf.Remove(PathNames.Canonical(build))) languageClasses = Together();
        }
        await publishing.WaitAsync(cancel).ConfigureAwait(false);
        publishing.Release();
    }

    private Dictionary<JvmSourceSetKey, string> Together()
    {
        Dictionary<JvmSourceSetKey, string> all = [];
        foreach ((JvmSourceSetKey set, string folder) in classesOf.Values.SelectMany(folders => folders)) all[set] = folder;
        return all;
    }

    /// <summary>Whether the server's projects are to be of this very model, alone or beside others.</summary>
    internal bool HasModelOf(WorkspaceSnapshot model)
    {
        lock (modelGate) return linked is { } several ? several.Snapshots.Any(one => ReferenceEquals(one, model)) : ReferenceEquals(snapshot, model);
    }
}
