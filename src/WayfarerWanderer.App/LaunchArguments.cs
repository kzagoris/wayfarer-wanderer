using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.App;

/// <summary>The desktop app's command line: <c>WayfarerWanderer.App [FOLDER] [--new-window] [--no-mcp]</c>, or an agent's
/// server, <c>WayfarerWanderer.App --mcp-attach [PID] [FOLDER]</c>, or a window nobody is at, <c>--headless [FOLDER]</c>. FOLDER opens in the window in place of the folder open
/// as Wayfarer last quit, as a recent folder of the taskbar's jump list, the Dock's menu or the desktop's recently used list
/// starts it; <c>--new-window</c> is a window with nothing open, the jump list's New Window; <c>--no-mcp</c> is a window that
/// never lets agents in. <c>--mcp-attach</c> is what an agent starts as its Model Context Protocol server, on standard input
/// and output, joining at its first tool call the window whose folder holds FOLDER (else the agent's working folder), of the
/// running Wayfarer PID names where one is named; it takes no other flag, and its FOLDER is one there. An empty argument
/// names nothing, as Passenger reads it; anything else that begins with <c>-</c> is a flag. A flag it does not know
/// (<c>--mcp</c>, an agent's own IDE with no window, and Velopack's hooks outside an install among them), a flag given twice,
/// a PID it cannot read, a path it cannot read, or a second folder is fatal, never ignored. Velopack's hooks on an install
/// are Velopack's, before this reads anything (<see cref="IsInstallerHook"/>).</summary>
public sealed record LaunchArguments(string? Folder, bool NewWindow)
{
    public const string NewWindowFlag = "--new-window";

    public const string McpAttachFlag = "--mcp-attach";

    public const string McpFlag = "--mcp";

    public const string NoMcpFlag = "--no-mcp";

    public const string HeadlessFlag = "--headless";

    private const string Usage = $"WayfarerWanderer.App [FOLDER] [{NewWindowFlag}] [{NoMcpFlag}] | {McpAttachFlag} [PID] [FOLDER] | {McpFlag} [FOLDER] | {HeadlessFlag} [FOLDER]";

    /// <summary>The first arguments Velopack 1.2.161's <c>VelopackApp.Run</c> takes as an installer's hook, in any case, the
    /// version after it: its own and Squirrel's former ones.</summary>
    private static readonly HashSet<string> InstallerHooks = new(StringComparer.OrdinalIgnoreCase)
    {
        "--veloapp-install", "--veloapp-updated", "--veloapp-obsolete", "--veloapp-uninstall",
        "--squirrel-install", "--squirrel-updated", "--squirrel-obsolete", "--squirrel-uninstall",
    };

    public static LaunchArguments None { get; } = new(null, false);

    /// <summary><c>--mcp-attach</c>: the process is an agent's server, not a window, so its standard output is the agent's
    /// JSON-RPC from the first byte.</summary>
    public bool McpAttach { get; init; }

    /// <summary><c>--mcp [FOLDER]</c>: an agent's own headless IDE on standard input and output, trusting its folder and
    /// asking no consent questions.</summary>
    public bool Mcp { get; init; }

    /// <summary>The running Wayfarer's process <c>--mcp-attach</c> names, or null for whichever window holds the folder.</summary>
    public int? AttachTo { get; init; }

    /// <summary><c>--headless</c>: a person's window on the headless platform, nobody at it, which <c>--mcp-attach</c> starts
    /// for the tests (<see cref="Mcp.McpNames.StartVariable"/>) and which lives until its standard input ends.</summary>
    public bool Headless { get; init; }

    /// <summary>Whether the window may let agents in over its socket (<c>--no-mcp</c> says never).</summary>
    public bool ListenForAgents { get; init; } = true;

    /// <summary>Whether the command line is an installer's hook, as Velopack reads one: a hook's name first, in any case,
    /// then the version. An install hands it to Velopack before anything else reads it, and Velopack ends the process.</summary>
    public static bool IsInstallerHook(IReadOnlyList<string> arguments) => arguments.Count >= 2 && InstallerHooks.Contains(arguments[0]);

