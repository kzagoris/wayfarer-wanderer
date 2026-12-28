using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>What a failed engine command says to a person: a common failure of .NET's (a program not found, a time limit)
/// in the IDE's words, else the engine's own message.</summary>
internal static class ContainerFailure
{
    public static string Why(Exception failure) => SystemFailures.Of(failure).Shown;
}
