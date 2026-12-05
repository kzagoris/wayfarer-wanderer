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
    public async Task TheFirstCallStartsAWindowOnTheFolderAndTheAgentsGoingEndsIt()
    {
        string folder = McpWindowTests.Folder();
        string state = Directory.CreateTempSubdirectory("wayfarer-mcp-state-").FullName;
        Process attach = Start(folder, state);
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
        }
        finally
        {
            await EndedAsync(attach);
            Directory.Delete(folder, recursive: true);
        }
        // The agent gone, its window went too, and took its socket.
        await WaitAsync(() => Sockets(state).Length == 0, TimeSpan.FromSeconds(30));
        Assert.Empty(Sockets(state));
        Directory.Delete(state, recursive: true);
    }

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS and kotlin-lsp to have an agent read the Maven fixture.")]
    public async Task AnAgentReadsTheMavenFixtureAndGoesFromJavaToKotlin()
    {
        string root = PathNames.Canonical(WorkspaceImportTests.Copy("maven"));
        string state = Directory.CreateTempSubdirectory("wayfarer-mcp-state-").FullName;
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
            Directory.Delete(state, recursive: true);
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

    private static async Task WaitAsync(Func<bool> done, TimeSpan limit)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < limit)
        {
            await Task.Delay(100, Cancel);
        }
    }
}
