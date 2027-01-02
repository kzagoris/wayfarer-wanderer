using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Getting about the code, as Passenger's Navigator does it: Find Action, Search Everywhere (types, then files,
/// then members), Go to File, Go to Symbol (the language servers' workspace symbols), Go to Line:Column, File Structure
/// (the file's document symbols), Recent Files, and Back and Forward over the places a navigation or a switch of file
/// left. Each popup stands over the window, one at a time, the keys in its query; Escape or a click outside it gives it
/// up and gives the keys back to the editor.</summary>
public sealed partial class EditorWindow
{
    private const string NavigateGroup = "Navigate";

    /// <summary>How many places Back keeps, and how many files Recent Files lists.</summary>
    private const int PlacesKept = 50;

    /// <summary>The layer over the whole window the search popups stand in.</summary>
    private readonly Panel searchLayer = new() { IsVisible = false };

    /// <summary>How far below the window's top a centred popup stands past its tab strip, as the theme draws it: at the
    /// strip's own height (38) a popup stands 64 below the top, as it always has.</summary>
    private const double PopupPastTabs = 26;

    /// <summary>Whether a centred popup's place follows a change of theme while it is open (<see cref="Tokens.Follow"/>).</summary>
    private bool popupFollowsTheme;

    /// <summary>How far below the window's top its centred popups open: under its tabs, as tall as the theme in force
    /// draws them.</summary>
    private double PopupTop() =>
        this.TryFindResource(TokenKeys.TabStripHeight, ActualThemeVariant, out object? found) && found is double strip
            ? PopupPastTabs + strip : 64;

    /// <summary>What a search popup does once it closes, however it closes; null while none is open.</summary>
    private Action? searchClosed;

    /// <summary>Taps of a modifier alone, of which two make a double tap ("shift , shift": Search Everywhere).</summary>
    private readonly KeymapDispatcher taps = new(AppActions.Keymap());

    /// <summary>The files shown, the latest first, and the files edited, the latest first.</summary>
    private readonly List<string> recentFiles = [];
    private readonly List<string> editedFiles = [];

    /// <summary>Where the caret was left in each file shown before, which a file opened again from a list goes back to.</summary>
    private readonly Dictionary<string, int> leftCarets = new(PathNames.Comparer);

    /// <summary>The actions run lately, the latest first, which Find Action lists before the rest.</summary>
    private readonly List<string> recentActions = [];

    /// <summary>Whether Back, Forward or Last/Next Edit Location is showing a file, which keeps the place it
    /// leaves itself.</summary>
    private bool steppingPlaces;

    /// <summary>The search popup open over the window, if any.</summary>
    public Control? SearchShown => searchLayer.IsVisible ? searchLayer.Children.FirstOrDefault() : null;

    /// <summary>The cards and lists over one split's editor, each made as it first shows there, and what lights the places of a
    /// word chosen in it. They go with the editor.</summary>
    private sealed class EditorCards
    {
        public HintCard? Hint { get; set; }

        public ValueCard? Value { get; set; }

        public QuickDocCard? Documentation { get; set; }

        public CompletionPopup? Completion { get; set; }

        /// <summary>The chosen suggestion's documentation, beside the list.</summary>
        public QuickDocCard? CompletionDocumentation { get; set; }

        public ParameterInfoCard? Parameters { get; set; }

        /// <summary>A word chosen in the editor (a double click's), its other places lit.</summary>
        public WordPlaces? Places { get; set; }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CodeEditor, EditorCards> editorCards = new();

    /// <summary>The cards over the editor worked in.</summary>
    private EditorCards Cards => editorCards.GetOrCreateValue(Editor);

    /// <summary>The files Recent Files lists, the latest first: for tests.</summary>
    public IReadOnlyList<string> RecentFiles => recentFiles;

