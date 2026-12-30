using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Quick fixes, as IntelliJ IDEA's Alt+Enter and VS Code's light bulb offer them: the language server's code
/// actions (<c>textDocument/codeAction</c>) for the problems where they are asked. The problem card offers the first fix
/// under its problems and More actions… for the rest; Show Context Actions (Alt+Enter, Ctrl+. by keymap) lists them all
/// at the caret, a name typed narrowing them. A fix within the open file is applied as one undo step, while its text is
/// still the text the fix was worked out for. One that changes another file, or creates, renames or deletes one, is
/// previewed first (each file with its action, as Rename's review), then applied as one cross-file command Undo takes
/// back whole; one that is only a server command runs it (<c>workspace/executeCommand</c>), its edits coming back as
/// <c>workspace/applyEdit</c> through that same preview.</summary>
public sealed partial class EditorWindow
{
    private CancellationTokenSource? quickFixAsk;

    /// <summary>Handles a <c>workspace/applyEdit</c> for one command being run: scoped to that command's own
    /// handler (see <see cref="RunQuickFixCommandAsync"/>), never a window-wide count another edit could move.</summary>
    private sealed class CommandApplyTracker
    {
        public int Applied;
    }

    /// <summary>The multi-file preview open now, or null: for tests.</summary>
    public WorkspaceEditPreview? WorkspaceEditPreviewShown { get; private set; }

    /// <summary>Asks the person before a multi-file workspace edit is applied, given its preview; for tests. Null shows
    /// the preview dialog listing each file with its action.</summary>
    internal Func<WorkspaceEditPreview, Task<bool>>? PreviewWorkspaceEdit { get; set; }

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

    /// <summary>The server's edits for an action it offered without them, asked of <paramref name="path"/>'s running server.</summary>
    private async Task<JsonElement> ResolveQuickFixAsync(string path, JsonElement action, JvmAnswerMark? of, CancellationToken cancel)
    {
        if (of?.WhyNot is { } gone) throw new KotlinAnswerNotCurrentException(gone);
        if (Language(path) is null || RunningServerFor(path) is null)
        {
            throw new InvalidOperationException("its language server is not running");
        }
        JsonElement resolved = await LanguageSession.ResolveCodeActionAsync(path, action, cancel);
        return of?.WhyNot is { } since ? throw new KotlinAnswerNotCurrentException(since) : resolved;
    }

    /// <summary>The workspace root edits for <paramref name="path"/> must stay inside: the open folder's, else the
    /// injected session's, else the folder holding the file.</summary>
    private string WorkspaceRootFor(string path)
    {
        if (Session is { Root: { Length: > 0 } sessionRoot })
        {
            return PathNames.Canonical(sessionRoot);
        }
        if (languageSessionInjected && LanguageSession.Root is { Length: > 0 } injected)
        {
            return PathNames.Canonical(injected);
        }
        if (Folder is { Length: > 0 } folder)
        {
            return folder;
        }
        string full = Path.GetFullPath(path);
        return PathNames.Canonical(Path.GetDirectoryName(full) ?? Path.GetPathRoot(full)!);
    }

    /// <summary>The files as they stand, for planning an edit off the window's thread: an open one as it was when this was made, a closed one as it is on disk when
    /// asked for, once.</summary>
    private sealed class FilesNow(IReadOnlyDictionary<string, (TextSnapshot Text, FileText? Stored)> open, IReadOnlyDictionary<string, int> sent)
    {
        private readonly Dictionary<string, FileText?> closed = new(PathNames.Comparer);

        public TextSnapshot? TextOf(string path) => open.TryGetValue(path, out var one) ? one.Text : StoredOf(path) is { } stored ? TextSnapshot.From(stored.Text) : null;

        /// <summary>A file's stored form: as its open document read it, else as on disk.</summary>
        public FileText? StoredOf(string path)
        {
            if (open.TryGetValue(path, out var one)) return one.Stored;
            if (closed.TryGetValue(path, out FileText? read)) return read;
            try { read = File.Exists(path) ? FileText.Load(path) : null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return closed[path] = read;
        }

        /// <summary>The version of a file's text last sent to its server, where one was.</summary>
        public int? VersionOf(string path) => sent.TryGetValue(path, out int version) ? version : null;
    }

    private FilesNow FilesAsTheyStand()
    {
        UiThread.Check();
        return new(documents.ToDictionary(pair => pair.Key, pair => (pair.Value.Document.Snapshot, (FileText?)pair.Value.File), PathNames.Comparer),
            sentSources.ToDictionary(pair => pair.Key, pair => pair.Value.Version, PathNames.Comparer));
    }

