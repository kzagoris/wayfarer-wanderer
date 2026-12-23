using System.Text.Json;
using Avalonia;
using Avalonia.Interactivity;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Find Usages (<c>textDocument/references</c>) and Go to Implementation (<c>textDocument/implementation</c>)
/// over JDT LS and kotlin-lsp: Find Usages populates the Find tool window so each site can be visited by click or Enter;
/// Go to Implementation jumps directly when there is one target or lists all targets in Find.</summary>
public sealed partial class EditorWindow
{
    private Debounce? usagesRest;
    private TextDocument? usagesText;
    private CancellationTokenSource? usageAsking;

    /// <summary>The ask of an explicit Highlight Usages in File still in flight: a newer ask, Escape, another
    /// file or the window's end supersedes it, so overlapping asks cannot pin out of order.</summary>
    private CancellationTokenSource? explicitHighlightAsk;

    /// <summary>The shown file's server, and whether it was ready, when its resting-caret usages were last asked for.</summary>
    private (JvmLanguageClient? Client, (bool Ready, long Model) By) usagesHeard;

    /// <summary>How long the caret rests on a name before its uses in the file are highlighted.</summary>
    internal static TimeSpan UsageHighlightDelay { get; set; } = TimeSpan.FromMilliseconds(220);

    private void AddUsages()
    {
        Actions.Registry.Add(new IdeAction(AppActions.FindUsages, "Find Usages", NavigateGroup, _ => IdeErrors.Observe(FindUsagesAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Find References", "References", "Usages"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.GoToImplementation, "Go to Implementation", NavigateGroup, _ => IdeErrors.Observe(GoToImplementationAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Implementation", "Implementations", "Derived"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.ShowUsages, "Show Usages", NavigateGroup, _ => IdeErrors.Observe(ShowUsagesAsync()))
        {
            WhyNot = _ => WhyNotShowUsages(),
            Words = ["Show References", "Usages"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.HighlightUsages, "Highlight Usages in File", EditorGroup,
            _ => IdeErrors.Observe(HighlightUsagesInFileAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
                : Language(SourcePath!) is null ? "Highlight Usages in File needs a Java or Kotlin file" : null,
            Words = ["Highlight Usages"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.NextUsage, "Next Usage", NavigateGroup, _ => StepToUsage(forward: true))
        {
            WhyNot = _ => WhyNotStepUsage(),
        });
        Actions.Registry.Add(new IdeAction(AppActions.PreviousUsage, "Previous Usage", NavigateGroup, _ => StepToUsage(forward: false))
        {
            WhyNot = _ => WhyNotStepUsage(),
        });
        usagesRest = new Debounce(UsageHighlightDelay, AskCaretUsagesAsync);
        CaretsMoved += UsageSelectionMoved;
        // Escape takes kept usages away inside the editor: an explicit ask still in flight is given up
        // with them, before the editor hears of the key.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (keys.ActionFor(new Shortcut(Keystroke.From(e))) == Passenger.Editor.EditorActions.Escape)
            {
                CancelExplicitHighlightAsk();
            }
        }, RoutingStrategies.Tunnel);
    }

    private string? WhyNotStepUsage() =>
        SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
        : Editor.UsageHighlights.Count == 0 ? "No usages are highlighted in this file" : null;

    /// <summary>Why Show Usages cannot run here: no file open, a file no Java or Kotlin server reads, or no
    /// server available for it (the folder untrusted, or its project not read yet).</summary>
    private string? WhyNotShowUsages() =>
        SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
        : Language(SourcePath!) is null ? "Show Usages needs a Java or Kotlin file"
        : !SemanticAvailable() ? "Show Usages needs its language server: the folder is trusted and its project read first"
        : null;

    /// <summary>The Show Usages popup open over the window, if any: for tests.</summary>
    public ShowUsagesPopup? ShowUsagesShown => SearchShown as ShowUsagesPopup;

    /// <summary>Another file shown, or none: asks again for the caret resting in it, no longer following the last.</summary>
    private void UsagesFollowFile()
    {
        TextDocument? text = Editor.IsVisible ? Editor.Document : null;
        if (ReferenceEquals(text, usagesText))
        {
            return;
        }
        if (usagesText is not null)
        {
            usagesText.Changed -= OnUsageTextChanged;
        }
        usagesText = text;
        StopUsageAsk();
        if (text is not null)
        {
            text.Changed += OnUsageTextChanged;
            AskUsageOnceRested();
        }
    }

    private void OnUsageTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        usageAsking?.Cancel();
        if (!Editor.UsagesKept)
        {
            AskUsageOnceRested();
        }
    }

    /// <summary>The shown file's server came up or finished its import: the resting caret's uses are asked for
    /// again, once for each. A casual caret move never starts a server for them.</summary>
    private void UsagesWhenServerChanged()
    {
        if (SourcePath is not { } path || RunningServerFor(path) is not { } client
            || usagesHeard == (client, client.AnswersBy))
        {
            return;
        }
        usagesHeard = (client, client.AnswersBy);
        if (!Editor.UsagesKept)
        {
            AskUsageOnceRested();
        }
    }

    /// <summary>The caret moved: off the uses shown they go (unless kept), and once it rests on a name in a
    /// Java or Kotlin file whose server is running they are asked for again. A chosen word's places are the
    /// word watcher's, and nothing is asked while a name is renamed in place.</summary>
    private void UsageSelectionMoved()
    {
        if (Editor.UsagesKept || inlineRename is not null)
        {
            usagesRest?.Stop();
            return;
        }
        if (Editor.Selections.HasMultiple)
        {
            StopUsageAsk();
            ClearUsageHighlights();
            return;
        }
        Selection primary = Editor.Selections.Primary;
        if (!primary.IsEmpty)
        {
            if (SpansLines(primary))
            {
                StopUsageAsk();
                ClearUsageHighlights();
            }
            return;
        }
        if (OnAUsage(primary.Caret))
        {
            return;
        }
        StopUsageAsk();
        ClearUsageHighlights();
        AskUsageOnceRested();
    }

    private bool SpansLines(Selection selection)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        return text.GetLineFromOffset(Math.Clamp(selection.Start, 0, text.Length))
            != text.GetLineFromOffset(Math.Clamp(selection.End, 0, text.Length));
    }

