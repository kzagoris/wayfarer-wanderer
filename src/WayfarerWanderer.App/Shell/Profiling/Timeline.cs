// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/Timeline.cs, MIT (notices/Passenger/LICENSE): the threads
// of a run in time. There is no cap on how many threads are listed; the list scrolls and a search narrows it. Each
// lane is drawn beside its thread's row, at that row's height and scroll. Marks sit on the samples' own timestamps,
// what lasts is drawn as long as it lasted, and garbage-collection pauses are drawn behind them.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>The recording in time: every thread that has samples, a search over their names, marks at the samples'
/// own timestamps, and the garbage collector's pauses. A drag selects an interval, and a click lets go of it. Threads
/// chosen in the list stand out in the chart. Times are nanoseconds from the recording's start until they are drawn.</summary>
public sealed class Timeline : UserControl
{
    /// <summary>The height of a thread's row and of its lane.</summary>
    internal const double RowHeight = ListRow.Height;

    private const long NanosPerMilli = 1_000_000;

    private readonly TextBox filter = SearchBox.Of("Find a thread");
    private readonly ListBox threads = new() { SelectionMode = SelectionMode.Multiple, Classes = { StyleClasses.Tree } };
    private readonly TimeAxis axis = new();
    private readonly Chart chart = new();
    private IReadOnlyList<ThreadLane> lanes = [];
    private IReadOnlyList<ThreadLane> shown = [];
    private IReadOnlyList<GcPhasePause> pauses = [];
    private (long From, long To)? interval;

