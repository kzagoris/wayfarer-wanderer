using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Compose;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Takes the landing page's exact-width 1× and 2× screenshots as crisp PNG frames for
/// <c>tools/site-pictures.py</c> to encode as lossless WebP under <c>site/static/img/</c> (and <c>docs/readme/</c>),
/// matching the site's <c>.wrap</c> (1152px) and Bento card (568px) widths 1:1 so the browser never resamples UI text.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SitePicturesTests
{
    private const string PicturesVariable = "WAYFARER_SITE_PICTURES";

    // Exact desktop CSS container widths in site/assets/css/standard.css (.wrap = 76rem - 4rem = 1152px).
    private const int FullWidth = 1152;
    private const int HeroHeight = 702;
    private const int DesignerHeight = 600;
    private const int BentoWidth2x = 1136; // 568px CSS card × 2x DPR = exact 1:1 on 2x screens
    private const int BentoHeight2x = 696; // 348px CSS height × 2x DPR

    public static bool TakePictures => Environment.GetEnvironmentVariable(PicturesVariable) is { Length: > 0 };

    private const string DebuggerMain = """
        package example;

        import java.util.List;

        public class Main {
            public static void main(String[] args) {
                var names = List.of("Wayfarer", "Wanderer");
                for (String name : names) {
                    String line = GreetingKt.message(name);
                    System.out.println(line);
                }
            }
        }
        """;

    private const string ProblemsMain = """
        package example;

        import java.util.List;
        import java.util.Map;

        public class Main {
            public static void main(String[] args) {
                var names = List.of("Wayfarer", "Wanderer");
                for (String name : names) {
                    String line = GreetingKt.message(name);
                    System.out.println(lines);
                }
            }
        }
        """;

    private const string ConverterFxml = """
        <?xml version="1.0" encoding="UTF-8"?>

        <?import java.lang.String?>
        <?import javafx.collections.FXCollections?>
        <?import javafx.geometry.Insets?>
        <?import javafx.scene.control.*?>
        <?import javafx.scene.layout.*?>

        <VBox xmlns="http://javafx.com/javafx" xmlns:fx="http://javafx.com/fxml"
              fx:controller="example.wanderer.MainController" spacing="12" styleClass="main-view"
              stylesheets="@styles.css" prefWidth="380">
            <padding>
                <Insets top="20" right="20" bottom="20" left="20"/>
            </padding>
            <Label text="Temperature Converter" styleClass="title"/>
            <HBox spacing="8">
                <TextField fx:id="celsiusField" promptText="Value (e.g. 25)" HBox.hgrow="ALWAYS"/>
                <ComboBox fx:id="directionBox" value="Celsius → Fahrenheit" prefWidth="190">
                    <items><FXCollections fx:factory="observableArrayList">
                        <String fx:value="Celsius → Fahrenheit"/><String fx:value="Fahrenheit → Celsius"/>
                    </FXCollections></items></ComboBox></HBox>
            <Button fx:id="convertBtn" text="Convert" defaultButton="true" maxWidth="Infinity" onAction="#onConvert"/>
            <Label fx:id="resultLabel" text="Result: 25.00 °C = 77.00 °F" styleClass="result" maxWidth="Infinity"/>
        </VBox>
        """;

    private const string ConverterCss = """
        .main-view {
            -fx-background-color: #f6f8fa;
            -fx-font-family: "Segoe UI", system-ui, sans-serif;
            -fx-font-size: 13px;
        }
        .title {
            -fx-font-size: 17px;
            -fx-font-weight: bold;
            -fx-text-fill: #1b2430;
        }
        .result {
            -fx-background-color: #eef4f7;
            -fx-border-color: #d6e2e8;
            -fx-border-radius: 5;
            -fx-background-radius: 5;
            -fx-padding: 10 12 10 12;
            -fx-text-fill: #1b2430;
        }
        """;

    private const string ConverterController = """
        package example.wanderer;

        import javafx.fxml.FXML;
        import javafx.scene.control.Button;
        import javafx.scene.control.ComboBox;
        import javafx.scene.control.Label;
        import javafx.scene.control.TextField;

        public class MainController {
            @FXML private TextField celsiusField;
            @FXML private ComboBox<String> directionBox;
            @FXML private Button convertBtn;
            @FXML private Label resultLabel;

            @FXML
            private void onConvert() {
                resultLabel.setText("Result: 25.00 °C = 77.00 °F");
            }
        }
        """;

    private const string ComposeSettingsGradle = """
        pluginManagement {
            repositories {
                google()
                mavenCentral()
                gradlePluginPortal()
            }
        }
        dependencyResolutionManagement {
            repositories {
                google()
                mavenCentral()
            }
        }
        rootProject.name = "trail-notes"
        """;

    private const string ComposeBuildGradle = """
        plugins {
            kotlin("jvm") version "2.4.20"
            kotlin("plugin.compose") version "2.4.20"
            id("org.jetbrains.compose") version "1.12.1"
        }

        java {
            sourceCompatibility = JavaVersion.VERSION_21
            targetCompatibility = JavaVersion.VERSION_21
        }

        kotlin {
            compilerOptions {
                jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_21)
            }
        }

        dependencies {
            implementation(compose.desktop.currentOs)
            implementation(compose.material3)
            implementation(compose.components.uiToolingPreview)
        }

        compose.desktop {
            application {
                mainClass = "example.trail.TrailCardsKt"
            }
        }
        """;

    private const string ComposeTrailCardsKt = """
        package example.trail

        import androidx.compose.foundation.layout.*
        import androidx.compose.foundation.shape.RoundedCornerShape
        import androidx.compose.material3.*
        import androidx.compose.runtime.Composable
        import androidx.compose.ui.Alignment
        import androidx.compose.ui.Modifier
        import androidx.compose.ui.graphics.Color
        import androidx.compose.ui.text.font.FontWeight
        import androidx.compose.ui.tooling.preview.Preview
        import androidx.compose.ui.unit.dp

        @Preview(name = "Light", widthDp = 340, heightDp = 148, showBackground = true)
        @Composable
        fun TrailSummaryLight() = TrailSummaryCard(dark = false)

        @Preview(name = "Dark", widthDp = 340, heightDp = 148, showBackground = true, backgroundColor = 0xFF121820)
        @Composable
        fun TrailSummaryDark() = TrailSummaryCard(dark = true)

        @Composable
        fun TrailSummaryCard(dark: Boolean) {
            val scheme = if (dark) {
                darkColorScheme(
                    primary = Color(0xFFFFBE50),
                    onPrimary = Color(0xFF1B1406),
                    surface = Color(0xFF1A232D),
                    onSurface = Color(0xFFF1F5F8),
                    surfaceVariant = Color(0xFF24313E),
                    onSurfaceVariant = Color(0xFFA9B7C4),
                )
            } else {
                lightColorScheme(
                    primary = Color(0xFF103D40),
                    onPrimary = Color(0xFFFFFFFF),
                    surface = Color(0xFFF6F8FA),
                    onSurface = Color(0xFF17212B),
                    surfaceVariant = Color(0xFFE7EEF2),
                    onSurfaceVariant = Color(0xFF4B5C6B),
                )
            }
            MaterialTheme(colorScheme = scheme) {
                Surface(modifier = Modifier.fillMaxSize().padding(10.dp), shape = RoundedCornerShape(12.dp), tonalElevation = 2.dp) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                            Text("Ridge Loop · 14.2 km", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                            Surface(color = MaterialTheme.colorScheme.surfaceVariant, shape = RoundedCornerShape(6.dp)) {
                                Text("620 m", style = MaterialTheme.typography.labelMedium, modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp))
                            }
                        }
                        Text("Clear ridge weather · 4h 15m moving time", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Button(onClick = {}, contentPadding = PaddingValues(horizontal = 14.dp, vertical = 6.dp)) { Text("Start") }
                            OutlinedButton(onClick = {}, contentPadding = PaddingValues(horizontal = 14.dp, vertical = 6.dp)) { Text("Export GPX") }
                        }
                    }
                }
            }
        }
        """;

    [AvaloniaFact(SkipUnless = nameof(TakePictures), Skip = "Set WAYFARER_SITE_PICTURES to a folder to take the site's pictures.")]
    public async Task TakeSitePictures()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string folder = Environment.GetEnvironmentVariable(PicturesVariable)!;
        Directory.CreateDirectory(folder);
        HashSet<string> only = (Environment.GetEnvironmentVariable("WAYFARER_SITE_ONLY") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Want(string name) => only.Count == 0 || only.Contains(name);

        if (Want("debugger") || Want("problems") || Want("project-structure"))
        {
            await CaptureMavenPicturesAsync(folder, Want, cancel);
        }
        if (Want("fxml-designer"))
        {
            await CaptureFxmlDesignerAsync(folder, cancel);
        }
        if (Want("compose-preview"))
        {
            await CaptureComposePreviewAsync(folder, cancel);
        }
        if (Want("new-project"))
        {
            await CaptureNewProjectAsync(folder);
        }
    }

    private static async Task CaptureMavenPicturesAsync(string folder, Func<string, bool> want, CancellationToken cancel)
    {
        string temp = TestFolders.Create("wayfarer-site-maven-");
        string maven = Path.Combine(temp, "maven");
        CopyFolder(Repo.At("tests", "fixtures", "jvm", "maven"), maven);
        string mainJava = Path.Combine(maven, "app", "src", "main", "java", "example", "Main.java");
        File.WriteAllText(mainJava, DebuggerMain.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        WorkspaceTrust.Trust(maven);

        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
            window.Width = FullWidth;
            window.Height = HeroHeight;
            window.Show();
            await window.OpenWorkspaceAsync(maven, cancel);
            window.TrustBanner.IsVisible = false;
            window.OpenSource(mainJava);
            window.ToolDock.Apply(window.ToolDock.Capture() with { LeftWidth = 215 });
            await SettleAsync(window, 4);

            if (want("project-structure"))
            {
                WorkspaceSnapshot snapshot = window.Session!.Snapshot!;
                if (snapshot.Module("app")?.CompileToolchain.Home is { } appJdk
                    && !JdkEnvironment.Current.Registry.All().Any(j => PathNames.Same(j.Home, appJdk)))
                {
                    JdkEnvironment.Current.Registry.Add(appJdk);
                }
                await CaptureDialogAtScalesAsync(
                    window,
                    () => new ProjectStructureDialog(maven, snapshot, ProjectStructureDialog.ModulesPage, "app"),
                    BentoWidth2x,
                    BentoHeight2x,
                    folder,
                    "project-structure");
            }

            if (want("debugger"))
            {
                window.Editor.GoTo(new TextPosition(9, 0));
                Assert.True(window.Actions.TryExecute(EditorActions.ToggleBreakpoint));
                Assert.True(window.Actions.TryExecute(EditorActions.Debug));
                ProjectSession session = window.Session!;
                await UntilAsync(() => session.IsPaused, "first breakpoint hit", window, cancel);
                Assert.True(window.Actions.TryExecute(EditorActions.Continue));
                await UntilAsync(() => session.IsPaused && window.DebugTool.Variables.Contains("name = \"Wanderer\""), "second breakpoint hit", window, cancel);
                await UntilAsync(() => window.Editor.LineAnnotations.Any(a => a.Line == 9 && a.Text.Shown.Contains("Hello, Wanderer", StringComparison.Ordinal)), "inline debugger values", window, cancel);
                await SettleAsync(window, 5);
                SaveFrame(window, Path.Combine(folder, "debugger.png"));

                // Same paused state at native 2× HiDPI for Retina displays (2304×1404).
                window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 2 });
                window.Width = FullWidth * 2;
                window.Height = HeroHeight * 2;
                await SettleAsync(window, 5);
                SaveFrame(window, Path.Combine(folder, "debugger@2x.png"));

                window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
                await session.CancelAsync();
                await UntilAsync(() => !session.IsRunning, "debug session stop", window, cancel);
            }

            if (want("problems"))
            {
                string source = ProblemsMain.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
                File.WriteAllText(mainJava, source);
                await CaptureProblemsAtScaleAsync(maven, mainJava, source, scale: 1, Path.Combine(folder, "problems.png"), cancel);
                await CaptureProblemsAtScaleAsync(maven, mainJava, source, scale: 2, Path.Combine(folder, "problems@2x.png"), cancel);
            }
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            if (window.Session is not null)
            {
                await window.Session.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(maven);
            TryDelete(temp);
        }
    }

    private static async Task CaptureProblemsAtScaleAsync(string maven, string mainJava, string source, double scale, string outputPath, CancellationToken cancel)
    {
        EditorWindow problemsWindow = EditorApplication.CreateWindow(null);
        try
        {
            problemsWindow.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = scale });
            if (Application.Current is { } app)
            {
                app.Resources["Passenger.InterfaceScale"] = new Avalonia.Media.ScaleTransform(scale, scale);
            }
            problemsWindow.Width = FullWidth * scale;
            problemsWindow.Height = HeroHeight * scale;
            problemsWindow.Show();
            await problemsWindow.OpenWorkspaceAsync(maven, cancel);
            problemsWindow.TrustBanner.IsVisible = false;
            problemsWindow.OpenSource(mainJava);
            problemsWindow.ToolDock.Apply(problemsWindow.ToolDock.Capture() with { LeftWidth = 215 });
            problemsWindow.ToolDock.ShowBehind(ToolWindowIds.Problems);

            string[] lines = source.Split('\n');
            int mapCol = lines[3].IndexOf("java.util.Map", StringComparison.Ordinal);
            int lineCol = lines[9].IndexOf("line", StringComparison.Ordinal);
            int errCol = lines[10].IndexOf("lines", StringComparison.Ordinal);

            JvmDiagnostic err = new(mainJava, 10, errCol, 10, errCol + 5, JvmDiagnosticSeverity.Error, "lines cannot be resolved to a variable", "570425394");
            JvmDiagnostic unusedImport = new(mainJava, 3, mapCol, 3, mapCol + "java.util.Map".Length, JvmDiagnosticSeverity.Warning, "The import java.util.Map is never used", "268435844");
            JvmDiagnostic unusedLocal = new(mainJava, 9, lineCol, 9, lineCol + 4, JvmDiagnosticSeverity.Warning, "The value of the local variable line is not used", "536870973");
            problemsWindow.ApplyDiagnostics(mainJava, [err, unusedImport, unusedLocal]);

            string uri = new Uri(mainJava).AbsoluteUri;
            JsonElement codeActions = JsonDocument.Parse($$"""
                [
                  { "title": "Change to 'line'", "kind": "quickfix", "isPreferred": true,
                    "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 10, "character": {{errCol}} }, "end": { "line": 10, "character": {{errCol + 5}} } }, "newText": "line" } ] } } },
                  { "title": "Create local variable 'lines'", "kind": "quickfix",
                    "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 10, "character": 0 }, "end": { "line": 10, "character": 0 } }, "newText": "            String lines;\n" } ] } } }
                ]
                """).RootElement.Clone();
            TestLanguageSession.Install(problemsWindow, maven, responder: (method, _, _) => Task.FromResult<JsonElement?>(
                method == "textDocument/codeAction" ? codeActions : null));

            int at = problemsWindow.Editor.Document.Snapshot.GetOffset(new TextPosition(10, errCol + 2));
            problemsWindow.Editor.GoTo(new TextPosition(10, errCol + 2));
            await SettleAsync(problemsWindow, 4);
            Assert.True(await problemsWindow.ShowQuickDocAtAsync(at, problemsWindow.Editor.PointOf(at), sticky: true, startServer: false));
            await UntilAsync(() => problemsWindow.QuickDocCard.Fixes.Count > 0, "quick fix card", problemsWindow, cancel);
            await SettleAsync(problemsWindow, 5);
            SaveFrame(problemsWindow, outputPath);
            problemsWindow.QuickDocCard.Close();
        }
        finally
        {
            problemsWindow.Close();
        }
    }

    private static async Task CaptureFxmlDesignerAsync(string folder, CancellationToken cancel)
    {
        string temp = TestFolders.Create("wayfarer-site-fxml-");
        string destination = Path.Combine(temp, "temp-converter");
        string jdkHome = Environment.GetEnvironmentVariable("JAVA_HOME")
            ?? JdkEnvironment.Current.Registry.All().First().Home;
        ProjectGenerationResult created = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "temp-converter",
            Destination = destination,
            GroupId = "example.wanderer",
            ArtifactId = "temp-converter",
            PackageName = "example.wanderer",
            JdkHome = jdkHome,
            Kind = NewProjectKind.JavaFx,
            Language = NewProjectLanguage.Java,
            Build = NewProjectBuild.Maven,
            LaunchName = "Launcher",
        }, cancel);

        string resDir = Path.Combine(created.Destination, "src", "main", "resources", "example", "wanderer");
        string javaDir = Path.Combine(created.Destination, "src", "main", "java", "example", "wanderer");
        string fxmlPath = Path.Combine(resDir, "main-view.fxml");
        File.WriteAllText(fxmlPath, ConverterFxml.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(resDir, "styles.css"), ConverterCss.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(javaDir, "MainController.java"), ConverterController.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        WorkspaceTrust.Trust(created.Destination);

        int buttonLine = File.ReadAllLines(fxmlPath)
            .Select((line, index) => (line, index))
            .First(x => x.line.Contains("fx:id=\"convertBtn\"", StringComparison.Ordinal)).index;

        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            // 1× native capture (1152×600)
            window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
            window.Width = FullWidth;
            window.Height = DesignerHeight;
            window.Show();
            await window.OpenWorkspaceAsync(created.Destination, cancel);
            window.TrustBanner.IsVisible = false;
            window.OpenSource(fxmlPath);
            window.ToolDock.Hide(ToolWindowIds.Explorer);
            window.ToolDock.Hide(ToolWindowIds.Build);
            window.FxmlPreviewModel.Scale = 1;
            window.ChooseFxmlMode(FxmlViewMode.Design);
            window.Editor.GoTo(new TextPosition(buttonLine, 8));
            await UntilAsync(() => window.FxmlPreviewModel.Frame is not null, "1x JavaFX preview frame", window, cancel);
            await SettleAsync(window, 6);
            SaveFrame(window, Path.Combine(folder, "fxml-designer.png"));

            // 2× native capture (2304×1200)
            window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 2 });
            window.Width = FullWidth * 2;
            window.Height = DesignerHeight * 2;
            window.FxmlPreviewModel.Scale = 2;
            await SettleAsync(window, 3);
            await UntilAsync(() => window.FxmlPreviewModel.Frame is not null && window.FxmlPreviewModel.FrameScale >= 1.9, "2x JavaFX preview frame", window, cancel);
            await SettleAsync(window, 6);
            SaveFrame(window, Path.Combine(folder, "fxml-designer@2x.png"));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            WorkspaceTrust.TakeBack(created.Destination);
            TryDelete(temp);
        }
    }

    private static async Task CaptureComposePreviewAsync(string folder, CancellationToken cancel)
    {
        string temp = TestFolders.Create("wayfarer-site-compose-");
        string destination = Path.Combine(temp, "trail-notes");
        Directory.CreateDirectory(destination);

        // Reuse the repository's Gradle wrapper so the fixture builds with the cached distribution.
        string hostDir = Repo.At("jvm", "project-host");
        foreach (string name in new[] { "gradlew", "gradlew.bat" })
        {
            string src = Path.Combine(hostDir, name);
            string dst = Path.Combine(destination, name);
            File.Copy(src, dst, overwrite: true);
            if (!OperatingSystem.IsWindows() && name == "gradlew")
            {
                File.SetUnixFileMode(dst, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
        CopyFolder(Path.Combine(hostDir, "gradle", "wrapper"), Path.Combine(destination, "gradle", "wrapper"));

        File.WriteAllText(Path.Combine(destination, "settings.gradle.kts"), ComposeSettingsGradle.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(destination, "build.gradle.kts"), ComposeBuildGradle.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        string ktDir = Path.Combine(destination, "src", "main", "kotlin", "example", "trail");
        Directory.CreateDirectory(ktDir);
        string ktPath = Path.Combine(ktDir, "TrailCards.kt");
        File.WriteAllText(ktPath, ComposeTrailCardsKt.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        WorkspaceTrust.Trust(destination);

        // Compile the module once so ComposePreviewer finds the built classes immediately.
        ProcessStartInfo buildInfo = new(Path.Combine(destination, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"))
        {
            WorkingDirectory = destination,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        buildInfo.ArgumentList.Add("classes");
        buildInfo.ArgumentList.Add("--no-daemon");
        using (Process build = Process.Start(buildInfo)!)
        {
            Task<string> stdout = build.StandardOutput.ReadToEndAsync(cancel);
            Task<string> stderr = build.StandardError.ReadToEndAsync(cancel);
            await build.WaitForExitAsync(cancel);
            Assert.True(build.ExitCode == 0, $"Gradle build failed ({build.ExitCode}):\n{await stdout}\n{await stderr}");
        }

        int lightLine = File.ReadAllLines(ktPath)
            .Select((line, index) => (line, index))
            .First(x => x.line.Contains("fun TrailSummaryLight", StringComparison.Ordinal)).index;

        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            // 1× native capture (1152×600)
            window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
            window.Width = FullWidth;
            window.Height = DesignerHeight;
            window.Show();
            await window.OpenWorkspaceAsync(destination, cancel);
            window.TrustBanner.IsVisible = false;
            window.OpenSource(ktPath);
            window.ToolDock.Hide(ToolWindowIds.Explorer);
            window.ToolDock.Hide(ToolWindowIds.Build);
            window.ComposePreviewModel.Scale = 1;
            window.ChooseComposeMode(ComposeViewMode.Split);
            window.Editor.GoTo(new TextPosition(lightLine, 4));
            await UntilAsync(() => window.ComposePreviewModel.Cards.Count == 2 && window.ComposePreviewModel.Cards.All(c => c.Frame is not null), "1x Compose preview cards", window, cancel);
            await SettleAsync(window, 6);
            SaveFrame(window, Path.Combine(folder, "compose-preview.png"));

            // 2× native capture (2304×1200)
            window.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 2 });
            window.Width = FullWidth * 2;
            window.Height = DesignerHeight * 2;
            window.ComposePreviewModel.Scale = 2;
            window.ComposePreviewModel.DrawNow();
            await SettleAsync(window, 3);
            await UntilAsync(() => window.ComposePreviewModel.Cards.Count == 2 && window.ComposePreviewModel.Cards.All(c => c.Frame is not null && c.FrameScale >= 1.9), "2x Compose preview cards", window, cancel);
            await SettleAsync(window, 6);
            SaveFrame(window, Path.Combine(folder, "compose-preview@2x.png"));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            WorkspaceTrust.TakeBack(destination);
            TryDelete(temp);
        }
    }

    private static async Task CaptureNewProjectAsync(string folder)
    {
        EditorWindow host = EditorApplication.CreateWindow(null);
        string location = OperatingSystem.IsWindows() ? @"D:\Projects" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects");
        string stubRoot = Path.Combine(Repo.At("artifacts"), "site-pictures-jdk-tmp");
        string stubJdk = Path.Combine(stubRoot, "temurin-21");
        Directory.CreateDirectory(Path.Combine(stubJdk, "bin"));
        File.WriteAllText(Path.Combine(stubJdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(stubJdk, "release"), "JAVA_VERSION=\"21.0.5\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\n");
        JdkRegistry jdks = new(null, () => [stubJdk], intelliJConfig: stubRoot);
        try
        {
            await CaptureDialogAtScalesAsync(
                host,
                () =>
                {
                    NewProjectDialog dialog = new(location, jdkHome: stubJdk, jdks: jdks, repository: new RepositoryChoices { Repository = true });
                    dialog.Choose("Spring Boot");
                    dialog.ProjectName = "trailhead";
                    dialog.Language = NewProjectLanguage.Java;
                    dialog.Build = NewProjectBuild.Gradle;
                    return dialog;
                },
                BentoWidth2x,
                BentoHeight2x,
                folder,
                "new-project");
        }
        finally
        {
            host.SettingsKept.Update(_ => new AppSettings());
            host.Close();
            TryDelete(stubRoot);
        }
    }

    /// <summary>Captures a dialog at native 1× (<paramref name="width"/>×<paramref name="height"/>, matching 2× DPR of
    /// a 568px Bento card 1:1) and also at 2× (<c>@hi</c>) so <c>tools/site-pictures.py</c> can produce a crisp
    /// Lanczos-downsampled 568px <c>1x</c> image without browser bilinear blur.</summary>
    private static async Task CaptureDialogAtScalesAsync(
        EditorWindow host,
        Func<IdeWindow> create,
        int width,
        int height,
        string folder,
        string name)
    {
        // Native 1136×696 (1× UI) = exact 1:1 physical pixels in a 568px card on 2× screens.
        host.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
        IdeWindow dialog2x = create();
        dialog2x.Width = width;
        dialog2x.Height = height;
        dialog2x.Show();
        try
        {
            await SettleAsync(dialog2x, 5);
            SaveFrame(dialog2x, Path.Combine(folder, $"{name}@2x.png"));
        }
        finally
        {
            dialog2x.Close();
        }

        // High-res source (2272×1392) for crisp offline Lanczos downsample to 568×348 (1× card).
        host.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 2 });
        IdeWindow dialogHi = create();
        dialogHi.Width = width * 2;
        dialogHi.Height = height * 2;
        dialogHi.Show();
        try
        {
            await SettleAsync(dialogHi, 5);
            SaveFrame(dialogHi, Path.Combine(folder, $"{name}@hi.png"));
        }
        finally
        {
            dialogHi.Close();
            host.SettingsKept.Update(s => s with { Look = null, Theme = ThemeChoice.Dark, DisplayScale = 1 });
        }
    }

    internal static void SaveFrame(Avalonia.Controls.Window window, string path)
    {
        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(path, PngBitmapEncoderOptions.Default);
    }

    internal static async Task SettleAsync(Avalonia.Controls.Window window, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(80), "the window's drawing settles before its picture");
        }
    }

    private static async Task UntilAsync(Func<bool> condition, string what, EditorWindow window, CancellationToken cancel)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromMinutes(2))
        {
            Dispatcher.UIThread.RunJobs();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(40), "between looks at the window", cancel);
        }
        Assert.True(condition(), $"Timed out waiting for {what}. Status={window.StatusText}; Preview={window.FxmlPreviewModel.Status}/{window.FxmlPreviewModel.Error} (scale={window.FxmlPreviewModel.FrameScale:0.##}/{window.FxmlPreviewModel.Scale:0.##}); Debug={window.DebugTool.Status}");
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
