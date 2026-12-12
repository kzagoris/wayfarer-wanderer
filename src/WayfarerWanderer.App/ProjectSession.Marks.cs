using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>What a folder keeps of its own beside its files, in the IDE's state and never in the folder: its bookmarks
/// (<c>bookmarks.json</c>) and its Local History (<c>localHistory/</c>). Neither runs anything, so a folder not trusted keeps
/// both as a trusted one does.</summary>
public sealed partial class ProjectSession
{
    public Debugging.Breakpoints Breakpoints { get; } = new();

    /// <summary>The folder's files' folds as they last closed, kept in <c>folds.json</c> with its other state.</summary>
    public FoldMemory Folds { get; } = new();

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
        Folds.Keep(folder);
        Breakpoints.Keep(folder);
        Breakpoints.Changed += SyncBreakpoints;
        Bookmarks.Restore(kept.Value);
        Bookmarks.Changed += (_, _) => kept.Change(_ => Bookmarks.Capture());
        LocalHistory = stateRoot is null ? null : LocalHistory.Open(Passenger.Core.PathNames.Canonical(Root), stateRoot, keeping);
    }

    /// <summary>The folder let go of: its open files' bookmarks stay where they were carried, and its Local History stops
    /// recording once what it was told is written (waited for a few seconds at most, so a quit right after a save keeps
    /// it).</summary>
    private async Task LetGoOfMarksAsync()
    {
        Folds.Flush();
        Breakpoints.Flush();
        Bookmarks.DetachAll();
        if (LocalHistory is { } history)
        {
            for (int waited = 0; waited < 3000 && history.IsRecording; waited += 20)
            {
                await Task.Delay(20);
            }
            history.Release();
        }
        LocalHistory = null;
    }
}
