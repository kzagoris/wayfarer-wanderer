using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Problems tool window: lists live Java and Kotlin language-server diagnostics across the workspace, ordered
/// by severity and location, with click/Enter navigation to the offending line, narrowed by its filter.</summary>
public sealed class ProblemsToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
    private IReadOnlyList<JvmDiagnostic> items = [];
    private readonly FilteredRows<Row> rows = new(row => row.ToString());

    /// <summary>The filter over the list, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter problems");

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

        Border header = FilterBar.Of(summary, Filter);
        rows.Over(Filter, list, OpenSelected);
        Content = new DockPanel { Children = { header, list } };
    }

    public event EventHandler<JvmDiagnostic>? ProblemChosen;

    public IReadOnlyList<JvmDiagnostic> Items => items;

    public (int Errors, int Warnings) Counts { get; private set; }

    public string Summary => summary.Text ?? string.Empty;

    /// <summary>The problems the filter lets through, as the list shows them.</summary>
    public IEnumerable<JvmDiagnostic> Shown => rows.Shown.Select(r => r.Diagnostic);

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
        rows.Use(ordered.Select(d => new Row(d, FileIndex.Shown(d.Path, workspaceRoot))));
    }

    public void Reset() => Update([], null);

    public void OpenSelected()
    {
        if (list.SelectedItem is Row row)
        {
            ProblemChosen?.Invoke(this, row.Diagnostic);
        }
    }

    /// <summary>Chooses a problem in the list (Next and Previous Occurrence step here): its row, where the filter
    /// lets it through.</summary>
    public void Choose(JvmDiagnostic diagnostic)
    {
        int at = rows.Shown.Select(r => r.Diagnostic).ToList().IndexOf(diagnostic);
        if (at >= 0)
        {
            list.SelectedIndex = at;
            list.ScrollIntoView(rows.Shown[at]);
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
