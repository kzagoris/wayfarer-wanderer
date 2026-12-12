using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Item 5 Step 5b: quick fixes that change other files, create, rename or delete one, and fixes that run a
/// server command — planned inside the workspace root, previewed file by file, applied as one cross-file command
/// Undo takes back whole; the server's <c>workspace/applyEdit</c> answered through that same preview. A fix within
/// the open file alone still applies at once, with no preview.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class MultiFileQuickFixTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string MainSource = "class Main {\n    int x;\n}\n";
    private const string OtherSource = "class Other {\n    int y;\n}\n";

    [AvaloniaFact]
    public async Task MultiFileFixShowsPreviewCancellingLeavesBothUntouchedAcceptingAppliesAndUndoRevertsBoth()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string other = Write(root, "Other.java", OtherSource);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = BothFilesEdit(main, other);
            QuickFix fix = SingleFix(window, main, answer, root);
            Assert.NotNull(fix.WorkspaceEdit);

            List<WorkspaceEditPreview> seen = [];
            window.PreviewWorkspaceEdit = preview => { seen.Add(preview); return Task.FromResult(false); };
            Assert.False(await window.ApplyQuickFixAsync(fix));
            Assert.Equal("Add fields to both cancelled", window.StatusText);
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(OtherSource, File.ReadAllText(other));
            WorkspaceEditPreview preview = Assert.Single(seen);
            Assert.Equal(["Modified", "Modified"], preview.Files.Select(f => f.Action).Order().ToArray());
            Assert.Contains(preview.Files, f => f.Display.Contains("Main.java", StringComparison.Ordinal));
            Assert.Contains(preview.Files, f => f.Display.Contains("Other.java", StringComparison.Ordinal));

            window.PreviewWorkspaceEdit = p => { seen.Add(p); return Task.FromResult(true); };
            Assert.True(await window.ApplyQuickFixAsync(fix), window.StatusText);
            Assert.Contains("int added;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("int added;", File.ReadAllText(other), StringComparison.Ordinal);

            await UndoCommandAsync(window);
            await Settled(() => window.Editor.Document.Snapshot.ToString() == MainSource && File.ReadAllText(other) == OtherSource);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task CreateClassFixCreatesTheFileAfterApprovalOpensItAndUndoRemovesIt()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string helper = Path.Combine(root, "Helper.java");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string mainUri = UriOf(main), helperUri = UriOf(helper);
            string answer = $$"""
                [{ "title": "Create class 'Helper'", "kind": "quickfix",
                   "edit": { "documentChanges": [
                     { "kind": "create", "uri": "{{helperUri}}" },
                     { "textDocument": { "uri": "{{helperUri}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "class Helper {}\n" } ] },
                     { "textDocument": { "uri": "{{mainUri}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    Helper helper;\n" } ] }
                   ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix));
            Assert.Contains(seen!.Files, f => f.Action == "Created" && f.Display.Contains("Helper.java", StringComparison.Ordinal));
            Assert.True(File.Exists(helper));
            Assert.Equal("class Helper {}\n", File.ReadAllText(helper));
            Assert.NotNull(window.FindOpenDocument(helper));
            Assert.Contains("class Helper", window.FindOpenDocument(helper)!.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("Helper helper;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);

            await UndoCommandAsync(window);
            await Settled(() => !File.Exists(helper) && window.FindOpenDocument(helper) is null
                && window.Editor.Document.Snapshot.ToString() == MainSource);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task RenameFileFixPreviewsRenamedAppliesAndUndoPutsItBack()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", "class Main {\n    Old old;\n}\n");
            string oldFile = Write(root, "Old.java", "class Old {}\n");
            string newFile = Path.Combine(root, "New.java");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Rename Old.java to New.java", "kind": "quickfix",
                   "edit": { "documentChanges": [
                     { "kind": "rename", "oldUri": "{{UriOf(oldFile)}}", "newUri": "{{UriOf(newFile)}}" },
                     { "textDocument": { "uri": "{{UriOf(main)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 4 }, "end": { "line": 1, "character": 7 } }, "newText": "New" } ] }
                   ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix));
            Assert.Contains(seen!.Files, f => f.Action == "Renamed" && f.Display.Contains("Old.java", StringComparison.Ordinal)
                && f.Display.Contains("New.java", StringComparison.Ordinal));
            Assert.False(File.Exists(oldFile));
            Assert.Equal("class Old {}\n", File.ReadAllText(newFile));
            Assert.Contains("New old;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);

            await UndoCommandAsync(window);
            await Settled(() => File.Exists(oldFile) && !File.Exists(newFile)
                && window.Editor.Document.Snapshot.ToString() == "class Main {\n    Old old;\n}\n");
            Assert.Equal("class Old {}\n", File.ReadAllText(oldFile));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task DeleteFileFixPreviewsDeletedAppliesAndUndoRestoresIt()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string dead = Write(root, "Dead.java", "class Dead {}\n");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Delete Dead.java", "kind": "quickfix",
                   "edit": { "documentChanges": [ { "kind": "delete", "uri": "{{UriOf(dead)}}" } ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix));
            Assert.Contains(seen!.Files, f => f.Action == "Deleted" && f.Display.Contains("Dead.java", StringComparison.Ordinal));
            Assert.False(File.Exists(dead));

            await UndoCommandAsync(window);
            await Settled(() => File.Exists(dead));
            Assert.Equal("class Dead {}\n", File.ReadAllText(dead));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AnEditEscapingTheWorkspaceIsRefusedAtParseAndAtApplyEditWithoutTouchingDisk()
    {
        string root = TempRoot();
        string outsideRoot = Directory.CreateTempSubdirectory("wayfarer-multi-fix-outside-").FullName;
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string outside = Write(outsideRoot, "Outside.java", "class Outside {}\n");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root);
            string escapeEdit = $$"""
                { "changes": { "{{UriOf(outside)}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "x" } ] } }
                """;
            string answer = $$"""[{ "title": "Edit outside", "kind": "quickfix", "edit": {{escapeEdit}} }]""";
            // At parse: the fix is not offered at all.
            Assert.Empty(QuickFixes.Parse(Json(answer), main, window.Editor.Document.Snapshot, root));
            // Attach the window's applyEdit handler the way any semantic ask does.
            _ = await window.QuickFixesAsync(main, window.Editor.Document, new TextRange(0, 0), [], startServer: false, Cancel);

            transport.Raise(Json($$"""
                { "jsonrpc": "2.0", "id": 77, "method": "workspace/applyEdit", "params": { "edit": {{escapeEdit}} } }
                """));
            await Settled(() => ResponseOf(transport, 77) is { } response && response.TryGetProperty("result", out _));
            JsonElement result = ResponseOf(transport, 77)!.Value.GetProperty("result");
            Assert.False(result.GetProperty("applied").GetBoolean());
            Assert.Contains("outside this folder", result.GetProperty("failureReason").GetString(), StringComparison.Ordinal);
            Assert.Equal("class Outside {}\n", File.ReadAllText(outside));
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
            Directory.Delete(outsideRoot, true);
        }
    }

    [AvaloniaFact]
    public async Task AServerCommandFixCallsBackApplyEditPreviewedAppliedTrueAndCancelledFalse()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string other = Write(root, "Other.java", OtherSource);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();

            InMemoryLanguageTransport transport = null!;
            List<bool> answered = [];
            string? lastReason = null;
            int calls = 0;
            transport = TestLanguageSession.Install(window, root, responder: async (method, _, cancel) =>
            {
                if (method != "workspace/executeCommand") return null;
                int id = 900 + ++calls;
                transport.Raise(Json($$"""
                    { "jsonrpc": "2.0", "id": {{id}}, "method": "workspace/applyEdit",
                      "params": { "edit": {{BothFilesChanges(main, other)}} } }
                    """));
                for (int i = 0; i < 300; i++)
                {
                    if (ResponseOf(transport, id)?.TryGetProperty("result", out JsonElement result) == true)
                    {
                        answered.Add(result.GetProperty("applied").GetBoolean());
                        lastReason = result.TryGetProperty("failureReason", out JsonElement why) ? why.GetString() : null;
                        break;
                    }
                    await Task.Delay(10, cancel);
                    Dispatcher.UIThread.RunJobs();
                }
                return null;
            });
            string answer = """
                [{ "title": "Create helper in Other", "kind": "quickfix",
                   "command": { "title": "Create helper", "command": "java.action.createHelper", "arguments": [] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            Assert.NotNull(fix.ServerCommand);
            Assert.Equal("java.action.createHelper", fix.ServerCommand!.Value.Command);

            // Cancelled at the preview: the server hears applied=false, nothing changes.
            window.PreviewWorkspaceEdit = _ => Task.FromResult(false);
            Assert.False(await window.ApplyQuickFixAsync(fix));
            Assert.Equal([false], answered);
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(OtherSource, File.ReadAllText(other));

            // Accepted: applied=true goes back and both files change.
            window.PreviewWorkspaceEdit = _ => Task.FromResult(true);
            Assert.True(await window.ApplyQuickFixAsync(fix), lastReason ?? window.StatusText);
            Assert.Equal([false, true], answered);
            Assert.Contains("int added;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("int added;", File.ReadAllText(other), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task ASingleFileFixStillAppliesImmediatelyWithNoPreviewAndOneUndoStep()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Add field", "kind": "quickfix",
                   "edit": { "changes": { "{{UriOf(main)}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int added;\n" } ] } } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            Assert.Null(fix.WorkspaceEdit);
            int previews = 0;
            window.PreviewWorkspaceEdit = _ => { previews++; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix));
            Assert.Equal(0, previews);
            Assert.Contains("int added;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            window.Editor.Document.Undo();
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task TheRealPreviewDialogListsEachFileAndApplyAppliesIt()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string other = Write(root, "Other.java", OtherSource);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            QuickFix fix = SingleFix(window, main, BothFilesEdit(main, other), root);
            Assert.Null(window.PreviewWorkspaceEdit);

            Task<bool> applying = window.ApplyQuickFixAsync(fix);
            await Settled(() => window.Asking is not null && window.WorkspaceEditPreviewShown is not null);
            Assert.Contains(window.WorkspaceEditPreviewShown!.Files, f => f.Action == "Modified");
            string shown = string.Join("\n", window.Asking!.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("Main.java", shown, StringComparison.Ordinal);
            Assert.Contains("Other.java", shown, StringComparison.Ordinal);
            Assert.Contains("Modified", shown, StringComparison.Ordinal);

            Button apply = Buttons(window.Asking!).First(b => Equals(b.Content, "Apply"));
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(await applying, window.StatusText);
            Assert.Contains("int added;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("int added;", File.ReadAllText(other), StringComparison.Ordinal);
            Assert.Null(window.WorkspaceEditPreviewShown);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task OverwriteCreateReplacesAsOneModificationUndoRestoresAndRedoReplacesAgain()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string helper = Write(root, "Helper.java", "class Helper {\n    int old;\n}\n");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Replace Helper.java", "kind": "quickfix",
                   "edit": { "documentChanges": [
                     { "kind": "create", "uri": "{{UriOf(helper)}}", "options": { "overwrite": true } },
                     { "textDocument": { "uri": "{{UriOf(helper)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "class Helper { int added; }\n" } ] },
                     { "textDocument": { "uri": "{{UriOf(main)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    Helper helper;\n" } ] }
                   ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix), window.StatusText);
            Assert.Equal("class Helper { int added; }\n", File.ReadAllText(helper));
            Assert.Contains(seen!.Files, f => f.Action == "Modified" && f.Display.Contains("Helper.java", StringComparison.Ordinal));

            await UndoCommandAsync(window);
            await Settled(() => File.ReadAllText(helper) == "class Helper {\n    int old;\n}\n"
                && window.Editor.Document.Snapshot.ToString() == MainSource);

            await RedoCommandAsync(window);
            await Settled(() => File.ReadAllText(helper) == "class Helper { int added; }\n"
                && window.Editor.Document.Snapshot.ToString().Contains("Helper helper;", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task OverwriteRenameReplacesTheDestinationUndoRestoresBothAndRedoReplacesAgain()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            const string mainText = "class Main {\n    Old old;\n}\n";
            string main = Write(root, "Main.java", mainText);
            string oldFile = Write(root, "Old.java", "class Old {}\n");
            string newFile = Write(root, "New.java", "class New { int dest; }\n");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Rename Old.java over New.java", "kind": "quickfix",
                   "edit": { "documentChanges": [
                     { "kind": "rename", "oldUri": "{{UriOf(oldFile)}}", "newUri": "{{UriOf(newFile)}}", "options": { "overwrite": true } },
                     { "textDocument": { "uri": "{{UriOf(main)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 4 }, "end": { "line": 1, "character": 7 } }, "newText": "New" } ] }
                   ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            WorkspaceEditPreview? seen = null;
            window.PreviewWorkspaceEdit = preview => { seen = preview; return Task.FromResult(true); };

            Assert.True(await window.ApplyQuickFixAsync(fix), window.StatusText);
            Assert.Contains(seen!.Files, f => f.Action == "Renamed" && f.Display.Contains("Old.java", StringComparison.Ordinal)
                && f.Display.Contains("New.java", StringComparison.Ordinal));
            Assert.False(File.Exists(oldFile));
            Assert.Equal("class Old {}\n", File.ReadAllText(newFile));
            Assert.Contains("New old;", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);

            await UndoCommandAsync(window);
            await Settled(() => File.Exists(oldFile) && File.ReadAllText(newFile) == "class New { int dest; }\n"
                && window.Editor.Document.Snapshot.ToString() == mainText);
            Assert.Equal("class Old {}\n", File.ReadAllText(oldFile));

            await RedoCommandAsync(window);
            await Settled(() => !File.Exists(oldFile) && File.ReadAllText(newFile) == "class Old {}\n"
                && window.Editor.Document.Snapshot.ToString().Contains("New old;", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task ABinaryFileDeletionIsRejectedLeavingItUntouched()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string binary = Path.Combine(root, "Blob.bin");
            byte[] bytes = [0x00, 0x01, 0x02, 0xFF, 0x00, 0x7F];
            File.WriteAllBytes(binary, bytes);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root);
            string deleteEdit = $$"""
                { "documentChanges": [ { "kind": "delete", "uri": "{{UriOf(binary)}}" } ] }
                """;
            string answer = $$"""[{ "title": "Delete Blob.bin", "kind": "quickfix", "edit": {{deleteEdit}} }]""";
            Assert.Empty(QuickFixes.Parse(Json(answer), main, window.Editor.Document.Snapshot, root));

            _ = await window.QuickFixesAsync(main, window.Editor.Document, new TextRange(0, 0), [], startServer: false, Cancel);
            transport.Raise(Json($$"""
                { "jsonrpc": "2.0", "id": 78, "method": "workspace/applyEdit", "params": { "edit": {{deleteEdit}} } }
                """));
            await Settled(() => ResponseOf(transport, 78) is { } response && response.TryGetProperty("result", out _));
            JsonElement result = ResponseOf(transport, 78)!.Value.GetProperty("result");
            Assert.False(result.GetProperty("applied").GetBoolean());
            Assert.Contains("binary", result.GetProperty("failureReason").GetString(), StringComparison.Ordinal);
            Assert.Equal(bytes, File.ReadAllBytes(binary));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AFileChangedDuringThePreviewIsRefusedOnRevalidation()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string other = Write(root, "Other.java", OtherSource);
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            QuickFix fix = SingleFix(window, main, BothFilesEdit(main, other), root);
            window.PreviewWorkspaceEdit = _ =>
            {
                File.WriteAllText(other, "class Other { int changed; }\n");
                return Task.FromResult(true);
            };

            Assert.False(await window.ApplyQuickFixAsync(fix));
            Assert.Contains("changed since the edit was previewed", window.StatusText, StringComparison.Ordinal);
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(MainSource, File.ReadAllText(main));
            Assert.Equal("class Other { int changed; }\n", File.ReadAllText(other));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task ALateFailureDuringApplyRollsBackCreationsAndEditsBeforeIt()
    {
        string root = TempRoot();
        EditorWindow window = NewWindow();
        string sub = Path.Combine(root, "sub");
        try
        {
            Directory.CreateDirectory(sub);
            string main = Write(root, "Main.java", MainSource);
            string other = Write(sub, "Other.java", OtherSource);
            string helper = Path.Combine(root, "Helper.java");
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string answer = $$"""
                [{ "title": "Create and edit both", "kind": "quickfix",
                   "edit": { "documentChanges": [
                     { "kind": "create", "uri": "{{UriOf(helper)}}" },
                     { "textDocument": { "uri": "{{UriOf(helper)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "class Helper {}\n" } ] },
                     { "textDocument": { "uri": "{{UriOf(main)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int added;\n" } ] },
                     { "textDocument": { "uri": "{{UriOf(other)}}", "version": null },
                       "edits": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int added;\n" } ] }
                   ] } }]
                """;
            QuickFix fix = SingleFix(window, main, answer, root);
            window.PreviewWorkspaceEdit = _ =>
            {
                // The last file written can no longer be written to: its folder stops taking new files.
                BlockWrites(sub, other);
                return Task.FromResult(true);
            };

            bool applied;
            try
            {
                applied = await window.ApplyQuickFixAsync(fix);
            }
            finally
            {
                RestoreWrites(sub, other);
            }
            Assert.False(applied);
            Assert.Contains("was not applied", window.StatusText, StringComparison.Ordinal);
            Assert.False(File.Exists(helper));
            Assert.Null(window.FindOpenDocument(helper));
            Assert.Equal(MainSource, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(MainSource, File.ReadAllText(main));
            Assert.Equal(OtherSource, File.ReadAllText(other));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task SymlinkedPathsThatEscapeOrDangleAreRefused()
    {
        string root = TempRoot();
        string outsideRoot = Directory.CreateTempSubdirectory("wayfarer-multi-fix-link-").FullName;
        EditorWindow window = NewWindow();
        try
        {
            string main = Write(root, "Main.java", MainSource);
            string outside = Write(outsideRoot, "Outside.java", "class Outside {}\n");
            string linked = Path.Combine(root, "Linked.java");
            File.CreateSymbolicLink(linked, outside);
            string dangling = Path.Combine(root, "Dangling.java");
            File.CreateSymbolicLink(dangling, Path.Combine(root, "Missing.java"));
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            TestLanguageSession.Install(window, root);
            string linkedEdit = $$"""
                [{ "title": "Edit linked", "kind": "quickfix",
                   "edit": { "changes": { "{{UriOf(linked)}}": [ { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } }, "newText": "x" } ] } } }]
                """;
            Assert.Empty(QuickFixes.Parse(Json(linkedEdit), main, window.Editor.Document.Snapshot, root));
            string danglingEdit = $$"""
                [{ "title": "Delete dangling", "kind": "quickfix",
                   "edit": { "documentChanges": [ { "kind": "delete", "uri": "{{UriOf(dangling)}}" } ] } }]
                """;
            Assert.Empty(QuickFixes.Parse(Json(danglingEdit), main, window.Editor.Document.Snapshot, root));
            Assert.Equal("class Outside {}\n", File.ReadAllText(outside));
            await Task.CompletedTask;
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
            Directory.Delete(outsideRoot, true);
        }
    }

    [Fact]
    public void BareCommandItemsParseAsServerCommands()
    {
        string root = TempRoot();
        try
        {
            string main = Path.Combine(root, "Main.java");
            IReadOnlyList<QuickFix> fixes = QuickFixes.Parse(Json("""
                [{ "title": "Run helper", "command": "my.helper", "arguments": [1, "x"] },
                 { "title": "Run other", "command": { "title": "Run other", "command": "my.other", "arguments": [] } }]
                """), main, TextSnapshot.From(MainSource), root);
            Assert.Equal(2, fixes.Count);
            Assert.Equal("my.helper", fixes[0].ServerCommand!.Value.Command);
            Assert.Equal(2, fixes[0].ServerCommand!.Value.Arguments!.Value.GetArrayLength());
            Assert.Equal("my.other", fixes[1].ServerCommand!.Value.Command);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static string TempRoot() => Directory.CreateTempSubdirectory("wayfarer-multi-fix-").FullName;

    /// <summary>Makes writing <paramref name="file"/> fail from here on: its folder takes no new files off
    /// Windows, the file itself is read-only on Windows.</summary>
    private static void BlockWrites(string folder, string file)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static void RestoreWrites(string folder, string file)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static EditorWindow NewWindow()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        return window;
    }

    private static string Write(string root, string name, string text)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string UriOf(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static QuickFix SingleFix(EditorWindow window, string main, string answerJson, string root)
    {
        IReadOnlyList<QuickFix> fixes = QuickFixes.Parse(Json(answerJson), main, window.Editor.Document.Snapshot, root);
        return Assert.Single(fixes);
    }

    private static string BothFilesChanges(string main, string other) => $$"""
        { "changes": {
            "{{UriOf(main)}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int added;\n" } ],
            "{{UriOf(other)}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int added;\n" } ]
        } }
        """;

    private static string BothFilesEdit(string main, string other) =>
        $$"""[{ "title": "Add fields to both", "kind": "quickfix", "edit": {{BothFilesChanges(main, other)}} }]""";

    private static JsonElement? ResponseOf(InMemoryLanguageTransport transport, int id)
    {
        foreach (JsonElement message in transport.Sent)
        {
            if (message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("id", out JsonElement said) && said.ValueKind == JsonValueKind.Number && said.GetInt32() == id
                && message.TryGetProperty("result", out _))
            {
                return message;
            }
        }
        return null;
    }

    private static IEnumerable<Button> Buttons(Control asked) =>
        asked.GetLogicalDescendants().OfType<Button>().Concat(asked.GetVisualDescendants().OfType<Button>()).Distinct();

    /// <summary>Undo in the shown editor reaching the last cross-file command, agreed at its question.</summary>
    private static async Task UndoCommandAsync(EditorWindow window)
    {
        window.Editor.Focus();
        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        await Settled(() => window.Asking is not null);
        Button undo = Buttons(window.Asking!).First(b => Equals(b.Content, "Undo"));
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Redo in the shown editor reaching the last cross-file command, agreed at its question.</summary>
    private static async Task RedoCommandAsync(EditorWindow window)
    {
        window.Editor.Focus();
        Assert.True(window.UndoThere(redo: true), window.StatusText);
        await Settled(() => window.Asking is not null);
        Button redo = Buttons(window.Asking!).First(b => Equals(b.Content, "Redo"));
        redo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits, running the window's work, until a condition holds; fails after three seconds.</summary>
    private static async Task Settled(Func<bool> holds)
    {
        for (int i = 0; i < 300 && !holds(); i++)
        {
            await Task.Delay(10, Cancel);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(holds());
    }
}
