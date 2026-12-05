using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 5 coverage: standalone <c>--mcp [FOLDER]</c> headless stdio IDE, update-following
/// <see cref="RelayTransport"/>/<see cref="RelaySession"/> and relay order files, <see cref="JvmUiInspector"/>
/// loopback Java agent for Swing/JavaFX <c>app_*</c>, and <c>SettingsDialog.Mcp</c> copy.</summary>
[Collection(JvmTrustCollection.Name)]
public class McpPhase5Tests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StandaloneMcpServesStdioWithoutPromptsOrSocketAndTrustsFolder()
    {
        string folder = McpWindowTests.Folder();
        File.WriteAllText(Path.Combine(folder, "demo.iml"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <content url="file://$MODULE_DIR$">
                  <sourceFolder url="file://$MODULE_DIR$" isTestSource="false" />
                </content>
                <orderEntry type="inheritedJdk" />
                <orderEntry type="sourceFolder" forTests="false" />
              </component>
            </module>
            """);
        string state = Directory.CreateTempSubdirectory("wayfarer-mcp-stdio-").FullName;
        Process proc = StartStandalone(folder, state, new Dictionary<string, string>
        {
            [McpNames.LanguageServerVariable] = "off",
        });
        try
        {
            await using McpClient agent = await McpClient.CreateAsync(
                new StreamClientTransport(proc.StandardInput.BaseStream, proc.StandardOutput.BaseStream),
                cancellationToken: Cancel);

            IList<McpClientTool> tools = await agent.ListToolsAsync(cancellationToken: Cancel);
            Assert.Contains(tools, t => t.Name == McpTools.Workspace);
            Assert.Contains(tools, t => t.Name == McpTools.Edit);
            Assert.Contains(tools, t => t.Name == McpTools.Usages);
            Assert.Contains(tools, t => t.Name == McpTools.DebugAttach);

            // Standalone --mcp never opens an external AgentSocket.
            string socketDir = Path.Combine(state, McpNames.SocketFolder);
            Assert.False(Directory.Exists(socketDir) && Directory.GetFiles(socketDir, "*.sock").Length > 0);

            CallToolResult ws = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(ws.IsError != true, McpWindowTests.Text(ws));
            JsonElement wsJson = McpWindowTests.Json(ws);
            Assert.Equal(folder, wsJson.GetProperty("folder").GetString());
            Assert.Equal("trusted", wsJson.GetProperty("trust").GetString());

            CallToolResult access = await agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel);
            Assert.True(access.IsError != true, McpWindowTests.Text(access));
            Assert.Contains("--mcp", McpWindowTests.Text(access), StringComparison.Ordinal);

            CallToolResult before = await agent.CallToolAsync(McpTools.EditorText,
                new Dictionary<string, object?> { ["path"] = "Main.java" }, cancellationToken: Cancel);
            Assert.Equal("     1\tclass Main {}", McpWindowTests.Text(before));

            // Mutating tools run without interactive consent prompts on --mcp.
            CallToolResult edited = await agent.CallToolAsync(McpTools.Edit,
                new Dictionary<string, object?>
                {
                    ["path"] = "Main.java",
                    ["oldText"] = "class Main {}",
                    ["newText"] = "class Main { int x = 1; }",
                }, cancellationToken: Cancel);
            Assert.True(edited.IsError != true, McpWindowTests.Text(edited));

            CallToolResult after = await agent.CallToolAsync(McpTools.EditorText,
                new Dictionary<string, object?> { ["path"] = "Main.java" }, cancellationToken: Cancel);
            Assert.Equal("     1\tclass Main { int x = 1; }", McpWindowTests.Text(after));
        }
        finally
        {
            await StopStandaloneAsync(proc);
            Directory.Delete(folder, recursive: true);
            Directory.Delete(state, recursive: true);
        }
    }

    [Fact]
    public async Task StandaloneMcpRefusesInvalidLanguageServerVariable()
    {
        string folder = McpWindowTests.Folder();
        string state = Directory.CreateTempSubdirectory("wayfarer-mcp-badenv-").FullName;
        Process proc = StartStandalone(folder, state, new Dictionary<string, string>
        {
            [McpNames.LanguageServerVariable] = "bogus",
        });
        try
        {
            proc.StandardInput.Close();
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(Cancel);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(Cancel);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            await proc.WaitForExitAsync(limit.Token);
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            Assert.Equal(2, proc.ExitCode);
            Assert.Equal(string.Empty, stdout);
            Assert.Contains(McpNames.LanguageServerVariable, stderr, StringComparison.Ordinal);
        }
        finally
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            proc.Dispose();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(state, recursive: true);
        }
    }

    [Fact]
    public void RelaySessionRoundTripsAndRejectsMalformedJson()
    {
        JsonObject init = new()
        {
            ["protocolVersion"] = "2025-03-26",
            ["clientInfo"] = new JsonObject { ["name"] = "test-agent", ["version"] = "1.0" },
        };
        RelaySession original = new(
            init,
            "workspace,editor_text",
            ["{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/list\"}"],
            Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\"")));

        RelaySession restored = RelaySession.Read(Encoding.UTF8.GetString(original.Written()));
        Assert.Equal("2025-03-26", restored.Initialize?["protocolVersion"]?.GetValue<string>());
        Assert.Equal("test-agent", restored.Initialize?["clientInfo"]?["name"]?.GetValue<string>());
        Assert.Equal("workspace,editor_text", restored.Tools);
        Assert.Equal(["{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/list\"}"], restored.Carried);
        Assert.Equal(original.Begun, restored.Begun);

        Assert.Throws<FormatException>(() => RelaySession.Read("not json"));
        Assert.Throws<FormatException>(() => RelaySession.Read("{\"tools\":\"a\"}"));
    }

    [Fact]
    public async Task RelayTransportFreezesForwardedWithErrorCarriesUnforwardedAndResumesSilently()
    {
        // Pipe 1: agent -> relay1, relay1 -> agent (close writer before reader so reader's background Read exits cleanly on EOF).
        using AnonymousPipeServerStream toRelay1 = new(PipeDirection.Out);
        using AnonymousPipeClientStream relay1In = new(PipeDirection.In, toRelay1.ClientSafePipeHandle);
        using MemoryStream relay1Out = new();

        RelayTransport transport1 = new(relay1In, relay1Out, session: null, useStandardInput: false);

        string initLine = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"agent\",\"version\":\"1.0\"}}}\n";
        string forwardedLine = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"build\",\"arguments\":{}}}\n";
        string carriedLine = "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"workspace\",\"arguments\":{}}}\n";

        byte[] initialBytes = Encoding.UTF8.GetBytes(initLine + forwardedLine + carriedLine);
        await toRelay1.WriteAsync(initialBytes, Cancel);
        await toRelay1.FlushAsync(Cancel);

        // Drain all 3 parsed messages from transport1 so unanswered[] holds them.
        JsonRpcMessage m1 = await transport1.MessageReader.ReadAsync(Cancel);
        JsonRpcMessage m2 = await transport1.MessageReader.ReadAsync(Cancel);
        JsonRpcMessage m3 = await transport1.MessageReader.ReadAsync(Cancel);
        Assert.IsType<JsonRpcRequest>(m1);
        Assert.IsType<JsonRpcRequest>(m2);
        Assert.IsType<JsonRpcRequest>(m3);

        // Answer initialize (id 1) so it leaves unanswered; mark id 2 as forwarded; leave id 3 unforwarded.
        await transport1.SendMessageAsync(new JsonRpcResponse { Id = new RequestId(1), Result = new JsonObject { ["protocolVersion"] = "2025-03-26" } }, Cancel);
        Assert.True(transport1.Forwarding(new RequestId(2)));

        RelaySession frozen = transport1.Freeze("2025-03-26", "workspace,build", tool => $"interrupted {tool}");
        Assert.False(transport1.Forwarding(new RequestId(3)));
        Assert.Equal("2025-03-26", frozen.Initialize?["protocolVersion"]?.GetValue<string>());
        Assert.Equal("workspace,build", frozen.Tools);

        // Unforwarded request id 3 is carried over; forwarded request id 2 received an error response on relay1Out.
        Assert.Single(frozen.Carried);
        Assert.Contains("\"id\":3", frozen.Carried[0], StringComparison.Ordinal);

        string writtenOut = Encoding.UTF8.GetString(relay1Out.ToArray());
        Assert.Contains("\"id\":2", writtenOut, StringComparison.Ordinal);
        Assert.Contains("interrupted build", writtenOut, StringComparison.Ordinal);
        toRelay1.Dispose();

        // Resume in transport2: replay synthetic initialize + initialized + carried id 3.
        using MemoryStream relay2In = new();
        using MemoryStream relay2Out = new();
        bool resumedEventFired = false;

        RelayTransport transport2 = new(relay2In, relay2Out, frozen, useStandardInput: false);
        transport2.Resumed += () => resumedEventFired = true;

        JsonRpcRequest replayInit = Assert.IsType<JsonRpcRequest>(await transport2.MessageReader.ReadAsync(Cancel));
        Assert.Equal(RequestMethods.Initialize, replayInit.Method);
        JsonRpcNotification replayInitialized = Assert.IsType<JsonRpcNotification>(await transport2.MessageReader.ReadAsync(Cancel));
        Assert.Equal(NotificationMethods.InitializedNotification, replayInitialized.Method);
        JsonRpcRequest replayedCall = Assert.IsType<JsonRpcRequest>(await transport2.MessageReader.ReadAsync(Cancel));
        Assert.Equal(new RequestId(3), replayedCall.Id);

        // Answering the synthetic initialize must NOT be written back to the agent, and must raise Resumed.
        await transport2.SendMessageAsync(new JsonRpcResponse { Id = replayInit.Id, Result = new JsonObject() }, Cancel);
        Assert.True(resumedEventFired);
        Assert.Equal(0, relay2Out.Length);

        // Answering the carried id 3 DOES reach the agent.
        await transport2.SendMessageAsync(new JsonRpcResponse { Id = new RequestId(3), Result = new JsonObject { ["ok"] = true } }, Cancel);
        string agentGot = Encoding.UTF8.GetString(relay2Out.ToArray());
        Assert.Contains("\"id\":3", agentGot, StringComparison.Ordinal);
    }

    [Fact]
    public void RelayOrderFilesAnnounceHoldAndRelease()
    {
        string state = Directory.CreateTempSubdirectory("wayfarer-relay-order-").FullName;
        string? priorState = Environment.GetEnvironmentVariable("WAYFARER_SETTINGS");
        Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", state);
        try
        {
            string sockets = McpHost.OwnSocketFolder();
            int pid = Environment.ProcessId;
            string relayFile = Path.Combine(sockets, $"{pid}.relay");
            File.WriteAllText(relayFile, "/tmp/some-folder");
            Assert.Equal("/tmp/some-folder", McpProxy.RelayAt(pid));

            McpProxy.OrderFollowing(pid);
            Assert.True(File.Exists(McpProxy.FollowFile(sockets, pid)));
            Assert.False(McpProxy.LetGo(pid));

            File.WriteAllText(McpProxy.HeldFile(sockets, pid), "");
            Assert.True(McpProxy.LetGo(pid));

            McpProxy.Unordered(pid);
            Assert.False(File.Exists(McpProxy.FollowFile(sockets, pid)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", priorState);
            Directory.Delete(state, recursive: true);
        }
    }

    [Fact]
    public async Task JvmUiInspectorCompilesAgentServesLoopbackAndRejectsWrongToken()
    {
        string state = Directory.CreateTempSubdirectory("wayfarer-inspector-state-").FullName;
        string work = Directory.CreateTempSubdirectory("wayfarer-inspector-app-").FullName;
        string toolingHome = ToolingJvms.Find().Home;
        string java = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        string javac = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");

        string jar = await JvmUiInspector.EnsureAgentJarAsync(toolingHome, Cancel);
        Assert.True(File.Exists(jar));

        string appSource = Path.Combine(work, "DemoApp.java");
        await File.WriteAllTextAsync(appSource, """
            public class DemoApp {
                public static void main(String[] args) throws Exception {
                    System.out.println("READY");
                    System.out.flush();
                    Thread.sleep(60000);
                }
            }
            """, Cancel);
        ProcessResult compiled = await new ChildProcessRunner().RunAsync(
            ChildProcesses.Command(javac, [appSource], work), cancellationToken: Cancel);
        Assert.Equal(0, compiled.ExitCode);

        using JvmUiInspector inspector = JvmUiInspector.Create(state);
        ProcessStartInfo start = ChildProcesses.Command(java, [inspector.AgentArgument(jar), "-cp", work, "DemoApp"], work);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using Process jvm = Process.Start(start)!;
        try
        {
            string? ready = await jvm.StandardOutput.ReadLineAsync(Cancel);
            Assert.Equal("READY", ready);

            JsonElement windows = await inspector.RequestAsync("windows", null, Cancel);
            Assert.Equal(JsonValueKind.Array, windows.ValueKind);

            JsonElement tree = await inspector.RequestAsync("tree", new Dictionary<string, object?> { ["depth"] = 4 }, Cancel);
            Assert.Equal(JsonValueKind.String, tree.ValueKind);

            InvalidOperationException unknownErr = await Assert.ThrowsAsync<InvalidOperationException>(
                () => inspector.RequestAsync("no_such_command", null, Cancel));
            Assert.Contains("Unknown inspector command", unknownErr.Message, StringComparison.Ordinal);

            // Verify an unauthenticated / wrong-token request on the same loopback port is rejected.
            int port = Assert.NotNull(inspector.Port);
            using TcpClient rogue = new();
            await rogue.ConnectAsync("127.0.0.1", port, Cancel);
            await using NetworkStream stream = rogue.GetStream();
            byte[] bad = Encoding.UTF8.GetBytes("{\"token\":\"wrong-token\",\"command\":\"windows\"}\n");
            await stream.WriteAsync(bad, Cancel);
            await stream.FlushAsync(Cancel);
            using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
            string? rogueReply = await reader.ReadLineAsync(Cancel);
            Assert.Null(rogueReply);
        }
        finally
        {
            if (!jvm.HasExited) jvm.Kill(entireProcessTree: true);
            await jvm.WaitForExitAsync(Cancel);
            Directory.Delete(work, recursive: true);
            Directory.Delete(state, recursive: true);
        }
    }

    [Fact]
    public void JvmUiInspectorSupportsTargetChecksJavaVersion()
    {
        JvmModule java11 = new(
            "app", "app", "/tmp/proj", [], new JvmClasspath([], [], []),
            new JvmToolchain(null, 11, null), new JvmToolchain(null, 11, null), new JvmToolchain(null, 11, null), [], []);
        JvmModule java21 = java11 with
        {
            Id = "modern",
            Name = "modern",
            RuntimeToolchain = new JvmToolchain(null, 21, null),
            CompileToolchain = new JvmToolchain(null, 21, null),
            ImportToolchain = new JvmToolchain(null, 21, null),
        };
        WorkspaceSnapshot snap = new(1, "/tmp/proj", JvmBuildSystem.Maven, "/tmp/proj/pom.xml", new JvmToolchain(null, 21, null), [java11, java21]);

        Assert.False(JvmUiInspector.SupportsTarget(snap, new JvmLaunchConfiguration { Module = "app", MainClass = "Main" }));
        Assert.True(JvmUiInspector.SupportsTarget(snap, new JvmLaunchConfiguration { Module = "modern", MainClass = "Main" }));
    }

    [AvaloniaFact]
    public async Task AppToolsReportClearErrorsWhenRunOrDebugNotActiveAndRejectUnknownApp()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.AgentsAllowed = false;
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(folder);
            WayfarerTools tools = new(window, new AgentConnection(CancellationToken.None, attached: false));

            McpException noRun = await Assert.ThrowsAsync<McpException>(
                () => tools.AppWindowsList(app: "run", cancel: Cancel));
            Assert.Contains("Run", noRun.Message, StringComparison.Ordinal);

            McpException noDebug = await Assert.ThrowsAsync<McpException>(
                () => tools.AppWindowsList(app: "debug", cancel: Cancel));
            Assert.Contains("Debug", noDebug.Message, StringComparison.Ordinal);

            McpException badApp = await Assert.ThrowsAsync<McpException>(
                () => tools.AppWindowsList(app: "bogus", cancel: Cancel));
            Assert.Contains("ide, run or debug", badApp.Message, StringComparison.Ordinal);

            IReadOnlyList<AppWindowInfo> ideWindows = await tools.AppWindowsList(app: "ide", cancel: Cancel);
            Assert.NotEmpty(ideWindows);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Process StartStandalone(string folder, string state, IReadOnlyDictionary<string, string>? env = null)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App");
        ProcessStartInfo start = new(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        start.ArgumentList.Add(LaunchArguments.McpFlag);
        start.ArgumentList.Add(folder);
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        if (env is not null)
        {
            foreach ((string key, string value) in env)
            {
                start.Environment[key] = value;
            }
        }
        Process process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start WayfarerWanderer.App --mcp");
        if (env is null || !env.TryGetValue(McpNames.LanguageServerVariable, out string? ls) || ls is "on" or "off")
        {
            _ = process.StandardError.ReadToEndAsync(Cancel);
        }
        return process;
    }

    private static async Task StopStandaloneAsync(Process proc)
    {
        try
        {
            proc.StandardInput.Close();
        }
        catch (ObjectDisposedException)
        {
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await proc.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            await proc.WaitForExitAsync(Cancel);
        }
        Assert.Equal(0, proc.ExitCode);
        proc.Dispose();
    }
}
