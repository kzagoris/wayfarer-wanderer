// From Passenger 213a9ba5 src/Passenger.App/IdeWindow.cs, MIT (notices/Passenger/LICENSE): the soft-modal guard
// (Linux desktops) is Wayfarer's own. From 92878a9ef: the keys as a dialog opens (IdeWindow.Keys.cs).
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Passenger.Core;
using WayfarerWanderer.App.Shell.AtSpi;

namespace WayfarerWanderer.App.Shell;

/// <summary>Every window the IDE opens, fitted to the working area of a screen by one rule (<see cref="WindowFit"/>): no
/// larger than the area, down to its least size, and wholly on it. One shown over an owner (a dialog, a diff, a floating
/// tool window) fits its owner's screen as it shows, centred over the owner as it asked, kept where it was placed
/// otherwise; one shown with no owner (a project window, an editor window, a tool window in a window of its own) is
/// fitted by its opener before it shows (<see cref="FitToScreen"/>, <see cref="FitWithin"/>, <see cref="FitOver"/>).
/// Fitted before the platform reports its frame, it is fitted again with the frame the platform reports, unless it shows
/// maximized or full screen (<see cref="ShowsIn"/>).</summary>
public abstract partial class IdeWindow : Window
{
    private bool fitted;

    /// <summary>Whether the platform has shown the window, so that its frame is the one the platform reports.</summary>
    private bool opened;

    /// <summary>The fit made with the frame guessed, made again once the window shows and again as the platform first
    /// reports its frame; null once made with the frame reported.</summary>
    private Fitting? following;

    /// <summary>Maximized or full screen as it was asked to show (<see cref="ShowsIn"/>) until the platform first tells
    /// its state once shown, as X11's does only once its window manager has taken it; normal where none was asked.</summary>
    private WindowState asked;

    private bool softModal;
    private object? softModalResult;

    /// <summary>Shows the dialog modally over <paramref name="owner"/>. On Linux desktops, avoids Avalonia's X11
    /// <c>SetEnabled(false)</c> focus-stealing loop that fights focus-follows-mouse compositors (such as Hyprland) and
    /// warps the pointer back into the dialog, enforcing modality in-process instead.</summary>
    public new Task ShowDialog(Window owner) =>
        UseSoftModal() ? ShowSoftModalAsync<object?>(owner) : base.ShowDialog(owner);

    /// <inheritdoc cref="ShowDialog(Window)"/>
    public new Task<TResult> ShowDialog<TResult>(Window owner) =>
        UseSoftModal() ? ShowSoftModalAsync<TResult>(owner) : base.ShowDialog<TResult>(owner);

    /// <summary>Closes the dialog with <paramref name="dialogResult"/>.</summary>
    public new void Close(object? dialogResult)
    {
        if (softModal)
        {
            softModalResult = dialogResult;
            base.Close();
            return;
        }
        base.Close(dialogResult);
    }

    private static bool UseSoftModal() =>
        OperatingSystem.IsLinux() && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    internal async Task<TResult> ShowSoftModalAsync<TResult>(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        softModal = true;
        softModalResult = null;
        TaskCompletionSource<TResult> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SoftModalGuard guard = SoftModalGuard.Push(owner, this);
        bool activeWhenClosing = false;
        void OnClosing(object? sender, WindowClosingEventArgs e) => activeWhenClosing = IsActive;
        void OnClosed(object? sender, EventArgs e)
        {
            Closing -= OnClosing;
            Closed -= OnClosed;
            softModal = false;
            Window? next = guard.Pop(this);
            if (activeWhenClosing)
            {
                if (next is { IsVisible: true })
                {
                    next.Activate();
                }
                else if (next is null && owner.IsVisible)
                {
                    owner.Activate();
                }
            }
            done.TrySetResult(softModalResult is TResult typed ? typed : default!);
        }

        Closing += OnClosing;
        Closed += OnClosed;
        try
        {
            Show(owner);
        }
        catch
        {
            Closing -= OnClosing;
            Closed -= OnClosed;
            softModal = false;
            guard.Pop(this);
            throw;
        }
        return await done.Task;
    }

