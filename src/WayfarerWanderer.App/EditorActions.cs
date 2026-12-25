using Passenger.Editor;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>One of the window's actions as its menus, Find Action and its keys see it: whether it can run now, and running
/// it when it can. A view of the <see cref="IdeAction"/> the window's <see cref="ActionRegistry"/> holds.</summary>
public sealed record EditorAction(string Id, string Title, Func<bool> Available, Action Execute)
{
    /// <summary>Whether Find Action lists it in its menu's order among the others so marked (<see cref="IdeAction.KeepsMenuOrder"/>).</summary>
    public bool KeepsMenuOrder { get; init; }

    /// <summary>Why it cannot run now, in words for the menus and the status bar, null when it can; without it, a plain
    /// "… is not available here" while <see cref="Available"/> says no.</summary>
    public Func<string?>? WhyNot { get; init; }

    /// <summary>Its title in a menu as it opens, when that says more than <see cref="Title"/> (Build Module 'core');
    /// Find Action lists it by its title.</summary>
    public Func<string>? TitleNow { get; init; }

    /// <summary>Other names Find Action finds it by (Make Project for Build Project).</summary>
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>The keymap's action whose keys run it and its menus show (<see cref="IdeAction.KeysOf"/>), where the keymaps
    /// bind it by the shell's id; its own id's otherwise.</summary>
    public string? KeysOf { get; init; }

    /// <summary>What it does where it is asked for, when that matters (Project Structure… of the build in front), in place of <see cref="Execute"/>.</summary>
    public Action<ActionContext>? ExecuteIn { get; init; }

    public bool TryExecute()
    {
        if (!Available())
            return false;

        Execute();
        return true;
    }
}

/// <summary>The window's actions, held in the shell's <see cref="ActionRegistry"/>: one registry for the menus, Find Action
/// and the keys. Ids shared with the shell's keymap presets (<see cref="AppActions"/>) take the presets' shortcuts.</summary>
public sealed class EditorActions
{
    public const string ToggleBreakpoint = AppActions.ToggleBreakpoint;
    /// <summary>Build Project: the keymaps' Build (Ctrl+F9 in IntelliJ IDEA's, Ctrl+Shift+B in Visual Studio Code's).</summary>
    public const string Build = AppActions.Build;
    public const string BuildModule = "wayfarer.build.module";
    public const string Rebuild = AppActions.RebuildSolution;
    public const string Clean = AppActions.CleanSolution;
    public const string Package = "wayfarer.build.package";
    public const string ReloadProject = "wayfarer.build.reloadProject";
    public const string ExecuteBuildTask = "wayfarer.build.executeTask";
    public const string RunTests = AppActions.RunTests;
    public const string DebugTests = AppActions.DebugTests;
    public const string RerunTests = AppActions.RerunTests;
    public const string RerunFailedTests = AppActions.RerunFailedTests;
    public const string RunAllTests = AppActions.RunAllTests;
    public const string StopTests = AppActions.StopTests;
    public const string RunTestsUntilFailure = AppActions.RunTestsUntilFailure;
    public const string Run = AppActions.RunProgram;
    public const string Debug = AppActions.Debug;
    public const string DebugAttach = AppActions.AttachToProcess;
    public const string Continue = AppActions.Resume;
    public const string StepInto = AppActions.StepInto;
    public const string StepOver = AppActions.StepOver;
    public const string StepOut = AppActions.StepOut;
    public const string SmartStepInto = AppActions.SmartStepInto;
    public const string ForceStepInto = AppActions.ForceStepInto;
    public const string ForceStepOver = AppActions.ForceStepOver;
    public const string RunToCursor = AppActions.RunToCursor;
    public const string ForceRunToCursor = AppActions.ForceRunToCursor;
    public const string ShowExecutionPoint = AppActions.ShowExecutionPoint;
    public const string DropFrame = AppActions.DropFrame;
    public const string Detach = AppActions.Detach;
    public const string ReattachToProcess = AppActions.ReattachToProcess;
    public const string Pause = AppActions.Pause;
    public const string Rerun = AppActions.Rerun;
    public const string OpenWorkspace = AppActions.OpenFolder;
    public const string OpenSource = AppActions.OpenFile;
    public const string SaveSource = AppActions.Save;
    public const string Stop = AppActions.Stop;
    public const string NewProject = AppActions.NewProject;
    public const string ProjectStructure = AppActions.ProjectStructure;
    public const string LinkBuild = AppActions.LinkBuild;
    public const string LinkedBuilds = AppActions.LinkedBuilds;
    public const string ReloadLinkedBuild = AppActions.ReloadLinkedBuild;
    public const string ReloadLinkedBuilds = AppActions.ReloadLinkedBuilds;
    public const string CancelLinkedImport = AppActions.CancelLinkedImport;
    public const string TrustLinkedBuild = AppActions.TrustLinkedBuild;
    public const string UnlinkBuild = AppActions.UnlinkBuild;
    public const string ChooseRunJdk = "wayfarer.chooseRunJdk";
    public const string EditVmOptions = "wayfarer.editVmOptions";
    public const string RunWithHotReload = "wayfarer.runWithHotReload";

    /// <summary>The group Find Action lists Wayfarer's own actions under.</summary>
    private const string Group = "Wayfarer";

    private readonly Dictionary<string, EditorAction> views = new(StringComparer.Ordinal);

    public EditorActions(Func<bool> hasDocument, Action toggle, Func<ActionContext> context, Func<Keymap> keymap)
    {
        Registry = new ActionRegistry(context, keymap, new ActionWork()) { Places = MainMenuPlaces.Of };
        Add(new EditorAction(ToggleBreakpoint, "Toggle Breakpoint", hasDocument, toggle) { Words = ["Breakpoint"] });
    }

    /// <summary>The registry every action is in.</summary>
    public ActionRegistry Registry { get; }

    public void Add(EditorAction action)
    {
        if (views.ContainsKey(action.Id))
        {
            throw new ArgumentException($"The action '{action.Id}' is already registered.", nameof(action));
        }
        Registry.Add(new IdeAction(action.Id, action.Title, Group, context =>
        {
            if (action.ExecuteIn is { } there) there(context);
            else action.Execute();
        })
        {
            WhyNot = _ => action.WhyNot?.Invoke() ?? (action.Available() ? null : $"{action.Title} is not available here"),
            KeepsMenuOrder = action.KeepsMenuOrder,
            TitleIn = action.TitleNow is { } title ? _ => title() : null,
            Words = action.Words,
            KeysOf = action.KeysOf is { } keys ? () => keys : null,
        });
        views[action.Id] = action;
    }

    public EditorAction this[string id] => views[id];

    /// <summary>The actions a query finds: Wayfarer's own, and those others put in the registry (the dock's Show actions).</summary>
    public IEnumerable<EditorAction> Find(string query) =>
        Registry.Find(query).Select(found => views.GetValueOrDefault(found.Id) ?? View(found));

    public bool TryExecute(string? id) =>
        id != null && Registry[id] is not null && Registry.Run(id) is null;

    private EditorAction View(IdeAction action) =>
        new(action.Id, action.Title, () => action.CanRun(Registry.Context()), () => Registry.Run(action.Id));
}
