using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ModelContextProtocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Kotlin server said by one model is neither shown nor done under another, and nothing is changed by an older one.</summary>
public sealed partial class KotlinCutoverTests
{
    private const string Older = "The Kotlin language server answers by an older model of the project", ReadAgain = "The project was read again since";

    /// <summary>A window whose Kotlin server has the good model again, as it refused the next.</summary>
    private static async Task<Setting> WithOlderModelAsync()
    {
        Setting on = await WithoutModelAsync();
        await TakeAsync(on, "good");
        await BeOlderAsync(on);
        return on;
    }

    private static async Task BeOlderAsync(Setting on)
    {
        await on.ImportAsync("bad");
        await Wait.UntilAsync(() => on.State == "Kotlin · Out of date", "the good model to be given back", now: () => on.State ?? "", cancel: Cancel);
        // That is said from when the next is refused: the server has read the good one again only once nothing goes on.
        await on.HasAsync("good", "the server to have the good model again");
    }

    private static void Diagnosing(Setting on, Func<string?> message)
    {
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        on.Stand.Capabilities = new
        {
            definitionProvider = true, referencesProvider = true, implementationProvider = true, hoverProvider = true, renameProvider = true, documentFormattingProvider = true,
            workspaceSymbolProvider = true, codeActionProvider = true, documentSymbolProvider = true, diagnosticProvider = new { },
        };
        on.Stand.Answers = (method, asked) => method != "textDocument/diagnostic" ? others(method, asked) : Report(message());
    }

    private static JsonElement Report(string? message) => JsonSerializer.SerializeToElement(new { kind = "full", items = Problems(message) });

    private static object[] Problems(string? message) => message is null ? [] : [new { range = Range(1, 8, 9), severity = 1, message }];

    [AvaloniaTheory]
    [InlineData("rename")]
    [InlineData("optimize")]
    [InlineData("actions")]
    [InlineData("agent's rename")]
    [InlineData("agent's action")]
    public async Task ByAnOlderModelNothingIsChanged(string what)
    {
        await using Setting on = await WithOlderModelAsync();
        EditorWindow window = on.Window;
        if (what == "optimize") on.Stand.Answers = Organizing(on);
        WayfarerTools tools = new(window);
        async Task<string?> DoAsync()
        {
            window.StatusText = null;
            if (what == "agent's rename") return (await Record.ExceptionAsync(() => tools.Rename("begin", on.Source, 1, 6, cancel: Cancel)))?.Message;
            if (what == "agent's action") return (await Record.ExceptionAsync(() => tools.ApplyCodeAction(on.Source, 1, 6, "Call it begin", cancel: Cancel)))?.Message;
            if (what == "optimize") Assert.Null(window.Actions.Registry.Run(AppActions.OptimizeUsings));
            else if (what == "actions") await window.ShowQuickFixesAsync();
            else
            {
                window.Editor.Focus();
                Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
                await Wait.UntilAsync(() => window.IsRenamingInline, "the name to be boxed", cancel: Cancel);
                window.KeyTextInput("begin");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }
            await Wait.UntilAsync(() => window.StatusText is { Length: > 0 } || window.SearchShown is QuickFixPopup || window.Editor.Document.Snapshot.ToString() != Text, "something to come of it", cancel: Cancel);
            return window.StatusText;
        }
        string method = what.Contains("rename", StringComparison.Ordinal) ? "textDocument/rename" : "textDocument/codeAction";
        int before = on.Stand.Asked(method);
        string? said = await DoAsync();
        Assert.Contains(Older, said, StringComparison.Ordinal);
        Assert.Contains("could not read the project's model", said, StringComparison.Ordinal);
        Assert.Equal((before, Text, Text), (on.Stand.Asked(method), window.Editor.Document.Snapshot.ToString(), await File.ReadAllTextAsync(on.Source, Cancel)));
        // Navigation goes on by the older one, which the status bar says.
        Assert.Single(await window.LanguageSession.Running("kotlin")!.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        await TakeAsync(on, "better");
        await DoAsync();
        if (what == "actions") Assert.IsType<QuickFixPopup>(window.SearchShown);
        else await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString() == Text.Replace("main", "begin", StringComparison.Ordinal), "the change", now: () => $"{window.StatusText} {window.Editor.Document.Snapshot}", cancel: Cancel);
    }