    private sealed class SoftModalGuard
    {
        private static readonly ConditionalWeakTable<Window, SoftModalGuard> Guards = new();
        private readonly Window owner;
        private readonly List<Window> stack = [];

        private SoftModalGuard(Window owner) => this.owner = owner;

        private Window? Top => stack.Count > 0 ? stack[^1] : null;

        public static SoftModalGuard Push(Window owner, Window dialog)
        {
            SoftModalGuard guard = Guards.GetValue(owner, static window => new SoftModalGuard(window));
            if (guard.stack.Count == 0)
            {
                guard.Attach();
            }
            guard.stack.Add(dialog);
            return guard;
        }

        public Window? Pop(Window dialog)
        {
            stack.Remove(dialog);
            if (stack.Count == 0)
            {
                Detach();
                return null;
            }
            return Top;
        }

        private void Attach()
        {
            owner.AddHandler(InputElement.PointerPressedEvent, OnOwnerPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.PointerReleasedEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.PointerWheelChangedEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.KeyDownEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.KeyUpEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.TextInputEvent, Swallow, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.Closing += OnOwnerClosing;
        }

        private void Detach()
        {
            owner.RemoveHandler(InputElement.PointerPressedEvent, OnOwnerPointerPressed);
            owner.RemoveHandler(InputElement.PointerReleasedEvent, Swallow);
            owner.RemoveHandler(InputElement.PointerWheelChangedEvent, Swallow);
            owner.RemoveHandler(InputElement.KeyDownEvent, Swallow);
            owner.RemoveHandler(InputElement.KeyUpEvent, Swallow);
            owner.RemoveHandler(InputElement.TextInputEvent, Swallow);
            owner.Closing -= OnOwnerClosing;
        }

        private void OnOwnerPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            e.Handled = true;
            Top?.Activate();
        }

        private static void Swallow(object? sender, RoutedEventArgs e) => e.Handled = true;

        private void OnOwnerClosing(object? sender, WindowClosingEventArgs e)
        {
            if (!e.IsProgrammatic && Top is { } top)
            {
                e.Cancel = true;
                top.Activate();
            }
        }
    }

    /// <param name="asks">Whether it asks the person, taking their keys (a dialog, a diff): one an agent's action would open
    /// as it runs is refused, and one work it started opens later comes without the keys (<see cref="AgentAsks.Dialog"/>),
    /// a modal one refused as it shows. A tool window's own window asks nothing.</param>
    protected IdeWindow(bool asks = true)
    {
        if (OperatingSystem.IsLinux())
        {
            // Before it is shown, so that Orca is told where the keys go (nothing where the bus' answers were not mended).
            AccessibilityBus.Follow(this);
        }
    }

    /// <summary>The state the window shows in, asked before it is shown: maximized or full screen, it is never moved or
    /// fitted again once shown, whatever the platform tells of its state by then, and keeps the bounds it was fitted to for
    /// when it is restored.</summary>
    public void ShowsIn(WindowState state)
    {
        asked = state is WindowState.Maximized or WindowState.FullScreen ? state : WindowState.Normal;
        WindowState = state;
    }

    /// <summary>Whether it stands maximized or full screen, or was asked to and the platform has told nothing since.</summary>
    private bool Whole => WindowState != WindowState.Normal || asked != WindowState.Normal;

    /// <summary>Fits the window to the screen most of it stands on when it keeps its place, else the primary, before it is
    /// shown: a frame whose top-left edge lies over a neighbouring screen stays on its own.</summary>
    public void FitToScreen(bool keepPlace)
    {
        Screen? screen = (keepPlace ? Screens.ScreenFromBounds(new PixelRect(Position, PixelSize.FromSize(Asked(), Screens.ScreenFromPoint(Position)?.Scaling ?? 1))) : null)
            ?? Screens.Primary;
        if (screen is not null)
        {
            FitWithin(screen.WorkingArea, screen.Scaling, keepPlace);
        }
        // Its template applied before the platform takes its size, so the display scale its content takes grows that first.
        AddHandler(WindowOpenedEvent, (_, _) =>
        {
            ApplyStyling();
            ApplyTemplate();
        });
    }

