using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public sealed record JvmLaunchConfiguration
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Name { get; init; } = string.Empty;

    public string Module { get; init; } = string.Empty;

    public string MainClass { get; init; } = string.Empty;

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
}

public interface IJvmLaunchAdapter
{
    ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration);

    /// <summary>What the launch starts, once what it needs is compiled: the program's command, or the failed build's
    /// result. The default is the command alone; <see cref="WrapperJvmLaunchAdapter"/> compiles first where it launches
    /// directly.</summary>
    Task<JvmPreparedLaunch> PrepareAsync(IChildProcessRunner runner, WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration, Action<ProcessOutput>? output, CancellationToken cancellationToken);
}

public sealed class DirectJvmLaunchAdapter : IJvmLaunchAdapter
{
    /// <summary>The JDK environment a named JDK resolves through; the app's by default, a test's own when set.</summary>
    public JdkEnvironment Jdks { get; init; } = JdkEnvironment.Current;

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.{snapshot.Meant(configuration.Module)}");
        if (!module.MainClasses.Any(main => main.ClassName == configuration.MainClass))
        {
            throw new InvalidDataException($"The main class '{configuration.MainClass}' is not in module '{module.Name}'.");
        }

        string javaHome = configuration.Jdk.Length > 0
            ? Jdks.ResolveLaunchHome(module, configuration)
            : FirstNotEmpty(configuration.JavaHome, module.RuntimeToolchain.Home, module.CompileToolchain.Home, module.ImportToolchain.Home);
        if (javaHome.Length == 0)
        {
            throw new InvalidDataException("The launch configuration has no project JDK.");
        }
        string java = Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        IReadOnlyList<string> classpath = LaunchClasspath(module, configuration.MainClass);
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
        string workingDirectory = configuration.WorkingDirectory.Length > 0
            ? Path.GetFullPath(configuration.WorkingDirectory)
            : module.Root;
        return ChildProcesses.Command(java, arguments, workingDirectory, configuration.Environment);
    }

    public Task<JvmPreparedLaunch> PrepareAsync(IChildProcessRunner runner, WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        return Task.FromResult(new JvmPreparedLaunch(Command(snapshot, configuration), null));
    }

    /// <summary>Compiles the main class's source set with the project's build (its classes and those it depends on), then
    /// launches the main class directly on the runtime classpath and JDK the snapshot holds.</summary>
    public static async Task<ProcessStartInfo> ResolvedCommandAsync(
        WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration,
        CancellationToken cancellationToken = default,
        JvmBuild? build = null,
        Action<ProcessOutput>? output = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        WorkspaceTrust.Check(snapshot.Root);
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"Unknown module '{configuration.Module}'.{snapshot.Meant(configuration.Module)}");
        ProcessResult compiled = await (build ?? new JvmBuild()).RunAsync(
            snapshot, CompileRequest(snapshot, module, configuration.MainClass), output, cancellationToken).ConfigureAwait(false);
        if (compiled.ExitCode != 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, compiled.Output.TakeLast(16).Select(line => line.Line)));
        }
        CheckRuntimeClasspath(snapshot, module, configuration.MainClass);
        return new DirectJvmLaunchAdapter().Command(snapshot, configuration);
    }

    /// <summary>The source set that declares <paramref name="mainClass"/> in <paramref name="module"/>: its own when the
    /// snapshot holds that set, else <c>main</c>.</summary>
    public static string LaunchSourceSet(JvmModule module, string mainClass)
    {
        ArgumentNullException.ThrowIfNull(module);
        string? name = module.MainClasses.FirstOrDefault(main => string.Equals(main.ClassName, mainClass, StringComparison.Ordinal))?.SourceSet;
        return name is { Length: > 0 } && name != "main" && module.SourceSet(name) is not null ? name : "main";
    }

    /// <summary>The classpath <paramref name="mainClass"/> launches on: its source set's runtime classpath (main's is the
    /// module's runtime classpath, else its compile one), with that set's outputs on disk it lacks at its end; empty
    /// when the build resolved none.</summary>
    public static IReadOnlyList<string> LaunchClasspath(JvmModule module, string mainClass)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.SourceSet(LaunchSourceSet(module, mainClass)) is { Name: not "main" } set)
        {
            return set.RuntimeClasspath.Count == 0 ? [] : WithOutputs(set.Outputs, [.. set.RuntimeClasspath.Select(entry => entry.Path)]);
        }
        IReadOnlyList<string> resolved = module.Classpath.Runtime.Count > 0 ? module.Classpath.Runtime : module.Classpath.Compile;
        return resolved.Count == 0 ? [] : WithMainOutputs(module, resolved);
    }

    /// <summary>The build request that compiles what <paramref name="mainClass"/> needs before a direct launch: its source
    /// set's classes task, of its module alone.</summary>
    internal static JvmBuildRequest CompileRequest(WorkspaceSnapshot snapshot, JvmModule module, string mainClass) =>
        new(snapshot.Root, JvmBuild.ModuleOnly(snapshot, module.Id),
            JvmBuild.ClassesTask(snapshot.BuildSystem, LaunchSourceSet(module, mainClass)), []);

    /// <summary>Throws when the snapshot holds no runtime classpath of files for <paramref name="mainClass"/>'s source set.</summary>
    internal static void CheckRuntimeClasspath(WorkspaceSnapshot snapshot, JvmModule module, string mainClass)
    {
        IReadOnlyList<string> runtime = module.SourceSet(LaunchSourceSet(module, mainClass)) is { Name: not "main" } set
            ? [.. set.RuntimeClasspath.Select(entry => entry.Path)]
            : module.Classpath.Runtime;
        if (runtime.Count == 0 || runtime.Any(path => !Path.IsPathFullyQualified(path)))
        {
            throw new InvalidDataException($"Module '{module.Name}' has no runtime classpath in snapshot {snapshot.Generation}.");
        }
    }

    private static string FirstNotEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    /// <summary>A classpath with the main source set's outputs on disk that it lacks (its classes and its resources, an
    /// FXML view among them) added at its end.</summary>
    internal static IReadOnlyList<string> WithMainOutputs(JvmModule module, IReadOnlyList<string> classpath) =>
        WithOutputs(module.SourceSet("main")?.Outputs ?? [], classpath);

    private static IReadOnlyList<string> WithOutputs(IReadOnlyList<string> outputs, IReadOnlyList<string> classpath)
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
        if (snapshot.Module(configuration.Module) is not { } module)
        {
            return false;
        }
        if (configuration.Jdk.Length > 0)
        {
            return true;
        }
        if (configuration.BuildTask.Length > 0)
        {
            return configuration.VmOptions.Count > 0;
        }
        return snapshot.BuildSystem switch
        {
            JvmBuildSystem.Maven => true,
            JvmBuildSystem.Gradle => JavaFxModules.Split(DirectJvmLaunchAdapter.LaunchClasspath(module, configuration.MainClass)).Modules.Count > 0,
            _ => false,
        };
    }

    /// <summary>The project path of <paramref name="module"/> in the Gradle build tree, as <c>run.gradle</c> matches it:
    /// <c>:</c> for the root project, <c>:app</c>, and <c>:lib:core</c> for a project of an included build.</summary>
    public static string GradleProjectPath(WorkspaceSnapshot snapshot, JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        return JvmBuild.ModuleOnly(snapshot, module.Id) == ":" ? ":" : ":" + module.Id.Trim(':');
    }

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.{snapshot.Meant(configuration.Module)}");
        if (configuration.BuildTask.Length == 0)
        {
            return snapshot.BuildSystem == JvmBuildSystem.Gradle
                ? GradleRun(snapshot, module, configuration)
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
        string selectedModule = snapshot.BuildSystem == JvmBuildSystem.Gradle
            ? JvmBuild.ModuleOnly(snapshot, module.Id)
            : Passenger.Core.PathNames.Same(module.Root, snapshot.Root) ? "." : module.Id;
        JvmBuildRequest request = new(snapshot.Root, selectedModule, task, arguments);
        ProcessStartInfo start = snapshot.BuildSystem == JvmBuildSystem.Maven
            ? new MavenJvmBuildAdapter().Command(snapshot, request)
            : new GradleJvmBuildAdapter().Command(request);
        foreach (KeyValuePair<string, string> variable in configuration.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        ProjectJdk.Apply(start, configuration.JavaHome.Length > 0 ? configuration.JavaHome : ProjectJdk.WrapperHome(module));
        return start;
    }

    /// <summary>The launch once its build prepared it: a direct launch compiles the main class's source set first (see
    /// <see cref="LaunchesDirectly"/>), and anything else starts its command as it is.</summary>
    public async Task<JvmPreparedLaunch> PrepareAsync(IChildProcessRunner runner, WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        if (!LaunchesDirectly(snapshot, configuration))
        {
            return new JvmPreparedLaunch(Command(snapshot, configuration), null);
        }
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"Unknown module '{configuration.Module}'.{snapshot.Meant(configuration.Module)}");
        ProcessResult compiled = await new JvmBuild(runner).RunAsync(
            snapshot, DirectJvmLaunchAdapter.CompileRequest(snapshot, module, configuration.MainClass), output, cancellationToken).ConfigureAwait(false);
        if (compiled.ExitCode != 0)
        {
            return new JvmPreparedLaunch(null, compiled);
        }
        DirectJvmLaunchAdapter.CheckRuntimeClasspath(snapshot, module, configuration.MainClass);
        return new JvmPreparedLaunch(new DirectJvmLaunchAdapter { Jdks = Jdks }.Command(snapshot, configuration), null);
    }

    /// <summary>The Gradle run of an implicit configuration: <see cref="GradleRunTask"/> of the module's own project, its
    /// main class, source set, arguments, VM options (the Spring profile among them), environment and working folder
    /// handed to <c>run.gradle</c> as one Base64 property. The configuration cache is off for it: the task reads that
    /// property, and its standard input is the console's.</summary>
    /// <param name="ahead">JVM options of Wayfarer's own ahead of the configuration's (the profiler's recording).</param>
    internal static ProcessStartInfo GradleRun(WorkspaceSnapshot snapshot, JvmModule module, JvmLaunchConfiguration configuration,
        IReadOnlyList<string>? ahead = null)
    {
        List<string> jvmArgs = [.. ahead ?? [], .. configuration.VmOptions];
        if (configuration.Profile.Length > 0)
        {
            jvmArgs.Add("-Dspring.profiles.active=" + configuration.Profile);
        }
        string workingDirectory = configuration.WorkingDirectory.Length > 0
            ? Path.GetFullPath(configuration.WorkingDirectory)
            : module.Root;
        GradleRunRequest run = new(
            GradleProjectPath(snapshot, module),
            configuration.MainClass,
            DirectJvmLaunchAdapter.LaunchSourceSet(module, configuration.MainClass),
            configuration.Arguments,
            jvmArgs,
            configuration.Environment,
            workingDirectory);
        string encoded = System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(run, RunJson)));
        string script = Path.Combine(AppContext.BaseDirectory, "Gradle", "run.gradle");
        List<string> arguments = [.. configuration.BuildArguments, "-I", script, "-Dwayfarer.run=" + encoded, "--no-configuration-cache"];
        ProcessStartInfo start = new GradleJvmBuildAdapter().Command(
            new JvmBuildRequest(snapshot.Root, JvmBuild.ModuleOnly(snapshot, module.Id), GradleRunTask, arguments));
        foreach (KeyValuePair<string, string> variable in configuration.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        ProjectJdk.Apply(start, configuration.JavaHome.Length > 0 ? configuration.JavaHome : ProjectJdk.WrapperHome(module));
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
        string WorkingDir);
}

