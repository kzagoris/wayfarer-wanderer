using System.Text.Json;
using System.Text.Json.Serialization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// The JVM project host's protocol as the app reads it: one UTF-8 JSON object per line, as Passenger's project host
/// speaks it. The host's Java records (<c>jvm/project-host/host/.../Protocol.java</c>) are the other end; the golden
/// examples under <c>jvm/project-host/protocol</c> are read by the tests of both. Names follow the Build Server
/// Protocol; <see cref="HostModel"/> maps them onto <see cref="WorkspaceSnapshot"/>.
/// </summary>
public static class HostProtocol
{
    public const int Version = 3;

    /// <summary>The longest answer the host writes and the app reads, in characters (Protocol.LONGEST_ANSWER, the same number, of
    /// bytes). An import's is by far the longest: 62 million for Elasticsearch's 543 modules, 47 for Spring Boot's 467 and 0.7 for
    /// jadx's 26, as measured by what is cached of them, so twice the largest known, and as much as a host of 512 MB has room for
    /// beside the model it writes.</summary>
    public const int LongestAnswer = 128 * 1024 * 1024;

    public const string Import = "import";
    public const string Cancel = "cancel";
    public const string Ping = "ping";

    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

public sealed record HostRequest(int Id, string Method, object? Params);

public sealed record HostJvm(string Home, string? Version, int? Feature, string? Vendor);

public sealed record HostReady(int Protocol, HostJvm Java, long Pid);

/// <summary>A JDK of the app's <see cref="JdkRegistry"/>, sent with each import so the host chooses among them rather
/// than searching the disk itself.</summary>
public sealed record HostJdk(string Name, string Home, string? Version, int? Feature, string? Vendor);

/// <summary>An import: <see cref="Jdk"/> is the home the workspace's JDK resolved to on this machine, if any, and
/// <see cref="JdkRequired"/> what the workspace asks for (<see cref="ProjectJdk.Requirement"/>), met or not.
/// <see cref="PathVariables"/> and <see cref="GlobalLibraries"/> are the IntelliJ platform settings an IntelliJ project
/// refers to (<see cref="IdeaPlatform"/>).</summary>
public sealed record HostImportParams(
    string Folder,
    long Generation,
    string? Jdk,
    HostRequirement? JdkRequired,
    IReadOnlyList<string> MavenProfiles,
    string? BuildTool,
    IReadOnlyList<HostJdk> Jdks,
    IReadOnlyDictionary<string, string>? PathVariables = null,
    IReadOnlyList<HostLibrary>? GlobalLibraries = null);

/// <summary>A library as IntelliJ keeps one (<see cref="IdeaLibrary"/>), on the wire.</summary>
public sealed record HostLibrary(string Name, IReadOnlyList<string> Classes, string? MavenId, bool? Transitive)
{
    public static HostLibrary From(IdeaLibrary library) => new(library.Name, library.Classes, library.MavenId, library.Transitive);
}

public sealed record HostCancelParams(int Request);

public sealed record HostTargetEvaluated(HostBuildTarget Target);

/// <summary>A partial answer to an import, one of three: a build target evaluated, the step the evaluation is on (with a
/// download's bytes), or a line the build tool printed.</summary>
public sealed record HostImportPartial(HostBuildTarget? Target, HostImportStep? Step, string? Output);

public sealed record HostImportStep(string Text, long? Done, long? Total);

public sealed record HostWorkspaceResult(
    long Generation,
    string Root,
    string BuildSystem,
    string BuildFile,
    HostJvm? ImportJvm,
    IReadOnlyList<HostBuild> Builds,
    IReadOnlyList<HostBuildTarget> Targets,
    IReadOnlyList<HostBuildInput>? BuildInputs,
    string? OutputRoot);

/// <summary>A build of the workspace: what the build tool tells it by (<c>:</c>, <c>:tools</c>), and its folder.</summary>
public sealed record HostBuild(string Path, string Root);

/// <summary>A module that another uses, or one of its source sets: its build and its path there, or why the importer cannot say
/// which it is.</summary>
public sealed record HostReference(string? Build, string? Module, string? SourceSet, string? Unresolved);

public sealed record HostBuildInput(string Path, long Modified, long Length);

/// <summary>A module: <see cref="Path"/> in the build of the path <see cref="Build"/> is which it is, and
/// <see cref="Id"/> and <see cref="DisplayName"/> are what it is called.</summary>
public sealed record HostBuildTarget(
    string Id,
    string Build,
    string Path,
    string DisplayName,
    string BaseDirectory,
    IReadOnlyList<string>? LanguageIds,
    HostJvmEnvironment? JvmBuildTarget,
    HostJvmEnvironment? RunEnvironment,
    IReadOnlyList<HostSourceSet>? SourceSets,
    IReadOnlyList<string>? Tasks,
    IReadOnlyList<HostMainClass>? MainClasses,
    IReadOnlyList<string>? ActiveProfiles,
    IReadOnlyList<string>? AbsentLibraries,
    string? Problem,
    IReadOnlyList<HostSibling>? Siblings = null);

/// <summary>A JDK a module compiles or runs with; <see cref="Required"/> is what it asks for, and a null
/// <see cref="JavaHome"/> with one means no JDK in the table meets it.</summary>
public sealed record HostJvmEnvironment(string? JavaHome, int? JavaVersion, string? Vendor, HostRequirement? Required = null);

/// <summary>What an error is, beside its words, where the window can offer a way out of it: <see cref="MissingJdkKind"/> names
/// the <see cref="Jdk"/> the import waits for.</summary>
public sealed record HostFailure(string Kind, HostRequirement? Jdk)
{
    public const string MissingJdkKind = "missing-jdk";

