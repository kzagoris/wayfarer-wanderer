using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

public sealed class JavaImportHealthTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-java-import-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void BuildshipFailureSurvivesReadyAndOnlyAffectsItsModule()
    {
        WorkspaceSnapshot snapshot = Snapshot();
        JdtImportHealth health = new(snapshot);
        Assert.False(health.Observe("window/logMessage", Note("Unexpected internal exception")));
        Assert.True(health.Observe("window/logMessage", FailedSync()));
        Assert.False(health.Observe("language/status", JsonSerializer.SerializeToElement(new { type = "Started", message = "Ready" })));

        string app = Path.Combine(root, "app", "src", "Application.java");
        JavaImportProblem problem = Assert.IsType<JavaImportProblem>(health.ProblemFor(app));
        Assert.Contains("Unsupported class file major version 71", problem.Summary);
        Assert.Contains("BuildActionFailureException", problem.Details);
        Assert.Null(health.ProblemFor(Path.Combine(root, "other", "src", "Other.java")));
    }

    [Fact]
    public void RetryRequiresEvidenceForTheCurrentAttemptAndFailedModule()
    {
        WorkspaceSnapshot snapshot = Snapshot();
        JdtImportHealth health = new(snapshot);
        health.Observe("window/logMessage", FailedSync());
        JavaImportProblem failure = Assert.Single(health.Problems);
        long retry = health.BeginAttempt(snapshot);
        Assert.False(health.ConfirmRecovery(retry - 1, failure));
        Assert.Single(health.Problems);
        Assert.True(health.ConfirmRecovery(retry, failure));
        Assert.Empty(health.Problems);

        health.Observe("window/logMessage", FailedSync());
        Assert.False(health.ConfirmRecovery(retry, Assert.Single(health.Problems)));
    }

    [Fact]
    public void StructuredCompatibilityErrorReplacesTheGenericFailure()
    {
        JdtImportHealth health = new(Snapshot());
        health.Observe("window/logMessage", FailedSync());
        string app = Path.Combine(root, "app") + Path.DirectorySeparatorChar;
        const string cause = "Cannot import app with Gradle 9.7.1 on Java 27.";
        Assert.True(health.Observe("language/eventNotification", JsonSerializer.SerializeToElement(new
        {
            eventType = 300,
            data = new { projectUri = new Uri(app).AbsoluteUri, message = cause },
        })));
        Assert.False(health.Observe("window/logMessage", FailedSync()));
        JavaImportProblem problem = Assert.Single(health.Problems);
        Assert.Equal(cause, problem.Summary);
        Assert.Contains("Unsupported class file major version 71", problem.Details);
    }

    [Fact]
    public void RejectedExecutionEnvironmentIsAnImportProblem()
    {
        JdtImportHealth health = new(Snapshot());
        Assert.True(health.Observe("window/logMessage", Note(
            "Dec 5, 2026, 7:26:52 AM Runtime at 'C:/jdks/temurin-27' is not compatible with the 'JavaSE-27' environment")));
        Assert.Contains("JavaSE-27", health.ProblemFor(Path.Combine(root, "app", "src", "Application.java"))!.Summary);
    }

    [Fact]
    public void OnlyBuildImportDiagnosticsBecomeHealthProblems()
    {
        JdtImportHealth health = new(Snapshot());
        JvmDiagnostic diagnostic = new(Path.Combine(root, "other", "src", "Other.java"), 0, 0, 0, 0,
            JvmDiagnosticSeverity.Error, "Could not calculate build plan: Plugin a:b:1 could not be resolved");
        Assert.False(health.Observe(diagnostic));
        Assert.True(health.Observe(diagnostic with { Path = Path.Combine(root, "other", "pom.xml") }));
        Assert.Null(health.ProblemFor(Path.Combine(root, "app", "src", "Application.java")));
        Assert.NotNull(health.ProblemFor(diagnostic.Path));
    }

    [Fact]
    public void GradleBuildFailureIncludesLinkedSourcesButLeavesAnIncludedBuildUsable()
    {
        WorkspaceSnapshot snapshot = Snapshot();
        string linked = Path.Combine(Path.GetTempPath(), "shared-sources");
        snapshot = snapshot with
        {
            Modules = [snapshot.Modules[0] with { SourceRoots = [new(linked, JvmSourceKind.MainJava)] }, snapshot.Modules[1]],
            BuildInputs = [new(Path.Combine(root, "other", "settings.gradle.kts"), 0, 0)],
        };
        JdtImportHealth health = new(snapshot);
        Assert.False(health.Observe("window/logMessage", Note(
            "Synchronize project unknown failed due to an error connecting to the Gradle build.")));
        Assert.True(health.Observe("language/eventNotification", JsonSerializer.SerializeToElement(new
        {
            eventType = "IncompatibleGradleJdkIssue",
            data = new { projectUri = new Uri(root + Path.DirectorySeparatorChar).AbsoluteUri, message = "Gradle cannot use this Java version." },
        })));
        Assert.NotNull(health.ProblemFor(Path.Combine(linked, "Application.java")));
        Assert.Null(health.ProblemFor(Path.Combine(root, "other", "src", "Other.java")));
    }

    [Fact]
    public async Task ClasspathShortfallIsAnImportProblem()
    {
        string[] jars = Jars(4);
        JvmModule app = Module("app", jars);
        JdtImportHealth health = new(SnapshotOf(app, Module("other")));
        JavaProjectSettingsQuery settings = Settings(moduleRoot => Path.GetFileName(moduleRoot) == "app"
            ? ProjectSettings(root, [GradleNature], (Path.Combine(app.Root, "src"), 3), (jars[0], 1))
            : JsonSerializer.SerializeToElement(new { }));
        Assert.True(await health.CheckAsync(settings, TestContext.Current.CancellationToken));
        JavaImportProblem problem = Assert.Single(health.Problems);
        Assert.Equal(new LibrariesMissing(1, 4), problem.Cause);
        Assert.NotNull(health.ProblemFor(Path.Combine(app.Root, "src", "Application.java")));
        Assert.Null(health.ProblemFor(Path.Combine(root, "other", "src", "Other.java")));
    }

    [Fact]
    public async Task ProjectWithoutItsBuildNatureCountsAsNoLibraries()
    {
        string[] jars = Jars(2);
        JvmModule app = Module("app", jars);
        JdtImportHealth health = new(SnapshotOf(app));
        JavaProjectSettingsQuery settings = Settings(_ => ProjectSettings(root, [],
            (Path.Combine(app.Root, "src"), 3), (jars[0], 1), (jars[1], 1)));
        Assert.True(await health.CheckAsync(settings, TestContext.Current.CancellationToken));
        Assert.Equal(new LibrariesMissing(0, 2), Assert.Single(health.Problems).Cause);
    }

    [Fact]
    public async Task FreshServerConfirmsRecoveryWhenTheProjectMatches()
    {
        string[] jars = Jars(2);
        JvmModule app = Module("app", jars);
        JdtImportHealth health = new(SnapshotOf(app),
            previous: [new JavaImportProblem(app.Root, "Import failed.", "Import failed.")], ownsState: true);
        JavaProjectSettingsQuery settings = Settings(_ => ProjectSettings(root, [GradleNature],
            (Path.Combine(app.Root, "src"), 3), (jars[0], 1), (jars[1], 1)));
        Assert.True(await health.CheckAsync(settings, TestContext.Current.CancellationToken));
        Assert.Empty(health.Problems);
    }

    [Fact]
    public async Task ReusedServerCannotConfirmRecovery()
    {
        string[] jars = Jars(1);
        JvmModule app = Module("app", jars);
        JdtImportHealth health = new(SnapshotOf(app),
            previous: [new JavaImportProblem(app.Root, "Import failed.", "Import failed.")], ownsState: false);
        JavaProjectSettingsQuery settings = Settings(_ => ProjectSettings(root, [GradleNature],
            (Path.Combine(app.Root, "src"), 3), (jars[0], 1)));
        Assert.False(await health.CheckAsync(settings, TestContext.Current.CancellationToken));
        Assert.Single(health.Problems);
    }

    [Fact]
    public async Task RecoveryKeepsTheProblemWhenTheProjectDoesNotMatch()
    {
        JvmModule app = Module("app");
        JdtImportHealth health = new(SnapshotOf(app),
            previous: [new JavaImportProblem(app.Root, "Import failed.", "Import failed.")], ownsState: true);
        JavaProjectSettingsQuery settings = Settings(_ => JsonSerializer.SerializeToElement(new { }));
        Assert.False(await health.CheckAsync(settings, TestContext.Current.CancellationToken));
        Assert.Single(health.Problems);
    }

    [Fact]
    public void CacheRootIsWithheldWhileAFailureWaitsToBeRechecked()
    {
        JavaImportCarryOver carryOver = new();
        Assert.Equal(root, carryOver.CacheRoot(root));
        carryOver.Take([new JavaImportProblem(null, "Import failed.", "Import failed.")]);
        Assert.Null(carryOver.CacheRoot(root));
        carryOver.Clear();
        Assert.Equal(root, carryOver.CacheRoot(root));
        Assert.Null(carryOver.CacheRoot(root, retry: true));
    }

    private const string GradleNature = "org.eclipse.buildship.core.gradleprojectnature";

    private string[] Jars(int count) => [.. Enumerable.Range(0, count).Select(index => Path.Combine(root, "lib", $"library-{index}.jar"))];

    private JvmModule Module(string name, params string[] libraries)
    {
        JvmToolchain jdk = new(null, 27, null);
        string sources = Path.Combine(root, name, "src");
        Directory.CreateDirectory(sources);
        return new(name, name, Path.Combine(root, name), [new(sources, JvmSourceKind.MainJava)],
            new(libraries, [], []), jdk, jdk, jdk, [], []);
    }

    private WorkspaceSnapshot Snapshot() => SnapshotOf(Module("app"), Module("other"));

    private WorkspaceSnapshot SnapshotOf(params JvmModule[] modules)
    {
        JvmToolchain jdk = new(null, 27, null);
        return new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "build.gradle.kts"), jdk, modules);
    }

    private static JavaProjectSettingsQuery Settings(Func<string, JsonElement> answer) =>
        (moduleRoot, _, _) => Task.FromResult(answer(moduleRoot));

    private static JsonElement ProjectSettings(string jdk, string[] natures, params (string Path, int Kind)[] entries) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["org.eclipse.jdt.ls.core.vm.location"] = jdk,
            ["org.eclipse.jdt.ls.core.natureIds"] = natures,
            ["org.eclipse.jdt.ls.core.classpathEntries"] = entries.Select(entry => new { path = entry.Path, kind = entry.Kind }).ToArray(),
        });

    private static JsonElement FailedSync() => Note(
        "Dec 5, 2026, 7:26:52 AM Synchronize project app failed due to an error connecting to the Gradle build.\n"
        + "org.gradle.tooling.BuildActionFailureException: The supplied phased action failed\n"
        + "Caused by: java.lang.IllegalArgumentException: Unsupported class file major version 71");

    private static JsonElement Note(string message) => JsonSerializer.SerializeToElement(new { type = 3, message });
}
