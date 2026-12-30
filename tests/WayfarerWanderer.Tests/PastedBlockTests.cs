// The block tests are from Passenger 1403602e3 tests/Passenger.UnitTests/Text (EditingTests.cs, Marked.cs), MIT (notices/Passenger/LICENSE).
using System.Text;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Navigation;
using EditorActions = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>A pasted block is written in the file's indentation and moves to the level it lands on, in one step of Undo with the
/// paste, what its strings hold unchanged: Java's text blocks, Kotlin's raw strings, Groovy's, XML's and HTML's text and YAML's block
/// scalars by what their grammars tell.</summary>
public sealed class PastedBlockTests
{
    /// <summary>A pasted block's lines move as one to the level it lands on: the caret's on a blank line, the line's own on one
    /// with code, what Enter would give at the left edge or before a closer; one copied from its first line's code on is
    /// levelled by its other lines.</summary>
    [Fact]
    public void ABlockMovesToTheLevelItLandsOnItsLinesKeepingTheirPlaces() => Cases.Each<(string Why, LevelReading Reading, MarkupKind Markup, string Before, string Clipboard, bool WholeLines, string After)>(
    [
        ("no indentation, at the caret's column", LevelReading.Brackets, MarkupKind.None, "class C\n{\n    |\n}", "void M()\n{\n    a();\n}", false, "class C\n{\n    void M()\n    {\n        a();\n    }|\n}"),
        ("too deep, copied from its code on", LevelReading.Brackets, MarkupKind.None, "class C\n{\n    |\n}", "void M()\n            {\n                a();\n            }", false, "class C\n{\n    void M()\n    {\n        a();\n    }|\n}"),
        ("too deep, with its own first indentation", LevelReading.Brackets, MarkupKind.None, "class C\n{\n    |\n}", "            void M()\n            {\n            }\n", false, "class C\n{\n    void M()\n    {\n    }\n|\n}"),
        ("at the left edge of a blank line, in as Enter goes", LevelReading.Brackets, MarkupKind.None, "class C\n{\n|\n}", "int a;\nint b;", false, "class C\n{\n    int a;\n    int b;|\n}"),
        ("before a closer", LevelReading.Brackets, MarkupKind.None, "class C\n{\n|}", "int a;\nint b;\n", true, "class C\n{\n    int a;\n    int b;\n|}"),
        ("whole lines above a line of code", LevelReading.Brackets, MarkupKind.None, "{\n    {\n        a|();\n    }\n}", "b();\nif (c)\n{\n}\n", true, "{\n    {\n        b();\n        if (c)\n        {\n        }\n        a|();\n    }\n}"),
        ("before a line's code, which keeps its level", LevelReading.Brackets, MarkupKind.None, "{\n    |a();\n}", "b();\nc();\n", false, "{\n    b();\n    c();\n    |a();\n}"),
        ("statements copied from the first's code on", LevelReading.Brackets, MarkupKind.None, "{\n    |\n}", "a();\n        b();\n        c();", false, "{\n    a();\n    b();\n    c();|\n}"),
        ("a statement going on over lines", LevelReading.Brackets, MarkupKind.None, "{\n    |\n}", "a = b\n            .C()\n            .D();", false, "{\n    a = b\n        .C()\n        .D();|\n}"),
        ("arguments left open by the first line", LevelReading.Brackets, MarkupKind.None, "{\n    |\n}", "Call(\n            1,\n            2);", false, "{\n    Call(\n        1,\n        2);|\n}"),
        ("after code on its line, which stays", LevelReading.Brackets, MarkupKind.None, "{\n    x = |\n}", "new C\n{\n    A = 1,\n};", false, "{\n    x = new C\n    {\n        A = 1,\n    };|\n}"),
        ("starting with the end of a deeper block, its places kept", LevelReading.Brackets, MarkupKind.None, "{\n    {\n        |\n    }\n}", "    a();\n}\nb();", false, "{\n    {\n        a();\n    }\n    b();|\n    }\n}"),
        ("over the lines selected", LevelReading.Brackets, MarkupKind.None, "{\n«    a();\n    b();\n»}", "c();\nd();\n", false, "{\n    c();\n    d();\n|}"),
        ("where it stands already", LevelReading.Brackets, MarkupKind.None, "{\n    |\n}", "a();\n    b();", false, "{\n    a();\n    b();|\n}"),
        ("one line, where the caret is", LevelReading.Brackets, MarkupKind.None, "{\n|\n}", "a();", false, "{\na();|\n}"),
        ("elements, in an element", LevelReading.Elements, MarkupKind.Html, "<div>\n|\n</div>", "<p>\n    a\n</p>\n<br>", false, "<div>\n    <p>\n        a\n    </p>\n    <br>|\n</div>"),
        ("elements copied from the first's '<' on", LevelReading.Elements, MarkupKind.Xml, "<A>\n    |\n</A>", "<B>\n                <C />\n            </B>", false, "<A>\n    <B>\n        <C />\n    </B>|\n</A>"),
        ("Razor's markup", LevelReading.Elements, MarkupKind.None, "<div>\n|\n</div>", "<p>\n    a\n</p>", false, "<div>\n    <p>\n        a\n    </p>|\n</div>"),
        ("Razor's code", LevelReading.Elements, MarkupKind.None, "@code {\n    |\n}", "void M()\n{\n}", false, "@code {\n    void M()\n    {\n    }|\n}"),
        ("indentation that is the code's, at the caret", LevelReading.Indentation, MarkupKind.None, "def f():\n    |", "if a:\n    b()", false, "def f():\n    if a:\n        b()|"),
        ("indentation that is the code's, at the left edge", LevelReading.Indentation, MarkupKind.None, "def f():\n    a()\n|", "def g():\n    b()", false, "def f():\n    a()\ndef g():\n    b()|"),
    ], row =>
    {
        (TextSnapshot text, SelectionSet selections) = Marked.Parse(row.Before);
        EditPlan pasted = TextEditing.Paste(text, selections, row.Clipboard, row.WholeLines, "\n");
        TextSnapshot after = text.Apply(pasted.Edits);
        List<TextEdit> moves = PastedBlock.Moves(text, pasted.Edits, after, row.WholeLines, new IndentOptions(), row.Reading, row.Markup, strings: null);
        string? left = Marked.After(after, new EditPlan(moves, TextEditing.MapThrough(pasted.Selections, moves), EditKind.Other));
        Assert.True(left == row.After, $"A block pasted {row.Why} came to\n{left}\nnot\n{row.After}");
    });

