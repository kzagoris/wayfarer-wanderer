using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Agents;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;

namespace WayfarerWanderer.Tests;

/// <summary>Focused tests for the Passenger 1.0.0 MCP and Agents bugfix sync.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class Passenger100McpAndAgentsTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string home = TestFolders.Create("wayfarer-p100-agents-");

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(home);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // -------------------------------------------------------------------------
    // #4001 — What an agent starts never steals typing focus
    // -------------------------------------------------------------------------

    [Fact]
    public void AgentAsksScopesBesideAndRecordsActionRefusal()
    {
        Assert.False(AgentAsks.Beside);
        Assert.False(AgentAsks.LeavesKeys(held: true));

        using (AgentAsks.Begin(true))
        {
            Assert.True(AgentAsks.Beside);
            Assert.False(AgentAsks.LeavesKeys(held: false));
            using (AgentAsks.ActionScope act = AgentAsks.Act())
            {
                Assert.True(AgentAsks.LeavesKeys(held: true));
                Assert.Equal(Refusals.PersonsKeys, act.Refused);
            }
            using (AgentAsks.Begin(false))
            {
                Assert.False(AgentAsks.Beside);
            }
            Assert.True(AgentAsks.Beside);
        }
        Assert.False(AgentAsks.Beside);
    }

    [AvaloniaFact]
    public void DockHostLeavesFocusedToolWindowAloneDuringAgentCalls()
    {
        TextBox focused = new();
        TextBox other = new();
        DockHost dock = new();
        ToolWindow terminal = new(ToolWindowIds.Terminal, "Terminal", "icon", focused, ToolAnchor.BottomLeft) { OpenAtFirst = true };
        ToolWindow build = new(ToolWindowIds.Build, "Build", "icon", other, ToolAnchor.BottomLeft);
        dock.Add(terminal);
        dock.Add(build);

        Window host = new() { Content = dock, Width = 800, Height = 600 };
        host.Show();
        try
        {
            focused.Focus();
            Assert.True(terminal.IsShown);
            Assert.True(focused.IsKeyboardFocusWithin);

            using (AgentAsks.Begin(true))
            using (AgentAsks.ActionScope act = AgentAsks.Act())
            {
                // Agent ShowBehind/ShowForAgent/Activate must not replace the focused window.
                dock.ShowForAgent(ToolWindowIds.Build);
                Assert.True(terminal.IsShown);
                Assert.False(build.IsShown);
                Assert.True(focused.IsKeyboardFocusWithin);
                Assert.Equal(Refusals.PersonsKeys, act.Refused);

                dock.Activate(ToolWindowIds.Build);
                Assert.True(terminal.IsShown);
                Assert.False(build.IsShown);

                // Agent Hide must not hide the window holding the person's keys.
                dock.Hide(ToolWindowIds.Terminal);
                Assert.True(terminal.IsShown);
                Assert.True(focused.IsKeyboardFocusWithin);
            }

            // Person's own calls still work normally.
            dock.Show(ToolWindowIds.Build);
            Assert.True(build.IsShown);
            Assert.False(terminal.IsShown);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public void DebugToolWindowShowTabLeavesFocusedTabDuringAgentCall()
    {
        DebugToolWindow debug = new();
        Window host = new() { Content = debug, Width = 800, Height = 600 };
        host.Show();
        try
        {
            debug.ShowTab(console: true);
            debug.Console.Focus();
            // Even when an agent asks for the Variables tab, the focused Console tab stays.
            using (AgentAsks.Begin(true))
            {
                debug.ShowTab(console: false);
                Assert.True(debug.Console.IsVisible);
            }
        }
        finally
        {
            host.Close();
        }
    }

    // -------------------------------------------------------------------------
    // #4179 — Bounded log tails & safe re-run guidance
    // -------------------------------------------------------------------------

    [Fact]
    public void LastLinesBoundsOutputSafelyAndPreservesTrailingNewlineAndSurrogates()
    {
        Assert.Equal(("one\ntwo\n", 0), AgentAnswers.LastLines("one\ntwo\n", 8));
        Assert.Equal(("two\nthree\n", 1), AgentAnswers.LastLines("one\ntwo\nthree\n", 11));
        Assert.Equal(("three", 2), AgentAnswers.LastLines("one\ntwo\nthree", 8));
        Assert.Equal(("…6789\n", 1), AgentAnswers.LastLines("one\n0123456789\n", 4));
        // Custom measure and surrogate safety.
        Assert.Equal(("two", 1), AgentAnswers.LastLines("one\ntwo", 7, line => line.Length * 2));
        Assert.Equal(("…b", 0), AgentAnswers.LastLines("a\U0001F600b", 2));

        string counted = string.Join('\n', Enumerable.Range(0, 20_000));
        (string kept, int left) = AgentAnswers.LastLines(counted, AgentAnswers.MostCharacters);
        Assert.True(kept.Length <= AgentAnswers.MostCharacters);
        Assert.EndsWith("\n19999", kept, StringComparison.Ordinal);
        Assert.Equal(20_000, kept.Split('\n').Length + left);

        Assert.Contains("if the command can safely run twice", AgentAnswers.RunAgain, StringComparison.Ordinal);
    }

    [Fact]
    public void ContainerExecAndLogsBoundHugeOutputsAndKeepExitCodeAndMaskSecrets()
    {
        string stdout = string.Join('\n', Enumerable.Range(1, 20_000)) + "\n";
        string stderr = "PASSWORD=supersecretvalue\n" + string.Join('\n', Enumerable.Range(1, 20_000)) + "\n";

        ContainerExecuted ran = WayfarerTools.HeldExec(3, stdout, stderr);
        string raw = JsonSerializer.Serialize(ran, McpHost.AnswerJson);
        Assert.True(raw.Length <= AgentAnswers.MostCharacters, $"HeldExec JSON was {raw.Length} chars");
        Assert.Equal(3, ran.ExitCode);
        Assert.EndsWith("\n20000\n", ran.Output, StringComparison.Ordinal);
        Assert.EndsWith("\n20000\n", ran.Errors, StringComparison.Ordinal);
        Assert.NotNull(ran.More);
        Assert.Contains(AgentAnswers.RunAgain, ran.More, StringComparison.Ordinal);

        string secretLog = "DB_PASSWORD=topsecretvalue\n" + string.Join('\n', Enumerable.Range(1, 10_000)) + "\n";
        string logAnswer = WayfarerTools.LastLogOf(secretLog, AgentAnswers.LogHolds);
        Assert.True(logAnswer.Length <= AgentAnswers.MostCharacters);
        Assert.Contains(AgentAnswers.LogHolds, logAnswer, StringComparison.Ordinal);
        Assert.EndsWith("\n10000\n", logAnswer, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecretvalue", logAnswer, StringComparison.Ordinal);

        string consoleAnswer = WayfarerTools.EndOf(string.Join('\n', Enumerable.Range(1, 15_000)), AgentAnswers.ConsoleHolds);
        Assert.True(consoleAnswer.Length <= AgentAnswers.MostCharacters);
        Assert.Contains(AgentAnswers.ConsoleHolds, consoleAnswer, StringComparison.Ordinal);
        Assert.EndsWith("\n15000", consoleAnswer, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // #4246 — Mixed EOL occurrences and replacements
    // -------------------------------------------------------------------------

    [Fact]
    public void LineEndingsOccurrencesMatchesPlainCountsAcrossMixedBreaks()
    {
        Random random = new(4246);
        for (int round = 0; round < 3_000; round++)
        {
            string had = Made(random, 40, ["\n", "\r\n"]);
            string sought = Made(random, 6, ["\n"]) is { Length: > 0 } made ? made : "\n";
            TextSnapshot plain = TextSnapshot.From(had.Replace("\r\n", "\n", StringComparison.Ordinal));
            TextSnapshot text = TextSnapshot.From(had);
            List<TextRange> found = [.. LineEndings.Occurrences(text, sought)];
            Assert.True(found.Count == plain.Occurrences(sought).Count()
                && found.All(range => text.GetText(range).Replace("\r\n", "\n", StringComparison.Ordinal) == sought),
                $"\"{sought}\" mismatch in round {round}");
        }

        static string Made(Random random, int most, string[] breaks) =>
            string.Concat(Enumerable.Range(0, random.Next(most)).Select(_ => random.Next(3) == 0 ? breaks[random.Next(breaks.Length)] : random.Next(3) == 0 ? "b" : "a"));
    }

    [Theory]
    [InlineData("a\nb\r\nc", "a\nB\nc", "a\nB\r\nc")]
    [InlineData("a\r\nb\nc", "a\nc", "a\r\nc")]
    [InlineData("a\nb", "a\nx\nb", "a\nx|b")]
    [InlineData("a\nb\r\nc\nd", "new\nb\nc\nd", "new\nb\r\nc\nd")]
    [InlineData("a\nb\r\nc\nd", "x\ny\nz\nc\nd", "x|y|z\r\nc\nd")]
    [InlineData("a\nb", "", "")]
    [InlineData("a", "a\nb", "a|b")]
    public void LineEndingsThroughKeepsExistingBreaksAndUsesFileUsualForNew(string had, string written, string expected) =>
        Assert.Equal(expected.Replace("|", "<eol>", StringComparison.Ordinal), LineEndings.Through(had, written, "<eol>"));

    [AvaloniaFact]
    public async Task EditToolMatchesAndPreservesMixedLineEndings()
    {
        string folder = McpWindowTests.Folder();
        string mixed = Path.Combine(folder, "Mixed.txt");
        File.WriteAllText(mixed, "first\r\nsecond\nthird\r\nfourth\r\n");
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"));
        try
        {
            await using McpClient client = await McpWindowTests.ConnectAsync(window);
            string answer = McpWindowTests.Text(await McpWindowTests.CallAsync(client, McpTools.Edit, new()
            {
                ["path"] = "Mixed.txt",
                ["oldText"] = "second\nthird\nfourth",
                ["newText"] = "2nd\n3rd\nfourth",
            }));
            Assert.Equal("Changed Mixed.txt at line 2, saved:\n     2\t2nd\n     3\t3rd\n     4\tfourth", answer);
            Assert.Equal("first\r\n2nd\n3rd\r\nfourth\r\n", File.ReadAllText(mixed));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    // -------------------------------------------------------------------------
    // #4220 — Partial-line commit via MCP commits all named hunks of partially staged file
    // -------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task VcsCommitWithLinesNamingEveryChangeOfPartiallyStagedFileCommitsAll()
    {
        string folder = McpWindowTests.Folder();
        string notes = Path.Combine(folder, "Notes.txt");
        File.WriteAllText(notes, "one\nTWO\nthree\nfour\n");
        await GitAsync(folder, "init", "-b", "main");
        await GitAsync(folder, "config", "user.email", "test@example.com");
        await GitAsync(folder, "config", "user.name", "Test");
        await GitAsync(folder, "add", ".");
        await GitAsync(folder, "commit", "-m", "Initial");

        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"));
        try
        {
            await using McpClient client = await McpWindowTests.ConnectAsync(window);
            File.WriteAllText(notes, "ONE\nTWO\nthree\nFOUR\n");
            await McpWindowTests.CallAsync(client, McpTools.VcsCommit, new()
            {
                ["stage"] = true,
                ["lines"] = new Dictionary<string, string> { ["Notes.txt"] = "1" },
            });
            await McpWindowTests.CallAsync(client, McpTools.VcsCommit, new()
            {
                ["message"] = "The rest",
                ["lines"] = new Dictionary<string, string> { ["Notes.txt"] = "1,4" },
            });
            Assert.Equal("ONE\nTWO\nthree\nFOUR\n", await GitAsync(folder, "show", "HEAD:Notes.txt"));
            Assert.Equal(string.Empty, (await GitAsync(folder, "status", "--porcelain")).Trim());
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    // -------------------------------------------------------------------------
    // #4178 — breakpoint_set preserves unspecified fields
    // -------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task BreakpointSetPreservesUnspecifiedFieldsAndClearsOnEmptyOrFalse()
    {
        string folder = McpWindowTests.Folder();
        string main = Path.Combine(folder, "Main.java");
        File.WriteAllText(main, "public class Main {\n  public static void main(String[] args) {\n    int x = 1;\n    System.out.println(x);\n  }\n}\n");
        EditorWindow window = await OpenedAsync(folder, main);
        try
        {
            await using McpClient client = await McpWindowTests.ConnectAsync(window);
            await McpWindowTests.CallAsync(client, McpTools.BreakpointSet, new()
            {
                ["path"] = "Main.java",
                ["line"] = 3,
                ["condition"] = "x == 1",
                ["hitCondition"] = ">=2",
                ["logMessage"] = "hit {x}",
                ["suspend"] = false,
                ["temporary"] = true,
            });
            JsonElement bp = Assert.Single(McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.BreakpointSet, new()
            {
                ["path"] = "Main.java",
                ["line"] = 3,
                ["enabled"] = false,
            })).EnumerateArray());
            Assert.False(bp.GetProperty("enabled").GetBoolean());
            Assert.Equal("x == 1", bp.GetProperty("condition").GetString());
            Assert.Equal(">=2", bp.GetProperty("hitCondition").GetString());
            Assert.Equal("hit {x}", bp.GetProperty("logMessage").GetString());
            Assert.False(bp.GetProperty("suspend").GetBoolean());
            Assert.True(bp.GetProperty("temporary").GetBoolean());

            JsonElement cleared = Assert.Single(McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.BreakpointSet, new()
            {
                ["path"] = "Main.java",
                ["line"] = 3,
                ["enabled"] = true,
                ["condition"] = string.Empty,
                ["logMessage"] = string.Empty,
                ["temporary"] = false,
            })).EnumerateArray());
            Assert.True(cleared.GetProperty("enabled").GetBoolean());
            Assert.True(string.IsNullOrEmpty(cleared.TryGetProperty("condition", out JsonElement c) ? c.GetString() : null));
            Assert.True(string.IsNullOrEmpty(cleared.TryGetProperty("logMessage", out JsonElement l) ? l.GetString() : null));
            Assert.Equal(">=2", cleared.GetProperty("hitCondition").GetString());
            Assert.True(cleared.GetProperty("suspend").GetBoolean());
            Assert.False(cleared.GetProperty("temporary").GetBoolean());
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    // -------------------------------------------------------------------------
    // #4162 — Codex/Grok config.toml preserves unrelated arrays & comments
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void TomlConfigPreservesFollowingArraysAndComments(string eol)
    {
        const string Before = "model = \"x\"\n\n";
        const string Own = "[mcp_servers.wayfarer]\ncommand = \"/old/Wayfarer\"\nargs = [\"--mcp-attach\"]\n\n[mcp_servers.wayfarer.env]\n# of ours\nK = \"v\"\n";
        const string Skills = "[[skills.config]]\npath = \"/home/me/SKILL.md\"\nenabled = false\n";
        const string Next = "\n# The staging database, needs the VPN\n[mcp_servers.db]\ncommand = \"db-mcp\"\n";
        const string Last = "\n# the end\n";

        foreach (string after in new[] { Skills, Skills + Next, Next[1..], Next[1..] + Last, Last[1..], Next[1..] + "\n" + Skills })
        {
            string text = (Before + Own + "\n" + after).ReplaceLineEndings(eol);
            (string? without, string? problem) = AgentConfigs.Without(text, EntryShape.Toml);
            Assert.Null(problem);
            Assert.Equal((Before + after).ReplaceLineEndings(eol), without);
            (string? with, string? problem2) = AgentConfigs.With(text, EntryShape.Toml, "[mcp_servers.wayfarer]\ncommand = \"/new/Wayfarer\"");
            Assert.Null(problem2);
            Assert.Equal((Before + "[mcp_servers.wayfarer]\ncommand = \"/new/Wayfarer\"\n\n" + after).ReplaceLineEndings(eol), with);
        }
        Assert.Equal(Before.TrimEnd().ReplaceLineEndings(eol) + eol, AgentConfigs.Without((Before + Own).ReplaceLineEndings(eol), EntryShape.Toml).Text);
    }

    // -------------------------------------------------------------------------
    // #3868 — Off-PATH agent detection & offer tracking
    // -------------------------------------------------------------------------

    [Fact]
    public void AgentsAreFoundInInstallerFoldersWhenMissingFromPath()
    {
        string ending = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        foreach ((string id, AgentSystem system, string[] at) in new (string, AgentSystem, string[])[]
        {
            ("antigravity", AgentSystem.Windows, ["AppData", "Local", "agy", "bin", "agy"]),
            ("antigravity", AgentSystem.MacOS, [".local", "bin", "agy"]),
            ("claude-code", AgentSystem.Linux, [".local", "bin", "claude"]),
            ("opencode", AgentSystem.Linux, [".opencode", "bin", "opencode"]),
        })
        {
            AgentSurface surface = AgentSurface.All.Single(s => s.Id == id);
            AgentMachine machine = AgentMachine.StandIn(home, system);
            string command = Path.Combine([home, .. at]) + ending;
            Assert.False(AgentStates.Of(surface, machine, null).Installed);
            WriteExecutable(command);
            AgentState found = AgentStates.Of(surface, machine, null);
            Assert.True(found.Installed);
            Assert.Equal(command, found.Program);
            File.Delete(command);
        }

        // PATH wins over installer folder.
        AgentSurface claude = AgentSurface.All.Single(s => s.Id == "claude-code");
        string inLocal = Path.Combine(home, ".local", "bin", "claude" + ending);
        string onPath = Path.Combine(home, AgentMachine.StandInCommands, "claude" + ending);
        WriteExecutable(inLocal);
        WriteExecutable(onPath);
        Assert.Equal(onPath, AgentStates.Of(claude, AgentMachine.StandIn(home, AgentSystem.MacOS), null).Program);
    }

    [Fact]
    public void AgentOffersReoffersWhenCliArrivesAfterFolderOnlyOffer()
    {
        AgentSurface antigravity = AgentSurface.All.Single(s => s.Id == "antigravity");
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity"));
        AgentState folderOnly = AgentStates.Of(antigravity, AgentMachine.StandIn(home, AgentSystem.Linux), null);

        string agy = Path.Combine(home, AgentMachine.StandInCommands, "agy" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
        WriteExecutable(agy);
        AgentState withCommand = AgentStates.Of(antigravity, AgentMachine.StandIn(home, AgentSystem.Linux), null);

        string[] offered = [AgentOffers.KeyOf(folderOnly)];
        Assert.True(AgentOffers.Asks([], folderOnly));
        Assert.False(AgentOffers.Asks(offered, folderOnly));
        Assert.True(AgentOffers.Asks(offered, withCommand));
        offered = [.. offered, AgentOffers.KeyOf(withCommand)];
        Assert.False(AgentOffers.Asks(offered, withCommand));
        Assert.False(AgentOffers.Asks(offered, folderOnly));

        // Legacy id-only offer: stays quiet until a start observes the command missing.
        string[] legacy = ["antigravity"];
        Assert.False(AgentOffers.Asks(legacy, withCommand));
        Assert.False(AgentOffers.Asks(legacy, folderOnly));
        Assert.Empty(AgentOffers.Missing(legacy, [withCommand]));
        string[] afterLook = [.. legacy, .. AgentOffers.Missing(legacy, [folderOnly])];
        Assert.True(AgentOffers.Asks(afterLook, withCommand));
        Assert.False(AgentOffers.Asks(afterLook, folderOnly));
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static void WriteExecutable(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task<EditorWindow> OpenedAsync(string folder, string file)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = new(null) { AgentsUnattended = true };
        window.Show();
        await window.OpenWorkspaceAsync(folder);
        window.OpenSource(file);
        return window;
    }

    private static async Task<string> GitAsync(string folder, params string[] args)
    {
        ProcessStartInfo psi = new("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        using Process process = Process.Start(psi)!;
        Task<string> outTask = process.StandardOutput.ReadToEndAsync(Cancel);
        Task<string> errTask = process.StandardError.ReadToEndAsync(Cancel);
        await Task.WhenAll(outTask, errTask, process.WaitForExitAsync(Cancel));
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed ({process.ExitCode}): {errTask.Result}");
        return outTask.Result;
    }
}
