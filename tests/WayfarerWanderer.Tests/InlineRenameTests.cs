using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>Rename Symbol in the editor, as IntelliJ IDEA renames in place: the name and its uses in the file are boxed and
/// typed over together, Enter renames the symbol across the workspace (saving first), and Escape or a caret moved off the
/// name puts the old name back.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class InlineRenameTests
{
    private const string Target = "class Target {\n    int value = 1;\n    int other = value;\n}\n";
    private const string Caller = "class Caller {\n    int read(Target t) { return t.value; }\n}\n";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task TypingRenamesEveryUseInPlaceAndEnterRenamesAcrossFiles()
    {
        await WithTargetAsync(async (window, folder, targetFile, callerFile, renames) =>
        {
            // An unsaved change elsewhere in the file: Enter saves it before the rename reads the files.
            window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
            string edited = "// note\n" + Target;
            int value = edited.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Single(value + 2);

            await StartAsync(window);
            Assert.True(window.Editor.IsInSnippet);
            int use = edited.LastIndexOf("value", StringComparison.Ordinal);
            Assert.Equal([new TextRange(value, 5), new TextRange(use, 5)], window.Editor.SnippetPlaces);

            window.KeyTextInput("count");
            Assert.Equal(edited.Replace("value", "count", StringComparison.Ordinal), window.Editor.Document.Snapshot.ToString());
            Assert.Empty(renames);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Settled(() => renames.Count == 1 && window.StatusText?.StartsWith("Renamed", StringComparison.Ordinal) == true);
            Assert.False(window.IsRenamingInline);
            Assert.Equal("count", renames[0]);
            Assert.Equal("Renamed value to count in 2 files.", window.StatusText);
            string renamed = edited.Replace("value", "count", StringComparison.Ordinal);
            Assert.Equal(renamed, File.ReadAllText(targetFile));
            Assert.Equal(Caller.Replace("value", "count", StringComparison.Ordinal), File.ReadAllText(callerFile));
            Assert.Equal(renamed, window.Editor.Document.Snapshot.ToString());
            Assert.False(window.Editor.Document.IsModified);
            // The caret stays where it was in the name.
            Assert.Equal(value + 2, window.Editor.Selections.Primary.Caret);
        });
    }

    [AvaloniaFact]
    public async Task EscapePutsTheOldNameBackAndRenamesNothing()
    {
        await WithTargetAsync(async (window, folder, targetFile, callerFile, renames) =>
        {
            int value = Target.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Single(value);
            await StartAsync(window);
            window.KeyTextInput("count");
            Assert.True(window.Editor.Document.IsModified);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.IsRenamingInline);
            Assert.False(window.Editor.IsInSnippet);
            Assert.Equal(Target, window.Editor.Document.Snapshot.ToString());
            Assert.False(window.Editor.Document.IsModified);
            Assert.Equal(value, window.Editor.Selections.Primary.Caret);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(renames);
            Assert.Equal(Target, File.ReadAllText(targetFile));
        });
    }

    [AvaloniaFact]
    public async Task MovingTheCaretOffTheNameCancels()
    {
        await WithTargetAsync(async (window, folder, targetFile, callerFile, renames) =>
        {
            window.Editor.Selections = SelectionSet.Single(Target.IndexOf("value", StringComparison.Ordinal));
            await StartAsync(window);
            window.KeyTextInput("count");

            window.Editor.Selections = SelectionSet.Single(0);
            await Settled(() => !window.IsRenamingInline);
            Assert.Equal(Target, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(0, window.Editor.Selections.Primary.Caret);
            Assert.Empty(renames);
        });
    }

    [Fact]
    public void TheNameIsTheSelectionOrTheWordTheCaretTouches()
    {
        TextSnapshot text = TextSnapshot.From("int $x_1 = a + 2;");
        Assert.Equal(new TextRange(4, 4), EditorWindow.NameAt(text, new Selection(5, 5)));
        Assert.Equal(new TextRange(4, 4), EditorWindow.NameAt(text, new Selection(8, 8)));
        Assert.Equal(new TextRange(0, 3), EditorWindow.NameAt(text, new Selection(0, 3)));
        Assert.Null(EditorWindow.NameAt(text, new Selection(10, 10)));
        Assert.Null(EditorWindow.NameAt(text, new Selection(15, 15)));
        Assert.Null(EditorWindow.NameAt(text, new Selection(0, 8)));
    }

    private static async Task StartAsync(EditorWindow window)
    {
        Assert.True(window.Actions.TryExecute(EditorWindow.RenameAction));
        await Settled(() => window.IsRenamingInline);
    }

    private static async Task WithTargetAsync(Func<EditorWindow, string, string, string, List<string>, Task> body)
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-inline-rename-").FullName);
        string targetFile = Path.Combine(folder, "Target.java");
        string callerFile = Path.Combine(folder, "Caller.java");
        File.WriteAllText(targetFile, Target);
        File.WriteAllText(callerFile, Caller);
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            window.OpenSource(targetFile);
            Assert.True(window.Editor.Focus());
            List<string> renames = [];
            TestLanguageSession.Install(window, folder, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/documentHighlight" => Highlights(window.Editor.Document.Snapshot),
                "textDocument/rename" => Rename(request.GetProperty("params").GetProperty("newName").GetString()!, renames,
                    window.Editor.Document.Snapshot, targetFile, callerFile),
                _ => null,
            }));
            await body(window, folder, targetFile, callerFile, renames);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Every "value" in the file, as the server highlights a field's uses.</summary>
    private static JsonElement Highlights(TextSnapshot text) =>
        JsonSerializer.SerializeToElement(Places(text).Select(r => new { range = Range(text, r), kind = 1 }).ToArray());

    private static JsonElement Rename(string newName, List<string> renames, TextSnapshot target, string targetFile, string callerFile)
    {
        renames.Add(newName);
        TextSnapshot caller = TextSnapshot.From(File.ReadAllText(callerFile));
        return JsonSerializer.SerializeToElement(new
        {
            changes = new Dictionary<string, object>
            {
                [new Uri(targetFile).AbsoluteUri] = Places(target).Select(r => new { range = Range(target, r), newText = newName }).ToArray(),
                [new Uri(callerFile).AbsoluteUri] = Places(caller).Select(r => new { range = Range(caller, r), newText = newName }).ToArray(),
            },
        });
    }

    private static List<TextRange> Places(TextSnapshot text)
    {
        string written = text.ToString();
        List<TextRange> places = [];
        for (int at = written.IndexOf("value", StringComparison.Ordinal); at >= 0; at = written.IndexOf("value", at + 1, StringComparison.Ordinal))
            places.Add(new TextRange(at, 5));
        return places;
    }

    private static object Range(TextSnapshot text, TextRange range)
    {
        TextPosition start = text.GetPosition(range.Start), end = text.GetPosition(range.End);
        return new { start = new { line = start.Line, character = start.Column }, end = new { line = end.Line, character = end.Column } };
    }

    private static async Task Settled(Func<bool> holds)
    {
        for (int i = 0; i < 300 && !holds(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(holds());
    }
}
