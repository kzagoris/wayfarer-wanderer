// From Passenger 72f86ac4 src/Passenger.App/Editors/FindBar.axaml.cs, MIT (notices/Passenger/LICENSE).
// Cut: a diff's other side marked too, agents' refusal and the screen reader's announcement, which Wayfarer has no copy of;
// its words are C# literals, not resources. Taken from v0.5.2 (914d39e52): the terminal searched in place of an editor
// (Attach(TerminalView), SearchTerminal, StepTerminal). Taken from 33a182be9: a table's cells searched in place of its text
// (Attach with CellGrid, SearchCells, StepCells, ShowCells).
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Terminal;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>Find and replace in the open file. Matches are found as the query is typed and drawn in the editor; the one
/// nearest after the caret is selected, and the count says which of how many. Past the matches a search keeps, those about
/// the caret are kept, found again about each step, so every match is reached. A regex too slow for the UI thread's moment
/// is searched again off it, the count saying so meanwhile; a read-only file's replace row is greyed. Over a terminal it
/// searches the scrollback and the screen (<see cref="Attach(TerminalView)"/>), marking its matches there. Its options are
/// <see cref="OptionToggles"/>', their keys heard while it has the keys.</summary>
public partial class FindBar : UserControl
{
    /// <summary>The bar's room round its rows.</summary>
    public static readonly Thickness BarPadding = new(Gaps.Normal, Gaps.Small);

    /// <summary>The room the query's option toggles take over its right end, and a step clear of them.</summary>
    private const double OptionsRoom = 128;

    /// <summary>The query's room: its words where every search field's start, clear at its right of the toggles over it.</summary>
    public static readonly Thickness QueryPadding = new(FieldInsets.Padding.Left, FieldInsets.Padding.Top, OptionsRoom, FieldInsets.Padding.Bottom);

    /// <summary>The toggles a tight step in from the field's right edge.</summary>
    public static readonly Thickness OptionsMargin = new(0, 0, Gaps.Tight, 0);

    /// <summary>The query's and the replacement's width where the bar has room for it.</summary>
    public const double FieldWidth = 380;

    /// <summary>The room a field keeps to type in, a few words', however narrow the bar: what follows it takes a row below.</summary>
    public const double TypingRoom = 120;

    public static readonly Thickness CountMargin = new(0, 0, Gaps.Normal, 0);

    /// <summary>A row's parts laid out by the shared row that wraps (ToolFlow): its field first, <see cref="FieldWidth"/> wide
    /// where there is room and down to its typing room where not, what follows it after it, or on a row below.</summary>
    private static Flowed Flowing(Panel row, Control field, double typing, params Control[] after)
    {
        row.Children.Clear();
        ToolFlow.SetFills(field, new ToolLayout.Fills(typing, FieldWidth));
        ToolFlow flow = new() { Spacing = Gaps.Normal, Children = { field } };
        flow.Children.AddRange(after);
        row.Children.Add(flow);
        return new Flowed(field, typing, after, flow.Spacing);
    }

    /// <summary>A row <see cref="Flowing"/> laid out: its field, the least it types in, and what follows it.</summary>
    private sealed record Flowed(Control Field, double Typing, Control[] After, double Spacing)
    {
        /// <summary>The room what follows the field takes beside it, measured as it would stand.</summary>
        public double AfterWidth()
        {
            double width = 0;
            foreach (Control part in After.Where(p => p.IsVisible))
            {
                part.Measure(Size.Infinity);
                width += Spacing + part.DesiredSize.Width;
            }
            return width;
        }

        /// <summary>The field up to <paramref name="most"/> wide, and what follows it on a row below in a bar narrower than
        /// <paramref name="breaksUnder"/>.</summary>
        public void Hold(double most, double breaksUnder)
        {
            ToolLayout.Fills fills = new(Typing, Math.Max(Typing, most));
            if (Field.GetValue(ToolFlow.FillsProperty) != fills)
            {
                ToolFlow.SetFills(Field, fills);
            }
            if (After.Length > 0 && After[0].GetValue(ToolFlow.BreaksUnderProperty) != breaksUnder)
            {
                ToolFlow.SetBreaksUnder(After[0], breaksUnder);
            }
        }
    }

    /// <summary>The query's row and the replacement's.</summary>
    private readonly Flowed queryRow;
    private readonly Flowed replaceRow;

