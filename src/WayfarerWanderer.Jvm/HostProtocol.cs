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
    public const int Version = 6;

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
/// refers to (<see cref="IdeaPlatform"/>). <see cref="AndroidVariant"/> is the variant of its Android modules the workspace asks for,
/// null for none in particular, and <see cref="AndroidVariantProblem"/> why what it asks for is not one (<see cref="ProjectJdk.AndroidVariant"/>):
/// an Android module then has none selected, for that reason.</summary>
public sealed record HostImportParams(
    string Folder,
    long Generation,
    string? Jdk,
    HostRequirement? JdkRequired,
    IReadOnlyList<string> MavenProfiles,
    string? BuildTool,
    IReadOnlyList<HostJdk> Jdks,
    IReadOnlyDictionary<string, string>? PathVariables = null,
    IReadOnlyList<HostLibrary>? GlobalLibraries = null,
    string? AndroidVariant = null,
    string? AndroidVariantProblem = null);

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
    string? OutputRoot,
    string? AndroidVariant = null);

/// <summary>A build of the workspace: what the build tool tells it by (<c>:</c>, <c>:tools</c>), and its folder.</summary>
public sealed record HostBuild(string Path, string Root);

/// <summary>A module that another uses, or one of its source sets: its build and its path there, or why the importer cannot say
/// which it is. <see cref="Compilation"/> is the one of the module's <see cref="HostPlatforms"/> that made what is used, or
/// <see cref="CompilationUnknown"/> why that is not known; both null for any other.</summary>
public sealed record HostReference(string? Build, string? Module, string? SourceSet, string? Unresolved, HostCompilationName? Compilation = null, string? CompilationUnknown = null);

/// <summary>Which of a module's compilations one is (<see cref="JvmCompilationKey"/>).</summary>
public sealed record HostCompilationName(string Name, string Target, string? Variant = null);

/// <summary>What a multiplatform or an Android module is compiled for (<see cref="JvmPlatforms"/>).</summary>
public sealed record HostPlatforms(IReadOnlyList<HostTarget> Targets, IReadOnlyList<HostSourceSet> SourceSets, IReadOnlyList<HostCompilation> Compilations, HostAndroid? Android,
    IReadOnlyList<string> Problems);

/// <summary>A target (<see cref="JvmKotlinTarget"/>).</summary>
public sealed record HostTarget(string Name, string Platform, string? Wasm = null);

/// <summary>What Kotlin has of a source set (<see cref="JvmKotlinSet"/>); <see cref="DependsOn"/> are keys of the same module's.</summary>
public sealed record HostKotlinSet(
    IReadOnlyList<string>? DependsOn,
    IReadOnlyList<HostReference>? Friends,
    IReadOnlyList<HostReference>? Uses,
    IReadOnlyList<HostCompilationName> Owners,
    HostKotlinCompiler? Settings = null,
    string? Unknown = null,
    IReadOnlyList<HostGenerator>? Made = null,
    IReadOnlyDictionary<string, string>? Unread = null);

/// <summary>An Android module's variants and SDK (<see cref="JvmAndroid"/>).</summary>
public sealed record HostAndroid(
    string? PluginVersion,
    IReadOnlyList<string> Variants,
    string? Selected,
    string? SelectedBy,
    string? Asked,
    string? Unselected,
    bool Absent,
    string? Sdk,
    IReadOnlyList<string>? BootClasspath,
    string? Unknown,
    IReadOnlyDictionary<string, string>? Unread = null);

/// <summary>A file an evaluation read, as it was; <see cref="Platforms"/> is of one that only <see cref="HostPlatforms"/> are read by.</summary>
public sealed record HostBuildInput(string Path, long Modified, long Length, bool Platforms = false);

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
    IReadOnlyList<HostSibling>? Siblings = null,
    IReadOnlyList<HostCompilation>? Compilations = null,
    HostPlatforms? Platforms = null);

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
/// what it is called. <see cref="Compile"/> names the compilation of the module that makes its Java's classes, whose settings and
/// JDK are the set's and are sent there alone; <see cref="Compiler"/> and <see cref="Jdk"/> are for a set that has none.</summary>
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
    IReadOnlyList<HostGenerator>? Generators = null,
    string? Compile = null,
    HostKotlinSet? Kotlin = null);

/// <summary>A run of a compiler, by the build tool's own name of it, over the source sets of those keys
/// (<see cref="JvmCompilation"/>).</summary>
public sealed record HostCompilation(
    string Name,
    string Language,
    string Target,
    bool Test,
    IReadOnlyList<string> SourceSets,
    string? Unplaced = null,
    string? Selector = null,
    IReadOnlyList<string>? Outputs = null,
    HostCompiler? Compiler = null,
    HostKotlinCompiler? Kotlin = null,
    string? Unknown = null,
    HostJvmEnvironment? Jdk = null,
    bool Observed = false,
    string? Variant = null);

/// <summary>A folder of sources the build writes, there yet or not, and the Gradle tasks or Maven goals that write them.</summary>
public sealed record HostGenerator(string Path, IReadOnlyList<string> Producers);

