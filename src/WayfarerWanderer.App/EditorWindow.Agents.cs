// From Passenger 91ab762a src/Passenger.App/MainWindow.Agents.cs, MIT (notices/Passenger/LICENSE): one socket a window
// (a Wayfarer is one window a process); the screenshot's agent and the inspector's refusals cut; clicking the status
// bar's agent mark when no question waits opens the list of connected agents and lets the person shut them out.
// Commits 8259e5ec1 and 3c62e77db ported: Allow until Close, Allow Always and questions in the person's words; shutting
// an agent out ends what was allowed until the window closes.
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.App;

/// <summary>Agents in the window: its own socket, open to them from its start (<c>--no-mcp</c> aside), on which an agent
/// works once let in: by Enable MCP server (turning it off shuts them out), by the folder's Always, or by the person's
/// Allow when its first call comes; the person's leave before an agent's call of a tool that changes something, once or for
/// the session, or for every tool at once at the agent's request, and before it opens another folder here; and the status
/// bar's mark showing who is on the window, bringing waiting questions forward or listing agents to shut out.</summary>
public sealed partial class EditorWindow
{
    private readonly List<string> agentWork = [];

    /// <summary>The questions agents' calls wait on, as the status bar says them, while the person is asked.</summary>
    private readonly List<string> agentQuestions = [];

    /// <summary>The questions' dialogs, as <see cref="agentQuestions"/> words them, which a click on the status bar's mark
    /// brings forward.</summary>
    private readonly List<Window> agentDialogs = [];

    /// <summary>The questions taken away as the window left the folder they were asked in, which close answering so.</summary>
    private readonly HashSet<Window> leftBehind = [];

    private AgentSocket? agentSocket;

    /// <summary>What says to every Wayfarer that this window lets no agent in, while it is a person's with no socket.</summary>
    private ShutWindow? shut;
    private int agents;
    private long workspaceGeneration;

    /// <summary>Increases each time the window leaves its folder for another or none, so a call or answer bound to an
    /// earlier folder never acts in the next.</summary>
    internal long WorkspaceGeneration => workspaceGeneration;

    /// <summary>Checks whether settings.json changed on disk (catching missed watcher events from another window) before
    /// an agent call admits or uses an existing grant.</summary>
    internal Task RefreshAgentSettingsAsync(CancellationToken cancel) => SettingsKept.LookAgainAsync(cancel);

    /// <summary>Whether Enable MCP server was on when last followed, so turning it off shuts the agents out.</summary>
    private bool agentsLetIn;

    /// <summary>Whether this window may let agents in at all; <c>--no-mcp</c> says never. Set before it is shown.</summary>
    public bool AgentsAllowed { get; set; } = true;

    /// <summary>Whether nobody is at the window to ask: the headless window an agent's <c>--mcp-attach</c> starts for the
    /// tests, which lets in its agents unasked. Set before it is shown.</summary>
    public bool AgentsUnattended { get; set; }

    /// <summary>Whether this window, which nobody sees, answers agents about another worktree of their folder's repository:
    /// it starts no language server until one is asked something, and keeps no edit it could not save, as only it would have
    /// the text. Set before it is shown.</summary>
    internal bool AnswersForWorktree { get; set; }

    /// <summary>Whether this window, which nobody sees, is an agent's own (<c>--mcp</c>): it has no socket, and keeps no other
    /// agent from its folder. Set before it is shown.</summary>
    internal bool IsAgentsOwn { get; set; }

    /// <summary>Whether an agent is let in without asking: Enable MCP server, the folder's Always, or nobody at the window.</summary>
    public bool LetsAgentsIn => AgentsUnattended || SettingsKept.Value.McpServer || AlwaysLetsAgentsIn;

    /// <summary>Whether the open folder lets agents in always (Always for this folder): it is among Settings' folders agents
    /// join unasked.</summary>
    public bool AlwaysLetsAgentsIn => Folder is { } folder && LetsIn(SettingsKept.Value, folder);

    private static bool LetsIn(AppSettings with, string folder) => with.AgentFolders.Any(f => PathNames.Same(f, folder));

