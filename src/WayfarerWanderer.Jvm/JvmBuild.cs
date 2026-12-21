using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A build tool run. <see cref="Module"/> is a module's id, or <c>"."</c> for the whole project; a Gradle build's
/// root project alone is <c>":"</c> (<see cref="JvmBuild.ModuleOnly"/>), since Gradle runs an unqualified task in every
/// project of the build.</summary>
public sealed record JvmBuildRequest(string WorkspaceRoot, string Module, string Task, IReadOnlyList<string> AdditionalArguments);

/// <summary>One build run: the snapshot, the request (its module already normalized, a module whose root is the project's
/// asked for as <c>"."</c>), and whether the request asked for the whole project (<see cref="JvmBuildRequest.Module"/>
/// was <c>"."</c> before that normalization).</summary>
public sealed record JvmBuildInvocation(WorkspaceSnapshot Snapshot, JvmBuildRequest Request, bool WholeProject);

public interface IJvmBuildAdapter
{
    JvmBuildSystem BuildSystem { get; }

    bool CanBuild(string workspaceRoot);

    /// <summary>The command that runs the request with the build the snapshot was imported from.</summary>
    ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmBuildRequest request);

    /// <summary>Runs the request, in as many steps as the build needs: one command for most, and an IntelliJ module's
    /// javac and forms, or every module of a whole-project build, for <see cref="IdeaJvmBuildAdapter"/>.</summary>
    Task<ProcessResult> RunAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        Action<ProcessOutput>? output, CancellationToken cancellationToken);
}

public abstract class JvmBuildAdapter : IJvmBuildAdapter
{
    public abstract JvmBuildSystem BuildSystem { get; }

    protected abstract string WrapperName { get; }

    protected abstract string WindowsWrapperName { get; }

    public bool CanBuild(string workspaceRoot) => File.Exists(WrapperPath(workspaceRoot));

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmBuildRequest request) => Command(Planned(snapshot, request));

    /// <summary>The request as the project's modules need it run.</summary>
    protected virtual JvmBuildRequest Planned(WorkspaceSnapshot snapshot, JvmBuildRequest request) => request;

    public virtual async Task<ProcessResult> RunAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(invocation);
        ProcessStartInfo start = Command(invocation.Snapshot, invocation.Request);
        // The wrapper runs on the JDK the import ran it on, never on the tooling JVM that runs the host.
        JvmModule? module = invocation.Snapshot.Module(invocation.Request.Module) ?? invocation.Snapshot.Modules.FirstOrDefault();
        ProjectJdk.Apply(start, module?.ImportToolchain.Home);
        return await runner.RunAsync(start, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The JDK table the build is told about (<see cref="BuildJdks"/>); the app's by default.</summary>
    public JdkRegistry Registry { get; init; } = JdkEnvironment.Current.Registry;

    public ProcessStartInfo Command(JvmBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string wrapper = WrapperPath(request.WorkspaceRoot);
        if (!File.Exists(wrapper))
        {
            throw new FileNotFoundException($"The {BuildSystem} wrapper is missing. Configure an explicit build tool before running.", wrapper);
        }
        string[] arguments = [.. JdkArguments(request.WorkspaceRoot, Registry), .. Arguments(request)];
        ProcessStartInfo start = Executable(wrapper)
            ? ChildProcesses.Command(wrapper, arguments, request.WorkspaceRoot)
            : ChildProcesses.Command("/bin/sh", [wrapper, .. arguments], request.WorkspaceRoot);
        Configure(start, request.WorkspaceRoot);
        return start;
    }

    /// <summary>Whether the wrapper can be started itself: on Windows always, elsewhere where it has an executable bit. A
    /// clone whose wrapper git keeps without one (mode 100644) has it run by <c>sh</c>, as <c>sh ./gradlew</c> would,
    /// leaving the file's mode as the repository has it.</summary>
    private static bool Executable(string wrapper)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }
        try
        {
            return (File.GetUnixFileMode(wrapper) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    protected abstract IReadOnlyList<string> Arguments(JvmBuildRequest request);

    /// <summary>The arguments that tell the build about the JDK table, ahead of the request's own.</summary>
    protected virtual IReadOnlyList<string> JdkArguments(string workspaceRoot, JdkRegistry registry) => [];

    protected virtual void Configure(ProcessStartInfo start, string workspaceRoot)
    {
    }

    protected string WrapperPath(string workspaceRoot)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Path.GetFullPath(Path.Combine(workspaceRoot, WrapperName));
        }
        string windows = Path.GetFullPath(Path.Combine(workspaceRoot, WindowsWrapperName));
        return File.Exists(windows) ? windows : Path.GetFullPath(Path.Combine(workspaceRoot, WrapperName));
    }
}

