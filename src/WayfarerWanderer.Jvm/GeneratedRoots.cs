using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The source folders Maven's plugins have written under <c>target/generated-sources</c>. A plugin names its
/// folder only to the Maven that runs it (Dubbo's writes <c>generated-sources/protobuf/java</c>), so the folders are read
/// off what is there: each the folder its files' packages start from, compiled yet or not. No source of the set is a file it has in
/// its own sources too (delombok's copies), nor one a compile since has left out (a plugin's samples).</summary>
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
        string[] own = [.. set.Roots.Where(root => root.Kind != JvmSourceKind.Generated).Select(root => Path.GetFullPath(root.Path))];
        Lazy<DateTime> compiled = new(() => LastCompiled(set.Outputs));
        List<string> roots = [];
        foreach (string folder in Folders(generated))
        {
            if (processed is not null && PathNames.Same(folder, processed)) continue;
            List<string> found = [];
            foreach (string file in Files(folder))
            {
                if (found.Any(root => PathNames.Within(file, root)) || RootOf(file) is not { } root || !PathNames.Within(root, folder)) continue;
                string within = Path.GetRelativePath(root, file);
                if (own.Any(source => File.Exists(Path.Combine(source, within)))) continue;
                if (!set.Outputs.Any(output => File.Exists(Path.Combine(output, Path.ChangeExtension(within, ".class")))) && compiled.Value > File.GetLastWriteTimeUtc(file)) continue;
                found.RemoveAll(inner => PathNames.Within(inner, root));
                found.Add(root);
            }
            roots.AddRange(found);
        }
        return [.. roots.Order(StringComparer.Ordinal)];
    }

    /// <summary>Whether a Java file is in a folder generators write to, for a project of which the server may have none yet.</summary>
    public static bool Holds(WorkspaceSnapshot snapshot, string path) => snapshot.Modules.Any(module => module.SourceSets.Any(set =>
        set.Compiler?.GeneratedSources is { } folder && PathNames.Within(path, folder)
        || JdtWorkspaceModels.SourceOutput(module, set.Compiler) is { } written && PathNames.Within(path, written)
        || snapshot.BuildSystem == JvmBuildSystem.Maven && set.Outputs.Count > 0 && Path.GetDirectoryName(Path.GetFullPath(set.Outputs[0])) is { } target
            && PathNames.Within(path, Path.Combine(target, set.IsTest ? "generated-test-sources" : "generated-sources"))));

    /// <summary>The folder a Java file's package starts from; null where the file lies elsewhere than its package says.</summary>
    private static string? RootOf(string file)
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
        string folder = Path.GetDirectoryName(file)!;
        if (package.Length == 0) return folder;
        return folder.EndsWith(Path.DirectorySeparatorChar + package, StringComparison.Ordinal) ? folder[..^(package.Length + 1)] : null;
    }

    /// <summary>When a class was last written to the set's outputs; long ago where there is none.</summary>
    private static DateTime LastCompiled(IReadOnlyList<string> outputs)
    {
        try
        {
            return outputs.Where(Directory.Exists).SelectMany(output => new DirectoryInfo(output).EnumerateFiles("*.class", Deep))
                .Select(file => file.LastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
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
