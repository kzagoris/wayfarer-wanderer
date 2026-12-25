using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ModelContextProtocol.Client;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Step 3a: test and <c>main</c> discovery, package and multi-target selectors, JUnit result details,
/// running and debugging one test on the Maven and Gradle fixtures, and the gutter run marks.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class TestRunAndDebugTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- discovery ----

    [Fact]
    public void DiscoversJavaTestClassesMethodsAndNestedTests()
    {
        const string text = """
            package demo;

            import org.junit.jupiter.api.*;
            class GreetingTest {
                @Test void greets() {}
                @ParameterizedTest void adds(int x) {}
                @RepeatedTest(3) void repeats() {}
                @Nested class Inner {
                    @Test void nestedOne() {}
                }
                @Test void afterNested() {}
            }
            """;
        IReadOnlyList<JunitTestClassSource> classes = JunitTestDiscovery.ScanClasses("app", "GreetingTest.java", text, kotlin: false);
        Assert.Equal(
            [("demo.GreetingTest", 4), ("demo.GreetingTest$Inner", 8)],
            classes.Select(c => (c.ClassName, c.Line)).ToArray());

        IReadOnlyList<JunitTestSource> methods = JunitTestDiscovery.Scan("app", "GreetingTest.java", text, kotlin: false);
        Assert.Equal(
            [
                ("demo.GreetingTest", "greets", 5),
                ("demo.GreetingTest", "adds", 6),
                ("demo.GreetingTest", "repeats", 7),
                ("demo.GreetingTest$Inner", "nestedOne", 9),
                ("demo.GreetingTest", "afterNested", 11),
            ],
            methods.Select(m => (m.ClassName, m.MethodName, m.Line)).ToArray());
    }

    [Fact]
    public void DiscoversKotlinTestClassesAndMethods()
    {
        const string text = """
            package demo

            import org.junit.jupiter.api.Test

            class GreetingTest {
                @Test
                fun greets() {
                }

                @Test
                fun adds() {
                }
            }
            """;
        IReadOnlyList<JunitTestClassSource> classes = JunitTestDiscovery.ScanClasses("app", "GreetingTest.kt", text, kotlin: true);
        Assert.Equal([("demo.GreetingTest", 5)], classes.Select(c => (c.ClassName, c.Line)).ToArray());

        IReadOnlyList<JunitTestSource> methods = JunitTestDiscovery.Scan("app", "GreetingTest.kt", text, kotlin: true);
        Assert.Equal(
            [("demo.GreetingTest", "greets", 7), ("demo.GreetingTest", "adds", 11)],
            methods.Select(m => (m.ClassName, m.MethodName, m.Line)).ToArray());
    }

    [Fact]
    public void DiscoversJavaMains()
    {
        const string text = """
            package demo;

            public class App {
                public static void main(String[] args) {
                }

                void helper() {
                }
            }

            class Other {
                void main() {
                }
            }
            """;
        IReadOnlyList<JunitMainSource> mains = JunitTestDiscovery.ScanMains("app", "App.java", text, kotlin: false);
        Assert.Equal(
            [("demo.App", 4), ("demo.Other", 12)],
            mains.Select(m => (m.ClassName, m.Line)).ToArray());
    }

    /// <summary>A main outside every type makes a compact source file (JEP 512): its implicit class is named after the
    /// file and sits in the unnamed package.</summary>
    [Theory]
    [InlineData("void main() {\n}\n", 1, 2)]
    [InlineData("import java.util.List;\n\nint count = 1;\n\nstatic void main(String[] args)\n{\n    IO.println(args);\n}\n", 5, 8)]
    [InlineData("record Point(int x) {\n}\nclass Helper {\n}\npublic static void main(final String... args) {\n}\n", 5, 6)]
    [InlineData("void greet() {\n    if (true) {\n    }\n}\nvoid main(\n    String args[]) {\n}\n", 5, 7)]
    [InlineData("void main(int count) {\n}\nvoid main() {\n}\n", 3, 4)]
    public void DiscoversTheMainOfACompactSourceFile(string text, int line, int endLine)
    {
        JunitMainSource main = Assert.Single(JunitTestDiscovery.ScanMains("app", "src/App.java", text, kotlin: false));
        Assert.Equal(("App", line, endLine), (main.ClassName, main.Line, main.EndLine));
    }

    /// <summary>A main the launcher would not run is none: a private one, one in a block (a local class's, an anonymous
    /// class's), and one outside every type with parameters of its own.</summary>
    [Theory]
    [InlineData("private void main() {\n}\n")]
    [InlineData("class Tool {\n    private static void main(String[] args) {\n    }\n}\n")]
    [InlineData("void main(int count) {\n}\n")]
    [InlineData("void main(String name) {\n}\n")]
    [InlineData("Object tool = new Object() {\n    void main() {\n    }\n};\n")]
    [InlineData("void run() {\n    class Local {\n        void main() {\n        }\n    }\n}\n")]
    [InlineData("class Tool {\n    void run() {\n        class Local {\n            void main() {\n            }\n        }\n    }\n}\n")]
    [InlineData("// void main() {\n/*\nvoid main() {\n}\n*/\n")]
    public void LeavesOutJavaMainsTheLauncherWouldNotRun(string text) =>
        Assert.Empty(JunitTestDiscovery.ScanMains("app", "src/App.java", text, kotlin: false));

    [Fact]
    public void DiscoversKotlinMainsTopLevelAndJvmStatic()
    {
        const string text = """
            package demo

            class App {
                companion object {
                    @JvmStatic
                    fun main(args: Array<String>) {
                    }
                }
            }

            object Solo {
                @JvmStatic fun main() {
                }
            }
            """;
        IReadOnlyList<JunitMainSource> mains = JunitMainDiscovery.Scan("app", "App.kt", text, kotlin: true);
        Assert.Equal(
            [("demo.App", 6), ("demo.Solo", 12)],
            mains.Select(m => (m.ClassName, m.Line)).ToArray());

        const string topLevel = """
            package demo

            fun main(args: Array<String>) {
            }
            """;
        IReadOnlyList<JunitMainSource> facade = JunitMainDiscovery.Scan("app", "Main.kt", topLevel, kotlin: true);
        Assert.Equal([("demo.MainKt", 3)], facade.Select(m => (m.ClassName, m.Line)).ToArray());
    }

    // ---- selectors and debug build requests ----

    [Fact]
    public void PackageAndMultiTargetSelectorsWriteMavenAndGradleArguments()
    {
        TestSelector mavenPackage = TestSelector.ForPackage(JvmBuildSystem.Maven, "app", "demo");
        Assert.Equal(TestSelectorScope.Package, mavenPackage.Scope);
        Assert.Equal(["-Dtest=demo.**.*"], mavenPackage.Arguments());

        TestSelector gradlePackage = TestSelector.ForPackage(JvmBuildSystem.Gradle, "app", "demo");
        Assert.Equal(["--tests", "demo.*"], gradlePackage.Arguments());

        TestTarget[] targets =
        [
            new("demo.Alpha", "one"),
            new("demo.Alpha", "two"),
            new("demo.Beta", "three"),
            new("demo.Gamma"),
        ];
        TestSelector mavenMulti = TestSelector.ForTargets(JvmBuildSystem.Maven, "app", targets);
        Assert.Equal(TestSelectorScope.Multi, mavenMulti.Scope);
        Assert.Equal(["-Dtest=demo.Alpha#one+two,demo.Beta#three,demo.Gamma"], mavenMulti.Arguments());

        TestSelector gradleMulti = TestSelector.ForTargets(JvmBuildSystem.Gradle, "app", targets);
        Assert.Equal(
            ["--tests", "demo.Alpha.one", "--tests", "demo.Alpha.two", "--tests", "demo.Beta.three", "--tests", "demo.Gamma"],
            gradleMulti.Arguments());
    }

    [Fact]
    public void DebugBuildRequestsCarryTheJdwpPortForBothTools()
    {
        string root = TestFolders.Create("wayfarer test selector ");
        try
        {
            TestSelector maven = TestSelector.ForMethod(JvmBuildSystem.Maven, "app", "demo.AppTest", "greets");
            TestInvocation mavenInvocation = new(root, root, maven);
            IReadOnlyList<string> mavenArgs = mavenInvocation.BuildRequest(debugPort: 5005).AdditionalArguments;
            Assert.Contains(mavenArgs, arg => arg.Contains(
                "-Dmaven.surefire.debug=-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:5005", StringComparison.Ordinal));
            Assert.Contains("-DforkCount=1", mavenArgs);
            Assert.Contains("-DreuseForks=true", mavenArgs);
            Assert.DoesNotContain("-DreuseForks=false", mavenArgs);
            Assert.DoesNotContain(mavenArgs, arg => arg.Contains("testDebugPort", StringComparison.Ordinal));

            TestSelector gradle = TestSelector.ForMethod(JvmBuildSystem.Gradle, "app", "demo.AppTest", "greets");
            TestInvocation gradleInvocation = new(root, root, gradle);
            IReadOnlyList<string> gradleArgs = gradleInvocation.BuildRequest(debugPort: 5006).AdditionalArguments;
            Assert.Contains("-Dwayfarer.testDebugPort=5006", gradleArgs);
            Assert.Contains(gradleArgs, arg => arg.EndsWith("test-reports.gradle", StringComparison.Ordinal));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void ReadsDurationBaseMethodExpectedActualAndModule()
    {
        using var xml = new StringReader("""
            <testsuite name="demo.AppTest">
              <testcase classname="demo.AppTest" name="adds(int)[1]" time="0.25">
                <failure message="expected: &lt;42&gt; but was: &lt;41&gt;">details</failure>
              </testcase>
              <testcase classname="demo.AppTest" name="adds(int)[2]" time="0.5">
                <failure message="org.opentest4j.AssertionFailedError: expected:&lt;seven&gt; but was:&lt;six&gt;">details</failure>
              </testcase>
              <testcase classname="demo.AppTest" name="repeats[3]" time="0.125"/>
            </testsuite>
            """);
        IReadOnlyList<JunitCase> cases = JunitResults.Read(xml, "app");
        Assert.Equal(3, cases.Count);

        Assert.Equal("adds", cases[0].MethodName);
        Assert.Equal(TimeSpan.FromSeconds(0.25), cases[0].Duration);
        Assert.Equal("42", cases[0].Expected);
        Assert.Equal("41", cases[0].Actual);
        Assert.Equal("app", cases[0].Module);

        Assert.Equal("adds", cases[1].BaseMethodName);
        Assert.Equal("seven", cases[1].Expected);
        Assert.Equal("six", cases[1].Actual);

        Assert.Equal("repeats", cases[2].BaseMethodName);
        Assert.Equal(TestOutcome.Passed, cases[2].Outcome);
        Assert.Null(cases[2].Expected);
    }

    private static string ReportXml(string className, string method) =>
        $"<testsuite name=\"{className}\"><testcase classname=\"{className}\" name=\"{method}\" time=\"0.01\"/></testsuite>";

    [Theory]
    [InlineData(JvmBuildSystem.Maven, true)]
    [InlineData(JvmBuildSystem.Maven, false)]
    [InlineData(JvmBuildSystem.Gradle, true)]
    [InlineData(JvmBuildSystem.Gradle, false)]
    public void ATruncatedReportKeepsTheOthersAndIsNoPassUnlessTheRunWasCancelled(JvmBuildSystem buildSystem, bool cancelled)
    {
        string root = TestFolders.Create("wayfarer truncated report ");
        try
        {
            TestInvocation invocation = new(Path.Combine(root, ".wayfarer", "test-results"), root,
                TestSelector.ForModule(buildSystem, "app"));
            bool maven = buildSystem == JvmBuildSystem.Maven;
            string reports = Directory.CreateDirectory(maven
                ? Path.Combine(root, "app", "target", "surefire-reports")
                : Path.Combine(invocation.ReportDirectory, "app", "test")).FullName;
            string suffix = maven ? $"-wayfarer-{invocation.Id:N}" : string.Empty;
            string broken = ReportXml("example.BrokenTest", "breaks");
            // The truncated report sorts first, so the good one is read after it.
            File.WriteAllText(Path.Combine(reports, $"TEST-example.BrokenTest{suffix}.xml"), broken[..(broken.Length / 2)]);
            File.WriteAllText(Path.Combine(reports, $"TEST-example.GoodTest{suffix}.xml"), ReportXml("example.GoodTest", "works"));

            TestRunResult result = invocation.Complete(cancelled ? -1 : 0, cancelled);

            Assert.Equal("example.GoodTest", Assert.Single(result.Cases).ClassName);
            Assert.Equal(cancelled, result.WasCancelled);
            Assert.Equal(cancelled ? [] : ["example.BrokenTest"], result.UnreadableSuites);
            Assert.True(cancelled || result.Failed, "a run with missing results read as a pass");
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void MavenReportsRecoverTheirOriginatingModule()
    {
        string root = TestFolders.Create("wayfarer maven modules ");
        try
        {
            string appRoot = Path.Combine(root, "app");
            string coreRoot = Path.Combine(root, "core");
            TestInvocation invocation = new(Path.Combine(root, ".wayfarer", "test-results"), root,
                TestSelector.ForModule(JvmBuildSystem.Maven, string.Empty),
                [("app", appRoot), ("core", coreRoot)]);
            string appReports = Path.Combine(appRoot, "target", "surefire-reports");
            string coreReports = Path.Combine(coreRoot, "target", "surefire-reports");
            Directory.CreateDirectory(appReports);
            Directory.CreateDirectory(coreReports);
            string suffix = invocation.Id.ToString("N");
            File.WriteAllText(Path.Combine(appReports, $"TEST-example.AppTest-wayfarer-{suffix}.xml"), ReportXml("example.AppTest", "greets"));
            File.WriteAllText(Path.Combine(coreReports, $"TEST-example.CoreTest-wayfarer-{suffix}.xml"), ReportXml("example.CoreTest", "works"));

            Assert.Equal(
                [("example.AppTest", "app"), ("example.CoreTest", "core")],
                invocation.ReadAvailableCases().Select(c => (c.ClassName, c.Module)).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ToArray());
            // Complete copies the reports into the invocation folder, where their module folder is lost: the
            // originating module is recovered from the source path each copy came from.
            Assert.Equal(
                [("example.AppTest", "app"), ("example.CoreTest", "core")],
                invocation.Complete(0).Cases.Select(c => (c.ClassName, c.Module)).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ToArray());
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void GradleReportsRecoverTheirOriginatingModule()
    {
        string root = TestFolders.Create("wayfarer gradle modules ");
        try
        {
            string appRoot = Path.Combine(root, "app");
            Directory.CreateDirectory(appRoot);
            TestInvocation invocation = new(Path.Combine(root, ".wayfarer", "test-results"), root,
                TestSelector.ForModule(JvmBuildSystem.Gradle, string.Empty),
                [(".", root), ("app", appRoot)]);
            string appReports = Path.Combine(invocation.ReportDirectory, "app", "test");
            string rootReports = Path.Combine(invocation.ReportDirectory, "test");
            Directory.CreateDirectory(appReports);
            Directory.CreateDirectory(rootReports);
            File.WriteAllText(Path.Combine(appReports, "TEST-example.AppTest.xml"), ReportXml("example.AppTest", "greets"));
            File.WriteAllText(Path.Combine(rootReports, "TEST-example.RootTest.xml"), ReportXml("example.RootTest", "works"));

            Assert.Equal(
                [("example.AppTest", "app"), ("example.RootTest", ".")],
                invocation.ReadAvailableCases().Select(c => (c.ClassName, c.Module)).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ToArray());
            Assert.Equal(
                [("example.AppTest", "app"), ("example.RootTest", ".")],
                invocation.Complete(0).Cases.Select(c => (c.ClassName, c.Module)).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ToArray());
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    /// <summary>A debugger is waited for by the one test task it is for, and by none that task depends on; and each task's reports are where its path in
    /// the tree of builds puts them, so an included build's module is not taken for this build's of the same name.</summary>
    [Fact]
    public async Task OnlyTheTestTaskAskedForWaitsForADebugger()
    {
        string root = WorkspaceImportTests.Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        void Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        const string Core = """
            plugins { id 'java' }
            def integration = tasks.register('integration', Test) { dependsOn 'test' }
            tasks.register('say') {
                doLast { [tasks.test, tasks.integration].each { println "SAID ${rootProject.name} ${it.name} debug ${it.debugOptions.enabled.get()} in ${it.reports.junitXml.outputLocation.get().asFile}" } }
            }
            """;
        Write("settings.gradle.kts", "rootProject.name = \"outer\"\ninclude(\"core\")\nincludeBuild(\"lib\")\n");
        Write("core/build.gradle", Core);
        Write("lib/settings.gradle", "rootProject.name = 'lib'\ninclude 'core'\n");
        Write("lib/core/build.gradle", Core);
        WorkspaceTrust.Trust(root);
        try
        {
            JvmToolchain jdk = new(JdkEnvironment.Current.FindTooling().Home, null, null);
            JvmModule Module(string id, string path) => new(id, "core", Path.Combine(root, path), [], new JvmClasspath([], [], []), jdk, jdk, jdk, ["test", "integration"], [])
            {
                Key = TestKeys.Module(id),
                SourceSets = [new($"{id}:integration", "integration", true, [], [], [], []) { Key = new(TestKeys.Module(id), "integration") }],
            };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", jdk, [Module("core", "core"), Module("lib:core", "lib/core")]);
            TestSelector selector = TestSelector.ForClass(JvmBuildSystem.Gradle, "lib:core", "demo.FlowTest") with { SourceSet = "integration" };
            TestInvocation invocation = new(Path.Combine(root, "results"), root, selector, [("core", Path.Combine(root, "core")), ("lib:core", Path.Combine(root, "lib", "core"))]);
            JvmBuildRequest request = invocation.BuildRequest(debugPort: 5005, target: JvmTarget.ForTests(snapshot, selector).Target);
            Assert.Equal(("lib:core", "integration"), (request.Module, request.Task));
            Assert.Contains("-Dwayfarer.testTask=:lib:core:integration", request.AdditionalArguments);
            // The same options, asked of the tasks instead of the tests run.
            string[] options = [.. request.AdditionalArguments.Where(argument => argument == "-I" || argument.EndsWith(".gradle", StringComparison.Ordinal) || argument.StartsWith("-Dwayfarer", StringComparison.Ordinal))];
            ProcessResult said = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", ":core:say", [":lib:core:say", .. options]), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(said.ExitCode == 0, string.Join("\n", said.Output.Select(line => line.Line)));
            string At(params string[] parts) => Path.Combine([invocation.ReportDirectory, .. parts]);
            Assert.Equal(
                [$"SAID lib integration debug true in {At("lib", "core", "integration")}", $"SAID lib test debug false in {At("lib", "core", "test")}",
                    $"SAID outer integration debug false in {At("core", "integration")}", $"SAID outer test debug false in {At("core", "test")}"],
                said.Output.Select(line => line.Line).Where(line => line.StartsWith("SAID", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

            foreach (string folder in new[] { At("lib", "core", "integration"), At("core", "test") })
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "TEST-demo.FlowTest.xml"), ReportXml("demo.FlowTest", "works"));
            }
            Assert.Equal([("core", "test"), ("lib:core", "integration")], invocation.Complete(0).Cases.Select(test => (test.Module!, test.SourceSet!)).Order());
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void CaretResolvesToTheInnermostContainingDeclaration()
    {
        const string text = """
            package demo;

            class SampleTest {
                @Test
                void first() {
                    int x = 1;
                }
                void helper() {
                    int y = 2;
                }
                @Test
                void second() {
                }
                // still inside the class, after the last test
            }
            """;
        int LineOf(string needle)
        {
            string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            return Array.FindIndex(lines, line => line.Contains(needle, StringComparison.Ordinal));
        }
        RunMarkColumn column = new(() => ("SampleTest.java", text, "app"), _ => null);
        column.Rescan();

        // Inside a test method (and on its leading annotation): that method.
        Assert.Equal("first", column.AtCaret(LineOf("int x"))?.MethodName);
        Assert.Equal(RunMarkKind.TestMethod, column.AtCaret(LineOf("@Test"))?.Kind);
        Assert.Equal("first", column.AtCaret(LineOf("@Test"))?.MethodName);
        // Inside a non-test helper between two tests: the enclosing class, not the preceding test.
        RunMark? inHelper = column.AtCaret(LineOf("int y"));
        Assert.Equal(RunMarkKind.TestClass, inHelper?.Kind);
        Assert.Equal("demo.SampleTest", inHelper?.ClassName);
        // In the class body after a test: the class again.
        Assert.Equal(RunMarkKind.TestClass, column.AtCaret(LineOf("still inside the class"))?.Kind);
        Assert.Equal(RunMarkKind.TestClass, column.AtCaret(LineOf("class SampleTest"))?.Kind);
    }

    // ---- real Maven and Gradle fixtures: run one method, one class, debug one test ----

    [AvaloniaFact]
    public async Task MavenRunsOneMethodOneClassAndDebugsOneTest()
    {
        await RunAndDebugFixtureAsync("maven-layouts", assertLine: 11);
    }

    [AvaloniaFact]
    public async Task GradleRunsOneMethodOneClassAndDebugsOneTest()
    {
        await RunAndDebugFixtureAsync("gradle-layouts", assertLine: 12);
    }

    private async Task RunAndDebugFixtureAsync(string fixture, int assertLine)
    {
        string folder = WorkspaceImportTests.Copy(fixture);
        if (!OperatingSystem.IsWindows())
        {
            foreach (string wrapper in new[] { "mvnw", "gradlew" })
            {
                string path = Path.Combine(folder, wrapper);
                if (File.Exists(path))
                {
                    File.SetUnixFileMode(path,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }
        }
        if (fixture == "gradle-layouts")
        {
            RelaxGradleLayoutJdks(folder);
        }
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(8));
        CancellationToken cancel = limit.Token;
        try
        {
            await window.OpenWorkspaceAsync(folder, cancel);
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
            WorkspaceSnapshot? snapshot = session.Snapshot;
            if (snapshot is null)
            {
                try
                {
                    snapshot = await session.ImportAsync(cancel);
                }
                catch (Exception importFailure)
                {
                    throw new InvalidOperationException(
                        $"No imported snapshot: {importFailure} Build: {string.Join(", ", window.BuildTool.Output)}");
                }
            }
            WorkspaceSnapshot imported = snapshot!;
            string testPath = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
            Assert.True(File.Exists(testPath), testPath);

            // Run one method, with live progress as its suite lands.
            List<IReadOnlyList<JunitCase>> progress = [];
            object gate = new();
            TestRunResult byMethod = await session.RunTestsAsync(
                TestSelector.ForMethod(imported.BuildSystem, "app", "example.app.AppTest", "greets"),
                cases =>
                {
                    lock (gate)
                    {
                        progress.Add(cases);
                    }
                },
                cancel);
            Assert.Equal(0, byMethod.ExitCode);
            Assert.Contains(byMethod.Cases, c => c.ClassName == "example.app.AppTest" && c.BaseMethodName == "greets" && c.Outcome == TestOutcome.Passed);
            lock (gate)
            {
                Assert.Contains(progress, batch => batch.Any(c => c.BaseMethodName == "greets"));
            }
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeFor("example.app.AppTest", "greets"));
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeForClass("example.app.AppTest"));

            // Run the whole class.
            TestRunResult byClass = await session.RunTestsAsync(
                TestSelector.ForClass(imported.BuildSystem, "app", "example.app.AppTest"), cancellationToken: cancel);
            Assert.Equal(0, byClass.ExitCode);
            Assert.Contains(byClass.Cases, c => c.Outcome == TestOutcome.Passed);

            // Debug the one test, stopping inside it, then run to completion.
            session.Breakpoints.Add(new WayfarerWanderer.App.Debugging.LineBreakpoint(testPath, assertLine - 1));
            Task<TestRunResult> debugRun = session.DebugTestAsync(
                TestSelector.ForMethod(imported.BuildSystem, "app", "example.app.AppTest", "greets"), cancel);
            _ = debugRun.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            await Wait.UntilAsync(() => session.IsPaused || debugRun.IsCompleted, limit: TimeSpan.FromMinutes(3), cancel: cancel);
            Assert.True(session.IsPaused,
                $"{session.LastDebugError} {string.Join(", ", window.BuildTool.Output)}");
            Assert.Contains(session.LastPause!.Frames, frame =>
                frame.Path is not null && PathNames.Same(frame.Path, testPath) && frame.Line == assertLine);
            await session.ResumeAsync(debug => debug.ContinueAsync());
            TestRunResult debugged = await debugRun.WaitAsync(cancel);
            Assert.True(debugged.Cases.Any(c => c.BaseMethodName == "greets" && c.Outcome == TestOutcome.Passed),
                string.Join(", ", window.BuildTool.Output));
            Assert.False(session.IsRunning);
        }
        finally
        {
            if (window.Session is { } running)
            {
                await running.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>The gradle-layouts fixture pins exact JDKs (daemon 24, app 22, core 8) this machine need not have:
    /// the copy's pins are relaxed to the JDK on PATH, which compiles the same sources, so the run and debug
    /// exercise Gradle itself rather than the machine's JDK shelf.</summary>
    internal static void RelaxGradleLayoutJdks(string folder)
    {
        int feature = RelaxedJdkFeature();
        string daemonCriteria = Path.Combine(folder, "gradle", "gradle-daemon-jvm.properties");
        Directory.CreateDirectory(Path.GetDirectoryName(daemonCriteria)!);
        File.WriteAllText(daemonCriteria, $"toolchainVersion={feature}\n");
        foreach (string buildFile in new[]
        {
            Path.Combine(folder, "app", "build.gradle.kts"),
            Path.Combine(folder, "core", "build.gradle"),
        })
        {
            if (!File.Exists(buildFile))
            {
                continue;
            }
            string text = File.ReadAllText(buildFile);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"JavaLanguageVersion\.of\(\d+\)", $"JavaLanguageVersion.of({feature})");
            File.WriteAllText(buildFile, text);
        }
    }

    /// <summary>The JDK feature the relaxed copy pins: 26 when a JDK 26 is installed (Gradle's Groovy cannot run
    /// build scripts on a newer JVM than its daemon supports, and this machine's PATH Java is newer), else the
    /// PATH JDK's own feature.</summary>
    private static int RelaxedJdkFeature()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string root in new[]
        {
            Path.Combine(home, ".local", "share", "mise", "installs", "java"),
            Path.Combine(home, ".sdkman", "candidates", "java"),
        })
        {
            if (Directory.Exists(root) && Directory.EnumerateDirectories(root).Any(dir =>
                    Path.GetFileName(dir).Contains("-26", StringComparison.Ordinal)
                    || Path.GetFileName(dir).Contains("26.", StringComparison.Ordinal)
                    || Path.GetFileName(dir).EndsWith("26", StringComparison.Ordinal)))
            {
                return 26;
            }
        }
        int onPath = InstalledJdkFeature();
        return onPath > 26 ? 26 : onPath;
    }

    private static int InstalledJdkFeature()
    {
        if (JdkScanner.OnPath() is { } home)
        {
            string release = Path.Combine(home, "release");
            if (File.Exists(release))
            {
                foreach (string line in File.ReadLines(release))
                {
                    if (line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                    {
                        string version = line["JAVA_VERSION=".Length..].Trim('"');
                        string head = version.Split('.')[0];
                        if (int.TryParse(head, out int major))
                        {
                            return major == 1 ? 8 : major;
                        }
                    }
                }
            }
        }
        int[] known = [.. JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature)];
        return known.Length > 0 ? known.Max() : 21;
    }

    [AvaloniaFact]
    public async Task McpTestsRunWithDebugPausesAtTheBreakpointThenContinues()
    {
        string folder = WorkspaceImportTests.Copy("maven-layouts");
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(folder, "mvnw")))
        {
            File.SetUnixFileMode(Path.Combine(folder, "mvnw"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            const string testRel = "app/src/test/java/example/app/AppTest.java";
            await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = testRel,
                ["line"] = 11,
            });

            ModelContextProtocol.Protocol.CallToolResult debugged = await McpWindowTests.CallAsync(agent, McpTools.TestsRun, new()
            {
                ["filter"] = "example.app.AppTest#greets",
                ["debug"] = true,
            }, TimeSpan.FromMinutes(3));
            JsonElement debugJson = McpWindowTests.Json(debugged);
            string summary = debugJson.GetProperty("summary").GetString() ?? string.Empty;
            Assert.Contains("paused at", summary, StringComparison.Ordinal);
            Assert.Contains("AppTest.java:11", summary, StringComparison.Ordinal);

            ModelContextProtocol.Protocol.CallToolResult continued = await McpWindowTests.CallAsync(agent, McpTools.DebugContinue, new()
            {
                ["waitSeconds"] = 60,
            }, TimeSpan.FromMinutes(2));
            Assert.Equal("idle", McpWindowTests.Json(continued).GetProperty("state").GetString());
            // Idle means the build that ran the test has ended too: the next command is not refused.
            Assert.False(window.Session!.IsRunning);

            await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new()
            {
                ["path"] = testRel,
                ["line"] = 11,
                ["remove"] = true,
            });
            ModelContextProtocol.Protocol.CallToolResult plain = await McpWindowTests.CallAsync(agent, McpTools.TestsRun, new()
            {
                ["filter"] = "example.app.AppTest#greets",
            }, TimeSpan.FromMinutes(3));
            Assert.True(McpWindowTests.Json(plain).GetProperty("passed").GetInt32() >= 1, McpWindowTests.Text(plain));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    // ---- stopping a test debug: during compilation, during attachment, while paused ----

    private async Task<(EditorWindow Window, string Folder, ProjectSession Session, WorkspaceSnapshot Snapshot)> OpenDebugFixtureAsync(
        string fixture, CancellationToken cancel)
    {
        string folder = WorkspaceImportTests.Copy(fixture);
        if (!OperatingSystem.IsWindows())
        {
            foreach (string wrapper in new[] { "mvnw", "gradlew" })
            {
                string path = Path.Combine(folder, wrapper);
                if (File.Exists(path))
                {
                    File.SetUnixFileMode(path,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }
        }
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, cancel);
        ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
        WorkspaceSnapshot snapshot = session.Snapshot ?? await session.ImportAsync(cancel);
        return (window, folder, session, snapshot);
    }

    private static async Task CloseDebugFixtureAsync(EditorWindow window, string folder)
    {
        if (window.Session is { } running)
        {
            await running.CancelAsync();
        }
        window.Close();
        WorkspaceTrust.TakeBack(folder);
        TestFolders.Delete(folder);
    }

    private static async Task<(TestRunResult? Result, bool Cancelled)> AwaitDebugRunAsync(Task<TestRunResult> run, CancellationToken cancel)
    {
        try
        {
            TestRunResult result = await run.WaitAsync(TimeSpan.FromMinutes(3), cancel);
            return (result, result.WasCancelled);
        }
        catch (OperationCanceledException)
        {
            return (null, true);
        }
    }

    [AvaloniaFact]
    public async Task DebugTestStoppedDuringCompilationReleasesTheWorkspace()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(6));
        CancellationToken cancel = limit.Token;
        (EditorWindow window, string folder, ProjectSession session, WorkspaceSnapshot snapshot) =
            await OpenDebugFixtureAsync("maven-layouts", cancel);
        try
        {
            using var stop = new CancellationTokenSource();
            Task<TestRunResult> debugRun = session.DebugTestAsync(
                TestSelector.ForMethod(snapshot.BuildSystem, "app", "example.app.AppTest", "greets"), stop.Token);
            _ = debugRun.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            // The operation is reserved from the start of the debug lifecycle, before any attach: IsRunning
            // already stands while the build compiles, and a second command is refused.
            await Until(() => session.IsRunning, cancel);
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await session.BuildModuleAsync("app", "classes", cancellationToken: cancel));
            stop.Cancel();
            (TestRunResult? result, bool cancelled) = await AwaitDebugRunAsync(debugRun, cancel);
            Assert.True(cancelled || result is null);
            if (result is not null)
            {
                Assert.True(result.WasCancelled);
            }
            Assert.False(session.IsRunning);
            Assert.False(session.IsTestRunActive);
            Assert.False(session.IsDebugging);
        }
        finally
        {
            await CloseDebugFixtureAsync(window, folder);
        }
    }

    [AvaloniaFact]
    public async Task DebugTestStoppedDuringAttachmentReleasesTheWorkspace()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(6));
        CancellationToken cancel = limit.Token;
        (EditorWindow window, string folder, ProjectSession session, WorkspaceSnapshot snapshot) =
            await OpenDebugFixtureAsync("maven-layouts", cancel);
        try
        {
            string testPath = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
            session.Breakpoints.Add(new WayfarerWanderer.App.Debugging.LineBreakpoint(testPath, 10));
            Task<TestRunResult> debugRun = session.DebugTestAsync(
                TestSelector.ForMethod(snapshot.BuildSystem, "app", "example.app.AppTest", "greets"));
            _ = debugRun.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            // The debug loop stands (IsDebugging) from the attach attempt's first moment, well before the
            // session is ready: stop there and expect both sides to be cleaned up promptly.
            await Until(() => session.IsDebugging, cancel);
            await session.CancelAsync();
            (TestRunResult? result, bool cancelled) = await AwaitDebugRunAsync(debugRun, cancel);
            Assert.True(cancelled || result is null);
            Assert.False(session.IsRunning);
            Assert.False(session.IsTestRunActive);
            Assert.False(session.IsDebugging);
            Assert.False(session.IsPaused);
        }
        finally
        {
            await CloseDebugFixtureAsync(window, folder);
        }
    }

    [AvaloniaFact]
    public async Task DebugTestStoppedWhilePausedReleasesTheWorkspace()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(6));
        CancellationToken cancel = limit.Token;
        (EditorWindow window, string folder, ProjectSession session, WorkspaceSnapshot snapshot) =
            await OpenDebugFixtureAsync("maven-layouts", cancel);
        try
        {
            string testPath = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
            session.Breakpoints.Add(new WayfarerWanderer.App.Debugging.LineBreakpoint(testPath, 10));
            Task<TestRunResult> debugRun = session.DebugTestAsync(
                TestSelector.ForMethod(snapshot.BuildSystem, "app", "example.app.AppTest", "greets"));
            _ = debugRun.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            await Until(() => session.IsPaused, cancel);
            await session.CancelAsync();
            (TestRunResult? result, bool cancelled) = await AwaitDebugRunAsync(debugRun, cancel);
            Assert.True(cancelled || result is null, "stopping a paused test debug reports the run cancelled");
            Assert.False(session.IsRunning);
            Assert.False(session.IsTestRunActive);
            Assert.False(session.IsDebugging);
            Assert.False(session.IsPaused);
        }
        finally
        {
            await CloseDebugFixtureAsync(window, folder);
        }
    }

    private static Task Until(Func<bool> holds, CancellationToken cancel, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(holds))] string what = "") =>
        Wait.UntilAsync(holds, what, limit: TimeSpan.FromMinutes(3), cancel: cancel);

    // ---- gutter run marks ----

    [AvaloniaFact]
    public async Task GutterMarksAppearOnTestAndMainFilesUpdateWithOutcomesAndOfferRunAndDebug()
    {
        string folder = WorkspaceImportTests.Copy("maven-layouts");
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(folder, "mvnw")))
        {
            File.SetUnixFileMode(Path.Combine(folder, "mvnw"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(4));
        CancellationToken cancel = limit.Token;
        try
        {
            await window.OpenWorkspaceAsync(folder, cancel);
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");

            string testPath = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
            window.OpenSource(testPath);
            RunMark? classMark = window.RunMarks.Marks.FirstOrDefault(m => m.Kind == RunMarkKind.TestClass);
            RunMark? methodMark = window.RunMarks.Marks.FirstOrDefault(m => m.Kind == RunMarkKind.TestMethod);
            Assert.NotNull(classMark);
            Assert.NotNull(methodMark);
            Assert.Equal("AppTest", classMark.Label);
            Assert.Equal("AppTest.greets()", methodMark.Label);

            string mainPath = Path.Combine(folder, "app", "src", "main", "java", "example", "app", "App.java");
            window.OpenSource(mainPath);
            Assert.Contains(window.RunMarks.Marks, m => m.Kind == RunMarkKind.Main && m.Label == "App.main()");

            // Outcomes recorded by a run recolour the marks (read back through the session the column asks).
            session.RecordTestCases([new JunitCase("example.app.AppTest", "greets", TestOutcome.Failed, "boom")]);
            Assert.Equal(TestOutcome.Failed, session.TestOutcomeFor("example.app.AppTest", "greets"));
            Assert.Equal(TestOutcome.Failed, session.TestOutcomeForClass("example.app.AppTest"));

            // A press on the method mark offers its Run and Debug.
            window.OpenSource(testPath);
            RunMark mark = Assert.Single(window.RunMarks.Marks, m => m.Kind == RunMarkKind.TestMethod);
            GutterAnswer answer = window.RunMarks.Press(new GutterPress(
                new GutterClick(mark.Line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 20));
            Assert.Equal(GutterAnswer.Taken, answer);
            Assert.NotNull(window.RunMarkMenu);
            string[] headers = [.. window.RunMarkMenu!.Items.OfType<MenuItem>().Select(item => item.Header?.ToString() ?? string.Empty)];
            Assert.Equal(["Run 'AppTest.greets()'", "Debug 'AppTest.greets()'", "Profile 'AppTest.greets()'"], headers);

            // Run/Debug at the caret names the test method it stands in.
            window.Editor.GoTo(new TextPosition(10, 0));
            Assert.Equal("Run 'AppTest.greets()'", window.Actions[WayfarerWanderer.App.EditorActions.RunTests].TitleNow?.Invoke());
            Assert.Equal("Debug 'AppTest.greets()'", window.Actions[WayfarerWanderer.App.EditorActions.DebugTests].TitleNow?.Invoke());
            Assert.Equal("AppTest.greets()", window.ResolveCaretTarget()?.Label);
        }
        finally
        {
            if (window.Session is { } running)
            {
                await running.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>The JDK 25 starter's App, a compact source file, has the run mark beside its main, and the mark's Run and
    /// Debug launch the implicit class App.</summary>
    [AvaloniaFact]
    public async Task TheCompactStarterHasARunMarkThatRunsAndDebugsApp()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(4));
        CancellationToken cancel = limit.Token;
        string jdk = NewProjectTests.CompactJdkHome();
        string parent = TestFolders.Create("wayfarer compact mark ");
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "Compact", Destination = Path.Combine(parent, "compact"), GroupId = "com.example",
            ArtifactId = "compact", PackageName = "com.example.compact", JdkHome = jdk,
            Kind = NewProjectKind.Application, Language = NewProjectLanguage.Java, Build = NewProjectBuild.IntelliJ,
            LaunchName = "Run",
        }, cancel);
        WorkspaceTrust.Trust(generated.Destination);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(generated.Destination, cancel);
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
            string source = Path.Combine(generated.Destination, "src", "App.java");
            window.OpenSource(source);
            RunMark mark = Assert.Single(window.RunMarks.Marks);
            Assert.Equal((0, RunMarkKind.Main, "App", "App.main()"), (mark.Line, mark.Kind, mark.ClassName, mark.Label));

            Choose("Run 'App.main()'");
            await Until(() => window.RunTool.Console.Text.Contains("Hello from Compact!", StringComparison.Ordinal), "the program's line");
            await Until(() => !session.IsRunning, "the run to end");

            session.Breakpoints.Add(new WayfarerWanderer.App.Debugging.LineBreakpoint(source, 1));
            Choose("Debug 'App.main()'");
            await Until(() => session.IsPaused, "the breakpoint");
            Assert.Equal("main:2, App", window.DebugTool.Frames[0]);
            await session.ResumeAsync(debug => debug.ContinueAsync());
            await Until(() => !session.IsRunning, "the debugged program to end");

            // Both took the starter's own configuration, whose main class is App, rather than adding another.
            Assert.Equal("App", Assert.Single(await session.Launches.ListAsync(cancel)).MainClass);
        }
        finally
        {
            if (window.Session is { } running)
            {
                await running.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(generated.Destination);
            TestFolders.Delete(parent);
        }

        void Choose(string header)
        {
            RunMark mark = Assert.Single(window.RunMarks.Marks);
            window.RunMarks.Press(new GutterPress(
                new GutterClick(mark.Line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 20));
            MenuItem item = Assert.Single(window.RunMarkMenu!.Items.OfType<MenuItem>(), item => item.Header as string == header);
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            window.RunMarkMenu?.Close();
        }

        Task Until(Func<bool> condition, string what) => Wait.UntilAsync(condition, what,
            () => $"{window.DebugTool.Status}\n{string.Join("\n", window.BuildTool.Output)}\n{window.RunTool.Console.Text}",
            TimeSpan.FromMinutes(2), cancel: cancel);
    }

    // ---- linked builds ----

    /// <summary>The test of one name in two linked builds, run under the debugger by an agent: it stops in the file of the build that was named, on that build's JDK, folder and class
    /// path; what either came to is not told of the other's; and a test of a build whose link is gone is not run in the one that is left.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task ATestOfEachLinkedCoreIsRunAndDebuggedInItsOwnBuild() => RealBuilds.InAsync(async (root, state) =>
    {
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(root, jdks[0], jdks[1]);
        EditorWindow window = await RealBuilds.OpenAsync(root, state, link: true, "desktop", "server");
        try
        {
            ProjectSession session = window.Session!;
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string Test(string build) => $"{build}/core/src/test/java/example/MainTest.java";
            int line = Array.FindIndex(File.ReadAllLines(Path.Combine(root, Test("server"))), text => text.Contains("String says", StringComparison.Ordinal)) + 1;
            Dictionary<string, TestSelector> selected = [];
            foreach (string build in new[] { "desktop", "server" })
            {
                JvmOwnerKey owner = RealBuilds.Owner(session.Linked, root, build);
                selected[build] = TestSelector.ForMethod(owner.System, "core", "example.MainTest", "says") with { Owner = owner };
                await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new() { ["path"] = Test(build), ["line"] = line });
            }
            foreach ((string build, string other, int jdk) in new[] { ("server", "desktop", jdks[1]), ("desktop", "server", jdks[0]) })
            {
                int others = RealBuilds.Ran(root, other), own = RealBuilds.Ran(root, build);
                JsonElement stopped = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.TestsRun,
                    new() { ["module"] = $"core ({build})", ["filter"] = "example.MainTest#says", ["debug"] = true }, TimeSpan.FromMinutes(3)));
                Assert.Contains($"MainTest.java:{line}", stopped.GetProperty("summary").GetString(), StringComparison.Ordinal);
                Assert.True(PathNames.Same(session.LastPause!.Frames[0].Path!, Path.Combine(root, Test(build).Replace('/', Path.DirectorySeparatorChar))), session.LastPause.Frames[0].Path);
                JsonElement version = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.DebugEvaluate, new() { ["expression"] = "Runtime.version().feature()" }));
                Assert.Equal(jdk.ToString(System.Globalization.CultureInfo.InvariantCulture), version.GetProperty("value").GetString());
                // Held at the breakpoint nothing has come of it yet, so that what is waited for is a change.
                TestOutcome? Came() => session.TestOutcomeFor("example.MainTest", "says", "core", owner: selected[build].Owner);
                Assert.Equal((true, null, false), (session.IsRunning, Came(), File.Exists(Path.Combine(root, build, "core", "seen.txt"))));
                await McpWindowTests.CallAsync(agent, McpTools.DebugContinue, new() { ["waitSeconds"] = 60 }, TimeSpan.FromMinutes(2));
                await Wait.UntilAsync(() => !session.IsRunning && Came() is not null, "the build that ran the test to end", limit: TimeSpan.FromMinutes(1));
                RealBuilds.Is(RealBuilds.Said(File.ReadAllText(Path.Combine(root, build, "core", "seen.txt")), "test"), session.Linked, root, build, other, jdk, "test");
                Assert.Equal((true, others), (RealBuilds.Ran(root, build) > own, RealBuilds.Ran(root, other)));
                Assert.Equal(TestOutcome.Passed, session.TestOutcomeFor("example.MainTest", "says", "core", owner: selected[build].Owner));
                if (build == "server") Assert.Null(session.TestOutcomeFor("example.MainTest", "says", "core", owner: selected["desktop"].Owner));
            }

            Assert.Null(await RealBuilds.UnlinkAsync(session.Linked, root, "server"));
            int left = RealBuilds.Ran(root, "desktop");
            Assert.NotEqual(0, (await session.RunTestsAsync(selected["server"], cancellationToken: Cancel)).ExitCode);
            Assert.Contains("The build in server is not linked now", string.Join('\n', window.BuildTool.Output), StringComparison.Ordinal);
            Assert.Equal(left, RealBuilds.Ran(root, "desktop"));
            Assert.Equal(0, (await session.RunTestsAsync(selected["desktop"], cancellationToken: Cancel)).ExitCode);
            Assert.Equal(left + 1, RealBuilds.Ran(root, "desktop"));
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }
    });
}
