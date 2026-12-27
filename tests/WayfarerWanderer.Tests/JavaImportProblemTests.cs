using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Java server's answer to a model becomes: which module a problem is of, which file it bears on, and what
/// the next server makes of it.</summary>
public sealed class JavaImportProblemTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wayfarer-java-import");

    [Fact]
    public void AProblemBearsOnItsOwnModulesFilesAndOneOfTheWholeProjectOnAll()
    {
        string linked = Path.Combine(Path.GetTempPath(), "shared-sources");
        WorkspaceSnapshot snapshot = Snapshot(Module("app") with { SourceSets = [HandModels.MainSet("app", [new(linked, JvmSourceKind.MainJava)])] }, Module("other"));
        string app = Path.Combine(root, "app", "src", "Application.java"), other = Path.Combine(root, "other", "src", "Other.java");
        JavaImportProblem own = new(Path.Combine(root, "app"), "One module.", "One module."), all = new(null, "All of it.", "All of it.");
        Assert.Same(own, JavaImportProblem.For(snapshot, [own], app));
        Assert.Same(own, JavaImportProblem.For(snapshot, [own], Path.Combine(linked, "Application.java")));
        Assert.Null(JavaImportProblem.For(snapshot, [own], other));
        Assert.Same(all, JavaImportProblem.For(snapshot, [own, all], other));
        Assert.Same(own, JavaImportProblem.For(snapshot, [all, own], app));
    }

    [Fact]
    public void TheServersAnswerBecomesAProblemForEachModule()
    {
        WorkspaceSnapshot snapshot = Snapshot(Module("app"), Module("other"), Module("fine"));
        JdtProject Project(string module, string set, int level) =>
            new($"{module}.{set}", $"{module}:{set}", module, Path.Combine(root, module), set == "test") { Level = level };
        static JavaProjectState State(string name, params string[] problems) => new(name, null, null, 1, 0, problems);
        JavaImportProblem[] problems = JvmLanguageClient.Problems(snapshot,
            [Project("app", "main", 17), Project("app", "test", 17), Project("other", "main", 17), Project("other", "test", 28), Project("fine", "main", 27)],
            new JavaModelApplied(1, "27", 5, 0, 0, 1, [State("app.main"), State("app.test", "no such folder", "and more"), State("other.main"), State("other.test"), State("fine.main")]), 27);
        Assert.Equal(["app", "other"], problems.Select(problem => Path.GetFileName(problem.ModuleRoot)));
        Assert.Contains("no such folder", problems[0].Summary, StringComparison.Ordinal);
        Assert.Equal($"app.test: no such folder{Environment.NewLine}app.test: and more", problems[0].Details);
        Assert.Equal(new ServerTooOldForJava(28, 27), problems[1].Cause);
    }

    [Fact]
    public void AFreshWorkspaceFollowsAServerThatCouldNotTakeTheProject()
    {
        JavaImportCarryOver carryOver = new();
        Assert.Equal(root, carryOver.CacheRoot(root));
        carryOver.Take([new JavaImportProblem(Path.Combine(root, "app"), "One module.", "One module.")]);
        Assert.Equal(root, carryOver.CacheRoot(root));
        carryOver.Take([new JavaImportProblem(null, "Import failed.", "Import failed.")]);
        Assert.Null(carryOver.CacheRoot(root));
        carryOver.Clear();
        Assert.Equal(root, carryOver.CacheRoot(root));
        Assert.Null(carryOver.CacheRoot(root, retry: true));
    }

    private JvmModule Module(string name)
    {
        JvmToolchain jdk = new(null, 27, null);
        return new(name, name, Path.Combine(root, name), jdk, jdk, jdk, [], [])
            { Key = TestKeys.Module(name), SourceSets = [HandModels.MainSet(name, [new(Path.Combine(root, name, "src"), JvmSourceKind.MainJava)])] };
    }

    private WorkspaceSnapshot Snapshot(params JvmModule[] modules) =>
        new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "build.gradle.kts"), new(null, 27, null), modules);
}
