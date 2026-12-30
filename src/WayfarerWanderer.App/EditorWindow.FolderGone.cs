// From Passenger 0f3ff4f05 src/Passenger.App/MainWindow.FolderGone.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; Wayfarer opens folders alone, so what was opened in the folder is the folder; a watch of the folder that
// holds it tells of its going, where upstream's folder watcher does; every file with changes is kept, where upstream first
// saves those that lie elsewhere, as Wayfarer asks before it saves on leaving.
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Welcome;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>The open folder gone from disk (a worktree removed by a coding agent's clean-up, a folder deleted or moved, a
/// drive unplugged): looked at twice, a moment apart, as a checkout or a rename may bring it back, then left as Close Project
/// leaves one, the Welcome screen saying which went. A file with unsaved changes, or whose last save went with the folder,
/// stays open under a banner that saves it elsewhere, and the terminals stay, as what removed the folder may run in one.
/// For a worktree the Welcome screen offers the repository's others, the main one first.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long the folder found gone has to come back before it is taken for removed: a checkout or a script puts
    /// one in its place within it. A test's own.</summary>
    internal static TimeSpan FolderComesBack { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The same where the folder it was in is gone too, as with a drive unplugged or a share not reached for a
    /// moment.</summary>
    private static readonly TimeSpan DriveComesBack = TimeSpan.FromSeconds(10);

    /// <summary>What the window had open in a folder now gone: the folder, and the working tree it was in, or none.</summary>
    private sealed record GoneFolder(string Folder, Git? Tree)
    {
        /// <summary>What went, and how it is said: the linked worktree it was in, where that has no .git any more, else the
        /// folder. Off the window's thread.</summary>
        public (string Path, string Said) Read() => Tree is { } tree && IsLinked(tree) && WentWhole(tree)
            ? (tree.Root, $"The worktree {Path.GetFileName(tree.Root)} is gone: {RecentRow.Home(tree.Root)} no longer exists")
            : (Folder, $"{RecentRow.Home(Folder)} no longer exists: it was moved or deleted, or its drive is not connected");

        /// <summary>Whether the folder was removed: it is not there, or it was in a worktree Git let go of, and no file at its
        /// top is. Off the window's thread.</summary>
        public bool IsRemoved
        {
            get
            {
                try
                {
                    return !Directory.Exists(Folder)
                        || Tree is { } tree && IsLinked(tree) && WentWhole(tree) && !Directory.Exists(tree.GitDir)
                            && !Directory.EnumerateFiles(Folder).Any();
                }
                catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
                {
                    // It went as its files were listed, or they can't be: whether it is there says which.
                    return !Directory.Exists(Folder);
                }
            }
        }

        /// <summary>Whether a linked worktree has no .git any more, which goes as Git begins to remove it.</summary>
        public static bool WentWhole(Git worktree) => !File.Exists(Path.Combine(worktree.Root, ".git"));
    }

    /// <summary>The folder the window left as it was gone; null once another opens.</summary>
    private GoneFolder? goneFolder;

    /// <summary>The look at the folder under way, given up as the window takes another session or closes.</summary>
    private CancellationTokenSource? goneLook;

    /// <summary>Whether a look was asked for while one was under way, which may have read the folder before it went.</summary>
    private bool lookAgain;

    /// <summary>Whether the look found the folder gone, so what is heard of it is passed over until the next says whether it
    /// is back.</summary>
    private bool folderGoes;

    /// <summary>The session the person stayed on, its folder gone, as they were asked about its database's changes: not asked
    /// again until the folder is back.</summary>
    private ProjectSession? stayedOn;

    /// <summary>The working tree the folder was last in: kept once it is gone, though the folder lie in another's.</summary>
    private Git? lastTree;

    /// <summary>Hears the folder itself deleted or renamed, which a watch of what it holds is told nothing of.</summary>
    private FileSystemWatcher? folderWatch;

    /// <summary>The files whose last save went into a worktree Git was removing.</summary>
    private readonly HashSet<OpenDocument> savedAsItWent = [];

    /// <summary>The files left open with their changes as their folder went, each with that folder. Something of it may be
    /// left on disk, as Windows leaves what a program holds: such a file is written there only by its own Save.</summary>
    private readonly Dictionary<OpenDocument, string> keptBehind = [];

    /// <summary>The banner's Open Worktree…, there while the window has no folder open and what went was in a repository.</summary>
    private Avalonia.Controls.Button? keptWorktrees;

    /// <summary>The banner over files left open as their folder went, with Save Elsewhere….</summary>
    public Banner GoneBanner { get; } = Banner.Wrapping();

    /// <summary>What the banner of the files kept says, null while it says nothing.</summary>
    public string? KeptUnsavedSaid => GoneBanner.Said;

    /// <summary>Whether the folder was found gone and is to be looked at again, for a test that brings it back meanwhile.</summary>
    internal bool AwaitsFolder => folderGoes;

    /// <summary>Asks where to save a file kept, in the system's panel; a test's own in its place.</summary>
    internal Func<OpenDocument, Task<string?>>? PickSaveElsewhere { get; set; }

    /// <summary>Answers Close Without Saving's question in the person's place, for a test.</summary>
    internal Func<Task<bool>>? CloseKeptAnswer { get; set; }

    /// <summary>The working tree a folder now gone was in, while the window has no other folder open: its repository is what
    /// the window opens a worktree of.</summary>
    private Git? LeftTree => Session is null ? goneFolder?.Tree : null;

    private void AddFolderGone()
    {
        GoneBanner.Name = nameof(GoneBanner);
        // Each link goes before those made earlier.
        keptWorktrees = GoneBanner.Link("Open Worktree…", () => IdeErrors.Observe(ShowWorktreesAsync()));
        GoneBanner.Link("Close Without Saving", () => IdeErrors.Observe(CloseKeptAsync()));
        GoneBanner.Link("Save Elsewhere…", () => IdeErrors.Observe(SaveElsewhereAsync()));
        Welcome.WorktreeChosen += (_, row) => OpenWorktree(row.Worktree.Folder, newWindow: false);
        Activated += (_, _) => LookAtFolder();
        Closing += (_, _) => LetGoOfFolderWatch();
        Closed += (_, _) =>
        {
            goneLook?.Cancel();
            LetGoOfFolderWatch();
        };
    }

    /// <summary>A session the window takes, or none: nothing of the last one's folder is looked at any more, and with one the
    /// last gone is forgotten, its worktrees offered no more.</summary>
    private void BindFolderGone(ProjectSession? next)
    {
        goneLook?.Cancel();
        goneLook = null;
        folderGoes = false;
        (stayedOn, lastTree) = (null, null);
        savedAsItWent.Clear();
        LetGoOfFolderWatch();
        if (next is null)
        {
            return;
        }
        goneFolder = null;
        Welcome.Offer(null, null, []);
        WatchFolderItself(next);
        ShowKeptUnsaved();
    }

    /// <summary>Watches the folder that holds the one open for it alone. Where the system will not, the window coming in front
    /// looks.</summary>
    private void WatchFolderItself(ProjectSession open)
    {
        string root = Path.TrimEndingDirectorySeparator(open.Root);
        if (Path.GetDirectoryName(root) is not { Length: > 0 } holder)
        {
            return;
        }
        FileSystemWatcher? watch = null;
        try
        {
            watch = new FileSystemWatcher(holder, Path.GetFileName(root)) { NotifyFilter = NotifyFilters.DirectoryName };
            watch.Deleted += (_, _) => Look();
            watch.Renamed += (_, _) => Look();
            // More happened at once than the system keeps: the folder's going may be in what was lost.
            watch.Error += (_, _) => Look();
            watch.EnableRaisingEvents = true;
            folderWatch = watch;
        }
        catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            watch?.Dispose();
        }

        void Look() => UiThread.Post(() =>
        {
            if (Session == open)
            {
                LookAtFolder();
            }
        });
    }

    private void LetGoOfFolderWatch()
    {
        folderWatch?.Dispose();
        folderWatch = null;
    }

    /// <summary>The folder changed and its changes paused: <paramref name="read"/> run in the window for them, but where the
    /// folder is gone, whose going they are. Called off the window's thread, where the folder is looked for.</summary>
    private void AfterFolderLook(Action read)
    {
        bool gone = Session is { } open && !Directory.Exists(open.Root);
        UiThread.Post(() =>
        {
            if (gone)
            {
                LookAtFolder();
            }
            if (!gone && !folderGoes)
            {
                read();
            }
        });
    }

    /// <summary>Git was read: a linked worktree it found no more, the folder in none or in another's now, may have been removed
    /// with something of its folder left, as Windows leaves what a program holds, so the folder is looked at.</summary>
    private void FollowTree()
    {
        if (Session is null)
        {
            return;
        }
        if (lastTree is { } was && IsLinked(was) && !(Vcs.Repository is { } now && PathNames.Same(now.Root, was.Root)))
        {
            LookAtFolder();
        }
        else
        {
            lastTree = Vcs.Repository ?? lastTree;
        }
    }

    /// <summary>Whether a working tree is one linked to its repository's main one, which may be removed with its folder.</summary>
    private static bool IsLinked(Git tree) => !PathNames.Same(tree.GitDir, tree.CommonDir);

    /// <summary>Looks whether the open folder is still there, one look at a time: asked for during one, it is done after it.</summary>
    private void LookAtFolder()
    {
        if (goneLook is not null)
        {
            lookAgain = true;
            return;
        }
        if (Session is { } open && !closing && !closed)
        {
            IdeErrors.Observe(LookTwiceAsync(open));
        }
    }

    private async Task LookTwiceAsync(ProjectSession open)
    {
        using CancellationTokenSource look = goneLook = new();
        lookAgain = false;
        GoneFolder folder = new(open.Root, lastTree ?? Vcs.Repository);
        (string Path, string Said)? read;
        bool went = false;
        try
        {
            read = await BackgroundWork.Run(Look);
            if (read is not null && !look.IsCancellationRequested)
            {
                went = folderGoes = true;
                read = await BackgroundWork.Run(async () =>
                {
                    await Task.Delay(Directory.Exists(Path.GetDirectoryName(folder.Folder)) ? FolderComesBack : DriveComesBack, look.Token);
                    return Look();
                });
            }
        }
        catch (OperationCanceledException) when (look.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (goneLook == look)
            {
                goneLook = null;
                folderGoes = false;
            }
        }
        if (look.IsCancellationRequested || Session != open || closing || closed)
        {
            return;
        }
        if (read is { } gone)
        {
            await LeaveGoneAsync(open, folder, gone);
        }
        else
        {
            if (went || stayedOn == open)
            {
                FolderBack(open);
            }
            if (lookAgain)
            {
                LookAtFolder();
            }
        }

        (string Path, string Said)? Look() => folder.IsRemoved ? folder.Read() : null;
    }

    /// <summary>The folder found gone is there again: read again whole, its watches made anew.</summary>
    private void FolderBack(ProjectSession open)
    {
        stayedOn = null;
        lastTree = Vcs.Repository ?? lastTree;
        LetGoOfFolderWatch();
        WatchFolderItself(open);
        Unwatch();
        Watch(open.Root);
        Explorer.Returned();
        Vcs.ReloadOpenFiles();
        IdeErrors.Observe(Vcs.FolderChangedAsync(gitMoved: true, lost: true));
    }

    /// <summary>Leaves the folder gone: its project ends as Close Project ends one, but the files with changes stay open. While
    /// another question stands (unsaved files, a folder opening) nothing is done: the window coming in front as it closes
    /// looks again. Changes in the folder's database are asked about, as they can be written still.</summary>
    private async Task LeaveGoneAsync(ProjectSession open, GoneFolder folder, (string Path, string Said) gone)
    {
        if (leaveAsked || closingProject || interactiveOpenRunning || stayedOn == open)
        {
            return;
        }
        if (AsksOfDatabase)
        {
            StatusText = gone.Said;
            closingProject = true;
            bool may;
            try
            {
                may = await DatabaseAskedAsync($"with {Path.GetFileName(gone.Path)}, which no longer exists");
            }
            finally
            {
                closingProject = false;
            }
            if (Session != open || closing || closed)
            {
                return;
            }
            if (!may)
            {
                stayedOn = open;
                return;
            }
        }
        IdeLog.Write(IdeLog.Ide, $"{folder.Folder} is gone: the window leaves it");
        TakeTyped();
        List<OpenDocument> kept = [];
        foreach (OpenDocument document in documents.Values.Where(d => d.HoldsText))
        {
            bool within = PathNames.Within(document.Path, gone.Path) || PathNames.Within(document.Path, folder.Folder);
            // Its last save went as the folder did, or is still on its way there.
            if (within && !document.IsModified && (savedAsItWent.Contains(document) || !document.Landing.IsCompleted))
            {
                document.Text.MarkUnsaved();
            }
            if (!document.IsModified)
            {
                continue;
            }
            kept.Add(document);
            if (within)
            {
                keptBehind[document] = gone.Path;
            }
        }
        await EndProjectAsync(open, kept);
        if (Session is not null || closing || closed)
        {
            return;
        }
        goneFolder = folder;
        StatusText = gone.Said;
        Welcome.Offer(gone.Said, null, []);
        ShowKeptUnsaved();
        if (folder.Tree is { } tree)
        {
            await OfferWorktreesAsync(folder, tree, gone.Said);
        }
    }

    /// <summary>The repository's worktrees that are there, offered on the Welcome screen, the main one first; nothing where
    /// there is none but the folder's own.</summary>
    private async Task OfferWorktreesAsync(GoneFolder left, Git tree, string said)
    {
        IReadOnlyList<WorktreeInfo> read = await Git.WorktreesAsync(tree.CommonDir);
        if (goneFolder != left || Session is not null || closing || closed)
        {
            return;
        }
        IReadOnlyList<WorktreeRow> rows = WorktreeRows(read);
        if (rows.All(row => PathNames.Same(PathNames.Canonical(row.Worktree.Folder), tree.Root)))
        {
            return;
        }
        string main = PathNames.Same(Path.GetFileName(tree.CommonDir), ".git") ? Path.GetDirectoryName(tree.CommonDir)! : tree.CommonDir;
        Welcome.Offer(said, $"Other worktrees of {Path.GetFileName(main)}", WorktreeRow.Ordered(rows));
    }

    /// <summary>A file was saved: into a worktree Git is removing, the save may go with it.</summary>
    private void FollowSaved(OpenDocument document)
    {
        if (Session is not null && lastTree is { } tree && IsLinked(tree) && PathNames.Within(document.Path, tree.Root) && GoneFolder.WentWhole(tree))
        {
            savedAsItWent.Add(document);
        }
        else
        {
            savedAsItWent.Remove(document);
        }
        if (keptBehind.Remove(document))
        {
            ShowKeptUnsaved();
        }
    }

    /// <summary>Why a file is not saved where it was unless its own Save asks it: its folder is gone. Null for any other.</summary>
    private string? WhyNotSavedThere(OpenDocument document) =>
        keptBehind.TryGetValue(document, out string? gone) ? $"{RecentRow.Home(gone)} no longer exists" : null;

    /// <summary>A file closed is kept no more.</summary>
    private void ForgetLeftBehind(OpenDocument document)
    {
        savedAsItWent.Remove(document);
        if (keptBehind.Remove(document))
        {
            ShowKeptUnsaved();
        }
    }

    /// <summary>The files kept with their changes, still open and still unsaved.</summary>
    private IReadOnlyList<OpenDocument> KeptUnsaved() => keptBehind.Count == 0 ? [] : [.. documents.Values.Where(d => d.IsModified && keptBehind.ContainsKey(d))];

    /// <summary>The one of them the banner's links act on: the file in front, else the first.</summary>
    private OpenDocument? KeptShown() => KeptUnsaved() is { Count: > 0 } kept ? kept.FirstOrDefault(d => d == ShownFile) ?? kept[0] : null;

    /// <summary>The banner names the folder the file its links act on was in, and how many of that folder's are kept.</summary>
    private void ShowKeptUnsaved()
    {
        string? gone = KeptShown() is { } shown ? keptBehind[shown] : null;
        int count = gone is null ? 0 : KeptUnsaved().Count(d => PathNames.Same(keptBehind[d], gone));
        GoneBanner.Say(gone is null ? null : count == 1
            ? $"{RecentRow.Home(gone)} no longer exists. A file still open here has changes that were not saved: save it elsewhere to keep them."
            : $"{RecentRow.Home(gone)} no longer exists. {count} files still open here have changes that were not saved: save them elsewhere to keep them.");
        if (keptWorktrees is { } link)
        {
            link.IsVisible = LeftTree is not null;
        }
    }

    /// <summary>Save Elsewhere…: the file written where the person says, stored as it was, and open there in place of the one
    /// kept.</summary>
    internal async Task SaveElsewhereAsync()
    {
        if (KeptShown() is not { } document || await (PickSaveElsewhere ?? PickSaveElsewhereAsync)(document) is not { } picked
            || closing || closed || !documents.ContainsValue(document))
        {
            return;
        }
        string path = Path.GetFullPath(picked);
        try
        {
            if (PathNames.Same(path, document.Path))
            {
                // The panel asked before it named a file that is there.
                SaveDocument(document, document.LookAtDisk());
                return;
            }
            if (documents.TryGetValue(path, out OpenDocument? there) && there.IsModified)
            {
                StatusText = $"{document.Name} could not be saved: {there.Name} is open there with changes of its own";
                return;
            }
            TakeTyped();
            FileText.SaveOver(path, document.File, document.Text.Snapshot.ToString());
            there?.Reload();
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            StatusText = $"{document.Name} could not be saved: {refused.Message}";
            return;
        }
        CloseKept(document);
        OpenSource(path);
    }

    /// <summary>The system's panel, on the same folder of the repository's main worktree where the file was in a worktree
    /// that has one.</summary>
    private async Task<string?> PickSaveElsewhereAsync(OpenDocument document)
    {
        string folder = Path.GetDirectoryName(document.Path)!;
        string? beside = goneFolder?.Tree is { } tree && Path.GetDirectoryName(tree.CommonDir) is { } main
            ? await BackgroundWork.Run(() => SameInWorktree(folder, tree.Root, main))
            : Session?.Root;
        string extension = Path.GetExtension(document.Path);
        return await Pickers.SaveAsync(this, "Save Elsewhere", document.Name, extension.TrimStart('.'), Pickers.Type($"*{extension}", [$"*{extension}"]), beside);
    }

    /// <summary>Close Without Saving: the file in front closed with its changes, once the person agrees.</summary>
    internal async Task CloseKeptAsync()
    {
        if (KeptShown() is not { } document)
        {
            return;
        }
        bool agreed = CloseKeptAnswer is { } answer ? await answer()
            : await new ConfirmDialog("Unsaved Changes", $"The changes in {document.Name} are not saved.", "Close Without Saving").ShowDialog<bool>(this);
        if (agreed && !closing && !closed && documents.ContainsValue(document))
        {
            CloseKept(document);
        }
    }

    /// <summary>A file kept closed in every split, its changes let go of.</summary>
    private void CloseKept(OpenDocument document)
    {
        document.Text.MarkSaved();
        foreach (EditorGroup group in splits.Groups.Where(g => g.Tabs.Has(document)).ToList())
        {
            CloseTab(group, document, remembered: false);
        }
    }
}
