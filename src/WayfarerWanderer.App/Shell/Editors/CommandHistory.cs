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

    private readonly List<Command> done = [];
    private readonly List<Command> undone = [];
    private Recording? making;

    /// <summary>Follows what a command changes from now until the recording is disposed: the open files it is told to
    /// watch (<see cref="Recording.Watch"/>), the closed files it writes (<see cref="Recording.WroteClosed"/>) and the
    /// files it moves (<see cref="Recording.Move"/>, or <see cref="NoteMove"/> where the move is made inside one).
    /// Kept as a command of its own when it changed more than one file or one not open, or moved one.</summary>
    public Recording Record(string name)
    {
        Recording recording = new(this, name);
        making = recording;
        return recording;
    }

    /// <summary>Notes a move the command being made just made, where one is being made.</summary>
    internal void NoteMove(string from, string to) => making?.Move(from, to);

    /// <summary>Forgets every command, as a folder closing does.</summary>
    public void Clear()
    {
        done.Clear();
        undone.Clear();
        making = null;
    }

    /// <summary>The latest command (taken back, given true) a file's editor reaches over its own steps: none of the
    /// file's own has moved its way since the command did (<see cref="TextDocument.MovedAt"/>), and the command was not
    /// passed over from such an editor nor declined in this one; null where Undo there is the file's own.</summary>
    public Command? Reaching(OpenDocument document, bool redo)
    {
        List<Command> stack = redo ? undone : done;
        if (stack.Count == 0)
        {
            return null;
        }
        Command latest = stack[^1];
        bool changed = latest.Texts.Any(t => ReferenceEquals(t.Document, document)
            || t.Document is null && PathNames.Same(t.Path, document.Path));
        if (latest.DeclinedIn.Contains(document.Path) || (!changed && latest.PassedOver is not null))
        {
            return null;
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

    /// <summary>Notes that the person declined a command's Undo or Redo in a file's editor, so that editor's Undo and
    /// Redo take its file's own steps over it until it is put from elsewhere or a newer command comes.</summary>
    public static void Decline(Command command, OpenDocument document) => command.DeclinedIn.Add(document.Path);

    /// <summary>Notes that a put of a command from an editor of a file it left was refused, with why, so those editors'
    /// Undo and Redo go on to their own steps until it is put from elsewhere.</summary>
    public static void PassOver(Command command, string why) => command.PassedOver = why;

    /// <summary>Why a command cannot be taken back (or made again) now, naming the first file changed or moved since;
    /// null when it can: every text still as the command left it (its after text, for an undo), every move's two ends
    /// as they stand.</summary>
    public string? Blocked(Command command, bool redo)
    {
        foreach (TextPart part in command.Texts)
        {
            string wanted = redo ? part.Before : part.After;
            string? standing = part.Document is { } doc
                ? doc.Text.Snapshot.ToString()
                : FileText.Load(part.Path)?.Text;
            if (standing != wanted)
            {
                return standing is null && part.Document is null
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

    /// <summary>Whether a command changed a file's text: the document itself where it was open, else its path.</summary>
    public static bool Changed(Command command, OpenDocument document) =>
        command.Texts.Any(t => ReferenceEquals(t.Document, document));

    /// <summary>Takes a command back (or makes it again, given true): its texts put to what they were (or are again),
    /// its moves moved back (or again), each applied by the window (<paramref name="applyText"/>,
    /// <paramref name="applyMove"/>). It answers why not where a put failed; on success it stands in the other stack,
    /// its declines and passed-over forgotten, set against when the put began.</summary>
    public async Task<string?> PutAsync(Command command, bool redo,
        Func<IReadOnlyList<TextPart>, bool, Task<string?>> applyTexts,
        Func<IReadOnlyList<MovePart>, bool, Task<string?>> applyMoves)
    {
        List<Command> from = redo ? undone : done;
        List<Command> to = redo ? done : undone;
        int at = from.IndexOf(command);
        if (at < 0)
        {
            return "the history has let it go";
        }
        long began = Stopwatch.GetTimestamp();
        if (await applyMoves(command.Moves, redo) is { } failedMove)
        {
            return failedMove;
        }
        if (await applyTexts(command.Texts, redo) is { } failedText)
        {
            return failedText;
        }
        from.RemoveAt(at);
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

    private void Keep(Command command)
    {
        done.Add(command);
        while (done.Count > Limit)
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

        /// <summary>The paths of the files whose editors declined it, which pass it over.</summary>
        internal HashSet<string> DeclinedIn { get; } = new(PathNames.Comparer);

        /// <summary>Why a put of it from an editor of a file it left was refused, once; forgotten where it is put.</summary>
        internal string? PassedOver { get; set; }
    }

    /// <summary>One file's text a command changed: as it was and as it is, its document where it was open, its stored
    /// form where it was written closed (<see cref="Closed"/>), and whether putting it writes it saved
    /// (<see cref="Saved"/>, as a rename's does).</summary>
    public sealed class TextPart
    {
        internal TextPart(string path, string before, string after, OpenDocument? document, FileText? closed, bool saved)
        {
            Path = path;
            Before = before;
            After = after;
            Document = document;
            Closed = closed;
            Saved = saved;
        }

        public string Path { get; }

        public string Before { get; }

        public string After { get; }

        public OpenDocument? Document { get; }

        /// <summary>The file as it was stored before, where it was written closed; null where it was open.</summary>
        public FileText? Closed { get; }

        /// <summary>Whether putting this part writes the file saved, as a rename's edits are saved as they are applied.</summary>
        public bool Saved { get; }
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
        private readonly Dictionary<string, (OpenDocument Document, string Before, bool Saved)> watching = new(PathNames.Comparer);
        private readonly List<TextPart> closed = [];
        private readonly List<MovePart> moves = [];
        private bool disposed;

        internal Recording(CommandHistory history, string name)
        {
            this.history = history;
            this.name = name;
        }

        /// <summary>Watches an open file the command changes: its text as it stands now against as it stands when the
        /// recording ends; <paramref name="saved"/> where the command writes it saved.</summary>
        public void Watch(OpenDocument document, bool saved = false)
        {
            if (!watching.ContainsKey(document.Path))
            {
                watching[document.Path] = (document, document.Text.Snapshot.ToString(), saved);
            }
        }

        /// <summary>A closed file the command wrote: its text before (<paramref name="before"/>'s) and after
        /// (<paramref name="after"/>), in the storage it was read with.</summary>
        public void WroteClosed(string path, FileText before, string after) =>
            closed.Add(new TextPart(path, before.Text, after, null, before, saved: false));

        /// <summary>A file or folder the command moved, from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public void Move(string from, string to) => moves.Add(new MovePart(from, to));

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
            }
            List<TextPart> texts = [.. closed];
            foreach ((string path, (OpenDocument document, string before, bool saved)) in watching)
            {
                string after = document.Text.Snapshot.ToString();
                if (after != before)
                {
                    texts.Add(new TextPart(path, before, after, document, null, saved));
                }
            }
            moves.RemoveAll(m => PathNames.Same(m.From, m.To));
            if (texts.Count + moves.Count == 0 || (texts.Count == 1 && moves.Count == 0 && texts[0].Closed is null))
            {
                // One open file's text alone is that file's own undo step.
                return;
            }
            history.Keep(new Command(name, started, texts, moves));
        }
    }
}
