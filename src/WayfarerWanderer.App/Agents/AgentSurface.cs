// From Passenger 914d39e52 src/Passenger.App/Agents/AgentSurface.cs, MIT (notices/Passenger/LICENSE): names as English
// strings, the server named wayfarer (McpNames.Server).
using System.Globalization;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.App.Agents;

/// <summary>How a configuration file holds a server's entry.</summary>
public enum EntryShape
{
    /// <summary>JSON: <c>mcpServers.NAME</c>, its <c>command</c> a string and its <c>args</c> a list.</summary>
    McpServers,

    /// <summary>Claude Code's own JSON: the person's servers as <see cref="McpServers"/>, and those they added for one
    /// folder alone under <c>projects.FOLDER.mcpServers</c>.</summary>
    ClaudeJson,

    /// <summary>OpenCode's JSON, which may hold comments: <c>mcp.servers.NAME</c> as version 2 writes it or
    /// <c>mcp.NAME</c> as version 1 does, its <c>command</c> one list.</summary>
    OpenCode,

    /// <summary>TOML: the table <c>[mcp_servers.NAME]</c>, its <c>command</c> a string and its <c>args</c> a list.</summary>
    Toml,
}

/// <summary>A configuration file an agent reads for every folder: its shape, where it lies on a machine, and the setup
/// Settings › Agents gives for it, which Wayfarer's entry is written from (none where Wayfarer only reads the file),
/// with the setup for a file already written in the shape the agent's later version reads.</summary>
public sealed record AgentFile(EntryShape Shape, Func<AgentMachine, string> Path, Func<AgentSetup, string>? Entry = null, Func<AgentSetup, string>? Later = null);

/// <summary>A configuration file an agent reads in a project's folder, by its path below the folder.</summary>
public sealed record AgentProjectFile(EntryShape Shape, string Path, Func<AgentSetup, string>? Entry = null, Func<AgentSetup, string>? Later = null);

/// <summary>An agent Wayfarer can be connected to, as its maker documents it (<see cref="All"/> is the table, one entry
/// for each configuration, the surfaces the maker says share it together): the command its CLI runs by, the folders that
/// say one of its surfaces is installed, the files it reads for every folder and in a project's, the first of each with
/// an entry the one Wayfarer's goes in, and its own commands that add and remove a server, which write its file for it.</summary>
public sealed record AgentSurface(string Id, string Name, string Source)
{
    /// <summary>The name every agent knows Wayfarer's server by.</summary>
    public const string Server = McpNames.Server;

    /// <summary>The command of its CLI, looked for on the PATH; null for one with no CLI.</summary>
    public string? Command { get; init; }

    /// <summary>The folders its maker's own installer puts the command in, as its documentation says, looked in once the PATH
    /// has none: a PATH the installer could not add to, or one read before it did, hides a command that is there.</summary>
    public Func<AgentMachine, IReadOnlyList<string>> InstalledIn { get; init; } = _ => [];

    /// <summary>The folders a surface of it keeps on a machine, any of which says it is installed.</summary>
    public Func<AgentMachine, IReadOnlyList<string>> Folders { get; init; } = _ => [];

    /// <summary>The files it reads for every folder.</summary>
    public IReadOnlyList<AgentFile> Everywhere { get; init; } = [];

    /// <summary>The files it reads in a project's folder.</summary>
    public IReadOnlyList<AgentProjectFile> Project { get; init; } = [];

    /// <summary>Its command's arguments that add Wayfarer for every folder, where its own command writes the entry
    /// Settings › Agents gives; null where the file is changed in place.</summary>
    public Func<AgentSetup, IReadOnlyList<string>>? Adds { get; init; }

    /// <summary>Its command's arguments that take Wayfarer out again.</summary>
    public IReadOnlyList<string>? Removes { get; init; }

    /// <summary>Whether its entry names the folder to work in, so it serves one folder at a time.</summary>
    public bool NamesFolder { get; init; }

    /// <summary>Its command's arguments that have it say its version, where which entry its files take
    /// (<see cref="AgentFile.Later"/>) is told by nothing on disk; null where nothing depends on its version.</summary>
    public IReadOnlyList<string>? SaysVersion { get; init; }

    /// <summary>The first major version of it that reads a file's <see cref="AgentFile.Later"/> entry.</summary>
    public int LaterFrom { get; init; }

    private static readonly IReadOnlyList<string> Remove = ["mcp", "remove", Server];

    private static IReadOnlyList<string> Serving(AgentSetup setup) => ["--", setup.Executable, "--mcp-attach"];

