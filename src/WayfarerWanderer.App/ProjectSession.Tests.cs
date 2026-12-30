using System.Net;
using System.Net.Sockets;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Coverage;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>Running and debugging JUnit tests for a session: live progress from the reports as suites finish, and the
/// latest outcome of every test run (the gutter run marks colour themselves from it).</summary>
public sealed partial class ProjectSession
{
    private readonly object testOutcomesGate = new();
    /// <summary>The latest outcome of each method that ran, in each build, module and source set it ran in, the last run at the end. The opened folder's own build is null.</summary>
    private readonly Dictionary<(string ClassName, string MethodName), List<(JvmOwnerKey? Owner, string? Module, string? SourceSet, TestOutcome Outcome)>> latestTestOutcomes = [];
    private CancellationTokenSource? pendingTestDebug;

    /// <summary>Completes once the last test debug has let the workspace go, its build ended with its debugger.</summary>
    private TaskCompletionSource? testDebugEnded;
    private volatile bool testRunActive;

    /// <summary>The selector of the last test run in this session (run or debugged), for Rerun Tests and Run Until Failure.</summary>
    public TestSelector? LastTestSelector { get; internal set; }

    /// <summary>The last completed test run, or null before the first.</summary>
    public TestRunResult? LastTestResult { get; private set; }

    /// <summary>The cases of the last completed test run, for Rerun Failed Tests.</summary>
    public IReadOnlyList<JunitCase> LastTestCases => LastTestResult?.Cases ?? [];

    /// <summary>Whether a test run (not a build or program run) is under way now, run or debugged, for Stop Tests.</summary>
    public bool IsTestRunActive => testRunActive;

    /// <summary>The latest outcome of every test that has run in this session, by class and base method name
    /// (a nested class's <c>$</c> read as <c>.</c>).</summary>
    public IReadOnlyDictionary<(string ClassName, string MethodName), TestOutcome> LatestTestOutcomes
    {
        get
        {
            lock (testOutcomesGate)
            {
                return latestTestOutcomes.ToDictionary(pair => pair.Key, pair => pair.Value[^1].Outcome);
            }
        }
    }

    /// <summary>Raised on the UI thread when the latest test outcomes change, so gutter marks recolour at once.</summary>
    public event Action? TestOutcomesChanged;

    /// <summary>The last outcome of one test method, or null when it has not run in this session. Where <paramref name="module"/> is given it is the one of
    /// that module and <paramref name="sourceSet"/>, as another may have a class of the name; a result whose module or set was not told
    /// counts for each. The build is <paramref name="owner"/>, or the opened folder's own where none is given.</summary>
    public TestOutcome? TestOutcomeFor(string className, string methodName, string? module = null, string? sourceSet = null, JvmOwnerKey? owner = null)
    {
        lock (testOutcomesGate)
        {
            // TryGetValue, never GetValueOrDefault: a missing method must read as "not run" (null), not as
            // (TestOutcome)0, which is Passed.
            return latestTestOutcomes.TryGetValue((NormalizeClass(className), JunitResults.BaseMethodNameOf(methodName)), out var ran) ? LatestOf(ran, SelectionOwners.OfLink(Linked, owner), module, sourceSet) : null;
        }
    }

    /// <summary>The latest of a method's outcomes by where it ran, of those that may be the module's and set's asked for.</summary>
    private static TestOutcome? LatestOf(IReadOnlyList<(JvmOwnerKey? Owner, string? Module, string? SourceSet, TestOutcome Outcome)> ran, JvmOwnerKey? owner, string? module, string? sourceSet)
    {
        for (int at = ran.Count - 1; at >= 0; at--)
        {
            if (SelectionOwners.Same(ran[at].Owner, owner) && (module is null || ran[at].Module is null || ran[at].Module == module) && (sourceSet is null || ran[at].SourceSet is null || ran[at].SourceSet == sourceSet)) return ran[at].Outcome;
        }
        return null;
    }

