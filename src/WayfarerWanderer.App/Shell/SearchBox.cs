// From Passenger d97d75a0f src/Passenger.App/SearchBox.cs, MIT (notices/Passenger/LICENSE).
// Cut: FilterMenu, a list's Sort and Filter inside the field, which Wayfarer has no copy of. Taken from v0.5.2
// (914d39e52): FindingIn and TakeKeys, by which Find gives a tool window's filter the keys; left at the stamp otherwise.
// Rename names that filter anew where one field narrows another list, in English literals.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell;

/// <summary>Every search field, made here alike: a tool window's filter, a dialog's or a page's search, the Welcome
/// screen's, each with a magnifier before its words, a name a screen reader says, its words at the dense step
/// (Shell.axaml's <c>TextBox.search</c>), and in a tool window's bar the room the bar gives it (<see cref="InBar"/>). A
/// popup that is itself a search (Go to File, Find in Files) takes its field from <see cref="InPopup"/>, with no
/// magnifier.</summary>
public static class SearchBox
{
    /// <summary>The room a search takes in a tool window's bar (<see cref="ToolFlow"/>): this least beside the bar's other
    /// parts, up to this most of what its row leaves.</summary>
    public static readonly ToolLayout.Fills InBar = new(140, 260);

    /// <summary>A search field named <paramref name="name"/> ("Search settings", "Filter files"), which its
    /// placeholder says too unless it is given words of its own.</summary>
    public static TextBox Of(string name, string? placeholder = null)
    {
        // Where a field's words start, so what lines up with a field's words lines up with a search's magnifier.
        PathIcon magnifier = new() { Width = 14, Height = 14, Margin = new Thickness(FieldInsets.Padding.Left, 0, 0, 0) };
        magnifier.Bind(PathIcon.DataProperty, magnifier.GetResourceObservable(IconKeys.Search));
        TextBox box = InPopup(name, placeholder ?? name);
        box.InnerLeftContent = magnifier;
        ToolFlow.SetFills(box, InBar);
        return box;
    }

    /// <summary>A tool window's filter, which Find's keys give the keys to while its window has them: its placeholder names
    /// those keys as the keymap in force gives them ("⌘F to filter"), or its name while no key runs Find.</summary>
    public static TextBox Finding(string name)
    {
        TextBox box = Of(name);
        Rename(box, name);
        return box;
    }

    /// <summary>A filter of Find's keys (<see cref="Finding"/>) named anew where it filters another list: its name, and
    /// its placeholder ("⌘F to filter", or <paramref name="name"/> while no key runs Find; "Filter" where those words
    /// would end in an ellipsis).</summary>
    public static void Rename(TextBox filter, string name)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        AutomationProperties.SetName(filter, name);
        ActionTips.SetWords(filter, AppActions.Find, keys => keys is null ? name : $"{keys} to filter", _ => "Filter");
    }

    public static TextBox Searching(string name)
    {
        TextBox box = Of(name);
        ActionTips.SetWords(box, AppActions.Find, keys => ActionTips.Named(name, keys), _ => name);
        return box;
    }

    /// <summary>The filter of Find's keys (<see cref="Finding"/>) showing in <paramref name="view"/> (a tool window's) that
    /// the part of it with the keys (<paramref name="keys"/>) is in, as a side panel's is (the Git log's branches); else its
    /// first: null where none shows, so Find's keys go elsewhere.</summary>
    public static TextBox? FindingIn(Visual view, Visual? keys = null)
    {
        List<TextBox> showing = [.. PaneSplit.MainFirst(view.GetVisualDescendants().OfType<TextBox>()
            .Where(box => ActionTips.ActionOf(box) == AppActions.Find && box.IsEffectivelyVisible && box.IsEffectivelyEnabled))];
        for (Visual? part = showing.Count > 1 ? keys : null; part is not null && part != view; part = part.GetVisualParent())
        {
            if (showing.FirstOrDefault(box => box == part || part.IsVisualAncestorOf(box)) is { } near)
            {
                return near;
            }
        }
        return showing.FirstOrDefault();
    }

    /// <summary>Gives the filter of Find's keys the keys, its text chosen, so what is typed next filters anew.</summary>
    public static void TakeKeys(TextBox filter)
    {
        filter.Focus();
        filter.SelectAll();
    }

    /// <summary>The field of a popup that is a search, named <paramref name="name"/> (its title), its placeholder saying
    /// what it finds.</summary>
    public static TextBox InPopup(string name, string placeholder)
    {
        TextBox box = new() { Classes = { StyleClasses.Search }, PlaceholderText = placeholder };
        AutomationProperties.SetName(box, name);
        return box;
    }
}
