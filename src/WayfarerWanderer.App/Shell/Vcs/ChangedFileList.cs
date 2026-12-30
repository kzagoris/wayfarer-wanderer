// From Passenger 8a1df7e4 src/Passenger.App/Vcs/ChangedFileList.cs, MIT (notices/Passenger/LICENSE).
// Taken from Passenger 914d39e52 src/Passenger.App/Vcs/ChangedFileList.cs: the files under their folders while Group by
// Directory is on (the folder's one setting, the Commit window's too), chosen from its Group By button; its folder row
// drawn here, as Wayfarer has no FolderLine.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell.ToolWindows;
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>A list of the files a revision changed as the Git window shows one (a commit's, a branch's or a stash's beside
/// the working tree): a <see cref="ChangedFileRow"/> each, its folder from the repository's top, or under its folders while
/// Group by Directory is on (chosen from <see cref="GroupBy"/>, which its owner puts in the bar over the list); Enter, a
/// double click or Show Diff's keys ask for the chosen file's diff, F4 for the file as it is now (none for a file
/// deleted), and its menu offers those, what its owner adds after Show Diff, and Copy Path.</summary>
public sealed class ChangedFileList
{
    private readonly Func<VcsController> vcs;
    private readonly TreeRows<ITreeRow> rows = [];

    /// <summary>The folders the person closed, by their paths, kept closed as the list is filled again.</summary>
    private readonly HashSet<string> closed = new(StringComparer.Ordinal);
    private IReadOnlyList<FileChange> files = [];

    /// <summary>Every folder as last filled, those under a closed one too.</summary>
    private List<FolderRow> folders = [];

    /// <summary>Whether the list was last filled grouped by directory.</summary>
    private bool grouped;

    /// <summary>The two versions of each file its lines are counted between.</summary>
    private Func<FileChange, FileVersions?> versions = _ => null;

    /// <summary>The folder's Git whose Group by Directory the list follows while shown.</summary>
    private VcsController? following;

    /// <param name="vcs">The folder's Git, as it stands when the list is filled.</param>
    /// <param name="beside">What the menu offers after Show Diff for the chosen file, its owner's own.</param>
    public ChangedFileList(Func<VcsController> vcs, Func<FileChange, IEnumerable<Control>>? beside = null)
    {
        this.vcs = vcs;
        List = new TreeList { Classes = { StyleClasses.Tree }, ItemsSource = rows };
        ReusedRows.Use(List, Row);
        TreeKeys.Attach<ITreeRow>(List, Toggle, row =>
        {
            if (row is FileRow file)
            {
                DiffRequested?.Invoke(this, file.Change);
            }
            return row is FileRow;
        }, new ListActs
        {
            Source = () =>
            {
                if (Chosen is { Kind: not ChangeKind.Deleted } shown)
                {
                    OpenRequested?.Invoke(this, shown.Path);
                }
            },
            Keys = e =>
            {
                bool diff = AppActions.Presses(AppActions.ShowDiff, e) && Chosen is not null;
                if (diff)
                {
                    DiffRequested?.Invoke(this, Chosen!);
                }
                return diff;
            },
        });
        ListMenus.Attach(List, () => Chosen is not { } change ? [] :
        [
            ListMenus.Open("Show Diff", () => DiffRequested?.Invoke(this, change)),
            .. beside?.Invoke(change) ?? [],
            ListMenus.Source(() => OpenRequested?.Invoke(this, change.Path), change.Kind is ChangeKind.Deleted ? Refusals.FileDeleted : null),
            new Separator(),
            ListMenus.Item("Copy Path", () => IdeErrors.Observe(ListMenus.CopyAsync(List, change.Path))),
        ]);
        GroupBy = new GroupByButton(() => vcs().GroupsByDirectory, action => ActionRequested?.Invoke(this, action));
        List.AttachedToVisualTree += (_, _) => Follow();
        List.DetachedFromVisualTree += (_, _) => Unfollow();
        LinesText.Follow(List, WantLines);
    }

    /// <summary>Has the lines of every file listed counted, the names standing without them until they are.</summary>
    private void WantLines()
    {
        if (LinesText.AreShown(List))
        {
            vcs().Lines.Want(this, [.. files.Select(versions).OfType<FileVersions>()], ShowLines);
        }
        ShowLines();
    }

    private void ShowLines()
    {
        foreach (FolderRow folder in folders)
        {
            folder.Total(LinesText.AreShown(List) ? LinesOf : _ => (false, null));
        }
        ReusedRows.ShowAgain(List);
    }

    /// <summary>A file's lines, and whether they are known: counted, or none to count.</summary>
    private (bool Known, LinesChanged? Lines) LinesOf(FileChange change) =>
        versions(change) is not { } of ? (true, null) : vcs().Lines.Of(of) is { } counted ? (true, counted.Lines) : (false, null);

    /// <summary>The list, its rows the folders and files shown, for its owner to lay out.</summary>
    public TreeList List { get; }

    /// <summary>Group By, whose button its owner puts in the bar over the list.</summary>
    public GroupByButton GroupBy { get; }

    /// <summary>The files listed, in the order the owner gave them.</summary>
    public IReadOnlyList<FileChange> Files => files;

    /// <summary>The rows shown, folders and files, top to bottom.</summary>
    public IReadOnlyList<ITreeRow> Rows => rows;

    /// <summary>The file chosen, if any.</summary>
    public FileChange? Chosen => (List.SelectedItem as FileRow)?.Change;

    /// <summary>The chosen file's diff asked for.</summary>
    public event EventHandler<FileChange>? DiffRequested;

    /// <summary>A file asked for as it is now, by its path.</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>An IDE action asked for by its id (Group by Directory).</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Lists these files, the file chosen before kept chosen where it is among them, each file's lines counted
    /// between its two <paramref name="versions"/>, as its diff shows them.</summary>
    public void Show(IReadOnlyList<FileChange> changes, Func<FileChange, FileVersions?> versions)
    {
        files = changes;
        this.versions = versions;
        Follow();
        Fill();
        WantLines();
    }

    /// <summary>Has the lines of the files listed counted again, the same files' contents having changed.</summary>
    public void CountAgain() => WantLines();

    /// <summary>Chooses a file's row, or none.</summary>
    public void Choose(FileChange? change) =>
        List.SelectedItem = change is null ? null : rows.OfType<FileRow>().FirstOrDefault(r => r.Change == change || PathNames.Same(r.Change.Path, change.Path));

    /// <summary>The first file as the list shows them, under its folders where they are; null where it shows none.</summary>
    public FileChange? First => rows.OfType<FileRow>().FirstOrDefault()?.Change;

    /// <summary>Show Diff's keys while the list has the keys and a file is chosen, ahead of what they run elsewhere
    /// (<see cref="AppActions.KeysIn"/>).</summary>
    public bool TakesKey(KeyEventArgs e) => List.IsKeyboardFocusWithin && Chosen is not null && AppActions.Presses(AppActions.ShowDiff, e);

    /// <summary>The folder name of a folder row shown, or null for a file's.</summary>
    public static string? FolderOf(ITreeRow row) => (row as FolderRow)?.Name;

    /// <summary>The file of a file row shown, or null for a folder's.</summary>
    public static FileChange? FileOf(ITreeRow row) => (row as FileRow)?.Change;

    /// <summary>Follows the folder's Group by Directory while shown, listing the files again as it turns.</summary>
    private void Follow()
    {
        if (TopLevel.GetTopLevel(List) is null || following == vcs())
        {
            return;
        }
        Unfollow();
        following = vcs();
        following.KeptChanged += OnKept;
        if (grouped != following.GroupsByDirectory)
        {
            Fill();
        }
    }

    private void Unfollow()
    {
        if (following is not null)
        {
            following.KeptChanged -= OnKept;
            following = null;
        }
    }

    private void OnKept(object? sender, EventArgs e)
    {
        if (grouped != vcs().GroupsByDirectory)
        {
            Fill();
        }
    }

    /// <summary>Lists the files: flat in the owner's order, or under their folders, folders before files, each by name.</summary>
    private void Fill()
    {
        FileChange? chosen = Chosen;
        grouped = vcs().GroupsByDirectory;
        folders = [];
        Git? repository = vcs().Repository;
        IReadOnlyList<ITreeRow> top = grouped
            ? Folders(string.Empty, Tree.Of(files.OrderBy(f => f.Path, StringComparer.Ordinal), f => ChangedFileRow.Folder(repository?.Relative(f.Path) ?? f.Path)), 0)
            : [.. files.Select(f => new FileRow(f, 0))];
        rows.Show([.. TreeRows<ITreeRow>.Shown(top, ChildrenOf)]);
        Choose(chosen);

        IReadOnlyList<ITreeRow> Folders(string key, Tree tree, int depth)
        {
            List<ITreeRow> children = [];
            foreach ((string name, Tree folder) in tree.Folders)
            {
                // A folder holding one folder and no file is one row with it ("src/App").
                string shown = name;
                Tree inner = folder;
                while (inner.Files.Count == 0 && inner.Folders.Count == 1)
                {
                    (string only, inner) = inner.Folders.First();
                    shown += "/" + only;
                }
                string path = key + "/" + shown;
                FolderRow made = new(path, shown, depth, [.. inner.All()], Folders(path, inner, depth + 1)) { IsExpanded = !closed.Contains(path) };
                made.Total(LinesOf);
                folders.Add(made);
                children.Add(made);
            }
            children.AddRange(tree.Files.Select(f => new FileRow(f, depth)));
            return children;
        }
    }

    private static IEnumerable<ITreeRow>? ChildrenOf(ITreeRow row) => row is FolderRow { IsExpanded: true } folder ? folder.Children : null;

    /// <summary>Opens or closes a folder, kept so as the list is filled again.</summary>
    private void Toggle(ITreeRow row)
    {
        if (row is not FolderRow folder)
        {
            return;
        }
        folder.IsExpanded = !folder.IsExpanded;
        if (folder.IsExpanded)
        {
            closed.Remove(folder.Key);
            rows.Open(folder, [.. TreeRows<ITreeRow>.Shown(folder.Children, ChildrenOf)]);
        }
        else
        {
            closed.Add(folder.Key);
            rows.Close(folder);
        }
        List.SelectedItem = folder;
    }

    /// <summary>A row for whichever folder or file the list hands its container: a folder's chevron, icon, name and count,
    /// or a file's line; set in by its depth, and with no chevron's column while the files are listed flat.</summary>
    private Control Row()
    {
        RowExpander toggle = RowExpander.Of<ITreeRow>(Toggle);
        RowIcon folderIcon = new() { Margin = new Thickness(0, 0, Gaps.Small, 0) };
        TextBlock folderName = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock count = MutedText.Caption(string.Empty);
        count.Margin = new Thickness(Gaps.Normal, 0, 0, 0);
        LinesText lines = new();
        ShrinkingRow folderLine = new() { Height = ListRow.Height, Children = { folderIcon, folderName, count, lines } };
        ShrinkingRow.SetKeepsWidth(count, true);
        ChangedFileRow shown = new();
        Thickness inset = shown.Line.Margin;
        DockPanel.SetDock(toggle, Dock.Left);
        DockPanel row = new() { Height = ListRow.Height, Children = { toggle, new Panel { Children = { folderLine, shown.Line } } } };
        return row.Showing<ITreeRow>(item =>
        {
            toggle.IsVisible = grouped;
            row.Margin = grouped ? new Thickness(Gaps.Tight + (item.Depth * Gaps.Indent), 0, 0, 0) : default;
            shown.Line.Margin = grouped ? default : inset;
            toggle.Expands = item.Expands;
            toggle.IsOpen = item.IsExpanded;
            folderLine.IsVisible = item is FolderRow;
            shown.Line.IsVisible = item is FileRow;
            if (item is FolderRow folder)
            {
                string last = folder.Name[(folder.Name.LastIndexOf('/') + 1)..];
                folderIcon.Data = Explorer.FileIcons.ForFolder(last, folder.IsExpanded);
                folderIcon.ForegroundKey = Explorer.FileIcons.TintForFolder(last);
                folderName.Text = folder.Name;
                count.Text = Plural.Of(folder.Files.Count, "file");
                lines.Lines = folder.Lines;
            }
            else if (item is FileRow file)
            {
                // Under its folders a file's folder goes unsaid.
                shown.Show(file.Change, vcs().Repository, grouped ? string.Empty : null, LinesOf(file.Change).Lines);
            }
        });
    }

    /// <summary>A folder of the files, by its path from the repository's top.</summary>
    private sealed class FolderRow(string key, string name, int depth, IReadOnlyList<FileChange> files, IReadOnlyList<ITreeRow> children) : Observable, ITreeRow
    {
        private bool isExpanded = true;

        public string Key { get; } = key;

        public string Name { get; } = name;

        public int Depth { get; } = depth;

        /// <summary>The files under it, however deep.</summary>
        public IReadOnlyList<FileChange> Files { get; } = files;

        /// <summary>The lines they add and remove together; null until each one's are known.</summary>
        public LinesChanged? Lines { get; private set; }

        public void Total(Func<FileChange, (bool Known, LinesChanged? Lines)> of)
        {
            LinesChanged total = default;
            foreach (FileChange file in Files)
            {
                (bool known, LinesChanged? its) = of(file);
                if (!known)
                {
                    Lines = null;
                    return;
                }
                total += its ?? default;
            }
            Lines = total;
        }

        /// <summary>The folders and files right under it, folders first.</summary>
        public IReadOnlyList<ITreeRow> Children { get; } = children;

        public bool Expands => true;

        public bool IsExpanded
        {
            get => isExpanded;
            set => Set(ref isExpanded, value);
        }
    }

    /// <summary>A file's row, at its depth under its folders (none, listed flat).</summary>
    private sealed class FileRow(FileChange change, int depth) : ITreeRow
    {
        public FileChange Change { get; } = change;

        public int Depth { get; } = depth;

        public bool Expands => false;

        public bool IsExpanded { get; set; }
    }

    /// <summary>Files by their folders, each folder's names in ordinal order.</summary>
    private sealed class Tree
    {
        public SortedDictionary<string, Tree> Folders { get; } = new(StringComparer.Ordinal);

        public List<FileChange> Files { get; } = [];

        public IEnumerable<FileChange> All() => Folders.Values.SelectMany(f => f.All()).Concat(Files);

        public static Tree Of(IEnumerable<FileChange> files, Func<FileChange, string> folderOf)
        {
            Tree top = new();
            foreach (FileChange file in files)
            {
                Tree at = top;
                foreach (string name in folderOf(file).Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    at = at.Folders.TryGetValue(name, out Tree? next) ? next : at.Folders[name] = new Tree();
                }
                at.Files.Add(file);
            }
            return top;
        }
    }
}
