using System.Text.Json;
using System.Text.Json.Nodes;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>A project asks for its JDK by requirement in <c>.wayfarer/project.json</c> (schema 2), resolved against the
/// JDK table by the order the golden <c>jdk-resolution.json</c> sets, which the host's tests read too.</summary>
public sealed class ProjectJdkTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-project-jdk-");

    public void Dispose() => TestFolders.Delete(root);

    public static TheoryData<string> GoldenCases()
    {
        TheoryData<string> cases = [];
        foreach (JsonNode? item in Golden()["cases"]!.AsArray())
        {
            cases.Add(item!["why"]!.GetValue<string>());
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public void RequirementsResolveInTheSharedOrder(string why)
    {
        JsonObject golden = Golden();
        List<Jdk> table = [.. golden["jdks"]!.AsArray().Select(jdk => new Jdk(
            jdk!["name"]!.GetValue<string>(), jdk["home"]!.GetValue<string>(), jdk["version"]!.GetValue<string>(),
            jdk["feature"]!.GetValue<int>(), jdk["vendor"]?.GetValue<string>(), JdkOrigin.Added))];
        JsonNode item = golden["cases"]!.AsArray().First(c => c!["why"]!.GetValue<string>() == why)!;
        JsonNode requirement = item["requirement"]!;
        JdkRequirement wanted = new(requirement["name"]?.GetValue<string>(), requirement["feature"]?.GetValue<int>(), requirement["vendor"]?.GetValue<string>());
        Assert.Equal(item["chosen"]?.GetValue<string>(), JdkResolution.Choose(wanted, table)?.Name);
    }

    [Fact]
    public void DistributionsReadAsTheGoldenFileSays()
    {
        foreach (JsonNode? item in Golden()["distributions"]!.AsArray())
        {
            Assert.Equal(item!["distribution"]!.GetValue<string>(), JdkRegistry.Distribution(item["vendor"]?.GetValue<string>()));
        }
    }

    [Fact]
    public void ASchemaTwoRequirementRoundTripsAndKeepsOtherKeys()
    {
        Write("""{ "schema": 1, "jdk": "C:/gone", "mavenProfiles": ["-slow"], "custom": { "kept": true } }""");
        ProjectJdk.Write(root, new JdkRequirement("temurin-21", 21, "temurin"));

        JsonObject written = JsonNode.Parse(File.ReadAllText(ProjectJdk.FileOf(root)))!.AsObject();
        Assert.Equal(2, written["schema"]!.GetValue<int>());
        Assert.Equal("temurin-21", written["jdk"]!["name"]!.GetValue<string>());
        Assert.Equal(21, written["jdk"]!["feature"]!.GetValue<int>());
        Assert.Equal("temurin", written["jdk"]!["vendor"]!.GetValue<string>());
        Assert.True(written["custom"]!["kept"]!.GetValue<bool>());
        Assert.Equal(["-slow"], ProjectJdk.MavenProfiles(root));
        Assert.Equal(new JdkRequirement("temurin-21", 21, "temurin", JdkRequirement.Project), ProjectJdk.Requirement(root, Isolated()));
    }

    [Fact]
    public void ARequirementResolvesAgainstTheTableAndAMissingOneDoesNot()
    {
        JdkRegistry registry = Isolated();
        string home = FakeJdk("a", "21.0.7", "Eclipse Adoptium");
        registry.Add(home);
        Write("""{ "schema": 2, "jdk": { "name": "work", "feature": 21, "vendor": "temurin" } }""");
        Assert.Equal(Path.GetFullPath(home), ProjectJdk.Resolve(root, registry)?.Home);

        Write("""{ "schema": 2, "jdk": { "name": null, "feature": 99, "vendor": null } }""");
        Assert.Null(ProjectJdk.Resolve(root, registry));
        Assert.Equal(99, ProjectJdk.Requirement(root, registry)?.Feature);
    }

    [Theory]
    // Spring Boot's and Spring Framework's.
    [InlineData(".sdkmanrc", "# Enable auto-env\n# java=8.0.1-tem\njava=25.0.5.1+5-librca\n", 25, "liberica")]
    [InlineData(".sdkmanrc", "maven=3.9.9\njava = 8.0.402-amzn # why\n", 8, "corretto")]
    [InlineData(".sdkmanrc", "java=21.0.2-open", 21, "openjdk")]
    [InlineData(".sdkmanrc", "java=22.3.1.r17-grl", 17, null)]
    [InlineData(".sdkmanrc", "gradle=8.9\n", null, null)]
    [InlineData(".tool-versions", "nodejs 22.1.0\njava temurin-21.0.5+11.0.LTS openjdk-17\n", 21, "temurin")]
    [InlineData(".tool-versions", "java graalvm-22.3.1+java11\n", 11, "graalvm")]
    [InlineData(".tool-versions", "java semeru-openj9-17.0.9+9_openj9-0.41.0\n", 17, "semeru")]
    [InlineData(".tool-versions", "javascript 17\n", null, null)]
    [InlineData(".java-version", "17\n", 17, null)]
    [InlineData(".java-version", "1.8\n", 8, null)]
    [InlineData(".java-version", "temurin64-21.0.5\n", 21, "temurin")]
    [InlineData(".java-version", "system\n", null, null)]
    public void AJdkManagersFileAsksForItsRelease(string file, string text, int? feature, string? vendor)
    {
        File.WriteAllText(Path.Combine(root, file), text);
        Assert.Equal(feature is null ? null : new JdkRequirement(null, feature, vendor, JdkRequirement.Project), ProjectJdk.Requirement(root, Isolated()));
    }

    [Fact]
    public void TheProjectsOwnFileAndThisMachinesChoiceComeBeforeAJdkManagers()
    {
        JdkRegistry registry = Isolated(Path.Combine(root, "jdks.json"));
        string twenty1 = registry.Add(FakeJdk("a", "21.0.7", "Eclipse Adoptium")).Home, twenty5 = registry.Add(FakeJdk("b", "25.0.1", "BellSoft")).Home;
        Jdk seventeen = registry.Add(FakeJdk("c", "17.0.9", "Azul Systems, Inc."));
        File.WriteAllText(Path.Combine(root, ".java-version"), "17\n");
        Assert.Equal(seventeen.Home, ProjectJdk.Resolve(root, registry)?.Home);
        File.WriteAllText(Path.Combine(root, ".sdkmanrc"), "java=25.0.5.1+5-librca\n");
        Assert.Equal(twenty5, ProjectJdk.Resolve(root, registry)?.Home);
        Write("""{ "schema": 2, "mavenProfiles": ["x"] }""");
        Assert.Equal(twenty5, ProjectJdk.Resolve(root, registry)?.Home);
        Write("""{ "schema": 2, "jdk": { "name": null, "feature": 21, "vendor": null } }""");
        Assert.Equal(twenty1, ProjectJdk.Resolve(root, registry)?.Home);
        ProjectJdkChoices choices = new(null);
        choices.Choose(root, seventeen.Name);
        Assert.Equal(seventeen.Home, ProjectJdk.Resolve(root, registry, choices)?.Home);
        // One no JDK here meets is asked for all the same: the window offers it.
        File.Delete(ProjectJdk.FileOf(root));
        File.WriteAllText(Path.Combine(root, ".sdkmanrc"), "java=99-tem\n");
        Assert.Null(ProjectJdk.Resolve(root, registry));
        Assert.Equal(99, ProjectJdk.Requirement(root, registry)?.Feature);
    }

    [Fact]
    public void ASchemaOnePathStillReadsForThisProjectWithoutTouchingTheTableOrTheFile()
    {
        string state = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        JdkRegistry registry = Isolated(Path.Combine(state, "jdks.json"));
        string home = FakeJdk("old", "17.0.12", "Amazon.com Inc.");
        string text = JsonSerializer.Serialize(new { schema = 1, jdk = home });
        Write(text, project);

        Assert.Equal(new JdkRequirement("corretto-17", 17, "corretto", JdkRequirement.Project), ProjectJdk.Requirement(project, registry));
        Assert.Equal(Path.GetFullPath(home), ProjectJdk.Resolve(project, registry)?.Home);
        Assert.Empty(registry.All());
        Assert.False(File.Exists(registry.File), "reading a project's file never writes the person's JDK table");
        Assert.Equal(text, File.ReadAllText(ProjectJdk.FileOf(project)));

        registry.Add(home, "work");
        Assert.Equal(new JdkRequirement("work", 17, "corretto", JdkRequirement.Project), ProjectJdk.Requirement(project, registry));
    }

    [Fact]
    public void ASchemaOnePathInsideTheProjectIsNotTaken()
    {
        string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        string planted = Path.Combine(project, "jdks", "planted");
        Directory.CreateDirectory(Path.Combine(planted, "bin"));
        File.WriteAllText(Path.Combine(planted, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(planted, "release"), "JAVA_VERSION=\"21.0.1\"\n");
        Write(JsonSerializer.Serialize(new { schema = 1, jdk = planted }), project);
        Assert.Null(ProjectJdk.Requirement(project, Isolated()));
        Assert.Null(ProjectJdk.Resolve(project, Isolated()));
    }

    [Fact]
    public void ASchemaOnePathThatIsGoneAskForNothingAndACorruptFileIsIgnored()
    {
        Write(JsonSerializer.Serialize(new { schema = 1, jdk = Path.Combine(root, "gone") }));
        Assert.Null(ProjectJdk.Requirement(root, Isolated()));
        Write("{ not json");
        Assert.Null(ProjectJdk.Requirement(root, Isolated()));
        Assert.Null(ProjectJdk.Resolve(root, Isolated()));
        Assert.Empty(ProjectJdk.MavenProfiles(root));
    }

    /// <summary>The choices as 0.6.3 wrote them (its <c>ProjectJdkChoices.Choose</c>) are read, and one more leaves them.</summary>
    [Fact]
    public void TheChoicesOfTheLastReleaseAreReadAndKept()
    {
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "state")).FullName, "project-jdks.json"), other = Path.Combine(root, "other");
        File.WriteAllText(file, $$"""{ "schema": 1, "choices": [ { "folder": {{JsonSerializer.Serialize(root)}}, "jdk": "mine" } ] }""");
        ProjectJdkChoices choices = new(file);
        Assert.Equal(("mine", null), (choices.Chosen(root), choices.Chosen(other)));
        choices.Choose(other, "its");
        Assert.Equal(("mine", "its"), (new ProjectJdkChoices(file).Chosen(root), new ProjectJdkChoices(file).Chosen(other)));
    }

    [Fact]
    public void APerMachineChoiceWinsOverTheSharedRequirementAndStaysOutOfTheFile()
    {
        JdkRegistry registry = Isolated();
        registry.Add(FakeJdk("a", "21.0.7", "Eclipse Adoptium"));
        string chosen = FakeJdk("b", "21.0.2", "Amazon.com Inc.");
        registry.Add(chosen, "mine");
        Write("""{ "schema": 2, "jdk": { "name": "temurin-21", "feature": 21, "vendor": "temurin" } }""");
        string before = File.ReadAllText(ProjectJdk.FileOf(root));
        ProjectJdkChoices choices = new(Path.Combine(root, "state", "project-jdks.json"));

        choices.Choose(root, "mine");
        Assert.Equal(Path.GetFullPath(chosen), ProjectJdk.Resolve(root, registry, choices)?.Home);
        Assert.Equal("mine", new ProjectJdkChoices(choices.File).Chosen(root));
        Assert.Equal(before, File.ReadAllText(ProjectJdk.FileOf(root)));

        choices.Choose(root, null);
        Assert.NotEqual(Path.GetFullPath(chosen), ProjectJdk.Resolve(root, registry, choices)?.Home);
    }

    /// <summary>The variant is the project's content: what is no name is a problem, said without its value, and nothing else is read in its place.</summary>
    [Theory]
    [InlineData("""{ "androidVariant": "paidRelease" }""", "paidRelease", null)]
    [InlineData("""{ "androidVariant": " paidRelease " }""", "paidRelease", null)]
    [InlineData("""{ "mavenProfiles": ["x"] }""", null, null)]
    [InlineData("""{ "androidVariant": null }""", null, null)]
    [InlineData("""{ "androidVariant": "  " }""", null, "androidVariant in .wayfarer/project.json is empty")]
    [InlineData("""{ "androidVariant": 7 }""", null, "androidVariant in .wayfarer/project.json is not the name of a variant, but a number")]
    [InlineData("""{ "androidVariant": true }""", null, "androidVariant in .wayfarer/project.json is not the name of a variant, but true or false")]
    [InlineData("""{ "androidVariant": ["secret"] }""", null, "androidVariant in .wayfarer/project.json is not the name of a variant, but a list")]
    [InlineData("""{ "androidVariant": { "name": "secret" } }""", null, "androidVariant in .wayfarer/project.json is not the name of a variant, but an object")]
    [InlineData("""{ "androidVariant": "paid\nRelease" }""", null, "androidVariant in .wayfarer/project.json has a character that no variant's name has")]
    [InlineData("""{ "androidVariant": "https://me:hunter2@host/x" }""", null, "androidVariant in .wayfarer/project.json has a character that no variant's name has")]
    [InlineData("""{ "androidVariant": "_paid" }""", null, "androidVariant in .wayfarer/project.json has a character that no variant's name has")]
    [InlineData("""{ "androidVariant": "a", "androidVariant": "b" }""", null, ".wayfarer/project.json does not read, so the Android variant it asks for is not known")]
    [InlineData("{ not json", null, ".wayfarer/project.json does not read, so the Android variant it asks for is not known")]
    [InlineData("[]", null, ".wayfarer/project.json does not read, so the Android variant it asks for is not known")]
    public void TheAndroidVariantIsANameOrAProblem(string text, string? name, string? problem)
    {
        Assert.Equal((null, null), ProjectJdk.AndroidVariant(root));
        Write(text);
        Assert.Equal((name, problem), ProjectJdk.AndroidVariant(root));
    }

    [Fact]
    public void AnAndroidVariantIsBoundedKeptAndPartOfWhatAnImportWentBy()
    {
        void Ask(string value) => Write($$"""{ "schema": 2, "androidVariant": {{value}}, "mavenProfiles": ["x"] }""");
        Ask($"\"{new string('a', 200)}\"");
        Assert.Equal((new string('a', 200), null), ProjectJdk.AndroidVariant(root));
        Ask($"\"{new string('a', 201)}\"");
        Assert.Equal((null, "androidVariant in .wayfarer/project.json is longer than the 200 characters a name may have"), ProjectJdk.AndroidVariant(root));

        // Neither what else is written there takes it out.
        Ask("\"paidRelease\"");
        ProjectJdk.WriteMavenProfiles(root, []);
        ProjectJdk.Write(root, new JdkRequirement(null, 21, null));
        Assert.Equal(("paidRelease", null), ProjectJdk.AndroidVariant(root));
        Assert.DoesNotContain("mavenProfiles", File.ReadAllText(ProjectJdk.FileOf(root)), StringComparison.Ordinal);

        File.WriteAllText(ProjectJdk.FileOf(root), new string(' ', ProjectJdk.LongestSettings) + "{}");
        Assert.Equal((null, ".wayfarer/project.json does not read, so the Android variant it asks for is not known"), ProjectJdk.AndroidVariant(root));

        // It is what an Android module is imported by, and no other: the settings that every Gradle build's kept model stands by have nothing of it.
        ProjectHostImporter importer = new();
        string[] names = ["ANDROID_HOME", "ANDROID_SDK_ROOT", "LSP_ANDROID_VARIANT"];
        string?[] before = [.. names.Select(Environment.GetEnvironmentVariable)];
        try
        {
            List<string> android = [], gradle = [];
            void Say()
            {
                android.Add(ProjectJdk.AndroidSettings(root));
                gradle.Add(importer.SettingsOf(root, JvmBuildSystem.Gradle));
            }
            foreach (string value in new[] { "null", "\"freeDebug\"", "\"paidRelease\"", "\"\"", "[]" })
            {
                Ask(value);
                Say();
            }
            foreach (string name in names)
            {
                Environment.SetEnvironmentVariable(name, root);
                Say();
            }
            Assert.Equal(8, android.Distinct().Count());
            Assert.Single(gradle.Distinct());
            Assert.All(android, said => Assert.DoesNotContain("paid", said, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            for (int at = 0; at < names.Length; at++) Environment.SetEnvironmentVariable(names[at], before[at]);
        }
    }

    internal static JsonObject Golden() =>
        JsonNode.Parse(File.ReadAllText(ProjectHostTests.Example("jdk-resolution.json")))!.AsObject();

    private void Write(string text, string? project = null)
    {
        string file = ProjectJdk.FileOf(project ?? root);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private JdkRegistry Isolated(string? file = null) => new(file, () => [], Path.Combine(root, "no-intellij"));

    private string FakeJdk(string name, string version, string vendor)
    {
        string home = Path.Combine(root, "jdks", name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\nIMPLEMENTOR=\"{vendor}\"\n");
        return home;
    }
}
