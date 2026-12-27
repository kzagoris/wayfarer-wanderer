using System.Diagnostics;
using System.Runtime.InteropServices;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Its tests run one at a time, after every other: most start a JVM, a build tool or a language server. The trait is
/// every one's, so <c>--filter "Category!=JVM"</c> runs the suite without them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[Trait("Category", "JVM")]
public sealed class JvmTrustCollection
{
    public const string Name = "JVM trust";
}

[Collection(JvmTrustCollection.Name)]
public sealed class JvmRuntimeFoundationTests
{
    [Fact]
    public async Task UntrustedBuildStartsNoChildren()
    {
        string root = TestDirectory();
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        File.WriteAllText(Path.Combine(root, "pom.xml"), "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>app</artifactId><version>1</version></project>");
        int starts = 0;
        EventHandler<ChildStart> started = (_, _) => Interlocked.Increment(ref starts);
        ChildProcesses.Started += started;
        try
        {
            WorkspaceSnapshot snapshot = Snapshot(root);
            JvmBuild build = new();
            JvmBuildRequest request = new(root, "app", "test", []);
            await Assert.ThrowsAsync<UntrustedFolderException>(
                async () => await build.RunAsync(snapshot, request, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(0, starts);
        }
        finally
        {
            ChildProcesses.Started -= started;
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void BuildsExactGradleAndMavenSelectorsIncludingKotlinNames()
    {
        TestSelector method = new(JvmBuildSystem.Gradle, "library", "demo.SampleSpec", "works with spaces");
        Assert.Equal(TestSelectorScope.Method, method.Scope);
        Assert.Equal(["--tests", "demo.SampleSpec.works with spaces"], method.Arguments());
        TestSelector kotlin = new(JvmBuildSystem.Maven, "library", "demo.SampleSpec", "`a name`");
        Assert.Equal(["-Dtest=demo.SampleSpec#`a name`"], kotlin.Arguments());
        Assert.Empty(new TestSelector(JvmBuildSystem.Gradle, "library", string.Empty).Arguments());
    }

    [Fact]
    public void InvocationIsolatesNewReportsAndPreservesOldPasses()
    {
        string root = TestDirectory();
        TestSelector selector = new(JvmBuildSystem.Gradle, "app", "example.AppTest");
        TestInvocation first = new(root, root, selector);
        File.WriteAllText(
            Path.Combine(first.ReportDirectory, "TEST-app.xml"),
            "<testsuite><testcase classname=\"example.AppTest\" name=\"passes\"/></testsuite>");
        Assert.Single(first.Complete(0).Cases);
        TestInvocation next = new(root, root, selector);
        TestRunResult failed = next.Complete(1);
        Assert.Empty(failed.Cases);
        Assert.NotEqual(first.Id, failed.InvocationId);
        Assert.True(File.Exists(Path.Combine(first.ReportDirectory, "TEST-app.xml")));
        TestFolders.Delete(root);
    }

    [Fact]
    public void MavenInvocationCollectsOnlyItsNestedReportsWithoutDeletingSharedOutput()
    {
        string root = TestDirectory();
        TestSelector selector = new(JvmBuildSystem.Maven, string.Empty, string.Empty);
        TestInvocation invocation = new(root, root, selector);
        string shared = Path.Combine(root, "modules", "deep", "app", "target", "custom-reports");
        Directory.CreateDirectory(shared);
        string stale = Path.Combine(root, "target", "surefire-reports", "TEST-stale.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "<testsuite><testcase classname=\"old.Test\" name=\"stale\"/></testsuite>");

        invocation.Prepare();
        Assert.True(File.Exists(stale), "Prepare deleted shared Maven output");
        string suffix = invocation.BuildRequest().AdditionalArguments
            .Single(a => a.StartsWith("-Dsurefire.reportNameSuffix=", StringComparison.Ordinal))
            .Split('=', 2)[1];
        File.WriteAllText(Path.Combine(shared, $"TEST-nested-{suffix}.xml"),
            "<testsuite><testcase classname=\"new.Test\" name=\"nested\"/></testsuite>");

        TestRunResult completed = invocation.Complete(0);
        Assert.Single(completed.Cases);
        Assert.Contains("nested", completed.Cases[0].DisplayName, StringComparison.Ordinal);
        TestFolders.Delete(root);
    }

    [Fact]
    public async Task PersistsNamedLaunchConfigurationWithArgumentsAndEnvironment()
    {
        string root = TestDirectory();
        LaunchConfigurationStore store = new(root);
        JvmLaunchConfiguration expected = new()
        {
            Name = "Boot local",
            Module = "service",
            MainClass = "example.Service",
            WorkingDirectory = "service",
            JavaHome = "jdk",
            Profile = "local",
            Arguments = ["--server.port=0"],
            Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["MODE"] = "test" },
        };
        await store.SaveAsync(expected, TestContext.Current.CancellationToken);
        JvmLaunchConfiguration? actual = await store.LoadAsync(expected.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Module, actual.Module);
        Assert.Equal(expected.MainClass, actual.MainClass);
        Assert.Equal(expected.Arguments, actual.Arguments);
        Assert.Equal(expected.Environment, actual.Environment);
        Assert.Single(await store.ListAsync(TestContext.Current.CancellationToken));
        await store.DeleteAsync(expected.Id, TestContext.Current.CancellationToken);
        Assert.Empty(await store.ListAsync(TestContext.Current.CancellationToken));
        TestFolders.Delete(root);
    }

    [Fact]
    public void LaunchUsesResolvedModuleJdkClasspathProfileAndArguments()
    {
        string root = TestDirectory();
        string javaHome = Path.Combine(root, "jdk");
        JvmToolchain toolchain = new(javaHome, 21, null);
        JvmModule module = new(
            "service",
            "service",
            root,
            toolchain,
            toolchain,
            toolchain,
            ["run"],
            [new JvmMainClass("example.Service", string.Empty)])
        {
            Key = TestKeys.Module("service"),
            SourceSets = [HandModels.MainSet("service", compile: ["app.jar", "library.jar"], runtime: ["app.jar", "library.jar"])],
        };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [module]);
        JvmLaunchConfiguration configuration = new()
        {
            Name = "Service",
            Module = "service",
            MainClass = "example.Service",
            Profile = "local",
            Arguments = ["--port=0"],
            Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["MODE"] = "test" },
        };
        ProcessStartInfo start = new DirectJvmLaunchAdapter().Command(snapshot, configuration);
        Assert.Equal(Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), start.FileName);
        Assert.Equal(
            ["-Dspring.profiles.active=local", "-cp", "app.jar" + Path.PathSeparator + "library.jar", "example.Service", "--port=0"],
            start.ArgumentList);
        Assert.Equal("test", start.Environment["MODE"]);
        TestFolders.Delete(root);
    }

