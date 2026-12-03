// From Passenger 2044e49b src/Passenger.App/Theme/InterfaceScale.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell;

/// <summary>One layout transform per window, beneath its visual layers so popups can inherit their target's transform
/// without being scaled twice. Fonts, geometry, layout and hit testing all use the same factor; the platform still
/// supplies the screen's DPI scaling. Native system menus and window decorations keep the system's scale.</summary>
internal static class InterfaceScale
{
    /// <summary>The application's resource holding the interface's layout transform.</summary>
    
    public const string Key = "Passenger.InterfaceScale";

    public static void Use(Application app, double factor) => app.Resources[Key] = new ScaleTransform(factor, factor);

    /// <summary>The scale the windows' content is drawn at.</summary>
    public static double Factor =>
        Application.Current?.Resources.TryGetValue(Key, out object? found) == true && found is ScaleTransform scale ? scale.ScaleX : 1;

    /// <summary>Draws a card put in a window's overlay layer (which lies above the scaled content, so is not scaled with
    /// it) at the content's scale, growing from its top left corner; the scale, by which its measured size grows on
    /// screen.</summary>
    public static double Overlaid(Control card)
    {
        double factor = Factor;
        card.RenderTransformOrigin = RelativePoint.TopLeft;
        card.RenderTransform = factor == 1 ? null : new ScaleTransform(factor, factor);
        return factor;
    }

    public static void Install()
    {
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.NameScope.Find<VisualLayerManager>("PART_VisualLayerManager") is not { Child: { } content } layers
                || content is LayoutTransformControl)
            {
                return;
            }
            layers.Child = null;
            LayoutTransformControl scale = new() { Child = content };
            double previous = 1;
            void Apply(bool again)
            {
                if (scale.LayoutTransform is ScaleTransform next)
                {
                    // A dialog needs room for the same controls at their new size; the main window keeps its person's size.
                    if (window is IdeWindow { PlatformImpl: not null } fitted && next.ScaleX != previous)
                    {
                        fitted.Rescaled(next.ScaleX / previous);
                    }
                    previous = next.ScaleX;
                }
                // The measure that first applies the transform keeps the unscaled desired size and then clips it, so a
                // form that no longer fits has no horizontal bar until something else resizes the window. Measuring the
                // transform again puts that form in the slot the window actually shows.
                if (again && scale.LayoutTransform is ScaleTransform { ScaleX: not 1 })
                {
                    scale.InvalidateMeasure();
                }
            }
            scale.PropertyChanged += (_, change) =>
            {
                if (change.Property == LayoutTransformControl.LayoutTransformProperty)
                {
                    Apply(window.IsVisible);
                }
            };
            layers.Child = scale;
            scale.Bind(LayoutTransformControl.LayoutTransformProperty,
                scale.GetResourceObservable(Key, found => found as ITransform ?? new ScaleTransform(1, 1)));
            window.Opened += (_, _) => Apply(again: true);
        });
    }
}
