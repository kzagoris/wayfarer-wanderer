// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/FlameGraph.cs, MIT (notices/Passenger/LICENSE): an icicle
// drawn from FlameBars, coloured from the theme's graph tokens. Search lights matching bars. A click chooses a bar, a
// double click opens its source, and Focus Subtree (the menu, or Enter) zooms into it; Escape or Reset returns to the
// whole tree. Library frames are a step quieter than the program's own.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>A flame graph of a call tree, the first frame at the top. Bar width is that node's share of its caller.
/// Only the rows in view are drawn.</summary>
public sealed class FlameGraph : TemplatedControl
{
    private const double RowHeight = 20;
    private const double FontHeight = 12;
    private static readonly string[] Colours = [TokenKeys.Graph_0, TokenKeys.Graph_1, TokenKeys.Graph_2, TokenKeys.Graph_3, TokenKeys.Graph_4, TokenKeys.Graph_5];
    private static readonly Color[] Fallback =
    [
        Color.Parse("#C4554A"), Color.Parse("#D4A054"), Color.Parse("#6A9A4A"), Color.Parse("#3D8A8A"), Color.Parse("#4A6FA5"), Color.Parse("#8A5A9A"),
    ];

    private readonly Stack<(CallNode Node, int Row)> counting = new();
    private readonly List<(CallNode Node, double X, double Width, double Y)> laid = [];
    private readonly Stack<(CallNode Node, double X, double Width, double Y)> laying = new();
    private readonly List<(CallNode Node, double X, double Width, double Y)> row = [];
    private readonly LabelCache labels = new();
    private readonly MenuItem focus;
    private readonly MenuItem reset;
    private readonly MenuItem source;
    private CallNode? root;
    private CallNode? zoom;
    private CallNode? selected;
    private CallNode? hovered;
    private CallNode? pressed;
    private Rect? viewport;
    private (double Width, double Bottom)? laidFor;
    private int rootRows;
    private int rows;
    private string query = "";
    private ProfileMetricKind kind = ProfileMetricKind.ExecutionSamples;

