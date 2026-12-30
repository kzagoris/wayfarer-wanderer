using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.Tests;

/// <summary>Tests run with coverage by the projects' own wrappers, with JaCoCo's agent and its report tool.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class CoverageRunTests
{
    private const string Grades = """
        package example.app;

        public final class Grades {
            public static String of(int points) {
                if (points > 50) {
                    return "pass";
                }
                return "fail";
            }

            static int never() {
                return 1;
            }
        }
        """;

    [AvaloniaFact]
    public async Task MavenTestsAreRunWithCoverage()
    {
        string folder = WorkspaceImportTests.Copy("maven-layouts");
        string pom = Path.Combine(folder, "app", "pom.xml");
        File.WriteAllText(pom, File.ReadAllText(pom).Replace("release>22<", $"release>{TestRun.GradleJava}<", StringComparison.Ordinal));
        await RunsWithCoverage(folder, "mvnw");
    }

    /// <summary>A project that applies JaCoCo itself: its agent and Wayfarer's would read each other's changed classes.</summary>
    [AvaloniaFact]
    public async Task GradleTestsAreRunWithCoverageWhereTheProjectHasJacocoToo()
    {
        string folder = GradleLayouts.CopyForAJdkThatIsHere().Root;
        string script = Path.Combine(folder, "app", "build.gradle.kts");
        File.WriteAllText(script, File.ReadAllText(script).Replace("    application\n", "    application\n    jacoco\n", StringComparison.Ordinal));
        await RunsWithCoverage(folder, "gradlew");
    }

    private static async Task RunsWithCoverage(string folder, string wrapper)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(folder, wrapper), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        string source = Path.Combine(folder, "app", "src", "main", "java", "example", "app", "Grades.java");
        string test = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
        File.WriteAllText(source, Grades.ReplaceLineEndings("\n"));
        File.WriteAllText(test, File.ReadAllText(test).Replace("    @Test\n    void greets() {",
            "    @Test\n    void passes() {\n        assertEquals(\"pass\", Grades.of(80));\n    }\n\n    @Test\n    void greets() {", StringComparison.Ordinal));
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(8));
        CancellationToken cancel = limit.Token;
        try
        {
            await window.OpenWorkspaceAsync(folder, cancel);
            ProjectSession session = window.Session!;
            WorkspaceSnapshot snapshot = session.Snapshot ?? await session.ImportAsync(cancel);
            window.OpenSource(source);
            TestRunResult ran = await session.RunTestsWithCoverageAsync(TestSelector.ForMethod(snapshot.BuildSystem, "app", "example.app.AppTest", "passes"), cancel);
            string said = string.Join("\n", window.BuildTool.Output);
            Assert.True(ran.ExitCode == 0, said);
            Assert.Contains(ran.Cases, one => one.BaseMethodName == "passes" && one.Outcome == TestOutcome.Passed);
            await Wait.UntilAsync(() => session.Coverage is not null, cancel: cancel);
            CoverageReport report = session.Coverage!;
            Assert.Equal("AppTest.passes()", report.Title);

            // The module tested and the one it is built with, whose code this test runs none of; no test class.
            Assert.Equal(["app", "core"], report.Modules.Select(module => module.Name).Order(StringComparer.Ordinal));
            CoverageClass[] classes = [.. report.Modules.SelectMany(module => module.Packages).SelectMany(package => package.Classes)];
            Assert.DoesNotContain(classes, one => one.Name == "AppTest");
            Assert.Equal(0, classes.Single(one => one.Name == "Greeting").Lines.Covered);
            CoverageClass grades = classes.Single(one => one.Name == "Grades");
            Assert.True(PathNames.Same(source, grades.Path!), grades.Path);
            Assert.Equal(new CoverageCount(1, 1), grades.Branches);

            // The open file's lines, as they are marked: the condition in part, one way taken, the other and the unused method not.
            Assert.Equal([LineCoverage.Partial, LineCoverage.Covered, LineCoverage.Missed, LineCoverage.Missed],
                new[] { 4, 5, 7, 11 }.Select(line => window.Splits.Active.Coverage.Marks!.At(line)!.Value.State));
            Assert.False(session.IsRunning);
            // The recording is read and gone.
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(folder, ".wayfarer", "coverage")));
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
}
