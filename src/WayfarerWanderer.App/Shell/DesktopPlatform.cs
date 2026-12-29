// From Passenger 638054c3 src/Passenger.App/DesktopPlatform.cs, MIT (notices/Passenger/LICENSE): OverlayPopups is
// Wayfarer's own (menus and popups in the window's overlay on Linux, not separate X11 windows).
using Avalonia;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell;

/// <summary>The platform a person's Wayfarer draws its windows on: the system's own, as Avalonia detects it, with the
/// options its windows take on X11 (<see cref="X11"/>). Every AppBuilder that shows a window takes it, as one nobody sees
/// takes the headless platform.</summary>
public static class DesktopPlatform
{
    public static AppBuilder UseDesktopPlatform(this AppBuilder builder) =>
        builder.UsePlatformDetect().With(X11()).AfterPlatformServicesSetup(_ =>
        {
            if (ComposedKeys.Keep() is { } why)
            {
                IdeErrors.Write(why);
            }
        });

    /// <summary>X11's options: a window extended into its frame, for the merged title bar, menus and popups in the
    /// window's own overlay layer on Linux rather than separate X11 override-redirect windows (so Wayland compositors
    /// with backdrop blur do not blur their transparent shadow margins into a dark rectangle), and on the software path
    /// each window's framebuffer kept from frame to frame, a bitmap of the window's size in pixels, so a frame draws
    /// only what changed and allocates no framebuffer of its own.</summary>
    public static X11PlatformOptions X11() =>
#pragma warning disable AVALONIA_X11_CSD // X11 extends a window into its frame only with this on: the merged title bar.
        new() { EnableDrawnDecorations = true, OverlayPopups = true, UseRetainedFramebuffer = true };
#pragma warning restore AVALONIA_X11_CSD
}