    public JdkRequirement? MissingJdk => Kind == MissingJdkKind ? Jdk?.ToRequirement() : null;
}

/// <summary>A JDK asked for, as <see cref="JdkRequirement"/> carries it on the wire.</summary>
public sealed record HostRequirement(string? Name, int? Feature, string? Vendor, string? Source)
{
    public static HostRequirement? From(JdkRequirement? requirement) =>
        requirement is null ? null : new(requirement.Name, requirement.Feature, requirement.Vendor, requirement.Source);

    public JdkRequirement ToRequirement() => new(Name, Feature, Vendor, Source);
}

/// <summary>A source set: <see cref="Key"/> is which of its module's it is, and <see cref="Id"/> and <see cref="Name"/> are
/// what it is called.</summary>
public sealed record HostSourceSet(
    string Id,
    string Key,
    string Name,
    bool Test,
    IReadOnlyList<HostSourceItem>? Sources,
    IReadOnlyList<string>? Outputs,
    IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>>? DependencyModules,
    HostCompiler? Compiler = null,
    HostJvmEnvironment? Jdk = null,
    IReadOnlyList<HostLanguageSources>? Languages = null,
    IReadOnlyList<HostGenerator>? Generators = null);

/// <summary>A folder of sources the build writes, there yet or not, and the Gradle tasks or Maven goals that write them.</summary>
public sealed record HostGenerator(string Path, IReadOnlyList<string> Producers);

/// <summary>What a Maven module depends on of another module of its build: its classes, test jar or another file.</summary>
public sealed record HostSibling(string Module, string Type, string Classifier, string Scope, HostReference? Target);

/// <summary>A set's sources in a JVM language other than Java and Kotlin, and the Gradle task that compiles them.</summary>
public sealed record HostLanguageSources(string Language, IReadOnlyList<string> Folders, string? Task);

/// <summary>How a source set's Java is compiled, as the build has it; <see cref="JvmCompilerSettings.From"/> reads it.</summary>
public sealed record HostCompiler(
    string? Source = null,
    string? Target = null,
    string? Release = null,
    bool Preview = false,
    bool Parameters = false,
    string? Encoding = null,
    IReadOnlyList<string>? Includes = null,
    IReadOnlyList<string>? Excludes = null,
    IReadOnlyList<string>? Arguments = null,
    string? Proc = null,
    IReadOnlyList<string>? ProcessorPath = null,
    IReadOnlyList<string>? Processors = null,
    string? Generated = null);

public sealed record HostSourceItem(string Uri, string Kind, bool Generated);

/// <summary>A classpath entry; one known to be used and not which file it is has no <see cref="Path"/>, and says why.</summary>
public sealed record HostDependencyModule(string? Path, string? Coordinates, string? ModuleRef, HostReference? Target);

public sealed record HostMainClass(string ClassName, string? SourcePath, string? Origin, string? SourceSet = null);

/// <summary>The host's model mapped onto the app's snapshot records.</summary>
public static class HostModel
{
    /// <summary>The model an import's answer says, each module and source set by a key of its own and what uses another by that
    /// one's. An answer that lacks what tells one from another, or gives two modules one identity, is no model
    /// (<see cref="InvalidDataException"/>). What a set uses and the model has not is kept with why it is not known
    /// (<see cref="JvmClasspathEntry.Unresolved"/>): the build may have it all the same, and the rest stands.</summary>
    public static WorkspaceSnapshot ToSnapshot(HostWorkspaceResult result, HostJvm toolingJvm)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(toolingJvm);
        JvmBuildSystem buildSystem = result.BuildSystem switch
        {
            "maven" => JvmBuildSystem.Maven,
            "gradle" => JvmBuildSystem.Gradle,
            "idea" => JvmBuildSystem.Idea,
            _ => throw new InvalidDataException($"the project host named an unknown build system '{result.BuildSystem}'"),
        };
        Identities known = new(result, buildSystem);
        JvmToolchain import = result.ImportJvm is { } jvm ? new JvmToolchain(jvm.Home, jvm.Feature, jvm.Vendor) : new JvmToolchain(null, null, null);
        return new WorkspaceSnapshot(
            result.Generation,
            result.Root,
            buildSystem,
            result.BuildFile,
            new JvmToolchain(toolingJvm.Home, toolingJvm.Feature, toolingJvm.Vendor),
            [.. result.Targets.Select(target => ToModule(target, import, known))])
        {
            Builds = known.Builds,
            OutputRoot = result.OutputRoot,
            BuildInputs = [.. (result.BuildInputs ?? []).Select(input => new JvmBuildInput(input.Path, input.Modified, input.Length))],
        };
    }

