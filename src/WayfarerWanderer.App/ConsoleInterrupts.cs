using System.Runtime.InteropServices;

namespace WayfarerWanderer.App;

/// <summary>Has the programs Wayfarer starts hear Ctrl+C. Windows hands a process its parent's choice to ignore it, which a
/// launcher that starts programs in a process group of their own makes (Git Bash, an agent's shell): Wayfarer started so
/// would pass that on, and neither the key typed in a console nor Stop, which sends it, would reach a program.</summary>
internal static partial class ConsoleInterrupts
{
    /// <summary>Takes back the choice for this process and what it starts from now on. Wayfarer itself has no console of its
    /// launcher's to hear the key on. Nothing on macOS and Linux.</summary>
    public static void Hear()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = SetConsoleCtrlHandler(0, add: false);
        }
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}
