// From Passenger 914d39e52 src/Passenger.App/MainWindow.History.cs (Recent Locations' places), MIT
// (notices/Passenger/LICENSE): English literals; the places a navigation or a switch of file left and those edited kept
// here (RecentPlaces) beside Wayfarer's own Back and Forward; what a place is in read from the outline the navigation bar
// was given (Java and Kotlin), else none.
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>Recent Locations (IntelliJ's Ctrl+Shift+E): the places left and edited, the latest first, each with a few of its
/// lines; pressed again while it is open, it switches to the places changed alone.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How many lines either side of a place its row shows.</summary>
    private const int PlaceLinesAround = 2;

    /// <summary>The window's one navigation history: Back and Forward, Recent Locations' places and the
    /// edited places Last and Next Edit Location step through.</summary>
    private readonly NavigationHistory history = new();

    /// <summary>The places Recent Locations lists, for tests.</summary>
    public RecentPlaces RecentPlaces => history.Places;

    private void AddRecentLocations() =>
        Actions.Registry.Add(new IdeAction(AppActions.RecentLocations, "Recent Locations", NavigateGroup, _ => ShowRecentLocations())
        {
            Words = ["Recently Changed Locations", "Recent Places"],
        });

    /// <summary>Recent Locations; while it is open, its switch turned, as IntelliJ's keys pressed again turn it.</summary>
    public RecentLocationsPopup ShowRecentLocations(bool changedOnly = false)
    {
        if (SearchShown is RecentLocationsPopup open)
        {
            open.ChangedOnly = !open.ChangedOnly;
            return open;
        }
        RecentLocationsPopup popup = new(RecentLocationsAsync, changedOnly);
        popup.Forgot += (_, place) => history.Places.Forget(place);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                RecentPlace place = chosen.Place;
                TextSnapshot? text = documents.TryGetValue(place.Path, out Shell.Workspace.OpenDocument? open) ? open.Document.Snapshot : null;
                NavigateTo(place.Path, text is null ? new TextPosition(chosen.ShownLine, 0) : text.GetPosition(Math.Min(place.Offset, text.Length)));
            }
        });
        return popup;
    }

    /// <summary>The most closed files a listing reads, and the most of their lines in all: the rest are listed without code.</summary>
    private const int MostFilesRead = 64;
    private const int MostLinesRead = 200_000;

    /// <summary>The places Recent Locations lists, with their lines, none near the caret's own place nor in a file gone; a
    /// file's name told apart from another's of that name by its folder. An open file's lines are read from its text as it
    /// is now; a closed file's from disk off the window's thread, as far as its place alone, the files and lines read in all
    /// bounded.</summary>
    public async Task<IReadOnlyList<RecentLocation>> RecentLocationsAsync(bool changedOnly, CancellationToken cancel = default)
    {
        (string, int)? here = Editor.IsVisible && SourcePath is { } caretFile ? (caretFile, Editor.CaretPosition.Line) : null;
        IReadOnlyList<RecentPlace> places = history.Places.Recent(changedOnly, here);
        // What the window alone knows, read here: each open file's text as it is now and the member each place is in.
        (RecentPlace Place, TextSnapshot? Text, string? Member)[] asked = [.. places.Select(place =>
            documents.TryGetValue(place.Path, out Shell.Workspace.OpenDocument? open)
                ? (place, open.Document.Snapshot, MemberAt(place.Path, place.Line))
                : (place, (TextSnapshot?)null, (string?)null))];
        string? root = Session?.Root;
        return await Task.Run(() => Listed(asked, root, cancel), cancel);
    }

    /// <summary>The places' rows, read off the window's thread.</summary>
    private static IReadOnlyList<RecentLocation> Listed(IReadOnlyList<(RecentPlace Place, TextSnapshot? Text, string? Member)> asked, string? root, CancellationToken cancel)
    {
        int filesRead = 0;
        int linesRead = 0;
        List<RecentLocation> listed = [];
        foreach ((RecentPlace place, TextSnapshot? text, string? member) in asked)
        {
            cancel.ThrowIfCancellationRequested();
            string[]? lines;
            int shownLine;
            int first;
            if (text is not null)
            {
                shownLine = Math.Clamp(place.Line, 0, Math.Max(0, text.LineCount - 1));
                first = Math.Max(0, shownLine - PlaceLinesAround);
                int last = Math.Min(text.LineCount - 1, shownLine + PlaceLinesAround);
                lines = [.. Enumerable.Range(first, last - first + 1).Select(text.GetLineText)];
            }
            else
            {
                if (!File.Exists(place.Path))
                {
                    continue;
                }
                (lines, shownLine, first) = filesRead < MostFilesRead && linesRead < MostLinesRead ? ReadAround(place.Path, place.Line, ref linesRead) : (null, place.Line, place.Line);
                filesRead++;
            }
            listed.Add(new RecentLocation(place, Path.GetFileName(place.Path), member, first, lines is null ? string.Empty : string.Join('\n', Dedented(lines)))
            {
                ShownLine = shownLine,
            });
        }
        HashSet<string> shared = [.. listed.GroupBy(l => l.Name, PathNames.Comparer).Where(g => g.Select(l => l.Place.Path).Distinct(PathNames.Comparer).Count() > 1).Select(g => g.Key)];
        return [.. listed.Select(l => shared.Contains(l.Name)
            ? l with { Told = FileIndex.Shown(Path.GetDirectoryName(l.Place.Path) ?? l.Place.Path, root).Replace('\\', '/') }
            : l)];
    }

    /// <summary>A closed file's lines about a place, read from its start no further than the place's last line; a file now
    /// shorter than the place shows its last lines, the place itself kept as it was. Null for a file that cannot be read.</summary>
    private static (string[]? Lines, int ShownLine, int First) ReadAround(string path, int line, ref int linesRead)
    {
        try
        {
            // The last lines read, as many as a row shows: the place's own, or the file's last where it ends before the place.
            Queue<string> kept = new();
            int at = 0;
            foreach (string read in File.ReadLines(path))
            {
                if (at > line + PlaceLinesAround)
                {
                    break;
                }
                if (linesRead >= MostLinesRead)
                {
                    // Out of lines to read: listed without its code.
                    return (null, line, line);
                }
                linesRead++;
                kept.Enqueue(read);
                if (kept.Count > (PlaceLinesAround * 2) + 1)
                {
                    kept.Dequeue();
                }
                at++;
            }
            if (at == 0)
            {
                return ([], 0, 0);
            }
            int lastLine = at - 1;
            int shown = Math.Min(line, lastLine);
            int first = Math.Max(0, shown - PlaceLinesAround);
            int last = Math.Min(lastLine, shown + PlaceLinesAround);
            int keptFirst = lastLine - kept.Count + 1;
            return ([.. kept.Skip(first - keptFirst).Take(last - first + 1)], shown, first);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, line, line);
        }
    }

    /// <summary>A place's lines, tabs as four spaces and the indentation they all share taken off.</summary>
    private static string[] Dedented(string[] lines)
    {
        string[] spaced = [.. lines.Select(l => l.Replace("\t", "    ", StringComparison.Ordinal).TrimEnd())];
        int common = spaced.Where(l => l.Length > 0).Select(l => l.Length - l.TrimStart(' ').Length).DefaultIfEmpty(0).Min();
        return [.. spaced.Select(l => l.Length >= common ? l[common..] : l)];
    }

    /// <summary>The type and member a line of a file is in, from the outline the navigation bar was given it (a Java or
    /// Kotlin file's, while it is open), else null.</summary>
    private string? MemberAt(string path, int line)
    {
        if (!documents.TryGetValue(path, out Shell.Workspace.OpenDocument? open) || !cachedOutlines.TryGetValue(open.Document, out (int Version, IReadOnlyList<SymbolRow> Rows) cached))
        {
            return null;
        }
        List<SymbolRow> chain = [];
        foreach (SymbolRow row in cached.Rows)
        {
            if (!row.Spans(line))
            {
                continue;
            }
            while (chain.Count > 0 && chain[^1].Depth >= row.Depth)
            {
                chain.RemoveAt(chain.Count - 1);
            }
            chain.Add(row);
        }
        string[] names = [.. chain.Where(r => r.Kind is not (SymbolKind.Package or SymbolKind.Namespace or SymbolKind.Module)).Select(r => r.Name)];
        return names.Length == 0 ? null : string.Join(" › ", names.TakeLast(2));
    }

    /// <summary>A place left, for Recent Locations: its file's text carries it while open. A file whose last tab closed as
    /// the next is shown is let go of already, but the editor still shows its text: its line is read from that.</summary>
    private void RememberPlaceLeft(string path, int offset)
    {
        if (documents.TryGetValue(path, out Shell.Workspace.OpenDocument? open))
        {
            history.Places.Visited(path, offset, open.Document);
        }
        else if (SourcePath is { } shown && PathNames.Same(shown, path))
        {
            history.Places.Visited(path, offset, Editor.Document, carry: false);
        }
    }
}
