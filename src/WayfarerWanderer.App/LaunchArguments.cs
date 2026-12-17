using System.Globalization;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>The desktop app's command line: <c>WayfarerWanderer.App [FOLDER | --worktree NAME] [--file FILE [--caret LINE[:COLUMN]]] [--new-window] [--no-mcp]</c>, an agent's
/// attached server <c>WayfarerWanderer.App --mcp-attach [PID] [FOLDER]</c>, an agent's own headless stdio IDE
/// <c>WayfarerWanderer.App --mcp [FOLDER]</c>, or a window nobody is at, <c>--headless [FOLDER]</c>. FOLDER opens in the
/// window in place of the folder open as Wayfarer last quit; <c>--file</c> (the next window Open in New Window starts)
/// opens that file in the folder's window at <c>--caret</c>'s place, counted from 1, and names the folder from the
/// file's own where no folder is given; <c>--worktree</c> names by its branch or folder a worktree of the repository
/// Wayfarer is started in, opened as Open Worktree… opens one, with FILE read from its top
/// (<see cref="WorktreeLaunch"/>); <c>--new-window</c> opens a window with nothing open;
/// <c>--no-mcp</c> disables the agent socket for that window. <c>--mcp-attach</c> and <c>--mcp</c> serve Model Context
/// Protocol over standard input and output, take no other flag, and require any given FOLDER to exist. An empty argument
/// names nothing, as Passenger reads it; anything else that begins with <c>-</c> is a flag. Unknown flags (including
/// Velopack hooks outside an install), duplicate flags, unreadable PIDs or paths, or a second folder are fatal. Velopack's
/// hooks on an install are handled before this runs (<see cref="IsInstallerHook"/>).</summary>
public sealed record LaunchArguments(string? Folder, bool NewWindow)
{
    public const string NewWindowFlag = "--new-window";

    public const string McpAttachFlag = "--mcp-attach";

    public const string McpFlag = "--mcp";

    public const string NoMcpFlag = "--no-mcp";

    public const string HeadlessFlag = "--headless";

    /// <summary><c>--file FILE</c>: the file the new window opens, as Open in New Window and a new window started for an
    /// opened folder name it, each path its own argument.</summary>
    public const string FileFlag = "--file";

    /// <summary><c>--caret LINE[:COLUMN]</c>: where in <see cref="File"/> the new window puts its caret, counted from 1.</summary>
    public const string CaretFlag = "--caret";

    /// <summary><c>--worktree NAME</c>: the worktree of the repository Wayfarer is started in on the branch, or in the folder,
    /// named so.</summary>
    public const string WorktreeFlag = "--worktree";

    private const string Usage = $"WayfarerWanderer.App [FOLDER | {WorktreeFlag} NAME] [{FileFlag} FILE [{CaretFlag} LINE[:COLUMN]]] [{NewWindowFlag}] [{NoMcpFlag}] | {McpAttachFlag} [PID] [FOLDER] | {McpFlag} [FOLDER] | {HeadlessFlag} [FOLDER]";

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

    /// <summary>The file <c>--file</c> names, made whole, or null; it stands on disk where it is given.</summary>
    public string? File { get; init; }

    /// <summary>Where <c>--caret</c> puts the caret in <see cref="File"/>, counted from 0 here; null for none, and never
    /// without a file.</summary>
    public TextPosition? Caret { get; init; }

    /// <summary>The worktree <c>--worktree</c> names, whose <see cref="WorktreeLaunch.Found.Opens"/> is <see cref="Folder"/>;
    /// null for a launch naming none.</summary>
    public WorktreeLaunch.Found? Worktree { get; init; }

    /// <summary>Whether the command line is an installer's hook, as Velopack reads one: a hook's name first, in any case,
    /// then the version. An install hands it to Velopack before anything else reads it, and Velopack ends the process.</summary>
    public static bool IsInstallerHook(IReadOnlyList<string> arguments) => arguments.Count >= 2 && InstallerHooks.Contains(arguments[0]);

    /// <summary>Whether the command line asks for an agent's MCP server (<c>--mcp-attach</c> or <c>--mcp</c>), which nothing
    /// else that starts before it (git's askpass and gpg) may take for its own: neither is ever given these flags.</summary>
    public static bool AsksForAttach(IReadOnlyList<string> arguments) =>
        arguments.Contains(McpAttachFlag, StringComparer.Ordinal) || arguments.Contains(McpFlag, StringComparer.Ordinal);

    /// <summary>Whether this start reads the person's login shell's environment
    /// (<see cref="Passenger.Core.ShellEnvironment"/>): a window, an agent's own <c>--mcp</c> and a <c>--headless</c> window,
    /// which all look for a JDK and start programs. Not an agent's <c>--mcp-attach</c> relay, which answers at once, nor a
    /// start a test made (<paramref name="madeByTest"/>: <c>WAYFARER_START=headless</c>, which every test that starts the app
    /// for its work sets), which never runs the developer's shell files.</summary>
    public bool LoadsShellEnvironment(bool madeByTest) => !McpAttach && !madeByTest;

