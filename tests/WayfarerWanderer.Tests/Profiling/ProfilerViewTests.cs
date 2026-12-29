using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>The profiler window: every tab, a timeline of more than eight threads, a flame graph that can focus and
/// search, and opening a <c>.jfr</c> when no folder is open.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ProfilerViewTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task TheTimelineListsEveryThreadAndALaterIntervalWins()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(12, view.Chart.ShownThreads);
            Assert.True(view.Chart.PauseMarks > 0);
            Assert.Equal(12, view.Chart.ThreadNames.Count);
            view.Chart.ThreadFilter = "worker-12";
            Assert.Equal(1, view.Chart.ShownThreads);
            view.Chart.ThreadFilter = "";
            Assert.Equal(12, view.Chart.ShownThreads);

            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered = 0;
            view.SliceGate = async token =>
            {
                if (Interlocked.Increment(ref entered) == 1)
                {
                    started.TrySetResult();
                    await hold.Task.WaitAsync(token);
                }
            };
            view.SelectInterval(0, 15);
            await started.Task;
            view.SelectInterval(100, 110);
            await view.Idle;
            Assert.Equal(212, view.Snapshot!.Weight);
            view.Chart.ClearInterval();
            Assert.Equal(672, view.Snapshot.Weight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheFlameGraphFocusesSearchesAndCollapsesLibraries()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            view.Flame.Query = "busy";
            Assert.True(view.FlameMatches > 0);
            view.Flame.Query = "no-such-method";
            Assert.Equal(0, view.FlameMatches);
            view.Flame.Query = "";

            CallNode thread = Assert.Single(view.Snapshot!.CallTree.Ordered, node => node.Name.Contains("worker-01", StringComparison.Ordinal));
            CallNode library = thread.Ordered[0];
            view.Flame.ZoomTo(library);
            Assert.Equal(library, view.FocusedFrame);
            view.Flame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None });
            Assert.Equal(view.Flame.Root, view.FocusedFrame);

            view.HideLibraries(true);
            await view.Idle;
            Assert.Contains(Names(view.Snapshot.CallTree), name => name == "Library frames");
            Assert.DoesNotContain(Names(view.Snapshot.CallTree), name => name.Contains("valueOf", StringComparison.Ordinal));
            view.HideLibraries(false);
            Assert.Contains(Names(view.Snapshot.CallTree), name => name.Contains("valueOf", StringComparison.Ordinal));
            view.FoldRecursion(true);
            await view.Idle;
            Assert.True(view.Snapshot.RecursionFolded);
            view.FoldRecursion(false);
            Assert.False(view.Snapshot.RecursionFolded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EveryTabShowsItsRowsAndAMethodOpens()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        ProfileOpenRequest? opened = null;
        view.OpenMethodRequested += (_, request) => opened = request;
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            view.ShowPage(ProfilerPage.CallTree);
            await view.Idle;
            window.UpdateLayout();
            ListBox callList = List(view, "Call tree");
            Assert.True(callList.IsVisible);
            Assert.True(callList.ItemCount > 0);

            foreach ((ProfilerPage page, CellGrid grid, bool expectRows) in new (ProfilerPage, CellGrid, bool)[]
            {
                (ProfilerPage.HotSpots, view.HotSpotsGrid, true),
                (ProfilerPage.Allocations, view.AllocationsGrid, true),
                (ProfilerPage.Gc, view.CollectionsGrid, true),
                (ProfilerPage.Events, view.EventTypesGrid, true),
                (ProfilerPage.Snapshots, view.SnapshotsGrid, false),
            })
            {
                view.ShowPage(page);
                await view.Idle;
                window.UpdateLayout();
                if (expectRows)
                {
                    Assert.True(grid.IsEffectivelyVisible);
                    Assert.True(grid.Table!.RowCount > 0);
                }
                else
                {
                    Assert.Equal(0, grid.Table?.RowCount ?? 0);
                }
            }
            view.ShowPage(ProfilerPage.FlameGraph);
            Assert.Equal(ProfilerPage.FlameGraph, view.Page);
            Assert.NotNull(view.Flame.Root);

            view.ShowPage(ProfilerPage.HotSpots);
            await view.Idle;
            window.UpdateLayout();
            view.HotSpotsGrid.Focus();
            view.HotSpotsGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.NotNull(opened);
            Assert.NotNull(opened.Value.Method);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PicturesOfTheTabs()
    {
        string folder = Repo.At("artifacts", "profiler-pictures", "phase1");
        Directory.CreateDirectory(folder);
        string state = TestFolders.Create("wayfarer-profiler-pictures-");
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            foreach ((string name, int minutes, int bytes) in new[] { ("orders-before", 0, 412_000), ("orders-after", 45, 398_000) })
            {
                string recording = Snapshots.NewRecording(state, name);
                await File.WriteAllBytesAsync(recording, new byte[bytes], TestContext.Current.CancellationToken);
                File.SetLastWriteTime(recording, new DateTime(2026, 12, 10, 9, 30, 0, DateTimeKind.Local).AddMinutes(minutes));
            }
            view.RecordingsFolder = () => Snapshots.FindOwned(state);
            foreach ((ProfilerPage page, string name, string[] says, CellGrid? grid, string[] cells) in new (ProfilerPage, string, string[], CellGrid?, string[])[]
            {
                (ProfilerPage.CallTree, "call-tree", ["All threads", "672 samples", "100%", "worker-12", "111 samples", "16.5%"], null, []),
                (ProfilerPage.HotSpots, "hot-spots", ["Back Traces", "Merged Callees", "Method", "Self", "Total"], view.HotSpotsGrid, ["672 samples", "100%"]),
                (ProfilerPage.FlameGraph, "flame-graph", ["All threads  672 samples (100%)"], null, []),
                (ProfilerPage.Allocations, "allocations", ["Type", "Share", "Size", "app.Widget", "4.7 GB", "100%"], view.AllocationsGrid, ["app.Widget", "4.7 GB"]),
                (ProfilerPage.Gc, "gc", ["1 collection, pauses 1.5 ms, collector time 2 ms", "Collections", "Phases"], view.PhasesGrid, ["Pause Young", "1.5 ms"]),
                (ProfilerPage.Events, "events", ["Event", "Count", "When", "Duration", "Details"], view.EventRowsGrid, ["4 ms", "1.5 ms", "timeout"]),
                (ProfilerPage.Snapshots, "snapshots", ["Snapshot", "When", "Size"], view.SnapshotsGrid, ["orders-after", "orders-before"]),
            })
            {
                view.ShowPage(page);
                await SettleAsync(view, window);
                string[] texts = Texts(view);
                Assert.All(says, words => Assert.Contains(words, texts));
                if (grid is not null)
                {
                    string[] cellTexts = GridCells(grid);
                    Assert.All(cells, words => Assert.Contains(words, cellTexts));
                }
                using RenderTargetBitmap shot = new(new PixelSize(1200, 800), new Vector(96, 96));
                shot.Render(window);
                string picture = Path.Combine(folder, name + ".png");
                using (FileStream png = File.Create(picture))
                {
                    shot.Save(png, PngBitmapEncoderOptions.Default);
                }
                Assert.True(new FileInfo(picture).Length > 1000);
            }
        }
        finally
        {
            window.Close();
            TestFolders.Delete(state);
        }
    }

    [AvaloniaFact]
    public async Task MetricsAreNamedInWordsAndTheNewestChosenIsShown()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            ComboBox metric = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), box => AutomationProperties.GetName(box) == "Metric");
            Assert.Equal(["Execution Samples", "Allocated Bytes"], metric.Items.Select(item => item!.ToString()));
            Assert.Contains("Execution Samples", Texts(metric));

            view.ChooseMetric(ProfileMetricKind.AllocatedBytes);
            view.HideLibraries(true);
            await SettleAsync(view, window);
            Assert.Equal((ProfileMetricKind.AllocatedBytes, true), (view.Snapshot!.Metric, view.Snapshot.LibrariesCollapsed));
            Assert.Contains("Allocated Bytes", Texts(metric));
            Assert.Contains("4.7 GB", Texts(view.Calls.List));
            Assert.Contains("100%", Texts(view.Calls.List));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WhatWasAskedBeforeANewRecordingNeverReplacesIt()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<CancellationToken> asked = [];
            view.SliceGate = token =>
            {
                asked.Add(token);
                // Goes on once let go of, however it was given up: what it comes to must be dropped all the same.
                return hold.Task;
            };
            view.SelectInterval(0, 15);
            view.HideLibraries(true);
            JvmProfileSnapshot next = Run(500, 3);
            view.Show(next);
            Assert.Same(next, view.Snapshot);
            Assert.Null(view.Chart.Interval);
            Assert.Equal(2, asked.Count);
            Assert.All(asked, token => Assert.True(token.IsCancellationRequested));

            view.FoldRecursion(true);
            view.ShowMessage("It broke.");
            hold.SetResult();
            await SettleAsync(view, window);
            Assert.Null(view.Snapshot);
            Assert.Equal("It broke.", view.Status);
            view.Show(null);
            Assert.DoesNotContain("broke", view.Status, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LeavingTheWindowGivesWorkUpAndComingBackDoesIt()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            CancellationToken first = default;
            view.SliceGate = token =>
            {
                first = token;
                return new TaskCompletionSource().Task.WaitAsync(token);
            };
            view.SelectInterval(100, 110);
            window.Content = null;
            Assert.True(first.IsCancellationRequested);
            Assert.Equal(672, view.Snapshot!.Weight);
            view.SliceGate = null;
            window.Content = view;
            await SettleAsync(view, window);
            Assert.Equal(212, view.Snapshot.Weight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LanesStandBesideTheirThreadsHoweverTheyAreScrolledAndFiltered()
    {
        // Sixty threads, two of every name.
        ProfilerView view = View(Run([.. Enumerable.Range(1, 60).Select(i => new ProfileThread(i, "pool-" + ((i + 1) / 2).ToString("00"), false))],
            [.. Enumerable.Range(1, 60).Select(i => new ProfileSample(i * 1_000_000L, i, 0, ProfileMetricKind.ExecutionSamples, 100 - i, false, false))]));
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            Assert.Equal(60, view.Chart.ShownThreads);
            AssertAligned();
            Assert.NotEqual(view.Chart.MarksOf(1), view.Chart.MarksOf(2));

            view.Chart.Threads.ScrollIntoView(45);
            await SettleAsync(view, window);
            Assert.True(view.Chart.ScrollOffset > 0);
            AssertAligned();

            Point chart = view.Chart.Lanes.TranslatePoint(new Point(20, 20), window)!.Value;
            double before = view.Chart.ScrollOffset;
            window.MouseWheel(chart, new Vector(0, 1));
            await SettleAsync(view, window);
            Assert.True(view.Chart.ScrollOffset < before);
            AssertAligned();

            view.Chart.ThreadFilter = "pool-07";
            await SettleAsync(view, window);
            Assert.Equal(["pool-07", "pool-07"], view.Chart.ThreadNames);
            Assert.Null(view.Chart.LaneTop(1));
            AssertAligned();

            // Choosing one of two threads of a name leaves the list, and the lanes, as they are.
            view.Chart.Threads.SelectedIndex = 1;
            Assert.Equal(2, view.Chart.ShownThreads);
            AssertAligned();
        }
        finally
        {
            window.Close();
        }

        void AssertAligned()
        {
            ListBoxItem[] rows = [.. view.Chart.Threads.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsVisible)];
            Assert.NotEmpty(rows);
            foreach (ListBoxItem row in rows)
            {
                double lane = view.Chart.Lanes.TranslatePoint(new Point(0, view.Chart.LaneTop(((ThreadLane)row.DataContext!).ThreadId)!.Value), window)!.Value.Y;
                Assert.Equal(row.TranslatePoint(default, window)!.Value.Y, lane, 0.5);
                Assert.Equal(Timeline.RowHeight, row.Bounds.Height, 0.5);
            }
        }
    }

    [AvaloniaFact]
    public async Task WhatLastsIsDrawnAsLongAsItLasted()
    {
        ProfilerView view = View(Run([new ProfileThread(1, "main", false)],
        [
            new(0, 1, 0, ProfileMetricKind.ContentionNs, 0, false, false),
            new(400_000, 1, 0, ProfileMetricKind.ContentionNs, 400_000, false, false),
        ]));
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            Assert.Equal(800_000, view.Snapshot!.EndNs);
            IReadOnlyList<(double X, double Width)> marks = view.Chart.MarksOf(1);
            Assert.Equal(2, marks.Count);
            double room = view.Chart.Lanes.Bounds.Width - (2 * Timeline.Scale.Pad);
            Assert.Equal(room / 2, marks[1].Width, 1.0);
            Assert.Equal(Timeline.Scale.Pad + (room / 2), marks[1].X, 1.0);

            // An interval inside one millisecond is one all the same.
            view.Chart.Drag(Timeline.Scale.Pad + (room * 0.6), Timeline.Scale.Pad + (room * 0.7));
            await view.Idle;
            Assert.InRange(view.Snapshot.Weight, 79_000, 81_000);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARecordingOfOneMomentHasAnAxisAndNoIntervals()
    {
        Assert.Equal([0L], new Timeline.Scale(0, 500).Ticks(90));
        Assert.Equal(Timeline.Scale.Pad, new Timeline.Scale(0, 500).X(0));
        Assert.Equal(0, new Timeline.Scale(0, 500).At(400));
        foreach (long end in new[] { 1L, 999, 1_000, 750_000, 1_000_000, 90_000_000_000, long.MaxValue })
        {
            IReadOnlyList<long> ticks = new Timeline.Scale(end, 500).Ticks(90);
            Assert.InRange(ticks.Count, 2, 12);
            Assert.Equal(ticks.Count, ticks.Select(tick => new Timeline.Scale(end, 500).Said(tick)).Distinct().Count());
        }

        ProfilerView view = View(Run([new ProfileThread(1, "main", false)], [new(0, 1, 0, ProfileMetricKind.ExecutionSamples, 1, false, false)]));
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            Assert.Equal(0, view.Snapshot!.EndNs);
            Assert.Equal((Timeline.Scale.Pad, 2), Assert.Single(view.Chart.MarksOf(1)));
            view.Chart.Drag(10, 300);
            Assert.Null(view.Chart.Interval);
            Assert.Equal(1, view.Snapshot.Weight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADragChoosesAnIntervalAndOneTakenFromThePointerChoosesNone()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        IPointer? pointer = null;
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            Point At(double x) => view.Chart.Lanes.TranslatePoint(new Point(x, 30), window)!.Value;

            window.MouseDown(At(100), MouseButton.Left);
            Assert.Equal(view.Chart.Lanes, pointer!.Captured);
            window.MouseMove(At(300));
            pointer.Capture(null);
            window.MouseUp(At(300), MouseButton.Left);
            Assert.Null(view.Chart.Interval);

            window.MouseDown(At(100), MouseButton.Right);
            window.MouseMove(At(300));
            window.MouseUp(At(300), MouseButton.Right);
            Assert.Null(view.Chart.Interval);

            window.MouseDown(At(300), MouseButton.Left);
            window.MouseMove(At(50));
            // Let go of outside the chart, past its start.
            window.MouseUp(At(-40), MouseButton.Left);
            Assert.Equal(0, view.Chart.Interval!.Value.From);
            Assert.Null(pointer.Captured);
            await view.Idle;
            Assert.InRange(view.Snapshot!.Weight, 1, 671);

            window.MouseDown(At(200), MouseButton.Left);
            window.MouseUp(At(200), MouseButton.Left);
            Assert.Null(view.Chart.Interval);
            Assert.Equal(672, view.Snapshot.Weight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFlameIsChosenByAClickOpenedByTwoAndFocusedFromTheMenu()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        List<ProfileOpenRequest> opened = [];
        view.OpenMethodRequested += (_, request) => opened.Add(request);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.FlameGraph);
            await SettleAsync(view, window);
            FlameGraph flame = view.Flame;
            CallNode call = view.Snapshot!.CallTree.Ordered[0].Ordered[0];
            Point At(CallNode node) => flame.TranslatePoint(flame.BarOf(node)!.Value.Center, window)!.Value;

            window.MouseDown(At(call), MouseButton.Left);
            window.MouseUp(At(call), MouseButton.Left);
            Assert.Same(call, flame.Selected);
            Assert.Same(flame.Root, flame.Zoomed);
            Assert.Empty(opened);
            Assert.Contains(call.Name + "  111 samples (16.5%)", Texts(view));
            Assert.Equal(call.Name + "  111 samples (16.5%)", ToolTip.GetTip(flame));

            window.MouseDown(At(call), MouseButton.Left);
            window.MouseUp(At(call), MouseButton.Left);
            Assert.Equal(call.Method, Assert.Single(opened).Method);
            Assert.Same(flame.Root, flame.Zoomed);

            CallNode other = view.Snapshot.CallTree.Ordered[1];
            window.MouseDown(At(other), MouseButton.Right);
            window.MouseUp(At(other), MouseButton.Right);
            Assert.True(flame.ContextMenu!.IsOpen);
            Assert.Same(other, flame.Selected);
            Assert.Same(flame.Root, flame.Zoomed);
            MenuItem[] items = [.. flame.ContextMenu.Items.OfType<MenuItem>()];
            Assert.Equal([("Focus Subtree", true), ("Reset", false), ("Open Source", false)], items.Select(item => (item.Header!.ToString()!, item.IsEnabled)));

            flame.Query = "busy";
            Assert.Equal(12, view.FlameMatches);
            items[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            flame.ContextMenu.Close();
            Assert.Same(other, flame.Zoomed);
            Assert.Equal(1, view.FlameMatches);
            flame.Reset();
            Assert.Equal(12, view.FlameMatches);

            window.MouseDown(At(call), MouseButton.Left);
            window.MouseUp(At(call), MouseButton.Left);
            flame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.Same(call, flame.Zoomed);
            Assert.Single(opened);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFlameGraphKeepsABoundedNumberOfLabels()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.FlameGraph);
            await SettleAsync(view, window);
            using RenderTargetBitmap shot = new(new PixelSize(1200, 800), new Vector(96, 96));
            shot.Render(window);
            Assert.InRange(view.Flame.LabelsKept, 1, LabelCache.Most);
        }
        finally
        {
            window.Close();
        }
        Assert.Equal(0, view.Flame.LabelsKept);
    }

    [AvaloniaFact]
    public async Task EachTreeOpensAndClosesOnItsOwnAndKeepsEveryRow()
    {
        // A method called from 900 others.
        JvmMethodId hot = new(0, "app/App", "hot", "()V");
        JvmExecutionLocation[] frames = [new(hot, 1, 0, null), .. Enumerable.Range(0, 900).Select(i => new JvmExecutionLocation(new JvmMethodId(0, "app/App", "caller" + i, "()V"), 1, 0, null))];
        ProfileRecording recording = new("many.jfr", false, 0, 0, 0, 0, 0, 0, [], frames, [.. Enumerable.Range(1, 900).Select(i => new[] { 0, i })],
            [.. Enumerable.Range(0, 900).Select(i => new ProfileSample(i, 1, i, ProfileMetricKind.ExecutionSamples, 1, false, false))], [], [], [], [], []);
        ProfilerView view = View(JvmProfileSnapshot.From(recording, Cancel));
        Window window = Host(view);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.HotSpots);
            await SettleAsync(view, window);
            Assert.Equal(901, view.Callers.Rows.Count);
            Assert.Single(view.Callees.Rows);
            Assert.InRange(view.Callers.List.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 100);

            view.Callers.List.ScrollIntoView(900);
            await SettleAsync(view, window);
            MeasuredRow<CallNode> last = view.Callers.Rows[900];
            Assert.Contains(last.Node.Name, string.Concat(Texts(view.Callers.List)), StringComparison.Ordinal);

            view.ShowPage(ProfilerPage.CallTree);
            await SettleAsync(view, window);
            int calls = view.Calls.Rows.Count;
            view.Callers.Toggle(view.Callers.Rows[0]);
            Assert.Single(view.Callers.Rows);
            Assert.Equal(calls, view.Calls.Rows.Count);
            view.Callers.Toggle(view.Callers.Rows[0]);
            Assert.Equal(901, view.Callers.Rows.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheCallTreesFilterLeavesTheWaysToWhatItFinds()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            TextBox filter = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(), box => AutomationProperties.GetName(box) == "Filter call tree");
            filter.Text = "worker-03";
            await SettleAsync(view, window);
            Assert.Equal(["All threads", "worker-03"], view.Calls.Rows.Select(row => row.Node.Name));
            filter.Text = "no such method";
            await SettleAsync(view, window);
            Assert.Empty(view.Calls.Rows);
            filter.Text = "";
            await SettleAsync(view, window);
            Assert.True(view.Calls.Rows.Count > 12);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnAllocatedTypesCallersAreBytesOfThatType()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.Allocations);
            await SettleAsync(view, window);
            MeasuredRow<CallNode> top = view.AllocationCallers.Rows[0];
            Assert.Equal(("app.Widget", "4.7 GB (100%)"), (top.Node.Name, view.AllocationCallers.WeightOf(top.Node)));
            Assert.All(view.AllocationCallers.Rows, row => Assert.DoesNotContain("samples", view.AllocationCallers.WeightOf(row.Node), StringComparison.Ordinal));
            Assert.DoesNotContain(Texts(view.AllocationCallers.List), text => text.Contains("samples", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACollectionsPhasesShowWithNoneChosen()
    {
        ProfilerView view = View(Demo());
        Window window = Host(view);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.Gc);
            await SettleAsync(view, window);
            CellGrid collections = view.CollectionsGrid;
            CellGrid phases = view.PhasesGrid;
            Assert.Equal([0], collections.ChosenRows);
            Assert.Contains("Pause Young", GridCells(phases));
            Assert.Equal("3", collections.Table!.Cell(0, 0));
            Assert.Equal("G1 Young", collections.Table.Cell(0, 1));
            Assert.Equal("Allocation Failure", collections.Table.Cell(0, 6));
            Assert.Contains("1 collection, pauses 1.5 ms, collector time 2 ms", Texts(view));
            foreach (CellGrid grid in new[] { collections, phases })
            {
                Assert.True(grid.Bounds.Width > 300 && grid.Bounds.Height > 300, grid.Bounds.ToString());
                Assert.Equal(1, grid.Table!.RowCount);
                Assert.NotNull(grid.WordsAt(0, 0));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MoreEventsThanAreListedAreSaidToBeMore()
    {
        JfrEventTypeSummary many = new("a.Many", "Many", 1240, 0, [.. Enumerable.Range(0, 1240).Select(i => new JfrEventEntry(i, 1, 0, "n=" + i))]);
        JfrEventTypeSummary few = new("b.Few", "Few", 2, 0, [new(0, 1, 0, "one"), new(1, 1, 0, "two")]);
        GcCollection[] gcs = [new(new GcId(1), "G1", "cause", 0, 1, 1, null, null), new(new GcId(2), "G1", "cause", 1, 1, 1, null, null)];
        ProfilerView view = View(JvmProfileSnapshot.From(new ProfileRecording("events.jfr", false, 0, 0, 0, 0, 0, 0, [], [], [], [], [], [], gcs, [], [many, few]), Cancel));
        Window window = Host(view);
        window.Show();
        try
        {
            view.ShowPage(ProfilerPage.Events);
            await SettleAsync(view, window);
            Assert.Contains("Showing 500 of 1,240 events", Texts(view));
            Assert.Equal(500, view.EventRowsGrid.Table!.RowCount);
            view.EventTypesGrid.Choose((1, 0), (1, 0));
            await SettleAsync(view, window);
            Assert.DoesNotContain(Texts(view), text => text.StartsWith("Showing", StringComparison.Ordinal));
            Assert.Equal(2, view.EventRowsGrid.Table!.RowCount);
            view.ShowPage(ProfilerPage.Gc);
            await SettleAsync(view, window);
            Assert.Contains(Texts(view), text => text.StartsWith("2 collections, ", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheStatusSaysWhatCpuSamplesLack()
    {
        ProfileSample Cpu(long ms, bool biased, bool failed) => new(ms * 1_000_000, 1, 0, ProfileMetricKind.CpuTimeSamples, 1, biased, failed);
        ProfileRecording recording = new(Path.Combine("folder", "cpu.jfr"), false, 0, 0, 0, 0, 0, 0, [], [], [[]], [Cpu(0, true, false), Cpu(10, true, true), Cpu(20, false, false)],
            [], [], [], [], [], [new LostSamples(15_000_000, 1200)], [10_000_000, 10_000_000, 20_000_000]);
        ProfilerView view = View(JvmProfileSnapshot.From(recording, Cancel));
        Window window = Host(view);
        window.Show();
        try
        {
            await SettleAsync(view, window);
            Assert.StartsWith("cpu.jfr", view.Status, StringComparison.Ordinal);
            Assert.Contains("Sampled every 10 ms to 20 ms.", view.Status, StringComparison.Ordinal);
            Assert.Contains("lost 1,200 samples", view.Status, StringComparison.Ordinal);
            Assert.Contains("1 sample failed", view.Status, StringComparison.Ordinal);
            Assert.Contains("2 samples biased", view.Status, StringComparison.Ordinal);
            view.SelectInterval(18, 20);
            await view.Idle;
            Assert.Equal("cpu.jfr  Sampled every 20 ms.", view.Status);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OfTwoRecordingsOpenedTheLaterIsShownHoweverLongEitherTakes()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Dictionary<string, TaskCompletionSource<JvmProfileSnapshot>> reads = new() { ["a.jfr"] = new(), ["b.jfr"] = new(), ["c.jfr"] = new() };
            Dictionary<string, CancellationToken> tokens = [];
            window.ReadProfile = (path, token) =>
            {
                lock (tokens)
                {
                    tokens[path] = token;
                }
                return reads[path].Task;
            };
            JvmProfileSnapshot later = Run(10, 2);
            Task first = window.OpenProfileSnapshotAsync("a.jfr");
            await Wait.UntilAsync(() => tokens.ContainsKey("a.jfr"), "the first read to begin");
            Task second = window.OpenProfileSnapshotAsync("b.jfr");
            Assert.True(tokens["a.jfr"].IsCancellationRequested);
            reads["b.jfr"].SetResult(later);
            await second;
            Assert.Same(later, window.Profiler.Snapshot);
            reads["a.jfr"].SetException(new ProfilerFileMisread("The first one is broken."));
            await first;
            Assert.Same(later, window.Profiler.Snapshot);
            Assert.DoesNotContain("broken", window.Profiler.Status, StringComparison.Ordinal);

            Task third = window.OpenProfileSnapshotAsync("c.jfr");
            await Wait.UntilAsync(() => tokens.ContainsKey("c.jfr"), "the last read to begin");
            window.Close();
            Assert.True(tokens["c.jfr"].IsCancellationRequested);
            reads["c.jfr"].SetResult(Demo());
            await third;
            Assert.Same(later, window.Profiler.Snapshot);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFinalRecordingStillBeingReadDoesNotFollowTheWindowToAnotherWorkspace()
    {
        string first = TestFolders.Create("wayfarer-recorded-");
        string second = TestFolders.Create("wayfarer-next-");
        using StandIns processes = new();
        EditorWindow window = EditorApplication.CreateWindow(null);
        TaskCompletionSource<JvmProfileSnapshot> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkspaceTrust.Trust(first);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(first, Cancel);
            ProjectSession session = window.Session!;
            session.ProfilerTool = (_, _) => new ToldJcmd().Client;
            window.ReadProfile = (_, token) =>
            {
                started.TrySetResult();
                return pending.Task.WaitAsync(token);
            };
            await session.AttachProfilerAsync(new LocalJvmProcess(processes.Start().Id, "App", ""), cancellationToken: Cancel);
            await session.StopProfilingAsync();
            await Wait.UntilAsync(() => started.Task.IsCompleted, "the final recording read");
            await window.OpenWorkspaceAsync(second, Cancel);
            pending.SetResult(Run(10, 2));
            await Wait.UntilAsync(() => !window.Profiler.Status.StartsWith("Reading", StringComparison.Ordinal));
            Assert.Null(window.Profiler.Snapshot);
        }
        finally
        {
            pending.TrySetCanceled(Cancel);
            window.Close();
            WorkspaceTrust.TakeBack(first);
            TestFolders.Delete(first);
            TestFolders.Delete(second);
        }
    }

    [AvaloniaFact]
    public async Task AMethodOpensItsSourceAsksBetweenTwoAndStaysOutOfAnotherFolder()
    {
        string work = TestFolders.Create("wayfarer-profiled-source-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string one = Path.Combine(work, "one");
            string two = Path.Combine(work, "two");
            Directory.CreateDirectory(two);
            string Write(string set, string name)
            {
                string path = Path.Combine(one, "src", set, "java", "app", name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "package app;\n\nclass C {\n    void run() {}\n}\n");
                return path;
            }
            string only = Write("main", "Only.java");
            Write("main", "Both.java");
            string test = Write("test", "Both.java");
            ProfileOpenRequest Request(string cls)
            {
                JvmMethodId method = new(0, "app/" + cls, "run", "()V");
                return new(method, new JvmExecutionLocation(method, 4, 0, cls + ".java"));
            }

            await window.OpenProfiledAsync(Request("Only"));
            Assert.Equal("Open a folder to jump to this method's source.", window.StatusText);

            await window.OpenWorkspaceAsync(one, Cancel);
            await window.OpenProfiledAsync(Request("Only"));
            Assert.Equal(only, window.SourcePath);
            Assert.Equal(3, window.Editor.CaretPosition.Line);
            await window.OpenProfiledAsync(Request("Missing"));
            Assert.Equal("No source file was found for this method.", window.StatusText);

            await window.OpenProfiledAsync(Request("Both"));
            Assert.Equal(only, window.SourcePath);
            MenuItem[] choices = [.. window.ProfiledChoices!.Items.OfType<MenuItem>()];
            Assert.Equal([Path.Combine("src", "main", "java", "app", "Both.java"), Path.Combine("src", "test", "java", "app", "Both.java")], choices.Select(item => item.Header));
            choices[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(test, window.SourcePath);

            // The answer comes to the window's thread, which by then has another folder open.
            Task late = window.OpenProfiledAsync(Request("Only"));
            await window.OpenWorkspaceAsync(two, Cancel);
            await late;
            Assert.NotEqual(only, window.SourcePath);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(work);
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task ASnapshotOpensWithNoFolderAndTheFileIsLeftAlone()
    {
        string copy = Path.Combine(TestFolders.Create("wayfarer-open-jfr-"), "cpu-loop.jfr");
        File.Copy(Repo.At("tests", "fixtures", "profiling", "cpu-loop.jfr"), copy);
        long before = new FileInfo(copy).Length;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 900;
        window.Height = 600;
        window.Show();
        try
        {
            Assert.Null(window.Session);
            IdeAction open = window.Actions.Registry.All.Single(action => action.Id == AppActions.OpenProfileSnapshot);
            Assert.Null(open.WhyNot(new ActionContext(window.Editor, null)));
            Assert.Contains(window.ShowFindAction("Open Snapshot").Rows, action => action.Id == AppActions.OpenProfileSnapshot);
            Assert.Contains(window.ShowFindAction("Profiler").Rows, action => action.Id == AppActions.ShowProfiler);
            Assert.Contains(MainMenuPlaces.Of(AppActions.ShowProfiler), place => place.Path == "Tools");
            Assert.Contains(MainMenuPlaces.Of(AppActions.OpenProfileSnapshot), place => place.Path == "Tools");
            Assert.Contains(MainMenuPlaces.Of(AppActions.OpenProfileSnapshot), place => place.Path == "Run");
            Assert.Contains(ToolWindowIds.Profiler, ToolWindowIds.All);

            await window.OpenProfileSnapshotAsync(copy);
            Assert.True(window.Profiler.Snapshot!.Weight > 0);
            Assert.Equal(before, new FileInfo(copy).Length);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProfilerTablesAndTreesSortCopySourceAndExpandOrCollapseAll()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Profiler);
            ProfilerView view = window.Profiler;
            view.Show(Demo());
            await SettleAsync(view, window);

            // Call Tree: sortable titles, ExpandAll / CollapseAll, and Copy of a row's cells.
            Assert.True(view.HasTree);
            Assert.True(window.ToolDock[ToolWindowIds.Profiler].TreeShown?.Invoke() == true);
            view.ExpandAll();
            await SettleAsync(view, window);
            int expanded = view.Calls.Rows.Count;
            Assert.True(expanded > 12);
            view.CollapseAll();
            await SettleAsync(view, window);
            Assert.Single(view.Calls.Rows);
            view.ExpandAll();
            await SettleAsync(view, window);
            Assert.Equal(expanded, view.Calls.Rows.Count);

            // Sort Call Tree by Method ascending (worker-01 before worker-12), then descending (worker-12 before worker-01).
            Button callMethodTitle = TitleButton(view.Calls.Titles, 0);
            callMethodTitle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await SettleAsync(view, window);
            string[] ascWorkers = [.. view.Calls.Rows.Where(r => r.Depth == 1).Select(r => r.Node.Name)];
            Assert.Equal("worker-01", ascWorkers[0]);
            Assert.Equal("worker-12", ascWorkers[^1]);
            Assert.Equal("Method, sorted ascending", Avalonia.Automation.AutomationProperties.GetName(callMethodTitle));
            Assert.True(callMethodTitle.GetVisualDescendants().OfType<RowIcon>().Single().IsVisible);
            callMethodTitle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await SettleAsync(view, window);
            string[] descWorkers = [.. view.Calls.Rows.Where(r => r.Depth == 1).Select(r => r.Node.Name)];
            Assert.Equal("worker-12", descWorkers[0]);
            Assert.Equal("worker-01", descWorkers[^1]);
            Assert.Equal("Method, sorted descending", Avalonia.Automation.AutomationProperties.GetName(callMethodTitle));

            // Copy on the focused Call Tree writes the chosen row's cells separated by tabs.
            view.Calls.List.SelectedIndex = 0;
            await SettleAsync(view, window);
            Assert.True(view.Calls.List.ContainerFromIndex(0)?.Focus() == true);
            await SettleAsync(view, window);
            Assert.True(window.Actions.TryExecute(Passenger.Editor.EditorActions.Copy));
            await SettleAsync(view, window);
            string? copiedCall = await Passenger.Editor.ClipboardText.ReadAsync(window);
            Assert.NotNull(copiedCall);
            Assert.Contains("All threads\t100%\t672 samples", copiedCall, StringComparison.Ordinal);

            // Hot Spots: sortable by Method and F4 opens source.
            List<ProfileOpenRequest> sourced = [];
            view.OpenMethodRequested += (_, req) => sourced.Add(req);
            view.ShowPage(ProfilerPage.HotSpots);
            await SettleAsync(view, window);
            Assert.True(view.HasTree);
            view.HotSpotsGrid.Focus();
            view.HotSpotsGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = ListKeys.SourceKey, KeyModifiers = KeyModifiers.None });
            Assert.Single(sourced);

            // Flame Graph & GC have no tree: TreeShown is false so Expand All / Collapse All grey out.
            view.ShowPage(ProfilerPage.FlameGraph);
            await SettleAsync(view, window);
            Assert.False(view.HasTree);
            Assert.False(window.ToolDock[ToolWindowIds.Profiler].TreeShown?.Invoke() == true);

            // GC Collections: Copy writes the chosen row's cells separated by tabs, and title click sorts.
            view.ShowPage(ProfilerPage.Gc);
            await SettleAsync(view, window);
            Assert.False(view.HasTree);
            view.CollectionsGrid.Focus();
            await SettleAsync(view, window);
            Assert.True(window.Actions.TryExecute(Passenger.Editor.EditorActions.Copy));
            await SettleAsync(view, window);
            string? copiedGc = await Passenger.Editor.ClipboardText.ReadAsync(window);
            Table gcTable = view.CollectionsGrid.Table!;
            string expectedGc = string.Join('\t', Enumerable.Range(0, gcTable.ColumnCount).Select(c => gcTable.Cell(0, c)));
            Assert.Equal(expectedGc, copiedGc?.TrimEnd('\r', '\n'));
        }
        finally
        {
            window.Close();
        }
    }

    private static string[] GridCells(CellGrid grid) =>
        grid.Table is not { } table ? [] :
        [.. Enumerable.Range(0, table.RowCount).SelectMany(r => Enumerable.Range(0, table.ColumnCount).Select(c => table.Cell(r, c)))];

    private static Button TitleButton(ColumnTitles titles, int column) =>
        Assert.IsType<Button>(titles.Titles[column].FindAncestorOfType<Button>());

    private static ProfilerView View(JvmProfileSnapshot snapshot)
    {
        ProfilerView view = new();
        view.Show(snapshot);
        return view;
    }

    private static Window Host(ProfilerView view)
    {
        view.Width = 1200;
        view.Height = 800;
        view.Background = new SolidColorBrush(Color.Parse("#1C1E22"));
        return new Window
        {
            Width = 1200,
            Height = 800,
            Background = new SolidColorBrush(Color.Parse("#1C1E22")),
            Content = view,
        };
    }

    /// <summary>Lets what was asked for come, and lays it out.</summary>
    private static async Task SettleAsync(ProfilerView view, Window window)
    {
        for (int settle = 0; settle < 3; settle++)
        {
            await view.Idle;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    /// <summary>The words a person sees in a control.</summary>
    private static string[] Texts(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible && words.Bounds is { Width: > 0, Height: > 0 }).Select(words => words.Text).OfType<string>()];

    private static JvmProfileSnapshot Run(int samples, int threads) =>
        Run([.. Enumerable.Range(1, threads).Select(i => new ProfileThread(i, "t" + i, false))],
            [.. Enumerable.Range(0, samples).Select(i => new ProfileSample(i * 1_000_000L, (i % threads) + 1, 0, ProfileMetricKind.ExecutionSamples, 1, false, false))]);

    private static JvmProfileSnapshot Run(IReadOnlyList<ProfileThread> threads, IReadOnlyList<ProfileSample> samples) =>
        JvmProfileSnapshot.From(new ProfileRecording("run.jfr", false, 0, 0, 0, 0, 0, 0, threads,
            [new JvmExecutionLocation(new JvmMethodId(0, "app/App", "busy", "()V"), 12, 0, "App.java")], [[0]], samples, [], [], [], [], []), Cancel);

    private static ListBox List(Control root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<ListBox>(), box => AutomationProperties.GetName(box) == name && box.IsVisible);

    private static IEnumerable<string> Names(CallNode node)
    {
        Stack<CallNode> left = new();
        left.Push(node);
        while (left.TryPop(out CallNode? at))
        {
            yield return at.Name;
            foreach (CallNode child in at.Ordered)
            {
                left.Push(child);
            }
        }
    }

    private static JvmProfileSnapshot Demo()
    {
        JvmMethodId busy = new(0, "app/App", "busy", "()V");
        JvmMethodId valueOf = new(0, "java/lang/String", "valueOf", "(I)Ljava/lang/String;");
        JvmExecutionLocation busyAt = new(busy, 12, 0, "App.java");
        JvmExecutionLocation valueAt = new(valueOf, 100, 0, null);
        List<ProfileThread> threads = [];
        List<ProfileSample> samples = [];
        List<string?> types = [];
        List<bool> estimated = [];
        for (int i = 1; i <= 12; i++)
        {
            threads.Add(new ProfileThread(i, "worker-" + i.ToString("00"), false));
            long ms = (i - 1) * 10L;
            samples.Add(new ProfileSample(ms * 1_000_000, i, 0, ProfileMetricKind.ExecutionSamples, ms + 1, false, false));
            types.Add(null);
            estimated.Add(false);
        }
        samples.Add(new ProfileSample(5_000_000, 1, 0, ProfileMetricKind.AllocatedBytes, 5_000_000_000, false, false));
        types.Add("app.Widget");
        estimated.Add(false);
        GcId id = new(3);
        GcCollection collection = new(id, "G1 Young", "Allocation Failure", 4_000_000, 2_000_000, 1_500_000, 8_000_000, 3_000_000);
        GcPhasePause pause = new(id, "Pause Young", 4_000_000, 1_500_000);
        JfrEventTypeSummary events = new("jdk.ThreadPark", "Thread Park", 1, 1_500_000,
            [new JfrEventEntry(4_000_000, 1, 1_500_000, "timeout")]);
        ProfileRecording recording = new("demo.jfr", false, 0, 0, 0, 0, 0, 0, threads, [valueAt, busyAt], [[1, 0]], samples, types, estimated,
            [collection], [pause], [events]);
        return JvmProfileSnapshot.From(recording, Cancel);
    }
}