    private void AddNavigation()
    {
        splits.ForEachEditor(editor =>
        {
            editorCards.GetOrCreateValue(editor).Places = new WordPlaces(editor);
            editor.Jumped += (_, from) => Jumped(editor, from);
        });
        AddNavigate(AppActions.Back, "Back", _ => StepPlaces(-1), _ => history.CanBack ? null : "No place to go back to");
        AddNavigate(AppActions.Forward, "Forward", _ => StepPlaces(1), _ => history.CanForward ? null : "No place to go forward to");
        AddNavigate(AppActions.LastEditLocation, "Last Edit Location", _ => StepEdit(-1), _ => history.CanLastEditFrom(Here()) ? null : "No earlier edit location");
        AddNavigate(AppActions.NextEditLocation, "Next Edit Location", _ => StepEdit(1), _ => history.CanNextEditFrom(Here()) ? null : "No later edit location");
        AddNavigate(AppActions.GoToEverything, "Search Everywhere", _ => ShowSearchEverywhere(), NeedsFolder, ["Go to Everything"]);
        AddNavigate(AppActions.GoToFile, "Go to File…", _ => IdeErrors.Observe(ShowGoToFileAsync()), NeedsFolder);
        AddNavigate(AppActions.GoToSymbol, "Go to Symbol…", _ => ShowGoToSymbol(), NeedsFolder, ["Go to Class"]);
        AddNavigate(AppActions.GoToLine, "Go to Line:Column…", _ => ShowGoToLine(), _ => SourcePath is null ? "No file is open" : null);
        AddNavigate(AppActions.FileStructure, "File Structure", _ => ShowFileStructure(), WhyNoStructure);
        AddNavigate(AppActions.RecentFiles, "Recent Files", _ => ShowRecentFiles(), _ => null);
        AddNavigate(AppActions.RecentChangedFiles, "Recently Changed Files", _ => ShowRecentFiles(editedOnly: true), _ => null);
        AddRecentLocations();
        Actions.Registry.Running += (_, run) =>
        {
            if (run.Action.Id != AppActions.FindAction)
            {
                Keep(recentActions, run.Action.Id, 10);
            }
        };

        searchLayer.Children.Clear();
        AddHandler(PointerPressedEvent, DismissSearchOutside, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, HearTaps, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, HearTapEnd, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A click, the keys moving elsewhere or the window left between two taps ends the double tap begun, as upstream's
        // IdeKeys has it.
        AddHandler(PointerPressedEvent, (_, _) => taps.Reset(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => taps.Reset(), RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => taps.Reset();

        void AddNavigate(string id, string title, Action<ActionContext> run, Func<ActionContext, string?> whyNot, IReadOnlyList<string>? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, NavigateGroup, run) { WhyNot = whyNot, Words = words ?? [] });

        string? NeedsFolder(ActionContext _) => Session is null ? Refusals.NoFolder : null;
    }

    // The popups' host.

    /// <summary>A popup over the window in place of any open, the keys in it, and what it answers handed on once it has
    /// closed (null when given up: Escape or a click outside); at the top of the window, or with its corner at a point of it
    /// (a navigation bar's list under its part), kept inside.</summary>
    private void ShowSearch<T>(Control popup, IAnswers<T> answers, Action<T> done, Point? under = null)
    {
        CloseSearch(focusEditor: false);
        popup.VerticalAlignment = VerticalAlignment.Top;
        if (under is { } at)
        {
            popup.HorizontalAlignment = HorizontalAlignment.Left;
            double width = double.IsNaN(popup.Width) ? 0 : popup.Width;
            popup.Margin = new Thickness(Math.Max(16, Math.Min(at.X, Bounds.Width - width - 16)), Math.Max(16, at.Y), 16, 16);
        }
        else
        {
            popup.HorizontalAlignment = HorizontalAlignment.Center;
            popup.Margin = new Thickness(16, PopupTop(), 16, 16);
            if (!popupFollowsTheme)
            {
                popupFollowsTheme = true;
                // Another theme's tabs stand otherwise, and a popup open under them follows, never standing lower for it.
                Tokens.Follow(this, () =>
                {
                    if (SearchShown is { } open && open.HorizontalAlignment == HorizontalAlignment.Center)
                    {
                        open.Margin = new Thickness(16, PopupTop(), 16, 16);
                    }
                });
            }
        }
        popup.MaxWidth = Math.Max(240, Bounds.Width - 32);
        PopupFrame.HoldKeys(popup);
        searchLayer.Children.Clear();
        searchLayer.Children.Add(popup);
        searchLayer.IsVisible = true;
        T? answer = default;
        bool answered = false;
        searchClosed = () =>
        {
            if (answered)
            {
                done(answer!);
            }
        };
        answers.Done += (_, given) =>
        {
            if (!ReferenceEquals(SearchShown, popup))
            {
                return;
            }
            (answer, answered) = (given, true);
            CloseSearch(focusEditor: true);
        };
    }

    /// <summary>The popup open closed, its answer handed on, the keys back with the editor where it shows.</summary>
    private void CloseSearch(bool focusEditor)
    {
        if (!searchLayer.IsVisible)
        {
            return;
        }
        bool listedFixes = QuickFixesShown is not null;
        // Kept until the next is shown, hidden, so what held it reads as gone.
        searchLayer.IsVisible = false;
        Action? closed = searchClosed;
        searchClosed = null;
        if (focusEditor && Editor.IsVisible)
        {
            Editor.Focus();
        }
        closed?.Invoke();
        if (listedFixes)
        {
            LightBulbListEnded();
        }
    }

    /// <summary>A press outside the open popup gives it up, as a light dismiss does.</summary>
    private void DismissSearchOutside(object? sender, PointerPressedEventArgs e)
    {
        if (SearchShown is { } shown && (e.Source as Visual)?.FindAncestorOfType<Control>(includeSelf: true) is { } at
            && !ReferenceEquals(at, shown) && !shown.IsVisualAncestorOf(at))
        {
            CloseSearch(focusEditor: true);
        }
    }

    /// <summary>A modifier let go: the second of a double tap (pressed alone twice in quick succession) runs what the keymap
    /// gives it, as it is let go, so a modifier tapped and then held for a shortcut runs nothing.</summary>
    private void HearTapEnd(object? sender, KeyEventArgs e)
    {
        if (taps.Release(e) is { } action && FirstStart is null && Actions.Registry[action] is not null)
        {
            e.Handled = true;
            RunFromMenu(action);
        }
    }

    /// <summary>A key pressed, which the double taps hear: any but a modifier ends one begun.</summary>
    private void HearTaps(object? sender, KeyEventArgs e)
    {
        if (FirstStart is not null)
        {
            return;
        }
        taps.Keymap = keys;
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
        {
            taps.Heard(e);
            return;
        }
        taps.Press(e, out _, out _);
    }

    // Find Action.

    /// <summary>Find Action: every action by name, the recently run first, greyed where it cannot run where the keys were.</summary>
    public ActionPopup ShowFindAction(string? query = null)
    {
        ActionContext context = Actions.Registry.Context();
        ActionPopup popup = new(Actions.Registry, context, recentActions, query);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                RunFromMenu(chosen.Id, context);
            }
        });
        return popup;
    }

