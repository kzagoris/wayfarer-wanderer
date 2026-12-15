using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Which declarations a usage count stands over, and what it may say of them: a compact source file's
/// unwritten class, methods nothing can override, and a main the launcher starts.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SignpostRulesTests
{
    private const string CompactSource =
        "void main() {\n\n    int[] numbers = new int[5];\n    helper();\n    for (int i = 0; i < numbers.length; i++) {\n"
        + "        IO.println(numbers[i]);\n    }\n}\n\nvoid helper() {\n}\n";

    /// <summary>JDT LS's own answer for <see cref="CompactSource"/> in App.java: the class nothing declares is named by
    /// the file and placed over all of it.</summary>
    private const string CompactOutline = """
        [{"name":"App","kind":5,"range":{"start":{"line":0,"character":0},"end":{"line":11,"character":0}},
          "selectionRange":{"start":{"line":0,"character":0},"end":{"line":11,"character":0}},"detail":"","children":[
          {"name":"main()","kind":6,"range":{"start":{"line":0,"character":0},"end":{"line":7,"character":1}},
           "selectionRange":{"start":{"line":0,"character":5},"end":{"line":0,"character":9}},"detail":" : void"},
          {"name":"helper()","kind":6,"range":{"start":{"line":9,"character":0},"end":{"line":10,"character":1}},
           "selectionRange":{"start":{"line":9,"character":5},"end":{"line":9,"character":11}},"detail":" : void"}]}]
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void ACompactSourceFilesUnwrittenClassHasNoSignpostAndItsMethodsNoImplementations()
    {
        IReadOnlyList<SymbolRow> outline = EditorWindow.DocumentSymbols(TestLanguageSession.Json(CompactOutline), "App.java");
        SignpostRules rules = new(outline, TextSnapshot.From(CompactSource), "App.java");
        Assert.Equal(["main()", "helper()"], outline.Where(rules.Heads).Select(row => row.Name));
        Assert.DoesNotContain(outline.Where(rules.Heads), rules.CanBeImplemented);
        Assert.Equal("main()", Assert.Single(outline, rules.IsLaunched).Name);
    }

    [Fact]
    public void AWrittenClassKeepsItsSignpostAndOnlyAnOverridableMethodItsImplementations()
    {
        const string source =
            "public class App<T> {\n    App() { }\n    void open() { }\n    static void shared() { }\n    private void own() { }\n"
            + "    /** final */\n    @Deprecated\n    protected final void last() { }\n    /** static, private, final */\n    void told() { }\n}\n";
        IReadOnlyList<SymbolRow> outline =
        [
            Row(source, "App<T>", SymbolKind.Class, 0, "public class"),
            Row(source, "App()", SymbolKind.Constructor, 1, "App() {"),
            Row(source, "open()", SymbolKind.Method, 1, "void open"),
            Row(source, "shared()", SymbolKind.Method, 1, "static void shared"),
            Row(source, "own()", SymbolKind.Method, 1, "private void own"),
            Row(source, "last()", SymbolKind.Method, 1, "/** final */"),
            Row(source, "told()", SymbolKind.Method, 1, "/** static, private, final */"),
        ];
        SignpostRules rules = new(outline, TextSnapshot.From(source), "App.java");
        Assert.All(outline, row => Assert.True(rules.Heads(row)));
        Assert.Equal(["open()", "told()"], outline.Where(rules.CanBeImplemented).Select(row => row.Name));
        Assert.DoesNotContain(outline, rules.IsLaunched);
    }

    [Theory]
    [InlineData("public static void ", "(String[] args) {", false, true)]
    [InlineData("public static void ", "(final String... args) {", false, true)]
    [InlineData("static void ", "(java.lang.String args[]) {", false, true)]
    [InlineData("@Deprecated // private\n    void ", "() {", true, true)]
    [InlineData("void ", "() {", false, false)]
    [InlineData("private static void ", "(String[] args) {", true, false)]
    [InlineData("abstract void ", "();", true, false)]
    [InlineData("static int ", "(String[] args) {", true, false)]
    [InlineData("static void ", "(int count) {", true, false)]
    [InlineData("static void ", "(String name) {", true, false)]
    [InlineData("static void ", "(String[] args, int count) {", true, false)]
    public void AJavaMainIsOneTheLauncherStarts(string header, string rest, bool inClass, bool launched) =>
        Assert.Equal(launched, DeclarationText.IsJavaMain(header, rest, inClass));

    [Fact]
    public void AKotlinTopLevelMainIsLaunchedAndAClassesIsNot()
    {
        const string source = "fun main() {\n}\n\nclass Tool {\n    fun main(count: Int) {\n    }\n}\n";
        IReadOnlyList<SymbolRow> outline =
        [
            Row(source, "main", SymbolKind.Function, 0, "fun main()"),
            Row(source, "Tool", SymbolKind.Class, 0, "class Tool"),
            Row(source, "main", SymbolKind.Method, 1, "fun main(count"),
        ];
        SignpostRules rules = new(outline, TextSnapshot.From(source), "Main.kt");
        Assert.Same(outline[0], Assert.Single(outline, rules.IsLaunched));
        Assert.All(outline, row => Assert.True(rules.Heads(row)));
    }

    /// <summary>In the window: nothing stands over the starter's main until something calls it.</summary>
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ACompactStartersMainShowsACountOnlyWhereSomethingCallsIt(int calls)
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-signposts-compact-").FullName);
        string file = Path.Combine(folder, "App.java");
        File.WriteAllText(file, CompactSource);
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            TestLanguageSession.Install(window, folder, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/documentSymbol" => TestLanguageSession.Json(CompactOutline),
                "textDocument/references" when LineOf(request) == 9 => TestLanguageSession.Locations((file, 3, 4, 3, 10)),
                "textDocument/references" when calls > 0 => TestLanguageSession.Locations((file, 10, 0, 10, 0)),
                "textDocument/references" or "textDocument/definition" or "textDocument/implementation" => TestLanguageSession.Locations(),
                _ => null,
            }));
            window.OpenSource(file);
            int passes = window.SignpostPassesCompleted;
            await UntilAsync(() => window.SignpostPassesCompleted > passes && window.Editor.RowsAbove.Count > 0,
                () => "The count never ended: " + string.Join(" | ", Rows(window)), TimeSpan.FromSeconds(30));
            Assert.Equal(calls > 0 ? ["0: 1 usage", "9: 1 usage"] : ["9: 1 usage"], Rows(window));
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            Directory.Delete(folder, recursive: true);
        }

        static int LineOf(JsonElement request) =>
            request.GetProperty("params").GetProperty("position").GetProperty("line").GetInt32();
    }

    /// <summary>The same with the real Java server, on a new IntelliJ starter whose App also has a comment and an import
    /// above its main.</summary>
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to count usages in a new IntelliJ starter.")]
    public async Task ANewIntelliJStarterShowsNoCountsOverItsMain()
    {
        string parent = Directory.CreateTempSubdirectory("wayfarer signposts ").FullName;
        ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
        {
            ProjectName = "Counted",
            Destination = Path.Combine(parent, "counted"),
            GroupId = "com.example",
            ArtifactId = "counted",
            PackageName = "com.example.counted",
            JdkHome = NewProjectTests.CompactJdkHome(),
            Kind = NewProjectKind.Application,
            Language = NewProjectLanguage.Java,
            Build = NewProjectBuild.IntelliJ,
            LaunchName = "Run",
        }, Cancel);
        string root = generated.Destination;
        string source = Path.Combine(root, "src", "App.java");
        await File.WriteAllTextAsync(source, "// The app.\nimport java.util.List;\n\n" + CompactSource, Cancel);
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, Cancel);
            window.OpenSource(source);
            await UntilAsync(() => Rows(window).Contains("12: 1 usage"),
                () => "helper's one usage was never counted: " + string.Join(" | ", Rows(window)), TimeSpan.FromMinutes(3));
            Assert.Equal(["12: 1 usage"], Rows(window));
            if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } output)
            {
                using var frame = window.CaptureRenderedFrame();
                frame!.Save(Path.Combine(output, "wayfarer-signposts-starter.png"), new PngBitmapEncoderOptions());
            }
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            try { Directory.Delete(parent, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task UntilAsync(Func<bool> done, Func<string> failure, TimeSpan limit)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed > limit)
            {
                Assert.Fail(failure());
            }
            await Task.Delay(20, Cancel);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Each signpost as its declaration's line (0-based) and its words.</summary>
    private static string[] Rows(EditorWindow window) =>
        [.. window.Editor.RowsAbove.Select(row =>
            $"{window.Editor.Document.Snapshot.GetLineFromOffset(row.Offset)}: {string.Join(", ", row.Words.Select(word => word.Text))}")];

    /// <summary>A declaration's row as a server lists it: its range from where <paramref name="from"/> stands, its place
    /// its name's after that.</summary>
    private static SymbolRow Row(string source, string name, SymbolKind kind, int depth, string from)
    {
        TextSnapshot text = TextSnapshot.From(source);
        int start = source.IndexOf(from, StringComparison.Ordinal);
        string simple = new([.. name.TakeWhile(char.IsLetter)]);
        int at = source.IndexOf(simple + (name.Contains('<') ? "<" : name == "Tool" ? " " : "("), start, StringComparison.Ordinal);
        return new SymbolRow(name, null, null, kind, "App.java", text.GetPosition(at), depth) { Start = text.GetPosition(start) };
    }
}
