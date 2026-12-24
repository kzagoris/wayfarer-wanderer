// From Passenger 32c967849 src/Passenger.App/Tables/GridPlace.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Avalonia;
using Avalonia.Controls;
using WayfarerWanderer.App.Shell.ToolWindows;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Tables;

/// <summary>Where a grid stands on its page, one way for every grid in an editor tab (a database table's):
/// the grid, or in its place on the editor's ground why it holds none (its table being read, refused or failed to read),
/// the place then taking the keys, so none reach what lies under it, and handing them to the grid once it shows.</summary>
public sealed class GridPlace : Panel
{
    private readonly EmptyState why = new() { IsVisible = false };

    public GridPlace(CellGrid grid)
    {
        Grid = grid;
        Focusable = true;
        Children.Add(grid);
        Children.Add(why);
        this.Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Editor_Background));
    }

    public CellGrid Grid { get; }

    /// <summary>What the place says in the grid's place, null while the grid shows.</summary>
    public string? Said => why.IsVisible ? why.Text : null;

    /// <summary>The grid shown (<paramref name="grid"/>), taking the keys where the place held them; else in its place why
    /// there is none (<paramref name="none"/>, nothing for null).</summary>
    public void Show(bool grid, string? none)
    {
        why.Text = grid ? null : none;
        why.IsVisible = !grid;
        Grid.IsVisible = grid;
        if (IsFocused && grid)
        {
            Grid.Focus();
        }
    }

    /// <summary>Gives the keys to the grid, else to the place while it holds none.</summary>
    public void TakeKeys()
    {
        if (Grid.IsVisible)
        {
            Grid.Focus();
        }
        else
        {
            Focus();
        }
    }
}
