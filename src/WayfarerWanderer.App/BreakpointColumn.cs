using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using WayfarerWanderer.App.Debugging;
using Passenger;
using Passenger.Editor;

namespace WayfarerWanderer.App;

public sealed class BreakpointColumn(Action<int> clickLine) : IGutterColumn
{
    public Breakpoints Model { get; private set; } = new();
    internal Action<LineBreakpoint>? Edit { get; set; }
    internal void Bind(Breakpoints model)
    {
        Model.Redraw -= Refresh;
        Model = model;
        Model.Redraw += Refresh;
        Refresh();
    }

    private void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
    private string? selectedPath = "";
    private string? executionPath;
    private int executionLine = -1;

    internal void Select(string path)
    {
        selectedPath = path;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The line the debugger stopped on (0-based), marked by an arrow while its source shows; null takes it away.</summary>
    internal void MarkExecution(string? path, int line)
    {
        executionPath = path;
        executionLine = path is null ? -1 : line;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The line marked as the one stopped on in the source shown, or -1.</summary>
    public int ExecutionLine => executionPath is not null && selectedPath is not null &&
        Passenger.Core.PathNames.Same(executionPath, selectedPath) ? executionLine : -1;

    internal LineBreakpoint? At(int line) => selectedPath == null ? null : Model.In(selectedPath).FirstOrDefault(p => p.Shown == line);
    internal void Set(string path, int line)
    {
        if (!Model.In(path).Any(p => p.Line == line)) Model.Add(new LineBreakpoint(path, line));
    }

    internal bool Remove(string path, int line)
    {
        if (Model.In(path).FirstOrDefault(p => p.Line == line) is not { } point) return false;
        Model.Remove(point);
        return true;
    }

    internal void Reset()
    {
        Model.Flush();
        selectedPath = executionPath = null;
        executionLine = -1;
        Bind(new());
    }

    public event EventHandler? Changed;
    public bool IsMarked(int line) => At(line) != null;

    internal void Toggle(int line)
    {
        if (selectedPath == null) return;
        if (At(line) is { } point) Model.Remove(point);
        else if (!Remove(selectedPath, line)) Set(selectedPath, line);
    }

    public double Width(GutterFont font) => font.LineHeight;

    public void Draw(GutterFrame frame) => Draw(frame, LinesOf(selectedPath), ExecutionLine);

    /// <summary>The breakpoints and the stopped-on line of the file a split's editor shows while another split has the
    /// keys, drawn as this column draws the file shown (a press passes: the split takes the keys first).</summary>
    internal IGutterColumn Of(Func<string?> path) => new Resting(this, path);

    private IEnumerable<LineBreakpoint> LinesOf(string? path) => path == null ? [] : Model.In(path);

    private int ExecutionIn(string? path) => executionPath is not null && path is not null && Passenger.Core.PathNames.Same(executionPath, path) ? executionLine : -1;

    private static void Draw(GutterFrame frame, IEnumerable<LineBreakpoint> lines, int execution)
    {
        foreach (var line in frame.Lines)
        {
            var center = new Point(frame.Left + frame.Width / 2, line.Top + frame.LineHeight / 2);
            if (lines.FirstOrDefault(p => p.Shown == line.Line) is { } point)
            {
                double radius = Math.Min(6, frame.LineHeight / 3);
                var brush = point.Muted ? Brushes.Gray : frame.Brush(TokenKeys.Editor_Breakpoint);
                var pen = new Pen(brush, 2);
                var fill = point.Enabled ? brush : null;
                if (point.Status.StartsWith("Not bound", StringComparison.Ordinal))
                {
                    frame.Context.DrawLine(pen, center - new Point(5, 5), center + new Point(5, 5));
                    frame.Context.DrawLine(pen, center - new Point(5, -5), center + new Point(5, -5));
                }
                else if (!point.Suspend)
                {
                    using var transform = frame.Context.PushTransform(Matrix.CreateRotation(Math.PI / 4, center));
                    frame.Context.DrawRectangle(fill, pen, new Rect(center.X - 4, center.Y - 4, 8, 8));
                }
                else frame.Context.DrawEllipse(fill, pen, center, radius, radius);
                if (point.Muted) frame.Context.DrawLine(pen, center - new Point(8, -8), center + new Point(8, -8));
                else if (!string.IsNullOrWhiteSpace(point.Condition))
                {
                    var label = frame.Label("?", TokenKeys.Editor_Caret, bold: true);
                    label.Draw(frame.Context, new Point(center.X - label.Width / 2, center.Y - label.Height / 2));
                }
            }
            if (line.Line == execution)
            {
                // The stopped-on line's arrow, as IntelliJ draws it over the breakpoint.
                double half = Math.Min(5, frame.LineHeight / 3);
                var arrow = new Avalonia.Media.StreamGeometry();
                using (var context = arrow.Open())
                {
                    context.BeginFigure(new Point(center.X - half, center.Y - half * 0.7), true);
                    context.LineTo(new Point(center.X + 0.2 * half, center.Y - half * 0.7));
                    context.LineTo(new Point(center.X + half, center.Y));
                    context.LineTo(new Point(center.X + 0.2 * half, center.Y + half * 0.7));
                    context.LineTo(new Point(center.X - half, center.Y + half * 0.7));
                    context.EndFigure(true);
                }
                frame.Context.DrawGeometry(frame.Brush(TokenKeys.Editor_Caret), null, arrow);
            }
        }
    }

    /// <summary>The breakpoints' lines washed red, and the line the debugger stopped on blue over them, as IntelliJ shows them.</summary>
    public void Tint(LineTints tints) => Tint(tints, LinesOf(selectedPath), ExecutionLine);

    private static void Tint(LineTints tints, IEnumerable<LineBreakpoint> lines, int execution)
    {
        foreach (int line in lines.Where(p => p.Enabled && !p.Muted).Select(p => p.Shown))
        {
            if (line >= tints.First && line <= tints.Last) tints.Line(line, tints.Brush(TokenKeys.Editor_BreakpointLine));
        }
        if (execution >= tints.First && execution <= tints.Last) tints.Line(execution, tints.Brush(TokenKeys.Editor_ExecutionLine));
    }

    public GutterAnswer Press(GutterPress press)
    {
        if (press.OnStrip && At(press.Click.Line) is { } point)
        {
            if (press.Click.Context) { Edit?.Invoke(point); return GutterAnswer.Taken; }
            if (press.Click.Modifiers.HasFlag(KeyModifiers.Control))
            {
                point.Enabled = !point.Enabled;
                point.Binding = null;
                Model.Change();
                return GutterAnswer.Taken;
            }
        }
        if (!press.OnStrip || press.Click.Context)
            return GutterAnswer.Passed;

        clickLine(press.Click.Line);
        return GutterAnswer.Taken;
    }

    /// <summary>One file's breakpoints, followed as the column's change.</summary>
    private sealed class Resting(BreakpointColumn column, Func<string?> path) : IGutterColumn
    {
        public event EventHandler? Changed
        {
            add => column.Changed += value;
            remove => column.Changed -= value;
        }

        public double Width(GutterFont font) => font.LineHeight;

        public void Draw(GutterFrame frame) => BreakpointColumn.Draw(frame, column.LinesOf(path()), column.ExecutionIn(path()));

        public void Tint(LineTints tints) => BreakpointColumn.Tint(tints, column.LinesOf(path()), column.ExecutionIn(path()));

        public GutterAnswer Press(GutterPress press) => GutterAnswer.Passed;
    }
}
