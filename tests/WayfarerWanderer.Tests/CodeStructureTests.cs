using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The structural moves (Move Statement and Element, Method Up and Down, the containing declaration,
/// code blocks, Unwrap, Auto-Indent, Go to Test, Copy Reference's name, and Next Occurrence) over Java and
/// Kotlin, in the model and through the window's actions.</summary>
public sealed class CodeStructureTests : IDisposable
{
    private const string Java = """
        class Main {
            void a() {
                one();
                two();
                three();
            }

            void b() {
                four();
            }
        }
        """;

    private readonly string root = TestFolders.Create("wayfarer-code-structure-");

    public CodeStructureTests()
    {
        Write("pom.xml", "<project />");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    /// <summary>Applies an edit set to a text as the editor applies it, rightmost first.</summary>
    private static string Applied(string text, CodeStructure.StructuralEdit edit)
    {
        StringBuilder said = new(text);
        foreach (TextEdit change in edit.Edits.OrderByDescending(e => e.Start))
        {
            said.Remove(change.Start, change.Length);
            said.Insert(change.Start, change.Text);
        }
        return said.ToString();
    }

    private static int At(string text, string needle) => text.IndexOf(needle, StringComparison.Ordinal);

    [Fact]
    public void MoveStatementSwapsWithTheStatementAboveAndBelow()
    {
        CodeStructure.StructuralEdit up = CodeStructure.MoveStatement(Java, At(Java, "two"), At(Java, "two") + 3, up: true, semicolons: true)!;
        string moved = Applied(Java, up);
        Assert.True(moved.IndexOf("two();", StringComparison.Ordinal) < moved.IndexOf("one();", StringComparison.Ordinal), moved);

        CodeStructure.StructuralEdit down = CodeStructure.MoveStatement(Java, At(Java, "two"), At(Java, "two") + 3, up: false, semicolons: true)!;
        string movedDown = Applied(Java, down);
        Assert.True(movedDown.IndexOf("two();", StringComparison.Ordinal) > movedDown.IndexOf("one();", StringComparison.Ordinal)
            && movedDown.IndexOf("three();", StringComparison.Ordinal) < movedDown.IndexOf("two();", StringComparison.Ordinal), movedDown);
        // At the block's edge the last statement moves out of it, after the method.
        CodeStructure.StructuralEdit outDown = CodeStructure.MoveStatement(Java, At(Java, "three"), At(Java, "three") + 5, up: false, semicolons: true)!;
        string movedOut = Applied(Java, outDown);
        Assert.True(movedOut.IndexOf("three();", movedOut.IndexOf("void b", StringComparison.Ordinal) - 40, StringComparison.Ordinal) >= 0, movedOut);
        Assert.Contains("    }\n    three();", movedOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MoveStatementMovesOutOfItsBlockAtTheEdge()
    {
        // The block's braces stand on their own lines here, as they do in formatted code.
        string text = """
            class Main {
                void a() {
                    one();
                    two();
                }
            }
            """;
        CodeStructure.StructuralEdit? up = CodeStructure.MoveStatement(text, At(text, "one"), At(text, "one") + 3, up: true, semicolons: true);
        Assert.NotNull(up);
        string moved = Applied(text, up!);
        Assert.Contains("    one();\n    void a() {", moved, StringComparison.Ordinal);

        CodeStructure.StructuralEdit? down = CodeStructure.MoveStatement(text, At(text, "two"), At(text, "two") + 3, up: false, semicolons: true);
        Assert.NotNull(down);
        string movedDown = Applied(text, down!);
        Assert.Contains("    }\n    two();", movedDown, StringComparison.Ordinal);
    }

    [Fact]
    public void MoveElementSwapsArgumentsAndXmlAttributes()
    {
        string call = "foo(alpha, beta, gamma);";
        CodeStructure.StructuralEdit right = CodeStructure.MoveElement(call, At(call, "beta"), right: true)!;
        Assert.Equal("foo(alpha, gamma, beta);", Applied(call, right));

        string xml = "<view id=\"a\" name=\"b\" />";
        CodeStructure.StructuralEdit left = CodeStructure.MoveElement(xml, At(xml, "name"), right: false)!;
        Assert.Equal("<view name=\"b\" id=\"a\" />", Applied(xml, left));
    }

    [Fact]
    public void MethodUpAndDownGoToTheNeighbouringMembers()
    {
        int inA = At(Java, "two");
        Assert.Equal(At(Java, "void b"), CodeStructure.Member(Java, inA, down: true, semicolons: true));
        Assert.Equal(At(Java, "void a"), CodeStructure.Member(Java, At(Java, "four"), down: false, semicolons: true));
        Assert.Null(CodeStructure.Member(Java, At(Java, "four"), down: true, semicolons: true));
    }

    [Fact]
    public void ContainingDeclarationNamesTheMemberAndItsQualifiedName()
    {
        string text = "package demo;\n\n" + Java;
        CodeStructure.Declaration held = CodeStructure.ContainingDeclaration(text, At(text, "two"), semicolons: true)!.Value;
        Assert.Equal("a", held.NameText);
        Assert.Equal(At(text, "void a"), held.Start);
        Assert.Equal("demo.Main.a", CodeStructure.QualifiedName(text, At(text, "two"), semicolons: true));
    }

    [Fact]
    public void CodeBlockAroundIsTheMethodsBraces()
    {
        CodeStructure.Block block = CodeStructure.BlockAround(Java, At(Java, "two"))!.Value;
        Assert.Equal('{', Java[block.Open]);
        Assert.Equal('}', Java[block.Close]);
        Assert.Contains("one();", Java[(block.Open + 1)..block.Close], StringComparison.Ordinal);
    }

    [Fact]
    public void UnwrapTakesTheIfOutAndKeepsItsBody()
    {
        string text = """
            class Main {
                void a() {
                    if (ready) {
                        go();
                        stop();
                    }
                }
            }
            """;
        IReadOnlyList<CodeStructure.UnwrapChoice> choices = CodeStructure.UnwrapChoices(text, At(text, "go"), semicolons: true);
        Assert.Single(choices);
        Assert.Equal("if", choices[0].Header);
        string unwrapped = Applied(text, CodeStructure.Unwrap(text, choices[0], At(text, "go")));
        Assert.Contains("        go();\n        stop();", unwrapped, StringComparison.Ordinal);
        Assert.DoesNotContain("if (ready)", unwrapped, StringComparison.Ordinal);
    }

    [Fact]
    public void KotlinStatementsMoveByTheirLines()
    {
        string text = """
            fun a() {
                one()
                two()
            }
            """;
        CodeStructure.StructuralEdit down = CodeStructure.MoveStatement(text, At(text, "one"), At(text, "one") + 3, up: false, semicolons: false, kotlin: true)!;
        string moved = Applied(text, down);
        Assert.True(moved.IndexOf("two()", StringComparison.Ordinal) < moved.IndexOf("one()", StringComparison.Ordinal), moved);
    }

    [Fact]
    public void AutoIndentLaysLinesOutByTheirBraces()
    {
        string text = "class Main {\nvoid a() {\none();\n}\n}\n";
        CodeStructure.StructuralEdit? edit = CodeStructure.AutoIndent(text, 0, 4, "    ");
        Assert.NotNull(edit);
        Assert.Equal("class Main {\n    void a() {\n        one();\n    }\n}\n", Applied(text, edit!));
    }

    [Fact]
    public void AutoIndentPreservesALeadingBlockCommentAndOnlyReplacesTheIndent()
    {
        string text = "class Main {\nvoid a() {\n/* keep */ one();\n}\n}\n";
        CodeStructure.StructuralEdit? edit = CodeStructure.AutoIndent(text, 0, 4, "    ");
        Assert.NotNull(edit);
        Assert.Equal("class Main {\n    void a() {\n        /* keep */ one();\n    }\n}\n", Applied(text, edit!));

        // Leading spaces before the comment are the indent; the comment itself is never eaten.
        string spaced = "class Main {\nvoid a() {\n  /* keep */ one();\n}\n}\n";
        CodeStructure.StructuralEdit? spacedEdit = CodeStructure.AutoIndent(spaced, 0, 4, "    ");
        Assert.NotNull(spacedEdit);
        Assert.Equal("        /* keep */ one();", Applied(spaced, spacedEdit!).Split('\n')[2]);
    }

    [Fact]
    public void MoveElementKeepsGenericArgumentsTogetherAndTheCaretWithItsElement()
    {
        string call = "foo(new HashMap<String, Integer>(), beta, gamma);";
        int caret = At(call, "Integer");
        CodeStructure.StructuralEdit right = CodeStructure.MoveElement(call, caret, right: true)!;
        string moved = Applied(call, right);
        Assert.Equal("foo(beta, new HashMap<String, Integer>(), gamma);", moved);
        // The caret lands on the same word in the element it rode with, not where the beside element stood.
        Assert.Equal(moved.IndexOf("Integer", StringComparison.Ordinal), right.Caret);

        string pair = "foo(pair<K, V>, x);";
        CodeStructure.StructuralEdit pairRight = CodeStructure.MoveElement(pair, At(pair, "pair"), right: true)!;
        Assert.Equal("foo(x, pair<K, V>);", Applied(pair, pairRight));

        // A comparison is no generic span: its comma still separates.
        string compare = "foo(a < b, c);";
        CodeStructure.StructuralEdit compareRight = CodeStructure.MoveElement(compare, At(compare, "a <"), right: true)!;
        Assert.Equal("foo(c, a < b);", Applied(compare, compareRight));
    }

    [Fact]
    public void MoveStatementDownCarriesTheCaretThroughTheEarlierEdit()
    {
        string text = "class Main {\n    void a() {\n        longstatementname();\n        x();\n    }\n}\n";
        int caret = At(text, "longstatementname") + 5;
        CodeStructure.StructuralEdit down = CodeStructure.MoveStatement(text, caret, caret, up: false, semicolons: true)!;
        string moved = Applied(text, down);
        Assert.True(moved.IndexOf("x();", StringComparison.Ordinal) < moved.IndexOf("longstatementname", StringComparison.Ordinal), moved);
        Assert.Equal(moved.IndexOf("longstatementname", StringComparison.Ordinal) + 5, down.Caret);
        Assert.Equal(moved.IndexOf("longstatementname", StringComparison.Ordinal) + 5, down.Anchor);
    }

    [Fact]
    public void TestCandidatesSwapMainAndTestTreesAndNames()
    {
        string main = TestPaths.Of("/work/src/main/java/demo/Main.java");
        Assert.Equal(TestPaths.Of("/work/src/test/java/demo/MainTest.java"), CodeStructure.TestCandidates(main)[0]);
        string test = TestPaths.Of("/work/src/test/kotlin/demo/MainTests.kt");
        Assert.Equal(TestPaths.Of("/work/src/main/kotlin/demo/Main.kt"), CodeStructure.TestCandidates(test)[0]);
        Assert.True(CodeStructure.IsTestPath(test));
        Assert.False(CodeStructure.IsTestPath(main));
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

    private string Write(string relative, string text)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [AvaloniaFact]
    public async Task TheWindowMovesStatementsFoldsBlocksAndFindsOccurrences()
    {
        string main = Write("src/main/java/demo/Main.java", Java);
        string test = Write("src/test/java/demo/MainTest.java", "package demo;\n\nclass MainTest {}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.GoTo(new TextPosition(3, 8));
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.MoveStatementDown));
            string movedText = window.Editor.Document.Snapshot.ToString();
            Assert.True(movedText.IndexOf("three();", StringComparison.Ordinal) < movedText.IndexOf("two();", StringComparison.Ordinal), movedText);

            window.Editor.GoTo(new TextPosition(3, 8));
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.CollapseBlock));
            Assert.Contains(window.Editor.FoldRegions, r => r.Folded);

            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.GoToTest));
            Assert.Equal(test, window.SourcePath);

            // Next Occurrence over Problems, from the test file back to the problem in Main.
            window.ProblemsTool.Update([new JvmDiagnostic(main, 3, 8, 3, 11, JvmDiagnosticSeverity.Error, "broken")], root);
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.NextOccurrence));
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(3, window.Editor.CaretPosition.Line);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task AutoIndentInTheWindowKeepsALeadingBlockComment()
    {
        string main = Write("src/main/java/demo/Main.java",
            "class Main {\n    void a() {\n/* keep */ one();\n    }\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.GoTo(new TextPosition(2, 4));
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.AutoIndentLines));
            string text = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("        /* keep */ one();", text, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task NextOccurrenceStepsThroughSeveritySortedProblemsByIndexWithoutSkipping()
    {
        // Sorted by severity first: the error (later in the file) is row 1, the warning (earlier) row 2.
        string main = Write("src/main/java/demo/Main.java",
            string.Join('\n', Enumerable.Range(0, 12).Select(i => $"line{i}")) + "\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.ProblemsTool.Update([
                new JvmDiagnostic(main, 1, 0, 1, 1, JvmDiagnosticSeverity.Warning, "early warning"),
                new JvmDiagnostic(main, 10, 0, 10, 1, JvmDiagnosticSeverity.Error, "late error"),
            ], root);
            window.Editor.GoTo(new TextPosition(10, 0));
            // At the error (row 1): next is the warning (row 2), not a wrap back to the error by place.
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.NextOccurrence));
            Assert.Equal(1, window.Editor.CaretPosition.Line);
            Assert.Contains("Occurrence 2 of 2", window.StatusText, StringComparison.Ordinal);
            // And on round to the error again.
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.NextOccurrence));
            Assert.Equal(10, window.Editor.CaretPosition.Line);
            Assert.Contains("Occurrence 1 of 2", window.StatusText, StringComparison.Ordinal);
            // Previous goes back by index too.
            Assert.True(window.RunFromMenu(WayfarerWanderer.App.Shell.AppActions.PreviousOccurrence));
            Assert.Equal(1, window.Editor.CaretPosition.Line);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }
}
