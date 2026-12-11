// After Passenger 914d39e52 src/Passenger.App/Navigation/NavigationHistory.cs (MIT,
// notices/Passenger/LICENSE): one history holding what Back and Forward step through, the places Recent
// Locations lists (RecentPlaces, carried by anchors in their files' texts), and the places edited Last and
// Next Edit Location step through. A place left goes on the back stack; stepping back or forward puts the
// place left on the other; an edit truncates the edit places after the cursor.
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A place in the history: its file and the offset left or edited there.</summary>
public readonly record struct HistoryPlace(string Path, int Offset);

/// <summary>The window's one navigation history: Back and Forward's stacks (the head of each the next step),
/// Recent Locations' places (<see cref="Places"/>), and the edited places in the order they were edited,
/// with a cursor Last and Next Edit Location move. Kept 50 steps each way and 150 edited places, as
/// <see cref="RecentPlaces"/> keeps its own.</summary>
public sealed class NavigationHistory
{
    /// <summary>How many places Back and Forward keep.</summary>
    public const int StepsKept = 50;

    /// <summary>How many edited places Last and Next Edit Location step through.</summary>
    public const int EditsKept = 150;

    private readonly List<HistoryPlace> back = [];
    private readonly List<HistoryPlace> forward = [];
    private readonly List<EditPlace> edits = [];
    private int editCursor = -1;

    /// <summary>The places Recent Locations lists: those left and edited, carried by anchors in open files.</summary>
    public RecentPlaces Places { get; } = new();

    /// <summary>Whether Back has a place to go to.</summary>
    public bool CanBack => back.Count > 0;

    /// <summary>Whether Forward has a place to go to.</summary>
    public bool CanForward => forward.Count > 0;

    /// <summary>Whether Last Edit Location has an earlier edited place: the cursor is past the first edit.</summary>
    public bool CanLastEdit => editCursor > 0;

    /// <summary>Whether Next Edit Location has a later edited place: the cursor is before the last edit.</summary>
    public bool CanNextEdit => editCursor >= 0 && editCursor < edits.Count - 1;

    /// <summary>Whether Last Edit Location from <paramref name="here"/> (the caret's place, where it is known) has
    /// a place: at an edited place, one before it; anywhere else, the latest edit itself.</summary>
    public bool CanLastEditFrom((string Path, int Offset)? here)
    {
        if (here is not { } at)
        {
            return CanLastEdit;
        }
        return ExactEdit(at) is { } exact ? exact > 0 : edits.Count > 0;
    }

    /// <summary>Whether Next Edit Location from <paramref name="here"/> has a place: at an edited place, one after
    /// it; anywhere else is as the cursor stands.</summary>
    public bool CanNextEditFrom((string Path, int Offset)? here)
    {
        if (here is not { } at)
        {
            return CanNextEdit;
        }
        return ExactEdit(at) is { } exact ? exact < edits.Count - 1 : CanNextEdit;
    }

    /// <summary>The edited places in the order they were edited, as they stand now, for tests.</summary>
    public IReadOnlyList<HistoryPlace> Edits => [.. edits.Select(e => e.Read())];

    /// <summary>A place left (a navigation's start, or a file left for another): on the back stack, Forward's
    /// places given up.</summary>
    public void Left(string path, int offset)
    {
        Push(back, new HistoryPlace(path, offset));
        forward.Clear();
    }

    /// <summary>The place Back goes to, taken off its stack; null where Back has none.</summary>
    public HistoryPlace? TakeBack() => Take(back);

    /// <summary>The place Forward goes to, taken off its stack; null where Forward has none.</summary>
    public HistoryPlace? TakeForward() => Take(forward);

    /// <summary>A place stepped back from kept for Forward, or forward from for Back.</summary>
    public void SteppedTo(bool wasBack, HistoryPlace place) => Push(wasBack ? forward : back, place);

    /// <summary>A place edited: in <see cref="Places"/> as every edit is, and on the edit places at the cursor
    /// (those after it given up, as a browser's forward history), the last replaced where this edit stands
    /// within a few lines of it, so a typing burst is one place.</summary>
    public void Edited(string path, int offset, TextDocument? text)
    {
        Places.Edited(path, offset, text);
        int clamped = text is null ? offset : Math.Clamp(offset, 0, text.Snapshot.Length);
        int line = text is null ? 0 : text.Snapshot.GetLineFromOffset(clamped);
        if (editCursor < edits.Count - 1)
        {
            edits.RemoveRange(editCursor + 1, edits.Count - editCursor - 1);
        }
        if (edits.Count > 0 && text is not null)
        {
            HistoryPlace last = edits[^1].Read();
            int lastLine = last.Offset <= text.Snapshot.Length ? text.Snapshot.GetLineFromOffset(last.Offset) : line;
            if (PathNames.Same(last.Path, path) && Math.Abs(lastLine - line) < RecentPlaces.NearLines)
            {
                edits[^1].Freeze();
                edits[^1] = new EditPlace(path, clamped, text);
                editCursor = edits.Count - 1;
                return;
            }
        }
        edits.Add(new EditPlace(path, clamped, text));
        editCursor = edits.Count - 1;
        if (edits.Count > EditsKept)
        {
            int removed = edits.Count - EditsKept;
            edits.RemoveRange(0, removed);
            editCursor -= removed;
        }
    }

