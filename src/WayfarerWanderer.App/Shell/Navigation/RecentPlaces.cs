// From Passenger 914d39e52 src/Passenger.App/Navigation/NavigationHistory.cs, MIT (notices/Passenger/LICENSE): its places
// left and edited alone, which Recent Locations lists (Wayfarer's Back and Forward keep their own lists, in
// EditorWindow.Navigation); a place carried by an anchor in its file's text while the file is open, as upstream's are.
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A place Recent Locations lists: its file, its offset and that offset's line as last read, and whether it was
/// edited there.</summary>
public sealed record RecentPlace(string Path, int Offset, int Line, bool Edited);

/// <summary>The places left (by a navigation, or for another file) and edited, the latest last, which Recent Locations lists
/// the latest first, one for each stretch of a file. Two places in a file fewer than <see cref="NearLines"/> lines apart are
/// one, the later; each list keeps at most <see cref="Limit"/>. A place in an open file moves with its text by an anchor in
/// it; let go of as its file closes (<see cref="Release"/>), it stays where it was last read, and is carried again once the
/// file opens again (<see cref="Attach"/>). A file renamed or moved, or its folder, takes its places along (<see cref="Moved"/>).</summary>
public sealed class RecentPlaces
{
    /// <summary>How many places each list keeps.</summary>
    public const int Limit = 150;

    /// <summary>Two places in a file fewer lines apart than this are one.</summary>
    public const int NearLines = 4;

    private readonly List<Kept> visited = [];
    private readonly List<Kept> edited = [];
    private long count;

    /// <summary>A place left: a navigation's start, or a file left for another. With <paramref name="carry"/> false its text
    /// only reads its line, the file closing (its last tab closed as the next is shown).</summary>
    public void Visited(string path, int offset, TextDocument? text, bool carry = true) => Merge(visited, path, offset, text, edited: false, carry);

    /// <summary>A place edited.</summary>
    public void Edited(string path, int offset, TextDocument? text) => Merge(edited, path, offset, text, edited: true, carry: true);

    /// <summary>The places, the latest first: those left and edited, or with <paramref name="editedOnly"/> those edited, one
    /// for each stretch of a file, none near <paramref name="here"/> (the caret's place) nor in a file <paramref name="exists"/>
    /// says is gone.</summary>
    public IReadOnlyList<RecentPlace> Recent(bool editedOnly, (string Path, int Line)? here, Func<string, bool>? exists = null)
    {
        List<RecentPlace> listed = [];
        foreach (Kept kept in (editedOnly ? edited : visited.Concat(edited)).OrderByDescending(k => k.When))
        {
            RecentPlace place = kept.Read();
            if ((here is not { } caret || !Near(caret.Path, caret.Line, place.Path, place.Line))
                && listed.All(l => !Near(l.Path, l.Line, place.Path, place.Line)) && exists?.Invoke(place.Path) != false)
            {
                listed.Add(place);
            }
        }
        return listed;
    }

    /// <summary>Forgets a place Recent Locations listed (its Delete), with those near it.</summary>
    public void Forget(RecentPlace place)
    {
        Remove(visited, place.Path, place.Line);
        Remove(edited, place.Path, place.Line);
    }

    /// <summary>A file's text let go of (its last tab closed): its places stay at the offsets last read.</summary>
    public void Release(TextDocument text)
    {
        foreach (Kept kept in visited.Concat(edited).Where(k => ReferenceEquals(k.Text, text)))
        {
            kept.Freeze();
        }
    }

    /// <summary>A file opened again: its places let go of as it closed are carried by its text again, each at the offset
    /// last read (or where the text now ends).</summary>
    public void Attach(string path, TextDocument text)
    {
        foreach (Kept kept in visited.Concat(edited).Where(k => k.Text is null && PathNames.Same(k.Path, path)))
        {
            kept.Attach(text);
        }
    }

    /// <summary>A file or folder renamed or moved: the places in it, or in any file under it, go with it.</summary>
    public void Moved(string from, string to)
    {
        foreach (Kept kept in visited.Concat(edited).Where(k => PathNames.Within(k.Path, from)))
        {
            kept.Path = PathNames.Moved(kept.Path, from, to);
        }
    }

    /// <summary>Forgets every place: the folder closed or another opened.</summary>
    public void Clear()
    {
        foreach (Kept kept in visited.Concat(edited))
        {
            kept.Freeze();
        }
        visited.Clear();
        edited.Clear();
    }

    private void Merge(List<Kept> places, string path, int offset, TextDocument? text, bool edited, bool carry)
    {
        int line = text is null ? 0 : text.Snapshot.GetLineFromOffset(Math.Clamp(offset, 0, text.Snapshot.Length));
        Remove(places, path, line);
        places.Add(new Kept(path, offset, line, carry ? text : null, edited, ++count));
        if (places.Count > Limit)
        {
            places[0].Freeze();
            places.RemoveAt(0);
        }
    }

    private static void Remove(List<Kept> places, string path, int line)
    {
        for (int i = places.Count - 1; i >= 0; i--)
        {
            RecentPlace read = places[i].Read();
            if (Near(read.Path, read.Line, path, line))
            {
                places[i].Freeze();
                places.RemoveAt(i);
            }
        }
    }

    private static bool Near(string path, int line, string otherPath, int otherLine) =>
        PathNames.Same(path, otherPath) && Math.Abs(line - otherLine) < NearLines;

    /// <summary>A place kept: carried by an anchor in its file's text while that is held, else at its offset and line.</summary>
    private sealed class Kept
    {
        private Anchor? anchor;
        private int offset;
        private int line;
        private readonly bool edited;

        public Kept(string path, int offset, int line, TextDocument? text, bool edited, long when)
        {
            Path = path;
            this.offset = offset;
            this.line = line;
            this.edited = edited;
            When = when;
            Text = text;
            anchor = text?.AnchorAt(offset, AnchorGravity.Before);
        }

        public string Path { get; set; }

        public long When { get; }

        public TextDocument? Text { get; private set; }

        public RecentPlace Read()
        {
            if (anchor is { IsLive: true } held && Text is { } text)
            {
                TextSnapshot now = text.Snapshot;
                offset = Math.Clamp(held.Offset, 0, now.Length);
                line = now.GetLineFromOffset(offset);
            }
            return new RecentPlace(Path, offset, line, edited);
        }

        /// <summary>Carried by a text again, the file opened again.</summary>
        public void Attach(TextDocument text)
        {
            Text = text;
            offset = Math.Clamp(offset, 0, text.Snapshot.Length);
            line = text.Snapshot.GetLineFromOffset(offset);
            anchor = text.AnchorAt(offset, AnchorGravity.Before);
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
}
