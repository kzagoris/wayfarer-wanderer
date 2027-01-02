// Adapted from Passenger 213a9ba5 src/Passenger.App/Editors/CommandHistory.cs, MIT (notices/Passenger/LICENSE):
// Wayfarer records the multi-file operations it already makes (Replace in Files, a rename, an Explorer move) with
// explicit parts at their call sites, where upstream follows every change in a recording scope; its file writes are
// not ordered in turns, and a command it cannot take back is refused from the text and moves as they stand.
using System.Diagnostics;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>Undo of a command that changed more than one file or moved one (a <see cref="Command"/>), as a Replace in
/// Files, a rename or an Explorer move does: Undo where it is the last change (an editor whose file holds nothing of
/// its own newer) takes all of it back at once, asking first, and Redo makes all of it again, each only while every
/// file is still as the command left it. Declined in an editor of a file the command left, that editor takes its own
/// step instead and passes the command over from then on. One file's own change alone is that file's own undo step and
/// is never recorded. A UI-thread object of the window.</summary>
public sealed class CommandHistory
{
    /// <summary>The most commands kept, the oldest going first.</summary>
    public const int Limit = 10;

    /// <summary>The most bytes the commands' own parts (<see cref="IPart"/>) keep together, the oldest commands going first.</summary>
    public const long MostKept = 96L * 1024 * 1024;

    private readonly List<Command> done = [];
    private readonly List<Command> undone = [];
    private Recording? making;

    /// <summary>What <see cref="Clear"/> has been called since the history opened: a put under way is tied to it, so a
    /// folder left (which clears) mid-put rolls back instead of landing its stacks on a history no longer its own.</summary>
    private long generation;

    /// <summary>Whether a put is under way: puts are serialized, one at a time, so a second Undo asked while one runs
    /// is refused rather than interleaving its moves and writes with the first's.</summary>
    private bool putting;
    private string? puttingName;
    private TaskCompletionSource? rested;

    /// <summary>Whether a multi-file command is being recorded or put back right now.</summary>
    public bool IsMaking => making is not null || putting;

    /// <summary>The name of the multi-file change currently being made or put back; null for none.</summary>
    public string? UnderWay => making?.Name ?? puttingName;

    /// <summary>Done once no multi-file change is under way (<see cref="UnderWay"/>).</summary>
    public async Task RestedAsync()
    {
        while (rested is { } waiting && !waiting.Task.IsCompleted)
        {
            await waiting.Task;
        }
    }

    private void BeginWork() => rested ??= new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void EndWorkIfIdle()
    {
        if (making is null && !putting && rested is { } waiting)
        {
            rested = null;
            waiting.TrySetResult();
        }
    }

    /// <summary>Whether any recorded multi-file command stands to be taken back (or done again with <paramref name="redo"/>).</summary>
    public bool HasPending(bool redo) => (redo ? undone : done).Count > 0;

    /// <summary>Follows what a command changes from now until the recording is disposed: the open files it is told to
    /// watch (<see cref="Recording.Watch"/>), the closed files it writes (<see cref="Recording.WroteClosed"/>) and the
    /// files it moves (<see cref="Recording.Move"/>, or <see cref="NoteMove"/> where the move is made inside one).
    /// Kept as a command of its own when it changed more than one file or one not open, or moved one.</summary>
    public Recording Record(string name)
    {
        Recording recording = new(this, name);
        making = recording;
        BeginWork();
        return recording;
    }

    /// <summary>Notes a move the command being made just made, where one is being made.</summary>
    internal void NoteMove(string from, string to) => making?.Move(from, to);

    /// <summary>Forgets every command, as a folder closing does; a put under way is left to roll itself back (its
    /// generation no longer matches), never to move what is no longer here.</summary>
    public void Clear()
    {
        done.Clear();
        undone.Clear();
        making = null;
        generation++;
        EndWorkIfIdle();
    }

