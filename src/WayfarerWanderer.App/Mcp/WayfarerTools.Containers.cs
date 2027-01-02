// From Passenger 32c967849 src/Passenger.App/Mcp/PassengerTools.Containers.cs, MIT (notices/Passenger/LICENSE): the engine,
// a log, a command and the window's actions; an Aspire resource's commands left out.
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Containers;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The container engine for an agent, as the Containers window shows and acts on it: its state, Compose projects
/// and containers, a container's log, a command run in one, and the window's start, stop, restart and remove.</summary>
public sealed partial class WayfarerTools
{
    // A container's log is this tool's with container: a tool of its own cost every session's list more.
    [McpServerTool(Name = McpTools.Containers, Title = "The container engine", ReadOnly = true), Description(
        "The container engine (Docker, Podman or WSL Containers) of the person's current context: its name, its status (with what to do when it cannot serve), its Compose " +
        "projects with their services, and every container with its state, health, ports and image. With container (its name " +
        "or id, a Compose project or project/service with every service's lines), its log instead: the last tail lines, or " +
        "those since a time (2026-10-21T10:00:00, or 10m); followSeconds keeps reading new lines up to that long.")]
    public async Task<object> Containers(string? container = null, int tail = 200, string? since = null, int followSeconds = 0, bool timestamps = false,
        CancellationToken cancel = default) =>
        container is null ? await EngineAsync(cancel) : await ContainerLogAsync(container, tail, since, followSeconds, timestamps, cancel);

    private Task<ContainersInfo> EngineAsync(CancellationToken cancel) => OnUi(cancel, async () =>
    {
        AgentCall.Say("Asking the container engine");
        (EngineState state, ContainerSnapshot snapshot) = await EngineHoldsAsync(again: true, cancel);
        return new ContainersInfo(state.EngineName, state.Status.ToString(), state.Problem, state.Context, state.ServerVersion, state.ComposeVersion,
            [.. snapshot.Projects.Select(p => new ComposeInfo(p.Name, p.Status, [.. p.Services.Select(s => s.Service)]))],
            [.. snapshot.AllContainers.Select(c => new ContainerSummary(c.Name, c.Id, c.Image, ContainerStates.Said(c.State), c.Health is { } health ? HealthStates.Said(health) : null,
                c.Project, c.Service, [.. c.Ports.Select(p => p.ToString())], c.IsTestcontainers ? true : null))]);
    });

