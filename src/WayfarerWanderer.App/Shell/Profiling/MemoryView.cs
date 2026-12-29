// From Passenger 873631443 src/Passenger.App/Profiling/MemoryView.cs, MIT (notices/Passenger/LICENSE): heap dumps in
// place of one run's snapshots, so any two compare and each can be a file; the dominator tree browsed (Biggest Objects);
// weaker references counted or not; a dump only counted by class; plain English words; async filtering/sorting via
// LatestWork (upstream c00b8bad7 declined).
using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;
using static WayfarerWanderer.App.Shell.Profiling.MemoryNavigation;
using Page = WayfarerWanderer.App.Shell.Profiling.MemoryNavigation.Page;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>A row of Biggest Objects: an object with those it alone keeps alive under it, or, after a level's first rows,
/// the one that lists more of them.</summary>
public sealed class DominatorRow : Observable, ITreeRow
{
    /// <summary>How many objects of a level are listed at a time: an array may hold a million.</summary>
    public const int Chunk = 200;

    private bool isExpanded;
    private List<DominatorRow>? below;

    internal DominatorRow(DominatorNode node, int depth, List<DominatorRow> level)
    {
        Node = node;
        Depth = depth;
        Level = level;
    }

    private DominatorRow(int left, int depth, List<DominatorRow> level)
    {
        Left = left;
        Depth = depth;
        Level = level;
    }

    /// <summary>The object; null on the row that lists more.</summary>
    public DominatorNode? Node { get; }

    /// <summary>How many objects of its level are not listed yet, on the row that lists more.</summary>
    public int Left { get; }

    public int Depth { get; }

    /// <summary>The rows it is one of.</summary>
    internal List<DominatorRow> Level { get; }

    public bool Expands => Node is { ChildCount: > 0 };

    public bool IsExpanded
    {
        get => isExpanded;
        internal set => Set(ref isExpanded, value);
    }

    /// <summary>The rows under it, the first of them made as it first opens.</summary>
    internal List<DominatorRow> Below => below ??= Node is null ? [] : LevelOf(Node.Children, Node.ChildCount, Depth + 1);

    /// <summary>A level's first rows, with one after them that lists more where there are more.</summary>
    internal static List<DominatorRow> LevelOf(Func<int, int, IReadOnlyList<DominatorNode>> some, int count, int depth)
    {
        List<DominatorRow> level = [];
        More(level, some, count, depth);
        return level;
    }

    /// <summary>The level's next rows, in place of the one that lists more.</summary>
    internal static IReadOnlyList<DominatorRow> More(List<DominatorRow> level, Func<int, int, IReadOnlyList<DominatorNode>> some, int count, int depth)
    {
        if (level.Count > 0)
        {
            level.RemoveAt(level.Count - 1);
        }
        int had = level.Count;
        level.AddRange(some(Chunk, had).Select(node => new DominatorRow(node, depth, level)));
        if (level.Count < count)
        {
            level.Add(new DominatorRow(count - level.Count, depth, level));
        }
        return level.GetRange(had, level.Count - had);
    }
}

/// <summary>A memory snapshot as the Memory page lists it, with whether it still keeps its objects as last read.</summary>
public sealed class SnapshotRow(MemorySnapshot snapshot) : Observable
{
    private string? gone = snapshot.Gone;

    public MemorySnapshot Snapshot { get; } = snapshot;

    /// <summary>Why its objects were let go of, or null while it keeps them.</summary>
    public string? Gone
    {
        get => gone;
        private set => Set(ref gone, value);
    }

    /// <summary>What it lacks, in a word or two, or null.</summary>
    public string? Lacks => Snapshot.IsHistogramOnly ? "Histogram only" : Gone is not null ? "Objects let go" : null;

    /// <summary>Reads again whether it keeps its objects.</summary>
    public void Follow() => Gone = Snapshot.Gone;
}

/// <summary>The profiler's Memory page: on the left the memory snapshots, taken of a running program or read from heap
/// dumps, Delete removing one; on the right the chosen one's biggest objects and its types, a comparison of two (Compare
/// with…), or an object set opened from any of them, with its objects, Shortest Paths to Roots and Key Retention Paths;
/// above it the trail of what was opened, to go back along, and the filter over the list shown. What takes a while on a
/// large heap is worked out off the UI thread, and the newest ask gives up the one before. It reads no file and asks no
/// JVM itself: the window does, and hands it what came of it.</summary>
public sealed class MemoryView : DockPanel
{
    private const double NumberWidth = 104;

    /// <summary>The least a table's first column keeps (a type's name, an object's, a path's), the table scrolling sideways
    /// where its place is narrower: a row's name is the first thing it shows, at the smallest window too.</summary>
    public const double NameLeast = 200;

    internal const string Estimated = "Sizes are estimated from serialized HPROF payloads.";
    private const string NoneYet = "Get a memory snapshot of the running program, or open a heap dump (.hprof).";

    private readonly KeptSnapshots kept;
    private readonly ObservableCollection<SnapshotRow> snapshots = [];
    private readonly ListBox snapshotList;
    private readonly Button take = new() { Content = "Get Memory Snapshot" };
    private readonly Button open = new() { Content = "Open Heap Dump…" };
    private readonly ComboBox policy = new() { VerticalAlignment = VerticalAlignment.Center, ItemsSource = PolicyNames };
    private readonly Border busy;
    private readonly TextBlock busyText = MutedText.Wrapped(string.Empty);
    private readonly Border banner;
    private readonly TextBlock bannerText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel crumbs = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock summary = MutedText.CaptionWrapped(string.Empty);
    private readonly TextBlock estimated = MutedText.CaptionWrapped(Estimated);
    private readonly EmptyState waiting = new();
    private readonly EmptyState noTree = new() { IsVisible = false, Margin = new Thickness(0, ListRow.Height, 0, 0) };
    private readonly TreeRows<DominatorRow> biggestRows = [];

    /// <summary>About how many rows Expand All opens the dominator tree to.</summary>
    internal const int MostExpanded = 2000;
    private readonly TreeList biggest;
    private readonly CellGrid types;
    private readonly CellGrid deltas;
    private readonly CellGrid objects;
    private readonly MeasuredTree<RetentionNode> paths;
    private readonly CellGrid keyPaths;
    private readonly TextBox filter = SearchBox.Finding("Filter types");

    /// <summary>What the filter holds over a snapshot's or a comparison's types, the same on every such page.</summary>
    private string typesFilter = string.Empty;

    /// <summary>What each table says in place of its rows where the filter leaves none.</summary>
    private readonly Dictionary<CellGrid, EmptyState> noneFits = [];

    /// <summary>Each table's rows in their order, before the filter narrows them.</summary>
    private IReadOnlyList<HeapType> typeOrder = [];
    private IReadOnlyList<TypeDelta> deltaOrder = [];
    private IReadOnlyList<RetentionPath> keyPathOrder = [];
    private int objectSort;
    private int keyPathSort;

    /// <summary>The object set whose objects are listed, or null.</summary>
    private ObjectSet? listedSet;

    /// <summary>The set whose objects the list holds now, a pass over another's still under way meanwhile.</summary>
    private ObjectSet? objectsShown;

    private readonly LatestWork opening = new();
    private readonly LatestWork filtering = new();
    private readonly LatestWork sorting = new();
    private readonly LatestWork loadingRetention = new();
    private long policyGeneration;
    internal Func<MemorySnapshot, HeapReferencePolicy, CancellationToken, MemorySnapshot.PolicyResult>? ComputePolicyOverride { get; set; }
    private readonly EmptyState pathsLoading = new("Finding shortest paths to roots…") { IsVisible = false, Margin = new Thickness(0, ListRow.Height, 0, 0) };
    private readonly EmptyState keyPathsLoading = new("Finding key retention paths…") { IsVisible = false, Margin = new Thickness(0, ListRow.Height, 0, 0) };
    private const int DefaultAsyncListThreshold = 256;
    internal int AsyncListThreshold { get; set; } = DefaultAsyncListThreshold;
    private readonly ToolTabs.Strip<int> snapshotTabs = new() { Margin = new Thickness(Gaps.Normal, 0, Gaps.Normal, Gaps.Tight), [DockProperty] = Dock.Top };
    private readonly ToolTabs.Strip<int> setTabs = new() { Margin = new Thickness(Gaps.Normal, 0, Gaps.Normal, Gaps.Tight), [DockProperty] = Dock.Top };
    private readonly Control biggestPage;
    private readonly Control typePage;
    private readonly DockPanel snapshotPage;
    private readonly Control deltaPage;
    private readonly DockPanel setPage;
    private readonly Control objectsPage;
    private readonly Control pathsPage;
    private readonly Control keyPathsPage;
    private readonly MemoryNavigation navigation = new();

    /// <summary>The snapshot's tab a person chose last, where the next opens too.</summary>
    private int snapshotTab;
    private int typeSort;
    private int deltaSort;
    private HeapReferencePolicy wanted = HeapReferencePolicy.StrongOnly;

