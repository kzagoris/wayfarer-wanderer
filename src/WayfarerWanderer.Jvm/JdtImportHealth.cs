using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A Java language-server import failure scoped to a module, Gradle build, or the whole workspace, with its cause
/// where a rule knows it.</summary>
public sealed record JavaImportProblem(string? ModuleRoot, string Summary, string Details, bool GradleBuild = false, JavaImportCause? Cause = null);

/// <summary>Why an import failed, where Wayfarer can tell.</summary>
public abstract record JavaImportCause;

/// <summary>The server's Gradle Tooling API cannot read the build's Java level: it knows Java up to
/// <paramref name="ServerNewestJava"/> (null where the message did not say) and the build asks for <paramref name="Java"/>.</summary>
public sealed record ServerTooOldForJava(int Java, int? ServerNewestJava) : JavaImportCause;

/// <summary>The import ended without the libraries Wayfarer's own import found: the editor sees <paramref name="Seen"/> of
/// <paramref name="Expected"/> jars.</summary>
public sealed record LibrariesMissing(int Seen, int Expected) : JavaImportCause;

/// <summary>Asks a Java language server for a module's Eclipse project settings, as its <c>java.project.getSettings</c>
/// command answers them: the values the project has for the named keys.</summary>
public delegate Task<JsonElement> JavaProjectSettingsQuery(string moduleRoot, IReadOnlyList<string> keys, CancellationToken cancel);

/// <summary>The Java import's health across language-server restarts: the problems the last server left, shown while the
/// next one starts, and the retry that must not see an old classpath. A failure is rechecked on a fresh JDT workspace,
/// whose cached classpaths cannot clear it.</summary>
public sealed class JavaImportCarryOver
{
    /// <summary>What the last Java server left, shown while the next one starts.</summary>
    public IReadOnlyList<JavaImportProblem> Problems { get; private set; } = [];

    /// <summary>Whether the next server must start from a fresh JDT workspace.</summary>
    public bool NeedsFreshWorkspace => Problems.Count > 0;

    /// <summary>The cache folder a server starting now may use: none while a failure waits to be rechecked, or after a
    /// retry asked for a fresh start.</summary>
    public string? CacheRoot(string? workspaceCacheRoot, bool retry = false) =>
        retry || NeedsFreshWorkspace ? null : workspaceCacheRoot;

    /// <summary>Keeps what a server that ended left, for the next one to recheck.</summary>
    public void Take(IReadOnlyList<JavaImportProblem> left) => Problems = left;

    /// <summary>A server started with this carry-over: it holds the import's health now.</summary>
    public void Clear() => Problems = [];
}