    /// <summary>The latest command (taken back, given true) a file's editor reaches over its own steps: the step the
    /// command itself made in this file is still the next one to undo (to redo), so the file's own Undo takes the
    /// whole command with it rather than its part alone; where the command made no step here (a closed file, since
    /// opened), none of the file's own has moved its way since the command did (<see cref="TextDocument.MovedAt"/>);
    /// and the command was not passed over from such an editor nor declined in this one; null where Undo there is
    /// the file's own.</summary>
    public Command? Reaching(OpenDocument document, bool redo)
    {
        List<Command> stack = redo ? undone : done;
        if (stack.Count == 0)
        {
            return null;
        }
        Command latest = stack[^1];
        TextPart? part = latest.Texts.FirstOrDefault(t => ReferenceEquals(t.Document, document))
            ?? latest.Texts.FirstOrDefault(t => PathNames.Same(t.Path, document.Path));
        if (latest.DeclinedIn.Contains(document.Path) || (part is null && latest.PassedOver is not null))
        {
            return null;
        }
        if (part?.Step is { } step)
        {
            // The command's own step, recorded as it was made: while it is still the next to undo (to redo) the
            // command reaches here whole, its timestamp (taken before its own edits) saying nothing against it.
            object? next = redo ? document.Text.NextRedo : document.Text.NextUndo;
            return ReferenceEquals(next, step) ? latest : null;
        }
        long? moved = TextDocument.MovedAt(redo ? document.Text.NextRedo : document.Text.NextUndo);
        return moved is { } at && at > latest.At ? null : latest;
    }

    /// <summary>The latest command, where the editor's Undo reached nothing: what it was passed over or declined with,
    /// said where the file has none of its own to take; null where there is no such command.</summary>
    public (Command Command, string Why)? Unreached(OpenDocument document, bool redo)
    {
        List<Command> stack = redo ? undone : done;
        if (stack.Count == 0 || (redo ? document.Text.CanRedo : document.Text.CanUndo))
        {
            return null;
        }
        Command latest = stack[^1];
        return latest.PassedOver is { } why ? (latest, why) : null;
    }

    /// <summary>The latest command where it is one with a part of its own (a rollback), which Undo reaches where no editor
    /// has the keys; null where it is any other.</summary>
    public Command? LatestOwn(bool redo) => (redo ? undone : done) is [.., { Own: not null } latest] ? latest : null;

    /// <summary>Keeps a command just made that puts itself back: made now, so what the open files took from disk as it ran
    /// counts as older.</summary>
    public void Keep(string name, IPart own) => Keep(new Command(name, Stopwatch.GetTimestamp(), [], []) { Own = own });

    /// <summary>Notes that the person declined a command's Undo or Redo in a file's editor, so that editor's Undo and
    /// Redo take its file's own steps over it until it is put from elsewhere or a newer command comes.</summary>
    public static void Decline(Command command, OpenDocument document) => command.DeclinedIn.Add(document.Path);

    /// <summary>Notes that a put of a command from an editor of a file it left was refused, with why, so those editors'
    /// Undo and Redo go on to their own steps until it is put from elsewhere.</summary>
    public static void PassOver(Command command, string why) => command.PassedOver = why;

    /// <summary>Why a command cannot be taken back (or made again) now, naming the first file changed or moved since;
    /// null when it can: every text still as the command left it (its after text, for an undo), every move's two ends
    /// as they stand. Each part is read as it stands now (<paramref name="openNow"/>, where given): a file the
    /// command changed open whose tab has since closed is read from disk, never from the document it was changed in,
    /// which nothing follows any more.</summary>
    public string? Blocked(Command command, bool redo, Func<TextPart, OpenDocument?>? openNow = null)
    {
        foreach (TextPart part in command.Texts)
        {
            // A part for a file the command created (or deleted) is put from its absence one way (a creation
            // redone, a deletion undone): occupied then is "there again". The other way it is put from its text,
            // checked as any part's is below.
            bool leavingAbsent = (part.Created && redo) || (part.Deleted && !redo);
            string wanted = redo ? part.Before : part.After;
            OpenDocument? open = openNow is not null ? openNow.Invoke(part) : part.Document;
            // Opened since (the command wrote it closed): its tab would keep unsaved edits over what this writes.
            if (part.Document is null && open is { IsModified: true })
            {
                return $"{Path.GetFileName(part.Path)} has edits not saved";
            }
            string? standing = open is { } doc ? doc.Text.Snapshot.ToString()
                : File.Exists(part.Path) ? FileText.Load(part.Path)?.Text : null;
            if (leavingAbsent)
            {
                if (standing is not null)
                {
                    return $"{Path.GetFileName(part.Path)} is there again";
                }
                continue;
            }
            if (standing != wanted)
            {
                return standing is null && open is null
                    ? $"{Path.GetFileName(part.Path)} is gone or cannot be read"
                    : $"{Path.GetFileName(part.Path)} changed since";
            }
        }
        foreach (MovePart move in command.Moves)
        {
            (string from, string to) = redo ? (move.To, move.From) : (move.From, move.To);
            if (!Stands(to))
            {
                return $"{Path.GetFileName(to)} is gone";
            }
            if (Stands(from))
            {
                return $"{Path.GetFileName(from)} is there again";
            }
        }
        return null;

        static bool Stands(string path) => File.Exists(path) || Directory.Exists(path);
    }

