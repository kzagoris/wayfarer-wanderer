using System.Diagnostics;
using System.Globalization;
using Passenger.Core;
using Passenger.Text;
using Velopack.Locators;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Wayfarer the person would start, as a program outside this process starts it: what <c>--mcp-attach</c>
/// starts a window on a folder with, and what an agent's setup command names. Inside the AppImage it is the AppImage itself
/// (<see cref="ThisCopy.AppImage"/>, read before Main takes <c>APPIMAGE</c> out of the environment), never the program on
/// its mount, which goes away with the process that mounted it; in a Windows Velopack install it is the executable in its
/// stable <c>current</c> folder; on macOS a new instance of the app bundle (started through LaunchServices) and for setup
/// commands the binary inside <c>WayfarerWanderer.app</c>; elsewhere this copy's own path.</summary>
internal static class InstalledApp
{
    /// <summary>The program that starts Wayfarer and outlives updates, or null where this process cannot tell where it is
    /// installed.</summary>
    public static string? Program => ProgramOf(
        ThisCopy.AppImage,
        Environment.ProcessPath,
        OperatingSystem.IsWindows() && VelopackLocator.IsCurrentSet ? VelopackLocator.Current.AppContentDir : null,
        Product.Program);

    /// <summary>The program that starts Wayfarer from an AppImage's path, a Velopack <c>current</c> folder, this process's
    /// executable, and the product's app host beside its assemblies (used when hosted by <c>dotnet</c>, as in tests).</summary>
    internal static string? ProgramOf(string? appImage, string? processPath, string? velopackCurrent = null, string? productProgram = null)
    {
        if (!string.IsNullOrEmpty(appImage))
        {
            return appImage;
        }
        if (!string.IsNullOrEmpty(velopackCurrent))
        {
            string exe = $"{Product.ProgramName}.exe";
            return velopackCurrent.Contains('\\', StringComparison.Ordinal)
                ? $"{velopackCurrent.TrimEnd('\\')}\\{exe}"
                : Path.Combine(velopackCurrent, exe);
        }
        if (!string.IsNullOrEmpty(processPath))
        {
            return productProgram is not null && IsGenericHost(processPath) ? productProgram : processPath;
        }
        return productProgram;
    }

