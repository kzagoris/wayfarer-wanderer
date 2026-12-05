using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public sealed partial class JvmLanguageClient
{
    private readonly JdtImportHealth? javaImport;

    public IReadOnlyList<JavaImportProblem> JavaImportProblems => javaImport?.Problems ?? [];

    public JavaImportProblem? JavaImportProblemFor(string path) => javaImport?.ProblemFor(path);

    public static JavaImportProblem? JavaImportProblemFor(
        WorkspaceSnapshot snapshot, string path, IReadOnlyList<JavaImportProblem> problems) =>
        JdtImportHealth.ForPath(snapshot, problems, path);

    private void CheckJavaImportRecovery()
    {
        if (javaImport is null || !ownsState || !Commands.Contains("java.project.getSettings"))
            return;
        var (attempt, model, candidates) = javaImport.Recovery();
        // Only a fresh server can establish recovery. An update notification on a reused server
        // can arrive before its old classpath has been replaced.
        if (attempt == 1 && candidates.Length > 0)
            _ = VerifyJavaImportRecoveryAsync(javaImport, attempt, model, candidates);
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

    private async Task<bool> JavaProjectMatchesAsync(JvmBuildSystem buildSystem, JvmModule module, CancellationToken cancel)
    {
        if (module.Problem is not null) return false;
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
        if (JdtImportHealth.String(settings, vmLocation) is not { Length: > 0 } vm || !Directory.Exists(vm)
            || !settings.TryGetProperty(natures, out JsonElement projectNatures)
            || projectNatures.ValueKind != JsonValueKind.Array
            || !projectNatures.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.ValueEquals(buildNature))
            || !settings.TryGetProperty(entries, out JsonElement classpath) || classpath.ValueKind != JsonValueKind.Array)
            return false;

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
        return sourceRoots.Length > 0 && sourceRoots.All(reportedSources.Contains)
            && libraries.Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).All(reportedLibraries.Contains);
    }
}