    private bool OnAUsage(int caret) => Editor.UsageHighlights.Any(u => u.Range.Start <= caret && caret <= u.Range.End);

    private void ClearUsageHighlights()
    {
        if (Editor.UsageHighlights.Count > 0 && !Editor.UsagesKept)
        {
            Editor.SetUsageHighlights([]);
        }
    }

    private void StopUsageAsk()
    {
        usagesRest?.Stop();
        usageAsking?.Cancel();
        usageAsking = null;
        CancelExplicitHighlightAsk();
    }

    /// <summary>Gives up an explicit Highlight Usages ask still in flight (its owner disposes its source).</summary>
    private void CancelExplicitHighlightAsk() => explicitHighlightAsk?.Cancel();

    /// <summary>Waits for the caret to rest on a name whose file's server is already running; none is started
    /// for a casual move, and the server's coming up asks again (see <see cref="UsagesWhenServerChanged"/>).</summary>
    private void AskUsageOnceRested()
    {
        if (SourcePath is not { } path || Language(path) is null || RunningServerFor(path) is null
            || Editor.Selections.HasMultiple || !Editor.Selections.Primary.IsEmpty
            || NameAt(Editor.Document.Snapshot, Editor.Selections.Primary) is null)
        {
            return;
        }
        usagesRest?.Restart();
    }

