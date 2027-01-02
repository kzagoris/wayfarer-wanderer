// From Passenger 91ab762a src/Passenger.App/Mcp/McpHost.cs, MIT (notices/Passenger/LICENSE), MainWindow adapted to
// EditorWindow: the instructions are Java's and Kotlin's and say what this build's tools do; the names are Wayfarer's
// (McpNames); supports --mcp-attach, --mcp [FOLDER] (standalone headless stdio IDE), and --headless [FOLDER]. Taken from
// v0.5.1 (018932bc): the instructions and tools by how an agent reaches Wayfarer (Instructions(attached), ToolsOf), and from
// 49f741a6 the instructions by task, within what Claude Code shows. Left at the stamp: AnswerJson leaving out null members, and
// SetUpHeadless's refusal exit.
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless;
using Avalonia.Threading;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>Wayfarer as a Model Context Protocol server. Each window of the person's listens on a socket of its own
/// (<see cref="AgentSocket"/>), and <c>WayfarerWanderer.App --mcp-attach [PID] [FOLDER]</c> is the agent's server for its
/// whole session (<see cref="McpProxy"/>), joining the window over the folder it works in at its first call, so the agent
/// drives the IDE the person is looking at, once the person's Allow lets it in. Each connection is a server of its own
/// over the same tools.</summary>
public static class McpHost
{
    /// <summary>The socket folder made the user's alone, or why not (<see cref="SocketFolders.Own"/>).</summary>
    internal static string OwnSocketFolder() => SocketFolders.Own(Shell.State.StateStore.DefaultRoot);

    /// <summary>The socket folder when it is there and the user's own, else null: the windows an agent may join.</summary>
    internal static string? FoundSocketFolder() => SocketFolders.Found(Shell.State.StateStore.DefaultRoot);

    /// <summary>What an agent is told as it connects, by how it reaches Wayfarer: how to begin and find its way, and, beside a
    /// person (<paramref name="attached"/>), what their window asks and what it refuses while its folder is not trusted
    /// (<see cref="McpTools.Untrusted"/>), else what its own Wayfarer does.</summary>
    internal static string Instructions(bool attached) => attached ? AttachedInstructions : OwnInstructions;

    /// <summary>The most characters of a server's instructions Claude Code shows its agent, cutting the rest: each mode's whole
    /// text fits there.</summary>
    internal const int MostInstructions = 4096;

