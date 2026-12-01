using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// A .fxml file for the FXML previewer (<c>jvm/fxml-previewer</c>) to draw, on Passenger's preview wire
/// (<see cref="PreviewWire"/>): the file's path and text as they stand, the scale its pane's window draws at, and the
/// folders its project keeps resources in besides the classpath (a module's build output first, then its resource
/// roots), where names the file refers to (<c>@styles.css</c>, an included file) are looked for when they are not beside
/// it. The previewer's Java end reads it in <c>Wire.java</c>; the golden examples under <c>jvm/fxml-previewer/protocol</c>
/// are read by the tests of both ends.
/// </summary>
public sealed record FxmlPreviewRequest : PreviewRequest
{
    public IReadOnlyList<string>? ResourceRoots { get; init; }
}

/// <summary>The FXML previewer's staged jar. It runs on the project's JDK with the project's runtime classpath after
/// it (<c>java -cp fxml-previewer.jar&lt;sep&gt;&lt;classpath&gt; wayfarer.preview.FxmlPreviewMain</c>), so it draws with
/// the project's own JavaFX and controls.</summary>
public static class FxmlPreviewer
{
    public const string MainClass = "wayfarer.preview.FxmlPreviewMain";

    /// <summary>The previewer's jar beside the app (<c>fxml-previewer/fxml-previewer.jar</c>), else under the repository's
    /// <c>artifacts/fxml-previewer</c> above the app; null when none is found.</summary>
    public static string? Locate()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "fxml-previewer", "fxml-previewer.jar");
        if (File.Exists(beside))
        {
            return beside;
        }
        // A development build run from the repository: only the repository's own stage, found by its solution file.
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "WayfarerWanderer.slnx")))
            {
                string staged = Path.Combine(folder.FullName, "artifacts", "fxml-previewer", "fxml-previewer.jar");
                return File.Exists(staged) ? staged : null;
            }
        }
        return null;
    }
}
