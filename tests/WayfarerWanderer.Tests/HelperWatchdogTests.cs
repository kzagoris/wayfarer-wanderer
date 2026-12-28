using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>Wayfarer's helpers watched for the memory they hold: the bound, a helper past it ended and said once, a
/// language server stopped and started again by its window (once in a spell), a previewer's end saying why, and the
/// helpers' own temporary folder that goes with the Wayfarer that made it.</summary>
[Collection(HelperWatchdogCollection.Name)]
public sealed class HelperWatchdogTests
{
    [Fact]
    public void TheBoundIsHalfTheMachineUnlessTheVariableGivesAWholeNumberOfMegabytes()
    {
        Assert.Equal(HelperWatchdog.HalfTheMachine(), HelperWatchdog.BoundOf(null, HelperWatchdog.HalfTheMachine));
        Assert.True(HelperWatchdog.HalfTheMachine() > 0);
        Assert.Equal(2048L * 1024 * 1024, HelperWatchdog.BoundOf("2048", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf("", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf("0", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf("-5", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf("1.5", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf(" 12", () => 7));
        Assert.Equal(7, HelperWatchdog.BoundOf("99999999999999999999", () => 7));
    }

    [Fact]
    public void WhatAHelperHoldsIsReadForAProcessThatRuns()
    {
        Assert.True(HelperMemory.Of(Environment.ProcessId) is > 0);
    }

    [Fact]
    public async Task AHelperPastItsBoundIsEndedThenSaidOnceAndAFailingEndIsNotThrown()
    {
        using FakeWatcher watcher = new();
        using Process process = Waiting();
        try
        {
            List<HelperOverMemory> said = [];
            Action<HelperOverMemory> heard = over => { lock (said) said.Add(over); };
            HelperWatchdog.Ended += heard;
            try
            {
                HelperOverMemory? ended = null;
                bool fails = true;
                using IDisposable watch = HelperWatchdog.Watch(process, "Java language server", over =>
                {
                    ended = over;
                    if (fails)
                    {
                        throw new InvalidOperationException("gone already");
                    }
                    return true;
                }, () => 1024);
                // The end failed: nothing is said (Ended is only for an end that held), the watch stands, and the
                // next look asks again (HelperMemory.Watch's contract).
                Assert.False(watcher.Exceed(process, 5L * 1024 * 1024 * 1024));
                Assert.NotNull(ended);
                Assert.Equal(process.Id, ended.ProcessId);
                Assert.Equal(1024, ended.Bound);
                Assert.Equal("The Java language server grew to 5 GB of memory", ended.Message);
                Assert.Contains($"(process {process.Id}) held 5 GB, past the 1 KB a helper may hold", ended.LogLine, StringComparison.Ordinal);
                lock (said) Assert.Empty(said);
                Assert.True(watcher.Watches(process));
                Assert.DoesNotContain("Passenger", ended.Message, StringComparison.Ordinal);
                // Asked again, and this time the end holds: said once, the watch let go.
                fails = false;
                Assert.True(watcher.Exceed(process, 5L * 1024 * 1024 * 1024));
                lock (said) Assert.Equal([ended], said);
                Assert.False(watcher.Watches(process));
            }
            finally
            {
                HelperWatchdog.Ended -= heard;
            }
        }
        finally
        {
            await End(process);
        }
    }

    [Fact]
    public async Task AProcessThatHasGoneIsNotWatched()
    {
        using FakeWatcher watcher = new();
        Process process = Waiting();
        await End(process);
        process.Dispose();
        using IDisposable watch = HelperWatchdog.Watch(process, "FXML previewer", _ =>
        {
            Assert.Fail("ended");
            return true;
        });
        Assert.False(watcher.Watches(process));
    }

    [AvaloniaFact]
    public async Task ALanguageServerPastItsBoundIsStoppedAndItsWindowStartsItAgainOnceInASpell()
    {
        using FakeWatcher watcher = new();
        EditorWindow window = EditorApplication.CreateWindow(null);
        DateTime now = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
        window.HelperClock = () => now;
        try
        {
            (JvmLanguageClient first, Process firstProcess) = await StoppedForMemoryAsync(watcher);
            Assert.True(first.HasExited);
            Assert.Equal("The Java language server grew to 3 GB of memory", first.OverMemory!.Message);
            window.LanguageServerMaybeHeldTooMuch("java", first);
            // No folder trusted here: said stopped, never started again (nor said to be).
            Assert.Equal("The Java language server grew to 3 GB of memory and was stopped", window.StatusText);

            // Told again of the same client (its state said twice): answered once.
            window.StatusText = null;
            window.LanguageServerMaybeHeldTooMuch("java", first);
            Assert.Null(window.StatusText);

            // Another server past the bound within the spell is left stopped.
            now += EditorWindow.RestartSpell - TimeSpan.FromMinutes(1);
            (JvmLanguageClient second, Process secondProcess) = await StoppedForMemoryAsync(watcher);
            window.LanguageServerMaybeHeldTooMuch("java", second);
            Assert.Equal("The Java language server grew to 3 GB of memory again and was stopped; the next completion or rename starts it",
                window.StatusText);

            // Past the spell, it is started again.
            now += EditorWindow.RestartSpell;
            (JvmLanguageClient third, Process thirdProcess) = await StoppedForMemoryAsync(watcher);
            window.LanguageServerMaybeHeldTooMuch("java", third);
            Assert.Equal("The Java language server grew to 3 GB of memory and was stopped", window.StatusText);

            // Stopped as it started (no client to tell of it): within the spell again, so left stopped.
            window.LanguageServerHeldTooMuch("java", new HelperOverMemory("Java language server", 1, 4L * 1024 * 1024 * 1024, 1024));
            Assert.Equal("The Java language server grew to 4 GB of memory again and was stopped; the next completion or rename starts it",
                window.StatusText);

            foreach ((JvmLanguageClient client, Process process) in new[] { (first, firstProcess), (second, secondProcess), (third, thirdProcess) })
            {
                await client.DisposeAsync();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void TheJavaServersHeapGrowsWithTheSourceSetsAndStaysWellWithinTheBound()
    {
        const long Gigabyte = 1024L * 1024 * 1024;
        Assert.Equal(1024, JavaServerHeap.For(3, 16 * Gigabyte));
        Assert.Equal(1024, JavaServerHeap.For(200, 16 * Gigabyte));
        // Elasticsearch, which held 4 GB when given 6.
        Assert.InRange(JavaServerHeap.For(952, 16 * Gigabyte), 4096, 6144);
        Assert.Equal(16 * 1024 * 3 / 5, JavaServerHeap.For(100_000, 16 * Gigabyte));
        // A small machine: what it always had, and nothing more to try.
        Assert.Equal(1024, JavaServerHeap.For(952, 1 * Gigabyte));
        Assert.Null(JavaServerHeap.After(1024, 1 * Gigabyte));
        Assert.Equal(2048, JavaServerHeap.After(1024, 16 * Gigabyte));
        Assert.Equal(16 * 1024 * 3 / 5, JavaServerHeap.After(6000, 16 * Gigabyte));
        // Too near what ran out already to be worth a second import.
        Assert.Null(JavaServerHeap.After(9000, 16 * Gigabyte));
    }

    [Fact]
    public async Task AServerThatRunsOutOfItsHeapEndsAndSaysSo()
    {
        string folder = TestFolders.Create("wayfarer-heap-");
        string source = Path.Combine(folder, "Fills.java");
        // Goes on after the error, as a server's worker threads do.
        await File.WriteAllTextAsync(source, """
            public class Fills {
                public static void main(String[] args) throws Exception {
                    try { var held = new java.util.ArrayList<byte[]>(); while (true) held.add(new byte[1 << 20]); }
                    catch (OutOfMemoryError error) { Thread.sleep(600_000); }
                }
            }
            """, TestContext.Current.CancellationToken);
        ProcessStartInfo start = ChildProcesses.Command(JdkEnvironment.Current.FindTooling().Java, ["-Xmx64m", .. JvmLanguageServers.OutOfMemory, source], folder);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        JvmLanguageClient client = JvmLanguageClient.Attach(new ProcessLanguageTransport(Process.Start(start)!), "java", folder);
        bool? known = null;
        client.StatusChanged += () => known = client.OutOfMemory;
        await Wait.UntilAsync(() => client.HasExited && known is not null, "the server to end", limit: TimeSpan.FromMinutes(1));
        Assert.True(known);
        Assert.Null(client.OverMemory);
        await client.DisposeAsync();
    }

    [AvaloniaFact]
    public void AJavaServerOutOfItsHeapIsStartedOnceWithMoreThenLeftStopped()
    {
        string? was = Environment.GetEnvironmentVariable(HelperWatchdog.BoundVariable);
        Environment.SetEnvironmentVariable(HelperWatchdog.BoundVariable, "16384");
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            window.JavaServerOutOfMemory(1024);
            // No folder trusted here: said stopped, and kept for the start that comes.
            Assert.Equal("The Java language server ran out of its 1 GB of memory and was stopped", window.StatusText);
            Assert.Equal(2048, window.JavaHeap);
            window.JavaServerOutOfMemory(2048);
            Assert.StartsWith("The Java language server ran out of its 2 GB of memory and was stopped; WAYFARER_HELPER_MEMORY_MB", window.StatusText, StringComparison.Ordinal);
            Assert.Equal(2048, window.JavaHeap);
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable(HelperWatchdog.BoundVariable, was);
        }
    }

    [Fact]
    public async Task ALanguageServerWithinItsBoundSaysNothingOfMemory()
    {
        using FakeWatcher watcher = new();
        Process process = Waiting();
        ProcessLanguageTransport transport = new(process, "Kotlin language server");
        JvmLanguageClient client = JvmLanguageClient.Attach(transport, "kotlin", Path.GetTempPath());
        Assert.False(client.HasExited);
        Assert.Null(client.OverMemory);
        Assert.Equal(process.Id, transport.ProcessId);
        Assert.True(watcher.Watches(process));
        await client.DisposeAsync();
        Assert.True(client.HasExited);
        Assert.Null(client.OverMemory);
        // Disposed, the transport is watched no more.
        Assert.False(watcher.Watches(process));
    }

    [Fact]
    public async Task APreviewerPastItsBoundIsStoppedItsEndSayingWhy()
    {
        using FakeWatcher watcher = new();
        Process process = Waiting();
        using PreviewProcess<FormPreviewRequest> previewer = new(process, "form previewer");
        TaskCompletionSource<string> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        previewer.Ended += (_, why) => ended.TrySetResult(why);
        watcher.Exceed(process, 6L * 1024 * 1024 * 1024);
        string why = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, TestContext.Current.CancellationToken);
        Assert.Equal("The form previewer grew to 6 GB of memory, and was stopped; the next drawing starts it again", why);
    }

    [Fact]
    public void TheHelpersFolderIsThisProcessesAndThoseOfWayfarersGoneAreRemoved()
    {
        // Each user's own where the temporary folder is shared, the first one's made theirs alone.
        Assert.Matches("^wayfarer-helpers-[0-9a-f]{12}$", Path.GetFileName(HelperFolders.Root()));
        Assert.Equal(HelperFolders.UserMark(), HelperFolders.UserMark());
        string root = Path.Combine(Path.GetTempPath(), "wayfarer-helpers-test-" + Guid.NewGuid().ToString("N"));
        Func<string> was = HelperFolders.Root;
        try
        {
            // A Wayfarer that ended without removing its own, and a folder named for no process.
            string gone = Path.Combine(root, int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string other = Path.Combine(root, "notes");
            Directory.CreateDirectory(Path.Combine(gone, "wayfarer-lsp-abc"));
            Directory.CreateDirectory(other);
            HelperFolders.Root = () => root;
            HelperFolders.Reset();

            string own = HelperFolders.Own()!;
            Assert.Equal(Path.Combine(root, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)), own);
            Assert.True(Directory.Exists(own));
            Assert.False(Directory.Exists(gone));
            Assert.True(Directory.Exists(other));
            Assert.Same(own, HelperFolders.Own());

            string state = HelperFolders.Private("wayfarer-lsp-");
            Assert.Equal(own, Path.GetDirectoryName(state));
            Assert.StartsWith("wayfarer-lsp-", Path.GetFileName(state), StringComparison.Ordinal);
            Assert.True(Directory.Exists(state));
            Assert.NotEqual(state, HelperFolders.Private("wayfarer-lsp-"));

            Assert.Equal(["-Djava.io.tmpdir=" + own], HelperFolders.JvmOptions());
        }
        finally
        {
            HelperFolders.Root = was;
            HelperFolders.Reset();
            try { TestFolders.Delete(root); } catch (IOException) { }
        }
    }

    [Fact]
    public void JdtLanguageServerAndPreviewersRunWithTheHelpersFolderAsTheirTemporaryOne()
    {
        string option = Assert.Single(HelperFolders.JvmOptions());
        JvmToolchain none = new(null, null, null);
        JvmModule module = new("app", "app", Path.GetTempPath(),
            none, none, new JvmToolchain(Path.GetTempPath(), 21, null), [], [])
                { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", runtime: [Path.Combine(Path.GetTempPath(), "lib.jar")])] };
        (ProcessStartInfo? start, _) = JvmPreviewers.Command(module, "previewer.jar", "app.Main", ["-Djava.awt.headless=true"]);
        Assert.Equal(option, start!.ArgumentList[0]);
        Assert.Equal("-Djava.awt.headless=true", start.ArgumentList[1]);
    }

    /// <summary>A client over a waiting process stopped for holding 3 GB: the window is told as its state changes.</summary>
    private static async Task<(JvmLanguageClient, Process)> StoppedForMemoryAsync(FakeWatcher watcher)
    {
        Process process = Waiting();
        ProcessLanguageTransport transport = new(process, "Java language server");
        JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", Path.GetTempPath());
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StatusChanged += () => { if (client.HasExited) changed.TrySetResult(); };
        watcher.Exceed(process, 3L * 1024 * 1024 * 1024);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale);
        return (client, process);
    }

    /// <summary>A process that waits on its standard input until it closes or is killed.</summary>
    private static Process Waiting()
    {
        ProcessStartInfo start = OperatingSystem.IsWindows()
            ? new("cmd.exe", ["/d", "/c", "more"])
            : new("cat");
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.UseShellExecute = false;
        return Process.Start(start)!;
    }

    private static async Task End(Process process)
    {
        ChildProcesses.Kill(process);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale);
    }

    /// <summary>Stands in for <see cref="HelperMemory.Watch"/>: what it watches is kept until disposed, and a test says
    /// when a process went past its bound.</summary>
    private sealed class FakeWatcher : IDisposable
    {
        private readonly Func<Process, Func<long>, Func<long, bool>, IDisposable> was = HelperWatchdog.Watcher;
        private readonly ConcurrentDictionary<Process, Func<long, bool>> watching = new();

        public FakeWatcher() => HelperWatchdog.Watcher = (process, bound, over) =>
        {
            watching[process] = over;
            return new Ended(() => watching.TryRemove(process, out _));
        };

        public bool Watches(Process process) => watching.ContainsKey(process);

        public bool Exceed(Process process, long held)
        {
            Assert.True(watching.TryGetValue(process, out Func<long, bool>? over), "the process is watched");
            bool ended = over(held);
            // Let go only where the end held: a failed end is asked again at the next look, as HelperMemory does.
            if (ended)
            {
                watching.TryRemove(process, out _);
            }
            return ended;
        }

        public void Dispose() => HelperWatchdog.Watcher = was;

        private sealed class Ended(Action end) : IDisposable
        {
            public void Dispose() => end();
        }
    }
}

/// <summary>The tests that put their own watcher in <see cref="HelperWatchdog.Watcher"/> or their own
/// <see cref="HelperFolders.Root"/> run alone, no other collection beside them (a previewer's command reads the folder).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HelperWatchdogCollection
{
    public const string Name = "Helper watchdog";
}
