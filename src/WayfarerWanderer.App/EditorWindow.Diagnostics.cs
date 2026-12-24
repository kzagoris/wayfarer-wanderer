using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Live language-server diagnostics: maps <c>textDocument/publishDiagnostics</c> onto the open editor's squiggles
/// and error stripe, the Problems tool window, and the status bar's inspection widget. While typing in the shown file, a
/// diagnostic the server has not given before waits until typing pauses (Settings' error highlighting delay), and one it
/// no longer gives clears at once. One where the caret types waits until the caret leaves or an explicit Save (or until the
/// edited line's delay runs out, when Settings chooses a delay): a statement half written is not yet a mistake. Where is
/// the line typed on (or, by Settings' Hold new problems while typing in, the block of a method typed in, an <c>if</c>'s or
/// a lambda's), plus a syntax error right after it over whitespace and, while the file's brackets don't balance, every new
/// syntax error; and what waits is the whole problem, or only its message after the line's code.
/// Each answer is placed in the text it was found in, carried to where that text has moved since; an answer for a text
/// older than the one the server was last sent is dropped, the newer one's on its way. While an open file has errors, the
/// warnings of its last answer without any stay (see <see cref="WithGoodWarnings"/>). A statement's chain of syntax
/// errors shows as its first (see <see cref="ProblemHolds.Chains"/>), the rest read in its card.</summary>
public sealed partial class EditorWindow
{
    private readonly Dictionary<string, IReadOnlyList<JvmDiagnostic>> workspaceDiagnostics = new(PathNames.Comparer);
    private readonly Dictionary<string, (int? Version, long Sequence)> publishedDiagnostics = new(PathNames.Comparer);
    private long diagnosticsSequence;

    /// <summary>Raised on the UI thread whenever diagnostics arrive for a canonical path, with the document version if reported.</summary>
    internal event Action<string, int?>? DiagnosticsPublished;

    /// <summary>The latest diagnostics published for <paramref name="path"/>, including any currently held by typing delays.</summary>
    internal IReadOnlyList<JvmDiagnostic> AgentDiagnosticsFor(string path)
    {
        string canonical = PathNames.Canonical(path);
        if (heldDiagnostics is { } held && PathNames.Same(held.Path, canonical))
        {
            return held.List;
        }
        return workspaceDiagnostics.GetValueOrDefault(canonical) ?? [];
    }

    internal (int? Version, long Sequence) DiagnosticsState(string path) =>
        publishedDiagnostics.GetValueOrDefault(PathNames.Canonical(path));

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

    /// <summary>Waits, after typing on <see cref="editedLines"/>, before what the server newly found there shows when
    /// <see cref="holdWait"/> is <see cref="ProblemHoldWait.AfterDelay"/>, unless the caret leaves them first.</summary>
    private Debounce? editedLinePause;

    private TimeSpan editedLineDelay = TimeSpan.FromMilliseconds(AppSettings.DefaultEditedLineDiagnosticsDelay);

    /// <summary>Settings' Hold new problems where you are typing: until the caret leaves, after a delay, or not at all.</summary>
    private ProblemHoldWait holdWait = ProblemHoldWait.UntilLeave;

    /// <summary>The lines (from zero) of the shown file the last change ended on: where the caret types.</summary>
    private HashSet<int> editedLines = [];

    /// <summary>Where in the shown file the last typing ended: what the block typed in is found around.</summary>
    private int editedAt;

    /// <summary>The block typed in (<see cref="ProblemHolds.HeldBlock"/>) as found in the text of <see cref="blockText"/>;
    /// found again once the colours have caught up with a newer text.</summary>
    private (int First, int Last)? editedBlock;
    private TextSnapshot? blockText;

    /// <summary>Settings' Hold new problems while typing in, and what of them waits.</summary>
    private ProblemHoldScope holdScope = ProblemHoldScope.Line;
    private ProblemHoldPart holdPart = ProblemHoldPart.Problems;

