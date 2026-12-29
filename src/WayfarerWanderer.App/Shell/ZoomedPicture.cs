// From Passenger 7894717d5 src/Passenger.App/ZoomedPicture.cs, MIT (notices/Passenger/LICENSE): the steps are ZoomBar's,
// where Wayfarer keeps them, and a picture slow to draw enlarged is enlarged less (MostZoom).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell;

/// <summary>A picture at a zoom, one piece for every view of one (an image's preview, an SVG's, a test's frame): one picture
/// pixel a unit at 100%, framed, scrolled when larger than its room. Zoom In and Zoom Out go by steps, Actual Size to 100% and Fit
/// Zoom to Window to its room, from <see cref="Tools"/> (the one zoom bar, <see cref="ZoomBar"/>), the keys its owner hands it
/// (<see cref="CommandFor"/>, the zoom bar's) or the wheel with the command modifier. Enlarged, each pixel of a bitmap is
/// a square of its own colour, and a drawing (an SVG's) is drawn again at the zoom; reduced, smoothed. Fitted, it follows
/// its room as that changes, until it is zoomed.</summary>
public sealed class ZoomedPicture : ScrollViewer, IZoomed
{
    /// <summary>The space around the picture.</summary>
    public const double Gap = Gaps.Wide;

    private readonly Image image = new() { Stretch = Stretch.Fill };

    /// <summary>How the zoom follows the room: not at all once zoomed, fitted but never enlarged (a preview's start), or
    /// fitted whole (Fit Zoom to Window).</summary>
    private enum Fitting
    {
        None,
        Down,
        Whole,
    }

    private Fitting fitting;

    public ZoomedPicture()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Border framed = new()
        {
            BorderThickness = Hairlines.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gap),
            Child = image,
        };
        framed.Bind(Border.BorderBrushProperty, framed.GetResourceObservable(TokenKeys.Divider));
        Content = framed;
        AddHandler(PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Refit();
        ZoomTo(1);
        Tools = ZoomBar.Of(this);
        Tools.Margin = new Thickness(Gaps.Small, 0);
    }

    /// <summary>Styled as the ScrollViewer it is.</summary>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <summary>Its buttons and its zoom, for its owner's bar.</summary>
    public StackPanel Tools { get; }

    /// <summary>The picture shown, at the zoom the one before had, or fitted again while it is fitted.</summary>
    public IImage? Picture
    {
        get => image.Source;
        set
        {
            image.Source = value;
            if (fitting == Fitting.None || !Refit())
            {
                Show(Math.Min(Zoom, MostZoom));
            }
        }
    }

    /// <summary>The most the picture is enlarged; one set lower than it stands at shows at the next picture given.</summary>
    public double MostZoom { get; set; } = ZoomBar.Most;

    /// <summary>The zoom the picture is shown at: 1 is one picture pixel a unit.</summary>
    public double Zoom { get; private set; } = 1;

    public event EventHandler? Zoomed;

    /// <summary>The size the picture is drawn at, in units.</summary>
    public Size DrawnSize => new(image.Width, image.Height);

    public void ZoomIn() => ZoomTo(ZoomBar.StepIn(Zoom));

    public void ZoomOut() => ZoomTo(ZoomBar.StepOut(Zoom));

    public void ActualSize() => ZoomTo(1);

    /// <summary>The picture at a zoom among the steps' reach; a fit below the first step stays as it is until zoomed in.</summary>
    public void ZoomTo(double zoom)
    {
        fitting = Fitting.None;
        Show(Math.Clamp(zoom, Math.Min(Zoom, ZoomBar.Least), MostZoom));
    }

    /// <summary>The zoom at which the whole picture fits its room, kept as the room changes.</summary>
    public void Fit()
    {
        fitting = Fitting.Whole;
        Refit();
    }

    /// <summary>The picture shrunk to fit its room but never enlarged, so a small icon shows as it is, kept as the room
    /// changes until it is zoomed: a preview's start.</summary>
    public void FitDown()
    {
        fitting = Fitting.Down;
        Refit();
    }

    /// <summary>What a key does here (the zoom bar's keys), for its owner to run; null for a key that is not its.</summary>
    public Action? CommandFor(KeyEventArgs e) => ZoomBar.CommandFor(this, e);

    /// <summary>The zoom fitted again to the room as it now is, while it is fitted; false while it has no room yet.</summary>
    private bool Refit()
    {
        if (fitting == Fitting.None || Picture is not { } picture || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return false;
        }
        double room = Math.Min((Bounds.Width - (2 * Gap) - 2) / picture.Size.Width, (Bounds.Height - (2 * Gap) - 2) / picture.Size.Height);
        // However large the picture, a fit shows it whole, down to a unit along its longer side where there is no room.
        double least = 1 / Math.Max(1, Math.Max(picture.Size.Width, picture.Size.Height));
        Show(Math.Min(Math.Max(room, least), fitting == Fitting.Down ? 1 : MostZoom));
        return true;
    }

    private void Show(double zoom)
    {
        Zoom = zoom;
        if (Picture is { } picture)
        {
            image.Width = picture.Size.Width * Zoom;
            image.Height = picture.Size.Height * Zoom;
        }
        RenderOptions.SetBitmapInterpolationMode(image, Zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
        Zoomed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The command modifier with the wheel zooms; the wheel alone scrolls.</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & Keystroke.Command) == 0 || e.Delta.Y == 0)
        {
            return;
        }
        if (e.Delta.Y > 0)
        {
            ZoomIn();
        }
        else
        {
            ZoomOut();
        }
        e.Handled = true;
    }
}