/// <summary>JDT LS can finish starting even when Buildship or m2e could not configure a project.
/// Keep that evidence until a later import confirms the affected classpath. Also checks the server's Eclipse projects
/// against Wayfarer's own import through <see cref="JavaProjectSettingsQuery"/>: their natures, JDK, sources and jars.</summary>
internal sealed partial class JdtImportHealth(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem>? previous = null, bool ownsState = false)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Report> reports = (previous ?? []).ToDictionary(
        problem => problem.ModuleRoot ?? string.Empty, problem => new Report(0, problem, 0), PathNames.Comparer);
    private WorkspaceSnapshot model = snapshot;
    private long attempt = 1;

    /// <summary>What a classpath check reads of a project: the JDK it runs on, its Eclipse natures and its classpath entries.</summary>
    private static readonly string[] ClasspathKeys =
    [
        "org.eclipse.jdt.ls.core.vm.location", "org.eclipse.jdt.ls.core.natureIds", "org.eclipse.jdt.ls.core.classpathEntries",
    ];

    private sealed record Report(long Attempt, JavaImportProblem Problem, int Priority);

    public IReadOnlyList<JavaImportProblem> Problems
    {
        get { lock (gate) return [.. reports.Values.Select(report => report.Problem)]; }
    }

    public JavaImportProblem? ProblemFor(string path)
    {
        lock (gate) return ForPath(model, Problems, path);
    }

    public static JavaImportProblem? ForPath(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem> problems, string path)
    {
        string? moduleRoot = snapshot.Modules.SelectMany(module => module.SourceRoots.Select(root => new { Module = module, Root = root }))
            .Where(item => PathNames.Within(path, item.Root.Path)).MaxBy(item => item.Root.Path.Length)?.Module.Root;
        moduleRoot ??= snapshot.Modules.Where(module => PathNames.Within(path, module.Root))
            .MaxBy(module => module.Root.Length)?.Root;
        return problems.FirstOrDefault(problem => problem.ModuleRoot is { } root && moduleRoot is not null && PathNames.Same(root, moduleRoot))
            ?? problems.FirstOrDefault(problem => problem.GradleBuild && moduleRoot is not null && Affects(snapshot, problem, moduleRoot))
            ?? problems.FirstOrDefault(problem => problem.ModuleRoot is null);
    }

    internal static bool Affects(WorkspaceSnapshot snapshot, JavaImportProblem problem, string moduleRoot) =>
        problem.ModuleRoot is not { } root || PathNames.Same(root, moduleRoot)
        || problem.GradleBuild && PathNames.Same(root, GradleRoot(snapshot, moduleRoot));

    private static string GradleRoot(WorkspaceSnapshot snapshot, string moduleRoot) =>
        snapshot.BuildInputs.Where(input => Path.GetFileName(input.Path) is "settings.gradle" or "settings.gradle.kts")
            .Select(input => Path.GetDirectoryName(input.Path)!).Where(folder => PathNames.Within(moduleRoot, folder)).MaxBy(folder => folder.Length)
        ?? snapshot.Root;

    public long BeginAttempt(WorkspaceSnapshot next)
    {
        lock (gate)
        {
            model = next;
            return ++attempt;
        }
    }

    public (long Attempt, WorkspaceSnapshot Model, JavaImportProblem[] Candidates) Recovery()
    {
        lock (gate)
            return (attempt, model, [.. reports.Values.Where(report => report.Attempt < attempt).Select(report => report.Problem)]);
    }

    /// <summary>Checks the server's Eclipse projects against Wayfarer's own import through <paramref name="settings"/>: a
    /// server's first answer compares each module's classpath, and one that owns its workspace confirms that the problems
    /// carried over are gone. Returns whether a problem was reported or cleared.</summary>
    public async Task<bool> CheckAsync(JavaProjectSettingsQuery settings, CancellationToken cancel)
    {
        var (checkedAttempt, checkedModel, candidates) = Recovery();
        bool changed = false;
        // Each check has its own budget: a slow comparison over many modules must not leave recovery no time to clear
        // a problem that is gone.
        // Every start compares the server's classpath with Wayfarer's import: a failure no log rule knows still shows.
        if (checkedAttempt == 1)
        {
            using CancellationTokenSource timeout = Budget(cancel);
            changed |= await CompareClasspathsAsync(settings, checkedModel, timeout.Token).ConfigureAwait(false);
        }
        // Only a fresh server can establish recovery. An update notification on a reused server
        // can arrive before its old classpath has been replaced.
        if (ownsState && checkedAttempt == 1 && candidates.Length > 0)
        {
            using CancellationTokenSource timeout = Budget(cancel);
            changed |= await VerifyRecoveryAsync(settings, checkedAttempt, checkedModel, candidates, timeout.Token).ConfigureAwait(false);
        }
        return changed;

        static CancellationTokenSource Budget(CancellationToken cancel)
        {
            CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            return timeout;
        }
    }

    /// <summary>Reports each Java module whose classpath in the server holds under half the jars Wayfarer's import found,
    /// unless a problem already covers it. A server that cannot answer is no evidence either way.</summary>
    private async Task<bool> CompareClasspathsAsync(JavaProjectSettingsQuery settings, WorkspaceSnapshot model, CancellationToken cancel)
    {
        bool changed = false;
        foreach (JvmModule module in model.Modules.Where(module => module.Problem is null
            && module.SourceRoots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava && Directory.Exists(root.Path))))
        {
            if (Covers(module.Root)) continue;
            ClasspathSeen? seen;
            try { seen = await ClasspathAsync(settings, model.BuildSystem, module, cancel).ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                return changed;
            }
            if (seen is { } counted)
                changed |= ObserveClasspath(module, counted.BuildNature ? counted.SeenJars : 0, counted.ExpectedJars);
        }
        return changed;
    }

    private async Task<bool> VerifyRecoveryAsync(JavaProjectSettingsQuery settings, long attempt, WorkspaceSnapshot model,
        JavaImportProblem[] problems, CancellationToken cancel)
    {
        Dictionary<string, bool> verified = new(PathNames.Comparer);
        bool changed = false;
        foreach (JavaImportProblem problem in problems)
        {
            JvmModule[] affected = [.. model.Modules.Where(module => Affects(model, problem, module.Root)
                && module.SourceRoots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava))];
            bool recovered = affected.Length > 0;
            foreach (JvmModule module in affected)
            {
                if (!verified.TryGetValue(module.Root, out bool matches))
                {
                    try { matches = await ProjectMatchesAsync(settings, model.BuildSystem, module, cancel).ConfigureAwait(false); }
                    catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
                    {
                        // The server could not provide evidence of recovery. Keep the last confirmed failure.
                        matches = false;
                    }
                    verified[module.Root] = matches;
                }
                recovered &= matches;
            }
            if (recovered && ConfirmRecovery(attempt, problem))
                changed = true;
        }
        return changed;
    }

    private async Task<bool> ProjectMatchesAsync(JavaProjectSettingsQuery settings, JvmBuildSystem buildSystem, JvmModule module,
        CancellationToken cancel)
    {
        if (module.Problem is not null) return false;
        return await ClasspathAsync(settings, buildSystem, module, cancel).ConfigureAwait(false)
            is { BuildNature: true, HasJdk: true, AllSources: true } seen && seen.SeenJars == seen.ExpectedJars;
    }

    /// <summary>What the server's classpath of a module holds against Wayfarer's import: whether it is a build project with
    /// a JDK, whether every source root is there, and how many of the jars Wayfarer found it lists.</summary>
    private sealed record ClasspathSeen(bool BuildNature, bool HasJdk, bool AllSources, int SeenJars, int ExpectedJars);

    /// <summary>The server's classpath of <paramref name="module"/> counted against Wayfarer's import; null when the
    /// server's answer is not a project's settings.</summary>
    private static async Task<ClasspathSeen?> ClasspathAsync(JavaProjectSettingsQuery settings, JvmBuildSystem buildSystem,
        JvmModule module, CancellationToken cancel)
    {
        const string vmLocation = "org.eclipse.jdt.ls.core.vm.location";
        const string natures = "org.eclipse.jdt.ls.core.natureIds";
        const string entries = "org.eclipse.jdt.ls.core.classpathEntries";
        JsonElement answer = await settings(module.Root, ClasspathKeys, cancel).ConfigureAwait(false);
        string buildNature = buildSystem switch
        {
            JvmBuildSystem.Gradle => "org.eclipse.buildship.core.gradleprojectnature",
            JvmBuildSystem.Maven => "org.eclipse.m2e.core.maven2Nature",
            _ => "org.eclipse.jdt.core.javanature",
        };
        if (answer.ValueKind != JsonValueKind.Object
            || !answer.TryGetProperty(entries, out JsonElement classpath) || classpath.ValueKind != JsonValueKind.Array)
            return null;
        bool hasJdk = String(answer, vmLocation) is { Length: > 0 } vm && Directory.Exists(vm);
        bool hasNature = answer.TryGetProperty(natures, out JsonElement projectNatures) && projectNatures.ValueKind == JsonValueKind.Array
            && projectNatures.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.ValueEquals(buildNature));

        const int libraryEntry = 1, sourceEntry = 3; // Eclipse IClasspathEntry kinds.
        HashSet<string> reportedSources = new(PathNames.Comparer);
        HashSet<string> reportedLibraries = new(PathNames.Comparer);
        foreach (JsonElement entry in classpath.EnumerateArray())
        {
            if (String(entry, "path") is not { } path || !entry.TryGetProperty("kind", out JsonElement kind)
                || kind.ValueKind != JsonValueKind.Number || !kind.TryGetInt32(out int value))
                continue;
            if (value == sourceEntry) reportedSources.Add(path);
            if (value == libraryEntry) reportedLibraries.Add(path);
        }
        string[] sourceRoots = [.. module.SourceRoots.Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava)
            .Select(root => root.Path).Where(Directory.Exists)];
        IEnumerable<string> libraries = module.SourceSets.Count == 0 ? module.Classpath.Compile
            : module.SourceSets.Where(set => set.Roots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava))
                .SelectMany(set => set.CompileClasspath).Where(entry => entry.ModuleRef is null).Select(entry => entry.Path);
        string[] jars = [.. libraries.Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Distinct(PathNames.Comparer)];
        return new(hasNature, hasJdk, sourceRoots.Length > 0 && sourceRoots.All(reportedSources.Contains),
            jars.Count(reportedLibraries.Contains), jars.Length);
    }

    public bool ConfirmRecovery(long checkedAttempt, JavaImportProblem checkedProblem)
    {
        lock (gate)
        {
            string key = checkedProblem.ModuleRoot ?? string.Empty;
            return attempt == checkedAttempt && reports.TryGetValue(key, out Report? latest) && latest.Attempt < attempt
                && ReferenceEquals(latest.Problem, checkedProblem) && reports.Remove(key);
        }
    }

    public bool Observe(string? method, JsonElement parameters, bool starting = true)
    {
        lock (gate)
        {
            string? detail = String(parameters, "message");
            if (starting && method == "language/status" && String(parameters, "type") == "Error"
                && detail is { Length: > 0 } && detail != "Initialization has been cancelled.")
                return ReportProblem(null, Summary(detail), detail, priority: 2);

            if (method == "language/eventNotification" && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("eventType", out JsonElement type)
                && (type.ValueKind == JsonValueKind.String && type.ValueEquals("IncompatibleGradleJdkIssue")
                    || type.ValueKind == JsonValueKind.Number && type.TryGetInt32(out int number) && number == 300)
                && parameters.TryGetProperty("data", out JsonElement data) && String(data, "message") is { Length: > 0 } message
                && LocalPath(String(data, "projectUri")) is { } project && PathNames.Within(project, model.Root))
                return ReportProblem(project, Summary(message), message, priority: 3, gradleBuild: true);

            if (method is not ("window/logMessage" or "window/showMessage") || string.IsNullOrWhiteSpace(detail))
                return false;

            string first = FirstLine(detail);
            // JDT LS starts each forwarded log entry with its time in the system's language ("6 Δεκ 2026, 10:56:14 π.μ."),
            // so these patterns look for their words anywhere in the first line.
            Match configurator = ConfiguratorFailure().Match(first);
            Match tooOld = UnknownJavaVersion().Match(detail);
            if (configurator.Success || tooOld.Success)
            {
                string? failed = configurator.Success ? ModuleRoot(configurator.Groups["project"].Value) : model.Modules.Count == 1 ? model.Modules[0].Root : null;
                string projectName = configurator.Success ? configurator.Groups["project"].Value : Path.GetFileName(model.Root);
                bool gradleBuild = failed is not null && PathNames.Same(failed, GradleRoot(model, failed));
                if (tooOld.Success && int.TryParse(tooOld.Groups["java"].Value, out int java))
                {
                    int? newest = NewestKnown(detail);
                    string knows = newest is int known ? $" It reads Java up to {known}." : "";
                    return ReportProblem(failed, $"The Java language server can't read {projectName}'s Java {java} build.{knows}", detail,
                        priority: 4, gradleBuild, new ServerTooOldForJava(java, newest));
                }
                string reason = ExceptionLine(detail) is { } exception ? $" {exception}" : "";
                return ReportProblem(failed, $"Buildship couldn't configure {projectName}.{reason}", detail, priority: 3, gradleBuild);
            }
            Match compatible = GradleCompatibility().Match(first);
            if (compatible.Success)
                return ModuleRoot(compatible.Groups["project"].Value.TrimEnd('.')) is { } incompatible
                    && ReportProblem(incompatible, Summary(compatible.Value), detail, priority: 2,
                        gradleBuild: PathNames.Same(incompatible, GradleRoot(model, incompatible)));
            Match sync = GradleSyncFailure().Match(first);
            if (sync.Success)
            {
                string reason = Summary(detail);
                string projectName = sync.Groups["project"].Value;
                string summary = $"Gradle could not sync {projectName}.";
                if (reason != first) summary += $" {reason}";
                return ModuleRoot(projectName) is { } failed && ReportProblem(failed, summary, detail, priority: 1,
                    gradleBuild: PathNames.Same(failed, GradleRoot(model, failed)));
            }
            Match runtime = RejectedRuntime().Match(first);
            if (runtime.Success && int.TryParse(runtime.Groups["version"].Value, out int feature))
            {
                bool changed = false;
                foreach (JvmModule module in model.Modules.Where(module => module.CompileToolchain.LanguageVersion == feature))
                    changed |= ReportProblem(module.Root, $"The Java language server rejected the JavaSE-{feature} runtime.", detail, priority: 0);
                return changed;
            }
            return false;
        }
    }

    public bool Observe(JvmDiagnostic diagnostic)
    {
        lock (gate)
        {
            if (diagnostic.Severity != JvmDiagnosticSeverity.Error || !PathNames.Within(diagnostic.Path, model.Root)
                || Path.GetFileName(diagnostic.Path) is not ("pom.xml" or "build.gradle" or "build.gradle.kts" or "settings.gradle" or "settings.gradle.kts")
                || !BuildFileFailure().IsMatch(diagnostic.Message))
                return false;
            string? module = model.Modules.Where(item => PathNames.Within(diagnostic.Path, item.Root))
                .MaxBy(item => item.Root.Length)?.Root;
            return ReportProblem(module, Summary(diagnostic.Message), diagnostic.Message, priority: 1);
        }
    }

    private string? ModuleRoot(string name)
    {
        JvmModule[] matches = [.. model.Modules.Where(module => module.Name == name || module.Id == name
            || Path.GetFileName(Path.TrimEndingDirectorySeparator(module.Root)) == name)];
        return matches.Length == 1 ? matches[0].Root : model.Modules.Count == 1 ? model.Modules[0].Root : null;
    }

    /// <summary>Takes what the server's classpath of <paramref name="module"/> holds against Wayfarer's own import: when it
    /// sees under half of the jars (none, after Buildship gave up), the import failed whatever the log said. A cause a log
    /// rule already gave stands over this one.</summary>
    public bool ObserveClasspath(JvmModule module, int seen, int expected)
    {
        lock (gate)
        {
            if (expected == 0 || seen * 2 >= expected) return false;
            string summary = seen == 0
                ? $"The Java language server sees none of {module.Name}'s {expected} libraries; Wayfarer's own import found them."
                : $"The Java language server sees {seen} of {module.Name}'s {expected} libraries; Wayfarer's own import found them all.";
            return ReportProblem(module.Root, summary, summary, priority: 0, cause: new LibrariesMissing(seen, expected));
        }
    }

    private bool ReportProblem(string? moduleRoot, string summary, string details, int priority, bool gradleBuild = false, JavaImportCause? cause = null)
    {
        string key = moduleRoot ?? string.Empty;
        if (reports.TryGetValue(key, out Report? previousReport) && previousReport.Attempt == attempt)
        {
            if (priority < previousReport.Priority || summary == previousReport.Problem.Summary) return false;
            string previousDetails = previousReport.Problem.Details;
            if (priority > previousReport.Priority && !details.Contains(previousDetails, StringComparison.Ordinal)
                && previousDetails.Length > previousReport.Problem.Summary.Length)
                details = details + Environment.NewLine + previousDetails;
        }
        reports[key] = new(attempt, new(moduleRoot, summary, details, gradleBuild, cause), priority);
        return true;
    }

    /// <summary>Whether a problem reported in this attempt already covers <paramref name="moduleRoot"/>.</summary>
    public bool Covers(string moduleRoot)
    {
        lock (gate)
            return reports.Values.Any(report => report.Attempt == attempt && Affects(model, report.Problem, moduleRoot));
    }

    /// <summary>The newest <c>VERSION_n</c> the message's list of valid values names: the newest Java the server reads.</summary>
    private static int? NewestKnown(string detail)
    {
        int at = detail.IndexOf("valid case insensitive values:", StringComparison.Ordinal);
        if (at < 0) return null;
        int end = detail.IndexOf(')', at);
        string list = end < 0 ? detail[at..] : detail[at..end];
        int? newest = null;
        foreach (Match version in KnownVersion().Matches(list))
            if (int.TryParse(version.Groups["java"].Value, out int java) && java > (newest ?? 0)) newest = java;
        return newest;
    }

    /// <summary>The exception's message under a log entry's first line, its class name cut.</summary>
    private static string? ExceptionLine(string detail)
    {
        string[] lines = detail.Split('\n');
        if (lines.Length < 2) return null;
        string line = lines[1].Trim();
        if (line.Length == 0 || line.StartsWith("at ", StringComparison.Ordinal)) return null;
        string message = ExceptionPrefix().Replace(line, "");
        return message.Length > 300 ? message[..300] + "…" : message;
    }

    private static string FirstLine(string text)
    {
        int end = text.IndexOf('\n');
        return (end < 0 ? text.AsSpan() : text.AsSpan(0, end)).Trim().ToString();
    }

    private static string Summary(string details)
    {
        string? cause = details.Split('\n').Select(line => line.Trim())
            .LastOrDefault(line => line.StartsWith("Caused by: ", StringComparison.Ordinal));
        string summary = cause is null ? FirstLine(details) : ExceptionPrefix().Replace(cause["Caused by: ".Length..], "");
        return summary.Length > 420 ? summary[..420] + "…" : summary;
    }

    internal static string? String(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;

    private static string? LocalPath(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) || !parsed.IsFile) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(parsed.LocalPath)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    [GeneratedRegex(@"\bSynchronize project (?<project>.+?) failed due to an error connecting to the Gradle build\.", RegexOptions.CultureInvariant)]
    private static partial Regex GradleSyncFailure();

    [GeneratedRegex(@"\bCan't use Java .+? and Gradle .+? to import Gradle project (?<project>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GradleCompatibility();

    [GeneratedRegex(@"\bRuntime at '.+?' is not compatible with the 'JavaSE-(?<version>[0-9]+)' environment$", RegexOptions.CultureInvariant)]
    private static partial Regex RejectedRuntime();

    [GeneratedRegex(@"^(Could not calculate build plan|Non-resolvable (parent|import) POM|Could not run phased build action|Could not fetch model|Can't use Java .+? to import Gradle project )", RegexOptions.CultureInvariant)]
    private static partial Regex BuildFileFailure();

    [GeneratedRegex(@"^(?:\w+\.)+\w+: ", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionPrefix();

    [GeneratedRegex(@"\bProject configurator '[^']+' failed to configure project '(?<project>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex ConfiguratorFailure();

    [GeneratedRegex(@"Cannot convert string value 'VERSION_(?<java>[0-9]+)' to an enum value of type 'org\.gradle\.api\.JavaVersion'", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownJavaVersion();

    [GeneratedRegex(@"\bVERSION_(?<java>[0-9]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex KnownVersion();
}