    private Task<string> ContainerLogAsync(string container, int tail, string? since, int followSeconds, bool timestamps, CancellationToken cancel) => OnUi(cancel, async () =>
    {
        ContainerRow row = await NamedContainerAsync(container, cancel);
        // One word with its value, so a value that begins with a dash is never read as a flag of its own.
        List<string> options = since is null ? [$"--tail={Math.Clamp(tail, 1, 10_000).ToString(CultureInfo.InvariantCulture)}"] : [$"--since={since}"];
        if (timestamps)
        {
            options.Add("-t");
        }
        if (followSeconds > 0)
        {
            options.Add("-f");
        }
        IReadOnlyList<string> words = row.Container is { } one ? ["logs", .. options, one.Id]
            : [.. row.Project!.Arguments, "logs", "--no-color", .. options, .. row.Service is { } service ? ["--", service] : Array.Empty<string>()];
        ContainerEngine engine = window.Engine;
        AgentCall.Say(followSeconds > 0 ? string.Create(CultureInfo.InvariantCulture, $"Following {row.Name}'s log for {followSeconds} s") : $"Reading {row.Name}'s log");
        // Not held: the agent's answer, which its call waits for; nothing drawn changes.
        ChildResult result = await RanAsync(() => followSeconds > 0
            ? engine.RunForAsync(words, TimeSpan.FromSeconds(Math.Clamp(followSeconds, 1, 300)), cancel)
            : engine.RunAsync(words, cancel: cancel), cancel);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{engine.Words(words)} failed: {ContainerEngine.Said(result)}");
        }
        // A container's log is its output and its errors, which docker logs gives back on each of its own.
        string log = row.Container is null ? result.Output : string.Join('\n', new[] { result.Output.TrimEnd('\n'), result.Error.TrimEnd('\n') }.Where(s => s.Length > 0));
        return await BackgroundWork.Unheld(() => Task.FromResult(LastLogOf(log, AgentAnswers.LogHolds)), cancel);
    });

    [McpServerTool(Name = McpTools.ContainerExec, Title = "Run a command in a container", Destructive = true), Description(
        "Runs a shell command line (sh -c) in a running container (its name or id) and answers its exit code and output.")]
    public Task<ContainerExecuted> ContainerExec(string container, string command, int waitSeconds = 30, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        ContainerRow row = await NamedContainerAsync(container, cancel);
        if (row.Container is not { } one)
        {
            throw new ArgumentException($"{container} is a Compose project or service, not a container: name one of its containers");
        }
        ContainerEngine engine = window.Engine;
        AgentCall.Say($"Running in {one.Name}: {ContainerSecrets.InOutput(command)}");
        ChildResult result = await RanAsync(() => engine.RunAsync(["exec", one.Id, "sh", "-c", command], TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600)), cancel), cancel);
        return await BackgroundWork.Unheld(() => Task.FromResult(HeldExec(result.ExitCode, result.Output, result.Error.Length > 0 ? result.Error : null)), cancel);
    });

    /// <summary>A command's answer, the end of what it wrote to its output and to its errors, masked and sharing the room
    /// where both are long, its exit code always there.</summary>
    internal static ContainerExecuted HeldExec(int exitCode, string output, string? errors)
    {
        int[] shares = AgentAnswers.Shares([Size(output), errors is null ? 0 : Size(errors)], AgentAnswers.MostCharacters - WordsRoom);
        (string kept, int left) = MaskedLast(output, shares[0]);
        (string? wrong, int leftWrong) = errors is null ? (null, 0) : MaskedLast(errors, shares[1]);
        return new ContainerExecuted(exitCode, kept, wrong) { More = left + leftWrong == 0 ? null : AgentAnswers.More(left + leftWrong, "line", AgentAnswers.RunAgain) };
    }

    [McpServerTool(Name = McpTools.ContainerAction, Title = "Start, stop, restart or remove a container", Destructive = true), Description(
        "As the Containers window's buttons, action start, stop, restart or remove on a container (its name or id), a Compose " +
        "project (remove takes it down, its volumes kept) or a project/service; never a volume or image.")]
    public Task<string> ContainerAction(string container, string action, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (!ContainerCommands.AgentActions.Contains(action))
        {
            throw new ArgumentException($"{action} is not an action: start, stop, restart or remove");
        }
        ContainerRow row = await NamedContainerAsync(container, cancel);
        string id = action switch
        {
            "start" => AppActions.ContainerStart,
            "stop" => AppActions.ContainerStop,
            "restart" => AppActions.ContainerRestart,
            _ => AppActions.ContainerRemove,
        };
        AgentCall.Say(ContainerCommands.Stage(action, row));
        return await window.ContainerActAsync(id, action, row) is { } problem
            ? throw new InvalidOperationException($"{action} {row.Name} failed: {problem}")
            : $"{row.Name}: {action} done";
    });

    /// <summary>A container, project or service by the name an agent gave, the engine asked; refused saying why when the
    /// engine cannot serve or nothing has that name, or when, while it was asked, the window left the folder or trust in
    /// it was taken back.</summary>
    private async Task<ContainerRow> NamedContainerAsync(string name, CancellationToken cancel)
    {
        ProjectSession? session = window.Session;
        ContainerRow row = await FoundAsync(name, cancel);
        if (session is not null)
        {
            EnsureCurrent(session, cancel);
        }
        else if (window.Session is not null)
        {
            throw new InvalidOperationException(AgentConnection.FolderChanged(null));
        }
        return row;
    }

    private async Task<ContainerRow> FoundAsync(string name, CancellationToken cancel)
    {
        (EngineState state, ContainerSnapshot snapshot) = await EngineHoldsAsync(again: false, cancel, containersOnly: true);
        if (state.Status is not (EngineStatus.Ready or EngineStatus.NoCompose))
        {
            throw new InvalidOperationException(state.Problem ?? "The container engine is not running");
        }
        return ContainerRow.Named(snapshot, name) ?? throw new ArgumentException($"No container, Compose project or project/service is named {name}: containers lists them");
    }

    /// <summary>The engine's state and, when it can serve, what it holds, read off the window's thread.</summary>
    private Task<(EngineState State, ContainerSnapshot Snapshot)> EngineHoldsAsync(bool again, CancellationToken cancel, bool containersOnly = false)
    {
        ContainerEngine engine = window.Engine;
        return RanAsync(async () =>
        {
            EngineState state = await engine.StateAsync(again, cancel);
            return (state, state.Status is EngineStatus.Ready or EngineStatus.NoCompose ? await ContainerSnapshot.ReadAsync(engine, cancel, containersOnly) : ContainerSnapshot.Empty);
        }, cancel);
    }

    /// <summary>An engine's command run off the window's thread, its failure the agent's to hear in the engine's words.</summary>
    private static async Task<T> RanAsync<T>(Func<Task<T>> command, CancellationToken cancel)
    {
        try
        {
            return await BackgroundWork.Unheld(command, cancel);
        }
        catch (Exception failed) when (failed is ContainerCommandException or System.Text.Json.JsonException || ChildFailures.Of(failed))
        {
            throw new InvalidOperationException(ContainerFailure.Why(failed), failed);
        }
    }

    /// <summary>What a container or a command wrote, its secrets masked across the full text before cutting and its end kept
    /// within <paramref name="room"/> characters (JSON-escaped size), with how many lines before it were left out.</summary>
    private static (string Shown, int Left) MaskedLast(string written, int room)
    {
        (string tail, int leftBefore) = ContainerSecrets.EndLinesOf(written, room);
        (string shown, int leftMore) = AgentAnswers.LastLines(tail, room, Size);
        return (shown, leftBefore + leftMore);
    }

    internal static string LastLogOf(string written, string how)
    {
        (string shown, int left) = MaskedLast(written, AgentAnswers.MostCharacters - WordsRoom);
        return left == 0 ? shown : $"{AgentAnswers.More(left, "line", how)}\n{shown}";
    }
}

/// <summary>The engine as an agent reads it: its name (Docker, Podman, WSL Containers), status and problem, context and versions,
/// Compose projects and containers.</summary>
public sealed record ContainersInfo(string Engine, string Status, string? Problem, string? Context, string? Version, string? Compose, IReadOnlyList<ComposeInfo> Projects,
    IReadOnlyList<ContainerSummary> Containers);

/// <summary>A Compose project: its name, how many of its containers stand in each state, and its services.</summary>
public sealed record ComposeInfo(string Name, string Status, IReadOnlyList<string> Services);

/// <summary>A container: name, id, image, state, health, its project and service, its published ports, and whether
/// Testcontainers started it.</summary>
public sealed record ContainerSummary(string Name, string Id, string Image, string State, string? Health, string? Project, string? Service,
    IReadOnlyList<string> Ports, bool? Testcontainers);

/// <summary>A command run in a container: its exit code, output and errors.</summary>
public sealed record ContainerExecuted(int ExitCode, string Output, string? Errors)
{
    /// <summary>How many lines before those given were left out, and how to read them; null for none.</summary>
    public string? More { get; init; }
}
