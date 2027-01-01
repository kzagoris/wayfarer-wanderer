using System.Diagnostics;
using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The Gradle and Kotlin daemons of a Wayfarer that answers agents about a worktree, kept apart from the person's:
/// they are listed in a folder of its own (<see cref="FolderOf"/>), which its wrapper runs and its project host use, so none
/// is shared with another Wayfarer or a terminal, and each found there is its alone to end. A daemon outlives what started
/// it, in a process group of its own that holds the Kotlin daemon and the test JVMs it starts, so it is ended by its id,
/// which its log's name gives. One that is missed ends by itself: a Gradle daemon once its registry has gone, a Kotlin
/// daemon once its run file has, and both after <see cref="Idle"/>. Any thread.</summary>
public static class PrivateDaemons
{
    /// <summary>The variable by which the project host is told the folder.</summary>
    public const string FolderVariable = "WAYFARER_GRADLE_DAEMONS";

    private const string GradleOptions = "GRADLE_OPTS";
    private const string Name = "gradle";
    private const int EndSignal = 15;
    private const int KillSignal = 9;

    /// <summary>How long a daemon no build uses stays, should nothing end it: as long as the Wayfarer it serves.</summary>
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(20);

    /// <summary>How long a daemon asked to end has, letting go of the caches it shares, before it is killed.</summary>
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(1);

    /// <summary>How long after a log was last written its daemon may seem to have started, as clocks are read apart.</summary>
    private static readonly TimeSpan StartsAlike = TimeSpan.FromSeconds(1);

    /// <summary>The folder a Wayfarer's daemons are listed in, by its process's id.</summary>
    internal static string FolderOf(int processId) => Path.Combine(HelperFolders.Of(processId), Name);

    /// <summary>Has every Gradle this process runs from now on keep its daemons apart. Without a folder of this process's own
    /// they stay the user's, as another Wayfarer's do, and are left to their idle end.</summary>
    public static void KeepApart()
    {
        if (HelperFolders.Own() is null)
        {
            PassengerLog.Write("Gradle's daemons are not kept apart, as Wayfarer has no temporary folder of its own: they are left to end by themselves");
            return;
        }
        string folder = FolderOf(Environment.ProcessId);
        Directory.CreateDirectory(KotlinIn(folder));
        // Killed, or its starter with it, it ends none of them: the watchdog then takes the folder away, at which they end.
        ChildProcesses.AtIdeEnd(Name, $"rm -rf -- {ShellKinds.QuotedAsSh(folder)}");
        OwnEnvironment.Set(FolderVariable, folder);
        string?[] options = [Environment.GetEnvironmentVariable(GradleOptions), .. OptionsFor(folder)];
        OwnEnvironment.Set(GradleOptions, string.Join(' ', options.Where(option => !string.IsNullOrWhiteSpace(option))));
    }

    /// <summary>What the wrapper's own JVM is given, the last word over what GRADLE_OPTS said before, each quoted for the
    /// wrapper's script, whose folder may have spaces in it.</summary>
    internal static IReadOnlyList<string> OptionsFor(string folder) =>
    [
        $"\"-Dorg.gradle.daemon.registry.base={folder}\"",
        string.Create(CultureInfo.InvariantCulture, $"-Dorg.gradle.daemon.idletimeout={(long)Idle.TotalMilliseconds}"),
        $"\"-Dkotlin.daemon.options=runFilesPath={KotlinIn(folder)}\"",
    ];

    private static string KotlinIn(string folder) => Path.Combine(folder, "kotlin");

    /// <summary>Ends every daemon of a Wayfarer, this one or one that has ended, and removes its helpers' folder with them
    /// where it has ended. Nothing to do is no fault, so both it and what started it may ask.</summary>
    public static async Task EndAsync(int processId)
    {
        if (!HelperFolders.IsOwn())
        {
            // None was made, or another user's stands there, whose files would name processes of this user's to end.
            return;
        }
        string folder = FolderOf(processId);
        await Task.WhenAll(Listed(folder).Select(EndOneAsync)).ConfigureAwait(false);
        // A Kotlin daemon left ends as its run file goes, and a Gradle daemon begun meanwhile as the registry does.
        await RemoveAsync(processId == Environment.ProcessId ? folder : HelperFolders.Of(processId)).ConfigureAwait(false);
    }

    /// <summary>The daemons that run of those a folder lists, by the logs they keep in it (<c>VERSION/daemon-ID.out.log</c>).</summary>
    internal static IReadOnlyList<int> Listed(string folder)
    {
        List<int> found = [];
        try
        {
            foreach (string version in Directory.EnumerateDirectories(folder))
            {
                foreach (string log in Directory.EnumerateFiles(version, "daemon-*.out.log"))
                {
                    if (int.TryParse(Path.GetFileName(log)["daemon-".Length..^".out.log".Length], NumberStyles.None, CultureInfo.InvariantCulture, out int id) && Wrote(id, log))
                    {
                        found.Add(id);
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // None was ever started, or the folder went meanwhile.
        }
        return found;
    }

    /// <summary>Whether a running process is the daemon that wrote a log, not another given its id since.</summary>
    private static bool Wrote(int id, string log)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return process.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(log) + StartsAlike;
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static async Task EndOneAsync(int id)
    {
        try
        {
            using Process daemon = Process.GetProcessById(id);
            if (OperatingSystem.IsWindows())
            {
                ChildProcesses.Kill(daemon);
                await daemon.WaitForExitAsync().EndedWithin(EndLimit).ConfigureAwait(false);
                return;
            }
            // While the daemon or anything else of its group is there, the group's id is no other's.
            bool leads = Libc.Signal(-id, 0) == 0;
            // Asked first: one killed as it writes leaves the caches it shares with the person's builds to be made again.
            _ = Libc.Signal(id, EndSignal);
            await daemon.WaitForExitAsync().EndedWithin(EndLimit).ConfigureAwait(false);
            // Then all of its group, which it leads: itself where it still runs, its Kotlin daemon and its test JVMs.
            // Not ChildProcesses.KillLeft, which passes over a group this process did not make.
            if (leads)
            {
                _ = Libc.Signal(-id, KillSignal);
            }
            else
            {
                ChildProcesses.Kill(daemon);
            }
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended meanwhile.
        }
    }

    /// <summary>Removes a folder, tried again for a moment while what was ended lets go of its files.</summary>
    private static async Task RemoveAsync(string folder)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    PassengerLog.Write($"{folder} could not be removed, and is left to the next Wayfarer: {error.Message}");
                    return;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
            }
        }
    }
}