/// <summary>What a Maven module depends on of another module of its build: its classes, test jar or another file.</summary>
public sealed record HostSibling(string Module, string Type, string Classifier, string Scope, HostReference? Target);

/// <summary>A set's sources in a JVM language other than Java and Kotlin, and the Gradle task that compiles them.</summary>
public sealed record HostLanguageSources(string Language, IReadOnlyList<string> Folders, string? Task);

/// <summary>How Java is compiled, as the build has it; <see cref="JvmCompilerSettings.From"/> reads it. What the build does not
/// say is null. <see cref="Origin"/> is where what it says is from (<see cref="JvmOptionOrigin"/>, in lower case), except of the
/// fields <see cref="Origins"/> names.</summary>
public sealed record HostCompiler(
    string? Source = null,
    string? Target = null,
    string? Release = null,
    bool? Preview = null,
    bool? Parameters = null,
    string? Encoding = null,
    IReadOnlyList<string>? Includes = null,
    IReadOnlyList<string>? Excludes = null,
    IReadOnlyList<string>? Arguments = null,
    string? Proc = null,
    IReadOnlyList<string>? ProcessorPath = null,
    IReadOnlyList<string>? Processors = null,
    string? Generated = null,
    string? Origin = null,
    IReadOnlyDictionary<string, string>? Origins = null);