    /// <summary>How long an agent's call waits for the person to answer a question it asks (whether it may work in the
    /// window, use a tool, open a folder), after which the call says nobody answered and a later one asks again.</summary>
    public TimeSpan AgentAnswerLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The socket agents reach this window through, else null.</summary>
    public string? AgentSocketPath => agentSocket?.Path;

    /// <summary>The folder open, as agents find the window by it: canonical, else null.</summary>
    public string? Folder => Session is { } session ? PathNames.Canonical(session.Root) : null;

    /// <summary>The questions an agent's call waits on now, for a test to answer.</summary>
    public IReadOnlyList<Window> AgentQuestions => agentDialogs;

    /// <summary>The agents currently let into this window and still connected.</summary>
    public IReadOnlyList<AgentConnection> ConnectedAgents => agentSocket?.AdmittedAgents() ?? [];

    /// <summary>Agents let into the window and still connected.</summary>
    public int Agents
    {
        get => agents;
        set
        {
            agents = value;
            ShowAgents();
        }
    }

    /// <summary>What the status bar says of agents on the window, or null while it says nothing of them.</summary>
    public string? AgentStatus => AgentButton.IsVisible ? agentText.Text : null;

    private void AddAgents()
    {
        Opened += (_, _) => ListenForAgents(SettingsKept.Value.McpServer);
        Closed += (_, _) => ShutAgentsOut();
    }

    /// <summary>Stops listening for agents, its socket taken away: as the window closes, and before a headless window
    /// closes, whose session may take longer to end than its starter waits.</summary>
    internal void ShutAgentsOut()
    {
        AgentsUnattended = false;
        allowedUntilClose.Clear();
        agentSocket?.Dispose();
        agentSocket = null;
        shut?.Dispose();
        shut = null;
    }

    /// <summary>Disconnects every agent currently attached to this window; each asks again at its next call unless agents
    /// join unasked, and for each tool allowed until the window closes.</summary>
    public void DisconnectAgents()
    {
        // The person shuts out what they let in: an agent that comes back is not left with it.
        allowedUntilClose.Clear();
        agentSocket?.ShutOut();
    }

    /// <summary>Disconnects one agent currently attached to this window. What was allowed until the window closes was allowed
    /// to any agent, this one too when it comes back, so it is asked for again.</summary>
    public void DisconnectAgent(AgentConnection connection)
    {
        allowedUntilClose.Clear();
        agentSocket?.ShutOut(connection);
    }

    /// <summary>Follows changes to Enable MCP server and the always-allowed folders list from Settings.</summary>
    private void FollowAgentsSettings(AppSettings before, AppSettings next)
    {
        ListenForAgents(next.McpServer);
        FollowAgentFolders(before, next);
    }

    /// <summary>Opens the window's socket to agents once it is shown; Enable MCP server turned off ends the connections of
    /// the agents on it, who are asked at their next call.</summary>
    private void ListenForAgents(bool serverOn)
    {
        bool wasOn = agentsLetIn;
        agentsLetIn = serverOn;
        if (AgentsAllowed && agentSocket is null && IsVisible)
        {
            try
            {
                agentSocket = AgentSocket.Open(this);
                agentSocket.Describe(Folder);
            }
            catch (Exception error) when (error is IOException or SocketException or ArgumentException or UnauthorizedAccessException)
            {
                StatusText = $"Agents cannot reach this window: {error.Message}";
                // Logged too: an agent waiting for the window learns why only from the log (a socket folder another user made first).
                IdeErrors.Write($"Agents: the window on {Folder ?? "no folder"} cannot listen for agents: {error.Message}");
            }
        }
        if (agentSocket is null && IsVisible && !IsAgentsOwn)
        {
            shut ??= new ShutWindow();
            shut.Describe(Folder);
        }
        else
        {
            shut?.Dispose();
            shut = null;
        }
        if (wasOn && !serverOn && !AgentsUnattended)
        {
            DisconnectAgents();
        }
    }

