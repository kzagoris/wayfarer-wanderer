using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>How much a recording samples.</summary>
public enum JvmProfilingPreset
{
    Default,
    HighDetail,
}

/// <summary>The recording settings shipped beside the application.</summary>
public static class JvmProfilingPresets
{
    public static string Label(JvmProfilingPreset preset) => preset == JvmProfilingPreset.HighDetail ? "High detail" : "Default";

    /// <summary>The preset's <c>.jfc</c> file.</summary>
    public static string Settings(JvmProfilingPreset preset) => Settings(preset, AppContext.BaseDirectory);

    internal static string Settings(JvmProfilingPreset preset, string application)
    {
        string path = Path.Combine(application, "Profiling", preset == JvmProfilingPreset.HighDetail ? "wayfarer-high-detail.jfc" : "wayfarer-default.jfc");
        return File.Exists(path) ? path : throw new ProfilerFailure($"The profiler's recording settings are missing: '{path}'. Install Wayfarer Wanderer again.");
    }
}

/// <summary>Flight Recorder's two option syntaxes: <c>-XX:StartFlightRecording</c> parts its options with commas, and jcmd's
/// commands theirs with spaces. Both take quotes off a value again, and neither has a way to write one that holds both
/// kinds.</summary>
internal static class JfrOptions
{
    /// <summary>A path as a value in <c>-XX:StartFlightRecording</c>, which a comma would end. On Windows a build tool's Java starts
    /// the program with the option in double quotes for its spaces, and does not escape those it holds: the first would end it.</summary>
    public static string StartupValue(string path) => Value(path, ',', preferred: OperatingSystem.IsWindows() ? '\'' : '"');

    /// <summary>A path as a value in a jcmd command, which a space would end. jcmd runs each line it is given as a command of
    /// its own, in quotes or not.</summary>
    public static string CommandValue(string path) => Value(path, ' ');

    /// <summary>A path as an argument of a jcmd command that takes it without a name, where an equals sign would end one.</summary>
    public static string CommandArgument(string path) => Value(path, '=', "The Java runtime");

    private static string Value(string path, char delimiter, string who = "Flight Recorder", char preferred = '"')
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Any(char.IsControl))
        {
            throw new ProfilerFailure($"{who} cannot use a path that holds a line break or another control character: "
                + string.Concat(path.Select(c => char.IsControl(c) ? '?' : c)));
        }
        // A value quoted that need not be is the same value.
        if (!path.Any(c => c == delimiter || char.IsWhiteSpace(c) || c is ',' or '"' or '\''))
        {
            return path;
        }
        char other = preferred == '"' ? '\'' : '"';
        char quote = !path.Contains(preferred) ? preferred : !path.Contains(other) ? other
            : throw new ProfilerFailure($"{who} cannot use a path that holds both kinds of quotes: {path}");
        // A quote after a backslash does not end the value.
        return path[^1] != '\\' ? $"{quote}{path}{quote}"
            : throw new ProfilerFailure($"{who} cannot use a path that ends in a backslash: {path}");
    }
}

/// <summary>A recording Wayfarer asks a JVM for: its unique name, its settings, and the file the JVM writes as it ends.</summary>
public sealed record JvmProfilingRecording(string Id, string Target, JvmProfilingPreset Preset, string StateRoot, string Path, string Settings)
{
    /// <summary>What <c>jcmd</c> calls the recording.</summary>
    public string Name => JvmRecordingLifecycle.Name(Id);

    /// <summary>A recording of <paramref name="target"/> (a class, or a test), its file among those Wayfarer keeps for the
    /// project (<see cref="Snapshots"/>). The file is registered once it has been written.</summary>
    public static JvmProfilingRecording New(string stateRoot, string target, JvmProfilingPreset preset)
    {
        string id = Guid.NewGuid().ToString("N")[..12];
        return new JvmProfilingRecording(id, target, preset, stateRoot, Snapshots.NewRecording(stateRoot, FileName(target, id, 0)), JvmProfilingPresets.Settings(preset));
    }

