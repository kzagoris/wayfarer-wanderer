// From Passenger 8a1df7e4 src/Passenger.App/Docking/DropOverlay.cs, MIT (notices/Passenger/LICENSE).
// Taken from v0.5.1: a place's name centred in a box of its own. Left at the stamp: the move to Words; Wayfarer keeps
// its thin bar's tag.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Docking;

/// <summary>The layer over a frame (the tool windows', the editors') that lights up where a drag would drop what it
/// carries: an accent outline over the place, naming what goes there when there is a name to give, on a popup's ground in
/// its middle where it fits, so the name reads clear of the tabs and words under it, else in a tag beside it (a thin bar where a row or column goes in, as IntelliJ's designer shows its
/// insert tooltip). It takes no pointer, and stands above the hairline dividers, which stand above the panes.</summary>
public sealed class DropOverlay : Canvas
{
    // Ringed as broad as the focus ring, which marks where the keys go as this marks where the drop would.
    private readonly Border zone = new() { BorderThickness = new Thickness(FocusRing.RingWidth), Classes = { StyleClasses.Box } };
    private readonly TextBlock label = new() { Classes = { StyleClasses.Strong }, TextAlignment = TextAlignment.Center };
    private readonly Border named = new()
    {
        Classes = { StyleClasses.Box },
        Padding = new Thickness(Gaps.Wide, Gaps.Normal),
        Margin = new Thickness(Gaps.Normal),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border tag = new() { BorderThickness = new Thickness(FocusRing.RingWidth), Classes = { StyleClasses.Box } };
    private readonly TextBlock tagLabel = new() { Classes = { StyleClasses.Strong }, Margin = new Thickness(Gaps.Wide, Gaps.Normal) };

    public DropOverlay()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        ZIndex = 2;
        named.Child = label;
        named.Bind(Border.BackgroundProperty, named.GetResourceObservable(TokenKeys.Popup));
        zone.Child = named;
        zone.Bind(Border.BorderBrushProperty, zone.GetResourceObservable(TokenKeys.Accent));
        zone.Bind(Border.BackgroundProperty, zone.GetResourceObservable(TokenKeys.DropZone));
        tag.Child = tagLabel;
        tag.Bind(Border.BorderBrushProperty, tag.GetResourceObservable(TokenKeys.Accent));
        tag.Bind(Border.BackgroundProperty, tag.GetResourceObservable(TokenKeys.Panel));
        Children.Add(zone);
        Children.Add(tag);
    }

    /// <summary>The tag naming a place too thin to hold its name, while it shows: for tests.</summary>
    public string? Tagged => tag.IsVisible ? tagLabel.Text : null;

    /// <summary>Lights up a place, in the overlay's own coordinates, its outline drawn just inside it.</summary>
    public void Show(Rect place, string? name)
    {
        Rect inner = new(place.X + 2, place.Y + 2, Math.Max(0, place.Width - 4), Math.Max(0, place.Height - 4));
        SetLeft(zone, inner.X);
        SetTop(zone, inner.Y);
        zone.Width = inner.Width;
        zone.Height = inner.Height;
        bool fits = name is null || Fits(name, inner.Size);
        label.Text = fits ? name : null;
        named.IsVisible = fits && name is not null;
        tag.IsVisible = !fits;
        if (!fits)
        {
            tagLabel.Text = name;
            tag.Measure(Size.Infinity);
            Size size = tag.DesiredSize;
            // The overlay takes its parent's room, its own bounds empty until it is laid out.
            Size room = Bounds.Width > 0 && Bounds.Height > 0 ? Bounds.Size : (Parent as Visual)?.Bounds.Size ?? default;
            double x;
            double y;
            if (place.Height >= place.Width)
            {
                // A bar down the design: the tag to its right, else (no room there) its left, at its middle.
                bool right = room.Width <= 0 || place.Right + Gaps.Normal + size.Width <= room.Width || place.X - Gaps.Normal - size.Width < 0;
                x = right ? place.Right + Gaps.Normal : place.X - Gaps.Normal - size.Width;
                y = place.Y + ((place.Height - size.Height) / 2);
            }
            else
            {
                // A bar across: the tag under it, else (no room there) over it, at its start.
                bool under = room.Height <= 0 || place.Bottom + Gaps.Normal + size.Height <= room.Height || place.Y - Gaps.Normal - size.Height < 0;
                x = place.X;
                y = under ? place.Bottom + Gaps.Normal : place.Y - Gaps.Normal - size.Height;
            }
            SetLeft(tag, Math.Max(0, room.Width > 0 ? Math.Min(x, room.Width - size.Width) : x));
            SetTop(tag, Math.Max(0, room.Height > 0 ? Math.Min(y, room.Height - size.Height) : y));
        }
        IsVisible = true;
    }

    public void Hide() => IsVisible = false;

    /// <summary>Whether a name fits inside an outline of a size, on its ground with its margins, and the ring.</summary>
    private bool Fits(string name, Size inside)
    {
        // A hidden control measures as nothing: shown to be measured, hidden again by Show where it does not fit.
        label.Text = name;
        named.IsVisible = true;
        named.Measure(Size.Infinity);
        double ring = 2 * FocusRing.RingWidth;
        return named.DesiredSize.Width + ring <= inside.Width && named.DesiredSize.Height + ring <= inside.Height;
    }
}
