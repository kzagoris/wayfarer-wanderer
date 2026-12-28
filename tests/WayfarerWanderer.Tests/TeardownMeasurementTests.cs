using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// What a window keeps of builds that were linked and unlinked again and again, imported by the real host, with both language servers by hand: counted after each cycle, once settled.
/// Run by <c>WAYFARER_MEASURE_TEARDOWN=1</c>; <c>WAYFARER_MEASURE_OUT</c> names the file that gets a line of JSON for each cycle, and one numbered -1 once the window is closed.
/// It uses only what the version before the clean-up has too, so that it can be copied there and compared.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class TeardownMeasurementTests(ITestOutputHelper said)
{
    private const string Variable = "WAYFARER_MEASURE_TEARDOWN";

    private const int Cycles = 10;

    /// <summary>One count; <c>Cycle</c> is 0 before the first link and -1 after the close. <c>Sessions</c> are import sessions of links still in memory after a full collection, <c>Watchers</c> those of
    /// build files that nobody ended (of links and, from the first link on, of the folder's own build), <c>Served</c> the folders the running hosts serve.</summary>
    private sealed record Counts(string What, int Cycle, long ManagedKiB, int Handles, int Threads, int Hosts, int Served, int Children, int Daemons, int Sessions, int Watchers, int StateEntries, int TemporaryEntries);

    private readonly ConcurrentQueue<WeakReference> sessions = new(), watchers = new();
    private readonly ConcurrentDictionary<int, DateTime> children = new();

    public static bool Runs => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact(SkipUnless = nameof(Runs), Skip = "Set " + Variable + " to measure what links that come and go leave.")]
    public async Task LinksThatComeAndGoLeaveNothing()
    {
        List<Counts> counted = await MeasureAsync("come and go", Cycles, stays: false);
        Counts second = counted[2], last = counted[Cycles];
        // These are exact. Memory, handles and threads move by themselves: the table shows them.
        Assert.Equal((second.Hosts, second.Served, second.Children, second.Sessions, second.Watchers, second.StateEntries, second.TemporaryEntries),
            (last.Hosts, last.Served, last.Children, last.Sessions, last.Watchers, last.StateEntries, last.TemporaryEntries));
    }

    /// <summary>The control: a link that stays each cycle is seen in the same counts.</summary>
    [AvaloniaFact(SkipUnless = nameof(Runs), Skip = "Set " + Variable + " to measure what links that come and go leave.")]
    public async Task LinksThatStayAreCounted()
    {
        const int Some = 6;
        List<Counts> counted = await MeasureAsync("stay", Some, stays: true);
        Counts second = counted[2], last = counted[Some];
        Assert.Equal((Some - 2, Some - 2, Some - 2), (last.Sessions - second.Sessions, last.Watchers - second.Watchers, last.Served - second.Served));
        Assert.True(last.StateEntries > second.StateEntries && last.Handles > second.Handles && last.ManagedKiB > second.ManagedKiB, $"{second} {last}");
    }

    private async Task<List<Counts>> MeasureAsync(string what, int cycles, bool stays)
    {
        string root = PathNames.Canonical(TestFolders.Create("teardown-")), state = TestFolders.Create("teardown-state-"), servers = TestFolders.Create("teardown-servers-");
        Copy("gradle", root);
        // A daemon of its own, that ends soon after the one import by Gradle.
        File.AppendAllText(Path.Combine(root, "gradle.properties"), $"\norg.gradle.jvmargs=-Dwayfarer.trial={Environment.ProcessId}\norg.gradle.daemon.idletimeout=10000\n");
        for (int at = 1; at <= (stays ? cycles : 1); at++) Copy("maven", Path.Combine(root, "linked" + at));
        DateTime began = DateTime.Now;
        List<Counts> counted = [];
        EventHandler<ChildStart> starts = (_, child) =>
        {
            try
            {
                using Process running = Process.GetProcessById(child.ProcessId);
                children[child.ProcessId] = running.StartTime;
            }
            catch (Exception ended) when (ended is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        };
        bool startsServers = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = false;
        ChildProcesses.Started += starts;
        WorkspaceTrust.Trust(root);
        try
        {
            await OpenAndCountAsync();
            await Wait.UntilAsync(() => Alive() == 0 && Daemons(began) == 0 && ProjectHosts.Current.Count == 0, "every process to have ended",
                () => $"{Alive()} children, {Daemons(began)} daemons, {ProjectHosts.Current.Count} hosts", TimeSpan.FromSeconds(60));
            counted.Add(await SettledAsync(-1));
            Assert.Equal((0, 0), (counted[^1].Watchers, counted[^1].Served));
            // No handle is left on it.
            Directory.Move(root, root + "-moved");
            Directory.Move(root + "-moved", root);
            Directory.Delete(root, recursive: true);
        }
        finally
        {
            ChildProcesses.Started -= starts;
            EditorWindow.StartsLanguageServersOnOpen = startsServers;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            foreach (string folder in new[] { root, state, servers }) TestFolders.Delete(folder);
            foreach (Counts one in counted)
            {
                string line = JsonSerializer.Serialize(one, JsonSerializerOptions.Web);
                said.WriteLine(line);
                if (Environment.GetEnvironmentVariable("WAYFARER_MEASURE_OUT") is { Length: > 0 } to) File.AppendAllText(to, line + "\n");
            }
        }
        return counted;

        // Apart, so that nothing of the window is held by this method once it is closed.
        async Task OpenAndCountAsync()
        {
            EditorWindow window = EditorApplication.CreateWindow(null);
            (window.WorkspaceImporter, window.WorkspaceCache) = (() => new ProjectHostImporter(), Path.Combine(state, WorkspaceModelCache.FileName));
            window.Show();
            try
            {
                await window.OpenWorkspaceAsync(root, Cancel);
                await Wait.UntilAsync(() => window.Session is { Snapshot: not null, IsImporting: false }, "the folder's own build to be read", limit: TimeSpan.FromMinutes(3));
                LinkedImports held = window.Session!.Linked;
                held.Own.Watching = made => watchers.Enqueue(new(made));
                held.Made = session =>
                {
                    sessions.Enqueue(new(session));
                    session.Watching = made => watchers.Enqueue(new(made));
                };
                KotlinStandIn stand = new();
                await using LinkedJavaServerTests.Server java = new(root);
                await using KotlinOfSession kotlin = new(root, held.Own, stand.Install, new(Parent: servers), held);
                await java.Client.ReloadModelAsync(held.Snapshot!, held, Cancel);
                JvmLanguageClient client = await kotlin.StartAsync(null, Cancel);
                try
                {
                    await Wait.UntilAsync(() => Daemons(began) == 0, "Gradle's daemon to have ended", limit: TimeSpan.FromSeconds(60));
                    counted.Add(await SettledAsync(0));
                    for (int cycle = 1; cycle <= cycles; cycle++)
                    {
                        string folder = Path.Combine(root, "linked" + (stays ? cycle : 1));
                        Assert.Null((await held.LinkAsync(folder, null, Cancel)).Refusal?.Reason);
                        await Wait.UntilAsync(() => held.Builds.Any(build => PathNames.Same(build.Snapshot.Root, folder)), "the link to be read", limit: TimeSpan.FromMinutes(2));
                        int before = java.Times;
                        await GiveAsync();
                        Assert.True(java.Times > before, "the Java server was given nothing");
                        if (!stays)
                        {
                            Assert.Null(await held.UnlinkAsync(Assert.Single(held.Links), Cancel));
                            await GiveAsync();
                        }
                        await held.WhenWrittenAsync();
                        counted.Add(await SettledAsync(cycle));
                    }
                }
                finally { await client.DisposeAsync(); }

                async Task GiveAsync()
                {
                    await held.SettleAsync(Cancel);
                    if (held.JavaModels is { } models) await java.Client.ReloadModelAsync(models, Cancel);
                    else await java.Client.ReloadModelAsync(held.Snapshot!, held, Cancel);
                    if (await kotlin.Session.ReloadKotlinAsync(client, held.Snapshot, Cancel))
                    {
                        await client.DisposeAsync();
                        client = await kotlin.StartAsync(null, Cancel);
                    }
                    await Wait.UntilAsync(() => kotlin.Session.KotlinState is null or { IsWorking: false }, "the Kotlin server to have its model");
                }
            }
            finally
            {
                TaskCompletionSource closed = new();
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, CancellationToken.None);
            }
        }

        // Counted until two in a row, half a second apart, say the same of all but the memory, for ten seconds at most.
        async Task<Counts> SettledAsync(int cycle)
        {
            Counts now = Count(cycle);
            for (int look = 0; look < 20; look++)
            {
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "between two counts", Cancel);
                Counts next = Count(cycle);
                bool isStill = next with { ManagedKiB = 0 } == now with { ManagedKiB = 0 };
                now = next;
                if (isStill) break;
            }
            return now;
        }

        Counts Count(int cycle)
        {
            for (int round = 0; round < 3; round++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
            }
            using Process self = Process.GetCurrentProcess();
            return new(what, cycle, GC.GetTotalMemory(forceFullCollection: true) / 1024, self.HandleCount, self.Threads.Count, ProjectHosts.Current.Count, ProjectHosts.ServedWithin(root).Count, Alive(), Daemons(began),
                sessions.Count(session => session.IsAlive), watchers.Count(watcher => watcher.Target is { } made && !IsEnded(made)), Entries(state) + Entries(servers),
                Directory.EnumerateFileSystemEntries(TestRun.Root).Count() + Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "wayfarer*").Count(entry => !Path.GetFileName(entry).StartsWith("wayfarer-run-", StringComparison.Ordinal)));
        }
    }

    private static int Entries(string folder) => Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Count();

    private static readonly FieldInfo Ended = typeof(BuildInputWatcher).GetField("disposed", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingFieldException(nameof(BuildInputWatcher), "disposed");

    private static bool IsEnded(object watcher) => (bool)Ended.GetValue(watcher)!;

    /// <summary>How many of the processes this one started still run.</summary>
    private int Alive() => children.Count(child =>
    {
        try
        {
            using Process running = Process.GetProcessById(child.Key);
            return running.StartTime == child.Value && !running.HasExited;
        }
        catch (Exception ended) when (ended is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    });

    /// <summary>The Javas started since that this process did not start itself: Gradle's daemon, which its host started. Nothing else may start one meanwhile.</summary>
    private int Daemons(DateTime since)
    {
        int count = 0;
        foreach (Process java in Process.GetProcessesByName("java"))
        {
            using (java)
            {
                try
                {
                    if (java.StartTime > since && !children.ContainsKey(java.Id)) count++;
                }
                catch (Exception ended) when (ended is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return count;
    }

    private static void Copy(string fixture, string to)
    {
        string from = Path.Combine(Repo.Root, "tests", "fixtures", "jvm", fixture);
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(from, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "build" or ".gradle" or ".kotlin" or "target")) continue;
            string copy = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }
}
