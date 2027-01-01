// From Passenger 018932bc src/Passenger.App/Mcp/AgentSocket.cs, MIT (notices/Passenger/LICENSE), MainWindow adapted to
// EditorWindow: one socket a process, as each Wayfarer window is a process of its own; the window's look again for what
// the system dropped, Godot reads and the test-only line stall cut; per-connection shut-out added for the status bar's list.
// Commits 8259e5ec1 and 3c62e77db ported: Allow until Close, Allow Always and questions in the person's words; Always kept
// in settings.json by canonical folder, and never for input to the IDE's own windows. From 92c0fbf23: a call about another
// worktree is told apart once its agent is let in (WorktreeRouter), and sent on there.
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Mcp;

/// <summary>A window's socket for agents, open while the window may let them in at all (not <c>--no-mcp</c>): in <see
/// cref="McpNames.SocketFolder"/>, which only the person's own processes reach, named for the process and the window, with
/// the window's folder written beside it for <c>--mcp-attach</c> to choose by. A connection is served from the start, but
/// each of its tool calls waits until it is let in: by Enable MCP server, by the folder's Always, or by the person's Allow
/// (<see cref="AgentConnection.AdmitAsync"/>), so a process that connects learns only the build's own tool list until the
/// person says so. Closing it ends every connection.</summary>
public sealed class AgentSocket : IDisposable
{
    /// <summary>The sockets the process has opened, which number each one's name apart.</summary>
    private static int opened;

    private readonly EditorWindow window;
    private readonly Socket listener;
    private readonly CancellationTokenSource closed = new();

    /// <summary>Cancelled, and made anew, when the person shuts out the agents connected.</summary>
    private CancellationTokenSource letIn = new();

    /// <summary>The agents' connections, each with what ends its calls, closed at once when they are shut out or the
    /// window closes, so an agent's next call finds the window gone rather than sending into its end.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Socket, Served> clients = new();

    private AgentSocket(EditorWindow window, string path, Socket listener)
    {
        this.window = window;
        this.listener = listener;
        Path = path;
        // Not held: it listens for as long as the window does.
        IdeErrors.Observe(BackgroundWork.Unheld(AcceptAsync));
    }

    /// <summary>The socket's file.</summary>
    public string Path { get; }

    /// <summary>The agents currently let into the window and still connected.</summary>
    public IReadOnlyList<AgentConnection> AdmittedAgents() =>
        [.. clients.Values.Where(s => s.Connection.Admitted).Select(s => s.Connection)];

    /// <summary>Listens for the window's agents, or throws saying why it cannot.</summary>
    public static AgentSocket Open(EditorWindow window)
    {
        // The folder is the user's alone: nobody else reaches the IDE through it.
        string folder = McpHost.OwnSocketFolder();
        McpHost.RemoveStale();
        string path = System.IO.Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{Interlocked.Increment(ref opened)}.sock"));
        // Only a dead Wayfarer that had this process's number leaves one by this name.
        File.Delete(path);
        Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(4);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
        McpHost.LetGoAtExit();
        return new AgentSocket(window, path, listener);
    }

    /// <summary>Writes the window's open folder beside the socket, as it opens and changes: whole, so an agent choosing a
    /// window by its folder never reads half of one (<see cref="McpHost.WindowFolder"/>).</summary>
    public void Describe(string? folder)
    {
        try
        {
            AtomicFile.Write(McpHost.FolderFile(Path), System.Text.Encoding.UTF8.GetBytes(folder ?? string.Empty));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Unnamed, the window is still reached: only no longer chosen for its folder.
        }
    }

    /// <summary>Ends every agent's connection to the window; each is asked to be let in again at its next call.</summary>
    public void ShutOut()
    {
        Interlocked.Exchange(ref letIn, new CancellationTokenSource()).Cancel();
        Hangup();
    }

    /// <summary>Ends one agent's connection to the window; it is asked to be let in again at its next call unless agents
    /// join unasked.</summary>
    public void ShutOut(AgentConnection connection)
    {
        foreach ((Socket client, Served served) in clients)
        {
            if (served.Connection != connection)
            {
                continue;
            }
            try
            {
                served.Gone.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Its connection ended as it was shut out.
            }
            Hangup(client);
        }
    }

    /// <summary>The window leaves its folder for another, or none: the agents let in on the one it leaves are shut out,
    /// each asked to be let in again at its next call, unless <paramref name="staying"/> (the window lets agents in unasked
    /// where it goes); the agent whose own open moves it (<paramref name="opener"/>) goes with it. Those kept are asked
    /// again before their first use of each tool there. UI thread only.</summary>
    public void Moving(bool staying, AgentConnection? opener)
    {
        UiThread.Check();
        foreach ((Socket client, Served served) in clients)
        {
            if (staying || served.Connection == opener)
            {
                served.Connection.Moved();
                continue;
            }
            try
            {
                // At once, so a call of the folder left that has yet to run does nothing in the one opened.
                served.Gone.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Its connection ended as it was shut out.
            }
            Hangup(client);
        }
    }

    public void Dispose()
    {
        if (closed.IsCancellationRequested)
        {
            return;
        }
        closed.Cancel();
        listener.Dispose();
        Hangup();
        File.Delete(Path);
        File.Delete(McpHost.FolderFile(Path));
    }

    private void Hangup()
    {
        foreach (Socket client in clients.Keys)
        {
            Hangup(client);
        }
    }

    private static void Hangup(Socket client)
    {
        try
        {
            client.Shutdown(SocketShutdown.Both);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            // Gone already.
        }
    }

