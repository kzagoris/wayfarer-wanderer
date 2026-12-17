using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell;

/// <summary>Which of this process's variables the login shell's never replace. The shell inherits the environment as it was
/// when it started and gives it back later, so a variable set for a moment then would come back for good.</summary>
internal static class ShellVariables
{
    /// <summary>Never taken from the shell, set here or not: the AppImage mount's, which Main clears; the display scale, set
    /// only while Avalonia starts (<see cref="LinuxDisplayScale"/>); and Wayfarer's own state, read as it started.</summary>
    private static readonly HashSet<string> Never =
    [
        "APPIMAGE", "APPDIR", "ARGV0", "OWD",
        LinuxDisplayScale.AvaloniaGlobalScale, LinuxDisplayScale.AvaloniaScreenScales,
        StateStore.Variable, McpNames.StartVariable, McpNames.StartedForVariable, McpNames.RelaySessionVariable,
    ];

    /// <summary>Whether this process keeps <paramref name="name"/> as it has it.</summary>
    public static bool Keeps(string name) => Keeps(name, Environment.GetEnvironmentVariable(name) is not null);

    /// <summary>Whether a process keeps <paramref name="name"/>, which it has where <paramref name="isSet"/>. Any other
    /// <c>WAYFARER_*</c> is a setting a person may export in a profile (WAYFARER_JDTLS_HOME), which what this start was given
    /// wins over.</summary>
    internal static bool Keeps(string name, bool isSet) =>
        Never.Contains(name) || (isSet && name.StartsWith("WAYFARER_", StringComparison.Ordinal));
}
