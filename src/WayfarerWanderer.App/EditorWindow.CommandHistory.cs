using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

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
        bool inEditor = Editor.IsKeyboardFocusWithin;
        if (e.Handled || FirstStart is not null || (!inEditor && !UndoesOwn(FocusManager?.GetFocusedElement())))
        {
            return;
        }
        if (keys.ActionFor(new Shortcut(Keystroke.From(e))) is not { } action
            || action is not (Passenger.Editor.EditorActions.Undo or Passenger.Editor.EditorActions.Redo))
        {
            return;
        }
        bool redo = action == Passenger.Editor.EditorActions.Redo;
        if (inEditor ? UndoThere(redo) : UndoOwn(redo))
        {
            e.Handled = true;
        }
    }

    /// <summary>Whether Undo's keys go to the last command itself where no editor has them: the Commit window's rows, where a
    /// Rollback is asked for, the branches, where one is deleted, or nothing, as a dialog leaves it.</summary>
    private bool UndoesOwn(object? focused) =>
        focused is null || ReferenceEquals(focused, this) || (focused is Visual at and not TextBox && (at.FindAncestorOfType<CommitView>(includeSelf: true) is not null || at.FindAncestorOfType<BranchesPanel>(includeSelf: true) is not null));

    /// <summary>Undo (Redo, given true) of the last command where it puts itself back (a Rollback), with no editor asking:
    /// whether there was one.</summary>
    private bool UndoOwn(bool redo)
    {
        if (Commands.LatestOwn(redo) is not { } command)
        {
            return false;
        }
        IdeErrors.Observe(UndoCommandAsync(command, redo, null));
        return true;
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

    /// <summary>The document open now for a part: the one it was changed in while that tab still stands, else the one
    /// open at its path now; null where the file is closed (its tab let go, or never opened), to be read from disk.</summary>
    private OpenDocument? OpenNow(CommandHistory.TextPart part) =>
        part.Document is { } doc && documents.Values.Contains(doc) ? doc : documents.GetValueOrDefault(part.Path);

    /// <summary>Whether the folder this Undo began in is still the open one.</summary>
    private bool StillInFolder(ProjectSession? session, long generation) =>
        ReferenceEquals(Session, session) && WorkspaceGeneration == generation;

    /// <summary>Takes a command back (or makes it again), asked first. Reached from an editor of a file it left:
    /// declined, that editor takes its file's own step at once and passes the command over from then on; refused, the
    /// same, so a file's own steps stay its own to take. Tied to the folder it began in: left while the question or
    /// the put runs, the put is rolled back by <see cref="CommandHistory.PutAsync"/> and nothing lands here.</summary>
    private async Task UndoCommandAsync(CommandHistory.Command command, bool redo, OpenDocument? document)
    {
        ProjectSession? session = Session;
        long generation = WorkspaceGeneration;
        string verb = redo ? "Redo" : "Undo";
        bool left = document is not null && !CommandHistory.Changed(command, document);
        if (Commands.Blocked(command, redo, OpenNow) is { } changed)
        {
            StatusText = $"Cannot {(redo ? "redo" : "undo")} {command.Name}: {changed}";
            if (left)
            {
                CommandHistory.PassOver(command, changed);
                StepOwn(redo);
            }
            return;
        }
        if (!await ConfirmAsync(verb, Question(command, redo), verb, lasting: false))
        {
            if (left)
            {
                CommandHistory.Decline(command, document!);
                StepOwn(redo);
            }
            return;
        }
        if (!StillInFolder(session, generation))
        {
            return;
        }
        // Asked again, as a file may have changed while the question was open.
        if (Commands.Blocked(command, redo, OpenNow) is { } since)
        {
            StatusText = $"Cannot {(redo ? "redo" : "undo")} {command.Name}: {since}";
            if (left)
            {
                CommandHistory.PassOver(command, since);
            }
            return;
        }
        string? failed = await Commands.PutAsync(command, redo, ApplyCommandTextsAsync, ApplyCommandMovesAsync);
        if (!StillInFolder(session, generation))
        {
            return;
        }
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
        if (command.Own?.Asked(redo) is { } asked)
        {
            return asked;
        }
        List<string> files =
        [
            .. command.Texts.Select(t => Path.GetFileName(t.Path)),
            .. command.Own?.Paths.Select(p => Path.GetFileName(p)) ?? [],
            .. command.Moves.Select(m => Path.GetFileName(redo ? m.From : m.To)),
        ];
        string named = files.Count == 0 ? string.Empty
            : files.Count > 3 ? $"{string.Join(", ", files.Take(3))} and {files.Count - 3} more"
            : string.Join(", ", files);
        if (command.Own is not null)
        {
            return redo ? $"Redo {command.Name}? The changes to {named} are rolled back again." : $"Undo {command.Name}? The changes to {named} come back, staged as they were.";
        }
        return files.Count == 0
            ? $"{(redo ? "Redo" : "Undo")} {command.Name}?"
            : $"{(redo ? "Redo" : "Undo")} {command.Name}? {(redo ? "It" : "They")} changed {named}.";
    }

    /// <summary>The shown editor's own Undo or Redo step, as its keys would take it.</summary>
    private void StepOwn(bool redo) => Editor.TryExecute(redo ? Passenger.Editor.EditorActions.Redo : Passenger.Editor.EditorActions.Undo);

    /// <summary>One text part put by <see cref="ApplyCommandTextsAsync"/>, kept so a failure later in the same put
    /// can put it back: the part, its document where it was open, and whether its own step was moved to put it.</summary>
    private sealed record AppliedText(CommandHistory.TextPart Part, OpenDocument? Open, bool Stepped);

    /// <summary>Saves one open file in its own storage, telling its language server, where an agent's save is refused
    /// for there being no folder open alone: why not, or null once saved.</summary>
    private string? SaveOpenDirect(OpenDocument doc)
    {
        UiThread.Check();
        try
        {
            FileText? stands = LookBeforeWriting(doc);
            string text = doc.Text.Snapshot.ToString();
            (FileText written, _) = FileText.SaveOver(doc.Path, doc.File, text, stands: stands);
            doc.KeepLanded();
            doc.Text.MarkSaved();
            doc.OnSaved(written);
            NotifyDocumentSaved(doc.Path, text);
            if (LanguageClassBridge.Compiles(doc.Path))
            {
                RefreshLanguageClasses(forceCompile: true, saved: true);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }

    /// <summary>A command's texts put to what they were (or made again), each revalidated against what stands now
    /// immediately before it is written: an open file's by moving the step the command made in it where that step is
    /// still its next (else as one edit of its own, recorded as the part's step), saved where the command saved it;
    /// a closed file's by writing the text on disk, in its own storage, off the window's thread, only where that text
    /// is still as the command left it. Where a later part fails, the parts already put go back as they were, so no
    /// put half-lands.</summary>
    private async Task<string?> ApplyCommandTextsAsync(IReadOnlyList<CommandHistory.TextPart> parts, bool redo)
    {
        List<AppliedText> applied = [];
        async Task<string?> FailAsync(string why)
        {
            await RollBackTextsAsync(applied, redo);
            if (applied.Count > 0)
            {
                CameOrWent([.. applied.Select(a => a.Part.Path)]);
            }
            return why;
        }

        foreach (CommandHistory.TextPart part in parts)
        {
            if (ContainmentRefusal(part.Path) is { } escaped)
            {
                return await FailAsync(escaped);
            }
            string target = redo ? part.After : part.Before;
            string wanted = redo ? part.Before : part.After;
            // A created file undone (or a deleted file redone) goes away; the reverse brings it back. Both are
            // whole-file puts against the state the part stands in now, verified before anything is touched.
            bool targetAbsent = (part.Created && !redo) || (part.Deleted && redo);
            bool leavingAbsent = (part.Created && redo) || (part.Deleted && !redo);
            if (targetAbsent)
            {
                OpenDocument? gone = OpenNow(part);
                string? standing = gone?.Text.Snapshot.ToString()
                    ?? (File.Exists(part.Path) ? FileText.Load(part.Path)?.Text : null);
                if (standing is null)
                {
                    return await FailAsync($"{Path.GetFileName(part.Path)} is already as {(redo ? "redone" : "undone")}");
                }
                if (standing != wanted)
                {
                    return await FailAsync($"{Path.GetFileName(part.Path)} changed since");
                }
                if (gone is not null && File.Exists(part.Path))
                {
                    FileText? diskNow = FileText.Load(part.Path);
                    if (diskNow is null || (diskNow.Text != wanted && diskNow.Text != gone.File.Text))
                    {
                        return await FailAsync($"{Path.GetFileName(part.Path)} changed on disk since");
                    }
                }
                if (gone is not null)
                {
                    Forget(part.Path);
                }
                try { File.Delete(part.Path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return await FailAsync($"{Path.GetFileName(part.Path)} ({error.Message})");
                }
                applied.Add(new AppliedText(part, gone, false));
                continue;
            }
            if (leavingAbsent)
            {
                if (OpenNow(part) is { } reopened)
                {
                    if (reopened.Text.Snapshot.ToString() != target)
                    {
                        return await FailAsync($"{Path.GetFileName(part.Path)} changed since");
                    }
                    try
                    {
                        (FileText written, _) = FileText.SaveOver(part.Path, reopened.File, target);
                        reopened.KeepLanded();
                        reopened.Text.MarkSaved();
                        reopened.OnSaved(written);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        return await FailAsync($"{Path.GetFileName(part.Path)} ({error.Message})");
                    }
                    applied.Add(new AppliedText(part, reopened, false));
                    continue;
                }
                if (File.Exists(part.Path))
                {
                    return await FailAsync($"{Path.GetFileName(part.Path)} is already as {(redo ? "redone" : "undone")}");
                }
                string? failure = await BackgroundWork.Run(() =>
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(part.Path)!);
                        if (part.Closed is { } closed) FileText.SaveOver(part.Path, closed, target);
                        else if (FileText.SaveNewOnly(part.Path, target) is null) return "is there again";
                        return null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        return error.Message;
                    }
                }, CancellationToken.None);
                if (failure is not null)
                {
                    return await FailAsync($"{Path.GetFileName(part.Path)} ({failure})");
                }
                applied.Add(new AppliedText(part, null, false));
                if (part.Document is not null)
                {
                    try { part.Document = OpenDocumentBehind(part.Path); part.Step = null; }
                    catch (Exception) { /* the file stands restored closed */ }
                }
                continue;
            }
            if (OpenNow(part) is { } doc)
            {
                if (doc.Text.Snapshot.ToString() != wanted)
                {
                    return await FailAsync(doc.Text.Snapshot.ToString() == target
                        ? $"{Path.GetFileName(part.Path)} is already as {(redo ? "redone" : "undone")}"
                        : $"{Path.GetFileName(part.Path)} changed since");
                }
                if (doc.Text.Snapshot.ToString() != target)
                {
                    bool stepped = MoveOwnStep(doc, part, redo);
                    if (!stepped)
                    {
                        ApplyEditsAsOneUndo(doc, [new TextEdit(0, doc.Text.Snapshot.Length, target)]);
                        part.Step = doc.Text.NextUndo;
                    }
                    AppliedText put = new(part, doc, stepped);
                    applied.Add(put);
                    if (doc.Text.Snapshot.ToString() != target)
                    {
                        return await FailAsync($"{Path.GetFileName(part.Path)} could not be {(redo ? "redone" : "undone")}");
                    }
                    if (part.Saved)
                    {
                        (string? refused, _) = SaveDocumentForAgent(doc);
                        if (refused is not null)
                        {
                            // With no folder open an agent save is refused for that alone; the command was made
                            // inside its workspace root all the same, so write the file the window's own way.
                            string? why = Folder is null ? SaveOpenDirect(doc) : refused;
                            if (why is not null)
                            {
                                return await FailAsync($"{doc.Name} ({why})");
                            }
                        }
                    }
                }
            }
            else
            {
                string? failure = await BackgroundWork.Run(() =>
                {
                    FileText? standing = FileText.Load(part.Path);
                    if (standing is null)
                    {
                        return "gone";
                    }
                    if (standing.Text != wanted)
                    {
                        return "changed";
                    }
                    try
                    {
                        FileText.SaveOver(part.Path, standing, target, stands: standing);
                        return null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        return error.Message;
                    }
                }, CancellationToken.None);
                if (failure is not null)
                {
                    return await FailAsync(failure == "gone"
                        ? $"{Path.GetFileName(part.Path)} is gone or cannot be read"
                        : failure == "changed"
                            ? $"{Path.GetFileName(part.Path)} changed since"
                            : $"{Path.GetFileName(part.Path)} ({failure})");
                }
                applied.Add(new AppliedText(part, null, false));
            }
        }
        if (applied.Count > 0)
        {
            CameOrWent([.. applied.Select(a => a.Part.Path)]);
        }
        return null;

        // Moves the part's own step where it is still the next to undo (to redo), as the shown editor's own Undo
        // does where it shows the file: the same step travels with the whole command either way.
        bool MoveOwnStep(OpenDocument doc, CommandHistory.TextPart part, bool again)
        {
            object? next = again ? doc.Text.NextRedo : doc.Text.NextUndo;
            if (part.Step is null || !ReferenceEquals(next, part.Step))
            {
                return false;
            }
            if (EditorShowing(doc.Text) is { } showing)
            {
                showing.TryExecute(again ? Passenger.Editor.EditorActions.Redo : Passenger.Editor.EditorActions.Undo);
            }
            else if (again)
            {
                doc.Text.Redo();
            }
            else
            {
                doc.Text.Undo();
            }
            return true;
        }
    }

    /// <summary>Puts texts already put by a failed put back as they were (the other way), best effort: an open file's
    /// step moved back where it was moved, else one edit of its own; a closed file's written back on disk.</summary>
    private async Task RollBackTextsAsync(IReadOnlyList<AppliedText> applied, bool redo)
    {
        for (int i = applied.Count - 1; i >= 0; i--)
        {
            AppliedText put = applied[i];
            if (ContainmentRefusal(put.Part.Path) is { } escaped)
            {
                IdeErrors.Write($"Undo: {escaped}");
                continue;
            }
            string back = redo ? put.Part.Before : put.Part.After;
            bool backAbsent = (put.Part.Created && redo) || (put.Part.Deleted && !redo);
            bool putTargetAbsent = (put.Part.Created && !redo) || (put.Part.Deleted && redo);
            try
            {
                if (backAbsent)
                {
                    // The put made the file present; take it away again.
                    if ((put.Open ?? OpenNow(put.Part)) is not null)
                    {
                        Forget(put.Part.Path);
                    }
                    if (File.Exists(put.Part.Path)) File.Delete(put.Part.Path);
                }
                else if (putTargetAbsent)
                {
                    // The put took the file away; bring it back as it was, reopening its tab where it had one.
                    Directory.CreateDirectory(Path.GetDirectoryName(put.Part.Path)!);
                    if (put.Part.Closed is { } closed) FileText.SaveOver(put.Part.Path, closed, back);
                    else FileText.SaveNewOnly(put.Part.Path, back);
                    if (put.Open is not null)
                    {
                        try { put.Part.Document = OpenDocumentBehind(put.Part.Path); put.Part.Step = null; }
                        catch (Exception) { /* the file stands restored closed */ }
                    }
                }
                else if (put.Open is { } doc)
                {
                    if (put.Stepped)
                    {
                        if (EditorShowing(doc.Text) is { } showing)
                        {
                            showing.TryExecute(redo ? Passenger.Editor.EditorActions.Undo : Passenger.Editor.EditorActions.Redo);
                        }
                        else if (redo)
                        {
                            doc.Text.Undo();
                        }
                        else
                        {
                            doc.Text.Redo();
                        }
                    }
                    else if (doc.Text.Snapshot.ToString() != back)
                    {
                        ApplyEditsAsOneUndo(doc, [new TextEdit(0, doc.Text.Snapshot.Length, back)]);
                        put.Part.Step = doc.Text.NextUndo;
                    }
                }
                else
                {
                    string path = put.Part.Path;
                    await BackgroundWork.Run(() =>
                    {
                        if (FileText.Load(path) is { } standing && standing.Text != back)
                        {
                            try
                            {
                                FileText.SaveOver(path, standing, back, stands: standing);
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                            {
                                IdeErrors.Write($"Undo: {Path.GetFileName(path)} could not be put back: {error.Message}");
                            }
                        }
                        return true;
                    }, CancellationToken.None);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                IdeErrors.Write($"Undo: {Path.GetFileName(put.Part.Path)} could not be put back: {error.Message}");
            }
        }
    }

    /// <summary>A command's moves moved back (or again), its open files following each as an Explorer move's do; where
    /// a later move fails, the moves already made go back, so no put half-lands.</summary>
    private Task<string?> ApplyCommandMovesAsync(IReadOnlyList<CommandHistory.MovePart> parts, bool redo)
    {
        List<CommandHistory.MovePart> applied = [];
        foreach (CommandHistory.MovePart move in parts)
        {
            (string from, string to) = redo ? (move.From, move.To) : (move.To, move.From);
            string? escaped = ContainmentRefusal(from) ?? ContainmentRefusal(to);
            if (escaped is not null)
            {
                for (int i = applied.Count - 1; i >= 0; i--)
                {
                    CommandHistory.MovePart done = applied[i];
                    MoveOnDisk(redo ? done.To : done.From, redo ? done.From : done.To);
                }
                if (applied.Count > 0)
                {
                    CameOrWent([.. applied.SelectMany(m => new[] { m.From, m.To })]);
                }
                return Task.FromResult<string?>(escaped);
            }
            if (MoveOnDisk(from, to) is { } why)
            {
                for (int i = applied.Count - 1; i >= 0; i--)
                {
                    CommandHistory.MovePart done = applied[i];
                    MoveOnDisk(redo ? done.To : done.From, redo ? done.From : done.To);
                }
                if (applied.Count > 0)
                {
                    CameOrWent([.. applied.SelectMany(m => new[] { m.From, m.To })]);
                }
                return Task.FromResult<string?>($"{Path.GetFileName(to)} ({why})");
            }
            applied.Add(move);
            CameOrWent([from, to]);
        }
        return Task.FromResult<string?>(null);
    }
}
