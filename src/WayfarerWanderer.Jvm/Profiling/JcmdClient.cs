using System.ComponentModel;
using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A JVM running on this machine as <c>jcmd -l</c> lists it: its main class (or the jar it was started from), and
/// the program's arguments with what looks like a secret taken out (<see cref="CommandLineSecrets"/>).</summary>
public sealed record LocalJvmProcess(int Pid, string MainClass, string DisplayArgs);

/// <summary>Flight Recorder in another JVM of this machine, through a JDK's <c>jcmd</c>. <c>jcmd</c> ends with 0 whether or
/// not the JVM did what it was told, so each answer is read: what is not the words of success is a
/// <see cref="ProfilerFailure"/> that says what the person can do.</summary>
public sealed class JcmdClient(string executable, IChildProcessRunner? runner = null)
{
    /// <summary>How long the running JVMs have to be listed.</summary>
    internal TimeSpan ListLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a JVM has to start, dump or stop a recording.</summary>
    internal TimeSpan CommandLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a JVM has to write its whole heap to a file, which takes as long as the heap is large.</summary>
    internal TimeSpan HeapDumpLimit { get; init; } = TimeSpan.FromMinutes(10);

    private readonly IChildProcessRunner runner = runner ?? new ChildProcessRunner();

    public string Executable { get; } = executable;

