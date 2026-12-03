using System.Diagnostics;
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
    /// met by a JDK of the release the name carries (<see cref="LaunchJdks"/>).</summary>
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
}

public sealed class DirectJvmLaunchAdapter : IJvmLaunchAdapter
{
    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.");
        if (!module.MainClasses.Any(main => main.ClassName == configuration.MainClass))
        {
            throw new InvalidDataException($"The main class '{configuration.MainClass}' is not in module '{module.Name}'.");
        }

        string javaHome = configuration.Jdk.Length > 0
            ? LaunchJdks.Home(module, configuration, JdkRegistry.Current)
            : FirstNotEmpty(configuration.JavaHome, module.RuntimeToolchain.Home, module.CompileToolchain.Home, module.ImportToolchain.Home);
        if (javaHome.Length == 0)
        {
            throw new InvalidDataException("The launch configuration has no project JDK.");
        }
        string java = Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        if (module.Classpath.Runtime.Count == 0 && module.Classpath.Compile.Count == 0)
        {
            throw new InvalidDataException($"Module '{module.Name}' has no resolved runtime or compile classpath.");
        }
        List<string> arguments = [.. configuration.VmOptions];
        if (configuration.Profile.Length > 0)
        {
            arguments.Add("-Dspring.profiles.active=" + configuration.Profile);
        }
        IReadOnlyList<string> classpath = WithMainOutputs(module, module.Classpath.Runtime.Count > 0
            ? module.Classpath.Runtime
            : module.Classpath.Compile);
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

    /// <summary>Compiles the module with the project's build (its classes and those it depends on), then launches the main
    /// class directly on the runtime classpath and JDK the snapshot holds.</summary>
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
            ?? throw new InvalidDataException($"Unknown module '{configuration.Module}'.");
        ProcessResult compiled = await (build ?? new JvmBuild()).RunAsync(
            snapshot, new JvmBuildRequest(snapshot.Root, module.Id, "classes", []), output, cancellationToken).ConfigureAwait(false);
        if (compiled.ExitCode != 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, compiled.Output.TakeLast(16).Select(line => line.Line)));
        }
        if (module.Classpath.Runtime.Count == 0 || module.Classpath.Runtime.Any(path => !Path.IsPathFullyQualified(path)))
        {
            throw new InvalidDataException($"Module '{module.Name}' has no runtime classpath in snapshot {snapshot.Generation}.");
        }
        return new DirectJvmLaunchAdapter().Command(snapshot, configuration);
    }

    private static string FirstNotEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    /// <summary>A classpath with the main source set's outputs on disk that it lacks (its classes and its resources, an
    /// FXML view among them) added at its end.</summary>
    internal static IReadOnlyList<string> WithMainOutputs(JvmModule module, IReadOnlyList<string> classpath)
    {
        string[] missing = [.. (module.SourceSet("main")?.Outputs ?? [])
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
            using System.IO.Compression.ZipArchive archive = System.IO.Compression.ZipFile.OpenRead(jar);
            return archive.Entries.Any(e => e.FullName == "module-info.class" ||
                (e.FullName.StartsWith("META-INF/versions/", StringComparison.Ordinal) && e.FullName.EndsWith("/module-info.class", StringComparison.Ordinal)));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}

public sealed class WrapperJvmLaunchAdapter : IJvmLaunchAdapter
{
    /// <summary>
    /// Whether an implicit run configuration is compiled with <c>classes</c> and started directly on <c>java</c>
    /// instead of through the build tool's run task:
    /// <list type="bullet">
    /// <item>Maven 3 runs a CLI goal on every project in the reactor, so with <c>-pl module -am</c> it also runs
    /// <c>exec:java</c> or <c>spring-boot:run</c> on the aggregator and libraries. Without <c>-am</c>, sibling
    /// modules do not resolve. A reactor module without an explicit build task is therefore launched directly.</item>
    /// <item>A Gradle module without an explicit build task is launched directly unless it exposes an exact
    /// <c>bootRun</c> or <c>run</c> task for the selected main class. Otherwise Gradle's task-name abbreviation can
    /// match an unrelated task (such as Compose Hot Reload's <c>runHot</c>), or a configured <c>run</c> task can
    /// start a different main class.</item>
    /// </list>
    /// </summary>
    public static bool LaunchesDirectly(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.BuildTask.Length > 0 || snapshot.Module(configuration.Module) is not { } module)
        {
            return false;
        }
        return snapshot.BuildSystem switch
        {
            JvmBuildSystem.Maven => !Passenger.Core.PathNames.Same(module.Root, snapshot.Root),
            JvmBuildSystem.Gradle => ImplicitGradleTask(module, configuration) is null,
            _ => false,
        };
    }

    /// <summary>The exact Gradle run task (<c>bootRun</c> or <c>run</c>) that <paramref name="module"/> exposes for
    /// <paramref name="configuration"/>; null when the module has no matching task and must be launched directly.</summary>
    public static string? ImplicitGradleTask(JvmModule module, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmMainClass? main = module.MainClasses.FirstOrDefault(candidate =>
            string.Equals(candidate.ClassName, configuration.MainClass, StringComparison.Ordinal));
        if (module.Tasks.Contains("bootRun", StringComparer.Ordinal))
        {
            // Spring Boot's bootRun runs springBoot.mainClass when set, else discovers the module's
            // @SpringBootApplication class itself; a secondary non-Boot main or another configured main runs directly.
            bool configured = main?.Configured == true;
            bool autoDiscoveredBoot = !module.MainClasses.Any(candidate => candidate.Configured)
                && (module.MainClasses.Count == 1 || HasSpringBootApplication(main, module));
            if (configured || autoDiscoveredBoot)
            {
                return "bootRun";
            }
        }
        if (module.Tasks.Contains("run", StringComparer.Ordinal) && main?.Configured == true)
        {
            return "run";
        }
        return null;
    }

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        JvmModule module = snapshot.Module(configuration.Module)
            ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.");
        string task = configuration.BuildTask;
        if (task.Length == 0)
        {
            if (snapshot.BuildSystem == JvmBuildSystem.Maven)
            {
                task = HasSpringBootApplication(null, module) ? "spring-boot:run" : "exec:java";
            }
            else
            {
                task = ImplicitGradleTask(module, configuration)
                    ?? throw new InvalidOperationException(
                        $"Module '{module.Name}' has no Gradle run task for '{configuration.MainClass}'; prepare it with JvmLaunch to compile and run directly.");
            }
        }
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
                // exec:java runs validate, not compile; without compile first, Maven would run stale classes in target/classes.
                arguments.Insert(0, "exec:java");
                task = "compile";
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
        string selectedModule = Passenger.Core.PathNames.Same(module.Root, snapshot.Root) ? "." : module.Id;
        // Qualify a root Gradle module's task as :run / :bootRun so multi-project builds never also run subproject tasks.
        if (snapshot.BuildSystem == JvmBuildSystem.Gradle && selectedModule == "." && !task.StartsWith(':'))
        {
            task = ":" + task;
        }
        JvmBuildRequest request = new(snapshot.Root, selectedModule, task, arguments);
        ProcessStartInfo start = snapshot.BuildSystem == JvmBuildSystem.Maven
            ? new MavenJvmBuildAdapter().Command(request)
            : new GradleJvmBuildAdapter().Command(request);
        foreach (KeyValuePair<string, string> variable in configuration.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        ProjectJdk.Apply(start, configuration.JavaHome.Length > 0 ? configuration.JavaHome : module.RuntimeToolchain.Home);
        return start;
    }

    private static bool HasSpringBootApplication(JvmMainClass? main, JvmModule module)
    {
        if (main is { SourcePath.Length: > 0 })
        {
            return File.Exists(main.SourcePath)
                && File.ReadAllText(main.SourcePath).Contains("SpringBootApplication", StringComparison.Ordinal);
        }
        return module.SourceRoots
            .Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin)
            .Where(root => Directory.Exists(root.Path))
            .SelectMany(root => Directory.EnumerateFiles(root.Path, "*.*", SearchOption.AllDirectories))
            .Any(path => (path.EndsWith(".java", StringComparison.OrdinalIgnoreCase) ||
                          path.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)) &&
                         File.ReadAllText(path).Contains("SpringBootApplication", StringComparison.Ordinal));
    }

    private static string QuoteArgument(string value) =>
        value.IndexOfAny([' ', '"']) >= 0 ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : value;
}