    /// <summary>Lines pasted with their last break before a line's code: the code has its line as it was, the caret at its
    /// column in it, and what is typed next goes in there, never between the halves of a "\r\n"; of several carets in one
    /// line, each block is moved once.</summary>
    [Fact]
    public void LinesPastedBeforeCodeLeaveItItsLineAndTheCaretItsPlace() => Cases.Each<(string Why, string Before, string Clipboard, string After)>(
    [
        ("before the code", "{\n    |a();\n}", "b();\nc();\n", "{\n    b();\n    c();\n    z|a();\n}"),
        ("within its indentation", "{\n  |  a();\n}", "b();\nc();\n", "{\n    b();\n    c();\n  z|  a();\n}"),
        ("at the line's start", "{\n|    a();\n}", "b();\nc();\n", "{\n    b();\n    c();\nz|    a();\n}"),
        ("one line", "{\n  |  a();\n}", "b();\n", "{\n    b();\n  z|  a();\n}"),
        ("at two carets in its indentation", "{\n  | | a();\n}", "b();\nc();\n", "{\n    b();\n    c();\nz|    b();\n    c();\n   z| a();\n}"),
        ("with no break at its end, at two carets in its indentation", "{\n |  | a();\n}", "b();\nc();\nd();", "{\n    b();\n    c();\n    d();z|  b();\n    c();\n    d();z| a();\n}"),
        ("ending in white space", "{\n  |  a();\n}", "{\n\tb();\n}\n\t", "{\n    {\n        b();\n    }\n  z|  a();\n}"),
        ("ending in the white space of the line after it", "{\n    |a();\n}", "b();\n            c();\n            ", "{\n    b();\n    c();\n    z|a();\n}"),
    ], row =>
    {
        foreach (string eol in new[] { "\n", "\r\n" })
        {
            (TextSnapshot text, SelectionSet selections) = Marked.Parse(row.Before.Replace("\n", eol, StringComparison.Ordinal));
            TextDocument document = new(text.ToString());
            EditPlan pasted = TextEditing.Paste(text, selections, row.Clipboard, wholeLines: false, eol);
            document.Edit(pasted.Edits, selections, pasted.Selections);
            TextSnapshot put = document.Snapshot;
            List<TextEdit> converted = PastedBlock.Conversions(text, pasted.Edits, put, new IndentOptions(), strings: null);
            document.Edit(converted, selections, selections);
            SelectionSet carets = TextEditing.MapThrough(pasted.Selections, converted);
            TextSnapshot after = document.Snapshot;
            List<TextEdit> moves = PastedBlock.Moves(text, PastedBlock.Rewritten(pasted.Edits, converted, after), after, wholeLines: false, new IndentOptions(), LevelReading.Brackets, MarkupKind.None, strings: null);
            document.Edit(moves, carets, carets);
            carets = TextEditing.MapThrough(carets, moves);
            string? left = Marked.After(document.Snapshot, TextEditing.Type(document.Snapshot, carets, "z"));
            Assert.True(left == row.After.Replace("\n", eol, StringComparison.Ordinal), $"Lines pasted {row.Why}, then z typed, came to\n{left}\nnot\n{row.After}");
        }
    });

