using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>What a folder keeps of its own beside its files, in the IDE's state and never in the folder: its bookmarks
/// (<c>bookmarks.json</c>) and its Local History (<c>localHistory/</c>). Neither runs anything, so a folder not trusted keeps
/// both as a trusted one does.</summary>
public sealed partial class ProjectSession
{
    private KeptFile<BookmarksState>? keptBookmarks;

    /// <summary>The folder's bookmarks, kept as they change.</summary>
    public BookmarkStore Bookmarks { get; } = new();

    /// <summary>The folder's Local History, or null where the IDE keeps no state.</summary>
    public LocalHistory? LocalHistory { get; private set; }

    /// <summary>Reads the bookmarks the folder kept under a state folder (in memory alone with none) and opens its Local
    /// History there; from then on each change to the bookmarks is kept.</summary>
    internal void KeepMarks(string? stateRoot, HistoryKeeping keeping)
    {
        string? folder = stateRoot is null ? null : ProjectState.FolderOf(stateRoot, Root);
        KeptFile<BookmarksState> kept = keptBookmarks = new(folder is null ? null : Path.Combine(folder, "bookmarks.json"), () => new BookmarksState());
        Bookmarks.Restore(kept.Value);
        Bookmarks.Changed += (_, _) => kept.Change(_ => Bookmarks.Capture());
        LocalHistory = stateRoot is null ? null : LocalHistory.Open(Passenger.Core.PathNames.Canonical(Root), stateRoot, keeping);
    }

    /// <summary>The folder let go of: its open files' bookmarks stay where they were carried, and its Local History stops
    /// recording (what is queued is still written).</summary>
    private void LetGoOfMarks()
    {
        Bookmarks.DetachAll();
        LocalHistory?.Release();
        LocalHistory = null;
    }
}
