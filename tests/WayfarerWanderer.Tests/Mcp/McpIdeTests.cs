using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Terminal;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 3 IDE tools: vcs_commit/checkout/stash/resolve/log(path+lines), terminal_run, settings_set (with
/// AppSettings.PersonsAlone tool-level refusals), ide_action, and app_click/type/key/scroll (with ownWindows consent
/// and KeptFromAgents covering Settings, TrustBanner, trust/confirmation/agent dialogs and their owned popups).</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpIdeTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task VcsToolsCommitLogHistoryStashCheckoutAndResolveConflicts()
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-mcp-vcs-").FullName);
        string notePath = Path.Combine(folder, "Note.txt");
        File.WriteAllText(notePath, "line 1\nline 2\nline 3\n");
        McpWindowTests.Git(folder, "init", "-b", "main");
        McpWindowTests.Git(folder, "config", "user.name", "Test");
        McpWindowTests.Git(folder, "config", "user.email", "test@example.invalid");
        McpWindowTests.Git(folder, "add", ".");
        McpWindowTests.Git(folder, "commit", "-m", "initial");

        EditorWindow window = await OpenedAsync(folder, notePath, unattended: true);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Edit line 2 and commit via vcs_commit.
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = "Note.txt",
                ["oldText"] = "line 2",
                ["newText"] = "line two",
            });
            CallToolResult committed = await McpWindowTests.CallAsync(agent, McpTools.VcsCommit, new()
            {
                ["message"] = "update line 2",
                ["paths"] = new[] { "Note.txt" },
            });
            Assert.Contains("update line 2", McpWindowTests.Text(committed), StringComparison.Ordinal);

            // vcs_log with path and startLine/endLine returns the commit that touched line 2.
            CallToolResult lineHistory = await McpWindowTests.CallAsync(agent, McpTools.VcsLog, new()
            {
                ["path"] = "Note.txt",
                ["startLine"] = 2,
                ["endLine"] = 2,
            });
            JsonElement history = McpWindowTests.Json(lineHistory);
            Assert.True(history.GetArrayLength() >= 1);
            Assert.Equal("update line 2", history[0].GetProperty("subject").GetString());

            // vcs_stash push, list and pop round-trip a change cleanly.
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = "Note.txt",
                ["oldText"] = "line 3",
                ["newText"] = "stashed line 3",
            });
            CallToolResult pushed = await McpWindowTests.CallAsync(agent, McpTools.VcsStash, new()
            {
                ["action"] = "push",
                ["message"] = "wip",
            });
            Assert.Equal(1, McpWindowTests.Json(pushed).GetArrayLength());
            Assert.Equal("line 1\nline two\nline 3\n", File.ReadAllText(notePath));

            CallToolResult popped = await McpWindowTests.CallAsync(agent, McpTools.VcsStash, new()
            {
                ["action"] = "pop",
                ["index"] = 0,
            });
            Assert.Equal(0, McpWindowTests.Json(popped).GetArrayLength());
            Assert.Equal("line 1\nline two\nstashed line 3\n", File.ReadAllText(notePath));

            // Commit the change on a new branch via vcs_checkout(create: true, bring: true).
            await McpWindowTests.CallAsync(agent, McpTools.VcsCheckout, new()
            {
                ["branch"] = "feature",
                ["create"] = true,
                ["changes"] = "bring",
            });
            await McpWindowTests.CallAsync(agent, McpTools.VcsCommit, new()
            {
                ["message"] = "feature line 3",
                ["paths"] = new[] { "Note.txt" },
            });

            // Switch back to main, make a conflicting change on line 3, merge feature to produce conflict, resolve via vcs_resolve.
            await McpWindowTests.CallAsync(agent, McpTools.VcsCheckout, new() { ["branch"] = "main" });
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = "Note.txt",
                ["oldText"] = "line 3",
                ["newText"] = "main line 3",
            });
            await McpWindowTests.CallAsync(agent, McpTools.VcsCommit, new()
            {
                ["message"] = "main line 3",
                ["paths"] = new[] { "Note.txt" },
            });

            // Trigger a merge conflict via git CLI (expected non-zero exit).
            using (System.Diagnostics.Process merge = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "merge feature")
            {
                WorkingDirectory = folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!)
            {
                merge.WaitForExit();
                Assert.NotEqual(0, merge.ExitCode);
            }

            CallToolResult resolved = await McpWindowTests.CallAsync(agent, McpTools.VcsResolve, new()
            {
                ["path"] = "Note.txt",
                ["text"] = "line 1\nline two\nmerged line 3\n",
            });
            Assert.Contains("resolved", McpWindowTests.Text(resolved), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("line 1\nline two\nmerged line 3\n", File.ReadAllText(notePath));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task TerminalRunUsesAgentShellBehindPersonsTab()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"), unattended: true);
        try
        {
            // Open a terminal tab for the person first.
            await window.TerminalPanel.NewSessionAsync(folder);
            var personTab = window.TerminalPanel.ActiveTab;
            Assert.NotNull(personTab);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult ran = await McpWindowTests.CallAsync(agent, McpTools.TerminalRun, new()
            {
                ["command"] = "printf 'agent-marker-123\\n'",
                ["waitSeconds"] = 15,
            });
            Assert.Contains("agent-marker-123", McpWindowTests.Text(ran), StringComparison.Ordinal);

            // Agent Shell was created behind the person's tab without stealing selection.
            Assert.NotNull(window.TerminalPanel.AgentShell);
            Assert.Same(personTab, window.TerminalPanel.ActiveTab);

            string second = McpWindowTests.Folder();
            WorkspaceTrust.Trust(second);
            try
            {
                await window.OpenWorkspaceAsync(second, Cancel);
                CallToolResult moved = await McpWindowTests.CallAsync(agent, McpTools.TerminalRun, new()
                {
                    ["command"] = "pwd",
                    ["waitSeconds"] = 15,
                });
                Assert.Contains(second, McpWindowTests.Text(moved), StringComparison.Ordinal);
            }
            finally
            {
                WorkspaceTrust.TakeBack(second);
                Directory.Delete(second, recursive: true);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SettingsSetChangesAllowedSettingsAndRefusesPersonsAloneAtomically()
    {
        string folder = McpWindowTests.Folder();
        EditorWindow window = await OpenedAsync(folder, Path.Combine(folder, "Main.java"), unattended: true);
        AppSettings beforeSettings = window.SettingsKept.Value;
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Valid setting change works and clamps out-of-range numbers.
            CallToolResult changed = await McpWindowTests.CallAsync(agent, McpTools.SettingsSet, new()
            {
                ["changes"] = new Dictionary<string, object?>
                {
                    ["editorFontSize"] = 18,
                    ["caretWidth"] = 99,
                },
            });
            Assert.Equal(18, window.SettingsKept.Value.EditorFontSize);
            Assert.Equal(8, window.SettingsKept.Value.CaretWidth);
            Assert.Contains("brought into its range", McpWindowTests.Text(changed), StringComparison.OrdinalIgnoreCase);

            // Tool-level refusals for mcpServer, agentFolders and terminalShell, including when mixed with a valid change.
            CallToolResult refusedMcp = await McpWindowTests.Refused(agent, McpTools.SettingsSet, new()
            {
                ["changes"] = new Dictionary<string, object?>
                {
                    ["editorFontSize"] = 22,
                    ["mcpServer"] = true,
                },
            });
            Assert.Contains(Refusals.McpServerIsThePersons, McpWindowTests.Text(refusedMcp), StringComparison.Ordinal);
            Assert.Equal(18, window.SettingsKept.Value.EditorFontSize);
            Assert.False(window.SettingsKept.Value.McpServer);

            CallToolResult refusedFolders = await McpWindowTests.Refused(agent, McpTools.SettingsSet, new()
            {
                ["changes"] = new Dictionary<string, object?>
                {
                    ["agentFolders"] = new[] { folder },
                },
            });
            Assert.Contains(Refusals.AgentFoldersAreThePersons, McpWindowTests.Text(refusedFolders), StringComparison.Ordinal);
            Assert.Empty(window.SettingsKept.Value.AgentFolders);

            CallToolResult refusedShell = await McpWindowTests.Refused(agent, McpTools.SettingsSet, new()
            {
                ["changes"] = new Dictionary<string, object?>
                {
                    ["terminalShell"] = "/bin/sh",
                },
            });
            Assert.Contains(Refusals.SettingNamesProgram("terminalShell"), McpWindowTests.Text(refusedShell), StringComparison.Ordinal);
            Assert.Null(window.SettingsKept.Value.TerminalShell);

            // ide_action runs an enabled action and always refuses app.trustFolder.
            CallToolResult ranAction = await McpWindowTests.CallAsync(agent, McpTools.IdeAction, new()
            {
                ["action"] = AppActions.ShowBuild,
            });
            Assert.Contains("Ran", McpWindowTests.Text(ranAction), StringComparison.Ordinal);

            CallToolResult refusedTrust = await McpWindowTests.Refused(agent, McpTools.IdeAction, new()
            {
                ["action"] = AppActions.TrustFolder,
            });
            Assert.Contains("person's alone", McpWindowTests.Text(refusedTrust), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            window.SettingsKept.Update(_ => beforeSettings);
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AppInputRequiresOwnWindowsConsentDrivesRegularControlsAndRespectsKeptFromAgents()
    {
        string folder = McpWindowTests.Folder();
        WorkspaceTrust.TakeBack(folder);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.SettingsKept.Update(s => s with { McpServer = true });
        window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.SafeMode);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folder, Cancel));
            Assert.True(window.TrustBanner.IsVisible);

            // Add a plain test control into an owned helper dialog so we can verify app_click/app_type/app_key/app_scroll
            // work end-to-end on regular IDE windows while KeptFromAgents blocks every protected window & control.
            TextBox box = new() { Name = "AgentTestBox", Width = 200 };
            int clicks = 0;
            Button button = new() { Name = "AgentTestButton", Content = "Trigger" };
            button.Click += (_, _) => clicks++;
            ScrollViewer scroller = new()
            {
                Name = "AgentTestScroll",
                Height = 100,
                Width = 200,
                Content = new Border { Height = 800, Width = 180 },
            };
            Window helper = new()
            {
                Title = "Helper Surface",
                Width = 360,
                Height = 300,
                Content = new StackPanel { Spacing = 8, Children = { box, button, scroller } },
            };
            helper.Show(window);
            Dispatcher.UIThread.RunJobs();

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // 1. Calling app_click WITHOUT specifying app still triggers the own-windows warning dialog.
            Task<CallToolResult> clicking = agent.CallToolAsync(McpTools.AppClick, new Dictionary<string, object?>
            {
                ["window"] = "Helper Surface",
                ["control"] = "#AgentTestButton",
            }, cancellationToken: Cancel).AsTask();
            await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any());
            AgentToolDialog clickConsent = Assert.Single(window.AgentQuestions.OfType<AgentToolDialog>());
            Assert.Contains($"in {Product.Name}'s windows", clickConsent.Title ?? string.Empty, StringComparison.Ordinal);

            // While the consent dialog is open, a second agent trying to click it is refused by KeptFromAgents.
            window.AgentsUnattended = true;
            await using (McpClient intruder = await McpWindowTests.ConnectAsync(window))
            {
                CallToolResult blockedDialog = await McpWindowTests.Refused(intruder, McpTools.AppClick, new()
                {
                    ["window"] = clickConsent.Title,
                    ["control"] = $"Button \"{AgentToolDialog.AllowOnce}\"",
                });
                Assert.Contains("question to the person", McpWindowTests.Text(blockedDialog), StringComparison.Ordinal);
            }
            window.AgentsUnattended = false;

            McpWindowTests.Answer(clickConsent, AgentToolDialog.AllowForSession);
            CallToolResult clicked = await McpWindowTests.Until(clicking);
            Assert.NotEqual(true, clicked.IsError);
            Assert.Equal(1, clicks);

            // Grant full access for the rest of the input checks.
            Task<CallToolResult> full = agent.CallToolAsync(McpTools.RequestFullAccess, cancellationToken: Cancel).AsTask();
            await McpWindowTests.Pumped(() => window.AgentQuestions.OfType<AgentToolDialog>().Any(d => d.Title == AgentToolDialog.AllowEveryTool));
            McpWindowTests.Answer(window.AgentQuestions.OfType<AgentToolDialog>().Single(d => d.Title == AgentToolDialog.AllowEveryTool), AgentToolDialog.AllowForSession);
            await McpWindowTests.Until(full);

            // 2. app_type, app_key and app_scroll drive regular controls.
            await McpWindowTests.CallAsync(agent, McpTools.AppType, new()
            {
                ["window"] = "Helper Surface",
                ["control"] = "#AgentTestBox",
                ["text"] = "hello",
            });
            Assert.Equal("hello", box.Text);

            await McpWindowTests.CallAsync(agent, McpTools.AppKey, new()
            {
                ["window"] = "Helper Surface",
                ["control"] = "#AgentTestBox",
                ["keys"] = "Back",
            });
            Assert.Equal("hell", box.Text);

            await McpWindowTests.CallAsync(agent, McpTools.AppScroll, new()
            {
                ["window"] = "Helper Surface",
                ["control"] = "#AgentTestScroll",
                ["dy"] = 3,
            });
            Assert.True(scroller.Offset.Y > 0, $"Expected scroll viewer to scroll down, offset={scroller.Offset.Y}");

            // 3. KeptFromAgents refuses TrustBanner (both by control name AND raw coordinates over TrustBanner!).
            CallToolResult blockedBanner = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
            {
                ["control"] = $"Button \"{ProjectTrustDialog.TrustProjectLabel}\"",
            });
            Assert.Contains("person's alone", McpWindowTests.Text(blockedBanner), StringComparison.Ordinal);

            Point? bannerOrigin = window.TrustBanner.TranslatePoint(new Point(10, 10), window);
            Assert.NotNull(bannerOrigin);
            CallToolResult blockedBannerCoords = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
            {
                ["x"] = bannerOrigin.Value.X,
                ["y"] = bannerOrigin.Value.Y,
            });
            Assert.Contains("person's alone", McpWindowTests.Text(blockedBannerCoords), StringComparison.Ordinal);

            // 4. KeptFromAgents refuses SettingsDialog AND an owned popup opened from SettingsDialog.
            SettingsDialog settings = window.ShowSettings(SettingsDialog.McpServerPage);
            Button popupButton = new() { Name = "SettingsPopupButton", Content = "Popup Action" };
            Popup ownedPopup = new()
            {
                PlacementTarget = settings,
                Child = popupButton,
            };
            ((ISetLogicalParent)ownedPopup).SetParent(settings);
            ownedPopup.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            try
            {
                CallToolResult blockedSettings = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
                {
                    ["window"] = "SettingsDialog",
                    ["x"] = 20,
                    ["y"] = 20,
                });
                Assert.Contains("Settings is the person's alone", McpWindowTests.Text(blockedSettings), StringComparison.Ordinal);

                TopLevel popupHost = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(popupButton));
                Assert.NotNull(window.KeptFromAgents(popupHost));
                CallToolResult blockedPopup = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
                {
                    ["window"] = popupHost.GetType().Name,
                    ["x"] = 5,
                    ["y"] = 5,
                });
                Assert.Contains("Settings is the person's alone", McpWindowTests.Text(blockedPopup), StringComparison.Ordinal);
            }
            finally
            {
                ownedPopup.IsOpen = false;
                settings.Close();
            }

            MethodInfo confirm = typeof(EditorWindow).GetMethod("ConfirmAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("The editor's confirmation popup is missing");
            Task<bool> confirmation = Assert.IsType<Task<bool>>(confirm.Invoke(
                window, ["Replace in Files", "Replace 1 match?", "Replace All"]));
            Dispatcher.UIThread.RunJobs();
            Control popup = Assert.IsAssignableFrom<Control>(window.Asking);
            Button affirmative = Assert.Single(popup.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Replace All");
            TopLevel confirmationHost = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(affirmative));
            Assert.Contains("person's alone", window.KeptFromAgents(affirmative) ?? string.Empty, StringComparison.Ordinal);
            CallToolResult blockedPopupConfirmation = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
            {
                ["window"] = confirmationHost.GetType().Name,
                ["control"] = "Button \"Replace All\"",
            });
            Assert.Contains("person's alone", McpWindowTests.Text(blockedPopupConfirmation), StringComparison.Ordinal);
            Assert.False(confirmation.IsCompleted);
            Button cancel = Assert.Single(popup.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Cancel");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await confirmation);

            // 5. KeptFromAgents refuses ProjectTrustDialog and ConfirmDialog.
            ProjectTrustDialog trustDialog = ProjectTrustDialog.ForOpen(folder);
            trustDialog.Show(window);
            ConfirmDialog confirmDialog = new("Delete file?", "Delete forever?", "Delete");
            confirmDialog.Show(window);
            Dispatcher.UIThread.RunJobs();
            try
            {
                CallToolResult blockedTrust = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
                {
                    ["window"] = "ProjectTrustDialog",
                    ["x"] = 20,
                    ["y"] = 20,
                });
                Assert.Contains("person's alone", McpWindowTests.Text(blockedTrust), StringComparison.Ordinal);

                CallToolResult blockedConfirm = await McpWindowTests.Refused(agent, McpTools.AppClick, new()
                {
                    ["window"] = "ConfirmDialog",
                    ["x"] = 20,
                    ["y"] = 20,
                });
                Assert.Contains("person alone", McpWindowTests.Text(blockedConfirm), StringComparison.Ordinal);
            }
            finally
            {
                confirmDialog.Close();
                trustDialog.Close();
                helper.Close();
            }
        }
        finally
        {
            window.SettingsKept.Update(s => s with { McpServer = false });
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<EditorWindow> OpenedAsync(string folder, string openFile, bool unattended)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = unattended;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        window.OpenSource(openFile);
        return window;
    }
}
