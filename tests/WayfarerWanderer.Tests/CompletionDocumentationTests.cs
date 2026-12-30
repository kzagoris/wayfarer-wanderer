using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The card beside the completion list: what it says of a Java and a Kotlin suggestion, that it follows the choice
/// and never shows a late answer, and where it stands.</summary>
public sealed class CompletionDocumentationTests
{
    private const string Source = "class A {\n    void m() {\n        \n    }\n}\n";

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static QuickDoc? Of(string item, string language)
    {
        JsonElement json = Json(item);
        return CompletionDocumentation.Of(CompletionModel.Parse(Json("[" + item + "]"), out _).Single(), json, language);
    }

    [Fact]
    public void AJavaSuggestionIsHeadedByItsOwnerAndItsSignatureAsJavaWritesIt()
    {
        QuickDoc doc = Of("""
            { "label": "greet(String name) : String", "kind": 2, "detail": "A.greet(String name) : String",
              "documentation": { "kind": "markdown", "value": "Greets **someone** .\n\n* **Parameters:**\n  * **name** who\n* **Returns:**\n  * the words" } }
            """, "java")!;

        Assert.Equal(("A", "String greet(String name)", "java"), (doc.Owner, doc.Signature, doc.SignatureLanguage));
        Assert.Contains("Greets someone", doc.PlainText(), StringComparison.Ordinal);
        Assert.Equal(["Params:", "Returns:"], doc.Body.OfType<QuickDocTagSection>().Select(s => s.Label));

        QuickDoc type = Of("""{ "label": "ArrayList - java.util", "kind": 7, "detail": "java.util.ArrayList", "documentation": "A <list> of *things*" }""", "java")!;
        Assert.Equal(("java.util", "ArrayList"), (type.Owner, type.Signature));
        // A bare string is plain text, shown as written.
        Assert.Equal("A <list> of *things*", type.Body.Single().PlainText());
    }

    [Fact]
    public void AKotlinSuggestionsSignatureComesFromWhatStandsBesideItsLabel()
    {
        const string words = "\"documentation\": { \"kind\": \"markdown\", \"value\": \"Says it.\" }";
        QuickDoc Kotlin(string item) => Of("{ " + item + ", " + words + " }", "kotlin")!;

        Assert.Equal("greet(name: String): String", Kotlin("""
            "label": "greet", "kind": 2, "labelDetails": { "detail": "(name: String)", "description": "String" }
            """).Signature);
        QuickDoc extension = Kotlin("""
            "label": "map", "kind": 3, "labelDetails": { "detail": "(transform: (T) -> R) for Iterable<T> in kotlin.collections", "description": "List<R>" }
            """);
        Assert.Equal(("kotlin.collections", "map(transform: (T) -> R): List<R>"), (extension.Owner, extension.Signature));
        QuickDoc type = Kotlin("""
            "label": "Greeting", "kind": 7, "labelDetails": { "detail": " (example)" }
            """);
        Assert.Equal(("example", "Greeting"), (type.Owner, type.Signature));
    }

    [Fact]
    public void AnExampleTheDocumentationOpensWithStaysInItsBody()
    {
        QuickDoc example = Of("""{ "label": "run() : void", "kind": 2, "detail": "A.run() : void", "documentation": { "kind": "markdown", "value": "```java\nstart();\n```\nThen waits." } }""", "java")!;
        Assert.Equal("void run()", example.Signature);
        Assert.Equal("start();", Assert.IsType<QuickDocCodeBlock>(example.Body[0]).Code);

        // Also one that calls the suggestion itself.
        QuickDoc call = Of("""{ "label": "run() : void", "kind": 2, "detail": "A.run() : void", "documentation": { "kind": "markdown", "value": "```java\nworker.run();\n```\nRuns it." } }""", "java")!;
        Assert.Equal(("A", "void run()"), (call.Owner, call.Signature));
        Assert.Equal("worker.run();", Assert.IsType<QuickDocCodeBlock>(call.Body[0]).Code);
    }

    [Theory]
    [InlineData("""{ "label": "x", "kind": 6, "detail": "int" }""")]
    [InlineData("""{ "label": "x", "kind": 6, "documentation": "  " }""")]
    [InlineData("""{ "label": "x", "kind": 6, "documentation": { "kind": "markdown", "value": "" } }""")]
    [InlineData("""{ "label": "x", "kind": 6, "documentation": null }""")]
    public void WhatNothingDocumentsHasNoCard(string item) => Assert.Null(Of(item, "java"));

