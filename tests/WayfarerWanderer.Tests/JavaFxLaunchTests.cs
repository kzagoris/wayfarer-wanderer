using System.Diagnostics;
using System.IO.Compression;
using System.Threading.Channels;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A direct launch of a module with JavaFX on its classpath: JavaFX's platform jars go on the module path, so an
/// Application subclass launched as the main class finds its runtime, and its resources are on the classpath.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JavaFxLaunchTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-javafx-launch-");

    public void Dispose() => TestFolders.Delete(root);

    [Fact]
    public void JavaFxPlatformJarsGoOnTheModulePathAndTheEmptyOnesLeaveTheClasspath()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "target", "classes")).FullName;
        string controls = Jar("javafx-controls-21.0.7.jar", module: false);
        string controlsWin = Jar("javafx-controls-21.0.7-win.jar", module: true);
        string graphics = Jar("javafx-graphics-21.0.7.jar", module: false);
        string graphicsWin = Jar("javafx-graphics-21.0.7-win.jar", module: true);
        string baseWin = Jar("javafx-base-21.0.7-win.jar", module: true);
        string fxmlWin = Jar("javafx-fxml-21.0.7-win.jar", module: true);
        string library = Jar("gson-2.11.0.jar", module: true);

        ProcessStartInfo start = Command([classes, controls, controlsWin, graphics, graphicsWin, baseWin, fxmlWin, library]);

        Assert.Equal(
        [
            "--module-path", string.Join(Path.PathSeparator, controlsWin, graphicsWin, baseWin, fxmlWin),
            "--add-modules", "javafx.controls,javafx.graphics,javafx.base,javafx.fxml",
            "-cp", string.Join(Path.PathSeparator, classes, library),
            "example.App",
        ], start.ArgumentList);
    }

    [Fact]
    public void AClasspathWithoutJavaFxModulesIsLaunchedAsItIs()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "classes")).FullName;
        string empty = Jar("javafx-controls-21.0.7.jar", module: false);
        string missing = Path.Combine(root, "javafx-fxml-21.0.7-linux.jar");

        ProcessStartInfo start = Command([classes, empty, missing]);

        Assert.Equal(["-cp", string.Join(Path.PathSeparator, classes, empty, missing), "example.App"], start.ArgumentList);
    }

    [Fact]
    public void AJarNamedLikeJavaFxThatOpenJfxDidNotMakeStaysOnTheClasspath()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "classes")).FullName;
        string controlsWin = Jar("javafx-controls-21.0.7-win.jar", module: true);
        string widgets = Jar("javafx-widgets-1.0.jar", module: false);
        string weaver = Jar("javafx-weaver-core-1.3.0.jar", module: true);

        ProcessStartInfo start = Command([classes, controlsWin, widgets, weaver]);

        Assert.Equal(
        [
            "--module-path", controlsWin, "--add-modules", "javafx.controls",
            "-cp", string.Join(Path.PathSeparator, classes, widgets, weaver), "example.App",
        ], start.ArgumentList);
    }

    [Fact]
    public void ModulesTheVmOptionsAddAreAddedBesideJavaFxs()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "classes")).FullName;
        string controlsWin = Jar("javafx-controls-21.0.7-win.jar", module: true);

        ProcessStartInfo start = Command([classes, controlsWin], ["--add-modules=jdk.incubator.vector"]);

        Assert.Equal(
        [
            "--add-modules=jdk.incubator.vector", "--module-path", controlsWin, "--add-modules", "javafx.controls",
            "-cp", classes, "example.App",
        ], start.ArgumentList);
    }

    [Fact]
    public void JavaFxRunTakesTheProgramsArgumentsAsOneProperty()
    {
        File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw"), "");
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule module = new(".", "app", root, toolchain, toolchain, toolchain, ["compile"],
            [new JvmMainClass("example.Launcher", string.Empty)]) { Key = TestKeys.Module(".") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, "pom.xml", toolchain, [module]);

        ProcessStartInfo start = new WrapperJvmLaunchAdapter().Command(snapshot, new JvmLaunchConfiguration
        {
            Name = "Run", Module = ".", MainClass = "example.Launcher", BuildTask = "javafx:run", Arguments = ["demo", "two words"],
        });

        string command = string.Join(" ", start.ArgumentList);
        Assert.Contains("javafx:run", command, StringComparison.Ordinal);
        Assert.Contains("-Djavafx.args=demo \"two words\"", command, StringComparison.Ordinal);
        Assert.DoesNotContain("demo", start.ArgumentList);
    }

    [Fact]
    public void VmOptionsThatSetAModulePathAreLeftAsThePersonWroteThem()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "classes")).FullName;
        string controlsWin = Jar("javafx-controls-21.0.7-win.jar", module: true);
        string[] options = ["-p", "C:/fx/lib", "--add-modules", "javafx.controls"];

        ProcessStartInfo start = Command([classes, controlsWin], options);

        Assert.Equal([.. options, "-cp", string.Join(Path.PathSeparator, classes, controlsWin), "example.App"], start.ArgumentList);
    }

    [Fact]
    public void TheMainSourceSetsOutputsTheClasspathLacksAreAdded()
    {
        string classes = Directory.CreateDirectory(Path.Combine(root, "build", "classes", "java", "main")).FullName;
        string resources = Directory.CreateDirectory(Path.Combine(root, "build", "resources", "main")).FullName;
        string notBuilt = Path.Combine(root, "build", "classes", "kotlin", "main");
        JvmSourceSet main = new("app:main", "main", false, [], [classes, resources, notBuilt], [], [new JvmClasspathEntry(classes, null, "app:main")]) { Key = TestKeys.Set("app:main") };

        ProcessStartInfo start = Command([classes], sets: [main]);

        Assert.Equal(["-cp", string.Join(Path.PathSeparator, classes, resources), "example.App"], start.ArgumentList);
    }

    /// <summary>Debugging a JavaFX starter stops at a breakpoint in its controller's initialize, both when its Launcher is
    /// the main class and when App, the Application itself, is: the java launcher refuses an Application main class
    /// without JavaFX on the module path. Opens the starter's window for a moment.</summary>
    [Theory(SkipUnless = nameof(JvmDebugTests.RunDebugAcceptance), SkipType = typeof(JvmDebugTests),
        Skip = "Set WAYFARER_DEBUG_ACCEPTANCE=1 to build the JavaFX starters and debug them.")]
    [InlineData(NewProjectBuild.Maven)]
    [InlineData(NewProjectBuild.Gradle)]
    public async Task DebuggingAJavaFxStarterStopsInItsController(NewProjectBuild build)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        CancellationToken cancel = deadline.Token;
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "FX Debug",
            Destination = Path.Combine(root, "fx-" + build.ToString().ToLowerInvariant()),
            GroupId = "com.example",
            ArtifactId = "fx-debug",
            PackageName = "com.example.fx",
            JdkHome = NewProjectTests.JdkHome(),
            Kind = NewProjectKind.JavaFx,
            Language = NewProjectLanguage.Java,
            Build = build,
        }, cancel);
        WorkspaceTrust.Trust(generated.Destination);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(generated.Destination, 1, cancel);
            JvmModule module = Assert.Single(snapshot.Modules);
            string controller = Path.Combine(generated.Destination, "src", "main", "java", "com", "example", "fx", "MainController.java");
            int line = Array.FindIndex(File.ReadAllLines(controller), text => text.Contains("greetingLabel.setText(greeting(\"\"));", StringComparison.Ordinal)) + 1;
            Assert.True(line > 0);
            Dictionary<string, int[]> breakpoints = new() { [controller] = [line] };
            foreach (string main in (string[])["com.example.fx.Launcher", "com.example.fx.App"])
            {
                await using JvmDebugSession debug = new();
                Channel<JvmDebugPause> stops = Channel.CreateUnbounded<JvmDebugPause>();
                List<string> output = [];
                debug.Paused += pause => stops.Writer.TryWrite(pause);
                debug.Output += text =>
                {
                    lock (output)
                    {
                        output.Add(text);
                    }
                };
                await debug.StartAsync(snapshot, new JvmLaunchConfiguration
                {
                    Name = main, Module = module.Id, MainClass = main, WorkingDirectory = module.Root,
                }, breakpoints, cancel);
                JvmDebugPause paused;
                try
                {
                    paused = await stops.Reader.ReadAsync(cancel).AsTask().WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, cancel);
                }
                catch (TimeoutException failure)
                {
                    lock (output)
                    {
                        throw new TimeoutException($"{main} did not stop in its controller:\n" + string.Join(Environment.NewLine, output), failure);
                    }
                }
                Assert.True(PathNames.Same(controller, paused.Frames[0].Path!), paused.Frames[0].Path);
                Assert.Equal(line, paused.Frames[0].Line);
                lock (output)
                {
                    Assert.DoesNotContain(output, text => text.Contains("JavaFX runtime components are missing", StringComparison.Ordinal));
                }
                await debug.StopAsync();
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(generated.Destination);
            await ProjectHosts.ReleaseAsync(generated.Destination);
        }
    }

    private ProcessStartInfo Command(IReadOnlyList<string> runtime, IReadOnlyList<string>? options = null, IReadOnlyList<JvmSourceSet>? sets = null)
    {
        JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 21, null);
        JvmModule module = new("app", "app", root, toolchain, toolchain, toolchain, ["run"],
            [new JvmMainClass("example.App", string.Empty)])
        {
            Key = TestKeys.Module("app"),
            SourceSets = sets ?? [HandModels.MainSet("app", compile: runtime, runtime: runtime)],
        };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, "pom.xml", toolchain, [module]);
        return new DirectJvmLaunchAdapter().Command(snapshot,
            new JvmLaunchConfiguration { Name = "App", Module = "app", MainClass = "example.App", VmOptions = options ?? [] });
    }

    /// <summary>A jar in the test's folder: a module (it holds module-info.class) or, as Maven's JavaFX jars without a
    /// platform are, one holding only its manifest.</summary>
    private string Jar(string name, bool module)
    {
        string path = Path.Combine(root, name);
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        archive.CreateEntry("META-INF/MANIFEST.MF");
        if (module)
        {
            archive.CreateEntry("module-info.class");
        }
        return path;
    }
}
