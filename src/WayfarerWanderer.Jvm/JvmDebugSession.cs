using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using Passenger.Dap;

namespace WayfarerWanderer.Jvm;

/// <summary>A stack frame: <see cref="Name"/> is <c>Type.method</c>; <see cref="Id"/> asks for its variables while the
/// target stays suspended.</summary>
public sealed record JvmDebugFrame(string Name, string? Path, int Line)
{
    public int Id { get; init; }

    public string Method { get; init; } = string.Empty;

    public string Type { get; init; } = string.Empty;

    /// <summary>As IntelliJ lists a frame: <c>main:7, Main (com.example)</c>.</summary>
    public string Display
    {
        get
        {
            string type = Type.Length > 0 ? Type : Name.Contains('.') ? Name[..Name.LastIndexOf('.')] : Name;
            string method = Method.Length > 0 ? Method : Name[(Name.LastIndexOf('.') + 1)..];
            int dot = type.LastIndexOf('.');
            string simple = type[(dot + 1)..];
            string place = Line > 0 ? $"{method}:{Line}, {simple}" : $"{method}, {simple}";
            return dot > 0 ? $"{place} ({type[..dot]})" : place;
        }
    }
}

public sealed record JvmDebugThread(long Id, string Name, string Group, string Status, bool Suspended)
{
    /// <summary>As IntelliJ names a thread: <c>"main"@1 in group "main": RUNNING</c>.</summary>
    public string Display => Group.Length > 0 ? $"\"{Name}\"@{Id} in group \"{Group}\": {Status}" : $"\"{Name}\"@{Id}: {Status}";
}

/// <summary>A variable, field, element or evaluated value; <see cref="Reference"/> is not 0 when it has children.</summary>
public sealed record JvmDebugVariable(string Name, string Value, string Type, int Reference);

/// <summary>A completion for the evaluate box: <see cref="Text"/> replaces <see cref="Length"/> characters from <see cref="Start"/>.</summary>
public sealed record JvmDebugCompletion(string Label, string Text, string Kind, string Detail, int Start, int Length);

/// <summary>One call on the stopped line that Smart Step Into can step into, in call order.</summary>
public sealed record JvmStepInTarget(int Id, string Label, string ClassName, string MethodName, string Signature);

public sealed record JvmDebugPause(IReadOnlyList<JvmDebugFrame> Frames, IReadOnlyList<string> Locals)
{
    public long ThreadId { get; init; }

    public string? Exception { get; init; }
    public string Reason { get; init; } = string.Empty;

    public IReadOnlyList<JvmDebugThread> Threads { get; init; } = [];

    /// <summary>The top frame's variables, <see cref="Locals"/> as rows.</summary>
    public IReadOnlyList<JvmDebugVariable> Variables { get; init; } = [];
}

