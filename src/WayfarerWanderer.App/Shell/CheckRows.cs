// From Passenger 72f86ac4 src/Passenger.App/CheckRows.cs, MIT (notices/Passenger/LICENSE): the project's icon
// before a row's name (ProjectLabel) cut, Wayfarer offering no check rows of .NET projects or backing services.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace WayfarerWanderer.App.Shell;

/// <summary>A choice a list of check rows offers (<see cref="CheckRows.Of"/>): its name, what it is, whether it is
/// checked, and whether it can be.</summary>
public interface ICheckChoice
{
    string Name { get; }

    string Detail { get; }

    bool CanChoose { get; }

    bool IsChosen { get; set; }
}

/// <summary>A choice a list of check rows offers, with what it stands for, checked while it is to be taken.</summary>
public sealed class CheckChoice(string name, string detail, bool chosen, object value) : Observable, ICheckChoice
{
    private bool isChosen = chosen;

    public string Name { get; } = name;

    public string Detail { get; } = detail;

    public bool CanChoose => true;

    public object Value { get; } = value;

    public bool IsChosen
    {
        get => isChosen;
        set => Set(ref isChosen, value);
    }
}

/// <summary>A row a person checks or clears, at least as tall as every list's row (<see cref="ListRow.Height"/>): its box
/// at its start, centred in it, then what it names, and what it is beside the name where it fits whole, else under it,
/// wrapping (<see cref="WrappingWords"/>), so a longer language loses none of it.</summary>
public static class CheckRows
{
    /// <summary>A list of check rows over its choices, one row a choice: Space checks or clears the chosen row, Enter does
    /// what <paramref name="enter"/> does where given (the dialog's default button), a click on a box checks its own.</summary>
    public static ListBox List(IEnumerable<ICheckChoice> choices, Action? enter = null)
    {
        RowList list = new() { Classes = { StyleClasses.Tree }, ItemsSource = choices };
        ReusedRows.Use(list, Of);
        ListKeys.Act(list, new ListActs
        {
            Enter = enter,
            Keys = e =>
            {
                if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || list.SelectedItem is not ICheckChoice { CanChoose: true } choice)
                {
                    return false;
                }
                choice.IsChosen = !choice.IsChosen;
                return true;
            },
        });
        return list;
    }

    /// <summary>The box of a list's row (<see cref="List"/>) by its place, the row brought into view; null where it lists
    /// no row there.</summary>
    public static CheckBox? BoxOf(ListBox list, int at)
    {
        list.ScrollIntoView(at);
        list.UpdateLayout();
        return list.ContainerFromIndex(at)?.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault();
    }

    /// <summary>A row's box: centred in the row, as wide as its glyph.</summary>
    public static CheckBox Box() => new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };

    /// <summary>A list's row for whichever choice the list hands its container: its box, which follows the choice while
    /// shown and checks the one it shows, never taking the keys from the list; its name; and what it is, muted. One that
    /// cannot be chosen is greyed, its box with it.</summary>
    public static Control Of()
    {
        CheckBox check = Box();
        check.Focusable = false;
        // A row of one line stays as tall as every list's, whatever height the box asks.
        check.MinHeight = 0;
        check.MaxHeight = ListRow.Height;
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock detail = new WrappingWords { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(check, Dock.Left);
        // The detail goes under the name, as wide as the row, where it has no room beside it whole.
        ToolWindows.ToolFlow words = new() { Spacing = Gaps.Wide, VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } };
        DockPanel row = new() { MinHeight = ListRow.Height, Margin = new Thickness(Gaps.Small, 0), Children = { check, words } };
        AutomationProperties.SetLabeledBy(row, name);
        RowPeer.Ticks(row, check);
        bool setting = false;
        check.IsCheckedChanged += (_, _) =>
        {
            if (!setting && row.DataContext is ICheckChoice choice)
            {
                choice.IsChosen = check.IsChecked == true;
            }
        };
        return row.Showing<ICheckChoice>(choice =>
        {
            setting = true;
            check.IsChecked = choice.IsChosen;
            check.IsEnabled = choice.CanChoose;
            setting = false;
            name.Text = choice.Name;
            detail.Text = choice.Detail;
            ListRow.Dim(row, !choice.CanChoose);
        });
    }
}
