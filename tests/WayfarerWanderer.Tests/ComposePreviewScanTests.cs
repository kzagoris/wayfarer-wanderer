using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A Kotlin file's <c>@Preview</c> functions as Wayfarer reads them from its text (the annotation is not kept in
/// the classes), the class they compile onto, the request the Compose previewer reads (its golden line under
/// <c>jvm/compose-previewer/protocol</c>), and the Gradle commands of Run with Compose Hot Reload.</summary>
public sealed class ComposePreviewScanTests
{
    private const string Previews = """"
        @file:Suppress("unused")

        package app.ui

        import androidx.compose.runtime.Composable
        import androidx.compose.ui.tooling.preview.Preview

        /* @Preview in a comment /* nested @Preview */ still a comment */
        private const val Words = "@Preview fun NotOne() {}"

        @Preview
        @Composable
        fun RowsLight() {
            Rows()
        }

        @Preview(name = "Dark, wide", widthDp = 360, heightDp = 120, showBackground = true, backgroundColor = 0xFF101418)
        @Preview("Plain")
        @Composable
        private fun RowsDark() {
            Rows()
        }

        @org.jetbrains.compose.ui.tooling.preview.Preview
        @Composable
        internal fun Qualified() = Rows()

        @Preview
        @Composable
        fun Named(title: String) {
        }

        class Holder {
            @Preview
            @Composable
            fun Inside() {}
        }

        val raw = """
        @Preview
        fun InRaw() {}
        """

        @Composable
        fun Rows() {
        }

        """";

    [Fact]
    public void TopLevelPreviewsAreFoundWithTheirArgumentsAndLines()
    {
        ComposePreviewFile file = ComposePreviews.Scan(Previews, "/work/app/src/main/kotlin/app/ui/RowsPreviews.kt");

        Assert.Equal("app.ui.RowsPreviewsKt", file.ClassName);
        Assert.Equal(["RowsLight", "RowsDark · Dark, wide", "RowsDark · Plain", "Qualified", "Named"], file.Previews.Select(p => p.Label));

        ComposePreviewFunction light = file.Previews[0];
        Assert.Equal(Line("@Preview\n@Composable\nfun RowsLight"), light.Line);
        Assert.Null(light.WidthDp);
        Assert.Null(light.Background);
        Assert.False(light.TakesParameters);

        ComposePreviewFunction dark = file.Previews[1];
        Assert.Equal(360, dark.WidthDp);
        Assert.Equal(120, dark.HeightDp);
        Assert.Equal(0xFF101418L, dark.Background);
        Assert.Null(file.Previews[2].Background);
        Assert.Null(file.Previews[2].WidthDp);
        Assert.True(file.Previews[4].TakesParameters);

        // The text of a preview runs from its annotation to the next top-level line.
        Assert.True(light.Start < light.End);
        Assert.StartsWith("@Preview", Previews[light.Start..], StringComparison.Ordinal);
        Assert.Contains("Rows()", Previews[light.Start..light.End], StringComparison.Ordinal);
        Assert.DoesNotContain("RowsDark", Previews[light.Start..light.End], StringComparison.Ordinal);
    }

    [Fact]
    public void AJvmNameNamesTheClassAndAFileWithoutAPackageHasItsBareName()
    {
        Assert.Equal("app.Screens", ComposePreviews.Scan("@file:JvmName(\"Screens\")\npackage app\n\n@Preview\n@Composable\nfun A() {}\n", "/w/main.kt").ClassName);
        Assert.Equal("MainKt", ComposePreviews.Scan("@Preview\n@Composable\nfun A() {}\n", "/w/main.kt").ClassName);
        Assert.Empty(ComposePreviews.Scan("fun main() {}\n", "/w/Main.kt").Previews);
        Assert.False(ComposePreviews.MayHavePreviews("fun main() {}\n"));
    }

    [Fact]
    public void TheRequestIsWrittenAsThePreviewerReadsIt()
    {
        ComposePreviewRequest request = new()
        {
            Sequence = 7,
            Batch = 3,
            Path = "/work/app/src/main/kotlin/app/Previews.kt",
            Xaml = string.Empty,
            Scale = 1.5,
            ClassName = "app.PreviewsKt",
            Function = "RowsDark",
            WidthDp = 360,
            Background = 0xFFFFFFFFL,
        };
        string expected = File.ReadAllText(Repo.At("jvm", "compose-previewer", "protocol", "request.json")).Trim();
        string actual = JsonSerializer.Serialize(request, PeerJson.Of<ComposePreviewRequest>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}\nactual   {actual}");
    }

