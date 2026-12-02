using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Live language-server diagnostics: maps <c>textDocument/publishDiagnostics</c> onto the open editor's squiggles
/// and error stripe, the Problems tool window, and the status bar's inspection widget. While typing in the shown file, a
/// diagnostic the server has not given before waits until typing pauses (Settings' error highlighting delay), and one it
/// no longer gives clears at once. One on the line typed on waits longer still, until the caret leaves the line or the
/// edited line's delay runs out: a statement half written is not yet a mistake. Each answer is placed in the text it was found in, carried to where that text has moved
/// since; an answer for a text older than the one the server was last sent is dropped, the newer one's on its way. While
/// an open file has errors, the warnings of its last answer without any stay (see <see cref="WithGoodWarnings"/>).</summary>
public sealed partial class EditorWindow
{
    private readonly Dictionary<string, IReadOnlyList<JvmDiagnostic>> workspaceDiagnostics = new(PathNames.Comparer);

    /// <summary>Each open source's text as last sent to its server, with its changes since.</summary>
    private readonly Dictionary<string, ChangeTracker> sentTexts = new(PathNames.Comparer);

    /// <summary>Each open source's warnings from its last answer without errors, placed in the text as last sent: carried to
    /// each text sent after it, less those whose text was changed on the way.</summary>
    private readonly Dictionary<string, GoodWarnings> goodWarnings = new(PathNames.Comparer);

    /// <summary>Warnings whose lines and columns are in the text of <paramref name="Version"/>.</summary>
    private sealed record GoodWarnings(int Version, IReadOnlyList<JvmDiagnostic> Items);

    /// <summary>Waits for typing in the shown file to pause before what the server newly found there shows.</summary>
    private Debounce? diagnosticsPause;

    private TimeSpan diagnosticsDelay = TimeSpan.FromMilliseconds(AppSettings.DefaultDiagnosticsDelay);

    /// <summary>Waits, after typing on <see cref="editedLines"/>, before what the server newly found there shows, unless the
    /// caret leaves them first.</summary>
    private Debounce? editedLinePause;

    private TimeSpan editedLineDelay = TimeSpan.FromMilliseconds(AppSettings.DefaultEditedLineDiagnosticsDelay);

    /// <summary>The lines (from zero) of the shown file the last change ended on: where the caret types.</summary>
    private HashSet<int> editedLines = [];

    /// <summary>The shown file whose typing puts new diagnostics off, and its path as diagnostics name it.</summary>
    private TextDocument? typedText;
    private string? typedPath;

    /// <summary>The shown file's latest diagnostics, while some of them wait for typing to pause.</summary>
    private (string Path, int? Version, IReadOnlyList<JvmDiagnostic> List)? heldDiagnostics;

    private void FollowDiagnostics(JvmLanguageClient client) =>
        client.DiagnosticsChanged += (path, version, list) => UiThread.Post(() => ApplyDiagnostics(path, list, version));

    /// <summary>Whether some of the shown file's diagnostics wait for typing to pause.</summary>
    public bool HoldsDiagnostics => heldDiagnostics is not null;

    /// <summary>The pause before new diagnostics show held open until let go, for a test of what shows while typing.</summary>
    public IDisposable HoldDiagnosticsPause()
    {
        diagnosticsPause ??= new Debounce(diagnosticsDelay, ShowHeldDiagnosticsAsync);
        return diagnosticsPause.HoldOpen();
    }

