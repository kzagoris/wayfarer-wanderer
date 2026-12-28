using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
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

            // An agent operation never cancels one already running.
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
            CancellationTokenSource firstOp = session.BeginOperationForAgent(Cancel);
            try
            {
                Assert.Throws<InvalidOperationException>(() => session.BeginOperationForAgent(Cancel));
                Assert.False(firstOp.IsCancellationRequested);
            }
            finally
            {
                session.EndOperationForAgent(firstOp);
            }

            // Build refuses to save an outside dirty tab.
            string outsideFolder = TestFolders.Create("wayfarer-mcp-build-outside-");
            try
            {
                string outside = Path.Combine(outsideFolder, "Outside.java");
                File.WriteAllText(outside, "class Outside {}\n");
                window.OpenSource(outside);
                OpenDocument outsideDoc = window.EditorTabs.Tabs.Single(t => PathNames.Same(t.Document.Path, outside)).Document;
                outsideDoc.Document.Edit([new TextEdit(0, outsideDoc.Document.Snapshot.Length, "class Outside { int value; }\n")],
                    SelectionSet.Single(0), SelectionSet.Single(0));
                CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.Build, []);
                Assert.Contains("outside", McpWindowTests.Text(refused), StringComparison.OrdinalIgnoreCase);
                Assert.True(outsideDoc.IsModified);
                Assert.Equal("class Outside {}\n", File.ReadAllText(outside));
                outsideDoc.Document.Undo();
                Assert.True(window.CloseTab(outsideDoc));
            }
            finally
            {
                TestFolders.Delete(outsideFolder);
            }

            // Debugger workflow on the same imported Maven session: breakpoint_set (keeping Prefix.java active),
            // debug_state, debug_start, debug_step, debug_evaluate (read & mutate), debug_continue and debug output.
            string prefixPath = Path.Combine(folder, "library", "src", "main", "java", "example", "Prefix.java");
            string mainRel = "app/src/main/java/example/Main.java";
            window.OpenSource(prefixPath);

            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = mainRel,
                ["oldText"] = "        System.out.println(GreetingKt.message(\"Wayfarer\"));",
                ["newText"] = "        String greeting = GreetingKt.message(\"Wayfarer\");\n        int count = 3;\n        System.out.println(greeting + \" #\" + count);",
            });

            CallToolResult bpAdded = await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = mainRel,
                ["line"] = 6,
            });
            JsonElement bpList = McpWindowTests.Json(bpAdded);
            Assert.Equal(1, bpList.GetArrayLength());
            Assert.Equal(6, bpList[0].GetProperty("line").GetInt32());
            Assert.True(bpList[0].GetProperty("enabled").GetBoolean(), bpList.GetRawText());
            Assert.True(bpList[0].GetProperty("suspend").GetBoolean(), bpList.GetRawText());
            Assert.Equal("Enabled", bpList[0].GetProperty("status").GetString());
            Assert.Equal(prefixPath, window.SourcePath);

            await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = mainRel, ["line"] = 6, ["condition"] = "greeting != null",
                ["logMessage"] = "hello {greeting}", ["hitCondition"] = "1",
            });
            var disabled = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet,
                new() { ["path"] = mainRel, ["line"] = 6, ["enabled"] = false }))[0];
            Assert.False(disabled.GetProperty("suspend").GetBoolean());
            Assert.Equal("Off", disabled.GetProperty("status").GetString());
            Assert.Equal("greeting != null", disabled.GetProperty("condition").GetString());
            Assert.Equal("1", disabled.GetProperty("hitCondition").GetString());
            Assert.Equal("hello {greeting}", disabled.GetProperty("logMessage").GetString());
            await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = mainRel, ["line"] = 6, ["enabled"] = true, ["suspend"] = true,
            });

            CallToolResult allBps = await McpWindowTests.CallAsync(agent, McpTools.DebugState, new() { ["of"] = "breakpoints" });
            Assert.Contains(McpWindowTests.Json(allBps).EnumerateArray(), b =>
                b.GetProperty("path").GetString() == mainRel.Replace('/', Path.DirectorySeparatorChar) && b.GetProperty("line").GetInt32() == 6);

            CallToolResult started = await McpWindowTests.CallAsync(agent, McpTools.DebugStart, new()
            {
                ["configuration"] = "example.Main",
                ["waitSeconds"] = 90,
            }, TimeSpan.FromMinutes(3));
            JsonElement startJson = McpWindowTests.Json(started);
            Assert.True(startJson.GetProperty("state").GetString() == "paused",
                $"{startJson} {window.DebugTool.Console.Text} {string.Join(", ", window.Breakpoints.Model.All.Select(p => p.Status))}");
            Assert.Contains("hello Hello, Wayfarer", window.DebugTool.Console.Text);
            Assert.Contains("Main.java:6", startJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);
            Assert.True(startJson.GetProperty("frames").GetArrayLength() >= 1);
            Assert.Contains(startJson.GetProperty("variables").EnumerateArray(), v =>
                v.GetProperty("name").GetString() == "greeting" && (v.GetProperty("value").GetString() ?? string.Empty).Contains("Hello, Wayfarer", StringComparison.Ordinal));

            CallToolResult stepped = await McpWindowTests.CallAsync(agent, McpTools.DebugStep, new()
            {
                ["kind"] = "over",
                ["waitSeconds"] = 30,
            });
            JsonElement stepJson = McpWindowTests.Json(stepped);
            Assert.Equal("paused", stepJson.GetProperty("state").GetString());
            Assert.Contains("Main.java:7", stepJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);

            CallToolResult evalCount = await McpWindowTests.CallAsync(agent, McpTools.DebugEvaluate, new()
            {
                ["expression"] = "count",
            });
            Assert.Equal("3", McpWindowTests.Json(evalCount).GetProperty("value").GetString());

            CallToolResult mutatedCount = await McpWindowTests.CallAsync(agent, McpTools.DebugEvaluate, new()
            {
                ["expression"] = "count",
                ["value"] = "7",
            });
            Assert.Equal("7", McpWindowTests.Json(mutatedCount).GetProperty("value").GetString());

            CallToolResult continued = await McpWindowTests.CallAsync(agent, McpTools.DebugContinue, new()
            {
                ["waitSeconds"] = 30,
            });
            JsonElement contJson = McpWindowTests.Json(continued);
            Assert.Equal("idle", contJson.GetProperty("state").GetString());
            Assert.Equal(0, contJson.GetProperty("exitCode").GetInt32());

            CallToolResult debugOutput = await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "debug" });
            Assert.Contains("Hello, Wayfarer #7", McpWindowTests.Text(debugOutput), StringComparison.Ordinal);

            CallToolResult bpRemoved = await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = mainRel,
                ["line"] = 6,
                ["remove"] = true,
            });
            Assert.Equal(0, McpWindowTests.Json(bpRemoved).GetArrayLength());
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentCall.EveryVariable, previousProgressMs);
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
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
            string? buildOutput = failJson.TryGetProperty("output", out JsonElement output) ? output.GetString() : null;
            Assert.False(string.IsNullOrWhiteSpace(buildOutput), "A nonzero test invocation must keep its build output even with partial results");
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task APreparedAgentLaunchDoesNothingAfterTheWindowChangesFolder()
    {
        string first = WorkspaceImportTests.Copy("maven");
        string second = McpWindowTests.Folder();
        WorkspaceTrust.Trust(first);
        WorkspaceTrust.Trust(second);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(first, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.AgentLaunchPrepared = async () =>
            {
                entered.TrySetResult();
                await release.Task;
            };

            Task<CallToolResult> running = agent.CallToolAsync(McpTools.Run, new Dictionary<string, object?>
            {
                ["configuration"] = "example.Main",
                ["waitSeconds"] = 0,
            }, cancellationToken: Cancel).AsTask();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);

            await window.OpenWorkspaceAsync(second, Cancel);
            string file = Path.Combine(second, "Keep.java");
            File.WriteAllText(file, "class Keep {}\n");
            window.OpenSource(file);
            OpenDocument document = window.EditorTabs.Tabs.Single().Document;
            document.Document.Edit([new TextEdit(0, document.Document.Snapshot.Length, "class Keep { int value; }\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            release.TrySetResult();

            CallToolResult refused = await McpWindowTests.Until(running);
            Assert.True(refused.IsError);
            Assert.Contains("folder", McpWindowTests.Text(refused), StringComparison.OrdinalIgnoreCase);
            Assert.True(document.IsModified);
            Assert.Equal("class Keep {}\n", File.ReadAllText(file));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(first);
            WorkspaceTrust.TakeBack(second);
            TestFolders.Delete(first);
            TestFolders.Delete(second);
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
                (McpTools.Profile, []),
                (McpTools.TestsRun, []),
                (McpTools.HotReload, []),
                (McpTools.TerminalRun, new() { ["command"] = "echo should-not-run" }),
            })
            {
                CallToolResult refused = await McpWindowTests.Refused(agent, tool, args);
                Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(refused), StringComparison.Ordinal);
            }

            // ide_action refuses app.trustFolder and untrusted build/run actions no tool does (Build, Rebuild, Clean and Package are the build tool's).
            CallToolResult trustRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = AppActions.TrustFolder });
            Assert.Contains("person's alone", McpWindowTests.Text(trustRefused), StringComparison.OrdinalIgnoreCase);

            CallToolResult buildActionRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = EditorActions.ExecuteBuildTask });
            Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(buildActionRefused), StringComparison.Ordinal);

            // Profiling actions are covered by the profile tool, so ide_action refuses them naming profile without prompting.
            foreach (string action in new[] { AppActions.Profile, AppActions.ProfileHere, AppActions.AttachProfiler, AppActions.MemorySnapshot })
            {
                CallToolResult profileRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action });
                Assert.Equal(WayfarerTools.CoveredBy(action, McpTools.Profile), McpWindowTests.Text(profileRefused));
            }
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }
}
