using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Where a generated source folder stands.</summary>
public enum GeneratedSourceState
{
    Present,

    /// <summary>The build has not written it: types in it are errors in the editor until it has.</summary>
    Missing,

    /// <summary>The module's build file was changed after its newest source was written.</summary>
    Stale,
}

/// <summary>A folder the build writes sources of a set to, what writes them, and where it stands now.</summary>
public sealed record GeneratedSourceRoot(JvmModule Module, JvmSourceSet Set, string Path, IReadOnlyList<string> Producers, GeneratedSourceState State);

/// <summary>The generated sources of a project as they stand on disk, which a build changes without another import, and the run
/// that makes those that are missing.</summary>
public static class GeneratedSources
{
    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    /// <summary>Every folder of generated sources the project's build has.</summary>
    public static IReadOnlyList<GeneratedSourceRoot> Of(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        List<GeneratedSourceRoot> roots = [];
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceSet set in module.SourceSets)
            {
                foreach (JvmGenerator generator in Generators(snapshot, module, set))
                    roots.Add(new(module, set, generator.Path, generator.Producers, StateOf(module, generator.Path, Processed(set))));
            }
        }
        return roots;
    }

    /// <summary>The set's generators, and its compile where a processor it runs is a module of the same build not yet built:
    /// the Java server has nothing to run, and the types are there once the build has compiled the set.</summary>
    private static IEnumerable<JvmGenerator> Generators(WorkspaceSnapshot snapshot, JvmModule module, JvmSourceSet set)
    {
        foreach (JvmGenerator generator in set.Generators) yield return generator;
        if (set.Compiler is { Processing: not JvmProcessing.Off, ProcessorPath: { } path } compiler && path.Any(file => !File.Exists(file) && !Directory.Exists(file))
            && (JdtWorkspaceModels.SourceOutput(module, compiler) ?? compiler.GeneratedSources) is { } written)
        {
            string task = set.Name == "main" ? "compileJava" : $"compile{char.ToUpperInvariant(set.Name[0])}{set.Name[1..]}Java";
            yield return new(Path.GetFullPath(written), [snapshot.BuildSystem == JvmBuildSystem.Gradle
                ? (module.Id is "." or ":" ? ":" : $":{module.Id.Trim(':')}:") + task : "maven-compiler-plugin:" + (set.IsTest ? "testCompile" : "compile")]);
        }
    }

    private static string? Processed(JvmSourceSet set) => set.Compiler?.GeneratedSources is { } folder ? Path.GetFullPath(folder) : null;

    /// <summary>Where a folder stands; what annotation processors wrote below it (<paramref name="processed"/>) is another's.</summary>
    private static GeneratedSourceState StateOf(JvmModule module, string path, string? processed)
    {
        bool own = processed is null || !PathNames.IsUnder(processed, path);
        DateTime newest = DateTime.MinValue;
        try
        {
            if (!Directory.Exists(path)) return GeneratedSourceState.Missing;
            foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", Deep))
            {
                if (file.Extension is not (".java" or ".kt") || !own && PathNames.IsUnder(file.FullName, processed!)) continue;
                if (file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return GeneratedSourceState.Present;
        }
        if (newest == DateTime.MinValue) return GeneratedSourceState.Missing;
        return new[] { "pom.xml", "build.gradle", "build.gradle.kts" }.Select(name => new FileInfo(Path.Combine(module.Root, name)))
            .Any(build => build.Exists && build.LastWriteTimeUtc > newest) ? GeneratedSourceState.Stale : GeneratedSourceState.Present;
    }

    /// <summary>The missing folders that leave errors: those of sets, and of sets used by sets, in which the Java server does
    /// not find a type. A folder that stays empty because there is nothing to generate has no one miss it.</summary>
    /// <param name="snapshot">The project.</param>
    /// <param name="unresolved">The files in which a type or a package was not found.</param>
    public static IReadOnlyList<GeneratedSourceRoot> Missed(WorkspaceSnapshot snapshot, IReadOnlyCollection<string> unresolved)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(unresolved);
        if (unresolved.Count == 0) return [];
        HashSet<string> sets = new(StringComparer.Ordinal);
        foreach (JvmSourceSet set in snapshot.Modules.SelectMany(module => module.SourceSets))
        {
            string[] folders = [.. set.Roots.Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava or JvmSourceKind.Generated)
                .Select(root => PathNames.Canonical(root.Path))];
            if (!unresolved.Any(file => folders.Any(folder => PathNames.Within(file, folder)))) continue;
            sets.Add(set.Id);
            foreach (JvmClasspathEntry entry in set.CompileClasspath)
                if (entry.ModuleRef is { } used) sets.Add(used);
        }
        return [.. Of(snapshot).Where(root => root.State == GeneratedSourceState.Missing && sets.Contains(root.Set.Id))];
    }

    /// <summary>The run that makes <paramref name="roots"/>: Gradle's producing tasks, or Maven as far as it takes to compile
    /// their modules, since a generator may be a module of the same build and work on the classes of others. What one module
    /// fails at does not keep the others from theirs.</summary>
    public static JvmBuildRequest Request(WorkspaceSnapshot snapshot, IReadOnlyList<GeneratedSourceRoot> roots)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(roots);
        if (snapshot.BuildSystem == JvmBuildSystem.Gradle)
        {
            string[] tasks = [.. roots.SelectMany(root => root.Producers).Distinct(StringComparer.Ordinal)];
            return new(snapshot.Root, ".", tasks[0], [.. tasks[1..], "--continue"]);
        }
        string[] modules = [.. roots.Select(root => root.Module.Id).Distinct(StringComparer.Ordinal)];
        MavenBuildPlan plan = MavenBuildPlan.For(snapshot, modules, tests: roots.Any(root => root.Set.IsTest));
        return new(snapshot.Root, modules.Contains(".") ? "." : string.Join(',', modules), plan.Phase, [.. plan.Arguments, "--fail-at-end"]);
    }
}