    private Task AcceptAsync() =>
        Accepting.EachAsync(stop => listener.AcceptAsync(stop), client => IdeErrors.Observe(ServeAsync(client)), listener.Dispose, "The agents' socket", closed.Token);

    private async Task ServeAsync(Socket client)
    {
        using CancellationTokenSource gone = CancellationTokenSource.CreateLinkedTokenSource(closed.Token, letIn.Token);
        AgentConnection connection = new(gone.Token, attached: true);
        clients[client] = new Served(connection, gone);
        try
        {
            await using NetworkStream stream = new(client, ownsSocket: true);
            // Its tools are made once a process, off the UI thread, which the first connection's would hold; nothing drawn changes.
            McpServerOptions options = await BackgroundWork.Unheld(() => McpHost.Options(window, connection));
            StreamServerTransport transport = new(stream, stream, McpNames.Server);
            await using McpServer server = McpServer.Create(new PeerTransport(transport), options);
            void Look() => IdeErrors.Observe(BackgroundWork.Unheld(() => SayTrustTakenBackAsync(server, connection)));
            EventHandler trust = (_, _) => Look();
            // A no for a folder that Wayfarer held no trust for, or that lies in a trusted one, is only kept: WorkspaceTrust hears nothing of it.
            Action<FileStamp> answered = _ => Look();
            StateDocument<TrustState>? answers = EditorApplication.State?.Trust;
            WorkspaceTrust.Changed += trust;
            if (answers is not null)
            {
                answers.Wrote += answered;
            }
            try
            {
                Task running = server.RunAsync(gone.Token);
                // The server waits out the calls still running when the agent goes, so its going is watched for here.
                await Task.WhenAny(running, transport.MessageReader.Completion);
                await gone.CancelAsync();
                await running;
            }
            finally
            {
                WorkspaceTrust.Changed -= trust;
                if (answers is not null)
                {
                    answers.Wrote -= answered;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException)
        {
        }
        finally
        {
            clients.TryRemove(client, out _);
            UiThread.Post(() => connection.Left(window));
        }
    }

    /// <summary>Tells an agent's relay that a worktree it sent calls to is trusted no longer, so what answers there ends.</summary>
    private static async Task SayTrustTakenBackAsync(McpServer server, AgentConnection connection)
    {
        if (!connection.Router.TrustTakenBack())
        {
            return;
        }
        try
        {
            await server.SendNotificationAsync(Elsewhere.TrustTakenBack, CancellationToken.None);
        }
        catch (Exception gone) when (gone is IOException or InvalidOperationException or ObjectDisposedException or McpException)
        {
            // The agent went, and what answers for it ends with its connection.
        }
    }

    /// <summary>An agent's connection as the socket serves it, and what ends its calls.</summary>
    private sealed record Served(AgentConnection Connection, CancellationTokenSource Gone);
}

/// <summary>What the person said to an agent's question: whether it may work in the window, use a tool, open a folder.</summary>
public enum Admission
{
    /// <summary>Allowed: the agent into the window, another folder opened there, or a tool already allowed beyond the call.</summary>
    Allowed,

    /// <summary>A tool allowed for the one call whose arguments its question showed, every tool at once for the agent's
    /// connection (<see cref="AgentToolDialog.AllowOnce"/>).</summary>
    AllowedOnce,

    /// <summary>A tool allowed for any agent in the window until it closes or leaves its folder (<see cref="AgentToolDialog.AllowUntilClose"/>).</summary>
    AllowedUntilClose,

    /// <summary>A tool allowed for any agent in the folder for good (<see cref="AgentToolDialog.AllowAlways"/>), kept in the
    /// person's settings (<see cref="AllowedAgentTool"/>).</summary>
    AllowedAlways,

    NotAllowed,

    /// <summary>Nobody answered within the window's limit, or every call waiting for the answer went first.</summary>
    Unanswered,

    /// <summary>The window left the folder it was asked in (it opened another, or closed it) before the person answered.</summary>
    FolderChanged,
}

/// <summary>One agent's connection: its calls end when it does; on a person's window (attached) it is let in before its
/// first call goes on, and a call of a tool that changes something waits for the person to allow it, once, until
/// the window closes or always, or every tool at once at the agent's request, each question waited for at most the window's
/// <see cref="EditorWindow.AgentAnswerLimit"/>. UI thread only, but for <see cref="Gone"/>.</summary>
public sealed class AgentConnection(CancellationToken gone, bool attached)
{
    /// <summary>A snapshot of the workspace generation a call or question was bound to, so a folder switch invalidates it.</summary>
    internal readonly record struct WorkspaceMark(long Window, long Connection, string? Folder);

    /// <summary>What every tool at once is asked, allowed and denied under for the session (request_full_access).</summary>
    private const string EveryTool = McpTools.RequestFullAccess;

    /// <summary>Whether the person allowed every tool at once for this agent (request_full_access's Allow Once), which holds
    /// until it goes or the window opens another folder.</summary>
    private bool everyToolAllowed;

    /// <summary>Whether the person denied every tool at once, which holds as long as an allowance would: a later request
    /// is refused unasked, each tool still asking at its call.</summary>
    private bool everyToolDenied;

    /// <summary>Increases on every <see cref="Moved"/>, invalidating calls and queued answers from the previous folder.</summary>
    private long generation;

    /// <summary>Per-call cancellation sources for non-open calls bound to the current folder, cancelled by <see cref="Moved"/>.</summary>
    private readonly HashSet<CancellationTokenSource> inFlight = [];

    /// <summary>Each tool's question while the person is asked it, which the calls of that tool wait on.</summary>
    private readonly Dictionary<string, Asked> allowing = new(StringComparer.Ordinal);

    /// <summary>The question whether the agent may work in the window, while the person is asked it, which every call waits on.</summary>
    private Asked? asking;

    /// <summary>Records the current workspace generation on the UI thread.</summary>
    internal WorkspaceMark Mark(EditorWindow window)
    {
        UiThread.Check();
        return new(window.WorkspaceGeneration, generation, window.Folder);
    }

    /// <summary>Whether the window and connection are still at <paramref name="mark"/>.</summary>
    internal bool StillAt(EditorWindow window, WorkspaceMark mark)
    {
        UiThread.Check();
        return window.WorkspaceGeneration == mark.Window && generation == mark.Connection;
    }

    /// <summary>Creates a cancellation source linked to <paramref name="cancel"/> that <see cref="Moved"/> cancels when the
    /// window leaves the current folder.</summary>
    internal CancellationTokenSource BeginFolderCall(CancellationToken cancel)
    {
        UiThread.Check();
        CancellationTokenSource scoped = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        inFlight.Add(scoped);
        return scoped;
    }

    /// <summary>Removes and disposes a folder-scoped cancellation source once its call finishes.</summary>
    internal void EndFolderCall(CancellationTokenSource scoped)
    {
        UiThread.Check();
        inFlight.Remove(scoped);
        scoped.Dispose();
    }

    /// <summary>Cancelled when the agent goes, or the window stops letting agents in.</summary>
    public CancellationToken Gone { get; } = gone;

    /// <summary>A person's window, rather than the agent's own IDE.</summary>
    public bool Attached { get; } = attached;

    /// <summary>Which of its calls name places in another worktree, and whose.</summary>
    internal WorktreeRouter Router { get; } = new(static folder => KeptTrust.Declines(folder) != false);

    /// <summary>What answers for other worktrees of the open folder's repository, for an agent's own Wayfarer; null for a
    /// window's connection, whose relay sends the calls on.</summary>
    internal WorktreeWayfarers? Worktrees { get; init; }

    private int running;

    /// <summary>The calls an agent's own Wayfarer serves now, one its agent gave up among them until its tool lets go.</summary>
    internal int CallsRunning => Volatile.Read(ref running);

    /// <summary>Counts a call among <see cref="CallsRunning"/> until what this gives is disposed.</summary>
    internal IDisposable CallRuns()
    {
        Interlocked.Increment(ref running);
        return new Running(this);
    }

    private sealed class Running(AgentConnection connection) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref connection.running);
    }

