using System.Text.Json;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Extend and Shrink Selection in the editor: each caret grows to the next wider range its language
/// server's selection-range chain names, or (where the server offers none) the syntactic chain of
/// <see cref="SelectionExpander"/>, and Shrink Selection walks back the exact selection sets Extend made, one
/// step at a time. A manual move, an edit or another file shown empties that history.</summary>
public sealed partial class EditorWindow
{
    private readonly List<SelectionSet> selectionHistory = [];
    private TextDocument? selectionFollowed;
    private TextSnapshot? selectionHistoryText;
    private bool applyingSelectionStep;
    private bool extendingSelection;

    private void AddSelectionActions()
    {
        Actions.Registry.Add(new IdeAction(A.ExtendSelection, "Extend Selection", EditorGroup,
            _ => IdeErrors.Observe(ExtendSelectionAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : null,
            Words = ["Expand Selection", "Select Word"],
        });
        Actions.Registry.Add(new IdeAction(A.ShrinkSelection, "Shrink Selection", EditorGroup, _ => ShrinkSelection())
        {
            WhyNot = _ => WhyNotShrinkSelection(),
            Words = ["Contract Selection", "Shrink Word"],
        });
        CaretsMoved += () =>
        {
            if (!applyingSelectionStep)
            {
                ClearSelectionHistory();
            }
        };
    }

    /// <summary>Another file shown, or none: its edits empty the history, and the last file's are no longer followed.</summary>
    private void SelectionFollowFile()
    {
        TextDocument? text = Editor.IsVisible ? Editor.Document : null;
        if (ReferenceEquals(text, selectionFollowed))
        {
            return;
        }
        if (selectionFollowed is not null)
        {
            selectionFollowed.Changed -= OnSelectionTextChanged;
        }
        selectionFollowed = text;
        ClearSelectionHistory();
        if (text is not null)
        {
            text.Changed += OnSelectionTextChanged;
        }
    }

    private void OnSelectionTextChanged(object? sender, DocumentChangedEventArgs e) => ClearSelectionHistory();

    private void ClearSelectionHistory()
    {
        selectionHistory.Clear();
        selectionHistoryText = null;
    }

    /// <summary>Empty the history where the text or file moved on since it was made, as an edit that left every
    /// caret where it stood would not be heard of by a SelectionChanged alone.</summary>
    private void SyncSelectionHistory()
    {
        if (selectionHistory.Count > 0 && (!ReferenceEquals(selectionFollowed, Editor.Document)
            || selectionHistoryText is { } text && !ReferenceEquals(text, Editor.Document.Snapshot)))
        {
            ClearSelectionHistory();
        }
    }

    private string? WhyNotShrinkSelection()
    {
        if (SourcePath is null || !Editor.IsVisible)
        {
            return Refusals.NoFile;
        }
        SelectionFollowFile();
        SyncSelectionHistory();
        return selectionHistory.Count == 0 ? "The selection has not been extended" : null;
    }

    /// <summary>Widens every caret's selection one step: to the smallest range of its server's selection-range
    /// chain strictly containing what it holds now, or to the next range of the syntactic chain where the server
    /// is not running, offers no selection ranges, or names none wider. The set before is kept for Shrink.</summary>
    public async Task ExtendSelectionAsync()
    {
        if (extendingSelection || SourcePath is not { } path || !Editor.IsVisible)
        {
            return;
        }
        extendingSelection = true;
        try
        {
            SelectionFollowFile();
            SyncSelectionHistory();
            CodeEditor editor = Editor;
            TextDocument document = editor.Document;
            TextSnapshot snapshot = document.Snapshot;
            SelectionSet before = Editor.Selections;
            IReadOnlyList<JvmSelectionRange?>? ranges = null;
            if (Language(path) is not null && RunningServerFor(path) is { HasSelectionRange: true })
            {
                (int Line, int Column)[] positions = [.. before.Items.Select(selection =>
                {
                    TextPosition at = snapshot.GetPosition(selection.IsEmpty ? selection.Caret : selection.Start);
                    return (at.Line, at.Column);
                })];
                try
                {
                    ranges = await LanguageSession.SelectionRangesAsync(path, positions, semanticLifetime.Token);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or InvalidDataException)
                {
                    ranges = null;
                }
            }
            if (!Shows(editor, document) || !ReferenceEquals(document.Snapshot, snapshot)
                || !Editor.Selections.SameAs(before))
            {
                return;
            }
            List<Selection> expanded = [];
            bool any = false;
            for (int i = 0; i < before.Items.Count; i++)
            {
                Selection selection = before.Items[i];
                TextRange? next = ranges is not null && i < ranges.Count && ranges[i] is { } chain
                    ? SmallestStrictlyContaining(chain, snapshot, selection.Range)
                    : null;
                next ??= SelectionExpander.NextRange(snapshot, selection.Range);
                if (next is { } wider && wider.Length > selection.Length)
                {
                    expanded.Add(Directed(selection, wider));
                    any = true;
                }
                else
                {
                    expanded.Add(selection);
                }
            }
            if (!any)
            {
                return;
            }
            selectionHistory.Add(before);
            selectionHistoryText = snapshot;
            ApplySelectionStep(SelectionSet.Create(expanded, before.PrimaryIndex));
        }
        finally
        {
            extendingSelection = false;
        }
    }

    /// <summary>Narrows every caret back to the selection set Extend Selection made before this step, or does
    /// nothing where it made none.</summary>
    public bool ShrinkSelection()
    {
        if (SourcePath is null || !Editor.IsVisible)
        {
            return false;
        }
        SelectionFollowFile();
        SyncSelectionHistory();
        if (selectionHistory.Count == 0)
        {
            return false;
        }
        SelectionSet previous = selectionHistory[^1];
        selectionHistory.RemoveAt(selectionHistory.Count - 1);
        if (selectionHistory.Count == 0)
        {
            selectionHistoryText = null;
        }
        ApplySelectionStep(previous);
        return true;
    }

    /// <summary>The smallest chain range, the chain walked from the inside out, that strictly contains
    /// <paramref name="current"/>; null where none is wider.</summary>
    private static TextRange? SmallestStrictlyContaining(JvmSelectionRange chain, TextSnapshot snapshot, TextRange current)
    {
        TextRange? best = null;
        for (JvmSelectionRange? node = chain; node is not null; node = node.Parent)
        {
            int start = snapshot.GetOffset(new TextPosition(node.StartLine, node.StartColumn));
            int end = snapshot.GetOffset(new TextPosition(node.EndLine, node.EndColumn));
            if (end < start)
            {
                continue;
            }
            TextRange range = TextRange.FromBounds(start, end);
            if (range.Start <= current.Start && range.End >= current.End && range.Length > current.Length
                && (best is null || range.Length < best.Value.Length))
            {
                best = range;
            }
        }
        return best;
    }

    /// <summary>A widened selection keeping the direction of the one it widens: the caret ends where it pointed.</summary>
    private static Selection Directed(Selection selection, TextRange range) =>
        selection.Caret >= selection.Anchor ? new Selection(range.Start, range.End) : new Selection(range.End, range.Start);

    /// <summary>Puts a selection Extend or Shrink made in place, without its arriving counting as a manual move
    /// that would empty the history it belongs to.</summary>
    private void ApplySelectionStep(SelectionSet selections)
    {
        applyingSelectionStep = true;
        try
        {
            Editor.Selections = selections;
        }
        finally
        {
            applyingSelectionStep = false;
        }
    }
}