    [Fact]
    public void ABlockLeavesTheLinesKeptAndIsFlatWithBracesAndNoIndentation()
    {
        TextSnapshot text = TextSnapshot.From("{\n    \n}");
        EditPlan pasted = TextEditing.Paste(text, SelectionSet.Single(6), "a = @\"x\ny\";\nb();", wholeLines: false, "\n");
        TextSnapshot after = text.Apply(pasted.Edits);
        List<TextEdit> moves = PastedBlock.Moves(text, pasted.Edits, after, wholeLines: false, new IndentOptions(), LevelReading.Brackets, MarkupKind.None, PastedStrings.Whole([2]));
        Assert.Equal("{\n    a = @\"x\ny\";\n    b();\n}", after.Apply(moves).ToString());
        // Copied here from a line known to stand at a column, a block is levelled by that, whatever its other lines look like.
        EditPlan known = TextEditing.Paste(text, SelectionSet.Single(6), "a();\n            b();", wholeLines: false, "\n");
        TextSnapshot put = text.Apply(known.Edits);
        Assert.Equal("{\n    a();\n        b();\n}", put.Apply(PastedBlock.Moves(text, known.Edits, put, wholeLines: false, new IndentOptions(), LevelReading.Brackets, MarkupKind.None, strings: null, copied: 8)).ToString());
        Assert.True(PastedBlock.IsFlat("void M()\n{\na();\n}"));
        Assert.False(PastedBlock.IsFlat("void M()\n{\n    a();\n}"), "A block with an indentation of its own is taken for one with none");
        Assert.False(PastedBlock.IsFlat("a();\nb();\nc();"), "Statements with nothing to indent are taken for a block with no indentation");
    }

