using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>The one JDK resolver: a table and this machine's choices in their own files, read through one release probe,
/// serving tooling selection, launch resolution, project resolution and the missing-JDK banner.</summary>
public sealed class JdkEnvironmentTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-jdk-environment-");

    public void Dispose() => TestFolders.Delete(root);

    [Fact]
    public void OneEnvironmentServesEveryDecisionFromItsOwnTwoFiles()
    {
        string home = FakeJdk("t21", "21.0.5", "Eclipse Adoptium");
        JdkRegistry registry = new(Path.Combine(root, "state", "jdks.json"), () => [home], Path.Combine(root, "no-intellij"));
        ProjectJdkChoices choices = new(Path.Combine(root, "state", "project-jdks.json"));
        JdkEnvironment environment = new(registry, choices);

        // Platform-wide table and per-machine choices stay two distinct files.
        Assert.NotEqual(environment.Registry.File, environment.Choices.File);
        Jdk jdk = Assert.Single(environment.All());
        Assert.Equal(21, environment.Probe(home)!.Feature);
        Assert.Equal(21, environment.Release(home));
        Assert.Null(environment.Release(Path.Combine(root, "nothing")));

        // Tooling: the chosen JDK, not a scan of the disk.
        environment.ToolingName = jdk.Name;
        Assert.Equal(home, environment.FindTooling().Home);

        // Launch: the named JDK, refused when the module compiles for a later one.
        JvmModule module = Module(compilesFor: 17);
        JvmLaunchConfiguration configuration = new() { Name = "App", Module = "app", MainClass = "example.App", Jdk = jdk.Name };
        Assert.Equal(home, environment.ResolveLaunchHome(module, configuration));
        Assert.Throws<InvalidDataException>(() => environment.ResolveLaunchHome(Module(compilesFor: 25), configuration));

        // Project: the shared requirement resolves here; a per-machine choice wins over it.
        string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        ProjectJdk.Write(project, new JdkRequirement("temurin-21", 21, "temurin"));
        Assert.Equal(new JdkRequirement("temurin-21", 21, "temurin", JdkRequirement.Project), environment.ProjectRequirement(project));
        Assert.Equal(home, environment.ResolveProject(project)?.Home);

        // Missing: the banner's diagnosis and the choice it offers.
        JvmToolchain missing = new(null, 25, null) { Requirement = new JdkRequirement(null, 25, null, JdkRequirement.GradleToolchain) };
        JvmModule asks = new("api", "api", root, [], new JvmClasspath([], [], []), new JvmToolchain(home, 21, null), missing, missing, [], []) { Key = TestKeys.Module("api") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), new JvmToolchain(home, 21, null), [asks]);
        MissingJdk entry = Assert.Single(environment.Missing(snapshot));
        Assert.Equal("Module 'api' needs JDK 25 (any vendor). No installed JDK matches.", environment.SayMissing([entry]));
        Assert.Empty(environment.MissingCandidates(entry.Requirement));
        Assert.Equal([jdk], environment.MissingCandidates(new JdkRequirement(null, 21, null)));
    }

    private static JvmModule Module(int compilesFor)
    {
        JvmToolchain toolchain = new(null, compilesFor, null);
        return new JvmModule("app", "app", "/work/app", [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain, [], []) { Key = TestKeys.Module("app") };
    }

    private string FakeJdk(string name, string version, string vendor)
    {
        string home = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\nIMPLEMENTOR=\"{vendor}\"\n");
        return home;
    }
}