    /// <summary>Set while the policy's choice is put to what is shown, which is no choice of the person's.</summary>
    private bool applying;

    public MemoryView() : this(null)
    {
    }

    /// <param name="kept">The snapshots it lists; a test gives a budget of its own.</param>
    internal MemoryView(KeptSnapshots? kept)
    {
        this.kept = kept ?? new KeptSnapshots();
        snapshotList = new ListBox { Classes = { StyleClasses.Tree }, ItemsSource = snapshots };
        AutomationProperties.SetName(snapshotList, "Memory snapshots");
        ReusedRows.Use(snapshotList, SnapshotCells);
        snapshotList.SelectionChanged += (_, _) =>
        {
            if (snapshotList.SelectedItem is SnapshotRow { Snapshot: var snapshot } && (navigation.Trail.Count == 0 || navigation.Trail[0] is not SnapshotPage { Snapshot: var shown } || shown != snapshot))
            {
                Go([PageOf(snapshot)]);
            }
        };
        ListKeys.Act(snapshotList, new ListActs
        {
            Remove = () =>
            {
                if (snapshotList.SelectedItem is SnapshotRow { Snapshot: var chosen })
                {
                    Remove(chosen);
                }
            },
        });
        ListMenus.Attach(snapshotList, () => snapshotList.SelectedItem is not SnapshotRow { Snapshot: var chosen } ? [] :
        [
            ListMenus.Remove("Delete Snapshot", () => Remove(chosen)),
        ]);

        AutomationProperties.SetName(take, "Get Memory Snapshot");
        AutomationProperties.SetName(open, "Open Heap Dump…");
        AutomationProperties.SetName(policy, "References");
        foreach (Control each in new Control[] { take, open, policy })
        {
            ToolTip.SetShowOnDisabled(each, true);
        }
        ToolTip.SetTip(open, "Open a Java heap dump (.hprof)");
        OfferSnapshot("No folder is open");
        take.Click += (_, _) => SnapshotRequested?.Invoke(this, EventArgs.Empty);
        open.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        policy.SelectionChanged += (_, _) =>
        {
            if (!applying && policy.SelectedIndex >= 0)
            {
                IdeErrors.Observe(UseAsync((HeapReferencePolicy)policy.SelectedIndex));
            }
        };
        ToolFlow bar = new() { Spacing = Gaps.Normal, Margin = new Thickness(Gaps.Tight, Gaps.Hair), Children = { take, open, ToolFlow.Spring(), MutedText.Caption("References:"), policy } };
        Button cancel = new() { Content = "Cancel", Classes = { StyleClasses.Link }, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(cancel, "Cancel memory snapshot");
        cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        SetDock(cancel, Dock.Right);
        busy = Strip(new DockPanel { HorizontalSpacing = Gaps.Normal, Children = { cancel, busyText } });
        banner = Strip(bannerText);
        Children.Add(ToolBars.Top(bar));
        Children.Add(busy);

        TypedText.Hear(filter, Narrow);
        // The trail, the filter and the actions a bar's height, what the page shows under them; in a narrow window, in rows.
        ToolFlow.SetFills(filter, SearchBox.InBar);
        ToolFlow head = new() { Spacing = Gaps.Small, Margin = new Thickness(Gaps.Wide, 0, Gaps.Normal, 0), MinHeight = ToolBars.Height, Children = { crumbs, ToolFlow.Spring(), filter, actions } };
        summary.Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Hair);
        estimated.Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Small);
        Border top = ToolBars.Top(new StackPanel { Children = { head, summary, estimated } });

        ColumnTitles biggestTable = ColumnTitles.OfNumbers(("Object", 0), ("Shallow (est.)", NumberWidth), ("Retained (est.)", NumberWidth + 16), ("% of Heap", NumberWidth));
        biggest = List<TreeList>("Biggest objects", () =>
        {
            TextBlock[] numbers = NumberCells(3);
            return biggestTable.Row([DominatorStep(), .. numbers]).Showing<DominatorRow>(row =>
            {
                if (row.Node is { } node)
                {
                    Put(numbers, Size(node.ShallowBytes), Size(node.RetainedBytes), (ShareOf(node.RetainedBytes), node.RetainedBytes));
                }
                else
                {
                    Put(numbers, (string.Empty, 0), (string.Empty, 0), (string.Empty, 0));
                }
            });
        });
        biggest.ItemsSource = biggestRows;
        TreeKeys.Attach<DominatorRow>(biggest, Toggle, OpenBiggest, new ListActs { Source = () => GoToSource(ChosenBiggest?.BinaryName) });
        ListMenus.Attach(biggest, () => ChosenBiggest is not { } node ? [] :
        [
            ListMenus.Open("Show Paths to Roots", () => OpenAt(node.Address)),
            SourceItem(node.BinaryName),
            ListMenus.Item("Copy Object", () => Copy(biggest, $"{node.Type} {HeapObject.IdOf(node.Address)}")),
        ]);
        biggestPage = new Panel { Children = { biggestTable.Across(biggest, NameLeast), noTree } };

        ColumnTitles typeTable = ColumnTitles.OfNumbers(("Type", 0), ("Objects", NumberWidth), ("Shallow (est.)", NumberWidth), ("Retained (est.)", NumberWidth + 16));
        types = Framed(typeTable.Sorting(SortTypes), "No type fits the filter", out typePage);
        AutomationProperties.SetName(types, "Types");
        types.RowActed += (_, _) => OpenType();
        types.RowSourced += (_, _) => GoToSource(ChosenIn<HeapType>(types)?.BinaryName);
        types.RowMenu = () => ChosenIn<HeapType>(types) is not { } type ? [] :
        [
            ListMenus.Open("Show Objects", OpenType, Snapshot?.WhyNoObjects),
            SourceItem(type.BinaryName),
            ListMenus.Item("Copy Name", () => Copy(types, type.Name)),
        ];
        snapshotTabs.Add(0, "Biggest Objects");
        snapshotTabs.Add(1, "Types");
        snapshotTabs.Chosen += (_, tab) =>
        {
            snapshotTab = tab;
            ShowSnapshotTab(tab);
        };
        snapshotPage = new DockPanel { Children = { snapshotTabs, new Panel { Children = { biggestPage, typePage } } } };

        const double DeltaWidth = 92;
        ColumnTitles deltaTable = ColumnTitles.OfNumbers(("Type", 0), ("Objects Δ", DeltaWidth), ("Bytes Δ", DeltaWidth), ("Retained Δ", DeltaWidth),
            ("Older Objects", DeltaWidth + 8), ("Older Bytes", DeltaWidth), ("Newer Objects", DeltaWidth + 8), ("Newer Bytes", DeltaWidth));
        deltas = Framed(deltaTable.Sorting(SortDeltas), "No type fits the filter", out deltaPage);
        AutomationProperties.SetName(deltas, "Compared types");
        deltas.RowActed += (_, _) => OpenDelta(newer: true);
        deltas.RowSourced += (_, _) => GoToSource(ChosenIn<TypeDelta>(deltas)?.BinaryName);
        deltas.RowMenu = () => Comparison is not { } compared || ChosenIn<TypeDelta>(deltas) is not { } type ? [] :
        [
            ListMenus.Open("Open Newer Objects", () => OpenDelta(newer: true), compared.Newer.WhyNoObjects),
            ListMenus.Item("Open Older Objects", () => OpenDelta(newer: false), compared.Older.WhyNoObjects),
            SourceItem(type.BinaryName),
        ];

        ColumnTitles objectTable = ColumnTitles.OfNumbers(("Object", 0), ("Address", NumberWidth + 16), ("Shallow (est.)", NumberWidth), ("Retained (est.)", NumberWidth + 16));
        objects = Framed(objectTable.Sorting(SortObjects), "No object fits the filter", out objectsPage);
        AutomationProperties.SetName(objects, "Objects");
        objects.RowActed += (_, _) => OpenObject();
        objects.RowSourced += (_, _) => GoToSource(ChosenIn<HeapObject>(objects)?.BinaryName);
        objects.RowMenu = () => ChosenIn<HeapObject>(objects) is not { } item ? [] :
        [
            ListMenus.Open("Show Paths to Roots", OpenObject),
            SourceItem(item.BinaryName),
            ListMenus.Item("Copy Object", () => Copy(objects, $"{item.Type} {item.Id}")),
        ];

        paths = new MeasuredTree<RetentionNode>(
            [
                new("Path", node => node.Text),
                new("Objects", node => Numbers.Said(node.Objects), Number: true, Width: NumberWidth, Value: node => node.Objects, Muted: node => node.Objects == 0),
                new("Retained (est.)", node => Sizes.Said(node.RetainedBytes), Number: true, Width: NumberWidth + 16, Value: node => node.RetainedBytes, Muted: node => node.RetainedBytes == 0),
            ],
            node => node.Children,
            new TreeLook<RetentionNode>
            {
                Named = "Shortest paths to roots",
                TopStrong = true,
                StrongBefore = node => node.Root is { } root ? root.KindName.Length : 0,
                Tip = node => node.Text,
                NameLeast = NameLeast,
                Order = TreeLook<RetentionNode>.AsGiven,
            });
        pathsPage = new Panel { Children = { paths.Table, pathsLoading } };

