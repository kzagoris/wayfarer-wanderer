// From Passenger 32c967849 src/Passenger.App/MainWindow.Containers.cs, MIT (notices/Passenger/LICENSE): the Containers
// window and its actions. Wayfarer's own: Compose Up and Compose Down on a compose file, in a Terminal tab, and Start Docker
// Desktop as an action. Left out: .NET services, telemetry, Aspire, Docker Scout on a Dockerfile, the engine's row in
// Problems and its check as a folder opens or before tests.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Containers;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;
using ContainerSecrets = WayfarerWanderer.App.Shell.Containers.ContainerSecrets;

namespace WayfarerWanderer.App;

/// <summary>The window's Containers: its tool window over the person's container engine, the actions on the row chosen
/// there (Start, Stop, Restart, Pause, Remove, Scale, Pull, Prune, Inspect, Open Shell), Compose Up and Down on a compose
/// file, and what the engine finds wrong with the open Dockerfiles and compose files.</summary>
public sealed partial class EditorWindow
{
    private const string ContainersGroup = "Containers";

    private ContainersView? containersView;
    private ContainerFileChecks? containerChecks;

    private ContainerEngine engine = ContainerEngine.Shared;

    /// <summary>The container engine the window asks: the person's, unless one is given.</summary>
    public ContainerEngine Engine
    {
        get => engine;
        internal set
        {
            UiThread.Check();
            engine.StateChanged -= EngineStateChanged;
            engine = value;
            engine.StateChanged += EngineStateChanged;
            containersView?.EngineChosen();
            containerChecks?.RunAll();
        }
    }

    private void EngineStateChanged(object? sender, EngineState state) => UiThread.Post(() => containerChecks?.RunAll());

    /// <summary>The Containers tool window, built as it is first shown or asked for (an agent's action on a row).</summary>
    public ContainersView ContainersWindow => containersView ?? (ContainersView)ToolDock[ToolWindowIds.Containers].Content;

    /// <summary>The question Prune, a project's or a volume's Remove asked last.</summary>
    internal ConfirmDialog? AskedOfContainers { get; private set; }

    /// <summary>Where copies of containers' files and Inspect's answers go, each shown read-only.</summary>
    private string ContainerCopies => ContainerFilesPane.CopiesIn(KeptStateRoot ?? StateStore.DefaultRoot);

