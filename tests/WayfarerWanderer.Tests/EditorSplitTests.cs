using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Split editors, from Passenger v0.5.2: a file opened again right of or below its group, the keys moved between
/// the groups, one text edited in two of them, a group gone with its last tab, and the groups joined again.</summary>
public sealed class EditorSplitTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-editor-splits-");
    private readonly string main;
    private readonly string service;
    private readonly string helper;

    public EditorSplitTests()
    {
        Write("pom.xml", "<project />");
        main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    void run() {\n    }\n}\n");
        service = Write("src/main/java/demo/OrderService.java", "package demo;\n\nclass OrderService {}\n");
        helper = Write("src/main/java/demo/Helper.java", "package demo;\n\nclass Helper {}\n");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public async Task EditorHooksRunOncePerGroupAndConventionsReachEveryVisibleCopy()
    {
        string config = Write(".editorconfig", "root = true\n[*.java]\nindent_style = space\nindent_size = 2\nmax_line_length = 96\n");
        EditorWindow window = await OpenAsync();
        AppSettings saved = window.SettingsKept.Value;
        try
        {
            window.SettingsKept.Update(s => s with { IndentGuides = GuideStyle.Levels, ShowRuler = true, RulerColumn = 80 });
            window.OpenSource(main);
            List<CodeEditor> registered = [];
            window.Splits.ForEachEditor(registered.Add);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            window.StepSplit(1);
            window.StepSplit(-1);
            Assert.Equal(window.Splits.Groups.Select(g => g.Editor), registered);
            Assert.Equal(3, registered.Distinct().Count());
            await Wait.UntilAsync(() => registered.All(e => e.GuideDepthAt(3, 0) is not null));
            Assert.All(registered, editor => Assert.Equal(96, Column(editor)));

            window.OpenSource(config);
            window.Editor.Select(new TextRange(0, window.Editor.Document.Snapshot.Length));
            window.Editor.Type("root = true\n[*.java]\nindent_style = space\nindent_size = 3\nmax_line_length = 72\n");
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            Assert.All(registered.Take(2), editor => Assert.Equal(72, Column(editor)));
            Assert.True(window.CloseTab(window.ShownDocument!));
            Assert.All(registered, editor =>
            {
                Assert.Equal(new IndentOptions(3, false, 3), editor.Indent);
                Assert.Equal(72, Column(editor));
            });
            window.SettingsKept.Update(s => s with { IndentGuides = GuideStyle.Off, ShowRuler = false });
            await Wait.UntilAsync(() => registered.All(e => e.GuideDepthAt(3, 0) is null && Column(e) == 0));
            Assert.Equal(3, registered.Count);
        }
        finally
        {
            window.SettingsKept.Update(_ => saved);
            window.Close();
        }

        static int Column(CodeEditor editor) => (int)typeof(CodeEditor).GetProperty("RulerColumn",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;
    }

    [AvaloniaFact]
    public async Task AClickSwitchesFindAndReplaceWithoutLosingTheOtherQuery()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(service);
            Assert.True(window.Actions.TryExecute(AppActions.Find));
            right.FindBar.QueryBox.Text = "OrderService";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Point at = left.Editor.TranslatePoint(left.Editor.PointOf(8), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(left.Editor, window.Editor);
            Assert.True(window.Actions.TryExecute(AppActions.Replace));
            left.FindBar.QueryBox.Text = "run";
            left.FindBar.ReplaceBox.Text = "start";
            Dispatcher.UIThread.RunJobs();
            Assert.Same(left.FindBar, window.FindBar);
            Assert.True(left.FindBar.ReplaceShown);
            Assert.Equal("1/1", left.FindBar.CountText);
            Assert.Equal("OrderService", right.FindBar.QueryBox.Text);
            Assert.Equal("1/1", right.FindBar.CountText);
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.All(window.Splits.Groups, group => Assert.Equal(theme, group.Editor.ActualThemeVariant));
                if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    frame.Save(Path.Combine(folder, $"split-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }

            left.FindBar.FindControl<Button>("ReplaceAllButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("void start()", left.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.False(right.Editor.Document.IsModified);
            Assert.True(right.Editor.Focus());
            Assert.Same(right.FindBar, window.FindBar);
            Assert.Equal("OrderService", window.FindBar.QueryBox.Text);
            left.Editor.Document.Undo();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("java", "Main.java")]
    [InlineData("kotlin", "Main.kt")]
    public async Task SplitCompletionSharesOneServerDocumentUntilTheLastTabCloses(string language, string name)
    {
        string path = Write(name, "class Example {}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            var transport = TestLanguageSession.Install(window, root, language,
                TestLanguageSession.For("textDocument/completion", _ => TestLanguageSession.Json("""[{"label":"Example"}]""")));
            int Sent(string method) => transport.Sent.Count(m => m.TryGetProperty("method", out var value)
                && value.GetString() == "textDocument/" + method);

            window.OpenSource(path);
            OpenDocument document = window.ShownDocument!;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
            await Wait.UntilAsync(() => window.Completion.IsOpen);
            Assert.Equal(1, Sent("didOpen"));
            window.StepSplit(1);
            Assert.False(window.Completion.IsOpen);
            Assert.Same(document, window.ShownDocument);
            Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
            await Wait.UntilAsync(() => window.Completion.IsOpen);
            Assert.Equal(2, Sent("completion"));
            Assert.Equal(1, Sent("didOpen"));
            Assert.Equal(0, Sent("didChange"));
            Assert.True(window.CloseTab(document));
            Assert.Same(document, window.ShownDocument);
            Assert.Equal(0, Sent("didClose"));
            Assert.True(window.CloseTab(document));
            Assert.Null(window.FindOpenDocument(path));
            window.OpenSource(path);
            Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
            await Wait.UntilAsync(() => Sent("didOpen") == 2);
            Assert.NotSame(document, window.ShownDocument);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SplitRightAndDownOpenTheFileInANewGroupAndFocusItsEditor()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.False(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(main);
            EditorGroup first = window.Splits.Active;
            Assert.False(window.Splits.IsSplit);
            Assert.False(window.RunFromMenu(AppActions.Unsplit));
            Assert.False(window.RunFromMenu(AppActions.NextSplit));

            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorSplits.SplitNode across = Assert.IsType<EditorSplits.SplitNode>(window.Splits.Root);
            Assert.Equal(Orientation.Horizontal, across.Orientation);
            Assert.Equal(2, window.Splits.Groups.Count);
            EditorGroup right = window.Splits.Active;
            Assert.NotSame(first, right);
            Assert.Same(right, window.Splits.Groups[1]);
            // The window's editor and bars are the new group's own; the first keeps its editor, as live as it was.
            Assert.Same(right.Editor, window.Editor);
            Assert.Same(right.FindBar, window.FindBar);
            Assert.Same(right.NavigationBar, window.NavigationBar);
            Assert.True(right.Body.IsVisualAncestorOf(right.Editor));
            Assert.NotSame(first.Editor, right.Editor);
            Assert.True(first.Body.IsVisualAncestorOf(first.Editor));
            Assert.True(first.Editor.IsVisible);
            Assert.False(first.Editor.IsReadOnly);
            Assert.True(first.Editor.Focusable);
            Assert.Same(window.FindOpenDocument(main), first.Editor.Document);
            Assert.Equal(main, window.SourcePath);
            Assert.Same(first.Tabs.Active, right.Tabs.Active);
            Assert.True(right.IsCurrent);
            Assert.False(first.IsCurrent);

            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            Assert.Equal(3, window.Splits.Groups.Count);
            EditorSplits.SplitNode top = Assert.IsType<EditorSplits.SplitNode>(window.Splits.Root);
            EditorSplits.SplitNode down = Assert.IsType<EditorSplits.SplitNode>(top.Second);
            Assert.Equal(Orientation.Vertical, down.Orientation);
            Assert.Same(window.Splits.Active, window.Splits.Groups[2]);
            Assert.True(right.Editor.IsVisible);
            Assert.Equal(3, window.Splits.Groups.Select(g => g.Editor).Distinct().Count());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachGroupsNavigationBarFollowsItsOwnFileAndTheCodeStandsStillBetweenThem()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // The Java server outlines each file: its package, its type and, in Main, its method.
            TestLanguageSession.Install(window, root, responder: TestLanguageSession.For("textDocument/documentSymbol", asked =>
                TestLanguageSession.Json(asked.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!.EndsWith("Main.java", StringComparison.Ordinal)
                    ? MainOutline : ServiceOutline)));
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            window.Editor.GoTo(new TextPosition(3, 6));
            await Settled(window, () => window.NavigationBar.Shown.SequenceEqual(["demo", "Main", "run()"]));
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(service);
            window.Editor.GoTo(new TextPosition(2, 8));
            await Settled(window, () => window.NavigationBar.Shown.SequenceEqual(["demo", "OrderService"]));
            Assert.Same(right.NavigationBar, window.NavigationBar);

            // The group left keeps its own bar, naming where its caret is, as high as the other.
            Assert.Equal(["demo", "Main", "run()"], left.NavigationBar.Shown);
            Assert.Equal(right.NavigationBar.Bar.Bounds.Height, left.NavigationBar.Bar.Bounds.Height);
            double leftTop = FirstLine(left.Editor);
            double rightTop = FirstLine(right.Editor);
            Assert.Equal(leftTop, rightTop);

            // Worked in the other group, each bar still names its own file's caret; no line moves.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            window.UpdateLayout();
            Assert.Same(left.NavigationBar, window.NavigationBar);
            Assert.Equal(["demo", "Main", "run()"], left.NavigationBar.Shown);
            Assert.Equal(["demo", "OrderService"], right.NavigationBar.Shown);
            Assert.Equal(leftTop, FirstLine(left.Editor));
            Assert.Equal(rightTop, FirstLine(right.Editor));

            // A press on another group's bar works in its group.
            Point on = right.NavigationBar.Bar.TranslatePoint(new Point(right.NavigationBar.Bar.Bounds.Width - 8, 8), window)!.Value;
            window.MouseDown(on, MouseButton.Left);
            window.MouseUp(on, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(right, window.Splits.Active);

            // Turned off, no group has a bar, nor has a split made after.
            window.SettingsKept.Update(s => s with { ShowNavigationBar = false });
            Dispatcher.UIThread.RunJobs();
            Assert.All(window.Splits.Groups, g => Assert.False(g.NavigationBar.Bar.IsVisible));
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            Assert.False(window.NavigationBar.Bar.IsVisible);
            window.SettingsKept.Update(s => s with { ShowNavigationBar = true });
            Dispatcher.UIThread.RunJobs();
            Assert.All(window.Splits.Groups, g => Assert.True(g.NavigationBar.Bar.IsVisible));
        }
        finally
        {
            window.Close();
        }

        double FirstLine(CodeEditor editor)
        {
            window.UpdateLayout();
            return editor.TranslatePoint(editor.PointOf(0), window)!.Value.Y;
        }
    }

    private const string MainOutline = """
        [{ "name": "demo", "kind": 4, "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 13 } },
           "selectionRange": { "start": { "line": 0, "character": 8 }, "end": { "line": 0, "character": 12 } } },
         { "name": "Main", "kind": 5, "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 5, "character": 1 } },
           "selectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 10 } },
           "children": [
             { "name": "run()", "detail": ": void", "kind": 6, "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 4, "character": 5 } },
               "selectionRange": { "start": { "line": 3, "character": 9 }, "end": { "line": 3, "character": 12 } } }
           ] }]
        """;

    private const string ServiceOutline = """
        [{ "name": "demo", "kind": 4, "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 13 } },
           "selectionRange": { "start": { "line": 0, "character": 8 }, "end": { "line": 0, "character": 12 } } },
         { "name": "OrderService", "kind": 5, "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 2, "character": 21 } },
           "selectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 18 } } }]
        """;

    /// <summary>Waits, running the window's work, until a condition holds; fails after five seconds.</summary>
    private static async Task Settled(EditorWindow window, Func<bool> holds)
    {
        await Wait.UntilAsync(holds, "the window to settle", each: window.UpdateLayout);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(holds());
    }

    [AvaloniaFact]
    public async Task NextAndPreviousSplitFocusTheGroupsOwnEditor()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(service);
            Assert.Equal(["Main.java", "OrderService.java"], right.Tabs.Tabs.Select(t => t.Document.Name));
            Assert.Equal(["Main.java"], left.Tabs.Tabs.Select(t => t.Document.Name));
            window.Editor.Selections = SelectionSet.Single(10);

            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(left, window.Splits.Active);
            Assert.Equal(main, window.SourcePath);
            Assert.Same(left.Tabs, window.EditorTabs);
            Assert.Same(left.Editor, window.Editor);
            // The group left shows its own file still, its carets where they were.
            Assert.Same(window.FindOpenDocument(service), right.Editor.Document);
            Assert.Equal(10, right.Editor.Selections.Primary.Caret);
            Assert.Equal(10, right.Tabs.ViewOf(right.Tabs.Active!).Selections.Primary.Caret);

            Assert.True(window.RunFromMenu(AppActions.PreviousSplit));
            Assert.Same(right, window.Splits.Active);
            Assert.Equal(service, window.SourcePath);
            Assert.Equal(10, window.Editor.Selections.Primary.Caret);

            // Each strip has designers' buttons of its own, the window's those of the group worked in.
            Assert.Same(right.Tabs.Tools, window.FxmlModes.Parent);
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(left.Tabs.Tools, window.FxmlModes.Parent);
            Assert.NotEmpty(right.Tabs.Tools.Children);

            // Move to Opposite Group: the tab leaves its group for the one beside it.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.True(window.RunFromMenu(AppActions.MoveToOppositeGroup));
            Assert.Same(left, window.Splits.Active);
            Assert.Equal(service, window.SourcePath);
            Assert.Equal(["Main.java", "OrderService.java"], left.Tabs.Tabs.Select(t => t.Document.Name));
            Assert.Equal(["Main.java"], right.Tabs.Tabs.Select(t => t.Document.Name));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RightClickingAnotherSplitWorksInItAndOpensItsMenuAtTheClick()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(service);
            Assert.Same(left, window.Splits.Groups[0]);
            CodeEditor other = left.Editor;
            Assert.Same(window.FindOpenDocument(main), other.Document);
            window.UpdateLayout();

            // A real right press on the other editor's text (its void run line).
            TextSnapshot snapshot = other.Document.Snapshot;
            int line = snapshot.GetLineFromOffset(snapshot.ToString().IndexOf("void run", StringComparison.Ordinal));
            Point inEditor = other.PointOf(snapshot.GetLineStart(line) + 6);
            Point inWindow = other.TranslatePoint(inEditor, window)!.Value;
            window.MouseDown(inWindow, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            // Its group is worked in (its editor and file the window's), the caret at the click, menu open.
            Assert.Same(left, window.Splits.Active);
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(line, window.Editor.CaretPosition.Line);
            Assert.NotNull(window.OpenContextMenu);
            window.OpenContextMenu?.Close();
            window.MouseUp(inWindow, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EditingAHiddenTabOnlyUpdatesItsOwningStrip()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            OpenDocument hidden = window.ShownDocument!;
            window.Editor.Selections = SelectionSet.Single(8);
            EditorGroup left = window.Splits.Active;
            window.OpenSource(service);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Assert.False(window.EditorTabs.Has(hidden));
            window.ApplyEditsAsOneUndo(hidden, [new TextEdit(0, 0, "//\n")]);
            Assert.Equal(11, left.Tabs.ViewOf(hidden).Selections.Primary.Caret);
            Assert.Equal(0, window.EditorTabs.ViewOf(hidden).Selections.Primary.Caret);
            hidden.Text.Undo();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachGroupKeepsItsOneEditorThroughTabSwitchesAndOtherSplits()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            EditorGroup left = window.Splits.Active;
            CodeEditor leftEditor = left.Editor;
            Assert.Same(leftEditor, window.Editor);
            window.OpenSource(main);
            window.OpenSource(service);
            Assert.Same(leftEditor, window.Editor);

            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            CodeEditor rightEditor = right.Editor;
            Control? leftHost = leftEditor.Parent as Control;
            Control? rightHost = rightEditor.Parent as Control;
            window.OpenSource(helper);
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(leftEditor, window.Editor);
            Assert.True(window.RunFromMenu(AppActions.PreviousTab));
            Assert.Equal(main, window.SourcePath);
            Assert.Same(window.FindOpenDocument(helper), rightEditor.Document);
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            CodeEditor bottomEditor = window.Editor;
            Assert.NotSame(leftEditor, bottomEditor);
            Assert.True(window.RunFromMenu(AppActions.CloseTab));

            // Neither editor was replaced or moved to another host meanwhile, and both still take the keys.
            Assert.Same(leftEditor, left.Editor);
            Assert.Same(rightEditor, right.Editor);
            Assert.Same(leftHost, leftEditor.Parent);
            Assert.Same(rightHost, rightEditor.Parent);
            Assert.True(rightEditor.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.Same(right, window.Splits.Active);
            Assert.True(leftEditor.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.Same(left, window.Splits.Active);
            Assert.True(leftEditor.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEditInOneSplitIsUndoneAndRedoneFromTheOther()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            string before = window.Editor.Document.Snapshot.ToString();
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            right.Editor.Selections = SelectionSet.Single(0);
            right.Editor.Type("// right\n");
            string edited = right.Editor.Document.Snapshot.ToString();

            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(left.Editor, window.Editor);
            Assert.True(left.Editor.TryExecute(Passenger.Editor.EditorActions.Undo));
            Assert.Equal(before, left.Editor.Document.Snapshot.ToString());
            Assert.Equal(before, right.Editor.Document.Snapshot.ToString());
            Assert.False(window.ShownDocument!.IsModified);

            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.True(right.Editor.TryExecute(Passenger.Editor.EditorActions.Redo));
            Assert.Equal(edited, left.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TwoSplitsOfOneFileKeepTheirOwnCaretsAndScrollAsTheKeysGoBetweenThem()
    {
        string tall = Write("src/main/java/demo/Tall.java", "class Tall {\n" + string.Concat(Enumerable.Repeat("    // filler\n", 300)) + "}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.OpenSource(tall);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.UpdateLayout();
            left.Editor.Selections = SelectionSet.Single(3);
            right.Editor.Selections = SelectionSet.Single(2000);
            left.Editor.ScrollTo(new Vector(0, 200));
            right.Editor.ScrollTo(new Vector(0, 1600));
            (int, Vector) wasLeft = View(left.Editor);
            (int, Vector) wasRight = View(right.Editor);
            Assert.NotEqual(wasLeft.Item2, wasRight.Item2);

            // Worked in either, both stand as they were left.
            for (int i = 0; i < 3; i++)
            {
                Assert.True(window.RunFromMenu(AppActions.NextSplit));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(wasLeft, View(left.Editor));
                Assert.Equal(wasRight, View(right.Editor));
            }

            // Another tab shown in one and the file again: that split's own place, the other's untouched.
            Assert.Same(left, window.Splits.Active);
            window.OpenSource(main);
            window.OpenSource(tall);
            window.UpdateLayout();
            Assert.Equal(wasLeft, View(left.Editor));
            Assert.Equal(wasRight, View(right.Editor));

            // An edit above the other's caret carries it along with its text.
            left.Editor.Selections = SelectionSet.Single(0);
            left.Editor.Type("ab");
            Assert.Equal(2, left.Editor.Selections.Primary.Caret);
            Assert.Equal(2002, right.Editor.Selections.Primary.Caret);
        }
        finally
        {
            window.Close();
        }

        static (int, Vector) View(CodeEditor editor) => (editor.Selections.Primary.Caret, editor.ScrollOffset);
    }

    [AvaloniaFact]
    public async Task SettingsAndFoldsReachEverySplitsEditorAndOneMadeLater()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.SettingsKept.Update(s => s with { EditorFontSize = 21 });
            Dispatcher.UIThread.RunJobs();
            Assert.All(window.Splits.Groups, g => Assert.Equal(21, g.Editor.FontSize));
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            Assert.Equal(3, window.Splits.Groups.Count);
            Assert.All(window.Splits.Groups, g => Assert.Equal(21, g.Editor.FontSize));
            Assert.All(window.Splits.Groups, g => Assert.Same(window.Editor.FoldRegions, g.Editor.FoldRegions));
            Assert.All(window.Splits.Groups, g => Assert.NotNull(g.Editor.Highlighter));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ASplitThatGoesHoldsNothingItShowedWhileTheFileStaysOpen()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            WeakReference gone = HeldGroup(window);
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            Assert.False(window.Splits.IsSplit);
            Assert.NotNull(window.FindOpenDocument(main));
            Assert.Same(window.FindOpenDocument(main), window.Editor.Document);
            await LetGoAsync(window, gone);
        }
        finally
        {
            window.Close();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference HeldGroup(EditorWindow window) => new(window.Splits.Active.Editor);
    }

    [AvaloniaFact]
    public async Task EachSplitHasItsOwnPreviewOfItsFile()
    {
        string guide = Write("guide.md", "# Guide\n\nLeft words.\n");
        string notes = Write("notes.md", "# Notes\n\nRight words.\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(guide);
            window.ChooseLayout(WayfarerWanderer.App.Shell.State.PaneKind.Markdown, WayfarerWanderer.App.Shell.State.PaneView.Split);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(notes);
            await Wait.UntilAsync(() => left.MarkdownPreview.Drawn > 0 && right.MarkdownPreview.Text.Contains("Right words.", StringComparison.Ordinal));
            Assert.True(left.MarkdownPreview.IsVisible);
            Assert.True(right.MarkdownPreview.IsVisible);
            Assert.Contains("Left words.", left.MarkdownPreview.Text, StringComparison.Ordinal);

            // Worked in the other, both previews stay; a Java file there puts only that split's away.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(left.MarkdownPreview, window.MarkdownPreview);
            Assert.True(right.MarkdownPreview.IsVisible);
            window.OpenSource(main);
            Assert.False(left.MarkdownPreview.IsVisible);
            Assert.False(left.Tools.PreviewLayouts.IsVisible);
            Assert.True(right.MarkdownPreview.IsVisible);
            Assert.True(right.Tools.PreviewLayouts.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDesignerStandsInTheSplitWorkedInAndOutlivesTheSplitThatHadIt()
    {
        string first = Write("first.fxml", "<?import javafx.scene.layout.VBox?>\n<VBox/>\n");
        string second = Write("second.fxml", "<?import javafx.scene.layout.HBox?>\n<HBox/>\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(first);
            window.ChooseFxmlMode(FxmlViewMode.Design);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(second);
            Holds(right, "HBox");
            // The other split's view shows its code, its modes still offered.
            Assert.False(left.Layout.SidesShown);
            Assert.True(left.Tools.FxmlModes.IsVisible);

            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Holds(left, "VBox");
            Assert.False(right.Layout.SidesShown);

            // A Java file worked in leaves the designer on the split that has a view.
            window.OpenSource(main);
            Assert.False(window.FxmlDesignShown);
            Holds(right, "HBox");

            // An edit made in the designer is the file's own text, undone from its editor.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            string before = right.Editor.Document.Snapshot.ToString();
            Assert.True(window.FxmlDesigner.SetProperty(window.FxmlDesigner.Model!.Root!, "spacing", "8"));
            Assert.Contains("spacing=\"8\"", right.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.NotNull(right.Editor.Document.Undo());
            Assert.Equal(before, right.Editor.Document.Snapshot.ToString());

            // The split that has it goes: the designer goes on in the one left.
            Assert.True(window.RunFromMenu(AppActions.UnsplitAll));
            Holds(window.Splits.Active, "HBox");
            Assert.True(window.CloseTab(window.ShownDocument!));
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(first);
            Holds(window.Splits.Active, "VBox");
            Assert.True(window.CloseTab(window.ShownDocument!));
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            Assert.False(window.Splits.IsSplit);
            window.OpenSource(first);
            Holds(window.Splits.Active, "VBox");
        }
        finally
        {
            window.ChooseFxmlMode(FxmlViewMode.Code);
            window.Close();
        }

        void Holds(EditorGroup group, string root)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(group.Layout.SidesShown);
            Assert.True(group.Body.IsVisualAncestorOf(window.FxmlDesigner.Left));
            Assert.True(group.Body.IsVisualAncestorOf(window.FxmlPreview));
            Assert.Equal(root, window.FxmlDesigner.Model?.Root?.Name);
        }
    }

    [AvaloniaFact]
    public async Task OneFileInTwoSplitsIsOneTextAndAnEditInOneShowsInTheOther()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            OpenDocument opened = window.ShownDocument!;
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Assert.Same(opened, window.ShownDocument);
            Assert.Single(window.OpenSourcePaths, p => PathNames.Same(p, main));
            CodeEditor other = left.Editor;
            Assert.Same(opened.Text, other.Document);
            Assert.Same(opened.Text, window.Editor.Document);

            window.Editor.Selections = SelectionSet.Single(0);
            window.Editor.Type("// edited\n");
            Assert.StartsWith("// edited\n", other.Document.Snapshot.ToString());
            Assert.True(opened.IsModified);

            // Worked in, the left group's editor shows the edit, and the right one is on the same text.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(opened.Text, window.Editor.Document);
            Assert.Same(opened.Text, window.Splits.Groups[1].Editor.Document);
            Assert.StartsWith("// edited\n", window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClosingASplitsLastTabCollapsesItAndTheFileGoesWithItsLastTab()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(service);
            EditorGroup right = window.Splits.Active;
            WeakReference serviceDocument = Held(window.ShownDocument!);
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            EditorGroup bottom = window.Splits.Active;
            Assert.Equal(3, window.Splits.Groups.Count);

            // The bottom group's only tab closes: the group goes, the file stays open where it still has a tab.
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            Assert.Equal(2, window.Splits.Groups.Count);
            Assert.DoesNotContain(bottom, window.Splits.Groups);
            Assert.NotSame(window.FindOpenDocument(service), bottom.Editor.Document);
            Assert.Null(bottom.Dock.Parent);
            Assert.NotNull(window.FindOpenDocument(service));
            Assert.Same(right, window.Splits.Active);
            Assert.True(right.Body.IsVisualAncestorOf(window.Editor));

            // A group's tab closed from its strip: its file goes once no other group has a tab of it.
            Assert.True(window.CloseTab(right, right.Tabs.Tabs.First(t => t.Document.Name == "OrderService.java").Document));
            Assert.Null(window.FindOpenDocument(service));
            Assert.DoesNotContain(window.OpenSourcePaths, p => PathNames.Same(p, service));
            Assert.Equal(main, window.SourcePath);
            Assert.True(window.CloseTab(right, right.Tabs.Active!));
            Assert.False(window.Splits.IsSplit);
            Assert.Same(left, window.Splits.Active);
            Assert.True(left.Body.IsVisualAncestorOf(window.Editor));
            Assert.Same(left.Editor, window.Editor);
            Assert.Equal(main, window.SourcePath);
            Assert.NotNull(window.FindOpenDocument(main));

            await LetGoAsync(window, serviceDocument);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnsplitJoinsOneSplitAndUnsplitAllJoinsThemAll()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup first = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(service);
            EditorGroup second = window.Splits.Active;
            window.EditorTabs.Pin(window.ShownDocument!, true);
            Assert.True(window.RunFromMenu(AppActions.SplitDown));
            window.OpenSource(helper);
            EditorGroup third = window.Splits.Active;
            Assert.Equal(3, window.Splits.Groups.Count);

            // Unsplit from the third: the split it shares with the second joins, the second's tabs after its own.
            Assert.True(window.RunFromMenu(AppActions.Unsplit));
            Assert.Equal([first, third], window.Splits.Groups);
            Assert.Same(third, window.Splits.Active);
            Assert.Equal(["OrderService.java", "Helper.java", "Main.java"], third.Tabs.Tabs.Select(t => t.Document.Name));
            Assert.True(third.Tabs.IsPinned(third.Tabs.Tabs[0].Document));
            Assert.DoesNotContain(second.Editor.Document, new[] { main, service, helper }.Select(p => window.FindOpenDocument(p)));
            Assert.Empty(second.Tabs.Tabs);

            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Assert.Equal(3, window.Splits.Groups.Count);
            Assert.True(window.RunFromMenu(AppActions.UnsplitAll));
            Assert.False(window.Splits.IsSplit);
            EditorGroup only = Assert.Single(window.Splits.Groups);
            Assert.Same(only, window.Splits.Active);
            Assert.True(only.Body.IsVisualAncestorOf(window.Editor));
            Assert.Equal(3, only.Tabs.Tabs.Count);
            Assert.All(new[] { main, service, helper }, path => Assert.NotNull(window.FindOpenDocument(path)));
            Assert.Same(only.Editor, window.Editor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATabsMenuSplitsAndJoinsItsOwnGroupAndTheWindowMenuListsTheSplits()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.OpenSource(service);
            EditorGroup first = window.Splits.Active;
            OpenDocument mainDocument = first.Tabs.Tabs[0].Document;
            ContextMenu menu = new();
            FillMenu(window, first, mainDocument, menu);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => (string?)item.Header == "Split Right" && item.IsEnabled);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => (string?)item.Header == "Unsplit" && !item.IsEnabled);
            MenuItem splitDown = menu.Items.OfType<MenuItem>().First(item => (string?)item.Header == "Split Down");
            splitDown.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(window.Splits.IsSplit);
            Assert.Same(mainDocument, window.ShownDocument);
            Assert.Equal(Orientation.Vertical, Assert.IsType<EditorSplits.SplitNode>(window.Splits.Root).Orientation);

            Assert.Contains(window.Actions.Registry[AppActions.SplitRight]!.Menus, place => place.Path == "Window/Editor Tabs");
            Assert.Contains(window.Actions.Registry[AppActions.MoveToOppositeGroup]!.Menus, place => place.Path == "Window");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task VsCodesChordMovesTheKeysToTheNextSplitFromTheEditor()
    {
        AppActions.Choose(KeymapPreset.VSCode, new Dictionary<string, string[]>());
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            Assert.True(window.Editor.Focus());
            string before = window.Editor.Document.Snapshot.ToString();

            // Ctrl+K, Ctrl+Right: the editor resolves the chord but runs no window action; the window runs Next Split.
            Chord(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(left, window.Splits.Active);
            Chord(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Same(right, window.Splits.Active);
            Assert.Equal(before, window.Editor.Document.Snapshot.ToString());
            // An editor's own chord still goes to the editor: Ctrl+K, Ctrl+C comments the line out, the splits as they were.
            window.Editor.Focus();
            window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
            window.KeyRelease(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            Dispatcher.UIThread.RunJobs();
            Assert.Same(right, window.Splits.Active);
            Assert.NotEqual(before, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            AppActions.Choose(KeymapPreset.VisualStudio, new Dictionary<string, string[]>());
            window.Close();
        }

        static void Chord(EditorWindow window, Key arrow, PhysicalKey physical)
        {
            window.Editor.Focus();
            window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
            window.KeyRelease(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
            window.KeyPress(arrow, RawInputModifiers.Control, physical, null);
            window.KeyRelease(arrow, RawInputModifiers.Control, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ReopenClosedTabBringsATabBackToItsOwnSplitWhileAnotherHasTheFile()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            EditorGroup right = window.Splits.Active;
            window.OpenSource(service);
            window.OpenSource(helper);
            OpenDocument mainDocument = right.Tabs.Tabs[0].Document;
            right.Tabs.Pin(mainDocument, true);
            Assert.True(window.RunFromMenu(AppActions.PreviousTab));
            Assert.True(window.RunFromMenu(AppActions.PreviousTab));
            Assert.Same(mainDocument, window.ShownDocument);
            window.Editor.Selections = SelectionSet.Single(20);
            Assert.True(window.CloseTab(right, mainDocument));
            Assert.Same(mainDocument, left.Tabs.Active);

            // Worked in the left split meanwhile, the tab still goes back to the right one, pinned, first, at its caret.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.Same(left, window.Splits.Active);
            Assert.True(window.RunFromMenu(AppActions.ReopenClosedTab));
            Assert.Same(right, window.Splits.Active);
            Assert.Same(mainDocument, window.ShownDocument);
            Assert.Equal(["Main.java", "OrderService.java", "Helper.java"], right.Tabs.Tabs.Select(t => t.Document.Name));
            Assert.True(right.Tabs.IsPinned(mainDocument));
            Assert.Equal(20, window.Editor.Selections.Primary.Caret);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnotherSplitFollowsItsFilesBreakpointsWrapAndIndent()
    {
        Write(".editorconfig", "root = true\n\n[*.java]\nindent_style = tab\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            EditorGroup left = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(service);
            CodeEditor other = left.Editor;
            Assert.Equal(left.Tabs.Active!.Indentation.Options, other.Indent);
            Assert.True(other.Indent.UseTabs);

            // A breakpoint set in the other split's file, not the one worked in, redraws its gutter.
            int changes = 0;
            window.Breakpoints.Changed += (_, _) => changes++;
            window.Breakpoints.Set(main, 3);
            Assert.Equal(1, changes);
            Assert.True(window.Breakpoints.Remove(main, 3));
            Assert.Equal(2, changes);

            // Soft-Wrap turned on for the file in one split wraps it in the other.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.False(window.Splits.Groups[1].Editor.SoftWrap);
            window.OpenSource(service);
            Assert.True(window.RunFromMenu(AppActions.SoftWrap));
            Assert.True(window.Editor.SoftWrap);
            Assert.True(window.Splits.Groups[1].Editor.SoftWrap);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileClosedInItsOnlyGroupIsLetGoOf()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.OpenSource(service);
            WeakReference held = Held(window.ShownDocument!);
            Assert.True(window.CloseTab(window.ShownDocument!));
            await LetGoAsync(window, held);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Waits for what was posted and drawn meanwhile to land, then asks that nothing holds a closed file; failing,
    /// says what in the window still does.</summary>
    private static async Task LetGoAsync(EditorWindow window, WeakReference held)
    {
        for (int i = 0; i < 20 && held.IsAlive; i++)
        {
            Dispatcher.UIThread.RunJobs(DispatcherPriority.SystemIdle);
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "what still holds the document lets go between collections");
            Dispatcher.UIThread.RunJobs(DispatcherPriority.SystemIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        if (held.Target is { } kept)
        {
            Assert.Fail(PathTo(window, kept) ?? "Something outside the window holds the closed file");
        }
    }

    /// <summary>The fields from a window to an object, breadth first, for a failure to name what holds a closed file.</summary>
    private static string? PathTo(object start, object target)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly;
        HashSet<object> seen = new(ReferenceEqualityComparer.Instance) { start };
        Queue<(object Item, string Path)> queue = new();
        queue.Enqueue((start, start.GetType().Name));
        while (queue.Count > 0)
        {
            (object item, string path) = queue.Dequeue();
            List<(string Name, object? Value)> children = [];
            if (item is Array array)
            {
                if (array.GetType().GetElementType()!.IsPrimitive)
                {
                    continue;
                }
                children.AddRange(array.Cast<object?>().Select((value, index) => ($"[{index}]", value)));
            }
            else
            {
                for (Type? type = item.GetType(); type is not null; type = type.BaseType)
                {
                    foreach (System.Reflection.FieldInfo field in type.GetFields(Fields))
                    {
                        if (!field.FieldType.IsPrimitive && field.FieldType != typeof(string) && !field.FieldType.IsPointer && !field.FieldType.IsByRefLike)
                        {
                            children.Add(($".{type.Name}.{field.Name}", field.GetValue(item)));
                        }
                    }
                }
            }
            foreach ((string name, object? child) in children)
            {
                if (child is null or string or Type or System.Reflection.MemberInfo || child.GetType().IsPrimitive)
                {
                    continue;
                }
                if (ReferenceEquals(child, target))
                {
                    return path + name;
                }
                if (seen.Add(child))
                {
                    queue.Enqueue((child, path + name));
                }
            }
        }
        return null;
    }

    /// <summary>The menu a tab of a group fills as it opens.</summary>
    private static void FillMenu(EditorWindow window, EditorGroup group, OpenDocument document, ContextMenu menu) =>
        typeof(EditorWindow).GetMethod("FillTabMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, [group, new TabMenu(document, menu)]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Held(OpenDocument document) => new(document);

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return PathNames.Canonical(path);
    }
}
