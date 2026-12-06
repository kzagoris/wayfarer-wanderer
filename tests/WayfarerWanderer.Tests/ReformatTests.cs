using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Reformat Code: the file, or the selected lines, laid out by its language server as one undo step, with the
/// file's indentation asked for; Java in IntelliJ IDEA's style through Wayfarer's profile for JDT LS.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ReformatTests
{
    private const string Messy = "class Main {\nint x=1;\n  void run(){\nx=2;\n  }\n}\n";
    private const string Laid = "class Main {\n    int x = 1;\n\n    void run() {\n        x = 2;\n    }\n}\n";

    [Fact]
    public void TheRequestAsksForTheFilesIndentationAndItsEditorConfig()
    {
        Dictionary<string, object> spaces = Reformatting.Options(new IndentOptions(2, UseTabs: false, TabWidth: 8), EditorConfig.None);
        Assert.Equal(2, spaces["tabSize"]);
        Assert.Equal(true, spaces["insertSpaces"]);
        Assert.False(spaces.ContainsKey("insertFinalNewline"));

        string folder = Directory.CreateTempSubdirectory("wayfarer-reformat-editorconfig-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, ".editorconfig"), "root = true\n[*]\ntrim_trailing_whitespace = true\ninsert_final_newline = true\n");
            Dictionary<string, object> tabs = Reformatting.Options(new IndentOptions(4, UseTabs: true, TabWidth: 3), EditorConfig.For(Path.Combine(folder, "Main.java")));
            Assert.Equal(3, tabs["tabSize"]);
            Assert.Equal(false, tabs["insertSpaces"]);
            Assert.Equal(true, tabs["trimTrailingWhitespace"]);
            Assert.Equal(true, tabs["insertFinalNewline"]);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ASelectionLaysOutTheWholeLinesItTouches()
    {
        TextSnapshot text = TextSnapshot.From("one\ntwo\nthree\n");
        Assert.Equal(TextRange.FromBounds(4, 13), Reformatting.Lines(text, TextRange.FromBounds(5, 10)));
        // Whole lines selected end at the next line's start, which is not among them.
        Assert.Equal(TextRange.FromBounds(0, 7), Reformatting.Lines(text, TextRange.FromBounds(0, 8)));
    }

    [Fact]
    public void AnAnswerBecomesEditsInTheFilesLineBreaksWithoutThoseThatChangeNothing()
    {
        TextSnapshot text = TextSnapshot.From("a\r\nb\r\nc\r\n");
        JsonElement answer = Json("""
            [ { "range": { "start": { "line": 0, "character": 1 }, "end": { "line": 1, "character": 0 } }, "newText": "\n\n" },
              { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 1 } }, "newText": "b" },
              { "range": { "start": { "line": 2, "character": 1 }, "end": { "line": 9, "character": 0 } }, "newText": "\n" } ]
            """);

        List<TextEdit> edits = Reformatting.Edits(text, answer, "\r\n", new IndentOptions(), within: null);

        Assert.Equal("a\r\n\r\nb\r\nc\r\n", text.Apply([.. edits]).ToString());
        Assert.Empty(Reformatting.Edits(text, Json("null"), "\r\n", new IndentOptions(), within: null));
    }

    [Fact]
    public void LinesAskedForAloneKeepTheLineAfterAsItWas()
    {
        TextSnapshot text = TextSnapshot.From("a\n  b\n  c\n");
        JsonElement answer = Json("""
            [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 2 } }, "newText": "" },
              { "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 2, "character": 2 } }, "newText": "" } ]
            """);

        List<TextEdit> edits = Reformatting.Edits(text, answer, "\n", new IndentOptions(), Reformatting.Lines(text, TextRange.FromBounds(2, 3)));

        Assert.Equal("a\nb\n  c\n", text.Apply([.. edits]).ToString());
    }

    [AvaloniaFact]
    public async Task ReformatCodeLaysTheFileOutAsOneUndoStep()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-reformat-file-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root, "Main.java", Messy);
            List<(JsonElement? Range, bool InsertSpaces)> asked = [];
            TestLanguageSession.Install(window, root, responder: (_, request, _) =>
            {
                JsonElement parameters = request.GetProperty("params");
                Assert.Equal(java, new Uri(parameters.GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath);
                JsonElement options = parameters.GetProperty("options");
                asked.Add((parameters.TryGetProperty("range", out JsonElement range) ? range.Clone() : null, options.GetProperty("insertSpaces").GetBoolean()));
                return Task.FromResult<JsonElement?>(WholeFile(Text(window), Laid));
            });

            await window.ReformatAsync();

            Assert.Equal(Laid, Text(window));
            Assert.Equal("Reformatted Main.java", window.StatusText);
            (JsonElement? lines, bool insertSpaces) = Assert.Single(asked);
            Assert.Null(lines);
            Assert.True(insertSpaces);

            window.Editor.Document.Undo();
            Assert.Equal(Messy, Text(window));
            window.Editor.Document.Redo();

            await window.ReformatAsync();
            Assert.Equal("Main.java is already formatted", window.StatusText);
            Assert.Equal(Laid, Text(window));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void SaveAllFormatsOnlyChangedFilesIncludingBackgroundTabs()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-format-save-all-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        var settings = window.SettingsKept.Value;
        try
        {
            window.SettingsKept.Update(s => s with { ReformatOnSave = true });
            Open(window, root, "Clean.java", Messy);
            string first = Open(window, root, "First.java", "");
            window.Editor.Document.SetText(Messy, window.Editor.Selections);
            string second = Open(window, root, "Second.java", "");
            window.Editor.Document.SetText(Messy, window.Editor.Selections);
            window.Editor.Selections = SelectionSet.Single(new Selection(0, 5));
            List<string> requests = [];
            TestLanguageSession.Install(window, root, responder: (_, request, _) =>
            {
                JsonElement parameters = request.GetProperty("params");
                Assert.False(parameters.TryGetProperty("range", out _));
                requests.Add(new Uri(parameters.GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath);
                return Task.FromResult<JsonElement?>(WholeFile(Messy, Laid));
            });

            Assert.Null(window.Actions.Registry.Run(AppActions.SaveAll));

            Assert.Equal(new[] { first, second }.Order(), requests.Order());
            Assert.Equal(Laid, File.ReadAllText(first));
            Assert.Equal(Laid, File.ReadAllText(second));
            Assert.Equal(second, window.SourcePath);
        }
        finally
        {
            window.SettingsKept.Update(_ => settings);
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void ClosingAModifiedTabSavesWithoutRequestingFormatting()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-format-implicit-save-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        var settings = window.SettingsKept.Value;
        try
        {
            window.SettingsKept.Update(s => s with { ReformatOnSave = true });
            string path = Open(window, root, "Main.java", "");
            window.Editor.Document.SetText(Messy, window.Editor.Selections);
            int requests = 0;
            TestLanguageSession.Install(window, root, responder: (_, _, _) =>
            {
                requests++;
                return Task.FromResult<JsonElement?>(WholeFile(Messy, Laid));
            });

            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            Assert.Equal(0, requests);
            Assert.Equal(Messy, File.ReadAllText(path));
        }
        finally
        {
            window.SettingsKept.Update(_ => settings);
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task SaveWritesTheLatestTextAfterTimeoutAndIgnoresALateAnswer()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-format-save-timeout-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        var settings = window.SettingsKept.Value;
        try
        {
            window.SettingsKept.Update(s => s with { ReformatOnSave = true });
            string path = Open(window, root, "Main.java", "");
            window.Editor.Document.SetText(Messy, window.Editor.Selections);
            TaskCompletionSource<JsonElement?> answer = new();
            TestLanguageSession.Install(window, root, responder: (_, _, _) => answer.Task);
            TaskCompletionSource saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.EditorTabs.Active!.Saved += (_, _) => saved.TrySetResult();

            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            string latest = Messy + "// edited while waiting";
            window.Editor.Document.SetText(latest, window.Editor.Selections);
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("3 seconds", window.StatusText);
            Assert.Equal(latest, File.ReadAllText(path));

            answer.SetResult(WholeFile(Messy, Laid));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(latest, Text(window));
            Assert.False(window.Editor.Document.IsModified);
        }
        finally
        {
            window.SettingsKept.Update(_ => settings);
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task ASelectionAsksForItsLinesAlone()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-reformat-lines-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Open(window, root, "Main.java", Messy);
            TextSnapshot text = window.Editor.Document.Snapshot;
            TextRange? asked = null;
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                Assert.Equal("textDocument/rangeFormatting", method);
                JsonElement range = request.GetProperty("params").GetProperty("range");
                asked = TextRange.FromBounds(
                    text.GetOffset(new TextPosition(range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("character").GetInt32())),
                    text.GetOffset(new TextPosition(range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("character").GetInt32())));
                // The server indents line 1 and, past what was asked, line 3.
                return Task.FromResult<JsonElement?>(Json("""
                    [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    " },
                      { "range": { "start": { "line": 3, "character": 0 }, "end": { "line": 3, "character": 0 } }, "newText": "        " } ]
                    """));
            });
            window.Editor.Selections = SelectionSet.Single(new Selection(text.GetOffset(new TextPosition(1, 2)), text.GetOffset(new TextPosition(1, 4))));

            await window.ReformatAsync();

            Assert.Equal(TextRange.FromBounds(text.GetLineStart(1), text.GetLine(1).End), asked);
            Assert.Equal("class Main {\n    int x=1;\n  void run(){\nx=2;\n  }\n}\n", Text(window));
            Assert.Equal("Reformatted the selected lines", window.StatusText);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AnAnswerOverTextEditedMeanwhileIsRefusedAndTypingElsewhereIsKept()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-reformat-typed-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Open(window, root, "Main.java", Messy);
            TextDocument document = window.Editor.Document;
            Queue<TaskCompletionSource<JsonElement?>> answers = new();
            answers.Enqueue(new TaskCompletionSource<JsonElement?>());
            TestLanguageSession.Install(window, root, responder: (_, _, _) => answers.Peek().Task);

            // Typed at the end while the server works: carried, the reformat applied around it.
            Task running = window.ReformatAsync();
            document.Edit([new TextEdit(document.Snapshot.Length, 0, "// end\n")], window.Editor.Selections, window.Editor.Selections);
            answers.Dequeue().SetResult(WholeFile(Messy, Laid));
            await running;
            Assert.Equal(Laid + "// end\n", Text(window));

            // Typed into what the reformat would change: refused.
            string now = Text(window);
            answers.Enqueue(new TaskCompletionSource<JsonElement?>());
            running = window.ReformatAsync();
            document.Edit([new TextEdit(now.IndexOf("= 1", StringComparison.Ordinal), 0, "y")], window.Editor.Selections, window.Editor.Selections);
            answers.Dequeue().SetResult(Json("""[ { "range": { "start": { "line": 1, "character": 8 }, "end": { "line": 1, "character": 13 } }, "newText": "x  =  1" } ]"""));
            await running;
            Assert.Equal("Reformat Code was not applied: the code it changes was edited meanwhile", window.StatusText);
            Assert.Contains("x y= 1", Text(window), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AReadOnlyFileOrOneOfAnotherLanguageIsNotReformatted()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-reformat-refused-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Open(window, root, "Main.java", Messy);
            int asked = 0;
            TestLanguageSession.Install(window, root, responder: (_, _, _) =>
            {
                asked++;
                return Task.FromResult<JsonElement?>(WholeFile(Messy, Laid));
            });
            window.Editor.Document.IsReadOnly = true;
            await window.ReformatAsync();
            Assert.Equal("Reformat Code was not applied: Main.java is read-only", window.StatusText);
            Assert.Equal(Messy, Text(window));
            Assert.Equal(0, asked);

            Open(window, root, "notes.xml", "<a><b/></a>\n");
            Assert.Equal("Reformat Code lays out Java and Kotlin files", window.Actions.Registry.Run(AppActions.Reformat));
            Assert.Equal(0, asked);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void JdtLsIsGivenWayfarersIntelliJProfile()
    {
        string cache = Directory.CreateTempSubdirectory("wayfarer-format-profile-").FullName;
        try
        {
            JvmLanguageConfiguration java = new(null, "java", cache);
            string url = Assert.IsType<string>(java.Section("java.format.settings.url"));
            string file = new Uri(url).LocalPath;
            string text = File.ReadAllText(file);
            Assert.Equal(JvmLanguageConfiguration.FormatterText(), text);
            string profile = Assert.IsType<string>(java.Section("java.format.settings.profile"));
            Assert.Contains($"name=\"{profile}\"", text, StringComparison.Ordinal);

            JsonElement format = JsonSerializer.SerializeToElement(java.Init([]))
                .GetProperty("settings").GetProperty("java").GetProperty("format");
            Assert.True(format.GetProperty("enabled").GetBoolean());
            Assert.Equal(url, format.GetProperty("settings").GetProperty("url").GetString());
            Assert.Equal(profile, format.GetProperty("settings").GetProperty("profile").GetString());
            Assert.Null(java.Section("java.home"));
        }
        finally
        {
            Directory.Delete(cache, true);
        }
    }

    private const string JavaMessy = """
        package example;
        public class Messy{
        public static int sum(int a,int b){
        if(a>b){return a-b;}else{
        return a+b;}
        }
        @Deprecated public static int twice(int a){ return a*2; }
        }

        """;

    private const string JavaLaid = """
        package example;

        public class Messy {
            public static int sum(int a, int b) {
                if (a > b) {
                    return a - b;
                } else {
                    return a + b;
                }
            }

            @Deprecated
            public static int twice(int a) {
                return a * 2;
            }
        }

        """;

    private const string KotlinMessy = """
        package example
        fun   area(width:Int,height:Int):Int{
        val result=width*height
              return result
        }

        """;

    private const string KotlinLaid = """
        package example

        fun area(width: Int, height: Int): Int {
            val result = width * height
            return result
        }

        """;

    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to have them lay files out.")]
    [InlineData("java")]
    [InlineData("kotlin")]
    public async Task EachServerLaysOutAFileInIntelliJsStyle(string language)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(root);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        JvmLanguageClient? server = null;
        try
        {
            WorkspaceSnapshot snapshot = (await session.RefreshAsync(root, cancel))!;
            (string file, string source, string expected) = language == "java"
                ? (Path.Combine(root, "library/src/main/java/example/Messy.java"), JavaMessy, JavaLaid)
                : (Path.Combine(root, "library/src/main/kotlin/example/Messy.kt"), KotlinMessy, KotlinLaid);
            await File.WriteAllTextAsync(file, source, cancel);
            server = await JvmLanguageClient.StartAsync(root, language, cancel, snapshot);
            Assert.True(server.Formats, $"The {language} server offers no formatting");
            if (language == "java")
            {
                await server.WaitUntilReadyAsync(cancel);
            }
            string uri = new Uri(file).AbsoluteUri;
            await server.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = language, version = 1, text = source } }, cancel);
            TextSnapshot text = TextSnapshot.From(source);

            string laid = await LaidAsync(new IndentOptions(4));
            Assert.Equal(expected, laid);
            // JDT LS takes the file's own indentation, sent with the request, over the profile's. kotlin-lsp keeps Kotlin's
            // official 4 spaces whatever the request or an .editorconfig says (docs/todo.md).
            if (language == "java")
            {
                Assert.Equal(expected.Replace("    ", "  ", StringComparison.Ordinal), await LaidAsync(new IndentOptions(2, TabWidth: 2)));
            }

            async Task<string> LaidAsync(IndentOptions indent)
            {
                JsonElement answer = await server.RequestAsync("textDocument/formatting",
                    new { textDocument = new { uri }, options = Reformatting.Options(indent, EditorConfig.None) }, cancel);
                return text.Apply([.. Reformatting.Edits(text, answer, "\n", indent, within: null)]).ToString();
            }
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to reformat a Java file in the editor.")]
    public async Task ReformatCodeInTheEditorLaysJavaOutThroughJdtLs()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("maven");
        string file = Path.Combine(root, "library/src/main/java/example/Messy.java");
        await File.WriteAllTextAsync(file, JavaMessy, cancel);
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            window.OpenSource(file);
            Dispatcher.UIThread.RunJobs();

            await window.ReformatAsync();

            Assert.Equal("Reformatted Messy.java", window.StatusText);
            Assert.Equal(JavaLaid, Text(window));
            window.Editor.Document.Undo();
            Assert.Equal(JavaMessy, Text(window));
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    /// <summary>A server's answer that writes <paramref name="laid"/> over the whole of <paramref name="text"/>.</summary>
    private static JsonElement WholeFile(string text, string laid)
    {
        TextSnapshot snapshot = TextSnapshot.From(text);
        TextPosition end = snapshot.GetPosition(snapshot.Length);
        return JsonSerializer.SerializeToElement(new[]
        {
            new { range = new { start = new { line = 0, character = 0 }, end = new { line = end.Line, character = end.Column } }, newText = laid },
        });
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Text(EditorWindow window) => window.Editor.Document.Snapshot.ToString();

    private static string Open(EditorWindow window, string root, string name, string text)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        window.OpenSource(path);
        Dispatcher.UIThread.RunJobs();
        return path;
    }
}
