using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What typing holds back besides its line: the block of a method typed in, every new syntax error while the
/// brackets don't balance, or only the messages of what it holds; and a statement's chain of syntax errors read as one.</summary>
public sealed class ProblemHoldTests
{
    private const string Java = """
        class Main {
            void run(int total) {
                if (total > 0) {
                    total++;
                    int a = total;
                }
                int b = total;
            }
        }

        """;

    [AvaloniaFact]
    public async Task NewProblemsInTheBlockTypedInWaitUntilTheCaretLeavesIt()
    {
        await WithJava(Java, async (window, java) =>
        {
            window.SettingsKept.Update(s => s with { ProblemsHeldIn = ProblemHoldScope.Block });
            Dispatcher.UIThread.RunJobs();
            await TypeAtEndOf(window, 3);
            JvmDiagnostic header = Unresolved(java, "total", 2, 12);
            JvmDiagnostic inBlock = Unresolved(java, "a", 4, 16);
            JvmDiagnostic below = Unresolved(java, "b", 6, 12);

            // The block's lines wait, its header's included; the line below it shows.
            window.ApplyDiagnostics(java, [header, inBlock, below]);
            Assert.Equal(["b cannot be resolved to a variable"], Said(window));
            Assert.True(window.HoldsDiagnostics);

            // The caret goes to another line of the block: they still wait.
            Caret(window, 4);
            Assert.True(window.HoldsDiagnostics);
            Assert.Single(window.Editor.Decorations.Markers);

            // Out of the block: they show.
            Caret(window, 6);
            Assert.Equal(3, window.Editor.Decorations.Markers.Count);
            Assert.False(window.HoldsDiagnostics);
        });
    }

    [AvaloniaFact]
    public async Task InAMethodsOwnBodyTheLineWaitsAlone()
    {
        await WithJava(Java, async (window, java) =>
        {
            window.SettingsKept.Update(s => s with { ProblemsHeldIn = ProblemHoldScope.Block });
            Dispatcher.UIThread.RunJobs();
            await TypeAtEndOf(window, 6);
            window.ApplyDiagnostics(java, [Unresolved(java, "a", 4, 16), Unresolved(java, "b", 6, 12)]);
            Assert.Equal(["a cannot be resolved to a variable"], Said(window));
            Assert.True(window.HoldsDiagnostics);
        });
    }

    [AvaloniaFact]
    public async Task HoldingTheLineAloneIsDefaultAndLeavesTheRestOfTheBlockUnheld()
    {
        await WithJava(Java, async (window, java) =>
        {
            Assert.Equal(ProblemHoldScope.Line, window.SettingsKept.Value.ProblemsHeldIn);
            await TypeAtEndOf(window, 3);
            window.ApplyDiagnostics(java, [Unresolved(java, "total", 3, 12), Unresolved(java, "a", 4, 16)]);
            Assert.Equal(["a cannot be resolved to a variable"], Said(window));

            // Moving to the next line inside the if block reveals the previous line's error immediately.
            Caret(window, 4);
            Assert.Equal(2, window.Editor.Decorations.Markers.Count);
            Assert.False(window.HoldsDiagnostics);
        });
    }

    [AvaloniaFact]
    public async Task SyntaxErrorImmediatelyAfterEditedLineOverWhitespaceWaitsUntilLeavingLine()
    {
        const string source = """
            class Main {
                void run(int total) {
                    int x =
                    return;
                }
            }

            """;
        await WithJava(source, async (window, java) =>
        {
            await TypeAtEndOf(window, 2);
            JvmDiagnostic syntaxNextLine = new(java, 3, 8, 3, 14, JvmDiagnosticSeverity.Error,
                "Syntax error on token \"return\", invalid Expression", "1610612940");
            JvmDiagnostic semanticNextLine = Unresolved(java, "total", 3, 8);
            window.ApplyDiagnostics(java, [syntaxNextLine, semanticNextLine]);
            Assert.Equal(["total cannot be resolved to a variable"], Said(window));
            Assert.True(window.HoldsDiagnostics);

            Caret(window, 3);
            Assert.Equal(2, window.ProblemsTool.Items.Count);
            Assert.Equal(["Syntax error on token \"return\", invalid Expression"], Said(window));
            Assert.False(window.HoldsDiagnostics);
        });
    }

    [AvaloniaFact]
    public async Task WhileTheBracesDontBalanceNewSyntaxErrorsAnywhereWait()
    {
        const string open = """
            class Main {
                void run(int total) {
                    if (total > 0) {
                        total++;
                    int b = total;
                }
            }

            """;
        await WithJava(open, async (window, java) =>
        {
            await TypeAtEndOf(window, 3);
            JvmDiagnostic unclosed = new(java, 6, 0, 6, 1, JvmDiagnosticSeverity.Error,
                "Syntax error, insert \"}\" to complete ClassBody", "1610612976");
            window.ApplyDiagnostics(java, [unclosed, Unresolved(java, "Main", 0, 6)]);
            Assert.Equal(["Main cannot be resolved to a variable"], Said(window));
            Assert.True(window.HoldsDiagnostics);

            Caret(window, 0);
            Assert.Equal(2, window.Editor.Decorations.Markers.Count);
        });
    }

