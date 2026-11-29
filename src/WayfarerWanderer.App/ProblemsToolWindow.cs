using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Problems tool window: lists live Java and Kotlin language-server diagnostics across the workspace, ordered
/// by severity and location, with click/Enter navigation to the offending line.</summary>
public sealed class ProblemsToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
    private IReadOnlyList<JvmDiagnostic> items = [];

    public ProblemsToolWindow()
    {
        summary.Text = "No problems";
        list.DoubleTapped += (_, _) => OpenSelected();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };

        Border header = new()
        {
            Padding = new Thickness(Gaps.Normal, Gaps.Tight),
            BorderThickness = Hairlines.Below,
            Child = summary,
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable(TokenKeys.Divider));
        DockPanel.SetDock(header, Dock.Top);
        Content = new DockPanel { Children = { header, list } };
    }

    public event EventHandler<JvmDiagnostic>? ProblemChosen;

    public IReadOnlyList<JvmDiagnostic> Items => items;

    public (int Errors, int Warnings) Counts { get; private set; }

    public string Summary => summary.Text ?? string.Empty;

    public void Update(IEnumerable<JvmDiagnostic> diagnostics, string? workspaceRoot)
    {
        List<JvmDiagnostic> ordered =
        [
            .. diagnostics
                .OrderBy(d => d.Severity)
                .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.StartLine)
                .ThenBy(d => d.StartColumn),
        ];
        items = ordered;
        int errors = ordered.Count(d => d.Severity == JvmDiagnosticSeverity.Error);
        int warnings = ordered.Count(d => d.Severity == JvmDiagnosticSeverity.Warning);
        Counts = (errors, warnings);
        summary.Text = FormatCounts(errors, warnings, ordered.Count);
        list.ItemsSource = ordered.Select(d => new Row(d, FileIndex.Shown(d.Path, workspaceRoot))).ToArray();
    }

    public void Reset() => Update([], null);

    public void OpenSelected()
    {
        if (list.SelectedItem is Row row)
        {
            ProblemChosen?.Invoke(this, row.Diagnostic);
        }
    }

    public static string FormatCounts(int errors, int warnings, int total)
    {
        if (total == 0)
        {
            return "No problems";
        }
        List<string> parts = [];
        if (errors > 0) parts.Add(errors == 1 ? "1 error" : $"{errors} errors");
        if (warnings > 0) parts.Add(warnings == 1 ? "1 warning" : $"{warnings} warnings");
        int other = total - errors - warnings;
        if (other > 0) parts.Add(other == 1 ? "1 info" : $"{other} infos");
        return string.Join(", ", parts);
    }

    private sealed record Row(JvmDiagnostic Diagnostic, string RelativePath)
    {
        public override string ToString()
        {
            string kind = Diagnostic.Severity switch
            {
                JvmDiagnosticSeverity.Error => "Error",
                JvmDiagnosticSeverity.Warning => "Warning",
                JvmDiagnosticSeverity.Information => "Info",
                _ => "Hint",
            };
            string code = string.IsNullOrEmpty(Diagnostic.Code) ? string.Empty : $" [{Diagnostic.Code}]";
            return $"{kind}  {RelativePath}:{Diagnostic.StartLine + 1}:{Diagnostic.StartColumn + 1}{code}  {Diagnostic.Message}";
        }
    }
}
