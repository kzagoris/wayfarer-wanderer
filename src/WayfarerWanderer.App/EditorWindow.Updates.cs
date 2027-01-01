// The update watch, after Passenger 494009d7 src/Passenger.App/MainWindow.Updates.cs, MIT (notices/Passenger/LICENSE).
// Taken from 914d39e52 (#2797, #2804, #2785): Restart to Update answers its click at once (the notice greyed and turning
// in every window, its stage said, asked again refused); the watch moves to a window left open as the watching one closes;
// a copy that cannot update itself (a Mac copy translocated or read-only) says why in its notice.
// Taken from 929484b25 (#3299): manifest-first checks with GitHub API ETag and rate-limit wait persisted in UpdatesState.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    private static Updater? installer;
    private static TaskCompletionSource? checkFinished;
    private static bool checking => checkFinished is not null;
    private static CancellationTokenSource? active;
    private static bool restart;
    private static FileStream? updateLock;
    /// <summary>Canceled as the last window closes, for good: the process goes with it, but for a test's (<see cref="ForgetUpdates"/>).</summary>
    private static CancellationTokenSource Ending = new();

    private static bool confirmingRestart;
    private static LatestRelease? available;
    /// <summary>The version being downloaded, with how far it got; null while none is.</summary>
    private static string? downloading;
    private static int downloadPercent;
    private static bool maintenanceDue = true;
    private static Action? stopWatching;

    /// <summary>The version Restart to Update is installing, from its click until Wayfarer has closed or a window kept open
    /// gave it up; null while none is under way.</summary>
    private static string? restartingTo;

    /// <summary>The window watching for updates, whose status line says what a check comes to; the watch moves to a window
    /// left open as it closes (<see cref="HandUpdatesOn"/>).</summary>
    private static EditorWindow? watching;

    /// <summary>What a copy that never installs a release itself says of a newer one, linking its download or its page: a
    /// portable copy's, a package manager's, or a Mac copy's that would update itself once moved; null for any other.</summary>
    internal static UpdatedElsewhere? UpdatesElsewhere { get; set; }

    /// <summary>Where update checks ask: <see cref="ReleaseFeed.Default"/> unless a test supplies a stand-in.</summary>
    internal static ReleaseFeed? UpdateFeed { get; set; }

    /// <summary>Clock used for update rate-limit waits and schedules: system time unless a test supplies a fake clock.</summary>
    internal static TimeProvider UpdateClock { get; set; } = TimeProvider.System;

    /// <summary>State store used by update checks: <see cref="EditorApplication.State"/> unless a test supplies its own.</summary>
    internal static Shell.State.StateStore? UpdateState { get; set; }

    /// <summary>The updater of this copy, null where it cannot update itself: a test's stand-in where it gives one.</summary>
    internal static Updater? Installer
    {
        get => installer;
        set => installer = value;
    }

    /// <summary>The newer release found, null for none.</summary>
    internal static LatestRelease? Available
    {
        get => available;
        set
        {
            available = value;
            RefreshUpdateButtons();
        }
    }

    /// <summary>The window watching for updates now, null before any watches.</summary>
    public static EditorWindow? UpdatesWatcher => watching;

    /// <summary>The update notice in the status bar: shown, its words, whether a click answers, and whether it turns.</summary>
    public (bool Shown, string? Text, string? Version, bool Enabled, bool Turning) UpdateNotice =>
        (updateButton.IsVisible, updateText.Text, updateVersion.Text, updateButton.IsEnabled, updateWorking.IsVisible);

    /// <summary>The update notice's tip: what a click on it does, and why a copy that cannot update itself does not.</summary>
    public string? UpdateNoticeTip => ToolTip.GetTip(updateButton) as string;

    /// <summary>Forgets the watch and what it found, for the next test: the updater, the release, the watching window.</summary>
    internal static void ForgetUpdates()
    {
        stopWatching?.Invoke();
        stopWatching = null;
        installer = null;
        available = null;
        watching = null;
        restartingTo = null;
        restart = false;
        maintenanceDue = true;
        UpdatesElsewhere = null;
        UpdateFeed = null;
        UpdateClock = TimeProvider.System;
        UpdateState = null;
        // A window closed as the last one, with the person's state open, ended every check there will be in the process.
        if (Ending.IsCancellationRequested) Ending = new CancellationTokenSource();
    }

    /// <summary>The window a check's words land in: the one asked in for Help › Check for Updates while it is open, else the
    /// watching one.</summary>
    private EditorWindow Reporter(bool automatic) => !automatic && IsVisible && !closing ? this : Watcher;

    /// <summary>The window whose status line says what the watch comes to: the watching one while it is open, else this.</summary>
    private EditorWindow Watcher => watching is { IsVisible: true, closing: false } open ? open : this;

    internal void WatchUpdates(string root)
    {
        WatchUpdates(root, Updater.OfThisCopy(root, out _, out UpdatedElsewhere? elsewhere));
        UpdatesElsewhere = elsewhere;
    }

    /// <summary>Watches for updates with <paramref name="updater"/> installing them (null where this copy cannot), this
    /// window the watching one.</summary>
    internal void WatchUpdates(string root, Updater? updater)
    {
        installer = updater;
        watching = this;
        if (installer is not null)
            installer.BeforeRestart = ReleaseUpdateLock;
        DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
        timer.Tick += (_, _) =>
        {
            if (Windows.FirstOrDefault(window => window.IsVisible) is { } window)
                IdeErrors.Observe(window.CheckUpdatesAsync(automatic: true));
        };
        var settings = SettingsKept;
        void SettingsChanged(object? sender, Shell.Settings.SettingsChange change)
        {
            if (change.Before.CheckForUpdates == change.After.CheckForUpdates) return;
            maintenanceDue = true;
            active?.Cancel();
            if (!checking)
                IdeErrors.Observe((Windows.FirstOrDefault(window => window.IsVisible) ?? this).CheckUpdatesAsync(automatic: true, force: true));
        }
        settings.Changed += SettingsChanged;
        stopWatching = () =>
        {
            timer.Stop();
            settings.Changed -= SettingsChanged;
        };
        timer.Start();
        Opened += (_, _) => IdeErrors.Observe(CheckUpdatesAsync(automatic: true, force: true));
    }

    /// <summary>The watching window closing, the watch moves to a window left open, in a quit too, with all it holds (the
    /// release found, a download under way, which lands there, the update made ready): its notice shown there, and a Restart
    /// to Update a window kept open gave up offered again there.</summary>
    private void HandUpdatesOn()
    {
        if (watching != this)
        {
            return;
        }
        watching = Windows.FirstOrDefault(window => window != this && window.IsVisible && !window.closing);
        if (watching is { } next)
        {
            IdeErrors.Write($"Updates: the watch moved to the window on {next.Title}");
            next.RefreshUpdateButton();
        }
    }

    internal async Task CheckUpdatesAsync(bool automatic, bool force = false)
    {
        if ((UpdateState ?? EditorApplication.State) is not { } state || Ending.IsCancellationRequested)
            return;
        var schedule = new UpdateSchedule(state.Root);
        if (checking)
        {
            if (!automatic) Reporter(automatic).StatusText = "An update check is already running.";
            return;
        }
        TimeProvider clock = UpdateClock;
        bool enabled = SettingsKept.Value.CheckForUpdates;
        bool due = !automatic || enabled && (force || schedule.IsDue(clock.GetUtcNow().UtcDateTime));
        if (!due && !maintenanceDue) return;
        if (!automatic) Reporter(automatic).StatusText = "Checking for updates…";
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checkFinished = finished;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(Ending.Token);
        active = operation;
        CancellationToken cancel = operation.Token;
        try
        {
            Directory.CreateDirectory(state.Root);
            // Separate settings profiles can still update the same installation.
            string lockFolder = installer is null ? state.Root : UserTemporary.Own(UserTemporary.Of(installer.Installed, "wayfarer-update"));
            try
            {
                updateLock ??= new FileStream(Path.Combine(lockFolder, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when (Shell.State.StateFile.HeldElsewhere(error))
            {
                if (!automatic) Reporter(automatic).StatusText = "Another Wayfarer instance is managing updates.";
                return;
            }
            if (maintenanceDue)
            {
                maintenanceDue = false;
                if (installer is not null)
                {
                    if (enabled) await Task.Run(installer.TidyAsync);
                    else await Task.Run(installer.DiscardAsync);
                }
                if (!enabled) available = null;
                string receipt = Path.Combine(state.Root, "installing-version");
                if (File.Exists(receipt))
                {
                    string expected = await File.ReadAllTextAsync(receipt, cancel);
                    // Why it did not, in the installer's own words where it kept them (Velopack's log on Windows).
                    string? why = expected == OwnVersion.Shown || installer is not { } updater ? null
                        : await Task.Run(() => updater.WhyNotInstalled(expected), cancel);
                    string said = expected == OwnVersion.Shown ? $"Wayfarer Wanderer was updated to {expected}."
                        : $"Update to {expected} did not finish{(why is null ? string.Empty : $": {why}")}. Running version {OwnVersion.Shown}.";
                    Watcher.StatusText = said;
                    IdeErrors.Write(said);
                    File.Delete(receipt);
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (!due) return;
            ReleaseFeed feed = UpdateFeed ?? ReleaseFeed.Default;
            GitHubListing kept = state.Updates.Value.GitHub ?? GitHubListing.None;
            ReleaseCheck check = await BackgroundWork.Run(() => Releases.AskAsync(feed, OwnVersion.Shown, kept, clock, cancel));
            cancel.ThrowIfCancellationRequested();
            if (check.Kept != kept)
            {
                state.Updates.Set(state.Updates.Value with { GitHub = check.Kept });
            }
            ReleaseAnswer answer = check.Answer;
            bool answered = answer is not ReleaseAnswer.Failed;
            if (answer is ReleaseAnswer.Newer offered) available = offered.Release;
            else if (answer is ReleaseAnswer.Current && installer?.Ready is null) available = null;
            string logLine = answer.Said;
            string message = answer is ReleaseAnswer.Failed failed ? $"Could not check for updates: {failed.Reason}" : answer.Said;
            // A portable copy, or a package manager's, says what puts the release in its place.
            if (answer is ReleaseAnswer.Newer && installer is null && UpdatesElsewhere is { } leftElsewhere)
            {
                message += $" {leftElsewhere.Why}";
                logLine = message;
            }
            else if (answer is ReleaseAnswer.Newer newer && installer is not null && (!automatic || SettingsKept.Value.CheckForUpdates))
            {
                if (installer.Ready == newer.Release.Version)
                {
                    message = ReadyMessage(newer.Release);
                    logLine = message;
                }
                else if (await installer.ElsewhereAsync(cancel) is { } elsewhere)
                {
                    message += $" {elsewhere.Why}";
                    logLine = message;
                }
                else
                {
                    // The download's progress in the update widget, where the restart it ends in appears.
                    bool reporting = true;
                    var progress = new Progress<int>(percent =>
                    {
                        if (reporting && !cancel.IsCancellationRequested)
                        {
                            downloadPercent = percent;
                            RefreshUpdateButtons();
                        }
                    });
                    downloading = newer.Release.Version;
                    downloadPercent = 0;
                    RefreshUpdateButtons();
                    try
                    {
                        UpdateOutcome outcome = await installer.DownloadAsync(newer.Release, ((IProgress<int>)progress).Report, cancel);
                        answered = outcome is not UpdateOutcome.Failed;
                        message = outcome is UpdateOutcome.Ready ? ReadyMessage(newer.Release) : outcome.Said;
                        logLine = message;
                    }
                    finally
                    {
                        reporting = false;
                        downloading = null;
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            await schedule.RecordAsync(answered, cancel);
            IdeErrors.Write(logLine);
            // A release ready to install is the update widget's to show: the status line says so only when asked.
            if (!automatic || answer is ReleaseAnswer.Newer && installer?.Ready is null)
                Reporter(automatic).StatusText = message;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write(error.Message);
            if (!automatic) Reporter(automatic).StatusText = error.Message;
        }
        finally
        {
            active = null;
            checkFinished = null;
            finished.SetResult();
            RefreshUpdateButtons();
            if (installer?.Ready is null)
            {
                ReleaseUpdateLock();
            }
            if (maintenanceDue && cancel.IsCancellationRequested && !Ending.IsCancellationRequested)
                IdeErrors.Observe(Watcher.CheckUpdatesAsync(automatic: true, force: true));
        }
    }

    private static string ReadyMessage(LatestRelease release)
    {
        return $"{(release.SecurityUpdate ? "Security update" : "Version")} {release.Version} is ready. Choose Help → Restart to Update, or close Wayfarer to install.";
    }

    private static void RefreshUpdateButtons()
    {
        foreach (var window in Windows) window.RefreshUpdateButton();
    }

    /// <summary>The update widget, first of the status bar's right-hand group: the download's progress in muted words, then
    /// the restart as the accent's pill (the whole sentence on hover), greyed and turning from its click until Wayfarer has
    /// closed, or the release's page (this system's download where moving the copy would let it update itself) where this
    /// copy cannot install it, saying why.</summary>
    private void RefreshUpdateButton()
    {
        updateButton.IsVisible = available is not null || downloading is not null || restartingTo is not null;
        bool security = available?.SecurityUpdate == true;
        bool ready = installer?.Ready is not null;
        updateButton.Classes.Set(ShellClasses.UpdateReady, ready);
        updateIcon.IsVisible = restartingTo is null;
        updateWorking.IsVisible = restartingTo is not null;
        if (restartingTo is { } restarting)
        {
            updateIcon.Bind(PathIcon.DataProperty, updateIcon.GetResourceObservable(IconKeys.Rerun));
            updateText.Text = "Restarting to update";
            updateVersion.Text = restarting;
            ToolButtons.Grey(updateButton, $"Wayfarer is closing to install version {restarting}, then starts again");
            ToolTip.SetShowOnDisabled(updateButton, true);
            return;
        }
        updateButton.IsEnabled = true;
        if (ready)
        {
            string version = installer!.Ready!;
            updateIcon.Bind(PathIcon.DataProperty, updateIcon.GetResourceObservable(IconKeys.Rerun));
            updateText.Text = security ? "Restart for security update" : "Restart to update";
            updateVersion.Text = version;
            ToolTip.SetTip(updateButton, $"{(security ? "Security update" : "Version")} {version} is ready. Click to restart now, or close Wayfarer to install.");
        }
        else if (downloading is { } version)
        {
            updateIcon.Bind(PathIcon.DataProperty, updateIcon.GetResourceObservable(IconKeys.Update));
            updateText.Text = $"Downloading {version}";
            updateVersion.Text = $"{downloadPercent}%";
            ToolTip.SetTip(updateButton, $"Downloading {(security ? "security update" : "version")} {version}. Click to view the release.");
        }
        else
        {
            updateIcon.Bind(PathIcon.DataProperty, updateIcon.GetResourceObservable(IconKeys.Update));
            bool download = UpdatesElsewhere is { Download: true } && available?.Asset is not null;
            updateText.Text = download ? $"Download {(security ? "security release" : "release")}" : $"View {(security ? "security release" : "release")}";
            updateVersion.Text = available?.Version;
            string isOut = $"{(security ? "Security update" : "Version")} {available?.Version} is out.";
            ToolTip.SetTip(updateButton, UpdatesElsewhere is { } elsewhere
                ? $"{isOut} {elsewhere.Why} Click to open its {(download ? "download" : "release page")}."
                : $"{isOut} Click to open its release page.");
        }
    }

    private async Task OpenUpdateNoticeAsync()
    {
        if (installer?.Ready is not null) await RestartToUpdateAsync();
        else if (available is { } offered) await Launcher.LaunchUriAsync(UpdatesElsewhere is { Download: true } ? offered.Link : offered.Page);
    }

    /// <summary>Why Restart to Update does nothing now: the stage of one under way, or no update ready.</summary>
    private static string? WhyNotRestart() =>
        restartingTo is { } version ? $"Restarting to update to version {version}: Wayfarer is closing to install it"
        : installer?.Ready is null ? "No update is ready to install"
        : null;

    /// <summary>Quits Wayfarer, every window closing, to install the update and start it, as the person chose, answered at
    /// once: the notice greyed and turning in every window and the stage said here, drawn before any of the close's work
    /// (the look for other programs running from the install, off the window's thread, comes after the frame). Another
    /// Wayfarer running from the install holds it back, said. Every window's unsaved files are asked about before the first
    /// closes, and one Cancel gives the restart up. A window whose close waits (its session ending) is said; one
    /// kept open puts the notice back, saying why, and the update installs as Wayfarer next ends, starting nothing.</summary>
    private async Task RestartToUpdateAsync()
    {
        if (installer?.Ready is not { } version || confirmingRestart || restartingTo is not null || askingQuit is not null) return;
        confirmingRestart = true;
        bool underWay = false;
        try
        {
            if (ConfirmsQuit && !await ConfirmedAsync(quits: true)) return;
            if (installer?.Ready != version) return;
            restartingTo = version;
            RefreshUpdateButtons();
            string stage = $"Saving and closing to install version {version}…";
            StatusText = stage;
            // The notice and the stage drawn before anything holds the window's thread.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Updater updater = installer!;
            IReadOnlyList<int> others = await Task.Run(updater.BlockingProcesses);
            if (others.Count != 0)
            {
                StatusText = $"Version {version} waits for the other Wayfarer processes running from its install to close ({string.Join(", ", others)}).";
                return;
            }
            // Every window's unsaved files asked about while all still stand: past here a window left visible is taken as
            // one that refused.
            do
            {
                if (!await EveryWindowMayCloseAsync(new UnsavedLeave($"before installing version {version}", $"version {version} was not installed")))
                {
                    // A save refused is said already, in its own window.
                    if (StatusText == stage) StatusText = $"Did not restart to update to version {version}.";
                    return;
                }
            }
            while (AnyLeaveWaits);
            if (installer?.Ready != version)
            {
                return;
            }
            restart = true;
            updater.HoldRelays();
            underWay = true;
            Quit();
            if (Windows.FirstOrDefault(window => window.IsVisible && !window.closing) is { } kept)
            {
                // A window kept open keeps the update for the next end, which starts nothing.
                restart = false;
                underWay = false;
                updater.LetRelaysGo();
                restartingTo = null;
                RefreshUpdateButtons();
                kept.StatusText = $"Did not restart to update to version {version}: the window {kept.Title} stayed open.";
                return;
            }
            if (Windows.FirstOrDefault(window => window.IsVisible) is { } waiting)
            {
                waiting.StatusText = $"Waiting for the window {waiting.Title} to close, to install version {version}.";
            }
        }
        finally
        {
            confirmingRestart = false;
            QuitGivenUp();
            if (!underWay && restartingTo is not null)
            {
                restartingTo = null;
                RefreshUpdateButtons();
            }
        }
    }

    private static Task FinishUpdateCheck()
    {
        if (EditorApplication.State is null) return Task.CompletedTask;
        Ending.Cancel();
        return checkFinished?.Task ?? Task.CompletedTask;
    }

    internal static void InstallUpdate(bool enabled)
    {
        stopWatching?.Invoke();
        Ending.Cancel();
        if (enabled && installer is not null && EditorApplication.State is { } state)
        {
            if (installer.Ready is { } version)
            {
                try { File.WriteAllText(Path.Combine(state.Root, "installing-version"), version); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { IdeErrors.Write(error.Message); }
            }
            installer.Install(restart);
        }
        ReleaseUpdateLock();
    }

    private static void ReleaseUpdateLock()
    {
        updateLock?.Dispose();
        updateLock = null;
    }
}
