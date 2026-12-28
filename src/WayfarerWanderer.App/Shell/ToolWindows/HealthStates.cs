// From Passenger 32c967849 src/Passenger.App/ToolWindows/HealthStates.cs, MIT (notices/Passenger/LICENSE): English literals in place of Words.
using Avalonia.Controls;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>The health a container's health check gives it (Docker's and Podman's healthy, unhealthy, starting), each named
/// once whatever its case, and the one reading of them into words and a tag that the Containers window, its Details and an
/// agent's tools share (<see cref="Said"/>, <see cref="Tag"/>).</summary>
public static class HealthStates
{
    public const string Healthy = "healthy";
    public const string Unhealthy = "unhealthy";

    /// <summary>Docker's and Podman's: its check has not yet passed, nor failed often enough to call it unhealthy.</summary>
    public const string Starting = "starting";

    /// <summary>A health as a person reads it: each health Docker and Podman name in words, and one a later engine adds as it
    /// gives it.</summary>
    public static string Said(string health) => health.ToLowerInvariant() switch
    {
        Healthy => "Healthy",
        Unhealthy => "Unhealthy",
        Starting => "Starting",
        _ => health,
    };

    /// <summary>Whether a health is unhealthy, whatever its case.</summary>
    public static bool IsUnhealthy(string? health) => string.Equals(health, Unhealthy, StringComparison.OrdinalIgnoreCase);

    /// <summary>A health as a tag in its colour, as the lists and the Details tabs show it beside a state: healthy as a
    /// passed test, unhealthy as an error, any other as a warning.</summary>
    public static Border Tag(string health) => Tags.Of(Said(health),
        string.Equals(health, Healthy, StringComparison.OrdinalIgnoreCase) ? TokenKeys.Test_Passed : IsUnhealthy(health) ? TokenKeys.Error : TokenKeys.Warning);
}
