using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.Tests;

/// <summary>The Structure and Hierarchy windows, Recent Locations and Paste from History, from Passenger v0.5.2: a file's
/// outline following the editor (a Java file's from its language server, never started for an untrusted folder; a Markdown,
/// JSON or XML file's read from its text), callers and callees, supertypes and subtypes opened a level at a time, the places
/// left and edited with their lines, and the texts copied pasted again as one undoable step.</summary>
public sealed class NavigationWindowsTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-navigation-windows-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-navigation-windows-state-").FullName);
    private readonly string main;
    private readonly string helper;
    private readonly string other;
    private readonly string readme;
    private readonly string config;
    private readonly string pom;

    public NavigationWindowsTests()
    {
        pom = Write("pom.xml", "<project>\n  <modelVersion>4.0.0</modelVersion>\n  <artifactId>demo</artifactId>\n  <dependencies>\n    <dependency id=\"junit\"/>\n  </dependencies>\n</project>\n");
        main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    int count;\n\n    void start() {\n        count = count + 1;\n        new Helper().run();\n    }\n}\n");
        helper = Write("src/main/java/demo/Helper.java", "package demo;\n\nclass Helper {\n    void run() {\n        log();\n    }\n\n    void log() {\n    }\n}\n");
        other = Write("src/main/java/demo/Other.java", "package demo;\n\nclass Other {\n    void call() {\n        new Helper().run();\n    }\n}\n");
        readme = Write("README.md", "# Intro\n\nWords.\n\n## Install\n\n```sh\n# not a heading\n```\n\nUsage\n-----\n\nMore words.\n");
        config = Write("config.json", "{\n  \"name\": \"demo\",\n  \"scripts\": {\n    \"build\": \"mvn\"\n  },\n  \"tags\": [1, 2]\n}\n");
    }

    public void Dispose()
    {
        foreach (string folder in new[] { root, state })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    [AvaloniaFact]
    public void TheOutlinesOfMarkdownJsonAndXmlNestTheirPartsAndSpanTheirLines()
    {
        TextSnapshot markdown = new TextDocument("# Title #\n\nText\n\n## First *part*\n\n```\n## code, not a heading\n```\n\nSecond\n------\n\n### Deep [link](http://x)\n\n# Next\n").Snapshot;
        IReadOnlyList<SymbolRow> headings = FileOutlines.Markdown(markdown, "a.md");
        Assert.Equal([("Title", 0), ("First part", 1), ("Second", 1), ("Deep link", 2), ("Next", 0)], headings.Select(h => (h.Name, h.Depth)));
        // A heading spans its lines up to the next of its level or higher.
        Assert.Equal((0, 14), (headings[0].Position.Line, headings[0].EndLine!.Value));
        Assert.Equal((10, 14), (headings[2].Position.Line, headings[2].EndLine!.Value));
        Assert.Equal(16, headings[4].EndLine);

        TextSnapshot json = new TextDocument("{\n  \"a\": { \"b\": [true, null] },\n  \"c\": 3\n}").Snapshot;
        IReadOnlyList<SymbolRow> members = FileOutlines.Json(json, "a.json");
        Assert.Equal([("a", 0), ("b", 1), ("0", 2), ("1", 2), ("c", 0)], members.Select(m => (m.Name, m.Depth)));
        Assert.Equal(SymbolKind.Module, members[0].Kind);
        Assert.Equal(SymbolKind.Array, members[1].Kind);
        Assert.Equal(": 3", members[4].Detail);

        TextSnapshot xml = new TextDocument("<?xml version=\"1.0\"?>\n<!-- a -->\n<root>\n  <child fx:id=\"one\">\n    <leaf>text</leaf>\n  </child>\n  <empty/>\n</root>\n").Snapshot;
        IReadOnlyList<SymbolRow> elements = FileOutlines.Xml(xml, "a.xml");
        Assert.Equal([("root", 0, (string?)null), ("child", 1, "one"), ("leaf", 2, "text"), ("empty", 1, null)], elements.Select(e => (e.Name, e.Depth, e.Detail)));
        Assert.Equal((2, 7), (elements[0].Position.Line, elements[0].EndLine!.Value));
        Assert.Null(FileOutlines.Of(xml, "a.txt"));
    }

    [AvaloniaFact]
    public async Task StructureFollowsTheFileShownItsEditsAndTheCaretAndSaysWhyAnUntrustedFolderHasNone()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Structure);
            Dispatcher.UIThread.RunJobs();
            StructureView view = window.StructureWindow;
            Assert.True(view.IsShown);
            Assert.Equal("The structure of the file shown is shown here", view.Said);

            window.OpenSource(readme);
            await Settled(window, () => view.Rows.Count == 3);
            Assert.Equal([("Intro", 0), ("Install", 1), ("Usage", 1)], view.Rows.Select(r => (r.Name, r.Depth)));
            Assert.Equal(readme, view.Outlined);

            // The caret's heading is chosen as it moves.
            window.Editor.GoTo(new TextPosition(13, 0));
            Assert.Equal("Usage", view.Selected?.Name);
            window.Editor.GoTo(new TextPosition(2, 0));
            Assert.Equal("Intro", view.Selected?.Name);

            // An edit: the outline is read again once typing pauses.
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "\n## Notes\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Settled(window, () => view.Rows.Any(r => r.Name == "Notes"));
            Assert.Equal(1, view.Rows.Single(r => r.Name == "Notes").Depth);

            // Another file shown: its own outline.
            window.OpenSource(config);
            await Settled(window, () => view.Outlined == config && view.Rows.Count > 0);
            Assert.Equal([("name", 0), ("scripts", 0), ("build", 1), ("tags", 0), ("0", 1), ("1", 1)], view.Rows.Select(r => (r.Name, r.Depth)));

            window.OpenSource(pom);
            await Settled(window, () => view.Outlined == pom && view.Rows.Count > 0);
            Assert.Equal([("project", (string?)null), ("modelVersion", "4.0.0"), ("artifactId", "demo"), ("dependencies", null), ("dependency", "junit")],
                view.Rows.Select(r => (r.Name, r.Detail)));

            // A click goes to a row, the editor taking the keys.
            view.Select(view.Rows[2]);
            view.GoToChosen();
            Assert.Equal(2, window.Editor.CaretPosition.Line);

            // A Java file of a folder not trusted: no server is started, and the window says why.
            Assert.False(window.Session!.IsTrusted);
            window.OpenSource(main);
            Assert.Empty(view.Rows);
            Assert.Contains("not trusted", view.Said, StringComparison.Ordinal);
            Assert.Null(window.LanguageSession.Running("java"));

            // A file of no outlined kind says so.
            string notes = Write("notes.txt", "plain\n");
            window.OpenSource(notes);
            Assert.Contains("has no structure", view.Said, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StructureOfAJavaFileIsItsLanguageServersOutline()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            TestLanguageSession.Install(window, root, responder: TestLanguageSession.For("textDocument/documentSymbol", _ => TestLanguageSession.Json(MainOutline)));
            window.ToolDock.Show(ToolWindowIds.Structure);
            window.OpenSource(main);
            StructureView view = window.StructureWindow;
            await Settled(window, () => view.Rows.Count == 3);
            Assert.Equal([("Main", 0), ("count", 1), ("start()", 1)], view.Rows.Select(r => (r.Name, r.Depth)));
            window.Editor.GoTo(new TextPosition(6, 8));
            Assert.Equal("start()", view.Selected?.Name);
            view.Select(view.Rows[1]);
            view.GoToChosen();
            Assert.Equal(new TextPosition(3, 8), window.Editor.CaretPosition);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CallAndTypeHierarchiesOpenALevelAtATimeTheCallersInFileThenLineOrder()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(helper);
            window.Editor.GoTo(new TextPosition(3, 10));
            // An untrusted folder starts no server to ask.
            Assert.Contains("untrusted", await window.ShowCallHierarchyAsync(), StringComparison.Ordinal);

            int incoming = 0;
            JsonElement callers = TestLanguageSession.Json($$"""
                [
                  { "from": {{Item("call", other, 3, 9)}}, "fromRanges": [ {{Range(4, 21)}} ] },
                  { "from": {{Item("start", main, 5, 9)}}, "fromRanges": [ {{Range(7, 21)}}, {{Range(6, 8)}} ] }
                ]
                """);
            TestLanguageSession.Install(window, root, responder: (method, message, _) =>
            {
                JsonElement asked = message.TryGetProperty("params", out JsonElement p) && p.TryGetProperty("item", out JsonElement item) ? item : default;
                string? name = asked.ValueKind == JsonValueKind.Object ? asked.GetProperty("name").GetString() : null;
                return Task.FromResult<JsonElement?>(method switch
                {
                    "textDocument/prepareCallHierarchy" => TestLanguageSession.HierarchyItem("run", 6, helper, 3, 9),
                    "callHierarchy/incomingCalls" => (++incoming, name) switch { (_, "run") => callers, _ => TestLanguageSession.Json("[]") },
                    "callHierarchy/outgoingCalls" => TestLanguageSession.Calls("to", "log", 6, helper, 7, 9),
                    "textDocument/prepareTypeHierarchy" => TestLanguageSession.HierarchyItem("Helper", 5, helper, 2, 6),
                    "typeHierarchy/supertypes" => TestLanguageSession.HierarchyItem("Base", 5, main, 2, 6),
                    "typeHierarchy/subtypes" => TestLanguageSession.HierarchyItem("Special", 5, other, 2, 6),
                    _ => null,
                });
            });

            Assert.Null(await window.ShowCallHierarchyAsync());
            HierarchyView view = window.HierarchyWindow;
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Hierarchy));
            Assert.Equal("Calls of run", view.Title);
            Assert.Equal(["Callers", "Callees"], view.Directions);
            Assert.True(view.IsFirst);
            // Each call a row, by file (Main before Other) and then line, whatever order the server gave them in.
            Assert.Equal([("run", 0, helper, 3), ("start", 1, main, 6), ("start", 1, main, 7), ("call", 1, other, 4)],
                view.Rows.Select(r => (r.Node.Name, r.Depth, r.Node.Path, r.Node.Where.Line)));
            Assert.Equal(1, incoming);

            // A level is asked for as it opens, once.
            HierarchyRow start = view.Rows[1];
            Assert.Null(start.Children);
            Assert.True(start.Expands);
            await view.ExpandAsync(start);
            Assert.Equal(2, incoming);
            Assert.False(start.Expands);
            view.Collapse(start);
            await view.ExpandAsync(start);
            Assert.Equal(2, incoming);

            // Going to a caller lands at its call.
            view.Selected = view.Rows[3];
            view.GoToChosen();
            Assert.Equal(other, window.SourcePath);
            Assert.Equal(new TextPosition(4, 21), window.Editor.CaretPosition);

            // The other way: whom it calls.
            await view.ChooseAsync(first: false);
            Assert.Equal(["run", "log"], view.Rows.Select(r => r.Node.Name));

            // Type Hierarchy: supertypes first, subtypes the other way.
            window.OpenSource(helper);
            window.Editor.GoTo(new TextPosition(2, 8));
            Assert.Null(await window.ShowTypeHierarchyAsync());
            Assert.Equal("Hierarchy of Helper", view.Title);
            Assert.Equal(["Supertypes", "Subtypes"], view.Directions);
            Assert.Equal(["Helper", "Base"], view.Rows.Select(r => r.Node.Name));
            Assert.Equal(SymbolKind.Class, view.Rows[1].Node.Kind);
            Assert.Null(await window.ShowTypeHierarchyAsync(subtypes: true));
            Assert.Equal(["Helper", "Special"], view.Rows.Select(r => r.Node.Name));

            // The menu runs them, and a file with none refuses them.
            Assert.True(window.RunFromMenu(AppActions.CallHierarchy));
            window.OpenSource(readme);
            Assert.False(window.RunFromMenu(AppActions.TypeHierarchy));
            Assert.Contains("only Java and Kotlin", window.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }

        static string Range(int line, int column) =>
            $$"""{ "start": { "line": {{line}}, "character": {{column}} }, "end": { "line": {{line}}, "character": {{column + 3}} } }""";

        static string Item(string name, string path, int line, int column) =>
            $$"""{ "name": "{{name}}", "kind": 6, "uri": "{{new Uri(path).AbsoluteUri}}", "range": {{Range(line, column)}}, "selectionRange": {{Range(line, column)}} }""";
    }

    [AvaloniaFact]
    public async Task RecentLocationsListsThePlacesLeftAndEditedWithTheirLinesNarrowedAndGoneTo()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.GoTo(new TextPosition(6, 8));
            window.OpenSource(helper);
            // An edit in Helper, at its line 7 (from zero).
            TextDocument text = window.Editor.Document;
            int at = text.Snapshot.GetLineStart(7);
            text.Edit([new TextEdit(at, 0, "    // tidy\n")], SelectionSet.Single(at), SelectionSet.Single(at));
            window.Editor.GoTo(new TextPosition(1, 0));
            window.OpenSource(readme);

            // The latest first: Helper left at line 1, Helper edited at line 7 and Main left at line 6.
            IReadOnlyList<RecentLocation> all = (await window.RecentLocationsAsync(changedOnly: false));
            Assert.Equal([("Helper.java", 1), ("Helper.java", 7), ("Main.java", 6)], all.Select(l => (l.Name, l.Place.Line)));
            RecentLocation inMain = all[2];
            Assert.Equal(4, inMain.FirstLine);
            // Its lines either side, their shared indentation taken off.
            Assert.Equal(["", "void start() {", "    count = count + 1;", "    new Helper().run();", "}"], inMain.Lines.Split('\n'));
            Assert.Equal([("Helper.java", 7)], (await window.RecentLocationsAsync(changedOnly: true)).Select(l => (l.Name, l.Place.Line)));

            // The popup: typing narrows, the action's keys again switch to the places changed, Enter goes.
            RecentLocationsPopup popup = window.ShowRecentLocations();
            await popup.Loading;
            Assert.Equal("Recent Locations", popup.Title);
            Assert.Equal(3, popup.Rows.Count);
            popup.Query = "count";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["Main.java"], popup.Rows.Select(r => r.Name));
            popup.Query = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.RunFromMenu(AppActions.RecentLocations));
            await popup.Loading;
            Assert.Same(popup, window.SearchShown);
            Assert.True(popup.ChangedOnly);
            Assert.Equal("Recently Changed Locations", popup.Title);
            Assert.Single(popup.Rows);
            popup.ChangedOnly = false;
            await popup.Loading;
            popup.Selected = popup.Rows.Single(r => r.Name == "Main.java");
            popup.Choose();
            Assert.Null(window.SearchShown);
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(new TextPosition(6, 8), window.Editor.CaretPosition);

            // Delete forgets a place.
            RecentLocationsPopup again = window.ShowRecentLocations();
            await again.Loading;
            RecentLocation edited = again.Rows.Single(r => r.Place.Line == 7);
            again.Forget(edited);
            Assert.DoesNotContain((await window.RecentLocationsAsync(changedOnly: false)), l => l.Place.Path == helper && l.Place.Line == 7);
            again.GiveUp();

            // An edit above a place carries it down with its line.
            window.OpenSource(main);
            TextDocument mainText = window.Editor.Document;
            mainText.Edit([new TextEdit(0, 0, "// one\n// two\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            window.OpenSource(readme);
            Assert.Contains((await window.RecentLocationsAsync(changedOnly: false)), l => l.Name == "Main.java" && l.Place.Line == 8);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AFenceInAListItemOrAQuoteHidesItsHeadingsAndTheCaretsMemberIsFoundToTheColumn()
    {
        TextSnapshot markdown = new TextDocument("- ```\n  # inside\n  ```\n# Real\n> ```\n> # quoted\n> ```\n## After\n1. ~~~\n   # numbered\n   ~~~\n").Snapshot;
        Assert.Equal(["Real", "After"], FileOutlines.Markdown(markdown, "a.md").Select(h => h.Name));

        // Siblings on one line: the caret's member is the one it is in, to the column.
        TextSnapshot json = new TextDocument("{\"a\": 1, \"b\": {\"c\": 2}}").Snapshot;
        IReadOnlyList<SymbolRow> members = FileOutlines.Json(json, "a.json");
        Assert.Equal(["a", "b", "c"], members.Select(m => m.Name));
        Assert.Equal("a", members[StructureView.Innermost(members, new TextPosition(0, 2))].Name);
        Assert.Equal("b", members[StructureView.Innermost(members, new TextPosition(0, 10))].Name);
        Assert.Equal("c", members[StructureView.Innermost(members, new TextPosition(0, 16))].Name);
        TextSnapshot xml = new TextDocument("<r><a/><b><c/></b></r>").Snapshot;
        IReadOnlyList<SymbolRow> elements = FileOutlines.Xml(xml, "a.xml");
        Assert.Equal("a", elements[StructureView.Innermost(elements, new TextPosition(0, 4))].Name);
        Assert.Equal("b", elements[StructureView.Innermost(elements, new TextPosition(0, 8))].Name);
    }

    [AvaloniaFact]
    public async Task AJdkClassInAHierarchyOpensThroughTheServerItCameFromAndExpandAllStopsAsTheHierarchyChanges()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            int supertypes = 0;
            int outgoing = 0;
            int incoming = 0;
            TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            string jdk = "jdt://contents/java.base/java.lang/Object.class";
            JsonElement callers = TestLanguageSession.Calls("from", "start", 6, main, 5, 9);
            TestLanguageSession.Install(window, root, responder: async (method, message, _) =>
            {
                JsonElement asked = message.TryGetProperty("params", out JsonElement p) && p.TryGetProperty("item", out JsonElement item) ? item : default;
                string? name = asked.ValueKind == JsonValueKind.Object ? asked.GetProperty("name").GetString() : null;
                switch (method)
                {
                    case "textDocument/prepareTypeHierarchy":
                        return TestLanguageSession.HierarchyItem("Helper", 5, helper, 2, 6);
                    case "typeHierarchy/supertypes":
                        supertypes++;
                        return name == "Helper" ? TestLanguageSession.Json($$"""[{ "name": "Object", "kind": 5, "uri": "{{jdk}}", "range": {{Range(1, 13)}}, "selectionRange": {{Range(1, 13)}} }]""")
                            : TestLanguageSession.Json("[]");
                    case "java/classFileContents":
                        return TestLanguageSession.Json("\"package java.lang;\\npublic class Object {}\\n\"");
                    case "textDocument/prepareCallHierarchy":
                        return TestLanguageSession.HierarchyItem("run", 6, helper, 3, 9);
                    case "callHierarchy/incomingCalls":
                        incoming++;
                        if (name != "run")
                        {
                            await held.Task;
                        }
                        return name == "run" ? callers : TestLanguageSession.Json("[]");
                    case "callHierarchy/outgoingCalls":
                        outgoing++;
                        return TestLanguageSession.Calls("to", "log", 6, helper, 7, 9);
                    default:
                        return null;
                }
            });
            window.OpenSource(helper);
            window.Editor.GoTo(new TextPosition(2, 8));
            Assert.Null(await window.ShowTypeHierarchyAsync());
            HierarchyView view = window.HierarchyWindow;
            HierarchyRow jdkClass = view.Rows[1];
            Assert.Equal("Object", jdkClass.Node.Name);
            Assert.EndsWith(".java", jdkClass.Node.Path, StringComparison.Ordinal);
            // Its own supertypes are asked of the Java server the hierarchy came from, whatever file the class was read into.
            string? said = null;
            view.Failed += (_, why) => said = why;
            await view.ExpandAsync(jdkClass);
            Assert.Null(said);
            Assert.Equal(2, supertypes);
            Assert.True(jdkClass.IsExpanded);

            // Expand All waits on a level while the direction is switched: it stops, asking nothing of the new direction's rows.
            window.Editor.GoTo(new TextPosition(3, 10));
            Assert.Null(await window.ShowCallHierarchyAsync());
            Assert.Equal(["run", "start"], view.Rows.Select(r => r.Node.Name));
            Task expanding = view.ExpandAllAsync();
            await Settled(window, () => incoming == 2);
            await view.ChooseAsync(first: false);
            Assert.Equal(1, outgoing);
            held.SetResult();
            await expanding;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, outgoing);
            Assert.Equal(2, incoming);
            Assert.Equal(["run", "log"], view.Rows.Select(r => r.Node.Name));
        }
        finally
        {
            window.Close();
        }

        static string Range(int line, int column) =>
            $$"""{ "start": { "line": {{line}}, "character": {{column}} }, "end": { "line": {{line}}, "character": {{column + 3}} } }""";
    }

    [AvaloniaFact]
    public async Task RecentLocationsKeepAPlaceThroughItsTabClosingReopeningRenamingAndShortening()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // The file shown closed: its caret's place is kept at its line, not the file's start.
            window.OpenSource(main);
            window.OpenSource(helper);
            window.Editor.GoTo(new TextPosition(5, 4));
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            Assert.Equal(main, window.SourcePath);
            Assert.Contains(await window.RecentLocationsAsync(changedOnly: false), l => l.Place.Path == helper && l.Place.Line == 5);

            // Opened again, its places are carried by its text: two lines put above move them down.
            window.OpenSource(helper);
            window.Editor.GoTo(new TextPosition(0, 0));
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(0, 0, "// one\n// two\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            window.OpenSource(main);
            Assert.Contains(await window.RecentLocationsAsync(changedOnly: false), l => l.Place.Path == helper && l.Place.Line == 7);

            // A closed file shortened since: its last line is shown, and Delete forgets the place itself.
            window.OpenSource(other);
            window.Editor.GoTo(new TextPosition(5, 0));
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            File.WriteAllText(other, "package demo;\nclass Other {}\n");
            RecentLocationsPopup popup = window.ShowRecentLocations();
            await popup.Loading;
            RecentLocation shortened = popup.Rows.Single(r => r.Place.Path == other);
            Assert.Equal((5, 1), (shortened.Place.Line, shortened.ShownLine));
            popup.Forget(shortened);
            popup.GiveUp();
            Assert.DoesNotContain(await window.RecentLocationsAsync(changedOnly: false), l => l.Place.Path == other);

            // A file renamed, and then its folder: its places go along.
            Assert.Null(window.Rename(helper, "Assistant.java"));
            string renamed = Path.Combine(Path.GetDirectoryName(helper)!, "Assistant.java");
            IReadOnlyList<RecentLocation> after = await window.RecentLocationsAsync(changedOnly: false);
            Assert.Contains(after, l => PathNames.Same(l.Place.Path, renamed) && l.Place.Line == 7);
            Assert.DoesNotContain(after, l => PathNames.Same(l.Place.Path, helper));
            string folder = Path.GetDirectoryName(helper)!;
            Assert.Null(window.Rename(folder, "app"));
            string moved = Path.Combine(Path.GetDirectoryName(folder)!, "app", "Assistant.java");
            window.OpenSource(readme);
            Assert.Contains(await window.RecentLocationsAsync(changedOnly: false), l => PathNames.Same(l.Place.Path, moved));
            Assert.DoesNotContain(await window.RecentLocationsAsync(changedOnly: false), l => PathNames.Within(l.Place.Path, folder));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheClipboardHistoryKeepsEachTextOnceNewestFirstAndAtMostAHundred()
    {
        ClipboardHistory history = new();
        history.Remember("alpha", wholeLines: false);
        history.Remember("beta\n", wholeLines: true);
        history.Remember("alpha", wholeLines: false);
        history.Remember("   ", wholeLines: false);
        Assert.Equal(["alpha", "beta\n"], history.Entries.Select(e => e.Text));
        Assert.True(history.Entries[1].WholeLines);
        history.Saw("beta\n");
        Assert.Equal("alpha", history.Entries[0].Text);
        for (int i = 0; i < 105; i++)
        {
            history.Remember($"text {i}", wholeLines: false);
        }
        Assert.Equal(ClipboardHistory.Most, history.Entries.Count);
        Assert.Equal("text 104", history.Entries[0].Text);
        Assert.Equal("text 5", history.Entries[^1].Text);
        CopiedEntry lines = new("  first\nsecond\n", false);
        Assert.Equal(("first", 2), (lines.FirstLine, lines.LineCount));
    }

    [AvaloniaFact]
    public async Task PasteFromHistoryPastesTheTextChosenAsOneUndoableStep()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // Every keymap but VS Code's on the Mac binds it; IntelliJ IDEA's to Ctrl+Shift+V (Cmd on the Mac).
            Keymap intellij = AppActions.Keymap(KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
            Assert.Equal(AppActions.PasteFromHistory, intellij.ActionFor(Shortcut.Parse(OperatingSystem.IsMacOS() ? "meta shift V" : "control shift V")));
            Assert.Equal(AppActions.PasteFromHistory, AppActions.Keymap(KeymapPreset.Emacs, new Dictionary<string, string[]>()).ActionFor(Shortcut.Parse("alt Y")));

            Assert.False(window.RunFromMenu(AppActions.PasteFromHistory));
            window.OpenSource(main);
            string before = window.Editor.Document.Snapshot.ToString();
            // A copy in the editor is kept.
            int count = before.IndexOf("count", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Single(new Selection(count, count + 5));
            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.Copy));
            Assert.Equal("count", window.ClipboardHistory.Entries[0].Text);
            window.ClipboardHistory.Remember("alpha();\nbeta();", wholeLines: false);

            int caret = window.Editor.Document.Snapshot.GetLineStart(6) + 8;
            window.Editor.Selections = SelectionSet.Single(caret);
            PasteHistoryPopup popup = Assert.IsType<PasteHistoryPopup>(await window.ShowPasteHistoryAsync());
            Assert.Same(popup, window.SearchShown);
            Assert.Equal("Paste from History", popup.Title);
            Assert.Equal(["alpha();", "count"], popup.Rows.Take(2).Select(r => r.FirstLine));
            popup.Query = "beta";
            Dispatcher.UIThread.RunJobs();
            CopiedEntry chosen = Assert.Single(popup.Rows);
            popup.Choose();
            string after = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("alpha();", after, StringComparison.Ordinal);
            Assert.Contains("beta();", after, StringComparison.Ordinal);
            Assert.Equal(chosen.Text, window.ClipboardHistory.Entries[0].Text);

            // One Undo takes the whole paste away.
            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.Undo));
            Assert.Equal(before, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    private const string MainOutline = """
        [{ "name": "Main", "kind": 5, "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 9, "character": 1 } },
           "selectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 10 } },
           "children": [
             { "name": "count", "kind": 8, "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 3, "character": 14 } },
               "selectionRange": { "start": { "line": 3, "character": 8 }, "end": { "line": 3, "character": 13 } } },
             { "name": "start()", "detail": ": void", "kind": 6, "range": { "start": { "line": 5, "character": 4 }, "end": { "line": 8, "character": 5 } },
               "selectionRange": { "start": { "line": 5, "character": 9 }, "end": { "line": 5, "character": 14 } } }
           ] }]
        """;

    /// <summary>Waits, running the window's work, until a condition holds; fails after five seconds.</summary>
    private static async Task Settled(EditorWindow window, Func<bool> holds)
    {
        for (int i = 0; i < 500 && !holds(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(holds());
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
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
