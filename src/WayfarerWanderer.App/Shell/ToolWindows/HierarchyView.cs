// From Passenger 914d39e52 src/Passenger.App/ToolWindows/HierarchyView.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; a node holds the language server's item it was made of, whatever the server (Wayfarer's are
// JDT LS and kotlin-lsp); without Inspect This (no value tracking here); each level's ask given up as the hierarchy shown
// changes; top-level statements' names cut (no Java or Kotlin symbol has one).
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>A symbol in a hierarchy, and where going to it lands: a caller at its call, anything else at its name; with the
/// item its server made it of (<see cref="Item"/>), which its next level is asked from.</summary>
public sealed record HierarchyNode(string Name, SymbolKind Kind, string? Detail, string Path, TextPosition Where, object? Item = null);

/// <summary>The one order a symbol's callers are listed in, the Hierarchy window's and an agent's alike: by file, then line,
/// then column, as usages lists its places, where the language server gives them in an order of its own, another at each
/// ask.</summary>
public static class CallerOrder
{
    /// <summary>The callers in order, each by the file its call is in (its path whole) and the call's line and column.</summary>
    public static IReadOnlyList<T> Of<T>(IEnumerable<T> callers, Func<T, string> path, Func<T, int> line, Func<T, int> column) =>
        [.. callers.OrderBy(path, StringComparer.Ordinal).ThenBy(line).ThenBy(column)];
}

/// <summary>One of a hierarchy's two directions: its toggle's label and how a node's next level is found.</summary>
public sealed record HierarchyDirection(string Label, Func<HierarchyNode, CancellationToken, Task<IReadOnlyList<HierarchyNode>>> Load);

/// <summary>A row of the tree: a node at its depth, open or not, its next level found the first time it opens.</summary>
public sealed class HierarchyRow(HierarchyNode node, int depth) : Observable, ITreeRow
{
    private bool expanded;
    private List<HierarchyRow>? below;
    private IReadOnlyList<HierarchyNode>? children;

    public HierarchyNode Node { get; } = node;

    public int Depth { get; } = depth;

    /// <summary>The next level, once asked for; empty for a leaf.</summary>
    public IReadOnlyList<HierarchyNode>? Children
    {
        get => children;
        internal set
        {
            if (Set(ref children, value))
            {
                Raise(nameof(Expands));
            }
        }
    }

    /// <summary>The next level's rows, made the first time it opens.</summary>
    internal IReadOnlyList<HierarchyRow>? Below => Children is null ? null : below ??= [.. Children.Select(c => new HierarchyRow(c, Depth + 1))];

    /// <summary>Whether it may open: a level not yet asked for may have rows.</summary>
    public bool Expands => Children is not { Count: 0 };

    public bool IsExpanded
    {
        get => expanded;
        internal set => Set(ref expanded, value);
    }

    /// <summary>Its opening while its next level is on its way, which another open waits for rather than opening it again.</summary>
    internal Task? Opening { get; set; }
}

/// <summary>The Hierarchy window, for calls (Ctrl+Alt+H) and types (Ctrl+H in IntelliJ IDEA's keymap): the symbol at the top,
/// and under it a tree going one way, callers or callees, supertypes or subtypes, each level asked of the language server as
/// it is opened. The toggles switch the direction; Enter, F4, a double-click or a row's menu goes to a row, Right and Left
/// open and close (<see cref="TreeKeys"/>). Each ask is given up as another hierarchy is shown or the window cleared.</summary>
public sealed class HierarchyView : DockPanel
{
    /// <summary>How many levels below the top Expand All opens.</summary>
    private const int ExpandAllDepth = 5;

    private readonly TreeRows<HierarchyRow> rows = [];
    private readonly TreeList list;
    private readonly TextBlock title;

    /// <summary>The two directions, the first's key true.</summary>
    private readonly Segments<bool> ways = new() { Margin = new Thickness(Gaps.Normal, 0) };
    private readonly EmptyState placeholder;

    /// <summary>The symbol's name and the toggles, shown only once there is a hierarchy: an empty bar says nothing.</summary>
    private readonly Border bar;

    private (HierarchyDirection First, HierarchyDirection Second)? directions;
    private HierarchyNode? root;
    private CancellationTokenSource asking = new();

