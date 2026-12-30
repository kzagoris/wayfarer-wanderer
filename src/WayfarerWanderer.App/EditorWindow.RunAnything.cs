// After Passenger 72f86ac4 src/Passenger.App/MainWindow.RunAnything.cs, MIT (notices/Passenger/LICENSE): Run Anything
// over Wayfarer's configurations (Current File and the Gradle ones), and Choose and Run or Debug, its popups
// running what is chosen through the window's Run and Debug as Run Anything does.
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Run Anything: a popup over what the open folder runs, each run through the window's own Run and Debug, so their
/// refusals hold there as they do on the toolbar. It offers the folder's run configurations (Current File, and a Gradle
/// build's own), then the command lines run from it before (kept with the folder's state), then what is typed as a
/// command line, which runs in a new Terminal tab of the open folder as if typed there. It opens on Ctrl tapped twice, as
/// in Rider and IntelliJ IDEA.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The configuration id Run Anything gives Current File.</summary>
    private const string CurrentFileOffer = "current-file";

    private void AddRunAnything()
    {
        Actions.Registry.Add(new IdeAction(AppActions.RunAnything, "Run Anything…", "Run", _ => ShowRunAnything())
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : null,
            Words = ["Command", "Terminal", "Run configuration"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.ChooseRunConfiguration, "Choose Run Configuration…", "Run", _ => ShowConfigurationChoice(debug: false))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : null,
            Words = ["Run configuration", "Choose Run Configuration"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.ChooseDebugConfiguration, "Choose Debug Configuration…", "Run", _ => ShowConfigurationChoice(debug: true))
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : null,
            Words = ["Debug configuration", "Choose Debug Configuration"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.EditConfigurations, "Edit Configurations…", "Run",
            _ => IdeErrors.Observe(SelectedShellRun() is { } shell ? EditShellRunAsync(shell) : EditsGradle() ? EditGradleRunAsync(SelectedGradleRun()) : EditShellRunAsync(null)))
        {
            WhyNot = _ => WhyNotEditRuns() ?? (EditsGradle() && Session!.IsRunning ? "A build or run is under way" : null),
        });
    }

    /// <summary>Whether Edit Configurations is of a Gradle task: the one chosen, or a new one in a Gradle project.</summary>
    private bool EditsGradle() => SelectedShellRun() is null && (SelectedGradleRun() is not null || Session is { Snapshot.BuildSystem: JvmBuildSystem.Gradle });

    /// <summary>Choose and Run, or Debug: a configuration chosen runs or is debugged (Shift+Enter the other
    /// way), and Edit Configurations is offered last.</summary>
    public RunOffersPopup? ShowConfigurationChoice(bool debug)
    {
        if (Session is not { } session)
        {
            return null;
        }
        RunOffer[] offered = [.. ConfigurationOffers(session),
            new RunOffer("Edit Configurations…", string.Empty) { Action = AppActions.EditConfigurations }];
        RunOffersPopup popup = new(debug ? "Debug Configuration" : "Run Configuration",
            debug ? "Choose a configuration to debug; Shift+Enter runs it" : "Choose a configuration to run; Shift+Enter debugs it",
            offered, "No run configuration matches", commands: false);
        ShowSearch(popup, popup, chosen => Take(chosen, popup.Otherwise != debug));
        return popup;
    }

    /// <summary>Run Anything: a configuration chosen runs (Shift+Enter debugs it), a command line runs in a Terminal tab.</summary>
    public RunOffersPopup? ShowRunAnything()
    {
        if (Session is not { } session)
        {
            return null;
        }
        RunOffer[] offered = [.. ConfigurationOffers(session),
            .. session.RecentCommands.Read().Select(c => new RunOffer(c, $"Run again in the Terminal; {Shell.ListKeys.RemoveKeys} forgets it", Command: c) { Recent = true })];
        RunOffersPopup popup = new("Run Anything", "Type a configuration or a command line; Shift+Enter debugs", offered,
            "Nothing to run yet: type a command line to run it in the Terminal");
        popup.Forgot += (_, command) => session.RecentCommands.Forget(command);
        ShowSearch(popup, popup, chosen => Take(chosen, popup.Otherwise));
        return popup;
    }

    /// <summary>The configurations as the toolbar's menu lists them: Current File, greyed with why where the folder has no
    /// main class to run, then a Gradle build's own by name.</summary>
    private IEnumerable<RunOffer> ConfigurationOffers(ProjectSession session)
    {
        (SelectedBuild Of, JvmLaunchConfiguration Launch)? current = CurrentRun();
        yield return new RunOffer("Current File", current is { } run ? SelectionOwners.LaunchLabel(session.Linked, run.Of.Snapshot, run.Launch) : "Run configuration",
            Configuration: CurrentFileOffer, Refused: current is null ? WhyNotCurrentFile()?.TrimEnd('.') ?? WhyNoBuilds(session) ?? "No main class to run: open a file with a main method" : null);
        foreach (ShellRunConfiguration shell in session.KeptRuns.Shells)
        {
            yield return new RunOffer(shell.Name, $"Shell: {shell.Summary}", Configuration: shell.Id.ToString(), Refused: session.WhyNotShell(shell));
        }
        if (!HasGradleRuns(session))
        {
            yield break;
        }
        foreach (GradleRunConfiguration configuration in session.GradleRuns.Read().Configurations.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            yield return new RunOffer(RunCalled(session, configuration), $"Gradle: {configuration.Task}", Configuration: configuration.Id.ToString());
        }
    }

    /// <summary>What was chosen, run: a configuration chosen as the toolbar's menu chooses it, then run or debugged by its
    /// action; a command line in a Terminal tab of its own.</summary>
    private void Take(RunOffer? chosen, bool debug)
    {
        if (chosen?.Action is { } action)
        {
            RunFromMenu(action);
            return;
        }
        if (chosen?.Configuration is { } id && Session is { } session)
        {
            if (HasGradleRuns(session) || session.KeptRuns.Shells.Count > 0)
            {
                Guid? selected = id == CurrentFileOffer ? null : Guid.Parse(id);
                // A choice that could not be kept runs nothing: Run would launch the one chosen before.
                if ((session.GradleRuns.Read().Selected != selected || WhyNotChosenRun() is not null) && !ChangeGradleRuns(() => session.GradleRuns.Select(selected)))
                {
                    return;
                }
            }
            RunFromMenu(debug ? EditorActions.Debug : EditorActions.Run);
        }
        else if (chosen?.Command is { } command)
        {
            IdeErrors.Observe(RunCommandAsync(command));
        }
    }

    /// <summary>A command line run in a new Terminal tab of the open folder, as if typed there, and kept with the folder's
    /// state to be offered again; refused, saying so, where the tab's shell ended before it could be.</summary>
    public async Task RunCommandAsync(string command)
    {
        if (Session is not { } session)
        {
            return;
        }
        Passenger.Terminal.TerminalSession shell = await OpenTerminalAt(session.Root);
        if (!shell.IsRunning)
        {
            StatusText = $"The Terminal's shell ended before it could run {command}";
            return;
        }
        shell.Write(command + "\r");
        session.RecentCommands.Ran(command);
    }
}
