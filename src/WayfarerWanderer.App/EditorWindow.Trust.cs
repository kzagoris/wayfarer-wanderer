using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>Safe Mode banner, Trust Project action, pre-open and action-triggered trust prompts, and live synchronization
/// with <see cref="WorkspaceTrust.Changed"/>.</summary>
public sealed partial class EditorWindow
{
    private readonly TextBlock trustBannerTitle = new()
    {
        Text = "Safe Mode · Read & edit only",
        FontWeight = FontWeight.SemiBold,
    };

    private readonly TextBlock trustBannerDetail = new()
    {
        Text = "Build, Run, and code assistance are paused until you trust this project.",
        TextWrapping = TextWrapping.Wrap,
    };

    private bool sessionWasTrusted;
    private Task? trustTransition;

    /// <summary>The active trust prompt while shown, else null (useful for inspection and tests).</summary>
    public ProjectTrustDialog? AskingTrust { get; private set; }

    /// <summary>Optional hook replacing the modal dialog when asking for project trust (for headless tests).</summary>
    public Func<ProjectTrustDialog, Task<ProjectTrustDecision>>? TrustPromptRunner { get; set; }

    public Button TrustWorkspaceButton { get; } = new()
    {
        Content = ProjectTrustDialog.TrustProjectLabel,
        Classes = { StyleClasses.Primary },
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void AddTrust()
    {
        Actions.Registry.Add(new IdeAction(AppActions.TrustFolder, ProjectTrustDialog.TrustProjectLabel, "File", _ =>
            UnawaitedWork.Observe(TrustWorkspaceAsync()))
        {
            WhyNot = _ => Session is null ? "No project is open"
                : Session.IsTrusted ? "This project is already trusted"
                : null,
            Words = ["Safe Mode", "Restricted Mode", "Trust Folder", "Trust Workspace", "Workspace Trust"],
        });

        EventHandler changed = (_, _) => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(FollowTrustChangedAsync()));
        WorkspaceTrust.Changed += changed;
        Closed += (_, _) => WorkspaceTrust.Changed -= changed;
    }

