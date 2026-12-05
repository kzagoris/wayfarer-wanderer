using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 2 consent, settings and status-bar controls: Enable MCP server, Always for this folder (and taking it
/// back in Settings), AgentAdmissionDialog and AgentToolDialog (Once / Session / Deny, Enter never allowing, Escape
/// denying, own-windows input asked apart), request_full_access, Settings › MCP Server setups and copy buttons,
/// settings_set refusals, and the status-bar mark that lists connected agents and shuts them out.</summary>
public class McpConsentTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task EnableMcpServerLetsAgentsInUnaskedAndTurningItOffShutsThemOut()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            window.SettingsKept.Update(s => s with { McpServer = true });
            Assert.True(window.LetsAgentsIn);

            await using (McpClient agent = await ConnectNamedAsync(window, "auto-agent"))
            {
                CallToolResult answered = await McpWindowTests.Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel));
                Assert.NotEqual(true, answered.IsError);
                Assert.Empty(window.AgentQuestions);
                Assert.Equal(1, window.Agents);
                Assert.Equal("Agent connected", window.AgentStatus);

                // Turning Enable MCP server off shuts connected agents out.
                window.SettingsKept.Update(s => s with { McpServer = false });
                await McpWindowTests.Pumped(() => window.Agents == 0);
                Assert.Equal(0, window.Agents);
                Assert.Null(window.AgentStatus);
            }

            // A new connection now asks the person again.
            await using McpClient next = await ConnectNamedAsync(window, "asked-agent");
            Task<CallToolResult> call = next.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog asked = await McpWindowTests.AdmissionAsync(window);
            McpWindowTests.Answer(asked, AgentAdmissionDialog.DontAllow);
            CallToolResult refused = await McpWindowTests.Until(call);
            Assert.True(refused.IsError);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AlwaysForThisFolderIsKeptAndRemovingItInSettingsShutsAgentsOut()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            await using McpClient first = await ConnectNamedAsync(window, "first-agent");
            Task<CallToolResult> firstCall = first.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog asked = await McpWindowTests.AdmissionAsync(window);
            SaveFrame(asked, "mcp-admission-dialog.png");
            CheckBox always = asked.GetLogicalDescendants().OfType<CheckBox>().Single(c => c.Content as string == AgentAdmissionDialog.AlwaysHere);
            always.IsChecked = true;
            McpWindowTests.Answer(asked, AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(firstCall)).IsError);
            Assert.True(window.AlwaysLetsAgentsIn);
            Assert.Contains(folder, window.SettingsKept.Value.AgentFolders);

            // A second agent joins the folder unasked.
            await using McpClient second = await ConnectNamedAsync(window, "second-agent");
            Assert.NotEqual(true, (await McpWindowTests.Until(second.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel))).IsError);
            Assert.Empty(window.AgentQuestions);
            Assert.Equal("2 agents connected", window.AgentStatus);

            // Taking the folder back in Settings › MCP Server shuts agents out.
            SettingsDialog settings = window.ShowSettings(SettingsDialog.McpServerPage);
            try
            {
                Assert.Equal(SettingsDialog.McpServerPage, settings.Page);
                Assert.Equal([folder], settings.AgentFolders.Names);
                SaveFrame(settings, "mcp-settings.png");
                ListTable.Row row = settings.AgentFolders.Of(folder) ?? throw new InvalidOperationException("Folder row missing");
                row.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(settings.AgentFolders.Names);
                Assert.Equal(SettingsDialog.NoAgentFolders, settings.AgentFolders.Said);
                settings.Ok();
            }
            finally
            {
                if (settings.IsVisible)
                {
                    settings.Close();
                }
            }

            Assert.False(window.AlwaysLetsAgentsIn);
            await McpWindowTests.Pumped(() => window.Agents == 0);
            Assert.Equal(0, window.Agents);

            // Next connection asks again.
            await using McpClient third = await ConnectNamedAsync(window, "third-agent");
            Task<CallToolResult> after = third.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog again = await McpWindowTests.AdmissionAsync(window);
            McpWindowTests.Answer(again, AgentAdmissionDialog.DontAllow);
            Assert.True((await McpWindowTests.Until(after)).IsError);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AgentAdmissionDialogNeverAcceptsEnterAndEscapeDenies()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            await using McpClient agent = await ConnectNamedAsync(window, "keys-agent");
            Task<CallToolResult> call = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog asked = await McpWindowTests.AdmissionAsync(window);
            SaveFrame(asked, "mcp-admission-dialog.png");

            Button[] buttons = [.. asked.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is string)];
            Assert.DoesNotContain(buttons, b => b.IsDefault);
            Assert.Equal(AgentAdmissionDialog.Allow, buttons.Single(b => b.Classes.Contains(StyleClasses.Primary)).Content);
            Assert.True(buttons.Single(b => b.Content as string == AgentAdmissionDialog.DontAllow).IsCancel);

            // Enter must not accept a dialog that appeared on its own.
            asked.Activate();
            asked.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Task.Delay(50, Cancel);
            Assert.True(asked.IsVisible);
            Assert.False(call.IsCompleted);

            // Escape denies.
            asked.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            CallToolResult refused = await McpWindowTests.Until(call);
            Assert.True(refused.IsError);
            Assert.Contains("did not let keys-agent work there", McpWindowTests.Text(refused), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SaveStopAndDebuggerMovesAskEvenAfterAdmission()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        window.SettingsKept.Update(s => s with { McpServer = true });
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            foreach (string tool in new[]
                     {
                         McpTools.SaveAll,
                         McpTools.Stop,
                         McpTools.DebugStep,
                         McpTools.DebugContinue,
                         McpTools.DebugPause,
                     })
            {
                Task<CallToolResult> called = agent.CallToolAsync(tool, cancellationToken: Cancel).AsTask();
                AgentToolDialog asked = await ToolDialogAsync(window);
                Assert.Contains(tool, asked.Title ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                McpWindowTests.Answer(asked, AgentToolDialog.Deny);
                CallToolResult refused = await McpWindowTests.Until(called);
                Assert.True(refused.IsError);
                Assert.Contains($"did not allow {tool}", McpWindowTests.Text(refused), StringComparison.Ordinal);
            }
        }
        finally
        {
            window.SettingsKept.Update(s => s with { McpServer = false });
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AgentToolDialogSupportsOnceSessionDenyOwnWindowsAndResetsOnFolderChange()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            using CancellationTokenSource gone = new();
            AgentConnection connection = new(gone.Token, attached: true);
            connection.Named(new Implementation { Name = "tool-agent", Version = "1.0" });

            Tool editTool = new() { Name = McpTools.Edit, Title = "Edit a file" };
            Tool clickTool = new() { Name = McpTools.AppClick, Title = "Click in an app" };
            Dictionary<string, JsonElement> editArgs = new() { ["path"] = JsonSerializer.SerializeToElement("Main.java") };

            // 1. Allow Once permits this call alone; Enter must not answer it.
            Task<string?> first = connection.AllowAsync(window, editTool, editArgs, null, Cancel);
            AgentToolDialog dialog = await ToolDialogAsync(window);
            Assert.Equal("Allow edit?", dialog.Title);
            SaveFrame(dialog, "mcp-tool-dialog.png");
            Button[] buttons = [.. dialog.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is string)];
            Assert.DoesNotContain(buttons, b => b.IsDefault);
            Assert.Equal(AgentToolDialog.AllowOnce, buttons.Single(b => b.Classes.Contains(StyleClasses.Primary)).Content);
            dialog.Activate();
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Task.Delay(50, Cancel);
            Assert.True(dialog.IsVisible);
            McpWindowTests.Answer(dialog, AgentToolDialog.AllowOnce);
            Assert.Null(await McpWindowTests.Until(first));

            // 2. Next call asks again; Allow for This Session covers subsequent calls of edit.
            Task<string?> second = connection.AllowAsync(window, editTool, editArgs, null, Cancel);
            AgentToolDialog again = await ToolDialogAsync(window);
            McpWindowTests.Answer(again, AgentToolDialog.AllowForSession);
            Assert.Null(await McpWindowTests.Until(second));

            // Third call goes on unasked.
            Assert.Null(await McpWindowTests.Until(connection.AllowAsync(window, editTool, editArgs, null, Cancel)));
            Assert.Empty(window.AgentQuestions);

            // 3. app_click with app: "ide" asks separately as Wayfarer's own windows; Escape denies.
            Dictionary<string, JsonElement> ownArgs = new() { ["app"] = JsonSerializer.SerializeToElement("ide"), ["control"] = JsonSerializer.SerializeToElement("#Run") };
            Task<string?> clickOwn = connection.AllowAsync(window, clickTool, ownArgs, null, Cancel);
            AgentToolDialog ownDialog = await ToolDialogAsync(window);
            Assert.Equal($"Allow {McpTools.AppClick} in {Product.Name}'s windows?", ownDialog.Title);
            ownDialog.Activate();
            ownDialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            string? denied = await McpWindowTests.Until(clickOwn);
            Assert.NotNull(denied);
            Assert.Contains($"did not allow {McpTools.AppClick} in {Product.Name}'s own windows (app ide)", denied, StringComparison.Ordinal);

            // 4. Moving to another folder resets session allowances so edit asks again.
            connection.Moved();
            Task<string?> afterMove = connection.AllowAsync(window, editTool, editArgs, null, Cancel);
            AgentToolDialog movedDialog = await ToolDialogAsync(window);
            McpWindowTests.Answer(movedDialog, AgentToolDialog.Deny);
            string? afterDenied = await McpWindowTests.Until(afterMove);
            Assert.NotNull(afterDenied);
            Assert.Contains("did not allow edit", afterDenied, StringComparison.Ordinal);

            // 5. Timeout closes the dialog and refuses as unanswered.
            window.AgentAnswerLimit = TimeSpan.FromMilliseconds(250);
            string? timedOut = await McpWindowTests.Until(connection.AllowAsync(window, editTool, editArgs, null, Cancel));
            Assert.NotNull(timedOut);
            Assert.Contains("Nobody at", timedOut, StringComparison.Ordinal);
            await McpWindowTests.Pumped(() => window.AgentQuestions.Count == 0);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task RequestFullAccessReportsNoAskingToolsWhenEmptyAndAllowsEveryToolWhenPresent()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            // Phase 3 registers asking tools, so request_full_access over the socket opens Allow every tool? and lets a
            // real mutating call (edit) go on unasked once allowed.
            window.SettingsKept.Update(s => s with { McpServer = true });
            await using (McpClient agent = await ConnectNamedAsync(window, "full-agent"))
            {
                Task<CallToolResult> askingFull = agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel).AsTask();
                AgentToolDialog fullDialog = await ToolDialogAsync(window);
                Assert.Equal(AgentToolDialog.AllowEveryTool, fullDialog.Title);
                McpWindowTests.Answer(fullDialog, AgentToolDialog.AllowForSession);
                CallToolResult granted = await McpWindowTests.Until(askingFull);
                Assert.NotEqual(true, granted.IsError);
                Assert.Contains("allowed every tool", McpWindowTests.Text(granted), StringComparison.Ordinal);

                // With full access granted, edit proceeds without another prompt.
                CallToolResult edited = await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
                {
                    ["path"] = "Main.java",
                    ["oldText"] = "class Main {}",
                    ["newText"] = "class Main { int x; }",
                });
                Assert.NotEqual(true, edited.IsError);
                Assert.Empty(window.AgentQuestions);
            }

            // When no asking tools are passed, AllowEveryToolAsync reports that directly without opening a dialog.
            using (CancellationTokenSource emptyGone = new())
            {
                AgentConnection emptyConn = new(emptyGone.Token, attached: true);
                emptyConn.Named(new Implementation { Name = "empty-agent", Version = "1.0" });
                (string noneSaid, bool noneRefused) = await McpWindowTests.Until(emptyConn.AllowEveryToolAsync(window, [], null, Cancel));
                Assert.False(noneRefused);
                Assert.Contains("No tool in this build", noneSaid, StringComparison.Ordinal);
                Assert.Empty(window.AgentQuestions);
            }

            // When mutating tools are registered, request_full_access shows the tool list dialog, remembers Allow/Deny until
            // folder change, and cancels pending per-tool questions on Allow.
            string[] askingTools = [McpTools.Build, McpTools.Edit];
            using (CancellationTokenSource gone = new())
            {
                AgentConnection connection = new(gone.Token, attached: true);
                connection.Named(new Implementation { Name = "full-agent", Version = "1.0" });

                Task<(string Said, bool Refused)> requesting = connection.AllowEveryToolAsync(window, askingTools, null, Cancel);
                AgentToolDialog dialog = await ToolDialogAsync(window);
                Assert.Equal(AgentToolDialog.AllowEveryTool, dialog.Title);
                SaveFrame(dialog, "mcp-full-access-dialog.png");
                Button[] buttons = [.. dialog.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is string)];
                Assert.DoesNotContain(buttons, b => b.IsDefault);
                Assert.Equal(AgentToolDialog.AllowForSession, buttons.Single(b => b.Classes.Contains(StyleClasses.Primary)).Content);
                McpWindowTests.Answer(dialog, AgentToolDialog.AllowForSession);
                (string allowedSaid, bool allowedRefused) = await McpWindowTests.Until(requesting);
                Assert.False(allowedRefused);
                Assert.Contains("allowed every tool", allowedSaid, StringComparison.Ordinal);

                // Calling again answers allowed already without asking.
                (string repeatSaid, bool repeatRefused) = await McpWindowTests.Until(connection.AllowEveryToolAsync(window, askingTools, null, Cancel));
                Assert.False(repeatRefused);
                Assert.Contains("allowed already", repeatSaid, StringComparison.Ordinal);
                Assert.Empty(window.AgentQuestions);

                // Moving to another folder resets full access; denying holds for that folder.
                connection.Moved();
                await window.OpenWorkspaceAsync(other, Cancel);
                Task<(string Said, bool Refused)> requestingOther = connection.AllowEveryToolAsync(window, askingTools, null, Cancel);
                AgentToolDialog otherDialog = await ToolDialogAsync(window);
                McpWindowTests.Answer(otherDialog, AgentToolDialog.Deny);
                (string deniedSaid, bool deniedRefused) = await McpWindowTests.Until(requestingOther);
                Assert.True(deniedRefused);
                Assert.Contains("denied every tool at once", deniedSaid, StringComparison.Ordinal);

                // A later request in the same folder is refused unasked.
                (string refusedSaid, bool refusedAgain) = await McpWindowTests.Until(connection.AllowEveryToolAsync(window, askingTools, null, Cancel));
                Assert.True(refusedAgain);
                Assert.Contains("not asked again", refusedSaid, StringComparison.Ordinal);
                Assert.Empty(window.AgentQuestions);
            }

            // Also verify allowing every tool cancels a pending per-tool question and lets it proceed.
            using CancellationTokenSource pendingGone = new();
            AgentConnection pendingConnection = new(pendingGone.Token, attached: true);
            pendingConnection.Named(new Implementation { Name = "pending-agent", Version = "1.0" });
            Tool editTool = new() { Name = McpTools.Edit, Title = "Edit a file" };
            Task<string?> waitingEdit = pendingConnection.AllowAsync(window, editTool, null, null, Cancel);
            AgentToolDialog editDialog = await ToolDialogAsync(window);
            Task<(string Said, bool Refused)> full = pendingConnection.AllowEveryToolAsync(window, askingTools, null, Cancel);
            await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any(d => d.Title == AgentToolDialog.AllowEveryTool));
            AgentToolDialog everyDialog = window.AgentQuestions.OfType<AgentToolDialog>().Single(d => d.Title == AgentToolDialog.AllowEveryTool);
            McpWindowTests.Answer(everyDialog, AgentToolDialog.AllowForSession);
            Assert.False((await McpWindowTests.Until(full)).Refused);
            Assert.Null(await McpWindowTests.Until(waitingEdit));
            Assert.False(editDialog.IsVisible);
            // Subsequent mutating tool calls go on unasked.
            Assert.Null(await McpWindowTests.Until(pendingConnection.AllowAsync(window, new Tool { Name = McpTools.Build, Title = "Build" }, null, null, Cancel)));

            // Unattended window answers without asking.
            window.AgentsUnattended = true;
            using CancellationTokenSource unattendedGone = new();
            AgentConnection unattendedConnection = new(unattendedGone.Token, attached: true);
            (string unattendedSaid, bool unattendedRefused) = await McpWindowTests.Until(unattendedConnection.AllowEveryToolAsync(window, askingTools, null, Cancel));
            Assert.False(unattendedRefused);
            Assert.Contains("Nobody is at", unattendedSaid, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task StatusBarMarkShowsQuestionsAndConnectedAgentsAndShutsThemOut()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            Assert.False(window.AgentButton.IsVisible);
            Assert.Null(window.AgentStatus);

            await using McpClient first = await ConnectNamedAsync(window, "claude-code");
            Task<CallToolResult> call = first.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog asked = await McpWindowTests.AdmissionAsync(window);
            SaveFrame(asked, "mcp-admission-dialog.png");

            // While asking: status bar mark is visible with the asking accent pill.
            Assert.True(window.AgentButton.IsVisible);
            Assert.Contains(StyleClasses.Asking, window.AgentButton.Classes);
            Assert.Equal("claude-code waits for you: let it in?", window.AgentStatus);

            // Clicking the mark while asking brings the dialog forward (does not open a flyout).
            window.AgentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(asked.IsVisible);

            McpWindowTests.Answer(asked, AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(call)).IsError);
            Assert.DoesNotContain(StyleClasses.Asking, window.AgentButton.Classes);
            Assert.Equal("Agent connected", window.AgentStatus);

            // Connect a second agent and allow it.
            await using McpClient second = await ConnectNamedAsync(window, "codex");
            Task<CallToolResult> secondCall = second.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(secondCall)).IsError);
            Assert.Equal("2 agents connected", window.AgentStatus);

            // Agent menu lists both agents, Shut out all agents, and MCP Server Settings.
            IReadOnlyList<Control> items = window.AgentMenuItems();
            MenuItem[] menuItems = [.. items.OfType<MenuItem>()];
            Assert.Contains(menuItems, m => m.Header as string == "claude-code — Shut out");
            Assert.Contains(menuItems, m => m.Header as string == "codex — Shut out");
            Assert.Contains(menuItems, m => m.Header as string == "Shut out all agents");
            Assert.Contains(menuItems, m => m.Header as string == "MCP Server Settings…");

            // Shut out claude-code alone: codex stays connected.
            menuItems.Single(m => m.Header as string == "claude-code — Shut out").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await McpWindowTests.Pumped(() => window.Agents == 1);
            Assert.Equal("Agent connected", window.AgentStatus);
            Assert.Single(window.ConnectedAgents, c => c.Agent == "codex");

            // Shut out the remaining agent via the menu.
            MenuItem remaining = window.AgentMenuItems().OfType<MenuItem>().Single(m => m.Header as string == "codex — Shut out");
            remaining.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await McpWindowTests.Pumped(() => window.Agents == 0);
            Assert.False(window.AgentButton.IsVisible);
            Assert.Null(window.AgentStatus);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SettingsMcpServerPageShowsSetupsCopiesAndPersistsToggle()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            SettingsDialog settings = window.ShowSettings(SettingsDialog.McpServerPage);
            try
            {
                Assert.Contains(SettingsDialog.McpServerPage, settings.Pages);
                Assert.Equal(SettingsDialog.McpServerPage, settings.Page);
                Assert.Equal(SettingsDialog.NoAgentFolders, settings.AgentFolders.Said);

                string[] headings = [.. settings.AgentSetups.Select(s => s.Heading)];
                Assert.Equal(["Claude Code", "A local .mcp.json", "Codex", "Codex's config.toml", "Claude Desktop", "OpenCode", "OpenCode 2"], headings);
                Assert.All(settings.AgentSetups, s =>
                {
                    Assert.Contains(McpNames.Server, s.Text, StringComparison.Ordinal);
                    Assert.Contains("--mcp-attach", s.Text, StringComparison.Ordinal);
                });
                Dictionary<string, string> setups = settings.AgentSetups.ToDictionary(s => s.Heading, s => s.Text, StringComparer.Ordinal);
                // Claude Desktop carries the open folder; Codex TOML carries tool_timeout_sec; Codex CLI note tells users to set it.
                Assert.Contains(folder, setups["Claude Desktop"], StringComparison.Ordinal);
                Assert.Contains($"tool_timeout_sec = {AgentSetup.CodexTimeout}", setups["Codex's config.toml"], StringComparison.Ordinal);
                Assert.Contains(settings.GetLogicalDescendants().OfType<TextBlock>(),
                    t => t.Text is { } words && words.Contains($"tool_timeout_sec = {AgentSetup.CodexTimeout}", StringComparison.Ordinal));

                // Search finds the MCP Server page by agent and protocol terms.
                settings.Query = "opencode";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal([SettingsDialog.McpServerPage], settings.Pages);
                settings.Query = string.Empty;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                settings.Page = SettingsDialog.McpServerPage;

                // Copy buttons copy the exact snippet to the clipboard and only the last clicked reads Copied.
                CopyButton claudeCopy = settings.CopyButtons["Claude Code"];
                CopyButton codexCopy = settings.CopyButtons["Codex"];
                claudeCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await McpWindowTests.Pumped(() => claudeCopy.Content as string == CopyButton.Copied);
                Assert.Equal(CopyButton.Copied, claudeCopy.Content);
                Assert.Equal(setups["Claude Code"], await settings.Clipboard!.TryGetTextAsync());
                codexCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await McpWindowTests.Pumped(() => codexCopy.Content as string == CopyButton.Copied);
                Assert.Equal("Copy", claudeCopy.Content);
                Assert.Equal(CopyButton.Copied, codexCopy.Content);
                Assert.Equal(setups["Codex"], await settings.Clipboard!.TryGetTextAsync());

                // Toggling Enable MCP server and clicking OK applies it.
                settings.Change(s => s with { McpServer = true });
                settings.Ok();
            }
            finally
            {
                if (settings.IsVisible)
                {
                    settings.Close();
                }
            }

            Assert.True(window.SettingsKept.Value.McpServer);
            Assert.True(window.LetsAgentsIn);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SettingsPersonsAloneHelperCoversMcpServerAgentFoldersAndProgramsAndAgentFoldersMergeAsSet()
    {
        Assert.Equal(Refusals.McpServerIsThePersons, AppSettings.PersonsAlone(nameof(AppSettings.McpServer), "mcpServer"));
        Assert.Equal(Refusals.AgentFoldersAreThePersons, AppSettings.PersonsAlone(nameof(AppSettings.AgentFolders), "agentFolders"));
        Assert.Equal(Refusals.SettingNamesProgram("terminalShell"), AppSettings.PersonsAlone(nameof(AppSettings.TerminalShell), "terminalShell"));
        Assert.Null(AppSettings.PersonsAlone(nameof(AppSettings.EditorFontSize), "editorFontSize"));

        // AgentFolders merges as a set: another window adding B while this one removes A keeps B.
        AppSettings initial = new() { AgentFolders = ["/a"] };
        AppSettings otherWindow = initial with { AgentFolders = ["/a", "/b"] };
        AppSettings removedA = initial with { AgentFolders = [] };
        AppSettings merged = StateFile.Merged(otherWindow, initial, removedA);
        Assert.Equal(["/b"], merged.AgentFolders);
    }

    [AvaloniaFact]
    public async Task QueuedDialogAnswerNeverAuthorizesReplacementFolder()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            using CancellationTokenSource gone = new();
            AgentConnection connection = new(gone.Token, attached: true);
            connection.Named(new Implementation { Name = "race-agent", Version = "1.0" });
            Tool editTool = new() { Name = McpTools.Edit, Title = "Edit a file" };

            // Start a per-tool consent prompt on folder A, answer Allow for This Session (which closes the dialog and
            // queues its continuation), then immediately move to folder B before that continuation runs.
            Task<string?> asking = connection.AllowAsync(window, editTool, null, null, Cancel);
            AgentToolDialog dialog = await ToolDialogAsync(window);
            McpWindowTests.Answer(dialog, AgentToolDialog.AllowForSession);
            Task moving = window.OpenWorkspaceAsync(other, Cancel);
            connection.Moved();
            await moving;

            string? result = await McpWindowTests.Until(asking);
            Assert.NotNull(result);
            Assert.Contains("left", result, StringComparison.OrdinalIgnoreCase);

            // edit must NOT have been added to allowed on folder B: calling again must ask.
            Task<string?> second = connection.AllowAsync(window, editTool, null, null, Cancel);
            AgentToolDialog secondDialog = await ToolDialogAsync(window);
            McpWindowTests.Answer(secondDialog, AgentToolDialog.Deny);
            Assert.NotNull(await McpWindowTests.Until(second));
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task InFlightCallAdmittedOnOldFolderNeverExecutesOnReplacementFolder()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            // Keep folder B always-allowed so moving to B keeps the connection alive.
            window.SettingsKept.Update(s => s with { AgentFolders = [other] });
            await using McpClient agent = await ConnectNamedAsync(window, "move-agent");
            Task<CallToolResult> call = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog asked = await McpWindowTests.AdmissionAsync(window);

            // Answer Allow (closing dialog, queuing continuation) and immediately switch folders before it resumes.
            McpWindowTests.Answer(asked, AgentAdmissionDialog.Allow);
            await window.OpenWorkspaceAsync(other, Cancel);

            CallToolResult answered = await McpWindowTests.Until(call);
            Assert.True(answered.IsError, $"Call admitted on old folder should have been refused after move, got: {McpWindowTests.Text(answered)}");
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task FocusedAcceptButtonNeverApprovesOnEnterButSpaceWorksAcrossConsentDialogs()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            // 1. AgentAdmissionDialog: focused Allow ignores Enter, accepts Space.
            AgentAdmissionDialog admission = new("keys-agent", folder);
            admission.Show(window);
            try
            {
                Button allow = admission.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == AgentAdmissionDialog.Allow);
                admission.Activate();
                Assert.True(allow.Focus());
                admission.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Task.Delay(50, Cancel);
                Assert.True(admission.IsVisible, "Enter approved focused Allow button on AgentAdmissionDialog");
                Assert.Null(admission.Answered);

                admission.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                admission.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                await McpWindowTests.Pumped(() => !admission.IsVisible);
                Assert.Equal(Admission.Allowed, admission.Answered);
            }
            finally
            {
                if (admission.IsVisible) admission.Close();
            }

            // 2. AgentToolDialog (per-tool): focused Allow Once and Allow for This Session ignore Enter; Space works.
            AgentToolDialog perTool = new("keys-agent", McpTools.Edit, "edit a file", false, null);
            perTool.Show(window);
            try
            {
                Button once = perTool.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == AgentToolDialog.AllowOnce);
                Button session = perTool.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == AgentToolDialog.AllowForSession);
                perTool.Activate();

                Assert.True(session.Focus());
                perTool.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Task.Delay(50, Cancel);
                Assert.True(perTool.IsVisible, "Enter approved focused Allow for This Session button on AgentToolDialog");
                Assert.Null(perTool.Answered);

                Assert.True(once.Focus());
                perTool.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Task.Delay(50, Cancel);
                Assert.True(perTool.IsVisible, "Enter approved focused Allow Once button on AgentToolDialog");
                Assert.Null(perTool.Answered);

                perTool.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                perTool.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                await McpWindowTests.Pumped(() => !perTool.IsVisible);
                Assert.Equal(Admission.AllowedOnce, perTool.Answered);
            }
            finally
            {
                if (perTool.IsVisible) perTool.Close();
            }

            // 3. AgentToolDialog (every-tool): focused Allow for This Session ignores Enter; Space works.
            AgentToolDialog everyTool = new("keys-agent", AgentToolDialog.ScrollableCode("edit, build"));
            everyTool.Show(window);
            try
            {
                Button session = everyTool.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == AgentToolDialog.AllowForSession);
                everyTool.Activate();
                Assert.True(session.Focus());
                everyTool.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Task.Delay(50, Cancel);
                Assert.True(everyTool.IsVisible, "Enter approved focused Allow for This Session button on full-access AgentToolDialog");
                Assert.Null(everyTool.Answered);

                everyTool.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                everyTool.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                await McpWindowTests.Pumped(() => !everyTool.IsVisible);
                Assert.Equal(Admission.Allowed, everyTool.Answered);
            }
            finally
            {
                if (everyTool.IsVisible) everyTool.Close();
            }
            // 4. ConfirmDialog with EnterAgrees = false (used by AllowAgentOpenAsync): focused Allow ignores Enter, accepts Space.
            ConfirmDialog openConfirm = new("Open other here?", "keys-agent wants to open other here.", EditorWindow.AllowAgent, EditorWindow.DontAllowAgent)
            {
                EnterAgrees = false,
            };
            openConfirm.Show(window);
            try
            {
                Button allow = openConfirm.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == EditorWindow.AllowAgent);
                openConfirm.Activate();
                Assert.True(allow.Focus());
                openConfirm.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Task.Delay(50, Cancel);
                Assert.True(openConfirm.IsVisible, "Enter approved focused Allow button on ConfirmDialog with EnterAgrees=false");
                Assert.Null(openConfirm.Answered);

                openConfirm.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                openConfirm.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                await McpWindowTests.Pumped(() => !openConfirm.IsVisible);
                Assert.True(openConfirm.Answered);
            }
            finally
            {
                if (openConfirm.IsVisible) openConfirm.Close();
            }
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task MissedSettingsNotificationStillRevokesAccessOnAgentCallAndWindowActivation()
    {
        string folder = McpWindowTests.Folder();
        string stateDir = McpWindowTests.Folder();
        string settingsPath = Path.Combine(stateDir, StateStore.SettingsFile);
        using SettingsStore windowSettings = SettingsStore.Kept(new StateDocument<AppSettings>(settingsPath));
        using SettingsStore secondWindowSettings = SettingsStore.Kept(new StateDocument<AppSettings>(settingsPath));
        EditorWindow window = new(null, windowSettings) { Width = 1200, Height = 800 };
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        try
        {
            // Turn Enable MCP server on and flush so both stores see it.
            windowSettings.Update(s => s with { McpServer = true });
            windowSettings.Flush();

            await using McpClient agent = await ConnectNamedAsync(window, "stale-agent");
            Assert.NotEqual(true, (await McpWindowTests.Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel))).IsError);
            Assert.Equal(1, window.Agents);

            // Simulate a missed FileSystemWatcher event while a second process turns Enable MCP server off.
            using (windowSettings.Watched!.Deaf())
            {
                secondWindowSettings.Update(s => s with { McpServer = false });
                secondWindowSettings.Flush();
                Assert.True(windowSettings.Value.McpServer, "Watcher should have missed the write while deaf");

                // An existing admitted agent calling a tool must NOT succeed after revocation.
                bool revoked = false;
                try
                {
                    CallToolResult result = await McpWindowTests.Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel));
                    revoked = result.IsError == true;
                }
                catch (Exception)
                {
                    revoked = true;
                }
                Assert.True(revoked, "Admitted agent succeeded even though McpServer was turned off on disk");
                Assert.False(window.LetsAgentsIn);
            }

            // Now test Always revocation caught on window activation when watcher misses the write.
            windowSettings.Update(s => s with { AgentFolders = [folder] });
            windowSettings.Flush();
            await using McpClient alwaysAgent = await ConnectNamedAsync(window, "always-agent");
            Assert.NotEqual(true, (await McpWindowTests.Until(alwaysAgent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel))).IsError);
            Assert.Equal(1, window.Agents);

            using (windowSettings.Watched!.Deaf())
            {
                secondWindowSettings.Update(s => s with { AgentFolders = [] });
                secondWindowSettings.Flush();
                Assert.True(window.AlwaysLetsAgentsIn);

                // Activating the window must re-check settings.json and shut out connected agents.
                window.Activate();
                await McpWindowTests.Pumped(() => !window.AlwaysLetsAgentsIn && window.Agents == 0);
                Assert.False(window.AlwaysLetsAgentsIn);
                Assert.Equal(0, window.Agents);
            }
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(stateDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task OpenWorkspaceCommitsAtomicallyWithGuardsAndStaysCoherentOnAgentCancel()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        string file = Path.Combine(folder, "Main.java");
        File.WriteAllText(file, "class Main {}\n");
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            window.OpenSource(file);
            using CancellationTokenSource alreadyCancelled = new();
            alreadyCancelled.Cancel();
            using CancellationTokenSource gone = new();
            AgentConnection opener = new(gone.Token, attached: true);

            // Cancelled before commit: old folder and open document stay intact.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => window.OpenWorkspaceAsync(other, alreadyCancelled.Token, opener));
            Assert.Equal(PathNames.Canonical(folder), window.Folder);
            Assert.NotNull(window.OpenText(file));

            // Starting an open commits synchronously with no gap before old-session disposal finishes.
            using CancellationTokenSource active = new();
            Task opening = window.OpenWorkspaceAsync(other, active.Token, opener);
            Assert.Equal(PathNames.Canonical(other), window.Folder);
            Assert.Null(window.OpenText(file));
            await opening;
            await window.WorkspaceOpened;
            Assert.NotNull(window.Session);
            Assert.Equal(PathNames.Canonical(other), window.Folder);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task StatusBarMenuStaysAvailableWithPendingQuestionAlongsideConnectedAgent()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            await using McpClient first = await ConnectNamedAsync(window, "claude-code");
            Task<CallToolResult> firstCall = first.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), AgentAdmissionDialog.Allow);
            Assert.NotEqual(true, (await McpWindowTests.Until(firstCall)).IsError);

            await using McpClient second = await ConnectNamedAsync(window, "codex");
            Task<CallToolResult> secondCall = second.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            AgentAdmissionDialog pending = await McpWindowTests.AdmissionAsync(window);

            IReadOnlyList<Control> items = window.AgentMenuItems();
            MenuItem[] menuItems = [.. items.OfType<MenuItem>()];
            Assert.Contains(menuItems, m => m.Header is string h && h.Contains("codex waits for you", StringComparison.Ordinal));
            Assert.Contains(menuItems, m => m.Header as string == "claude-code — Shut out");

            // Shutting out claude-code from the menu works while codex's question stays visible.
            menuItems.Single(m => m.Header as string == "claude-code — Shut out").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await McpWindowTests.Pumped(() => window.Agents == 0);
            Assert.True(pending.IsVisible);

            McpWindowTests.Answer(pending, AgentAdmissionDialog.DontAllow);
            Assert.True((await McpWindowTests.Until(secondCall)).IsError);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task CompletedAdmissionAndToolQuestionsDisposeTheirCancellationSources()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            using CancellationTokenSource gone = new();
            AgentConnection connection = new(gone.Token, attached: true);
            connection.Named(new Implementation { Name = "leak-agent", Version = "1.0" });

            Task<string?> admitting = connection.AdmitAsync(window, null, Cancel);
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), AgentAdmissionDialog.Allow);
            Assert.Null(await McpWindowTests.Until(admitting));

            Tool editTool = new() { Name = McpTools.Edit, Title = "Edit a file" };
            Task<string?> allowing = connection.AllowAsync(window, editTool, null, null, Cancel);
            McpWindowTests.Answer(await ToolDialogAsync(window), AgentToolDialog.AllowOnce);
            Assert.Null(await McpWindowTests.Until(allowing));

            await McpWindowTests.Pumped(() => CountRegistrations(gone) == 0);
            Assert.Equal(0, CountRegistrations(gone));
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static int CountRegistrations(CancellationTokenSource source)
    {
        object? registrations = typeof(CancellationTokenSource)
            .GetField("_registrations", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(source);
        if (registrations is null)
        {
            return 0;
        }
        object? node = registrations.GetType()
            .GetField("Callbacks", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(registrations);
        int count = 0;
        while (node is not null)
        {
            count++;
            node = node.GetType()
                .GetField("Next", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(node);
        }
        return count;
    }

    private static async Task<EditorWindow> OpenedAsync(string folder)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        return window;
    }

    private static async Task<McpClient> ConnectNamedAsync(EditorWindow window, string name)
    {
        string path = window.AgentSocketPath ?? throw new InvalidOperationException("The window does not listen for agents");
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
        NetworkStream stream = new(socket, ownsSocket: true);
        return await McpWindowTests.Until(McpClient.CreateAsync(new StreamClientTransport(stream, stream),
            new McpClientOptions { ClientInfo = new Implementation { Name = name, Version = "1.0" } }, cancellationToken: Cancel));
    }

    private static async Task<AgentToolDialog> ToolDialogAsync(EditorWindow window)
    {
        await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any());
        return window.AgentQuestions.OfType<AgentToolDialog>().Last();
    }

    private static void SaveFrame(Window target, string fileName)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        target.UpdateLayout();
        using var frame = target.CaptureRenderedFrame();
        if (frame is null)
        {
            return;
        }
        string folder = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../test-results"));
        Directory.CreateDirectory(folder);
        frame.Save(Path.Combine(folder, fileName), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
