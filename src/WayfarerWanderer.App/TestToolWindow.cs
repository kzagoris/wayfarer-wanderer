using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Tests tool window: displays JUnit outcomes (passed, failed, skipped), summary counts, failure details,
/// and click/Enter navigation to the failing test's source line, narrowed by its filter.</summary>
public sealed class TestToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list;
    private readonly TextBox detail = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        BorderThickness = new Thickness(0),
        IsVisible = false,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Test output",
    };

    public ObservableCollection<JunitCase> Cases { get; } = [];

    private readonly FilteredRows<JunitCase> rows = new(test => $"{test.ClassName}.{test.DisplayName} {test.Outcome}");

    /// <summary>The filter over the tests, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter tests");

    /// <summary>The tests the filter lets through, as the list shows them.</summary>
    public IReadOnlyList<JunitCase> Shown => rows.Shown;

    public event EventHandler<JunitCase>? CaseChosen;

    public string Summary => summary.Text ?? string.Empty;

    public string SelectedDetail => detail.Text ?? string.Empty;

    public TestToolWindow()
    {
        summary.Text = "No tests run yet";
        // A test's output and details at the consoles' size, as the Run window shows a program's.
        ConsoleText.FollowSize(detail, TextBox.FontSizeProperty);
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Test results",
            ItemTemplate = new FuncDataTemplate<JunitCase>((item, _) =>
            {
                if (item is null) return new TextBlock();
                string mark = item.Outcome switch
                {
                    TestOutcome.Passed => "✓",
                    TestOutcome.Failed => "×",
                    _ => "–",
                };
                string label = string.IsNullOrWhiteSpace(item.ClassName)
                    ? item.DisplayName
                    : $"{item.ClassName}.{item.DisplayName}";
                return new TextBlock
                {
                    Text = $"{mark}  {label}",
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                };
            }),
        };
        list.SelectionChanged += (_, _) => UpdateDetail();
        list.DoubleTapped += (_, _) => OpenSelected();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };

        Border header = FilterBar.Of(summary, Filter);
        rows.Follow(Cases);
        rows.Over(Filter, list, OpenSelected);

        Grid body = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
        };
        Grid.SetColumn(list, 0);
        Border detailFrame = new()
        {
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(Gaps.Normal, Gaps.Tight),
            Child = detail,
        };
        detailFrame.Bind(Border.BorderBrushProperty, detailFrame.GetResourceObservable(TokenKeys.Divider));
        Grid.SetColumn(detailFrame, 1);
        body.Children.Add(list);
        body.Children.Add(detailFrame);

        Content = new DockPanel { Children = { header, body } };
    }

    public void Reset()
    {
        Cases.Clear();
        summary.Text = "No tests run yet";
        detail.Text = string.Empty;
        detail.IsVisible = false;
    }

    public void Show(TestRunResult result)
    {
        Cases.Clear();
        foreach (JunitCase test in result.Cases)
        {
            Cases.Add(test);
        }
        int passed = result.Cases.Count(c => c.Outcome == TestOutcome.Passed);
        int failed = result.Cases.Count(c => c.Outcome == TestOutcome.Failed);
        int skipped = result.Cases.Count(c => c.Outcome == TestOutcome.Skipped);
        if (result.Cases.Count == 0)
        {
            summary.Text = result.WasCancelled ? "Cancelled" : result.ExitCode == 0 ? "No tests found" : $"Failed (exit {result.ExitCode})";
        }
        else
        {
            List<string> parts = [];
            if (failed > 0) parts.Add($"{failed} failed");
            if (passed > 0) parts.Add($"{passed} passed");
            if (skipped > 0) parts.Add($"{skipped} skipped");
            summary.Text = string.Join(", ", parts);
        }
        JunitCase? firstFailed = result.Cases.FirstOrDefault(c => c.Outcome == TestOutcome.Failed);
        list.SelectedItem = firstFailed ?? result.Cases.FirstOrDefault();
        UpdateDetail();
    }

    public void OpenSelected()
    {
        if (list.SelectedItem is JunitCase chosen)
        {
            CaseChosen?.Invoke(this, chosen);
        }
    }

    private void UpdateDetail()
    {
        if (list.SelectedItem is not JunitCase chosen)
        {
            detail.Text = string.Empty;
            detail.IsVisible = false;
            return;
        }
        string location = chosen.SourcePath is { Length: > 0 } path
            ? chosen.Line is int line ? $"{path}:{line}\n\n" : $"{path}\n\n"
            : string.Empty;
        string body = string.IsNullOrWhiteSpace(chosen.Detail)
            ? $"{chosen.Outcome}: {chosen.ClassName}.{chosen.DisplayName}"
            : chosen.Detail;
        detail.Text = location + body;
        detail.IsVisible = true;
    }
}
