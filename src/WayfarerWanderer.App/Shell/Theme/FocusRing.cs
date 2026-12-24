// From Passenger 213a9ba5 src/Passenger.App/Theme/FocusRing.cs, MIT (notices/Passenger/LICENSE).
// From 92878a9ef: a pixel of ground between the ring and what it surrounds.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace WayfarerWanderer.App.Shell;

/// <summary>The ring round what has the keys, every control's (ControlThemes.axaml's focus adorner): two pixels outside the
/// control's edge with a pixel of the ground between, so it reads on the ground it stands on whatever fills the control
/// (the default button's accent, which a theme's ring may share), its corners the control's own and as much rounder, so
/// it is centred on what it surrounds; a check box's or radio button's round its box alone, not round its words too.</summary>
public sealed class FocusRing : Control
{
    /// <summary>How broad the ring is, outside the edge it surrounds.</summary>
    public const double RingWidth = 2;

    /// <summary>The ground left between the edge and the ring.</summary>
    public const double Gap = 1;

    /// <summary>How far past the edge it surrounds the ring reaches, which what clips must leave room for.</summary>
    public const double Reach = Gap + RingWidth;

    public static readonly StyledProperty<IBrush?> BrushProperty = AvaloniaProperty.Register<FocusRing, IBrush?>(nameof(Brush));

    static FocusRing()
    {
        AffectsRender<FocusRing>(BrushProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<FocusRing>(false);
    }

    public FocusRing()
    {
        // The ring stands outside the edge it surrounds, where the adorner layer would cut it off.
        AdornerLayer.SetIsClipEnabled(this, false);
    }

    public IBrush? Brush
    {
        get => GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    /// <summary>What the ring surrounds, in its own coordinates (the control it adorns), and that edge's corner radius.</summary>
    public (Rect Edge, double Radius) Surrounds()
    {
        Visual? adorned = AdornerLayer.GetAdornedElement(this);
        Rect whole = new(Bounds.Size);
        if (adorned is CheckBox or RadioButton)
        {
            // Fluent's box is NormalRectangle, its round button OuterEllipse.
            Control? box = adorned.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Name is "NormalRectangle" or "OuterEllipse" && c.IsEffectivelyVisible);
            if (box is not null && box.TranslatePoint(default, adorned) is { } at)
            {
                Rect edge = new(at, box.Bounds.Size);
                double radius = box switch
                {
                    Border border => border.CornerRadius.TopLeft,
                    Ellipse => Math.Min(edge.Width, edge.Height) / 2,
                    _ => 0,
                };
                return (edge, radius);
            }
        }
        return (whole, adorned switch
        {
            TemplatedControl templated => templated.CornerRadius.TopLeft,
            Border frame => frame.CornerRadius.TopLeft,
            _ => 0,
        });
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        InvalidateVisual();
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        if (Brush is not { } brush)
        {
            return;
        }
        (Rect edge, double radius) = Surrounds();
        Draw(context, edge, radius, brush, WindowHere());
    }

    /// <summary>The window in the ring's own coordinates, whatever scale the interface is drawn at: an edge at its side would
    /// cut the ring.</summary>
    internal Rect? WindowHere() =>
        TopLevel.GetTopLevel(this) is { } top && top.TransformToVisual(this) is { } here ? new Rect(top.Bounds.Size).TransformToAABB(here) : null;

    /// <summary>The ring round an edge of <paramref name="radius"/>, as every control's is drawn: by its adorner, or by a
    /// control drawing what has the keys inside it itself (a card's link); kept whole <paramref name="within"/> where given,
    /// closer to the edge on a side that would pass it.</summary>
    public static void Draw(DrawingContext context, Rect edge, double radius, IBrush brush, Rect? within = null)
    {
        Rect outer = edge.Inflate(Reach);
        if (within is { } room && room.Intersects(outer))
        {
            outer = outer.Intersect(room);
        }
        // The stroke's middle a half ring in from its outer side.
        Rect ring = outer.Deflate(RingWidth / 2);
        double round = radius + Gap + (RingWidth / 2);
        context.DrawRectangle(null, new Pen(brush, RingWidth), new RoundedRect(ring, round));
    }

    /// <summary>The ring round an edge of <paramref name="radius"/>, as every control's adorner draws it, for a control
    /// drawing what has the keys inside it itself (a link in words).</summary>
    public static void Draw(DrawingContext context, Rect edge, double radius, IBrush brush) =>
        context.DrawRectangle(null, new Pen(brush, RingWidth), new RoundedRect(edge.Inflate(RingWidth / 2), radius + (RingWidth / 2)));
}
