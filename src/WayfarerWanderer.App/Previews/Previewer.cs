using System.Diagnostics;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Previews;

/// <summary>A previewer under <c>jvm/</c> the window can start: its name, where its staged jar is found and the command
/// that runs it on a module. FXML, forms and Compose differ only in these, so one process host serves all three.</summary>
public sealed record Previewer(
    string Name,
    Func<string?> Locate,
    Func<JvmModule, JvmSourceSet?, string, (ProcessStartInfo? Start, string? WhyNot)> Command)
{
    public static Previewer Fxml { get; } = new("FXML previewer", FxmlPreviewer.Locate, (module, set, jar) => FxmlPreviewer.Command(module, jar, set));

    public static Previewer Form { get; } = new("form previewer", FormPreviewer.Locate, (module, set, jar) => FormPreviewer.Command(module, jar, set));

    public static Previewer Compose { get; } = new("Compose previewer", ComposePreviewer.Locate, (module, set, jar) => ComposePreviewer.Command(module, jar, set));
}