    /// <summary>The version of a file's text last sent to its server, where one was.</summary>
    private int? LiveVersionOf(string candidate) =>
        sentSources.TryGetValue(candidate, out (int Version, TextSnapshot Text) sent) ? sent.Version : null;

    /// <summary>The fixes for <paramref name="problems"/> of <paramref name="path"/>, asked over <paramref name="range"/> of
    /// its text as it reads now; none when the text changes meanwhile, or when no server is running and
    /// <paramref name="startServer"/> is false.</summary>
    public async Task<IReadOnlyList<QuickFix>> QuickFixesAsync(string path, TextDocument document, TextRange range, IReadOnlyList<Marker> problems,
        bool startServer, CancellationToken cancel) =>
        await AskQuickFixesAsync(path, document, range, problems, startServer, cancel) ?? [];

    /// <summary>The same, null where the server was not asked or the text changed meanwhile, so that says nothing of what
    /// it offers.</summary>
    private async Task<IReadOnlyList<QuickFix>?> AskQuickFixesAsync(string path, TextDocument document, TextRange range, IReadOnlyList<Marker> problems,
        bool startServer, CancellationToken cancel)
    {
        TextSnapshot text = document.Snapshot;
        if (AssistFor(path) is not null || Language(path) is null || (startServer ? !SemanticAvailable() : RunningServerFor(path) is null))
        {
            return null;
        }
        JvmLanguageClient client = await LanguageClientAsync(path, cancel);
        JvmAnswerMark mark = await client.MarkAsync(isNewest: true, cancel);
        if (LanguageSession.SentText(path) is not { } sent || sent.Text != text.ToString())
        {
            return null;
        }
        WorkspaceSnapshot? of = ModelAt(path);
        // Of that very client: asked by the path, one that went meanwhile would be started again.
        JsonElement answer = await JvmLanguageSession.CodeActionsAsync(client, path,
            text.GetPosition(range.Start).Line, text.GetPosition(range.Start).Column,
            text.GetPosition(range.End).Line, text.GetPosition(range.End).Column,
            ServerDiagnostics(path, text, problems), null, cancel);
        cancel.ThrowIfCancellationRequested();
        if (!ReferenceEquals(document.Snapshot, text))
        {
            return null;
        }
        // Each fix that changes other files is planned to be offered, which reads them.
        string root = WorkspaceRootFor(path);
        FilesNow files = FilesAsTheyStand();
        IReadOnlyList<QuickFix> fixes = await Task.Run(() => QuickFixes.Parse(answer, path, text, root, files.TextOf, files.StoredOf, files.VersionOf), cancel);
        return ReferenceEquals(document.Snapshot, text) ? [.. fixes.Select(fix => fix with { Of = of, Mark = mark })] : null;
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
        LightBulbListAsked();
        try
        {
            await ListQuickFixesAsync(path);
        }
        finally
        {
            LightBulbListAnswered();
        }
    }

    private async Task ListQuickFixesAsync(string path)
    {
        CloseCompletion();
        CloseHintCard();
        CloseQuickDoc();
        CodeEditor editor = Editor;
        if (QuickFixAsk() is not { } ask)
        {
            return;
        }
        (_, TextDocument document, TextRange range, IReadOnlyList<Marker> problems, int caret) = ask;
        IReadOnlyList<QuickFix> fixes;
        try
        {
            fixes = await QuickFixesAsync(path, document, range, problems, startServer: true, semanticLifetime.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            StatusText = NotYet(error) ?? "No context actions: " + error.Message;
            return;
        }
        if (SourcePath != path || !Shows(editor, document) || Editor.Selections.Primary.Caret != caret)
        {
            return;
        }
        if (ColourQuickFixAt(path, document, caret) is { } pickColour)
        {
            fixes = [.. fixes, pickColour];
        }
        if (fixes.Count == 0)
        {
            StatusText = AssistFor(path) is null && Language(path) is not null && !SemanticAvailable()
                ? "Context actions are available once the folder is trusted and its project read"
                : "No context actions here";
            // A bulb that promised otherwise is asked for anew.
            bulbAnswers.Clear();
            return;
        }
        ShowQuickFixList(fixes, caret);
    }

    /// <summary>What Show Context Actions asks for: the file shown and, over the caret's selection, the problems at the
    /// caret or, where it is on none, those of its line, worst first: the one place that decides them, the light bulb
    /// asking it as the list does.</summary>
    private (string Path, TextDocument Document, TextRange Range, IReadOnlyList<Marker> Problems, int Caret)? QuickFixAsk()
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return null;
        }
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
        return (path, document, range, problems, caret);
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