    // Go to File and Search Everywhere.

    /// <summary>The folder's files, read now off the window's thread.</summary>
    private Task<FileIndex> IndexAsync(string root) => BackgroundWork.Run(() => FileIndex.Of(root));

    /// <summary>The recent files but the one shown.</summary>
    private List<string> RecentButShown() => [.. recentFiles.Where(p => SourcePath is null || !PathNames.Same(p, SourcePath)).Where(File.Exists)];

    /// <summary>Go to File: the folder's files by name, the recent ones before anything is typed.</summary>
    public async Task<GoToFilePopup?> ShowGoToFileAsync()
    {
        if (Session is not { } session)
        {
            return null;
        }
        string? word = SelectedWord();
        FileIndex index = await IndexAsync(session.Root);
        if (Session != session)
        {
            return null;
        }
        GoToFilePopup popup = new(index, RecentButShown(), word);
        ShowSearch(popup, popup, hit =>
        {
            if (hit is not null)
            {
                GoToFile(hit.FullPath, popup.At);
            }
        });
        return popup;
    }

    /// <summary>Search Everywhere: types first, then files, then members; the recent files before anything is typed.</summary>
    public SymbolPopup? ShowSearchEverywhere()
    {
        if (Session is not { } session)
        {
            return null;
        }
        Task<FileIndex> index = IndexAsync(session.Root);
        return ShowSymbols("Search Everywhere", "A class, member or file", async (query, leavesOut, cancel) =>
        {
            if (query.Trim().Length == 0)
            {
                return [.. RecentButShown().Select(p => FileRow(p, FileIndex.Shown(p, session.Root), null))];
            }
            (string named, TextPosition? at) = GoToFilePopup.PlaceIn(query);
            IReadOnlyList<SymbolRow> symbols = [];
            string? why = null;
            try
            {
                symbols = await WorkspaceSymbolsAsync(named, cancel, leavesOut);
            }
            catch (SearchFailed failed)
            {
                // The files still match without a server.
                why = failed.Message;
            }
            FileIndex files = await index;
            List<SymbolRow> found = [.. symbols.Where(r => r.IsType), .. files.Search(named, 20).Select(p => FileRow(Path.Combine(files.Root, p), p, at)), .. symbols.Where(r => !r.IsType)];
            return found.Count == 0 && why is not null ? throw new SearchFailed($"Nothing matches among the files; {why}") : found;
        });
    }

