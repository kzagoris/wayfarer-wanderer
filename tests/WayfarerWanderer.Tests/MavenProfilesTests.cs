using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Maven profiles seen and chosen in Project Structure, and the files that no module of the build has.</summary>
public sealed class MavenProfilesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-profiles-");

    public void Dispose() => TestFolders.Delete(root);

    private void Write(string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private WorkspaceSnapshot Snapshot()
    {
        JvmToolchain none = new(null, null, null);
        string core = Path.Combine(root, "core");
        return new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), none,
        [
            new(".", "top", root, [], new JvmClasspath([], [], []), none, none, none, [], []) { Key = TestKeys.Module("."), ActiveProfiles = ["auto"] },
            new("core", "core", core, [], new JvmClasspath([], [], []), none, none, none, [], [])
            {
                Key = TestKeys.Module("core"),
                SourceSets = [new("core:main", "main", false, [new(Path.Combine(core, "src", "main", "java"), JvmSourceKind.MainJava)], [], [], [])
                    { Key = TestKeys.Set("core:main"), Generators = [new(Path.Combine(core, "target", "generated-sources"), ["x:y"])] }],
            },
            new("torn", "torn", Path.Combine(root, "torn"), [], new JvmClasspath([], [], []), none, none, none, [], []) { Key = TestKeys.Module("torn"), Problem = "no POM" },
        ]);
    }

    [AvaloniaFact]
    public void ProfilesAreListedAndChosenForTheProject()
    {
        Write("pom.xml", "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><profiles><profile><id>testsuite</id></profile><profile><id>auto</id></profile></profiles></project>");
        Write("core/pom.xml", "<project><profiles><profile><id> inner </id></profile><profile><id>auto</id></profile></profiles></project>");
        Write(".wayfarer/project.json", """{ "schema": 2, "jdk": { "name": null, "feature": 21, "vendor": null }, "mavenProfiles": ["-inner"] }""");
        Assert.Equal([new("auto", true, null), new("inner", false, false), new("testsuite", false, null)], MavenProfiles.Of(root, Snapshot()));

        ProjectStructureDialog dialog = new(root, Snapshot(), ProjectStructureDialog.ProjectPage);
        dialog.ChooseMavenProfile("testsuite", true);
        dialog.ChooseMavenProfile("auto", false);
        Assert.True(dialog.Changed);
        Assert.Equal(["-inner", "testsuite", "-auto"], ProjectJdk.MavenProfiles(root));
        Assert.Equal(21, ProjectJdk.Requirement(root, new JdkRegistry(null, () => [], root))?.Feature);
        // Back to what Maven does by itself.
        dialog.ChooseMavenProfile("testsuite", false);
        dialog.ChooseMavenProfile("auto", true);
        dialog.ChooseMavenProfile("inner", true);
        Assert.Empty(ProjectJdk.MavenProfiles(root));
        Assert.DoesNotContain("mavenProfiles", File.ReadAllText(ProjectJdk.FileOf(root)), StringComparison.Ordinal);
    }

    /// <summary>A model kept from before a profile, a JDK or a path variable was chosen is of another project, as far as it goes; what
    /// was chosen is not to be read off what is kept.</summary>
    [Fact]
    public void WhatIsChosenForAProjectTellsItsImportsApart()
    {
        ProjectHostImporter importer = new();
        string Maven() => importer.SettingsOf(root, JvmBuildSystem.Maven);
        string none = Maven();
        Assert.Equal(none, Maven());
        MavenProfiles.Choose(root, new("testsuite", false, null), true);
        string on = Maven();
        ProjectJdk.WriteMavenProfiles(root, ["-testsuite"]);
        string off = Maven();
        ProjectJdk.WriteMavenProfiles(root, []);
        Assert.Equal(none, Maven());
        ProjectJdk.Write(root, new JdkRequirement(null, 21, null));
        string jdk = Maven();
        string tool = new ProjectHostImporter { BuildTool = "/opt/maven" }.SettingsOf(root, JvmBuildSystem.Maven);
        Assert.Equal(5, new[] { none, on, off, jdk, tool }.Distinct().Count());
        Assert.All([none, on, off, jdk, tool], said => Assert.Matches("^[0-9A-F]{64}$", said));
    }

    [Fact]
    public void AFileInNoSourceFolderIsNotTheBuilds()
    {
        WorkspaceSnapshot snapshot = Snapshot();
        Assert.True(snapshot.Has(Path.Combine(root, "core", "src", "main", "java", "a", "A.java")));
        Assert.True(snapshot.Has(Path.Combine(root, "core", "target", "generated-sources", "x", "G.java")));
        Assert.False(snapshot.Has(Path.Combine(root, "testsuite", "src", "main", "java", "T.java")));
        Assert.False(snapshot.Has(Path.Combine(root, "core", "examples", "E.java")));
        // Of a module that could not be read nothing is known.
        Assert.True(snapshot.Has(Path.Combine(root, "torn", "src", "main", "java", "T.java")));
    }
}
