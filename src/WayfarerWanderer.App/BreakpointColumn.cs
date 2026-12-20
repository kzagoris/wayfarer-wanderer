using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using WayfarerWanderer.App.Debugging;
using Passenger;
using Passenger.Editor;

namespace WayfarerWanderer.App;

/// <summary>The window's breakpoints and the line its debugger stopped on, which every split's
/// <see cref="BreakpointColumn"/> draws for its own file.</summary>
public sealed class BreakpointMarks
{
    public Breakpoints Model { get; private set; } = new();
    internal Action<LineBreakpoint>? Edit { get; set; }

    internal string? ExecutionPath { get; private set; }
    internal int ExecutionLine { get; private set; } = -1;

    /// <summary>A breakpoint was set, changed or removed, or the line stopped on moved.</summary>
    public event EventHandler? Changed;

    internal void Bind(Breakpoints model)
    {
        Model.Redraw -= Refresh;
        Model = model;
        Model.Redraw += Refresh;
        Refresh();
    }

    /// <summary>The line the debugger stopped on (0-based), marked by an arrow while its source shows; null takes it away.</summary>
    internal void MarkExecution(string? path, int line)
    {
        ExecutionPath = path;
        ExecutionLine = path is null ? -1 : line;
        Refresh();
    }

    internal void Reset()
    {
        Model.Flush();
        ExecutionPath = null;
        ExecutionLine = -1;
        Bind(new());
    }

    private void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>A split's gutter column of breakpoints: those of the file its editor shows, and the line stopped on there.</summary>
public sealed class BreakpointColumn(BreakpointMarks marks, Action<int> clickLine) : IGutterColumn
{
    public Breakpoints Model => marks.Model;
    private string? selectedPath = "";
    private EventHandler? changed;

    internal void Select(string? path)
    {
        selectedPath = path;
        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The line marked as the one stopped on in the source shown, or -1.</summary>
    public int ExecutionLine => marks.ExecutionPath is { } stopped && selectedPath is not null &&
        Passenger.Core.PathNames.Same(stopped, selectedPath) ? marks.ExecutionLine : -1;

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

    /// <summary>The window's breakpoints changed, or the file shown did.</summary>
    public event EventHandler? Changed
    {
        add
        {
            changed += value;
            marks.Changed += value;
        }
        remove
        {
            changed -= value;
            marks.Changed -= value;
        }
    }

    public bool IsMarked(int line) => At(line) != null;

    internal void Toggle(int line)
    {
        if (selectedPath == null) return;
        if (At(line) is { } point) Model.Remove(point);
        else if (!Remove(selectedPath, line)) Set(selectedPath, line);
    }

    public double Width(GutterFont font) => font.LineHeight;

    public bool IsInteractive(int line) => selectedPath is not null;

    public void Draw(GutterFrame frame) => Draw(frame, selectedPath == null ? [] : Model.In(selectedPath), ExecutionLine);

    private static void Draw(GutterFrame frame, IEnumerable<LineBreakpoint> lines, int execution)
    {
        foreach (var line in frame.Lines)
        {
            var center = new Point(frame.Left + frame.Width / 2, line.Top + frame.LineHeight / 2);
            bool hovered = frame.IsHovered(line.Line);
            if (hovered)
            {
                Rect pill = new(frame.Left + 1, line.Top + 1, Math.Max(0, frame.Width - 2), Math.Max(0, frame.LineHeight - 2));
                frame.Context.DrawRectangle(frame.Brush(TokenKeys.Hover), null, pill, 4, 4);
            }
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
            else if (hovered && line.Line != execution)
            {
                double radius = Math.Min(6, frame.LineHeight / 3);
                using var opacity = frame.Context.PushOpacity(0.35);
                frame.Context.DrawEllipse(frame.Brush(TokenKeys.Editor_Breakpoint), null, center, radius, radius);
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
    public void Tint(LineTints tints)
    {
        IEnumerable<LineBreakpoint> lines = selectedPath == null ? [] : Model.In(selectedPath);
        int execution = ExecutionLine;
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
            if (press.Click.Context) { marks.Edit?.Invoke(point); return GutterAnswer.Taken; }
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
}
