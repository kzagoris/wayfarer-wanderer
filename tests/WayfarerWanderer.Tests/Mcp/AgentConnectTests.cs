// Adapted from Passenger 914d39e52 tests (the agents' connecting), MIT (notices/Passenger/LICENSE).
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Agents;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>One-click agent connection: each agent's configuration found in a stand-in home (never the person's), Wayfarer's
/// entry written into it and taken out again with every other server, comment and line of the file kept, atomically, its
/// BOM and line breaks as they were; each change shown first as the exact diff it writes; a file that does not read, or
/// names Wayfarer in a way that is not read, left alone; the offer of the agents found made once, Don't Ask Again for
/// good; and Settings › Agents listing them with Connect and Disconnect.</summary>
public sealed class AgentConnectTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Exe = "/opt/Wayfarer Wanderer/WayfarerWanderer.App";

    private readonly string home = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-agents-home-").FullName);

    private readonly string project = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-agents-project-").FullName);

    public void Dispose()
    {
        foreach (string folder in new[] { home, project })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private AgentMachine Machine => AgentMachine.StandIn(home, AgentSystem.Linux);

    private AgentSetup Setup(string? folder = null) => new(Exe, folder, ShellKind.Posix);

    private AgentOffer Offer(string id, string? folder = null) =>
        Assert.Single(AgentConnector.Read(Machine, Setup(folder), folder), offer => offer.State.Surface.Id == id);

    private string InHome(params string[] parts)
    {
        string path = Path.Combine([home, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>Applies a plan (a file's change) and says what it came to.</summary>
    private static void Apply(AgentPlan plan)
    {
        Assert.Empty(plan.Commands);
        Assert.Null(AgentConnector.Write(plan.File!, plan.Change!));
    }

    [Fact]
    public void ClaudeDesktopsConfigTakesWayfarersEntryAndGivesItBackLeavingTheOtherServersAndPreferences()
    {
        string config = InHome(".config", "Claude", "claude_desktop_config.json");
        string before = """
            {
              "mcpServers": {
                "other": {
                  "command": "/usr/bin/other",
                  "args": ["--serve"]
                }
              },
              "preferences": { "theme": "dark" }
            }

            """;
        File.WriteAllText(config, before);

        AgentOffer found = Offer("claude-desktop", project);
        Assert.True(found.State.Installed);
        Assert.False(found.State.Connected);
        Assert.True(found.Offered);
        AgentPlan plan = Assert.IsType<AgentPlan>(found.Everywhere.Plan);
        Assert.Equal("~/.config/Claude/claude_desktop_config.json".Replace('/', Path.DirectorySeparatorChar), plan.FileShown);
        // The diff shows exactly what Connect writes: Wayfarer's entry added, nothing else.
        string diff = plan.Diff;
        Assert.StartsWith("--- a/", diff, StringComparison.Ordinal);
        Assert.Contains("+    \"wayfarer\": {", diff, StringComparison.Ordinal);
        Assert.Contains($"+        \"{project.Replace("\\", "\\\\", StringComparison.Ordinal)}\"", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("\n-", diff, StringComparison.Ordinal);

        Apply(plan);
        string connected = File.ReadAllText(config);
        Assert.Equal(plan.Text, connected);
        using (JsonDocument read = JsonDocument.Parse(connected))
        {
            JsonElement servers = read.RootElement.GetProperty("mcpServers");
            Assert.Equal("/usr/bin/other", servers.GetProperty("other").GetProperty("command").GetString());
            Assert.Equal(Exe, servers.GetProperty("wayfarer").GetProperty("command").GetString());
            Assert.Equal(["--mcp-attach", project], servers.GetProperty("wayfarer").GetProperty("args").EnumerateArray().Select(a => a.GetString()));
            Assert.Equal("dark", read.RootElement.GetProperty("preferences").GetProperty("theme").GetString());
        }
        Assert.Contains("""
                "other": {
                  "command": "/usr/bin/other",
                  "args": ["--serve"]
                }
            """.ReplaceLineEndings("\n"), connected, StringComparison.Ordinal);
        Assert.Equal([config], Directory.GetFiles(Path.GetDirectoryName(config)!));

        // Connected: its program is not there (a stand-in path), so the entry names a Wayfarer that is gone, which Fix mends.
        AgentOffer after = Offer("claude-desktop", project);
        Assert.NotNull(after.State.Everywhere);
        Assert.Equal(project, after.State.Everywhere!.Folder);
        AgentPlan leave = Assert.IsType<AgentPlan>(after.LeaveEverywhere.Plan);
        Assert.Contains("-    \"wayfarer\": {", leave.Diff, StringComparison.Ordinal);
        Apply(leave);
        Assert.Equal(before.ReplaceLineEndings("\n"), File.ReadAllText(config).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ClaudeDesktopWantsAFolderOpenAndIsNotStartedWithoutItsSettingsFolder()
    {
        Assert.False(Offer("claude-desktop").State.Installed);
        Directory.CreateDirectory(Path.Combine(home, ".config", "Claude"));
        AgentOffer found = Offer("claude-desktop");
        Assert.True(found.State.Installed);
        Assert.Null(found.Everywhere.Plan);
        Assert.Equal("Claude Desktop works in one folder at a time: open the folder first", found.Everywhere.Refused);
        Assert.NotNull(Offer("claude-desktop", project).Everywhere.Plan);
    }

    [Fact]
    public void CodexsTomlKeepsItsCommentsAndOtherTablesAndLosesOnlyWayfarersTable()
    {
        string config = InHome(".codex", "config.toml");
        string before = "# my settings\nmodel = \"gpt\"\n\n[mcp_servers.other]\ncommand = \"other\" # keep me\nargs = [\"a\"]\n";
        File.WriteAllText(config, before);

        AgentOffer found = Offer("codex", project);
        Assert.True(found.Offered);
        AgentPlan plan = Assert.IsType<AgentPlan>(found.Everywhere.Plan);
        Apply(plan);
        string connected = File.ReadAllText(config);
        Assert.StartsWith(before, connected, StringComparison.Ordinal);
        Assert.Contains($"[mcp_servers.wayfarer]\ncommand = \"{Exe}\"\nargs = [\"--mcp-attach\"]\ntool_timeout_sec = {AgentSetup.CodexTimeout}\n", connected, StringComparison.Ordinal);

        // Written again over itself (Fix): the one table, rewritten in place.
        AgentPlan again = Assert.IsType<AgentPlan>(Offer("codex", project).Everywhere.Plan);
        Assert.Equal(string.Empty, again.Diff);
        Apply(again);
        Assert.Equal(connected, File.ReadAllText(config));

        AgentPlan leave = Assert.IsType<AgentPlan>(Offer("codex", project).LeaveEverywhere.Plan);
        Apply(leave);
        Assert.Equal(before, File.ReadAllText(config));
    }

    [Fact]
    public void ATomlNamingWayfarerInlineOrAJsonThatDoesNotReadIsLeftAlone()
    {
        string toml = InHome(".codex", "config.toml");
        string inline = "[mcp_servers]\nwayfarer = { command = \"x\" }\n";
        File.WriteAllText(toml, inline);
        AgentOffer codex = Offer("codex", project);
        Assert.Null(codex.Everywhere.Plan);
        Assert.Contains("inline table or by dotted keys", codex.Everywhere.Refused, StringComparison.Ordinal);
        Assert.Equal(inline, File.ReadAllText(toml));

        string json = InHome(".copilot", "mcp-config.json");
        File.WriteAllText(json, "{ \"mcpServers\": { \"other\": { } ");
        AgentOffer copilot = Offer("copilot", project);
        Assert.Null(copilot.Everywhere.Plan);
        Assert.StartsWith($"~{Path.DirectorySeparatorChar}.copilot{Path.DirectorySeparatorChar}mcp-config.json is left as it is: it does not read as JSON", copilot.Everywhere.Refused, StringComparison.Ordinal);
    }

    [Fact]
    public void CopilotsJsonKeepsItsBomCrlfCommentsAndTrailingCommasAndItsEntryHasItsTimeoutAndTools()
    {
        string config = InHome(".copilot", "mcp-config.json");
        string before = "{\r\n  // mine\r\n  \"mcpServers\": {\r\n    \"other\": { \"command\": \"o\" },\r\n  },\r\n}\r\n";
        File.WriteAllBytes(config, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(before)]);

        AgentPlan plan = Assert.IsType<AgentPlan>(Offer("copilot", project).Everywhere.Plan);
        Apply(plan);
        byte[] written = File.ReadAllBytes(config);
        Assert.True(written.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()), "The file's BOM was lost");
        string text = Encoding.UTF8.GetString(written.AsSpan(3));
        Assert.Contains("  // mine\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\"other\": { \"command\": \"o\" },\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("\"type\": \"stdio\"", text, StringComparison.Ordinal);
        Assert.Contains("\"tools\": [", text, StringComparison.Ordinal);
        Assert.Contains($"\"timeout\": {AgentSetup.CopilotTimeout}", text, StringComparison.Ordinal);

        Apply(Assert.IsType<AgentPlan>(Offer("copilot", project).LeaveEverywhere.Plan));
        Assert.Equal(before, Encoding.UTF8.GetString(File.ReadAllBytes(config).AsSpan(3)));
    }

    [Fact]
    public void OpenCodeTakesTheEntryOfTheVersionItsFileIsWrittenFor()
    {
        string config = InHome(".config", "opencode", "opencode.jsonc");
        File.WriteAllText(config, "{\n  // v2\n  \"mcp\": { \"servers\": { \"other\": { \"type\": \"local\", \"command\": [\"o\"] } } }\n}\n");
        AgentPlan plan = Assert.IsType<AgentPlan>(Offer("opencode", project).Everywhere.Plan);
        Apply(plan);
        string text = File.ReadAllText(config);
        Assert.Contains("// v2", text, StringComparison.Ordinal);
        using (JsonDocument read = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }))
        {
            JsonElement servers = read.RootElement.GetProperty("mcp").GetProperty("servers");
            Assert.Equal("local", servers.GetProperty("other").GetProperty("type").GetString());
            JsonElement entry = servers.GetProperty("wayfarer");
            Assert.False(entry.GetProperty("codemode").GetBoolean());
            Assert.Equal(AgentSetup.OpenCode2Timeout, entry.GetProperty("timeout").GetProperty("execution").GetInt32());
        }
        Assert.True(Offer("opencode", project).State.Everywhere is { Program: Exe });

        // A version 1 file takes version 1's entry.
        File.WriteAllText(config, "{ \"mcp\": { \"other\": { \"type\": \"local\", \"command\": [\"o\"] } } }\n");
        AgentPlan first = Assert.IsType<AgentPlan>(Offer("opencode", project).Everywhere.Plan);
        using (JsonDocument read = JsonDocument.Parse(first.Text!))
        {
            JsonElement entry = read.RootElement.GetProperty("mcp").GetProperty("wayfarer");
            Assert.True(entry.GetProperty("enabled").GetBoolean());
            Assert.Equal(AgentSetup.OpenCodeTimeout, entry.GetProperty("timeout").GetInt32());
            Assert.False(read.RootElement.GetProperty("mcp").TryGetProperty("servers", out _));
        }

        // A file that tells neither, with no opencode command to ask, says so rather than guess.
        File.WriteAllText(config, "{}\n");
        AgentOffer neither = Offer("opencode", project);
        Assert.Null(neither.Everywhere.Plan);
        Assert.Contains("can't tell which version of OpenCode", neither.Everywhere.Refused, StringComparison.Ordinal);
    }

    [Fact]
    public void AntigravityAndT3CodeTakeTheirOwnEntries()
    {
        string antigravity = InHome(".gemini", "config", "mcp_config.json");
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity"));
        AgentPlan gravity = Assert.IsType<AgentPlan>(Offer("antigravity", project).Everywhere.Plan);
        Assert.Null(gravity.Before);
        Assert.StartsWith("--- /dev/null", gravity.Diff, StringComparison.Ordinal);
        Apply(gravity);
        Assert.Contains($"\"timeoutSeconds\": {AgentSetup.AntigravityTimeout}", File.ReadAllText(antigravity), StringComparison.Ordinal);

        string t3 = InHome(".t3", "userdata", "settings.json");
        File.WriteAllText(t3, "{ \"theme\": \"light\" }\n");
        Apply(Assert.IsType<AgentPlan>(Offer("t3-code", project).Everywhere.Plan));
        using JsonDocument read = JsonDocument.Parse(File.ReadAllText(t3));
        Assert.Equal("light", read.RootElement.GetProperty("theme").GetString());
        Assert.Equal(Exe, read.RootElement.GetProperty("mcpServers").GetProperty("wayfarer").GetProperty("command").GetString());
    }

    [Fact]
    public void AProjectsFilesAreMadeForThisProjectAloneGrokBuildNamingTheWorkspaceFolder()
    {
        Directory.CreateDirectory(Path.Combine(home, ".claude"));
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        AgentOffer claude = Offer("claude-code", project);
        // No claude command on the stand-in's PATH and Claude Code's own file is its command's to change: for every folder
        // it is refused, for the project its .mcp.json is made.
        Assert.Null(claude.Everywhere.Plan);
        Assert.Equal("Only Claude Code's own command changes its settings, and claude isn't on the PATH", claude.Everywhere.Refused);
        AgentPlan mcpJson = Assert.IsType<AgentPlan>(claude.Project.Plan);
        Assert.True(mcpJson.InProject);
        Assert.Equal(".mcp.json", mcpJson.FileShown);
        Apply(mcpJson);
        Assert.Equal(new AgentSetup(Exe, project, ShellKind.Posix).McpJson + "\n", File.ReadAllText(Path.Combine(project, ".mcp.json")));
        Assert.True(Offer("claude-code", project).State.Project is not null);

        AgentPlan grok = Assert.IsType<AgentPlan>(Offer("grok-build", project).Project.Plan);
        Apply(grok);
        string cursor = File.ReadAllText(Path.Combine(project, ".cursor", "mcp.json"));
        Assert.Contains(AgentSetup.WorkspaceFolder, cursor, StringComparison.Ordinal);
        Apply(Assert.IsType<AgentPlan>(Offer("grok-build", project).LeaveProject.Plan));
        Assert.DoesNotContain("wayfarer", File.ReadAllText(Path.Combine(project, ".cursor", "mcp.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAgentWithItsOwnCommandIsConnectedByItWhichIsShownWhole()
    {
        Directory.CreateDirectory(Path.Combine(home, AgentMachine.StandInCommands));
        string claude = Path.Combine(home, AgentMachine.StandInCommands, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        string said = Path.Combine(home, "said.txt");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(claude, $"@echo off\r\necho %* > \"{said}\"\r\n");
        }
        else
        {
            File.WriteAllText(claude, $"#!/bin/sh\necho \"$@\" > '{said}'\n");
            File.SetUnixFileMode(claude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        AgentOffer found = Offer("claude-code", project);
        Assert.True(found.State.Installed);
        AgentPlan plan = Assert.IsType<AgentPlan>(found.Everywhere.Plan);
        Assert.Equal([claude, "mcp", "add", "--scope", "user", "wayfarer", "--", Exe, "--mcp-attach"], Assert.Single(plan.Commands));
        Assert.Equal(string.Join(' ', Assert.Single(plan.Commands).Select(ChildProcesses.Quote)), AgentConnector.Shown(plan));
        Assert.Null(await new AgentConnector(() => project, () => null, () => Machine).ApplyAsync(plan));
        Assert.Contains("mcp add --scope user wayfarer", File.ReadAllText(said), StringComparison.Ordinal);
    }

    [Fact]
    public void AnArrayOfTablesAfterWayfarersTableIsNoPartOfIt()
    {
        string config = InHome(".codex", "config.toml");
        string profiles = "\n[[profiles]]\nname = \"a\"\n\n[[mcp_servers.other.env]]\nkey = \"b\"\n";
        File.WriteAllText(config, $"[mcp_servers.wayfarer]\ncommand = \"{Exe}\"\nargs = [\"--mcp-attach\"]\n{profiles}");
        AgentPlan leave = Assert.IsType<AgentPlan>(Offer("codex", project).LeaveEverywhere.Plan);
        Apply(leave);
        Assert.Equal(profiles.TrimStart('\n'), File.ReadAllText(config));
        Assert.Null(TomlTables.Find(File.ReadAllText(config), "profiles"));
    }

    [Fact]
    public void AnAncestorWrittenInlineIsRefusedRatherThanATableAppendedTomlRejects()
    {
        string config = InHome(".codex", "config.toml");
        string inline = "mcp_servers = { other = { command = \"o\" } }\n";
        File.WriteAllText(config, inline);
        AgentOffer codex = Offer("codex", project);
        Assert.Null(codex.Everywhere.Plan);
        Assert.Contains("inline table or by dotted keys", codex.Everywhere.Refused, StringComparison.Ordinal);
        Assert.Equal(inline, File.ReadAllText(config));
        // A header of the ancestor's own holds tables fine.
        File.WriteAllText(config, "[mcp_servers]\n\n[mcp_servers.other]\ncommand = \"o\"\n");
        Assert.NotNull(Offer("codex", project).Everywhere.Plan);
    }

    [Fact]
    public async Task AFileChangedSinceItsDiffWasShownIsNotWrittenUnasked()
    {
        string config = InHome(".codex", "config.toml");
        File.WriteAllText(config, "# first\n");
        AgentPlan plan = Assert.IsType<AgentPlan>(Offer("codex", project).Everywhere.Plan);
        File.WriteAllText(config, "# changed by another program\n");
        string? said = await new AgentConnector(() => project, () => null, () => Machine).ApplyAsync(plan);
        Assert.Equal($"{plan.FileShown} changed since its change was shown: look at it again", said);
        Assert.Equal("# changed by another program\n", File.ReadAllText(config));
        // A file made meanwhile where none was is as changed.
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity"));
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "config"));
        AgentPlan made = Assert.IsType<AgentPlan>(Offer("antigravity", project).Everywhere.Plan);
        string antigravity = InHome(".gemini", "config", "mcp_config.json");
        File.WriteAllText(antigravity, "{}\n");
        Assert.NotNull(await new AgentConnector(() => project, () => null, () => Machine).ApplyAsync(made));
        Assert.Equal("{}\n", File.ReadAllText(antigravity));
    }

    [Fact]
    public void AProjectsFileALinkLeadsOutsideTheProjectIsRefused()
    {
        string outside = Directory.CreateTempSubdirectory("wayfarer-agents-outside-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".cursor"));
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(project, ".cursor"), outside);
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"This system makes no symbolic link here: {refused.Message}");
            }
            AgentOffer grok = Offer("grok-build", project);
            Assert.Null(grok.Project.Plan);
            Assert.Contains("leads outside the project", grok.Project.Refused, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(outside));
        }
        finally
        {
            Directory.Delete(Path.Combine(project, ".cursor"));
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void TakingOutTheLastMemberKeepsTheCommentOfTheOneBefore()
    {
        string config = InHome(".copilot", "mcp-config.json");
        File.WriteAllText(config, "{\n  \"mcpServers\": {\n    \"other\": { \"command\": \"o\" }, // keep me\n    \"wayfarer\": { \"command\": \"x\" }\n  }\n}\n");
        AgentPlan leave = Assert.IsType<AgentPlan>(Offer("copilot", project).LeaveEverywhere.Plan);
        Assert.Equal("{\n  \"mcpServers\": {\n    \"other\": { \"command\": \"o\" } // keep me\n  }\n}\n", leave.Text);
        Assert.Equal(("{ \"a\": 1 }", (string?)null), JsonText.SetMember("{ \"a\": 1, \"b\": 2 }", ["b"], null));
    }

    [Fact]
    public void NoSetupOrEntrySaysPassenger()
    {
        AgentSetup setup = Setup(project);
        foreach (string text in new[] { setup.ClaudeCode, setup.McpJson, setup.ClaudeDesktop, setup.Codex, setup.CodexToml, setup.Copilot, setup.CopilotCli,
            setup.Antigravity, setup.GrokBuild, setup.GrokBuildTerminal, setup.OpenCode, setup.OpenCode2, setup.Pi, setup.T3Code })
        {
            Assert.DoesNotContain("assenger", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("wayfarer", text, StringComparison.Ordinal);
        }
        foreach (AgentSurface surface in AgentSurface.All)
        {
            Assert.DoesNotContain("assenger", surface.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [AvaloniaFact]
    public async Task TheAgentsFoundAreOfferedOnceAndDontAskAgainIsForGood()
    {
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        string state = Directory.CreateTempSubdirectory("wayfarer-agent-offers-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentMachineOf = () => Machine;
        window.AgentOffersKept = new StateDocument<AgentOffersState>(Path.Combine(state, StateStore.AgentOffersFile));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, Cancel);
            await window.OfferAgentsForTestAsync();
            AgentsFoundDialog offered = Assert.IsType<AgentsFoundDialog>(window.AgentsOffered);
            Assert.Equal(["codex"], offered.Offered);
            Assert.Equal(AgentsFoundDialog.Asked, offered.Title);
            Assert.DoesNotContain("assenger", string.Join(' ', offered.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)), StringComparison.OrdinalIgnoreCase);
            // What Connect changes opens to the exact diff of the file it writes.
            Assert.False(offered.Changes.IsVisible);
            offered.Opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(offered.Changes.IsVisible);
            Assert.Contains(offered.Changes.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => t.Text == "+[mcp_servers.wayfarer]");
            // No agent's input answers it.
            Assert.Equal(AgentConnector.PersonsAlone, window.KeptFromAgents(offered.Connect));

            offered.NotNow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await McpWindowTests.Pumped(() => window.AgentsOffered is null);
            Assert.Null(window.AgentsOffered);
            Assert.Equal(["codex"], window.AgentOffersKept!.Value.Offered);
            Assert.False(File.Exists(Path.Combine(home, ".codex", "config.toml")));

            // Offered once: the same agents are not offered again.
            await window.OfferAgentsForTestAsync();
            Assert.Null(window.AgentsOffered);

            // A new agent found brings the offer back; Connect writes the ticked agents' entries.
            Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity"));
            await window.OfferAgentsForTestAsync();
            AgentsFoundDialog again = Assert.IsType<AgentsFoundDialog>(window.AgentsOffered);
            Assert.Equal(["codex", "antigravity"], again.Offered);
            again.Boxes["antigravity"].IsChecked = false;
            again.Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await McpWindowTests.Pumped(() => window.AgentsOffered is null && window.AgentsConnected.IsCompleted);
            await window.AgentsConnected;
            Assert.Contains("[mcp_servers.wayfarer]", File.ReadAllText(Path.Combine(home, ".codex", "config.toml")), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(home, ".gemini", "config", "mcp_config.json")));
            Assert.Equal("Connected Codex: Wayfarer Wanderer's tools are there from an agent's next session", window.StatusText);

            // Don't Ask Again: never again, a new agent or not.
            Directory.CreateDirectory(Path.Combine(home, ".t3", "userdata"));
            await window.OfferAgentsForTestAsync();
            AgentsFoundDialog third = Assert.IsType<AgentsFoundDialog>(window.AgentsOffered);
            Assert.DoesNotContain("codex", third.Offered);
            third.Never.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await McpWindowTests.Pumped(() => window.AgentsOffered is null);
            Assert.True(window.AgentOffersKept!.Value.Never);
            Directory.CreateDirectory(Path.Combine(home, ".pi", "agent"));
            await window.OfferAgentsForTestAsync();
            Assert.Null(window.AgentsOffered);
        }
        finally
        {
            window.AgentsOffered?.Close();
            window.Close();
            try { Directory.Delete(state, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task TheOffersConnectOfAnAgentWhoseVersionIsAskedShowsWhatItWritesFirst()
    {
        string bin = Path.Combine(home, AgentMachine.StandInCommands);
        Directory.CreateDirectory(bin);
        string opencode = Path.Combine(bin, OperatingSystem.IsWindows() ? "opencode.cmd" : "opencode");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(opencode, "@echo off\r\necho opencode 1.4.2\r\n");
        }
        else
        {
            File.WriteAllText(opencode, "#!/bin/sh\necho opencode 1.4.2\n");
            File.SetUnixFileMode(opencode, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        string config = InHome(".config", "opencode", "opencode.json");
        File.WriteAllText(config, "{}\n");
        string state = Directory.CreateTempSubdirectory("wayfarer-agent-offers-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentMachineOf = () => Machine;
        window.AgentOffersKept = new StateDocument<AgentOffersState>(Path.Combine(state, StateStore.AgentOffersFile));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, Cancel);
            await window.OfferAgentsForTestAsync();
            AgentsFoundDialog offered = Assert.IsType<AgentsFoundDialog>(window.AgentsOffered);
            Assert.Equal(["opencode"], offered.Offered);
            offered.Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ConfirmDialog asked = await Asked(window);
            Assert.Equal("Connect OpenCode?", asked.Title);
            Assert.Contains(asked.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => t.Text is { } line && line.Contains("\"enabled\": true", StringComparison.Ordinal));
            Assert.Equal("{}\n", File.ReadAllText(config));
            McpWindowTests.Answer(asked, "Connect");
            await McpWindowTests.Pumped(() => window.AgentsConnected.IsCompleted);
            await window.AgentsConnected;
            Assert.Contains("\"enabled\": true", File.ReadAllText(config), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            try { Directory.Delete(state, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task NoOfferIsShownToAWindowThatStoppedOfferingWhileTheAgentsWereRead()
    {
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        string state = Directory.CreateTempSubdirectory("wayfarer-agent-offers-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentMachineOf = () =>
        {
            // The agents read off the window's thread; meanwhile the window comes to be one nobody sees.
            Dispatcher.UIThread.Invoke(() => window.AgentsUnattended = true);
            return Machine;
        };
        window.AgentOffersKept = new StateDocument<AgentOffersState>(Path.Combine(state, StateStore.AgentOffersFile));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, Cancel);
            Task looking = window.OfferAgentsForTestAsync();
            await McpWindowTests.Pumped(() => looking.IsCompleted);
            await looking;
            Assert.Null(window.AgentsOffered);
            Assert.Empty(window.AgentOffersKept!.Value.Offered);
        }
        finally
        {
            window.Close();
            try { Directory.Delete(state, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task SettingsAgentsListsTheAgentsFoundAndConnectShowsTheDiffFirst()
    {
        string config = InHome(".codex", "config.toml");
        File.WriteAllText(config, "# kept\n");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentMachineOf = () => Machine;
        window.Show();
        SettingsDialog? settings = null;
        try
        {
            await window.OpenWorkspaceAsync(project, Cancel);
            settings = window.ShowSettings(SettingsDialog.AgentsPage);
            Assert.Equal(SettingsDialog.AgentsPage, settings.Page);
            await McpWindowTests.Pumped(() => settings.AgentsListed > 0);
            SettingsDialog.AgentRow codex = settings.AgentRows["codex"];
            Assert.Equal("Installed, not connected", codex.State.Text);
            Assert.NotNull(codex.Connect);
            Assert.NotNull(codex.ConnectForProject);
            Assert.Null(codex.Disconnect);
            Assert.DoesNotContain("claude-desktop", settings.AgentRows.Keys);
            Assert.Contains(settings.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text is { } said && said.StartsWith("Not found on this computer: Claude Code, Claude Desktop", StringComparison.Ordinal));

            // Connect asks first, the question showing the exact diff; Cancel changes nothing.
            codex.Connect!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ConfirmDialog asked = await Asked(settings);
            Assert.Equal("Connect Codex?", asked.Title);
            Assert.Contains(asked.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => t.Text == "+[mcp_servers.wayfarer]");
            Assert.Contains(asked.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => t.Text == " # kept");
            McpWindowTests.Answer(asked, "Cancel");
            int listed = settings.AgentsListed;
            await McpWindowTests.Pumped(() => settings.AgentsListed > listed);
            Assert.Equal("# kept\n", File.ReadAllText(config));

            // Connect agreed to writes it; the row then offers Disconnect, which takes it out again.
            settings.AgentRows["codex"].Connect!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            McpWindowTests.Answer(await Asked(settings), "Connect");
            listed = settings.AgentsListed;
            await McpWindowTests.Pumped(() => settings.AgentsListed > listed);
            Assert.Contains("[mcp_servers.wayfarer]", File.ReadAllText(config), StringComparison.Ordinal);
            Assert.Equal("Connected for every folder", settings.AgentRows["codex"].State.Text);
            Button disconnect = Assert.IsType<Button>(settings.AgentRows["codex"].Disconnect);
            disconnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ConfirmDialog leaving = await Asked(settings);
            Assert.Equal("Disconnect Codex?", leaving.Title);
            Assert.Contains(leaving.GetLogicalDescendants().OfType<SelectableTextBlock>(), t => t.Text == "-[mcp_servers.wayfarer]");
            McpWindowTests.Answer(leaving, "Disconnect");
            listed = settings.AgentsListed;
            await McpWindowTests.Pumped(() => settings.AgentsListed > listed);
            Assert.Equal("# kept\n", File.ReadAllText(config));
            Assert.Null(settings.AgentsSaid);
        }
        finally
        {
            settings?.Close();
            window.Close();
        }
    }

    /// <summary>The question a Settings row's button opens over the dialog.</summary>
    private static async Task<ConfirmDialog> Asked(Window owner)
    {
        ConfirmDialog? asked = null;
        await McpWindowTests.Pumped(() => (asked = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(d => d.IsVisible)) is not null);
        return asked ?? throw new InvalidOperationException("No question was asked");
    }
}
