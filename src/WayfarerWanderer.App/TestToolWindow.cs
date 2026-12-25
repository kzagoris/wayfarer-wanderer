using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What a row of the Tests window's tree stands for: a module, a test class, a test method, or one
/// parameterized or repeated invocation of a method (shown under its base method).</summary>
public enum TestTreeNodeKind { Module, Class, Method, Invocation }

/// <summary>One row of the Tests window's tree: module, then class, then method, with parameterized or repeated
/// invocations nested under their base method when a method ran more than once or its display name carries a
/// <c>[…]</c> or <c>(…)</c> suffix. A group's outcome and duration aggregate its cases; a leaf's are its own case's.</summary>
public sealed class TestTreeNode : ITreeRow
{
    internal TestTreeNode(TestTreeNodeKind kind, string name, TestTreeNode? parent, IReadOnlyList<JunitCase> cases, JunitCase? primary)
    {
        Kind = kind;
        Name = name;
        Parent = parent;
        Cases = cases;
        Case = primary;
        IsExpanded = true;
    }

    public TestTreeNodeKind Kind { get; }

    /// <summary>The row's name: a module's id (or "Tests" where cases name none), a class's full name, a method's
    /// base name, an invocation's display name.</summary>
    public string Name { get; }

    public TestTreeNode? Parent { get; }

    public List<TestTreeNode> Children { get; } = [];

    /// <summary>The cases under this row: one for a leaf, every case below it for a group.</summary>
    public IReadOnlyList<JunitCase> Cases { get; }

    /// <summary>The case this row shows and navigates to: its own for a leaf, the first failure (else the first
    /// case) for a group; null for an empty group.</summary>
    public JunitCase? Case { get; internal set; }

    public int Depth => Parent is null ? 0 : Parent.Depth + 1;

    public bool HasChildren => Children.Count > 0;

    bool ITreeRow.Expands => HasChildren;

    public bool IsExpanded { get; set; }

    /// <summary>While a run is under way, shown with the running mark until its cases land.</summary>
    public bool IsRunning { get; internal set; }

    /// <summary>The aggregated outcome: failed when any case failed, else passed when any passed, else skipped;
    /// null while running with no cases yet.</summary>
    public TestOutcome? Outcome =>
        IsRunning && Cases.Count == 0 ? null
        : Cases.Any(c => c.Outcome == TestOutcome.Failed) ? TestOutcome.Failed
        : Cases.Any(c => c.Outcome == TestOutcome.Passed) ? TestOutcome.Passed
        : Cases.Count > 0 ? TestOutcome.Skipped
        : null;

    /// <summary>The summed duration of the cases under this row, null where none recorded one.</summary>
    public TimeSpan? Duration
    {
        get
        {
            TimeSpan? total = null;
            foreach (JunitCase test in Cases)
            {
                if (test.Duration is { } duration)
                {
                    total = (total ?? TimeSpan.Zero) + duration;
                }
            }
            return total;
        }
    }

    /// <summary>The text the row shows: its outcome mark, its name (a class's simple name), and its duration where one was recorded.</summary>
    public string Label
    {
        get
        {
            string mark = IsRunning && Outcome is null ? "●"
                : Outcome switch
                {
                    TestOutcome.Passed => "✓",
                    TestOutcome.Failed => "×",
                    TestOutcome.Skipped => "–",
                    _ => "●",
                };
            string shown = Kind == TestTreeNodeKind.Class ? SimpleClassName(Name) : Name;
            return Duration is { } duration && duration > TimeSpan.Zero
                ? $"{mark}  {shown} · {TestToolWindow.FormatDuration(duration)}"
                : $"{mark}  {shown}";
        }
    }

    internal static string SimpleClassName(string className)
    {
        string afterPackage = className[(className.LastIndexOf('.') + 1)..];
        return afterPackage.Replace('$', '.');
    }

    internal string ExpandKey(string module, string className, string methodName) =>
        $"{Kind}|{module}|{className}|{methodName}|{Name}";
}

