// From Passenger 914d39e52 src/Passenger.App/Mcp/AgentSetup.cs, MIT (notices/Passenger/LICENSE): server named wayfarer
// (McpNames.Server), executable resolved through InstalledApp so AppImage, Velopack, macOS bundle and portable paths
// outlive updates, Codex tool_timeout_sec kept at Wayfarer's 600, and TOML basic strings escaped with scalar Unicode
// values; v0.5.2's GitHub Copilot, Antigravity, Grok Build, Pi, T3 Code and ChatGPT desktop setups added.
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App.Shell.Terminal;

namespace WayfarerWanderer.App.Mcp;

/// <summary>How an agent is given this copy of Wayfarer as its MCP server, as Settings › MCP Server shows it: each
/// agent's command or configuration (Claude Code, .mcp.json, Codex, Claude Desktop, OpenCode 1 and 2), naming this
/// executable by its update-safe path (<see cref="InstalledApp.Program"/>) with --mcp-attach, and Claude Desktop's with
/// the folder to work in after it, since it starts its servers in no folder. The commands run in a terminal are written
/// for the shell they are run in (<see cref="Shell"/>).</summary>
public sealed record AgentSetup(string Executable, string? Folder, ShellKind Shell)
{
    /// <summary>What Claude Desktop's configuration names when no folder is open: the person's to fill in.</summary>
    public const string FolderPlaceholder = "FOLDER";

    /// <summary>Codex's per-tool timeout in seconds: past two 2-minute consent questions and the operation itself, where
    /// Codex's 60-second default would time out before the person answers.</summary>
    public const int CodexTimeout = 600;

    private static readonly JsonSerializerOptions Strings = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The running copy's setup, with the window's folder, its commands written for the Terminal's shell
    /// (<see cref="ShellOf"/>).</summary>
    public static AgentSetup Here(string? folder, string? terminalShell) =>
        new(InstalledApp.Program ?? Product.Program, folder, ShellOf(terminalShell));

    /// <summary>The kind of the Terminal's shell: the program the command line Settings give it (<paramref
    /// name="terminalShell"/>) starts, else the system's.</summary>
    public static ShellKind ShellOf(string? terminalShell) =>
        ShellKinds.Of(CommandLine.Split(terminalShell) is [{ Length: > 0 } program, ..] ? program : TerminalSession.DefaultShell().App);

    /// <summary>Where Settings' notes say to run the commands: the shell they are written for, by its name, or null for a
    /// terminal of sh or a shell that quotes as it does.</summary>
    public string? RunIn => Shell switch
    {
        ShellKind.PowerShell => "PowerShell",
        ShellKind.Cmd => "cmd",
        ShellKind.Fish => "fish",
        ShellKind.Nushell => "Nushell",
        _ => null,
    };

    /// <summary>Claude Code's command, run in a terminal's <see cref="Shell"/>.</summary>
    public string ClaudeCode => $"claude mcp add {McpNames.Server} -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach";

    /// <summary>A local .mcp.json entry for Claude Code on this machine (uses this machine's executable path).</summary>
    public string McpJson => Json(["--mcp-attach"]);

    /// <summary>Codex's command, run in a terminal's <see cref="Shell"/>.</summary>
    public string Codex => $"codex mcp add {McpNames.Server} -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach";

    /// <summary>Codex's ~/.codex/config.toml entry, which the Codex app shares, with <see cref="CodexTimeout"/> so
    /// Codex's 60-second default does not time out while the person answers a question.</summary>
    public string CodexToml => $"[mcp_servers.{McpNames.Server}]\ncommand = {TomlQuoted(Executable)}\nargs = [\"--mcp-attach\"]\ntool_timeout_sec = {CodexTimeout}";

    /// <summary>The command the ChatGPT desktop app's Add server takes for an STDIO server: this executable as it stands,
    /// --mcp-attach given there as its argument.</summary>
    public string ChatGptDesktop => Executable;

    /// <summary>GitHub Copilot's time limit for a call, in milliseconds, which a call telling its progress may run ten
    /// times: 10 minutes, and 100 for a long build or test run, its own 30 s cutting off a build.</summary>
    public const int CopilotTimeout = 600_000;

    /// <summary>GitHub Copilot's ~/.copilot/mcp-config.json entry, which its CLI and VS Code's Copilot both read, every
    /// tool offered.</summary>
    public string Copilot => Json(["--mcp-attach"], "stdio", "\"tools\": [\"*\"]", string.Create(CultureInfo.InvariantCulture, $"\"timeout\": {CopilotTimeout}"));

    /// <summary>The Copilot CLI's command, run in a terminal's <see cref="Shell"/>, writing that same entry.</summary>
    public string CopilotCli => string.Create(CultureInfo.InvariantCulture,
        $"copilot mcp add --timeout {CopilotTimeout} {McpNames.Server} -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach");

    /// <summary>How long Antigravity lets a call run, and a server connect, in seconds: its own call limit is 3 minutes.</summary>
    public const int AntigravityTimeout = 1800;

