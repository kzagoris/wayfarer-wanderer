// From Passenger 914d39e52 src/Passenger.App/Editors/SvgPreview.cs, MIT (notices/Passenger/LICENSE): drawn by Wayfarer's
// SvgPicture (no Svg.Skia), fitted to the preview's room rather than zoomed (ZoomedPicture left out); English literals.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG file's picture beside its editor, drawn from the text as the editor has it and drawn again as typing
/// pauses, read off the window's thread, fitted to the room it has. Text that draws nothing says why in the picture's place,
/// the last picture drawn kept above it; a line over the picture names what it left out.</summary>
public sealed class SvgPreview : FilePreview
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock said = new() { Classes = { StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(Gaps.Wide) };
    private readonly TextBlock leftOut = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(Gaps.Wide, Gaps.Small) };

    public SvgPreview()
    {
        Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Editor_Background));
        AutomationProperties.SetName(image, "SVG picture");
        DockPanel.SetDock(leftOut, Dock.Top);
        DockPanel.SetDock(said, Dock.Bottom);
        Child = new DockPanel
        {
            LastChildFill = true,
            Children = { leftOut, said, new Border { Padding = new Thickness(Gaps.Wide), Child = image } },
        };
    }

    /// <summary>The picture drawn last, null before one draws.</summary>
    public SvgPicture? Picture { get; private set; }

    /// <summary>Why the text draws nothing, null while it draws.</summary>
    public string? Said => said.IsVisible ? said.Text : null;

    /// <summary>What the line over the picture says it left out, null for nothing.</summary>
    public string? LeftOut => leftOut.IsVisible ? leftOut.Text : null;

    /// <summary>The picture as drawn, null before one draws.</summary>
    public IImage? Shown => image.Source;

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        string written = await BackgroundWork.Run(text.ToString);
        (SvgPicture? picture, string? why) = await BackgroundWork.Run(() => SvgPicture.Read(written));
        if (!current())
        {
            return;
        }
        said.Text = why;
        said.IsVisible = why is not null;
        if (picture is null)
        {
            return;
        }
        DrawingGroup drawing = picture.Draw();
        Picture = picture;
        image.Source = new DrawingImage(drawing);
        image.MaxWidth = Math.Max(picture.Width, 16) * 4;
        image.MaxHeight = Math.Max(picture.Height, 16) * 4;
        leftOut.Text = picture.LeftOut.Count == 0 ? null
            : $"Not drawn here: {Plural.Listed([.. picture.LeftOut.Select(name => name.Contains(' ', StringComparison.Ordinal) ? name : $"<{name}>")])}.";
        leftOut.IsVisible = picture.LeftOut.Count > 0;
    }

    protected override void Clear()
    {
        Picture = null;
        image.Source = null;
        said.IsVisible = leftOut.IsVisible = false;
    }
}
