// From Passenger 914d39e52 src/Passenger.App/Workspace/AnchoredMarks.cs and AnchoredLine.cs, MIT (notices/Passenger/LICENSE):
// AnchoredLine without its column and its marks that come off as their line changes (ILineMark, Edited, Reads), which
// Wayfarer has none of; paths compared as the file system compares them.
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A line (from zero) of a file, carried with the file's text while it is open (<see cref="Attach"/>) by an anchor
/// at its first character: text inserted before it or at its very start pushes it along, so a line broken at its start
/// goes down with its code, and a line removed lands where the removal did. An edit that leaves the anchor inside its line
/// puts it back at the line's start. Closed, it stays where it was.</summary>
public sealed class AnchoredLine(int line)
{
    private Anchor? anchor;
    private TextDocument? text;

    /// <summary>The line as last read from its anchor (<see cref="Follow"/>), or as given.</summary>
    public int Line { get; private set; } = line;

    /// <summary>Carries the line with the text of its file, opened.</summary>
    public void Attach(TextDocument document)
    {
        Detach();
        text = document;
        TextSnapshot now = document.Snapshot;
        LineSpan span = now.GetLine(Math.Clamp(Line, 0, now.LineCount - 1));
        anchor = document.AnchorAt(span.Start, AnchorGravity.After);
    }

    /// <summary>Its file closed: the line stays where it was last read.</summary>
    public void Detach()
    {
        anchor?.Remove();
        anchor = null;
        text = null;
    }

    /// <summary>Reads the line from its anchor after a change, the anchor put back at the line's start; true when it moved.</summary>
    public bool Follow()
    {
        if (anchor is null || text is null)
        {
            return false;
        }
        TextSnapshot now = text.Snapshot;
        int offset = anchor.Offset;
        int line = now.GetLineFromOffset(offset);
        int start = now.GetLineStart(line);
        if (start != offset)
        {
            anchor.MoveTo(start);
        }
        if (line == Line)
        {
            return false;
        }
        Line = line;
        return true;
    }
}

/// <summary>A mark on a line (from zero) of a file, carried with the file's text while it is open by an anchor in it: a
/// bookmark.</summary>
public abstract class AnchoredMark(string path, int line)
{
    public string Path { get; internal set; } = path;

    public int Line => At.Line;

    internal AnchoredLine At { get; } = new(line);
}

/// <summary>A folder's marks of one kind on files' lines: each in an open file moves with its line, by an anchor in its
/// text, and stays where it was carried as the file closes; a file moved, or a folder of them, takes its marks along.</summary>
public abstract class AnchoredMarks<T>
    where T : AnchoredMark
{
    /// <summary>Every mark, in the order made.</summary>
    protected List<T> Marks { get; } = [];

    /// <summary>The text of each file open, whose marks it carries.</summary>
    protected Dictionary<string, TextDocument> Open { get; } = new(PathNames.Comparer);

    /// <summary>The marks of a file changed (made, removed or moved), by its path.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>Says the marks of a file changed.</summary>
    protected void Tell(string path) => Changed?.Invoke(this, path);

    /// <summary>A file opened: its marks move with its text until it closes.</summary>
    public void Attach(string path, TextDocument text)
    {
        Open[path] = text;
        foreach (T mark in Marks.Where(m => PathNames.Same(m.Path, path)))
        {
            mark.At.Attach(text);
        }
    }

    /// <summary>A file closed: its marks stay on the lines they were carried to.</summary>
    public void Detach(string path)
    {
        Open.Remove(path);
        foreach (T mark in Marks.Where(m => PathNames.Same(m.Path, path)))
        {
            mark.At.Detach();
        }
    }

    /// <summary>Carries the marks of a file, or of every file in a folder, to where it moved.</summary>
    public void Move(string from, string to)
    {
        HashSet<string> changed = new(PathNames.Comparer);
        foreach (T mark in Marks.Where(m => PathNames.Within(m.Path, from)))
        {
            changed.Add(mark.Path);
            mark.Path = PathNames.Moved(mark.Path, from, to);
            changed.Add(mark.Path);
        }
        PathNames.MoveKeys(Open, from, to);
        foreach (string path in changed)
        {
            Tell(path);
        }
    }
}
