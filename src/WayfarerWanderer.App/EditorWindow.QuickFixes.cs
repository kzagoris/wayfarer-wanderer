using System.Text.Json;
using Avalonia;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Quick fixes, as IntelliJ IDEA's Alt+Enter and VS Code's light bulb offer them: the language server's code
/// actions (<c>textDocument/codeAction</c>) for the problems where they are asked. The problem card offers the first fix
/// under its problems and More actions… for the rest; Show Context Actions (Alt+Enter, Ctrl+. by keymap) lists them all
/// at the caret, a name typed narrowing them. A fix is applied to the open file as one undo step, and only while its text
/// is the text the fix was worked out for; one that would change another file, or create, rename or delete one, is not
/// offered (<see cref="QuickFixes.Parse"/>).</summary>
public sealed partial class EditorWindow
{
    private CancellationTokenSource? quickFixAsk;

    /// <summary>Supplies a <c>textDocument/codeAction</c> answer in place of the language servers: for tests.</summary>
    public Func<string, TextRange, CancellationToken, Task<JsonElement>>? QuickFixProvider { get; set; }

    /// <summary>The Show Context Actions list open now, or null: for tests.</summary>
    public QuickFixPopup? QuickFixesShown => SearchShown as QuickFixPopup;

    private void AddQuickFixes()
    {
        Actions.Registry.Add(new IdeAction(AppActions.QuickFix, "Show Context Actions", "Code", _ => IdeErrors.Observe(ShowQuickFixesAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Quick Fix", "Code Actions", "Intention Actions", "Light Bulb", "Fix"],
        });
    }

    /// <summary>Supplies a <c>codeAction/resolve</c> answer in place of the language servers: for tests.</summary>
    public Func<JsonElement, CancellationToken, Task<JsonElement>>? QuickFixResolver { get; set; }

    /// <summary>The server's edits for an action it offered without them, asked of <paramref name="path"/>'s running server.</summary>
    private async Task<JsonElement> ResolveQuickFixAsync(string path, JsonElement action, CancellationToken cancel)
    {
        if (QuickFixResolver is { } resolver)
        {
            return await resolver(action, cancel);
        }
        if (Language(path) is null || RunningServerFor(path) is null)
        {
            throw new InvalidOperationException("its language server is not running");
        }
        JvmLanguageClient client = await LanguageClientAsync(path, cancel);
        return await client.RequestAsync("codeAction/resolve", action, cancel);
    }

    /// <summary>The fixes for <paramref name="problems"/> of <paramref name="path"/>, asked over <paramref name="range"/> of
    /// its text as it reads now; none when the text changes meanwhile, or when no server is running and
    /// <paramref name="startServer"/> is false.</summary>
    public async Task<IReadOnlyList<QuickFix>> QuickFixesAsync(string path, TextDocument document, TextRange range, IReadOnlyList<Marker> problems,
        bool startServer, CancellationToken cancel)
    {
        TextSnapshot text = document.Snapshot;
        JsonElement answer;
        if (QuickFixProvider is { } provider)
        {
            answer = await provider(path, range, cancel);
        }
        else
        {
            if (AssistFor(path) is not null || Language(path) is null || (startServer ? !SemanticAvailable() : RunningServerFor(path) is null))
            {
                return [];
            }
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!sentSources.TryGetValue(path, out (int Version, TextSnapshot Text) sent) || !ReferenceEquals(sent.Text, text))
            {
                return [];
            }
            answer = await client.RequestAsync("textDocument/codeAction", new
            {
                textDocument = DocumentId(path),
                range = new { start = Point(text.GetPosition(range.Start)), end = Point(text.GetPosition(range.End)) },
                context = new { diagnostics = ServerDiagnostics(path, text, problems), triggerKind = 1 },
            }, cancel);
        }
        cancel.ThrowIfCancellationRequested();
        return ReferenceEquals(document.Snapshot, text) ? QuickFixes.Parse(answer, path, text) : [];
    }

    /// <summary>The problems as the server published them, where they are in <paramref name="text"/> now, with what the
    /// server attached to each: what it works out its fixes from.</summary>
    private List<Dictionary<string, object>> ServerDiagnostics(string path, TextSnapshot text, IReadOnlyList<Marker> problems)
    {
        IReadOnlyList<JvmDiagnostic> published = workspaceDiagnostics.GetValueOrDefault(PathNames.Canonical(path)) ?? [];
        List<Dictionary<string, object>> list = [];
        foreach (Marker problem in problems)
        {
            JvmDiagnostic? from = published.FirstOrDefault(d => d.Code == problem.Code && d.Message == problem.Said);
            int start = Math.Min(problem.Range.Start, text.Length);
            int end = Math.Clamp(problem.Range.End, start, text.Length);
            Dictionary<string, object> said = new()
            {
                ["range"] = new { start = Point(text.GetPosition(start)), end = Point(text.GetPosition(end)) },
                ["severity"] = (int)(from?.Severity ?? problem.Kind switch
                {
                    MarkerKind.Error => JvmDiagnosticSeverity.Error,
                    MarkerKind.Warning => JvmDiagnosticSeverity.Warning,
                    MarkerKind.Info => JvmDiagnosticSeverity.Information,
                    _ => JvmDiagnosticSeverity.Hint,
                }),
                ["message"] = problem.Said,
            };
            if (problem.Code is { } code)
            {
                said["code"] = code;
            }
            if (from?.Source is { } source)
            {
                said["source"] = source;
            }
            if (problem.Kind == MarkerKind.Unnecessary)
            {
                said["tags"] = new[] { 1 };
            }
            if (from?.Data is { } data)
            {
                using JsonDocument parsed = JsonDocument.Parse(data);
                said["data"] = parsed.RootElement.Clone();
            }
            list.Add(said);
        }
        return list;
    }

