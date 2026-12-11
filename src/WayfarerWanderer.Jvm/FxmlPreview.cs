using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// A .fxml file for the FXML previewer (<c>jvm/fxml-previewer</c>) to draw, on Passenger's preview wire
/// (<see cref="PreviewWire"/>): the file's path and text as they stand, the scale its pane's window draws at, and the
/// folders its project keeps resources in besides the classpath (a module's build output first, then its resource
/// roots), where names the file refers to (<c>@styles.css</c>, an included file) are looked for when they are not beside
/// it, and the design size the pane asks for (<see cref="Width"/>, <see cref="Height"/>; null for the root's own). The
/// previewer's Java end reads it in <c>Wire.java</c>; the golden examples under <c>jvm/fxml-previewer/protocol</c> are read
/// by the tests of both ends.
/// </summary>
public sealed record FxmlPreviewRequest : PreviewRequest
{
    public IReadOnlyList<string>? ResourceRoots { get; init; }

    /// <summary>The width to lay the design out at, in its units; null for the root's own.</summary>
    public double? Width { get; init; }

    /// <summary>The height to lay the design out at, in its units; null for the root's own.</summary>
    public double? Height { get; init; }
}

/// <summary>The FXML previewer's staged jar. It runs on the project's JDK with the project's runtime classpath after
/// it (<c>java -cp fxml-previewer.jar&lt;sep&gt;&lt;classpath&gt; wayfarer.preview.FxmlPreviewMain</c>), so it draws with
/// the project's own JavaFX and controls.</summary>
public static class FxmlPreviewer
{
    public const string MainClass = "wayfarer.preview.FxmlPreviewMain";

    /// <summary>The previewer's command for a module (<see cref="JvmPreviewers.Command"/>). JavaFX stays on the plain
    /// classpath, as the previewer is tested with (it says on standard error that this is unsupported, and draws). Null,
    /// with why, for a module without a JDK or a classpath.</summary>
    public static (ProcessStartInfo? Start, string? WhyNot) Command(JvmModule module, string jar) =>
        JvmPreviewers.Command(module, jar, MainClass, []);

    /// <summary>The folders a module's resources are found in besides the classpath: its main outputs, then its main
    /// resource roots, where the previewer reads what a file names (<c>@styles.css</c>) when it is not beside it.</summary>
    public static IReadOnlyList<string> ResourceRoots(JvmModule module) =>
    [
        .. (module.SourceSet("main")?.Outputs ?? []).Where(Path.IsPathFullyQualified),
        .. module.SourceRoots.Where(root => root.Kind == JvmSourceKind.MainResources).Select(root => root.Path),
    ];

    /// <summary>The previewer's jar beside the app (<c>fxml-previewer/fxml-previewer.jar</c>), else under the repository's
    /// <c>artifacts/fxml-previewer</c> above the app; null when none is found.</summary>
    public static string? Locate() => JvmPreviewers.Locate("fxml-previewer");
}

/// <summary>What the previewers under <c>jvm/</c> (FXML's, Compose's, forms') share: their command on a module's JDK and
/// classpath, and where their staged jar is found.</summary>
public static class JvmPreviewers
{
    /// <summary>A previewer's command for a module: <c>java</c> of its runtime JDK (else its compile or import JDK) with
    /// <paramref name="options"/>, then the jar, the module's runtime classpath (else its compile classpath) and its main
    /// outputs on disk, in the module's folder. Null, with why, for a module without a JDK or a classpath.</summary>
    public static (ProcessStartInfo? Start, string? WhyNot) Command(JvmModule module, string jar, string mainClass, IReadOnlyList<string> options)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(options);
        string? home = new[] { module.RuntimeToolchain.Home, module.CompileToolchain.Home, module.ImportToolchain.Home }
            .FirstOrDefault(found => !string.IsNullOrWhiteSpace(found));
        if (home is null)
        {
            return (null, $"{module.Name} has no JDK to draw the preview with");
        }
        IReadOnlyList<string> classpath = module.Classpath.Runtime.Count > 0 ? module.Classpath.Runtime : module.Classpath.Compile;
        if (classpath.Count == 0)
        {
            return (null, $"{module.Name} has no classpath yet: build it or reload the project");
        }
        string java = Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        string path = string.Join(Path.PathSeparator, [jar, .. DirectJvmLaunchAdapter.WithMainOutputs(module, classpath)]);
        return (ChildProcesses.Command(java, [.. HelperFolders.JvmOptions(), .. options, "-cp", path, mainClass], module.Root), null);
    }

    /// <summary>A previewer's jar beside the app (<c>name/name.jar</c>), else under the repository's
    /// <c>artifacts/name</c> above the app; null when none is found.</summary>
    public static string? Locate(string name)
    {
        string beside = Path.Combine(AppContext.BaseDirectory, name, name + ".jar");
        if (File.Exists(beside))
        {
            return beside;
        }
        // A development build run from the repository: only the repository's own stage, found by its solution file.
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "WayfarerWanderer.slnx")))
            {
                string staged = Path.Combine(folder.FullName, "artifacts", name, name + ".jar");
                return File.Exists(staged) ? staged : null;
            }
        }
        return null;
    }
}
