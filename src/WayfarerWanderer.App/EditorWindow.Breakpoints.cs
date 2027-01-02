using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    private LineBreakpoint? CurrentPoint => Breakpoints.At(Editor.CaretPosition.Line);

    private void AddBreakpointActions()
    {
        Debugging.Breakpoints Model() => Breakpoints.Model;
        string? NeedsPoint() => CurrentPoint == null ? "No breakpoint on this line" : null;
        string? NeedsAny() => Model().All.Count == 0 ? "No breakpoints are set" : null;
        void Add(string id, string title, Action run, Func<string?>? why = null) =>
            Actions.Registry.Add(new IdeAction(id, title, "Debug", _ => run()) { WhyNot = _ => why?.Invoke() });

        Add(A.EditBreakpoint, "Edit Breakpoint…", () => EditPoint(CurrentPoint!), NeedsPoint);
        Add(A.ViewBreakpoints, "View Breakpoints…", () => ViewPoints(CurrentPoint));
        Add(A.ToggleBreakpointEnabled, "Toggle Breakpoint Enabled", () =>
        {
            var point = CurrentPoint!;
            point.Enabled = !point.Enabled;
            point.Binding = null;
            Model().Change();
        }, NeedsPoint);
        Add(A.ToggleTemporaryBreakpoint, "Toggle Temporary Breakpoint", () =>
        {
            if (CurrentPoint is { Temporary: true } old) Model().Remove(old);
            else if (CurrentPoint is { } point) { point.Temporary = true; Model().Change(); }
            else Model().Add(new LineBreakpoint(SourcePath!, Editor.CaretPosition.Line) { Temporary = true });
        }, () => SourcePath == null ? "Open a source file" : null);
        Add(A.ToggleMethodBreakpoint, "Toggle Method Breakpoint", () => IdeErrors.Observe(ToggleMethodAsync()),
            () => SourcePath == null || Session == null || Path.GetExtension(SourcePath) is not (".java" or ".kt" or ".kts") ? "Open a Java or Kotlin source file in a project" :
                !Session.IsTrusted ? "Trust the folder to read method symbols" : null);
        Actions.Registry.Add(new IdeAction(A.MuteBreakpoints, "Mute Breakpoints", "Debug", _ => Model().Muted = !Model().Muted)
        {
            WhyNot = _ => Model().Muted ? null : NeedsAny(), IsChecked = _ => Model().Muted,
        });
        Add(A.RemoveAllBreakpoints, "Remove All Breakpoints…", () => IdeErrors.Observe(RemovePointsAsync()), NeedsAny);
        Add(A.BreakpointsExport, "Export Breakpoints…", () => IdeErrors.Observe(TransferPointsAsync(true)), NeedsAny);
        Add(A.BreakpointsImport, "Import Breakpoints…", () => IdeErrors.Observe(TransferPointsAsync(false)));
        breakpointMarks.Edit = EditPoint;
        breakpointMarks.Bind(Model());
        splits.ForEachGroup(group =>
        {
            CodeEditor editor = group.Editor;
            editor.GutterHovered += (_, click) =>
            {
                if (editor.IsOnGutterColumn(group.Breakpoints, click.Position) && group.Breakpoints.At(click.Line) is { } point)
                {
                    ToolTip.SetTip(editor, point.Status);
                    ToolTip.SetIsOpen(editor, true);
                }
                else ToolTip.SetTip(editor, null);
            };
            editor.HoverEnded += (_, _) => ToolTip.SetTip(editor, null);
            editor.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (group == splits.Active && CurrentPoint != null && A.Presses(A.EditBreakpoint, e))
                {
                    EditPoint(CurrentPoint);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        });
    }

    /// <summary>The folder's breakpoints and its debugger's stop let go of, no split's file having any until one shows.</summary>
    private void ResetBreakpoints()
    {
        breakpointMarks.Reset();
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            group.Breakpoints.Select(null);
        }
    }

    private async Task RemovePointsAsync()
    {
        var model = Breakpoints.Model;
        if (await ConfirmAsync("Remove All Breakpoints", "Remove all breakpoints from this folder?", "Remove All"))
            model.Restore([]);
    }

    private void EditPoint(LineBreakpoint point)
    {
        var popup = new BreakpointPopup(this, point);
        ShowSearch(popup, popup, more => { if (more) ViewPoints(point); }, UnderLine(point.Shown, 440));
        Dispatcher.UIThread.Post(() =>
        {
            if (SearchShown == popup) popup.Properties.Condition.Focus();
        }, DispatcherPriority.Loaded);
    }

    private Point? UnderLine(int line, double height)
    {
        var at = Editor.TranslatePoint(Editor.GutterPoint(line), this);
        return at is { } p ? new Point(p.X, Math.Min(p.Y, Bounds.Height - height)) : null;
    }

    internal void GoToBreakpoint(LineBreakpoint point) => NavigateTo(point.Path, new(point.Line, 0));
    private void ViewPoints(Breakpoint? point) => IdeErrors.Observe(new BreakpointsWindow(this, point).ShowDialog(this));

    private async Task ToggleMethodAsync()
    {
        if (SourcePath is not { } path) return;
        var editor = Editor;
        var document = editor.Document;
        var caret = Editor.CaretPosition;
        try
        {
            var symbols = await OutlineForAgentAsync(path, _ => { }, CancellationToken.None);
            if (SourcePath != path || !Shows(editor, document)) return;
            var chain = symbols.Where(s => s.Spans(caret.Line)).OrderBy(s => s.Depth).ToArray();
            var method = chain.LastOrDefault(s => s.Kind is SymbolKind.Method or SymbolKind.Function or SymbolKind.Constructor);
            string type = string.Join('$', chain.Where(s => s.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum)
                .Select(s => s.Name.Split('<')[0]));
            if (type.Length == 0 && path.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)) type = JunitTestDiscovery.KotlinFacadeClassName(Path.GetFileNameWithoutExtension(path));
            if (method == null || type.Length == 0) { StatusText = "No method at the caret"; return; }
            string package = Regex.Match(Editor.Document.Snapshot.ToString(), @"(?m)^\s*package\s+([\w.]+)").Groups[1].Value;
            string name = (package.Length > 0 ? package + "." : "") + type + "." +
                (method.Kind == SymbolKind.Constructor ? "<init>" : method.Name.Split('(')[0]);
            var model = Breakpoints.Model;
            if (model.All.OfType<MethodBreakpoint>().FirstOrDefault(p => p.Name == name) is { } old) model.Remove(old);
            else model.Add(new MethodBreakpoint(name));
            StatusText = name;
        }
        catch (Exception error) { StatusText = error.Message; }
    }

    /// <summary>The exceptions of the JDKs asked so far, by their homes where builds are linked, and the first one's alone (none) where not.</summary>
    private readonly Dictionary<string, Task<string[]>> jdkExceptions = [];
    internal async Task<IEnumerable<object>> ExceptionNamesAsync(string? query, CancellationToken cancel)
    {
        await ShellReady.Landed.WaitAsync(cancel);
        bool linked = Session?.Linked.HasLinks == true;
        string? home = (linked ? DebuggedBuild().Build?.Snapshot : Session?.Snapshot)?.Modules.FirstOrDefault()?.RuntimeToolchain.Home ?? JdkScanner.OnPath();
        string kept = linked ? home ?? string.Empty : string.Empty;
        if (!jdkExceptions.TryGetValue(kept, out Task<string[]>? reading)) jdkExceptions[kept] = reading = Task.Run(() => ReadExceptions(home));
        var names = await reading.WaitAsync(cancel);
        IEnumerable<string> found = [];
        if (!string.IsNullOrWhiteSpace(query))
        {
            try
            {
                var rows = await WorkspaceSymbolsAsync(query, cancel);
                found = rows.Where(r => r.Kind == SymbolKind.Class).Select(r => r.Detail == null ? r.Name : r.Detail + "." + r.Name);
            }
            catch (SearchFailed) { }
        }
        return found.Concat(names).Where(n => n.Contains(query ?? "", StringComparison.OrdinalIgnoreCase)).Distinct().Take(200);
    }

    private static string[] ReadExceptions(string? home)
    {
        List<string> names = ["Any exception", "java.lang.Exception", "java.lang.RuntimeException", "java.lang.IllegalArgumentException",
            "java.lang.IllegalStateException", "java.lang.NullPointerException", "java.lang.Error", "java.io.IOException"];
        try
        {
            if (home != null && JdkRegistry.SourcesOf(home) is { } source)
            {
                using var archive = ZipFile.OpenRead(source);
                foreach (var item in archive.Entries)
                {
                    if (!item.Name.EndsWith("Exception.java", StringComparison.Ordinal) && !item.Name.EndsWith("Error.java", StringComparison.Ordinal)) continue;
                    string path = item.FullName[..^5];
                    if (path.Split('/')[0].Contains('.')) path = path[(path.IndexOf('/') + 1)..];
                    names.Add(path.Replace('/', '.'));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return [.. names];
    }

    private async Task TransferPointsAsync(bool export)
    {
        var model = Breakpoints.Model;
        var session = Session;
        try
        {
            if (export)
            {
                if (await Pickers.SaveAsync(this, "Export Breakpoints", "breakpoints.json", "json", Pickers.Type("JSON", ["*.json"])) is not { } path) return;
                await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
                await JsonSerializer.SerializeAsync(stream, model.Capture(), StateFile.Options);
            }
            else
            {
                var file = (await StorageProvider.OpenFilePickerAsync(new() { Title = "Import Breakpoints" })).FirstOrDefault();
                if (file == null) return;
                await using var stream = await file.OpenReadAsync();
                string? root = session?.Root;
                JvmBreakpoint[] points = await BackgroundWork.Run(async () =>
                {
                    const int maxBytes = 16 * 1024 * 1024;
                    Stream source = stream;
                    MemoryStream? bounded = null;
                    if (stream.CanSeek)
                    {
                        if (stream.Length > maxBytes) throw new IOException("The breakpoints file is too large.");
                    }
                    else
                    {
                        bounded = new MemoryStream();
                        byte[] chunk = new byte[64 * 1024];
                        int total = 0, readCount;
                        while ((readCount = await stream.ReadAsync(chunk)) > 0)
                        {
                            total += readCount;
                            if (total > maxBytes) throw new IOException("The breakpoints file is too large.");
                            bounded.Write(chunk, 0, readCount);
                        }
                        bounded.Position = 0;
                        source = bounded;
                    }
                    await using (bounded)
                    {
                        JvmBreakpoint[] read = await JsonSerializer.DeserializeAsync<JvmBreakpoint[]>(source, StateFile.Options) ?? throw new JsonException();
                        return read.Select(p =>
                        {
                            if (p is null || p.Path is not { Length: > 0 } raw) return p;
                            string at = Path.IsPathRooted(raw) || root is null ? raw : Path.Combine(root, raw);
                            if (FoundPaths.WhyNotAsked(at) is FoundPathRefusal.Malformed) return p with { Path = null };
                            return p with { Path = FoundPaths.Canonical(Path.GetFullPath(at)) };
                        }).OfType<JvmBreakpoint>().ToArray();
                    }
                });
                if (closing || model != Breakpoints.Model || !ReferenceEquals(Session, session)) return;
                int added = model.Import(points);
                StatusText = $"Imported {added} breakpoint(s)";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { StatusText = ex.Message; }
    }

    private void ShowException(JvmDebugPause pause)
    {
        if (pause.Exception == null || pause.Frames.FirstOrDefault(f => f.Path != null) is not { } top) return;
        var card = new ExceptionCard(pause, () =>
        {
            if (Clipboard is { } clipboard)
                IdeErrors.Observe(clipboard.SetTextAsync(string.Join(Environment.NewLine, new[] { pause.Exception }.Concat(pause.Frames.Select(f => f.Display)))));
        });
        ShowSearch(card, card, frame => { if (frame != null) OpenFrame(frame); }, UnderLine(top.Line - 1, 260));
        Dispatcher.UIThread.Post(() => { if (SearchShown == card) card.Focus(); }, DispatcherPriority.Loaded);
    }
}
