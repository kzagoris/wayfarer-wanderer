using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Item 6 Step 6a: Extend and Shrink Selection through a server's selection ranges (or the syntactic
/// fallback chain), the caret's resting highlights with reads and writes apart, Highlight Usages in File
/// keeping them until Escape, and Next and Previous Usage (and F3 and Shift+F3 while they are kept) stepping
/// through them.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SelectionAndUsageHighlightTests
{
    private const string UsageSource =
        "class Main {\n    int value = 1;\n    int other = value;\n    int again() { return value; }\n}\n";
    private const string StringSource =
        "class Main {\n    String run() {\n        return greet(\"hi (there) value\", value);\n    }\n}\n";
    private const string StringSourceKotlin =
        "class Main {\n    fun run(): String {\n        return greet(\"hi (there) value\", value)\n    }\n}\n";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public void EverySelectionAndUsageActionIsRegisteredPlacedFindableBoundAndGreyedWithNoFile()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            (string Id, string Title, string Menu)[] expected =
            [
                (A.ExtendSelection, "Extend Selection", "Edit"),
                (A.ShrinkSelection, "Shrink Selection", "Edit"),
                (A.HighlightUsages, "Highlight Usages in File", "Edit/Find"),
                (A.NextUsage, "Next Usage", "Edit/Find"),
                (A.PreviousUsage, "Previous Usage", "Edit/Find"),
            ];
            foreach ((string id, string title, string menu) in expected)
            {
                Assert.NotNull(window.Actions.Registry[id]);
                Assert.Equal(title, window.Actions.Registry[id]!.Title);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path.StartsWith(menu, StringComparison.Ordinal));
                Assert.Contains(window.Actions.Find(title), action => action.Id == id);
                Assert.Equal(Refusals.NoFile, window.Actions.Registry.WhyNot(id, window.Actions.Registry.Context()));
            }
            Assert.Equal("app.code.nextUsage", A.NextUsage);
            Assert.Equal("app.code.previousUsage", A.PreviousUsage);
            Assert.Equal("app.code.highlightUsages", A.HighlightUsages);
            Assert.Equal("app.editor.extendSelection", A.ExtendSelection);
            Assert.Equal("app.editor.shrinkSelection", A.ShrinkSelection);

            var intellij = A.Keymap(Passenger.Editor.KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
            bool mac = OperatingSystem.IsMacOS();
            Assert.Equal(A.NextUsage, intellij.ActionFor(Shortcut.Parse(mac ? "meta alt DOWN" : "control alt DOWN")));
            Assert.Equal(A.PreviousUsage, intellij.ActionFor(Shortcut.Parse(mac ? "meta alt UP" : "control alt UP")));
            Assert.Equal(A.ExtendSelection, intellij.ActionFor(Shortcut.Parse(mac ? "alt UP" : "control W")));
            Assert.Equal(A.ShrinkSelection, intellij.ActionFor(Shortcut.Parse(mac ? "alt DOWN" : "control shift W")));
            Assert.Equal(A.HighlightUsages, intellij.ActionFor(Shortcut.Parse(mac ? "meta shift F7" : "control shift F7")));
            Assert.Contains(intellij.ShortcutsFor(A.NextUsage), s => s.Second is null);
            Assert.Contains(intellij.ShortcutsFor(A.PreviousUsage), s => s.Second is null);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ExtendThroughTheServersSelectionRangesAndShrinkBackExactly()
    {
        const string source = "class Main {\n    int run() {\n        return value + other;\n    }\n}\n";
        await WithSourceAsync(source, "Main.java", installServer: true, async window =>
        {
            int value = source.IndexOf("value", StringComparison.Ordinal);
            int caret = value + 2;
            window.Editor.Selections = SelectionSet.Single(caret);

            await window.ExtendSelectionAsync();
            Assert.Equal("value", SelectedText(window));
            await window.ExtendSelectionAsync();
            Assert.Equal("return value + other;", SelectedText(window));
            await window.ExtendSelectionAsync();
            Assert.Equal(source, SelectedText(window));

            Assert.True(window.ShrinkSelection());
            Assert.Equal("return value + other;", SelectedText(window));
            Assert.True(window.ShrinkSelection());
            Assert.Equal("value", SelectedText(window));
            Assert.True(window.ShrinkSelection());
            Assert.Equal(caret, window.Editor.Selections.Primary.Caret);
            Assert.True(window.Editor.Selections.Primary.IsEmpty);
            Assert.False(window.ShrinkSelection());
            Assert.NotNull(window.Actions.Registry.WhyNot(A.ShrinkSelection, window.Actions.Registry.Context()));

            await window.ExtendSelectionAsync();
            Assert.Equal("value", SelectedText(window));
            // A manual move empties the chain, and an edit empties it again.
            window.Editor.Selections = SelectionSet.Single(0);
            Assert.False(window.ShrinkSelection());
            Assert.Equal(0, window.Editor.Selections.Primary.Caret);
            window.Editor.Selections = SelectionSet.Single(caret);
            await window.ExtendSelectionAsync();
            Assert.Equal("value", SelectedText(window));
            window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
            Assert.False(window.ShrinkSelection());
        });
    }

    [AvaloniaFact]
    public async Task ExtendThroughTheServersSelectionRangesAtEveryCaret()
    {
        const string source = "class Main {\n    int run() {\n        int a = first;\n        return second;\n    }\n}\n";
        await WithSourceAsync(source, "Main.java", installServer: true, async window =>
        {
            int first = source.IndexOf("first", StringComparison.Ordinal);
            int second = source.IndexOf("second", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Create(
                [new Selection(first + 1, first + 1), new Selection(second + 1, second + 1)], primary: 0);

            await window.ExtendSelectionAsync();
            Assert.Equal(["first", "second"], SelectedTexts(window));
            await window.ExtendSelectionAsync();
            Assert.Equal(["int a = first;", "return second;"], SelectedTexts(window));
            Assert.True(window.ShrinkSelection());
            Assert.Equal(["first", "second"], SelectedTexts(window));
            Assert.True(window.ShrinkSelection());
            Assert.Equal([first + 1, second + 1], window.Editor.Selections.Items.Select(s => s.Caret).ToArray());
        });
    }

    [AvaloniaFact]
    public async Task ExtendFallsBackToTheSyntacticChainInAKotlinFileWithNoServer()
    {
        await WithSourceAsync(StringSourceKotlin, "Main.kt", installServer: false, async window =>
        {
            int inside = StringSourceKotlin.IndexOf("value", StringComparison.Ordinal) + 2;
            window.Editor.Selections = SelectionSet.Single(inside);
            await window.ExtendSelectionAsync();
            Assert.Equal("value", SelectedText(window));
            await window.ExtendSelectionAsync();
            Assert.Equal("hi (there) value", SelectedText(window));
            await window.ExtendSelectionAsync();
            Assert.Equal("\"hi (there) value\"", SelectedText(window));
            Assert.True(window.ShrinkSelection());
            Assert.Equal("hi (there) value", SelectedText(window));
        });
    }

    [AvaloniaFact]
    public void TheFallbackChainOnJavaWidensWordStringBracketsLineBlockAndFile()
    {
        TextSnapshot text = TextSnapshot.From(StringSource);
        int caret = StringSource.IndexOf("value", StringComparison.Ordinal) + 2;
        List<string> steps = Chain(text, caret);
        Assert.Equal(
        [
            "value",
            "hi (there) value",
            "\"hi (there) value\"",
            "\"hi (there) value\", value",
            "(\"hi (there) value\", value)",
            "return greet(\"hi (there) value\", value);",
            "        return greet(\"hi (there) value\", value);",
            "\n        return greet(\"hi (there) value\", value);\n    ",
            "{\n        return greet(\"hi (there) value\", value);\n    }",
            "\n    String run() {\n        return greet(\"hi (there) value\", value);\n    }\n",
            "{\n    String run() {\n        return greet(\"hi (there) value\", value);\n    }\n}",
            StringSource,
        ], steps);
    }

    [AvaloniaFact]
    public void TheFallbackChainOnKotlinWidensWordStringBracketsLineAndBracketsInCommentsOpenNothing()
    {
        TextSnapshot text = TextSnapshot.From(StringSourceKotlin);
        int caret = StringSourceKotlin.IndexOf("value", StringComparison.Ordinal) + 2;
        List<string> steps = Chain(text, caret);
        Assert.Equal("value", steps[0]);
        Assert.Equal("hi (there) value", steps[1]);
        Assert.Equal("\"hi (there) value\"", steps[2]);
        Assert.Equal("\"hi (there) value\", value", steps[3]);
        Assert.Equal("(\"hi (there) value\", value)", steps[4]);
        Assert.Equal("return greet(\"hi (there) value\", value)", steps[5]);
        Assert.Equal(StringSourceKotlin, steps[^1]);
        Assert.Null(SelectionExpander.NextRange(text, TextRange.FromBounds(0, text.Length)));

        const string commented =
            "class Main {\n    int run() {\n        // ( open\n        return value;\n        // ) close\n    }\n}\n";
        TextSnapshot commentedText = TextSnapshot.From(commented);
        int at = commented.IndexOf("return value", StringComparison.Ordinal) + "return ".Length + 2;
        List<string> widened = Chain(commentedText, at);
        Assert.Equal("value", widened[0]);
        Assert.Equal("return value;", widened[1]);
        Assert.Equal("        return value;", widened[2]);
        // The two comment brackets paired would widen to the stretch between them; they are no pair.
        Assert.DoesNotContain("\n        return value;\n        // ", widened);
        Assert.Equal(commented, widened[^1]);
    }

    [AvaloniaFact]
    public void ComparisonOperatorsAreNotGenericBracketsButTypeArgumentsAre()
    {
        const string comparison = "class Main {\n    boolean check() {\n        if (a < b && c > d) { return true; }\n    }\n}\n";
        TextSnapshot compared = TextSnapshot.From(comparison);
        int inside = comparison.IndexOf("b &&", StringComparison.Ordinal);
        List<string> comparedSteps = Chain(compared, inside);
        Assert.DoesNotContain(" b && c ", comparedSteps);
        Assert.DoesNotContain("< b && c >", comparedSteps);

        const string generic = "class Main {\n    Map<String, List<Integer>> values;\n}\n";
        TextSnapshot typed = TextSnapshot.From(generic);
        int integer = generic.IndexOf("Integer", StringComparison.Ordinal) + 2;
        List<string> steps = Chain(typed, integer);
        int at = -1;
        foreach (string expected in new[] { "Integer", "List<Integer>", "String, List<Integer>", "<String, List<Integer>>" })
        {
            int found = steps.IndexOf(expected);
            Assert.True(found > at, $"{expected} missing after step {at} in: {string.Join(" | ", steps)}");
            at = found;
        }
    }

    [AvaloniaFact]
    public async Task TheRestingCaretHighlightsReadsAndWritesAndLetsThemGoInWhitespace()
    {
        await WithSourceAsync(UsageSource, "Main.java", installServer: true, async window =>
        {
            int value = UsageSource.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Single(value + 2);
            await Settled(() => window.Editor.UsageHighlights.Count == 3);
            Assert.True(window.Editor.UsageHighlights[0].IsWrite);
            Assert.False(window.Editor.UsageHighlights[1].IsWrite);
            Assert.False(window.Editor.UsageHighlights[2].IsWrite);
            Assert.False(window.Editor.UsagesKept);
            Assert.Equal(value, window.Editor.UsageHighlights[0].Range.Start);

            int whitespace = UsageSource.IndexOf('\n');
            window.Editor.Selections = SelectionSet.Single(whitespace);
            Assert.Empty(window.Editor.UsageHighlights);
        });
    }

    [AvaloniaFact]
    public async Task HighlightUsagesInFilePinsThemUntilToggledOrEscapeAndStepsThroughThem()
    {
        await WithSourceAsync(UsageSource, "Main.java", installServer: true, async window =>
        {
            int value = UsageSource.IndexOf("value", StringComparison.Ordinal);
            window.Editor.Selections = SelectionSet.Single(value + 2);
            Assert.True(window.Actions.TryExecute(A.HighlightUsages));
            await Settled(() => window.Editor.UsagesKept && window.Editor.UsageHighlights.Count == 3);
            Assert.Equal("3 usages highlighted", window.StatusText);

            // Pinned: a move into whitespace keeps them.
            window.Editor.Selections = SelectionSet.Single(UsageSource.IndexOf('\n'));
            Assert.Equal(3, window.Editor.UsageHighlights.Count);
            Assert.True(window.Editor.UsagesKept);

            int first = window.Editor.UsageHighlights[0].Range.Start;
            int second = window.Editor.UsageHighlights[1].Range.Start;
            int third = window.Editor.UsageHighlights[2].Range.Start;
            Assert.True(window.Actions.TryExecute(A.NextUsage));
            Assert.Equal((first, "Usage 1 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));
            Assert.True(window.Actions.TryExecute(A.NextUsage));
            Assert.Equal((second, "Usage 2 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));
            Assert.True(window.Actions.TryExecute(A.PreviousUsage));
            Assert.Equal((first, "Usage 1 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));
            Assert.True(window.Actions.TryExecute(A.PreviousUsage));
            Assert.Equal((third, "Usage 3 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));

            // F3 and Shift+F3 step through the pinned usages while the find bar is shut.
            Assert.False(window.FindBar.IsVisible);
            Assert.True(window.Actions.TryExecute(A.FindNext));
            Assert.Equal((first, "Usage 1 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));
            Assert.True(window.Actions.TryExecute(A.FindPrevious));
            Assert.Equal((third, "Usage 3 of 3"), (window.Editor.Selections.Primary.Caret, window.StatusText));

            // On one of them, Highlight Usages in File again takes them away.
            Assert.True(window.Actions.TryExecute(A.HighlightUsages));
            Assert.False(window.Editor.UsagesKept);
            Assert.Empty(window.Editor.UsageHighlights);
            Assert.Equal("Cleared usage highlights", window.StatusText);
            Assert.NotNull(window.Actions.Registry.WhyNot(A.NextUsage, window.Actions.Registry.Context()));
            Assert.NotNull(window.Actions.Registry.WhyNot(A.PreviousUsage, window.Actions.Registry.Context()));

            // Pinned again, Escape takes them away.
            Assert.True(window.Actions.TryExecute(A.HighlightUsages));
            await Settled(() => window.Editor.UsagesKept && window.Editor.UsageHighlights.Count == 3);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.Editor.UsagesKept);
            Assert.Empty(window.Editor.UsageHighlights);
        });
    }

    [AvaloniaFact]
    public async Task OverlappingExplicitHighlightAsksCannotPinOutOfOrder()
    {
        await WithDelayedHighlightSourceAsync(UsageSource, async window =>
        {
            int value = UsageSource.IndexOf("value", StringComparison.Ordinal) + 2;
            window.Editor.Selections = SelectionSet.Single(value);
            Task first = window.HighlightUsagesInFileAsync();

            // The caret moves to another name and Highlight Usages runs again while the first ask is
            // still with the slow server: the newer ask supersedes it, so the first cannot pin last.
            int other = UsageSource.IndexOf("other", StringComparison.Ordinal) + 2;
            window.Editor.Selections = SelectionSet.Single(other);
            await window.HighlightUsagesInFileAsync();
            await first;

            Assert.True(window.Editor.UsagesKept);
            Assert.Single(window.Editor.UsageHighlights);
            Assert.Equal("other", window.Editor.Document.Snapshot.GetText(window.Editor.UsageHighlights[0].Range));
        });
    }

    private static async Task WithDelayedHighlightSourceAsync(string source, Func<EditorWindow, Task> body)
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-selection-usages-").FullName);
        string file = Path.Combine(folder, "Main.java");
        File.WriteAllText(file, source);
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            window.OpenSource(file);
            Assert.True(window.Editor.Focus());
            TestLanguageSession.Install(window, folder, responder: async (method, request, _) =>
            {
                if (method != "textDocument/documentHighlight")
                {
                    return null;
                }
                JsonElement position = request.GetProperty("params").GetProperty("position");
                int line = position.GetProperty("line").GetInt32();
                if (line == 1)
                {
                    // The first name's server is slow: its answer would land after the second ask's.
                    await Task.Delay(400);
                }
                return HighlightsOfWord(window.Editor.Document.Snapshot, line, position.GetProperty("character").GetInt32());
            });
            await body(window);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }

        static JsonElement HighlightsOfWord(TextSnapshot text, int line, int column)
        {
            string written = text.ToString();
            int offset = text.GetOffset(new TextPosition(line, column));
            int start = offset;
            while (start > 0 && (char.IsLetterOrDigit(written[start - 1]) || written[start - 1] == '_'))
            {
                start--;
            }
            int end = offset;
            while (end < written.Length && (char.IsLetterOrDigit(written[end]) || written[end] == '_'))
            {
                end++;
            }
            string word = written[start..end];
            List<int> places = [];
            for (int at = written.IndexOf(word, StringComparison.Ordinal); at >= 0; at = written.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                places.Add(at);
            }
            return JsonSerializer.SerializeToElement(places.Select((at, i) =>
            {
                TextRange range = new(at, word.Length);
                return new { range = Range(text, range), kind = i == 0 ? 3 : 2 };
            }).ToArray());
        }
    }

    private static List<string> Chain(TextSnapshot text, int caret)
    {
        List<string> steps = [];
        TextRange current = new(caret, 0);
        for (int i = 0; i < 24; i++)
        {
            TextRange? next = SelectionExpander.NextRange(text, current);
            if (next is null)
            {
                break;
            }
            steps.Add(text.GetText(next.Value));
            current = next.Value;
        }
        return steps;
    }

    private static string SelectedText(EditorWindow window) =>
        window.Editor.Document.Snapshot.GetText(window.Editor.Selections.Primary.Range);

    private static string[] SelectedTexts(EditorWindow window) =>
        [.. window.Editor.Selections.Items.Select(s => window.Editor.Document.Snapshot.GetText(s.Range))];

    private static async Task WithSourceAsync(string source, string fileName, bool installServer,
        Func<EditorWindow, Task> body)
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-selection-usages-").FullName);
        string file = Path.Combine(folder, fileName);
        File.WriteAllText(file, source);
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            window.OpenSource(file);
            Assert.True(window.Editor.Focus());
            if (installServer)
            {
                TestLanguageSession.Install(window, folder, responder: (method, request, _) =>
                    Task.FromResult<JsonElement?>(method switch
                    {
                        "textDocument/documentHighlight" => Highlights(window.Editor.Document.Snapshot),
                        "textDocument/selectionRange" => SelectionRanges(window.Editor.Document.Snapshot, request),
                        _ => null,
                    }));
            }
            await body(window);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Every "value" in the file: the first a write, the rest reads.</summary>
    private static JsonElement Highlights(TextSnapshot text)
    {
        string written = text.ToString();
        List<TextRange> places = [];
        for (int at = written.IndexOf("value", StringComparison.Ordinal); at >= 0; at = written.IndexOf("value", at + 1, StringComparison.Ordinal))
        {
            places.Add(new TextRange(at, 5));
        }
        return JsonSerializer.SerializeToElement(places.Select((r, i) => new { range = Range(text, r), kind = i == 0 ? 3 : 2 }).ToArray());
    }

    /// <summary>One chain per position asked for: the word there, its trimmed line, then the whole document.</summary>
    private static JsonElement SelectionRanges(TextSnapshot text, JsonElement request)
    {
        object[] nodes = [];
        JsonElement positions = request.GetProperty("params").GetProperty("positions");
        foreach (JsonElement position in positions.EnumerateArray())
        {
            int line = position.GetProperty("line").GetInt32();
            int column = position.GetProperty("character").GetInt32();
            int offset = text.GetOffset(new TextPosition(line, column));
            TextRange word = EditorWindow.NameAt(text, new Selection(offset, offset)) ?? new TextRange(offset, 0);
            LineSpan span = text.GetLine(line);
            int start = span.Start, end = span.End;
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }
            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
            object document = new { range = Range(text, new TextRange(0, text.Length)) };
            object lineNode = new { range = Range(text, TextRange.FromBounds(start, end)), parent = document };
            nodes = [.. nodes, new { range = Range(text, word), parent = lineNode }];
        }
        return JsonSerializer.SerializeToElement(nodes);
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
