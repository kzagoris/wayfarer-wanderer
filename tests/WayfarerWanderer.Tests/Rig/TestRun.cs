using System.Globalization;
using System.Reflection;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>One test process's own folder, under the person's temporary folder: the state, logs and sockets of every window it
/// opens, a global Git configuration of its own, and every folder a test makes (<see cref="TestFolders"/>). So a run never reads or
/// writes the person's own Wayfarer, and what it leaves goes with it: as the process ends, or, for one that was killed, as the
/// next run begins.</summary>
internal static class TestRun
{
    private const string Prefix = "wayfarer-run-";

    /// <summary>Scales every limit a test waits to (<see cref="Wait"/>): 2.5 for two and a half times as long on a slow machine,
    /// 0.2 for a fifth where tests are expected to fail, so each says so sooner. It never changes how long a passing test
    /// takes.</summary>
    public const string TimeScaleVariable = "WAYFARER_TEST_TIME_SCALE";

    /// <summary>The run's folder, made the first time it is asked for: new, so never one that another user left under the
    /// name in a shared temporary folder, and on macOS and Linux this user's alone.</summary>
    public static string Root => Made.Value;

#pragma warning disable RS0030 // The one folder made in the temporary folder: every other is in it.
    private static readonly Lazy<string> Made = new(() =>
        Directory.CreateTempSubdirectory(Prefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-").FullName);
#pragma warning restore RS0030

    /// <summary>The file in its folder that a run holds open, alone, for as long as it lives.</summary>
    private const string LockName = "run.lock";

    private static FileStream? held;

    public static double TimeScale { get; } = ReadTimeScale();

    /// <summary>The scale of the limits on what a test leaves behind (its windows' close, its folders): never under 1, as a
    /// run whose waits are cut short still has its windows and servers to stop.</summary>
    public static double CleanupScale => Math.Max(1, TimeScale);

    /// <summary>Takes the run's folder for this process and the programs it starts, before anything reads the state's folder,
    /// whatever state folder the shell that began the run names. A Wayfarer a test started with this assembly as its startup
    /// hook (<see cref="LoudStartupHook"/>) is no run: it keeps the state folder that test gave it.</summary>
    public static void Begin()
    {
        if (Assembly.GetEntryAssembly() != typeof(TestRun).Assembly)
        {
            return;
        }
        KeepThreadsFree();
        RemoveDeadRuns();
        held = new FileStream(Path.Combine(Root, LockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Directory.CreateDirectory(StateOf(Root));
        Environment.SetEnvironmentVariable(StateStore.Variable, StateOf(Root));
        // A connection's password stays in the run's memory, never in the person's credential store.
        Environment.SetEnvironmentVariable(SystemCredentials.Variable, "memory");
        // Names what a test leaves under way, for the failure that says so.
        InFlight.Watched = true;
        string git = Path.Combine(Root, "gitconfig");
        // Git for Windows' own configuration turns a checkout's lines to "\r\n", which no test asks for.
        File.WriteAllText(git, "[core]\n\tautocrlf = false\n");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", git);
        PickJavaHome();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            held.Dispose();
            TryRemove(Root);
        };
    }

    /// <summary>Has the thread pool start threads at once for the work of tests beside those that wait. Avalonia's test case holds
    /// the pool's thread it runs on until its test has run, and window tests run one at a time on the one UI thread: with a class
    /// of them for each processor, as xunit runs at once, that is every thread the pool starts without delay. It then adds one
    /// or two a second, and whatever else runs in the process stood still for up to 20 s: a stand-in server did not answer, and a
    /// limit of a few seconds ran out.</summary>
    private static void KeepThreadsFree()
    {
        ThreadPool.GetMinThreads(out int workers, out int completions);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount * 4), completions);
    }

    private static string StateOf(string root) => Path.Combine(root, "state");

    /// <summary>The newest Java the Gradle of the fixtures and the project host (<see cref="Jvm.ProjectGenerator.GradleVersion"/>)
    /// runs on: Gradle 9.7.1 fails on Java 27 ("Unsupported class file major version 71",
    /// docs/validation/jvm-backends.md).</summary>
    private const int GradleRunsOnAtMost = 26;

    /// <summary>The daemon and default language level of fixtures without their own Java target.</summary>
    public static int GradleJava => gradleJava ?? throw new InvalidOperationException(
        $"Gradle fixtures need a JDK {Jvm.JdkEnvironment.Minimum}–{GradleRunsOnAtMost}. Set JAVA_HOME to one.");

    private static int? gradleJava;

    /// <summary>Without JAVA_HOME, Gradle runs on the java on PATH, as the wrapper would (ImportJvms.forGradle), and a system
    /// JDK newer than Gradle runs on fails every Gradle import: so a run without JAVA_HOME takes the newest JDK installed that
    /// Gradle runs on, where there is one. A JAVA_HOME given is the run's.</summary>
    private static void PickJavaHome()
    {
        string? home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (home is { Length: > 0 } && Jvm.JdkRelease.At(home) is { Feature: >= Jvm.JdkEnvironment.Minimum and <= GradleRunsOnAtMost } chosen)
        {
            gradleJava = chosen.Feature;
            return;
        }
        Jvm.ToolingJvm? newest = Jvm.JdkScanner.Installed()
            .Select(home => Jvm.JdkRelease.At(home))
            .OfType<Jvm.ToolingJvm>()
            .Where(jvm => jvm.Feature is >= Jvm.JdkEnvironment.Minimum and <= GradleRunsOnAtMost)
            .MaxBy(jvm => jvm.Feature);
        gradleJava = newest?.Feature;
        if (newest is not null && string.IsNullOrEmpty(home))
        {
            Environment.SetEnvironmentVariable("JAVA_HOME", newest.Home);
        }
    }

    /// <summary>Removes the folders of runs that were killed: those whose lock nothing holds. The lock and not the process id
    /// says so, as a run of another user, or in a container sharing the temporary folder, may not be seen from here, and one
    /// taken for dead would lose its folders under it.</summary>
    private static void RemoveDeadRuns()
    {
        foreach (string folder in Directory.EnumerateDirectories(Path.GetTempPath(), Prefix + "*"))
        {
            try
            {
                using (new FileStream(Path.Combine(folder, LockName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
            }
            catch (FileNotFoundException) when (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-1))
            {
                // What an earlier removal left, its lock gone first.
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Held by its run, another user's, or with no lock yet, its run only beginning.
                continue;
            }
            TryRemove(folder);
        }
    }

    /// <summary>Removed as far as it goes, with the sockets and caches its state keeps beside it: a build daemon outliving the
    /// run may hold a file, which the next run takes.</summary>
    private static void TryRemove(string folder)
    {
        try
        {
            UserTemporary.LetGoOf([StateOf(folder)]);
            TestFolders.MakeWritable(folder);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static double ReadTimeScale()
    {
        string? given = Environment.GetEnvironmentVariable(TimeScaleVariable);
        if (string.IsNullOrEmpty(given))
        {
            return 1;
        }
        return double.TryParse(given, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale is >= 0.1 and <= 20
            ? scale
            : throw new InvalidOperationException($"{TimeScaleVariable} is \"{given}\": give a number from 0.1 to 20, such as 2.5");
    }
}
