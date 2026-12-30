// From Passenger 914d39e52 src/Passenger.App/Settings/SettingsDialog.Mcp.cs, MIT (notices/Passenger/LICENSE): page titled
// Agents; the agents on this computer with Connect and Disconnect (each showing the exact diff or command first); local
// project-file note, Codex tool_timeout_sec, and standalone --mcp note kept; English words in place of SettingsWords.
// Commits 8259e5ec1 and 3c62e77db ported: the tools allowed always, listed for every folder.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Agents;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>The Agents page: the agents on this computer, each with whether it is connected and its Connect and Disconnect
/// (<see cref="AgentConnector"/>), which show what they change (the command, or the exact diff of the file) and ask first;
/// Offer to connect installed agents; Enable MCP Server and the folders agents join unasked (each Always for this folder the
/// window's question kept, each taken back by its row's ×, <see cref="ListTable"/>), and the tools allowed always likewise; and how to set up each agent by hand
/// with this copy of Wayfarer, its update-safe path in every command and configuration, each with a Copy button.</summary>
public sealed partial class SettingsDialog
{
    public const string AgentsPage = "Agents";

    /// <summary>The page agents are set up on, by the name it had before it was Agents.</summary>
    public const string McpServerPage = AgentsPage;

    /// <summary>The words every Agents row is found by.</summary>
    internal const string McpWords = "mcp server model context protocol agents ai claude codex copilot antigravity grok opencode pi t3 attach socket connect";

    /// <summary>What the always-allowed folders table says while it holds none.</summary>
    public const string NoAgentFolders = "None: a window asks before it lets an agent in";

    /// <summary>The agents' setups the page shows, by their headings, in its order.</summary>
    public IReadOnlyList<(string Heading, string Text)> AgentSetups { get; private set; } = [];

    /// <summary>The folders agents join unasked, as the page's table shows them, each with its ×.</summary>
    public ListTable AgentFolders { get; } = new("Folder", "Remove", NoAgentFolders);

    /// <summary>What the always-allowed tools table says while it holds none.</summary>
    public const string NoAllowedTools = "None: each tool asks before it changes something";

    /// <summary>The tools any agent uses unasked, each with its folder and its ×, the open folder's first.</summary>
    public ListTable AllowedTools { get; } = new("Tool and folder", "Remove", NoAllowedTools);

    /// <summary>A row's name in <see cref="AllowedTools"/>: the tool's key and its folder.</summary>
    internal static string AllowedToolRow(AllowedAgentTool allowed) => $"{allowed.Tool}\n{allowed.Folder}";

    /// <summary>Lists the tools allowed always, each by what it does in the person's words, whatever folder it is allowed in,
    /// so one whose folder is gone can be taken back too.</summary>
    private void ListAllowedTools(string? open)
    {
        Dictionary<string, (string Words, string Path)> shown = [];
        foreach (AllowedAgentTool allowed in Working.AgentTools)
        {
            string does = allowed.Tool == McpTools.RequestFullAccess ? "Every tool" : ToolsInWords.Titled(allowed.Tool) ?? allowed.Tool;
            shown[AllowedToolRow(allowed)] = (does, allowed.Folder);
        }
        AllowedTools.Set([], [.. Working.AgentTools.OrderBy(a => open is not null && PathNames.Same(a.Folder, open) ? 0 : 1).ThenBy(a => a.Folder, PathNames.Comparer)
            .Select(AllowedToolRow).ToArray()], row => shown[row]);
        AllowedTools.Changed += (_, _) =>
        {
            HashSet<string> listed = new(AllowedTools.Names, StringComparer.Ordinal);
            Change(s => s with { AgentTools = [.. s.AgentTools.Where(a => listed.Contains(AllowedToolRow(a)))] });
        };
    }

    /// <summary>Each setup's Copy button, by its heading.</summary>
    public IReadOnlyDictionary<string, CopyButton> CopyButtons => copyButtons;

    private readonly Dictionary<string, CopyButton> copyButtons = new(StringComparer.Ordinal);

    /// <summary>The setups' Copy buttons together, only the last to copy saying Copied.</summary>
    private readonly List<CopyButton> setupCopies = [];

    /// <summary>An agent's row among those on this computer: its state as said, and the buttons it offers now.</summary>
    public sealed record AgentRow(AgentOffer Offer, TextBlock State, Button? Connect, Button? ConnectForProject, Button? Disconnect);

    /// <summary>The agents on this computer as the page lists them, by their ids, once read; those not installed have no row.</summary>
    public IReadOnlyDictionary<string, AgentRow> AgentRows => agentRows;

    private readonly Dictionary<string, AgentRow> agentRows = new(StringComparer.Ordinal);

    /// <summary>The window's connecting of agents; none for a dialog made apart from a window.</summary>
    private readonly AgentConnector? connector;

