using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Run and Debug tool windows' sessions, as IntelliJ's: the program runs in a console that takes its input,
/// each window has its session's buttons (Rerun, Stop, and Debug's Resume, Pause and steps), and the editor marks the line
/// the debugger stopped on.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How the last program was started, so Rerun starts it so again: null before any.</summary>
    private LaunchMode? lastLaunch;

    internal LaunchMode? LastLaunch => lastLaunch;

    private RunToolWindow? runTool;

    /// <summary>The Run tool window: Rerun and Stop, and the console the program runs in.</summary>
    public RunToolWindow RunTool => runTool ?? (RunToolWindow)ToolDock[ToolWindowIds.Run].Content;

    private void AddRunAndDebugTools()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Run, "Run", IconKeys.Run, MakeRunTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowRun, ActionTitle = "Run Tool Window" });
        FollowDebugValues();
    }

    private RunToolWindow MakeRunTool()
    {
        RunToolWindow tool = runTool = new RunToolWindow();
        tool.ActionRequested += (_, action) => Actions.TryExecute(action);
        tool.SetTools(
        [
            ActionButton(EditorActions.Rerun, IconKeys.Rerun, "Rerun"),
            ActionButton(EditorActions.Stop, IconKeys.Stop, "Stop", StyleClasses.ToolbarStop),
        ]);
        // A program's start shows its console, which takes the keys then, as IntelliJ's Run window does.
        tool.Console.Started += (_, _) =>
        {
            ToolDock.Show(ToolWindowIds.Run);
            tool.Console.View.Focus();
        };
        FollowTerminalView(tool.Console.View, SettingsKept.Effective, null, console: true);
        AttachConsoleLinks(tool.Console);
        return tool;
    }

    private DebugToolWindow MakeDebugTool()
    {
        DebugToolWindow tool = debugTool = new DebugToolWindow();
        tool.SetTools(
        [
            ActionButton(EditorActions.Rerun, IconKeys.Rerun, "Rerun"),
            ActionButton(EditorActions.Stop, IconKeys.Stop, "Stop", StyleClasses.ToolbarStop),
            Rule(),
            ActionButton(EditorActions.Continue, IconKeys.Resume, "Resume Program"),
            ActionButton(EditorActions.Pause, IconKeys.Pause, "Pause Program"),
            ActionButton(AppActions.MuteBreakpoints, IconKeys.MuteBreakpoints, "Mute Breakpoints"),
            Rule(),
            ActionButton(EditorActions.StepOver, IconKeys.StepOver, "Step Over"),
            ActionButton(EditorActions.StepInto, IconKeys.StepInto, "Step Into"),
            ActionButton(EditorActions.StepOut, IconKeys.StepOut, "Step Out"),
            Rule(),
            ActionButton(EditorActions.ShowExecutionPoint, IconKeys.Locate, "Show Execution Point"),
            ActionButton(EditorActions.SmartStepInto, IconKeys.SmartStepInto, "Smart Step Into"),
            ActionButton(EditorActions.Detach, IconKeys.Detach, "Detach"),
        ]);
        tool.FrameChosen += frame =>
        {
            OpenFrame(frame);
            MarkExecution(frame);
        };
        tool.DropFrameRequested += frame => UnawaitedWork.Observe(DropFrameAsync(frame));
        AttachDebugValues(tool);
        FollowTerminalView(tool.Console.View, SettingsKept.Effective, null, console: true);
        AttachConsoleLinks(tool.Console);
        return tool;
    }

    private static Border Rule() => new() { Classes = { StyleClasses.ToolbarRule } };

    private void AddRunAndDebugActions()
    {
        Actions.Add(new EditorAction(EditorActions.Pause, "Pause Program", () => Session is { IsDebugging: true, IsPaused: false, IsShuttingDown: false },
            () => UnawaitedWork.Observe(Session!.PauseAsync())));
        Actions.Add(new EditorAction(EditorActions.Rerun, "Rerun", () => Session is not null && lastLaunch is not null,
            () => UnawaitedWork.Observe(RerunAsync())));
    }

    /// <summary>The Rerun that waits for the program to shut down, which Stop gives up; null while none does.</summary>
    private object? rerunWaits;

    /// <summary>Stop: a program is asked to end, and ended at the next press; anything else is ended at once.</summary>
    private async Task StopNowAsync(ProjectSession session)
    {
        rerunWaits = null;
        await session.StopAsync();
        SayShuttingDown(session, ProgramStop.Stopping);
    }

    private void SayShuttingDown(ProjectSession session, string said)
    {
        if (session == Session && session.RunningStop is { Way: StopWay.Asked })
        {
            StatusText = said;
        }
    }

    /// <summary>Rerun: the running program asked to end, then started again as it was: run, debugged or profiled. Pressed
    /// again while it shuts down, the program is ended and started again at once.</summary>
    private async Task RerunAsync()
    {
        if (Session is not { } session || lastLaunch is not { } mode) return;
        if (!session.IsTrusted)
        {
            await EnsureTrustedAndRunAsync(VerbOf(mode), mode.ToString(), () => StartCurrent(mode));
            return;
        }
        if (rerunWaits is not null)
        {
            await session.StopAsync();
            return;
        }
        if (session.RunningStop is { } stop)
        {
            object mine = rerunWaits = new();
            try
            {
                await session.StopAsync(ProgramStop.Restarting);
                SayShuttingDown(session, ProgramStop.Restarting);
                await stop.Finished;
                if (rerunWaits != mine) return;
            }
            finally
            {
                if (rerunWaits == mine) rerunWaits = null;
            }
        }
        else if (session.IsRunning) await session.CancelAsync();
        if (Session != session) return;
        if (session.IsProfiledWorkRunning)
        {
            StatusText = "The profiled program did not stop, so it was not started again.";
            return;
        }
        StartCurrent(mode);
    }

    /// <summary>Starts the current launch target as the toolbar's Run, Debug or Profile does.</summary>
    private void StartCurrent(LaunchMode mode)
    {
        switch (mode)
        {
            case LaunchMode.Debug:
                DebugCurrent();
                break;
            case LaunchMode.Profile:
                ProfileCurrent();
                break;
            default:
                RunCurrent();
                break;
        }
    }

    /// <summary>What a mode does, as the trust question says it.</summary>
    private static string VerbOf(LaunchMode mode) => mode switch
    {
        LaunchMode.Debug => "debug",
        LaunchMode.Profile => "profile",
        _ => "run",
    };

    /// <summary>The session's own events: a stop marks its line, and running on takes the mark away.</summary>
    private void FollowDebugSession(ProjectSession session)
    {
        session.PausedAt += frame =>
        {
            OpenFrame(frame);
            MarkExecution(frame);
            UpdateToolbar();
        };
        session.Paused += pause => { if (Session == session && pause.Reason == "exception") ShowException(pause); };
        session.Resumed += () =>
        {
            if (SearchShown is Debugging.ExceptionCard) CloseSearch(focusEditor: true);
            breakpointMarks.MarkExecution(null, 0);
            UpdateToolbar();
        };
    }

    private void MarkExecution(JvmDebugFrame frame)
    {
        if (frame.Path is { } path && frame.Line > 0) breakpointMarks.MarkExecution(path, frame.Line - 1);
    }
}