    /// <summary>Applies a fix: within the open file as one undo step, while its text is still the text the fix was
    /// worked out for; reaching other files through the multi-file preview as one cross-file command; a server command
    /// run for its edits, which come back through the same preview. Its edits are asked of the server first where it
    /// gave none yet. Whether it applied.</summary>
    public async Task<bool> ApplyQuickFixAsync(QuickFix fix)
    {
        CloseQuickDoc();
        if (SourcePath is not { } path || !PathNames.Same(path, fix.Path) || !Editor.IsVisible)
        {
            return false;
        }
        if (fix.InteractiveAction is { } open)
        {
            open();
            return true;
        }
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        if (fix.Mark?.WhyNot is { } gone)
        {
            StatusText = $"{fix.Title} was not applied: {gone}";
            return false;
        }
        bool carriesEdit = fix.WorkspaceEdit is not null || fix.Edits.Count > 0;
        if (carriesEdit && !ReferenceEquals(document.Snapshot, fix.Text))
        {
            StatusText = "The file changed since the fix was offered; ask for it again";
            return false;
        }
        if (document.IsReadOnly && carriesEdit)
        {
            StatusText = $"{Path.GetFileName(path)} is read-only";
            return false;
        }
        if (fix.Unresolved is { } action)
        {
            JsonElement answer;
            try
            {
                answer = await ResolveQuickFixAsync(path, action, fix.Mark, semanticLifetime.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                StatusText = $"{fix.Title} could not be worked out: {error.Message}";
                return false;
            }
            if (SourcePath != path || !Shows(editor, document))
            {
                StatusText = "The file changed since the fix was offered; ask for it again";
                return false;
            }
            if (QuickFixes.Resolved(fix, answer, LiveVersionOf) is not { } resolved)
            {
                StatusText = $"{fix.Title} could not be applied: its edit was not understood or leaves this folder";
                return false;
            }
            fix = resolved;
            carriesEdit = fix.WorkspaceEdit is not null || fix.Edits.Count > 0;
            if (carriesEdit && !ReferenceEquals(document.Snapshot, fix.Text))
            {
                StatusText = "The file changed since the fix was offered; ask for it again";
                return false;
            }
        }
        bool appliedEdit = false;
        if (fix.WorkspaceEdit is { } workspaceEdit)
        {
            (bool applied, string? failure) = await ApplyWorkspaceEditWithPreviewAsync(workspaceEdit, fix.Title, path, semanticLifetime.Token, fix.Of, fix.Mark);
            if (!applied)
            {
                StatusText = failure == "Cancelled by user" ? $"{fix.Title} cancelled" : $"{fix.Title} was not applied: {failure}";
                return false;
            }
            appliedEdit = true;
        }
        else if (fix.Edits.Count > 0)
        {
            if (!ReferenceEquals(document.Snapshot, fix.Text))
            {
                StatusText = "The file changed since the fix was offered; ask for it again";
                return false;
            }
            SelectionSet before = Editor.Selections;
            document.BreakUndoGroup();
            document.Edit(fix.Edits, before, TextEditing.MapThrough(before, fix.Edits));
            document.BreakUndoGroup();
            appliedEdit = true;
        }
        if (fix.ServerCommand is { } command)
        {
            bool ran = await RunQuickFixCommandAsync(fix, path, command);
            if (!ran && !appliedEdit)
            {
                return false;
            }
        }
        if (!appliedEdit && fix.ServerCommand is null)
        {
            StatusText = $"'{fix.Title}' made no changes";
            return false;
        }
        StatusText = fix.Title;
        Editor.Focus();
        return true;
    }

    /// <summary>Runs a fix's server command (<c>workspace/executeCommand</c>): the edits it asks for meanwhile come back
    /// as <c>workspace/applyEdit</c> to <see cref="HandleWorkspaceApplyEditAsync"/> (the reviewed preview and apply), and
    /// an edit it returns outright is applied the same way. Whether it made changes.</summary>
    private async Task<bool> RunQuickFixCommandAsync(QuickFix fix, string path, (string Command, JsonElement? Arguments) command)
    {
        CommandApplyTracker tracker = new();
        using CancellationTokenSource commandCancel = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        JsonElement result;
        try
        {
            result = await LanguageSession.ExecuteCommandAsync(path, command.Command, command.Arguments, async asked =>
            {
                (bool applied, _) = await HandleWorkspaceApplyEditAsync(asked, commandCancel.Token);
                if (applied)
                {
                    Interlocked.Increment(ref tracker.Applied);
                }
                return applied;
            }, commandCancel.Token, fix.Mark);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            commandCancel.Cancel();
            StatusText = $"{fix.Title} failed: {error.Message}";
            return false;
        }
        finally
        {
            commandCancel.Cancel();
        }
        if (LooksLikeWorkspaceEdit(result))
        {
            (bool applied, string? failure) = await ApplyWorkspaceEditWithPreviewAsync(result, fix.Title, path, semanticLifetime.Token, null, fix.Mark);
            if (!applied)
            {
                StatusText = failure == "Cancelled by user" ? $"{fix.Title} cancelled" : $"{fix.Title} was not applied: {failure}";
                return false;
            }
            return true;
        }
        if (tracker.Applied > 0)
        {
            StatusText = fix.Title;
            return true;
        }
        StatusText = $"'{fix.Title}' made no changes";
        return false;
    }

    /// <summary>Handles a <c>workspace/applyEdit</c> request a server sends (from a command it runs, or unasked): on the
    /// UI thread, through the same planning, preview and apply as a quick fix's own edit. Guarded against the workspace
    /// having changed since the request arrived.</summary>
    private async Task<(bool Applied, string? FailureReason)> HandleWorkspaceApplyEditAsync(JsonElement asked, CancellationToken cancel)
    {
        JsonElement edit = asked.ValueKind == JsonValueKind.Object && asked.TryGetProperty("edit", out JsonElement inner) ? inner : asked;
        string label = asked.ValueKind == JsonValueKind.Object && asked.TryGetProperty("label", out JsonElement said)
            && said.ValueKind == JsonValueKind.String && said.GetString() is { Length: > 0 } named ? named : "Workspace edit";
        long generation = WorkspaceGeneration;
        ProjectSession? session = Session;
        CancellationToken token = semanticLifetime.Token;
        string contextPath = SourcePath ?? Folder ?? string.Empty;
        Task<(bool Applied, string? FailureReason)> applying = Dispatcher.UIThread.InvokeAsync(
            () => ApplyWorkspaceEditFromServerAsync(edit, label, contextPath, session, generation, token, cancel));
        return await applying.ConfigureAwait(false);
    }

    private async Task<(bool Applied, string? FailureReason)> ApplyWorkspaceEditFromServerAsync(JsonElement edit, string label, string contextPath,
        ProjectSession? session, long generation, CancellationToken token, CancellationToken cancel)
    {
        if (contextPath.Length == 0 || !StillInFolder(session, generation) || token.IsCancellationRequested || cancel.IsCancellationRequested)
        {
            return (false, "The workspace changed");
        }
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancel);
        (bool applied, string? failure) = await ApplyWorkspaceEditWithPreviewAsync(edit, label, contextPath, linked.Token);
        if (applied)
        {
            StatusText = label == "Workspace edit" ? "Applied workspace edit" : label;
        }
        else if (failure != "Cancelled by user")
        {
            StatusText = $"Workspace edit was not applied: {failure}";
        }
        return (applied, failure);
    }

