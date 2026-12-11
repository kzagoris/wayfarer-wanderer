// After Passenger 72f86ac4 Updates/UpdatesState.cs (MIT, notices/Passenger/LICENSE): what the update check
// keeps that Wayfarer keeps as state, the version whose release notes What's New showed last (or a fresh
// state began on), so a newer version shows its own once.
using System.Text.Json.Nodes;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>What the update check keeps: the version whose release notes What's New showed last, or the one a
/// fresh state began on; null in a state an older Wayfarer kept, which counts as an older version's.</summary>
public sealed record UpdatesState : IStateDocument<UpdatesState>
{
    /// <summary>The version whose release notes What's New showed last (or a fresh state began on).</summary>
    public string? NotesShown { get; init; }

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>A version kept blank is none.</summary>
    public UpdatesState Clamped() => this with
    {
        NotesShown = string.IsNullOrWhiteSpace(NotesShown) ? null : NotesShown.Trim(),
    };
}