    /// <summary>Whether the command line asks for an agent's MCP server (<c>--mcp-attach</c> or <c>--mcp</c>), which nothing
    /// else that starts before it (git's askpass and gpg) may take for its own: neither is ever given these flags.</summary>
    public static bool AsksForAttach(IReadOnlyList<string> arguments) =>
        arguments.Contains(McpAttachFlag, StringComparer.Ordinal) || arguments.Contains(McpFlag, StringComparer.Ordinal);

    public static LaunchArguments Parse(IReadOnlyList<string> arguments)
    {
        string? folder = null;
        bool newWindow = false;
        bool attach = false;
        bool mcp = false;
        bool headless = false;
        int? attachTo = null;
        bool listen = true;
        HashSet<string> given = new(StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (argument.Length == 0)
            {
                // Names nothing, as Passenger reads it: a launcher's empty folder, never the folder Wayfarer was started in.
                continue;
            }
            if (argument.StartsWith('-'))
            {
                if (!given.Add(argument))
                {
                    throw new FormatException($"{argument} is given twice");
                }
                switch (argument)
                {
                    case NewWindowFlag:
                        newWindow = true;
                        break;
                    case NoMcpFlag:
                        listen = false;
                        break;
                    case HeadlessFlag:
                        headless = true;
                        break;
                    case McpFlag:
                        mcp = true;
                        break;
                    case McpAttachFlag:
                        attach = true;
                        // A process id comes straight after the flag, digits alone, as Passenger's does: a folder named only
                        // in digits is given as ./123.
                        if (i + 1 < arguments.Count && arguments[i + 1].Length > 0 && arguments[i + 1].All(char.IsAsciiDigit))
                        {
                            i++;
                            attachTo = int.TryParse(arguments[i], NumberStyles.None, CultureInfo.InvariantCulture, out int process) && process > 0
                                ? process
                                : throw new FormatException($"{McpAttachFlag} takes the process id of a running Wayfarer, not '{arguments[i]}'");
                        }
                        break;
                    default:
                        throw new FormatException($"'{argument}' is no flag Wayfarer takes (a folder that begins with - is given as ./{argument}): {Usage}");
                }
            }
            else if (folder is not null)
            {
                throw new FormatException($"Wayfarer opens one folder, not both '{folder}' and '{argument}'");
            }
            else
            {
                folder = argument;
            }
        }
        if (attach && given.FirstOrDefault(flag => flag != McpAttachFlag) is { } other)
        {
            throw new FormatException($"{McpAttachFlag} joins a running Wayfarer's window and takes only its process id and a folder, not {other}");
        }
        if (mcp && given.FirstOrDefault(flag => flag != McpFlag) is { } besideMcp)
        {
            throw new FormatException($"{McpFlag} starts a headless Wayfarer on stdio and takes only a folder, not {besideMcp}");
        }
        if (headless && given.FirstOrDefault(flag => flag != HeadlessFlag) is { } beside)
        {
            throw new FormatException($"{HeadlessFlag} is a window nobody is at, for an agent, and takes only a folder, not {beside}");
        }
        string? whole = folder is null ? null : Whole(folder);
        if ((attach || mcp) && whole is not null)
        {
            string flag = attach ? McpAttachFlag : McpFlag;
            // The folder must exist on disk: never a file, a path not there, or a file spelled as a folder (file/).
            if (!Directory.Exists(whole))
            {
                throw new FormatException(File.Exists(whole)
                    ? $"{flag} takes a folder, and '{folder}' is a file"
                    : $"{flag} takes a folder, and '{folder}' is no folder");
            }
            whole = PathNames.Canonical(whole);
        }
        if (whole is not null && newWindow)
        {
            throw new FormatException($"{NewWindowFlag} opens nothing, so it takes no folder ('{whole}')");
        }
        return new LaunchArguments(whole, newWindow) { McpAttach = attach, Mcp = mcp, AttachTo = attachTo, ListenForAgents = listen, Headless = headless };
    }

    /// <summary>The path made whole from the folder Wayfarer was started in; one the system cannot read as a path (a NUL in
    /// it, a name Windows refuses) is fatal as the rest of the command line is.</summary>
    private static string Whole(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FormatException($"'{path}' is no path Wayfarer can read: {error.Message}");
        }
    }
}