    /// <summary>What a string holds is as it was copied, however the block's indentation is written and wherever it goes: a string
    /// that keeps all its white space, and a raw one past its shared indentation.</summary>
    [Fact]
    public void ABlockTakesTheDocumentsIndentationAndItsStringsHoldWhatTheyHeld() => Cases.Each<(string Why, IndentOptions To, string Clipboard, Dictionary<int, int> Own, string After)>(
    [
        ("tabs into spaces", new IndentOptions(), "a(\n\t@\"x\n\ty\");\n\tb();", new() { [2] = 0 }, "a(\n    @\"x\n\ty\");\n    b();"),
        ("two spaces into four", new IndentOptions(), "{\n  a = `x\n  y`;\n  {\n    b();\n  }\n}", new() { [2] = 0 }, "{\n    a = `x\n  y`;\n    {\n        b();\n    }\n}"),
        ("spaces into tabs", new IndentOptions(4, UseTabs: true), "{\n    a = @\"x\n    y\";\n    b();\n}", new() { [2] = 0 }, "{\n\ta = @\"x\n    y\";\n\tb();\n}"),
        ("a raw string, whose shared indentation is the code's", new IndentOptions(4, UseTabs: true), "{\n    a = \"\"\"\n        x\n            y\n          \n        \"\"\";\n}",
            new() { [2] = 8, [3] = 8, [4] = 8, [5] = 8 }, "{\n\ta = \"\"\"\n\t\tx\n\t\t    y\n\t\t  \n\t\t\"\"\";\n}"),
        ("a raw string's blank lines, shorter than what is shared", new IndentOptions(4, UseTabs: true), "a = \"\"\"\n        x\n    \n        \"\"\";", new() { [1] = 8, [2] = 4, [3] = 8 }, "a = \"\"\"\n\t\tx\n\n\t\t\"\"\";"),
    ], row =>
    {
        TextSnapshot empty = TextSnapshot.From(string.Empty);
        EditPlan pasted = TextEditing.Paste(empty, SelectionSet.Single(0), row.Clipboard, wholeLines: false, "\n");
        TextSnapshot after = empty.Apply(pasted.Edits);
        List<TextEdit> converted = PastedBlock.Conversions(empty, pasted.Edits, after, row.To, new PastedStrings(row.Own));
        TextSnapshot now = after.Apply(converted);
        Assert.Equal(row.After, now.ToString());
        Assert.Equal(row.After, Assert.Single(PastedBlock.Rewritten(pasted.Edits, converted, now)).Text);
        Assert.Empty(PastedBlock.Conversions(empty, pasted.Edits, after, row.To, new PastedStrings(new Dictionary<int, int>(), InText: true)));
    });

    /// <summary>A raw string goes with its block by its shared indentation alone, so what it holds past that keeps its own
    /// characters; text pasted into one moves with them too.</summary>
    [Fact]
    public void ARawStringMovesByItsSharedIndentationAndTextPastedIntoOneKeepsItsOwn()
    {
        IndentOptions tabs = new(4, UseTabs: true);
        TextSnapshot text = TextSnapshot.From("{\n\t\t\n}");
        EditPlan pasted = TextEditing.Paste(text, SelectionSet.Single(4), "a = \"\"\"\n\tx\n\t    y\n\t\n\t\"\"\";\nb();", wholeLines: false, "\n");
        TextSnapshot after = text.Apply(pasted.Edits);
        PastedStrings raw = new(new Dictionary<int, int> { [2] = 1, [3] = 1, [4] = 1, [5] = 1 });
        Assert.Equal("{\n\t\ta = \"\"\"\n\t\t\tx\n\t\t\t    y\n\n\t\t\t\"\"\";\n\t\tb();\n}",
            after.Apply(PastedBlock.Moves(text, pasted.Edits, after, wholeLines: false, tabs, LevelReading.Brackets, MarkupKind.None, raw)).ToString());
        EditPlan json = TextEditing.Paste(text, SelectionSet.Single(4), "{\n    \"a\": 1\n}", wholeLines: false, "\n");
        TextSnapshot put = text.Apply(json.Edits);
        Assert.Equal("{\n\t\t{\n\t\t    \"a\": 1\n\t\t}\n}",
            put.Apply(PastedBlock.Moves(text, json.Edits, put, wholeLines: false, tabs, LevelReading.Brackets, MarkupKind.None, new PastedStrings(new Dictionary<int, int>(), InText: true))).ToString());
    }

