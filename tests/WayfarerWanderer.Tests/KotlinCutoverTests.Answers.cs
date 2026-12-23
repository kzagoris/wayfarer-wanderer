using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What is said and done where the Kotlin server has no answer to give: never that it found nothing. Each is asked again of the same server once it has a model.</summary>
public sealed partial class KotlinCutoverTests
{
    private const string Text = "fun main() {\n    val a = 1\n}\nval use = main()\n", NoModel = "The Kotlin language server could not read the project's model.";

    private static object Range(int line, int from, int to) => new { start = new { line, character = from }, end = new { line, character = to } };

    /// <summary>A window whose Kotlin server refused the only model there was, and answers whatever it is asked once it has one.</summary>
    /// <param name="make">Changes what it can do and answers, before it is started.</param>
    private static async Task<Setting> WithoutModelAsync(Action<Setting>? make = null)
    {
        Setting on = new();
        await File.WriteAllTextAsync(on.Source, Text, Cancel);
        string uri = new Uri(on.Source).AbsoluteUri;
        object edit = new { changes = new Dictionary<string, object> { [uri] = new[] { new { range = Range(0, 4, 8), newText = "begin" }, new { range = Range(3, 10, 14), newText = "begin" } } } };
        on.Stand.Refuses = libraries => libraries.StartsWith("bad", StringComparison.Ordinal);
        on.Stand.Capabilities = new
        {
            definitionProvider = true, referencesProvider = true, implementationProvider = true, typeDefinitionProvider = true, documentHighlightProvider = true, foldingRangeProvider = true,
            hoverProvider = true, renameProvider = true, documentFormattingProvider = true, workspaceSymbolProvider = true, codeActionProvider = true, documentSymbolProvider = true,
        };
        on.Stand.Answers = (method, _) => method switch
        {
            "textDocument/definition" => JsonSerializer.SerializeToElement(new[] { new { uri, range = Range(0, 4, 8) } }),
            "textDocument/references" or "textDocument/implementation" or "textDocument/typeDefinition" => JsonSerializer.SerializeToElement(new[] { new { uri, range = Range(3, 10, 14) } }),
            "textDocument/documentHighlight" => JsonSerializer.SerializeToElement(new[] { new { range = Range(0, 4, 8) }, new { range = Range(3, 10, 14) } }),
            "textDocument/foldingRange" => JsonSerializer.SerializeToElement(new[] { new { startLine = 0, endLine = 2 } }),
            "textDocument/hover" => JsonSerializer.SerializeToElement(new { contents = "The start." }),
            "textDocument/rename" => JsonSerializer.SerializeToElement(edit),
            "textDocument/formatting" => JsonSerializer.SerializeToElement(new[] { new { range = Range(1, 0, 4), newText = "  " } }),
            "textDocument/codeAction" => JsonSerializer.SerializeToElement(new[] { new { title = "Call it begin", kind = "refactor.rewrite", edit } }),
            "workspace/symbol" => JsonSerializer.SerializeToElement(new[] { new { name = "main", kind = 12, location = new { uri, range = Range(0, 4, 8) } } }),
            "textDocument/documentSymbol" => JsonSerializer.SerializeToElement(new[] { new { name = "main", kind = 12, range = Range(0, 0, 10), selectionRange = Range(0, 4, 8) } }),
            _ => null,
        };
        make?.Invoke(on);
        await on.OpenAsync("bad");
        await on.AskAsync();
        await Wait.UntilAsync(() => on.State == "Kotlin · No model", "the model to be refused", now: () => on.State ?? "", cancel: Cancel);
        on.Window.Editor.Selections = SelectionSet.Single(Text.IndexOf("main", StringComparison.Ordinal) + 1);
        return on;
    }

    private static async Task TakeAsync(Setting on, string model)
    {
        await on.ImportAsync(model);
        await on.HasAsync(model, "the server to have a model");
        await on.AskAsync();
        on.Window.Editor.Selections = SelectionSet.Single(Text.IndexOf("main", StringComparison.Ordinal) + 1);
    }

