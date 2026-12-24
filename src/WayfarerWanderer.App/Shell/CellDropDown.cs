// From Passenger 32c967849 src/Passenger.App/CellDropDown.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
namespace WayfarerWanderer.App.Shell;

/// <summary>A table's drop-down cell (a parameter's modifier, a run part's action, a compose service's project), flat as the
/// text cells beside it until the pointer is over it (Shell.axaml's <c>ComboBox.cell</c>).</summary>
public class CellDropDown : DropDown
{
    public CellDropDown() => Classes.Add(StyleClasses.Cell);
}
