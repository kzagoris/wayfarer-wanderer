// After Passenger 72f86ac4 MainWindow.CodeMoves.cs and MainWindow.Structure.cs (MIT, notices/Passenger/LICENSE):
// Move Statement/Element, Method Up/Down, the containing declaration, code block start/end, Unwrap, Auto-Indent
// Lines, Collapse Selection/Block, Copy Reference, Show File Path, Go to Test and Next/Previous Occurrence over
// Wayfarer's Java and Kotlin by CodeStructure's bracket reading (its C# parse there), each edit one undo step.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;
using EditorKeys = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.App;

/// <summary>Moves and edits by the code's structure, as Rider's and IntelliJ IDEA's keymaps bind them: Move
/// Statement Up and Down (into and out of blocks), Move Element Left and Right, Method Up and Down, Code Block
/// Start and End (and with selection), Go to and Select Containing Declaration, Unwrap, Auto-Indent Lines,
/// Collapse Block and Selection, Copy Reference, Show File Path, Go to Test, and Next and Previous Occurrence
/// over the Find window's matches or Problems' list.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The File Path panel while it is open, for tests.</summary>
    public Control? FilePathShown => filePathShown;

    private Control? filePathShown;

    private bool KotlinFile => SourcePath is { } path
        && Path.GetExtension(path).ToLowerInvariant() is ".kt" or ".kts";

    private bool Semicolons => !KotlinFile;

    private string ShownText => Editor.Document.Snapshot.ToString();

    private string? WhyNoStructureEdit() =>
        SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
        : Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only"
        : null;

    private string? WhyNoStructure() => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : null;

    private void AddCodeStructure()
    {
        void Edit(string id, string title, Action run, string[]? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, "Code", _ => run()) { WhyNot = _ => WhyNoStructureEdit(), Words = words ?? [] });
        void Move(string id, string title, Action run, string[]? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, NavigateGroup, _ => run()) { WhyNot = _ => WhyNoStructure(), Words = words ?? [] });

        Edit(A.MoveStatementUp, "Move Statement Up", () => MoveStatement(up: true), ["Move Member Up"]);
        Edit(A.MoveStatementDown, "Move Statement Down", () => MoveStatement(up: false), ["Move Member Down"]);
        Edit(A.MoveElementLeft, "Move Element Left", () => MoveElement(right: false), ["Move Argument Left", "Move Parameter Left", "Move Attribute Left"]);
        Edit(A.MoveElementRight, "Move Element Right", () => MoveElement(right: true), ["Move Argument Right", "Move Parameter Right", "Move Attribute Right"]);
        Edit(A.Unwrap, "Unwrap", UnwrapAtCaret, ["Remove Enclosing Statement", "Unwrap/Remove"]);
        Edit(A.AutoIndentLines, "Auto-Indent Lines", () => IdeErrors.Observe(AutoIndentLinesAsync()), ["Reindent", "Indent Lines"]);
        Edit(A.CopyReference, "Copy Reference", () => IdeErrors.Observe(CopyReferenceAsync()));
        Move(A.MethodUp, "Method Up", () => MoveToMember(down: false), ["Previous Method", "Previous Member"]);
        Move(A.MethodDown, "Method Down", () => MoveToMember(down: true), ["Next Method", "Next Member"]);
        Move(A.GoToContainingDeclaration, "Go to Containing Declaration", () => ToContainingDeclaration(select: false));
        Actions.Registry.Add(new IdeAction(A.SelectContainingDeclaration, "Select Containing Declaration", "Editor", _ => ToContainingDeclaration(select: true))
        {
            WhyNot = _ => WhyNoStructure(),
        });
        Move(A.CodeBlockStart, "Code Block Start", () => ToCodeBlock(end: false, extend: false));
        Move(A.CodeBlockEnd, "Code Block End", () => ToCodeBlock(end: true, extend: false));
        Move(A.CodeBlockStartWithSelection, "Code Block Start with Selection", () => ToCodeBlock(end: false, extend: true));
        Move(A.CodeBlockEndWithSelection, "Code Block End with Selection", () => ToCodeBlock(end: true, extend: true));
        Move(A.GoToTest, "Go to Test", () =>
        {
            LastGoToTest = GoToTestAsync();
            IdeErrors.Observe(LastGoToTest);
        }, ["Related Test", "Test File"]);
        Move(A.ShowFilePath, "Show File Path", () => ShowFilePath());
        Actions.Registry.Add(new IdeAction(A.NextOccurrence, "Next Occurrence", NavigateGroup, _ => StepOccurrence(forward: true))
        {
            WhyNot = _ => WhyNoOccurrences(),
            Words = ["Next Usage in Find Results", "Next Match in Find Results"],
        });
        Actions.Registry.Add(new IdeAction(A.PreviousOccurrence, "Previous Occurrence", NavigateGroup, _ => StepOccurrence(forward: false))
        {
            WhyNot = _ => WhyNoOccurrences(),
            Words = ["Previous Usage in Find Results", "Previous Match in Find Results"],
        });
        Actions.Registry.Add(new IdeAction(A.CollapseSelection, "Collapse Selection", "Editor", _ => CollapseSelection())
        {
            WhyNot = _ => WhyNoStructureEdit(),
            Words = ["Fold Selection", "Folding"],
        });
        Actions.Registry.Add(new IdeAction(A.CollapseBlock, "Collapse Block", "Editor", _ => CollapseBlock())
        {
            WhyNot = _ => WhyNoStructureEdit(),
            Words = ["Fold Block", "Folding"],
        });
    }

    /// <summary>Move Statement: the statements the selection touches swapped with the one above or below (out of
    /// their block at its edge), as one undo step; in a file of another language, the lines move as Move Line
    /// does.</summary>
    private void MoveStatement(bool up)
    {
        if (SourcePath is not { } path || Language(path) is null)
        {
            Editor.TryExecute(up ? EditorKeys.MoveLineUp : EditorKeys.MoveLineDown);
            return;
        }
        Selection now = Editor.Selections.Primary;
        if (CodeStructure.MoveStatement(ShownText, now.Range.Start, now.Range.End, up, Semicolons, KotlinFile) is not { } edit)
        {
            StatusText = up ? "No statement above" : "No statement below";
            return;
        }
        Editor.ApplyEdits(edit.Edits, SelectionSet.Single(new Selection(edit.Anchor, edit.Caret)));
    }

    /// <summary>Move Element: the list element or XML attribute at the caret swapped with its neighbour, the caret
    /// going with it.</summary>
    private void MoveElement(bool right)
    {
        if (CodeStructure.MoveElement(ShownText, Editor.Selections.Primary.Caret, right, KotlinFile) is not { } edit)
        {
            StatusText = right ? "No element to the right" : "No element to the left";
            return;
        }
        Editor.ApplyEdits(edit.Edits, SelectionSet.Single(new Selection(edit.Anchor, edit.Caret)));
    }

    /// <summary>Method Up and Down: the caret to the previous or next member at its level.</summary>
    private void MoveToMember(bool down)
    {
        if (CodeStructure.Member(ShownText, Editor.Selections.Primary.Caret, down, Semicolons, KotlinFile) is not { } at)
        {
            StatusText = down ? "No member below" : "No member above";
            return;
        }
        Editor.GoTo(Editor.Document.Snapshot.GetPosition(Math.Min(at, Editor.Document.Snapshot.Length)));
    }

    /// <summary>Go to Containing Declaration (its name) or Select Containing Declaration (the whole member).</summary>
    private void ToContainingDeclaration(bool select)
    {
        if (CodeStructure.ContainingDeclaration(ShownText, Editor.Selections.Primary.Caret, Semicolons, KotlinFile) is not { } held)
        {
            StatusText = "No declaration around the caret";
            return;
        }
        if (select)
        {
            Editor.Selections = SelectionSet.Single(new Selection(held.Start, held.End));
        }
        else
        {
            Editor.GoTo(Editor.Document.Snapshot.GetPosition(Math.Min(held.Name, Editor.Document.Snapshot.Length)));
        }
    }

    /// <summary>Code Block Start or End: the caret to the brace of the block around it, or with
    /// <paramref name="extend"/> the selection drawn out to it from its anchor.</summary>
    private void ToCodeBlock(bool end, bool extend)
    {
        Selection now = Editor.Selections.Primary;
        if (CodeStructure.BlockAround(ShownText, now.Caret, KotlinFile) is not { } block)
        {
            StatusText = "No block around the caret";
            return;
        }
        int to = end ? block.Close : block.Open;
        Editor.Selections = SelectionSet.Single(now.MoveTo(to, extend));
    }

    /// <summary>Unwrap: the one statement around the caret holding others taken out, or where several hold it, the
    /// one chosen from a list at the caret, innermost first.</summary>
    private void UnwrapAtCaret()
    {
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        int caret = editor.Selections.Primary.Caret;
        IReadOnlyList<CodeStructure.UnwrapChoice> choices = CodeStructure.UnwrapChoices(ShownText, caret, Semicolons, KotlinFile);
        if (choices.Count == 0)
        {
            StatusText = "Nothing to unwrap here";
            return;
        }
        void Take(CodeStructure.UnwrapChoice choice)
        {
            if (!Shows(editor, document) || !ReferenceEquals(document.Snapshot, snapshot))
            {
                return;
            }
            CodeStructure.StructuralEdit edit = CodeStructure.Unwrap(ShownText, choice, caret);
            Editor.ApplyEdits(edit.Edits, SelectionSet.Single(new Selection(edit.Anchor, edit.Caret)));
            StatusText = $"Unwrapped {choice.Header}";
        }
        if (choices.Count == 1)
        {
            Take(choices[0]);
            return;
        }
        UnwrapPopup popup = new(choices);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                Take(chosen);
            }
        });
    }

    /// <summary>Auto-Indent Lines: the lines the carets touch laid out as the language server lays the selection
    /// out (Reformat Code over those lines), or by their braces' depth where no server formats them.</summary>
    private async Task AutoIndentLinesAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible || ShownFile is not { } file || Editor.IsReadOnly)
        {
            return;
        }
        CodeEditor editor = Editor;
        TextSnapshot snapshot = editor.Document.Snapshot;
        List<(int First, int Last)> runs = TextEditing.TouchedRuns(snapshot, editor.Selections);
        if (runs.Count == 0)
        {
            return;
        }
        if (Language(path) is { } language && SemanticAvailable())
        {
            TextDocument document = file.Text;
            string? was = StatusText;
            void Fallback(int runFirst, int runLast)
            {
                // The braces' own layout, the lines asked for only: where the server formats no range, the
                // whole file is never reformatted in its place.
                if (CodeStructure.AutoIndent(Editor.Document.Snapshot.ToString(), runFirst, runLast, file.Indentation.Options.Unit, KotlinFile) is { } edit)
                {
                    Editor.ApplyEdits(edit.Edits);
                }
                StatusText = $"Indented {runLast - runFirst + 1} {(runLast - runFirst + 1 == 1 ? "line" : "lines")} of {file.Name}";
            }
            foreach ((int first, int last) in runs)
            {
                snapshot = Editor.Document.Snapshot;
                TextRange within = new(snapshot.GetLine(first).Start, snapshot.GetLine(last).End - snapshot.GetLine(first).Start);
                IReadOnlyDictionary<string, object> options = Reformatting.Options(file.Indentation.Options, file.Conventions);
                try
                {
                    (ChangeTracker asked, System.Text.Json.JsonElement answer, TextRange? ranged, string? note, string? fallback) =
                        await AskFormatAsync(path, language, document, within, options, semanticLifetime.Token);
                    using (asked)
                    {
                        if (SourcePath != path || !Shows(editor, document))
                        {
                            StatusText = was;
                            return;
                        }
                        if (ranged is null)
                        {
                            Fallback(first, last);
                        }
                        else
                        {
                            StatusText = Applied(asked, answer, ranged, file) + note;
                            MarkFormatterFallbackSaid(fallback);
                        }
                    }
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException
                    or System.Text.Json.JsonException or TimeoutException or InvalidDataException or KeyNotFoundException or NotSupportedException)
                {
                    if (semanticLifetime.IsCancellationRequested)
                    {
                        StatusText = error is NotSupportedException ? error.Message : $"Auto-Indent Lines failed: {error.Message}";
                        return;
                    }
                    if (SourcePath != path || !Shows(editor, document))
                    {
                        StatusText = was;
                        return;
                    }
                    // The server could not lay the lines out: they are laid out by their braces, never the file whole.
                    Fallback(first, last);
                }
                snapshot = Editor.Document.Snapshot;
            }
            return;
        }
        foreach ((int first, int last) in runs)
        {
            if (CodeStructure.AutoIndent(Editor.Document.Snapshot.ToString(), first, last, file.Indentation.Options.Unit, KotlinFile) is { } edit)
            {
                Editor.ApplyEdits(edit.Edits);
            }
        }
        StatusText = $"Indented {runs.Sum(r => r.Last - r.First + 1)} {(runs.Sum(r => r.Last - r.First + 1) == 1 ? "line" : "lines")} of {file.Name}";
    }

    /// <summary>Collapse Selection: the selection folded as a fold of the person's own, the caret before it.</summary>
    private void CollapseSelection()
    {
        Selection now = Editor.Selections.Primary;
        if (now.IsEmpty)
        {
            StatusText = "Nothing is selected to fold";
            return;
        }
        Editor.Selections = SelectionSet.Single(now.Start);
        FoldOwn(now.Range);
    }

    /// <summary>Collapse Block: the block around the caret folded as a fold of the person's own.</summary>
    private void CollapseBlock()
    {
        int caret = Editor.Selections.Primary.Caret;
        if (CodeStructure.BlockAround(ShownText, caret, KotlinFile) is not { } block)
        {
            StatusText = "No block here to fold";
            return;
        }
        Editor.Selections = SelectionSet.Single(block.Open);
        FoldOwn(new TextRange(block.Open, block.Close - block.Open + 1));
    }

    /// <summary>Folds a stretch as the person's own, beside the file's folds of its own.</summary>
    private void FoldOwn(TextRange range)
    {
        List<FoldRegion> regions = [.. Editor.FoldRegions];
        FoldRegion own = new(range.Start, range.End, FoldPlaceholder.Hidden, Folded: true, Kind: FoldKind.Own);
        regions.RemoveAll(r => r.Start == own.Start && r.End == own.End);
        regions.Add(own);
        regions.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        Editor.SetFoldRegions(regions);
    }

    /// <summary>Copy Reference: the symbol at the caret named whole (its package, type and member), else the
    /// file's path and the caret's line, put on the clipboard.</summary>
    private async Task CopyReferenceAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        string reference = CodeStructure.QualifiedName(ShownText, Editor.Selections.Primary.Caret, Semicolons, KotlinFile)
            ?? LinePlaces.WithLine(LinePlaces.OfFile(path, Session?.Root), Editor.Document.Snapshot, Editor.Selections.Primary.Caret);
        if (await ClipboardText.CopyAsync(this, reference))
        {
            StatusText = $"Copied {reference}";
        }
    }

    /// <summary>Show File Path: the file shown's whole path in a panel, copied by its button or shown in the file
    /// manager, Escape giving it up.</summary>
    public Control? ShowFilePath()
    {
        if (SourcePath is not { } path)
        {
            return null;
        }
        TextBlock heading = new() { Text = "File Path", Classes = { StyleClasses.PaneTitle } };
        TextBlock where = new() { Text = path, TextWrapping = TextWrapping.Wrap };
        Button copy = ToolButtons.Of(IconKeys.Copy, "Copy Path", () => IdeErrors.Observe(CopyPathTextAsync(path)));
        Button reveal = ToolButtons.Of(IconKeys.FolderOpen, FileManager.Showing, () => FileManager.Show(this, path));
        Button close = ToolButtons.Of(IconKeys.Close, "Close", CloseAsking);
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Margin = new Thickness(0, Gaps.Normal, 0, 0) };
        buttons.Children.Add(copy);
        buttons.Children.Add(reveal);
        buttons.Children.Add(close);
        StackPanel body = new() { Spacing = Gaps.Small, Children = { heading, where, buttons } };
        Border panel = new()
        {
            Classes = { StyleClasses.Popup },
            Padding = PopupFrame.Inset,
            Child = body,
            Width = 480,
        };
        panel.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseAsking();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        filePathShown = panel;
        panel.DetachedFromVisualTree += (_, _) =>
        {
            if (ReferenceEquals(filePathShown, panel))
            {
                filePathShown = null;
            }
        };
        Ask(panel);
        return panel;
    }

    private async Task CopyPathTextAsync(string path)
    {
        if (await ClipboardText.CopyAsync(this, path))
        {
            StatusText = $"Copied {path}";
        }
    }

    /// <summary>For a test: awaited before the by-name scan over the folder (Go to Test's and Go to Related's),
    /// holding that scan in flight while the test moves to another file, with no waiting on time.</summary>
    internal Func<Task>? TestPartnerScanGate { get; set; }

    /// <summary>For a test: the last Go to Test begun, whose by-name scan runs off the window's thread.</summary>
    internal Task? LastGoToTest { get; private set; }

    /// <summary>Go to Test: from a Java or Kotlin source file to its test file (main and test trees, Test and Tests
    /// names), and from a test file back to its source. The by-name scan over the folder runs off the window's
    /// thread, and an answer for a file no longer shown is dropped.</summary>
    private async Task GoToTestAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        var editor = Editor;
        var document = editor.Document;
        string? found = ExistingTestPartners(path).FirstOrDefault();
        if (found is null)
        {
            if (TestPartnerScanGate is { } gate)
            {
                await gate();
            }
            found = (await BackgroundWork.Run(() => TestPartnersByName(path))).FirstOrDefault();
            if (SourcePath != path || !Shows(editor, document))
            {
                // Another file is shown now: the partner was for the one it was asked on.
                return;
            }
        }
        if (found is null)
        {
            StatusText = CodeStructure.IsTestPath(path)
                ? $"No main file found for {Path.GetFileName(path)}"
                : $"No test file found for {Path.GetFileName(path)}";
            return;
        }
        NavigateTo(found, new TextPosition(0, 0));
    }

    /// <summary>Every test (or, from a test, main) file at the places <see cref="CodeStructure.TestCandidates"/>
    /// derives for <paramref name="path"/>, that stands on disk.</summary>
    internal IReadOnlyList<string> ExistingTestPartners(string path) =>
        [.. CodeStructure.TestCandidates(path).Where(File.Exists)];

    /// <summary>Every file named as a test (or, from a test, main file) of <paramref name="path"/> anywhere under
    /// the open folder, the test (main) tree first; none where no folder is open or none is found. The scan
    /// Go to Test has always made when no derived place held one, kept whole here for Go to Related too.</summary>
    internal IReadOnlyList<string> TestPartnersByName(string path)
    {
        if (Session is not { } session)
        {
            return [];
        }
        HashSet<string> names = [.. CodeStructure.TestCandidates(path).Select(Path.GetFileName).OfType<string>()];
        bool toTest = !CodeStructure.IsTestPath(path);
        try
        {
            return [.. Directory.EnumerateFiles(session.Root, "*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        MaxRecursionDepth = 24,
                    })
                    .Where(f => names.Contains(Path.GetFileName(f)))
                    .OrderBy(f => f.Replace('\\', '/').Contains(toTest ? "/test/" : "/main/", StringComparison.Ordinal) ? 0 : 1)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Why Next or Previous Occurrence has nothing to step through: neither the Find window nor Problems
    /// lists a place.</summary>
    private string? WhyNoOccurrences() =>
        FindTool.Matches.Count > 0 || ProblemsTool.Shown.Any() ? null : "No occurrences to step through";

    /// <summary>Next or Previous Occurrence: from any window, over the Find window's matches, else Problems'
    /// problems, after the caret's place (round at the ends), gone to there and said which of how many it is.</summary>
    private void StepOccurrence(bool forward)
    {
        if (WhyNoOccurrences() is { } why)
        {
            StatusText = why;
            return;
        }
        (string Path, int Line, int Column) here = SourcePath is { } shown && Editor.IsVisible
            ? (shown, Editor.CaretPosition.Line, Editor.CaretPosition.Column)
            : (string.Empty, -1, -1);
        IReadOnlyList<SearchMatch> matches = FindTool.Matches;
        if (matches.Count > 0)
        {
            int foundAt = forward
                ? matches.ToList().FindIndex(m => AfterMatch(m, here))
                : matches.ToList().FindLastIndex(m => BeforeMatch(m, here));
            int at = foundAt >= 0 ? foundAt : forward ? 0 : matches.Count - 1;
            SearchMatch match = matches[at];
            FindTool.Choose(match);
            NavigateTo(match.Path, new TextPosition(match.Line, match.Column));
            StatusText = $"Occurrence {at + 1} of {matches.Count}";
            return;
        }
        List<JvmDiagnostic> problems = [.. ProblemsTool.Shown];
        // Stepped by index in the list as shown (by severity first), so none is skipped because its place
        // comes before an earlier one's: the caret only chooses the first row, at the problem it stands on
        // or the nearest after (before) it by place, and every step after is the next (previous) row.
        int exactAt = problems.FindIndex(p => AtProblem(p, here));
        int target;
        if (exactAt >= 0)
        {
            target = (exactAt + (forward ? 1 : -1) + problems.Count) % problems.Count;
        }
        else
        {
            target = Nearest(problems, here, forward);
        }
        JvmDiagnostic problem = problems[target];
        ProblemsTool.Choose(problem);
        NavigateTo(problem.Path, new TextPosition(problem.StartLine, problem.StartColumn));
        StatusText = $"Occurrence {target + 1} of {problems.Count}";

        static bool AfterMatch(SearchMatch match, (string Path, int Line, int Column) here) =>
            string.Compare(match.Path, here.Path, StringComparison.OrdinalIgnoreCase) > 0
            || string.Equals(match.Path, here.Path, StringComparison.OrdinalIgnoreCase)
                && (match.Line > here.Line || match.Line == here.Line && match.Column > here.Column);

        static bool BeforeMatch(SearchMatch match, (string Path, int Line, int Column) here) =>
            string.Compare(match.Path, here.Path, StringComparison.OrdinalIgnoreCase) < 0
            || string.Equals(match.Path, here.Path, StringComparison.OrdinalIgnoreCase)
                && (match.Line < here.Line || match.Line == here.Line && match.Column < here.Column);

        static int Nearest(List<JvmDiagnostic> problems, (string Path, int Line, int Column) here, bool forward)
        {
            int best = -1;
            for (int i = 0; i < problems.Count; i++)
            {
                JvmDiagnostic problem = problems[i];
                bool candidate = forward ? AfterProblem(problem, here) : BeforeProblem(problem, here);
                if (candidate && (best < 0 || (forward ? ComparePlace(problem, problems[best]) < 0 : ComparePlace(problem, problems[best]) > 0)))
                {
                    best = i;
                }
            }
            return best >= 0 ? best : forward ? 0 : problems.Count - 1;
        }

        static int ComparePlace(JvmDiagnostic a, JvmDiagnostic b)
        {
            int byPath = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            return byPath != 0 ? byPath : a.StartLine != b.StartLine ? a.StartLine - b.StartLine : a.StartColumn - b.StartColumn;
        }

        static bool AtProblem(JvmDiagnostic problem, (string Path, int Line, int Column) here) =>
            string.Equals(problem.Path, here.Path, StringComparison.OrdinalIgnoreCase)
            && problem.StartLine == here.Line && problem.StartColumn == here.Column;

        static bool AfterProblem(JvmDiagnostic problem, (string Path, int Line, int Column) here) =>
            string.Compare(problem.Path, here.Path, StringComparison.OrdinalIgnoreCase) > 0
            || string.Equals(problem.Path, here.Path, StringComparison.OrdinalIgnoreCase)
                && (problem.StartLine > here.Line || problem.StartLine == here.Line && problem.StartColumn > here.Column);

        static bool BeforeProblem(JvmDiagnostic problem, (string Path, int Line, int Column) here) =>
            string.Compare(problem.Path, here.Path, StringComparison.OrdinalIgnoreCase) < 0
            || string.Equals(problem.Path, here.Path, StringComparison.OrdinalIgnoreCase)
                && (problem.StartLine < here.Line || problem.StartLine == here.Line && problem.StartColumn < here.Column);
    }
}
