// Taken from Passenger c18f4e38e src/Passenger.App/ToolWindows/ProblemsModel.cs and ProblemsView.cs, MIT
// (notices/Passenger/LICENSE): the groups' opening and closing (chevrons, the tree's keys, Expand All and Collapse All,
// the filter opening the groups it matches) and the rows' look. The list is Wayfarer's own: one list of the language
// servers' problems by file, no tabs, projects, severity toggles or links.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A row of Problems: a file with how many problems it lists, or one of its problems under it.</summary>
public abstract class ProblemRow : Observable, ITreeRow
{
    public abstract int Depth { get; }

    public abstract bool Expands { get; }

    public abstract bool IsExpanded { get; }
}

/// <summary>A file's row in Problems: its name, the folder it is in and how many of its problems the filter lets through,
/// which it says open or closed.</summary>
public sealed class ProblemFileRow(string path) : ProblemRow
{
    private bool opened = true;

    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileName(path);

    /// <summary>The file's folder from the top of the folder open, empty for one right in it.</summary>
    public string Folder { get; private set; } = string.Empty;

    public int Count { get; private set; }

    public override int Depth => 0;

    public override bool Expands => true;

    public override bool IsExpanded => opened;

    /// <summary>Takes what the list made again says of the file, as the row stays in its place.</summary>
    internal void Retell(string folder, int count, bool open)
    {
        if (folder == Folder && count == Count && open == opened)
        {
            return;
        }
        (Folder, Count, opened) = (folder, count, open);
        // Every property: the row shows them together.
        Raise(string.Empty);
    }
}

/// <summary>A problem's row under its file's. A problem an edit moved keeps its row, chosen if it was.</summary>
public sealed class ProblemItemRow(JvmDiagnostic diagnostic) : ProblemRow
{
    public JvmDiagnostic Diagnostic { get; private set; } = diagnostic;

    public override int Depth => 1;

    public override bool Expands => false;

    public override bool IsExpanded => false;

    /// <summary>Takes the same problem as the server told it last, in another place perhaps.</summary>
    internal void Become(JvmDiagnostic now)
    {
        bool same = Diagnostic == now;
        Diagnostic = now;
        if (!same)
        {
            Raise(nameof(Diagnostic));
        }
    }
}

