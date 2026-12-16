// From Passenger 91ab762a src/Passenger.App/Mcp/McpHost.cs, MIT (notices/Passenger/LICENSE), MainWindow adapted to
// EditorWindow: the instructions are Java's and Kotlin's and say what this build's tools do; the names are Wayfarer's
// (McpNames); supports --mcp-attach, --mcp [FOLDER] (standalone headless stdio IDE), and --headless [FOLDER]. Taken from
// v0.5.1 (018932bc): the instructions and tools by how an agent reaches Wayfarer (Instructions(attached), ToolsOf). Left at
// the stamp: AnswerJson leaving out null members, and SetUpHeadless's refusal exit.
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

    private static readonly string SharedInstructions =
        $"{Product.Name} is an IDE for Java and Kotlin on the JVM (Maven and Gradle projects), its Java answers from Eclipse JDT LS and its Kotlin " +
        "answers from kotlin-lsp. These tools act on its open workspace as its user would. Lines and columns count from 1; relative paths are the " +
        "open folder's; a file outside it is read only where definition leads (a JDK's or a library's class, its source or decompiled, as " +
        $"{Product.Name} writes it) and never changed. An answer that would run past 40,000 characters keeps what comes first and says how many it left out and how to ask for them, " +
        "in its more or, after a list, in words; from, the line editor_text or outline reads on from; before, the commit vcs_log reads on from.\n\n" +
        "Begin with workspace: the folder open, its build system and modules (each module's source roots), run configurations, whether the " +
        "folder is trusted, the language servers' and the import's state, and the open files (open opens another folder or a file). Find your " +
        "way by meaning rather than by text: find_symbol finds a class or member by name, outline lists a file's classes and members with their " +
        "lines, symbol_info and definition follow the symbol at a line and column across Java and Kotlin (a Java call of a Kotlin function " +
        "leads to the Kotlin that declares it), usages finds every reference across the workspace, and hierarchy inspects callers, callees, " +
        "supertypes, subtypes and implementations; find_in_files searches text. editor_text reads a file with its lines numbered, unsaved changes " +
        "included; edit replaces text, save_all saves every dirty file, replace_in_files replaces across files, format formats a file, rename " +
        "renames a symbol across Java and Kotlin, refactor runs language-server refactorings (optimize_imports, extract_method, extract_variable, " +
        "extract_constant, inline), and code_actions / apply_code_action list and apply quick fixes and refactorings (every edit " +
        "is one Undo step, opening tabs behind the person's without moving their caret). diagnostics waits briefly for fresh problems after an " +
        "edit and lists the problems for a file or the whole workspace. A code tool waits for the language server and the folder's import to be " +
        "done, so it never answers half a workspace. What an agent changes is kept in Local History under its tool's name.\n\n" +
        "Build, run, test and debug through the IDE: build compiles with Maven or Gradle and reports diagnostics, run launches a main class or " +
        "Gradle task, stop stops running or debugged programs (detaching cleanly from an attached JVM), output reads Build / Run / Debug / Terminal output, tests_list and tests_run " +
        "discover and run JUnit tests, and hot_reload saves and reloads the changed code of a Compose for Desktop program that a Gradle module " +
        "runs under Run with Compose Hot Reload (Compose Hot Reload, not JDWP HotSwap: a debug session's classes are not swapped). Debug with breakpoint_set, " +
        "debug_start, debug_attach (JDWP host:port), debug_state, debug_step, debug_continue, debug_pause, debug_evaluate (reading or setting variables) and debug_input. " +
        "Manage dependencies, JDKs and project structure with library_search (Maven Central), library_add (IntelliJ, Maven and Gradle), jdks, and project_structure. " +
        "Also version control (vcs_status, vcs_log including file/line history, vcs_commit, vcs_checkout, vcs_stash, vcs_resolve), Local History (local_history, local_history_label, local_history_revert), the terminal " +
        $"(terminal_run), settings (settings, settings_set — refusing mcpServer, agentFolders, checkForUpdates and the settings naming a program), IDE actions (ide_actions, " +
        $"ide_action, which refuses an action a tool does, naming it), and {Product.Name}'s own windows or a launched Swing/JavaFX app (app_windows, app_tree, app_screenshot, app_click, app_type, app_key, app_scroll with app ide, run or debug).";

    private static readonly string Attached =
        $"Attached to a person's {Product.Name} (--mcp-attach), the first call joins the {Product.Name} window open on the agent's folder (the " +
        $"folder after --mcp-attach, else the agent's working folder). With none open, it starts {Product.Name} on that folder, in a window the " +
        "person sees, and waits for it. Unless the person has turned on Enable MCP server, or let agents into that folder always, the window asks " +
        "them to let the agent in. The person is also asked before a call of a tool that changes something (allowing that call alone or the tool " +
        "until the agent disconnects or the window opens another folder; reading and open never ask for tool permission, while save_all, stop, " +
        "debug_step, debug_continue and debug_pause do, since they write the person's files or move their programs), and before it opens " +
        "another folder in their window. An agent about to change several things " +
        "can ask once with request_full_access, which the person may answer by allowing every asking tool until it disconnects. A call waits for " +
        "each answer 2 minutes at most, telling its progress meanwhile when asked to; one refused or left unanswered says so, and a later call asks " +
        "again. Where the person has not trusted the folder, none of its code runs until they trust it (no Maven or Gradle import, no language " +
        $"server, and {Plural.Listed([.. McpTools.Untrusted.Keys])} are refused at once, as are ide_action's actions that would run its code).";

    private static readonly string Own =
        $"{Product.Name} --mcp [FOLDER] is an agent's own headless IDE on stdio, which asks nothing and trusts the folder it starts on.";

    // After the parts they are made of, which a static field's initializer reads in the order they are written.
    private static readonly string AttachedInstructions = $"{SharedInstructions}\n\n{Attached}";

    private static readonly string OwnInstructions = $"{SharedInstructions}\n\n{Own}";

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
    /// answer while headless Avalonia starts up; each call waits on <paramref name="ready"/>.</summary>
    internal static McpServerOptions Options(Task<(EditorWindow Window, WayfarerTools Tools)> ready, AgentConnection connection)
    {
        McpServerPrimitiveCollection<McpServerTool> collection = [];
        foreach (McpServerTool tool in ToolsOf(connection.Attached))
        {
            collection.Add(new DeferredTool(tool, ready, connection));
        }
        return new McpServerOptions
        {
            ServerInfo = ServerInfo,
            ServerInstructions = Instructions(connection.Attached),
            ToolCollection = collection,
        };
    }

    /// <summary>How long an MCP mode the system asked to end takes to end as the end of its input ends it, before it goes
    /// however far it got.</summary>
    internal static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(3);

    /// <summary>Has the system's request to end the process (SIGTERM, which a client may send just after closing the
    /// input) end it as the end of its input does, <paramref name="end"/>, so what it started ends, the process going after
    /// <paramref name="limit"/> (<see cref="EndLimit"/> unless given: the whole of what its end waits for) at the latest.
    /// When <paramref name="kept"/> returns true, the process stays alive (used when a relay follows an update). Null
    /// where the system has no such signal.</summary>
    internal static System.Runtime.InteropServices.PosixSignalRegistration? EndOnSignal(Action end, TimeSpan? limit = null, Func<bool>? kept = null)
    {
        try
        {
            return System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                if (kept?.Invoke() == true)
                {
                    return;
                }
                end();
                IdeErrors.Observe(ExitOnceEndedAsync(limit ?? EndLimit));
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary><c>--mcp [FOLDER]</c>: an agent's own headless IDE on standard input and output, trusting its folder and
    /// asking no consent questions. Its MCP server starts immediately so <c>initialize</c> and <c>tools/list</c> answer
    /// while Avalonia initializes; tool calls wait until the headless window exists and workspace opening has begun
    /// (individual workspace and code tools then wait on <see cref="EditorWindow.WorkspaceOpened"/>). Native fd 1 is
    /// isolated on Unix so native library output cannot corrupt JSON-RPC framing.</summary>
    public static int RunStdio(LaunchArguments launch)
    {
        Stream input = Console.OpenStandardInput();
        // Standard output is the protocol's alone, on every system: what else writes there (a library, a program started with
        // nothing redirected, the C library) goes to the log, said as written to the standard output.
        Stream output = IdeLog.TakeForProtocol();
        // Nobody sees its window: nothing in it moves by itself, so it draws a frame only as something changes.
        EditorApplication.StandsStill = true;

        bool startServers = StartsLanguageServer;
        WorkspaceTrust.TrustEverything();
        // The person's JDKs, as their own window has them; what an agent adds is this run's alone.
        WayfarerWanderer.Jvm.JdkEnvironment.Current = WayfarerWanderer.Jvm.JdkEnvironment.In(Shell.State.StateStore.DefaultRoot, keeps: false);

        using CancellationTokenSource done = new();
        TaskCompletionSource<(EditorWindow Window, WayfarerTools Tools)> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AgentConnection connection = new(done.Token, attached: false);
        Exception? serverFault = null;

        IdeErrors.Observe(BackgroundWork.Unheld(async () =>
        {
            try
            {
                await using Stream protocolOut = output;
                McpServer server = McpServer.Create(new PeerTransport(new StreamServerTransport(input, protocolOut, McpNames.Server)), Options(ready.Task, connection));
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

        using System.Runtime.InteropServices.PosixSignalRegistration? terminated = EndOnSignal(() => ended.TrySetResult());

        EditorWindow? window = null;
        try
        {
            Program.BuildAvaloniaApp()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            UiThread.Own();
            BackgroundWork.Install(work => Dispatcher.UIThread.Post(work));

            EditorWindow.StartsLanguageServersOnOpen = startServers;
            window = new(null)
            {
                Width = 1600,
                Height = 1000,
                AgentsUnattended = true,
                AgentsAllowed = false,
            };
            window.Show();
            if (launch.Folder is { } folder)
            {
                IdeErrors.Observe(window.OpenWorkspaceAsync(folder));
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

        bool closedCleanly = false;
        using CancellationTokenSource closed = new(TimeSpan.FromSeconds(10));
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
        IdeLog.Flush();
        return serverFault is not null || !closedCleanly ? 1 : 0;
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
            (EditorWindow window, WayfarerTools tools) = await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            ConnectedTool connected = new(inner, window, connection, tools);
            return await connected.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The process gone, however far its end got, <paramref name="limit"/> after the system asked it to end.</summary>
    private static async Task ExitOnceEndedAsync(TimeSpan limit)
    {
        await Task.Delay(limit);
        Environment.Exit(143);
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

        EditorWindow window = new(null) { Width = 1600, Height = 1000, AgentsUnattended = true, AgentsAllowed = launch.ListenForAgents };
        window.Show();
        if (launch.Folder is { } folder)
        {
            IdeErrors.Observe(window.OpenWorkspaceAsync(folder));
        }

        using CancellationTokenSource done = new();
        using System.Runtime.InteropServices.PosixSignalRegistration? terminated = EndOnSignal(() => UiThread.Post(done.Cancel));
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
        using CancellationTokenSource closed = new(TimeSpan.FromSeconds(10));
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
    internal static void RemoveStale()
    {
        if (FoundSocketFolder() is not { } sockets)
        {
            return;
        }
        foreach (string path in Directory.EnumerateFiles(sockets))
        {
            if (Path.GetExtension(path) is ".sock" or ".folder" or ".relay" or ".ending" or ".follow" or ".held" or ".session"
                && !path.EndsWith(AtomicFile.Temporary, StringComparison.Ordinal)
                && ProcessOf(path) is int pid && !DotnetProcesses.Runs(pid))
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
