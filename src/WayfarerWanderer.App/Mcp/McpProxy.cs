// From Passenger 018932bc src/Passenger.App/Mcp/McpProxy.cs, MIT (notices/Passenger/LICENSE): adapted for Wayfarer
// (InstalledApp for one-window starts and AppImage-safe update follow; Main's waits block on its own thread).
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary><c>--mcp-attach [PID] [FOLDER]</c>: the agent's server for its whole session, standing in for a person's
/// window. It answers initialize and tools/list itself, from the build's own tools (<see cref="McpHost.ToolMethods"/>),
/// and joins a window only when a tool is called: the innermost whose folder holds FOLDER (else the agent's working
/// folder), never one on an unrelated folder; with a PID, that process's window alone. With no window to join it starts
/// Wayfarer on the folder (<see cref="InstalledApp"/>), and waits for that folder's window, which asks the person to let the
/// agent in. A window that closes, or that opens another folder than the one it was joined on (but by the agent's own
/// open), is joined again, or another started, at the next call. On macOS and Linux an update of the app it runs from
/// has it take its own process's place from the updated app (<see cref="Follow"/>), its agent none the wiser.</summary>
public sealed partial class McpProxy
{
    /// <summary>Whether an agent's --mcp-attach started this Wayfarer, to open a folder for it: its window leaves the first
    /// start's question to the person's next start.</summary>
    public static bool StartedForAgent { get; private set; }

    /// <summary>Whether <see cref="McpNames.StartVariable"/> says headless: the test run's, whose starts show no window.</summary>
    public static bool StartsHeadless => Environment.GetEnvironmentVariable(McpNames.StartVariable) == "headless";

    /// <summary>The session this relay goes on with, handed over by the one whose process it took
    /// (<see cref="McpNames.RelaySessionVariable"/>).</summary>
    private static RelaySession? followed;

    /// <summary>How long joining may take, including old connection cleanup, opening a window and initialization.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2);

    /// <summary>How long a call's failure waits for its connection's end to be told, as the thread pool may run it late on a
    /// busy machine; only a failure that is no such end waits it out.</summary>
    private static readonly TimeSpan EndingLimit = TimeSpan.FromSeconds(5);

    private readonly int? processId;
    private readonly string here;
    private readonly SemaphoreSlim joining = new(1, 1);
    private McpClient? joined;

    /// <summary>The calls on the window that the agent asked progress of, by the token the window tells it under.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ProgressToken, AgentCall> told = new();

    /// <summary>The socket <see cref="joined"/> talks over.</summary>
    private Socket? joinedSocket;

    /// <summary>The joined window's socket file, beside which it writes its folder.</summary>
    private string? joinedPath;

    /// <summary>The folder the joined window had open as it was joined, or as the agent's own open left it: the agent's to
    /// work in there, and no other the person opens in that window.</summary>
    private string? joinedOn;

    /// <summary>The agent's own opens under way on the joined window, which move it on purpose.</summary>
    private int opening;

    /// <summary>The system's request to end the process (SIGTERM), taken as the relay's own for as long as the process lives,
    /// never let go as <see cref="Run"/> returns, so one that comes as it ends changes nothing of how it ends.</summary>
    private static PosixSignalRegistration? endSignal;

    /// <summary>The headless Wayfarer a call started (<see cref="McpNames.StartVariable"/>), which ends with this one.</summary>
    private Process? headless;

    /// <summary>The relay transport serving this proxy's agent, used to guard forwarding while freezing for an update.</summary>
    private RelayTransport? agentTransport;

    /// <summary>Whether this proxy resumed from an in-place update handoff.</summary>
    private readonly bool resumedFromUpdate;

    /// <summary>How many windows a join by folder picks, each found to have opened another folder by its handshake's end,
    /// before the call is refused.</summary>
    internal const int JoinTries = 3;

    /// <summary>A test's hook between a window's handshake and the second read of its folder (the window's socket and the
    /// attempt, from 1), where a window that opens another folder in that moment is made to.</summary>
    internal Func<string, int, Task>? Handshaken { get; init; }

    /// <summary>The folder the joined window had open as it was joined (<see cref="joinedOn"/>), for a test.</summary>
    internal string? JoinedOn => joinedOn;

    /// <summary>The joined window's socket (<see cref="joinedPath"/>), for a test.</summary>
    internal string? JoinedPath => joinedPath;

    /// <summary>A proxy for the agent working in <paramref name="here"/> (with a process named, that process's window alone),
    /// serving no agent, whose joins a test makes (<see cref="JoinForTestAsync"/>).</summary>
    internal static McpProxy ForTest(int? processId, string here, Func<string, int, Task>? handshaken) => new(processId, here) { Handshaken = handshaken };

    /// <summary>Joins as an agent's first call would, for a test.</summary>
    internal async Task<McpClient> JoinForTestAsync(CancellationToken cancel)
    {
        await using AgentCall call = AgentCall.Begin(null, null, null, McpTools.Workspace, $"Joining the {Product.Name} window on {here}", "test-agent", here, traced: false);
        try
        {
            return await JoinAsync(new Implementation { Name = "test-agent", Version = "1.0" }, null, call, cancel);
        }
        catch (NotJoined refused)
        {
            throw new InvalidOperationException(refused.Message, refused);
        }
    }