    public static LaunchArguments Parse(IReadOnlyList<string> arguments)
    {
        string? folder = null;
        bool newWindow = false;
        bool attach = false;
        bool mcp = false;
        bool headless = false;
        int? attachTo = null;
        bool listen = true;
        string? file = null;
        string? caretText = null;
        string? worktreeName = null;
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
                    case FileFlag:
                        file = Value(arguments, ref i, argument);
                        break;
                    case CaretFlag:
                        caretText = Value(arguments, ref i, argument);
                        break;
                    case WorktreeFlag:
                        worktreeName = Value(arguments, ref i, argument);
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
        WorktreeLaunch.Found? worktree = null;
        if (worktreeName is not null)
        {
            // The repository is the one Wayfarer is started in, so a folder would name a second place to open.
            if (folder is not null)
            {
                throw new FormatException($"{WorktreeFlag} opens a worktree of the repository Wayfarer is started in, and takes no folder, not '{folder}'");
            }
            if (newWindow)
            {
                throw new FormatException($"{NewWindowFlag} opens nothing, so it takes no {WorktreeFlag}");
            }
            worktree = WorktreeLaunch.Find(worktreeName, Environment.CurrentDirectory, StateStore.DefaultRoot);
        }
        string? whole = worktree is not null ? worktree.Opens : folder is null ? null : Whole(folder);
        if ((attach || mcp) && whole is not null)
        {
            string flag = attach ? McpAttachFlag : McpFlag;
            // The folder must exist on disk: never a file, a path not there, or a file spelled as a folder (file/).
            if (!Directory.Exists(whole))
            {
                throw new FormatException(global::System.IO.File.Exists(whole)
                    ? $"{flag} takes a folder, and '{folder}' is a file"
                    : $"{flag} takes a folder, and '{folder}' is no folder");
            }
            whole = PathNames.Canonical(whole);
        }
        if (whole is not null && newWindow)
        {
            throw new FormatException($"{NewWindowFlag} opens nothing, so it takes no folder ('{whole}')");
        }
        string? wholeFile = null;
        TextPosition? caret = null;
        if (file is not null)
        {
            if (newWindow)
            {
                throw new FormatException($"{NewWindowFlag} opens nothing, so it takes no file ('{file}')");
            }
            // A worktree's files are read from its top, whatever lies below it that the window opens.
            wholeFile = Whole(file, worktree?.Folder);
            if (!global::System.IO.File.Exists(wholeFile))
            {
                throw new FormatException(Directory.Exists(wholeFile)
                    ? $"{FileFlag} takes a file, and '{file}' is a folder"
                    : $"{FileFlag} takes a file, and '{file}' is no file");
            }
            wholeFile = PathNames.Canonical(wholeFile);
            // With no folder named, the file's own folder is the one opened.
            whole ??= Path.GetDirectoryName(wholeFile);
        }
        if (caretText is not null)
        {
            if (wholeFile is null)
            {
                throw new FormatException($"{CaretFlag} puts the caret in a file, so it needs {FileFlag}: {Usage}");
            }
            caret = ParseCaret(caretText);
        }
        return new LaunchArguments(whole, newWindow) { McpAttach = attach, Mcp = mcp, AttachTo = attachTo, ListenForAgents = listen, Headless = headless, File = wholeFile, Caret = caret, Worktree = worktree };
    }

    /// <summary>The value a flag takes, the argument after it; a flag with none, or an empty one, is fatal.</summary>
    private static string Value(IReadOnlyList<string> arguments, ref int i, string flag)
    {
        if (i + 1 >= arguments.Count || arguments[i + 1].Length == 0)
        {
            throw new FormatException($"{flag} takes a value, and none was given: {Usage}");
        }
        return arguments[++i];
    }

    /// <summary>A caret's line and column ("12:5", or "12" for its line's start), counted from 1 as the command line
    /// writes them; unreadable or out of range is fatal.</summary>
    private static TextPosition ParseCaret(string text)
    {
        string[] parts = text.Split(':');
        int column = 1;
        if (parts.Length > 2 || !Counted(parts[0], out int line) || (parts.Length == 2 && !Counted(parts[1], out column)))
        {
            throw new FormatException($"{CaretFlag} takes a line and column counted from 1 (\"12:5\"), not '{text}'");
        }
        return new TextPosition(line - 1, column - 1);

        static bool Counted(string part, out int value) =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1;
    }

    /// <summary>The path made whole from the folder Wayfarer was started in, or from <paramref name="from"/>; one the system cannot read as a path (a NUL in
    /// it, a name Windows refuses) is fatal as the rest of the command line is.</summary>
    private static string Whole(string path, string? from = null)
    {
        try
        {
            return from is null ? Path.GetFullPath(path) : Path.GetFullPath(path, from);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FormatException($"'{path}' is no path Wayfarer can read: {error.Message}");
        }
    }
}
