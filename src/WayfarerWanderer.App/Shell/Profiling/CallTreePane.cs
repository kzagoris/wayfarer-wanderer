using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>A row of a tree of calls: a node, with its weight in the tree's own measure and its share of the tree's total.
/// The rows under it are made as it first opens.</summary>
internal sealed class CallRow(CallNode node, int depth, CallTreePane.Measure measure) : Observable, ITreeRow
{
    private IReadOnlyList<CallRow>? below;
    private bool expanded;

    public CallNode Node { get; } = node;

    public int Depth { get; } = depth;

    public string Weight => MetricText.Weight(measure.Kind, Node.Total, measure.Total);

    public IReadOnlyList<CallRow> Below => below ??= [.. Children.Select(child => new CallRow(child, Depth + 1, measure))];

    public bool Expands => Children.Any();

    public bool IsExpanded
    {
        get => expanded;
        internal set => Set(ref expanded, value);
    }

    private IEnumerable<CallNode> Children => measure.Kept is { } kept ? Node.Ordered.Where(kept.Contains) : Node.Ordered;
}

/// <summary>A tree of calls as a list draws it: the Call Tree, Back Traces, Merged Callees and an allocated type's callers
/// are one of these each, with rows, choice and open levels of its own. Every row can be opened, however many there are:
/// the list makes controls for those in view alone.</summary>
internal sealed class CallTreePane
{
    /// <summary>How far down its heaviest path a tree is opened as it comes.</summary>
    private const int OpenDepth = 48;

    /// <summary>How many rows a search opens: the rest of what it found is under the rows left closed.</summary>
    private const int OpenRows = 2000;

    /// <summary>The level past which rows are drawn no further in: a stack of a thousand frames keeps its names in view.</summary>
    private const int DeepestIndent = 40;

    private readonly TreeRows<CallRow> rows = [];

    public CallTreePane(string name)
    {
        List = new TreeList { Classes = { StyleClasses.Tree }, ItemsSource = rows };
        AutomationProperties.SetName(List, name);
        ReusedRows.Use(List, Row);
        TreeKeys.Attach<CallRow>(List, Toggle, Open);
        ListMenus.Attach(List, () => List.SelectedItem is not CallRow { Node: var node } row ? [] :
        [
            ListMenus.Source(() => Open(row), node.Method is null ? "This row is no method" : null),
            ListMenus.Item("Copy Name", () => IdeErrors.Observe(ListMenus.CopyAsync(List, node.Name))),
        ]);
    }

    /// <summary>The source of a row's method was asked for.</summary>
    public event EventHandler<ProfileOpenRequest>? OpenRequested;

    public TreeList List { get; }

    public IReadOnlyList<CallRow> Rows => rows;

    /// <summary>Shows a tree, its weights of one kind and shares of one total, or none. With <paramref name="kept"/> only
    /// those of its nodes are shown.</summary>
    public void Show(CallNode? root, ProfileMetricKind kind, long total, IReadOnlySet<CallNode>? kept = null)
    {
        rows.Clear();
        if (root is null || (kept is not null && !kept.Contains(root)))
        {
            return;
        }
        CallRow top = new(root, 0, new Measure(kind, total, kept));
        if (kept is null)
        {
            CallRow at = top;
            for (int depth = 0; depth < OpenDepth && at.Expands; depth++)
            {
                at.IsExpanded = true;
                at = at.Below[0];
            }
        }
        else
        {
            Queue<CallRow> left = new([top]);
            for (int open = 1; open < OpenRows && left.TryDequeue(out CallRow? at);)
            {
                at.IsExpanded = at.Expands;
                foreach (CallRow child in at.Below)
                {
                    left.Enqueue(child);
                    open++;
                }
            }
        }
        rows.InsertRange(0, TreeRows<CallRow>.Shown([top], row => row.Below));
        List.SelectedIndex = 0;
    }

    public void Toggle(CallRow row)
    {
        if (row.IsExpanded)
        {
            row.IsExpanded = false;
            rows.Close(row);
        }
        else if (row.Expands)
        {
            row.IsExpanded = true;
            rows.Open(row, TreeRows<CallRow>.Shown(row.Below, below => below.Below));
        }
        List.SelectedItem = row;
    }

    private bool Open(CallRow row)
    {
        if (row.Node.Method is null)
        {
            return false;
        }
        OpenRequested?.Invoke(this, ProfileOpenRequest.Of(row.Node));
        return true;
    }

    private Control Row()
    {
        RowExpander chevron = RowExpander.Of<CallRow>(Toggle);
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock weight = ListRow.DetailText();
        weight.SetValue(ShrinkingRow.AtEndProperty, false);
        ShrinkingRow.SetKeepsWidth(weight, true);
        ShrinkingRow line = new() { Height = ListRow.Height, Children = { chevron, name, weight } };
        return line.Showing<CallRow>(row =>
        {
            line.Margin = new Thickness(Math.Min(row.Depth, DeepestIndent) * Gaps.Indent, 0, 0, 0);
            chevron.Expands = row.Expands;
            chevron.IsOpen = row.IsExpanded;
            name.Text = row.Node.Name;
            name.Opacity = row.Node.IsLibrary || row.Node.IsCollapsedLibrary ? 0.7 : 1;
            weight.Text = row.Weight;
            ToolTip.SetTip(line, row.Node.Name);
        });
    }

    /// <summary>What a tree's weights are, and what they are shares of; with the nodes a search leaves, or every one.</summary>
    internal sealed record Measure(ProfileMetricKind Kind, long Total, IReadOnlySet<CallNode>? Kept);
}

/// <summary>A row of words: what it is, and what is said of it, put together as it is shown.</summary>
internal sealed class WordsRow(object of, Func<string> name, Func<string?>? detail = null, string? tip = null)
{
    public object Of { get; } = of;

    public string Name => name();

    public string? Detail => detail?.Invoke();

    public string? Tip => tip;

    /// <summary>A list of these, named for a screen reader; Enter and a double click on a row do <paramref name="open"/>.</summary>
    public static ListBox List(string title, Action<object>? open = null)
    {
        ListBox list = new() { Classes = { StyleClasses.Tree } };
        AutomationProperties.SetName(list, title);
        ReusedRows.Use(list, () =>
        {
            TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            TextBlock detail = ListRow.DetailText();
            detail.SetValue(ShrinkingRow.AtEndProperty, false);
            ShrinkingRow line = new() { Height = ListRow.Height, Children = { name, detail } };
            return line.Showing<WordsRow>(row =>
            {
                name.Text = row.Name;
                detail.Text = row.Detail;
                detail.IsVisible = !string.IsNullOrEmpty(detail.Text);
                ToolTip.SetTip(line, row.Tip ?? (detail.IsVisible ? name.Text + "  " + detail.Text : name.Text));
            });
        });
        if (open is not null)
        {
            void Open()
            {
                if (list.SelectedItem is WordsRow row)
                {
                    open(row.Of);
                }
            }
            ListKeys.Act(list, new ListActs { Open = Open, Source = Open });
        }
        return list;
    }
}
