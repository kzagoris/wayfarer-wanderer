using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Dap;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The debugger tools, driven through <see cref="ProjectSession"/> and <see cref="JvmInteractiveDebugger"/> so the
/// Debug tool window shows what the agent starts and steps through, and long waits report progress via <see cref="AgentCall"/>.</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.BreakpointSet, Title = "Set a breakpoint", Destructive = true), Description(
        "Sets or (with remove true) removes a line breakpoint at path:line (counting from 1), without switching the active " +
        "editor tab. Bound immediately if a debug session is running. Returns the breakpoints currently set in that file.")]
    public Task<IReadOnlyList<BreakpointInfo>> SetBreakpoint(
        string? path = null,
        int? line = null,
        bool remove = false,
        CancellationToken cancel = default) => OnUi<IReadOnlyList<BreakpointInfo>>(cancel, async () =>
    {
        if (path is null || line is null)
        {
            throw new ArgumentException("A line breakpoint takes path and line");
        }
        string full = Resolve(Named(path));
        if (line < 1)
        {
            throw new ArgumentException($"Line {line} is invalid: lines count from 1");
        }
        if (!remove)
        {
            string[] lines = await LinesOfAsync(full, cancel);
            LineIn(lines, full, line.Value);
            window.Breakpoints.Set(full, line.Value - 1);
        }
        else
        {
            window.Breakpoints.Remove(full, line.Value - 1);
        }
        int[] current = window.Breakpoints.LinesFor(full);
        if (window.Session is { IsDebugging: true } session)
        {
            await session.UpdateBreakpointsAsync(full, current);
        }
        return [.. current.Select(l => new BreakpointInfo(Relative(full), l, Enabled: true))];
    });

    [McpServerTool(Name = McpTools.DebugStart, Title = "Debug a configuration", Destructive = true), Description(
        "Builds and launches a main class under the JVM debugger (JDWP), saving modified files first, and waits up to " +
        "waitSeconds for a breakpoint stop or program exit. Returns the debugger state, stopped location, frames and locals.")]
    public Task<DebugSnapshot> DebugStart(
        string? configuration = null,
        string? arguments = null,
        int waitSeconds = 60, string? resource = null, bool? terminal = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (resource is not null)
        {
            throw new ArgumentException("resource is not supported for JVM debug sessions");
        }
        if (terminal is not null)
        {
            throw new ArgumentException("terminal is not supported for JVM debug sessions");
        }
        ProjectSession session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within), cancel);
        if (session.IsRunning)
        {
            throw new InvalidOperationException("A build, run or debug session is already under way: stop ends it");
        }
        (_, JvmLaunchConfiguration? main, string label) =
            await window.ResolveAgentLaunchAsync(configuration, arguments, forDebug: true, cancel);
        await window.WaitForAgentLaunchPreparedAsync(cancel);
        EnsureCurrent(session, cancel);
        if (session.IsRunning)
        {
            throw new InvalidOperationException("A build, run or debug session is already under way: stop ends it");
        }
        EnsureAllSaved();
        window.EnsureAgentLaunchJdkReady(session, main!);

        int beforeStops = session.DebugStopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"Debugging {label}: waiting up to {Durations.Said(limit)} for a stop or program exit");
        try
        {
            Task debugTask = window.StartDebugForAgentAsync(session, main!);
            Shell.IdeErrors.Observe(debugTask);
            await WaitForDebugStopOrEndAsync(session, beforeStops, limit, cancel);
            if (!session.IsDebugging && session.LastDebugError is { Length: > 0 } error)
            {
                throw new InvalidOperationException(error);
            }
            return BuildDebugSnapshot(session);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.DebugAttach, Title = "Attach to a running JVM", Destructive = true), Description(
        "Attaches the JVM debugger over JDWP to an already-running Java or Kotlin process listening on host:port " +
        "(started with -agentlib:jdwp=transport=dt_socket,server=y,suspend=n|y,address=*:5005), installs current " +
        "breakpoints, and waits up to waitSeconds for attach completion and any initial stop. Calling stop detaches " +
        "cleanly without killing the remote JVM. Refused while the folder is untrusted.")]
    public Task<DebugSnapshot> DebugAttach(
        int port = 5005,
        string host = "127.0.0.1",
        int waitSeconds = 10,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("host names the JDWP host to attach to (e.g. 127.0.0.1)", nameof(host));
        }
        if (port is < 1 or > 65535)
        {
            throw new ArgumentException($"port {port} is invalid: give an integer between 1 and 65535", nameof(port));
        }
        ProjectSession session = await WithServerAsync((say, withinLimit) => window.AgentSessionAsync(say, withinLimit), cancel);
        EnsureCurrent(session, cancel);
        if (session.IsRunning)
        {
            throw new InvalidOperationException("A build, run or debug session is already under way: stop ends it");
        }
        int beforeStops = session.DebugStopCount;
        int clampedWait = Math.Clamp(waitSeconds, 1, 600);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(clampedWait);
        int timeoutMs = Math.Clamp(clampedWait * 1000, 1000, 60000);
        string targetHost = host.Trim();
        AgentCall.Say($"Attaching debugger to {targetHost}:{port}");
        using CancellationTokenSource startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        startupCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
        TaskCompletionSource<bool> startupSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? attachTask = null;
        try
        {
            attachTask = window.StartAttachDebugForAgentAsync(session, targetHost, port, timeoutMs, startupCts.Token, startupSettled);
            Shell.IdeErrors.Observe(attachTask);
            bool attached;
            try
            {
                attached = await startupSettled.Task.WaitAsync(startupCts.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                startupCts.Cancel();
                await attachTask.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                throw new InvalidOperationException($"Timed out attaching debugger to {targetHost}:{port}");
            }
            catch (OperationCanceledException)
            {
                startupCts.Cancel();
                await attachTask.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                throw;
            }
            if (!attached)
            {
                await attachTask.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                string message = session.LastDebugError is { Length: > 0 } err ? err : $"Failed to attach debugger to {targetHost}:{port}";
                throw new InvalidOperationException(message);
            }
            EnsureCurrent(session, cancel);
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            if (session.IsDebugging && session.DebugStopCount == beforeStops && remaining > TimeSpan.Zero)
            {
                TimeSpan stopWait = remaining < TimeSpan.FromSeconds(2) ? remaining : TimeSpan.FromSeconds(2);
                await WaitForDebugStopOrEndAsync(session, beforeStops, stopWait, cancel);
            }
            EnsureCurrent(session, cancel);
            if (!session.IsDebugging && session.LastDebugError is { Length: > 0 } afterError)
            {
                throw new InvalidOperationException(afterError);
            }
            return BuildDebugSnapshot(session);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.DebugState, Title = "Where the debugger is", ReadOnly = true), Description(
        "The debugger's state and, while paused, the stop: reason, thread, frames and top frame's variables. With reference " +
        "(a variable's or debug_evaluate's reference > 0), expands that object's fields or array elements. With of breakpoints, " +
        "lists every line breakpoint currently set.")]
    public Task<object> GetDebugState(
        string? session = null,
        string? of = null,
        int? reference = null,
        CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        OneDebugSession(session);
        if (of is not null && reference is not null)
        {
            throw new ArgumentException("Give reference or of, not both");
        }
        if (reference is int refId)
        {
            ProjectSession paused = RequirePausedSession();
            if (refId <= 0)
            {
                throw new ArgumentException("reference must be a positive variable reference returned by debug_state or debug_evaluate");
            }
            try
            {
                IReadOnlyList<JvmDebugVariable> children = await paused.Debugger!.VariablesAsync(refId);
                return (object)(IReadOnlyList<VariableInfo>)[.. children.Select(v => ToVariableInfo(v, null))];
            }
            catch (DapException error)
            {
                throw new InvalidOperationException(error.Reason);
            }
        }
        return (of?.ToLowerInvariant()) switch
        {
            null or "stop" => window.Session is { } session
                ? BuildDebugSnapshot(session)
                : new DebugSnapshot("idle", "No workspace is open", null, null, null, [], [], null),
            "breakpoints" => AllBreakpoints(),
            _ => throw new ArgumentException($"No '{of}' to give; of takes stop (the default) or breakpoints"),
        };
    });

    [McpServerTool(Name = McpTools.DebugStep, Title = "Step", Destructive = true), Description(
        "Steps over, into or out of the current line and waits up to waitSeconds for the debugger to stop again or the program " +
        "to exit. Returns the new stop with its location, frames and locals.")]
    public Task<DebugSnapshot> DebugStep(
        string kind = "over",
        int waitSeconds = 30,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        OneDebugSession(session);
        Func<JvmInteractiveDebugger, Task> command = kind.Trim().ToLowerInvariant() switch
        {
            "over" => d => d.StepOverAsync(),
            "into" => d => d.StepIntoAsync(),
            "out" => d => d.StepOutAsync(),
            _ => throw new ArgumentException($"A step is over, into or out, not '{kind}'"),
        };
        return await ResumeAndWaitAsync(command, $"Stepping {kind.Trim().ToLowerInvariant()}", waitSeconds, cancel);
    });

    [McpServerTool(Name = McpTools.DebugContinue, Title = "Resume", Destructive = true), Description(
        "Resumes the paused program and waits up to waitSeconds for it to hit another breakpoint, pause or exit. Returns the " +
        "new debugger state.")]
    public Task<DebugSnapshot> DebugContinue(
        int waitSeconds = 30,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        OneDebugSession(session);
        return ResumeAndWaitAsync(d => d.ContinueAsync(), "Resuming debugged program", waitSeconds, cancel);
    });

    [McpServerTool(Name = McpTools.DebugPause, Title = "Pause", Destructive = true), Description(
        "Pauses the running debugged program wherever it is and waits up to waitSeconds for it to suspend.")]
    public Task<DebugSnapshot> DebugPause(
        int waitSeconds = 10,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        OneDebugSession(session);
        ProjectSession current = RequireDebugSession();
        if (current.IsPaused)
        {
            return BuildDebugSnapshot(current);
        }
        int beforeStops = current.DebugStopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say("Pausing debugged program");
        try
        {
            await current.PauseAsync();
            await WaitForDebugStopOrEndAsync(current, beforeStops, limit, cancel);
            return BuildDebugSnapshot(current);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.DebugEvaluate, Title = "Evaluate an expression", Destructive = true), Description(
        "Evaluates a Java expression in a frame of the stopped thread (frame 0, the top frame, by default; debug_state lists " +
        "the frames). A result with fields or elements carries a positive reference that debug_state expands. With value, sets " +
        "the local variable named by expression in that frame to value.")]
    public Task<VariableInfo> DebugEvaluate(
        string expression,
        int? frame = null,
        string? value = null,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        OneDebugSession(session);
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("expression names what to evaluate");
        }
        ProjectSession paused = RequirePausedSession();
        JvmDebugPause pause = paused.LastPause ?? throw new InvalidOperationException("No paused stack frame is available");
        int frameIndex = frame ?? 0;
        if (frameIndex < 0 || frameIndex >= pause.Frames.Count)
        {
            throw new ArgumentException($"Frame {frameIndex} is outside the call stack (0 to {Math.Max(0, pause.Frames.Count - 1)})");
        }
        JvmDebugFrame chosen = pause.Frames[frameIndex];
        try
        {
            JvmDebugVariable result = value is not null
                ? await paused.Debugger!.SetVariableAsync(chosen.Id, expression.Trim(), value)
                : await paused.Debugger!.EvaluateAsync(expression, chosen.Id, "repl");
            return ToVariableInfo(result, expression);
        }
        catch (DapException error)
        {
            throw new InvalidOperationException(error.Reason);
        }
    });

    [McpServerTool(Name = McpTools.DebugInput, Title = "Type into the program's console", Destructive = true), Description(
        "Sends text to the debugged program's standard input (with newline true, appends Enter).")]
    public Task<string> DebugInput(
        string text,
        bool newline = true,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        OneDebugSession(session);
        RequireDebugSession();
        window.DebugTool.Console.WriteInput(newline ? text + "\r" : text);
        return Task.FromResult("Sent");
    });

    private async Task<DebugSnapshot> ResumeAndWaitAsync(Func<JvmInteractiveDebugger, Task> command, string doing, int waitSeconds, CancellationToken cancel)
    {
        ProjectSession session = RequirePausedSession();
        int beforeStops = session.DebugStopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"{doing}: waiting up to {Durations.Said(limit)} for a stop or exit");
        try
        {
            await session.ResumeAsync(command);
            await WaitForDebugStopOrEndAsync(session, beforeStops, limit, cancel);
            return BuildDebugSnapshot(session);
        }
        finally
        {
            AgentCall.Say(null);
        }
    }

    private ProjectSession RequireDebugSession() =>
        window.Session is { IsDebugging: true } session
            ? session
            : throw new InvalidOperationException("No program is being debugged: debug_start launches one under the debugger");

    private ProjectSession RequirePausedSession()
    {
        ProjectSession session = RequireDebugSession();
        return session.IsPaused && session.Debugger is not null
            ? session
            : throw new InvalidOperationException("The debugged program is running, not paused: wait for a breakpoint or call debug_pause");
    }

    private static void OneDebugSession(string? session)
    {
        if (!string.IsNullOrEmpty(session))
        {
            throw new ArgumentException("Named debugger sessions are not supported here; omit session");
        }
    }

    private static async Task WaitForDebugStopOrEndAsync(ProjectSession session, int beforeStops, TimeSpan limit, CancellationToken cancel)
    {
        if (session.DebugStopCount > beforeStops || !session.IsDebugging)
        {
            return;
        }
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPaused(JvmDebugPause _)
        {
            if (session.DebugStopCount > beforeStops)
            {
                done.TrySetResult();
            }
        }
        void OnEnded() => done.TrySetResult();
        session.Paused += OnPaused;
        session.DebugEnded += OnEnded;
        try
        {
            if (session.DebugStopCount > beforeStops || !session.IsDebugging)
            {
                return;
            }
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(limit);
            try
            {
                await done.Task.WaitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // Timed out while still running; caller reports running snapshot.
            }
        }
        finally
        {
            session.Paused -= OnPaused;
            session.DebugEnded -= OnEnded;
        }
    }

    private DebugSnapshot BuildDebugSnapshot(ProjectSession session)
    {
        if (!session.IsDebugging)
        {
            string status = session.LastDebugExitCode is int code
                ? $"Process finished with exit code {code}"
                : window.DebugTool.Status is { Length: > 0 } shown ? shown : "Not debugging";
            return new DebugSnapshot("idle", status, null, null, null, [], [], session.LastDebugExitCode);
        }
        if (!session.IsPaused || session.LastPause is not { } pause)
        {
            return new DebugSnapshot("running", window.DebugTool.Status is { Length: > 0 } s ? s : "Running", null, null, null, [], [], null);
        }
        JvmDebugFrame? top = pause.Frames.FirstOrDefault(f => f.Path is not null) ?? pause.Frames.FirstOrDefault();
        string? location = top is null ? null
            : top.Path is { } path ? string.Create(CultureInfo.InvariantCulture, $"{Relative(path)}:{top.Line}")
            : top.Display;
        string? thread = pause.Threads.FirstOrDefault(t => t.Id == pause.ThreadId)?.Display;
        List<string> frames = [.. pause.Frames.Select((f, i) =>
        {
            string where = f.Path is { } p ? string.Create(CultureInfo.InvariantCulture, $"{Relative(p)}:{f.Line}") : f.Display;
            return string.Create(CultureInfo.InvariantCulture, $"#{i} {f.Name} at {where}");
        })];
        List<VariableInfo> variables = [.. pause.Variables.Select(v => ToVariableInfo(v, v.Name))];
        string statusPaused = pause.Reason switch
        {
            "breakpoint" => $"Paused at breakpoint{(location is null ? string.Empty : $" {location}")}",
            "step" => $"Paused after step{(location is null ? string.Empty : $" at {location}")}",
            "pause" => $"Paused{(location is null ? string.Empty : $" at {location}")}",
            _ => $"Paused{(location is null ? string.Empty : $" at {location}")}",
        };
        DebugSnapshot snapshot = new("paused", statusPaused, location, pause.Reason, thread, [], [], null);
        int room = Math.Max(0, Room(snapshot));
        int keptFrames = AgentAnswers.Fitting(frames, Size, room / 2);
        int keptVars = AgentAnswers.Fitting(variables, Size, Math.Max(0, room - frames.Take(keptFrames).Sum(Size)));
        List<string> left = [];
        if (keptFrames < frames.Count)
        {
            left.Add($"{Numbers.Said(frames.Count - keptFrames)} more {Plural.Noun(frames.Count - keptFrames, "frame")}");
        }
        if (keptVars < variables.Count)
        {
            left.Add($"{Numbers.Said(variables.Count - keptVars)} more {Plural.Noun(variables.Count - keptVars, "variable")}");
        }
        return snapshot with
        {
            Frames = [.. frames.Take(keptFrames)],
            Variables = [.. variables.Take(keptVars)],
            More = left.Count == 0 ? null : $"{Plural.Listed(left)} left out",
        };
    }

    private IReadOnlyList<BreakpointInfo> AllBreakpoints() =>
        [.. window.Breakpoints.Snapshot()
            .OrderBy(pair => pair.Key, PathNames.Comparer)
            .SelectMany(pair => pair.Value.Select(l => new BreakpointInfo(Relative(pair.Key), l, Enabled: true)))];

    private static VariableInfo ToVariableInfo(JvmDebugVariable variable, string? expression)
    {
        (string shown, string? cut) = AgentAnswers.Value(variable.Value, expression);
        return new VariableInfo(variable.Name, shown, string.IsNullOrEmpty(variable.Type) ? null : variable.Type, variable.Reference) { Cut = cut };
    }
}

/// <summary>A breakpoint as breakpoint_set and debug_state of breakpoints report it.</summary>
public sealed record BreakpointInfo(string Path, int Line, bool Enabled);

/// <summary>The debugger's state as debug_start, debug_state, debug_step, debug_continue and debug_pause report it.</summary>
public sealed record DebugSnapshot(
    string State,
    string Status,
    string? Location,
    string? Reason,
    string? Thread,
    IReadOnlyList<string> Frames,
    IReadOnlyList<VariableInfo> Variables,
    int? ExitCode)
{
    public string? More { get; init; }
}

/// <summary>A local variable, field, array element or evaluated expression.</summary>
public sealed record VariableInfo(string Name, string Value, string? Type, int Reference)
{
    public string? Cut { get; init; }
}