    public static TheoryData<string, string, string, string, string> Strings() => new()
    {
        // A text block's shared indentation goes with the code, its closing quotes counted, and what is past it stays.
        { "A.java", "class A {\n    |\n}", "String s = \"\"\"\n    <a>\n      <b/>\n    </a>\n    \"\"\";\nint n;", "String s = \"\"\"\n        <a>\n          <b/>\n        </a>\n        \"\"\";\n    int n;", "a text block" },
        { "B.java", "class B {\n    |\n}", "void m() {\n\ts = \"\"\"\n\t\ta\n\t\t\tb\n\t\t\"\"\";\n}", "void m() {\n        s = \"\"\"\n            a\n            \tb\n            \"\"\";\n    }", "a text block of tabs" },
        { "C.java", "class C {\n    |\n}", "s = \"\"\"\n\ta\n    b\"\"\";\nint n;", "s = \"\"\"\n\ta\n    b\"\"\";\n    int n;", "a text block whose lines begin in tabs and in spaces" },
        { "D.java", "class D {\n    |\n}", "s = \"\"\"\na\n  b\"\"\";\nint n;", "s = \"\"\"\na\n  b\"\"\";\n    int n;", "a text block at the left edge" },
        { "E.java", "class E {\n    String s = \"\"\"\n        |\n        \"\"\";\n}", "{\n  \"a\": 1\n}", "{\n          \"a\": 1\n        }", "text put in a text block" },
        // Kotlin's raw strings keep every character, but where the program takes the indentation off.
        { "A.kt", "class A {\n    |\n}", "val s = \"\"\"\n  a\n\"\"\"\nval n = 1", "val s = \"\"\"\n  a\n\"\"\"\n    val n = 1", "a raw string" },
        { "B.kt", "class B {\n    |\n}", "val s = \"\"\"\n    a\n      b\n\"\"\".trimIndent()\nval n = 1", "val s = \"\"\"\n        a\n          b\n\"\"\".trimIndent()\n    val n = 1", "a raw string trimmed" },
        { "C.kt", "class C {\n    |\n}", "val s = \"\"\"\n  $a\n\"\"\".trimIndent()\nval n = 1", "val s = \"\"\"\n  $a\n\"\"\".trimIndent()\n    val n = 1", "a raw string trimmed with an expression in it" },
        { "D.kt", "class D {\n    |\n}", "val s = \"\"\"\n  |a\n  | b\n  \"\"\".trimMargin()\nval n = 1", "val s = \"\"\"\n      |a\n      | b\n      \"\"\".trimMargin()\n    val n = 1", "a raw string with a margin" },
        { "A.groovy", "class A {\n    |\n}", "def s = '''\n  a\n'''\ndef n = 1", "def s = '''\n  a\n'''\n    def n = 1", "Groovy's triple quotes" },
        { "A.ts", "class A {\n    |\n}", "m() {\n    return `x\n  y`;\n}", "m() {\n        return `x\n  y`;\n    }", "a template literal" },
        { "a.xml", "<a>\n    |\n</a>", "<b>\n    <c>one\n  two</c>\n</b>", "<b>\n        <c>one\n  two</c>\n    </b>", "XML's text" },
        { "a.html", "<body>\n  <div>\n    |\n  </div>\n</body>", "<ul>\n  <li>x</li>\n</ul>\n<pre>\none\n</pre>", "<ul>\n      <li>x</li>\n    </ul>\n    <pre>\none\n    </pre>", "HTML's preformatted text" },
        // A block scalar goes with its key, what is past its own indentation kept.
        { "a.yml", "root:\n    |", "a: |\n  one\n     two\nb: 1", "a: |\n      one\n         two\n    b: 1", "a block scalar" },
        { "b.yml", "root:\n    |", "a: |2\n  one\nb: 1", "a: |2\n  one\nb: 1", "a block scalar that counts its own indentation" },
        { "notes.txt", "a\n    |\nb", "one\ntwo", "one\ntwo", "plain text" },
        { "notes.md", "- a\n    |\n", "one\ntwo", "one\ntwo", "Markdown" },
    };

