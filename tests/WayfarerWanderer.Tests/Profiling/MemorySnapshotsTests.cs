using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>The profiler's Memory page, opening heap dumps without a folder or trust, Get Memory Snapshot's refusals and
/// private temp-file cleanup, and a live <c>jcmd GC.heap_dump</c> capture parsed into a <see cref="MemorySnapshot"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class MemorySnapshotsTests : IDisposable
{
    private const ulong Root = 0x100;

    private readonly string folder = TestFolders.Create("wayfarer-memory-");
    private readonly List<Process> started = [];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Golden => Repo.At("tests", "fixtures", "profiling", "synthetic-heap.hprof");

    public void Dispose()
    {
        foreach (Process process in started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
        }
        TestFolders.Delete(folder);
    }

    [AvaloniaFact]
    public async Task BiggestObjectsExpandsTheDominatorTreeAndPicturesIt()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, cancel: Cancel);
            view.Add(snapshot);
            window.Show();
            Settle(window);

            Assert.Equal(0, view.SnapshotTab);
            Assert.Contains(MemoryView.Estimated, Texts(view));
            DominatorRow hub = Assert.Single(view.BiggestRows, row => row.Node?.Type == "app.Hub");
            Assert.False(hub.IsExpanded);
            Assert.True(hub.Expands);

            view.Toggle(hub);
            Settle(window);
            Assert.True(hub.IsExpanded);
            DominatorRow box = Assert.Single(view.BiggestRows, row => row.Depth == 1 && row.Node?.Type == "app.Box");
            view.Toggle(box);
            Settle(window);
            Assert.True(box.IsExpanded);
            Assert.Equal(3, view.BiggestRows.Count(row => row.Depth == 2 && row.Node?.Type == "app.Box"));

            Picture(window, "memory-dominators", 1200, 800);

            // Closing removes the dominated rows again.
            view.Toggle(hub);
            Settle(window);
            Assert.False(hub.IsExpanded);
            Assert.DoesNotContain(view.BiggestRows, row => row.Depth > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypesHistogramFiltersSortsAndRequestsClassSource()
    {
        MemoryView view = new();
        Window window = Host(view);
        List<string> opened = [];
        view.ClassOpenRequested += (_, name) => opened.Add(name);
        try
        {
            view.Add(await HprofReader.ReadAsync(Golden, cancel: Cancel));
            view.ShowTab(1);
            window.Show();
            Settle(window);

            Assert.Equal(1, view.SnapshotTab);
            Assert.True(view.FilterBox.IsVisible);
            Assert.Contains(view.TypeRows, type => type.BinaryName == "app/Node");
            Assert.Contains(view.TypeRows, type => type.BinaryName == "app/Box");
            Assert.Contains(view.TypeRows, type => type.BinaryName == "[I");

            Picture(window, "memory-types", 1200, 800);

            view.Filter = "box";
            Settle(window);
            Assert.Equal("app/Box", Assert.Single(view.TypeRows).BinaryName);
            Assert.Null(view.NoneFits);

            view.Filter = "no-such-class";
            Settle(window);
            Assert.Empty(view.TypeRows);
            Assert.Equal("No type fits the filter", view.NoneFits);

            view.Filter = "";
            Settle(window);
            HeapType node = Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node");
            view.TypeList.SelectedItem = node;
            Settle(window);
            view.TypeList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = ListKeys.SourceKey, KeyModifiers = KeyModifiers.None });
            Assert.Equal(["app/Node"], opened);
            Assert.Equal("app/Node", MemoryView.SourceClass("[Lapp/Node;"));
            Assert.Null(MemoryView.SourceClass("[I"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ObjectSetShowsObjectsShortestPathsAndKeyRetentionPaths()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            view.Add(await HprofReader.ReadAsync(Golden, cancel: Cancel));
            view.ShowTab(1);
            window.Show();
            Settle(window);

            view.TypeList.SelectedItem = Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node");
            view.TypeList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            await view.Idle;
            Settle(window);

            Assert.NotNull(view.Set);
            Assert.Equal("Snapshot #1 › app.Node", view.Trail);
            Assert.Equal(0, view.SetTab);
            Assert.Equal(2, view.ObjectRows.Count);
            Assert.False(view.PolicyBox.IsEnabled);

            view.Filter = "0x";
            await view.Idle;
            Settle(window);
            Assert.Equal(2, view.ObjectRows.Count);

            view.Filter = "zzzz";
            await view.Idle;
            Settle(window);
            Assert.Empty(view.ObjectRows);
            Assert.Equal("No object fits the filter", view.NoneFits);

            view.Filter = "";
            await view.Idle;
            Settle(window);

            // Shortest Paths to Roots: built lazily off-thread, opened down to a GC root.
            view.ShowTab(1);
            await view.Idle;
            Settle(window);
            Assert.Equal(1, view.SetTab);
            Assert.False(view.FilterBox.IsVisible);
            Assert.Contains(view.PathRows, row => row.Node.Root is not null);
            Assert.Contains(view.PathRows, row => row.Node.Text.Contains("Static field: app.Node.held", StringComparison.Ordinal));

            Picture(window, "memory-object-set", 1200, 800);

            // Key Retention Paths: built lazily (reusing shortest paths), filterable by path text.
            view.ShowTab(2);
            await view.Idle;
            Settle(window);
            Assert.Equal(2, view.SetTab);
            Assert.True(view.FilterBox.IsVisible);
            Assert.NotEmpty(view.KeyPathRows);

            string firstWord = view.KeyPathRows[0].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            view.Filter = firstWord;
            Settle(window);
            Assert.NotEmpty(view.KeyPathRows);

            view.Filter = "unmatched-retention-path";
            Settle(window);
            Assert.Empty(view.KeyPathRows);
            Assert.Equal("No path fits the filter", view.NoneFits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReferencePolicyToggleRecomputesLiveObjectsAndKeepsOpenedSetPolicy()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
            int strongCount = snapshot.Objects;
            view.Add(snapshot);
            window.Show();
            Settle(window);

            Assert.Equal(HeapReferencePolicy.StrongOnly, view.Policy);
            Assert.Equal((int)HeapReferencePolicy.StrongOnly, view.PolicyBox.SelectedIndex);
            Assert.True(view.PolicyBox.IsEnabled);

            view.PolicyBox.SelectedIndex = (int)HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer;
            await view.Idle;
            Settle(window);

            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, view.Policy);
            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, snapshot.Policy);
            Assert.Equal(strongCount + 4, snapshot.Objects);

            // Opening an object set locks the policy until returning to the snapshot.
            view.ShowTab(1);
            view.TypeList.SelectedItem = Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node");
            view.TypeList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            await view.Idle;
            Settle(window);
            Assert.False(view.PolicyBox.IsEnabled);
            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, view.Set!.Policy);

            Button back = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => button.Content as string == "Snapshot #1");
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.True(view.PolicyBox.IsEnabled);

            view.PolicyBox.SelectedIndex = (int)HeapReferencePolicy.StrongOnly;
            await view.Idle;
            Settle(window);
            Assert.Equal(strongCount, snapshot.Objects);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RapidPolicyReversalCancelsPendingIncludeWeakAndRestoresStrongOnly()
    {
        MemoryView view = new();
        Window window = Host(view);
        TaskCompletionSource startedIncludeWeak = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> cancelledIncludeWeak = new(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ComputePolicyOverride = (snap, asked, cancel) =>
        {
            if (asked == HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer)
            {
                // The wait handle can wake before cancellation callbacks run. Report what the worker observed.
                WaitHandle cancellation = cancel.WaitHandle;
                startedIncludeWeak.TrySetResult();
                cancelledIncludeWeak.TrySetResult(cancellation.WaitOne(TimeSpan.FromSeconds(30)));
                cancel.ThrowIfCancellationRequested();
            }
            return snap.ComputePolicy(asked, cancel);
        };
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
            int strongCount = snapshot.Objects;
            view.Add(snapshot);
            window.Show();
            Settle(window);

            // Start switching to IncludeWeak (blocks on worker), then immediately reverse back to StrongOnly.
            Task includeWeakTask = view.UseAsync(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer);
            await startedIncludeWeak.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
            await view.UseAsync(HeapReferencePolicy.StrongOnly);
            bool wasCancelled = await cancelledIncludeWeak.Task.WaitAsync(Cancel);
            await includeWeakTask;
            await view.Idle;
            Settle(window);

            Assert.True(wasCancelled);
            Assert.Equal(HeapReferencePolicy.StrongOnly, view.Policy);
            Assert.Equal(HeapReferencePolicy.StrongOnly, snapshot.Policy);
            Assert.Equal(strongCount, snapshot.Objects);
            Assert.Equal(string.Empty, view.Waiting);
            Assert.NotEmpty(view.BiggestRows);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CompareWithShowsTypeDeltasDisambiguatesLoadersAndDrillsDown()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot older = await ItemsDumpAsync("older.hprof", perLoader: 2, noteCount: 1, firstLoader: 0x500);
            MemorySnapshot newer = await ItemsDumpAsync("newer.hprof", perLoader: 5, noteCount: 0, firstLoader: 0x900);
            view.Add(older);
            view.Add(newer);
            window.Show();
            Settle(window);

            await view.CompareWithAsync(older);
            await view.Idle;
            Settle(window);

            Assert.NotNull(view.Comparison);
            Assert.True(view.Comparison.HasDuplicates);
            TypeDelta[] loaders = [.. view.DeltaRows.Where(row => row.BinaryName == "app/Item").OrderBy(row => row.LoaderOrdinal)];
            Assert.Equal(2, loaders.Length);
            Assert.Equal(("app.Item (class loader #1)", 3, 2, 5), (loaders[0].Name, loaders[0].ObjectsDelta, loaders[0].OlderObjects, loaders[0].NewerObjects));
            Assert.Equal(("app.Item (class loader #2)", 3, 3, 6), (loaders[1].Name, loaders[1].ObjectsDelta, loaders[1].OlderObjects, loaders[1].NewerObjects));
            TypeDelta note = Assert.Single(view.DeltaRows, row => row.BinaryName == "app/Note");
            Assert.Equal((-1, 1, 0), (note.ObjectsDelta, note.OlderObjects, note.NewerObjects));

            Picture(window, "memory-compare", 1200, 800);

            // Toggle matching by class name only: both loaders merge into one row.
            CheckBox byName = Assert.Single(view.GetVisualDescendants().OfType<CheckBox>(), box => box.Content as string == "Match by class name only");
            byName.IsChecked = true;
            await view.Idle;
            Settle(window);

            TypeDelta merged = Assert.Single(view.DeltaRows, row => row.BinaryName == "app/Item");
            Assert.Equal(("app.Item", 6, 5, 11), (merged.Name, merged.ObjectsDelta, merged.OlderObjects, merged.NewerObjects));

            // Drill down into the newer snapshot's objects.
            view.DeltaList.SelectedItem = merged;
            view.OpenDelta(newer: true);
            await view.Idle;
            Settle(window);
            Assert.NotNull(view.Set);
            Assert.Same(newer, view.Set.Snapshot);
            Assert.Equal(11, view.Set.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistogramOnlyFallbackForcesTypesTabAndShowsBanner()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot counted = await HprofReader.ReadAsync(Golden, null, HeapReferencePolicy.StrongOnly, null, Cancel, fullGraphBytes: 1);
            Assert.True(counted.IsHistogramOnly);
            view.Add(counted);
            window.Show();
            Settle(window);

            Assert.Equal(1, view.SnapshotTab);
            Assert.Contains("Histogram only", view.Banner, StringComparison.Ordinal);
            Assert.False(view.PolicyBox.IsEnabled);
            Assert.NotEmpty(view.TypeRows);
            Assert.All(view.TypeRows, type => Assert.Null(type.RetainedBytes));

            view.ShowTab(0);
            Settle(window);
            Assert.Contains("This snapshot is a histogram only: it has no objects to look at.", Texts(view));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenHeapDumpWorksWithoutFolderOrTrustAndActionRefusesUntrusted()
    {
        string untrusted = TestFolders.Create("wayfarer-heap-untrusted-");
        File.WriteAllText(Path.Combine(untrusted, "App.java"), "class App { public static void main(String[] args) { } }");
        string renamed = Path.Combine(folder, "snapshot.dump");
        File.Copy(Golden, renamed);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        try
        {
            window.Show();
            Settle(window);

            // Registered in Tools & Run, searchable in Find Action, greyed with NoFolder before opening a workspace.
            IdeAction action = window.Actions.Registry.All.Single(item => item.Id == AppActions.MemorySnapshot);
            Assert.Equal(Refusals.NoFolder, action.WhyNot(new ActionContext(window.Editor, null)));
            Assert.Contains(window.ShowFindAction("Get Memory Snapshot").Rows, row => row.Id == AppActions.MemorySnapshot);
            Assert.Contains(MainMenuPlaces.Of(AppActions.MemorySnapshot), place => place.Path == "Tools");
            Assert.Contains(MainMenuPlaces.Of(AppActions.MemorySnapshot), place => place.Path == "Run");

            // Standalone open by extension with no folder open.
            await window.OpenProfileSnapshotAsync(Golden);
            await window.Profiler.Idle;
            Settle(window);
            Assert.True(window.ToolDock[ToolWindowIds.Profiler].IsShown);
            Assert.Equal(ProfilerPage.Memory, window.Profiler.Page);
            Assert.Single(window.Profiler.Memory.Snapshots);

            // Standalone open by magic header when renamed.
            await window.OpenProfileSnapshotAsync(renamed);
            await window.Profiler.Idle;
            Settle(window);
            Assert.Equal(2, window.Profiler.Memory.Snapshots.Count);

            // Untrusted workspace: live capture refused, offline open still allowed.
            await window.OpenWorkspaceAsync(untrusted, Cancel);
            ProjectSession session = window.Session!;
            Assert.False(session.IsTrusted);
            Assert.Equal(Refusals.Untrusted, action.WhyNot(new ActionContext(window.Editor, null)));
            Assert.Equal(Refusals.Untrusted, session.WhyNotMemorySnapshot);
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.TakeMemorySnapshotAsync(cancellationToken: Cancel));

            await window.OpenHeapDumpAsync(Golden);
            await window.Profiler.Idle;
            Assert.Equal(3, window.Profiler.Memory.Snapshots.Count);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(untrusted);
        }
    }

    [Fact]
    public async Task HeapCaptureChecksDiskSpaceAndDeletesTempDumpEvenOnFailure()
    {
        string state = Path.Combine(folder, "state");
        using Process process = Process.GetCurrentProcess();
        VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(process, "Test (1)", JvmRecordingOwnership.Attached);
        FakeHeapJcmd good = new(Golden);
        JvmHeapCapture lowSpace = new(new JcmdClient("jcmd", good), state) { FreeBytes = _ => 1024 };
        ProfilerFailure full = await Assert.ThrowsAsync<ProfilerFailure>(() => lowSpace.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel));
        Assert.Contains("free space", full.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(good.Paths);

        JvmHeapCapture capture = new(new JcmdClient("jcmd", good), state) { FreeBytes = _ => 10L * 1024 * 1024 * 1024 };
        MemorySnapshot taken = await capture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel);
        Assert.Equal("Test (1)", taken.Source);
        Assert.False(taken.IsHistogramOnly);
        Assert.True(taken.Objects > 0);
        string dumped = Assert.Single(good.Paths);
        Assert.False(File.Exists(dumped));
        Assert.False(Directory.Exists(Path.GetDirectoryName(dumped)!));

        string badFile = Path.Combine(folder, "bad.hprof");
        await File.WriteAllTextAsync(badFile, "not a heap dump", Cancel);
        FakeHeapJcmd bad = new(badFile);
        JvmHeapCapture badCapture = new(new JcmdClient("jcmd", bad), state) { FreeBytes = _ => 10L * 1024 * 1024 * 1024 };
        await Assert.ThrowsAsync<ProfilerFileMisread>(() => badCapture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel));
        string badDumped = Assert.Single(bad.Paths);
        Assert.False(File.Exists(badDumped));
        Assert.False(Directory.Exists(Path.GetDirectoryName(badDumped)!));
    }

    [Fact]
    public async Task DeferredCleanupRemovesTempDumpOnceUnlockedAndSurfacesWarningWhilePending()
    {
        JvmHeapCapture.ResetPendingForTest();
        string state = Path.Combine(folder, "deferred-state");
        using CancellationTokenSource cancel = new();
        bool locked = true;
        Action<string> delete = dir =>
        {
            if (locked)
            {
                throw new IOException("simulated file held open by target JVM");
            }
            Directory.Delete(dir, recursive: true);
        };
        try
        {
            using Process process = Process.GetCurrentProcess();
            VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(process, "Cancelled (1)", JvmRecordingOwnership.Attached);
            FakeHeapJcmd cancellingJcmd = new(Golden) { OnBeforeReturn = cancel.Cancel };
            JvmHeapCapture lockedCapture = new(new JcmdClient("jcmd", cancellingJcmd), state)
            {
                FreeBytes = _ => 10L * 1024 * 1024 * 1024,
                DeleteFolder = delete,
                DeleteRetries = 1,
                DeleteRetryDelay = TimeSpan.Zero,
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                lockedCapture.TakeAsync(target, HeapReferencePolicy.StrongOnly, cancel.Token));

            string dumpPath = Assert.Single(cancellingJcmd.Paths);
            string dumpFolder = Path.GetDirectoryName(dumpPath)!;
            Assert.True(File.Exists(dumpPath));
            Assert.Contains(dumpFolder, JvmHeapCapture.PendingCleanupPaths);
            Assert.NotNull(JvmHeapCapture.CleanupWarningFor(state));

            // Still locked: retry keeps it queued and warning stays active.
            Assert.Contains(dumpFolder, JvmHeapCapture.RetryPendingDeletions(delete));
            Assert.True(Directory.Exists(dumpFolder));

            // Once target JVM releases the handle, deferred cleanup removes the temp file & folder and clears the warning.
            locked = false;
            Assert.DoesNotContain(dumpFolder, JvmHeapCapture.RetryPendingDeletions(delete));
            Assert.False(File.Exists(dumpPath));
            Assert.False(Directory.Exists(dumpFolder));
            Assert.Null(JvmHeapCapture.CleanupWarningFor(state));
        }
        finally
        {
            JvmHeapCapture.ResetPendingForTest();
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task MemorySnapshotRefusesWhileDebuggerHoldsTheJvmPaused()
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(cancel);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            ProjectSession session = window.Session!;
            session.Breakpoints.Add(new LineBreakpoint(module.Source, 11));
            Task running = session.DebugAsync(module.Launch(), useGiven: true);
            await session.WaitForDebugStopOrEndAsync(0, TimeSpan.FromSeconds(45), cancel);
            Assert.True(session.IsPaused, window.DebugTool.Status);

            Assert.Contains("paused", session.WhyNotMemorySnapshot, StringComparison.OrdinalIgnoreCase);
            IdeAction action = window.Actions.Registry.All.Single(item => item.Id == AppActions.MemorySnapshot);
            Assert.Contains("paused", action.WhyNot(new ActionContext(window.Editor, null)), StringComparison.OrdinalIgnoreCase);
            ProfilerFailure refused = await Assert.ThrowsAsync<ProfilerFailure>(() => session.TakeMemorySnapshotAsync(cancellationToken: cancel));
            Assert.Contains("paused", refused.Message, StringComparison.OrdinalIgnoreCase);

            await session.ResumeAsync(d => d.ContinueAsync());
            await running.WaitAsync(cancel);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    [Trait("Category", "JVM")]
    public async Task LiveJvmHeapDumpIsCapturedParsedAndDeleted()
    {
        string home = JdkEnvironment.Current.ToolingJvms().Select(jvm => jvm.Home)
            .First(candidate => File.Exists(Path.Combine(candidate, "bin", Tool("jcmd"))) && File.Exists(Path.Combine(candidate, "bin", Tool("javac"))));
        string src = Path.Combine(folder, "WayfarerHeapProbe.java");
        await File.WriteAllTextAsync(src, """
            public final class WayfarerHeapProbe {
                static final byte[] PAYLOAD = new byte[64 * 1024];
                static final WayfarerHeapProbe HOLDER = new WayfarerHeapProbe();

                public static void main(String[] args) throws Exception {
                    System.out.println("ready");
                    System.out.flush();
                    new java.util.concurrent.CountDownLatch(1).await();
                }
            }
            """, Cancel);
        ProcessStartInfo compile = new(Path.Combine(home, "bin", Tool("javac")), ["-d", folder, src])
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using (Process javac = Process.Start(compile)!)
        {
            string stderr = await javac.StandardError.ReadToEndAsync(Cancel);
            await javac.WaitForExitAsync(Cancel);
            Assert.True(javac.ExitCode == 0, stderr);
        }
        ProcessStartInfo run = new(Path.Combine(home, "bin", Tool("java")), ["-Xmx128m", "-cp", folder, "WayfarerHeapProbe"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        Process jvm = Process.Start(run)!;
        started.Add(jvm);
        string? ready = await jvm.StandardOutput.ReadLineAsync(Cancel);
        Assert.Equal("ready", ready);

        string state = Path.Combine(folder, "live-state");
        JcmdClient jcmd = JcmdClient.Locate([home]);
        JvmHeapCapture capture = new(jcmd, state);
        VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(jvm, $"WayfarerHeapProbe ({jvm.Id})", JvmRecordingOwnership.Attached);
        MemorySnapshot snapshot = await capture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel);

        Assert.False(snapshot.IsHistogramOnly);
        Assert.True(snapshot.SizesEstimated);
        Assert.True(snapshot.Objects > 0);
        Assert.Contains(snapshot.Types, type => type.BinaryName == "WayfarerHeapProbe");
        Assert.Contains(snapshot.Types, type => type.BinaryName == "[B");
        Assert.NotNull(snapshot.Graph);
        Assert.NotEmpty(snapshot.Graph.Roots);

        // Temp .hprof file and its per-dump folder are deleted after parse.
        Assert.Empty(Directory.EnumerateFiles(state, "*.hprof", SearchOption.AllDirectories));
        Assert.True(!Directory.Exists(capture.Folder) || !Directory.EnumerateFileSystemEntries(capture.Folder, "*", SearchOption.AllDirectories).Any(entry => entry.EndsWith(".hprof", StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class FakeHeapJcmd(string source) : IChildProcessRunner
    {
        public List<string> Paths { get; } = [];

        public Action? OnBeforeReturn { get; init; }

        public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("GC.heap_dump", start.ArgumentList[1]);
            string path = start.ArgumentList[2].Trim('"');
            Paths.Add(path);
            File.Copy(source, path, overwrite: true);
            OnBeforeReturn?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, $"Heap dump file created [123 bytes in 0.01 secs]")], TimeSpan.Zero);
        }
    }

    private async Task<MemorySnapshot> ItemsDumpAsync(string name, int perLoader, int noteCount, ulong firstLoader)
    {
        HprofFile file = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/ClassLoader", super: 1)
            .Class(0x50, "app/Holder", super: 1, fields: [("a", HprofFile.Object), ("b", HprofFile.Object)])
            .Class(0x53, "app/Note", super: 1, fields: [("id", HprofFile.Long)])
            .Class(0x60, "[Ljava/lang/Object;", super: 1);
        file.Instance(firstLoader, 2).JniGlobal(firstLoader)
            .Instance(firstLoader + 0x100, 2).JniGlobal(firstLoader + 0x100)
            .Class(0x51, "app/Item", super: 1, loader: firstLoader, fields: [("id", HprofFile.Long)])
            .Class(0x52, "app/Item", super: 1, loader: firstLoader + 0x100, fields: [("id", HprofFile.Long)]);
        List<ulong> first = [];
        for (int i = 0; i < perLoader; i++)
        {
            ulong id = 0x1000 + (ulong)i;
            first.Add(id);
            file.Instance(id, 0x51, (HprofFile.Long, (ulong)i));
        }
        List<ulong> second = [];
        for (int i = 0; i < perLoader + 1; i++)
        {
            ulong id = 0x2000 + (ulong)i;
            second.Add(id);
            file.Instance(id, 0x52, (HprofFile.Long, (ulong)i));
        }
        List<ulong> notes = [];
        for (int i = 0; i < noteCount; i++)
        {
            ulong id = 0x3000 + (ulong)i;
            notes.Add(id);
            file.Instance(id, 0x53, (HprofFile.Long, (ulong)i));
        }
        file.Array(0x400, 0x60, [.. first, .. notes]).Array(0x401, 0x60, [.. second]);
        file.Instance(Root, 0x50, (HprofFile.Object, 0x400), (HprofFile.Object, 0x401)).Root(0x03, Root, 1, 1);
        string path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, file.Build(), Cancel);
        return await HprofReader.ReadAsync(path, cancel: Cancel);
    }

    private static Window Host(Control view) => new()
    {
        Width = 1200,
        Height = 800,
        Background = new SolidColorBrush(Color.Parse("#1C1E22")),
        Content = view,
    };

    private static void Settle(Window window)
    {
        for (int settle = 0; settle < 3; settle++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static string[] Texts(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible && words.Bounds is { Width: > 0, Height: > 0 }).Select(words => words.Text).OfType<string>()];

    private static void Picture(Window window, string name, int width, int height)
    {
        string dir = Repo.At("artifacts", "profiler-pictures", "phase3");
        Directory.CreateDirectory(dir);
        using RenderTargetBitmap shot = new(new PixelSize(width, height), new Vector(96, 96));
        shot.Render(window);
        using FileStream png = File.Create(Path.Combine(dir, name + ".png"));
        shot.Save(png, PngBitmapEncoderOptions.Default);
        Assert.True(png.Length > 1000);
    }

    private static string Tool(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
}
