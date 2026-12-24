using System.Collections.Concurrent;
using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The folders tests work in, each new and empty under the run's own (<see cref="TestRun.Root"/>). One made as a test
/// runs goes when the test ends, however it ends, once its windows have closed; one a class's constructor makes goes with the
/// class's Dispose, through <see cref="Delete"/>.</summary>
internal static class TestFolders
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

    /// <summary>The folders each running test made, by the test's id.</summary>
    private static readonly ConcurrentDictionary<string, ConcurrentBag<string>> Made = new(StringComparer.Ordinal);

    /// <summary>A new folder whose name starts with <paramref name="name"/>, by its canonical path.</summary>
    public static string Create(string name = "wayfarer-")
    {
        string path;
        do
        {
            path = Path.Combine(TestRun.Root, name + Guid.NewGuid().ToString("N")[..8]);
        }
        while (Path.Exists(path));
        Directory.CreateDirectory(path);
        path = PathNames.Canonical(path);
        if (TestContext.Current.Test?.UniqueID is { } test && Made.TryGetValue(test, out ConcurrentBag<string>? made))
        {
            made.Add(path);
        }
        return path;
    }

    /// <summary>Removes a folder. While its own test still runs, a window may hold it whose close needs the very thread that
    /// would wait here, so it is tried once and otherwise left to the test's end; after that, what holds it is given
    /// <see cref="Longest"/> to let go.</summary>
    public static void Delete(string path)
    {
        if (TestContext.Current.Test?.UniqueID is { } test && Made.TryGetValue(test, out ConcurrentBag<string>? made))
        {
            if (!TryDelete(path, out _))
            {
                made.Add(path);
            }
            return;
        }
        DeleteWaiting(path);
    }

    public static void Begin(string test) => Made[test] = [];

    /// <summary>Removes what a test made; throws, naming each, where something still holds one.</summary>
    public static void End(string test)
    {
        if (!Made.TryRemove(test, out ConcurrentBag<string>? made))
        {
            return;
        }
        List<Exception> held = [];
        foreach (string path in made.Distinct(StringComparer.Ordinal))
        {
            try
            {
                DeleteWaiting(path);
            }
            catch (IOException error)
            {
                held.Add(error);
            }
        }
        if (held.Count > 0)
        {
            throw new IOException(string.Join("\n", held.Select(error => error.Message)), held[0]);
        }
    }

    /// <summary>Lets every file be removed: Git writes its objects read-only, which Windows refuses to delete.</summary>
    public static void MakeWritable(string folder)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(folder))
        {
            return;
        }
        EnumerationOptions every = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (string file in Directory.EnumerateFiles(folder, "*", every))
        {
            FileAttributes attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }
    }

    /// <summary>Gives files their owner's executable bit, as a wrapper script has it in a checkout; Windows has none to give.
    /// A wrapper without it is run through <c>sh</c>, which a test of the wrapper's own command does not expect.</summary>
    public static void MakeExecutable(params string[] files)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        foreach (string file in files)
        {
            File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Removes a folder no test uses any more; throws where something still holds it, or a project host still serves
    /// it. That host is every later test's too, and one that serves a folder nobody lets go never ends.</summary>
    private static void DeleteWaiting(string path)
    {
        IReadOnlyList<string> served = ProjectHosts.ServedWithin(path);
        foreach (string folder in served)
        {
            // Let go of, so only this test says so.
            ProjectHosts.ReleaseAsync(folder).Wait();
        }
        TimeSpan limit = Longest * TestRun.CleanupScale;
        long began = Stopwatch.GetTimestamp();
        Exception? refused;
        while (!TryDelete(path, out refused))
        {
            if (Stopwatch.GetElapsedTime(began) > limit)
            {
                throw new IOException($"Something the test started still holds {path} after {limit.TotalSeconds:0} s: {refused!.Message}", refused);
            }
            Wait.Pause();
        }
        if (served.Count > 0)
        {
            throw new IOException($"The test left a project host serving {string.Join(", ", served)}: let it go with ProjectHosts.ReleaseAsync.");
        }
    }

    private static bool TryDelete(string path, out Exception? refused)
    {
        refused = null;
        // A state folder's log lines still queued would make its logs folder again once it was gone.
        IdeErrors.Flush();
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            refused = error;
        }
        try
        {
            MakeWritable(path);
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            refused = error;
            return false;
        }
    }
}