    /// <summary>The JVM option that records from the program's start, and writes the recording as the program ends.</summary>
    public string JvmArgument =>
        $"-XX:StartFlightRecording=name={Name},filename={JfrOptions.StartupValue(Path)},settings={JfrOptions.StartupValue(Settings)},dumponexit=true";

    /// <summary>Keeps Flight Recorder's notices as it starts out of the program's own output; its errors still show.</summary>
    internal const string Quiet = "-Xlog:jfr*=error";

    /// <summary>A file name that says what was recorded and when, and that no other recording has.</summary>
    internal static string FileName(string target, string id, int number)
    {
        string named = new([.. target.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);
        named = named.Trim('-', '.');
        named = named.Length == 0 ? "recording" : named.Length > 60 ? named[..60] : named;
        string when = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return number == 0 ? $"{named}-{when}-{id[..6]}" : string.Create(CultureInfo.InvariantCulture, $"{named}-{when}-{id[..6]}-{number}");
    }
}

/// <summary>How the JVM a build tool starts says which process it is. The wrapper's process is not the program's, and the
/// program is no child of it either where a Gradle daemon starts it: so the JVM itself is asked to open a log named for its
/// own process id, in a folder made for this one launch that only this user may write to.</summary>
public sealed class JvmPidHandoff
{
    private const string Prefix = "pid-";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    /// <summary>How long after its build tool ended a JVM may still say which it is: a Gradle daemon told to give up may
    /// have been starting it.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(1);

    /// <summary>How far apart the system's clock and a process's start are taken to be.</summary>
    private static readonly TimeSpan Drift = TimeSpan.FromSeconds(5);

    private readonly string folder;
    private readonly DateTime made = DateTime.UtcNow;

    private JvmPidHandoff(string folder) => this.folder = folder;

    public static JvmPidHandoff New(JvmProfilingRecording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        string pids = Path.Combine(Path.GetFullPath(recording.StateRoot), "profiler", "pids");
        string folder = Path.Combine(pids, recording.Id);
        if (folder.Any(c => c == '"' || char.IsControl(c)))
        {
            throw new ProfilerFailure($"A Java program cannot log to a folder whose path holds a quote or a line break: {folder}");
        }
        UserTemporary.Own(pids);
        if (Path.Exists(folder))
        {
            throw new ProfilerFailure($"'{folder}' was there before the program it is for.");
        }
        return new JvmPidHandoff(UserTemporary.Own(folder));
    }

    /// <summary>The JVM options. Flight Recorder's notices as it starts are kept out of the output too, which a test's JVM
    /// uses to talk to the build tool; its errors still show. A colon ends the file's name but in quotes, which a build tool's Java
    /// does not escape on Windows (<see cref="JfrOptions.StartupValue"/>); there only a drive has one, and the JVM knows a drive.</summary>
    public IReadOnlyList<string> JvmArguments => [JvmProfilingRecording.Quiet, "-Xlog:jfr*=error:file=" + (OperatingSystem.IsWindows() ? Log : $"\"{Log}\"")];

    private string Log => Path.Combine(folder, Prefix + "%p");

