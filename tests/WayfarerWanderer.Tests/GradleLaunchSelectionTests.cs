using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How Run starts a main class, editor main-class selection, and toolbar disambiguation: a Gradle module runs
/// the chosen class as Wayfarer's own <c>wayfarerRun</c> (never <c>run</c>, <c>bootRun</c> or a task Gradle's
/// abbreviation matches, such as Compose's <c>runHot</c>); a Maven module compiles and launches directly; a Gradle root
/// project's own tasks are qualified; and a main of another source set launches on that set's classpath.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class GradleLaunchSelectionTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-gradle-launch-");

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        if (Directory.Exists(root))
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void GradleModuleWithRunHotRunsWayfarerRunAndNeverAnAbbreviatedTask()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "temurin-26"), 26, "temurin");
        JvmModule gui = new("gui", "gui", Path.Combine(root, "gui"),
            toolchain, toolchain, toolchain, ["classes", "hotRun", "runHot"],
            [new JvmMainClass("io.github.kzagoris.proxenos.gui.MainKt", Path.Combine(root, "gui", "Main.kt"))]) { Key = TestKeys.Module("gui") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), toolchain, [gui]);
        JvmLaunchConfiguration config = new() { Name = "Current", Module = "gui", MainClass = "io.github.kzagoris.proxenos.gui.MainKt" };

        Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, config));
        Assert.False(JvmLaunch.BuildsBeforeLaunch(snapshot, config));
        ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot, config);

        Assert.Contains(":gui:wayfarerRun", start.ArgumentList);
        Assert.DoesNotContain(start.ArgumentList, argument => argument is ":gui:run" or ":gui:runHot" or "run" or "runHot");
        Assert.Contains("--no-configuration-cache", start.ArgumentList);
        int script = start.ArgumentList.IndexOf("-I");
        Assert.True(script >= 0);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Gradle", "run.gradle"), start.ArgumentList[script + 1]);
        Assert.True(File.Exists(start.ArgumentList[script + 1]));
        JsonElement run = RunRequest(start);
        Assert.Equal(":gui", run.GetProperty("project").GetString());
        Assert.Equal("io.github.kzagoris.proxenos.gui.MainKt", run.GetProperty("main").GetString());
        Assert.Equal("main", run.GetProperty("sourceSet").GetString());
        Assert.Equal(Path.Combine(root, "gui"), run.GetProperty("workingDir").GetString());
    }

    /// <summary>A copy waits for the file the build makes as the program starts, so the build is told which; a program nothing waits for names none.</summary>
    [Fact]
    public void TheFileThatSaysAProgramStartedIsHandedToTheBuildOnlyWhenThereIsOne()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        JvmModule app = new("app", "app", Path.Combine(root, "app"), toolchain, toolchain, toolchain, ["classes"],
            [new JvmMainClass("example.Main", Path.Combine(root, "app", "Main.java"))]) { Key = TestKeys.Module("app") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [app]);
        JvmLaunchConfiguration config = new() { Name = "Main", Module = "app", MainClass = "example.Main" };
        string started = Path.Combine(root, "started");

        Assert.False(RunRequest(new WrapperJvmLaunchAdapter().Command(snapshot, config)).TryGetProperty("started", out _));
        Assert.Equal(started, RunRequest(new WrapperJvmLaunchAdapter().Command(snapshot, config with { StartedFile = started })).GetProperty("started").GetString());
        Assert.Contains("run.started", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Gradle", "run.gradle")), StringComparison.Ordinal);
    }

    [Fact]
    public void GradleConfiguredRunTaskNeverStartsAnotherMainClass()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        JvmModule runtime = new("runtime", "runtime", Path.Combine(root, "runtime"),
            toolchain, toolchain, toolchain, ["classes", "run"],
            [
                new JvmMainClass("example.runtime.MainKt", Path.Combine(root, "runtime", "Main.kt")) { Configured = true },
                new JvmMainClass("example.runtime.HelperKt", Path.Combine(root, "runtime", "Helper.kt")) { Configured = false },
            ]) { Key = TestKeys.Module("runtime") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [runtime]);

        foreach (string main in new[] { "example.runtime.MainKt", "example.runtime.HelperKt" })
        {
            JvmLaunchConfiguration config = new() { Name = main, Module = "runtime", MainClass = main };
            Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, config));
            ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot, config);
            Assert.Contains(":runtime:wayfarerRun", start.ArgumentList);
            Assert.DoesNotContain(":runtime:run", start.ArgumentList);
            Assert.Equal(main, RunRequest(start).GetProperty("main").GetString());
        }
    }

    [Fact]
    public void GradleSpringBootRootModuleRunsTheChosenMainWithItsSettingsNotBootRun()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule app = new(".", "app", root, toolchain, toolchain, toolchain,
            ["classes", "bootRun"],
            [
                new JvmMainClass("example.Application", Path.Combine(root, "Application.java")),
                new JvmMainClass("example.Tool", Path.Combine(root, "Tool.java")),
            ]) { Key = TestKeys.Module(".") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "build.gradle.kts", toolchain, [app]);
        JvmLaunchConfiguration tool = new()
        {
            Name = "Tool", Module = ".", MainClass = "example.Tool", Arguments = ["one", "two words"],
            VmOptions = ["-Xmx256m", "-Dkey=a \"quoted\" value"], Profile = "dev",
            Environment = new Dictionary<string, string> { ["GREETING"] = "hello" },
            WorkingDirectory = Path.Combine(root, "work"),
        };

        Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, tool));
        ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot, tool);

        // The root project's task is qualified, so a multi-project build never runs its subprojects' tasks too.
        Assert.Contains(":wayfarerRun", start.ArgumentList);
        Assert.DoesNotContain(start.ArgumentList, argument => argument.EndsWith("bootRun", StringComparison.Ordinal));
        Assert.Equal("hello", start.Environment["GREETING"]);
        JsonElement run = RunRequest(start);
        Assert.Equal(":", run.GetProperty("project").GetString());
        Assert.Equal("example.Tool", run.GetProperty("main").GetString());
        Assert.Equal(["one", "two words"], run.GetProperty("args").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["-Xmx256m", "-Dkey=a \"quoted\" value", "-Dspring.profiles.active=dev"],
            run.GetProperty("jvmArgs").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("hello", run.GetProperty("env").GetProperty("GREETING").GetString());
        Assert.Equal(Path.Combine(root, "work"), run.GetProperty("workingDir").GetString());
    }

    [Fact]
    public void GradleExplicitBuildTaskStillRunsAndIsQualifiedAtTheRoot()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule app = new(".", "app", root, toolchain, toolchain, toolchain,
            ["classes", "bootRun"], [new JvmMainClass("example.Application", string.Empty)]) { Key = TestKeys.Module(".") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "build.gradle.kts", toolchain, [app]);
        JvmLaunchConfiguration boot = new() { Name = "Boot", Module = ".", MainClass = "example.Application", BuildTask = "bootRun" };

        Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, boot));
        ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot, boot);
        Assert.Contains(":bootRun", start.ArgumentList);
        Assert.DoesNotContain(start.ArgumentList, argument => argument.Contains("wayfarer.run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GradleRootProjectAloneIsQualifiedWhileTheWholeBuildIsNot()
    {
        CreateGradleWrapper();
        WorkspaceTrust.Trust(root);
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule rootModule = new(".", "app", root, toolchain, toolchain, toolchain, ["classes", "test"], []) { Key = TestKeys.Module(".") };
        JvmModule core = new("core", "core", Path.Combine(root, "core"), toolchain, toolchain, toolchain, ["classes"], []) { Key = TestKeys.Module("core") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [rootModule, core]);

        Assert.Equal(":", JvmTarget.To(snapshot, ".").Selector);
        Assert.Equal("core", JvmTarget.To(snapshot, "core").Selector);
        Assert.Same(rootModule, snapshot.Module(":"));

        RecordingRunner runner = new();
        JvmBuild build = new(runner);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await build.RunAsync(snapshot, new JvmBuildRequest(root, ":", "test", ["--tests", "example.AppTest"]), cancellationToken: cancel);
        await build.RunAsync(snapshot, new JvmBuildRequest(root, ".", "test", []), cancellationToken: cancel);
        await build.RunAsync(snapshot, new JvmBuildRequest(root, "core", "classes", []), cancellationToken: cancel);

        Assert.Contains(":test", runner.Starts[0].ArgumentList);
        Assert.DoesNotContain("test", runner.Starts[0].ArgumentList);
        Assert.Contains("test", runner.Starts[1].ArgumentList);
        Assert.Contains(":core:classes", runner.Starts[2].ArgumentList);

        WorkspaceSnapshot maven = snapshot with { BuildSystem = JvmBuildSystem.Maven };
        Assert.Equal(".", JvmTarget.To(maven, ".").Selector);
    }

    [Fact]
    public void MainOfAnotherSourceSetLaunchesOnThatSetsClasspathAndClasses()
    {
        CreateGradleWrapper();
        string appRoot = Path.Combine(root, "app");
        string mainOut = Path.Combine(appRoot, "build", "classes", "java", "main");
        string jmhOut = Directory.CreateDirectory(Path.Combine(appRoot, "build", "classes", "java", "jmh")).FullName;
        string jmhLibrary = Path.Combine(root, "jmh-core.jar");
        JvmSourceSet main = new("app:main", "main", false, [], [mainOut], [], [new JvmClasspathEntry(mainOut, null, "app:main")]) { Key = TestKeys.Set("app:main") };
        JvmSourceSet jmh = new("app:jmh", "jmh", false, [], [jmhOut], [],
            [new JvmClasspathEntry(mainOut, null, "app:main"), new JvmClasspathEntry(jmhLibrary, "org.openjdk.jmh:jmh-core:1.37", null)]) { Key = TestKeys.Set("app:jmh") };
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule app = new("app", "app", appRoot, toolchain, toolchain, toolchain, ["classes"],
            [
                new JvmMainClass("demo.App", string.Empty),
                new JvmMainClass("demo.Bench", string.Empty) { SourceSet = "jmh" },
                new JvmMainClass("demo.Gone", string.Empty) { SourceSet = "missing" },
            ])
        { Key = TestKeys.Module("app"), SourceSets = [main, jmh] };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [app]);

        JvmTarget Launched(string main) => JvmTarget.Resolve(snapshot, new JvmLaunchConfiguration { Module = "app", MainClass = main });
        Assert.Equal("jmh", Launched("demo.Bench").SetName);
        Assert.Equal("main", Launched("demo.Gone").SetName);
        Assert.Equal([mainOut, jmhLibrary, jmhOut], DirectJvmLaunchAdapter.LaunchClasspath(Launched("demo.Bench")));
        Assert.Equal([mainOut], DirectJvmLaunchAdapter.LaunchClasspath(Launched("demo.App")));
        Assert.Equal("jmhClasses", JvmBuild.ClassesTask(JvmBuildSystem.Gradle, "jmh"));
        Assert.Equal("classes", JvmBuild.ClassesTask(JvmBuildSystem.Gradle, "main"));
        Assert.Equal("classes", JvmBuild.ClassesTask(JvmBuildSystem.Maven, "jmh"));

        ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot,
            new JvmLaunchConfiguration { Name = "Bench", Module = "app", MainClass = "demo.Bench" });
        Assert.Equal("jmh", RunRequest(start).GetProperty("sourceSet").GetString());
    }

    [Fact]
    public void GradleModuleWithJavaFxOnItsClasspathLaunchesDirectly()
    {
        string javaFx = Path.Combine(root, "javafx-controls-21.0.2-linux.jar");
        using (System.IO.Compression.ZipArchive jar = System.IO.Compression.ZipFile.Open(javaFx, System.IO.Compression.ZipArchiveMode.Create))
        {
            jar.CreateEntry("module-info.class");
        }
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule ui = new("ui", "ui", Path.Combine(root, "ui"), toolchain, toolchain, toolchain,
            ["classes", "run"], [new JvmMainClass("demo.Launcher", string.Empty) { Configured = true }]) { Key = TestKeys.Module("ui"), SourceSets = [HandModels.MainSet("ui", compile: [javaFx], runtime: [javaFx])] };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [ui]);

        JvmLaunchConfiguration fxConfig = new() { Module = "ui", MainClass = "demo.Launcher" };
        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, fxConfig));
        Assert.True(JvmLaunch.BuildsBeforeLaunch(snapshot, fxConfig));

        WorkspaceSnapshot idea = snapshot with { BuildSystem = JvmBuildSystem.Idea };
        Assert.True(JvmLaunch.BuildsBeforeLaunch(idea, fxConfig));
    }

    [Fact]
    public async Task MavenRootModuleCompilesAndLaunchesTheChosenMainDirectly()
    {
        File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw"), string.Empty);
        WorkspaceTrust.Trust(root);
        string sources = Directory.CreateDirectory(Path.Combine(root, "src", "main", "java")).FullName;
        string classes = Directory.CreateDirectory(Path.Combine(root, "target", "classes")).FullName;
        File.WriteAllText(Path.Combine(sources, "Application.java"), "@SpringBootApplication class Application { public static void main(String[] a) {} }");
        File.WriteAllText(Path.Combine(sources, "Tool.java"), "class Tool { public static void main(String[] a) {} }");
        string javaHome = Path.Combine(root, "jdk");
        JvmToolchain toolchain = new(javaHome, 21, null);
        JvmModule app = new(".", "app", root, toolchain, toolchain, toolchain,
            ["compile", "package", "test", "verify", "spring-boot:run"],
            [
                new JvmMainClass("example.Application", Path.Combine(sources, "Application.java")) { Configured = true },
                new JvmMainClass("example.Tool", Path.Combine(sources, "Tool.java")),
            ]) { Key = TestKeys.Module("."), SourceSets = [HandModels.MainSet(".", [new JvmSourceRoot(sources, JvmSourceKind.MainJava)], [classes], [classes], classes)] };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), toolchain, [app]);
        JvmLaunchConfiguration tool = new() { Name = "Tool", Module = ".", MainClass = "example.Tool" };

        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, tool));
        Assert.True(JvmLaunch.BuildsBeforeLaunch(snapshot, tool));
        Assert.Throws<InvalidOperationException>(() => new WrapperJvmLaunchAdapter().Command(snapshot, tool));

        RecordingRunner runner = new();
        JvmPreparedLaunch prepared = await new JvmLaunch(runner).PrepareAsync(snapshot, tool, cancellationToken: TestContext.Current.CancellationToken);

        ProcessStartInfo build = Assert.Single(runner.Starts);
        Assert.Contains("process-classes", build.ArgumentList);
        Assert.DoesNotContain(build.ArgumentList, argument => argument is "spring-boot:run" or "exec:java" or "-pl");
        Assert.NotNull(prepared.Start);
        Assert.Equal(Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), prepared.Start.FileName);
        Assert.Contains("example.Tool", prepared.Start.ArgumentList);
    }

    /// <summary>The <c>wayfarer.run</c> object a Gradle run hands to <c>run.gradle</c>.</summary>
    private static JsonElement RunRequest(ProcessStartInfo start)
    {
        string property = Assert.Single(start.ArgumentList, argument => argument.StartsWith("-Dwayfarer.run=", StringComparison.Ordinal));
        byte[] json = System.Buffers.Text.Base64Url.DecodeFromChars(property.AsSpan("-Dwayfarer.run=".Length));
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void SelectLaunchPrefersExactActiveFileThenDeepestModuleThenConfiguredMainAndDisambiguatesToolbarLabel()
    {
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        string rootMain = Path.Combine(root, "src", "main", "kotlin", "RootMain.kt");
        string guiDir = Path.Combine(root, "gui");
        string guiMain = Path.Combine(guiDir, "src", "main", "kotlin", "Main.kt");
        string guiShell = Path.Combine(guiDir, "src", "main", "kotlin", "Shell.kt");
        string runtimeDir = Path.Combine(root, "runtime");
        string runtimeMain = Path.Combine(runtimeDir, "src", "main", "kotlin", "Main.kt");
        string runtimeHelper = Path.Combine(runtimeDir, "src", "main", "kotlin", "Helper.kt");
        string tuiDir = Path.Combine(root, "tui");
        string tuiMain = Path.Combine(tuiDir, "src", "main", "kotlin", "Main.kt");

        JvmModule rootModule = new(".", "proxenos", root, toolchain, toolchain, toolchain,
            ["classes"], [new JvmMainClass("example.RootMainKt", rootMain)]) { Key = TestKeys.Module(".") };
        JvmModule gui = new("gui", "gui", guiDir, toolchain, toolchain, toolchain,
            ["classes", "hotRun", "runHot"], [new JvmMainClass("example.gui.MainKt", guiMain)]) { Key = TestKeys.Module("gui") };
        JvmModule runtime = new("runtime", "runtime", runtimeDir, toolchain, toolchain, toolchain,
            ["classes", "run"],
            [
                new JvmMainClass("example.runtime.HelperKt", runtimeHelper) { Configured = false },
                new JvmMainClass("example.runtime.MainKt", runtimeMain) { Configured = true },
            ]) { Key = TestKeys.Module("runtime") };
        JvmModule tui = new("tui", "tui", tuiDir, toolchain, toolchain, toolchain,
            ["classes", "run"], [new JvmMainClass("example.tui.MainKt", tuiMain) { Configured = true }]) { Key = TestKeys.Module("tui") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), toolchain,
            [rootModule, gui, runtime, tui]);

        // No active file: prefers the first module with a configured main (runtime, not root or gui).
        JvmLaunchConfiguration? fallback = EditorWindow.SelectLaunch(snapshot, null);
        Assert.NotNull(fallback);
        Assert.Equal(("runtime", "example.runtime.MainKt"), (fallback.Module, fallback.MainClass));
        Assert.Equal("runtime · MainKt", EditorWindow.FormatLaunchLabel(snapshot, fallback));

        // Active file inside gui (not Main.kt): deepest containing module wins over the runnable root.
        JvmLaunchConfiguration? fromGuiFile = EditorWindow.SelectLaunch(snapshot, guiShell);
        Assert.NotNull(fromGuiFile);
        Assert.Equal(("gui", "example.gui.MainKt"), (fromGuiFile.Module, fromGuiFile.MainClass));
        Assert.Equal("gui · MainKt", EditorWindow.FormatLaunchLabel(snapshot, fromGuiFile));

        // Active file is a non-configured main in runtime: exact file match wins over runtime's configured main.
        JvmLaunchConfiguration? exactHelper = EditorWindow.SelectLaunch(snapshot, runtimeHelper);
        Assert.NotNull(exactHelper);
        Assert.Equal(("runtime", "example.runtime.HelperKt"), (exactHelper.Module, exactHelper.MainClass));
        // HelperKt is unique across the workspace, so its label needs no module prefix.
        Assert.Equal("HelperKt", EditorWindow.FormatLaunchLabel(snapshot, exactHelper));

        // Active file in runtime that isn't a main class: prefers runtime's configured MainKt over scanned HelperKt.
        JvmLaunchConfiguration? fromRuntimeFile = EditorWindow.SelectLaunch(snapshot, Path.Combine(runtimeDir, "src", "main", "kotlin", "Server.kt"));
        Assert.NotNull(fromRuntimeFile);
        Assert.Equal(("runtime", "example.runtime.MainKt"), (fromRuntimeFile.Module, fromRuntimeFile.MainClass));
    }

    private void CreateGradleWrapper()
    {
        File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"), string.Empty);
    }

    private sealed class RecordingRunner : IChildProcessRunner
    {
        public List<ProcessStartInfo> Starts { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Starts.Add(start);
            return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
        }
    }
}
