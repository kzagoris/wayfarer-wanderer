using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.1's MCP fixes as Wayfarer has them: ide_action refusing an action a tool does, naming the tool,
/// and asking nobody (#2770); refusals in Wayfarer's words alone (#2762, #2784); update checks the person's alone (#2782);
/// a file's diagnostics by place (#2778); a caller at each of its calls in the order written (#2764); symbol_info in a
/// .gitignore and a .gitattributes (#2169); and a terminal line wider than the terminal read whole.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpBoundsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task IdeActionRefusesAnActionAToolDoesNamingTheToolAndAsksNobody()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"), unattended: false);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            Task<CallToolResult> joined = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(joined)).IsError);

            // Every action of the table is one the window declares, and its tool one the agent is offered.
            string[] listed = [.. (await agent.ListToolsAsync(cancellationToken: Cancel)).Select(t => t.Name)];
            string[] undeclared = [.. McpTools.Covered.Keys.Where(action => window.Actions.Registry[action] is null)];
            Assert.True(undeclared.Length == 0, $"No action of the window's: {string.Join(", ", undeclared)}");
            string[] unlisted = [.. McpTools.Covered.Values.Except(listed)];
            Assert.True(unlisted.Length == 0, $"No tool offered: {string.Join(", ", unlisted)}");

            // ide_actions leaves them out, and says a toggle's state.
            string actions = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.IdeActions, []));
            string[] ids = [.. actions.Split('\n').Select(l => l.Split(':')[0])];
            Assert.Contains(AppActions.ShowBuild, ids);
            Assert.DoesNotContain(ids, McpTools.Covered.ContainsKey);
            string grouping = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.IdeActions, new() { ["query"] = "Group by Directory" }));
            Assert.StartsWith($"{AppActions.GroupByDirectory}: Group by Directory [Git]", grouping, StringComparison.Ordinal);
            Assert.Contains(window.Vcs.GroupsByDirectory ? " (on)" : " (off)", grouping, StringComparison.Ordinal);

            // ide_action refuses each, naming its tool, with no question to the person, as it changes nothing.
            foreach ((string action, string tool) in McpTools.Covered)
            {
                CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action });
                Assert.Equal(WayfarerTools.CoveredBy(action, tool), McpWindowTests.Text(refused));
                Assert.Empty(window.AgentQuestions);
            }
            Assert.Equal("app.build is the build tool's to do: call build", WayfarerTools.CoveredBy(AppActions.Build, McpTools.Build));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task RefusalsReadInWayfarersWordsAloneAndUpdateChecksAreThePersons()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"));
        AppSettings before = window.SettingsKept.Value;
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // An argument's refusal without .NET's "(Parameter …)", and none wrapped in the SDK's "An error occurred invoking".
            CallToolResult unknown = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = "nowhere.action" });
            Assert.Equal("No action is called nowhere.action: ide_actions lists them, a query narrowing it to those whose id, name or group holds it",
                McpWindowTests.Text(unknown));
            CallToolResult sideways = await McpWindowTests.Refused(agent, McpTools.Hierarchy, new()
            {
                ["path"] = "Main.java",
                ["line"] = 1,
                ["column"] = 7,
                ["direction"] = "sideways",
            });
            Assert.Equal("direction 'sideways' is none of callers, callees, supertypes, subtypes, implementations", McpWindowTests.Text(sideways));
            CallToolResult loud = await McpWindowTests.Refused(agent, McpTools.Diagnostics, new() { ["severity"] = "loud" });
            Assert.Equal("severity loud is none of error, warning, info, hint", McpWindowTests.Text(loud));
            CallToolResult nowhere = await McpWindowTests.Refused(agent, McpTools.EditorText, new() { ["path"] = "Nowhere.java" });
            Assert.DoesNotContain("An error occurred", McpWindowTests.Text(nowhere), StringComparison.Ordinal);
            Assert.DoesNotContain("(Parameter", McpWindowTests.Text(nowhere), StringComparison.Ordinal);
            Assert.Contains("Nowhere.java", McpWindowTests.Text(nowhere), StringComparison.Ordinal);
            Assert.Equal("Give line and column with path", WayfarerTools.RefusalWords(new ArgumentException("Give line and column with path", "line")));

            // Update checks are the person's alone: refused, and left on.
            Assert.True(window.SettingsKept.Value.CheckForUpdates);
            CallToolResult updates = await McpWindowTests.Refused(agent, McpTools.SettingsSet, new()
            {
                ["changes"] = new Dictionary<string, object?> { ["checkForUpdates"] = false },
            });
            Assert.Contains(Refusals.UpdateChecksAreThePersons, McpWindowTests.Text(updates), StringComparison.Ordinal);
            Assert.True(window.SettingsKept.Value.CheckForUpdates);
            Assert.Contains("checkForUpdates", McpHost.Instructions(attached: true), StringComparison.Ordinal);
        }
        finally
        {
            window.SettingsKept.Update(_ => before);
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task AFilesDiagnosticsComeByPlaceAndTheWorkspacesSeverestFirst()
    {
        string folder = TestFolders.Create("wayfarer-mcp-order-");
        string main = Path.Combine(folder, "Main.java");
        string other = Path.Combine(folder, "Other.java");
        File.WriteAllText(main, "class Main {\n    int a = 1;\n    int b = 2;\n}\n");
        File.WriteAllText(other, "class Other {}\n");
        EditorWindow window = await OpenedAsync(folder, main);
        try
        {
            TestLanguageSession.Install(window, folder);
            window.ApplyDiagnostics(main,
            [
                new(main, 2, 8, 2, 9, JvmDiagnosticSeverity.Error, "b cannot be resolved", "1"),
                new(main, 1, 8, 1, 9, JvmDiagnosticSeverity.Warning, "a is not used", "2"),
                new(main, 0, 6, 0, 10, JvmDiagnosticSeverity.Information, "Main could be final", "3"),
                new(main, 1, 4, 1, 7, JvmDiagnosticSeverity.Error, "int cannot be here", "4"),
            ]);
            window.ApplyDiagnostics(other, [new(other, 0, 6, 0, 11, JvmDiagnosticSeverity.Warning, "Other is not used", "5")]);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // A file's by place, as the editor marks them, whatever their severity.
            JsonElement file = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Diagnostics, new() { ["path"] = "Main.java" }));
            Assert.Equal(["1:7 info", "2:5 error", "2:9 warning", "3:9 error"],
                file.EnumerateArray().Select(f => $"{f.GetProperty("line").GetInt32()}:{f.GetProperty("column").GetInt32()} {f.GetProperty("severity").GetString()}"));

            // The Problems window's, the severest first, then by file and place.
            JsonElement all = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Diagnostics, []));
            Assert.Equal(["Main.java:2 error", "Main.java:3 error", "Main.java:2 warning", "Other.java:1 warning", "Main.java:1 info"],
                all.EnumerateArray().Select(f => $"{f.GetProperty("path").GetString()}:{f.GetProperty("line").GetInt32()} {f.GetProperty("severity").GetString()}"));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task ACallerIsListedAtEachOfItsCallsInTheOrderTheyAreWritten()
    {
        string folder = TestFolders.Create("wayfarer-mcp-callers-");
        string main = Path.Combine(folder, "Main.java");
        string[] lines =
        [
            "class Main {",
            "    int twice(int v) { return v * 2; }",
            "    int quad(int v) { return twice(twice(v)); }",
            "    void loop() {",
            "        twice(1);",
            "        twice(2);",
            "    }",
            "}",
        ];
        File.WriteAllText(main, string.Join('\n', lines) + "\n");
        int outer = lines[2].IndexOf("twice(", StringComparison.Ordinal);
        int inner = lines[2].IndexOf("twice(", outer + 1, StringComparison.Ordinal);
        EditorWindow window = await OpenedAsync(folder, main);
        try
        {
            // The server gives each caller's calls in an order of its own.
            JsonElement callers = TestLanguageSession.Json($$"""
                [
                  { "from": {{Item("quad", main, 2, 8)}}, "fromRanges": [ {{Range(2, inner)}}, {{Range(2, outer)}} ] },
                  { "from": {{Item("loop", main, 3, 9)}}, "fromRanges": [ {{Range(5, 8)}}, {{Range(4, 8)}} ] }
                ]
                """);
            TestLanguageSession.Install(window, folder, responder: (method, _, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareCallHierarchy" => TestLanguageSession.HierarchyItem("twice", 6, main, 1, 8),
                "callHierarchy/incomingCalls" => callers,
                _ => null,
            }));
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            JsonElement entries = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Hierarchy, new()
            {
                ["path"] = "Main.java",
                ["line"] = 2,
                ["column"] = 10,
                ["direction"] = "callers",
            }));
            Assert.Equal([$"quad 3:{outer + 1}", $"quad 3:{inner + 1}", "loop 5:9", "loop 6:9"],
                entries.EnumerateArray().Select(e => $"{e.GetProperty("name").GetString()} {e.GetProperty("line").GetInt32()}:{e.GetProperty("column").GetInt32()}"));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }

        static string Range(int line, int column) =>
            $$"""{ "start": { "line": {{line}}, "character": {{column}} }, "end": { "line": {{line}}, "character": {{column + 5}} } }""";

        static string Item(string name, string path, int line, int column) =>
            $$"""{ "name": "{{name}}", "kind": 6, "uri": "{{new Uri(path).AbsoluteUri}}", "range": {{Range(line, column)}}, "selectionRange": {{Range(line, column)}} }""";
    }

    [AvaloniaFact]
    public async Task SymbolInfoSaysWhatAGitignoreLineAndAGitattributesValueDo()
    {
        string folder = McpWindowTests.Folder();
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "*.log\n");
        File.WriteAllText(Path.Combine(folder, ".gitattributes"), "*.sh eol=cr\n");
        File.WriteAllText(Path.Combine(folder, "app.log"), "log\n");
        McpWindowTests.Git(folder, "init", "-b", "main");
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"));
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string ignored = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.SymbolInfo, new()
            {
                ["path"] = ".gitignore",
                ["line"] = 1,
                ["column"] = 2,
            }));
            Assert.Contains("Ignores 1 path here: app.log", ignored, StringComparison.Ordinal);
            string attributes = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.SymbolInfo, new()
            {
                ["path"] = ".gitattributes",
                ["line"] = 1,
                ["column"] = 10,
            }));
            Assert.Contains("```gitattributes", attributes, StringComparison.Ordinal);
            Assert.Contains("eol takes lf or crlf, not cr", attributes, StringComparison.Ordinal);

            // An .editorconfig's key says what it does and takes; a section's glob, what files it matches (Item 3).
            File.WriteAllText(Path.Combine(folder, ".editorconfig"), "root = true\n\n[*.log]\nindent_style = space\n");
            string key = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.SymbolInfo, new()
            {
                ["path"] = ".editorconfig",
                ["line"] = 4,
                ["column"] = 3,
            }));
            Assert.Contains("```editorconfig\nindent_style", key, StringComparison.Ordinal);
            Assert.Contains("Takes tab or space", key, StringComparison.Ordinal);
            string glob = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.SymbolInfo, new()
            {
                ["path"] = ".editorconfig",
                ["line"] = 3,
                ["column"] = 3,
            }));
            Assert.Contains("Matches 1 file: app.log", glob, StringComparison.Ordinal);

            // The tools a language server answers say what these files have instead.
            foreach (string tool in new[] { McpTools.Definition, McpTools.Usages })
            {
                CallToolResult refused = await McpWindowTests.Refused(agent, tool, new() { ["path"] = ".gitignore", ["line"] = 1, ["column"] = 2 });
                Assert.Contains("symbol_info says what a .gitignore's line ignores", McpWindowTests.Text(refused), StringComparison.Ordinal);
            }
            await McpWindowTests.Refused(agent, McpTools.SymbolInfo, new() { ["path"] = ".gitignore", ["line"] = 9, ["column"] = 1 });
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>A line too long for what an answer holds, before a short one, comes as its end marked cut, never dropped.</summary>
    [Fact]
    public void ALongLineBeforeAShortOneComesAsItsEnd()
    {
        string tail = WayfarerTools.TailLines([new string('x', 200_000) + "END", "$ "], 10);
        Assert.EndsWith("END\n$ ", tail, StringComparison.Ordinal);
        Assert.StartsWith("…x", tail, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ATerminalLineWiderThanTheTerminalReachesTheAgentWhole()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"));
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string wide = new('0', 400);
            CallToolResult ran = await McpWindowTests.CallAsync(agent, McpTools.TerminalRun, new()
            {
                ["command"] = "printf '%0400d\\n' 0",
                ["waitSeconds"] = 15,
            });
            Assert.Contains(wide, McpWindowTests.Text(ran).Split('\n'));
            Assert.True(window.TerminalPanel.AgentShell!.Screen.Columns < wide.Length, "The terminal is wide enough that the line never wrapped");
            // The agent's shell, the only tab, is the one output of terminal reads.
            Assert.Same(window.TerminalPanel.AgentShell, window.TerminalPanel.Active);
            string output = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "terminal" }));
            Assert.Contains(wide, output.Split('\n'));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    private static async Task<EditorWindow> OpenedAsync(string folder, string file, bool unattended = true)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = unattended;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        window.OpenSource(file);
        return window;
    }

    /// <summary>Claude Code cuts a server's instructions, so an agent reads each mode's to its end: what a person's window asks
    /// and refuses, and what holds for every tool.</summary>
    [Fact]
    public void AnAgentReadsTheInstructionsWhole()
    {
        string attached = McpHost.Instructions(attached: true);
        string own = McpHost.Instructions(attached: false);
        Assert.InRange(attached.Length, 1, McpHost.MostInstructions);
        Assert.InRange(own.Length, 1, McpHost.MostInstructions);
        Assert.Contains(McpTools.RequestFullAccess, attached, StringComparison.Ordinal);
        Assert.All(McpTools.Untrusted.Keys, tool => Assert.Contains(tool, attached, StringComparison.Ordinal));
        Assert.DoesNotContain(McpTools.RequestFullAccess, own, StringComparison.Ordinal);
        Assert.All((string[])[attached, own], told => Assert.Contains("another Git worktree, give full paths", told, StringComparison.Ordinal));
        Assert.Contains("a change needs a window of theirs", attached, StringComparison.Ordinal);
        Assert.DoesNotContain("a change needs a window of theirs", own, StringComparison.Ordinal);
    }
}