    /// <summary>In each language the block lands at its level with its strings holding what they held, and one Undo takes it all back.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Strings))]
    public void WhatABlocksStringsHoldStaysInEachLanguage(string file, string before, string clipboard, string lands, string what)
    {
        string mark = before[..before.IndexOf('|')];
        string text = before.Remove(mark.Length, 1);
        using Folder folder = new((file, text));
        CodeEditor editor = folder.Open(file);
        editor.Selections = SelectionSet.Single(mark.Length);
        editor.PasteText(clipboard, wholeLines: false);
        string now = editor.Document.Snapshot.ToString();
        Assert.True(now == text.Insert(mark.Length, lands), $"Pasting {what} came to\n{now}");
        editor.TryExecute(EditorActions.Undo);
        Assert.Equal(text, editor.Document.Snapshot.ToString());
        editor.TryExecute(EditorActions.Redo);
        Assert.Equal(now, editor.Document.Snapshot.ToString());
    }

    /// <summary>A block scalar rewritten from a file of four spaces to one of two keeps what stands past its own indentation.</summary>
    [AvaloniaFact]
    public void ABlockTakesTheFilesIndentationButItsStringsDoNot()
    {
        using Folder folder = new((".editorconfig", "root = true\n[*]\nindent_style = space\nindent_size = 2\n[*.java]\nindent_style = tab\nindent_size = 4\n"),
            ("a.yml", "\n"), ("A.java", "class A {\n\t\n}\n"));
        CodeEditor editor = folder.Open("a.yml");
        editor.PasteText("a:\n    b: |\n        one\n            two\n    c: 1", wholeLines: false);
        Assert.Equal("a:\n  b: |\n    one\n        two\n  c: 1\n", editor.Document.Snapshot.ToString());
        editor = folder.Open("A.java");
        editor.Selections = SelectionSet.Single(11);
        editor.PasteText("void m() {\n    s = \"\"\"\n        a\n            b\n        \"\"\";\n}", wholeLines: false);
        Assert.Equal("class A {\n\tvoid m() {\n\t\ts = \"\"\"\n\t\t\ta\n\t\t\t    b\n\t\t\t\"\"\";\n\t}\n}\n", editor.Document.Snapshot.ToString());
    }

