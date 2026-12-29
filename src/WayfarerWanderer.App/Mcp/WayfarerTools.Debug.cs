using WayfarerWanderer.App.Debugging;
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Dap;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The debugger tools, driven through <see cref="ProjectSession"/> and <see cref="JvmDebugSession"/> so the
/// Debug tool window shows what the agent starts and steps through, and long waits report progress via <see cref="AgentCall"/>.</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.BreakpointSet, Title = "Set a breakpoint", Destructive = true), Description(
        "Set or remove a breakpoint by path and one-based line, exception (full name or Any exception), or method " +
        "(package.Type.method optionally followed by parameter types in parentheses). Conditions use Java. " +
        "hitCondition takes N, ==N, >=N or %N. logMessage expands {expressions}. Logs continue unless suspend is true. Omitted settings are kept. Use empty strings to clear expressions.")]
    public Task<IReadOnlyList<BreakpointInfo>> SetBreakpoint(
        string? path = null, int? line = null, bool remove = false, string? condition = null, string? hitCondition = null,
        string? logMessage = null, bool? suspend = null, bool? enabled = null, bool? temporary = null,
        string? exception = null, bool? caught = null, bool? uncaught = null, string? method = null,
        CancellationToken cancel = default) => OnUi<IReadOnlyList<BreakpointInfo>>(cancel, async () =>
    {
        var model = window.Breakpoints.Model;
        string? full = null;
        Breakpoint point;
        if (exception != null || method != null)
        {
            if (path != null || line != null || exception != null && method != null || temporary == true)
                throw new ArgumentException("Choose one location. Only line breakpoints may be temporary.");
            if (exception != null)
            {
                var thrown = model.All.OfType<ExceptionBreakpoint>().FirstOrDefault(p => p.Name == exception) ?? new(exception);
                if (string.IsNullOrWhiteSpace(exception) || !remove && !(caught ?? thrown.Caught) && !(uncaught ?? thrown.Uncaught))
                    throw new ArgumentException("Give an exception type and select caught or uncaught.");
                thrown.Caught = caught ?? thrown.Caught;
                thrown.Uncaught = uncaught ?? thrown.Uncaught;
                point = thrown;
            }
            else
            {
                if (!method!.Split('(')[0].Contains('.')) throw new ArgumentException("Give Type.method");
                point = model.All.OfType<MethodBreakpoint>().FirstOrDefault(p => p.Name == method) ?? new MethodBreakpoint(method);
            }
        }
        else
        {
            if (path == null || line == null) throw new ArgumentException("A line breakpoint takes path and line");
            full = Resolve(Named(path));
            if (line < 1) throw new ArgumentException($"Line {line} is invalid: lines count from 1");
            if (!remove) LineIn(await LinesOfAsync(full, cancel), full, line.Value);
            var here = model.In(full).FirstOrDefault(p => p.Line == line - 1) ?? new(full, line.Value - 1);
            here.Temporary = temporary ?? here.Temporary;
            point = here;
        }
        if (remove) model.Remove(point);
        else
        {
            point.Apply(point.Capture() with
            {
                Condition = condition ?? point.Condition, HitCondition = hitCondition ?? point.HitCondition,
                LogMessage = logMessage ?? point.LogMessage, Enabled = enabled ?? point.Enabled,
                Suspend = suspend ?? (logMessage == null ? point.Suspend : string.IsNullOrWhiteSpace(logMessage)),
            });
            if (model.All.Contains(point)) model.Change();
            else model.Add(point);
        }
        if (window.Session is { } session) await session.SendingBreakpoints;
        return AllBreakpoints(full);
    });

    [McpServerTool(Name = McpTools.DebugStart, Title = "Debug a configuration", Destructive = true), Description(
        "Builds and launches a main class under the JVM debugger (JDWP), saving modified files first, and waits up to " +
        "waitSeconds for a breakpoint stop or program exit. Returns the debugger state, stopped location, frames and locals. " +
        "anotherCopy debugs one more beside what runs, in a session of its own; debug_state lists the sessions by name.")]
    public Task<DebugSnapshot> DebugStart(
        string? configuration = null,
        string? arguments = null,
        int waitSeconds = 60, string? resource = null, bool? terminal = null,
        bool anotherCopy = false,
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
        ProjectSession session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, configuration), cancel);
        if (session.IsRunning && !anotherCopy)
        {
            throw new InvalidOperationException("A build, run or debug session is already under way: stop ends it");
        }
        (_, JvmLaunchConfiguration? main, string label) =
            await window.ResolveAgentLaunchAsync(configuration, arguments, forDebug: true, cancel);
        await window.WaitForAgentLaunchPreparedAsync(cancel);
        EnsureCurrent(session, cancel);
        if (session.IsRunning && !anotherCopy)
        {
            throw new InvalidOperationException("A build, run or debug session is already under way: stop ends it");
        }
        EnsureAllSaved();
        window.EnsureAgentLaunchJdkReady(session, main!);

        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"Debugging {label}: waiting up to {Durations.Said(limit)} for a stop or program exit");
        try
        {
            int beforeStops = session.MainDebug.StopCount;
            DebugRun run = session.MainDebug;
            Task debugTask;
            if (anotherCopy)
            {
                (ProgramRun copy, debugTask) = window.StartCopyForAgent(session, main!, debug: true);
                (run, beforeStops) = ((DebugRun)copy, 0);
            }
            else
            {
                debugTask = window.StartDebugForAgentAsync(session, main!);
            }
            Shell.IdeErrors.Observe(debugTask);
            await run.WaitForStopOrEndAsync(beforeStops, limit, cancel);
            if (run.Debugger is null && run.Error is { Length: > 0 } error)
            {
                throw new InvalidOperationException(error);
            }
            return BuildDebugSnapshot(session, run);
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
        DebugRun run = session.MainDebug;
        int beforeStops = run.StopCount;
        int clampedWait = Math.Clamp(waitSeconds, 1, 600);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(clampedWait);
        int timeoutMs = Math.Clamp(clampedWait * 1000, 1000, 60000);
        string targetHost = host.Trim();
        AgentCall.Say($"Attaching debugger to {targetHost}:{port}");
        using CancellationTokenSource startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        startupCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
        Task? attachTask = null;
        try
        {
            attachTask = window.StartAttachDebugForAgentAsync(session, targetHost, port, timeoutMs, startupCts.Token);
            Shell.IdeErrors.Observe(attachTask);
            bool attached;
            try
            {
                attached = await session.WaitForDebugStartAsync(startupCts.Token);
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
                string message = run.Error is { Length: > 0 } err ? err : $"Failed to attach debugger to {targetHost}:{port}";
                throw new InvalidOperationException(message);
            }
            EnsureCurrent(session, cancel);
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            if (run.Debugger is not null && run.StopCount == beforeStops && remaining > TimeSpan.Zero)
            {
                TimeSpan stopWait = remaining < TimeSpan.FromSeconds(2) ? remaining : TimeSpan.FromSeconds(2);
                await run.WaitForStopOrEndAsync(beforeStops, stopWait, cancel);
            }
            EnsureCurrent(session, cancel);
            if (run.Debugger is null && run.Error is { Length: > 0 } afterError)
            {
                throw new InvalidOperationException(afterError);
            }
            return BuildDebugSnapshot(session, run);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.DebugState, Title = "Where the debugger is", ReadOnly = true), Description(
        "The debugger's state and, while paused, the stop: reason, thread, frames and top frame's variables. With reference " +
        "(a variable's or debug_evaluate's reference > 0), expands that object's fields or array elements. With of breakpoints, " +
        "lists all breakpoint kinds, settings and binding status. With of stepInTargets, lists the calls on the stopped line " +
        "Smart Step Into can step into, each by the targetId debug_step smart takes. Where several programs are debugged, sessions " +
        "lists them; session names one of them, here and in the other debug tools (the paused one by default).")]
    public Task<object> GetDebugState(
        string? session = null,
        string? of = null,
        int? reference = null,
        CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        if (of is not null && reference is not null)
        {
            throw new ArgumentException("Give reference or of, not both");
        }
        if (reference is int refId)
        {
            DebugRun paused = RequirePaused(session);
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
        if (of?.ToLowerInvariant() == "stepintargets")
        {
            DebugRun paused = RequirePaused(session);
            JvmDebugSession debugger = paused.Debugger!;
            if (!debugger.CanSmartStepInto)
            {
                throw new InvalidOperationException("This JVM does not support bytecode or constant pool inspection for Smart Step Into");
            }
            JvmDebugFrame top = paused.LastPause?.Frames.FirstOrDefault()
                ?? throw new InvalidOperationException("No paused stack frame is available");
            IReadOnlyList<JvmStepInTarget> targets = await debugger.StepInTargetsAsync(top.Id);
            return (object)(IReadOnlyList<StepInTargetInfo>)[.. targets.Select(t => new StepInTargetInfo(t.Id, t.Label, t.ClassName, t.MethodName, t.Signature))];
        }
        return (of?.ToLowerInvariant()) switch
        {
            null or "stop" => window.Session is { } open
                ? BuildDebugSnapshot(open, DebuggedAs(open, session))
                : new DebugSnapshot("idle", "No workspace is open", null, null, null, [], [], null),
            "breakpoints" => AllBreakpoints(),
            _ => throw new ArgumentException($"No '{of}' to give; of takes stop (the default), breakpoints or stepInTargets"),
        };
    });

    [McpServerTool(Name = McpTools.DebugStep, Title = "Step", Destructive = true), Description(
        "Steps over, into or out of the current line and waits up to waitSeconds for the debugger to stop again or the program " +
        "to exit. Returns the new stop with its location, frames and locals. Kinds forceInto and forceOver step with no class " +
        "exclusions and no breakpoints in the calls; smart steps into one call on the line, by its targetId from debug_state " +
        "of stepInTargets; drop drops frame (0, the top frame, by default) and rewinds to its call site.")]
    public Task<DebugSnapshot> DebugStep(
        string kind = "over",
        int waitSeconds = 30,
        string? session = null,
        int? targetId = null,
        int? frame = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string asked = kind.Trim().ToLowerInvariant();
        if (asked == "drop")
        {
            DebugRun paused = RequirePaused(session);
            JvmDebugPause pause = paused.LastPause ?? throw new InvalidOperationException("No paused stack frame is available");
            int frameIndex = frame ?? 0;
            if (frameIndex < 0 || frameIndex >= pause.Frames.Count)
            {
                throw new ArgumentException($"Frame {frameIndex} is outside the call stack (0 to {Math.Max(0, pause.Frames.Count - 1)})");
            }
            if (paused.Debugger?.CanPopFrames != true)
            {
                throw new InvalidOperationException("This JVM does not support dropping frames");
            }
            if (frameIndex >= pause.Frames.Count - 1)
            {
                throw new ArgumentException("The bottom frame cannot be dropped");
            }
            int beforeStops = paused.StopCount;
            TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
            AgentCall.Say($"Dropping frame {frameIndex}: waiting up to {Durations.Said(limit)} for the restart stop");
            try
            {
                try { await paused.DropFrameAsync(pause.Frames[frameIndex].Id, throwOnError: true); }
                catch (DapException error) { throw new InvalidOperationException(error.Reason); }
                await paused.WaitForStopOrEndAsync(beforeStops, limit, cancel);
                return BuildDebugSnapshot(Open(), paused);
            }
            finally
            {
                AgentCall.Say(null);
            }
        }
        Func<JvmDebugSession, Task> command = asked switch
        {
            "over" => d => d.StepOverAsync(),
            "into" => d => d.StepIntoAsync(),
            "out" => d => d.StepOutAsync(),
            "forceinto" => d => d.ForceStepIntoAsync(),
            "forceover" => d => d.ForceStepOverAsync(),
            "smart" => targetId is { } target ? d => d.StepIntoTargetAsync(target)
                : throw new ArgumentException("Smart Step Into takes targetId: debug_state of stepInTargets lists the calls on the line"),
            _ => throw new ArgumentException($"A step is over, into, out, forceInto, forceOver, smart or drop, not '{kind}'"),
        };
        return await ResumeAndWaitAsync(command, $"Stepping {asked}", waitSeconds, session, cancel);
    });

    [McpServerTool(Name = McpTools.DebugContinue, Title = "Resume", Destructive = true), Description(
        "Resumes the paused program and waits up to waitSeconds for it to hit another breakpoint, pause or exit. Returns the " +
        "new debugger state. With runToPath and one-based runToLine, runs to that line instead (force passes the breakpoints " +
        "on the way; a line with no code refuses and the program stays paused).")]
    public Task<DebugSnapshot> DebugContinue(
        int waitSeconds = 30,
        string? session = null,
        string? runToPath = null,
        int? runToLine = null,
        bool force = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (runToPath is null && runToLine is null && !force)
        {
            return await ResumeAndWaitAsync(d => d.ContinueAsync(), "Resuming debugged program", waitSeconds, session, cancel);
        }
        if (runToPath is null || runToLine is null)
        {
            throw new ArgumentException("Run to a line takes runToPath and runToLine together");
        }
        if (runToLine < 1)
        {
            throw new ArgumentException($"Line {runToLine} is invalid: lines count from 1");
        }
        DebugRun paused = RequirePaused(session);
        string full = Resolve(Named(runToPath));
        int beforeStops = paused.StopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"Running to {Relative(full)}:{runToLine}: waiting up to {Durations.Said(limit)} for a stop or exit");
        try
        {
            if (await window.RunToCursorAsync(full, runToLine.Value - 1, force, paused) is { } refusal)
            {
                throw new InvalidOperationException(refusal);
            }
            await paused.WaitForStopOrEndAsync(beforeStops, limit, cancel);
            return BuildDebugSnapshot(Open(), paused);
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.DebugPause, Title = "Pause", Destructive = true), Description(
        "Pauses the running debugged program wherever it is and waits up to waitSeconds for it to suspend.")]
    public Task<DebugSnapshot> DebugPause(
        int waitSeconds = 10,
        string? session = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        DebugRun current = RequireDebugged(session);
        if (current.IsPaused)
        {
            return BuildDebugSnapshot(Open(), current);
        }
        int beforeStops = current.StopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say("Pausing debugged program");
        try
        {
            await current.PauseAsync();
            await current.WaitForStopOrEndAsync(beforeStops, limit, cancel);
            return BuildDebugSnapshot(Open(), current);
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
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("expression names what to evaluate");
        }
        DebugRun paused = RequirePaused(session);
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
        RequireDebugged(session).Window.Console.WriteInput(newline ? text + "\r" : text);
        return Task.FromResult("Sent");
    });

    private async Task<DebugSnapshot> ResumeAndWaitAsync(Func<JvmDebugSession, Task> command, string doing, int waitSeconds, string? session, CancellationToken cancel)
    {
        DebugRun paused = RequirePaused(session);
        int beforeStops = paused.StopCount;
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"{doing}: waiting up to {Durations.Said(limit)} for a stop or exit");
        try
        {
            try { await paused.ResumeAsync(command, throwOnError: true); }
            catch (DapException error) { throw new InvalidOperationException(error.Reason); }
            await paused.WaitForStopOrEndAsync(beforeStops, limit, cancel);
            return BuildDebugSnapshot(Open(), paused);
        }
        finally
        {
            AgentCall.Say(null);
        }
    }

    private ProjectSession Open() => window.Session ?? throw new InvalidOperationException("The folder was closed meanwhile");

    /// <summary>The debugged program an agent means: the one it names, else the one shown where that is paused or the only one, else the one paused.</summary>
    private static DebugRun DebuggedAs(ProjectSession open, string? session)
    {
        IReadOnlyList<DebugRun> sessions = open.DebugSessions;
        if (!string.IsNullOrWhiteSpace(session)) return EditorWindow.RunNamed(sessions, session);
        return open.SelectedDebug.IsPaused ? open.SelectedDebug
            : sessions.FirstOrDefault(run => run.IsPaused) ?? (open.SelectedDebug.IsActive ? open.SelectedDebug : sessions.FirstOrDefault() ?? open.SelectedDebug);
    }

    private DebugRun RequireDebugged(string? session) =>
        window.Session is { } open && DebuggedAs(open, session) is { Debugger: not null } run
            ? run
            : throw new InvalidOperationException("No program is being debugged: debug_start launches one under the debugger");

    private DebugRun RequirePaused(string? session)
    {
        DebugRun run = RequireDebugged(session);
        return run.IsPaused
            ? run
            : throw new InvalidOperationException("The debugged program is running, not paused: wait for a breakpoint or call debug_pause");
    }

    /// <summary>How a debugged program stands, with the others beside it where there are several.</summary>
    private DebugSnapshot BuildDebugSnapshot(ProjectSession session, DebugRun run)
    {
        DebugSnapshot own = SnapshotOf(run);
        IReadOnlyList<DebugRun> all = session.DebugSessions;
        return all.Count == 0 || all is [{ } only] && only == run ? own
            : own with { Session = run.Name, Sessions = [.. all.Select(one => $"{one.Name}: {one.Said}")] };
    }

    private DebugSnapshot SnapshotOf(DebugRun run)
    {
        if (run.Debugger is null)
        {
            string status = run.ExitCode is int code
                ? $"Process finished with exit code {code}"
                : run.Window.Status is { Length: > 0 } shown ? shown : "Not debugging";
            return new DebugSnapshot("idle", status, null, null, null, [], [], run.ExitCode);
        }
        if (!run.IsPaused || run.LastPause is not { } pause)
        {
            return new DebugSnapshot("running", run.Window.Status is { Length: > 0 } s ? s : "Running", null, null, null, [], [], null);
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
            "exception" => pause.Exception ?? "Paused on an exception",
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

    private IReadOnlyList<BreakpointInfo> AllBreakpoints(string? path = null) =>
        [.. window.Breakpoints.Model.All.Where(p => path == null || p is LineBreakpoint l && PathNames.Same(l.Path, path))
            .Select(p =>
            {
                var b = p.Capture();
                return new BreakpointInfo(b.Path == null ? null : Relative(b.Path), b.Line, b.Enabled, p.Status,
                    b.Exception ? b.Name : null, b.Exception ? null : b.Name, b.Condition, b.HitCondition, b.LogMessage,
                    p.Suspend, b.Temporary, b.Exception ? b.Caught : null, b.Exception ? b.Uncaught : null);
            }).OrderBy(p => p.Path).ThenBy(p => p.Line)];

    private static VariableInfo ToVariableInfo(JvmDebugVariable variable, string? expression)
    {
        (string shown, string? cut) = AgentAnswers.Value(variable.Value, expression);
        return new VariableInfo(variable.Name, shown, string.IsNullOrEmpty(variable.Type) ? null : variable.Type, variable.Reference) { Cut = cut };
    }
}

/// <summary>A breakpoint as breakpoint_set and debug_state of breakpoints report it.</summary>
public sealed record BreakpointInfo(string? Path, int Line, bool Enabled, string Status, string? Exception, string? Method,
    string? Condition, string? HitCondition, string? LogMessage, bool Suspend, bool Temporary, bool? Caught, bool? Uncaught);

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

    /// <summary>Which program this is of, where several are debugged: what session names.</summary>
    public string? Session { get; init; }

    /// <summary>All that are debugged and how each stands, where there are several.</summary>
    public IReadOnlyList<string>? Sessions { get; init; }
}

/// <summary>One call on the stopped line, as debug_state of stepInTargets lists it: its id is debug_step smart's targetId.</summary>
public sealed record StepInTargetInfo(int Id, string Label, string ClassName, string MethodName, string Signature);

/// <summary>A local variable, field, array element or evaluated expression.</summary>
public sealed record VariableInfo(string Name, string Value, string? Type, int Reference)
{
    public string? Cut { get; init; }
}
