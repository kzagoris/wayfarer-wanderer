using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public sealed record JvmLaunchConfiguration
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Name { get; init; } = string.Empty;

    public string Module { get; init; } = string.Empty;

    public string MainClass { get; init; } = string.Empty;

    /// <summary>The source set the main class is run of, by the build tool's name of it, where several of the module's have the class;
    /// empty, as in every configuration older than this, for the one that declares it.</summary>
    [JsonIgnore]
    public string SourceSet { get; init; } = string.Empty;

    /// <summary><see cref="SourceSet"/> as it is kept: not at all where it is empty, so an older configuration is saved as it was.</summary>
    [JsonInclude]
    [JsonPropertyName("sourceSet")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private string? KeptSourceSet
    {
        get => SourceSet.Length > 0 ? SourceSet : null;
        init => SourceSet = value ?? string.Empty;
    }

    /// <summary>The build the module is of, where that was stated: one of several in the opened folder. Null in every configuration made or kept while
    /// no build is linked, and in older ones. One read from a file has no entry file (<see cref="LaunchConfigurationStore"/>).</summary>
    [JsonIgnore]
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>Why the owner that the file names is none, so that nothing is run; null where it names one, or says nothing of any.</summary>
    [JsonIgnore]
    public string? OwnerProblem { get; init; }

    /// <summary>What the file has of an owner: <see cref="Owner"/> as it is written, or as it was read what names none.</summary>
    [JsonInclude]
    [JsonPropertyName("owner")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonElement? KeptOwner { get; init; }

    /// <summary>Whether it was read from where configurations are kept, and not made for a run just now.</summary>
    [JsonIgnore]
    public bool IsSaved { get; init; }

    /// <summary>What its file held as it was read, by which a save tells what was changed here from what another window saved since.</summary>
    [JsonIgnore]
    internal LaunchAsRead AsRead { get; init; }

    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>The JDK this configuration runs on, by its name in the JDK table, never a path, so a shared
    /// configuration travels as <c>project.json</c> does; empty for the module's runtime JDK. A name the table lacks is
    /// met by a JDK of the release the name carries (<see cref="JdkEnvironment.ResolveLaunchHome"/>).</summary>
    public string Jdk { get; init; } = string.Empty;

    /// <summary>A JDK home an older configuration recorded; read for that configuration only. New ones name a
    /// <see cref="Jdk"/>.</summary>
    public string JavaHome { get; init; } = string.Empty;

    public string Profile { get; init; } = string.Empty;

    /// <summary>Options for the JVM itself, ahead of the main class (IntelliJ's VM options:
    /// <c>--enable-native-access=ALL-UNNAMED</c>, <c>-Xmx512m</c>, <c>-Dkey=value</c>). A configuration with any is launched
    /// directly, as one naming a <see cref="Jdk"/> is, so a build tool's run task never drops them.</summary>
    public IReadOnlyList<string> VmOptions { get; init; } = [];

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public string BuildTask { get; init; } = string.Empty;

    public IReadOnlyList<string> BuildArguments { get; init; } = [];

    /// <summary>A file that <see cref="WrapperJvmLaunchAdapter.GradleRunTask"/> makes as its program starts, with everything it needs compiled by then:
    /// the build tool's process says nothing of it. Null, as in every configuration kept, for none.</summary>
    [JsonIgnore]
    public string? StartedFile { get; init; }

    /// <summary>What a later Wayfarer keeps with it, written back as it was read.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }
}

/// <summary>A launch file's text as it was read. It is no part of what a configuration is, so any two are equal.</summary>
internal readonly struct LaunchAsRead(string? text) : IEquatable<LaunchAsRead>
{
    public string? Text { get; } = text;

    public bool Equals(LaunchAsRead other) => true;

    public override bool Equals(object? obj) => obj is LaunchAsRead;

    public override int GetHashCode() => 0;
}

public interface IJvmLaunchAdapter
{
    ProcessStartInfo Command(JvmTarget target, JvmLaunchConfiguration configuration);

    /// <summary>What the launch starts, once what it needs is compiled with <paramref name="build"/>: the program's command, or the
    /// failed build's result. The default is the command alone; <see cref="WrapperJvmLaunchAdapter"/> compiles first where it launches
    /// directly. Who starts the program asks once more whether it may (<see cref="JvmLaunch.Ready"/>).</summary>
    Task<JvmPreparedLaunch> PrepareAsync(JvmBuild build, JvmTarget target, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken);
}

public sealed class DirectJvmLaunchAdapter : IJvmLaunchAdapter
{
    /// <summary>The JDK environment a named JDK resolves through; the app's by default, a test's own when set.</summary>
    public JdkEnvironment Jdks { get; init; } = JdkEnvironment.Current;

    public ProcessStartInfo Command(JvmTarget target, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmModule module = target.Of;
        // A configuration that names the set was begun from the class's file there, which the import need not have listed.
        if (configuration.SourceSet.Length == 0 && !module.MainClasses.Any(main => main.ClassName == configuration.MainClass))
        {
            throw new InvalidDataException($"The main class '{configuration.MainClass}' is not in module '{module.Name}'.");
        }

        string javaHome = configuration.Jdk.Length > 0
            ? Jdks.ResolveLaunchHome(module, configuration)
            : string.IsNullOrWhiteSpace(configuration.JavaHome) ? target.RuntimeJdk ?? string.Empty : configuration.JavaHome;
        if (javaHome.Length == 0)
        {
            throw new InvalidDataException("The launch configuration has no project JDK.");
        }
        string java = Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        IReadOnlyList<string> classpath = LaunchClasspath(target);
        if (classpath.Count == 0)
        {
            throw new InvalidDataException($"Module '{module.Name}' has no resolved runtime or compile classpath.");
        }
        List<string> arguments = [.. configuration.VmOptions];
        if (configuration.Profile.Length > 0)
        {
            arguments.Add("-Dspring.profiles.active=" + configuration.Profile);
        }
        // JavaFX's jars go on the module path, so an Application subclass launched as the main class finds its runtime:
        // the java launcher refuses one otherwise ("JavaFX runtime components are missing"). VM options that set a
        // module path are the person's own, and left as they are; modules they add are added beside JavaFX's.
        if (!NamesModulePath(configuration.VmOptions) && JavaFxModules.Split(classpath) is { Modules.Count: > 0 } javaFx)
        {
            arguments.AddRange([
                "--module-path", string.Join(Path.PathSeparator, javaFx.Modules.Select(m => m.Jar)),
                "--add-modules", string.Join(',', javaFx.Modules.Select(m => m.Name))]);
            classpath = javaFx.Classpath;
        }
        arguments.Add("-cp");
        arguments.Add(string.Join(Path.PathSeparator, classpath));
        arguments.Add(configuration.MainClass);
        arguments.AddRange(configuration.Arguments);
        return ChildProcesses.Command(java, arguments, target.WorkingDirectory, configuration.Environment);
    }

    public Task<JvmPreparedLaunch> PrepareAsync(JvmBuild build, JvmTarget target, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.FromResult(new JvmPreparedLaunch(Command(target, configuration), null));
    }

    /// <summary>Compiles the main class's source set with the project's build (its classes and those it depends on), then
    /// launches the main class directly on the runtime classpath and JDK the snapshot holds. With <paramref name="asBuilt"/> nothing is
    /// compiled: the classes are those a program that runs already was started on, which are not changed under it.</summary>
    public static async Task<ProcessStartInfo> ResolvedCommandAsync(
        JvmTarget target,
        JvmLaunchConfiguration configuration,
        CancellationToken cancellationToken = default,
        JvmBuild? build = null,
        Action<ProcessOutput>? output = null,
        Func<WorkspaceSnapshot?>? now = null,
        bool asBuilt = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        WorkspaceTrust.Check(target.Snapshot.Root);
        if (!asBuilt)
        {
            ProcessResult compiled = await (build ?? new JvmBuild()).RunAsync(
                target.Snapshot, JvmBuildRequest.Of(target), output, cancellationToken, now).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, compiled.Output.TakeLast(16).Select(line => line.Line)));
            }
        }
        CheckRuntimeClasspath(target);
        // What it was compiled for may be gone by now: the command is not even made then.
        JvmLaunch.Ready(target, configuration, direct: true, now, cancellationToken)();
        return new DirectJvmLaunchAdapter().Command(target, configuration);
    }

    /// <summary>What a target's program is launched on (<see cref="JvmTarget.Classpath"/>), with its set's outputs on disk that lacks at its end;
    /// empty when the build resolved none.</summary>
    public static IReadOnlyList<string> LaunchClasspath(JvmTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Classpath.Count == 0 ? [] : WithOutputs(target.Outputs, target.Classpath);
    }

    /// <summary>Throws when the snapshot holds no runtime classpath of files for the target.</summary>
    internal static void CheckRuntimeClasspath(JvmTarget target)
    {
        if (target.Runtime.Count == 0 || target.Runtime.Any(path => !Path.IsPathFullyQualified(path)))
        {
            throw new InvalidDataException($"Module '{target.Of.Name}' has no runtime classpath in snapshot {target.Snapshot.Generation}.");
        }
    }

    /// <summary>A classpath with the outputs on disk that it lacks (a set's classes and its resources, an FXML view among them) added at
    /// its end.</summary>
    internal static IReadOnlyList<string> WithOutputs(IReadOnlyList<string> outputs, IReadOnlyList<string> classpath)
    {
        string[] missing = [.. outputs
            .Where(output => Path.IsPathFullyQualified(output) && Directory.Exists(output))
            .Where(output => !classpath.Any(entry => PathNames.Same(entry, output)))];
        return missing.Length == 0 ? classpath : [.. classpath, .. missing];
    }

    /// <summary>Whether VM options set the module path themselves.</summary>
    private static bool NamesModulePath(IReadOnlyList<string> options) =>
        options.Any(option => option is "-p" or "--module-path" || option.StartsWith("--module-path=", StringComparison.Ordinal));
}