    /// <summary>A fix with its edit in it, one whose edit is asked for as it is chosen, and one that is a command: offered under one model, chosen under the next.</summary>
    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("unresolved")]
    [InlineData("command")]
    public async Task AFixOfAnotherModelChangesNothing(string kind)
    {
        await using Setting on = await WithoutModelAsync();
        EditorWindow window = on.Window;
        JsonElement edit = on.Stand.Answers("textDocument/rename", default)!.Value;
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        on.Stand.Answers = (method, asked) => method switch
        {
            "textDocument/codeAction" => JsonSerializer.SerializeToElement(new object[]
            {
                kind == "edit" ? new { title = "Begin", kind = "refactor.rewrite", edit } : kind == "command" ? new { title = "Begin", kind = "refactor.rewrite", command = new { title = "Begin", command = "begin" } }
                    : new { title = "Begin", kind = "refactor.rewrite", data = 1 },
            }),
            "codeAction/resolve" => JsonSerializer.SerializeToElement(new { title = "Begin", kind = "refactor.rewrite", edit }),
            "workspace/executeCommand" => edit,
            _ => others(method, asked),
        };
        await TakeAsync(on, "good");
        async Task<QuickFix> OfferedAsync() => Assert.Single(await window.QuickFixesAsync(on.Source, window.Editor.Document, new TextRange(5, 0), [], startServer: true, Cancel));
        QuickFix old = await OfferedAsync();
        await TakeAsync(on, "better");
        Assert.False(await window.ApplyQuickFixAsync(old));
        Assert.Contains(ReadAgain, window.StatusText, StringComparison.Ordinal);
        Assert.Equal((0, 0, Text), (on.Stand.Asked("codeAction/resolve"), on.Stand.Asked("workspace/executeCommand"), window.Editor.Document.Snapshot.ToString()));
        Assert.True(await window.ApplyQuickFixAsync(await OfferedAsync()), window.StatusText);
        Assert.Equal(Text.Replace("main", "begin", StringComparison.Ordinal), window.Editor.Document.Snapshot.ToString());
    }

    /// <summary>A suggestion taken once the server has another model: its own text goes in and nothing else of it, or, where a command puts it in, nothing at all.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASuggestionOfAnotherModelRunsNoCommand(bool isByCommand)
    {
        await using Setting on = await WithoutModelAsync(on =>
        {
            on.Stand.Capabilities = new { completionProvider = new { }, executeCommandProvider = new { commands = new[] { "insert" } } };
            Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
            object import = new { range = Range(0, 0, 0), newText = "import a.mainly\n" };
            on.Stand.Answers = (method, asked) => method != "textDocument/completion" ? others(method, asked)
                : JsonSerializer.SerializeToElement(new object[]
                {
                    isByCommand ? new { label = "mainly", textEdit = new { range = Range(3, 10, 14), newText = "main" }, command = new { title = "", command = "insert" } }
                        : new { label = "mainly", textEdit = new { range = Range(3, 10, 14), newText = "mainly" }, additionalTextEdits = new[] { import } },
                });
        });
        EditorWindow window = on.Window;
        on.Stand.Refuses = _ => false;
        await TakeAsync(on, "good");
        async Task ChooseAsync(string? next)
        {
            window.Editor.Focus();
            window.Editor.Selections = SelectionSet.Single(window.Editor.Document.Snapshot.ToString().LastIndexOf("main", StringComparison.Ordinal) + 4);
            Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
            await Wait.UntilAsync(() => window.Completion.Selected?.Label == "mainly", "the suggestion", now: () => window.StatusText ?? "", cancel: Cancel);
            if (next is not null)
            {
                await on.ImportAsync(next);
                await on.HasAsync(next, "the next model");
            }
            Assert.True(window.Completion.IsOpen);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
        string own = Text.Replace("use = main()", "use = mainly()", StringComparison.Ordinal);
        window.StatusText = null;
        await ChooseAsync("better");
        await Wait.UntilAsync(() => window.StatusText?.Contains(ReadAgain, StringComparison.Ordinal) == true, "the reason", now: () => window.StatusText ?? "", cancel: Cancel);
        Assert.Equal((isByCommand ? Text : own, 0), (window.Editor.Document.Snapshot.ToString(), on.Stand.Asked("workspace/executeCommand")));
        window.Editor.Document.SetText(Text, SelectionSet.Single(0));
        await ChooseAsync(null);
        await Wait.UntilAsync(() => isByCommand ? on.Stand.Asked("workspace/executeCommand") == 1 : window.Editor.Document.Snapshot.ToString() == "import a.mainly\n" + own, "all of it", now: () => window.Editor.Document.Snapshot.ToString(), cancel: Cancel);
    }

    /// <summary>An agent's question for a file's problems: an answer the server gave of this model and text, or an error.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAgentHearsOfNoProblemsOnlyWhereThereAreNone(bool isOpen)
    {
        string? problem = null;
        bool isKnown = true;
        await using Setting on = await WithoutModelAsync(on => Diagnosing(on, () => isKnown ? problem : throw new InvalidOperationException("busy")));
        await TakeAsync(on, "good");
        string file = on.Source;
        if (!isOpen) await File.WriteAllTextAsync(file = Path.Combine(on.Root, "src", "Other.kt"), Text, Cancel);
        WayfarerTools tools = new(on.Window);
        async Task<string> AskedAsync() => JsonSerializer.Serialize(await tools.Diagnostics(file, cancel: Cancel));
        Assert.Equal("[]", await AskedAsync());
        problem = "It is wrong.";
        Assert.Contains(problem, await AskedAsync(), StringComparison.Ordinal);
        isKnown = false;
        Assert.IsType<McpException>(await Record.ExceptionAsync(AskedAsync));
        (isKnown, problem) = (true, null);
        Assert.Equal("[]", await AskedAsync());
        await BeOlderAsync(on);
        Exception? refused = await Record.ExceptionAsync(AskedAsync);
        Assert.True(refused is McpException && refused.Message.Contains(Older, StringComparison.Ordinal), $"{refused}");
    }

    /// <summary>A folder's problems without those of Kotlin files that an older model gave, with a word of it; then all.</summary>
    [AvaloniaFact]
    public async Task AFoldersProblemsLeaveOutWhatAnOlderModelGave()
    {
        await using Setting on = await WithoutModelAsync(on => Diagnosing(on, () => "It is wrong."));
        await TakeAsync(on, "good");
        WayfarerTools tools = new(on.Window);
        async Task<string> FolderAsync() => JsonSerializer.Serialize(await tools.Diagnostics(cancel: Cancel));
        async Task AskAsync() => await on.Window.LanguageSession.Running("kotlin")!.PullDiagnosticsAsync(on.Source, Cancel);
        string java = Path.Combine(on.Root, "src", "J.java");
        on.Window.ApplyDiagnostics(java, [new JvmDiagnostic(PathNames.Canonical(java), 0, 0, 0, 1, JvmDiagnosticSeverity.Error, "Java's own.")]);
        await AskAsync();
        await tools.Diagnostics(on.Source, cancel: Cancel);
        Assert.Contains("It is wrong.", await FolderAsync(), StringComparison.Ordinal);
        await BeOlderAsync(on);
        string left = await FolderAsync();
        Assert.Contains("Java\\u0027s own.", left, StringComparison.Ordinal);
        Assert.Contains("Problems of Kotlin files are not in this list", left, StringComparison.Ordinal);
        Assert.DoesNotContain("It is wrong.", left, StringComparison.Ordinal);
    }

    /// <summary>What is published of a file that no request confirms is not shown over what is known; what one confirms is, and what it says then.</summary>
    [AvaloniaFact]
    public async Task WhatIsPublishedIsShownOnceItIsConfirmed()
    {
        string? problem = "It is so.";
        bool isKnown = true;
        int asked = 0;
        await using Setting on = await WithoutModelAsync(on => Diagnosing(on, () => { asked++; return isKnown ? problem : throw new InvalidOperationException("busy"); }));
        await TakeAsync(on, "good");
        string closed = PathNames.Canonical(Path.Combine(on.Root, "src", "Other.kt"));
        await File.WriteAllTextAsync(closed, Text, Cancel);
        void Publish(string message) => on.Stand.Server(on.Stand.Count - 1).RaiseNotification("textDocument/publishDiagnostics", new { uri = new Uri(closed).AbsoluteUri, diagnostics = Problems(message) });
        string Shown() => string.Join(',', on.Window.AgentDiagnosticsFor(closed).Select(one => one.Message));
        Publish("It was so.");
        await Wait.UntilAsync(() => Shown().Length > 0, "what is so", cancel: Cancel);
        Assert.Equal("It is so.", Shown());
        (isKnown, asked) = (false, 0);
        Publish("It was so.");
        await Wait.UntilAsync(() => asked >= 2, "the server to be asked again", cancel: Cancel);
        Assert.Equal("It is so.", Shown());
        (isKnown, problem) = (true, "It is otherwise.");
        Publish("It was so.");
        await Wait.UntilAsync(() => Shown() == "It is otherwise.", "what is so now", now: Shown, cancel: Cancel);
    }

    /// <summary>From the moment a model is accepted no answer of the one before is given, though nobody gave the server the new one: whoever asks waits for that.</summary>
    [AvaloniaFact]
    public async Task OnceAModelIsAcceptedNoAnswerOfTheOneBeforeIsGiven()
    {
        await using Setting on = await WithoutModelAsync();
        await TakeAsync(on, "good");
        JvmLanguageClient client = on.Window.LanguageSession.Running("kotlin")!;
        Func<string, JsonElement, JsonElement?> others = on.Stand.Answers;
        List<string?> askedOf = [];
        bool isAccepted = false;
        on.Stand.Answers = (method, asked) =>
        {
            if (method == "textDocument/definition")
            {
                askedOf.Add(on.Stand.Has);
                // Accepted while the answer is on its way, and no word of it is out.
                if (!isAccepted)
                {
                    isAccepted = true;
                    on.Models.Answers.Libraries = ["better"];
                    WorkspaceImportSession imports = on.Window.Session!.Imports;
                    Task.Run(() => imports.RefreshAsync(on.Root, Cancel), Cancel).Wait(TimeSpan.FromSeconds(20), Cancel);
                }
            }
            return others(method, asked);
        };
        Assert.Single(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel));
        Assert.Equal(["good", "better"], askedOf);
        // Given once: whoever comes to give it has it.
        int given = on.Stand.Asked("intellij/reloadWorkspace");
        Assert.False(await on.Window.LanguageSession.ReloadKotlinAsync(client, on.Window.Session!.Snapshot!, Cancel));
        Assert.Equal((given, false), (on.Stand.Asked("intellij/reloadWorkspace"), on.Window.LanguageSession.KotlinState!.IsStale));
        // With nothing read anew nothing is given, asked again or waited for.
        Assert.Single(await client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        Assert.Equal((given, 3), (on.Stand.Asked("intellij/reloadWorkspace"), askedOf.Count));
    }

    /// <summary>Trust taken back ends the server and its file before the window has heard of it, and what waits for an answer.</summary>
    [AvaloniaFact]
    public async Task TrustTakenBackEndsTheServerAndItsFileAtOnce()
    {
        await using Setting on = await WithoutModelAsync();
        await TakeAsync(on, "good");
        JvmLanguageClient client = on.Window.LanguageSession.Running("kotlin")!;
        string file = Path.Combine(KotlinStandIn.FolderIn(on.Stand.Options(0)[0])!, "workspace.json");
        Assert.Equal((false, true), (client.HasExited, File.Exists(file)));
        int before = on.Stand.Asked("textDocument/definition");
        WorkspaceTrust.TakeBack(on.Root);
        // The window's thread, which is this one, has done nothing since.
        Assert.True(client.HasExited);
        KotlinModelState state = on.Window.LanguageSession.KotlinState!;
        Assert.Equal((0L, true, "The project is not trusted."), (state.InForce, state.NeedsRestart, state.Reason));
        await Assert.ThrowsAnyAsync<Exception>(() => client.DefinitionLocationsAsync(on.Source, 0, 5, Cancel));
        Assert.Equal(before, on.Stand.Asked("textDocument/definition"));
        await Wait.UntilAsync(() => !File.Exists(file), "the file to go", cancel: Cancel);
    }

    /// <summary>Trust taken back once the server is reached: it is told nothing.</summary>
    [AvaloniaFact]
    public async Task AServerIsNotToldOfAFolderThatIsNotTrustedAnyMore()
    {
        await using Setting on = new();
        on.Stand.Connecting = _ => WorkspaceTrust.TakeBack(on.Root);
        await on.OpenAsync("good");
        await Assert.ThrowsAnyAsync<Exception>(on.AskAsync);
        Assert.Equal((1, 0), (on.Stand.Count, on.Stand.Options(0).Length));
    }
}