    /// <summary>Whether a command changed a file's text: the document itself where it was open, else its path (the
    /// file reopened in a new tab is still the file it left).</summary>
    public static bool Changed(Command command, OpenDocument document) =>
        command.Texts.Any(t => ReferenceEquals(t.Document, document) || PathNames.Same(t.Path, document.Path))
        || command.Own?.Paths.Contains(document.Path, PathNames.Comparer) == true;

    /// <summary>Takes a command back (or makes it again, given true): its texts put to what they were (or are again),
    /// its moves moved back (or again), each applied by the window (<paramref name="applyTexts"/>,
    /// <paramref name="applyMoves"/>). It answers why not where a put failed, rolling back whatever it had already
    /// applied so the command stands as it stood and may be put again; on success it stands in the other stack,
    /// its declines and passed-over forgotten, set against when the put began. One put at a time, in the folder it
    /// began in: another asked while one runs, or the folder left mid-put, is refused (the running one rolled
    /// back), never interleaved or landed on another folder's history.</summary>
    public async Task<string?> PutAsync(Command command, bool redo,
        Func<IReadOnlyList<TextPart>, bool, Task<string?>> applyTexts,
        Func<IReadOnlyList<MovePart>, bool, Task<string?>> applyMoves)
    {
        List<Command> from = redo ? undone : done;
        List<Command> to = redo ? done : undone;
        if (!from.Contains(command))
        {
            return "the history has let it go";
        }
        if (putting)
        {
            return "another undo is under way";
        }
        putting = true;
        puttingName = command.Name;
        BeginWork();
        long began = Stopwatch.GetTimestamp();
        long atGeneration = generation;
        bool movesApplied = false;
        try
        {
            // Put whole or not at all by itself; a folder left meanwhile has it put, and no history to land on.
            if (command.Own is { } own && await own.PutAsync(redo) is { } failedOwn)
            {
                return failedOwn;
            }
            if (await applyMoves(command.Moves, redo) is { } failedMove)
            {
                return failedMove;
            }
            movesApplied = command.Moves.Count > 0;
            if (atGeneration != generation)
            {
                await RollBackMovesAsync(command, redo, applyMoves);
                return "the history has let it go";
            }
            if (await applyTexts(command.Texts, redo) is { } failedText)
            {
                if (movesApplied)
                {
                    await RollBackMovesAsync(command, redo, applyMoves);
                }
                return failedText;
            }
            if (atGeneration != generation || !from.Remove(command))
            {
                // Left mid-put (the folder changed under it) or let go meanwhile: what was applied goes back, the
                // command stays where it was (or nowhere, as the history now stands).
                await RollBackAsync(command, redo, applyTexts, applyMoves, movesApplied);
                return "the history has let it go";
            }
            to.Add(command);
            while (to.Count > Limit)
            {
                to.RemoveAt(0);
            }
            command.At = began;
            command.PassedOver = null;
            command.DeclinedIn.Clear();
            return null;
        }
        finally
        {
            putting = false;
            puttingName = null;
            EndWorkIfIdle();
        }

        static async Task RollBackMovesAsync(Command command, bool redo,
            Func<IReadOnlyList<MovePart>, bool, Task<string?>> applyMoves)
        {
            try
            {
                await applyMoves(command.Moves, !redo);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Debug.WriteLine($"CommandHistory: undoing {command.Name}'s moves failed: {error.Message}");
            }
        }

        static async Task RollBackAsync(Command command, bool redo,
            Func<IReadOnlyList<TextPart>, bool, Task<string?>> applyTexts,
            Func<IReadOnlyList<MovePart>, bool, Task<string?>> applyMoves, bool movesApplied)
        {
            try
            {
                await applyTexts(command.Texts, !redo);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Debug.WriteLine($"CommandHistory: undoing {command.Name}'s texts failed: {error.Message}");
            }
            if (movesApplied)
            {
                await RollBackMovesAsync(command, redo, applyMoves);
            }
        }
    }

