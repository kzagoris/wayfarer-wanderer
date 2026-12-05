using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Wayfarer the person would start, as a program outside this process starts it: what <c>--mcp-attach</c>
/// starts a window on a folder with, and what an agent's setup command names. Inside the AppImage it is the AppImage itself
/// (<see cref="ThisCopy.AppImage"/>, read before Main takes <c>APPIMAGE</c> out of the environment), never the program on
/// its mount, which goes away with the process that mounted it; on macOS the app bundle, which LaunchServices starts;
/// elsewhere this program.</summary>
internal static class InstalledApp
{
    /// <summary>The program that starts Wayfarer, or null where this process cannot tell where it is installed.</summary>
    public static string? Program => ThisCopy.AppImage ?? Environment.ProcessPath;

    /// <summary>The app bundle the program is in on macOS, else null.</summary>
    public static string? Bundle => OperatingSystem.IsMacOS() ? MacBundles.Of(Environment.ProcessPath) : null;

    /// <summary>The command that starts the installed Wayfarer on <paramref name="folder"/>, in that folder, with
    /// <paramref name="variables"/> set: through LaunchServices on macOS (<c>open --env … -a</c>), else the program itself.</summary>
    public static ProcessStartInfo Command(string folder, IReadOnlyDictionary<string, string> variables)
    {
        if (Bundle is { } app)
        {
            // The variables reach only a Wayfarer LaunchServices starts; one running already opens the folder as it is.
            return ChildProcesses.Command("/usr/bin/open", [.. variables.SelectMany(v => new[] { "--env", $"{v.Key}={v.Value}" }), "-a", app, folder], folder);
        }
        string program = Program ?? throw new InvalidOperationException($"{Product.Name} cannot tell where it is installed, to start it");
        ProcessStartInfo start = ChildProcesses.Command(program, [folder], folder);
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }
        return start;
    }

    /// <summary>Starts the installed Wayfarer on <paramref name="folder"/> apart from this process, which it outlives: a
    /// session of its own, its standard input, output and error none of this process's (an agent's JSON-RPC).</summary>
    public static void Start(string folder, IReadOnlyDictionary<string, string> variables) => ChildProcesses.StartApart(Command(folder, variables));
}
