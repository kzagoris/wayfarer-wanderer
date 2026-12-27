using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Input;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Usage counts over declarations: a row above each type and method declaration near what is on
/// screen in a Java or Kotlin file, saying how many places use it (its declaration not counted) and, where
/// it can be implemented or overridden, how many implementations it has; a word pressed lists them (Show
/// Usages for usages, Go to Implementation for implementations). Settings' Show usage counts over
/// declarations (on at first) governs it: off, every row is cleared at once. The counts are the lightest
/// this window asks for: only while the file's server is already running (none is started for them),
/// only for declarations in or near the viewport, a small batch a pass nearest the caret first, at most
/// two countings in flight, a pause after typing or scrolling, and each count kept by its file and the
/// file's version until the file changes, so showing the same lines again asks nothing.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How many lines past those on screen are counted, so a short scroll finds them counted.</summary>
    private const int SignpostsBeyond = 20;

    /// <summary>The most declarations counted in one pass, nearest the caret first.</summary>
    private const int SignpostsAtOnce = 16;

    /// <summary>The most declarations counted at once in a pass.</summary>
    private const int SignpostsInFlight = 2;

    /// <summary>How often a server that does not answer in time is asked, for one text in one generation, before it is left alone.</summary>
    private const int SignpostTries = 3;

    /// <summary>How long typing or scrolling pauses before counts are asked for again.</summary>
    internal static TimeSpan SignpostDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    private Debounce? signpostsAgain;
    private TextDocument? signpostedText;
    private CancellationTokenSource? signpostAsking;
    private bool usageCountsOn = true;

    /// <summary>What the pass under way counts: the text, its declarations, and those of them in sight. Null while none has come so far.</summary>
    private (TextDocument Document, int Version, long Generation, List<SymbolRow> Declarations, List<SymbolRow> InSight)? signpostsCounting;

    /// <summary>Counts kept per open file, tagged with the file's version and the generation they were asked
    /// in: scrolling back over counted lines makes no further requests; an edit (a new version), a reopened
    /// file (a new <see cref="OpenDocument"/>, whose version starts again at 0) or a server's readiness
    /// turning over (the generation) drops them at once. Weak, so a closed file's entry goes with it.</summary>
    private readonly ConditionalWeakTable<OpenDocument, SignpostDocState> signpostStates = new();
    private long signpostGeneration;

    /// <summary>One open file's kept counts for one version in one generation.</summary>
    private sealed class SignpostDocState
    {
        public long Generation = -1;
        public int Version = -1;
        public readonly Dictionary<string, (int Usages, int? Implementations)> Counts = [];

        /// <summary>The passes that ran out of time since a declaration not in <see cref="Tried"/> came into sight.</summary>
        public int TimedOut;

        /// <summary>The declarations in sight of the passes so far. It only grows: rows that move a declaration out of sight and
        /// in again bring no new tries.</summary>
        public readonly HashSet<string> Tried = [];

        public void TryAnew()
        {
            TimedOut = 0;
            Tried.Clear();
        }
    }

    /// <summary>The shown file's server, and whether it was ready, when its signposts were last asked for.</summary>
    private (JvmLanguageClient? Client, (bool Ready, long Model) By) signpostsHeard;

    private void AddSignposts()
    {
        usageCountsOn = SettingsKept.Value.ShowUsageCounts;
        signpostsAgain = new Debounce(SignpostDelay, SignpostsAsync);
        // A split not worked in scrolled or folded shows declarations that may be uncounted too.
        splits.ForEachGroup(group =>
        {
            group.Editor.ScrollChanged += (_, _) => SignpostsSoon();
            group.Editor.FoldsToggled += (_, _) => SignpostsSoon();
            group.Editor.RowAbovePressed += (_, press) =>
            {
                WorkIn(group);
                ActivateSignpost(press.Word, press.Line);
            };
        });
    }

    /// <summary>Whether usage counts over declarations show now.</summary>
    private bool SignpostsOn => SettingsKept.Value.ShowUsageCounts;

    /// <summary>Another file shown, or none: its edits followed, the last file's no longer, and its counts
    /// asked for once it rests there.</summary>
    private void SignpostsFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is not null ? Editor.Document : null;
        if (ReferenceEquals(text, signpostedText))
        {
            return;
        }
        if (signpostedText is not null)
        {
            signpostedText.Changed -= OnSignpostedTextChanged;
        }
        signpostedText = text;
        signpostAsking?.Cancel();
        signpostsAgain?.Stop();
        if (text is not null)
        {
            text.Changed += OnSignpostedTextChanged;
            SignpostsSoon();
        }
    }

    private void OnSignpostedTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        // The version the counts were kept by is gone: drop them now, and ask again once typing pauses.
        if (sender is TextDocument changed && ShownFile is { } open && ReferenceEquals(open.Document, changed))
        {
            SignpostStateFor(open, changed.Version);
        }
        signpostAsking?.Cancel();
        SignpostsSoon();
    }

    /// <summary>The shown file's server came up or finished its import: counts asked while it was still
    /// importing may have come back empty, so every kept count and outline is let go and asked afresh,
    /// once for each change. A casual scroll never starts a server for them.</summary>
    internal void SignpostsWhenServerChanged()
    {
        if (SourcePath is not { } path || RunningServerFor(path) is not { } client
            || signpostsHeard == (client, client.AnswersBy))
        {
            return;
        }
        signpostsHeard = (client, client.AnswersBy);
        InvalidateSignposts();
        SignpostsSoon();
    }

    /// <summary>Lets go of every kept signpost count and outline, and stops any pass in flight: what a
    /// server answered before it was ready (or before a restart) may not stand afterwards.</summary>
    internal void InvalidateSignposts()
    {
        signpostGeneration++;
        signpostAsking?.Cancel();
        foreach (OpenDocument open in documents.Values)
        {
            signpostStates.Remove(open);
        }
        ClearOutlines();
    }

    /// <summary>Lets go of a closed file's kept counts, so its reopening counts afresh.</summary>
    private void ForgetSignposts(OpenDocument document) => signpostStates.Remove(document);

    /// <summary>An open file's count state for <paramref name="version"/> now: a state of another version
    /// or generation has its counts dropped the moment it is asked for.</summary>
    private SignpostDocState SignpostStateFor(OpenDocument open, int version)
    {
        SignpostDocState state = signpostStates.GetOrCreateValue(open);
        if (state.Generation != signpostGeneration || state.Version != version)
        {
            state.Generation = signpostGeneration;
            state.Version = version;
            state.Counts.Clear();
            state.TryAnew();
        }
        return state;
    }

    /// <summary>The open file a text belongs to, where the window knows one.</summary>
    private OpenDocument? OpenFor(string path, TextDocument document) =>
        documents.TryGetValue(path, out OpenDocument? open) && ReferenceEquals(open.Document, document) ? open : null;

    /// <summary>Asks for the counts soon, when they show and a file is shown: typing, scrolling and
    /// folding pause first, and a stale pass is given up at once.</summary>
    private void SignpostsSoon()
    {
        if (SignpostsOn && Editor.IsVisible && SourcePath is not null && Language(SourcePath!) is not null)
        {
            signpostsAgain?.Restart();
        }
    }

    /// <summary>The settings' usage counts taken in: shown again where they turned on, every row gone
    /// (and every ask cancelled) where they turned off.</summary>
    private void FollowUsageCounts(Shell.Settings.AppSettings settings)
    {
        if (settings.ShowUsageCounts == usageCountsOn && settings.ShowUsageCounts)
        {
            return;
        }
        usageCountsOn = settings.ShowUsageCounts;
        if (!usageCountsOn)
        {
            signpostAsking?.Cancel();
            signpostsAgain?.Stop();
            foreach (Shown held in shown.Values)
            {
                held.Decorations.SetRowsAbove([]);
            }
            return;
        }
        foreach (OpenDocument open in documents.Values)
        {
            if (signpostStates.TryGetValue(open, out SignpostDocState? state))
            {
                state.TryAnew();
            }
        }
        SignpostsSoon();
    }

    /// <summary>Completed signpost recount passes (for deterministic measurement/tests).</summary>
    internal int SignpostPassesCompleted { get; private set; }

    /// <summary>Reads one line from an open buffer (else null so disk fallback runs), for accurate declaration exclusion.</summary>
    private string? LiveLineTextAt(string pathOrUri, int line)
    {
        if (line < 0) return null;
        if (FindOpenDocument(pathOrUri) is { } doc && line < doc.Snapshot.LineCount)
        {
            return doc.Snapshot.GetLineText(line);
        }
        return null;
    }

    /// <summary>Whether the pass under way counts all that is in sight now. The rows it sets move the text, which asks for a pass as a
    /// scroll does: begun anew each time, the counts of a slow server would come later still.</summary>
    private bool IsCountingWhatIsInSight() =>
        signpostAsking is { IsCancellationRequested: false } && signpostsCounting is { } now
        && ReferenceEquals(now.Document, Editor.Document) && now.Version == now.Document.Version && now.Generation == signpostGeneration
        && InSight(now.Declarations, now.Document).SequenceEqual(now.InSight);

    /// <summary>One pass over the declarations on screen: their rows set from what is counted, then the
    /// uncounted among them counted in a small batch, nearest the caret first, each row set again as its
    /// count lands. A later pause with others in sight, an edit, another file or the setting off cancels this pass.</summary>
    private async Task SignpostsAsync()
    {
        if (SignpostsOn && Editor.IsVisible && IsCountingWhatIsInSight())
        {
            return;
        }
        signpostAsking?.Cancel();
        signpostsCounting = null;
        if (!SignpostsOn || SourcePath is not { } path || !Editor.IsVisible || Language(path) is null
            || RunningServerFor(path) is null)
        {
            return;
        }
        CancellationTokenSource asking = signpostAsking =
            CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        long generation = signpostGeneration;
        TextDocument document = Editor.Document;
        try
        {
            // No outline came in time, and none has been kept since: which declarations are in sight is not known.
            if (OpenFor(path, document) is { } asked && SignpostStateFor(asked, document.Version).TimedOut >= SignpostTries
                && !(cachedOutlines.TryGetValue(document, out (int Version, IReadOnlyList<SymbolRow> Rows) kept) && kept.Version == document.Version))
            {
                return;
            }
            JvmLanguageClient client = await LanguageClientAsync(path, asking.Token);
            if (!client.HasReferences)
            {
                return;
            }
            IReadOnlyList<SymbolRow> outline = await SignpostOutlineAsync(path, document, client, generation, asking.Token);
            if (asking.IsCancellationRequested || generation != signpostGeneration || !SignpostsOn || SourcePath != path
                || !ReferenceEquals(Editor.Document, document) || Decorated(document) is not { } decorations
                || OpenFor(path, document) is not { } open)
            {
                return;
            }
            TextSnapshot snapshot = document.Snapshot;
            int version = document.Version;
            SignpostDocState state = SignpostStateFor(open, version);
            SignpostRules rules = new(outline, snapshot, path);
            List<SymbolRow> declarations = [.. outline.Where(rules.Heads)];
            List<SymbolRow> inSight = InSight(declarations, document);
            signpostsCounting = (document, version, generation, declarations, inSight);
            SetSignpostRows(document, snapshot, state, path, inSight, rules, decorations);
            int tried = state.Tried.Count;
            state.Tried.UnionWith(inSight.Select(SymbolKey));
            if (state.Tried.Count > tried)
            {
                state.TimedOut = 0;
            }
            if (state.TimedOut >= SignpostTries)
            {
                return;
            }
            int caretLine = Editor.CaretPosition.Line;
            // Bounded batches, nearest the caret first, until every declaration in sight is counted:
            // more in sight than one batch holds asks for the next batch in this pass, not on the next pause.
            while (!asking.IsCancellationRequested && generation == signpostGeneration)
            {
                List<SymbolRow> uncounted = [.. inSight
                    .Where(row => !state.Counts.ContainsKey(SymbolKey(row)))
                    .OrderBy(row => Math.Abs(row.Position.Line - caretLine))
                    .ThenBy(row => row.Position.Line)
                    .ThenBy(row => row.Position.Column)
                    .Take(SignpostsAtOnce)];
                if (uncounted.Count == 0)
                {
                    break;
                }
                for (int at = 0; at < uncounted.Count && !asking.IsCancellationRequested; at += SignpostsInFlight)
                {
                    List<SymbolRow> batch = uncounted.Skip(at).Take(SignpostsInFlight).ToList();
                    await Task.WhenAll(batch.Select(row => CountSignpostAsync(
                        client, path, document, snapshot, version, state, generation, row, rules, asking.Token)));
                    if (asking.IsCancellationRequested || generation != signpostGeneration || !SignpostsOn || SourcePath != path
                        || !ReferenceEquals(Editor.Document, document) || !ReferenceEquals(document.Snapshot, snapshot))
                    {
                        return;
                    }
                    SetSignpostRows(document, snapshot, state, path, inSight, rules, decorations);
                }
            }
            if (!asking.IsCancellationRequested && generation == signpostGeneration)
            {
                SignpostPassesCompleted++;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or InvalidDataException)
        {
            // The rows shown stay; the next pause asks again.
        }
        catch (TimeoutException)
        {
            // Nothing may come that would ask again: the server is as it was, and so is the text. One that never answers is not asked for ever.
            if (!asking.IsCancellationRequested && generation == signpostGeneration && OpenFor(path, document) is { } open
                && ++SignpostStateFor(open, document.Version).TimedOut < SignpostTries)
            {
                SignpostsSoon();
            }
        }
        finally
        {
            if (ReferenceEquals(signpostAsking, asking))
            {
                signpostAsking = null;
                signpostsCounting = null;
            }
            asking.Dispose();
        }
    }

    /// <summary>A file's declarations as its outline stands for its text now: the outline the navigation
    /// bar kept for this version where it has one, else asked of its running server and kept with it.</summary>
    private async Task<IReadOnlyList<SymbolRow>> SignpostOutlineAsync(string path, TextDocument document, JvmLanguageClient client, long generation, CancellationToken cancel)
    {
        if (cachedOutlines.TryGetValue(document, out (int Version, IReadOnlyList<SymbolRow> Rows) cached) && cached.Version == document.Version)
        {
            return cached.Rows;
        }
        int askedVersion = document.Version;
        JsonElement answer = await client.RequestAsync("textDocument/documentSymbol",
            new { textDocument = new { uri = new Uri(path).AbsoluteUri } }, cancel);
        IReadOnlyList<SymbolRow> rows = DocumentSymbols(answer, path);
        if (document.Version == askedVersion && generation == signpostGeneration)
        {
            cachedOutlines[document] = (askedVersion, rows);
        }
        return rows;
    }

    /// <summary>Counts one declaration: its usages without its declaration (references asked for without
    /// it, any place still given for it removed against its definition), and its implementations where
    /// the word applies. Kept by its file and version, so it is counted once for that text.</summary>
    private async Task CountSignpostAsync(JvmLanguageClient client, string path, TextDocument document, TextSnapshot snapshot,
        int version, SignpostDocState state, long generation, SymbolRow row, SignpostRules rules, CancellationToken cancel)
    {
        (int Line, int Column) at = (row.Position.Line, row.Position.Column);
        IReadOnlyList<JvmLocation> references = await client.ReferencesAsync(path, at.Line, at.Column, includeDeclaration: false, cancel);
        IReadOnlyList<JvmLocation> definitions = [];
        try
        {
            definitions = await client.DefinitionLocationsAsync(path, at.Line, at.Column, cancel);
        }
        // Without them the declaration would be counted as a usage.
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or InvalidDataException)
        {
            // No definition answer: what the server left out on includeDeclaration: false stands.
        }
        int usages = Distinct(JvmNavigation.ExcludeDeclaration(references, definitions, LiveLineTextAt));
        int? implementations = null;
        if (client.HasImplementation && rules.CanBeImplemented(row))
        {
            implementations = Distinct(await client.ImplementationAsync(path, at.Line, at.Column, cancel));
        }
        OpenDocument? open = OpenFor(path, document);
        if (!cancel.IsCancellationRequested && generation == signpostGeneration && document.Version == version
            && ReferenceEquals(document.Snapshot, snapshot) && open is not null
            && ReferenceEquals(SignpostStateFor(open, version), state))
        {
            state.Counts[SymbolKey(row)] = (usages, implementations);
        }
    }

    /// <summary>How many distinct places a list of locations names.</summary>
    private static int Distinct(IReadOnlyList<JvmLocation> locations) =>
        locations.Select(location => (location.LocalPath ?? location.Uri, location.Line, location.Column, location.EndLine, location.EndColumn))
            .Distinct().Count();

    /// <summary>The declarations in or near what the editors showing the file show (twenty lines past
    /// either end, a folded line in none), nearest the caret kept in file order for their rows: every
    /// split showing the file widens what is in sight.</summary>
    private List<SymbolRow> InSight(List<SymbolRow> declarations, TextDocument document)
    {
        List<(int First, int Last)> runs = [];
        foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => ReferenceEquals(g.Editor.Document, document)))
        {
            group.Editor.AddLinesShown(SignpostsBeyond, runs);
        }
        if (runs.Count == 0)
        {
            return declarations;
        }
        return [.. declarations.Where(row => runs.Any(run => row.Position.Line >= run.First && row.Position.Line <= run.Last))];
    }

    /// <summary>Rows above the declarations in sight: each worded from its count where counted, saying
    /// nothing yet ("…") where its count is on its way, at its name's offset. A main the launcher starts has
    /// no row until something is counted for it: nothing calling it does not mean it goes unused.</summary>
    private void SetSignpostRows(TextDocument document, TextSnapshot snapshot, SignpostDocState state, string path,
        IReadOnlyList<SymbolRow> declarations, SignpostRules rules, DocumentDecorations decorations)
    {
        if (document.Version != state.Version || state.Generation != signpostGeneration
            || !ReferenceEquals(document.Snapshot, snapshot) || !SignpostsOn)
        {
            return;
        }
        List<RowAbove> rows = [];
        foreach (SymbolRow row in declarations)
        {
            int offset = snapshot.GetOffset(new TextPosition(
                Math.Clamp(row.Position.Line, 0, Math.Max(0, snapshot.LineCount - 1)), row.Position.Column));
            List<RowAboveWord> words = [];
            bool launched = rules.IsLaunched(row);
            if (state.Counts.TryGetValue(SymbolKey(row), out (int Usages, int? Implementations) counted))
            {
                if (counted.Usages > 0 || !launched)
                {
                    words.Add(new RowAboveWord(SignpostText.Usages(counted.Usages), Word(SignpostKind.Usages, path, row)));
                }
                if (counted.Implementations is { } implementations && (implementations > 0 || !launched))
                {
                    words.Add(new RowAboveWord(SignpostText.Implementations(implementations), Word(SignpostKind.Implementations, path, row)));
                }
            }
            else if (!launched)
            {
                words.Add(new RowAboveWord("…"));
            }
            if (words.Count > 0)
            {
                rows.Add(new RowAbove(offset, words));
            }
        }
        decorations.SetRowsAbove([.. rows.OrderBy(r => r.Offset)]);
    }

    /// <summary>A declaration's word data, as its row holds it.</summary>
    private static SignpostWord Word(SignpostKind kind, string path, SymbolRow row) =>
        new(kind, path, row.Position.Line, row.Position.Column, row.End?.Column ?? row.Position.Column + row.Name.Length, row.Name);

    /// <summary>Where a declaration's count is kept within its file's state for its version: by where its
    /// name stands and what it is called. The file and version are the state's, not the key's.</summary>
    private static string SymbolKey(SymbolRow row) =>
        $"{row.Position.Line}:{row.Position.Column}:{row.Kind}:{row.Name}";

    /// <summary>A press on a signpost's word: its usages listed in the Show Usages popup for its
    /// declaration, its implementations gone to (listed in the Find window where there are several).
    /// <paramref name="rowLine"/> is the line the row stands above now, where the press named one: an edit
    /// since the row was set may have moved its declaration, and the word's kept place is then stale.</summary>
    internal void ActivateSignpost(RowAboveWord word, int? rowLine = null)
    {
        if (word.Data is not SignpostWord data)
        {
            return;
        }
        if (SourcePath is null || !PathNames.Same(data.Path, SourcePath))
        {
            // A word of another file than the one shown: its file shown first.
            if (!File.Exists(data.Path))
            {
                return;
            }
            OpenSource(data.Path);
            if (SourcePath is null || !PathNames.Same(data.Path, SourcePath))
            {
                return;
            }
        }
        TextSnapshot snapshot = Editor.Document.Snapshot;
        (TextPosition at, int anchor) = ResolveSignpost(data, snapshot, rowLine);
        if (data.Kind == SignpostKind.Usages)
        {
            IdeErrors.Observe(ShowUsagesAtAsync(data.Path, at, data.Name, anchor));
        }
        else
        {
            IdeErrors.Observe(GoToImplementationAtAsync(data.Path, at, data.Name));
        }
    }

    /// <summary>Where <paramref name="data"/>'s declaration stands in <paramref name="snapshot"/> now: the
    /// row above it, as the decorations carry it through edits, gives its current offset and line, and the
    /// name is found on that line in the live text at or from there. Falling back to the word's own place
    /// where no row or name is found, as before.</summary>
    private (TextPosition At, int Anchor) ResolveSignpost(SignpostWord data, TextSnapshot snapshot, int? rowLine)
    {
        TextPosition fallback = new(
            Math.Clamp(data.Line, 0, Math.Max(0, snapshot.LineCount - 1)), Math.Max(0, data.Column));
        int fallbackAnchor = snapshot.LineCount > 0 ? snapshot.GetOffset(fallback) : 0;
        if (snapshot.LineCount == 0 || data.Name.Length == 0)
        {
            return (fallback, fallbackAnchor);
        }
        bool foundRow = false;
        RowAbove carried = default;
        foreach (RowAbove candidate in Editor.RowsAbove)
        {
            if (candidate.Words.Any(w => Equals(w.Data, data)))
            {
                carried = candidate;
                foundRow = true;
                break;
            }
        }
        int line;
        int columnHint;
        if (foundRow)
        {
            int clamped = Math.Clamp(carried.Offset, 0, Math.Max(0, snapshot.Length - 1));
            line = snapshot.GetLineFromOffset(clamped);
            columnHint = Math.Max(0, carried.Offset - snapshot.GetLine(line).Start);
        }
        else if (rowLine is { } pressed && pressed >= 0 && pressed < snapshot.LineCount)
        {
            line = pressed;
            columnHint = Math.Max(0, data.Column);
        }
        else
        {
            return (fallback, fallbackAnchor);
        }
        string text = snapshot.GetLineText(line);
        int column = IdentifierAt(text, data.Name, columnHint) ?? IdentifierAt(text, data.Name, 0) ?? -1;
        if (column < 0)
        {
            return (fallback, fallbackAnchor);
        }
        TextPosition at = new(line, column);
        return (at, snapshot.GetOffset(at));
    }

    /// <summary>The column of <paramref name="name"/> as a whole identifier in <paramref name="line"/> at or
    /// after <paramref name="from"/>, or null where the line holds none there.</summary>
    private static int? IdentifierAt(string line, string name, int from)
    {
        for (int at = line.IndexOf(name, Math.Clamp(from, 0, line.Length), StringComparison.Ordinal);
            at >= 0;
            at = line.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            bool before = at == 0 || !IsSignpostWord(line[at - 1]);
            bool after = at + name.Length >= line.Length || !IsSignpostWord(line[at + name.Length]);
            if (before && after)
            {
                return at;
            }
        }
        return null;
    }

    private static bool IsSignpostWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
