// From Passenger 91ab762a src/Passenger.App/MainWindow.Agents.cs, MIT (notices/Passenger/LICENSE): one socket a window
// (a Wayfarer is one window a process); an agent let in by a plain Allow or Don't allow once a connection, or unasked on a
// window nobody is at, where Passenger also has Enable MCP Server, Always for a folder and the questions before each tool;
// what the status bar says of agents is its line's text; the screenshot's agent and the inspector's refusals cut.
using System.Net.Sockets;
using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>Agents in the window: its own socket, open to them from its start (<c>--no-mcp</c> aside), on which an agent
/// works once the person's Allow lets it in when its first call comes, or at once where nobody is at the window; the
/// person's leave before it opens another folder here; and the status line's word on who is on the window.</summary>
public sealed partial class EditorWindow
{
    private readonly List<string> agentWork = [];

    /// <summary>The questions agents' calls wait on, as the status line says them, while the person is asked.</summary>
    private readonly List<string> agentQuestions = [];

    /// <summary>The questions' dialogs, as <see cref="agentQuestions"/> words them.</summary>
    private readonly List<Window> agentDialogs = [];

    /// <summary>The questions taken away as the window left the folder they were asked in, which close answering so.</summary>
    private readonly HashSet<Window> leftBehind = [];

    private AgentSocket? agentSocket;
    private int agents;

    /// <summary>Whether this window may let agents in at all; <c>--no-mcp</c> says never. Set before it is shown.</summary>
    public bool AgentsAllowed { get; set; } = true;

    /// <summary>Whether nobody is at the window to ask: the headless window an agent's <c>--mcp-attach</c> starts for the
    /// tests, which lets in its agents unasked. Set before it is shown.</summary>
    public bool AgentsUnattended { get; set; }

    /// <summary>Whether an agent is let in without asking: nobody is at the window.</summary>
    public bool LetsAgentsIn => AgentsUnattended;

    /// <summary>How long an agent's call waits for the person to answer a question it asks (whether it may work in the
    /// window, open a folder), after which the call says nobody answered and a later one asks again.</summary>
    public TimeSpan AgentAnswerLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The socket agents reach this window through, else null.</summary>
    public string? AgentSocketPath => agentSocket?.Path;

    /// <summary>The folder open, as agents find the window by it: canonical, else null.</summary>
    public string? Folder => Session is { } session ? PathNames.Canonical(session.Root) : null;

    /// <summary>The questions an agent's call waits on now, for a test to answer.</summary>
    public IReadOnlyList<Window> AgentQuestions => agentDialogs;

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

    /// <summary>What the status line says of agents on the window, or null while it says nothing of them.</summary>
    public string? AgentStatus { get; private set; }

    private void AddAgents()
    {
        Opened += (_, _) => ListenForAgents();
        Closed += (_, _) => ShutAgentsOut();
    }

    /// <summary>Stops listening for agents, its socket taken away: as the window closes, and before a headless window
    /// closes, whose session may take longer to end than its starter waits.</summary>
    internal void ShutAgentsOut()
    {
        agentSocket?.Dispose();
        agentSocket = null;
    }

