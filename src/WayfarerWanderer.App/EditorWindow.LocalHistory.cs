// From Passenger 914d39e52 src/Passenger.App/MainWindow.LocalHistory.cs, MIT (notices/Passenger/LICENSE): English literals
// in place of Words; without the agents' and refactorings' named change sets (Wayfarer's refactorings write through the
// language server's edits, saved as any save is) and the command history's one step over many files (Wayfarer has none):
// an open file is put back as its own undoable step, a closed one written, one made since moved to the Trash as the
// Explorer's Delete does; the folder watcher's changes heard here and told to the history once they pause.
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>Local History: each version of the open folder's files saved, changed elsewhere ("External change"), deleted
/// or moved, with labels (Put Label's), in its tool window. File › Local History has Show History (the file shown, or the
/// Explorer's chosen row), Show Project History, Recent Changes and Put Label; the Explorer has Show History too. A version
/// shows beside the file now, an arrow putting one change back in an open file; Revert puts the whole version back.</summary>
public sealed partial class EditorWindow
{
    private const string LocalHistoryMenu = "File/Local History";
    private const string LocalHistoryGroup = "Local History";

    private LocalHistoryView? localHistoryView;
    private string? keptStateRoot;

    /// <summary>The folder watcher's changes not yet told to the history, and those of them that came (made, moved in).</summary>
    private readonly HashSet<string> heardChanges = new(PathNames.Comparer);
    private readonly HashSet<string> heardComing = new(PathNames.Comparer);
    private Timer? historyQuiet;

    /// <summary>How long the folder's changes pause before the history is told of them.</summary>
    private static readonly TimeSpan HistoryQuiet = TimeSpan.FromMilliseconds(300);

    /// <summary>Where the IDE keeps a folder's own state (its bookmarks and Local History): the application's state folder,
    /// or one given (a test's); none, and the history keeps nothing.</summary>
    public string? KeptStateRoot
    {
        get => keptStateRoot ?? EditorApplication.State?.Root;
        set => keptStateRoot = value;
    }

    /// <summary>How long and how much Local History keeps, and its clock: 5 days of activity unless given.</summary>
    public HistoryKeeping HistoryKeeping { get; set; } = new();

    /// <summary>The open folder's Local History, or null with none open (or no state kept).</summary>
    public LocalHistory? LocalHistory => Session?.LocalHistory;

    /// <summary>The Local History tool window, built as it is first shown or asked for.</summary>
    public LocalHistoryView LocalHistoryWindow => localHistoryView ?? (LocalHistoryView)ToolDock[ToolWindowIds.LocalHistory].Content;