    /// <summary>The program's process id once its JVM has started; null where <paramref name="ended"/> came first.</summary>
    /// <exception cref="ProfilerFailure">More than one JVM was started with the recording's options.</exception>
    public async Task<int?> WaitAsync(Task ended, CancellationToken cancel)
    {
        Stopwatch? since = null;
        while (true)
        {
            if (ended.IsCompleted)
            {
                since ??= Stopwatch.StartNew();
            }
            bool last = since?.Elapsed >= Late;
            if (Seen() is { Count: > 0 } seen)
            {
                return seen.Count == 1 ? seen[0] : throw new ProfilerFailure(Several(seen));
            }
            if (last)
            {
                return null;
            }
            await Task.Delay(Pause, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>The process ids of every JVM that was started with the options, whether or not it still runs. What is no
    /// process id is none.</summary>
    internal IReadOnlyList<int> Seen()
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFiles(Prefix + "*")
                .Select(file => int.TryParse(file.Name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ? pid : 0)
                .Where(pid => pid > 0)
                .Distinct()
                .Order()];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Whether a process began when the JVM of this id can have: after the launch, and before it said its id. A
    /// process that did not was given the id since.</summary>
    internal bool Began(int pid, DateTime start)
    {
        FileInfo said = new(Path.Combine(folder, Prefix + pid.ToString(CultureInfo.InvariantCulture)));
        DateTime began = start.ToUniversalTime();
        return began >= made - Drift && (!said.Exists || began <= said.LastWriteTimeUtc + Drift);
    }

    internal static string Several(IReadOnlyList<int> pids) =>
        $"The build started {pids.Count} JVMs for the one recording (processes {string.Join(", ", pids)}), which would write over each other's. "
        + "Profile a test that the build runs once, in one JVM.";

    /// <summary>Takes the folder away, once the program has ended.</summary>
    public void Delete()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>A profiled program ready to start. <see cref="Handoff"/> is how to learn its JVM's process id, null where the
/// process started is the JVM itself.</summary>
public sealed record JvmProfilingPlan(ProcessStartInfo Start, JvmPidHandoff? Handoff);

/// <summary>What Profile starts: the command Run would, with the recording's options given to the program's own JVM. The
/// configuration is never changed for it, since VM options of its own change how it is launched
/// (<see cref="WrapperJvmLaunchAdapter.LaunchesDirectly"/>), and no environment variable is set, which a build tool's
/// daemon and every other JVM it starts would take too.</summary>
public static class JvmProfilingLaunch
{
    /// <summary>Why a configuration cannot be profiled, or null.</summary>
    public static string? WhyNot(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(configuration);
        (JvmTarget? target, string? whyNot) = JvmTarget.ForLaunch(snapshot, configuration);
        return target is null ? whyNot!.TrimEnd('.') : WhyNot(target, configuration);
    }

    /// <summary>Why what a configuration was resolved to cannot be profiled, or null.</summary>
    public static string? WhyNot(JvmTarget target, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        if (JvmLaunch.IsDirect(target, configuration))
        {
            return null;
        }
        if (configuration.BuildTask.Length > 0)
        {
            return $"The build task '{configuration.BuildTask}' starts the program itself, so it cannot be profiled. Clear the task, or run it and use Attach Profiler";
        }
        return target.Snapshot.BuildSystem == JvmBuildSystem.Gradle ? null : $"{target.Snapshot.BuildSystem} cannot run '{configuration.MainClass}' with the profiler";
    }

    /// <summary>Why the tests a selector names cannot be profiled, or null. One class or method runs in one JVM, whose
    /// recording is then the test's; a package or a module may take one JVM each.</summary>
    public static string? WhyNotTests(TestSelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.BuildSystem is not (JvmBuildSystem.Maven or JvmBuildSystem.Gradle) ? "IntelliJ projects have no Maven or Gradle JUnit runner"
            : selector.Scope is not (TestSelectorScope.Class or TestSelectorScope.Method) ? "Choose one test class or method to profile"
            : null;
    }

    /// <summary>Why a project's tests cannot be profiled as one recording, or null: <see cref="WhyNotTests(TestSelector)"/>,
    /// and for Maven what would give the recording no JVM or more than one. What only Maven can tell is found out as it
    /// runs (<see cref="JvmProfilingSession.Problem"/>).</summary>
    public static string? WhyNotTests(WorkspaceSnapshot snapshot, TestSelector selector)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string? refused = WhyNotTests(selector) ?? JvmTarget.ForTests(snapshot, selector).WhyNot?.TrimEnd('.');
        if (refused is not null || selector.BuildSystem != JvmBuildSystem.Maven)
        {
            return refused;
        }
        // Maven runs the tests of the modules it makes the chosen one from too, with the same filter and options.
        return AlsoTested(snapshot, selector) is { } twice
                ? $"Maven would run {selector.ClassName} of module '{twice.Name}' too, whose JVM would write to the same recording"
            : JvmTarget.Named(snapshot, selector.Module).Module is { } module && TestsInMaven(snapshot.Root, module)
                ? $"The tests of '{module.Name}' run inside Maven's own JVM (Surefire's forkCount is 0 in its POM), which is not profiled. Set forkCount to 1"
            : null;
    }

    /// <summary>A module that Maven makes for the chosen one and that has a test class of the same name.</summary>
    private static JvmModule? AlsoTested(WorkspaceSnapshot snapshot, TestSelector selector)
    {
        JvmModule? chosen = JvmTarget.Named(snapshot, selector.Module).Module;
        HashSet<JvmModuleKey> made = [];
        if (chosen is null || PathNames.Same(chosen.Root, snapshot.Root))
        {
            // The root's own run takes in every module.
            made.UnionWith(snapshot.Modules.Select(module => module.Key));
        }
        else
        {
            Queue<JvmModule> rest = new([chosen]);
            while (rest.TryDequeue(out JvmModule? module))
            {
                foreach (JvmSibling sibling in module.Siblings)
                {
                    if (sibling.Target is { } used && made.Add(used) && snapshot.Module(used) is { } next)
                    {
                        rest.Enqueue(next);
                    }
                }
            }
        }
        string path = Path.Combine(selector.ClassName.Split('$')[0].Split('.'));
        return snapshot.Modules.FirstOrDefault(module => module.Key != chosen?.Key && made.Contains(module.Key)
            && module.SourceRoots.Any(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin
                && (File.Exists(Path.Combine(root.Path, path + ".java")) || File.Exists(Path.Combine(root.Path, path + ".kt")))));
    }

    /// <summary>Whether the nearest POM that says how Surefire starts a module's tests has it start none. One that says it with
    /// a property takes ours.</summary>
    internal static bool TestsInMaven(string root, JvmModule module)
    {
        string? folder = Path.GetFullPath(module.Root);
        while (folder is not null && (PathNames.Same(folder, root) || PathNames.IsUnder(folder, root)))
        {
            if (Forks(Path.Combine(folder, "pom.xml")) is { } forks)
            {
                return forks is "0" or "never";
            }
            folder = Path.GetDirectoryName(folder);
        }
        return false;
    }

    private static string? Forks(string pom)
    {
        try
        {
            if (!File.Exists(pom))
            {
                return null;
            }
            using XmlReader reader = XmlReader.Create(pom, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            static IEnumerable<XElement> Named(IEnumerable<XElement> of, string name) => of.Elements().Where(element => element.Name.LocalName == name);
            XElement[] build = [.. Named(XDocument.Load(reader).Elements(), "build")];
            return Named(build, "plugins").Concat(Named(Named(build, "pluginManagement"), "plugins")).Elements()
                .Where(plugin => Named([plugin], "artifactId").Any(id => id.Value.Trim() == "maven-surefire-plugin"))
                .SelectMany(plugin => Named([plugin], "configuration").Concat(Named(Named(Named([plugin], "executions"), "execution"), "configuration")))
                .SelectMany(configuration => Named([configuration], "forkCount").Concat(Named([configuration], "forkMode")))
                .Select(element => element.Value.Trim())
                .FirstOrDefault();
        }
        catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Compiles what the program needs where it is launched directly, and makes its command.</summary>
    /// <param name="uiInspectorAgent">The UI inspector's <c>-javaagent</c> option, as Run adds it.</param>
    public static async Task<JvmProfilingPlan> PrepareAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration,
        JvmProfilingRecording recording, string? uiInspectorAgent = null, Action<ProcessOutput>? output = null,
        JvmBuild? build = null, CancellationToken cancel = default)
    {
        (JvmTarget? target, string? whyNot) = await JvmTarget.ForLaunchAsync(snapshot, configuration, cancel).ConfigureAwait(false);
        return target is null ? throw new ProfilerFailure(whyNot!)
            : await PrepareAsync(target, configuration, recording, uiInspectorAgent, output, build, null, cancel).ConfigureAwait(false);
    }

    /// <summary>As the other, of what the configuration was resolved to. Who starts it asks once more whether it may (<see cref="JvmLaunch.Ready"/>).</summary>
    public static async Task<JvmProfilingPlan> PrepareAsync(JvmTarget target, JvmLaunchConfiguration configuration, JvmProfilingRecording recording,
        string? uiInspectorAgent, Action<ProcessOutput>? output, JvmBuild? build, Func<WorkspaceSnapshot?>? now, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(recording);
        if (WhyNot(target, configuration) is { } why)
        {
            throw new ProfilerFailure(why + ".");
        }
        if (JvmLaunch.IsDirect(target, configuration))
        {
            ProcessStartInfo java = await DirectJvmLaunchAdapter.ResolvedCommandAsync(target, configuration, cancel, build, output, now).ConfigureAwait(false);
            return new JvmProfilingPlan(WithRecording(java, recording, uiInspectorAgent), null);
        }
        if (WhyNoRecorder(target.Of.RuntimeToolchain.Home) is { } lacking)
        {
            throw new ProfilerFailure(lacking);
        }
        JvmPidHandoff handoff = JvmPidHandoff.New(recording);
        try
        {
            List<string> options = [.. handoff.JvmArguments, recording.JvmArgument];
            if (!string.IsNullOrWhiteSpace(uiInspectorAgent))
            {
                options.Add(uiInspectorAgent);
            }
            return new JvmProfilingPlan(WrapperJvmLaunchAdapter.GradleRun(target, configuration, options), handoff);
        }
        catch
        {
            handoff.Delete();
            throw;
        }
    }

    /// <summary>A <c>java</c> command that records: the recording's options first, the UI inspector's after them.</summary>
    internal static ProcessStartInfo WithRecording(ProcessStartInfo java, JvmProfilingRecording recording, string? uiInspectorAgent)
    {
        if (WhyNoRecorder(Path.GetDirectoryName(Path.GetDirectoryName(java.FileName))) is { } lacking)
        {
            throw new ProfilerFailure(lacking);
        }
        java.ArgumentList.Insert(0, recording.JvmArgument);
        java.ArgumentList.Insert(1, JvmProfilingRecording.Quiet);
        if (!string.IsNullOrWhiteSpace(uiInspectorAgent) && JvmUiInspector.SupportsJavaExecutable(java.FileName))
        {
            java.ArgumentList.Insert(2, uiInspectorAgent);
        }
        return java;
    }

    /// <summary>Why a Java home cannot record, or null where it can or does not say.</summary>
    internal static string? WhyNoRecorder(string? home)
    {
        if (string.IsNullOrWhiteSpace(home))
        {
            return null;
        }
        if (JdkRelease.FeatureAt(home) is { } feature and < 11)
        {
            return $"Profiling needs Java 11 or later, and the program runs on Java {feature} ('{home}').";
        }
        try
        {
            string release = Path.Combine(home, "release");
            string? modules = File.Exists(release) ? File.ReadLines(release).FirstOrDefault(line => line.StartsWith("MODULES=", StringComparison.Ordinal)) : null;
            return modules is null || modules["MODULES=".Length..].Trim('"').Split(' ').Contains("jdk.jfr") ? null
                : $"The Java runtime in '{home}' has no Flight Recorder (the jdk.jfr module). Choose a full JDK for the program.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
