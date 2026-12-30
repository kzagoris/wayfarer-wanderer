// From Passenger 72f86ac4 src/Passenger.App/MainWindow.axaml (GitBranchButton), MainWindow.GitStatus.cs and
// MainWindow.Vcs.cs (ShowBranchesAsync, Listed), MIT (notices/Passenger/LICENSE): the branch widget alone, without the
// sync and changed-files widgets beside it. Taken from 018932bc (MainWindow.Vcs.cs' BranchMenus): each remote's
// branches under Remote, a local branch saying what it tracks; left out, the menu's type-to-search (MenuSearch).
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Editor;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The status bar's Git branch: in a working tree, the branch checked out (Detached HEAD where none is), a click
/// opening the branch popup (<see cref="PopupAsync"/>): what is done next, then the local branches, each with its own menu.
/// Hidden outside a working tree.</summary>
public sealed class GitBranchWidget : Button
{
    private readonly TextBlock words = new() { Classes = { StyleClasses.Status }, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    public GitBranchWidget()
    {
        Classes.Add(StyleClasses.StatusItem);
        IsVisible = false;
        // As wide as its words, giving way to this least as the bar narrows.
        ShrinkingRow.SetLeast(this, 96);
        PathIcon branch = new() { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        branch.Bind(PathIcon.DataProperty, branch.GetResourceObservable(IconKeys.Branch));
        branch.Bind(PathIcon.ForegroundProperty, branch.GetResourceObservable(TokenKeys.TextMuted));
        DockPanel.SetDock(branch, Dock.Left);
        Content = new DockPanel { HorizontalSpacing = Gaps.Tight, Children = { branch, words } };
    }

    /// <summary>Styled as the Button it is.</summary>
    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>The branch as the widget shows it; null while it is hidden.</summary>
    public string? Shown => IsVisible ? words.Text : null;

    /// <summary>Shows <paramref name="vcs"/>'s branch, or hides the widget outside a working tree.</summary>
    public void Show(VcsController vcs)
    {
        bool tree = vcs.Repository is not null;
        IsVisible = tree;
        string branch = BranchWords(vcs);
        words.Text = tree ? branch : null;
        ToolTip.SetTip(this, tree ? $"Git branch: {branch}\n\nClick to check out another branch or make a new one" : null);
        AutomationProperties.SetName(this, tree ? $"Git branch: {branch}" : null);
    }

    /// <summary>What a working tree's branch is called where the window shows it.</summary>
    public static string BranchWords(VcsController vcs) => vcs.Branch ?? "Detached HEAD";

    /// <summary>How many local branches the branch popup lists at most, whatever the repository holds.</summary>
    public const int BranchesListed = 10;

    /// <summary>The branch popup's items: Update Project, Fetch, New Branch…, Commit, Push, Stash and Unstash, then the
    /// local branches (<see cref="Listed"/>), each opening its own menu (Checkout, Merge into Current and the rest), and More
    /// Branches… for the rest; then under Remote a menu of each remote's branches, made as it opens.</summary>
    /// <param name="action">An action's item as the window's menus show it, with its keys.</param>
    /// <param name="branchMenu">A branch's own menu, as the Git window's branches panel has it, among every branch read.</param>
    public static async Task<IReadOnlyList<Control>> PopupAsync(VcsController vcs, Func<string, Control> action, Action newBranch, Action moreBranches,
        Func<BranchInfo, IReadOnlyList<BranchInfo>, IReadOnlyList<Control>> branchMenu, GitBranchesState favorites)
    {
        List<Control> items =
        [
            action(AppActions.UpdateProject),
            action(AppActions.Fetch),
            ListMenus.Item("New Branch…", newBranch),
            action(AppActions.Commit),
            action(AppActions.Push),
            action(AppActions.Stash),
            action(AppActions.Unstash),
            new Separator(),
            ListMenus.Heading("Local"),
        ];
        (IReadOnlyList<BranchInfo> all, IReadOnlyList<string> remotes) = await vcs.RecentBranchesAsync();
        List<BranchInfo> local = [.. all.Where(b => b.Kind == RefKind.Local)];
        foreach (BranchInfo branch in Listed(local, favorites))
        {
            items.Add(BranchItem(branch.Name, branch.IsCurrent, () => branchMenu(branch, all), branch.UpstreamGone ? $"{branch.Upstream} (gone)" : branch.Upstream));
        }
        if (local.Count > BranchesListed)
        {
            items.Add(ListMenus.Item("More Branches…", moreBranches));
        }
        string[] named = [.. remotes.Concat(all.Where(b => b.Kind == RefKind.Remote).Select(b => VcsController.RemoteOf(b, remotes))).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase)];
        if (named.Length > 0)
        {
            items.Add(ListMenus.Heading("Remote"));
            items.AddRange(named.Select(remote => BranchItem(remote, false, () => Remote(remote))));
        }
        return items;

        // A remote's menu: its branches, favourites first, then those committed to last, with More Branches… for the rest;
        // where none is fetched, words saying Fetch reads them.
        List<Control> Remote(string remote)
        {
            List<BranchInfo> its = [.. all.Where(b => b.Kind == RefKind.Remote && VcsController.RemoteOf(b, remotes) == remote)];
            List<Control> listed = [.. Listed(its, favorites).Select(b => (Control)BranchItem(b.Name[(remote.Length + 1)..], false, () => branchMenu(b, all)))];
            if (its.Count > BranchesListed)
            {
                listed.Add(ListMenus.Item("More Branches…", moreBranches));
            }
            return listed.Count > 0 ? listed : [ListMenus.Notice($"No branch of {remote} is fetched yet: Fetch reads them")];
        }
    }

    /// <summary>The local branches the branch popup lists, of those read with the one committed to last first: the current
    /// one, then the favourites, then the rest, at most <see cref="BranchesListed"/>.</summary>
    public static List<BranchInfo> Listed(IReadOnlyList<BranchInfo> local, GitBranchesState favorites)
    {
        List<BranchInfo> listed = [];
        for (int rank = 0; rank < 3 && listed.Count < BranchesListed; rank++)
        {
            for (int i = 0; i < local.Count && listed.Count < BranchesListed; i++)
            {
                if ((local[i].IsCurrent ? 0 : favorites.Holds(local[i]) ? 1 : 2) == rank)
                {
                    listed.Add(local[i]);
                }
            }
        }
        return listed;
    }

    /// <summary>A branch whose own menu holds what can be done with it, made as that menu first opens (upstream's
    /// MenuChoice.Holding).</summary>
    /// <param name="tracks">What a local branch tracks, said muted after its name.</param>
    private static MenuItem BranchItem(string name, bool current, Func<IReadOnlyList<Control>> items, string? tracks = null)
    {
        object header = tracks is null ? name : new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gaps.Normal,
            Children = { new TextBlock { Text = name }, new TextBlock { Text = tracks, Classes = { StyleClasses.Muted } } },
        };
        MenuItem item = new() { Header = header, ToggleType = current ? MenuItemToggleType.Radio : MenuItemToggleType.None, IsChecked = current, ItemsSource = (Control[])[new Separator()] };
        if (tracks is not null)
        {
            AutomationProperties.SetName(item, name);
            AutomationProperties.SetHelpText(item, tracks);
        }
        bool made = false;
        item.SubmenuOpened += (_, e) =>
        {
            if (e.Source == item && !made)
            {
                made = true;
                item.ItemsSource = items();
            }
        };
        return item;
    }
}