    /// <summary>The shown file's problems on show whose message waits (<see cref="ProblemHoldPart.Messages"/>).</summary>
    private HashSet<JvmDiagnostic> heldMessages = new(ReferenceEqualityComparer.Instance);

    /// <summary>The shown file whose typing puts new diagnostics off, and its path as diagnostics name it.</summary>
    private TextDocument? typedText;
    private string? typedPath;

    /// <summary>The shown file's latest diagnostics, while some of them wait for typing to pause.</summary>
    private (string Path, int? Version, IReadOnlyList<JvmDiagnostic> List, JvmAnswerMark? Mark)? heldDiagnostics;

    /// <summary>What the last diagnostics of each file are of, where their server says so: those of a model that is gone are the window's still, and no agent's.</summary>
    private readonly Dictionary<string, JvmAnswerMark> diagnosticsOf = new(PathNames.Comparer);

    /// <summary>Whether a file's diagnostics are of an earlier model or text than its server has, or of an older model than the project's.</summary>
    internal bool AreDiagnosticsOld(string path) => Language(path) == "kotlin" && WhyKotlinProblemsAreLeftOut is not null
        || diagnosticsOf.GetValueOrDefault(PathNames.Canonical(path))?.WhyNot is not null;

    private void FollowDiagnostics(JvmLanguageClient client)
    {
        client.DiagnosticsSaid += (path, version, list, mark) => UiThread.Post(() =>
        {
            if (!IsActiveLanguageClient(client)) return;
            // The model or the text is another by now: what is so of that is asked.
            if (mark.WhyNot is not null) client.AskDiagnosticsAgain(path);
            else ApplyDiagnostics(path, list, version, mark);
        });
        client.CheckingChanged += () => UiThread.Post(() =>
        {
            if (IsActiveLanguageClient(client)) FollowChecking();
        });
        // What it published while it started, before anyone listened.
        foreach ((string path, IReadOnlyList<JvmDiagnostic> list) in client.Diagnostics)
        {
            if (client.DiagnosticsOf(path) is { WhyNot: not null }) client.AskDiagnosticsAgain(path);
            else ApplyDiagnostics(path, list, null, client.DiagnosticsOf(path));
        }
        FollowChecking();
    }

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