    [Fact]
    public void ThePreviewerRunsHeadlessOnTheModulesJdkWithItsClasspath()
    {
        string root = Path.Combine(Path.GetTempPath(), "wayfarer-compose");
        string jdk = Path.Combine(root, "jdk");
        string jar = Path.Combine(root, "compose-previewer.jar");
        string compose = Path.Combine(root, "desktop-jvm-linux-x64-1.12.1.jar");
        JvmModule module = Module(root, [compose], []);
        (System.Diagnostics.ProcessStartInfo? start, string? whyNot) = ComposePreviewer.Command(module, jar);
        Assert.Null(whyNot);
        Assert.Equal(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), start!.FileName);
        Assert.Equal([.. HelperFolders.JvmOptions(), "-Djava.awt.headless=true", "-cp", jar + Path.PathSeparator + compose, ComposePreviewer.MainClass], start.ArgumentList);
        Assert.Equal(root, start.WorkingDirectory);
    }

    [Fact]
    public void HotReloadRunsTheModulesHotRunWithTheMainClassAndReloadsWithItsReload()
    {
        string root = TestFolders.Create("wayfarer-hot-");
        try
        {
            File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"), string.Empty);
            string runtime = Path.Combine("caches", "androidx.compose.runtime", "runtime-desktop", "1.12.1", "runtime-desktop-1.12.1.jar");
            JvmModule gui = Module(Path.Combine(root, "gui"), [runtime], [new JvmSourceRoot(Path.Combine(root, "gui", "src", "main", "kotlin"), JvmSourceKind.MainKotlin)]) with { Id = ":gui", Name = "gui" };
            JvmModule plain = Module(Path.Combine(root, "core"), [Path.Combine("caches", "kotlin-stdlib-2.4.21.jar")], []) with { Id = ":core", Name = "core" };
            JvmModule kmp = gui with { SourceSets = [HandModels.MainSet("app", [new JvmSourceRoot(Path.Combine(root, "gui", "src", "jvmMain", "kotlin"), JvmSourceKind.MainKotlin)], [runtime], [runtime])] };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), gui.RuntimeToolchain, [gui, plain]);

            Assert.True(ComposeHotReload.UsesCompose(gui));
            Assert.False(ComposeHotReload.UsesCompose(plain));
            Assert.Equal(ComposeHotReload.RunTask, ComposeHotReload.RunTaskOf(gui));
            Assert.Equal(ComposeHotReload.MultiplatformRunTask, ComposeHotReload.RunTaskOf(kmp));

            List<string> run = [.. ComposeHotReload.RunCommand(JvmTarget.To(snapshot, gui), "app.MainKt", ["--fast", "two words"]).ArgumentList];
            int task = run.IndexOf(":gui:hotRun");
            Assert.True(task >= 0, string.Join(' ', run));
            // Gradle reads its own options (--console=plain) wherever they are, and the task's after the task.
            Assert.True(run.IndexOf("--mainClass=app.MainKt") > task, string.Join(' ', run));
            Assert.True(run.IndexOf("--args=--fast \"two words\"") > task, string.Join(' ', run));

            List<string> reload = [.. ComposeHotReload.ReloadCommand(JvmTarget.To(snapshot, gui)).ArgumentList];
            Assert.Contains(":gui:reload", reload);
            Assert.DoesNotContain(reload, argument => argument.StartsWith("--mainClass", StringComparison.Ordinal));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    private static JvmModule Module(string root, IReadOnlyList<string> runtime, IReadOnlyList<JvmSourceRoot> sources) =>
        new("app", "app", root, new JvmToolchain(null, null, null),
            new JvmToolchain(null, null, null), new JvmToolchain(Path.Combine(Path.GetTempPath(), "wayfarer-compose", "jdk"), 21, "Temurin"), [], []) { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", sources, runtime, runtime)] };

    private static int Line(string start) => Previews[..Previews.IndexOf(start, StringComparison.Ordinal)].Count(c => c == '\n') + 1;
}
