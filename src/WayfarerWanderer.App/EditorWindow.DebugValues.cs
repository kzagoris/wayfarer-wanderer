using Avalonia;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Dap;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The debugger's values in the editor, as IntelliJ shows them while a program is paused: a card with the value
/// of the expression the mouse rests on (read without side effects), Quick Evaluate Expression's card at the caret or
/// the selection, Evaluate Expression putting either in the Debug window's box, Add to Watches, and inline values after
/// the lines of the stopped method.</summary>
public sealed partial class EditorWindow
{
    private ValueCard? valueCard
    {
        get => Cards.Value;
        set => Cards.Value = value;
    }

    private TextDocument? annotated;

    /// <summary>The values each method's frame showed at the last stop in it, and those that stop's step changed, by the
    /// session, type and method: a step's changes stay marked as another frame is looked at and this one again, until the
    /// next stop in the method.</summary>
    private readonly Dictionary<(JvmDebugSession? Session, string Type, string Method), (Dictionary<string, string> Values, IReadOnlySet<string> Changed)> stopValues = [];
    private int hovers;

    /// <summary>The card a hover or Quick Evaluate shows: for tests.</summary>
    public ValueCard ValueCard => valueCard ??= NewValueCard();

    private ValueCard NewValueCard()
    {
        ValueCard card = new(Editor);
        card.View.SetValueRequested += (node, text) => UnawaitedWork.Observe(DebugTool.SetValueAsync(node, text));
        card.View.WatchRequested += expression =>
        {
            DebugTool.AddWatch(expression);
            ToolDock.Show(ToolWindowIds.Debug);
        };
        card.View.EvaluateRequested += EvaluateInDebugWindow;
        return card;
    }

    private void AttachDebugValues(DebugToolWindow tool)
    {
        // Of the programs debugged, the editor shows the values of the one whose page is shown.
        tool.ValuesShown += (frame, locals) =>
        {
            if (tool == debugTool) ShowInlineValues(frame, locals);
        };
        tool.Cleared += () =>
        {
            if (tool == debugTool) ForgetDebugValues();
        };
    }

    private void FollowDebugValues()
    {
        // A hint's own card says what is under the pointer on a hint (EditorWindow.HintCard).
        splits.ForEachEditor(editor =>
        {
            editor.Hovered += (_, e) =>
            {
                if (editor == Editor && e.Hint is null) UnawaitedWork.Observe(HoverValueAsync(e.Offset));
            };
            editor.HoverEnded += (_, _) =>
            {
                if (editor != Editor) return;
                int hover = ++hovers;
                // A moment to reach the card from the word.
                DispatcherTimer.RunOnce(() =>
                {
                    if (hover == hovers && valueCard is { IsOpen: true, IsSticky: false, IsPointerOver: false }) valueCard.Close();
                }, TimeSpan.FromMilliseconds(400));
            };
        });
    }

    /// <summary>The value card gone, with any value a hover still waits for.</summary>
    private void CloseValueCard()
    {
        hovers++;
        valueCard?.Close();
    }

    private void AddDebugValueActions()
    {
        Actions.Add(new EditorAction(AppActions.Evaluate, "Evaluate Expression…", () => Session?.IsPaused == true,
            () => EvaluateInDebugWindow(ExpressionAtCaret() ?? "")));
        Actions.Add(new EditorAction(AppActions.QuickEvaluate, "Quick Evaluate Expression",
            () => Session?.IsPaused == true && ExpressionAtCaret() is not null, () => UnawaitedWork.Observe(QuickEvaluateAsync())));
        Actions.Add(new EditorAction(AppActions.AddToWatches, "Add to Watches",
            () => Session?.IsDebugging == true && ExpressionAtCaret() is not null, () =>
            {
                if (ExpressionAtCaret() is not { } expression) return;
                DebugTool.AddWatch(expression);
                ToolDock.Show(ToolWindowIds.Debug);
            }));
    }

    private void EvaluateInDebugWindow(string expression)
    {
        ToolDock.Show(ToolWindowIds.Debug);
        DebugTool.EvaluateIn(expression);
    }

    /// <summary>The selection, else the field access chain at the caret.</summary>
    private string? ExpressionAtCaret()
    {
        if (!Editor.IsVisible || Editor.Document is not { } document) return null;
        Selection primary = Editor.Selections.Primary;
        TextSnapshot text = document.Snapshot;
        if (!primary.IsEmpty) return text.GetText(primary.Start, primary.Length).Trim() is { Length: > 0 } selected ? selected : null;
        return JavaDebugText.ExpressionAt(text, primary.Caret);
    }

    /// <summary>Whether the editor shows the source of the frame expressions are evaluated in.</summary>
    private JvmDebugFrame? FrameShown() =>
        debugTool?.SelectedFrame is { Path: { } path } frame && SourcePath is { } shown && PathNames.Same(path, shown) ? frame : null;

