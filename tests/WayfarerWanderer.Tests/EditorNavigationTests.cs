using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.Tests;

/// <summary>Getting about the files open, ported from Passenger v0.4.2: the Switcher, the navigation bar over the editor,
/// a word's places lit by a double click, Ctrl+click's links and declarations, and Read as Text.</summary>
public sealed class EditorNavigationTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-editor-navigation-");
    private readonly string main;
    private readonly string service;

    public EditorNavigationTests()
    {
        Write("pom.xml", "<project />");
        main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    int count;\n\n    void run() {\n        count = count + 1;\n    }\n}\n");
        service = Write("src/main/java/demo/OrderService.java", "package demo;\n\nclass OrderService {}\n");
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
    public async Task CtrlTabPressedAndLetGoGoesBackToTheFileShownBeforeAndHeldShowsTheSwitcher()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.OpenSource(service);
            Assert.Equal(["OrderService.java", "Main.java"], window.SwitcherRows().Where(r => r.Path is not null).Select(r => r.Name));
            Assert.Contains(window.SwitcherRows(), r => r.Window?.Title == "Project");

            // Pressed and let go at once: the file used before, and again back.
            CtrlTab(window);
            LetGoOfCtrl(window);
            Assert.Equal(main, window.SourcePath);
            CtrlTab(window);
            LetGoOfCtrl(window);
            Assert.Equal(service, window.SourcePath);

            // Held: the popup shows after a moment, Tab moves its choice, and letting go goes to it.
            CtrlTab(window);
            Assert.Equal(1, window.SwitchingTo);
            SwitcherPopup popup = await Shown<SwitcherPopup>(window);
            Assert.Equal("Main.java", popup.Selected!.Name);
            CtrlTab(window, shift: true);
            Assert.Equal("OrderService.java", popup.Selected!.Name);
            CtrlTab(window);
            CtrlTab(window);
            // Past the files, the tool windows by name.
            WayfarerWanderer.App.Shell.Docking.ToolWindow tool = Assert.IsType<WayfarerWanderer.App.Shell.Docking.ToolWindow>(popup.Selected!.Window);
            Assert.Equal(window.SwitcherRows().Where(r => r.Window is not null).Select(r => r.Name).Order(StringComparer.CurrentCultureIgnoreCase).First(), tool.Title);
            LetGoOfCtrl(window);
            Assert.Null(window.SearchShown);
            Assert.Null(window.SwitchingTo);
            Assert.True(window.ToolDock.IsShown(tool.Id));

            // Asked for from Find Action, it waits for Enter.
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.Switcher));
            SwitcherPopup asked = Assert.IsType<SwitcherPopup>(window.SearchShown);
            asked.Choose();
            Assert.Equal(main, window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheNavigationBarNamesTheOutlineAloneWhileTabsAndStatusBarNameTheFile()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // A file no server outlines: no navigation bar over the editor; the tab strip and status bar name the file.
            window.OpenSource(Path.Combine(root, "pom.xml"));
            Assert.True(window.EditorTabs.TabStrip.IsVisible);
            Assert.Equal(["pom.xml"], window.EditorTabs.Tabs.Select(t => t.Document.Name));
            Assert.False(window.NavigationBar.Bar.IsVisible);
            Assert.Empty(window.NavigationBar.Shown);
            Assert.Equal(["pom.xml"], window.Breadcrumbs);

            window.OpenSource(main);
            Assert.Equal(["pom.xml", "Main.java"], window.EditorTabs.Tabs.Select(t => t.Document.Name));
            Assert.False(window.NavigationBar.Bar.IsVisible);
            Assert.Equal(["java", "demo", "Main.java"], window.Breadcrumbs);

            // The outline the Java server gives the status bar's path, given the bar: package, type and member only.
            window.NavigationBar.ShowOutline(main, EditorWindow.DocumentSymbols(JsonDocument.Parse(MainOutline).RootElement, main));
            Assert.True(window.NavigationBar.Bar.IsVisible);
            window.Editor.GoTo(new TextPosition(6, 8));
            await Wait.UntilAsync(() => window.NavigationBar.Shown.Count == 3);
            Assert.Equal(["demo", "Main", "run()"], window.NavigationBar.Shown);
            Assert.True(window.NavigationBar.NamesOutline);
            Assert.Equal(["java", "demo", "Main.java"], window.Breadcrumbs);

            // A member's part lists the type's members, it chosen; another chosen is gone to.
            window.NavigationBar.Buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SymbolPopup list = await Shown<SymbolPopup>(window);
            await list.SettledAsync();
            Assert.Equal("Members of Main", list.Title);
            Assert.Equal(["count", "run()"], list.Rows.Select(r => r.Name));
            Assert.Equal("run()", list.Selected!.Name);
            list.Selected = list.Rows[0];
            list.Choose();
            Assert.Equal(new TextPosition(3, 8), window.Editor.CaretPosition);
            await Wait.UntilAsync(() => window.NavigationBar.Shown.Count == 3 && window.NavigationBar.Shown[2] == "count");

            // Turned off, the bar hides, and Jump to Navigation Bar lists the caret's part's neighbours instead.
            window.NavigationBar.IsOn = false;
            Assert.False(window.NavigationBar.Bar.IsVisible);
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.JumpToNavigationBar));
            SymbolPopup jumped = await Shown<SymbolPopup>(window);
            Assert.Equal("Members of Main", jumped.Title);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EditorTabsShowOpenFilesSwitchPinCloseAndReopen()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.False(window.EditorTabs.TabStrip.IsVisible);
            window.OpenSource(main);
            window.OpenSource(service);
            Assert.True(window.EditorTabs.TabStrip.IsVisible);
            Assert.Equal(["Main.java", "OrderService.java"], window.EditorTabs.Tabs.Select(t => t.Document.Name));
            Assert.Equal(service, window.EditorTabs.Active!.Path);

            // Next/Previous Tab cycles around the strip.
            Assert.True(window.RunFromMenu(AppActions.PreviousTab));
            Assert.Equal(main, window.SourcePath);
            Assert.True(window.RunFromMenu(AppActions.NextTab));
            Assert.Equal(service, window.SourcePath);

            // Pinning moves the tab to the pinned fence and keeps it open across Close All Tabs.
            Assert.True(window.RunFromMenu(AppActions.PinTab));
            Assert.True(window.EditorTabs.IsPinned(window.ShownDocument!));
            Assert.Equal(["OrderService.java", "Main.java"], window.EditorTabs.Tabs.Select(t => t.Document.Name));
            Assert.True(window.RunFromMenu(AppActions.CloseAllTabs));
            Assert.Equal(["OrderService.java"], window.EditorTabs.Tabs.Select(t => t.Document.Name));
            Assert.Equal(service, window.SourcePath);

            // Reopen Closed Tab brings the closed tab back; closing the last tab hides the strip and editor.
            Assert.True(window.RunFromMenu(AppActions.ReopenClosedTab));
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(["OrderService.java", "Main.java"], window.EditorTabs.Tabs.Select(t => t.Document.Name));

            window.EditorTabs.Pin(window.EditorTabs.Tabs[0].Document, false);
            Assert.True(window.RunFromMenu(AppActions.CloseAllTabs));
            Assert.Empty(window.EditorTabs.Tabs);
            Assert.False(window.EditorTabs.TabStrip.IsVisible);
            Assert.False(window.Editor.IsVisible);
            Assert.Null(window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADoubleClickedWordLightsItsOtherPlacesInTheFileAndOnTheStripe()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.UpdateLayout();
            CodeEditor editor = window.Editor;
            int at = editor.Document.Snapshot.GetOffset(new TextPosition(6, 10));
            Avalonia.Point point = editor.TranslatePoint(editor.PointOf(at) + new Avalonia.Vector(2, editor.LineHeight / 2), window)!.Value;
            // Headless input pumps layout between presses, which can outlast the system double-click interval.
            // Deliver the two presses with the click counts the editor receives for a double click.
            using Pointer mouse = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            for (int click = 1; click <= 2; click++)
            {
                editor.RaiseEvent(new PointerPressedEventArgs(editor, mouse, window, point, (ulong)click * 100,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, click));
                editor.RaiseEvent(new PointerReleasedEventArgs(editor, mouse, window, point, (ulong)click * 100 + 1,
                    new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            }
            Assert.Equal("count", editor.Document.Snapshot.GetText(editor.Selections.Primary.Range));

            await Wait.UntilAsync(() => editor.UsageHighlights.Count == 3);
            TextSnapshot text = editor.Document.Snapshot;
            Assert.All(editor.UsageHighlights, u => Assert.Equal("count", text.GetText(u.Range)));
            Assert.Equal([3, 6, 6], editor.UsageHighlights.Select(u => text.GetLineFromOffset(u.Range.Start)));
            await Wait.UntilAsync(() => editor.StripeMarks.Count(m => m.Kind is StripeMarkKind.Usage) == 3);

            // The caret off the word takes them away; an edit too, until a word is chosen again.
            editor.GoTo(new TextPosition(0, 0));
            Assert.Empty(editor.UsageHighlights);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClickGoesToTheDeclarationUnderlinedAndOpensAnAddressWritten()
    {
        string links = Write("src/main/java/demo/Links.java", "package demo;\n\n// See https://example.com/docs for more.\nclass Links {\n    OrderService orders;\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            // The Java server's answer: OrderService is declared in its file, nothing else is.
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                if (method != "textDocument/definition")
                {
                    return Task.FromResult<JsonElement?>(null);
                }
                JsonElement parameters = request.GetProperty("params");
                string path = new Uri(parameters.GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath;
                int line = parameters.GetProperty("position").GetProperty("line").GetInt32();
                int column = parameters.GetProperty("position").GetProperty("character").GetInt32();
                if (!PathNames.Same(path, links) || line != 4 || column is < 4 or > 16)
                {
                    return Task.FromResult<JsonElement?>(null);
                }
                return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new
                {
                    uri = new Uri(service).AbsoluteUri,
                    range = new { start = new { line = 2, character = 6 }, end = new { line = 2, character = 18 } },
                }));
            });
            window.OpenSource(links);
            window.UpdateLayout();
            CodeEditor editor = window.Editor;
            RawInputModifiers click = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

            // The address in the comment is a link, underlined as it is drawn.
            int address = editor.Document.Snapshot.GetOffset(new TextPosition(2, 10));
            // Found as the comment's line is coloured and drawn.
            await Wait.UntilAsync(() =>
            {
                using var frame = window.CaptureRenderedFrame();
                return editor.LinkOn(address) is not null;
            });
            Assert.Equal("https://example.com/docs", editor.Document.Snapshot.GetText(Assert.IsType<TextLink>(editor.LinkOn(address)).Range));

            // The click's keys held over a name the server declares: underlined, the hand shown.
            int name = editor.Document.Snapshot.GetOffset(new TextPosition(4, 8));
            Point over = PointAt(window, name);
            window.MouseMove(over, click);
            await Wait.UntilAsync(() => editor.PointedRange is not null);
            Assert.Equal("OrderService", editor.Document.Snapshot.GetText(editor.PointedRange!.Value));
            Assert.True(editor.ShowsHand);
            // Over a name it declares nothing for: none.
            window.MouseMove(PointAt(window, editor.Document.Snapshot.GetOffset(new TextPosition(4, 18))), click);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(250), "a link wrongly underlined would be drawn");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(editor.PointedRange);

            // Ctrl+click on the name goes to its declaration.
            window.MouseDown(over, MouseButton.Left, click);
            window.MouseUp(over, MouseButton.Left, click);
            await Wait.UntilAsync(() => window.SourcePath == service);
            Assert.Equal(new TextPosition(2, 6), window.Editor.CaretPosition);

            // Back, then Ctrl+click on the address opens it in the browser.
            window.OpenSource(links);
            window.UpdateLayout();
            Point on = PointAt(window, address);
            window.MouseDown(on, MouseButton.Left, click);
            window.MouseUp(on, MouseButton.Left, click);
            await Wait.UntilAsync(() => window.Browsed.Count == 1);
            Assert.Equal(new Uri("https://example.com/docs"), window.Browsed[0]);
            Assert.Equal(links, window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReadAsTextShowsWhatTheCaretIsOnOrTheLastMessageAndEscapeGivesTheKeysBack()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // No file shown: the status bar's last message.
            window.StatusText = "Build finished with 2 errors";
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.ReadAsText));
            PlainTextView message = await Shown<PlainTextView>(window);
            Assert.Equal(("Last message", "Build finished with 2 errors"), (message.Title, message.Text));
            message.Close();
            Assert.Null(window.PlainText);

            // In the editor: what the Java server's hover says of the caret.
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                if (method != "textDocument/hover")
                {
                    return Task.FromResult<JsonElement?>(null);
                }
                int line = request.GetProperty("params").GetProperty("position").GetProperty("line").GetInt32();
                return Task.FromResult<JsonElement?>(line == 3
                    ? JsonSerializer.SerializeToElement(new { contents = new { kind = "markdown", value = "int count" + "\n\n" + "How many times run ran." } })
                    : null);
            });
            window.OpenSource(main);
            window.Editor.GoTo(new TextPosition(3, 8));
            window.Editor.Focus();
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.ReadAsText));
            PlainTextView view = await Shown<PlainTextView>(window);
            Assert.Equal("Main.java, line 4, column 9", view.Title);
            Assert.Equal("int count" + "\n\n" + "How many times run ran.", view.Text);
            Assert.True(view.Editor.IsReadOnly);
            await Wait.UntilAsync(() => view.Editor.IsFocused);
            // Asked again in the view: it is open already.
            Assert.False(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.ReadAsText));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.PlainText);
            Assert.True(window.Editor.IsFocused);

            // Where the server says nothing, the status bar says so.
            window.Editor.GoTo(new TextPosition(0, 0));
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.ReadAsText));
            await Wait.UntilAsync(() => window.StatusText == WayfarerWanderer.App.Shell.Refusals.NothingAtCaret);
            Assert.Null(window.PlainText);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void TheServersDefinitionAndHoverAnswersAreRead()
    {
        string file = new Uri(main).AbsoluteUri;
        // A Location, LocationLinks (the name's place, not the whole declaration's), and a library's class with no file.
        Assert.Equal((main, new TextPosition(3, 8)), EditorWindow.FirstDeclaration(JsonDocument.Parse(
            $$"""{ "uri": "{{file}}", "range": { "start": { "line": 3, "character": 8 }, "end": { "line": 3, "character": 13 } } }""").RootElement));
        Assert.Equal((main, new TextPosition(2, 6)), EditorWindow.FirstDeclaration(JsonDocument.Parse(
            $$"""[{ "targetUri": "{{file}}", "targetRange": { "start": { "line": 2, "character": 0 }, "end": { "line": 8, "character": 1 } }, "targetSelectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 10 } } }]""").RootElement));
        Assert.Null(EditorWindow.FirstDeclaration(JsonDocument.Parse(
            """[{ "uri": "jdt://contents/rt.jar/java.lang/String.class", "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } } }]""").RootElement));
        Assert.Null(EditorWindow.FirstDeclaration(JsonDocument.Parse("null").RootElement));

        Assert.Equal("int count", EditorWindow.HoverText(JsonDocument.Parse("""{ "contents": { "kind": "markdown", "value": "int count" } }""").RootElement));
        Assert.Equal("demo.Main" + "\n\n" + "The program.", EditorWindow.HoverText(JsonDocument.Parse(
            """{ "contents": [{ "language": "java", "value": "demo.Main" }, "The program."] }""").RootElement));
        Assert.Equal("", EditorWindow.HoverText(JsonDocument.Parse("null").RootElement));
    }

    /// <summary>A point over the character at an offset of the window's editor, in the window.</summary>
    private static Point PointAt(EditorWindow window, int offset) =>
        window.Editor.TranslatePoint(window.Editor.PointOf(offset) + new Vector(2, window.Editor.LineHeight / 2), window)!.Value;

    private const string MainOutline = """
        [{ "name": "demo", "kind": 4, "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 13 } },
           "selectionRange": { "start": { "line": 0, "character": 8 }, "end": { "line": 0, "character": 12 } } },
         { "name": "Main", "kind": 5, "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 8, "character": 1 } },
           "selectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 10 } },
           "children": [
             { "name": "count", "kind": 8, "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 3, "character": 14 } },
               "selectionRange": { "start": { "line": 3, "character": 8 }, "end": { "line": 3, "character": 13 } } },
             { "name": "run()", "detail": ": void", "kind": 6, "range": { "start": { "line": 5, "character": 4 }, "end": { "line": 7, "character": 5 } },
               "selectionRange": { "start": { "line": 5, "character": 9 }, "end": { "line": 5, "character": 12 } } }
           ] }]
        """;

    private static void CtrlTab(EditorWindow window, bool shift = false)
    {
        window.KeyPress(Key.Tab, RawInputModifiers.Control | (shift ? RawInputModifiers.Shift : RawInputModifiers.None), PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void LetGoOfCtrl(EditorWindow window)
    {
        window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    /// <summary>The popup of a kind once it shows over the window, after the work its action began.</summary>
    private static async Task<T> Shown<T>(EditorWindow window)
        where T : Control
    {
        await Wait.UntilAsync(() => window.SearchShown is T, $"{typeof(T).Name} to show");
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<T>(window.SearchShown);
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return Path.GetFullPath(path);
    }
}