    /// <summary>The rows of the agents found, under their heading.</summary>
    private readonly StackPanel agentsHere = new() { Spacing = Gaps.Normal };

    /// <summary>Why the last Connect or Disconnect failed, said over the rows until the next.</summary>
    private readonly Decorator agentsSaid = new();

    /// <summary>What the last Connect or Disconnect came to, as said over the rows (none after one that changed nothing).</summary>
    public string? AgentsSaid => (agentsSaid.Child as TextBlock)?.Text;

    /// <summary>Counts the reads of the agents, so one overtaken by the next lists nothing.</summary>
    private int agentsRead;

    /// <summary>Whether a row's button is at work, an agent's version asked or its question open: a second press waits.</summary>
    private bool agentActing;

    /// <summary>How many times the agents were listed, which a test waits on after a Connect or Disconnect.</summary>
    public int AgentsListed { get; private set; }

    private void AddAgents(AgentSetup setup)
    {
        AddAgentsHere();
        Add(Declared.McpServer);

        AgentFolders.Set([], Working.AgentFolders);
        AgentFolders.Changed += (_, _) => Change(s => s with { AgentFolders = [.. AgentFolders.Names] });
        AutomationProperties.SetName(AgentFolders, "Folders agents join unasked");
        Add(AgentsPage, "Folders agents join unasked", new StackPanel { MaxWidth = OptionRow.EditorWidth, Children = { AgentFolders } },
            $"{McpWords} always for this folder allowed trusted remove take back let in",
            "Always for this folder, in the question a window asks an agent, puts its folder here: agents then join that folder's window without the question. "
            + "Remove takes it back once you choose OK or Apply, and an agent on its window is asked again at its next call.");

        ListAllowedTools(setup.Folder);
        AutomationProperties.SetName(AllowedTools, "Tools allowed always");
        Add(AgentsPage, "Tools allowed always", new StackPanel { MaxWidth = OptionRow.EditorWidth, Children = { AllowedTools } },
            $"{McpWords} allow always tool allowed every tool unasked permission remove take back",
            "Allow Always, in the question an agent's tool asks, puts the tool here with its folder: any agent then uses it in that folder without asking. "
            + "Remove takes it back once you choose OK or Apply, and the tool asks again at its next call.");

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
        string setupWords = $"{AgentsPage} {McpWords} setup set up install configure command config json toml claude code desktop codex opencode copy path";
        Option setUp = new(AgentsPage, "Set up an agent", () => intro, setupWords);
        options.Add(setUp);
        List<(string, string)> setups = [];
        List<string> found = [setupWords];
        void Setup(string title, string text, string note, string words)
        {
            setups.Add((title, text));
            found.Add($"{title} {words}");
            Control block = SetupBlock(title, text, note);
            options.Add(new Option(AgentsPage, title, () => block, $"{setupWords} {title} {words}"));
        }
        string runIn = setup.RunIn ?? "a terminal";
        Setup("Claude Code", setup.ClaudeCode,
            $"Run it in {runIn} in your project's folder (with --scope user after add, for every project).",
            "terminal cli");
        Setup("A local .mcp.json", setup.McpJson,
            "In .mcp.json at a project's root for Claude Code or GitHub Copilot on this machine. This snippet names your local install path: keep it untracked, "
            + "or replace command with a per-machine environment variable such as ${WAYFARER_EXECUTABLE} before sharing in Git.",
            "repository project local shared env github copilot");
        Setup("Claude Desktop", setup.ClaudeDesktop,
            setup.Folder is null
                ? $"In Claude's Settings, Developer, Edit Config, then restart Claude. It starts its servers in no folder of yours, so put the folder to work in where {AgentSetup.FolderPlaceholder} is."
                : "In Claude's Settings, Developer, Edit Config, then restart Claude. It starts its servers in no folder of yours, so the folder to work in follows --mcp-attach: this window's.",
            "desktop app config claude_desktop_config.json folder");
        Setup("Codex", setup.Codex,
            $"Run it in {runIn}, then add tool_timeout_sec = {AgentSetup.CodexTimeout} under [mcp_servers.{McpNames.Server}] in ~/.codex/config.toml "
            + "so Codex's 60-second default does not time out while you answer a question or a call runs. The Codex app shares the CLI's settings.",
            "terminal cli openai timeout");
        Setup("Codex's config.toml", setup.CodexToml,
            $"Or in ~/.codex/config.toml, which the Codex CLI, the ChatGPT desktop app and the Codex IDE extension share. tool_timeout_sec gives a call {AgentSetup.CodexTimeout / 60} minutes, "
            + "past Codex's 60-second default so questions and slower calls do not time out.",
            "toml file openai chatgpt timeout");
        Setup("Codex in the ChatGPT desktop app", setup.ChatGptDesktop,
            $"In the app's Settings, MCP servers, choose Add server, name it {McpNames.Server}, choose STDIO and give this path as the command, with --mcp-attach as its argument. "
            + "Save the server, choose Restart, then give a call more time in config.toml, as above.",
            "chatgpt openai desktop app stdio restart");
        Setup("GitHub Copilot", setup.Copilot,
            $"VS Code's Copilot and the Copilot CLI read ~/.copilot/mcp-config.json (in VS Code: MCP: Add Server, then Global, Copilot Global). "
            + $"The timeout gives a call 10 minutes, and ten times that while {Product.Name} tells Copilot its progress.",
            "github copilot vs code vscode mcp-config.json");
        Setup("GitHub Copilot CLI", setup.CopilotCli, $"Or run it in {runIn}: the Copilot CLI writes the same entry.", "github copilot terminal cli");
        Setup("Antigravity", setup.Antigravity,
            "Google Antigravity's app, IDE and CLI read ~/.gemini/config/mcp_config.json, or a project's .agents/mcp_config.json. "
            + "Antigravity stops a call after 3 minutes unless timeoutSeconds gives it longer: here 30 minutes.",
            "google antigravity gemini agy mcp_config.json");
        Setup("Grok Build", setup.GrokBuild,
            $"Grok Build, formerly Cursor, still reads Cursor's file: put this in your project's .cursor/mcp.json, where {AgentSetup.WorkspaceFolder} names the project's folder for {Product.Name} to work in.",
            "grok build cursor .cursor mcp.json xai");
        Setup(AgentSurface.GrokBuildTerminal, setup.GrokBuildTerminal, $"Run it in {runIn} for Grok Build's terminal agent, which gives a call 100 minutes.",
            "grok terminal cli tui config.toml");
        Setup("OpenCode", setup.OpenCode,
            $"OpenCode 1, in opencode.json at your project's root, or ~/.config/opencode/opencode.json for every project. The timeout gives a call 10 minutes, and {Product.Name} tells OpenCode its progress meanwhile.",
            "opencode.json sst anomaly");
        Setup("OpenCode 2", setup.OpenCode2,
            $"OpenCode 2 lists servers under mcp.servers, in opencode.jsonc or opencode.json. With Code Mode off it calls {Product.Name}'s tools itself, as Code Mode's permission prompts can leave a call waiting, "
            + "and a call that never came back would end after 30 minutes rather than 12 hours: OpenCode 2 counts a call's whole time, its progress or not, so a long build or test run needs the room.",
            "opencode.jsonc codemode code mode execution timeout");
        Setup("Pi", setup.Pi,
            $"Run it in {runIn}. --exposure direct has Pi call {Product.Name}'s tools itself, not from codemode's scripts, and a call runs on for as long as {Product.Name} tells Pi its progress, every 10 seconds.",
            "pi earendil codemode exposure terminal cli");
        Setup("T3 Code", setup.T3Code,
            $"In T3 Code's Settings, Tools, or ~/.t3/userdata/settings.json, it reaches every agent T3 Code runs but Pi and Muse Code. T3 Code keeps no time limit for a call, so each agent's own applies. "
            + $"For long builds and test runs, set {Product.Name} up in each agent instead, as above: T3 Code's sessions load each agent's own setup as it is.",
            "t3 code t3code theo settings.json");
        // The heading shows over whichever setups a search keeps: an agent's name finds its own, the words they share all.
        setUp.Words = string.Join(' ', found);
        AgentSetups = setups;
    }

