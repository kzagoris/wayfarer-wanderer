using System.Diagnostics;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

public class EditorWindowTests
{
    [AvaloniaFact]
    public void RendersDocumentAndBreakpoint()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("class Main {\n    int count; }"));
        window.Width = 460;
        window.Height = 180;
        window.RequestedThemeVariant = ThemeVariant.Light;
        window.Show();
        // The pixels checked are the editor's: a window this narrow gives it room only with Project closed.
        window.ToolDock.Hide(WayfarerWanderer.App.Shell.ToolWindowIds.Explorer);
        window.UpdateLayout();
        try
        {
            var editor = window.Editor;
            editor.CaretBlink = CaretBlink.Steady;
            editor.CaretWidth = 3;
            Assert.True(editor.Focus());
            Point InWindow(Point p) => editor.TranslatePoint(p, window)!.Value;
            var marker = InWindow(editor.GutterColumnPoint(window.Breakpoints, 1));
            window.MouseDown(marker, MouseButton.Left);
            window.MouseUp(marker, MouseButton.Left);
            Assert.Equal(new TextPosition(1, 0), editor.CaretPosition);
            Assert.True(window.Breakpoints.IsMarked(1));

            string folder = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") ??
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../test-results"));
            Directory.CreateDirectory(folder);

            foreach ((string theme, ThemeVariant variant) in new[] { ("Light", ThemeVariant.Light), ("Dark", ThemeVariant.Dark) })
            {
                window.RequestedThemeVariant = variant;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(variant, editor.ActualThemeVariant);
                CheckResources(editor, theme);

                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var path = Path.Combine(folder, $"editor-{theme.ToLowerInvariant()}.png");
                frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(path);
                var first = InWindow(editor.PointOf(0));
                var caret = InWindow(editor.PointOf(editor.Document.Snapshot.GetLineStart(1)));
                var gutter = InWindow(editor.GutterColumnPoint(window.Breakpoints, 0));
                CheckPixels(pixels, editor, "Background", first.X + 180, first.Y, 12, 10);
                CheckPixels(pixels, editor, "Text", first.X, first.Y, 90, editor.LineHeight);
                CheckPixels(pixels, editor, "Caret", caret.X - 2, caret.Y, 6, editor.LineHeight);
                CheckPixels(pixels, editor, "Gutter", gutter.X - 3, gutter.Y - 3, 6, 6);
                CheckPixels(pixels, editor, "Breakpoint", marker.X - 3, marker.Y - 3, 6, 6);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void CheckResources(CodeEditor editor, string theme)
    {
        // Compare with the theme the window loads (Wayfarer's Shell/Theme/Tokens.axaml), including its optional syntax styles.
        using var stream = typeof(EditorWindowTests).Assembly.GetManifestResourceStream("WayfarerTheme")!;
        XName key = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Key";
        var variant = XDocument.Load(stream).Descendants().Single(e => (string?)e.Attribute(key) == theme);
        foreach (var entry in variant.Elements())
        {
            string name = (string)entry.Attribute(key)!;
            if (entry.Name.LocalName == "SolidColorBrush")
            {
                var brush = Resource<ISolidColorBrush>(editor, name);
                Assert.Equal(Color.Parse((string)entry.Attribute("Color")!), brush.Color);
            }
            else if (name.StartsWith("Passenger.SyntaxStyle.", StringComparison.Ordinal))
                Assert.Equal(entry.Value, Resource<string>(editor, name));
        }

        Resource<double>(editor, "Passenger.EditorTextPadding");
        Resource<CornerRadius>(editor, "Passenger.PopupRadius");
        foreach (var name in new[] { "Icon.Error", "Icon.Problems", "Icon.Check" })
            Resource<Geometry>(editor, name);
    }

    private static T Resource<T>(CodeEditor editor, string name)
    {
        Assert.True(editor.TryFindResource(name, editor.ActualThemeVariant, out var value), name);
        return Assert.IsAssignableFrom<T>(value);
    }

    private static void CheckPixels(SKBitmap pixels, CodeEditor editor, string token,
        double left, double top, double width, double height)
    {
        var colour = Resource<ISolidColorBrush>(editor, "Passenger.Editor." + token).Color;
        var expected = new SKColor(colour.R, colour.G, colour.B, colour.A);
        for (int y = (int)top; y < (int)(top + height); y++)
            for (int x = (int)left; x < (int)(left + width); x++)
                if (pixels.GetPixel(x, y) == expected)
                    return;

        Assert.Fail($"Missing {token} ({expected}) in rendered region {left},{top} {width}x{height}.");
    }

    [AvaloniaFact]
    public void MenuShortcutSearchAndGutterToggleTheSameLine()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("first\nsecond"));
        var other = EditorApplication.CreateWindow(new TextDocument("separate\nwindow"));
        other.Show();
        window.Show();
        try
        {
            var editor = window.Editor;
            editor.Focus();
            var at = editor.TranslatePoint(editor.GutterColumnPoint(window.Breakpoints, 1), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Assert.True(window.Breakpoints.IsMarked(1));
            Assert.False(window.Breakpoints.IsMarked(0));
            Assert.Equal(1, editor.CaretPosition.Line);
            window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            Assert.False(window.Breakpoints.IsMarked(1));
            var action = Assert.Single(window.Actions.Find("breakPOINT"), a => a.Id == WayfarerWanderer.App.EditorActions.ToggleBreakpoint);
            Assert.Equal("app.debug.toggleBreakpoint", action.Id);
            Assert.True(action.TryExecute());
            Assert.True(window.Breakpoints.IsMarked(1));
            Assert.False(other.Breakpoints.IsMarked(1));
            var item = ToggleMenuItem(window);
            Assert.Equal(action.Title, item.Header);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(window.Breakpoints.IsMarked(1));
        }
        finally
        {
            window.Close();
            other.Close();
        }
    }

    [AvaloniaFact]
    public void ToggleRequiresAnActiveDocument()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.False(ToggleMenuItem(window).IsEnabled);
            Assert.False(Assert.Single(window.Actions.Find("breakpoint"), a => a.Id == WayfarerWanderer.App.EditorActions.ToggleBreakpoint).TryExecute());
            window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            Assert.False(window.Breakpoints.IsMarked(0));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FindActionShortcutSearchesAndRunsTheSelectedAction()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        try
        {
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.A, modifier | RawInputModifiers.Shift, PhysicalKey.A, null);
            var query = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible);
            Assert.True(query.IsFocused);
            window.KeyTextInput("breakpoint");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(window.Breakpoints.IsMarked(0));
            Assert.False(query.IsEffectivelyVisible);
            Assert.True(window.Editor.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact]
    public async Task OpenWorkspaceConnectsBuildTestRunAndDebugActionsToOneSession()
    {
        string source = Repo.At("tests/fixtures/jvm/maven");
        string root = TestFolders.Create("wayfarer-editor-workspace-");
        CopyTree(source, root);
        string trust = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.NotNull(window.Session);
            Assert.Equal(root, window.Session.Root);
            // The reactor's own pom is a module beside library, app and service, as Maven evaluates it.
            Assert.Equal(4, window.Session.Snapshot!.Modules.Count);
            Assert.All(new[] { "library", "app", "service" }, name => Assert.Contains(window.Session.Snapshot.Modules, module => module.Name == name));
            Assert.All(
                new[]
                {
                    WayfarerWanderer.App.EditorActions.Build,
                    WayfarerWanderer.App.EditorActions.RunTests,
                    WayfarerWanderer.App.EditorActions.Run,
                    WayfarerWanderer.App.EditorActions.Debug,
                    WayfarerWanderer.App.EditorActions.NewProject
                },
                id => Assert.True(window.Actions[id].Available(), id));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));
            // Building, testing or running brings the tool window its output goes to into view.
            foreach (var (action, shown) in new[]
            {
                (WayfarerWanderer.App.EditorActions.Build, WayfarerWanderer.App.Shell.ToolWindowIds.Build),
                (WayfarerWanderer.App.EditorActions.RunTests, WayfarerWanderer.App.Shell.ToolWindowIds.Tests),
                (WayfarerWanderer.App.EditorActions.Run, WayfarerWanderer.App.Shell.ToolWindowIds.Build),
            })
            {
                foreach (var tool in window.ToolDock.Windows)
                    window.ToolDock.Hide(tool.Id);
                Assert.True(window.Actions.TryExecute(action), action);
                Assert.True(window.ToolDock.IsShown(shown), $"{action} shows {shown}");
                await window.Session.CancelAsync();
                await Wait.UntilAsync(() => !window.Session.IsRunning);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(trust);
            TestFolders.Delete(root);
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact]
    [ExpectsIdeError("Non-readable POM")]
    public async Task AStaleModelTurnsRenameOffKeepsEditsAndARepairTurnsItBackOn()
    {
        string root = WorkspaceImportTests.Copy("maven-layouts");
        string trust = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            WorkspaceSnapshot good = window.Session!.Snapshot!;
            string source = Path.Combine(root, "core", "src", "main", "java", "example", "core", "Greeting.java");
            window.OpenSource(source);
            TextDocument document = window.Editor.Document;
            document.Edit([new TextEdit(0, 0, "// unsaved\n")], SelectionSet.Single(0), SelectionSet.Single(11));
            string edited = document.Snapshot.ToString();
            Assert.True(window.Actions["app.jvm.rename"].Available());
            Assert.True(window.Actions["app.jvm.complete"].Available());

            string pom = Path.Combine(root, "core", "pom.xml");
            string text = await File.ReadAllTextAsync(pom, TestContext.Current.CancellationToken);
            // The window watches the files the model was read from and reimports on its own after the change.
            Task reimported = SnapshotChangedAsync(window.Session);
            await File.WriteAllTextAsync(pom, text.Replace("</project>", "<broken>", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            await reimported;

            // The module stays as the last import had it, its problem said; a workspace rename would edit files from it, so it waits.
            Assert.False(window.Session.IsWhole);
            Assert.NotNull(window.Session.Snapshot!.Module("core")!.Problem);
            Assert.Equal(good.Module("core")!.SourceSets.Count, window.Session.Snapshot.Module("core")!.SourceSets.Count);
            Assert.False(window.Actions["app.jvm.rename"].Available());
            Assert.True(window.Actions["app.jvm.complete"].Available());
            Assert.Equal(edited, window.Editor.Document.Snapshot.ToString());
            Assert.True(window.Editor.Document.IsModified);

            reimported = SnapshotChangedAsync(window.Session);
            await File.WriteAllTextAsync(pom, text, TestContext.Current.CancellationToken);
            await reimported;
            Assert.True(window.Session.IsWhole);
            Assert.True(window.Actions["app.jvm.rename"].Available());
            Assert.Equal(edited, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(trust);
            TestFolders.Delete(root);
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact]
    public async Task BuildProjectAndBuildModuleCompileAnIntelliJProjectAndShowOutput()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(cancel);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            ProjectSession session = window.Session!;
            window.OpenSource(module.Source);
            foreach (var tool in window.ToolDock.Windows)
            {
                window.ToolDock.Hide(tool.Id);
            }

            Task<bool> ended = BuildEndedAsync(session);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Build));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));
            Assert.True(await ended);
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Building ", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build succeeded in ", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(module.Snapshot.Modules[0].Classpath.Runtime[0], "com", "example", "console", "App.class")));

            // A compiler error shows javac's output and the failure summary in the Build tool window.
            string original = await File.ReadAllTextAsync(module.Source, cancel);
            await File.WriteAllTextAsync(module.Source, "package com.example.console; public class App { void broken( }", cancel);
            ended = BuildEndedAsync(session);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Build));
            Assert.False(await ended);
            Assert.Contains(window.BuildTool.Output, line => line.Contains("error:", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build failed (exit code ", StringComparison.Ordinal));

            // Build Module is named for the open file's module and compiles it; an IntelliJ project has no build tool to clean,
            // package or run a task with, so those are greyed and say why.
            await File.WriteAllTextAsync(module.Source, original, cancel);
            MenuItem buildMenu = window.MainMenuNamed("Build");
            MenuItem buildModule = buildMenu.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == WayfarerWanderer.App.EditorActions.BuildModule);
            Assert.Equal($"Build Module '{window.Session!.Snapshot!.Modules[0].Name}'", buildModule.Header);
            Assert.True(buildModule.IsEnabled);
            Assert.All(new[] { WayfarerWanderer.App.EditorActions.Rebuild, WayfarerWanderer.App.EditorActions.Clean, WayfarerWanderer.App.EditorActions.Package,
                WayfarerWanderer.App.EditorActions.ExecuteBuildTask }, id => Assert.False(window.Actions[id].Available(), id));
            ended = BuildEndedAsync(session);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.BuildModule));
            Assert.True(await ended);
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build succeeded in ", StringComparison.Ordinal));

            // Explorer's Build Module opens the Build tool window and compiles classes rather than running tests.
            window.ToolDock.Hide(WayfarerWanderer.App.Shell.ToolWindowIds.Build);
            window.Explorer.RowList.SelectedItem = window.Explorer.Tree.Rows[0];
            ended = BuildEndedAsync(session);
            Assert.Null(window.Actions.Registry.Run(
                WayfarerWanderer.App.Shell.AppActions.BuildSelected,
                window.Actions.Registry.Context().In(window.ToolDock[WayfarerWanderer.App.Shell.ToolWindowIds.Explorer])));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));
            Assert.True(await ended);
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build succeeded in ", StringComparison.Ordinal));

            // The module row's menu has Open Module Settings beside Build Module: Project Structure at that module.
            var row = window.Explorer.Tree.Rows[0];
            Assert.True(window.Explorer.OpenMenuOn(row));
            Assert.Contains(window.Explorer.OpenMenu!.Items.OfType<MenuItem>(),
                item => Equals(item.Tag, WayfarerWanderer.App.Shell.AppActions.OpenModuleSettings) && item.IsEnabled && Equals(item.Header, "Open Module Settings"));
            window.Explorer.OpenMenu.Close();
            WayfarerWanderer.App.ProjectStructureDialog? shown = null;
            window.ShowStructure = dialog =>
            {
                shown = dialog;
                return Task.FromResult(false);
            };
            Assert.Null(window.Actions.Registry.Run(
                WayfarerWanderer.App.Shell.AppActions.OpenModuleSettings,
                window.Actions.Registry.Context().In(window.ToolDock[WayfarerWanderer.App.Shell.ToolWindowIds.Explorer])));
            Assert.NotNull(shown);
            Assert.Equal(WayfarerWanderer.App.ProjectStructureDialog.ModulesPage, shown.Page);
            Assert.Equal(module.Snapshot.Modules[0].Id, shown.SelectedModule);

            // Run saves unsaved edits, shows compile errors instead of running the previous version, and Reruns after fixing.
            const string initial = """
                package com.example.console;

                public class App {
                    public static void main(String[] args) {
                        int[] grades = new int[3];
                        grades[1] = 5;
                        grades[2] = 6;
                        System.out.println("FIRST:" + grades[2]);
                    }
                }
                """;
            TextDocument document = window.Editor.Document;
            document.Edit([new TextEdit(0, document.Snapshot.Length, initial)], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Run));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));
            await Until(() => window.RunTool.Console.Text.Contains("FIRST:6", StringComparison.Ordinal) && !session.IsRunning, "initial run");
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Run));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Building ", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build succeeded in ", StringComparison.Ordinal));

            string broken = initial.Replace("grades[1] = 5;", "grades[1] = 5.0;", StringComparison.Ordinal);
            document.Edit([new TextEdit(0, document.Snapshot.Length, broken)], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.True(document.IsModified);

            Task<bool> failed = BuildEndedAsync(session);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Run));
            Assert.False(await failed);
            await Until(() => !session.IsRunning, "failed run to settle");
            Assert.False(document.IsModified);
            Assert.Equal(broken, await File.ReadAllTextAsync(module.Source, cancel));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Building ", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.Contains("error:", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build failed (exit code ", StringComparison.Ordinal));
            Assert.Equal(1, CountOccurrences(window.RunTool.Console.Text, "FIRST:6"));

            string fixedProgram = initial.Replace("FIRST:", "SECOND:", StringComparison.Ordinal);
            document.Edit([new TextEdit(0, document.Snapshot.Length, fixedProgram)], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.True(document.IsModified);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Rerun));
            await Until(() => window.RunTool.Console.Text.Contains("SECOND:6", StringComparison.Ordinal) && !session.IsRunning, "rerun after fix");
            Assert.False(document.IsModified);
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Run));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build succeeded in ", StringComparison.Ordinal));

            // Pre-launch build error when no Java sources exist is reported in the Build tool window.
            File.Delete(module.Source);
            ended = BuildEndedAsync(session);
            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Build));
            Assert.False(await ended);
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Building ", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith("Build failed: ", StringComparison.Ordinal) && line.Contains("no Java sources", StringComparison.Ordinal));
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }

        async Task Until(Func<bool> condition, string what)
        {
            await Wait.UntilAsync(condition, what, () => $"\nBuild:\n{string.Join("\n", window.BuildTool.Output)}\nRun:\n{window.RunTool.Console.Text}", TimeSpan.FromMinutes(1), cancel: cancel);
        }

        static int CountOccurrences(string text, string value)
        {
            int count = 0;
            for (int index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
                count++;
            return count;
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact]
    public async Task RunOnGradleProjectShowsRunWindowWithoutBlankingBuildOutput()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle");
        if (JdkEnvironment.Current.All()
            .Where(jdk => jdk.Feature is >= 17 and <= 26)
            .OrderByDescending(jdk => jdk.Feature)
            .FirstOrDefault() is { } compatible)
        {
            string daemon = Path.Combine(root, "gradle", "gradle-daemon-jvm.properties");
            Directory.CreateDirectory(Path.GetDirectoryName(daemon)!);
            File.WriteAllText(daemon, $"toolchainVersion={compatible.Feature}\n");
        }
        string trust = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Assert.True(window.Session?.Snapshot is not null,
                $"No snapshot. Build:\n{string.Join("\n", window.BuildTool.Output)}\nImport: {window.ImportBannerTitle.Text} / {window.ImportBannerText.Text}");
            window.BuildTool.Reset();
            window.BuildTool.Append("Previous build output");
            foreach (var tool in window.ToolDock.Windows)
            {
                window.ToolDock.Hide(tool.Id);
            }

            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Run));
            Assert.True(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Run));
            Assert.False(window.ToolDock.IsShown(WayfarerWanderer.App.Shell.ToolWindowIds.Build));

            await window.Session.CancelAsync();
            await Wait.UntilAsync(() => !window.Session.IsRunning, cancel: cancel);
            Assert.Contains("Previous build output", window.BuildTool.Output);
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(trust);
            TestFolders.Delete(root);
        }
    }

    private static Task<bool> BuildEndedAsync(ProjectSession session)
    {
        TaskCompletionSource<bool> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<bool>? handler = null;
        handler = passed =>
        {
            session.BuildEnded -= handler;
            ended.TrySetResult(passed);
        };
        session.BuildEnded += handler;
        return ended.Task.WaitAsync(TimeSpan.FromMinutes(1) * TestRun.TimeScale, TestContext.Current.CancellationToken);
    }

    private static Task SnapshotChangedAsync(ProjectSession session)
    {
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? handler = null;
        handler = () =>
        {
            session.SnapshotChanged -= handler;
            changed.TrySetResult();
        };
        session.SnapshotChanged += handler;
        return changed.Task.WaitAsync(TimeSpan.FromMinutes(2) * TestRun.TimeScale, TestContext.Current.CancellationToken);
    }

    private static void CopyTree(string source, string destination)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static MenuItem ToggleMenuItem(EditorWindow window) =>
        Assert.IsType<MenuItem>(window.MainMenuNamed("Run").Items.OfType<MenuItem>().Single(item =>
            item.Header?.ToString() == "Toggle Breakpoint"));
}
