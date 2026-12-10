// From Passenger 914d39e52 src/Passenger.App/ToolWindows/BookmarksView.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; a file told apart from another of its name by its folder (Wayfarer has no projects'
// names to tell them by).
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>The Bookmarks window: every bookmark with its file (told apart from another of its name among them), line and
/// the line's text, in the order they were set; a double-click or Enter goes there, Delete takes it away. It shows the open
/// folder's (<see cref="Bind"/>).</summary>
public sealed class BookmarksView : DockPanel
{
    private BookmarkStore store;
    private readonly Func<string, int, string> lineText;
    private readonly Func<string?> folder;
    private readonly ListBox list;
    private readonly EmptyState placeholder;

    /// <summary>What tells each bookmark's file apart from another of its name among them, by its path.</summary>
    private IReadOnlyDictionary<string, string> apart = new Dictionary<string, string>();

    /// <param name="lineText">A file's line's text, as the open file has it, else as the disk does.</param>
    /// <param name="folder">The open folder, which a file's folder is said from.</param>
    public BookmarksView(BookmarkStore bookmarks, Func<string, int, string> lineText, Func<string?> folder)
    {
        store = bookmarks;
        this.lineText = lineText;
        this.folder = folder;
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
        };
        ReusedRows.Use(list, Row);
        ListKeys.Act(list, new ListActs
        {
            Open = Go,
            Source = Go,
            Remove = () =>
            {
                if (list.SelectedItem is Bookmark gone)
                {
                    store.Remove(gone);
                }
            },
        });
        placeholder = new EmptyState("Bookmarks you set are shown here");
        placeholder.Offer(AppActions.ToggleBookmark, "Toggle Bookmark");
        placeholder.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Children.Add(new Panel { Children = { list, placeholder } });
        store.Changed += OnChanged;
        ListMenus.Attach(list, () => list.SelectedItem is not Bookmark chosen ? [] :
        [
            ListMenus.Source(Go),
            ListMenus.Remove("Remove Bookmark", () => store.Remove(chosen)),
        ]);
        Refresh();
    }

    /// <summary>A bookmark to go to.</summary>
    public event EventHandler<Bookmark>? GoToRequested;

    /// <summary>An action its empty state's link asks the window for.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Shows another folder's bookmarks from now on, its session's in place of the last's.</summary>
    public void Bind(BookmarkStore next)
    {
        store.Changed -= OnChanged;
        store = next;
        store.Changed += OnChanged;
        Refresh();
    }

    private void OnChanged(object? sender, string path) => Refresh();

    /// <summary>The bookmarks listed, in the order they were set.</summary>
    public IReadOnlyList<Bookmark> Rows => list.ItemsSource as IReadOnlyList<Bookmark> ?? [];

    /// <summary>What the list says while it lists nothing, or null while it lists bookmarks.</summary>
    public string? Placeholder => placeholder.IsVisible ? placeholder.Text : null;

    /// <summary>Chooses a row, as a click does.</summary>
    public void Select(Bookmark bookmark) => list.SelectedItem = bookmark;

    /// <summary>Goes to the chosen row's bookmark, as Enter does.</summary>
    public void GoToChosen() => Go();

    /// <summary>Takes the chosen row's bookmark away, as Delete does.</summary>
    public void RemoveChosen()
    {
        if (list.SelectedItem is Bookmark chosen)
        {
            store.Remove(chosen);
        }
    }

    private void Refresh()
    {
        apart = Apart([.. store.All.Select(b => b.Path).Distinct(PathNames.Comparer)], folder());
        list.ItemsSource = store.All.ToList();
        placeholder.IsVisible = store.All.Count == 0;
    }

    /// <summary>Each file whose name another file among them has, by the folder it is in (from the open folder).</summary>
    private static Dictionary<string, string> Apart(IReadOnlyList<string> paths, string? root)
    {
        Dictionary<string, string> told = new(PathNames.Comparer);
        foreach (IGrouping<string, string> named in paths.GroupBy(p => System.IO.Path.GetFileName(p), PathNames.Comparer).Where(g => g.Count() > 1))
        {
            foreach (string path in named)
            {
                string parent = System.IO.Path.GetDirectoryName(path) ?? path;
                told[path] = FileIndex.Shown(parent, root).Replace('\\', '/');
            }
        }
        return told;
    }

    private void Go()
    {
        if (list.SelectedItem is Bookmark bookmark)
        {
            GoToRequested?.Invoke(this, bookmark);
        }
    }

    /// <summary>A bookmark's row: its file and line ("Main.java:4", told apart from another of its name as "Main.java:4
    /// (src/main/java/demo)"), a numbered one's digit before it, then the line's code, muted.</summary>
    private Control Row()
    {
        TextBlock where = new() { Classes = { StyleClasses.Strong }, Width = 220, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock text = new() { Classes = { StyleClasses.Code }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Classes.Add(StyleClasses.Muted);
        // The line takes what the row leaves, so a narrow window ends it in an ellipsis rather than cutting it off.
        DockPanel.SetDock(where, Dock.Left);
        DockPanel row = new() { Height = ListRow.Height, Margin = new Thickness(Gaps.Normal, 0), Children = { where, text } };
        return row.Showing<Bookmark>(bookmark =>
        {
            string place = string.Create(CultureInfo.InvariantCulture, $"{bookmark.Name}:{bookmark.Line + 1}");
            string told = apart.TryGetValue(bookmark.Path, out string? apartBy) ? $"{place} ({apartBy})" : place;
            where.Text = bookmark.Mnemonic is { } digit ? $"{digit}  {told}" : told;
            ToolTip.SetTip(where, bookmark.Path);
            text.Text = lineText(bookmark.Path, bookmark.Line).Trim();
        });
    }
}
