// From Passenger 873631443 src/Passenger.App/MainWindow.Search.cs, MIT (notices/Passenger/LICENSE), Find in Files only.
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>Find in Files and Replace in Files, as Passenger has them: over the open folder, a module, a directory or a
/// named scope (the recent files, the open files, the file shown), under a file mask, an open file searched as the editor
/// has it. The scope, the mask, the directories and masks used lately and each folder's last search are kept while the
/// window is open.</summary>
public sealed partial class EditorWindow
{
    internal Func<Task>? AgentReplacementPrepared { get; set; }

    internal int ReplaceBatchLimit { get; set; } = FileSearch.ReplaceBatchFiles;

    public const string RecentlyViewedScope = "Recently Viewed Files";
    public const string OpenFilesScope = "Open Files";
    public const string CurrentFileScope = "Current File";

    /// <summary>The most directories and masks kept.</summary>
    private const int FindKept = 15;

    private SearchScopeKind findKind;
    private string? findModule;
    private string? findDirectory;
    private string? findNamed;
    private string? findMask;
    private bool findRecursive = true;
    private readonly List<string> findDirectories = [];
    private readonly List<string> findMasks = [];

    /// <summary>What was looked for last in each folder opened.</summary>
    private readonly Dictionary<string, SearchQuery> findLast = new(PathNames.Comparer);

    private void AddFindInFiles()
    {
        AddFind(AppActions.FindInFiles, "Find in Files…", c => ShowFindInFiles(replace: false, ExplorerScope(c)));
        AddFind(AppActions.ReplaceInFiles, "Replace in Files…", c => ShowFindInFiles(replace: true, ExplorerScope(c)));

        void AddFind(string id, string title, Action<ActionContext> run) =>
            Actions.Registry.Add(new IdeAction(id, title, "Edit", run) { WhyNot = _ => Session is null ? Refusals.NoFolder : null });
    }

    /// <summary>The scope Find in Files takes on a row of the Project tool window: a folder's as a directory (a module's
    /// as the module), else the scope kept.</summary>
    private SearchScope? ExplorerScope(ActionContext context)
    {
        if (RowOf(context) is not { Kind: NodeKind.Folder, Path: { } folder })
        {
            return null;
        }
        SearchScope kept = KeptScope();
        return Modules().FirstOrDefault(m => PathNames.Same(m.Folder, folder)) is { } module
            ? kept with { Kind = SearchScopeKind.Module, Module = module.Folder }
            : kept with { Kind = SearchScopeKind.Directory, Directory = folder };
    }

