// From Passenger 914d39e52 src/Passenger.App/MainWindow.Clipboard.cs, MIT (notices/Passenger/LICENSE): English literals;
// the texts kept in a ClipboardHistory; the editor's copies and cuts alone remembered (Wayfarer's Copy Path and Copy
// Reference copy through the shell, not the window); Cyclic Expand Word's other files cut (Wayfarer has no such action).
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>Paste from History (IntelliJ's Ctrl+Shift+V): the texts copied and cut in the editor, newest first (the
/// clipboard's own first where another program put it there), in a popup narrowed as words are typed; the one chosen is
/// pasted at the carets of the editor shown as it opened, as one undoable step, as Paste pastes, and goes on the clipboard.</summary>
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