    /// <summary>The agent as its client names itself (initialize's clientInfo: its title, else its name), once it has
    /// called a tool.</summary>
    public string Agent { get; private set; } = "An agent";

    /// <summary>Let into the window, and so counted in its status bar until it goes.</summary>
    public bool Admitted { get; private set; }

    /// <summary>Takes the agent's name from its client's own words.</summary>
    internal void Named(Implementation? client) => Agent = NameOf(client);

    /// <summary>The longest an agent's name is shown, past the names agents have, short of a sentence of its own.</summary>
    private const int LongestName = 40;

    /// <summary>An agent's name as its client gives it (initialize's clientInfo: its title, else its name), as a person can
    /// be shown it: the client chooses it, so what breaks a line or hides is escaped and a long one is cut, and it cannot
    /// pass for the words of the question it stands in.</summary>
    internal static string NameOf(Implementation? client) =>
        client is not null && (client.Title is { Length: > 0 } title ? title : client.Name) is { Length: > 0 } name ? Shortened(name.Trim()) : "An agent";

    private static string Shortened(string name)
    {
        string shown = AskedArguments.Escaped(name.Length > LongestName ? name[..LongestName] : name);
        return shown.Length == 0 ? "An agent" : name.Length > LongestName || shown.Length > LongestName ? $"{shown[..Math.Min(shown.Length, LongestName)]}…" : shown;
    }

    /// <summary>Lets the agent into a person's window before its call goes on, or says why not: at once while Enable
    /// MCP server is on, the folder's Always holds or nobody is at the window; else the person is asked, once for every
    /// call waiting, for at most the window's limit, the question going away unanswered once none waits. A no, or no
    /// answer, is the call's answer, and a later call asks again.</summary>
    internal async Task<string?> AdmitAsync(EditorWindow window, AgentCall? call, CancellationToken cancel)
    {
        UiThread.Check();
        if (!Attached || Admitted)
        {
            return null;
        }
        if (window.LetsAgentsIn)
        {
            Admit(window);
            return null;
        }
        if (asking is null)
        {
            WorkspaceMark mark = Mark(window);
            CancellationTokenSource takenAway = CancellationTokenSource.CreateLinkedTokenSource(Gone);
            asking = new(window.AskToLetInAsync(Agent, takenAway.Token), takenAway, mark);
        }
        Asked asked = asking;
        asked.Waiting++;
        call?.Waits($"Waiting for the person at {Where(window)} to let {Agent} in (at most {Limit(window)})");
        Admission said;
        try
        {
            said = await asked.Answer.WaitAsync(cancel);
        }
        finally
        {
            call?.Waited(asked.Answer.IsCompletedSuccessfully ? asked.Answer.Result.ToString() : "given up");
            // The last call waiting gives the question up: it closes unanswered, and the next call asks again.
            if (asked.Waiting == 1 && !asked.Answer.IsCompleted)
            {
                asked.Cancel();
            }
            if (asking == asked && (asked.Waiting == 1 || asked.Answer.IsCompleted))
            {
                asking = null;
            }
            asked.WaiterLeft();
        }
        if (!StillAt(window, asked.Mark))
        {
            return FolderChanged(asked.Folder);
        }
        if (said == Admission.Allowed)
        {
            Admit(window);
            return null;
        }
        return said switch
        {
            Admission.NotAllowed => $"The person at {Where(window)} did not let {Agent} work there. Ask them, or do without it; a later call asks them again.",
            Admission.FolderChanged => FolderChanged(asked.Folder),
            _ => $"Nobody at {Where(window)} answered within {Limit(window)} whether {Agent} may work there. A later call asks again.",
        };
    }