public sealed class JvmLaunch
{
    private readonly IChildProcessRunner runner;
    private readonly IJvmLaunchAdapter adapter;

    public JvmLaunch(IChildProcessRunner? runner = null, IJvmLaunchAdapter? adapter = null)
    {
        this.runner = runner ?? new ChildProcessRunner();
        this.adapter = adapter ?? new WrapperJvmLaunchAdapter();
    }

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration) =>
        adapter.Command(snapshot, configuration);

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
    /// An IntelliJ module, a configuration that names its JDK or VM options, a Maven reactor module, and a Gradle
    /// module without an exact matching run task are compiled with the build here and launched directly; any other
    /// runs through the build tool's own run task.</summary>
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
                ?? throw new InvalidDataException($"The launch module '{configuration.Module}' is not in snapshot {snapshot.Generation}.");
            ProcessResult compiled = await new JvmBuild(runner).RunAsync(
                snapshot,
                new JvmBuildRequest(snapshot.Root, module.Id, "classes", []),
                output,
                cancellationToken).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return new JvmPreparedLaunch(null, compiled);
            }
            return new JvmPreparedLaunch(new DirectJvmLaunchAdapter().Command(snapshot, configuration), null);
        }
        // A configuration that names its JDK is launched directly on it once the build compiled it: a build tool's own
        // run task would take the build's toolchain instead. One with VM options too, which the run task would drop.
        if (configuration.Jdk.Length > 0 && snapshot.Module(configuration.Module) is { } named)
        {
            LaunchJdks.Home(named, configuration, JdkRegistry.Current);
        }
        if (adapter is WrapperJvmLaunchAdapter && (configuration.Jdk.Length > 0 || configuration.VmOptions.Count > 0 || WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, configuration)))
        {
            JvmModule module = snapshot.Module(configuration.Module)
                ?? throw new InvalidDataException($"Unknown module '{configuration.Module}'.");
            ProcessResult compiled = await new JvmBuild(runner).RunAsync(
                snapshot, new JvmBuildRequest(snapshot.Root, module.Id, "classes", []), output, cancellationToken).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return new JvmPreparedLaunch(null, compiled);
            }
            if (module.Classpath.Runtime.Count == 0 || module.Classpath.Runtime.Any(path => !Path.IsPathFullyQualified(path)))
            {
                throw new InvalidDataException($"Module '{module.Name}' has no runtime classpath in snapshot {snapshot.Generation}.");
            }
            return new JvmPreparedLaunch(new DirectJvmLaunchAdapter().Command(snapshot, configuration), null);
        }
        return new JvmPreparedLaunch(adapter.Command(snapshot, configuration), null);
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