/// <summary>The JavaFX modules on a classpath: each OpenJFX jar (<c>javafx-base</c>, <c>-graphics</c>, <c>-controls</c>,
/// <c>-fxml</c>, <c>-media</c>, <c>-swing</c>, <c>-web</c>) that is a module (holds <c>module-info.class</c>: the jars made
/// for a platform) by its module name, and the classpath without those jars and their empty companions (Maven's jars
/// without a platform, which only name the platform's). Any other jar, whatever its name, stays on the classpath.</summary>
public sealed record JavaFxModules(IReadOnlyList<(string Name, string Jar)> Modules, IReadOnlyList<string> Classpath)
{
    private static readonly string[] OpenJfx = ["base", "graphics", "controls", "fxml", "media", "swing", "web"];

    public static JavaFxModules Split(IReadOnlyList<string> classpath)
    {
        List<(string Name, string Jar)> modules = [];
        List<string> rest = [];
        foreach (string entry in classpath)
        {
            string file = Path.GetFileName(entry);
            string[] parts = file.Split('-', 3);
            if (parts.Length < 3 || parts[0] != "javafx" || !OpenJfx.Contains(parts[1], StringComparer.Ordinal) ||
                !char.IsAsciiDigit(parts[2].FirstOrDefault()) || !file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                rest.Add(entry);
                continue;
            }
            string name = "javafx." + parts[1];
            bool? module = IsModule(entry);
            if (module is null)
            {
                rest.Add(entry);
            }
            else if (module.Value && !modules.Any(m => m.Name == name))
            {
                modules.Add((name, entry));
            }
        }
        return modules.Count == 0 ? new JavaFxModules([], classpath) : new JavaFxModules(modules, rest);
    }

