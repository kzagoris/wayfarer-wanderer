using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How to fix a squiggle, where it is read: the server's fix under the problem in its card, all its actions under
/// the caret on Show Context Actions, each applied to the open file as one undo step; and the error stripe's marks saying
/// what they stand for on hover.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class QuickFixTests
{
    private const string Source = "class Main {\n    int x = missing;\n    int unused;\n}\n";

    [AvaloniaFact]
    public async Task TheCardOffersTheServersFixUnderTheProblemAndAppliesItAsOneUndoStep()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-quick-fix-card-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            List<TextRange> asked = [];
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                switch (method)
                {
                    case "textDocument/codeAction":
                        JsonElement range = request.GetProperty("params").GetProperty("range");
                        TextSnapshot snapshot = window.Editor.Document.Snapshot;
                        asked.Add(TextRange.FromBounds(
                            snapshot.GetOffset(new TextPosition(range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("character").GetInt32())),
                            snapshot.GetOffset(new TextPosition(range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("character").GetInt32()))));
                        return Task.FromResult<JsonElement?>(Answer(java, Path.Combine(root, "Other.java")));
                    default:
                        return Task.FromResult<JsonElement?>(null);
                }
            });
            int at = window.Editor.Document.Snapshot.GetOffset(new TextPosition(1, 14));

            Assert.True(await window.ShowQuickDocAtAsync(at, window.Editor.PointOf(at), sticky: false, startServer: false));
            await Settled(() => window.QuickDocCard.Fixes.Count > 0);
            // Asked over the problem; the fixes Wayfarer can apply, the preferred one offered by name.
            Assert.Equal([window.QuickDocCard.Problems[0].Range], asked);
            Assert.Equal(["Create local variable 'missing'", "Create field 'missing'", "Create class 'missing'", "Extract to constant", "Generate constructors..."],
                window.QuickDocCard.Fixes.Select(f => f.Title));
            Assert.Equal("Create local variable 'missing'", window.QuickDocCard.OfferedFix?.Title);
            Button offered = Link(window, "Create local variable 'missing'");
            Assert.NotNull(Link(window, "More actions…"));
            Save(window, "quick-fix-card.png");

            offered.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.QuickDocCard.IsOpen);
            Assert.Equal("class Main {\n    int missing;\n    int x = missing;\n    int unused;\n}\n", window.Editor.Document.Snapshot.ToString());
            Assert.Equal("Create local variable 'missing'", window.StatusText);

            window.Editor.Document.Undo();
            Assert.Equal(Source, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AFixOfferedWithoutItsEditIsResolvedWhenChosenAndIgnoringTheProblemIsNeverOffered()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-quick-fix-resolve-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            string uri = new Uri(java).AbsoluteUri;
            // As JDT LS answers a client that resolves: no edits yet, each action's data to hand back for them.
            JsonElement actions = JsonDocument.Parse("""
                [ { "title": "Create local variable 'missing'", "kind": "quickfix", "isPreferred": true, "data": { "rid": "1", "pid": "0" } },
                  { "title": "Ignore compiler problem(s)", "kind": "quickfix", "data": { "rid": "1", "pid": "1" } },
                  { "title": "Generate constructors...", "kind": "source", "command": { "title": "Generate", "command": "java.action.generateConstructorsPrompt" } } ]
                """).RootElement.Clone();
            List<string> resolved = [];
            Func<JsonElement, JsonElement> resolve = _ => JsonDocument.Parse($$"""
                { "title": "Create local variable 'missing'", "kind": "quickfix",
                  "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int missing;\n" } ] } } }
                """).RootElement.Clone();
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                switch (method)
                {
                    case "textDocument/codeAction":
                        return Task.FromResult<JsonElement?>(actions);
                    case "codeAction/resolve":
                        JsonElement action = request.GetProperty("params");
                        resolved.Add(action.GetProperty("title").GetString()!);
                        return Task.FromResult<JsonElement?>(resolve(action));
                    default:
                        return Task.FromResult<JsonElement?>(null);
                }
            });
            int at = window.Editor.Document.Snapshot.GetOffset(new TextPosition(1, 14));

            Assert.True(await window.ShowQuickDocAtAsync(at, window.Editor.PointOf(at), sticky: false, startServer: false));
            await Settled(() => window.QuickDocCard.Fixes.Count > 0);
            Assert.Equal(["Create local variable 'missing'", "Generate constructors..."], window.QuickDocCard.Fixes.Select(f => f.Title));
            // Nothing is resolved until a fix is chosen.
            Assert.Empty(resolved);

            Link(window, "Create local variable 'missing'").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settled(() => window.StatusText == "Create local variable 'missing'");
            Assert.Equal(["Create local variable 'missing'"], resolved);
            Assert.Equal("class Main {\n    int missing;\n    int x = missing;\n    int unused;\n}\n", window.Editor.Document.Snapshot.ToString());

            // A resolved fix that changes another file is previewed first: declined, nothing is applied anywhere.
            window.Editor.Document.Undo();
            string other = Path.Combine(root, "Other.java");
            File.WriteAllText(other, "class Other {}\n");
            resolve = _ => JsonDocument.Parse($$"""
                { "title": "Create local variable 'missing'",
                  "edit": { "changes": { "{{new Uri(other).AbsoluteUri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "x" } ] } } }
                """).RootElement.Clone();
            QuickFix again = (await window.QuickFixesAsync(java, window.Editor.Document, new TextRange(at, 0), window.ProblemsAt(at), startServer: false,
                TestContext.Current.CancellationToken))[0];
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(false); };
            Assert.False(await window.ApplyQuickFixAsync(again));
            Assert.Equal("Create local variable 'missing' cancelled", window.StatusText);
            Assert.Equal(Source, window.Editor.Document.Snapshot.ToString());
            Assert.Equal("class Other {}\n", File.ReadAllText(other));
            Assert.Contains(seen!.Files, f => f.Action == "Modified" && f.Display.Contains("Other.java", StringComparison.Ordinal));
            // Accepted, the other file changes through the preview.
            window.PreviewWorkspaceEdit = _ => Task.FromResult(true);
            Assert.True(await window.ApplyQuickFixAsync(again));
            Assert.Equal("xclass Other {}\n", File.ReadAllText(other));
            Assert.Equal(Source, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task ShowContextActionsListsTheActionsAtTheCaretAndAppliesTheOneChosen()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-quick-fix-list-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            JsonElement actions = Answer(java, Path.Combine(root, "Other.java"));
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? actions : null));
            // On the problem's line, not on its squiggle: that line's problem is what is fixed.
            window.Editor.Select(new TextRange(window.Editor.Document.Snapshot.GetOffset(new TextPosition(1, 4)), 0));

            Assert.True(window.Actions.TryExecute(AppActions.QuickFix));
            await Settled(() => window.QuickFixesShown is not null);
            QuickFixPopup popup = window.QuickFixesShown!;
            Assert.Equal("Context Actions", popup.Title);
            Assert.Equal(["Create local variable 'missing'", "Create field 'missing'", "Create class 'missing'", "Extract to constant", "Generate constructors..."], popup.Rows.Select(f => f.Title));
            Save(window, "quick-fix-list.png");

            popup.Query = "field";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["Create field 'missing'"], popup.Rows.Select(f => f.Title));
            popup.Choose();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.QuickFixesShown);
            Assert.Equal("class Main {\n    int missing;\n    int x = missing;\n    int unused;\n}\n", window.Editor.Document.Snapshot.ToString());

            // A fix worked out for text since changed is not applied.
            QuickFix stale = popup.Rows[0];
            Assert.False(await window.ApplyQuickFixAsync(stale));
            Assert.Equal("The file changed since the fix was offered; ask for it again", window.StatusText);

            // Nothing to do here: said so, no list.
            actions = JsonDocument.Parse("[]").RootElement.Clone();
            Assert.True(window.Actions.TryExecute(AppActions.QuickFix));
            await Settled(() => window.StatusText == "No context actions here");
            Assert.Null(window.QuickFixesShown);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AStripeMarkSaysItsProblemsAndLineOnHover()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-stripe-tip-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java), Unused(java)]);
            using (window.CaptureRenderedFrame())
            {
            }
            CodeEditor editor = window.Editor;
            var error = editor.StripeMarks.Single(m => m.Kind == StripeMarkKind.Error);
            var warning = editor.StripeMarks.Single(m => m.Kind == StripeMarkKind.Warning);
            Assert.Equal("missing cannot be resolved to a variable", error.Message);

            Point over = editor.TranslatePoint(editor.StripePoint(warning), window)!.Value;
            window.MouseMove(over, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Control stripe = Assert.IsAssignableFrom<Control>(window.InputHitTest(over));
            Control tip = Assert.IsAssignableFrom<Control>(ToolTip.GetTip(stripe));
            Assert.Equal("▲  The value of the field Main.unused is not used  ·  line 3", Said(tip));

            // Moving within the mark keeps the same tip; onto another mark, that one's.
            window.MouseMove(over + new Vector(0, 1), RawInputModifiers.None);
            Assert.Same(tip, ToolTip.GetTip(stripe));
            await Settled(() => ToolTip.GetIsOpen(stripe));
            await Task.Delay(400, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            // Not the code beside it: the line's message after its code opens no card behind the tip.
            Assert.False(window.QuickDocCard.IsOpen);
            Save(window, "stripe-tip.png");

            Point onError = editor.TranslatePoint(editor.StripePoint(error), window)!.Value;
            window.MouseMove(onError, RawInputModifiers.None);
            Assert.Equal("●  missing cannot be resolved to a variable  ·  line 2", Said(Assert.IsAssignableFrom<Control>(ToolTip.GetTip(stripe))));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to ask the Java server how to fix a problem.")]
    public async Task JdtLsFixesAnUnresolvedNameWithEditsWayfarerApplies()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(root);
        string java = Path.Combine(root, "library", "src", "main", "java", "example", "Prefix.java");
        const string Broken = "package example;\n\npublic final class Prefix {\n    public static String value() {\n        return missingName;\n    }\n}\n";
        await File.WriteAllTextAsync(java, Broken, cancel);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        JvmLanguageClient? server = null;
        try
        {
            WorkspaceSnapshot snapshot = (await session.RefreshAsync(root, cancel))!;
            server = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            await server.WaitUntilReadyAsync(cancel);
            TaskCompletionSource<JvmDiagnostic> found = new(TaskCreationOptions.RunContinuationsAsynchronously);
            server.DiagnosticsChanged += (path, _, list) =>
            {
                if (PathNames.Same(path, java) && list.FirstOrDefault(d => d.Message.Contains("missingName", StringComparison.Ordinal)) is { } problem)
                {
                    found.TrySetResult(problem);
                }
            };
            string uri = new Uri(java).AbsoluteUri;
            await server.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "java", version = 1, text = Broken } }, cancel);
            JvmDiagnostic diagnostic = await found.Task.WaitAsync(TimeSpan.FromMinutes(3), cancel);

            // Asked as the window asks: over the problem, with it as the server published it.
            object range = new
            {
                start = new { line = diagnostic.StartLine, character = diagnostic.StartColumn },
                end = new { line = diagnostic.EndLine, character = diagnostic.EndColumn },
            };
            Dictionary<string, object> said = new() { ["range"] = range, ["severity"] = (int)diagnostic.Severity, ["message"] = diagnostic.Message };
            if (diagnostic.Code is { } code)
            {
                said["code"] = code;
            }
            if (diagnostic.Source is { } source)
            {
                said["source"] = source;
            }
            if (diagnostic.Data is { } data)
            {
                said["data"] = JsonDocument.Parse(data).RootElement.Clone();
            }
            JsonElement answer = await server.RequestAsync("textDocument/codeAction",
                new { textDocument = new { uri }, range, context = new { diagnostics = new[] { said }, triggerKind = 1 } }, cancel);

            TextSnapshot text = TextSnapshot.From(Broken);
            IReadOnlyList<QuickFix> fixes = QuickFixes.Parse(answer, java, text);
            Assert.True(fixes.Count > 0, answer.ToString());
            // Offered without edits, never "Ignore compiler problem(s)"; the one chosen resolved for them.
            Assert.DoesNotContain(fixes, f => f.Title.StartsWith("Ignore compiler problem", StringComparison.Ordinal));
            QuickFix offered = Assert.Single(fixes, f => f.FixesProblem && f.Title.Contains("local variable", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(offered.Unresolved);
            QuickFix? local = QuickFixes.Resolved(offered, await server.RequestAsync("codeAction/resolve", offered.Unresolved!.Value, cancel));
            Assert.NotNull(local);
            string fixedText = text.Apply([.. local.Edits]).ToString();
            Assert.Contains("missingName", fixedText.Split('\n').First(l => l.Contains(" missingName", StringComparison.Ordinal) && !l.Contains("return", StringComparison.Ordinal)),
                StringComparison.Ordinal);
            Assert.True(fixes[0].FixesProblem);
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

    /// <summary>A codeAction answer: two fixes within the file (one in each edit form, one through JDT LS's command), a
    /// refactoring, a fix creating another file and one that is only a server command (both applied through the
    /// multi-file preview and command paths), and one left out (an edit to a file that is not there).</summary>
    private static JsonElement Answer(string java, string other)
    {
        string uri = new Uri(java).AbsoluteUri;
        string otherUri = new Uri(other).AbsoluteUri;
        string json = $$"""
            [
              { "title": "Create field 'missing'", "kind": "quickfix",
                "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int missing;\n" } ] } } },
              { "title": "Extract to constant", "kind": "refactor.extract",
                "edit": { "documentChanges": [ { "textDocument": { "uri": "{{uri}}", "version": null },
                  "edits": [ { "range": { "start": { "line": 1, "character": 12 }, "end": { "line": 1, "character": 19 } }, "newText": "MISSING" } ] } ] } },
              { "title": "Create local variable 'missing'", "kind": "quickfix", "isPreferred": true,
                "command": { "title": "Create local variable 'missing'", "command": "java.apply.workspaceEdit",
                  "arguments": [ { "changes": { "{{uri}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int missing;\n" } ] } } ] } },
              { "title": "Create class 'missing'", "kind": "quickfix",
                "edit": { "documentChanges": [ { "kind": "create", "uri": "{{otherUri}}" } ] } },
              { "title": "Rename in Other.java", "kind": "quickfix",
                "edit": { "changes": { "{{otherUri}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "x" } ] } } },
              { "title": "Generate constructors...", "kind": "source", "command": { "title": "Generate", "command": "java.action.generateConstructorsPrompt" } }
            ]
            """;
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static Button Link(EditorWindow window, string name) =>
        window.QuickDocCard.Frame.GetVisualDescendants().OfType<Button>()
            .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);

    private static string Said(Control tip) =>
        string.Join("\n", tip.GetLogicalDescendants().Prepend(tip).OfType<TextBlock>()
            .Select(t => string.Concat(t.Inlines?.OfType<Run>().Select(r => r.Text) ?? [t.Text])));

    private static string Open(EditorWindow window, string root)
    {
        string java = Path.Combine(root, "Main.java");
        File.WriteAllText(java, Source);
        window.OpenSource(java);
        Dispatcher.UIThread.RunJobs();
        return java;
    }

    private static JvmDiagnostic Missing(string path) =>
        new(path, 1, 12, 1, 19, JvmDiagnosticSeverity.Error, "missing cannot be resolved to a variable", "570425394");

    private static JvmDiagnostic Unused(string path) =>
        new(path, 2, 8, 2, 14, JvmDiagnosticSeverity.Warning, "The value of the field Main.unused is not used", "570425421");

    /// <summary>Waits, running the window's work, until a condition holds; fails after three seconds.</summary>
    private static async Task Settled(Func<bool> holds)
    {
        for (int i = 0; i < 300 && !holds(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(holds());
    }

    private static void Save(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(Path.Combine(folder, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }
}
