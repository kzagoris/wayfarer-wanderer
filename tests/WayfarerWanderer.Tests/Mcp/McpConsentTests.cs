using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
    public async Task RequestFullAccessAllowsEveryToolAndDenyHoldsUntilFolderChange()
    {
        string folder = McpWindowTests.Folder();
        string other = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            // First: test request_full_access directly over a real socket (allowed, then already allowed).
            window.SettingsKept.Update(s => s with { McpServer = true });
            await using (McpClient agent = await ConnectNamedAsync(window, "full-agent"))
            {
                Task<CallToolResult> requesting = agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel).AsTask();
                AgentToolDialog dialog = await ToolDialogAsync(window);
                Assert.Equal(AgentToolDialog.AllowEveryTool, dialog.Title);
                SaveFrame(dialog, "mcp-full-access-dialog.png");
                Button[] buttons = [.. dialog.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is string)];
                Assert.DoesNotContain(buttons, b => b.IsDefault);
                Assert.Equal(AgentToolDialog.AllowForSession, buttons.Single(b => b.Classes.Contains(StyleClasses.Primary)).Content);
                McpWindowTests.Answer(dialog, AgentToolDialog.AllowForSession);
                CallToolResult allowed = await McpWindowTests.Until(requesting);
                Assert.NotEqual(true, allowed.IsError);
                Assert.Contains("allowed every tool", McpWindowTests.Text(allowed), StringComparison.Ordinal);

                // Calling again answers allowed already without asking.
                CallToolResult repeat = await McpWindowTests.Until(agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel));
                Assert.NotEqual(true, repeat.IsError);
                Assert.Contains("allowed already", McpWindowTests.Text(repeat), StringComparison.Ordinal);
                Assert.Empty(window.AgentQuestions);

                // Switching folders resets full access; denying holds for that folder.
                await window.OpenWorkspaceAsync(other, Cancel);
                Task<CallToolResult> requestingOther = agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel).AsTask();
                AgentToolDialog otherDialog = await ToolDialogAsync(window);
                McpWindowTests.Answer(otherDialog, AgentToolDialog.Deny);
                CallToolResult denied = await McpWindowTests.Until(requestingOther);
                Assert.True(denied.IsError);
                Assert.Contains("denied every tool at once", McpWindowTests.Text(denied), StringComparison.Ordinal);

                // A later request in the same folder is refused unasked.
                CallToolResult refusedAgain = await McpWindowTests.Until(agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel));
                Assert.True(refusedAgain.IsError);
                Assert.Contains("not asked again", McpWindowTests.Text(refusedAgain), StringComparison.Ordinal);
                Assert.Empty(window.AgentQuestions);
            }

            // Also verify allowing every tool cancels a pending per-tool question and lets it proceed.
            using CancellationTokenSource gone = new();
            AgentConnection connection = new(gone.Token, attached: true);
            connection.Named(new Implementation { Name = "pending-agent", Version = "1.0" });
            Tool editTool = new() { Name = McpTools.Edit, Title = "Edit a file" };
            Task<string?> waitingEdit = connection.AllowAsync(window, editTool, null, null, Cancel);
            AgentToolDialog editDialog = await ToolDialogAsync(window);
            Task<(string Said, bool Refused)> full = connection.AllowEveryToolAsync(window, null, Cancel);
            await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any(d => d.Title == AgentToolDialog.AllowEveryTool));
            AgentToolDialog everyDialog = window.AgentQuestions.OfType<AgentToolDialog>().Single(d => d.Title == AgentToolDialog.AllowEveryTool);
            McpWindowTests.Answer(everyDialog, AgentToolDialog.AllowForSession);
            Assert.False((await McpWindowTests.Until(full)).Refused);
            Assert.Null(await McpWindowTests.Until(waitingEdit));
            Assert.False(editDialog.IsVisible);
            // Subsequent mutating tool calls go on unasked.
            Assert.Null(await McpWindowTests.Until(connection.AllowAsync(window, new Tool { Name = McpTools.Build, Title = "Build" }, null, null, Cancel)));

            // Unattended window answers without asking.
            window.AgentsUnattended = true;
            using CancellationTokenSource unattendedGone = new();
            AgentConnection unattendedConnection = new(unattendedGone.Token, attached: true);
            (string unattendedSaid, bool unattendedRefused) = await McpWindowTests.Until(unattendedConnection.AllowEveryToolAsync(window, null, Cancel));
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
                Assert.Equal(["Claude Code", "A repository's .mcp.json", "Codex", "Codex's config.toml", "Claude Desktop", "OpenCode", "OpenCode 2"], headings);
                Assert.All(settings.AgentSetups, s =>
                {
                    Assert.Contains(McpNames.Server, s.Text, StringComparison.Ordinal);
                    Assert.Contains("--mcp-attach", s.Text, StringComparison.Ordinal);
                });
                // Claude Desktop carries the open folder.
                Assert.Contains(folder, settings.AgentSetups.Single(s => s.Heading == "Claude Desktop").Text, StringComparison.Ordinal);

                // Search finds the MCP Server page by agent and protocol terms.
                settings.Query = "opencode";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal([SettingsDialog.McpServerPage], settings.Pages);
                settings.Query = string.Empty;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                settings.Page = SettingsDialog.McpServerPage;

                // Copy buttons copy and only the last clicked reads Copied.
                CopyButton claudeCopy = settings.CopyButtons["Claude Code"];
                CopyButton codexCopy = settings.CopyButtons["Codex"];
                claudeCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await McpWindowTests.Pumped(() => claudeCopy.Content as string == CopyButton.Copied);
                Assert.Equal(CopyButton.Copied, claudeCopy.Content);
                codexCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await McpWindowTests.Pumped(() => codexCopy.Content as string == CopyButton.Copied);
                Assert.Equal("Copy", claudeCopy.Content);
                Assert.Equal(CopyButton.Copied, codexCopy.Content);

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
    public void SettingsSetRefusalCoversMcpServerAgentFoldersAndProgramsAndAgentFoldersMergeAsSet()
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
