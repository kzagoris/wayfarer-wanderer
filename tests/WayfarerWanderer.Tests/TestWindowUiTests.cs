using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.Jvm;
using FileLink = WayfarerWanderer.App.Shell.ToolWindows.FileLink;

namespace WayfarerWanderer.Tests;

/// <summary>Step 3b: the Tests window's module, class and method tree (parameterized and repeated invocations
/// nested under their base method), its toolbar and toggles, every test action registered, placed, found and
/// greyed with its reason, a failure detail whose stack frames are clickable through the consoles' links finder
/// and whose assertEquals failure opens the Expected/Actual diff, Rerun Failed on a real Maven fixture, Run Until
/// Failure looping on a fake run, and a headless picture of the window.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class TestWindowUiTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-tests-window-").FullName);
    private readonly string testPath;

    public TestWindowUiTests()
    {
        Write("pom.xml", "<project />\n");
        testPath = Write("src/test/java/example/AppTest.java",
            "package example;\n\nclass AppTest {\n    void greets() {\n        check();\n    }\n\n    void check() {\n        String actual = \"41\";\n    }\n}\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return Path.GetFullPath(path);
    }

    private static JunitCase Case(string display, TestOutcome outcome, double ms, string? detail = null,
        string? path = null, int? line = null, string? expected = null, string? actual = null, string? method = null) =>
        new("example.AppTest", display, outcome, detail, path, line, method ?? JunitResults.BaseMethodNameOf(display),
            TimeSpan.FromMilliseconds(ms), expected, actual, "app");

    private static TestRunResult Result(IReadOnlyList<JunitCase> cases, int exit = 1) =>
        new(Guid.NewGuid(), "/workspace", new TestSelector(JvmBuildSystem.Maven, "app", string.Empty), exit, cases, false);

    /// <summary>The double-tap event the gesture recognizer raises on a row: headless mouse presses always count
    /// as single clicks, so the tap is raised on the row itself through the tree's own wiring.</summary>
    private static void RaiseDoubleTapped(Control row)
    {
        Point at = new(row.Bounds.Width / 2, row.Bounds.Height / 2);
        PointerEventArgs pointer = new(InputElement.PointerPressedEvent, row, null!, row, at, 0,
            new PointerPointProperties(), KeyModifiers.None);
        row.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, pointer));
    }

    // ---- actions: registered, placed, found, greyed ----

    [AvaloniaFact]
    public void AllSevenTestActionsAreRegisteredPlacedFoundAndGreyedWithoutAFolder()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            string[] ids =
            [
                EditorActions.RunTests, EditorActions.DebugTests, EditorActions.RerunTests,
                EditorActions.RerunFailedTests, EditorActions.RunAllTests, EditorActions.StopTests,
                EditorActions.RunTestsUntilFailure,
            ];
            foreach (string id in ids)
            {
                EditorAction action = window.Actions[id];
                Assert.NotNull(action);
                Assert.False(action.Available(), id);
                Assert.False(string.IsNullOrWhiteSpace(action.WhyNot?.Invoke()), id);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path.StartsWith("Tests", StringComparison.Ordinal));
            }
            Assert.Contains("No folder", window.Actions[EditorActions.StopTests].WhyNot?.Invoke() ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
            foreach (string query in new[] { "Rerun Tests", "Rerun Failed Tests", "Run All Tests", "Stop Tests", "Run Until Failure", "Debug Tests" })
            {
                Assert.Contains(window.Actions.Find(query).Select(action => action.Id), id => query switch
                {
                    "Rerun Tests" => id == EditorActions.RerunTests,
                    "Rerun Failed Tests" => id == EditorActions.RerunFailedTests,
                    "Run All Tests" => id == EditorActions.RunAllTests,
                    "Stop Tests" => id == EditorActions.StopTests,
                    "Run Until Failure" => id == EditorActions.RunTestsUntilFailure,
                    _ => id == EditorActions.DebugTests,
                });
            }
        }
        finally
        {
            window.Close();
        }
    }

    // ---- the tree, toolbar, toggles, expand/collapse, filter ----

    [AvaloniaFact]
    public void TreeGroupsByModuleClassAndMethodWithInvocationsNested()
    {
        JunitCase greets = Case("greets", TestOutcome.Passed, 12, path: testPath, line: 4);
        JunitCase adds1 = Case("adds(int)[1]", TestOutcome.Passed, 30, path: testPath, line: 6);
        JunitCase adds2 = Case("adds(int)[2]", TestOutcome.Failed, 50,
            detail: "org.opentest4j.AssertionFailedError: expected:<42> but was:<41>\n\tat example.AppTest.adds(AppTest.java:11)",
            path: testPath, line: 11, expected: "42", actual: "41");
        JunitCase repeats1 = Case("repeats[1]", TestOutcome.Passed, 25);
        JunitCase repeats2 = Case("repeats[2]", TestOutcome.Passed, 15);
        JunitCase skipped = Case("skips", TestOutcome.Skipped, 10);

        TestToolWindow tool = new();
        Window host = new() { Content = tool, Width = 1100, Height = 600 };
        host.Show();
        try
        {
            string? asked = null;
            tool.ActionRequested += (_, action) => asked = action;
            Button rerun = tool.GetVisualDescendants().OfType<Button>().Single(button => button.Name == AppActions.RerunTests);
            rerun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, rerun));
            Assert.Equal(AppActions.RerunTests, asked);

            tool.Show(Result([greets, adds1, adds2, repeats1, repeats2, skipped]));
            Assert.Equal("1 failed, 4 passed, 1 skipped · 142 ms", tool.Summary);
            Assert.Equal(6, tool.Shown.Count);

            TestTreeNode module = Assert.Single(tool.Roots);
            Assert.Equal(TestTreeNodeKind.Module, module.Kind);
            Assert.Equal("app", module.Name);
            TestTreeNode klass = Assert.Single(module.Children);
            Assert.Equal(TestTreeNodeKind.Class, klass.Kind);
            Assert.Equal("example.AppTest", klass.Name);
            Assert.Equal(["greets", "adds", "repeats", "skips"], klass.Children.Select(child => child.Name));

            TestTreeNode greetsNode = klass.Children[0];
            Assert.Empty(greetsNode.Children);
            Assert.Same(greets, greetsNode.Case);
            Assert.Equal("12 ms", greetsNode.Duration is { } span ? TestToolWindow.FormatDuration(span) : null);
            Assert.Contains("12 ms", greetsNode.Label);

            TestTreeNode adds = klass.Children[1];
            Assert.Equal(["adds(int)[1]", "adds(int)[2]"], adds.Children.Select(child => child.Name));
            Assert.Equal(TestOutcome.Failed, adds.Outcome);
            Assert.Contains("80 ms", adds.Label);
            Assert.Equal(["repeats[1]", "repeats[2]"], klass.Children[2].Children.Select(child => child.Name));

            Assert.Equal(10, tool.TreeNodes.Count);
            Assert.Equal(10, tool.VisibleNodes.Count);

            // Showing a run selects the deepest row of the first failure: the failing invocation leaf itself,
            // not its method, class or module parent carrying it as a representative case.
            Assert.Equal(TestTreeNodeKind.Invocation, tool.SelectedNode?.Kind);
            Assert.Same(adds2, tool.SelectedCase);

            // Show Passed / Show Ignored toggles.
            Assert.True(tool.ShowPassed);
            Assert.True(tool.ShowIgnored);
            tool.ShowPassed = false;
            Assert.False(tool.ShowPassedToggle.IsChecked);
            Assert.Equal(["adds(int)[2]", "skips"], tool.Shown.Select(test => test.DisplayName));
            Assert.DoesNotContain(tool.TreeNodes, node => node.Name == "greets");
            tool.ShowIgnored = false;
            Assert.Equal(["adds(int)[2]"], tool.Shown.Select(test => test.DisplayName));
            tool.ShowPassed = true;
            tool.ShowIgnored = true;
            Assert.Equal(6, tool.Shown.Count);

            // Collapse All leaves the module; Expand All brings every row back.
            tool.CollapseAll();
            Assert.Equal("app", Assert.Single(tool.TreeNodes).Name);
            tool.ExpandAll();
            Assert.Equal(10, tool.TreeNodes.Count);

            // The filter narrows, keeping the ancestors of the matching tests.
            tool.Filter.Text = "adds";
            Assert.Equal(["adds(int)[1]", "adds(int)[2]"], tool.Shown.Select(test => test.DisplayName));
            Assert.Equal(["app", "example.AppTest", "adds", "adds(int)[1]", "adds(int)[2]"],
                tool.TreeNodes.Select(node => node.Name));
            tool.Filter.Text = string.Empty;
            Assert.Equal(6, tool.Shown.Count);

            // A rebuild under progress (fresh case objects for the same tests) preserves the selection by its
            // stable row key, not by the case object it pointed at before.
            tool.SelectCase(greets);
            JunitCase greetsAgain = Case("greets", TestOutcome.Passed, 77, path: testPath, line: 4);
            tool.ShowProgress([greetsAgain]);
            Assert.Same(greetsAgain, tool.SelectedCase);
            Assert.Equal(TestTreeNodeKind.Method, tool.SelectedNode?.Kind);
            Assert.Equal("greets", tool.SelectedNode?.Name);

            // Running progress: the header reads Running… with the counts so far.
            tool.ShowProgress([greets, adds1]);
            Assert.StartsWith("Running…", tool.Summary);
            Assert.Contains("2 passed", tool.Summary);
        }
        finally
        {
            host.Close();
        }
    }

    // ---- failure detail links, diff, navigation, picture ----

    [AvaloniaFact]
    public async Task FailureDetailLinksOpenTheFrameLineAndDifferenceOpensTheDiff()
    {
        EditorWindow window = await OpenAsync();
        string pngPath = Path.Combine(Path.GetTempPath(), $"wayfarer-tests-{Guid.NewGuid():N}.png");
        try
        {
            JunitCase failed = Case("adds", TestOutcome.Failed, 48,
                detail: "org.opentest4j.AssertionFailedError: expected:<42> but was:<41>\n\tat example.AppTest.check(AppTest.java:9)\n\tat example.AppTest.greets(AppTest.java:5)",
                path: testPath, line: 9, expected: "42", actual: "41");
            JunitCase passed = Case("greets", TestOutcome.Passed, 12, path: testPath, line: 4);
            window.TestsTool.Show(Result([passed, failed]));
            window.ToolDock.Show(ToolWindowIds.Tests);
            window.UpdateLayout();

            Assert.Contains("Expected: 42", window.TestsTool.SelectedDetail);
            Assert.Contains("Actual: 41", window.TestsTool.SelectedDetail);
            Assert.Contains("at example.AppTest.check(AppTest.java:9)", window.TestsTool.SelectedDetail);
            Assert.True(window.TestsTool.DiffButton.IsVisible);
            Assert.Equal("Click to see difference", window.TestsTool.DiffButton.Content);

            // The stack frame is a link through the consoles' finder, holding the frame's file and line.
            Assert.NotNull(window.TestsTool.Links);
            const string frame = "\tat example.AppTest.check(AppTest.java:9)";
            await Until(() => window.TestsTool.Links!.In(frame.AsSpan()).Count == 1);
            FileLink link = Assert.IsType<FileLink>(window.TestsTool.Links.In(frame.AsSpan())[0].Target);
            Assert.Equal(testPath, link.Path);
            Assert.Equal(new TextPosition(8, 0), link.Position);

            int frameAt = window.TestsTool.SelectedDetail.IndexOf("\tat example.AppTest.check(", StringComparison.Ordinal);
            int offset = frameAt + "\tat example.AppTest.check(".Length;
            Assert.True(offset >= 0);
            Assert.NotNull(window.TestsTool.DetailEditor.LinkOn(offset));
            Assert.True(window.TestsTool.ActivateLinkAt(offset));
            Assert.Equal(testPath, window.SourcePath);
            Assert.Equal(8, window.Editor.CaretPosition.Line);

            // Enter on the chosen test goes to its source line.
            window.TestsTool.SelectCase(passed);
            Assert.True(ListKeys.Hold(window.TestsTool.TreeList, chooseFirst: true));
            window.UpdateLayout();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(testPath, window.SourcePath);
            Assert.Equal(3, window.Editor.CaretPosition.Line);

            // A headless picture of the Tests window: tree, toolbar and the failure detail with its difference link.
            window.TestsTool.SelectCase(failed);
            window.ToolDock.Show(ToolWindowIds.Tests);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            using (RenderTargetBitmap shot = new(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                shot.Render(window);
                shot.Save(pngPath, PngBitmapEncoderOptions.Default);
            }
            byte[] png = File.ReadAllBytes(pngPath);
            Assert.True(png.Length > 1000, $"PNG was {png.Length} bytes");
            Assert.Equal(0x89, png[0]);
            Assert.Equal((byte)'P', png[1]);

            // Click to see difference opens the diff titled Expected and Actual.
            window.SettingsKept.Update(settings => settings with { OpenDiffsIn = DiffPlace.Window });
            Button diffButton = window.TestsTool.DiffButton;
            Point centre = diffButton.TranslatePoint(new Point(diffButton.Bounds.Width / 2, diffButton.Bounds.Height / 2), window)!.Value;
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            await Until(() => window.DiffWindows.Any());
            DiffWindow diffs = window.DiffWindows.First();
            Assert.Equal("42", diffs.View.Left.Document.Snapshot.ToString());
            Assert.Equal("41", diffs.View.Right.Document.Snapshot.ToString());
            string[] titles = [.. diffs.View.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).OfType<string>()];
            Assert.Contains("Expected", titles);
            Assert.Contains("Actual", titles);
            diffs.Close();
        }
        finally
        {
            window.SettingsKept.Update(settings => new AppSettings());
            if (File.Exists(pngPath))
            {
                File.Delete(pngPath);
            }
            Assert.False(File.Exists(pngPath));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DoubleClickOnATestGoesToItsSourceLine()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            JunitCase greets = Case("greets", TestOutcome.Passed, 12, path: testPath, line: 4);
            window.TestsTool.Show(Result([greets], exit: 0));
            window.ToolDock.Show(ToolWindowIds.Tests);
            window.UpdateLayout();
            window.TestsTool.SelectCase(greets);
            int index = window.TestsTool.TreeNodes.ToList().FindIndex(node => ReferenceEquals(node.Case, greets));
            Assert.True(index >= 0);
            Control? container = window.TestsTool.TreeList.ContainerFromIndex(index);
            Assert.NotNull(container);
            Point centre = container!.TranslatePoint(new Point(container.Bounds.Width / 2, container.Bounds.Height / 2), window)!.Value;
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            // The double tap itself, raised on the row as the gesture recognizer raises it, must be what opens
            // the test through the tree's own wiring (no OpenSelected shortcut).
            RaiseDoubleTapped(container!);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(testPath, window.SourcePath);
            Assert.Equal(3, window.Editor.CaretPosition.Line);
        }
        finally
        {
            window.Close();
        }
    }

    // ---- run until failure on a fake run, greyed reasons with a folder ----

    [AvaloniaFact]
    public async Task RunUntilFailureLoopsUntilTheFakeRunFailsAndStopsAtItsCap()
    {
        EditorWindow window = await OpenSimpleAsync();
        try
        {
            Assert.Contains("No tests have run yet", window.Actions[EditorActions.RerunTests].WhyNot?.Invoke() ?? string.Empty);
            Assert.Contains("No failed tests", window.Actions[EditorActions.RerunFailedTests].WhyNot?.Invoke() ?? string.Empty);
            Assert.Contains("No test run", window.Actions[EditorActions.StopTests].WhyNot?.Invoke() ?? string.Empty);
            window.Session!.LastTestSelector = new TestSelector(JvmBuildSystem.Maven, "app", string.Empty);

            int calls = 0;
            window.RunTestOverrideForTests = (selector, _) =>
            {
                calls++;
                JunitCase test = calls < 3
                    ? Case("greets", TestOutcome.Passed, 5)
                    : Case("greets", TestOutcome.Failed, 5, detail: "boom on the third pass");
                TestRunResult result = Result([test], exit: calls < 3 ? 0 : 1);
                window.TestsTool.Show(result);
                return Task.FromResult(result);
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(3, calls);
            Assert.Equal("Failed on run #3", window.TestsTool.Summary);
            Assert.False(window.IsRunUntilFailureActive);

            calls = 0;
            window.RunUntilFailureCapForTests = 2;
            window.RunTestOverrideForTests = (selector, _) =>
            {
                calls++;
                TestRunResult result = Result([Case("greets", TestOutcome.Passed, 5)], exit: 0);
                window.TestsTool.Show(result);
                return Task.FromResult(result);
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(2, calls);
            Assert.Contains("without a failure", window.TestsTool.Summary);
        }
        finally
        {
            window.RunTestOverrideForTests = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnrunMethodsReadNullAndSkippedOnlyClassesReadSkipped()
    {
        EditorWindow window = await OpenSimpleAsync();
        try
        {
            ProjectSession session = window.Session!;
            Assert.Null(session.TestOutcomeFor("example.AppTest", "neverRan"));
            Assert.Null(session.TestOutcomeForClass("example.AppTest"));

            session.RecordTestCases([Case("skips", TestOutcome.Skipped, 3)]);
            Assert.Equal(TestOutcome.Skipped, session.TestOutcomeFor("example.AppTest", "skips"));
            Assert.Equal(TestOutcome.Skipped, session.TestOutcomeForClass("example.AppTest"));
            Assert.Null(session.TestOutcomeFor("example.AppTest", "neverRan"));

            // A later pass on the same method outweighs the skip; a failure outweighs a pass.
            session.RecordTestCases([Case("skips", TestOutcome.Passed, 3)]);
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeFor("example.AppTest", "skips"));
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeForClass("example.AppTest"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnUnreadableReportIsNamedInTheHeaderAndStopsRunUntilFailure()
    {
        EditorWindow window = await OpenSimpleAsync();
        try
        {
            TestRunResult result = Result([Case("greets", TestOutcome.Passed, 5)], exit: 0) with
            {
                UnreadableSuites = ["example.BrokenTest"],
            };
            window.TestsTool.Show(result);
            Assert.Equal("1 report unreadable, 1 passed · 5 ms", window.TestsTool.Summary);
            window.TestsTool.Show(result with { Cases = [] });
            Assert.Equal("1 report unreadable", window.TestsTool.Summary);

            window.Session!.LastTestSelector = new TestSelector(JvmBuildSystem.Maven, "app", string.Empty);
            int calls = 0;
            window.RunTestOverrideForTests = (_, _) =>
            {
                calls++;
                return Task.FromResult(result);
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(1, calls);
            Assert.Equal("Stopped on run #1: 1 report unreadable", window.TestsTool.Summary);
        }
        finally
        {
            window.RunTestOverrideForTests = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RunUntilFailureStopsOnCancelledEmptyAndNonZeroRunsAndResetKeepsItsLabel()
    {
        EditorWindow window = await OpenSimpleAsync();
        try
        {
            window.Session!.LastTestSelector = new TestSelector(JvmBuildSystem.Maven, "app", string.Empty);

            // Reset (which every run performs as it starts) must not clear the "Pass #N…" label.
            window.TestsTool.ProgressLabel = "Pass #4…";
            window.TestsTool.Reset();
            Assert.Equal("Pass #4…", window.TestsTool.ProgressLabel);

            int calls = 0;
            window.RunTestOverrideForTests = (_, _) =>
            {
                calls++;
                return Task.FromResult(new TestRunResult(Guid.NewGuid(), "/workspace",
                    new TestSelector(JvmBuildSystem.Maven, "app", string.Empty), 0,
                    [Case("greets", TestOutcome.Passed, 5)], WasCancelled: true));
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(1, calls);
            Assert.Contains("Stopped on run #1", window.TestsTool.Summary);

            calls = 0;
            window.RunTestOverrideForTests = (_, _) =>
            {
                calls++;
                return Task.FromResult(Result([], exit: 0));
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(1, calls);
            Assert.Contains("No tests ran", window.TestsTool.Summary);

            calls = 0;
            window.RunTestOverrideForTests = (_, _) =>
            {
                calls++;
                return Task.FromResult(Result([Case("greets", TestOutcome.Passed, 5)], exit: 2));
            };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(1, calls);
            Assert.Contains("exit code 2", window.TestsTool.Summary);
        }
        finally
        {
            window.RunTestOverrideForTests = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RealReportCaseWithoutSourcePathOpensAtItsMethodLineByEnterAndDoubleClick()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string realPath = Write("src/test/java/example/RealTest.java",
                "package example;\n\nimport org.junit.jupiter.api.Test;\n\nclass RealTest {\n    @Test\n    void greets() {\n        check();\n    }\n\n    void check() {\n    }\n}\n");
            Assert.Equal(7, File.ReadAllLines(realPath).ToList().FindIndex(line => line.Contains("void greets", StringComparison.Ordinal)) + 1);
            // As a real passing report reads: no SourcePath, no line, only class and method names.
            JunitCase greets = new("example.RealTest", "greets", TestOutcome.Passed, null,
                SourcePath: null, Line: null, MethodName: "greets", Duration: TimeSpan.FromMilliseconds(12), Module: null);
            window.TestsTool.Show(Result([greets], exit: 0));
            window.ToolDock.Show(ToolWindowIds.Tests);
            window.UpdateLayout();

            window.TestsTool.SelectCase(greets);
            Assert.True(ListKeys.Hold(window.TestsTool.TreeList, chooseFirst: true));
            window.UpdateLayout();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(realPath, window.SourcePath);
            Assert.Equal(6, window.Editor.CaretPosition.Line);

            // And by double-click, from a different file open.
            window.OpenSource(testPath);
            Assert.Equal(testPath, window.SourcePath);
            window.TestsTool.SelectCase(greets);
            int index = window.TestsTool.TreeNodes.ToList().FindIndex(node => ReferenceEquals(node.Case, greets));
            Assert.True(index >= 0);
            Control? container = window.TestsTool.TreeList.ContainerFromIndex(index);
            Assert.NotNull(container);
            RaiseDoubleTapped(container!);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(realPath, window.SourcePath);
            Assert.Equal(6, window.Editor.CaretPosition.Line);
        }
        finally
        {
            window.Close();
        }
    }

    // ---- rerun failed on a real Maven fixture ----

    [AvaloniaFact]
    public async Task RerunFailedRunsOnlyTheFailedMethodOnTheMavenFixture()
    {
        string folder = WorkspaceImportTests.Copy("maven-layouts");
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(folder, "mvnw")))
        {
            File.SetUnixFileMode(Path.Combine(folder, "mvnw"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        string testFile = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
        string text = File.ReadAllText(testFile);
        File.WriteAllText(testFile, text.Replace(
            "    @Test\n    void greets() {",
            "    @Test\n    void fails() {\n        assertEquals(\"one\", \"two\");\n    }\n\n    @Test\n    void greets() {"));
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
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
            if (session.Snapshot is null)
            {
                WorkspaceSnapshot imported = await session.ImportAsync(cancel);
                Assert.NotNull(imported);
            }
            TestRunResult whole = await session.RunTestsAsync(
                TestSelector.ForClass(session.Snapshot!.BuildSystem, "app", "example.app.AppTest"), cancellationToken: cancel);
            Assert.Contains(whole.Cases, test => test.BaseMethodName == "greets" && test.Outcome == TestOutcome.Passed);
            Assert.Contains(whole.Cases, test => test.BaseMethodName == "fails" && test.Outcome == TestOutcome.Failed);
            Assert.Null(window.Actions[EditorActions.RerunFailedTests].WhyNot?.Invoke());

            Assert.True(window.Actions.TryExecute(EditorActions.RerunFailedTests));
            await Until(() => !session.IsTestRunActive && session.LastTestSelector?.Scope == TestSelectorScope.Multi, cancel);
            JunitCase rerun = Assert.Single(session.LastTestCases);
            Assert.Equal("fails", rerun.BaseMethodName);
            Assert.Equal(TestOutcome.Failed, rerun.Outcome);
            Assert.Contains("1 failed", window.TestsTool.Summary);
            Assert.True(window.TestsTool.DiffButton.IsVisible);
        }
        finally
        {
            if (window.Session is { } running)
            {
                await running.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task RerunFailedRunsOnlyTheFailedMethodOnTheGradleFixture()
    {
        string folder = WorkspaceImportTests.Copy("gradle-layouts");
        if (!OperatingSystem.IsWindows() && File.Exists(Path.Combine(folder, "gradlew")))
        {
            File.SetUnixFileMode(Path.Combine(folder, "gradlew"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        TestRunAndDebugTests.RelaxGradleLayoutJdks(folder);
        string testFile = Path.Combine(folder, "app", "src", "test", "java", "example", "app", "AppTest.java");
        string text = File.ReadAllText(testFile);
        File.WriteAllText(testFile, text.Replace(
            "    @Test\n    void greets() {",
            "    @Test\n    void fails() {\n        assertEquals(\"one\", \"two\");\n    }\n\n    @Test\n    void greets() {"));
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
            ProjectSession session = window.Session ?? throw new InvalidOperationException("No project session");
            if (session.Snapshot is null)
            {
                WorkspaceSnapshot imported = await session.ImportAsync(cancel);
                Assert.NotNull(imported);
            }
            TestRunResult whole = await session.RunTestsAsync(
                TestSelector.ForClass(session.Snapshot!.BuildSystem, "app", "example.app.AppTest"), cancellationToken: cancel);
            Assert.Contains(whole.Cases, test => test.BaseMethodName == "greets" && test.Outcome == TestOutcome.Passed);
            Assert.Contains(whole.Cases, test => test.BaseMethodName == "fails" && test.Outcome == TestOutcome.Failed);
            Assert.Null(window.Actions[EditorActions.RerunFailedTests].WhyNot?.Invoke());

            Assert.True(window.Actions.TryExecute(EditorActions.RerunFailedTests));
            await Until(() => !session.IsTestRunActive && session.LastTestSelector?.Scope == TestSelectorScope.Multi, cancel);
            JunitCase rerun = Assert.Single(session.LastTestCases);
            Assert.Equal("fails", rerun.BaseMethodName);
            Assert.Equal(TestOutcome.Failed, rerun.Outcome);
            Assert.Equal("app", rerun.Module);
            Assert.Contains("1 failed", window.TestsTool.Summary);
        }
        finally
        {
            if (window.Session is { } running)
            {
                await running.CancelAsync();
            }
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    private async Task<EditorWindow> OpenAsync()
    {
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        if (window.Session?.Snapshot is null)
        {
            try
            {
                await window.Session!.ImportAsync(TestContext.Current.CancellationToken);
            }
            catch (Exception)
            {
                // The folder's own model may stay unread with an empty pom; the links' customary layouts still resolve.
            }
        }
        window.UpdateLayout();
        return window;
    }

    private async Task<EditorWindow> OpenSimpleAsync()
    {
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    /// <summary>Waits, the UI thread turning, until <paramref name="holds"/> holds; fails after ten seconds (or the limit).</summary>
    private static async Task Until(Func<bool> holds, CancellationToken cancel = default)
    {
        long deadline = Environment.TickCount64 + (cancel == default ? 10_000 : 600_000);
        while (!holds())
        {
            Assert.True(Environment.TickCount64 < deadline && !cancel.IsCancellationRequested, "condition never became true");
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Dispatcher.UIThread.RunJobs();
    }
}