    public FlameGraph()
    {
        Focusable = true;
        ClipToBounds = true;
        focus = ListMenus.Item("Focus Subtree", () => ZoomTo(selected));
        reset = ListMenus.Item("Reset", Reset);
        source = ListMenus.Item("Open Source", () => Open(selected));
        ContextMenu = new ContextMenu { ItemsSource = new Control[] { focus, reset, source } };
        ContextMenu.Opening += (_, _) => Offer();
        EffectiveViewportChanged += (_, e) =>
        {
            viewport = e.EffectiveViewport;
            InvalidateVisual();
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Raised to open the source of a bar.</summary>
    public event EventHandler<ProfileOpenRequest>? OpenRequested;

    /// <summary>The bar chosen, the subtree shown or what is searched for changed.</summary>
    public event EventHandler? Changed;

    public CallNode? Root
    {
        get => root;
        set => Show(value, kind);
    }

    public ProfileMetricKind Kind => kind;

    /// <summary>Bars whose names contain this are lit. The others are dimmed. Empty shows every bar.</summary>
    public string Query
    {
        get => query;
        set
        {
            query = value ?? "";
            Recount();
            InvalidateVisual();
        }
    }

    public CallNode? Zoomed => zoom;

    /// <summary>The bar chosen.</summary>
    public CallNode? Selected => selected;

    public int BarsDrawn => laid.Count;

    /// <summary>How many frames of the subtree shown the search matches.</summary>
    public int MatchCount { get; private set; }

    /// <summary>The labels kept laid out between frames.</summary>
    internal int LabelsKept => labels.Count;

    /// <summary>A frame's name, its weight, and its share of the whole tree.</summary>
    public string? Summary(CallNode? node) =>
        node is null || root is null ? null : node.Name + "  " + MetricText.Weight(kind, node.Total, root.Total);

    /// <summary>Shows a tree, whole. <paramref name="deep"/> is how many rows it has, where that is known.</summary>
    public void Show(CallNode? tree, ProfileMetricKind metric, int? deep = null)
    {
        root = tree;
        kind = metric;
        hovered = null;
        pressed = null;
        ToolTip.SetTip(this, null);
        rootRows = tree is null ? 0 : deep ?? FlameBars.Rows(tree, counting);
        Zoom(tree);
    }

    /// <summary>Shows one subtree at the graph's whole width.</summary>
    public void ZoomTo(CallNode? node)
    {
        if (node is not null)
        {
            Zoom(node);
        }
    }

    /// <summary>Shows the whole tree again.</summary>
    public void Reset() => Zoom(root);

    /// <summary>The bar drawn for a node, where it is drawn.</summary>
    internal Rect? BarOf(CallNode node)
    {
        Lay();
        foreach ((CallNode at, double x, double width, double y) in laid)
        {
            if (ReferenceEquals(at, node))
            {
                return BarAt(x, width, y);
            }
        }
        return null;
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 800 : available.Width;
        return new Size(width, rows * RowHeight);
    }

    public override void Render(DrawingContext context)
    {
        Lay();
        if (laid.Count == 0)
        {
            return;
        }
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        double top = viewport?.Top ?? 0;
        IBrush ink = this.Themed(TokenKeys.Text, Foreground ?? Brushes.White);
        IBrush edge = this.Themed(TokenKeys.Accent, Brushes.SteelBlue);
        Typeface face = new(FontFamily);
        IBrush[] colours = [.. Enumerable.Range(0, Colours.Length).Select(Brush)];
        foreach ((CallNode node, double x, double width, double y) in laid)
        {
            if (y + RowHeight < top)
            {
                continue;
            }
            bool match = Matches(node);
            Rect bar = BarAt(x, width, y);
            using (context.PushOpacity(!match ? 0.16 : node.IsLibrary || node.IsCollapsedLibrary ? 0.5 : 0.85))
            {
                context.FillRectangle(colours[ColourOf(node)], bar);
            }
            if (width > 48 && match)
            {
                labels.Draw(context, node.Name, face, FontHeight, ink, width - 8, new Point(x + 4, y + 2));
            }
            if (ReferenceEquals(node, selected) && !ReferenceEquals(node, zoom))
            {
                context.DrawRectangle(new Pen(edge, 2), bar.Deflate(1));
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        Focus();
        CallNode? hit = Hit(e.GetPosition(this));
        if (buttons.IsRightButtonPressed)
        {
            // Left unhandled: the menu opens over the bar chosen here.
            Choose(hit);
            return;
        }
        if (!buttons.IsLeftButtonPressed)
        {
            return;
        }
        if (e.ClickCount == 1)
        {
            pressed = hit;
            Choose(hit);
        }
        else if (e.ClickCount == 2)
        {
            // What the first press landed on, though the graph may have changed under the pointer since.
            Open(pressed ?? hit);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        CallNode? over = Hit(e.GetPosition(this));
        if (!ReferenceEquals(over, hovered))
        {
            hovered = over;
            ToolTip.SetTip(this, Summary(over));
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        if (e.Key == Key.Escape && !ReferenceEquals(zoom, root))
        {
            Reset();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && selected is not null)
        {
            ZoomTo(selected);
            e.Handled = true;
        }
        else if (e.Key == ListKeys.SourceKey && selected is not null)
        {
            Open(selected);
            e.Handled = true;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            laidFor = null;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        labels.Dispose();
    }

    private void Zoom(CallNode? node)
    {
        zoom = node;
        selected = node;
        rows = node is null ? 0 : ReferenceEquals(node, root) ? rootRows : FlameBars.Rows(node, counting);
        laidFor = null;
        Recount();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Choose(CallNode? node)
    {
        if (node is null)
        {
            return;
        }
        selected = node;
        ToolTip.SetTip(this, Summary(node));
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The menu's items, each greyed where it would do nothing.</summary>
    private void Offer()
    {
        focus.IsEnabled = selected is not null && !ReferenceEquals(selected, zoom);
        reset.IsEnabled = !ReferenceEquals(zoom, root);
        source.IsEnabled = selected?.Method is not null;
    }

    private void Open(CallNode? node)
    {
        if (node?.Method is not null)
        {
            OpenRequested?.Invoke(this, ProfileOpenRequest.Of(node));
        }
    }

    private bool Matches(CallNode node) => query.Length == 0 || node.Name.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void Recount()
    {
        int count = 0;
        if (zoom is not null && query.Length > 0)
        {
            Stack<CallNode> left = new();
            left.Push(zoom);
            while (left.TryPop(out CallNode? node))
            {
                count += Matches(node) ? 1 : 0;
                foreach (CallNode child in node.Ordered)
                {
                    left.Push(child);
                }
            }
        }
        MatchCount = count;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lays the bars down to the last row in view, where they are not laid so already.</summary>
    private void Lay()
    {
        double bottom = viewport is { } seen && seen.Height > 0 ? Math.Min(seen.Bottom, Bounds.Height) : Bounds.Height;
        if (laidFor == (Bounds.Width, bottom))
        {
            return;
        }
        laidFor = (Bounds.Width, bottom);
        laid.Clear();
        if (zoom is not null && Bounds.Width >= 1)
        {
            FlameBars.Lay(zoom, Bounds.Width, 0, bottom, RowHeight, laid, laying, row);
        }
    }

    private static Rect BarAt(double x, double width, double y) => new(x, y, Math.Max(1, width - 1), RowHeight - 1);

    private CallNode? Hit(Point point)
    {
        Lay();
        foreach ((CallNode node, double x, double width, double y) in laid)
        {
            if (BarAt(x, width, y).Contains(point))
            {
                return node;
            }
        }
        return null;
    }

    /// <summary>A bar's colour: one for each package, the same from run to run.</summary>
    private static int ColourOf(CallNode node)
    {
        string package = node.Method is { } method ? JvmProfiledNames.PackageName(method.BinaryClassName) : node.Name;
        int hash = 0;
        foreach (char c in package)
        {
            hash = unchecked((hash * 31) + c);
        }
        return (hash & int.MaxValue) % Colours.Length;
    }

    private IBrush Brush(int index) =>
        this.Themed(Colours[index], Brushes.Transparent) is ISolidColorBrush { Color.A: > 0 } brush ? brush : new SolidColorBrush(Fallback[index]);
}

/// <summary>A request to open the source of a profiled method.</summary>
public readonly record struct ProfileOpenRequest(JvmMethodId? Method, JvmExecutionLocation? Location)
{
    /// <summary>One for a call tree's node: its method, at the line most of its weight is on.</summary>
    internal static ProfileOpenRequest Of(CallNode node) => new(node.Method, node.HotLocation);
}
