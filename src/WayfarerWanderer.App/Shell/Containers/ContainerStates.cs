// From Passenger 32c967849 src/Passenger.App/Containers/ContainerStates.cs, MIT (notices/Passenger/LICENSE): English literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>The states a container engine gives a container (<see cref="ContainerInfo.State"/>, inspect's State.Status,
/// Compose's ps), each named once as Docker and Podman write them, and the one reading of them into words that the
/// Containers window, its tips, its Details and an agent's tools share (<see cref="Said"/>).</summary>
public static class ContainerStates
{
    public const string Created = "created";
    public const string Running = "running";
    public const string Paused = "paused";
    public const string Restarting = "restarting";
    public const string Removing = "removing";
    public const string Exited = "exited";
    public const string Dead = "dead";

    /// <summary>Podman's: made, and its runtime set up to start it.</summary>
    public const string Initialized = "initialized";

    /// <summary>Podman's: its process is being ended.</summary>
    public const string Stopping = "stopping";

    /// <summary>Podman's: its process ended, before Podman cleans up after it (exited then).</summary>
    public const string Stopped = "stopped";

    /// <summary>Podman's, for a state it could not read.</summary>
    public const string Unknown = "unknown";

    /// <summary>Whether a container in a state has a health of its own: one not started or ended has none, though the engine
    /// keeps the last check's answer.</summary>
    public static bool HasHealth(string? state) =>
        (state ?? string.Empty).ToLowerInvariant() is not (Created or Initialized or Stopping or Stopped or Exited or Dead or Removing);

    /// <summary>A state as a person reads it: each state Docker and Podman name in words, Unknown where the engine gives none,
    /// and one a later engine adds as it gives it.</summary>
    public static string Said(string? state) => (state ?? string.Empty).ToLowerInvariant() switch
    {
        "" or Unknown => "Unknown",
        Created => "Created",
        Running => "Running",
        Paused => "Paused",
        Restarting => "Restarting",
        Removing => "Removing",
        Exited => "Exited",
        Dead => "Dead",
        Initialized => "Initialized",
        Stopping => "Stopping",
        Stopped => "Stopped",
        _ => state ?? string.Empty,
    };

    /// <summary>A container's state as its row's tips say it: in the IDE's words, then how its last run ended where it
    /// exited or is restarting after a crash, its code as Linux, which runs its program, writes it.</summary>
    public static string Told(ContainerInfo container) => container.ExitCode is { } code && container.State is Exited or Restarting
        ? $"{Said(container.State)}, {ExitCodes.Words(code, windows: false).Shown}"
        : Said(container.State);

    /// <summary>How many of some containers stand in each state, as a Compose project's row says it after
    /// its name ("Running (2) and Exited (1)"), in the order the states first come.</summary>
    public static string Counted(IEnumerable<ContainerInfo> containers) =>
        Plural.Listed([.. containers.GroupBy(c => c.State, StringComparer.Ordinal).Select(g => $"{Said(g.Key)} ({Numbers.Said(g.Count())})")]);
}
