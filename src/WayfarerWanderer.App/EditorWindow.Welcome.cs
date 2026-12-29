using Avalonia.Controls;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Welcome;

namespace WayfarerWanderer.App;

/// <summary>The window's start: the Welcome screen in the editor's place while no folder and no file is open, with New
/// Project, Open and the folders opened lately; the first start's question of the theme and of dark or light over
/// the person's window the first time its state folder is used; the folder open as Wayfarer last quit opened again; and
/// Settings, whose changes the window's keys and trust follow.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The settings a window keeps nowhere (a headless window's): Settings changes them for that window alone.</summary>
    private SettingsStore? ownSettings;

    /// <summary>The window's content under the first start's question.</summary>
    private Control frame = null!;

    /// <summary>The root the window last remembered as open among the recent folders.</summary>
    private string? rememberedRoot;

    /// <summary>The Welcome screen, in the editor's place while no folder and no file is open.</summary>
    public WelcomeView Welcome { get; } = new();

    /// <summary>The first start's question while it shows over the window, else null.</summary>
    public FirstStartView? FirstStart { get; private set; }

    /// <summary>The settings the window follows: the person's state folder's where the desktop app keeps them, else its own.</summary>
    public SettingsStore SettingsKept => ownSettings ?? EditorApplication.State?.Settings ?? (ownSettings ??= SettingsStore.Unkept());

    /// <summary>The recent folders, newest first, each marked where the last look found it gone from disk
    /// (<see cref="LookAtRecentAsync"/>); none where no state is kept.</summary>
    public IReadOnlyList<RecentRow> RecentFolders => EditorApplication.State is { } state ? RecentRow.Of(state.Recent.Value) : [];

    private void AddWelcome()
    {
        Welcome.NewProjectRequested += (_, _) => Actions.TryExecute(EditorActions.NewProject);
        Welcome.OpenFolderRequested += (_, _) => Actions.TryExecute(EditorActions.OpenWorkspace);
        Welcome.OpenFileRequested += (_, _) => Actions.TryExecute(EditorActions.OpenSource);
        Welcome.CloneRequested += (_, _) => Actions.TryExecute(AppActions.CloneRepository);
        Actions.Add(new EditorAction(AppActions.CloneRepository, "Clone Repository…", () => true, () => ShowCloneRepository()));
        Welcome.Chosen += (_, row) => OpenRecent(row.Path);
        Welcome.RemoveRequested += (_, row) => ForgetRecent(row.Path);
        Welcome.RemoveMissingRequested += (_, _) => ForgetRecent([.. RecentFolders.Where(row => row.Missing).Select(row => row.Path)]);
        Activated += (_, _) => IdeErrors.Observe(LookAtRecentAsync());
        Welcome.RevealRequested += (_, row) => FileManager.Show(this, row.Path);
        ShowRecent();
        splits.ForEachEditor(editor => editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && editor == Editor)
            {
                ShowWelcomeWhenEmpty();
            }
        });
        ShowWelcomeWhenEmpty();
        Actions.Add(new EditorAction(AppActions.ShowSettings, "Settings…", () => true, () => ShowSettings()));
        SettingsKept.Changed += SettingsChanged;
        Activated += (_, _) => SettingsKept.LookAgain();
        Closed += (_, _) => SettingsKept.Changed -= SettingsChanged;
        Opened += (_, _) =>
        {
            if (Welcome.IsVisible && FirstStart is null)
            {
                Welcome.FocusSearch();
            }
        };
    }

    /// <summary>The Welcome screen shows while no folder and no tab (file or release notes) is open.</summary>
    private void ShowWelcomeWhenEmpty() => Welcome.IsVisible = Session is null && !Editor.IsVisible && !splits.Active.ShowsTable && WhatsNewShown is null && !reopening;

    /// <summary>The recent folders as this window's lists last showed them.</summary>
    private IReadOnlyList<RecentRow> recentShown = [];

    /// <summary>The Welcome screen lists the recent folders as they are kept now, and the disk is looked at for them.</summary>
    private void ShowRecent()
    {
        recentShown = RecentFolders;
        Welcome.Show(recentShown);
        IdeErrors.Observe(LookAtRecentAsync());
    }

    /// <summary>Looks at each recent folder on disk off the window's thread (<see cref="RecentDisk"/>), as the list changes, the
    /// window comes in front, the project's menu opens and Git's worktrees change: each marked where it is gone, in every
    /// list, and one whose worktree Git no longer lists forgotten. Done once every place answered.</summary>
    public Task LookAtRecentAsync() => EditorApplication.State is { } state && !closing
        ? Task.WhenAll(RecentDisk.Look(state.Recent.Value.Newest()).Select(look => TakeFoundAsync(state, look)))
        : Task.CompletedTask;

    private async Task TakeFoundAsync(StateStore state, Task<IReadOnlyDictionary<string, RecentStanding>> look)
    {
        IReadOnlyDictionary<string, RecentStanding> found = await look;
        if (closing || EditorApplication.State != state)
        {
            return;
        }
        RecentFoldersState kept = state.Recent.Value;
        RecentFoldersState now = kept.Found(found);
        if (now != kept)
        {
            state.Recent.Set(now);
        }
        IReadOnlyList<RecentRow> rows = RecentFolders;
        if (recentShown.SequenceEqual(rows))
        {
            return;
        }
        recentShown = rows;
        Welcome.Show(rows);
        FollowRecentShortcuts();
    }

    /// <summary>How long a recent folder's drive or share may take to answer before the status bar says it is being opened.</summary>
    private static readonly TimeSpan SaysOpening = TimeSpan.FromSeconds(0.5);

    /// <summary>Opens a recent folder, as the Welcome screen and File, Recent Folders do, once its place was looked at off the
    /// window's thread; one gone is said on the status bar and the Welcome screen.</summary>
    public void OpenRecent(string path) => IdeErrors.Observe(OpenRecentAsync(path));

    /// <summary>The recent folder last asked for: one a slow drive answers for after another was asked for is not opened.</summary>
    private int recentAsked;

    private async Task OpenRecentAsync(string path)
    {
        int asked = ++recentAsked;
        Task<(string Folder, bool There)> look = BackgroundWork.Run(() =>
        {
            string folder = ProjectFolderOf(path);
            return (folder, Directory.Exists(folder));
        });
        if (await Task.WhenAny(look, Task.Delay(SaysOpening)) != look)
        {
            StatusText = $"Opening {Path.GetFileName(Path.TrimEndingDirectorySeparator(path))}…";
        }
        (string folder, bool there) = await look;
        if (asked != recentAsked || closing)
        {
            return;
        }
        if (there)
        {
            Welcome.Say(null);
            await OpenWorkspaceInteractiveAsync(folder);
            return;
        }
        string gone = $"{RecentRow.Home(folder)} no longer exists: it was moved or deleted, or its drive is not connected";
        StatusText = gone;
        Welcome.Say(gone);
        await LookAtRecentAsync();
    }

    /// <summary>Takes a folder off the recent ones for good.</summary>
    public void ForgetRecent(string path) => ForgetRecent([path]);

    /// <summary>Takes folders off the recent ones for good, as the person took them off the taskbar's jump list.</summary>
    public void ForgetRecent(IReadOnlyList<string> paths)
    {
        if (EditorApplication.State is { } state)
        {
            state.Recent.Set(state.Recent.Value.Without(paths));
            Welcome.Say(null);
            ShowRecent();
            FollowRecentShortcuts();
        }
    }

    /// <summary>The recent folders as the person's state folder keeps them; none for a window that keeps no state.</summary>
    public StateDocument<RecentFoldersState>? RecentKept => EditorApplication.State?.Recent;

    /// <summary>The system's lists of recent folders outside the window (the taskbar's jump list, the Dock's menu, the
    /// desktop's recently used list) follow this window's recent folders.</summary>
    public void FollowRecentShortcuts()
    {
        if (RecentKept is { } recent)
        {
            RecentShortcuts.Follow(this, recent);
        }
    }

    /// <summary>Puts the folder just opened at the top of the recent ones, open, the one open before it no longer open.</summary>
    private void Remember(string root)
    {
        if (EditorApplication.State is not { } state)
        {
            return;
        }
        string canonical = PathNames.Canonical(root);
        RecentFoldersState recent = state.Recent.Value;
        if (rememberedRoot is { } before && !PathNames.Same(before, canonical))
        {
            recent = recent.Closed(before);
        }
        rememberedRoot = canonical;
        state.Recent.Set(recent.Opened(canonical, Path.GetFileName(Path.TrimEndingDirectorySeparator(canonical)), recent.Next(DateTimeOffset.UtcNow, DateTimeOffset.MinValue)));
        ShowRecent();
        FollowRecentShortcuts();
    }

    /// <summary>The folder open is open no longer among the recent ones (Close Project), so a start does not open it again.</summary>
    private void ForgetOpen()
    {
        if (EditorApplication.State is { } state && rememberedRoot is { } root)
        {
            state.Recent.Set(state.Recent.Value.Closed(root));
        }
        rememberedRoot = null;
        ShowRecent();
        FollowRecentShortcuts();
    }

    /// <summary>How long a start waits for a drive or a share to say whether the folder open last is there.</summary>
    private static readonly TimeSpan ReopensWithin = TimeSpan.FromSeconds(2);

    /// <summary>Whether the start looks for the folder open last, the Welcome screen kept back, as it would flash by before it.</summary>
    private bool reopening;

    /// <summary>Started with nothing named, opens the folder open as Wayfarer last quit, unless Reopen projects on startup is
    /// off, each looked at off the window's thread; one gone from disk, or whose drive does not answer
    /// (<see cref="ReopensWithin"/>), is left on the Welcome screen with why.</summary>
    public async Task ReopenLastAsync()
    {
        if (EditorApplication.State is not { } state || !SettingsKept.Value.ReopenProjectsOnStartup
            || state.Recent.Value.StillOpen() is not { Count: > 0 } open)
        {
            return;
        }
        int asked = recentAsked;
        Dictionary<string, RecentRow> rows = RecentFolders.ToDictionary(row => row.Path, StringComparer.Ordinal);
        List<string> said = [];
        string? reopens = null;
        reopening = true;
        ShowWelcomeWhenEmpty();
        try
        {
            foreach ((string path, _) in open.Reverse())
            {
                Task<bool> there = BackgroundWork.Run(() => Directory.Exists(path));
                bool answered = await Task.WhenAny(there, Task.Delay(ReopensWithin)) == there;
                if (answered && await there)
                {
                    reopens = path;
                    break;
                }
                said.Add(answered ? $"{rows[path].Title} was not reopened: {rows[path].Shown} no longer exists"
                    : $"{rows[path].Title} was not reopened: {rows[path].Shown} did not answer");
            }
        }
        finally
        {
            reopening = false;
        }
        // Another folder asked for meanwhile, or the window closing, is what the person wants now.
        if (closing || Session is not null || asked != recentAsked || interactiveOpenRunning)
        {
            ShowWelcomeWhenEmpty();
            return;
        }
        if (said.Count > 0)
        {
            StatusText = said[0];
            Welcome.Say(string.Join('\n', said));
        }
        if (reopens is null)
        {
            ShowWelcomeWhenEmpty();
            Welcome.FocusSearch();
            return;
        }
        await OpenWorkspaceInteractiveAsync(reopens);
        ShowWelcomeWhenEmpty();
    }

    /// <summary>The first start's question over the window when the state folder is new: shown once, its answers kept as
    /// Settings keeps them. A start an agent's <c>--mcp-attach</c> made of a new state folder leaves it to the person's next
    /// start (<see cref="StateStore.FirstStartLeft"/>), as the question disables the frame the agent works in. Whether it
    /// shows.</summary>
    public bool ShowFirstStartOnce()
    {
        if (EditorApplication.State is not { } store || !AsksFirstStart(store, Mcp.McpProxy.StartedForAgent))
        {
            return false;
        }
        ShowFirstStart();
        return true;
    }

    /// <summary>Whether a start of <paramref name="store"/>'s state asks the first start's question: a new state's, or one
    /// a start for an agent left it to (<see cref="StateStore.FirstStartLeft"/>, taken away as it is asked). A start for an
    /// agent (<paramref name="forAgent"/>) asks nothing and leaves the question to the person's next start.</summary>
    internal static bool AsksFirstStart(StateStore store, bool forAgent)
    {
        bool left = store.FirstStartLeft;
        if (store.UsedBefore && !left)
        {
            return false;
        }
        if (forAgent)
        {
            store.LeaveFirstStart(true);
            IdeErrors.Write("First start: started for an agent, so the theme is asked at the person's next start");
            return false;
        }
        if (left)
        {
            store.LeaveFirstStart(false);
        }
        return true;
    }

    /// <summary>The first start's question over the window, shown now if it is not already: the window under it takes no
    /// keys or clicks until it ends.</summary>
    public FirstStartView ShowFirstStart()
    {
        if (FirstStart is { } shown)
        {
            return shown;
        }
        SettingsStore store = SettingsKept;
        FirstStartView page = new(() => store.Effective, change => store.Update(change), id => Actions.Registry[id]?.Title ?? id);
        page.Ended += (_, _) => EndFirstStart();
        frame.IsEnabled = false;
        ((Panel)Content!).Children.Add(page);
        FirstStart = page;
        IdeErrors.Write("First start: the theme, dark or light and the keymap asked");
        return page;
    }

    private void EndFirstStart()
    {
        if (FirstStart is not { } page)
        {
            return;
        }
        FirstStart = null;
        ((Panel)Content!).Children.Remove(page);
        frame.IsEnabled = true;
        SettingsStore store = SettingsKept;
        // Kept as answered, even when nothing changed, so the next start does not ask again.
        store.Update(settings => settings);
        IdeErrors.Write($"First start: {store.Value.Look?.Shown ?? Themes.OwnName}, {store.Value.Theme}, {store.Value.Keymap}");
        if (WhatsNewShown is not null || Editor.IsVisible)
        {
            FocusEditor();
        }
        else if (Welcome.IsVisible)
        {
            Welcome.FocusSearch();
        }
    }

    /// <summary>Settings over the window: what it applies put in force for every window that keeps the same settings, its
    /// look previewed while it is open, its Trusted Folders page where the window keeps the person's answers.</summary>
    public SettingsDialog ShowSettings(string? page = null)
    {
        SettingsStore store = SettingsKept;
        TrustAnswers? trust = EditorApplication.State is { } state ? new TrustAnswers(state.Trust.Value, ApplyTrust) : null;
        SettingsDialog dialog = new(store.Value, Actions.Registry, store.Apply, store.BeginPreview(), trust, Mcp.AgentSetup.Here(Folder, store.Value.TerminalShell),
            JavaServerFactsNow(), Connector);
        if (page is not null)
        {
            dialog.Page = page;
        }
        if (IsVisible)
        {
            UnawaitedWork.Observe(dialog.ShowDialog(this));
        }
        else
        {
            dialog.Show();
        }
        return dialog;
    }

    /// <summary>A change of the settings: the window's keys follow the keymap in force, and agents follow Enable MCP server
    /// and the folders agents join unasked.</summary>
    private void SettingsChanged(object? sender, SettingsChange change)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            FollowAgentsSettings(change.Before, change.After);
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return;
            }
            keys = AppActions.Keymap();
            foreach (Shell.Editors.EditorGroup group in splits.Groups)
            {
                group.Editor.Keymap = keys;
            }
            TerminalSettingsChanged(change);
            FollowContainerSettings(change);
            FollowMainMenu(SettingsKept.Value);
            FollowTitleBar(SettingsKept.Value);
            FollowEditorTabs(SettingsKept.Value);
            FollowToolDock(SettingsKept.Value);
            FollowNavigationBar(SettingsKept.Value);
            FollowUsageCounts(SettingsKept.Value);
            FollowTestsSettings(SettingsKept.Value);
            // A changed idle interval (or idle save turned on or off) reschedules the wait at once.
            RestartIdleSave();
            FollowDebuggerSettings(change);
            FollowFormatterSettings(change);
            if (change.After.OfferAgents && !change.Before.OfferAgents)
            {
                OfferAgents();
            }
            if (change.After.AlwaysSelectOpenedFile && !change.Before.AlwaysSelectOpenedFile)
            {
                FollowInExplorer(force: true);
            }
        });
    }

    /// <summary>The Trusted Folders page's change put in force and kept: a folder trusted anew is trusted, one whose trust
    /// was taken back is trusted no longer (the open folder's language servers ending, its trust asked again). Only what
    /// the page changed since <paramref name="from"/> is put over the answers as kept now, so another Wayfarer's answer
    /// meanwhile stays.</summary>
    internal TrustState ApplyTrust(TrustState from, TrustState now)
    {
        StateStore state = EditorApplication.State!;
        state.Trust.Set(PutInForce(state.Trust.Value, from, now));
        UnawaitedWork.Observe(FollowTrustChangedAsync());
        if (Session is { } session) UnawaitedWork.Observe(HoldDeclinedLinksAsync(session));
        return state.Trust.Value;
    }

    /// <summary>What the Trusted Folders page changed from <paramref name="from"/> to <paramref name="now"/>, put in force
    /// (<see cref="WorkspaceTrust"/>) and over the answers as <paramref name="kept"/> has them now: the answers to keep.</summary>
    public static TrustState PutInForce(TrustState kept, TrustState from, TrustState now)
    {
        foreach (string taken in from.Trusted.Where(f => !now.Trusted.Contains(f, PathNames.Comparer)))
        {
            // Trust is held by the folder trusting it trusts (its Git repository's top), so that is what is taken back; not from under
            // an answer that stands, as a linked build's folder is trusted alone in a repository that is trusted itself.
            WorkspaceTrust.TakeBack(taken);
            string top = WorkspaceTrust.FolderToTrust(taken);
            if (!now.Trusted.Any(f => PathNames.Within(top, f))) WorkspaceTrust.TakeBack(top);
            // A JVM project host serving the folder runs its build code: it ends with the trust.
            IdeErrors.Observe(WayfarerWanderer.Jvm.ProjectHosts.EndServingAsync(taken, "trust in the folder was taken back"));
            kept = now.Untrusted.Contains(taken, PathNames.Comparer) ? kept.StoppedTrusting(taken) : kept.Forgotten(taken);
        }
        foreach (string forgotten in from.Untrusted.Where(f => !now.Untrusted.Contains(f, PathNames.Comparer) && !now.Trusted.Contains(f, PathNames.Comparer)))
        {
            // A linked build's folder is held to that answer (HoldDeclinedLinksAsync); no other is.
            WorkspaceTrust.ForgetAlone(forgotten);
            kept = kept.Forgotten(forgotten);
        }
        foreach (string declined in now.Untrusted.Where(f => !from.Untrusted.Contains(f, PathNames.Comparer) && !from.Trusted.Contains(f, PathNames.Comparer)))
        {
            kept = kept.Declined(declined);
        }
        string[] chosen = [.. now.Trusted.Where(f => !from.Trusted.Contains(f, PathNames.Comparer))];
        // A linked build's folder that was refused by itself is trusted by itself; any other with its repository.
        string[] links = [.. chosen.Where(WorkspaceTrust.Refuses)];
        foreach (string link in links)
        {
            WorkspaceTrust.TrustAlone(link);
            kept = kept.WithAlone(link);
        }
        string[] added = [.. chosen.Except(links, PathNames.Comparer).Select(WorkspaceTrust.FolderToTrust)];
        if (added.Length > 0)
        {
            WorkspaceTrust.Trust(added);
            kept = added.Aggregate(kept, (answers, folder) => answers.With(folder));
        }
        return kept;
    }

    /// <summary>Clone Repository: the dialog over this window, and the clone opened once it is made. A clone made outside any
    /// Git repository is trusted as it opens, never asked of, as Passenger trusts one; inside another, only the person
    /// trusts it.</summary>
    public CloneDialog ShowCloneRepository()
    {
        CloneDialog dialog = new(NewProjectAction.DefaultFolder(Session?.Root));
        dialog.Closed += (_, _) =>
        {
            if (dialog.Cloned is { } cloned)
            {
                string canonical = PathNames.Canonical(cloned);
                if (WorkspaceTrust.TrustsAlone(canonical))
                {
                    TrustAndKeep(canonical);
                }
                UnawaitedWork.Observe(OpenWorkspaceInteractiveAsync(cloned));
            }
        };
        UnawaitedWork.Observe(dialog.ShowDialog(this));
        return dialog;
    }

    /// <summary>The folder a root's trust is held by and kept as: the top of its Git repository, else the root itself.</summary>
    public static string TrustKeptFor(string root) => WorkspaceTrust.FolderToTrust(PathNames.Canonical(root));

    /// <summary>The open folder trusted by the person, kept among their answers as the folder its trust is held by (the top
    /// of its Git repository, as <see cref="WorkspaceTrust.Trust"/> trusts), so taking it back in Settings takes it back.</summary>
    private void KeepTrust(string root)
    {
        if (EditorApplication.State is { } state)
        {
            state.Trust.Set(state.Trust.Value.With(TrustKeptFor(root)));
        }
    }

    /// <summary>The folders the person trusted, as kept, trusted as the desktop app starts.</summary>
    public static void TrustKept(StateStore state)
    {
        TrustState answers = state.Trust.Value;
        // One trusted alone (WithAlone) is trusted so again, and not with the repository around it; so is one within a refused one.
        string[] alone = [.. answers.Trusted.Where(f => answers.Alone.Contains(f, PathNames.Comparer) || answers.Untrusted.Any(no => PathNames.IsUnder(f, no)))];
        string[] trusted = [.. answers.Trusted.Except(alone, PathNames.Comparer)];
        if (trusted.Length > 0)
        {
            WorkspaceTrust.Trust(trusted);
        }
        foreach (string folder in alone)
        {
            WorkspaceTrust.TrustAlone(folder);
        }
    }
}