    /// <summary>Fits the window inside a screen's working area (in its pixels, at its scaling) before it is shown: centred
    /// on the area, or where it keeps its place (a window cascaded past the area's edge, one placed on a larger screen)
    /// only moved back onto it.</summary>
    public void FitWithin(PixelRect area, double scaling, bool keepPlace) =>
        Fit(area, scaling, area, keepPlace ? Position : null, Asked());

    /// <summary>Fits the window to the screen of another of the IDE's windows, centred over it, before it is shown.</summary>
    public void FitOver(Window over)
    {
        if (ScreenOf(over) is { } screen)
        {
            Fit(screen.WorkingArea, screen.Scaling, FrameOf(over), null, Asked());
        }
    }

    /// <summary>The window's content now drawn <paramref name="ratio"/> times as large: it asks for its size grown by as much
    /// (a side sized to its content grows with it), fitted to its screen by the one rule where it stands once shown, or as
    /// it opens before.</summary>
    public void Rescaled(double ratio)
    {
        if (opened)
        {
            Refit(new Size(ClientSize.Width * ratio, ClientSize.Height * ratio));
            return;
        }
        if (double.IsFinite(Width))
        {
            Width *= ratio;
        }
        if (double.IsFinite(Height))
        {
            Height *= ratio;
        }
    }

    /// <summary>The window's least size, as far as its screen's working area holds it inside the frame; shown, the window is
    /// fitted to its screen again where it stands, at its size as it is, grown to the least where smaller.</summary>
    public void HoldAtLeast(Size least)
    {
        Screen? screen = IsVisible ? ScreenOf(this) : Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        Size frame = Frame();
        Size held = screen is null ? least : new Size(Math.Min(least.Width, Math.Floor((screen.WorkingArea.Width / screen.Scaling) - frame.Width)),
            Math.Min(least.Height, Math.Floor((screen.WorkingArea.Height / screen.Scaling) - frame.Height)));
        if (held == new Size(MinWidth, MinHeight))
        {
            return;
        }
        (MinWidth, MinHeight) = (held.Width, held.Height);
        Refit(new Size(Math.Max(ClientSize.Width, MinWidth), Math.Max(ClientSize.Height, MinHeight)));
    }

    /// <summary>A shown window, neither maximized nor full screen, asking for a new size, kept where it stands but moved back
    /// onto its screen's area; one not yet shown is fitted as it opens.</summary>
    private void Refit(Size wanted)
    {
        if (!opened || Whole || ScreenOf(this) is not { } screen)
        {
            return;
        }
        if (!SizeToContent.HasFlag(SizeToContent.Width))
        {
            Width = wanted.Width;
        }
        if (!SizeToContent.HasFlag(SizeToContent.Height))
        {
            Height = wanted.Height;
        }
        Fit(screen.WorkingArea, screen.Scaling, screen.WorkingArea, Position, wanted);
    }

