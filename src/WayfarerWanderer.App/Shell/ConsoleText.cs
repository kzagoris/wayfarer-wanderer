// After Passenger 018932bc src/Passenger.App/ToolWindows/OutputView.cs (SizeKey, UseSize, FollowSize), MIT
// (notices/Passenger/LICENSE): Wayfarer's consoles are a terminal view, a list and a text box, not OutputView's editor.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace WayfarerWanderer.App.Shell;

/// <summary>The consoles' text size in force (<see cref="Settings.AppSettings.ConsoleSize"/>): one application resource
/// the Run and Debug consoles, the Build window's output and a test's output follow, put there by the settings store with
/// the fonts, so a change reaches every open console at once and every console made later.</summary>
public static class ConsoleText
{
    /// <summary>The application's resource holding the consoles' text size in force.</summary>
    public const string SizeKey = "Wayfarer.ConsoleFontSize";

    /// <summary>Puts a text size in force for every console's text.</summary>
    public static void UseSize(Application app, double size) => app.Resources[SizeKey] = size;

    /// <summary>Has a control showing a console's text take the consoles' size in force through <paramref name="property"/>,
    /// the code's own size until one is put in force; a style's priority, so the control's own setting of it still wins.</summary>
    public static void FollowSize(Control control, StyledProperty<double> property) =>
        control.Bind(property, control.GetResourceObservable(SizeKey, found => found is double size ? size : Settings.AppSettings.OwnCodeSize), BindingPriority.Style);
}