    /// <summary>The aggregated outcome of a class's tests (<see cref="TestOutcomeFor"/>): failed when any failed, else passed when any passed, else
    /// skipped when any ran; null when none has run in this session.</summary>
    public TestOutcome? TestOutcomeForClass(string className, string? module = null, string? sourceSet = null, JvmOwnerKey? owner = null)
    {
        string wanted = NormalizeClass(className);
        JvmOwnerKey? of = SelectionOwners.OfLink(Linked, owner);
        lock (testOutcomesGate)
        {
            TestOutcome? best = null;
            foreach (((string cls, string _), var ran) in latestTestOutcomes)
            {
                if (!string.Equals(cls, wanted, StringComparison.Ordinal) || LatestOf(ran, of, module, sourceSet) is not { } outcome)
                {
                    continue;
                }
                best = CombineOutcomes(best, outcome);
                if (best == TestOutcome.Failed)
                {
                    break;
                }
            }
            return best;
        }
    }

    private static string NormalizeClass(string className) => className.Replace('$', '.');

    /// <summary>Records one batch of cases as the latest outcomes (within the batch, a failure outweighs a pass, so a
    /// parameterized method that passed once and failed once reads failed) and tells the window.</summary>
    internal void RecordTestCases(IReadOnlyList<JunitCase> cases)
    {
        if (cases.Count == 0)
        {
            return;
        }
        WorkspaceSnapshot? snapshot = Snapshot;
        string? SetOf(JunitCase test, JvmOwnerKey? link) => link is not null ? SelectionOwners.SetRan(Linked, link, test.Module, test.SourceSet)
            : JvmTarget.SetRan(test.Module is { Length: > 0 } of ? snapshot?.Only(of) : null, test.SourceSet);
        Dictionary<((string, string) Method, JvmOwnerKey? Owner, string? Module, string? SourceSet), TestOutcome?> batch = [];
        foreach (JunitCase test in cases)
        {
            JvmOwnerKey? owner = SelectionOwners.OfLink(Linked, test.Owner);
            var key = ((NormalizeClass(test.ClassName), test.BaseMethodName), owner, string.IsNullOrEmpty(test.Module) ? null : test.Module, SetOf(test, owner));
            batch[key] = CombineOutcomes(batch.GetValueOrDefault(key), test.Outcome);
        }
        lock (testOutcomesGate)
        {
            foreach ((var key, TestOutcome? outcome) in batch)
            {
                if (!latestTestOutcomes.TryGetValue(key.Method, out var ran)) latestTestOutcomes[key.Method] = ran = [];
                ran.RemoveAll(one => SelectionOwners.Same(one.Owner, key.Owner) && (one.Module, one.SourceSet) == (key.Module, key.SourceSet));
                ran.Add((key.Owner, key.Module, key.SourceSet, outcome!.Value));
            }
        }
        OnUi(() => TestOutcomesChanged?.Invoke());
    }

    /// <summary>Two outcomes of one method combined: a failure outweighs everything, a pass outweighs a skip, and
    /// with no prior outcome the new one stands as it is (a skipped-only method reads Skipped, never Passed).</summary>
    private static TestOutcome CombineOutcomes(TestOutcome? prior, TestOutcome next) =>
        prior == TestOutcome.Failed || next == TestOutcome.Failed ? TestOutcome.Failed
        : prior == TestOutcome.Passed || next == TestOutcome.Passed ? TestOutcome.Passed
        : next;

    /// <summary>Runs the tests <paramref name="selector"/> selects, reporting each suite's cases through
    /// <paramref name="onProgress"/> as its report lands (and in the Tests window), and the whole run at the end.</summary>
    public Task<TestRunResult> RunTestsAsync(
        TestSelector selector,
        Action<IReadOnlyList<JunitCase>>? onProgress = null,
        CancellationToken cancellationToken = default) =>
        RunTestsAsync(selector, onProgress, null, false, cancellationToken);

    /// <summary>Runs tests as Run does, recording what they run of the project's own code: <see cref="Coverage"/> is then of this run.</summary>
    public Task<TestRunResult> RunTestsWithCoverageAsync(TestSelector selector, CancellationToken cancellationToken = default) =>
        RunTestsAsync(selector, null, null, true, cancellationToken);