    [Fact]
    public void LongDocumentationIsCut()
    {
        string item = JsonSerializer.Serialize(new { label = "x", kind = 6, documentation = new { kind = "markdown", value = string.Concat(Enumerable.Repeat("Some words of it.\n\n", 50_000)) } });
        string said = Of(item, "java")!.PlainText();
        Assert.InRange(said.Length, 1_000, CompletionDocumentation.MostCharacters + 100);
        Assert.EndsWith("…", said, StringComparison.Ordinal);
        // One line without an end is cut too, never inside a character of two halves.
        Assert.DoesNotContain('\uFFFD', Of(JsonSerializer.Serialize(new { label = "x", documentation = "a" + string.Concat(Enumerable.Repeat("😀", 20_000)) }), "java")!.PlainText());
    }

    /// <summary>A window on a Java file whose server lists three suggestions and documents each as <paramref name="resolve"/> says, or where
    /// it is null leaves that unanswered (<see cref="Answer"/>).</summary>
    private static async Task InWindowAsync(Func<string, string?>? resolve, Func<EditorWindow, InMemoryLanguageTransport, Task> test,
        double width = 1400, double height = 700, string[]? names = null)
    {
        string root = TestFolders.Create("wayfarer-completion-card-");
        string file = Path.Combine(root, "A.java");
        await File.WriteAllTextAsync(file, Source, TestContext.Current.CancellationToken);
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.Width, window.Height) = (width, height);
        InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root, responder: TestLanguageSession.For(new Dictionary<string, Func<JsonElement, JsonElement?>>
        {
            ["textDocument/completion"] = _ => JsonSerializer.SerializeToElement((names ?? ["greet", "grow", "grin"]).Select((name, i) =>
                new { label = name + "() : void", kind = 2, detail = $"A.{name}() : void", sortText = $"{i}", insertText = name, data = new { rid = i } })),
            ["completionItem/resolve"] = request => Documented(request, resolve!(NameIn(request))),
        }));
        transport.Unanswered = method => resolve is null && method == "completionItem/resolve";
        window.Show();
        try
        {
            window.OpenSource(file);
            window.Editor.GoTo(new TextPosition(2, 8));
            window.Editor.Focus();
            window.KeyTextInput("gr");
            Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
            await Wait.UntilAsync(() => window.Completion.Shown.Count == 3, "the suggestions");
            await test(window, transport);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    private static void Press(EditorWindow window, Key key, PhysicalKey physical) => window.KeyPress(key, RawInputModifiers.None, physical, null);

    private static string Said(EditorWindow window) => window.CompletionCard?.Text ?? string.Empty;

    private static string NameIn(JsonElement request) => CompletionModel.Bare(request.GetProperty("params").GetProperty("label").GetString()!);

    private static JsonElement Documented(JsonElement request, string? words)
    {
        Dictionary<string, object?> item = request.GetProperty("params").EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        if (words is not null)
        {
            item["documentation"] = new { kind = "markdown", value = words };
        }
        return JsonSerializer.SerializeToElement(item);
    }

    private static JsonElement[] Requests(InMemoryLanguageTransport transport, string asked) =>
        [.. transport.Sent.Where(m => m.TryGetProperty("method", out JsonElement method) && method.GetString() == asked)];

    /// <summary>The suggestions the server was asked to document, in order.</summary>
    private static string[] Resolved(InMemoryLanguageTransport transport) => [.. Requests(transport, "completionItem/resolve").Select(NameIn)];

    /// <summary>The server answers the ask at <paramref name="index"/> now, whether or not it was told to stop.</summary>
    private static void Answer(InMemoryLanguageTransport transport, int index, string words)
    {
        JsonElement request = Requests(transport, "completionItem/resolve")[index];
        transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = request.GetProperty("id"), result = Documented(request, words) }));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The server answers every ask from <paramref name="from"/> on with these words until a card shows: a list that lists itself anew asks
    /// once more, and what was asked before is then waited for by nobody.</summary>
    private static Task ShowsAsync(EditorWindow window, InMemoryLanguageTransport transport, int from, string words, string what)
    {
        int next = from;
        return Wait.UntilAsync(() =>
        {
            while (next < Resolved(transport).Length) Answer(transport, next++, words);
            return window.CompletionCard is { IsOpen: true } && Said(window).Length > 0;
        }, what);
    }

    private static Task CancelledAsync(InMemoryLanguageTransport transport, int index)
    {
        int id = Requests(transport, "completionItem/resolve")[index].GetProperty("id").GetInt32();
        return Wait.UntilAsync(() => Requests(transport, "$/cancelRequest").Any(m => m.GetProperty("params").GetProperty("id").GetInt32() == id), "the server to be told");
    }

    [AvaloniaFact]
    public Task TheCardFollowsTheChoiceBesideTheListAndGoesWithIt() => InWindowAsync(name => "About " + name, async (window, transport) =>
    {
        await Wait.UntilAsync(() => Said(window).Contains("About greet", StringComparison.Ordinal), "the first card");
        QuickDocCard card = window.CompletionCard!;
        Assert.Equal(("A", "void greet()"), (card.Document!.Owner, card.Document.Signature));
        window.UpdateLayout();
        Rect list = window.Completion.Place!.Value;
        Rect at = new(card.Frame.TranslatePoint(default, window.Editor)!.Value, card.Frame.Bounds.Size);
        Assert.True(at.X >= list.Right && Math.Abs(at.Y - list.Y) < 1, $"{at} beside {list}");

        // Arrows pressed through the list ask only of the one they rest at, and the card passed is gone at once.
        TimeSpan rest = EditorWindow.CompletionDocumentationDelay;
        try
        {
            // The one passed is never rested at, however long a busy machine takes over the key.
            EditorWindow.CompletionDocumentationDelay = TimeSpan.FromHours(1);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.False(card.IsOpen);
        }
        finally
        {
            EditorWindow.CompletionDocumentationDelay = rest;
        }
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await Wait.UntilAsync(() => Said(window).Contains("About grin", StringComparison.Ordinal), "the last card");
        // The first may be asked of again where the list lists itself anew; the one passed never is.
        string[] asked = Resolved(transport);
        Assert.Equal("grin", asked[^1]);
        Assert.All(asked[..^1], name => Assert.Equal("greet", name));

        // Clicking the card's words leaves the keys, and the list, with the editor.
        Point inside = card.Frame.TranslatePoint(new Point(20, card.Frame.Bounds.Height - 14), window)!.Value;
        window.MouseDown(inside, MouseButton.Left);
        window.MouseUp(inside, MouseButton.Left);
        Assert.True(window.Editor.IsKeyboardFocusWithin);
        Assert.True(window.Completion.IsOpen && card.IsOpen);

        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(window.Completion.IsOpen || card.IsOpen);
    });

    [AvaloniaFact]
    public Task ALateAnswerForAnEarlierChoiceIsNotShown() => InWindowAsync(null, async (window, transport) =>
    {
        await Wait.UntilAsync(() => Resolved(transport).Length > 0, "the first to be asked");
        int before = Resolved(transport).Length;
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await CancelledAsync(transport, before - 1);
        await Wait.UntilAsync(() => Resolved(transport).Length > before, "the second to be asked");
        Answer(transport, before - 1, "About greet");
        Assert.Equal(string.Empty, Said(window));
        await ShowsAsync(window, transport, before, "About grow", "the second's card");
        Assert.Contains("About grow", Said(window), StringComparison.Ordinal);
    });

    [AvaloniaFact]
    public Task AnAnswerForTheTextBeforeALetterWasTypedIsNotShown() => InWindowAsync(null, async (window, transport) =>
    {
        await Wait.UntilAsync(() => Resolved(transport).Length > 0, "the first to be asked");
        int before = Resolved(transport).Length;
        window.KeyTextInput("e");
        Assert.Equal("greet", CompletionModel.Bare(window.Completion.Selected!.Label));
        await CancelledAsync(transport, before - 1);
        await Wait.UntilAsync(() => Resolved(transport).Length > before, "it to be asked again");
        Answer(transport, before - 1, "Of the text before");
        Assert.Equal(string.Empty, Said(window));
        await ShowsAsync(window, transport, before, "Of the text now", "the card");
        int asked = Resolved(transport).Length;
        Assert.Contains("Of the text now", Said(window), StringComparison.Ordinal);

        // Once shown, the same suggestion's card stays as its word grows, and nothing more is asked.
        window.KeyTextInput("e");
        Assert.True(window.CompletionCard!.IsOpen);
        Assert.Equal(asked, Resolved(transport).Length);
    });

    /// <summary>Two rows that read alike are two suggestions: the first's card goes at once, and the second's has its own links.</summary>
    [AvaloniaFact]
    public Task AnotherSuggestionThatReadsAlikeHasItsOwnCard() => InWindowAsync(null, async (window, transport) =>
    {
        await ShowsAsync(window, transport, 0, "See [it](https://example.com/one)", "the first's card");
        int asked = Resolved(transport).Length;
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.False(window.CompletionCard!.IsOpen);
        await ShowsAsync(window, transport, asked, "See [it](https://example.com/two)", "the second's card");
        QuickDocParagraph words = Assert.IsType<QuickDocParagraph>(Assert.Single(window.CompletionCard!.Document!.Body));
        Assert.Equal("https://example.com/two", Assert.Single(words.Inlines.OfType<QuickDocLink>()).Target);
    }, names: ["greet", "greet", "grin"]);

    [AvaloniaFact]
    public Task AnAnswerAfterTheListClosedIsNotShown() => InWindowAsync(null, async (window, transport) =>
    {
        await Wait.UntilAsync(() => Resolved(transport).Length == 1, "it to be asked");
        Press(window, Key.Escape, PhysicalKey.Escape);
        await CancelledAsync(transport, 0);
        Answer(transport, 0, "About greet");
        Assert.False(window.CompletionCard!.IsOpen);
        Assert.False(window.Completion.IsOpen);
    });

    [AvaloniaFact]
    public Task ASuggestionIsTakenWithoutWaitingForItsDocumentation() => InWindowAsync(null, async (window, transport) =>
    {
        await Wait.UntilAsync(() => Resolved(transport).Length == 1, "it to be asked");
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("greet", window.Editor.Document.Snapshot.GetLineText(2).Trim());
        Assert.Single(Resolved(transport));
    });

    [AvaloniaFact]
    public Task WithNoDocumentationThereIsNoCard() => InWindowAsync(name => name == "grow" ? "About grow" : null, async (window, transport) =>
    {
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await Wait.UntilAsync(() => Said(window).Length > 0, "the second's card");
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await Wait.UntilAsync(() => Resolved(transport).Contains("grin"), "the last to be asked");
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.CompletionCard!.IsOpen);
        Assert.True(window.Completion.IsOpen);
    });

    [AvaloniaTheory]
    [InlineData(1400, 700)]
    [InlineData(900, 500)]
    [InlineData(640, 420)]
    public Task LongDocumentationStaysInTheWindowClearOfTheListAndScrolls(double width, double height) =>
        InWindowAsync(_ => string.Concat(Enumerable.Repeat("Some words that say what it does, at length and more than once.\n\n", 60)), async (window, _) =>
        {
            await Wait.UntilAsync(() => window.CompletionCard?.Frame.Parent is not null && window.CompletionCard.Frame.Bounds.Height > 0, "the card");
            window.UpdateLayout();
            QuickDocCard card = window.CompletionCard!;
            Rect list = window.Completion.Place!.Value;
            list = list.WithX(window.Editor.TranslatePoint(list.Position, window)!.Value.X).WithY(window.Editor.TranslatePoint(list.Position, window)!.Value.Y);
            Rect at = new(card.Frame.TranslatePoint(default, window)!.Value, card.Frame.Bounds.Size);
            Assert.True(new Rect(window.ClientSize).Contains(at), $"{at} in {window.ClientSize}");
            Assert.False(at.Intersects(list), $"{at} over {list}");
            Avalonia.Controls.ScrollViewer words = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(card.Frame).OfType<Avalonia.Controls.ScrollViewer>().First();
            Assert.True(words.Extent.Height > words.Viewport.Height);
        }, width, height);

    /// <summary>The real servers document a suggestion only when told that it may be resolved, each in its own Markdown.</summary>
    [Trait("Category", "JVM")]
    [AvaloniaTheory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS and kotlin-lsp to document their suggestions.")]
    [InlineData("library/src/main/java/example/Welcome.java", "package example;\n\nclass Welcome {\n    /** Greets <b>someone</b>.\n     * @param name who */\n    String greetOne(String name) {\n        return name;\n    }\n\n    void all() {\n        this.greetO\n    }\n}\n",
        "Welcome", "String greetOne(String name)")]
    [InlineData("app/src/main/kotlin/example/Welcome.kt", "package example\n\nclass Welcome {\n    /**\n     * Greets **someone**.\n     * @param name who\n     */\n    fun greetOne(name: String): String = name\n\n    fun all() {\n        this.greetO\n    }\n}\n",
        null, "greetOne(name: String): String")]
    public async Task TheServersDocumentASuggestion(string path, string source, string? owner, string signature)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle"), file = Path.Combine([root, .. path.Split('/')]);
        await File.WriteAllTextAsync(file, source, cancel);
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument());
        (window.Width, window.Height) = (1600, 900);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Wait.Imported(window);
            window.OpenSource(file);
            window.Editor.GoTo(window.Editor.Document.Snapshot.GetPosition(source.IndexOf("this.greetO", StringComparison.Ordinal) + "this.greetO".Length));
            window.Editor.Focus();
            // The first answers come while the server still reads the project.
            int polls = 0;
            await Wait.UntilAsync(() =>
            {
                if (!window.Completion.IsOpen && ++polls % 100 == 1) window.Actions.TryExecute(EditorWindow.CompleteAction);
                return Said(window).Contains("Greets someone", StringComparison.Ordinal);
            }, "the documentation", now: () => window.StatusText + " / " + string.Join(", ", window.Completion.Shown.Select(c => c.Label)), limit: TimeSpan.FromMinutes(3), cancel: cancel);
            QuickDoc doc = window.CompletionCard!.Document!;
            Assert.Equal((owner, signature), (doc.Owner, doc.Signature));
            Assert.Contains("name", doc.PlainText()[signature.Length..], StringComparison.Ordinal);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString().Contains("this.greetOne(", StringComparison.Ordinal), "it to be inserted", cancel: cancel);
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            try { TestFolders.Delete(root); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
