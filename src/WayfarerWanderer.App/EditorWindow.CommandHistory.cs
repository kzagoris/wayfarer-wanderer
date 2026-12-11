using Avalonia.Input;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>Undo and Redo across files in the window: the last multi-file command (a Replace in Files, a rename, a
/// move) recorded in <see cref="Commands"/>, reached from any editor whose file holds nothing newer of its own,
/// asked first and put back whole; declined, that editor takes its file's own step instead. Adapted from Passenger
/// 213a9ba5's MainWindow.FileMoves Undo flow over its CommandHistory, against Wayfarer's own recording sites.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The multi-file commands this window made, whose Undo any editor reaches.</summary>
    internal CommandHistory Commands { get; } = new();

    /// <summary>Undo or Redo by the keys the keymap in force gives them, where the editor has them: the command they
    /// reach is put instead of the file's own step, asked first; nowhere else do they reach past the file.</summary>
    private void HearUndoKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || FirstStart is not null || !Editor.IsKeyboardFocusWithin)
        {
            return;
        }
        if (keys.ActionFor(new Shortcut(Keystroke.From(e))) is not { } action
            || action is not (Passenger.Editor.EditorActions.Undo or Passenger.Editor.EditorActions.Redo))
        {
            return;
        }
        if (UndoThere(action == Passenger.Editor.EditorActions.Redo))
        {
            e.Handled = true;
        }
    }

    /// <summary>Whether Undo (Redo, given true) in the editor shown reaches the last multi-file command over the
    /// file's own steps, and starts putting it: asked first in <see cref="UndoCommandAsync"/>, declined there to the
    /// file's own step, refused there said once with why. Where the file has none of its own and the command was
    /// passed over, said why instead of nothing.</summary>
    internal bool UndoThere(bool redo)
    {
        if (ShownDocument is not { } document)
        {
            return false;
        }
        if (Commands.Reaching(document, redo) is not { } command)
        {
            if (Commands.Unreached(document, redo) is { Command: { } unreached, Why: { } why })
            {
                StatusText = $"Cannot {(redo ? "redo" : "undo")} {unreached.Name}: {why}";
                return true;
            }
            return false;
        }
        IdeErrors.Observe(UndoCommandAsync(command, redo, document));
        return true;
    }

    /// <summary>Takes a command back (or makes it again), asked first. Reached from an editor of a file it left:
    /// declined, that editor takes its file's own step at once and passes the command over from then on; refused, the
    /// same, so a file's own steps stay its own to take.</summary>
    private async Task UndoCommandAsync(CommandHistory.Command command, bool redo, OpenDocument document)
    {
        string verb = redo ? "Redo" : "Undo";
        bool left = !CommandHistory.Changed(command, document);
        if (Commands.Blocked(command, redo) is { } changed)
        {
            StatusText = $"Cannot {(redo ? "redo" : "undo")} {command.Name}: {changed}";
            if (left)
            {
                CommandHistory.PassOver(command, changed);
                StepOwn(redo);
            }
            return;
        }
        if (!await ConfirmAsync(verb, Question(command, redo), verb))
        {
            if (left)
            {
                CommandHistory.Decline(command, document);
                StepOwn(redo);
            }
            return;
        }
        // Asked again, as a file may have changed while the question was open.
        if (Commands.Blocked(command, redo) is { } since)
        {
            StatusText = $"Cannot {(redo ? "redo" : "undo")} {command.Name}: {since}";
            if (left)
            {
                CommandHistory.PassOver(command, since);
            }
            return;
        }
        string? failed = await Commands.PutAsync(command, redo, ApplyCommandTextsAsync, ApplyCommandMovesAsync);
        if (failed is not null)
        {
            StatusText = $"Cannot {(redo ? "redo" : "undo")} {command.Name}: {failed}";
            if (left)
            {
                CommandHistory.PassOver(command, failed);
            }
            return;
        }
        StatusText = $"{(redo ? "Redone" : "Undone")}: {command.Name}";
    }

    /// <summary>The question Undo asks of a command: what it is called and the files it changed, named where they fit.</summary>
    private static string Question(CommandHistory.Command command, bool redo)
    {
        List<string> files =
        [
            .. command.Texts.Select(t => Path.GetFileName(t.Path)),
            .. command.Moves.Select(m => Path.GetFileName(redo ? m.From : m.To)),
        ];
        string named = files.Count == 0 ? string.Empty
            : files.Count > 3 ? $"{string.Join(", ", files.Take(3))} and {files.Count - 3} more"
            : string.Join(", ", files);
        return files.Count == 0
            ? $"{(redo ? "Redo" : "Undo")} {command.Name}?"
            : $"{(redo ? "Redo" : "Undo")} {command.Name}? {(redo ? "It" : "They")} changed {named}.";
    }

    /// <summary>The shown editor's own Undo or Redo step, as its keys would take it.</summary>
    private void StepOwn(bool redo) => Editor.TryExecute(redo ? Passenger.Editor.EditorActions.Redo : Passenger.Editor.EditorActions.Undo);

    /// <summary>A command's texts put to what they were (or made again): an open file's as one edit of its own, saved
    /// where the command saved it; a closed file's written in its own storage, off the window's thread.</summary>
    private async Task<string?> ApplyCommandTextsAsync(IReadOnlyList<CommandHistory.TextPart> parts, bool redo)
    {
        List<string> changed = [];
        foreach (CommandHistory.TextPart part in parts)
        {
            string target = redo ? part.After : part.Before;
            if (part.Document is { } doc && documents.Values.Contains(doc))
            {
                if (doc.Text.Snapshot.ToString() != target)
                {
                    ApplyEditsAsOneUndo(doc, [new TextEdit(0, doc.Text.Snapshot.Length, target)]);
                    if (part.Saved)
                    {
                        (string? refused, _) = SaveDocumentForAgent(doc);
                        if (refused is not null)
                        {
                            return $"{doc.Name} ({refused})";
                        }
                    }
                    changed.Add(doc.Path);
                }
            }
            else if ((part.Closed ?? FileText.Load(part.Path)) is { } stored)
            {
                string? failed = await BackgroundWork.Run(() =>
                {
                    try
                    {
                        FileText.SaveOver(part.Path, stored, target);
                        return null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        return error.Message;
                    }
                }, CancellationToken.None);
                if (failed is not null)
                {
                    return $"{Path.GetFileName(part.Path)} ({failed})";
                }
                changed.Add(part.Path);
            }
            else
            {
                return $"{Path.GetFileName(part.Path)} is gone or cannot be read";
            }
        }
        if (changed.Count > 0)
        {
            CameOrWent(changed);
        }
        return null;
    }

    /// <summary>A command's moves moved back (or again), its open files following each as an Explorer move's do.</summary>
    private Task<string?> ApplyCommandMovesAsync(IReadOnlyList<CommandHistory.MovePart> parts, bool redo)
    {
        foreach (CommandHistory.MovePart move in parts)
        {
            (string from, string to) = redo ? (move.From, move.To) : (move.To, move.From);
            if (MoveOnDisk(from, to) is { } why)
            {
                return Task.FromResult<string?>($"{Path.GetFileName(to)} ({why})");
            }
            CameOrWent([from, to]);
        }
        return Task.FromResult<string?>(null);
    }
}
