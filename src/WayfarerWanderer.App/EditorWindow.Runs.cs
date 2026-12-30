using Avalonia.Input;
using Avalonia.Interactivity;
using Passenger.Core;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The programs that run at once as the window shows them, after Passenger's: Run Another Copy and Debug Another Copy, whose programs each have a
/// tab of the Run or Debug window beside the one Run and Debug use themselves; Stop All; and what the toolbar's Stop and Rerun are of.</summary>
public sealed partial class EditorWindow
{
    private ProgramPages<DebugToolWindow>? debugPages;

    /// <summary>The Debug tool window's pages: the one Debug itself uses, and one for each copy.</summary>
    internal ProgramPages<DebugToolWindow> DebugPages => debugPages ?? (ProgramPages<DebugToolWindow>)ToolDock[ToolWindowIds.Debug].Content;

    /// <summary>The page the Debug window shows, where that is made.</summary>
    private DebugToolWindow? debugTool => debugPages?.Shown;

    /// <summary>The page the Debug window shows.</summary>
    public DebugToolWindow DebugTool => DebugPages.Shown;

    /// <summary>The page Debug starts its program in, shown: what it says before it starts is said there, and no copy's console is cleared for it.</summary>
    private DebugToolWindow MainDebugPage()
    {
        if (Session is { } session) session.Select(session.MainDebug);
        return DebugPages.Main;
    }

    /// <summary>The page Run starts its program in, shown.</summary>
    private RunPage MainRunPage()
    {
        if (Session is { } session) session.Select(session.MainRun);
        return RunTool.Pages.Main;
    }

    /// <summary>The consoles of the Run and Debug windows that are made.</summary>
    private IEnumerable<ProgramConsole> ProgramConsoles =>
        [.. runTool?.Pages.All.Select(page => page.Console) ?? [], .. debugPages?.All.Select(page => page.Console) ?? []];

    /// <summary>The program whose page this is, of the Run or the Debug window; null for a page of none.</summary>
    private ProgramRun? RunOf(Avalonia.Controls.Control page) => Session is not { } session ? null
        : page == runTool?.Pages.Main ? session.MainRun : page == debugPages?.Main ? session.MainDebug
        : session.Runs.FirstOrDefault(run => run.IsBeside && (run.Page == page || run is DebugRun debugged && debugged.Window == page));