    /// <summary>Which tool does what, by what an agent sets out to do, told first in either mode, as a client may show an agent
    /// the tools by name alone. What a tool's own description says stays there.</summary>
    private static readonly string ByTask = $"""
        {Product.Name} is an IDE for Java and Kotlin (Maven, Gradle and IntelliJ projects), and these tools act on the workspace it has open. Its language servers (Eclipse JDT LS and kotlin-lsp) answer across Java and Kotlin: ask them who calls, uses or implements something, and have them rename and refactor, rather than searching and editing text.

        Begin with {McpTools.Workspace}: the open folder, its build system, modules, run configurations, trust, import and open files. {McpTools.Open} opens another folder or a file.

        Find code
        - {McpTools.FindSymbol}: a class or member by name. {McpTools.Outline}: a file's classes and members. {McpTools.FindInFiles}: text.
        - {McpTools.Usages}: every place a symbol is used. {McpTools.Definition}: where it is declared, a library's or the JDK's too. {McpTools.SymbolInfo}: its declaration and documentation.
        - {McpTools.Hierarchy}: callers, callees, supertypes, subtypes and implementations.

        Change code
        - {McpTools.EditorText} reads a file, unsaved changes included. {McpTools.Edit} changes one, {McpTools.ReplaceInFiles} many, {McpTools.Format} formats one.
        - {McpTools.Rename}: a symbol, everywhere it is used. {McpTools.Refactor}: optimize imports, extract a method, variable or constant, inline.
        - {McpTools.CodeActions}: the fixes offered at a place. {McpTools.ApplyCodeAction} applies one.
        - {McpTools.LocalHistory} keeps what you change, and {McpTools.LocalHistoryRevert} puts it back.

        Check, build and test
        - {McpTools.Diagnostics}: a file's problems, or with no path the workspace's. {McpTools.Build} compiles with Maven or Gradle.
        - {McpTools.TestsRun}: JUnit tests, all or those filter names. {McpTools.TestsList} lists them.

        Run and debug
        - {McpTools.Run} starts a main class or Gradle task, {McpTools.Output} reads what it wrote, {McpTools.Stop} ends it. {McpTools.Profile}: where its time and memory go.
        - To see why code throws or goes wrong: {McpTools.BreakpointSet}, then {McpTools.DebugStart}, {McpTools.DebugAttach} (JDWP host:port) or {McpTools.TestsRun} with debug. Each waits for the stop. Then {McpTools.DebugEvaluate}, {McpTools.DebugStep} and {McpTools.DebugContinue}.
        - {McpTools.HotReload} reloads a Compose for Desktop program run with Compose Hot Reload, not JDWP HotSwap: a debug session's classes are not swapped.

        Use an app's UI
        - {McpTools.AppTree} lists the elements of a Swing or JavaFX app (app run or debug) or of {Product.Name} itself (ide), {McpTools.AppScreenshot} shows it, and {McpTools.AppClick}, {McpTools.AppType}, {McpTools.AppKey} and {McpTools.AppScroll} use it.

        Also: git (vcs_), {McpTools.LibrarySearch} and {McpTools.LibraryAdd}, {McpTools.Jdks}, {McpTools.ProjectStructure}, databases, read only ({McpTools.Database}), a shell ({McpTools.TerminalRun}), Docker ({McpTools.Containers}, {McpTools.ContainerExec}, {McpTools.ContainerAction}), {McpTools.Settings} ({McpTools.SettingsSet} refuses mcpServer, agentFolders, agentTools, checkForUpdates and those naming a program), and other IDE commands ({McpTools.IdeAction}, listed by {McpTools.IdeActions}).
        """;

    /// <summary>What a person's window asks them, and what it refuses while its folder is not trusted.</summary>
    private static readonly string Attached = $"""
        Beside a person (--mcp-attach)
        - Your first call joins the window open on your folder, else one on a folder inside it, or opens one. They may be asked to let you in.
        - An {McpTools.Open} of what another window has open goes to that window, where you work from then.
        - They may be asked before each call that changes something, {McpTools.SaveAll}, {McpTools.Stop} and stepping included, or opens another folder. The call waits up to 2 minutes; if refused, a later one asks again. Reading never asks.
        - Before several changes, {McpTools.RequestFullAccess} asks once for them all.
        - They allow a call alone, or the tool for any agent until the window closes or always in this folder. Input to {Product.Name}'s own windows (app ide) is asked apart, and never allowed always.
        - In another worktree, a change needs a window of theirs there. Else edit it on disk.
        - Until they trust the folder, none of its code runs: no import, no language server, and {Plural.Listed([.. McpTools.Untrusted.Keys])} are refused.
        """;

    private static readonly string Own =
        $"This {Product.Name} is your own (--mcp [FOLDER]). It has no window, asks nobody and trusts the folder it was started on. It changes other worktrees too.";

    /// <summary>What holds for several tools, said once here rather than on each.</summary>
    private static readonly string Shared = $"""
        For every tool
        - Lines and columns count from 1. Relative paths are the open folder's. A file outside its worktrees is read only where definition leads, never changed.
        - For another Git worktree, give full paths (path, directory, a module's folder, within). Calls without one are about the open folder, {McpTools.Build} and {McpTools.TestsRun} too. {McpTools.Run}, {McpTools.DebugStart} and {McpTools.TerminalRun} always are.
        - Code tools wait for the import and the language server, so a first call can take a while.
        - A long answer keeps what comes first and says how to read on.
        """;

    // After the parts they are made of, which a static field's initializer reads in the order they are written.
    private static readonly string AttachedInstructions = $"{ByTask}\n\n{Attached}\n\n{Shared}";