    /// <summary>While both rows show, the query's and the replacement's fields stand at one width, so their right edges line
    /// up whatever follows each: as wide as the wider of what follows them leaves, and both alone on their rows, what
    /// follows each on a row below, where the bar has too little room for either field and the wider beside it.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        double room = availableSize.Width - BarPadding.Left - BarPadding.Right;
        if (!ReplaceRow.IsVisible || double.IsInfinity(room))
        {
            queryRow.Hold(FieldWidth, 0);
            replaceRow.Hold(FieldWidth, 0);
        }
        else
        {
            double after = Math.Max(queryRow.AfterWidth(), replaceRow.AfterWidth());
            double both = Math.Max(queryRow.Typing, replaceRow.Typing) + after;
            double width = Math.Min(FieldWidth, room - after);
            queryRow.Hold(width, both);
            replaceRow.Hold(width, both);
        }
        return base.MeasureOverride(availableSize);
    }

    private CodeEditor? editor;

    /// <summary>The terminal searched in place of an editor, or null; its text as last searched, and what output that
    /// came since waits on to be searched again.</summary>
    private TerminalView? terminal;
    private TerminalSearchText? terminalText;
    private Debounce? terminalMoved;

    /// <summary>The session <see cref="terminalText"/> was read from: another tab shown makes what was found there stale.</summary>
    private TerminalSession? terminalSession;

    /// <summary>Whether a terminal search is out off the UI thread, whether one was asked meanwhile, and the query found too
    /// slow for the UI thread's moment, searched off it from then on so streaming output never freezes the keys.</summary>
    private bool terminalFinding;
    private bool terminalAgain;
    private SearchQuery? slowTerminalQuery;

    /// <summary>How long a terminal's output goes on before its open bar searches it again: often enough to follow a
    /// stream, seldom enough that a flood searches its scrollback a few times a second, not a time a chunk.</summary>
    private static readonly TimeSpan OutputPause = TimeSpan.FromMilliseconds(200);

    private TextDocument? document;
    private SearchResult result = SearchResult.None;

    /// <summary>The text <see cref="result"/> was found in, which an edit leaves behind until it is searched again.</summary>
    private TextSnapshot? searched;

    /// <summary>Whether a search off the UI thread is out, and whether the text changed again since it began.</summary>
    private bool finding;
    private bool findAgain;

    /// <summary>Whether the search off the UI thread selects the match it lands on: one typed, which stopped on it.</summary>
    private bool jumpApart;

    /// <summary>Where the caret stood in an editor before the query typed took it to a match, where it took it, and whether the
    /// place left was told of: once, however many matches the keys pass.</summary>
    private (CodeEditor In, int From, int At, bool Told)? typed;
    private int current = -1;
    private int textSearchGeneration;
    private CellGrid? grid;
    private TableSearch cells = TableSearch.None;
    private CancellationTokenSource? searching;

    /// <summary>Why the file shown takes no replacement (it is read-only), or null.</summary>
    private string? unchangeable;

    /// <summary>The stretch In Selection keeps the search inside, carried through the text's changes, while it is on.</summary>
    private AnchoredRange? scope;

    /// <summary>Whether In Selection is being turned off by the bar itself (another file, the bar closed), searching nothing.</summary>
    private bool unscoping;

    /// <summary>What Replace All came to, said in the count's place while the text is the one it left (<see cref="toldOf"/>)
    /// and the search the one it ran, so the search its own edits bring does not wipe it; null when it stands no longer.</summary>
    private string? told;
    private TextSnapshot? toldOf;

    public FindBar()
    {
        InitializeComponent();
        // The bar is one the keys go through, from the query to its buttons.
        ToolButtons.Give(PreviousButton, IconKeys.ArrowUp, "Previous occurrence", keys: true);
        ToolButtons.Give(NextButton, IconKeys.ArrowDown, "Next occurrence", keys: true);
        ToolButtons.Give(CloseButton, IconKeys.Close, "Close", keys: true, glyph: true);
        Query.PlaceholderText = "Find";
        AutomationProperties.SetName(Query, "Find");
        AutomationProperties.SetName(ReplaceWith, "Replace");
        // A narrow editor keeps each field room to type in, what follows it taking a row below.
        queryRow = Flowing(QueryRow, QueryRoom, QueryPadding.Left + TypingRoom + QueryPadding.Right, CountRow, ToolFlow.Spring(), CloseButton);
        replaceRow = Flowing(ReplaceRow, ReplaceWith, FieldInsets.Padding.Left + TypingRoom + FieldInsets.Padding.Right, ReplaceButtons);
        IsVisible = false;
        OptionToggles.Give(MatchCase, OptionToggles.MatchCase);
        OptionToggles.Give(WholeWords, OptionToggles.Words);
        OptionToggles.Give(UseRegex, OptionToggles.Regex);
        OptionToggles.Give(InSelection, OptionToggles.InSelection);
        // The arrows do what Find Previous and Find Next do, so their tips name those actions' keys.
        ActionTips.Set(PreviousButton, AppActions.FindPrevious, "Previous occurrence");
        ActionTips.Set(NextButton, AppActions.FindNext, "Next occurrence");
        // On the way down, so an option's key never types into the field it is pressed in.
        // Over a terminal or table In Selection has nothing to keep the search inside, so its key does nothing there.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (grid is null && terminal is null)
            {
                OptionToggles.Hear(e, (OptionToggles.MatchCase, MatchCase), (OptionToggles.Words, WholeWords), (OptionToggles.Regex, UseRegex),
                    (OptionToggles.InSelection, InSelection));
            }
            else
            {
                OptionToggles.Hear(e, (OptionToggles.MatchCase, MatchCase), (OptionToggles.Words, WholeWords), (OptionToggles.Regex, UseRegex));
            }
        }, RoutingStrategies.Tunnel);
        TypedText.Hear(Query, SearchAnew);
        MatchCase.IsCheckedChanged += (_, _) => SearchAnew();
        WholeWords.IsCheckedChanged += (_, _) => SearchAnew();
        UseRegex.IsCheckedChanged += (_, _) => SearchAnew();
        InSelection.IsCheckedChanged += (_, _) => Scope(InSelection.IsChecked == true);
        NextButton.Click += (_, _) => Next();
        PreviousButton.Click += (_, _) => Previous();
        CloseButton.Click += (_, _) => Close();
        ReplaceButton.Click += (_, _) => ReplaceCurrent();
        ReplaceAllButton.Click += (_, _) => ReplaceAll();
        // On the way down, before the text box takes Enter and Escape for itself.
        Query.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        ReplaceBoxes.Take(ReplaceWith);
        ReplaceWith.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>What the count beside the arrows says: "2/5", "0 results", a bad regex's error, what Replace All came to.</summary>
    public string CountText => Count.Text ?? string.Empty;

    /// <summary>The text the bar follows, or null.</summary>
    public TextDocument? Attached => document;

    /// <summary>The query's field: for tests.</summary>
    public TextBox QueryBox => Query;

    /// <summary>The replacement's field: for tests.</summary>
    public TextBox ReplaceBox => ReplaceWith;

    /// <summary>Whether the replace row shows.</summary>
    public bool ReplaceShown => ReplaceRow.IsVisible;

    public SearchQuery CurrentQuery => new(Query.Text ?? string.Empty, MatchCase.IsChecked == true, WholeWords.IsChecked == true, UseRegex.IsChecked == true);

    /// <summary>Whether the bar searches a terminal, which has no word at a caret nor In Selection to find in.</summary>
    public bool SearchesTerminal => terminal is not null;

    /// <summary>The table grid the bar searches in place of the editor's text, or null.</summary>
    public CellGrid? Table => grid;

    /// <summary>Follows whichever document the editor shows; called as a file is shown and as its read-only state changes.
    /// A file shown read-only says why (<paramref name="readOnly"/>) on its replace row, greyed.</summary>
    public void Attach(CodeEditor shown, string? readOnly = null) => Attach(shown, null, readOnly);

    /// <summary>Follows whichever document the editor shows, or the table over it when <paramref name="table"/> is set;
    /// called when a tab is activated and when a table file switches between Table and Text.</summary>
    public void Attach(CodeEditor shown, CellGrid? table, string? readOnly = null)
    {
        if (document != shown.Document)
        {
            Unscope();
        }
        editor = shown;
        unchangeable = readOnly;
        Follow(table);
        if (document is not null)
        {
            document.Changed -= OnDocumentChanged;
        }
        document = shown.Document;
        document.Changed += OnDocumentChanged;
        if (IsVisible)
        {
            Search(jump: false);
        }
    }

    private void Follow(CellGrid? table)
    {
        textSearchGeneration++;
        if (grid is not null)
        {
            grid.TableChanged -= OnTableChanged;
            grid.SetMatches([], -1);
        }
        CancelTableSearch();
        grid = table;
        cells = TableSearch.None;
        current = -1;
        if (grid is not null)
        {
            editor?.SetHighlights([], -1);
            grid.TableChanged += OnTableChanged;
        }
        ReplaceWith.IsEnabled = ReplaceButton.IsEnabled = ReplaceAllButton.IsEnabled = Replaces;
        // In Selection keeps a search inside an editor's text alone: a table's cells and a terminal's output have none.
        InSelection.IsVisible = grid is null && terminal is null;
        ToolTip.SetTip(ReplaceRow, unchangeable ?? (grid is null ? null : "Show Text to replace"));
    }

    private void CancelTableSearch()
    {
        if (searching is { } currentSearch)
        {
            searching = null;
            try
            {
                currentSearch.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            currentSearch.Dispose();
        }
    }

    /// <summary>Searches a terminal, its scrollback and screen, from now on: its matches marked there, searched again as
    /// output comes; read-only, so no replace row and no In Selection.</summary>
    public void Attach(TerminalView shown)
    {
        terminal = shown;
        InSelection.IsVisible = false;
        ReplaceWith.IsEnabled = ReplaceButton.IsEnabled = ReplaceAllButton.IsEnabled = false;
        shown.LinesChanged += (_, _) =>
        {
            if (terminalSession is not null && shown.Session != terminalSession)
            {
                // Another tab is shown: what was found in the one before names its lines, not these.
                ForgetTerminalResults();
                if (IsVisible)
                {
                    Search(jump: false);
                }
                return;
            }
            terminalMoved ??= new Debounce(OutputPause, () =>
            {
                Search(jump: false);
                return Task.CompletedTask;
            });
            // Searched again once a pause after the first output, not put off by more, so a stream that never stops is followed.
            if (IsVisible && !terminalMoved.IsWaiting)
            {
                terminalMoved.Restart();
            }
        };
    }

    /// <summary>The terminal the bar searches, or null where it searches an editor.</summary>
    public TerminalView? Terminal => terminal;

    /// <summary>Hides the bar and lets go of the editor's text, as the last tab closes: nothing the file holds keeps the
    /// bar alive.</summary>
    public void Detach()
    {
        IsVisible = false;
        Unscope();
        Follow(null);
        if (document is not null)
        {
            document.Changed -= OnDocumentChanged;
        }
        document = null;
        typed = null;
        editor?.SetHighlights([], -1);
        Untell();
        result = SearchResult.None;
        searched = null;
        current = -1;
    }

    /// <summary>Opens the bar (with the replace row if <paramref name="replace"/>), its query the selection when that is on
    /// one line, or the word under the caret.</summary>
    public void Open(bool replace) => Open(replace, seeded: true);

    /// <summary>Incremental Search: the bar opened with nothing in it, its matches found from the caret on as the query is
    /// typed.</summary>
    public void OpenEmpty()
    {
        TypedText.Set(Query, string.Empty);
        Untell();
        Open(replace: false, seeded: false);
    }

    /// <summary>Find in Selection: In Selection turned over, the bar opened (keeping its query) where it was closed.</summary>
    public void ToggleInSelection()
    {
        if (editor is null)
        {
            return;
        }
        if (!IsVisible)
        {
            Open(replace: false, seeded: false);
        }
        InSelection.IsChecked = InSelection.IsChecked != true;
    }

    /// <summary>Find Word at Caret and its previous: the selection on one line, or the word at the caret, looked for again
    /// from where it stands, the bar shown with it as its query and the editor keeping the keys, so Find Next and Find
    /// Previous go on with it.</summary>
    public void FindAtCaret(bool forward)
    {
        if (editor is null || Seeding(editor) is not { } at)
        {
            return;
        }
        IsVisible = true;
        // The copy at the caret chosen, the one the search lands on and the step goes on from.
        editor.Select(at);
        string seed = editor.Document.Snapshot.GetText(at);
        if (seed != Query.Text)
        {
            TypedText.Set(Query, seed);
            Search(jump: false);
        }
        Step(forward);
    }

    private void Open(bool replace, bool seeded)
    {
        if (editor is null && terminal is null)
        {
            return;
        }
        typed = null;
        IsVisible = true;
        ReplaceRow.IsVisible = replace && terminal is null;
        // A table's chosen cell seeds nothing: the query typed last is looked for again.
        TextRange? at = grid is null && seeded && editor is not null ? Seeding(editor) : null;
        if (at is { } word && editor!.Selections.Primary.IsEmpty)
        {
            // The copy the caret is on chosen, wherever in the word it stands, so the search lands on it first.
            editor.Select(word);
        }
        // The terminal's selection on one row seeds it as an editor's does.
        string? seed = at is { } range ? editor!.Document.Snapshot.GetText(range)
            : seeded && terminal?.SelectedText is { Length: > 0 } chosen && !chosen.Contains('\n') ? chosen : null;
        if (seed is not null && seed != Query.Text)
        {
            TypedText.Set(Query, seed);
            SearchAnew();
        }
        else
        {
            Search(jump: false);
        }
        // A control shown this moment is not laid out yet and refuses the focus; it takes it once it is.
        Dispatcher.UIThread.Post(() =>
        {
            Query.Focus();
            Query.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>What a search of text starts from in an editor, the bar's and Find in Files' alike: the selection when it is
    /// on one line, as it is, or the word under the caret; null for neither.</summary>
    internal static TextRange? Seeding(CodeEditor editor)
    {
        TextSnapshot text = editor.Document.Snapshot;
        Selection primary = editor.Selections.Primary;
        if (!primary.IsEmpty && text.GetLineFromOffset(primary.Start) == text.GetLineFromOffset(primary.End))
        {
            return primary.Range;
        }
        if (primary.IsEmpty)
        {
            TextRange word = TextNavigation.WordAt(text, primary.Caret);
            if (word.Length > 0 && WordCharacters.IsWord(text[word.Start]))
            {
                return word;
            }
        }
        return null;
    }

    public void Close()
    {
        textSearchGeneration++;
        // The next query begins from where this one ended.
        typed = null;
        IsVisible = false;
        Unscope();
        Untell();
        terminalMoved?.Stop();
        CancelTableSearch();
        if (grid is not null)
        {
            cells = TableSearch.None;
            current = -1;
            grid.SetMatches([], -1);
            if (grid.IsVisible)
            {
                grid.Focus();
            }
            else
            {
                (grid.Parent as Control)?.Focus();
            }
            return;
        }
        if (terminal is not null)
        {
            terminal.ShowMatches([], -1, reveal: false);
            terminalText = null;
            terminalSession = null;
            terminal.Focus();
            return;
        }
        editor?.SetHighlights([], -1);
        editor?.Focus();
    }

    public void Next() => Step(forward: true);

    public void Previous() => Step(forward: false);

    /// <summary>In Selection turned on or off: on, the stretch it keeps the search inside is the selection as it stands, or
    /// the caret's line where nothing is chosen.</summary>
    private void Scope(bool on)
    {
        scope?.Remove();
        scope = null;
        if (on && editor is not null && document is not null)
        {
            Selection primary = editor.Selections.Primary;
            TextSnapshot text = document.Snapshot;
            LineSpan line = text.GetLine(text.GetLineFromOffset(primary.Caret));
            scope = document.MarkAt(primary.IsEmpty ? new TextRange(line.Start, line.Length) : primary.Range);
        }
        if (!unscoping)
        {
            SearchAnew();
        }
    }

    /// <summary>In Selection turned off by the bar itself, as it closes or follows another file, searching nothing.</summary>
    private void Unscope()
    {
        scope?.Remove();
        scope = null;
        // Matches kept from while it was on are the stretch's alone: what acts on a match next searches again.
        searched = null;
        unscoping = true;
        InSelection.IsChecked = false;
        unscoping = false;
    }

    /// <summary>A search's matches, those inside In Selection's stretch alone while it is on.</summary>
    private SearchResult Scoped(SearchResult found) => scope is null ? found : found.Within(scope.Range);

    /// <summary>Where the matches a search keeps (<see cref="TextSearch.MaxMatches"/>) are kept about: In Selection's
    /// stretch's start while it is on, else the caret's.</summary>
    private int Near(CodeEditor shown) => scope?.Range.Start ?? shown.Selections.Primary.Start;

    /// <summary>A search whose matches, past those it keeps, are the ones about <paramref name="near"/>: the match at or
    /// after it, or before it (<paramref name="forward"/> false), among them, and the text's first or last where the
    /// search comes round to it.</summary>
    private static SearchResult Find(TextSnapshot text, SearchQuery query, TimeSpan within, int near, bool forward)
    {
        SearchResult found = TextSearch.FindAll(text, query, within, TextSearch.MaxMatches, near);
        if (found.Stopped || found.Matches.Count == 0)
        {
            return found;
        }
        bool round = forward ? found.Before > 0 && found.Matches[^1].Start < near : found.Truncated && found.Matches[0].Start >= near;
        return round ? TextSearch.FindAll(text, query, within, TextSearch.MaxMatches, forward ? 0 : text.Length) : found;
    }

    /// <summary>The search changed (its query or an option): what Replace All came to no longer stands.</summary>
    private void SearchAnew()
    {
        Untell();
        Search(jump: true);
    }

    private void Search(bool jump)
    {
        if (grid is not null && IsVisible)
        {
            IdeErrors.Observe(SearchCellsAsync(grid, jump));
            return;
        }
        if (terminal is not null && IsVisible)
        {
            SearchTerminal(terminal, jump);
            return;
        }
        if (editor is null || !IsVisible)
        {
            return;
        }
        TextSnapshot text = editor.Document.Snapshot;
        SearchResult found = Find(text, CurrentQuery, TextSearch.AtOnce, Near(editor), forward: true);
        Found(found, text, jump);
        if (found.Stopped)
        {
            jumpApart |= jump;
            SearchApart();
        }
    }

    /// <summary>Searches the table's cells off the UI thread, a newer search or table ending this one's; the match at or
    /// after the chosen cell is the current one.</summary>
    private async Task SearchCellsAsync(CellGrid shown, bool jump)
    {
        CancelTableSearch();
        cells = TableSearch.None;
        current = -1;
        shown.SetMatches([], -1);
        CancellationTokenSource cancel = searching = new CancellationTokenSource();
        CancellationToken token = cancel.Token;
        SearchQuery query = CurrentQuery;
        TableSearch found = shown.Table is { } table && !query.IsEmpty
            ? await BackgroundWork.Run(() => TableSearch.Find(table, query, token))
            : TableSearch.None;
        if (token.IsCancellationRequested || shown != grid || !IsVisible)
        {
            return;
        }
        cells = found;
        current = cells.NextFrom(shown.Caret, including: true);
        if (jump && current >= 0)
        {
            shown.Choose(cells.Matches[current], cells.Matches[current]);
        }
        ShowCells();
    }

    private void StepCells(CellGrid shown, bool forward)
    {
        if (cells.Matches.Count == 0)
        {
            return;
        }
        current = forward ? cells.NextFrom(shown.Caret, including: false) : cells.PreviousFrom(shown.Caret);
        shown.Choose(cells.Matches[current], cells.Matches[current]);
        ShowCells();
    }

    private void ShowCells()
    {
        grid?.SetMatches(cells.Matches, current);
        Count.Text = Counted(cells.Problem, cells.Matches.Count, cells.Truncated);
    }

    private void OnTableChanged(object? sender, EventArgs e)
    {
        if (IsVisible)
        {
            Search(jump: false);
        }
    }

    /// <summary>Shows what a search of a text found, the match at or after the caret the current one.</summary>
    private void Found(SearchResult found, TextSnapshot text, bool jump)
    {
        result = Scoped(found);
        searched = text;
        current = -1;
        if (editor is not null && result.Matches.Count > 0)
        {
            Selection primary = editor.Selections.Primary;
            current = result.NextFrom(primary.Start);
            if (jump)
            {
                JumpTyped(editor, result.Matches[current]);
            }
        }
        Show();
    }

    /// <summary>The match the query typed so far finds, selected, the place the caret was at before the first of its keys told of
    /// once a match is far from there.</summary>
    private void JumpTyped(CodeEditor shown, TextRange match)
    {
        int caret = shown.Selections.Primary.Caret;
        (CodeEditor In, int From, int At, bool Told) was = typed is { } before && before.In == shown && before.At == caret ? before : (shown, caret, caret, false);
        shown.Select(match);
        typed = (shown, was.From, shown.Selections.Primary.Caret, was.Told || shown.TellLeft(was.From));
    }

    /// <summary>What was found in the terminal let go of: the text, the matches and the one shown.</summary>
    private void ForgetTerminalResults()
    {
        terminalText = null;
        terminalSession = null;
        result = SearchResult.None;
        current = -1;
        ShowCount();
    }

    /// <summary>Searches the terminal's lines as they stand, the one shown kept where it still stands; past the matches a
    /// search keeps, those about it, else about the foot of what the terminal shows, where its latest output is. A query
    /// too slow for the UI thread's moment is searched off it (<see cref="SearchTerminalApartAsync"/>).</summary>
    private void SearchTerminal(TerminalView shown, bool jump)
    {
        terminalMoved?.Stop();
        if (terminalFinding)
        {
            terminalAgain = true;
            return;
        }
        TerminalSearchText? text = shown.SearchText();
        if (text is null)
        {
            result = SearchResult.None;
            current = -1;
            terminalText = null;
            terminalSession = null;
            shown.ShowMatches([], -1, reveal: false);
            ShowCount();
            return;
        }
        // The match shown before is found again where it stood; with none, the nearest above the view's foot.
        TerminalRange? was = shown.Session == terminalSession && shown.CurrentMatch >= 0 && shown.CurrentMatch < shown.Matches.Count
            ? shown.Matches[shown.CurrentMatch] : null;
        int near = was is { } at ? text.OffsetOf(at.FromLine, at.FromColumn) : text.OffsetOf(shown.TopLine + shown.Session!.Screen.Rows, 0);
        SearchQuery query = CurrentQuery;
        if (query != slowTerminalQuery)
        {
            SearchResult found = Find(text.Text, query, TextSearch.AtOnce, near, forward: was is not null);
            if (!found.Stopped)
            {
                Landed(shown, text, found, near, was is not null, jump);
                return;
            }
            slowTerminalQuery = query;
        }
        IdeErrors.Observe(SearchTerminalApartAsync(shown, shown.Session!, text, query, near, was is not null, jump));
    }

    /// <summary>A terminal search's matches shown: the one after where it stood (or the one before the view's foot).</summary>
    private void Landed(TerminalView shown, TerminalSearchText text, SearchResult found, int near, bool after, bool jump)
    {
        result = found;
        terminalText = text;
        terminalSession = shown.Session;
        current = found.Matches.Count == 0 ? -1 : after ? found.NextFrom(near) : found.PreviousFrom(near);
        ShowTerminal(shown, jump);
    }

    /// <summary>Searches the terminal's text off the UI thread, the count saying so meanwhile; it lands only while the bar
    /// still searches that session with that query and the text still stands, else (or where a search was asked meanwhile)
    /// the terminal is searched again.</summary>
    private async Task SearchTerminalApartAsync(TerminalView shown, TerminalSession session, TerminalSearchText text, SearchQuery query, int near, bool after, bool jump)
    {
        terminalFinding = true;
        terminalAgain = false;
        Count.Text = "Searching…";
        SearchResult found;
        try
        {
            found = await BackgroundWork.Run(() => Find(text.Text, query, TextSearch.Apart, near, after));
        }
        finally
        {
            terminalFinding = false;
        }
        if (terminal != shown || !IsVisible || shown.Session != session || query != CurrentQuery)
        {
            if (terminal == shown && IsVisible)
            {
                Search(jump: false);
            }
            return;
        }
        if (text.Stands)
        {
            Landed(shown, text, found, near, after, jump);
        }
        if (terminalAgain || !text.Stands)
        {
            terminalAgain = false;
            // Output came meanwhile: searched again after the output's pause, off the UI thread as before.
            terminalMoved?.Restart();
        }
    }

    /// <summary>Steps to the next match or the one before the one shown, round from the last to the first, through the text as
    /// it stands.</summary>
    private void StepTerminal(TerminalView shown, bool forward)
    {
        if (terminalText is not { Stands: true } || shown.Session != terminalSession)
        {
            SearchTerminal(shown, jump: false);
        }
        if (terminalFinding || shown.Session != terminalSession)
        {
            return;
        }
        if (terminalText is not { } text || result.Matches.Count == 0)
        {
            return;
        }
        int at = current >= 0 ? result.Matches[current].Start : text.OffsetOf(shown.TopLine, 0);
        int from = forward && current >= 0 ? at + 1 : at;
        if ((result.Truncated || result.Before > 0) && CurrentQuery != slowTerminalQuery)
        {
            // Not every match is kept: those about where the step goes from are found, so it reaches each in turn.
            SearchResult around = Find(text.Text, CurrentQuery, TextSearch.AtOnce, from, forward);
            if (!around.Stopped && around.Matches.Count > 0)
            {
                result = around;
            }
        }
        current = forward ? result.NextFrom(from) : result.PreviousFrom(from);
        ShowTerminal(shown, jump: true);
    }

    /// <summary>The terminal's matches marked, the one shown scrolled to where <paramref name="jump"/> says.</summary>
    private void ShowTerminal(TerminalView shown, bool jump)
    {
        TerminalSearchText? text = terminalText;
        shown.ShowMatches(text is null ? [] : [.. result.Matches.Select(text.RangeOf)], current, reveal: jump);
        ShowCount();
    }

    private void Step(bool forward)
    {
        Untell();
        if (grid is not null)
        {
            StepCells(grid, forward);
            return;
        }
        if (terminal is not null)
        {
            StepTerminal(terminal, forward);
            return;
        }
        FindNow();
        if (editor is null || result.Matches.Count == 0)
        {
            return;
        }
        Selection primary = editor.Selections.Primary;
        if (scope is null && (result.Truncated || result.Before > 0))
        {
            // Not every match is kept: those about where the step goes from are found, so it reaches each in turn.
            TextSnapshot text = editor.Document.Snapshot;
            SearchResult around = Find(text, CurrentQuery, TextSearch.AtOnce, forward ? primary.End : primary.Start, forward);
            if (!around.Stopped && around.Matches.Count > 0)
            {
                result = around;
                searched = text;
            }
        }
        current = forward ? result.NextFrom(primary.End) : result.PreviousFrom(primary.Start);
        // An empty match (a line's start) the caret already stands on is passed, or Next would stay on it.
        if (forward && primary.IsEmpty && result.Matches[current] is { Length: 0 } here && here.Start == primary.End)
        {
            current = (current + 1) % result.Matches.Count;
        }
        editor.StepTo(result.Matches[current]);
        Show();
    }

    /// <summary>Whether the text shown takes a replacement: neither a table's cells, a terminal's nor a read-only file's.</summary>
    private bool Replaces => grid is null && terminal is null && unchangeable is null;

    private void ReplaceCurrent()
    {
        if (editor is null || !Replaces)
        {
            return;
        }
        FindNow();
        if (current < 0 || current >= result.Matches.Count)
        {
            return;
        }
        TextRange match = result.Matches[current];
        Selection primary = editor.Selections.Primary;
        if (primary.Start != match.Start || primary.End != match.End)
        {
            editor.StepTo(match);
            return;
        }
        // Found again for the text as it stands (FindNow), so its matches and groups are this text's.
        string replacement = result.Replacement(current, ReplaceWith.Text ?? string.Empty);
        int after = match.Start + replacement.Length;
        editor.ApplyEdits([new TextEdit(match.Start, match.Length, replacement)], SelectionSet.Single(after));
        Step(forward: true);
    }

    /// <summary>Replaces every match, never only some: a regex too slow for the UI thread's moment is searched off it, and
    /// its matches replaced once found if the text is still the one searched.</summary>
    private void ReplaceAll() => ReplaceAll(CurrentQuery, ReplaceWith.Text ?? string.Empty);

    private void ReplaceAll(SearchQuery query, string replacement)
    {
        if (editor is null || !Replaces)
        {
            return;
        }
        Untell();
        TextSnapshot text = editor.Document.Snapshot;
        SearchResult found = Scoped(TextSearch.FindAll(text, query, TextSearch.AtOnce, int.MaxValue));
        if (found.Stopped)
        {
            IdeErrors.Observe(ReplaceAllApartAsync(editor, text, query, replacement));
            return;
        }
        (IReadOnlyList<TextEdit> edits, string? why) = Replacing(found, replacement);
        Replace(editor, edits, why);
    }

    /// <summary>Every match's replacement as an edit, or why none is made: the text it makes would be too long, said
    /// before any is made.</summary>
    private static (IReadOnlyList<TextEdit> Edits, string? Why) Replacing(SearchResult found, string replacement) =>
        Refusals.TooLongReplaced(found, replacement) is { } why ? ([], why) : (found.Replacements(replacement), null);

    private async Task ReplaceAllApartAsync(CodeEditor shown, TextSnapshot text, SearchQuery query, string replacement)
    {
        Count.Text = "Searching…";
        TextRange? within = scope?.Range;
        // Each match's groups are found again where it stood, as long as the search took: off the UI thread too.
        (SearchResult found, (IReadOnlyList<TextEdit> edits, string? why)) = await BackgroundWork.Run(() =>
        {
            SearchResult all = TextSearch.FindAll(text, query, TextSearch.Apart, int.MaxValue);
            SearchResult searched = within is { } stretch ? all.Within(stretch) : all;
            return (searched, searched.Stopped ? ([], null) : Replacing(searched, replacement));
        });
        if (editor != shown || !IsVisible || !Replaces)
        {
            return;
        }
        if (!ReferenceEquals(shown.Document.Snapshot, text))
        {
            // Edited while it was searched: the text as it stands is replaced in.
            ReplaceAll(query, replacement);
            return;
        }
        if (found.Stopped)
        {
            Tell($"{found.Problem?.Shown} Nothing was replaced.", shown);
            return;
        }
        Replace(shown, edits, why);
    }

    private void Replace(CodeEditor shown, IReadOnlyList<TextEdit> edits, string? why)
    {
        if (why is not null)
        {
            Tell($"Nothing was replaced: {why}.", shown);
            return;
        }
        shown.ApplyEdits(edits);
        Tell(string.Create(CultureInfo.CurrentCulture, $"Replaced {edits.Count:N0}"), shown);
    }

    /// <summary>Says what Replace All came to in the count's place, where it stays until the search or the text changes.</summary>
    private void Tell(string said, CodeEditor shown)
    {
        told = said;
        toldOf = shown.Document.Snapshot;
        Count.Text = said;
    }

    /// <summary>What Replace All came to while it stands, or null once the text it left is no longer the one shown.</summary>
    private string? Told()
    {
        if (told is not null && !ReferenceEquals(editor?.Document.Snapshot, toldOf))
        {
            Untell();
        }
        return told;
    }

    private void Untell()
    {
        told = null;
        toldOf = null;
    }

    private void Show()
    {
        editor?.SetHighlights(result.Matches, current);
        ShowCount();
    }

    /// <summary>The count, what Replace All came to while it stands, or that a regex too slow for the UI thread is being
    /// searched off it.</summary>
    private void ShowCount() =>
        Count.Text = Told() ?? ((result.Stopped && finding) || terminalFinding ? "Searching…"
            : Counted(result.Problem?.Shown, result.Matches.Count, result.Truncated, scope is null ? result.Before : 0));

    /// <summary>The count's words: the match shown among <paramref name="count"/> kept, after <paramref name="before"/>
    /// the text has ahead of them.</summary>
    private string Counted(string? problem, int count, bool truncated, int before = 0) =>
        problem ?? (string.IsNullOrEmpty(Query.Text) ? string.Empty
            : count == 0 ? "0 results"
            : string.Create(CultureInfo.CurrentCulture, $"{before + current + 1:N0}/{before + count:N0}{(truncated ? "+" : "")}"));

    /// <summary>The text changed under an open bar: its matches move with the edit (the editor's highlights are carried by
    /// the text), and the text as it stands is searched off the UI thread, since a search reads the whole file and a key
    /// should cost what it changed.</summary>
    private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (!IsVisible || editor is null || grid is not null)
        {
            return;
        }
        SearchApart();
    }

    /// <summary>Starts the search off the UI thread, or has the one out search again once it lands.</summary>
    private void SearchApart()
    {
        if (finding)
        {
            findAgain = true;
            return;
        }
        finding = true;
        if (result.Stopped)
        {
            ShowCount();
        }
        IdeErrors.Observe(FindAgainAsync());
    }

    /// <summary>Searches the text as it stands off the UI thread, again while it changed meanwhile, one search at a time;
    /// a search lands only for the text and query still shown, and not when one on the UI thread found them all first.</summary>
    private async Task FindAgainAsync()
    {
        int generation = ++textSearchGeneration;
        try
        {
            do
            {
                findAgain = false;
                if (editor is not { } shown || grid is not null || !IsVisible)
                {
                    return;
                }
                TextSnapshot text = shown.Document.Snapshot;
                SearchQuery query = CurrentQuery;
                int near = Near(shown);
                SearchResult found = await BackgroundWork.Run(() => Find(text, query, TextSearch.Apart, near, forward: true));
                if (!findAgain && grid is null && generation == textSearchGeneration && editor == shown && IsVisible
                    && ReferenceEquals(shown.Document.Snapshot, text)
                    && !(ReferenceEquals(searched, text) && !result.Stopped) && query == CurrentQuery)
                {
                    Found(found, text, jump: jumpApart);
                    jumpApart = false;
                }
            }
            while (findAgain && grid is null && generation == textSearchGeneration);
        }
        finally
        {
            finding = false;
            jumpApart = false;
            if (result.Stopped && grid is null && generation == textSearchGeneration && IsVisible)
            {
                // No longer searching: a regex that stopped off the UI thread too says so.
                ShowCount();
            }
        }
    }

    /// <summary>Searches the text again on the UI thread unless the matches are its own: what acts on a match (the next one,
    /// a replace) acts on the text as it stands, even while a search off it is still out.</summary>
    private void FindNow()
    {
        if (editor is not null && !ReferenceEquals(searched, editor.Document.Snapshot))
        {
            Search(jump: false);
        }
    }

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when sender == ReplaceWith && ReplaceBoxes.Breaks(e):
                // The Replace box's line break, which its own handler puts in.
                break;
            case Key.Enter when sender == ReplaceWith && Replaces:
                ReplaceCurrent();
                e.Handled = true;
                break;
            case Key.Enter:
                Step(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
        }
    }
}
