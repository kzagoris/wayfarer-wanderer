using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.Tests;

/// <summary>An agent's <c>--mcp-attach</c> as the agent starts it, the built app over its standard input and output: with
/// no window open on its folder, its first call starts one (headless here, <c>WAYFARER_START=headless</c>, a window nobody
/// is at, which lets it in unasked), publishes its socket and answers; the agent going ends both. With
/// <c>WAYFARER_LANGUAGE_ACCEPTANCE=1</c>, on the Maven fixture: workspace, outline and a Java call's definition in Kotlin.</summary>
[Collection(JvmTrustCollection.Name)]
public class McpAttachTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheFirstCallStartsAWindowASecondAgentJoinsItAndTheirGoingEndsIt()
    {
        string folder = McpWindowTests.Folder();
        string inside = Directory.CreateDirectory(Path.Combine(folder, "src")).FullName;
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process attach = Start(folder, state);
        Process? second = null;
        try
        {
            await using McpClient agent = await ClientAsync(attach);
            IList<McpClientTool> tools = await agent.ListToolsAsync(cancellationToken: Cancel);
            Assert.Contains(tools, t => t.Name == McpTools.Workspace);
            // Listing joins nothing: no window has started yet.
            Assert.Empty(Sockets(state));
            CallToolResult answered = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(answered.IsError != true, McpWindowTests.Text(answered));
            Assert.Equal(folder, McpWindowTests.Json(answered).GetProperty("folder").GetString());
            string socket = Assert.Single(Sockets(state));
            Assert.Equal(folder, File.ReadAllText(Path.ChangeExtension(socket, ".folder")).Trim());
            CallToolResult text = await agent.CallToolAsync(McpTools.EditorText, new Dictionary<string, object?> { ["path"] = "Main.java" }, cancellationToken: Cancel);
            Assert.Equal("     1\tclass Main {}", McpWindowTests.Text(text));

            // A second agent started in a subfolder joins the already-open window: no second socket starts.
            second = Start(inside, state);
            await using McpClient other = await ClientAsync(second);
            CallToolResult joined = await other.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(joined.IsError != true, McpWindowTests.Text(joined));
            Assert.Equal(folder, McpWindowTests.Json(joined).GetProperty("folder").GetString());
            Assert.Equal(socket, Assert.Single(Sockets(state)));
        }
        finally
        {
            if (second is not null)
            {
                await EndedAsync(second);
            }
            await EndedAsync(attach);
            TestFolders.Delete(folder);
        }
        // Both agents gone, their window went too, and took its socket.
        await WaitAsync(() => Sockets(state).Length == 0, TimeSpan.FromSeconds(30));
        Assert.Empty(Sockets(state));
        TestFolders.Delete(state);
    }

    /// <summary>An agent's open of a folder another window is on goes to that window, by a path relative to its own folder too,
    /// and its later calls stay there; an open that window does not take leaves the agent on its own.</summary>
    [Fact]
    public async Task AnOpenOfAnotherWindowsFolderGoesThereAndTheAgentWorksThereFromThen()
    {
        string root = TestFolders.Create("wayfarer-mcp-two-");
        string first = PathNames.Canonical(Directory.CreateDirectory(Path.Combine(root, "first")).FullName);
        string second = PathNames.Canonical(Directory.CreateDirectory(Path.Combine(root, "second")).FullName);
        File.WriteAllText(Path.Combine(second, "Second.java"), "class Second {}");
        File.WriteAllBytes(Path.Combine(second, "Binary.class"), [0, 1, 2, 0, 0xCA, 0xFE]);
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process one = Start(first, state);
        Process? two = null;
        try
        {
            await using McpClient agent = await ClientAsync(one);
            Assert.Equal(first, await FolderAsync(agent));
            two = Start(second, state);
            await using McpClient other = await ClientAsync(two);
            Assert.Equal(second, await FolderAsync(other));
            Assert.Equal(2, Sockets(state).Length);

            CallToolResult refused = await OpenAsync(agent, Path.Combine("..", "second", "Binary.class"));
            Assert.True(refused.IsError == true, McpWindowTests.Text(refused));
            Assert.Contains("binary", McpWindowTests.Text(refused), StringComparison.Ordinal);
            Assert.Equal(first, await FolderAsync(agent));

            CallToolResult opened = await OpenAsync(agent, Path.Combine("..", "second"));
            Assert.True(opened.IsError != true, McpWindowTests.Text(opened));
            Assert.Equal(second, McpWindowTests.Json(opened).GetProperty("folder").GetString());
            Assert.Equal(second, await FolderAsync(agent));
            Assert.Equal(2, Sockets(state).Length);
        }
        finally
        {
            if (two is not null)
            {
                await EndedAsync(two);
            }
            await EndedAsync(one);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }

        static async Task<string?> FolderAsync(McpClient from)
        {
            CallToolResult said = await from.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(said.IsError != true, McpWindowTests.Text(said));
            return McpWindowTests.Json(said).GetProperty("folder").GetString();
        }

        static async Task<CallToolResult> OpenAsync(McpClient from, string path) =>
            await from.CallToolAsync(McpTools.Open, new Dictionary<string, object?> { ["path"] = path }, cancellationToken: Cancel);
    }

    /// <summary>An agent's client that asks the system to end its server 20 ms after closing the server's input (OpenCode
    /// 1's end) has it end cleanly: exit code 0, and the headless Wayfarer it started ended with it and its socket taken
    /// away (Passenger's McpAttachTests).</summary>
    [Fact]
    public async Task AnAttachTheSystemAsksToEndAsItsInputClosesEndsCleanlyWithTheWindowItStarted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no SIGTERM for an agent's client to send");
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process attach = Start(folder, state);
        try
        {
            McpClient agent = await ClientAsync(attach);
            CallToolResult answered = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(answered.IsError != true, McpWindowTests.Text(answered));
            string socket = Assert.Single(Sockets(state));
            int started = int.Parse(Path.GetFileNameWithoutExtension(socket).Split('-')[0], System.Globalization.CultureInfo.InvariantCulture);

            attach.StandardInput.Close();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(20), "the signal comes as the attach ends on its closed input", Cancel);
            await SignalAsync("-TERM", attach.Id);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await attach.WaitForExitAsync(limit.Token);
            Assert.Equal(0, attach.ExitCode);
            await WaitAsync(() => !Runs(started), TimeSpan.FromSeconds(30));
            Assert.False(Runs(started), "The window the agent started outlived it");
            Assert.Empty(Sockets(state));
        }
        finally
        {
            await EndedAsync(attach);
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    /// <summary>A headless Wayfarer held up past the time its agent's server gives it to end, as on a loaded machine, is ended
    /// by that server, which takes away the socket it left and the file beside it.</summary>
    [Fact]
    public Task AWindowHeldUpAsItsAgentGoesLeavesNoSocket() => LeavesNoSocketAsync((attach, started) =>
    {
        Suspend(started);
        attach.StandardInput.Close();
        return Task.CompletedTask;
    });

    /// <summary>A headless Wayfarer the system asks to end as its window opens leaves no socket for an agent to find.</summary>
    [Fact]
    public Task AWindowTheSystemAsksToEndAsItOpensLeavesNoSocket()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no SIGTERM to ask a program to end with");
        return LeavesNoSocketAsync((_, started) => SignalAsync("-TERM", started));
    }

    /// <summary>Ends the headless Wayfarer an agent's call started as <paramref name="end"/> does as soon as its window
    /// listens, the call given up, and finds its socket and the file beside it gone with it.</summary>
    private static async Task LeavesNoSocketAsync(Func<Process, int, Task> end)
    {
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process attach = Start(folder, state);
        try
        {
            McpClient agent = await ClientAsync(attach);
            using CancellationTokenSource giveUp = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<CallToolResult> waiting = agent.CallToolAsync(McpTools.Workspace, cancellationToken: giveUp.Token).AsTask();
            await WaitAsync(() => Sockets(state).Length > 0, TimeSpan.FromSeconds(60));
            string socket = Assert.Single(Sockets(state));
            string sockets = Path.GetDirectoryName(socket)!;
            int started = int.Parse(Path.GetFileNameWithoutExtension(socket).Split('-')[0], System.Globalization.CultureInfo.InvariantCulture);
            giveUp.Cancel();
            try
            {
                await waiting;
            }
            catch (OperationCanceledException)
            {
                // Given up, unless it was answered just before.
            }

            await end(attach, started);
            await WaitAsync(() => !Runs(started), TimeSpan.FromSeconds(30));
            await Wait.UntilAsync(() => Left().Length == 0, "what the ended window left to be taken away", () => string.Join(", ", Left()), TimeSpan.FromSeconds(10));

            string[] Left() => Directory.Exists(sockets) ? Directory.GetFiles(sockets, $"{started}-*") : [];
        }
        finally
        {
            await EndedAsync(attach);
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    private static async Task SignalAsync(string signal, int process)
    {
        using Process kill = Process.Start("kill", [signal, process.ToString(System.Globalization.CultureInfo.InvariantCulture)])!;
        await kill.WaitForExitAsync(Cancel);
    }

    /// <summary>Stops a process where it stands, as one a loaded machine gives no time.</summary>
    private static void Suspend(int process)
    {
        using Process found = Process.GetProcessById(process);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(0, NtSuspendProcess(found.Handle));
            return;
        }
        using Process stop = Process.Start("kill", ["-STOP", process.ToString(System.Globalization.CultureInfo.InvariantCulture)])!;
        stop.WaitForExit();
        Assert.Equal(0, stop.ExitCode);
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr process);

    /// <summary>Phase 3 end-to-end check over <c>--mcp-attach</c> against a copy of <c>tests/fixtures/jvm/maven</c>:
    /// edit a file, build, run <c>tests_run</c>, set a breakpoint, then <c>debug_start</c> → <c>debug_step</c> →
    /// <c>debug_evaluate</c> → <c>debug_continue</c>.</summary>
    [Fact]
    public async Task AnAgentEditsBuildsTestsAndDebugsTheMavenFixtureOverAttach()
    {
        string root = PathNames.Canonical(WorkspaceImportTests.Copy("maven"));
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(root, "mvnw")))
        {
            File.SetUnixFileMode(Path.Combine(root, "mvnw"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        string appPom = Path.Combine(root, "app", "pom.xml");
        File.WriteAllText(appPom, File.ReadAllText(appPom)
            .Replace("</dependencies>", """
                <dependency>
                  <groupId>org.junit.jupiter</groupId>
                  <artifactId>junit-jupiter</artifactId>
                  <version>5.13.4</version>
                  <scope>test</scope>
                </dependency>
              </dependencies>
              """, StringComparison.Ordinal)
            .Replace("</project>", """
              <build>
                <plugins>
                  <plugin>
                    <artifactId>maven-surefire-plugin</artifactId>
                    <version>3.5.3</version>
                  </plugin>
                </plugins>
              </build>
            </project>
            """, StringComparison.Ordinal));
        string testFolder = Path.Combine(root, "app", "src", "test", "java", "example");
        Directory.CreateDirectory(testFolder);
        File.WriteAllText(Path.Combine(testFolder, "AttachTest.java"), """
            package example;

            import static org.junit.jupiter.api.Assertions.assertTrue;

            import org.junit.jupiter.api.Test;

            class AttachTest {
                @Test
                void executes() {
                    assertTrue(true);
                }
            }
            """);
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process attach = Start(root, state);
        try
        {
            await using McpClient agent = await ClientAsync(attach);
            string main = "app/src/main/java/example/Main.java";

            // 1. Edit Main.java.
            CallToolResult edited = await agent.CallToolAsync(McpTools.Edit, new Dictionary<string, object?>
            {
                ["path"] = main,
                ["oldText"] = "        System.out.println(GreetingKt.message(\"Wayfarer\"));",
                ["newText"] = "        String greeting = GreetingKt.message(\"Wayfarer\");\n        int count = 3;\n        System.out.println(greeting + \" #\" + count);",
            }, cancellationToken: Cancel);
            Assert.True(edited.IsError != true, McpWindowTests.Text(edited));

            // 2. Build the edited Maven workspace.
            CallToolResult built = await agent.CallToolAsync(McpTools.Build, new Dictionary<string, object?>(), cancellationToken: Cancel);
            Assert.True(built.IsError != true, McpWindowTests.Text(built));
            Assert.True(McpWindowTests.Json(built).GetProperty("succeeded").GetBoolean(), McpWindowTests.Text(built));

            // 3. Run tests_run on the Maven copy.
            CallToolResult tested = await agent.CallToolAsync(McpTools.TestsRun, new Dictionary<string, object?>(), cancellationToken: Cancel);
            Assert.True(tested.IsError != true, McpWindowTests.Text(tested));
            JsonElement testJson = McpWindowTests.Json(tested);
            Assert.True(testJson.GetProperty("passed").GetInt32() == 1, McpWindowTests.Text(tested));
            Assert.Equal(0, testJson.GetProperty("failed").GetInt32());

            // 4. Set a breakpoint on line 6 ("int count = 3;") and debug_start → debug_step → debug_evaluate → debug_continue.
            CallToolResult bp = await agent.CallToolAsync(McpTools.BreakpointSet, new Dictionary<string, object?>
            {
                ["path"] = main,
                ["line"] = 6,
            }, cancellationToken: Cancel);
            Assert.True(bp.IsError != true, McpWindowTests.Text(bp));

            CallToolResult started = await agent.CallToolAsync(McpTools.DebugStart, new Dictionary<string, object?>
            {
                ["configuration"] = "example.Main",
                ["waitSeconds"] = 90,
            }, cancellationToken: Cancel);
            Assert.True(started.IsError != true, McpWindowTests.Text(started));
            JsonElement startJson = McpWindowTests.Json(started);
            Assert.Equal("paused", startJson.GetProperty("state").GetString());
            Assert.Contains("Main.java:6", startJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);

            CallToolResult stepped = await agent.CallToolAsync(McpTools.DebugStep, new Dictionary<string, object?>
            {
                ["kind"] = "over",
                ["waitSeconds"] = 30,
            }, cancellationToken: Cancel);
            Assert.True(stepped.IsError != true, McpWindowTests.Text(stepped));
            JsonElement stepJson = McpWindowTests.Json(stepped);
            Assert.Equal("paused", stepJson.GetProperty("state").GetString());
            Assert.Contains("Main.java:7", stepJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);

            CallToolResult evaluated = await agent.CallToolAsync(McpTools.DebugEvaluate, new Dictionary<string, object?>
            {
                ["expression"] = "count",
            }, cancellationToken: Cancel);
            Assert.True(evaluated.IsError != true, McpWindowTests.Text(evaluated));
            Assert.Equal("3", McpWindowTests.Json(evaluated).GetProperty("value").GetString());

            CallToolResult continued = await agent.CallToolAsync(McpTools.DebugContinue, new Dictionary<string, object?>
            {
                ["waitSeconds"] = 30,
            }, cancellationToken: Cancel);
            Assert.True(continued.IsError != true, McpWindowTests.Text(continued));
            Assert.Equal("idle", McpWindowTests.Json(continued).GetProperty("state").GetString());
            Assert.Equal(0, McpWindowTests.Json(continued).GetProperty("exitCode").GetInt32());
        }
        finally
        {
            await EndedAsync(attach);
            TestFolders.Delete(root);
        }
        await WaitAsync(() => Sockets(state).Length == 0, TimeSpan.FromSeconds(30));
        TestFolders.Delete(state);
    }

    private static bool Runs(int process)
    {
        try
        {
            using Process found = Process.GetProcessById(process);
            return !found.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS and kotlin-lsp to have an agent read the Maven fixture.")]
    public async Task AnAgentReadsTheMavenFixtureAndGoesFromJavaToKotlin()
    {
        string root = PathNames.Canonical(WorkspaceImportTests.Copy("maven"));
        string state = TestFolders.Create("wayfarer-mcp-state-");
        Process attach = Start(root, state);
        try
        {
            await using McpClient agent = await ClientAsync(attach);
            CallToolResult workspace = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            JsonElement shown = McpWindowTests.Json(workspace);
            Assert.Equal(root, shown.GetProperty("folder").GetString());
            Assert.Equal("trusted", shown.GetProperty("trust").GetString());

            string main = Path.Combine("app", "src", "main", "java", "example", "Main.java");
            CallToolResult outline = await agent.CallToolAsync(McpTools.Outline, new Dictionary<string, object?> { ["path"] = main }, cancellationToken: Cancel);
            Assert.True(outline.IsError != true, McpWindowTests.Text(outline));
            Assert.Contains("Main", McpWindowTests.Text(outline), StringComparison.Ordinal);

            string[] lines = File.ReadAllLines(Path.Combine(root, main));
            int line = Array.FindIndex(lines, l => l.Contains("GreetingKt.message", StringComparison.Ordinal));
            int column = lines[line].IndexOf("message", StringComparison.Ordinal) + 2;
            CallToolResult definition = await agent.CallToolAsync(McpTools.Definition,
                new Dictionary<string, object?> { ["path"] = main, ["line"] = line + 1, ["column"] = column }, cancellationToken: Cancel);
            if (definition.IsError == true)
            {
                CallToolResult problems = await agent.CallToolAsync(McpTools.Diagnostics, new Dictionary<string, object?> { ["path"] = main }, cancellationToken: Cancel);
                CallToolResult card = await agent.CallToolAsync(McpTools.SymbolInfo,
                    new Dictionary<string, object?> { ["path"] = main, ["line"] = line + 1, ["column"] = column }, cancellationToken: Cancel);
                Assert.Fail($"{McpWindowTests.Text(definition)}\nProblems: {McpWindowTests.Text(problems)}\nCard: {McpWindowTests.Text(card)}\n{Logs(state)}");
            }
            JsonElement place = McpWindowTests.Json(definition)[0];
            Assert.Equal(Path.Combine("library", "src", "main", "kotlin", "example", "Greeting.kt"), place.GetProperty("path").GetString());
            Assert.Contains("fun message", place.GetProperty("text").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync(attach);
            await WayfarerWanderer.Jvm.ProjectHosts.ReleaseAsync(root);
            await WaitAsync(() => Sockets(state).Length == 0, TimeSpan.FromSeconds(30));
            TestFolders.Delete(state);
        }
    }

    /// <summary>The built app's <c>--mcp-attach</c> on <paramref name="folder"/>, its state and sockets
    /// <paramref name="state"/>'s, the window it starts headless.</summary>
    private static Process Start(string folder, string state)
    {
        ProcessStartInfo start = new(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("--mcp-attach");
        start.ArgumentList.Add(folder);
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment[McpNames.StartVariable] = "headless";
        start.Environment.Remove(McpNames.StartedForVariable);
        Process process = Process.Start(start)!;
        // Its error stream read, so a full pipe never stops it.
        _ = process.StandardError.ReadToEndAsync(Cancel);
        return process;
    }

    private static Task<McpClient> ClientAsync(Process attach) =>
        McpClient.CreateAsync(new StreamClientTransport(attach.StandardInput.BaseStream, attach.StandardOutput.BaseStream),
            new McpClientOptions { ClientInfo = new Implementation { Name = "test-agent", Version = "1.0" } }, cancellationToken: Cancel);

    /// <summary>The agent gone: the attach's input closed, and it ended within 30 s, else killed.</summary>
    private static async Task EndedAsync(Process attach)
    {
        try
        {
            attach.StandardInput.Close();
        }
        catch (IOException)
        {
            // Already gone.
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await attach.WaitForExitAsync(limit.Token);
        }
        finally
        {
            if (!attach.HasExited)
            {
                attach.Kill(entireProcessTree: true);
            }
            attach.Dispose();
        }
    }

    /// <summary>What the IDE's logs in a state folder say, for a failure's message.</summary>
    private static string Logs(string state) => Directory.Exists(Path.Combine(state, "logs"))
        ? string.Join("\n", Directory.EnumerateFiles(Path.Combine(state, "logs"), "*.log").Select(log => $"== {Path.GetFileName(log)}\n{File.ReadAllText(log)}"))
        : "(no logs)";

    /// <summary>The windows' sockets of a state folder.</summary>
    private static string[] Sockets(string state) =>
        SocketFolders.Found(state) is { } folder && Directory.Exists(folder) ? Directory.GetFiles(folder, "*.sock") : [];

    private static Task WaitAsync(Func<bool> done, TimeSpan limit) =>
        Wait.UntilAsync(done, "the agent's attach to settle", limit: limit);
}
