// From Passenger 32c96784 src/Passenger.App/MenuKeys.cs, MIT (notices/Passenger/LICENSE): heard by each window once what has
// the keys and the window's keymap have passed the key on (Passenger's keymap hears it first), so a keymap that gives
// Shift+F10 to another action keeps it; with where a menu made as it is asked for stands (PlaceAsked), and what says
// a place has one (Offers).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell;

/// <summary>The menu of what has the keys, opened from the keys one way in every window and dialog: by the menu key, by
/// Shift+F10 and by Show Context Menu's own keys and name. It opens as the key goes down and stays as it is let go, at the
/// caret or under the chosen row, its first item that can run taking the keys, which go back as it closes. Of the UI
/// thread.</summary>
internal static class MenuKeys
{
    /// <summary>Why Show Context Menu does nothing where what has the keys has no menu.</summary>
    public const string NoMenu = "There is no menu here";

    /// <summary>Whether a control makes its menu as it is asked for one (<see cref="Control.ContextRequested"/>), having no
    /// <see cref="Control.ContextMenu"/> to tell it by.</summary>
    public static readonly AttachedProperty<bool> MakesMenuProperty = AvaloniaProperty.RegisterAttached<Control, bool>("MakesMenu", typeof(MenuKeys));

    /// <summary>What a menu is being asked of by the keys, so the one that opens is theirs; null while none is.</summary>
    private static Control? asked;

    /// <summary>Has every window but the main one, whose keymap comes first (<see cref="Asks"/>), open the menu of what has
    /// the keys, and every menu the keys open give its first item the keys. Added once.</summary>
    public static void Install()
    {
        InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) =>
        {
            if (window is not EditorWindow && !e.Handled && Asks(e))
            {
                Press(e);
            }
        });
        InputElement.GotFocusEvent.AddClassHandler<MenuBase>((menu, _) =>
        {
            if (asked is not null)
            {
                // Posted: its items are laid out by then.
                Dispatcher.UIThread.Post(() => TakeFirst(menu.GetLogicalChildren()));
            }
        }, handledEventsToo: true);
    }

    /// <summary>Takes from the platform its own keys for a control's menu, by which Avalonia opens one, and closes any open,
    /// as the key is let go: the release of the key that opened a menu here closed it at once.</summary>
    public static void TakeFrom(Application app) => app.PlatformSettings?.HotkeyConfiguration.OpenContextMenu.Clear();

    /// <summary>Whether a key asks for a menu: the menu key, Shift+F10, or the keymap's own keys for Show Context Menu. A
    /// window with a keymap asks it first, as it may give Shift+F10 to another action (IntelliJ IDEA's Run).</summary>
    public static bool Asks(KeyEventArgs e) =>
        e is { Key: Key.Apps, KeyModifiers: KeyModifiers.None } or { Key: Key.F10, KeyModifiers: KeyModifiers.Shift } || AppActions.Presses(AppActions.ShowContextMenu, e);

    /// <summary>A key that asks for a menu, pressed: that of what has the keys opens. In a menu it does nothing, as the key
    /// that opened it repeats while it is held.</summary>
    public static void Press(KeyEventArgs e) => e.Handled = e.Source is MenuBase or MenuItem || Open(e.Source);

    /// <summary>Whether what has the keys, or what it is in, has a menu to open.</summary>
    public static bool Offers(object? focused) => focused is CodeEditor || focused is Control control && control.GetSelfAndVisualAncestors().OfType<Control>()
        .Any(c => c.ContextMenu is not null || c.ContextFlyout is not null || c.GetValue(MakesMenuProperty));

    /// <summary>Opens the menu of what has the keys, whichever window it is in; false where it has none.</summary>
    public static bool Open(object? focused)
    {
        if (focused is not Control control)
        {
            return false;
        }
        asked = control;
        try
        {
            if (control is CodeEditor editor)
            {
                editor.RequestContextMenu();
                return true;
            }
            return Ask(control);
        }
        finally
        {
            asked = null;
        }
    }

    /// <summary>Stands a menu its place makes as it is asked for under what has the keys, where the keys ask for it; one the
    /// pointer asks for stays at the pointer.</summary>
    public static void PlaceAsked(ContextMenu menu)
    {
        if (asked is { } control)
        {
            ListMenus.PlaceForKeys(menu, Row(control));
        }
    }

    /// <summary>The first of a menu's items that can run takes the keys, its ring showing, as the arrows give them.</summary>
    private static void TakeFirst(IEnumerable<object?> items)
    {
        if (items.OfType<MenuItem>().FirstOrDefault(i => i.IsEffectivelyEnabled) is not { } first)
        {
            return;
        }
        if (first.IsFocused)
        {
            // Keys given to what has them change nothing: let go of first, so the ring shows.
            TopLevel.GetTopLevel(first)?.FocusManager?.Focus(null);
        }
        first.Focus(NavigationMethod.Tab);
    }

    /// <summary>Asks a control for its menu, its own or its list's placed where the keys are; one its owner makes is placed
    /// there by its owner.</summary>
    private static bool Ask(Control control)
    {
        Control? owner = control.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.ContextMenu is not null || c.ContextFlyout is not null);
        Action? back = owner switch
        {
            { ContextMenu: { } menu } => ListMenus.PlaceForKeys(menu, Row(control)),
            { ContextFlyout: PopupFlyoutBase flyout } => Place(flyout, owner),
            _ => null,
        };
        ContextRequestedEventArgs request = new();
        control.RaiseEvent(request);
        if (owner is not { ContextMenu.IsOpen: true } and not { ContextFlyout.IsOpen: true })
        {
            back?.Invoke();
        }
        return request.Handled;
    }

    /// <summary>What a menu stands under: a tree's row alone, not the rows below it that its item holds too.</summary>
    private static Control Row(Control control) => control is TreeViewItem
        ? control.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "PART_LayoutRoot") ?? control
        : control;

    /// <summary>Stands a control's flyout under its caret, where it is a field, else under its start. Gives what puts it back
    /// as it stood, run as it closes too.</summary>
    private static Action Place(PopupFlyoutBase flyout, Control control)
    {
        (PlacementMode Placement, double Across, double Down) was = (flyout.Placement, flyout.HorizontalOffset, flyout.VerticalOffset);
        Point at = (control as TextBox)?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { } typed
            && typed.TranslatePoint(typed.TextLayout.HitTestTextPosition(typed.CaretIndex).BottomLeft, control) is { } caret ? caret : new Point(0, control.Bounds.Height);
        flyout.Placement = PlacementMode.BottomEdgeAlignedLeft;
        (flyout.HorizontalOffset, flyout.VerticalOffset) = (at.X, at.Y - control.Bounds.Height);
        flyout.Closed += Closed;
        return Back;

        void Closed(object? sender, EventArgs e) => Back();

        void Back()
        {
            flyout.Closed -= Closed;
            (flyout.Placement, flyout.HorizontalOffset, flyout.VerticalOffset) = was;
        }
    }
}