    /// <summary>Antigravity's ~/.gemini/config/mcp_config.json entry, which its app, IDE and CLI read.</summary>
    public string Antigravity => Json(["--mcp-attach"], null, string.Create(CultureInfo.InvariantCulture, $"\"timeoutSeconds\": {AntigravityTimeout}"));

    /// <summary>What Grok Build's project file names the project's folder by: the folder holding .cursor/mcp.json.</summary>
    public const string WorkspaceFolder = "${workspaceFolder}";

    /// <summary>Grok Build's project .cursor/mcp.json entry, the folder to work in its project's, which its app reads.</summary>
    public string GrokBuild => Json(["--mcp-attach", WorkspaceFolder], "stdio");

    /// <summary>Grok Build's terminal command, run in a terminal's <see cref="Shell"/>.</summary>
    public string GrokBuildTerminal => $"grok mcp add {McpNames.Server} -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach";

    /// <summary>Pi's command, run in a terminal's <see cref="Shell"/>: its tools declared to the model, so Pi calls them
    /// itself rather than from codemode's scripts, each call running on while Wayfarer reports its progress.</summary>
    public string Pi => $"pi mcp add {McpNames.Server} --exposure direct -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach";

    /// <summary>T3 Code's settings.json entry, which it gives every agent it runs but Pi.</summary>
    public string T3Code => Json(["--mcp-attach"]);

    /// <summary>Claude Desktop's claude_desktop_config.json entry, with the folder to work in.</summary>
    public string ClaudeDesktop => Json(["--mcp-attach", Folder ?? FolderPlaceholder]);

    /// <summary>OpenCode 1's timeout for a call it hears nothing of: past the person's two questions (2 minutes each at
    /// most), and progress every 10 s starts it over, so a long build never reaches it.</summary>
    public const int OpenCodeTimeout = 600_000;

    /// <summary>How long OpenCode 2 lets a call take in all, which progress does not start over: past a long build or test
    /// run, yet a call that never came back would fail in half an hour rather than its 12 hours.</summary>
    public const int OpenCode2Timeout = 1_800_000;

    /// <summary>OpenCode 1's opencode.json entry: a local server, its command one list, its one timeout every request's.</summary>
    public string OpenCode =>
        $"{{\n  \"mcp\": {{\n    \"{McpNames.Server}\": {{\n" +
        "      \"type\": \"local\",\n" +
        $"      \"command\": [{Quoted(Executable)}, \"--mcp-attach\"],\n" +
        "      \"enabled\": true,\n" +
        $"      \"timeout\": {OpenCodeTimeout}\n" +
        "    }\n  }\n}";

    /// <summary>OpenCode 2's: under mcp.servers, Code Mode off, so the agent calls Wayfarer's tools itself (Code Mode's
    /// permission prompts can leave a call waiting), and a tool call's execution timeout.</summary>
    public string OpenCode2 =>
        $"{{\n  \"mcp\": {{\n    \"servers\": {{\n      \"{McpNames.Server}\": {{\n" +
        "        \"type\": \"local\",\n" +
        $"        \"command\": [{Quoted(Executable)}, \"--mcp-attach\"],\n" +
        "        \"codemode\": false,\n" +
        $"        \"timeout\": {{ \"execution\": {OpenCode2Timeout} }}\n" +
        "      }\n    }\n  }\n}";

    /// <summary>An mcpServers entry, as most agents read one: its transport's type where the agent asks for it, the
    /// command and its arguments, then the agent's own members (each written as JSON).</summary>
    private string Json(IReadOnlyList<string> arguments, string? type = null, params string[] more) =>
        $"{{\n  \"mcpServers\": {{\n    \"{McpNames.Server}\": {{\n" +
        (type is null ? string.Empty : $"      \"type\": {Quoted(type)},\n") +
        $"      \"command\": {Quoted(Executable)},\n" +
        $"      \"args\": [{string.Join(", ", arguments.Select(Quoted))}]" +
        string.Concat(more.Select(member => $",\n      {member}")) +
        "\n    }\n  }\n}";

    /// <summary>A string as JSON writes one: in double quotes, a backslash or quote escaped.</summary>
    private static string Quoted(string text) => JsonSerializer.Serialize(text, Strings);

    /// <summary>A string as a TOML basic string writes one: quotes, backslashes and control characters escaped, and
    /// supplementary Unicode characters kept as scalar values (never JSON's UTF-16 surrogate pairs, which TOML rejects).</summary>
    private static string TomlQuoted(string text)
    {
        StringBuilder quoted = new(text.Length + 2);
        quoted.Append('"');
        foreach (Rune rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '"': quoted.Append("\\\""); break;
                case '\\': quoted.Append("\\\\"); break;
                case '\b': quoted.Append("\\b"); break;
                case '\t': quoted.Append("\\t"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\f': quoted.Append("\\f"); break;
                case '\r': quoted.Append("\\r"); break;
                case < 0x20 or 0x7F:
                    quoted.Append(CultureInfo.InvariantCulture, $"\\u{rune.Value:X4}");
                    break;
                default:
                    quoted.Append(rune);
                    break;
            }
        }
        quoted.Append('"');
        return quoted.ToString();
    }
}
