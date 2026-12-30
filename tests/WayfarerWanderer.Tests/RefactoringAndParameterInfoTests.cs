using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Item 5 Step 5a: the user-facing refactoring actions (Optimize Imports, Extract Method,
/// Introduce Variable/Constant/Field/Parameter, Inline, Refactor This) asking the language server for
/// code actions of their kind and applying them as one undo step, and Parameter Info's card over the
/// call with the active parameter in bold.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RefactoringAndParameterInfoTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string RunSource = "class Main {\n    int run() {\n        int value = 40 + 2;\n        return value;\n    }\n}\n";
    private const string CallSource = "class Main {\n    int add(int a, int b) { return a + b; }\n    int run() { return add(1, 2); }\n}\n";

    [AvaloniaFact]
    public async Task EveryRefactoringActionIsRegisteredPlacedFindableInTheContextMenuAndGreyedWithNoFile()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            (string Id, string Title, string Menu)[] expected =
            [
                (A.OptimizeUsings, "Optimize Imports", "Code"),
                (A.ExtractMethod, "Extract Method", "Refactor"),
                (A.IntroduceVariable, "Introduce Variable", "Refactor"),
                (A.IntroduceConstant, "Introduce Constant", "Refactor"),
                (A.IntroduceField, "Introduce Field", "Refactor"),
                (A.IntroduceParameter, "Introduce Parameter", "Refactor"),
                (A.Inline, "Inline", "Refactor"),
                (A.RefactorThis, "Refactor This…", "Refactor"),
                (A.ParameterInfo, "Parameter Info", "Code"),
            ];
            foreach ((string id, string title, string menu) in expected)
            {
                Assert.NotNull(window.Actions.Registry[id]);
                Assert.Equal(title, window.Actions.Registry[id]!.Title);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path.StartsWith(menu, StringComparison.Ordinal));
                Assert.Contains(window.Actions.Find(title), action => action.Id == id);
                Assert.Equal(Refusals.NoFile, window.Actions.Registry.WhyNot(id, window.Actions.Registry.Context()));
            }
            Assert.Equal("app.code.introduceConstant", A.IntroduceConstant);
            Assert.Contains(AppActions.Keymap(Passenger.Editor.KeymapPreset.IntelliJ, new Dictionary<string, string[]>()).ShortcutsFor(A.IntroduceConstant), s => s.Second is null);

            string root = TestFolders.Create("wayfarer-refactor-menu-");
            try
            {
                string java = Path.Combine(root, "Main.java");
                File.WriteAllText(java, RunSource);
                window.OpenSource(java);
                window.Editor.Focus();
                Assert.True(window.RunFromMenu(A.ShowContextMenu));
                ContextMenu menu = Assert.IsType<ContextMenu>(window.OpenContextMenu);
                List<string> headers = [];
                void Collect(object? items)
                {
                    if (items is not System.Collections.IEnumerable entries) return;
                    foreach (object? entry in entries)
                    {
                        if (entry is MenuItem item && item.Header is string header) headers.Add(header);
                        if (entry is MenuItem sub) Collect(sub.Items);
                    }
                }
                Collect(menu.ItemsSource);
                foreach ((string _, string title, string _) in expected)
                {
                    Assert.Contains(title, headers);
                }
                menu.Close();
            }
            finally
            {
                TestFolders.Delete(root);
            }
        }
        finally
        {
            window.Close();
        }
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task OptimizeImportsInTheEditorAppliesAsOneUndoStep()
    {
        const string source = "import java.util.List;\nimport java.util.ArrayList;\nclass Main { List<String> xs; }\n";
        await WithWindowAsync(source, async (window, root, java) =>
        {
            string? only = null;
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                if (method == "textDocument/codeAction")
                {
                    only = request.GetProperty("params").GetProperty("context").GetProperty("only")[0].GetString();
                    return Task.FromResult<JsonElement?>(Json($$"""
                        [{ "title": "Organize imports", "kind": "source.organizeImports",
                           "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" } ] } } }]
                        """));
                }
                return Task.FromResult<JsonElement?>(null);
            });
            window.Editor.Select(new TextRange(0, 0));
            await window.RunRefactoringAsync("optimize_imports");
            Assert.Equal("source.organizeImports", only);
            Assert.Equal("import java.util.ArrayList;\nclass Main { List<String> xs; }\n", window.Editor.Document.Snapshot.ToString());
            window.Editor.Document.Undo();
            Assert.Equal(source, window.Editor.Document.Snapshot.ToString());
        });
    }

    [AvaloniaFact]
    public async Task OptimizeImportsOverAnExplorerFolderAsksFirstThenOptimizesEveryFile()
    {
        string root = TestFolders.Create("wayfarer-optimize-folder-");
        WorkspaceTrust.Trust(root);
        try
        {
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />");
            string a = Path.Combine(sub, "A.java");
            string b = Path.Combine(sub, "B.java");
            File.WriteAllText(a, "import java.util.List;\nclass A {}\n");
            File.WriteAllText(b, "import java.util.List;\nclass B {}\n");
            EditorWindow window = EditorApplication.CreateWindow(null);
            window.Width = 1000;
            window.Height = 700;
            window.Show();
            try
            {
                await window.OpenWorkspaceAsync(root, Cancel);
                window.ToolDock.Show(ToolWindowIds.Explorer);
                TestLanguageSession.Install(window, root, responder: (method, request, _) =>
                {
                    if (method == "textDocument/codeAction")
                    {
                        string fileUri = request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!;
                        return Task.FromResult<JsonElement?>(Json($$"""
                            [{ "title": "Organize imports", "kind": "source.organizeImports",
                               "edit": { "changes": { "{{fileUri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" } ] } } }]
                            """));
                    }
                    return Task.FromResult<JsonElement?>(null);
                });
                Assert.True(window.Explorer.Reveal(a));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var folder = window.Explorer.Tree.Rows.Single(r => r.Name == "sub");
                window.Explorer.RowList.SelectedItem = folder;
                window.Explorer.FocusRows();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(window.Actions.Registry.WhyNot(A.OptimizeUsings, window.Actions.Registry.Context()));

                string? asked = null;
                window.ConfirmOptimizeImports = message => { asked = message; return Task.FromResult(false); };
                await window.RunRefactoringAsync("optimize_imports", window.Actions.Registry.Context());
                Assert.Contains("2", asked ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("import java.util.List;", File.ReadAllText(a), StringComparison.Ordinal);
                Assert.Equal("Optimize Imports cancelled", window.StatusText);

                window.ConfirmOptimizeImports = message => { asked = message; return Task.FromResult(true); };
                await window.RunRefactoringAsync("optimize_imports", window.Actions.Registry.Context());
                Assert.DoesNotContain("import java.util.List;", File.ReadAllText(a), StringComparison.Ordinal);
                Assert.DoesNotContain("import java.util.List;", File.ReadAllText(b), StringComparison.Ordinal);
                Assert.Contains("Optimized imports in 2 files", window.StatusText);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task ExtractMethodAppliesAsOneUndoStepAndStartsInlineRenameOnTheNewName()
    {
        await WithWindowAsync(RunSource, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
            {
                if (method == "textDocument/codeAction")
                {
                    return Task.FromResult<JsonElement?>(Json($$"""
                        [{ "title": "Extract to method", "kind": "refactor.extract.function",
                           "edit": { "changes": { "{{uri}}": [
                             { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "extracted()" },
                             { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int extracted() { return 40 + 2; }\n" } ] } } }]
                        """));
                }
                if (method == "textDocument/documentHighlight")
                {
                    return Task.FromResult<JsonElement?>(Highlights(window.Editor.Document.Snapshot, "extracted"));
                }
                return Task.FromResult<JsonElement?>(null);
            });
            int expr = RunSource.IndexOf("40 + 2", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(expr, 6));
            await window.RunRefactoringAsync("extract_method");
            Assert.Contains("extracted()", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            await Wait.UntilAsync(() => window.IsRenamingInline);
            Assert.Contains("extracted", window.Editor.SnippetPlaces!.Select(r => window.Editor.Document.Snapshot.GetText(r)));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.IsRenamingInline);
            window.Editor.Document.Undo();
            Assert.Equal(RunSource, window.Editor.Document.Snapshot.ToString());
        });
    }

    [AvaloniaFact]
    public async Task IntroduceVariableAppliesAsOneUndoStepAndStartsInlineRename()
    {
        await IntroduceAsync("extract_variable", "Extract to local variable", "refactor.extract.variable",
            """
            [{ "title": "Extract to local variable", "kind": "refactor.extract.variable",
                "edit": { "changes": { "URI": [
                  { "range": { "start": { "line": 2, "character": 8 }, "end": { "line": 2, "character": 20 } }, "newText": "int local = " },
                  { "range": { "start": { "line": 3, "character": 15 }, "end": { "line": 3, "character": 20 } }, "newText": "local" } ] } } }]
            """,
            "int local = 40 + 2;", "local");
    }

    [AvaloniaFact]
    public async Task IntroduceConstantAppliesAndStartsInlineRename()
    {
        await IntroduceAsync("extract_constant", "Extract to constant", "refactor.extract.constant",
            """
            [{ "title": "Extract to constant", "kind": "refactor.extract.constant",
                "edit": { "changes": { "URI": [
                  { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    static final int VALUE = 42;\n" },
                  { "range": { "start": { "line": 2, "character": 15 }, "end": { "line": 2, "character": 17 } }, "newText": "VALUE" } ] } } }]
            """,
            "static final int VALUE = 42;", "VALUE", source: "class Main {\n    int run() {\n        return 42;\n    }\n}\n", select: "42");
    }

    [AvaloniaFact]
    public async Task IntroduceFieldAppliesAndStartsInlineRename()
    {
        await IntroduceAsync("extract_field", "Extract to field", "refactor.extract.field",
            """
            [{ "title": "Extract to field", "kind": "refactor.extract.field",
                "edit": { "changes": { "URI": [
                  { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int extractedField;\n" },
                  { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "extractedField" } ] } } }]
            """,
            "int extractedField;", "extractedField");
    }

    [AvaloniaFact]
    public async Task IntroduceParameterAppliesAndStartsInlineRename()
    {
        await IntroduceAsync("introduce_parameter", "Introduce parameter", "refactor.introduce.parameter",
            """
            [{ "title": "Introduce parameter", "kind": "refactor.introduce.parameter",
                "edit": { "changes": { "URI": [
                  { "range": { "start": { "line": 1, "character": 8 }, "end": { "line": 1, "character": 13 } }, "newText": "run(int value)" },
                  { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "value" } ] } } }]
            """,
            "run(int value)", "value",
            source: "class Main {\n    int run() {\n        int other = 40 + 2;\n        return other;\n    }\n}\n", select: "40 + 2");
    }

    [AvaloniaFact]
    public async Task InlineAppliesAsOneUndoStepWithoutStartingRename()
    {
        const string source = "class Main {\n    int run() {\n        int value = 40 + 2;\n        return value;\n    }\n}\n";
        await WithWindowAsync(source, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? Json($$"""
                    [{ "title": "Inline variable 'value'", "kind": "refactor.inline",
                       "edit": { "changes": { "{{uri}}": [
                         { "range": { "start": { "line": 2, "character": 0 }, "end": { "line": 3, "character": 0 } }, "newText": "" },
                         { "range": { "start": { "line": 3, "character": 15 }, "end": { "line": 3, "character": 20 } }, "newText": "40 + 2" } ] } } }]
                    """) : null));
            int at = source.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(at, 5));
            await window.RunRefactoringAsync("inline");
            Assert.Equal("class Main {\n    int run() {\n        return 40 + 2;\n    }\n}\n", window.Editor.Document.Snapshot.ToString());
            Assert.False(window.IsRenamingInline);
            window.Editor.Document.Undo();
            Assert.Equal(source, window.Editor.Document.Snapshot.ToString());
        });
    }

    [AvaloniaFact]
    public async Task SeveralMatchesOpenAChooserAndTheChosenOneApplies()
    {
        await WithWindowAsync(RunSource, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? Json($$"""
                    [{ "title": "Extract to method", "kind": "refactor.extract.function",
                       "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "first()" } ] } } },
                     { "title": "Extract method 'second'", "kind": "refactor.extract.function",
                       "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "second()" } ] } } }]
                    """) : null));
            int expr = RunSource.IndexOf("40 + 2", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(expr, 6));
            await window.RunRefactoringAsync("extract_method");
            RefactorPopup popup = Assert.IsType<RefactorPopup>(window.RefactorPopupShown);
            Assert.Equal(["Extract method 'second'", "Extract to method"], popup.Rows.Select(c => c.Title));
            popup.Selected = popup.Rows.Single(c => c.Title == "Extract method 'second'");
            popup.Choose();
            await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString().Contains("second()", StringComparison.Ordinal));
            Assert.DoesNotContain("first()", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        });
    }

    [AvaloniaFact]
    public async Task RefactorThisListsRenameFirstThenEveryRefactoring()
    {
        await WithWindowAsync(RunSource, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
            {
                if (method == "textDocument/codeAction")
                {
                    return Task.FromResult<JsonElement?>(Json($$"""
                        [{ "title": "Fix the package", "kind": "quickfix",
                           "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "//" } ] } } },
                         { "title": "Extract to local variable", "kind": "refactor.extract.variable",
                           "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "local" } ] } } },
                         { "title": "Inline variable 'value'", "kind": "refactor.inline",
                           "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 3, "character": 15 }, "end": { "line": 3, "character": 20 } }, "newText": "40 + 2" } ] } } }]
                        """));
                }
                if (method == "textDocument/documentHighlight")
                {
                    return Task.FromResult<JsonElement?>(Highlights(window.Editor.Document.Snapshot, "value"));
                }
                return Task.FromResult<JsonElement?>(null);
            });
            int at = RunSource.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(at + 1, 0));
            await window.ShowRefactorThisAsync();
            RefactorPopup popup = Assert.IsType<RefactorPopup>(window.RefactorPopupShown);
            Assert.StartsWith("Rename", popup.Rows[0].Title, StringComparison.Ordinal);
            Assert.Equal(["Extract to local variable", "Inline variable 'value'"], popup.Rows.Skip(1).Select(c => c.Title));
            popup.Selected = popup.Rows[0];
            popup.Choose();
            await Wait.UntilAsync(() => window.IsRenamingInline);
        });
    }

    [AvaloniaFact]
    public async Task NoMatchingRefactoringSaysSoInTheStatusBar()
    {
        await WithWindowAsync(RunSource, async (window, root, _) =>
        {
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? Json("[]") : null));
            await window.RunRefactoringAsync("extract_method");
            Assert.Equal("No Extract Method refactoring is available here", window.StatusText);
            Assert.Null(window.RefactorPopupShown);
        });
    }

    [AvaloniaFact]
    public async Task ManyOverloadsKeepTheChosenRowInViewAndGiveCompletionItsSide()
    {
        await WithParameterInfoAsync(stringLabels: true, window =>
        {
            ParameterInfoCard card = new(window.Editor);
            var signatures = Enumerable.Range(0, 40).Select(i => new { label = $"call(Type{i} value)" });
            JsonElement help = JsonSerializer.SerializeToElement(new { signatures, activeSignature = 20 });
            window.UpdateLayout();
            card.Show(help, CallSource.IndexOf("1, 2", StringComparison.Ordinal));
            try
            {
                Assert.Contains("call(Type20 value)", card.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("call(Type0 value)", card.Text, StringComparison.Ordinal);
                card.Step(12);
                Assert.Contains("call(Type32 value)", card.Text, StringComparison.Ordinal);
                card.FollowCompletion(0);
                Assert.True(card.IsOpen);
                double below = Canvas.GetTop(card.Frame);
                card.FollowCompletion(double.MaxValue);
                Assert.True(card.IsOpen);
                Assert.True(Canvas.GetTop(card.Frame) + card.Frame.DesiredSize.Height < below);
            }
            finally
            {
                card.Close();
            }
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task ParameterInfoShowsTheActiveParameterInBoldForStringLabelsAndStepsOverloads()
    {
        await WithParameterInfoAsync(stringLabels: true, async window =>
        {
            int open = CallSource.IndexOf("add(1", StringComparison.Ordinal) + 4;
            window.Editor.Select(new TextRange(open, 0));
            await window.ShowParameterInfoAsync();
            ParameterInfoCard card = await SettledCard(window);
            Assert.Equal(2, card.Signatures.Count);
            Assert.Contains("add(int a, int b)", card.Signatures);
            Assert.Equal(0, card.ActiveParameter);
            Assert.Equal("int a", card.ActiveParameterLabel);
            Assert.Equal("int a", card.BoldParameterText);
            Assert.Contains("add(long a, long b)", card.Text, StringComparison.Ordinal);

            card.Step(1);
            Assert.Equal(1, card.ChosenOverload);
            Assert.Equal("long a", card.BoldParameterText);
            card.Step(-1);
            Assert.Equal(0, card.ChosenOverload);

            // The caret moving past the comma updates the bold parameter (re-asked as a retrigger).
            int comma = CallSource.IndexOf(',', CallSource.IndexOf("add(1", StringComparison.Ordinal)) + 2;
            window.Editor.Select(new TextRange(comma, 0));
            await Wait.UntilAsync(() => window.ParameterInfoShown is { ActiveParameter: 1 });
            Assert.Equal("int b", window.ParameterInfoShown!.BoldParameterText);

            // Up/Down step through the overloads while the card shows.
            window.Editor.Focus();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal(1, window.ParameterInfoShown!.ChosenOverload);
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Assert.Equal(0, window.ParameterInfoShown.ChosenOverload);

            // Escape closes it.
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.ParameterInfoShown);

            // Reopened, leaving the parentheses closes it.
            window.Editor.Select(new TextRange(CallSource.IndexOf("add(1", StringComparison.Ordinal) + 5, 0));
            await window.ShowParameterInfoAsync();
            await SettledCard(window);
            window.Editor.Select(new TextRange(0, 0));
            await Wait.UntilAsync(() => window.ParameterInfoShown is null);
        });
    }

    /// <summary>With the card or the completion list open, Escape while the code map's edge is dragged puts the map back and leaves it; the next closes it.</summary>
    [AvaloniaFact]
    public async Task EscapeEndsADragBeforeItClosesACardOrAList()
    {
        await WithParameterInfoAsync(stringLabels: true, async window =>
        {
            Passenger.Editor.CodeEditor editor = window.Editor;
            editor.ShowCodeMap = true;
            StickyLinesTests.Settle(window);
            double width = editor.CodeMapWidth;
            Point edge = editor.TranslatePoint(new Point(editor.CodeMapArea.X + 1, editor.CodeMapArea.Center.Y), window)!.Value;
            editor.Focus();
            editor.Select(new TextRange(CallSource.IndexOf("add(1", StringComparison.Ordinal) + 4, 0));
            window.MouseDown(edge, MouseButton.Left);
            window.MouseMove(edge - new Vector(30, 0), RawInputModifiers.LeftMouseButton);
            Assert.Equal(width + 30, editor.CodeMapWidth);
            await window.ShowParameterInfoAsync();
            await SettledCard(window);
            Assert.Equal((width + 30, true), (editor.CodeMapWidth, Passenger.Editor.HeldDrag.IsUnderWay(editor)));

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(width, editor.CodeMapWidth);
            Assert.NotNull(window.ParameterInfoShown);
            window.MouseUp(edge - new Vector(30, 0), MouseButton.Left);
            Assert.Equal(width, editor.CodeMapWidth);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.ParameterInfoShown);

            // The completion list likewise.
            window.MouseDown(edge, MouseButton.Left);
            window.MouseMove(edge - new Vector(30, 0), RawInputModifiers.LeftMouseButton);
            window.Completion.Show([new CompletionChoice(default, "add", "int", "add", "0", 2, 0)], new Point(200, 200), 20);
            Assert.True(window.Completion.IsOpen);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(width, editor.CodeMapWidth);
            Assert.True(window.Completion.IsOpen);
            window.MouseUp(edge - new Vector(30, 0), MouseButton.Left);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.Completion.IsOpen);
        });
    }

    [AvaloniaFact]
    public async Task ParameterInfoShowsTheActiveParameterInBoldForRangeLabels()
    {
        await WithParameterInfoAsync(stringLabels: false, async window =>
        {
            int open = CallSource.IndexOf("add(1", StringComparison.Ordinal) + 4;
            window.Editor.Select(new TextRange(open, 0));
            await window.ShowParameterInfoAsync();
            ParameterInfoCard card = await SettledCard(window);
            Assert.Equal("int a", card.BoldParameterText);
            int comma = CallSource.IndexOf(',', CallSource.IndexOf("add(1", StringComparison.Ordinal)) + 2;
            window.Editor.Select(new TextRange(comma, 0));
            await Wait.UntilAsync(() => window.ParameterInfoShown is { ActiveParameter: 1 });
            Assert.Equal("int b", window.ParameterInfoShown!.BoldParameterText);
        });
    }

    [AvaloniaFact]
    public async Task ParameterInfoOnTypingFollowsTheSetting()
    {
        string root = TestFolders.Create("wayfarer-param-typing-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {\n    int add(int a, int b) { return a + b; }\n    int run() { return add; }\n}\n");
            window.OpenSource(java);
            InstallParameterInfo(window, root, CallSource);
            window.SettingsKept.Update(s => s with { ParameterInfoOnTyping = false });
            try
            {
                int at = window.Editor.Document.Snapshot.ToString().IndexOf("return add;", StringComparison.Ordinal) + "return add".Length;
                window.Editor.Select(new TextRange(at, 0));
                window.Editor.Focus();
                window.KeyTextInput("(");
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "a card wrongly shown would have come", Cancel);
                Dispatcher.UIThread.RunJobs();
                Assert.Null(window.ParameterInfoShown);

                window.SettingsKept.Update(s => s with { ParameterInfoOnTyping = true });
                window.KeyTextInput(",");
                await Wait.UntilAsync(() => window.ParameterInfoShown is not null);
            }
            finally
            {
                window.SettingsKept.Update(_ => new WayfarerWanderer.App.Shell.Settings.AppSettings());
            }
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to ask the Java server about Optimize Imports and Extract Method.")]
    public async Task JdtLsOptimizeImportsAndExtractMethodApplyCleanly()
    {
        CancellationToken cancel = Cancel;
        string root = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(root);
        string java = Path.Combine(root, "library", "src", "main", "java", "example", "Prefix.java");
        const string Source = "package example;\n\nimport java.util.ArrayList;\n\npublic final class Prefix {\n    public static int value() {\n        return 40 + 2;\n    }\n}\n";
        await File.WriteAllTextAsync(java, Source, cancel);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        JvmLanguageClient? server = null;
        try
        {
            WorkspaceSnapshot snapshot = (await session.RefreshAsync(root, cancel))!;
            server = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            await server.WaitUntilReadyAsync(cancel);
            string uri = new Uri(java).AbsoluteUri;
            await server.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "java", version = 1, text = Source } }, cancel);
            TextSnapshot text = TextSnapshot.From(Source);

            async Task<string> ApplyOneAsync(string[] only, object range, string what)
            {
                JsonElement answer = await server!.RequestAsync("textDocument/codeAction",
                    new { textDocument = new { uri }, range, context = new { diagnostics = Array.Empty<object>(), only, triggerKind = 1 } }, cancel);
                IReadOnlyList<QuickFix> fixes = QuickFixes.Parse(answer, java, text);
                Assert.True(fixes.Count > 0, $"{what}: {answer}");
                QuickFix chosen = fixes[0];
                if (chosen.Unresolved is { } unresolved)
                {
                    JsonElement resolved = await server.RequestAsync("codeAction/resolve", unresolved, cancel);
                    chosen = Assert.IsType<QuickFix>(QuickFixes.Resolved(chosen, resolved));
                }
                return text.Apply([.. chosen.Edits]).ToString();
            }

            string optimized = await ApplyOneAsync(["source.organizeImports"],
                new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } }, "Optimize Imports");
            Assert.DoesNotContain("ArrayList", optimized, StringComparison.Ordinal);

            int expr = Source.IndexOf("40 + 2", StringComparison.Ordinal);
            TextPosition start = text.GetPosition(expr), end = text.GetPosition(expr + 6);
            string extracted = await ApplyOneAsync(["refactor.extract.function", "refactor.extract", "refactor.extract.method"],
                new { start = new { line = start.Line, character = start.Column }, end = new { line = end.Line, character = end.Column } }, "Extract Method");
            Assert.NotEqual(Source, extracted);
            Assert.Contains("40 + 2", extracted, StringComparison.Ordinal);
        }
        finally
        {
            if (server is not null) await server.DisposeAsync();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
    }

    [AvaloniaFact]
    public async Task RefactorThisRunsThroughTheActionRegistry()
    {
        await WithWindowAsync(RunSource, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
            {
                if (method == "textDocument/codeAction")
                {
                    return Task.FromResult<JsonElement?>(Json($$"""
                        [{ "title": "Extract to local variable", "kind": "refactor.extract.variable",
                           "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 2, "character": 20 }, "end": { "line": 2, "character": 26 } }, "newText": "local" } ] } } }]
                        """));
                }
                if (method == "textDocument/documentHighlight")
                {
                    return Task.FromResult<JsonElement?>(Highlights(window.Editor.Document.Snapshot, "value"));
                }
                return Task.FromResult<JsonElement?>(null);
            });
            int at = RunSource.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(at + 1, 0));
            Assert.Null(window.Actions.Registry.Run(A.RefactorThis));
            await Wait.UntilAsync(() => window.RefactorPopupShown is not null);
            RefactorPopup popup = window.RefactorPopupShown!;
            Assert.StartsWith("Rename", popup.Rows[0].Title, StringComparison.Ordinal);
            Assert.Contains(popup.Rows, c => c.Title == "Extract to local variable");
        });
    }

    [AvaloniaFact]
    public async Task ParameterInfoShowsForAnUnfinishedCall()
    {
        const string source = "class Main {\n    int add(int a, int b) { return a + b; }\n    int run() { return add(1,\n}\n";
        await WithWindowAsync(source, async (window, root, _) =>
        {
            InstallParameterInfo(window, root, source);
            int at = source.IndexOf("add(1,", StringComparison.Ordinal) + "add(1,".Length;
            window.Editor.Select(new TextRange(at, 0));
            await window.ShowParameterInfoAsync();
            ParameterInfoCard card = await SettledCard(window);
            Assert.Equal(1, card.ActiveParameter);
            Assert.Equal("int b", card.BoldParameterText);
        });
    }

    [Fact]
    public void ParameterInfoCallRangeCoversAnUnfinishedCallAndNoCallAtAll()
    {
        TextSnapshot unfinished = TextSnapshot.From("class Main { int run() { return add(1,");
        int caret = unfinished.Length;
        (int open, int close) = EditorWindow.CallRange(unfinished, caret);
        Assert.Equal("class Main { int run() { return add(1,".IndexOf("add(", StringComparison.Ordinal) + 3, open);
        Assert.Equal(unfinished.Length, close);

        TextSnapshot plain = TextSnapshot.From("class Main {}\n");
        Assert.Equal((-1, -1), EditorWindow.CallRange(plain, 3));
    }

    [Fact]
    public void RepeatedParameterLabelsHighlightTheSecondOccurrence()
    {
        JsonElement help = Json("""
            { "signatures": [
                { "label": "add(int, int)", "parameters": [{ "label": "int" }, { "label": "int" }] } ],
              "activeParameter": 1 }
            """);
        var parsed = ParameterInfoCard.Parse(help, out _, out int active);
        Assert.Equal(1, active);
        Assert.Single(parsed);
        (int Start, int End, string Text)? first = ParameterInfoCard.ParameterSegment("add(int, int)", parsed[0].Parameters, 0);
        (int Start, int End, string Text)? second = ParameterInfoCard.ParameterSegment("add(int, int)", parsed[0].Parameters, 1);
        Assert.Equal(4, first!.Value.Start);
        Assert.Equal(9, second!.Value.Start);
        Assert.Equal(12, second.Value.End);
    }

    [Fact]
    public void MalformedParameterInfoJsonDoesNotThrowAndDefaultsTheActiveParameter()
    {
        JsonElement help = Json("""
            { "signatures": [
                { "label": 42, "parameters": [] },
                { "label": "add(int a)", "parameters": [{ "label": ["x", "y"] }, { "label": [2, 999] }, { "label": 42 }] } ],
              "activeSignature": { "nope": true }, "activeParameter": "bogus" }
            """);
        var parsed = ParameterInfoCard.Parse(help, out int activeSignature, out int activeParameter);
        Assert.Equal(0, activeSignature);
        Assert.Equal(0, activeParameter);
        Assert.Single(parsed);
        Assert.Null(ParameterInfoCard.ParameterSegment(parsed[0].Label, parsed[0].Parameters, 0));
        Assert.Null(ParameterInfoCard.ParameterSegment(parsed[0].Label, parsed[0].Parameters, 1));
        Assert.Null(ParameterInfoCard.ParameterSegment(parsed[0].Label, parsed[0].Parameters, 2));
    }

    [AvaloniaFact]
    public async Task OptimizeImportsOnOneExplorerFileOptimizesOnlyThatFile()
    {
        string root = TestFolders.Create("wayfarer-optimize-one-");
        WorkspaceTrust.Trust(root);
        try
        {
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />");
            string a = Path.Combine(sub, "A.java");
            string b = Path.Combine(sub, "B.java");
            File.WriteAllText(a, "import java.util.List;\nclass A {}\n");
            File.WriteAllText(b, "import java.util.List;\nclass B {}\n");
            EditorWindow window = EditorApplication.CreateWindow(null);
            window.Width = 1000;
            window.Height = 700;
            window.Show();
            try
            {
                await window.OpenWorkspaceAsync(root, Cancel);
                window.ToolDock.Show(ToolWindowIds.Explorer);
                TestLanguageSession.Install(window, root, responder: (method, request, _) =>
                {
                    if (method == "textDocument/codeAction")
                    {
                        string fileUri = request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!;
                        return Task.FromResult<JsonElement?>(Json($$"""
                            [{ "title": "Organize imports", "kind": "source.organizeImports",
                               "edit": { "changes": { "{{fileUri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" } ] } } }]
                            """));
                    }
                    return Task.FromResult<JsonElement?>(null);
                });
                Assert.True(window.Explorer.Reveal(a));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var row = window.Explorer.Tree.Rows.Single(r => r.Name == "A.java");
                window.Explorer.RowList.SelectedItem = row;
                window.Explorer.FocusRows();
                Dispatcher.UIThread.RunJobs();

                string? asked = null;
                window.ConfirmOptimizeImports = message => { asked = message; return Task.FromResult(true); };
                await window.RunRefactoringAsync("optimize_imports", window.Actions.Registry.Context());
                Assert.Contains("A.java", asked ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("import java.util.List;", File.ReadAllText(a), StringComparison.Ordinal);
                Assert.Contains("import java.util.List;", File.ReadAllText(b), StringComparison.Ordinal);
                Assert.Contains("Optimized imports in 1 file", window.StatusText);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task OptimizeImportsOverAFolderSkipsNoActionAndDirtyFiles()
    {
        string root = TestFolders.Create("wayfarer-optimize-skip-");
        WorkspaceTrust.Trust(root);
        try
        {
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />");
            string a = Path.Combine(sub, "A.java");
            string b = Path.Combine(sub, "B.java");
            string c = Path.Combine(sub, "C.java");
            File.WriteAllText(a, "import java.util.List;\nclass A {}\n");
            File.WriteAllText(b, "import java.util.List;\nclass B {}\n");
            File.WriteAllText(c, "import java.util.List;\nclass C {}\n");
            EditorWindow window = EditorApplication.CreateWindow(null);
            window.Width = 1000;
            window.Height = 700;
            window.Show();
            try
            {
                await window.OpenWorkspaceAsync(root, Cancel);
                window.ToolDock.Show(ToolWindowIds.Explorer);
                TestLanguageSession.Install(window, root, responder: (method, request, _) =>
                {
                    if (method == "textDocument/codeAction")
                    {
                        string fileUri = request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!;
                        if (fileUri.EndsWith("B.java", StringComparison.Ordinal))
                        {
                            return Task.FromResult<JsonElement?>(Json("[]"));
                        }
                        return Task.FromResult<JsonElement?>(Json($$"""
                            [{ "title": "Organize imports", "kind": "source.organizeImports",
                               "edit": { "changes": { "{{fileUri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" } ] } } }]
                            """));
                    }
                    return Task.FromResult<JsonElement?>(null);
                });
                // C stands open with unsaved typing: the batch must leave it (and its disk file) alone.
                window.OpenSource(c);
                Dispatcher.UIThread.RunJobs();
                window.Editor.Focus();
                window.KeyTextInput("//dirty\n");
                Assert.True(window.Editor.Document.IsModified);

                Assert.True(window.Explorer.Reveal(a));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var folder = window.Explorer.Tree.Rows.Single(r => r.Name == "sub");
                window.Explorer.RowList.SelectedItem = folder;
                window.Explorer.FocusRows();
                Dispatcher.UIThread.RunJobs();

                window.ConfirmOptimizeImports = _ => Task.FromResult(true);
                await window.RunRefactoringAsync("optimize_imports", window.Actions.Registry.Context());
                Assert.DoesNotContain("import java.util.List;", File.ReadAllText(a), StringComparison.Ordinal);
                Assert.Contains("import java.util.List;", File.ReadAllText(b), StringComparison.Ordinal);
                Assert.Contains("import java.util.List;", File.ReadAllText(c), StringComparison.Ordinal);
                Assert.Contains("//dirty", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
                Assert.Contains("Optimized imports in 1 file", window.StatusText);
                Assert.Contains("2 files skipped", window.StatusText);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task OptimizeImportsWorksOnAKotlinFileThroughTheFakeServer()
    {
        const string source = "import java.util.ArrayList\nclass Main {}\n";
        string root = TestFolders.Create("wayfarer-refactoring-kotlin-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            string kotlin = Path.Combine(root, "Main.kt");
            File.WriteAllText(kotlin, source);
            window.OpenSource(kotlin);
            Dispatcher.UIThread.RunJobs();
            string uri = new Uri(kotlin).AbsoluteUri;
            TestLanguageSession.Install(window, root, language: "kotlin", responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? Json($$"""
                    [{ "title": "Organize imports", "kind": "source.organizeImports",
                       "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "" } ] } } }]
                    """) : null));
            await window.RunRefactoringAsync("optimize_imports");
            Assert.Equal("class Main {}\n", window.Editor.Document.Snapshot.ToString());
            window.Editor.Document.Undo();
            Assert.Equal(source, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task WhyNotSaysWhenTheServerOffersNoParameterInfoOrCodeActions()
    {
        await WithWindowAsync(RunSource, async (window, root, _) =>
        {
            TestLanguageSession.Install(window, root, hasSignatureHelp: false, hasCodeActions: false);
            Assert.Equal("This language server does not provide parameter info",
                window.Actions.Registry.WhyNot(A.ParameterInfo, window.Actions.Registry.Context()));
            Assert.Contains("is not offered by this language server",
                window.Actions.Registry.WhyNot(A.ExtractMethod, window.Actions.Registry.Context()), StringComparison.Ordinal);
        });
    }

    // ---- helpers ------------------------------------------------------------------------------------

    private static async Task IntroduceAsync(string normalized, string title, string kind, string actionsJson, string expected, string newName,
        string source = RunSource, string? select = null)
    {
        await WithWindowAsync(source, async (window, root, java) =>
        {
            string uri = new Uri(java).AbsoluteUri;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
            {
                if (method == "textDocument/codeAction")
                {
                    return Task.FromResult<JsonElement?>(Json(actionsJson.Replace("\"URI\"", JsonSerializer.Serialize(uri))));
                }
                if (method == "textDocument/documentHighlight")
                {
                    return Task.FromResult<JsonElement?>(Highlights(window.Editor.Document.Snapshot, newName));
                }
                return Task.FromResult<JsonElement?>(null);
            });
            string needle = select ?? "40 + 2";
            int at = source.IndexOf(needle, StringComparison.Ordinal);
            window.Editor.Select(new TextRange(at, needle.Length));
            await window.RunRefactoringAsync(normalized);
            Assert.Contains(expected, window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            await Wait.UntilAsync(() => window.IsRenamingInline);
            Assert.Contains(newName, window.Editor.SnippetPlaces!.Select(r => window.Editor.Document.Snapshot.GetText(r)));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.IsRenamingInline);
            window.Editor.Document.Undo();
            Assert.Equal(source, window.Editor.Document.Snapshot.ToString());
            _ = (title, kind);
        });
    }

    private static async Task WithWindowAsync(string source, Func<EditorWindow, string, string, Task> body)
    {
        string root = TestFolders.Create("wayfarer-refactoring-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            await body(window, root, java);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    private static async Task WithParameterInfoAsync(bool stringLabels, Func<EditorWindow, Task> body)
    {
        string root = TestFolders.Create("wayfarer-parameter-info-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, CallSource);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            InstallParameterInfo(window, root, CallSource, stringLabels);
            await body(window);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    private static void InstallParameterInfo(EditorWindow window, string root, string source, bool stringLabels = true)
    {
        TestLanguageSession.Install(window, root, responder: (method, request, _) =>
        {
            if (method != "textDocument/signatureHelp")
            {
                return Task.FromResult<JsonElement?>(null);
            }
            JsonElement position = request.GetProperty("params").GetProperty("position");
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            string written = snapshot.ToString();
            int atCall = written.IndexOf("add(1", StringComparison.Ordinal);
            int call = atCall >= 0 ? atCall : written.LastIndexOf("add(", StringComparison.Ordinal);
            int comma = call >= 0 ? written.IndexOf(',', call) : -1;
            int offset = snapshot.GetOffset(new TextPosition(position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32()));
            int active = offset > comma ? 1 : 0;
            if (stringLabels)
            {
                return Task.FromResult<JsonElement?>(Json($$"""
                    { "signatures": [
                        { "label": "add(int a, int b)", "parameters": [{ "label": "int a" }, { "label": "int b" }] },
                        { "label": "add(long a, long b)", "parameters": [{ "label": "long a" }, { "label": "long b" }] } ],
                      "activeSignature": 0, "activeParameter": {{active}} }
                    """));
            }
            return Task.FromResult<JsonElement?>(Json($$"""
                { "signatures": [
                    { "label": "add(int a, int b)", "parameters": [{ "label": [4, 9] }, { "label": [11, 16] }] } ],
                  "activeSignature": 0, "activeParameter": {{active}} }
                """));
        });
    }

    private static JsonElement Highlights(TextSnapshot text, string name)
    {
        string written = text.ToString();
        List<object> places = [];
        for (int at = written.IndexOf(name, StringComparison.Ordinal); at >= 0; at = written.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            TextPosition start = text.GetPosition(at), end = text.GetPosition(at + name.Length);
            places.Add(new
            {
                range = new
                {
                    start = new { line = start.Line, character = start.Column },
                    end = new { line = end.Line, character = end.Column },
                },
                kind = 1,
            });
        }
        return JsonSerializer.SerializeToElement(places);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task<ParameterInfoCard> SettledCard(EditorWindow window)
    {
        await Wait.UntilAsync(() => window.ParameterInfoShown is not null);
        return window.ParameterInfoShown!;
    }

}
