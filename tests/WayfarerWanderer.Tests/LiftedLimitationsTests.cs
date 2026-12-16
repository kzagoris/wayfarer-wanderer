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
        string root = TestFolders.Create("wayfarer-lifted-");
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
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public void DiagnosticsPopulateEditorMarkersProblemsWindowAndStatusBar()
    {
        string root = TestFolders.Create("wayfarer-diag-");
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
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void FileIndexKeepsSourcePackagesNamedTargetOrBuildWhileSkippingTopLevelOutputs()
    {
        string root = TestFolders.Create("wayfarer-index-");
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
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void MavenLocalRepositoryIgnoresCommentedOutSettingsXmlTag()
    {
        string home = TestFolders.Create("wayfarer-m2-");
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
            TestFolders.Delete(home);
        }
    }

    [Fact]
    public void ALibrarysSourcesAreFoundBesideItAndInGradlesCache()
    {
        string root = TestFolders.Create("wayfarer-idea-sources-");
        try
        {
            string Made(params string[] path)
            {
                string file = Path.Combine([root, .. path]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "");
                return file;
            }
            string jar = Made("lib", "demo-1.0.jar"), sources = Made("lib", "demo-1.0-sources.jar");
            Assert.Equal(sources, JdtWorkspaceModels.Sources(jar));
            Assert.Null(JdtWorkspaceModels.Sources(Made("lib", "bare-1.0.jar")));
            // Gradle keeps each file in a folder named by its hash.
            string cached = Made("files-2.1", "example", "demo", "1.0", "aa", "demo-1.0.jar");
            Assert.Null(JdtWorkspaceModels.Sources(cached));
            string cachedSources = Made("files-2.1", "example", "demo", "1.0", "bb", "demo-1.0-sources.jar");
            Assert.Equal(cachedSources, JdtWorkspaceModels.Sources(cached));
        }
        finally
        {
            TestFolders.Delete(root);
        }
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
