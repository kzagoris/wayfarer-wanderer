// From Passenger 018932bc src/Passenger.App/ToolWindows/ListFilter.cs, MIT (notices/Passenger/LICENSE): Enter's act given
// by the caller, as Wayfarer's ListKeys has no Enter of its own to run; the late-landing filter (the Explorer's) keeps its
// own keys and takes only the words typed on its rows (TypedOn). The overload over several lists is cherry-picked
// behaviour from Passenger PR #3264 (the filter narrows whichever list is shown), adapted to that same Enter act.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>A tool window's filter over the list it narrows, one piece in every tool window. Down gives the list the keys on
/// its chosen row, else the first it offers; Enter does that and then what the list's Enter does; Escape empties it and
/// gives the list back its keys (on its chosen row, else its first). Words typed on the list go on in the filter, which
/// takes the keys. One filter may narrow whichever of several lists is showing.</summary>
public static class ListFilter
{
    /// <summary>Gives <paramref name="filter"/> its keys over <paramref name="list"/>: <paramref name="first"/> the row the
    /// keys go to where none is chosen (else the first row), <paramref name="enter"/> what the list's Enter does on its
    /// chosen row.</summary>
    public static void Over(TextBox filter, ListBox list, Func<object?>? first = null, Action? enter = null) =>
        Over(filter, [list], () => list, first, enter);

    /// <summary>As <see cref="Over(TextBox, ListBox, Func{object?}?, Action?)"/>, for a filter over whichever of
    /// <paramref name="lists"/> <paramref name="shown"/> says it narrows now. Words typed on any of the lists go on in
    /// the filter.</summary>
    public static void Over(TextBox filter, IReadOnlyList<ListBox> lists, Func<ListBox> shown, Func<object?>? first = null, Action? enter = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(shown);
        filter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }
            switch (e.Key)
            {
                case Key.Down or Key.Enter:
                    ListBox list = shown();
                    if (list.ItemCount > 0)
                    {
                        e.Handled = true;
                        Take(list, first);
                        if (e.Key == Key.Enter)
                        {
                            enter?.Invoke();
                        }
                    }
                    break;
                case Key.Escape when filter.Text is { Length: > 0 }:
                    e.Handled = true;
                    filter.Text = string.Empty;
                    // Once the list has followed the emptied filter, which it hears a moment after: on its chosen row, else its first.
                    UiThread.Post(() =>
                    {
                        if (filter.IsKeyboardFocusWithin)
                        {
                            ListKeys.Hold(shown(), chooseFirst: true);
                        }
                    });
                    break;
            }
        }, RoutingStrategies.Tunnel);
        foreach (ListBox list in lists)
        {
            TypedOn(filter, list);
        }
    }

    /// <summary>Gives <paramref name="filter"/> its keys over a grid of a tool window's rows (<see cref="Tables.CellGrid.Under"/>),
    /// as over a list: Down gives the grid the keys on its chosen row, else its first; Enter does that and acts on the row;
    /// Escape empties the filter and gives the grid back its keys; words typed on the grid go on in the filter.</summary>
    public static void Over(TextBox filter, Tables.CellGrid grid, Action? enter = null) =>
        Over(filter, [grid], () => grid, enter);

    /// <summary>Gives <paramref name="filter"/> its keys over whichever of <paramref name="views"/> (grids or lists)
    /// <paramref name="shown"/> says it narrows now; words typed on any go on in the filter.</summary>
    public static void Over(TextBox filter, IReadOnlyList<Control> views, Func<Control> shown, Action? enter = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(shown);
        filter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }
            Control active = shown();
            switch (e.Key)
            {
                case Key.Down or Key.Enter:
                    if (active is Tables.CellGrid { Table.RowCount: > 0 } grid)
                    {
                        e.Handled = true;
                        grid.HoldKeys();
                        if (e.Key == Key.Enter)
                        {
                            if (enter is not null)
                            {
                                enter();
                            }
                            else
                            {
                                grid.ActOnChosen();
                            }
                        }
                    }
                    else if (active is ListBox { ItemCount: > 0 } list)
                    {
                        e.Handled = true;
                        Take(list, null);
                        if (e.Key == Key.Enter)
                        {
                            enter?.Invoke();
                        }
                    }
                    break;
                case Key.Escape when filter.Text is { Length: > 0 }:
                    e.Handled = true;
                    filter.Text = string.Empty;
                    UiThread.Post(() =>
                    {
                        if (!filter.IsKeyboardFocusWithin)
                        {
                            return;
                        }
                        if (shown() is Tables.CellGrid g)
                        {
                            g.HoldKeys();
                        }
                        else if (shown() is ListBox l)
                        {
                            ListKeys.Hold(l, chooseFirst: true);
                        }
                    });
                    break;
            }
        }, RoutingStrategies.Tunnel);
        foreach (Control view in views)
        {
            if (view is Tables.CellGrid grid)
            {
                grid.AddHandler(InputElement.TextInputEvent, (_, e) =>
                {
                    if (e.Text is { Length: > 0 } text && !char.IsWhiteSpace(text[0]) && !text.Any(char.IsControl) && filter.IsEffectivelyVisible && filter.IsEffectivelyEnabled)
                    {
                        filter.Focus();
                        filter.Text = (filter.Text ?? string.Empty) + e.Text;
                        filter.CaretIndex = filter.Text.Length;
                        e.Handled = true;
                    }
                }, RoutingStrategies.Tunnel);
            }
            else if (view is ListBox list)
            {
                TypedOn(filter, list);
            }
        }
    }

    /// <summary>Words typed on <paramref name="list"/> go on in <paramref name="filter"/>, which takes the keys.</summary>
    public static void TypedOn(TextBox filter, ListBox list) =>
        list.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (Typed(list, filter, e))
            {
                filter.Focus();
                filter.Text = (filter.Text ?? string.Empty) + e.Text;
                filter.CaretIndex = filter.Text.Length;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

    /// <summary>Whether text typed on the list is the filter's: words, not a Space that chooses a row, typed on the list or
    /// a row of it rather than a field of a row's own, while the filter is there to take them.</summary>
    private static bool Typed(ListBox list, TextBox filter, TextInputEventArgs e) =>
        e.Text is { Length: > 0 } text && !char.IsWhiteSpace(text[0]) && !text.Any(char.IsControl)
        && (ReferenceEquals(e.Source, list) || (e.Source is Control row && ItemsControl.ItemsControlFromItemContainer(row) == list))
        && filter.IsEffectivelyVisible && filter.IsEffectivelyEnabled;

    /// <summary>The list's chosen row, else <paramref name="first"/>'s, else its first, given the keys.</summary>
    private static void Take(ListBox list, Func<object?>? first)
    {
        if (list.SelectedItem is null && first?.Invoke() is { } row)
        {
            list.SelectedItem = row;
        }
        ListKeys.Hold(list, chooseFirst: true);
    }
}