    /// <summary>Last Edit Location: the edited place before the cursor, the cursor moved to it; null where
    /// there is none.</summary>
    public HistoryPlace? LastEdit() => CanLastEdit ? edits[--editCursor].Read() : null;

    /// <summary>Next Edit Location: the edited place after the cursor, the cursor moved to it; null where
    /// there is none.</summary>
    public HistoryPlace? NextEdit() => CanNextEdit ? edits[++editCursor].Read() : null;

    /// <summary>Last Edit Location from <paramref name="here"/> (the caret's place): where the caret stands on
    /// an edited place, the one before it; anywhere else (navigated away since the last edit or step), the
    /// latest edit itself, the cursor moved to it. Null where there is none.</summary>
    public HistoryPlace? LastEdit((string Path, int Offset)? here)
    {
        if (here is { } at)
        {
            editCursor = ExactEdit(at) ?? edits.Count;
        }
        return LastEdit();
    }

    /// <summary>Next Edit Location from <paramref name="here"/>: where the caret stands on an edited place, the
    /// one after it, the cursor moved to it; anywhere else, as the cursor stands. Null where there is none.</summary>
    public HistoryPlace? NextEdit((string Path, int Offset)? here)
    {
        if (here is { } at && ExactEdit(at) is { } exact)
        {
            editCursor = exact;
        }
        return NextEdit();
    }

    /// <summary>The index of the edited place the caret stands exactly on (its file and offset as they stand
    /// now), or null where it stands on none.</summary>
    private int? ExactEdit((string Path, int Offset) at)
    {
        for (int i = 0; i < edits.Count; i++)
        {
            HistoryPlace place = edits[i].Read();
            if (PathNames.Same(place.Path, at.Path) && place.Offset == at.Offset)
            {
                return i;
            }
        }
        return null;
    }

    /// <summary>A file's text let go of (its last tab closed): its edited places stay where they were last read,
    /// as <see cref="RecentPlaces"/> places do.</summary>
    public void Release(TextDocument text)
    {
        foreach (EditPlace place in edits.Where(e => ReferenceEquals(e.Text, text)))
        {
            place.Freeze();
        }
    }

    /// <summary>A file opened again: its edited places let go of as it closed are carried by its text again, each
    /// at the offset last read, as <see cref="RecentPlaces"/> places are.</summary>
    public void Attach(string path, TextDocument text)
    {
        foreach (EditPlace place in edits.Where(e => e.Text is null && PathNames.Same(e.Path, path)))
        {
            place.Attach(text);
        }
    }

    /// <summary>A file or folder renamed or moved: its places in every list go with it.</summary>
    public void Moved(string from, string to)
    {
        Places.Moved(from, to);
        Move(back, from, to);
        Move(forward, from, to);
        foreach (EditPlace place in edits.Where(e => PathNames.Within(e.Path, from)))
        {
            place.Path = PathNames.Moved(place.Path, from, to);
        }
    }

    /// <summary>Forgets every place: the folder closed or another opened.</summary>
    public void Clear()
    {
        Places.Clear();
        foreach (EditPlace place in edits)
        {
            place.Freeze();
        }
        back.Clear();
        forward.Clear();
        edits.Clear();
        editCursor = -1;
    }

    /// <summary>An edited place kept: carried by an anchor in its file's text while that is held, as a
    /// <see cref="RecentPlaces"/> place is, so text inserted before it shifts where it is gone to; let go of as
    /// its file closes, it stays where it was last read, and is carried again once the file opens again.</summary>
    private sealed class EditPlace(string path, int offset, TextDocument? text)
    {
        private Anchor? anchor = text?.AnchorAt(offset, AnchorGravity.Before);
        private int offset = offset;

        public string Path { get; set; } = path;

        public TextDocument? Text { get; private set; } = text;

        /// <summary>The place as it stands now, its anchor read where the file is open.</summary>
        public HistoryPlace Read()
        {
            if (anchor is { IsLive: true } held && Text is { } heldText)
            {
                offset = Math.Clamp(held.Offset, 0, heldText.Snapshot.Length);
            }
            return new HistoryPlace(Path, offset);
        }

        /// <summary>Carried by a text again, the file opened again, at the offset last read.</summary>
        public void Attach(TextDocument heldText)
        {
            Text = heldText;
            offset = Math.Clamp(offset, 0, heldText.Snapshot.Length);
            anchor = heldText.AnchorAt(offset, AnchorGravity.Before);
        }

        /// <summary>Stays where it was last read, its text let go of.</summary>
        public void Freeze()
        {
            Read();
            anchor?.Remove();
            anchor = null;
            Text = null;
        }
    }

    private static HistoryPlace? Take(List<HistoryPlace> places)
    {
        if (places.Count == 0)
        {
            return null;
        }
        HistoryPlace place = places[0];
        places.RemoveAt(0);
        return place;
    }

    private static void Push(List<HistoryPlace> places, HistoryPlace place)
    {
        places.Insert(0, place);
        if (places.Count > StepsKept)
        {
            places.RemoveAt(places.Count - 1);
        }
    }

    private static void Move(List<HistoryPlace> places, string from, string to)
    {
        for (int i = 0; i < places.Count; i++)
        {
            if (PathNames.Within(places[i].Path, from))
            {
                places[i] = new HistoryPlace(PathNames.Moved(places[i].Path, from, to), places[i].Offset);
            }
        }
    }
}
