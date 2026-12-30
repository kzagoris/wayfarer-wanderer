// From Passenger 914d39e52 src/Passenger.App/MainWindow.Clipboard.cs, MIT (notices/Passenger/LICENSE): English literals;
// the texts kept in a ClipboardHistory; the editor's copies and cuts alone remembered (Wayfarer's Copy Path and Copy
// Reference copy through the shell, not the window); Cyclic Expand Word's other files cut (Wayfarer has no such action).
using System.Text.Json;
using Avalonia;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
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
        splits.ForEachEditor(editor =>
        {
            editor.Copied += (_, copied) => clipboardHistory.Remember(copied.Text, copied.WholeLines);
            editor.PastedFlat += (_, range) => IdeErrors.Observe(LayOutPastedAsync(editor, range));
        });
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

    /// <summary>A pasted block with no indentation of its own, laid out as its language server formats those lines, in the
    /// paste's step of Undo; left at the level it landed on where the server is not running, formats no range, or answers
    /// after another key.</summary>
    private async Task LayOutPastedAsync(CodeEditor editor, TextRange range)
    {
        TextDocument document = editor.Document;
        if (splits.Groups.FirstOrDefault(g => g.Editor == editor) is not { } group || FileIn(group) is not { } file || file.Text != document || Language(file.Path) is not { } language
            || !SemanticAvailable(file.Path) || !(languageSessionInjected || (languageClients.TryGetValue(language, out var running) && !running.HasExited)))
        {
            return;
        }
        TextSnapshot pasted = document.Snapshot;
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var (asked, answer, within, _, _) = await AskFormatAsync(file.Path, language, document, Reformatting.Lines(pasted, range),
                Reformatting.Options(file.Indentation.Options, file.Conventions), deadline.Token);
            using (asked)
            {
                if (within is not null && Shows(editor, document) && ReferenceEquals(asked.Snapshot, pasted))
                {
                    editor.FormatPasted(pasted, Reformatting.Edits(pasted, answer, document.LineEnding, file.Indentation.Options, within));
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException
            or TimeoutException or InvalidDataException or KeyNotFoundException or NotSupportedException)
        {
            // The block stands at its level as it was copied; Reformat Code says why it cannot lay it out.
        }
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
