using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A build tool run. <see cref="Module"/> is a module's id, or <c>"."</c> for the whole project; a Gradle build's
/// root project alone is <c>":"</c> (<see cref="JvmTarget.Selector"/>), since Gradle runs an unqualified task in every
/// project of the build.</summary>
public sealed record JvmBuildRequest(string WorkspaceRoot, string Module, string Task, IReadOnlyList<string> AdditionalArguments)
{
    /// <summary>What the request is of, as it was resolved: what <see cref="Module"/> names, or, of a request for tasks all over the build, all
    /// whose tasks they are. Each is looked for again as the build is about to start. Empty for the whole project, and for a request made
    /// of a name, which <see cref="JvmBuild.RunAsync"/> resolves.</summary>
    public IReadOnlyList<JvmTarget> Targets { get; init; } = [];

    /// <summary>The build it is of, where that was stated: one of several in the opened folder. Null for none: <see cref="WorkspaceRoot"/> and the
    /// targets' snapshots say it then.</summary>
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>The request that runs a target's own task, or <paramref name="task"/>, of its module alone.</summary>
    public static JvmBuildRequest Of(JvmTarget target, string? task = null, IReadOnlyList<string>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new(target.Snapshot.Root, target.Selector, task ?? target.Task, arguments ?? []) { Targets = [target] };
    }
}

/// <summary>One build run: the snapshot, the request (its module already normalized, a module whose root is the project's
/// asked for as <c>"."</c>), and whether the request asked for the whole project (<see cref="JvmBuildRequest.Module"/>
/// was <c>"."</c> before that normalization).</summary>
public sealed record JvmBuildInvocation(WorkspaceSnapshot Snapshot, JvmBuildRequest Request, bool WholeProject)
{
    /// <summary>The project's snapshot as it is when asked; null where no one keeps one.</summary>
    public Func<WorkspaceSnapshot?>? Now { get; init; }

    /// <summary>Told as a process is about to start, everything having been asked; what it throws keeps it from starting.</summary>
    public Action? Starting { get; init; }

