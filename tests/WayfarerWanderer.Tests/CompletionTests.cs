using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

public sealed class CompletionTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void ParsesAListKeepingSnippetsAndLeavingOutRepeatedDetail()
    {
        var choices = CompletionModel.Parse(Json("""
            { "isIncomplete": true, "items": [
              { "label": "System - java.lang", "kind": 7, "detail": "java.lang.System", "sortText": "2", "filterText": "System" },
              { "label": "sysout", "kind": 15, "insertTextFormat": 2, "insertText": "System.out.println(${1:value});$0" },
              { "label": "size", "kind": 2, "labelDetails": { "detail": "()", "description": "Int" }, "detail": "size" }
            ] }
            """), out bool incomplete);

        Assert.True(incomplete);
        Assert.Equal(["System - java.lang", "sysout", "size()"], choices.Select(c => c.Label));
        Assert.Equal(["java.lang.System", "", "Int"], choices.Select(c => c.Detail));
        Assert.True(CompletionModel.IsSnippet(choices[1].Item));
        Assert.False(CompletionModel.IsSnippet(choices[0].Item));
        var (_, replace, snippet) = CompletionModel.SnippetEdits(TextSnapshot.From("sys"), choices[1].Item, 0, 3);
        Assert.Equal(new TextRange(0, 3), replace);
        Assert.Equal("System.out.println(value);", snippet.Text);
        // Without a filter text the label's name narrows it, not what JDT LS appends.
        Assert.Equal("size", choices[2].Filter);
    }

    [Fact]
    public void ABlockSnippetKeepsTheCompletedLinesIndentation()
    {
        TextSnapshot text = TextSnapshot.From("void main() {\n        fori\n}");
        int caret = text.ToString().IndexOf("fori", StringComparison.Ordinal) + 4;
        JsonElement item = Json("""
            {
              "label": "fori",
              "insertTextFormat": 2,
              "insertText": "for (${1:int} ${2:i} = 0; $2 < ${3:numbers.length}; $2++) {\n\t$0\n}"
            }
            """);

        var (_, _, snippet) = CompletionModel.SnippetEdits(
            text, item, caret - 4, caret, new IndentOptions(4, false, 4));

        Assert.Equal("for (int i = 0; i < numbers.length; i++) {\n            \n        }", snippet.Text);
        Assert.Equal(new TextRange(55, 0), snippet.End);
        Assert.Equal([new TextRange(5, 3), new TextRange(9, 1), new TextRange(16, 1),
            new TextRange(36, 1), new TextRange(20, 14)], snippet.Fields.SelectMany(fields => fields));
    }

    [Fact]
    public void SplitsALabelIntoNameQualifierAndType()
    {
        var choices = CompletionModel.Parse(Json("""
            [ { "label": "System - java.lang", "kind": 7, "detail": "java.lang.System" },
              { "label": "println(String x) : void", "kind": 2, "detail": "PrintStream.println(String x) : void" },
              { "label": "SynchronousQueue<E> - java.util.concurrent", "kind": 7, "detail": "java.util.concurrent.SynchronousQueue" },
              { "label": "size", "kind": 2, "labelDetails": { "detail": "()", "description": "Int" } },
              { "label": "old", "kind": 5, "tags": [1] } ]
            """), out _);

        Assert.Equal(("System", "java.lang", ""), choices[0].Parts);
        Assert.Equal(("println(String x)", "", "void"), choices[1].Parts);
        Assert.Equal(("SynchronousQueue<E>", "java.util.concurrent", ""), choices[2].Parts);
        Assert.Equal(("size()", "", "Int"), choices[3].Parts);
        Assert.Equal([false, false, false, false, true], choices.Select(c => c.Deprecated));
    }

    [Fact]
    public void MarksTheLettersTypedWhereTheyMatched()
    {
        Assert.Equal([0, 1, 2], CompletionModel.MatchedAt("SystemTray", "sys"));
        Assert.Equal([0, 6], CompletionModel.MatchedAt("SystemTray", "ST"));
        Assert.Equal([2, 3], CompletionModel.MatchedAt("toString", "St"));
        Assert.Empty(CompletionModel.MatchedAt("toString", "xyz"));
        Assert.Empty(CompletionModel.MatchedAt("toString", ""));
    }

    [Fact]
    public void NarrowsByPrefixThenCaseThenHumpsThenAnywhere()
    {
        var choices = CompletionModel.Parse(Json("""
            [ { "label": "getSize", "sortText": "1" }, { "label": "toString", "sortText": "2" }, { "label": "GetType", "sortText": "3" },
              { "label": "getsome", "sortText": "4" }, { "label": "forget", "sortText": "5" }, { "label": "hashCode", "sortText": "6" } ]
            """), out _);

        Assert.Equal(["getSize", "getsome", "GetType", "forget"], CompletionModel.Narrow(choices, "get").Select(c => c.Label));
        Assert.Equal(["getSize"], CompletionModel.Narrow(choices, "gS").Select(c => c.Label));
        Assert.Equal("toString", CompletionModel.Narrow(choices, "tS")[0].Label);
        Assert.Empty(CompletionModel.Narrow(choices, "xyz"));
        Assert.Equal(6, CompletionModel.Narrow(choices, "").Count);

        // When the server gives equal sortText (e.g. JDT LS ordering java.awt before java.lang), the shorter name wins.
        var tied = CompletionModel.Parse(Json("""
            [ { "label": "SystemColor - java.awt", "sortText": "999999180", "filterText": "SystemColor" },
              { "label": "System - java.lang", "sortText": "999999180", "filterText": "System" } ]
            """), out _);
        Assert.Equal(["System - java.lang", "SystemColor - java.awt"], CompletionModel.Narrow(tied, "Sys").Select(c => c.Label));
    }

    [Fact]
    public void AppliesTheServersEditFromItsStartToTheCaretNowAndKeepsTheImport()
    {
        // Asked at "Li|"; "st" typed since. The import goes at the top and moves the caret down a line.
        TextSnapshot text = TextSnapshot.From("package a;\nclass A { List }\n");
        int caret = text.ToString().IndexOf(" }", StringComparison.Ordinal);
        int wordStart = CompletionModel.WordStart(text, caret);
        JsonElement item = Json("""
            { "label": "List - java.util", "textEdit": { "range": { "start": { "line": 1, "character": 10 }, "end": { "line": 1, "character": 12 } }, "newText": "List" },
              "additionalTextEdits": [ { "range": { "start": { "line": 0, "character": 10 }, "end": { "line": 0, "character": 10 } }, "newText": "\n\nimport java.util.List;" } ] }
            """);

        var (edits, after) = CompletionModel.Edits(text, item, wordStart, caret);
        TextSnapshot applied = text.Apply([.. edits.OrderBy(e => e.Start)]);

        Assert.Equal("package a;\n\nimport java.util.List;\nclass A { List }\n", applied.ToString());
        Assert.Equal(applied.ToString().IndexOf(" }", StringComparison.Ordinal), after);
    }

    [Fact]
    public void WithoutAnEditTheTypedWordIsReplacedByTheName()
    {
        TextSnapshot text = TextSnapshot.From("x.pri");
        var (edits, after) = CompletionModel.Edits(text, Json("""{ "label": "println(String x) : void" }"""), 2, 5);

        Assert.Equal("x.println", text.Apply([.. edits]).ToString());
        Assert.Equal(9, after);
    }

    [Fact]
    public void AfterACommandsEditTheCaretGoesPastTheNameOrIntoTheCallsParentheses()
    {
        // kotlin-lsp's command inserts the rest of the name where the caret stands: "Gree|" takes "ting".
        SelectionSet caret = SelectionSet.Single(4);
        TextEdit[] name = [new TextEdit(4, 0, "ting")];
        Assert.Equal(8, EditorWindow.CaretAfterCompletion(caret, name, Json("""{ "label": "Greeting", "labelDetails": { "detail": " (example)" } }""")).Primary.Caret);

        // A call that takes arguments leaves the caret inside its parentheses, one that takes none after them; an import
        // added above moves both down by its length.
        TextEdit[] call = [new TextEdit(0, 0, "import a.B\n"), new TextEdit(4, 0, "sage()")];
        Assert.Equal(20, EditorWindow.CaretAfterCompletion(caret, call, Json("""{ "label": "message", "labelDetails": { "detail": "(name: String!)" } }""")).Primary.Caret);
        Assert.Equal(21, EditorWindow.CaretAfterCompletion(caret, call, Json("""{ "label": "message", "labelDetails": { "detail": "()" } }""")).Primary.Caret);

        // An edit away from the caret only moves it along.
        Assert.Equal(15, EditorWindow.CaretAfterCompletion(caret, [new TextEdit(0, 0, "import a.B\n")], Json("""{ "label": "B" }""")).Primary.Caret);
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install kotlin-lsp to complete Kotlin through the server's command.")]
    public async Task EnterTakesAKotlinSuggestionThroughTheServersCommand()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle");
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(new TextDocument());
        window.Width = 1600;
        window.Height = 900;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Wait.Imported(window);
            window.OpenSource(Path.Combine(root, "app", "src", "main", "kotlin", "example", "Main.kt"));
            TextDocument document = window.Editor.Document;
            window.Editor.GoTo(new TextPosition(3, document.Snapshot.GetLineText(3).Length));
            window.Editor.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyTextInput("val s = Gree");
            // The first answers come while the server still indexes: ask again (every ten seconds, as an ask gives way to the
            // next) until the name is suggested.
            int polls = 0;
            await UntilAsync(() =>
            {
                if (++polls % 100 == 0 && !window.Completion.IsOpen) window.Actions.TryExecute(EditorWindow.CompleteAction);
                return SelectedName(window) == "Greeting";
            }, () => "Greeting was never suggested: " + window.StatusText);

            // Its item inserts nothing itself; Enter runs its command, whose edit puts the rest of the name in.
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UntilAsync(() => LineAtCaret(window) == "    val s = Greeting", () => "Greeting was never inserted: " + LineAtCaret(window));
            Assert.Equal(LineAtCaret(window).Length, window.Editor.CaretPosition.Column);

            // A function that takes an argument goes in with its parentheses, the caret between them.
            window.KeyTextInput(".mes");
            await UntilAsync(() => SelectedName(window) == "message", "message was never suggested.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UntilAsync(() => LineAtCaret(window) == "    val s = Greeting.message()", () => "message() was never inserted: " + LineAtCaret(window));
            Assert.Equal(LineAtCaret(window).Length - 1, window.Editor.CaretPosition.Column);
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            try { TestFolders.Delete(root); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to complete Java as it is typed.")]
    public async Task TypingInANewIntelliJStarterSuggestsAndInsertsWithImports()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string parent = TestFolders.Create("wayfarer completion ");
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "Typed",
            Destination = Path.Combine(parent, "typed"),
            GroupId = "com.example",
            ArtifactId = "typed",
            PackageName = "com.example.typed",
            JdkHome = NewProjectTests.JdkHome(),
            Kind = NewProjectKind.Application,
            Language = NewProjectLanguage.Java,
            Build = NewProjectBuild.IntelliJ,
            LaunchName = "Run",
        }, cancel);
        string root = generated.Destination;
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(new TextDocument());
        window.Width = 1600;
        window.Height = 900;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Wait.Imported(window);
            // On JDK 25 or newer the starter's App is a compact source file directly under src.
            string source = Path.Combine(root, "src", "App.java");
            if (!File.Exists(source))
            {
                source = Path.Combine(root, "src", "com", "example", "typed", "App.java");
            }
            window.OpenSource(source);
            TextDocument document = window.Editor.Document;
            // Start on an empty line inside main, after the println.
            int line = Enumerable.Range(0, document.Snapshot.LineCount).First(l => document.Snapshot.GetLineText(l).Contains("println", StringComparison.Ordinal));
            window.Editor.GoTo(new TextPosition(line, document.Snapshot.GetLineText(line).Length));
            window.Editor.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

            // A word typed opens the list by itself, and Enter takes the first match.
            window.KeyTextInput("Sys");
            await UntilAsync(() => window.Completion.Shown.Any(c => c.Label.StartsWith("System ", StringComparison.Ordinal)), "System was never suggested.");
            Assert.StartsWith("System ", window.Completion.Selected!.Label, StringComparison.Ordinal);
            // The list opens under the word, its names starting where the word starts.
            Avalonia.Point word = window.Editor.PointOf(window.Editor.Selections.Primary.Caret - 3);
            Avalonia.Rect place = window.Completion.Place!.Value;
            Assert.Equal(word.X, place.X + window.Completion.TextInset, 1);
            Assert.Equal(word.Y + window.Editor.LineHeight, place.Y, 1);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UntilAsync(() => !window.Completion.IsOpen && LineAtCaret(window).TrimStart() == "System", "System was never inserted.");

            // A dot asks at once; typing narrows what was sent without asking again.
            window.KeyTextInput(".");
            await UntilAsync(() => window.Completion.Shown.Any(c => c.Label.StartsWith("out", StringComparison.Ordinal)), "System's members were never suggested.");
            window.KeyTextInput("ou");
            await UntilAsync(() => window.Completion.Shown.Count > 0 && window.Completion.Shown.All(c => c.Filter.Contains("ou", StringComparison.OrdinalIgnoreCase)), "The list never narrowed to 'ou'.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.Completion.IsOpen);
            Assert.Equal("System.ou", LineAtCaret(window).TrimStart());

            // A type from another package brings its import (on a line of its own, the statement above finished first).
            window.KeyTextInput("t.println();");
            Assert.False(window.Completion.IsOpen);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyTextInput("ArrayLis");
            await UntilAsync(() => window.Completion.Selected?.Label.StartsWith("ArrayList - java.util", StringComparison.Ordinal) == true, () => "ArrayList was never suggested first: " + string.Join(" | ", window.Completion.Shown.Take(8).Select(c => c.Label)) + " / line: " + LineAtCaret(window));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            await UntilAsync(() => document.Snapshot.ToString().Contains("import java.util.ArrayList;", StringComparison.Ordinal), "ArrayList's import was never added.");
            Assert.Equal("ArrayList", LineAtCaret(window).TrimStart());
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            try { TestFolders.Delete(parent); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Trait("Category", "JVM")]
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to complete Java after a problem's card offered its fixes.")]
    public async Task SuggestionsStillComeAfterAProblemsCardOfferedItsFixes()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string parent = TestFolders.Create("wayfarer completion ");
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "Leaky",
            Destination = Path.Combine(parent, "leaky"),
            GroupId = "com.example",
            ArtifactId = "leaky",
            PackageName = "com.example.leaky",
            JdkHome = NewProjectTests.JdkHome(),
            Kind = NewProjectKind.Application,
            Language = NewProjectLanguage.Java,
            Build = NewProjectBuild.IntelliJ,
            LaunchName = "Run",
        }, cancel);
        string root = generated.Destination;
        string source = Path.Combine(root, "src", "App.java");
        if (!File.Exists(source))
        {
            source = Path.Combine(root, "src", "com", "example", "leaky", "App.java");
        }
        string package = source.EndsWith(Path.Combine("leaky", "App.java"), StringComparison.Ordinal) ? "package com.example.leaky;\n\n" : string.Empty;
        // A compact source file where the JDK has them (25 and newer), as the starter writes it there.
        await File.WriteAllTextAsync(source, package.Length == 0
            ? "import java.util.Scanner;\n\nvoid main() {\n    int k = 3;\n    IO.println(\"Hello from leaky!\");\n    int y = 5;\n\n" +
              "    Scanner myScanner = new Scanner(System.in);\n\n}\n"
            : package + "import java.util.Scanner;\n\npublic class App {\n    public static void main(String[] args) {\n" +
              "        int k = 3;\n        Scanner myScanner = new Scanner(System.in);\n\n    }\n}\n", cancel);
        WorkspaceTrust.Trust(root);
        var window = EditorApplication.CreateWindow(new TextDocument());
        window.Width = 1600;
        window.Height = 900;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Wait.Imported(window);
            window.OpenSource(source);
            TextDocument document = window.Editor.Document;
            int line = Enumerable.Range(0, document.Snapshot.LineCount).First(l => document.Snapshot.GetLineText(l).Contains("myScanner", StringComparison.Ordinal)) + 1;
            // Suggestions come at first (asking starts the server, which then reports the leak).
            window.Editor.GoTo(new TextPosition(line, 0));
            window.Editor.Focus();
            window.KeyTextInput("Sys");
            await UntilAsync(() => window.Completion.Shown.Any(c => c.Label.StartsWith("System ", StringComparison.Ordinal)), "System was never suggested at first.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            Assert.Equal(string.Empty, LineAtCaret(window));
            await UntilAsync(() => window.Editor.Markers.Any(m => m.Said.Contains("myScanner", StringComparison.Ordinal)),
                () => "The leak was never reported: " + string.Join(" | ", window.Editor.Markers.Select(m => m.Said)));

            // The pointer rests on the leak, the card opens with the server's fix, the pointer goes onto it and then away.
            using (window.CaptureRenderedFrame())
            {
            }
            int at = document.Snapshot.ToString().IndexOf("myScanner", StringComparison.Ordinal) + 2;
            Avalonia.Point over = window.Editor.TranslatePoint(window.Editor.PointOf(at) + new Avalonia.Vector(2, window.Editor.LineHeight / 2), window)!.Value;
            window.MouseMove(over, RawInputModifiers.None);
            await UntilAsync(() => window.QuickDocCard.Fixes.Count > 0, "The card never offered a fix.");
            Avalonia.Point onCard = window.QuickDocCard.Frame.TranslatePoint(new Avalonia.Point(20, 10), window)!.Value;
            window.MouseMove(new Avalonia.Point(over.X, (over.Y + onCard.Y) / 2), RawInputModifiers.None);
            window.MouseMove(onCard, RawInputModifiers.None);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "a card that wrongly goes as the pointer reaches it would have gone", cancel);
            Dispatcher.UIThread.RunJobs();
            Avalonia.Point away = new(window.Bounds.Width - 300, window.Bounds.Height - 200);
            window.MouseMove(away, RawInputModifiers.None);
            await UntilAsync(() => !window.QuickDocCard.IsOpen, "The card never went.");
            // Asking how to fix the leak leaves the file's problems shown.
            await Wait.ForAsync(TimeSpan.FromMilliseconds(3000), "problems wrongly taken back would be gone", cancel);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.Editor.Markers, m => m.Said.Contains("myScanner", StringComparison.Ordinal));

            // A click on the empty line, and a word typed there still opens the suggestions.
            Avalonia.Point empty = window.Editor.TranslatePoint(window.Editor.PointOf(document.Snapshot.GetLine(line).Start) + new Avalonia.Vector(40, window.Editor.LineHeight / 2), window)!.Value;
            window.MouseMove(empty, RawInputModifiers.None);
            window.MouseDown(empty, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(empty, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(line, window.Editor.CaretPosition.Line);
            window.KeyTextInput("Sys");
            await UntilAsync(() => window.Completion.Shown.Any(c => c.Label.StartsWith("System ", StringComparison.Ordinal)),
                () => "System was never suggested: " + window.StatusText);
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            try { TestFolders.Delete(parent); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The chosen suggestion's own name, without the detail its row shows beside it.</summary>
    private static string? SelectedName(EditorWindow window) =>
        window.Completion.Selected is { } chosen && chosen.Item.TryGetProperty("label", out JsonElement label) ? label.GetString() : null;

    private static string LineAtCaret(EditorWindow window) => window.Editor.Document.Snapshot.GetLineText(window.Editor.CaretPosition.Line);

    private static Task UntilAsync(Func<bool> done, string failure) => UntilAsync(done, () => failure);

    private static Task UntilAsync(Func<bool> done, Func<string> failure) =>
        Wait.UntilAsync(done, "a language server's answer", failure, TimeSpan.FromMinutes(3));
}
