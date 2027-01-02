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
        ToolDock.Add(new ToolWindow(ToolWindowIds.Run, "Run", IconKeys.Run, MakeRunTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowRun, ActionTitle = "Run Tool Window", Tools = () => RunTool.Pages.Tabs });
        FollowDebugValues();
    }

    private RunToolWindow MakeRunTool()
    {
        RunToolWindow tool = runTool = new RunToolWindow(FurnishRunPage);
        FollowPages(tool.Pages);
        tool.ActionRequested += (_, action) => Actions.TryExecute(action);
        tool.SetTools(
        [
            ActionButton(EditorActions.Rerun, IconKeys.Rerun, "Rerun"),
            ActionButton(EditorActions.Stop, IconKeys.Stop, "Stop", StyleClasses.ToolbarStop),
        ]);
        return tool;
    }

    private void FurnishRunPage(RunPage page)
    {
        // A program's start shows its console, which takes the keys then, as IntelliJ's Run window does: unless another's was chosen while it was built.
        page.Console.Started += (_, _) =>
        {
            if (page != RunTool.Pages.Shown) return;
            ToolDock.Show(ToolWindowIds.Run);
            page.Console.View.Focus();
        };
        FurnishProgramPage(page, page.Console);
    }

    private ProgramPages<DebugToolWindow> MakeDebugTool()
    {
        debugPages = new ProgramPages<DebugToolWindow>(MakeDebugPage, "Debug");
        FollowPages(debugPages);
        return debugPages;
    }

    private DebugToolWindow MakeDebugPage()
    {
        DebugToolWindow tool = new();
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
            // Another program's page may have been chosen while this one's frames were read.
            if (tool != debugTool) return;
            OpenFrame(frame);
            MarkExecution(frame);
        };
        tool.DropFrameRequested += frame => UnawaitedWork.Observe(DropFrameAsync(frame));
        AttachDebugValues(tool);
        FurnishProgramPage(tool, tool.Console);
        return tool;
    }

    private static Border Rule() => new() { Classes = { StyleClasses.ToolbarRule } };

    private void AddRunAndDebugActions()
    {
        Actions.Add(new EditorAction(EditorActions.Pause, "Pause Program", () => Session is { IsDebugging: true, IsPaused: false, SelectedDebug.IsShuttingDown: false },
            () => UnawaitedWork.Observe(Session!.PauseAsync())));
        Actions.Add(new EditorAction(EditorActions.Rerun, "Rerun", () => WhyNotRerunCurrent() is null,
            () => UnawaitedWork.Observe(RerunAsync()))
        {
            WhyNot = WhyNotRerunCurrent,
            TitleNow = () => Session is { ActiveRuns.Count: > 1, CurrentRun: { } current } ? $"Rerun '{current.Name}'" : "Rerun",
        });
    }

    /// <summary>What was started last, where it stated its build, as it does while builds are linked: Rerun is of that build and no other, whatever file is open by then.</summary>
    private JvmLaunchConfiguration? lastOfBuild
    {
        get;
        set
        {
            field = value;
            lastTask = null;
        }
    }

    /// <summary>The Gradle run that was started last, as it was then, where that was the last start and builds are linked; Rerun is of it, whatever is selected by then.</summary>
    private GradleRunConfiguration? lastTask;

    /// <summary>A Gradle run is started. With nothing linked Rerun starts what is selected, as it did before there were links.</summary>
    private void RemembersTask(ProjectSession session, GradleRunConfiguration started)
    {
        lastOfBuild = null;
        if (!session.Linked.HasLinks && started.Owner is null) return;
        lastTask = started;
        lastLaunch = LaunchMode.Run;
    }

    /// <summary>Why the build of what ran last can run nothing now; null where it can, and with nothing linked.</summary>
    private string? WhyNotRerun() => WhyNotRerun(lastOfBuild, lastTask);

    private string? WhyNotRerun(JvmLaunchConfiguration? launch, GradleRunConfiguration? task) =>
        Session is not { } session ? null
        : task is not null ? session.Linked.Selected(WorkSelection.OfTask(task.Owner, task.OwnerProblem, task.Task)).WhyNot
        : launch is not null ? session.Linked.Selected(WorkSelection.Of(launch)).WhyNot : null;

    /// <summary>The Rerun that waits for the program to shut down, which Stop gives up; null while none does.</summary>
    private object? rerunWaits;

    /// <summary>Whether a Rerun waits for steps after to end, and what it is of: null for a Gradle task.</summary>
    private (bool IsWaiting, ProgramRun? Of) rerunSteps;

    /// <summary>Stop: a program is asked to end, and ended at the next press; anything else is ended at once.</summary>
    private async Task StopNowAsync(ProjectSession session)
    {
        ProgramRun? target = session.StopTarget;
        if (target is { IsBeside: true }) target.RestartWaits = null;
        // Stop of a step gives up the Rerun of what it is around.
        if (target is not null && ProjectSession.RootOf(target) is { IsBeside: true } root) root.RestartWaits = null;
        else rerunWaits = null;
        await session.StopAsync();
        SayShuttingDown(session, ProgramStop.Stopping);
    }

    private void SayShuttingDown(ProjectSession session, string said)
    {
        if (session == Session && session.RunningStop is { Way: StopWay.Asked })
        {
            SayWaiting(said);
        }
    }

    /// <summary>What the status bar said of programs that shut down; null where it said nothing since.</summary>
    private string? waitingSaid;

    private void SayWaiting(string said) => StatusText = waitingSaid = said;

    /// <summary>The programs waited for have ended: with others running on, the status bar says no more that they shut down.</summary>
    private void ForgetWaiting(ProjectSession session)
    {
        if (waitingSaid is not { } said || session.ActiveRuns.Any(run => run.IsShuttingDown)) return;
        waitingSaid = null;
        if (StatusText == said) StatusText = string.Empty;
    }

    /// <summary>Rerun: the running program asked to end, then started again as it was: run, debugged or profiled. Pressed
    /// again while it shuts down, the program is ended and started again at once.</summary>
    internal async Task RerunAsync()
    {
        if (Session is not { } session) return;
        // Rerun of a step is of what it runs before or after.
        ProgramRun? root = ProjectSession.RootOf(session.CurrentRun);
        if (root is { IsBeside: true } copy)
        {
            await RerunCopyAsync(session, copy);
            return;
        }
        if (lastLaunch is not { } mode) return;
        if (!session.IsTrusted)
        {
            await EnsureTrustedAndRunAsync(VerbOf(mode), mode.ToString(), () => StartCurrent(mode));
            return;
        }
        if (rerunWaits is not null)
        {
            if (rerunSteps.IsWaiting) await session.EndStepsAfterAsync(rerunSteps.Of);
            else await session.StopMainAsync(ProgramStop.Restarting);
            return;
        }
        // What runs of a build that is linked no more goes on: it is not stopped for a start that is refused.
        (JvmLaunchConfiguration? its, GradleRunConfiguration? task) = (lastOfBuild, lastTask);
        // A shell command chosen since is not what the program's own tab runs again.
        if (its is null && task is null && SelectedShellRun() is not null) its = root?.Configuration;
        if (WhyNotRerun(its, task) is { } gone)
        {
            SayWhyNotLaunched(gone);
            return;
        }
        // A Gradle task's steps are around no tab.
        ProgramRun? started = task is not null || its is null && SelectedGradleRun() is not null ? null : root ?? session.MainRun;
        session.LeaveStepsOut(started);
        if (session.HasStepsAfter(started))
        {
            object mine = rerunWaits = new();
            rerunSteps = (true, started);
            try
            {
                await session.EndStepsAfterAsync(started);
                if (Session != session || rerunWaits != mine || closing || closed) return;
            }
            finally
            {
                rerunSteps = default;
                if (rerunWaits == mine) rerunWaits = null;
            }
        }
        if (session.MainStop is { } stop)
        {
            object mine = rerunWaits = new();
            try
            {
                await session.StopMainAsync(ProgramStop.Restarting);
                SayShuttingDown(session, ProgramStop.Restarting);
                await stop.Finished;
                if (rerunWaits != mine) return;
            }
            finally
            {
                if (rerunWaits == mine) rerunWaits = null;
            }
        }
        else if (session.IsMainRunning && task is not null)
        {
            object mine = rerunWaits = new();
            try
            {
                bool stopped = await session.CancelForRerunAsync();
                if (Session != session || rerunWaits != mine || closing || closed) return;
                if (!stopped)
                {
                    StatusText = "A workspace command is still running. The Gradle task was not restarted.";
                    return;
                }
            }
            finally
            {
                if (rerunWaits == mine) rerunWaits = null;
            }
        }
        else if (session.IsMainRunning) await session.CancelCommandAsync("Stop was pressed");
        if (Session != session) return;
        if (session.IsProfiledWorkRunning)
        {
            StatusText = "The profiled program did not stop, so it was not started again.";
            return;
        }
        if (its is null && task is null)
        {
            StartCurrent(mode);
        }
        else if (WhyNotRerun(its, task) is { } refused)
        {
            SayWhyNotLaunched(refused);
        }
        else if (its is null)
        {
            RunBuild(on => RunGradleConfigurationAsync(on, task!));
        }
        else
        {
            await StartLaunchAsync(session, ModelOf(session, its) is { } model ? session.SavedLaunch(model, its) ?? its : its, mode);
        }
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
            if (SearchShown is Debugging.ExceptionCard) CloseSearch(focusEditor: !Shell.AgentAsks.Beside);
            breakpointMarks.MarkExecution(null, 0);
            UpdateToolbar();
        };
    }

    private void MarkExecution(JvmDebugFrame frame)
    {
        if (frame.Path is { } path && frame.Line > 0) breakpointMarks.MarkExecution(path, frame.Line - 1);
    }
}
