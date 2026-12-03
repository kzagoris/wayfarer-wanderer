using System.Globalization;

namespace WayfarerWanderer.Jvm;

/// <summary>JDT LS settings for an IntelliJ project that has no Maven or Gradle build: every module's sources and
/// libraries in one project, as JDT LS's invisible project takes them.</summary>
public static class IdeaLanguageSettings
{
    public static object Document(WorkspaceSnapshot snapshot) => new
    {
        java = new
        {
            project = new
            {
                sourcePaths = SourcePaths(snapshot),
                outputPath = OutputPath(snapshot),
                referencedLibraries = ReferencedLibraries(snapshot),
            },
            configuration = new { runtimes = Runtimes(snapshot) },
            inlayHints = JdtInlayHints.Settings,
            signatureHelp = JdtInlayHints.SignatureHelp,
            format = JdtFormatter.Settings,
        },
    };

    public static object? Value(WorkspaceSnapshot snapshot, string? section) => section switch
    {
        "java.project.sourcePaths" => SourcePaths(snapshot),
        "java.project.outputPath" => OutputPath(snapshot),
        "java.project.referencedLibraries" => ReferencedLibraries(snapshot),
        "java.configuration.runtimes" => Runtimes(snapshot),
        _ => JdtInlayHints.Value(section) ?? JdtFormatter.Value(section),
    };

    public static string[] SourcePaths(WorkspaceSnapshot snapshot) =>
        [.. snapshot.Modules.SelectMany(module => module.SourceRoots)
            .Select(root => Relative(snapshot, root.Path))
            .Distinct(StringComparer.Ordinal)];

    public static string OutputPath(WorkspaceSnapshot snapshot)
    {
        string? classes = snapshot.Modules.Select(module => module.Classpath.Runtime.FirstOrDefault()).FirstOrDefault(path => path is not null);
        return classes is null ? "bin" : Relative(snapshot, classes);
    }

    /// <summary>Every module's libraries; another module's classes are left out, since its sources are among the
    /// source paths.</summary>
    public static string[] Libraries(WorkspaceSnapshot snapshot) =>
        [.. snapshot.Modules.SelectMany(module => module.SourceSets.Count > 0
                ? module.SourceSets.SelectMany(set => set.CompileClasspath).Where(entry => entry.ModuleRef is null).Select(entry => entry.Path)
                : module.Classpath.Compile)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>Referenced libraries in JDT LS format: attaches matching <c>-sources.jar</c> files alongside each
    /// library jar (such as Maven libraries downloaded via Project Structure) so Go to Declaration resolves source.</summary>
    public static object ReferencedLibraries(WorkspaceSnapshot snapshot)
    {
        string[] libs = Libraries(snapshot);
        Dictionary<string, string> sources = new(StringComparer.Ordinal);
        foreach (string jar in libs)
        {
            if (jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = jar[..^4] + "-sources.jar";
                if (File.Exists(candidate))
                {
                    sources[jar] = candidate;
                }
            }
        }
        return sources.Count == 0 ? libs : new { include = libs, sources };
    }

    public static object[] Runtimes(WorkspaceSnapshot snapshot)
    {
        Dictionary<int, string> homes = [];
        int? defaultLevel = null;
        foreach (JvmModule module in snapshot.Modules)
        {
            JvmToolchain toolchain = module.CompileToolchain;
            if (string.IsNullOrWhiteSpace(toolchain.Home) || toolchain.LanguageVersion is not int level)
            {
                continue;
            }
            defaultLevel ??= level;
            homes.TryAdd(level, toolchain.Home);
        }
        if (homes.Count == 0)
        {
            JvmToolchain? fallback = snapshot.Modules.Select(m => m.CompileToolchain).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Home));
            if (fallback?.Home is { Length: > 0 } home)
            {
                return [new { name = "JavaSE-21", path = home, @default = true }];
            }
            return [];
        }
        return [.. homes.Select(pair => new
        {
            name = ExecutionEnvironment(pair.Key),
            path = pair.Value,
            @default = pair.Key == defaultLevel,
        })];
    }

    internal static string ExecutionEnvironment(int level) =>
        level <= 8
            ? "JavaSE-1." + level.ToString(CultureInfo.InvariantCulture)
            : "JavaSE-" + level.ToString(CultureInfo.InvariantCulture);

    private static string Relative(WorkspaceSnapshot snapshot, string path) =>
        Path.GetRelativePath(snapshot.Root, path).Replace('\\', '/');
}
