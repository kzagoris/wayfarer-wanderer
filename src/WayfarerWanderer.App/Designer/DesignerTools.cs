using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Designer;

/// <summary>What one split's tab strip offers at its end for the file it shows, each part shown while it stands for that
/// file: a preview's layouts, a designer's modes, and the jumps between a view or form and its class.</summary>
public sealed class DesignerTools
{
    /// <summary>A previewed file's Editor | Split | Preview.</summary>
    public required Segments<PaneView> PreviewLayouts { get; init; }

    /// <summary>A .fxml file's <c>Code | Split | Design</c>.</summary>
    public required Segments<FxmlViewMode> FxmlModes { get; init; }

    /// <summary>A .form file's <c>Code | Split | Design</c>.</summary>
    public required Segments<FormViewMode> FormModes { get; init; }

    /// <summary>A Kotlin file's <c>Code | Split</c>, where it has previews.</summary>
    public required Segments<ComposeViewMode> ComposeModes { get; init; }

    /// <summary>Class ↗ on a .form tab (its bound class), Form ↗ on a .java tab a form binds (the form).</summary>
    public Button FormClassButton { get; } = Jump("Class ↗");

    /// <summary>A .fxml tab's jump to its <c>fx:controller</c>'s source, and a controller's to its view.</summary>
    public Button FxmlControllerButton { get; } = Jump("Controller ↗");

    /// <summary>Every part, in the strip's order.</summary>
    public IEnumerable<Control> All => [PreviewLayouts, FxmlModes, FormModes, ComposeModes, FormClassButton, FxmlControllerButton];

    private static Button Jump(string words) =>
        new() { Content = words, Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
}
