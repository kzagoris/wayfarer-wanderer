using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 3 editing, formatting, quick-fix, rename and replace-in-files tools: every edit is a single Undo step,
/// opens its tab behind the person's without moving their caret, and stays inside the open folder.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpRefactorTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task EditReplacesTextOpensBehindWithoutMovingCaretAndIsOneUndoStep()
    {
        string folder = TestFolders.Create("wayfarer-mcp-edit-");
        string personFile = Path.Combine(folder, "Person.java");
        string otherFile = Path.Combine(folder, "Other.java");
        string readOnlyFile = Path.Combine(folder, "ReadOnly.java");
        File.WriteAllText(personFile, "class Person {\n    int keep = 1;\n}\n");
        File.WriteAllText(otherFile, "class Other {\n    int alpha = 1;\n    int beta = 2;\n}\n");
        File.WriteAllText(readOnlyFile, "class ReadOnly {}\n");

        EditorWindow window = await OpenedAsync(folder, personFile);
        try
        {
            TextPosition personCaret = new(1, 8);
            window.Editor.GoTo(personCaret);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Edit a closed file: tab opens behind Person.java, Person.java stays active and caret does not move.
            CallToolResult edited = await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = "Other.java",
                ["oldText"] = "int alpha = 1;",
                ["newText"] = "int alpha = 42;",
            });
            Assert.Contains("Other.java", McpWindowTests.Text(edited), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.Equal("class Other {\n    int alpha = 42;\n    int beta = 2;\n}\n", File.ReadAllText(otherFile));

            // Multi-occurrence edit with all=false is refused; all=true replaces every match in one Undo step.
            File.WriteAllText(Path.Combine(folder, "Dup.java"), "class Dup {\n    int a = 1;\n    int b = 1;\n}\n");
            await McpWindowTests.Refused(agent, McpTools.Edit, new()
            {
                ["path"] = "Dup.java",
                ["oldText"] = "= 1;",
                ["newText"] = "= 9;",
            });
            await McpWindowTests.CallAsync(agent, McpTools.Edit, new()
            {
                ["path"] = "Dup.java",
                ["oldText"] = "= 1;",
                ["newText"] = "= 9;",
                ["all"] = true,
            });
            Assert.Equal("class Dup {\n    int a = 9;\n    int b = 9;\n}\n", File.ReadAllText(Path.Combine(folder, "Dup.java")));
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);

            // One Undo step on Dup.java reverts both replacements together.
            OpenDocument dupDoc = OpenDoc(window, Path.Combine(folder, "Dup.java"));
            dupDoc.Document.Undo();
            Assert.Equal("class Dup {\n    int a = 1;\n    int b = 1;\n}\n", dupDoc.Document.Snapshot.ToString());

            // Missing oldText, outside-folder path and read-only file are refused.
            await McpWindowTests.Refused(agent, McpTools.Edit, new()
            {
                ["path"] = "Other.java",
                ["oldText"] = "noSuchSymbol",
                ["newText"] = "x",
            });
            await McpWindowTests.Refused(agent, McpTools.Edit, new()
            {
                ["path"] = "/etc/hosts",
                ["oldText"] = "localhost",
                ["newText"] = "x",
            });
            File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);
            try
            {
                await McpWindowTests.Refused(agent, McpTools.Edit, new()
                {
                    ["path"] = "ReadOnly.java",
                    ["oldText"] = "ReadOnly",
                    ["newText"] = "Changed",
                });
            }
            finally
            {
                File.SetAttributes(readOnlyFile, FileAttributes.Normal);
            }
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task SaveAllSavesEveryModifiedDocument()
    {
        string folder = TestFolders.Create("wayfarer-mcp-save-");
        string first = Path.Combine(folder, "First.java");
        string second = Path.Combine(folder, "Second.java");
        File.WriteAllText(first, "class First {}\n");
        File.WriteAllText(second, "class Second {}\n");

        EditorWindow window = await OpenedAsync(folder, first);
        try
        {
            window.OpenSource(second);
            OpenDocument firstDoc = OpenDoc(window, first);
            OpenDocument secondDoc = OpenDoc(window, second);
            firstDoc.Document.Edit([new TextEdit(0, firstDoc.Document.Snapshot.Length, "class First { int a; }\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            secondDoc.Document.Edit([new TextEdit(0, secondDoc.Document.Snapshot.Length, "class Second { int b; }\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.True(firstDoc.IsModified);
            Assert.True(secondDoc.IsModified);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult saved = await McpWindowTests.CallAsync(agent, McpTools.SaveAll, []);
            Assert.Contains("Saved", McpWindowTests.Text(saved), StringComparison.Ordinal);
            Assert.False(firstDoc.IsModified);
            Assert.False(secondDoc.IsModified);
            Assert.Equal("class First { int a; }\n", File.ReadAllText(first));
            Assert.Equal("class Second { int b; }\n", File.ReadAllText(second));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task SaveAllRefusesOutsideDirtyTabsBeforeSavingAnyFile()
    {
        string folder = TestFolders.Create("wayfarer-mcp-save-inside-");
        string outsideFolder = TestFolders.Create("wayfarer-mcp-save-outside-");
        string inside = Path.Combine(folder, "Inside.java");
        string outside = Path.Combine(outsideFolder, "Outside.java");
        File.WriteAllText(inside, "class Inside {}\n");
        File.WriteAllText(outside, "class Outside {}\n");

        EditorWindow window = await OpenedAsync(folder, inside);
        try
        {
            window.OpenSource(outside);
            OpenDocument insideDoc = OpenDoc(window, inside);
            OpenDocument outsideDoc = OpenDoc(window, outside);
            insideDoc.Document.Edit([new TextEdit(0, insideDoc.Document.Snapshot.Length, "class Inside { int value; }\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            outsideDoc.Document.Edit([new TextEdit(0, outsideDoc.Document.Snapshot.Length, "class Outside { int value; }\n")], SelectionSet.Single(0), SelectionSet.Single(0));

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.SaveAll, []);
            Assert.Contains("outside", McpWindowTests.Text(refused), StringComparison.OrdinalIgnoreCase);
            Assert.True(insideDoc.IsModified);
            Assert.True(outsideDoc.IsModified);
            Assert.Equal("class Inside {}\n", File.ReadAllText(inside));
            Assert.Equal("class Outside {}\n", File.ReadAllText(outside));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
            TestFolders.Delete(outsideFolder);
        }
    }

    [AvaloniaFact]
    [ExpectsIdeError("The requested edit leaves this workspace")]
    public async Task FormatCodeActionsAndRenameEditBehindTabInOneUndoStep()
    {
        string folder = TestFolders.Create("wayfarer-mcp-refactor-");
        string outsideFolder = TestFolders.Create("wayfarer-mcp-out-");
        string personFile = Path.Combine(folder, "Person.java");
        string targetFile = Path.Combine(folder, "Target.java");
        string callerFile = Path.Combine(folder, "Caller.java");
        string outsideFile = Path.Combine(outsideFolder, "Outside.java");
        File.WriteAllText(personFile, "class Person {\n    int stay = 0;\n}\n");
        File.WriteAllText(targetFile, "class Target{\nint value = 1;\nint other = value;\n}\n");
        File.WriteAllText(callerFile, "class Caller {\n    int read(Target t) { return t.value; }\n}\n");
        File.WriteAllText(outsideFile, "class Outside { int value = 0; }\n");

        EditorWindow window = await OpenedAsync(folder, personFile);
        try
        {
            TextPosition personCaret = new(1, 6);
            window.Editor.GoTo(personCaret);

            JsonElement formatting = JsonDocument.Parse("""
                [
                  { "range": { "start": { "line": 0, "character": 12 }, "end": { "line": 0, "character": 13 } }, "newText": " {" },
                  { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    " }
                ]
                """).RootElement.Clone();
            JsonElement codeActions = JsonDocument.Parse("""
                [
                  { "title": "Add final modifier", "kind": "quickfix", "isPreferred": true, "data": { "id": 1 } }
                ]
                """).RootElement.Clone();
            string targetUri = new Uri(targetFile).AbsoluteUri;
            Func<JsonElement, JsonElement> resolve = _ => JsonDocument.Parse($$"""
                {
                  "title": "Add final modifier",
                  "kind": "quickfix",
                  "edit": {
                    "changes": {
                      {{JsonSerializer.Serialize(targetUri)}}: [
                        { "range": { "start": { "line": 1, "character": 4 }, "end": { "line": 1, "character": 4 } }, "newText": "final " }
                      ]
                    }
                  }
                }
                """).RootElement.Clone();
            string callerUri = new Uri(callerFile).AbsoluteUri;
            Func<string, JsonElement> rename = newName => JsonDocument.Parse($$"""
                {
                  "changes": {
                    {{JsonSerializer.Serialize(targetUri)}}: [
                      { "range": { "start": { "line": 1, "character": 8 }, "end": { "line": 1, "character": 13 } }, "newText": {{JsonSerializer.Serialize(newName)}} },
                      { "range": { "start": { "line": 2, "character": 12 }, "end": { "line": 2, "character": 17 } }, "newText": {{JsonSerializer.Serialize(newName)}} }
                    ],
                    {{JsonSerializer.Serialize(callerUri)}}: [
                      { "range": { "start": { "line": 1, "character": 34 }, "end": { "line": 1, "character": 39 } }, "newText": {{JsonSerializer.Serialize(newName)}} }
                    ]
                  }
                }
                """).RootElement.Clone();
            TestLanguageSession.Install(window, folder, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/formatting" or "textDocument/rangeFormatting" => formatting,
                "textDocument/codeAction" => codeActions,
                "codeAction/resolve" => resolve(request.GetProperty("params")),
                "textDocument/rename" => rename(request.GetProperty("params").GetProperty("newName").GetString()!),
                _ => null,
            }));

            // 1. Format with two edits: applies behind Person.java, saves, one Undo step restores original.

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            CallToolResult formatted = await McpWindowTests.CallAsync(agent, McpTools.Format, new() { ["path"] = "Target.java" });
            Assert.Contains("Reformatted", McpWindowTests.Text(formatted), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            string expectedFormatted = "class Target {\n    int value = 1;\nint other = value;\n}\n";
            Assert.Equal(expectedFormatted, File.ReadAllText(targetFile));

            OpenDocument targetDoc = OpenDoc(window, targetFile);
            targetDoc.Document.Undo();
            Assert.Equal("class Target{\nint value = 1;\nint other = value;\n}\n", targetDoc.Document.Snapshot.ToString());
            targetDoc.Document.Redo();

            // 2. code_actions + apply_code_action (with lazy resolve): lists and applies in one Undo step.

            CallToolResult actions = await McpWindowTests.CallAsync(agent, McpTools.CodeActions, new()
            {
                ["path"] = "Target.java",
                ["line"] = 2,
                ["column"] = 5,
            });
            JsonElement actionList = McpWindowTests.Json(actions);
            Assert.Equal(1, actionList.GetArrayLength());
            Assert.Contains("Add final modifier", actionList[0].GetString() ?? string.Empty, StringComparison.Ordinal);

            CallToolResult applied = await McpWindowTests.CallAsync(agent, McpTools.ApplyCodeAction, new()
            {
                ["path"] = "Target.java",
                ["line"] = 2,
                ["column"] = 5,
                ["title"] = actionList[0].GetString(),
            });
            Assert.Contains("Add final modifier", McpWindowTests.Text(applied), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.Contains("final int value = 1;", File.ReadAllText(targetFile), StringComparison.Ordinal);
            targetDoc.Document.Undo();
            Assert.DoesNotContain("final ", targetDoc.Document.Snapshot.ToString(), StringComparison.Ordinal);

            // 3. rename across two files: opens Caller.java behind, one Undo step per file, refuses outside-folder edits.

            CallToolResult renamed = await McpWindowTests.CallAsync(agent, McpTools.Rename, new()
            {
                ["path"] = "Target.java",
                ["line"] = 2,
                ["column"] = 9,
                ["newName"] = "count",
            });
            Assert.Contains("Renamed in 2 files", McpWindowTests.Text(renamed), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.Equal("class Target {\n    int count = 1;\nint other = count;\n}\n", File.ReadAllText(targetFile));
            Assert.Equal("class Caller {\n    int read(Target t) { return t.count; }\n}\n", File.ReadAllText(callerFile));

            // One Undo on Target.java reverts both renamed occurrences at once.
            targetDoc.Document.Undo();
            Assert.Equal(expectedFormatted, targetDoc.Document.Snapshot.ToString());

            // Rename touching a file outside the open folder is refused without mutating either file.
            string outsideUri = new Uri(outsideFile).AbsoluteUri;
            rename = newName => JsonDocument.Parse($$"""
                {
                  "changes": {
                    {{JsonSerializer.Serialize(outsideUri)}}: [
                      { "range": { "start": { "line": 0, "character": 20 }, "end": { "line": 0, "character": 25 } }, "newText": {{JsonSerializer.Serialize(newName)}} }
                    ]
                  }
                }
                """).RootElement.Clone();
            await McpWindowTests.Refused(agent, McpTools.Rename, new()
            {
                ["path"] = "Target.java",
                ["line"] = 2,
                ["column"] = 9,
                ["newName"] = "blocked",
            });
            Assert.Equal("class Outside { int value = 0; }\n", File.ReadAllText(outsideFile));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
            TestFolders.Delete(outsideFolder);
        }
    }

    [AvaloniaFact]
    public async Task ReplaceInFilesReplacesOpenAndClosedInOneUndoStepAndStaysInsideFolder()
    {
        string folder = TestFolders.Create("wayfarer-mcp-replace-");
        string outsideFolder = TestFolders.Create("wayfarer-mcp-replace-out-");
        string personFile = Path.Combine(folder, "Person.java");
        string openFile = Path.Combine(folder, "Open.java");
        string closedFile = Path.Combine(folder, "Closed.java");
        string outsideFile = Path.Combine(outsideFolder, "Outside.java");
        File.WriteAllText(personFile, "class Person {\n    int stay = 1;\n}\n");
        File.WriteAllText(openFile, "class Open {\n    String a = \"OLD_TOKEN\";\n    String b = \"OLD_TOKEN\";\n}\n");
        File.WriteAllText(closedFile, "class Closed {\n    String c = \"OLD_TOKEN\";\n}\n");
        File.WriteAllText(outsideFile, "class Outside {\n    String d = \"OLD_TOKEN\";\n}\n");

        EditorWindow window = await OpenedAsync(folder, openFile);
        try
        {
            window.OpenSource(outsideFile);
            window.OpenSource(personFile);
            TextPosition personCaret = new(1, 5);
            window.Editor.GoTo(personCaret);

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string dense = Path.Combine(folder, "dense.txt");
            string original = new('!', 110_000);
            File.WriteAllText(dense, original);
            CallToolResult denseReplaced = await McpWindowTests.CallAsync(agent, McpTools.ReplaceInFiles, new()
            {
                ["text"] = "!",
                ["replacement"] = "?",
            });
            Assert.Contains("110,000", McpWindowTests.Text(denseReplaced), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.Equal(new string('?', 110_000), File.ReadAllText(dense));
            OpenDoc(window, dense).Document.Undo();
            Assert.Equal(original, OpenDoc(window, dense).Document.Snapshot.ToString());

            CallToolResult replaced = await McpWindowTests.CallAsync(agent, McpTools.ReplaceInFiles, new()
            {
                ["text"] = "OLD_TOKEN",
                ["replacement"] = "NEW_TOKEN",
            });
            Assert.Contains("3", McpWindowTests.Text(replaced), StringComparison.Ordinal);
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.Equal("class Open {\n    String a = \"NEW_TOKEN\";\n    String b = \"NEW_TOKEN\";\n}\n", File.ReadAllText(openFile));
            Assert.Equal("class Closed {\n    String c = \"NEW_TOKEN\";\n}\n", File.ReadAllText(closedFile));
            // Open file outside the workspace must never be changed.
            Assert.Equal("class Outside {\n    String d = \"OLD_TOKEN\";\n}\n", File.ReadAllText(outsideFile));

            // One Undo step on Open.java reverts both replacements together.
            OpenDocument openDoc = OpenDoc(window, openFile);
            openDoc.Document.Undo();
            Assert.Equal("class Open {\n    String a = \"OLD_TOKEN\";\n    String b = \"OLD_TOKEN\";\n}\n", openDoc.Document.Snapshot.ToString());

            OpenDocument closedDoc = OpenDoc(window, closedFile);
            Assert.Equal(personFile, window.SourcePath);
            closedDoc.Document.Undo();
            Assert.Equal("class Closed {\n    String c = \"OLD_TOKEN\";\n}\n", closedDoc.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
            TestFolders.Delete(outsideFolder);
        }
    }

    [AvaloniaFact]
    public async Task APreparedReplacementDoesNotWriteAfterTheWindowChangesFolder()
    {
        string first = TestFolders.Create("wayfarer-mcp-replace-before-");
        string second = TestFolders.Create("wayfarer-mcp-replace-after-");
        string file = Path.Combine(first, "Closed.java");
        File.WriteAllText(file, "class Closed { String value = \"OLD\"; }\n");
        File.WriteAllText(Path.Combine(second, "Main.java"), "class Main {}\n");
        string person = Path.Combine(first, "Person.java");
        File.WriteAllText(person, "class Person {}\n");
        EditorWindow window = await OpenedAsync(first, person);
        try
        {
            SearchQuery query = new("OLD", false, false, false);
            FilesFound found = await window.SearchFilesAsync(query, new SearchScope(SearchScopeKind.Project, null, null, true, null, null), Cancel, int.MaxValue);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.AgentReplacementPrepared = async () =>
            {
                entered.TrySetResult();
                await release.Task;
            };
            Task<(IReadOnlyList<SearchMatch>, IReadOnlyList<string>, IReadOnlyList<string>, IReadOnlyList<(string Path, string Why)>)> replacing =
                window.ReplaceInFilesDetailedAsync(query, "NEW", found.Matches, Cancel);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            await window.OpenWorkspaceAsync(second, Cancel);
            release.TrySetResult();

            await Assert.ThrowsAnyAsync<Exception>(async () => await replacing);
            Assert.Equal("class Closed { String value = \"OLD\"; }\n", File.ReadAllText(file));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(first);
            WorkspaceTrust.TakeBack(second);
            TestFolders.Delete(first);
            TestFolders.Delete(second);
        }
    }

    [AvaloniaFact]
    public async Task MultiBatchMcpReplacementStopsWhenWorkspaceChangesBetweenBatches()
    {
        string first = TestFolders.Create("wayfarer-mcp-batch-before-");
        string second = TestFolders.Create("wayfarer-mcp-batch-after-");
        string[] files = [.. Enumerable.Range(0, 5).Select(i => Path.Combine(first, $"File{i}.java"))];
        foreach (string path in files)
        {
            File.WriteAllText(path, $"class {Path.GetFileNameWithoutExtension(path)} {{ String value = \"OLD_TOKEN\"; }}\n");
        }
        string person = Path.Combine(first, "Person.java");
        File.WriteAllText(person, "class Person {}\n");
        string otherMain = Path.Combine(second, "Main.java");
        File.WriteAllText(otherMain, "class Main {}\n");
        EditorWindow window = await OpenedAsync(first, person);
        try
        {
            window.ReplaceBatchLimit = 2;
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int prepared = 0;
            window.AgentReplacementPrepared = async () =>
            {
                if (++prepared == 2)
                {
                    entered.TrySetResult();
                    await release.Task;
                }
            };
            Task<CallToolResult> replacing = McpWindowTests.Refused(agent, McpTools.ReplaceInFiles, new()
            {
                ["text"] = "OLD_TOKEN",
                ["replacement"] = "NEW_TOKEN",
            });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            // Batch 0 modified exactly 2 files in memory behind the active tab before Batch 1 was prepared.
            Assert.Equal(2, files.Count(p => window.FindOpenDocument(p)?.Snapshot.ToString().Contains("NEW_TOKEN", StringComparison.Ordinal) == true));
            await window.OpenWorkspaceAsync(second, Cancel);
            release.TrySetResult();

            CallToolResult result = await replacing;
            Assert.True(result.IsError == true);
            // MCP saves touched documents only after ReplaceInFilesCountsAsync completes, so a mid-replace folder switch leaves disk untouched.
            Assert.All(files, p => Assert.Contains("OLD_TOKEN", File.ReadAllText(p), StringComparison.Ordinal));
            window.OpenSource(otherMain);
            Assert.False(window.UndoThere(false));
        }
        finally
        {
            window.AgentReplacementPrepared = null;
            window.Close();
            WorkspaceTrust.TakeBack(first);
            WorkspaceTrust.TakeBack(second);
            TestFolders.Delete(first);
            TestFolders.Delete(second);
        }
    }

    private static OpenDocument OpenDoc(EditorWindow window, string path) =>
        window.EditorTabs.Tabs.Single(t => PathNames.Same(t.Document.Path, path)).Document;

    private static async Task<EditorWindow> OpenedAsync(string folder, string openFile)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        window.OpenSource(openFile);
        return window;
    }
}
