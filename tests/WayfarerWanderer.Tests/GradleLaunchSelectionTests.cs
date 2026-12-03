using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Implicit Gradle run-task resolution, editor main-class selection, and toolbar disambiguation:
/// a module without an exact matching <c>run</c>/<c>bootRun</c> task (such as Compose's <c>runHot</c>) compiles
/// <c>classes</c> and launches directly instead of letting Gradle prefix-match an unrelated task.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class GradleLaunchSelectionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-gradle-launch-").FullName;

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task GradleModuleWithRunHotOnlyCompilesClassesAndLaunchesDirectly()
    {
        string javaHome = Path.Combine(root, "temurin-26");
        string guiClasses = Directory.CreateDirectory(Path.Combine(root, "gui", "build", "classes", "kotlin", "main")).FullName;
        CreateGradleWrapper();
        WorkspaceTrust.Trust(root);

        JvmToolchain toolchain = new(javaHome, 26, "temurin");
        JvmModule gui = new(
            "gui", "gui", Path.Combine(root, "gui"), [],
            new JvmClasspath([guiClasses], [], [guiClasses]),
            toolchain, toolchain, toolchain,
            ["classes", "hotRun", "runHot"],
            [new JvmMainClass("io.github.kzagoris.proxenos.gui.MainKt", Path.Combine(root, "gui", "Main.kt"))]);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), toolchain, [gui]);
        JvmLaunchConfiguration config = new() { Name = "Current", Module = "gui", MainClass = "io.github.kzagoris.proxenos.gui.MainKt" };

        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, config));
        Assert.Null(WrapperJvmLaunchAdapter.ImplicitGradleTask(gui, config));
        Assert.Throws<InvalidOperationException>(() => new WrapperJvmLaunchAdapter().Command(snapshot, config));

        RecordingRunner runner = new();
        JvmPreparedLaunch prepared = await new JvmLaunch(runner).PrepareAsync(snapshot, config, cancellationToken: TestContext.Current.CancellationToken);

        ProcessStartInfo build = Assert.Single(runner.Starts);
        Assert.Contains(":gui:classes", build.ArgumentList);
        Assert.DoesNotContain(":gui:run", build.ArgumentList);
        Assert.DoesNotContain(":gui:runHot", build.ArgumentList);
        Assert.NotNull(prepared.Start);
        Assert.Equal(Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), prepared.Start.FileName);
        Assert.Contains("io.github.kzagoris.proxenos.gui.MainKt", prepared.Start.ArgumentList);
    }

    [Fact]
    public void GradleModuleWithEmptyTasksLaunchesDirectly()
    {
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        JvmModule module = new("lib", "lib", Path.Combine(root, "lib"), [], new JvmClasspath([], [], []),
            toolchain, toolchain, toolchain, [], [new JvmMainClass("example.Main", string.Empty)]);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [module]);
        JvmLaunchConfiguration config = new() { Name = "Current", Module = "lib", MainClass = "example.Main" };

        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, config));
    }

    [Fact]
    public void GradleApplicationRunTaskMatchesOnlyTheConfiguredMainClass()
    {
        CreateGradleWrapper();
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 26, null);
        JvmModule runtime = new("runtime", "runtime", Path.Combine(root, "runtime"), [], new JvmClasspath([], [], []),
            toolchain, toolchain, toolchain, ["classes", "run"],
            [
                new JvmMainClass("example.runtime.MainKt", Path.Combine(root, "runtime", "Main.kt")) { Configured = true },
                new JvmMainClass("example.runtime.HelperKt", Path.Combine(root, "runtime", "Helper.kt")) { Configured = false },
            ]);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [runtime]);

        JvmLaunchConfiguration configured = new() { Name = "Main", Module = "runtime", MainClass = "example.runtime.MainKt" };
        Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, configured));
        Assert.Equal("run", WrapperJvmLaunchAdapter.ImplicitGradleTask(runtime, configured));
        ProcessStartInfo wrapper = new WrapperJvmLaunchAdapter().Command(snapshot, configured);
        Assert.Contains(":runtime:run", wrapper.ArgumentList);

        JvmLaunchConfiguration secondary = new() { Name = "Helper", Module = "runtime", MainClass = "example.runtime.HelperKt" };
        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, secondary));
        Assert.Null(WrapperJvmLaunchAdapter.ImplicitGradleTask(runtime, secondary));
    }

    [Fact]
    public void GradleApplicationWithSpringBootAnnotationUsesRunWhenBootRunIsAbsent()
    {
        CreateGradleWrapper();
        string serviceRoot = Directory.CreateDirectory(Path.Combine(root, "service")).FullName;
        string sourceDir = Directory.CreateDirectory(Path.Combine(serviceRoot, "src", "main", "java")).FullName;
        string source = Path.Combine(sourceDir, "Service.java");
        File.WriteAllText(source, "@SpringBootApplication class Service { public static void main(String[] args) {} }");

        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule service = new("service", "service", serviceRoot, [new JvmSourceRoot(sourceDir, JvmSourceKind.MainJava)],
            new JvmClasspath([], [], []), toolchain, toolchain, toolchain, ["classes", "run"],
            [new JvmMainClass("example.Service", source) { Configured = true }]);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", toolchain, [service]);
        JvmLaunchConfiguration config = new() { Name = "Service", Module = "service", MainClass = "example.Service" };

        Assert.Equal("run", WrapperJvmLaunchAdapter.ImplicitGradleTask(service, config));
        Assert.Contains(":service:run", new WrapperJvmLaunchAdapter().Command(snapshot, config).ArgumentList);
    }

    [Fact]
    public void GradleSpringBootModuleUsesBootRunForBootMainAndDirectForNonBootMain()
    {
        CreateGradleWrapper();
        string appRoot = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        string bootSource = Path.Combine(appRoot, "Application.java");
        string toolSource = Path.Combine(appRoot, "Tool.java");
        File.WriteAllText(bootSource, "@SpringBootApplication class Application { public static void main(String[] args) {} }");
        File.WriteAllText(toolSource, "class Tool { public static void main(String[] args) {} }");

        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule app = new(".", "app", root, [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
            ["classes", "bootRun"],
            [
                new JvmMainClass("example.Application", bootSource),
                new JvmMainClass("example.Tool", toolSource),
            ]);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "build.gradle.kts", toolchain, [app]);

        JvmLaunchConfiguration bootConfig = new() { Name = "Application", Module = ".", MainClass = "example.Application" };
        Assert.False(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, bootConfig));
        Assert.Equal("bootRun", WrapperJvmLaunchAdapter.ImplicitGradleTask(app, bootConfig));
        // Root module tasks are qualified with a leading colon so subprojects are not also invoked.
        Assert.Contains(":bootRun", new WrapperJvmLaunchAdapter().Command(snapshot, bootConfig).ArgumentList);

        JvmLaunchConfiguration toolConfig = new() { Name = "Tool", Module = ".", MainClass = "example.Tool" };
        Assert.True(WrapperJvmLaunchAdapter.LaunchesDirectly(snapshot, toolConfig));
        Assert.Null(WrapperJvmLaunchAdapter.ImplicitGradleTask(app, toolConfig));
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

        JvmModule rootModule = new(".", "proxenos", root, [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
            ["classes"], [new JvmMainClass("example.RootMainKt", rootMain)]);
        JvmModule gui = new("gui", "gui", guiDir, [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
            ["classes", "hotRun", "runHot"], [new JvmMainClass("example.gui.MainKt", guiMain)]);
        JvmModule runtime = new("runtime", "runtime", runtimeDir, [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
            ["classes", "run"],
            [
                new JvmMainClass("example.runtime.HelperKt", runtimeHelper) { Configured = false },
                new JvmMainClass("example.runtime.MainKt", runtimeMain) { Configured = true },
            ]);
        JvmModule tui = new("tui", "tui", tuiDir, [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
            ["classes", "run"], [new JvmMainClass("example.tui.MainKt", tuiMain) { Configured = true }]);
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