/// <summary>How Kotlin is compiled, as the build has it; <see cref="JvmKotlinSettings.From"/> reads it. What the build does not set is
/// null and has no origin; <see cref="Origins"/> says <c>unsupported</c> of what its plugin has no setting for, and <c>unknown</c> of
/// what could not be read, both null too. What it does set has an origin, its own or else <see cref="Origin"/>.</summary>
public sealed record HostKotlinCompiler(
    string? PluginVersion = null,
    string? LanguageVersion = null,
    string? ApiVersion = null,
    string? JvmTarget = null,
    string? ModuleName = null,
    string? JdkHome = null,
    string? JdkRelease = null,
    bool? NoJdk = null,
    bool? NoStdlib = null,
    bool? NoReflect = null,
    bool? JavaParameters = null,
    bool? Progressive = null,
    string? JvmDefault = null,
    bool? AllWarningsAsErrors = null,
    IReadOnlyList<string>? OptIn = null,
    IReadOnlyList<string>? Arguments = null,
    IReadOnlyList<string>? PluginClasspath = null,
    IReadOnlyList<HostPluginOption>? PluginOptions = null,
    IReadOnlyList<HostKotlinFriend>? Friends = null,
    IReadOnlyList<string>? Generated = null,
    IReadOnlyList<string>? JavaOutputs = null,
    string? Origin = null,
    IReadOnlyDictionary<string, string>? Origins = null)
{
    /// <summary>What it has of an option: a word, a flag or a list; null for nothing.</summary>
    internal object? ValueOf(JvmKotlinOption option) => option switch
    {
        JvmKotlinOption.PluginVersion => PluginVersion,
        JvmKotlinOption.LanguageVersion => LanguageVersion,
        JvmKotlinOption.ApiVersion => ApiVersion,
        JvmKotlinOption.JvmTarget => JvmTarget,
        JvmKotlinOption.ModuleName => ModuleName,
        JvmKotlinOption.JdkHome => JdkHome,
        JvmKotlinOption.JdkRelease => JdkRelease,
        JvmKotlinOption.NoJdk => NoJdk,
        JvmKotlinOption.NoStdlib => NoStdlib,
        JvmKotlinOption.NoReflect => NoReflect,
        JvmKotlinOption.JavaParameters => JavaParameters,
        JvmKotlinOption.Progressive => Progressive,
        JvmKotlinOption.JvmDefault => JvmDefault,
        JvmKotlinOption.AllWarningsAsErrors => AllWarningsAsErrors,
        JvmKotlinOption.OptIn => OptIn,
        JvmKotlinOption.Arguments => Arguments,
        JvmKotlinOption.PluginClasspath => PluginClasspath,
        JvmKotlinOption.PluginOptions => PluginOptions,
        JvmKotlinOption.Friends => Friends,
        JvmKotlinOption.Generated => Generated,
        _ => JavaOutputs,
    };

    /// <summary>This one with some of its options not read. Whoever asks says why beside it (<see cref="HostCompilation.Unknown"/>).</summary>
    internal HostKotlinCompiler Without(IReadOnlySet<JvmKotlinOption> unread)
    {
        T? Kept<T>(JvmKotlinOption option, T? value) => unread.Contains(option) ? default : value;
        Dictionary<string, string> origins = new(Origins ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (JvmKotlinOption option in unread) origins[JvmKotlinSettings.Name(option)] = "unknown";
        return this with
        {
            PluginVersion = Kept(JvmKotlinOption.PluginVersion, PluginVersion), LanguageVersion = Kept(JvmKotlinOption.LanguageVersion, LanguageVersion),
            ApiVersion = Kept(JvmKotlinOption.ApiVersion, ApiVersion), JvmTarget = Kept(JvmKotlinOption.JvmTarget, JvmTarget), ModuleName = Kept(JvmKotlinOption.ModuleName, ModuleName),
            JdkHome = Kept(JvmKotlinOption.JdkHome, JdkHome), JdkRelease = Kept(JvmKotlinOption.JdkRelease, JdkRelease), JvmDefault = Kept(JvmKotlinOption.JvmDefault, JvmDefault),
            OptIn = Kept(JvmKotlinOption.OptIn, OptIn), Arguments = Kept(JvmKotlinOption.Arguments, Arguments), PluginClasspath = Kept(JvmKotlinOption.PluginClasspath, PluginClasspath),
            PluginOptions = Kept(JvmKotlinOption.PluginOptions, PluginOptions), Friends = Kept(JvmKotlinOption.Friends, Friends), Generated = Kept(JvmKotlinOption.Generated, Generated),
            JavaOutputs = Kept(JvmKotlinOption.JavaOutputs, JavaOutputs), Origins = origins,
        };
    }

    /// <summary>Without its settings, any of which may be a secret where the build has one in it: which plugin it is by, and how many
    /// arguments and options there are.</summary>
    public override string ToString() => $"{nameof(HostKotlinCompiler)} {{ PluginVersion = {PluginVersion}, Arguments = {Arguments?.Count ?? 0} withheld, PluginOptions = {PluginOptions?.Count ?? 0} withheld }}";
}

/// <summary>A file or folder whose <c>internal</c> declarations a Kotlin compile sees. <see cref="Target"/> is the source set whose
/// classes it is, where the build says which; null where only the file is known.</summary>
public sealed record HostKotlinFriend(string Path, HostReference? Target = null);

/// <summary>An option of a Kotlin compiler plugin, by the plugin's id. Its value may be a secret.</summary>
public sealed record HostPluginOption(string Plugin, string Key, string Value)
{
    /// <summary>Without any of it, as <see cref="JvmKotlinPluginOption"/>.</summary>
    public override string ToString() => $"{nameof(HostPluginOption)} {{ withheld }}";
}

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
    public static WorkspaceSnapshot ToSnapshot(HostWorkspaceResult result, HostJvm toolingJvm) => Converted(result, toolingJvm, CancellationToken.None);

    /// <summary><see cref="ToSnapshot"/>, stopped between two modules where the import is.</summary>
    internal static WorkspaceSnapshot Converted(HostWorkspaceResult result, HostJvm toolingJvm, CancellationToken cancel)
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
            [.. result.Targets.Select(target =>
            {
                cancel.ThrowIfCancellationRequested();
                return ToModule(target, import, known);
            })])
        {
            Builds = known.Builds,
            OutputRoot = result.OutputRoot,
            AndroidVariant = result.AndroidVariant,
            BuildInputs = [.. (result.BuildInputs ?? []).Select(input => new JvmBuildInput(input.Path, input.Modified, input.Length) { IsPlatforms = input.Platforms })],
        };
    }

    /// <summary>What each module of an answer is, and what a reference to one names.</summary>
    private sealed class Identities
    {
        private sealed record Known(JvmModuleKey Key, HostBuildTarget Target, Dictionary<string, JvmSourceSetKey> Sets, Dictionary<string, JvmCompilationKey> Compilations,
            Dictionary<string, JvmSourceSetKey> PlatformSets, HashSet<JvmCompilationKey> PlatformCompilations);

        private readonly Dictionary<string, JvmBuildKey> builds = new(StringComparer.Ordinal);
        private readonly Dictionary<JvmModuleKey, Known> modules = [];
        private readonly string root;

        public Identities(HostWorkspaceResult result, JvmBuildSystem system)
        {
            string root = Said(result.Root, "the workspace's folder");
            this.root = Path.GetFullPath(root);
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
                Dictionary<string, JvmSourceSetKey> platformSets = new(StringComparer.Ordinal);
                HashSet<JvmCompilationKey> platformCompilations = target.Platforms is { } platforms ? Platforms(platforms, id, key, platformSets) : [];
                if (!modules.TryAdd(key, new(key, target, sets, Compilations(target, key, sets), platformSets, platformCompilations)))
                    throw new InvalidDataException($"modules {modules[key].Target.Id} and {id} are both {target.Path} of the build {target.Build}");
            }
            Builds = [.. builds.Select(build => new JvmWorkspaceBuild(build.Value, build.Key))];
        }

        public IReadOnlyList<JvmWorkspaceBuild> Builds { get; }

        /// <summary>What a module's compilations are. Each is one, of a language and target Wayfarer knows, of sets the module has, each
        /// once, or of none with the reason; one whose options are not there says why. A set's own compiles that set's Java.</summary>
        private static Dictionary<string, JvmCompilationKey> Compilations(HostBuildTarget target, JvmModuleKey module, Dictionary<string, JvmSourceSetKey> sets)
        {
            Dictionary<string, JvmCompilationKey> known = new(StringComparer.Ordinal);
            Dictionary<string, HostCompilation> named = new(StringComparer.Ordinal);
            foreach (HostCompilation one in target.Compilations ?? [])
            {
                string name = Said(one?.Name, $"the name of a compilation of module {target.Id}");
                if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException($"a compilation of module {target.Id} has a blank name");
                if (!known.TryAdd(name, new(module, name))) throw new InvalidDataException($"module {target.Id} has two compilations {name}");
                named[name] = one!;
                if (Said(one!.Target, $"the target of compilation {name} of module {target.Id}") != "jvm")
                    throw new InvalidDataException($"compilation {name} of module {target.Id} is for an unknown target {one.Target}");
                if (one.Variant is not null) throw new InvalidDataException($"compilation {name} of module {target.Id} is of the variant {one.Variant}, which only an Android module's is");
                Compilation(one, name, target.Id, sets);
            }
            foreach (HostSourceSet set in target.SourceSets ?? [])
            {
                Arguments(set.Compiler, $"the source set {set.Key} of module {target.Id}");
                if (set.Kotlin is not null) throw new InvalidDataException($"the source set {set.Key} of module {target.Id} is Java's, and has what only a platform's has");
                if (set.Compile is not { } own) continue;
                if (!named.TryGetValue(own, out HostCompilation? compile) || !compile.SourceSets.Contains(set.Key))
                    throw new InvalidDataException($"module {target.Id} has no compilation {own} of the source set {set.Key}");
                if (compile.Language != "java")
                    throw new InvalidDataException($"the source set {set.Key} of module {target.Id} names {own}, which compiles {compile.Language} and not its Java");
            }
            return known;
        }

        /// <summary>What is asked of a compilation wherever it is: a language Wayfarer knows, sets that are there, each once, or none
        /// with the reason, and options that say one thing or why there are none.</summary>
        private static void Compilation(HostCompilation one, string name, string id, Dictionary<string, JvmSourceSetKey> sets)
        {
            if (Said(one.Language, $"the language of compilation {name} of module {id}") is not ("java" or "kotlin"))
                throw new InvalidDataException($"compilation {name} of module {id} is of an unknown language {one.Language}");
            HashSet<string> members = new(StringComparer.Ordinal);
            foreach (string set in Said(one.SourceSets, $"the source sets of compilation {name} of module {id}"))
            {
                if (!sets.ContainsKey(Said(set, $"the key of a source set of compilation {name}")))
                    throw new InvalidDataException($"compilation {name} is of the source set {set}, which module {id} does not have");
                if (!members.Add(set)) throw new InvalidDataException($"compilation {name} of module {id} names the source set {set} twice");
            }
            if (members.Count == 0 && string.IsNullOrWhiteSpace(one.Unplaced))
                throw new InvalidDataException($"compilation {name} of module {id} is of no source set, and does not say why");
            if (one.Language == "kotlin" ? one.Compiler is not null : one.Kotlin is not null)
                throw new InvalidDataException($"compilation {name} of module {id} compiles {one.Language}, and has the options of {(one.Language == "kotlin" ? "Java" : "Kotlin")}");
            if (one.Compiler is null && one.Kotlin is null && string.IsNullOrWhiteSpace(one.Unknown))
                throw new InvalidDataException($"compilation {name} of module {id} has no options, and does not say why");
            Arguments(one.Compiler, $"compilation {name} of module {id}");
            if (one.Kotlin is { } kotlin) Kotlin(kotlin, one.Unknown, $"compilation {name} of module {id}");
        }

        /// <summary>What a module's platforms are: targets of names of their own, sets and compilations of those alone, and an Android
        /// module's of the one variant it says is selected. The same as the host asks of its own (<c>Protocol.Platforms</c>).</summary>
        private static HashSet<JvmCompilationKey> Platforms(HostPlatforms platforms, string id, JvmModuleKey module, Dictionary<string, JvmSourceSetKey> sets)
        {
            void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool holds, string what)
            {
                if (!holds) throw new InvalidDataException($"module {id} {what}");
            }
            void Reasons(IReadOnlyDictionary<string, string>? unread, string of, params (string Name, object? Value)[] may)
            {
                foreach ((string name, string why) in unread ?? System.Collections.Frozen.FrozenDictionary<string, string>.Empty)
                    Require(may.Any(one => one.Name == name && one.Value is null) && !string.IsNullOrWhiteSpace(why), $"does not know something of {of} that is not there to know, or that it has, or for no reason");
            }
            HashSet<string> targets = new(StringComparer.Ordinal);
            Require(Said(platforms.Problems, $"the problems of the platforms of module {id}").All(problem => !string.IsNullOrWhiteSpace(problem)), "has a problem of its platforms that says nothing");
            foreach (HostTarget target in Said(platforms.Targets, $"the targets of module {id}"))
            {
                Require(!string.IsNullOrWhiteSpace(target?.Name) && targets.Add(target.Name), "has a target with no name, or that of another");
                Require(target.Platform is "jvm" or "androidJvm" or "js" or "wasm" or "native", $"has the target {target.Name} for an unknown platform {target.Platform}");
                Require(target.Wasm is null || target is { Platform: "wasm", Wasm: "js" or "wasi" }, $"has the target {target.Name} for an unknown Wasm {target.Wasm}");
            }
            if (platforms.Android is { } android)
            {
                IReadOnlyList<string> variants = Said(android.Variants, $"the variants of module {id}");
                Require(variants.All(name => name is not null) && variants.Distinct(StringComparer.Ordinal).Count() == variants.Count, "has a variant with no name, or that of another");
                Require(android.Selected is null ? android.SelectedBy is null && !string.IsNullOrWhiteSpace(android.Unselected)
                    : android.Unselected is null && variants.Contains(android.Selected) && android.SelectedBy is ("declared" or "effective" or "inferred"),
                    "does not say which of its variants is selected and by what, or why none is");
                Require(android.Asked is null or "request" or "gradleProperty" or "systemProperty" or "environment", $"has a variant that is asked for by an unknown {android.Asked}");
                Require(android.Selected is null || (android.Asked is not null) == (android.SelectedBy == "declared"), "has a variant that is declared by nobody, or asked for and not declared");
                Require(!android.Absent || android.Selected is null && android.Asked is not null, "has no variant of a name that nobody asks for, or one is selected");
                Require(android.BootClasspath is null ? !string.IsNullOrWhiteSpace(android.Unknown) : android.BootClasspath.Count > 0 && android.BootClasspath.All(path => path is not null) && android.Unknown is null,
                    "says of its boot classpath neither what it is nor why it is not known, or both");
                Require(android.Selected is not null || platforms.SourceSets is { Count: 0 } && platforms.Compilations is { Count: 0 }, "has source sets of a variant, and none selected");
                Reasons(android.Unread, "Android's", ("pluginVersion", android.PluginVersion), ("sdk", android.Sdk));
            }
            foreach (HostSourceSet set in Said(platforms.SourceSets, $"the platforms' source sets of module {id}"))
                Require(sets.TryAdd(Said(set?.Key, $"the key of a platform's source set of module {id}"), new(module, set!.Key)), $"has two source sets {set.Key} of its platforms");
            Dictionary<JvmCompilationKey, HostCompilation> known = [];
            foreach (HostCompilation one in Said(platforms.Compilations, $"the platforms' compilations of module {id}"))
            {
                Require(!string.IsNullOrWhiteSpace(one?.Name), "has a compilation of its platforms with no name");
                Require(targets.Contains(Said(one.Target, $"the target of compilation {one.Name} of module {id}")), $"has the compilation {one.Name} for the target {one.Target}, which it has not");
                Require(one.Variant == platforms.Android?.Selected, $"has the compilation {one.Name} of the variant {one.Variant ?? "none"}, which is not the selected one");
                Require(known.TryAdd(Key(module, new(one.Name, one.Target, one.Variant)), one), $"has two compilations {one.Name} for {one.Target}");
                Compilation(one, one.Name, id, sets);
            }
            foreach (HostSourceSet set in platforms.SourceSets)
            {
                string of = $"the source set {set.Key} of its platforms";
                HostKotlinSet kotlin = Said(set.Kotlin, $"what Kotlin has of the source set {set.Key} of the platforms of module {id}");
                Require(set.Compile is null && set.Compiler is null, $"has of {of} what only Java's has");
                foreach (string refined in kotlin.DependsOn ?? [])
                    Require(refined is not null && refined != set.Key && sets.ContainsKey(refined), $"has {of} refine {refined}, which is not there or itself");
                foreach ((string name, object? value) in new (string, object?)[] { ("dependsOn", kotlin.DependsOn), ("friends", kotlin.Friends), ("uses", kotlin.Uses), ("made", kotlin.Made) })
                    Require(value is not null || kotlin.Unread?.ContainsKey(name) == true, $"lacks the {name} of {of}, and does not say why");
                Reasons(kotlin.Unread, of, ("dependsOn", kotlin.DependsOn), ("friends", kotlin.Friends), ("uses", kotlin.Uses), ("made", kotlin.Made), ("sources", null), ("outputs", null), ("generators", null));
                IReadOnlyList<HostCompilationName> owners = Said(kotlin.Owners, $"whose own the source set {set.Key} of the platforms of module {id} is");
                Require(owners.Distinct().Count() == owners.Count, $"has {of} be the own one of a compilation twice");
                foreach (HostCompilationName own in owners)
                    Require(own is not null && known.TryGetValue(Key(module, own), out HostCompilation? compile) && compile.Language == "kotlin" && compile.SourceSets.Contains(set.Key),
                        $"has {of} be the own one of {own?.Name}, which does not compile it");
                Require(kotlin.Settings is not null || owners.Count == 1 || !string.IsNullOrWhiteSpace(kotlin.Unknown), $"does not say how {of} is read, nor why not");
                foreach (HostReference used in (kotlin.Friends ?? []).Concat(kotlin.Uses ?? []))
                    Require(used is not null && (used.Unresolved is null ? used is { Build: not null, Module: not null } : used.Unresolved.Trim().Length > 0), $"has {of} use what it does not say, nor why that is not known");
                if (kotlin.Settings is { } settings) Kotlin(settings, kotlin.Unknown, $"{of} of module {id}");
            }
            return [.. known.Keys];
        }

        private static JvmCompilationKey Key(JvmModuleKey module, HostCompilationName name) => new(module, name.Name, name.Target, name.Variant);

        private static void Arguments(HostCompiler? compiler, string of)
        {
            if (compiler?.Arguments is { } arguments && arguments.Contains(null!)) throw new InvalidDataException($"an argument of the compiler of {of} is null");
            if (compiler?.Includes is { } includes && includes.Contains(null!) || compiler?.Excludes is { } excludes && excludes.Contains(null!))
                throw new InvalidDataException($"a source pattern of the compiler of {of} is null");
        }

        /// <summary>Kotlin's settings say one thing each: a value and where it is from, or none and why there is none, and no more than
        /// the host writes. The same as the host asks of its own (<c>Protocol.KotlinCompiler.check</c>).</summary>
        private static void Kotlin(HostKotlinCompiler kotlin, string? unknown, string of)
        {
            if (kotlin.Origin is not (null or "declared" or "effective" or "inferred")) throw new InvalidDataException($"{of} has its settings from {kotlin.Origin}, which is unknown here");
            Dictionary<string, object?> values = Enum.GetValues<JvmKotlinOption>().ToDictionary(JvmKotlinSettings.Name, kotlin.ValueOf, StringComparer.Ordinal);
            foreach (string name in kotlin.Origins?.Keys ?? [])
                if (!values.ContainsKey(name)) throw new InvalidDataException($"{of} says where {name} is from, which is no option of Kotlin's");
            long length = 0;
            foreach ((string name, object? value) in values)
            {
                string? own = null;
                if (kotlin.Origins?.TryGetValue(name, out own) == true && own is not ("declared" or "effective" or "inferred" or "unsupported" or "unknown"))
                    throw new InvalidDataException($"{of} has its {name} from {own}, which is unknown here");
                if (value is null)
                {
                    if (own is "declared" or "effective" or "inferred") throw new InvalidDataException($"{of} has no {name}, and says it is {own}");
                    if (own is "unknown" && string.IsNullOrWhiteSpace(unknown)) throw new InvalidDataException($"{of} could not have its {name} read, and does not say why");
                    continue;
                }
                if (own is "unsupported" or "unknown") throw new InvalidDataException($"{of} has its {name}, and says it is {own}");
                if ((own ?? kotlin.Origin) is null) throw new InvalidDataException($"{of} has its {name}, and does not say from where");
                InvalidDataException Lacks() => new($"an entry of the {name} of {of} is null");
                int[]? lengths = value switch
                {
                    string text => [text.Length],
                    IReadOnlyList<string> list => [.. list.Select(entry => entry?.Length ?? throw Lacks())],
                    IReadOnlyList<HostKotlinFriend> friends => [.. friends.Select(friend => friend?.Path?.Length ?? throw Lacks())],
                    IReadOnlyList<HostPluginOption> options => [.. options.Select(option => option is { Plugin: { } plugin, Key: { } key, Value: { } told } ? plugin.Length + key.Length + told.Length : throw Lacks())],
                    _ => null,
                };
                if (lengths is null) continue;
                if (value is not string) length += lengths.Sum(entry => (long)entry);
                if (lengths.Length > JvmKotlinSettings.MostEntries || lengths.Any(entry => entry > JvmKotlinSettings.LongestValue) || length > JvmKotlinSettings.LongestLists)
                    throw new InvalidDataException($"the {name} of {of} is longer than the project host writes");
            }
        }

        /// <summary>The sets whose classes a friend is: the one the build names, else those that a compile writes classes of there, and never
        /// by where the folder is nor by what else is written there, as resources are. Where more than one module writes there it is none
        /// known. A path from a folder is from the workspace's, where the build tool that has the compiler read it runs.</summary>
        public IReadOnlyList<JvmSourceSetKey> SetsOf(HostKotlinFriend friend) =>
            SetsOf(friend, ref writers, known => known.Target.Compilations ?? [], known => known.Sets, isPlatforms: false);

        /// <summary><see cref="SetsOf(HostKotlinFriend)"/> of a compilation of a module's platforms, whose friends are such ones too.</summary>
        public IReadOnlyList<JvmSourceSetKey> PlatformSetsOf(HostKotlinFriend friend) =>
            SetsOf(friend, ref platformWriters, known => known.Target.Platforms?.Compilations ?? [], known => known.PlatformSets, isPlatforms: true);

        private IReadOnlyList<JvmSourceSetKey> SetsOf(HostKotlinFriend friend, ref Dictionary<string, List<JvmSourceSetKey>>? writers,
            Func<Known, IReadOnlyList<HostCompilation>> compilations, Func<Known, Dictionary<string, JvmSourceSetKey>> setsOf, bool isPlatforms)
        {
            if (friend.Target is { } target) return (isPlatforms ? PlatformSet(target) : Set(target)).Target is { } named ? [named] : [];
            if (writers is null)
            {
                writers = new(PathNames.Comparer);
                foreach (Known known in modules.Values)
                    foreach (HostCompilation one in compilations(known))
                        foreach (string output in one.Outputs ?? [])
                        {
                            if (Whole(output) is not { } whole) continue;
                            if (!writers.TryGetValue(whole, out List<JvmSourceSetKey>? sets)) writers[whole] = sets = [];
                            sets.AddRange(one.SourceSets.Select(set => setsOf(known)[set]).Where(set => !sets.Contains(set)));
                        }
            }
            return Whole(friend.Path) is { } path && writers.GetValueOrDefault(path) is { } found && found.All(set => set.Module == found[0].Module) ? found : [];

            string? Whole(string path) => path.Length == 0 || path.Contains('\0') ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, root));
        }

        private Dictionary<string, List<JvmSourceSetKey>>? writers, platformWriters;

        /// <summary>The compilation of a module's platforms that made what is used; null for none, and for one the answer has not.</summary>
        public JvmCompilationKey? MadeBy(HostReference? reference) => reference is { Build: { } build, Module: { } path, Compilation: { } name }
            && builds.TryGetValue(build, out JvmBuildKey? key) && modules.TryGetValue(new(key, path), out Known? known) && Key(known.Key, name) is var made
            && known.PlatformCompilations.Contains(made) ? made : null;

        /// <summary>The set that one of a module's platforms uses: another's of its platforms, else one of Java's. Of an Android module
        /// read in another variant than the one that is used it says so, and never gives the one that was read.</summary>
        public (JvmSourceSetKey? Target, string? Unresolved) PlatformSet(HostReference? reference)
        {
            (Known? known, string? why) = Find(reference);
            if (known is null) return (null, why);
            if (reference!.SourceSet is { } name && known.PlatformSets.TryGetValue(name, out JvmSourceSetKey? set)) return (set, null);
            return known.Target.Platforms?.Android is { } android && reference.Compilation?.Variant is { } variant
                ? (null, $"it is the variant {variant} of module {known.Target.Id}, of which {(android.Selected is { } read ? $"{read} is read" : "none is read")}") : Set(reference);
        }

        public (JvmModuleKey Key, Dictionary<string, JvmSourceSetKey> Sets, Dictionary<string, JvmCompilationKey> Compilations) Of(HostBuildTarget target)
        {
            Known known = modules[new(builds[target.Build], target.Path)];
            return (known.Key, known.Sets, known.Compilations);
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
        (JvmModuleKey key, Dictionary<string, JvmSourceSetKey> keys, Dictionary<string, JvmCompilationKey> compilations) = known.Of(target);
        return new JvmModule(
            target.Id,
            target.DisplayName,
            target.BaseDirectory,
            [],
            new JvmClasspath([], [], []),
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
            Compilations = [.. (target.Compilations ?? []).Select(one => ToCompilation(one, compilations[one.Name], keys, known))],
            SourceSets = [.. (target.SourceSets ?? []).Select(set => ToSourceSet(set, keys[set.Key], set.Compile is { } own ? compilations[own] : null, known))],
            Problem = target.Problem is { } problem ? Secrets.WithoutUsers(problem) : null,
            ActiveProfiles = target.ActiveProfiles ?? [],
            AbsentLibraries = target.AbsentLibraries ?? [],
            Siblings = [.. (target.Siblings ?? []).Select(sibling => Sibling(sibling, known))],
            Platforms = target.Platforms is { } platforms ? ToPlatforms(platforms, key, known) : null,
        };
    }

    private static JvmPlatforms ToPlatforms(HostPlatforms platforms, JvmModuleKey module, Identities known)
    {
        Dictionary<string, JvmSourceSetKey> sets = platforms.SourceSets.ToDictionary(set => set.Key, set => new JvmSourceSetKey(module, set.Key), StringComparer.Ordinal);
        static string? Words(string? said) => said is null ? null : Secrets.Redacted(said);
        static IReadOnlyDictionary<string, string> Reasons(IReadOnlyDictionary<string, string>? unread) => (unread ?? System.Collections.Frozen.FrozenDictionary<string, string>.Empty).ToDictionary(one => one.Key, one => Secrets.Redacted(one.Value));
        JvmUsedSet Used(HostReference reference)
        {
            (JvmSourceSetKey? target, string? unresolved) = known.PlatformSet(reference);
            return new(target, Words(unresolved));
        }
        JvmKotlinSet Kotlin(HostKotlinSet said)
        {
            string? unread = null;
            JvmKotlinSettings? settings = said.Settings is { } shared ? JvmKotlinSettings.From(shared, module.Build.Owner.System, known.PlatformSetsOf, out unread) : null;
            return new()
            {
                DependsOn = [.. (said.DependsOn ?? []).Select(name => sets[name])],
                Friends = [.. (said.Friends ?? []).Select(Used)],
                Unread = Reasons(said.Unread),
                Uses = [.. (said.Uses ?? []).Select(Used)],
                Owners = [.. said.Owners.Select(own => new JvmCompilationKey(module, own.Name, own.Target, own.Variant))],
                Settings = settings,
                Unknown = Words(said.Unknown is null ? unread : unread is null ? said.Unknown : $"{said.Unknown}; {unread}"),
                Made = [.. (said.Made ?? []).Select(made => new JvmGenerator(Path.GetFullPath(made.Path), made.Producers))],
            };
        }
        return new(
            [.. platforms.Targets.Select(target => new JvmKotlinTarget(target.Name, target.Platform, target.Wasm))],
            [.. platforms.SourceSets.Select(set => ToSourceSet(set, sets[set.Key], null, known, isPlatforms: true) with { Kotlin = Kotlin(set.Kotlin!) })],
            [.. platforms.Compilations.Select(one => ToCompilation(one, new(module, one.Name, one.Target, one.Variant), sets, known, isPlatforms: true))])
        {
            Problems = [.. platforms.Problems.Select(Secrets.Redacted)],
            Android = platforms.Android is { } android ? new(android.Variants)
            {
                Asked = android.Asked, IsAbsent = android.Absent, Unread = Reasons(android.Unread), PluginVersion = android.PluginVersion, Selected = android.Selected, Unselected = Words(android.Unselected), Sdk = android.Sdk, BootClasspath = android.BootClasspath,
                Unknown = Words(android.Unknown),
                SelectedBy = android.SelectedBy switch { "declared" => JvmOptionOrigin.Declared, "effective" => JvmOptionOrigin.Effective, "inferred" => JvmOptionOrigin.Inferred, _ => null },
            } : null,
        };
    }

    private static JvmCompilation ToCompilation(HostCompilation one, JvmCompilationKey key, Dictionary<string, JvmSourceSetKey> sets, Identities known, bool isPlatforms = false)
    {
        string? unread = null;
        JvmKotlinSettings? kotlin = one.Kotlin is { } said ? JvmKotlinSettings.From(said, key.Module.Build.Owner.System, isPlatforms ? known.PlatformSetsOf : known.SetsOf, out unread) : null;
        string? unknown = one.Unknown is null ? unread : unread is null ? one.Unknown : $"{one.Unknown}; {unread}";
        string? Words(string? why) => why is null ? null : isPlatforms ? Secrets.Redacted(why) : Secrets.WithoutUsers(why);
        return new(key, one.Language, one.Target, one.Test, [.. one.SourceSets.Select(set => sets[set])])
        {
            Selector = one.Selector,
            Outputs = one.Outputs ?? [],
            Options = one.Compiler is { } compiler ? JvmCompilerSettings.From(compiler) : null,
            Kotlin = kotlin,
            Jdk = one.Jdk is { } jdk ? Toolchain(jdk) : null,
            Unknown = Words(unknown),
            Unplaced = Words(one.Unplaced),
            Observed = one.Observed,
        };
    }

    private static JvmSibling Sibling(HostSibling sibling, Identities known)
    {
        (JvmModuleKey? target, string? unresolved) = known.Module(sibling.Target);
        return new(sibling.Module, sibling.Type, sibling.Classifier, sibling.Scope) { Target = target, Unresolved = unresolved };
    }

    private static JvmSourceSet ToSourceSet(HostSourceSet set, JvmSourceSetKey key, JvmCompilationKey? compile, Identities known, bool isPlatforms = false)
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
            Entries(modules, "compile", known, isPlatforms),
            Entries(modules, "runtime", known, isPlatforms))
        {
            Key = key,
            Compile = compile,
            Unresolved = [.. Unresolved(modules, "compile"), .. Unresolved(modules, "runtime")],
            Compiler = set.Compiler is { } compiler ? JvmCompilerSettings.From(compiler) : null,
            Jdk = set.Jdk is { } jdk ? Toolchain(jdk) : null,
            Languages = [.. (set.Languages ?? []).Select(language => new JvmLanguageSources(language.Language, language.Folders, language.Task))],
            Generators = [.. (set.Generators ?? []).Select(generator => new JvmGenerator(Path.GetFullPath(generator.Path), generator.Producers))],
        };
    }

    private static IReadOnlyList<JvmClasspathEntry> Entries(IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules, string scope, Identities known, bool isPlatforms) =>
        modules.TryGetValue(scope, out IReadOnlyList<HostDependencyModule>? entries) ? [.. entries.Where(entry => entry.Path is not null).Select(entry => Entry(entry, known, isPlatforms))] : [];

    /// <summary>What a scope lacks: on no classpath, as a file that stood in for it would be taken for it.</summary>
    private static IEnumerable<JvmUnresolvedEntry> Unresolved(IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules, string scope) =>
        (modules.GetValueOrDefault(scope) ?? []).Where(entry => entry.Path is null).Select(entry => new JvmUnresolvedEntry(scope, entry.Coordinates,
            entry.Target?.Unresolved is { } why ? Secrets.Redacted(why) : throw new InvalidDataException("the answer lacks the path of a classpath entry, and why")));

    private static JvmClasspathEntry Entry(HostDependencyModule entry, Identities known, bool isPlatforms)
    {
        // A library names no module, by an id or otherwise.
        (JvmSourceSetKey? target, string? unresolved) = entry.ModuleRef is null && entry.Target is null ? default : isPlatforms ? known.PlatformSet(entry.Target) : known.Set(entry.Target);
        JvmModuleKey? module = isPlatforms && target is null && entry.Target is not null ? known.Module(entry.Target).Target : null;
        return new(entry.Path!, entry.Coordinates, entry.ModuleRef) { Target = target, Module = module, Unresolved = unresolved, MadeBy = known.MadeBy(entry.Target), MadeByUnknown = entry.Target?.CompilationUnknown is { } why ? Secrets.Redacted(why) : null };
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
}
