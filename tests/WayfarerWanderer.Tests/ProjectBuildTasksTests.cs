using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Build menu runs: each item's task for Maven and Gradle at the project's root, nothing past Build for
/// an IntelliJ project, and Open… taking a build file for its folder.</summary>
public sealed class ProjectBuildTasksTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-build-menu-");

    public void Dispose() => TestFolders.Delete(root);

    [Theory]
    [InlineData(ProjectBuildKind.Build, JvmBuildSystem.Maven, "process-classes")]
    [InlineData(ProjectBuildKind.Rebuild, JvmBuildSystem.Maven, "clean process-classes")]
    [InlineData(ProjectBuildKind.Clean, JvmBuildSystem.Maven, "clean")]
    [InlineData(ProjectBuildKind.Package, JvmBuildSystem.Maven, "package")]
    [InlineData(ProjectBuildKind.Build, JvmBuildSystem.Gradle, "classes --console=plain")]
    [InlineData(ProjectBuildKind.Rebuild, JvmBuildSystem.Gradle, "clean --console=plain classes")]
    [InlineData(ProjectBuildKind.Clean, JvmBuildSystem.Gradle, "clean --console=plain")]
    [InlineData(ProjectBuildKind.Package, JvmBuildSystem.Gradle, "assemble --console=plain")]
    public void EachItemRunsItsTaskOnTheWholeProject(ProjectBuildKind kind, JvmBuildSystem system, string expected)
    {
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd", "gradlew", "gradlew.bat" })
        {
            File.WriteAllText(Path.Combine(root, wrapper), string.Empty);
        }
        TestFolders.MakeExecutable(Path.Combine(root, "mvnw"), Path.Combine(root, "gradlew"));
        (string task, IReadOnlyList<string> arguments) = ProjectBuildTasks.Of(kind, system)!.Value;
        JvmBuildRequest request = new(root, ".", task, arguments);
        JdkRegistry none = new(null, () => [], Path.Combine(root, "no-intellij"));
        JvmBuildAdapter adapter = system == JvmBuildSystem.Maven ? new MavenJvmBuildAdapter { Registry = none } : new GradleJvmBuildAdapter { Registry = none };

        // No -pl for Maven and no :module: prefix for Gradle: the whole project.
        Assert.Equal(expected, string.Join(' ', adapter.Command(request).ArgumentList));
    }

    [Fact]
    public void AnIntelliJProjectOnlyBuilds()
    {
        Assert.Equal("classes", ProjectBuildTasks.Of(ProjectBuildKind.Build, JvmBuildSystem.Idea)?.Task);
        Assert.All(new[] { ProjectBuildKind.Rebuild, ProjectBuildKind.Clean, ProjectBuildKind.Package },
            kind => Assert.Null(ProjectBuildTasks.Of(kind, JvmBuildSystem.Idea)));
    }

    [Fact]
    public void OpenTakesABuildFileForItsFolder()
    {
        foreach (string name in new[] { "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts" })
        {
            string file = Path.Combine(root, name);
            File.WriteAllText(file, string.Empty);
            Assert.Equal(root, EditorWindow.ProjectFolderOf(file));
        }
        string other = Path.Combine(root, "Main.java");
        File.WriteAllText(other, string.Empty);
        Assert.Equal(other, EditorWindow.ProjectFolderOf(other));
        Assert.Equal(root, EditorWindow.ProjectFolderOf(root));
    }
}