    /// <summary>The window as an answer names it.</summary>
    internal static string Where(EditorWindow window) => window.Folder is { } folder ? $"the {Product.Name} window on {folder}" : $"the {Product.Name} window";

    /// <summary>The window's limit on a question, as an answer says it.</summary>
    internal static string Limit(EditorWindow window) => Durations.Said(window.AgentAnswerLimit);

    /// <summary>Why a call asked about a folder the window has left did nothing.</summary>
    internal static string FolderChanged(string? left) => Refusals.FolderChanged(left);

    /// <summary>The window opened another folder and the agent stays let in (its own open, or agents let in unasked there):
    /// every tool at once, allowed or denied for this agent in the one it left, is asked for again; the window forgets those
    /// it allowed until it closes itself.</summary>
    internal void Moved()
    {
        UiThread.Check();
        generation++;
        everyToolAllowed = false;
        everyToolDenied = false;
        foreach (CancellationTokenSource scoped in inFlight.ToList())
        {
            scoped.Cancel();
        }
        asking?.Cancel();
        foreach (Asked waiting in allowing.Values.ToList())
        {
            waiting.Cancel();
        }
    }

    /// <summary>Something of the agent's session that ends as it goes, on the UI thread.</summary>
    internal void WhenLeft(Action ending) => leaving.Add(ending);

    private readonly List<Action> leaving = [];

    /// <summary>The connection ended: the window stops counting it.</summary>
    internal void Left(EditorWindow window)
    {
        UiThread.Check();
        foreach (Action ending in leaving)
        {
            ending();
        }
        leaving.Clear();
        if (Admitted)
        {
            Admitted = false;
            window.Agents--;
        }
    }

    /// <summary>Whether the person lets this call of a tool go on, or why not: asked each time unless they allowed the tool, or
    /// every tool, beyond one call, an app_ tool's input to Wayfarer's own windows apart from an app's; never where nobody
    /// is at the window (<see cref="EditorWindow.AgentsUnattended"/>), as <see cref="AnswerAsync"/> asks.</summary>
    internal async Task<string?> AllowAsync(EditorWindow window, Tool tool, IDictionary<string, JsonElement>? arguments, AgentCall? call, CancellationToken cancel)
    {
        UiThread.Check();
        if (window.AgentsUnattended)
        {
            return null;
        }
        bool own = OnOwnWindows(tool.Name, arguments);
        string key = own ? tool.Name + OwnWindowsKey : tool.Name;
        string named = own ? $"{tool.Name} in {Product.Name}'s own windows (app {WayfarerTools.OwnWindows})" : tool.Name;
        (Admission said, string? folder) = await AnswerAsync(window, key, named, takenAway => window.AllowAgentAsync(Agent, key, tool.Name, own,
            [.. (arguments ?? new Dictionary<string, JsonElement>()).Select(a => (a.Key, Shown(a.Value)))], takenAway), call, cancel);
        return said switch
        {
            Admission.Allowed or Admission.AllowedOnce or Admission.AllowedUntilClose or Admission.AllowedAlways => null,
            Admission.NotAllowed => $"The person at {Where(window)} did not allow {named}. Ask them, or do without it; a later call asks them again.",
            Admission.FolderChanged => FolderChanged(folder),
            _ => $"Nobody at {Where(window)} answered within {Limit(window)} whether {Agent} may use {named}. A later call asks again.",
        };
    }

    /// <summary>What a request for every tool answers on the agent's own IDE, which asks nobody.</summary>
    public static string NothingAsks => $"Nothing asks here: this {Product.Name} is the agent's own (--mcp), whose every tool goes on without a question.";

    /// <summary>Whether the person lets every tool that changes something go on unasked (request_full_access): for this agent,
    /// any agent until the window closes, or always, in words for the agent, with whether they refuse; asked once, the tools'
    /// own questions waiting then taken away as allowed; a Deny refuses this agent's later requests unasked until it goes,
    /// each tool still asking at its call. Nothing asks on the agent's own IDE or a window nobody is at.</summary>
    internal Task<(string Said, bool Refused)> AllowEveryToolAsync(EditorWindow window, AgentCall? call, CancellationToken cancel) =>
        AllowEveryToolAsync(window, [.. McpHost.Tools.Select(t => t.ProtocolTool).Where(ConnectedTool.Asks).Select(t => t.Name).Order(StringComparer.Ordinal)], call, cancel);