    private static readonly string OwnInstructions = $"{ByTask}\n\n{Own}\n\n{Shared}";

    /// <summary>The server as an agent sees it, whichever way it is reached.</summary>
    internal static Implementation ServerInfo => new()
    {
        Name = McpNames.Server,
        Title = McpNames.Title,
        Version = Product.Version,
    };

    /// <summary>The build's tools, WayfarerTools' methods that are one: what every connection and <c>--mcp-attach</c>
    /// list.</summary>
    internal static IEnumerable<MethodInfo> ToolMethods() =>
        typeof(WayfarerTools).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null);

    /// <summary>How a tool's answer is written as JSON: its text as written, quotes, angle brackets and the rest left as
    /// they are rather than as "s, so code in an answer reads as code and costs an agent no more than it should.</summary>
    internal static readonly JsonSerializerOptions AnswerJson = new(McpJsonUtilities.DefaultOptions) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>How every connection and <c>--mcp-attach</c> create a tool of the build's: its answer as <see cref="AnswerJson"/>
    /// writes it, its schema the same in both.</summary>
    internal static McpServerToolCreateOptions ToolCreateOptions() => new() { SerializerOptions = AnswerJson };

    /// <summary>A tool as every connection and <c>--mcp-attach</c> list it: its schema without what says nothing (an
    /// optional parameter's null default and null type), and its title once, where the SDK writes it again in its
    /// annotations.</summary>
    internal static McpServerTool Lean(McpServerTool tool)
    {
        Tool shown = tool.ProtocolTool;
        if (shown.Annotations is { } annotations && annotations.Title == shown.Title)
        {
            annotations.Title = null;
        }
        if (JsonNode.Parse(shown.InputSchema.GetRawText()) is JsonObject schema)
        {
            Trim(schema);
            using JsonDocument lean = JsonDocument.Parse(schema.ToJsonString());
            shown.InputSchema = lean.RootElement.Clone();
        }
        return tool;

        static void Trim(JsonNode? node)
        {
            if (node is JsonArray items)
            {
                foreach (JsonNode? item in items)
                {
                    Trim(item);
                }
                return;
            }
            if (node is not JsonObject part)
            {
                return;
            }
            if (part.TryGetPropertyValue("default", out JsonNode? given) && given is null)
            {
                part.Remove("default");
            }
            if (part["type"] is JsonArray { Count: 2 } types && types.Select(t => t?.GetValue<string>()).ToList() is { } named
                && named.Contains("null") && named.Single(t => t != "null") is { } type)
            {
                part["type"] = type;
            }
            foreach (JsonNode? child in part.Select(p => p.Value).ToList())
            {
                Trim(child);
            }
        }
    }

    /// <summary>The <see cref="WayfarerTools"/> a call reaches: its connection's, which <see cref="ConnectedTool"/> gives the
    /// call it serves.</summary>
    internal static readonly AsyncLocal<WayfarerTools?> Serving = new();

    /// <summary>The active call's workspace binding and tool name, which <see cref="WayfarerTools"/> re-checks right at UI
    /// execution so a folder switch or trust/consent revocation between authorization and execution cannot slip through.</summary>
    internal static readonly AsyncLocal<ConnectedTool.ActiveCall?> CurrentCall = new();

    /// <summary>The build's tools, each made once a process (its schema read by reflection and trimmed, <see cref="Lean"/>),
    /// on whichever thread first asks, never the UI thread: every connection shares them, each call reaching its own
    /// connection's tools through <see cref="Serving"/>, and <c>--mcp-attach</c> lists them.</summary>
    internal static IReadOnlyList<McpServerTool> Tools => made.Value;

    private static readonly Lazy<McpServerTool[]> made = new(() => [.. ToolMethods().Select(method =>
        Lean(McpServerTool.Create(method, _ => Serving.Value ?? throw new InvalidOperationException($"A {Product.Name} tool ran outside an agent's call"), ToolCreateOptions())))]);

    /// <summary>The tools as one connection reaches them (<see cref="ConnectedTool"/>), made of <see cref="Tools"/>: call off
    /// the UI thread, which the first connection's would hold while every tool's schema is made.</summary>
    public static McpServerOptions Options(EditorWindow window, AgentConnection connection)
    {
        WayfarerTools tools = new(window, connection);
        McpServerPrimitiveCollection<McpServerTool> collection = [];
        foreach (McpServerTool tool in ToolsOf(connection.Attached))
        {
            collection.Add(new ConnectedTool(tool, window, connection, tools));
        }
        return new McpServerOptions
        {
            ServerInfo = ServerInfo,
            ServerInstructions = Instructions(connection.Attached),
            ToolCollection = collection,
        };
    }

    /// <summary>The tools an agent is offered, by how it reaches Wayfarer: beside a person (<paramref name="attached"/>) every
    /// one, else those that mean something with nobody there (<see cref="McpTools.AttachedOnly"/>).</summary>
    internal static IEnumerable<McpServerTool> ToolsOf(bool attached) =>
        Tools.Where(tool => attached || !McpTools.AttachedOnly.Contains(tool.ProtocolTool.Name));

    /// <summary>Whether standalone <c>--mcp</c> starts language servers automatically on open: true unless
    /// <see cref="McpNames.LanguageServerVariable"/> is <c>off</c>.</summary>
    public static bool StartsLanguageServer => Environment.GetEnvironmentVariable(McpNames.LanguageServerVariable) switch
    {
        null or "" or "on" => true,
        "off" => false,
        string other => throw new FormatException($"{McpNames.LanguageServerVariable} takes off or on, not '{other}'"),
    };

    /// <summary>The tools for standalone <c>--mcp</c>, created immediately so <c>initialize</c> and <c>tools/list</c>
    /// answer while headless Avalonia starts up; each call waits on <paramref name="ready"/>. One that answers
    /// <paramref name="forWorktree"/> also says whether it may end (<see cref="McpNames.MayEnd"/>).</summary>
    internal static McpServerOptions Options(Task<(EditorWindow Window, WayfarerTools Tools)> ready, AgentConnection connection, bool forWorktree = false)
    {
        McpServerPrimitiveCollection<McpServerTool> collection = [];
        foreach (McpServerTool tool in ToolsOf(connection.Attached))
        {
            collection.Add(new DeferredTool(tool, ready, connection));
        }
        McpServerOptions options = new()
        {
            ServerInfo = ServerInfo,
            ServerInstructions = Instructions(connection.Attached),
            ToolCollection = collection,
        };
        if (forWorktree)
        {
            // Reached by what no tool is named for.
            options.Handlers.CallToolHandler = async (request, cancel) => request.Params?.Name == McpNames.MayEnd
                ? await WhyNotEndAsync(ready, connection, cancel) is { } why ? ConnectedTool.Refused(why) : new CallToolResult()
                : throw new McpProtocolException($"Unknown tool: '{request.Params?.Name}'", McpErrorCode.InvalidParams);
        }
        return options;
    }

    /// <summary>Why a Wayfarer that answers about a worktree may not be ended for another now: a call of it still runs, one its
    /// agent gave up too, or a file in it is not saved; null where it may.</summary>
    private static async Task<string?> WhyNotEndAsync(Task<(EditorWindow Window, WayfarerTools Tools)> ready, AgentConnection connection, CancellationToken cancel)
    {
        (EditorWindow window, _) = await ready.WaitAsync(cancel).ConfigureAwait(false);
        bool unsaved = await UiThread.InvokeAsync(() => window.HoldsUnsavedAsync(cancel));
        // After the files: a call that ended meanwhile was looked at with what it left.
        return connection.CallsRunning > 0 ? "a call of it still runs" : unsaved ? "a file in it is not saved" : null;
    }

    /// <summary>How long a headless window has to close, its session and servers ended.</summary>
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(10);

    /// <summary><c>--mcp [FOLDER]</c>: an agent's own headless IDE on standard input and output, trusting its folder and
    /// asking no consent questions. Its MCP server starts immediately so <c>initialize</c> and <c>tools/list</c> answer
    /// while Avalonia initializes; tool calls wait until the headless window exists and workspace opening has begun
    /// (individual workspace and code tools then wait on <see cref="EditorWindow.WorkspaceOpened"/>). Native fd 1 is
    /// isolated on Unix so native library output cannot corrupt JSON-RPC framing.</summary>
    public static int RunStdio(LaunchArguments launch)
    {
        string? worktree = McpProxy.Worktree;
        if (worktree is not null && WorktreeRouter.WhyNotOpened(launch.Folder ?? worktree, worktree) is { } outside)
        {
            Console.Error.WriteLine($"wayfarer: {outside}");
            return 2;
        }
        Stream input = Console.OpenStandardInput();
        // Standard output is the protocol's alone, on every system: what else writes there (a library, a program started with
        // nothing redirected, the C library) goes to the log, said as written to the standard output.
        Stream output = IdeLog.TakeForProtocol();
        // Nobody sees its window: nothing in it moves by itself, so it draws a frame only as something changes.
        EditorApplication.StandsStill = true;

        bool startServers = StartsLanguageServer;
        if (worktree is null)
        {
            WorkspaceTrust.TrustEverything();
        }
        else
        {
            // Started to answer about one worktree: it trusts nothing outside it, and shares no build daemon with the person.
            WorkspaceTrust.TrustOnly(worktree);
            WayfarerWanderer.Jvm.PrivateDaemons.KeepApart();
            // The servers cost the machine most of what it takes: each begins once an agent asks about its language.
            startServers = false;
        }
        WayfarerWanderer.Jvm.JvmProjectHost.ErrorLine += (process, line) => IdeLog.Write(IdeLog.Ide, $"JVM project host (process {process}): {line}");
        // The person's JDKs, as their own window has them; what an agent adds is this run's alone.
        WayfarerWanderer.Jvm.JdkEnvironment.Current = WayfarerWanderer.Jvm.JdkEnvironment.In(Shell.State.StateStore.DefaultRoot, keeps: false);

        using CancellationTokenSource done = new();
        TaskCompletionSource<(EditorWindow Window, WayfarerTools Tools)> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WorktreeWayfarers worktrees = new(beside: false);
        AgentConnection connection = new(done.Token, attached: false) { Worktrees = worktrees };
        Exception? serverFault = null;

        // Taken before the server answers, as its client may ask for the end from then on. It may come while the window opens, which
        // then closes within a limit of its own: both fit, so it ends with 0.
        using System.Runtime.InteropServices.PosixSignalRegistration? terminated = SystemEnd.Take(() => ended.TrySetResult(), CloseLimit + WorktreeWayfarers.EndsWithin + SystemEnd.Limit);

        IdeErrors.Observe(BackgroundWork.Unheld(async () =>
        {
            try
            {
                await using Stream protocolOut = output;
                McpServer server = McpServer.Create(new PeerTransport(new StreamServerTransport(input, protocolOut, McpNames.Server)), Options(ready.Task, connection, forWorktree: worktree is not null));
                await server.RunAsync(done.Token);
            }
            catch (OperationCanceledException) when (done.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                serverFault = error;
                IdeErrors.Write($"Agents: standalone --mcp server failed: {error}");
            }
            finally
            {
                ended.TrySetResult();
            }
        }));

        EditorWindow? window = null;
        try
        {
            Program.BuildAvaloniaApp()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            UiThread.Own();
            BackgroundWork.Install(work => Dispatcher.UIThread.Post(work));

            if (SystemEnd.Asked)
            {
                // No window is opened to be closed at once: on a busy machine that alone outlasts the time there is to end.
                ready.TrySetCanceled();
                IdeLog.Flush();
                return 0;
            }
            EditorWindow.StartsLanguageServersOnOpen = startServers;
            window = new(null, McpProxy.BesidePerson && PersonsSettings() is { } persons ? Shell.Settings.SettingsStore.Unkept(persons) : null)
            {
                Width = 1600,
                Height = 1000,
                AgentsUnattended = true,
                AnswersForWorktree = worktree is not null,
                IsAgentsOwn = true,
                AgentsAllowed = false,
            };
            window.Show();
            if (launch.Folder is { } folder)
            {
                IdeErrors.Observe(window.OpenHeadlessWorkspaceAsync(folder));
            }
            ready.TrySetResult((window, new WayfarerTools(window, connection)));
        }
        catch (Exception startupError)
        {
            ready.TrySetException(startupError);
            IdeErrors.Write($"Agents: standalone --mcp failed to start headless IDE: {startupError}");
            done.Cancel();
            IdeLog.Flush();
            return 1;
        }

        IdeErrors.Observe(ended.Task.ContinueWith(_ => UiThread.Post(done.Cancel), TaskScheduler.Default));
        Dispatcher.UIThread.MainLoop(done.Token);

        Task others = worktrees.EndAsync();
        bool closedCleanly = false;
        using CancellationTokenSource closed = new(CloseLimit);
        window.Closed += (_, _) =>
        {
            closedCleanly = true;
            closed.Cancel();
        };
        window.Close();
        if (!closed.IsCancellationRequested)
        {
            Dispatcher.UIThread.MainLoop(closed.Token);
        }
        if (!closedCleanly)
        {
            IdeErrors.Write("Agents: standalone --mcp headless window did not finish closing within 10 s");
        }
        // Main's thread, whose work is done: what answered about other worktrees, and this one's own daemons, end before it.
        Task daemons = worktree is null ? Task.CompletedTask : BackgroundWork.Unheld(() => WayfarerWanderer.Jvm.PrivateDaemons.EndAsync(Environment.ProcessId));
        Task.WhenAll(others, daemons).EndedWithin(WorktreeWayfarers.EndsWithin).GetAwaiter().GetResult();
        IdeLog.Flush();
        return serverFault is not null || !closedCleanly ? 1 : 0;
    }

    /// <summary>The person's settings as their file keeps them now, for a Wayfarer that answers beside them and writes none:
    /// one that does not read is left where it is, and says nothing.</summary>
    private static Shell.Settings.AppSettings? PersonsSettings()
    {
        try
        {
            using FileStream file = new(Path.Combine(Shell.State.StateStore.DefaultRoot, Shell.State.StateStore.SettingsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Shell.Settings.AppSettings>(file, Shell.State.StateFile.Options)?.Clamped();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private sealed class DeferredTool : DelegatingMcpServerTool
    {
        private readonly McpServerTool inner;
        private readonly Task<(EditorWindow Window, WayfarerTools Tools)> ready;
        private readonly AgentConnection connection;

        public DeferredTool(McpServerTool tool, Task<(EditorWindow Window, WayfarerTools Tools)> ready, AgentConnection connection)
            : base(tool)
        {
            inner = tool;
            this.ready = ready;
            this.connection = connection;
        }

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            using IDisposable running = connection.CallRuns();
            (EditorWindow window, WayfarerTools tools) = await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            ConnectedTool connected = new(inner, window, connection, tools);
            return await connected.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary><c>--headless [FOLDER]</c>: a person's window on the headless platform, which <c>--mcp-attach</c> starts in
    /// place of the installed app under <see cref="McpNames.StartVariable"/>, for the tests: a real <see cref="EditorWindow"/>
    /// and its session on the folder, nobody at it (it lets agents in unasked, and trusts every folder), listening for agents
    /// until the input given ends, which its starter's own end closes.</summary>
    public static int RunHeadless(LaunchArguments launch)
    {
        // Its starter reads nothing of its output or error: the console goes to the log.
        IdeLog.TakeConsole();
        EditorApplication.StandsStill = true;
        Stream input = Console.OpenStandardInput();
        WorkspaceTrust.TrustEverything();
        // The person's JDKs, as their own window has them; what an agent adds is this run's alone.
        WayfarerWanderer.Jvm.JdkEnvironment.Current = WayfarerWanderer.Jvm.JdkEnvironment.In(Shell.State.StateStore.DefaultRoot, keeps: false);
        Program.BuildAvaloniaApp()
            .UseHeadless(new Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        UiThread.Own();
        BackgroundWork.Install(work => Dispatcher.UIThread.Post(work));

        using CancellationTokenSource done = new();
        // Taken before its window opens: ended by the signal itself, it would leave the window's socket.
        using System.Runtime.InteropServices.PosixSignalRegistration? terminated = SystemEnd.Take(() => UiThread.Post(done.Cancel));
        EditorWindow window = new(null) { Width = 1600, Height = 1000, AgentsUnattended = true, AgentsAllowed = launch.ListenForAgents };
        window.Show();
        if (launch.Folder is { } folder)
        {
            IdeErrors.Observe(window.OpenHeadlessWorkspaceAsync(folder));
        }

        // Not held: it waits for the end of the input, which its starter's own end closes.
        IdeErrors.Observe(BackgroundWork.Unheld(() =>
        {
            try
            {
                input.CopyTo(Stream.Null);
            }
            finally
            {
                Dispatcher.UIThread.Post(done.Cancel);
            }
        }));
        Dispatcher.UIThread.MainLoop(done.Token);
        // Its socket gone first, then the window closed as a person's closes, its session and servers ended: the closing
        // goes on after the first Close, so the loop runs until it is done, for at most 10 s.
        window.ShutAgentsOut();
        using CancellationTokenSource closed = new(CloseLimit);
        window.Closed += (_, _) => closed.Cancel();
        window.Close();
        if (!closed.IsCancellationRequested)
        {
            Dispatcher.UIThread.MainLoop(closed.Token);
        }
        IdeLog.Flush();
        return 0;
    }

    /// <summary>The file beside a window's socket that names the folder open in it.</summary>
    internal static string FolderFile(string socket) => Path.ChangeExtension(socket, ".folder");

    /// <summary>Takes away the sockets (and their folder files) of IDEs that are no longer running, passing over a folder
    /// file a window is writing (<see cref="AtomicFile"/>'s temporary file, named for no process).</summary>
    internal static void RemoveStale() => Remove(static process => !DotnetProcesses.Runs(process));

    /// <summary>Has this process's sockets and their folder files taken away as it exits with its window still open, past the
    /// limit of an end the system asked for (<see cref="SystemEnd"/>), as a window closed takes away its own.</summary>
    internal static void LetGoAtExit()
    {
        if (Interlocked.Exchange(ref letsGo, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => RemoveOwn();
        }

        static void RemoveOwn()
        {
            try
            {
                Remove(static process => process == Environment.ProcessId);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The folder itself is gone, or left to the next Wayfarer's look at what is stale.
            }
        }
    }

    /// <summary>1 once <see cref="LetGoAtExit"/> was asked for.</summary>
    private static int letsGo;

    private static void Remove(Func<int, bool> of)
    {
        if (FoundSocketFolder() is not { } sockets)
        {
            return;
        }
        foreach (string path in Directory.EnumerateFiles(sockets))
        {
            if (Path.GetExtension(path) is ".sock" or ".folder" or ".relay" or ".follow" or ".held" or ".session" or ".worktree" or ".removing" or ".asked" or ".shut"
                && !path.EndsWith(AtomicFile.Temporary, StringComparison.Ordinal)
                && ProcessOf(path) is int pid && of(pid))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>The process a socket is named for: <c>PID-WINDOW.sock</c>.</summary>
    internal static int? ProcessOf(string path) =>
        int.TryParse(Path.GetFileNameWithoutExtension(path).Split('-')[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid)
            ? pid
            : null;

    internal static string? WindowFolder(string socket)
    {
        try
        {
            return File.ReadAllText(FolderFile(socket)) is { Length: > 0 } folder ? folder : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>How closely a window's folder holds a place: its length when it does, so the innermost wins, else -1.</summary>
    internal static int Holding(string? folder, string here)
    {
        if (folder is null)
        {
            return -1;
        }
        return PathNames.Within(here, folder) ? folder.Length : -1;
    }
}