    /// <summary>The window's folder taken off the folders agents join unasked (Settings' Remove) shuts out the agents on it
    /// while Enable MCP server is off: each is asked again at its next call.</summary>
    private void FollowAgentFolders(AppSettings before, AppSettings next)
    {
        if (Folder is { } folder && !next.McpServer && !AgentsUnattended && LetsIn(before, folder) && !LetsIn(next, folder))
        {
            DisconnectAgents();
        }
    }

    /// <summary>The window leaves its folder for <paramref name="folder"/> (none when it closes it): every question an
    /// agent's call waits on goes, the call refused saying so (<see cref="Admission.FolderChanged"/>), so an answer only
    /// ever allows what it named where it named it; the agents let in on the folder it leaves are shut out, each asked again
    /// at its next call, unless the window lets agents in unasked where it goes; the agent whose own open it is
    /// (<paramref name="opener"/>, passed with that open alone) stays. Those that stay are asked again for each tool there.
    /// The socket's folder file names the new folder.</summary>
    private void AgentsGoTo(string? folder, AgentConnection? opener = null)
    {
        workspaceGeneration++;
        // Allowed until the window closes, as long as it shows the folder they were allowed in.
        allowedUntilClose.Clear();
        foreach (Window asking in agentDialogs.Where(d => d.IsVisible).ToList())
        {
            leftBehind.Add(asking);
            asking.Close();
        }
        AppSettings now = SettingsKept.Value;
        agentSocket?.Moving(AgentsUnattended || now.McpServer || (folder is not null && LetsIn(now, folder)), opener);
        string? named = folder is null ? null : PathNames.Canonical(folder);
        agentSocket?.Describe(named);
        shut?.Describe(named);
    }

    /// <summary>Opens a folder for an agent's open: the agent stays let in on it, as its own move, and on no folder the
    /// person opens meanwhile. Refused while a file open has unsaved changes, which leaving the folder would lose
    /// (<see cref="UnsavedForAgent"/>), asked again where the tabs close; given up with <paramref name="cancel"/>, a trust
    /// question it waits on taken away.</summary>
    internal async Task OpenForAgentAsync(string folder, AgentConnection? opener, CancellationToken cancel)
    {
        if (UnsavedForAgent(folder) is { } unsaved)
        {
            throw new InvalidOperationException(unsaved);
        }
        await OpenWorkspaceInteractiveAsync(folder, cancel, opener);
    }

    /// <summary>Why an agent may not open <paramref name="opening"/> in place of the folder open now, or null: a file open
    /// here has unsaved changes, a table's not submitted and a console's open transaction among them, which leaving the
    /// folder closes unsaved. The person saves them, or opens it themselves.</summary>
    internal string? UnsavedForAgent(string opening) => UnsavedForAgent($"opening {opening}", "open again");

    /// <summary>Why an agent may not run <paramref name="action"/>, or null: it closes the project or every window, and a file
    /// open there has unsaved changes. The question about them is the person's, who was not the one to leave.</summary>
    internal string? UnsavedLeftBy(string action) => action switch
    {
        AppActions.CloseSolution => UnsavedForAgent("closing the project", "close it again"),
        AppActions.Exit or AppActions.RestartToUpdate => Windows.Where(w => !w.closed).Prepend(this)
            .Select(w => w.UnsavedForAgent("quitting Wayfarer", "quit again")).FirstOrDefault(why => why is not null),
        _ => null,
    };

    private string? UnsavedForAgent(string leaving, string again)
    {
        List<string> unsaved = [.. documents.Values.Where(d => d.IsModified || d.HasPending || database?.ConsoleOf(d.Path) is { InTransaction: true }).Select(d => d.Name),
            .. UnfinishedMerges.Select(merge => merge.Name)];
        if (unsaved.Count == 0)
        {
            return null;
        }
        string where = Folder is { } folder ? $"open in {folder}" : "open here";
        return $"{Plural.Of(unsaved.Count, "file")} {where} {(unsaved.Count == 1 ? "has" : "have")} unsaved changes ({string.Join(", ", unsaved.Take(5))}{(unsaved.Count > 5 ? ", …" : string.Empty)}), "
            + $"which {leaving} would close unsaved: ask the person to save them, then {again}";
    }

