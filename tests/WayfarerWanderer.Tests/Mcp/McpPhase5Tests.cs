using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Updates;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 5 coverage: standalone <c>--mcp [FOLDER]</c> headless stdio IDE, update-following
/// <see cref="RelayTransport"/>/<see cref="RelaySession"/>, updater relay coordination, <see cref="JvmUiInspector"/>
/// mutual-auth loopback Java agent &amp; password redaction, and unified <c>app_*</c> consent/target parsing.</summary>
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
        string state = TestFolders.Create("wayfarer-mcp-stdio-");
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

            // Standalone --mcp never opens an external AgentSocket in the child's isolated socket folder.
            string childSocketDir = UserTemporary.Of(state, McpNames.SocketFolder);
            Assert.False(Directory.Exists(childSocketDir) && Directory.GetFiles(childSocketDir, "*.sock").Length > 0);

            CallToolResult ws = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(ws.IsError != true, McpWindowTests.Text(ws));
            JsonElement wsJson = McpWindowTests.Json(ws);
            Assert.Equal(folder, wsJson.GetProperty("folder").GetString());
            Assert.Equal("trusted", wsJson.GetProperty("trust").GetString());

            // An agent's own Wayfarer lists every tool but those that mean something only beside a person.
            string[] built = [.. McpHost.Tools.Select(t => t.ProtocolTool.Name).Where(t => !McpTools.AttachedOnly.Contains(t)).Order(StringComparer.Ordinal)];
            Assert.Equal(built, tools.Select(t => t.Name).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(tools, t => t.Name == McpTools.RequestFullAccess);
            Assert.DoesNotContain("request_full_access", agent.ServerInstructions, StringComparison.Ordinal);
            Assert.Contains("--mcp [FOLDER]", agent.ServerInstructions, StringComparison.Ordinal);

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
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    [Fact]
    public async Task StandaloneMcpKeepsRawStdoutStrictlyJsonRpcAndExitsCleanlyOnSigterm()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX SIGTERM check is Unix-only.");
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-mcp-framing-");
        Process proc = StartStandalone(folder, state, new Dictionary<string, string>
        {
            [McpNames.LanguageServerVariable] = "off",
        });
        try
        {
            await proc.StandardInput.WriteLineAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"raw\",\"version\":\"1\"}}}");
            await proc.StandardInput.FlushAsync(Cancel);

            string? reply = await proc.StandardOutput.ReadLineAsync(Cancel);
            Assert.NotNull(reply);
            using JsonDocument parsed = JsonDocument.Parse(reply);
            Assert.Equal("2.0", parsed.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, parsed.RootElement.GetProperty("id").GetInt32());

            using (Process kill = Process.Start("kill", ["-TERM", proc.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])!)
            {
                await kill.WaitForExitAsync(Cancel);
            }
            string trailing = await proc.StandardOutput.ReadToEndAsync(Cancel);
            Assert.Equal(string.Empty, trailing.Trim());
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(15) * TestRun.TimeScale);
            await proc.WaitForExitAsync(limit.Token);
            Assert.Equal(0, proc.ExitCode);
        }
        finally
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            proc.Dispose();
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    [Fact]
    public async Task StandaloneMcpRefusesInvalidLanguageServerVariable()
    {
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-mcp-badenv-");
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
            limit.CancelAfter(TimeSpan.FromSeconds(15) * TestRun.TimeScale);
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
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    [Fact]
    public void RelaySessionRoundTripsAndRejectsMalformedJsonAndInvalidBase64()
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
        Assert.Throws<FormatException>(() => RelaySession.Read("{\"tools\":\"a\",\"carried\":[],\"begun\":\"!!!not-base64!!!\"}"));
    }

    [Fact]
    public void CheckVariablesRejectsArbitraryRelaySessionPathAndIgnoresOutsideAttach()
    {
        string temp = TestFolders.Create("wayfarer-session-guard-");
        string victim = Path.Combine(temp, "precious.txt");
        File.WriteAllText(victim, "keep me");
        string? prior = Environment.GetEnvironmentVariable(McpNames.RelaySessionVariable);
        try
        {
            // Outside --mcp-attach, WAYFARER_RELAY_SESSION must NOT be consumed or delete the file.
            Environment.SetEnvironmentVariable(McpNames.RelaySessionVariable, victim);
            McpProxy.CheckVariables(acceptRelaySession: false);
            Assert.True(File.Exists(victim));

            // Inside --mcp-attach, an arbitrary path outside the private socket directory is refused and NOT deleted.
            Environment.SetEnvironmentVariable(McpNames.RelaySessionVariable, victim);
            Assert.Throws<FormatException>(() => McpProxy.CheckVariables(acceptRelaySession: true));
            Assert.True(File.Exists(victim));
        }
        finally
        {
            Environment.SetEnvironmentVariable(McpNames.RelaySessionVariable, prior);
            TestFolders.Delete(temp);
        }
    }

    [Fact]
    public async Task RelayTransportFreezesForwardedWithErrorCarriesUnforwardedAndResumesSilently()
    {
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

        JsonRpcMessage m1 = await transport1.MessageReader.ReadAsync(Cancel);
        JsonRpcMessage m2 = await transport1.MessageReader.ReadAsync(Cancel);
        JsonRpcMessage m3 = await transport1.MessageReader.ReadAsync(Cancel);
        Assert.IsType<JsonRpcRequest>(m1);
        Assert.IsType<JsonRpcRequest>(m2);
        Assert.IsType<JsonRpcRequest>(m3);

        // Answer initialize (id 1) so initializeAnswered becomes true; atomically mark id 2 forwarded; leave id 3 unforwarded.
        await transport1.SendMessageAsync(new JsonRpcResponse { Id = new RequestId(1), Result = new JsonObject { ["protocolVersion"] = "2025-03-26" } }, Cancel);
        Assert.True(transport1.TryForward(new RequestId(2), () => "started", out string? started));
        Assert.Equal("started", started);

        RelaySession frozen = transport1.Freeze("2025-03-26", "workspace,build", tool => $"interrupted {tool}");
        Assert.False(transport1.TryForward(new RequestId(3), () => "late", out _));
        Assert.Equal("2025-03-26", frozen.Initialize?["protocolVersion"]?.GetValue<string>());
        Assert.Equal("workspace,build", frozen.Tools);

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

        await transport2.SendMessageAsync(new JsonRpcResponse { Id = replayInit.Id, Result = new JsonObject() }, Cancel);
        Assert.True(resumedEventFired);
        Assert.Equal(0, relay2Out.Length);

        await transport2.SendMessageAsync(new JsonRpcResponse { Id = new RequestId(3), Result = new JsonObject { ["ok"] = true } }, Cancel);
        string agentGot = Encoding.UTF8.GetString(relay2Out.ToArray());
        Assert.Contains("\"id\":3", agentGot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelayTransportDoesNotDuplicateUnansweredInitializeOnFreeze()
    {
        using AnonymousPipeServerStream toRelay = new(PipeDirection.Out);
        using AnonymousPipeClientStream relayIn = new(PipeDirection.In, toRelay.ClientSafePipeHandle);
        using MemoryStream relayOut = new();

        RelayTransport transport = new(relayIn, relayOut, session: null, useStandardInput: false);
        string initLine = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"agent\",\"version\":\"1.0\"}}}\n";
        await toRelay.WriteAsync(Encoding.UTF8.GetBytes(initLine), Cancel);
        await toRelay.FlushAsync(Cancel);
        Assert.IsType<JsonRpcRequest>(await transport.MessageReader.ReadAsync(Cancel));

        // Freeze BEFORE initialize is answered: Initialize must be null and the real request carried verbatim once.
        RelaySession frozen = transport.Freeze("2025-03-26", "workspace", tool => tool);
        Assert.Null(frozen.Initialize);
        Assert.Single(frozen.Carried);
        Assert.Contains("\"method\":\"initialize\"", frozen.Carried[0], StringComparison.Ordinal);
        toRelay.Dispose();
    }

    [Fact]
    public void RelayOrderFilesAndUpdaterBlockingProcessesFilterRelaysOnUnix()
    {
        string state = TestFolders.Create("wayfarer-relay-order-");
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

            // Fake updater seeing both a relay PID (pid) and a non-relay PID (999999).
            FakeUpdater updater = new([pid, 999999]);
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal([pid, 999999], updater.BlockingProcesses());
            }
            else
            {
                Assert.Equal([999999], updater.BlockingProcesses());
                updater.HoldRelays();
                Assert.True(File.Exists(McpProxy.FollowFile(sockets, pid)));
                updater.LetRelaysGo();
                Assert.False(File.Exists(McpProxy.FollowFile(sockets, pid)));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", priorState);
            TestFolders.Delete(state);
        }
    }

    /// <summary>Claude Desktop starts its servers without XDG_RUNTIME_DIR: the relay still says it is one where the
    /// person's window, which has it, looks, so it follows an update rather than holding it back for good.</summary>
    [Fact]
    public void RelayStartedWithoutTheRuntimeVariableDoesNotHoldBackAnUpdate()
    {
        string? runtime = OperatingSystem.IsLinux() ? $"/run/user/{Libc.EffectiveUserId()}" : null;
        if (!Directory.Exists(runtime))
        {
            Assert.Skip("This login has no /run/user folder");
            return;
        }
        string state = TestFolders.Create("wayfarer-relay-runtime-");
        string? priorState = Environment.GetEnvironmentVariable("WAYFARER_SETTINGS");
        string? priorRuntime = Environment.GetEnvironmentVariable(SocketFolders.RuntimeVariable);
        Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", state);
        string? relaySockets = null;
        string? windowSockets = null;
        try
        {
            int pid = Environment.ProcessId;
            Environment.SetEnvironmentVariable(SocketFolders.RuntimeVariable, null);
            relaySockets = McpHost.OwnSocketFolder();
            File.WriteAllText(McpProxy.RelayFile(relaySockets, pid), "/tmp/some-folder");

            Environment.SetEnvironmentVariable(SocketFolders.RuntimeVariable, runtime);
            windowSockets = McpHost.OwnSocketFolder();
            Assert.Equal("/tmp/some-folder", McpProxy.RelayAt(pid));
            Assert.Empty(new FakeUpdater([pid]).BlockingProcesses());
        }
        finally
        {
            Environment.SetEnvironmentVariable(SocketFolders.RuntimeVariable, priorRuntime);
            Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", priorState);
            foreach (string sockets in new[] { relaySockets, windowSockets }.OfType<string>().Distinct())
            {
                Directory.Delete(sockets, recursive: true);
            }
            TestFolders.Delete(state);
        }
    }

    [Fact]
    public void AppTargetParserAndConsentClassifyBlankAndInvalidValuesSafely()
    {
        static IDictionary<string, JsonElement> Args(string? app) =>
            app is null
                ? new Dictionary<string, JsonElement>()
                : new Dictionary<string, JsonElement> { ["app"] = JsonDocument.Parse(JsonSerializer.Serialize(app)).RootElement.Clone() };

        // Valid targets match identically across parser and consent.
        Assert.True(WayfarerTools.TryParseAppTarget(null, out WayfarerTools.AppTarget tNull) && tNull == WayfarerTools.AppTarget.Ide);
        Assert.True(WayfarerTools.TryParseAppTarget("ide", out WayfarerTools.AppTarget tIde) && tIde == WayfarerTools.AppTarget.Ide);
        Assert.True(WayfarerTools.TryParseAppTarget("run", out WayfarerTools.AppTarget tRun) && tRun == WayfarerTools.AppTarget.Run);
        Assert.True(WayfarerTools.TryParseAppTarget("debug", out WayfarerTools.AppTarget tDebug) && tDebug == WayfarerTools.AppTarget.Debug);

        // Blank, whitespace, and unknown strings are rejected by parser, refused before prompting, and never downgrade OnOwnWindows.
        foreach (string bad in new[] { "", "   ", "bogus" })
        {
            Assert.False(WayfarerTools.TryParseAppTarget(bad, out _));
            Assert.NotNull(AgentConnection.InvalidAppTarget(McpTools.AppClick, Args(bad)));
            Assert.True(AgentConnection.OnOwnWindows(McpTools.AppClick, Args(bad)));
        }
        Assert.True(AgentConnection.OnOwnWindows(McpTools.AppClick, Args(null)));
        Assert.True(AgentConnection.OnOwnWindows(McpTools.AppClick, Args("ide")));
        Assert.False(AgentConnection.OnOwnWindows(McpTools.AppClick, Args("run")));
        Assert.False(AgentConnection.OnOwnWindows(McpTools.AppClick, Args("debug")));
        Assert.Null(AgentConnection.InvalidAppTarget(McpTools.AppClick, Args("run")));
    }

    [Fact]
    public async Task JvmUiInspectorMutualAuthRedactsPasswordsAndRejectsMalformedRequests()
    {
        string state = TestFolders.Create("wayfarer-inspector-state-");
        string work = TestFolders.Create("wayfarer-inspector-app-");
        string toolingHome = JdkEnvironment.Current.FindTooling().Home;
        string java = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        string javac = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");

        string jar = await JvmUiInspector.EnsureAgentJarAsync(toolingHome, Cancel);
        Assert.True(File.Exists(jar));

        // 1. Live JVM with -javaagent: verifies mutual HMAC handshake, valid commands, and rejection of bad auth / malformed JSON.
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

            // Unauthenticated client sending wrong auth HMAC gets disconnected with no reply.
            int port = Assert.NotNull(inspector.Port);
            using TcpClient rogue = new();
            await rogue.ConnectAsync("127.0.0.1", port, Cancel);
            await using NetworkStream stream = rogue.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"nonce\":\"0123456789abcdef0123456789abcdef\"}\n"), Cancel);
            await stream.FlushAsync(Cancel);
            using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
            string? proofLine = await reader.ReadLineAsync(Cancel);
            Assert.NotNull(proofLine);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"auth\":\"deadbeef\",\"body\":\"{\\\"command\\\":\\\"windows\\\"}\"}\n"), Cancel);
            await stream.FlushAsync(Cancel);
            Assert.Null(await reader.ReadLineAsync(Cancel));
        }
        finally
        {
            if (!jvm.HasExited) jvm.Kill(entireProcessTree: true);
            await jvm.WaitForExitAsync(Cancel);
        }

        // 2. Verify password redaction, key chord parsing, and strict JSON parser inside the compiled agent jar.
        string probeSource = Path.Combine(work, "AgentProbe.java");
        await File.WriteAllTextAsync(probeSource, """
            import java.lang.reflect.*;
            import javax.swing.*;
            public class AgentProbe {
                public static void main(String[] args) throws Exception {
                    JPasswordField pw = new JPasswordField("s3cr3t-pw");
                    pw.setName("passField");
                    JTextField tf = new JTextField("hello");
                    tf.setName("userField");
                    Class<?> agent = Class.forName("WayfarerUiInspector");
                    Method swingText = agent.getDeclaredMethod("swingText", java.awt.Component.class);
                    swingText.setAccessible(true);
                    if (swingText.invoke(null, pw) != null) throw new AssertionError("JPasswordField text leaked!");
                    if (!"hello".equals(swingText.invoke(null, tf))) throw new AssertionError("JTextField text missing!");

                    Method matchesSwing = agent.getDeclaredMethod("matchesSwing", java.awt.Component.class, String.class);
                    matchesSwing.setAccessible(true);
                    if (Boolean.TRUE.equals(matchesSwing.invoke(null, pw, "\"s3cr3t-pw\""))) throw new AssertionError("Password matched selector!");
                    if (!Boolean.TRUE.equals(matchesSwing.invoke(null, pw, "#passField"))) throw new AssertionError("Name selector failed!");

                    Class<?> json = Class.forName("WayfarerUiInspector$Json");
                    Method parse = json.getDeclaredMethod("parseObject", String.class);
                    parse.setAccessible(true);
                    for (String bad : new String[]{"{\"a\":tru}", "{\"a\":1} trailing", "{\"a\":\"\\u12\"}", "{\"a\":\"\\q\"}"}) {
                        try {
                            parse.invoke(null, bad);
                            throw new AssertionError("Accepted malformed JSON: " + bad);
                        } catch (InvocationTargetException expected) {
                            if (!(expected.getCause() instanceof IllegalArgumentException)) throw expected;
                        }
                    }
                    System.out.println("PROBE_OK");
                }
            }
            """, Cancel);
        ProcessResult probeCompiled = await new ChildProcessRunner().RunAsync(
            ChildProcesses.Command(javac, ["-cp", jar, probeSource], work), cancellationToken: Cancel);
        Assert.Equal(0, probeCompiled.ExitCode);
        ProcessResult probeRun = await new ChildProcessRunner().RunAsync(
            ChildProcesses.Command(java, ["-Djava.awt.headless=true", "-cp", jar + Path.PathSeparator + work, "AgentProbe"], work),
            cancellationToken: Cancel);
        Assert.Equal(0, probeRun.ExitCode);
        Assert.Contains(probeRun.Output, l => l.Line == "PROBE_OK");

        // 3. Verify client rejects a rogue loopback server whose proof does not match the launch token.
        using TcpListener fakeServer = new(IPAddress.Loopback, 0);
        fakeServer.Start();
        int fakePort = ((IPEndPoint)fakeServer.LocalEndpoint).Port;
        Task acceptTask = Task.Run(async () =>
        {
            using TcpClient accepted = await fakeServer.AcceptTcpClientAsync(Cancel);
            await using NetworkStream s = accepted.GetStream();
            using StreamReader r = new(s, Encoding.UTF8, leaveOpen: true);
            _ = await r.ReadLineAsync(Cancel);
            await s.WriteAsync(Encoding.UTF8.GetBytes("{\"proof\":\"0000000000000000\"}\n"), Cancel);
            await s.FlushAsync(Cancel);
        }, Cancel);
        using JvmUiInspector spoofCheck = JvmUiInspector.Create(state);
        string endpoint = spoofCheck.AgentArgument(jar).Split('=', 2)[1];
        File.WriteAllText(endpoint + ".port", fakePort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        InvalidOperationException spoofErr = await Assert.ThrowsAsync<InvalidOperationException>(
            () => spoofCheck.RequestAsync("windows", null, Cancel));
        Assert.Contains("authentication", spoofErr.Message, StringComparison.OrdinalIgnoreCase);
        await acceptTask;

        TestFolders.Delete(work);
        TestFolders.Delete(state);
    }

    [Fact]
    public void JvmUiInspectorSupportsTargetRequiresEstablishedJava17Plus()
    {
        string toolingHome = JdkEnvironment.Current.FindTooling().Home;
        string javaExe = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        Assert.True(JvmUiInspector.SupportsJavaExecutable(javaExe));
        Assert.False(JvmUiInspector.SupportsJavaExecutable("/nonexistent/bin/java"));

        JvmModule unknownJdk = new(
            "unknown", "unknown", "/tmp/proj",
            new JvmToolchain(null, 21, null), new JvmToolchain(null, 21, null), new JvmToolchain(null, 21, null), [], []) { Key = TestKeys.Module("unknown") };
        JvmModule realJdk = unknownJdk with
        {
            Id = "modern",
            Name = "modern",
            RuntimeToolchain = new JvmToolchain(toolingHome, 21, null),
        };
        WorkspaceSnapshot snap = new(1, "/tmp/proj", JvmBuildSystem.Maven, "/tmp/proj/pom.xml", new JvmToolchain(toolingHome, 21, null), [unknownJdk, realJdk]);

        // Unestablished JDK home returns false rather than risking injecting a Java 17 agent into Java 11.
        Assert.False(JvmUiInspector.SupportsTarget(snap, new JvmLaunchConfiguration { Module = "unknown", MainClass = "Main" }));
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

            McpException blankApp = await Assert.ThrowsAsync<McpException>(
                () => tools.AppWindowsList(app: "   ", cancel: Cancel));
            Assert.Contains("ide, run or debug", blankApp.Message, StringComparison.Ordinal);

            IReadOnlyList<AppWindowInfo> ideWindows = await tools.AppWindowsList(app: "ide", cancel: Cancel);
            Assert.NotEmpty(ideWindows);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    private sealed class FakeUpdater(IReadOnlyList<int> processes) : Updater
    {
        public override string Installed => "/tmp/fake-install";
        public override IReadOnlyList<int> OtherProcesses() => processes;
        protected override Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel) =>
            Task.FromResult<UpdateOutcome>(new UpdateOutcome.Unavailable("fake"));
        public override void Install(bool restart) { }
        public override Task DiscardAsync() => Task.CompletedTask;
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
        start.Environment[McpNames.StartVariable] = "headless";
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
        limit.CancelAfter(TimeSpan.FromSeconds(20) * TestRun.TimeScale);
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