    public HierarchyView()
    {
        title = new TextBlock { Classes = { StyleClasses.PaneTitle }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Normal, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        ways.Add(true, string.Empty);
        ways.Add(false, string.Empty);
        ways.Chosen += (_, first) => IdeErrors.Observe(ChooseAsync(first));
        DockPanel top = new();
        DockPanel.SetDock(ways, Dock.Right);
        top.Children.Add(ways);
        top.Children.Add(title);
        bar = ToolBars.Top(top);
        bar.IsVisible = false;
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);
        list = new TreeList
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = rows,
        };
        ReusedRows.Use(list, Row);
        TreeKeys.Attach<HierarchyRow>(list, Toggle, row =>
        {
            GoToRequested?.Invoke(this, row.Node);
            return true;
        });
        ListMenus.Attach(list, () => list.SelectedItem is not HierarchyRow chosen ? [] :
        [
            ListMenus.Source(() => GoToRequested?.Invoke(this, chosen.Node)),
            ListMenus.Item("Copy Name", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.Node.Name))),
            ListMenus.Item("Copy Path", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.Node.Path))),
        ]);
        placeholder = new EmptyState("The calls or types of the symbol at the caret are shown here");
        placeholder.Offer(AppActions.CallHierarchy, "Call Hierarchy");
        placeholder.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Children.Add(new Panel { Children = { list, placeholder } });
    }

    /// <summary>A row to go to.</summary>
    public event EventHandler<HierarchyNode>? GoToRequested;

    /// <summary>An action its empty state's link asks the window for.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>A level could not be listed, and why, for the status bar.</summary>
    public event EventHandler<string>? Failed;

    public IReadOnlyList<HierarchyRow> Rows => rows;

    /// <summary>The heading over the tree.</summary>
    public string Title => title.Text ?? string.Empty;

    /// <summary>The two directions' labels, the first's first; empty before a hierarchy is shown.</summary>
    public IReadOnlyList<string> Directions => directions is { } both ? [both.First.Label, both.Second.Label] : [];

    /// <summary>Which direction the tree goes: the first toggle's or the second's.</summary>
    public bool IsFirst => ways.Choice;

    /// <summary>What the window says while it shows no hierarchy, else null.</summary>
    public string? Placeholder => placeholder.IsVisible ? placeholder.Text : null;

    public HierarchyRow? Selected
    {
        get => list.SelectedItem as HierarchyRow;
        set => list.SelectedItem = value;
    }

    /// <summary>Shows a symbol's hierarchy, the first direction (or with <paramref name="first"/> false the second) open from the top.</summary>
    public Task ShowAsync(string heading, HierarchyNode top, HierarchyDirection one, HierarchyDirection other, bool first = true)
    {
        title.Text = heading;
        // Narrowed beside the toggles it ends in an ellipsis; the whole heading is its tip.
        ToolTip.SetTip(title, heading);
        root = top;
        directions = (one, other);
        ways[true].Content = one.Label;
        ways[false].Content = other.Label;
        bar.IsVisible = true;
        placeholder.IsVisible = false;
        return ChooseAsync(first);
    }

    /// <summary>Shows no hierarchy, what was asked given up: the folder closed.</summary>
    public void Clear()
    {
        Renew();
        root = null;
        directions = null;
        rows.Clear();
        bar.IsVisible = false;
        placeholder.IsVisible = true;
    }

    /// <summary>Switches the tree's direction, opening it again from the top.</summary>
    public async Task ChooseAsync(bool first)
    {
        ways.Choice = first;
        if (root is null)
        {
            return;
        }
        Renew();
        rows.Clear();
        HierarchyRow top = new(root, 0);
        rows.Add(top);
        list.SelectedIndex = 0;
        await ExpandAsync(top);
    }

    /// <summary>Gives up every level asked for, which no longer lands.</summary>
    private void Renew()
    {
        asking.Cancel();
        asking.Dispose();
        asking = new CancellationTokenSource();
    }

    /// <summary>Opens a row, asking for its next level the first time; asked again while that level is on its way, it
    /// waits for that opening, so the level comes once.</summary>
    public async Task ExpandAsync(HierarchyRow row)
    {
        if (row.Opening is { } opening)
        {
            await opening;
            return;
        }
        if (row.IsExpanded || directions is not { } both)
        {
            return;
        }
        Task opened = OpenAsync(row, IsFirst ? both.First : both.Second, asking.Token);
        row.Opening = opened;
        try
        {
            await opened;
        }
        finally
        {
            row.Opening = null;
        }
    }

    /// <summary>A row's next level, asked for once, shown open under it while the row is still in the tree.</summary>
    private async Task OpenAsync(HierarchyRow row, HierarchyDirection way, CancellationToken cancel)
    {
        BackgroundWork.Begin();
        try
        {
            IReadOnlyList<HierarchyNode> found = row.Children ?? await way.Load(row.Node, cancel);
            if (cancel.IsCancellationRequested)
            {
                return;
            }
            row.Children = found;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException or TimeoutException)
        {
            // Opened empty, as a leaf is; the hierarchy shown again asks afresh.
            row.Children = [];
            Failed?.Invoke(this, $"The {way.Label.ToLowerInvariant()} of {row.Node.Name} could not be listed: {error.Message}");
        }
        finally
        {
            BackgroundWork.End();
        }
        if (!rows.Contains(row))
        {
            return;
        }
        row.IsExpanded = true;
        rows.Open(row, TreeRows<HierarchyRow>.Shown(row.Below ?? [], r => r.Below));
        Choose(row);
    }

    /// <summary>Opens every row down to <see cref="ExpandAllDepth"/> levels below the top, asking for each level not yet
    /// listed, a level at a time: a call hierarchy goes on without end where a method calls itself.</summary>
    /// <remarks>The hierarchy shown changed meanwhile (another, or the other direction), it stops: its rows are no longer
    /// the tree's.</remarks>
    public async Task ExpandAllAsync()
    {
        object? chosen = list.SelectedItem;
        CancellationToken shown = asking.Token;
        for (int depth = 0; depth < ExpandAllDepth; depth++)
        {
            foreach (HierarchyRow row in rows.Where(r => r.Depth == depth && r.Expands && !r.IsExpanded).ToList())
            {
                if (shown.IsCancellationRequested)
                {
                    return;
                }
                await ExpandAsync(row);
            }
        }
        if (shown.IsCancellationRequested)
        {
            return;
        }
        list.SelectedItem = chosen is HierarchyRow kept && rows.Contains(kept) ? kept : rows.FirstOrDefault();
    }

    /// <summary>Closes every row below the top, so none opens again with its own rows open.</summary>
    public void CollapseAll()
    {
        if (rows.FirstOrDefault() is not { } top)
        {
            return;
        }
        foreach (HierarchyRow row in rows.Reverse().Where(r => r != top && r.IsExpanded).ToList())
        {
            Collapse(row);
        }
        foreach (HierarchyRow hidden in Every(top.Below ?? []).Where(r => r.IsExpanded))
        {
            hidden.IsExpanded = false;
        }
        Choose(top);

        static IEnumerable<HierarchyRow> Every(IEnumerable<HierarchyRow> level) => level.SelectMany(row => Every(row.Below ?? []).Prepend(row));
    }

    public void Collapse(HierarchyRow row)
    {
        if (!row.IsExpanded || !rows.Contains(row))
        {
            return;
        }
        row.IsExpanded = false;
        rows.Close(row);
        Choose(row);
    }

    /// <summary>Opens a row, or closes it, as a click on its chevron does.</summary>
    public void Toggle(HierarchyRow row)
    {
        if (row.IsExpanded)
        {
            Collapse(row);
        }
        else
        {
            IdeErrors.Observe(ExpandAsync(row));
        }
    }

    /// <summary>Goes to the chosen row, as Enter does.</summary>
    public void GoToChosen()
    {
        if (list.SelectedItem is HierarchyRow row)
        {
            GoToRequested?.Invoke(this, row.Node);
        }
    }

    /// <summary>A row opened or closed is the one chosen.</summary>
    private void Choose(HierarchyRow row) => list.SelectedItem = row;

    /// <summary>A row for whichever symbol the list hands its container: its chevron, badge, name, where it is (its file and
    /// line, which tell two calls from one caller apart) and what it is in; narrowed, what it is in gives way first, then the
    /// name, its place kept whole.</summary>
    private Control Row()
    {
        RowExpander chevron = RowExpander.Of<HierarchyRow>(Toggle);
        Border badge = Tags.Kind(out TextBlock letter);
        badge.Margin = new Thickness(0, 0, Gaps.Small, 0);
        string? badgeBrush = null;
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock place = ListRow.DetailText();
        ShrinkingRow.SetKeepsWidth(place, true);
        place.SetValue(ShrinkingRow.AtEndProperty, false);
        TextBlock detail = ListRow.DetailText();
        ShrinkingRow line = new() { Height = ListRow.Height, Children = { chevron, badge, name, place, detail } };
        return line.Showing<HierarchyRow>(row =>
        {
            line.Margin = new Thickness(row.Depth * Gaps.Indent, 0, 0, 0);
            chevron.Expands = row.Expands;
            chevron.IsOpen = row.IsExpanded;
            SymbolPopup.ShowBadge(badge, letter, ref badgeBrush, row.Node.Kind);
            name.Text = row.Node.Name;
            name.FontWeight = row.Depth == 0 ? FontWeight.SemiBold : FontWeight.Normal;
            place.Text = string.Create(CultureInfo.InvariantCulture, $"{System.IO.Path.GetFileName(row.Node.Path)}:{row.Node.Where.Line + 1}");
            detail.Text = row.Node.Detail;
            detail.IsVisible = !string.IsNullOrEmpty(row.Node.Detail);
            ToolTip.SetTip(line, row.Node.Path);
        });
    }
}