    /// <summary>Asks the running server for the uses of the name the caret rests on and lights them, reads and
    /// writes apart, until the caret moves off them or the text changes.</summary>
    private async Task AskCaretUsagesAsync()
    {
        if (Editor.UsagesKept || inlineRename is not null || Editor.Selections.HasMultiple
            || SourcePath is not { } path || Language(path) is null || RunningServerFor(path) is null
            || !Editor.IsVisible)
        {
            return;
        }
        Selection primary = Editor.Selections.Primary;
        if (!primary.IsEmpty && SpansLines(primary))
        {
            return;
        }
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        if (NameAt(snapshot, primary) is not { } name)
        {
            return;
        }
        usageAsking?.Cancel();
        CancellationTokenSource asking = usageAsking =
            CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        TextPosition at = snapshot.GetPosition(name.Start + name.Length / 2);
        try
        {
            IReadOnlyList<JvmDocumentHighlight> found =
                await LanguageSession.DocumentHighlightsAsync(path, at.Line, at.Column, asking.Token);
            if (asking.IsCancellationRequested || Editor.UsagesKept || inlineRename is not null
                || SourcePath != path || !Shows(editor, document)
                || !ReferenceEquals(document.Snapshot, snapshot) || Editor.Selections.HasMultiple
                || NameAt(document.Snapshot, Editor.Selections.Primary) is not { } rested || rested != name)
            {
                return;
            }
            Editor.SetUsageHighlights(ToUsageHighlights(snapshot, name, found));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or InvalidDataException)
        {
            // The uses shown stay cleared; the next rest asks again.
        }
        finally
        {
            if (ReferenceEquals(usageAsking, asking))
            {
                usageAsking = null;
            }
            asking.Dispose();
        }
    }

