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

    /// <summary>How the build compiles the set's Java; null where it compiles none.</summary>
    public JvmCompilerSettings? Compiler { get; init; }

    /// <summary>The JDK the set's own compile runs on, where the build may give it another than its module's
    /// (Elasticsearch's <c>main22</c>); null for the module's.</summary>
    public JvmToolchain? Jdk { get; init; }

    /// <summary>The set's sources in languages other than Java and Kotlin, whose classes its Java may use.</summary>
    public IReadOnlyList<JvmLanguageSources> Languages { get; init; } = [];

    /// <summary>The folders the build writes sources of the set to, and what writes them; <see cref="GeneratedSources"/> says
    /// which are there.</summary>
    public IReadOnlyList<JvmGenerator> Generators { get; init; } = [];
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
public sealed record JvmBuildInput(string Path, long Modified, long Length);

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

    /// <summary>The module's source sets as the build evaluates them; <see cref="SourceRoots"/> and
    /// <see cref="Classpath"/> are made of its main and test sets.</summary>
    public IReadOnlyList<JvmSourceSet> SourceSets { get; init; } = [];

    /// <summary>Why part of the module could not be evaluated (a dependency that does not resolve, a missing toolchain)
    /// while the rest of it stands; null when it evaluated whole.</summary>
    public string? Problem { get; init; }

    /// <summary>Whether nothing of the module could be evaluated: its build file is wrong, and the others' stand.</summary>
    public bool Failed => Problem is not null && SourceSets.Count == 0;

    /// <summary>What a Maven module depends on of the build's other modules (<see cref="MavenBuildPlan"/>).</summary>
    public IReadOnlyList<JvmSibling> Siblings { get; init; } = [];

    /// <summary>The Maven profiles active for the module.</summary>
    public IReadOnlyList<string> ActiveProfiles { get; init; } = [];

    public JvmSourceSet? SourceSet(string name) =>
        SourceSets.FirstOrDefault(set => string.Equals(set.Name, name, StringComparison.Ordinal));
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
    /// not said to be outside.</summary>
    public bool Has(string path) => Modules.Any(module => module.Failed && Passenger.Core.PathNames.Within(path, module.Root)
        || module.SourceSets.Any(set => set.Roots.Select(root => root.Path).Concat(set.Languages.SelectMany(language => language.Folders))
            .Concat(set.Generators.Select(generator => generator.Path)).Append(set.Compiler?.GeneratedSources).Append(JdtWorkspaceModels.SourceOutput(module, set.Compiler))
            .OfType<string>().Any(folder => Passenger.Core.PathNames.Within(path, Path.GetFullPath(folder)))));

    /// <summary>Whether a module's part is an earlier import's, its build file being wrong now (<see cref="KeepingWhatFailed"/>):
    /// what edits files all over the project waits, as it does for a stale model.</summary>
    public bool IsPartlyOld { get; init; }

    /// <summary>The modules that are an earlier import's, each with the problem that kept this one's from being had.</summary>
    public IReadOnlySet<JvmModuleKey> Retained { get; init; } = System.Collections.Frozen.FrozenSet<JvmModuleKey>.Empty;

    /// <summary>This model with the modules that failed as <paramref name="last"/> had them, their problem said: a build file
    /// half edited does not take its module's code from the editor. So are those that could not be resolved for want of one, and
    /// those below a Maven POM that does not read, which may be what lists them, unless their own file is gone. One missing
    /// otherwise was taken out of the build. However often it fails, what is kept is of the last import that had it.</summary>
    public WorkspaceSnapshot KeepingWhatFailed(WorkspaceSnapshot? last)
    {
        HashSet<JvmModuleKey> failed = [.. Modules.Where(module => module.Failed).Select(module => module.Key)];
        if (last is null || failed.Count == 0 || !Passenger.Core.PathNames.Same(last.Root, Root)) return this;
        Dictionary<JvmModuleKey, JvmModule> before = last.Modules.ToDictionary(module => module.Key);
        HashSet<JvmModuleKey> retained = [];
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
            modules.Add(kept ?? module);
        }
        return this with { IsPartlyOld = true, Modules = [.. modules, .. unlisted], Retained = retained };
    }

    /// <summary>The modules a person or a saved configuration may mean by a name: the one of that id, else every one called so.</summary>
    public IReadOnlyList<JvmModule> Called(string name) =>
        Modules.FirstOrDefault(module => string.Equals(module.Id, name, StringComparison.OrdinalIgnoreCase)) is { } one ? [one]
            : [.. Modules.Where(module => string.Equals(module.Name, name, StringComparison.OrdinalIgnoreCase))];

    /// <summary>What to add to the words that no module has an id: those called by it, whose ids are to choose from; empty for fewer than two.</summary>
    public string Meant(string name) => Called(name) is { Count: > 1 } several
        ? $" {several.Count} modules have that name: {string.Join(", ", several.Select(module => module.Id))}." : string.Empty;

    public JvmModule? Module(string id) =>
        Modules.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal)) ??
        (id is "." or ":" ? Modules.FirstOrDefault(module => Passenger.Core.PathNames.Same(module.Root, Root)) : null);
}
