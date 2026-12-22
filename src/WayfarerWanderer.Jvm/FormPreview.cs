using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// An IntelliJ GUI Designer form (<c>.form</c>) for the form previewer (<c>jvm/form-previewer</c>) to draw, on Passenger's
/// preview wire (<see cref="PreviewWire"/>): the file's path and text as they stand, the scale its pane's window draws
/// at, the folders the nested forms (<c>&lt;nested-form form-file="…"/&gt;</c>), icons and bundles it names are found in
/// (<see cref="FormPreviewer.ResourceRoots"/>), and the design size the pane asks for (<see cref="Width"/>,
/// <see cref="Height"/>; null for the root's <c>&lt;xy width height&gt;</c>). It has the FXML previewer's request's shape,
/// which the previewer's Java end reads (<c>Wire.java</c>); the golden example under <c>jvm/form-previewer/protocol</c>
/// is read by the tests of both ends. Each reply's boxes are at the start tags of the form's component elements.
/// </summary>
public sealed record FormPreviewRequest : PreviewRequest
{
    public IReadOnlyList<string>? ResourceRoots { get; init; }

    /// <summary>The width to lay the design out at, in its units; null for the root's own.</summary>
    public double? Width { get; init; }

    /// <summary>The height to lay the design out at, in its units; null for the root's own.</summary>
    public double? Height { get; init; }
}

/// <summary>The form previewer's staged jar, its JetBrains jars in <c>lib/</c> beside it. It runs headless on the
/// module's runtime JDK with the module's runtime classpath after it (<c>java -Djava.awt.headless=true -cp
/// form-previewer.jar&lt;sep&gt;&lt;classpath&gt; wayfarer.preview.FormPreviewMain</c>), so the module's own built components
/// draw, and draws the form in Metal from a stand-in class: the form's bound class never runs.</summary>
public static class FormPreviewer
{
    public const string MainClass = "wayfarer.preview.FormPreviewMain";
    public const int MinimumJdkFeature = 17;

    /// <summary>The previewer's command for a module (<see cref="JvmPreviewers.Command"/>), headless: it needs no display.
    /// Null, with why, for a module without a JDK 17+ or a classpath.</summary>
    public static (ProcessStartInfo? Start, string? WhyNot) Command(JvmModule module, string jar, JvmSourceSet? set = null, JdkEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        string? home = new[] { module.RuntimeToolchain.Home, module.CompileToolchain.Home, module.ImportToolchain.Home }
            .FirstOrDefault(found => !string.IsNullOrWhiteSpace(found));
        if (home is not null && (environment ?? JdkEnvironment.Current).Release(home) is int feature && feature < MinimumJdkFeature)
        {
            return (null, $"{module.Name} uses Java {feature}; the form previewer needs JDK {MinimumJdkFeature} or later");
        }
        return JvmPreviewers.Command(module, jar, MainClass, ["-Djava.awt.headless=true"], set);
    }

    /// <summary>The folders a module's forms find what they name in: the main source and resource roots of the module and
    /// of the modules it needs (where IntelliJ looks for nested forms, as the form compiler's <c>--source-root</c>s),
    /// then the module's main outputs; ahead of them all, those of the form's own set where it is not the main one.</summary>
    public static IReadOnlyList<string> ResourceRoots(WorkspaceSnapshot snapshot, JvmModule module, JvmSourceSet? set = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        IEnumerable<JvmModule> modules = IdeaJvmBuildAdapter.CompileOrder(snapshot, module).Reverse();
        return
        [
            .. JvmPreviewers.OwnRoots(set),
            .. modules.SelectMany(each => JvmTarget.SetOf(each, "main")?.Roots ?? (each.SourceSets.Count == 0 ? each.SourceRoots : []))
                .Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin or JvmSourceKind.MainResources)
                .Select(root => root.Path)
                .Distinct(StringComparer.Ordinal),
            .. (JvmTarget.SetOf(module, "main")?.Outputs ?? []).Where(Path.IsPathFullyQualified),
        ];
    }

    /// <summary>The previewer's jar beside the app (<c>form-previewer/form-previewer.jar</c>), else under the repository's
    /// <c>artifacts/form-previewer</c> above the app; null when none is found.</summary>
    public static string? Locate() => JvmPreviewers.Locate("form-previewer");
}