/// <summary>The Problems tool window: the live Java and Kotlin language-server diagnostics across the workspace under their
/// files, those with errors first, each file's by severity and place. A file's row opens and closes as every tree's rows do
/// (its chevron, Right and Left, Enter and a double click), still saying how many problems it holds, and stays as it was
/// left as the problems change; a double click or Enter on a problem goes to it. The filter narrows the list to the
/// problems holding each word typed and opens the files holding them, closing those again once it is cleared.</summary>
public sealed class ProblemsToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TreeRows<ProblemRow> rows = [];
    private readonly TreeList list;
    private IReadOnlyList<JvmDiagnostic> items = [];
    private IReadOnlyList<JvmDiagnostic> shown = [];
    private string? root;

    /// <summary>Each listed file's row and its problems' rows, closed or open, kept as the list is made again.</summary>
    private Dictionary<string, (ProblemFileRow File, List<ProblemItemRow> Problems)> files = new(PathNames.Comparer);

    /// <summary>The files closed: closed through every change of the list while the window lasts.</summary>
    private readonly HashSet<string> closed = new(PathNames.Comparer);

    /// <summary>The files closed as the filter was first set, closed again (and only they) once it is cleared.</summary>
    private HashSet<string>? closedBefore;

    private string filter = string.Empty;

    /// <summary>The filter over the list, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter problems");

    /// <summary>Refresh, asking for <see cref="AppActions.RefreshProblems"/>, its ring turning while problems are checked again.</summary>
    public Button Refresh { get; }

    public ProblemsToolWindow()
    {
        summary.Text = "No problems";
        Refresh = ToolButtons.Of(AppActions.RefreshProblems, IconKeys.Rerun, "Refresh Problems", action => ActionRequested?.Invoke(this, action));
        list = new TreeList { Classes = { StyleClasses.Tree }, ItemsSource = rows };
        ReusedRows.Use(list, Row);
        TreeKeys.Attach<ProblemRow>(list, Toggle, row =>
        {
            if (row is not ProblemItemRow problem)
            {
                return false;
            }
            ProblemChosen?.Invoke(this, problem.Diagnostic);
            return true;
        });
        Filter.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Narrow((Filter.Text ?? string.Empty).Trim());
            }
        };
        ListFilter.Over(Filter, list, () => rows.FirstOrDefault(r => r is ProblemItemRow), OpenSelected);
        Content = new DockPanel { Children = { FilterBar.Of(summary, Filter, Refresh), list } };
    }

    /// <summary>A button of the view asked for one of the window's actions.</summary>
    public event EventHandler<string>? ActionRequested;

    public event EventHandler<JvmDiagnostic>? ProblemChosen;

    public IReadOnlyList<JvmDiagnostic> Items => items;

    public (int Errors, int Warnings) Counts { get; private set; }

    public string Summary => summary.Text ?? string.Empty;

    /// <summary>The problems the filter lets through, in the list's order, those under a closed file's row too.</summary>
    public IEnumerable<JvmDiagnostic> Shown => shown;

    /// <summary>The rows listed: each file's, and under each open one its problems'.</summary>
    public IReadOnlyList<ProblemRow> Rows => rows;

    public void Update(IEnumerable<JvmDiagnostic> diagnostics, string? workspaceRoot)
    {
        root = workspaceRoot;
        items =
        [
            .. diagnostics
                .GroupBy(d => d.Path, PathNames.Comparer)
                .OrderBy(file => file.Min(d => d.Severity))
                .ThenBy(file => file.Key, StringComparer.OrdinalIgnoreCase)
                .SelectMany(file => file.OrderBy(d => d.Severity).ThenBy(d => d.StartLine).ThenBy(d => d.StartColumn)),
        ];
        int errors = items.Count(d => d.Severity == JvmDiagnosticSeverity.Error);
        int warnings = items.Count(d => d.Severity == JvmDiagnosticSeverity.Warning);
        Counts = (errors, warnings);
        summary.Text = FormatCounts(errors, warnings, items.Count);
        RefreshRows();
    }

    public void Reset() => Update([], null);

    /// <summary>What Enter does on the row chosen: goes to a problem, opens or closes a file's row.</summary>
    public void OpenSelected()
    {
        switch (list.SelectedItem)
        {
            case ProblemItemRow problem:
                ProblemChosen?.Invoke(this, problem.Diagnostic);
                break;
            case ProblemFileRow file:
                Toggle(file);
                list.Retell();
                break;
        }
    }

    /// <summary>Chooses a problem in the list (Next and Previous Occurrence step here), its file's row opened for it: its
    /// row, where the filter lets it through.</summary>
    public void Choose(JvmDiagnostic diagnostic)
    {
        if (closed.Remove(diagnostic.Path))
        {
            RefreshRows();
        }
        if (files.TryGetValue(diagnostic.Path, out var file) && file.Problems.Find(r => r.Diagnostic == diagnostic) is { } row)
        {
            list.SelectedItem = row;
            list.ScrollIntoView(row);
        }
    }

    /// <summary>Opens every file's row, as the header's Expand All asks.</summary>
    public void ExpandAll()
    {
        closed.Clear();
        RefreshRows();
    }

    /// <summary>Closes every file's row, as the header's Collapse All asks, a problem chosen under one giving its choice to
    /// it.</summary>
    public void CollapseAll()
    {
        closed.UnionWith(items.Select(d => d.Path));
        RefreshRows();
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

    /// <summary>Opens or closes a file's row, which stays so as the list changes.</summary>
    private void Toggle(ProblemRow row)
    {
        if (row is not ProblemFileRow file)
        {
            return;
        }
        if (!closed.Add(file.Path))
        {
            closed.Remove(file.Path);
        }
        RefreshRows();
    }

    /// <summary>The filter's text taken: it opens the closed files holding a problem it matches, and once cleared closes
    /// again those closed before it was set, as the Explorer's filter does with folders.</summary>
    private void Narrow(string text)
    {
        if (text == filter)
        {
            return;
        }
        filter = text;
        if (text.Length == 0)
        {
            if (closedBefore is { } before)
            {
                closed.Clear();
                closed.UnionWith(before);
                closedBefore = null;
            }
        }
        else
        {
            closedBefore ??= new HashSet<string>(closed, PathNames.Comparer);
            closed.ExceptWith(items.Where(Passes).Select(d => d.Path));
        }
        RefreshRows();
    }

    private bool Passes(JvmDiagnostic problem) => filter.Length == 0 || FilteredRows<JvmDiagnostic>.Matches(WordsOf(problem), filter);

    /// <summary>The words of a problem the filter looks in: its kind, its file from the top of the folder open, its place,
    /// its code and its message.</summary>
    private string WordsOf(JvmDiagnostic problem)
    {
        string kind = problem.Severity switch
        {
            JvmDiagnosticSeverity.Error => "Error",
            JvmDiagnosticSeverity.Warning => "Warning",
            JvmDiagnosticSeverity.Information => "Info",
            _ => "Hint",
        };
        return $"{kind} {FileIndex.Shown(problem.Path, root)}:{PlaceOf(problem)} {problem.Message}";
    }

    /// <summary>Where a problem is in its file, counted from 1, and its code where it has one.</summary>
    private static string PlaceOf(JvmDiagnostic problem) =>
        $"{problem.StartLine + 1}:{problem.StartColumn + 1}{(string.IsNullOrEmpty(problem.Code) ? string.Empty : $" [{problem.Code}]")}";

    /// <summary>The rows made again from the problems, the filter and the files closed: the rows of files and problems
    /// listed before are kept, so the row chosen stays chosen while it is listed; under a file closed, it gives its choice
    /// to the file's row.</summary>
    private void RefreshRows()
    {
        ProblemRow? chosen = list.SelectedItem as ProblemRow;
        shown = filter.Length == 0 ? items : [.. items.Where(Passes)];
        Dictionary<string, (ProblemFileRow File, List<ProblemItemRow> Problems)> made = new(PathNames.Comparer);
        List<ProblemRow> wanted = [];
        // The problems are in their files' order already, each file's together.
        for (int at = 0; at < shown.Count;)
        {
            string path = shown[at].Path;
            int end = at;
            while (end < shown.Count && PathNames.Same(shown[end].Path, path))
            {
                end++;
            }
            JvmDiagnostic[] problems = [.. shown.Skip(at).Take(end - at)];
            at = end;
            bool known = files.TryGetValue(path, out var before);
            ProblemFileRow file = known ? before.File : new ProblemFileRow(path);
            bool open = !closed.Contains(path);
            file.Retell(Path.GetDirectoryName(FileIndex.Shown(path, root)) ?? string.Empty, problems.Length, open);
            List<ProblemItemRow> under = Kept(problems, known ? before.Problems : []);
            made[path] = (file, under);
            wanted.Add(file);
            if (open)
            {
                wanted.AddRange(under);
            }
        }
        files = made;
        rows.Show(wanted);
        ProblemRow? choice = chosen switch
        {
            ProblemItemRow problem when files.TryGetValue(problem.Diagnostic.Path, out var its) && its.Problems.Contains(problem) =>
                its.File.IsExpanded ? problem : its.File,
            ProblemFileRow file when files.TryGetValue(file.Path, out var its) && its.File == file => file,
            _ => null,
        };
        if (choice is not null && !ReferenceEquals(list.SelectedItem, choice))
        {
            list.SelectedItem = choice;
        }
    }

    /// <summary>A file's problems' rows: the row a problem had, the same problem moved by an edit keeping its own, else a new
    /// one.</summary>
    private static List<ProblemItemRow> Kept(JvmDiagnostic[] problems, List<ProblemItemRow> before)
    {
        ProblemItemRow?[] rows = new ProblemItemRow?[problems.Length];
        List<ProblemItemRow> left = [.. before];
        // Those where they were first, so of two alike the one that stayed keeps its row.
        Take((row, problem) => row.Diagnostic.StartLine == problem.StartLine && row.Diagnostic == problem);
        Take((row, problem) => row.Diagnostic.Severity == problem.Severity && row.Diagnostic.Code == problem.Code && row.Diagnostic.Message == problem.Message);
        return [.. rows.Select((row, i) => row ?? new ProblemItemRow(problems[i]))];

        void Take(Func<ProblemItemRow, JvmDiagnostic, bool> same)
        {
            for (int i = 0; i < problems.Length && left.Count > 0; i++)
            {
                if (rows[i] is null && left.FindIndex(row => same(row, problems[i])) is int found and >= 0)
                {
                    rows[i] = left[found];
                    left.RemoveAt(found);
                    rows[i]!.Become(problems[i]);
                }
            }
        }
    }

    /// <summary>A row for whichever file or problem the list hands its container: a file's chevron, name, folder and count; a
    /// problem's mark in its severity's colour, its message's first line (all of it on hover) and where it is. A problem
    /// keeps the chevron's column, so it stands under its file's name.</summary>
    private Control Row()
    {
        RowExpander chevron = RowExpander.Of<ProblemRow>(Toggle);
        RowIcon icon = new() { Margin = new Thickness(0, 0, Gaps.Normal, 0) };
        TextBlock text = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock detail = new()
        {
            Classes = { StyleClasses.Muted, StyleClasses.Caption },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gaps.Normal, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // Transparent so the pointer anywhere along the row meets its tip.
        ShrinkingRow panel = new() { Height = ListRow.Height, Background = Brushes.Transparent, Children = { chevron, icon, text, detail } };
        return panel.Showing<ProblemRow>(row =>
        {
            panel.Margin = new Thickness(row.Depth * Gaps.Indent, 0, 0, 0);
            chevron.Expands = row.Expands;
            chevron.IsOpen = row.IsExpanded;
            text.Classes.Set(StyleClasses.Strong, row is ProblemFileRow);
            icon.IsVisible = row is ProblemItemRow;
            switch (row)
            {
                case ProblemFileRow file:
                    text.Text = file.Name;
                    text.MaxWidth = double.PositiveInfinity;
                    string count = file.Count == 1 ? "1 problem" : $"{file.Count} problems";
                    detail.Text = file.Folder.Length > 0 ? $"{file.Folder}  {count}" : count;
                    ToolTip.SetTip(panel, null);
                    break;
                case ProblemItemRow { Diagnostic: var problem }:
                    (icon.DataKey, icon.ForegroundKey) = problem.Severity switch
                    {
                        JvmDiagnosticSeverity.Error => (IconKeys.Error, TokenKeys.Error),
                        JvmDiagnosticSeverity.Warning => (IconKeys.Problems, TokenKeys.Warning),
                        _ => (IconKeys.Info, TokenKeys.Editor_Info),
                    };
                    text.Text = problem.Message.Split('\n', 2)[0].TrimEnd('\r');
                    text.MaxWidth = 900;
                    detail.Text = PlaceOf(problem);
                    ToolTip.SetTip(panel, problem.Message);
                    break;
            }
        });
    }
}