    /// <summary>What a page of either window has: its console's look and links, and that it is the current program's once the keys are in it.</summary>
    private void FurnishProgramPage(Avalonia.Controls.Control page, ProgramConsole console)
    {
        FollowTerminalView(console.View, SettingsKept.Effective, null, console: true);
        AttachConsoleLinks(console, () => RunOf(page)?.Worked?.Of.Owner ?? Session?.WorkedOn);
        page.AddHandler(GotFocusEvent, (_, _) =>
        {
            if (Session is { } session && RunOf(page) is { Program.Length: > 0 } run && session.CurrentRun != run) session.Select(run);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Has the tabs of a window's pages choose and close their programs.</summary>
    private void FollowPages<TPage>(ProgramPages<TPage> pages)
        where TPage : Avalonia.Controls.Control
    {
        pages.Chosen += page =>
        {
            if (Session is { } session && RunOf(page) is { } run) session.Select(run);
        };
        pages.CloseAsked += page =>
        {
            if (Session is { } session && RunOf(page) is { } run) UnawaitedWork.Observe(session.CloseCopyAsync(run));
        };
    }

    private void FollowRuns(ProjectSession session)
    {
        session.RunsChanged += () =>
        {
            if (Session == session) ShowRuns(session);
        };
        session.DebugSelected += () =>
        {
            if (Session != session) return;
            ShowRuns(session);
            ShowSelectedStop(session);
        };
        session.RunRemoved += RemovePage;
        FollowSteps(session);
    }

    /// <summary>The tabs as the programs stand, and the pages of the ones chosen.</summary>
    private void ShowRuns(ProjectSession session)
    {
        ForgetWaiting(session);
        foreach (ProgramRun run in session.Runs)
        {
            if (run is DebugRun debugged)
            {
                if (debugPages is { } pages) pages.Tell(run.IsBeside ? debugged.Window : pages.Main, run.Name.Length > 0 ? run.Name : "Debug", run.State, run.Said);
            }
            else if (runTool is { } tool)
            {
                tool.Pages.Tell(run.Page ?? tool.Pages.Main, run.Name.Length > 0 ? run.Name : "Run", run.State, run.Said);
            }
        }
        runTool?.Pages.Show(session.SelectedRun.Page ?? runTool.Pages.Main);
        debugPages?.Show(session.SelectedDebug.IsBeside ? session.SelectedDebug.Window : debugPages.Main);
        UpdateToolbar();
    }

    /// <summary>Another debugged program is looked at: its stopped line is the one marked, with its values beside it, or none where it runs.</summary>
    private void ShowSelectedStop(ProjectSession session)
    {
        if (SearchShown is ExceptionCard or SmartStepPopup) CloseSearch(focusEditor: false);
        ForgetDebugValues();
        breakpointMarks.MarkExecution(null, 0);
        if (session.LastPause is not { } pause || (DebugTool.SelectedFrame ?? pause.Frames.FirstOrDefault(frame => frame.Path is not null)) is not { } frame) return;
        OpenFrame(frame);
        MarkExecution(frame);
        DebugTool.TellValues();
    }

    /// <summary>A copy gave up its tab: what its page held goes with it.</summary>
    private void RemovePage(ProgramRun run)
    {
        ProgramConsole? console = run is DebugRun debugged ? debugged.Window.Console : run.Page?.Console;
        if (console is not null)
        {
            console.Reset();
            if (console.Links is { } links) consoleLinksAttached.Remove(links);
        }
        if (run is DebugRun { Window: { } left }) ActionButtons.Forget(left, Actions.Registry);
        if (run is DebugRun { Window: { } page }) debugPages?.Remove(page);
        else if (run.Page is { } shown) runTool?.Pages.Remove(shown);
    }

    /// <summary>The windows as a folder opens or closes: the pages of the last one's copies gone, and the first page empty.</summary>
    private void ResetRunPages()
    {
        foreach (ProgramConsole console in ProgramConsoles)
        {
            console.Reset();
            if (console != runTool?.Pages.Main.Console && console != debugPages?.Main.Console && console.Links is { } links) consoleLinksAttached.Remove(links);
        }
        if (runTool is { } tool)
        {
            foreach (RunPage page in tool.Pages.All.Skip(1)) tool.Pages.Remove(page);
            tool.Pages.Tell(tool.Pages.Main, "Run", RunState.None, string.Empty);
        }
        if (debugPages is { } pages)
        {
            foreach (DebugToolWindow page in pages.All.Skip(1))
            {
                ActionButtons.Forget(page, Actions.Registry);
                pages.Remove(page);
            }
            pages.Tell(pages.Main, "Debug", RunState.None, string.Empty);
            pages.Main.Reset();
        }
    }

    private void AddCopyActions()
    {
        Actions.Add(new EditorAction(AppActions.RunAnotherCopy, "Run Another Copy", () => WhyNotAnotherCopy(debug: false) is null,
            () => UnawaitedWork.Observe(StartAnotherCopyAsync(debug: false)))
        {
            WhyNot = () => WhyNotAnotherCopy(debug: false),
            Words = ["Run Multiple Instances", "Allow Parallel Run", "Second Instance"],
        });
        Actions.Add(new EditorAction(AppActions.DebugAnotherCopy, "Debug Another Copy", () => WhyNotAnotherCopy(debug: true) is null,
            () => UnawaitedWork.Observe(StartAnotherCopyAsync(debug: true)))
        {
            WhyNot = () => WhyNotAnotherCopy(debug: true),
            Words = ["Debug Multiple Instances", "Second Debug Session"],
        });
        bool Runs() => TrashWork is not null || Session is { HasRunning: true } or { IsImporting: true };
        Actions.Add(new EditorAction(AppActions.StopAll, "Stop All", Runs, () =>
        {
            TrashWork?.Cancel();
            if (Session is { } session) UnawaitedWork.Observe(StopAllNowAsync(session));
        })
        {
            WhyNot = () => Runs() ? null : NothingToStop,
            Words = ["Stop All Processes", "Kill All"],
        });
    }

    private const string NothingToStop = "No run, import or Trash move is in progress";

    /// <summary>Why no other copy of the configuration that Run takes can be started now; null where it can.</summary>
    internal string? WhyNotAnotherCopy(bool debug)
    {
        if (Session is not { } session) return Refusals.NoFolder;
        if (WhyNotOfShell("runs once at a time: Current File may have copies") is { } once) return once;
        if (SelectedGradleRun() is not null) return "A Gradle task configuration runs once at a time: choose Current File";
        if ((WhyNotRunOfBuild() ?? WhyNotChosenRun() ?? WhyNotCurrentFile()) is { } refused) return refused;
        if (CurrentLaunch() is not { } launch) return "No main class was found in this workspace";
        return session.WhyNotAnotherCopy(ModelOf(session, launch) is { } model ? session.SavedLaunch(model, launch) ?? launch : launch, debug);
    }

    /// <summary>Run Another Copy and Debug Another Copy: the configuration Run takes, started beside what runs, its page shown.</summary>
    internal async Task StartAnotherCopyAsync(bool debug)
    {
        if (Session is not { } session || await CurrentLaunchAsync() is not { } configuration || Session != session) return;
        await StartCopyAsync(session, configuration, debug);
    }

    /// <summary>Starts a copy of a configuration for the window or an agent; says why where it cannot.</summary>
    /// <exception cref="InvalidOperationException">It cannot be started now.</exception>
    private async Task StartCopyAsync(ProjectSession session, JvmLaunchConfiguration configuration, bool debug)
    {
        if (WhyNotStartCopy(session, configuration, debug) is { } why)
        {
            StatusText = why;
            return;
        }
        ToolDock.ShowBehind(debug ? ToolWindowIds.Debug : ToolWindowIds.Run);
        Task copy = debug ? session.DebugAnotherCopyAsync(configuration) : session.RunAnotherCopyAsync(configuration);
        await ShowFailedCopyAsync(session.CurrentRun, copy);
    }

    /// <summary>Starts a copy of a configuration for an agent: the program it is, and its end.</summary>
    /// <exception cref="InvalidOperationException">It cannot be started now, and why.</exception>
    internal (ProgramRun Run, Task Ended) StartCopyForAgent(ProjectSession session, JvmLaunchConfiguration configuration, bool debug)
    {
        UiThread.Check();
        if (WhyNotStartCopy(session, configuration, debug) is { } why) throw new InvalidOperationException(why);
        ToolDock.ShowBehind(debug ? ToolWindowIds.Debug : ToolWindowIds.Run);
        Task ended = debug ? session.DebugAnotherCopyAsync(configuration) : session.RunAnotherCopyAsync(configuration);
        return (session.CurrentRun, ended);
    }

    /// <summary>What a program wrote, of the Run or the Debug window.</summary>
    internal ProgramConsole ConsoleOf(ProgramRun run) => run is DebugRun debugged ? debugged.Window.Console : (run.Page ?? RunTool.Pages.Main).Console;

    /// <summary>What keeps a copy from its start: its JDK, a file that cannot be saved, or what runs. Null where nothing does, everything saved.</summary>
    private string? WhyNotStartCopy(ProjectSession session, JvmLaunchConfiguration configuration, bool debug) =>
        !LaunchJdkReady(session, configuration, out string? refused) ? refused ?? "The JDK of the run configuration is missing"
        : SaveAllModified() ?? session.WhyNotAnotherCopy(configuration, debug);

    /// <summary>Follows a copy to its end. One that was not built has its console empty, and the Build window says why.</summary>
    private async Task ShowFailedCopyAsync(ProgramRun run, Task copy)
    {
        await copy;
        if (copy is Task<ProcessResult> { Result: { ExitCode: not 0, Output.Count: > 0 } } && ConsoleOf(run).Text.Length == 0) ToolDock.ShowBehind(ToolWindowIds.Build);
    }

    /// <summary>Stop All: every program asked to end, or all of them ended where they were asked before.</summary>
    internal async Task StopAllNowAsync(ProjectSession session)
    {
        rerunWaits = null;
        Task stopping = session.StopAllAsync();
        if (session == Session && session.ActiveRuns.Count(run => run.Stop is { Way: StopWay.Asked }) is > 1 and var asked)
        {
            SayWaiting($"Waiting for {asked} programs to shut down; choose Stop All again to end them at once");
        }
        await stopping;
        SayShuttingDown(session, ProgramStop.Stopping);
    }

    /// <summary>Why Rerun cannot run the current program again now; null where it can.</summary>
    private string? WhyNotRerunCurrent()
    {
        if (Session is not { } session) return Refusals.NoFolder;
        ProgramRun current = ProjectSession.RootOf(session.CurrentRun) ?? session.MainRun;
        if (current.IsShell) return WhyNotRerunShell(session, current);
        if (session.ActiveRuns.FirstOrDefault(run => run != current && run is { HasStarted: false, IsShell: false } && ProjectSession.RootOf(run) != current) is { } starting && (current.IsBeside || starting.IsBeside))
        {
            return $"'{starting.Name}' is still starting: wait until it runs";
        }
        return current is { IsBeside: true, Configuration: { } copied } ? session.IsCommandRunning ? "A build or run is under way" : WhyNotRerun(copied, null)
            : lastLaunch is null ? "Nothing was run yet"
            : WhyNotRerun() ?? (current is { IsBeside: false, Configuration: { } first } ? session.WhyNotCompiledFor(first, current) : null);
    }

    /// <summary>Asks a copy to end, for it to be started again; false where that was given up meanwhile.</summary>
    private async Task<bool> EndForRerunAsync(ProjectSession session, ProgramRun run)
    {
        if (!run.IsActive) return true;
        object mine = run.RestartWaits = new();
        try
        {
            await session.StopRunAsync(run, ProgramStop.Restarting);
            SayShuttingDown(session, ProgramStop.Restarting);
            await run.Work;
            return run.RestartWaits == mine && Session == session && !closing && !closed;
        }
        finally
        {
            if (run.RestartWaits == mine) run.RestartWaits = null;
        }
    }

    /// <summary>Rerun of a copy: it alone is asked to end, and started again in its own tab. Pressed again while it shuts down, it is ended and started
    /// again at once.</summary>
    private async Task RerunCopyAsync(ProjectSession session, ProgramRun run)
    {
        if (run.RestartWaits is not null)
        {
            await session.StopRunAsync(run);
            return;
        }
        if (run.IsShell)
        {
            if (WhyNotRerunShell(session, run) is { } refusedShell)
            {
                StatusText = refusedShell;
                return;
            }
            session.LeaveStepsOut(run);
            if (!await EndForRerunAsync(session, run)) return;
            ShellRunConfiguration shell = ShellNow(session, run);
            if ((session.WhyNotShell(shell) ?? SaveAllModified()) is { } not)
            {
                StatusText = not;
                return;
            }
            ToolDock.ShowBehind(ToolWindowIds.Run);
            await session.RestartShellAsync(run, shell);
            return;
        }
        if (run.Configuration is not { } its) return;
        if (WhyNotRerun(its, null) is { } gone)
        {
            SayWhyNotLaunched(gone);
            return;
        }
        if (!await EndForRerunAsync(session, run)) return;
        JvmLaunchConfiguration again = ModelOf(session, its) is { } model ? session.SavedLaunch(model, its) ?? its : its;
        if ((!LaunchJdkReady(session, again, out string? refused) ? refused ?? "The JDK of the run configuration is missing" : SaveAllModified() ?? session.WhyNotBeside(again, run.IsDebug) ?? session.WhyNotCompiledFor(again, run)) is { } why)
        {
            StatusText = why;
            return;
        }
        ToolDock.ShowBehind(run.IsDebug ? ToolWindowIds.Debug : ToolWindowIds.Run);
        await ShowFailedCopyAsync(run, session.RestartCopyAsync(run, again));
    }
}
