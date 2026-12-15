using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The modules each Gradle module uses that JDT LS's own import leaves out, as Wayfarer's import read them
/// (<c>Jdtls/ModuleReferences.java</c>): a <c>compileOnly</c> project, which Gradle's Eclipse model lacks, and one whose
/// test output a module's tests name (<c>project(":core").sourceSets["test"].output</c>), which the model has only as a
/// folder of classes, empty until a build compiles them.</summary>
internal static class JdtModuleReferences
{
    public const string Command = "wayfarer.moduleReferences";

    private const string Main = "main", Test = "test";

    /// <summary>The command's arguments, three over and over: a module's root, the root of one it uses, and <c>main</c> for
    /// one on its main compile classpath or <c>test</c> for one whose tests its own tests use. Another module's tests are
    /// left out where that module uses this one, which would make a cycle, and Eclipse refuses those.</summary>
    public static string[] Arguments(WorkspaceSnapshot? snapshot)
    {
        if (snapshot is not { BuildSystem: JvmBuildSystem.Gradle }) return [];
        Dictionary<string, (JvmModule Module, JvmSourceSet Set)> sets = [];
        Dictionary<string, (JvmModule Module, JvmSourceSet Set)> outputs = new(PathNames.Comparer);
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceSet set in module.SourceSets)
            {
                sets.TryAdd(set.Id, (module, set));
                foreach (string output in set.Outputs) outputs.TryAdd(Path.GetFullPath(output), (module, set));
            }
        }
        Dictionary<JvmModule, HashSet<JvmModule>> uses = new(ReferenceEqualityComparer.Instance);
        List<(JvmModule From, JvmModule To, string Kind)> references = [];
        foreach (JvmModule module in snapshot.Modules)
        {
            HashSet<JvmModule> used = uses[module] = new(ReferenceEqualityComparer.Instance);
            foreach (JvmSourceSet set in module.SourceSets)
            {
                foreach (JvmClasspathEntry entry in set.CompileClasspath)
                {
                    if (!(entry.ModuleRef is { } id ? sets.TryGetValue(id, out var found)
                            : entry.Coordinates is null && outputs.TryGetValue(Path.GetFullPath(entry.Path), out found))
                        || ReferenceEquals(found.Module, module) || PathNames.Same(found.Module.Root, module.Root))
                    {
                        continue;
                    }
                    used.Add(found.Module);
                    if (set.Name == Main && found.Set.Name == Main) references.Add((module, found.Module, Main));
                    else if (set.IsTest && found.Set.IsTest) references.Add((module, found.Module, Test));
                }
            }
        }
        return [.. references.Distinct()
            .Where(reference => reference.Kind == Main || !Reaches(reference.To, reference.From))
            .SelectMany(reference => new[] { Path.GetFullPath(reference.From.Root), Path.GetFullPath(reference.To.Root), reference.Kind })];

        bool Reaches(JvmModule from, JvmModule to)
        {
            HashSet<JvmModule> seen = new(ReferenceEqualityComparer.Instance) { from };
            Queue<JvmModule> next = new([from]);
            while (next.TryDequeue(out JvmModule? at))
            {
                if (ReferenceEquals(at, to)) return true;
                foreach (JvmModule used in uses[at])
                    if (seen.Add(used)) next.Enqueue(used);
            }
            return false;
        }
    }
}