    private async Task HoverValueAsync(int offset)
    {
        hovers++;
        if (Session?.IsPaused != true || debugTool?.Session is not { } session || FrameShown() is not { } frame) return;
        if (valueCard is { IsOpen: true, IsSticky: true }) return;
        TextSnapshot text = Editor.Document.Snapshot;
        if (JavaDebugText.ExpressionAt(text, offset) is not { } expression) return;
        int hover = hovers;
        try
        {
            JvmDebugVariable value = await session.EvaluateAsync(expression, frame.Id, "hover");
            if (hover != hovers || Editor.Document.Snapshot != text || DebugTool.SelectedFrame != frame) return;
            ShowValue(session, expression, value, JavaDebugText.ExpressionStart(text, offset), sticky: false);
        }
        catch (Exception error) when (error is DapException or InvalidOperationException or IOException or OperationCanceledException)
        {
            // Nothing to show where the hover reads no value.
        }
    }

    /// <summary>Quick Evaluate Expression: the selection, else the expression at the caret, evaluated as the Evaluate box
    /// does (calls run), its value a card at the expression; one that does not evaluate shows why.</summary>
    private async Task QuickEvaluateAsync()
    {
        if (DebugTool.Session is not { } session || DebugTool.SelectedFrame is not { } frame || ExpressionAtCaret() is not { } expression) return;
        int? stop = Session?.SelectedDebug.StopCount;
        CodeEditor editor = Editor;
        TextSnapshot text = editor.Document.Snapshot;
        Selection primary = editor.Selections.Primary;
        int start = primary.IsEmpty ? Math.Max(0, JavaDebugText.ExpressionStart(text, primary.Caret)) : primary.Start;
        JvmDebugVariable value;
        try
        {
            value = await session.EvaluateAsync(expression, frame.Id);
        }
        catch (Exception error) when (error is DapException or InvalidOperationException or IOException or OperationCanceledException)
        {
            value = new JvmDebugVariable(expression, $"Cannot evaluate: {error.Message}", "", 0);
        }
        if (editor != Editor || editor.Document.Snapshot != text || DebugTool.Session != session || DebugTool.SelectedFrame != frame) return;
        // Two copies may stand at equal frames, and one may stop at the same line again.
        if (Session is not { IsPaused: true } shown || shown.SelectedDebug.StopCount != stop) return;
        ShowValue(session, expression, value, start, sticky: true);
    }

    private void ShowValue(JvmDebugSession session, string expression, JvmDebugVariable value, int start, bool sticky)
    {
        Point at = Editor.PointOf(Math.Max(0, start));
        VariableNode node = value.Value.StartsWith("Cannot ", StringComparison.Ordinal)
            ? new VariableNode(expression, value.Value, "", 0, null)
            : new VariableNode(expression, value.Value, value.Type, value.Reference, session.VariablesAsync, expression: expression);
        ValueCard.Show(node, new Point(at.X, at.Y + Editor.LineHeight + 2), sticky);
    }

    /// <summary>The frame's values after the lines of its method that name them, in the file shown for it.</summary>
    private void ShowInlineValues(JvmDebugFrame frame, IReadOnlyList<JvmDebugVariable> locals)
    {
        ForgetInlineValues();
        if (frame.Path is not { } path || frame.Line < 1 || !documents.TryGetValue(Path.GetFullPath(path), out OpenDocument? source)) return;
        if (Decorated(source.Document) is not { } decorations) return;
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (JvmDebugVariable local in locals)
            if (local.Name != "this") values[local.Name] = local.Value;
        decorations.SetLineAnnotations(JavaDebugText.InlineValues(source.Document.Snapshot, frame.Line - 1, values, ChangedAtStop(frame, values)));
        annotated = source.Document;
    }

    /// <summary>The values a step changed in <paramref name="frame"/>'s method: against its last stop, or as that stop said
    /// where these are its values again (another frame looked at, then this one).</summary>
    private IReadOnlySet<string> ChangedAtStop(JvmDebugFrame frame, Dictionary<string, string> values)
    {
        JvmDebugSession? session = DebugTool.Session;
        foreach (var key in stopValues.Keys.Where(k => k.Session != session && Session?.Runs.OfType<DebugRun>().Any(run => run.Debugger == k.Session) != true).ToList()) stopValues.Remove(key);
        (JvmDebugSession?, string, string) method = (session, frame.Type, frame.Method);
        stopValues.TryGetValue(method, out var last);
        if (last.Values is { } before && before.Count == values.Count && before.All(p => values.TryGetValue(p.Key, out string? v) && v == p.Value))
            return last.Changed;
        IReadOnlySet<string> changed = JavaDebugText.ChangedSince(last.Values, values);
        stopValues[method] = (values, changed);
        return changed;
    }

    private void ForgetInlineValues()
    {
        if (annotated is not null) Decorated(annotated)?.SetLineAnnotations([]);
        annotated = null;
    }

    /// <summary>The program runs on: the values read at the stop go.</summary>
    private void ForgetDebugValues()
    {
        hovers++;
        valueCard?.Close();
        ForgetInlineValues();
    }
}
