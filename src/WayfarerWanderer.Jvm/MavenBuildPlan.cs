namespace WayfarerWanderer.Jvm;

/// <summary>How far Maven has to go for a module's classes: the lowest phase by which each module of the run has what the
/// others declare they use of it. Maven gives a sibling's classes from <c>compile</c> on, its test jar's from
/// <c>test-compile</c>, and any other file, a zip or a classified jar, only once the module
/// packaged it (Keycloak's themes; guava-gwt unpacks guava-testlib's test jar). No test is ever run for it.</summary>
public sealed record MavenBuildPlan(string Phase, IReadOnlyList<string> Arguments)
{
    /// <summary>The phase that leaves a module's classes as another uses them, as Gradle's <c>classes</c> does: the one
    /// after <c>compile</c>, where plugins work on what was compiled (a Maven plugin's descriptor, without which a module
    /// that runs that plugin in the same build fails; bytecode enhancement).</summary>
    public const string Classes = "process-classes";

    private static readonly string[] Phases = [Classes, "test-compile", "package"];

    /// <summary>The plan for <paramref name="modules"/> (ids, or <c>.</c> for all of them) and what they use;
    /// <paramref name="tests"/> for their test classes too.</summary>
    public static MavenBuildPlan For(WorkspaceSnapshot snapshot, IReadOnlyCollection<string> modules, bool tests = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(modules);
        return For(snapshot, modules.Count == 0 || modules.Any(module => module is "" or "." or ":") ? snapshot.Modules
            : [.. modules.Select(snapshot.Module).OfType<JvmModule>()], tests);
    }

    /// <summary>The plan for <paramref name="modules"/> of the snapshot and what they use, each followed to the module it is
    /// (<see cref="JvmSibling.Target"/>) and none where that is not known, whatever it is called.</summary>
    public static MavenBuildPlan For(WorkspaceSnapshot snapshot, IReadOnlyCollection<JvmModule> modules, bool tests = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(modules);
        Dictionary<JvmModuleKey, JvmModule> known = [];
        foreach (JvmModule module in snapshot.Modules) known.TryAdd(module.Key, module);
        int phase = tests ? 1 : 0;
        for (int before = -1; before != phase;)
        {
            before = phase;
            HashSet<JvmModuleKey> seen = [];
            Queue<JvmModule> rest = new(modules);
            while (rest.TryDequeue(out JvmModule? module))
            {
                if (!seen.Add(module.Key)) continue;
                foreach (JvmSibling sibling in module.Siblings)
                {
                    // --also-make builds what tests use too; their own needs count only where the run compiles tests.
                    if (sibling.Target is { } used && known.TryGetValue(used, out JvmModule? next)) rest.Enqueue(next);
                    if (sibling.Scope != "test" || phase > 0) phase = Math.Max(phase, Needs(sibling));
                }
            }
        }
        return new(Phases[phase], phase == 2 ? ["-DskipTests"] : []);
    }

    private static int Needs(JvmSibling sibling) => (sibling.Type, sibling.Classifier) switch
    {
        // A plugin that unpacks or copies it has no use for a folder of classes.
        _ when sibling.Scope == "packaged" => 2,
        ("test-jar", _) or ("jar", "tests") => 1,
        ("jar" or "maven-plugin" or "pom" or "ejb" or "bundle", "") => 0,
        _ => 2,
    };
}