/// <summary>One debug session: a launched or attached JVM, the JDK's JDI adapter speaking DAP to it, and the state a
/// caller waits on (ready, paused, stopped) rather than reading events apart. Launch and attach take the same path up to
/// the request that starts them, breakpoints set before the session is ready are held and set after, and a wait for a
/// stop or the end returns once either has happened. The DAP conversation is a seam (<see cref="IDapTransportFactory"/>),
/// so a test drives the whole session in memory without a JDK.</summary>
public sealed partial class JvmDebugSession : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1);
    private readonly CancellationTokenSource stopping = new();
    private readonly IJvmProgramHost host;
    private readonly IDapTransportFactory transports;
    private readonly JvmBuild build;
    private readonly Lock pendingGate = new();
    private readonly Dictionary<string, int[]> pendingBreakpoints = new(PathNames.Comparer);
    private IJvmProgram? target;
    private IDapTransport? transport;
    private DapConnection? connection;
    private long thread;
    private int ended;
    private int started;
    private int ready;
    private int settingsLive;
    private int stopCount;
    private JvmDebugPause? lastPause;
    private volatile bool remoteTerminated;
    private volatile bool asked;

    /// <param name="host">Where the target runs; its output goes to <see cref="Output"/> through pipes when none is given.</param>
    /// <param name="transports">The DAP conversation to the JDI adapter; the real adapter process when none is given.</param>
    /// <param name="build">What compiles a program before it is launched; the wrapper itself when none is given.</param>
    public JvmDebugSession(IJvmProgramHost? host = null, IDapTransportFactory? transports = null, JvmBuild? build = null)
    {
        this.build = build ?? new JvmBuild();
        this.host = host ?? new PipedProgramHost(line => Output?.Invoke(line));
        this.transports = transports ?? new DebugAdapterTransportFactory();
    }

    public event Action<JvmDebugPause>? Paused;
    public event Action<string>? Output;
    public event Action? Ended;

    /// <summary>The target's exit code, once it has ended on its own.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>The end of the program this session launched, with its exit code; null before it runs, or for one attached to.</summary>
    public Task<int>? TargetExited => target?.Exited;

    /// <summary>The process id of the JVM this session launched, while it runs; null for one it attached to, whose JDWP
    /// socket does not say which process answers it.</summary>
    public int? LocalProcessId => target is { Exited.IsCompleted: false } launched ? launched.ProcessId : null;

    /// <summary>Whether this session attached to an already-running JVM over JDWP rather than launching one.</summary>
    public bool IsAttached { get; private set; }

    /// <summary>The host this session attached to, kept after detach so it can reattach there.</summary>
    public string? AttachedHost { get; private set; }

    /// <summary>The port this session attached to, kept after detach so it can reattach there.</summary>
    public int? AttachedPort { get; private set; }

    /// <summary>Whether the target VM lets the adapter read method bytecode (Smart Step Into needs it).</summary>
    public bool CanGetBytecodes { get; private set; }

    /// <summary>Whether the target VM lets the adapter read a class's constant pool (Smart Step Into needs it).</summary>
    public bool CanGetConstantPool { get; private set; }

    /// <summary>Whether Smart Step Into can be offered on this target.</summary>
    public bool CanSmartStepInto => CanGetBytecodes && CanGetConstantPool;

    /// <summary>Whether the target VM can pop frames (Drop Frame / Reset Frame).</summary>
    public bool CanPopFrames { get; private set; }

    /// <summary>The class patterns a normal step will not enter, sent to the adapter as the session starts or
    /// attaches (before any stop can happen) and again by <see cref="SetStepFiltersAsync"/>: the defaults in
    /// <see cref="JvmStepFilters"/> until the window sets the person's. An empty list enters every class.</summary>
    public IReadOnlyList<string> StepFilters { get; set; } = JvmStepFilters.Defaults;

    /// <summary>Whether a breakpoint condition that cannot be evaluated stops the program (with its error in
    /// the Debug console), as it always has; off, the error is still said there and the program goes on (a log
    /// expression's error still stops it). Sent with the step filters at start and attach, and again by
    /// <see cref="SetStopOnConditionErrorAsync"/>.</summary>
    public bool StopOnConditionError { get; set; } = true;

    private void CaptureCapabilities(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return;
        if (body.TryGetProperty("canGetBytecodes", out JsonElement bytecodes) &&
            bytecodes.ValueKind is JsonValueKind.True or JsonValueKind.False)
            CanGetBytecodes = bytecodes.GetBoolean();
        if (body.TryGetProperty("canGetConstantPool", out JsonElement pool) &&
            pool.ValueKind is JsonValueKind.True or JsonValueKind.False)
            CanGetConstantPool = pool.GetBoolean();
        if (body.TryGetProperty("canPopFrames", out JsonElement pop) &&
            pop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            CanPopFrames = pop.GetBoolean();
    }

    /// <summary>Whether the target has attached and its breakpoints and configuration are set: breakpoints can be sent now.</summary>
    public bool IsReady => Volatile.Read(ref ready) != 0;

    /// <summary>Whether the target is suspended at a stop that has not been resumed.</summary>
    public bool IsPaused => Volatile.Read(ref lastPause) is not null;

    /// <summary>The latest stop, cleared when execution resumes.</summary>
    public JvmDebugPause? LastPause => Volatile.Read(ref lastPause);

    /// <summary>How many stops this session has had, counted as they arrive so a wait taken before one never misses it.</summary>
    public int StopCount => Volatile.Read(ref stopCount);

    /// <summary>Whether the session has ended.</summary>
    public bool HasEnded => Volatile.Read(ref ended) != 0;

    /// <summary>The thread steps and Continue act on: the one that stopped, or the one chosen since.</summary>
    public long CurrentThread
    {
        get => Interlocked.Read(ref thread);
        set => Interlocked.Exchange(ref thread, value);
    }

    /// <summary>Source roots of builds that the program is not of: a file in one is not taken for the program's by its name and package. Set before the start.</summary>
    public IReadOnlyList<string> SourcesOfOthers { get; set; } = [];

    /// <summary>Starts what a configuration names in <paramref name="snapshot"/> (<see cref="JvmTarget.Resolve"/>) under the debugger.</summary>
    public async Task StartAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration,
        IReadOnlyDictionary<string, int[]> breakpoints, CancellationToken cancellationToken = default) =>
        await StartAsync(await DebugTargetAsync(snapshot, configuration, cancellationToken).ConfigureAwait(false), configuration, breakpoints, null, null, cancellationToken).ConfigureAwait(false);

    /// <summary>What a configuration debugs: the program itself, though the configuration runs it by a task of the build's own.</summary>
    /// <exception cref="InvalidDataException">It cannot be told, and why.</exception>
    public static Task<JvmTarget> DebugTargetAsync(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return JvmTarget.ResolveAsync(snapshot, configuration with { BuildTask = string.Empty }, cancel);
    }

    /// <summary>Told last of all before the program of a target is started, after it was asked whether it may; what it throws keeps it from starting.</summary>
    public Action? ProgramStarts { get; set; }

    /// <summary>Whether the program is started on the classes there are, with no build first: a copy beside one that runs on them. Set before the start.</summary>
    public bool AsBuilt { get; set; }

    /// <summary>Compiles a target and starts its program under the debugger. Whether it may still start is asked, of the snapshot there is
    /// <paramref name="now"/>, where the adapter starts and again where the program does (<see cref="JvmLaunch.Ready"/>).</summary>
    public async Task StartAsync(JvmTarget debugged, JvmLaunchConfiguration configuration, IReadOnlyDictionary<string, int[]> breakpoints,
        string? uiInspectorAgent, Func<WorkspaceSnapshot?>? now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(debugged);
        WorkspaceSnapshot snapshot = debugged.Snapshot;
        WorkspaceTrust.Check(snapshot.Root);
        using var startup = BeginStartup(cancellationToken);
        CancellationToken cancel = startup.Token;
        await lifecycle.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            ProcessStartInfo launch = await DirectJvmLaunchAdapter.ResolvedCommandAsync(debugged, configuration, cancel, build,
                line => Output?.Invoke(line.Line), now, AsBuilt).ConfigureAwait(false);
            IReadOnlyList<string> roots = await Task.Run(debugged.SourceFolders, cancel).ConfigureAwait(false);

            Action ready = JvmLaunch.Ready(debugged, configuration, direct: true, now, cancel);
            DapConnection dap = await ConnectAsync(snapshot, ready, cancel).ConfigureAwait(false);

            // The adapter listens and the target connects out to it, so the target never exposes a
            // JDWP port. The adapter accepts one connection and then stops listening.
            Listen(dap);
            dap.Start();
            await dap.RequestAsync("initialize", InitializeArguments, cancel).ConfigureAwait(false);
            var listening = await dap.RequestAsync<JsonElement>("listen", new { }, cancel).ConfigureAwait(false);
            int port = listening.GetProperty("port").GetInt32();

            launch.ArgumentList.Insert(0, $"-agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:{port}");
            if (!string.IsNullOrWhiteSpace(uiInspectorAgent) && JvmUiInspector.SupportsJavaExecutable(launch.FileName))
            {
                launch.ArgumentList.Insert(1, uiInspectorAgent);
            }
            target = await host.StartAsync(launch, ProgramStarts is { } starts ? ready + starts : ready, cancel).ConfigureAwait(false);
            Task exited = target.Exited;

            Task<JsonElement> attach = dap.RequestAsync<JsonElement>("attach",
                SourcesOfOthers.Count == 0 ? new { sourcePaths = roots } : (object)new { sourcePaths = roots, otherPaths = SourcesOfOthers }, cancel);
            if (await Task.WhenAny(attach, exited).WaitAsync(TimeSpan.FromSeconds(45), cancel).ConfigureAwait(false) == exited)
            {
                _ = attach.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw new InvalidOperationException($"Java exited with code {target.Exited.Result} before the debugger attached.");
            }
            CaptureCapabilities(await attach.ConfigureAwait(false));
            await SendDebuggerSettingsAsync(dap, cancel).ConfigureAwait(false);
            foreach (var (path, lines) in breakpoints)
                await SetBreakpointsAsync(dap, path, lines, cancel).ConfigureAwait(false);
            await SyncAsync(dap, cancel).ConfigureAwait(false);
            // Reconciled once more before configurationDone lets the program stop, so a change made while this
            // session was starting (held in the wanted values below) is what the adapter starts with.
            await SendDebuggerSettingsAsync(dap, cancel).ConfigureAwait(false);
            await dap.RequestAsync("configurationDone", new { }, cancel).ConfigureAwait(false);
            await MarkReadyAsync(dap, cancel).ConfigureAwait(false);
            _ = ObserveEndAsync(exited, TransportCompletion());
        }
        catch
        {
            await CleanupAsync().ConfigureAwait(false);
            throw;
        }
        finally { lifecycle.Release(); }
    }

    /// <summary>Attaches to an already-running JVM listening for JDWP connections at
    /// <paramref name="host"/>:<paramref name="port"/> (e.g. <c>-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=*:5005</c>). Where what runs in it is known (<paramref name="debugged"/>, a test's), its own sources are looked in first.
    /// <paramref name="look"/> is asked where the adapter starts, beside trust in the model's folder: what it throws keeps it from starting.</summary>
    public async Task AttachAsync(WorkspaceSnapshot snapshot, string host, int port,
        IReadOnlyDictionary<string, int[]> breakpoints, int timeoutMs = 15000, CancellationToken cancellationToken = default, JvmTarget? debugged = null, Action? look = null)
    {
        WorkspaceTrust.Check(snapshot.Root);
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host must not be empty.", nameof(host));
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        using var startup = BeginStartup(cancellationToken);
        IsAttached = true;
        CancellationToken cancel = startup.Token;
        await lifecycle.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // What runs there was started elsewhere: it needs no model, only that this is still wanted and trusted.
            DapConnection dap = await ConnectAsync(snapshot, () =>
            {
                cancel.ThrowIfCancellationRequested();
                WorkspaceTrust.Check(snapshot.Root);
                look?.Invoke();
            }, cancel).ConfigureAwait(false);
            TaskCompletionSource terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Listen(dap);
            dap.OnEvent<JsonElement>("terminated", _ =>
            {
                remoteTerminated = true;
                terminated.TrySetResult();
            });
            dap.Start();
            await dap.RequestAsync("initialize", InitializeArguments, cancel).ConfigureAwait(false);

            IReadOnlyList<string> roots = debugged is null ? [.. snapshot.Modules.SelectMany(m => m.SourceRoots).Select(r => r.Path).Distinct(PathNames.Comparer)]
                : await Task.Run(debugged.SourceFolders, cancel).ConfigureAwait(false);
            int clampedTimeout = Math.Clamp(timeoutMs, 1000, 60000);
            CaptureCapabilities(await dap.RequestAsync<JsonElement>("attach",
                SourcesOfOthers.Count == 0 ? new { host = host.Trim(), port, timeout = clampedTimeout, sourcePaths = roots }
                    : (object)new { host = host.Trim(), port, timeout = clampedTimeout, sourcePaths = roots, otherPaths = SourcesOfOthers }, cancel).ConfigureAwait(false));
            AttachedHost = host.Trim();
            AttachedPort = port;
            await SendDebuggerSettingsAsync(dap, cancel).ConfigureAwait(false);
            foreach (var (path, lines) in breakpoints)
                await SetBreakpointsAsync(dap, path, lines, cancel).ConfigureAwait(false);
            await SyncAsync(dap, cancel).ConfigureAwait(false);
            await SendDebuggerSettingsAsync(dap, cancel).ConfigureAwait(false);
            await dap.RequestAsync("configurationDone", new { }, cancel).ConfigureAwait(false);
            await MarkReadyAsync(dap, cancel).ConfigureAwait(false);
            _ = ObserveEndAsync(terminated.Task, TransportCompletion());
        }
        catch
        {
            await CleanupAsync().ConfigureAwait(false);
            throw;
        }
        finally { lifecycle.Release(); }
    }

    private static readonly object InitializeArguments = new { adapterID = "wayfarer-jdi", linesStartAt1 = true, pathFormat = "path" };

    /// <summary>Marks this session started (one launch per session), linked to the caller's token and to stopping.</summary>
    private CancellationTokenSource BeginStartup(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("Create a new debugger for each launch.");
        return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
    }

    private async Task<DapConnection> ConnectAsync(WorkspaceSnapshot snapshot, Action ready, CancellationToken cancel)
    {
        transport = await transports.StartAsync(snapshot, ready, line => Output?.Invoke(line), cancel).ConfigureAwait(false);
        return connection = transport.Connection;
    }

    /// <summary>Completes when the adapter has ended or its conversation has: a reader stopped on EOF or a broken message
    /// can answer nothing more though the adapter and the debuggee live on. Asked once the connection has started.</summary>
    private Task TransportCompletion() => transport is { } open
        ? Task.WhenAny(open.Completion, open.Connection.Completion)
        : Task.CompletedTask;

    /// <summary>Breakpoints can be sent now; those held meanwhile are set, each as it was last given.</summary>
    private async Task MarkReadyAsync(DapConnection dap, CancellationToken cancel)
    {
        KeyValuePair<string, int[]>[] pending;
        lock (pendingGate)
        {
            Volatile.Write(ref ready, 1);
            pending = [.. pendingBreakpoints];
            pendingBreakpoints.Clear();
        }
        await SyncAsync(dap, cancel).ConfigureAwait(false);
        foreach (var (path, lines) in pending)
            await SetBreakpointsAsync(dap, path, lines, cancel).ConfigureAwait(false);
    }

    /// <summary>Sets or clears a file's breakpoints, or holds them until the session is ready.</summary>
    public async Task UpdateBreakpointsAsync(string path, int[] lines)
    {
        lock (pendingGate)
        {
            if (!IsReady)
            {
                pendingBreakpoints[path] = lines;
                return;
            }
        }
        await SetBreakpointsAsync(path, lines).ConfigureAwait(false);
    }

    public Task SetBreakpointsAsync(string path, int[] lines) =>
        SetBreakpointsAsync(Active(), path, lines, stopping.Token);

    private static Task SetBreakpointsAsync(DapConnection dap, string path, int[] lines, CancellationToken token) =>
        dap.RequestAsync("setBreakpoints", new { source = new { path = Path.GetFullPath(path) },
            breakpoints = lines.Distinct().Select(line => new { line }) }, token);

    /// <summary>
    /// Waits until a stop past <paramref name="beforeStops"/> or the session's end, whichever comes first, at most
    /// <paramref name="limit"/>; a timeout leaves the program running and returns normally.
    /// </summary>
    public async Task WaitForStopOrEndAsync(int beforeStops, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (StopCount > beforeStops || HasEnded)
        {
            return;
        }
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPaused(JvmDebugPause _)
        {
            if (StopCount > beforeStops) done.TrySetResult();
        }
        void OnEnded() => done.TrySetResult();
        Paused += OnPaused;
        Ended += OnEnded;
        try
        {
            if (StopCount > beforeStops || HasEnded)
            {
                return;
            }
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            wait.CancelAfter(limit);
            try
            {
                await done.Task.WaitAsync(wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Timed out while the program still runs; the caller reports what it has.
            }
        }
        finally
        {
            Paused -= OnPaused;
            Ended -= OnEnded;
        }
    }

    public Task ContinueAsync() => ResumeAsync("continue");
    public Task StepIntoAsync() => ResumeAsync("stepIn");
    public Task StepOverAsync() => ResumeAsync("next");
    public Task StepOutAsync() => ResumeAsync("stepOut");

    /// <summary>Steps into the next call with no class exclusions, so a <c>java.*</c> callee is entered too.</summary>
    public Task ForceStepIntoAsync() => ResumeAsync("stepIn", new { threadId = CurrentThread, force = true });

    /// <summary>Steps over with every breakpoint disabled for the step; the adapter restores them at the stop.</summary>
    public Task ForceStepOverAsync() => ResumeAsync("next", new { threadId = CurrentThread, force = true });

    /// <summary>The calls on a stopped frame's line, in call order, for Smart Step Into.</summary>
    public async Task<IReadOnlyList<JvmStepInTarget>> StepInTargetsAsync(int frameId)
    {
        var body = await Active().RequestAsync<JsonElement>("stepInTargets", new { frameId }, stopping.Token).ConfigureAwait(false);
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("targets", out JsonElement targets) || targets.ValueKind != JsonValueKind.Array)
            return [];
        return [.. targets.EnumerateArray().Select(item => new JvmStepInTarget(
            item.GetProperty("id").GetInt32(),
            item.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "",
            item.TryGetProperty("className", out var owner) ? owner.GetString() ?? "" : "",
            item.TryGetProperty("methodName", out var name) ? name.GetString() ?? "" : "",
            item.TryGetProperty("signature", out var signature) ? signature.GetString() ?? "" : ""))];
    }

    /// <summary>Steps into one target from <see cref="StepInTargetsAsync"/>; if that call is not reached
    /// before the line finishes, the adapter stops at the next line instead.</summary>
    public Task StepIntoTargetAsync(int targetId) => ResumeAsync("stepIn", new { threadId = CurrentThread, targetId });

    /// <summary>Drops a frame (Reset Frame): execution rewinds to that frame's call site and a
    /// <c>restart</c> stop follows through <see cref="Paused"/>.</summary>
    public Task DropFrameAsync(int frameId) =>
        Active().RequestAsync("restartFrame", new { frameId }, stopping.Token);

    /// <summary>Sends the step filters and whether a condition's error stops, before breakpoints are set and
    /// before <c>configurationDone</c> lets the program stop: patterns the adapter cannot take are left out
    /// here, so none it is sent can break a step.</summary>
    private async Task SendDebuggerSettingsAsync(DapConnection dap, CancellationToken cancel)
    {
        await dap.RequestAsync("setStepFilters", new { filters = JvmStepFilters.ValidOnly(StepFilters) }, cancel).ConfigureAwait(false);
        await dap.RequestAsync("setStopOnConditionError", new { stop = StopOnConditionError }, cancel).ConfigureAwait(false);
        Volatile.Write(ref settingsLive, 1);
    }

    /// <summary>Sets both debugger settings the person just changed at once, as the values this session wants:
    /// sending them waits until the adapter is connected (in a live session at once; while one is starting, not
    /// at all, and the start reconciles them once before <c>configurationDone</c>). Neither setting is left
    /// behind the other by a send that fails here, as one sent before the other used to leave the second.</summary>
    public Task SetDebuggerSettingsAsync(IReadOnlyList<string> filters, bool stopOnConditionError)
    {
        StepFilters = JvmStepFilters.ValidOnly(filters);
        StopOnConditionError = stopOnConditionError;
        return Volatile.Read(ref settingsLive) == 0 ? Task.CompletedTask : SendDebuggerSettingsAsync(Active(), stopping.Token);
    }

    /// <summary>Replaces the class patterns a normal step will not enter, on this live session at once (held as
    /// the wanted value only, while this session is starting); patterns it cannot take are left out rather than sent.</summary>
    public Task SetStepFiltersAsync(IReadOnlyList<string> filters) => SetDebuggerSettingsAsync(filters, StopOnConditionError);

    /// <summary>Sets, on this live session at once (held as the wanted value only, while this session is starting),
    /// whether a breakpoint condition that cannot be evaluated stops the program or is only said in the Debug
    /// console while it goes on.</summary>
    public Task SetStopOnConditionErrorAsync(bool stop) => SetDebuggerSettingsAsync(StepFilters, stop);

    /// <summary>Detaches from an attached JVM, leaving it running: the adapter disposes its JDWP
    /// connection without exiting the target, and this session ends.</summary>
    public async Task DetachAsync()
    {
        if (!IsAttached)
            throw new InvalidOperationException("Detach is only available for a session attached to a running JVM.");
        if (connection is { } current && !remoteTerminated)
        {
            try
            {
                using CancellationTokenSource detach = new(TimeSpan.FromSeconds(5));
                await current.RequestAsync("disconnect", new { }, detach.Token).ConfigureAwait(false);
                remoteTerminated = true;
            }
            catch
            {
                // Best effort: StopAsync below tears the adapter down either way.
            }
        }
        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>Suspends every thread; <see cref="Paused"/> follows with the main thread's stack.</summary>
    public Task PauseAsync() => Active().RequestAsync("pause", new { }, stopping.Token);

    private Task ResumeAsync(string command, object? arguments = null)
    {
        Volatile.Write(ref lastPause, null);
        return Active().RequestAsync(command, arguments ?? new { threadId = CurrentThread }, stopping.Token);
    }

    public async Task<IReadOnlyList<JvmDebugThread>> ThreadsAsync()
    {
        var body = await Active().RequestAsync<JsonElement>("threads", new { }, stopping.Token).ConfigureAwait(false);
        return [.. body.GetProperty("threads").EnumerateArray().Select(item => new JvmDebugThread(
            item.GetProperty("id").GetInt64(), item.GetProperty("name").GetString() ?? "",
            item.TryGetProperty("group", out var group) ? group.GetString() ?? "" : "",
            item.TryGetProperty("status", out var status) ? status.GetString() ?? "" : "",
            item.TryGetProperty("suspended", out var suspended) && suspended.GetBoolean()))];
    }

    /// <summary>A suspended thread's frames, top first; none for one that runs.</summary>
    public async Task<IReadOnlyList<JvmDebugFrame>> FramesAsync(long threadId)
    {
        var stack = await Active().RequestAsync<JsonElement>("stackTrace", new { threadId }, stopping.Token).ConfigureAwait(false);
        return [.. stack.GetProperty("stackFrames").EnumerateArray().Select(item => new JvmDebugFrame(
            item.GetProperty("name").GetString()!,
            item.TryGetProperty("source", out var source) ? source.GetProperty("path").GetString() : null,
            item.GetProperty("line").GetInt32())
        {
            Id = item.GetProperty("id").GetInt32(),
            Method = item.TryGetProperty("method", out var method) ? method.GetString() ?? "" : "",
            Type = item.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
        })];
    }

    /// <summary>A frame's variables (by its <see cref="JvmDebugFrame.Id"/>), or an object's or array's children.</summary>
    public async Task<IReadOnlyList<JvmDebugVariable>> VariablesAsync(int reference)
    {
        var body = await Active().RequestAsync<JsonElement>("variables", new { variablesReference = reference }, stopping.Token).ConfigureAwait(false);
        return [.. body.GetProperty("variables").EnumerateArray().Select(value => new JvmDebugVariable(
            value.GetProperty("name").GetString() ?? "", value.GetProperty("value").GetString() ?? "",
            value.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
            value.TryGetProperty("variablesReference", out var children) ? children.GetInt32() : 0))];
    }

    /// <summary>
    /// An expression's or code fragment's value in a frame; a <see cref="DapException"/> says why it has none.
    /// The "hover" context refuses anything with side effects: assignments, calls and object creation.
    /// </summary>
    public async Task<JvmDebugVariable> EvaluateAsync(string expression, int frameId, string context = "watch")
    {
        var body = await Active().RequestAsync<JsonElement>("evaluate", new { expression, frameId, context }, stopping.Token).ConfigureAwait(false);
        return new JvmDebugVariable(expression, body.GetProperty("result").GetString() ?? "",
            body.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
            body.TryGetProperty("variablesReference", out var children) ? children.GetInt32() : 0);
    }

    /// <summary>Sets a row of the variables tree (a frame's local, a field or an element) to an expression's value.</summary>
    public async Task<JvmDebugVariable> SetVariableAsync(int reference, string name, string value)
    {
        var body = await Active().RequestAsync<JsonElement>("setVariable", new { variablesReference = reference, name, value }, stopping.Token).ConfigureAwait(false);
        return new JvmDebugVariable(name, body.GetProperty("value").GetString() ?? "",
            body.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
            body.TryGetProperty("variablesReference", out var children) ? children.GetInt32() : 0);
    }

    /// <summary>Completions at a caret (0-based) in the evaluate box: members after a dot, otherwise the names in scope.</summary>
    public async Task<IReadOnlyList<JvmDebugCompletion>> CompletionsAsync(string text, int caret, int frameId)
    {
        var body = await Active().RequestAsync<JsonElement>("completions", new { text, column = caret + 1, frameId }, stopping.Token).ConfigureAwait(false);
        return [.. body.GetProperty("targets").EnumerateArray().Select(item => new JvmDebugCompletion(
            item.GetProperty("label").GetString() ?? "",
            item.TryGetProperty("text", out var insert) ? insert.GetString() ?? "" : item.GetProperty("label").GetString() ?? "",
            item.TryGetProperty("type", out var kind) ? kind.GetString() ?? "" : "",
            item.TryGetProperty("detail", out var detail) ? detail.GetString() ?? "" : "",
            item.TryGetProperty("start", out var start) ? start.GetInt32() : caret,
            item.TryGetProperty("length", out var length) ? length.GetInt32() : 0))];
    }

    private DapConnection Active() => connection ?? throw new InvalidOperationException("The debugger is not connected.");

    private async Task InspectAsync(DapConnection dap, JsonElement stopped)
    {
        try
        {
            CancellationToken cancel = stopping.Token;
            long id = stopped.GetProperty("threadId").GetInt64();
            CurrentThread = id;
            IReadOnlyList<JvmDebugThread> threads = await ThreadsAsync().ConfigureAwait(false);
            IReadOnlyList<JvmDebugFrame> frames = id == 0 ? [] : await FramesAsync(id).ConfigureAwait(false);
            IReadOnlyList<JvmDebugVariable> variables = frames.Count == 0 ? [] : await VariablesAsync(frames[0].Id).ConfigureAwait(false);
            if (!cancel.IsCancellationRequested)
            {
                JvmDebugPause pause = new(frames, [.. variables.Select(v => $"{v.Name} = {v.Value}")])
                {
                    ThreadId = id,
                    Exception = stopped.TryGetProperty("description", out var type) ? type.GetString() + (stopped.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } detail ? ": " + detail : "") : null,
                    Reason = stopped.TryGetProperty("reason", out var reason) ? reason.GetString() ?? "" : "",
                    Threads = threads,
                    Variables = variables,
                };
                Volatile.Write(ref lastPause, pause);
                Interlocked.Increment(ref stopCount);
                Paused?.Invoke(pause);
            }
        }
        catch (Exception ex) when (ex is DapException or OperationCanceledException or IOException or InvalidOperationException)
        {
            if (!stopping.IsCancellationRequested) Output?.Invoke(ex.Message);
        }
    }

    private async Task ObserveEndAsync(Task targetEnd, Task adapterExit)
    {
        Task first = await Task.WhenAny(targetEnd, adapterExit).ConfigureAwait(false);
        if (first != targetEnd && asked)
        {
            // The adapter has let the program go, which runs on to its end.
            await targetEnd.ConfigureAwait(false);
            first = targetEnd;
        }
        if (first == targetEnd && targetEnd is Task<int> exit)
            ExitCode = exit.Result;
        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>Asks the program this session launched to end, as Ctrl+C in its console does, let go of by the debugger first
    /// so that it runs on from any stop and is stopped by nothing from then on; the session ends as it does. False where it
    /// cannot be asked (one attached to, or not started yet): only <see cref="StopAsync"/> ends it then.</summary>
    /// <param name="ask">Runs the asking where the program's host takes it (the window's thread).</param>
    public async Task<bool> AskToEndAsync(Func<Func<bool>, Task<bool>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        if (IsAttached || !IsReady || target is not { Exited.IsCompleted: false } program || connection is not { } current)
        {
            return false;
        }
        asked = true;
        try
        {
            using CancellationTokenSource letGo = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            letGo.CancelAfter(TimeSpan.FromSeconds(5));
            await current.RequestAsync("disconnect", new { }, letGo.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DapException or OperationCanceledException or IOException or InvalidOperationException or ObjectDisposedException)
        {
            // Still held at a stop, it would hear nothing.
            return false;
        }
        Volatile.Write(ref lastPause, null);
        return await ask(program.AskToEnd).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { await CleanupAsync().ConfigureAwait(false); }
        finally { lifecycle.Release(); }
        if (Interlocked.Exchange(ref ended, 1) == 0) Ended?.Invoke();
    }

    private async Task CleanupAsync()
    {
        if (IsAttached && !remoteTerminated && connection is { } attachedConnection)
        {
            try
            {
                using CancellationTokenSource detach = new(TimeSpan.FromSeconds(2));
                await attachedConnection.RequestAsync("disconnect", new { }, detach.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best effort clean detach before tearing down the adapter process.
            }
        }
        if (target is { } program)
        {
            program.Stop();
            await program.DisposeAsync().ConfigureAwait(false);
        }
        if (transport is { } transportProcess)
        {
            await transportProcess.DisposeAsync().ConfigureAwait(false);
        }
        connection = null;
        transport = null;
        target = null;
        Volatile.Write(ref ready, 0);
        Volatile.Write(ref settingsLive, 0);
        Volatile.Write(ref lastPause, null);
        lock (pendingGate)
        {
            pendingBreakpoints.Clear();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