    /// <summary>Code copied in the editor and from outside by Ctrl+V, at several carets, as columns, as Plain Text, from history and
    /// with the setting off.</summary>
    [AvaloniaFact]
    public async Task EveryWayToPasteLandsAtItsLevelInOneStepButPlainTextAndTheSettingOff()
    {
        const string Text = "class A {\n    void a() {\n        \n    }\n    void b() {\n        \n    }\n}\n";
        const string Copied = "if (x) {\n    y();\n}";
        const string Moved = "if (x) {\n            y();\n        }";
        int first = Text.IndexOf("a() {\n", StringComparison.Ordinal) + 14;
        int second = Text.IndexOf("b() {\n", StringComparison.Ordinal) + 14;
        using Folder folder = new(("A.java", Text));
        CodeEditor editor = folder.Open("A.java");
        editor.Focus();
        string Now() => editor.Document.Snapshot.ToString();
        void At(params int[] carets) => editor.Selections = SelectionSet.Create([.. carets.Select(Selection.At)], carets.Length - 1);
        void Undone()
        {
            editor.TryExecute(EditorActions.Undo);
            Assert.Equal(Text, Now());
        }

        // From outside, by its key.
        At(first);
        await folder.Window.Clipboard!.SetTextAsync(Copied.Replace("\n", "\r\n"));
        folder.Window.KeyPress(Key.V, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.V, "v");
        await Wait.UntilAsync(() => Now() != Text);
        Assert.Equal(Text.Insert(first, Moved), Now());
        Undone();

        // At two carets, each at its level.
        At(first, second);
        editor.PasteText(Copied, wholeLines: false);
        Assert.Equal(Text.Insert(second, Moved).Insert(first, Moved), Now());
        Undone();

        // A line to each caret, as a copied column is dealt, stands where each caret is.
        At(first, second);
        editor.PasteText("  one\n  two", wholeLines: false);
        Assert.Equal(Text.Insert(second, "  two").Insert(first, "  one"), Now());
        Undone();

        // Whole lines go in above the caret's line, at its level.
        At(Text.IndexOf("void b", StringComparison.Ordinal));
        editor.PasteText("int n;\nint m;\n", wholeLines: true);
        Assert.Equal(Text.Insert(Text.IndexOf("    void b", StringComparison.Ordinal), "    int n;\n    int m;\n"), Now());
        Undone();

        // From history.
        At(first);
        PasteHistoryPopup popup = Assert.IsType<PasteHistoryPopup>(await folder.Window.ShowPasteHistoryAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsEffectivelyVisible);
        folder.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();

        // Copied in the editor from within its line, it is levelled by the line it came from.
        At(first);
        editor.PasteText("a(b,\n    c);", wholeLines: false);
        int from = Now().IndexOf("a(b", StringComparison.Ordinal);
        editor.Selections = SelectionSet.Single(new Selection(from, Now().IndexOf("c);", StringComparison.Ordinal) + 3));
        editor.TryExecute(EditorActions.Copy);
        Undone();
        At(Text.IndexOf("    void b", StringComparison.Ordinal) + 4);
        editor.TryExecute(EditorActions.Paste);
        await Wait.UntilAsync(() => Now() != Text);
        Assert.Contains("    a(b,\n        c);void b() {", Now(), StringComparison.Ordinal);
        Undone();

        // As Plain Text, and with the setting off.
        await folder.Window.Clipboard!.SetTextAsync(Copied);
        At(first);
        editor.TryExecute(EditorActions.PasteAsPlainText);
        await Wait.UntilAsync(() => Now() != Text);
        Assert.Equal(Text.Insert(first, Copied), Now());
        Undone();
        folder.Window.SettingsKept.Update(s => s with { IndentPasted = false });
        Dispatcher.UIThread.RunJobs();
        At(first);
        editor.PasteText(Copied, wholeLines: false);
        Assert.Equal(Text.Insert(first, Copied), Now());
    }

    /// <summary>A string begun by the keys just before the paste, which no pass has read yet, keeps what is pasted in it.</summary>
    [AvaloniaFact]
    public void AStringBegunJustBeforeThePasteKeepsItsText()
    {
        using Folder folder = new(("A.kt", "fun a() {\n    val s = \n}\n"));
        CodeEditor editor = folder.Open("A.kt");
        int at = "fun a() {\n    val s = ".Length;
        editor.Document.Edit([new TextEdit(at, 0, "\"\"\"\n")], editor.Selections, SelectionSet.Single(at + 4));
        editor.Selections = SelectionSet.Single(at + 4);
        editor.PasteText("  one\n  two", wholeLines: false);
        Assert.Equal("fun a() {\n    val s = \"\"\"\n  one\n  two\n}\n", editor.Document.Snapshot.ToString());
    }

    /// <summary>A paste that closes the text block it goes into is not moved: its closing quotes say what indentation is the text's.</summary>
    [AvaloniaFact]
    public void APasteThatClosesATextBlockStandsAsItCame()
    {
        const string Before = "class A {\n    String s = \"\"\"\n        hello\n";
        using Folder folder = new(("A.java", Before + "\n}\n"));
        CodeEditor editor = folder.Open("A.java");
        editor.Selections = SelectionSet.Single(Before.Length);
        editor.PasteText("  world\n    \"\"\";", wholeLines: false);
        Assert.Equal(Before + "  world\n    \"\"\";\n}\n", editor.Document.Snapshot.ToString());
    }

    /// <summary>More lines than are moved are left as they came, at once.</summary>
    [AvaloniaFact]
    public void ABlockLongerThanIsMovedStandsAsItCame()
    {
        using Folder folder = new(("A.java", "class A {\n    \n}\n"));
        CodeEditor editor = folder.Open("A.java");
        editor.Selections = SelectionSet.Single(14);
        string big = string.Concat(Enumerable.Repeat("a();\n", PastedBlock.MostLines + 1)) + "b();";
        editor.PasteText(big, wholeLines: false);
        Assert.Equal("class A {\n    " + big + "\n}\n", editor.Document.Snapshot.ToString());
    }

