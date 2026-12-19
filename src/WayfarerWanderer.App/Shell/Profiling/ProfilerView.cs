// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/ProfilerView.cs, MIT (notices/Passenger/LICENSE): the
// profiler's bar, timeline and tabs. Call Tree, Hot Spots (back traces and merged callees), Flame Graph,
// Allocations, GC, Events, Memory and Snapshots. Whatever adds samples up is done off the UI thread on what was asked as it was
// asked, and the newest ask gives up the one still running. A tab is filled as it is first looked at.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>The tabs of the profiler.</summary>
public enum ProfilerPage
{
    CallTree,
    HotSpots,
    FlameGraph,
    Allocations,
    Gc,
    Events,
    Memory,
    Snapshots,
}

/// <summary>A recording under way as the profiler's bar shows it, and why each action on it is not to be had, or null.</summary>
public sealed record LiveRecording(string Target, JvmProfilingPreset Preset, JvmRecordingOwnership Ownership, JvmRecordingState State,
    bool IsReady, Func<TimeSpan> Elapsed, Func<JvmRecordingAction, string?> WhyNot)
{
    /// <summary>The recording as it stands; null once nothing is left to do with it: it ended, and no program it was of runs
    /// that could be stopped here.</summary>
    public static LiveRecording? Of(JvmProfilingSession? session, Func<JvmRecordingAction, string?>? whyNot = null)
    {
        if (session is null || session.State is var state && JvmRecordingLifecycle.IsTerminal(state) && session.WhyNot(JvmRecordingAction.StopProgram) is not null)
        {
            return null;
        }
        return new LiveRecording(session.Target, session.Preset, session.Ownership, state, session.IsReady, () => session.Elapsed, whyNot ?? session.WhyNot);
    }
}

/// <summary>The profiler: open a recording, pick a series, and read it as a call tree, hot spots, a flame graph,
/// allocations, garbage collections, events, or the recordings Wayfarer keeps.</summary>
public sealed class ProfilerView : DockPanel
{
    /// <summary>The most events of one type listed at once.</summary>
    internal const int MostEvents = 500;

    /// <summary>How many of a recording's whole views (a series, with its library and recursion choices) are kept to go
    /// back to, and how many methods' callers and callees.</summary>
    private const int MostViews = 4;

    private const int MostDetails = 32;

    private const string Nothing = "Open a .jfr recording to look at it. Heap dumps (.hprof) open in Memory.";