    private void Keep(Command command)
    {
        done.Add(command);
        while (done.Count > Limit || (done.Count > 1 && done.Sum(c => c.Own?.Size ?? 0) > MostKept))
        {
            done.RemoveAt(0);
        }
        undone.Clear();
    }

    /// <summary>One command that changed more than one file or moved one, as a Replace in Files or a rename does: its
    /// name, when it was made, the texts it changed and the moves it made.</summary>
    public sealed class Command
    {
        internal Command(string name, long at, List<TextPart> texts, List<MovePart> moves)
        {
            Name = name;
            At = at;
            Texts = texts;
            Moves = moves;
        }

        public string Name { get; }

        /// <summary>When it was made (or last put), a <see cref="Stopwatch.GetTimestamp"/>: against it an editor's own
        /// steps are newer or older (<see cref="TextDocument.MovedAt"/>).</summary>
        internal long At { get; set; }

        internal List<TextPart> Texts { get; }

        internal List<MovePart> Moves { get; }

        /// <summary>What it changed that is neither a text nor a move, which puts itself back; null for most.</summary>
        internal IPart? Own { get; init; }

        /// <summary>The paths of the files whose editors declined it, which pass it over.</summary>
        internal HashSet<string> DeclinedIn { get; } = new(PathNames.Comparer);

        /// <summary>Why a put of it from an editor of a file it left was refused, once; forgotten where it is put.</summary>
        internal string? PassedOver { get; set; }
    }

    /// <summary>One file's text a command changed: as it was and as it is, its document where it was open, its stored
    /// form where it was written closed (<see cref="Closed"/>), whether putting it writes it saved
    /// (<see cref="Saved"/>, as a rename's does), and the undo step the command itself made in it where it was open
    /// (<see cref="Step"/>).</summary>
    public sealed class TextPart
    {
        internal TextPart(string path, string before, string after, OpenDocument? document, FileText? closed, bool saved, object? step = null,
            bool created = false, bool deleted = false)
        {
            Path = path;
            Before = before;
            After = after;
            Document = document;
            Closed = closed;
            Saved = saved;
            Step = step;
            Created = created;
            Deleted = deleted;
        }

        public string Path { get; }

        public string Before { get; }

        public string After { get; }

        /// <summary>The document the file was changed in, where it was open; updated where a put reopens the file
        /// (a creation redone, a deletion undone) in a new tab.</summary>
        public OpenDocument? Document { get; internal set; }

        /// <summary>Whether the command created this file: its <see cref="Before"/> is empty because there was no file,
        /// and Undo takes the file away (Redo makes it again).</summary>
        public bool Created { get; internal set; }

        /// <summary>Whether the command deleted this file: its <see cref="After"/> is empty because there is no file,
        /// and Undo brings it back as <see cref="Before"/> (Redo deletes it again).</summary>
        public bool Deleted { get; internal set; }

        /// <summary>The file as it was stored before, where it was written closed; null where it was open.</summary>
        public FileText? Closed { get; }

        /// <summary>Whether putting this part writes the file saved, as a rename's edits are saved as they are applied.</summary>
        public bool Saved { get; }

        /// <summary>The undo step the command itself made in this file's document, where it was open: the same object
        /// for as long as it is that step (<see cref="TextDocument.NextUndo"/>), so Undo in that file knows the step
        /// is its own and moves it with the whole command; null where the file was written closed. Updated where a
        /// put had to make a new step in its place.</summary>
        internal object? Step { get; set; }
    }

    /// <summary>What a command changed that only it knows how to put back (a rollback's files, git's index and the Trash).</summary>
    public interface IPart
    {
        /// <summary>The files it changed.</summary>
        IReadOnlyList<string> Paths { get; }

        /// <summary>How many bytes it keeps for that.</summary>
        long Size { get; }

        /// <summary>Puts it back (or again, given true), whole: null once done, else why not, everything as it was.</summary>
        Task<string?> PutAsync(bool redo);

        /// <summary>The question asked before it is put, where it changed no file that names it (branches); null for the
        /// one of its <see cref="Paths"/>.</summary>
        string? Asked(bool redo) => null;
    }

    /// <summary>One file or folder a command moved, from where it was to where it stands.</summary>
    public sealed record MovePart(string From, string To);

