// From Passenger 72f86ac4 src/Passenger.App/ToolWindows/BranchesPanel.cs, MIT (notices/Passenger/LICENSE).
// Taken from v0.5.1: Checkout and Merge into Current asked of the window, which asks about changes in their way; the
// filter's keys and words typed on the rows (ListFilter). Left at
// the stamp: tags, remotes and push (Phase 3), and the move to Words; its New Branch fix is for a window-wide action
// Wayfarer has not. Taken from 914d39e52: the Worktrees group, its menu (Open, Open in New Window, Remove Worktree…), a
// branch's New Worktree from…, and the worktree a branch is checked out in, said beside it and refused its Delete.
// Taken from c5af3f4e4 (0.5.11): a rebase and Remove Worktree wait for the trust of the folder.
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>What a row of the branches panel is: HEAD (Current Branch), a top group (Local, Remote, Tags, Worktrees), a
/// remote, a folder of branches named alike ("feature/" of "feature/login"), a branch or tag, or a working tree.</summary>
public enum BranchNodeKind
{
    Head,
    Group,
    Remote,
    Folder,
    Ref,
    Worktree,
}

/// <summary>A row of the branches panel: what it is, its name, how deep it sits, and the branch, tag or working tree it is.</summary>
public sealed class BranchNode(BranchNodeKind kind, string title, string key, int depth, BranchInfo? branch = null, WorktreeInfo? worktree = null) : Observable, ITreeRow
{
    private bool isExpanded;
    private WorktreeRemoval? removal;

    public BranchNodeKind Kind { get; } = kind;

    public string Title { get; } = title;

    /// <summary>What it is known by from one reading to the next, so it stays open or closed and chosen.</summary>
    public string Key { get; } = key;

    public int Depth { get; } = depth;

    public BranchInfo? Branch { get; } = branch;

    /// <summary>The working tree it is, for a row of the Worktrees group.</summary>
    public WorktreeInfo? Worktree { get; } = worktree;

    /// <summary>The working tree's removal, under way or why the last left it there.</summary>
    public WorktreeRemoval? Removal
    {
        get => removal;
        set => Set(ref removal, value);
    }

    public List<BranchNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => isExpanded;
        set => Set(ref isExpanded, value);
    }

    public bool IsFavorite { get; set; }

    public bool HasFavorites => Children.Any(c => c.IsFavorite || c.HasFavorites);

    public bool IsGroup => Kind is BranchNodeKind.Group or BranchNodeKind.Remote or BranchNodeKind.Folder;

    bool ITreeRow.Expands => IsGroup;

    public override string ToString() => Title;
}

/// <summary>The branches marked as favourites in a folder: those marked, and the predefined ones (main and master, and
/// origin's) unmarked. Full ref names.</summary>
public sealed record GitBranchesState : IStateDocument<GitBranchesState>
{
    /// <summary>The predefined favourites.</summary>
    public static readonly IReadOnlyList<string> Predefined = ["refs/heads/master", "refs/heads/main", "refs/remotes/origin/master", "refs/remotes/origin/main"];

    public List<string> Favorites { get; init; } = [];

    public List<string> NotFavorites { get; init; } = [];

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    public GitBranchesState Clamped() => this with
    {
        Favorites = [.. (Favorites ?? []).Where(f => f is not null).Distinct()],
        NotFavorites = [.. (NotFavorites ?? []).Where(f => f is not null).Distinct()],
    };

    /// <summary>Whether a branch is a favourite here: marked, or predefined and not unmarked; a tag never is.</summary>
    public bool Holds(BranchInfo branch) => branch.Kind != RefKind.Tag && (Favorites.Contains(branch.Ref.FullName)
        || (Predefined.Contains(branch.Ref.FullName) && !NotFavorites.Contains(branch.Ref.FullName)));
}

/// <summary>The branches panel at the Git log's left: HEAD (Current Branch), then Local, Remote by remote and Tags, each
/// grouped by directory, the current branch first, then favourites (main and master starred to begin with), then
/// folders, then the rest by name; a search narrows them. A double-click or Enter on one filters the log to it (Update
/// Branch Filter in Log); its menu checks out, branches, compares, rebases, merges, updates, pushes, renames and
/// deletes.</summary>
public sealed class BranchesPanel : DockPanel
{
    private VcsController vcs;
    private readonly TreeList list;
    private readonly TextBox search;
    private readonly Dictionary<string, bool> expanded = [];
    private readonly Button newBranch;
    private readonly Button update;
    private readonly Button delete;
    private readonly Button favorite;
    private readonly Button navigate;
    private List<BranchNode> roots = [];
    private readonly TreeRows<BranchNode> rows = [];
    private int loads;

    /// <summary>Whether the rows are being listed again, the choice let go and taken again in the same moment.</summary>
    private bool listing;