public sealed class MavenJvmBuildAdapter : JvmBuildAdapter
{
    public override JvmBuildSystem BuildSystem => JvmBuildSystem.Maven;

    internal const string Classes = MavenBuildPlan.Classes;

    /// <summary>A request for classes goes as far as the modules it takes in need of each other.</summary>
    protected override JvmBuildRequest Planned(WorkspaceSnapshot snapshot, JvmBuildRequest request)
    {
        bool task = request.Task is "classes" or Classes;
        if (!task && !request.AdditionalArguments.Contains(Classes)) return request;
        MavenBuildPlan plan = MavenBuildPlan.For(snapshot, request.Module.Split(','));
        return request with
        {
            Task = task ? plan.Phase : request.Task,
            AdditionalArguments = [.. request.AdditionalArguments.Select(argument => argument == Classes ? plan.Phase : argument),
                .. plan.Arguments.Except(request.AdditionalArguments, StringComparer.Ordinal)],
        };
    }

    protected override string WrapperName => "mvnw";

    protected override string WindowsWrapperName => "mvnw.cmd";

    protected override IReadOnlyList<string> JdkArguments(string workspaceRoot, JdkRegistry registry) =>
        BuildJdks.MavenToolchainsFile(workspaceRoot, registry.All(), BuildJdks.StateFolder(registry)) is { } toolchains
            ? ["--global-toolchains", toolchains]
            : [];

    protected override void Configure(ProcessStartInfo start, string workspaceRoot)
    {
        // Windows mvnw.cmd mis-splits non-standard MAVEN_ARGS/MAVEN_OPTS; remove them to keep wrapper runs reliable.
        start.Environment.Remove("MAVEN_ARGS");
        start.Environment.Remove("MAVEN_OPTS");
    }

    protected override IReadOnlyList<string> Arguments(JvmBuildRequest request)
    {
        List<string> arguments = [];
        if (request.Module.Length > 0 && request.Module is not ("." or ":"))
        {
            arguments.AddRange(["-pl", request.Module, "-am"]);
        }
        IReadOnlyList<string> profiles = ProjectJdk.MavenProfiles(request.WorkspaceRoot);
        if (profiles.Count > 0)
        {
            arguments.Add("-P" + string.Join(',', profiles));
        }
        arguments.Add(request.Task == "classes" ? Classes : request.Task);
        arguments.AddRange(request.AdditionalArguments);
        return arguments;
    }
}

public sealed class GradleJvmBuildAdapter : JvmBuildAdapter
{
    public override JvmBuildSystem BuildSystem => JvmBuildSystem.Gradle;

    protected override string WrapperName => "gradlew";

    protected override string WindowsWrapperName => "gradlew.bat";

    protected override IReadOnlyList<string> JdkArguments(string workspaceRoot, JdkRegistry registry) =>
        !OperatingSystem.IsWindows() && BuildJdks.GradlePaths(workspaceRoot, registry.All()) is { } paths ? [BuildJdks.GradleArgument(paths)] : [];

    protected override void Configure(ProcessStartInfo start, string workspaceRoot)
    {
        if (BuildJdks.GradlePaths(workspaceRoot, Registry.All()) is { } paths)
        {
            start.Environment[BuildJdks.GradleVariable] = paths;
        }
    }