    public Timeline()
    {
        AutomationProperties.SetName(threads, "Threads");
        Style rows = new(x => x.OfType<ListBoxItem>());
        rows.Setters.Add(new Setter(HeightProperty, RowHeight));
        rows.Setters.Add(new Setter(MarginProperty, default(Thickness)));
        threads.Styles.Add(rows);
        threads.Padding = default;
        threads.BorderThickness = default;
        ScrollViewer.SetHorizontalScrollBarVisibility(threads, ScrollBarVisibility.Disabled);
        ReusedRows.Use(threads, () =>
        {
            TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            return name.Showing<ThreadLane>(lane =>
            {
                name.Text = lane.Name;
                ToolTip.SetTip(name, lane.Name);
            });
        });
        filter.TextChanged += (_, _) => ShowThreads();
        threads.SelectionChanged += (_, _) => FollowChoice();
        threads.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => chart.ScrolledTo(ScrollOffset));
        chart.Scrolled += (_, rowsDown) =>
        {
            if (threads.Scroll is { } scroll)
            {
                scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + (rowsDown * RowHeight), 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            }
        };
        chart.Chosen += (_, range) => Choose(range);
        Grid.SetColumn(axis, 1);
        Grid.SetRow(threads, 1);
        Grid.SetColumn(chart, 1);
        Grid.SetRow(chart, 1);
        Content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("180,*"),
            RowDefinitions = new RowDefinitions("Auto,*"),
            Height = 220,
            Children = { filter, axis, threads, chart },
        };
    }

    /// <summary>The person chose an interval, in nanoseconds from the recording's start, or let go of it (null).</summary>
    public event EventHandler<(long From, long To)?>? IntervalSelected;

    /// <summary>The interval chosen, in nanoseconds from the recording's start.</summary>
    public (long From, long To)? Interval => interval;

    public int PauseMarks => pauses.Count;

    public int ShownThreads => threads.ItemCount;

    public string ThreadFilter
    {
        get => filter.Text ?? "";
        set
        {
            filter.Text = value;
            ShowThreads();
        }
    }

    /// <summary>The threads listed, in their order: the lanes drawn are these.</summary>
    public IReadOnlyList<string> ThreadNames => [.. shown.Select(lane => lane.Name)];

    internal ListBox Threads => threads;

    internal Control Lanes => chart;

    internal double ScrollOffset => threads.Scroll?.Offset.Y ?? 0;

    /// <summary>Where a thread's lane is drawn in the chart, from its top; null where the thread is not listed.</summary>
    internal double? LaneTop(long threadId)
    {
        for (int i = 0; i < shown.Count; i++)
        {
            if (shown[i].ThreadId == threadId)
            {
                return chart.TopOf(i);
            }
        }
        return null;
    }

    /// <summary>The marks a thread's lane is drawn with at its present width, each where it starts and how wide it is.</summary>
    internal IReadOnlyList<(double X, double Width)> MarksOf(long threadId) =>
        shown.FirstOrDefault(lane => lane.ThreadId == threadId) is { } lane ? chart.MarksOf(lane) : [];

    /// <summary>Shows a recording's threads, with the interval given chosen; says nothing of it (<see cref="IntervalSelected"/>).</summary>
    public void Show(JvmProfileSnapshot? snapshot, (long From, long To)? chosen = null)
    {
        lanes = snapshot?.Lanes ?? [];
        pauses = snapshot?.Gc.Pauses ?? [];
        interval = chosen;
        axis.EndNs = snapshot?.EndNs ?? 0;
        chart.Show(pauses, snapshot?.EndNs ?? 0, chosen);
        ShowThreads();
    }

    /// <summary>Chooses an interval in milliseconds from the recording's start.</summary>
    public void SelectInterval(long fromMs, long toMs) =>
        Choose((Math.Min(fromMs, toMs) * NanosPerMilli, Math.Max(fromMs, toMs) * NanosPerMilli));

    public void ClearInterval() => Choose(null);

    /// <summary>The same interval a drag from <paramref name="fromX"/> to <paramref name="toX"/> on the chart selects.</summary>
    public void Drag(double fromX, double toX) => Choose(chart.Between(fromX, toX));

    private void Choose((long From, long To)? range)
    {
        interval = range;
        chart.Highlight(range);
        IntervalSelected?.Invoke(this, range);
    }

    /// <summary>Lists the threads the filter leaves, the ones chosen still chosen where they are listed.</summary>
    private void ShowThreads()
    {
        string text = filter.Text ?? "";
        HashSet<long> chosen = Chosen();
        shown = text.Length == 0 ? lanes : [.. lanes.Where(lane => lane.Name.Contains(text, StringComparison.OrdinalIgnoreCase))];
        threads.ItemsSource = shown;
        for (int i = 0; chosen.Count > 0 && i < shown.Count; i++)
        {
            if (chosen.Contains(shown[i].ThreadId))
            {
                threads.Selection.Select(i);
            }
        }
        chart.List(shown);
        FollowChoice();
    }

    private void FollowChoice() => chart.StandOut(Chosen());

    private HashSet<long> Chosen() => [.. threads.SelectedItems?.OfType<ThreadLane>().Select(lane => lane.ThreadId) ?? []];

    /// <summary>Where a time is drawn in a width, and the time at a place in it. A recording of no length has every time
    /// at the start.</summary>
    internal readonly record struct Scale(long EndNs, double Width)
    {
        public const double Pad = 8;

        private double Room => Math.Max(1, Width - (Pad * 2));

        public double X(long nanos) => EndNs <= 0 ? Pad : Pad + (Math.Clamp(nanos, 0, EndNs) / (double)EndNs * Room);

        public long At(double x) => EndNs <= 0 ? 0 : Math.Clamp((long)Math.Round(Math.Clamp((x - Pad) / Room, 0, 1) * EndNs), 0, EndNs);

        /// <summary>The times an axis is marked at, round ones at least <paramref name="apart"/> from each other.</summary>
        public IReadOnlyList<long> Ticks(double apart)
        {
            if (EndNs <= 0)
            {
                return [0];
            }
            double least = EndNs * Math.Min(1, apart / Room);
            double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, least))));
            long step = Math.Max(1, (long)(new[] { 1, 2, 5, 10 }.First(of => of * power >= least || of == 10) * power));
            List<long> ticks = [];
            for (long at = 0; at <= EndNs; at += step)
            {
                ticks.Add(at);
                if (at > long.MaxValue - step)
                {
                    break;
                }
            }
            return ticks;
        }

        /// <summary>A time on the axis, in the unit its longest is read in.</summary>
        public string Said(long nanos)
        {
            (double unit, string name) = EndNs switch
            {
                >= 10_000_000_000 => (1e9, " s"),
                >= 1_000_000 => (1e6, " ms"),
                >= 1_000 => (1e3, " µs"),
                _ => (1, " ns"),
            };
            return (nanos / unit).ToString("#,0.###", CultureInfo.InvariantCulture) + name;
        }
    }

    /// <summary>The times over the chart, in a row of their own, so no lane is drawn under them.</summary>
    private sealed class TimeAxis : TemplatedControl
    {
        private long end;

        public TimeAxis() => ClipToBounds = true;

        public long EndNs
        {
            set
            {
                end = value;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            if (Bounds.Width < 1)
            {
                return;
            }
            Scale scale = new(end, Bounds.Width);
            IBrush ink = this.Themed(TokenKeys.TextMuted, Brushes.Gray);
            foreach (long tick in scale.Ticks(90))
            {
                double x = scale.X(tick);
                FormattedText words = new(scale.Said(tick), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily), 11, ink);
                context.FillRectangle(ink, new Rect(x, Bounds.Height - 5, 1, 5));
                if (x + 3 + words.Width <= Bounds.Width)
                {
                    context.DrawText(words, new Point(x + 3, Bounds.Height - words.Height - 2));
                }
            }
        }
    }

    private sealed class Chart : TemplatedControl
    {
        /// <summary>How far the pointer goes for a press to be a drag, not a click.</summary>
        private const double Slop = 3;

        private readonly Dictionary<long, (double X, double Width)[]> marks = [];
        private IReadOnlyList<ThreadLane> lanes = [];
        private IReadOnlyList<GcPhasePause> pauses = [];
        private HashSet<long> chosen = [];
        private (long From, long To)? interval;
        private long end;
        private double laidWidth;
        private double offset;
        private (double From, double To)? drag;

        public Chart()
        {
            ClipToBounds = true;
            Background = Brushes.Transparent;
        }

        /// <summary>A drag chose an interval, or a click let go of it.</summary>
        public event EventHandler<(long From, long To)?>? Chosen;

        /// <summary>The wheel turned over the chart, by this many rows down.</summary>
        public event EventHandler<double>? Scrolled;

        private Scale Across => new(end, Bounds.Width);

        public void Show(IReadOnlyList<GcPhasePause> paused, long endNs, (long From, long To)? range)
        {
            pauses = paused;
            end = endNs;
            interval = range;
            drag = null;
            marks.Clear();
            InvalidateVisual();
        }

        public void List(IReadOnlyList<ThreadLane> listed)
        {
            lanes = listed;
            InvalidateVisual();
        }

        public void StandOut(HashSet<long> threads)
        {
            chosen = threads;
            InvalidateVisual();
        }

        public void ScrolledTo(double to)
        {
            offset = to;
            InvalidateVisual();
        }

        public void Highlight((long From, long To)? range)
        {
            interval = range;
            InvalidateVisual();
        }

        public double TopOf(int lane) => (lane * RowHeight) - offset;

        /// <summary>The interval between two places; null where they are too near to be a drag, or no time passes.</summary>
        public (long From, long To)? Between(double fromX, double toX)
        {
            (long from, long to) = (Across.At(Math.Min(fromX, toX)), Across.At(Math.Max(fromX, toX)));
            return Math.Abs(toX - fromX) < Slop || from == to ? null : (from, to);
        }

        /// <summary>A lane's marks, those that would be drawn over one another put together: a lane of a million samples is
        /// drawn with no more marks than it has pixels.</summary>
        public IReadOnlyList<(double X, double Width)> MarksOf(ThreadLane lane)
        {
            if (laidWidth != Bounds.Width)
            {
                laidWidth = Bounds.Width;
                marks.Clear();
            }
            if (marks.TryGetValue(lane.ThreadId, out (double X, double Width)[]? laid))
            {
                return laid;
            }
            Scale scale = Across;
            List<(double X, double Width)> made = [];
            foreach (LaneMark mark in lane.Marks)
            {
                double x = scale.X(mark.StartNs);
                double width = Math.Max(2, scale.X(mark.EndNs) - x);
                if (made.Count > 0 && x <= made[^1].X + made[^1].Width)
                {
                    made[^1] = (made[^1].X, Math.Max(made[^1].Width, x + width - made[^1].X));
                }
                else
                {
                    made.Add((x, width));
                }
            }
            return marks[lane.ThreadId] = [.. made];
        }

        public override void Render(DrawingContext context)
        {
            double height = Bounds.Height;
            if (Bounds.Width < 1 || height < 1)
            {
                return;
            }
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            Scale scale = Across;
            IBrush paused = this.Themed(TokenKeys.Warning, Brushes.Orange);
            using (context.PushOpacity(0.35))
            {
                double drawn = double.NegativeInfinity;
                foreach (GcPhasePause pause in pauses)
                {
                    double x = scale.X(pause.StartTimeNanos);
                    double to = Math.Max(x + 2, scale.X(new LaneMark(pause.StartTimeNanos, pause.DurationNs).EndNs));
                    if (to > drawn)
                    {
                        // A phase inside the last is drawn with it: twice over, it would be darker than a pause is.
                        double from = x <= drawn ? Math.Max(x, drawn) : x;
                        context.FillRectangle(paused, new Rect(from, 0, to - from, height));
                        drawn = to;
                    }
                }
            }
            (double From, double To)? range = drag is { } dragged ? (Math.Min(dragged.From, dragged.To), Math.Max(dragged.From, dragged.To))
                : interval is { } kept ? (scale.X(kept.From), scale.X(kept.To)) : null;
            if (range is { } lit)
            {
                using (context.PushOpacity(0.25))
                {
                    context.FillRectangle(this.Themed(TokenKeys.Accent, Brushes.SteelBlue), new Rect(lit.From, 0, Math.Max(1, lit.To - lit.From), height));
                }
            }
            IBrush ink = this.Themed(TokenKeys.Text, Brushes.White);
            IBrush rule = this.Themed(TokenKeys.Divider, Brushes.Gray);
            int first = Math.Max(0, (int)(offset / RowHeight));
            for (int i = first; i < lanes.Count && TopOf(i) < height; i++)
            {
                double middle = TopOf(i) + (RowHeight / 2);
                context.FillRectangle(rule, new Rect(Scale.Pad, middle, Math.Max(0, Bounds.Width - (Scale.Pad * 2)), 1));
                using (context.PushOpacity(chosen.Count == 0 || chosen.Contains(lanes[i].ThreadId) ? 1 : 0.3))
                {
                    foreach ((double x, double width) in MarksOf(lanes[i]))
                    {
                        context.FillRectangle(ink, new Rect(x, middle - 4, width, 9));
                    }
                }
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }
            double x = e.GetPosition(this).X;
            drag = (x, x);
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (drag is { } from)
            {
                drag = (from.From, e.GetPosition(this).X);
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (drag is not { } from || e.InitialPressMouseButton != MouseButton.Left)
            {
                return;
            }
            // Put down before the capture is let go of, which would give the drag up.
            drag = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            (long From, long To)? range = Between(from.From, e.GetPosition(this).X);
            if (range is not null || interval is not null)
            {
                Chosen?.Invoke(this, range);
            }
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (drag is not null)
            {
                drag = null;
                InvalidateVisual();
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Delta.Y != 0)
            {
                Scrolled?.Invoke(this, -e.Delta.Y * 2);
                e.Handled = true;
            }
        }
    }
}

/// <summary>The theme's brushes, for a control that draws itself.</summary>
internal static class ThemedBrushes
{
    public static IBrush Themed(this Control control, string key, IBrush otherwise) =>
        control.TryFindResource(key, control.ActualThemeVariant, out object? value) && value is IBrush brush ? brush : otherwise;
}
