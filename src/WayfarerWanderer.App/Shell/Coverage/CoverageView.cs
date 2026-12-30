using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.App.Shell.Coverage;

/// <summary>A row of the Coverage window: a module, a package, a class or a method, with what is under it summed.</summary>
public sealed class CoverageNode
{
    private CoverageNode(string name, IReadOnlyList<CoverageNode> children)
    {
        Name = name;
        Children = children;
        foreach (CoverageNode child in children)
        {
            Classes += child.Classes;
            Methods += child.Methods;
            Lines += child.Lines;
            Branches += child.Branches;
        }
    }

    public string Name { get; }

    public IReadOnlyList<CoverageNode> Children { get; }

    public CoverageCount Classes { get; private init; }

    public CoverageCount Methods { get; private init; }

    public CoverageCount Lines { get; private init; }

    public CoverageCount Branches { get; private init; }

    /// <summary>Its source, and the line its code begins on (from one; zero for the file); null where there is none to go to.</summary>
    public (string Path, int Line)? Source { get; private init; }

    /// <summary>The rows of a report: its modules, or the packages of its only one.</summary>
    public static IReadOnlyList<CoverageNode> Of(CoverageReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        CoverageNode[] modules = [.. report.Modules.Select(module => new CoverageNode(module.Name, [.. module.Packages.Select(Of)]))];
        return modules is [var only] ? only.Children : modules;
    }

    private static CoverageNode Of(CoveragePackage package) =>
        new(package.Name.Length == 0 ? "(default package)" : package.Name, [.. package.Classes.Select(Of)]);

    private static CoverageNode Of(CoverageClass one) =>
        new(one.Name, [.. one.Members.Where(method => method.Lines.Total > 0).OrderBy(method => method.Line).Select(method => Of(method, one))])
        {
            Classes = one.Classes,
            Methods = one.Methods,
            Lines = one.Lines,
            Branches = one.Branches,
            Source = one.Path is { } path ? (path, one.Members.Where(method => method.Line > 0).Select(method => method.Line).DefaultIfEmpty(0).Min()) : null,
        };

    private static CoverageNode Of(CoverageMethod method, CoverageClass of)
    {
        string name = method.Name.EndsWith("<init>", StringComparison.Ordinal) ? method.Name.Replace("<init>", "constructor", StringComparison.Ordinal)
            : method.Name.EndsWith("<clinit>", StringComparison.Ordinal) ? method.Name.Replace("<clinit>", "static initializer", StringComparison.Ordinal)
            : method.Name + "()";
        return new(name, [])
        {
            Methods = method.Ran ? new(1, 0) : new(0, 1),
            Lines = method.Lines,
            Branches = method.Branches,
            Source = of.Path is { } path && method.Line > 0 ? (path, method.Line) : null,
        };
    }
}

/// <summary>The Coverage window: how much of each package, class and method the last tests run with coverage ran. A row's Enter or
/// double-click goes to its source.</summary>
public sealed class CoverageView : DockPanel
{
    private const double CountWidth = 120;

    private readonly TextBlock summary = MutedText.Summary();
    private readonly EmptyState placeholder = new("Run tests with coverage to see which code they run");
    private readonly MeasuredTree<CoverageNode> tree;
    private readonly DockPanel shown;

    public CoverageView()
    {
        tree = new(
        [
            new("Element", node => node.Name),
            Column("Lines", node => node.Lines),
            Column("Branches", node => node.Branches),
            Column("Methods", node => node.Methods),
            Column("Classes", node => node.Classes),
        ], node => node.Children, new TreeLook<CoverageNode>
        {
            Named = "Coverage",
            Order = TreeLook<CoverageNode>.AsGiven,
            NameLeast = 200,
            Tip = node => node.Name,
            Open = row => Open(row.Node),
            Source = row => Open(row.Node),
            Menu = node =>
            [
                ListMenus.Source(() => Open(node), node.Source is null ? "This row has no source in the project" : null),
            ],
        });
        placeholder.Offer(AppActions.RunTestsWithCoverage, "Run Tests with Coverage");
        placeholder.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Button hide = ToolButtons.Of(IconKeys.Close, "Hide Coverage", () => ActionRequested?.Invoke(this, AppActions.HideCoverage));
        hide[DockProperty] = Dock.Right;
        summary.VerticalAlignment = VerticalAlignment.Center;
        DockPanel header = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small), Children = { hide, summary }, [DockProperty] = Dock.Top };
        shown = new DockPanel { Children = { header, tree.Table } };
        Children.Add(new Panel { Children = { shown, placeholder } });
        Show(null);
    }

    /// <summary>A row's source was asked for: its path and line, from one, zero for the file.</summary>
    public event EventHandler<(string Path, int Line)>? OpenRequested;

    public event EventHandler<string>? ActionRequested;

    public string? Summary => summary.Text;

    public bool HasTree => shown.IsVisible;

    public MeasuredTree<CoverageNode> Tree => tree;

    public void Show(CoverageReport? report)
    {
        UiThread.Check();
        shown.IsVisible = report is not null;
        placeholder.IsVisible = report is null;
        MutedText.Say(summary, report is null ? null
            : $"{report.Title}: {Said(report.Lines)} lines{(report.Branches.Total > 0 ? $", {Said(report.Branches)} branches" : string.Empty)}");
        IReadOnlyList<CoverageNode> rows = report is null ? [] : CoverageNode.Of(report);
        tree.Show(rows);
        // What is alone at its level is no choice to make: down to the classes it is opened.
        List<CoverageNode> alone = [];
        while (rows is [{ Source: null } only])
        {
            alone.Add(only);
            rows = only.Children;
        }
        if (alone.Count > 0)
        {
            tree.Open(alone);
        }
    }

    /// <summary>A count as its column has it: <c>75% (3/4)</c>, and nothing of nothing. All and none are said of all and none alone.</summary>
    public static string Said(CoverageCount count) => count.Percent is not { } percent ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"{(count.Missed > 0 ? Math.Min(99, Math.Round(percent)) : 100):0}% ({count.Covered}/{count.Total})") is var said
            && count.Covered > 0 && percent < 0.5 ? "<1%" + said[said.IndexOf(' ', StringComparison.Ordinal)..] : said;

    private static TableColumn<CoverageNode> Column(string title, Func<CoverageNode, CoverageCount> of) =>
        new(title, node => Said(of(node)), Number: true, Width: CountWidth, Value: node => of(node).Percent, Muted: node => of(node).Covered == 0);

    private bool Open(CoverageNode node)
    {
        if (node.Source is not { } source)
        {
            return false;
        }
        OpenRequested?.Invoke(this, source);
        return true;
    }
}