    /// <summary>Plans <paramref name="edit"/> against the texts as they stand, applies it directly where it only edits
    /// the open file (one undo step), else previews it (each file with its action) and applies it as one cross-file
    /// command Undo takes back whole. Refused, with why, where it leaves the workspace root, no longer fits, or the
    /// person cancels.</summary>
    private async Task<(bool Applied, string? FailureReason)> ApplyWorkspaceEditWithPreviewAsync(JsonElement edit, string title, string contextPath, CancellationToken cancel,
        WorkspaceSnapshot? of = null, JvmAnswerMark? mark = null)
    {
        UiThread.Check();
        string root = WorkspaceRootFor(contextPath);
        long generation = WorkspaceGeneration;
        ProjectSession? session = Session;
        // The edit is of the model it was worked out in, that of its file's build, and of each file as it stands now: what is another as it is applied refuses it.
        of ??= ModelAt(contextPath);
        FilesNow files = FilesAsTheyStand();
        (WorkspaceEditPlan? plan, string? failure) = await Task.Run<(WorkspaceEditPlan?, string?)>(() =>
        {
            EditPlanning?.Invoke();
            return WorkspaceEditPlanner.TryPlan(edit, root, files.TextOf, files.StoredOf, files.VersionOf, out WorkspaceEditPlan? made, out string? why) ? (made, null) : (null, why);
        }, cancel);
        if (plan is null)
        {
            return (false, failure ?? "The edit was not understood.");
        }
        if (!StillInFolder(session, generation) || cancel.IsCancellationRequested)
        {
            return (false, "The workspace changed");
        }
        if (mark?.WhyNot is { } gone)
        {
            return (false, gone);
        }
        // Verify every modified open buffer matches the text last sent to the language server, so secondary
        // buffers edited after the server computed its ranges are never silently patched at stale offsets.
        foreach (PlannedModified modified in plan.Modified)
        {
            if (documents.ContainsKey(modified.Path))
            {
                if (sentSources.TryGetValue(modified.Path, out (int Version, TextSnapshot Text) sentLocal)
                    && sentLocal.Text.ToString() != modified.BaseText)
                {
                    return (false, $"'{Path.GetFileName(modified.Path)}' changed since the language server last saw it.");
                }
                if (LanguageSession.SentText(modified.Path) is { } sent
                    && sent.Text != modified.BaseText)
                {
                    return (false, $"'{Path.GetFileName(modified.Path)}' changed since the language server last saw it.");
                }
            }
        }
        if (plan.IsOnlyModificationOf(contextPath) && SourcePath is { } shown && PathNames.Same(shown, contextPath)
            && FindOpenDocument(contextPath) is { } only)
        {
            PlannedModified modified = plan.Modified[0];
            if (only.IsReadOnly || only.Snapshot.ToString() != modified.BaseText)
            {
                return (false, "The file changed since the edit was worked out.");
            }
            if (documents.TryGetValue(contextPath, out OpenDocument? open))
            {
                ApplyEditsAsOneUndo(open, modified.Edits);
            }
            else
            {
                SelectionSet before = Editor.Selections;
                only.BreakUndoGroup();
                only.Edit(modified.Edits, before, TextEditing.MapThrough(before, modified.Edits));
                only.BreakUndoGroup();
            }
            return (true, null);
        }
        // An edit of several files is of what the whole project says: it waits for a whole model, as a rename does, and is asked again once it was looked at.
        bool several = plan.Modified.Count + plan.Created.Count + plan.Renamed.Count + plan.Deleted.Count > 1;
        if (several && WhyNotWholeAt(contextPath) is { } older)
        {
            return (false, older);
        }
        const string ReadAgain = "The project was read again meanwhile: ask for it again";
        if (!ReferenceEquals(ModelAt(contextPath), of))
        {
            return (false, ReadAgain);
        }
        WorkspaceEditPreview preview = plan.Preview(title, root);
        if (!await ShowWorkspaceEditPreviewAsync(preview, cancel))
        {
            return (false, cancel.IsCancellationRequested ? "The workspace changed" : "Cancelled by user");
        }
        if (!StillInFolder(session, generation) || cancel.IsCancellationRequested)
        {
            return (false, "The workspace changed");
        }
        if (mark?.WhyNot is { } since)
        {
            return (false, since);
        }
        if (several && WhyNotWholeAt(contextPath) is { } meanwhile)
        {
            return (false, meanwhile);
        }
        if (!ReferenceEquals(ModelAt(contextPath), of))
        {
            return (false, ReadAgain);
        }
        if (RevalidatePlan(plan, root) is { } stale)
        {
            return (false, stale);
        }
        try
        {
            ApplyWorkspaceEditPlan(plan, title, root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            return (false, error.Message);
        }
        return (true, null);
    }

    /// <summary>Called as a workspace edit is planned: a seam for tests.</summary>
    internal Action? EditPlanning { get; set; }

    /// <summary>Shows the multi-file preview: each file with its action and edit count, Apply and Cancel. The test hook
    /// (<see cref="PreviewWorkspaceEdit"/>) answers in its place where one is set.</summary>
    private async Task<bool> ShowWorkspaceEditPreviewAsync(WorkspaceEditPreview preview, CancellationToken cancel = default)
    {
        if (PreviewWorkspaceEdit is { } hook)
        {
            try { return await hook(preview).WaitAsync(cancel); }
            catch (OperationCanceledException) { return false; }
        }
        if (cancel.IsCancellationRequested)
        {
            return false;
        }
        TaskCompletionSource<bool> answer = new();
        Button apply = new() { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        Button cancelButton = new() { Content = "Cancel", IsCancel = true };
        apply.Click += (_, _) => { answer.TrySetResult(true); CloseAsking(); };
        cancelButton.Click += (_, _) => { answer.TrySetResult(false); CloseAsking(); };
        StackPanel rows = new() { Spacing = 4 };
        foreach (WorkspaceEditPreviewFile file in preview.Files)
        {
            rows.Children.Add(new TextBlock { Text = file.Display, TextWrapping = TextWrapping.Wrap });
        }
        Border frame = new()
        {
            Classes = { StyleClasses.Popup },
            Padding = new Thickness(12, 10),
            Width = 440,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Classes = { ShellClasses.PopupTitle }, Text = preview.Title },
                    rows,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancelButton, apply } },
                },
            },
        };
        frame.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                answer.TrySetResult(e.Key == Key.Enter);
                CloseAsking();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        WorkspaceEditPreviewShown = preview;
        asking.Closed += Closed;
        Ask(frame);
        apply.Focus();
        CancellationTokenRegistration cancelled = cancel.CanBeCanceled
            ? cancel.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (answer.TrySetResult(false))
                {
                    CloseAsking();
                }
            }))
            : default;
        try
        {
            return await answer.Task;
        }
        finally
        {
            cancelled.Dispose();
            asking.Closed -= Closed;
            WorkspaceEditPreviewShown = null;
        }

        void Closed(object? sender, EventArgs e) => answer.TrySetResult(false);
    }

    /// <summary>Revalidates a previewed plan against the texts and files as they stand after the preview:
    /// every open snapshot still the planned base, every closed file's contents and stamp still as read when
    /// planned, every creation destination still absent, every deletion and rename end still standing, and
    /// every touched path still inside the workspace root (no link swapped in meanwhile). Why not, or null.</summary>
    private string? RevalidatePlan(WorkspaceEditPlan plan, string root)
    {
        string? Containment(string path) =>
            WorkspaceContainment.TryCanonicalInside(path, root, out string canonical) && PathNames.Same(canonical, path)
                ? null
                : $"'{Path.GetFileName(path)}' now leaves the workspace or goes through a link that does";
        // An open file is planned by its text here. What the disk has instead, written since it was read, would be lost with neither text showing it.
        foreach (string path in plan.Modified.Select(one => one.Path).Concat(plan.Deleted.Select(one => one.Path)).Concat(plan.Renamed.Select(one => one.From)))
        {
            if (documents.TryGetValue(path, out OpenDocument? known) && known.HoldsText && File.Exists(path) && !IsOnDiskAsRead(known))
                return $"'{Path.GetFileName(path)}' is not on disk as it was read into the editor: something else changed it. Load it again first.";
        }
        foreach (PlannedModified modified in plan.Modified)
        {
            if (Containment(modified.Path) is { } outside) return outside;
            if (documents.TryGetValue(modified.Path, out OpenDocument? open))
            {
                if (open.Text.Snapshot.ToString() != modified.BaseText)
                    return $"'{Path.GetFileName(modified.Path)}' changed since the edit was previewed.";
                if (modified.DiskStamp is { } openStamp && WorkspaceContainment.StampOf(modified.Path) != openStamp)
                    return $"'{Path.GetFileName(modified.Path)}' changed on disk since the edit was previewed.";
            }
            else
            {
                FileText? now;
                try { now = File.Exists(modified.Path) ? FileText.Load(modified.Path) : null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { now = null; }
                if (now is null)
                    return $"'{Path.GetFileName(modified.Path)}' is gone or unreadable since the edit was previewed.";
                if (now.Text != modified.BaseText)
                    return $"'{Path.GetFileName(modified.Path)}' changed since the edit was previewed.";
                if (modified.DiskStamp is { } stamp && WorkspaceContainment.StampOf(modified.Path) != stamp)
                    return $"'{Path.GetFileName(modified.Path)}' changed since the edit was previewed.";
            }
        }
        foreach (PlannedCreated created in plan.Created)
        {
            if (Containment(created.Path) is { } outside) return outside;
            if (File.Exists(created.Path) && !plan.Deleted.Any(d => PathNames.Same(d.Path, created.Path)))
                return $"'{Path.GetFileName(created.Path)}' is there now; it was not when the edit was previewed.";
        }
        foreach (PlannedDeleted deleted in plan.Deleted)
        {
            if (Containment(deleted.Path) is { } outside) return outside;
            if (documents.TryGetValue(deleted.Path, out OpenDocument? open))
            {
                if (open.Text.Snapshot.ToString() != deleted.Before.Text)
                    return $"'{Path.GetFileName(deleted.Path)}' changed since the edit was previewed.";
                if (deleted.DiskStamp is { } openDelStamp && WorkspaceContainment.StampOf(deleted.Path) != openDelStamp)
                    return $"'{Path.GetFileName(deleted.Path)}' changed on disk since the edit was previewed.";
            }
            else
            {
                if (!File.Exists(deleted.Path))
                    return $"'{Path.GetFileName(deleted.Path)}' is gone since the edit was previewed.";
                FileText? now;
                try { now = FileText.Load(deleted.Path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { now = null; }
                if (now is null || now.Text != deleted.Before.Text)
                    return $"'{Path.GetFileName(deleted.Path)}' changed since the edit was previewed.";
                if (deleted.DiskStamp is { } stamp && WorkspaceContainment.StampOf(deleted.Path) != stamp)
                    return $"'{Path.GetFileName(deleted.Path)}' changed since the edit was previewed.";
            }
        }
        foreach (PlannedRenamed renamed in plan.Renamed)
        {
            if (Containment(renamed.From) is { } outsideFrom) return outsideFrom;
            if (Containment(renamed.To) is { } outsideTo) return outsideTo;
            if (!File.Exists(renamed.From) && !Directory.Exists(renamed.From) && !documents.ContainsKey(renamed.From))
                return $"'{Path.GetFileName(renamed.From)}' is gone since the edit was previewed.";
            if ((File.Exists(renamed.To) || Directory.Exists(renamed.To))
                && !plan.Deleted.Any(d => PathNames.Same(d.Path, renamed.To)))
                return $"'{Path.GetFileName(renamed.To)}' is there now; it was not when the edit was previewed.";
        }
        foreach (PlannedRenamed renamed in plan.OverwriteRenames)
        {
            if (Containment(renamed.From) is { } outsideFrom) return outsideFrom;
            if (Containment(renamed.To) is { } outsideTo) return outsideTo;
            if (!File.Exists(renamed.From) && !documents.ContainsKey(renamed.From))
                return $"'{Path.GetFileName(renamed.From)}' is gone since the edit was previewed.";
            if (!File.Exists(renamed.To) && !documents.ContainsKey(renamed.To))
                return $"'{Path.GetFileName(renamed.To)}' is gone since the edit was previewed.";
        }
        return null;
    }

    private static bool IsOnDiskAsRead(OpenDocument document)
    {
        try { return FileText.Load(document.Path, document.Encoding)?.Text == document.File.Text; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Refuses one write whose path no longer stays inside <paramref name="root"/> (a link swapped in
    /// since planning): rechecked immediately before every write Undo, Redo and this apply make.</summary>
    private void EnsureInsideWorkspace(string path, string root, string title)
    {
        if (!WorkspaceContainment.TryCanonicalInside(path, root, out string canonical) || !PathNames.Same(canonical, path))
        {
            throw new InvalidOperationException($"'{title}' was not applied: {Path.GetFileName(path)} leaves the workspace or goes through a link that does");
        }
    }

    /// <summary>Why <paramref name="path"/> may not be written by Undo or Redo now: outside the workspace (or
    /// through a link that leaves it, or a dangling one); null where it may, or where no workspace root is known.</summary>
    private string? ContainmentRefusal(string path)
    {
        string? root = Session is { Root: { Length: > 0 } sessionRoot } ? PathNames.Canonical(sessionRoot)
            : languageSessionInjected && LanguageSession.Root is { Length: > 0 } injected ? PathNames.Canonical(injected)
            : Folder is { Length: > 0 } folder ? folder
            : null;
        if (root is null)
        {
            return null;
        }
        return WorkspaceContainment.TryCanonicalInside(path, root, out string canonical) && PathNames.Same(canonical, path)
            ? null
            : $"{Path.GetFileName(path)} leaves the workspace or goes through a link that does";
    }

    /// <summary>Applies a planned workspace edit as one cross-file command: renames first (open files follow), then
    /// deletions, creations (written new-only, opened behind and filled, saved) and text changes (open files as one
    /// undo step, saved; closed files written on disk in their own storage). Every touched file is recorded, so Undo
    /// takes the whole edit back. A step failing late rolls every step already made back in reverse and records
    /// nothing, so no half-applied edit is left for Undo.</summary>
    private void ApplyWorkspaceEditPlan(WorkspaceEditPlan plan, string title, string root)
    {
        UiThread.Check();
        List<string> touched = [];
        List<Action> rollback = [];
        Shell.Editors.CommandHistory.Recording recording = Commands.Record(title);
        try
        {
            foreach (PlannedRenamed renamed in plan.Renamed)
            {
                EnsureInsideWorkspace(renamed.From, root, title);
                EnsureInsideWorkspace(renamed.To, root, title);
                touched.Add(renamed.From);
                touched.Add(renamed.To);
                if (MoveOnDisk(renamed.From, renamed.To) is { } why)
                {
                    throw new InvalidOperationException($"'{title}' was not applied: {renamed.To} ({why})");
                }
                string from = renamed.From, to = renamed.To;
                rollback.Add(() => MoveOnDisk(to, from));
            }
            foreach (PlannedDeleted deleted in plan.Deleted)
            {
                EnsureInsideWorkspace(deleted.Path, root, title);
                touched.Add(deleted.Path);
                string path = deleted.Path;
                FileText before = deleted.Before;
                bool wasOpen = documents.ContainsKey(path);
                rollback.Add(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    FileText.SaveOver(path, before, before.Text);
                    if (wasOpen && !documents.ContainsKey(path))
                    {
                        try { OpenDocumentBehind(path); } catch (Exception) { /* restored closed */ }
                    }
                });
                recording.DeletedClosed(deleted.Path, deleted.Before);
                if (wasOpen)
                {
                    Forget(deleted.Path);
                }
                try { File.Delete(deleted.Path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException($"'{title}' was not applied: {Path.GetFileName(deleted.Path)} ({error.Message})");
                }
            }
            foreach (PlannedCreated created in plan.Created)
            {
                EnsureInsideWorkspace(created.Path, root, title);
                touched.Add(created.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(created.Path)!);
                if (FileText.SaveNewOnly(created.Path, "") is not { } made)
                {
                    throw new InvalidOperationException($"'{title}' was not applied: {Path.GetFileName(created.Path)} is there again");
                }
                string createdPath = created.Path;
                rollback.Add(() =>
                {
                    if (documents.ContainsKey(createdPath))
                    {
                        Forget(createdPath);
                    }
                    if (File.Exists(createdPath)) File.Delete(createdPath);
                });
                OpenDocument doc;
                try
                {
                    doc = OpenDocumentBehind(created.Path);
                }
                catch (Exception)
                {
                    // Not a file Wayfarer opens (a binary one): leave it written whole, recorded closed.
                    FileText.SaveOver(created.Path, made.Written, created.AfterText, stands: made.Written);
                    recording.CreatedClosed(created.Path, created.AfterText);
                    continue;
                }
                recording.Watch(doc, saved: false, created: true);
                if (created.Edits.Length > 0)
                {
                    ApplyEditsAsOneUndo(doc, created.Edits);
                }
                recording.AfterApplying(doc);
                SaveAfterWorkspaceEdit(doc, title);
            }
            foreach (PlannedModified modified in plan.Modified)
            {
                EnsureInsideWorkspace(modified.Path, root, title);
                touched.Add(modified.Path);
                if (documents.TryGetValue(modified.Path, out OpenDocument? open))
                {
                    if (open.Text.Snapshot.ToString() != modified.BaseText)
                    {
                        throw new InvalidOperationException($"'{title}' was not applied: {open.Name} changed since the edit was worked out");
                    }
                    string baseText = modified.BaseText;
                    OpenDocument openDoc = open;
                    bool wasModified = open.IsModified;
                    FileText? diskBefore = File.Exists(modified.Path) ? FileText.Load(modified.Path) : null;
                    string modPath = modified.Path;
                    rollback.Add(() =>
                    {
                        if (documents.TryGetValue(modPath, out OpenDocument? still) && ReferenceEquals(still, openDoc))
                        {
                            if (still.Text.Snapshot.ToString() != baseText)
                            {
                                still.Text.Undo();
                                if (still.Text.Snapshot.ToString() != baseText)
                                {
                                    ApplyEditsAsOneUndo(still, [new TextEdit(0, still.Text.Snapshot.Length, baseText)]);
                                }
                            }
                            if (diskBefore is not null)
                            {
                                FileText.SaveOver(modPath, diskBefore, diskBefore.Text);
                                still.KeepLanded();
                                still.OnSaved(diskBefore);
                            }
                            if (!wasModified)
                            {
                                still.Text.MarkSaved();
                            }
                        }
                    });
                    recording.Watch(open, saved: true);
                    ApplyEditsAsOneUndo(open, modified.Edits);
                    recording.AfterApplying(open);
                    SaveAfterWorkspaceEdit(open, title);
                }
                else
                {
                    FileText before = modified.ClosedBefore ?? FileText.Load(modified.Path)
                        ?? throw new InvalidOperationException($"'{title}' was not applied: {Path.GetFileName(modified.Path)} cannot be read");
                    string path = modified.Path;
                    rollback.Add(() => FileText.SaveOver(path, before, before.Text));
                    recording.WroteClosed(modified.Path, before, modified.AfterText);
                    FileText.SaveOver(modified.Path, before, modified.AfterText, stands: before);
                }
            }
        }
        catch (Exception)
        {
            recording.Abort();
            for (int i = rollback.Count - 1; i >= 0; i--)
            {
                try { rollback[i](); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    IdeErrors.Write($"'{title}' could not be fully taken back: {error.Message}");
                }
            }
            recording.Dispose();
            if (rollback.Count > 0)
            {
                CameOrWent([.. touched.Distinct(PathNames.Comparer)]);
            }
            throw;
        }
        recording.Dispose();
        if (touched.Count > 0)
        {
            CameOrWent([.. touched.Distinct(PathNames.Comparer)]);
        }
    }

    /// <summary>Saves one open file a workspace edit changed, in its own storage, telling its language server: the
    /// planner has already refused anything outside the workspace root or read-only, so this is the window's own save,
    /// not an agent's.</summary>
    private void SaveAfterWorkspaceEdit(OpenDocument doc, string title)
    {
        if (SaveOpenDirect(doc) is { } why)
        {
            throw new InvalidOperationException($"Applied '{title}' to {doc.Name}, but could not save it: {why}");
        }
    }
}