    [AvaloniaFact]
    public async Task OnlyTheMessageWaitsWhereSettingsSaysSo()
    {
        await WithJava(Java, async (window, java) =>
        {
            window.SettingsKept.Update(s => s with { ProblemsHeldIn = ProblemHoldScope.Block, ProblemsHeldPart = ProblemHoldPart.Messages });
            Dispatcher.UIThread.RunJobs();
            await TypeAtEndOf(window, 3);
            JvmDiagnostic inBlock = Unresolved(java, "a", 4, 16);
            JvmDiagnostic below = Unresolved(java, "b", 6, 12);

            // Underlined, listed, but the words wait where the caret types; elsewhere they show.
            window.ApplyDiagnostics(java, [inBlock, below]);
            Assert.Equal(2, window.Editor.Decorations.Markers.Count);
            Assert.Equal(2, window.ProblemsTool.Items.Count);
            Assert.Equal(["a cannot be resolved to a variable"], window.Editor.Decorations.Markers.Where(m => m.MessageHeld).Select(m => m.Said));

            // The next answer still holds them: a squiggle on show is not a message shown.
            window.Editor.Type(" ");
            await ColoursRead(window);
            window.ApplyDiagnostics(java, [inBlock, below]);
            Assert.Single(window.Editor.Decorations.Markers, m => m.MessageHeld);

            // Out of the block: the message shows.
            Caret(window, 7);
            Assert.DoesNotContain(window.Editor.Decorations.Markers, m => m.MessageHeld);
            Assert.False(window.HoldsDiagnostics);
        });
    }

