using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using EditorActions = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>The sticky lines: the headings of the blocks the first line in sight is inside, pinned at the editor's top.
/// Adapted from Passenger's StickyLinesTests and CodeBlocksTests (19e87bfb0).</summary>
public sealed class StickyLinesTests
{
    private const int InSecondLoop = 28;

    /// <summary>Methods of three nested blocks each, a signature over two lines, their braces on lines of their own.</summary>
    private static string Nested(int methods)
    {
        StringBuilder text = new("public class Shop\n{\n");
        for (int i = 0; i < methods; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"    public void sell{i}(int count,\n        int price)\n    {{\n        open({i});\n        if (count > {i})\n        {{\n");
            text.Append(CultureInfo.InvariantCulture, $"            for (int one : many)\n            {{\n{string.Concat(Enumerable.Repeat("                take(one);\n", 6))}            }}\n            close({i});\n        }}\n    }}\n\n");
        }
        return text.Append("}\n").ToString();
    }

    private static (Window Window, CodeEditor Editor) Pinning(string text, double height = 700)
    {
        CodeEditor editor = new() { Document = new TextDocument(text), StickyLineLimit = 3 };
        editor.SetGuideSource(BlockReading.Brackets, null);
        Window window = new() { Width = 900, Height = height, Content = editor };
        window.Show();
        Settle(window);
        editor.Focus();
        return (window, editor);
    }

    internal static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static double Covered(CodeEditor editor) => editor.StickyLines.Count * editor.LineHeight;

    private static string[] Pinned(CodeEditor editor) => [.. editor.StickyLines.Select(line => editor.Document.Snapshot.GetLineText(line).Trim())];

    private static int FirstInSight(CodeEditor editor) =>
        editor.Document.Snapshot.GetLineFromOffset(editor.AccessibleText.OffsetAt(new Point(editor.Bounds.Width / 2, Covered(editor) + editor.LineHeight - 1)));

    private static void InSight(CodeEditor editor, string how)
    {
        double top = editor.PointOf(editor.Selections.Primary.Caret).Y;
        Assert.True(top >= Covered(editor) - 0.5 && top + editor.LineHeight <= editor.Bounds.Height + 0.5,
            $"{how} left the caret's line {editor.CaretPosition.Line} at {top:0.#}, where the pinned lines reach {Covered(editor):0.#}");
    }

    private static void ScrollToLine(Window window, CodeEditor editor, int line)
    {
        editor.ScrollTo(new Vector(0, line * editor.LineHeight));
        Settle(window);
    }

    [AvaloniaFact]
    public void TheHeadingsOfTheFirstLineInSightArePinned()
    {
        (Window window, CodeEditor editor) = Pinning(Nested(6));
        Assert.Empty(editor.StickyLines);
        ScrollToLine(window, editor, InSecondLoop);
        Assert.Equal(["public void sell1(int count,", "if (count > 1)", "for (int one : many)"], Pinned(editor));
        ScrollToLine(window, editor, InSecondLoop + 9);
        Assert.Equal(["public class Shop"], Pinned(editor));
        editor.StickyLineLimit = 1;
        ScrollToLine(window, editor, InSecondLoop);
        Assert.Equal(["for (int one : many)"], Pinned(editor));
        editor.StickyLineLimit = 3;
        // The text's last line is never covered, and a view too short for them has none.
        int count = editor.Document.Snapshot.LineCount;
        ScrollToLine(window, editor, count);
        Assert.True(Covered(editor) + editor.ScrollOffset.Y <= ((count - 1) * editor.LineHeight) + 0.5);
        window.Height = editor.LineHeight * 2.5;
        ScrollToLine(window, editor, InSecondLoop);
        Assert.Empty(editor.StickyLines);
        editor.Document = new TextDocument(string.Empty);
        Settle(window);
        Assert.Empty(editor.StickyLines);
        window.Close();
    }

    [AvaloniaFact]
    public void NothingAPersonGoesToLandsUnderThePinnedLines()
    {
        (Window window, CodeEditor editor) = Pinning(Nested(12), height: 420);
        TextSnapshot text = editor.Document.Snapshot;
        Random random = new(3226);
        for (int round = 0; round < 40; round++)
        {
            int line = random.Next(text.LineCount);
            editor.ScrollTo(new Vector(0, random.Next(text.LineCount) * editor.LineHeight * (round % 3 == 0 ? 0.97 : 1)));
            Settle(window);
            TextRange word = TextRange.FromBounds(TextNavigation.IndentEnd(text, text.GetLine(line)), text.GetLine(line).End);
            switch (round % 3)
            {
                case 0:
                    editor.GoTo(new TextPosition(line, 0));
                    break;
                case 1:
                    editor.GoTo(word);
                    break;
                default:
                    editor.Select(word);
                    break;
            }
            Settle(window);
            InSight(editor, $"Going to line {line} in round {round}");
            string action = (round % 3) switch { 0 => EditorActions.PageUp, 1 => EditorActions.PageDown, _ => EditorActions.Up };
            for (int i = 0; i < 4; i++)
            {
                Assert.True(editor.TryExecute(action));
                Settle(window);
                InSight(editor, $"{action} {i + 1} times from line {line}");
            }
        }
        window.Close();
    }

    [AvaloniaFact]
    public void PagesPassOverNoLine()
    {
        (Window window, CodeEditor editor) = Pinning(Nested(20), height: 420);
        int count = editor.Document.Snapshot.LineCount;
        int Last() => Math.Min(count - 1, (int)((editor.ScrollOffset.Y + editor.Bounds.Height + 0.5) / editor.LineHeight) - 1);
        int read = Last();
        for (int page = 0; read < count - 1; page++)
        {
            Assert.True(page < count, "Page Down never came to the end");
            editor.TryExecute(EditorActions.PageDown);
            Settle(window);
            Assert.True(FirstInSight(editor) <= read + 1, $"Page Down went from line {read} to {FirstInSight(editor)}");
            read = Last();
        }
        read = FirstInSight(editor);
        for (int page = 0; read > 0; page++)
        {
            Assert.True(page < count, "Page Up never came to the start");
            editor.TryExecute(EditorActions.PageUp);
            Settle(window);
            Assert.True(Last() >= read - 1, $"Page Up went from line {read} to a page ending at {Last()}");
            read = FirstInSight(editor);
        }
        window.Close();
    }

    [AvaloniaFact]
    public void APinnedLineTakesThePointerAndAPressGoesToIt()
    {
        (Window window, CodeEditor editor) = Pinning(Nested(6));
        List<int> gutter = [];
        int menus = 0;
        editor.GutterClicked += (_, click) => gutter.Add(click.Line);
        editor.ContextMenuRequested += (_, _) => menus++;
        ScrollToLine(window, editor, InSecondLoop);
        int method = editor.StickyLines[0];
        Point At(double x, int row) => editor.TranslatePoint(new Point(x, (row + 0.5) * editor.LineHeight), window)!.Value;
        window.MouseDown(At(300, 1), MouseButton.Right);
        window.MouseUp(At(300, 1), MouseButton.Right);
        Settle(window);
        Assert.Equal((0, 0), (menus, editor.Selections.Primary.Caret));
        window.MouseDown(At(4, 0), MouseButton.Left);
        window.MouseUp(At(4, 0), MouseButton.Left);
        Settle(window);
        Assert.Empty(gutter);
        Assert.Equal(new TextPosition(method, 4), editor.CaretPosition);
        Assert.Equal(1, editor.Selections.Count);
        InSight(editor, "A press on a pinned line");
        Assert.True(Math.Abs(editor.PointOf(editor.Selections.Primary.Caret).Y - Covered(editor)) < 1);
        window.Close();
    }

    [AvaloniaFact]
    public void FoldsWrappedLinesAndEditsKeepThePinnedLinesRight()
    {
        (Window window, CodeEditor editor) = Pinning(string.Concat(Enumerable.Range(0, 200).Select(i => $"line {i}\n")));
        TextSnapshot text = editor.Document.Snapshot;
        editor.GoTo(new TextPosition(51, 0));
        ScrollToLine(window, editor, 50);
        Assert.Empty(editor.StickyLines);
        FoldRegion[] folds = [.. Enumerable.Range(0, 3).Select(i => new FoldRegion(text.GetLine(10 + i).End, text.GetLine(180 - i).End, "..."))];
        editor.SetFoldRegions(folds);
        Settle(window);
        Assert.Equal([10, 11, 12], editor.StickyLines);
        InSight(editor, "Folds that came");
        // A folded block holds nothing in sight.
        editor.GoTo(new TextPosition(0, 0));
        Settle(window);
        editor.SetFoldRegions([folds[0] with { End = text.GetLine(190).End }, folds[1] with { End = text.GetLine(185).End }, folds[2] with { Folded = true }]);
        Settle(window);
        ScrollToLine(window, editor, 12);
        Assert.Equal([10, 11], editor.StickyLines);
        window.Close();

        (window, editor) = Pinning(Nested(6).Replace("take(one);", $"take({new string('x', 400)});", StringComparison.Ordinal));
        editor.SoftWrap = true;
        Settle(window);
        editor.GoTo(new TextPosition(InSecondLoop + 4, 20));
        Settle(window);
        InSight(editor, "A jump among wrapped lines");
        editor.ScrollTo(new Vector(0, editor.ScrollOffset.Y + editor.PointOf(editor.Document.Snapshot.GetLineStart(InSecondLoop + 5)).Y));
        Settle(window);
        Assert.Equal(["public void sell1(int count,", "if (count > 1)", "for (int one : many)"], Pinned(editor));
        editor.GoTo(new TextPosition(20, 0));
        ScrollToLine(window, editor, 0);
        editor.GoTo(new TextPosition(0, 0));
        editor.Type("// first\n");
        editor.GoTo(new TextPosition(InSecondLoop + 6, 20));
        editor.ScrollDownKeeping(editor.Selections.Primary.Caret, 5000);
        Settle(window);
        Assert.Equal("for (int one : many)", Pinned(editor)[^1]);
        window.Close();
    }

    /// <summary>Blocks of brackets and elements begun far above the lines read, with no fold to tell them (Groovy and HTML have
    /// none, Java none until its server has answered), are found by going up.</summary>
    [Fact]
    public void BlocksBegunFarAboveAreFoundWithoutFolds()
    {
        string lines = string.Concat(Enumerable.Repeat("        work();\n", 300));
        (BlockReading Reading, string Source, int[] Expected)[] rows =
        [
            (BlockReading.Brackets, $"class Shop {{\n    void first() {{\n{lines}    }}\n    /* a note\nat the left {{\n    */\n    void sell(int a,\n              int b) {{\n{lines}    }}\n}}\n", [0, 306]),
            (BlockReading.Brackets, $"class Shop\n{{\n    void sell()\n    {{\n{lines}    }}\n}}\n", [0, 2]),
            (BlockReading.Brackets, $"void one() {{\n{lines}}}\nvoid two() {{\n{lines}}}\n", [302]),
            // A selector begins with the sign a directive does, and an opening line stands left of what it holds but right of its heading.
            (BlockReading.Brackets, $"#app {{\n    .list {{\n{lines}    }}\n}}\n", [0, 1]),
            (BlockReading.Brackets, $"class Shop {{\n    void sell(int a,\n      int b) {{\n{lines}    }}\n}}\n", [0, 1]),
            (BlockReading.Elements, $"<html>\n  <body>\n    <!-- a\nnote -->\n    <div>\n{lines.Replace("work();", "<br/>", StringComparison.Ordinal)}    </div>\n  </body>\n</html>\n", [0, 1, 4]),
        ];
        foreach ((BlockReading reading, string source, int[] expected) in rows)
        {
            TextSnapshot text = TextSnapshot.From(source);
            int line = Array.FindLastIndex(source.Split('\n'), l => l.StartsWith("        ", StringComparison.Ordinal));
            CodeBlocks blocks = new();
            blocks.Read(text, [], reading, line - 5, line, 4);
            int[] found = new int[5];
            Assert.Equal(expected, found[..blocks.Headings(text, line, 4, found)]);
        }
    }

    [Fact]
    public void AHeadingIsTheLineItBeginsOn()
    {
        foreach ((BlockReading reading, string source, int line, int[] expected) in new (BlockReading, string, int, int[])[]
        {
            (BlockReading.Brackets, "fun shop(\n  a: Int,\n  b: Int\n) {\n  if (a) {\n    sell()\n  }\n}", 5, [0, 4]),
            (BlockReading.Brackets, "if (a) {\n  b();\n} else {\n  c();\n}", 3, [2]),
            (BlockReading.Brackets, "void m() {\n    open();\n    {\n        sell();\n    }\n}", 3, [0]),
            (BlockReading.Brackets, "{\n  \"items\": [\n    {\n      \"a\": 1\n    }\n  ]\n}", 3, [1]),
            (BlockReading.Brackets, "class A\n        extends B {\n    void m(int a,\n           int b)\n            throws C {\n        if (a == ')'\n                && b) {\n            sell();", 7, [0, 2, 5]),
            (BlockReading.Brackets, string.Concat(Enumerable.Repeat("  }\n", 5)), 3, []),
        })
        {
            TextSnapshot text = TextSnapshot.From(source);
            CodeBlocks blocks = new();
            blocks.Read(text, [], reading, 0, text.LineCount - 1, 4);
            int[] found = new int[5];
            Assert.Equal(expected, found[..blocks.Headings(text, line, 4, found)]);
        }
    }

    /// <summary>In the window, for each language: at the limit the member keeps its place, the rest going to the innermost blocks.</summary>
    [AvaloniaFact]
    public async Task EachLanguageKeepsTheMemberAPersonIsIn()
    {
        string root = TestFolders.Create("wayfarer-sticky-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            foreach ((string file, string code, string[] three, string[] one) in new (string, string, string[], string[])[]
            {
                ("Deep.java", "class Shop {\n    @Override\n    public void sell(int a,\n            int b) {\n        if (a) {\n            while (b) {\n                synchronized (c) {\n@                }\n            }\n        }\n    }\n}\n",
                    ["public void sell(int a,", "while (b) {", "synchronized (c) {"], ["public void sell(int a,"]),
                ("Shallow.java", "class Shop {\n    Shop(int a) {\n        if (a) {\n@        }\n    }\n}\n",
                    ["class Shop {", "Shop(int a) {", "if (a) {"], ["Shop(int a) {"]),
                ("Deep.kt", "class Shop {\n    private suspend fun sell(a: Int) {\n        run {\n            if (a) {\n                while (b) {\n@                }\n            }\n        }\n    }\n}\n",
                    ["private suspend fun sell(a: Int) {", "if (a) {", "while (b) {"], ["private suspend fun sell(a: Int) {"]),
                ("build.gradle", "class Tasks {\n    void sell(int a) {\n        if (a) {\n            while (b) {\n                if (c) {\n@                }\n            }\n        }\n    }\n}\n",
                    ["void sell(int a) {", "while (b) {", "if (c) {"], ["void sell(int a) {"]),
                ("deps.gradle", "subprojects {\n    dependencies {\n@    }\n}\n", ["subprojects {", "dependencies {"], ["dependencies {"]),
                ("build.gradle.kts", "tasks {\n    test {\n@    }\n}\n", ["tasks {", "test {"], ["test {"]),
                ("shop.ts", "class Shop {\n  sell(a: boolean) {\n    if (a) {\n      while (a) {\n        if (b) {\n@        }\n      }\n    }\n  }\n}\n",
                    ["sell(a: boolean) {", "while (a) {", "if (b) {"], ["sell(a: boolean) {"]),
                ("pom.xml", "<project>\n  <build>\n    <plugins>\n      <plugin>\n@      </plugin>\n    </plugins>\n  </build>\n</project>\n",
                    ["<build>", "<plugins>", "<plugin>"], ["<plugin>"]),
                ("page.html", "<html>\n  <body>\n    <div class=\"a\">\n@    </div>\n  </body>\n</html>\n", ["<html>", "<body>", "<div class=\"a\">"], ["<div class=\"a\">"]),
                ("app.yaml", "server:\n  tls:\n    names:\n@", ["server:", "tls:", "names:"], ["names:"]),
                ("shop.json", "{\n  \"a\": {\n    \"b\": [\n@    ]\n  }\n}\n", ["\"a\": {", "\"b\": ["], ["\"b\": ["]),
                ("Notes.md", "```\nif (ready) {\n@}\n```\n", [], []),
                ("notes.txt", "a {\n    b {\n@    }\n}\n", [], []),
            })
            {
                string opening = code[..code.IndexOf('@', file == "Deep.java" ? code.IndexOf("(c)", StringComparison.Ordinal) : 0)].TrimEnd('\n').Split('\n')[^1];
                string indent = opening[..(opening.Length - opening.TrimStart().Length)] + "  ";
                string body = Path.GetExtension(file) switch
                {
                    ".xml" => "<phase>test</phase>",
                    ".html" => "<br/>",
                    ".yaml" => "- one",
                    ".json" => "1,",
                    _ => "work();",
                };
                int at = code.IndexOf('@', file == "Deep.java" ? code.IndexOf("(c)", StringComparison.Ordinal) : 0);
                string path = Path.Combine(root, file);
                File.WriteAllText(path, code[..at] + string.Concat(Enumerable.Repeat(indent + body + "\n", 200)) + code[(at + 1)..]);
                window.OpenSource(path);
                CodeEditor editor = window.Editor;
                foreach ((int limit, string[] expected) in new[] { (3, three), (1, one) })
                {
                    editor.StickyLineLimit = limit;
                    editor.ScrollTo(new Vector(0, 180 * editor.LineHeight));
                    await Wait.UntilAsync(() => Pinned(editor).SequenceEqual(expected), $"{file} to pin {string.Join(" | ", expected)}",
                        () => string.Join(" | ", Pinned(editor)), TimeSpan.FromSeconds(10), () => Settle(window));
                }
            }
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }

    /// <summary>On by default, three lines, in every split; Settings turns them and the code map on and off at once.</summary>
    [AvaloniaFact]
    public async Task SettingsReachEverySplit()
    {
        string root = TestFolders.Create("wayfarer-sticky-settings-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        AppSettings saved = window.SettingsKept.Value;
        window.Show();
        try
        {
            Assert.Equal((true, 3, false), (new AppSettings().StickyLines, new AppSettings().StickyLineCount, new AppSettings().ShowCodeMap));
            string path = Path.Combine(root, "Shop.java");
            File.WriteAllText(path, Nested(12));
            window.OpenSource(path);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            CodeEditor[] editors = [.. window.Splits.Groups.Select(g => g.Editor)];
            Assert.Equal(2, editors.Length);
            foreach (CodeEditor editor in editors)
            {
                Assert.Equal(3, editor.StickyLineLimit);
                editor.ScrollTo(new Vector(0, InSecondLoop * editor.LineHeight));
            }
            await Wait.UntilAsync(() => editors.All(e => e.StickyLines.Count == 3), each: () => Settle(window));
            window.SettingsKept.Update(s => s with { StickyLineCount = 2, ShowCodeMap = true, CodeMapWidth = 60 });
            await Wait.UntilAsync(() => editors.All(e => e.StickyLines.Count == 2 && e.ShowCodeMap && e.CodeMapWidth == 60), each: () => Settle(window));
            window.SettingsKept.Update(s => s with { StickyLines = false, ShowCodeMap = false });
            await Wait.UntilAsync(() => editors.All(e => e.StickyLines.Count == 0 && !e.CodeMapShown), each: () => Settle(window));
        }
        finally
        {
            window.SettingsKept.Update(_ => saved);
            window.Close();
            TestFolders.Delete(root);
        }
    }
}
