using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The shell command configurations in the window, and what each configuration runs before and after itself: chosen in the toolbar's menu and Run Anything
/// beside the Gradle ones, edited in dialogs of their own, and run beside whatever else does.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The shell command that Run starts; null where another kind of configuration is chosen.</summary>
    private ShellRunConfiguration? SelectedShellRun() => Session is { } session ? session.KeptRuns.Shell(session.GradleRuns.Read().Selected) : null;

    /// <summary>What Debug, Profile and the rest say where a shell command is chosen; null where none is.</summary>
    private string? WhyNotOfShell(string what) => SelectedShellRun() is { } shell ? $"'{shell.Name}' runs a shell command, which {what}" : null;

    /// <summary>The configuration that Run, Debug and Profile start now; null where there is none.</summary>
    private RunTarget? SelectedTarget() => Session is not { } session || WhyNotChosenRun() is not null ? null
        : SelectedShellRun() is { } shell ? session.TargetOf(shell)
        : SelectedGradleRun() is { } gradle ? session.TargetOf(gradle)
        : CurrentRun() is { } run ? session.TargetOf(run.Launch) with { Name = SelectionOwners.LaunchLabel(session.Linked, run.Of.Snapshot, run.Launch) } : null;

    private string? WhyNotSteps() => SelectedTarget() is { } target ? Session!.WhyNotSteps(target) : null;

    private void AddShellRunActions()
    {
        Actions.Registry.Add(new IdeAction(AppActions.NewShellRun, "New Shell Command Configuration…", "Run", _ => IdeErrors.Observe(EditShellRunAsync(null)))
        {
            WhyNot = _ => WhyNotEditRuns(),
            Words = ["Script", "sh", "bash", "PowerShell", "Run configuration"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.EditRunSteps, "Run Before and After…", "Run", _ => IdeErrors.Observe(EditRunStepsAsync()))
        {
            WhyNot = _ => WhyNotEditRuns() ?? (SelectedTarget() is null ? WhyNotChosenRun()?.TrimEnd('.') ?? "Choose a run configuration first" : null),
            Words = ["Before launch", "After launch", "Pre-launch task"],
        });
    }

    private string? WhyNotEditRuns() => Session is null ? Refusals.NoFolder : null;

    /// <summary>The shell commands' items of the toolbar's menu, chosen as the Gradle ones are.</summary>
    private void ListShellRuns(ProjectSession session, List<object?> items, Guid? selected)
    {
        foreach (ShellRunConfiguration shell in session.KeptRuns.Shells)
        {
            items.Add(new ListedItem(shell.Id == selected ? $"✓ {shell.Name}" : shell.Name, () => ChangeGradleRuns(() => session.GradleRuns.Select(shell.Id))) { Tip = $"Shell: {shell.Summary}" });
        }
    }

    // The menu closes before a dialog opens.
    private void Later(Func<Task> work) => Dispatcher.UIThread.Post(() => IdeErrors.Observe(work()));

    /// <summary>The names other configurations have, which a new one may not.</summary>
    private static IEnumerable<string> TakenNames(ProjectSession session, Guid? but) =>
        [.. session.KeptRuns.Shells.Where(shell => shell.Id != but).Select(shell => shell.Name), .. session.GradleRuns.Read().Configurations.OfType<GradleRunConfiguration>().Where(run => run.Id != but).Select(run => run.Name)];

    /// <summary>The dialog of a shell command configuration while it is open.</summary>
    internal ShellRunDialog? ShellRunOpen { get; private set; }

    /// <summary>The dialog of what a configuration runs before and after itself, while it is open.</summary>
    internal RunStepsDialog? RunStepsOpen { get; private set; }

    internal async Task EditShellRunAsync(ShellRunConfiguration? shell)
    {
        if (Session is not { } session || ShellRunOpen is not null) return;
        ShellRunConfiguration edited = shell ?? new() { TypedInPlace = true };
        ShellRunDialog dialog = ShellRunOpen = new(edited, isNew: shell is null, session.Root, [.. TakenNames(session, edited.Id)], session.KeptRuns.Steps(session.TargetOf(edited).Key), now => OfferedSteps(session, session.TargetOf(now)));
        try
        {
            if (!await dialog.ShowDialog<bool>(this) || Session != session) return;
        }
        finally
        {
            ShellRunOpen = null;
        }
        ChangeGradleRuns(() =>
        {
            session.KeptRuns.Save(dialog.Configuration);
            session.KeptRuns.SaveSteps(session.TargetOf(dialog.Configuration).Key, dialog.Steps);
            session.GradleRuns.Select(dialog.Configuration.Id);
        });
    }

    private async Task EditRunStepsAsync()
    {
        if (Session is not { } session || SelectedTarget() is not { } target || RunStepsOpen is not null) return;
        RunStepsDialog dialog = RunStepsOpen = new(target.Name, session.KeptRuns.Steps(target.Key), () => OfferedSteps(session, target));
        try
        {
            if (!await dialog.ShowDialog<bool>(this) || Session != session) return;
        }
        finally
        {
            RunStepsOpen = null;
        }
        ChangeGradleRuns(() => session.KeptRuns.SaveSteps(target.Key, dialog.Steps));
    }

    /// <summary>The configurations another may run before or after itself, each with why it cannot be one, or null.</summary>
    private static IReadOnlyList<(RunStepRef Step, string? WhyNot)> OfferedSteps(ProjectSession session, RunTarget of) =>
        [.. session.Targets().Where(target => target.Key != of.Key).Select(target => (target.Ref, session.WhyNotStep(of, target)))];

    /// <summary>Starts the shell command chosen, or says why not.</summary>
    private void RunShell(ShellRunConfiguration shell)
    {
        if (Session is not { } session) return;
        if ((session.WhyNotShell(shell) ?? SaveAllModified()) is { } refused)
        {
            StatusText = refused;
            return;
        }
        ToolDock.ShowBehind(ToolWindowIds.Run);
        (_, Task<ProcessResult> ended) = session.StartShell(shell);
        UpdateToolbar();
        UnawaitedWork.Observe(ended);
    }

    private void FollowSteps(ProjectSession session)
    {
        session.SaveBeforeStep = () => Session == session ? SaveAllModified() : null;
        string last = string.Empty;
        session.StepSaid += (said, isShown) =>
        {
            if (Session != session) return;
            // Another's word in the status bar stays where the steps have no more to say.
            if (said.Length > 0 || StatusText == last) StatusText = said;
            last = said;
            if (isShown) ToolDock.ShowBehind(ToolWindowIds.Run);
        };
    }

    /// <summary>Why a shell command cannot be run again now; null where it can.</summary>
    private static string? WhyNotRerunShell(ProjectSession session, ProgramRun run) => !session.IsTrusted ? Refusals.Untrusted : ShellNow(session, run) is { RunsNothing: true } ? ShellCommands.NamesNothing
        : session.WhyNotSteps(session.TargetOf(ShellNow(session, run)));

    /// <summary>The configuration a tab ran, as it is kept now, or as it was where it is kept no more.</summary>
    private static ShellRunConfiguration ShellNow(ProjectSession session, ProgramRun run) => session.KeptRuns.Shell(run.Shell!.Id) ?? run.Shell!;

    // An agent's.

    /// <summary>The shell command an agent names, or the one chosen where it names none; null where that is another configuration.</summary>
    internal ShellRunConfiguration? AgentShellRun(string? configuration)
    {
        UiThread.Check();
        if (Session is not { } session) return null;
        if (string.IsNullOrWhiteSpace(configuration)) return SelectedShellRun();
        string wanted = configuration.Trim();
        if (wanted.EndsWith(ChosenRun, StringComparison.Ordinal)) wanted = wanted[..^ChosenRun.Length];
        return session.KeptRuns.Shells.FirstOrDefault(shell => string.Equals(shell.Name, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(ListedShell(shell), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A shell command as an agent is told it: by its script, but never by what is typed in it, which may hold a secret.</summary>
    private static string ListedShell(ShellRunConfiguration shell) => $"{shell.Name} (Shell: {(shell.TypedInPlace ? "commands" : shell.ScriptFile)})";

    private IReadOnlyList<string> AgentShellRuns() => Session is not { } session ? []
        : [.. session.KeptRuns.Shells.Select(shell => ListedShell(shell) + (SelectedShellRun()?.Id == shell.Id ? ChosenRun : string.Empty))];

    /// <summary>Starts a shell command for an agent, everything saved.</summary>
    /// <exception cref="InvalidOperationException">It cannot be started now, and why.</exception>
    internal (ProgramRun Run, Task<ProcessResult> Ended) StartShellForAgent(ProjectSession session, ShellRunConfiguration shell, string? arguments)
    {
        UiThread.Check();
        if ((session.WhyNotShell(shell) ?? SaveAllModified()) is { } refused) throw new InvalidOperationException(refused);
        ToolDock.ShowBehind(ToolWindowIds.Run);
        (ProgramRun Run, Task<ProcessResult> Ended) started = session.StartShell(shell, arguments);
        UpdateToolbar();
        return started;
    }
}
