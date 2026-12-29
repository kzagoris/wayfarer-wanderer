using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What a build, run, debug, test, profile or preview is of, in one snapshot: a module and its source set, what compiles
/// the set and what it runs on. A request is resolved once, from the names a person, a saved configuration or a command line says
/// (<see cref="Named"/>, <see cref="ForLaunch"/>, <see cref="ForTests"/>), and goes on with this; it is looked for again, by its keys,
/// only as a process is about to start, where the project may have been read again meanwhile (<see cref="Check"/>). All of it is
/// the build's own answer: what the Java server is given in place of it (<see cref="JdtWorkspaceModels"/>) is no part of it.</summary>
public sealed record JvmTarget
{
    private JvmTarget(WorkspaceSnapshot snapshot, JvmModule module, JvmSourceSet? set)
    {
        bool main = set is null or { Key.Name: "main" };
        Snapshot = snapshot;
        Of = module;
        In = set;
        Selector = SelectorOf(snapshot, module);
        Task = snapshot.BuildSystem == JvmBuildSystem.Maven && set is { IsTest: true } ? MavenJvmBuildAdapter.TestClasses
            : JvmBuild.ClassesTask(snapshot.BuildSystem, set?.Name ?? "main");
        CompileJdk = set?.Jdk?.Home ?? module.CompileToolchain.Home;
        RuntimeJdk = new[] { module.RuntimeToolchain.Home, module.CompileToolchain.Home, module.ImportToolchain.Home }.FirstOrDefault(home => !string.IsNullOrWhiteSpace(home));
        Outputs = set?.Outputs ?? [];
        Runtime = [.. (set?.RuntimeClasspath ?? []).Select(entry => entry.Path)];
        Classpath = !main || Runtime.Count > 0 ? Runtime : [.. (set?.CompileClasspath ?? []).Select(entry => entry.Path)];
    }

    /// <summary>The snapshot it was resolved in.</summary>
    public WorkspaceSnapshot Snapshot { get; }

    /// <summary>The module, as the snapshot has it.</summary>
    public JvmModule Of { get; }

    /// <summary>The source set, as the snapshot has it; null in a module that has no main one, or none at all.</summary>
    public JvmSourceSet? In { get; }

    /// <summary>Which module it is.</summary>
    public JvmModuleKey Module => Of.Key;

    /// <summary>Which source set it is.</summary>
    public JvmSourceSetKey? Set => In?.Key;

    /// <summary>The compilation that makes the set's classes of its Java; null where the build has none.</summary>
    public JvmCompilationKey? Compilation => In?.Compile;

    /// <summary>The set's name to the build tool.</summary>
    public string SetName => In?.Name ?? "main";

    /// <summary>What names the module alone in a <see cref="JvmBuildRequest"/>: in Gradle its path in the tree of builds (<c>:</c> for the
    /// root project, <c>lib:core</c>), and its id elsewhere.</summary>
    public string Selector { get; }

    /// <summary>The task that makes the set's classes, or the one that runs its tests.</summary>
    public string Task { get; private init; }

    /// <summary>The JDK that compiles the set.</summary>
    public string? CompileJdk { get; }

    /// <summary>The JDK its programs run on where a run configuration names none.</summary>
    public string? RuntimeJdk { get; }

    /// <summary>The JDK the build tool's wrapper runs on.</summary>
    public string? WrapperJdk => ProjectJdk.WrapperHome(Of);

    /// <summary>The folders the build writes the set's classes and resources to, in its order.</summary>
    public IReadOnlyList<string> Outputs { get; }

    /// <summary>The folder Wayfarer's own compile of an IntelliJ module writes to: the first its set declares; null where it declares none.</summary>
    public string? Output => Outputs.FirstOrDefault();

    /// <summary>What its programs run on, in the build's order; empty where the build resolved nothing.</summary>
    public IReadOnlyList<string> Runtime { get; }

    /// <summary>What a program is started on: <see cref="Runtime"/>, and for a main set without one what it is compiled with.</summary>
    public IReadOnlyList<string> Classpath { get; }