    /// <summary>Asks the person whether an agent may work in the window, its calls waiting: Allow, with Always for this
    /// folder kept with the folder, Don't allow, or no answer within <see cref="AgentAnswerLimit"/> or before
    /// <paramref name="takenAway"/> (no call waits any more, or the agent went), which takes the question away.</summary>
    internal async Task<Admission> AskToLetInAsync(string agent, CancellationToken takenAway)
    {
        UiThread.Check();
        string? folder = Folder;
        AgentAdmissionDialog dialog = new(agent, folder);
        IdeErrors.Write($"Agents: {agent} asks to work in the window on {folder ?? "no folder"}");
        Admission said = await AskForAgentAsync(dialog, () => dialog.Answered, $"{agent} waits for you: let it in?", takenAway);
        if (said == Admission.Allowed && dialog.Always && folder is not null && !LetsIn(SettingsKept.Value, folder))
        {
            // Settings' list, which every window over the folder follows and the person's settings keep.
            SettingsKept.Update(s => LetsIn(s, folder) ? s : s with { AgentFolders = [.. s.AgentFolders, folder] });
        }
        IdeErrors.Write($"Agents: {agent} {(said switch
        {
            Admission.Allowed => dialog.Always ? "let in always" : "let in",
            Admission.NotAllowed => "not let in",
            Admission.FolderChanged => "not answered before the window left",
            _ => "not answered",
        })} on {folder ?? "no folder"}");
        return said;
    }

    /// <summary>The question's yes, which lets the agent in.</summary>
    public const string AllowAgent = AgentAdmissionDialog.Allow;

    /// <summary>The question's no.</summary>
    public const string DontAllowAgent = AgentAdmissionDialog.DontAllow;

    /// <summary>Asks the person whether an agent may open another folder in the window, replacing the one open: no answer
    /// within <see cref="AgentAnswerLimit"/>, or the agent giving up on the call, takes the question away.</summary>
    internal async Task<Admission> AllowAgentOpenAsync(string agent, string opening, string replacing, CancellationToken cancel)
    {
        UiThread.Check();
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(opening));
        ConfirmDialog dialog = new($"Open {name} here?", $"{agent} wants to open {opening} here, replacing {replacing}.", AllowAgent, DontAllowAgent)
        {
            EnterAgrees = false,
        };
        return await AskForAgentAsync(dialog, () => Answered(dialog.Answered), $"{agent} waits for you: open {name} here?", cancel);
    }

    /// <summary>Asks the person whether an agent's call of a tool that changes something may go on, showing what it would do
    /// and what it asked with, in the person's words (<see cref="AgentToolDialog"/>, <see cref="ToolsInWords"/>): Allow Once,
    /// Allow until Close, Allow Always (never for input to Wayfarer's own windows, nor with no folder open) or Deny, an
    /// allowance beyond the call kept under <paramref name="key"/>; no answer within <see cref="AgentAnswerLimit"/>, or
    /// <paramref name="cancel"/>, takes the question away.</summary>
    internal Task<Admission> AllowAgentAsync(string agent, string key, string tool, bool ownWindows, IReadOnlyList<(string Name, string Value)> arguments, CancellationToken cancel)
    {
        UiThread.Check();
        string does = ToolsInWords.Does(tool) ?? $"use its {tool} tool";
        // The tool first, in the IDE's own words: the title opens with a name the agent chose.
        AskedRow[] asked = [new("Tool", $"{ToolsInWords.Titled(tool) ?? tool} ({tool})"), .. arguments.Select(a => new AskedRow(ToolsInWords.Argument(tool, a.Name) ?? AskedArguments.Escaped(a.Name), AskedArguments.Shown(a.Value)))];
        return AllowAgentAsync(agent, key, ownWindows ? $"{tool} in {Product.Name}'s windows" : tool, $"{agent} waits for you: allow it to {does}?",
            new AgentToolDialog(agent, does, ownWindows, asked, !ownWindows && Folder is not null), cancel);
    }

    /// <summary>Asks the person whether an agent may use every tool that changes something, <paramref name="tools"/>, without
    /// a question at each call (<see cref="AgentToolDialog"/>), naming what each does: Allow Once for the agent's connection,
    /// Allow until Close, Allow Always or Deny, kept as a tool's are under <paramref name="key"/>; no answer within
    /// <see cref="AgentAnswerLimit"/>, or <paramref name="cancel"/>, takes the question away.</summary>
    internal Task<Admission> AllowAgentEveryToolAsync(string agent, string key, IReadOnlyList<string> tools, CancellationToken cancel)
    {
        UiThread.Check();
        string listed = string.Join("; ", tools.Select(t => ToolsInWords.Does(t) ?? t).Order(StringComparer.CurrentCultureIgnoreCase));
        listed = listed.Length == 0 ? listed : char.ToUpperInvariant(listed[0]) + listed[1..] + ".";
        return AllowAgentAsync(agent, key, "every tool", $"{agent} waits for you: allow every tool?", new AgentToolDialog(agent, listed, Folder is not null), cancel);
    }

    /// <summary>Asks the person a question of an agent's use of tools, <paramref name="named"/> as the log names them,
    /// <paramref name="waiting"/> as the status bar says the agent waits; an Allow until Close is kept by the window and an
    /// Allow Always in the person's settings, under <paramref name="key"/>. Only the dialog's own buttons get here, which no
    /// agent's input reaches (<see cref="KeptFromAgents"/>).</summary>
    private async Task<Admission> AllowAgentAsync(string agent, string key, string named, string waiting, AgentToolDialog dialog, CancellationToken cancel)
    {
        IdeErrors.Write($"Agents: {agent} asks to use {named} in the window on {Folder ?? "no folder"}");
        string? folder = Folder;
        // An answer given as the window left the folder comes back as FolderChanged, and keeps nothing.
        Admission said = await AskForAgentAsync(dialog, () => dialog.Answered, waiting, cancel);
        if (said == Admission.AllowedUntilClose && !cancel.IsCancellationRequested)
        {
            allowedUntilClose.Add(key);
        }
        else if (said == Admission.AllowedAlways && folder is not null)
        {
            SettingsKept.Update(s => AllowedAgentTool.With(s, folder, key));
        }
        IdeErrors.Write($"Agents: {agent} {(said switch
        {
            Admission.AllowedAlways => $"allowed {named} in this folder for good",
            Admission.AllowedUntilClose => $"allowed {named} until the window closes",
            Admission.AllowedOnce => $"allowed {named} once",
            Admission.NotAllowed => $"not allowed {named}",
            Admission.FolderChanged => $"not answered before the window left whether it may use {named}",
            _ => $"not answered within {AgentConnection.Limit(this)} whether it may use {named}",
        })} on {folder ?? "no folder"}");
        return said;
    }

    /// <summary>The tools any agent uses unasked in the window until it closes or leaves its folder (Allow until Close), or
    /// the person shuts an agent out, by the keys their questions were asked under.</summary>
    private readonly HashSet<string> allowedUntilClose = new(StringComparer.Ordinal);

    /// <summary>Whether any agent uses the tool keyed so unasked here until the window closes.</summary>
    internal bool AllowsUntilClose(string key) => allowedUntilClose.Contains(key);

    /// <summary>Whether any agent uses the tool keyed so unasked in the open folder for good (Allow Always), as the settings
    /// say now: one taken back, in another window too, asks at its next call.</summary>
    internal bool AllowsAlways(string key) => Folder is { } folder && AllowedAgentTool.Allows(SettingsKept.Value, folder, key);

    private static Admission? Answered(bool? said) => said switch
    {
        true => Admission.Allowed,
        false => Admission.NotAllowed,
        null => null,
    };

    /// <summary>A question an agent's call waits on, put to the person: shown over the window with the keys left where they
    /// are and the status bar saying who waits on what, until they answer (<paramref name="answered"/>, read as it closes);
    /// closing the dialog answers no, <paramref name="cancel"/> or <see cref="AgentAnswerLimit"/> takes it away unanswered,
    /// and the window leaving its folder takes it away so.</summary>
    private async Task<Admission> AskForAgentAsync(Window dialog, Func<Admission?> answered, string waiting, CancellationToken cancel)
    {
        UiThread.Check();
        long startedGeneration = workspaceGeneration;
        bool takenAway = false;
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(AgentAnswerLimit);
        using CancellationTokenRegistration closing = limit.Token.Register(() => UiThread.Post(() =>
        {
            // An answer that came first stands.
            if (dialog.IsVisible)
            {
                takenAway = true;
                dialog.Close();
            }
        }));
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hadKeys = false;
        dialog.Closing += (_, _) => hadKeys = dialog.IsActive || dialog.IsKeyboardFocusWithin;
        dialog.Closed += (_, _) => closed.TrySetResult();
        agentQuestions.Add(waiting);
        agentDialogs.Add(dialog);
        ShowAgents();
        // It comes whenever the agent calls, so what the person types (an Enter in the editor) never reaches it unchosen.
        dialog.ShowActivated = false;
        dialog.Show(this);
        try
        {
            await closed.Task;
            bool left = leftBehind.Remove(dialog) || workspaceGeneration != startedGeneration;
            return left ? Admission.FolderChanged : takenAway ? Admission.Unanswered : answered() ?? Admission.NotAllowed;
        }
        finally
        {
            agentQuestions.Remove(waiting);
            agentDialogs.Remove(dialog);
            ShowAgents();
            if (hadKeys && IsVisible)
            {
                Activate();
            }
        }
    }

    internal void AgentWorkStarted(string title)
    {
        agentWork.Add(title);
        ShowAgents();
    }

    internal void AgentWorkEnded(string title)
    {
        agentWork.Remove(title);
        ShowAgents();
    }

    /// <summary>Why an agent's input (app_click, app_type, app_key, app_scroll on app ide) may not reach one of Wayfarer's
    /// own windows, popups or controls, else null: Settings, the workspace trust dialog or Safe Mode trust banner, any
    /// confirmation dialog, or any question Wayfarer asks the person on an agent's behalf, plus every popup or dialog owned
    /// by any of them.</summary>
    internal string? KeptFromAgents(object? reached)
    {
        UiThread.Check();
        if (asking.IsOpen && (reached is PopupRoot
            || Asking is { } confirmation && reached is Visual target
                && (ReferenceEquals(target, confirmation) || confirmation.IsVisualAncestorOf(target))))
        {
            return "The editor's confirmation popup is the person's alone: no agent's input reaches it";
        }
        if (reached is Visual visual && (ReferenceEquals(visual, TrustBanner) || TrustBanner.IsVisualAncestorOf(visual)))
        {
            return "Trusting a folder is the person's alone: no agent's input reaches Trust Project";
        }
        TopLevel? start = reached as TopLevel ?? (reached is Visual v ? TopLevel.GetTopLevel(v) : null);
        for (TopLevel? at = start; at is not null; at = at is PopupRoot { ParentTopLevel: { } parent } ? parent : (at as Window)?.Owner)
        {
            if (at is SettingsDialog)
            {
                return "Settings is the person's alone: no agent's input reaches it (settings_set changes what an agent may)";
            }
            if (at is WayfarerWanderer.App.Agents.AgentsFoundDialog)
            {
                return WayfarerWanderer.App.Agents.AgentConnector.PersonsAlone;
            }
            if (at is ProjectTrustDialog)
            {
                return "Trusting a folder is the person's alone: no agent's input reaches the trust dialog";
            }
            if (at is OpenProjectDialog)
            {
                return "Where a folder opens is the person's alone: no agent's input reaches the Open Folder question";
            }
            if (at is UnsavedChangesDialog)
            {
                return "Unsaved files are the person's alone: no agent's input reaches the Unsaved Changes question";
            }
            if (at is Window asking && (agentDialogs.Contains(asking) || asking is AgentAdmissionDialog or AgentToolDialog))
            {
                return $"\"{asking.Title}\" is {Product.Name}'s question to the person on an agent's behalf: only they answer it, never an agent's input";
            }
            if (at is ConfirmDialog confirm)
            {
                return confirm.PersonsAlone ?? $"\"{confirm.Title}\" is a confirmation dialog for the person alone: no agent's input reaches it";
            }
        }
        return null;
    }

    /// <summary>The status bar's mark on agents: a question one waits on first, which the person may not have seen, then
    /// what one runs, then how many are on the window.</summary>
    private void ShowAgents()
    {
        bool asking = agentQuestions.Count > 0;
        AgentButton.IsVisible = agents > 0 || agentWork.Count > 0 || asking;
        AgentButton.Classes.Set(StyleClasses.Asking, asking);
        agentIcon.IsVisible = asking;
        agentText.Text = asking ? agentQuestions[^1]
            : agentWork.Count > 0 ? $"Agent: {agentWork[^1]}"
            : agents == 1 ? "Agent connected"
            : agents > 1 ? $"{Numbers.Said(agents)} agents connected"
            : string.Empty;
        ToolTip.SetTip(AgentButton, asking && agents > 0
            ? "An agent's call waits for your answer: click to see the question or manage connected agents. Unanswered, the agent is told so once the time is up"
            : asking
                ? "An agent's call waits for your answer to the question this window asks: click to see it. Unanswered, the agent is told so once the time is up"
                : $"An agent is using this window through {Product.Name}'s MCP server: click to see connected agents or shut them out");
    }

    /// <summary>The status bar's mark on agents, clicked: when only a single question is waiting with no agents connected,
    /// brings it forward directly; otherwise opens the menu listing waiting questions alongside connected agents so any
    /// agent can be shut out even while another waits on a question.</summary>
    private void OnAgentClicked()
    {
        if (agentDialogs.Count == 1 && ConnectedAgents.Count == 0 && agentWork.Count == 0)
        {
            agentDialogs[0].Activate();
            return;
        }
        if (AgentMenuItems() is { Count: > 0 } items)
        {
            ShowOver(AgentButton, items);
        }
    }

    /// <summary>The menu over the status bar's agent mark: waiting questions to bring forward, every connected agent with a
    /// click to shut it out, Shut out all agents when more than one is connected, and a shortcut to Settings › MCP Server.</summary>
    internal IReadOnlyList<Control> AgentMenuItems()
    {
        IReadOnlyList<AgentConnection> connected = ConnectedAgents;
        if (agentDialogs.Count == 0 && connected.Count == 0 && agentWork.Count == 0)
        {
            return [];
        }
        List<Control> items = [];
        if (agentDialogs.Count > 0)
        {
            for (int i = agentDialogs.Count - 1; i >= 0; i--)
            {
                Window dialog = agentDialogs[i];
                string label = i < agentQuestions.Count ? agentQuestions[i] : dialog.Title ?? "Show agent question";
                MenuItem show = new() { Header = $"Show question: {label}" };
                show.Click += (_, _) =>
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Activate();
                    }
                };
                items.Add(show);
            }
            if (connected.Count > 0 || agentWork.Count > 0)
            {
                items.Add(new Separator());
            }
        }
        if (connected.Count > 0)
        {
            items.Add(new MenuItem
            {
                Header = connected.Count == 1 ? "1 agent connected" : $"{Numbers.Said(connected.Count)} agents connected",
                IsEnabled = false,
            });
            foreach (AgentConnection connection in connected)
            {
                MenuItem shut = new() { Header = $"{connection.Agent} — Shut out" };
                shut.Click += (_, _) => DisconnectAgent(connection);
                items.Add(shut);
            }
            if (connected.Count > 1)
            {
                items.Add(new Separator());
                MenuItem shutAll = new() { Header = "Shut out all agents" };
                shutAll.Click += (_, _) => DisconnectAgents();
                items.Add(shutAll);
            }
        }
        else if (agentWork.Count > 0)
        {
            MenuItem shutAll = new() { Header = "Shut out all agents" };
            shutAll.Click += (_, _) => DisconnectAgents();
            items.Add(shutAll);
        }
        items.Add(new Separator());
        MenuItem openSettings = new() { Header = "MCP Server Settings…" };
        openSettings.Click += (_, _) => ShowSettings(SettingsDialog.McpServerPage);
        items.Add(openSettings);
        return items;
    }
}