    /// <summary>Whether a jar holds <c>module-info.class</c>; null for one that cannot be read, which is left on the
    /// classpath as it was.</summary>
    private static bool? IsModule(string jar)
    {
        try
        {
            using ZipEntries archive = ZipEntries.Open(jar);
            return archive.Entries.Any(e => e.Path == "module-info.class" ||
                (e.Path.StartsWith("META-INF/versions/", StringComparison.Ordinal) && e.Path.EndsWith("/module-info.class", StringComparison.Ordinal)));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}

public sealed class WrapperJvmLaunchAdapter : IJvmLaunchAdapter
{
    /// <summary>The task an implicit Gradle run starts: <c>wayfarerRun</c>, which <c>Gradle/run.gradle</c> adds to the one
    /// project, a <c>JavaExec</c> of the chosen main class on its source set's runtime classpath (IntelliJ IDEA's "Build
    /// and run using: Gradle"). The project's own <c>run</c> or <c>bootRun</c> is never guessed at: Gradle's task-name
    /// abbreviation can pick another task (Compose Hot Reload's <c>runHot</c>), a configured <c>run</c> starts its own
    /// main class, and <c>bootRun</c> starts the Boot application whichever main was chosen.</summary>
    public const string GradleRunTask = "wayfarerRun";

    /// <summary>The JDK environment a direct launch's named JDK resolves through; the app's by default.</summary>
    public JdkEnvironment Jdks { get; init; } = JdkEnvironment.Current;

    private static readonly JsonSerializerOptions RunJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Whether a run configuration is compiled with its source set's classes task and started directly on <c>java</c>
    /// instead of through the build tool:
    /// <list type="bullet">
    /// <item>One that names its JDK, which the build tool's own run would replace with the build's toolchain.</item>
    /// <item>One with an explicit build task and VM options, which that task would drop.</item>
    /// <item>A Maven module without an explicit goal. Maven has no goal that runs a chosen class on the module's own
    /// JDK: <c>exec:java</c> runs in Maven's JVM, <c>spring-boot:run</c> needs the plugin and starts the Boot class
    /// whichever main was chosen, and with <c>-pl module -am</c> a CLI goal also runs on the reactor's other projects.</item>
    /// <item>A Gradle module without an explicit task whose launch classpath carries JavaFX's modules, which the direct
    /// launch puts on the module path. Any other runs through <see cref="GradleRunTask"/>.</item>
    /// </list>
    /// </summary>
    public static bool LaunchesDirectly(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        return JvmTarget.ForLaunch(snapshot, configuration).Target is { } target && LaunchesDirectly(target, configuration);
    }

    /// <summary>As <see cref="LaunchesDirectly(WorkspaceSnapshot, JvmLaunchConfiguration)"/>, of what the configuration was resolved to.</summary>
    public static bool LaunchesDirectly(JvmTarget target, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.Jdk.Length > 0)
        {
            return true;
        }
        if (configuration.BuildTask.Length > 0)
        {
            return configuration.VmOptions.Count > 0;
        }
        return target.Snapshot.BuildSystem switch
        {
            JvmBuildSystem.Maven => true,
            JvmBuildSystem.Gradle => JavaFxModules.Split(DirectJvmLaunchAdapter.LaunchClasspath(target)).Modules.Count > 0,
            _ => false,
        };
    }

    public ProcessStartInfo Command(JvmTarget target, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        WorkspaceSnapshot snapshot = target.Snapshot;
        JvmModule module = target.Of;
        if (configuration.BuildTask.Length == 0)
        {
            return snapshot.BuildSystem == JvmBuildSystem.Gradle
                ? GradleRun(target, configuration)
                : throw new InvalidOperationException(
                    $"Module '{module.Name}' has no {snapshot.BuildSystem} goal that runs '{configuration.MainClass}'; prepare it with JvmLaunch to compile and run it directly.");
        }
        string task = configuration.BuildTask;
        List<string> arguments = [.. configuration.Arguments];
        if (snapshot.BuildSystem == JvmBuildSystem.Maven)
        {
            if (task == "exec:java")
            {
                arguments.Insert(0, "-Dexec.mainClass=" + configuration.MainClass);
                if (configuration.Arguments.Count > 0)
                {
                    arguments.RemoveAll(argument => configuration.Arguments.Contains(argument, StringComparer.Ordinal));
                    arguments.Add("-Dexec.args=" + string.Join(" ", configuration.Arguments.Select(QuoteArgument)));
                }
            }
            else if (task == "javafx:run")
            {
                // The javafx-maven-plugin takes the program's arguments as one property, never as Maven goals.
                arguments = configuration.Arguments.Count > 0
                    ? ["-Djavafx.args=" + string.Join(" ", configuration.Arguments.Select(QuoteArgument))]
                    : [];
            }
            else if (task == "spring-boot:run")
            {
                arguments = configuration.Arguments.Count > 0
                    ? ["-Dspring-boot.run.arguments=" + string.Join(" ", configuration.Arguments.Select(QuoteArgument))]
                    : [];
                if (configuration.Profile.Length > 0)
                {
                    arguments.Add("-Dspring-boot.run.profiles=" + configuration.Profile);
                }
            }
            arguments.InsertRange(0, configuration.BuildArguments);
            if (task == "exec:java")
            {
                // exec:java runs validate, not compile; without the classes first, Maven would run stale classes in target/classes.
                arguments.Insert(0, "exec:java");
                task = MavenJvmBuildAdapter.Classes;
            }
        }
        else
        {
            if (configuration.Profile.Length > 0)
            {
                arguments.Add("--spring.profiles.active=" + configuration.Profile);
            }
            if (arguments.Count > 0)
            {
                arguments = ["--args=" + string.Join(" ", arguments.Select(QuoteArgument))];
            }
            arguments.InsertRange(0, configuration.BuildArguments);
        }
        // A Gradle root project's task is qualified (:bootRun), so a multi-project build never runs its subprojects' too.
        JvmBuildRequest request = JvmBuildRequest.Of(target, task, arguments);
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle && PathNames.Same(module.Root, snapshot.Root)) request = request with { Module = "." };
        ProcessStartInfo start = snapshot.BuildSystem == JvmBuildSystem.Maven
            ? new MavenJvmBuildAdapter().Command(snapshot, request)
            : new GradleJvmBuildAdapter().Command(request);
        foreach (KeyValuePair<string, string> variable in configuration.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        ProjectJdk.Apply(start, configuration.JavaHome.Length > 0 ? configuration.JavaHome : target.WrapperJdk);
        return start;
    }

    /// <summary>The launch once its build prepared it: a direct launch compiles the main class's source set first (see
    /// <see cref="LaunchesDirectly"/>), and anything else starts its command as it is.</summary>
    public async Task<JvmPreparedLaunch> PrepareAsync(JvmBuild build, JvmTarget target, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(target);
        if (!LaunchesDirectly(target, configuration))
        {
            return new JvmPreparedLaunch(Command(target, configuration), null);
        }
        ProcessResult compiled = await build.RunAsync(target.Snapshot, JvmBuildRequest.Of(target), output, cancellationToken, now).ConfigureAwait(false);
        if (compiled.ExitCode != 0)
        {
            return new JvmPreparedLaunch(null, compiled);
        }
        DirectJvmLaunchAdapter.CheckRuntimeClasspath(target);
        JvmLaunch.Ready(target, configuration, direct: true, now, cancellationToken, Jdks)();
        return new JvmPreparedLaunch(new DirectJvmLaunchAdapter { Jdks = Jdks }.Command(target, configuration), null);
    }

    /// <summary>The Gradle run of an implicit configuration: <see cref="GradleRunTask"/> of the module's own project, its
    /// main class, source set, arguments, VM options (the Spring profile among them), environment and working folder
    /// handed to <c>run.gradle</c> as one Base64 property. The configuration cache is off for it: the task reads that
    /// property, and its standard input is the console's.</summary>
    /// <param name="ahead">JVM options of Wayfarer's own ahead of the configuration's (the profiler's recording).</param>
    internal static ProcessStartInfo GradleRun(JvmTarget target, JvmLaunchConfiguration configuration, IReadOnlyList<string>? ahead = null)
    {
        List<string> jvmArgs = [.. ahead ?? [], .. configuration.VmOptions];
        if (configuration.Profile.Length > 0)
        {
            jvmArgs.Add("-Dspring.profiles.active=" + configuration.Profile);
        }
        GradleRunRequest run = new(
            ":" + target.Selector.Trim(':'),
            configuration.MainClass,
            target.SetName,
            configuration.Arguments,
            jvmArgs,
            configuration.Environment,
            target.WorkingDirectory,
            configuration.StartedFile);
        string encoded = System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(run, RunJson)));
        string script = Path.Combine(AppContext.BaseDirectory, "Gradle", "run.gradle");
        List<string> arguments = [.. configuration.BuildArguments, "-I", script, "-Dwayfarer.run=" + encoded, "--no-configuration-cache"];
        ProcessStartInfo start = new GradleJvmBuildAdapter().Command(
            JvmBuildRequest.Of(target, GradleRunTask, arguments));
        foreach (KeyValuePair<string, string> variable in configuration.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        ProjectJdk.Apply(start, configuration.JavaHome.Length > 0 ? configuration.JavaHome : target.WrapperJdk);
        return start;
    }

