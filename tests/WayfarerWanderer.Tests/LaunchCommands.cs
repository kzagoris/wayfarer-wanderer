using System.Diagnostics;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Commands of a configuration that is not resolved yet, which the product always resolves first.</summary>
internal static class LaunchCommands
{
    /// <summary>The command of what the configuration names in <paramref name="snapshot"/> (<see cref="JvmTarget.Resolve"/>).</summary>
    public static ProcessStartInfo Command(this IJvmLaunchAdapter adapter, WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration) =>
        adapter.Command(JvmTarget.Resolve(snapshot, configuration), configuration);
}
