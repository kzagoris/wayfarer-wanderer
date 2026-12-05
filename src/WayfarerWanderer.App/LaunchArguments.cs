using System.Globalization;

namespace WayfarerWanderer.App;

/// <summary>The desktop app's command line: <c>WayfarerWanderer.App [FOLDER] [--new-window] [--no-mcp]</c>, or an agent's
/// server, <c>WayfarerWanderer.App --mcp-attach [PID] [FOLDER]</c>. FOLDER opens in the window in place of the folder open
/// as Wayfarer last quit, as a recent folder of the taskbar's jump list, the Dock's menu or the desktop's recently used list
/// starts it; <c>--new-window</c> is a window with nothing open, the jump list's New Window; <c>--no-mcp</c> is a window that
/// never lets agents in. <c>--mcp-attach</c> is what an agent starts as its Model Context Protocol server, on standard input
/// and output, joining at its first tool call the window whose folder holds FOLDER (else the agent's working folder), of the
/// running Wayfarer PID names where one is named; it takes no other flag. A flag it does not know (<c>--mcp</c>, an agent's
/// own IDE with no window, among them), a flag given twice, a PID it cannot read, or a second folder is fatal, never ignored;
/// Velopack's own <c>--velo…</c> flags are Velopack's.</summary>
public sealed record LaunchArguments(string? Folder, bool NewWindow)
{
    public const string NewWindowFlag = "--new-window";

    public const string McpAttachFlag = "--mcp-attach";

    public const string NoMcpFlag = "--no-mcp";

    private const string Usage = $"WayfarerWanderer.App [FOLDER] [{NewWindowFlag}] [{NoMcpFlag}] | {McpAttachFlag} [PID] [FOLDER]";

    public static LaunchArguments None { get; } = new(null, false);

    /// <summary><c>--mcp-attach</c>: the process is an agent's server, not a window, so its standard output is the agent's
    /// JSON-RPC from the first byte.</summary>
    public bool McpAttach { get; init; }

    /// <summary>The running Wayfarer's process <c>--mcp-attach</c> names, or null for whichever window holds the folder.</summary>
    public int? AttachTo { get; init; }

    /// <summary>Whether the window may let agents in over its socket (<c>--no-mcp</c> says never).</summary>
    public bool ListenForAgents { get; init; } = true;

    public static LaunchArguments Parse(IReadOnlyList<string> arguments)
    {
        string? folder = null;
        bool newWindow = false;
        bool attach = false;
        int? attachTo = null;
        bool listen = true;
        HashSet<string> given = new(StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (argument.StartsWith("--velo", StringComparison.Ordinal))
            {
                continue;
            }
            if (argument.StartsWith("--", StringComparison.Ordinal))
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
                        throw new FormatException($"'{argument}' is no flag Wayfarer takes: {Usage}");
                }
            }
            else if (folder is not null)
            {
                throw new FormatException($"Wayfarer opens one folder, not both '{folder}' and '{argument}'");
            }
            else
            {
                folder = Path.GetFullPath(argument);
            }
        }
        if (attach && given.FirstOrDefault(flag => flag != McpAttachFlag) is { } other)
        {
            throw new FormatException($"{McpAttachFlag} joins a running Wayfarer's window and takes only its process id and a folder, not {other}");
        }
        if (attach && folder is not null && File.Exists(folder))
        {
            throw new FormatException($"{McpAttachFlag} finds the window by its folder, and '{folder}' is a file");
        }
        if (folder is not null && newWindow)
        {
            throw new FormatException($"{NewWindowFlag} opens nothing, so it takes no folder ('{folder}')");
        }
        return new LaunchArguments(folder, newWindow) { McpAttach = attach, AttachTo = attachTo, ListenForAgents = listen };
    }
}