        ColumnTitles keyTable = ColumnTitles.OfNumbers(("Path", 0), ("Objects", NumberWidth), ("Retained (est.)", NumberWidth + 16));
        keyPaths = Framed(keyTable.Sorting(SortKeyPaths), "No path fits the filter", out keyPathsPage, keyPathsLoading);
        AutomationProperties.SetName(keyPaths, "Key retention paths");
        ListFilter.Over(filter, [types, deltas, objects, keyPaths], () => ShownGrid, enter: () => IdeErrors.Observe(EnterAsync()));

        setTabs.Add(0, "Objects");
        setTabs.Add(1, "Shortest Paths to Roots");
        setTabs.Add(2, "Key Retention Paths");
        setTabs.Chosen += (_, tab) => ShowSetTab(tab);
        setPage = new DockPanel { Children = { setTabs, new Panel { Children = { objectsPage, pathsPage, keyPathsPage } } } };

        waiting.ActionRequested += (_, action) => SnapshotRequested?.Invoke(this, EventArgs.Empty);
        DockPanel right = new() { Children = { top, banner, new Panel { Children = { snapshotPage, deltaPage, setPage, waiting } } } };
        Children.Add(new PaneSplit(snapshotList, right, "230,4,*"));
        ShowBusy(null);
        Show(null);
    }

    /// <summary>A snapshot of the running program was asked for.</summary>
    public event EventHandler? SnapshotRequested;

    /// <summary>A heap dump was asked to be opened.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>What is being read or taken was asked to stop.</summary>
    public event EventHandler? CancelRequested;

    /// <summary>The source of a class was asked for, by its name as the JVM has it: <c>app/Main$Item</c>.</summary>
    public event EventHandler<string>? ClassOpenRequested;

    /// <summary>The snapshots, the oldest first.</summary>
    public IReadOnlyList<MemorySnapshot> Snapshots => [.. snapshots.Select(r => r.Snapshot)];

    public IReadOnlyList<SnapshotRow> SnapshotRows => snapshots;

    public ListBox SnapshotList => snapshotList;

    /// <summary>The snapshot shown, or null.</summary>
    public MemorySnapshot? Snapshot => Current is SnapshotPage page ? page.Snapshot : null;

    /// <summary>The comparison shown, or null.</summary>
    public SnapshotComparison? Comparison => Current is ComparisonPage page ? page.Comparison : null;

    /// <summary>The object set shown, or null.</summary>
    public ObjectSet? Set => Current is SetPage page ? page.Set : null;

    /// <summary>The rows as listed now, as far as they are open and the filter leaves them.</summary>
    public IReadOnlyList<DominatorRow> BiggestRows => biggestRows;

    public IReadOnlyList<HeapType> TypeRows => RowsOf<HeapType>(types);

    public IReadOnlyList<TypeDelta> DeltaRows => RowsOf<TypeDelta>(deltas);

    public IReadOnlyList<HeapObject> ObjectRows => RowsOf<HeapObject>(objects);

    public IReadOnlyList<MeasuredRow<RetentionNode>> PathRows => paths.Rows;

    public IReadOnlyList<RetentionPath> KeyPathRows => RowsOf<RetentionPath>(keyPaths);

    private static IReadOnlyList<T> RowsOf<T>(CellGrid grid) => (grid.Table as ListedTable<T>)?.Items ?? [];

    private static T? ChosenIn<T>(CellGrid grid)
        where T : class => grid.ChosenRows.Count > 0 && RowsOf<T>(grid) is { } rows && grid.Caret.Row < rows.Count ? rows[grid.Caret.Row] : null;

    /// <summary>Chooses a row in its table: a snapshot's type, a comparison's, or an object set's object.</summary>
    public void Choose(object row)
    {
        CellGrid grid = row is TypeDelta ? deltas : row is HeapObject ? objects : types;
        if (grid.Table?.RowStandingFor(row) is { } at and >= 0)
        {
            grid.Choose((at, 0), (at, 0));
        }
    }

    private static void ChooseFirst(CellGrid grid)
    {
        if (grid.Table is { RowCount: > 0 })
        {
            grid.Choose((0, 0), (0, 0));
        }
    }

    /// <summary>Whether the Memory view currently displays a tree (Biggest Objects or Shortest Paths to Roots).</summary>
    public bool HasTree => (Current is SnapshotPage && SnapshotTab == 0 && biggestRows.Count > 0)
        || (Current is SetPage && SetTab == 1 && paths.Rows.Count > 0);

    public void ExpandAll()
    {
        if (Current is SetPage && SetTab == 1)
        {
            paths.ExpandAll();
        }
        else if (Current is SnapshotPage { Biggest: var top } && SnapshotTab == 0)
        {
            // The levels nearest the top first, as far as a tree is read: a heap's whole tree may be millions of rows.
            Queue<DominatorRow> left = new(top);
            for (int listed = top.Count; listed < MostExpanded && left.TryDequeue(out DominatorRow? row);)
            {
                if (row.Expands)
                {
                    row.IsExpanded = true;
                    listed += row.Below.Count;
                    foreach (DominatorRow under in row.Below)
                    {
                        left.Enqueue(under);
                    }
                }
            }
            RelistBiggest(top, biggest.SelectedItem as DominatorRow);
        }
    }

    public void CollapseAll()
    {
        if (Current is SetPage && SetTab == 1)
        {
            paths.CollapseAll();
        }
        else if (Current is SnapshotPage { Biggest: var top } && SnapshotTab == 0)
        {
            DominatorRow? chosen = biggest.SelectedItem as DominatorRow;
            while (chosen is not null && biggestRows.Holder(chosen) is { } over)
            {
                chosen = over;
            }
            foreach (DominatorRow row in biggestRows)
            {
                row.IsExpanded = false;
            }
            RelistBiggest(top, chosen);
        }
    }

    /// <summary>The dominator tree's rows listed again at once, as they are open now.</summary>
    private void RelistBiggest(IReadOnlyList<DominatorRow> top, DominatorRow? chosen)
    {
        biggestRows.Show([.. TreeRows<DominatorRow>.Shown(top, row => row.Below)]);
        biggest.SelectedItem = chosen;
    }

    /// <summary>The trail of what was opened, as its crumbs read: "Snapshot #2 › app.Item".</summary>
    public string Trail => string.Join(" › ", navigation.Trail.Select(p => p.Crumb));

    public string Summary => summary.Text ?? string.Empty;

    /// <summary>Why the snapshot shown is less than whole, or null.</summary>
    public string? Banner => banner.IsVisible ? bannerText.Text : null;

    /// <summary>What is being read or taken now, or what came of it, or null.</summary>
    public string? Busy => busy.IsVisible ? busyText.Text : null;

    /// <summary>What the page says while its work is under way, or why it shows nothing.</summary>
    public string Waiting => waiting.IsVisible ? waiting.Text ?? string.Empty : string.Empty;

    public string Filter
    {
        get => filter.Text ?? string.Empty;
        set => filter.Text = value;
    }

    public TextBox FilterBox => filter;

    /// <summary>What the list shown says in place of its rows, or null while it lists some.</summary>
    public string? NoneFits => noneFits.Values.FirstOrDefault(n => n.IsEffectivelyVisible)?.Text;

    /// <summary>Compare with…'s menu as last opened.</summary>
    public MenuFlyout? CompareMenu { get; private set; }

    public TreeList BiggestList => biggest;

    public CellGrid TypesGrid => types;

    public CellGrid DeltasGrid => deltas;

    public CellGrid ObjectsGrid => objects;

    internal TreeList PathList => paths.List;

    internal CellGrid KeyPathsGrid => keyPaths;

    /// <summary>The snapshot's tab shown: Biggest Objects (0) or Types (1).</summary>
    public int SnapshotTab => snapshotTabs.HasChoice ? snapshotTabs.Choice : -1;

    /// <summary>The object set's tab shown: its objects (0), Shortest Paths to Roots (1), Key Retention Paths (2).</summary>
    public int SetTab => setTabs.HasChoice ? setTabs.Choice : -1;

    /// <summary>Which references the next snapshot is to count by: what was chosen last.</summary>
    public HeapReferencePolicy Policy => wanted;

    internal Button TakeButton => take;

    internal ComboBox PolicyBox => policy;

    /// <summary>Done once nothing asked for is on its way.</summary>
    public Task Idle => SettledAsync();

    private static string[] PolicyNames => ["Strong only", "Include weak & finalizers"];

    /// <summary>Greys Get Memory Snapshot while none can be taken, its tip saying why; null gives it back.</summary>
    public void OfferSnapshot(string? whyNot)
    {
        take.IsEnabled = whyNot is null;
        string tip = whyNot ?? $"Dump the running program's heap and read it. {JvmHeapCapture.Notice}";
        if (!Equals(ToolTip.GetTip(take), tip))
        {
            ToolTip.SetTip(take, tip);
        }
    }

    /// <summary>Says what is being read or taken, over what is shown, with a way to stop it; null once it is over. With
    /// <paramref name="over"/> it says what came of it, until the next.</summary>
    public void ShowBusy(string? what, bool over = false)
    {
        busyText.Text = what;
        busy.IsVisible = what is not null;
        ((DockPanel)busy.Child!).Children[0].IsVisible = !over;
    }

    /// <summary>A snapshot taken or read: kept, listed and shown, the rows of those that let go of their objects for it
    /// saying so.</summary>
    public void Add(MemorySnapshot snapshot)
    {
        kept.Took(snapshot);
        SnapshotRow row = new(snapshot);
        snapshots.Add(row);
        foreach (SnapshotRow listed in snapshots)
        {
            listed.Follow();
        }
        snapshotList.SelectedItem = row;
    }

    /// <summary>Removes a snapshot: listed no more and its objects let go at once, what was opened from it going too, the
    /// snapshot after it (else before) shown in its place.</summary>
    public void Remove(MemorySnapshot snapshot)
    {
        int at = snapshots.ToList().FindIndex(r => r.Snapshot == snapshot);
        if (at < 0)
        {
            return;
        }
        kept.Remove(snapshot);
        bool shown = navigation.Trail.Any(p => p.Holds(snapshot));
        snapshots.RemoveAt(at);
        if (snapshots.Count == 0)
        {
            Go([]);
        }
        else if (shown)
        {
            MemorySnapshot next = snapshots[Math.Min(at, snapshots.Count - 1)].Snapshot;
            Go([PageOf(next)]);
            snapshotList.SelectedItem = snapshots.First(r => r.Snapshot == next);
        }
        else if (Current is SnapshotPage)
        {
            // Whether there is another to compare with may have changed.
            Show(Current);
        }
    }

    /// <summary>Puts every snapshot away, their objects let go.</summary>
    public void Clear()
    {
        foreach (SnapshotRow row in snapshots)
        {
            kept.Remove(row.Snapshot);
        }
        snapshots.Clear();
        ShowBusy(null);
        Go([]);
    }

    /// <summary>Compares the snapshot shown with another, the one taken first as the older, as Compare with…'s menu does.</summary>
    public Task CompareWithAsync(MemorySnapshot other) => CompareAsync(navigation.CompareWith(other));

    private Task CompareAsync(ComparisonRequest? request)
    {
        if (request is null)
        {
            return Task.CompletedTask;
        }
        Begin("Comparing the snapshots…");
        return opening.Start(cancel => Task.Run(() => request.Compare(cancel), cancel), Go);
    }

    /// <summary>Counts by another policy: the snapshot shown at once, and those to come. Computes off the UI thread without
    /// mutating the snapshot, then applies only if the request generation and active snapshot still match.</summary>
    internal async Task UseAsync(HeapReferencePolicy asked)
    {
        wanted = asked;
        // Always cancel any superseded policy recomputation before checking the snapshot's active policy
        // (so rapid StrongOnly -> IncludeWeak -> StrongOnly cancels the pending IncludeWeak worker).
        opening.Cancel();
        long askedGeneration = ++policyGeneration;
        if (Current is not SnapshotPage { Snapshot: var snapshot })
        {
            return;
        }
        if (snapshot.Policy == asked)
        {
            Show(Current);
            return;
        }
        Begin("Working out what keeps what…");
        await opening.Start<(MemorySnapshot.PolicyResult? Result, string? Why)>(cancel => Task.Run<(MemorySnapshot.PolicyResult?, string?)>(() =>
        {
            try
            {
                MemorySnapshot.PolicyResult result = ComputePolicyOverride is { } compute
                    ? compute(snapshot, asked, cancel)
                    : snapshot.ComputePolicy(asked, cancel);
                return (result, null);
            }
            catch (ProfilerFailure letGo)
            {
                return (null, letGo.Why);
            }
        }, cancel), come =>
        {
            if (askedGeneration != policyGeneration || Current is not SnapshotPage { Snapshot: var active } || active != snapshot)
            {
                return;
            }
            if (come.Result is { } computed)
            {
                snapshot.ApplyPolicy(computed);
                foreach (SnapshotRow listed in snapshots)
                {
                    listed.Follow();
                }
            }
            Go([PageOf(snapshot)]);
            if (come.Why is not null)
            {
                summary.Text = come.Why;
            }
        });
    }

    private Page? Current => navigation.Current;

    private CellGrid ShownGrid => Current switch
    {
        ComparisonPage => deltas,
        SetPage { Tab: 2 } => keyPaths,
        SetPage => objects,
        _ => types,
    };

    private async Task SettledAsync()
    {
        while (Array.Find([opening, filtering, sorting, loadingRetention], work => !work.Idle.IsCompleted) is { } under)
        {
            await under.Idle;
        }
    }

    /// <summary>Work for a page begun: the page gives way to what is under way.</summary>
    private void Begin(string what)
    {
        waiting.Text = what;
        waiting.Offer(null, null);
        foreach (Control page in new Control[] { snapshotPage, deltaPage, setPage })
        {
            page.IsVisible = false;
        }
        waiting.IsVisible = true;
    }

    /// <summary>Shows the last page of a trail, the trail's crumbs above it. Work for another page is given up.</summary>
    private void Go(IReadOnlyList<Page> pages)
    {
        policyGeneration++;
        opening.Cancel();
        filtering.Cancel();
        sorting.Cancel();
        loadingRetention.Cancel();
        navigation.Go(pages);
        Show(Current);
    }

    private void Show(Page? page)
    {
        crumbs.Children.Clear();
        for (int i = 0; i < navigation.Trail.Count; i++)
        {
            if (i > 0)
            {
                crumbs.Children.Add(MutedText.Caption("›"));
            }
            if (i == navigation.Trail.Count - 1)
            {
                crumbs.Children.Add(new TextBlock { Text = navigation.Trail[i].Crumb, Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center });
                continue;
            }
            int back = i + 1;
            Button crumb = new() { Content = navigation.Trail[i].Crumb, Classes = { StyleClasses.Link }, VerticalAlignment = VerticalAlignment.Center };
            crumb.Click += (_, _) => Go([.. navigation.Trail.Take(back)]);
            crumbs.Children.Add(crumb);
        }
        actions.Children.Clear();
        // Only an object set's own list reads its snapshot's objects, which it would hold on after; so does the tree.
        if (page is not SetPage)
        {
            listedSet = null;
            objectsShown = null;
            filtering.Cancel();
            loadingRetention.Cancel();
            pathsLoading.IsVisible = false;
            keyPathsLoading.IsVisible = false;
            objects.Table = null;
            paths.Show([]);
            keyPathOrder = [];
            keyPaths.Table = null;
        }
        if (page is not SnapshotPage)
        {
            biggestRows.Clear();
        }
        snapshotPage.IsVisible = page is SnapshotPage;
        deltaPage.IsVisible = page is ComparisonPage;
        setPage.IsVisible = page is SetPage;
        waiting.IsVisible = page is null;
        estimated.IsVisible = page is not null;
        waiting.Text = page is null ? NoneYet : null;
        waiting.Offer(page is null ? AppActions.MemorySnapshot : null, "Get Memory Snapshot");
        string? lacks = null;
        switch (page)
        {
            case SnapshotPage shown:
                MemorySnapshot snapshot = shown.Snapshot;
                string said = $"{CountOf(snapshot.Objects, "object")}, {Sizes.Said(snapshot.Bytes)}, of {CountOf(snapshot.Types.Count, "type")}. {snapshot.Source}, {Time(snapshot)}, read in {Took(snapshot.Took)}.";
                summary.Text = snapshot.LeftOutObjects == 0 ? said
                    : $"{said} {CountOf(snapshot.LeftOutObjects, "object")} ({Sizes.Said(snapshot.LeftOutBytes)}) {(snapshot.LeftOutObjects == 1 ? "is" : "are")} left out: no GC root keeps "
                        + (snapshot.LeftOutObjects == 1 ? "it." : "them.");
                lacks = snapshot.IsHistogramOnly ? $"Histogram only. {snapshot.HistogramReason}" : snapshot.Gone;
                noTree.Text = snapshot.IsHistogramOnly ? "This snapshot is a histogram only: it has no objects to look at." : snapshot.Gone;
                noTree.IsVisible = lacks is not null;
                biggestRows.Clear();
                biggestRows.InsertRange(0, TreeRows<DominatorRow>.Shown(shown.Biggest, row => row.Below));
                biggest.SelectedIndex = biggestRows.Count > 0 ? 0 : -1;
                typeSort = 0;
                Mark(types, typeSort);
                typeOrder = snapshot.Types;
                AutomationProperties.SetName(types, snapshot.Name);
                Narrow(types, typeOrder, (type, word) => Has(type.Label, word), typesFilter);
                ChooseFirst(types);
                Button compare = Action("Compare with…", () => ShowCompareMenu(snapshot));
                ToolTip.SetShowOnDisabled(compare, true);
                ToolButtons.Grey(compare, snapshots.Count > 1 ? null : "There is no other snapshot to compare it with", "Compare the types of this snapshot with another's");
                ShowSnapshotTab(lacks is null ? snapshotTab : 1);
                break;
            case ComparisonPage { Comparison: var comparison }:
                long objectsDelta = comparison.Types.Sum(type => (long)type.ObjectsDelta);
                long bytesDelta = comparison.Types.Sum(type => type.BytesDelta);
                summary.Text = $"{Signed(objectsDelta, Numbers.Said).Said} objects, {Signed(bytesDelta, Sizes.Said).Said}. "
                    + $"Older: {comparison.Older.Name} ({comparison.Older.Source}). Newer: {comparison.Newer.Name} ({comparison.Newer.Source})."
                    + (comparison.HasDuplicates && comparison.Matching == ClassMatching.ByLoader ? " Classes of one name are matched by the order their class loaders loaded them in." : string.Empty);
                lacks = comparison.Inexact;
                deltaSort = 0;
                Mark(deltas, deltaSort);
                deltaOrder = comparison.Types;
                AutomationProperties.SetName(deltas, $"{comparison.Older.Name} to {comparison.Newer.Name}");
                Narrow(deltas, deltaOrder, (type, word) => Has(type.Name, word), typesFilter);
                ChooseFirst(deltas);
                if (comparison.HasDuplicates)
                {
                    CheckBox byName = new() { Content = "Match by class name only", IsChecked = comparison.Matching == ClassMatching.ByBinaryName, VerticalAlignment = VerticalAlignment.Center };
                    byName.IsCheckedChanged += (_, _) => IdeErrors.Observe(CompareAsync(navigation.Rematch(
                        byName.IsChecked == true ? ClassMatching.ByBinaryName : ClassMatching.ByLoader)));
                    actions.Children.Add(byName);
                }
                foreach ((string title, bool newer, string? why) in new[]
                {
                    ("Open Older Objects", false, comparison.Older.WhyNoObjects), ("Open Newer Objects", true, comparison.Newer.WhyNoObjects),
                })
                {
                    Button objectsOf = Action(title, () => OpenDelta(newer));
                    ToolTip.SetShowOnDisabled(objectsOf, true);
                    ToolButtons.Grey(objectsOf, why);
                }
                break;
            case SetPage set:
                summary.Text = $"{CountOf(set.Set.Count, "object")} of {Sizes.Said(set.Set.Bytes)}, retaining {Sizes.Said(set.Set.RetainedBytes)} together. {set.Set.Snapshot.Name}"
                    + (set.Set.Policy == HeapReferencePolicy.StrongOnly ? "." : ", weak, soft, phantom and finalizer references included.");
                listedSet = set.Set;
                objectSort = 0;
                keyPathSort = 0;
                Mark(objects, objectSort);
                Mark(keyPaths, keyPathSort);
                AutomationProperties.SetName(objects, set.Set.Title);
                NarrowObjects(set.ObjectsFilter, chooseFirst: true);
                if (set.Paths is { } existingPaths)
                {
                    pathsLoading.IsVisible = false;
                    ShowPaths(existingPaths);
                }
                else
                {
                    paths.Show([]);
                }
                if (set.KeyPaths is { } existingKeyPaths)
                {
                    keyPathsLoading.IsVisible = false;
                    keyPathOrder = existingKeyPaths;
                    NarrowKeyPaths(set.KeyPathsFilter);
                }
                else
                {
                    keyPathOrder = [];
                    keyPaths.Table = null;
                    noneFits[keyPaths].IsVisible = false;
                }
                ShowSetTab(set.Tab);
                break;
            default:
                summary.Text = null;
                break;
        }
        summary.IsVisible = page is not null;
        bannerText.Text = lacks;
        banner.IsVisible = lacks is not null;
        ShowPolicy();
        ShowFilter();
    }

    /// <summary>The policy of the snapshot shown, to change on its own page alone: what was opened from it keeps to the one
    /// it was opened by.</summary>
    private void ShowPolicy()
    {
        applying = true;
        policy.SelectedIndex = (int)(Current switch
        {
            SnapshotPage { Snapshot: { WhyNoObjects: null } snapshot } => snapshot.Policy,
            SetPage set => set.Set.Policy,
            _ => wanted,
        });
        applying = false;
        string? why = Current switch
        {
            SnapshotPage { Snapshot: var snapshot } => snapshot.WhyNoObjects,
            null => null,
            _ => "Go back to the snapshot to change which references count",
        };
        policy.IsEnabled = why is null;
        ToolTip.SetTip(policy, why ?? "Choose whether weak, soft, phantom and finalizer references keep what they refer to alive");
    }

    /// <summary>The filter typed in over the list shown: what it holds kept as that list's own, which it narrows.</summary>
    private void Narrow()
    {
        switch (Current)
        {
            case SnapshotPage:
                typesFilter = Filter;
                Narrow(types, typeOrder, (type, word) => Has(type.Label, word), typesFilter);
                break;
            case ComparisonPage:
                typesFilter = Filter;
                Narrow(deltas, deltaOrder, (type, word) => Has(type.Name, word), typesFilter);
                break;
            case SetPage { Tab: 0 } set:
                navigation.Update(set with { ObjectsFilter = Filter });
                NarrowObjects(Filter);
                break;
            case SetPage { Tab: 2 } set:
                navigation.Update(set with { KeyPathsFilter = Filter });
                NarrowKeyPaths(Filter);
                break;
        }
    }

    private static string[] Split(string typed) => typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>A table given the rows of <paramref name="order"/> that hold every word of <paramref name="typed"/>.
    /// Runs off the UI thread behind a generation-guarded cancellable worker for large lists.</summary>
    private void Narrow<T>(CellGrid grid, IReadOnlyList<T> order, Func<T, string, bool> fits, string typed)
    {
        filtering.Cancel();
        string[] words = Split(typed);
        if (words.Length == 0)
        {
            Narrowed(grid, order.Count, order);
            return;
        }
        if (order.Count < AsyncListThreshold)
        {
            Narrowed(grid, order.Count, [.. order.Where(row => words.All(word => fits(row, word)))]);
            return;
        }
        IReadOnlyList<T> snapshotOrder = order;
        IdeErrors.Observe(filtering.Start(cancel => Task.Run<IReadOnlyList<T>>(() =>
        {
            List<T> matched = [];
            for (int i = 0; i < snapshotOrder.Count; i++)
            {
                if ((i & 0xFFF) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
                T row = snapshotOrder[i];
                bool ok = true;
                for (int w = 0; w < words.Length; w++)
                {
                    if (!fits(row, words[w]))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                {
                    matched.Add(row);
                }
            }
            return matched;
        }, cancel), rows =>
        {
            if (ReferenceEquals(CurrentOrderOf(grid), snapshotOrder))
            {
                Narrowed(grid, snapshotOrder.Count, rows);
            }
        }));
    }

    private object CurrentOrderOf(CellGrid grid) =>
        grid == types ? typeOrder
        : grid == deltas ? deltaOrder
        : grid == keyPaths ? keyPathOrder
        : Array.Empty<object>();

    /// <summary>The object set's objects holding every word typed, made as the table asks for them, as the set's own are:
    /// found off the window's thread, a set's objects being as many as millions, the latest key's pass ending any earlier
    /// one; with no word typed, the set's own at once.</summary>
    private void NarrowObjects(string typed, bool chooseFirst = false)
    {
        filtering.Cancel();
        if (listedSet is not { } set)
        {
            return;
        }
        string[] words = Split(typed);
        int sort = objectSort;
        if (words.Length == 0 && (sort == 0 || set.Count < AsyncListThreshold))
        {
            ListObjects(set, OrderObjects(set, set.Objects, sort, CancellationToken.None), chooseFirst);
            return;
        }
        if (!ReferenceEquals(objectsShown, set))
        {
            objectsShown = null;
            objects.Table = null;
            noneFits[objects].IsVisible = false;
        }
        IdeErrors.Observe(filtering.Start(cancel => Task.Run(() => OrderObjects(set, words.Length == 0 ? set.Objects : set.ObjectsHolding(words, cancel), sort, cancel), cancel), rows =>
        {
            if (ReferenceEquals(listedSet, set))
            {
                ListObjects(set, rows, chooseFirst);
            }
        }));
    }

    /// <summary>The set's objects by the column chosen (<see cref="objectSort"/>), still made as the table asks for them.</summary>
    private static IReadOnlyList<HeapObject> OrderObjects(ObjectSet set, IReadOnlyList<HeapObject> source, int sort, CancellationToken cancel) =>
        sort == 0 ? source : set.Ordered(source, (HeapObjectOrder)(Math.Abs(sort) - 1), reversed: sort < 0, cancel);

    private void ListObjects(ObjectSet set, IReadOnlyList<HeapObject> rows, bool chooseFirst)
    {
        objectsShown = set;
        Narrowed(objects, set.Count, rows);
        if (chooseFirst)
        {
            ChooseFirst(objects);
        }
    }

    private void NarrowKeyPaths(string typed) => Narrow(keyPaths, keyPathOrder, (path, word) => Has(path.Text, word), typed);

    private static readonly TableColumn<HeapType>[] TypeColumns =
    [
        new("Type", t => t.Label),
        new("Objects", t => Numbers.Said(t.Count), Number: true, Muted: t => t.Count == 0),
        new("Shallow (est.)", t => Sizes.Said(t.Bytes), Number: true, Muted: t => t.Bytes == 0),
        new("Retained (est.)", t => t.RetainedBytes is { } r ? Sizes.Said(r) : "—", Number: true, Muted: t => (t.RetainedBytes ?? 0) == 0),
    ];

    private static readonly TableColumn<TypeDelta>[] DeltaColumns =
    [
        new("Type", t => t.Name),
        new("Objects Δ", t => Signed(t.ObjectsDelta, Numbers.Said).Said, Number: true, Muted: t => t.ObjectsDelta == 0),
        new("Bytes Δ", t => Signed(t.BytesDelta, Sizes.Said).Said, Number: true, Muted: t => t.BytesDelta == 0),
        new("Retained Δ", t => t.RetainedDelta is { } retained ? Signed(retained, Sizes.Said).Said : "—", Number: true, Muted: t => (t.RetainedDelta ?? 0) == 0),
        new("Older Objects", t => Numbers.Said(t.OlderObjects), Number: true, Muted: t => t.OlderObjects == 0),
        new("Older Bytes", t => Sizes.Said(t.OlderBytes), Number: true, Muted: t => t.OlderBytes == 0),
        new("Newer Objects", t => Numbers.Said(t.NewerObjects), Number: true, Muted: t => t.NewerObjects == 0),
        new("Newer Bytes", t => Sizes.Said(t.NewerBytes), Number: true, Muted: t => t.NewerBytes == 0),
    ];

    private static readonly TableColumn<HeapObject>[] ObjectColumns =
    [
        new("Object", o => o.Type),
        new("Address", o => o.Id, Number: true, Muted: _ => true),
        new("Shallow (est.)", o => Sizes.Said(o.Bytes), Number: true, Muted: o => o.Bytes == 0),
        new("Retained (est.)", o => Sizes.Said(o.RetainedBytes), Number: true, Muted: o => o.RetainedBytes == 0),
    ];

    private static readonly TableColumn<RetentionPath>[] KeyPathColumns =
    [
        new("Path", p => p.Text),
        new("Objects", p => Numbers.Said(p.Objects), Number: true, Muted: p => p.Objects == 0),
        new("Retained (est.)", p => Sizes.Said(p.RetainedBytes), Number: true, Muted: p => p.RetainedBytes == 0),
    ];

    /// <summary>A table given the rows the filter leaves of <paramref name="all"/>, the row chosen kept chosen where it is
    /// left; where none is, the table says so in their place.</summary>
    private void Narrowed<T>(CellGrid grid, int all, IReadOnlyList<T> rows)
    {
        if (!ReferenceEquals(RowsOf<T>(grid), rows))
        {
            grid.Table = rows switch
            {
                IReadOnlyList<HeapType> listed => new ListedTable<HeapType>(TypeColumns, listed, t => t.Label, t => t),
                IReadOnlyList<TypeDelta> listed => new ListedTable<TypeDelta>(DeltaColumns, listed, t => t.Name, t => t),
                IReadOnlyList<HeapObject> listed => new ListedTable<HeapObject>(ObjectColumns, listed, o => o.Type, o => o),
                IReadOnlyList<RetentionPath> listed => new ListedTable<RetentionPath>(KeyPathColumns, listed, p => p.Text, p => p),
                _ => throw new ArgumentException($"No table lists {typeof(T).Name}", nameof(rows)),
            };
        }
        noneFits[grid].IsVisible = rows.Count == 0 && all > 0;
    }

    /// <summary>Enter in the filter: opens the table's chosen row, else its first, once the table follows the words typed.</summary>
    private async Task EnterAsync()
    {
        Page? asked = Current;
        await filtering.Idle;
        if (asked is null || Current?.Crumb != asked.Crumb)
        {
            return;
        }
        CellGrid grid = ShownGrid;
        if (grid.ChosenRows.Count == 0)
        {
            ChooseFirst(grid);
        }
        if (grid == types)
        {
            OpenType();
        }
        else if (grid == deltas)
        {
            OpenDelta(newer: true);
        }
        else if (grid == objects)
        {
            OpenObject();
        }
    }

    /// <summary>The filter shown over a list it narrows, named for that list's rows and holding what was typed over it; none
    /// over a tree, whose rows only mean something under those before them, nor where no page is.</summary>
    private void ShowFilter()
    {
        (bool shown, string name, string typed) = Current switch
        {
            SnapshotPage when snapshotTabs.HasChoice && snapshotTabs.Choice == 1 => (true, "Filter types", typesFilter),
            ComparisonPage => (true, "Filter types", typesFilter),
            SetPage { Tab: 0 } set => (true, "Filter objects", set.ObjectsFilter),
            SetPage { Tab: 2 } set => (true, "Filter paths", set.KeyPathsFilter),
            _ => (false, "Filter types", typesFilter),
        };
        filter.IsVisible = shown;
        SearchBox.Rename(filter, name);
        TypedText.Set(filter, typed);
    }

    private void ShowCompareMenu(MemorySnapshot snapshot)
    {
        MenuFlyout menu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (MemorySnapshot other in snapshots.Select(r => r.Snapshot).Where(s => s != snapshot))
        {
            menu.Items.Add(ListMenus.Item($"{other.Name}  {other.Source}, {Time(other)}", () => IdeErrors.Observe(CompareWithAsync(other))));
        }
        CompareMenu = menu;
        menu.ShowAt(actions.Children.OfType<Button>().First());
    }

    private DominatorNode? ChosenBiggest => (biggest.SelectedItem as DominatorRow)?.Node;

    /// <summary>Enter or a double click on Biggest Objects: an object's paths, or more of a level's objects.</summary>
    private bool OpenBiggest(DominatorRow row)
    {
        if (row.Node is { } node)
        {
            OpenAt(node.Address);
        }
        else
        {
            ShowMore(row);
        }
        return true;
    }

    /// <summary>Lists a level's next objects in place of the row that stands for them.</summary>
    private void ShowMore(DominatorRow row)
    {
        int at = biggestRows.IndexOf(row);
        if (at < 0 || Current is not SnapshotPage { Snapshot: var snapshot, Biggest: var top })
        {
            return;
        }
        DominatorNode? over = biggestRows.Holder(row)?.Node;
        int count = row.Level.Count - 1 + row.Left;
        IReadOnlyList<DominatorRow> added;
        try
        {
            added = DominatorRow.More(row.Level, over is null ? snapshot.BiggestObjects : over.Children, count, row.Depth);
        }
        catch (ProfilerFailure letGo)
        {
            summary.Text = letGo.Why;
            return;
        }
        biggestRows.RemoveRange(at, 1);
        biggestRows.InsertRange(at, added);
        biggest.SelectedItem = added[0];
    }

    private void OpenAt(ulong address)
    {
        if (Current is SnapshotPage { Snapshot: var snapshot })
        {
            IdeErrors.Observe(OpenSetAsync(_ => snapshot.ObjectAt(address), 1));
        }
    }

    private void OpenType()
    {
        if (Current is SnapshotPage { Snapshot: var snapshot } && ChosenIn<HeapType>(types) is { } type)
        {
            IdeErrors.Observe(OpenSetAsync(cancel => snapshot.ObjectsOf(type, cancel), 0));
        }
    }

    internal void OpenDelta(bool newer)
    {
        if (Current is ComparisonPage { Comparison: var comparison } && ChosenIn<TypeDelta>(deltas) is { } type)
        {
            IdeErrors.Observe(OpenSetAsync(cancel => newer ? comparison.NewerObjects(type, cancel) : comparison.OlderObjects(type, cancel), 0));
        }
    }

    private void OpenObject()
    {
        if (Current is SetPage { Set: var set } && ChosenIn<HeapObject>(objects) is { } item)
        {
            IdeErrors.Observe(OpenSetAsync(_ => set.ObjectAt(item.Address), 1));
        }
    }

    /// <summary>Opens an object set, found off the UI thread with only the chosen tab's retention view built eagerly;
    /// a snapshot that has let go of its objects, or a set of none, says so instead.</summary>
    private Task OpenSetAsync(Func<CancellationToken, ObjectSet?> find, int tab)
    {
        List<Page> from = [.. navigation.Trail];
        Begin("Finding what keeps them…");
        return opening.Start<(SetPage? Page, string? Why)>(cancel => Task.Run<(SetPage?, string?)>(() =>
        {
            try
            {
                if (find(cancel) is not { Count: > 0 } set)
                {
                    return (null, "There are no such objects in this snapshot.");
                }
                RetentionNode? pathsTree = tab is 1 or 2 ? set.ShortestPathsToRoots(cancel) : null;
                IReadOnlyList<RetentionPath>? keyPathList = tab == 2 ? set.KeyRetentionPaths(pathsTree!, cancel) : null;
                return (new SetPage(set, tab) { Paths = pathsTree, KeyPaths = keyPathList }, null);
            }
            catch (ProfilerFailure letGo)
            {
                return (null, letGo.Why);
            }
        }, cancel), come =>
        {
            Go(come.Page is { } page ? [.. from, page] : from);
            if (come.Why is { } why)
            {
                summary.Text = why;
            }
        });
    }

    private void ShowSnapshotTab(int tab)
    {
        snapshotTabs.Choice = tab;
        biggestPage.IsVisible = tab == 0;
        typePage.IsVisible = tab == 1;
        ShowFilter();
    }

    private void ShowSetTab(int tab)
    {
        loadingRetention.Cancel();
        setTabs.Choice = tab;
        objectsPage.IsVisible = tab == 0;
        pathsPage.IsVisible = tab == 1;
        keyPathsPage.IsVisible = tab == 2;
        if (Current is SetPage page)
        {
            if (page.Tab != tab)
            {
                page = page with { Tab = tab };
                navigation.Update(page);
            }
            if (tab == 1 && page.Paths is null)
            {
                EnsurePaths(page);
            }
            else if (tab == 2 && page.KeyPaths is null)
            {
                EnsureKeyPaths(page);
            }
        }
        ShowFilter();
    }

    private void EnsurePaths(SetPage page)
    {
        ObjectSet set = page.Set;
        paths.Show([]);
        pathsLoading.IsVisible = true;
        IdeErrors.Observe(loadingRetention.Start(cancel => Task.Run(() => set.ShortestPathsToRoots(cancel), cancel), tree =>
        {
            if (Current is not SetPage active || !ReferenceEquals(active.Set, set))
            {
                return;
            }
            pathsLoading.IsVisible = false;
            navigation.Update(active with { Paths = tree });
            if (active.Tab == 1)
            {
                ShowPaths(tree);
            }
        }));
    }

    private void EnsureKeyPaths(SetPage page)
    {
        ObjectSet set = page.Set;
        RetentionNode? existingPaths = page.Paths;
        keyPathOrder = [];
        keyPaths.Table = null;
        noneFits[keyPaths].IsVisible = false;
        keyPathsLoading.IsVisible = true;
        IdeErrors.Observe(loadingRetention.Start(cancel => Task.Run(() =>
        {
            RetentionNode tree = existingPaths ?? set.ShortestPathsToRoots(cancel);
            IReadOnlyList<RetentionPath> list = set.KeyRetentionPaths(tree, cancel);
            return (tree, list);
        }, cancel), come =>
        {
            if (Current is not SetPage active || !ReferenceEquals(active.Set, set))
            {
                return;
            }
            keyPathsLoading.IsVisible = false;
            SetPage updated = active with { Paths = come.tree, KeyPaths = come.list };
            navigation.Update(updated);
            keyPathOrder = come.list;
            if (updated.Tab == 2)
            {
                NarrowKeyPaths(updated.KeyPathsFilter);
            }
        }));
    }

    /// <summary>Chooses a tab of what is shown, as a click on it does.</summary>
    internal void ShowTab(int tab)
    {
        if (Current is SetPage)
        {
            ShowSetTab(tab);
        }
        else
        {
            snapshotTab = tab;
            ShowSnapshotTab(tab);
        }
    }

    /// <summary>The paths' steps, the set's most retaining path open down to its root.</summary>
    private void ShowPaths(RetentionNode top)
    {
        paths.Show([top]);
        List<RetentionNode> heaviest = [top];
        for (RetentionNode at = top; at.Children.Count > 0; at = at.Children[0])
        {
            heaviest.Add(at.Children[0]);
        }
        paths.Reveal(heaviest);
    }

    /// <summary>Opens or closes a step of the paths.</summary>
    public void Toggle(MeasuredRow<RetentionNode> row) => paths.Toggle(row);

    /// <summary>Opens or closes an object of Biggest Objects.</summary>
    public void Toggle(DominatorRow row) => Toggle(biggestRows, row, row.IsExpanded, open => row.IsExpanded = open, step => ((DominatorRow)step).Below);

    private static void Toggle<T>(TreeRows<T> rows, T row, bool isOpen, Action<bool> set, Func<ITreeRow, IEnumerable<T>> below)
        where T : class, ITreeRow
    {
        if (isOpen)
        {
            set(false);
            rows.Close(row);
        }
        else if (row.Expands)
        {
            set(true);
            rows.Open(row, TreeRows<T>.Shown(below(row), below));
        }
    }

    /// <summary>A column's header clicked: the list by that column, the most first (the type's name from A); again, the other way.
    /// Runs off the UI thread for large lists.</summary>
    private void SortTypes(int column)
    {
        if (Current is not SnapshotPage { Snapshot: var snapshot })
        {
            return;
        }
        sorting.Cancel();
        filtering.Cancel();
        int sort = typeSort = typeSort == column + 1 ? -(column + 1) : column + 1;
        Mark(types, sort);
        IReadOnlyList<HeapType> source = snapshot.Types;
        if (source.Count < AsyncListThreshold)
        {
            typeOrder = OrderTypes(source, column, sort < 0, CancellationToken.None);
            Narrow(types, typeOrder, (type, word) => Has(type.Label, word), typesFilter);
            return;
        }
        IdeErrors.Observe(sorting.Start(cancel => Task.Run(() => OrderTypes(source, column, sort < 0, cancel), cancel), ordered =>
        {
            if (Current is not SnapshotPage { Snapshot: var active } || active != snapshot || typeSort != sort)
            {
                return;
            }
            typeOrder = ordered;
            Narrow(types, typeOrder, (type, word) => Has(type.Label, word), typesFilter);
        }));
    }

    private static IReadOnlyList<HeapType> OrderTypes(IReadOnlyList<HeapType> source, int column, bool reverse, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        IEnumerable<HeapType> sorted = column switch
        {
            0 => source.OrderBy(t => t.Label, StringComparer.Ordinal),
            1 => source.OrderByDescending(t => t.Count),
            2 => source.OrderByDescending(t => t.Bytes),
            _ => source.OrderByDescending(t => t.RetainedBytes),
        };
        HeapType[] result = [.. (reverse ? sorted.Reverse() : sorted)];
        cancel.ThrowIfCancellationRequested();
        return result;
    }

    private void SortDeltas(int column)
    {
        if (Current is not ComparisonPage { Comparison: var comparison })
        {
            return;
        }
        sorting.Cancel();
        filtering.Cancel();
        int sort = deltaSort = deltaSort == column + 1 ? -(column + 1) : column + 1;
        Mark(deltas, sort);
        IReadOnlyList<TypeDelta> source = comparison.Types;
        if (source.Count < AsyncListThreshold)
        {
            deltaOrder = OrderDeltas(source, column, sort < 0, CancellationToken.None);
            Narrow(deltas, deltaOrder, (type, word) => Has(type.Name, word), typesFilter);
            return;
        }
        IdeErrors.Observe(sorting.Start(cancel => Task.Run(() => OrderDeltas(source, column, sort < 0, cancel), cancel), ordered =>
        {
            if (Current is not ComparisonPage { Comparison: var active } || active != comparison || deltaSort != sort)
            {
                return;
            }
            deltaOrder = ordered;
            Narrow(deltas, deltaOrder, (type, word) => Has(type.Name, word), typesFilter);
        }));
    }

    private static IReadOnlyList<TypeDelta> OrderDeltas(IReadOnlyList<TypeDelta> source, int column, bool reverse, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Func<TypeDelta, long?> key = column switch
        {
            1 => t => t.ObjectsDelta,
            2 => t => t.BytesDelta,
            3 => t => t.RetainedDelta,
            4 => t => t.OlderObjects,
            5 => t => t.OlderBytes,
            6 => t => t.NewerObjects,
            _ => t => t.NewerBytes,
        };
        IEnumerable<TypeDelta> sorted = column == 0 ? source.OrderBy(t => t.Name, StringComparer.Ordinal) : source.OrderByDescending(key);
        TypeDelta[] result = [.. (reverse ? sorted.Reverse() : sorted)];
        cancel.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Marks a table's title by the order chosen: a column counted from 1, less than 0 the other way round, 0 for the
    /// rows' own order; the first <paramref name="fromLeast"/> columns list the least first, the rest the most.</summary>
    private static void Mark(CellGrid grid, int sort, int fromLeast = 1)
    {
        int column = Math.Abs(sort) - 1;
        grid.Titled?.SortedBy(column, column < fromLeast ? sort < 0 : sort > 0);
    }

    private void SortObjects(int column)
    {
        if (Current is not SetPage set)
        {
            return;
        }
        objectSort = objectSort == column + 1 ? -(column + 1) : column + 1;
        // Its addresses are listed from the least, as names are from A.
        Mark(objects, objectSort, fromLeast: 2);
        NarrowObjects(set.ObjectsFilter);
    }

    private void SortKeyPaths(int column)
    {
        if (Current is not SetPage set || keyPathOrder.Count == 0)
        {
            return;
        }
        keyPathSort = keyPathSort == column + 1 ? -(column + 1) : column + 1;
        Mark(keyPaths, keyPathSort);
        bool reverse = keyPathSort < 0;
        IEnumerable<RetentionPath> sorted = column switch
        {
            0 => keyPathOrder.OrderBy(p => p.Text, StringComparer.Ordinal),
            1 => keyPathOrder.OrderByDescending(p => p.Objects),
            _ => keyPathOrder.OrderByDescending(p => p.RetainedBytes),
        };
        keyPathOrder = [.. (reverse ? sorted.Reverse() : sorted)];
        NarrowKeyPaths(set.KeyPathsFilter);
    }

    // ---- The source of a class ----

    /// <summary>The class a person would find in a source: an array's elements', a lambda's or a proxy's own class; null where
    /// there is none.</summary>
    internal static string? SourceClass(string? binaryName)
    {
        if (binaryName is null)
        {
            return null;
        }
        string name = binaryName.TrimStart('[');
        if (name.Length < binaryName.Length)
        {
            if (name is not ['L', .., ';'])
            {
                return null;
            }
            name = name[1..^1];
        }
        int made = name.IndexOf("$$", StringComparison.Ordinal);
        return made > 0 ? name[..made] : name;
    }

    private MenuItem SourceItem(string binaryName) => ListMenus.Source(() => GoToSource(binaryName), SourceClass(binaryName) is null ? "This type has no source" : null);

    private void GoToSource(string? binaryName)
    {
        if (SourceClass(binaryName) is { } name)
        {
            ClassOpenRequested?.Invoke(this, name);
        }
    }

    private static void Copy(Visual from, string text) => IdeErrors.Observe(ListMenus.CopyAsync(from, text));

    // ---- The controls ----

    private Button Action(string label, Action run)
    {
        Button button = new() { Content = label, VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => run();
        actions.Children.Add(button);
        return button;
    }

    /// <summary>A line across the page that says something of what is under it.</summary>
    private static Border Strip(Control said)
    {
        Border strip = ToolBars.Top(said);
        strip.Padding = new Thickness(Gaps.Wide, Gaps.Tight);
        strip.MinHeight = 0;
        strip.Bind(Border.BackgroundProperty, strip.GetResourceObservable(TokenKeys.Panel));
        strip.IsVisible = false;
        return strip;
    }

    private static ListBox List(string name, Func<Control> row) => List<ListBox>(name, row);

    private static T List<T>(string name, Func<Control> row)
        where T : ListBox, new()
    {
        T list = new() { Classes = { StyleClasses.Tree } };
        AutomationProperties.SetName(list, name);
        ReusedRows.Use(list, row);
        // Rows fill the list's width, so their columns line up under the header's.
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) },
        });
        return list;
    }

    /// <summary>A table under its column titles, scrolled sideways with them where its place is narrower than its columns,
    /// with what it says in their rows' place where the filter leaves none, in sight however the table is scrolled.</summary>
    private CellGrid Framed(ColumnTitles titles, string none, out Control page, Control? overlay = null)
    {
        CellGrid grid = CellGrid.Under(titles);
        EmptyState fits = new(none) { IsVisible = false, Margin = new Thickness(0, ListRow.Height, 0, 0) };
        noneFits[grid] = fits;
        page = overlay is null
            ? new Panel { Children = { titles.Across(grid, NameLeast), fits } }
            : new Panel { Children = { titles.Across(grid, NameLeast), fits, overlay } };
        return grid;
    }

    /// <summary>An object of the dominator tree for whichever row the list hands its container: its chevron, its type and its
    /// id; or how many more there are.</summary>
    private ShrinkingRow DominatorStep()
    {
        RowExpander chevron = RowExpander.Of<DominatorRow>(Toggle);
        (TextBlock name, Action<string, ulong> named) = ObjectCell();
        TextBlock more = Cell();
        more.Classes.Add(StyleClasses.Muted);
        ShrinkingRow step = new() { Children = { chevron, name, more } };
        return (ShrinkingRow)step.Showing<DominatorRow>(row =>
        {
            step.Margin = Indent(row.Depth);
            chevron.Expands = row.Expands;
            chevron.IsOpen = row.IsExpanded;
            name.IsVisible = row.Node is not null;
            more.IsVisible = row.Node is null;
            if (row.Node is { } node)
            {
                named(node.Type, node.Address);
            }
            else
            {
                more.Text = row.Left == 1 ? "1 more object…" : $"{Numbers.Said(row.Left)} more objects…";
            }
        });
    }

    /// <summary>However deep, a row keeps its name in view.</summary>
    private static Thickness Indent(int depth) => new(Math.Min(depth, 40) * Gaps.Indent, 0, 0, 0);

    /// <summary>A row for whichever snapshot the list hands its container: its name, what it lacks and its Delete; what it is
    /// of; and when it was taken and what it holds.</summary>
    private Control SnapshotCells()
    {
        SnapshotRow? shown = null;
        TextBlock name = new() { Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock lacks = MutedText.Caption(string.Empty);
        lacks.VerticalAlignment = VerticalAlignment.Center;
        Button delete = ToolButtons.Small(IconKeys.Close, "Delete Snapshot", () =>
        {
            if (shown is { Snapshot: var snapshot })
            {
                Remove(snapshot);
            }
        });
        ShrinkingRow.SetKeepsWidth(name, true);
        ShrinkingRow.SetKeepsWidth(delete, true);
        ShrinkingRow.SetAtEnd(delete, true);
        TextBlock source = MutedText.Caption(string.Empty);
        source.TextTrimming = TextTrimming.CharacterEllipsis;
        TextBlock said = MutedText.Caption(string.Empty);
        said.TextTrimming = TextTrimming.CharacterEllipsis;
        ShrinkingRow head = new() { Spacing = Gaps.Small, Children = { name, lacks, delete } };
        StackPanel row = new() { Margin = new Thickness(Gaps.Hair, Gaps.Tight), Children = { head, source, said } };
        return row.Showing<SnapshotRow>(listed =>
        {
            shown = listed;
            MemorySnapshot snapshot = listed.Snapshot;
            name.Text = snapshot.Name;
            lacks.Text = listed.Lacks;
            lacks.IsVisible = listed.Lacks is not null;
            source.Text = snapshot.Source;
            said.Text = $"{CountOf(snapshot.Objects, "object")}, {Sizes.Said(snapshot.Bytes)} (est.)";
            ToolTip.SetTip(row, string.Join(Environment.NewLine, new[] { snapshot.Source, Time(snapshot), snapshot.WhyNoObjects }.OfType<string>()));
        });
    }

    /// <summary>A name's cell, cut short with an ellipsis where its column ends.</summary>
    private static TextBlock Cell() => new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>An object's cell: its type, then its id in the code font, muted.</summary>
    private static (TextBlock Cell, Action<string, ulong> Named) ObjectCell()
    {
        Run type = new();
        Run address = new Run { FontSize = TypeRamp.Code }.InCodeFont();
        TextBlock name = Cell();
        address.Bind(TextElement.ForegroundProperty, name.GetResourceObservable(TokenKeys.TextMuted));
        name.Inlines = [type, address];
        return (name, (called, at) =>
        {
            type.Text = called;
            address.Text = "  " + HeapObject.IdOf(at);
            // Its words are runs, which no tip of a label cut short reads: the type is said whole here.
            ToolTip.SetTip(name, called);
        });
    }

    /// <summary>A name in its cell, whole in its tooltip.</summary>
    private static void Named(TextBlock cell, string text)
    {
        cell.Text = text;
        ToolTip.SetTip(cell, text);
    }

    private static TextBlock[] NumberCells(int count) => [.. Enumerable.Range(0, count).Select(_ => ColumnTitles.Number())];

    /// <summary>Numbers in their cells, each muted where it is nothing.</summary>
    private static void Put(TextBlock[] cells, params (string Said, long Value)[] numbers)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Text = numbers[i].Said;
            cells[i].Classes.Set(StyleClasses.Muted, numbers[i].Value == 0);
        }
    }

    private static (string, long) Count(long count) => (Numbers.Said(count), count);

    private static (string, long) Size(long? bytes) => bytes is { } known ? (Sizes.Said(known), known) : ("—", 0);

    private static (string Said, long Value) Signed(long value, Func<long, string> said) =>
        (value > 0 ? "+" + said(value) : value < 0 ? "−" + said(-value) : "0", value);

    private string ShareOf(long retained) => Snapshot is { Bytes: > 0 and var all } ? (100.0 * retained / all).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";

    private static string CountOf(long count, string thing) => count == 1 ? "1 " + thing : $"{Numbers.Said(count)} {thing}s";

    private static string Time(MemorySnapshot snapshot) => snapshot.Taken.ToString(snapshot.Taken.Date == DateTime.Today ? "T" : "g", CultureInfo.CurrentCulture);

    private static string Took(TimeSpan took) => took.TotalSeconds >= 1 ? took.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : Math.Max(1, (long)took.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";
}
