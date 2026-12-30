using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What an agent is told and has run where nothing is linked, as 4fb74d1c told and ran it: the values are written by that commit's own code (WAYFARER_UNLINKED_DUMP names a folder to
/// write them to).</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class UnlinkedMcpTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("unlinked-mcp-")), state = TestFolders.Create("unlinked-mcp-state-");
    private readonly ProjectTrustTests.Everything everything = new();

    public void Dispose()
    {
        everything.Dispose();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Two modules that have a class and a test of one name each, and a class of their own.</summary>
    private sealed class Models : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = PathNames.Canonical(workspaceRoot);
            FileInfo input = new(Path.Combine(folder, "settings.gradle"));
            HostBuildTarget Target(string name)
            {
                string at = Path.Combine(folder, name);
                string Source(string type) => Path.Combine(at, "src", "main", "java", "example", type + ".java");
                HostSourceSet Set(string set, bool test) => new(name + ":" + set, set, set, test, [new(Path.Combine(at, "src", set, "java"), test ? "testJava" : "java", false)], null, null, null);
                return new(name, ":", name + "/build.gradle", name, at, null, null, null, [Set("main", false), Set("test", true)], ["classes", "test"],
                    [new("example.Main", Source("Main"), null, "main"), new("example.Only" + name, Source("Only" + name), null, "main")], null, null, null);
            }
            HostWorkspaceResult result = new(generation, folder, "gradle", input.FullName, null, [new(":", folder)], [Target("app"), Target("core")],
                [new(input.FullName, new DateTimeOffset(input.LastWriteTimeUtc).ToUnixTimeMilliseconds(), input.Length)], null);
            HostJvm java = new("/jdk", "24", 24, null);
            return Task.FromResult(new WorkspaceCandidate(HostModel.ToSnapshot(result, java), new(result, java, string.Empty, [])));
        }
    }

    private void Write(string file, string text)
    {
        string at = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        File.WriteAllText(at, text);
    }

    private string Plain(string said)
    {
        said = Regex.Replace(said, @"wayfarer\.run=([\w+/=-]+)", run => "wayfarer.run=" + System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(run.Groups[1].Value.Replace('+', '-').Replace('/', '_'))).Replace("\\\\", "\\", StringComparison.Ordinal));
        said = said.Replace(AppContext.BaseDirectory, "<app>\\", StringComparison.OrdinalIgnoreCase);
        foreach (string one in new[] { root.Replace("\\", "\\\\\\\\", StringComparison.Ordinal), root.Replace("\\", "\\\\", StringComparison.Ordinal), root }) said = said.Replace(one, "<root>", StringComparison.OrdinalIgnoreCase);
        said = said.Replace(Path.GetFileName(root), "<name>", StringComparison.OrdinalIgnoreCase);
        said = Regex.Replace(said.Replace(Path.GetTempPath(), "<temp>\\", StringComparison.OrdinalIgnoreCase), @"wayfarer-run-[^\\""]+", "wayfarer-run-<id>");
        // The file the build makes as the program starts: one of its own for each run.
        said = Regex.Replace(said, @"(?<=""started"":"")[^""]+(?="")", "<started>");
        said = Regex.Replace(said, @"\d+(\.\d+)? m?s\b", "<time>");
        said = Regex.Replace(said, @"test-results(\\+|/)[^\s""\\]+", "test-results/<id>");
        return said.ReplaceLineEndings("\n");
    }

    [AvaloniaFact]
    public async Task AnAgentIsToldAndRunsWhatItWas()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The values were written on Windows.");
        Write("settings.gradle", "include 'app', 'core'\n");
        Write("gradlew.bat", "@echo ran^|%*>> \"%~dp0ran.txt\"\r\n");
        foreach (string module in new[] { "app", "core" })
        {
            Write(module + "/build.gradle", "plugins { id 'java' }\n\ndependencies {\n}\n");
            foreach (string type in new[] { "Main", "Only" + module })
                Write($"{module}/src/main/java/example/{type}.java", $"package example;\n\npublic class {type} {{\n    public static void main(String[] args) {{\n    }}\n}}\n");
            Write($"{module}/src/test/java/example/MainTest.java", "package example;\n\nclass MainTest {\n    @org.junit.jupiter.api.Test\n    void works() {\n    }\n}\n");
        }
        Write("core/src/test/java/example/CoreTest.java", "package example;\n\nclass CoreTest {\n    @org.junit.jupiter.api.Test\n    void alone() {\n    }\n}\n");
        List<string> said = [];
        string tools;
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            window.AgentsUnattended = true;
            (window.WorkspaceImporter, window.WorkspaceCache) = (() => new Models(), Path.Combine(state, WorkspaceModelCache.FileName));
            window.Show();
            await window.OpenWorkspaceAsync(root, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            // The databases' and the containers' tools came after the base: every other is as it was.
            tools = string.Join('\n', (await McpWindowTests.Until(agent.ListToolsAsync(cancellationToken: Cancel).AsTask())).Where(tool => tool.Name is not (McpTools.Database or McpTools.Containers or McpTools.ContainerExec or McpTools.ContainerAction)).Select(tool => System.Text.Json.JsonSerializer.Serialize(tool.ProtocolTool)).Order(StringComparer.Ordinal));
            async Task Ask(string tool, Dictionary<string, object?> arguments)
            {
                CallToolResult answer = await McpWindowTests.Until(agent.CallToolAsync(tool, arguments, cancellationToken: Cancel).AsTask(), TimeSpan.FromMinutes(1));
                string text = McpWindowTests.Text(answer);
                if (tool == McpTools.ProjectStructure && answer.IsError != true)
                {
                    // The JDKs of this machine are none of it.
                    JsonNode told = JsonNode.Parse(text)!;
                    told.AsObject().Remove("projectJdk");
                    told.AsObject().Remove("problems");
                    text = told.ToJsonString();
                }
                said.Add($"{tool} {System.Text.Json.JsonSerializer.Serialize(arguments)}{(answer.IsError == true ? " refused" : "")}\n  {Plain(text).Replace("\n", "\n  ", StringComparison.Ordinal)}");
                string ran = Path.Combine(root, "ran.txt");
                if (File.Exists(ran))
                {
                    said.Add("  > " + Plain(File.ReadAllText(ran).TrimEnd()));
                    File.Delete(ran);
                }
            }
            await Ask(McpTools.Workspace, []);
            await Ask(McpTools.Build, []);
            await Ask(McpTools.Build, new() { ["module"] = "core" });
            await Ask(McpTools.Build, new() { ["module"] = "core", ["task"] = "check --info" });
            await Ask(McpTools.Build, new() { ["module"] = "none" });
            await Ask(McpTools.Build, new() { ["module"] = "core (server)" });
            await Ask(McpTools.Build, new() { ["task"] = "clean" });
            await Ask(McpTools.Build, new() { ["task"] = ":core:check" });
            await Ask(McpTools.Run, new() { ["configuration"] = "core: example.Main" });
            await Ask(McpTools.Run, new() { ["configuration"] = "Onlyapp", ["arguments"] = "a \"b c\"" });
            await Ask(McpTools.Run, new() { ["configuration"] = "Main" });
            await Ask(McpTools.Run, new() { ["configuration"] = "core (server): example.Main" });
            await Ask(McpTools.Run, new() { ["configuration"] = "nothing" });
            await Ask(McpTools.Run, []);
            await Ask(McpTools.DebugStart, new() { ["configuration"] = "nothing" });
            await Ask(McpTools.Profile, new() { ["configuration"] = "none: Main" });
            await Ask(McpTools.TestsList, []);
            await Ask(McpTools.TestsRun, []);
            await Ask(McpTools.TestsRun, new() { ["module"] = "core" });
            await Ask(McpTools.TestsRun, new() { ["module"] = "none" });
            await Ask(McpTools.TestsRun, new() { ["filter"] = "MainTest" });
            await Ask(McpTools.TestsRun, new() { ["filter"] = "MainTest", ["module"] = "app" });
            await Ask(McpTools.TestsRun, new() { ["filter"] = "CoreTest#alone" });
            await Ask(McpTools.TestsRun, new() { ["filter"] = "zzz" });
            await Ask(McpTools.FindInFiles, new() { ["text"] = "class Main", ["scope"] = "module", ["module"] = "core" });
            await Ask(McpTools.FindInFiles, new() { ["text"] = "class Main", ["scope"] = "module", ["module"] = "none" });
            await Ask(McpTools.ProjectStructure, []);
            await Ask(McpTools.LibraryAdd, new() { ["coordinates"] = "org.example:lib:1.0", ["module"] = "none" });
            await Ask(McpTools.LibraryAdd, new() { ["coordinates"] = "org.example:lib:1.0", ["module"] = "core" });
            said.Add(File.ReadAllText(Path.Combine(root, "core", "build.gradle")).ReplaceLineEndings("\n"));
            window.OpenSource(Path.Combine(root, "core", "src", "main", "java", "example", "Main.java"));
            await Ask(McpTools.Workspace, []);
        }
        finally
        {
            TaskCompletionSource closed = new();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, CancellationToken.None);
        }
        string all = string.Join('\n', said), hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tools)));
        if (Environment.GetEnvironmentVariable("WAYFARER_UNLINKED_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllText(Path.Combine(dump, "mcp.txt"), all);
            File.WriteAllText(Path.Combine(dump, "mcp-tools.txt"), tools);
            File.WriteAllText(Path.Combine(dump, "mcp-tools.sha"), hash);
            return;
        }
        Assert.Equal(AnswersAtTheBase, all);
        Assert.True(hash == ToolsAtTheBase, "The list of tools is another than the base's: " + hash);
    }
}