    private static SymbolRow FileRow(string path, string shown, TextPosition? at) =>
        new(Path.GetFileName(shown), null, Path.GetDirectoryName(shown), SymbolKind.File, path, at ?? new TextPosition(0, 0)) { };

    // Go to Symbol and the language servers' symbols.

    /// <summary>Go to Symbol: the project's classes and members by name or CamelHumps, as the language servers find them.</summary>
    public SymbolPopup? ShowGoToSymbol() =>
        Session is null ? null : ShowSymbols("Go to Symbol", "A class or member, by name or CamelHumps", (query, leavesOut, cancel) => WorkspaceSymbolsAsync(query, cancel, leavesOut));

    /// <param name="search">Finds the rows, and says what they leave out, which stands under them: the status bar's next message takes the place of what it says there.</param>
    private SymbolPopup ShowSymbols(string title, string placeholder, Func<string, Action<string>, CancellationToken, Task<IReadOnlyList<SymbolRow>>> search)
    {
        string? missing = null;
        SymbolPopup popup = new(title, placeholder, (query, cancel) =>
        {
            missing = null;
            return search(query, why => missing = why, cancel);
        }, SelectedWord(), missing: () => missing);
        ShowSearch(popup, popup, row =>
        {
            if (row is null)
            {
                return;
            }
            if (row.Kind == SymbolKind.File && row.Position == default)
            {
                GoToFile(row.Path, null);
            }
            else
            {
                NavigateTo(row.Path, row.Position);
            }
        });
        return popup;
    }

    /// <summary>The project's classes and members a query names, from every language server running, the project's own
    /// files' first; none for an empty query. Fails, saying why, where no server can answer. <paramref name="leavesOut"/> is told why
    /// Kotlin's are not among them.</summary>
    private async Task<IReadOnlyList<SymbolRow>> WorkspaceSymbolsAsync(string query, CancellationToken cancel, Action<string>? leavesOut = null)
    {
        if (query.Trim().Length == 0)
        {
            return [];
        }
        if (Session is not { } session)
        {
            throw new SearchFailed(Refusals.NoFolder);
        }
        if (!session.IsTrusted)
        {
            throw new SearchFailed("Symbols are found once the folder is trusted");
        }
        // Whoever asked may have files to show all the same: that symbols of Kotlin are missing is said beside them.
        void SayUnread(string words)
        {
            if (Session != session || cancel.IsCancellationRequested) return;
            StatusText = words;
            leavesOut?.Invoke(words);
        }
        List<JvmLanguageClient> clients = [.. languageClients.Values.Where(c => !c.HasExited)];
        if (clients.Count == 0)
        {
            if (kotlinWithoutModel is { } none) SayUnread(none.Why.Message);
            throw new SearchFailed(kotlinWithoutModel is { } unstarted ? unstarted.Why.Message : session.Snapshot is null ? session.WhyNoBuild ?? "Symbols are found once the project is read" : "No language server is running yet");
        }
        List<SymbolRow> rows = [];
        // One that has no model to start with is not among them, and its files hold symbols all the same.
        string? failed = null, unread = kotlinWithoutModel?.Why.Message;
        foreach (JvmLanguageClient client in clients)
        {
            try
            {
                JsonElement answer = await client.OwnSymbolsAsync(query.Trim(), cancel);
                rows.AddRange(WorkspaceSymbols(answer, session.Root));
            }
            catch (KotlinAnswerNotCurrentException none) { unread = none.Message; }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failed = $"the language server could not search: {error.Message}";
            }
        }
        if (unread is not null)
        {
            SayUnread(unread);
            if (rows.Count == 0) throw new SearchFailed(unread);
        }
        if (rows.Count == 0 && failed is not null)
        {
            throw new SearchFailed(char.ToUpperInvariant(failed[0]) + failed[1..]);
        }
        return [.. rows
            .OrderBy(r => PathNames.IsUnder(r.Path, session.Root) ? 0 : 1)
            .ThenBy(r => FuzzyMatch.Label(query.Trim(), r.Name) is { } score ? -score : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(200)];
    }