/// <summary>The Tests tool window: a module, class and method tree of the last run's JUnit outcomes with live
/// counts and total duration in its header, a toolbar (rerun, rerun failed, run all, debug, stop, run until
/// failure, Show Passed and Show Ignored, expand and collapse all), a filter that keeps the ancestors of matching
/// tests, and a failure detail whose stack frames are clickable links. Enter or a double-click goes to the chosen
/// test's source line; a failure carrying expected and actual values offers "Click to see difference".</summary>
public sealed class TestToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list;
    private readonly CodeEditor detailEditor = new()
    {
        IsReadOnly = true,
        ReadOnlyWhy = Refusals.OnlyToRead,
        LineNumbers = LineNumbering.Off,
        ShowErrorStripe = false,
        SoftWrap = true,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Test output",
    };
    private readonly Button diffButton;
    private readonly ToggleButton showPassedToggle;
    private readonly ToggleButton showIgnoredToggle;
    private readonly Dictionary<string, bool> expandedByKey = new(StringComparer.Ordinal);
    private readonly List<JunitCase> shownCases = [];
    private readonly List<TestTreeNode> roots = [];
    private string detailText = string.Empty;
    private bool bulk;
    private bool running;
    private ConsoleLinks? links;
    private EventHandler? linksChanged;

    public ObservableCollection<JunitCase> Cases { get; } = [];

    /// <summary>The filter over the tests, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter tests");

    /// <summary>The tests the filter and the Show Passed / Show Ignored toggles let through, as the tree shows them.</summary>
    public IReadOnlyList<JunitCase> Shown => shownCases;

    /// <summary>The tree's top rows: its modules.</summary>
    public IReadOnlyList<TestTreeNode> Roots => roots;

    /// <summary>The flattened rows the tree shows now: every open row's row after it, through the toggles and filter.</summary>
    public ObservableCollection<TestTreeNode> TreeNodes { get; } = [];

    /// <summary>The same flattened visible rows as <see cref="TreeNodes"/>, for a test that reads them as a list.</summary>
    public IReadOnlyList<TestTreeNode> VisibleNodes => TreeNodes;

    /// <summary>The tree's list, for a test driving it directly.</summary>
    public ListBox TreeList => list;

    /// <summary>The failure detail's editor, whose stack-frame links a click opens.</summary>
    public CodeEditor DetailEditor => detailEditor;

    /// <summary>The links finder the failure detail reads its stack frames through, attached by the window; null until then.</summary>
    public ConsoleLinks? Links => links;

    /// <summary>Whether passed tests show; on by default.</summary>
    public bool ShowPassed
    {
        get => showPassedToggle.IsChecked == true;
        set
        {
            if (showPassedToggle.IsChecked == value)
            {
                return;
            }
            showPassedToggle.IsChecked = value;
            Rebuild();
        }
    }

    /// <summary>Whether skipped (ignored) tests show; on by default.</summary>
    public bool ShowIgnored
    {
        get => showIgnoredToggle.IsChecked == true;
        set
        {
            if (showIgnoredToggle.IsChecked == value)
            {
                return;
            }
            showIgnoredToggle.IsChecked = value;
            Rebuild();
        }
    }

    /// <summary>The Show Passed toggle button.</summary>
    public ToggleButton ShowPassedToggle => showPassedToggle;

    /// <summary>The Show Ignored toggle button.</summary>
    public ToggleButton ShowIgnoredToggle => showIgnoredToggle;

    /// <summary>"Click to see difference" in the detail pane, visible while the chosen case carries both an expected and an actual value.</summary>
    public Button DiffButton => diffButton;

    /// <summary>While Run Until Failure loops, the pass being run ("Pass #2…"), shown ahead of the counts; null otherwise.</summary>
    public string? ProgressLabel { get; set; }

    public event EventHandler<JunitCase>? CaseChosen;

    /// <summary>A stack-frame or file link in the failure detail was clicked: the window opens what it names.</summary>
    public event EventHandler<object>? LinkChosen;

    /// <summary>"Click to see difference" was clicked for the chosen case: the window opens the diff of its expected and actual values.</summary>
    public event EventHandler<JunitCase>? DiffRequested;

    /// <summary>The toolbar asked the window for an action by its id (Rerun Tests, Stop Tests and the like).</summary>
    public event EventHandler<string>? ActionRequested;

    public string Summary => summary.Text ?? string.Empty;

    /// <summary>The plain text of the chosen test's detail: its source location, expected and actual where it has
    /// them, and its message and stack.</summary>
    public string SelectedDetail => detailText;

    /// <summary>The tree row chosen now, or null.</summary>
    public TestTreeNode? SelectedNode => list.SelectedItem as TestTreeNode;

    /// <summary>The case the chosen row shows (its own, or a group's first failure): null for none.</summary>
    public JunitCase? SelectedCase => SelectedNode?.Case;

    public TestToolWindow()
    {
        summary.Text = "No tests run yet";
        ConsoleText.FollowSize(detailEditor, CodeEditor.FontSizeProperty);
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Test results",
            ItemTemplate = new FuncDataTemplate<TestTreeNode>((node, _) => RowOf(node)),
        };
        list.ItemsSource = TreeNodes;
        ListFilter.Over(Filter, list, enter: OpenSelected);
        list.SelectionChanged += (_, _) => UpdateDetail();
        // Handled events too: a row marks Enter and a double tap handled for itself, and the tree's own
        // Enter and double-click (go to the test) still take them.
        list.AddHandler(InputElement.DoubleTappedEvent, (_, _) => OpenSelected(), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Cases.CollectionChanged += (_, _) =>
        {
            if (!bulk)
            {
                Rebuild();
            }
        };
        Filter.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Rebuild();
            }
        };

        diffButton = new Button
        {
            Content = "Click to see difference",
            Classes = { StyleClasses.Link },
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, Gaps.Tight),
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Click to see difference",
        };
        diffButton.Click += (_, _) =>
        {
            if (SelectedCase is { } chosen)
            {
                DiffRequested?.Invoke(this, chosen);
            }
        };
        detailEditor.LinkClicked += (_, link) => LinkChosen?.Invoke(this, link.Target);

        showPassedToggle = ToolButtons.Toggle(IconKeys.TestPassed, "Show Passed");
        showPassedToggle.IsChecked = true;
        showPassedToggle.IsCheckedChanged += (_, _) => Rebuild();
        showIgnoredToggle = ToolButtons.Toggle(IconKeys.TestSkipped, "Show Ignored");
        showIgnoredToggle.IsChecked = true;
        showIgnoredToggle.IsCheckedChanged += (_, _) => Rebuild();

        Button Rerun(string action, string icon, string tip) =>
            ToolButtons.Of(action, icon, tip, asked => ActionRequested?.Invoke(this, asked));
        StackPanel toolbar = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gaps.Tight,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Rerun(AppActions.RerunTests, IconKeys.Rerun, "Rerun Tests"),
                Rerun(AppActions.RerunFailedTests, IconKeys.TestFailed, "Rerun Failed Tests"),
                Rerun(AppActions.RunAllTests, IconKeys.Run, "Run All Tests"),
                Rerun(AppActions.DebugTests, IconKeys.Debug, "Debug Tests"),
                Rerun(AppActions.StopTests, IconKeys.Stop, "Stop Tests"),
                showPassedToggle,
                showIgnoredToggle,
                ToolButtons.Of(IconKeys.ExpandAll, "Expand All", ExpandAll),
                ToolButtons.Of(IconKeys.CollapseAll, "Collapse All", CollapseAll),
                Rerun(AppActions.RunTestsUntilFailure, IconKeys.TestRunning, "Run Until Failure"),
            },
        };

        Filter.Width = 220;
        Filter.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(Filter, Dock.Right);
        summary.Margin = new Thickness(0, 0, Gaps.Normal, 0);
        Border header = new()
        {
            Padding = new Thickness(Gaps.Normal, Gaps.Tight),
            BorderThickness = Hairlines.Below,
            Child = new DockPanel { Children = { toolbar, Filter, summary } },
            [DockPanel.DockProperty] = Dock.Top,
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable(TokenKeys.Divider));

        Grid body = new() { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(list, 0);
        DockPanel detailPane = new()
        {
            Margin = new Thickness(Gaps.Normal, Gaps.Tight, 0, 0),
        };
        DockPanel.SetDock(diffButton, Dock.Top);
        detailPane.Children.Add(diffButton);
        detailPane.Children.Add(detailEditor);
        Border detailFrame = new()
        {
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(Gaps.Normal, Gaps.Tight),
            Child = detailPane,
        };
        detailFrame.Bind(Border.BorderBrushProperty, detailFrame.GetResourceObservable(TokenKeys.Divider));
        Grid.SetColumn(detailFrame, 1);
        body.Children.Add(list);
        body.Children.Add(detailFrame);

        Content = new DockPanel { Children = { header, body } };
        Rebuild();
    }

    private static Control RowOf(TestTreeNode? node)
    {
        if (node is null)
        {
            return new TextBlock();
        }
        TextBlock mark = new()
        {
            Text = node.IsRunning && node.Outcome is null ? "●" : node.Outcome switch
            {
                TestOutcome.Passed => "✓",
                TestOutcome.Failed => "×",
                TestOutcome.Skipped => "–",
                _ => "●",
            },
            VerticalAlignment = VerticalAlignment.Center,
        };
        string? brush = node.IsRunning && node.Outcome is null ? TokenKeys.Test_Running : node.Outcome switch
        {
            TestOutcome.Passed => TokenKeys.Test_Passed,
            TestOutcome.Failed => TokenKeys.Test_Failed,
            TestOutcome.Skipped => TokenKeys.Test_Skipped,
            _ => TokenKeys.Test_Running,
        };
        if (brush is not null)
        {
            mark.Bind(TextBlock.ForegroundProperty, mark.GetResourceObservable(brush));
        }
        TextBlock label = new()
        {
            Text = node.Kind == TestTreeNodeKind.Class ? TestTreeNode.SimpleClassName(node.Name) : node.Name,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock duration = new()
        {
            Classes = { StyleClasses.Muted, StyleClasses.Caption },
            Text = node.Duration is { } span && span > TimeSpan.Zero ? FormatDuration(span) : string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock chevron = new()
        {
            Text = node.HasChildren ? node.IsExpanded ? "▾" : "▸" : " ",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, Gaps.Tight, 0),
        };
        StackPanel row = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(node.Depth * Gaps.Indent + Gaps.Tight, 0, 0, 0),
            Children = { chevron, mark, new TextBlock { Width = Gaps.Tight }, label, new TextBlock { Width = Gaps.Normal }, duration },
        };
        return row;
    }

    /// <summary>Attaches the window's links finder to the failure detail: its stack frames and file paths are
    /// found through it, and a click on one raises <see cref="LinkChosen"/> for the window to open through
    /// <c>EditorWindow.OpenConsoleLink</c>. Answers landing off the window's thread re-read the detail.</summary>
    public void AttachLinks(ConsoleLinks finder)
    {
        if (links is { } previous && linksChanged is not null)
        {
            previous.Changed -= linksChanged;
        }
        links = finder;
        detailEditor.Highlighter = finder;
        detailEditor.Links = LinksForDetail;
        linksChanged = (_, _) => UpdateDetail();
        finder.Changed += linksChanged;
        UpdateDetail();
    }

    /// <summary>Shows detail text in the editor, putting the links finder back on it afterwards: a new document
    /// carries new decorations, which would otherwise drop the links the finder gives.</summary>
    private void ShowDetailText(string text)
    {
        detailEditor.Document = new TextDocument(text);
        if (links is not null)
        {
            detailEditor.Highlighter = links;
            detailEditor.Links = LinksForDetail;
        }
    }

    private IReadOnlyList<TextLink> LinksForDetail(TextSnapshot snapshot, int line)
    {
        if (links is null || line < 0 || line >= snapshot.LineCount)
        {
            return [];
        }
        int start = snapshot.GetLine(line).Start;
        return [.. links.In(snapshot.GetLineText(line))
            .Select(found => new TextLink(new TextRange(start + found.Start, found.Length), found.Target))];
    }

    /// <summary>Opens the detail link at a character offset of the detail text, as a click on it would: the link
    /// the editor holds there raises <see cref="LinkChosen"/>; false where none is there.</summary>
    public bool ActivateLinkAt(int offset)
    {
        if (detailEditor.LinkOn(offset) is not { } link)
        {
            return false;
        }
        LinkChosen?.Invoke(this, link.Target);
        return true;
    }

    /// <summary>Opens a detail link target directly, as a click on its frame would.</summary>
    public void OpenLink(object target) => LinkChosen?.Invoke(this, target);

    public void Reset()
    {
        bulk = true;
        try
        {
            Cases.Clear();
        }
        finally
        {
            bulk = false;
        }
        running = false;
        // ProgressLabel (Run Until Failure's "Pass #N…") is deliberately not cleared here: a run resets the
        // window as it starts, and the label naming the pass under way must survive that reset.
        summary.Text = "No tests run yet";
        detailText = string.Empty;
        ShowDetailText(string.Empty);
        diffButton.IsVisible = false;
        Rebuild();
    }

    public void Show(TestRunResult result)
    {
        running = false;
        ProgressLabel = null;
        ReplaceCases(result.Cases);
        if (result.UnreadableSuites.Count > 0)
        {
            // Ahead of the counts, as a failure is: the passes alone would read as a run that passed.
            string unreadable = UnreadableText(result.UnreadableSuites.Count);
            summary.Text = result.Cases.Count == 0 ? unreadable : $"{unreadable}, {CountsText(result.Cases)}";
        }
        else if (result.Cases.Count == 0)
        {
            summary.Text = result.WasCancelled ? "Cancelled" : result.ExitCode == 0 ? "No tests found" : $"Failed (exit {result.ExitCode})";
        }
        else
        {
            summary.Text = CountsText(result.Cases);
        }
        Rebuild();
        JunitCase? firstFailed = result.Cases.FirstOrDefault(c => c.Outcome == TestOutcome.Failed);
        SelectCase(firstFailed ?? result.Cases.FirstOrDefault());
        UpdateDetail();
    }

    /// <summary>Shows the cases of a run still under way, as its suites finish: the header reads "Running…" with
    /// the counts so far (and any <see cref="ProgressLabel"/> ahead of them).</summary>
    public void ShowProgress(IReadOnlyList<JunitCase> cases)
    {
        running = true;
        ReplaceCases(cases);
        summary.Text = cases.Count == 0
            ? ProgressPrefix()
            : $"{ProgressPrefix()} {CountsText(cases)}".TrimEnd();
        Rebuild();
        JunitCase? firstFailed = cases.FirstOrDefault(c => c.Outcome == TestOutcome.Failed);
        if (SelectedCase is null)
        {
            SelectCase(firstFailed ?? cases.FirstOrDefault());
        }
        UpdateDetail();
    }

    private string ProgressPrefix() => ProgressLabel is { Length: > 0 } label ? label : "Running…";

    /// <summary>Run Until Failure's verdict in the header: "Failed on run #3", or the passes completed without a failure.</summary>
    public void ShowRunUntilFailureSummary(int pass, bool failed, bool stopped = false)
    {
        running = false;
        summary.Text = stopped ? $"Stopped on run #{pass}"
            : failed ? $"Failed on run #{pass}"
            : $"Completed {pass} {(pass == 1 ? "pass" : "passes")} without a failure";
    }

    /// <summary>Run Until Failure stopped on a run that built or ran with a non-zero exit code and no failing case
    /// to name: the header names the pass and the exit code.</summary>
    public void ShowRunUntilFailureExitCode(int pass, int exitCode)
    {
        running = false;
        summary.Text = $"Failed on run #{pass} (exit code {exitCode})";
    }

    /// <summary>Run Until Failure stopped on a run some of whose reports could not be read, so whose missing tests
    /// may have failed.</summary>
    public void ShowRunUntilFailureUnreadable(int pass, int reports)
    {
        running = false;
        summary.Text = $"Stopped on run #{pass}: {UnreadableText(reports)}";
    }

    private static string UnreadableText(int reports) => $"{reports} {(reports == 1 ? "report" : "reports")} unreadable";

    /// <summary>Run Until Failure stopped on a run in which no tests ran at all (a compile failure above all):
    /// the header names the pass rather than counting it a pass.</summary>
    public void ShowRunUntilFailureNoTests(int pass)
    {
        running = false;
        summary.Text = $"No tests ran on run #{pass}";
    }

    private void ReplaceCases(IReadOnlyList<JunitCase> cases)
    {
        bulk = true;
        try
        {
            Cases.Clear();
            foreach (JunitCase test in cases)
            {
                Cases.Add(test);
            }
        }
        finally
        {
            bulk = false;
        }
    }

    /// <summary>Opens every row that has rows under it.</summary>
    public void ExpandAll()
    {
        foreach (TestTreeNode node in EveryNode())
        {
            if (node.HasChildren)
            {
                node.IsExpanded = true;
            }
        }
        RefreshVisible();
    }

    /// <summary>Closes every row, leaving the top (module) rows.</summary>
    public void CollapseAll()
    {
        foreach (TestTreeNode node in EveryNode())
        {
            node.IsExpanded = false;
        }
        RefreshVisible();
    }

    /// <summary>The stable identity of a tree row across rebuilds: its kind and the module, class and method it
    /// stands in, with its own name.</summary>
    internal static (TestTreeNodeKind Kind, string Module, string ClassName, string MethodName, string DisplayName) SelectionKeyOf(TestTreeNode node) =>
        (node.Kind, ModuleOf(node), ClassOf(node), MethodOf(node), node.Name);

    /// <summary>Chooses the row showing <paramref name="chosen"/> (its leaf, else its method's row), or clears the choice for null.</summary>
    public void SelectCase(JunitCase? chosen)
    {
        if (chosen is null)
        {
            list.SelectedItem = null;
            UpdateDetail();
            return;
        }
        // Leaf rows first: a group row (module, class, even the base method) carries a representative case, and
        // choosing the first failure must land on the failing method or invocation itself, not its parent.
        TestTreeNode? node = EveryNode().Where(row => row.Children.Count == 0).FirstOrDefault(row => ReferenceEquals(row.Case, chosen))
            ?? EveryNode().FirstOrDefault(row => ReferenceEquals(row.Case, chosen))
            ?? EveryNode().Where(row => row.Children.Count == 0).FirstOrDefault(row => row.Cases.Contains(chosen))
            ?? EveryNode().FirstOrDefault(row => row.Cases.Contains(chosen));
        if (node is not null)
        {
            for (TestTreeNode? above = node.Parent; above is not null; above = above.Parent)
            {
                above.IsExpanded = true;
            }
            RefreshVisible();
            list.SelectedItem = node;
        }
        UpdateDetail();
    }

    /// <summary>Chooses a tree row directly.</summary>
    public void SelectNode(TestTreeNode? node)
    {
        if (node is not null)
        {
            for (TestTreeNode? above = node.Parent; above is not null; above = above.Parent)
            {
                above.IsExpanded = true;
            }
            RefreshVisible();
        }
        list.SelectedItem = node;
        UpdateDetail();
    }

    public void OpenSelected()
    {
        if (SelectedCase is { } chosen)
        {
            CaseChosen?.Invoke(this, chosen);
        }
    }

    private IEnumerable<TestTreeNode> EveryNode()
    {
        Stack<TestTreeNode> pending = new(Enumerable.Reverse(roots));
        while (pending.Count > 0)
        {
            TestTreeNode node = pending.Pop();
            yield return node;
            for (int index = node.Children.Count - 1; index >= 0; index--)
            {
                pending.Push(node.Children[index]);
            }
        }
    }

    private static string ModuleOf(TestTreeNode node)
    {
        for (TestTreeNode? above = node; above is not null; above = above.Parent)
        {
            if (above.Kind == TestTreeNodeKind.Module)
            {
                return above.Name;
            }
        }
        return string.Empty;
    }

    private static string ClassOf(TestTreeNode node)
    {
        for (TestTreeNode? above = node; above is not null; above = above.Parent)
        {
            if (above.Kind == TestTreeNodeKind.Class)
            {
                return above.Name;
            }
        }
        return string.Empty;
    }

    /// <summary>What a build of the opened folder is called, null for its own: said beside a module's name where two builds have it.</summary>
    internal Func<JvmOwnerKey?, string>? OwnerCalled { get; set; }

    private void Rebuild()
    {
        JunitCase? chosen = SelectedCase;
        (TestTreeNodeKind Kind, string Module, string ClassName, string MethodName, string DisplayName)? selectedKey =
            SelectedNode is { } selected ? SelectionKeyOf(selected) : null;

        string filter = Filter.Text ?? string.Empty;
        shownCases.Clear();
        foreach (JunitCase test in Cases)
        {
            if (test.Outcome == TestOutcome.Passed && !ShowPassed)
            {
                continue;
            }
            if (test.Outcome == TestOutcome.Skipped && !ShowIgnored)
            {
                continue;
            }
            string words = $"{test.Module} {test.ClassName}.{test.DisplayName} {test.Outcome}";
            if (!FilteredRows<JunitCase>.Matches(words, filter))
            {
                continue;
            }
            shownCases.Add(test);
        }

        roots.Clear();
        IGrouping<(JvmOwnerKey? Owner, string Module), JunitCase>[] ofModules = [.. shownCases.GroupBy(test => (test.Owner, Module: test.Module ?? string.Empty))];
        foreach (IGrouping<(JvmOwnerKey? Owner, string Module), JunitCase> moduleGroup in ofModules)
        {
            string moduleName = moduleGroup.Key.Module.Length == 0 ? "Tests" : moduleGroup.Key.Module;
            // Two builds may each have a module of the name.
            if (ofModules.Count(other => other.Key.Module == moduleGroup.Key.Module) > 1 && OwnerCalled is { } called)
            {
                moduleName = $"{moduleName} ({called(moduleGroup.Key.Owner)})";
            }
            TestTreeNode module = new(TestTreeNodeKind.Module, moduleName, null, [.. moduleGroup], FirstOf(moduleGroup));
            module.Case = FirstOf(moduleGroup);
            if (running)
            {
                module.IsRunning = running;
            }
            ApplyExpanded(module, moduleName, className: string.Empty, methodName: string.Empty);
            roots.Add(module);
            // A class that several source sets of the module have ran once in each, and is a row for each.
            HashSet<string> inSeveral = [.. moduleGroup.Where(test => !string.IsNullOrEmpty(test.SourceSet)).Select(test => (test.ClassName, test.SourceSet)).Distinct()
                .GroupBy(one => one.ClassName, StringComparer.Ordinal).Where(sets => sets.Count() > 1).Select(sets => sets.Key)];
            foreach (IGrouping<string, JunitCase> classGroup in moduleGroup.GroupBy(test => inSeveral.Contains(test.ClassName) && !string.IsNullOrEmpty(test.SourceSet)
                ? $"{test.ClassName} ({test.SourceSet})" : test.ClassName, StringComparer.Ordinal))
            {
                TestTreeNode klass = new(TestTreeNodeKind.Class, classGroup.Key, module, [.. classGroup], FirstOf(classGroup));
                ApplyExpanded(klass, moduleName, classGroup.Key, string.Empty);
                module.Children.Add(klass);
                foreach (IGrouping<string, JunitCase> methodGroup in classGroup.GroupBy(test => test.BaseMethodName, StringComparer.Ordinal))
                {
                    List<JunitCase> methodCases = [.. methodGroup];
                    bool nested = methodCases.Count > 1
                        || methodCases.Any(test => !string.Equals(test.DisplayName, test.BaseMethodName, StringComparison.Ordinal)
                            && (test.DisplayName.Contains('[') || test.DisplayName.Contains('(')));
                    TestTreeNode method = new(TestTreeNodeKind.Method, methodGroup.Key, klass, methodCases, FirstOf(methodCases));
                    ApplyExpanded(method, moduleName, classGroup.Key, methodGroup.Key);
                    klass.Children.Add(method);
                    if (nested)
                    {
                        foreach (JunitCase invocation in methodCases)
                        {
                            TestTreeNode row = new(TestTreeNodeKind.Invocation, invocation.DisplayName, method, [invocation], invocation);
                            method.Children.Add(row);
                        }
                        method.Case = FirstOf(methodCases);
                    }
                }
            }
        }
        if (running)
        {
            foreach (TestTreeNode node in EveryNode())
            {
                node.IsRunning = node.Kind is TestTreeNodeKind.Module or TestTreeNodeKind.Class;
            }
        }
        RefreshVisible();

        // The user's selection survives a rebuild (progress updates replace every case object) by the row's
        // stable key; the previous case reference is only a fallback.
        TestTreeNode? restored = selectedKey is { } key
            ? EveryNode().FirstOrDefault(row => SelectionKeyOf(row) == key)
            : null;
        if (restored is not null)
        {
            for (TestTreeNode? above = restored.Parent; above is not null; above = above.Parent)
            {
                above.IsExpanded = true;
            }
            RefreshVisible();
            list.SelectedItem = restored;
        }
        else if (chosen is not null)
        {
            TestTreeNode? node = EveryNode().Where(row => row.Children.Count == 0).FirstOrDefault(row => ReferenceEquals(row.Case, chosen))
                ?? EveryNode().FirstOrDefault(row => ReferenceEquals(row.Case, chosen))
                ?? EveryNode().FirstOrDefault(row => row.Cases.Contains(chosen));
            if (node is not null && TreeNodes.Contains(node))
            {
                list.SelectedItem = node;
            }
        }
        UpdateDetail();
    }

    private void ApplyExpanded(TestTreeNode node, string module, string className, string methodName)
    {
        string key = node.ExpandKey(module, className, methodName);
        if (expandedByKey.TryGetValue(key, out bool expanded))
        {
            node.IsExpanded = expanded;
        }
        else
        {
            expandedByKey[key] = node.IsExpanded;
        }
    }

    private void RefreshVisible()
    {
        foreach (TestTreeNode node in EveryNode())
        {
            expandedByKey[node.ExpandKey(ModuleOf(node), ClassOf(node), MethodOf(node))] = node.IsExpanded;
        }
        TreeNodes.Clear();
        foreach (TestTreeNode root in roots)
        {
            AddVisible(root);
        }
    }

    private static string MethodOf(TestTreeNode node)
    {
        for (TestTreeNode? above = node; above is not null; above = above.Parent)
        {
            if (above.Kind == TestTreeNodeKind.Method)
            {
                return above.Name;
            }
        }
        return string.Empty;
    }

    private void AddVisible(TestTreeNode node)
    {
        TreeNodes.Add(node);
        if (node.IsExpanded)
        {
            foreach (TestTreeNode child in node.Children)
            {
                AddVisible(child);
            }
        }
    }

    private static JunitCase? FirstOf(IEnumerable<JunitCase> cases)
    {
        List<JunitCase> list = [.. cases];
        return list.FirstOrDefault(c => c.Outcome == TestOutcome.Failed) ?? list.FirstOrDefault();
    }

    private void UpdateDetail()
    {
        // Keep the expansion map in step with rows opened or closed by hand.
        foreach (TestTreeNode node in EveryNode())
        {
            expandedByKey[node.ExpandKey(ModuleOf(node), ClassOf(node), MethodOf(node))] = node.IsExpanded;
        }
        JunitCase? chosen = SelectedCase;
        diffButton.IsVisible = chosen is { Expected: not null, Actual: not null };
        if (chosen is null)
        {
            detailText = string.Empty;
            ShowDetailText(string.Empty);
            detailEditor.IsVisible = false;
            return;
        }
        detailEditor.IsVisible = true;
        string location = chosen.SourcePath is { Length: > 0 } path
            ? chosen.Line is int line ? $"{path}:{line}\n\n" : $"{path}\n\n"
            : string.Empty;
        string expectedActual = chosen.Expected is { } expected && chosen.Actual is { } actual
            ? $"Expected: {expected}\nActual: {actual}\n\n"
            : string.Empty;
        string body = string.IsNullOrWhiteSpace(chosen.Detail)
            ? $"{chosen.Outcome}: {chosen.ClassName}.{chosen.DisplayName}"
            : chosen.Detail;
        detailText = location + expectedActual + body;
        ShowDetailText(detailText);
    }

    internal static string CountsText(IReadOnlyList<JunitCase> cases)
    {
        int passed = cases.Count(c => c.Outcome == TestOutcome.Passed);
        int failed = cases.Count(c => c.Outcome == TestOutcome.Failed);
        int skipped = cases.Count(c => c.Outcome == TestOutcome.Skipped);
        List<string> parts = [];
        if (failed > 0) parts.Add($"{failed} failed");
        if (passed > 0) parts.Add($"{passed} passed");
        if (skipped > 0) parts.Add($"{skipped} skipped");
        string counts = string.Join(", ", parts);
        TimeSpan? total = null;
        foreach (JunitCase test in cases)
        {
            if (test.Duration is { } duration)
            {
                total = (total ?? TimeSpan.Zero) + duration;
            }
        }
        return total is { } span && span > TimeSpan.Zero
            ? counts.Length == 0 ? FormatDuration(span) : $"{counts} · {FormatDuration(span)}"
            : counts;
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 1)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} ms", Math.Max(0, (int)Math.Round(duration.TotalMilliseconds)));
        }
        if (duration.TotalMinutes < 1)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} s", duration.TotalSeconds);
        }
        return string.Format(CultureInfo.InvariantCulture, "{0} m {1} s", (int)duration.TotalMinutes, duration.Seconds);
    }
}