    private void AddLocalHistory()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.LocalHistory, "Local History", IconKeys.History, () =>
        {
            localHistoryView = new LocalHistoryView();
            localHistoryView.ActionRequested += (_, action) => Actions.TryExecute(action);
            return localHistoryView;
        }, ToolAnchor.BottomLeft)
        {
            Tools = () => localHistoryView?.Tabs,
        });
        Actions.Registry.Add(new IdeAction(AppActions.ShowLocalHistory, "Show Local History", LocalHistoryGroup, context => ShowLocalHistory(HistoryTarget(context)!))
        {
            TitleIn = _ => "Show History",
            WhyNot = context => LocalHistory is null ? Refusals.NoFolder : HistoryTarget(context) is null ? Refusals.NoFile : null,
            Menus = [new MenuPlace(LocalHistoryMenu, 0, 0)],
        });
        Actions.Registry.Add(new IdeAction(AppActions.ShowProjectHistory, "Show Local History for Project", LocalHistoryGroup, _ => ShowLocalHistory(Session!.Root))
        {
            TitleIn = _ => "Show Project History",
            WhyNot = _ => LocalHistory is null ? Refusals.NoFolder : null,
            Menus = [new MenuPlace(LocalHistoryMenu, 1, 0)],
        });
        Actions.Registry.Add(new IdeAction(AppActions.RecentChanges, "Recent Changes", LocalHistoryGroup, _ => IdeErrors.Observe(ShowRecentChangesAsync()))
        {
            WhyNot = _ => LocalHistory is null ? Refusals.NoFolder : null,
            Menus = [new MenuPlace(LocalHistoryMenu, 1, 1)],
        });
        Actions.Registry.Add(new IdeAction(AppActions.PutLabel, "Put Label…", LocalHistoryGroup, _ => ShowPutLabel())
        {
            WhyNot = _ => LocalHistory is null ? Refusals.NoFolder : null,
            Menus = [new MenuPlace(LocalHistoryMenu, 1, 2)],
        });
        // What another Wayfarer on the same state kept while the person was away is listed as they come back.
        Activated += (_, _) => LocalHistory?.LookAgain();
        historyQuiet = new Timer(_ => TellHistory(), null, Timeout.Infinite, Timeout.Infinite);
        Closed += (_, _) => historyQuiet.Dispose();
    }

    /// <summary>What Show History is of: the Explorer's chosen row where its menu or keys ask, else the file shown.</summary>
    private string? HistoryTarget(ActionContext context) => InExplorer(context) ? RowOf(context)?.Path : SourcePath;

    /// <summary>A file the editor opened: its content is what the history knows of it from now.</summary>
    private void LookAt(OpenDocument document)
    {
        if (LocalHistory is not { } history || !history.Keeps(document.Path))
        {
            return;
        }
        try
        {
            if (new FileInfo(document.Path).Length <= FileText.KeptLimit)
            {
                history.Looked(document.Path, FileText.Read(document.Path));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Gone or held as it opened: the history learns of it at its next save.
        }
    }

    /// <summary>A change the folder watcher heard (on its own thread): told to the history once the changes pause.</summary>
    private void HeardForHistory(string path, bool came)
    {
        lock (heardChanges)
        {
            heardChanges.Add(path);
            if (came)
            {
                heardComing.Add(path);
            }
        }
        historyQuiet?.Change(HistoryQuiet, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The changes heard since the last pause told to the open folder's history.</summary>
    private void TellHistory()
    {
        string[] paths;
        string[] came;
        lock (heardChanges)
        {
            paths = [.. heardChanges];
            came = [.. heardComing];
            heardChanges.Clear();
            heardComing.Clear();
        }
        if (paths.Length > 0)
        {
            LocalHistory?.Noticed(paths, came);
        }
    }

    /// <summary>Show History: a file's or folder's versions in a tab of the Local History window (the one open for it, if
    /// any); null, with why in the status bar, for one outside the open folder.</summary>
    public HistoryTab? ShowLocalHistory(string path)
    {
        if (LocalHistory is not { } history || Session is not { } session)
        {
            StatusText = Refusals.NoFolder;
            return null;
        }
        string full = PathNames.Canonical(path);
        if (!PathNames.Within(full, PathNames.Canonical(session.Root)) && !history.KeepsUnsaved(full))
        {
            StatusText = $"{Path.GetFileName(full)} is outside the open folder";
            return null;
        }
        bool isFolder = Directory.Exists(full);
        ToolDock.Show(ToolWindowIds.LocalHistory);
        return LocalHistoryWindow.Show(full, Path.GetFileName(Path.TrimEndingDirectorySeparator(full)),
            () => new HistoryTab(history, new HistoryHost(p => documents.GetValueOrDefault(p), ReadText, (files, activity) => RevertAsync(files, activity), Diffs, () => Session?.Root), full, isFolder));
    }

    /// <summary>Recent Changes: the folder's change sets, newest first; the one chosen opens in the project's history.</summary>
    public async Task<RecentChangesPopup?> ShowRecentChangesAsync()
    {
        if (LocalHistory is not { } history || Session is not { } session)
        {
            StatusText = Refusals.NoFolder;
            return null;
        }
        string open = PathNames.Canonical(session.Root);
        IReadOnlyList<HistoryEvent> events = history.Snapshot().Events;
        IReadOnlyList<HistoryRow> rows = await BackgroundWork.Run(() => HistoryRows.OfFolder(events, open));
        RecentChangesPopup popup = new(rows);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                IdeErrors.Observe(ShowSetAsync(open, chosen.Set));
            }
        });
        return popup;
    }

    /// <summary>The project's history shown, its row of a change set chosen once the history has been read.</summary>
    private async Task ShowSetAsync(string folder, long set)
    {
        if (ShowLocalHistory(folder) is { } tab)
        {
            await tab.LoadAsync();
            tab.SelectSet(set);
        }
    }

    /// <summary>Put Label: a name, put across the folder's history now.</summary>
    public NamePopup? ShowPutLabel()
    {
        if (LocalHistory is not { } history)
        {
            StatusText = Refusals.NoFolder;
            return null;
        }
        NamePopup popup = ClosingAsking(new NamePopup("Put Label", string.Empty, name =>
        {
            string label = name.Trim();
            if (label.Length == 0)
            {
                return Task.FromResult<string?>("A label needs a name");
            }
            history.Label(label);
            StatusText = $"Label {label} created";
            return Task.FromResult<string?>(null);
        }));
        Ask(popup);
        return popup;
    }

    /// <summary>Puts files back to versions, as one change set of the history named <paramref name="activity"/>: an open
    /// file's text and encoding over the lines that differ, as its own undoable step that writes it
    /// (<see cref="OpenDocument.Revert"/>); a closed one's bytes written as they were; one that did not exist then moved to
    /// the Trash, which the Explorer's Undo brings it back from. A file left alone and said why: one whose path now leads
    /// out of the folder (a link put in its way), a folder standing where the file was, and an open file with unsaved
    /// edits that would go to the Trash. Null once all are written, else why not. Where <paramref name="session"/>
    /// and <paramref name="generation"/> are given (an agent's call), the revert is bound to that workspace: it
    /// stops — writing and deleting nothing more — where the folder changed under it or <paramref name="cancel"/>
    /// was cancelled, and every write and delete re-checks, at its boundary, that the path still lies in the
    /// folder by its links as it stands then, not only as it stood when the version's bytes were read.</summary>
    public async Task<string?> RevertAsync(IReadOnlyList<(string Path, string? Version)> files, string activity,
        CancellationToken cancel = default, ProjectSession? session = null, long generation = -1)
    {
        if (LocalHistory is not { } history || Session is not { } current)
        {
            return Refusals.NoFolder;
        }
        ProjectSession expected = session ?? current;
        long expectedGeneration = generation >= 0 ? generation : WorkspaceGeneration;
        cancel.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Session, expected) || WorkspaceGeneration != expectedGeneration
            || !ReferenceEquals(LocalHistory, history))
        {
            return "Not reverted: the open folder changed before the revert ran";
        }
        string folder = PathNames.Canonical(expected.Root);
        bool StillCurrent() => ReferenceEquals(Session, expected) && WorkspaceGeneration == expectedGeneration
            && ReferenceEquals(LocalHistory, history);
        List<string> refused = [];
        List<string> doomed = [];
        bool stopped = false;
        using (history.During(activity, files.Select(f => f.Path)))
        {
            foreach ((string path, string? version) in files)
            {
                cancel.ThrowIfCancellationRequested();
                string name = Path.GetFileName(path);
                if (!StillCurrent())
                {
                    refused.Add($"{name}: the open folder changed while the revert ran");
                    stopped = true;
                    break;
                }
                if (LeadsOutOf(path, folder))
                {
                    refused.Add($"{name}: its path now leads outside the open folder");
                    continue;
                }
                if (Directory.Exists(path))
                {
                    refused.Add($"{name}: a folder stands where the file was");
                    continue;
                }
                if (version is null)
                {
                    if (documents.GetValueOrDefault(path) is { IsModified: true })
                    {
                        refused.Add($"{name}: it has unsaved changes");
                    }
                    else if (File.Exists(path))
                    {
                        doomed.Add(path);
                    }
                    continue;
                }
                byte[]? bytes = await BackgroundWork.Run(() => history.Content(version), cancel);
                cancel.ThrowIfCancellationRequested();
                if (bytes is null)
                {
                    refused.Add($"{name}: its version is no longer kept");
                    continue;
                }
                // Checked again at the write, after the await: the folder may have changed, and a link may
                // have been put in the path's way while its bytes were read.
                if (!StillCurrent())
                {
                    refused.Add($"{name}: the open folder changed while the revert ran");
                    stopped = true;
                    break;
                }
                if (LeadsOutOf(path, folder))
                {
                    refused.Add($"{name}: its path now leads outside the open folder");
                    continue;
                }
                if (Directory.Exists(path))
                {
                    refused.Add($"{name}: a folder stands where the file was");
                    continue;
                }
                try
                {
                    OpenDocument? open = documents.GetValueOrDefault(path);
                    // An open file holding no text it can take (a binary file's) is written, and read again as any change on disk is.
                    if (open is null || !open.Revert(bytes, Carets(open)))
                    {
                        if (LeadsOutOf(path, folder))
                        {
                            refused.Add($"{name}: its path now leads outside the open folder");
                            continue;
                        }
                        FileText.Restore(path, bytes);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    refused.Add($"{name}: {error.Message}");
                }
            }
            if (!stopped)
            {
                cancel.ThrowIfCancellationRequested();
                // Every delete re-checks the folder and the path's links at its boundary too.
                List<string> deletable = [];
                foreach (string path in doomed)
                {
                    if (!StillCurrent())
                    {
                        refused.Add($"{Path.GetFileName(path)}: the open folder changed while the revert ran");
                    }
                    else if (LeadsOutOf(path, folder))
                    {
                        refused.Add($"{Path.GetFileName(path)}: its path now leads outside the open folder");
                    }
                    else
                    {
                        deletable.Add(path);
                    }
                }
                if (deletable.Count > 0 && StillCurrent() && !await DeleteAsync(deletable))
                {
                    refused.Add($"{Plural.Listed([.. deletable.Select(Path.GetFileName).OfType<string>()])} could not be deleted");
                }
            }
        }
        string? problem = refused.Count == 0 ? null : $"Not reverted: {string.Join("; ", refused)}";
        StatusText = problem ?? activity;
        return problem;
    }

    /// <summary>Puts a file or folder back as it was before Local History's change set <paramref name="set"/>, as an
    /// agent's <c>local_history_revert</c> asks: a folder's files that differ since the set, or a file's text before
    /// it (none where it did not exist then). Null once put back, else why not. Bound where given to the call's
    /// workspace (<paramref name="session"/>, <paramref name="generation"/>) and cancelled with its token: after
    /// every await it stands down where either no longer holds, before anything is written.</summary>
    public async Task<string?> RevertLocalHistoryAsync(string path, long set, CancellationToken cancel = default,
        ProjectSession? session = null, long generation = -1)
    {
        if (LocalHistory is not { } history || Session is not { } current)
        {
            return Refusals.NoFolder;
        }
        ProjectSession expected = session ?? current;
        long expectedGeneration = generation >= 0 ? generation : WorkspaceGeneration;
        if (!ReferenceEquals(Session, expected) || WorkspaceGeneration != expectedGeneration)
        {
            return "Not reverted: the open folder changed before the revert ran";
        }
        cancel.ThrowIfCancellationRequested();
        string full = PathNames.Canonical(path);
        (IReadOnlyList<HistoryEvent> events, IReadOnlyDictionary<string, string?> known) = history.Snapshot();
        if (Directory.Exists(full))
        {
            HistoryRow row = HistoryRows.OfFolder(events, full).FirstOrDefault(r => r.Set == set)
                ?? throw new ArgumentException($"No change set {set} is in the history of {Path.GetFileName(full)}; local_history lists those there are");
            IReadOnlyList<HistoryDifference> since = await BackgroundWork.Run(() => HistoryRows.Since(events, known, set, full), cancel);
            cancel.ThrowIfCancellationRequested();
            return await RevertAsync([.. since.Select(d => (d.Path, d.Then))], HistoryTab.RevertName(row), cancel, expected, expectedGeneration);
        }
        HistoryRow fileRow = HistoryRows.OfFile(events, known, full).FirstOrDefault(r => r.Set == set)
            ?? throw new ArgumentException($"No change set {set} is in the history of {Path.GetFileName(full)}; local_history lists those there are");
        return await RevertAsync([(full, fileRow.Version)], HistoryTab.RevertName(fileRow), cancel, expected, expectedGeneration);
    }

    /// <summary>Whether writing a path now would land outside the folder: it lies outside it, or it or a folder it is in
    /// (up to the open folder) is a link whose target does.</summary>
    private static bool LeadsOutOf(string path, string folder)
    {
        string full = PathNames.Canonical(path);
        if (!PathNames.IsUnder(full, folder))
        {
            return true;
        }
        for (string? at = full; at is not null && PathNames.IsUnder(at, folder); at = Path.GetDirectoryName(at))
        {
            try
            {
                FileSystemInfo entry = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
                if (entry.Exists && entry.LinkTarget is not null
                    && (entry.ResolveLinkTarget(returnFinalTarget: true) is not { } target || !PathNames.Within(PathNames.Canonical(target.FullName), folder)))
                {
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>What the history has not seen of files the Explorer is about to move or delete read now, so their content
    /// before is kept (a file never opened nor changed would otherwise leave nothing to put back). A folder's files are read
    /// up to a few thousand, each no larger than a file the editor opens.</summary>
    private void CaptureForHistory(string path)
    {
        if (LocalHistory is not { } history)
        {
            return;
        }
        try
        {
            IEnumerable<string> found = Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(2000)
                : File.Exists(path) ? [path] : [];
            foreach (string file in found)
            {
                string full = PathNames.Canonical(file);
                if (history.Keeps(full) && new FileInfo(full).Length <= FileText.KeptLimit)
                {
                    history.Looked(full, FileText.Read(full));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Read what could be read; the rest is gone without a version, as the watcher alone would leave it.
        }
    }
}