    /// <summary>What each module of an answer is, and what a reference to one names.</summary>
    private sealed class Identities
    {
        private sealed record Known(JvmModuleKey Key, HostBuildTarget Target, Dictionary<string, JvmSourceSetKey> Sets);

        private readonly Dictionary<string, JvmBuildKey> builds = new(StringComparer.Ordinal);
        private readonly Dictionary<JvmModuleKey, Known> modules = [];

        public Identities(HostWorkspaceResult result, JvmBuildSystem system)
        {
            string root = Said(result.Root, "the workspace's folder");
            JvmOwnerKey owner = new(system, Folder(root), PathNames.Slashed(Path.GetRelativePath(root, Said(result.BuildFile, "the workspace's build file"))));
            foreach (HostBuild build in Said(result.Builds, "its builds"))
            {
                JvmBuildKey key = new(owner, Folder(Said(build?.Root, "a build's folder")));
                if (!builds.TryAdd(Said(build!.Path, "a build's path"), key) && builds[build.Path] != key)
                    throw new InvalidDataException($"two builds are {build.Path}: {builds[build.Path].Root} and {key.Root}");
            }
            foreach (HostBuildTarget target in Said(result.Targets, "its modules"))
            {
                string id = Said(target?.Id, "a module's id");
                JvmModuleKey key = new(builds.GetValueOrDefault(Said(target!.Build, $"the build of module {id}"))
                    ?? throw new InvalidDataException($"module {id} is of the build {target.Build}, which it does not list"), Said(target.Path, $"the path of module {id}"));
                Dictionary<string, JvmSourceSetKey> sets = new(StringComparer.Ordinal);
                foreach (HostSourceSet set in target.SourceSets ?? [])
                    if (!sets.TryAdd(Said(set?.Key, $"the key of a source set of module {id}"), new(key, set!.Key)))
                        throw new InvalidDataException($"module {id} has two source sets {set.Key}");
                if (!modules.TryAdd(key, new(key, target, sets)))
                    throw new InvalidDataException($"modules {modules[key].Target.Id} and {id} are both {target.Path} of the build {target.Build}");
            }
            Builds = [.. builds.Select(build => new JvmWorkspaceBuild(build.Value, build.Key))];
        }

