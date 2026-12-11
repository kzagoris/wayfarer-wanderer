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
    private readonly List<HistoryPlace> edits = [];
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

    /// <summary>The edited places in the order they were edited, for tests.</summary>
    public IReadOnlyList<HistoryPlace> Edits => edits;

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
            HistoryPlace last = edits[^1];
            int lastLine = last.Offset <= text.Snapshot.Length ? text.Snapshot.GetLineFromOffset(last.Offset) : line;
            if (PathNames.Same(last.Path, path) && Math.Abs(lastLine - line) < RecentPlaces.NearLines)
            {
                edits[^1] = new HistoryPlace(path, clamped);
                editCursor = edits.Count - 1;
                return;
            }
        }
        edits.Add(new HistoryPlace(path, clamped));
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
    public HistoryPlace? LastEdit() => CanLastEdit ? edits[--editCursor] : null;

    /// <summary>Next Edit Location: the edited place after the cursor, the cursor moved to it; null where
    /// there is none.</summary>
    public HistoryPlace? NextEdit() => CanNextEdit ? edits[++editCursor] : null;

    /// <summary>A file or folder renamed or moved: its places in every list go with it.</summary>
    public void Moved(string from, string to)
    {
        Places.Moved(from, to);
        Move(back, from, to);
        Move(forward, from, to);
        Move(edits, from, to);
    }

    /// <summary>Forgets every place: the folder closed or another opened.</summary>
    public void Clear()
    {
        Places.Clear();
        back.Clear();
        forward.Clear();
        edits.Clear();
        editCursor = -1;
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
