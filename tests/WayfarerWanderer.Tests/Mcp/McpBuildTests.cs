using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 3 build, run, stop, output, test discovery/execution, progress notifications and untrusted-folder
/// refusals through <see cref="ProjectSession"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpBuildTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task BuildRunOutputAndProgressWorkThroughProjectSession()
    {
        string folder = WorkspaceImportTests.Copy("maven");
        string? previousProgressMs = Environment.GetEnvironmentVariable(AgentCall.EveryVariable);
        Environment.SetEnvironmentVariable(AgentCall.EveryVariable, "50");
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            string path = window.AgentSocketPath ?? throw new InvalidOperationException("Window has no agent socket");
            List<string> progressNotes = [];
            Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
            NetworkStream stream = new(socket, ownsSocket: true);
            await using McpClient agent = await McpWindowTests.Until(McpClient.CreateAsync(
                new StreamClientTransport(stream, stream),
                new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = "build-agent", Version = "1.0" },
                    Handlers = new McpClientHandlers
                    {
                        NotificationHandlers =
                        [
                            new KeyValuePair<string, Func<JsonRpcNotification, CancellationToken, ValueTask>>(
                                NotificationMethods.ProgressNotification,
                                (note, _) =>
                                {
                                    if (note.Params is not null)
                                    {
                                        progressNotes.Add(note.Params.ToJsonString());
                                    }
                                    return ValueTask.CompletedTask;
                                }),
                        ],
                    },
                }, cancellationToken: Cancel));

            // Build with a progress token: Build tool window shows output and progress fires on a real Maven build.
            CallToolResult built = await McpWindowTests.Until(agent.CallToolAsync(new CallToolRequestParams
            {
                Name = McpTools.Build,
                Arguments = new Dictionary<string, JsonElement>(),
                Meta = new System.Text.Json.Nodes.JsonObject { ["progressToken"] = "build-1" },
            }, Cancel).AsTask(), TimeSpan.FromMinutes(3));
            Assert.NotEqual(true, built.IsError);
            JsonElement buildJson = McpWindowTests.Json(built);
            Assert.True(buildJson.GetProperty("succeeded").GetBoolean(), McpWindowTests.Text(built));
            Assert.NotEmpty(progressNotes);

            // output(of: "build") returns the build output.
            CallToolResult buildOutput = await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "build" });
            Assert.Contains("BUILD SUCCESS", McpWindowTests.Text(buildOutput), StringComparison.OrdinalIgnoreCase);

            // run launches example.Main and output(of: "run") shows its stdout.
            CallToolResult ran = await McpWindowTests.CallAsync(agent, McpTools.Run, new()
            {
                ["configuration"] = "example.Main",
                ["waitSeconds"] = 60,
            }, TimeSpan.FromMinutes(2));
            JsonElement runJson = McpWindowTests.Json(ran);
            Assert.False(runJson.GetProperty("running").GetBoolean(), McpWindowTests.Text(ran));
            Assert.Equal(0, runJson.GetProperty("exitCode").GetInt32());
            Assert.Contains("hello", runJson.GetProperty("output").GetString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            CallToolResult runOutput = await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "run" });
            Assert.Contains("hello", McpWindowTests.Text(runOutput), StringComparison.OrdinalIgnoreCase);

            // stop when idle reports nothing running.
            CallToolResult stopped = await McpWindowTests.CallAsync(agent, McpTools.Stop, []);
            Assert.Contains("Nothing", McpWindowTests.Text(stopped), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentCall.EveryVariable, previousProgressMs);
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task TestsListAndTestsRunDiscoverAndRunPassingAndFailingJunitTests()
    {
        string folder = WorkspaceImportTests.Copy("maven-layouts");
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(folder, "mvnw")))
        {
            File.SetUnixFileMode(Path.Combine(folder, "mvnw"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // tests_list discovers tests in the test source roots even before any run.
            CallToolResult listed = await McpWindowTests.CallAsync(agent, McpTools.TestsList, []);
            JsonElement tests = McpWindowTests.Json(listed);
            Assert.True(tests.GetArrayLength() >= 1, $"Expected discovered tests, got: {McpWindowTests.Text(listed)}");
            Assert.Contains(tests.EnumerateArray(), t =>
                (t.GetProperty("name").GetString() ?? string.Empty).Contains("AppTest", StringComparison.Ordinal));

            // tests_run executes JUnit tests through ProjectSession and reports passing counts.
            CallToolResult passed = await McpWindowTests.CallAsync(agent, McpTools.TestsRun, [], TimeSpan.FromMinutes(3));
            JsonElement passJson = McpWindowTests.Json(passed);
            Assert.True(passJson.GetProperty("passed").GetInt32() >= 1, McpWindowTests.Text(passed));
            Assert.Equal(0, passJson.GetProperty("failed").GetInt32());

            // Introduce a failing assertion via edit and re-run: tests_run reports the failure clearly.
            string testRel = "app/src/test/java/example/app/AppTest.java";
            string testFull = Path.Combine(folder, testRel);
            string original = File.ReadAllText(testFull);
            Assert.Contains("assertEquals", original, StringComparison.Ordinal);
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = testRel,
                ["oldText"] = "assertEquals(",
                ["newText"] = "org.junit.jupiter.api.Assertions.fail(\"intentional failure\"); assertEquals(",
            });

            CallToolResult failed = await McpWindowTests.CallAsync(agent, McpTools.TestsRun, new()
            {
                ["filter"] = "example.app.AppTest",
            }, TimeSpan.FromMinutes(3));
            JsonElement failJson = McpWindowTests.Json(failed);
            Assert.True(failJson.GetProperty("failed").GetInt32() >= 1, McpWindowTests.Text(failed));
            Assert.True(failJson.GetProperty("failures").GetArrayLength() >= 1);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task UntrustedFolderRefusesCodeRunningToolsAndActions()
    {
        string folder = WorkspaceImportTests.Copy("maven");
        // Ensure fresh folder is NOT trusted.
        WorkspaceTrust.TakeBack(folder);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.SafeMode);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folder, Cancel));
            Assert.NotNull(window.Session);
            Assert.False(window.Session.IsTrusted);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Every Phase 3 tool in McpTools.Untrusted refuses with Refusals.Untrusted.
            foreach ((string tool, Dictionary<string, object?> args) in new (string, Dictionary<string, object?>)[]
            {
                (McpTools.Build, []),
                (McpTools.Run, []),
                (McpTools.DebugStart, []),
                (McpTools.TestsRun, []),
                (McpTools.HotReload, []),
                (McpTools.TerminalRun, new() { ["command"] = "echo should-not-run" }),
            })
            {
                CallToolResult refused = await McpWindowTests.Refused(agent, tool, args);
                Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(refused), StringComparison.Ordinal);
            }

            // ide_action refuses app.trustFolder and untrusted build/run actions.
            CallToolResult trustRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = AppActions.TrustFolder });
            Assert.Contains("person's alone", McpWindowTests.Text(trustRefused), StringComparison.OrdinalIgnoreCase);

            CallToolResult buildActionRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = EditorActions.Build });
            Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(buildActionRefused), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }
}
