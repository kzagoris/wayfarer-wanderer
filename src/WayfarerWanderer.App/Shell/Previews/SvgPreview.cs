// From Passenger 7894717d5 src/Passenger.App/Editors/SvgPreview.cs, MIT (notices/Passenger/LICENSE): on Wayfarer's
// FilePreview, which follows the file; English literals.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG file's picture beside its editor, drawn from the text as the editor has it and drawn again as typing
/// pauses, read off the window's thread, the pictures it names read from the open folder; zoomed as every picture is
/// (<see cref="ZoomedPicture"/>), sharp at every zoom, its keys its own while it has them. Text that draws nothing says why
/// over the last picture drawn; a banner over the picture names what it left out and why.</summary>
public sealed class SvgPreview : FilePreview, IOwnKeys
{
    private readonly TextBlock size = MutedText.Of(string.Empty);
    private readonly Banner problem = Banner.Wrapping(error: true);
    private readonly Banner leftOut = new();

    /// <summary>Ends the drawing on its way: another text is drawn, or none.</summary>
    private CancellationTokenSource? drawing;

    public SvgPreview()
    {
        Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Editor_Background));
        size.Classes.Add(StyleClasses.Caption);
        size.Margin = new Thickness(Gaps.Normal, 0);
        size.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(Zoomed, "SVG preview");
        DockPanel.SetDock(Zoomed.Tools, Dock.Left);
        Child = new DockPanel
        {
            LastChildFill = true,
            Children = { ToolBars.Top(new DockPanel { Children = { Zoomed.Tools, size } }), leftOut, problem, Zoomed },
        };
        KeyDown += (_, e) =>
        {
            if (Zoomed.CommandFor(e) is { } zoom)
            {
                zoom();
                e.Handled = true;
            }
        };
        AddHandler(PointerPressedEvent, (_, _) => Focus(), RoutingStrategies.Tunnel);
    }

    /// <summary>The picture and its zoom.</summary>
    public ZoomedPicture Zoomed { get; } = new();

    /// <summary>The picture drawn last, null before one draws.</summary>
    public SvgPicture? Picture => Zoomed.Picture as SvgPicture;

    /// <summary>Why the text draws nothing, null while it draws.</summary>
    public string? Said => problem.Said;

    /// <summary>What the banner over the picture says it left out, null for nothing.</summary>
    public string? LeftOut => leftOut.Said;

    /// <summary>The picture as drawn, null before one draws.</summary>
    public IImage? Shown => Zoomed.Picture;

    /// <summary>The picture's zoom keys are its own while it has the keys, ahead of the IDE's keymap.</summary>
    public bool TakesKey(KeyEventArgs e) => Zoomed.CommandFor(e) is not null;

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        string? root = Root;
        drawing?.Cancel();
        CancellationToken ended = (drawing = new CancellationTokenSource()).Token;
        (SvgPicture? picture, string? why) read;
        try
        {
            read = text.Length > SvgGuard.MostText ? (null, "The SVG is too large to draw")
                : await SvgPicture.ReadAsync(await BackgroundWork.Run(text.ToString, ended), path, root, ended);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        (SvgPicture? picture, string? why) = read;
        if (!current())
        {
            return;
        }
        problem.Say(why);
        if (picture is null)
        {
            return;
        }
        Zoomed.MostZoom = picture.MostZoom;
        Zoomed.Picture = picture;
        leftOut.Say(picture.LeftOut);
        size.Text = string.Create(CultureInfo.InvariantCulture, $"{picture.Size.Width:0.##} × {picture.Size.Height:0.##}");
    }

    protected override void Clear()
    {
        drawing?.Cancel();
        drawing = null;
        Zoomed.Picture = null;
        Zoomed.FitDown();
        problem.Say(null);
        leftOut.Say(null);
        size.Text = string.Empty;
    }
}
