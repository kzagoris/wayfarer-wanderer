using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The light bulb in the gutter beside the caret's line where Show Context Actions lists something, a click on
/// it opening that list: lit in the gutter's gold where one of them fixes a problem the line shows, a quiet outline
/// where there are refactorings alone. What is offered is asked as the list asks it (<see cref="QuickFixesAsync"/> over
/// <see cref="QuickFixAsk"/>), once the caret has rested (the outline a second later), for the editor with the keys
/// alone, the question dropped as the caret moves or the text changes and cancelled by the next; none shows in a file
/// that takes no change, in plain text, while its language server is not running and ready (none is started for it), or
/// while a completion list, a snippet or the list itself is open. It stands in the bookmarks' strip: lit, over a
/// bookmark there while it shows; unlit, giving way to one. Settings' Show a light bulb beside the caret's line
/// governs it.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long the caret rests before what Show Context Actions has there is asked for, for the bulb.</summary>
    internal static TimeSpan LightBulbDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long after that answer before the bulb shows unlit, where it has refactorings alone: most lines
    /// have, so the gutter keeps still through the pauses of typing and of reading line by line.</summary>
    internal static TimeSpan LightBulbRefactoringDelay { get; set; } = TimeSpan.FromMilliseconds(1000);

    private enum BulbOutcome
    {
        None,
        Fixes,
        Refactorings,
    }

    /// <summary>What was last asked for, as it stands: a file's text (its very snapshot), the caret and its anchor in
    /// it, and the problems the caret's line showed. Nothing is asked again for the same text, caret and problems.</summary>
    private sealed class BulbAsk(string path, TextSnapshot text, int anchor, int caret,
        (MarkerKind Kind, string? Code, string Message, int Start, int End)[] problems)
    {
        public bool Matches(BulbAsk other) =>
            PathNames.Same(Path, other.Path) && ReferenceEquals(Text, other.Text) && Anchor == other.Anchor
            && Caret == other.Caret && Problems.SequenceEqual(other.Problems);

        public string Path { get; } = path;

        public TextSnapshot Text { get; } = text;

        public int Anchor { get; } = anchor;

        public int Caret { get; } = caret;

        public (MarkerKind Kind, string? Code, string Message, int Start, int End)[] Problems { get; } = problems;
    }

    private Debounce? bulbRest;
    private Debounce? bulbLonger;
    private CancellationTokenSource? bulbAsking;
    private RowIcon? bulbIcon;
    private Border? bulbMark;
    private Button? bulbButton;

    /// <summary>The line the bulb stands beside, while it shows.</summary>
    private int? bulbLine;

    /// <summary>The bookmark on the caret's line as the caret came there, a numbered one by its digit, and the text it
    /// came there in: one toggled in that text since takes the bulb away until the caret moves.</summary>
    private (TextSnapshot? Text, char? Bookmark) bulbCame;
    private bool bulbToggled;

    /// <summary>The problems the caret's line showed as its offers were last asked for.</summary>
    private (MarkerKind Kind, string? Code, string Message, int Start, int End)[] bulbAskedProblems = [];

    /// <summary>What was asked for and what it answered, newest first, a handful kept: the caret resting again on a
    /// place asked before asks nothing there.</summary>
    private readonly List<(BulbAsk Key, BulbOutcome Outcome)> bulbAnswers = [];
    private TextDocument? bulbText;
    private DocumentDecorations? bulbDecorations;

    /// <summary>Whether the person has asked for the list itself, whose opening drops the bulb.</summary>
    private bool bulbListing;

    /// <summary>Whether a completion list is open over the caret, where no bulb stands.</summary>
    private bool bulbCompleting;

    private FixesMarked bulbMarked = FixesMarked.FixesAndRefactorings;

    /// <summary>The shown file's server, and whether it was ready, when its bulb was last asked for its sake.</summary>
    private (JvmLanguageClient? Client, bool Ready) bulbHeard;

    private void AddLightBulb()
    {
        bulbMarked = SettingsKept.Value.MarkFixes;
        bulbRest = new Debounce(LightBulbDelay, () => AskLightBulbAsync(atOnce: false));
        bulbLonger = new Debounce(LightBulbRefactoringDelay, () =>
        {
            ShowLightBulb(false);
            return Task.CompletedTask;
        });
        Editor.SelectionChanged += (_, _) => LightBulbMoved();
        Editor.GotFocus += (_, _) => AskLightBulbOnceRested();
        Closed += (_, _) => DisposeLightBulb();
    }

    /// <summary>The bulb while it stands: its mark, the line (from zero) it stands beside and whether it is lit; for
    /// tests.</summary>
    public (Control Mark, int Line, bool Lit)? LightBulbStanding =>
        bulbLine is { } at ? (bulbMark!, at, bulbIcon!.DataKey == IconKeys.Fix) : null;

    /// <summary>Settings' light bulb taken in: where it changed, the bulb goes and is asked for again as it now
    /// stands.</summary>
    private void FollowLightBulb(AppSettings next)
    {
        if (next.MarkFixes == bulbMarked)
        {
            return;
        }
        bulbMarked = next.MarkFixes;
        LightBulbEdited();
    }

    /// <summary>Another file shown, or none: its edits and problems followed, the last file's no longer, and the bulb
    /// gone until the caret rests in the new one.</summary>
    private void LightBulbFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is not null ? Editor.Document : null;
        DocumentDecorations? decorations = text is null ? null : Editor.Decorations;
        if (!ReferenceEquals(text, bulbText))
        {
            if (bulbText is not null)
            {
                bulbText.Changed -= OnLightBulbTextChanged;
            }
            bulbText = text;
            if (text is not null)
            {
                text.Changed += OnLightBulbTextChanged;
            }
        }
        if (!ReferenceEquals(decorations, bulbDecorations))
        {
            if (bulbDecorations is not null)
            {
                bulbDecorations.Changed -= OnLightBulbDecorationsChanged;
            }
            bulbDecorations = decorations;
            if (decorations is not null)
            {
                decorations.Changed += OnLightBulbDecorationsChanged;
            }
        }
        bulbToggled = false;
        bulbCame = (text?.Snapshot, text is null ? null : LightBulbBookmarkHere());
        bulbAskedProblems = [];
        HideLightBulb();
        bulbAsking?.Cancel();
        bulbAsking = null;
        AskLightBulbOnceRested();
    }

    private void OnLightBulbTextChanged(object? sender, DocumentChangedEventArgs e) => LightBulbEdited();

    private void OnLightBulbDecorationsChanged(object? sender, DecorationKind kind)
    {
        if (kind == DecorationKind.Markers)
        {
            LightBulbMarked();
        }
        else if (kind == DecorationKind.Bookmarks)
        {
            LightBulbBookmarked();
        }
    }

    /// <summary>The caret moved: a bulb of another line goes at once, the line's own staying until the place the caret
    /// rests at answers.</summary>
    private void LightBulbMoved()
    {
        if (bulbLine is { } marked && marked != Editor.CaretPosition.Line)
        {
            HideLightBulb();
        }
        bulbToggled = false;
        bulbCame = (Editor.Document.Snapshot, LightBulbBookmarkHere());
        AskLightBulbOnceRested();
    }

    /// <summary>What the bulb was asked for no longer stands: it goes, and is asked for again once the caret rests.</summary>
    private void LightBulbEdited()
    {
        HideLightBulb();
        AskLightBulbOnceRested();
    }

    /// <summary>The file's problems were reported anew: asked again where the caret's line shows others than it did,
    /// but within an edit, which asks again itself.</summary>
    private void LightBulbMarked()
    {
        if (StandsInBulbText(bulbCame.Text) && !LightBulbProblemsHere().SequenceEqual(bulbAskedProblems))
        {
            AskLightBulbOnceRested();
        }
    }

    /// <summary>The file's bookmarks changed: one set or numbered on the caret's line takes the bulb away, and one
    /// taken off it lets a bulb that gave way to it back at once. One an edit moved is none of these, told before the
    /// caret went through the edit.</summary>
    private void LightBulbBookmarked()
    {
        if (!StandsInBulbText(bulbCame.Text))
        {
            return;
        }
        char? here = LightBulbBookmarkHere();
        if (here == bulbCame.Bookmark)
        {
            return;
        }
        bulbCame.Bookmark = here;
        bulbToggled = here is not null;
        if (bulbToggled)
        {
            HideLightBulb();
        }
        else if (bulbLine is null && bulbMarked != FixesMarked.Never && !Editor.IsReadOnly)
        {
            IdeErrors.Observe(AskLightBulbAsync(atOnce: true));
        }
    }

    /// <summary>A completion list opened over the caret, or closed, as it does at many a key with none open.</summary>
    private void LightBulbCompleting(bool open)
    {
        if (bulbCompleting == open)
        {
            return;
        }
        bulbCompleting = open;
        if (open)
        {
            LightBulbEdited();
        }
        else
        {
            AskLightBulbOnceRested();
        }
    }

    /// <summary>The shown file's server came up or finished its import: asked for again, once for each. A casual caret
    /// move never starts a server for it.</summary>
    private void LightBulbWhenServerChanged()
    {
        if (SourcePath is not { } path || RunningServerFor(path) is not { } client
            || bulbHeard == (client, client.IsReady))
        {
            return;
        }
        bulbHeard = (client, client.IsReady);
        if (client.IsReady)
        {
            AskLightBulbOnceRested();
        }
    }

    /// <summary>Waits for the caret to rest, where a bulb may stand: Settings leaves it on, a file no language server
    /// reads (plain text) starts no pause at all, and a server still starting is waited for rather than started.</summary>
    private void AskLightBulbOnceRested()
    {
        bulbAsking?.Cancel();
        bulbAsking = null;
        bulbLonger?.Stop();
        if (bulbListing || QuickFixesShown is not null || bulbCompleting || completionPopup?.IsOpen == true)
        {
            bulbRest?.Stop();
            return;
        }
        if (bulbMarked != FixesMarked.Never && SourcePath is { } path && Editor.IsVisible && !Editor.IsReadOnly
            && !bulbToggled && Language(path) is not null && RunningServerFor(path) is { IsReady: true })
        {
            (bulbRest ??= new Debounce(LightBulbDelay, () => AskLightBulbAsync(atOnce: false))).Restart();
            return;
        }
        bulbRest?.Stop();
        HideLightBulb();
    }

    private void HideLightBulb()
    {
        bulbLonger?.Stop();
        if (bulbLine is not null)
        {
            bulbLine = null;
            if (bulbMark is not null && bookmarksColumn is not null)
            {
                Editor.Stand(bulbMark, bookmarksColumn, null);
            }
        }
    }

    /// <summary>Asks what Show Context Actions offers at the caret and shows the bulb as that says, an unlit one after
    /// its longer rest but where it comes <paramref name="atOnce"/>. Nothing is asked again for the same text, caret
    /// and problems, and an answer for an older text, caret or file never shows.</summary>
    private async Task AskLightBulbAsync(bool atOnce)
    {
        using IDisposable held = BackgroundWork.Scope();
        if (!Editor.IsFocused || bulbToggled)
        {
            return;
        }
        if (bulbListing || QuickFixesShown is not null)
        {
            HideLightBulb();
            return;
        }
        if (QuickFixAsk() is not { } ask)
        {
            HideLightBulb();
            return;
        }
        (string path, TextDocument document, TextRange range, IReadOnlyList<Marker> problems, int caret) = ask;
        if (!ReferenceEquals(Editor.Document, document) || Editor.IsInSnippet || bulbCompleting
            || completionPopup?.IsOpen == true || RunningServerFor(path) is not { IsReady: true })
        {
            HideLightBulb();
            return;
        }
        Selection selection = Editor.Selections.Primary;
        int anchor = selection.Anchor;
        TextSnapshot text = document.Snapshot;
        (MarkerKind Kind, string? Code, string Message, int Start, int End)[] signature = LightBulbSignature(problems);
        BulbAsk key = new(path, text, anchor, caret, signature);
        bulbCame = (text, LightBulbBookmarkHere());
        bulbAskedProblems = signature;
        foreach ((BulbAsk askedKey, BulbOutcome cached) in bulbAnswers)
        {
            if (askedKey.Matches(key))
            {
                ApplyLightBulbOutcome(cached, atOnce);
                return;
            }
        }
        CancellationTokenSource asking = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        bulbAsking = asking;
        CancellationToken token = asking.Token;
        IReadOnlyList<QuickFix>? fixes = null;
        bool failed = false;
        try
        {
            fixes = await QuickFixesAsync(path, document, range, problems, startServer: false, token);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            failed = true;
        }
        bool cancelled = token.IsCancellationRequested;
        bool superseded = !ReferenceEquals(bulbAsking, asking);
        if (!superseded)
        {
            bulbAsking = null;
        }
        asking.Dispose();
        if (failed || cancelled || superseded || fixes is null)
        {
            return;
        }
        if (bulbToggled || bulbListing || QuickFixesShown is not null)
        {
            return;
        }
        if (SourcePath != path || !ReferenceEquals(Editor.Document, document) || !ReferenceEquals(document.Snapshot, text)
            || Editor.Selections.Primary.Caret != caret || Editor.Selections.Primary.Anchor != anchor)
        {
            return;
        }
        if (Editor.IsInSnippet || bulbCompleting || completionPopup?.IsOpen == true)
        {
            HideLightBulb();
            return;
        }
        // Lit only where the caret's line shows a problem an offered action fixes, as the card's offered fix decides
        // (<see cref="QuickFix.FixesProblem"/>): an action without a kind fixing nothing shown, a suppression and a
        // source action alone leave it unlit.
        bool isFix = problems.Count > 0 && fixes.Any(fix => fix.FixesProblem);
        BulbOutcome outcome = fixes.Count == 0 ? BulbOutcome.None
            : isFix ? BulbOutcome.Fixes : BulbOutcome.Refactorings;
        bulbAnswers.RemoveAll(entry => entry.Key.Matches(key));
        bulbAnswers.Insert(0, (key, outcome));
        while (bulbAnswers.Count > 8)
        {
            bulbAnswers.RemoveAt(bulbAnswers.Count - 1);
        }
        ApplyLightBulbOutcome(outcome, atOnce);
    }

    /// <summary>Shows an answer: lit at once, unlit after its longer rest (or at once where <paramref name="atOnce"/>),
    /// none where nothing is offered or Settings leaves the outline out.</summary>
    private void ApplyLightBulbOutcome(BulbOutcome outcome, bool atOnce)
    {
        if (outcome == BulbOutcome.None || bulbMarked == FixesMarked.Never)
        {
            HideLightBulb();
            return;
        }
        bool fixes = outcome == BulbOutcome.Fixes;
        if (!fixes && bulbMarked == FixesMarked.Fixes)
        {
            HideLightBulb();
            return;
        }
        if (!fixes && LightBulbBookmarkHere() is not null)
        {
            HideLightBulb();
            return;
        }
        if (fixes || atOnce || bulbLine is not null)
        {
            ShowLightBulb(fixes);
            return;
        }
        (bulbLonger ??= new Debounce(LightBulbRefactoringDelay, () =>
        {
            ShowLightBulb(false);
            return Task.CompletedTask;
        })).Restart();
    }

    /// <summary>The bulb beside the caret's line: lit in the gutter's gold (a tracepoint's), or an outline as quiet as
    /// a line number, over the gutter's own ground so nothing of a bookmark it stands over shows round it.</summary>
    private void ShowLightBulb(bool fixes)
    {
        if (bulbMarked == FixesMarked.Never || bulbToggled || bulbListing || bookmarksColumn is null)
        {
            return;
        }
        if (!fixes && (bulbMarked == FixesMarked.Fixes || LightBulbBookmarkHere() is not null))
        {
            return;
        }
        if (bulbMark is null)
        {
            bulbIcon = new RowIcon();
            bulbButton = ToolButtons.Small(AppActions.QuickFix, bulbIcon, "Show Context Actions", _ => LightBulbClicked());
            // As far from the numbers as a bookmark's ribbon stands, its ground round it alone.
            bulbButton.Width = BookmarkColumn.StripWidth - Gaps.Hair;
            bulbButton.HorizontalAlignment = HorizontalAlignment.Left;
            bulbMark = new Border { Child = bulbButton, ClipToBounds = true };
            bulbMark.Bind(Border.BackgroundProperty, bulbMark.GetResourceObservable(TokenKeys.Editor_Gutter));
        }
        (bulbIcon!.DataKey, bulbIcon.ForegroundKey) = fixes
            ? (IconKeys.Fix, TokenKeys.Editor_Tracepoint)
            : (IconKeys.Refactoring, TokenKeys.Editor_LineNumber);
        bulbLine = Editor.CaretPosition.Line;
        Editor.Stand(bulbMark, bookmarksColumn, bulbLine);
    }

    /// <summary>The bulb clicked: the list Alt+Enter opens, under that line, its tip away until that list has closed.</summary>
    private void LightBulbClicked()
    {
        if (bulbButton is not null)
        {
            ToolTip.SetIsOpen(bulbButton, false);
            ToolTip.SetServiceEnabled(bulbButton, false);
        }
        HideLightBulb();
        IdeErrors.Observe(LightBulbClickedAsync());
    }

    private async Task LightBulbClickedAsync()
    {
        await ShowQuickFixesAsync();
        if (QuickFixesShown is null)
        {
            LightBulbListEnded();
        }
    }

    /// <summary>The person asked for the list itself: the bulb and any question of it go at once.</summary>
    private void DropLightBulbForList()
    {
        bulbListing = true;
        bulbAsking?.Cancel();
        bulbAsking = null;
        bulbRest?.Stop();
        HideLightBulb();
    }

    /// <summary>The list asked for has closed, or found nothing to list: the bulb may be asked for again as the caret
    /// rests (the same text, caret and problems ask nothing again).</summary>
    private void LightBulbListEnded()
    {
        bulbListing = false;
        if (bulbButton is not null)
        {
            ToolTip.SetServiceEnabled(bulbButton, true);
        }
        AskLightBulbOnceRested();
    }

    /// <summary>Lets go of what the bulb last asked for, so the next rest asks afresh: the list itself asked meanwhile
    /// and found nothing, so what it showed must not stand.</summary>
    private void ForgetLightBulbAsk() => bulbAnswers.Clear();

    private void DisposeLightBulb()
    {
        bulbAsking?.Cancel();
        bulbAsking = null;
        bulbRest?.Stop();
        bulbLonger?.Stop();
        if (bulbText is not null)
        {
            bulbText.Changed -= OnLightBulbTextChanged;
        }
        if (bulbDecorations is not null)
        {
            bulbDecorations.Changed -= OnLightBulbDecorationsChanged;
        }
        bulbText = null;
        bulbDecorations = null;
        bulbLine = null;
    }

    private bool StandsInBulbText(TextSnapshot? text) => text is not null && ReferenceEquals(text, Editor.Document.Snapshot);

    /// <summary>The bookmark on the caret's line: its digit, or a space for one with none; null for no bookmark.</summary>
    private char? LightBulbBookmarkHere()
    {
        LineOrdered<int> lines = Editor.Decorations.BookmarksByLine;
        int at = Editor.CaretPosition.Line;
        int first = lines.Count == 0 ? 0 : lines.From(at);
        return first < lines.Count && lines.LineOf(first) == at
            ? Editor.Decorations.BookmarkMnemonics.GetValueOrDefault(at, ' ')
            : null;
    }

    /// <summary>The problems QuickFixAsk decides for the caret now, as they were asked for.</summary>
    private (MarkerKind Kind, string? Code, string Message, int Start, int End)[] LightBulbProblemsHere() =>
        QuickFixAsk() is { } ask ? LightBulbSignature(ask.Problems) : [];

    private static (MarkerKind Kind, string? Code, string Message, int Start, int End)[] LightBulbSignature(
        IReadOnlyList<Marker> problems) =>
        [.. problems.Select(marker => (marker.Kind, marker.Code, marker.Message, marker.Range.Start, marker.Range.End))];
}