    public BranchesPanel(VcsController git)
    {
        vcs = git;
        list = new TreeList
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = rows,
        };
        ReusedRows.Use(list, Row);
        TreeKeys.Attach<BranchNode>(list, Toggle, node =>
        {
            if (node.IsGroup)
            {
                return false;
            }
            Activate(node);
            return true;
        }, new ListActs { Keys = Take, Remove = () => Request(DeleteRequested, WhyNotDelete) });
        // A listing again passes through no choice, which would grey every button for that moment and let go of one pressed.
        list.SelectionChanged += (_, _) =>
        {
            if (!listing)
            {
                UpdateTools();
            }
        };
        ListMenus.Attach(list, () => Selected switch
        {
            { Branch: { } branch } => Menu(branch),
            { Worktree: { } worktree } => WorktreeMenu(worktree),
            { Kind: BranchNodeKind.Group, Key: "local" } => [ListMenus.Item("Delete Local Branches Gone from Remote…", () => DeleteGoneRequested?.Invoke(this, EventArgs.Empty))],
            { Kind: BranchNodeKind.Remote } or { Kind: BranchNodeKind.Group, Key: "remote" } => [ListMenus.Item("Manage Remotes…", () => RemotesRequested?.Invoke(this, EventArgs.Empty))],
            _ => [],
        });
        search = SearchBox.Finding("Filter branches and tags");
        search.Margin = new Thickness(Gaps.Small, 0, Gaps.Tight, 0);
        search.TextChanged += (_, _) => Show();
        // Down or Enter takes the rows' keys (Enter what a row's does), Escape empties it, and words typed on the rows go on in it.
        // Filtered, the keys go to the first branch or tag found, never HEAD, which every filter keeps.
        ListFilter.Over(search, list, () => SearchText.Trim().Length > 0 ? rows.FirstOrDefault(r => r.Branch is not null) : rows.FirstOrDefault(r => !r.IsGroup), () =>
        {
            if (Selected is { IsGroup: false } node)
            {
                Activate(node);
            }
        });
        newBranch = ToolButtons.Of(IconKeys.Add, "New Branch…", () => Request(NewBranchRequested, WhyNotFrom));
        update = ToolButtons.Of(IconKeys.Update, "Update Selected", () =>
        {
            if (Selected?.Branch is { } branch && WhyNotUpdate(branch) is null)
            {
                IdeErrors.Observe(vcs.UpdateBranchAsync(branch));
            }
        });
        delete = ToolButtons.Of(IconKeys.Clear, "Delete", () => Request(DeleteRequested, WhyNotDelete));
        favorite = ToolButtons.Of(IconKeys.Star, "Mark/Unmark As Favorite", () =>
        {
            if (Selected?.Branch is { } branch && WhyNotFavorite(branch) is null)
            {
                ToggleFavorite(branch);
            }
        });
        navigate = ToolButtons.Of(IconKeys.Locate, "Navigate Log to Selected Branch Head", () => Request(NavigateRequested, WhyNotFrom));
        Border strip = ToolBars.Side(newBranch, update, delete, favorite, navigate);
        Border top = ToolBars.Top(search);
        Children.Add(strip);
        Children.Add(top);
        Children.Add(list);
        UpdateTools();
    }

    /// <summary>The rows shown, top to bottom, as the groups open and the search leaves them.</summary>
    public IReadOnlyList<BranchNode> Rows => rows;

    /// <summary>Every branch and tag, as last read.</summary>
    public IReadOnlyList<BranchInfo> Branches { get; private set; } = [];

    /// <summary>The remotes, which a remote branch's name begins with.</summary>
    public IReadOnlyList<string> Remotes { get; private set; } = [];

    /// <summary>The repository's working trees, the main one first, as last read.</summary>
    public IReadOnlyList<WorktreeInfo> Worktrees { get; private set; } = [];

    /// <summary>Why a working tree cannot be removed beyond what the panel knows (a window of this Wayfarer shows it); the
    /// window's.</summary>
    public Func<WorktreeInfo, string?>? WhyNotRemoveWorktree { get; set; }

    public BranchNode? Selected => list.SelectedItem as BranchNode;

    public string SearchText
    {
        get => search.Text ?? string.Empty;
        set => search.Text = value;
    }

    /// <summary>The favourites marked and unmarked, the folder's.</summary>
    public GitBranchesState Favorites { get; set; } = new();

    /// <summary>A branch to filter the log to; null for HEAD (Current Branch).</summary>
    public event EventHandler<BranchInfo?>? FilterRequested;

    public event EventHandler<BranchInfo>? NavigateRequested;

    public event EventHandler<BranchInfo>? NewBranchRequested;

    /// <summary>A branch's or tag's Checkout, with every branch read, for the window, which asks about changes in its way.</summary>
    public event EventHandler<(BranchInfo Branch, IReadOnlyList<BranchInfo> All)>? CheckoutRequested;

    /// <summary>Merge into Current of a branch, for the window, which asks about changes in its way.</summary>
    public event EventHandler<BranchInfo>? MergeRequested;

    /// <summary>A local branch's Push…, for the window's Push dialog.</summary>
    public event EventHandler<BranchInfo>? PushRequested;

    /// <summary>A tag to make where a branch is, asked for in the New Tag dialog.</summary>
    public event EventHandler<BranchInfo>? NewTagRequested;

    /// <summary>A tag to move to another commit, asked for in the New Tag dialog.</summary>
    public event EventHandler<BranchInfo>? MoveTagRequested;

    /// <summary>A tag's Push…, to a remote the window asks for where there are several.</summary>
    public event EventHandler<BranchInfo>? PushTagRequested;

    /// <summary>A tag's Delete on Remote…, which the window asks about first.</summary>
    public event EventHandler<BranchInfo>? DeleteRemoteTagRequested;

    /// <summary>Manage Remotes… from the Remote group's or a remote's menu.</summary>
    public event EventHandler? RemotesRequested;

    /// <summary>New Worktree from… a branch or tag, asked for in the New Worktree dialog.</summary>
    public event EventHandler<BranchInfo>? NewWorktreeRequested;

    /// <summary>A working tree's Open (in this window) or Open in New Window.</summary>
    public event EventHandler<(WorktreeInfo Worktree, bool NewWindow)>? OpenWorktreeRequested;

    /// <summary>A working tree's Remove Worktree…, which the window asks about first.</summary>
    public event EventHandler<WorktreeInfo>? RemoveWorktreeRequested;

    public event EventHandler<BranchInfo>? RenameRequested;

    public event EventHandler<BranchInfo>? DeleteRequested;

    /// <summary>The local branches whose upstream is gone from its remote, to list and delete.</summary>
    public event EventHandler? DeleteGoneRequested;

    public event EventHandler<BranchInfo>? CompareRequested;

    public event EventHandler<BranchInfo>? WorkingTreeDiffRequested;

    /// <summary>A branch was marked or unmarked as a favourite, for the folder to keep.</summary>
    public event EventHandler<GitBranchesState>? FavoritesChanged;

    /// <summary>The menu of a branch or tag here, among <paramref name="read"/> (the branches a branch menu read; the
    /// panel's where none is given): the items that cannot run on it are left out.</summary>
    public IReadOnlyList<Control> Menu(BranchInfo branch, IReadOnlyList<BranchInfo>? read = null)
    {
        IReadOnlyList<BranchInfo> all = read ?? Branches;
        string? current = vcs.Branch;
        string here = current is null ? "Current" : Quoted(current);
        string it = Quoted(branch.Name);
        bool isCurrent = branch.IsCurrent;
        List<Control> items = [];
        void Add(string header, Action run, string? whyNot = null) => items.Add(ListMenus.Item(header, run, whyNot));
        string? detached = current is null ? Refusals.Detached : null;
        void Separate()
        {
            if (items.Count > 0 && items[^1] is not Separator)
            {
                items.Add(new Separator());
            }
        }
        if (!isCurrent)
        {
            Add("Checkout", () => CheckoutRequested?.Invoke(this, (branch, all)));
            IdeErrors.Observe(GreyWhenRefusedAsync((MenuItem)items[^1], vcs.WhyNotCheckoutRefAsync(branch, all)));
        }
        Add($"New Branch from {it}…", () => NewBranchRequested?.Invoke(this, branch));
        if (branch.Kind != RefKind.Tag)
        {
            Add($"New Tag at {it}…", () => NewTagRequested?.Invoke(this, branch));
        }
        Add($"New Worktree from {it}…", () => NewWorktreeRequested?.Invoke(this, branch), vcs.WhyNotNewWorktree);
        if (branch.Kind == RefKind.Local && !isCurrent)
        {
            Add(current is null ? "Checkout and Rebase onto Current" : $"Checkout and Rebase onto {here}", () => IdeErrors.Observe(vcs.CheckoutAndRebaseAsync(branch)), detached ?? vcs.WhyNotUntrusted);
        }
        Separate();
        if (!isCurrent)
        {
            Add(current is null ? "Compare with Current" : $"Compare with {here}", () => CompareRequested?.Invoke(this, branch));
        }
        Add("Show Diff with Working Tree", () => WorkingTreeDiffRequested?.Invoke(this, branch));
        Separate();
        if (!isCurrent && branch.Kind != RefKind.Tag)
        {
            Add(current is null ? "Rebase Current onto Selected" : $"Rebase {here} onto {it}", () => IdeErrors.Observe(vcs.RebaseOntoAsync(branch)), detached ?? vcs.WhyNotUntrusted);
        }
        if (!isCurrent)
        {
            Add(current is null ? "Merge into Current" : $"Merge {it} into {here}", () => MergeRequested?.Invoke(this, branch));
        }
        Separate();
        if (branch.Kind == RefKind.Local)
        {
            string? notUpdated = WhyNotUpdate(branch);
            Add("Update", () => IdeErrors.Observe(vcs.UpdateBranchAsync(branch)), notUpdated);
            Add("Push…", () => PushRequested?.Invoke(this, branch), vcs.WhyNotRemote);
            Separate();
            Add("Rename…", () => RenameRequested?.Invoke(this, branch));
        }
        if (branch.Kind == RefKind.Tag)
        {
            Add("Move Tag…", () => MoveTagRequested?.Invoke(this, branch));
            Add("Push…", () => PushTagRequested?.Invoke(this, branch), vcs.WhyNotRemote);
            Separate();
        }
        if (WhyNotDelete(branch) is null)
        {
            Add("Delete", () => DeleteRequested?.Invoke(this, branch));
        }
        if (branch.Kind == RefKind.Tag)
        {
            Add("Delete on Remote…", () => DeleteRemoteTagRequested?.Invoke(this, branch), vcs.WhyNotRemote);
        }
        if (items.Count > 0 && items[^1] is Separator)
        {
            items.RemoveAt(items.Count - 1);
        }
        return items;
    }

    /// <summary>The menu of a working tree here: open it in this window or a window of its own, or remove it, greyed saying
    /// why where it cannot be.</summary>
    public IReadOnlyList<Control> WorktreeMenu(WorktreeInfo worktree)
    {
        string? here = vcs.Shows(worktree) ? $"This window shows {worktree.Name}" : null;
        string? gone = worktree.Gone is { } why ? $"{worktree.Name}: {why.Shown}" : Going(worktree, vcs);
        return
        [
            ListMenus.Item("Open", () => OpenWorktreeRequested?.Invoke(this, (worktree, false)), here ?? gone),
            ListMenus.Item("Open in New Window", () => OpenWorktreeRequested?.Invoke(this, (worktree, true)), here ?? gone),
            new Separator(),
            ListMenus.Item("Remove Worktree…", () => RemoveWorktreeRequested?.Invoke(this, worktree), WhyNotRemove(worktree)),
        ];
    }

    /// <summary>Why a working tree cannot be removed: the main one holds the repository itself, git keeps a locked one, and
    /// one a window shows is closed there first.</summary>
    private string? WhyNotRemove(WorktreeInfo worktree) => WhyNotRemove(worktree, vcs, WhyNotRemoveWorktree);

    /// <summary>Why a working tree cannot be removed, as its row here and Open Worktree… refuse it: a repository's own
    /// reasons, that it is going already, then <paramref name="elsewhere"/>'s, another window showing it.</summary>
    public static string? WhyNotRemove(WorktreeInfo worktree, VcsController vcs, Func<WorktreeInfo, string?>? elsewhere) => worktree switch
    {
        _ when Going(worktree, vcs) is { } going => going,
        { IsMain: true } => $"{worktree.Name} is the repository's main worktree, which holds the repository itself",
        { Locked: { } reason } => reason.Length > 0 ? $"{worktree.Name} is locked: {reason}" : $"{worktree.Name} is locked",
        _ when vcs.WhyNotUntrusted is { } untrusted => untrusted,
        _ when vcs.Shows(worktree) => $"This window shows {worktree.Name}: open another to remove it",
        _ => elsewhere?.Invoke(worktree),
    };

    /// <summary>Why nothing more is done with a working tree being removed; null for any other.</summary>
    private static string? Going(WorktreeInfo worktree, VcsController vcs) =>
        vcs.RemovalOf(worktree) is { IsUnderWay: true } ? $"Removing the worktree {worktree.Name} is already under way" : null;

    /// <summary>A removal of a working tree began, ended or was given up: its row says so where it stands, and one gone leaves
    /// the list.</summary>
    public void FollowRemovals()
    {
        List<WorktreeInfo> gone = [];
        foreach (BranchNode node in roots.SelectMany(root => root.Children).Where(node => node.Worktree is not null))
        {
            WorktreeRemoval? now = vcs.RemovalOf(node.Worktree!);
            if (node.Removal is { IsUnderWay: true } && now is null)
            {
                gone.Add(node.Worktree!);
            }
            else
            {
                node.Removal = now;
            }
        }
        if (gone.Count > 0)
        {
            Worktrees = [.. Worktrees.Except(gone)];
            Show();
        }
    }

    /// <summary>A working tree's folder as its row here and Open Worktree… name it: its name, told apart from another of the
    /// repository's working trees of the same name by the folder that holds it, "shop (orders)".</summary>
    public static string Named(WorktreeInfo worktree, IEnumerable<WorktreeInfo> all) =>
        all.Count(w => w.Name == worktree.Name) > 1 && System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(worktree.Folder)) is { } holder
            ? $"{worktree.Name} ({System.IO.Path.GetFileName(holder)})"
            : worktree.Name;

    /// <summary>What a working tree has checked out, as its row here and Open Worktree… say it: its branch, else the commit
    /// it stands at, else that it has none yet.</summary>
    public static string CheckedOut(WorktreeInfo worktree) => worktree.BranchName is { } name ? name
        : worktree.Head is { } head ? $"detached at {GitHashes.Short(head) ?? head}" : "no commit yet";

    /// <summary>A menu's item greyed once what it does is found refused (a checkout writing out a file git cannot here), its
    /// tip saying why.</summary>
    private static async Task GreyWhenRefusedAsync(MenuItem item, Task<string?> refused)
    {
        if (await refused is { } why)
        {
            ListMenus.Grey(item, why);
        }
    }

    /// <summary>A name quoted for a menu, a long one cut short.</summary>
    private static string Quoted(string name) => $"'{Passenger.Core.TextCuts.To(name, 40)}'";

    /// <summary>Lists another folder's branches from now on, its session's working tree in place of the last's.</summary>
    public void Bind(VcsController next) => vcs = next;

    /// <summary>Reads the branches again and shows them, the choice and what is open kept.</summary>
    public async Task LoadAsync()
    {
        int load = ++loads;
        (IReadOnlyList<BranchInfo> Branches, IReadOnlyList<string> Remotes) read;
        try
        {
            read = await vcs.BranchTreeAsync();
        }
        catch (GitUnreadException unread)
        {
            // Those read before stay, and why they are not read again is said.
            vcs.Refuse(unread.Message);
            return;
        }
        (IReadOnlyList<BranchInfo> branches, IReadOnlyList<string> remotes) = read;
        IReadOnlyList<WorktreeInfo> worktrees = await vcs.WorktreesAsync();
        if (load != loads)
        {
            return;
        }
        Branches = branches;
        Remotes = remotes;
        // A bare repository has no files to open: its linked worktrees do.
        Worktrees = [.. worktrees.Where(w => !w.Bare)];
        Show();
    }

    /// <summary>Chooses the row of a branch or tag by its name as shown (main, origin/main, v1.0), opening what holds it.</summary>
    public bool Select(string name)
    {
        BranchNode? found = Find(roots, n => n.Branch?.Name == name || (n.Kind == BranchNodeKind.Head && name == "HEAD"));
        if (found is null)
        {
            return false;
        }
        foreach (BranchNode holder in Path(roots, found))
        {
            expanded[holder.Key] = true;
        }
        Show();
        list.SelectedItem = rows.FirstOrDefault(r => r.Key == found.Key);
        return true;
    }

    /// <summary>Gives the search box the keys once the panel is laid out (it may have just been shown), its words chosen,
    /// so what is typed narrows the branches afresh.</summary>
    public void FocusSearch() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        search.Focus();
        search.SelectAll();
    }, Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>Gives the chosen row the keys, as a click on it does.</summary>
    public void FocusRows() => ListKeys.Hold(list);

    /// <summary>Opens or closes a group, as a click on its arrow does.</summary>
    public void Toggle(BranchNode node)
    {
        if (!node.IsGroup)
        {
            return;
        }
        node.IsExpanded = !node.IsExpanded;
        expanded[node.Key] = node.IsExpanded;
        if (node.IsExpanded)
        {
            List<BranchNode> below = [];
            foreach (BranchNode child in node.Children)
            {
                Flatten(child, below, SearchText.Trim().Length > 0);
            }
            rows.Open(node, below);
        }
        else
        {
            rows.Close(node);
        }
        list.SelectedItem = node;
    }

    /// <summary>A double-click or Enter: a group opens or closes, a branch or HEAD filters the log to it.</summary>
    public void Activate(BranchNode node)
    {
        if (node.IsGroup)
        {
            Toggle(node);
        }
        else if (node.Kind == BranchNodeKind.Head)
        {
            FilterRequested?.Invoke(this, null);
        }
        else if (node.Branch is { } branch)
        {
            FilterRequested?.Invoke(this, branch);
        }
        else if (node.Worktree?.Branch is { } checkedOut && Branches.FirstOrDefault(b => b.Ref.FullName == checkedOut) is { } its)
        {
            FilterRequested?.Invoke(this, its);
        }
    }

    /// <summary>Mark/Unmark As Favorite.</summary>
    public void ToggleFavorite(BranchInfo branch)
    {
        string full = branch.Ref.FullName;
        bool predefined = GitBranchesState.Predefined.Contains(full);
        bool now = IsFavorite(branch);
        Favorites = predefined
            ? Favorites with { NotFavorites = now ? [.. Favorites.NotFavorites, full] : [.. Favorites.NotFavorites.Where(f => f != full)] }
            : Favorites with { Favorites = now ? [.. Favorites.Favorites.Where(f => f != full)] : [.. Favorites.Favorites, full] };
        FavoritesChanged?.Invoke(this, Favorites);
        string? chosen = Selected?.Key;
        Show();
        list.SelectedItem = rows.FirstOrDefault(r => r.Key == chosen);
    }

    public bool IsFavorite(BranchInfo branch) => Favorites.Holds(branch);

    /// <summary>Builds the tree from the branches read and lists the rows the groups and the search leave; a folder in no
    /// repository has no HEAD or groups to list.</summary>
    private void Show()
    {
        string? chosen = Selected?.Key;
        string text = SearchText.Trim();
        bool Keep(BranchInfo b) => text.Length == 0 || b.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (vcs.Repository is null)
        {
            roots = [];
            rows.Show([]);
            UpdateTools();
            return;
        }
        List<BranchNode> made = [new BranchNode(BranchNodeKind.Head, "HEAD (Current Branch)", "head", 0)];
        BranchNode local = Group(BranchNodeKind.Group, "Local", "local", 0, true);
        Fill(local, [.. Branches.Where(b => b.Kind == RefKind.Local && Keep(b)).Select(b => (b, b.Name))], 1);
        BranchNode remote = Group(BranchNodeKind.Group, "Remote", "remote", 0, true);
        List<BranchInfo> remoteBranches = [.. Branches.Where(b => b.Kind == RefKind.Remote && Keep(b))];
        foreach (IGrouping<string, BranchInfo> byRemote in remoteBranches.GroupBy(RemoteOf).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            BranchNode node = Group(BranchNodeKind.Remote, byRemote.Key, $"remote/{byRemote.Key}", 1, true);
            Fill(node, [.. byRemote.Select(b => (b, b.Name[(byRemote.Key.Length + 1)..]))], 2);
            remote.Children.Add(node);
        }
        Sort(remote.Children);
        BranchNode tags = Group(BranchNodeKind.Group, "Tags", "tags", 0, false);
        Fill(tags, [.. Branches.Where(b => b.Kind == RefKind.Tag && Keep(b)).Select(b => (b, b.Name))], 1);
        BranchNode worktrees = Group(BranchNodeKind.Group, "Worktrees", "worktrees", 0, Worktrees.Count > 1);
        worktrees.Children.AddRange(Worktrees
            .Where(w => text.Length == 0 || w.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || w.BranchName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)
            .Select(w => new BranchNode(BranchNodeKind.Worktree, Named(w, Worktrees), $"worktree/{w.Folder}", 1, worktree: w) { Removal = vcs.RemovalOf(w) }));
        foreach (BranchNode group in (BranchNode[])[local, remote, tags, worktrees])
        {
            if (group.Children.Count > 0 || (text.Length == 0 && (group == local || group == worktrees)))
            {
                made.Add(group);
            }
        }
        roots = made;
        List<BranchNode> shown = [];
        foreach (BranchNode root in roots)
        {
            Flatten(root, shown, text.Length > 0);
        }
        listing = true;
        try
        {
            rows.Show(shown);
            list.SelectedItem = rows.FirstOrDefault(r => r.Key == chosen);
        }
        finally
        {
            listing = false;
        }
        UpdateTools();
    }

    private BranchNode Group(BranchNodeKind kind, string title, string key, int depth, bool open)
    {
        BranchNode node = new(kind, title, key, depth) { IsExpanded = expanded.GetValueOrDefault(key, open) };
        return node;
    }

    /// <summary>A group's branches under it, those named alike in folders (Group by Directory).</summary>
    private void Fill(BranchNode group, IReadOnlyList<(BranchInfo Branch, string Path)> branches, int depth)
    {
        foreach (IGrouping<string, (BranchInfo Branch, string Path)> folder in branches.Where(b => b.Path.Contains('/')).GroupBy(b => b.Path[..b.Path.IndexOf('/')]))
        {
            BranchNode node = Group(BranchNodeKind.Folder, folder.Key, $"{group.Key}/{folder.Key}/", depth, true);
            Fill(node, [.. folder.Select(b => (b.Branch, b.Path[(folder.Key.Length + 1)..]))], depth + 1);
            group.Children.Add(node);
        }
        foreach ((BranchInfo branch, string path) in branches.Where(b => !b.Path.Contains('/')))
        {
            group.Children.Add(new BranchNode(BranchNodeKind.Ref, path, branch.Ref.FullName, depth, branch) { IsFavorite = IsFavorite(branch) });
        }
        Sort(group.Children);
    }

    /// <summary>The order: the current branch, favourites, folders holding favourites, other folders, then the rest, each
    /// by name.</summary>
    private static void Sort(List<BranchNode> nodes) =>
        nodes.Sort((a, b) => Weight(a) != Weight(b) ? Weight(a).CompareTo(Weight(b)) : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));

    private static int Weight(BranchNode node) => node switch
    {
        { Branch.IsCurrent: true } => 0,
        { Kind: BranchNodeKind.Ref, IsFavorite: true } => 1,
        { IsGroup: true, HasFavorites: true } => 2,
        { IsGroup: true } => 3,
        _ => 4,
    };

    private static void Flatten(BranchNode node, List<BranchNode> into, bool searching)
    {
        into.Add(node);
        if (node.IsGroup && (node.IsExpanded || searching))
        {
            foreach (BranchNode child in node.Children)
            {
                Flatten(child, into, searching);
            }
        }
    }

    private string RemoteOf(BranchInfo branch) =>
        Remotes.Where(r => branch.Name.StartsWith(r + "/", StringComparison.Ordinal)).MaxBy(r => r.Length)
        ?? branch.Name[..Math.Max(0, branch.Name.IndexOf('/', StringComparison.Ordinal))];

    private static BranchNode? Find(IEnumerable<BranchNode> nodes, Func<BranchNode, bool> match)
    {
        foreach (BranchNode node in nodes)
        {
            if (match(node))
            {
                return node;
            }
            if (Find(node.Children, match) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>The groups that hold a row, outermost first.</summary>
    private static IEnumerable<BranchNode> Path(IEnumerable<BranchNode> nodes, BranchNode target)
    {
        foreach (BranchNode node in nodes)
        {
            if (node == target)
            {
                return [];
            }
            if (Find(node.Children, n => n == target) is not null)
            {
                return [node, .. Path(node.Children, target)];
            }
        }
        return [];
    }

    /// <summary>Asks for what a button does to the chosen branch or tag, where <paramref name="whyNot"/> lets it.</summary>
    private void Request(EventHandler<BranchInfo>? requested, Func<BranchInfo?, string?> whyNot)
    {
        if (Selected?.Branch is { } branch && whyNot(branch) is null)
        {
            requested?.Invoke(this, branch);
        }
    }

    /// <summary>Each button greyed where the row chosen gives it nothing to act on, saying why; its menu and keys agree.</summary>
    private void UpdateTools()
    {
        BranchInfo? chosen = Selected?.Branch;
        ToolButtons.Grey(newBranch, WhyNotFrom(chosen));
        ToolButtons.Grey(update, WhyNotUpdate(chosen));
        ToolButtons.Grey(delete, WhyNotDelete(chosen));
        ToolButtons.Grey(favorite, WhyNotFavorite(chosen));
        ToolButtons.Grey(navigate, WhyNotFrom(chosen));
    }

    /// <summary>Why New Branch… and Navigate can't act: HEAD, a group or no row is chosen, which names no commit of its own.</summary>
    private static string? WhyNotFrom(BranchInfo? branch) => branch is null ? Refusals.NoRefChosen : null;

    /// <summary>Why Update Selected can't act: it brings a local branch up to the remote's branch it tracks, as
    /// <see cref="VcsController.UpdateBranchAsync"/> does, and nothing else, where a remote can be reached.</summary>
    private string? WhyNotUpdate(BranchInfo? branch) => branch switch
    {
        { Kind: RefKind.Local, Upstream: null } => Refusals.Untracked(branch.Name),
        { Kind: RefKind.Local, UpstreamGone: true, Upstream: { } gone } => Gone(gone),
        { Kind: RefKind.Local } => vcs.WhyNotRemote,
        { Kind: RefKind.Remote } => Refusals.FetchedNotUpdated(branch.Name),
        _ => Refusals.NoLocalBranchChosen,
    };

    /// <summary>What is said of a branch whose upstream the remote no longer has.</summary>
    private static string Gone(string upstream) => $"{upstream} is gone from the remote, as last fetched";

    /// <summary>Why Delete can't act: git deletes no branch while it is checked out, and a remote's only where the remote
    /// can be reached.</summary>
    private string? WhyNotDelete(BranchInfo? branch) => branch switch
    {
        null => Refusals.NoRefChosen,
        { IsCurrent: true } => Refusals.CheckedOut(branch.Name),
        { CheckedOutElsewhere: { } worktree } => $"{branch.Name} is checked out in the worktree {System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(worktree))}",
        { Kind: RefKind.Remote } => vcs.WhyNotRemote,
        _ => null,
    };

    /// <summary>Why Mark/Unmark As Favorite can't act: a tag is never a favourite (<see cref="GitBranchesState.Holds"/>).</summary>
    private static string? WhyNotFavorite(BranchInfo? branch) => branch is { Kind: not RefKind.Tag } ? null : Refusals.NoBranchChosen;

    /// <summary>Rider's keys here, beside the tree's (<see cref="TreeKeys"/>, whose Remove keys delete the branch chosen, as
    /// every list's do): F2 or Shift+F6 renames a local branch on the Mac (Rename's Ctrl+R, R elsewhere, which the window
    /// routes here), and Ctrl+Alt+N (Cmd+Alt+N) makes one from the chosen.</summary>
    private bool Take(KeyEventArgs e)
    {
        bool mac = OperatingSystem.IsMacOS();
        if (Selected is not { } node)
        {
            return false;
        }
        KeyModifiers command = Keystroke.Command;
        if (mac && node.Branch is { Kind: RefKind.Local } local && (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None || e.Key == Key.F6 && e.KeyModifiers == KeyModifiers.Shift))
        {
            RenameRequested?.Invoke(this, local);
        }
        else if (node.Branch is { } from && e.Key == Key.N && e.KeyModifiers == (command | KeyModifiers.Alt))
        {
            NewBranchRequested?.Invoke(this, from);
        }
        else
        {
            return false;
        }
        return true;
    }

    /// <summary>What a row says muted after its name: where a local branch pushes and the worktree that has it checked out;
    /// what a worktree has checked out and whether this window shows it, it is locked or its folder is gone.</summary>
    public string? Detail(BranchNode node)
    {
        if (node.Worktree is { } worktree)
        {
            return string.Join(", ", ((string?[])[CheckedOut(worktree), vcs.Shows(worktree) ? "this window" : null, worktree.Locked is not null ? "locked" : null,
                worktree.Gone is not null ? "folder gone" : null, WorktreesPopup.Removing(node.Removal)]).OfType<string>());
        }
        if (node.Branch is { Kind: RefKind.Local } branch)
        {
            string? elsewhere = branch.CheckedOutElsewhere is { } at
                ? $"in worktree {(Worktrees.FirstOrDefault(w => PathNames.Same(w.Folder, at)) is { } its ? Named(its, Worktrees) : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(at)))}"
                : null;
            string[] said = [.. ((string?[])[branch.Upstream, elsewhere]).OfType<string>()];
            return said.Length > 0 ? string.Join(", ", said) : null;
        }
        return null;
    }

    /// <summary>A row for whichever group, branch or tag the list hands its container: a group's chevron, a branch's or
    /// tag's mark (a favourite's star; the current branch's in the chosen mark's colour, which reads on every ground a row
    /// stands on, the chosen row's too), its name, where a local branch pushes, and a tag where that is gone.</summary>
    private Control Row()
    {
        RowExpander chevron = RowExpander.Of<BranchNode>(Toggle);
        RowIcon mark = new() { Margin = new Thickness(0, 0, Gaps.Small, 0) };
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
        // Where it pushes and pulls, muted after its name.
        TextBlock tracked = new() { Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Normal, 0, 0, 0) };
        tracked.Classes.Add(StyleClasses.Muted);
        // Before what it tracks, which gives way to it.
        Border gone = Tags.Of("gone", TokenKeys.Vcs_RefText, TokenKeys.Vcs_Ref);
        gone.Margin = new Thickness(Gaps.Normal, 0, 0, 0);
        ShrinkingRow.SetKeepsWidth(gone, true);
        ShrinkingRow row = new() { Height = ListRow.Height, Children = { chevron, mark, name, gone, tracked } };
        return row.Showing<BranchNode>(node =>
        {
            row.Margin = new Thickness(node.Depth * Gaps.Indent, 0, 0, 0);
            chevron.Expands = node.IsGroup;
            chevron.IsOpen = node.IsExpanded;
            mark.IsVisible = node.Kind is BranchNodeKind.Ref or BranchNodeKind.Head or BranchNodeKind.Worktree;
            mark.DataKey = node.Kind is BranchNodeKind.Worktree ? IconKeys.Explorer : node.Branch?.Kind == RefKind.Tag ? IconKeys.Label : node.IsFavorite ? IconKeys.StarFilled : IconKeys.Branch;
            mark.ForegroundKey = node.IsFavorite ? TokenKeys.Vcs_Favorite
                : node.Branch?.IsCurrent == true || node.Kind == BranchNodeKind.Head || node.Worktree is { } shown && vcs.Shows(shown) ? TokenKeys.ChosenMark : null;
            name.Text = node.Title;
            name.Classes.Set(StyleClasses.Strong, node.Kind is BranchNodeKind.Group);
            string? detail = Detail(node);
            tracked.IsVisible = detail is not null;
            tracked.Text = detail;
            gone.IsVisible = node.Branch?.UpstreamGone == true;
            ToolTip.SetTip(row, node.Branch is { UpstreamGone: true, Upstream: { } was } ? Gone(was) : node.Removal?.Stayed);
        });
    }
}