        public IReadOnlyList<JvmWorkspaceBuild> Builds { get; }

        public (JvmModuleKey Key, Dictionary<string, JvmSourceSetKey> Sets) Of(HostBuildTarget target)
        {
            Known known = modules[new(builds[target.Build], target.Path)];
            return (known.Key, known.Sets);
        }

        public (JvmModuleKey? Target, string? Unresolved) Module(HostReference? reference)
        {
            (Known? known, string? why) = Find(reference);
            return (known?.Key, why);
        }

        public (JvmSourceSetKey? Target, string? Unresolved) Set(HostReference? reference)
        {
            (Known? known, string? why) = Find(reference);
            if (known is null) return (null, why);
            if (reference!.SourceSet is { } name && known.Sets.GetValueOrDefault(name) is { } set) return (set, null);
            return (null, known.Target.Problem is not null && known.Sets.Count == 0 ? $"module {known.Target.Id} could not be read"
                : $"module {known.Target.Id} has no source set {reference!.SourceSet}");
        }

        private (Known? Known, string? Unresolved) Find(HostReference? reference)
        {
            if (reference is not { Unresolved: null, Build: { } build, Module: { } path }) return (null, reference?.Unresolved ?? "the import does not say which module it is");
            if (!builds.TryGetValue(build, out JvmBuildKey? key)) return (null, $"the build {build} is not imported");
            return modules.TryGetValue(new(key, path), out Known? known) ? (known, null) : (null, $"the build {build} has no module {path}");
        }

        private static string Folder(string path) => Path.TrimEndingDirectorySeparator(PathNames.Canonical(path));

        private static T Said<T>(T? value, string what) where T : class => value ?? throw new InvalidDataException($"the answer lacks {what}");
    }

    private static JvmModule ToModule(HostBuildTarget target, JvmToolchain import, Identities known)
    {
        (JvmModuleKey key, Dictionary<string, JvmSourceSetKey> keys) = known.Of(target);
        List<JvmSourceSet> sets = [.. (target.SourceSets ?? []).Select(set => ToSourceSet(set, keys[set.Key], known))];
        JvmSourceSet? main = sets.FirstOrDefault(set => set.Name == "main");
        JvmSourceSet? test = sets.FirstOrDefault(set => set.Name == "test") ?? sets.FirstOrDefault(set => set.IsTest);
        List<JvmSourceRoot> roots = [.. sets.SelectMany(set => set.Roots)];
        JvmClasspath classpath = new(
            Paths(main?.CompileClasspath),
            Paths(test?.RuntimeClasspath),
            Paths(main?.RuntimeClasspath));
        return new JvmModule(
            target.Id,
            target.DisplayName,
            target.BaseDirectory,
            roots,
            classpath,
            import,
            Toolchain(target.JvmBuildTarget),
            Toolchain(target.RunEnvironment ?? target.JvmBuildTarget),
            target.Tasks ?? [],
            [.. (target.MainClasses ?? []).Select(main => new JvmMainClass(main.ClassName, main.SourcePath ?? string.Empty)
            {
                Configured = main.Origin == "configured",
                SourceSet = string.IsNullOrEmpty(main.SourceSet) ? "main" : main.SourceSet,
            })])
        {
            Key = key,
            SourceSets = sets,
            Problem = target.Problem is { } problem ? Secrets.WithoutUsers(problem) : null,
            ActiveProfiles = target.ActiveProfiles ?? [],
            AbsentLibraries = target.AbsentLibraries ?? [],
            Siblings = [.. (target.Siblings ?? []).Select(sibling => Sibling(sibling, known))],
        };
    }