    private Border TrustWorkspaceBanner()
    {
        TrustWorkspaceButton.Click += (_, _) => UnawaitedWork.Observe(TrustWorkspaceAsync());

        PathIcon lockIcon = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        lockIcon.Bind(PathIcon.DataProperty, lockIcon.GetResourceObservable(IconKeys.Lock));
        lockIcon.Bind(PathIcon.ForegroundProperty, lockIcon.GetResourceObservable(TokenKeys.Warning));

        trustBannerDetail.Bind(TextBlock.ForegroundProperty, trustBannerDetail.GetResourceObservable(TokenKeys.TextMuted));

        Grid layout = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
            Children =
            {
                lockIcon,
                new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { trustBannerTitle, trustBannerDetail } },
                TrustWorkspaceButton,
            },
        };
        Grid.SetColumn(layout.Children[1], 1);
        Grid.SetColumn(TrustWorkspaceButton, 2);

        Border banner = new()
        {
            IsVisible = false,
            Padding = new Thickness(12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = layout,
        };
        banner.Bind(Border.BackgroundProperty, banner.GetResourceObservable(TokenKeys.Banner));
        banner.Bind(Border.BorderBrushProperty, banner.GetResourceObservable(TokenKeys.Separator));
        return banner;
    }

    /// <summary>Updates the Safe Mode banner's visibility and message to match the open session's trust state.</summary>
    private void UpdateTrustBanner()
    {
        if (Session is not { } session || session.IsTrusted)
        {
            TrustBanner.IsVisible = false;
            return;
        }
        string canonical = PathNames.Canonical(session.Root);
        string trusting = WorkspaceTrust.FolderToTrust(canonical);
        trustBannerDetail.Text = PathNames.IsUnder(canonical, trusting)
            ? $"Build, Run, and code assistance are paused until you trust the {Path.GetFileName(Path.TrimEndingDirectorySeparator(trusting))} repository."
            : "Build, Run, and code assistance are paused until you trust this project.";
        TrustBanner.IsVisible = true;
    }

    /// <summary>Trusts <paramref name="folder"/> in process and saves it in the person's desktop state.</summary>
    public void TrustAndKeep(string folder)
    {
        string canonical = PathNames.Canonical(folder);
        string kept = WorkspaceTrust.FolderToTrust(canonical);
        KeepTrust(kept);
        WorkspaceTrust.Trust(kept);
    }

    /// <summary>The build files whose folder Open… opens as the project when one is named in a folder's place, as IntelliJ
    /// IDEA's Open does.</summary>
    private static readonly string[] BuildFileNames = ["pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];

    /// <summary>The project folder a path names: the folder holding it for a build file (pom.xml, build.gradle), else the
    /// path itself.</summary>
    public static string ProjectFolderOf(string path) =>
        File.Exists(path) && BuildFileNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(Path.GetFullPath(path))!
            : path;

    /// <summary>Opens a folder chosen by the person (or the folder of a build file named in its place): asks before opening if the folder is untrusted and has not been
    /// answered for yet. If First Start is showing, waits for it to finish before prompting. <paramref name="opener"/> is the
    /// agent whose open it is (<see cref="OpenWorkspaceAsync"/>); <paramref name="cancellationToken"/> takes the trust
    /// question away and opens nothing.</summary>
    public async Task<bool> OpenWorkspaceInteractiveAsync(string root, CancellationToken cancellationToken = default, Mcp.AgentConnection? opener = null)
    {
        root = ProjectFolderOf(root);
        string canonical = PathNames.Canonical(root);
        if (FirstStart is { } firstStart)
        {
            TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler? ended = null;
            ended = (_, _) =>
            {
                firstStart.Ended -= ended;
                done.TrySetResult();
            };
            firstStart.Ended += ended;
            using CancellationTokenRegistration cancel = cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
            await done.Task;
            if (closing) return false;
        }

        if (!WorkspaceTrust.Trusts(canonical) && EditorApplication.State?.Trust.Value.Answered(canonical) != true)
        {
            ProjectTrustDialog dialog = ProjectTrustDialog.ForOpen(canonical);
            ProjectTrustDecision decision = await RunTrustPromptAsync(dialog, cancellationToken);
            // Given up while the question showed: whatever closed it, nothing is opened or trusted.
            cancellationToken.ThrowIfCancellationRequested();
            switch (decision)
            {
                case ProjectTrustDecision.Cancel:
                    return false;
                case ProjectTrustDecision.SafeMode:
                    EditorApplication.State?.Trust.Set(EditorApplication.State.Trust.Value.Declined(canonical));
                    break;
                case ProjectTrustDecision.TrustProject:
                    TrustAndKeep(dialog.Trusting);
                    break;
                case ProjectTrustDecision.TrustParent:
                    TrustAndKeep(dialog.ParentFolder ?? dialog.Trusting);
                    break;
            }
        }

        await OpenWorkspaceAsync(root, cancellationToken, opener);
        return true;
    }

    /// <summary>Ensures the open project is trusted before running a Build, Run, Debug, or Test action. In Safe Mode, asks
    /// the person with an action-specific prompt; if they trust, finishes importing the project before invoking <paramref name="afterTrust"/>.</summary>
    private async Task EnsureTrustedAndRunAsync(string actionVerb, string actionButtonTitle, Action afterTrust)
    {
        if (Session is not { } session)
        {
            return;
        }
        if (!session.IsTrusted)
        {
            ProjectTrustDialog dialog = ProjectTrustDialog.ForAction(session.Root, actionVerb, actionButtonTitle);
            ProjectTrustDecision decision = await RunTrustPromptAsync(dialog);
            if (decision is not (ProjectTrustDecision.TrustProject or ProjectTrustDecision.TrustParent))
            {
                return;
            }
            string target = decision == ProjectTrustDecision.TrustParent && dialog.ParentFolder is { } parent
                ? parent
                : dialog.Trusting;
            await TrustWorkspaceAsync(target);
        }
        else if (trustTransition is { } pending)
        {
            await pending;
        }
        if (Session == session && session.IsTrusted && !closing)
        {
            afterTrust();
        }
    }

    /// <summary>Puts a trust question to the person; <paramref name="cancel"/> takes it away (the dialog closed, a
    /// <see cref="TrustPromptRunner"/> no longer waited for), which answers Cancel.</summary>
    private async Task<ProjectTrustDecision> RunTrustPromptAsync(ProjectTrustDialog dialog, CancellationToken cancel = default)
    {
        AskingTrust?.Close();
        AskingTrust = dialog;
        using CancellationTokenRegistration takenAway = cancel.Register(() => UiThread.Post(() =>
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        }));
        try
        {
            if (TrustPromptRunner is { } runner)
            {
                try
                {
                    return await runner(dialog).WaitAsync(cancel);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return ProjectTrustDecision.Cancel;
                }
            }
            if (!IsVisible)
            {
                return ProjectTrustDecision.SafeMode;
            }
            ProjectTrustDecision? result = await dialog.ShowDialog<ProjectTrustDecision?>(this);
            return result ?? dialog.Answered ?? ProjectTrustDecision.Cancel;
        }
        finally
        {
            if (AskingTrust == dialog)
            {
                AskingTrust = null;
            }
        }
    }

    /// <summary>Trusts the open project (or <paramref name="folderToTrust"/> when trusting a parent location), imports it,
    /// starts language servers, refreshes VCS and toolbar, and hides the Safe Mode banner.</summary>
    private Task TrustWorkspaceAsync(string? folderToTrust = null)
    {
        if (Session is null)
        {
            return Task.CompletedTask;
        }
        string target = folderToTrust ?? Session.Root;
        TrustAndKeep(target);
        return FollowTrustChangedAsync();
    }

    /// <summary>Reacts when <see cref="WorkspaceTrust"/> changes (from the banner, an action prompt, Settings, or another
    /// window): promotes a Safe Mode session to trusted without restart, or tears down execution when trust is revoked.</summary>
    private Task FollowTrustChangedAsync()
    {
        if (Session is not { } session || closing)
        {
            UpdateTrustBanner();
            return Task.CompletedTask;
        }

        bool trusted = session.IsTrusted;
        if (trusted == sessionWasTrusted)
        {
            UpdateTrustBanner();
            return Task.CompletedTask;
        }

        sessionWasTrusted = trusted;
        UpdateTrustBanner();
        UpdateToolbar();

        if (!trusted)
        {
            ResetSemanticSession();
            IdeErrors.Observe(session.CancelAsync());
            IdeErrors.Observe(WayfarerWanderer.Jvm.ProjectHosts.EndServingAsync(session.Root, "trust in the folder was taken back"));
            StopPreviewsForUntrustedFolder();
            RedrawFxmlPreview();
            UnawaitedWork.Observe(OpenVcsAsync(session.Root));
            return Task.CompletedTask;
        }

        AskingTrust?.Close();
        Task transition = ActivateTrustedSessionAsync(session);
        trustTransition = transition;
        return transition;
    }

    private async Task ActivateTrustedSessionAsync(ProjectSession session)
    {
        int request = workspaceRequest;
        try
        {
            RedrawFxmlPreview();
            Task git = OpenVcsAsync(session.Root);
            await session.OpenAsync();
            ShowToolingJvmMissing(false);
            if (Session == session && request == workspaceRequest && !closing && session.IsTrusted)
            {
                StartLanguageServers();
                RedrawFxmlPreview();
            }
            await git;
        }
        catch (Exception failure) when (ToolingJvmMissing(failure))
        {
            ShowToolingJvmMissing(true);
        }
        catch (WayfarerWanderer.Jvm.ProjectHostFailed)
        {
            // The import banner says why, with Try Again.
        }
        if (Session == session && !closing)
        {
            Explorer.Update(session.Snapshot);
            ShowMissingJdks();
            UpdateToolbar();
            OfferAgents();
        }
    }
}
