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

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-code-structure-").FullName);

    public CodeStructureTests()
    {
        Write("pom.xml", "<project />");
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
    public void TestCandidatesSwapMainAndTestTreesAndNames()
    {
        string main = "/work/src/main/java/demo/Main.java";
        Assert.Equal("/work/src/test/java/demo/MainTest.java", CodeStructure.TestCandidates(main)[0]);
        string test = "/work/src/test/kotlin/demo/MainTests.kt";
        Assert.Equal("/work/src/main/kotlin/demo/Main.kt", CodeStructure.TestCandidates(test)[0]);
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
        string path = Path.Combine(root, relative);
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
}
