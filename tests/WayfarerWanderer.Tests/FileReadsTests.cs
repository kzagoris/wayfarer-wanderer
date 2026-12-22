using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the window and an agent's tools say a file is of, on models made by hand: a folder two modules share, one in another, a file no set
/// has, one a pattern leaves out and one outside the project; the same before the model's answers are made and after, with none made or waited for by the
/// window's thread, and of the newer model once there is one.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FileReadsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Test = "package demo;\nimport org.junit.jupiter.api.Test;\nclass NAME {\n    @Test void works() { }\n}\n";

    private static JvmSourceRoot Java(params string[] parts) => new(Path.Combine(parts), JvmSourceKind.MainJava);

    private static JvmSourceRoot Tests(params string[] parts) => new(Path.Combine(parts), JvmSourceKind.TestJava);

    /// <summary>core (main without gen/**, test, and a set of tests called checks), core/plugins inside it, and web and desktop, which share a folder of
    /// sources and one of test fixtures that lie in neither.</summary>
    private static JvmModule[] Shop(string root)
    {
        string core = Path.Combine(root, "core"), plugins = Path.Combine(core, "plugins"), shared = Path.Combine(root, "shared", "java"), fixtures = Path.Combine(root, "shared", "tests");
        JvmModule Client(string id) => HandModels.Module(id, Path.Combine(root, id),
            [HandModels.Set(id, "main", false, Java(root, id, "src"), new(shared, JvmSourceKind.MainJava)), HandModels.Set(id, "test", true, Tests(root, id, "test"), new(fixtures, JvmSourceKind.TestJava))]);
        return
        [
            Client("web"),
            HandModels.Module("core", core, [HandModels.Set("core", "main", false, Java(core, "src")), HandModels.Set("core", "test", true, Tests(core, "test")), HandModels.Set("core", "checks", true, Tests(core, "checks"))],
                set => new() { Release = set.IsTest ? 21 : 17, Excludes = set.Name == "main" ? ["gen/**"] : [] }),
            HandModels.Module("core:plugins", plugins, [HandModels.Set("core:plugins", "main", false, Java(plugins, "src"))]),
            Client("desktop"),
        ];
    }

    private static string? BuildModuleTitle(EditorWindow window) => window.Actions[EditorActions.BuildModule].TitleNow?.Invoke();

    private static string? WhyNotBuildModule(EditorWindow window) => window.Actions.Registry.WhyNot(EditorActions.BuildModule, window.Actions.Registry.Context());

    /// <summary>Build Module, the gutter's marks and the status bar name one module for each kind of file, with the answers held back and after; the window's
    /// thread makes no index and waits for none.</summary>
    [AvaloniaFact]
    public async Task EveryFileIsOfOneModuleBeforeTheAnswersAreMadeAndAfter()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop, held: true);
        EditorWindow window = on.Window;
        TestLanguageSession.Install(window, on.Root);
        (string Path, string? Module, string? Words)[] files =
        [
            (on.Write("core/src/demo/App.java", "package demo; class App { }"), "core", null),
            (on.Write("core/plugins/src/demo/Plug.java", "package demo; class Plug { }"), "plugins", null),
            (on.Write("shared/java/demo/Shared.java", "package demo; class Shared { }"), "desktop", "it is also in web"),
            (on.Write("core/notes/Note.java", "class Note { }"), "core", "is in no source folder of the build"),
            (on.Write("core/src/gen/Made.java", "package gen; class Made { }"), "core", "is left out of the build by a pattern"),
            (on.Write("loose/Out.java", "class Out { }"), null, "is in no source folder of the build"),
        ];
        void Look()
        {
            foreach ((string path, string? module, string? words) in files)
            {
                on.Show(path);
                Assert.Equal((path, module is null ? "Build Module" : $"Build Module '{module}'"), (path, BuildModuleTitle(window)));
                if (module is null) Assert.Equal($"{Path.GetFileName(path)} is in no module", WhyNotBuildModule(window));
                else Assert.Null(WhyNotBuildModule(window));
                Assert.Equal((path, words is null || words.StartsWith("it is also", StringComparison.Ordinal) ? "Java" : "Java · Not in the build"), (path, window.LanguageShown));
                if (words is not null) Assert.Contains(words, on.LanguageTip(), StringComparison.Ordinal);
            }
        }

        Look();
        Assert.Null(on.Snapshot.ReadyQueries);
        Assert.Equal(1, on.Indexes.Value);
        await on.AnsweredAsync();
        Look();
        Assert.Equal(1, on.Indexes.Value);
    }

    /// <summary>A folder the build names by a link is the file's own once the answers know both spellings: what was said before is put right on the
    /// window's thread, unasked, and of a window closed meanwhile nothing is.</summary>
    [AvaloniaFact]
    public async Task WhatWasSaidWithoutTheAnswersIsPutRightOnceTheyAreMade()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(root => [HandModels.Module("app", root, [HandModels.Set("app", "main", false, Java(root, "linked"))]), HandModels.Module("extra", Path.Combine(root, "extra"), [HandModels.Set("extra", "main", false, Java(root, "linked"))])], held: true, files: root =>
        {
            string real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName, link = Path.Combine(root, "linked");
            ModelWindow.LinkFolder(link, real);
        });
        TestLanguageSession.Install(on.Window, on.Root, responder: TestLanguageSession.For("textDocument/hover", _ => TestLanguageSession.Json("""{ "contents": { "kind": "markdown", "value": "```java\nclass App\n```\nThe app." } }""")));
        // Said of the folder's module alone, which is told by where it lies, and once the answers are made of its set too.
        on.Show(on.Write("real/App.java", "class App {\n    public static void main(String[] args) { }\n}\n"));
        Assert.Equal("Java · Not in the build", on.Window.LanguageShown);
        on.Window.Editor.Selections = SelectionSet.Single(7);
        Assert.True(await on.Window.ShowQuickDocAtAsync(7, default, sticky: true, startServer: true));
        Assert.Equal("app", on.Window.QuickDocCard.FooterText);
        await on.AnsweredAsync();
        await Wait.UntilAsync(() => on.Window.QuickDocCard.FooterText == "app (also in extra)", "the open card's footer to be put right", cancel: Cancel);
        await Wait.UntilAsync(() => on.Window.LanguageShown == "Java", "the status bar to be put right", cancel: Cancel);
        Assert.Equal("app", Assert.Single(on.Window.RunMarks.Marks).ModuleId);
    }

    [AvaloniaFact]
    public async Task AWindowClosedBeforeTheAnswersAreMadeHearsNothingOfThem()
    {
        ModelWindow on = await ModelWindow.OpenAsync(Shop, held: true);
        on.Show(on.Write("core/src/demo/App.java", "package demo; class App { }"));
        WorkspaceSnapshot of = on.Snapshot;
        await on.DisposeAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(on.Window.Session);
        Assert.Null(of.ReadyQueries);
    }

    /// <summary>The newer model's answer wins, before its own answers are made too; a module kept of an earlier import still answers.</summary>
    [AvaloniaFact]
    public async Task AFileIsOfTheNewerModelAndOfAModuleKeptFromTheLast()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop);
        on.Show(on.Write("core/src/demo/App.java", "package demo; class App { }"));
        Assert.Equal("Build Module 'core'", BuildModuleTitle(on.Window));
        on.Hold();
        await on.ReadAgainAsync(had => had with { Modules = [.. had.Modules.Select(module => module.Id == "core" ? module with { Name = "kernel", Problem = "its build file ends too soon" } : module)], IsPartlyOld = true, Retained = new HashSet<JvmModuleKey> { TestKeys.Module("core") } });
        Assert.Null(on.Snapshot.ReadyQueries);
        Assert.Equal("Build Module 'kernel'", BuildModuleTitle(on.Window));
        await on.AnsweredAsync();
        Assert.Equal("Build Module 'kernel'", BuildModuleTitle(on.Window));
    }

    /// <summary>Quick Doc names the module the file is of and says that others have it; of a file in none it names none, where it named the first.</summary>
    [AvaloniaFact]
    public async Task QuickDocNamesTheFilesModuleAndNeverTheFirst()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop, held: true);
        TestLanguageSession.Install(on.Window, on.Root, responder: TestLanguageSession.For("textDocument/hover", _ => TestLanguageSession.Json("""{ "contents": { "kind": "markdown", "value": "```java\nclass demo.Shared\n```\nShared." } }""")));
        async Task<string> FooterAsync(string path)
        {
            on.Show(path);
            await on.Window.ShowQuickDocAtAsync(on.Window.Editor.Document.Snapshot.ToString().IndexOf("class", StringComparison.Ordinal) + 6, default, sticky: false, startServer: true);
            return on.Window.QuickDocCard.FooterText;
        }
        Assert.Equal("desktop (also in web)", await FooterAsync(on.Write("shared/java/demo/Shared.java", "package demo; class Shared { }")));
        Assert.Equal("core", await FooterAsync(on.Write("core/src/demo/App.java", "package demo; class App { }")));
        Assert.DoesNotContain("web", await FooterAsync(on.Write("loose/Out.java", "class Out { }")), StringComparison.Ordinal);
        Assert.Null(on.Snapshot.ReadyQueries);
        Assert.Equal(1, on.Indexes.Value);
    }

    /// <summary>A test is run of the module and set its file is in, a set of tests of another name too; with a file of no module open nothing else's tests
    /// stand in, and with none open the first module's that has any do.</summary>
    [AvaloniaFact]
    public async Task TheTestsAtTheCaretAreOfTheFilesModuleAndSet()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop, held: true);
        EditorWindow window = on.Window;
        Assert.Equal("web", window.ResolveCaretTarget()?.ModuleId);
        string annotated = Test.Replace("NAME", "LostTest", StringComparison.Ordinal);
        // An annotated test is refused wherever nothing of it is run: it is not taken for main's, and names nothing that could be run in its place.
        foreach ((string file, string why) in new[]
        {
            ("loose/LostTest.java", "is in no module of this project"), ("core/notes/LostTest.java", "is in no source folder of module 'core'"),
            ("core/src/gen/LostTest.java", "is left out of the build by a pattern"), ("shared/tests/demo/LostTest.java", "is in 2 source sets alike: desktop:test, web:test"),
        })
        {
            on.Show(on.Write(file, annotated));
            Assert.Contains(window.RunMarks.Marks, mark => mark.Kind == RunMarkKind.TestClass);
            Assert.True(window.ResolveCaretTarget() is { Selector: null, MainClass: null, ModuleId: "", WhyNot: { } refused } && refused.Contains(why, StringComparison.Ordinal), $"{file}: {window.ResolveCaretTarget()}");
            foreach (string action in new[] { EditorActions.RunTestsUntilFailure, AppActions.ProfileHere })
                Assert.Contains(why, window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context()), StringComparison.Ordinal);
            int ran = 0;
            window.RunTestOverrideForTests = (selector, _) => { ran++; return Task.FromResult(new TestRunResult(Guid.NewGuid(), on.Root, selector, 1, [], false)); };
            await window.RunTestsUntilFailureAsync();
            Assert.Equal(0, ran);
            Assert.Contains(why, string.Join('\n', window.BuildTool.Output), StringComparison.Ordinal);
        }
        on.Show(on.Write("core/checks/demo/DeepTest.java", Test.Replace("NAME", "DeepTest", StringComparison.Ordinal)));
        Assert.Equal(("core", "checks", "demo.DeepTest"), window.ResolveCaretTarget() is { Selector: { } selector } ? (selector.Module, selector.SourceSet, selector.ClassName) : default);
        on.Show(on.Write("core/notes/Note.java", "class Note { }"));
        Assert.Equal(("core", null), window.ResolveCaretTarget() is { } module ? (module.ModuleId, module.WhyNot) : default);
        // A module that has no tests says so; another's are not run for it.
        on.Show(on.Write("core/plugins/src/demo/Plug.java", "package demo; class Plug { }"));
        Assert.Equal("Module 'plugins' has no tests.", window.ResolveCaretTarget()?.WhyNot);
        on.Show(on.Write("loose/Out.java", "class Out { }"));
        Assert.Equal("Out.java is in no module of this project.", window.ResolveCaretTarget()?.WhyNot);
        Assert.Null(on.Snapshot.ReadyQueries);
    }

    /// <summary>What failed is run again of each set it ran of, one run a set, and of a module that is gone it says so: nothing of another module or set runs in
    /// its place.</summary>
    [AvaloniaFact]
    public async Task WhatFailedIsRunAgainOfItsOwnSetAndModule()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop);
        ProjectSession session = on.Window.Session!;
        JunitCase Failed(string module, string set, string method) => new("demo.DeepTest", method, TestOutcome.Failed, "no", Module: module, MethodName: method) { SourceSet = set };
        List<TestSelector> ran = [];
        session.TestsEnded += result => ran.Add(result.Selector);
        TestSelector whole = TestSelector.ForModule(JvmBuildSystem.Gradle, "");
        session.PublishCombinedTestResult(new TestRunResult(Guid.NewGuid(), on.Root, whole, 1, [Failed("core", "checks", "a"), Failed("core", "gone", "b"), Failed("core", "checks", "c"), Failed("old", "test", "d")], false));
        Dispatcher.UIThread.RunJobs();
        Assert.True(on.Window.Actions.TryExecute(EditorActions.RerunFailedTests));
        await Wait.UntilAsync(() => ran.Count == 3 && !session.IsRunning, "the three runs to be refused", cancel: Cancel);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([("core", "checks", 2), ("core", "gone", 1), ("old", "test", 1)], ran.Select(one => (one.Module, one.SourceSet, one.Targets!.Count)));
        string said = string.Join('\n', on.Window.BuildTool.Output);
        Assert.Contains("Module 'old' is not in this project", said, StringComparison.Ordinal);
    }

    /// <summary>Several files are changed only of a whole model: not while a module's data is an earlier import's, and not where the project began to be read again
    /// while the change was looked at.</summary>
    [AvaloniaFact]
    public async Task AnEditOfSeveralFilesWaitsForAWholeModel()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop);
        EditorWindow window = on.Window;
        const string text = "package demo;\nclass Shared { }\n";
        string shared = on.Write("shared/java/demo/Shared.java", text), loose = on.Write("loose/Out.java", text);
        string shown = on.Write("core/src/demo/App.java", text);
        on.Show(shown);
        TestLanguageSession.Install(window, on.Root, responder: (method, _, _) => Task.FromResult<JsonElement?>(method != "textDocument/codeAction" ? null
            : TestLanguageSession.Json($$"""[{ "title": "Inline", "kind": "refactor.inline", "edit": { "changes": { {{Edit(shared)}}, {{Edit(loose)}} } } }]""")));
        static string Edit(string path) => $$"""{{JsonSerializer.Serialize(new Uri(path).AbsoluteUri)}}: [{ "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "final " }]""";
        QuickFix fix = Assert.Single(QuickFixes.Parse(TestLanguageSession.Json($$"""[{ "title": "Make final", "kind": "quickfix", "edit": { "changes": { {{Edit(shared)}}, {{Edit(loose)}} } } }]"""), shown, window.Editor.Document.Snapshot, on.Root));
        int asked = 0;
        TaskCompletionSource reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task again = Task.CompletedTask;

        // The project is read again while the preview is open.
        window.PreviewWorkspaceEdit = _ =>
        {
            asked++;
            again = on.BeginReading(reading.Task);
            return Task.FromResult(true);
        };
        Assert.False(await window.ApplyQuickFixAsync(fix));
        Assert.Contains("is being read again", window.StatusText, StringComparison.Ordinal);
        reading.SetResult();
        await again;
        Dispatcher.UIThread.RunJobs();

        // Read again to the end meanwhile: the newer model is whole, and the edit is not of it. It was planned off the window's thread.
        List<bool> onWindow = [];
        window.EditPlanning = () => onWindow.Add(Dispatcher.UIThread.CheckAccess());
        window.PreviewWorkspaceEdit = async _ =>
        {
            await on.ReadAgainAsync(had => had with { Modules = [.. had.Modules] });
            return true;
        };
        Assert.False(await window.ApplyQuickFixAsync(fix));
        Assert.Contains("was read again meanwhile", window.StatusText, StringComparison.Ordinal);
        Assert.Equal([false], onWindow);

        // So is one that was offered in the model before, and is chosen in the newer one: it is not shown.
        window.PreviewWorkspaceEdit = _ => Task.FromResult(asked++ >= 0);
        QuickFix offered = Assert.Single(await window.QuickFixesAsync(shown, window.Editor.Document, new TextRange(0, 0), [], startServer: true, Cancel));
        await on.ReadAgainAsync(had => had with { Modules = [.. had.Modules] });
        Assert.False(await window.ApplyQuickFixAsync(offered));
        Assert.Contains("was read again meanwhile", window.StatusText, StringComparison.Ordinal);
        Assert.Equal(1, asked);

        await on.ReadAgainAsync(had => had with { IsPartlyOld = true, Retained = new HashSet<JvmModuleKey> { TestKeys.Module("core") } });
        window.PreviewWorkspaceEdit = _ => Task.FromResult(asked++ >= 0);
        Assert.False(await window.ApplyQuickFixAsync(fix));
        Assert.Contains("of an earlier import", window.StatusText, StringComparison.Ordinal);
        Assert.Equal(1, asked);
        Assert.Equal((text, text), (File.ReadAllText(shared), File.ReadAllText(loose)));
        Assert.Contains("of an earlier import", window.Actions.Registry.WhyNot(EditorWindow.RenameAction, window.Actions.Registry.Context()), StringComparison.Ordinal);

        // An agent's refactoring of several files is refused as well.
        Assert.Contains("of an earlier import", (await Assert.ThrowsAsync<InvalidOperationException>(() => window.RefactorForAgentAsync("inline", shown, 2, 7, null, null, null, false, _ => { }, Cancel, ofSeveral: true))).Message, StringComparison.Ordinal);
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => window.RefactorForAgentAsync("inline", shown, 2, 7, null, null, null, false, _ => { }, Cancel));
        Assert.Contains("changes 2 files", refused.Message, StringComparison.Ordinal);
        Assert.Equal((text, text), (File.ReadAllText(shared), File.ReadAllText(loose)));

        await on.ReadAgainAsync(had => had with { IsPartlyOld = false, Retained = new HashSet<JvmModuleKey>() });
        Assert.True(await window.ApplyQuickFixAsync(fix), window.StatusText);
        Assert.Contains("final class", File.ReadAllText(loose), StringComparison.Ordinal);
        Assert.Contains("final class", File.ReadAllText(shared), StringComparison.Ordinal);
    }

    /// <summary>A rename whose server answered of a model that is being read again changes nothing; of a whole one it changes the shared file and the one no set has,
    /// each once.</summary>
    [AvaloniaFact]
    public async Task ARenameIsAppliedOfTheModelItWasAskedOfAlone()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop);
        EditorWindow window = on.Window;
        const string text = "class Shared { }\n";
        string shared = on.Write("shared/java/Shared.java", text), loose = on.Write("loose/Out.java", text);
        TaskCompletionSource reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task again = Task.CompletedTask;
        bool readAgain = true;
        object range = new { start = new { line = 0, character = 6 }, end = new { line = 0, character = 12 } };
        TestLanguageSession.Install(window, on.Root, responder: async (method, request, _) =>
        {
            if (method != "textDocument/rename") return null;
            if (readAgain) await Dispatcher.UIThread.InvokeAsync(() => { again = on.BeginReading(reading.Task); });
            return JsonSerializer.SerializeToElement(new { changes = new[] { shared, loose }.ToDictionary(path => new Uri(path).AbsoluteUri, _ => new[] { new { range, newText = "Common" } }) });
        });
        on.Show(shared);
        async Task RenameAsync()
        {
            window.Editor.Focus();
            window.Editor.Selections = SelectionSet.Single(8);
            Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
            await Wait.UntilAsync(() => window.IsRenamingInline, cancel: Cancel);
            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "Common");
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        }

        await RenameAsync();
        await Wait.UntilAsync(() => window.BuildTool.Output.Any(line => line.Contains("Nothing was renamed", StringComparison.Ordinal)), "the rename to be refused", cancel: Cancel);
        Assert.Equal((text, text), (File.ReadAllText(shared), File.ReadAllText(loose)));

        readAgain = false;
        reading.SetResult();
        await again;
        Dispatcher.UIThread.RunJobs();
        await RenameAsync();
        await Wait.UntilAsync(() => window.StatusText?.StartsWith("Renamed", StringComparison.Ordinal) == true, now: () => window.StatusText + string.Join('\n', window.BuildTool.Output), cancel: Cancel);
        Assert.Equal(("class Common { }\n", "class Common { }\n"), (File.ReadAllText(shared), File.ReadAllText(loose)));
    }

    private const string BothLanguages = "class Shared { int size; }\n", InKotlin = "fun size(shared: Shared) = shared.size\n";

    /// <summary>A project of Java and Kotlin whose field two files use, and the edits a server answers a rename of it with.</summary>
    private static async Task<(ModelWindow On, string Java, string Kotlin, JsonElement Renamed)> MixedAsync(Func<string, JvmModule[]>? modules = null)
    {
        ModelWindow on = await ModelWindow.OpenAsync(modules ?? (root => [HandModels.Module("app", root, [HandModels.Set("app", "main", false, Java(root, "src"), new(Path.Combine(root, "kotlin"), JvmSourceKind.MainKotlin))])]));
        string java = on.Write("src/Shared.java", BothLanguages), kotlin = on.Write("kotlin/Uses.kt", InKotlin);
        static object Edit(int start) => new { range = new { start = new { line = 0, character = start }, end = new { line = 0, character = start + 4 } }, newText = "count" };
        return (on, java, kotlin, JsonSerializer.SerializeToElement(new
        {
            changes = new Dictionary<string, object[]>
            {
                [new Uri(java).AbsoluteUri] = [Edit(BothLanguages.IndexOf("size", StringComparison.Ordinal))], [new Uri(kotlin).AbsoluteUri] = [Edit(InKotlin.LastIndexOf("size", StringComparison.Ordinal))],
            },
        }));
    }

    /// <summary>A rename that is looked at before it is applied is not, where the project was read again to the end meanwhile, whole as it is; it was worked out off the
    /// window's thread.</summary>
    [AvaloniaFact]
    public async Task ARenameLookedAtWhileTheProjectIsReadAgainIsNotApplied()
    {
        (ModelWindow on, string java, string kotlin, JsonElement renamed) = await MixedAsync();
        await using (on)
        {
            EditorWindow window = on.Window;
            TestLanguageSession.Install(window, on.Root, responder: TestLanguageSession.For("textDocument/rename", _ => renamed));
            List<bool> onWindow = [];
            window.RenamePlanning = () => { lock (onWindow) onWindow.Add(Dispatcher.UIThread.CheckAccess()); };
            on.Show(java);
            window.Editor.Focus();
            window.Editor.Selections = SelectionSet.Single(BothLanguages.IndexOf("size", StringComparison.Ordinal));
            Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
            await Wait.UntilAsync(() => window.IsRenamingInline, cancel: Cancel);
            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "count");
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
            await Wait.UntilAsync(() => window.OwnedWindows.Any(dialog => dialog.Title == "Review Rename"), "the rename to be shown", cancel: Cancel);
            await on.ReadAgainAsync(had => had with { Modules = [.. had.Modules] });
            Avalonia.Controls.Window review = window.OwnedWindows.Single(dialog => dialog.Title == "Review Rename");
            McpWindowTests.Answer(review, "Apply");
            await Wait.UntilAsync(() => window.BuildTool.Output.Any(line => line.Contains("The workspace changed", StringComparison.Ordinal)), "the rename to be refused", cancel: Cancel);
            Assert.Equal((BothLanguages, InKotlin), (File.ReadAllText(java), File.ReadAllText(kotlin)));
            Assert.NotEmpty(onWindow);
            Assert.DoesNotContain(true, onWindow);
        }
    }

    /// <summary>An agent's rename is of one model and one text of each file: a model read again, or a file changed, while the server worked it out refuses it, and so
    /// does a project of which not every source could be looked at.</summary>
    [AvaloniaTheory]
    [InlineData("model", "was read again meanwhile")]
    [InlineData("open", "changed meanwhile")]
    [InlineData("bound", "Not every source")]
    [InlineData("nothing", null)]
    public async Task AnAgentsRenameIsOfOneModelAndOneText(string changes, string? refused)
    {
        (ModelWindow on, string java, string kotlin, JsonElement renamed) = await MixedAsync();
        await using (on)
        {
            EditorWindow window = on.Window;
            on.Show(java);
            TestLanguageSession.Install(window, on.Root, responder: async (method, _, _) =>
            {
                if (method != "textDocument/rename") return null;
                if (changes == "model") await Dispatcher.UIThread.InvokeAsync(() => on.ReadAgainAsync(had => had with { Modules = [.. had.Modules] }));
                if (changes == "open") await Dispatcher.UIThread.InvokeAsync(() => { window.ApplyEditsAsOneUndo(window.OpenDocumentBehind(java), [new TextEdit(0, 0, "// ")]); });
                return renamed;
            });
            if (changes == "bound") SourceScan.Bound.Value = 1;
            Task<(IReadOnlyList<string> ChangedFiles, string? Note)> asked = window.RenameForAgentAsync(java, new TextPosition(0, BothLanguages.IndexOf("size", StringComparison.Ordinal)), "count", _ => { }, Cancel);
            if (refused is null)
            {
                Assert.Equal(2, (await asked).ChangedFiles.Count);
                Assert.Contains("shared.count", File.ReadAllText(kotlin), StringComparison.Ordinal);
                return;
            }
            Assert.Contains(refused, (await Assert.ThrowsAsync<InvalidOperationException>(() => asked)).Message, StringComparison.Ordinal);
            Assert.Equal((BothLanguages, InKotlin), (File.ReadAllText(java), File.ReadAllText(kotlin)));
        }
    }

    /// <summary>Optimize Imports over a folder asks for a whole model right before each file is written, not only as it asks the server; the folder is walked off the
    /// window's thread.</summary>
    [AvaloniaFact]
    public async Task OptimizeImportsOverAFolderWritesOfAWholeModelAlone()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop);
        const string text = "import java.util.List;\nclass A { }\n";
        string file = on.Write("core/src/A.java", text);
        TaskCompletionSource reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task again = Task.CompletedTask;
        TestLanguageSession.Install(on.Window, on.Root, responder: async (method, _, _) =>
        {
            if (method != "textDocument/codeAction") return null;
            await Dispatcher.UIThread.InvokeAsync(() => { again = on.BeginReading(reading.Task); });
            return TestLanguageSession.Json($$"""[{ "title": "Organize imports", "kind": "source.organizeImports", "edit": { "changes": { {{JsonSerializer.Serialize(new Uri(file).AbsoluteUri)}}: [{ "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" }] } } }]""");
        });
        on.Window.ConfirmOptimizeImports = _ => Task.FromResult(true);
        await on.Window.OptimizeImportsInFolderAsync(Path.Combine(on.Root, "core", "src"));
        Assert.Contains("is being read again", on.Window.StatusText, StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(file));
        reading.SetResult();
        await again;
    }

    private const string View = "<?import javafx.scene.control.Label?>\n<Label xmlns:fx=\"http://javafx.com/fxml/1\" fx:controller=\"app.Main\" fx:id=\"title\"/>\n",
        Controller = "package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Label;\n\npublic class Main {\n    @FXML\n    private Label title;\n}\n";

    /// <summary>A view's controller is looked for where the build has it alone, is not read through a link out of the folder, and is not written through one made since;
    /// a rename of the two waits for a whole model.</summary>
    [AvaloniaFact]
    public async Task AControllerOutsideTheFolderIsNeitherReadNorWritten()
    {
        string outside = TestFolders.Create("wayfarer-outside-");
        string secret = Path.Combine(outside, "app", "Main.java");
        Directory.CreateDirectory(Path.GetDirectoryName(secret)!);
        File.WriteAllText(secret, Controller);
        await using ModelWindow on = await ModelWindow.OpenAsync(root => [HandModels.Module("app", root, [HandModels.Set("app", "main", false, Java(root, "java"), new(Path.Combine(root, "views"), JvmSourceKind.MainResources))])]);
        EditorWindow window = on.Window;
        string view = on.Write("views/app/main.fxml", View), java = Path.Combine(on.Root, "java");
        string? Rename(string name)
        {
            on.Show(view);
            window.Editor.Selections = SelectionSet.Single(window.Editor.Document.Snapshot.ToString().IndexOf("fx:id=\"", StringComparison.Ordinal) + 8);
            return window.RenameFxmlReference(name);
        }
        // By custom it would be found here, but the build has no such folder.
        string custom = on.Write("src/main/java/app/Main.java", Controller);
        Assert.Null(Rename("first"));
        Assert.Contains("is not found under the source folders", window.StatusText, StringComparison.Ordinal);
        Assert.Equal(Controller, File.ReadAllText(custom));
        // Through a link out of the folder there is none either.
        ModelWindow.LinkFolder(java, outside);
        Assert.Null(Rename("second"));
        Assert.Contains("is not found under the source folders", window.StatusText, StringComparison.Ordinal);
        Assert.Equal(Controller, File.ReadAllText(secret));
        Directory.Delete(java);
        // One in it is renamed with the view, of a whole model alone.
        string own = on.Write("java/app/Main.java", Controller.Replace("title", "second", StringComparison.Ordinal));
        await on.ReadAgainAsync(had => had with { IsPartlyOld = true, Retained = new HashSet<JvmModuleKey> { TestKeys.Module("app") } });
        Assert.Contains("of an earlier import", Rename("third"), StringComparison.Ordinal);
        await on.ReadAgainAsync(had => had with { IsPartlyOld = false, Retained = new HashSet<JvmModuleKey>() });
        Assert.Null(Rename("third"));
        Assert.Contains("Label third;", File.ReadAllText(own), StringComparison.Ordinal);
        Assert.Contains("fx:id=\"third\"", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        window.Editor.Document.MarkSaved();
        TestFolders.Delete(outside);
    }

    /// <summary>An agent is told of tests in a folder a set has through a link in the project, and of none in a file or folder that leads out of it.</summary>
    [AvaloniaTheory]
    [InlineData("folder")]
    [InlineData("file")]
    public async Task ATestThroughALinkOutOfTheFolderIsNotRead(string linked)
    {
        string outside = TestFolders.Create("wayfarer-outside-");
        string secret = Path.Combine(outside, "SecretTest.java");
        File.WriteAllText(secret, Test.Replace("NAME", "SecretTest", StringComparison.Ordinal));
        await using ModelWindow on = await ModelWindow.OpenAsync(root => [HandModels.Module("app", root, [HandModels.Set("app", "test", true, Tests(root, "tests"), Tests(root, "inside"), Tests(root, "outside"))])], unattended: true, files: root =>
        {
            foreach (string folder in new[] { "tests", "real" }) Directory.CreateDirectory(Path.Combine(root, folder));
            File.WriteAllText(Path.Combine(root, "tests", "OwnTest.java"), Test.Replace("NAME", "OwnTest", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(root, "real", "InsideTest.java"), Test.Replace("NAME", "InsideTest", StringComparison.Ordinal));
            ModelWindow.LinkFolder(Path.Combine(root, "inside"), Path.Combine(root, "real"));
            if (linked == "folder") ModelWindow.LinkFolder(Path.Combine(root, "outside"), outside);
        });
        if (linked == "file")
        {
            try
            {
                File.CreateSymbolicLink(Path.Combine(on.Root, "tests", "SecretTest.java"), secret);
                File.CreateSymbolicLink(Path.Combine(on.Root, "tests", "SameTest.java"), Path.Combine(on.Root, "real", "InsideTest.java"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This system lets no one without the right make a link.");
            }
        }
        await using McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        Assert.Equal(["demo.InsideTest.works", "demo.OwnTest.works"], Rows(McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.TestsList, []))).Select(row => row.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        TestFolders.Delete(outside);
    }

    /// <summary>What <c>workspace</c> tells is of one model, though the project is read again as the disk is asked: of the newer.</summary>
    [AvaloniaFact]
    public async Task TheWorkspaceToldToAnAgentIsOfOneModel()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop, unattended: true, files: root => Directory.CreateDirectory(Path.Combine(root, "core", "src")));
        await using McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        int looked = 0;
        WayfarerTools.WorkspaceLooked = () => looked++ > 0 ? Task.CompletedTask : on.ReadAgainAsync(had => had with
        {
            Modules = [.. had.Modules.Where(module => module.Id == "core").Select(module => module with { Name = "kernel", MainClasses = [new JvmMainClass("demo.Kernel", "")] })],
        });
        try
        {
            JsonElement told = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Workspace, []));
            Assert.Equal(2, looked);
            JsonElement module = Assert.Single(told.GetProperty("modules").EnumerateArray());
            Assert.Equal(("kernel", 1), (module.GetProperty("name").GetString(), module.GetProperty("sourceRoots").GetArrayLength()));
            Assert.Contains("demo.Kernel", Assert.Single(told.GetProperty("runConfigurations").EnumerateArray()).GetString(), StringComparison.Ordinal);
        }
        finally
        {
            WayfarerTools.WorkspaceLooked = null;
        }
    }

    /// <summary>An IntelliJ module's file is asked again where it lies once a library's sources were fetched, just before it is written: a folder made a link out of
    /// the project meanwhile is not written through.</summary>
    [AvaloniaFact]
    public async Task ALibraryIsNotWrittenThroughALinkMadeDuringItsDownload()
    {
        string outside = TestFolders.Create("wayfarer-outside-");
        const string iml = "<module type=\"JAVA_MODULE\" version=\"4\">\n  <component name=\"NewModuleRootManager\">\n    <orderEntry type=\"inheritedJdk\" />\n  </component>\n</module>\n";
        File.WriteAllText(Path.Combine(outside, "core.iml"), iml);
        await using ModelWindow on = await ModelWindow.OpenAsync(root => [HandModels.Module("core", Path.Combine(root, "core"), [HandModels.Set("core", "main", false, Java(root, "core", "src"))])], unattended: true, system: JvmBuildSystem.Idea,
            files: root =>
            {
                foreach (string folder in new[] { "core", ".idea/libraries" }) Directory.CreateDirectory(Path.Combine(root, folder));
                File.WriteAllText(Path.Combine(root, "core", "core.iml"), iml);
            });
        string repository = TestFolders.Create("wayfarer-m2-");
        on.Window.MavenLocalRepository = repository;
        on.Window.MavenCentralClient = new MavenCentral(new HttpClient(new Fetching(() =>
        {
            Directory.Delete(Path.Combine(on.Root, "core"), recursive: true);
            ModelWindow.LinkFolder(Path.Combine(on.Root, "core"), outside);
        })));
        await using McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        string said = McpWindowTests.Text(await McpWindowTests.Refused(agent, McpTools.LibraryAdd, new() { ["coordinates"] = "org.demo:lib:1", ["sources"] = true }));
        Assert.Contains("resolves outside", said, StringComparison.Ordinal);
        Assert.Equal(iml, File.ReadAllText(Path.Combine(outside, "core.iml")));
        Assert.Empty(Directory.GetFiles(Path.Combine(on.Root, ".idea", "libraries")));
        Directory.Delete(Path.Combine(on.Root, "core"));
        TestFolders.Delete(outside);
        TestFolders.Delete(repository);
    }

    private sealed class Fetching(Action meanwhile) : HttpMessageHandler
    {
        private int asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref asked) == 1) meanwhile();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    /// <summary>The tools say of a file what the window does, with no answers made: the levels that differ, the tests of a set of another name and the two of one
    /// name apart, a dependency for what the model says it is, and which module is an earlier import's.</summary>
    [AvaloniaFact]
    public async Task AnAgentIsToldWhatTheWindowShows()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(root =>
        {
            JvmModule[] shop = Shop(root);
            JvmSourceSet main = shop[0].SourceSets[0] with
            {
                CompileClasspath =
                [
                    // What an entry is called says nothing of what it is.
                    new(Path.Combine(root, "libs", "core.jar"), "com.shop:core:1", null) { Target = TestKeys.Set("core:main") },
                    new(Path.Combine(root, "libs", "vendor.jar"), null, "vendor:main"),
                    new(Path.Combine(root, "libs", "util.jar"), "com.shop:util:1", null) { Unresolved = "2 modules are called util" },
                ],
                RuntimeClasspath = [new(Path.Combine(root, "web", "out"), null, "called:otherwise") { Target = TestKeys.Set("web:main") }, new(Path.Combine(root, "libs", "log.jar"), "org.log:log:1", null)],
                Unresolved = [new("compile", "com.shop:lost:1", "no module builds it")],
            };
            return [shop[0] with { SourceSets = [main, shop[0].SourceSets[1]] }, .. shop[1..]];
        }, held: true, unattended: true, files: root =>
        {
            foreach (string path in new[] { "core/checks/demo/DeepTest.java", "shared/tests/demo/SharedTest.java", "core/src/demo/App.java" })
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, Test.Replace("NAME", Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal));
            }
        });
        await using McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        JsonElement structure = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, []));
        Assert.Equal(JsonValueKind.Null, structure.GetProperty("languageLevel").ValueKind);
        Assert.Equal("Mixed: web 17, core (main 17, checks 21 and test 21), plugins 17 and desktop 17", structure.GetProperty("languageLevels").GetString());
        JsonElement[] modules = [.. structure.GetProperty("modules").EnumerateArray()];
        Assert.Equal((17, "Mixed: main 17, checks 21 and test 21"), (modules[1].GetProperty("languageLevel").GetInt32(), modules[1].GetProperty("languageLevels").GetString()));
        Assert.Null(Optional(modules[0], "languageLevels"));
        Assert.Equal(["module com.shop:core:1 COMPILE ", "library vendor:main COMPILE ", "module com.shop:util:1 COMPILE 2 modules are called util", "module com.shop:lost:1 COMPILE no module builds it", "library org.log:log:1 RUNTIME "],
            modules[0].GetProperty("dependencies").EnumerateArray().Select(uses => $"{uses.GetProperty("type").GetString()} {uses.GetProperty("name").GetString()} {uses.GetProperty("scope").GetString()} {Optional(uses, "unresolved")}"));
        JsonElement levels = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.JavaImportStatus, [])).GetProperty("modules");
        Assert.Equal(["web 17 ", "core 17 Mixed: main 17, checks 21 and test 21", "plugins 17 ", "desktop 17 "],
            levels.EnumerateArray().Select(one => $"{one.GetProperty("module").GetString()} {one.GetProperty("javaVersion").GetInt32()} {Optional(one, "levels")}"));
        JsonElement workspace = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Workspace, []));
        Assert.Equal("read", workspace.GetProperty("import").GetString());
        Assert.Null(on.Snapshot.ReadyQueries);
        Assert.Equal(1, on.Indexes.Value);

        await on.AnsweredAsync();
        on.Window.TestsTool.Show(new TestRunResult(Guid.NewGuid(), on.Root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 0,
            [
                new JunitCase("demo.SharedTest", "works", TestOutcome.Passed, null, Module: "web") { SourceSet = "test" },
                // Of a set and of a module that are gone: neither is the test there is now.
                new JunitCase("demo.DeepTest", "works", TestOutcome.Failed, "no", Module: "core") { SourceSet = "gone" }, new JunitCase("demo.DeepTest", "works", TestOutcome.Passed, null, Module: "old") { SourceSet = "checks" },
            ], false));
        JsonElement tests = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.TestsList, []));
        Assert.Equal(["demo.DeepTest.works failed core:gone", "demo.DeepTest.works notRun core:checks", "demo.DeepTest.works passed old:checks", "demo.SharedTest.works notRun desktop:test", "demo.SharedTest.works passed web:test"],
            Rows(tests).Select(row => $"{row.GetProperty("name").GetString()} {row.GetProperty("state").GetString()} {Optional(row, "module")}").Order(StringComparer.Ordinal));

        // A module's data kept of an earlier import is read on, and said to be.
        await on.ReadAgainAsync(had => had with { IsPartlyOld = true, Retained = new HashSet<JvmModuleKey> { TestKeys.Module("core") }, Modules = [.. had.Modules.Select(module => module.Id == "core" ? module with { Problem = "its build file ends too soon" } : module)] });
        JsonElement[] older = [.. McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, [])).GetProperty("modules").EnumerateArray()];
        Assert.Contains("earlier import", older[1].GetProperty("problems")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(0, older[0].GetProperty("problems").GetArrayLength());
        Assert.Contains("stale", McpWindowTests.Text(await McpWindowTests.Refused(agent, McpTools.Rename, new() { ["path"] = "core/src/demo/App.java", ["line"] = 3, ["column"] = 8, ["newName"] = "Other" })), StringComparison.Ordinal);
        Assert.Equal([false, true, false, false], McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Workspace, [])).GetProperty("modules").EnumerateArray().Select(module => Optional(module, "older") is not null));
    }

    /// <summary>A field that is only there where it says something.</summary>
    private static string? Optional(JsonElement of, string field) => of.TryGetProperty(field, out JsonElement said) ? said.GetString() ?? "null" : null;

    private static IEnumerable<JsonElement> Rows(JsonElement answered) => answered.ValueKind == JsonValueKind.Array ? answered.EnumerateArray() : answered.EnumerateObject().First(one => one.Value.ValueKind == JsonValueKind.Array).Value.EnumerateArray();

    /// <summary>That the model names a folder is no leave to read it: a file outside the folder, by its path, by <c>..</c> or through a link in it, is refused
    /// though a set has it.</summary>
    [AvaloniaFact]
    public async Task AFileTheModelNamesOutsideTheFolderIsStillRefusedToAnAgent()
    {
        string outside = TestFolders.Create("wayfarer-outside-");
        string secret = Path.Combine(outside, "Out.java");
        File.WriteAllText(secret, "class Out { }");
        await using ModelWindow on = await ModelWindow.OpenAsync(root => [HandModels.Module("app", root, [HandModels.Set("app", "main", false, Java(root, "src"), Java(outside))])], unattended: true);
        await using McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        foreach (string path in new[] { secret, Path.GetRelativePath(on.Root, secret) })
        {
            await McpWindowTests.Refused(agent, McpTools.EditorText, new() { ["path"] = path });
            await McpWindowTests.Refused(agent, McpTools.Edit, new() { ["path"] = path, ["oldText"] = "Out", ["newText"] = "In" });
        }
        Assert.Equal("class Out { }", File.ReadAllText(secret));
        JsonElement workspace = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Workspace, []));
        Assert.Contains($"{outside} (Java)", workspace.GetProperty("modules")[0].GetProperty("sourceRoots").EnumerateArray().Select(root => root.GetString()));
        TestFolders.Delete(outside);
    }

    /// <summary>Refresh Problems asks of each closed Kotlin file once, though two modules share its folder, and of none the build leaves out; a folder that is not
    /// there is passed over. Once the project was read again nothing more of the older model is put.</summary>
    [AvaloniaFact]
    public async Task ARefreshIsOfTheFilesTheBuildHasAndOfOneModel()
    {
        static JvmSourceRoot Kotlin(params string[] parts) => new(Path.Combine(parts), JvmSourceKind.MainKotlin);
        await using ModelWindow on = await ModelWindow.OpenAsync(root =>
        [
            .. new[] { "web", "desktop" }.Select(id => HandModels.Module(id, Path.Combine(root, id),
                [HandModels.Set(id, "main", false, Kotlin(root, id, "src"), Kotlin(root, "shared"), Kotlin(root, id, "missing"))], _ => new() { Excludes = ["gen/**"] })),
        ]);
        foreach (string file in new[] { "shared/A.kt", "shared/B.kt", "shared/gen/Made.kt", "web/src/W.kt" }) on.Write(file, "fun a(): Int = \"\"\n");
        List<string> pulled = [];
        Func<Task> onPull = () => Task.CompletedTask;
        TestLanguageSession.Install(on.Window, on.Root, "kotlin", async (method, request, _) =>
        {
            if (method != "textDocument/diagnostic") return null;
            string path = new Uri(request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath;
            pulled.Add(Path.GetFileName(path));
            await onPull();
            return TestLanguageSession.Json("""{ "kind": "full", "items": [{ "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 3 } }, "severity": 1, "message": "Type mismatch" }] }""");
        }, hasDocumentDiagnostics: true);
        await on.Window.RefreshProblemsAsync();
        Assert.Equal(["A.kt", "B.kt", "W.kt"], pulled.Order());
        Assert.Equal(["A.kt", "B.kt", "W.kt"], on.Window.ProblemsTool.Items.Select(item => Path.GetFileName(item.Path)).Order());

        // One that the build leaves out from now on, and one that is gone, have no problems any more, and are not asked of.
        await on.ReadAgainAsync(had => had with
        {
            Modules = [.. had.Modules.Select(module => module with { Compilations = [.. module.Compilations.Select(one => one with { Options = new() { Excludes = ["gen/**", "B.kt"] } })] })],
        });
        File.Delete(Path.Combine(on.Root, "web", "src", "W.kt"));
        pulled.Clear();
        await on.Window.RefreshProblemsAsync();
        Assert.Equal(["A.kt"], pulled);
        Assert.Equal(["A.kt"], on.Window.ProblemsTool.Items.Select(item => Path.GetFileName(item.Path)));

        foreach (string path in on.Window.ProblemsTool.Items.Select(item => item.Path).ToArray()) on.Window.ApplyDiagnostics(path, []);
        pulled.Clear();
        onPull = () => Dispatcher.UIThread.InvokeAsync(() => on.ReadAgainAsync(had => had with { Modules = [.. had.Modules] }));
        await on.Window.RefreshProblemsAsync();
        Assert.Single(pulled);
        Assert.Empty(on.Window.ProblemsTool.Items);
    }

    /// <summary>Of two modules of one folder the Explorer shows one, whichever the build named first, and what a set writes is dimmed wherever that is, but not
    /// where it is the module's own folder; a folder of generated sources inside one of sources is marked for what it is.</summary>
    [AvaloniaFact]
    public void TheExplorerMarksWhatEverySetHasAndWrites()
    {
        string root = TestFolders.Create("wayfarer-explorer-sets-");
        string Made(params string[] parts) => Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;
        string app = Made("app"), source = Made("app", "src"), generated = Made("app", "src", "made"), jmh = Made("app", "out", "jmh"), torn = Made("torn");
        JvmModule One(string id, params JvmSourceSet[] sets) => HandModels.Module(id, app, sets);
        JvmSourceSet main = HandModels.Set("app", "main", false, new JvmSourceRoot(source, JvmSourceKind.MainJava)) with { Outputs = [app], Generators = [new(generated, ["proto"])] };
        JvmModule first = One("app", HandModels.Set("app", "jmh", false, new JvmSourceRoot(Made("app", "jmh"), JvmSourceKind.MainJava)) with { Outputs = [jmh] }, main);
        JvmModule second = One("beta", HandModels.Set("beta", "test", true, new JvmSourceRoot(source, JvmSourceKind.TestJava)));
        JvmModule failed = HandModels.Module("torn", torn, []) with { Problem = "its build file ends too soon" };
        try
        {
            foreach (JvmModule[] order in new[] { new[] { first, second, failed }, [failed, second, first] })
            {
                ExplorerTree tree = new();
                tree.Load(root, new WorkspaceSnapshot(1, root, JvmBuildSystem.Gradle, "build.gradle", HandModels.None, order));
                ExplorerNode Row(string path) => tree.Reveal(path)!;
                Assert.Equal((JvmFolder.Module, "module"), (Row(app).JvmFolder, Row(app).Detail));
                Assert.Equal((JvmFolder.Module, "module"), (Row(torn).JvmFolder, Row(torn).Detail));
                Assert.Equal((JvmFolder.SourceRoot, "sources"), (Row(source).JvmFolder, Row(source).Detail));
                Assert.Equal((JvmFolder.SourceRoot, "generated"), (Row(generated).JvmFolder, Row(generated).Detail));
                Assert.True(tree.IsOutput(Path.Combine(jmh, "A.class")));
                Assert.True(tree.IsOutput(Path.Combine(app, "build", "x")));
                Assert.False(tree.IsOutput(app));
                Assert.False(tree.IsOutput(source));
            }
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    /// <summary>Project Structure says which compilations differ and what is not known, lists a folder once with what it is to each set, and a dependency for
    /// what the model says it is; it keeps to the model it was opened on, and asks for no answers.</summary>
    [AvaloniaFact]
    public async Task ProjectStructureSaysWhatDiffersAndWhatIsNotKnown()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(Shop, held: true);
        string root = on.Root, both = Path.Combine(root, "both");
        JvmSourceSet main = HandModels.Set("app", "main", false, new JvmSourceRoot(both, JvmSourceKind.MainJava)) with
        {
            CompileClasspath = [new(Path.Combine(root, "core.jar"), null, "core:main") { Target = TestKeys.Set("core:main") }, new(Path.Combine(root, "util.jar"), null, "util:main") { Unresolved = "2 modules are called util" }],
        };
        JvmModule mixed = HandModels.Module("app", root, [main, HandModels.Set("app", "test", true, new JvmSourceRoot(both, JvmSourceKind.TestJava)), HandModels.Set("app", "jmh", false, Java(root, "jmh"))],
            set => set.Name == "jmh" ? null : new() { Release = set.IsTest ? 21 : 17 });
        JvmModule unknown = HandModels.Module("odd", Path.Combine(root, "odd"), [HandModels.Set("odd", "main", false, Java(root, "odd", "src"))], _ => null) with { CompileToolchain = HandModels.None };
        WorkspaceSnapshot snapshot = on.Snapshot with { Modules = [mixed, unknown] };

        ProjectStructureDialog dialog = new(root, snapshot);
        Assert.Contains("Mixed: app (main 17, jmh unknown and test 21) and odd unknown", dialog.Shown);
        dialog.Page = ProjectStructureDialog.ModulesPage;
        Assert.Contains("Mixed: main 17, jmh unknown and test 21", dialog.Shown);
        Assert.Equal(1, dialog.Shown.Count(text => text == "both"));
        Assert.Contains("Sources, Tests", dialog.Shown);
        Assert.Contains("Sources of jmh", dialog.Shown);
        dialog.ModuleTab = ProjectStructureDialog.DependenciesTab;
        Assert.Contains("core:main", dialog.Shown);
        Assert.Contains("util:main (unresolved: 2 modules are called util)", dialog.Shown);
        ProjectStructureDialog other = new(root, snapshot, ProjectStructureDialog.ModulesPage, "odd");
        Assert.Contains("Unknown", other.Shown);

        // Another import lands while it is open: it goes on with what it shows.
        await on.ReadAgainAsync(had => had with { Modules = [unknown] });
        dialog.ModuleTab = ProjectStructureDialog.PathsTab;
        Assert.Equal("app", dialog.SelectedModule);
        Assert.Null(snapshot.ReadyQueries);
    }
}