public sealed class JvmLaunch
{
    private readonly IChildProcessRunner runner;
    private readonly IJvmLaunchAdapter adapter;
    private readonly JdkEnvironment environment;

    public JvmLaunch(IChildProcessRunner? runner = null, IJvmLaunchAdapter? adapter = null, JdkEnvironment? environment = null)
    {
        this.runner = runner ?? new ChildProcessRunner();
        this.environment = environment ?? JdkEnvironment.Current;
        // The JDK a launch is checked against is the one it runs on: the default adapter resolves through the same table.
        this.adapter = adapter ?? new WrapperJvmLaunchAdapter { Jdks = this.environment };
    }

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration) =>
        adapter.Command(snapshot, configuration);

    /// <summary>Whether <see cref="PrepareAsync"/> compiles with the build before starting the program (whose output
    /// goes to the Build tool window), as against starting a build tool's own run task directly in the Run console.</summary>
    public static bool BuildsBeforeLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        return snapshot.BuildSystem == JvmBuildSystem.Idea
            || WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, configuration);
    }

    public async Task<ProcessResult> RunAsync(
        WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration,
        Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default)
    {
        JvmPreparedLaunch prepared = await PrepareAsync(snapshot, configuration, output, cancellationToken).ConfigureAwait(false);
        if (prepared.Start is not { } start)
        {
            return prepared.Failed!;
        }
        return await runner.RunAsync(start, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What Run starts, once what it needs is compiled: the program's command, or the failed build's result.
    /// An IntelliJ module, and whatever <see cref="WrapperJvmLaunchAdapter.LaunchesDirectly"/> names (a configuration
    /// that names its JDK, any Maven module, a Gradle module whose classpath carries JavaFX), are compiled with the
    /// build here and launched directly; a Gradle module otherwise runs as <c>wayfarerRun</c>, and a configuration
    /// with an explicit build task through that task.</summary>
    public async Task<JvmPreparedLaunch> PrepareAsync(
        WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration,
        Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default)
    {
        WorkspaceTrust.Check(snapshot.Root);
        if (snapshot.BuildSystem == JvmBuildSystem.Idea)
        {
            JvmModule module = snapshot.Module(configuration.Module)
                ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.{snapshot.Meant(configuration.Module)}");
            ProcessResult compiled = await new JvmBuild(runner).RunAsync(
                snapshot,
                DirectJvmLaunchAdapter.CompileRequest(snapshot, module, configuration.MainClass),
                output,
                cancellationToken).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return new JvmPreparedLaunch(null, compiled);
            }
            return new JvmPreparedLaunch(new DirectJvmLaunchAdapter { Jdks = environment }.Command(snapshot, configuration), null);
        }
        // A configuration that names its JDK is launched directly on it once the build compiled it: a build tool's own
        // run would take the build's toolchain instead. A JDK it names that no JDK meets fails here, before any build.
        if (configuration.Jdk.Length > 0 && snapshot.Module(configuration.Module) is { } named)
        {
            environment.ResolveLaunchHome(named, configuration);
        }
        return await adapter.PrepareAsync(runner, snapshot, configuration, output, cancellationToken).ConfigureAwait(false);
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
