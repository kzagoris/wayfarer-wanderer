using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Editor;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Regression tests for lifted limitations: live LSP diagnostics, language-aware comment markers,
/// ToolDock settings, FileIndex source-package preservation, Maven sources &amp; JavaSE-1.8, and TestToolWindow summaries.</summary>
public sealed class LiftedLimitationsTests
{
    [AvaloniaFact]
    public void EditorAppliesLanguageCommentsAndToolDockSettings()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-lifted-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string xml = Path.Combine(root, "pom.xml");
            string yaml = Path.Combine(root, "application.yml");
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(xml, "<project />\n");
            File.WriteAllText(yaml, "server:\n  port: 8080\n");
            File.WriteAllText(java, "class Main {}\n");

            window.OpenSource(xml);
            Assert.Null(window.Editor.LineCommentPrefix);
            Assert.Equal(("<!--", "-->"), window.Editor.BlockComment);

            window.OpenSource(yaml);
            Assert.Equal("#", window.Editor.LineCommentPrefix);
            Assert.Null(window.Editor.BlockComment);

            window.OpenSource(java);
            Assert.Equal("//", window.Editor.LineCommentPrefix);
            Assert.Equal(("/*", "*/"), window.Editor.BlockComment);

            window.SettingsKept.Update(s => s with
            {
                ToolWindowLook = ToolWindowLook.TitledTabs,
                ClosedToolWindows = ClosedToolWindows.LeaveStripe,
            });
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.ToolDock.TitledTabs);
            Assert.True(window.ToolDock.ClosesOffStripe);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void DiagnosticsPopulateEditorMarkersProblemsWindowAndStatusBar()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {\n    int x = missing;\n}\n");
            window.OpenSource(java);

            Assert.Equal("✓", window.ProblemsShown);

            JsonElement payload = JsonDocument.Parse($$"""
                {
                  "uri": "{{new Uri(java).AbsoluteUri}}",
                  "diagnostics": [
                    {
                      "range": { "start": { "line": 1, "character": 12 }, "end": { "line": 1, "character": 19 } },
                      "severity": 1,
                      "code": "536870913",
                      "message": "missing cannot be resolved to a variable"
                    },
                    {
                      "range": { "start": { "line": 1, "character": 8 }, "end": { "line": 1, "character": 9 } },
                      "severity": 2,
                      "tags": [1],
                      "message": "The value of the local variable x is not used"
                    }
                  ]
                }
                """).RootElement;

            var parsed = JvmDiagnostic.ParseNotification(payload);
            Assert.NotNull(parsed);
            window.ApplyDiagnostics(parsed.Value.Path, parsed.Value.Diagnostics, parsed.Value.Version);

            Assert.Equal(2, window.ProblemsTool.Items.Count);
            Assert.Equal((1, 1), window.ProblemsTool.Counts);
            Assert.Equal("1E  1W", window.ProblemsShown);
            Assert.Equal(2, window.Editor.Decorations.Markers.Count);
            // Markers are ordered by start offset: unused 'x' (col 8) precedes unresolved 'missing' (col 12).
            Assert.Equal(MarkerKind.Unnecessary, window.Editor.Decorations.Markers[0].Kind);
            Assert.Equal(MarkerKind.Error, window.Editor.Decorations.Markers[1].Kind);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FileIndexKeepsSourcePackagesNamedTargetOrBuildWhileSkippingTopLevelOutputs()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-index-").FullName;
        try
        {
            string pkgFile = Path.Combine(root, "src", "main", "java", "com", "example", "target", "Target.java");
            string buildPkgFile = Path.Combine(root, "src", "main", "java", "com", "example", "build", "Builder.java");
            string outputFile = Path.Combine(root, "target", "classes", "Target.class");
            Directory.CreateDirectory(Path.GetDirectoryName(pkgFile)!);
            Directory.CreateDirectory(Path.GetDirectoryName(buildPkgFile)!);
            Directory.CreateDirectory(Path.GetDirectoryName(outputFile)!);
            File.WriteAllText(pkgFile, "package com.example.target; class Target {}");
            File.WriteAllText(buildPkgFile, "package com.example.build; class Builder {}");
            File.WriteAllText(outputFile, "");

            FileIndex index = FileIndex.Of(root, TestContext.Current.CancellationToken);
            Assert.Contains(index.Files, p => p.EndsWith("Target.java", StringComparison.Ordinal));
            Assert.Contains(index.Files, p => p.EndsWith("Builder.java", StringComparison.Ordinal));
            Assert.DoesNotContain(index.Files, p => p.EndsWith("Target.class", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void MavenLocalRepositoryIgnoresCommentedOutSettingsXmlTag()
    {
        string home = Directory.CreateTempSubdirectory("wayfarer-m2-").FullName;
        try
        {
            string m2 = Directory.CreateDirectory(Path.Combine(home, ".m2")).FullName;
            File.WriteAllText(Path.Combine(m2, "settings.xml"), """
                <settings>
                  <!-- <localRepository>/path/to/local/repo</localRepository> -->
                </settings>
                """);
            Assert.Equal(Path.Combine(m2, "repository"), MavenCentral.LocalRepository(home));
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    [Fact]
    public void IdeaLanguageSettingsAttachesSiblingSourcesAndUsesJavaSe18ForJava8()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-idea-sources-").FullName;
        try
        {
            string jar = Path.Combine(root, "demo-1.0.jar");
            string sources = Path.Combine(root, "demo-1.0-sources.jar");
            File.WriteAllText(jar, "");
            File.WriteAllText(sources, "");

            WorkspaceSnapshot snapshot = new(
                1,
                root,
                JvmBuildSystem.Idea,
                Path.Combine(root, "app.iml"),
                new JvmToolchain(root, 21, "temurin"),
                [
                    new JvmModule(
                        Id: "app",
                        Name: "app",
                        Root: root,
                        SourceRoots: [new JvmSourceRoot(Path.Combine(root, "src"), JvmSourceKind.MainJava)],
                        Classpath: new JvmClasspath([jar], [], [Path.Combine(root, "out")]),
                        ImportToolchain: new JvmToolchain(root, 21, "temurin"),
                        CompileToolchain: new JvmToolchain(root, 8, "temurin"),
                        RuntimeToolchain: new JvmToolchain(root, 8, "temurin"),
                        Tasks: ["classes"],
                        MainClasses: []),
                ]);

            string libsJson = JsonSerializer.Serialize(IdeaLanguageSettings.ReferencedLibraries(snapshot));
            Assert.Contains("demo-1.0-sources.jar", libsJson, StringComparison.Ordinal);

            string runtimesJson = JsonSerializer.Serialize(IdeaLanguageSettings.Runtimes(snapshot));
            Assert.Contains("JavaSE-1.8", runtimesJson, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuildJdksEmitsPlainFeatureToolchainsPerVendor()
    {
        Jdk[] table =
        [
            new("temurin-17", "/jdks/temurin-17", "17.0.12", 17, "Eclipse Adoptium", JdkOrigin.Detected),
            new("corretto-17", "/jdks/corretto-17", "17.0.10", 17, "Amazon Corretto", JdkOrigin.Detected),
        ];
        string xml = BuildJdks.MavenToolchains(table, null);
        Assert.Contains("<version>17</version>\n      <vendor>temurin</vendor>", xml, StringComparison.Ordinal);
        Assert.Contains("<version>17</version>\n      <vendor>corretto</vendor>", xml, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void TestToolWindowSummarizesOutcomesAndDetails()
    {
        TestToolWindow tool = new();
        TestRunResult result = new(
            Guid.NewGuid(),
            "/workspace",
            new TestSelector(JvmBuildSystem.Maven, "app", string.Empty),
            ExitCode: 1,
            Cases:
            [
                new JunitCase("demo.AppTest", "passes", TestOutcome.Passed, null, null, null),
                new JunitCase("demo.AppTest", "fails", TestOutcome.Failed, "AssertionError: expected 1", "/workspace/AppTest.java", 42),
            ],
            WasCancelled: false);

        tool.Show(result);
        Assert.Equal("1 failed, 1 passed", tool.Summary);
        Assert.Contains("AssertionError: expected 1", tool.SelectedDetail, StringComparison.Ordinal);
        Assert.Contains("/workspace/AppTest.java:42", tool.SelectedDetail, StringComparison.Ordinal);
    }
}