    /// <summary>What a person asks for: the reason in the status bar, and nothing asked of the server; then the answer.</summary>
    [AvaloniaTheory]
    [InlineData("usages", "textDocument/references")]
    [InlineData("find", "textDocument/references", "Found 1 usage of 'main'")]
    [InlineData("declaration", "textDocument/definition")]
    [InlineData("implementation", "textDocument/implementation")]
    [InlineData("type", "textDocument/typeDefinition")]
    [InlineData("highlight", "textDocument/documentHighlight", "2 usages highlighted")]
    [InlineData("documentation", "textDocument/hover")]
    [InlineData("actions", "textDocument/codeAction")]
    [InlineData("refactorings", "textDocument/codeAction")]
    [InlineData("symbols", "workspace/symbol")]
    public async Task WhatAPersonAsksForSaysWhyThereIsNoAnswer(string what, string method, string? said = null)
    {
        await using Setting on = await WithoutModelAsync();
        EditorWindow window = on.Window;
        Task AskAsync() => what switch
        {
            "usages" => window.ShowUsagesAsync(),
            "find" => window.FindUsagesAsync(),
            "declaration" => Task.Run(() => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Assert.Null(window.Actions.Registry.Run(AppActions.GoToDeclaration))).GetTask(), Cancel),
            "implementation" => window.GoToImplementationAsync(),
            "type" => window.GoToTypeDeclarationAsync(),
            "highlight" => window.HighlightUsagesInFileAsync(),
            "documentation" => window.QuickDocumentationAsync(),
            "actions" => window.ShowQuickFixesAsync(),
            "refactorings" => window.ShowRefactorThisAsync(),
            _ => Task.Run(() => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => window.ShowGoToSymbol()!.QueryBox.Text = "main").GetTask(), Cancel),
        };
        window.StatusText = null;
        int before = on.Stand.Asked(method);
        await AskAsync();
        if (what == "symbols") await Wait.UntilAsync(() => (window.SearchShown as SymbolPopup)?.Said?.StartsWith(NoModel, StringComparison.Ordinal) == true, "the list to say why", now: () => (window.SearchShown as SymbolPopup)?.Said ?? "", cancel: Cancel);
        else await Wait.UntilAsync(() => window.StatusText?.Contains(NoModel, StringComparison.Ordinal) == true, "the reason", now: () => window.StatusText ?? "", cancel: Cancel);
        Assert.Equal((before, Text), (on.Stand.Asked(method), window.Editor.Document.Snapshot.ToString()));
        await TakeAsync(on, "good");
        // At its declaration a name has none to go to; at its use it has.
        int declared = Text.IndexOf("main", StringComparison.Ordinal), used = Text.LastIndexOf("main", StringComparison.Ordinal);
        if (what == "declaration") window.Editor.Selections = SelectionSet.Single(used + 1);
        window.StatusText = null;
        before = on.Stand.Asked(method);
        await AskAsync();
        string Titles<T>(SearchPopup<T>? of, Func<T, string> title) where T : class => of is null ? "none" : string.Join(',', of.Rows.Select(title));
        // What came of it, and not that something was asked.
        string Came() => what switch
        {
            "find" or "highlight" => window.StatusText ?? "",
            "declaration" or "implementation" or "type" => window.Editor.Selections.Primary.Start.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "usages" => window.ShowUsagesShown is { } popup ? string.Join(',', popup.Rows.Select(one => one.Said)) : "none",
            "documentation" => window.QuickDocCard.IsOpen ? window.QuickDocCard.Text : "closed",
            "actions" => Titles(window.SearchShown as QuickFixPopup, one => one.Title),
            "refactorings" => Titles(window.RefactorPopupShown, one => one.Title),
            _ => Titles(window.SearchShown as SymbolPopup, one => one.Name),
        };
        string right = what switch
        {
            "declaration" => declared.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "implementation" or "type" => used.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "usages" => "Main.kt:4  val use = main()", "documentation" => "The start.", "actions" or "refactorings" => "Call it begin", "symbols" => "main", _ => said!,
        };
        await Wait.UntilAsync(() => Came().Contains(right, StringComparison.Ordinal), "the answer", now: () => $"{Came()} {window.StatusText}", cancel: Cancel);
        Assert.True(on.Stand.Asked(method) > before);
        Assert.DoesNotContain("No ", window.StatusText ?? "", StringComparison.Ordinal);
    }

    /// <summary>What writes: the text as it was and the reason; then the change.</summary>
    [AvaloniaTheory]
    [InlineData("rename")]
    [InlineData("reformat")]
    [InlineData("save")]
    [InlineData("optimize")]
    public async Task WhatWritesChangesNothingWithoutAnAnswer(string what)
    {
        await using Setting on = await WithoutModelAsync();
        EditorWindow window = on.Window;
        if (what == "optimize") on.Stand.Answers = Organizing(on);
        async Task WriteAsync()
        {
            if (what == "reformat") await window.ReformatAsync();
            else if (what == "save")
            {
                window.Editor.Document.Edit([new TextEdit(window.Editor.Document.Snapshot.Length, 0, "// more\n")], window.Editor.Selections, window.Editor.Selections);
                Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            }
            else if (what == "optimize") Assert.Null(window.Actions.Registry.Run(AppActions.OptimizeUsings));
            else
            {
                window.Editor.Focus();
                Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
                await Wait.UntilAsync(() => window.IsRenamingInline, "the name to be boxed", cancel: Cancel);
                window.KeyTextInput("begin");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }
        }
        var settings = window.SettingsKept.Value;
        try
        {
            if (what == "save") window.SettingsKept.Update(s => s with { ReformatOnSave = true });
            window.StatusText = null;
            await WriteAsync();
            await Wait.UntilAsync(() => window.StatusText?.Contains(NoModel, StringComparison.Ordinal) == true, "the reason", now: () => window.StatusText ?? "", cancel: Cancel);
            string kept = what == "save" ? Text + "// more\n" : Text;
            Assert.Equal((kept, kept), (window.Editor.Document.Snapshot.ToString(), await File.ReadAllTextAsync(on.Source, Cancel)));
            await TakeAsync(on, "good");
            await WriteAsync();
            string changed = what switch
            {
                "reformat" => Text.Replace("    val", "  val", StringComparison.Ordinal),
                "save" => Text.Replace("    val", "  val", StringComparison.Ordinal) + "// more\n// more\n",
                _ => Text.Replace("main", "begin", StringComparison.Ordinal),
            };
            await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString() == changed, "the change", now: () => $"{window.StatusText} {window.Editor.Document.Snapshot}", cancel: Cancel);
        }
        finally { window.SettingsKept.Update(_ => settings); }
    }

    private static Func<string, JsonElement, JsonElement?> Organizing(Setting on)
    {
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        return (method, asked) => method != "textDocument/codeAction" ? others(method, asked)
            : JsonSerializer.SerializeToElement(new[] { new { title = "Optimize imports", kind = "source.organizeImports", edit = others("textDocument/rename", asked) } });
    }

    /// <summary>What an agent asks for is an error with the reason, and no list with nothing in it; then the answer.</summary>
    [AvaloniaFact]
    public async Task AnAgentIsToldWhyThereIsNoAnswer()
    {
        // Of a server that says of problems only what it is asked, none are known unless it is.
        await using Setting on = await WithoutModelAsync(on => Diagnosing(on, () => null));
        WayfarerTools tools = new(on.Window);
        string file = on.Source;
        Dictionary<string, Func<Task<string>>> asks = new()
        {
            ["usages"] = async () => JsonSerializer.Serialize(await tools.Usages(file, 1, 6, cancel: Cancel)),
            ["definition"] = async () => Said(await tools.Definition(file, 1, 6, cancel: Cancel)),
            ["hover"] = () => tools.SymbolInfo(file, 1, 6, cancel: Cancel),
            ["symbols"] = async () => Said(await tools.FindSymbol("main", cancel: Cancel)),
            ["implementations"] = async () => Said(await tools.Hierarchy(file, 1, 6, direction: "implementations", cancel: Cancel)),
            ["actions"] = async () => string.Join(',', await tools.CodeActions(file, 1, 6, cancel: Cancel)),
            ["problems"] = async () => "main " + JsonSerializer.Serialize(await tools.Diagnostics(file, cancel: Cancel)),
            ["format"] = async () => "main " + await tools.Format(file, Cancel),
            ["apply"] = async () => "main " + await tools.ApplyCodeAction(file, 1, 6, "Call it begin", cancel: Cancel),
            ["rename"] = async () => "main " + await tools.Rename("begin", file, 1, 6, cancel: Cancel),
        };
        foreach ((string what, Func<Task<string>> ask) in asks)
        {
            Exception? refused = await Record.ExceptionAsync(ask);
            Assert.True(refused is McpException && refused.Message.Contains(NoModel, StringComparison.Ordinal), $"{what}: {refused}");
        }
        Assert.Contains(NoModel, JsonSerializer.Serialize(await tools.Diagnostics(cancel: Cancel)).Replace("\\u0027", "'", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal((Text, Text), (on.Window.Editor.Document.Snapshot.ToString(), await File.ReadAllTextAsync(file, Cancel)));
        await TakeAsync(on, "good");
        foreach (string read in new[] { "usages", "definition", "symbols", "implementations", "problems", "format" })
            Assert.Contains(read is "definition" or "symbols" or "problems" or "format" ? "main" : "Main.kt", await asks[read](), StringComparison.Ordinal);
        Assert.Contains("The start.", await asks["hover"](), StringComparison.Ordinal);
        Assert.Contains("Call it begin", await asks["actions"](), StringComparison.Ordinal);
        Assert.DoesNotContain("model", JsonSerializer.Serialize(await tools.Diagnostics(cancel: Cancel)), StringComparison.Ordinal);
        await asks["rename"]();
        Assert.Contains("fun begin()", await File.ReadAllTextAsync(file, Cancel), StringComparison.Ordinal);
    }

    /// <summary>A method of Java's that Kotlin calls too, renamed in the Java file: where the Kotlin server cannot say what its own files mean, neither file changes. Then both do.</summary>
    [AvaloniaTheory]
    [InlineData("person", false)]
    [InlineData("agent", false)]
    [InlineData("person", true)]
    [InlineData("agent", true)]
    public async Task ARenameThatKotlinSharesChangesNothingWithoutItsAnswer(string who, bool hasOlder)
    {
        await using Setting on = hasOlder ? await WithOlderModelAsync() : await WithoutModelAsync();
        EditorWindow window = on.Window;
        string java = Path.Combine(on.Root, "src", "Calls.java"), kotlin = Path.Combine(on.Root, "src", "Uses.kt");
        const string Declares = "public class Calls {\n    public static void first() { }\n}\n", Calls = "val uses = Calls.first()\n";
        await File.WriteAllTextAsync(java, Declares, Cancel);
        await File.WriteAllTextAsync(kotlin, Calls, Cancel);
        // Java's server has the uses in its own language alone.
        InMemoryLanguageTransport transport = new()
        {
            Responder = (method, _, _) => Task.FromResult<JsonElement?>(method == "textDocument/rename"
                ? JsonSerializer.SerializeToElement(new { changes = new Dictionary<string, object> { [new Uri(java).AbsoluteUri] = new[] { new { range = Range(1, 23, 28), newText = "second" } } } }) : null),
        };
        // The window lets it go as it closes.
        JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", on.Root, ready: true);
        ((Dictionary<string, JvmLanguageClient>)typeof(EditorWindow).GetField("languageClients", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!)["java"] = client;
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        on.Stand.Answers = (method, asked) => method != "textDocument/definition" ? others(method, asked) : JsonSerializer.SerializeToElement(new[] { new { uri = new Uri(java).AbsoluteUri, range = Range(1, 23, 28) } });
        WayfarerTools tools = new(window);
        async Task<string?> RenameAsync()
        {
            if (who == "agent") return (await Record.ExceptionAsync(() => tools.Rename("second", java, 2, 25, cancel: Cancel)))?.Message;
            window.OpenSource(java);
            window.Editor.Selections = SelectionSet.Single(Declares.IndexOf("first", StringComparison.Ordinal) + 1);
            window.StatusText = null;
            window.Editor.Focus();
            Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
            await Wait.UntilAsync(() => window.IsRenamingInline, "the name to be boxed", cancel: Cancel);
            window.KeyTextInput("second");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Wait.UntilAsync(() => window.StatusText is { Length: > 0 } words && !words.StartsWith("Renaming ", StringComparison.Ordinal), "the rename to end", now: () => window.StatusText ?? "", cancel: Cancel);
            return window.StatusText;
        }
        int Asked() => transport.Sent.Count(sent => sent.TryGetProperty("method", out JsonElement method) && method.GetString() == "textDocument/rename");
        Assert.Contains(hasOlder ? Older : NoModel, await RenameAsync(), StringComparison.Ordinal);
        Assert.Equal((1, Declares, Calls), (Asked(), await File.ReadAllTextAsync(java, Cancel), await File.ReadAllTextAsync(kotlin, Cancel)));
        await TakeAsync(on, "better");
        string? said = await RenameAsync();
        await Wait.UntilAsync(() => File.ReadAllText(kotlin) != Calls, "the Kotlin file to be changed", now: () => $"{said} {window.StatusText}", cancel: Cancel);
        Assert.Equal((Declares.Replace("first", "second", StringComparison.Ordinal), Calls.Replace("first", "second", StringComparison.Ordinal)), (await File.ReadAllTextAsync(java, Cancel), await File.ReadAllTextAsync(kotlin, Cancel)));
    }

    /// <summary>A refactoring an agent asks for: an error with the reason, whether it is to be listed or done, and the file as it was; then the change.</summary>
    [AvaloniaFact]
    public async Task ARefactoringOfAnAgentsChangesNothingWithoutAnAnswer()
    {
        await using Setting on = await WithoutModelAsync();
        WayfarerTools tools = new(on.Window);
        string file = on.Source;
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        on.Stand.Answers = (method, asked) => method != "textDocument/codeAction" ? others(method, asked)
            : JsonSerializer.SerializeToElement(new[] { new { title = "Extract function", kind = "refactor.extract.function", edit = others("textDocument/rename", asked) } });
        Task<RefactorAnswer> RefactorAsync(bool describe) => tools.Refactor("extract_method", file, 2, 5, 2, 14, describe: describe, cancel: Cancel);
        foreach (bool describe in new[] { true, false })
        {
            Exception? refused = await Record.ExceptionAsync(() => RefactorAsync(describe));
            Assert.True(refused is McpException && refused.Message.Contains(NoModel, StringComparison.Ordinal), $"{describe}: {refused}");
        }
        Assert.Equal((0, Text, Text), (on.Stand.Asked("textDocument/codeAction"), on.Window.Editor.Document.Snapshot.ToString(), await File.ReadAllTextAsync(file, Cancel)));
        await TakeAsync(on, "good");
        Assert.Contains("Extract function [refactor.extract.function]", (await RefactorAsync(describe: true)).Available);
        Assert.Equal(Text, await File.ReadAllTextAsync(file, Cancel));
        await RefactorAsync(describe: false);
        Assert.Equal(Text.Replace("main", "begin", StringComparison.Ordinal), await File.ReadAllTextAsync(file, Cancel));
    }

    /// <summary>A server that has just read a model finds nothing yet: asked again until it has had the time for it, and believed after that.</summary>
    [AvaloniaFact]
    public async Task NothingFoundRightAfterAModelIsAskedAgain()
    {
        await using Setting on = new();
        (on.Stand.Settling, int nothing) = (TimeSpan.FromSeconds(20), 2);
        on.Stand.Capabilities = new { definitionProvider = true, diagnosticProvider = new { } };
        string uri = new Uri(on.Source).AbsoluteUri;
        on.Stand.Answers = (method, _) => method switch
        {
            "textDocument/definition" => JsonSerializer.SerializeToElement(nothing-- > 0 ? Array.Empty<object>() : [new { uri, range = Range(0, 4, 8) }]),
            _ => null,
        };
        await on.OpenAsync("good");
        JvmLanguageClient client = await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        int before = on.Stand.Asked("textDocument/definition");
        Assert.Single(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel).WaitAsync(TimeSpan.FromSeconds(15), Cancel));
        Assert.Equal(3, on.Stand.Asked("textDocument/definition") - before);
    }

    [AvaloniaFact]
    public async Task NothingFoundLaterIsTheAnswer()
    {
        await using Setting on = new();
        on.Stand.Answers = (method, _) => method == "textDocument/definition" ? JsonSerializer.SerializeToElement(Array.Empty<object>()) : null;
        await on.OpenAsync("good");
        JvmLanguageClient client = await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        int before = on.Stand.Asked("textDocument/definition");
        Assert.Empty(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        Assert.Equal(1, on.Stand.Asked("textDocument/definition") - before);
    }

    private static string Said(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    /// <summary>What is asked in the background keeps what it shows, and is asked again with the next model, with no key pressed.</summary>
    [AvaloniaFact]
    public async Task WhatIsShownStaysAndIsAskedAgainWithTheNextModel()
    {
        await using Setting on = await WithoutModelAsync();
        int Folds() => on.Window.Editor.FoldRegions.Count;
        Assert.Equal(0, Folds());
        await on.ImportAsync("good");
        await Wait.UntilAsync(() => Folds() == 1, "the folds to come with the model", cancel: Cancel);
        on.Stand.Refuses = _ => true;
        await on.ImportAsync("worse");
        await Wait.UntilAsync(() => on.State == "Kotlin · No model", "the server to have none", now: () => on.State ?? "", cancel: Cancel);
        Assert.Equal(1, Folds());
        int before = on.Stand.Asked("textDocument/foldingRange");
        on.Stand.Refuses = _ => false;
        await on.ImportAsync("better");
        await Wait.UntilAsync(() => on.Stand.Asked("textDocument/foldingRange") > before, "the folds to be asked for again", cancel: Cancel);
        Assert.Equal(1, Folds());
    }
}