    private readonly Button open = new() { Content = "Open Snapshot…" };
    private readonly ComboBox metric = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox libraries = new() { Content = "Hide library frames" };
    private readonly CheckBox recursion = new() { Content = "Fold recursion" };
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { StyleClasses.Muted } };
    private readonly TextBlock liveState = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock liveTarget = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button getSnapshot = new() { Content = "Get Snapshot" };
    private readonly Button stopProfiling = new() { Content = "Stop Profiling" };
    private readonly Button stopProgram = new() { Content = "Stop Program" };
    private readonly Button detach = new() { Content = "Detach" };
    private readonly Control liveBar;
    private readonly DispatcherTimer liveTime = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private LiveRecording? live;
    private readonly Timeline timeline = new();
    private readonly ToolTabs.Strip<ProfilerPage> tabs = new();
    private readonly TextBox callFilter = SearchBox.Finding("Filter call tree");
    private readonly CallTreePane callTree = new("Call tree");
    private readonly ListBox hotSpots;
    private readonly CallTreePane backTraces = new("Back traces");
    private readonly CallTreePane merged = new("Merged callees");
    private readonly TextBox flameQuery = SearchBox.Of("Find in flame graph");
    private readonly Button resetZoom = new() { Content = "Reset" };
    private readonly TextBlock flameSummary = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FlameGraph flame = new();
    private readonly ListBox allocations = WordsRow.List("Allocated types");
    private readonly CallTreePane allocationTraces = new("Allocation back traces");
    private readonly TextBlock gcSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Gaps.Normal, Gaps.Small) };
    private readonly ListBox collections = WordsRow.List("Collections");
    private readonly ListBox phases = WordsRow.List("Pause phases");
    private readonly TextBox eventFilter = SearchBox.Of("Find an event");
    private readonly ListBox eventTypes = WordsRow.List("Event types");
    private readonly ListBox eventRows = WordsRow.List("Events");
    private readonly TextBlock eventNotice = new() { Margin = new Thickness(Gaps.Normal, Gaps.Tight), Classes = { StyleClasses.Muted }, IsVisible = false };
    private readonly ListBox snapshots;
    private readonly MemoryView memory = new();
    private readonly TextBlock noSnapshots = new() { Text = "No recordings yet.", Classes = { StyleClasses.Muted }, Margin = new Thickness(Gaps.Normal), IsVisible = false };
    private readonly TextBlock notice = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<ProfilerPage, Control> pages = [];

    private readonly LatestWork viewing = new();
    private readonly LatestWork filtering = new();
    private readonly LatestWork detailing = new();
    private readonly LatestWork listing = new();

    /// <summary>The recording's whole views worked out so far, the newest last.</summary>
    private readonly List<JvmProfileSnapshot> views = [];
    private readonly Dictionary<JvmMethodId, (CallNode Callers, CallNode Callees)> details = [];

    /// <summary>The tabs filled with what is shown.</summary>
    private readonly HashSet<ProfilerPage> filled = [];
    private JvmProfileSnapshot? whole;
    private JvmProfileSnapshot? shown;
    private (long From, long To)? interval;

    /// <summary>Set while the bar's controls are put to what is shown, which is no choice of the person's.</summary>
    private bool applying;

    /// <summary>Set while a list is given its rows.</summary>
    private bool putting;

    /// <summary>Set where leaving the window gave up work that coming back is to do.</summary>
    private bool owed;

    public ProfilerView()
    {
        hotSpots = WordsRow.List("Hot spots", of => Request(of is HotSpot spot ? new ProfileOpenRequest(spot.Method, spot.Location) : default));
        snapshots = WordsRow.List("Snapshots", of => SnapshotChosen?.Invoke(this, ((SnapshotFile)of).Path));
        AutomationProperties.SetName(open, "Open Snapshot…");
        AutomationProperties.SetName(metric, "Metric");
        AutomationProperties.SetName(status, "Profiler status");
        AutomationProperties.SetName(flameSummary, "Chosen frame");
        AutomationProperties.SetName(flame, "Flame graph");
        open.Click += (_, _) => OpenSnapshotRequested?.Invoke(this, EventArgs.Empty);
        metric.SelectionChanged += (_, _) => Asked();
        libraries.IsCheckedChanged += (_, _) => Asked();
        recursion.IsCheckedChanged += (_, _) => Asked();
        tabs.Chosen += (_, page) => ShowPage(page);
        timeline.IntervalSelected += (_, range) =>
        {
            interval = range;
            Update();
        };
        callFilter.TextChanged += (_, _) => FillCallTree();
        flameQuery.TextChanged += (_, _) => flame.Query = flameQuery.Text ?? "";
        resetZoom.Click += (_, _) => flame.Reset();
        flame.Changed += (_, _) => ShowFlameChoice();
        flame.OpenRequested += (_, request) => Request(request);
        foreach (CallTreePane pane in new[] { callTree, backTraces, merged, allocationTraces })
        {
            pane.OpenRequested += (_, request) => Request(request);
        }
        Follow(hotSpots, FillHotDetails);
        Follow(allocations, FillAllocationTraces);
        Follow(collections, FillPhases);
        Follow(eventTypes, FillEventRows);
        eventFilter.TextChanged += (_, _) => FillEvents();
        foreach ((ProfilerPage page, string title, Control content) in new (ProfilerPage, string, Control)[]
        {
            (ProfilerPage.CallTree, "Call Tree", Under(callFilter, callTree.List)),
            (ProfilerPage.HotSpots, "Hot Spots", new PaneSplit(hotSpots,
                new PaneSplit(Titled("Back Traces", backTraces.List), Titled("Merged Callees", merged.List), "*,4,*"), "*,4,*")),
            (ProfilerPage.FlameGraph, "Flame Graph", Under(FlameBar(),
                new ScrollViewer { Content = flame, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled })),
            (ProfilerPage.Allocations, "Allocations", new PaneSplit(allocations, Titled("Back Traces", allocationTraces.List), "*,4,*")),
            (ProfilerPage.Gc, "GC", Under(gcSummary, new PaneSplit(Titled("Collections", collections), Titled("Phases", phases), "*,4,*"))),
            (ProfilerPage.Events, "Events", new PaneSplit(Under(eventFilter, eventTypes), Under(eventNotice, eventRows), "*,4,2*")),
            (ProfilerPage.Memory, "Memory", memory),
            (ProfilerPage.Snapshots, "Snapshots", Under(noSnapshots, snapshots)),
        })
        {
            tabs.Add(page, title);
            pages[page] = content;
        }
        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        body.Children.Add(tabs);
        foreach (Control page in pages.Values.Append(notice))
        {
            Grid.SetRow(page, 1);
            body.Children.Add(page);
        }
        ToolFlow.SetFills(status, new ToolLayout.Fills(160));
        Control bar = ToolBars.Top(new ToolFlow { Spacing = Gaps.Normal, Margin = new Thickness(Gaps.Tight, Gaps.Hair), Children = { open, metric, libraries, recursion, status } });
        liveBar = ToolBars.Top(new ToolFlow { Spacing = Gaps.Normal, Margin = new Thickness(Gaps.Tight, Gaps.Hair), Children = { liveState, getSnapshot, stopProfiling, stopProgram, detach, liveTarget } });
        ToolFlow.SetFills(liveTarget, new ToolLayout.Fills(160));
        AutomationProperties.SetName(liveState, "Recording state");
        AutomationProperties.SetName(liveTarget, "Recorded program");
        foreach ((Button button, JvmRecordingAction action) in LiveButtons)
        {
            ToolTip.SetShowOnDisabled(button, true);
            button.Click += (_, _) => RecordingActionRequested?.Invoke(this, action);
        }
        liveTime.Tick += (_, _) => ShowLiveTime();
        SetDock(timeline, Dock.Top);
        Children.Add(bar);
        Children.Add(liveBar);
        Children.Add(timeline);
        Children.Add(body);
        ShowLive(null);
        Show(null);
    }

    /// <summary>An action on the recording under way was asked for.</summary>
    public event EventHandler<JvmRecordingAction>? RecordingActionRequested;

    public event EventHandler? OpenSnapshotRequested;

    public event EventHandler<ProfileOpenRequest>? OpenMethodRequested;

    public event EventHandler<string>? SnapshotChosen;

    /// <summary>Runs before a view is worked out. A test holds the first one here until a later ask gives it up.</summary>
    internal Func<CancellationToken, Task>? SliceGate { get; set; }

    /// <summary>The Memory page: heaps, which are apart from the recording shown.</summary>
    public MemoryView Memory => memory;

    public ProfilerPage Page { get; private set; } = ProfilerPage.CallTree;

    public JvmProfileSnapshot? Snapshot => shown;

    /// <summary>Done once nothing asked for is on its way.</summary>
    public Task Idle => SettledAsync();

    public string Status => status.Text ?? "";

    public int FlameMatches => flame.MatchCount;

    public CallNode? FocusedFrame => flame.Zoomed;

    internal FlameGraph Flame => flame;

    internal Timeline Chart => timeline;

    internal CallTreePane Calls => callTree;

    internal CallTreePane Callers => backTraces;

    internal CallTreePane Callees => merged;

    internal CallTreePane AllocationCallers => allocationTraces;

    internal void HideLibraries(bool hide) => libraries.IsChecked = hide;

    internal void FoldRecursion(bool fold) => recursion.IsChecked = fold;

    internal void ChooseMetric(ProfileMetricKind kind) => metric.SelectedItem = metric.Items.OfType<MetricChoice>().First(choice => choice.Kind == kind);

    /// <summary>Where saved recordings are listed from. Null when no folder is open. Invoked when the Snapshots tab is shown.</summary>
    public Func<string?>? RecordingsFolder { get; set; }

    /// <summary>Shows a recording from its start to its end, or none. What was being worked out for the last is given up.</summary>
    public void Show(JvmProfileSnapshot? snapshot)
    {
        Replace(snapshot?.Whole);
        if (whole is null)
        {
            ShowNothing(Nothing);
            return;
        }
        applying = true;
        libraries.IsChecked = whole.LibrariesCollapsed;
        recursion.IsChecked = whole.RecursionFolded;
        metric.ItemsSource = whole.Available.Select(series => new MetricChoice(series.Kind)).ToArray();
        metric.SelectedItem = whole.Metric is { } kind ? new MetricChoice(kind) : null;
        applying = false;
        Update();
    }

    /// <summary>The recording under way, in a bar of its own over whatever snapshot is shown; none takes the bar away. Each
    /// action shows as the recording's state allows it: Stop Program for a program started here, Detach for one attached to.</summary>
    public void ShowLive(LiveRecording? recording)
    {
        live = recording;
        liveBar.IsVisible = recording is not null;
        FollowLiveTime();
        if (recording is null)
        {
            return;
        }
        liveState.Text = recording.State switch
        {
            JvmRecordingState.Recording => recording.IsReady ? "Recording" : "Starting",
            JvmRecordingState.Snapshotting => "Writing snapshot",
            JvmRecordingState.StoppingProfiling => "Stopping recording",
            JvmRecordingState.StoppingProgram => "Stopping program",
            JvmRecordingState.Detaching => "Detaching",
            _ => "Recording stopped",
        };
        RefreshRecordingActions();
        stopProgram.IsVisible = recording.Ownership == JvmRecordingOwnership.Launched;
        detach.IsVisible = recording.Ownership == JvmRecordingOwnership.Attached;
        ShowLiveTime();
    }

    internal void RefreshRecordingActions()
    {
        if (live is not { } recording)
        {
            return;
        }
        foreach ((Button button, JvmRecordingAction action) in LiveButtons)
        {
            string? why = recording.WhyNot(action);
            button.IsEnabled = why is null;
            ToolTip.SetTip(button, why);
        }
    }

    internal LiveRecording? Live => live;

    private (Button Button, JvmRecordingAction Action)[] LiveButtons =>
        [(getSnapshot, JvmRecordingAction.GetSnapshot), (stopProfiling, JvmRecordingAction.StopProfiling), (stopProgram, JvmRecordingAction.StopProgram), (detach, JvmRecordingAction.Detach)];

    private void ShowLiveTime()
    {
        if (live is { } recording)
        {
            TimeSpan time = recording.Elapsed();
            string elapsed = time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
            liveTarget.Text = $"{elapsed}  ·  {recording.Target}  ·  {JvmProfilingPresets.Label(recording.Preset)}";
            ToolTip.SetTip(liveTarget, liveTarget.Text);
        }
    }

    /// <summary>The time is counted only while there is one to count and the window is seen.</summary>
    private void FollowLiveTime() =>
        liveTime.IsEnabled = live is { } recording && !JvmRecordingLifecycle.IsTerminal(recording.State) && this.IsAttachedToVisualTree();

    /// <summary>Says why no recording is shown, in the place of one.</summary>
    public void ShowMessage(string message)
    {
        Replace(null);
        ShowNothing(message);
    }

    /// <summary>Says what is being done, the recording shown left as it is.</summary>
    public void ShowProgress(string message)
    {
        Say(message);
        notice.Text = message;
    }

    public void ShowPage(ProfilerPage page)
    {
        Page = page;
        tabs.Choice = page;
        foreach ((ProfilerPage key, Control view) in pages)
        {
            view.IsVisible = key == page && (shown is not null || !OfRecording(page));
        }
        notice.IsVisible = shown is null && OfRecording(page);
        // The recording's own controls say nothing of a heap.
        bool heap = page == ProfilerPage.Memory;
        timeline.IsVisible = !heap;
        metric.IsVisible = !heap && whole is { Available.Count: > 0 };
        libraries.IsVisible = recursion.IsVisible = !heap;
        if (page == ProfilerPage.Snapshots)
        {
            FillSnapshots();
        }
        else
        {
            Fill(page);
        }
    }

    /// <summary>Whether a tab shows the recording open, rather than heaps or the recordings there are.</summary>
    private static bool OfRecording(ProfilerPage page) => page is not (ProfilerPage.Memory or ProfilerPage.Snapshots);

    /// <summary>Shows an interval, in milliseconds from the recording's start.</summary>
    public void SelectInterval(long fromMs, long toMs) => timeline.SelectInterval(fromMs, toMs);

    public void ClearInterval() => timeline.ClearInterval();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        liveTime.Stop();
        bool gaveUp = viewing.Cancel();
        gaveUp |= filtering.Cancel();
        gaveUp |= detailing.Cancel();
        gaveUp |= listing.Cancel();
        owed |= gaveUp;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FollowLiveTime();
        ShowLiveTime();
        if (owed)
        {
            owed = false;
            filled.Clear();
            Update();
        }
    }

    private async Task SettledAsync()
    {
        while (Array.Find([viewing, filtering, detailing, listing], work => !work.Idle.IsCompleted) is { } busy)
        {
            await busy.Idle;
        }
        await memory.Idle;
    }

    /// <summary>Takes another recording, or none, in place of the one there was, with nothing of that one left to come.</summary>
    private void Replace(JvmProfileSnapshot? recording)
    {
        viewing.Cancel();
        filtering.Cancel();
        detailing.Cancel();
        owed = false;
        whole = recording;
        interval = null;
        views.Clear();
        if (recording is not null)
        {
            views.Add(recording);
        }
    }

    private void ShowNothing(string why)
    {
        shown = null;
        details.Clear();
        filled.Clear();
        notice.Text = why;
        Say(why);
        timeline.Show(null);
        flame.Show(null, flame.Kind);
        ShowPage(Page);
    }

    private void Say(string words)
    {
        status.Text = words;
        ToolTip.SetTip(status, words);
    }

    /// <summary>The bar's controls were changed, by the person or for them.</summary>
    private void Asked()
    {
        if (!applying)
        {
            Update();
        }
    }

    /// <summary>Works out what the bar and the timeline ask for and shows it: at once where it was worked out before, else
    /// off the UI thread, from what is asked now. The newest ask is the one shown.</summary>
    private void Update()
    {
        viewing.Cancel();
        if (whole is not { } recording)
        {
            return;
        }
        ProfileMetricKind? kind = metric.SelectedItem is MetricChoice choice ? choice.Kind : recording.Metric;
        bool collapse = libraries.IsChecked == true;
        bool fold = recursion.IsChecked == true;
        (long From, long To)? range = interval;
        JvmProfileSnapshot? known = views.Find(view => view.Metric == kind && view.LibrariesCollapsed == collapse && view.RecursionFolded == fold);
        if (known is not null && range is null)
        {
            Publish((known, known));
            return;
        }
        Func<CancellationToken, Task>? gate = SliceGate;
        IdeErrors.Observe(viewing.Start(async cancel =>
        {
            if (gate is not null)
            {
                await gate(cancel);
            }
            return await Task.Run(() =>
            {
                JvmProfileSnapshot full = known ?? recording.View(kind, collapse, fold, cancel);
                return (full, range is { } cut ? full.WithinNanos(cut.From, cut.To, cancel) : full);
            }, cancel);
        }, Publish));
    }

    private void Publish((JvmProfileSnapshot Full, JvmProfileSnapshot Shown) view)
    {
        views.Remove(view.Full);
        views.Add(view.Full);
        if (views.Count > MostViews)
        {
            views.RemoveAt(0);
        }
        filtering.Cancel();
        detailing.Cancel();
        details.Clear();
        filled.Clear();
        shown = view.Shown;
        Say(StatusOf(view.Shown));
        timeline.Show(view.Full, interval);
        flame.Show(shown.CallTree, shown.Metric ?? ProfileMetricKind.ExecutionSamples, shown.TreeDepth);
        ShowPage(Page);
    }

    /// <summary>What the bar says of a recording: its file, then whatever makes its numbers less than whole.</summary>
    private static string StatusOf(JvmProfileSnapshot view)
    {
        List<string> said = [Path.GetFileName(view.Path)];
        if (view.CpuSamplingPeriods is { } periods && view.Metric == ProfileMetricKind.CpuTimeSamples)
        {
            (string shortest, string longest) = (PeriodText(periods.Shortest), PeriodText(periods.Longest));
            said.Add(shortest == longest ? $"Sampled every {shortest}." : $"Sampled every {shortest} to {longest}.");
        }
        if (view.Available.Any(series => series.Kind == ProfileMetricKind.AllocatedBytes && series.Quality.IsEstimated))
        {
            said.Add("Allocation sizes are estimates.");
        }
        if (view.Truncated)
        {
            said.Add("This recording was cut off. What was read is shown.");
        }
        if (view.DroppedFrames > 0 || view.DroppedStacks > 0 || view.DroppedSamples > 0
            || view.DroppedEvents > 0 || view.DroppedStrings > 0 || view.NodesTruncated)
        {
            said.Add("Some of this recording was left out because it is past the profiler's limit.");
        }
        if (view.Series is { Quality: var quality })
        {
            if (quality.LostCount > 0)
            {
                said.Add($"The recorder lost {SamplesText(quality.LostCount)}.");
            }
            if (quality.FailedCount > 0)
            {
                said.Add($"{SamplesText(quality.FailedCount)} failed to read a stack.");
            }
            if (quality.BiasedCount > 0)
            {
                said.Add($"{SamplesText(quality.BiasedCount)} biased toward a safepoint.");
            }
        }
        return string.Join("  ", said);

        static string PeriodText(TimeSpan period) => MetricText.Time(period.Ticks * TimeSpan.NanosecondsPerTick);

        static string SamplesText(long count) => count == 1 ? "1 sample" : Numbers.Said(count) + " samples";
    }

    /// <summary>Fills a tab with what is shown, the first time it is looked at.</summary>
    private void Fill(ProfilerPage page)
    {
        if (shown is null || !filled.Add(page))
        {
            return;
        }
        switch (page)
        {
            case ProfilerPage.CallTree:
                FillCallTree();
                break;
            case ProfilerPage.HotSpots:
                FillHotSpots();
                break;
            case ProfilerPage.Allocations:
                FillAllocations();
                break;
            case ProfilerPage.Gc:
                FillGc();
                break;
            case ProfilerPage.Events:
                FillEvents();
                break;
        }
    }

    private void FillCallTree()
    {
        filtering.Cancel();
        if (shown is not { } view)
        {
            return;
        }
        ProfileMetricKind kind = view.Metric ?? ProfileMetricKind.ExecutionSamples;
        string filter = callFilter.Text ?? "";
        if (filter.Length == 0)
        {
            callTree.Show(view.CallTree, kind, view.Weight);
            return;
        }
        IdeErrors.Observe(filtering.Start(cancel => Task.Run(() => Matching(view.CallTree, filter, cancel), cancel),
            kept => callTree.Show(view.CallTree, kind, view.Weight, kept)));
    }

    /// <summary>The nodes of a tree whose names hold some words, with all they are called from.</summary>
    private static HashSet<CallNode> Matching(CallNode tree, string words, CancellationToken cancel)
    {
        HashSet<CallNode> kept = new(ReferenceEqualityComparer.Instance);
        Stack<CallNode> left = new();
        left.Push(tree);
        while (left.TryPop(out CallNode? node))
        {
            cancel.ThrowIfCancellationRequested();
            if (node.Name.Contains(words, StringComparison.OrdinalIgnoreCase))
            {
                for (CallNode? at = node; at is not null && kept.Add(at); at = at.Parent)
                {
                }
            }
            foreach (CallNode child in node.Ordered)
            {
                left.Push(child);
            }
        }
        return kept;
    }

    private void FillHotSpots()
    {
        JvmProfileSnapshot view = shown!;
        ProfileMetricKind kind = view.Metric ?? ProfileMetricKind.ExecutionSamples;
        JvmMethodId? chosen = Chosen<HotSpot>(hotSpots)?.Method;
        Put(hotSpots, view.HotSpots.Select(spot => new WordsRow(spot, () => spot.Name,
            () => MetricText.Weight(kind, spot.Self, view.Weight) + " self, " + MetricText.Weight(kind, spot.Total, view.Weight) + " total")),
            of => ((HotSpot)of).Method == chosen);
        FillHotDetails();
    }

    private void FillHotDetails()
    {
        detailing.Cancel();
        if (shown is not { } view || Chosen<HotSpot>(hotSpots) is not { } spot)
        {
            backTraces.Show(null, default, 0);
            merged.Show(null, default, 0);
            return;
        }
        if (details.TryGetValue(spot.Method, out (CallNode Callers, CallNode Callees) known))
        {
            ShowDetails(known);
            return;
        }
        IdeErrors.Observe(detailing.Start(cancel => Task.Run(() => (view.BackTraces(spot.Method, cancel), view.MergedCallees(spot.Method, cancel)), cancel), found =>
        {
            if (details.Count >= MostDetails)
            {
                details.Clear();
            }
            details[spot.Method] = found;
            ShowDetails(found);
        }));

        void ShowDetails((CallNode Callers, CallNode Callees) found)
        {
            ProfileMetricKind kind = view.Metric ?? ProfileMetricKind.ExecutionSamples;
            backTraces.Show(found.Callers, kind, view.Weight);
            merged.Show(found.Callees, kind, view.Weight);
        }
    }

    private void FillAllocations()
    {
        JvmProfileSnapshot view = shown!;
        string? chosen = Chosen<AllocationTypeSummary>(allocations)?.TypeName;
        Put(allocations, view.Allocations.Select(row => new WordsRow(row, () => row.TypeName,
            () => MetricText.Weight(ProfileMetricKind.AllocatedBytes, row.Bytes, view.AllocatedBytes))),
            of => ((AllocationTypeSummary)of).TypeName == chosen);
        FillAllocationTraces();
    }

    private void FillAllocationTraces()
    {
        AllocationTypeSummary? type = Chosen<AllocationTypeSummary>(allocations);
        allocationTraces.Show(type?.BackTraces, ProfileMetricKind.AllocatedBytes, type?.Bytes ?? 0);
    }

    private void FillGc()
    {
        GcSummary gc = shown!.Gc;
        gcSummary.Text = gc.Collections.Count == 0 ? "No collections"
            : (gc.Collections.Count == 1 ? "1 collection" : Numbers.Said(gc.Collections.Count) + " collections")
                + ", pauses " + MetricText.Time(gc.PausedNs) + ", collector time " + MetricText.Time(gc.CollectorNs);
        GcId? chosen = ChosenCollection();
        Put(collections, gc.Collections.Select(collection => new WordsRow(collection,
            () => collection.Id.Value.ToString(CultureInfo.InvariantCulture) + "  " + collection.Collector + "  " + collection.Cause,
            () => "pause " + MetricText.Time(collection.SumOfPausesNs) + "  duration " + MetricText.Time(collection.CollectorDurationNs)
                + "  before " + SizeText(collection.HeapBeforeBytes) + "  after " + SizeText(collection.HeapAfterBytes))),
            of => ((GcCollection)of).Id == chosen);
        FillPhases();

        static string SizeText(long? bytes) => bytes is { } known ? Sizes.Said(known) : "—";
    }

    private void FillPhases()
    {
        GcId? id = ChosenCollection();
        Put(phases, (shown?.Gc.Pauses ?? []).Where(pause => id is null || pause.GcId == id)
            .Select(pause => new WordsRow(pause, () => pause.Name, () => MetricText.Time(pause.DurationNs))), null);
    }

    private void FillEvents()
    {
        string filter = eventFilter.Text ?? "";
        string? chosen = Chosen<JfrEventTypeSummary>(eventTypes)?.Type;
        Put(eventTypes, (shown?.Events ?? [])
            .Where(type => type.Type.Contains(filter, StringComparison.OrdinalIgnoreCase) || type.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(type => new WordsRow(type, () => type.Label, () => Numbers.Said(type.Count), type.Type)),
            of => ((JfrEventTypeSummary)of).Type == chosen);
        FillEventRows();
    }

    private void FillEventRows()
    {
        JfrEventTypeSummary? type = Chosen<JfrEventTypeSummary>(eventTypes);
        IReadOnlyList<JfrEventEntry> rows = type?.Rows ?? [];
        int listed = Math.Min(rows.Count, MostEvents);
        long all = Math.Max(type?.Count ?? 0, rows.Count);
        eventNotice.Text = $"Showing {Numbers.Said(listed)} of {Numbers.Said(all)} events";
        eventNotice.IsVisible = all > listed;
        Put(eventRows, rows.Take(listed).Select(row => new WordsRow(row, () => MetricText.Time(row.TimestampNanos) + "  " + MetricText.Time(row.DurationNs), () => row.Fields)), null);
    }

    private void FillSnapshots()
    {
        string? folder = RecordingsFolder?.Invoke();
        IdeErrors.Observe(listing.Start(cancel => Task.Run(() => folder is null ? [] : Snapshots.List(folder), cancel), files =>
        {
            noSnapshots.IsVisible = files.Count == 0;
            Put(snapshots, files.Select(file => new WordsRow(file, () => file.Name,
                () => file.Written.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) + "  " + Sizes.Said(file.Bytes), file.Path)), null);
        }));
    }

    private void ShowFlameChoice()
    {
        flameSummary.Text = flame.Summary(flame.Selected);
        ToolTip.SetTip(flameSummary, flameSummary.Text);
        resetZoom.IsEnabled = !ReferenceEquals(flame.Zoomed, flame.Root);
    }

    private void Request(ProfileOpenRequest request)
    {
        if (request.Method is not null || request.Location is not null)
        {
            OpenMethodRequested?.Invoke(this, request);
        }
    }

    private GcId? ChosenCollection() => collections.SelectedItem is WordsRow { Of: GcCollection collection } ? collection.Id : null;

    private static T? Chosen<T>(ListBox list)
        where T : class => (list.SelectedItem as WordsRow)?.Of as T;

    /// <summary>Fills what stands beside a list for the row the person chooses in it.</summary>
    private void Follow(ListBox list, Action fill) => list.SelectionChanged += (_, _) =>
    {
        if (!putting)
        {
            fill();
        }
    };

    /// <summary>Gives a list its rows and chooses one: the one that was chosen, where it is still there, else the first.
    /// What stands beside the list is its caller's to fill.</summary>
    private void Put(ListBox list, IEnumerable<WordsRow> rows, Func<object, bool>? was)
    {
        WordsRow[] made = [.. rows];
        putting = true;
        list.ItemsSource = made;
        list.SelectedIndex = made.Length == 0 ? -1 : Math.Max(0, was is null ? 0 : Array.FindIndex(made, row => was(row.Of)));
        putting = false;
    }

    private DockPanel FlameBar()
    {
        flameQuery.Width = 260;
        DockPanel bar = new() { Margin = new Thickness(Gaps.Tight), HorizontalSpacing = Gaps.Normal };
        bar.Children.Add(flameQuery);
        bar.Children.Add(resetZoom);
        bar.Children.Add(flameSummary);
        return bar;
    }

    /// <summary>A control with another filling what is left under it.</summary>
    private static DockPanel Under(Control top, Control rest)
    {
        SetDock(top, Dock.Top);
        return new DockPanel { Children = { top, rest } };
    }

    private static DockPanel Titled(string title, Control rest) =>
        Under(new TextBlock { Text = title, Margin = new Thickness(Gaps.Normal, Gaps.Tight), Classes = { StyleClasses.PaneTitle } }, rest);

    /// <summary>A series as the bar's drop-down names it.</summary>
    private sealed record MetricChoice(ProfileMetricKind Kind)
    {
        public override string ToString() => MetricText.Name(Kind);
    }
}