    /// <summary>As <see cref="AllowEveryToolAsync(EditorWindow, AgentCall?, CancellationToken)"/> for a given list of tools
    /// that ask per call. When <paramref name="asks"/> is empty, answers without asking that no tool in this build requires
    /// further permission.</summary>
    internal async Task<(string Said, bool Refused)> AllowEveryToolAsync(EditorWindow window, IReadOnlyList<string> asks, AgentCall? call, CancellationToken cancel)
    {
        UiThread.Check();
        if (!Attached || window.AgentsUnattended)
        {
            return (Attached ? $"Nobody is at {Where(window)} to ask: every tool goes on without a question." : NothingAsks, false);
        }
        if (asks.Count == 0)
        {
            return ($"No tool in this build of {Product.Name} requires further permission beyond being let into the window (opening another folder in their window still asks).", false);
        }
        string lasts = "until the agent disconnects or the window opens another folder";
        if (window.AllowsUntilClose(EveryTool))
        {
            return ($"Every tool is allowed already for any agent: calls go on without asking the person at {Where(window)} until the window closes or opens another folder.", false);
        }
        if (everyToolAllowed)
        {
            return ($"Every tool is allowed already: calls go on without asking the person at {Where(window)} {lasts}.", false);
        }
        if (window.AllowsAlways(EveryTool))
        {
            return ($"Every tool is allowed already for any agent in this folder: calls go on without asking the person at {Where(window)}, {OwnWindowsAsk}.", false);
        }
        if (everyToolDenied)
        {
            return ($"The person at {Where(window)} denied every tool at once, so they are not asked again {lasts}; each tool still asks them at its call.", true);
        }
        (Admission said, string? folder) = await AnswerAsync(window, EveryTool, "every tool", takenAway => window.AllowAgentEveryToolAsync(Agent, EveryTool, asks, takenAway), call, cancel);
        switch (said)
        {
            case Admission.Allowed:
                return ($"Every tool is allowed already: calls go on without asking the person at {Where(window)}. Opening another folder in their window still asks.", false);
            case Admission.AllowedOnce or Admission.AllowedUntilClose or Admission.AllowedAlways:
                everyToolAllowed |= said == Admission.AllowedOnce;
                // Each question still asked of a tool allowed now has its answer: its calls go on.
                foreach (Asked waiting in allowing.Where(a => Allows(window, a.Key)).Select(a => a.Value).ToList())
                {
                    waiting.Cancel();
                }
                string how = said switch
                {
                    Admission.AllowedAlways => $"for any agent in this folder until they take that back in Settings, {OwnWindowsAsk}",
                    Admission.AllowedUntilClose => "for any agent until the window closes or opens another folder",
                    _ => lasts,
                };
                return ($"The person at {Where(window)} allowed every tool: calls go on without asking them {how}. Opening another folder in "
                    + "their window still asks.", false);
            case Admission.NotAllowed:
                everyToolDenied = true;
                return ($"The person at {Where(window)} denied every tool at once: each tool still asks them at its call, and a later request is refused unasked {lasts}.", true);
            case Admission.FolderChanged:
                return (FolderChanged(folder), true);
            default:
                return ($"Nobody at {Where(window)} answered within {Limit(window)} whether {Agent} may use every tool. A later request asks again.", true);
        }
    }

    /// <summary>The person's answer for this call to the question <paramref name="key"/> names, put through
    /// <paramref name="ask"/> unless it, or every tool, is allowed beyond one call (<see cref="Allows"/>), with the folder it was asked in. The
    /// calls of one key wait on one question, which shows the call that asked it and goes as that one gives up, the others
    /// then asking their own; an Allow Once lets the asker alone go on, the others asking their own; one taken away as
    /// every tool was allowed lets them all go on. The window keeps an allowance beyond the call.</summary>
    private async Task<(Admission Said, string? Folder)> AnswerAsync(EditorWindow window, string key, string named, Func<CancellationToken, Task<Admission>> ask,
        AgentCall? call, CancellationToken cancel)
    {
        WorkspaceMark started = Mark(window);
        while (!Allows(window, key))
        {
            if (!StillAt(window, started))
            {
                return (Admission.FolderChanged, started.Folder);
            }
            bool asker = !allowing.TryGetValue(key, out Asked? asked);
            if (asked is null)
            {
                CancellationTokenSource takenAway = CancellationTokenSource.CreateLinkedTokenSource(Gone);
                asked = new(ask(takenAway.Token), takenAway, started);
                allowing[key] = asked;
            }
            asked.Waiting++;
            call?.Waits($"Waiting for the person at {Where(window)} to allow {Agent} to use {named} (at most {Limit(window)})");
            Admission said;
            try
            {
                said = await asked.Answer.WaitAsync(cancel);
            }
            finally
            {
                call?.Waited(asked.Answer is { IsCompletedSuccessfully: true } answer ? answer.Result.ToString() : "given up");
                // The question shows the asker's arguments, so it goes with the asker, and the calls left ask their own.
                if (asker && !asked.Answer.IsCompleted)
                {
                    asked.AskerGaveUp = true;
                    asked.Cancel();
                    Forget(key, asked);
                }
                asked.WaiterLeft();
            }
            Forget(key, asked);
            if (!StillAt(window, asked.Mark))
            {
                return (Admission.FolderChanged, asked.Folder);
            }
            switch (said)
            {
                case Admission.AllowedUntilClose or Admission.AllowedAlways:
                case Admission.AllowedOnce when asker:
                    return (said, asked.Folder);
                case Admission.AllowedOnce:
                case Admission.Unanswered when asked.AskerGaveUp || Allows(window, key):
                    continue;
                default:
                    return (said, asked.Folder);
            }
        }
        return StillAt(window, started) ? (Admission.Allowed, window.Folder) : (Admission.FolderChanged, started.Folder);
    }

    /// <summary>What a tool's key ends with where its input goes to Wayfarer's own windows, which are asked for apart.</summary>
    private static readonly string OwnWindowsKey = $" {WayfarerTools.OwnWindows}";

