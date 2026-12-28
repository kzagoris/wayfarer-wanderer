using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using WayfarerWanderer.Jvm;
using Passenger.Core;

namespace WayfarerWanderer.Tests;

[Collection(JvmTrustCollection.Name)]
public sealed class NewProjectTests
{
    /// <summary>The console and service starters. A JavaFX starter opens a window and runs until it is closed, so it has
    /// tests of its own (<see cref="JavaFxBuilds"/>).</summary>
    public static TheoryData<NewProjectKind, NewProjectLanguage, NewProjectBuild> Templates()
    {
        TheoryData<NewProjectKind, NewProjectLanguage, NewProjectBuild> data = new();
        foreach (NewProjectKind kind in Enum.GetValues<NewProjectKind>().Where(kind => kind != NewProjectKind.JavaFx))
        {
            foreach (NewProjectLanguage language in Enum.GetValues<NewProjectLanguage>())
            {
                foreach (NewProjectBuild build in Enum.GetValues<NewProjectBuild>().Where(build =>
                             ProjectGenerator.Supports(kind, language, build)))
                {
                    data.Add(kind, language, build);
                }
            }
        }
        return data;
    }

    /// <summary>Every starter (console, Spring Boot, and JavaFX) generates its complete files, wrapper, launch
    /// configuration and provenance, imports, builds/tests, and launches cleanly without editing build files. Runs
    /// starters concurrently (heaviest first) to share the project host and amortize Maven/Gradle wall-clock time.</summary>
    [Fact]
    public async Task AllGeneratedStartersBuildRunTestsAndLaunchWithoutEditingBuildFiles()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        // Order heaviest templates first so no single Spring Boot/Kotlin/Gradle build creates a long tail.
        (NewProjectKind Kind, NewProjectLanguage Language, NewProjectBuild Build)[] cases =
        [
            (NewProjectKind.SpringBoot, NewProjectLanguage.Kotlin, NewProjectBuild.Gradle),
            (NewProjectKind.Application, NewProjectLanguage.Kotlin, NewProjectBuild.Maven),
            (NewProjectKind.SpringBoot, NewProjectLanguage.Kotlin, NewProjectBuild.Maven),
            (NewProjectKind.SpringBoot, NewProjectLanguage.Java, NewProjectBuild.Gradle),
            (NewProjectKind.SpringBoot, NewProjectLanguage.Java, NewProjectBuild.Maven),
            (NewProjectKind.Application, NewProjectLanguage.Kotlin, NewProjectBuild.Gradle),
            (NewProjectKind.Application, NewProjectLanguage.Java, NewProjectBuild.Gradle),
            (NewProjectKind.Application, NewProjectLanguage.Java, NewProjectBuild.Maven),
            (NewProjectKind.JavaFx, NewProjectLanguage.Java, NewProjectBuild.Maven),
            (NewProjectKind.JavaFx, NewProjectLanguage.Java, NewProjectBuild.Gradle),
            (NewProjectKind.Application, NewProjectLanguage.Java, NewProjectBuild.IntelliJ),
        ];

        // Resolve JDKs upfront so Assert.Skip propagates cleanly instead of wrapping in AggregateException.
        Dictionary<NewProjectLanguage, string> jdks = new()
        {
            [NewProjectLanguage.Java] = JdkHome(NewProjectLanguage.Java),
            [NewProjectLanguage.Kotlin] = JdkHome(NewProjectLanguage.Kotlin),
        };