    /// <summary>Whether compiling this writes classes that a program of <paramref name="running"/> runs on: its own, or those of a set it uses
    /// that the workspace makes. By their paths, as another build's model has other keys for the same folder.</summary>
    public bool WritesClassesOf(JvmTarget running)
    {
        ArgumentNullException.ThrowIfNull(running);
        HashSet<string> used = new(running.Made().Concat(running.Classpath).Select(Whole), PathNames.Comparer);
        // An IntelliJ module's needs are compiled by what they are compiled with, however deep that goes.
        IEnumerable<string> deep = Snapshot.BuildSystem == JvmBuildSystem.Idea
            ? IdeaJvmBuildAdapter.CompileOrder(Snapshot, Of).SelectMany(module => SetOf(module, "main")?.Outputs ?? []) : [];
        return Made().Concat(deep).Any(folder => used.Contains(Whole(folder)));

        static string Whole(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>The set's own classes, and those of the workspace's sets that it is compiled with or runs on.</summary>
    private IEnumerable<string> Made() =>
        [.. Outputs, .. (In?.CompileClasspath ?? []).Concat(In?.RuntimeClasspath ?? []).Where(entry => entry.Target is not null || entry.Unresolved is not null)
            .SelectMany(entry => (string[])[entry.Path, .. entry.Target is { } used
                ? Snapshot.Module(used.Module)?.SourceSets.FirstOrDefault(set => set.Key == used)?.Outputs ?? [] : []])];

    /// <summary>The folder its programs start in: the run configuration's, else the module's.</summary>
    public string WorkingDirectory => Folder ?? Of.Root;

    /// <summary>The folder a run configuration names, full; null for the module's, whichever that is.</summary>
    private string? Folder { get; init; }

    /// <summary>Whether <see cref="Task"/> runs tests.</summary>
    private bool RunsTests { get; init; }

    /// <summary>A module's source set, its main one where none is given.</summary>
    public static JvmTarget To(WorkspaceSnapshot snapshot, JvmModule module, JvmSourceSet? set = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        return new(snapshot, module, set ?? SetOf(module, "main"));
    }

    /// <summary>The main set of the module a name means (<see cref="Named"/>).</summary>
    /// <exception cref="InvalidDataException">There is none, or it cannot be told, and why.</exception>
    public static JvmTarget To(WorkspaceSnapshot snapshot, string module)
    {
        (JvmModule? named, string? whyNot) = Named(snapshot, module);
        return named is null ? throw new InvalidDataException(whyNot) : To(snapshot, named);
    }

    /// <summary>The one module a name means: the one of that id, else the only one of that id or name in any case, as an older saved
    /// configuration may say it; <c>.</c> and <c>:</c> are the root's. Where there is none, several, or one that could not be read, it says so.</summary>
    public static (JvmModule? Module, string? WhyNot) Named(WorkspaceSnapshot snapshot, string name)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(name);
        IReadOnlyList<JvmModule> called = Called(snapshot, name);
        return called.Count == 0 ? (null, $"Module '{name}' is not in this project.")
            : called.Count > 1 ? (null, $"Which module '{name}' is cannot be told.{WorkspaceSnapshot.Several(called)}")
            : called[0] is { Failed: true } failed ? (null, $"Module '{failed.Name}' could not be read: {failed.Problem}")
            : SharesSelector(snapshot, called[0]) is { } other ? (null, $"Gradle would take '{SelectorOf(snapshot, called[0])}' for module '{called[0].Id}' or for '{other.Id}' ({other.Root}), so it cannot be told which is run.")
            : (called[0], null);
    }

    /// <summary>The modules a name may mean (<see cref="Named"/>).</summary>
    internal static IReadOnlyList<JvmModule> Called(WorkspaceSnapshot snapshot, string name)
    {
        IReadOnlyList<JvmModule> called = snapshot.Called(name);
        return called.Count == 0 && name is "." or ":" ? [.. snapshot.Modules.Where(module => PathNames.Same(module.Root, snapshot.Root))] : called;
    }

    /// <summary>Why a module is not what was asked for: the owner that was stated is another than the module's. Null where it is that, and where none was.</summary>
    private static string? OfAnother(JvmOwnerKey? owner, JvmModule module) => owner is null || SelectionOwners.Same(owner, module.Key.Build.Owner) ? null
        : $"Module '{module.Name}' was chosen of the build in {LinkAdmission.Shown(Path.GetFileName(owner.Root))}, and this one is another's.";

    /// <summary>Another module that Gradle's command line would name as it does this one; null for none, and in every other build.</summary>
    private static JvmModule? SharesSelector(WorkspaceSnapshot snapshot, JvmModule module)
    {
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle) return null;
        string selector = SelectorOf(snapshot, module);
        return snapshot.Modules.FirstOrDefault(other => !ReferenceEquals(other, module) && SelectorOf(snapshot, other) == selector);
    }