    private static readonly string OwnWindowsAsk = $"except for input to {Product.Name}'s own windows (app {WayfarerTools.OwnWindows}), which still asks";

    /// <summary>Whether the person allowed the tool keyed so, or every tool at once, beyond one call: every tool for this
    /// agent, or either for any agent in the window until it closes, or for good in its folder. Input to Wayfarer's own
    /// windows is never allowed for good, by every tool's allowance neither.</summary>
    private bool Allows(EditorWindow window, string key) => everyToolAllowed || window.AllowsUntilClose(key) || window.AllowsUntilClose(EveryTool)
        || !key.EndsWith(OwnWindowsKey, StringComparison.Ordinal) && (window.AllowsAlways(key) || window.AllowsAlways(EveryTool));

    /// <summary>Whether a call gives its input to Wayfarer's own windows (an app_ input tool whose app is omitted, ide,
    /// or unrecognized — never downgrading invalid or blank values to external-app consent), where it does what the
    /// person's would.</summary>
    internal static bool OnOwnWindows(string toolName, IDictionary<string, JsonElement>? arguments)
    {
        string? rawApp = null;
        if (arguments is not null && arguments.TryGetValue("app", out JsonElement app))
        {
            if (app.ValueKind == JsonValueKind.String)
            {
                rawApp = app.GetString();
            }
            else if (app.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return true;
            }
        }
        bool parsed = WayfarerTools.TryParseAppTarget(rawApp, out WayfarerTools.AppTarget target);
        if (toolName is not (McpTools.AppClick or McpTools.AppType or McpTools.AppKey or McpTools.AppScroll))
        {
            return rawApp is not null && parsed && target == WayfarerTools.AppTarget.Ide;
        }
        return !parsed || target == WayfarerTools.AppTarget.Ide;
    }

    internal static string? InvalidAppTarget(string toolName, IDictionary<string, JsonElement>? arguments)
    {
        if (toolName is not (McpTools.AppWindows or McpTools.AppTree or McpTools.AppScreenshot
            or McpTools.AppClick or McpTools.AppType or McpTools.AppKey or McpTools.AppScroll))
        {
            return null;
        }
        if (arguments is not null && arguments.TryGetValue("app", out JsonElement app) && app.ValueKind == JsonValueKind.String)
        {
            string? raw = app.GetString();
            if (!WayfarerTools.TryParseAppTarget(raw, out _))
            {
                return WayfarerTools.InvalidAppMessage(raw);
            }
        }
        return null;
    }

    private void Forget(string tool, Asked asked)
    {
        if (allowing.TryGetValue(tool, out Asked? now) && now == asked)
        {
            allowing.Remove(tool);
        }
    }

    private void Admit(EditorWindow window)
    {
        if (Admitted || Gone.IsCancellationRequested)
        {
            return;
        }
        Admitted = true;
        window.Agents++;
    }

