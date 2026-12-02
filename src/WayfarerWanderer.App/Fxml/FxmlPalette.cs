using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The designer's palette: the containers and controls a form is built from (<see cref="FxmlCatalog.Palette"/>),
/// one to a row under their group's heading, which folds the group away. One column keeps every entry in its place
/// and its name whole however wide the side is. Each is dragged onto the canvas or the component tree, or clicked (or
/// pressed with the keys) to go in after the element chosen.</summary>
public sealed class FxmlPalette : DockPanel
{
    private const double RowHeight = 24;

    private readonly Dictionary<string, Button> buttons = [];
    private readonly Dictionary<string, Button> headings = [];

    public FxmlPalette()
    {
        Children.Add(FxmlDesignerView.Header("Palette", "Drag to canvas"));
        StackPanel groups = new() { Margin = new Thickness(Gaps.Small, Gaps.Tight, Gaps.Small, Gaps.Normal) };
        foreach (IGrouping<string, FxmlPaletteEntry> group in FxmlCatalog.Palette.GroupBy(e => e.Group))
        {
            StackPanel rows = new();
            foreach (FxmlPaletteEntry entry in group)
            {
                Button button = Row(entry);
                button.Click += (_, _) => Chosen?.Invoke(this, entry);
                buttons[entry.Name] = button;
                rows.Children.Add(button);
            }
            Button heading = Heading(group.Key, group.Count(), rows);
            headings[group.Key] = heading;
            groups.Children.Add(heading);
            groups.Children.Add(rows);
        }
        Children.Add(new ScrollViewer { Content = groups, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    /// <summary>The entries' buttons, by name.</summary>
    public IReadOnlyDictionary<string, Button> Buttons => buttons;

    /// <summary>The groups' headings, by group: clicked, each folds its group away or opens it again.</summary>
    public IReadOnlyDictionary<string, Button> Headings => headings;

    /// <summary>An entry clicked, not dragged: it goes in after the element chosen.</summary>
    public event EventHandler<FxmlPaletteEntry>? Chosen;

    /// <summary>An entry's row: its icon and its whole name, flat until the pointer is over it.</summary>
    private static Button Row(FxmlPaletteEntry entry)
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
        ToolTip.SetTip(button, $"Drag {entry.Name} onto the canvas or the tree, or click to add it after the chosen element");
        return button;
    }

    /// <summary>A group's heading (its name and how many it holds), which folds its rows away and opens them again.</summary>
    private static Button Heading(string group, int count, Control rows)
    {
        PathIcon chevron = new() { Classes = { StyleClasses.Small }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock name = new() { Text = group.ToUpperInvariant(), Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock many = new() { Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture), Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        DockPanel.SetDock(many, Dock.Right);
        Button heading = new()
        {
            Classes = { StyleClasses.Crumb },
            Height = RowHeight,
            Margin = new Thickness(0, Gaps.Tight, 0, 0),
            Padding = new Thickness(Gaps.Tight, 0, Gaps.Small, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { chevron, many, name } },
        };
        name.Margin = new Thickness(Gaps.Tight, 0, 0, 0);
        void Show()
        {
            chevron.Bind(PathIcon.DataProperty, chevron.GetResourceObservable(rows.IsVisible ? IconKeys.ChevronDown : IconKeys.ChevronRight));
            AutomationProperties.SetName(heading, $"{group}, {(rows.IsVisible ? "shown" : "folded")}");
            ToolTip.SetTip(heading, rows.IsVisible ? $"Fold {group} away" : $"Show {group}");
        }
        heading.Click += (_, _) =>
        {
            rows.IsVisible = !rows.IsVisible;
            Show();
        };
        Show();
        return heading;
    }
}
