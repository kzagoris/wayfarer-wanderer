using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>The Find tool window: keeps Find in Files results when Settings keeps them in the Find window, so each match
/// can be visited without running the search again.</summary>
public sealed class FindToolWindow : UserControl
{
    private readonly TextBlock summary = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
    private string? workspaceRoot;
    private IReadOnlyList<SearchMatch> matches = [];

    public FindToolWindow()
    {
        summary.Text = "No search results yet.";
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

    public event EventHandler<SearchMatch>? MatchChosen;

    public IReadOnlyList<SearchMatch> Matches => matches;

    public string Summary => summary.Text ?? string.Empty;

    public void Show(string query, FilesFound found, string? root)
    {
        workspaceRoot = root;
        matches = found.Matches;
        summary.Text = found.Matches.Count == 0
            ? $"No matches for '{query}'"
            : $"{FilesFound.Said(found.Matches)} for '{query}'";
        list.ItemsSource = found.Matches.Select(m => new Row(m, FileIndex.Shown(m.Path, workspaceRoot))).ToArray();
        if (found.Matches.Count > 0)
        {
            list.SelectedIndex = 0;
        }
    }

    public void ShowUsages(string title, IReadOnlyList<SearchMatch> usages, string? root)
    {
        workspaceRoot = root;
        matches = usages;
        summary.Text = usages.Count == 0
            ? $"No usages found for {title}"
            : $"{FilesFound.Said(usages)} for {title}";
        list.ItemsSource = usages.Select(m => new Row(m, FileIndex.Shown(m.Path, workspaceRoot))).ToArray();
        if (usages.Count > 0)
        {
            list.SelectedIndex = 0;
        }
    }

    public void Reset()
    {
        matches = [];
        summary.Text = "No search results yet.";
        list.ItemsSource = Array.Empty<Row>();
    }

    public void OpenSelected()
    {
        if (list.SelectedItem is Row row)
        {
            MatchChosen?.Invoke(this, row.Match);
        }
    }

    private sealed record Row(SearchMatch Match, string RelativePath)
    {
        public override string ToString() => $"{RelativePath}:{Match.Line + 1}:{Match.Column + 1}  {Match.LineText.Trim()}";
    }
}
