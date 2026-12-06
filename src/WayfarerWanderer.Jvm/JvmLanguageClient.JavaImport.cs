using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public sealed partial class JvmLanguageClient
{
    private readonly JdtImportHealth? javaImport;

    public IReadOnlyList<JavaImportProblem> JavaImportProblems => javaImport?.Problems ?? [];

    /// <summary>The JDT LS this client started, read when it started; null for another language's server.</summary>
    public JdtlsInstall? JdtlsInstall { get; private set; }

    /// <summary>JDT LS's own log, which holds every entry it forwarded and those it did not; null for another server.</summary>
    public string? ServerLogPath => language == "java" && state is { } workspace ? Path.Combine(workspace, "workspace", ".metadata", ".log") : null;

    public JavaImportProblem? JavaImportProblemFor(string path) => javaImport?.ProblemFor(path);

    public static JavaImportProblem? JavaImportProblemFor(
        WorkspaceSnapshot snapshot, string path, IReadOnlyList<JavaImportProblem> problems) =>
        JdtImportHealth.ForPath(snapshot, problems, path);

    private void CheckJavaImportRecovery()
    {
        if (javaImport is null || !Commands.Contains("java.project.getSettings"))
            return;
        var (attempt, model, candidates) = javaImport.Recovery();
        // Every start compares the server's classpath with Wayfarer's import: a failure no log rule knows still shows.
        if (attempt == 1)
            _ = CompareJavaClasspathsAsync(javaImport, model);
        // Only a fresh server can establish recovery. An update notification on a reused server
        // can arrive before its old classpath has been replaced.
        if (ownsState && attempt == 1 && candidates.Length > 0)
            _ = VerifyJavaImportRecoveryAsync(javaImport, attempt, model, candidates);
    }

    /// <summary>Reports each Java module whose classpath in the server holds under half the jars Wayfarer's import found,
    /// unless a problem already covers it. A server that cannot answer is no evidence either way.</summary>
    private async Task CompareJavaClasspathsAsync(JdtImportHealth health, WorkspaceSnapshot model)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        bool changed = false;
        foreach (JvmModule module in model.Modules.Where(module => module.Problem is null
            && module.SourceRoots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava && Directory.Exists(root.Path))))
        {
            if (health.Covers(module.Root)) continue;
            JavaClasspathSeen? seen;
            try { seen = await JavaClasspathAsync(model.BuildSystem, module, timeout.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                return;
            }
            if (seen is { } counted)
                changed |= health.ObserveClasspath(module, counted.BuildNature ? counted.SeenJars : 0, counted.ExpectedJars);
        }
        if (changed) StatusChanged?.Invoke();
    }

    private async Task VerifyJavaImportRecoveryAsync(JdtImportHealth health, long attempt, WorkspaceSnapshot model, JavaImportProblem[] problems)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        Dictionary<string, bool> verified = new(PathNames.Comparer);
        foreach (JavaImportProblem problem in problems)
        {
            JvmModule[] affected = [.. model.Modules.Where(module => JdtImportHealth.Affects(model, problem, module.Root)
                && module.SourceRoots.Any(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava))];
            bool recovered = affected.Length > 0;
            foreach (JvmModule module in affected)
            {
                if (!verified.TryGetValue(module.Root, out bool matches))
                {
                    try { matches = await JavaProjectMatchesAsync(model.BuildSystem, module, timeout.Token).ConfigureAwait(false); }
                    catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
                    {
                        // The server could not provide evidence of recovery. Keep the last confirmed failure.
                        matches = false;
                    }
                    verified[module.Root] = matches;
                }
                recovered &= matches;
            }
            if (recovered && health.ConfirmRecovery(attempt, problem))
                StatusChanged?.Invoke();
        }
    }

    /// <summary>What the server's classpath of a module holds against Wayfarer's import: whether it is a build project with a
    /// JDK, whether every source root is there, and how many of the jars Wayfarer found it lists.</summary>
    private sealed record JavaClasspathSeen(bool BuildNature, bool HasJdk, bool AllSources, int SeenJars, int ExpectedJars);

    private async Task<bool> JavaProjectMatchesAsync(JvmBuildSystem buildSystem, JvmModule module, CancellationToken cancel)
    {
        if (module.Problem is not null) return false;
        return await JavaClasspathAsync(buildSystem, module, cancel).ConfigureAwait(false) is { BuildNature: true, HasJdk: true, AllSources: true } seen
            && seen.SeenJars == seen.ExpectedJars;
    }

    /// <summary>The server's classpath of <paramref name="module"/> counted against Wayfarer's import; null when the server's
    /// answer is not a project's settings.</summary>
    private async Task<JavaClasspathSeen?> JavaClasspathAsync(JvmBuildSystem buildSystem, JvmModule module, CancellationToken cancel)
    {
        const string vmLocation = "org.eclipse.jdt.ls.core.vm.location";
        const string natures = "org.eclipse.jdt.ls.core.natureIds";
        const string entries = "org.eclipse.jdt.ls.core.classpathEntries";
        JsonElement settings = await RequestAsync("workspace/executeCommand", new
        {
            command = "java.project.getSettings",
            arguments = new object[] { new Uri(module.Root).AbsoluteUri, new[] { vmLocation, natures, entries } },
        }, cancel).ConfigureAwait(false);
        string buildNature = buildSystem switch
        {
            JvmBuildSystem.Gradle => "org.eclipse.buildship.core.gradleprojectnature",
            JvmBuildSystem.Maven => "org.eclipse.m2e.core.maven2Nature",
            _ => "org.eclipse.jdt.core.javanature",
        };
        if (settings.ValueKind != JsonValueKind.Object
            || !settings.TryGetProperty(entries, out JsonElement classpath) || classpath.ValueKind != JsonValueKind.Array)
            return null;
        bool hasJdk = JdtImportHealth.String(settings, vmLocation) is { Length: > 0 } vm && Directory.Exists(vm);
        bool hasNature = settings.TryGetProperty(natures, out JsonElement projectNatures) && projectNatures.ValueKind == JsonValueKind.Array
            && projectNatures.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.ValueEquals(buildNature));

        const int libraryEntry = 1, sourceEntry = 3; // Eclipse IClasspathEntry kinds.
        HashSet<string> reportedSources = new(PathNames.Comparer);
        HashSet<string> reportedLibraries = new(PathNames.Comparer);
        foreach (JsonElement entry in classpath.EnumerateArray())
        {
            if (JdtImportHealth.String(entry, "path") is not { } path || !entry.TryGetProperty("kind", out JsonElement kind)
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
}