    /// <summary>Settings' error highlighting delay taken: what waits under the former delay shows now.</summary>
    private void FollowDiagnosticsDelay(int milliseconds)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        if (delay == diagnosticsDelay && diagnosticsPause is not null)
        {
            return;
        }
        diagnosticsDelay = delay;
        diagnosticsPause?.Stop();
        diagnosticsPause = new Debounce(delay, ShowHeldDiagnosticsAsync);
        ShowHeldDiagnostics();
    }

    /// <summary>The wait on the edited line held open until let go, for a test of what shows while it lasts.</summary>
    public IDisposable HoldEditedLinePause()
    {
        editedLinePause ??= new Debounce(editedLineDelay, LeaveEditedLineAsync);
        return editedLinePause.HoldOpen();
    }

    /// <summary>Settings' edited line delay taken: what waits on the edited line under the former delay shows now.</summary>
    private void FollowEditedLineDelay(int milliseconds)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        if (delay == editedLineDelay && editedLinePause is not null)
        {
            return;
        }
        editedLineDelay = delay;
        editedLinePause?.Stop();
        editedLinePause = new Debounce(delay, LeaveEditedLineAsync);
        LeaveEditedLine();
    }

    /// <summary>The caret moved off the lines typed on: what waited there shows, as typing elsewhere has paused.</summary>
    private void AddEditedLineHold() => Editor.SelectionChanged += (_, _) =>
    {
        if (editedLinePause is { IsWaiting: true } && editedLines.Count > 0 && CaretLine() is { } caret && !editedLines.Contains(caret))
        {
            LeaveEditedLine();
        }
    };

    private Task LeaveEditedLineAsync()
    {
        LeaveEditedLine();
        return Task.CompletedTask;
    }

    private void LeaveEditedLine()
    {
        editedLinePause?.Stop();
        editedLines = [];
        ShowHeldDiagnostics();
    }

    /// <summary>The lines (from zero) a change ends its edits on, in the text it made: the line a key typed on, the new line
    /// Enter opens, the last line of what is pasted.</summary>
    private static HashSet<int> EndLines(DocumentChangedEventArgs e)
    {
        HashSet<int> lines = [];
        foreach (TextEdit edit in e.Edits)
        {
            int end = TextEditing.MapOffset(edit.End, e.Edits, afterInsertions: true);
            lines.Add(e.After.GetPosition(Math.Clamp(end, 0, e.After.Length)).Line);
        }
        return lines;
    }

    /// <summary>Another file shown, or none: the last one's typing no longer puts anything off, so what waited shows.</summary>
    private void DiagnosticsFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is not null ? Editor.Document : null;
        if (ReferenceEquals(text, typedText))
        {
            return;
        }
        if (typedText is not null)
        {
            typedText.Changed -= OnTypedTextChanged;
        }
        typedText = text;
        typedPath = text is null ? null : PathNames.Canonical(SourcePath!);
        diagnosticsPause?.Stop();
        editedLinePause?.Stop();
        editedLines = [];
        ShowHeldDiagnostics();
        if (text is not null)
        {
            text.Changed += OnTypedTextChanged;
        }
    }

    private void OnTypedTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (typedPath is not { } path || Language(path) is null)
        {
            return;
        }
        if (diagnosticsDelay > TimeSpan.Zero)
        {
            diagnosticsPause?.Restart();
        }
        if (editedLineDelay > TimeSpan.Zero && editedLinePause is not null)
        {
            if (Editor.IsEditingAtCarets && ReferenceEquals(Editor.Document, typedText))
            {
                editedLines = EndLines(e);
                editedLinePause.Restart();
            }
            else if (editedLines.Count > 0)
            {
                // Changed from outside (a reload, an undo, a refactoring): the lines typed on move with their text.
                editedLines = [.. editedLines.Select(line => TextEditing.MapLine(e.Before, e.Edits, e.After, line))];
            }
        }
    }

    /// <summary>Whether typing in <paramref name="path"/> has not paused yet.</summary>
    private bool TypingIn(string path) => diagnosticsPause is { IsWaiting: true } && typedPath is { } typed && PathNames.Same(typed, path);

    /// <summary>Whether lines of <paramref name="path"/> were typed on with the caret still there and their wait not over;
    /// a change made away from the caret (a format, a rename) holds no line.</summary>
    private bool EditingLinesIn(string path) =>
        editedLinePause is { IsWaiting: true } && editedLines.Count > 0 && typedPath is { } typed && PathNames.Same(typed, path)
        && CaretLine() is { } caret && editedLines.Contains(caret);

    /// <summary>The line (from zero) of the shown file the caret is on; null when the editor shows another text.</summary>
    private int? CaretLine()
    {
        if (typedText is null || !ReferenceEquals(Editor.Document, typedText))
        {
            return null;
        }
        TextSnapshot now = typedText.Snapshot;
        return now.GetPosition(Math.Min(Editor.Selections.Primary.Caret, now.Length)).Line;
    }

    /// <summary>Whether <paramref name="item"/>, found in the text of <paramref name="version"/>, stands on an edited line
    /// of the shown file now.</summary>
    private bool OnEditedLine(string path, JvmDiagnostic item, int? version)
    {
        if (typedText is null)
        {
            return false;
        }
        TextSnapshot now = typedText.Snapshot;
        int startLine = item.StartLine;
        int endLine = item.EndLine;
        if (sentTexts.GetValueOrDefault(path) is { } sent && ReferenceEquals(sent.Document, typedText)
            && (version is null || version == sent.Version))
        {
            TextRange range = RangeOf(sent.Snapshot, item);
            startLine = now.GetPosition(Math.Clamp(sent.MapOffset(range.Start), 0, now.Length)).Line;
            endLine = now.GetPosition(Math.Clamp(sent.MapOffset(range.End), 0, now.Length)).Line;
        }
        return editedLines.Any(line => line >= startLine && line <= endLine);
    }

    private Task ShowHeldDiagnosticsAsync()
    {
        ShowHeldDiagnostics();
        return Task.CompletedTask;
    }

    private void ShowHeldDiagnostics()
    {
        if (heldDiagnostics is { } held)
        {
            heldDiagnostics = null;
            ApplyDiagnostics(held.Path, held.List, held.Version);
        }
    }

    /// <summary>Follows the text of <paramref name="path"/> as it is about to be sent to its server, in place of the last.</summary>
    public void TrackSentText(string path, TextDocument document)
    {
        sentTexts.Remove(path, out ChangeTracker? last);
        ChangeTracker next = new(document);
        sentTexts[path] = next;
        if (goodWarnings.Remove(path, out GoodWarnings? good) && last is not null && ReferenceEquals(last.Document, document)
            && good.Version == last.Version)
        {
            goodWarnings[path] = new GoodWarnings(next.Version, Carried(good.Items, last, next.Snapshot));
        }
        last?.Dispose();
    }

    /// <summary>Warnings placed in the text <paramref name="since"/> began at, placed in <paramref name="now"/>, the text it
    /// has changed into; those whose text was changed, or typed against, are left out.</summary>
    private static List<JvmDiagnostic> Carried(IReadOnlyList<JvmDiagnostic> items, ChangeTracker since, TextSnapshot now)
    {
        List<JvmDiagnostic> carried = new(items.Count);
        foreach (JvmDiagnostic item in items)
        {
            if (since.MapUntouched(RangeOf(since.Snapshot, item)) is { } range)
            {
                TextPosition start = now.GetPosition(Math.Min(range.Start, now.Length));
                TextPosition end = now.GetPosition(Math.Min(range.End, now.Length));
                carried.Add(item with { StartLine = start.Line, StartColumn = start.Column, EndLine = end.Line, EndColumn = end.Column });
            }
        }
        return carried;
    }

    private void ForgetSentText(string path)
    {
        goodWarnings.Remove(path);
        if (sentTexts.Remove(path, out ChangeTracker? tracker))
        {
            tracker.Dispose();
        }
    }

    private void ForgetSentTexts(Func<string, bool> which)
    {
        foreach (string path in sentTexts.Keys.Where(which).ToArray())
        {
            ForgetSentText(path);
        }
    }

    /// <summary>Updates diagnostics for a single workspace file and refreshes editor markers, Problems, and the status bar.
    /// <paramref name="version"/> is the version of the file's text they were found in, where the server says.</summary>
    public void ApplyDiagnostics(string path, IReadOnlyList<JvmDiagnostic> list, int? version = null)
    {
        string canonical = PathNames.Canonical(path);
        if (version is { } found && sentTexts.TryGetValue(canonical, out ChangeTracker? sent) && found < sent.Version)
        {
            return;
        }
        list = WithGoodWarnings(canonical, list, version);
        bool typing = TypingIn(canonical);        if (typing || EditingLinesIn(canonical))
        {
            // New ones wait: all of them while typing goes on, then those on the lines typed on until the caret leaves them.
            IReadOnlyList<JvmDiagnostic> known = StillFound(workspaceDiagnostics.GetValueOrDefault(canonical) ?? [], list);
            HashSet<JvmDiagnostic> waiting = new(Unsaid(known, list).Where(d => typing || OnEditedLine(canonical, d, version)),
                ReferenceEqualityComparer.Instance);
            heldDiagnostics = waiting.Count > 0 ? (canonical, version, list) : null;
            list = waiting.Count > 0 ? [.. list.Where(d => !waiting.Contains(d))] : list;
        }
        else if (heldDiagnostics is { } held && PathNames.Same(held.Path, canonical))
        {
            heldDiagnostics = null;
        }
        if (list.Count == 0)
        {
            workspaceDiagnostics.Remove(canonical);
        }
        else
        {
            workspaceDiagnostics[canonical] = list;
        }
        if (documents.TryGetValue(canonical, out OpenDocument? open))
        {
            ApplyDiagnosticsToDocument(open, list, version);
        }
        RefreshProblemsViews();
    }

    /// <summary>The server's answer for the text of an open source as last sent, with the warnings it no longer gives from
    /// the last answer that found no errors, while this one finds some. An error in a method stops the Java compiler looking
    /// further into it, so the warnings it found there go unsaid rather than fixed; they come and go as a line is typed.
    /// A warning whose text was changed since is not kept, and the next answer without errors says what stands.</summary>
    private IReadOnlyList<JvmDiagnostic> WithGoodWarnings(string path, IReadOnlyList<JvmDiagnostic> list, int? version)
    {
        if (!sentTexts.TryGetValue(path, out ChangeTracker? sent) || version is { } found && found != sent.Version)
        {
            goodWarnings.Remove(path);
            return list;
        }
        if (!list.Any(d => d.Severity == JvmDiagnosticSeverity.Error))
        {
            goodWarnings[path] = new GoodWarnings(sent.Version, list);
            return list;
        }
        if (goodWarnings.GetValueOrDefault(path) is not { } good || good.Version != sent.Version)
        {
            return list;
        }
        List<JvmDiagnostic> unsaid = Unsaid(list, good.Items);
        return unsaid.Count == 0 ? list : [.. list, .. unsaid];
    }

    /// <summary>Those of <paramref name="next"/> that <paramref name="shown"/> already says, by what they say rather than
    /// where, since typing moves them: each shown one stands for one of the next.</summary>
    private static IReadOnlyList<JvmDiagnostic> StillFound(IReadOnlyList<JvmDiagnostic> shown, IReadOnlyList<JvmDiagnostic> next) =>
        Matched(shown, next, said: true);

    /// <summary>Those of <paramref name="others"/> that <paramref name="said"/> does not say, matched as in
    /// <see cref="StillFound"/>.</summary>
    private static List<JvmDiagnostic> Unsaid(IReadOnlyList<JvmDiagnostic> said, IReadOnlyList<JvmDiagnostic> others) =>
        Matched(said, others, said: false);

    private static List<JvmDiagnostic> Matched(IReadOnlyList<JvmDiagnostic> by, IReadOnlyList<JvmDiagnostic> items, bool said)
    {
        Dictionary<(JvmDiagnosticSeverity, string?, string, bool), int> left = [];
        foreach (JvmDiagnostic item in by)
        {
            var key = (item.Severity, item.Code, item.Message, item.Unnecessary);
            left[key] = left.GetValueOrDefault(key) + 1;
        }
        List<JvmDiagnostic> matched = [];
        foreach (JvmDiagnostic item in items)
        {
            var key = (item.Severity, item.Code, item.Message, item.Unnecessary);
            bool found = left.GetValueOrDefault(key) > 0;
            if (found)
            {
                left[key]--;
            }
            if (found == said)
            {
                matched.Add(item);
            }
        }
        return matched;
    }

    private void ClearDiagnostics()
    {
        heldDiagnostics = null;
        goodWarnings.Clear();
        foreach (string path in workspaceDiagnostics.Keys.ToArray())
        {
            if (documents.TryGetValue(path, out OpenDocument? open) && AssistFor(open.Path) is null)
            {
                Decorated(open.Document)?.SetMarkers([]);
            }
        }
        workspaceDiagnostics.Clear();
        RefreshProblemsViews();
    }

    private void ApplyKnownDiagnostics(OpenDocument open)
    {
        if (AssistFor(open.Path) is not null)
        {
            return;
        }
        if (workspaceDiagnostics.TryGetValue(PathNames.Canonical(open.Path), out IReadOnlyList<JvmDiagnostic>? list))
        {
            ApplyDiagnosticsToDocument(open, list);
        }
    }

    /// <summary>The markers of <paramref name="list"/>, placed in the text the server was last sent where they were found
    /// in it (or where it does not say), carried to where that text is now; one whose text was since deleted is left out.</summary>
    private void ApplyDiagnosticsToDocument(OpenDocument open, IReadOnlyList<JvmDiagnostic> list, int? version = null)
    {
        if (Decorated(open.Document) is not { } decorations)
        {
            return;
        }
        ChangeTracker? sent = sentTexts.GetValueOrDefault(PathNames.Canonical(open.Path)) is { } tracker
            && ReferenceEquals(tracker.Document, open.Document) && (version is null || version == tracker.Version) ? tracker : null;
        TextSnapshot snapshot = sent?.Snapshot ?? open.Document.Snapshot;
        int length = open.Document.Snapshot.Length;
        List<Marker> markers = new(list.Count);
        foreach (JvmDiagnostic item in list)
        {
            MarkerKind kind = item.Unnecessary ? MarkerKind.Unnecessary : item.Severity switch
            {
                JvmDiagnosticSeverity.Error => MarkerKind.Error,
                JvmDiagnosticSeverity.Warning => MarkerKind.Warning,
                _ => MarkerKind.Info,
            };
            TextRange range = RangeOf(snapshot, item);
            if (sent is not null)
            {
                int start = Math.Min(sent.MapOffset(range.Start), length);
                int end = Math.Clamp(sent.MapOffset(range.End), start, length);
                if (range.Length > 0 && end == start)
                {
                    continue;
                }
                range = TextRange.FromBounds(start, end);
            }
            markers.Add(Marker.Coded(range, kind, item.Code, item.Message));
        }
        decorations.SetMarkers(markers);
    }

    private static TextRange RangeOf(TextSnapshot snapshot, JvmDiagnostic item)
    {
        if (snapshot.LineCount == 0 || snapshot.Length == 0)
        {
            return new TextRange(0, 0);
        }
        int startLine = Math.Clamp(item.StartLine, 0, snapshot.LineCount - 1);
        int startCol = Math.Clamp(item.StartColumn, 0, snapshot.GetLine(startLine).Length);
        int endLine = Math.Clamp(item.EndLine, startLine, snapshot.LineCount - 1);
        int endCol = Math.Clamp(item.EndColumn, 0, snapshot.GetLine(endLine).Length);
        int start = snapshot.GetOffset(new TextPosition(startLine, startCol));
        int end = snapshot.GetOffset(new TextPosition(endLine, endCol));
        if (end <= start && start < snapshot.Length)
        {
            end = start + 1;
        }
        return TextRange.FromBounds(start, Math.Max(start, end));
    }

    private void RefreshProblemsViews()
    {
        int count;
        if (problemsTool is { } tool)
        {
            tool.Update(workspaceDiagnostics.Values.SelectMany(d => d), Session?.Root);
            count = tool.Items.Count;
        }
        else
        {
            count = 0;
            foreach (IReadOnlyList<JvmDiagnostic> list in workspaceDiagnostics.Values)
            {
                count += list.Count;
            }
        }
        if (ToolDock.Windows.FirstOrDefault(w => w.Id == ToolWindowIds.Problems) is { } problemsWindow)
        {
            problemsWindow.Title = count > 0 ? $"Problems {count}" : "Problems";
        }
        ShowProblemsWidget();
    }

    private void ShowProblemsWidget()
    {
        if (SourcePath is not { } path || Language(path) is null)
        {
            problemsButton.IsVisible = false;
            problemsText.Text = string.Empty;
            return;
        }
        IReadOnlyList<JvmDiagnostic> fileProblems = workspaceDiagnostics.GetValueOrDefault(PathNames.Canonical(path)) ?? [];
        int errors = fileProblems.Count(d => d.Severity == JvmDiagnosticSeverity.Error);
        int warnings = fileProblems.Count(d => d.Severity == JvmDiagnosticSeverity.Warning);
        problemsButton.IsVisible = true;
        problemsText.Text = errors == 0 && warnings == 0
            ? "✓"
            : string.Join("  ", new[] { errors > 0 ? $"{errors}E" : null, warnings > 0 ? $"{warnings}W" : null }.OfType<string>());
    }
}
