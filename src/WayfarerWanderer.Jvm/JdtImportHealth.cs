using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A Java language-server import failure scoped to a module, Gradle build, or the whole workspace.</summary>
public sealed record JavaImportProblem(string? ModuleRoot, string Summary, string Details, bool GradleBuild = false);

/// <summary>JDT LS can finish starting even when Buildship or m2e could not configure a project.
/// Keep that evidence until a later import confirms the affected classpath.</summary>
internal sealed partial class JdtImportHealth(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem>? previous = null)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Report> reports = (previous ?? []).ToDictionary(
        problem => problem.ModuleRoot ?? string.Empty, problem => new Report(0, problem, 0), PathNames.Comparer);
    private WorkspaceSnapshot model = snapshot;
    private long attempt = 1;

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

    private bool ReportProblem(string? moduleRoot, string summary, string details, int priority, bool gradleBuild = false)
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
        reports[key] = new(attempt, new(moduleRoot, summary, details, gradleBuild), priority);
        return true;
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
}
