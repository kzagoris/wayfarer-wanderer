using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using WayfarerWanderer.Tests.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 4 MCP <c>profile</c> tool: argument validation, untrusted refusal, consent prompting, action coverage,
/// bounded response structure (without raw heap data, addresses, or external process details), and live JVM end-to-end
/// launch, memory snapshot, and attach tests.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpProfileTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task ProfileValidatesArgumentsBeforeLaunching()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // top < 1
            CallToolResult badTop = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["top"] = 0 });
            Assert.Contains("top", McpWindowTests.Text(badTop), StringComparison.OrdinalIgnoreCase);

            // seconds <= 0
            CallToolResult badSeconds = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["seconds"] = 0 });
            Assert.Contains("seconds", McpWindowTests.Text(badSeconds), StringComparison.OrdinalIgnoreCase);

            CallToolResult negativeSeconds = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["seconds"] = -5 });
            Assert.Contains("seconds", McpWindowTests.Text(negativeSeconds), StringComparison.OrdinalIgnoreCase);

            // memory: true without seconds (both launch and attach)
            CallToolResult memoryLaunch = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["memory"] = true });
            Assert.Equal(WayfarerTools.MemoryWithoutSeconds, McpWindowTests.Text(memoryLaunch));

            CallToolResult memoryAttach = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true, ["memory"] = true });
            Assert.Equal(WayfarerTools.MemoryWithoutSeconds, McpWindowTests.Text(memoryAttach));

            // unknown preset
            CallToolResult badPreset = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["preset"] = "turbo" });
            Assert.Contains("preset", McpWindowTests.Text(badPreset), StringComparison.OrdinalIgnoreCase);

            // attach: true with configuration or arguments
            CallToolResult attachConfig = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true, ["configuration"] = "Main" });
            Assert.Contains("configuration", McpWindowTests.Text(attachConfig), StringComparison.OrdinalIgnoreCase);

            CallToolResult attachArgs = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true, ["arguments"] = "foo" });
            Assert.Contains("arguments", McpWindowTests.Text(attachArgs), StringComparison.OrdinalIgnoreCase);

            // attach: true with no active workspace JVM
            CallToolResult attachNone = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true });
            Assert.Contains("running", McpWindowTests.Text(attachNone), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task ProfileIsRefusedInUntrustedWorkspace()
    {
        string folder = TestFolders.Create("wayfarer-mcp-profile-untrusted-");
        File.WriteAllText(Path.Combine(folder, "Main.java"), "class Main { public static void main(String[] args) {} }\n");
        WorkspaceTrust.TakeBack(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.SafeMode);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folder, Cancel));
            Assert.NotNull(window.Session);
            Assert.False(window.Session.IsTrusted);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult refusedLaunch = await McpWindowTests.Refused(agent, McpTools.Profile, []);
            Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(refusedLaunch), StringComparison.Ordinal);

            CallToolResult refusedAttach = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true });
            Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(refusedAttach), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task ProfileRequiresConsentWhenAttachedAndActionsAreCovered()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = false;
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // First call triggers AgentAdmissionDialog.
            Task<CallToolResult> joined = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(joined)).IsError);

            // Confirm the profile tool declares DestructiveHint = true so AgentSocket.Asks returns true.
            IList<McpClientTool> tools = await agent.ListToolsAsync(cancellationToken: Cancel);
            McpClientTool profileTool = Assert.Single(tools, t => t.Name == McpTools.Profile);
            Assert.True(profileTool.ProtocolTool.Annotations?.DestructiveHint);
            Assert.True(ConnectedTool.Asks(profileTool.ProtocolTool));

            // Calling profile prompts AgentToolDialog on an attached window; denying refuses cleanly.
            Task<CallToolResult> profileCall = agent.CallToolAsync(
                McpTools.Profile,
                new Dictionary<string, object?> { ["attach"] = true },
                cancellationToken: Cancel).AsTask();
            await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any());
            AgentToolDialog consent = window.AgentQuestions.OfType<AgentToolDialog>().Last();
            McpWindowTests.Answer(consent, AgentToolDialog.Deny);
            CallToolResult denied = await McpWindowTests.Until(profileCall);
            Assert.True(denied.IsError);
            Assert.Contains("did not allow", McpWindowTests.Text(denied), StringComparison.OrdinalIgnoreCase);

            // All covered profiling actions are omitted from ide_actions and refused by ide_action naming profile.
            string listed = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.IdeActions, []));
            string[] ids = [.. listed.Split('\n').Select(line => line.Split(':')[0])];
            foreach (string action in new[] { AppActions.Profile, AppActions.AttachProfiler, AppActions.ProfileHere, AppActions.MemorySnapshot })
            {
                Assert.DoesNotContain(action, ids);
                Assert.Equal(McpTools.Profile, McpTools.Covered[action]);
                CallToolResult coveredRefused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action });
                Assert.Equal(WayfarerTools.CoveredBy(action, McpTools.Profile), McpWindowTests.Text(coveredRefused));
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public async Task BuildProfileInfoRespectsTopHotPathDepthJsonRoomAndSecurityBoundary()
    {
        // Build a synthetic recording with 100 deep frames, 50 hot spots, 50 allocation types, GC, and lost/dropped counts.
        List<JvmExecutionLocation> frames = [];
        List<int> stack = [];
        for (int i = 0; i < 100; i++)
        {
            JvmMethodId method = new(0, $"com/example/Worker{i:D3}", $"step{i:D3}_{new string('x', 80)}", "()V");
            frames.Add(new JvmExecutionLocation(method, i + 1, 0, $"Worker{i:D3}.java"));
            stack.Add(i);
        }
        List<int[]> stacks = [[.. stack]];
        List<ProfileSample> samples = [];
        List<string?> sampleTypes = [];
        List<bool> sampleEstimated = [];
        for (int i = 0; i < 50; i++)
        {
            int leaf = i;
            stacks.Add([.. Enumerable.Range(leaf, 100 - leaf)]);
            int stackId = stacks.Count - 1;
            samples.Add(new ProfileSample(i * 10_000_000L, 1, stackId, ProfileMetricKind.ExecutionSamples, 1, isBiased: i % 5 == 0, isFailed: i == 3));
            sampleTypes.Add(null);
            sampleEstimated.Add(false);

            samples.Add(new ProfileSample(i * 10_000_000L + 1000, 1, stackId, ProfileMetricKind.AllocatedBytes, 4096L + i * 1024L, false, false));
            sampleTypes.Add($"com.example.PayloadType{i:D3}_{new string('y', 120)}");
            sampleEstimated.Add(false);
        }

        ProfileRecording recording = new(
            "/tmp/fake-profile.jfr",
            truncated: true,
            droppedFrames: 2,
            droppedStacks: 0,
            droppedSamples: 5,
            droppedEvents: 0,
            droppedStrings: 0,
            cpuSamplesLost: 0,
            [new ProfileThread(1, "main", false)],
            frames,
            stacks,
            samples,
            sampleTypes,
            sampleEstimated,
            [new GcCollection(new GcId(1), "G1 Young", "Allocation Failure", 10_000_000, 25_000_000, 12_000_000, 64_000_000, 16_000_000)],
            [new GcPhasePause(new GcId(1), "GC Pause", 12_000_000, 12_000_000)],
            []);

        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);

        // Synthetic heap snapshot containing multiple classes and an object id that must never appear in ProfileInfo.
        var hprof = new Profiling.HprofFile();
        for (int i = 0; i < 10; i++)
        {
            ulong classId = 0x1000UL + (ulong)i;
            ulong instanceId = 0xDEAD_BEEF_1234UL + (ulong)i;
            hprof.Class(classId, $"com.example.SecretBox{i:D2}")
                .Instance(instanceId, classId)
                .JniGlobal(instanceId);
        }
        string hprofPath = Path.Combine(TestFolders.Create("wayfarer-mcp-profile-hprof-"), "test.hprof");
        try
        {
            File.WriteAllBytes(hprofPath, hprof.Build());
            MemorySnapshot heap = await HprofReader.ReadAsync(hprofPath, "test", HeapReferencePolicy.StrongOnly, null, Cancel);

            // Test top bound.
            ProfileInfo bounded = WayfarerTools.BuildProfileInfo(
                snapshot,
                "/tmp/fake-profile.jfr",
                top: 5,
                new Dictionary<JvmMethodId, string>(),
                heap,
                heapNote: null,
                includeMemory: true,
                extraWarnings: []);

            Assert.Equal(5, bounded.HotSpots.Count);
            Assert.Equal(5, bounded.Allocations!.Types.Count);
            Assert.Equal(5, bounded.Memory!.Types.Count);
            Assert.True(bounded.HotPath.Count <= WayfarerTools.MaxHotPathDepth);
            Assert.True(bounded.Memory.SizesEstimated);
            Assert.Equal(JvmHeapCapture.Notice, bounded.Memory.Notice);
            Assert.Equal(1, bounded.Gc!.Collections);
            Assert.Equal(12, bounded.Gc.PauseMs);
            Assert.Equal(25, bounded.Gc.CollectorMs);
            Assert.Contains(bounded.Warnings!, w => w.Contains("truncated", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(bounded.Warnings!, w => w.Contains("5 samples", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(bounded.Warnings!, w => w.Contains("2 frames", StringComparison.OrdinalIgnoreCase));

            // Test Room / MostCharacters JSON size cap with large top.
            ProfileInfo huge = WayfarerTools.BuildProfileInfo(
                snapshot,
                "/tmp/fake-profile.jfr",
                top: 200,
                new Dictionary<JvmMethodId, string>(),
                heap,
                heapNote: null,
                includeMemory: true,
                extraWarnings: []);
            string json = JsonSerializer.Serialize(huge, McpHost.AnswerJson);
            Assert.True(json.Length <= AgentAnswers.MostCharacters, $"ProfileInfo JSON length {json.Length} exceeded {AgentAnswers.MostCharacters}");

            // Security boundary: no raw heap object address or command-line fields anywhere in JSON.
            Assert.DoesNotContain("deadbeef", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DEAD_BEEF", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("commandLine", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"pid\"", json, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(WayfarerTools.MaxHotPathDepth, huge.HotPath.Count);
        }
        finally
        {
            TestFolders.Delete(Path.GetDirectoryName(hprofPath)!);
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task ProfileLaunchesJavaProjectAndReturnsBoundedSummaryWithSourceLocations()
    {
        string folder = CreateJavaProfileProject();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        try
        {
            int reads = 0;
            window.ReadProfile = async (path, token) =>
            {
                Interlocked.Increment(ref reads);
                return await JfrSnapshotReader.ReadAsync(path, token);
            };
            long ready = 0;
            long stopping = 0;
            window.Session!.ProfilingChanged += () =>
            {
                if (window.Session?.Profiling is { IsReady: true } live)
                {
                    if (ready == 0)
                    {
                        ready = Stopwatch.GetTimestamp();
                    }
                    if (live.State == JvmRecordingState.StoppingProgram && stopping == 0)
                    {
                        stopping = Stopwatch.GetTimestamp();
                    }
                }
            };
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult result = await McpWindowTests.CallAsync(agent, McpTools.Profile, new()
            {
                ["configuration"] = "Main",
                ["seconds"] = 3,
                ["top"] = 10,
                ["preset"] = "high-detail",
            }, TimeSpan.FromMinutes(2));

            JsonElement json = McpWindowTests.Json(result);
            string snapshotPath = json.GetProperty("snapshotPath").GetString() ?? string.Empty;
            Assert.True(File.Exists(snapshotPath), $"Expected JFR snapshot file at '{snapshotPath}'");
            Assert.EndsWith(".jfr", snapshotPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(ready != 0 && stopping > ready);
            Assert.True(Stopwatch.GetElapsedTime(ready, stopping) >= TimeSpan.FromSeconds(2.8), "Startup consumed the sampling window.");
            await Wait.UntilAsync(() => window.Profiler.Snapshot is not null, "the shared recording");
            Assert.Equal(1, Volatile.Read(ref reads));
            Assert.True(json.GetProperty("threads").GetInt32() >= 1);
            Assert.True(json.GetProperty("hotSpots").GetArrayLength() <= 10);
            Assert.True(json.GetProperty("hotPath").GetArrayLength() <= WayfarerTools.MaxHotPathDepth);
            Assert.NotEqual(JsonValueKind.Null, json.GetProperty("allocations").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, json.GetProperty("gc").ValueKind);

            // Verify resolved source paths are workspace-relative with forward slashes; don't assume startup samples hit Main.
            string[] sources = [.. json.GetProperty("hotSpots").EnumerateArray()
                .Where(s => s.TryGetProperty("source", out JsonElement src) && src.ValueKind == JsonValueKind.String)
                .Select(s => s.GetProperty("source").GetString()!)];
            Assert.All(sources, s =>
            {
                Assert.False(Path.IsPathRooted(s.Split(':')[0]), $"Expected workspace-relative source path, got '{s}'");
                Assert.DoesNotContain("\\", s, StringComparison.Ordinal);
            });
            Assert.Equal(JsonValueKind.Number, json.GetProperty("durationMs").ValueKind);
            Assert.True(json.GetProperty("durationMs").GetDouble() > 0);
            Assert.False(window.Session!.IsRunning);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task ProfileWithMemoryCapturesHeapTypesAndDeletesTempHprof()
    {
        string folder = CreateJavaProfileProject();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult result = await McpWindowTests.CallAsync(agent, McpTools.Profile, new()
            {
                ["configuration"] = "Main",
                ["arguments"] = "30000",
                ["seconds"] = 3,
                ["top"] = 10,
                ["memory"] = true,
            }, TimeSpan.FromMinutes(2));

            JsonElement json = McpWindowTests.Json(result);
            JsonElement mem = json.GetProperty("memory");
            Assert.Equal(JsonValueKind.Object, mem.ValueKind);
            Assert.True(mem.GetProperty("sizesEstimated").GetBoolean());
            Assert.True(mem.GetProperty("totalObjects").GetInt32() > 0, McpWindowTests.Text(result));
            Assert.True(mem.GetProperty("types").GetArrayLength() > 0);
            Assert.True(mem.GetProperty("types").GetArrayLength() <= 10);
            Assert.Equal(JvmHeapCapture.Notice, mem.GetProperty("notice").GetString());

            // Verify temp .hprof files are deleted after capture.
            string heapDumpsFolder = Path.Combine(window.Session!.ProfilerState, "heap-dumps");
            string[] leftover = Directory.Exists(heapDumpsFolder)
                ? Directory.GetFiles(heapDumpsFolder, "*.hprof", SearchOption.AllDirectories)
                : [];
            Assert.Empty(leftover);
            Assert.False(window.Session.IsRunning);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task ProfileAttachToRunningWorkspaceJvmLeavesItRunning()
    {
        string folder = CreateJavaProfileProject();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Start the program via run with waitSeconds = 1 so it stays alive.
            CallToolResult started = await McpWindowTests.CallAsync(agent, McpTools.Run, new()
            {
                ["configuration"] = "Main",
                ["arguments"] = "60000",
                ["waitSeconds"] = 2,
            }, TimeSpan.FromMinutes(2));
            Assert.True(McpWindowTests.Json(started).GetProperty("running").GetBoolean(), McpWindowTests.Text(started));

            // Wait for the program's explicit readiness signal in console output instead of a fixed sleep.
            await Wait.UntilAsync(() => window.RunTool.Console.Text.Contains("ready", StringComparison.Ordinal), "wait for JVM ready output", limit: TimeSpan.FromSeconds(15));

            CallToolResult attached = await McpWindowTests.CallAsync(agent, McpTools.Profile, new()
            {
                ["attach"] = true,
                ["seconds"] = 2,
                ["top"] = 10,
            }, TimeSpan.FromMinutes(2));

            JsonElement json = McpWindowTests.Json(attached);
            string snapshotPath = json.GetProperty("snapshotPath").GetString() ?? string.Empty;
            Assert.True(File.Exists(snapshotPath), $"Expected JFR snapshot file at '{snapshotPath}'");
            Assert.True(json.GetProperty("threads").GetInt32() >= 1);

            // The workspace's running JVM must still be alive after attach profiling stops.
            Assert.True(window.Session!.IsRunning, "Expected attached JVM to keep running after profile(attach: true)");

            // Clean up the running program.
            CallToolResult stopped = await McpWindowTests.CallAsync(agent, McpTools.Stop, []);
            Assert.Contains("Stopped", McpWindowTests.Text(stopped), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task AttachRefusesBuildToolRunWithoutVerifiedPidAndNeverTouchesUnrelatedJvm()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process unrelated = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            int jcmdCalls = 0;
            bool listed = false;
            session.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner((start, _) =>
            {
                Interlocked.Increment(ref jcmdCalls);
                if (start.ArgumentList.Count > 1 && start.ArgumentList[1] == "-l")
                {
                    listed = true;
                    return Task.FromResult(new ProcessResult(0,
                        [new ProcessOutput(ProcessOutputStream.StandardOutput, $"{unrelated.Id} com.example.App --secret=xyz")],
                        TimeSpan.Zero));
                }
                return Task.FromResult(new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Started recording 1.")], TimeSpan.Zero));
            }));

            // Simulate a build-tool-mediated run where the workspace has no verified JVM PID.
            session.TrackProgram("com.example.App", new StubJvmProgram(unrelated.Id), direct: false);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.Profile, new() { ["attach"] = true });
            string message = McpWindowTests.Text(refused);
            Assert.Contains("verified workspace-owned process ID", message, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(session.WhyNotMemorySnapshot);
            await Assert.ThrowsAsync<ProfilerFailure>(() => session.TakeMemorySnapshotAsync(cancellationToken: Cancel));
            Assert.False(listed, "Neither attach nor heap capture may guess the process by name.");
            Assert.Equal(0, jcmdCalls);
            Assert.DoesNotContain(unrelated.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), message, StringComparison.Ordinal);
            Assert.DoesNotContain("topsecret", message, StringComparison.Ordinal);
            Assert.False(unrelated.HasExited);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task TakeMemorySnapshotForSessionRefusesWhenRecordingIsReplaced()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process firstJvm = standIns.Start();
        Process secondJvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            ToldJcmd jcmd = new();
            int heapDumpCalls = 0;
            session.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner((start, ct) =>
            {
                if (start.ArgumentList.Count > 1 && start.ArgumentList[1] == "GC.heap_dump")
                {
                    Interlocked.Increment(ref heapDumpCalls);
                }
                return jcmd.RunAsync(start, cancellationToken: ct);
            }));

            JvmProfilingSession first = await JvmProfilingSession.AttachAsync(jcmd.Client, firstJvm.Id, "First", JvmProfilingPreset.Default, session.ProfilerState, Cancel);
            JvmProfilingSession second = await JvmProfilingSession.AttachAsync(jcmd.Client, secondJvm.Id, "Second", JvmProfilingPreset.Default, session.ProfilerState, Cancel);
            try
            {
                // Make `second` the active session, then attempt heap capture bound to `first`.
                typeof(ProjectSession).GetProperty(nameof(ProjectSession.Profiling), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!
                    .Invoke(session, [second]);

                ProfilerFailure refused = await Assert.ThrowsAsync<ProfilerFailure>(() =>
                    session.TakeMemorySnapshotForSessionAsync(first, firstJvm.Id, HeapReferencePolicy.StrongOnly, null, Cancel));
                Assert.Contains("replaced", refused.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(0, heapDumpCalls);
            }
            finally
            {
                await first.DisposeAsync();
                await second.DisposeAsync();
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public async Task MalformedHprofDiagnosticNeverLeaksObjectAddress()
    {
        string folder = TestFolders.Create("wayfarer-mcp-bad-hprof-");
        try
        {
            // Construct an HPROF file where id 0xdeadbeef1234 appears both as a class and as a non-Class instance.
            var hprof = new Profiling.HprofFile();
            hprof.Class(0x1000UL, "com.example.NotAClass")
                .Class(0xDEAD_BEEF_1234UL, "com.example.Target")
                .Instance(0xDEAD_BEEF_1234UL, 0x1000UL);
            string path = Path.Combine(folder, "bad.hprof");
            File.WriteAllBytes(path, hprof.Build());

            ProfilerFileMisread rawError = await Assert.ThrowsAsync<ProfilerFileMisread>(() =>
                HprofReader.ReadAsync(path, "bad", HeapReferencePolicy.StrongOnly, null, Cancel));
            string sanitized = WayfarerTools.SanitizeProfileDiagnostic(rawError, WayfarerTools.DiagnosticArea.Heap);
            Assert.DoesNotContain("0x", sanitized, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("deadbeef", sanitized, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("malformed or truncated", sanitized, StringComparison.OrdinalIgnoreCase);

            // Also test the exact HprofReader duplicate/class-collision format that embeds a raw 0x object id.
            ProfilerFileMisread withHexId = new("The heap dump is damaged: object id 0xdeadbeef1234 appears both as a class and as an instance of com.example.NotAClass.");
            string sanitizedHex = WayfarerTools.SanitizeProfileDiagnostic(withHexId, WayfarerTools.DiagnosticArea.Heap);
            Assert.DoesNotContain("0x", sanitizedHex, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("deadbeef", sanitizedHex, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("malformed or truncated", sanitizedHex, StringComparison.OrdinalIgnoreCase);

            // Also verify text sanitizer strips hex addresses, raw PIDs, and jcmd -l lines while keeping legitimate counts.
            string text = WayfarerTools.SanitizeProfileDiagnosticText(
                "12345 com.example.SecretApp --password=hunter2\nobject 0xCAFEBABE on process 9876 failed\n5 samples dropped",
                "fallback");
            Assert.DoesNotContain("0x", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("CAFEBABE", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("9876", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SecretApp", text, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
            Assert.Contains("5 samples dropped", text, StringComparison.Ordinal);
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public void SanitizeProfileDiagnosticDistinguishesTypedPauseFromTimeoutMessage()
    {
        // Untrusted ProfilerFailure text (including jcmd timeout text mentioning "paused" and arbitrary process output
        // like "4312 Main privateArgument" / "4321:") must NEVER be forwarded — it maps to a fixed safe diagnostic.
        ProfilerFailure timeoutMentioningPaused = new("The program did not answer jcmd in time. A debugger may be holding it paused.");
        Assert.False(timeoutMentioningPaused.IsPaused);
        string safeTimeout = WayfarerTools.SanitizeProfileDiagnostic(timeoutMentioningPaused);
        Assert.Equal("Profiling failed. Check the Profiler tool window for details.", safeTimeout);

        ProfilerFailure bypassAttempt = new("4312 Main privateArgument\n4321: secret-token");
        string safeBypass = WayfarerTools.SanitizeProfileDiagnostic(bypassAttempt);
        Assert.Equal("Profiling failed. Check the Profiler tool window for details.", safeBypass);
        Assert.DoesNotContain("4312", safeBypass, StringComparison.Ordinal);
        Assert.DoesNotContain("4321", safeBypass, StringComparison.Ordinal);
        Assert.DoesNotContain("privateArgument", safeBypass, StringComparison.Ordinal);

        ProfilerFailure safePrecondition = new("No Java program started in this workspace is running to attach to.") { IsSafeForAgent = true };
        Assert.Equal(safePrecondition.Why, WayfarerTools.SanitizeProfileDiagnostic(safePrecondition));

        ProfilerFailure paused = new("The debugger holds this program paused. Resume it first.") { IsPaused = true, IsSafeForAgent = true };
        Assert.True(paused.IsPaused);
        Assert.Equal("The debugger holds this program paused. Resume it first.", WayfarerTools.SanitizeProfileDiagnostic(paused));
    }

    [Fact]
    public void BuildProfileInfoGuaranteesResponseSizeCapUnderWorstCaseInputs()
    {
        // Oversized warnings, notes, histogram reasons, escaped Unicode, and very long method/type names.
        string hugeWarning = new('x', 50_000);
        string unicodeBomb = string.Concat(Enumerable.Repeat("\u001b\u0007\"\\\n\uD83D\uDE00", 2_000));
        string hugeName = new string('M', 5_000) + unicodeBomb;

        JvmMethodId method = new(0, "com/example/" + hugeName, "run_" + hugeName, "()V");
        ProfileRecording recording = new(
            "/tmp/" + new string('p', 5_000) + ".jfr",
            truncated: true,
            droppedFrames: 1,
            droppedStacks: 2,
            droppedSamples: 3,
            droppedEvents: 4,
            droppedStrings: 5,
            cpuSamplesLost: 6,
            [new ProfileThread(1, "main", false)],
            [new JvmExecutionLocation(method, 42, 0, "Big.java")],
            [[0]],
            [new ProfileSample(1_000_000, 1, 0, ProfileMetricKind.ExecutionSamples, 1, isBiased: true, isFailed: true),
             new ProfileSample(2_000_000, 1, 0, ProfileMetricKind.AllocatedBytes, 5_000_000_000L, isBiased: false, isFailed: false)],
            [null, "com.example." + hugeName],
            [false, true],
            [],
            [],
            []);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(recording, Cancel);

        WayfarerTools.CapturedHeapSummary heap = new(
            10,
            6_000_000_000L,
            SizesEstimated: true,
            HistogramOnly: true,
            HistogramReason: unicodeBomb + new string('h', 20_000),
            [.. Enumerable.Range(0, 200).Select(i => new ProfileHeapTypeInfo($"com.example.Type{i}_{unicodeBomb}", 1, 1024, null))]);

        string[] warnings = [hugeWarning, unicodeBomb, .. Enumerable.Range(0, 40).Select(i => $"warning {i}: {new string('w', 400)}")];
        ProfileInfo info = WayfarerTools.BuildProfileInfo(
            snapshot,
            "/tmp/" + new string('s', 5_000) + ".jfr",
            top: 200,
            new Dictionary<JvmMethodId, string> { [method] = "src/" + new string('r', 2_000) + ".java:42" },
            heap,
            heapNote: unicodeBomb + new string('n', 20_000),
            includeMemory: true,
            extraWarnings: warnings);

        string json = JsonSerializer.Serialize(info, McpHost.AnswerJson);
        Assert.True(json.Length <= AgentAnswers.MostCharacters, $"JSON length {json.Length} exceeded {AgentAnswers.MostCharacters}");
        Assert.True(info.Warnings is { Count: <= WayfarerTools.MaxProfileWarnings });
        Assert.All(info.HotSpots, s => Assert.True(s.Method.Length <= WayfarerTools.MaxProfileSymbolLength));
        Assert.All(info.Allocations!.Types, a => Assert.True(a.Type.Length <= WayfarerTools.MaxProfileSymbolLength));
        Assert.All(info.Memory!.Types, h => Assert.True(h.Type.Length <= WayfarerTools.MaxProfileSymbolLength));
    }

    [Fact]
    public void BuildProfileInfoCoversQualityCountersEstimatedAllocationsLargeBytesZeroWeightAndQuietDuration()
    {
        // Case 1: Quality counters, estimated allocations, >32-bit byte values (5 GB).
        JvmMethodId method = new(0, "com/example/Alloc", "go", "()V");
        ProfileRecording large = new(
            "/tmp/large.jfr",
            truncated: false,
            droppedFrames: 0,
            droppedStacks: 0,
            droppedSamples: 0,
            droppedEvents: 0,
            droppedStrings: 0,
            cpuSamplesLost: 7,
            [new ProfileThread(1, "main", false)],
            [new JvmExecutionLocation(method, 10, 0, "Alloc.java")],
            [[0]],
            [new ProfileSample(10_000_000, 1, 0, ProfileMetricKind.ExecutionSamples, 1, isBiased: true, isFailed: false),
             new ProfileSample(20_000_000, 1, 0, ProfileMetricKind.ExecutionSamples, 1, isBiased: false, isFailed: true),
             new ProfileSample(30_000_000, 1, 0, ProfileMetricKind.AllocatedBytes, 5_000_000_000L, isBiased: false, isFailed: false)],
            [null, null, "byte[]"],
            [false, false, true],
            [],
            [],
            []);
        JvmProfileSnapshot largeSnap = JvmProfileSnapshot.From(large, Cancel);
        ProfileInfo largeInfo = WayfarerTools.BuildProfileInfo(
            largeSnap, "/tmp/large.jfr", top: 10, new Dictionary<JvmMethodId, string>(), (WayfarerTools.CapturedHeapSummary?)null, null, includeMemory: false, extraWarnings: []);
        Assert.Equal(1, largeInfo.Biased);
        Assert.Equal(1, largeInfo.FailedSamples);
        Assert.Equal(5_000_000_000L, largeInfo.Allocations!.TotalBytes);
        Assert.True(largeInfo.Allocations.Estimated);
        Assert.Equal(5_000_000_000L, Assert.Single(largeInfo.Allocations.Types).Bytes);

        // Case 2: Zero-weight quiet recording uses elapsed fallback duration instead of 0 ms.
        ProfileRecording empty = new(
            "/tmp/empty.jfr",
            truncated: false,
            0, 0, 0, 0, 0, 0,
            [], [], [], [], [], [], [], [], []);
        JvmProfileSnapshot emptySnap = JvmProfileSnapshot.From(empty, Cancel);
        ProfileInfo emptyInfo = WayfarerTools.BuildProfileInfo(
            emptySnap, "/tmp/empty.jfr", top: 10, new Dictionary<JvmMethodId, string>(), (WayfarerTools.CapturedHeapSummary?)null, null, includeMemory: false, extraWarnings: [], elapsedMs: 5_000);
        Assert.Equal(0, emptyInfo.Samples);
        Assert.Equal(5_000, emptyInfo.DurationMs);
        Assert.Empty(emptyInfo.HotSpots);
        Assert.Equal(5, WayfarerTools.DefaultAttachSeconds);
        Assert.Equal(300, WayfarerTools.MaxUnboundedProfileSeconds);
    }

    [AvaloniaFact]
    public async Task CompletedMemorySnapshotIsNotPinnedByProjectSession()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            byte[] hprofBytes = new Profiling.HprofFile()
                .Class(0x1000UL, "com.example.Temp")
                .Instance(0x2000UL, 0x1000UL)
                .JniGlobal(0x2000UL)
                .Build();
            JcmdClient fakeJcmd = new("jcmd", new CallbackRunner(async (start, ct) =>
            {
                if (start.ArgumentList.Count > 2 && start.ArgumentList[1] == "GC.heap_dump")
                {
                    await File.WriteAllBytesAsync(start.ArgumentList[2].Trim('"'), hprofBytes, ct);
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Heap dump file created")], TimeSpan.Zero);
                }
                return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Started recording 1.")], TimeSpan.Zero);
            }));
            session.ProfilerTool = (_, _) => fakeJcmd;
            session.HeapCapture = (client, progress) => new JvmHeapCapture(client, session.ProfilerState)
            {
                Progress = progress,
                FreeBytes = _ => 10L * 1024 * 1024 * 1024,
            };

            JvmProfilingSession recording = await JvmProfilingSession.AttachAsync(
                new ToldJcmd().Client, jvm.Id, "Temp", JvmProfilingPreset.Default, session.ProfilerState, Cancel);
            try
            {
                typeof(ProjectSession).GetProperty(nameof(ProjectSession.Profiling), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!
                    .Invoke(session, [recording]);

                WeakReference weak = await Task.Run(() => CaptureAndDropAsync(session, recording, jvm.Id), Cancel);
                // Confirm ProjectSession cleared its completion-only memoryWork tracking field (never retains Task<MemorySnapshot>).
                FieldInfo memoryWorkField = typeof(ProjectSession).GetField("memoryWork", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.Null(memoryWorkField.GetValue(session));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                // TryGetTarget can keep its out temporary alive across the collection in a Debug build.
                for (int i = 0; i < 10 && weak.IsAlive; i++)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
                Assert.False(weak.IsAlive, "Completed MemorySnapshot must not stay pinned by ProjectSession.memoryWork.");
            }
            finally
            {
                await recording.DisposeAsync();
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> CaptureAndDropAsync(
        ProjectSession session, JvmProfilingSession recording, int pid)
    {
        MemorySnapshot snap = await session.TakeMemorySnapshotForSessionAsync(recording, pid, HeapReferencePolicy.StrongOnly, null, Cancel);
        Assert.True(snap.Objects > 0);
        return new WeakReference(snap);
    }

    [AvaloniaFact]
    public async Task WorkspaceChangeDuringSourceResolutionIsRejectedByEnsureCurrent()
    {
        string first = CreateJavaProfileProject();
        string second = McpWindowTests.Folder();
        WorkspaceTrust.Trust(first);
        WorkspaceTrust.Trust(second);
        EditorWindow window = await OpenTrustedAsync(first);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession firstSession = window.Session!;
            firstSession.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner(async (start, ct) =>
            {
                string command = start.ArgumentList.Count > 1 ? start.ArgumentList[1] : "";
                if (command == "JFR.dump")
                {
                    string file = start.ArgumentList[3]["filename=".Length..].Trim('"');
                    await File.WriteAllBytesAsync(file, CreateMinimalValidJfrBytes(), ct);
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Dumped recording.")], TimeSpan.Zero);
                }
                if (command == "JFR.stop")
                {
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Stopped recording 1.")], TimeSpan.Zero);
                }
                return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Started recording 1.")], TimeSpan.Zero);
            }));

            firstSession.TrackProgram("com.example.App", new StubJvmProgram(jvm.Id), direct: true);

            int reads = 0;
            window.ReadProfile = (file, token) =>
            {
                Interlocked.Increment(ref reads);
                return JfrSnapshotReader.ReadAsync(Repo.At("tests", "fixtures", "profiling", "cpu-loop.jfr"), token);
            };
            int switched = 0;
            window.ProfileSourceResolverFactory = session => new JvmMethodSourceResolver(
                null,
                session.Root,
                async (_, ct) =>
                {
                    if (Interlocked.Exchange(ref switched, 1) == 0)
                    {
                        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => window.OpenWorkspaceAsync(second, ct));
                    }
                    return [];
                });

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult result = await McpWindowTests.Until(agent.CallToolAsync(McpTools.Profile, new Dictionary<string, object?>
            {
                ["attach"] = true,
                ["seconds"] = 1,
            }, cancellationToken: Cancel).AsTask(), TimeSpan.FromSeconds(30));

            Assert.Equal(1, Volatile.Read(ref reads));
            Assert.Equal(1, Volatile.Read(ref switched));
            Assert.NotSame(firstSession, window.Session);
            Assert.True(result.IsError == true);
            Assert.Contains(AgentConnection.FolderChanged(first), McpWindowTests.Text(result), StringComparison.Ordinal);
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
    public async Task FinalizeRecordingDoesNotAbandonStopOrIssueConflictingDetachOnCancel()
    {
        // Part 1: Caller cancellation mid-finalization via MCP profile does NOT abandon JFR.dump or issue a conflicting detach.
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        string state = TestFolders.Create("wayfarer-mcp-finalize-");
        try
        {
            ProjectSession session = window.Session!;
            int dumpCalls = 0;
            int stopCalls = 0;
            TaskCompletionSource releaseDump = new(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] wholeJfr = CreateMinimalValidJfrBytes();
            session.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner(async (start, ct) =>
            {
                string command = start.ArgumentList.Count > 1 ? start.ArgumentList[1] : "";
                if (command == "JFR.dump")
                {
                    Interlocked.Increment(ref dumpCalls);
                    await releaseDump.Task.WaitAsync(ct);
                    string file = start.ArgumentList[3]["filename=".Length..].Trim('"');
                    await File.WriteAllBytesAsync(file, wholeJfr, ct);
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Dumped recording.")], TimeSpan.Zero);
                }
                if (command == "JFR.stop")
                {
                    Interlocked.Increment(ref stopCalls);
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Stopped recording 1.")], TimeSpan.Zero);
                }
                return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Started recording 1.")], TimeSpan.Zero);
            }));

            session.TrackProgram("com.example.App", new StubJvmProgram(jvm.Id), direct: true);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            using CancellationTokenSource callCts = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<CallToolResult> call = agent.CallToolAsync(McpTools.Profile, new Dictionary<string, object?>
            {
                ["attach"] = true,
                ["seconds"] = 1,
            }, cancellationToken: callCts.Token).AsTask();

            await Wait.UntilAsync(() => Volatile.Read(ref dumpCalls) == 1, "wait for JFR.dump during finalization", limit: TimeSpan.FromSeconds(10));
            // Cancel the MCP caller WHILE finalization (JFR.dump) is in flight.
            await callCts.CancelAsync();
            // Even after cancellation, no conflicting JFR.stop/detach should have fired while JFR.dump is still in flight.
            Assert.Equal(0, Volatile.Read(ref stopCalls));
            releaseDump.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            await Wait.UntilAsync(() => !session.IsProfiling && !session.IsProfilerStarting, "wait for finalization cleanup", limit: TimeSpan.FromSeconds(10));
            Assert.Equal(1, Volatile.Read(ref stopCalls));
            Assert.False(jvm.HasExited);

            // Part 2: Failed JFR.dump restores lifecycle to Recording; FinishAsync must still clean up via EndAsync
            // so the attached recording is never orphaned in Recording state.
            int failedDumpStopCalls = 0;
            ToldJcmd failingJcmd = new();
            failingJcmd.Answer = (command, _) =>
            {
                if (command == "JFR.dump")
                {
                    return Task.FromResult<string?>("Could not dump recording: disk error");
                }
                if (command == "JFR.stop")
                {
                    Interlocked.Increment(ref failedDumpStopCalls);
                }
                return Task.FromResult<string?>(null);
            };
            JvmProfilingSession failingSession = await JvmProfilingSession.AttachAsync(
                failingJcmd.Client, jvm.Id, "FailApp", JvmProfilingPreset.Default, state, Cancel);
            try
            {
                await Assert.ThrowsAsync<ProfilerFailure>(() => ProfilingCoordinator.FinishAsync(failingSession));
                Assert.True(JvmRecordingLifecycle.IsTerminal(failingSession.State));
                Assert.Equal(1, Volatile.Read(ref failedDumpStopCalls));
            }
            finally
            {
                await failingSession.DisposeAsync();
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }
    }

    [AvaloniaFact]
    public async Task AttachDisposesRecordingIfDebuggerPausesBeforeFollow()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            int stopCalls = 0;
            MethodInfo setPaused = typeof(ProjectSession).GetProperty(nameof(ProjectSession.IsPaused), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .GetSetMethod(nonPublic: true)!;
            session.TrackProgram("com.example.App", new StubJvmProgram(jvm.Id), direct: true);

            // Point debugger.LocalProcessId or rely on a paused session where debugger matches the PID:
            // Set paused during JFR.start so the pre-attach RefusePaused passes, AttachAsync succeeds,
            // and the post-attach RefusePaused throws before Follow — verifying attached.DisposeAsync() runs JFR.stop.
            FieldInfo debuggerField = typeof(ProjectSession).GetField("debugger", BindingFlags.Instance | BindingFlags.NonPublic)!;
            JvmDebugSession fakeDebugger = (JvmDebugSession)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(JvmDebugSession));
            typeof(JvmDebugSession).GetField("target", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(fakeDebugger, new StubJvmProgram(jvm.Id));
            debuggerField.SetValue(session, fakeDebugger);

            ToldJcmd jcmd = new();
            jcmd.Answer = (command, _) =>
            {
                if (command == "JFR.start")
                {
                    setPaused.Invoke(session, [true]);
                }
                else if (command == "JFR.stop")
                {
                    Interlocked.Increment(ref stopCalls);
                }
                return Task.FromResult<string?>(null);
            };
            session.ProfilerTool = (_, _) => jcmd.Client;

            ProfilerFailure paused = await Assert.ThrowsAsync<ProfilerFailure>(() =>
                session.AttachProfilerToActiveAsync(JvmProfilingPreset.Default, Cancel));
            Assert.True(paused.IsPaused);
            Assert.Equal(1, Volatile.Read(ref stopCalls));
            Assert.False(session.IsProfilerStarting);
            Assert.Null(session.Profiling);

            setPaused.Invoke(session, [false]);
            debuggerField.SetValue(session, null);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task EarlyExitBeforeMemoryDumpReportsWarningWithoutCallingHeapDump()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            int heapDumpCalls = 0;
            byte[] wholeJfr = CreateMinimalValidJfrBytes();
            ToldJcmd jcmd = new();
            jcmd.Answer = (command, _ct) =>
            {
                if (command == "JFR.start")
                {
                    // Kill the JVM shortly after attach succeeds so it exits before `seconds: 5` elapses.
                    Task killer = Task.Run(async () =>
                    {
                        await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "let attach settle before early JVM exit");
                        try { if (!jvm.HasExited) jvm.Kill(); } catch { }
                    });
                    _ = killer.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }
                return Task.FromResult<string?>(null);
            };
            session.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner(async (start, ct) =>
            {
                if (start.ArgumentList.Count > 1 && start.ArgumentList[1] == "GC.heap_dump")
                {
                    Interlocked.Increment(ref heapDumpCalls);
                }
                if (start.ArgumentList.Count > 1 && start.ArgumentList[1] == "JFR.dump")
                {
                    string file = start.ArgumentList[3]["filename=".Length..].Trim('"');
                    await File.WriteAllBytesAsync(file, wholeJfr, ct);
                    return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, "Dumped recording.")], TimeSpan.Zero);
                }
                return await jcmd.RunAsync(start, cancellationToken: ct);
            }));

            session.TrackProgram("com.example.ShortApp", new StubJvmProgram(jvm.Id), direct: true);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult result = await McpWindowTests.Until(agent.CallToolAsync(McpTools.Profile, new Dictionary<string, object?>
            {
                ["attach"] = true,
                ["seconds"] = 5,
                ["memory"] = true,
            }, cancellationToken: Cancel).AsTask(), TimeSpan.FromSeconds(30));

            Assert.Equal(0, heapDumpCalls);
            // Early exit leaves no live session and never dumps the heap.
            Assert.False(session.IsProfiling);
            Assert.False(session.IsProfilerStarting);
            if (result.IsError == true)
            {
                Assert.Contains("No recording", McpWindowTests.Text(result), StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                JsonElement json = McpWindowTests.Json(result);
                Assert.Contains("ended before", json.GetProperty("memory").GetProperty("note").GetString(), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task PausedDebuggeeRefusesAttachAndMemorySnapshotWithTypedPauseFlag()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            ToldJcmd jcmd = new();
            session.ProfilerTool = (_, _) => jcmd.Client;
            JvmProfilingSession recording = await JvmProfilingSession.AttachAsync(
                jcmd.Client, jvm.Id, "PausedApp", JvmProfilingPreset.Default, session.ProfilerState, Cancel);
            try
            {
                typeof(ProjectSession).GetProperty(nameof(ProjectSession.Profiling), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!
                    .Invoke(session, [recording]);
                typeof(ProjectSession).GetProperty(nameof(ProjectSession.IsPaused), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!
                    .Invoke(session, [true]);

                ProfilerFailure refused = await Assert.ThrowsAsync<ProfilerFailure>(() =>
                    session.TakeMemorySnapshotForSessionAsync(recording, jvm.Id, HeapReferencePolicy.StrongOnly, null, Cancel));
                Assert.True(refused.IsPaused);
                Assert.Contains("paused", refused.Message, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                typeof(ProjectSession).GetProperty(nameof(ProjectSession.IsPaused), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!
                    .Invoke(session, [false]);
                await recording.DisposeAsync();
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task CancellationDuringActiveAttachProfilingAndHeapCaptureDetachesCleanly()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenTrustedAsync(folder);
        using StandIns standIns = new();
        Process jvm = standIns.Start();
        try
        {
            ProjectSession session = window.Session!;
            int startCalls = 0;
            int stopCalls = 0;
            ToldJcmd jcmd = new();
            jcmd.Answer = (command, _) =>
            {
                if (command == "JFR.start") Interlocked.Increment(ref startCalls);
                if (command == "JFR.stop") Interlocked.Increment(ref stopCalls);
                return Task.FromResult<string?>(null);
            };
            session.ProfilerTool = (_, _) => jcmd.Client;
            session.TrackProgram("com.example.App", new StubJvmProgram(jvm.Id), direct: true);

            // 1. Cancel during active profiling sampling wait.
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            using CancellationTokenSource activeCts = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<CallToolResult> call = agent.CallToolAsync(
                McpTools.Profile,
                new Dictionary<string, object?> { ["attach"] = true, ["seconds"] = 30 },
                cancellationToken: activeCts.Token).AsTask();
            await Wait.UntilAsync(() => Volatile.Read(ref startCalls) == 1, "wait for attach JFR.start", limit: TimeSpan.FromSeconds(5));
            await activeCts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            await Wait.UntilAsync(() => !session.IsProfiling && !session.IsProfilerStarting, "wait for profiling teardown after cancel", limit: TimeSpan.FromSeconds(10));
            Assert.Equal(1, stopCalls);
            Assert.False(jvm.HasExited);

            // 2. Cancel during heap capture.
            TaskCompletionSource heapStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            session.ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner(async (start, cancellationToken) =>
            {
                if (start.ArgumentList.Count > 1 && start.ArgumentList[1] == "GC.heap_dump")
                {
                    heapStarted.TrySetResult();
                    await Wait.ForAsync(TimeSpan.FromSeconds(30), "hold GC.heap_dump until caller cancels", cancellationToken);
                }
                return await jcmd.RunAsync(start, cancellationToken: cancellationToken);
            }));
            session.HeapCapture = (client, progress) => new JvmHeapCapture(client, session.ProfilerState)
            {
                Progress = progress,
                FreeBytes = _ => 10L * 1024 * 1024 * 1024,
            };

            using CancellationTokenSource heapCts = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<CallToolResult> heapCall = agent.CallToolAsync(
                McpTools.Profile,
                new Dictionary<string, object?> { ["attach"] = true, ["seconds"] = 1, ["memory"] = true },
                cancellationToken: heapCts.Token).AsTask();
            await Wait.ForTaskAsync(heapStarted.Task, TimeSpan.FromSeconds(10));
            await heapCts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heapCall);
            await Wait.UntilAsync(() => !session.IsProfiling && !session.IsProfilerStarting, "wait for heap capture cancel teardown", limit: TimeSpan.FromSeconds(10));
            Assert.Equal(2, stopCalls);
            Assert.False(jvm.HasExited);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task CancellationDuringProfilePreparationReleasesSlotsWithoutStartingJvm()
    {
        string folder = TestFolders.Create("wayfarer-mcp-prep-cancel-");
        File.WriteAllText(Path.Combine(folder, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw"), "");
        WorkspaceTrust.Trust(folder);
        try
        {
            TaskCompletionSource buildStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int jvmStarts = 0;
            TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CallbackRunner blockingBuild = new(async (start, ct) =>
            {
                buildStarted.TrySetResult();
                await hold.Task.WaitAsync(ct);
                return new ProcessResult(1, [], TimeSpan.Zero);
            });

            BuildToolWindow buildWindow = new();
            TestToolWindow testWindow = new();
            DebugToolWindow debugWindow = new();
            await using ProjectSession session = new(
                folder, () => buildWindow, () => testWindow, () => debugWindow, null,
                () => new SingleAppImporter(), new JvmBuild(blockingBuild))
            {
                ProfilerState = Path.Combine(folder, "state"),
                ProfilerTool = (_, _) => new JcmdClient("jcmd", new CallbackRunner((_, _) =>
                {
                    Interlocked.Increment(ref jvmStarts);
                    return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
                })),
            };
            await session.ImportAsync(Cancel);

            using CancellationTokenSource callCts = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<ProcessResult> profiling = session.ProfileAsync(
                new JvmLaunchConfiguration { Module = "app", MainClass = "example.App" },
                JvmProfilingPreset.Default,
                callCts.Token);

            // Cancel AFTER build preparation has genuinely started (not pre-cancelled before startup).
            await Wait.ForTaskAsync(buildStarted.Task, TimeSpan.FromSeconds(10));
            Assert.True(session.IsRunning);
            Assert.True(session.IsProfilerStarting);
            await callCts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Wait.ForTaskAsync(profiling, TimeSpan.FromSeconds(10)));
            Assert.False(session.IsRunning);
            Assert.False(session.IsProfilerStarting);
            Assert.Null(session.Profiling);
            Assert.Equal(0, Volatile.Read(ref jvmStarts));
        }
        finally
        {
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    private sealed class StubJvmProgram(int pid) : IJvmProgram
    {
        private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int? ProcessId => pid;

        public Task<int> Exited => exited.Task;

        public void Stop() => exited.TrySetResult(0);

        public ValueTask DisposeAsync()
        {
            exited.TrySetResult(0);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SingleAppImporter : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            JvmToolchain toolchain = new(null, 21, null);
            JvmModule app = new("app", "app", Path.Combine(workspaceRoot, "app"), [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
                [], [new JvmMainClass("example.App", "")]) { Key = TestKeys.Module("app") };
            return Task.FromResult(new WorkspaceCandidate(new(generation, workspaceRoot, JvmBuildSystem.Maven, "pom.xml", toolchain, [app])));
        }
    }

    private static byte[] CreateMinimalValidJfrBytes() => ToldJcmd.Whole;

    private sealed class CallbackRunner(Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> run) : IChildProcessRunner
    {
        public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default) =>
            run(start, cancellationToken);
    }

    private static async Task<EditorWindow> OpenTrustedAsync(string folder)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        return window;
    }

    private static string CreateJavaProfileProject()
    {
        string folder = TestFolders.Create("wayfarer-mcp-profile-jvm-");
        Directory.CreateDirectory(Path.Combine(folder, ".idea"));
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        File.WriteAllText(Path.Combine(folder, ".idea", "misc.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="ProjectRootManager" version="2">
                <output url="file://$PROJECT_DIR$/out" />
              </component>
            </project>
            """);
        File.WriteAllText(Path.Combine(folder, "ProfileApp.iml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <exclude-output />
                <content url="file://$MODULE_DIR$">
                  <sourceFolder url="file://$MODULE_DIR$/src" isTestSource="false" />
                </content>
                <orderEntry type="inheritedJdk" />
                <orderEntry type="sourceFolder" forTests="false" />
              </component>
            </module>
            """);
        File.WriteAllText(Path.Combine(folder, "src", "Main.java"), """
            import java.util.ArrayList;
            import java.util.List;

            public final class Main {
                static volatile double sink;
                static final List<byte[]> retained = new ArrayList<>();

                static void burnCpu() {
                    double acc = 0;
                    for (int i = 1; i < 150_000; i++) {
                        acc += Math.sin(i) * Math.sqrt(i);
                    }
                    sink = acc;
                }

                static void allocateSome() {
                    byte[] chunk = new byte[4096];
                    chunk[0] = 1;
                    if (retained.size() < 64) {
                        retained.add(chunk);
                    }
                }

                public static void main(String[] args) {
                    System.out.println("ready");
                    System.out.flush();
                    long durationMs = args.length > 0 ? Long.parseLong(args[0]) : 20_000L;
                    long until = System.currentTimeMillis() + durationMs;
                    int round = 0;
                    while (System.currentTimeMillis() < until) {
                        burnCpu();
                        allocateSome();
                        if (++round % 20 == 0) {
                            System.gc();
                        }
                    }
                    System.out.println("done:" + sink);
                }
            }
            """);
        return folder;
    }
}
