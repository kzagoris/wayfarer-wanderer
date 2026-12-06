namespace WayfarerWanderer.Jvm;

/// <summary>JDT LS settings for a Maven or Gradle workspace: the JDKs the snapshot resolved and the JDK table. JDT LS
/// imports these builds itself (m2e, Buildship), but on its own it runs Gradle on its bundled JRE and so picks a
/// different language level than the build does; naming the import JDK and the module JDKs keeps the two the same, and
/// Buildship is told about the table's JDKs as the build is (<see cref="BuildJdks"/>), so the two imports agree.</summary>
public static class BuildLanguageSettings
{
    public static object Document(WorkspaceSnapshot snapshot, IReadOnlyList<Jdk> jdks)
    {
        ArgumentNullException.ThrowIfNull(jdks);
        return new
        {
            java = new
            {
                import = new { gradle = new { java = new { home = GradleJavaHome(snapshot) }, arguments = GradleArguments(snapshot, jdks) } },
                configuration = new { runtimes = Runtimes(snapshot, jdks) },
                inlayHints = JdtInlayHints.Settings,
                signatureHelp = JdtInlayHints.SignatureHelp,
                format = JdtFormatter.Settings,
            },
        };
    }

    public static object? Value(WorkspaceSnapshot snapshot, string? section, IReadOnlyList<Jdk> jdks) => section switch
    {
        "java.import.gradle.java.home" => GradleJavaHome(snapshot),
        "java.import.gradle.arguments" => GradleArguments(snapshot, jdks),
        "java.configuration.runtimes" => Runtimes(snapshot, jdks),
        _ => JdtInlayHints.Value(section) ?? JdtFormatter.Value(section),
    };

    /// <summary>Buildship's Gradle arguments: the table's JDKs as installation paths, quoted where a path has a space;
    /// null for a Maven workspace or an empty table.</summary>
    public static string? GradleArguments(WorkspaceSnapshot snapshot, IReadOnlyList<Jdk> jdks) =>
        snapshot.BuildSystem == JvmBuildSystem.Gradle && BuildJdks.GradleArgument(snapshot.Root, jdks) is { } argument
            ? argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument
            : null;

    /// <summary>The JDK the import ran Gradle on, so Buildship evaluates the build on the same one.</summary>
    public static string? GradleJavaHome(WorkspaceSnapshot snapshot) =>
        snapshot.BuildSystem == JvmBuildSystem.Gradle ? ImportToolchain(snapshot).Home : null;

    /// <summary>One runtime per Java version the modules compile or run with, the import JDK the default. A version a
    /// module asks for that has no home in the snapshot takes the table's JDK for it, so a JDK just chosen compiles in
    /// the editor before the reimport ends; a version no JDK meets gets no runtime.</summary>
    public static object[] Runtimes(WorkspaceSnapshot snapshot, IReadOnlyList<Jdk>? jdks = null)
    {
        JvmToolchain import = ImportToolchain(snapshot);
        Dictionary<int, string> homes = [];
        foreach (JvmToolchain toolchain in snapshot.Modules
            .SelectMany(module => new[] { module.CompileToolchain, module.RuntimeToolchain })
            .Prepend(import))
        {
            if (toolchain is { LanguageVersion: int level, Home: { Length: > 0 } home } && Directory.Exists(home)
                && JdkRelease.FeatureAt(home) is int release && release == level)
            {
                homes.TryAdd(level, home);
            }
        }
        foreach (JvmToolchain toolchain in snapshot.Modules.SelectMany(module => new[] { module.CompileToolchain, module.RuntimeToolchain }))
        {
            int? wanted = toolchain.Requirement?.Feature ?? (toolchain.Missing ? toolchain.LanguageVersion : null);
            if (wanted is int feature && !homes.ContainsKey(feature)
                && JdkResolution.Choose(new JdkRequirement(null, feature, toolchain.Requirement?.Vendor), jdks ?? []) is { } chosen)
            {
                homes[feature] = chosen.Home;
            }
        }
        return [.. homes.Select(pair => new
        {
            name = IdeaLanguageSettings.ExecutionEnvironment(pair.Key),
            path = pair.Value,
            @default = import.LanguageVersion == pair.Key,
        })];
    }

    private static JvmToolchain ImportToolchain(WorkspaceSnapshot snapshot) =>
        snapshot.Modules.FirstOrDefault()?.ImportToolchain ?? new JvmToolchain(null, null, null);
}
