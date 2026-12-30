using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A JDK asked for that no JDK on this machine meets: the module that asked (null for the project's own
/// requirement, which every module without one of its own shares) and what it asked for.</summary>
public sealed record MissingJdk(string? Module, JdkRequirement Requirement)
{
    /// <summary>What the linked build that asked is called; null for the opened folder's own.</summary>
    public string? Build { get; init; }
}

/// <summary>A launch configuration names a JDK no JDK here meets: Run shows the missing-JDK banner for it rather than
/// starting on another JDK.</summary>
public sealed class LaunchJdkMissingException(string configuration, JdkRequirement requirement)
    : Exception($"The run configuration '{configuration}' runs on {requirement.Describe()}, and no installed JDK matches.")
{
    public string Configuration { get; } = configuration;

    public JdkRequirement Requirement { get; } = requirement;
}

/// <summary>
/// The machine's JDK environment: the JDK table (<see cref="JdkRegistry"/>, saved as <c>jdks.json</c>), this machine's
/// per-project choices (<see cref="ProjectJdkChoices"/>, saved as <c>project-jdks.json</c>), and every decision made
/// from them in one place: which JVM runs Wayfarer's tools, which JDK a launch configuration runs on, which JDK a
/// project resolves to, what the missing-JDK banner says, and what JDT LS is told about them. A home is read through
/// <see cref="JdkRelease"/> only, so one release probe serves them all, and the table never asks the tooling search
/// (nor it the table) as it once did. Callers take an instance; <see cref="Current"/> is only the app's wiring.
/// </summary>
public sealed class JdkEnvironment
{
    /// <summary>The oldest Java Wayfarer's own JVM tools run on.</summary>
    public const int Minimum = 21;

    /// <summary>What Wayfarer offers to download when no tooling JVM is found: Temurin 21.</summary>
    public static JdkRequirement RecoveryRequirement { get; } = new(null, Minimum, "temurin");

    private readonly JdkRegistry registry;
    private readonly ProjectJdkChoices choices;

    public JdkEnvironment(JdkRegistry registry, ProjectJdkChoices choices)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(choices);
        this.registry = registry;
        this.choices = choices;
    }

    /// <summary>The environment the app and the host use; the app points it at its state folder at start. Tests make
    /// their own with temporary files instead of sharing this one.</summary>
    public static JdkEnvironment Current { get; set; } = new(new JdkRegistry(null), new ProjectJdkChoices(null));

    /// <summary>The environment kept in a state folder: the person's, whose table and choices stay two files (shared table,
    /// per-machine choices). One that does not keep reads both and writes neither, for a run beside the person's own
    /// Wayfarer (an agent's <c>--mcp</c>).</summary>
    public static JdkEnvironment In(string stateFolder, bool keeps = true) => new(
        new JdkRegistry(Path.Combine(stateFolder, "jdks.json"), keeps: keeps),
        new ProjectJdkChoices(Path.Combine(stateFolder, "project-jdks.json"), keeps));

    /// <summary>The JDK table, saved as <c>jdks.json</c>.</summary>
    public JdkRegistry Registry => registry;

    /// <summary>The per-machine project choices, saved as <c>project-jdks.json</c>.</summary>
    public ProjectJdkChoices Choices => choices;

    /// <summary>Every JDK on this machine, as the table lists them.</summary>
    public IReadOnlyList<Jdk> All() => registry.All();

    /// <summary>The JDK of that name, whatever case it is written in; null for none.</summary>
    public Jdk? Named(string name) => registry.Named(name);

    /// <summary>The name of the JDK Wayfarer's tools run on, or null for the usual search.</summary>
    public string? ToolingName
    {
        get => registry.ToolingName;
        set => registry.ToolingName = value;
    }

    /// <summary>The JVM at a home, read once through <see cref="JdkRelease"/>; null where there is no JDK.</summary>
    public ToolingJvm? Probe(string home) => JdkRelease.At(home);

    /// <summary>The feature release a home holds; null where it holds no JDK.</summary>
    public int? Release(string home) => JdkRelease.FeatureAt(home);

    /// <summary>
    /// Finds the tooling JVM: the JDK the person chose for it by name (<see cref="ToolingName"/>), else
    /// <c>JAVA_HOME</c>, else the <c>java</c> on <c>PATH</c>, each taken when it is new enough; else the newest new
    /// enough one in the table. When none is, the window offers to download <see cref="RecoveryRequirement"/>.
    /// </summary>
    /// <exception cref="ToolingJvmMissingException">No JVM new enough was found.</exception>
    public ToolingJvm FindTooling(int minimum = Minimum)
    {
        List<string> seen = [];
        if (ToolingName is { Length: > 0 } chosen)
        {
            Jdk? chosenJdk = Path.IsPathFullyQualified(chosen) ? Register(chosen) : registry.Named(chosen);
            if (chosenJdk is not null && JdkRelease.At(chosenJdk.Home) is { } chosenJvm)
            {
                seen.Add($"{chosenJvm.Home} (Java {chosenJvm.Feature})");
                if (chosenJvm.Feature >= minimum)
                {
                    return chosenJvm;
                }
            }
        }
        foreach (string home in JdkScanner.Preferred())
        {
            // A home reached through a link (JAVA_HOME at /usr/lib/jvm/default) is named as the JDK it links to, as the
            // registry lists it and the running JVM's java.home names it, so one JDK is one host in the pool.
            if (JdkRelease.At(PathNames.Canonical(home)) is { } jvm)
            {
                seen.Add($"{jvm.Home} (Java {jvm.Feature})");
                if (jvm.Feature >= minimum)
                {
                    return jvm;
                }
            }
        }
        ToolingJvm? newest = ToolingJvms()
            .Where(jvm => !seen.Any(said => said.StartsWith(jvm.Home + " ", StringComparison.Ordinal)))
            .Select(jvm => { seen.Add($"{jvm.Home} (Java {jvm.Feature})"); return jvm; })
            .Where(jvm => jvm.Feature >= minimum)
            .OrderByDescending(jvm => jvm.Feature)
            .FirstOrDefault();
        if (newest is not null)
        {
            return newest;
        }
        string named = seen.Count == 0 ? "no JVM was found" : "found " + string.Join(", ", seen);
        throw new ToolingJvmMissingException(
            $"The JVM project host needs Java {minimum} or later to run, and {named}. Choose a JDK {minimum} or later in Settings, or set JAVA_HOME to one.",
            seen);
    }

    /// <summary>Every JVM in the table, newest first.</summary>
    public IReadOnlyList<ToolingJvm> ToolingJvms() =>
        [.. registry.All()
            .Select(jdk => new ToolingJvm(jdk.Home, jdk.Feature, jdk.Version, jdk.Vendor))
            .OrderByDescending(jvm => jvm.Feature)];

    /// <summary>An older setting's path, kept in the table as a schema 1 path is read, and the setting now its name.</summary>
    private Jdk? Register(string home)
    {
        try
        {
            Jdk jdk = registry.Add(home);
            registry.ToolingName = jdk.Name;
            return jdk;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            // Not kept, but in the table for this run.
            return registry.All().FirstOrDefault(jdk => PathNames.Same(jdk.Home, JdkRegistry.Resolved(home)));
        }
    }

    /// <summary>The home a launch configuration's named JDK resolves to for <paramref name="module"/>: the JDK of that
    /// name in the table, else one of the release the name carries, as an IntelliJ JDK name resolves. A JDK older than
    /// the module compiles for is refused before launch, naming both versions, rather than failing with
    /// <c>UnsupportedClassVersionError</c>. Gradle and Maven test runs keep the build's own toolchain; this applies to
    /// Wayfarer's direct application and debug launches.</summary>
    /// <exception cref="LaunchJdkMissingException">No JDK in the table meets the name.</exception>
    /// <exception cref="InvalidDataException">The JDK is older than the module's compile target.</exception>
    public string ResolveLaunchHome(JvmModule module, JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(configuration);
        JdkRequirement requirement = JdkRequirement.FromName(configuration.Jdk, JdkRequirement.Launch);
        Jdk jdk = JdkResolution.Choose(requirement, registry.All())
            ?? throw new LaunchJdkMissingException(configuration.Name.Length > 0 ? configuration.Name : configuration.MainClass, requirement);
        if (module.CompileToolchain.LanguageVersion is int target && jdk.Feature < target)
        {
            throw new InvalidDataException(
                $"The run configuration '{configuration.Name}' runs on {jdk.Name} (Java {jdk.Feature}), and module '{module.Name}' compiles for Java {target}. Choose a JDK {target} or later for it.");
        }
        return jdk.Home;
    }

    /// <summary>Each module's first missing requirement (compile, then runtime), then those its source sets have of their own,
    /// in the snapshot's order, with the project's requirement once; none for no snapshot.</summary>
    public IReadOnlyList<MissingJdk> Missing(WorkspaceSnapshot? snapshot)
    {
        List<MissingJdk> missing = [];
        foreach (JvmModule module in snapshot?.Modules ?? [])
        {
            JvmToolchain? toolchain = module.CompileToolchain.Missing ? module.CompileToolchain
                : module.RuntimeToolchain.Missing ? module.RuntimeToolchain
                : null;
            foreach (JdkRequirement requirement in module.SourceSets.Where(set => set.Jdk is { Missing: true }).Select(set => set.Jdk!.Requirement)
                .Prepend(toolchain?.Requirement).OfType<JdkRequirement>())
            {
                MissingJdk entry = requirement.Source == JdkRequirement.Project ? new MissingJdk(null, requirement) : new MissingJdk(module.Name, requirement);
                if (!missing.Contains(entry))
                {
                    missing.Add(entry);
                }
            }
        }
        return missing;
    }

    /// <summary>The banner's words: the first missing requirement, and how many more there are.</summary>
    public string SayMissing(IReadOnlyList<MissingJdk> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        if (missing.Count == 0)
        {
            return string.Empty;
        }
        MissingJdk first = missing[0];
        string of = first.Build is { } build ? $" of {build}" : string.Empty;
        string who = first.Requirement.Source == JdkRequirement.GradleDaemon ? first.Build is { } its ? $"Gradle for {its}" : "Gradle"
            : first.Module is null ? first.Build is { } linked ? $"The linked build {linked}" : "The project"
            : first.Requirement.Source == JdkRequirement.Launch ? $"The run configuration '{first.Module}'{of}"
            : $"Module '{first.Module}'{of}";
        string more = missing.Count > 1 ? $", and {missing.Count - 1} more" : string.Empty;
        return $"{who} needs {first.Requirement.Describe()}{more}. No installed JDK matches.";
    }

    /// <summary>The JDKs Choose… offers: those of the feature asked for, or every one when no feature was asked
    /// for.</summary>
    public IReadOnlyList<Jdk> MissingCandidates(JdkRequirement requirement) => CandidatesFor(requirement, registry.All());

    /// <summary>The JDKs of <paramref name="jdks"/> Choose… offers for <paramref name="requirement"/>.</summary>
    public static IReadOnlyList<Jdk> CandidatesFor(JdkRequirement requirement, IEnumerable<Jdk> jdks)
    {
        ArgumentNullException.ThrowIfNull(requirement);
        ArgumentNullException.ThrowIfNull(jdks);
        return [.. jdks.Where(jdk => requirement.Feature is not int feature || jdk.Feature == feature
            || (requirement.Source == JdkRequirement.Tooling && jdk.Feature > feature))];
    }

    /// <summary>Puts <paramref name="chosen"/> where <paramref name="missing"/>'s requirement looks, keeping it in the
    /// table; returns it as the table now names it. A project's requirement goes to this machine's choices, never the
    /// shared project file; an IntelliJ JDK name is kept under that name.</summary>
    public Jdk ChooseMissing(string projectRoot, MissingJdk missing, Jdk chosen)
    {
        ArgumentNullException.ThrowIfNull(missing);
        ArgumentNullException.ThrowIfNull(chosen);
        Jdk kept;
        if (missing.Requirement.Source is JdkRequirement.Idea or JdkRequirement.Launch && missing.Requirement.Name is { Length: > 0 } name)
        {
            try
            {
                kept = registry.Add(chosen.Home, name);
            }
            catch (ArgumentException)
            {
                // Another JDK is kept under that name: this one is kept under its own.
                kept = registry.Add(chosen.Home);
            }
        }
        else
        {
            kept = chosen.Origin == JdkOrigin.Detected ? registry.Add(chosen.Home) : chosen;
        }
        if (missing.Requirement.Source == JdkRequirement.Project)
        {
            choices.Choose(projectRoot, kept.Name);
        }
        return kept;
    }

    /// <summary>The JDK the project runs on: the one chosen for it on this machine, else the one its requirement
    /// resolves to; null when it asks for none or none meets it.</summary>
    public Jdk? ResolveProject(string projectRoot) => ProjectJdk.Resolve(projectRoot, registry, choices);

    /// <summary>What the project asks for, with <see cref="JdkRequirement.Project"/> as its source; null for
    /// nothing.</summary>
    public JdkRequirement? ProjectRequirement(string projectRoot) => ProjectJdk.Requirement(projectRoot, registry);

    /// <summary>The Maven profiles the project asks for beyond Maven's own activation.</summary>
    public IReadOnlyList<string> MavenProfiles(string projectRoot) => ProjectJdk.MavenProfiles(projectRoot);

    /// <summary>The variant of its Android modules the project asks for, null for none in particular, and what is wrong with how it does.</summary>
    public (string? Name, string? Problem) AndroidVariant(string projectRoot) => ProjectJdk.AndroidVariant(projectRoot);

    /// <summary><see cref="ProjectJdk.AndroidSettings"/> of what <see cref="AndroidVariant"/> said.</summary>
    public string AndroidSettings((string? Name, string? Problem) variant) => ProjectJdk.AndroidSettings(variant);
}