    private static string Shown(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();

    /// <summary>A question while it is asked: its answer, what takes it away unanswered (disposed once settled and all
    /// waiters have left, so no cancellation registration leaks on <see cref="Gone"/>), the workspace generation it was
    /// asked in, and how many calls wait on it.</summary>
    private sealed class Asked
    {
        private bool settled;
        private bool disposed;

        public Asked(Task<Admission> answer, CancellationTokenSource takenAway, WorkspaceMark mark)
        {
            Answer = answer;
            TakenAway = takenAway;
            Mark = mark;
            _ = answer.ContinueWith(_ => UiThread.Post(MarkSettled), TaskScheduler.Default);
        }

        public Task<Admission> Answer { get; }

        public CancellationTokenSource TakenAway { get; }

        public WorkspaceMark Mark { get; }

        public string? Folder => Mark.Folder;

        public int Waiting { get; set; }

        /// <summary>A tool's question taken away as the call it shows gave up, which the other calls waiting ask again for.</summary>
        public bool AskerGaveUp { get; set; }

        public void Cancel()
        {
            if (!disposed)
            {
                TakenAway.Cancel();
            }
        }

        public void WaiterLeft()
        {
            Waiting--;
            TryDispose();
        }

        private void MarkSettled()
        {
            settled = true;
            TryDispose();
        }

        private void TryDispose()
        {
            if (!disposed && settled && Waiting == 0)
            {
                disposed = true;
                TakenAway.Dispose();
            }
        }
    }
}

/// <summary>A tool as one connection reaches it: its call cancelled with the connection, and on a person's window held
/// until the agent is let in, then allowed by them when it changes something (not read-only nor declared harmless),
/// and named in the status bar while it runs; told to the agent as it goes and logged (<see cref="AgentCall"/>),
/// an exception it ends with written to the IDE's log whole, its stack and what it wrapped with it.</summary>
internal sealed class ConnectedTool(McpServerTool tool, EditorWindow window, AgentConnection connection, WayfarerTools tools) : DelegatingMcpServerTool(tool)
{
    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Gone);
        Tool shown = ProtocolTool;
        await using AgentCall told = AgentCall.Begin(request.Server, connection, request.Params?.ProgressToken, shown.Name, shown.Title ?? shown.Name,
            AgentConnection.NameOf(request.Server.ClientInfo), connection.Attached ? "window" : "mcp", IdeLog.Traces);
        try
        {
            if (Misgiven(shown, request.Params?.Arguments) is { } misgiven)
            {
                told.Ended("answered an error");
                return Refused(misgiven);
            }
            CallToolResult answer = Whole(await ServeAsync(request, shown, told, call.Token), told);
            told.Ended(answer.IsError == true ? "answered an error" : "answered");
            return answer;
        }
        catch (OperationCanceledException)
        {
            told.Ended(cancellationToken.IsCancellationRequested ? "given up by the agent" : "ended as the agent went");
            throw;
        }
        catch (Exception refused) when (refused is McpException and not McpProtocolException or ArgumentException)
        {
            // Every tool's refusal in Wayfarer's words alone, where the SDK would wrap them, or hide an argument's; the log has it whole.
            told.Ended("answered an error");
            IdeErrors.Write($"An agent's {shown.Name} failed: {refused}");
            return Whole(Refused(WayfarerTools.RefusalWords(refused)), told);
        }
        catch (Exception error)
        {
            told.Ended($"failed ({error.GetType().Name})");
            // The agent hears its words alone (the SDK's answer): what threw it, and what it wrapped, are kept here.
            IdeErrors.Write($"An agent's {shown.Name} failed: {error}");
            throw;
        }
    }

    /// <summary>An answer, a refusal's too, with what it is not of said after it (<see cref="AgentCall.LeftOut"/>).</summary>
    private static CallToolResult Whole(CallToolResult answer, AgentCall told)
    {
        if (told.LeftOut is { } without)
        {
            answer.Content = [.. answer.Content, new TextContentBlock { Text = without }];
        }
        return answer;
    }

    /// <summary>A call's workspace binding and tool name, checked again at execution in <see cref="WayfarerTools"/>.</summary>
    internal sealed record ActiveCall(AgentConnection Connection, AgentConnection.WorkspaceMark Mark, string ToolName, bool ExplicitTransition);

    private async Task<CallToolResult> ServeAsync(RequestContext<CallToolRequestParams> request, Tool shown, AgentCall told, CancellationToken cancel)
    {
        bool explicitTransition = shown.Name == McpTools.Open;
        (AgentConnection.WorkspaceMark mark, CancellationTokenSource? folderCall) = await UiThread.InvokeAsync(async () =>
        {
            await window.RefreshAgentSettingsAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            AgentConnection.WorkspaceMark current = connection.Mark(window);
            return (current, explicitTransition ? null : connection.BeginFolderCall(cancel));
        });
        CancellationToken stepCancel = folderCall?.Token ?? cancel;
        try
        {
            // Read-only or not, no call goes on before the agent is let into the window, and every step checks that
            // settings, workspace generation and trust still hold.
            string? refused = await UiThread.InvokeAsync(async () =>
            {
                connection.Named(request.Server.ClientInfo);
                if (await connection.AdmitAsync(window, told, stepCancel) is { } notAdmitted)
                {
                    return notAdmitted;
                }
                await window.RefreshAgentSettingsAsync(stepCancel);
                stepCancel.ThrowIfCancellationRequested();
                return connection.StillAt(window, mark) ? null : AgentConnection.FolderChanged(mark.Folder);
            });
            // Let in, and before anything is asked of the person: a call about another worktree is not this folder's to answer.
            if (refused is null && await ElsewhereAsync(request, shown, told, mark.Folder, stepCancel) is { } elsewhere)
            {
                stepCancel.ThrowIfCancellationRequested();
                return elsewhere;
            }
            refused ??= await UiThread.InvokeAsync(async () =>
            {
                // Git may have taken a while: the settings are read again, as they were before the question.
                await window.RefreshAgentSettingsAsync(stepCancel);
                stepCancel.ThrowIfCancellationRequested();
                if (!connection.StillAt(window, mark))
                {
                    return AgentConnection.FolderChanged(mark.Folder);
                }
                // A folder not trusted runs none of its code for any agent: the person trusts it first.
                if (McpTools.Untrusted.TryGetValue(shown.Name, out string? untrusted) && window.Session is { IsTrusted: false })
                {
                    return untrusted;
                }
                // Reject invalid app targets before prompting for consent.
                if (AgentConnection.InvalidAppTarget(shown.Name, request.Params?.Arguments) is { } invalidApp)
                {
                    return invalidApp;
                }
                if (Asks(shown) && !ChangesNothing(shown, request.Params?.Arguments))
                {
                    if (await connection.AllowAsync(window, shown, request.Params?.Arguments, told, stepCancel) is { } notAllowed)
                    {
                        return notAllowed;
                    }
                    await window.RefreshAgentSettingsAsync(stepCancel);
                    stepCancel.ThrowIfCancellationRequested();
                    if (!connection.StillAt(window, mark))
                    {
                        return AgentConnection.FolderChanged(mark.Folder);
                    }
                    if (McpTools.Untrusted.TryGetValue(shown.Name, out string? untrustedAfter) && window.Session is { IsTrusted: false })
                    {
                        return untrustedAfter;
                    }
                }
                return null;
            });
            if (refused is not null)
            {
                stepCancel.ThrowIfCancellationRequested();
                return Refused(refused);
            }
            told.Logged("working");
            // The tools are every connection's (McpHost.Tools): the call reaches this one's.
            McpHost.Serving.Value = tools;
            McpHost.CurrentCall.Value = new ActiveCall(connection, mark, shown.Name, explicitTransition);
            if (shown.Annotations is { ReadOnlyHint: true })
            {
                return await base.InvokeAsync(request, stepCancel);
            }
            string title = ToolsInWords.Titled(shown.Name) ?? shown.Title ?? shown.Name;
            UiThread.Post(() => window.AgentWorkStarted(title));
            try
            {
                return await base.InvokeAsync(request, stepCancel);
            }
            finally
            {
                UiThread.Post(() => window.AgentWorkEnded(title));
            }
        }
        catch (OperationCanceledException) when (folderCall is { IsCancellationRequested: true } && !cancel.IsCancellationRequested)
        {
            return Refused(AgentConnection.FolderChanged(mark.Folder));
        }
        finally
        {
            McpHost.CurrentCall.Value = null;
            if (folderCall is not null)
            {
                UiThread.Post(() => connection.EndFolderCall(folderCall));
            }
        }
    }

    /// <summary>The answer to a call that names places in another worktree of the open <paramref name="folder"/>'s repository
    /// (<see cref="WorktreeRouter"/>): from the person's window or what else answers there for an agent's own Wayfarer, and from a window where the call
    /// goes on, which its relay sends there; null for a call this window answers, its paths in full where it was sent here
    /// for its worktree.</summary>
    private async Task<CallToolResult?> ElsewhereAsync(RequestContext<CallToolRequestParams> request, Tool shown, AgentCall told, string? folder, CancellationToken cancel)
    {
        WorktreeRouter router = connection.Router;
        if (request.Params is not { } call || !WorktreeRouter.Asks(call) && !router.Sends)
        {
            return null;
        }
        bool asks = connection.Attached && !await UiThread.InvokeAsync(() => window.AgentsUnattended);
        // What the leave given below stands on, read before it is.
        int leave = connection.Worktrees?.Stands ?? 0;
        if (await router.RouteAsync(shown, call, folder, static worktree => BackgroundWork.Unheld(() => ShutWindow.WhyShut(worktree)), asks, cancel) is { } routed)
        {
            told.Logged($"names a place in {routed.There?.Worktree ?? "no worktree answered about"}");
            return routed.There is not { } there ? Refused(routed.Refused)
                : connection.Attached ? there.Said(routed.Refused)
                : connection.Worktrees is { } worktrees ? await worktrees.CallAsync(there, Refused(routed.Refused), leave, null, call, request.Server, told, null, cancel)
                : Refused(routed.Refused);
        }
        told.NamesInFull = Elsewhere.MarkOf(call) is not null;
        if (folder is not null && router.OpenFolderAlone(shown, call, folder))
        {
            told.LeftOut = $"This is about {folder}, the open folder, and not another worktree of its repository. {McpTools.HowToName(shown)}";
        }
        return null;
    }

    /// <summary>The answer that refuses a call, in Wayfarer's words to the agent.</summary>
    internal static CallToolResult Refused(string why) => new() { IsError = true, Content = [new TextContentBlock { Text = why }] };

    /// <summary>Whether a tool's calls on a person's window wait for them to allow it: it may change something, being neither
    /// read-only nor declared harmless.</summary>
    internal static bool Asks(Tool tool) => tool.Annotations is not ({ ReadOnlyHint: true } or { DestructiveHint: false });

    /// <summary>Whether a call of a tool that may change something changes nothing by what it is given, and so asks nobody:
    /// ide_action of an action a tool does, which it refuses (<see cref="McpTools.Covered"/>).</summary>
    internal static bool ChangesNothing(Tool tool, IDictionary<string, JsonElement>? arguments) =>
        tool.Name == McpTools.IdeAction && arguments is not null && arguments.TryGetValue("action", out JsonElement action)
        && action.ValueKind == JsonValueKind.String && McpTools.Covered.ContainsKey(AppActions.Now(action.GetString()!));

    /// <summary>What is wrong with a call's arguments by its tool's schema (a parameter it lacks, a required one missing, a
    /// value of another type), with every parameter it takes, else null: the SDK answers each with no word of which.</summary>
    private static string? Misgiven(Tool tool, IDictionary<string, JsonElement>? arguments)
    {
        JsonElement schema = tool.InputSchema;
        List<(string Name, string Type)> parameters = [];
        if (JsonMembers.Object(schema, "properties") is { } properties)
        {
            parameters.AddRange(properties.EnumerateObject().Select(p => (p.Name, JsonMembers.Text(p.Value, "type") ?? "any")));
        }
        HashSet<string> required = [.. JsonMembers.Texts(schema, "required")];
        List<string> wrong = [];
        foreach ((string name, JsonElement value) in arguments ?? new Dictionary<string, JsonElement>())
        {
            if (parameters.FindIndex(p => p.Name == name) is int at and >= 0)
            {
                if (!Fits(value, parameters[at].Type))
                {
                    wrong.Add($"takes {(parameters[at].Type is "integer" or "array" or "object" ? "an" : "a")} {parameters[at].Type} as {name}, not {value.GetRawText()}");
                }
            }
            else
            {
                wrong.Add($"has no parameter {name}");
            }
        }
        wrong.AddRange(parameters.Where(p => required.Contains(p.Name) && arguments?.ContainsKey(p.Name) != true).Select(p => $"needs {p.Name}"));
        return wrong.Count == 0 ? null
            : $"{tool.Name} {string.Join(", and ", wrong)}. Its parameters: {(parameters.Count == 0 ? "none" : string.Join(", ", parameters.Select(p => $"{p.Name} ({p.Type}{(required.Contains(p.Name) ? ", required" : string.Empty)})")))}";

        // A number written as a string passes, as the SDK reads one so; null is the SDK's to judge.
        static bool Fits(JsonElement value, string type) => value.ValueKind == JsonValueKind.Null || type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number ? value.TryGetInt64(out _)
                : value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            "number" => value.ValueKind == JsonValueKind.Number
                || value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "array" => value.ValueKind == JsonValueKind.Array,
            "object" => value.ValueKind == JsonValueKind.Object,
            _ => true,
        };
    }
}