    /// <summary>Whether the build tool may start now (<see cref="JvmTarget.Check"/>): it evaluates its own files, so of what the request is of it
    /// needs only that it is there.</summary>
    internal void Check(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        WorkspaceTrust.Check(Request.WorkspaceRoot);
        foreach (JvmTarget target in Request.Targets) target.Check(Now, made: null, cancel);
        // A task of a whole linked build names no target that asks after the build.
        if (Request is { Owner: not null, Targets.Count: 0 } && Now is not null && Now() is null) throw new TargetChangedException("The project has no model now, so its build cannot be run. Run it again once it is imported.");
    }
}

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
        // Of a linked build, before the command is made of it.
        string? wrapper = invocation.Request.Owner is null ? null : PathNames.Canonical(WrapperPath(invocation.Request.WorkspaceRoot));
        ProcessStartInfo start = Command(invocation.Snapshot, invocation.Request);
        // The wrapper runs on the JDK the import ran it on, never on the tooling JVM that runs the host.
        // That is one JVM for the whole import, whichever module is asked for it.
        ProjectJdk.Apply(start, ImportHome(invocation.Snapshot));
        return await runner.RunAsync(start, () =>
        {
            invocation.Check(cancellationToken);
            if (wrapper is not null) CheckCommand(invocation, wrapper);
            invocation.Starting?.Invoke();
        }, output, cancellationToken).ConfigureAwait(false);
    }

    private static string? ImportHome(WorkspaceSnapshot snapshot) => snapshot.Modules.Select(module => module.ImportToolchain.Home).FirstOrDefault(home => !string.IsNullOrWhiteSpace(home));

    /// <summary>Whether the command made for a linked build is still the one that would be made: its wrapper the same file, and, where the build was read again, its JDK the same
    /// and what a whole build asks for. What a request names in the build is asked of its targets (<see cref="JvmBuildInvocation.Check"/>).</summary>
    /// <exception cref="TargetChangedException">It is not.</exception>
    private void CheckCommand(JvmBuildInvocation invocation, string wrapper)
    {
        JvmBuildRequest request = invocation.Request;
        if (!PathNames.Same(PathNames.Canonical(WrapperPath(request.WorkspaceRoot)), wrapper))
            throw new TargetChangedException($"The {BuildSystem} wrapper of the linked build leads to another file now, so it was not run. Run it again.");
        if (invocation.Now?.Invoke() is not { } now || ReferenceEquals(now, invocation.Snapshot)) return;
        if ((ImportHome(invocation.Snapshot), ImportHome(now)) is var (was, home) && !(was is null || home is null ? was == home : PathNames.Same(was, home)))
            throw new TargetChangedException("The linked build was read with another JDK now, so it was not run with the one before. Run it again.");
        if (request.Targets.Count > 0) return;
        JvmBuildRequest before = Planned(invocation.Snapshot, request), again = Planned(now, request);
        if (before.Task != again.Task || !before.AdditionalArguments.SequenceEqual(again.AdditionalArguments, StringComparer.Ordinal))
            throw new TargetChangedException("The linked build changed as it was about to run, and is run in another way now. Run it again.");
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

    /// <summary>What asks for a module's test classes, as far as Maven has to go for them: no phase of Maven's own.</summary>
    internal const string TestClasses = "test-classes";

    /// <summary>A request for classes goes as far as the modules it takes in need of each other.</summary>
    protected override JvmBuildRequest Planned(WorkspaceSnapshot snapshot, JvmBuildRequest request)
    {
        bool tests = request.Task == TestClasses, task = tests || request.Task is "classes" or Classes;
        if (!task && !request.AdditionalArguments.Contains(Classes)) return request;
        MavenBuildPlan plan = request.Targets.Count > 0 && request.Module is not ("." or ":" or "")
            ? MavenBuildPlan.For(snapshot, [.. request.Targets.Select(target => target.Of)], tests)
            : MavenBuildPlan.For(snapshot, request.Module.Split(','), tests);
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
        CheckTask(request.Task);
        JvmTarget target = request.Targets.Count == 1 ? request.Targets[0] : JvmTarget.To(snapshot, request.Module);
        return Command(target, JavaSources(target.Of, default));
    }

    /// <summary>Refuses what Wayfarer's own compile does not do.</summary>
    private static void CheckTask(string task)
    {
        if (task == "test")
        {
            throw new InvalidDataException("IntelliJ course projects have no JUnit build.");
        }
        if (task is not ("classes" or "compile"))
        {
            throw new InvalidDataException($"IntelliJ course projects have no '{task}' task.");
        }
    }

    /// <summary>The javac of a module's main set.</summary>
    private static ProcessStartInfo Command(JvmTarget target, IReadOnlyList<string> sources)
    {
        JvmModule module = target.Of;
        if (string.IsNullOrWhiteSpace(target.CompileJdk) || !Directory.Exists(target.CompileJdk))
        {
            throw new InvalidDataException(MissingJdk(module.CompileToolchain.Vendor));
        }
        string output = OutputOf(target);
        if (sources.Count == 0)
        {
            throw new InvalidDataException($"Module '{module.Name}' has no Java sources to compile.");
        }
        List<string> arguments = [.. Options(target), "-d", output];
        if (module.Classpath.Compile.Count > 0)
        {
            arguments.Add("-cp");
            arguments.Add(string.Join(Path.PathSeparator, module.Classpath.Compile));
        }
        arguments.AddRange(sources);
        string javac = Path.Combine(target.CompileJdk, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        return ChildProcesses.Command(javac, arguments, module.Root);
    }

    /// <summary>What javac compiles a set with, as the model says it of the set's compilation; of a module by hand, which has none, for its
    /// level, in UTF-8 and with line numbers, source names and local variables, so the debugger shows a frame's as IntelliJ's build does.</summary>
    internal static IReadOnlyList<string> Options(JvmTarget target)
    {
        JvmCompilerSettings? options = target.In?.Compiler;
        string[] level = [];
        if ((options?.Level ?? target.Of.CompileToolchain.LanguageVersion) is int feature)
        {
            string version = feature.ToString(CultureInfo.InvariantCulture);
            // A JDK 8 has no --release.
            level = feature <= 8 && !File.Exists(Path.Combine(target.CompileJdk ?? "", "lib", "modules")) ? ["-source", version, "-target", version] : ["--release", version];
        }
        return [.. level, "-encoding", options?.Encoding ?? "UTF-8", .. options?.Arguments ?? ["-g"]];
    }

    private static string OutputOf(JvmTarget target) => target.Output is { Length: > 0 } output ? output : throw new InvalidDataException($"Module '{target.Of.Name}' has no output directory.");

    /// <summary>What Wayfarer's compile of a target is made of, word by word (<see cref="JvmTarget.Check"/>), but for the source files, which come and
    /// go without the project being another.</summary>
    internal static IEnumerable<string> Made(JvmTarget target) =>
        [target.Compilation?.Name ?? "-", target.CompileJdk ?? "-", target.Output ?? "-", .. Options(target), .. target.Of.Classpath.Compile, .. target.Of.SourceRoots.Select(root => $"{root.Kind} {root.Path}")];

    /// <summary>The folder a target's classes are written to, and whether the classes there may be cleaned away first. Whatever way it is spelled,
    /// it is no folder another module writes to; one that has the project, a module or sources in it is written to and never cleaned.</summary>
    /// <exception cref="InvalidDataException">The target has none, or another module writes there.</exception>
    private static (string Folder, bool Cleaned) SafeOutput(JvmTarget target, Func<string, string> canonicalOf)
    {
        string output = OutputOf(target), canonical = canonicalOf(output);
        bool Holds(string path) => PathNames.Within(canonicalOf(path), canonical);
        if (target.Snapshot.Modules.FirstOrDefault(module => module.Key != target.Module && module.SourceSets.Any(set => set.Outputs.Any(Holds))) is { } other)
        {
            throw new InvalidDataException($"Module '{target.Of.Name}' is not compiled, as its output folder '{output}' is where module '{other.Name}' writes to. Choose another in the module's settings.");
        }
        return (output, !Holds(target.Snapshot.Root) && !target.Snapshot.Modules.Any(module => Holds(module.Root) || module.SourceRoots.Any(root => Holds(root.Path))));
    }

    /// <summary>It looks through, cleans and fills folders between its processes, so all of it is on a pool thread.</summary>
    public Task<ProcessResult> RunAsync(IChildProcessRunner runner, JvmBuildInvocation invocation, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(invocation);
        return Task.Run(() => RunHereAsync(runner, invocation, output, cancellationToken), cancellationToken);
    }

    private async Task<ProcessResult> RunHereAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        WorkspaceSnapshot snapshot = invocation.Snapshot;
        JvmBuildRequest request = invocation.Request;
        CheckTask(request.Task);
        if (invocation.WholeProject)
        {
            return await CompileEveryModuleAsync(runner, invocation, output, cancellationToken).ConfigureAwait(false);
        }
        JvmModule target = (request.Targets.Count == 1 ? request.Targets[0] : JvmTarget.To(snapshot, request.Module)).Of;
        // An IntelliJ module's dependency modules compile first, each with javac and then its forms, as IntelliJ's build does.
        return await CompileAsync(runner, invocation, [.. CompileOrder(snapshot, target).Where(module => module.Key == target.Key || HasCompilableContent(module, cancellationToken))], output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compiles modules one after the other, stopping at the first that fails. Each is looked at again as it is about to start: the project
    /// may have been read again as the one before was compiled.</summary>
    private async Task<ProcessResult> CompileAsync(IChildProcessRunner runner, JvmBuildInvocation invocation, IReadOnlyList<JvmModule> modules,
        Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ProcessResult compiled = null!;
        // Each folder's own spelling is asked of the disk once for all the modules.
        Dictionary<string, string> spelled = new(StringComparer.Ordinal);
        string Canonical(string path) => spelled.TryGetValue(path, out string? known) ? known : spelled[path] = PathNames.Canonical(path);
        foreach (JvmModule module in modules)
        {
            compiled = await CompileModuleAsync(runner, invocation, module, Canonical, output, cancellationToken).ConfigureAwait(false);
            if (compiled.ExitCode != 0) break;
        }
        return compiled;
    }

    /// <summary>One module compiled as IntelliJ's build compiles it: javac, then, when the module has GUI Designer forms,
    /// the form compiler over the classes javac wrote (<see cref="FormCompiler"/>). A form's error fails the build as a
    /// javac error does; the result carries both runs' output.</summary>
    private async Task<ProcessResult> CompileModuleAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        JvmModule module, Func<string, string> canonicalOf, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        WorkspaceSnapshot snapshot = invocation.Snapshot;
        JvmTarget target = JvmTarget.To(snapshot, module);
        void Ready()
        {
            target.Check(invocation.Now, Made, cancellationToken);
            invocation.Starting?.Invoke();
        }
        // Before anything of the module's is cleaned away, and again where each process starts.
        target.Check(invocation.Now, Made, cancellationToken);
        List<string> sources = JavaSources(module, cancellationToken);
        // What cannot be compiled is refused with its classes as they were.
        ProcessStartInfo? javac = sources.Count == 0 && FormCompiler.HasForms(module) ? null : Command(target, sources);
        (string outputDir, bool cleaned) = SafeOutput(target, canonicalOf);
        if (cleaned) CleanOutputClasses(outputDir, cancellationToken);
        PrepareOutput(module, outputDir, cancellationToken);
        ProcessResult compiled = new(0, [], TimeSpan.Zero);
        if (javac is not null)
        {
            ProjectJdk.Apply(javac, module.ImportToolchain.Home);
            compiled = await runner.RunAsync(javac, Ready, output, cancellationToken).ConfigureAwait(false);
        }
        if (compiled.ExitCode != 0 || FormCompiler.Forms(module) is not { Count: > 0 } forms)
        {
            return compiled;
        }
        string jar = FormCompiler.Locate() ?? throw new InvalidDataException(FormCompiler.Missing(module));
        string arguments = Path.Combine(Path.GetTempPath(), $"wayfarer-forms-{Guid.NewGuid():N}.txt");
        try
        {
            FormCompiler.WriteArguments(arguments, FormCompiler.Arguments(snapshot, module, forms));
            ProcessResult formed = await runner.RunAsync(FormCompiler.Command(module, jar, arguments), Ready, output, cancellationToken).ConfigureAwait(false);
            return new ProcessResult(formed.ExitCode, [.. compiled.Output, .. formed.Output], compiled.Elapsed + formed.Elapsed);
        }
        finally
        {
            File.Delete(arguments);
        }
    }

    /// <summary>An IntelliJ project built whole, as its Build Project does: each module with Java sources compiled with
    /// javac and its forms compiled after, the modules it needs first, stopping at the first that fails.</summary>
    private async Task<ProcessResult> CompileEveryModuleAsync(IChildProcessRunner runner, JvmBuildInvocation invocation,
        Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        List<JvmModule> order = [.. invocation.Snapshot.Modules
            .SelectMany(module => CompileOrder(invocation.Snapshot, module))
            .DistinctBy(module => module.Key)
            .Where(module => HasCompilableContent(module, cancellationToken))];
        if (order.Count == 0)
        {
            throw new InvalidDataException("The project has no Java sources to compile.");
        }
        return await CompileAsync(runner, invocation, order, output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The modules a module's classes need compiled first, the deepest first: those whose classes its main
    /// compile classpath is made of (<see cref="JvmClasspathEntry.Target"/>, another module's main set), theirs in turn.</summary>
    public static IReadOnlyList<JvmModule> CompileOrder(WorkspaceSnapshot snapshot, JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        List<JvmModule> order = [];
        HashSet<JvmModuleKey> seen = [];
        void Visit(JvmModule current)
        {
            if (!seen.Add(current.Key))
            {
                return;
            }
            foreach (JvmClasspathEntry entry in JvmTarget.SetOf(current, "main")?.CompileClasspath ?? [])
            {
                if (entry.Target is { Name: "main" } used && snapshot.Module(used.Module) is { } dependency)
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
    public static bool HasSources(JvmModule module, CancellationToken cancel = default) => JavaSources(module, cancel).Count > 0;

    /// <summary>Whether a module has Java sources or GUI Designer forms to compile.</summary>
    public static bool HasCompilableContent(JvmModule module, CancellationToken cancel = default) => HasSources(module, cancel) || FormCompiler.HasForms(module);

    /// <summary>Removes stale <c>.class</c> files from a module's output folder before a fresh compile, so renaming or
    /// deleting a bound class does not leave an old instrumented <c>.class</c> behind.</summary>
    /// <param name="output">The folder, known to be the module's alone (<see cref="SafeOutput"/>).</param>
    /// <param name="cancel">Asked between files.</param>
    private static void CleanOutputClasses(string output, CancellationToken cancel)
    {
        if (!Directory.Exists(output))
        {
            return;
        }
        foreach (string file in Directory.EnumerateFiles(output, "*.class", SearchOption.AllDirectories))
        {
            cancel.ThrowIfCancellationRequested();
            File.Delete(file);
        }
    }

    private static void PrepareOutput(JvmModule module, string output, CancellationToken cancel)
    {
        Directory.CreateDirectory(output);
        CopyResources(module, output, cancel);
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

    private static List<string> JavaSources(JvmModule module, CancellationToken cancel)
    {
        List<string> files = [];
        foreach (JvmSourceRoot root in module.SourceRoots)
        {
            if (root.Kind is not (JvmSourceKind.MainJava or JvmSourceKind.MainKotlin) || !Directory.Exists(root.Path))
            {
                continue;
            }
            foreach (string file in EnumerateRootFiles(module, root, "*.java"))
            {
                cancel.ThrowIfCancellationRequested();
                files.Add(file);
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static void CopyResources(JvmModule module, string output, CancellationToken cancel)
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
                cancel.ThrowIfCancellationRequested();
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

    /// <summary>What runs its processes, and those of what it compiled for (<see cref="JvmLaunch"/>).</summary>
    public IChildProcessRunner Runner => runner;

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
        CancellationToken cancellationToken = default,
        Func<WorkspaceSnapshot?>? now = null,
        Action? starting = null)
    {
        Interlocked.Increment(ref running);
        try { return await RunHereAsync(snapshot, request, output, cancellationToken, now, starting).ConfigureAwait(false); }
        finally
        {
            Interlocked.Decrement(ref running);
            Ended?.Invoke();
        }
    }

    private int running;

    /// <summary>Whether a build goes on, which <see cref="Ended"/> will tell of.</summary>
    public bool IsRunning => Volatile.Read(ref running) > 0;

    /// <summary>A build ended, on any thread, however it did: one that failed or was stopped has made what it came to before.</summary>
    public event Action? Ended;

    private async Task<ProcessResult> RunHereAsync(WorkspaceSnapshot snapshot, JvmBuildRequest request, Action<ProcessOutput>? output, CancellationToken cancellationToken,
        Func<WorkspaceSnapshot?>? now, Action? starting)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        WorkspaceTrust.Check(request.WorkspaceRoot);
        // "." asks for the whole project; a module whose root is the project's is asked for as "." too, below, except a
        // Gradle root project asked for alone (":").
        bool wholeProject = request.Module == ".";
        request = Resolved(snapshot, request);
        if (request.Targets.Count == 1 && request.Module != ":" && PathNames.Same(request.Targets[0].Of.Root, request.WorkspaceRoot))
        {
            request = request with { Module = "." };
        }
        IJvmBuildAdapter adapter = adapters.FirstOrDefault(candidate => candidate.BuildSystem == snapshot.BuildSystem && candidate.CanBuild(request.WorkspaceRoot))
            ?? throw new FileNotFoundException($"No {snapshot.BuildSystem} wrapper was found in '{request.WorkspaceRoot}'.");
        JvmBuildInvocation invocation = new(snapshot, request, wholeProject) { Now = now, Starting = starting };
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
            // Trust may have been taken back while it waited, or the project read again.
            invocation.Check(cancellationToken);
            return await adapter.RunAsync(runner, invocation, output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>A request with what it is of: as it was made, else by its names, of which each has to mean one module.</summary>
    private static JvmBuildRequest Resolved(WorkspaceSnapshot snapshot, JvmBuildRequest request)
    {
        if (request.Targets.Count > 0 || request.Module is "" or "." || request.Module == ":" && snapshot.BuildSystem == JvmBuildSystem.Maven) return request;
        JvmTarget[] named = [.. (snapshot.BuildSystem == JvmBuildSystem.Maven ? request.Module.Split(',') : [request.Module]).Select(name => JvmTarget.To(snapshot, name))];
        // The tool is given its own name of each, whatever an older configuration calls it.
        return request with { Module = string.Join(',', named.Select(target => target.Selector)), Targets = named };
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
    public async Task<IReadOnlyList<string>> DiscoverGradleTasksAsync(WorkspaceSnapshot snapshot, CancellationToken cancellationToken = default,
        Func<WorkspaceSnapshot?>? now = null, JvmOwnerKey? owner = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ProcessResult result = await RunAsync(snapshot, new JvmBuildRequest(snapshot.Root, ".", ":tasks", ["--all", "--quiet"]) { Owner = owner },
            cancellationToken: cancellationToken, now: now).ConfigureAwait(false);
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
