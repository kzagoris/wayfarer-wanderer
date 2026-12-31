using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a language server answers of a file in a linked build, and what a console or an agent names in one: taken by the model of that build, whether or not the opened
/// folder has one of its own.</summary>
public sealed partial class LinkedWindowTests
{
    private const string Frame = "\tat example.Main.main(Main.java:4)";

    private string Only(string folder) => In(folder, "core", "src", "main", "java", "example", $"Only{(folder == "." ? Path.GetFileName(root) : folder)}.java");

    /// <summary>A server's edit that puts a word before the third line of each file.</summary>
    private static string Edits(params string[] files) => JsonSerializer.Serialize(new { changes = files.ToDictionary(file => new Uri(file).AbsoluteUri, _ => new[] { Insert(2, 0, "/**/") }) });

    private static object Insert(int line, int character, string newText) => new { range = new { start = new { line, character }, end = new { line, character } }, newText };

    private static JsonElement Symbols(string name, params string[] files) => JsonSerializer.SerializeToElement(files.Select(file => new
    {
        name, kind = 5, containerName = "example",
        location = new { uri = new Uri(file).AbsoluteUri, range = new { start = new { line = 2, character = 13 }, end = new { line = 2, character = 17 } } },
    }));

    /// <summary>Reads one build again to the end, to another model than it had.</summary>
    private async Task ReadAgainAsync(string folder)
    {
        WorkspaceSnapshot? Now() => folder == "." ? Session.Snapshot : Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder))).Snapshot;
        WorkspaceSnapshot? before = Now();
        models.Edit(In(folder));
        if (folder == ".") await Session.ImportOwnAsync(Cancel);
        else await Session.Linked.ReloadAsync(Owner(folder), Cancel);
        await Wait.UntilAsync(() => Now() is { } now && !ReferenceEquals(now, before), folder + " to be read again");
    }

    /// <summary>The edit a suggestion's command asks for is applied to a file of a link, and to one of the opened folder's own build.</summary>
    [AvaloniaTheory]
    [InlineData(false, "server")]
    [InlineData(true, "server")]
    [InlineData(true, ".")]
    public Task ASuggestionsCommandEditsAFileOfItsBuild(bool own, string folder) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string file = Main(folder);
        InMemoryLanguageTransport transport = null!;
        bool? applied = null;
        transport = TestLanguageSession.Install(Window, root, commands: ["finish"], responder: async (method, _, _) =>
        {
            if (method == "textDocument/completion") return TestLanguageSession.Json("""[{ "label": "Greeting", "insertText": "Gree", "command": { "title": "", "command": "finish", "arguments": [] } }]""");
            if (method != "workspace/executeCommand") return null;
            transport.Raise(JsonSerializer.SerializeToElement(new
            {
                jsonrpc = "2.0", id = 99, method = "workspace/applyEdit",
                @params = new { edit = new { changes = new Dictionary<string, object[]> { [new Uri(file).AbsoluteUri] = [Insert(4, 8, "ting")] } } },
            }));
            await Wait.UntilAsync(() => (applied = transport.Sent.Where(sent => sent.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 99
                && sent.TryGetProperty("result", out _)).Select(sent => (bool?)sent.GetProperty("result").GetProperty("applied").GetBoolean()).FirstOrDefault()) is not null, "the edit to be answered");
            return null;
        });
        Window.OpenSource(file);
        Window.Editor.GoTo(new TextPosition(4, 4));
        Window.Editor.Focus();
        Window.KeyTextInput("Gree");
        Window.Actions.TryExecute(EditorWindow.CompleteAction);
        await Wait.UntilAsync(() => Window.Completion.IsOpen, "the suggestion");
        Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Wait.UntilAsync(() => applied is not null, "the command to have asked");
        Assert.True(applied);
        Assert.StartsWith("    Greeting", Window.Editor.Document.Snapshot.GetLineText(4), StringComparison.Ordinal);
    });

    /// <summary>A fix of several files is refused once the build of its file was read again, at the preview or before it, and is not for another build's sake.</summary>
    [AvaloniaTheory]
    [InlineData(false, "server", "server", true)]
    [InlineData(false, "server", "desktop", false)]
    [InlineData(true, "server", "server", true)]
    [InlineData(true, "server", ".", false)]
    [InlineData(true, ".", ".", true)]
    [InlineData(true, ".", "server", false)]
    public Task AFixIsOfTheModelOfItsFilesBuild(bool own, string of, string again, bool isRefused) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string file = Main(of), other = Only(of);
        TestLanguageSession.Install(Window, root, responder: TestLanguageSession.For("textDocument/codeAction",
            _ => TestLanguageSession.Json($$"""[{ "title": "Mark both", "kind": "quickfix", "edit": {{Edits(file, other)}} }]""")));
        Window.OpenSource(file);
        async Task<QuickFix> OfferedAsync() => Assert.Single(await Window.QuickFixesAsync(file, Window.Editor.Document, new TextRange(0, 0), [], startServer: true, Cancel));
        void Told(bool applied)
        {
            Assert.True(applied != isRefused, Window.StatusText);
            if (isRefused) Assert.Contains("was read again meanwhile", Window.StatusText, StringComparison.Ordinal);
            Assert.Equal(!isRefused, File.ReadAllText(other).Contains("/**/", StringComparison.Ordinal));
        }

        // As it is looked at.
        Window.PreviewWorkspaceEdit = async _ => { await ReadAgainAsync(again); return true; };
        Told(await Window.ApplyQuickFixAsync(await OfferedAsync()));
        if (!isRefused) return;
        // Between the offer and the choice.
        int asked = 0;
        Window.PreviewWorkspaceEdit = _ => { asked++; return Task.FromResult(true); };
        QuickFix offered = await OfferedAsync();
        await ReadAgainAsync(again);
        Told(await Window.ApplyQuickFixAsync(offered));
        Assert.Equal(0, asked);
        Assert.True(await Window.ApplyQuickFixAsync(await OfferedAsync()), Window.StatusText);
        Assert.Contains("/**/", File.ReadAllText(other), StringComparison.Ordinal);
    });

    /// <summary>So is a refactoring, and a rename, whose server answers while its file's build is read again.</summary>
    [AvaloniaTheory]
    [InlineData(false, "server", "server", true)]
    [InlineData(false, "server", "desktop", false)]
    [InlineData(true, "server", "server", true)]
    [InlineData(true, "server", ".", false)]
    [InlineData(true, ".", ".", true)]
    public Task ARefactoringIsOfTheModelOfItsFilesBuild(bool own, string of, string again, bool isRefused) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string file = Main(of), other = Only(of), before = File.ReadAllText(other);
        bool renames = false;
        TestLanguageSession.Install(Window, root, responder: async (method, _, _) =>
        {
            if (method == "textDocument/codeAction") return TestLanguageSession.Json($$"""[{ "title": "Inline", "kind": "refactor.inline", "edit": {{Edits(file, other)}} }]""");
            if (method != "textDocument/rename") return null;
            renames = true;
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ReadAgainAsync(again));
            return TestLanguageSession.Json(Edits(file, other));
        });
        Window.OpenSource(file);
        Window.Editor.Focus();
        Window.Editor.GoTo(new TextPosition(2, 14));
        int looked = 0;
        // What was said, as it is said: that the opened folder was imported may be said right after, over it.
        List<string?> said = [];
        TextBlock line = Window.GetVisualDescendants().OfType<Button>().Select(button => button.Content).OfType<DockPanel>().SelectMany(panel => panel.Children).OfType<TextBlock>().Single(text => text.Text == Window.StatusText);
        line.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) said.Add(line.Text); };
        Window.PreviewWorkspaceEdit = async _ => { await ReadAgainAsync(again); looked++; return true; };
        Assert.True(Window.Actions.TryExecute(AppActions.Inline));
        await Wait.UntilAsync(() => looked == 1, "the refactoring to be looked at", () => $"{Window.StatusText}");
        if (isRefused) await Wait.UntilAsync(() => said.Any(words => words?.Contains("was not applied", StringComparison.Ordinal) == true), "the refactoring to be refused", () => string.Join('\n', said));
        else await Wait.UntilAsync(() => File.ReadAllText(other) != before, "the refactoring to be applied", () => $"{Window.StatusText}");
        Assert.Equal(isRefused, File.ReadAllText(other) == before);

        // The rename is of saved files alone.
        Window.Actions.TryExecute(AppActions.SaveAll);
        before = File.ReadAllText(other);
        Window.Editor.GoTo(new TextPosition(2, Window.Editor.Document.Snapshot.GetLineText(2).IndexOf("Main", StringComparison.Ordinal)));
        Assert.True(Window.Actions.TryExecute(EditorWindow.RenameAction));
        await Wait.UntilAsync(() => Window.IsRenamingInline, "the rename to begin", () => $"{Window.StatusText}");
        Window.KeyTextInput("Other");
        Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        if (isRefused) await Wait.UntilAsync(() => Window.BuildTool.Output.Any(line => line.Contains("The workspace changed", StringComparison.Ordinal)), "the rename to be refused", () => $"{Window.StatusText}");
        else await Wait.UntilAsync(() => File.ReadAllText(other) != before, "the rename to be applied", () => string.Join('\n', Window.BuildTool.Output));
        Assert.True(renames);
        Assert.Equal(isRefused, File.ReadAllText(other) == before);
    });

    /// <summary>Refresh Problems puts away those of a Kotlin file that its own build leaves out now, and keeps those of one that its build has.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ProblemsOfAFileItsBuildLeavesOutGo(bool own) => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => made with
        {
            Modules = [HandModels.Module("core", Path.Combine(folder, "core"),
                [HandModels.Set("core", "main", false, new JvmSourceRoot(Path.Combine(folder, "core", "src", "main", "kotlin"), JvmSourceKind.MainKotlin))], _ => new() { Excludes = ["gen/**"] })],
        };
        await OpenAsync(own, "desktop", "server");
        string[] folders = own ? [".", "desktop", "server"] : ["desktop", "server"];
        TestLanguageSession.Install(Window, root, "kotlin", (method, _, _) => Task.FromResult<JsonElement?>(method != "textDocument/diagnostic" ? null
            : TestLanguageSession.Json("""{ "kind": "full", "items": [{ "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 3 } }, "severity": 1, "message": "still" }] }""")), hasDocumentDiagnostics: true);
        foreach (string folder in folders)
        {
            foreach (string file in new[] { Put("fun a() = 1\n", folder, "core", "src", "main", "kotlin", "gen", "Made.kt"), Put("fun b() = 1\n", folder, "core", "src", "main", "kotlin", "Kept.kt") })
                Window.ApplyDiagnostics(file, [new JvmDiagnostic(file, 0, 0, 0, 3, JvmDiagnosticSeverity.Error, "old", "E")]);
        }
        await Window.RefreshProblemsAsync();
        Assert.Equal(folders.Select(folder => (In(folder, "core", "src", "main", "kotlin", "Kept.kt"), "still")).Order(),
            Window.ProblemsTool.Items.Select(item => (item.Path, item.Message)).Order());
    });

    private async Task<object> TargetAsync(ConsoleLinks links, string line)
    {
        await Wait.UntilAsync(() => links.In(line.AsSpan()).Count == 1, "a link in " + line);
        return links.In(line.AsSpan())[0].Target;
    }

    /// <summary>A class that several builds have is the one of the build whose program wrote it, or whose folder the terminal is in; where nothing tells, each is listed and none opened.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFrameIsOfTheBuildThatWroteIt(bool own) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string[] folders = own ? [".", "desktop", "server"] : ["desktop", "server"];
        ConsoleLinks run = Window.RunTool.Console.Links!;
        // Nothing was worked on: one that a single build has is opened, one of several is not.
        Window.OpenConsoleLink(await TargetAsync(run, "\tat example.Onlyserver.main(Onlyserver.java:4)"));
        Assert.Equal(Only("server"), Window.SourcePath);
        Window.OpenConsoleLink(await TargetAsync(run, Frame));
        await Wait.UntilAsync(() => Window.StatusText?.Contains($"{folders.Length} builds have", StringComparison.Ordinal) == true, "to be told that several have it", () => $"{Window.StatusText} {Window.SourcePath}");
        Assert.Equal(Only("server"), Window.SourcePath);
        Assert.Equal(folders.Select(Main).Order(), Window.FindTool.Matches.Select(match => match.Path).Order());

        // What a build's program wrote stays that build's, whatever is worked on after it.
        Window.OpenSource(Main("server"));
        Take(EditorActions.Run);
        await RanAsync("server", 1);
        Assert.Equal(Main("server"), Assert.IsType<FileLink>(await TargetAsync(run, Frame)).Path);
        await using (McpClient agent = await AgentAsync()) await ToldAsync(agent, McpTools.Build, ("module", "core (desktop)"));
        Assert.True(SelectionOwners.Same(Session.WorkedOn, Owner("desktop")));
        Assert.Equal(Main("server"), Assert.IsType<FileLink>(await TargetAsync(run, Frame)).Path);

        // A terminal's is of the folder it is in.
        Window.ToolDock.Show(ToolWindowIds.Terminal);
        Window.UpdateLayout();
        await Wait.UntilAsync(() => Window.TerminalPanel.Active?.Screen.AtOwnPrompt == true, "a terminal whose shell has said its folder");
        foreach (string folder in new[] { "server", "desktop", "server" })
        {
            Window.TerminalPanel.Active!.Screen.Feed($"\x1b]7;{new Uri(In(folder)).AbsoluteUri}\x07");
            // The view's own look, which hears of the shell's folder.
            await Wait.UntilAsync(() => Window.TerminalPanel.View.Links!(Frame.AsSpan()).Count == 1, "a link in the terminal of " + folder);
            Assert.Equal(Main(folder), Assert.IsType<FileLink>(Window.TerminalPanel.View.Links!(Frame.AsSpan())[0].Target).Path);
        }
    });

    /// <summary>So is a class that only a language server knows the file of.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFrameThatAServerFindsIsOfTheBuildThatWroteIt(bool own) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string[] folders = own ? [".", "desktop", "server"] : ["desktop", "server"];
        string[] files = [.. folders.Select(folder => Put("package example;\n\nclass Odd {\n}\n", folder, "core", "src", "main", "java", "elsewhere", "Odd.java"))];
        TestLanguageSession.Install(Window, root, responder: TestLanguageSession.For("workspace/symbol", _ => Symbols("Odd", files)));
        const string odd = "\tat example.Odd.main(Odd.java:3)";
        ConsoleLinks run = Window.RunTool.Console.Links!;
        Window.OpenConsoleLink(await TargetAsync(run, odd));
        await Wait.UntilAsync(() => Window.StatusText?.Contains($"{folders.Length} builds have", StringComparison.Ordinal) == true, "to be told that several have it", () => $"{Window.StatusText} {Window.SourcePath}");
        Assert.Equal(files.Order(), Window.FindTool.Matches.Select(match => match.Path).Order());
        Window.OpenSource(Main("server"));
        Take(EditorActions.Run);
        await RanAsync("server", 1);
        FileLink told = Assert.IsType<FileLink>(await TargetAsync(run, odd));
        Assert.Equal((files[^1], 2), (told.Path, told.Position.Line));
    });

    /// <summary>A related symbol is where the server that was asked of the link's file says it is.</summary>
    [AvaloniaFact]
    public Task ARelatedSymbolIsOfTheFilesOwnBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "desktop", "server");
        TestLanguageSession.Install(Window, root, responder: (method, request, _) => Task.FromResult<JsonElement?>(method != "textDocument/typeDefinition" ? null
            : TestLanguageSession.Locations((new Uri(request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath.Replace("Main.java", "MainOf.java", StringComparison.Ordinal), 2, 6, 2, 12))));
        foreach (string folder in new[] { "server", ".", "desktop" })
        {
            string there = Put("package example;\n\nclass MainOf {\n}\n", folder, "core", "src", "main", "java", "example", "MainOf.java");
            Window.OpenSource(Main(folder));
            Window.Editor.GoTo(new TextPosition(2, 14));
            await Window.GoToTypeDeclarationAsync();
            Assert.Equal((there, new TextPosition(2, 6)), (Window.SourcePath, Window.Editor.CaretPosition));
        }
    });

    /// <summary>With two builds that each have a core, an agent's rename, symbols, problems, JDKs and Java levels are each build's own.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WhatAnAgentIsToldOfACoreIsOfItsBuild(bool own) => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => made with
        {
            Modules = [.. made.Modules.Select(module =>
            {
                bool isServer = Path.GetFileName(folder) == "server";
                JvmModule levelled = module with { CompileToolchain = new(null, isServer ? 17 : 21, null), Compilations = [.. module.Compilations.Select(one => one with { Options = (one.Options ?? new()) with { Release = isServer ? 17 : 21 } })] };
                return isServer ? levelled with { RuntimeToolchain = new(null, null, null) { Requirement = new(null, 99, null, JdkRequirement.GradleToolchain) } } : levelled;
            })],
        };
        await OpenAsync(own, "desktop", "server");
        bool readsAgain = false;
        TestLanguageSession.Install(Window, root, responder: async (method, request, _) =>
        {
            if (method == "java/searchSymbols") return Symbols("Main", Main("desktop"), Main("server"));
            if (method != "textDocument/rename") return null;
            if (readsAgain) await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ReadAgainAsync("server"));
            return TestLanguageSession.Json(Edits(new Uri(request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath));
        });
        string[] plain = [.. new[] { "desktop", "server" }.Select(folder => File.ReadAllText(Main(folder)))];
        await using McpClient agent = await AgentAsync();

        JsonElement status = await ToldAsync(agent, McpTools.JavaImportStatus);
        string levels = string.Join("; ", status.EnumerateObject().Single(part => part.Value.ValueKind == JsonValueKind.Array && part.Value.GetArrayLength() > 0 && part.Value[0].ValueKind == JsonValueKind.Object && part.Value[0].TryGetProperty("javaVersion", out _))
            .Value.EnumerateArray().Select(one => $"{one.GetProperty("module").GetString()} {one.GetProperty("javaVersion").GetInt32()}").Order(StringComparer.Ordinal));
        Assert.Equal((own ? $"core ({Path.GetFileName(root)}) 21; " : "") + "core (desktop) 21; core (server) 17", string.Join("; ", levels.Split("; ").OrderBy(one => one.StartsWith("core (l", StringComparison.Ordinal) ? 0 : 1)));
        Assert.StartsWith("core (server): ", Assert.Single(Texts((await ToldAsync(agent, McpTools.Jdks)).GetProperty("workspaceMissing"))), StringComparison.Ordinal);

        Assert.Equal(["desktop/core/src/main/java/example/Main.java", "server/core/src/main/java/example/Main.java"],
            Texts(await ToldAsync(agent, McpTools.FindSymbol, ("query", "Main"), ("exact", true)), "path").Select(path => path.Replace('\\', '/')).Order(StringComparer.Ordinal));

        // within narrows what a name finds, to a folder or a file, and the open folder itself to nothing.
        foreach (string within in new[] { "server", Main("server") })
        {
            Assert.Equal(["server/core/src/main/java/example/Main.java"], Texts(await ToldAsync(agent, McpTools.FindSymbol, ("query", "Main"), ("within", within)), "path").Select(path => path.Replace('\\', '/')));
            Assert.Equal(["server/core/src/main/java/example/Main.java"], Texts(await ToldAsync(agent, McpTools.Definition, ("symbol", "Main"), ("within", within)), "path").Select(path => path.Replace('\\', '/')));
        }
        Assert.Equal(2, Texts(await ToldAsync(agent, McpTools.FindSymbol, ("query", "Main"), ("within", root)), "path").Count());
        string empty = Directory.CreateDirectory(Path.Combine(root, "desktop", "empty")).FullName;
        Assert.Contains($"in {Path.Combine("desktop", "empty")}", await RefusedAsync(agent, McpTools.SymbolInfo, ("symbol", "Main"), ("within", empty)), StringComparison.Ordinal);

        foreach (string folder in new[] { "desktop", "server" }) Window.ApplyDiagnostics(Main(folder), [new JvmDiagnostic(Main(folder), 2, 0, 2, 5, JvmDiagnosticSeverity.Error, "of " + folder, "E")]);
        Assert.Equal(["of desktop", "of server"], Texts(await ToldAsync(agent, McpTools.Diagnostics), "message").Order(StringComparer.Ordinal));
        foreach (string folder in new[] { "desktop", "server" }) Assert.Equal(["of " + folder], Texts(await ToldAsync(agent, McpTools.Diagnostics, ("path", folder)), "message"));

        (string, object?)[] asked = [("path", "server/core/src/main/java/example/Main.java"), ("line", 3), ("column", 14), ("newName", "Other")];
        readsAgain = true;
        Assert.Contains("was read again meanwhile", await RefusedAsync(agent, McpTools.Rename, asked), StringComparison.Ordinal);
        Assert.Equal(plain, new[] { "desktop", "server" }.Select(folder => File.ReadAllText(Main(folder))));
        readsAgain = false;
        Assert.Contains("Renamed in 1 file", McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.Rename, With(asked), TimeSpan.FromMinutes(1))), StringComparison.Ordinal);
        Assert.Equal(plain[0], File.ReadAllText(Main("desktop")));
        Assert.Contains("/**/", File.ReadAllText(Main("server")), StringComparison.Ordinal);
    });

    /// <summary>That a Maven profile is off is said at once of a file whose build was looked at before, whichever build was shown meanwhile.</summary>
    [AvaloniaFact]
    public Task ProfilesThatAreOffAreKnownOfEachBuild() => ClosedAfterAsync(async () =>
    {
        foreach (string folder in new[] { "desktop", "server" })
        {
            Build(folder);
            File.Delete(In(folder, "settings.gradle"));
            Put("<project><profiles><profile><id>extra</id></profile></profiles></project>", folder, "pom.xml");
            Put("class Out { }", folder, "core", "notes", "Out.java");
        }
        await ShowAsync();
        foreach (string folder in new[] { "desktop", "server" })
        {
            Assert.Null((await Session.Linked.LinkAsync(In(folder), null, Cancel)).Refusal?.Reason);
            await ReadAsync(folder);
        }
        TestLanguageSession.Install(Window, root);
        bool IsSaid() => Window.LanguageTip?.Contains("Maven profile that is off", StringComparison.Ordinal) == true;
        foreach (string folder in new[] { "desktop", "server" })
        {
            Window.OpenSource(In(folder, "core", "notes", "Out.java"));
            await Wait.UntilAsync(IsSaid, "the profile of " + folder, () => $"{Window.LanguageTip}");
        }
        Window.OpenSource(In("desktop", "core", "notes", "Out.java"));
        Assert.True(IsSaid(), Window.LanguageTip);
    });
}
