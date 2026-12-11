using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>Live templates, postfix templates and Surround With for Java and Kotlin: the built-ins and their
/// settings (TemplateChange's differences), expansion by Tab and from completion's own items, and Surround
/// With around the chosen code.</summary>
public sealed class TemplatesTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-templates-").FullName);

    public TemplatesTests()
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

    [Fact]
    public void BuiltInsCarrySoutPsvmForiIterAndTheNullChecks()
    {
        string[] java = [.. LiveTemplates.BuiltIn.Where(t => t.Language == "java").Select(t => t.Abbreviation)];
        Assert.Contains("sout", java);
        Assert.Contains("psvm", java);
        Assert.Contains("fori", java);
        Assert.Contains("iter", java);
        Assert.Contains("ifn", java);
        Assert.Contains("inn", java);
        string[] kotlin = [.. LiveTemplates.BuiltIn.Where(t => t.Language == "kotlin").Select(t => t.Abbreviation)];
        Assert.Contains("sout", kotlin);
        Assert.Contains("main", kotlin);
        Assert.Contains("ifn", kotlin);
        Assert.Contains("inn", kotlin);
    }

    [Fact]
    public void SoutExpandsThroughTheEditorsSnippetReading()
    {
        LiveTemplate sout = LiveTemplates.BuiltIn.First(t => t.Language == "java" && t.Abbreviation == "sout");
        Snippet snippet = Snippet.Parse(sout.Text, [], "        ", "    ");
        Assert.Equal("System.out.println();", snippet.Text);
        Assert.Equal("System.out.println(".Length, snippet.End.Start);
        Assert.Empty(snippet.Fields);
    }

    [Fact]
    public void PostfixExpressionsReadBackwardsOverNamesCallsAndDots()
    {
        Assert.Equal(new PostfixExpression(0, "foo", "foo"), LiveTemplates.ExpressionBefore("foo.var", 3));
        Assert.Equal(new PostfixExpression(4, "y", "y"), LiveTemplates.ExpressionBefore("x + y.var", 5));
        PostfixExpression call = LiveTemplates.ExpressionBefore("a.b().var", 5)!.Value;
        Assert.Equal("a.b()", call.Text);
        Assert.Equal("b", call.Name);
        Assert.Null(LiveTemplates.ExpressionBefore(" .var", 1));
        Assert.Null(LiveTemplates.ExpressionBefore("12.var", 2));
    }

    [Fact]
    public void TemplateChangesRoundTripThroughTheSettings()
    {
        LiveTemplate sout = LiveTemplates.BuiltIn.First(t => t.Language == "java" && t.Abbreviation == "sout");
        LiveTemplate psvm = LiveTemplates.BuiltIn.First(t => t.Language == "java" && t.Abbreviation == "psvm");
        LiveTemplate mine = new("hi", "Say hi", TemplateScope.Statement, "System.out.println(\"hi\");", [])
        {
            Key = "user:mine",
            Language = "java",
        };
        AppSettings settings = new()
        {
            LiveTemplates = TemplateChange.Of([sout with { Text = "System.out.println(\"x\");" }, psvm with { Enabled = false }, mine]),
            PostfixTemplates = new Dictionary<string, bool> { ["java:var"] = false },
        };
        TemplateSet set = TemplateSet.Of(settings.Clamped());
        Assert.Equal("System.out.println(\"x\");", set.All.First(t => t.Key == sout.Key).Text);
        Assert.DoesNotContain(set.In("java"), t => t.Key == psvm.Key);
        Assert.Contains(set.All, t => t.Key == "user:mine" && t.Abbreviation == "hi");
        Assert.DoesNotContain(set.PostfixFor("java"), t => t.Name == "var");
        Assert.Contains(set.PostfixFor("java"), t => t.Name == "sout");

        AppSettings off = settings with { PostfixCompletion = false };
        Assert.Empty(TemplateSet.Of(off).Postfix);
    }

    [AvaloniaFact]
    public async Task TabAfterSoutExpandsItInPlace()
    {
        string main = Write("src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    void run() {\n        sout\n    }\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.Focus();
            window.Editor.GoTo(new TextPosition(4, 12));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
            string text = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("System.out.println();", text, StringComparison.Ordinal);
            Assert.Equal(4, window.Editor.CaretPosition.Line);
            Assert.Equal(8 + "System.out.println(".Length, window.Editor.CaretPosition.Column);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task TabAfterAPostfixNameWrapsItsExpression()
    {
        string main = Write("src/main/java/demo/Main.java",
            "package demo;\n\nclass Main {\n    int count;\n\n    void run() {\n        count.var\n    }\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.Focus();
            window.Editor.GoTo(new TextPosition(6, 17));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
            string text = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("var count = count;", text, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task SurroundWithWrapsTheChosenLinesInAnIf()
    {
        string main = Write("src/main/java/demo/Main.java",
            "package demo;\n\nclass Main {\n    void run() {\n        one();\n        two();\n    }\n}\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(main);
            window.Editor.Focus();
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            int start = snapshot.GetLineStart(4) + 8;
            int end = snapshot.GetLine(5).End;
            window.Editor.Selections = SelectionSet.Single(new Selection(start, end));
            Assert.True(window.RunFromMenu(AppActions.SurroundWith));
            SurroundPopup popup = Assert.IsType<SurroundPopup>(window.SearchShown);
            popup.Choose();
            Dispatcher.UIThread.RunJobs();
            string text = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("if (true)", text, StringComparison.Ordinal);
            Assert.Contains("one();", text, StringComparison.Ordinal);
            Assert.Contains("two();", text, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
        Dispatcher.UIThread.RunJobs();
    }
}
