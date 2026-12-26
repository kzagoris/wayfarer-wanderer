namespace WayfarerWanderer.Jvm;

public enum JvmBuildSystem
{
    Maven,
    Gradle,
    Idea,
}

public enum JvmSourceKind
{
    MainJava,
    MainKotlin,
    TestJava,
    TestKotlin,
    MainResources,
    TestResources,
    Generated,
}

public sealed record JvmSourceRoot(string Path, JvmSourceKind Kind);

public sealed record JvmClasspath
{
    public JvmClasspath(
        IReadOnlyList<string> compile,
        IReadOnlyList<string> test,
        IReadOnlyList<string> runtime)
    {
        Compile = compile ?? throw new ArgumentNullException(nameof(compile));
        Test = test ?? throw new ArgumentNullException(nameof(test));
        Runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    public JvmClasspath(string compile, string test, string runtime)
        : this(Split(compile), Split(test), Split(runtime))
    {
    }

    public IReadOnlyList<string> Compile { get; }

    public IReadOnlyList<string> Test { get; }

    public IReadOnlyList<string> Runtime { get; }

    private static IReadOnlyList<string> Split(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }
        return value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

public sealed record JvmToolchain(string? Home, int? LanguageVersion, string? Vendor)
{
    /// <summary>What the module asked for (its build's declaration or the project's), met or not; null for nothing.</summary>
    public JdkRequirement? Requirement { get; init; }

    /// <summary>The module asked for a JDK and no JDK on this machine meets it.</summary>
    public bool Missing => Home is null && Requirement is not null;
}

public sealed record JvmMainClass(string ClassName, string SourcePath)
{
    /// <summary>True where the build names it (<c>application.mainClass</c>, a Boot or exec plugin's configuration),
    /// false where a scan of the sources found it.</summary>
    public bool Configured { get; init; }

    /// <summary>The source set whose sources declare it (Gradle's <c>main</c>, or another such as <c>jmh</c>): its runtime
    /// classpath launches it, and its classes are compiled first.</summary>
    public string SourceSet { get; init; } = "main";
}

/// <summary>One classpath entry, in order: its file or folder, and either the library's coordinates
/// (<c>group:artifact:version[:classifier]</c>) or the source set whose outputs it is (<see cref="JvmSourceSet.Id"/>), as it is
/// shown: which one it is, <see cref="Target"/> says.</summary>
public sealed record JvmClasspathEntry(string Path, string? Coordinates, string? ModuleRef)
{
    /// <summary>The source set of the workspace it is made of; null for a library, and where it is not known (<see cref="Unresolved"/>).</summary>
    public JvmSourceSetKey? Target { get; init; }

    /// <summary>Why it is not known which source set an entry of the workspace's own is made of; null where it is, and for a library.</summary>
    public string? Unresolved { get; init; }

    /// <summary>The compilation of another module's <see cref="JvmModule.Platforms"/> that made it, by the target or the variant the build
    /// tool resolved, whichever sets that has; null for what no such made, and where the build tool does not say. Beside
    /// <see cref="Target"/>, which stays as Java's view of the workspace has it.</summary>
    public JvmCompilationKey? MadeBy { get; init; }

    /// <summary>Why it is not known which compilation of a module with platforms made it; null where it is, and for what no such made.</summary>
    public string? MadeByUnknown { get; init; }

    /// <summary>The module it is of, on a classpath of <see cref="JvmPlatforms"/> where that is known and which of its sets is not, as of an Android library
    /// with no variant selected; null for any other.</summary>
    public JvmModuleKey? Module { get; init; }
}

/// <summary>What a set is known to use in a scope (<c>compile</c> or <c>runtime</c>) and no file is known for, as two modules
/// have the name the build says it by: its coordinates where it has any, and why.</summary>
public sealed record JvmUnresolvedEntry(string Scope, string? Coordinates, string Why);

/// <summary>A source set of a module (Gradle's <c>main</c>, <c>test</c>, a plugin's <c>testFixtures</c>; Maven's main and
/// test), with its own roots, outputs and ordered classpaths. Ids are <c>module:set</c>, to show and to choose by.</summary>
public sealed record JvmSourceSet(
    string Id,
    string Name,
    bool IsTest,
    IReadOnlyList<JvmSourceRoot> Roots,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<JvmClasspathEntry> CompileClasspath,
    IReadOnlyList<JvmClasspathEntry> RuntimeClasspath)
{
    /// <summary>Which set it is, whatever it is called.</summary>
    public required JvmSourceSetKey Key { get; init; }

    /// <summary>What its classpaths lack of what the build says it uses.</summary>
    public IReadOnlyList<JvmUnresolvedEntry> Unresolved { get; init; } = [];

    /// <summary>The compilation of its module that makes the set's classes of its Java (<see cref="JvmModule.Compilations"/>); null
    /// where the build runs none for it. Others may compile it too.</summary>
    public JvmCompilationKey? Compile { get; init; }

    /// <summary>How the set's Java is compiled: the <see cref="JvmCompilation.Options"/> of <see cref="Compile"/> in a set its module
    /// has, whatever was given here. Where it has no compilation it is what was given: how the build would compile it, for the editor to
    /// read it by, and null where nothing says so.</summary>
    public JvmCompilerSettings? Compiler { get => compiled is { } by ? by.Options : field; init; }

    /// <summary>The JDK the set's own compile runs on, where the build may give it another than its module's
    /// (Elasticsearch's <c>main22</c>); null for the module's. That of <see cref="Compile"/>, as <see cref="Compiler"/> is.</summary>
    public JvmToolchain? Jdk { get => compiled is { } by ? by.Jdk : field; init; }

    /// <summary>Its own compilation, as its module has it; null where it has none. Apart from what was given, which a set whose
    /// compilation is gone has again.</summary>
    private JvmCompilation? compiled;

    /// <summary>This set compiled by <paramref name="own"/>; with none, with no <see cref="Compile"/> and what it was given.</summary>
    internal JvmSourceSet CompiledBy(JvmCompilation? own) =>
        ReferenceEquals(compiled, own) && (own is not null || Compile is null) ? this : this with { compiled = own, Compile = own?.Key };

    /// <summary>The set's sources in languages other than Java and Kotlin, whose classes its Java may use.</summary>
    public IReadOnlyList<JvmLanguageSources> Languages { get; init; } = [];

    /// <summary>The folders the build writes sources of the set to, and what writes them; <see cref="GeneratedSources"/> says
    /// which are there.</summary>
    public IReadOnlyList<JvmGenerator> Generators { get; init; } = [];

    /// <summary>What Kotlin has of a set of <see cref="JvmPlatforms"/>; null for any other.</summary>
    public JvmKotlinSet? Kotlin { get; init; }
}

/// <summary>One run of a compiler that the build has, over the sources of one set, several, or none that is known. It is there
/// because the build runs it, or the project's files say it is, and never because of what a folder is called. A set may be in
/// several, as a multi-release jar's sources are.</summary>
/// <param name="Key">Which one it is.</param>
/// <param name="Language">What it compiles: <c>java</c> or <c>kotlin</c>.</param>
/// <param name="Target">What it compiles for: <c>jvm</c>, or the <see cref="JvmKotlinTarget"/> of that name of one in <see cref="JvmPlatforms"/>.</param>
/// <param name="IsTest">Whether it compiles tests.</param>
/// <param name="Sets">The sets of its module whose sources it takes, in the build's order; empty where none is known to hold them.</param>
public sealed record JvmCompilation(JvmCompilationKey Key, string Language, string Target, bool IsTest, IReadOnlyList<JvmSourceSetKey> Sets)
{
    /// <summary>What runs it alone on the build tool's command line (<c>:core:compileJava</c>, <c>compiler:compile@java9</c>), or
    /// Wayfarer's own task for an IntelliJ module; null where nothing is known to.</summary>
    public string? Selector { get; init; }

    /// <summary>The folders it writes classes to; none where that is not known, and for one that only runs annotation processors.</summary>
    public IReadOnlyList<string> Outputs { get; init; } = [];

    /// <summary>The Android variant it is of; null for none.</summary>
    public string? Variant => Key.Variant;

    /// <summary>What a Java one compiles with; null for Kotlin's, and where that is not known (<see cref="Unknown"/>).</summary>
    public JvmCompilerSettings? Options { get; init; }

    /// <summary>What a Kotlin one compiles with; null for Java's, and where none of it is known (<see cref="Unknown"/>).</summary>
    public JvmKotlinSettings? Kotlin { get; init; }

    /// <summary>The JDK it runs on; null for its module's, or where nothing tells it from that. One with neither a home nor a
    /// requirement is not known: the build tool would have to look for it, and may download one.</summary>
    public JvmToolchain? Jdk { get; init; }

    /// <summary>Why its options, or some of them, are not known; null where they all are.</summary>
    public string? Unknown { get; init; }

    /// <summary>Which of its sources are in no set, and why; null where <see cref="Sets"/> has all.</summary>
    public string? Unplaced { get; init; }

    /// <summary>Whether its sets were told by the files there at import, as a Gradle task's that is no set's own are: a file added
    /// since may be in another, which a new import says.</summary>
    public bool Observed { get; init; }
}

/// <summary>A folder of generated sources and its producers: Gradle's tasks by path, or Maven's goals
/// (<c>protobuf-maven-plugin:compile</c>), whose own folders below it only they know.</summary>
public sealed record JvmGenerator(string Path, IReadOnlyList<string> Producers);

/// <summary>What a Maven module depends on of another module of its build (<see cref="JvmModule.Id"/>), by type and
/// classifier, empty for none; its scope is Maven's, or <c>packaged</c> where a plugin takes the file itself.</summary>
public sealed record JvmSibling(string Module, string Type, string Classifier, string Scope)
{
    /// <summary>Which module it is; null where that is not known (<see cref="Unresolved"/>).</summary>
    public JvmModuleKey? Target { get; init; }

    /// <summary>Why it is not known which module it is; null where it is.</summary>
    public string? Unresolved { get; init; }
}

/// <summary>Sources in a JVM language other than Java and Kotlin (<c>groovy</c>, <c>scala</c>, <c>aspectj</c>): the folders they
/// are among, and the Gradle task that compiles them (<c>:core:compileAspectj</c>); null on Maven.</summary>
public sealed record JvmLanguageSources(string Language, IReadOnlyList<string> Folders, string? Task);

/// <summary>A file a build evaluation read, stamped as it was read: last write in milliseconds since the epoch and
/// length, -1 for one that was absent.</summary>
public sealed record JvmBuildInput(string Path, long Modified, long Length)
{
    /// <summary>Whether only <see cref="JvmModule.Platforms"/> are read by it, and nothing that is compiled or run now: a change to it is another import all the same.</summary>
    public bool IsPlatforms { get; init; }
}

public sealed record JvmModule(
    string Id,
    string Name,
    string Root,
    IReadOnlyList<JvmSourceRoot> SourceRoots,
    JvmClasspath Classpath,
    JvmToolchain ImportToolchain,
    JvmToolchain CompileToolchain,
    JvmToolchain RuntimeToolchain,
    IReadOnlyList<string> Tasks,
    IReadOnlyList<JvmMainClass> MainClasses)
{
    /// <summary>Which module it is, whatever it is called: <see cref="Id"/> is what a person, a saved configuration and the
    /// build's command line name it by, and may be another module's too.</summary>
    public required JvmModuleKey Key { get; init; }

    /// <summary>Library jars named by an IntelliJ module whose files are not on disk.</summary>
    public IReadOnlyList<string> AbsentLibraries { get; init; } = [];

    // The sets and compilations as they were given, whichever order a copy gives them in, and what is made of them once asked for.
    private readonly IReadOnlyList<JvmSourceSet> sets = [];
    private readonly IReadOnlyList<JvmCompilation> compilations = [];
    private readonly IReadOnlyList<JvmSourceRoot> roots = SourceRoots;
    private readonly JvmClasspath classpath = Classpath;
    private Made made = new();

    /// <summary>The module's source sets as the build evaluates them, each compiled as its own compilation here is.</summary>
    public IReadOnlyList<JvmSourceSet> SourceSets
    {
        get => Of.Sets;
        init
        {
            sets = value;
            made = new();
        }
    }

    /// <summary>The folders of the module's sets in order, for what takes a module whole. Derived from <see cref="SourceSets"/>, and
    /// what was given only for a module that has none.</summary>
    public IReadOnlyList<JvmSourceRoot> SourceRoots
    {
        get => Of.Roots;
        init
        {
            roots = value;
            made = new();
        }
    }

    /// <summary>The compile and runtime classpaths of the module's main set and the runtime one of its tests, for what runs and tests
    /// a module whole. Derived from <see cref="SourceSets"/>, and what was given only for a module that has none.</summary>
    public JvmClasspath Classpath
    {
        get => Of.Classpath;
        init
        {
            classpath = value;
            made = new();
        }
    }

    /// <summary>What the build compiles of the module, each of sets the module has; one that is there twice is had once.</summary>
    public IReadOnlyList<JvmCompilation> Compilations
    {
        get => Of.Compilations;
        init
        {
            compilations = value;
            made = new();
        }
    }

    /// <summary>Why part of the module could not be evaluated (a dependency that does not resolve, a missing toolchain)
    /// while the rest of it stands; null when it evaluated whole.</summary>
    public string? Problem { get; init; }

    /// <summary>What a multiplatform or an Android module is compiled for, which nothing but the Kotlin server's projection goes by; null
    /// for any other module.</summary>
    public JvmPlatforms? Platforms { get; init; }

    /// <summary>Whether nothing of the module could be evaluated: its build file is wrong, and the others' stand.</summary>
    public bool Failed => Problem is not null && SourceSets.Count == 0;

    /// <summary>What a Maven module depends on of the build's other modules (<see cref="MavenBuildPlan"/>).</summary>
    public IReadOnlyList<JvmSibling> Siblings { get; init; } = [];

    /// <summary>The Maven profiles active for the module.</summary>
    public IReadOnlyList<string> ActiveProfiles { get; init; } = [];

    public JvmSourceSet? SourceSet(string name) =>
        SourceSets.FirstOrDefault(set => string.Equals(set.Name, name, StringComparison.Ordinal));

    /// <summary>The folder of the JDK that compiles code of the module whose own JDK is <paramref name="own"/> (a compilation's, a set's):
    /// that one, else the module's, else the one the import ran on, the first whose folder is there; null for none. It asks the disk.</summary>
    public string? CompileHome(JvmToolchain? own = null) =>
        new[] { own?.Home, CompileToolchain.Home, ImportToolchain.Home }.FirstOrDefault(home => home is { Length: > 0 } && Directory.Exists(home));

    private static IReadOnlyList<JvmSourceRoot> RootsOf(IReadOnlyList<JvmSourceSet> sets) => [.. sets.SelectMany(set => set.Roots)];

    private static JvmClasspath ClasspathOf(IReadOnlyList<JvmSourceSet> sets)
    {
        JvmSourceSet? main = sets.FirstOrDefault(set => set.Name == "main"), test = sets.FirstOrDefault(set => set.Name == "test") ?? sets.FirstOrDefault(set => set.IsTest);
        static IReadOnlyList<string> Paths(IReadOnlyList<JvmClasspathEntry>? entries) => entries is null ? [] : [.. entries.Select(entry => entry.Path)];
        return new(Paths(main?.CompileClasspath), Paths(test?.RuntimeClasspath), Paths(main?.RuntimeClasspath));
    }

    private Views Of => made.Views ?? made.Publish(Normalized());

    /// <summary>What is made of what was given: no compilation of a set the module lacks, and each set with its own compilation where
    /// that is one of its Java and compiles it, else with none.</summary>
    private Views Normalized()
    {
        HashSet<JvmSourceSetKey> keys = [.. sets.Select(set => set.Key)];
        Dictionary<JvmCompilationKey, JvmCompilation> byKey = [];
        List<JvmCompilation> kept = [];
        foreach (JvmCompilation compilation in compilations)
        {
            if (byKey.ContainsKey(compilation.Key)) continue;
            JvmSourceSetKey[] members = [.. compilation.Sets.Where(keys.Contains).Distinct()];
            JvmCompilation one = members.Length == compilation.Sets.Count ? compilation
                : compilation with { Sets = members, Unplaced = compilation.Unplaced ?? "a source set it compiled is not the module's" };
            byKey[one.Key] = one;
            kept.Add(one);
        }
        JvmSourceSet[] compiled = [.. sets.Select(set => set.CompiledBy(set.Compile is { } key && byKey.TryGetValue(key, out JvmCompilation? own)
            && own.Language == "java" && own.Sets.Contains(set.Key) ? own : null))];
        return new(compiled, kept, compiled.Length > 0 ? RootsOf(compiled) : roots, compiled.Length > 0 ? ClasspathOf(compiled) : classpath);
    }

    private sealed record Views(IReadOnlyList<JvmSourceSet> Sets, IReadOnlyList<JvmCompilation> Compilations, IReadOnlyList<JvmSourceRoot> Roots, JvmClasspath Classpath);

    /// <summary>Where the views are kept once made: a copy that changes what they are made of has a new one. It is no part of what a
    /// module is, so any two are equal.</summary>
    private sealed class Made
    {
        private Views? views;

        public Views? Views => Volatile.Read(ref views);

        /// <summary>Keeps the first views made, whichever thread made them, so every reader has the same.</summary>
        public Views Publish(Views made) => Interlocked.CompareExchange(ref views, made, null) ?? made;

        public override bool Equals(object? obj) => obj is Made;

        public override int GetHashCode() => 0;
    }
}

public sealed record WorkspaceSnapshot(
    long Generation,
    string Root,
    JvmBuildSystem BuildSystem,
    string BuildFile,
    JvmToolchain ToolingToolchain,
    IReadOnlyList<JvmModule> Modules)
{
    /// <summary>The builds the modules are of, the one opened among them.</summary>
    public IReadOnlyList<JvmWorkspaceBuild> Builds { get; init; } = [];

    /// <summary>The folder an IntelliJ project compiles into (<c>out</c>), when this snapshot is one.</summary>
    public string? OutputRoot { get; init; }

    /// <summary>The Android variant the import asked for; null where it left that to the rule (<see cref="JvmAndroid.SelectedBy"/>).</summary>
    public string? AndroidVariant { get; init; }

    /// <summary>What an import of an Android module went by that no file of the build says (<see cref="ProjectJdk.AndroidSettings"/>); null where nobody asked.</summary>
    public string? AndroidSettings { get; init; }

    /// <summary>The files the evaluation read: a change to one means the snapshot may no longer stand.</summary>
    public IReadOnlyList<JvmBuildInput> BuildInputs { get; init; } = [];

    /// <summary>The modules. A copy with others has their main classes and tasks.</summary>
    public IReadOnlyList<JvmModule> Modules
    {
        get;
        init
        {
            field = value;
            MainClasses = MainClassesOf(value);
            Tasks = TasksOf(value);
        }
    } = Modules;

    public IReadOnlyList<JvmMainClass> MainClasses { get; private init; } = MainClassesOf(Modules);

    public IReadOnlyList<string> Tasks { get; private init; } = TasksOf(Modules);

    private static IReadOnlyList<JvmMainClass> MainClassesOf(IReadOnlyList<JvmModule> modules) => [.. modules.SelectMany(module => module.MainClasses)];

    private static IReadOnlyList<string> TasksOf(IReadOnlyList<JvmModule> modules) => [.. modules.SelectMany(module => module.Tasks).Distinct(StringComparer.Ordinal)];

    /// <summary>Whether the build has a file: it is in a source folder of one of its sets. One below a module that failed is
    /// not said to be outside. Never makes the answers nor waits for them, so the window's thread may ask: until they are made
    /// (<see cref="ReadyQueries"/>) it looks through the sets' folders by their paths, which reads no disk.</summary>
    public bool Has(string path) => ReadyQueries is { } ready ? ready.Has(path) : Scanned(path);

    /// <summary><see cref="Has"/> by a look through every set's folders.</summary>
    private bool Scanned(string path) => Modules.Any(module => module.Failed && Passenger.Core.PathNames.Within(path, module.Root)
        || module.SourceSets.Any(set => JvmSetFolder.Of(module, set).Any(folder => Passenger.Core.PathNames.Within(path, folder.Path))));

    /// <summary>The answers of this snapshot, made on this thread if no one has made them yet, or waited for while another makes
    /// them: never on the window's thread, which takes <see cref="ReadyQueries"/>. A copy made with <c>with</c> has answers of its own.</summary>
    public WorkspaceQueries Queries => Holder.Get();

    /// <summary>The answers once they are made; null before, and never made or waited for here.</summary>
    public WorkspaceQueries? ReadyQueries => Holder.Ready;

    /// <summary>Has the answers made on a pool thread, unless they are made or being made: null where they could not be, as
    /// <paramref name="cancel"/> stopped them or they failed (said by <see cref="WorkspaceQueries.Failed"/>), and a later ask tries again.
    /// Never faults.</summary>
    public Task<WorkspaceQueries?> PrepareQueriesAsync(CancellationToken cancel = default) => Holder.Prepare(cancel);

    private Indexed Holder
    {
        get
        {
            Indexed now = Volatile.Read(ref indexed);
            if (ReferenceEquals(now.Snapshot, this)) return now;
            // A copy has the one it was made of, which answers of another snapshot.
            Indexed made = new(this);
            return ReferenceEquals(Interlocked.CompareExchange(ref indexed, made, now), now) ? made : Volatile.Read(ref indexed);
        }
    }

    private Indexed indexed = Indexed.None;

    /// <summary>Where the answers are kept once made, with the snapshot they are of. It is no part of what a snapshot is, so any two are equal.</summary>
    private sealed class Indexed(WorkspaceSnapshot? snapshot)
    {
        public static Indexed None { get; } = new(null);

        private readonly Lock gate = new();
        private WorkspaceQueries? made;
        private Task<WorkspaceQueries?>? preparing;

        public WorkspaceSnapshot? Snapshot { get; } = snapshot;

        public WorkspaceQueries? Ready => Volatile.Read(ref made);

        public WorkspaceQueries Get()
        {
            if (Ready is { } done) return done;
            Task<WorkspaceQueries?>? running;
            lock (gate) running = preparing;
            // One being made on a pool thread is waited for; one stopped or failed is made here.
            if (running?.GetAwaiter().GetResult() is { } prepared) return prepared;
            lock (gate)
            {
                if (made is not { } built) Volatile.Write(ref made, built = new WorkspaceQueries(Snapshot!));
                return built;
            }
        }

        public Task<WorkspaceQueries?> Prepare(CancellationToken cancel)
        {
            lock (gate)
            {
                if (made is { } done) return Task.FromResult<WorkspaceQueries?>(done);
                if (preparing is { IsCompleted: false } running) return running;
                return preparing = Task.Run(() => Build(cancel), CancellationToken.None);
            }
        }

        private WorkspaceQueries? Build(CancellationToken cancel)
        {
            try
            {
                WorkspaceQueries built = new(Snapshot!, cancel);
                lock (gate)
                {
                    if (made is null) Volatile.Write(ref made, built);
                    return made;
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                WorkspaceQueries.Report(error);
                return null;
            }
        }

        public override bool Equals(object? obj) => obj is Indexed;

        public override int GetHashCode() => 0;
    }

    /// <summary>Whether a module's part is an earlier import's, its build file being wrong now (<see cref="KeepingWhatFailed"/>):
    /// what edits files all over the project waits, as it does for a stale model.</summary>
    public bool IsPartlyOld { get; init; }

    /// <summary>The modules that are an earlier import's, each with the problem that kept this one's from being had.</summary>
    public IReadOnlySet<JvmModuleKey> Retained { get; init; } = System.Collections.Frozen.FrozenSet<JvmModuleKey>.Empty;

    /// <summary>This model with the modules that failed as <paramref name="last"/> had them, their problem said: a build file
    /// half edited does not take its module's code from the editor. So are those that could not be resolved for want of one, and
    /// those below a Maven POM that does not read, which may be what lists them, unless their own file is gone. One missing
    /// otherwise was taken out of the build. However often it fails, what is kept is of the last import that had it.</summary>
    /// <param name="last">The model there is.</param>
    /// <param name="read">The build's files as they were when that was last found so, where that was after it was made; null for its own.</param>
    public WorkspaceSnapshot KeepingWhatFailed(WorkspaceSnapshot? last, IReadOnlyList<JvmBuildInput>? read = null)
    {
        HashSet<JvmModuleKey> failed = [.. Modules.Where(module => module.Failed).Select(module => module.Key)];
        if (last is null || failed.Count == 0 || !Passenger.Core.PathNames.Same(last.Root, Root)) return this;
        Dictionary<JvmModuleKey, JvmModule> before = last.Modules.ToDictionary(module => module.Key);
        HashSet<JvmModuleKey> retained = [];
        bool isSameChoice = ChoosesAs(last, read ?? last.BuildInputs, failed);
        bool UsesFailed(JvmPlatforms platforms) => platforms.SourceSets.Any(set => set.CompileClasspath.Any(entry => entry.Target is { } used && failed.Contains(used.Module))
            || set.Kotlin?.Uses.Any(used => used.Target is { } other && failed.Contains(other.Module)) == true);
        // Gradle's settings and IntelliJ's modules.xml list every module; a Maven POM that has no sources of its own lists some.
        List<JvmModule> unlisted = [];
        if (BuildSystem == JvmBuildSystem.Maven)
        {
            JvmModule[] lists = [.. Modules.Where(module => module.Failed && before.GetValueOrDefault(module.Key) is { SourceSets.Count: 0 })];
            HashSet<JvmModuleKey> now = [.. Modules.Select(module => module.Key)];
            foreach (JvmModule had in last.Modules.Where(module => !now.Contains(module.Key)))
            {
                if (lists.Where(list => list.Key.Build == had.Key.Build && Passenger.Core.PathNames.IsUnder(had.Root, list.Root)).MaxBy(list => list.Root.Length) is { } above
                    && File.Exists(Path.Combine(had.Key.Build.Root, had.Key.Path)))
                {
                    unlisted.Add(had with { Problem = above.Problem });
                    failed.Add(had.Key);
                    retained.Add(had.Key);
                }
            }
        }
        bool Uses(JvmModule module) => module.SourceSets.Any(set => set.CompileClasspath.Concat(set.RuntimeClasspath)
            .Any(entry => entry.Target is { } used && failed.Contains(used.Module)));
        List<JvmModule> modules = [];
        foreach (JvmModule module in Modules)
        {
            // One that was kept before has a problem and is good all the same.
            JvmModule? kept = module.Problem is { } problem && before.GetValueOrDefault(module.Key) is { SourceSets.Count: > 0 } had
                && (module.Failed || (had.Problem is null || last.Retained.Contains(had.Key)) && Uses(had)) ? had with { Problem = problem } : null;
            if (kept is not null) retained.Add(module.Key);
            modules.Add(WithPlatforms(kept ?? module, module));
        }
        return Compatible(this with { IsPartlyOld = true, Modules = [.. modules, .. unlisted], Retained = retained });

        // Platforms are kept apart from the module's own view of itself, and by more: never those of another variant than this import has or would have.
        JvmModule WithPlatforms(JvmModule kept, JvmModule now)
        {
            JvmPlatforms? old = before.GetValueOrDefault(now.Key)?.Platforms;
            bool isLost = now.Platforms is { } read ? read.Problems.Count > 0 && old is { Problems.Count: 0 } && UsesFailed(old) && read.Android is null == old.Android is null
                    || IsUntold(read.Android, old?.Android)
                : now.Failed || retained.Contains(now.Key);
            return isLost && old is not null && (old.Android is null || isSameChoice) ? kept with { Platforms = old with { IsRetained = true } } : kept with { Platforms = now.Platforms };
        }
    }

    /// <summary>Whether this import chose, and for what failed in it would choose, the Android variants that <paramref name="last"/> did: it went by the same
    /// settings, each module read both times has the same selection whole, and no file but the failed modules' own is another. A variant follows of all the
    /// build's scripts (a fallback of the one that uses a library, the names there are), so what a changed one makes of a module that failed is not known.</summary>
    private bool ChoosesAs(WorkspaceSnapshot last, IReadOnlyList<JvmBuildInput> read, HashSet<JvmModuleKey> failed)
    {
        if (last.AndroidVariant != AndroidVariant || last.AndroidSettings != AndroidSettings) return false;
        Dictionary<JvmModuleKey, JvmAndroid> before = last.Modules.Where(module => module.Platforms?.Android is not null).ToDictionary(module => module.Key, module => module.Platforms!.Android!);
        foreach (JvmModule module in Modules)
            if (module.Platforms?.Android is { } now && before.GetValueOrDefault(module.Key) is { } then && !now.IsSelectedAs(then) && !IsUntold(now, then)) return false;
        string[] roots = [.. Modules.Where(module => failed.Contains(module.Key)).Select(module => module.Root)];
        // The nearest module's: the root's script is not a failed one's for lying above it, nor is what a module below a failed one has.
        bool IsOfFailed(string path) => Modules.Where(module => Passenger.Core.PathNames.IsUnder(path, module.Root)).MaxBy(module => module.Root.Length) is { } of && roots.Contains(of.Root);
        Dictionary<string, JvmBuildInput> inputs = new(Passenger.Core.PathNames.Comparer);
        foreach (JvmBuildInput input in read) inputs[input.Path] = input;
        foreach (JvmBuildInput input in BuildInputs)
            if (inputs.Remove(input.Path, out JvmBuildInput? then) ? then != input && !IsOfFailed(input.Path) : !IsOfFailed(input.Path)) return false;
        return inputs.Keys.All(IsOfFailed);
    }

    /// <summary>Whether a module had a variant and has none now, which nobody asked for: beside a module that failed that is for not knowing what uses it.</summary>
    private static bool IsUntold(JvmAndroid? now, JvmAndroid? then) => now is { Selected: null, Asked: null } && then is { Selected: not null };

    /// <summary>A model some of whose modules are an earlier import's, with no such module as it was where it is compiled with a variant that its dependency
    /// is not read in now: its platforms go, and of its own view what named the compilation.</summary>
    private static WorkspaceSnapshot Compatible(WorkspaceSnapshot snapshot)
    {
        for (bool changed = true; changed;)
        {
            changed = false;
            HashSet<JvmCompilationKey> read = [.. snapshot.Modules.SelectMany(module => module.Platforms?.Compilations ?? []).Select(one => one.Key)];
            bool IsGone(JvmClasspathEntry entry) => entry.MadeBy is { } made && !read.Contains(made);
            List<JvmModule> modules = [];
            foreach (JvmModule module in snapshot.Modules)
            {
                JvmModule kept = module;
                if (module.Platforms is { IsRetained: true } platforms && platforms.SourceSets.Any(set => set.CompileClasspath.Any(IsGone))) kept = kept with { Platforms = null };
                if (snapshot.Retained.Contains(module.Key) && module.SourceSets.Any(set => set.CompileClasspath.Concat(set.RuntimeClasspath).Any(IsGone)))
                    kept = kept with
                    {
                        SourceSets = [.. kept.SourceSets.Select(set => set with
                        {
                            CompileClasspath = [.. set.CompileClasspath.Select(entry => IsGone(entry) ? Unmade(entry) : entry)], RuntimeClasspath = [.. set.RuntimeClasspath.Select(entry => IsGone(entry) ? Unmade(entry) : entry)],
                        })],
                    };
                changed |= !ReferenceEquals(kept, module);
                modules.Add(kept);
            }
            if (changed) snapshot = snapshot with { Modules = modules };
        }
        return snapshot;
        static JvmClasspathEntry Unmade(JvmClasspathEntry entry) => entry with { MadeBy = null, MadeByUnknown = "it is of an earlier import, and the module that made it is not read so now" };
    }

    /// <summary>The modules a person or a saved configuration may mean by a name: every one of that id, else of that id in another case, else
    /// called so. Two of one id are both meant, as nothing here tells which.</summary>
    public IReadOnlyList<JvmModule> Called(string name)
    {
        JvmModule[] exact = [.. Modules.Where(module => string.Equals(module.Id, name, StringComparison.Ordinal))];
        if (exact.Length > 0) return exact;
        JvmModule[] alike = [.. Modules.Where(module => string.Equals(module.Id, name, StringComparison.OrdinalIgnoreCase))];
        return alike.Length > 0 ? alike : [.. Modules.Where(module => string.Equals(module.Name, name, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>What to add to the words that no module has an id: those called by it, whose ids are to choose from; empty for fewer than two.</summary>
    public string Meant(string name) => Called(name) is { Count: > 1 } several ? Several(several) : string.Empty;

    /// <summary>The words for several modules of one name: their ids, each with its folder where two have one.</summary>
    internal static string Several(IReadOnlyList<JvmModule> modules) => $" {modules.Count} modules have that name: {string.Join(", ",
        modules.Select(module => modules.Count(other => other.Id == module.Id) > 1 ? $"{module.Id} ({module.Root})" : module.Id))}.";

    /// <summary>The module of a key; null for one the snapshot has not.</summary>
    public JvmModule? Module(JvmModuleKey key) => Modules.FirstOrDefault(module => module.Key == key);

    /// <summary>The one module of an id; null for none, and where several have it, as nothing tells which is meant.</summary>
    public JvmModule? Only(string id) => Modules.Where(module => string.Equals(module.Id, id, StringComparison.Ordinal)).Take(2).ToArray() is [var one] ? one : null;

    public JvmModule? Module(string id) =>
        Modules.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal)) ??
        (id is "." or ":" ? Modules.FirstOrDefault(module => Passenger.Core.PathNames.Same(module.Root, Root)) : null);
}
