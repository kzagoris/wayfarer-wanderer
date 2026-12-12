// From Passenger bf8e6c201 src/Passenger.App/Debugging/Breakpoints.cs, MIT (notices/Passenger/LICENSE)
// Adapted to one active JVM per folder and the editor's AnchoredLine.
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Debugging;

public abstract class Breakpoint
{
    private static int lastKey;
    public int Key { get; } = Interlocked.Increment(ref lastKey);
    public bool Enabled { get; set; } = true;
    private bool? suspend;
    public bool Suspend { get => suspend ?? string.IsNullOrWhiteSpace(LogMessage); set => suspend = value; }
    public string? Condition { get; set; }
    public string? HitCondition { get; set; }
    public string? LogMessage { get; set; }
    internal JvmBinding? Binding { get; set; }
    internal bool Muted { get; set; }
    public string Status => !Enabled ? "Off" : Muted ? "Muted" : Binding switch
    {
        null => "Enabled",
        { Message: "Pending class load" } => "Pending",
        { Verified: false } => "Not bound: " + Binding.Message,
        _ when this is LineBreakpoint line && line.Shown != line.Line => $"Moved from line {line.Line + 1} to {line.Shown + 1}",
        _ => "Bound",
    };

    internal string Display => this is LineBreakpoint line ? $"{System.IO.Path.GetFileName(line.Path)}:{line.Line + 1}" : Location().Name!;
    internal abstract JvmBreakpoint Location();
    internal JvmBreakpoint Capture() => Location() with
    {
        Enabled = Enabled, Suspend = Suspend, Condition = Condition, HitCondition = HitCondition, LogMessage = LogMessage,
    };

    internal void Apply(JvmBreakpoint p)
    {
        if (Capture() != p) Binding = null;
        Enabled = p.Enabled;
        suspend = p.Suspend;
        Condition = p.Condition;
        HitCondition = p.HitCondition;
        LogMessage = p.LogMessage;
    }
}

public sealed class LineBreakpoint(string path, int line) : Breakpoint
{
    internal AnchoredLine At { get; } = new(line);
    public string Path { get; } = path;
    public int Line => At.Line;
    internal int? CompiledLine { get; set; }
    public int Shown => Binding is { Verified: true, Line: > 0 } b
        ? Math.Max(0, Line + b.Line - 1 - (CompiledLine ?? Line)) : Line;
    public bool Temporary { get; set; }
    internal override JvmBreakpoint Location() => new(Key, Path, Line + 1, Temporary: Temporary);
}

public sealed class MethodBreakpoint(string name) : Breakpoint
{
    public string Name { get; set; } = name;
    public bool Exit { get; set; }
    internal override JvmBreakpoint Location() => new(Key, Name: Name, Exit: Exit);
}

public sealed class ExceptionBreakpoint(string name) : Breakpoint
{
    public string Name { get; set; } = name;
    public bool Caught { get; set; } = true;
    public bool Uncaught { get; set; } = true;
    public string? ClassFilter { get; set; }
    internal override JvmBreakpoint Location() => new(Key, Name: Name, Exception: true, Caught: Caught, Uncaught: Uncaught, ClassFilter: ClassFilter);
}

