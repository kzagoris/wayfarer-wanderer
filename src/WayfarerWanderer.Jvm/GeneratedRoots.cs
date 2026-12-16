using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The source folders Maven's plugins have written under <c>target/generated-sources</c>. A plugin names its
/// folder only to the Maven that runs it (Dubbo's writes <c>generated-sources/protobuf/java</c>), so the folders are read
/// off what is there: each the folder its files' packages start from, where Maven has compiled a class of them.</summary>
internal static partial class GeneratedRoots
{
    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    /// <summary>The roots for a main or test source set. <paramref name="processed"/>, where annotation processors write, is
    /// not among them.</summary>
    public static IReadOnlyList<string> Compiled(JvmSourceSet set, string? processed)
    {
        if (set.Outputs.Count == 0 || Path.GetDirectoryName(Path.GetFullPath(set.Outputs[0])) is not { } target) return [];
        string generated = Path.Combine(target, set.IsTest ? "generated-test-sources" : "generated-sources");
        if (!Directory.Exists(generated)) return [];
        List<string> roots = [];
        foreach (string folder in Folders(generated))
        {
            if (processed is not null && PathNames.Same(folder, processed)) continue;
            List<string> found = [];
            foreach (string file in Files(folder))
            {
                if (found.Any(root => PathNames.Within(file, root)) || RootOf(file, set.Outputs) is not { } root || !PathNames.Within(root, folder)) continue;
                found.RemoveAll(inner => PathNames.Within(inner, root));
                found.Add(root);
            }
            roots.AddRange(found);
        }
        return [.. roots.Order(StringComparer.Ordinal)];
    }

    /// <summary>The folder a Java file's package starts from, where the class compiled of it is in one of
    /// <paramref name="outputs"/>; else null.</summary>
    private static string? RootOf(string file, IReadOnlyList<string> outputs)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        if (name is "module-info" or "package-info") return null;
        string package = "";
        try
        {
            foreach (string line in File.ReadLines(file))
                if (Package().Match(line) is { Success: true } declared) { package = declared.Groups[1].Value.Replace('.', Path.DirectorySeparatorChar); break; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        if (!outputs.Any(output => File.Exists(Path.Combine(output, package, name + ".class")))) return null;
        string folder = Path.GetDirectoryName(file)!;
        if (package.Length == 0) return folder;
        return folder.EndsWith(Path.DirectorySeparatorChar + package, StringComparison.Ordinal) ? folder[..^(package.Length + 1)] : null;
    }

    private static string[] Folders(string folder)
    {
        try { return Directory.GetDirectories(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string[] Files(string folder)
    {
        try { return Directory.GetFiles(folder, "*.java", Deep); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    [GeneratedRegex(@"^\s*package\s+([\w.]+)\s*;")]
    private static partial Regex Package();
}
