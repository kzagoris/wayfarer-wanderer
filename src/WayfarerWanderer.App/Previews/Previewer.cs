using System.Diagnostics;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Previews;

/// <summary>A previewer under <c>jvm/</c> the window can start: its name, where its staged jar is found and the command
/// that runs it on a module. FXML, forms and Compose differ only in these, so one process host serves all three.</summary>
public sealed record Previewer(
    string Name,
    Func<string?> Locate,
    Func<JvmModule, string, (ProcessStartInfo? Start, string? WhyNot)> Command)
{
    public static Previewer Fxml { get; } = new("FXML previewer", FxmlPreviewer.Locate, FxmlPreviewer.Command);

    public static Previewer Form { get; } = new("form previewer", FormPreviewer.Locate, (module, jar) => FormPreviewer.Command(module, jar));

    public static Previewer Compose { get; } = new("Compose previewer", ComposePreviewer.Locate, ComposePreviewer.Command);
}