    /// <summary>The agents on this computer, where the window connects agents, listed while Offer to connect installed
    /// agents, the row under them, is on.</summary>
    private void AddAgentsHere()
    {
        if (connector is not null)
        {
            Control block = Column(new StackPanel
            {
                Spacing = Gaps.Small,
                Children =
                {
                    new TextBlock { Classes = { StyleClasses.PaneTitle }, Text = "Agents on this computer" },
                    Muted($"Connected, an agent can build your code, run its tests, debug it and try your app through {Product.Name}. Connect shows what it changes before it does: "
                        + $"{Product.Name}'s own entry in the agent's settings, and nothing else there."),
                    agentsSaid,
                    agentsHere,
                },
            });
            options.Add(new Option(AgentsPage, "Agents on this computer", () => block, $"{AgentsPage} {McpWords} installed found connected disconnect"));
            ListAgents();
        }
        CheckBox offer = Check(Working.OfferAgents, on =>
        {
            Change(s => s with { OfferAgents = on });
            ListAgents();
        });
        Add(Declared.OfferAgents, offer, () => offer.IsChecked = Working.OfferAgents);
    }

    /// <summary>Reads the agents again and lists them; none while Offer to connect installed agents is off.</summary>
    private void ListAgents()
    {
        int reading = ++agentsRead;
        agentRows.Clear();
        agentsHere.Children.Clear();
        if (connector is null || !Working.OfferAgents)
        {
            return;
        }
        agentsHere.Children.Add(Muted("Looking for agents…"));
        IdeErrors.Observe(ListAsync());

        async Task ListAsync()
        {
            IReadOnlyList<AgentOffer> offers = await connector.ReadAsync();
            if (reading != agentsRead)
            {
                return;
            }
            agentsHere.Children.Clear();
            foreach (AgentOffer offer in offers.Where(o => o.State.Installed))
            {
                agentsHere.Children.Add(AgentBlock(offer));
            }
            if (offers.Where(o => !o.State.Installed).Select(o => o.State.Surface.Name).ToArray() is { Length: > 0 } missing)
            {
                agentsHere.Children.Add(Muted($"Not found on this computer: {string.Join(", ", missing)}"));
            }
            AgentsListed++;
        }
    }

