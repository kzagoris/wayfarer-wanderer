using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>The profiler's Memory page, opening heap dumps without a folder or trust, Get Memory Snapshot's refusals and
/// private temp-file cleanup, and a live <c>jcmd GC.heap_dump</c> capture parsed into a <see cref="MemorySnapshot"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class MemorySnapshotsTests : IDisposable
{
    private const ulong Root = 0x100;

    private readonly string folder = TestFolders.Create("wayfarer-memory-");
    private readonly List<Process> started = [];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Golden => Repo.At("tests", "fixtures", "profiling", "synthetic-heap.hprof");

    public void Dispose()
    {
        foreach (Process process in started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
        }
        TestFolders.Delete(folder);
    }

    [AvaloniaFact]
    public async Task BiggestObjectsExpandsTheDominatorTreeAndPicturesIt()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, cancel: Cancel);
            view.Add(snapshot);
            window.Show();
            Settle(window);

            Assert.Equal(0, view.SnapshotTab);
            Assert.Contains(MemoryView.Estimated, Texts(view));
            DominatorRow hub = Assert.Single(view.BiggestRows, row => row.Node?.Type == "app.Hub");
            Assert.False(hub.IsExpanded);
            Assert.True(hub.Expands);

            view.Toggle(hub);
            Settle(window);
            Assert.True(hub.IsExpanded);
            DominatorRow box = Assert.Single(view.BiggestRows, row => row.Depth == 1 && row.Node?.Type == "app.Box");
            view.Toggle(box);
            Settle(window);
            Assert.True(box.IsExpanded);
            Assert.Equal(3, view.BiggestRows.Count(row => row.Depth == 2 && row.Node?.Type == "app.Box"));

            Picture(window, "memory-dominators", 1200, 800);

            // Closing removes the dominated rows again.
            view.Toggle(hub);
            Settle(window);
            Assert.False(hub.IsExpanded);
            Assert.DoesNotContain(view.BiggestRows, row => row.Depth > 0);

            // Expand All opens every level of a small tree in one listing; Collapse All leaves its top rows alone.
            view.ExpandAll();
            Settle(window);
            Assert.True(view.BiggestRows.Count < MemoryView.MostExpanded);
            Assert.All(view.BiggestRows, row => Assert.Equal(row.Expands, row.IsExpanded));
            view.CollapseAll();
            Settle(window);
            Assert.All(view.BiggestRows, row => Assert.Equal((0, false), (row.Depth, row.IsExpanded)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypesHistogramFiltersSortsAndRequestsClassSource()
    {
        MemoryView view = new();
        Window window = Host(view);
        List<string> opened = [];
        view.ClassOpenRequested += (_, name) => opened.Add(name);
        try
        {
            view.Add(await HprofReader.ReadAsync(Golden, cancel: Cancel));
            view.ShowTab(1);
            window.Show();
            Settle(window);

            Assert.Equal(1, view.SnapshotTab);
            Assert.True(view.FilterBox.IsVisible);
            Assert.Contains(view.TypeRows, type => type.BinaryName == "app/Node");
            Assert.Contains(view.TypeRows, type => type.BinaryName == "app/Box");
            Assert.Contains(view.TypeRows, type => type.BinaryName == "[I");

            Picture(window, "memory-types", 1200, 800);

            view.Filter = "box";
            Settle(window);
            Assert.Equal("app/Box", Assert.Single(view.TypeRows).BinaryName);
            Assert.Null(view.NoneFits);

            view.Filter = "no-such-class";
            Settle(window);
            Assert.Empty(view.TypeRows);
            Assert.Equal("No type fits the filter", view.NoneFits);

            view.Filter = "";
            Settle(window);
            HeapType node = Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node");
            Focus(view.TypesGrid, node, window);
            view.TypesGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = ListKeys.SourceKey, KeyModifiers = KeyModifiers.None });
            Assert.Equal(["app/Node"], opened);
            Assert.Equal("app/Node", MemoryView.SourceClass("[Lapp/Node;"));
            Assert.Null(MemoryView.SourceClass("[I"));

            // Clicking the Type title sorts Types ascending then descending.
            ColumnTitles typeTitles = view.TypesGrid.FindAncestorOfType<ScrollViewer>()!.GetVisualDescendants().OfType<ColumnTitles>().Single();
            Button typeTitle = Assert.IsType<Button>(typeTitles.Titles[0].FindAncestorOfType<Button>());
            typeTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await view.Idle;
            Settle(window);
            string firstAsc = view.TypeRows[0].Name;
            Assert.Equal("Type, sorted ascending", AutomationProperties.GetName(typeTitle));
            typeTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await view.Idle;
            Settle(window);
            Assert.NotEqual(firstAsc, view.TypeRows[0].Name);
            Assert.Equal(view.TypeRows.Select(t => t.Label).OrderDescending(StringComparer.Ordinal), view.TypeRows.Select(t => t.Label));

            // With the chosen row filtered out nothing is chosen, so Copy leaves the clipboard as it is.
            view.TypesGrid.Choose((0, 0), (0, 0));
            view.Filter = view.TypeRows[^1].Label;
            await view.Idle;
            Settle(window);
            Assert.NotEmpty(view.TypeRows);
            Assert.Empty(view.TypesGrid.ChosenText());
            await Passenger.Editor.ClipboardText.CopyAsync(window, "kept");
            view.TypesGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = Keystroke.Command });
            Settle(window);
            Assert.Equal("kept", await Passenger.Editor.ClipboardText.ReadAsync(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ObjectSetShowsObjectsShortestPathsAndKeyRetentionPaths()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            view.Add(await HprofReader.ReadAsync(Golden, cancel: Cancel));
            view.ShowTab(1);
            window.Show();
            Settle(window);

            Focus(view.TypesGrid, Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node"), window);
            view.TypesGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            await view.Idle;
            Settle(window);

            Assert.NotNull(view.Set);
            Assert.Equal("Snapshot #1 › app.Node", view.Trail);
            Assert.Equal(0, view.SetTab);
            Assert.Equal(2, view.ObjectRows.Count);
            Assert.False(view.PolicyBox.IsEnabled);

            // Objects table has Address column and sorts by Address when clicked.
            Assert.Equal("Address", view.ObjectsGrid.Table!.Header(1));
            ulong firstAddress = view.ObjectRows[0].Address;
            ColumnTitles objectTitles = view.ObjectsGrid.FindAncestorOfType<ScrollViewer>()!.GetVisualDescendants().OfType<ColumnTitles>().Single();
            Button addressTitle = Assert.IsType<Button>(objectTitles.Titles[1].FindAncestorOfType<Button>());
            addressTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            addressTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.NotEqual(firstAddress, view.ObjectRows[0].Address);
            Assert.Equal(view.ObjectRows.Select(o => o.Address).OrderDescending(), view.ObjectRows.Select(o => o.Address));
            Assert.Equal("Address, sorted descending", AutomationProperties.GetName(addressTitle));

            view.Filter = "0x";
            Settle(window);
            await view.Idle;
            Settle(window);
            Assert.Equal(2, view.ObjectRows.Count);

            view.Filter = "zzzz";
            Settle(window);
            await view.Idle;
            Settle(window);
            Assert.Empty(view.ObjectRows);
            Assert.Equal("No object fits the filter", view.NoneFits);

            view.Filter = "";
            Settle(window);
            await view.Idle;
            Settle(window);

            // Shortest Paths to Roots: built lazily off-thread, opened down to a GC root, supports ExpandAll / CollapseAll.
            view.ShowTab(1);
            await view.Idle;
            Settle(window);
            Assert.Equal(1, view.SetTab);
            Assert.False(view.FilterBox.IsVisible);
            Assert.True(view.HasTree);
            Assert.Contains(view.PathRows, row => row.Node.Root is not null);
            Assert.Contains(view.PathRows, row => row.Node.Text.Contains("Static field: app.Node.held", StringComparison.Ordinal));
            int pathRowsBefore = view.PathRows.Count;
            view.CollapseAll();
            Settle(window);
            Assert.True(view.PathRows.Count < pathRowsBefore);
            view.ExpandAll();
            Settle(window);
            Assert.True(view.PathRows.Count >= pathRowsBefore);

            Picture(window, "memory-object-set", 1200, 800);

            // Key Retention Paths: built lazily (reusing shortest paths), filterable by path text.
            view.ShowTab(2);
            await view.Idle;
            Settle(window);
            Assert.Equal(2, view.SetTab);
            Assert.True(view.FilterBox.IsVisible);
            Assert.NotEmpty(view.KeyPathRows);

            string firstWord = view.KeyPathRows[0].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            view.Filter = firstWord;
            Settle(window);
            Assert.NotEmpty(view.KeyPathRows);

            view.Filter = "unmatched-retention-path";
            Settle(window);
            Assert.Empty(view.KeyPathRows);
            Assert.Equal("No path fits the filter", view.NoneFits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReferencePolicyToggleRecomputesLiveObjectsAndKeepsOpenedSetPolicy()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
            int strongCount = snapshot.Objects;
            view.Add(snapshot);
            window.Show();
            Settle(window);

            Assert.Equal(HeapReferencePolicy.StrongOnly, view.Policy);
            Assert.Equal((int)HeapReferencePolicy.StrongOnly, view.PolicyBox.SelectedIndex);
            Assert.True(view.PolicyBox.IsEnabled);

            view.PolicyBox.SelectedIndex = (int)HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer;
            await view.Idle;
            Settle(window);

            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, view.Policy);
            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, snapshot.Policy);
            Assert.Equal(strongCount + 4, snapshot.Objects);

            // Opening an object set locks the policy until returning to the snapshot.
            view.ShowTab(1);
            Focus(view.TypesGrid, Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node"), window);
            view.TypesGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            await view.Idle;
            Settle(window);
            Assert.False(view.PolicyBox.IsEnabled);
            Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, view.Set!.Policy);

            Button back = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => button.Content as string == "Snapshot #1");
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.True(view.PolicyBox.IsEnabled);

            view.PolicyBox.SelectedIndex = (int)HeapReferencePolicy.StrongOnly;
            await view.Idle;
            Settle(window);
            Assert.Equal(strongCount, snapshot.Objects);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RapidPolicyReversalCancelsPendingIncludeWeakAndRestoresStrongOnly()
    {
        MemoryView view = new();
        Window window = Host(view);
        TaskCompletionSource startedIncludeWeak = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> cancelledIncludeWeak = new(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ComputePolicyOverride = (snap, asked, cancel) =>
        {
            if (asked == HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer)
            {
                // The wait handle can wake before cancellation callbacks run. Report what the worker observed.
                WaitHandle cancellation = cancel.WaitHandle;
                startedIncludeWeak.TrySetResult();
                cancelledIncludeWeak.TrySetResult(cancellation.WaitOne(TimeSpan.FromSeconds(30)));
                cancel.ThrowIfCancellationRequested();
            }
            return snap.ComputePolicy(asked, cancel);
        };
        try
        {
            MemorySnapshot snapshot = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
            int strongCount = snapshot.Objects;
            view.Add(snapshot);
            window.Show();
            Settle(window);

            // Start switching to IncludeWeak (blocks on worker), then immediately reverse back to StrongOnly.
            Task includeWeakTask = view.UseAsync(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer);
            await startedIncludeWeak.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            await view.UseAsync(HeapReferencePolicy.StrongOnly);
            bool wasCancelled = await cancelledIncludeWeak.Task.WaitAsync(Cancel);
            await includeWeakTask;
            await view.Idle;
            Settle(window);

            Assert.True(wasCancelled);
            Assert.Equal(HeapReferencePolicy.StrongOnly, view.Policy);
            Assert.Equal(HeapReferencePolicy.StrongOnly, snapshot.Policy);
            Assert.Equal(strongCount, snapshot.Objects);
            Assert.Equal(string.Empty, view.Waiting);
            Assert.NotEmpty(view.BiggestRows);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CompareWithShowsTypeDeltasDisambiguatesLoadersAndDrillsDown()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot older = await ItemsDumpAsync("older.hprof", perLoader: 2, noteCount: 1, firstLoader: 0x500);
            MemorySnapshot newer = await ItemsDumpAsync("newer.hprof", perLoader: 5, noteCount: 0, firstLoader: 0x900);
            view.Add(older);
            view.Add(newer);
            window.Show();
            Settle(window);

            await view.CompareWithAsync(older);
            await view.Idle;
            Settle(window);

            Assert.NotNull(view.Comparison);
            Assert.True(view.Comparison.HasDuplicates);
            TypeDelta[] loaders = [.. view.DeltaRows.Where(row => row.BinaryName == "app/Item").OrderBy(row => row.LoaderOrdinal)];
            Assert.Equal(2, loaders.Length);
            Assert.Equal(("app.Item (class loader #1)", 3, 2, 5), (loaders[0].Name, loaders[0].ObjectsDelta, loaders[0].OlderObjects, loaders[0].NewerObjects));
            Assert.Equal(("app.Item (class loader #2)", 3, 3, 6), (loaders[1].Name, loaders[1].ObjectsDelta, loaders[1].OlderObjects, loaders[1].NewerObjects));
            TypeDelta note = Assert.Single(view.DeltaRows, row => row.BinaryName == "app/Note");
            Assert.Equal((-1, 1, 0), (note.ObjectsDelta, note.OlderObjects, note.NewerObjects));

            Picture(window, "memory-compare", 1200, 800);

            // Toggle matching by class name only: both loaders merge into one row.
            CheckBox byName = Assert.Single(view.GetVisualDescendants().OfType<CheckBox>(), box => box.Content as string == "Match by class name only");
            byName.IsChecked = true;
            await view.Idle;
            Settle(window);

            TypeDelta merged = Assert.Single(view.DeltaRows, row => row.BinaryName == "app/Item");
            Assert.Equal(("app.Item", 6, 5, 11), (merged.Name, merged.ObjectsDelta, merged.OlderObjects, merged.NewerObjects));

            // Drill down into the newer snapshot's objects.
            Focus(view.DeltasGrid, merged, window);
            view.OpenDelta(newer: true);
            await view.Idle;
            Settle(window);
            Assert.NotNull(view.Set);
            Assert.Same(newer, view.Set.Snapshot);
            Assert.Equal(11, view.Set.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ComparisonTableFreezesFirstColumnAcrossNarrowAndWideWindows()
    {
        MemoryView view = new();
        Window window = Host(view);
        window.Width = 960;
        window.Height = 520;
        try
        {
            MemorySnapshot older = await ComparisonDumpAsync("compare-older.hprof", leakCount: 120, longCount: 10, extraBase: 4);
            MemorySnapshot newer = await ComparisonDumpAsync("compare-newer.hprof", leakCount: 1620, longCount: 710, extraBase: 8);
            view.Add(older);
            view.Add(newer);
            window.Show();
            Settle(window);

            await view.CompareWithAsync(older);
            await view.Idle;
            Settle(window);

            TypeDelta leaks = view.DeltaRows[0];
            Assert.Equal(("app.Leak", 1500, 120, 1620), (leaks.Name, leaks.ObjectsDelta, leaks.OlderObjects, leaks.NewerObjects));
            Assert.Equal("app.AnEntryWhoseTypeNameRunsLongerThanTheTypeColumnHasRoomForAtAnyWidth", view.DeltaRows[1].Name);

            CellGrid grid = view.DeltasGrid;
            ScrollViewer across = grid.FindAncestorOfType<ScrollViewer>()!;
            ScrollBar upright = grid.GetVisualChildren().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
            ColumnTitles deltaTitles = across.GetVisualDescendants().OfType<ColumnTitles>().Single();
            Control lastTitle = TitleOf(deltaTitles, 7);
            int leaking = view.DeltaRows.ToList().IndexOf(leaks);
            double[] edges = deltaTitles.Edges(across);

            // At a narrow window, the Type column keeps its minimum width, long names do not widen the table, and the vertical scrollbar stays at the right edge.
            Assert.True(edges[1] - edges[0] >= MemoryView.NameLeast - 1,
                $"At 960 wide the comparison's Type column has {edges[1] - edges[0]:0.#} pixels, under its least {MemoryView.NameLeast}");
            Assert.True(across.Extent.Width <= across.Viewport.Width + 0.5 || Math.Abs(edges[1] - edges[0] - MemoryView.NameLeast) < 1,
                $"At 960 wide the comparison is {across.Extent.Width:0.#} wide in {across.Viewport.Width:0.#} with its Type column at {edges[1] - edges[0]:0.#}, past its least {MemoryView.NameLeast}");
            Assert.True(AtRightEdge(upright, across),
                "At 960 wide the comparison's vertical scroll bar is not visible at the table's right edge");
            SaveOutputPicture(window, "memory-compare-unscrolled");

            // A 3-pixel scroll keeps every column shown because the frozen names' edge has not reached any column's right-aligned words yet.
            across.Offset = new Vector(3, 0);
            Settle(window);
            Assert.All(Enumerable.Range(1, 7), column => Assert.True(grid.WordsAt(leaking, column) is not null && TitleOf(deltaTitles, column).Clip is null,
                $"Scrolled sideways 3 pixels, column {column} clipped early while its words were still clear of the names"));

            // Partly scrolled: frozen column & title stay at the left edge, earlier columns drop whole, remaining columns stand whole clear of the names, and chosen mark stays in sight.
            double maxOffset = across.Extent.Width - across.Viewport.Width;
            Assert.True(maxOffset > 40, $"Expected horizontal overflow at 960 wide, got extent {across.Extent.Width:0.#} in viewport {across.Viewport.Width:0.#}");
            across.Offset = new Vector(Math.Round(maxOffset / 2), 0);
            Settle(window);
            SaveOutputPicture(window, "memory-compare-partly-scrolled");
            AssertGridFrozenAndWhole(grid, leaking, deltaTitles, across, expectSomeHidden: true, expectSomeShown: true);
            AssertGridChosenMarkBesideName(grid, leaking, across);

            // Fully scrolled to the very end via wheel: last column and title clear the vertical scrollbar, and Down does not shift the table sideways.
            Focus(grid, leaks, window);
            Point over = CentreOf(grid, window);
            for (int turn = 0; turn < 40 && across.Offset.X < across.Extent.Width - across.Viewport.Width - 0.5; turn++)
            {
                window.MouseWheel(over, new Vector(-1, 0));
                Settle(window);
            }
            Assert.True(across.Offset.X >= across.Extent.Width - across.Viewport.Width - 0.5,
                $"Expected sideways scroll to reach end {across.Extent.Width - across.Viewport.Width:0.#}, stopped at {across.Offset.X:0.#}");
            Assert.True(InSight(Drawn(grid, leaking, 7, across), across) && InSight(lastTitle, across),
                $"Scrolled to {across.Offset.X:0.#}, the last column is not whole in sight");
            Assert.True(AtRightEdge(upright, across),
                $"Scrolled to {across.Offset.X:0.#}, the vertical scroll bar left the right edge");
            Assert.True(ClearOf(Drawn(grid, leaking, 7, across).Right, upright, across) && ClearOf(EndOf(lastTitle, across), upright, across),
                $"Scrolled to end at 960 wide, the last column ends at {Drawn(grid, leaking, 7, across).Right:0.#} and its title at {EndOf(lastTitle, across):0.#}, under the vertical scroll bar at {upright.TranslatePoint(default, across)?.X:0.#}");
            SaveOutputPicture(window, "memory-compare-fully-scrolled");

            double scrolled = across.Offset.X;
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Settle(window);
            Assert.Equal([1], grid.ChosenRows);
            Assert.True(Math.Abs(across.Offset.X - scrolled) < 0.5,
                $"A key down shifted the comparison sideways from {scrolled:0.#} to {across.Offset.X:0.#}");
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Settle(window);

            AssertGridFrozenAndWhole(grid, leaking, deltaTitles, across, expectSomeHidden: true, expectSomeShown: true);
            AssertGridChosenMarkBesideName(grid, leaking, across);

            // Where the first column would take more than half the table's viewport, it does not freeze: the table scrolls as one so every column shows whole.
            window.Width = 560;
            Settle(window);
            Assert.True(across.Viewport.Width < 2 * MemoryView.NameLeast,
                $"Expected viewport ({across.Viewport.Width:0.#}) under 2 * NameLeast ({2 * MemoryView.NameLeast})");
            across.Offset = new Vector(across.Extent.Width - across.Viewport.Width, 0);
            Settle(window);
            Assert.All(Enumerable.Range(1, 7), column => Assert.True(grid.WordsAt(leaking, column) is not null && TitleOf(deltaTitles, column).Clip is null,
                $"At a very narrow viewport where the first column does not freeze, column {column} should not be clipped"));
            Rect scrolledName = Drawn(grid, leaking, 0, across);
            Assert.True(scrolledName.Left < -1, $"At a very narrow viewport, the first column should scroll off the left edge instead of freezing, but stood at {scrolledName.Left:0.#}");
            Rect narrowLast = Drawn(grid, leaking, 7, across);
            Assert.True(InSight(narrowLast, across) && ClearOf(narrowLast.Right, upright, across),
                $"At a very narrow viewport scrolled to end, the last column should be whole in sight and clear of the vertical scroll bar");

            // At a wide window, every column is whole in sight with no clipping, and the last column clears the vertical scroll bar.
            window.Width = 1400;
            Settle(window);
            Assert.All(Enumerable.Range(0, 8), column => Assert.True(grid.WordsAt(leaking, column) is not null && InSight(Drawn(grid, leaking, column, across), across),
                $"At 1400 wide, column {column} is out of sight or clipped"));
            Assert.True(AtRightEdge(upright, across), "At 1400 wide the vertical scroll bar is not at the right edge");
            Assert.True(ClearOf(Drawn(grid, leaking, 7, across).Right, upright, across) && ClearOf(EndOf(lastTitle, across), upright, across),
                $"At 1400 wide, the last column ends at {Drawn(grid, leaking, 7, across).Right:0.#} and its title at {EndOf(lastTitle, across):0.#}, under the vertical scroll bar at {upright.TranslatePoint(default, across)?.X:0.#}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AllMemoryTablesScrollSidewaysAndPlainTablesStayUnchanged()
    {
        MemoryView view = new();
        Window window = Host(view);
        // Right pane gets ~426 px: narrower than every memory table (444–548 px) yet >= 2 * NameLeast (400 px), so all freeze their first column.
        window.Width = 660;
        window.Height = 520;
        try
        {
            view.Add(await HprofReader.ReadAsync(Golden, cancel: Cancel));
            window.Show();
            Settle(window);

            // Biggest Objects
            AssertSidewaysTableFreezes(view.BiggestList, window);

            // Types, including EmptyState staying in sight while scrolled sideways
            view.ShowTab(1);
            Settle(window);
            ScrollViewer typesAcross = AssertSidewaysGridFreezes(view.TypesGrid, window);
            view.Filter = "no-such-class";
            Settle(window);
            Assert.Equal("No type fits the filter", view.NoneFits);
            EmptyState empty = view.GetVisualDescendants().OfType<EmptyState>().Single(e => e.IsEffectivelyVisible && e.Text == "No type fits the filter");
            Assert.True(empty.TranslatePoint(default, typesAcross) is { X: >= -0.5 }, "Empty state scrolled off screen");
            view.Filter = "";
            Settle(window);

            // Drill into ObjectSet: Objects, Shortest Paths to Roots, Key Retention Paths
            Focus(view.TypesGrid, Assert.Single(view.TypeRows, type => type.BinaryName == "app/Node"), window);
            view.TypesGrid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            await view.Idle;
            Settle(window);
            AssertSidewaysGridFreezes(view.ObjectsGrid, window);

            view.ShowTab(1);
            await view.Idle;
            Settle(window);
            AssertSidewaysTableFreezes(view.PathList, window);

            view.ShowTab(2);
            await view.Idle;
            Settle(window);
            AssertSidewaysGridFreezes(view.KeyPathsGrid, window);
        }
        finally
        {
            window.Close();
        }

        // Plain non-sideways ColumnTitles (used by ProjectStructureDialog, MavenLibraryDialog, EditableTable, ConflictsDialog) keep original layout with no sideways ScrollViewer or clipping.
        ColumnTitles plain = ColumnTitles.Of("*,110,130", ["Dependency", "Kind", "Scope"]);
        Grid plainRow = plain.Row(new TextBlock { Text = "junit-jupiter" }, new TextBlock { Text = "Library" }, new TextBlock { Text = "Test" });
        DockPanel panel = new() { Children = { plain, plainRow } };
        Window plainWindow = Host(panel);
        plainWindow.Width = 500;
        plainWindow.Height = 200;
        try
        {
            plainWindow.Show();
            Settle(plainWindow);
            Assert.Null(plain.FindAncestorOfType<ScrollViewer>());
            Assert.All(plainRow.Children, cell => Assert.Null(cell.Clip));
            Assert.Equal(110, plainRow.ColumnDefinitions[1].ActualWidth, 1);
            Assert.Equal(130, plainRow.ColumnDefinitions[2].ActualWidth, 1);
        }
        finally
        {
            plainWindow.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistogramOnlyFallbackForcesTypesTabAndShowsBanner()
    {
        MemoryView view = new();
        Window window = Host(view);
        try
        {
            MemorySnapshot counted = await HprofReader.ReadAsync(Golden, null, HeapReferencePolicy.StrongOnly, null, Cancel, fullGraphBytes: 1);
            Assert.True(counted.IsHistogramOnly);
            view.Add(counted);
            window.Show();
            Settle(window);

            Assert.Equal(1, view.SnapshotTab);
            Assert.Contains("Histogram only", view.Banner, StringComparison.Ordinal);
            Assert.False(view.PolicyBox.IsEnabled);
            Assert.NotEmpty(view.TypeRows);
            Assert.All(view.TypeRows, type => Assert.Null(type.RetainedBytes));

            view.ShowTab(0);
            Settle(window);
            Assert.Contains("This snapshot is a histogram only: it has no objects to look at.", Texts(view));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenHeapDumpWorksWithoutFolderOrTrustAndActionRefusesUntrusted()
    {
        string untrusted = TestFolders.Create("wayfarer-heap-untrusted-");
        File.WriteAllText(Path.Combine(untrusted, "App.java"), "class App { public static void main(String[] args) { } }");
        string renamed = Path.Combine(folder, "snapshot.dump");
        File.Copy(Golden, renamed);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        try
        {
            window.Show();
            Settle(window);

            // Registered in Tools & Run, searchable in Find Action, greyed with NoFolder before opening a workspace.
            IdeAction action = window.Actions.Registry.All.Single(item => item.Id == AppActions.MemorySnapshot);
            Assert.Equal(Refusals.NoFolder, action.WhyNot(new ActionContext(window.Editor, null)));
            Assert.Contains(window.ShowFindAction("Get Memory Snapshot").Rows, row => row.Id == AppActions.MemorySnapshot);
            Assert.Contains(MainMenuPlaces.Of(AppActions.MemorySnapshot), place => place.Path == "Tools");
            Assert.Contains(MainMenuPlaces.Of(AppActions.MemorySnapshot), place => place.Path == "Run");

            // Standalone open by extension with no folder open.
            await window.OpenProfileSnapshotAsync(Golden);
            await window.Profiler.Idle;
            Settle(window);
            Assert.True(window.ToolDock[ToolWindowIds.Profiler].IsShown);
            Assert.Equal(ProfilerPage.Memory, window.Profiler.Page);
            Assert.Single(window.Profiler.Memory.Snapshots);

            // Standalone open by magic header when renamed.
            await window.OpenProfileSnapshotAsync(renamed);
            await window.Profiler.Idle;
            Settle(window);
            Assert.Equal(2, window.Profiler.Memory.Snapshots.Count);

            // Untrusted workspace: live capture refused, offline open still allowed.
            await window.OpenWorkspaceAsync(untrusted, Cancel);
            ProjectSession session = window.Session!;
            Assert.False(session.IsTrusted);
            Assert.Equal(Refusals.Untrusted, action.WhyNot(new ActionContext(window.Editor, null)));
            Assert.Equal(Refusals.Untrusted, session.WhyNotMemorySnapshot);
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.TakeMemorySnapshotAsync(cancellationToken: Cancel));

            await window.OpenHeapDumpAsync(Golden);
            await window.Profiler.Idle;
            Assert.Equal(3, window.Profiler.Memory.Snapshots.Count);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(untrusted);
        }
    }

    /// <summary>A window asks whether the recorded JVM lives as the recording ends and lets go of its process on another thread.</summary>
    [Fact]
    public async Task ATargetIsAskedWhetherItLivesAsItsProcessIsLetGo()
    {
        for (int i = 0; i < 2000; i++)
        {
            Process process = Process.GetProcessById(Environment.ProcessId);
            // Its handle held from the start, as a recording holds it.
            _ = process.SafeHandle;
            VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(process, "Ending (1)", JvmRecordingOwnership.Attached);
            Assert.True(target.IsAlive);
            using Barrier together = new(2);
            Task letGo = Task.Run(() =>
            {
                together.SignalAndWait(Cancel);
                VerifiedJvmTarget.LetGo(process);
            }, Cancel);
            together.SignalAndWait(Cancel);
            while (target.IsAlive)
            {
            }
            await letGo;
        }
    }

    [Fact]
    public async Task HeapCaptureChecksDiskSpaceAndDeletesTempDumpEvenOnFailure()
    {
        string state = Path.Combine(folder, "state");
        using Process process = Process.GetCurrentProcess();
        VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(process, "Test (1)", JvmRecordingOwnership.Attached);
        FakeHeapJcmd good = new(Golden);
        JvmHeapCapture lowSpace = new(new JcmdClient("jcmd", good), state) { FreeBytes = _ => 1024 };
        ProfilerFailure full = await Assert.ThrowsAsync<ProfilerFailure>(() => lowSpace.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel));
        Assert.Contains("free space", full.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(good.Paths);

        JvmHeapCapture capture = new(new JcmdClient("jcmd", good), state) { FreeBytes = _ => 10L * 1024 * 1024 * 1024 };
        MemorySnapshot taken = await capture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel);
        Assert.Equal("Test (1)", taken.Source);
        Assert.False(taken.IsHistogramOnly);
        Assert.True(taken.Objects > 0);
        string dumped = Assert.Single(good.Paths);
        Assert.False(File.Exists(dumped));
        Assert.False(Directory.Exists(Path.GetDirectoryName(dumped)!));

        string badFile = Path.Combine(folder, "bad.hprof");
        await File.WriteAllTextAsync(badFile, "not a heap dump", Cancel);
        FakeHeapJcmd bad = new(badFile);
        JvmHeapCapture badCapture = new(new JcmdClient("jcmd", bad), state) { FreeBytes = _ => 10L * 1024 * 1024 * 1024 };
        await Assert.ThrowsAsync<ProfilerFileMisread>(() => badCapture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel));
        string badDumped = Assert.Single(bad.Paths);
        Assert.False(File.Exists(badDumped));
        Assert.False(Directory.Exists(Path.GetDirectoryName(badDumped)!));
    }

    [Fact]
    public async Task DeferredCleanupRemovesTempDumpOnceUnlockedAndSurfacesWarningWhilePending()
    {
        JvmHeapCapture.ResetPendingForTest();
        string state = Path.Combine(folder, "deferred-state");
        using CancellationTokenSource cancel = new();
        bool locked = true;
        Action<string> delete = dir =>
        {
            if (locked)
            {
                throw new IOException("simulated file held open by target JVM");
            }
            Directory.Delete(dir, recursive: true);
        };
        try
        {
            using Process process = Process.GetCurrentProcess();
            VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(process, "Cancelled (1)", JvmRecordingOwnership.Attached);
            FakeHeapJcmd cancellingJcmd = new(Golden) { OnBeforeReturn = cancel.Cancel };
            JvmHeapCapture lockedCapture = new(new JcmdClient("jcmd", cancellingJcmd), state)
            {
                FreeBytes = _ => 10L * 1024 * 1024 * 1024,
                DeleteFolder = delete,
                DeleteRetries = 1,
                DeleteRetryDelay = TimeSpan.Zero,
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                lockedCapture.TakeAsync(target, HeapReferencePolicy.StrongOnly, cancel.Token));

            string dumpPath = Assert.Single(cancellingJcmd.Paths);
            string dumpFolder = Path.GetDirectoryName(dumpPath)!;
            Assert.True(File.Exists(dumpPath));
            Assert.Contains(dumpFolder, JvmHeapCapture.PendingCleanupPaths);
            Assert.NotNull(JvmHeapCapture.CleanupWarningFor(state));

            // Still locked: retry keeps it queued and warning stays active.
            Assert.Contains(dumpFolder, JvmHeapCapture.RetryPendingDeletions(delete));
            Assert.True(Directory.Exists(dumpFolder));

            // Once target JVM releases the handle, deferred cleanup removes the temp file & folder and clears the warning.
            locked = false;
            Assert.DoesNotContain(dumpFolder, JvmHeapCapture.RetryPendingDeletions(delete));
            Assert.False(File.Exists(dumpPath));
            Assert.False(Directory.Exists(dumpFolder));
            Assert.Null(JvmHeapCapture.CleanupWarningFor(state));
        }
        finally
        {
            JvmHeapCapture.ResetPendingForTest();
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task MemorySnapshotRefusesWhileDebuggerHoldsTheJvmPaused()
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(cancel);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            ProjectSession session = window.Session!;
            session.Breakpoints.Add(new LineBreakpoint(module.Source, 11));
            Task running = session.DebugAsync(module.Launch(), useGiven: true);
            await session.WaitForDebugStopOrEndAsync(0, TimeSpan.FromSeconds(45), cancel);
            Assert.True(session.IsPaused, window.DebugTool.Status);

            Assert.Contains("paused", session.WhyNotMemorySnapshot, StringComparison.OrdinalIgnoreCase);
            IdeAction action = window.Actions.Registry.All.Single(item => item.Id == AppActions.MemorySnapshot);
            Assert.Contains("paused", action.WhyNot(new ActionContext(window.Editor, null)), StringComparison.OrdinalIgnoreCase);
            ProfilerFailure refused = await Assert.ThrowsAsync<ProfilerFailure>(() => session.TakeMemorySnapshotAsync(cancellationToken: cancel));
            Assert.Contains("paused", refused.Message, StringComparison.OrdinalIgnoreCase);

            await session.ResumeAsync(d => d.ContinueAsync());
            await running.WaitAsync(cancel);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    [Trait("Category", "JVM")]
    public async Task LiveJvmHeapDumpIsCapturedParsedAndDeleted()
    {
        string home = JdkEnvironment.Current.ToolingJvms().Select(jvm => jvm.Home)
            .First(candidate => File.Exists(Path.Combine(candidate, "bin", Tool("jcmd"))) && File.Exists(Path.Combine(candidate, "bin", Tool("javac"))));
        string src = Path.Combine(folder, "WayfarerHeapProbe.java");
        await File.WriteAllTextAsync(src, """
            public final class WayfarerHeapProbe {
                static final byte[] PAYLOAD = new byte[64 * 1024];
                static final WayfarerHeapProbe HOLDER = new WayfarerHeapProbe();

                public static void main(String[] args) throws Exception {
                    System.out.println("ready");
                    System.out.flush();
                    new java.util.concurrent.CountDownLatch(1).await();
                }
            }
            """, Cancel);
        ProcessStartInfo compile = new(Path.Combine(home, "bin", Tool("javac")), ["-d", folder, src])
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using (Process javac = Process.Start(compile)!)
        {
            string stderr = await javac.StandardError.ReadToEndAsync(Cancel);
            await javac.WaitForExitAsync(Cancel);
            Assert.True(javac.ExitCode == 0, stderr);
        }
        ProcessStartInfo run = new(Path.Combine(home, "bin", Tool("java")), ["-Xmx128m", "-cp", folder, "WayfarerHeapProbe"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        Process jvm = Process.Start(run)!;
        started.Add(jvm);
        string? ready = await jvm.StandardOutput.ReadLineAsync(Cancel);
        Assert.Equal("ready", ready);

        string state = Path.Combine(folder, "live-state");
        JcmdClient jcmd = JcmdClient.Locate([home]);
        JvmHeapCapture capture = new(jcmd, state);
        VerifiedJvmTarget target = VerifiedJvmTarget.Recorded(jvm, $"WayfarerHeapProbe ({jvm.Id})", JvmRecordingOwnership.Attached);
        MemorySnapshot snapshot = await capture.TakeAsync(target, HeapReferencePolicy.StrongOnly, Cancel);

        Assert.False(snapshot.IsHistogramOnly);
        Assert.True(snapshot.SizesEstimated);
        Assert.True(snapshot.Objects > 0);
        Assert.Contains(snapshot.Types, type => type.BinaryName == "WayfarerHeapProbe");
        Assert.Contains(snapshot.Types, type => type.BinaryName == "[B");
        Assert.NotNull(snapshot.Graph);
        Assert.NotEmpty(snapshot.Graph.Roots);

        // Temp .hprof file and its per-dump folder are deleted after parse.
        Assert.Empty(Directory.EnumerateFiles(state, "*.hprof", SearchOption.AllDirectories));
        Assert.True(!Directory.Exists(capture.Folder) || !Directory.EnumerateFileSystemEntries(capture.Folder, "*", SearchOption.AllDirectories).Any(entry => entry.EndsWith(".hprof", StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class FakeHeapJcmd(string source) : IChildProcessRunner
    {
        public List<string> Paths { get; } = [];

        public Action? OnBeforeReturn { get; init; }

        public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("GC.heap_dump", start.ArgumentList[1]);
            string path = start.ArgumentList[2].Trim('"');
            Paths.Add(path);
            File.Copy(source, path, overwrite: true);
            OnBeforeReturn?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, $"Heap dump file created [123 bytes in 0.01 secs]")], TimeSpan.Zero);
        }
    }

    private async Task<MemorySnapshot> ItemsDumpAsync(string name, int perLoader, int noteCount, ulong firstLoader)
    {
        HprofFile file = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/ClassLoader", super: 1)
            .Class(0x50, "app/Holder", super: 1, fields: [("a", HprofFile.Object), ("b", HprofFile.Object)])
            .Class(0x53, "app/Note", super: 1, fields: [("id", HprofFile.Long)])
            .Class(0x60, "[Ljava/lang/Object;", super: 1);
        file.Instance(firstLoader, 2).JniGlobal(firstLoader)
            .Instance(firstLoader + 0x100, 2).JniGlobal(firstLoader + 0x100)
            .Class(0x51, "app/Item", super: 1, loader: firstLoader, fields: [("id", HprofFile.Long)])
            .Class(0x52, "app/Item", super: 1, loader: firstLoader + 0x100, fields: [("id", HprofFile.Long)]);
        List<ulong> first = [];
        for (int i = 0; i < perLoader; i++)
        {
            ulong id = 0x1000 + (ulong)i;
            first.Add(id);
            file.Instance(id, 0x51, (HprofFile.Long, (ulong)i));
        }
        List<ulong> second = [];
        for (int i = 0; i < perLoader + 1; i++)
        {
            ulong id = 0x2000 + (ulong)i;
            second.Add(id);
            file.Instance(id, 0x52, (HprofFile.Long, (ulong)i));
        }
        List<ulong> notes = [];
        for (int i = 0; i < noteCount; i++)
        {
            ulong id = 0x3000 + (ulong)i;
            notes.Add(id);
            file.Instance(id, 0x53, (HprofFile.Long, (ulong)i));
        }
        file.Array(0x400, 0x60, [.. first, .. notes]).Array(0x401, 0x60, [.. second]);
        file.Instance(Root, 0x50, (HprofFile.Object, 0x400), (HprofFile.Object, 0x401)).Root(0x03, Root, 1, 1);
        string path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, file.Build(), Cancel);
        return await HprofReader.ReadAsync(path, cancel: Cancel);
    }

    private async Task<MemorySnapshot> ComparisonDumpAsync(string name, int leakCount, int longCount, int extraBase)
    {
        HprofFile file = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(0x50, "app/Holder", super: 1, fields: [("items", HprofFile.Object)])
            .Class(0x51, "app/Leak", super: 1, fields: [("a", HprofFile.Long), ("b", HprofFile.Long), ("c", HprofFile.Long), ("d", HprofFile.Long)])
            .Class(0x52, "app/AnEntryWhoseTypeNameRunsLongerThanTheTypeColumnHasRoomForAtAnyWidth", super: 1, fields: [("a", HprofFile.Long), ("b", HprofFile.Long), ("c", HprofFile.Long), ("d", HprofFile.Long)])
            .Class(0x60, "[Ljava/lang/Object;", super: 1);

        const int ExtraTypes = 28;
        for (int t = 0; t < ExtraTypes; t++)
        {
            file.Class((ulong)(0x70 + t), $"app/ExtraType{t + 1:00}", super: 1, fields: [("v", HprofFile.Long)]);
        }

        List<ulong> refs = [];
        ulong nextId = 0x10000;
        for (int i = 0; i < leakCount; i++)
        {
            ulong id = nextId++;
            refs.Add(id);
            file.Instance(id, 0x51, (HprofFile.Long, (ulong)i), (HprofFile.Long, (ulong)(i * 2)), (HprofFile.Long, 0), (HprofFile.Long, 0));
        }
        for (int i = 0; i < longCount; i++)
        {
            ulong id = nextId++;
            refs.Add(id);
            file.Instance(id, 0x52, (HprofFile.Long, (ulong)i), (HprofFile.Long, 0), (HprofFile.Long, 0), (HprofFile.Long, 0));
        }
        for (int t = 0; t < ExtraTypes; t++)
        {
            int count = extraBase + (t % 5);
            for (int i = 0; i < count; i++)
            {
                ulong id = nextId++;
                refs.Add(id);
                file.Instance(id, (ulong)(0x70 + t), (HprofFile.Long, (ulong)i));
            }
        }
        file.Array(0x400, 0x60, [.. refs]);
        file.Instance(Root, 0x50, (HprofFile.Object, 0x400)).Root(0x03, Root, 1, 1);
        string path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, file.Build(), Cancel);
        return await HprofReader.ReadAsync(path, cancel: Cancel);
    }

    private static ScrollViewer AssertSidewaysGridFreezes(CellGrid grid, Window window)
    {
        ScrollViewer across = grid.FindAncestorOfType<ScrollViewer>() ?? throw new InvalidOperationException($"{grid.Name ?? "grid"} is not wrapped in ColumnTitles.Across");
        ColumnTitles titles = across.GetVisualDescendants().OfType<ColumnTitles>().Single();
        Assert.True(across.Extent.Width > across.Viewport.Width + 0.5,
            $"Expected {AutomationProperties.GetName(grid)} to overflow horizontally (extent {across.Extent.Width:0.#}, viewport {across.Viewport.Width:0.#})");
        across.Offset = new Vector(across.Extent.Width - across.Viewport.Width, 0);
        Settle(window);
        AssertGridFrozenAndWhole(grid, 0, titles, across, expectSomeHidden: false, expectSomeShown: true);
        return across;
    }

    private static ScrollViewer AssertSidewaysTableFreezes(ListBox list, Window window)
    {
        ScrollViewer across = list.FindAncestorOfType<ScrollViewer>() ?? throw new InvalidOperationException($"{list.Name ?? "list"} is not wrapped in ColumnTitles.Across");
        ColumnTitles titles = across.GetVisualDescendants().OfType<ColumnTitles>().Single();
        Assert.True(across.Extent.Width > across.Viewport.Width + 0.5,
            $"Expected {AutomationProperties.GetName(list)} to overflow horizontally (extent {across.Extent.Width:0.#}, viewport {across.Viewport.Width:0.#})");
        across.Offset = new Vector(across.Extent.Width - across.Viewport.Width, 0);
        Settle(window);
        Control container = list.ContainerFromIndex(0) ?? throw new InvalidOperationException("First row is not realized");
        Grid row = container.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == titles.Titles.Count);
        AssertFrozenAndWhole(list, row, titles, across, expectSomeHidden: false, expectSomeShown: true);
        return across;
    }

    private static void AssertGridFrozenAndWhole(CellGrid grid, int row, ColumnTitles titles, ScrollViewer across, bool expectSomeHidden, bool expectSomeShown)
    {
        Rect name = Drawn(grid, row, 0, across);
        Rect title = Shown(TitleOf(titles, 0), across);
        foreach (Rect frozen in new[] { name, title })
        {
            Assert.True(frozen.Left >= -0.5 && frozen.Left <= ListRow.TextStart + Gaps.Wide && frozen.Width > 0,
                $"Scrolled sideways to {across.Offset.X:0.#}, {AutomationProperties.GetName(grid)}'s first column stands at {frozen.Left:0.#}, off the table's left edge");
        }
        int hidden = 0;
        int shown = 0;
        for (int column = 1; column < titles.Titles.Count; column++)
        {
            Rect? cellWords = grid.WordsAt(row, column);
            Control cellTitle = TitleOf(titles, column);
            Rect shownTitle = Shown(cellTitle, across);
            if (cellWords is null)
            {
                hidden++;
                Assert.True(shownTitle.Width <= 0,
                    $"Scrolled sideways to {across.Offset.X:0.#}, column {column} is gone in the rows but shown in the titles");
            }
            else
            {
                shown++;
                Rect drawn = Drawn(grid, row, column, across);
                Assert.True(drawn.Left >= name.Right - 1,
                    $"Scrolled sideways to {across.Offset.X:0.#}, column {column}'s words stand from {drawn.Left:0.#}, over the first column ending at {name.Right:0.#}");
                Assert.True(shownTitle.Width >= cellTitle.Bounds.Width - 0.5 && WordsFrom(cellTitle, across) >= title.Right - 1,
                    $"Scrolled sideways to {across.Offset.X:0.#}, column {column}'s title draws {shownTitle.Width:0.#} of {cellTitle.Bounds.Width:0.#}, words from {WordsFrom(cellTitle, across):0.#}, beside first title ending at {title.Right:0.#}");
            }
        }
        if (expectSomeHidden)
        {
            Assert.True(hidden > 0, $"Expected at least one scrolled-past column to be hidden at offset {across.Offset.X:0.#}");
        }
        if (expectSomeShown)
        {
            Assert.True(shown > 0, $"Expected at least one column to remain shown at offset {across.Offset.X:0.#}");
        }
    }

    private static void AssertGridChosenMarkBesideName(CellGrid grid, int row, ScrollViewer across)
    {
        Rect name = Drawn(grid, row, 0, across);
        Rect mark = grid.ChosenMarkAt(row) is { } bar && grid.TranslatePoint(bar.TopLeft, across) is { } at ? new Rect(at, bar.Size) : default;
        Assert.True(mark.Width > 0 && mark.X >= -0.5 && mark.Right <= name.Left + 0.5,
            $"Scrolled sideways to {across.Offset.X:0.#}, the chosen row's mark stands at {mark.X:0.#}, not beside its name at {name.Left:0.#}");
    }

    private static void AssertFrozenAndWhole(ListBox list, Grid row, ColumnTitles titles, ScrollViewer across, bool expectSomeHidden, bool expectSomeShown)
    {
        Control rowFirst = row.Children.Single(c => Grid.GetColumn(c) == 0);
        Control titleFirst = TitleOf(titles, 0);
        foreach (Control frozen in new[] { rowFirst, titleFirst })
        {
            Rect name = Shown(frozen, across);
            Assert.True(name.Left >= -0.5 && name.Left <= ListRow.TextStart + Gaps.Wide && name.Width > 0,
                $"Scrolled sideways to {across.Offset.X:0.#}, {AutomationProperties.GetName(list)}'s first column stands at {name.Left:0.#}, off the table's left edge");
            int hidden = 0;
            int shown = 0;
            foreach (Control cell in ((Grid)frozen.Parent!).Children.Where(c => Grid.GetColumn(c) > 0))
            {
                Rect number = Shown(cell, across);
                if (number.Width <= 0)
                {
                    hidden++;
                }
                else
                {
                    shown++;
                    double words = WordsFrom(cell, across);
                    Assert.True(number.Width >= cell.Bounds.Width - 0.5 && words >= name.Right - 1,
                        $"Scrolled sideways to {across.Offset.X:0.#}, column {Grid.GetColumn(cell)} draws {number.Width:0.#} of {cell.Bounds.Width:0.#}, words from {words:0.#}, beside first column ending at {name.Right:0.#}");
                }
            }
            if (expectSomeHidden)
            {
                Assert.True(hidden > 0, $"Expected at least one scrolled-past column to be hidden at offset {across.Offset.X:0.#}");
            }
            if (expectSomeShown)
            {
                Assert.True(shown > 0, $"Expected at least one column to remain shown at offset {across.Offset.X:0.#}");
            }
        }
    }

    private static void Focus(CellGrid grid, object row, Window window)
    {
        int at = Enumerable.Range(0, grid.Table!.RowCount).First(i => Equals(grid.Table.StandsFor(i), row));
        grid.Choose((at, 0), (at, 0));
        Settle(window);
        Assert.True(grid.Focus(), "The chosen row's table could not take keyboard focus");
    }

    private static Point CentreOf(Control control, Visual root) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root) ?? throw new InvalidOperationException("Control is off the window");

    private static Control TitleOf(ColumnTitles titles, int column) => (Control?)titles.Titles[column].FindAncestorOfType<Button>() ?? titles.Titles[column];

    private static Rect Drawn(CellGrid grid, int row, int column, Visual view) =>
        grid.WordsAt(row, column) is { } words && grid.TranslatePoint(words.TopLeft, view) is { } at ? new Rect(at, words.Size) : default;

    /// <summary>Whether a table's part lies whole within what its sideways scroller shows.</summary>
    private static bool InSight(Control part, ScrollViewer across) =>
        part.TranslatePoint(default, across) is { } at && InSight(new Rect(at, part.Bounds.Size), across);

    private static bool InSight(Rect drawn, ScrollViewer across) => drawn.X >= -0.5 && drawn.Right <= across.Viewport.Width + 0.5;

    /// <summary>Whether a cell ends left of the rows' upright scroll bar, which lies over what reaches it.</summary>
    private static bool ClearOf(double end, ScrollBar upright, ScrollViewer across) =>
        upright.TranslatePoint(default, across) is { } bar && end <= bar.X + 0.5;

    /// <summary>Where a cell's words begin in the table's view, as its text is laid.</summary>
    private static double WordsFrom(Control cell, Visual view)
    {
        TextBlock words = cell as TextBlock ?? cell.GetVisualDescendants().OfType<TextBlock>().First();
        return words.TranslatePoint(new Point(words.TextLayout.HitTestTextPosition(0).X, 0), view)?.X ?? throw new InvalidOperationException("The cell is off the table");
    }

    /// <summary>Where a cell ends in the table's view.</summary>
    private static double EndOf(Control cell, Visual view) =>
        cell.TranslatePoint(new Point(cell.Bounds.Width, 0), view)?.X ?? throw new InvalidOperationException("The cell is off the table");

    /// <summary>Where a cell draws in the table's view, past any part of it cut away.</summary>
    private static Rect Shown(Control cell, Visual view)
    {
        Rect drawn = cell.Clip is { } clip ? clip.Bounds : new Rect(cell.Bounds.Size);
        Point from = cell.TranslatePoint(drawn.TopLeft, view) ?? throw new InvalidOperationException("The cell is off the table");
        return new Rect(from, drawn.Size);
    }

    /// <summary>Whether a table's rows' upright scroll bar stands whole at the right edge of what its sideways scroller shows.</summary>
    private static bool AtRightEdge(ScrollBar upright, ScrollViewer across) =>
        upright.IsEffectivelyVisible && upright.TranslatePoint(default, across) is { } at && Math.Abs(at.X + upright.Bounds.Width - across.Viewport.Width) < 1;

    private static void SaveOutputPicture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is not { Length: > 0 } dir)
        {
            return;
        }
        Directory.CreateDirectory(dir);
        Settle(window);
        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static Window Host(Control view) => new()
    {
        Width = 1200,
        Height = 800,
        Background = new SolidColorBrush(Color.Parse("#1C1E22")),
        Content = view,
    };

    private static void Settle(Window window)
    {
        for (int settle = 0; settle < 3; settle++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static string[] Texts(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible && words.Bounds is { Width: > 0, Height: > 0 }).Select(words => words.Text).OfType<string>()];

    private static void Picture(Window window, string name, int width, int height)
    {
        string dir = Repo.At("artifacts", "profiler-pictures", "phase3");
        Directory.CreateDirectory(dir);
        using RenderTargetBitmap shot = new(new PixelSize(width, height), new Vector(96, 96));
        shot.Render(window);
        using FileStream png = File.Create(Path.Combine(dir, name + ".png"));
        shot.Save(png, PngBitmapEncoderOptions.Default);
        Assert.True(png.Length > 1000);
    }

    private static string Tool(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
}
