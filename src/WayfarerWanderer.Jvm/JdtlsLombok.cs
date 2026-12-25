using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The Lombok jar JDT LS starts with. Eclipse's compiler runs no Lombok of its own: loaded as a Java agent, the
/// jar patches it, and without one every generated getter, constructor and <c>log</c> field is an error in the editor
/// while the build compiles. The server takes the agent only as it starts.</summary>
internal static partial class JdtlsLombok
{
    /// <summary>The jar for <paramref name="snapshot"/>'s modules, or null where none uses Lombok: the newest among those on
    /// their classpaths and <paramref name="bundled"/> (the copies VS Code's Java extension ships for JDT LS), since an
    /// older Lombok than the server's compiler may not know how to patch it.</summary>
    public static string? Jar(WorkspaceSnapshot? snapshot, IEnumerable<string> bundled) => snapshot is null ? null : JarOf([snapshot], bundled);

    /// <summary>The same for a server of several builds, which has one Lombok for all: the newest that any of them uses.</summary>
    internal static string? JarOf(IReadOnlyList<WorkspaceSnapshot> snapshots, IEnumerable<string> bundled)
    {
        string[] own = [.. snapshots.SelectMany(snapshot => snapshot.Modules)
            .SelectMany(module => module.SourceSets.SelectMany(set => set.CompileClasspath.Select(entry => entry.Path))
                .Concat(module.Classpath.Compile))
            .Distinct(PathNames.Comparer)
            .Where(path => VersionOf(path) is not null && File.Exists(path))];
        return own.Length == 0 ? null : own.Concat(bundled.Where(path => VersionOf(path) is not null)).MaxBy(VersionOf);
    }

    /// <summary>The Lombok jars in the installed <c>redhat.java</c> extension, beside its server.</summary>
    public static IReadOnlyList<string> Bundled()
    {
        try
        {
            return JvmLanguageServers.VsCodeJdtls() is { } server
                && Path.Combine(Path.GetDirectoryName(server)!, "lombok") is var folder && Directory.Exists(folder)
                ? Directory.GetFiles(folder, "lombok-*.jar") : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The version in a Lombok jar's name (<c>lombok-1.18.38.jar</c>, <c>lombok-1.18.39-4050.jar</c>); null for any
    /// other jar, its sources and <c>lombok-mapstruct-binding</c> among them.</summary>
    internal static Version? VersionOf(string path) =>
        JarName().Match(Path.GetFileName(path)) is { Success: true } name && Version.TryParse(name.Groups[1].Value, out Version? version) ? version : null;

    [GeneratedRegex(@"^lombok-(\d+(?:\.\d+){1,3})(?:-\d+|-edge)?\.jar$", RegexOptions.CultureInvariant)]
    private static partial Regex JarName();
}