    /// <summary>A folder with a window on its files; the settings are put back as it goes.</summary>
    private sealed class Folder : IDisposable
    {
        private readonly string root = TestFolders.Create("wayfarer-paste-");
        private readonly App.Shell.Settings.AppSettings saved;

        public Folder(params (string Name, string Text)[] files)
        {
            foreach ((string name, string text) in files)
            {
                File.WriteAllText(Path.Combine(root, name), text);
            }
            Window = EditorApplication.CreateWindow(null);
            saved = Window.SettingsKept.Value;
            Window.Show();
        }

        public EditorWindow Window { get; }

        public CodeEditor Open(string name)
        {
            Window.OpenSource(Path.Combine(root, name));
            Dispatcher.UIThread.RunJobs();
            return Window.Editor;
        }

        public void Dispose()
        {
            Window.SettingsKept.Update(_ => saved);
            Window.Close();
            TestFolders.Delete(root);
        }
    }
}

/// <summary>Text with its carets written in it: '|' a caret, '«' a selection's anchor before its caret, '»' one after it
/// ("«word|" selects a word forwards, "|word»" backwards). The last caret written is the primary.</summary>
file static class Marked
{
    public static (TextSnapshot Text, SelectionSet Selections) Parse(string marked)
    {
        StringBuilder text = new(marked.Length);
        List<(char Mark, int At)> marks = [];
        foreach (char c in marked)
        {
            if (c is '|' or '«' or '»')
            {
                marks.Add((c, text.Length));
            }
            else
            {
                text.Append(c);
            }
        }
        List<Selection> selections = [];
        for (int i = 0; i < marks.Count; i++)
        {
            (char mark, int at) = marks[i];
            if (mark == '«')
            {
                selections.Add(new Selection(at, marks[++i].At));
            }
            else if (i + 1 < marks.Count && marks[i + 1].Mark == '»')
            {
                selections.Add(new Selection(marks[++i].At, at));
            }
            else
            {
                selections.Add(Selection.At(at));
            }
        }
        return (TextSnapshot.From(text.ToString()), SelectionSet.Create(selections, selections.Count - 1));
    }

    public static string Show(TextSnapshot text, SelectionSet selections)
    {
        StringBuilder shown = new(text.ToString());
        foreach (Selection s in selections.Items.Reverse())
        {
            if (s.IsEmpty)
            {
                shown.Insert(s.Caret, '|');
            }
            else if (s.Caret > s.Anchor)
            {
                shown.Insert(s.Caret, '|').Insert(s.Anchor, '«');
            }
            else
            {
                shown.Insert(s.Anchor, '»').Insert(s.Caret, '|');
            }
        }
        return shown.ToString();
    }

    /// <summary>The text and carets a command's plan leaves, its edits checked as a document takes them (sorted, apart, in
    /// the text); null for a command with nothing to do.</summary>
    public static string? After(TextSnapshot text, EditPlan? plan)
    {
        if (plan is null)
        {
            return null;
        }
        for (int i = 0; i < plan.Edits.Count; i++)
        {
            TextEdit edit = plan.Edits[i];
            Assert.InRange(edit.Start, 0, text.Length - edit.Length);
            Assert.True(i == 0 || plan.Edits[i - 1].End <= edit.Start, $"The command's edits overlap or are out of order: {string.Join(", ", plan.Edits)}");
        }
        TextSnapshot after = text.Apply(plan.Edits);
        foreach (Selection s in plan.Selections.Items)
        {
            Assert.InRange(s.Anchor, 0, after.Length);
            Assert.InRange(s.Caret, 0, after.Length);
        }
        return Show(after, plan.Selections);
    }
}

/// <summary>One test over a table of rows, every failing row named.</summary>
file static class Cases
{
    public static void Each<T>(IEnumerable<T> rows, Action<T> check) => Assert.Multiple([.. rows.Select(row => (Action)(() => check(row)))]);
}
