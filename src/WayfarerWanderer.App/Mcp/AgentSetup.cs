// From Passenger 91ab762a src/Passenger.App/Mcp/AgentSetup.cs, MIT (notices/Passenger/LICENSE): server named wayfarer
// (McpNames.Server) and executable resolved through InstalledApp so AppImage, Velopack, macOS bundle and portable paths
// outlive updates.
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

    /// <summary>A repository's .mcp.json, which Claude Code reads for everyone working there.</summary>
    public string McpJson => Json(["--mcp-attach"]);

    /// <summary>Codex's command, run in a terminal's <see cref="Shell"/>.</summary>
    public string Codex => $"codex mcp add {McpNames.Server} -- {ShellWords.Quoted(Executable, Shell)} --mcp-attach";

    /// <summary>Codex's ~/.codex/config.toml entry, which the Codex app shares.</summary>
    public string CodexToml => $"[mcp_servers.{McpNames.Server}]\ncommand = {Quoted(Executable)}\nargs = [\"--mcp-attach\"]";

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

    private string Json(IReadOnlyList<string> arguments) =>
        $"{{\n  \"mcpServers\": {{\n    \"{McpNames.Server}\": {{\n" +
        $"      \"command\": {Quoted(Executable)},\n" +
        $"      \"args\": [{string.Join(", ", arguments.Select(Quoted))}]\n" +
        "    }\n  }\n}";

    /// <summary>A string as JSON and TOML both write one: in double quotes, a backslash or quote escaped.</summary>
    private static string Quoted(string text) => JsonSerializer.Serialize(text, Strings);
}
