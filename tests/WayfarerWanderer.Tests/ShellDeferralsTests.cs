using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>The shell deferrals: the unified NavigationHistory (Back/Forward, Recent Locations, Last/Next
/// Edit Location), the editor's right-click context menu, What's New shown once after an update, the
/// Markdown preview following the editor's scroll both ways with the split turned under the editor, and
/// Local History's MCP tools with an agent's changes named in the history.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ShellDeferralsTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-shell-deferrals-").FullName);

    public ShellDeferralsTests()
    {
        Write("pom.xml", "<project />\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void TheUnifiedHistoryStepsBackForwardAndThroughEdits()
    {
        NavigationHistory history = new();
        history.Left("/a.java", 10);
        history.Left("/b.java", 20);
        Assert.True(history.CanBack);
        Assert.Equal(new HistoryPlace("/b.java", 20), history.TakeBack());
        history.SteppedTo(wasBack: true, new HistoryPlace("/b.java", 99));
        Assert.True(history.CanForward);
        Assert.Equal(new HistoryPlace("/b.java", 99), history.TakeForward());
        Assert.Equal(new HistoryPlace("/a.java", 10), history.TakeBack());

        string text = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"line{i}"));
        TextDocument document = new(text);
        TextSnapshot snapshot = document.Snapshot;
        history.Edited("/a.java", snapshot.GetLineStart(1), document);
        // A typing burst a few lines on replaces the place rather than adding another.
        history.Edited("/a.java", snapshot.GetLineStart(2), document);
        Assert.Single(history.Edits);
        history.Edited("/a.java", snapshot.GetLineStart(15), document);
        Assert.Equal(2, history.Edits.Count);
        Assert.Equal(snapshot.GetLineStart(2), history.LastEdit()?.Offset);
        Assert.Equal(snapshot.GetLineStart(15), history.NextEdit()?.Offset);
        Assert.Null(history.NextEdit());

        history.Left("/dir/a.java", 5);
        history.Moved("/dir", "/other");
        Assert.Equal("/other/a.java", history.TakeBack()?.Path);
        Assert.NotNull(history.Places);
    }

    [Fact]
    public void EditPlacesFollowTheirTextAndLastEditStartsFromWhereTheCaretStands()
    {
        string text = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"line{i}")) + "\n";
        TextDocument document = new(text);
        NavigationHistory history = new();
        history.Edited("/a.java", document.Snapshot.GetLineStart(2), document);
        history.Edited("/a.java", document.Snapshot.GetLineStart(15), document);
        Assert.Equal(2, history.Edits.Count);

        // Text inserted before an edited place carries it along.
        document.Edit([new TextEdit(0, 0, "x\ny\n")], SelectionSet.Single(0), SelectionSet.Single(4));
        Assert.Equal(document.Snapshot.GetLineStart(17), history.Edits[1].Offset);

        int newest = history.Edits[1].Offset;
        // Standing on the newest edit, Last goes to the one before it.
        Assert.Equal(history.Edits[0].Offset, history.LastEdit(("/a.java", newest))?.Offset);
        // Standing elsewhere (navigated away), Last goes to the newest edit itself, not past it.
        Assert.Equal(newest, history.LastEdit(("/a.java", 0))?.Offset);

        // One edit only: from elsewhere it is still there to go to; standing on it, there is no earlier.
        NavigationHistory single = new();
        single.Edited("/a.java", document.Snapshot.GetLineStart(3), document);
        int only = single.Edits[0].Offset;
        Assert.True(single.CanLastEditFrom(("/a.java", 0)));
        Assert.Equal(only, single.LastEdit(("/a.java", 0))?.Offset);
        Assert.False(single.CanLastEditFrom(("/a.java", only)));
        Assert.Null(single.LastEdit(("/a.java", only)));
        Assert.False(single.CanNextEditFrom(("/a.java", only)));
    }

    [AvaloniaFact]
    public async Task LastEditLocationGoesToTheOnlyEditFromElsewhereInTheWindow()
    {
        string main = Write("src/main/java/demo/Main.java",
            string.Join('\n', Enumerable.Range(0, 12).Select(i => $"line{i}")) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.ApplyEdits([new TextEdit(snapshot.GetLineStart(3), 0, "x")]);
            window.Editor.GoTo(new TextPosition(10, 0));
            Assert.True(window.RunFromMenu(A.LastEditLocation));
            Assert.Equal(3, window.Editor.CaretPosition.Line);
            Assert.False(window.RunFromMenu(A.LastEditLocation));
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void UpdatesStateClampsItsNotesShown()
    {
        Assert.Null(new UpdatesState { NotesShown = " " }.Clamped().NotesShown);
        Assert.Equal("1.2.3", new UpdatesState { NotesShown = " 1.2.3 " }.Clamped().NotesShown);
    }

    [AvaloniaFact]
    public async Task LastAndNextEditLocationStepThroughTheEditPlaces()
    {
        string main = Write("src/main/java/demo/Main.java",
            string.Join('\n', Enumerable.Range(0, 12).Select(i => $"line{i}")) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.ApplyEdits([new TextEdit(snapshot.GetLineStart(1), 0, "x")]);
            window.Editor.GoTo(new TextPosition(10, 0));
            snapshot = window.Editor.Document.Snapshot;
            window.Editor.ApplyEdits([new TextEdit(snapshot.GetLineStart(10), 0, "y")]);

            Assert.True(window.RunFromMenu(A.LastEditLocation));
            Assert.Equal(1, window.Editor.CaretPosition.Line);
            Assert.True(window.RunFromMenu(A.NextEditLocation));
            Assert.Equal(10, window.Editor.CaretPosition.Line);
            Assert.False(window.RunFromMenu(A.NextEditLocation));
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task TheEditorContextMenuListsGoToFindUsagesClipboardAndLocalHistory()
    {
        string main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    void run() {\n        int count;\n    }\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.Focus();
            window.Editor.GoTo(new TextPosition(4, 12));
            Assert.True(window.RunFromMenu(A.ShowContextMenu));
            ContextMenu menu = Assert.IsType<ContextMenu>(window.OpenContextMenu);
            List<string> headers = [];
            void Collect(object? items)
            {
                if (items is not System.Collections.IEnumerable entries)
                {
                    return;
                }
                foreach (object? entry in entries)
                {
                    if (entry is MenuItem item)
                    {
                        if (item.Header is string header)
                        {
                            headers.Add(header);
                        }
                        Collect(item.Items);
                    }
                }
            }
            Collect(menu.ItemsSource);
            Assert.Contains("Go to Declaration", headers);
            Assert.Contains("Find Usages", headers);
            Assert.Contains("Cut", headers);
            Assert.Contains("Copy", headers);
            Assert.Contains("Paste", headers);
            Assert.Contains("Copy Reference", headers);
            Assert.Contains("Rename Symbol…", headers);
            Assert.Contains("Show Context Actions", headers);
            Assert.Contains("Show History", headers);
            menu.Close();
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task MarkdownPreviewFollowsTheEditorScrollAndStacksUnderIt()
    {
        var lines = new List<string> { "# One", "" };
        for (int i = 0; i < 16; i++)
        {
            lines.Add($"Paragraph {i}.");
        }
        lines.Add("## Later");
        for (int i = 0; i < 80; i++)
        {
            lines.Add($"More {i}.");
        }
        int headingLine = lines.IndexOf("## Later");
        string notes = Write("notes.md", string.Join('\n', lines) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(notes);
            window.UpdateLayout();
            await Until(() => window.MarkdownPreview.Drawn > 0);
            Assert.True(window.MarkdownPreview.IsVisible);

            window.MarkdownPreview.SyncToLine(headingLine);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(headingLine, window.MarkdownPreview.TopLine());

            // Editor and Preview chosen again turns the split under the editor.
            window.ChooseLayout(WayfarerWanderer.App.Shell.State.PaneKind.Markdown, WayfarerWanderer.App.Shell.State.PaneView.Split);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WayfarerWanderer.App.Shell.State.PaneView.Stacked, window.Previews.Of(WayfarerWanderer.App.Shell.State.PaneKind.Markdown));
            Assert.Equal(2, Grid.GetRow(window.MarkdownPreview));

            if (EditorApplication.State is null)
            {
                // No state kept (a headless window): What's New once is a no-op, and opens nothing.
                window.ShowWhatsNewOnce();
                Assert.Null(window.WhatsNewShown);
            }
        }
        finally
        {
            window.SetLayout(WayfarerWanderer.App.Shell.State.PaneKind.Markdown, WayfarerWanderer.App.Shell.State.PaneView.Split);
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task MarkdownReverseScrollUsesVisualRowsWithWrappingAndARedrawKeepsItsBlock()
    {
        string longLine = string.Join(' ', Enumerable.Repeat("word", 60));
        var lines = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            lines.Add(longLine);
        }
        lines.Add("## Later");
        for (int i = 0; i < 30; i++)
        {
            lines.Add(longLine);
        }
        int headingLine = lines.IndexOf("## Later");
        string notes = Write("notes.md", string.Join('\n', lines) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(notes);
            window.Editor.SoftWrap = true;
            window.UpdateLayout();
            await Until(() => window.MarkdownPreview.Drawn > 0);
            Assert.True(window.MarkdownPreview.IsVisible);
            Assert.True(window.Editor.PointOf(window.Editor.Document.Snapshot.GetLineStart(headingLine)).Y >= 0);

            // The preview scrolled to the heading scrolls the editor by visual rows: its wrapped lines
            // above take rows of their own, so line-times-height would land lines early.
            window.MarkdownPreview.SyncToLine(headingLine);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(headingLine, window.Editor.LinesShown.First);

            // A redraw (typing pauses) restores the preview's scroll to the same block once its new
            // blocks are arranged, not before.
            int drawn = window.MarkdownPreview.Drawn;
            window.Editor.Document.Edit([new TextEdit(0, 1, "W")], window.Editor.Selections, window.Editor.Selections);
            await Until(() => window.MarkdownPreview.Drawn > drawn);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(headingLine, window.MarkdownPreview.TopLine());
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task MarkdownReverseScrollUsesVisualRowsWithFolds()
    {
        var lines = new List<string> { "# One", "" };
        for (int i = 0; i < 16; i++)
        {
            lines.Add($"Paragraph {i}.");
        }
        lines.Add("## Later");
        for (int i = 0; i < 40; i++)
        {
            lines.Add($"More {i}.");
        }
        int headingLine = lines.IndexOf("## Later");
        string notes = Write("notes.md", string.Join('\n', lines) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(notes);
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.SetFoldRegions([new Passenger.Editor.FoldRegion(
                snapshot.GetLineStart(2), snapshot.GetLine(10).End, Passenger.Editor.FoldPlaceholder.Hidden, Folded: true)]);
            window.UpdateLayout();
            await Until(() => window.MarkdownPreview.Drawn > 0);
            Assert.Contains(window.Editor.FoldRegions, r => r.Folded);

            window.MarkdownPreview.SyncToLine(headingLine);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(headingLine, window.Editor.LinesShown.First);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task ChoosingAThemeInThePickerKeepsItsIconsAndItsFileIconThemeBesideIt()
    {
        string? prior = Environment.GetEnvironmentVariable(StateStore.Variable);
        string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-theme-state-").FullName);
        Environment.SetEnvironmentVariable(StateStore.Variable, state);
        try
        {
            Write("theme-source/passenger-themes.json", "{\"themes\": [\"themes/icons-theme.json\"]}");
            Write("theme-source/themes/icons-theme.json", """
                {
                  "format": 1,
                  "name": "Iconic",
                  "icons": { "FileIcon.Java": "icons/java.svg" },
                  "iconTheme": { "dark": { "file": "icons/dark-icons.json" } }
                }
                """);
            Write("theme-source/themes/icons/java.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"4\" height=\"4\"/></svg>");
            Write("theme-source/themes/icons/file.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"2\" height=\"2\"/></svg>");
            Write("theme-source/themes/icons/dark-icons.json", """
                {
                  "iconDefinitions": {
                    "java": { "iconPath": "java.svg" },
                    "file": { "iconPath": "file.svg" }
                  },
                  "file": "file",
                  "fileExtensions": { "java": "java" }
                }
                """);
            ThemeSource source = new(ThemeSourceKind.Folder, Path.Combine(root, "theme-source"));
            ListedTheme listed = await ThemeSourceReads.FileAsync(source, source, "themes/icons-theme.json", false, ThemeResources.Kinds, TestContext.Current.CancellationToken);
            Assert.NotNull(listed.Read.Read);
            Assert.Null(await ThemeListing.KeepAsync(listed, "Iconic"));

            // Its own icon, its icon theme's JSON and that theme's SVGs are all kept beside it.
            Assert.NotNull(KeptThemes.Beside(source, false, "Iconic", "icons/java.svg"));
            Assert.NotNull(KeptThemes.Beside(source, false, "Iconic", "iconTheme/beside/icons/dark-icons.json"));
            Assert.NotNull(KeptThemes.Beside(source, false, "Iconic", "iconTheme/beside/icons/java.svg"));

            // The typed runtime reader takes SVGs and icon JSON (a bitmap reader refused both).
            Assert.NotNull(KeptThemes.Asset(source, false, "Iconic", "icons/java.svg"));
            Assert.NotNull(KeptThemes.Asset(source, false, "Iconic", "iconTheme/beside/icons/dark-icons.json"));
            Assert.Null(KeptThemes.Asset(source, false, "Iconic", "icons/java.png"));

            // Laid from those kept assets, the theme gives its icon and its file icon theme.
            Avalonia.Controls.ResourceDictionary? laid = ThemeIcons.Dictionary(listed.Read.Read!,
                path => KeptThemes.Asset(source, false, "Iconic", path));
            Assert.NotNull(laid);
            Avalonia.Styling.ThemeVariant dark = Avalonia.Styling.ThemeVariant.Dark;
            System.Collections.Generic.IDictionary<object, object?> darkIcons =
                (System.Collections.Generic.IDictionary<object, object?>)laid!.ThemeDictionaries[dark];
            Assert.True(darkIcons.ContainsKey("FileIcon.Java"));
            Assert.True(darkIcons.ContainsKey(IconThemeIcons.Key));
        }
        finally
        {
            Environment.SetEnvironmentVariable(StateStore.Variable, prior);
            try
            {
                Directory.Delete(state, recursive: true);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    [AvaloniaFact]
    public async Task LocalHistoryToolsListLabelAndRevertThroughMcp()
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-mcp-history-").FullName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Main.java"), "class Main {\n}\n");
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-mcp-history-state-").FullName);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        window.OpenSource(Path.Combine(folder, "Main.java"));
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            await McpWindowTests.CallAsync(agent, McpTools.Edit, new Dictionary<string, object?>
            {
                ["path"] = "Main.java",
                ["oldText"] = "class Main {",
                ["newText"] = "class Main { // changed",
            });

            CallToolResult labeled = await McpWindowTests.CallAsync(agent, McpTools.LocalHistoryLabel, new Dictionary<string, object?>
            {
                ["name"] = "checkpoint",
            });
            Assert.Contains("Label checkpoint put", McpWindowTests.Text(labeled), StringComparison.Ordinal);

            CallToolResult listed = await McpWindowTests.CallAsync(agent, McpTools.LocalHistory, new Dictionary<string, object?>
            {
                ["path"] = "Main.java",
            });
            JsonElement history = McpWindowTests.Json(listed);
            JsonElement rows = history.GetProperty("rows");
            Assert.True(rows.GetArrayLength() >= 2, history.GetRawText());
            Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("label").GetBoolean()
                && r.GetProperty("title").GetString()?.Contains("checkpoint", StringComparison.Ordinal) == true);
            // The agent's edit is named by its tool.
            Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("title").GetString()?.Contains("test-agent", StringComparison.Ordinal) == true);
            long editSet = rows.EnumerateArray().First(r => !r.GetProperty("label").GetBoolean()).GetProperty("set").GetInt64();

            CallToolResult before = await McpWindowTests.CallAsync(agent, McpTools.LocalHistory, new Dictionary<string, object?>
            {
                ["path"] = "Main.java",
                ["set"] = editSet,
            });
            JsonElement beforeJson = McpWindowTests.Json(before);
            Assert.True(beforeJson.GetProperty("exists").GetBoolean());
            Assert.Contains("class Main {", beforeJson.GetProperty("text").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain("changed", beforeJson.GetProperty("text").GetString(), StringComparison.Ordinal);

            CallToolResult reverted = await McpWindowTests.CallAsync(agent, McpTools.LocalHistoryRevert, new Dictionary<string, object?>
            {
                ["path"] = "Main.java",
                ["set"] = editSet,
            });
            Assert.Contains("is as it was before change set", McpWindowTests.Text(reverted), StringComparison.Ordinal);
            Assert.DoesNotContain("// changed", File.ReadAllText(Path.Combine(folder, "Main.java")), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }
}