    /// <summary>Whether a file is a copy of a container's or of what Inspect said, which no edit reaches the container by.</summary>
    private bool IsContainerCopy(string path) => PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(ContainerCopies));

    private void AddContainers()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Containers, "Containers", IconKeys.Containers, MakeContainers, ToolAnchor.BottomLeft)
        {
            Action = AppActions.ShowContainers,
            ActionTitle = "Containers Tool Window",
            Chosen = () => containersView?.Chosen,
            ExpandAll = () => ContainersWindow.ExpandAll(),
            CollapseAll = () => ContainersWindow.CollapseAll(),
        });
        ContainerRow? Chosen() => containersView?.Chosen;
        foreach ((string id, string title, string action) in (ReadOnlySpan<(string, string, string)>)[
            (AppActions.ContainerStart, "Start Container", "start"),
            (AppActions.ContainerStop, "Stop Container", "stop"),
            (AppActions.ContainerRestart, "Restart Container", "restart"),
            (AppActions.ContainerPause, "Pause or Unpause Container", "pause"),
            (AppActions.ContainerRemove, "Remove Container", "remove"),
            (AppActions.ContainerPull, "Pull Image", "pull")])
        {
            Add(id, title, () => action == "remove" ? RemoveContainerAsync(Chosen()!) : ContainerActAsync(id, action, Chosen()!), () =>
                ContainerCommands.For(action, Chosen(), Engine.Known) is var (words, whyNot) && words is not null && whyNot is null
                    ? null : whyNot ?? $"{Chosen()?.Name} {ContainerCommands.Cannot(action)}");
        }
        Add(AppActions.ContainersRefresh, "Refresh Containers", () => ContainersWindow.RefreshAsync());
        Add(AppActions.ContainerScale, "Scale Service…", () => ScaleServiceAsync(Chosen()!),
            () => Chosen() is { Kind: ContainerRowKind.Service, Project: { } project } ? project.WhyNoFiles : "Choose a Compose service in the Containers window");
        Add(AppActions.ContainerPrune, "Prune…", () => PruneAsync(Chosen()),
            // An engine not asked yet is asked as Prune runs: only one known not to serve refuses, saying why.
            () => Engine.Known is { } known && known.Status is not (EngineStatus.Ready or EngineStatus.NoCompose) ? known.Problem : null);
        Add(AppActions.ContainerInspect, "Inspect Container", () => InspectAsync(Chosen()!),
            () => Chosen() is { Kind: not ContainerRowKind.Group and not ContainerRowKind.Project } row && InspectWords(row).Count > 0 ? null
                : "Choose a container, image, volume or network in the Containers window");
        Add(AppActions.ContainerShell, "Open Shell in Container", () => OpenShellAsync(Chosen()!.Container!),
            () => Chosen()?.Container is null ? "Choose a container in the Containers window" : null, ["docker exec", "Attach"]);
        Add(AppActions.StartDockerDesktop, "Start Docker Desktop", () =>
        {
            StartDockerDesktop();
            return Task.CompletedTask;
        }, () => EngineState.DesktopApp is null ? "Docker Desktop is not installed here"
            : Engine.Known is { Status: EngineStatus.Ready or EngineStatus.NoCompose } ? "The container engine is running" : null);
        foreach (string tab in ContainersView.Pages)
        {
            Add(ContainersView.PageAction(tab), $"Show Container {tab}", () =>
            {
                ToolDock.Show(ToolWindowIds.Containers);
                ContainersWindow.ShowTab(tab);
                return Task.CompletedTask;
            }, () => tab is ContainersView.LogTab or ContainersView.StatsTab ? null : containersView is { } view ? view.WhyNotTab(tab) : ContainersView.NoTab(tab));
        }
        Add(AppActions.ContainersLogFind, "Find in Container Logs", () =>
        {
            ToolDock.Show(ToolWindowIds.Containers);
            ContainersWindow.ShowTab(ContainersView.LogTab);
            ContainersWindow.Log.OpenFind();
            return Task.CompletedTask;
        });
        AddCompose(AppActions.ComposeUp, "Compose Up", ["up", "-d"], ["docker compose up", "containers"]);
        AddCompose(AppActions.ComposeDown, "Compose Down", ["down"], ["docker compose down", "containers"]);

        Engine.Choose(SettingsKept.Effective.ContainerEngine);
        containerChecks = new ContainerFileChecks(() => Engine, () => SettingsKept.Effective.BuildKitChecks, ShowContainerProblems);
        Engine.StateChanged += EngineStateChanged;
        Closed += (_, _) =>
        {
            Engine.StateChanged -= EngineStateChanged;
            containerChecks?.Dispose();
            containerChecks = null;
        };

        void Add(string id, string title, Func<Task> run, Func<string?>? whyNot = null, IReadOnlyList<string>? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, ContainersGroup, _ => IdeErrors.Observe(run()))
            {
                WhyNot = _ => whyNot?.Invoke(),
                Words = words ?? [],
            });

        void AddCompose(string id, string title, string[] command, string[] words) =>
            Actions.Registry.Add(new IdeAction(id, title, ContainersGroup, context => IdeErrors.Observe(ComposeAsync(title, HistoryTarget(context)!, command)))
            {
                WhyNot = context => HistoryTarget(context) is not { } path || !ComposeFiles.IsCompose(path) || IsContainerCopy(path) ? "Choose or open a compose file"
                    // The engine is asked as it runs, never judged by an older answer: it may have been started since.
                    : !WorkspaceTrust.Trusts(path) ? Refusals.Untrusted : null,
                Words = words,
            });
    }

    /// <summary>The Containers window's view, as it is first shown or asked for.</summary>
    private ContainersView MakeContainers()
    {
        ContainersView view = containersView = new ContainersView(new ContainersParts(() => Engine, Actions.Registry.Work, said => StatusText = said, Browse,
            () => KeptStateRoot ?? StateStore.DefaultRoot, id => Actions.Registry[id]!.Title, ContainerItem));
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        view.StateRead += (_, state) =>
        {
            if (state.Problem is { } problem)
            {
                StatusText = problem;
            }
        };
        view.Files.Opened += (_, copy) => OpenContainerCopy(copy);
        view.Files.Problem += (_, problem) => StatusText = problem;
        FollowTerminalView(view.Log.Console.View, SettingsKept.Effective, null, console: true);
        AttachConsoleLinks(view.Log.Console);
        ActionButtons.ShowMarked(view, Actions.Registry);
        return view;
    }

    /// <summary>A row menu's item for one of the window's actions, greyed with why while it cannot run.</summary>
    private Avalonia.Controls.MenuItem ContainerItem(string id)
    {
        ActionContext context = new(Editor, null, ToolDock[ToolWindowIds.Containers]);
        return Shell.ToolWindows.ListMenus.Keyed(Actions.Registry[id]!.Title, id, () => Actions.TryExecute(id), Actions.Registry.WhyNot(id, context));
    }

    /// <summary>The container engine chosen in Settings, and whether BuildKit checks Dockerfiles, followed as they change.</summary>
    private void FollowContainerSettings(SettingsChange change)
    {
        if (containersView is { } view)
        {
            FollowTerminalView(view.Log.Console.View, change.After, change.Before, console: true);
        }
        if (change.After.ContainerEngine != change.Before.ContainerEngine)
        {
            Engine.Choose(change.After.ContainerEngine);
            containersView?.EngineChosen();
            containerChecks?.RunAll();
        }
        else if (change.After.BuildKitChecks != change.Before.BuildKitChecks)
        {
            containerChecks?.RunAll();
        }
    }

    /// <summary>What the engine found in an open Dockerfile or compose file, as the file's problems.</summary>
    private void ShowContainerProblems(OpenDocument document, IReadOnlyList<JvmDiagnostic> found)
    {
        if (found.Count > 0 || workspaceDiagnostics.ContainsKey(PathNames.Canonical(document.Path)))
        {
            ApplyDiagnostics(document.Path, found);
        }
    }

    /// <summary>Every open Dockerfile and compose file checked again: the folder was trusted or is no longer, or the
    /// problems shown were cleared.</summary>
    private void CheckContainerFiles()
    {
        if (containerChecks is not { } checks)
        {
            return;
        }
        foreach (OpenDocument document in documents.Values.ToList())
        {
            CheckContainerFile(document);
        }
        checks.RunAll();
    }

    /// <summary>An open Dockerfile or compose file checked from now on; never a copy of a container's, which is the
    /// container's word and not the person's, wherever the copies are kept.</summary>
    private void CheckContainerFile(OpenDocument document)
    {
        if (ContainerFileChecks.Takes(document.Path) && !IsContainerCopy(document.Path))
        {
            containerChecks?.Attach(document);
        }
    }

    /// <summary>Runs one of the window's actions on a row: null once done, else why it failed or did not run.</summary>
    internal Task<string?> ContainerActAsync(string id, string action, ContainerRow row) => ContainersWindow.ActAsync(id, action, row);

    /// <summary>Remove: a container, image or network at once, a Compose project taken down with its volumes kept, and a
    /// volume only once asked, since its data goes with it.</summary>
    private async Task<string?> RemoveContainerAsync(ContainerRow row)
    {
        if (row.Object is { Kind: "volume" } volume
            && !await AskOfContainersAsync("Remove Volume", $"Remove the volume {volume.Name} and the data it holds? This cannot be undone.", "Remove"))
        {
            return "Not removed";
        }
        return await ContainerActAsync(AppActions.ContainerRemove, "remove", row);
    }

    private async Task<bool> AskOfContainersAsync(string title, string question, string yes)
    {
        ConfirmDialog asked = AskedOfContainers = new ConfirmDialog(title, question, yes);
        return await asked.ShowDialog<bool>(this);
    }

    /// <summary>Prune, asked first: what the chosen heading (or the chosen object's kind) gathers that nothing uses.</summary>
    private async Task PruneAsync(ContainerRow? chosen)
    {
        ContainerEngine asked = Engine;
        EngineState state;
        using (Working? reading = Actions.Registry.Work.Begin(AppActions.ContainerPrune, "Asking the container engine…"))
        {
            if (reading is null)
            {
                return;
            }
            state = await BackgroundWork.Run(() => asked.StateAsync());
        }
        if (state.Status is not (EngineStatus.Ready or EngineStatus.NoCompose))
        {
            StatusText = state.Problem ?? "The container engine is not running";
            return;
        }
        (string what, IReadOnlyList<string> words) = ContainerCommands.Prune(chosen?.Object?.Kind ?? (chosen?.Kind == ContainerRowKind.Group ? chosen.Label : "container"));
        if (closing || !await AskOfContainersAsync("Prune", $"Remove {what}? This cannot be undone.", "Prune"))
        {
            return;
        }
        await ContainersWindow.ActAsync(AppActions.ContainerPrune, "prune", chosen ?? new ContainerRow(ContainerRowKind.Group, 0, "group:Containers", "Containers"), words);
    }

    /// <summary>Scale: how many containers a Compose service runs, asked for, then <c>docker compose up --scale</c>.</summary>
    private async Task ScaleServiceAsync(ContainerRow service)
    {
        string? count = await AskNameAsync($"Containers of {service.Name}", service.Containers.Count.ToString(CultureInfo.InvariantCulture),
            text => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 100 ? null : "Type a number from 0 to 100");
        if (count is null || service.Project is not { } project)
        {
            return;
        }
        if (project.WhyNoFiles is { } unread)
        {
            StatusText = unread;
            return;
        }
        await ContainersWindow.ActAsync(AppActions.ContainerScale, "scale", service,
            [.. project.Arguments, "up", "-d", "--no-recreate", "--scale", $"{service.Service}={count}", "--", service.Service!]);
    }

    private static IReadOnlyList<string> InspectWords(ContainerRow row) =>
        row.Container is { } container ? ["inspect", container.Id]
        : row.Object is { Kind: "volume" } volume ? ["volume", "inspect", volume.Name]
        : row.Object is { Kind: "network" } network ? ["network", "inspect", network.Id]
        : row.Object is { } image ? ["image", "inspect", image.Id] : [];

    /// <summary>Inspect: what the engine says of a container, image, volume or network, as JSON in a read-only tab, each
    /// secret in its environment and its command lines masked (<see cref="ContainerSecrets.Mask(JsonNode)"/>), so no copy of
    /// it is written to disk.</summary>
    private async Task InspectAsync(ContainerRow row)
    {
        ContainerEngine asked = Engine;
        IReadOnlyList<string> words = InspectWords(row);
        string copies = Path.Combine(ContainerCopies, "inspect");
        string copy = Path.Combine(copies, $"{FileNames.Safe(row.Name)}.json");
        string? problem = await BackgroundWork.Run(async () =>
        {
            try
            {
                JsonNode? said = JsonNode.Parse((await asked.JsonAsync(words)).GetRawText());
                ContainerSecrets.Mask(said);
                OwnFiles.Folder(ContainerCopies);
                OwnFiles.Folder(copies);
                OwnFiles.Write(copy, said?.ToJsonString(Inspected) + "\n");
                return null;
            }
            catch (Exception failed) when (failed is ContainerCommandException or JsonException or UnauthorizedAccessException || ChildFailures.Of(failed))
            {
                return ContainerFailure.Why(failed);
            }
        });
        if (problem is not null)
        {
            StatusText = $"{row.Name} could not be inspected: {problem}";
        }
        else if (!closing)
        {
            OpenContainerCopy(copy);
        }
    }

    /// <summary>Inspect's JSON as it reads: indented, its characters (a masked secret's dots, an image's names) as they are.</summary>
    private static readonly JsonSerializerOptions Inspected = new()
    {
        WriteIndented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Opens a copy kept of a container's file or of Inspect's JSON, read-only: a tab that shows it already takes the
    /// copy's new text, which no watcher reports outside the folder.</summary>
    private void OpenContainerCopy(string copy)
    {
        string full = PathNames.Canonical(copy);
        try
        {
            if (documents.TryGetValue(full, out OpenDocument? open))
            {
                open.Reload(overUnsaved: true);
            }
            OpenSource(full);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StatusText = error.Message;
        }
    }

    /// <summary>Open Shell: <c>docker exec -it … sh</c> in a Terminal tab of the container's name; an image with no shell
    /// is said, rather than a tab that ends at once.</summary>
    internal async Task<TerminalSession?> OpenShellAsync(ContainerInfo container)
    {
        ContainerEngine asked = Engine;
        (ProcessStartInfo? start, string? problem) = await BackgroundWork.Run(async () =>
        {
            try
            {
                ChildResult tried = await asked.RunAsync(["exec", container.Id, "sh", "-c", "exit 0"]);
                if (tried.Succeeded)
                {
                    return (asked.TerminalCommand(["exec", "-it", container.Id, "sh"]), (string?)null);
                }
                string said = ContainerEngine.Said(tried);
                return ((ProcessStartInfo?)null, said.Contains("executable file not found", StringComparison.Ordinal) || said.Contains("no such file", StringComparison.OrdinalIgnoreCase)
                    ? $"{container.Image} has no shell (sh) to open in {container.Name}"
                    : ContainerEngine.SaysNotRunning(said) ? $"Start {container.Name} to open a shell in it" : said);
            }
            catch (Exception failed) when (ChildFailures.Of(failed))
            {
                return (null, ContainerFailure.Why(failed));
            }
        });
        if (start is null || closing)
        {
            StatusText = problem ?? StatusText;
            return null;
        }
        return await RunInTerminalAsync($"{container.Name} (shell)", start, stays: false);
    }

    /// <summary>A command in a Terminal tab of its own, shown with the keys.</summary>
    private Task<TerminalSession> RunInTerminalAsync(string name, ProcessStartInfo start, bool stays)
    {
        Task<TerminalSession> starting = TerminalPanel.RunAsync(name, start, stays);
        ToolDock.Show(ToolWindowIds.Terminal);
        return starting;
    }

    /// <summary>Compose Up or Down on a compose file, saved first, in a Terminal tab that stays once it ends: the files
    /// Compose reads unasked in its folder where the file is one of them (its override with it), else the file alone.</summary>
    private async Task ComposeAsync(string title, string path, string[] command)
    {
        if (documents.TryGetValue(path, out OpenDocument? open) && open.Document.IsModified && TrySaveDocument(open) is { } unsaved)
        {
            StatusText = unsaved;
            return;
        }
        ContainerEngine asked = Engine;
        string folder = Path.GetDirectoryName(path)!;
        (ProcessStartInfo? start, string? problem) = await BackgroundWork.Run(async () =>
        {
            EngineState state = await asked.StateAsync();
            if (!state.IsReady)
            {
                return ((ProcessStartInfo?)null, state.Problem);
            }
            string[] files = ComposeCheck.ReadWith(path) is null ? ["-f", path] : [];
            return (asked.TerminalCommand(["compose", .. files, .. command], folder), null);
        });
        // The trust the action was asked with may have been taken back while the engine answered.
        if (start is null || closing || !WorkspaceTrust.Trusts(path))
        {
            StatusText = problem ?? Refusals.Untrusted;
            return;
        }
        await RunInTerminalAsync($"{title} ({Path.GetFileName(folder)})", start, stays: true);
    }

    /// <summary>Starts Docker Desktop, which outlives the IDE: through LaunchServices on macOS, as a child that ends nothing
    /// of the IDE's on Windows.</summary>
    private void StartDockerDesktop()
    {
        string desktop = EngineState.DesktopApp!;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                IdeErrors.Observe(ChildProcesses.RunAsync(ChildProcesses.Command("/usr/bin/open", ["-a", desktop]), limit: TimeSpan.FromSeconds(30)));
            }
            else
            {
                ChildProcesses.StartApart(ChildProcesses.Command(desktop, []));
            }
            StatusText = "Starting Docker Desktop…";
        }
        catch (Exception failed) when (ChildFailures.Of(failed))
        {
            StatusText = $"Docker Desktop did not start: {ContainerFailure.Why(failed)}";
        }
    }
}