    /// <summary>The fixes for the problems the card shows, asked as it opens and offered in it once they come, while it
    /// still shows those problems over the same text.</summary>
    private void OfferFixesInCard()
    {
        quickFixAsk?.Cancel();
        quickFixAsk = null;
        if (quickDocCard is not { IsOpen: true } card || card.Problems is not { Count: > 0 } problems || SourcePath is not { } path)
        {
            return;
        }
        CancellationTokenSource ask = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        quickFixAsk = ask;
        TextDocument document = Editor.Document;
        TextSnapshot text = document.Snapshot;
        TextRange range = TextRange.FromBounds(problems.Min(p => p.Range.Start), problems.Max(p => p.Range.End));
        IdeErrors.Observe(OfferAsync());

        async Task OfferAsync()
        {
            try
            {
                IReadOnlyList<QuickFix> fixes = await QuickFixesAsync(path, document, range, problems, startServer: false, ask.Token);
                if (!ask.IsCancellationRequested && card.IsOpen && ReferenceEquals(card.Problems, problems) && ReferenceEquals(document.Snapshot, text)
                    && fixes.Count > 0)
                {
                    card.ShowFixes(fixes, ActionTips.Keys(AppActions.QuickFix));
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                // The card says what is wrong without how to fix it.
            }
            finally
            {
                if (ReferenceEquals(quickFixAsk, ask))
                {
                    quickFixAsk = null;
                }
                ask.Dispose();
            }
        }
    }

    /// <summary>Show Context Actions: the fixes for the problems at the caret (or, where it is on none, those of its line)
    /// and the server's other actions there, listed under the caret; the one chosen applied.</summary>
    public async Task ShowQuickFixesAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return;
        }
        CloseCompletion();
        CloseHintCard();
        CloseQuickDoc();
        TextDocument document = Editor.Document;
        Selection selection = Editor.Selections.Primary;
        int caret = selection.Caret;
        IReadOnlyList<Marker> problems = ProblemsAt(caret);
        if (problems.Count == 0)
        {
            LineSpan line = document.Snapshot.GetLine(document.Snapshot.GetLineFromOffset(caret));
            problems = Worst(Editor.Markers.Where(m => m.Range.Start <= line.End && m.Range.End >= line.Start));
        }
        TextRange range = TextRange.FromBounds(Math.Min(selection.Anchor, selection.Caret), Math.Max(selection.Anchor, selection.Caret));
        IReadOnlyList<QuickFix> fixes;
        try
        {
            fixes = await QuickFixesAsync(path, document, range, problems, startServer: true, semanticLifetime.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            StatusText = "No context actions: " + error.Message;
            return;
        }
        if (SourcePath != path || !ReferenceEquals(Editor.Document, document) || Editor.Selections.Primary.Caret != caret)
        {
            return;
        }
        if (fixes.Count == 0)
        {
            StatusText = QuickFixProvider is null && AssistFor(path) is null && Language(path) is not null && !SemanticAvailable()
                ? "Context actions are available once the folder is trusted and its project read"
                : "No context actions here";
            return;
        }
        ShowQuickFixList(fixes, caret);
    }

    /// <summary>The fixes listed under the line of <paramref name="at"/>, the one chosen applied.</summary>
    private void ShowQuickFixList(IReadOnlyList<QuickFix> fixes, int at)
    {
        CloseQuickDoc();
        Point point = Editor.PointOf(Math.Min(at, Editor.Document.Snapshot.Length));
        Point? under = Editor.TranslatePoint(new Point(point.X, point.Y + Editor.LineHeight + 2), this);
        QuickFixPopup popup = new(fixes);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                IdeErrors.Observe(ApplyQuickFixAsync(chosen));
            }
            else
            {
                Editor.Focus();
            }
        }, under);
    }

    /// <summary>Applies a fix to the open file as one undo step, while its text is still the text the fix was worked out
    /// for, its edits asked of the server first where it gave none yet; whether it did.</summary>
    public async Task<bool> ApplyQuickFixAsync(QuickFix fix)
    {
        CloseQuickDoc();
        if (SourcePath is not { } path || !PathNames.Same(path, fix.Path) || !Editor.IsVisible)
        {
            return false;
        }
        TextDocument document = Editor.Document;
        if (!ReferenceEquals(document.Snapshot, fix.Text))
        {
            StatusText = "The file changed since the fix was offered; ask for it again";
            return false;
        }
        if (document.IsReadOnly)
        {
            StatusText = $"{Path.GetFileName(path)} is read-only";
            return false;
        }
        if (fix.Unresolved is { } action)
        {
            JsonElement answer;
            try
            {
                answer = await ResolveQuickFixAsync(path, action, semanticLifetime.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                StatusText = $"{fix.Title} could not be worked out: {error.Message}";
                return false;
            }
            if (SourcePath != path || !ReferenceEquals(Editor.Document, document) || !ReferenceEquals(document.Snapshot, fix.Text))
            {
                StatusText = "The file changed since the fix was offered; ask for it again";
                return false;
            }
            if (QuickFixes.Resolved(fix, answer) is not { } resolved)
            {
                StatusText = $"{fix.Title} changes more than {Path.GetFileName(path)}; only fixes within the open file are applied";
                return false;
            }
            fix = resolved;
        }
        SelectionSet before = Editor.Selections;
        document.BreakUndoGroup();
        document.Edit(fix.Edits, before, TextEditing.MapThrough(before, fix.Edits));
        document.BreakUndoGroup();
        StatusText = fix.Title;
        Editor.Focus();
        return true;
    }
}