    private static string QuoteArgument(string value) =>
        value.IndexOfAny([' ', '"']) >= 0 ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : value;

    /// <summary>What <c>run.gradle</c> reads from <c>wayfarer.run</c>.</summary>
    private sealed record GradleRunRequest(
        string Project,
        string Main,
        string SourceSet,
        IReadOnlyList<string> Args,
        IReadOnlyList<string> JvmArgs,
        IReadOnlyDictionary<string, string> Env,
        string WorkingDir,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Started);
}

public sealed class JvmLaunch
{
    private readonly JvmBuild build;
    private readonly IJvmLaunchAdapter adapter;
    private readonly JdkEnvironment environment;

    public JvmLaunch(IChildProcessRunner? runner = null, IJvmLaunchAdapter? adapter = null, JdkEnvironment? environment = null)
        : this(new JvmBuild(runner), adapter, environment)
    {
    }

    /// <summary>Launches that compile with <paramref name="build"/>, and start their programs with its runner.</summary>
    public JvmLaunch(JvmBuild build, IJvmLaunchAdapter? adapter = null, JdkEnvironment? environment = null)
    {
        this.build = build ?? throw new ArgumentNullException(nameof(build));
        this.environment = environment ?? JdkEnvironment.Current;
        // The JDK a launch is checked against is the one it runs on: the default adapter resolves through the same table.
        this.adapter = adapter ?? new WrapperJvmLaunchAdapter { Jdks = this.environment };
    }