    /// <summary>Runs tests, with the profiler in their one JVM where <paramref name="profile"/> says how much it samples.</summary>
    private async Task<TestRunResult> RunTestsAsync(
        TestSelector selector,
        Action<IReadOnlyList<JunitCase>>? onProgress,
        ProfilerReservation? profile,
        bool withCoverage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        CancellationTokenSource running = BeginOperation(cancellationToken);
        TestInvocation? invocation = null;
        string? refusal = null;
        ProcessResult process = new(-1, [], TimeSpan.Zero);
        bool cancelled = false;
        ProfiledTests? profiled = null;
        CancellationTokenRegistration before = default;
        JvmCoverage? coverage = null;
        Task<ProcessResult>? buildTask = null;
        try
        {
            testRunActive = true;
            LastTestSelector = selector;
            SelectedBuild of = profile is null ? await BuildForWorkAsync(WorkSelection.Of(selector), running) : await BuildToProfileAsync(WorkSelection.Of(selector), running);
            WorkspaceSnapshot snapshot = of.Snapshot;
            if (of.IsLink) LastTestSelector = selector = OfItsBuild(selector, of);
            if (profile is not null && JvmProfilingLaunch.WhyNotTests(snapshot, selector) is { } refused)
            {
                throw new ProfilerFailure(refused + ".");
            }
            // A module's tests alone, by the task that has them: a Gradle root project's `test --tests X` would otherwise run in
            // every subproject, and fail in each where the filter matches nothing.
            (JvmTarget? target, string? whyNot) = await JvmTarget.ForTestsAsync(snapshot, selector, running.Token);
            if (whyNot is not null)
            {
                throw profile is null ? (Exception)new TestsRefused(whyNot) : new ProfilerFailure(whyNot);
            }
            LastTestSelector = selector = OfItsSet(selector, target);
            invocation = Invocation(selector, snapshot, FolderOf(of));
            worked = new(of, target);
            if (profile is not null)
            {
                profiled = ProfileTests(worked, selector, profile.Preset);
            }
            if (withCoverage)
            {
                if (JvmCoverage.WhyNot(snapshot, selector) is { } unmeasured)
                {
                    throw new TestsRefused(unmeasured + ".");
                }
                coverage = JvmCoverage.Prepare(Path.Combine(Root, ".wayfarer", "coverage"));
            }
            JvmBuildRequest request = invocation.BuildRequest(profiling: profiled?.JvmArguments, target: target, coverage: coverage?.JvmArgument);
            if (of.IsLink) request = request with { Owner = of.Owner };
            SayOlderModel(of, target?.Module);
            OnUi(() => TestWindow.Reset());
            // A profiled run's build is ended by its recording's end, so the recording is written while its JVM runs. Until its process
            // starts there is none to write: Stop ends the build itself, and no recording is told of.
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            before = profiled is null ? default : running.Token.Register(profiled.Build.Cancel);
            buildTask = build.RunAsync(
                snapshot,
                request,
                output => OnUi(() => BuildWindow.Append(output.Line)),
                profiled?.Build.Token ?? running.Token,
                of.Now,
                () =>
                {
                    before.Unregister();
                    // Pressed as this was asked, Stop is heard here or by the recording, and never by neither.
                    running.Token.ThrowIfCancellationRequested();
                    Starts(running, BuildWindow.Append);
                    started.TrySetResult();
                });
            if (profiled is not null)
            {
                profiled.Running = buildTask;
                await Task.WhenAny(started.Task, buildTask);
                if (started.Task.IsCompleted)
                {
                    FollowProfiled(profiled, buildTask, of, profile!);
                }
            }
            IReadOnlyList<JunitCase> progress = [];
            while (!buildTask.IsCompleted)
            {
                if (running.IsCancellationRequested)
                {
                    break;
                }
                try
                {
                    await Task.Delay(250, running.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (running.IsCancellationRequested)
                {
                    break;
                }
                // Reading reports is file IO over a churning build folder: it runs off this thread, and only the
                // updated snapshot is marshalled to the window.
                IReadOnlyList<JunitCase> available = await Task.Run(invocation.ReadAvailableCases, CancellationToken.None);
                if (available.Count == progress.Count)
                {
                    continue;
                }
                progress = available;
                RecordTestCases(available);
                onProgress?.Invoke(available);
                IReadOnlyList<JunitCase> shown = available;
                OnUi(() => TestWindow.ShowProgress(shown));
            }
            if (profiled is not null)
            {
                // Its recording is written, and its build ended after it, below.
                running.Token.ThrowIfCancellationRequested();
            }
            process = await buildTask;
            // A build that ended by itself as it was told to stop ran only some of the tests.
            running.Token.ThrowIfCancellationRequested();
            if (coverage is not null)
            {
                await ReadCoverageAsync(coverage, snapshot, selector, target?.Of, running.Token);
            }
        }
        catch (Exception refused) when (refused is TestsRefused or CoverageFailure or SelectionRefusedException && profile is null)
        {
            refusal = refused.Message;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is { } why)
        {
            throw why;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            throw;
        }
        finally
        {
            try
            {
                if (profiled is not null)
                {
                    await EndProfiledAsync(profiled, running.Token);
                }
                // The build is awaited to its end before the operation is released, cancelled or not, so nothing is
                // left running (or writing reports) under the next command. A profiled one had its limit above.
                else if (buildTask is not null)
                {
                    try { await buildTask; } catch (Exception) { }
                }
                if (cancelled)
                {
                    PublishTestResult(Cancelled(invocation, selector));
                }
            }
            finally
            {
                if (buildTask is null or { IsCompleted: true })
                {
                    // Stop may be heard at this very moment: it has ended the build, or never will, before what it ends it by is gone.
                    await before.DisposeAsync();
                    profiled?.Build.Dispose();
                    coverage?.Delete();
                }
                testRunActive = false;
                worked = null;
                EndOperation(running);
            }
        }
        if (refusal is not null)
        {
            return RefuseTests(selector, refusal);
        }
        TestRunResult result = invocation!.Complete(process.ExitCode, cancelled);
        PublishTestResult(result);
        return result;
    }

    /// <summary>A selector of a linked build that states it, and its module by its plain id: what comes of the tests is kept as that build's, also where the selector named none.</summary>
    private static TestSelector OfItsBuild(TestSelector selector, SelectedBuild of) =>
        selector with { Owner = of.Owner, BuildSystem = of.Snapshot.BuildSystem, Module = selector.Module.Length > 0 ? of.Name : selector.Module };

    /// <summary>A selector of classes with the source set they were found in, which a rerun of them, and of what failed, goes on with.</summary>
    private static TestSelector OfItsSet(TestSelector selector, JvmTarget? target) =>
        target?.Set is { } set && selector.Scope is TestSelectorScope.Class or TestSelectorScope.Method or TestSelectorScope.Multi ? selector with { SourceSet = set.Name } : selector;

    /// <summary>An invocation of the snapshot's modules, its reports' folder ready: one of its own for each run, in the opened folder whichever build it is of.</summary>
    /// <param name="folder">The build's folder, which its wrapper is run in and Maven's reports are found in.</param>
    private TestInvocation Invocation(TestSelector selector, WorkspaceSnapshot snapshot, string folder)
    {
        TestInvocation invocation = new(Path.Combine(Root, ".wayfarer", "test-results"), folder, selector, [.. snapshot.Modules.Select(module => (module.Id, module.Root))]);
        invocation.Prepare();
        return invocation;
    }

    /// <summary>The result of a run that was cancelled: of one that was still waiting for the model, with nothing run.</summary>
    private TestRunResult Cancelled(TestInvocation? invocation, TestSelector selector) =>
        invocation?.Complete(-1, wasCancelled: true) ?? new TestRunResult(Guid.NewGuid(), Root, selector, -1, [], WasCancelled: true);

    /// <summary>Tests that cannot be run as they were asked for, and why: nothing is started for them.</summary>
    private sealed class TestsRefused(string whyNot) : Exception(whyNot);

    /// <summary>The result of tests that cannot be run as they were asked for, and why in the Build window: nothing was started.</summary>
    private TestRunResult RefuseTests(TestSelector selector, string whyNot)
    {
        OnUi(() => BuildWindow.AppendError(whyNot));
        TestRunResult refused = new(Guid.NewGuid(), Root, selector, 1, [], WasCancelled: false);
        PublishTestResult(refused);
        return refused;
    }

    /// <summary>Runs the tests <paramref name="selector"/> selects under the debugger: the test JVM starts suspended
    /// on a loopback JDWP port Wayfarer chose, and Wayfarer attaches to it as Attach to JVM does, with the window's
    /// breakpoints. The attach waits for the JVM's own <c>Listening for transport dt_socket</c> line (which it prints
    /// the moment the socket binds, without consuming the JDWP handshake), falling back to attaching directly while
    /// the build runs — the adapter retries until its timeout, and its early attempts are plain connection refusals.
    /// A build that ends before any test JVM listens (a compile failure) ends the run with its output and no attach.</summary>
    public async Task<TestRunResult> DebugTestAsync(TestSelector selector, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selector);
        // The workspace operation is reserved for the whole lifecycle — build, attach, debug session and both
        // cleanups — so no other command can start (and collide with a suspended test JVM) in between, and Stop,
        // which cancels the operation, cancels the build and the debugger together.
        CancellationTokenSource running = BeginOperation(cancellationToken);
        pendingTestDebug = running;
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        testDebugEnded = ended;
        testRunActive = true;
        LastTestSelector = selector;
        TestInvocation? invocation = null;
        string? refusal = null;
        ProcessResult process = new(-1, [], TimeSpan.Zero);
        bool cancelled = false;
        // Why no debugger came to a JVM that waits for one, which is what the run came to, and not that its build was ended for it.
        string? unattached = null;
        Task<ProcessResult>? buildTask = null;
        Task? attachTask = null;
        CancellationTokenSource? attachCancel = null;
        try
        {
            SelectedBuild of = await BuildForWorkAsync(WorkSelection.Of(selector), running);
            WorkspaceSnapshot snapshot = of.Snapshot;
            if (of.IsLink) LastTestSelector = selector = OfItsBuild(selector, of);
            (JvmTarget? target, string? whyNot) = await JvmTarget.ForTestsAsync(snapshot, selector, running.Token);
            if (whyNot is not null)
            {
                throw new TestsRefused(whyNot);
            }
            LastTestSelector = selector = OfItsSet(selector, target);
            invocation = Invocation(selector, snapshot, FolderOf(of));
            worked = new(of, target);
            int port = FreeLoopbackPort();
            JvmBuildRequest request = invocation.BuildRequest(debugPort: port, target: target);
            if (of.IsLink) request = request with { Owner = of.Owner };
            SayOlderModel(of, target?.Module);
            var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            OnUi(() => TestWindow.Reset());
            buildTask = build.RunAsync(
                snapshot,
                request,
                output =>
                {
                    OnUi(() => BuildWindow.Append(output.Line));
                    if (output.Line.Contains("Listening for transport dt_socket", StringComparison.Ordinal))
                    {
                        listening.TrySetResult();
                    }
                },
                running.Token,
                of.Now,
                () => Starts(running, BuildWindow.Append));
            bool attached = false;
            int attachAttempts = 0;
            const int maxAttachAttempts = 6;
            while (!attached && !buildTask.IsCompleted && !running.IsCancellationRequested)
            {
                Task announced = await Task.WhenAny(listening.Task, buildTask, Task.Delay(3000, running.Token));
                if (running.IsCancellationRequested || buildTask.IsCompleted || announced == buildTask)
                {
                    break;
                }
                attachAttempts++;
                attachCancel?.Dispose();
                attachCancel = CancellationTokenSource.CreateLinkedTokenSource(running.Token);
                attachTask = AttachDebugForTestAsync(of, target, "127.0.0.1", port, timeoutMs: 60000, startupCancel: attachCancel.Token,
                    reservedOperation: running);
                Task<bool> readyTask = WaitForDebugStartAsync(running.Token);
                Task first = await Task.WhenAny(readyTask, buildTask);
                if (first == buildTask)
                {
                    // The build ended first (a compile failure): end this attach attempt rather than leave it
                    // retrying a port nothing will listen on; the operation itself stays ours to release below.
                    attachCancel.Cancel();
                    try { await attachTask; } catch (Exception) { }
                    break;
                }
                bool ready;
                try
                {
                    ready = await readyTask;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (ready)
                {
                    attached = true;
                    break;
                }
                try { await attachTask; } catch (Exception) { }
                if (running.IsCancellationRequested || buildTask.IsCompleted)
                {
                    break;
                }
                if (listening.Task.IsCompleted || attachAttempts >= maxAttachAttempts)
                {
                    // The JVM announced its socket (or the retry budget ran out) and attach still failed:
                    // cancel the build too rather than hold the workspace forever on a suspended JVM.
                    unattached = LastDebugError ?? "No debugger could be attached to the tests.";
                    running.Cancel();
                    break;
                }
                // Nothing has listened yet (a slow compile): attach again while the build runs.
            }
            if (attached && attachTask is not null)
            {
                IReadOnlyList<JunitCase> progress = [];
                while (!attachTask.IsCompleted && !running.IsCancellationRequested)
                {
                    Task delay = Task.Delay(250, running.Token);
                    await Task.WhenAny(attachTask, delay);
                    if (attachTask.IsCompleted || running.IsCancellationRequested)
                    {
                        break;
                    }
                    IReadOnlyList<JunitCase> available = await Task.Run(invocation.ReadAvailableCases, CancellationToken.None);
                    if (available.Count != progress.Count)
                    {
                        progress = available;
                        RecordTestCases(available);
                        IReadOnlyList<JunitCase> shown = available;
                        OnUi(() => TestWindow.ShowProgress(shown));
                    }
                }
                try { await attachTask; } catch (Exception) { }
                if (!buildTask.IsCompleted && !running.IsCancellationRequested)
                {
                    // The debug session is over (the test JVM exited, or the person stopped it): give the build a
                    // moment to finish writing its reports, then stop it rather than hang on a suspended fork.
                    Task finished = await Task.WhenAny(buildTask, Task.Delay(5000, running.Token));
                    if (finished != buildTask && !buildTask.IsCompleted)
                    {
                        running.Cancel();
                    }
                }
            }
            try
            {
                process = await buildTask;
                cancelled = running.IsCancellationRequested && unattached is null;
            }
            catch (OperationCanceledException) when (EndedBefore(running) is null)
            {
                cancelled = unattached is null;
                process = new ProcessResult(cancelled ? -1 : 1, [], TimeSpan.Zero);
            }
            catch (Exception error)
            {
                string said = EndedBefore(running)?.Message ?? error.Message;
                OnUi(() => BuildWindow.AppendError(said));
                process = new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, said)], TimeSpan.Zero);
            }
        }
        catch (Exception refused) when (refused is TestsRefused or SelectionRefusedException)
        {
            refusal = refused.Message;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is { } why)
        {
            throw why;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            running.Cancel();
            process = new ProcessResult(-1, [], TimeSpan.Zero);
        }
        finally
        {
            // Both the build and any debug session are awaited to their end before the operation is released,
            // however this run ended — cancelled, failed to attach, or finished. One that still runs here is told to end
            // first: a JVM that waits for a debugger would keep its build, and this, forever.
            if (attachTask is { IsCompleted: false } || buildTask is { IsCompleted: false })
            {
                running.Cancel();
            }
            if (attachTask is not null)
            {
                try { await attachTask; } catch (Exception) { }
            }
            if (buildTask is not null)
            {
                try { await buildTask; } catch (Exception) { }
            }
            attachCancel?.Dispose();
            pendingTestDebug = null;
            testRunActive = false;
            worked = null;
            EndOperation(running);
            ended.TrySetResult();
        }
        if (refusal is not null)
        {
            return RefuseTests(selector, refusal);
        }
        TestRunResult result = invocation is null ? Cancelled(null, selector) : invocation.Complete(process.ExitCode, cancelled);
        PublishTestResult(result);
        return result;
    }

    /// <summary>Makes an ended run the session's last one and shows it, naming in the build output each suite whose
    /// report could not be read.</summary>
    private void PublishTestResult(TestRunResult result)
    {
        LastTestResult = result;
        RecordTestCases(result.Cases);
        OnUi(() =>
        {
            foreach (string suite in result.UnreadableSuites)
            {
                BuildWindow.AppendError($"The test report of {suite} could not be read, so its results are missing.");
            }
            TestWindow.OwnerCalled = owner => SelectionOwners.Called(Linked, owner);
            TestWindow.Show(result);
            TestsEnded?.Invoke(result);
        });
    }

    /// <summary>Publishes a combined multi-module test result (e.g. from Rerun Failed across several modules)
    /// so every module's cases stay visible and eligible for further reruns.</summary>
    internal void PublishCombinedTestResult(TestRunResult combined)
    {
        LastTestResult = combined;
        RecordTestCases(combined.Cases);
        OnUi(() =>
        {
            TestWindow.OwnerCalled = owner => SelectionOwners.Called(Linked, owner);
            TestWindow.Show(combined);
        });
    }

    /// <summary>A loopback port free right now, for a test JVM's JDWP agent to listen on.</summary>
    private static int FreeLoopbackPort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
