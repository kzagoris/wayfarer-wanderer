using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 3 debugger tools: breakpoint_set (without switching the active tab), debug_state, debug_start,
/// debug_step, debug_evaluate (read and set variable), debug_continue and debug output on the Maven fixture.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpDebuggingTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task BreakpointSetAndDebugStepEvaluateContinueWorkOnMavenFixture()
    {
        string folder = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            string prefixPath = Path.Combine(folder, "library", "src", "main", "java", "example", "Prefix.java");
            string mainRel = "app/src/main/java/example/Main.java";
            window.OpenSource(prefixPath);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Edit Main.java so we have two distinct lines and local variables to step over and mutate.
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = mainRel,
                ["oldText"] = "        System.out.println(GreetingKt.message(\"Wayfarer\"));",
                ["newText"] = "        String greeting = GreetingKt.message(\"Wayfarer\");\n        int count = 3;\n        System.out.println(greeting + \" #\" + count);",
            });

            // Set breakpoint on line 6 ("int count = 3;") without switching away from Prefix.java.
            CallToolResult bpAdded = await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = mainRel,
                ["line"] = 6,
            });
            JsonElement bpList = McpWindowTests.Json(bpAdded);
            Assert.Equal(1, bpList.GetArrayLength());
            Assert.Equal(6, bpList[0].GetProperty("line").GetInt32());
            Assert.Equal(prefixPath, window.SourcePath);

            // debug_state(of: "breakpoints") lists the breakpoint.
            CallToolResult allBps = await McpWindowTests.CallAsync(agent, McpTools.DebugState, new() { ["of"] = "breakpoints" });
            Assert.Contains(McpWindowTests.Json(allBps).EnumerateArray(), b =>
                b.GetProperty("path").GetString() == mainRel && b.GetProperty("line").GetInt32() == 6);

            // debug_start builds, launches under JDWP, and pauses at line 6.
            CallToolResult started = await McpWindowTests.CallAsync(agent, McpTools.DebugStart, new()
            {
                ["configuration"] = "example.Main",
                ["waitSeconds"] = 90,
            }, TimeSpan.FromMinutes(3));
            JsonElement startJson = McpWindowTests.Json(started);
            Assert.Equal("paused", startJson.GetProperty("state").GetString());
            Assert.Contains("Main.java:6", startJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);
            Assert.True(startJson.GetProperty("frames").GetArrayLength() >= 1);
            Assert.Contains(startJson.GetProperty("variables").EnumerateArray(), v =>
                v.GetProperty("name").GetString() == "greeting" && (v.GetProperty("value").GetString() ?? string.Empty).Contains("Hello, Wayfarer", StringComparison.Ordinal));

            // debug_step(kind: "over") moves to line 7 where count == 3.
            CallToolResult stepped = await McpWindowTests.CallAsync(agent, McpTools.DebugStep, new()
            {
                ["kind"] = "over",
                ["waitSeconds"] = 30,
            });
            JsonElement stepJson = McpWindowTests.Json(stepped);
            Assert.Equal("paused", stepJson.GetProperty("state").GetString());
            Assert.Contains("Main.java:7", stepJson.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);

            // debug_evaluate reads count and then updates count to 7.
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

            // debug_continue finishes the program with the mutated value printed to debug output.
            CallToolResult continued = await McpWindowTests.CallAsync(agent, McpTools.DebugContinue, new()
            {
                ["waitSeconds"] = 30,
            });
            JsonElement contJson = McpWindowTests.Json(continued);
            Assert.Equal("idle", contJson.GetProperty("state").GetString());
            Assert.Equal(0, contJson.GetProperty("exitCode").GetInt32());

            CallToolResult debugOutput = await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "debug" });
            Assert.Contains("Hello, Wayfarer #7", McpWindowTests.Text(debugOutput), StringComparison.Ordinal);

            // Remove the breakpoint.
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
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }
}