    [AvaloniaFact]
    public async Task AChainOfSyntaxErrorsShowsAsItsFirstWithTheRestInItsCard()
    {
        await WithJava(Java, (window, java) =>
        {
            // What JDT LS says of "if (total >" and of "Integer.parseInt(" left open.
            JvmDiagnostic mismatch = new(java, 2, 12, 2, 17, JvmDiagnosticSeverity.Error, "Type mismatch: cannot convert from int to boolean", "16777233");
            JvmDiagnostic token = new(java, 2, 18, 2, 19, JvmDiagnosticSeverity.Error, "Syntax error on token \">\", ) expected", "1610612940");
            JvmDiagnostic close = new(java, 4, 20, 4, 21, JvmDiagnosticSeverity.Error, "Syntax error, insert \")\" to complete MethodInvocation", "1610612976");
            JvmDiagnostic statement = new(java, 4, 20, 4, 21, JvmDiagnosticSeverity.Error, "Syntax error, insert \";\" to complete BlockStatements", "1610612976");
            JvmDiagnostic unused = new(java, 4, 16, 4, 17, JvmDiagnosticSeverity.Warning, "The value of the local variable a is not used", "536870973");
            window.ApplyDiagnostics(java, [mismatch, token, close, statement, unused]);

            Marker[] errors = [.. window.Editor.Decorations.Markers.Where(m => m.Kind == MarkerKind.Error)];
            Assert.Equal(["Syntax error on token \">\", ) expected", "Syntax error, insert \")\" to complete MethodInvocation"], errors.Select(m => m.Said));
            Assert.Equal(["Type mismatch: cannot convert from int to boolean"], errors[0].Also!.Select(m => m.Said));
            Assert.Equal(["Syntax error, insert \";\" to complete BlockStatements"], errors[1].Also!.Select(m => m.Said));
            Assert.Single(window.Editor.Decorations.Markers, m => m.Kind == MarkerKind.Warning);

            // The card reads the chain after its first; Problems lists every one.
            Assert.Equal(["Syntax error on token \">\", ) expected", "Type mismatch: cannot convert from int to boolean"],
                window.ProblemsAt(errors[0].Range.Start).Select(m => m.Said));
            Assert.Equal(5, window.ProblemsTool.Items.Count);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AChainRunsOnOverSpaceToTheNextLine()
    {
        // kotlin-lsp on "if (total > " left open: the expression it expects is reported at the start of the next line.
        TextSnapshot text = new TextDocument("fun run() {\n    if (total > \n    return\n}\n").Snapshot;
        JvmDiagnostic paren = new("Main.kt", 1, 16, 1, 16, JvmDiagnosticSeverity.Error, "Expecting ')'", "SYNTAX");
        JvmDiagnostic expression = new("Main.kt", 2, 4, 2, 4, JvmDiagnosticSeverity.Error, "Expecting an expression", "SYNTAX");
        JvmDiagnostic other = new("Main.kt", 2, 4, 2, 10, JvmDiagnosticSeverity.Error, "Unresolved reference 'x'", "UNRESOLVED_REFERENCE");
        Dictionary<JvmDiagnostic, List<JvmDiagnostic>> chains = ProblemHolds.Chains([paren, expression, other], text);
        Assert.Equal([expression, other], Assert.Single(chains).Value);

        // Code between them: two chains.
        TextSnapshot apart = new TextDocument("fun run() {\n    if (total > \n    x(\n}\n").Snapshot;
        JvmDiagnostic later = new("Main.kt", 2, 6, 2, 6, JvmDiagnosticSeverity.Error, "Expecting ')'", "SYNTAX");
        Assert.Equal(2, ProblemHolds.Chains([paren, later], apart).Count);

        // No syntax error: no chain.
        Assert.Empty(ProblemHolds.Chains([other], text));
    }

    [Theory]
    [InlineData("public class Main ", true)]
    [InlineData("class Box<T extends Comparable<T>> extends Base<T> implements Runnable ", true)]
    [InlineData("\n        extends Base ", true)]
    [InlineData("interface Shape ", true)]
    [InlineData("enum Color ", true)]
    [InlineData("record Point(int x, int y) ", true)]
    [InlineData("public @interface Marker ", true)]
    [InlineData("Runnable r = new Runnable() ", true)]
    [InlineData("List<String> l = new ArrayList<String>() ", true)]
    [InlineData("companion object ", true)]
    [InlineData("val c = object : Comparator<String> ", true)]
    [InlineData("data class User(val name: String) : Base() ", true)]
    [InlineData("public void run() ", false)]
    [InlineData("<T extends Comparable<T>> void sort(List<T> items) ", false)]
    [InlineData("if (total > 0) ", false)]
    [InlineData("for (String s : items) ", false)]
    [InlineData("else ", false)]
    [InlineData("catch (IOException e) ", false)]
    [InlineData("x -> ", false)]
    [InlineData("if (object != null) ", false)]
    [InlineData("if (record.isEmpty()) ", false)]
    [InlineData("if (type == Main.class) ", false)]
    [InlineData("if (x == new Foo()) ", false)]
    [InlineData("fun main() ", false)]
    [InlineData("when (kind) ", false)]
    public void TypeBodiesAreToldByTheirHeaders(string header, bool typeBody) => Assert.Equal(typeBody, ProblemHolds.IsTypeBody(header));

    [Theory]
    [InlineData("Main.java", "class Main {\n    void run() {\n        String s = \"{\"; // }\n        if (ok) {\n            go(); /* { */\n        }\n    }\n}\n", "go", 3, 5)]
    [InlineData("Main.kt", "fun main() {\n    val xs = listOf(1)\n    if (xs.isEmpty()) {\n        println(\"{\")\n    }\n}\n", "println", 2, 4)]
    [InlineData("Main.java", "class Main {\n    void run() {\n        go();\n    }\n}\n", "go", -1, -1)]
    [InlineData("Main.kt", "fun main() {\n    println(\"}\")\n}\n", "println", -1, -1)]
    [InlineData("Main.java", "class Main {\n    Runnable r = new Runnable() {\n        public void run() {\n            go();\n        }\n    };\n}\n", "go", -1, -1)]
    [InlineData("Main.java", "class Main {\n    void run()\n    {\n        if (ok)\n        {\n            go();\n        }\n    }\n}\n", "go", 3, 6)]
    public async Task TheBlockTypedInIsReadFromTheCode(string path, string source, string at, int first, int last)
    {
        TextDocument document = new(source);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath(path, document));
        TextSnapshot text = document.Snapshot;
        for (int i = 0; i < 1500 && !highlighter.HasRead(text) && highlighter.Failure is null; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.True(highlighter.HasRead(text));
        IReadOnlyList<CodeBlock> blocks = highlighter.BlocksAround(text, source.IndexOf(at, StringComparison.Ordinal), 2)!;
        (int First, int Last)? held = ProblemHolds.HeldBlock(blocks, text);
        Assert.Equal(first < 0 ? null : (first, last), held);
        Assert.True(highlighter.BracketsClosed(text));
    }

    private static async Task WithJava(string source, Func<EditorWindow, string, Task> test)
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-problem-hold-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            await ColoursRead(window);
            await test(window, java);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    private static async Task TypeAtEndOf(EditorWindow window, int line)
    {
        int end = window.Editor.Document.Snapshot.GetLine(line).End;
        window.Editor.Select(new TextRange(end, 0));
        window.Editor.Type(" ");
        Dispatcher.UIThread.RunJobs();
        await ColoursRead(window);
    }

    private static void Caret(EditorWindow window, int line)
    {
        int at = window.Editor.Document.Snapshot.GetLine(line).End;
        window.Editor.Select(new TextRange(at, 0));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits until the editor's colours are those of its text, as the block typed in is read from them.</summary>
    private static async Task ColoursRead(EditorWindow window)
    {
        var highlighter = Assert.IsType<TextMateHighlighter>(window.Editor.Highlighter);
        for (int i = 0; i < 1500 && !highlighter.HasRead(window.Editor.Document.Snapshot) && highlighter.Failure is null; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(highlighter.HasRead(window.Editor.Document.Snapshot));
    }

    private static List<string> Said(EditorWindow window) => [.. window.Editor.Decorations.Markers.Select(m => m.Said)];

    private static JvmDiagnostic Unresolved(string path, string name, int line, int column) =>
        new(path, line, column, line, column + name.Length, JvmDiagnosticSeverity.Error, $"{name} cannot be resolved to a variable", "570425394");
}
