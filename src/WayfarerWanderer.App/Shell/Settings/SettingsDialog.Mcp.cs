// From Passenger ad005598 src/Passenger.App/Settings/SettingsDialog.Mcp.cs, MIT (notices/Passenger/LICENSE): page titled
// MCP Server; standalone --mcp note left for Phase 5; local .mcp.json note and Codex tool_timeout_sec added.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>The MCP Server page: Enable MCP server, the folders agents join unasked (each Always for this folder the
/// window's question kept, each taken back by its row's ×, <see cref="ListTable"/>), and how to set up each agent with this
/// copy of Wayfarer, its update-safe path in every command and configuration, each with a Copy button.</summary>
public sealed partial class SettingsDialog
{
    public const string McpServerPage = "MCP Server";

    /// <summary>The words every MCP Server row is found by.</summary>
    internal const string McpWords = "mcp server model context protocol agents ai claude codex opencode attach socket";

    /// <summary>What the always-allowed folders table says while it holds none.</summary>
    public const string NoAgentFolders = "None: a window asks before it lets an agent in";

    /// <summary>The agents' setups the page shows, by their headings, in its order.</summary>
    public IReadOnlyList<(string Heading, string Text)> AgentSetups { get; private set; } = [];

    /// <summary>The folders agents join unasked, as the page's table shows them, each with its ×.</summary>
    public ListTable AgentFolders { get; } = new("Folder", "Remove", NoAgentFolders);

    /// <summary>Each setup's Copy button, by its heading.</summary>
    public IReadOnlyDictionary<string, CopyButton> CopyButtons => copyButtons;

    private readonly Dictionary<string, CopyButton> copyButtons = new(StringComparer.Ordinal);

    /// <summary>The setups' Copy buttons together, only the last to copy saying Copied.</summary>
    private readonly List<CopyButton> setupCopies = [];

    private void AddMcpServer(AgentSetup setup)
    {
        Add(Declared.McpServer);

        AgentFolders.Set([], Working.AgentFolders);
        AgentFolders.Changed += (_, _) => Change(s => s with { AgentFolders = [.. AgentFolders.Names] });
        AutomationProperties.SetName(AgentFolders, "Folders agents join unasked");
        Add(McpServerPage, "Folders agents join unasked", new StackPanel { MaxWidth = OptionRow.EditorWidth, Children = { AgentFolders } },
            $"{McpWords} always for this folder allowed trusted remove take back let in",
            "Always for this folder, in the question a window asks an agent, puts its folder here: agents then join that folder's window without the question. "
            + "Remove takes it back once you choose OK or Apply, and an agent on its window is asked again at its next call.");

        Control intro = Column(new StackPanel
        {
            Spacing = Gaps.Tight,
            Margin = new Thickness(0, Gaps.Wide, 0, 0),
            Children =
            {
                new TextBlock { Classes = { StyleClasses.PaneTitle }, Text = "Set up an agent" },
                Muted($"Each runs this copy of {Product.Name}, by its own path, with --mcp-attach. An agent has {Product.Name}'s tools from its start; "
                    + $"its first call joins the window open on the folder it works in, or starts {Product.Name} on that folder, in a window you see. "
                    + "That window asks you before it lets the agent in, before a tool changes files or runs code, and before it opens another folder here, "
                    + "and a call waits 2 minutes at most for each answer, telling the agent so. "
                    + $"For an agent's own headless IDE with no window and no prompts, run {Product.Name} with --mcp [FOLDER] instead."),
            },
        });
        string setupWords = $"{McpServerPage} {McpWords} setup set up install configure command config json toml claude code desktop codex opencode copy path";
        options.Add(new Option(McpServerPage, "Set up an agent", intro, setupWords));
        List<(string, string)> setups = [];
        void Setup(string title, string text, string note, string words)
        {
            setups.Add((title, text));
            Control block = SetupBlock(title, text, note);
            options.Add(new Option(McpServerPage, title, block, $"{setupWords} {title} {words}"));
        }
        string runIn = setup.RunIn ?? "a terminal";
        Setup("Claude Code", setup.ClaudeCode,
            $"Run it in {runIn} in your project's folder (with --scope user after add, for every project).",
            "terminal cli");
        Setup("A local .mcp.json", setup.McpJson,
            "In .mcp.json at a project's root for Claude Code on this machine. This snippet names your local install path: keep it untracked, "
            + "or replace command with a per-machine environment variable such as ${WAYFARER_EXECUTABLE} before sharing in Git.",
            "repository project local shared env");
        Setup("Codex", setup.Codex,
            $"Run it in {runIn}, then add tool_timeout_sec = {AgentSetup.CodexTimeout} under [mcp_servers.{McpNames.Server}] in ~/.codex/config.toml "
            + "so Codex's 60-second default does not time out while you answer a question or a call runs. The Codex app shares the CLI's settings.",
            "terminal cli openai timeout");
        Setup("Codex's config.toml", setup.CodexToml,
            $"Or in ~/.codex/config.toml. tool_timeout_sec gives a call {AgentSetup.CodexTimeout / 60} minutes, past Codex's 60-second default so questions and slower calls do not time out.",
            "toml file openai timeout");
        Setup("Claude Desktop", setup.ClaudeDesktop,
            setup.Folder is null
                ? $"In Claude's Settings, Developer, Edit Config, then restart Claude. It starts its servers in no folder of yours, so put the folder to work in where {AgentSetup.FolderPlaceholder} is."
                : "In Claude's Settings, Developer, Edit Config, then restart Claude. It starts its servers in no folder of yours, so the folder to work in follows --mcp-attach: this window's.",
            "desktop app config claude_desktop_config.json folder");
        Setup("OpenCode", setup.OpenCode,
            $"OpenCode 1, in opencode.json at your project's root, or ~/.config/opencode/opencode.json for every project. The timeout gives a call 10 minutes, and {Product.Name} tells OpenCode its progress meanwhile.",
            "opencode.json sst anomaly");
        Setup("OpenCode 2", setup.OpenCode2,
            $"OpenCode 2 lists servers under mcp.servers, in opencode.jsonc or opencode.json. With Code Mode off it calls {Product.Name}'s tools itself, as Code Mode's permission prompts can leave a call waiting, "
            + "and a call that never came back would end after 30 minutes rather than 12 hours: OpenCode 2 counts a call's whole time, its progress or not, so a long build or test run needs the room.",
            "opencode.jsonc codemode code mode execution timeout");
        AgentSetups = setups;
    }

    /// <summary>One agent's setup: its heading with Copy at the right, what to do with it, and the text to copy as code.</summary>
    private Control SetupBlock(string title, string text, string note)
    {
        CopyButton copy = new("Copy", setupCopies) { Text = text };
        copyButtons[title] = copy;
        DockPanel head = new();
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        head.Children.Add(new TextBlock { Classes = { StyleClasses.PaneTitle }, Text = title, VerticalAlignment = VerticalAlignment.Center });
        return Column(new StackPanel
        {
            Spacing = Gaps.Small,
            Margin = new Thickness(0, Gaps.Normal, 0, 0),
            Children = { head, Muted(note), AgentToolDialog.CodeBlock(text) },
        });
    }

    /// <summary>The setup's one column, as wide as an option's row: every block as wide as the others, Copy buttons in a
    /// line, narrowing with the dialog.</summary>
    private static Grid Column(Control block)
    {
        Grid column = new() { ColumnDefinitions = { new ColumnDefinition(GridLength.Star) { MaxWidth = OptionRow.LabelWidth + OptionRow.EditorWidth } } };
        column.Children.Add(block);
        return column;
    }

    private static TextBlock Muted(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
}
