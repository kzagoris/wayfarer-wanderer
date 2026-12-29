// Adapted from Passenger 2077f1b6a (MeasuredTree call tree & back traces), MIT (notices/Passenger/LICENSE):
// Wayfarer's CallTreePane backed by MeasuredTree<CallNode> with sortable columns (Method, Share, Total, and Self
// where applicable), hot-path / search-match expansion, Expand All, Collapse All, and Copy.
using Avalonia.Controls;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>A tree of calls with sortable column titles (<see cref="MeasuredTree{TNode}"/>): the Call Tree, Back Traces,
/// Merged Callees and an allocated type's callers are one of these each, with rows, choice, sort order and open levels
/// of its own.</summary>
internal sealed class CallTreePane
{
    /// <summary>How far down its heaviest path a tree is opened as it comes.</summary>
    private const int OpenDepth = 48;

    /// <summary>How many rows a search opens: the rest of what it found is under the rows left closed.</summary>
    private const int OpenRows = 2000;

    private const double ShareWidth = 64;
    private const double AmountWidth = 96;

    private readonly MeasuredTree<CallNode> tree;
    private ProfileMetricKind kind;
    private long total;
    private IReadOnlySet<CallNode>? kept;

    public CallTreePane(string name, bool withSelf = true)
    {
        List<TableColumn<CallNode>> columns =
        [
            new("Method", node => node.Name,
                Muted: node => node.IsLibrary || node.IsCollapsedLibrary,
                MutedBefore: node => node.Method is null ? 0 : MetricText.OwnerEnd(node.Name)),
            new("Share", node => MetricText.Share(node.Total, total), Number: true, Width: ShareWidth,
                Value: node => total > 0 ? 100.0 * node.Total / total : 0, Muted: node => node.Total <= 0),
            new("Total", node => MetricText.Amount(kind, node.Total), Number: true, Width: AmountWidth,
                Value: node => node.Total, Muted: node => node.Total <= 0),
        ];
        if (withSelf)
        {
            columns.Add(new("Self", node => MetricText.Amount(kind, node.Self), Number: true, Width: AmountWidth,
                Value: node => node.Self, Muted: node => node.Self <= 0));
        }

        tree = new MeasuredTree<CallNode>(columns, ChildrenOf, new TreeLook<CallNode>
        {
            Named = name,
            TopStrong = true,
            Order = TreeLook<CallNode>.AsGiven,
            Tip = node => node.Name,
            Open = row => Open(row.Node),
            Source = row => Open(row.Node),
            Menu = node => [ListMenus.Source(() => Open(node), node.Method is null ? "This row is no method" : null)],
        });
    }

    /// <summary>The source of a row's method was asked for.</summary>
    public event EventHandler<ProfileOpenRequest>? OpenRequested;

    /// <summary>The sortable column titles over the tree's rows.</summary>
    public Control View => tree.Table;

    public ColumnTitles Titles => tree.Titles;

    public TreeList List => tree.List;

    public IReadOnlyList<MeasuredRow<CallNode>> Rows => tree.Rows;

    public (int Column, bool Descending) Order => tree.Order;

    /// <summary>Combined weight and share text for a node, for tests and diagnostics.</summary>
    public string WeightOf(CallNode node) => MetricText.Weight(kind, node.Total, total);

    /// <summary>Shows a tree, its weights of one kind and shares of one total, or none. With <paramref name="kept"/> only
    /// those of its nodes are shown.</summary>
    public void Show(CallNode? root, ProfileMetricKind kind, long total, IReadOnlySet<CallNode>? kept = null)
    {
        this.kind = kind;
        this.total = total;
        this.kept = kept;
        if (root is null || (kept is not null && !kept.Contains(root)))
        {
            tree.Show([]);
            return;
        }
        tree.Show([root]);
        if (tree.Rows.Count == 0)
        {
            return;
        }
        if (kept is null)
        {
            List<CallNode> hotPath = [root];
            CallNode at = root;
            for (int depth = 0; depth < OpenDepth; depth++)
            {
                IReadOnlyList<CallNode> next = ChildrenOf(at);
                if (next.Count == 0)
                {
                    break;
                }
                at = next[0];
                hotPath.Add(at);
            }
            if (hotPath.Count > 1)
            {
                tree.Open(hotPath[..^1]);
            }
        }
        else
        {
            Queue<MeasuredRow<CallNode>> left = new([tree.Rows[0]]);
            for (int open = 1; open < OpenRows && left.TryDequeue(out MeasuredRow<CallNode>? at);)
            {
                if (!at.IsExpanded && at.Expands)
                {
                    tree.Toggle(at);
                }
                foreach (MeasuredRow<CallNode> child in at.Below)
                {
                    left.Enqueue(child);
                    open++;
                }
            }
        }
        tree.Choose(tree.Rows.Count > 0 ? tree.Rows[0] : null);
    }

    public void Toggle(MeasuredRow<CallNode> row) => tree.Toggle(row);

    public void Sort(int column) => tree.Sort(column);

    public void ExpandAll() => tree.ExpandAll();

    public void CollapseAll() => tree.CollapseAll();

    private IReadOnlyList<CallNode> ChildrenOf(CallNode node) =>
        kept is { } filter ? [.. node.Ordered.Where(filter.Contains)] : node.Ordered;

    private bool Open(CallNode node)
    {
        if (node.Method is null)
        {
            return false;
        }
        OpenRequested?.Invoke(this, ProfileOpenRequest.Of(node));
        return true;
    }
}