    /// <summary>The modules of every build by name, those of one name in two builds by their labels, their folders each once, there or not; none before the project is read.</summary>
    internal IReadOnlyList<SearchModule> Modules() =>
        [.. (Session?.Linked.Builds ?? []).SelectMany(build => build.Snapshot.Modules.DistinctBy(m => Path.TrimEndingDirectorySeparator(Path.GetFullPath(m.Root)), PathNames.Comparer)
            .Select(m => new SearchModule(build.Label(m.Name), m.Root))).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The scope kept, which the popup opens on: the module and directory chosen last, else the shown file's.</summary>
    private SearchScope KeptScope()
    {
        IReadOnlyList<SearchModule> modules = Modules();
        string? module = findModule is not null && modules.Any(m => m.Folder == findModule) ? findModule
            : (OpenFileModule() is { } own ? modules.FirstOrDefault(m => PathNames.Same(Path.GetFullPath(m.Folder), Path.GetFullPath(own.Root)))?.Folder : null) ?? modules.FirstOrDefault()?.Folder;
        string? directory = findDirectory ?? (SourcePath is { } path ? Path.GetDirectoryName(path) : Session?.Root);
        SearchScopeKind kind = findKind == SearchScopeKind.Module && module is null ? SearchScopeKind.Project : findKind;
        return new SearchScope(kind, module, directory, findRecursive, findNamed ?? OpenFilesScope, findMask);
    }

    /// <summary>Find in Files (or, with <paramref name="replace"/>, Replace in Files), opened on what
    /// <see cref="FindStart"/> says, in the scope given (from the Project tool window), else the one chosen last.</summary>
    public FindInFilesPopup? ShowFindInFiles(bool replace, SearchScope? on = null)
    {
        if (Session is not { Root: { } root })
        {
            return null;
        }
        // Find turned to Replace, or back, goes on with what it was asked.
        SearchQuery? turned = SearchShown is FindInFilesPopup open ? open.Query : null;
        // The popup closed last stays, hidden, until the next is shown: let go now, it leaves what it was asked to this one.
        CloseSearch(focusEditor: false);
        searchLayer.Children.Clear();
        FindChoices choices = new(on ?? KeptScope(), Modules(), findDirectories, [RecentlyViewedScope, OpenFilesScope, CurrentFileScope], findMasks, root);
        FindInFilesPopup popup = new((query, scope, came, cancel) => SearchFilesAsync(query, scope, cancel, FileSearch.MostMatches, came),
            TextOf, replace, turned ?? FindStart(root), choices, SettingsKept.Value.Ligatures);
        FollowPaneSettings(popup.Preview, static (pane, settings) => pane.SetGuides(settings.IndentGuides, -1));
        popup.ScopeChanged += (_, scope) => KeepFindScope(scope, closing: false);
        // However it closes: a match chosen, Escape, a click outside. A search for nothing leaves the last one.
        popup.DetachedFromVisualTree += (_, _) =>
        {
            KeepFindScope(popup.Scope, closing: true);
            if (popup.Query is { Text.Length: > 0 } query)
            {
                findLast[root] = query;
            }
        };
        popup.ReplaceRequested += (_, asked) => IdeErrors.Observe(ReplaceAllAsync(popup, asked));
        ShowSearch(popup, popup, match =>
        {
            KeepFindScope(popup.Scope, closing: true);
            if (SettingsKept.Value.FindResultsIn() == Shell.FindResults.FindWindow && popup.Found.Matches.Count > 0)
            {
                FindTool.Show(popup.Query.Text, popup.Found, Session?.Root);
                ToolDock.ShowBehind(ToolWindowIds.Find);
            }
            if (match is null)
            {
                return;
            }
            OpenSearchMatch(match);
        });
        return popup;
    }

    /// <summary>What Find in Files opens on: what a search in the text shown starts from (<see cref="Shell.Editors.FindBar.Seeding"/>),
    /// looked for as it is written, else what was looked for last in the folder, with the choices it was looked for with.</summary>
    private SearchQuery FindStart(string root) =>
        Editor.IsVisible && SourcePath is not null && Shell.Editors.FindBar.Seeding(Editor) is { } at ? new SearchQuery(Editor.Document.Snapshot.GetText(at))
            : findLast.TryGetValue(root, out SearchQuery last) ? last : new SearchQuery(string.Empty);

    private void OpenSearchMatch(SearchMatch match)
    {
        NavigateTo(match.Path, new TextPosition(match.Line, match.Column));
        if (SourcePath is { } shown && PathNames.Same(shown, match.Path) && match.Line < Editor.Document.Snapshot.LineCount)
        {
            int at = Editor.Document.Snapshot.GetOffset(new TextPosition(match.Line, match.Column));
            Editor.Select(new TextRange(at, Math.Min(match.Length, Editor.Document.Snapshot.Length - at)));
        }
    }

    /// <summary>A file's text as the editor has it, else as the disk does; null for one that cannot be read as text.</summary>
    private TextSnapshot? TextOf(string path)
    {
        if (FindOpenDocument(path) is { } open)
        {
            return open.Snapshot;
        }
        try
        {
            using Stream stream = FileText.OpenRead(path);
            long length = stream.CanSeek ? stream.Length : -1;
            if (length is < 0 or > FileSearch.LargestFile)
            {
                return null;
            }
            byte[] bytes = new byte[length];
            stream.ReadExactly(bytes);
            return FileText.FromBytes(bytes, null, () => EditorConfig.For(path).Charset) is { } file ? TextSnapshot.From(file.Text) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The open files' texts as they stand now, taken on the window's thread for a search off it.</summary>
    private Func<string, TextSnapshot?> OpenTexts()
    {
        Dictionary<string, TextSnapshot> open = documents.ToDictionary(d => d.Key, d => d.Value.Document.Snapshot, PathNames.Comparer);
        return path => open.GetValueOrDefault(path);
    }

    /// <summary>Snapshot the open files on the UI thread, then resolve the scope and walk on a worker.</summary>
    internal Task<FilesFound> SearchFilesAsync(SearchQuery query, SearchScope scope, CancellationToken cancel, int most,
        Action<IReadOnlyList<SearchMatch>>? came = null) =>
        SearchScopeAsync(scope, cancel, FilesFound.None, (files, open, summed, within) =>
            FileSearch.FindAsync(files, query, open, cancel, most, came, summed: summed, within: within));

    internal Task<MatchCounts> CountMatchesAsync(SearchQuery query, SearchScope scope, CancellationToken cancel) =>
        SearchScopeAsync(scope, cancel, MatchCounts.None, (files, open, summed, within) =>
            FileSearch.CountAsync(files, query, open, cancel, summed, within));

    private Task<T> SearchScopeAsync<T>(SearchScope scope, CancellationToken cancel, T empty,
        Func<IEnumerable<string>, Func<string, TextSnapshot?>, bool, string?, Task<T>> search)
    {
        if (Session is not { } session)
        {
            return Task.FromResult(empty);
        }
        string root = session.Root;
        FileMask? mask = FileMask.Parse(scope.Mask);
        Func<string, TextSnapshot?> open = OpenTexts();
        bool Passes(string path) => mask?.Matches(Path.GetFileName(path)) ?? true;
        if (scope.Kind == SearchScopeKind.Scope)
        {
            IReadOnlyList<string> named = scope.Named switch
            {
                RecentlyViewedScope => [.. recentFiles],
                OpenFilesScope => [.. documents.Where(d => HasTab(d.Value)).Select(d => d.Key)],
                CurrentFileScope => SourcePath is { } shown ? [shown] : [],
                _ => [],
            };
            return search(named.Where(Passes), open, false, null);
        }
        string? selected = scope.Kind switch
        {
            SearchScopeKind.Project => root,
            SearchScopeKind.Module => scope.Module,
            SearchScopeKind.Directory => scope.Directory,
            _ => null,
        };
        return BackgroundWork.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(selected) || !Directory.Exists(selected))
            {
                return Task.FromResult(empty);
            }
            string top = PathNames.Canonical(root);
            string folder = PathNames.Canonical(selected);
            // An explicitly chosen external directory is allowed. A link inside the project cannot grant that scope.
            if (PathNames.Within(Path.GetFullPath(selected), root) && !PathNames.Within(folder, top))
            {
                return Task.FromResult(empty);
            }
            (bool everything, bool source) = FileIndex.Scope(top, folder);
            bool recursive = scope.Kind != SearchScopeKind.Directory || scope.Recursive;
            IEnumerable<string> files = FileIndex.Walk(folder, cancel, recursive, everything, source)
                .Where(Passes).Select(relative => Path.Combine(folder, relative));
            return search(files, open, !everything, folder);
        }, cancel);
    }

