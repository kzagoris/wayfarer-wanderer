// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/ProfilerView.cs, MIT (notices/Passenger/LICENSE), adapted with
// Passenger 3707ff180 and 2077f1b6a: Hot Spots, Allocations, GC, Events and Snapshots on CellGrid.Under(ColumnTitles)
// over ListedTable with sortable titles, and Call Tree / Back Traces / Merged Callees on MeasuredTree with Expand All
// and Collapse All.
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
using WayfarerWanderer.App.Shell.Tables;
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

    private const double ShareWidth = 76;
    private const double NumberWidth = 104;
    private const double SmallNumberWidth = 88;
    private const string SmallNumberColumn = "88";
    private const string NumberColumn = "104";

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

    private readonly CellGrid hotSpots;
    private readonly DockPanel hotSpotsTable;
    private readonly CallTreePane backTraces = new("Back traces", withSelf: false);
    private readonly CallTreePane merged = new("Merged callees", withSelf: false);
    private (int Column, bool Descending)? hotSpotsSort;
    private JvmMethodId? detailedSpot;

    private readonly TextBox flameQuery = SearchBox.Of("Find in flame graph");
    private readonly Button resetZoom = new() { Content = "Reset" };
    private readonly TextBlock flameSummary = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FlameGraph flame = new();

    private readonly CellGrid allocations;
    private readonly DockPanel allocationsTable;
    private readonly CallTreePane allocationTraces = new("Allocation back traces", withSelf: false);
    private (int Column, bool Descending)? allocationsSort;
    private AllocationTypeSummary? tracedAllocation;

    private readonly TextBlock gcSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Gaps.Normal, Gaps.Small) };
    private readonly CellGrid collections;
    private readonly DockPanel collectionsTable;
    private readonly CellGrid phases;
    private readonly DockPanel phasesTable;
    private (int Column, bool Descending)? collectionsSort;
    private (int Column, bool Descending)? phasesSort;
    private GcId? detailedCollection;
    private bool detailedCollectionSet;

    private readonly TextBox eventFilter = SearchBox.Of("Find an event");
    private readonly CellGrid eventTypes;
    private readonly DockPanel eventTypesTable;
    private readonly CellGrid eventRows;
    private readonly DockPanel eventRowsTable;
    private readonly TextBlock eventNotice = new() { Margin = new Thickness(Gaps.Normal, Gaps.Tight), Classes = { StyleClasses.Muted }, IsVisible = false };
    private (int Column, bool Descending)? eventTypesSort;
    private (int Column, bool Descending)? eventRowsSort;
    private string? detailedEventType;

    private readonly CellGrid snapshots;
    private readonly DockPanel snapshotsTable;
    private (int Column, bool Descending)? snapshotsSort;
    private IReadOnlyList<SnapshotFile> snapshotFiles = [];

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

    /// <summary>Set while a grid's table is being replaced.</summary>
    private bool putting;

    /// <summary>Set where leaving the window gave up work that coming back is to do.</summary>
    private bool owed;

    public ProfilerView()
    {
        hotSpots = TableOf("Hot spots", ColumnTitles.OfNumbers(("Method", 0), ("Share", ShareWidth), ("Self", NumberWidth), ("Total", NumberWidth))
            .Sorting(SortHotSpots), out hotSpotsTable);
        hotSpots.RowActed += (_, row) => OpenHotSpot(row);
        hotSpots.RowSourced += (_, row) => OpenHotSpot(row);
        hotSpots.RowMenu = () => ChosenIn<HotSpot>(hotSpots) is { } spot
            ? [ListMenus.Source(() => Request(new ProfileOpenRequest(spot.Method, spot.Location)))]
            : [];
        hotSpots.CaretMoved += (_, _) => { if (!putting) { FillHotDetails(); } };

        allocations = TableOf("Allocated types", ColumnTitles.OfNumbers(("Type", 0), ("Share", ShareWidth), ("Size", NumberWidth))
            .Sorting(SortAllocations), out allocationsTable);
        allocations.CaretMoved += (_, _) => { if (!putting) { FillAllocationTraces(); } };

        collections = TableOf("Collections", ColumnTitles.Of($"{SmallNumberColumn},116,{SmallNumberColumn},{SmallNumberColumn},{SmallNumberColumn},{SmallNumberColumn},*",
            ["Collection", "Collector", "Pause", "Duration", "Before", "After", "Cause"], ColumnTitles.OverList, cell: 0,
            numbersAt: column => column is 0 or 2 or 3 or 4 or 5).Sorting(SortCollections), out collectionsTable);
        collections.CaretMoved += (_, _) => { if (!putting) { FillPhases(); } };

        phases = TableOf("Pause phases", ColumnTitles.OfNumbers(("Phase", 0), ("Duration", NumberWidth))
            .Sorting(SortPhases), out phasesTable);

        eventTypes = TableOf("Event types", ColumnTitles.OfNumbers(("Event", 0), ("Count", SmallNumberWidth))
            .Sorting(SortEventTypes), out eventTypesTable);
        eventTypes.CaretMoved += (_, _) => { if (!putting) { FillEventRows(); } };
        ListFilter.Over(eventFilter, eventTypes);

        eventRows = TableOf("Events", ColumnTitles.Of($"{SmallNumberColumn},{SmallNumberColumn},*", ["When", "Duration", "Details"],
            ColumnTitles.OverList, cell: 0, numbersAt: column => column < 2).Sorting(SortEventRows), out eventRowsTable);

        snapshots = TableOf("Snapshots", ColumnTitles.Of($"*,148,{NumberColumn}", ["Snapshot", "When", "Size"],
            ColumnTitles.OverList, cell: 0, numbersAt: column => column == 2).Sorting(SortSnapshots), out snapshotsTable);
        snapshots.RowActed += (_, row) =>
        {
            if (RowsOf<SnapshotFile>(snapshots) is { } files && row >= 0 && row < files.Count)
            {
                SnapshotChosen?.Invoke(this, files[row].Path);
            }
        };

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
        ListFilter.Over(callFilter, callTree.List);
        flameQuery.TextChanged += (_, _) => flame.Query = flameQuery.Text ?? "";
        resetZoom.Click += (_, _) => flame.Reset();
        flame.Changed += (_, _) => ShowFlameChoice();
        flame.OpenRequested += (_, request) => Request(request);
        foreach (CallTreePane pane in new[] { callTree, backTraces, merged, allocationTraces })
        {
            pane.OpenRequested += (_, request) => Request(request);
        }
        eventFilter.TextChanged += (_, _) => FillEvents();
        foreach ((ProfilerPage page, string title, Control content) in new (ProfilerPage, string, Control)[]
        {
            (ProfilerPage.CallTree, "Call Tree", Under(callFilter, callTree.View)),
            (ProfilerPage.HotSpots, "Hot Spots", new PaneSplit(hotSpotsTable,
                new PaneSplit(Titled("Back Traces", backTraces.View), Titled("Merged Callees", merged.View), "*,4,*"), "*,4,*")),
            (ProfilerPage.FlameGraph, "Flame Graph", Under(FlameBar(),
                new ScrollViewer { Content = flame, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled })),
            (ProfilerPage.Allocations, "Allocations", new PaneSplit(allocationsTable, Titled("Back Traces", allocationTraces.View), "*,4,*")),
            (ProfilerPage.Gc, "GC", Under(gcSummary, new PaneSplit(Titled("Collections", collectionsTable), Titled("Phases", phasesTable), "*,4,*"))),
            (ProfilerPage.Events, "Events", new PaneSplit(Under(eventFilter, eventTypesTable), Under(eventNotice, eventRowsTable), "*,4,2*")),
            (ProfilerPage.Memory, "Memory", memory),
            (ProfilerPage.Snapshots, "Snapshots", Under(noSnapshots, snapshotsTable)),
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

    public CellGrid HotSpotsGrid => hotSpots;

    public CellGrid AllocationsGrid => allocations;

    public CellGrid CollectionsGrid => collections;

    public CellGrid PhasesGrid => phases;

    public CellGrid EventTypesGrid => eventTypes;

    public CellGrid EventRowsGrid => eventRows;

    public CellGrid SnapshotsGrid => snapshots;

    /// <summary>Whether the page now shown holds a tree that Expand All and Collapse All act on.</summary>
    public bool HasTree => Page switch
    {
        ProfilerPage.CallTree => shown is not null && callTree.Rows.Count > 0,
        ProfilerPage.HotSpots => shown is not null && (backTraces.Rows.Count > 0 || merged.Rows.Count > 0),
        ProfilerPage.Allocations => shown is not null && allocationTraces.Rows.Count > 0,
        ProfilerPage.Memory => memory.HasTree,
        _ => false,
    };

    /// <summary>Opens every row of the active page's tree.</summary>
    public void ExpandAll()
    {
        switch (Page)
        {
            case ProfilerPage.CallTree:
                callTree.ExpandAll();
                break;
            case ProfilerPage.HotSpots:
                if (merged.List.IsKeyboardFocusWithin)
                {
                    merged.ExpandAll();
                }
                else
                {
                    backTraces.ExpandAll();
                }
                break;
            case ProfilerPage.Allocations:
                allocationTraces.ExpandAll();
                break;
            case ProfilerPage.Memory:
                memory.ExpandAll();
                break;
        }
    }

    /// <summary>Closes every row of the active page's tree.</summary>
    public void CollapseAll()
    {
        switch (Page)
        {
            case ProfilerPage.CallTree:
                callTree.CollapseAll();
                break;
            case ProfilerPage.HotSpots:
                if (merged.List.IsKeyboardFocusWithin)
                {
                    merged.CollapseAll();
                }
                else
                {
                    backTraces.CollapseAll();
                }
                break;
            case ProfilerPage.Allocations:
                allocationTraces.CollapseAll();
                break;
            case ProfilerPage.Memory:
                memory.CollapseAll();
                break;
        }
    }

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
        detailedSpot = null;
        tracedAllocation = null;
        detailedCollection = null;
        detailedCollectionSet = false;
        detailedEventType = null;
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
        detailedSpot = null;
        tracedAllocation = null;
        detailedCollection = null;
        detailedCollectionSet = false;
        detailedEventType = null;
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

    private void SortHotSpots(int column)
    {
        hotSpotsSort = ToggleSort(hotSpotsSort, column, defaultDescending: column > 0);
        Mark(hotSpots, hotSpotsSort);
        if (shown is not null)
        {
            FillHotSpots();
        }
    }

    private void FillHotSpots()
    {
        JvmProfileSnapshot view = shown!;
        ProfileMetricKind kind = view.Metric ?? ProfileMetricKind.ExecutionSamples;
        IReadOnlyList<HotSpot> ordered = OrderBy(view.HotSpots, hotSpotsSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(s => s.Name, Collation.Shown) : items.OrderBy(s => s.Name, Collation.Shown),
            1 or 2 => (desc ? items.OrderByDescending(s => s.Self) : items.OrderBy(s => s.Self)).ThenBy(s => s.Name, Collation.Shown),
            _ => (desc ? items.OrderByDescending(s => s.Total) : items.OrderBy(s => s.Total)).ThenBy(s => s.Name, Collation.Shown),
        });
        TableColumn<HotSpot>[] columns =
        [
            new("Method", spot => spot.Name, Strong: _ => true, MutedBefore: spot => MetricText.OwnerEnd(spot.Name)),
            new("Share", spot => MetricText.Share(spot.Self, view.Weight), Number: true, Muted: spot => spot.Self <= 0),
            new("Self", spot => MetricText.Amount(kind, spot.Self), Number: true, Muted: spot => spot.Self <= 0),
            new("Total", spot => MetricText.Amount(kind, spot.Total), Number: true, Muted: spot => spot.Total <= 0),
        ];
        PutGrid(hotSpots, hotSpotsTable, new ListedTable<HotSpot>(columns, ordered, tip: spot => spot.Name, key: spot => spot.Method), chooseFirst: true);
        FillHotDetails(force: true);
    }

    private void OpenHotSpot(int row)
    {
        if (RowsOf<HotSpot>(hotSpots) is { } items && row >= 0 && row < items.Count)
        {
            Request(new ProfileOpenRequest(items[row].Method, items[row].Location));
        }
    }

    private void FillHotDetails(bool force = false)
    {
        HotSpot? spot = ChosenIn<HotSpot>(hotSpots);
        if (!force && spot?.Method == detailedSpot)
        {
            return;
        }
        detailedSpot = spot?.Method;
        detailing.Cancel();
        if (shown is not { } view || spot is null)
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

    private void SortAllocations(int column)
    {
        allocationsSort = ToggleSort(allocationsSort, column, defaultDescending: column > 0);
        Mark(allocations, allocationsSort);
        if (shown is not null)
        {
            FillAllocations();
        }
    }

    private void FillAllocations()
    {
        JvmProfileSnapshot view = shown!;
        IReadOnlyList<AllocationTypeSummary> ordered = OrderBy(view.Allocations, allocationsSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(a => a.TypeName, Collation.Shown) : items.OrderBy(a => a.TypeName, Collation.Shown),
            _ => (desc ? items.OrderByDescending(a => a.Bytes) : items.OrderBy(a => a.Bytes)).ThenBy(a => a.TypeName, Collation.Shown),
        });
        TableColumn<AllocationTypeSummary>[] columns =
        [
            new("Type", row => row.TypeName, Strong: _ => true),
            new("Share", row => MetricText.Share(row.Bytes, view.AllocatedBytes), Number: true, Muted: row => row.Bytes <= 0),
            new("Size", row => Sizes.Said(row.Bytes), Number: true, Muted: row => row.Bytes <= 0),
        ];
        PutGrid(allocations, allocationsTable, new ListedTable<AllocationTypeSummary>(columns, ordered, tip: row => row.TypeName, key: row => row.TypeName), chooseFirst: true);
        FillAllocationTraces(force: true);
    }

    private void FillAllocationTraces(bool force = false)
    {
        AllocationTypeSummary? type = ChosenIn<AllocationTypeSummary>(allocations);
        if (!force && ReferenceEquals(type, tracedAllocation))
        {
            return;
        }
        tracedAllocation = type;
        allocationTraces.Show(type?.BackTraces, ProfileMetricKind.AllocatedBytes, type?.Bytes ?? 0);
    }

    private void SortCollections(int column)
    {
        collectionsSort = ToggleSort(collectionsSort, column, defaultDescending: column is 2 or 3 or 4 or 5);
        Mark(collections, collectionsSort);
        if (shown is not null)
        {
            FillGc();
        }
    }

    private void FillGc()
    {
        GcSummary gc = shown!.Gc;
        gcSummary.Text = gc.Collections.Count == 0 ? "No collections"
            : (gc.Collections.Count == 1 ? "1 collection" : Numbers.Said(gc.Collections.Count) + " collections")
                + ", pauses " + MetricText.Time(gc.PausedNs) + ", collector time " + MetricText.Time(gc.CollectorNs);
        IReadOnlyList<GcCollection> ordered = OrderBy(gc.Collections, collectionsSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(c => c.Id.Value) : items.OrderBy(c => c.Id.Value),
            1 => (desc ? items.OrderByDescending(c => c.Collector, Collation.Shown) : items.OrderBy(c => c.Collector, Collation.Shown)).ThenBy(c => c.Id.Value),
            2 => (desc ? items.OrderByDescending(c => c.SumOfPausesNs) : items.OrderBy(c => c.SumOfPausesNs)).ThenBy(c => c.Id.Value),
            3 => (desc ? items.OrderByDescending(c => c.CollectorDurationNs) : items.OrderBy(c => c.CollectorDurationNs)).ThenBy(c => c.Id.Value),
            4 => (desc ? items.OrderByDescending(c => c.HeapBeforeBytes ?? -1) : items.OrderBy(c => c.HeapBeforeBytes ?? -1)).ThenBy(c => c.Id.Value),
            5 => (desc ? items.OrderByDescending(c => c.HeapAfterBytes ?? -1) : items.OrderBy(c => c.HeapAfterBytes ?? -1)).ThenBy(c => c.Id.Value),
            _ => (desc ? items.OrderByDescending(c => c.Cause, Collation.Shown) : items.OrderBy(c => c.Cause, Collation.Shown)).ThenBy(c => c.Id.Value),
        });
        TableColumn<GcCollection>[] columns =
        [
            new("Collection", c => Numbers.Said(c.Id.Value), Number: true),
            new("Collector", c => c.Collector),
            new("Pause", c => MetricText.Time(c.SumOfPausesNs), Number: true),
            new("Duration", c => MetricText.Time(c.CollectorDurationNs), Number: true),
            new("Before", c => SizeText(c.HeapBeforeBytes), Number: true, Muted: c => c.HeapBeforeBytes is null),
            new("After", c => SizeText(c.HeapAfterBytes), Number: true, Muted: c => c.HeapAfterBytes is null),
            new("Cause", c => c.Cause, Muted: _ => true),
        ];
        PutGrid(collections, collectionsTable, new ListedTable<GcCollection>(columns, ordered, tip: c => $"{c.Collector}: {c.Cause}", key: c => c.Id), chooseFirst: true);
        FillPhases(force: true);

        static string SizeText(long? bytes) => bytes is { } known ? Sizes.Said(known) : "—";
    }

    private void SortPhases(int column)
    {
        phasesSort = ToggleSort(phasesSort, column, defaultDescending: column == 1);
        Mark(phases, phasesSort);
        if (shown is not null)
        {
            FillPhases(force: true);
        }
    }

    private void FillPhases(bool force = false)
    {
        GcId? id = ChosenValueIn<GcCollection>(collections)?.Id;
        if (!force && detailedCollectionSet && id == detailedCollection)
        {
            return;
        }
        detailedCollection = id;
        detailedCollectionSet = true;
        List<GcPhasePause> matching = [.. (shown?.Gc.Pauses ?? []).Where(pause => id is null || pause.GcId == id)];
        IReadOnlyList<GcPhasePause> ordered = OrderBy(matching, phasesSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(p => p.Name, Collation.Shown) : items.OrderBy(p => p.Name, Collation.Shown),
            _ => (desc ? items.OrderByDescending(p => p.DurationNs) : items.OrderBy(p => p.DurationNs)).ThenBy(p => p.Name, Collation.Shown),
        });
        TableColumn<GcPhasePause>[] columns =
        [
            new("Phase", p => p.Name),
            new("Duration", p => MetricText.Time(p.DurationNs), Number: true),
        ];
        PutGrid(phases, phasesTable, new ListedTable<GcPhasePause>(columns, ordered, tip: p => p.Name), chooseFirst: false);
    }

    private void SortEventTypes(int column)
    {
        eventTypesSort = ToggleSort(eventTypesSort, column, defaultDescending: column == 1);
        Mark(eventTypes, eventTypesSort);
        if (shown is not null)
        {
            FillEvents();
        }
    }

    private void FillEvents()
    {
        string filter = eventFilter.Text ?? "";
        List<JfrEventTypeSummary> matching = [.. (shown?.Events ?? [])
            .Where(type => type.Type.Contains(filter, StringComparison.OrdinalIgnoreCase) || type.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))];
        IReadOnlyList<JfrEventTypeSummary> ordered = OrderBy(matching, eventTypesSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(t => t.Label, Collation.Shown) : items.OrderBy(t => t.Label, Collation.Shown),
            _ => (desc ? items.OrderByDescending(t => t.Count) : items.OrderBy(t => t.Count)).ThenBy(t => t.Label, Collation.Shown),
        });
        TableColumn<JfrEventTypeSummary>[] columns =
        [
            new("Event", t => t.Label),
            new("Count", t => Numbers.Said(t.Count), Number: true),
        ];
        PutGrid(eventTypes, eventTypesTable, new ListedTable<JfrEventTypeSummary>(columns, ordered, tip: t => t.Type, key: t => t.Type), chooseFirst: true);
        FillEventRows(force: true);
    }

    private void SortEventRows(int column)
    {
        eventRowsSort = ToggleSort(eventRowsSort, column, defaultDescending: column == 1);
        Mark(eventRows, eventRowsSort);
        if (shown is not null)
        {
            FillEventRows(force: true);
        }
    }

    private void FillEventRows(bool force = false)
    {
        JfrEventTypeSummary? type = ChosenIn<JfrEventTypeSummary>(eventTypes);
        if (!force && type?.Type == detailedEventType)
        {
            return;
        }
        detailedEventType = type?.Type;
        IReadOnlyList<JfrEventEntry> rows = type?.Rows ?? [];
        int listed = Math.Min(rows.Count, MostEvents);
        long all = Math.Max(type?.Count ?? 0, rows.Count);
        eventNotice.Text = $"Showing {Numbers.Said(listed)} of {Numbers.Said(all)} events";
        eventNotice.IsVisible = all > listed;
        List<JfrEventEntry> slice = [.. rows.Take(listed)];
        IReadOnlyList<JfrEventEntry> ordered = OrderBy(slice, eventRowsSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(r => r.TimestampNanos) : items.OrderBy(r => r.TimestampNanos),
            1 => desc ? items.OrderByDescending(r => r.DurationNs) : items.OrderBy(r => r.DurationNs),
            _ => desc ? items.OrderByDescending(r => r.Fields, Collation.Shown) : items.OrderBy(r => r.Fields, Collation.Shown),
        });
        TableColumn<JfrEventEntry>[] columns =
        [
            new("When", r => MetricText.Time(r.TimestampNanos), Number: true),
            new("Duration", r => MetricText.Time(r.DurationNs), Number: true, Muted: r => r.DurationNs <= 0),
            new("Details", r => r.Fields, Muted: _ => true),
        ];
        PutGrid(eventRows, eventRowsTable, new ListedTable<JfrEventEntry>(columns, ordered, tip: r => r.Fields), chooseFirst: false);
    }

    private void SortSnapshots(int column)
    {
        snapshotsSort = ToggleSort(snapshotsSort, column, defaultDescending: column > 0);
        Mark(snapshots, snapshotsSort);
        ShowSnapshots(snapshotFiles);
    }

    private void FillSnapshots()
    {
        string? folder = RecordingsFolder?.Invoke();
        IdeErrors.Observe(listing.Start(cancel => Task.Run(() => folder is null ? [] : Snapshots.List(folder), cancel), files =>
        {
            snapshotFiles = files;
            ShowSnapshots(files);
        }));
    }

    private void ShowSnapshots(IReadOnlyList<SnapshotFile> files)
    {
        noSnapshots.IsVisible = files.Count == 0;
        IReadOnlyList<SnapshotFile> ordered = OrderBy(files, snapshotsSort, (col, desc, items) => col switch
        {
            0 => desc ? items.OrderByDescending(f => f.Name, Collation.Shown) : items.OrderBy(f => f.Name, Collation.Shown),
            1 => desc ? items.OrderByDescending(f => f.Written) : items.OrderBy(f => f.Written),
            _ => desc ? items.OrderByDescending(f => f.Bytes) : items.OrderBy(f => f.Bytes),
        });
        TableColumn<SnapshotFile>[] columns =
        [
            new("Snapshot", file => file.Name, Strong: _ => true),
            new("When", file => file.Written.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), Muted: _ => true),
            new("Size", file => Sizes.Said(file.Bytes), Number: true),
        ];
        PutGrid(snapshots, snapshotsTable, new ListedTable<SnapshotFile>(columns, ordered, tip: file => file.Path, key: file => file.Path), chooseFirst: false);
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

    /// <summary>A tool window's table of the page's rows (<see cref="CellGrid.Under"/>), named for a screen reader as its tab
    /// is, its <paramref name="titles"/> over it in <paramref name="table"/>.</summary>
    private static CellGrid TableOf(string named, ColumnTitles titles, out DockPanel table)
    {
        CellGrid grid = CellGrid.Under(titles.Fitting(_ => { }));
        AutomationProperties.SetName(grid, named);
        table = new DockPanel { Children = { titles, grid } };
        return grid;
    }

    private void PutGrid<T>(CellGrid grid, DockPanel table, ListedTable<T> data, bool chooseFirst)
    {
        putting = true;
        try
        {
            grid.Table = data;
            table.IsVisible = data.RowCount > 0;
            if (chooseFirst && grid.ChosenRows.Count == 0 && data.RowCount > 0)
            {
                grid.Choose((0, 0), (0, 0));
            }
        }
        finally
        {
            putting = false;
        }
    }

    private static IReadOnlyList<T> RowsOf<T>(CellGrid grid) => (grid.Table as ListedTable<T>)?.Items ?? [];

    private static T? ChosenIn<T>(CellGrid grid)
        where T : class => grid.ChosenRows.Count > 0 && RowsOf<T>(grid) is { } rows && grid.Caret.Row < rows.Count ? rows[grid.Caret.Row] : null;

    private static T? ChosenValueIn<T>(CellGrid grid)
        where T : struct => grid.ChosenRows.Count > 0 && RowsOf<T>(grid) is { } rows && grid.Caret.Row < rows.Count ? rows[grid.Caret.Row] : null;

    private static void Mark(CellGrid grid, (int Column, bool Descending)? sort) => grid.Titled?.SortedBy(sort?.Column ?? -1, sort?.Descending == true);

    private static (int Column, bool Descending) ToggleSort((int Column, bool Descending)? current, int column, bool defaultDescending) =>
        current is { Column: var col, Descending: var desc } && col == column ? (column, !desc) : (column, defaultDescending);

    private static IReadOnlyList<T> OrderBy<T>(IReadOnlyList<T> items, (int Column, bool Descending)? sort, Func<int, bool, IReadOnlyList<T>, IEnumerable<T>> apply) =>
        sort is { } s ? [.. apply(s.Column, s.Descending, items)] : items;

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