    /// <summary>Every agent Settings › Agents sets up, in its order.</summary>
    public static IReadOnlyList<AgentSurface> All { get; } =
    [
        new("claude-code", "Claude Code", "https://code.claude.com/docs/en/mcp")
        {
            Command = "claude",
            InstalledIn = m => [m.InHome(".local", "bin")],
            Folders = m => [m.Under("CLAUDE_CONFIG_DIR", [".claude"])],
            Everywhere = [new(EntryShape.ClaudeJson, m => m.Under("CLAUDE_CONFIG_DIR", [], ".claude.json"))],
            Project = [new(EntryShape.McpServers, ".mcp.json", s => s.McpJson)],
            Adds = s => ["mcp", "add", "--scope", "user", Server, .. Serving(s)],
            Removes = Remove,
        },
        new("claude-desktop", "Claude Desktop", "https://modelcontextprotocol.io/docs/develop/connect-local-servers")
        {
            Folders = m => [m.InApplicationSettings("Claude")],
            Everywhere = [new(EntryShape.McpServers, m => m.InApplicationSettings("Claude", "claude_desktop_config.json"), s => s.ClaudeDesktop)],
            NamesFolder = true,
        },
        new("codex", "Codex", "https://learn.chatgpt.com/docs/extend/mcp")
        {
            Command = "codex",
            Folders = m => [m.Under("CODEX_HOME", [".codex"])],
            Everywhere = [new(EntryShape.Toml, m => m.Under("CODEX_HOME", [".codex"], "config.toml"), s => s.CodexToml)],
            Project = [new(EntryShape.Toml, ".codex/config.toml", s => s.CodexToml)],
        },
        new("copilot", "GitHub Copilot", "https://code.visualstudio.com/docs/agents/reference/mcp-configuration")
        {
            Command = "copilot",
            Folders = m => [m.Under("COPILOT_HOME", [".copilot"])],
            Everywhere = [new(EntryShape.McpServers, m => m.Under("COPILOT_HOME", [".copilot"], "mcp-config.json"), s => s.Copilot)],
            Project = [new(EntryShape.McpServers, ".mcp.json", s => s.McpJson), new(EntryShape.McpServers, ".github/mcp.json")],
            Adds = s => ["mcp", "add", "--timeout", AgentSetup.CopilotTimeout.ToString(CultureInfo.InvariantCulture), Server, .. Serving(s)],
            Removes = Remove,
        },
        new("antigravity", "Antigravity", "https://antigravity.google/docs/mcp")
        {
            Command = "agy",
            InstalledIn = m => [m.System == AgentSystem.Windows ? m.Under("LOCALAPPDATA", ["AppData", "Local"], "agy", "bin") : m.InHome(".local", "bin")],
            Folders = m => [m.InHome(".gemini", "antigravity"), m.InHome(".gemini", "antigravity-cli"), m.InHome(".gemini", "antigravity-ide")],
            Everywhere = [new(EntryShape.McpServers, m => m.InHome(".gemini", "config", "mcp_config.json"), s => s.Antigravity)],
            Project = [new(EntryShape.McpServers, ".agents/mcp_config.json", s => s.Antigravity)],
        },
        new("grok-build", "Grok Build", "https://docs.grok.com/build/agents-window/mcp")
        {
            Folders = m => [m.InHome(".cursor")],
            Everywhere = [new(EntryShape.McpServers, m => m.InHome(".cursor", "mcp.json"))],
            Project = [new(EntryShape.McpServers, ".cursor/mcp.json", s => s.GrokBuild)],
        },
        new("grok-build-terminal", GrokBuildTerminal, "https://docs.grok.com/build/features/mcp-servers")
        {
            Command = "grok",
            Folders = m => [m.Under("GROK_HOME", [".grok"])],
            Everywhere = [new(EntryShape.Toml, m => m.Under("GROK_HOME", [".grok"], "config.toml")), new(EntryShape.McpServers, m => m.InHome(".cursor", "mcp.json"))],
            Project = [new(EntryShape.Toml, ".grok/config.toml"), new(EntryShape.McpServers, ".cursor/mcp.json"), new(EntryShape.McpServers, ".mcp.json")],
            Adds = s => ["mcp", "add", Server, .. Serving(s)],
            Removes = Remove,
        },
        new("opencode", "OpenCode", "https://opencode.ai/docs/config")
        {
            Command = "opencode",
            InstalledIn = m => [m.InHome(".opencode", "bin")],
            SaysVersion = ["--version"],
            LaterFrom = 2,
            Folders = m => [m.InHome(".config", "opencode")],
            Everywhere =
            [
                new(EntryShape.OpenCode, m => m.InHome(".config", "opencode", "opencode.json"), s => s.OpenCode, s => s.OpenCode2),
                new(EntryShape.OpenCode, m => m.InHome(".config", "opencode", "opencode.jsonc"), s => s.OpenCode, s => s.OpenCode2),
            ],
            Project =
            [
                new(EntryShape.OpenCode, "opencode.json", s => s.OpenCode, s => s.OpenCode2), new(EntryShape.OpenCode, "opencode.jsonc", s => s.OpenCode, s => s.OpenCode2),
                new(EntryShape.OpenCode, ".opencode/opencode.json"), new(EntryShape.OpenCode, ".opencode/opencode.jsonc"),
            ],
        },
        new("pi", "Pi", "https://docs.pi.dev/latest/mcp")
        {
            Command = "pi",
            Folders = m => [m.Under("PI_CODING_AGENT_DIR", [".pi", "agent"])],
            Everywhere = [new(EntryShape.McpServers, m => m.Under("PI_CODING_AGENT_DIR", [".pi", "agent"], "mcp.json"))],
            Project = [new(EntryShape.McpServers, ".pi/mcp.json")],
            Adds = s => ["mcp", "add", Server, "--exposure", "direct", .. Serving(s)],
            Removes = Remove,
        },
        new("t3-code", "T3 Code", "https://github.com/pingdotgg/t3code/blob/main/docs/user/tools.md")
        {
            Folders = m => [m.InHome(".t3", "userdata")],
            Everywhere = [new(EntryShape.McpServers, m => m.InHome(".t3", "userdata", "settings.json"), s => s.T3Code)],
        },
    ];

    /// <summary>Grok Build's terminal agent, by the name Settings › Agents gives it.</summary>
    public const string GrokBuildTerminal = "Grok Build in a terminal";
}