    /// <summary>Whether <paramref name="processPath"/> is a generic runtime or test runner (<c>dotnet</c>, <c>testhost</c>,
    /// <c>*.Tests</c>) rather than Wayfarer's own executable (including a renamed portable copy).</summary>
    private static bool IsGenericHost(string processPath)
    {
        int slash = processPath.LastIndexOfAny(['/', '\\']);
        string file = slash >= 0 ? processPath[(slash + 1)..] : processPath;
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            file = file[..^4];
        }
        return file.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || file.Equals("testhost", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("testhost.", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The app bundle the program is in on macOS, else null.</summary>
    public static string? Bundle => OperatingSystem.IsMacOS() ? BundleOf(Environment.ProcessPath) : null;

    /// <summary>The macOS <c>.app</c> bundle holding <paramref name="program"/> (either <c>Contents/MacOS/…</c> or
    /// <c>Contents/Resources/app/…</c>), else null.</summary>
    internal static string? BundleOf(string? program)
    {
        if (string.IsNullOrEmpty(program))
        {
            return null;
        }
        if (MacBundles.Of(program) is { } direct)
        {
            return direct;
        }
        for (string? at = Path.GetDirectoryName(program); !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            if (Path.GetFileName(at) == "Contents" && Path.GetDirectoryName(at) is { } bundle && MacBundles.Named(bundle))
            {
                return bundle;
            }
        }
        return null;
    }

    /// <summary>How long LaunchServices has to say whether it started the app.</summary>
    private static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(30);

    /// <summary>The command that starts the installed Wayfarer on <paramref name="folder"/>, in that folder, with
    /// <paramref name="variables"/> set: through LaunchServices on macOS (<see cref="BundleCommand"/>), else the program
    /// itself.</summary>
    public static ProcessStartInfo Command(string folder, IReadOnlyDictionary<string, string> variables) =>
        Command(folder, null, null, variables);

    /// <summary>The command that starts the installed Wayfarer on <paramref name="folder"/>, opening
    /// <paramref name="file"/> at <paramref name="caret"/> where that is given (Open in New Window): the folder, the
    /// file and the caret each their own argument, never a shell string.</summary>
    public static ProcessStartInfo Command(string folder, string? file, TextPosition? caret, IReadOnlyDictionary<string, string> variables)
    {
        string[] arguments = ArgumentsOf(folder, file, caret);
        if (Bundle is { } app)
        {
            return BundleCommand(app, folder, variables, arguments);
        }
        string program = Program ?? throw new InvalidOperationException($"{Product.Name} cannot tell where it is installed, to start it");
        ProcessStartInfo start = ChildProcesses.Command(program, arguments, folder);
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }
        return start;
    }

    /// <summary>The arguments a window started on a folder takes: the folder, then the file and caret where given,
    /// <c>--caret</c>'s line and column counted from 1.</summary>
    internal static string[] ArgumentsOf(string folder, string? file, TextPosition? caret)
    {
        if (file is null)
        {
            return [folder];
        }
        return caret is { } at
            ? [folder, LaunchArguments.FileFlag, file, LaunchArguments.CaretFlag, string.Create(CultureInfo.InvariantCulture, $"{at.Line + 1}:{at.Column + 1}")]
            : [folder, LaunchArguments.FileFlag, file];
    }

    /// <summary>LaunchServices' command for a new instance of <paramref name="app"/> on <paramref name="folder"/>:
    /// <c>open -n --env … -a APP --args FOLDER</c>. A Wayfarer is one window a process and reads its folder from its
    /// arguments alone, so a running one, which a plain <c>open -a APP FOLDER</c> hands the folder to as an event it has no
    /// handler for, is never asked: the new one takes the folder and the variables.</summary>
    internal static ProcessStartInfo BundleCommand(string app, string folder, IReadOnlyDictionary<string, string> variables) =>
        BundleCommand(app, folder, variables, [folder]);

    internal static ProcessStartInfo BundleCommand(string app, string folder, IReadOnlyDictionary<string, string> variables, IReadOnlyList<string> arguments) =>
        ChildProcesses.Command("/usr/bin/open", ["-n", .. variables.SelectMany(v => new[] { "--env", $"{v.Key}={v.Value}" }), "-a", app, "--args", .. arguments], folder);

    /// <summary>Starts the installed Wayfarer on <paramref name="folder"/> apart from this process, which it outlives: a
    /// session of its own, its standard input, output and error none of this process's (an agent's JSON-RPC). On macOS,
    /// LaunchServices' answer is waited for (<see cref="LaunchLimit"/>), so a start it refuses says why at once.</summary>
    public static Task StartAsync(string folder, IReadOnlyDictionary<string, string> variables, CancellationToken cancel) =>
        StartAsync(folder, variables, cancel, [folder]);

    public static Task StartAsync(string folder, string? file, TextPosition? caret, IReadOnlyDictionary<string, string> variables, CancellationToken cancel) =>
        StartAsync(folder, variables, cancel, ArgumentsOf(folder, file, caret));

    private static async Task StartAsync(string folder, IReadOnlyDictionary<string, string> variables, CancellationToken cancel, IReadOnlyList<string> arguments)
    {
        if (Bundle is { } app)
        {
            ChildResult opened = await ChildProcesses.RunAsync(BundleCommand(app, folder, variables, arguments), limit: LaunchLimit, cancel: cancel);
            if (!opened.Succeeded)
            {
                throw new InvalidOperationException($"LaunchServices did not start {Product.Name}: {(opened.Error.Trim() is { Length: > 0 } said ? said : ExitCodes.Said(opened.ExitCode))}");
            }
            return;
        }
        string program = Program ?? throw new InvalidOperationException($"{Product.Name} cannot tell where it is installed, to start it");
        ProcessStartInfo start = ChildProcesses.Command(program, arguments, folder);
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }
        ChildProcesses.StartApart(start);
    }
}