    /// <summary>Keeps what the popup shows; as it closes, its directory and mask go to the top of those used lately.</summary>
    private void KeepFindScope(SearchScope scope, bool closing)
    {
        string? directory = string.IsNullOrWhiteSpace(scope.Directory) ? null : scope.Directory.Trim();
        findKind = scope.Kind;
        findModule = scope.Module ?? findModule;
        findDirectory = directory ?? findDirectory;
        findNamed = scope.Named ?? findNamed;
        findRecursive = scope.Recursive;
        findMask = string.IsNullOrWhiteSpace(scope.Mask) ? null : scope.Mask.Trim();
        if (!closing)
        {
            return;
        }
        if (scope.Kind == SearchScopeKind.Directory && directory is not null)
        {
            Keep(findDirectories, directory, FindKept);
        }
        if (findMask is { } mask)
        {
            Keep(findMasks, mask, FindKept);
        }
    }

    /// <summary>The popup's Replace All, once confirmed: every match in its scope replaced (those past the list's limit
    /// found first), an open file's as one edit of its own that Undo takes back, a closed file's written in its own
    /// encoding; files refused are named in the status line, and the popup searches again over what is left.</summary>
    private async Task ReplaceAllAsync(FindInFilesPopup popup, (SearchQuery Query, string Replacement, FilesFound Found) asked)
    {
        int generation = workspaceRequest;
        SearchScope scope = popup.Scope;
        bool Current() => generation == workspaceRequest && ReferenceEquals(SearchShown, popup)
            && popup.Query == asked.Query && scope == popup.Scope && !closing;
        MatchCounts counted;
        if (!asked.Found.CutShort && asked.Found.Matches.Count < FileSearch.MostMatches)
        {
            counted = MatchCounts.From(asked.Found);
        }
        else
        {
            using CancellationTokenSource scan = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
            void Stop(object? sender, EventArgs args) => scan.Cancel();
            popup.DetachedFromVisualTree += Stop;
            try
            {
                counted = await CountMatchesAsync(asked.Query, scope, scan.Token);
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested)
            {
                return;
            }
            finally
            {
                popup.DetachedFromVisualTree -= Stop;
            }
            if (!Current()) return;
        }
        IReadOnlyList<FileMatches> replaceable = counted.Replaceable;
        if (replaceable.Count == 0)
        {
            StatusText = counted.StoppedIn(Path.GetFileName) is { } stopped ? $"Nothing replaced: {stopped}" : "Nothing to replace";
            return;
        }
        string what = MatchCounts.Said(replaceable);
        bool yes = await ConfirmAsync("Replace in Files", $"Replace {what} with '{asked.Replacement}'? A closed file is written; an open file's change can be undone in it.", "Replace All");
        if (yes && Current())
        {
            string status;
            try
            {
                status = await ReplaceInFilesAsync(asked.Query, asked.Replacement, replaceable, semanticLifetime.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException && (generation != workspaceRequest || closing))
            {
                return;
            }
            if (!Current()) return;
            StatusText = status;
            await popup.SearchAsync();
        }
        if (ReferenceEquals(SearchShown, popup))
        {
            popup.QueryBox.Focus();
        }
    }

    /// <summary>Whether a closed file is a link, or lies in the folder but is reached through a link that leads out of it:
    /// Replace All writes neither, so no search can write a file the folder only points to.</summary>
    private static bool LeadsOut(string path, string? root, out long length)
    {
        try
        {
            FileInfo info = new(path);
            length = info.Exists ? info.Length : 0;
            return info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || root is not null && PathNames.IsUnder(path, root) && !PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            length = 0;
            return true;
        }
    }

    /// <summary>Replaces a query's matches in the files they were found in: what the status line says of it.</summary>
    public Task<string> ReplaceInFilesAsync(SearchQuery query, string replacement, IReadOnlyList<SearchMatch> matches) =>
        ReplaceInFilesAsync(query, replacement, MatchCounts.From(new FilesFound(matches, [])).Files);

    internal async Task<string> ReplaceInFilesAsync(SearchQuery query, string replacement, IReadOnlyList<FileMatches> files,
        CancellationToken cancel = default)
    {
        (long replacedMatches, IReadOnlyList<string> changedFiles, IReadOnlyList<string> converted, IReadOnlyList<(string Path, string Why)> refused) =
            await ReplaceInFilesCountsAsync(query, replacement, files, cancel);
        string? left = refused.Count == 0 ? null : "not replaced: " + string.Join(", ", refused.Select(r => $"{Path.GetFileName(r.Path)} ({r.Why})"));
        return string.Join("; ", [changedFiles.Count > 0 ? $"Replaced {MatchCounts.Said(replacedMatches, changedFiles.Count)}" : "Nothing replaced", .. converted, .. left is null ? [] : new[] { left }]);
    }

    /// <summary>Replaces a query's matches in the files they were found in: open files as one undo step (preserving the
    /// active tab and caret), closed files written on disk in their own encoding.</summary>
    internal async Task<(IReadOnlyList<SearchMatch> Replaced, IReadOnlyList<string> ChangedFiles, IReadOnlyList<string> Converted, IReadOnlyList<(string Path, string Why)> Refused)>
        ReplaceInFilesDetailedAsync(SearchQuery query, string replacement, IReadOnlyList<SearchMatch> matches,
            CancellationToken cancel = default, bool openClosedForAgent = false)
    {
        IReadOnlyList<FileMatches> files = MatchCounts.From(new FilesFound(matches, [])).Files;
        (_, IReadOnlyList<string> changedFiles, IReadOnlyList<string> converted, IReadOnlyList<(string Path, string Why)> refused) =
            await ReplaceInFilesCountsAsync(query, replacement, files, cancel, openClosedForAgent);
        HashSet<string> changed = new(changedFiles, PathNames.Comparer);
        IReadOnlyList<SearchMatch> replaced = [.. matches.Where(m => changed.Contains(m.Path))];
        return (replaced, changedFiles, converted, refused);
    }

    /// <summary>Replaces a query's matches in bounded batches of files, recorded as one cross-file Undo command.</summary>
    internal async Task<(long ReplacedMatches, IReadOnlyList<string> ChangedFiles, IReadOnlyList<string> Converted, IReadOnlyList<(string Path, string Why)> Refused)>
        ReplaceInFilesCountsAsync(SearchQuery query, string replacement, IReadOnlyList<FileMatches> targetFiles,
            CancellationToken cancel = default, bool openClosedForAgent = false)
    {
        ProjectSession? startedSession = Session;
        long startedGeneration = WorkspaceGeneration;
        string? startedFolder = Folder;
        SearchPattern pattern = SearchPattern.For(query, TextSearch.Apart);
        Dictionary<string, int> confirmed = targetFiles.ToDictionary(f => f.Path, f => f.Matches, PathNames.Comparer);
        List<string> uniquePaths = [.. confirmed.Keys];
        int maxFiles = Math.Max(1, ReplaceBatchLimit);
        int next = 0;
        long replacedMatches = 0;
        List<string> changedOrder = [];
        HashSet<string> changed = new(PathNames.Comparer);
        List<(string Path, string Why)> refused = [];
        List<string> converted = [];
        // The whole replace is one command Undo in any editor reaches, asked: its open files' steps stay their own
        // where they are newer than it, a closed file's write is put back whole.
        using Shell.Editors.CommandHistory.Recording recording = Commands.Record("Replace in Files");
        try
        {
            while (next < uniquePaths.Count)
            {
                cancel.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Session, startedSession) || WorkspaceGeneration != startedGeneration)
                {
                    recording.Abort();
                    throw new InvalidOperationException(Mcp.AgentConnection.FolderChanged(startedFolder));
                }
                List<(string Path, TextSnapshot? Open, bool NeedEdits)> batch = [];
                long batchBytes = 0;
                string? root = Session?.Root;
                while (next < uniquePaths.Count && batch.Count < maxFiles)
                {
                    string path = uniquePaths[next];
                    TextDocument? open = FindOpenDocument(path);
                    if (open is { IsReadOnly: true })
                    {
                        refused.Add((path, FileSearch.ReadOnlyWhy));
                        next++;
                        continue;
                    }
                    long fileBytes;
                    if (open is null)
                    {
                        if (LeadsOut(path, root, out fileBytes))
                        {
                            refused.Add((path, FileSearch.OutsideWhy));
                            next++;
                            continue;
                        }
                    }
                    else
                    {
                        fileBytes = (long)open.Snapshot.Length * sizeof(char);
                    }
                    if (batch.Count > 0 && batchBytes + fileBytes > FileSearch.ReplaceBatchBytes)
                    {
                        break;
                    }
                    batch.Add((path, open?.Snapshot, open is not null || openClosedForAgent));
                    batchBytes += fileBytes;
                    next++;
                }
                if (batch.Count == 0)
                {
                    continue;
                }
                List<FileSearch.Replacing> planned = await BackgroundWork.Run(
                    () => batch.Select(f => FileSearch.Plan(f.Path, f.Open, pattern, replacement, f.NeedEdits, cancel)).ToList(), cancel);
                if (AgentReplacementPrepared is { } prepared)
                {
                    await prepared();
                }
                cancel.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Session, startedSession) || WorkspaceGeneration != startedGeneration)
                {
                    recording.Abort();
                    throw new InvalidOperationException(Mcp.AgentConnection.FolderChanged(startedFolder));
                }
                List<FileSearch.Replacing> closed = [];
                foreach (FileSearch.Replacing plan in planned)
                {
                    if (plan.Why is { } why)
                    {
                        refused.Add((plan.Path, why));
                    }
                    else if (plan.MatchCount != confirmed[plan.Path])
                    {
                        refused.Add((plan.Path, FileSearch.ChangedWhy));
                    }
                    else if (plan.Searched is { } searched)
                    {
                        if (!documents.TryGetValue(plan.Path, out OpenDocument? open) || !ReferenceEquals(open.Text.Snapshot, searched))
                        {
                            refused.Add((plan.Path, FileSearch.ChangedWhy));
                        }
                        else if (plan.Edits.Count > 0)
                        {
                            recording.Watch(open);
                            ApplyEditsAsOneUndo(open, plan.Edits);
                            // Taken now, not at disposal: closed writes await below, and typing here meanwhile is not the replace's.
                            recording.AfterApplying(open);
                            if (changed.Add(plan.Path))
                            {
                                changedOrder.Add(plan.Path);
                            }
                            replacedMatches += plan.MatchCount;
                        }
                    }
                    else if (plan is { Closed: not null, After: not null, MatchCount: > 0 })
                    {
                        if (!openClosedForAgent)
                        {
                            closed.Add(plan);
                            continue;
                        }
                        if (plan.Edits.Count == 0)
                        {
                            continue;
                        }
                        if (FileStamp.Of(plan.Path) != plan.Read)
                        {
                            refused.Add((plan.Path, FileSearch.ChangedWhy));
                            continue;
                        }
                        OpenDocument open = OpenDocumentBehind(plan.Path);
                        if (open.Text.IsReadOnly)
                        {
                            refused.Add((plan.Path, FileSearch.ReadOnlyWhy));
                            continue;
                        }
                        if (open.Text.Snapshot.ToString() != plan.Closed.Text)
                        {
                            refused.Add((plan.Path, FileSearch.ChangedWhy));
                            continue;
                        }
                        recording.Watch(open);
                        ApplyEditsAsOneUndo(open, plan.Edits);
                        recording.AfterApplying(open);
                        if (changed.Add(plan.Path))
                        {
                            changedOrder.Add(plan.Path);
                        }
                        replacedMatches += plan.MatchCount;
                    }
                }
                if (closed.Count > 0)
                {
                    List<(FileSearch.Replacing Plan, (string? Refused, string? Converted)? Written)> writes =
                        await BackgroundWork.Run(() =>
                        {
                            List<(FileSearch.Replacing, (string? Refused, string? Converted)?)> results = new(closed.Count);
                            foreach (FileSearch.Replacing plan in closed)
                            {
                                // Return completed writes so Undo can still record them on cancellation.
                                if (cancel.IsCancellationRequested)
                                {
                                    break;
                                }
                                results.Add((plan, FileSearch.Write(plan)));
                            }
                            return results;
                        }, cancel);
                    if (!ReferenceEquals(Session, startedSession) || WorkspaceGeneration != startedGeneration)
                    {
                        recording.Abort();
                        throw new InvalidOperationException(Mcp.AgentConnection.FolderChanged(startedFolder));
                    }
                    foreach ((FileSearch.Replacing plan, (string? Refused, string? Converted)? written) in writes)
                    {
                        if (written is { Refused: { } why })
                        {
                            refused.Add((plan.Path, why));
                        }
                        else if (written is { } done)
                        {
                            recording.WroteClosed(plan.Path, plan.Closed!, plan.After!);
                            if (changed.Add(plan.Path))
                            {
                                changedOrder.Add(plan.Path);
                            }
                            replacedMatches += plan.MatchCount;
                            if (done.Converted is { } note)
                            {
                                converted.Add(note);
                            }
                        }
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
        }
        catch when (AnswersForWorktree && StillInFolder(startedSession, startedGeneration))
        {
            // Its caller saves what was changed only once all was, and nobody sees what stays unsaved here.
            recording.Abort();
            foreach (string path in changedOrder)
            {
                if (documents.TryGetValue(path, out OpenDocument? open) && open.IsModified)
                {
                    TakeBackForAgent(open);
                }
            }
            throw;
        }
        finally
        {
            // A workspace switch can cancel an await before the next generation check.
            // Disposing the recording must never publish old edits into the new history.
            if (!StillInFolder(startedSession, startedGeneration))
            {
                recording.Abort();
            }
            else if (changedOrder.Count > 0)
            {
                CameOrWent(changedOrder);
            }
        }
        return (replacedMatches, changedOrder, converted, refused);
    }
}