    /// <summary>What a command changes, followed from its recording's start until it is disposed, then kept where it
    /// changed more than one file or one not open, or moved one.</summary>
    public sealed class Recording : IDisposable
    {
        private readonly CommandHistory history;
        private readonly string name;
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly Dictionary<string, Watched> watching = new(PathNames.Comparer);
        private readonly List<TextPart> closed = [];
        private readonly List<MovePart> moves = [];
        private bool disposed;
        private bool aborted;

        internal Recording(CommandHistory history, string name)
        {
            this.history = history;
            this.name = name;
        }

        internal string Name => name;

        /// <summary>Watches an open file the command changes: its text as it stands now against as it stands when the
        /// recording ends (or where <see cref="AfterApplying"/> took it); <paramref name="saved"/> where the command
        /// writes it saved, <paramref name="created"/> where the command created the file (Undo takes it away).</summary>
        public void Watch(OpenDocument document, bool saved = false, bool created = false)
        {
            if (!watching.ContainsKey(document.Path))
            {
                watching[document.Path] = new Watched(document, document.Text.Snapshot.ToString(), saved, created);
            }
        }

        /// <summary>Takes a watched file's text and own undo step as the command applying its edits left them, called
        /// at once after each file is changed: where the recording goes on to await (a closed file's write), typing
        /// in the file meanwhile is the person's own, never this command's.</summary>
        public void AfterApplying(OpenDocument document)
        {
            if (watching.TryGetValue(document.Path, out Watched? watched) && ReferenceEquals(watched.Document, document))
            {
                watched.After = document.Text.Snapshot.ToString();
                watched.Step = document.Text.NextUndo;
                watched.Captured = true;
            }
        }

        /// <summary>One watched open file: as it was, as the command left it where taken, and the step it made there.</summary>
        private sealed class Watched(OpenDocument document, string before, bool saved, bool created = false)
        {
            public OpenDocument Document { get; } = document;

            public string Before { get; } = before;

            public bool Saved { get; } = saved;

            public bool Created { get; } = created;

            public string? After { get; set; }

            public object? Step { get; set; }

            /// <summary>Whether <see cref="After"/> was taken by the command itself, against what stands at disposal.</summary>
            public bool Captured { get; set; }
        }

        /// <summary>A closed file the command wrote: its text before (<paramref name="before"/>'s) and after
        /// (<paramref name="after"/>), in the storage it was read with.</summary>
        public void WroteClosed(string path, FileText before, string after) =>
            closed.Add(new TextPart(path, before.Text, after, null, before, saved: false));

        /// <summary>A closed file the command created with <paramref name="after"/> as its whole text: Undo deletes
        /// it, Redo writes it again.</summary>
        public void CreatedClosed(string path, string after) =>
            closed.Add(new TextPart(path, "", after, null, null, saved: false, created: true));

        /// <summary>A file the command deleted, as it was (<paramref name="before"/>): Undo writes it back in its
        /// storage, Redo deletes it again.</summary>
        public void DeletedClosed(string path, FileText before) =>
            closed.Add(new TextPart(path, before.Text, "", null, before, saved: false, deleted: true));

        /// <summary>A file or folder the command moved, from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public void Move(string from, string to) => moves.Add(new MovePart(from, to));

        /// <summary>Forgets this recording instead of keeping it as a command: the caller rolls its changes
        /// back itself, so nothing half-applied is left for Undo to take back.</summary>
        public void Abort() => aborted = true;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (ReferenceEquals(history.making, this))
            {
                history.making = null;
                history.EndWorkIfIdle();
            }
            List<TextPart> texts = [.. closed];
            foreach ((string path, Watched watched) in watching)
            {
                string after = watched.Captured ? watched.After! : watched.Document.Text.Snapshot.ToString();
                if (after != watched.Before || watched.Created)
                {
                    object? step = watched.Captured ? watched.Step : watched.Document.Text.NextUndo;
                    texts.Add(new TextPart(path, watched.Before, after, watched.Document, null, watched.Saved, step, created: watched.Created));
                }
            }
            moves.RemoveAll(m => PathNames.Same(m.From, m.To));
            if (aborted || texts.Count + moves.Count == 0
                || (texts.Count == 1 && moves.Count == 0 && texts[0].Closed is null && !texts[0].Created && !texts[0].Deleted))
            {
                // One open file's text alone is that file's own undo step.
                return;
            }
            history.Keep(new Command(name, started, texts, moves));
        }
    }
}
