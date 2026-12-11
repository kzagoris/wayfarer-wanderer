// From Passenger 914d39e52 src/Passenger.App/MainWindow.Bookmarks.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; the open files' ribbons set on their shared decorations, which a resting split's editor draws too.
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>The window's bookmarks, the open folder's (its session's <see cref="ProjectSession.Bookmarks"/>): Toggle
/// Bookmark on the caret's line, the numbered ones' Toggle and Go to, Next and Previous across files, the Bookmarks window,
/// and every open file's ribbons, which follow its lines as it is edited.</summary>
public sealed partial class EditorWindow
{
    private const string BookmarksGroup = "Bookmarks";

    private BookmarksView? bookmarksView;

    /// <summary>The bookmarks of a folder no longer open, kept while no folder is, so the window's view always has a store.</summary>
    private readonly BookmarkStore noBookmarks = new();

    /// <summary>What each open file's edits are followed by, so its bookmarks move with its lines.</summary>
    private readonly Dictionary<OpenDocument, EventHandler<DocumentChangedEventArgs>> followedMarks = [];

    /// <summary>The open folder's bookmarks (none kept while no folder is open).</summary>
    public BookmarkStore Bookmarks => Session?.Bookmarks ?? noBookmarks;

    /// <summary>The Bookmarks window's view, built as it is first shown or asked for.</summary>
    public BookmarksView BookmarksWindow => bookmarksView ?? (BookmarksView)ToolDock[ToolWindowIds.Bookmarks].Content;

    private void AddBookmarksWindow()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Bookmarks, "Bookmarks", IconKeys.Bookmark, MakeBookmarks, ToolAnchor.LeftBottom)
        {
            Action = AppActions.ShowBookmarks,
            ActionTitle = "Bookmarks Tool Window",
        });
        Actions.Registry.Add(new IdeAction(AppActions.ToggleBookmark, "Toggle Bookmark", BookmarksGroup, _ => Bookmarks.Toggle(SourcePath!, Editor.CaretPosition.Line))
        {
            WhyNot = NeedsBookmarkLine,
        });
        Step(AppActions.NextBookmark, "Next Bookmark", 1);
        Step(AppActions.PreviousBookmark, "Previous Bookmark", -1);
        for (int n = 0; n < AppActions.NumberedBookmarks.Count; n++)
        {
            char digit = (char)('0' + n);
            Actions.Registry.Add(new IdeAction(AppActions.NumberedBookmarks[n].Toggle, $"Toggle Bookmark {digit}", BookmarksGroup,
                _ => Bookmarks.ToggleNumbered(SourcePath!, Editor.CaretPosition.Line, digit))
            {
                WhyNot = NeedsBookmarkLine,
            });
            Actions.Registry.Add(new IdeAction(AppActions.NumberedBookmarks[n].GoTo, $"Go to Bookmark {digit}", BookmarksGroup, _ => GoToBookmark(Bookmarks.Numbered(digit)!))
            {
                WhyNot = _ => Bookmarks.Numbered(digit) is null ? $"No bookmark is numbered {digit}" : null,
            });
        }

        void Step(string id, string title, int step) => Actions.Registry.Add(new IdeAction(id, title, BookmarksGroup,
            _ => GoToBookmark(Bookmarks.Next(SourcePath, SourcePath is null ? -1 : Editor.CaretPosition.Line, step)!))
        {
            WhyNot = _ => Bookmarks.All.Count == 0 ? "No bookmarks are set" : null,
        });
    }

    /// <summary>Why a bookmark cannot be set on the caret's line: no folder, or no file shown.</summary>
    private string? NeedsBookmarkLine(ActionContext context) =>
        Session is null ? Refusals.NoFolder : SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : null;

    private BookmarksView MakeBookmarks()
    {
        BookmarksView view = bookmarksView = new BookmarksView(Bookmarks, LineOf, () => Session?.Root);
        view.GoToRequested += (_, bookmark) => GoToBookmark(bookmark);
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        return view;
    }

    /// <summary>Goes to a bookmark's line, the editor taking the keys.</summary>
    public void GoToBookmark(Bookmark bookmark)
    {
        NavigateTo(bookmark.Path, new TextPosition(bookmark.Line, 0));
        Editor.Focus();
    }

    /// <summary>A file's line's text, as the open file has it, else as the disk does; empty where it has no such line.</summary>
    private string LineOf(string path, int line)
    {
        if (documents.TryGetValue(path, out OpenDocument? open))
        {
            TextSnapshot text = open.Document.Snapshot;
            return line < text.LineCount ? text.GetLineText(line) : string.Empty;
        }
        try
        {
            return File.Exists(path) && new FileInfo(path).Length <= 4 * 1024 * 1024 ? File.ReadLines(path).Skip(line).FirstOrDefault() ?? string.Empty : string.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>A session's bookmarks in the Bookmarks window and the open files' ribbons, while it is the window's.</summary>
    private void BindBookmarks(ProjectSession next)
    {
        bookmarksView?.Bind(next.Bookmarks);
        next.Bookmarks.Changed += (_, path) =>
        {
            if (Session != next)
            {
                return;
            }
            foreach (OpenDocument document in documents.Values.Where(d => PathNames.Same(d.Path, path)))
            {
                ShowBookmarks(document.Document, document.Path);
            }
        };
    }

    /// <summary>The Bookmarks window shows no folder's bookmarks: the folder closed.</summary>
    private void UnbindBookmarks() => bookmarksView?.Bind(noBookmarks);

    /// <summary>A file opened: its bookmarks move with its text, and its ribbons show.</summary>
    private void FollowBookmarks(OpenDocument document)
    {
        var session = Session;
        if (followedMarks.ContainsKey(document))
        {
            return;
        }
        Breakpoints.Model.Attach(document.Path, document.Document);
        session?.Bookmarks.Attach(document.Path, document.Document);
        EventHandler<DocumentChangedEventArgs> follow = (_, change) =>
        {
            if (Session == session)
            {
                Breakpoints.Model.Follow(document.Path, change);
                session?.Bookmarks.Follow(document.Path);
            }
        };
        document.Document.Changed += follow;
        followedMarks[document] = follow;
        ShowBookmarks(document.Document, document.Path);
    }

    /// <summary>A file let go of: its bookmarks stay on the lines they were carried to.</summary>
    private void ForgetBookmarks(OpenDocument document)
    {
        if (followedMarks.Remove(document, out EventHandler<DocumentChangedEventArgs>? follow))
        {
            document.Document.Changed -= follow;
        }
        Breakpoints.Model.Detach(document.Path);
        Session?.Bookmarks.Detach(document.Path);
    }

    /// <summary>Sets a text's ribbons on its decorations, which every editor showing it draws, a resting split's too.</summary>
    private void ShowBookmarks(TextDocument document, string path)
    {
        if (shown.TryGetValue(document, out Shown? held))
        {
            held.Decorations.SetBookmarks(Bookmarks.LinesIn(path), Bookmarks.MnemonicsIn(path));
        }
    }
}
