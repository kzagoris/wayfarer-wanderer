// From Passenger 914d39e52 src/Passenger.App/XDisplay.cs, MIT (notices/Passenger/LICENSE): read from the environment
// alone (no Xlib probe), English words in place of CommandLineWords, Wayfarer's --mcp in the advice.
using Passenger.Core;

namespace WayfarerWanderer.App;

/// <summary>Whether a Linux start has an X display to open its window on, as the environment names one (Avalonia's X11
/// platform, which Wayfarer's desktop build uses, needs DISPLAY even in a Wayland session, through Xwayland). Asked before
/// that platform is set up, which would end the process on an exception: a start that shows a window says why in words
/// and ends instead (<see cref="Program"/>), and an agent's relay about to start one refuses its call at once
/// (<see cref="Mcp.McpProxy"/>) rather than waiting out its start limit for a window that never comes. A Wayfarer nobody
/// sees (<c>--mcp</c>, <c>--headless</c>) needs no display, and never asks.</summary>
internal static class XDisplay
{
    /// <summary>Why no window can open here, in words a person acts on, or null where DISPLAY names a display, and off
    /// Linux, whose systems alone take a window's display from the environment.</summary>
    public static string? Lack() => LackIn(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable);

    /// <summary><see cref="Lack"/> for a system (<paramref name="linux"/>) and its environment (<paramref name="variable"/>).</summary>
    internal static string? LackIn(bool linux, Func<string, string?> variable)
    {
        if (!linux || variable(NoDisplay.X11) is { Length: > 0 })
        {
            return null;
        }
        // The socket a process nobody sees names in a compositor's place is no session's.
        bool wayland = variable(NoDisplay.Wayland) is { Length: > 0 } socket && socket != NoDisplay.Nowhere;
        return wayland
            ? $"WAYLAND_DISPLAY names a Wayland session but DISPLAY is not set, and {Product.Name} opens its window through Xwayland: "
                + "set DISPLAY to the session's X display (as echo $DISPLAY says in a terminal of that session, usually :0)"
            : $"no display to open {Product.Name}'s window on: DISPLAY and WAYLAND_DISPLAY are not set. Start it from your desktop session, "
                + "or set DISPLAY to that session's X display (usually :0)";
    }
}