    /// <summary>What a run configuration starts, or why it cannot be told. The set is the one the configuration names, else the one
    /// that declares the main class. Of several that do, a configuration saved before one could be named runs main's, as it did;
    /// any other is refused. It asks the model alone, which has a class in the first set it was found in: what is about to be launched is
    /// asked for with <see cref="ForLaunchAsync"/>.</summary>
    public static (JvmTarget? Target, string? WhyNot) ForLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration) => ForLaunch(snapshot, configuration, files: false, default);

    /// <summary>As <see cref="ForLaunch(WorkspaceSnapshot, JvmLaunchConfiguration)"/>, with the module's other sets read for the class, on a pool thread:
    /// at the place the file of the listed one has. A Kotlin main whose file has another name in the other set is not seen.</summary>
    public static Task<(JvmTarget? Target, string? WhyNot)> ForLaunchAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, CancellationToken cancel) =>
        System.Threading.Tasks.Task.Run(() => ForLaunch(snapshot, configuration, files: true, cancel), cancel);

    private static (JvmTarget? Target, string? WhyNot) ForLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, bool files, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration is { Owner: null, OwnerProblem: { } problem }) return (null, problem);
        (JvmModule? module, string? whyNot) = Named(snapshot, configuration.Module);
        if (module is null || (whyNot = OfAnother(configuration.Owner, module)) is not null) return (null, whyNot);
        JvmSourceSet? main = SetOf(module, "main"), set = main;
        if (configuration.SourceSet.Length > 0)
        {
            set = SetOf(module, configuration.SourceSet);
            // A module that builds nothing now has no sets, and a configuration saved of its main one still names it: it goes on as one that names none.
            if (set is null && (module.SourceSets.Count > 0 || configuration.SourceSet != "main")) return (null, NoSet(module, configuration.SourceSet));
        }
        // A task of the build's own starts what it is configured to, of whichever set.
        else if (snapshot.BuildSystem == JvmBuildSystem.Idea || configuration.BuildTask.Length == 0 || configuration.VmOptions.Count > 0 || configuration.Jdk.Length > 0)
        {
            IReadOnlyList<JvmSourceSet> declaring = Declaring(module, configuration.MainClass, files, cancel);
            if (declaring.Count == 1) set = declaring[0];
            else if (declaring.Count > 1 && !(configuration.IsSaved && main is not null && declaring.Contains(main)))
                return (null, $"Several source sets of module '{module.Name}' have the class {configuration.MainClass}: {Names(declaring)}. Run it from its file, or name the set in the run configuration (sourceSet).");
        }
        if (snapshot.BuildSystem == JvmBuildSystem.Idea && set is { IsTest: true })
            return (null, $"{configuration.MainClass} is in the tests of module '{module.Name}', which Wayfarer does not compile in an IntelliJ project.");
        return (new(snapshot, module, set) { Folder = configuration.WorkingDirectory.Length > 0 ? Path.GetFullPath(configuration.WorkingDirectory) : null }, null);
    }

    /// <summary>What a run configuration starts, by the model alone (<see cref="ForLaunch(WorkspaceSnapshot, JvmLaunchConfiguration)"/>).</summary>
    /// <exception cref="InvalidDataException">It cannot be told, and why.</exception>
    public static JvmTarget Resolve(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        (JvmTarget? target, string? whyNot) = ForLaunch(snapshot, configuration);
        return target ?? throw new InvalidDataException(whyNot);
    }

    /// <summary>What a run configuration that is about to be launched starts (<see cref="ForLaunchAsync"/>).</summary>
    /// <exception cref="InvalidDataException">It cannot be told, and why.</exception>
    public static async Task<JvmTarget> ResolveAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, CancellationToken cancel)
    {
        (JvmTarget? target, string? whyNot) = await ForLaunchAsync(snapshot, configuration, cancel).ConfigureAwait(false);
        return target ?? throw new InvalidDataException(whyNot);
    }

    /// <summary>What runs the tests a selector names, or why it cannot be told; neither for the tests of the whole project. The set is
    /// the one the selector names, else the usual one, <c>test</c>. Gradle's task is <c>test</c> for that, and for another the one of the set's
    /// own name where the build has it: <c>test</c> would run none of its tests. It asks the model alone; what is about to run is asked for with
    /// <see cref="ForTestsAsync"/>.</summary>
    public static (JvmTarget? Target, string? WhyNot) ForTests(WorkspaceSnapshot snapshot, TestSelector selector) => ForTests(snapshot, selector, files: false, default);

    /// <summary>As <see cref="ForTests(WorkspaceSnapshot, TestSelector)"/>, with the set of a class the selector names no set of told, on a pool thread, by
    /// the file its name gives it: one that several test sets have is refused. A Kotlin class in a file of another name is taken for the
    /// usual set's.</summary>
    public static Task<(JvmTarget? Target, string? WhyNot)> ForTestsAsync(WorkspaceSnapshot snapshot, TestSelector selector, CancellationToken cancel) =>
        System.Threading.Tasks.Task.Run(() => ForTests(snapshot, selector, files: true, cancel), cancel);

    private static (JvmTarget? Target, string? WhyNot) ForTests(WorkspaceSnapshot snapshot, TestSelector selector, bool files, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.Module.Length == 0 && snapshot.Modules.Count > 0 && OfAnother(selector.Owner, snapshot.Modules[0]) is { } another) return (null, another);
        if (selector.Module.Length == 0) return selector.Scope == TestSelectorScope.Module ? (null, null) : (null, "Which module the tests are of is not known, so they cannot be run by themselves.");
        (JvmModule? module, string? whyNot) = Named(snapshot, selector.Module);
        if (module is null || (whyNot = OfAnother(selector.Owner, module)) is not null) return (null, whyNot);
        JvmSourceSet? usual = SetOf(module, "test"), chosen = null;
        IReadOnlyList<string> classes = selector.Scope switch
        {
            _ when snapshot.BuildSystem != JvmBuildSystem.Gradle => [],
            TestSelectorScope.Class or TestSelectorScope.Method => [selector.ClassName],
            TestSelectorScope.Multi => [.. selector.Targets!.Select(target => target.ClassName).Distinct(StringComparer.Ordinal)],
            _ => [],
        };
        // A package's or a whole set's tests too are run by the set's own task, where a set is named.
        if (snapshot.BuildSystem == JvmBuildSystem.Gradle && selector.SourceSet.Length > 0)
        {
            chosen = SetOf(module, selector.SourceSet);
            if (chosen is null) return (null, NoSet(module, selector.SourceSet));
            // The tests of a class among the main sources are the usual task's.
            if (chosen.Key.Name == "main") chosen = usual;
        }
        else if (files)
        {
            for (int at = 0; at < classes.Count; at++)
            {
                cancel.ThrowIfCancellationRequested();
                IReadOnlyList<JvmSourceSet> having = TestSets(module, classes[at]);
                if (having.Count > 1) return (null, $"Several source sets of module '{module.Name}' have the test class {classes[at]}: {Names(having)}. Run it from its file.");
                JvmSourceSet? own = having.Count == 0 ? usual : having[0];
                if (at > 0 && !ReferenceEquals(own, chosen))
                    return (null, $"The tests are of more than one source set of module '{module.Name}', which one Gradle task does not run. Run those of each set apart.");
                chosen = own;
            }
        }
        chosen ??= usual;
        string task = chosen is null || ReferenceEquals(chosen, usual) ? "test" : chosen.Name;
        return task == "test" || module.Tasks.Contains(task, StringComparer.Ordinal) ? (new(snapshot, module, chosen) { Task = task, RunsTests = true }, null)
            : (null, $"The tests are in the source set '{task}' of module '{module.Name}', and the build has no task '{task}' to run them. Its task 'test' would run none of them. "
                + "Add a Gradle task configuration for the task that does.");
    }

    /// <summary>What a file is of, for what is drawn of it: the first of the sets that have it (<see cref="JvmFileOwners"/>), else the main set of the deepest
    /// module around it; null outside every module. It asks nothing of the disk and waits for no answers.</summary>
    public static JvmTarget? OfFile(WorkspaceSnapshot snapshot, string path) => First(JvmFileOwners.Of(snapshot, path));

    private static JvmTarget? First(JvmFileOwners owners) => owners.First is { } first ? new(owners.Snapshot, first.Module, first.Set)
        : owners.Around is { } around ? To(owners.Snapshot, around) : null;

    /// <summary>What a file is run or tested of, or why nothing of it is (<see cref="JvmFileOwners.WhyNotRun"/>): one in no set, one a pattern leaves out, and one
    /// that two sets have alike are refused.</summary>
    public static (JvmTarget? Target, string? WhyNot) ForFile(WorkspaceSnapshot snapshot, string path)
    {
        JvmFileOwners owners = JvmFileOwners.Of(snapshot, path);
        return owners.WhyNotRun is { } whyNot ? (null, whyNot) : (First(owners), null);
    }

    /// <summary>The configuration saved for the main class that is about to run, by whichever name of its module it was saved: one that
    /// names no source set runs of the set wanted, and one that names another is another class's. Where no set is wanted, those saved
    /// for more than one set are none of them chosen. One saved for another owner's module is another class's too.</summary>
    public static JvmLaunchConfiguration? Saved(IEnumerable<JvmLaunchConfiguration> saved, WorkspaceSnapshot snapshot, JvmLaunchConfiguration wanted) => Saved(saved, snapshot, wanted, (LinkedWorkspace?)null);

    /// <summary>As <see cref="Saved(IEnumerable{JvmLaunchConfiguration}, WorkspaceSnapshot, JvmLaunchConfiguration)"/>, among all the builds of an opened folder: one saved before an
    /// owner could be named is the wanted one's only where no other build may be meant.</summary>
    public static JvmLaunchConfiguration? Saved(IEnumerable<JvmLaunchConfiguration> saved, WorkspaceSnapshot snapshot, JvmLaunchConfiguration wanted, LinkedImports linked)
    {
        ArgumentNullException.ThrowIfNull(linked);
        return Saved(saved, snapshot, wanted, linked.View);
    }

    /// <summary>As <see cref="Saved(IEnumerable{JvmLaunchConfiguration}, WorkspaceSnapshot, JvmLaunchConfiguration)"/>, in a folder that builds may be linked in: one saved
    /// before an owner could be named is the wanted one's where that alone has its module and class, and it is given with the owner that was wanted.</summary>
    internal static JvmLaunchConfiguration? Saved(IEnumerable<JvmLaunchConfiguration> saved, WorkspaceSnapshot snapshot, JvmLaunchConfiguration wanted, LinkedWorkspace? workspace)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(wanted);
        JvmModule? module = Named(snapshot, wanted.Module).Module;
        JvmModuleKey? of = module?.Key;
        JvmOwnerKey? owner = wanted.Owner ?? of?.Build.Owner;
        WorkspaceSlice? slice = workspace is null || !SelectionOwners.IsLinked(workspace) ? null : SelectionOwners.SliceOf(workspace, wanted.Owner, snapshot);
        bool IsOwners(JvmLaunchConfiguration item) => item.Owner is not null ? SelectionOwners.Same(item.Owner, slice?.Key ?? owner)
            : item.OwnerProblem is null && (workspace is not null && SelectionOwners.IsLinked(workspace) ? slice is not null && ReferenceEquals(SelectionOwners.OfLaunch(workspace, item).Slice, slice)
                : wanted.Owner is null || SelectionOwners.Same(wanted.Owner, of?.Build.Owner));
        JvmLaunchConfiguration[] same = [.. saved.Where(item => item.MainClass == wanted.MainClass
            && (item.Module == wanted.Module || of is not null && Named(snapshot, item.Module).Module?.Key == of) && IsOwners(item))
            .Select(item => item.Owner is null && wanted.Owner is not null ? item with { Owner = wanted.Owner } : item)];
        // One saved before a set was said by its key says it by its name.
        string SetOfIt(string name) => name.Length > 0 && module is not null && SetOf(module, name) is { } set ? set.Key.Name : name;
        if ((same.FirstOrDefault(item => item.SourceSet == wanted.SourceSet) ?? same.FirstOrDefault(item => SetOfIt(item.SourceSet) == SetOfIt(wanted.SourceSet))) is { } its) return its;
        if (wanted.SourceSet.Length == 0) return same.Select(item => SetOfIt(item.SourceSet)).Distinct(StringComparer.Ordinal).Count() == 1 ? same[0] : null;
        return same.FirstOrDefault(item => item.SourceSet.Length == 0) is { } any ? any with { SourceSet = wanted.SourceSet } : null;
    }

    /// <summary>Whether a process of it may start now: it was not cancelled, the folder is trusted, and the target is what it was. Where the
    /// project was read again since it was resolved, it is looked for by its keys. A command that is the build tool's own reads the build
    /// itself, so that is enough for it. One Wayfarer made of the snapshot is made again of the target there is now, and has to be the
    /// same. It is asked where the process starts, with nothing left to do but that.</summary>
    /// <param name="now">The project's snapshot now; null for who keeps none, as a launch outside a session.</param>
    /// <param name="made">What Wayfarer's command says of a target, word by word; null for a command of the build tool's own.</param>
    /// <param name="cancel">The request's cancellation.</param>
    /// <exception cref="TargetChangedException">The target is another now, or gone.</exception>
    public void Check(Func<WorkspaceSnapshot?>? now, Func<JvmTarget, IEnumerable<string>>? made, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        WorkspaceTrust.Check(Snapshot.Root);
        if (now is null) return;
        if (now() is not { } current) throw new TargetChangedException($"The project has no model now, so '{Of.Name}' cannot be run. Run it again once it is imported.");
        if (ReferenceEquals(current, Snapshot)) return;
        if (Again(current) is not { } again) throw new TargetChangedException($"The project changed while '{Of.Name}' was building, and what was to run is not in it as it was. Run it again.");
        bool same;
        try
        {
            same = made is null || made(this).SequenceEqual(made(again), StringComparer.Ordinal);
        }
        catch (Exception refused) when (refused is InvalidDataException or LaunchJdkMissingException)
        {
            // What there is now is no command at all: a JDK too old for what the module compiles for, or gone.
            same = false;
        }
        if (!same) throw new TargetChangedException($"The project changed while '{Of.Name}' was building. Run it again.");
    }

    /// <summary>This target in another snapshot, by its keys; null where it is gone, could not be read, or cannot be told from another by now.</summary>
    private JvmTarget? Again(WorkspaceSnapshot now)
    {
        if (now.Module(Module) is not { Failed: false } module || Named(now, module.Id).Module != module) return null;
        JvmSourceSet? set = Set is null ? SetOf(module, "main") : module.SourceSets.FirstOrDefault(one => one.Key == Set);
        if (Set is not null && set is null) return null;
        if (RunsTests && Of.Tasks.Contains(Task, StringComparer.Ordinal) && !module.Tasks.Contains(Task, StringComparer.Ordinal)) return null;
        JvmTarget again = new(now, module, set) { Folder = Folder };
        return RunsTests ? again with { Task = Task, RunsTests = true } : again;
    }

    /// <summary>The folders a debugger finds sources in, in the order the program finds classes: the set's own, those of the sets it runs
    /// on, then every other of the project, so the source shown of a class that several sets have is the one that runs. It may wait for
    /// the snapshot's answers: never on the window's thread.</summary>
    public IReadOnlyList<string> SourceFolders()
    {
        IEnumerable<JvmSourceRoot> run = Set is null ? []
            : Snapshot.Queries.References(Set, "runtime").Select(entry => entry.Set).OfType<JvmSourceSetKey>().Distinct()
                .SelectMany(key => Snapshot.Queries.Set(key)?.Set.Roots ?? []);
        return [.. (In?.Roots ?? []).Concat(run).Concat(Of.SourceRoots).Concat(Snapshot.Modules.SelectMany(module => module.SourceRoots))
            .Select(root => root.Path).Distinct(PathNames.Comparer)];
    }

    /// <summary>A set by the build tool's own key of it, else, as an older configuration may say it, by its name where one set alone has it.</summary>
    internal static JvmSourceSet? SetOf(JvmModule module, string name) => SetOf(module.SourceSets, name);

    /// <summary>The same among a module's sets: the one rule for which is its main one.</summary>
    internal static JvmSourceSet? SetOf(IReadOnlyList<JvmSourceSet> sets, string name) => sets.FirstOrDefault(set => set.Key.Name == name)
        ?? (sets.Where(set => set.Name == name).Take(2).ToArray() is [var one] ? one : null);

    /// <summary>The set a listed main class is in: of those that have the name the list says, the one whose folder holds its file, as an
    /// execution of Maven's may be called <c>main</c> beside the module's own main set. Null where the module has none of the name.</summary>
    public static JvmSourceSet? SetOf(JvmModule module, JvmMainClass main)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(main);
        JvmSourceSet[] named = [.. module.SourceSets.Where(set => set.Name == main.SourceSet || set.Key.Name == main.SourceSet)];
        return named.Length < 2 ? named.FirstOrDefault()
            : (main.SourcePath.Length == 0 ? null : named.FirstOrDefault(set => Code(set).Any(root => PathNames.IsUnder(main.SourcePath, root)))) ?? SetOf(module, main.SourceSet);
    }

    /// <summary>The source set a report says its tests ran of, where it says one: Gradle's reports name the task, which is called what the set is, and one that is a
    /// task of the module's and no set's tells of none. The name of a set that is gone is still its name.</summary>
    public static string? SetRan(JvmModule? module, string? reported) => string.IsNullOrEmpty(reported)
        || module is not null && module.SourceSets.All(set => set.Key.Name != reported) && module.Tasks.Contains(reported, StringComparer.Ordinal) ? null : reported;

    private static string Names(IEnumerable<JvmSourceSet> sets) => string.Join(", ", sets.Select(set => set.Key.Name));

    private static string NoSet(JvmModule module, string name) => $"Module '{module.Name}' has no source set '{name}' now. It has {(module.SourceSets.Count == 0 ? "none" : Names(module.SourceSets))}.";

    /// <summary>The sets that declare a main class: those the import found it in, and, with <paramref name="files"/>, as it lists a class once, each
    /// other set that is no test's and whose file at the same place declares it too.</summary>
    private static IReadOnlyList<JvmSourceSet> Declaring(JvmModule module, string mainClass, bool files, CancellationToken cancel)
    {
        JvmMainClass[] listed = [.. module.MainClasses.Where(main => main.ClassName == mainClass)];
        List<JvmSourceSet> sets = [.. listed.Select(main => SetOf(module, main)).OfType<JvmSourceSet>().Distinct()];
        foreach (JvmMainClass main in files ? listed.Where(main => main.SourcePath.Length > 0) : [])
        {
            if (SetOf(module, main) is not { } own || Code(own).FirstOrDefault(root => PathNames.IsUnder(main.SourcePath, root)) is not { } from) continue;
            string file = Path.GetRelativePath(from, main.SourcePath);
            foreach (JvmSourceSet set in module.SourceSets.Where(set => !set.IsTest && !sets.Contains(set)).ToArray())
            {
                cancel.ThrowIfCancellationRequested();
                if (Code(set).Any(root => Declares(Path.Combine(root, file), mainClass))) sets.Add(set);
            }
        }
        return sets;
    }

    /// <summary>A source file longer than this declares no main that is looked for.</summary>
    private const int LongestSource = 1 << 20;

    /// <summary>Whether a source file declares a main class.</summary>
    private static bool Declares(string path, string mainClass)
    {
        try
        {
            FileInfo file = new(path);
            if (!file.Exists || file.Length > LongestSource) return false;
            using StreamReader reader = new(path);
            char[] text = new char[LongestSource];
            int length = reader.ReadBlock(text, 0, text.Length);
            return JunitTestDiscovery.ScanMains(string.Empty, path, new string(text, 0, length), path.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)).Any(main => main.ClassName == mainClass);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The test sets that have a class, by the file its name gives it; where none does, the other sets beside main that do.</summary>
    private static IReadOnlyList<JvmSourceSet> TestSets(JvmModule module, string className)
    {
        string file = Path.Combine(className.Split('$')[0].Split('.'));
        JvmSourceSet[] having = [.. module.SourceSets.Where(set => set.Key.Name != "main"
            && Code(set).Any(root => File.Exists(Path.Combine(root, file + ".java")) || File.Exists(Path.Combine(root, file + ".kt"))))];
        return having.Any(set => set.IsTest) ? [.. having.Where(set => set.IsTest)] : having;
    }

    private static IEnumerable<string> Code(JvmSourceSet set) =>
        set.Roots.Where(root => root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources)).Select(root => root.Path);

    /// <summary>A module's selector (<see cref="Selector"/>): in Gradle as the build says it of a task that compiles the module, and where it
    /// says none, by the module's id, which is its path in the tree of builds too.</summary>
    internal static string SelectorOf(WorkspaceSnapshot snapshot, JvmModule module)
    {
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle) return module.Id;
        if (module.Compilations.FirstOrDefault(one => one.Selector is not null)?.Selector is { } task) return task.LastIndexOf(':') is > 0 and var end ? task[1..end] : ":";
        return PathNames.Same(module.Root, snapshot.Root) ? ":" : module.Id;
    }
}

/// <summary>What was asked for is not in the project any more as it was: nothing was started, and it can be asked for again.</summary>
public sealed class TargetChangedException(string message) : InvalidOperationException(message);
