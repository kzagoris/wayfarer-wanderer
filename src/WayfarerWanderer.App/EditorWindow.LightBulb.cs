// From Passenger ebfb2ddc src/Passenger.App/CSharp/FixMarks.cs, MIT (notices/Passenger/LICENSE).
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

    /// <summary>What the bulb is asked for: the server asked, a file's text (its very snapshot), the caret and its anchor
    /// in it, and the problems the caret's line shows. Nothing is asked again while these are the same.</summary>
    private sealed record BulbKey(JvmLanguageClient Client, string Path, TextSnapshot Text, int Anchor, int Caret,
        (MarkerKind Kind, string? Code, string Message, int Start, int End)[] Problems)
    {
        public bool Matches(BulbKey other) =>
            ReferenceEquals(Client, other.Client) && PathNames.Same(Path, other.Path) && ReferenceEquals(Text, other.Text)
            && Anchor == other.Anchor && Caret == other.Caret && Problems.SequenceEqual(other.Problems);
    }

    /// <summary>The question out with the server, <see cref="AtOnce"/> where an outline it brings waits no longer
    /// rest.</summary>
    private sealed record BulbQuestion(BulbKey Key, CancellationTokenSource Cancel)
    {
        public bool AtOnce { get; set; }
    }

    private Debounce? bulbRest;
    private Debounce? bulbLonger;
    private BulbQuestion? bulbAsking;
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
    private readonly List<(BulbKey Key, BulbOutcome Outcome)> bulbAnswers = [];
    private TextDocument? bulbText;
    private DocumentDecorations? bulbDecorations;

    /// <summary>How many times the list itself is being asked for, its answer not yet come.</summary>
    private int bulbListings;

    /// <summary>Whether a completion list was open when the bulb last heard of it.</summary>
    private bool bulbCompleting;

    /// <summary>Whether the window has closed, after which nothing is waited for or asked.</summary>
    private bool bulbGone;

    private FixesMarked bulbMarked = FixesMarked.FixesAndRefactorings;

    /// <summary>The shown file's server, and whether it was ready, when the bulb last heard of it.</summary>
    private (JvmLanguageClient? Client, (bool Ready, long Model) By) bulbHeard;

    private void AddLightBulb()
    {
        bulbMarked = SettingsKept.Value.MarkFixes;
        bulbRest = new Debounce(LightBulbDelay, () => AskLightBulbAsync(atOnce: false));
        bulbLonger = new Debounce(LightBulbRefactoringDelay, () =>
        {
            ShowLightBulb(false);
            return Task.CompletedTask;
        });
        CaretsMoved += LightBulbMoved;
        splits.ForEachEditor(editor => editor.GotFocus += (_, _) => AskLightBulbOnceRested());
        Closed += (_, _) => DisposeLightBulb();
    }

    /// <summary>The bulb while it stands: its mark, the line (from zero) it stands beside and whether it is lit; for
    /// tests.</summary>
    public (Control Mark, int Line, bool Lit)? LightBulbStanding =>
        bulbLine is { } at ? (bulbMark!, at, bulbIcon!.DataKey == IconKeys.Fix) : null;

    /// <summary>Whether a rest before the bulb is asked for, or shown unlit, is under way; for tests.</summary>
    internal bool LightBulbWaits => bulbRest?.IsWaiting == true || bulbLonger?.IsWaiting == true;

    /// <summary>The caret's rest held open until let go, for a test of what stands before the bulb is asked for.</summary>
    internal IDisposable HoldLightBulbRest() => bulbRest!.HoldOpen();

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
        LightBulbEdited();
    }

    /// <summary>The text changed: what was answered for the one before can never be asked for again, so it goes with
    /// the bulb.</summary>
    private void OnLightBulbTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        ForgetOldLightBulbAnswers();
        LightBulbEdited();
    }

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
            AskLightBulbOnceRested();
        }
        else if (bulbLine is null)
        {
            IdeErrors.Observe(AskLightBulbAsync(atOnce: true));
        }
    }

    /// <summary>The completion list was shown, narrowed or closed, as it is at many a key with none open: no bulb stands
    /// beside an open one, and it is asked for again once one has closed.</summary>
    private void LightBulbHearCompletion()
    {
        bool open = completionPopup is { IsOpen: true };
        if (bulbCompleting != open)
        {
            bulbCompleting = open;
            AskLightBulbOnceRested();
        }
    }

    /// <summary>The shown file's server came up, finished its import, began another, or went: what the last one answered no
    /// longer holds, and the bulb is asked for again, or goes with its server. None is started for it.</summary>
    private void LightBulbWhenServerChanged()
    {
        JvmLanguageClient? client = SourcePath is { } path ? RunningServerFor(path) : null;
        (JvmLanguageClient?, (bool, long)) now = (client, client?.AnswersBy ?? default);
        if (bulbHeard == now)
        {
            return;
        }
        bulbHeard = now;
        bulbAnswers.Clear();
        AskLightBulbOnceRested();
    }

    /// <summary>The server the bulb asks, where one may stand: Settings leaves it on, the file takes changes and is one a
    /// running, ready server offers actions in, no bookmark was just set on the line, and neither a completion list nor
    /// the list itself is open or asked for.</summary>
    private JvmLanguageClient? LightBulbServer() =>
        !bulbGone && bulbMarked != FixesMarked.Never && !bulbToggled && bulbListings == 0 && QuickFixesShown is null
        && completionPopup is not { IsOpen: true } && SourcePath is { } path && Editor.IsVisible && !Editor.IsReadOnly
        && RunningServerFor(path) is { IsReady: true, HasCodeActions: true } client ? client : null;

    /// <summary>Waits for the caret to rest, where a bulb may stand (<see cref="LightBulbServer"/>): elsewhere, in plain
    /// text say, no pause starts and the bulb goes. A question out for what stands now is left to answer.</summary>
    private void AskLightBulbOnceRested()
    {
        if (LightBulbServer() is null)
        {
            DropLightBulb();
            return;
        }
        if (Editor.IsInSnippet)
        {
            HideLightBulb();
        }
        if (bulbAsking is { } asking && LightBulbKeyHere() is { } here && here.Matches(asking.Key))
        {
            return;
        }
        CancelLightBulbQuestion();
        bulbLonger?.Stop();
        bulbRest?.Restart();
    }

    private void CancelLightBulbQuestion()
    {
        bulbAsking?.Cancel.Cancel();
        bulbAsking = null;
    }

    /// <summary>The bulb gone, with its question and its rests.</summary>
    private void DropLightBulb()
    {
        CancelLightBulbQuestion();
        bulbRest?.Stop();
        HideLightBulb();
    }

    private void HideLightBulb()
    {
        bulbLonger?.Stop();
        if (bulbLine is not null)
        {
            bulbLine = null;
            if (bulbMark is not null)
            {
                Editor.Stand(bulbMark, splits.Active.Bookmarks, null);
                // Stand hides the control but leaves it parented. The next request
                // can belong to a different group's gutter.
                (bulbMark.Parent as Panel)?.Children.Remove(bulbMark);
            }
        }
    }

    /// <summary>Asks what Show Context Actions offers at the caret and shows the bulb as that says, an unlit one after
    /// its longer rest but where it comes <paramref name="atOnce"/>. Nothing is asked again for the same text, caret
    /// and problems, the question before is cancelled, and an answer for an older text, caret or file never shows.</summary>
    private async Task AskLightBulbAsync(bool atOnce)
    {
        using IDisposable held = BackgroundWork.Scope();
        if (bulbGone || !Editor.IsFocused)
        {
            return;
        }
        if (Editor.IsInSnippet || QuickFixAsk() is not { } ask || LightBulbKeyOf(ask) is not { } key)
        {
            DropLightBulb();
            return;
        }
        bulbRest?.Stop();
        bulbCame = (key.Text, LightBulbBookmarkHere());
        bulbAskedProblems = key.Problems;
        if (bulbAsking is { } before && before.Key.Matches(key))
        {
            before.AtOnce |= atOnce;
            return;
        }
        CancelLightBulbQuestion();
        int known = bulbAnswers.FindIndex(answer => answer.Key.Matches(key));
        if (known >= 0)
        {
            ApplyLightBulbOutcome(bulbAnswers[known].Outcome, atOnce);
            return;
        }
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        BulbQuestion question = new(key, cancel) { AtOnce = atOnce };
        bulbAsking = question;
        IReadOnlyList<QuickFix>? fixes = null;
        bool current;
        try
        {
            fixes = await AskQuickFixesAsync(ask.Path, ask.Document, ask.Range, ask.Problems, startServer: false, cancel.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            // The bulb shows nothing where the list would say why it has nothing.
        }
        finally
        {
            current = ReferenceEquals(bulbAsking, question);
            if (current)
            {
                bulbAsking = null;
            }
        }
        if (!current)
        {
            return;
        }
        if (fixes is null || Editor.IsInSnippet || LightBulbKeyHere() is not { } here || !here.Matches(key))
        {
            HideLightBulb();
            return;
        }
        BulbOutcome outcome = LightBulbOutcomeOf(fixes, ask.Problems.Count > 0);
        ForgetOldLightBulbAnswers();
        bulbAnswers.Insert(0, (key, outcome));
        if (bulbAnswers.Count > 8)
        {
            bulbAnswers.RemoveAt(8);
        }
        ApplyLightBulbOutcome(outcome, question.AtOnce);
    }

    /// <summary>What the list's actions make of the bulb: lit where the line shows a problem and one of them fixes it, an
    /// outline where one reworks the code. Suppressions and source actions, which servers offer nearly everywhere, count
    /// for neither.</summary>
    private static BulbOutcome LightBulbOutcomeOf(IReadOnlyList<QuickFix> fixes, bool problems)
    {
        List<QuickFix> telling = [.. fixes.Where(fix => !fix.Suppresses && !fix.IsSource)];
        return telling.Count == 0 ? BulbOutcome.None
            : problems && telling.Any(fix => fix.FixesProblem) ? BulbOutcome.Fixes : BulbOutcome.Refactorings;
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
        bulbLonger?.Restart();
    }

    /// <summary>The bulb beside the caret's line: lit in the gutter's gold (a tracepoint's), or an outline as quiet as
    /// a line number, over the gutter's own ground so nothing of a bookmark it stands over shows round it.</summary>
    private void ShowLightBulb(bool fixes)
    {
        if (LightBulbServer() is null)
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
            bulbButton = ToolButtons.Small(AppActions.QuickFix, bulbIcon, "Show Context Actions", _ => IdeErrors.Observe(ShowQuickFixesAsync()));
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
        Editor.Stand(bulbMark, splits.Active.Bookmarks, bulbLine);
    }

    /// <summary>The person asked for the list itself, by its key or the bulb: the bulb goes at once with any question of
    /// it, its tip away until that list has closed.</summary>
    private void LightBulbListAsked()
    {
        bulbListings++;
        if (bulbButton is not null)
        {
            ToolTip.SetIsOpen(bulbButton, false);
            ToolTip.SetServiceEnabled(bulbButton, false);
        }
        DropLightBulb();
    }

    /// <summary>The list asked for has opened, or had nothing to show.</summary>
    private void LightBulbListAnswered()
    {
        bulbListings--;
        LightBulbListEnded();
    }

    /// <summary>No list is open or asked for any more, however it closed: the bulb may be asked for again as the caret
    /// rests.</summary>
    private void LightBulbListEnded()
    {
        if (bulbListings > 0 || QuickFixesShown is not null)
        {
            return;
        }
        if (bulbButton is not null)
        {
            ToolTip.SetServiceEnabled(bulbButton, true);
        }
        AskLightBulbOnceRested();
    }

    /// <summary>Lets go of the answers for texts no longer shown as they were: edited since, or closed.</summary>
    private void ForgetOldLightBulbAnswers() =>
        bulbAnswers.RemoveAll(answer => !ReferenceEquals(FindOpenDocument(answer.Key.Path)?.Snapshot, answer.Key.Text));

    private void DisposeLightBulb()
    {
        bulbGone = true;
        DropLightBulb();
        bulbAnswers.Clear();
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

    /// <summary>What the bulb would be asked for now; null where none may stand.</summary>
    private BulbKey? LightBulbKeyHere() => QuickFixAsk() is { } ask ? LightBulbKeyOf(ask) : null;

    private BulbKey? LightBulbKeyOf((string Path, TextDocument Document, TextRange Range, IReadOnlyList<Marker> Problems, int Caret) ask) =>
        LightBulbServer() is { } client
            ? new BulbKey(client, ask.Path, ask.Document.Snapshot, Editor.Selections.Primary.Anchor, ask.Caret, LightBulbSignature(ask.Problems))
            : null;

    /// <summary>The problems QuickFixAsk decides for the caret now, as they were asked for.</summary>
    private (MarkerKind Kind, string? Code, string Message, int Start, int End)[] LightBulbProblemsHere() =>
        QuickFixAsk() is { } ask ? LightBulbSignature(ask.Problems) : [];

    private static (MarkerKind Kind, string? Code, string Message, int Start, int End)[] LightBulbSignature(
        IReadOnlyList<Marker> problems) =>
        [.. problems.Select(marker => (marker.Kind, marker.Code, marker.Message, marker.Range.Start, marker.Range.End))];
}
