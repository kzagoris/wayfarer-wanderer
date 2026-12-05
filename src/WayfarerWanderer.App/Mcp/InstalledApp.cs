using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Wayfarer the person would start, as a program outside this process starts it: what <c>--mcp-attach</c>
/// starts a window on a folder with, and what an agent's setup command names. Inside the AppImage it is the AppImage itself
/// (<see cref="ThisCopy.AppImage"/>, read before Main takes <c>APPIMAGE</c> out of the environment), never the program on
/// its mount, which goes away with the process that mounted it; on macOS a new instance of the app bundle, which
/// LaunchServices starts; elsewhere this program.</summary>
internal static class InstalledApp
{
    /// <summary>The program that starts Wayfarer, or null where this process cannot tell where it is installed.</summary>
    public static string? Program => ProgramOf(ThisCopy.AppImage, Environment.ProcessPath);

    /// <summary>The program that starts Wayfarer from an AppImage's path, where this copy is one, and this process's own.</summary>
    internal static string? ProgramOf(string? appImage, string? processPath) => appImage ?? processPath;

    /// <summary>The app bundle the program is in on macOS, else null.</summary>
    public static string? Bundle => OperatingSystem.IsMacOS() ? MacBundles.Of(Environment.ProcessPath) : null;

    /// <summary>How long LaunchServices has to say whether it started the app.</summary>
    private static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(30);

    /// <summary>The command that starts the installed Wayfarer on <paramref name="folder"/>, in that folder, with
    /// <paramref name="variables"/> set: through LaunchServices on macOS (<see cref="BundleCommand"/>), else the program
    /// itself.</summary>
    public static ProcessStartInfo Command(string folder, IReadOnlyDictionary<string, string> variables)
    {
        if (Bundle is { } app)
        {
            return BundleCommand(app, folder, variables);
        }
        string program = Program ?? throw new InvalidOperationException($"{Product.Name} cannot tell where it is installed, to start it");
        ProcessStartInfo start = ChildProcesses.Command(program, [folder], folder);
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }
        return start;
    }

    /// <summary>LaunchServices' command for a new instance of <paramref name="app"/> on <paramref name="folder"/>:
    /// <c>open -n --env … -a APP --args FOLDER</c>. A Wayfarer is one window a process and reads its folder from its
    /// arguments alone, so a running one, which a plain <c>open -a APP FOLDER</c> hands the folder to as an event it has no
    /// handler for, is never asked: the new one takes the folder and the variables.</summary>
    internal static ProcessStartInfo BundleCommand(string app, string folder, IReadOnlyDictionary<string, string> variables) =>
        ChildProcesses.Command("/usr/bin/open", ["-n", .. variables.SelectMany(v => new[] { "--env", $"{v.Key}={v.Value}" }), "-a", app, "--args", folder], folder);

    /// <summary>Starts the installed Wayfarer on <paramref name="folder"/> apart from this process, which it outlives: a
    /// session of its own, its standard input, output and error none of this process's (an agent's JSON-RPC). On macOS,
    /// LaunchServices' answer is waited for (<see cref="LaunchLimit"/>), so a start it refuses says why at once.</summary>
    public static async Task StartAsync(string folder, IReadOnlyDictionary<string, string> variables, CancellationToken cancel)
    {
        if (Bundle is { } app)
        {
            ChildResult opened = await ChildProcesses.RunAsync(BundleCommand(app, folder, variables), limit: LaunchLimit, cancel: cancel);
            if (!opened.Succeeded)
            {
                throw new InvalidOperationException($"LaunchServices did not start {Product.Name}: {(opened.Error.Trim() is { Length: > 0 } said ? said : ExitCodes.Said(opened.ExitCode))}");
            }
            return;
        }
        ChildProcesses.StartApart(Command(folder, variables));
    }
}
