// From Passenger 914d39e52 src/Passenger.App/MainWindow.Clipboard.cs, MIT (notices/Passenger/LICENSE): English literals;
// the texts kept in a ClipboardHistory; the editor's copies and cuts alone remembered (Wayfarer's Copy Path and Copy
// Reference copy through the shell, not the window); Cyclic Expand Word's other files cut (Wayfarer has no such action).
using Avalonia;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Paste from History (IntelliJ's Ctrl+Shift+V) and Copy Path with Line: the texts copied and cut in the editor,
/// newest first (the clipboard's own first where another program put it there), in a popup narrowed as words are typed; the
/// one chosen is pasted at the carets of the editor shown as it opened, as one undoable step, as Paste pastes, and goes on
/// the clipboard.</summary>
public sealed partial class EditorWindow
{
    private readonly ClipboardHistory clipboardHistory = new();

    /// <summary>The texts Paste from History offers, newest first.</summary>
    public ClipboardHistory ClipboardHistory => clipboardHistory;

    private void AddClipboardHistory()
    {
        splits.ForEachEditor(editor => editor.Copied += (_, copied) => clipboardHistory.Remember(copied.Text, copied.WholeLines));
        Actions.Registry.Add(new IdeAction(AppActions.PasteFromHistory, "Paste from History…", "Edit", _ => IdeErrors.Observe(ShowPasteHistoryAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file shown is read-only" : null,
            Words = ["Clipboard History", "Paste History"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.CopyPathWithLine, "Copy Path with Line", "Edit", context =>
        {
            if (PathWithLine(context) is { } place)
            {
                IdeErrors.Observe(CopyPlaceAsync(place));
            }
        })
        {
            WhyNot = WhyNotPathWithLine,
            Words = ["Copy Path with Line Number", "Copy Line Reference", "Copy Location"],
        });
    }

    private async Task CopyPlaceAsync(string text)
    {
        clipboardHistory.Remember(text, wholeLines: false);
        if (await ClipboardText.CopyAsync(this, text))
        {
            StatusText = $"Copied {text}";
        }
    }

    /// <summary>Copy Path with Line's text (<see cref="LinePlaces"/>): the place of the lines the pane with the keys shows (a
    /// diff's side, a merge's result) or the file shown, and its caret's line or its selection's lines; null where they are
    /// no file's or version's.</summary>
    internal string? PathWithLine(ActionContext context)
    {
        (string? place, CodeEditor pane) = PlaceWithKeys(context);
        return place is null ? null : LinePlaces.WithLines(place, pane.Document.Snapshot, pane.Selections.Primary);
    }

    /// <summary>Why Copy Path with Line cannot run: no file's lines are shown, or the pane with the keys shows lines of none.</summary>
    private string? WhyNotPathWithLine(ActionContext context) =>
        DiffWithKeys(context) is null && MergeWithKeys(context) is null
            ? (SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : null)
            : PlaceWithKeys(context).Place is null ? Refusals.LinesOfNoFile : null;

    /// <summary>Where the lines of the pane with the keys are, and the pane: a diff's side, a merge's result (its two other
    /// panes no file's), else the editor of the file shown.</summary>
    private (string? Place, CodeEditor Pane) PlaceWithKeys(ActionContext context)
    {
        if (DiffWithKeys(context) is { } diff)
        {
            bool left = context.Focused is Visual v && (v == diff.Left || v.FindAncestorOfType<CodeEditor>() == diff.Left)
                || !diff.Right.IsVisible || (context.Focused is null && diff.Left.IsKeyboardFocusWithin);
            return left ? (diff.Places.Left, diff.Left) : (diff.Places.Right, diff.Right);
        }
        if (MergeWithKeys(context) is { } merge)
        {
            bool result = context.Focused is Visual v && (v == merge.Result || v.FindAncestorOfType<CodeEditor>() == merge.Result)
                || (context.Focused is null && merge.Result.IsKeyboardFocusWithin);
            return result ? (merge.Place, merge.Result) : (null, merge.Result);
        }
        return (SourcePath is { } path && Editor.IsVisible ? LinePlaces.OfFile(path, Session?.Root) : null, Editor);
    }

    /// <summary>Paste from History's popup over the window, once the clipboard is read; null where the file shown changed meanwhile.</summary>
    public async Task<PasteHistoryPopup?> ShowPasteHistoryAsync()
    {
        CodeEditor editor = Editor;
        Passenger.Text.TextDocument shown = editor.Document;
        try
        {
            if (await ClipboardText.ReadAsync(this) is { Length: > 0 } now)
            {
                clipboardHistory.Saw(now);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException)
        {
            // The clipboard could not be read: the texts copied here are offered all the same.
        }
        if (!Shows(editor, shown) || !editor.IsVisible)
        {
            return null;
        }
        PasteHistoryPopup popup = new(clipboardHistory.Entries.ToList());
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null && Shows(editor, shown) && editor.IsVisible)
            {
                if (editor.IsReadOnly)
                {
                    StatusText = editor.ReadOnlyWhy?.Shown ?? "The file shown is read-only";
                    return;
                }
                editor.PasteText(chosen.Text, chosen.WholeLines);
            }
        });
        return popup;
    }
}