public sealed class Breakpoints
{
    private readonly List<Breakpoint> points = [];
    private readonly Dictionary<string, TextDocument> open = new(PathNames.Comparer);
    private KeptFile<JvmBreakpoint[]>? file;
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    public IReadOnlyList<Breakpoint> All => points;
    public IEnumerable<LineBreakpoint> In(string path) => points.OfType<LineBreakpoint>().Where(p => PathNames.Same(p.Path, path));
    public event Action? Changed;
    public event Action? Redraw;
    public bool Muted
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            foreach (var point in points) { point.Muted = value; point.Binding = null; }
            Change();
        }
    }

    internal void Keep(string? folder)
    {
        if (folder == null) return;
        KeptFile<JvmBreakpoint[]> kept = new(Path.Combine(folder, "breakpoints.json"), () => []);
        Restore(kept.Value);
        file = kept;
        save.Tick += (_, _) => Flush();
    }

    internal void Flush()
    {
        if (!save.IsEnabled) return;
        save.Stop();
        var copy = Capture();
        file?.Change(_ => copy);
    }

    internal JvmBreakpoint[] Capture() => [.. points.Select(p => p.Capture())];

    // Edits move the editor anchor, but the running JVM still has the launch build's line table.
    internal JvmBreakpoint[] ForDebugger()
    {
        foreach (var line in points.OfType<LineBreakpoint>()) line.CompiledLine ??= line.Line;
        return Muted ? [] : [.. points.Select(p => p is LineBreakpoint { CompiledLine: int line }
            ? p.Capture() with { Line = line + 1 } : p.Capture())];
    }

    internal void Restore(JvmBreakpoint[] items)
    {
        foreach (var line in points.OfType<LineBreakpoint>()) line.At.Detach();
        points.Clear();
        Import(items, restoring: true);
    }

    internal int Import(JvmBreakpoint[] items, bool restoring = false)
    {
        int before = points.Count;
        foreach (var item in items)
        {
            if (item is null) continue;
            Breakpoint point;
            if (item.Path is { } path && Path.IsPathFullyQualified(path) && item.Line > 0)
                point = new LineBreakpoint(path, item.Line - 1) { Temporary = item.Temporary };
            else if (!string.IsNullOrWhiteSpace(item.Name))
                point = item.Exception ? new ExceptionBreakpoint(item.Name) { Caught = item.Caught, Uncaught = item.Uncaught, ClassFilter = item.ClassFilter }
                    : new MethodBreakpoint(item.Name) { Exit = item.Exit };
            else continue;
            point.Apply(item);
            // Two points at the same method or exception can have different conditions or logs.
            // Keep every saved point on reopen, but make repeated imports idempotent.
            if (!restoring)
            {
                if (point is LineBreakpoint line && In(line.Path).Any(p => p.Line == line.Line)) continue;
                var candidate = point.Capture();
                if (points.Any(p => p.Capture() == candidate with { Id = p.Key })) continue;
            }
            Insert(point);
        }
        Change();
        return points.Count - before;
    }

    private void Insert(Breakpoint point)
    {
        point.Muted = Muted;
        points.Add(point);
        if (point is LineBreakpoint line && open.TryGetValue(line.Path, out var document)) line.At.Attach(document);
    }

    public void Add(Breakpoint point) { Insert(point); Change(); }
    public void Remove(Breakpoint point)
    {
        if (!points.Remove(point)) return;
        if (point is LineBreakpoint line) line.At.Detach();
        Change();
    }

    public void Change()
    {
        if (file != null) { save.Stop(); save.Start(); }
        Changed?.Invoke();
        Redraw?.Invoke();
    }

    internal void Hit(int id)
    {
        if (points.Find(p => p.Key == id) is LineBreakpoint { Temporary: true } line) Remove(line);
    }

    internal void Report(JvmBinding? binding)
    {
        if (binding == null)
        {
            foreach (var point in points)
            {
                point.Binding = null;
                if (point is LineBreakpoint line) line.CompiledLine = null;
            }
        }
        else
        {
            var point = points.Find(p => p.Key == binding.Id);
            if (point == null || !point.Enabled || Muted || point.Binding == binding) return;
            point.Binding = binding;
        }
        Redraw?.Invoke();
    }

    internal void Attach(string path, TextDocument document)
    {
        open[path] = document;
        foreach (var p in In(path)) p.At.Attach(document);
    }

    internal void Detach(string path)
    {
        open.Remove(path);
        foreach (var p in In(path)) p.At.Detach();
    }

    internal void Follow(string path, DocumentChangedEventArgs change)
    {
        bool moved = false;
        HashSet<int> occupied = [];
        foreach (var p in In(path).OrderBy(p => p.Line).ToArray())
        {
            if (p.Line >= change.Before.LineCount) continue;
            var span = change.Before.GetLine(p.Line);
            int previousEnd = p.Line == 0 ? -1 : change.Before.GetLine(p.Line - 1).End;
            int nextStart = p.Line + 1 < change.Before.LineCount ? change.Before.GetLineStart(p.Line + 1) : int.MaxValue;
            bool deleted = change.Edits.Any(e => e.Length > 0 && e.Start <= span.Start && e.Start + e.Length >= span.End &&
                (e.Start <= previousEnd || e.Start + e.Length >= nextStart));
            if (!deleted) moved |= p.At.Follow();
            if (deleted || !occupied.Add(p.Line))
            {
                points.Remove(p);
                p.At.Detach();
                moved = true;
            }
        }
        if (moved) Change();
    }
}
