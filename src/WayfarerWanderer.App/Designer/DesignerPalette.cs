using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;
using Path = Avalonia.Controls.Shapes.Path;

namespace WayfarerWanderer.App.Designer;

/// <summary>What a designer's palette lists: an entry's name, the group it is listed under, and its icon (path data in
/// a 16 × 16 box, drawn as a stroke).</summary>
public interface IDesignerPaletteEntry
{
    string Name { get; }

    string Group { get; }

    string Icon { get; }
}

/// <summary>A designer's palette (FXML's, the Swing forms'): the entries a view is built from, one to a row under their
/// group's heading, which folds the group away. One column keeps every entry in its place and its name whole however
/// wide the side is. Each is dragged onto the canvas or the component tree, and where the designer takes them so, clicked
/// (or pressed with the keys) to go in after what is chosen. The filter over them keeps the entries whose names hold what
/// is typed, in their order, every group open while it does; Enter adds the first (where a click adds), Escape empties it.</summary>
public class DesignerPalette<TEntry> : DockPanel
    where TEntry : class, IDesignerPaletteEntry
{
    private const double RowHeight = 24;

    private readonly Dictionary<string, Button> buttons = [];
    private readonly Dictionary<string, Button> headings = [];
    private readonly List<Group> groups = [];
    private readonly TextBlock nothing = new()
    {
        Text = "Nothing matches.",
        Classes = { StyleClasses.Muted },
        Margin = new Thickness(Gaps.Small, Gaps.Small),
        IsVisible = false,
    };

    /// <param name="entries">The entries, in their groups' order.</param>
    /// <param name="chosen">What a click adds an entry after, in words (<c>the chosen element</c>); null where entries go in
    /// by a drag alone, a click and Enter adding nothing.</param>
    public DesignerPalette(IReadOnlyList<TEntry> entries, string? chosen)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ClickAdds = chosen is not null;
        Children.Add(DesignerLayout.Header("Palette", "Drag to canvas"));
        Filter.Margin = new Thickness(Gaps.Small, Gaps.Small, Gaps.Small, 0);
        Filter[DockProperty] = Dock.Top;
        ToolTip.SetTip(Filter, chosen is null
            ? "Type part of a name to filter the palette, Escape empties the filter"
            : $"Type part of a name: Enter adds the first match after {chosen}, Escape empties the filter");
        // On the property, not TextChanged (which comes after a dispatch), so what is shown is never a key behind.
        Filter.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Show();
            }
        };
        Filter.KeyDown += OnFilterKeyDown;
        Children.Add(Filter);

        StackPanel list = new() { Margin = new Thickness(Gaps.Small, Gaps.Tight, Gaps.Small, Gaps.Normal) };
        foreach (IGrouping<string, TEntry> grouped in entries.GroupBy(e => e.Group))
        {
            StackPanel rows = new();
            List<(TEntry Entry, Button Button)> made = [];
            foreach (TEntry entry in grouped)
            {
                Button button = Row(entry, chosen);
                if (chosen is not null)
                {
                    button.Click += (_, _) => Chosen?.Invoke(this, entry);
                }
                buttons[entry.Name] = button;
                rows.Children.Add(button);
                made.Add((entry, button));
            }
            Group group = new(grouped.Key, made, rows);
            group.Heading.Click += (_, _) =>
            {
                group.Folded = !group.Folded;
                Show();
            };
            groups.Add(group);
            headings[grouped.Key] = group.Heading;
            list.Children.Add(group.Heading);
            list.Children.Add(rows);
        }
        list.Children.Add(nothing);
        Children.Add(new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Show();
    }

    /// <summary>The filter over the entries.</summary>
    public TextBox Filter { get; } = SearchBox.Of("Filter the palette", "Filter");

    /// <summary>The entries' buttons, by name.</summary>
    public IReadOnlyDictionary<string, Button> Buttons => buttons;

    /// <summary>The groups' headings, by group: clicked, each folds its group away or opens it again.</summary>
    public IReadOnlyDictionary<string, Button> Headings => headings;

    /// <summary>An entry clicked, not dragged (never where the palette was made without <c>chosen</c>): it goes in after
    /// the element chosen.</summary>
    public event EventHandler<TEntry>? Chosen;

    /// <summary>Whether a click (or Enter in the filter) adds an entry, rather than a drag alone.</summary>
    public bool ClickAdds { get; }

    /// <summary>The entries the filter keeps, in the palette's order (all of them while it is empty).</summary>
    public IEnumerable<TEntry> Shown => groups.SelectMany(g => g.Entries).Where(e => Matches(e.Entry)).Select(e => e.Entry);

    private bool Matches(TEntry entry) =>
        Filter.Text?.Trim() is not { Length: > 0 } typed || entry.Name.Contains(typed, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows the entries the filter keeps: a group none of whose entries it keeps goes, heading and all; while it
    /// filters, every group is open whatever was folded, and folds back as it was once the filter is empty.</summary>
    private void Show()
    {
        bool filtering = Filter.Text?.Trim() is { Length: > 0 };
        int kept = 0;
        foreach (Group group in groups)
        {
            int count = 0;
            foreach ((TEntry entry, Button button) in group.Entries)
            {
                button.IsVisible = Matches(entry);
                count += button.IsVisible ? 1 : 0;
            }
            kept += count;
            group.Heading.IsVisible = count > 0;
            group.Rows.IsVisible = count > 0 && (filtering || !group.Folded);
            group.ShowHeading(count, group.Rows.IsVisible, filtering);
        }
        nothing.IsVisible = kept == 0;
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when ClickAdds && Shown.FirstOrDefault() is { } first:
                Chosen?.Invoke(this, first);
                e.Handled = true;
                break;
            case Key.Escape when Filter.Text is { Length: > 0 }:
                Filter.Text = string.Empty;
                e.Handled = true;
                break;
            case Key.Down when Shown.FirstOrDefault() is { } top:
                buttons[top.Name].Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
        }
    }

    /// <summary>An entry's row: its icon and its whole name, flat until the pointer is over it.</summary>
    private static Button Row(TEntry entry, string? chosen)
    {
        Path icon = new()
        {
            Data = Geometry.Parse(entry.Icon),
            Width = 16,
            Height = 16,
            Stretch = Stretch.None,
            StrokeThickness = 1.25,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.Bind(Shape.StrokeProperty, icon.GetResourceObservable(TokenKeys.TextMuted));
        Button button = new()
        {
            Tag = entry,
            Classes = { StyleClasses.Crumb },
            Height = RowHeight,
            Padding = new Thickness(Gaps.Small, 0),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Gaps.Small,
                Children = { icon, new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        button.Bind(TemplatedControl.ForegroundProperty, button.GetResourceObservable(TokenKeys.Text));
        AutomationProperties.SetName(button, entry.Name);
        ToolTip.SetTip(button, chosen is null
            ? $"Drag {entry.Name} onto the canvas or the tree"
            : $"Drag {entry.Name} onto the canvas or the tree, or click to add it after {chosen}");
        return button;
    }

    /// <summary>A group: its heading (its name and how many it shows), which folds its rows away and opens them again.</summary>
    private sealed class Group
    {
        private readonly string name;
        private readonly PathIcon chevron = new() { Classes = { StyleClasses.Small }, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock many = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };

        public Group(string name, List<(TEntry Entry, Button Button)> entries, Panel rows)
        {
            this.name = name;
            Entries = entries;
            Rows = rows;
            TextBlock title = new()
            {
                Text = name.ToUpperInvariant(),
                Classes = { StyleClasses.Caption, StyleClasses.Muted },
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Gaps.Tight, 0, 0, 0),
            };
            DockPanel.SetDock(chevron, Dock.Left);
            DockPanel.SetDock(many, Dock.Right);
            Heading = new Button
            {
                Classes = { StyleClasses.Crumb },
                Height = RowHeight,
                Margin = new Thickness(0, Gaps.Tight, 0, 0),
                Padding = new Thickness(Gaps.Tight, 0, Gaps.Small, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel { Children = { chevron, many, title } },
            };
        }

        public List<(TEntry Entry, Button Button)> Entries { get; }

        public Panel Rows { get; }

        public Button Heading { get; }

        /// <summary>Folded away by its heading; a filter shows it open all the same.</summary>
        public bool Folded { get; set; }

        public void ShowHeading(int count, bool open, bool filtering)
        {
            many.Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            chevron.Bind(PathIcon.DataProperty, chevron.GetResourceObservable(open ? IconKeys.ChevronDown : IconKeys.ChevronRight));
            // While a filter shows every group open, the heading folds nothing: it says so rather than seeming to.
            Heading.IsEnabled = !filtering;
            AutomationProperties.SetName(Heading, $"{name}, {(open ? "shown" : "folded")}");
            ToolTip.SetTip(Heading, filtering ? null : open ? $"Fold {name} away" : $"Show {name}");
        }
    }
}
