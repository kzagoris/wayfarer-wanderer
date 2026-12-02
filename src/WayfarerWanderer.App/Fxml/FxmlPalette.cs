using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The designer's palette: the containers and controls a form is built from (<see cref="FxmlCatalog.Palette"/>),
/// two to a row under their group's heading. Each is dragged onto the canvas or the component tree, or clicked (or
/// pressed with the keys) to go in after the element chosen.</summary>
public sealed class FxmlPalette : DockPanel
{
    private readonly Dictionary<string, Button> buttons = [];

    public FxmlPalette()
    {
        Children.Add(FxmlDesignerView.Header("Palette", "Drag to canvas"));
        StackPanel groups = new() { Spacing = Gaps.Small, Margin = new Thickness(Gaps.Normal, Gaps.Small, Gaps.Normal, Gaps.Normal) };
        foreach (IGrouping<string, FxmlPaletteEntry> group in FxmlCatalog.Palette.GroupBy(e => e.Group))
        {
            groups.Children.Add(new TextBlock
            {
                Text = group.Key.ToUpperInvariant(),
                Classes = { StyleClasses.Caption, StyleClasses.Muted },
                Margin = new Thickness(0, Gaps.Tight, 0, 0),
            });
            UniformGrid grid = new() { Columns = 2 };
            foreach (FxmlPaletteEntry entry in group)
            {
                Button button = new()
                {
                    Tag = entry,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, Gaps.Tight, Gaps.Tight),
                    Classes = { StyleClasses.Compact },
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = Gaps.Small,
                        Children =
                        {
                            new TextBlock { Text = entry.Glyph, Classes = { StyleClasses.Muted }, MinWidth = 12, TextAlignment = Avalonia.Media.TextAlignment.Center },
                            new TextBlock { Text = entry.Name },
                        },
                    },
                };
                AutomationProperties.SetName(button, entry.Name);
                ToolTip.SetTip(button, $"Drag {entry.Name} onto the canvas or the tree, or click to add it after the chosen element");
                button.Click += (_, _) => Chosen?.Invoke(this, entry);
                buttons[entry.Name] = button;
                grid.Children.Add(button);
            }
            groups.Children.Add(grid);
        }
        Children.Add(new ScrollViewer { Content = groups, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    /// <summary>The entries' buttons, by name.</summary>
    public IReadOnlyDictionary<string, Button> Buttons => buttons;

    /// <summary>An entry clicked, not dragged: it goes in after the element chosen.</summary>
    public event EventHandler<FxmlPaletteEntry>? Chosen;
}
