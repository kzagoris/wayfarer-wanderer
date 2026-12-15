using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The modules each Gradle module compiles against, as Wayfarer's import read them, for JDT LS to add those its
/// own import lacks: Gradle's Eclipse model leaves out a <c>compileOnly</c> project (<c>Jdtls/ModuleReferences.java</c>).</summary>
internal static class JdtModuleReferences
{
    public const string Command = "wayfarer.moduleReferences";

    /// <summary>The command's arguments, a module's root and then the root of one on its main compile classpath, over and
    /// over. Only main source sets count: modules whose tests use each other would make a cycle, which Eclipse refuses.</summary>
    public static string[] Arguments(WorkspaceSnapshot? snapshot)
    {
        if (snapshot is not { BuildSystem: JvmBuildSystem.Gradle }) return [];
        Dictionary<string, JvmModule> mains = [];
        foreach (JvmModule module in snapshot.Modules)
            if (module.SourceSet("main") is { } main) mains.TryAdd(main.Id, module);
        return [.. snapshot.Modules
            .SelectMany(module => (module.SourceSet("main")?.CompileClasspath ?? [])
                .Select(entry => entry.ModuleRef is { } id ? mains.GetValueOrDefault(id) : null)
                .Where(used => used is not null && !PathNames.Same(used.Root, module.Root))
                .Distinct()
                .SelectMany(used => new[] { Path.GetFullPath(module.Root), Path.GetFullPath(used!.Root) }))];
    }
}
