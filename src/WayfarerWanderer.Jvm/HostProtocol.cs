using System.Text.Json;
using System.Text.Json.Serialization;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// The JVM project host's protocol as the app reads it: one UTF-8 JSON object per line, as Passenger's project host
/// speaks it. The host's Java records (<c>jvm/project-host/host/.../Protocol.java</c>) are the other end; the golden
/// examples under <c>jvm/project-host/protocol</c> are read by the tests of both. Names follow the Build Server
/// Protocol; <see cref="HostModel"/> maps them onto <see cref="WorkspaceSnapshot"/>.
/// </summary>
public static class HostProtocol
{
    public const int Version = 2;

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
    IReadOnlyList<HostBuildTarget> Targets,
    IReadOnlyList<HostBuildInput>? BuildInputs,
    string? OutputRoot);

public sealed record HostBuildInput(string Path, long Modified, long Length);

public sealed record HostBuildTarget(
    string Id,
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

public sealed record HostSourceSet(
    string Id,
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
public sealed record HostSibling(string Module, string Type, string Classifier, string Scope);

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

public sealed record HostDependencyModule(string Path, string? Coordinates, string? ModuleRef);

public sealed record HostMainClass(string ClassName, string? SourcePath, string? Origin, string? SourceSet = null);

/// <summary>The host's model mapped onto the app's snapshot records.</summary>
public static class HostModel
{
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
        JvmToolchain import = result.ImportJvm is { } jvm ? new JvmToolchain(jvm.Home, jvm.Feature, jvm.Vendor) : new JvmToolchain(null, null, null);
        return new WorkspaceSnapshot(
            result.Generation,
            result.Root,
            buildSystem,
            result.BuildFile,
            new JvmToolchain(toolingJvm.Home, toolingJvm.Feature, toolingJvm.Vendor),
            [.. result.Targets.Select(target => ToModule(target, import))])
        {
            OutputRoot = result.OutputRoot,
            BuildInputs = [.. (result.BuildInputs ?? []).Select(input => new JvmBuildInput(input.Path, input.Modified, input.Length))],
        };
    }

    public static JvmModule ToModule(HostBuildTarget target, JvmToolchain import)
    {
        ArgumentNullException.ThrowIfNull(target);
        List<JvmSourceSet> sets = [.. (target.SourceSets ?? []).Select(ToSourceSet)];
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
            SourceSets = sets,
            Problem = target.Problem,
            ActiveProfiles = target.ActiveProfiles ?? [],
            AbsentLibraries = target.AbsentLibraries ?? [],
            Siblings = [.. (target.Siblings ?? []).Select(sibling => new JvmSibling(sibling.Module, sibling.Type, sibling.Classifier, sibling.Scope))],
        };
    }

    private static JvmSourceSet ToSourceSet(HostSourceSet set)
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
            Entries(modules, "compile"),
            Entries(modules, "runtime"))
        {
            Compiler = set.Compiler is { } compiler ? JvmCompilerSettings.From(compiler) : null,
            Jdk = set.Jdk is { } jdk ? Toolchain(jdk) : null,
            Languages = [.. (set.Languages ?? []).Select(language => new JvmLanguageSources(language.Language, language.Folders, language.Task))],
            Generators = [.. (set.Generators ?? []).Select(generator => new JvmGenerator(Path.GetFullPath(generator.Path), generator.Producers))],
        };
    }

    private static IReadOnlyList<JvmClasspathEntry> Entries(IReadOnlyDictionary<string, IReadOnlyList<HostDependencyModule>> modules, string scope) =>
        modules.TryGetValue(scope, out IReadOnlyList<HostDependencyModule>? entries)
            ? [.. entries.Select(entry => new JvmClasspathEntry(entry.Path, entry.Coordinates, entry.ModuleRef))]
            : [];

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