    [Fact]
    public async Task RunnerStreamsOutputThroughChildProcesses()
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        ProcessStartInfo start = ChildProcesses.Command(dotnet, ["--version"], Directory.GetCurrentDirectory());
        List<ProcessOutput> output = [];
        ChildProcessRunner runner = new();
        ProcessResult result = await runner.RunAsync(start, output.Add, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.NotEmpty(output);
        Assert.Contains(output, line => line.Stream == ProcessOutputStream.StandardOutput);
    }

    [Fact]
    public async Task BuildAndRunUseTheProjectJdkOverTheEnvironments()
    {
        string root = TestDirectory();
        string jdk = Directory.CreateDirectory(Path.Combine(root, "chosen-jdk")).FullName;
        File.WriteAllText(Path.Combine(root, "pom.xml"), "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>app</artifactId><version>1</version></project>");
        Directory.CreateDirectory(Path.Combine(root, ".wayfarer"));
        File.WriteAllText(ProjectJdk.FileOf(root), ProjectJdk.Serialize(new JdkRequirement("chosen", 21, null)));
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(root, "mvnw.cmd"), "@echo off\r\necho JAVA_HOME=%JAVA_HOME%\r\n");
        }
        else
        {
            string wrapper = Path.Combine(root, "mvnw");
            File.WriteAllText(wrapper, "#!/bin/sh\necho \"JAVA_HOME=$JAVA_HOME\"\n");
            File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        WorkspaceTrust.Trust(root);
        try
        {
            // The host records the JDK the import ran Maven on; the wrapper and the run take it from the snapshot.
            JvmToolchain chosen = new(jdk, 21, null);
            WorkspaceSnapshot snapshot = Snapshot(root) with
            {
                Modules = [new JvmModule(".", "app", root, chosen, chosen, chosen, ["compile"], [new JvmMainClass("example.Main", string.Empty)]) { Key = TestKeys.Module(".") }],
            };
            Assert.All(snapshot.Modules, module => Assert.Equal(jdk, module.RuntimeToolchain.Home));

            ProcessResult built = await new JvmBuild().RunAsync(
                snapshot,
                new JvmBuildRequest(root, ".", "compile", []),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, built.ExitCode);
            Assert.Contains(built.Output, line => line.Line == "JAVA_HOME=" + jdk);
            ProcessStartInfo run = new WrapperJvmLaunchAdapter().Command(
                snapshot,
                new JvmLaunchConfiguration { Name = "Run", Module = ".", MainClass = "example.Main", BuildTask = "exec:java" });
            Assert.Equal(jdk, run.Environment["JAVA_HOME"]);
            // A module whose program runs on an older toolchain is run by the same build, on the JDK that build needs.
            WorkspaceSnapshot older = snapshot with
            {
                Modules = [.. snapshot.Modules.Select(module => module with { RuntimeToolchain = new JvmToolchain(Path.Combine(root, "older"), 17, null) })],
            };
            Assert.Equal(jdk, new WrapperJvmLaunchAdapter().Command(older,
                new JvmLaunchConfiguration { Name = "Run", Module = ".", MainClass = "example.Main", BuildTask = "exec:java" }).Environment["JAVA_HOME"]);
            int compileIndex = run.ArgumentList.IndexOf("process-classes");
            int execIndex = run.ArgumentList.IndexOf("exec:java");
            Assert.True(compileIndex >= 0 && execIndex > compileIndex, string.Join(" ", run.ArgumentList));

        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        }
    }

    [Fact]
    public async Task CancellationKillsRunnerProcessTree()
    {
        ProcessStartInfo start = OperatingSystem.IsWindows()
            ? ChildProcesses.Command(
                Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                ["/d", "/s", "/c", "ping 127.0.0.1 -n 30 >nul"],
                Directory.GetCurrentDirectory())
            : ChildProcesses.Command("/bin/sh", ["-c", "sleep 30"], Directory.GetCurrentDirectory());
        int startedId = 0;
        EventHandler<ChildStart> started = (_, child) => startedId = child.ProcessId;
        ChildProcesses.Started += started;
        try
        {
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(200));
            ChildProcessRunner runner = new();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await runner.RunAsync(start, cancellationToken: cancellation.Token));
            Assert.True(startedId > 0);
            if (OperatingSystem.IsWindows())
            {
                Assert.False(ChildProcesses.Leaves(startedId));
            }
            else
            {
                // Leaves stays true off Windows until Passenger's 10 s prune finds the group empty, so ask the system.
                Assert.True(
                    await GroupEndsAsync(startedId, TimeSpan.FromSeconds(5)),
                    $"Process group {startedId} still had a process 5 s after cancellation: the runner left part of its tree running.");
            }
        }
        finally
        {
            ChildProcesses.Started -= started;
        }
    }

    [Fact]
    public async Task ImportsAnIdeaCourseModuleAndCompilesItWithJavac()
    {
        (string root, WorkspaceSnapshot snapshot) = await ImportFixture("jvm", "idea", "course");
        try
        {
            JvmModule module = Assert.Single(snapshot.Modules);
            string sources = Path.Combine(root, "src");
            string output = Path.Combine(root, "out", "production", "Course");
            Assert.Equal(JvmBuildSystem.Idea, snapshot.BuildSystem);
            Assert.Equal(4, snapshot.Generation);
            Assert.EndsWith("Course.iml", snapshot.BuildFile, StringComparison.Ordinal);
            Assert.Equal(25, module.CompileToolchain.LanguageVersion);
            Assert.Equal("openjdk-25", module.CompileToolchain.Vendor);
            // The JDK IntelliJ names (openjdk-25), else one of its language level, from the table; with neither on this
            // machine the module asks for it and has none, which the window shows as a missing JDK. Never the tooling JVM.
            Assert.Equal(new JdkRequirement("openjdk-25", 25, null, JdkRequirement.Idea), module.CompileToolchain.Requirement);
            Assert.True(module.CompileToolchain.Home is null ? module.CompileToolchain.Missing : Directory.Exists(module.CompileToolchain.Home));
            Assert.Equal(sources, Assert.Single(module.SourceRoots).Path);
            Assert.Equal(JvmSourceKind.MainJava, module.SourceRoots[0].Kind);
            Assert.Equal("Main", Assert.Single(module.MainClasses).ClassName);
            Assert.Equal(["classes"], module.Tasks);
            Assert.Equal(output, module.Classpath.Runtime[0]);
            Assert.Empty(module.Classpath.Compile);
            Assert.Equal(Path.Combine(root, "out"), snapshot.OutputRoot);
            Assert.Null(new JvmLanguageConfiguration(snapshot, "java", Path.Combine(root, "formatter")).Section("java.other"));

            WorkspaceSnapshot ready = WithJdk(snapshot);
            ProcessStartInfo compile = new IdeaJvmBuildAdapter().Command(ready, new JvmBuildRequest(root, "Course", "classes", []));
            string javac = OperatingSystem.IsWindows() ? "javac.exe" : "javac";
            Assert.Equal(Path.Combine(ready.Modules[0].CompileToolchain.Home!, "bin", javac), compile.FileName);
            Assert.Equal(
                ["--release", "25", "-encoding", "UTF-8", "-g", "-d", output, Path.Combine(sources, "Helper.java"), Path.Combine(sources, "Main.java")],
                compile.ArgumentList);
            JdtProject java = Assert.Single(JdtWorkspaceModels.Projects(ready));
            Assert.Equal([sources], java.Roots.Select(source => source.Path));
            Assert.Empty(java.Entries);
            Assert.Equal((25, ready.Modules[0].CompileToolchain.Home), (java.Level, java.Jdk));

            InvalidDataException tests = await Assert.ThrowsAsync<InvalidDataException>(() =>
                new JvmBuild(new RecordingRunner()).RunAsync(ready, new JvmBuildRequest(root, "Course", "test", []), cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("no JUnit", tests.Message, StringComparison.Ordinal);

            // Asking for the command makes no folder: the compile that runs it does.
            Assert.False(Directory.Exists(output));
            Directory.CreateDirectory(output);
            ExplorerTree tree = new();
            tree.Load(root, snapshot);
            ExplorerNode source = tree.Rows.Single(row => row.Name == "src");
            Assert.Equal(JvmFolder.SourceRoot, source.JvmFolder);
            Assert.Equal("sources", source.Detail);
            Assert.True(tree.Rows.Single(row => row.Name == "out").IsDimmed);
            Assert.Equal("Java", FileIconSet.ForFile("Course.iml").Shape);
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task ImportsIdeaLibrariesAndKeepsAMissingJar()
    {
        (string root, WorkspaceSnapshot snapshot) = await ImportFixture("jvm", "idea", "library");
        try
        {
            JvmModule module = Assert.Single(snapshot.Modules);
            string jar = Path.Combine(root, "lib", "demo.jar");
            string missing = Path.Combine(root, "lib", "missing.jar");
            Assert.Equal([jar], module.Classpath.Compile);
            Assert.Equal([Path.Combine(root, "out", "production", "Library"), jar], module.Classpath.Runtime);
            Assert.Equal([missing], module.AbsentLibraries);
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task IdeaLaunchCompilesThenStartsJavaWithoutAWrapper()
    {
        (string root, WorkspaceSnapshot snapshot) = await ImportFixture("jvm", "idea", "course");
        try
        {
            snapshot = WithJdk(snapshot);
            RecordingRunner runner = new();
            JvmLaunchConfiguration configuration = new()
            {
                Module = "Course",
                MainClass = "Main",
                JavaHome = snapshot.Modules[0].CompileToolchain.Home ?? string.Empty,
            };
            ProcessResult ran = await new JvmLaunch(runner).RunAsync(snapshot, configuration, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, ran.ExitCode);
            Assert.Equal(2, runner.Starts.Count);
            Assert.EndsWith(OperatingSystem.IsWindows() ? "javac.exe" : "javac", runner.Starts[0].FileName, StringComparison.Ordinal);
            Assert.Contains("--release", runner.Starts[0].ArgumentList);
            Assert.EndsWith(OperatingSystem.IsWindows() ? "java.exe" : "java", runner.Starts[1].FileName, StringComparison.Ordinal);
            string output = Path.Combine(root, "out", "production", "Course");
            Assert.Contains(runner.Starts[1].ArgumentList, argument => argument.StartsWith(output, StringComparison.Ordinal));

            RecordingRunner debug = new();
            ProcessStartInfo direct = await DirectJvmLaunchAdapter.ResolvedCommandAsync(
                JvmTarget.Resolve(snapshot, configuration), configuration, TestContext.Current.CancellationToken, new JvmBuild(debug));
            string classpath = direct.ArgumentList[direct.ArgumentList.IndexOf("-cp") + 1];
            Assert.StartsWith(output, classpath, StringComparison.Ordinal);
            ProcessStartInfo debugCompile = Assert.Single(debug.Starts);
            Assert.EndsWith(OperatingSystem.IsWindows() ? "javac.exe" : "javac", debugCompile.FileName, StringComparison.Ordinal);
            Assert.DoesNotContain("gradle", debugCompile.FileName, StringComparison.Ordinal);
            Assert.DoesNotContain("mvn", debugCompile.FileName, StringComparison.Ordinal);
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task MavenPomWinsOverAnIdeaModuleFile()
    {
        string root = TestDirectory();
        CopyTree(Fixture("jvm", "idea", "course"), root);
        File.WriteAllText(Path.Combine(root, "pom.xml"), "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>app</artifactId><version>1</version></project>");
        WorkspaceTrust.Trust(root);
        try
        {
            // This pom has no wrapper: the host takes it for Maven, and says so, rather than reading the .iml.
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() =>
                new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken));
            Assert.Contains("Maven", failed.Reason, StringComparison.Ordinal);
            await ProjectHosts.ReleaseAsync(root);
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task UntrustedIdeaImportAndBuildStartNoChildren()
    {
        string root = TestDirectory();
        CopyTree(Fixture("jvm", "idea", "course"), root);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        int starts = 0;
        EventHandler<ChildStart> started = (_, _) => Interlocked.Increment(ref starts);
        ChildProcesses.Started += started;
        try
        {
            await Assert.ThrowsAsync<UntrustedFolderException>(() =>
                new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken));
            WorkspaceSnapshot snapshot = Snapshot(root) with { BuildSystem = JvmBuildSystem.Idea };
            await Assert.ThrowsAsync<UntrustedFolderException>(() =>
                new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "Course", "classes", []), cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(0, starts);
        }
        finally
        {
            ChildProcesses.Started -= started;
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AFolderOfIdeaProjectsNamesTheModuleFolder()
    {
        string root = TestDirectory();
        Directory.CreateDirectory(Path.Combine(root, "Course"));
        File.WriteAllText(Path.Combine(root, "Course", "Course.iml"), "<module type=\"JAVA_MODULE\" version=\"4\"></module>");
        WorkspaceTrust.Trust(root);
        try
        {
            ProjectHostFailed error = await Assert.ThrowsAsync<ProjectHostFailed>(() =>
                new ProjectHostImporter().ImportAsync(root, 1, TestContext.Current.CancellationToken));
            Assert.Contains(".iml", error.Reason, StringComparison.Ordinal);
            Assert.Contains("Course", error.Reason, StringComparison.Ordinal);
            await ProjectHosts.ReleaseAsync(root);
        }
        finally
        {
            Close(root);
        }
    }

    private static async Task<(string Root, WorkspaceSnapshot Snapshot)> ImportFixture(params string[] path)
    {
        string root = TestDirectory();
        CopyTree(Fixture(path), root);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 4, TestContext.Current.CancellationToken);
            await ProjectHosts.ReleaseAsync(root);
            return (root, snapshot);
        }
        catch
        {
            Close(root);
            throw;
        }
    }

    private static WorkspaceSnapshot WithJdk(WorkspaceSnapshot snapshot)
    {
        JvmToolchain compile = snapshot.Modules[0].CompileToolchain;
        if (compile.Home is { } home && Directory.Exists(home))
        {
            return snapshot;
        }
        string jdk = Directory.CreateDirectory(Path.Combine(snapshot.Root, "jdk")).FullName;
        JvmToolchain toolchain = compile with { Home = jdk };
        JvmModule module = snapshot.Modules[0] with
        {
            ImportToolchain = toolchain,
            CompileToolchain = toolchain,
            RuntimeToolchain = toolchain,
        };
        return snapshot with { Modules = [module] };
    }

    private static void Close(string root)
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        if (Directory.Exists(root))
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task DirectLaunchPrepareReturnsFailedBuildWithoutLaunching()
    {
        string root = TestDirectory();
        string moduleRoot = Path.Combine(root, "app");
        Directory.CreateDirectory(moduleRoot);
        string wrapper = Path.Combine(root, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw");
        File.WriteAllText(wrapper, string.Empty);
        WorkspaceTrust.Trust(root);
        try
        {
            JvmToolchain toolchain = new(null, 21, null);
            JvmModule module = new("app", "app", moduleRoot, toolchain, toolchain, toolchain, ["compile"], [new JvmMainClass("example.Main", string.Empty)])
            {
                Key = TestKeys.Module("app"),
                SourceSets = [HandModels.MainSet("app", runtime: [Path.Combine(moduleRoot, "target", "classes")], output: Path.Combine(moduleRoot, "target", "classes"))],
            };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), toolchain, [module]);
            RecordingRunner runner = new(exitCode: 1, stderr: "App.java:6: error: incompatible types");
            JvmLaunchConfiguration configuration = new() { Name = "Run", Module = "app", MainClass = "example.Main" };

            JvmPreparedLaunch prepared = await new JvmLaunch(runner).PrepareAsync(snapshot, configuration, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Null(prepared.Start);
            Assert.NotNull(prepared.Failed);
            Assert.Equal(1, prepared.Failed.ExitCode);
            Assert.Single(runner.Starts);
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        }
    }

    /// <summary>The Kotlin compile that runs unasked for the Java server, and the build a person asks for, are runs of two
    /// <see cref="JvmBuild"/>s writing the same target folders: one waits for the other, saying so, whatever way the folder is
    /// written. Another project's run does not wait, and one cancelled, or whose folder is no longer trusted, as it waits starts
    /// nothing and holds up nobody.</summary>
    [Fact]
    public async Task MavenRunsOfOneProjectTakeTurnsAndAnotherProjectsDoNot()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = MavenProject();
        string other = MavenProject();
        try
        {
            HeldRunner held = new();
            Task<ProcessResult> first = new JvmBuild(held).RunAsync(Snapshot(root), new JvmBuildRequest(root, ".", "compile", []), cancellationToken: cancel);
            await Wait.UntilAsync(() => held.Started == 1);

            RecordingRunner second = new();
            RecordingRunner cancelled = new();
            List<string> said = [];
            string samePlace = Path.Combine(root, "src", "..");
            Task<ProcessResult> waiting = new JvmBuild(second).RunAsync(Snapshot(samePlace), new JvmBuildRequest(samePlace, ".", "compile", []), line => said.Add(line.Line), cancel);
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            Task<ProcessResult> stopped = new JvmBuild(cancelled).RunAsync(Snapshot(root), new JvmBuildRequest(root, ".", "compile", []), cancellationToken: stop.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
            Assert.Equal(0, (await new JvmBuild(new RecordingRunner()).RunAsync(Snapshot(other), new JvmBuildRequest(other, ".", "compile", []), cancellationToken: cancel)).ExitCode);
            Assert.False(waiting.IsCompleted);
            Assert.Empty(second.Starts);
            Assert.Contains("other Maven run", Assert.Single(said), StringComparison.Ordinal);

            held.Release();
            await first;
            Assert.Equal(0, (await waiting).ExitCode);
            Assert.Single(second.Starts);
            Assert.Empty(cancelled.Starts);

            // Trust taken back while a run waits: its wrapper never starts.
            HeldRunner again = new();
            RecordingRunner untrusted = new();
            Task<ProcessResult> running = new JvmBuild(again).RunAsync(Snapshot(root), new JvmBuildRequest(root, ".", "compile", []), cancellationToken: cancel);
            await Wait.UntilAsync(() => again.Started == 1);
            Task<ProcessResult> late = new JvmBuild(untrusted).RunAsync(Snapshot(root), new JvmBuildRequest(root, ".", "compile", []), cancellationToken: cancel);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            again.Release();
            await running;
            await Assert.ThrowsAsync<UntrustedFolderException>(() => late);
            Assert.Empty(untrusted.Starts);
        }
        finally
        {
            foreach (string folder in (string[])[root, other])
            {
                WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder) ?? folder);
            }
        }

        static string MavenProject()
        {
            string folder = TestFolders.Create("wayfarer-maven-turns-");
            File.WriteAllText(Path.Combine(folder, "mvnw"), string.Empty);
            File.WriteAllText(Path.Combine(folder, "mvnw.cmd"), string.Empty);
            Directory.CreateDirectory(Path.Combine(folder, "src"));
            WorkspaceTrust.Trust(folder);
            return folder;
        }
    }

    /// <summary>A build that goes on until it is let go.</summary>
    private sealed class HeldRunner : IChildProcessRunner
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int started;

        public int Started => Volatile.Read(ref started);

        public void Release() => released.SetResult();

        public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref started);
            await released.Task.WaitAsync(cancellationToken);
            return new ProcessResult(0, [], TimeSpan.Zero);
        }
    }

    private sealed class RecordingRunner(int exitCode = 0, string? stderr = null) : IChildProcessRunner
    {
        public List<ProcessStartInfo> Starts { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Starts.Add(start);
            List<ProcessOutput> lines = [];
            if (stderr is not null)
            {
                ProcessOutput line = new(ProcessOutputStream.StandardError, stderr);
                lines.Add(line);
                output?.Invoke(line);
            }
            return Task.FromResult(new ProcessResult(exitCode, lines, TimeSpan.Zero));
        }
    }

    private static async Task<bool> GroupEndsAsync(int group, TimeSpan limit)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (waited.Elapsed < limit)
        {
            if (kill(-group, 0) != 0 && Marshal.GetLastPInvokeError() == NoSuchProcess)
            {
                return true;
            }
            await Wait.ForAsync(TimeSpan.FromMilliseconds(20), "between looks at the process group");
        }
        return false;
    }

    private const int NoSuchProcess = 3;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    private static WorkspaceSnapshot Snapshot(string root)
    {
        JvmToolchain toolchain = new(null, null, null);
        JvmModule module = new("app", "app", root, toolchain, toolchain, toolchain, ["test"], []) { Key = TestKeys.Module("app") };
        return new WorkspaceSnapshot(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), toolchain, [module]);
    }

    private static string Fixture(params string[] path)
    {
        string[] roots = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];
        foreach (string start in roots)
        {
            DirectoryInfo? at = new(start);
            while (at is not null)
            {
                string candidate = Path.Combine([at.FullName, "tests", "fixtures", .. path]);
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
                at = at.Parent;
            }
        }
        throw new DirectoryNotFoundException($"JVM fixture '{string.Join('/', path)}' was not found.");
    }

    private static string TestDirectory()
    {
        return TestFolders.Create("wayfarer-jvm-runtime-");
    }

    private static void CopyTree(string source, string destination)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