    /// <summary>Settings' edited-line hold taken: what waits on the edited line under the former setting shows now.</summary>
    private void FollowEditedLineHold(ProblemHoldWait wait, int milliseconds)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        if (wait == holdWait && delay == editedLineDelay && editedLinePause is not null)
        {
            return;
        }
        holdWait = wait;
        editedLineDelay = delay;
        editedLinePause?.Stop();
        editedLinePause = new Debounce(delay, LeaveEditedLineAsync);
        LeaveEditedLine();
    }

    /// <summary>Whether Settings asks to hold new problems where the caret types.</summary>
    private bool ShouldHoldEditedLines() =>
        holdWait == ProblemHoldWait.UntilLeave
        || (holdWait == ProblemHoldWait.AfterDelay && editedLineDelay > TimeSpan.Zero && editedLinePause is not null);

    /// <summary>Whether an edited-line hold is currently active (until the caret leaves, or until its delay runs out).</summary>
    private bool IsHoldingEditedLines() =>
        editedLines.Count > 0
        && (holdWait == ProblemHoldWait.UntilLeave
            || (holdWait == ProblemHoldWait.AfterDelay && editedLinePause is { IsWaiting: true }));

    /// <summary>Settings' Hold new problems while typing in taken: what waits under the former shows now, as it is held
    /// again under the new.</summary>
    private void FollowProblemHolds(ProblemHoldScope scope, ProblemHoldPart part)
    {
        if (scope == holdScope && part == holdPart)
        {
            return;
        }
        holdScope = scope;
        holdPart = part;
        blockText = null;
        ShowHeldDiagnostics();
    }

    /// <summary>The caret moved off the lines typed on, or out of the block typed in: what waited there shows, as typing
    /// elsewhere has paused. When the move is part of a caret edit (e.g. Enter splitting <c>{}</c>), syncs the held lines
    /// to where the carets landed instead of cancelling the hold.</summary>
    private void AddEditedLineHold() => CaretsMoved += () =>
    {
        if (Editor.IsEditingAtCarets)
        {
            if (ShouldHoldEditedLines() && typedText is not null && ReferenceEquals(Editor.Document, typedText)
                && typedPath is { } path && Language(path) is not null)
            {
                SyncEditedLinesToCarets();
            }
            return;
        }
        if (IsHoldingEditedLines() && CaretLine() is { } caret && !Holds(caret, caret))
        {
            LeaveEditedLine();
        }
    };

    private void SyncEditedLinesToCarets()
    {
        if (typedText is null || !ReferenceEquals(Editor.Document, typedText))
        {
            return;
        }
        TextSnapshot now = typedText.Snapshot;
        HashSet<int> lines = [];
        foreach (Selection selection in Editor.Selections.Items)
        {
            lines.Add(now.GetPosition(Math.Min(selection.Caret, now.Length)).Line);
        }
        editedLines = lines;
        editedAt = Math.Min(Editor.Selections.Primary.Caret, now.Length);
        blockText = null;
    }

    /// <summary>Marks the caret's current line(s) as edited (e.g. after accepting code completion) so new problems there wait
    /// just as if the text had been typed directly.</summary>
    internal void HoldCaretLineAsEdited()
    {
        if (!ShouldHoldEditedLines() || typedText is null || !ReferenceEquals(Editor.Document, typedText)
            || typedPath is not { } path || Language(path) is null)
        {
            return;
        }
        SyncEditedLinesToCarets();
        if (holdWait == ProblemHoldWait.AfterDelay)
        {
            editedLinePause?.Restart();
        }
    }

    /// <summary>An explicit Refresh Problems reveals held diagnostics immediately.</summary>
    private void ReleaseHeldDiagnosticsForRefresh()
    {
        diagnosticsPause?.Stop();
        LeaveEditedLine();
    }

    /// <summary>An explicit Save or Save All reveals held errors and warnings in the saved file immediately, even if the
    /// caret is still on the edited line or typing has not yet paused.</summary>
    private void ReleaseHeldDiagnosticsOnSave(bool all)
    {
        if (typedPath is not { } path)
        {
            return;
        }
        if (!all && (SourcePath is not { } active || !PathNames.Same(active, path)))
        {
            return;
        }
        diagnosticsPause?.Stop();
        LeaveEditedLine();
    }

    private Task LeaveEditedLineAsync()
    {
        LeaveEditedLine();
        return Task.CompletedTask;
    }

    private void LeaveEditedLine()
    {
        editedLinePause?.Stop();
        editedLines = [];
        blockText = null;
        ShowHeldDiagnostics();
    }

    /// <summary>Whether typing holds a line from <paramref name="first"/> to <paramref name="last"/> (from zero) of the shown
    /// file: one typed on, or one of the block typed in.</summary>
    private bool Holds(int first, int last) =>
        editedLines.Any(line => line >= first && line <= last)
        || (EditedBlock() is { } block && block.First <= last && first <= block.Last);

    /// <summary>The block the caret types in, where Settings holds a block and the colours have caught up with the text to
    /// tell it; null where a line holds alone, or until they have.</summary>
    private (int First, int Last)? EditedBlock()
    {
        if (holdScope != ProblemHoldScope.Block || editedLines.Count == 0 || typedText is null
            || !ReferenceEquals(Editor.Document, typedText))
        {
            return null;
        }
        TextSnapshot now = typedText.Snapshot;
        if (ReferenceEquals(blockText, now))
        {
            return editedBlock;
        }
        if (Editor.Highlighter is not ICodeBlocks blocks
            || blocks.BlocksAround(now, Math.Clamp(editedAt, 0, now.Length), 2) is not { } around)
        {
            return null;
        }
        blockText = now;
        editedBlock = ProblemHolds.HeldBlock(around, now);
        return editedBlock;
    }

    /// <summary>Whether the brackets of the shown file don't balance, as a block typed is still open: where every new
    /// syntax error waits while typing holds the line or block.</summary>
    private bool BracketsOpen() =>
        typedText is not null && ReferenceEquals(Editor.Document, typedText)
        && Editor.Highlighter is ICodeBlocks blocks && blocks.BracketsClosed(typedText.Snapshot) == false;

    /// <summary>The lines (from zero) a change ends its edits on, in the text it made: the line a key typed on, the new line
    /// Enter opens, the last line of what is pasted; and where its last edit ends.</summary>
    private static (HashSet<int> Lines, int End) EndLines(DocumentChangedEventArgs e)
    {
        HashSet<int> lines = [];
        int last = 0;
        foreach (TextEdit edit in e.Edits)
        {
            last = Math.Clamp(TextEditing.MapOffset(edit.End, e.Edits, afterInsertions: true), 0, e.After.Length);
            lines.Add(e.After.GetPosition(last).Line);
        }
        return (lines, last);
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
        // Its folds are asked again once typing pauses, whether or not its server publishes diagnostics for the edit.
        ScheduleServerFolds();
        if (ShouldHoldEditedLines())
        {
            if (Editor.IsEditingAtCarets && ReferenceEquals(Editor.Document, typedText))
            {
                (editedLines, editedAt) = EndLines(e);
                blockText = null;
                if (holdWait == ProblemHoldWait.AfterDelay)
                {
                    editedLinePause?.Restart();
                }
            }
            else if (editedLines.Count > 0)
            {
                // Changed from outside (a reload, an undo, a refactoring): the lines typed on move with their text.
                editedLines = [.. editedLines.Select(line => TextEditing.MapLine(e.Before, e.Edits, e.After, line))];
                editedAt = Math.Clamp(TextEditing.MapOffset(editedAt, e.Edits, afterInsertions: true), 0, e.After.Length);
            }
        }
    }

    /// <summary>Whether typing in <paramref name="path"/> has not paused yet.</summary>
    private bool TypingIn(string path) => diagnosticsPause is { IsWaiting: true } && typedPath is { } typed && PathNames.Same(typed, path);

    /// <summary>Whether lines of <paramref name="path"/> were typed on with the caret still there (or in the block typed
    /// in) and their wait not over; a change made away from the caret (a format, a rename) holds no line.</summary>
    private bool EditingLinesIn(string path) =>
        IsHoldingEditedLines() && typedPath is { } typed && PathNames.Same(typed, path)
        && CaretLine() is { } caret && Holds(caret, caret);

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
    /// of the shown file now, in the block typed in, or as a syntax error immediately after an edited line over whitespace.</summary>
    private bool OnEditedLine(string path, JvmDiagnostic item, int? version)
    {
        if (typedText is null)
        {
            return false;
        }
        TextSnapshot now = typedText.Snapshot;
        int startLine = item.StartLine;
        int endLine = item.EndLine;
        int startOffset = -1;
        if (sentTexts.GetValueOrDefault(path) is { } sent && ReferenceEquals(sent.Document, typedText)
            && (version is null || version == sent.Version))
        {
            TextRange range = RangeOf(sent.Snapshot, item);
            startOffset = Math.Clamp(sent.MapOffset(range.Start), 0, now.Length);
            startLine = now.GetPosition(startOffset).Line;
            endLine = now.GetPosition(Math.Clamp(sent.MapOffset(range.End), 0, now.Length)).Line;
        }
        else if (now.LineCount > 0)
        {
            int clampedLine = Math.Clamp(startLine, 0, now.LineCount - 1);
            int clampedCol = Math.Clamp(item.StartColumn, 0, now.GetLine(clampedLine).Length);
            startOffset = now.GetOffset(new TextPosition(clampedLine, clampedCol));
        }
        return Holds(startLine, endLine)
            || (ProblemHolds.IsSyntax(item) && startOffset >= 0 && FollowsEditedLineOverSpace(now, startOffset));
    }

    /// <summary>Whether only whitespace lies between the end of an edited line and <paramref name="startOffset"/> (e.g. a
    /// syntax error reported on the first token of the following line while the edited line is half written).</summary>
    private bool FollowsEditedLineOverSpace(TextSnapshot now, int startOffset)
    {
        if (editedLines.Count == 0 || startOffset <= 0 || now.LineCount == 0)
        {
            return false;
        }
        int target = Math.Min(startOffset, now.Length);
        foreach (int line in editedLines)
        {
            if (line < 0 || line >= now.LineCount)
            {
                continue;
            }
            int lineEnd = now.GetLine(line).End;
            if (lineEnd > target)
            {
                continue;
            }
            bool onlySpace = true;
            for (int at = lineEnd; at < target; at++)
            {
                if (!char.IsWhiteSpace(now[at]))
                {
                    onlySpace = false;
                    break;
                }
            }
            if (onlySpace)
            {
                return true;
            }
        }
        return false;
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
            if (held.Mark is { } mark && !mark.IsOfItsModel)
            {
                if (Language(held.Path) is { } language) RunningLanguageClient(language)?.AskDiagnosticsAgain(held.Path);
                return;
            }
            ApplyDiagnostics(held.Path, held.List, held.Version, held.Mark);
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
        // The server now holds this text: the shown file's folds are asked again after a pause, of the text as sent.
        if (ReferenceEquals(document, Editor.Document) && SourcePath is { } shownPath && PathNames.Same(shownPath, path))
        {
            ScheduleServerFolds();
        }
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
    public void ApplyDiagnostics(string path, IReadOnlyList<JvmDiagnostic> list, int? version = null) => ApplyDiagnostics(path, list, version, null);

    /// <param name="path">The file.</param>
    /// <param name="list">All that was found in it.</param>
    /// <param name="version">The version of its text they were found in; null where that is not said.</param>
    /// <param name="mark">What the server's answer is of; null where that is not known.</param>
    private void ApplyDiagnostics(string path, IReadOnlyList<JvmDiagnostic> list, int? version, JvmAnswerMark? mark)
    {
        string canonical = PathNames.Canonical(path);
        if (version is { } found && sentTexts.TryGetValue(canonical, out ChangeTracker? sent) && found < sent.Version)
        {
            return;
        }
        publishedDiagnostics[canonical] = (version, ++diagnosticsSequence);
        if (mark is null) diagnosticsOf.Remove(canonical);
        else diagnosticsOf[canonical] = mark;
        DiagnosticsPublished?.Invoke(canonical, version);
        list = WithGoodWarnings(canonical, WithoutFormBoundWarnings(canonical, list), version);
        bool typing = TypingIn(canonical);
        HashSet<JvmDiagnostic> quiet = new(ReferenceEqualityComparer.Instance);
        if (typing || EditingLinesIn(canonical))
        {
            // New ones wait: all of them while typing goes on, then those where the caret types until it leaves, the
            // syntax errors anywhere with them while the brackets don't balance.
            IReadOnlyList<JvmDiagnostic> shown = workspaceDiagnostics.GetValueOrDefault(canonical) ?? [];
            bool open = !typing && BracketsOpen();
            bool Held(JvmDiagnostic d) => typing || OnEditedLine(canonical, d, version) || (open && ProblemHolds.IsSyntax(d));
            HashSet<JvmDiagnostic> waiting = new(Unsaid(StillFound(shown, list), list)
                .Where(d => typing || (holdPart == ProblemHoldPart.Problems && Held(d))), ReferenceEqualityComparer.Instance);
            if (holdPart == ProblemHoldPart.Messages && PathNames.Same(typedPath ?? string.Empty, canonical))
            {
                // Only the words wait: a squiggle on show stays, its message still held while it stands where the caret types.
                List<JvmDiagnostic> loud = [.. shown.Where(d => !heldMessages.Contains(d))];
                quiet.UnionWith(Unsaid(StillFound(loud, list), list).Where(d => !waiting.Contains(d) && Held(d)));
            }
            heldDiagnostics = waiting.Count > 0 || quiet.Count > 0 ? (canonical, version, list, mark) : null;
            list = waiting.Count > 0 ? [.. list.Where(d => !waiting.Contains(d))] : list;
        }
        else if (heldDiagnostics is { } held && PathNames.Same(held.Path, canonical))
        {
            heldDiagnostics = null;
        }
        if (typedPath is { } typedNow && PathNames.Same(typedNow, canonical))
        {
            heldMessages = quiet;
        }
        if (list.Count == 0)
        {
            workspaceDiagnostics.Remove(canonical);
        }
        else
        {
            workspaceDiagnostics[canonical] = list;
        }
        if (documents.TryGetValue(canonical, out OpenDocument? document))
        {
            ApplyDiagnosticsToDocument(document, list, version, quiet);
        }
        RefreshProblemsViews();
        // With its diagnostics, what folds in the shown file as it stands.
        if (SourcePath is { } shownPath && PathNames.Same(shownPath, canonical))
        {
            IdeErrors.Observe(AskServerFoldsAsync());
        }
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
        heldMessages = new(ReferenceEqualityComparer.Instance);
        goodWarnings.Clear();
        diagnosticsOf.Clear();
        foreach (string path in workspaceDiagnostics.Keys.ToArray())
        {
            if (documents.TryGetValue(path, out OpenDocument? open) && AssistFor(open.Path) is null)
            {
                Decorated(open.Document)?.SetMarkers([]);
            }
        }
        workspaceDiagnostics.Clear();
        publishedDiagnostics.Clear();
        RefreshProblemsViews();
        // What the container engine found went with the servers' problems: it is asked again.
        containerChecks?.RunAll();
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
    /// in it (or where it does not say), carried to where that text is now; one whose text was since deleted is left out.
    /// A chain of syntax errors is one marker, its first, standing for the rest (<see cref="Marker.Also"/>); those of
    /// <paramref name="quiet"/> keep their messages from the end of the line.</summary>
    private void ApplyDiagnosticsToDocument(OpenDocument open, IReadOnlyList<JvmDiagnostic> list, int? version = null,
        IReadOnlySet<JvmDiagnostic>? quiet = null)
    {
        if (Decorated(open.Document) is not { } decorations)
        {
            return;
        }
        ChangeTracker? sent = sentTexts.GetValueOrDefault(PathNames.Canonical(open.Path)) is { } tracker
            && ReferenceEquals(tracker.Document, open.Document) && (version is null || version == tracker.Version) ? tracker : null;
        TextSnapshot snapshot = sent?.Snapshot ?? open.Document.Snapshot;
        int length = open.Document.Snapshot.Length;
        Dictionary<JvmDiagnostic, List<JvmDiagnostic>> chains = ProblemHolds.Chains(list, snapshot);
        HashSet<JvmDiagnostic> followers = new(chains.Values.SelectMany(rest => rest), ReferenceEqualityComparer.Instance);
        List<Marker> markers = new(list.Count);
        foreach (JvmDiagnostic item in list)
        {
            if (followers.Contains(item))
            {
                continue;
            }
            List<Marker> chain = [];
            foreach (JvmDiagnostic one in (IEnumerable<JvmDiagnostic>)[item, .. chains.GetValueOrDefault(item) ?? []])
            {
                if (MarkerOf(one) is { } marker)
                {
                    chain.Add(marker);
                }
            }
            if (chain.Count > 0)
            {
                markers.Add(chain[0] with { Also = chain.Count > 1 ? chain[1..] : null, MessageHeld = quiet?.Contains(item) == true });
            }
        }
        decorations.SetMarkers(markers);

        Marker? MarkerOf(JvmDiagnostic item)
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
                    return null;
                }
                range = TextRange.FromBounds(start, end);
            }
            return Marker.Coded(range, kind, item.Code, item.Message);
        }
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
        FollowErrorFiles();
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