    protected override IReadOnlyList<string> Arguments(JvmBuildRequest request)
    {
        return [TaskPath(request.Module, request.Task), "--console=plain", .. request.AdditionalArguments];
    }

    /// <summary>A module's task as Gradle names it: by its whole path, or by its name alone for the whole project.</summary>
    internal static string TaskPath(string module, string task) => module switch
    {
        "" or "." => task,
        ":" => ":" + task.TrimStart(':'),
        _ => $":{module.Trim(':').Replace('\\', ':').Replace('/', ':')}:{task.TrimStart(':')}",
    };
}

public sealed class IdeaJvmBuildAdapter : IJvmBuildAdapter
{
    public JvmBuildSystem BuildSystem => JvmBuildSystem.Idea;

    public bool CanBuild(string workspaceRoot) => true;

    public ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Task == "test")
        {
            throw new InvalidDataException("IntelliJ course projects have no JUnit build.");
        }
        if (request.Task is not ("classes" or "compile"))
        {
            throw new InvalidDataException($"IntelliJ course projects have no '{request.Task}' task.");
        }
        JvmModule module = snapshot.Module(request.Module)
            ?? throw new InvalidDataException($"The module '{request.Module}' is not in snapshot {snapshot.Generation}.{snapshot.Meant(request.Module)}");
        JvmToolchain toolchain = module.CompileToolchain;
        if (string.IsNullOrWhiteSpace(toolchain.Home) || !Directory.Exists(toolchain.Home))
        {
            throw new InvalidDataException(MissingJdk(toolchain.Vendor));
        }
        string output = module.Classpath.Runtime.FirstOrDefault()
            ?? throw new InvalidDataException($"Module '{module.Name}' has no output directory.");
        List<string> sources = JavaSources(module);
        if (sources.Count == 0)
        {
            throw new InvalidDataException($"Module '{module.Name}' has no Java sources to compile.");
        }
        Directory.CreateDirectory(output);
        CopyResources(module, output);
        List<string> arguments = [];
        if (toolchain.LanguageVersion is int level)
        {
            if (level <= 8 && !File.Exists(Path.Combine(toolchain.Home, "lib", "modules")))
            {
                string version = level.ToString(CultureInfo.InvariantCulture);
                arguments.Add("-source");
                arguments.Add(version);
                arguments.Add("-target");
                arguments.Add(version);
            }
            else
            {
                arguments.Add("--release");
                arguments.Add(level.ToString(CultureInfo.InvariantCulture));
            }
        }
        // Line numbers, source names and local variables, so the debugger shows a frame's variables as IntelliJ's build does.
        arguments.Add("-encoding");
        arguments.Add("UTF-8");
        arguments.Add("-g");
        arguments.Add("-d");
        arguments.Add(output);
        if (module.Classpath.Compile.Count > 0)
        {
            arguments.Add("-cp");
            arguments.Add(string.Join(Path.PathSeparator, module.Classpath.Compile));
        }
        arguments.AddRange(sources);
        string javac = Path.Combine(toolchain.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        return ChildProcesses.Command(javac, arguments, module.Root);
    }

    public async Task<ProcessResult> RunAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(invocation);
        WorkspaceSnapshot snapshot = invocation.Snapshot;
        JvmBuildRequest request = invocation.Request;
        if (invocation.WholeProject && request.Task is "classes" or "compile")
        {
            return await CompileEveryModuleAsync(runner, snapshot, request, output, cancellationToken).ConfigureAwait(false);
        }
        if (snapshot.Module(request.Module) is { } target)
        {
            // An IntelliJ module's dependency modules compile first, each with javac and then its forms, as IntelliJ's
            // build does.
            foreach (JvmModule dependency in CompileOrder(snapshot, target).Where(m => m.Id != target.Id && HasCompilableContent(m)))
            {
                ProcessResult compiled = await CompileModuleAsync(runner, snapshot, request with { Module = dependency.Id }, output, cancellationToken).ConfigureAwait(false);
                if (compiled.ExitCode != 0)
                {
                    return compiled;
                }
            }
            return await CompileModuleAsync(runner, snapshot, request, output, cancellationToken).ConfigureAwait(false);
        }
        ProcessStartInfo start = Command(snapshot, request);
        JvmModule? module = snapshot.Module(request.Module) ?? snapshot.Modules.FirstOrDefault();
        ProjectJdk.Apply(start, module?.ImportToolchain.Home);
        return await runner.RunAsync(start, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One module compiled as IntelliJ's build compiles it: javac, then, when the module has GUI Designer forms,
    /// the form compiler over the classes javac wrote (<see cref="FormCompiler"/>). A form's error fails the build as a
    /// javac error does; the result carries both runs' output.</summary>
    private async Task<ProcessResult> CompileModuleAsync(IChildProcessRunner runner, WorkspaceSnapshot snapshot,
        JvmBuildRequest request, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        JvmModule? module = snapshot.Module(request.Module);
        if (module?.Classpath.Runtime.FirstOrDefault() is { Length: > 0 } outputDir)
        {
            CleanOutputClasses(snapshot, module, outputDir);
        }
        ProcessResult compiled;
        if (module is not null && !HasSources(module) && FormCompiler.HasForms(module))
        {
            string moduleOutput = module.Classpath.Runtime.FirstOrDefault()
                ?? throw new InvalidDataException($"Module '{module.Name}' has no output directory.");
            PrepareOutput(module, moduleOutput);
            compiled = new ProcessResult(0, [], TimeSpan.Zero);
        }
        else
        {
            ProcessStartInfo javac = Command(snapshot, request);
            ProjectJdk.Apply(javac, module?.ImportToolchain.Home);
            compiled = await runner.RunAsync(javac, output, cancellationToken).ConfigureAwait(false);
        }
        if (compiled.ExitCode != 0 || module is null || FormCompiler.Forms(module) is not { Count: > 0 } forms)
        {
            return compiled;
        }
        string jar = FormCompiler.Locate() ?? throw new InvalidDataException(FormCompiler.Missing(module));
        string arguments = Path.Combine(Path.GetTempPath(), $"wayfarer-forms-{Guid.NewGuid():N}.txt");
        try
        {
            FormCompiler.WriteArguments(arguments, FormCompiler.Arguments(snapshot, module, forms));
            ProcessResult formed = await runner.RunAsync(FormCompiler.Command(module, jar, arguments), output, cancellationToken).ConfigureAwait(false);
            return new ProcessResult(formed.ExitCode, [.. compiled.Output, .. formed.Output], compiled.Elapsed + formed.Elapsed);
        }
        finally
        {
            File.Delete(arguments);
        }
    }

    /// <summary>An IntelliJ project built whole, as its Build Project does: each module with Java sources compiled with
    /// javac and its forms compiled after, the modules it needs first, stopping at the first that fails.</summary>
    private async Task<ProcessResult> CompileEveryModuleAsync(IChildProcessRunner runner, WorkspaceSnapshot snapshot,
        JvmBuildRequest request, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        List<JvmModule> order = [.. snapshot.Modules
            .SelectMany(module => CompileOrder(snapshot, module))
            .DistinctBy(module => module.Id, StringComparer.Ordinal)
            .Where(HasCompilableContent)];
        if (order.Count == 0)
        {
            throw new InvalidDataException("The project has no Java sources to compile.");
        }
        ProcessResult compiled = null!;
        foreach (JvmModule module in order)
        {
            compiled = await CompileModuleAsync(runner, snapshot, request with { Module = module.Id }, output, cancellationToken).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                return compiled;
            }
        }
        return compiled;
    }

    /// <summary>The modules a module's classes need compiled first, the deepest first: those whose classes its main
    /// compile classpath names (another module's <c>name:main</c>), theirs in turn.</summary>
    public static IReadOnlyList<JvmModule> CompileOrder(WorkspaceSnapshot snapshot, JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        List<JvmModule> order = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        void Visit(JvmModule current)
        {
            if (!seen.Add(current.Id))
            {
                return;
            }
            foreach (JvmClasspathEntry entry in current.SourceSet("main")?.CompileClasspath ?? [])
            {
                if (entry.ModuleRef is { } reference && reference.EndsWith(":main", StringComparison.Ordinal)
                    && snapshot.Module(reference[..^":main".Length]) is { } dependency && dependency.Id != current.Id)
                {
                    Visit(dependency);
                }
            }
            order.Add(current);
        }
        Visit(module);
        return order;
    }

    /// <summary>Whether a module has Java sources to compile.</summary>
    public static bool HasSources(JvmModule module) => JavaSources(module).Count > 0;

    /// <summary>Whether a module has Java sources or GUI Designer forms to compile.</summary>
    public static bool HasCompilableContent(JvmModule module) => HasSources(module) || FormCompiler.HasForms(module);

    /// <summary>Removes stale <c>.class</c> files from a module's output folder before a fresh compile, so renaming or
    /// deleting a bound class does not leave an old instrumented <c>.class</c> behind.</summary>
    internal static void CleanOutputClasses(WorkspaceSnapshot snapshot, JvmModule module, string output)
    {
        if (!Directory.Exists(output)
            || Passenger.Core.PathNames.Within(snapshot.Root, output)
            || Passenger.Core.PathNames.Within(module.Root, output)
            || module.SourceRoots.Any(root => Passenger.Core.PathNames.Within(root.Path, output)))
        {
            return;
        }
        foreach (string file in Directory.EnumerateFiles(output, "*.class", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }
    }

    internal static void PrepareOutput(JvmModule module, string output)
    {
        Directory.CreateDirectory(output);
        CopyResources(module, output);
    }

    /// <summary>Enumerates files under <paramref name="root"/> matching <paramref name="pattern"/> without descending
    /// into subdirectories owned by another declared source root of <paramref name="module"/> (such as a test root nested
    /// beneath a main root).</summary>
    internal static IEnumerable<string> EnumerateRootFiles(JvmModule module, JvmSourceRoot root, string pattern)
    {
        List<string> nestedRoots = [.. module.SourceRoots
            .Where(other => !Passenger.Core.PathNames.Same(other.Path, root.Path) && Passenger.Core.PathNames.IsUnder(other.Path, root.Path))
            .Select(other => other.Path)];
        Stack<string> pending = new();
        pending.Push(root.Path);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (string file in Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly))
            {
                yield return file;
            }
            foreach (string child in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
            {
                if (!nestedRoots.Any(other => Passenger.Core.PathNames.Same(child, other)))
                {
                    pending.Push(child);
                }
            }
        }
    }

    /// <summary>Why an IntelliJ module has no JDK to compile with: the JDK it names, and JAVA_HOME.</summary>
    public static string MissingJdk(string? jdkName)
    {
        string? javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        string named = string.IsNullOrWhiteSpace(jdkName) ? "(none)" : jdkName;
        string fallback = string.IsNullOrWhiteSpace(javaHome) ? "(not set)" : javaHome;
        return $"The IntelliJ JDK '{named}' was not found. JAVA_HOME is '{fallback}'.";
    }

    private static List<string> JavaSources(JvmModule module)
    {
        List<string> files = [];
        foreach (JvmSourceRoot root in module.SourceRoots)
        {
            if (root.Kind is not (JvmSourceKind.MainJava or JvmSourceKind.MainKotlin) || !Directory.Exists(root.Path))
            {
                continue;
            }
            files.AddRange(EnumerateRootFiles(module, root, "*.java"));
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static void CopyResources(JvmModule module, string output)
    {
        foreach (JvmSourceRoot root in module.SourceRoots)
        {
            if (root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.MainJava or JvmSourceKind.MainKotlin)
                || !Directory.Exists(root.Path))
            {
                continue;
            }
            bool sourceRoot = root.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin;
            foreach (string file in EnumerateRootFiles(module, root, "*"))
            {
                if (sourceRoot && IsCompiledSourceFile(file))
                {
                    continue;
                }
                string relative = Path.GetRelativePath(root.Path, file);
                string destination = Path.Combine(output, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }
        }
    }

    private static bool IsCompiledSourceFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".java" or ".kt" or ".kts" or ".form";
}

public sealed partial class JvmBuild
{
    private readonly IChildProcessRunner runner;
    private readonly IReadOnlyList<IJvmBuildAdapter> adapters;

    public JvmBuild(IChildProcessRunner? runner = null)
        : this(runner ?? new ChildProcessRunner(), [new MavenJvmBuildAdapter(), new GradleJvmBuildAdapter(), new IdeaJvmBuildAdapter()])
    {
    }

    public JvmBuild(IChildProcessRunner runner, IReadOnlyList<IJvmBuildAdapter> adapters)
    {
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
    }

    public async Task<ProcessResult> RunAsync(
        WorkspaceSnapshot snapshot,
        JvmBuildRequest request,
        Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        WorkspaceTrust.Check(request.WorkspaceRoot);
        // "." asks for the whole project; a module whose root is the project's is asked for as "." too, below, except a
        // Gradle root project asked for alone (":").
        bool wholeProject = request.Module == ".";
        if (request.Module != ":" && snapshot.Module(request.Module) is { } requestedModule &&
            Passenger.Core.PathNames.Same(requestedModule.Root, request.WorkspaceRoot))
        {
            request = request with { Module = "." };
        }
        IJvmBuildAdapter adapter = adapters.FirstOrDefault(candidate => candidate.BuildSystem == snapshot.BuildSystem && candidate.CanBuild(request.WorkspaceRoot))
            ?? throw new FileNotFoundException($"No {snapshot.BuildSystem} wrapper was found in '{request.WorkspaceRoot}'.");
        JvmBuildInvocation invocation = new(snapshot, request, wholeProject);
        if (adapter.BuildSystem != JvmBuildSystem.Maven)
        {
            return await adapter.RunAsync(runner, invocation, output, cancellationToken).ConfigureAwait(false);
        }
        SemaphoreSlim turn = MavenTurns.GetOrAdd(PathNames.Canonical(request.WorkspaceRoot), _ => new SemaphoreSlim(1));
        if (!turn.Wait(0, CancellationToken.None))
        {
            output?.Invoke(new ProcessOutput(ProcessOutputStream.StandardOutput, "Waiting for this project's other Maven run to end…"));
            await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        try
        {
            // Trust may have been taken back while it waited.
            WorkspaceTrust.Check(request.WorkspaceRoot);
            return await adapter.RunAsync(runner, invocation, output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>Each Maven project's turn, by its folder, for every <see cref="JvmBuild"/> of the process: its runs write the
    /// same <c>target</c> folders with no lock of Maven's own, and the Kotlin compile that <see cref="LanguageClassBridge"/>
    /// runs unasked may come beside a build the person asked for.
    /// A Gradle build locks its own outputs, and one of its runs may have to go beside another (Compose Hot Reload's).</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> MavenTurns = new(PathNames.Comparer);

    /// <summary>The request that runs a saved Gradle task configuration at <paramref name="workspaceRoot"/>: the task
    /// through <c>saved-task.gradle</c>, which registers it under the name the person picked so Gradle's abbreviation
    /// cannot resolve it to another, and the configuration's arguments.</summary>
    public static JvmBuildRequest SavedTaskRequest(string workspaceRoot, string task, IReadOnlyList<string> arguments) =>
        new(workspaceRoot, ".", task,
            ["-I", Path.Combine(AppContext.BaseDirectory, "Gradle", "saved-task.gradle"), "-Dwayfarer.savedTask=" + task, .. arguments]);

    /// <summary>Every task path the Gradle build reports (<c>:tasks --all</c>), exact and sorted, as the Gradle run
    /// configuration dialog lists them.</summary>
    public async Task<IReadOnlyList<string>> DiscoverGradleTasksAsync(WorkspaceSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ProcessResult result = await RunAsync(snapshot, new JvmBuildRequest(snapshot.Root, ".", ":tasks", ["--all", "--quiet"]),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string error = string.Join(Environment.NewLine,
                result.Output.Where(line => line.Stream == ProcessOutputStream.StandardError).Select(line => line.Line));
            throw new InvalidOperationException(error.Length > 0 ? error : $"Gradle exited with code {result.ExitCode}.");
        }
        return ParseTaskReport([.. result.Output.Where(line => line.Stream == ProcessOutputStream.StandardOutput)
            .Select(line => line.Line)]);
    }

    /// <summary>Reads exact task paths from Gradle's plain-text <c>tasks --all</c> report: the lines of a section whose
    /// header ends in "tasks" (under its dashed underline), each <c>path - description</c> or bare <c>path</c>, qualified
    /// with the root project's <c>:</c>.</summary>
    public static IReadOnlyList<string> ParseTaskReport(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        SortedSet<string> tasks = new(StringComparer.Ordinal);
        bool inTasks = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (i + 1 < lines.Count && lines[i + 1].Trim() is { Length: > 2 } underline && underline.All(c => c == '-'))
            {
                inTasks = line.EndsWith(" tasks", StringComparison.OrdinalIgnoreCase);
                i++;
                continue;
            }

            if (line.Length == 0)
            {
                inTasks = false;
            }
            else if (inTasks && TaskLine().Match(line) is { Success: true } match)
            {
                tasks.Add(":" + match.Groups["path"].Value.TrimStart(':'));
            }
        }
        return [.. tasks];
    }

    [GeneratedRegex(@"^(?<path>:?[^\s:]+(?::[^\s:]+)*)(?: - .*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskLine();

    /// <summary>The module a request names to build <paramref name="moduleId"/> alone: its id, but <c>":"</c> for a
    /// Gradle build's root project, whose id <c>"."</c> would ask for the whole build (Gradle runs an unqualified
    /// <c>classes</c> or <c>test</c> in every subproject, and a test filter that matches nothing in one fails it).</summary>
    public static string ModuleOnly(WorkspaceSnapshot snapshot, string moduleId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.BuildSystem == JvmBuildSystem.Gradle && moduleId is not ":" &&
            snapshot.Module(moduleId) is { } module && Passenger.Core.PathNames.Same(module.Root, snapshot.Root)
            ? ":"
            : moduleId;
    }

    /// <summary>The task that compiles <paramref name="sourceSet"/>'s classes (and processes its resources): Gradle's
    /// <c>classes</c> for main and <c>&lt;name&gt;Classes</c> for any other; <c>classes</c> elsewhere, where only main
    /// declares mains.</summary>
    public static string ClassesTask(JvmBuildSystem system, string sourceSet) =>
        system == JvmBuildSystem.Gradle && sourceSet.Length > 0 && sourceSet != "main" ? sourceSet + "Classes" : "classes";
}

/// <summary>What the Build menu runs on the whole project.</summary>
public enum ProjectBuildKind
{
    Build,
    Rebuild,
    Clean,
    Package,
}

/// <summary>The task, and the arguments after it, each build tool runs at the project's root for the Build menu's items.</summary>
public static class ProjectBuildTasks
{
    /// <summary>What <paramref name="system"/> runs for <paramref name="kind"/>; null where it has nothing to run, as an
    /// IntelliJ project, which compiles with javac alone, has nothing to clean or package.</summary>
    public static (string Task, IReadOnlyList<string> Arguments)? Of(ProjectBuildKind kind, JvmBuildSystem system) => (kind, system) switch
    {
        (ProjectBuildKind.Build, _) => ("classes", []),
        (_, JvmBuildSystem.Idea) => null,
        (ProjectBuildKind.Rebuild, JvmBuildSystem.Maven) => ("clean", [MavenJvmBuildAdapter.Classes]),
        (ProjectBuildKind.Rebuild, _) => ("clean", ["classes"]),
        (ProjectBuildKind.Clean, _) => ("clean", []),
        (ProjectBuildKind.Package, JvmBuildSystem.Maven) => ("package", []),
        _ => ("assemble", []),
    };
}