    /// <summary>Whether what a configuration was resolved to is Wayfarer's own <c>java</c>, made of the snapshot, and not a run of the build tool: the
    /// process started is then the program's JVM.</summary>
    public static bool IsDirect(JvmTarget target, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Snapshot.BuildSystem == JvmBuildSystem.Idea || WrapperJvmLaunchAdapter.LaunchesDirectly(target, configuration);
    }

    /// <summary>Whether <see cref="PrepareAsync"/> compiles with the build before starting the program (whose output
    /// goes to the Build tool window), as against starting a build tool's own run task directly in the Run console.</summary>
    public static bool BuildsBeforeLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        return snapshot.BuildSystem == JvmBuildSystem.Idea
            || WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, configuration);
    }

    /// <summary>Whether the program of a target may start (<see cref="JvmTarget.Check"/>), to be asked where it does: of Wayfarer's own
    /// <c>java</c> (<paramref name="direct"/>) that the command made of the target there is now is the same, on the JDK, in the folder and with the
    /// options the configuration gives it, and of an IntelliJ module, whose classes Wayfarer compiled, what they were compiled with too.</summary>
    public static Action Ready(JvmTarget target, JvmLaunchConfiguration configuration, bool direct, Func<WorkspaceSnapshot?>? now, CancellationToken cancel, JdkEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        DirectJvmLaunchAdapter java = new() { Jdks = environment ?? JdkEnvironment.Current };
        IEnumerable<string> Made(JvmTarget of)
        {
            ProcessStartInfo start = java.Command(of, configuration);
            return [start.FileName, start.WorkingDirectory, .. start.ArgumentList, .. of.Snapshot.BuildSystem == JvmBuildSystem.Idea ? IdeaJvmBuildAdapter.Made(of) : []];
        }
        return () => target.Check(now, direct ? Made : null, cancel);
    }

    public async Task<ProcessResult> RunAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default) =>
        await RunAsync(await JvmTarget.ResolveAsync(snapshot, configuration, cancellationToken).ConfigureAwait(false), configuration, output, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Compiles what the program needs, starts it, and waits for it to end.</summary>
    public async Task<ProcessResult> RunAsync(JvmTarget target, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken, Action? starting = null)
    {
        JvmPreparedLaunch prepared = await PrepareAsync(target, configuration, output, now, cancellationToken).ConfigureAwait(false);
        if (prepared.Start is not { } start)
        {
            return prepared.Failed!;
        }
        Action ready = Ready(target, configuration, IsDirect(target, configuration), now, cancellationToken, environment);
        return await build.Runner.RunAsync(start, starting is null ? ready : ready + starting, output, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JvmPreparedLaunch> PrepareAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default) =>
        await PrepareAsync(await JvmTarget.ResolveAsync(snapshot, configuration, cancellationToken).ConfigureAwait(false), configuration, output, null, cancellationToken).ConfigureAwait(false);

    /// <summary>What Run starts, once what it needs is compiled: the program's command, or the failed build's result.
    /// An IntelliJ module, and whatever <see cref="WrapperJvmLaunchAdapter.LaunchesDirectly(JvmTarget, JvmLaunchConfiguration)"/> names (a
    /// configuration that names its JDK, any Maven module, a Gradle module whose classpath carries JavaFX), are compiled with the
    /// build here and launched directly; a Gradle module otherwise runs as <c>wayfarerRun</c>, and a configuration
    /// with an explicit build task through that task. A command is given only of a target that still stood once it was compiled; who
    /// starts it asks again (<see cref="Ready"/>).</summary>
    public async Task<JvmPreparedLaunch> PrepareAsync(JvmTarget target, JvmLaunchConfiguration configuration, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        WorkspaceTrust.Check(target.Snapshot.Root);
        if (target.Snapshot.BuildSystem == JvmBuildSystem.Idea)
        {
            ProcessResult compiled = await build.RunAsync(target.Snapshot, JvmBuildRequest.Of(target), output, cancellationToken, now).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return new JvmPreparedLaunch(null, compiled);
            }
            Ready(target, configuration, direct: true, now, cancellationToken, environment)();
            return new JvmPreparedLaunch(new DirectJvmLaunchAdapter { Jdks = environment }.Command(target, configuration), null);
        }
        // A configuration that names its JDK is launched directly on it once the build compiled it: a build tool's own
        // run would take the build's toolchain instead. A JDK it names that no JDK meets fails here, before any build.
        if (configuration.Jdk.Length > 0)
        {
            environment.ResolveLaunchHome(target.Of, configuration);
        }
        return await adapter.PrepareAsync(build, target, configuration, output, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What a copy beside programs that run starts: always Wayfarer's own <c>java</c>, as Debug's program is, so that no second run of the build
    /// tool goes on beside the first one's. It is compiled first, or with <paramref name="asBuilt"/> started on the classes there are.</summary>
    public async Task<JvmPreparedLaunch> PrepareBesideAsync(JvmTarget target, JvmLaunchConfiguration configuration, bool asBuilt, Action<ProcessOutput>? output,
        Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        WorkspaceTrust.Check(target.Snapshot.Root);
        if (configuration.Jdk.Length > 0)
        {
            environment.ResolveLaunchHome(target.Of, configuration);
        }
        if (!asBuilt)
        {
            ProcessResult compiled = await build.RunAsync(target.Snapshot, JvmBuildRequest.Of(target), output, cancellationToken, now).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return new JvmPreparedLaunch(null, compiled);
            }
        }
        if (target.Snapshot.BuildSystem != JvmBuildSystem.Idea) DirectJvmLaunchAdapter.CheckRuntimeClasspath(target);
        Ready(target, configuration, direct: true, now, cancellationToken, environment)();
        return new JvmPreparedLaunch(new DirectJvmLaunchAdapter { Jdks = environment }.Command(target, configuration), null);
    }
}

/// <summary>VM options as one line, IntelliJ's field: split on spaces outside double quotes, the quotes dropped, and
/// written back the same way.</summary>
public static class VmOptionsLine
{
    public static IReadOnlyList<string> Split(string? line)
    {
        List<string> options = [];
        System.Text.StringBuilder current = new();
        bool quoted = false;
        bool any = false;
        foreach (char c in line ?? string.Empty)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                {
                    options.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any)
        {
            options.Add(current.ToString());
        }
        return options;
    }

    public static string Join(IEnumerable<string> options) =>
        string.Join(" ", options.Select(option => option.Length == 0 || option.Any(char.IsWhiteSpace) ? $"\"{option}\"" : option));
}

/// <summary>A program ready to start (<see cref="Start"/>), or the build that failed before it (<see cref="Failed"/>).</summary>
public sealed record JvmPreparedLaunch(ProcessStartInfo? Start, ProcessResult? Failed);