    /// <summary>One agent found: its name with its buttons at the row's end, and under them what its settings say of
    /// Wayfarer.</summary>
    private Control AgentBlock(AgentOffer offer)
    {
        AgentState state = offer.State;
        // Where nothing can be done for an agent found, its line says why rather than only that it is not connected.
        string? stuck = state is { Connected: false, Stale.Count: 0 } && offer is { Everywhere.Plan: null, Project.Plan: null } ? offer.Everywhere.Refused ?? offer.Project.Refused : null;
        TextBlock said = Muted(stuck ?? StateOf(offer));
        TextBlock name = new() { Classes = { StyleClasses.PaneTitle }, Text = state.Surface.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small };
        DockPanel head = new();
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(name);
        Button? Does(string words, (AgentPlan? Plan, string? Refused) way, bool connects)
        {
            if (way is (null, null))
            {
                return null;
            }
            Button button = new() { Content = words, IsEnabled = way.Plan is not null };
            AutomationProperties.SetName(button, $"{words} {state.Surface.Name}");
            ToolTip.SetShowOnDisabled(button, true);
            if (way.Refused is { } why)
            {
                ToolTip.SetTip(button, why);
            }
            button.Click += (_, _) => IdeErrors.Observe(ActAsync());
            buttons.Children.Add(button);
            return button;

            async Task ActAsync()
            {
                if (way.Plan is not { } plan || connector is null || agentActing)
                {
                    return;
                }
                agentActing = true;
                try
                {
                    string? failed = await (connects ? connector.ConnectAsync(offer, plan, this) : connector.DisconnectAsync(offer, plan, this));
                    agentsSaid.Child = failed is null ? null : Muted($"{state.Surface.Name} was not changed: {failed}");
                }
                finally
                {
                    agentActing = false;
                }
                ListAgents();
            }
        }
        bool stale = state.Stale.Count > 0;
        Button? connect = state.Everywhere is { Stands: true } ? null : Does(stale && state.Everywhere is not null ? "Fix" : "Connect", offer.Everywhere, connects: true);
        Button? project = state.Project is { Stands: true } ? null : Does(state.Project is null ? "Connect for This Project" : "Fix", offer.Project, connects: true);
        Button? disconnect = Does("Disconnect", state.Everywhere is not null ? offer.LeaveEverywhere : offer.LeaveProject, connects: false);
        agentRows[state.Surface.Id] = new(offer, said, connect, project, disconnect);
        return new StackPanel { Spacing = Gaps.Tight, Children = { head, said } };
    }

    /// <summary>What an agent's settings say of Wayfarer: gone, unread, connected for every folder, one folder or this
    /// project, or not at all.</summary>
    private static string StateOf(AgentOffer offer) =>
        offer.State.Stale is [{ } stale, ..] ? $"Names a {Product.Name} that is gone: {offer.Machine.Shown(stale.Program, null)}"
        : offer.State.Unread is [{ } unread, ..] && !offer.State.Connected ? AgentPlans.FileUnread(offer.Machine.Shown(unread, null), AgentPlans.FileNotRead)
        : offer.State.Everywhere is { Folder: { } folder } && offer.State.Surface.NamesFolder ? $"Connected for {offer.Machine.Shown(folder, null)}"
        : offer.State.Everywhere is not null ? "Connected for every folder"
        : offer.State.Project is not null ? "Connected for this project"
        : "Installed, not connected";

    /// <summary>One agent's setup: its heading with Copy at the right, what to do with it, and the text to copy as code.</summary>
    private Control SetupBlock(string title, string text, string note)
    {
        CopyButton copy = new("Copy", setupCopies) { Text = text };
        copyButtons[title] = copy;
        DockPanel head = new();
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        head.Children.Add(new TextBlock { Classes = { StyleClasses.PaneTitle }, Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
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
