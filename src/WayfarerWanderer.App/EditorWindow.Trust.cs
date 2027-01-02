using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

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

    /// <summary>Whether an interactive open is already under way in this window: a second one is refused, so
    /// two opens can never resume against one another's session.</summary>
    private bool interactiveOpenRunning;

    /// <summary>The active trust prompt while shown, else null (useful for inspection and tests).</summary>
    public ProjectTrustDialog? AskingTrust { get; private set; }

    /// <summary>Optional hook replacing the modal dialog when asking for project trust (for headless tests).</summary>
    public Func<ProjectTrustDialog, Task<ProjectTrustDecision>>? TrustPromptRunner { get; set; }

    /// <summary>The Open Folder question while it asks, else null (useful for inspection and tests).</summary>
    public OpenProjectDialog? AskingOpenProject { get; private set; }

    /// <summary>Optional hook replacing the modal dialog when asking where a folder opens (for headless tests);
    /// its answer, and the dialog's Don't ask again as it stands when it returns, are kept.</summary>
    public Func<OpenProjectDialog, Task<OpenProjectWhere?>>? OpenProjectPromptRunner { get; set; }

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
        Closed += (_, _) =>
        {
            StopLookingLinks();
            WorkspaceTrust.Changed -= changed;
            LinkedBuilds?.Dispose();
        };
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
        databaseExplorer?.FollowTrust();
        HttpFollowsTrust();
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

    /// <summary>What the person was told of folders' links in a window that keeps no state.</summary>
    private Shell.State.TrustState linksTold = new();

    /// <summary>Ends any <see cref="LinksAway"/> scan under way when the window closes or another open begins.</summary>
    private CancellationTokenSource? lookingLinks;

    private void StopLookingLinks()
    {
        lookingLinks?.Cancel();
        lookingLinks?.Dispose();
        lookingLinks = null;
    }

    /// <summary>The project folder a path names: the folder holding it for a build file (pom.xml, build.gradle), else the
    /// path itself. Never probes an unaskable share or device path before trust.</summary>
    public static string ProjectFolderOf(string path) =>
        FoundPaths.Askable(path) && File.Exists(path) && BuildFileNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(Path.GetFullPath(path))!
            : path;

    /// <summary>Opens a folder chosen by the person (or the folder of a build file named in its place): asks before opening if the folder is untrusted and has not been
    /// answered for yet. If First Start is showing, waits for it to finish before prompting. <paramref name="opener"/> is the
    /// agent whose open it is (<see cref="OpenWorkspaceAsync"/>); <paramref name="cancellationToken"/> takes the trust
    /// question away and opens nothing.
    /// <para>The person's path (<paramref name="opener"/> none) over a folder already open asks first where the new one
    /// goes (<see cref="OpenProjectDialog"/>), as Settings' Open project in says or as Ask asks; New Window starts
    /// another Wayfarer on it and leaves this window, its unsaved files included, untouched. That question is
    /// the only one the folder already open (or no folder, files open alone) skips: the reset that closes the
    /// open files is guarded wherever this open would do it, after the trust question (Save All, Don't Save or
    /// Cancel), so files changed while either dialog stood are asked about as they stand then, and a set that
    /// changed while the unsaved question stood is asked about again. Only one interactive open runs at a time.
    /// An agent's open
    /// (<paramref name="opener"/> given) is never blocked on either question: it is refused over unsaved files
    /// (<see cref="UnsavedForAgent"/>) as it always was, and a window keeping no state (a headless one's) asks
    /// neither question either, opening in this window as it always did.</para></summary>
    public async Task<bool> OpenWorkspaceInteractiveAsync(string root, CancellationToken cancellationToken = default, Mcp.AgentConnection? opener = null)
    {
        if (interactiveOpenRunning)
        {
            StatusText = "A folder is already opening in this window; this open was not started";
            return false;
        }
        if (closingProject)
        {
            AskingUnsaved?.Activate();
            StatusText = "The project is closing in this window; this open was not started";
            return false;
        }
        interactiveOpenRunning = true;
        try
        {
            return await OpenWorkspaceInteractiveCoreAsync(root, cancellationToken, opener);
        }
        finally
        {
            interactiveOpenRunning = false;
        }
    }

    /// <summary>The links of a folder not trusted that lead to computers the person has not been told of, each logged.</summary>
    private async Task<IReadOnlyList<LinkAway>> LinksNotToldAsync(string folder, CancellationToken cancel)
    {
        if (WorkspaceTrust.Trusts(folder))
        {
            return [];
        }
        StopLookingLinks();
        CancellationTokenSource own = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        lookingLinks = own;
        Shell.State.TrustState answers = EditorApplication.State?.Trust.Value ?? linksTold;
        try
        {
            return await BackgroundWork.Run<IReadOnlyList<LinkAway>>(() =>
            {
                string trusting = WorkspaceTrust.FolderToTrust(folder);
                LinkAway[] away = [.. LinksAway.Under(folder, own.Token).Where(link => !answers.Told(trusting, link.Computer))];
                foreach (LinkAway link in away)
                {
                    IdeErrors.Write($"{folder} is not trusted, and its {link.Link} leads to another computer, {link.Address}");
                }
                return away;
            }, own.Token);
        }
        catch (OperationCanceledException) when (closing && !cancel.IsCancellationRequested)
        {
            return [];
        }
        finally
        {
            if (lookingLinks == own)
            {
                lookingLinks = null;
            }
            own.Dispose();
        }
    }

    /// <summary>Opens <paramref name="folder"/> for an unattended headless (--mcp) window, refusing an untrusted folder
    /// whose links lead to other computers (<see cref="LinksAway"/>) before anything of it is read.</summary>
    internal async Task OpenHeadlessWorkspaceAsync(string folder, CancellationToken cancellationToken = default)
    {
        folder = ProjectFolderOf(folder);
        string canonical = FoundPaths.Canonical(folder);
        IReadOnlyList<LinkAway> away = await LinksNotToldAsync(canonical, cancellationToken);
        if (closing || cancellationToken.IsCancellationRequested)
        {
            return;
        }
        if (away.Count > 0)
        {
            StatusText = LinksAwayRefusal(canonical, away);
            return;
        }
        await OpenWorkspaceAsync(folder, cancellationToken);
    }

    /// <summary>Records that the person was told of a folder's links leading to other computers.</summary>
    private void KeepLinksTold(string trusting, IReadOnlyList<LinkAway> away)
    {
        string[] computers = [.. away.Select(link => link.Computer)];
        if (EditorApplication.State is { } state)
        {
            state.Trust.Set(state.Trust.Value.Telling(trusting, computers));
        }
        else
        {
            linksTold = linksTold.Telling(trusting, computers);
        }
    }

    /// <summary>Why a folder with links to other computers cannot be opened without asking the person.</summary>
    private static string LinksAwayRefusal(string folder, IReadOnlyList<LinkAway> away) =>
        $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))} was not opened: {ProjectTrustDialog.FormatLinksAway(away)}";

    /// <summary><see cref="OpenWorkspaceInteractiveAsync"/>'s open itself, under its one-at-a-time guard.</summary>
    private async Task<bool> OpenWorkspaceInteractiveCoreAsync(string root, CancellationToken cancellationToken = default, Mcp.AgentConnection? opener = null)
    {
        root = ProjectFolderOf(root);
        string canonical = FoundPaths.Canonical(root);
        ProjectSession? sessionAtStart = Session;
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

        // The person's path over a different folder than the one open: where does the new one go? Skipped where
        // nothing is open or it is the folder already open, and on an agent's open, which is never asked.
        bool leaving = opener is null && Session is { } open && !PathNames.Same(PathNames.Canonical(open.Root), canonical);
        if (leaving)
        {
            OpenProjectWhere? where = SettingsKept.Value.OpenProjectIn switch
            {
                Shell.Settings.OpenProjectIn.NewWindow => OpenProjectWhere.NewWindow,
                Shell.Settings.OpenProjectIn.CurrentWindow => OpenProjectWhere.ThisWindow,
                _ => await AskWhereToOpenAsync(canonical, cancellationToken),
            };
            cancellationToken.ThrowIfCancellationRequested();
            if (where is null)
            {
                return false;
            }
            if (where == OpenProjectWhere.NewWindow)
            {
                // Another Wayfarer on the folder, through the same start Open Worktree uses; its trust question is
                // its own window's, and this window (its unsaved files too) is left untouched.
                if (await StartWindowWithFile(root, null, null) is { } why)
                {
                    StatusText = $"Wayfarer could not start a window on {PathNames.Shown(root, null)}: {why}";
                }
                return true;
            }
        }

        IReadOnlyList<LinkAway> away = await LinksNotToldAsync(canonical, cancellationToken);
        if (closing)
        {
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        bool needsTrustPrompt = !WorkspaceTrust.Trusts(canonical) && EditorApplication.State?.Trust.Value.Answered(canonical) != true;
        if (away.Count > 0 || needsTrustPrompt)
        {
            if (away.Count > 0 && (opener is not null || IsAgentsOwn || AgentsUnattended))
            {
                string refused = LinksAwayRefusal(canonical, away);
                StatusText = refused;
                throw new Shell.Database.RefusedException(refused);
            }
            if (away.Count > 0 && TrustPromptRunner is null && (!IsVisible || AnswersForWorktree))
            {
                StatusText = LinksAwayRefusal(canonical, away);
                return false;
            }
            ProjectTrustDialog dialog = ProjectTrustDialog.ForOpen(canonical, away);
            ProjectTrustDecision decision = await RunTrustPromptAsync(dialog, cancellationToken);
            // Given up while the question showed: whatever closed it, nothing is opened or trusted.
            cancellationToken.ThrowIfCancellationRequested();
            if (decision == ProjectTrustDecision.Cancel)
            {
                return false;
            }
            if (away.Count > 0)
            {
                KeepLinksTold(dialog.Trusting, away);
            }
            switch (decision)
            {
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

        // The reset's guard, apart from where-to-open: never skipped where a modified file would be dropped,
        // on the person's path - over a different folder, over the folder already open being opened again, and
        // over standalone files with no folder open. Asked here, after the trust question, and read as it
        // stands then. Cancel (or a failed Save All) leaves everything open untouched and opens nothing.
        if (opener is null)
        {
            string named = Path.GetFileName(Path.TrimEndingDirectorySeparator(canonical));
            do
            {
                if (!await LeaveAskedAsync(new UnsavedLeave($"before opening {named}", $"{named} was not opened"), sessionAtStart, cancellationToken))
                {
                    return false;
                }
            }
            // Checked again with no await between here and the reset the open commits synchronously
            // (OpenWorkspaceCoreAsync): files changed since the answer ask again, never discarding unanswered edits.
            while (!UnsavedStillAsApproved());
        }
        else
        {
            // A save that never lands leaves its file unsaved, which refuses the agent's opening below.
            await SettleLandingsAsync(cancellationToken);
        }

        try
        {
            await OpenWorkspaceAsync(root, cancellationToken, opener);
        }
        catch
        {
            // Given up before the files were let go of: the answer was for this opening alone.
            GiveUpLeave();
            throw;
        }
        return true;
    }

    /// <summary>Asks where a folder opened over the one open goes, as Settings' Open project in (Ask) says:
    /// This Window, New Window or Cancel, with Don't ask again kept as that setting where ticked. Null where
    /// cancelled (or given up with <paramref name="cancel"/>). A window keeping no state (a headless one's) is
    /// asked nothing and opens in this window, as it always did.</summary>
    private async Task<OpenProjectWhere?> AskWhereToOpenAsync(string canonical, CancellationToken cancel)
    {
        OpenProjectDialog dialog = new(canonical);
        AskingOpenProject = dialog;
        using CancellationTokenRegistration takenAway = cancel.Register(() => UiThread.Post(() =>
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        }));
        try
        {
            OpenProjectWhere? chosen;
            if (OpenProjectPromptRunner is { } runner)
            {
                try
                {
                    chosen = await runner(dialog).WaitAsync(cancel);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return null;
                }
            }
            else if (EditorApplication.State is null || !IsVisible)
            {
                return OpenProjectWhere.ThisWindow;
            }
            else
            {
                await dialog.ShowDialog(this);
                chosen = dialog.Chosen;
            }
            if (chosen is { } where && dialog.Remember)
            {
                SettingsKept.Update(s => s with
                {
                    OpenProjectIn = where == OpenProjectWhere.NewWindow
                        ? Shell.Settings.OpenProjectIn.NewWindow
                        : Shell.Settings.OpenProjectIn.CurrentWindow,
                });
            }
            return chosen;
        }
        finally
        {
            if (AskingOpenProject == dialog)
            {
                AskingOpenProject = null;
            }
        }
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
            // Nobody is there to answer, and one that answers about a worktree trusts nothing else.
            if (!IsVisible || AnswersForWorktree)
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
        CheckContainerFiles();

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
            await HoldDeclinedLinksAsync(session);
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
            await MarkExplorerAsync(session);
            if (Session != session || closing)
            {
                return;
            }
            ShowMissingJdks();
            UpdateToolbar();
            OfferAgents();
        }
    }
}
