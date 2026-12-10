// From Passenger 914d39e52 src/Passenger.App/ToolWindows/StructureView.cs, MIT (notices/Passenger/LICENSE): English literals
// in place of Words; handed its rows by the window (the language servers' outline the navigation bar is given, or a
// Markdown, JSON or XML file's own, FileOutlines) rather than asking a FileOutline itself; File Structure's rows.
using Avalonia;
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>The Structure window: the active file's outline (a Java or Kotlin file's types and members, a Markdown file's
/// headings, a JSON file's members, an XML file's elements), indented, the member the caret is in chosen as it moves. A click
/// or Enter goes to a member, the editor taking the keys; moving onto one with the keys goes there too, the keys staying in
/// the list. A file with no outline, or none yet, says why. The window hands it its rows (<see cref="Show"/>) while it is
/// shown (<see cref="IsShown"/>).</summary>
public sealed class StructureView : DockPanel
{
    private readonly ListBox list;
    private readonly EmptyState placeholder;
    private readonly EmptyState unoutlined;
    private bool choosing;

    public StructureView()
    {
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
        };
        ReusedRows.Use(list, SymbolPopup.ReusedRow);
        list.SelectionChanged += (_, _) =>
        {
            if (!choosing && list.SelectedItem is SymbolRow row && list.IsKeyboardFocusWithin)
            {
                PeekRequested?.Invoke(this, row);
            }
        };
        list.Tapped += (_, _) => GoToChosen();
        ListKeys.Act(list, new ListActs { Open = GoToChosen, Source = GoToChosen });
        placeholder = new EmptyState("The structure of the file shown is shown here");
        placeholder.Offer(AppActions.GoToFile, "Go to File…");
        placeholder.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        unoutlined = new EmptyState { IsVisible = false };
        ListMenus.Attach(list, () => list.SelectedItem is not SymbolRow chosen ? [] :
        [
            ListMenus.Source(() => GoToRequested?.Invoke(this, chosen)),
            ListMenus.Item("Copy Name", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.Name))),
        ]);
        Children.Add(new Panel { Children = { list, placeholder, unoutlined } });
    }

    /// <summary>A member to go to, the editor taking the keys: a click, Enter, F4 or the row's menu.</summary>
    public event EventHandler<SymbolRow>? GoToRequested;

    /// <summary>A member moved onto with the keys, to show in the editor while the keys stay in the list.</summary>
    public event EventHandler<SymbolRow>? PeekRequested;

    /// <summary>An action its empty state's link asks the window for.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Shown or hidden: its place opened or closed, or moved.</summary>
    public event EventHandler<bool>? ShownChanged;

    /// <summary>In the visual tree, as a tool window's content is only while it is open in its place or its own window.</summary>
    public bool IsShown { get; private set; }

    /// <summary>The file whose outline the rows are, or null.</summary>
    public string? Outlined { get; private set; }

    public IReadOnlyList<SymbolRow> Rows => list.ItemsSource as IReadOnlyList<SymbolRow> ?? [];

    public SymbolRow? Selected => list.SelectedItem as SymbolRow;

    /// <summary>What the window says over its rows when it lists none: no file is shown, or why the file shown has no
    /// outline (yet).</summary>
    public string? Said => unoutlined.IsVisible ? unoutlined.Text : placeholder.IsVisible ? placeholder.Text : null;

    /// <summary>Lists a file's outline, choosing the member the caret is in; with <paramref name="path"/> null, no file is
    /// shown. <paramref name="why"/> says why it lists no rows, where it says.</summary>
    public void Show(string? path, IReadOnlyList<SymbolRow> rows, string? why, TextPosition? caret = null)
    {
        Outlined = path;
        if (!ReferenceEquals(rows, list.ItemsSource))
        {
            choosing = true;
            list.ItemsSource = rows;
            choosing = false;
        }
        unoutlined.Text = why;
        unoutlined.IsVisible = why is not null;
        placeholder.IsVisible = path is null && why is null;
        if (caret is { } at)
        {
            FollowCaret(at);
        }
    }

    /// <summary>The caret moved: the innermost member it is in is chosen, without going anywhere; left as it is while the
    /// keys are in the list, which moved it there.</summary>
    public void FollowCaret(TextPosition caret)
    {
        if (list.IsKeyboardFocusWithin)
        {
            return;
        }
        ChooseAt(Innermost(Rows, caret));
    }

    /// <summary>The last row in the file's order holding a place (<see cref="SymbolRow.Holds"/>: to the column where its
    /// range is known, so of siblings sharing a line the one the place is in), which is its innermost; -1 with none.</summary>
    public static int Innermost(IReadOnlyList<SymbolRow> rows, TextPosition caret)
    {
        int found = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Holds(caret))
            {
                found = i;
            }
        }
        return found;
    }

    /// <summary>Chooses a row, as a click does, without going to it.</summary>
    public void Select(SymbolRow row) => ChooseAt(Rows.ToList().IndexOf(row));

    /// <summary>Goes to the chosen row's member, as Enter does.</summary>
    public void GoToChosen()
    {
        if (list.SelectedItem is SymbolRow row)
        {
            GoToRequested?.Invoke(this, row);
        }
    }

    /// <summary>The list given the keys, its chosen row's.</summary>
    public void FocusRows() => list.Focus();

    private void ChooseAt(int index)
    {
        choosing = true;
        list.SelectedIndex = index;
        if (index >= 0)
        {
            list.ScrollIntoView(index);
        }
        choosing = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        IsShown = true;
        ShownChanged?.Invoke(this, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        IsShown = false;
        ShownChanged?.Invoke(this, false);
    }
}
