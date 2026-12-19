using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>Reads a <c>.jfr</c> by running <c>JfrReader</c>, compiled from the shipped source with a JDK's <c>javac</c> and
/// cached by the source's hash. What the reader writes is taken in as it comes (<see cref="JfrProtocol"/>), inside
/// <see cref="ProfilingBudgets"/>; the reader's process is ended when the read is cancelled or refused.</summary>
public sealed class JfrSnapshotReader
{
    private const int ErrorLines = 8;
    private const int ErrorLineLength = 400;

    private static readonly SemaphoreSlim BuildGate = new(1, 1);

    private readonly ToolingJvm? jdk;
    private readonly JfrReadLimits limits;
    private readonly Func<IEnumerable<ToolingJvm>> others;
    private readonly string cacheRoot;

    public JfrSnapshotReader(ToolingJvm? jdk = null)
        : this(jdk, JfrReadLimits.Default, null, null)
    {
    }

    /// <summary>A reader with limits, other JDKs to look for <c>javac</c> in, and a cache folder of its own, for a test.</summary>
    internal JfrSnapshotReader(ToolingJvm? jdk, JfrReadLimits limits, Func<IEnumerable<ToolingJvm>>? others, string? cacheRoot)
    {
        this.jdk = jdk;
        this.limits = limits;
        this.others = others ?? (() => JdkEnvironment.Current.ToolingJvms());
        this.cacheRoot = cacheRoot ?? (Environment.GetEnvironmentVariable("WAYFARER_SETTINGS") is { Length: > 0 } state && Path.IsPathFullyQualified(state)
            ? Path.Combine(state, "jfr-reader")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "jfr-reader"));
    }

    /// <summary>Reads <paramref name="path"/> with the tooling JDK.</summary>
    public static Task<JvmProfileSnapshot> ReadAsync(string path, CancellationToken cancel = default) =>
        new JfrSnapshotReader().ReadFileAsync(path, cancel);

    /// <summary>Reads <paramref name="path"/>. A recording larger than <see cref="ProfilingBudgets.MaxJfrFileBytes"/> is refused.
    /// A file that yields no event raises <see cref="ProfilerFileMisread"/>.</summary>
    public async Task<JvmProfileSnapshot> ReadFileAsync(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancel.ThrowIfCancellationRequested();
        FileInfo file = new(path);
        if (!file.Exists)
        {
            throw new ProfilerFileMisread($"No recording at '{path}'.");
        }
        if (!ProfilingBudgets.FitsJfrFile(file.Length))
        {
            throw new ProfilerFailure("This recording is larger than 1 GB, which is as much as the profiler reads.");
        }
        ToolingJvm tooling;
        try
        {
            tooling = jdk ?? JdkEnvironment.Current.FindTooling();
        }
        catch (ToolingJvmMissingException error)
        {
            throw new ProfilerFailure("No JDK was found to read the recording.", error);
        }
        string classes = await EnsureClassesAsync(tooling, cancel).ConfigureAwait(false);
        string Said(long limit) => limit.ToString(CultureInfo.InvariantCulture);
        ProcessStartInfo start = ChildProcesses.Command(Tool(tooling, "java"),
        [
            "--add-modules", "jdk.jfr", "-cp", classes, "JfrReader", file.FullName,
            Said(limits.Frames), Said(limits.Stacks), Said(limits.StackFrames), Said(limits.Samples), Said(limits.Rows), Said(limits.Strings), Said(limits.Bytes),
        ], classes);
        JfrProtocol protocol = new(file.FullName, limits);
        await RunAsync(start, protocol, cancel).ConfigureAwait(false);
        return JvmProfileSnapshot.From(protocol.Finish(cancel, JfrChunks.Read(file.FullName, cancel)), cancel);
    }

    /// <summary>Runs the reader and gives <paramref name="protocol"/> its output as it comes. However this ends, the process
    /// has ended with what it started, and its pipes are closed.</summary>
    internal static async Task RunAsync(ProcessStartInfo start, JfrProtocol protocol, CancellationToken cancel)
    {
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        using Process process = await StartAsync(start, "The recording could not be read").ConfigureAwait(false);
        ChildProcesses.HoldFamily(process);
        Queue<string> errors = new();
        Task heard = ChildProcesses.Hear(process, errors: line =>
        {
            lock (errors)
            {
                if (errors.Count == ErrorLines)
                {
                    errors.Dequeue();
                }
                errors.Enqueue(line);
            }
        }, longest: ErrorLineLength);
        using TextReader output = ChildProcesses.Output(process);
        bool finished = false;
        try
        {
            // Ending the process ends its pipe, so a read that waits for it comes back whatever the platform's reader does.
            using (cancel.Register(() => ChildProcesses.Kill(process)))
            {
                await protocol.ReadAsync(output, cancel).ConfigureAwait(false);
                await process.WaitForExitAsync(cancel).ConfigureAwait(false);
            }
            finished = true;
        }
        catch (Exception error) when (cancel.IsCancellationRequested && error is not OperationCanceledException)
        {
            throw new OperationCanceledException(cancel);
        }
        finally
        {
            if (!finished)
            {
                ChildProcesses.Kill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            await heard.ConfigureAwait(false);
        }
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string said;
            lock (errors)
            {
                said = string.Join(' ', errors).Trim();
            }
            throw new ProfilerFileMisread(said.Length == 0 ? "The recording could not be read." : "The recording could not be read. " + said);
        }
    }

    /// <summary>The JDK whose <c>javac</c> builds the reader: the tooling JDK where it has one, else the newest other that
    /// does. A home may hold a <c>java</c> and no compiler (a JRE).</summary>
    internal static string FindJavac(ToolingJvm tooling, IEnumerable<ToolingJvm> others)
    {
        foreach (ToolingJvm jvm in others.Where(jvm => jvm.Feature >= JdkEnvironment.Minimum).OrderByDescending(jvm => jvm.Feature).Prepend(tooling))
        {
            string javac = Tool(jvm, "javac");
            if (File.Exists(javac))
            {
                return javac;
            }
        }
        throw new ProfilerFailure($"Reading a recording needs a JDK {JdkEnvironment.Minimum} or later with javac. '{tooling.Home}' has no compiler, and no other JDK was found. "
            + "Install a JDK, or choose one in Settings.");
    }

    private static string Tool(ToolingJvm jvm, string name) => Path.Combine(jvm.Home, "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static async Task<Process> StartAsync(ProcessStartInfo start, string failed)
    {
        try
        {
            return await ChildProcesses.StartAsync(start).ConfigureAwait(false);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new ProfilerFailure($"{failed}: '{start.FileName}' did not start. {error.Message}", error);
        }
    }

    internal async Task<string> EnsureClassesAsync(ToolingJvm tooling, CancellationToken cancel)
    {
        string source = SourcePath();
        string content = await File.ReadAllTextAsync(source, cancel).ConfigureAwait(false);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16];
        string classes = Path.Combine(cacheRoot, hash);
        string built = Path.Combine(classes, "JfrReader.class");
        if (File.Exists(built))
        {
            return classes;
        }
        await BuildGate.WaitAsync(cancel).ConfigureAwait(false);
        string? staged = null;
        try
        {
            if (File.Exists(built))
            {
                return classes;
            }
            string javac = FindJavac(tooling, others());
            staged = Path.Combine(cacheRoot, hash + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staged);
            ProcessResult compiled;
            try
            {
                compiled = await new ChildProcessRunner().RunAsync(
                    ChildProcesses.Command(javac, ["--release", "21", "--add-modules", "jdk.jfr", "-encoding", "UTF-8", "-nowarn", "-d", staged, source], staged),
                    cancellationToken: cancel).ConfigureAwait(false);
            }
            catch (Win32Exception error)
            {
                throw new ProfilerFailure($"The JFR reader could not be compiled: '{javac}' did not start. {error.Message}", error);
            }
            if (compiled.ExitCode != 0)
            {
                throw new ProfilerFailure("The JFR reader could not be compiled. " + string.Join(' ', compiled.Output.TakeLast(ErrorLines).Select(line => line.Line)).Trim());
            }
            try
            {
                Directory.Move(staged, classes);
                staged = null;
            }
            catch (IOException) when (File.Exists(built))
            {
            }
            return classes;
        }
        finally
        {
            BuildGate.Release();
            if (staged is not null)
            {
                try
                {
                    Directory.Delete(staged, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static string SourcePath()
    {
        foreach (string? root in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(JfrSnapshotReader).Assembly.Location) })
        {
            if (!string.IsNullOrEmpty(root) && Path.Combine(root, "Profiling", "JfrReader.java") is { } source && File.Exists(source))
            {
                return source;
            }
        }
        throw new ProfilerFailure("The JFR reader source was not found beside the application.");
    }
}