    /// <summary>Highlight Usages in File: the uses of the name at the caret, kept until Escape or the action is
    /// run again on one of them, which takes them away. The server is started where its folder has one to start.</summary>
    public async Task HighlightUsagesInFileAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return;
        }
        if (Language(path) is null)
        {
            StatusText = "No usages found in this file";
            return;
        }
        int caret = Editor.Selections.Primary.Caret;
        if (Editor.UsagesKept && OnAUsage(caret))
        {
            CancelExplicitHighlightAsk();
            Editor.SetUsageHighlights([]);
            StatusText = "Cleared usage highlights";
            return;
        }
        StopUsageAsk();
        if (!SemanticAvailable())
        {
            StatusText = "Usages are highlighted once the folder is trusted and its project read";
            return;
        }
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        if (NameAt(snapshot, Editor.Selections.Primary) is not { } name)
        {
            StatusText = "No usages found in this file";
            return;
        }
        TextPosition at = snapshot.GetPosition(name.Start + name.Length / 2);
        CancellationTokenSource asking = explicitHighlightAsk =
            CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        try
        {
            IReadOnlyList<JvmDocumentHighlight> found =
                await LanguageSession.DocumentHighlightsAsync(path, at.Line, at.Column, asking.Token);
            if (asking.IsCancellationRequested || !ReferenceEquals(explicitHighlightAsk, asking)
                || SourcePath != path || !Shows(editor, document)
                || !ReferenceEquals(document.Snapshot, snapshot))
            {
                return;
            }
            List<UsageHighlight> uses = ToUsageHighlights(snapshot, name, found);
            if (uses.Count == 0)
            {
                Editor.SetUsageHighlights([]);
                StatusText = "No usages found in this file";
                return;
            }
            Editor.SetUsageHighlights(uses, keep: true);
            StatusText = $"{Plural.Of(uses.Count, "usage")} highlighted";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or InvalidDataException)
        {
            if (ReferenceEquals(explicitHighlightAsk, asking) && !asking.IsCancellationRequested)
            {
                StatusText = NotYet(error) ?? "No usages found in this file";
            }
        }
        finally
        {
            if (ReferenceEquals(explicitHighlightAsk, asking))
            {
                explicitHighlightAsk = null;
            }
            asking.Dispose();
        }
    }

    /// <summary>The server's highlights that read as <paramref name="name"/> does, each once, writes apart from reads.</summary>
    private static List<UsageHighlight> ToUsageHighlights(TextSnapshot snapshot, TextRange name, IReadOnlyList<JvmDocumentHighlight> found)
    {
        string written = snapshot.GetText(name);
        List<UsageHighlight> uses = [];
        foreach (JvmDocumentHighlight highlight in found)
        {
            int start = snapshot.GetOffset(new TextPosition(highlight.StartLine, highlight.StartColumn));
            int end = snapshot.GetOffset(new TextPosition(highlight.EndLine, highlight.EndColumn));
            if (end <= start || end > snapshot.Length)
            {
                continue;
            }
            TextRange range = TextRange.FromBounds(start, end);
            if (snapshot.GetText(range) == written && !uses.Any(u => u.Range == range))
            {
                uses.Add(new UsageHighlight(range, highlight.IsWrite));
            }
        }
        return uses;
    }

    /// <summary>Steps to the next usage after the caret, or the previous before it, wrapping at either end of
    /// the file, and says which of them it lands on; false where none is highlighted.</summary>
    public bool StepToUsage(bool forward)
    {
        IReadOnlyList<UsageHighlight> uses = Editor.UsageHighlights;
        if (uses.Count == 0)
        {
            return false;
        }
        int caret = Editor.Selections.Primary.Caret;
        int index;
        if (forward)
        {
            index = 0;
            while (index < uses.Count && uses[index].Range.Start <= caret)
            {
                index++;
            }
            if (index == uses.Count)
            {
                index = 0;
            }
        }
        else
        {
            index = uses.Count - 1;
            while (index >= 0 && uses[index].Range.Start >= caret)
            {
                index--;
            }
            if (index < 0)
            {
                index = uses.Count - 1;
            }
        }
        Editor.Selections = SelectionSet.Single(uses[index].Range.Start);
        StatusText = $"Usage {index + 1} of {uses.Count}";
        return true;
    }

    /// <summary>Whether Find Next or Find Previous steps through kept usage highlights here: they are kept,
    /// the find bar is shut, and the keys are the editor's, not a filter's, console's or diff's.</summary>
    private bool StepThroughPinnedUsages(ActionContext context, bool forward) =>
        Editor.UsagesKept && !FindBar.IsVisible && FilterOf(context) is null && ConsoleFind(context) is null
        && DiffFind(context) is null && Editor.UsageHighlights.Count > 0 && StepToUsage(forward);

    /// <summary>Runs Show Usages at the active editor caret: the usages of the name there (its declaration
    /// not counted) in a popup at the caret, or the status bar saying there are none.</summary>
    public async Task<ShowUsagesPopup?> ShowUsagesAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return null;
        }
        TextSnapshot snapshot = Editor.Document.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        string name = SymbolWordAt(snapshot, offset) ?? string.Empty;
        return await ShowUsagesAtAsync(path, Editor.CaretPosition, name, offset, expectedCaret: offset);
    }

    /// <summary>Show Usages for the symbol at <paramref name="at"/> in <paramref name="path"/> (a signpost's
    /// declaration, or the caret's name): its usages without its declaration in a popup anchored at
    /// <paramref name="anchorOffset"/> in the file shown; null, with the status bar saying so, where there
    /// are none. Where <paramref name="expectedCaret"/> is given the caret must still stand there.</summary>
    public async Task<ShowUsagesPopup?> ShowUsagesAtAsync(string path, TextPosition at, string name, int anchorOffset, int? expectedCaret = null)
    {
        long generation = WorkspaceGeneration;
        CodeEditor editor = Editor;
        TextDocument text = editor.Document;
        TextSnapshot snapshot = text.Snapshot;
        bool StillSame() => WorkspaceGeneration == generation && SourcePath == path && Shows(editor, text)
            && ReferenceEquals(text.Snapshot, snapshot)
            && (expectedCaret is null || Editor.Selections.Primary.Caret == expectedCaret.Value);

        (bool answered, IReadOnlyList<JvmLocation>? found) = await AnsweredAsync(ReferencesExcludingDeclarationAsync(path, at, semanticLifetime.Token), StillSame);
        if (!answered || !StillSame())
        {
            return null;
        }
        if (found is null)
        {
            StatusText = Language(path) is null ? $"Show Usages needs a Java or Kotlin file"
                : SemanticAvailable() ? $"No usages of '{name}' found"
                : "Usages are shown once the folder is trusted and its project read";
            return null;
        }
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> resolved = await ResolveLocationsForUiAsync(found, semanticLifetime.Token);
        if (!StillSame())
        {
            return null;
        }
        List<SearchMatch> matches = await ToSearchMatchesAsync(resolved, semanticLifetime.Token);
        if (!StillSame() || matches.Count == 0)
        {
            if (StillSame())
            {
                StatusText = $"No usages of '{name}' found";
            }
            return null;
        }
        // Two files of one name disambiguate by their folder; a lone file stands by its name.
        bool sharedNames = matches.Select(m => Path.GetFileName(m.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            != matches.Select(m => m.Path).Distinct(PathNames.Comparer).Count();
        List<ShowUsageRow> rows = [.. matches.Select(match => new ShowUsageRow(match.Path, match.Line, match.Column, match.Length,
            match.LineText.Trim(), sharedNames ? FileIndex.Shown(match.Path, Session?.Root) : Path.GetFileName(match.Path)))];
        ShowUsagesPopup popup = new(name, rows);
        Point point = Editor.PointOf(Math.Clamp(anchorOffset, 0, snapshot.Length));
        Point? under = Editor.TranslatePoint(new Point(point.X, point.Y + Editor.LineHeight + 2), this);
        ShowSearch(popup, popup, choice =>
        {
            if (choice is { OpenInFind: true })
            {
                FindTool.ShowUsages($"'{name}'", matches, Session?.Root);
                ToolDock.Show(ToolWindowIds.Find);
                StatusText = $"Found {Plural.Of(matches.Count, "usage")} of '{name}'";
            }
            else if (choice?.Row is { } row)
            {
                NavigateTo(row.Path, new TextPosition(row.Line, row.Column));
            }
            else if (Editor.IsVisible)
            {
                Editor.Focus();
            }
        }, under);
        return popup;
    }

    /// <summary>Runs Find Usages at the active editor caret and shows the results in the Find tool window.
    /// A usage counted here is a place the declaration is not: references are asked for without it and any
    /// place still given for it removed, as Show Usages and the signposts count.</summary>
    public async Task FindUsagesAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        long generation = WorkspaceGeneration;
        CodeEditor editor = Editor;
        TextDocument text = editor.Document;
        TextSnapshot snapshot = text.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        string symbolLabel = SymbolWordAt(snapshot, offset) ?? $"{Path.GetFileName(path)}:{at.Line + 1}:{at.Column + 1}";
        bool StillSame() => WorkspaceGeneration == generation && SourcePath == path && Shows(editor, text)
            && ReferenceEquals(text.Snapshot, snapshot) && Editor.Selections.Primary.Caret == offset;

        (bool answered, IReadOnlyList<JvmLocation>? found) = await AnsweredAsync(ReferencesExcludingDeclarationAsync(path, at, semanticLifetime.Token), StillSame);
        if (!answered || !StillSame())
        {
            return;
        }
        if (found is null)
        {
            StatusText = Language(path) is null ? $"Nothing to find: {Path.GetFileName(path)} has no usages Wayfarer can find"
                : SemanticAvailable() ? "No usages found at the caret"
                : "Usages are found once the folder is trusted and its project read";
            return;
        }
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> resolved = await ResolveLocationsForUiAsync(found, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        List<SearchMatch> rows = await ToSearchMatchesAsync(resolved, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        FindTool.ShowUsages($"'{symbolLabel}'", rows, Session?.Root);
        ToolDock.Show(ToolWindowIds.Find);
        StatusText = rows.Count == 0
            ? $"No usages found for '{symbolLabel}'"
            : $"Found {Plural.Of(rows.Count, "usage")} of '{symbolLabel}'";
    }

    /// <summary>Runs Go to Implementation at the active editor caret, jumping directly when there is one target or
    /// showing all implementations in the Find tool window when there are several.</summary>
    public async Task GoToImplementationAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        TextSnapshot snapshot = Editor.Document.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        string symbolLabel = SymbolWordAt(snapshot, offset) ?? $"{Path.GetFileName(path)}:{at.Line + 1}:{at.Column + 1}";
        await GoToImplementationAtAsync(path, at, symbolLabel, expectedCaret: offset);
    }

    /// <summary>Go to Implementation for the symbol at <paramref name="at"/> in <paramref name="path"/> (the
    /// caret's, or a signpost's declaration): jumping straight there with one target, or listing them in
    /// the Find tool window with several. Where <paramref name="expectedCaret"/> is given the caret must
    /// still stand there.</summary>
    public Task GoToImplementationAtAsync(string path, TextPosition at, string symbolLabel, int? expectedCaret = null) =>
        GoToPlacesAsync(path, expectedCaret, new PlacesSought(
            cancel => ImplementationsAsync(path, at, cancel),
            ResolveLocationsForUiAsync,
            () => Language(path) is null ? $"Nothing to go to: {Path.GetFileName(path)} has no implementations Wayfarer can find"
                : SemanticAvailable() ? "No implementations found at the caret"
                : "Implementations are found once the folder is trusted and its project read",
            () => "No implementations found at the caret",
            $"implementations of '{symbolLabel}'",
            count => $"Found {Plural.Of(count, "implementation")} of '{symbolLabel}'"));

    /// <summary>What a go-to of several places asks and says (<see cref="GoToPlacesAsync"/>): <see cref="Find"/> the places
    /// as the server gives them (null where it cannot be asked), <see cref="Resolve"/> them to files on disk, and the words:
    /// <see cref="NoneFound"/> where the server found none, <see cref="NoneResolved"/> where none was in a file to open, the
    /// Find window's title for several and the status line's count of them.</summary>
    private sealed record PlacesSought(
        Func<CancellationToken, Task<IReadOnlyList<JvmLocation>?>> Find,
        Func<IReadOnlyList<JvmLocation>, CancellationToken, Task<List<(string Path, TextPosition At, int EndLine, int EndColumn)>>> Resolve,
        Func<string> NoneFound,
        Func<string> NoneResolved,
        string Listed,
        Func<int, string> Found);

    /// <summary>Goes to the places <paramref name="sought"/> finds from a file: straight there with one, else each listed in
    /// the Find tool window and the first gone to; the status line says when there are none. An answer that comes once the
    /// file, its text, the folder or (where <paramref name="expectedCaret"/> is given) the caret has changed is dropped.</summary>
    private async Task GoToPlacesAsync(string path, int? expectedCaret, PlacesSought sought)
    {
        long generation = WorkspaceGeneration;
        CodeEditor editor = Editor;
        TextDocument text = editor.Document;
        TextSnapshot snapshot = text.Snapshot;
        bool StillSame() => WorkspaceGeneration == generation && SourcePath == path && Shows(editor, text)
            && ReferenceEquals(text.Snapshot, snapshot)
            && (expectedCaret is null || Editor.Selections.Primary.Caret == expectedCaret.Value);

        (bool answered, IReadOnlyList<JvmLocation>? found) = await AnsweredAsync(sought.Find(semanticLifetime.Token), StillSame);
        if (!answered || !StillSame())
        {
            return;
        }
        if (found is null || found.Count == 0)
        {
            StatusText = sought.NoneFound();
            return;
        }
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> resolved = await sought.Resolve(found, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        if (resolved.Count == 0)
        {
            StatusText = sought.NoneResolved();
            return;
        }
        if (resolved.Count == 1)
        {
            NavigateTo(resolved[0].Path, resolved[0].At);
            return;
        }
        List<SearchMatch> rows = await ToSearchMatchesAsync(resolved, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        FindTool.ShowUsages(sought.Listed, rows, Session?.Root);
        ToolDock.Show(ToolWindowIds.Find);
        NavigateTo(resolved[0].Path, resolved[0].At);
        StatusText = sought.Found(resolved.Count);
    }

    private async Task<IReadOnlyList<JvmLocation>?> ReferencesAsync(string path, TextPosition at, bool includeDeclaration, CancellationToken cancel)
    {
        if (Language(path) is null || !SemanticAvailable())
        {
            return null;
        }
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!client.HasReferences)
            {
                return null;
            }
            return await LanguageSession.ReferencesAsync(path, at.Line, at.Column, includeDeclaration, cancel);
        }
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A symbol's usages without its declaration: references asked for with
    /// <c>includeDeclaration: false</c>, and any place still given for the declaration itself (where a
    /// server includes it anyway) removed against what the server says its definition is. Shared by
    /// Show Usages, Find Usages and the signposts' counts, so they agree. Null where usages cannot be
    /// asked for here.</summary>
    private async Task<IReadOnlyList<JvmLocation>?> ReferencesExcludingDeclarationAsync(string path, TextPosition at, CancellationToken cancel)
    {
        IReadOnlyList<JvmLocation>? references = await ReferencesAsync(path, at, includeDeclaration: false, cancel);
        if (references is null)
        {
            return null;
        }
        IReadOnlyList<JvmLocation> definitions = [];
        try
        {
            definitions = await LanguageSession.DefinitionsAsync(path, at.Line, at.Column, cancel);
        }
        // Without them the declaration would be counted as a usage.
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException or OperationCanceledException)
        {
            if (cancel.IsCancellationRequested)
            {
                throw;
            }
            // No definition answer: what the server left out on includeDeclaration: false stands.
        }
        return JvmNavigation.ExcludeDeclaration(references, definitions, LiveLineTextAt);
    }

    private async Task<IReadOnlyList<JvmLocation>?> ImplementationsAsync(string path, TextPosition at, CancellationToken cancel)
    {
        if (Language(path) is null || !SemanticAvailable())
        {
            return null;
        }
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!client.HasImplementation)
            {
                return null;
            }
            return await LanguageSession.ImplementationsAsync(path, at.Line, at.Column, cancel);
        }
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    private async Task<List<(string Path, TextPosition At, int EndLine, int EndColumn)>> ResolveLocationsForUiAsync(IReadOnlyList<JvmLocation> locations, CancellationToken cancel)
    {
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> targets = [];
        HashSet<(string, int, int, int, int)> seen = [];
        foreach (JvmLocation loc in locations)
        {
            string? local = loc.LocalPath is { } onDisk && File.Exists(onDisk) ? onDisk
                : loc.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase) && LanguageSession.Running("java") is { } javaClient
                    ? await LanguageSession.MaterializeJdtClassAsync(javaClient, loc.Uri, cancel)
                    : null;
            // A place given twice is resolved and counted once, as the Find window lists it once.
            if (local is not null && seen.Add((PathNames.Canonical(local), loc.Line, loc.Column, loc.EndLine, loc.EndColumn)))
            {
                targets.Add((local, new TextPosition(loc.Line, loc.Column), loc.EndLine, loc.EndColumn));
            }
        }
        return targets;
    }

    private async Task<List<SearchMatch>> ToSearchMatchesAsync(IReadOnlyList<(string Path, TextPosition At, int EndLine, int EndColumn)> locations, CancellationToken cancel)
    {
        Dictionary<string, string[]> cache = new(PathNames.Comparer);
        List<SearchMatch> rows = [];
        foreach ((string local, TextPosition at, int endLine, int endCol) in locations)
        {
            if (!File.Exists(local))
            {
                continue;
            }
            if (!cache.TryGetValue(local, out string[]? lines))
            {
                string content = OpenText(local)?.ToString() ?? await File.ReadAllTextAsync(local, cancel);
                lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                cache[local] = lines;
            }
            string lineText = at.Line >= 0 && at.Line < lines.Length ? lines[at.Line] : string.Empty;
            int length = endLine == at.Line && endCol > at.Column ? endCol - at.Column : 1;
            rows.Add(new SearchMatch(local, at.Line, at.Column, length, lineText));
        }
        // Once each, as the Find window lists them: the count said here counts what its rows show.
        return [.. SearchLine.Deduped(rows)];
    }

    private static string? SymbolWordAt(TextSnapshot text, int offset)
    {
        if (text.Length == 0)
        {
            return null;
        }
        int pos = Math.Clamp(offset, 0, text.Length);
        if (pos == text.Length || (!char.IsLetterOrDigit(text[pos]) && text[pos] != '_'))
        {
            if (pos > 0 && (char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_'))
            {
                pos--;
            }
            else
            {
                return null;
            }
        }
        int start = pos;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
        {
            start--;
        }
        int end = pos + 1;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }
        return end > start ? text.GetText(start, end - start) : null;
    }
}

/// <summary>One normalized hierarchy entry returned by <see cref="EditorWindow.HierarchyForAgentAsync"/>.</summary>
public sealed record AgentHierarchyNode(string Name, string Kind, string? Container, string Path, TextPosition At);