    private static JvmSibling Sibling(HostSibling sibling, Identities known)
    {
        (JvmModuleKey? target, string? unresolved) = known.Module(sibling.Target);
        return new(sibling.Module, sibling.Type, sibling.Classifier, sibling.Scope) { Target = target, Unresolved = unresolved };
    }

    private static JvmSourceSet ToSourceSet(HostSourceSet set, JvmSourceSetKey key, Identities known)
    {
        bool test = set.Test;
        IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules =
            set.DependencyModules ?? new Dictionary<string, IReadOnlyList<HostDependencyModule>>();
        return new JvmSourceSet(
            set.Id,
            set.Name,
            test,
            [.. (set.Sources ?? []).Select(source => new JvmSourceRoot(source.Uri, Kind(source, test)))],
            set.Outputs ?? [],
            Entries(modules, "compile", known),
            Entries(modules, "runtime", known))
        {
            Key = key,
            Unresolved = [.. Unresolved(modules, "compile"), .. Unresolved(modules, "runtime")],
            Compiler = set.Compiler is { } compiler ? JvmCompilerSettings.From(compiler) : null,
            Jdk = set.Jdk is { } jdk ? Toolchain(jdk) : null,
            Languages = [.. (set.Languages ?? []).Select(language => new JvmLanguageSources(language.Language, language.Folders, language.Task))],
            Generators = [.. (set.Generators ?? []).Select(generator => new JvmGenerator(Path.GetFullPath(generator.Path), generator.Producers))],
        };
    }

    private static IReadOnlyList<JvmClasspathEntry> Entries(IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules, string scope, Identities known) =>
        modules.TryGetValue(scope, out IReadOnlyList<HostDependencyModule>? entries) ? [.. entries.Where(entry => entry.Path is not null).Select(entry => Entry(entry, known))] : [];

    /// <summary>What a scope lacks: on no classpath, as a file that stood in for it would be taken for it.</summary>
    private static IEnumerable<JvmUnresolvedEntry> Unresolved(IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules, string scope) =>
        (modules.GetValueOrDefault(scope) ?? []).Where(entry => entry.Path is null).Select(entry => new JvmUnresolvedEntry(scope, entry.Coordinates,
            entry.Target?.Unresolved ?? throw new InvalidDataException("the answer lacks the path of a classpath entry, and why")));

    private static JvmClasspathEntry Entry(HostDependencyModule entry, Identities known)
    {
        // A library names no module, by an id or otherwise.
        (JvmSourceSetKey? target, string? unresolved) = entry.ModuleRef is null && entry.Target is null ? default : known.Set(entry.Target);
        return new(entry.Path!, entry.Coordinates, entry.ModuleRef) { Target = target, Unresolved = unresolved };
    }

    private static JvmSourceKind Kind(HostSourceItem source, bool test) =>
        source.Generated ? JvmSourceKind.Generated
        : (source.Kind, test) switch
        {
            ("kotlin", false) => JvmSourceKind.MainKotlin,
            ("kotlin", true) => JvmSourceKind.TestKotlin,
            ("resources", false) => JvmSourceKind.MainResources,
            ("resources", true) => JvmSourceKind.TestResources,
            (_, true) => JvmSourceKind.TestJava,
            _ => JvmSourceKind.MainJava,
        };

    private static JvmToolchain Toolchain(HostJvmEnvironment? environment) =>
        environment is null
            ? new JvmToolchain(null, null, null)
            : new JvmToolchain(environment.JavaHome, environment.JavaVersion, environment.Vendor) { Requirement = environment.Required?.ToRequirement() };

    private static IReadOnlyList<string> Paths(IReadOnlyList<JvmClasspathEntry>? entries) =>
        entries is null ? [] : [.. entries.Select(entry => entry.Path)];
}