    /// <summary>A workspace/symbol answer's symbols in files on disk (a library's class inside a jar has none to open), as
    /// rows: "name", its container, "path:line".</summary>
    public static IEnumerable<SymbolRow> WorkspaceSymbols(JsonElement answer, string? root)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }
        foreach (JsonElement symbol in answer.EnumerateArray())
        {
            if (!symbol.TryGetProperty("location", out JsonElement location) || !location.TryGetProperty("uri", out JsonElement uri)
                || ServerAddress.PathOf(uri.GetString()) is not { } path)
            {
                continue;
            }
            TextPosition at = location.TryGetProperty("range", out JsonElement range) ? PositionOf(range.GetProperty("start")) : new TextPosition(0, 0);
            string? container = symbol.TryGetProperty("containerName", out JsonElement held) && held.GetString() is { Length: > 0 } c ? c : null;
            yield return new SymbolRow(symbol.GetProperty("name").GetString() ?? "", container, $"{FileIndex.Shown(path, root)}:{at.Line + 1}",
                KindOf(symbol), path, at);
        }
    }

    private static TextPosition PositionOf(JsonElement position) =>
        new(position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32());

    private static SymbolKind KindOf(JsonElement symbol) =>
        symbol.TryGetProperty("kind", out JsonElement kind) && kind.TryGetInt32(out int number) && Enum.IsDefined(typeof(SymbolKind), number) ? (SymbolKind)number : SymbolKind.Object;

    // File Structure.

    private string? WhyNoStructure(ActionContext _) =>
        SourcePath is not { } path ? "No file is open"
        : Language(path) is null ? $"{Path.GetFileName(path)} has no outline: only Java and Kotlin files have one"
        : Session is not { IsTrusted: true } session || !HasModelFor(session, Language(path)!) ? "The outline is read once the folder is trusted and its project read"
        : null;

    /// <summary>File Structure: the open file's classes and members, indented, filtered as typed with the containers of
    /// what matches kept, the caret's innermost member chosen as it opens.</summary>
    public SymbolPopup? ShowFileStructure()
    {
        if (SourcePath is not { } path || WhyNoStructure(Actions.Registry.Context()) is { } why)
        {
            StatusText = WhyNoStructure(Actions.Registry.Context());
            return null;
        }
        IReadOnlyList<SymbolRow>? outline = null;
        int caretLine = Editor.CaretPosition.Line;
        SymbolPopup popup = new($"File Structure: {Path.GetFileName(path)}", "Filter by name, CamelHumps too", async (query, cancel) =>
        {
            if (outline is null)
            {
                try
                {
                    JvmLanguageClient client = await LanguageClientAsync(path, cancel);
                    JsonElement answer = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = new Uri(path).AbsoluteUri } }, cancel);
                    outline = DocumentSymbols(answer, path);
                }
                catch (Exception error) when (error is not (OperationCanceledException or SearchFailed))
                {
                    throw new SearchFailed($"The outline could not be read: {error.Message}");
                }
            }
            return FilterOutline(outline, query.Trim());
        }, initial: rows => rows.Select((row, i) => (row, i)).LastOrDefault(r => r.row.Spans(caretLine)).i);
        ShowSearch(popup, popup, row =>
        {
            if (row is not null)
            {
                NavigateTo(row.Path, row.Position);
            }
        });
        return popup;
    }

    /// <summary>A documentSymbol answer as rows in the file's order, each member under its container: the hierarchical
    /// answer's children, or the flat answer's containers.</summary>
    public static IReadOnlyList<SymbolRow> DocumentSymbols(JsonElement answer, string path)
    {
        List<SymbolRow> rows = [];
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return rows;
        }
        foreach (JsonElement symbol in answer.EnumerateArray())
        {
            if (symbol.TryGetProperty("location", out JsonElement location))
            {
                // Flat: each says what it is in, by name.
                TextPosition at = PositionOf(location.GetProperty("range").GetProperty("start"));
                int end = location.GetProperty("range").GetProperty("end").GetProperty("line").GetInt32();
                string? container = symbol.TryGetProperty("containerName", out JsonElement held) && held.GetString() is { Length: > 0 } c ? c : null;
                int depth = container is null ? 0 : rows.LastOrDefault(r => r.Name == container) is { } owner ? owner.Depth + 1 : 1;
                rows.Add(new SymbolRow(symbol.GetProperty("name").GetString() ?? "", null, $"{at.Line + 1}", KindOf(symbol), path, at, depth, end)
                {
                    Start = at,
                    End = PositionOf(location.GetProperty("range").GetProperty("end")),
                });
            }
            else
            {
                Add(symbol, 0);
            }
        }
        return [.. rows.OrderBy(r => r.Position.Line).ThenBy(r => r.Depth)];

        void Add(JsonElement symbol, int depth)
        {
            JsonElement range = symbol.GetProperty("range");
            TextPosition at = PositionOf(symbol.TryGetProperty("selectionRange", out JsonElement named) ? named.GetProperty("start") : range.GetProperty("start"));
            string? detail = symbol.TryGetProperty("detail", out JsonElement d) && d.GetString() is { Length: > 0 } text ? text : null;
            rows.Add(new SymbolRow(symbol.GetProperty("name").GetString() ?? "", detail, $"{at.Line + 1}", KindOf(symbol), path, at, depth,
                range.GetProperty("end").GetProperty("line").GetInt32())
            {
                Start = PositionOf(range.GetProperty("start")),
                End = PositionOf(range.GetProperty("end")),
            });
            if (symbol.TryGetProperty("children", out JsonElement children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement child in children.EnumerateArray())
                {
                    Add(child, depth + 1);
                }
            }
        }
    }

    /// <summary>The rows whose names a filter matches, each with the containers above it, so it reads in its place.</summary>
    public static IReadOnlyList<SymbolRow> FilterOutline(IReadOnlyList<SymbolRow> outline, string query)
    {
        if (query.Length == 0)
        {
            return outline;
        }
        List<SymbolRow> shown = [];
        List<SymbolRow> path = [];
        int pathShown = 0;
        foreach (SymbolRow row in outline)
        {
            while (path.Count > 0 && path[^1].Depth >= row.Depth)
            {
                path.RemoveAt(path.Count - 1);
            }
            pathShown = Math.Min(pathShown, path.Count);
            bool matches = row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || FuzzyMatch.Score(query, row.Name) is not null;
            if (matches)
            {
                shown.AddRange(path.Skip(pathShown));
                shown.Add(row);
            }
            path.Add(row);
            if (matches)
            {
                pathShown = path.Count;
            }
        }
        return shown;
    }

    // Go to Line and Recent Files.

    /// <summary>Go to Line:Column in the file shown.</summary>
    public GoToLinePopup? ShowGoToLine()
    {
        if (SourcePath is null)
        {
            return null;
        }
        GoToLinePopup popup = new(Editor.CaretPosition, Editor.Document.Snapshot.LineCount);
        ShowSearch(popup, popup, position =>
        {
            if (position is { } at && SourcePath is { } path)
            {
                NavigateTo(path, at);
            }
        });
        return popup;
    }

    /// <summary>Recent Files: the files shown last, the latest first, narrowed as a name is typed; a file opens where its
    /// caret was left. Its Show edited only lists the files edited, which Recently Changed Files opens it on.</summary>
    public SymbolPopup ShowRecentFiles(bool editedOnly = false)
    {
        string? root = Session?.Root;
        bool edited = editedOnly;
        SymbolPopup popup = new(editedOnly ? "Recently Changed Files" : "Recent Files", "A file's name", (query, _) =>
        {
            IEnumerable<string> listed = (edited ? editedFiles : recentFiles).Where(p => SourcePath is null || !PathNames.Same(p, SourcePath));
            if (query.Trim().Length > 0)
            {
                listed = listed.Where(p => FuzzyMatch.Score(query.Trim(), Path.GetFileName(p)) is not null);
            }
            return Task.FromResult<IReadOnlyList<SymbolRow>>([.. listed.Select(p => FileRow(p, FileIndex.Shown(p, root), null))]);
        }, option: ("Show edited only", editedOnly));
        popup.OptionChanged += (_, on) => edited = on;
        ShowSearch(popup, popup, row =>
        {
            if (row is not null)
            {
                GoToFile(row.Path, null);
            }
        });
        return popup;
    }

    // Going to places.

    /// <summary>What Go to File and Go to Symbol start from: the editor's selection where it is one word, as a name is; null
    /// for any other, which names no file or symbol.</summary>
    private string? SelectedWord()
    {
        if (!Editor.IsVisible || Editor.Selections.Primary is not { IsEmpty: false } primary)
        {
            return null;
        }
        string selected = Editor.Document.Snapshot.GetText(primary.Start, primary.Length);
        return selected.Length is > 0 and < 80 && selected.All(c => char.IsLetterOrDigit(c) || c == '_') ? selected : null;
    }

    /// <summary>A file opened where a list asked (a line after its name), else where its caret was left.</summary>
    private void GoToFile(string path, TextPosition? at)
    {
        if (at is { } place)
        {
            NavigateTo(path, place);
            return;
        }
        if (!TryOpen(path))
        {
            return;
        }
        if (leftCarets.TryGetValue(Path.GetFullPath(path), out int caret))
        {
            Editor.GoTo(Editor.Document.Snapshot.GetPosition(Math.Min(caret, Editor.Document.Snapshot.Length)));
        }
    }

    /// <summary>Goes to a file and position (a symbol, a line), remembering where it came from for Back.</summary>
    public void NavigateTo(string path, TextPosition position)
    {
        (string Path, int Offset)? from = Here();
        if (!TryOpen(path))
        {
            return;
        }
        if (splits.Active.ShowsTable && ShownTableFile is { } tableFile)
        {
            tableFile.ShowTable(false);
        }
        if (AgentAsks.Beside && ShownFile is { } shown && PathNames.Same(shown.Path, path) && Editor.IsKeyboardFocusWithin)
        {
            return;
        }
        Editor.GoTo(position);
        // A file left is kept by the switch itself; a jump within the file is kept here.
        if (from is { } left && PathNames.Same(left.Path, SourcePath!)
            && Editor.Document.Snapshot.GetLineFromOffset(Math.Min(left.Offset, Editor.Document.Snapshot.Length)) != Editor.CaretPosition.Line)
        {
            history.Left(left.Path, left.Offset);
            RememberPlaceLeft(left.Path, left.Offset);
        }
        if (!AgentAsks.Beside)
        {
            Editor.Focus();
        }
    }

    /// <summary>Opens a file to go to, saying in the status line why one cannot be (a binary file, one gone).</summary>
    private bool TryOpen(string path)
    {
        try
        {
            OpenSource(path);
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            StatusText = $"{Path.GetFileName(path)} could not be opened: {error.Message}";
            return false;
        }
    }

    /// <summary>The caret's place in the file shown.</summary>
    private (string Path, int Offset)? Here() => SourcePath is { } path && Editor.IsVisible ? (path, Editor.Selections.Primary.Caret) : null;

    /// <summary>A file about to be shown in place of another: the place left goes behind for Back and its caret is kept.</summary>
    private void Leaving(string next)
    {
        if (Here() is not { } here || PathNames.Same(here.Path, next))
        {
            return;
        }
        leftCarets[here.Path] = here.Offset;
        RememberPlaceLeft(here.Path, here.Offset);
        if (!steppingPlaces)
        {
            history.Left(here.Path, here.Offset);
        }
    }

    /// <summary>Whether the split worked in came to be so by the press or key now handled, before which the person was at another's
    /// caret, not at its own.</summary>
    private bool splitCame;

    /// <summary>A jump of the caret in the file shown (<see cref="CodeEditor.Jumped"/>: a click far off, a mark of the scrollbar, a
    /// step of Find): the place it left goes behind for Back, but for the caret of a split the same click came to, where the
    /// person wasn't.</summary>
    private void Jumped(CodeEditor editor, int from)
    {
        if (!splitCame && editor == Editor && Here() is { } here)
        {
            LeftBehind(here.Path, Math.Min(from, editor.Document.Snapshot.Length));
        }
    }

    /// <summary>Another split of the file worked in: the caret the person was at is left behind, as a file left for another is, where
    /// what brought them here (a click, once it has placed the caret) put them far from it.</summary>
    private void CameFromSplit((string Path, int Offset)? was)
    {
        splitCame = true;
        bool stepping = steppingPlaces;
        UiThread.Post(() =>
        {
            splitCame = false;
            if (!stepping && was is { } left && Here() is { } here && PathNames.Same(here.Path, left.Path))
            {
                TextSnapshot text = Editor.Document.Snapshot;
                if (Math.Abs(text.GetLineFromOffset(here.Offset) - text.GetLineFromOffset(Math.Min(left.Offset, text.Length))) > CodeEditor.FarLines)
                {
                    LeftBehind(left.Path, Math.Min(left.Offset, text.Length));
                }
            }
        });
    }

    private void LeftBehind(string path, int offset)
    {
        history.Left(path, offset);
        RememberPlaceLeft(path, offset);
    }

    /// <summary>A file shown: first among the recent files, and its edits followed once.</summary>
    private void Visited(string path, TextDocument document, bool opened)
    {
        Keep(recentFiles, path, PlacesKept);
        if (opened)
        {
            document.Changed += (_, change) =>
            {
                foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => ReferenceEquals(g.Editor.Document, document)))
                {
                    editorCards.GetOrCreateValue(group.Editor).Places?.TextChanged();
                }
                string? now = documents.FirstOrDefault(d => ReferenceEquals(d.Value.Document, document)).Key;
                if (now is not null && document.IsModified)
                {
                    Keep(editedFiles, now, PlacesKept);
                }
                // The place edited, for Recent Locations and Last/Next Edit Location: the first edit's start,
                // which the edits after it leave where it was.
                if (now is not null && change.Edits.Count > 0)
                {
                    history.Edited(now, Math.Min(change.Edits[0].Start, change.After.Length), document);
                }
            };
        }
    }

    /// <summary>Back (a step of -1) or Forward (1): the caret goes to the place kept, the one it leaves kept the other way.</summary>
    private void StepPlaces(int step)
    {
        while ((step < 0 ? history.TakeBack() : history.TakeForward()) is { } place)
        {
            if (!documents.ContainsKey(place.Path) && !File.Exists(place.Path))
            {
                continue;
            }
            if (Here() is { } here)
            {
                history.SteppedTo(wasBack: step < 0, new HistoryPlace(here.Path, here.Offset));
            }
            GoToPlace(place);
            return;
        }
    }

    /// <summary>Last (-1) or Next (1) Edit Location: the caret to the edited place before the one it stands on
    /// (or, standing elsewhere, the latest edit), or after the one it stands on, where there is one.</summary>
    private void StepEdit(int step)
    {
        HistoryPlace? place = step < 0 ? history.LastEdit(Here()) : history.NextEdit(Here());
        if (place is null)
        {
            StatusText = step < 0 ? "No earlier edit location" : "No later edit location";
            return;
        }
        if (!documents.ContainsKey(place.Value.Path) && !File.Exists(place.Value.Path))
        {
            StatusText = $"{Path.GetFileName(place.Value.Path)} is not there";
            return;
        }
        GoToPlace(place.Value);
    }

    /// <summary>Goes to a history place (Back, Forward, an edited place), keeping the place left out of the back
    /// stack, as stepping through the history itself does.</summary>
    private void GoToPlace(HistoryPlace place)
    {
        steppingPlaces = true;
        try
        {
            if (!TryOpen(place.Path))
            {
                return;
            }
        }
        finally
        {
            steppingPlaces = false;
        }
        Editor.GoTo(Editor.Document.Snapshot.GetPosition(Math.Min(place.Offset, Editor.Document.Snapshot.Length)));
        Editor.Focus();
    }

    /// <summary>Puts an item first in a list of the latest, once, keeping at most <paramref name="most"/>.</summary>
    private static void Keep(List<string> latest, string item, int most)
    {
        latest.RemoveAll(i => string.Equals(i, item, StringComparison.Ordinal));
        latest.Insert(0, item);
        if (latest.Count > most)
        {
            latest.RemoveRange(most, latest.Count - most);
        }
    }

    /// <summary>The folder closed or another opened: its places, files and carets are forgotten.</summary>
    private void ForgetPlaces()
    {
        CloseSearch(focusEditor: false);
        history.Clear();
        recentFiles.Clear();
        editedFiles.Clear();
        leftCarets.Clear();
    }
}