        await Parallel.ForEachAsync(
            cases,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4),
                CancellationToken = cancel,
            },
            async (entry, ct) =>
            {
                if (entry.Kind == NewProjectKind.JavaFx)
                {
                    await VerifyJavaFxStarterAsync(entry.Build, jdks[entry.Language], ct);
                }
                else
                {
                    await VerifyStarterAsync(entry.Kind, entry.Language, entry.Build, jdks[entry.Language], ct);
                }
            });
    }

    private static async Task VerifyStarterAsync(
        NewProjectKind kind,
        NewProjectLanguage language,
        NewProjectBuild build,
        string jdkHome,
        CancellationToken cancel)
    {
        using TestFolder folder = new();
        ProjectGenerationOptions options = Options(folder.Path, kind, language, build, jdkHome);
        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(options, cancel);

        string destination = result.Destination;
        string extension = language == NewProjectLanguage.Java ? "java" : "kt";
        string entry = kind == NewProjectKind.SpringBoot ? "Application" : "App";
        if (build == NewProjectBuild.IntelliJ)
        {
            await AssertIntelliJModuleAsync(result, options);
        }
        else
        {
            string sourceRoot = language == NewProjectLanguage.Java ? "src/main/java" : "src/main/kotlin";
            string testRoot = language == NewProjectLanguage.Java ? "src/test/java" : "src/test/kotlin";
            Assert.True(File.Exists(Path.Combine(destination, sourceRoot, "com", "example", "wanderer", $"{entry}.{extension}")));
            Assert.True(File.Exists(Path.Combine(destination, testRoot, "com", "example", "wanderer",
                kind == NewProjectKind.SpringBoot ? $"ApplicationTest.{extension}" : $"AppTest.{extension}")));
            Assert.True(File.Exists(Path.Combine(destination, ".gitignore")));
            Assert.True(File.Exists(Path.Combine(destination, "README.md")));
            Assert.True(File.Exists(Path.Combine(destination, "THIRD_PARTY_NOTICES.md")));
            Assert.False(Directory.Exists(Path.Combine(destination, ".git")));
            Assert.Equal(JdkEnvironment.Current.Registry.Add(options.JdkHome).Home, ProjectJdk.Recorded(destination, JdkEnvironment.Current.Registry));
            AssertAsksForTheChosenJdk(destination, options);
            string[] gitignore = File.ReadAllLines(Path.Combine(destination, ".gitignore"));
            Assert.Contains(".wayfarer/*", gitignore);
            Assert.Contains("!.wayfarer/project.json", gitignore);

            string descriptor = File.ReadAllText(Path.Combine(destination,
                build == NewProjectBuild.Maven ? "pom.xml" : "build.gradle.kts"));
            Assert.Contains(language == NewProjectLanguage.Java ? JdkMajor(options.JdkHome)!.Value.ToString() : ProjectGenerator.KotlinVersion, descriptor);
            if (build == NewProjectBuild.Gradle)
            {
                Assert.True(File.Exists(Path.Combine(destination, "settings.gradle.kts")));
                Assert.False(File.Exists(Path.Combine(destination, "gradle.properties")));
                Assert.True(File.Exists(Path.Combine(destination, "gradle", "wrapper", "gradle-wrapper.jar")));
                Assert.True(File.Exists(Path.Combine(destination, "gradle", "wrapper", "gradle-wrapper.properties")));
                Assert.True(File.Exists(Path.Combine(destination, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew")));
                Assert.Equal("PK"u8.ToArray(),
                    File.ReadAllBytes(Path.Combine(destination, "gradle", "wrapper", "gradle-wrapper.jar")).Take(2));
            }
            else
            {
                Assert.True(File.Exists(Path.Combine(destination, ".mvn", "wrapper", "maven-wrapper.properties")));
                Assert.True(File.Exists(Path.Combine(destination, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw")));
                Assert.Contains("3.9.11", File.ReadAllText(Path.Combine(destination, ".mvn", "wrapper", "maven-wrapper.properties")));
            }
            if (kind == NewProjectKind.SpringBoot)
            {
                Assert.Contains(ProjectGenerator.SpringBootVersion, descriptor);
                Assert.Contains("@GetMapping", File.ReadAllText(Path.Combine(destination, sourceRoot,
                    "com", "example", "wanderer", $"Application.{extension}")));
            }
            if (kind == NewProjectKind.SpringBoot && language == NewProjectLanguage.Kotlin)
            {
                Assert.Contains("spring", descriptor);
            }
            Assert.Contains("retry", File.ReadAllText(Path.Combine(destination, "README.md")), StringComparison.OrdinalIgnoreCase);

            using JsonDocument launch = JsonDocument.Parse(File.ReadAllText(result.LaunchConfigurationPath));
            JsonElement launchElement = launch.RootElement;
            Assert.Equal("Run starter", launchElement.GetProperty("name").GetString());
            Assert.Equal("com.example.wanderer." + entry + (language == NewProjectLanguage.Kotlin ? "Kt" : ""),
                launchElement.GetProperty("mainClass").GetString());
            // A Maven or Gradle root project imports as module ".", which is how Run and Debug look the configuration up.
            Assert.Equal(".", launchElement.GetProperty("module").GetString());
            LaunchConfigurationStore store = new(Path.Combine(destination, ".wayfarer", "launches"));
            Assert.Single(await store.ListAsync(cancel));
            using JsonDocument provenance = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(destination, ".wayfarer", "template.json")));
            Assert.NotEmpty(provenance.RootElement.GetProperty("wrappers").EnumerateObject());
        }

        WorkspaceTrust.Trust(destination);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(destination, 1, cancel);
            JvmModule module = Assert.Single(snapshot.Modules);
            JvmBuildRequest request = new(destination, module.Id, build == NewProjectBuild.IntelliJ ? "classes" : "test", []);
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, request, cancellationToken: cancel);
            Assert.True(
                built.ExitCode == 0,
                $"The generated wrapper build failed for ({kind}, {language}, {build}):\n" + string.Join(Environment.NewLine, built.Output.Select(line => line.Line)));
            if (build == NewProjectBuild.IntelliJ)
            {
                Assert.Equal(JvmBuildSystem.Idea, snapshot.BuildSystem);
                // On JDK 25 or later the starter is a compact source file without a package (ProjectGenerator.InstanceMainJdk).
                string output = Path.Combine(destination, "out", "production", "wanderer-starter");
                Assert.True(File.Exists(JdkMajor(jdkHome) >= ProjectGenerator.InstanceMainJdk
                    ? Path.Combine(output, "App.class")
                    : Path.Combine(output, "com", "example", "wanderer", "App.class")));
            }
            else
            {
                Assert.Contains(built.Output, line => line.Line.Contains("BUILD SUCCESS", StringComparison.OrdinalIgnoreCase) ||
                                                    line.Line.Contains("BUILD SUCCESSFUL", StringComparison.OrdinalIgnoreCase));
            }

            JvmLaunchConfiguration configuration = new()
            {
                Name = "Acceptance",
                Module = module.Id,
                MainClass = module.MainClasses[0].ClassName,
                WorkingDirectory = module.Root,
                JavaHome = jdkHome,
                // A service's bootRun is cancelled below: run in the daemon, it would go on holding the project's
                // .gradle locks after the cancel and the folder could not be deleted. A Gradle of its own ends with it.
                BuildArguments = build == NewProjectBuild.Gradle && kind == NewProjectKind.SpringBoot ? ["--no-daemon"] : [],
                Arguments = kind == NewProjectKind.SpringBoot ? ["--server.port=0"] : []
            };
            using CancellationTokenSource stopping = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<string> lines = [];
            Task<ProcessResult> running = new JvmLaunch().RunAsync(
                snapshot,
                configuration,
                line =>
                {
                    lock (lines)
                    {
                        lines.Add(line.Line);
                    }
                    Match match = Regex.Match(line.Line, @"Tomcat started on port (\d+)");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int startedPort))
                    {
                        port.TrySetResult(startedPort);
                    }
                },
                stopping.Token);
            if (kind == NewProjectKind.Application)
            {
                ProcessResult launchResult = await running;
                Assert.True(
                    launchResult.ExitCode == 0,
                    $"The generated launch failed for ({kind}, {language}, {build}):\n" + string.Join(Environment.NewLine, launchResult.Output.Select(line => line.Line)));
                Assert.Contains(lines, line => line.Contains("Hello from Wanderer Starter!", StringComparison.Ordinal));
            }
            else
            {
                try
                {
                    int actualPort = await port.Task.WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, cancel);
                    using HttpClient client = new();
                    string response = await client.GetStringAsync($"http://127.0.0.1:{actualPort}/", cancel);
                    Assert.Equal("Hello from Wanderer Starter!", response);
                }
                catch (TimeoutException failure)
                {
                    throw new TimeoutException(
                        $"The generated service ({kind}, {language}, {build}) did not become ready:\n" + string.Join(Environment.NewLine, lines),
                        failure);
                }
                finally
                {
                    await stopping.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await running);
                }
            }
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(destination);
            WorkspaceTrust.TakeBack(destination);
        }
    }

    [Theory]
    [InlineData("GroupId", "123.bad")]
    [InlineData("GroupId", "bad..group")]
    [InlineData("ArtifactId", "-bad")]
    [InlineData("ArtifactId", "with space")]
    [InlineData("PackageName", "example..demo")]
    [InlineData("PackageName", "example.class")]
    [InlineData("PackageName", "123.example")]
    public void RejectsInvalidCoordinates(string property, string invalid)
    {
        using TestFolder folder = new();
        ProjectGenerationOptions options = Options(folder.Path) with
        {
            GroupId = property == "GroupId" ? invalid : "com.example",
            ArtifactId = property == "ArtifactId" ? invalid : "wanderer",
            PackageName = property == "PackageName" ? invalid : "com.example.wanderer"
        };
        Assert.Throws<ProjectGenerationException>(() => ProjectGenerator.Validate(options));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task KotlinStarterAcceptsJdkNewerThanKotlinTargetsAndCapsJvmTarget()
    {
        using TestFolder folder = new();
        string jdk = Path.Combine(folder.Path, "newer-jdk");
        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"), "");
        File.WriteAllText(Path.Combine(jdk, "release"), $"JAVA_VERSION=\"{ProjectGenerator.KotlinHighestJdk + 1}\"");
        string parent = Path.Combine(folder.Path, "projects");
        ProjectGenerationOptions kotlin = Options(parent, language: NewProjectLanguage.Kotlin, jdk: jdk);
        ProjectGenerationOptions java = Options(parent, language: NewProjectLanguage.Java, jdk: jdk);

        ProjectGenerator.Validate(kotlin);
        ProjectGenerator.Validate(java);
        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(kotlin, TestContext.Current.CancellationToken);
        string build = File.ReadAllText(Path.Combine(result.Destination, "build.gradle.kts"));
        Assert.Contains($"jvmToolchain({ProjectGenerator.KotlinHighestJdk})", build, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsJreAndOldJdkWithoutStartingAnything()
    {
        using TestFolder folder = new();
        string jdk = Path.Combine(folder.Path, "not-a-jdk");
        Directory.CreateDirectory(jdk);
        ProjectGenerationException missing = Assert.Throws<ProjectGenerationException>(
            () => ProjectGenerator.Validate(Options(folder.Path, jdk: jdk)));
        Assert.Contains("complete JDK", missing.Message);

        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"), "");
        File.WriteAllText(Path.Combine(jdk, "release"), "JAVA_VERSION=\"11.0.22\"");
        ProjectGenerationException old = Assert.Throws<ProjectGenerationException>(
            () => ProjectGenerator.Validate(Options(folder.Path, jdk: jdk)));
        Assert.Contains($"{ProjectGenerator.MinimumJdk} or newer", old.Message);
    }

    [Fact]
    public async Task CancellationPreservesEmptyDestinationAndRemovesOwnedStaging()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "cancelled");
        Directory.CreateDirectory(destination);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        ProjectGenerationOptions options = Options(folder.Path) with
        {
            Destination = destination,
            BeforePublish = _ => cancellation.Cancel()
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProjectGenerator.GenerateAsync(options, cancellation.Token));
        Assert.True(Directory.Exists(destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(folder.Path),
            path => path.Contains(".staging", StringComparison.Ordinal) || path.Contains(".lock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WriteFailureRemovesOnlyStagingAndPreservesDestination()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "write-failure");
        Directory.CreateDirectory(destination);
        ProjectGenerationOptions options = Options(folder.Path) with
        {
            Destination = destination,
            BeforePublish = _ => throw new IOException("simulated write failure")
        };

        await Assert.ThrowsAsync<ProjectGenerationException>(() =>
            ProjectGenerator.GenerateAsync(options, TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(folder.Path),
            path => path.Contains(".staging", StringComparison.Ordinal) || path.Contains(".lock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NonemptyDestinationIsNeverChanged()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "occupied");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "original");

        ProjectGenerationException failure = await Assert.ThrowsAsync<ProjectGenerationException>(() =>
            ProjectGenerator.GenerateAsync(Options(folder.Path) with { Destination = destination },
                TestContext.Current.CancellationToken));

        Assert.Contains("not empty", failure.Message);
        Assert.Equal("original", File.ReadAllText(Path.Combine(destination, "keep.txt")));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task EntryArrivingDuringNewDestinationPublicationWins()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "raced");
        ProjectGenerationOptions options = Options(folder.Path) with
        {
            Destination = destination,
            BeforePublish = _ =>
            {
                Directory.CreateDirectory(destination);
                File.WriteAllText(Path.Combine(destination, "concurrent.txt"), "other writer");
            }
        };

        await Assert.ThrowsAsync<ProjectGenerationException>(() =>
            ProjectGenerator.GenerateAsync(options, TestContext.Current.CancellationToken));
        Assert.Equal("other writer", File.ReadAllText(Path.Combine(destination, "concurrent.txt")));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task EntryArrivingInEmptyDestinationBeforePublicationWins()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "empty-then-raced");
        Directory.CreateDirectory(destination);
        ProjectGenerationOptions options = Options(folder.Path) with
        {
            Destination = destination,
            BeforePublish = _ => File.WriteAllText(Path.Combine(destination, "concurrent.txt"), "other writer")
        };

        await Assert.ThrowsAsync<ProjectGenerationException>(() =>
            ProjectGenerator.GenerateAsync(options, TestContext.Current.CancellationToken));
        Assert.Equal("other writer", File.ReadAllText(Path.Combine(destination, "concurrent.txt")));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task SupportsSpacesUnicodeAndProjectNameEscaping()
    {
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, "Τρόπος ζωής and spaces");
        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(Options(folder.Path) with
        {
            ProjectName = "Καλημέρα \"$κόσμε\"",
            Destination = destination,
            PackageName = "ελπίδα.demo"
        }, TestContext.Current.CancellationToken);

        string source = File.ReadAllText(Path.Combine(result.Destination, "src", "main", "kotlin", "ελπίδα", "demo", "App.kt"));
        Assert.Contains("Καλημέρα \\\"\\$κόσμε\\\"", source);
        Assert.True(File.Exists(Path.Combine(destination, "build.gradle.kts")));
    }

    [Fact]
    public async Task GenerationDefersGitRepositoryToolExecutionUntilExplicitTrust()
    {
        using TestFolder folder = new();
        string repository = PathNames.Canonical(Path.Combine(folder.Path, "repository"));
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        string destination = Path.Combine(repository, "new-project");
        using IDisposable ask = WorkspaceTrust.Ask(PathNames.Canonical(repository));
        Assert.False(WorkspaceTrust.Trusts(destination));

        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(
            Options(folder.Path) with { Destination = destination },
            TestContext.Current.CancellationToken);
        Assert.True(result.RequiresWorkspaceTrust);
        Assert.Throws<ProjectGenerationException>(() => ProjectGenerator.CheckWorkspaceTrust(destination));

        ask.Dispose();
        WorkspaceTrust.Trust(repository);
        ProjectGenerationResult trustedResult = await ProjectGenerator.GenerateAsync(
            Options(folder.Path) with { Destination = destination + "-next" },
            TestContext.Current.CancellationToken);
        Assert.False(trustedResult.RequiresWorkspaceTrust);
        ProjectGenerator.CheckWorkspaceTrust(destination);
        WorkspaceTrust.TakeBack(repository);
    }

    [Fact]
    public async Task WindowsLongDestinationPublishesAndCleans()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using TestFolder folder = new();
        string destination = Path.Combine(folder.Path, string.Join(Path.DirectorySeparatorChar,
            Enumerable.Repeat("long-folder-name", 15)));

        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(
            Options(folder.Path) with { Destination = destination },
            TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(result.Destination));
        Assert.True(File.Exists(Path.Combine(result.Destination, "build.gradle.kts")));
    }

    /// <summary>An IntelliJ module starter: its .iml and .idea beside src, no wrapper or build file, its own README and
    /// .gitignore in place of the common ones, and a launch of the module's App.</summary>
    private static async Task AssertIntelliJModuleAsync(ProjectGenerationResult result, ProjectGenerationOptions options)
    {
        string destination = result.Destination;
        bool compact = JdkMajor(options.JdkHome) >= ProjectGenerator.InstanceMainJdk;
        Assert.True(File.Exists(compact
            ? Path.Combine(destination, "src", "App.java")
            : Path.Combine(destination, "src", "com", "example", "wanderer", "App.java")));
        Assert.Equal("wanderer-starter.iml", Path.GetFileName(Directory.GetFiles(destination, "*.iml").SingleOrDefault()));
        Assert.Contains("JAVA_MODULE", File.ReadAllText(Path.Combine(destination, "wanderer-starter.iml")));
        Assert.Contains($"JDK_{JdkMajor(options.JdkHome)}", File.ReadAllText(Path.Combine(destination, ".idea", "misc.xml")));
        Assert.Contains("$PROJECT_DIR$/wanderer-starter.iml", File.ReadAllText(Path.Combine(destination, ".idea", "modules.xml")));
        foreach (string absent in (string[])["pom.xml", "build.gradle.kts", "mvnw", "mvnw.cmd", "gradlew", "gradlew.bat"])
        {
            Assert.False(File.Exists(Path.Combine(destination, absent)), absent);
        }
        string[] ignored = File.ReadAllLines(Path.Combine(destination, ".gitignore"));
        Assert.Contains(".wayfarer/*", ignored);
        Assert.Contains("!.wayfarer/project.json", ignored);
        Assert.DoesNotContain(".idea/", ignored);
        Assert.DoesNotContain("*.iml", ignored);
        string readme = File.ReadAllText(Path.Combine(destination, "README.md"));
        Assert.Contains("IntelliJ", readme);
        Assert.DoesNotContain("mvnw", readme);
        Assert.True(File.Exists(Path.Combine(destination, "THIRD_PARTY_NOTICES.md")));
        Assert.Equal(JdkEnvironment.Current.Registry.Add(options.JdkHome).Home, ProjectJdk.Recorded(destination, JdkEnvironment.Current.Registry));
        AssertAsksForTheChosenJdk(destination, options);
        Jdk chosen = JdkEnvironment.Current.Registry.Add(options.JdkHome);
        Assert.Contains($"project-jdk-name=\"{chosen.Name}\"", File.ReadAllText(Path.Combine(destination, ".idea", "misc.xml")));

        using JsonDocument launch = JsonDocument.Parse(File.ReadAllText(result.LaunchConfigurationPath));
        Assert.Equal("wanderer-starter", launch.RootElement.GetProperty("module").GetString());
        Assert.Equal(compact ? "App" : "com.example.wanderer.App", launch.RootElement.GetProperty("mainClass").GetString());
        LaunchConfigurationStore store = new(Path.Combine(destination, ".wayfarer", "launches"));
        Assert.Single(await store.ListAsync(TestContext.Current.CancellationToken));
        using JsonDocument provenance = JsonDocument.Parse(File.ReadAllText(Path.Combine(destination, ".wayfarer", "template.json")));
        Assert.Empty(provenance.RootElement.GetProperty("wrappers").EnumerateObject());
    }

    /// <summary>The project file asks for the chosen JDK by requirement (schema 2), under its name in the JDK table.</summary>
    private static void AssertAsksForTheChosenJdk(string destination, ProjectGenerationOptions options)
    {
        Jdk chosen = JdkEnvironment.Current.Registry.Add(options.JdkHome);
        using JsonDocument project = JsonDocument.Parse(File.ReadAllText(ProjectJdk.FileOf(destination)));
        Assert.Equal(2, project.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal(new JdkRequirement(chosen.Name, chosen.Feature, JdkRegistry.Distribution(chosen.Vendor), JdkRequirement.Project), ProjectJdk.Requirement(destination, JdkEnvironment.Current.Registry));
        Assert.Equal(JsonValueKind.Object, project.RootElement.GetProperty("jdk").ValueKind);
    }

    /// <summary>On JDK 25 or newer an IntelliJ module's App is a JEP 512 compact source file, src/App.java with only an
    /// instance main printing with IO and launched as App; on an older JDK it is the classic static main in the chosen
    /// package. Either form builds, is found as the module's main and runs.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IntelliJModuleAppTakesTheChosenJdksMainForm(bool modern)
    {
        bool Wanted(string home) => JdkMajor(home) is int major && major >= ProjectGenerator.MinimumJdk &&
                                    (major >= ProjectGenerator.InstanceMainJdk) == modern;
        string? jdk = PreferredJdks().Concat(InstalledJdks()).FirstOrDefault(Wanted);
        if (jdk is null)
        {
            Assert.Skip(modern
                ? $"Needs a local JDK {ProjectGenerator.InstanceMainJdk} or newer."
                : $"Needs a local JDK {ProjectGenerator.MinimumJdk} to {ProjectGenerator.InstanceMainJdk - 1}.");
        }
        using TestFolder folder = new();
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(
            Options(folder.Path, NewProjectKind.Application, NewProjectLanguage.Java, NewProjectBuild.IntelliJ, jdk),
            TestContext.Current.CancellationToken);
        string src = Path.Combine(generated.Destination, "src");
        string[] sources = Directory.GetFiles(src, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(src, file).Replace(Path.DirectorySeparatorChar, '/')).ToArray();
        string expectedMain = modern ? "App" : "com.example.wanderer.App";
        if (modern)
        {
            Assert.Equal(["App.java"], sources);
            string app = File.ReadAllText(Path.Combine(src, "App.java")).ReplaceLineEndings("\n");
            Assert.Equal("void main() {\n    IO.println(\"Hello from Wanderer Starter!\");\n}\n", app);
            Assert.Contains("compact source file", File.ReadAllText(Path.Combine(generated.Destination, "README.md")));
        }
        else
        {
            Assert.Equal(["com/example/wanderer/App.java"], sources);
            string app = File.ReadAllText(Path.Combine(src, "com", "example", "wanderer", "App.java"));
            Assert.StartsWith("package com.example.wanderer;", app);
            Assert.Contains("public static void main(String[] args)", app);
            Assert.Contains("System.out.println(\"Hello from Wanderer Starter!\");", app);
            Assert.Contains("com.example.wanderer.App", File.ReadAllText(Path.Combine(generated.Destination, "README.md")));
        }
        using (JsonDocument launch = JsonDocument.Parse(File.ReadAllText(generated.LaunchConfigurationPath)))
        {
            Assert.Equal(expectedMain, launch.RootElement.GetProperty("mainClass").GetString());
        }

        WorkspaceTrust.Trust(generated.Destination);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(
                generated.Destination, 1, TestContext.Current.CancellationToken);
            JvmModule module = Assert.Single(snapshot.Modules);
            ProcessResult built = await new JvmBuild().RunAsync(
                snapshot,
                new JvmBuildRequest(generated.Destination, module.Id, "classes", []),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(built.ExitCode == 0,
                "The generated module failed to build:\n" + string.Join(Environment.NewLine, built.Output.Select(line => line.Line)));
            Assert.Equal(expectedMain, module.MainClasses[0].ClassName);
            List<string> lines = [];
            ProcessResult ran = await new JvmLaunch().RunAsync(
                snapshot,
                new JvmLaunchConfiguration
                {
                    Name = "Acceptance",
                    Module = module.Id,
                    MainClass = module.MainClasses[0].ClassName,
                    WorkingDirectory = module.Root,
                    JavaHome = jdk
                },
                line =>
                {
                    lock (lines)
                    {
                        lines.Add(line.Line);
                    }
                },
                TestContext.Current.CancellationToken);
            Assert.True(ran.ExitCode == 0,
                "The generated launch failed:\n" + string.Join(Environment.NewLine, ran.Output.Select(line => line.Line)));
            Assert.Contains(lines, line => line.Contains("Hello from Wanderer Starter!", StringComparison.Ordinal));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(generated.Destination);
            WorkspaceTrust.TakeBack(generated.Destination);
        }
    }

    [Theory]
    [InlineData(NewProjectKind.Application, NewProjectLanguage.Kotlin)]
    [InlineData(NewProjectKind.SpringBoot, NewProjectLanguage.Java)]
    [InlineData(NewProjectKind.SpringBoot, NewProjectLanguage.Kotlin)]
    public void IntelliJModuleIsPlainJavaApplicationOnly(NewProjectKind kind, NewProjectLanguage language)
    {
        using TestFolder folder = new();
        Assert.False(ProjectGenerator.Supports(kind, language, NewProjectBuild.IntelliJ));
        ProjectGenerationException refused = Assert.Throws<ProjectGenerationException>(() =>
            ProjectGenerator.Validate(Options(folder.Path, kind, language, NewProjectBuild.IntelliJ)));
        Assert.Contains("Maven or Gradle", refused.Message);
    }

    public static TheoryData<NewProjectBuild> JavaFxBuilds() => [NewProjectBuild.Maven, NewProjectBuild.Gradle];

    [Theory]
    [MemberData(nameof(JavaFxBuilds))]
    public async Task GeneratesJavaFxStarterWithItsViewControllerAndLauncher(NewProjectBuild build)
    {
        using TestFolder folder = new();
        ProjectGenerationOptions options = Options(folder.Path, NewProjectKind.JavaFx, NewProjectLanguage.Java, build);
        ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(options, TestContext.Current.CancellationToken);

        string destination = result.Destination;
        string sources = Path.Combine(destination, "src", "main", "java", "com", "example", "wanderer");
        string resources = Path.Combine(destination, "src", "main", "resources", "com", "example", "wanderer");
        foreach (string source in (string[])["App.java", "Launcher.java", "MainController.java"])
        {
            Assert.True(File.Exists(Path.Combine(sources, source)), source);
        }
        Assert.True(File.Exists(Path.Combine(destination, "src", "test", "java", "com", "example", "wanderer", "MainControllerTest.java")));
        Assert.True(File.Exists(Path.Combine(resources, "styles.css")));
        string view = File.ReadAllText(Path.Combine(resources, "main-view.fxml"));
        Assert.Contains("fx:controller=\"com.example.wanderer.MainController\"", view, StringComparison.Ordinal);
        Assert.Contains("onAction=\"#onGreet\"", view, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', view);

        // The Launcher is no Application, so it starts JavaFX from the classpath on any JDK.
        string launcher = File.ReadAllText(Path.Combine(sources, "Launcher.java"));
        Assert.Contains("Application.launch(App.class, args);", launcher, StringComparison.Ordinal);
        Assert.DoesNotContain("extends Application", launcher, StringComparison.Ordinal);
        Assert.Contains("extends Application", File.ReadAllText(Path.Combine(sources, "App.java")), StringComparison.Ordinal);
        Assert.Contains("stage.setTitle(\"Wanderer Starter\");", File.ReadAllText(Path.Combine(sources, "App.java")), StringComparison.Ordinal);

        string javaFx = ProjectGenerator.JavaFxVersionFor(JdkMajor(options.JdkHome)!.Value);
        string descriptor = File.ReadAllText(Path.Combine(destination, build == NewProjectBuild.Maven ? "pom.xml" : "build.gradle.kts"));
        Assert.DoesNotContain("{{", descriptor, StringComparison.Ordinal);
        Assert.Contains(javaFx, descriptor, StringComparison.Ordinal);
        Assert.Contains("com.example.wanderer.Launcher", descriptor, StringComparison.Ordinal);
        if (build == NewProjectBuild.Maven)
        {
            Assert.Contains("<artifactId>javafx-controls</artifactId>", descriptor, StringComparison.Ordinal);
            Assert.Contains("<artifactId>javafx-fxml</artifactId>", descriptor, StringComparison.Ordinal);
            Assert.Contains($"<artifactId>javafx-maven-plugin</artifactId><version>{ProjectGenerator.JavaFxMavenPluginVersion}</version>", descriptor, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(destination, ".mvn", "wrapper", "maven-wrapper.properties")));
        }
        else
        {
            Assert.Contains("org.openjfx:javafx-$module:$javafxVersion:$javafxPlatform", descriptor, StringComparison.Ordinal);
            Assert.Contains("\"fxml\"", descriptor, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(destination, "settings.gradle.kts")));
            Assert.True(File.Exists(Path.Combine(destination, "gradle", "wrapper", "gradle-wrapper.jar")));
        }

        using JsonDocument launch = JsonDocument.Parse(File.ReadAllText(result.LaunchConfigurationPath));
        Assert.Equal("com.example.wanderer.Launcher", launch.RootElement.GetProperty("mainClass").GetString());
        Assert.Equal(".", launch.RootElement.GetProperty("module").GetString());
        Assert.Equal(build == NewProjectBuild.Maven ? "javafx:run" : "run", launch.RootElement.GetProperty("buildTask").GetString());
        using JsonDocument provenance = JsonDocument.Parse(File.ReadAllText(Path.Combine(destination, ".wayfarer", "template.json")));
        Assert.Equal("JavaFx", provenance.RootElement.GetProperty("kind").GetString());
        Assert.Equal(javaFx, provenance.RootElement.GetProperty("javafx").GetString());
    }

    [Fact]
    public async Task JavaFxVersionFollowsTheJdk()
    {
        Assert.Equal(ProjectGenerator.JavaFxLegacyVersion, ProjectGenerator.JavaFxVersionFor(17));
        Assert.Equal(ProjectGenerator.JavaFxLegacyVersion, ProjectGenerator.JavaFxVersionFor(ProjectGenerator.JavaFxModernJdk - 1));
        Assert.Equal(ProjectGenerator.JavaFxVersion, ProjectGenerator.JavaFxVersionFor(ProjectGenerator.JavaFxModernJdk));
        Assert.Equal(ProjectGenerator.JavaFxVersion, ProjectGenerator.JavaFxVersionFor(26));

        using TestFolder folder = new();
        foreach ((string release, string expected) in (ValueTuple<string, string>[])[("17.0.12", ProjectGenerator.JavaFxLegacyVersion), ("25", ProjectGenerator.JavaFxVersion)])
        {
            string jdk = Path.Combine(folder.Path, "jdk-" + release);
            Directory.CreateDirectory(Path.Combine(jdk, "bin"));
            File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
            File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"), "");
            File.WriteAllText(Path.Combine(jdk, "release"), $"JAVA_VERSION=\"{release}\"");
            ProjectGenerationOptions options = Options(Path.Combine(folder.Path, "projects-" + release), NewProjectKind.JavaFx,
                NewProjectLanguage.Java, NewProjectBuild.Maven, jdk);
            ProjectGenerationResult result = await ProjectGenerator.GenerateAsync(options, TestContext.Current.CancellationToken);
            Assert.Contains($"<javafx.version>{expected}</javafx.version>", File.ReadAllText(Path.Combine(result.Destination, "pom.xml")), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(NewProjectLanguage.Java, NewProjectBuild.IntelliJ)]
    [InlineData(NewProjectLanguage.Kotlin, NewProjectBuild.Maven)]
    [InlineData(NewProjectLanguage.Kotlin, NewProjectBuild.Gradle)]
    public void JavaFxIsJavaWithMavenOrGradleOnly(NewProjectLanguage language, NewProjectBuild build)
    {
        Assert.True(ProjectGenerator.Supports(NewProjectKind.JavaFx, NewProjectLanguage.Java, NewProjectBuild.Maven));
        Assert.True(ProjectGenerator.Supports(NewProjectKind.JavaFx, NewProjectLanguage.Java, NewProjectBuild.Gradle));
        Assert.False(ProjectGenerator.Supports(NewProjectKind.JavaFx, language, build));
        using TestFolder folder = new();
        ProjectGenerationException refused = Assert.Throws<ProjectGenerationException>(() =>
            ProjectGenerator.Validate(Options(folder.Path, NewProjectKind.JavaFx, language, build)));
        Assert.Contains("JavaFX", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Maven or Gradle", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The bundled manifest names exactly the template folders there are, and the versions the generator writes.</summary>
    [Fact]
    public void ManifestNamesEveryTemplateAndTheVersionsTheGeneratorWrites()
    {
        string root = Repo.At("templates/jvm");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
        JsonElement document = manifest.RootElement;
        Assert.Equal(ProjectGenerator.TemplateVersion, document.GetProperty("templateVersion").GetString());

        string templates = Path.Combine(root, "templates");
        string[] folders = [.. Directory.EnumerateDirectories(templates)
            .SelectMany(Directory.EnumerateDirectories)
            .SelectMany(Directory.EnumerateDirectories)
            .Select(folder => Path.GetRelativePath(templates, folder).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
        string[] listed = [.. document.GetProperty("templates").EnumerateArray().Select(t => t.GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(folders, listed);
        foreach (NewProjectKind kind in Enum.GetValues<NewProjectKind>())
        {
            foreach (NewProjectLanguage language in Enum.GetValues<NewProjectLanguage>())
            {
                foreach (NewProjectBuild build in Enum.GetValues<NewProjectBuild>().Where(build => ProjectGenerator.Supports(kind, language, build)))
                {
                    string name = kind switch { NewProjectKind.Application => "application", NewProjectKind.JavaFx => "javafx", _ => "boot" };
                    Assert.Contains($"{name}/{language}/{build}".ToLowerInvariant(), listed);
                }
            }
        }

        JsonElement versions = document.GetProperty("versions");
        Assert.Equal(ProjectGenerator.MavenVersion, versions.GetProperty("maven").GetString());
        Assert.Equal(ProjectGenerator.GradleVersion, versions.GetProperty("gradle").GetString());
        Assert.Equal(ProjectGenerator.KotlinVersion, versions.GetProperty("kotlin").GetString());
        Assert.Equal(ProjectGenerator.SpringBootVersion, versions.GetProperty("springBoot").GetString());
        Assert.Equal(ProjectGenerator.JavaFxVersion, versions.GetProperty("javafx").GetString());
        Assert.Equal(ProjectGenerator.JavaFxLegacyVersion, versions.GetProperty("javafxLegacy").GetString());
        Assert.Equal(ProjectGenerator.JavaFxMavenPluginVersion, versions.GetProperty("javafxMavenPlugin").GetString());
    }

    /// <summary>A JavaFX starter imports, builds and runs its test without a build file edited; its Launcher and App are
    /// both main classes, JavaFX's controls and FXML are on the runtime classpath, and a direct launch of App (an
    /// Application) puts JavaFX on the module path.</summary>
    private static async Task VerifyJavaFxStarterAsync(NewProjectBuild build, string jdkHome, CancellationToken cancel)
    {
        using TestFolder folder = new();
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(
            Options(folder.Path, NewProjectKind.JavaFx, NewProjectLanguage.Java, build, jdkHome),
            cancel);
        WorkspaceTrust.Trust(generated.Destination);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(generated.Destination, 1, cancel);
            JvmModule module = Assert.Single(snapshot.Modules);
            ProcessResult built = await new JvmBuild().RunAsync(
                snapshot,
                new JvmBuildRequest(generated.Destination, module.Id, "test", []),
                cancellationToken: cancel);
            string output = string.Join(Environment.NewLine, built.Output.Select(line => line.Line));
            Assert.True(built.ExitCode == 0, $"The generated JavaFX build failed ({build}):\n" + output);
            Assert.Contains(built.Output, line => line.Line.Contains("BUILD SUCCESS", StringComparison.OrdinalIgnoreCase));

            // The build names Launcher, so it is the main class Run takes first; App is found in the sources after it.
            Assert.Equal("com.example.wanderer.Launcher", module.MainClasses[0].ClassName);
            Assert.True(module.MainClasses[0].Configured);
            Assert.Contains(module.MainClasses, main => main.ClassName == "com.example.wanderer.App");

            // The starter's own configuration names the module as the import does, as Run and Debug match it.
            JvmLaunchConfiguration starter = Assert.Single(await new LaunchConfigurationStore(
                Path.Combine(generated.Destination, ".wayfarer", "launches")).ListAsync(cancel));
            Assert.Equal(module.Id, starter.Module);
            Assert.Same(module, snapshot.Module(starter.Module));
            Assert.Equal(module.MainClasses[0].ClassName, starter.MainClass);
            Assert.Contains(module.Classpath.Runtime, entry => Path.GetFileName(entry).StartsWith("javafx-controls-", StringComparison.Ordinal));
            Assert.Contains(module.Classpath.Runtime, entry => Path.GetFileName(entry).StartsWith("javafx-fxml-", StringComparison.Ordinal));

            ProcessStartInfo start = new DirectJvmLaunchAdapter().Command(snapshot, new JvmLaunchConfiguration
            {
                Name = "App", Module = module.Id, MainClass = "com.example.wanderer.App", WorkingDirectory = module.Root,
            });
            List<string> arguments = [.. start.ArgumentList];
            int modules = arguments.IndexOf("--add-modules");
            Assert.True(modules >= 0, string.Join(' ', arguments));
            Assert.Contains("javafx.controls", arguments[modules + 1].Split(','));
            Assert.Contains("javafx.fxml", arguments[modules + 1].Split(','));
            string modulePath = arguments[arguments.IndexOf("--module-path") + 1];
            Assert.Contains(modulePath.Split(Path.PathSeparator), jar => Path.GetFileName(jar).StartsWith("javafx-graphics-", StringComparison.Ordinal));
            string classpath = arguments[arguments.IndexOf("-cp") + 1];
            Assert.DoesNotContain(classpath.Split(Path.PathSeparator), entry => Path.GetFileName(entry).StartsWith("javafx-", StringComparison.Ordinal));
            Assert.Contains(classpath.Split(Path.PathSeparator), entry =>
                File.Exists(Path.Combine(entry, "com", "example", "wanderer", "main-view.fxml")));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(generated.Destination);
            WorkspaceTrust.TakeBack(generated.Destination);
        }
    }

    private static ProjectGenerationOptions Options(
        string parent,
        NewProjectKind kind = NewProjectKind.Application,
        NewProjectLanguage language = NewProjectLanguage.Kotlin,
        NewProjectBuild build = NewProjectBuild.Gradle,
        string? jdk = null) => new()
    {
        ProjectName = "Wanderer Starter",
        Destination = Path.Combine(parent, $"{kind}-{language}-{build}".ToLowerInvariant()),
        GroupId = "com.example",
        ArtifactId = "wanderer-starter",
        PackageName = "com.example.wanderer",
        JdkHome = jdk ?? JdkHome(language),
        Kind = kind,
        Language = language,
        Build = build,
        LaunchName = "Run starter"
    };

    /// <summary>A local JDK a starter in <paramref name="language"/> accepts: JAVA_HOME's, then PATH's, then the newest
    /// in range among the usual install folders. Without one the test skips, saying which JDK it needs.</summary>
    internal static string JdkHome(NewProjectLanguage language = NewProjectLanguage.Java)
    {
        int? highest = ProjectGenerator.HighestJdk(language);
        bool Accepted(string home) => JdkMajor(home) is int major && major >= ProjectGenerator.MinimumJdk &&
                                      (highest is null || major <= highest);
        string? found = PreferredJdks().FirstOrDefault(Accepted) ??
                        InstalledJdks().Where(Accepted).OrderByDescending(home => JdkMajor(home)).FirstOrDefault();
        if (found is null)
        {
            string range = highest is int top ? $"{ProjectGenerator.MinimumJdk} to {top}" : $"{ProjectGenerator.MinimumJdk} or newer";
            Assert.Skip($"A {language} starter needs a local JDK {range}; none was found in JAVA_HOME, on PATH or in the usual JDK install folders.");
        }
        return found;
    }

    /// <summary>A local JDK on which a starter's App is a compact source file (JDK 25 or newer): JAVA_HOME's or PATH's
    /// if new enough, else the newest installed. Without one the test skips.</summary>
    internal static string CompactJdkHome()
    {
        bool Compact(string home) => JdkMajor(home) >= ProjectGenerator.InstanceMainJdk;
        string? found = PreferredJdks().FirstOrDefault(Compact) ??
                        InstalledJdks().Where(Compact).OrderByDescending(home => JdkMajor(home)).FirstOrDefault();
        if (found is null)
        {
            Assert.Skip($"Needs a local JDK {ProjectGenerator.InstanceMainJdk} or newer; none was found in JAVA_HOME, on PATH or in the usual JDK install folders.");
        }
        return found;
    }

    private static IEnumerable<string> PreferredJdks()
    {
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome)
        {
            yield return javaHome;
        }
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string javac = Path.Combine(folder, OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            if (File.Exists(javac))
            {
                // A distribution's /usr/bin/javac (Arch's archlinux-java, Debian's alternatives) links into the JDK's own bin.
                string real = File.ResolveLinkTarget(javac, returnFinalTarget: true)?.FullName ?? javac;
                yield return Path.GetDirectoryName(Path.GetDirectoryName(real)!)!;
            }
        }
    }

    private static IEnumerable<string> InstalledJdks()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string> roots = [Path.Combine(user, ".jdks")];
        if (OperatingSystem.IsWindows())
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            roots.AddRange(new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft" }
                .Select(vendor => Path.Combine(programs, vendor)));
        }
        else
        {
            roots.AddRange([
                "/usr/lib/jvm", "/usr/lib64/jvm", "/Library/Java/JavaVirtualMachines",
                Path.Combine(user, "Library", "Java", "JavaVirtualMachines"),
                Path.Combine(user, ".local", "share", "mise", "installs", "java"),
                Path.Combine(user, ".sdkman", "candidates", "java"),
                Path.Combine(user, ".asdf", "installs", "java")
            ]);
        }
        foreach (string root in roots.Where(Directory.Exists))
        {
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                yield return folder;
                yield return Path.Combine(folder, "Contents", "Home");
            }
        }
    }

    internal static int? JdkMajor(string home)
    {
        string release = Path.Combine(home, "release");
        if (!File.Exists(release) ||
            !File.Exists(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac")))
        {
            return null;
        }
        string? java = File.ReadLines(release).FirstOrDefault(line => line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal));
        return java is not null &&
               int.TryParse(java[13..].Trim().Trim('"').Split('.')[0].Split('-', 2)[0],
                   System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int major)
            ? major
            : null;
    }

    private sealed class TestFolder : IDisposable
    {
        public string Path { get; }

        public TestFolder() => Path = TestFolders.Create("wayfarer-new-project-");

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                TestFolders.Delete(Path);
            }
        }
    }
}