    /// <summary>An owner is given as the window shows, once its size is laid out (its content's, where it sizes to it) and
    /// before it is placed: it fits the owner's screen then, the first time it shows. The platform's first word of its
    /// state once shown ends the state it was asked to show in.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && opened)
        {
            asked = WindowState.Normal;
        }
        if (change.Property == OwnerProperty && change.NewValue is Window owner && !fitted && ScreenOf(owner) is { } screen)
        {
            fitted = true;
            PixelPoint? at = WindowStartupLocation == WindowStartupLocation.Manual ? Position : null;
            PixelRect over = WindowStartupLocation == WindowStartupLocation.CenterOwner ? FrameOf(owner) : screen.WorkingArea;
            // Placed by hand on a screen other than its owner's, it fits the screen it was placed on.
            Screen on = at is { } place ? Screens.ScreenFromPoint(place) ?? screen : screen;
            Fit(on.WorkingArea, on.Scaling, over, at, ClientSize);
        }
    }

    /// <summary>Once the window shows, the fit made with the frame guessed is made again with the frame the platform
    /// reports, or with none where it reports none yet.</summary>
    protected override void OnOpened(EventArgs e)
    {
        opened = true;
        // Opened maximized or full screen, or asked to, it keeps the bounds it was fitted to for when it is restored.
        if (Whole)
        {
            following = null;
        }
        if (following is { } fitting)
        {
            Fit(fitting, ClientSize);
            // X11's window manager gives the frame only once it has mapped the window: fitted again then.
            following = FrameSize is null ? fitting : null;
        }
        base.OnOpened(e);
        GiveKeysAsItOpens();
    }

    /// <summary>The platform reports the frame of a window shown with none reported: the window is fitted again with
    /// it, unless it has been maximized or minimized since.</summary>
    protected override void OnResized(WindowResizedEventArgs e)
    {
        base.OnResized(e);
        if (opened && following is { } fitting && FrameSize is not null && !Whole)
        {
            Fit(fitting, ClientSize);
        }
    }

    /// <summary>The size the window asks for before it is shown: its Width and Height, else its least.</summary>
    private Size Asked() => new(double.IsNaN(Width) ? MinWidth : Width, double.IsNaN(Height) ? MinHeight : Height);

    private void Fit(PixelRect area, double scaling, PixelRect over, PixelPoint? at, Size wanted) =>
        Fit(new Fitting(area, scaling, over, at), wanted);

    private void Fit(Fitting fitting, Size wanted)
    {
        following = opened ? null : fitting;
        (PixelRect area, double scaling, PixelRect over, PixelPoint? at) = fitting;
        Size frame = Frame();
        WindowFit.Fitted fit = WindowFit.Within(Box(area), scaling, (wanted.Width, wanted.Height), (MinWidth, MinHeight),
            (frame.Width, frame.Height), Box(over), at is { } place ? (place.X, place.Y) : null);
        Size size = new(fit.Width, fit.Height);
        if (size != wanted)
        {
            // Shown, it is laid out: a side it sizes to its content keeps to the area as that content changes.
            if (IsVisible)
            {
                MaxWidth = SizeToContent.HasFlag(SizeToContent.Width) ? Math.Min(MaxWidth, fit.Width) : MaxWidth;
                MaxHeight = SizeToContent.HasFlag(SizeToContent.Height) ? Math.Min(MaxHeight, fit.Height) : MaxHeight;
                ClientSize = size;
            }
            Width = double.IsNaN(Width) && SizeToContent.HasFlag(SizeToContent.Width) ? Width : fit.Width;
            Height = double.IsNaN(Height) && SizeToContent.HasFlag(SizeToContent.Height) ? Height : fit.Height;
        }
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(fit.X, fit.Y);
    }

    /// <summary>The most a system's frame adds round a window's client area (its title bar and borders), kept free for it
    /// before the window is shown, when the frame's own size is not yet known.</summary>
    private static readonly Size SystemFrame = new(16, 40);

    /// <summary>What the window's frame adds round its client area: once shown, what the platform reports, nothing
    /// where it reports no frame; before, nothing where its content takes the title bar's place, else the system's
    /// most.</summary>
    private Size Frame()
    {
        if (!opened)
        {
            return ExtendClientAreaToDecorationsHint ? default : SystemFrame;
        }
        Size reported = FrameSize ?? ClientSize;
        return new Size(Math.Max(0, reported.Width - ClientSize.Width), Math.Max(0, reported.Height - ClientSize.Height));
    }

    private static Screen? ScreenOf(Window window) =>
        window.Screens.ScreenFromWindow(window) ?? window.Screens.ScreenFromPoint(window.Position) ?? window.Screens.Primary;

    /// <summary>A shown window's frame in its screen's pixels.</summary>
    private static PixelRect FrameOf(Window window) =>
        new(window.Position, PixelSize.FromSize(window.FrameSize ?? window.ClientSize, window.DesktopScaling));

    private static WindowFit.Box Box(PixelRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>What a fit is made within: a working area at its scaling, what the window is centred over, and the
    /// place it keeps, if any.</summary>
    private sealed record Fitting(PixelRect Area, double Scaling, PixelRect Over, PixelPoint? At);
}