    /// <summary>Opens the window's socket to agents once it is shown, unless it lets none in.</summary>
    private void ListenForAgents()
    {
        if (!AgentsAllowed || agentSocket is not null)
        {
            return;
        }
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

    /// <summary>The window leaves its folder for <paramref name="folder"/> (none when it closes it): every question an
    /// agent's call waits on goes, the call refused saying so (<see cref="Admission.FolderChanged"/>), so an answer only
    /// ever allows what it named where it named it; the agents let in on the folder it leaves are shut out, each asked again
    /// at its next call, unless nobody is at the window; the agent whose own open it is (<paramref name="opener"/>, passed
    /// with that open alone) stays. The socket's folder file names the new folder.</summary>
    private void AgentsGoTo(string? folder, AgentConnection? opener = null)
    {
        foreach (Window asking in agentDialogs.Where(d => d.IsVisible).ToList())
        {
            leftBehind.Add(asking);
            asking.Close();
        }
        agentSocket?.Moving(AgentsUnattended, opener);
        agentSocket?.Describe(folder is null ? null : PathNames.Canonical(folder));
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
    /// here has unsaved changes, which leaving the folder closes unsaved. The person saves them, or opens it themselves.</summary>
    internal string? UnsavedForAgent(string opening)
    {
        List<string> unsaved = [.. documents.Values.Where(d => d.IsModified).Select(d => Path.GetFileName(d.Path))];
        return unsaved.Count == 0 || Session is null ? null
            : $"{Plural.Of(unsaved.Count, "file")} open in {Folder} {(unsaved.Count == 1 ? "has" : "have")} unsaved changes ({string.Join(", ", unsaved.Take(5))}{(unsaved.Count > 5 ? ", …" : string.Empty)}), "
                + $"which opening {opening} would close unsaved: ask the person to save them, then open again";
    }

    /// <summary>Asks the person whether an agent may work in the window, its calls waiting: Allow or Don't allow, or no
    /// answer within <see cref="AgentAnswerLimit"/> or before <paramref name="takenAway"/> (no call waits any more, or the
    /// agent went), which takes the question away.</summary>
    internal async Task<Admission> AskToLetInAsync(string agent, CancellationToken takenAway)
    {
        UiThread.Check();
        string? folder = Folder;
        ConfirmDialog dialog = new($"Let {agent} in?",
            $"{agent} wants to work in this window{(folder is null ? string.Empty : $" on {folder}")}: read its files, ask the language servers and use the IDE as you do. "
            + "It asks again after it disconnects.", AllowAgent, DontAllowAgent)
        {
            EnterAgrees = false,
        };
        IdeErrors.Write($"Agents: {agent} asks to work in the window on {folder ?? "no folder"}");
        Admission said = await AskForAgentAsync(dialog, () => Answered(dialog.Answered), $"{agent} waits for you: let it in?", takenAway);
        IdeErrors.Write($"Agents: {agent} {(said switch
        {
            Admission.Allowed => "let in",
            Admission.NotAllowed => "not let in",
            Admission.FolderChanged => "not answered before the window left",
            _ => "not answered",
        })} on {folder ?? "no folder"}");
        return said;
    }

    /// <summary>The question's yes, which lets the agent in.</summary>
    public const string AllowAgent = "Allow";

    /// <summary>The question's no.</summary>
    public const string DontAllowAgent = "Don't Allow";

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

    private static Admission? Answered(bool? said) => said switch
    {
        true => Admission.Allowed,
        false => Admission.NotAllowed,
        null => null,
    };

    /// <summary>A question an agent's call waits on, put to the person: shown over the window with the keys left where they
    /// are and the status line saying who waits on what, until they answer (<paramref name="answered"/>, read as it closes);
    /// closing the dialog answers no, <paramref name="cancel"/> or <see cref="AgentAnswerLimit"/> takes it away unanswered,
    /// and the window leaving its folder takes it away so.</summary>
    private async Task<Admission> AskForAgentAsync(Window dialog, Func<Admission?> answered, string waiting, CancellationToken cancel)
    {
        UiThread.Check();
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
            return leftBehind.Remove(dialog) ? Admission.FolderChanged : takenAway ? Admission.Unanswered : answered() ?? Admission.NotAllowed;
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

    /// <summary>The status line's word on agents: a question one waits on first, which the person may not have seen, then
    /// what one runs, then how many are on the window; said as it changes, then left to what comes after.</summary>
    private void ShowAgents()
    {
        string? now = agentQuestions.Count > 0 ? agentQuestions[^1]
            : agentWork.Count > 0 ? $"Agent: {agentWork[^1]}"
            : agents == 0 ? null
            : agents == 1 ? "Agent connected"
            : $"{Numbers.Said(agents)} agents connected";
        if (now == AgentStatus)
        {
            return;
        }
        if (AgentStatus is { } before && StatusText == before)
        {
            StatusText = null;
        }
        AgentStatus = now;
        if (now is not null)
        {
            StatusText = now;
        }
    }
}
