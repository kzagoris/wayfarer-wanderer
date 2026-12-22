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
        Runtime = main ? module.Classpath.Runtime : [.. set!.RuntimeClasspath.Select(entry => entry.Path)];
        Classpath = main && Runtime.Count == 0 ? module.Classpath.Compile : Runtime;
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

    /// <summary>The folder Wayfarer's own compile of an IntelliJ module writes to: the first its set declares; null where it declares none. Only
    /// a module made by hand with no sets has it at the head of what it runs on, where another's classes may be too.</summary>
    public string? Output => In is not null ? Outputs.FirstOrDefault() : Of.SourceSets.Count == 0 ? Runtime.FirstOrDefault() : null;

    /// <summary>What its programs run on, in the build's order; empty where the build resolved nothing.</summary>
    public IReadOnlyList<string> Runtime { get; }

    /// <summary>What a program is started on: <see cref="Runtime"/>, and for a main set without one what it is compiled with.</summary>
    public IReadOnlyList<string> Classpath { get; }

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
        IReadOnlyList<JvmModule> called = snapshot.Called(name);
        if (called.Count == 0 && name is "." or ":") called = [.. snapshot.Modules.Where(module => PathNames.Same(module.Root, snapshot.Root))];
        return called.Count == 0 ? (null, $"Module '{name}' is not in this project.")
            : called.Count > 1 ? (null, $"Which module '{name}' is cannot be told.{WorkspaceSnapshot.Several(called)}")
            : called[0] is { Failed: true } failed ? (null, $"Module '{failed.Name}' could not be read: {failed.Problem}")
            : SharesSelector(snapshot, called[0]) is { } other ? (null, $"Gradle would take '{SelectorOf(snapshot, called[0])}' for module '{called[0].Id}' or for '{other.Id}' ({other.Root}), so it cannot be told which is run.")
            : (called[0], null);
    }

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
        (JvmModule? module, string? whyNot) = Named(snapshot, configuration.Module);
        if (module is null) return (null, whyNot);
        JvmSourceSet? main = SetOf(module, "main"), set = main;
        if (configuration.SourceSet.Length > 0)
        {
            set = SetOf(module, configuration.SourceSet);
            // A model made by hand may have no sets: its folders are its main set's.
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
        if (selector.Module.Length == 0) return (null, null);
        (JvmModule? module, string? whyNot) = Named(snapshot, selector.Module);
        if (module is null) return (null, whyNot);
        JvmSourceSet? usual = SetOf(module, "test"), chosen = null;
        IReadOnlyList<string> classes = selector.Scope switch
        {
            _ when snapshot.BuildSystem != JvmBuildSystem.Gradle => [],
            TestSelectorScope.Class or TestSelectorScope.Method => [selector.ClassName],
            TestSelectorScope.Multi => [.. selector.Targets!.Select(target => target.ClassName).Distinct(StringComparer.Ordinal)],
            _ => [],
        };
        if (classes.Count > 0 && selector.SourceSet.Length > 0 && module.SourceSets.Count > 0)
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

    /// <summary>What a file is of, for what is drawn of it: the first of the sets that have it (<see cref="Holding"/>), else the main set of the deepest
    /// module around it; null outside every module. It asks nothing of the disk and waits for no answers.</summary>
    public static JvmTarget? OfFile(WorkspaceSnapshot snapshot, string path)
    {
        IReadOnlyList<(JvmTarget Target, bool Compiled, int Depth)> held = Holding(snapshot, path);
        if (held.Count > 0) return held[0].Target;
        return snapshot.Modules.Where(module => PathNames.Within(path, module.Root)).MaxBy(module => module.Root.Length) is { } around ? To(snapshot, around) : null;
    }

    /// <summary>What a file is run or tested of, or why it cannot be told: as <see cref="OfFile"/>, but two sets that have the file alike are not
    /// chosen between.</summary>
    public static (JvmTarget? Target, string? WhyNot) ForFile(WorkspaceSnapshot snapshot, string path)
    {
        IReadOnlyList<(JvmTarget Target, bool Compiled, int Depth)> held = Holding(snapshot, path);
        (JvmTarget Target, bool Compiled, int Depth)[] equal = held.Count == 0 ? [] : [.. held.Where(one => (one.Compiled, one.Depth) == (held[0].Compiled, held[0].Depth))];
        return equal.Length > 1 ? (null, $"{Path.GetFileName(path)} is in {equal.Length} source sets alike: {string.Join(", ", equal.Select(one => $"{one.Target.Of.Id}:{one.Target.Set?.Name ?? "main"}"))}. Choose one in a run configuration (module and sourceSet).")
            : OfFile(snapshot, path) is { } target ? (target, null) : (null, $"{Path.GetFileName(path)} is in no module of this project.");
    }

    /// <summary>The sets a folder of which holds a file, each once: those one of whose compilations takes it first (a pattern of the build may leave it
    /// out), then the deepest folder's, then main's, then by key. The order is one whether the snapshot's answers are made or not; made, they
    /// also know a folder by its other spellings.</summary>
    private static IReadOnlyList<(JvmTarget Target, bool Compiled, int Depth)> Holding(WorkspaceSnapshot snapshot, string path)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);
        return Holding(snapshot, snapshot.ReadyQueries, path);
    }

    /// <param name="snapshot">The snapshot.</param>
    /// <param name="answers">Its answers as they were when this was asked, null for not made: they may be made meanwhile, and are not looked at again.</param>
    /// <param name="path">The file.</param>
    private static IReadOnlyList<(JvmTarget Target, bool Compiled, int Depth)> Holding(WorkspaceSnapshot snapshot, WorkspaceQueries? answers, string path)
    {
        IEnumerable<(JvmModule Module, JvmSourceSet? Set, string Folder)> folders = answers is { } ready
            ? ready.ContextsFor(path).Members.Where(member => member.Set is not null).Select(member => (member.Module, member.Set, member.Folder))
            : [];
        // A module made by hand may have folders and no sets, which the answers do not have.
        folders = folders.Concat(snapshot.Modules.Where(module => answers is null || module.SourceSets.Count == 0).SelectMany(module => module.SourceSets.Count > 0
            ? module.SourceSets.SelectMany(set => FoldersOf(module, set).Select(folder => (module, (JvmSourceSet?)set, folder)))
            : module.SourceRoots.Select(root => (module, (JvmSourceSet?)null, root.Path))).Where(at => PathNames.Within(path, at.Item3)));
        return [.. folders.Select(at => (at.Module, at.Set, Compiled: Compiles(at.Module, at.Set, at.Folder, path), Depth: Path.TrimEndingDirectorySeparator(at.Folder).Length))
            .OrderByDescending(at => at.Compiled).ThenByDescending(at => at.Depth).ThenBy(at => at.Set is null or { Key.Name: "main" } ? 0 : at.Set.IsTest ? 2 : 1)
            .ThenBy(at => $"{at.Module.Key.Build.Root}\n{at.Module.Key.Path}\n{at.Set?.Key.Name}", StringComparer.Ordinal)
            .DistinctBy(at => (at.Module.Key, at.Set?.Key))
            .Select(at => (new JvmTarget(snapshot, at.Module, at.Set), at.Compiled, at.Depth))];
    }

    /// <summary>The folders a file of a set may be in, as <see cref="WorkspaceQueries"/> has them.</summary>
    private static IEnumerable<string> FoldersOf(JvmModule module, JvmSourceSet set) =>
        set.Roots.Select(root => root.Path).Concat(set.Languages.SelectMany(language => language.Folders)).Concat(set.Generators.Select(generator => generator.Path))
            .Append(set.Compiler?.GeneratedSources).Append(GeneratedRoots.SourceOutput(module, set.Compiler)).OfType<string>().Select(Path.GetFullPath);

    /// <summary>Whether a compilation of the set takes a file in its folder; false for a file no compilation is of, as a view or a picture.</summary>
    private static bool Compiles(JvmModule module, JvmSourceSet? set, string folder, string path)
    {
        if (set is null || JvmLanguageSession.LanguageOf(path) is not { } language || !PathNames.Within(path, folder)) return false;
        string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
        return module.Compilations.Any(one => one.Language == language && one.Sets.Contains(set.Key)
            && AntPatterns.Takes(relative, AntPatterns.Normalized(one.Options?.Includes), AntPatterns.Normalized(one.Options?.Excludes)));
    }

    /// <summary>The configuration saved for the main class that is about to run, by whichever name of its module it was saved: one that
    /// names no source set runs of the set wanted, and one that names another is another class's. Where no set is wanted, those saved
    /// for more than one set are none of them chosen.</summary>
    public static JvmLaunchConfiguration? Saved(IEnumerable<JvmLaunchConfiguration> saved, WorkspaceSnapshot snapshot, JvmLaunchConfiguration wanted)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(wanted);
        JvmModuleKey? of = Named(snapshot, wanted.Module).Module?.Key;
        JvmLaunchConfiguration[] same = [.. saved.Where(item => item.MainClass == wanted.MainClass
            && (item.Module == wanted.Module || of is not null && Named(snapshot, item.Module).Module?.Key == of))];
        if (same.FirstOrDefault(item => item.SourceSet == wanted.SourceSet) is { } its) return its;
        if (wanted.SourceSet.Length == 0) return same.Select(item => item.SourceSet).Distinct(StringComparer.Ordinal).Count() == 1 ? same[0] : null;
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
        // A set made for a module by hand, which has none, is still that.
        if (Set is not null && set is null && (Of.SourceSets.Count > 0 || module.SourceSets.Count > 0)) return null;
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
    private static JvmSourceSet? SetOf(JvmModule module, string name) => module.SourceSets.FirstOrDefault(set => set.Key.Name == name)
        ?? (module.SourceSets.Where(set => set.Name == name).Take(2).ToArray() is [var one] ? one : null);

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
    private static string SelectorOf(WorkspaceSnapshot snapshot, JvmModule module)
    {
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle) return module.Id;
        if (module.Compilations.FirstOrDefault(one => one.Selector is not null)?.Selector is { } task) return task.LastIndexOf(':') is > 0 and var end ? task[1..end] : ":";
        return PathNames.Same(module.Root, snapshot.Root) ? ":" : module.Id;
    }
}

/// <summary>What was asked for is not in the project any more as it was: nothing was started, and it can be asked for again.</summary>
public sealed class TargetChangedException(string message) : InvalidOperationException(message);