    /// <summary>Lets go of the window joined, as the agent's going does, for a test.</summary>
    internal void LeaveForTest() => Leave();

    private McpProxy(int? processId, string here, bool resumedFromUpdate = false)
    {
        this.processId = processId;
        this.here = here;
        this.resumedFromUpdate = resumedFromUpdate;
    }

    /// <summary>Fails a start whose <see cref="McpNames.StartVariable"/> or <see cref="McpNames.StartedForVariable"/> is not
    /// one this build knows, as a malformed flag does; the second is read into <see cref="StartedForAgent"/> and taken out,
    /// so nothing the process runs inherits it.</summary>
    public static void CheckVariables() => CheckVariables(acceptRelaySession: false);

    /// <summary>As <see cref="CheckVariables()"/>, and when <paramref name="acceptRelaySession"/> is true
    /// (<c>--mcp-attach</c>), also validates and loads the PID-bound relay session file from the user-owned socket
    /// directory.</summary>
    public static void CheckVariables(bool acceptRelaySession)
    {
        if (Environment.GetEnvironmentVariable(McpNames.StartVariable) is { Length: > 0 } how && how != "headless")
        {
            throw new FormatException($"{McpNames.StartVariable} takes headless (the test run's), not '{how}'");
        }
        StartedForAgent = false;
        followed = null;
        if (Environment.GetEnvironmentVariable(McpNames.StartedForVariable) is { Length: > 0 } started)
        {
            if (started != "agent")
            {
                throw new FormatException($"{McpNames.StartedForVariable} takes agent (a {Product.Name} an agent's --mcp-attach started), not '{started}'");
            }
            StartedForAgent = true;
            OwnEnvironment.Set(McpNames.StartedForVariable, null);
        }
        if (acceptRelaySession && Environment.GetEnvironmentVariable(McpNames.RelaySessionVariable) is { Length: > 0 } session)
        {
            OwnEnvironment.Set(McpNames.RelaySessionVariable, null);
            try
            {
                string? sockets = McpHost.FoundSocketFolder();
                string expected = sockets is not null ? SessionFile(sockets, Environment.ProcessId) : string.Empty;
                if (sockets is null || !PathNames.Same(Path.GetFullPath(session), Path.GetFullPath(expected)))
                {
                    throw new FormatException($"{McpNames.RelaySessionVariable} must name this process's session file inside the private socket directory");
                }
                FileInfo info = new(expected);
                if (!info.Exists || info.LinkTarget is not null)
                {
                    throw new FormatException($"{McpNames.RelaySessionVariable} is missing or is a symbolic link");
                }
                if (!OperatingSystem.IsWindows())
                {
                    UnixFileMode mode = File.GetUnixFileMode(expected);
                    if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                    {
                        throw new FormatException($"{McpNames.RelaySessionVariable} is readable or writable by others");
                    }
                }
                if (info.Length > 1024 * 1024)
                {
                    throw new FormatException($"{McpNames.RelaySessionVariable} exceeds the maximum relay session size");
                }
                followed = RelaySession.Read(File.ReadAllText(expected));
                File.Delete(expected);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
            {
                throw new FormatException($"{McpNames.RelaySessionVariable} names {session}, the session of the relay before this one, which cannot be read: {error.Message}", error);
            }
        }
    }

    /// <summary>Serves the agent on standard input and output until it goes, then lets go of the window it joined; told to
    /// follow an update of the app, the process becomes the updated app's relay instead (<see cref="Follow"/>).</summary>
    public static int Run(int? processId, string? folder)
    {
        Stream input = Console.OpenStandardInput();
        // Standard output is the protocol's alone (what else writes there goes to the log, said as written to the standard
        // output), and standard error the agent may never read: the console goes to the log.
        Stream output = IdeLog.TakeForProtocol();
        string here = PathNames.Canonical(folder ?? Environment.CurrentDirectory);
        RelaySession? carried = followed;
        followed = null;
        if (carried is not null && McpHost.FoundSocketFolder() is { } sockets)
        {
            try { File.Delete(HeldFile(sockets, Environment.ProcessId)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        // Register the SIGTERM handler BEFORE publishing .relay so an updater never hits the default handler.
        TaskCompletionSource terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource following = new(TaskCreationOptions.RunContinuationsAsynchronously);
        endSignal ??= SystemEnd.Take(() => terminated.TrySetResult(), LeaveLimit + SystemEnd.Limit, kept: () =>
        {
            // Following an update already, it ends within the limit: the follow has no end of its own to wait for.
            if (following.Task.IsCompleted)
            {
                return false;
            }
            // Told to follow an update of the app (FollowOrder): the process goes on, as the relay from the updated app.
            if (!OperatingSystem.IsWindows() && FollowOrder() is not null)
            {
                following.TrySetResult();
                return true;
            }
            // Ends as its input's end does, bounded at each step: a limit over them all could cut the last of them short.
            terminated.TrySetResult();
            return true;
        });
        string? announced = Announce(here);
        try
        {
            McpProxy proxy = new(processId, here, resumedFromUpdate: carried is not null);
            ToolList tools = [];
            foreach (McpServerTool tool in McpHost.ToolsOf(attached: true))
            {
                // Never called: each call goes on to the window's own tool of the name.
                tools.Add(new ForwardedTool(tool, proxy));
            }
            McpServerOptions options = new()
            {
                ServerInfo = McpHost.ServerInfo,
                ServerInstructions = McpHost.Instructions(attached: true),
                ToolCollection = tools,
            };
            using CancellationTokenSource gone = new();
            RelayTransport transport = new(input, output, carried);
            proxy.agentTransport = transport;
            if (carried is not null && carried.Tools != ToolsListed())
            {
                int notified = 0;
                transport.Resumed += () =>
                {
                    if (Interlocked.Exchange(ref notified, 1) == 0)
                    {
                        tools.Relisted();
                    }
                };
            }
            McpServer server = McpServer.Create(new PeerTransport(transport), options);
            Task running = server.RunAsync(gone.Token);
            // Main's thread, which serves nothing itself and has no synchronization context, waits here until the agent goes.
            Task.WhenAny(running, transport.MessageReader.Completion, terminated.Task, following.Task).GetAwaiter().GetResult();
            if (following.Task.IsCompleted)
            {
                // Comes back only where the process could not be taken over.
                proxy.Follow(server, transport);
            }
            else if (terminated.Task.IsCompleted)
            {
                SayWhyEnded();
            }
            gone.Cancel();
            proxy.Leave();
            // The process ends as Main returns: the server, cut short by the agent's going, has SystemEnd.Limit to end first.
            Task.WhenAny(running, Task.Delay(SystemEnd.Limit)).GetAwaiter().GetResult();
            // What the agent's going cut short.
            _ = running.Exception;
            IdeLog.Flush();
            return 0;
        }
        finally
        {
            if (announced is not null)
            {
                try { File.Delete(announced); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>The file in a socket folder that says a process is an agent's relay, and the folder it works in, so an update
    /// of the app it runs from finds it, whether or not it joined a window.</summary>
    internal static string RelayFile(string sockets, int processId) => Path.Combine(sockets, string.Create(CultureInfo.InvariantCulture, $"{processId}.relay"));

    /// <summary>The file in a socket folder in which an update says why it ends a relay, which the relay passes on to its agent.</summary>
    internal static string EndingFile(string sockets, int processId) => Path.Combine(sockets, string.Create(CultureInfo.InvariantCulture, $"{processId}.ending"));

    private static string? Announce(string here)
    {
        try
        {
            string file = RelayFile(McpHost.OwnSocketFolder(), Environment.ProcessId);
            AtomicFile.Write(file, Encoding.UTF8.GetBytes(here));
            return file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Agents: this relay cannot say it is one, so an update of {Product.Name} waits for it to end: {error.Message}");
            return null;
        }
    }

    /// <summary>The folder a running relay works in, as its <see cref="RelayFile"/> says, or null for a process that is no
    /// relay: one with no such file, or started after its file was written (a dead relay's id taken again).</summary>
    internal static string? RelayAt(int processId)
    {
        if (McpHost.FoundSocketFolder() is not { } sockets)
        {
            return null;
        }
        string file = RelayFile(sockets, processId);
        try
        {
            string folder = File.ReadAllText(file);
            DateTime written = File.GetLastWriteTimeUtc(file);
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime() <= written ? folder : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Tells a relay why it is about to be ended (<see cref="EndingFile"/>).</summary>
    internal static void TellEnding(int processId, string why)
    {
        if (McpHost.FoundSocketFolder() is { } sockets)
        {
            AtomicFile.Write(EndingFile(sockets, processId), Encoding.UTF8.GetBytes(why));
        }
    }

    private static void SayWhyEnded()
    {
        if (McpHost.FoundSocketFolder() is not { } sockets)
        {
            return;
        }
        string file = EndingFile(sockets, Environment.ProcessId);
        try
        {
            string why = File.ReadAllText(file);
            File.Delete(file);
            IdeErrors.Write($"Agents: this relay ends: {why}");
            using Stream error = IdeLog.GivenError();
            error.Write(Encoding.UTF8.GetBytes($"wayfarer: {why}\n"));
            error.Flush();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static string FollowFile(string sockets, int processId) => Path.Combine(sockets, string.Create(CultureInfo.InvariantCulture, $"{processId}.follow"));
    internal static string HeldFile(string sockets, int processId) => Path.Combine(sockets, string.Create(CultureInfo.InvariantCulture, $"{processId}.held"));
    internal static string SessionFile(string sockets, int processId) => Path.Combine(sockets, string.Create(CultureInfo.InvariantCulture, $"{processId}.session"));

    /// <summary>Orders a relay to follow the update this process installs: its calls wait for the updated app's windows
    /// from now on, and SIGTERM has it hand its session over and let go of the app (<see cref="Follow"/>).</summary>
    internal static void OrderFollowing(int processId)
    {
        string sockets = McpHost.OwnSocketFolder();
        File.Delete(HeldFile(sockets, processId));
        AtomicFile.Write(FollowFile(sockets, processId), Encoding.UTF8.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Whether a relay ordered to follow has let go of the app, waiting off it for the updated one.</summary>
    internal static bool LetGo(int processId) => McpHost.FoundSocketFolder() is { } sockets && File.Exists(HeldFile(sockets, processId));

    /// <summary>Takes back the order to follow: the updated app is in place, or there is no update after all.</summary>
    internal static void Unordered(int processId)
    {
        if (McpHost.FoundSocketFolder() is { } sockets)
        {
            File.Delete(FollowFile(sockets, processId));
        }
    }

    private static int? FollowOrder()
    {
        if (McpHost.FoundSocketFolder() is not { } sockets)
        {
            return null;
        }
        string order = FollowFile(sockets, Environment.ProcessId);
        try
        {
            int installing = int.Parse(File.ReadAllText(order), CultureInfo.InvariantCulture);
            if (DotnetProcesses.Runs(installing))
            {
                return installing;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OverflowException)
        {
        }
        try
        {
            File.Delete(order);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The tools a relay lists its agent, as a digest, which the relay after it compares with its own.</summary>
    internal static string ToolsListed()
    {
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (McpServerTool tool in McpHost.ToolsOf(attached: true))
        {
            digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(tool.ProtocolTool, McpJsonUtilities.DefaultOptions.GetTypeInfo(typeof(Tool))));
        }
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    private const string WaitingShell = $"""
        installing=$1 held=$2 order=$3 session=$4
        shift 4
        : > "$held"
        waited=0
        while [ -e "$order" ] && kill -0 "$installing" 2>/dev/null && [ "$waited" -lt 1200 ]; do
          sleep 0.1
          waited=$((waited + 1))
        done
        {McpNames.RelaySessionVariable}=$session
        export {McpNames.RelaySessionVariable}
        exec "$@"
        rm -f "$session" "$held"
        exit 127
        """;

    private void Follow(McpServer server, RelayTransport agent)
    {
        RelaySession session = agent.Freeze(server.NegotiatedProtocolVersion, ToolsListed(),
            tool => $"The connection to the {Product.Name} window ended while {tool} was in flight as {Product.Name} updated (its effect may or may not have completed); check state before calling it again.");
        string why;
        try
        {
            string sockets = McpHost.OwnSocketFolder();
            int self = Environment.ProcessId;
            string file = SessionFile(sockets, self);
            AtomicFile.Write(file, session.Written(), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            string installing = (FollowOrder() ?? self).ToString(CultureInfo.InvariantCulture);
            string app = InstalledApp.Program ?? throw new InvalidOperationException($"No {Product.Name} executable path is known");
            EndHeadless();
            IdeErrors.Write($"Agents: this relay follows {Product.Name}'s update: it lets go of the app until the update is in place, then starts again from {app}"
                + $" with its agent's session ({Plural.Of(session.Carried.Count, "call")} carried over)");
            IdeErrors.Flush();
            List<string> args = ["/bin/sh", "-c", WaitingShell, "wayfarer-relay", installing, HeldFile(sockets, self), FollowFile(sockets, self), file,
                app, LaunchArguments.McpAttachFlag];
            if (processId is int attached)
            {
                args.Add(attached.ToString(CultureInfo.InvariantCulture));
            }
            if (!string.IsNullOrWhiteSpace(here))
            {
                args.Add(here);
            }
            why = Become([.. args]);
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            why = error.Message;
        }
        IdeErrors.Write($"Agents: this relay could not follow {Product.Name}'s update, and ends: {why}");
        IdeErrors.Flush();
        try
        {
            using Stream said = IdeLog.GivenError();
            said.Write(Encoding.UTF8.GetBytes($"wayfarer: {Product.Name} updated, and this agent's relay could not go on from the updated app ({why}). "
                + "Reconnect the agent to Wayfarer to go on.\n"));
        }
        catch (IOException)
        {
        }
    }

    private static unsafe string Become(string[] command)
    {
        // The standard output and error as the process was started with them, which the updated relay speaks on.
        StandardOutput.GiveBack();
        IdeLog.GiveBackStandardError();
        Descriptors.CloseAllOnExec();
        nint[] arguments = new nint[command.Length + 1];
        try
        {
            for (int i = 0; i < command.Length; i++)
            {
                arguments[i] = Marshal.StringToCoTaskMemUTF8(command[i]);
            }
            fixed (nint* given = arguments)
            {
                Execute(command[0], given);
            }
            return Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError());
        }
        finally
        {
            foreach (nint argument in arguments)
            {
                Marshal.FreeCoTaskMem(argument);
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "execv", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static unsafe partial int Execute(string path, nint* arguments);

    /// <summary>One call of the agent's, on the window it is joined to: told to the agent while it joins one, and the
    /// window's progress for it passed on, when the agent asked for progress.</summary>
    private async Task<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancel)
    {
        string tool = request.Params?.Name ?? "a tool";
        await using AgentCall call = AgentCall.Begin(request.Server, null, request.Params?.ProgressToken, tool, $"Joining the {Product.Name} window on {here}",
            AgentConnection.NameOf(request.Server.ClientInfo), "attach", Traced());
        try
        {
            CallToolResult answer = await ForwardAsync(request, tool, call, cancel);
            call.Ended(answer.IsError == true ? "answered an error" : "answered");
            return answer;
        }
        catch (OperationCanceledException)
        {
            call.Ended("given up by the agent");
            throw;
        }
        catch (Exception error)
        {
            call.Ended($"failed ({error.GetType().Name})");
            throw;
        }
    }

    private async Task<CallToolResult> ForwardAsync(RequestContext<CallToolRequestParams> request, string tool, AgentCall call, CancellationToken cancel)
    {
        McpClient window;
        try
        {
            window = await JoinAsync(request.Server.ClientInfo, request.Server.NegotiatedProtocolVersion, call, cancel);
        }
        catch (NotJoined why)
        {
            call.Logged($"no window: {why.Message}");
            return Refused(why.Message);
        }
        string name = $"agent-{Guid.NewGuid():N}";
        RequestId id = new(name);
        // The window tells its progress under a token of the proxy's, which this call's agent hears as its own.
        ProgressToken? asked = call.Token is null ? null : new ProgressToken(name);
        if (asked is { } token)
        {
            told[token] = call;
        }
        call.Logged("forwarded to the window");
        AgentCall.Say($"Waiting for the {Product.Name} window on {here} to answer");
        bool opens = tool == McpTools.Open;
        if (opens)
        {
            Interlocked.Increment(ref opening);
        }
        try
        {
            Task<CallToolResult> answer;
            if (agentTransport is not null)
            {
                if (!agentTransport.TryForward(request.JsonRpcRequest.Id,
                    () => window.SendRequestAsync<CallToolRequestParams, CallToolResult>(RequestMethods.ToolsCall, Forwarded(request.Params!, asked), requestId: id).AsTask(),
                    out Task<CallToolResult>? started) || started is null)
                {
                    // Frozen for an update handoff; the next relay carries and answers this call.
                    return Refused($"{Product.Name} is updating; the updated relay will handle this call.");
                }
                answer = started;
            }
            else
            {
                answer = window.SendRequestAsync<CallToolRequestParams, CallToolResult>(RequestMethods.ToolsCall, Forwarded(request.Params!, asked), requestId: id).AsTask();
            }
            return await answer.WaitAsync(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The agent gave up: the window is told, as the protocol has it, and stops waiting on the call.
            try
            {
                await window.SendNotificationAsync(NotificationMethods.CancelledNotification, new CancelledNotificationParams { RequestId = id });
            }
            catch (Exception error) when (error is IOException or McpException or ObjectDisposedException or InvalidOperationException)
            {
                // The window went too.
            }
            throw;
        }
        // The window's own error answers (a protocol error) are passed on as they came.
        catch (Exception error) when (error is not McpProtocolException && !cancel.IsCancellationRequested)
        {
            if (!await EndedAsync(window, cancel))
            {
                throw;
            }
            return Refused($"The connection to the {Product.Name} window ended before it answered {tool}; a later call joins one again.");
        }
        finally
        {
            if (asked is { } forwarded)
            {
                told.TryRemove(forwarded, out _);
            }
            if (opens)
            {
                await FollowAsync(window);
                Interlocked.Decrement(ref opening);
            }
        }
    }

    /// <summary>The agent's own open answered: the window it joined is on the folder that open left it on, the agent's to
    /// work in from now.</summary>
    private async Task FollowAsync(McpClient window)
    {
        await joining.WaitAsync();
        try
        {
            if (joined == window && joinedPath is { } path)
            {
                joinedOn = McpHost.WindowFolder(path);
            }
        }
        finally
        {
            joining.Release();
        }
    }

    /// <summary>Whether the joined window has another folder open than the one the agent was let in on there, which the
    /// person opened (the agent's own opens under way aside): the window shuts the agent out, and the agent goes on with
    /// its own folder.</summary>
    private bool Moved() =>
        Volatile.Read(ref opening) == 0 && joinedPath is { } path && !string.Equals(McpHost.WindowFolder(path), joinedOn, StringComparison.Ordinal);

    /// <summary>The agent's call as the window is sent it: the same, but for its progress token, the proxy's own or none.</summary>
    private static CallToolRequestParams Forwarded(CallToolRequestParams call, ProgressToken? token)
    {
        JsonObject sent = JsonSerializer.SerializeToNode(call, McpJsonUtilities.DefaultOptions)!.AsObject();
        JsonObject meta = sent["_meta"] as JsonObject ?? [];
        meta.Remove("progressToken");
        if (token is { } given)
        {
            meta["progressToken"] = JsonSerializer.SerializeToNode(given, McpJsonUtilities.DefaultOptions);
        }
        if (meta.Count == 0)
        {
            sent.Remove("_meta");
        }
        else
        {
            sent["_meta"] = meta;
        }
        return sent.Deserialize<CallToolRequestParams>(McpJsonUtilities.DefaultOptions)!;
    }

    /// <summary>The window's progress on a call the agent asked progress of, passed on to the agent.</summary>
    private void Heard(JsonRpcNotification notification)
    {
        if (notification.Params?.Deserialize<ProgressNotificationParams>(McpJsonUtilities.DefaultOptions) is { } progress
            && told.TryGetValue(progress.ProgressToken, out AgentCall? call))
        {
            call.Heard(progress.Progress.Message);
        }
    }

    /// <summary>The connection to a window, its progress heard as each message is read, in the order the window wrote
    /// them, so a call's last word reaches the call before the answer written after it.</summary>
    private sealed class InOrder(IClientTransport inner, Action<JsonRpcNotification> heard) : IClientTransport
    {
        public string Name => inner.Name;

        public async Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            new Connected(await inner.ConnectAsync(cancellationToken).ConfigureAwait(false), heard);

        private sealed class Connected(ITransport transport, Action<JsonRpcNotification> heard) : ITransport
        {
            public string? SessionId => transport.SessionId;

            public ChannelReader<JsonRpcMessage> MessageReader { get; } = new Reader(transport.MessageReader, heard);

            public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default) =>
                transport.SendMessageAsync(message, cancellationToken);

            public ValueTask DisposeAsync() => transport.DisposeAsync();
        }

        private sealed class Reader(ChannelReader<JsonRpcMessage> messages, Action<JsonRpcNotification> heard) : ChannelReader<JsonRpcMessage>
        {
            public override Task Completion => messages.Completion;

            public override bool TryRead([MaybeNullWhen(false)] out JsonRpcMessage item)
            {
                if (!messages.TryRead(out item))
                {
                    return false;
                }
                if (item is JsonRpcNotification { Method: NotificationMethods.ProgressNotification } progress)
                {
                    heard(progress);
                }
                return true;
            }

            public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) => messages.WaitToReadAsync(cancellationToken);
        }
    }

    /// <summary>Whether Settings' protocol traces are on in the state this proxy shares with the person's windows, read as
    /// each call begins, since the proxy keeps no settings of its own.</summary>
    private static bool Traced()
    {
        try
        {
            using FileStream file = new(Path.Combine(Shell.State.StateStore.DefaultRoot, Shell.State.StateStore.SettingsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument settings = JsonDocument.Parse(file);
            return JsonMembers.Bool(settings.RootElement, "traceProtocols") == true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>The window the agent works in: the one joined, while it stays, else one over the folder, a new one started
    /// on it where none is, waited for. Joined in the protocol version the agent agreed with this server, so what the window
    /// answers, passed on as it is, has nothing of a later version in it. The whole join has <see cref="StartLimit"/>.</summary>
    private async Task<McpClient> JoinAsync(Implementation? agent, string? protocol, AgentCall call, CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(StartLimit);
        CancellationToken joiningCancel = limit.Token;
        bool acquired = false;
        try
        {
            await joining.WaitAsync(joiningCancel);
            acquired = true;
            joiningCancel.ThrowIfCancellationRequested();
            if (joined is { Completion.IsCompleted: false } live && !Closed(joinedSocket) && !Moved())
            {
                return live;
            }
            McpClient? old = joined;
            Socket? oldSocket = joinedSocket;
            joined = null;
            joinedSocket = null;
            joinedPath = null;
            joinedOn = null;
            oldSocket?.Dispose();
            if (old is not null)
            {
                await Quietly(old).WaitAsync(joiningCancel);
            }
            for (int attempt = 1; ; attempt++)
            {
                (NetworkStream stream, string socket) = await ConnectAsync(joiningCancel) ?? await StartAsync(call, joiningCancel);
                McpClient window;
                try
                {
                    window = await McpClient.CreateAsync(new InOrder(PeerTransport.Of(new StreamClientTransport(stream, stream)), Heard), new McpClientOptions
                    {
                        // The agent's own name, which the window shows the person when it asks.
                        ClientInfo = agent ?? new Implementation { Name = "An agent", Version = "0" },
                        ProtocolVersion = protocol,
                        // This build's own server always answers the latest version's probe, so it is waited for, never given up on.
                        DiscoverProbeTimeout = Timeout.InfiniteTimeSpan,
                    }, cancellationToken: joiningCancel);
                }
                catch (Exception error) when (error is IOException or McpException or InvalidOperationException)
                {
                    await stream.DisposeAsync();
                    throw new NotJoined($"The connection to the {Product.Name} window on {here} ended as the agent joined it; a later call tries again.");
                }
                catch
                {
                    await stream.DisposeAsync();
                    throw;
                }
                if (Handshaken is { } handshaken)
                {
                    await handshaken(socket, attempt);
                }
                // The window was picked by the folder it had open before the handshake: one that opened another folder since,
                // which no longer holds the agent's, is let go of and another picked, so no call is forwarded to it.
                string? on = McpHost.WindowFolder(socket);
                if (processId is null && McpHost.Holding(on, here) < 0)
                {
                    IdeErrors.Write($"Agents: the {Product.Name} window at {socket} opened {on ?? "no folder"} as the agent joined it, which does not hold {here}: "
                        + (attempt < JoinTries ? "another is picked" : "the call is refused"));
                    stream.Socket.Dispose();
                    await Quietly(window).WaitAsync(joiningCancel);
                    await stream.DisposeAsync();
                    if (attempt < JoinTries)
                    {
                        continue;
                    }
                    throw new NotJoined($"The {Product.Name} window on {here} opened another folder as the agent joined it, {JoinTries} times; a later call tries again.");
                }
                joined = window;
                joinedSocket = stream.Socket;
                joinedPath = socket;
                joinedOn = on;
                return window;
            }
        }
        catch (OperationCanceledException) when (joiningCancel.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new NotJoined($"Joining the {Product.Name} window on {here} timed out after {Durations.Said(StartLimit)}; a later call tries again.");
        }
        finally
        {
            if (acquired)
            {
                joining.Release();
            }
        }
    }

    /// <summary>Whether a call's failure is its connection to the window ending: the session fails the calls still waiting as
    /// its reader stops, and says it is complete only a moment after, on another of the pool's threads.</summary>
    private static async Task<bool> EndedAsync(McpClient window, CancellationToken cancel)
    {
        try
        {
            await window.Completion.WaitAsync(EndingLimit, cancel);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Whether the window's end of a connection looks closed, readable with nothing to read; only a hint, since
    /// the session's own reader may have taken what was there.</summary>
    private static bool Closed(Socket? socket)
    {
        try
        {
            return socket is null || (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>A connection to the window to join, with its socket's file, or null when none connects. Each endpoint has five seconds.</summary>
    private async Task<(NetworkStream Stream, string Socket)?> ConnectAsync(CancellationToken cancel)
    {
        McpHost.RemoveStale();
        foreach (string path in Windows())
        {
            Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), limit.Token);
                return (new NetworkStream(socket, ownsSocket: true), path);
            }
            catch (Exception error) when (error is SocketException || (error is OperationCanceledException && !cancel.IsCancellationRequested))
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        return null;
    }

    /// <summary>The windows' sockets an agent here may join, the best first: those whose folder holds the agent's, the
    /// innermost first, then the newest; with a process named, its window, whatever its folder.</summary>
    private IEnumerable<string> Windows()
    {
        if (McpHost.FoundSocketFolder() is not { } sockets)
        {
            return [];
        }
        return Directory.EnumerateFiles(sockets, "*.sock")
            .Where(path => processId is not int pid || McpHost.ProcessOf(path) == pid)
            .Select(path => (Path: path, Holding: McpHost.Holding(McpHost.WindowFolder(path), here)))
            .Where(socket => processId is not null || socket.Holding >= 0)
            .OrderByDescending(socket => socket.Holding)
            .ThenByDescending(socket => File.GetLastWriteTimeUtc(socket.Path))
            .Select(socket => socket.Path)
            .ToList();
    }

    /// <summary>Starts Wayfarer on the folder, and joins its window once it listens.</summary>
    private async Task<(NetworkStream Stream, string Socket)> StartAsync(AgentCall call, CancellationToken cancel)
    {
        if (processId is int pid)
        {
            throw new NotJoined(resumedFromUpdate
                ? $"{Product.Name} process {pid} closed while installing an update and cannot be rejoined by its old PID. Reconnect --mcp-attach without a PID (or with the updated window's PID) to join the new window."
                : $"{Product.Name} {pid} has no window an agent can join. Open {here} in it, or attach without a process id to have {Product.Name} open it.");
        }
        if (!Directory.Exists(here))
        {
            throw new NotJoined($"{here} is no folder for {Product.Name} to open.");
        }
        // An agent started in no folder of the person's (Claude Desktop's is the disk's root) has no project to open.
        if (PathNames.Same(here, Path.GetPathRoot(here) ?? here) || PathNames.Same(here, PathNames.Canonical(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))))
        {
            throw new NotJoined($"The agent works in {here}, which is no project folder for {Product.Name} to open. Give --mcp-attach the folder to work in "
                + "(--mcp-attach FOLDER), or start the agent in it.");
        }
        if (FollowOrder() is not null)
        {
            call.Waits($"Waiting for {Product.Name} to restart into its update, to join its window on {here}");
            while (FollowOrder() is not null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancel);
            }
            if (await ConnectAsync(cancel) is { } restarted)
            {
                call.Waited("its window listens");
                return restarted;
            }
        }
        // The window Wayfarer would open needs a display, which an agent's environment may lack: it would end at once, unseen,
        // and the call would wait out its whole limit.
        if (!StartsHeadless && XDisplay.Lack() is { } lack)
        {
            throw new NotJoined($"{Product.Name} was not started on {here}: {lack}. A {Product.Name} already running opens the folder when a call asks; "
                + $"where the agent's client gives its servers no DISPLAY, name the session's in this server's environment. An agent's own {Product.Name}, "
                + "which needs no display, is --mcp FOLDER.");
        }
        call.Waits($"Starting {Product.Name} on {here} and waiting for its window (at most {Durations.Said(StartLimit)})");
        await LaunchAsync(cancel);
        while (true)
        {
            if (await ConnectAsync(cancel) is { } stream)
            {
                call.Waited("its window listens");
                return stream;
            }
            if (headless is { } ended && !DotnetProcesses.Runs(ended))
            {
                throw new NotJoined($"The {Product.Name} started on {here} ended with {ExitCodes.Said(ended.ExitCode)} before its window opened.");
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancel);
        }
    }

    /// <summary>Starts Wayfarer on the folder: the installed app apart from this process, which it outlives
    /// (<see cref="InstalledApp"/>); under <see cref="McpNames.StartVariable"/>, this build headless, as a child that ends
    /// with this process. Each is told it was started for an agent (<see cref="McpNames.StartedForVariable"/>).</summary>
    private async Task LaunchAsync(CancellationToken cancel)
    {
        Dictionary<string, string> variables = new(StringComparer.Ordinal) { [McpNames.StartedForVariable] = "agent" };
        if (StartsHeadless)
        {
            string self = Environment.ProcessPath ?? throw new NotJoined($"{Product.Name} cannot tell where it is installed, to start it.");
            ProcessStartInfo start = ChildProcesses.Command(self, [LaunchArguments.HeadlessFlag, here], here);
            start.Environment[McpNames.StartedForVariable] = "agent";
            // Its input kept, so its end ends it with this process; its output and error are never the agent's.
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            headless = ChildProcesses.Start(start);
            IdeErrors.Observe(ChildProcesses.OutputStream(headless).CopyToAsync(Stream.Null, CancellationToken.None));
            IdeErrors.Observe(ChildProcesses.ErrorStream(headless).CopyToAsync(Stream.Null, CancellationToken.None));
            return;
        }
        try
        {
            await InstalledApp.StartAsync(here, variables, cancel);
        }
        catch (Exception error) when (ChildFailures.Of(error))
        {
            throw new NotJoined($"{Product.Name} did not start: {error.Message}");
        }
    }

    /// <summary>How long the agent's going has to end what it joined and started, as one budget: the headless window ends
    /// as a person's window does, its session and language servers within the 10 s it gives them, its socket taken away
    /// first; the window joined is let go of meanwhile. The system's request to end (SIGTERM) waits as long.</summary>
    internal static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(12);

    /// <summary>The agent went: the headless window it started told at once, through the end of its input, so it takes its
    /// socket away first; the window joined sees the agent go; then the headless window waited for, within what is left of
    /// <see cref="LeaveLimit"/>, and ended where it is still running.</summary>
    private void Leave()
    {
        Stopwatch clock = Stopwatch.StartNew();
        TimeSpan Left() => clock.Elapsed < LeaveLimit ? LeaveLimit - clock.Elapsed : TimeSpan.Zero;
        Process? child = headless is { } started && DotnetProcesses.Runs(started) ? started : null;
        if (child is not null)
        {
            ChildProcesses.CloseInput(child);
        }
        if (joined is { } window)
        {
            try
            {
                // On Main's thread as the process ends, which has nothing to go on to while the window hears it.
                Quietly(window).WaitAsync(Left() < TimeSpan.FromSeconds(5) ? Left() : TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                // The window had its time.
            }
        }
        // The headless window ends with its input, cleanly, before the watchdog would kill it with its socket left.
        if (child is not null)
        {
            EndHeadlessAsync(child, Left()).GetAwaiter().GetResult();
        }
    }

    private void EndHeadless()
    {
        if (headless is { } child && DotnetProcesses.Runs(child))
        {
            EndHeadlessAsync(child, SystemEnd.Limit).GetAwaiter().GetResult();
        }
    }

    /// <summary>The headless window ended through its input, cleanly; one still running past <paramref name="limit"/> (held up
    /// opening its folder on a loaded machine) is ended, and its socket, which it had no time to take away, taken away for it
    /// once it has gone.</summary>
    private static async Task EndHeadlessAsync(Process child, TimeSpan limit)
    {
        if (await ChildProcesses.EndThroughInputAsync(child, limit).ConfigureAwait(false))
        {
            return;
        }
        await child.WaitForExitAsync().EndedWithin(SystemEnd.Limit).ConfigureAwait(false);
        try
        {
            McpHost.RemoveStale();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left to the next Wayfarer's look at what is stale.
        }
    }

    private static async Task Quietly(McpClient window)
    {
        try
        {
            await window.DisposeAsync();
        }
        catch (Exception error) when (error is IOException or McpException or ObjectDisposedException or OperationCanceledException)
        {
            // Gone already.
        }
    }

    private static CallToolResult Refused(string why) => new() { IsError = true, Content = [new TextContentBlock { Text = why }] };

    /// <summary>The tools the relay lists, which tell the agent their list changed when the relay before this one listed others.</summary>
    private sealed class ToolList : McpServerPrimitiveCollection<McpServerTool>
    {
        public void Relisted() => RaiseChanged();
    }

    /// <summary>Why the agent's call found no window to go on to.</summary>
    private sealed class NotJoined(string message) : Exception(message);

    /// <summary>A tool as the build defines it, listed by the proxy itself, its calls going on to the window's.</summary>
    private sealed class ForwardedTool(McpServerTool tool, McpProxy proxy) : DelegatingMcpServerTool(tool)
    {
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default) =>
            new(proxy.CallAsync(request, cancellationToken));
    }
}