    /// <summary>The <c>jcmd</c> of the first of these JDK homes that has one.</summary>
    /// <exception cref="ProfilerFailure">None has: each is a JRE, or is gone.</exception>
    public static JcmdClient Locate(IEnumerable<string?> homes, IChildProcessRunner? runner = null)
    {
        ArgumentNullException.ThrowIfNull(homes);
        foreach (string? home in homes)
        {
            if (!string.IsNullOrWhiteSpace(home)
                && Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "jcmd.exe" : "jcmd") is var tool && File.Exists(tool))
            {
                return new JcmdClient(tool, runner);
            }
        }
        throw new ProfilerFailure("Profiling a running program needs jcmd, which comes with a JDK and not with a JRE. "
            + "No JDK found here has it: install a JDK, or choose one in Project Structure.");
    }

    /// <summary>The <c>jcmd</c> to use for a project: its module's JDKs' first, then the tooling JDK's and any other's.</summary>
    public static JcmdClient Locate(WorkspaceSnapshot? snapshot, JvmModuleKey? module = null, JdkEnvironment? environment = null)
    {
        IEnumerable<JvmModule> modules = snapshot is null ? []
            : module is not null && snapshot.Module(module) is { } named ? snapshot.Modules.Prepend(named) : snapshot.Modules;
        return Locate(modules.SelectMany(m => new[] { m.RuntimeToolchain.Home, m.CompileToolchain.Home, m.ImportToolchain.Home })
            .Append(snapshot?.ToolingToolchain.Home)
            .Concat((environment ?? JdkEnvironment.Current).ToolingJvms().Select(jvm => jvm.Home)));
    }

    /// <summary>The JVMs running as this user, jcmd's own left out.</summary>
    public async Task<IReadOnlyList<LocalJvmProcess>> ListLocalJvmsAsync(CancellationToken cancel = default)
    {
        ProcessResult listed = await RunAsync(["-l"], ListLimit, cancel).ConfigureAwait(false);
        if (listed.ExitCode != 0)
        {
            throw new ProfilerFailure($"The running Java programs could not be listed (jcmd exited with code {listed.ExitCode}).");
        }
        return ParseList(listed.Output.Where(line => line.Stream == ProcessOutputStream.StandardOutput).Select(line => line.Line));
    }

    /// <summary>What <c>jcmd -l</c> printed, a line a JVM: its process id, its main class or jar, and its arguments.</summary>
    public static IReadOnlyList<LocalJvmProcess> ParseList(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        List<LocalJvmProcess> found = [];
        foreach (string line in lines)
        {
            string[] parts = line.Trim().Split(' ', 3, StringSplitOptions.TrimEntries);
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            {
                continue;
            }
            // A JVM that does not say what it runs has its id alone.
            string main = parts.Length > 1 ? parts[1] : "";
            if (main is "sun.tools.jcmd.JCmd" or "jdk.jcmd/sun.tools.jcmd.JCmd")
            {
                continue;
            }
            found.Add(new LocalJvmProcess(pid, main.Length == 0 ? "Unknown" : CommandLineSecrets.Redact(main),
                parts.Length > 2 ? CommandLineSecrets.Redact(parts[2]) : ""));
        }
        return found;
    }

    /// <summary>Starts a recording named <paramref name="name"/> with a settings file. Ended before it answered, or failing,
    /// it may have begun all the same.</summary>
    public async Task StartRecordingAsync(int pid, string name, string settings, CancellationToken cancel = default)
    {
        Check(pid, name);
        await TellAsync(pid, ["JFR.start", "name=" + name, "settings=" + JfrOptions.CommandValue(settings)],
            "Started recording", "The recording could not be started", cancel).ConfigureAwait(false);
    }

    /// <summary>Writes what a recording holds to <paramref name="file"/>, and records on.</summary>
    public async Task DumpRecordingAsync(int pid, string name, string file, CancellationToken cancel = default)
    {
        Check(pid, name);
        const string failed = "The snapshot could not be written";
        await TellAsync(pid, ["JFR.dump", "name=" + name, "filename=" + JfrOptions.CommandValue(file)], "Dumped recording", failed, cancel).ConfigureAwait(false);
        if (new FileInfo(file) is not { Exists: true, Length: > 0 })
        {
            throw new ProfilerFailure($"{failed}: the program said it wrote '{file}', which is not there.");
        }
    }

    /// <summary>Stops a recording. One given a file when it was started is written to it by the program first.</summary>
    public async Task StopRecordingAsync(int pid, string name, CancellationToken cancel = default)
    {
        Check(pid, name);
        await TellAsync(pid, ["JFR.stop", "name=" + name], "Stopped recording", "The recording could not be stopped", cancel).ConfigureAwait(false);
    }

    /// <summary>Whether a JVM has the recording named <paramref name="name"/>, which no other JVM has: it is then the one the
    /// recording was asked of, whoever has its process id now.</summary>
    /// <exception cref="ProfilerFailure">It did not answer.</exception>
    public async Task<bool> HasRecordingAsync(int pid, string name, CancellationToken cancel = default)
    {
        Check(pid, name);
        ProcessResult told = await RunAsync([pid.ToString(CultureInfo.InvariantCulture), "JFR.check", "name=" + name], CommandLimit, cancel).ConfigureAwait(false);
        return told.ExitCode == 0 && told.Output.Any(line => line.Stream == ProcessOutputStream.StandardOutput
            && line.Line.StartsWith("Recording ", StringComparison.Ordinal)
            && line.Line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("name=" + name));
    }

    /// <summary>Has a JVM write its live heap to <paramref name="path"/>, a file that is not there yet. The JVM collects all its
    /// garbage and stands still until the file is written. Ended before it answered, it may still be writing.</summary>
    /// <exception cref="ProfilerFailure">It did not, and why.</exception>
    public async Task HeapDumpAsync(int pid, string path, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        const string failed = "The memory snapshot could not be taken";
        ProcessResult told = await RunAsync([pid.ToString(CultureInfo.InvariantCulture), "GC.heap_dump", JfrOptions.CommandArgument(path)], HeapDumpLimit, cancel).ConfigureAwait(false);
        string said = string.Join('\n', told.Output.Select(line => line.Line));
        if (told.ExitCode != 0 || !said.Contains("Heap dump file created", StringComparison.Ordinal))
        {
            string why = said.Contains("Unknown diagnostic command", StringComparison.OrdinalIgnoreCase) ? $"The Java runtime of process {pid} cannot write heap dumps."
                : said.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) || said.Contains("not enough space", StringComparison.OrdinalIgnoreCase)
                    ? $"There is not enough free space on the disk for '{path}'."
                : WhyNot(pid, said) ?? Said(told);
            throw new ProfilerFailure($"{failed}. {why}".TrimEnd());
        }
        if (new FileInfo(path) is not { Exists: true, Length: > 0 })
        {
            throw new ProfilerFailure($"{failed}: the program said it wrote '{path}', which is not there.");
        }
    }

    /// <summary>jcmd takes the id 0 for every JVM of the machine, and a name is a word of its command.</summary>
    private static void Check(int pid, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pid);
        if (!JvmRecordingLifecycle.IsName(name))
        {
            throw new ArgumentException($"'{name}' is no recording of Wayfarer Wanderer's.", nameof(name));
        }
    }

    private async Task TellAsync(int pid, string[] command, string done, string failed, CancellationToken cancel)
    {
        ProcessResult told = await RunAsync([pid.ToString(CultureInfo.InvariantCulture), .. command], CommandLimit, cancel).ConfigureAwait(false);
        if (told.ExitCode != 0 || !told.Output.Any(line => line.Line.Contains(done, StringComparison.Ordinal)))
        {
            throw new ProfilerFailure($"{failed}. {WhyNot(pid, string.Join('\n', told.Output.Select(line => line.Line))) ?? Said(told)}".TrimEnd());
        }
    }

    /// <summary>Why a JVM did not do what jcmd asked, where the answer is one known.</summary>
    internal static string? WhyNot(int pid, string said)
    {
        bool Says(params string[] any) => any.Any(words => said.Contains(words, StringComparison.OrdinalIgnoreCase));
        return Says("non existent JVM pid", "No such process", "Connection refused") ? $"Process {pid} has ended."
            : Says("jdk.jfr not found", "Flight Recorder can not be enabled", "Unknown diagnostic command", "FlightRecorder not supported")
                ? $"The Java runtime of process {pid} has no Flight Recorder (the jdk.jfr module). Run the program on a full JDK, 11 or later."
            : Says("AttachNotSupportedException", "does not support the attach mechanism", "Unable to open socket file", "not responding",
                "Operation not permitted", "Permission denied", "Access is denied", "Insufficient memory or insufficient privileges")
                ? $"Process {pid} does not let other programs attach. It may run as another user, be held by a debugger, or have been started with -XX:+DisableAttachMechanism."
            : Says("No recordings to dump", "Could not find recording", "Could not stop recording")
                ? "Its recording is no longer there: something else stopped it."
            : null;
    }

    /// <summary>The last of what jcmd said, without the process id it begins with and a failure's Java stack.</summary>
    private static string Said(ProcessResult result) => CommandLineSecrets.Redact(string.Join(' ', result.Output
        .Select(line => line.Line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith("at ", StringComparison.Ordinal) && !line.TrimEnd(':').All(char.IsAsciiDigit))
        .TakeLast(3)));

    private async Task<ProcessResult> RunAsync(string[] arguments, TimeSpan limit, CancellationToken cancel)
    {
        using CancellationTokenSource timed = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timed.CancelAfter(limit);
        try
        {
            return await runner.RunAsync(ChildProcesses.Command(Executable, arguments), cancellationToken: timed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancel.IsCancellationRequested)
        {
            throw new ProfilerFailure("The program did not answer jcmd in time. A debugger may be holding it paused.", error);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new ProfilerFailure($"'{Executable}' did not start. {error.Message}", error);
        }
    }
}
