using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Refactoring;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>One Java project of Maven's layout with its server, for every test of <see cref="JavaRefactoringServerTests"/>: none but the one through the window changes it.</summary>
public sealed class JavaRefactoringProject : IAsyncLifetime
{
    private static readonly Dictionary<string, string> Sources = new()
    {
        ["shapes/Shape.java"] = "package shapes;\n\npublic abstract class Shape implements Named {\n    /** Its area. */\n    public abstract int area(int scale, String unit);\n\n    protected String label() { return \"shape\"; }\n\n    protected String used() { return \"used\"; }\n}\n",
        ["shapes/Named.java"] = "package shapes;\n\npublic interface Named {\n}\n",
        ["shapes/Square.java"] = "package shapes;\n\npublic class Square extends Shape {\n    private int side = 2;\n\n    @Override\n    public int area(int scale, String unit) { return side * side * scale; }\n\n    public int id() { return 7; }\n\n    int round() { return side; }\n}\n",
        ["shapes/Circle.java"] = "package shapes;\n\npublic class Circle extends Shape {\n    @Override\n    public int area(int scale, String unit) { return 3 * scale; }\n}\n",
        ["use/Uses.java"] = "package use;\n\nimport shapes.Circle;\nimport shapes.Shape;\nimport shapes.Square;\n\npublic class Uses {\n    int all(Shape shape) { return shape.area(1, \"cm\") + new Square().area(2, \"m\") + new Square().id(); }\n    Shape one() { return new Circle(); }\n}\n",
        ["shapes/Prints.java"] = "package shapes;\n\nclass Prints {\n    String all(Shape shape) { return shape.used(); }\n}\n",
        ["move/Thing.java"] = "package move;\n\npublic class Thing {\n    public static final int MAX = 3;\n    public int open = 2;\n    public static String twice(String s) { return s + s + MAX; }\n    public static class Part { public int n = MAX; }\n    public String tell(Other other) { return other.name + open; }\n    public String tell() { return \"\"; }\n}\n",
        ["move/Other.java"] = "package move;\n\npublic class Other {\n    public String name = \"o\";\n}\n",
        ["move/Hides.java"] = "package move;\n\npublic class Hides {\n    int hidden = 1;\n}\n",
        ["move/Near.java"] = "package move;\n\nclass Near {\n    Other other = new Other();\n    String s = new Thing().tell(other) + Thing.twice(\"x\") + new Thing.Part().n + new Hides().hidden;\n}\n",
        ["move/below/Deep.java"] = "package move.below;\n\npublic class Deep extends move.Other { }\n",
        ["drop/Kept.java"] = "package drop;\n\npublic class Kept {\n    void unused() { }\n    int used() { return 1; }\n    int calls = used();\n    static int next() { return 2; }\n}\n",
        ["drop/Alone.java"] = "package drop;\n\nclass Alone { }\n",
        ["drop/Runs.java"] = "package drop;\n\nclass Runs implements Runnable {\n    public void run() { }\n}\n",
        ["face/Service.java"] = "package face;\n\nimport java.io.IOException;\nimport java.util.List;\n\npublic class Service<T extends Comparable<T>> {\n    /** Adds. */\n    public List<T> add(T item) throws IOException { return null; }\n    public void stop() { }\n    void own() { }\n}\n",
        ["face/Client.java"] = "package face;\n\nclass Client {\n    Service<String> service = new Service<>();\n    void go(Service<String> other) throws Exception { service.add(\"x\"); other.add(\"y\"); }\n}\n",
        ["over/Over.java"] = "package over;\n\nclass Over {\n    void f(long x) { }\n    void g(int x) { }\n    static int i;\n    static int n() { return i++; }\n    void swap(int a, int b) { }\n    void calls() { g(1); f(2); swap(n(), n()); Runnable r = () -> g(3); }\n}\n",
        ["over/Takes.java"] = "package over;\n\nclass Takes {\n    static void take(String s) { }\n    static void take(Object o) { }\n    String value() { return \"x\"; }\n    void both(int a, int b) { }\n    void go() {\n        take(value());\n        int i = 0;\n        both(i++, i);\n        both(i, 5);\n    }\n}\n",
        ["over/Base.java"] = "package over;\n\nclass Base {\n    Base() { }\n}\n\nclass Low extends Base {\n    Low() { }\n}\n",
        ["blocks/Blocks.java"] = "package blocks;\n\npublic class Blocks {\n    int n = 1;\n\n    class Inner {\n        String s = \"\"\"\n            a\n            /** */\n            b\n            \"\"\";\n\n        int m() { return n; }\n    }\n}\n",
        ["window/Main.java"] = "package window;\n\nclass Main {\n    int add(int a) { return a; }\n    int run() { return add(1); }\n}\n",
        ["window/Calls.java"] = "package window;\n\nclass Calls {\n    int use(Main main) { return main.add(2); }\n}\n",
    };

    public string Root { get; } = TestFolders.Create("wayfarer java refactoring ");

    private string State { get; } = TestFolders.Create("wayfarer-java-refactoring-state-");

    internal JvmLanguageClient Java { get; private set; } = null!;

    public string SourceRoot => Path.Combine(Root, "app", "src", "main", "java");

    public string PathOf(string file) => Path.Combine(SourceRoot, file.Replace('/', Path.DirectorySeparatorChar));

    public async ValueTask InitializeAsync()
    {
        foreach ((string file, string text) in Sources)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(file))!);
            await File.WriteAllTextAsync(PathOf(file), text);
        }
        if (!JdtlsKotlinBundleTests.JdtInstalled) return;
        JvmToolchain jdk = new(JdkEnvironment.Current.FindTooling().Home, 21, null);
        string at = Path.Combine(Root, "app");
        JvmModule module = new("app", "app", at, jdk, jdk, jdk, [], [])
        {
            Key = TestKeys.Module("app"),
            SourceSets = [new JvmSourceSet("app:main", "main", false, [new(SourceRoot, JvmSourceKind.MainJava)], [Path.Combine(at, "target", "classes")], [], [])
                { Key = TestKeys.Set("app:main"), Compiler = new JvmCompilerSettings { Release = 17 } }],
        };
        WorkspaceTrust.Trust(Root);
        Java = await JvmLanguageClient.StartAsync(Root, "java", CancellationToken.None, new WorkspaceSnapshot(1, Root, JvmBuildSystem.Maven, Path.Combine(Root, "pom.xml"), jdk, [module]), State);
    }

    public async ValueTask DisposeAsync()
    {
        if (Java is not null) await Java.DisposeAsync();
        WorkspaceTrust.TakeBack(Root);
        TestFolders.Delete(Root);
        TestFolders.Delete(State);
    }
}

/// <summary>The refactorings as the installed Java server works them out: what each changes compiles with javac, and what could not be kept right is refused with why.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JavaRefactoringServerTests(JavaRefactoringProject project) : IClassFixture<JavaRefactoringProject>
{
    private const string NoServer = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AChangedSignatureReachesTheFamilyAndEveryCall()
    {
        // Asked at an override: the method the family starts at is what changes.
        (JavaRefactoringRequest at, JavaRefactoringSubject subject) = await SubjectAsync(JavaRefactorings.ChangeSignature, "shapes/Square.java", "int |area");
        Assert.Contains("Shape.area", subject.Note, StringComparison.Ordinal);
        at = at with
        {
            Name = "size", ReturnType = "int", Visibility = "public",
            Parameters = [new(1, "String", "unit"), new(-1, "java.util.List<String>", "notes", "java.util.List.of()"), new(0, "int", "by")],
        };
        // A caller takes an int of it.
        Assert.Contains("cannot convert from long to int", (await JavaRefactorings.ChangeAsync(project.Java, at with { ReturnType = "long" }, await MarkAsync(), Cancel)).Refused, StringComparison.Ordinal);
        Dictionary<string, string> after = await CompiledAsync(at);
        Assert.Contains("import java.util.List;", after["shapes/Shape.java"], StringComparison.Ordinal);
        Assert.Contains("public abstract int size(String unit, List<String> notes, int by);", after["shapes/Shape.java"], StringComparison.Ordinal);
        Assert.Contains("public int size(String unit, List<String> notes, int by) { return side * side * by; }", after["shapes/Square.java"], StringComparison.Ordinal);
        Assert.Contains("public int size(", after["shapes/Circle.java"], StringComparison.Ordinal);
        Assert.Contains("shape.size(\"cm\", ", after["use/Uses.java"], StringComparison.Ordinal);
        Assert.Equal(4, after.Count);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task ASignatureThatWouldNotCompileOrWouldTakeOthersCallsIsRefused()
    {
        (JavaRefactoringRequest at, _) = await SubjectAsync(JavaRefactorings.ChangeSignature, "over/Over.java", "void |g");
        at = at with { Name = "g", ReturnType = "void", Visibility = "package-private", Parameters = [new(0, "int", "x")] };
        Assert.NotNull((await JavaRefactorings.ChangeAsync(project.Java, at with { Name = "f" }, await MarkAsync(), Cancel)).Refused);
        Assert.Contains("Nope", (await JavaRefactorings.ChangeAsync(project.Java, at with { Parameters = [new(0, "Nope", "x")] }, await MarkAsync(), Cancel)).Refused, StringComparison.Ordinal);
        Assert.Contains("not applicable", (await JavaRefactorings.ChangeAsync(project.Java, at with { Parameters = [new(0, "int", "x"), new(-1, "int", "y", "\"s\"")] }, await MarkAsync(), Cancel)).Refused,
            StringComparison.Ordinal);
        Assert.Contains("h(3)", (await CompiledAsync(at with { Name = "h" }))["over/Over.java"], StringComparison.Ordinal);

        // What the arguments do is done in another order, which the person is told.
        (at, _) = await SubjectAsync(JavaRefactorings.ChangeSignature, "over/Over.java", "void |swap");
        JavaRefactoringResult swapped = await JavaRefactorings.ChangeAsync(project.Java,
            at with { Name = "swap", ReturnType = "void", Visibility = "package-private", Parameters = [new(1, "int", "b"), new(0, "int", "a")] }, await MarkAsync(), Cancel);
        Assert.Null(swapped.Refused);
        Assert.Contains(swapped.Problems!, problem => problem.Text.Contains("will do it after", StringComparison.Ordinal) && problem.Line == 9);
    }

    /// <summary>Each compiles, and does something else than it did: the person is told where.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task WhatTheNewSignatureMakesTheCodeAroundDoOtherwiseIsSaid()
    {
        (JavaRefactoringRequest at, _) = await SubjectAsync(JavaRefactorings.ChangeSignature, "over/Takes.java", "String |value");
        JavaRefactoringResult made = await JavaRefactorings.ChangeAsync(project.Java, at with { Name = "value", ReturnType = "Object", Visibility = "package-private", Parameters = [] }, await MarkAsync(), Cancel);
        Assert.Null(made.Refused);
        JavaRefactoringProblem said = Assert.Single(made.Problems!);
        Assert.Equal(("This runs take(String), and will run take(Object): it fits the new type", 9), (said.Text, said.Line));

        // Only one of the two does something, and the other reads what that changes.
        (at, _) = await SubjectAsync(JavaRefactorings.ChangeSignature, "over/Takes.java", "void |both");
        made = await JavaRefactorings.ChangeAsync(project.Java, at with { Name = "both", ReturnType = "void", Visibility = "package-private", Parameters = [new(1, "int", "b"), new(0, "int", "a")] }, await MarkAsync(), Cancel);
        Assert.Null(made.Refused);
        Assert.Equal(11, Assert.Single(made.Problems!).Line);

        // The call of a superclass's constructor that goes without saying is written.
        (at, _) = await SubjectAsync(JavaRefactorings.ChangeSignature, "over/Base.java", "    |Base()");
        Assert.Contains("super(3)", (await CompiledAsync(at with { Name = "Base", Visibility = "package-private", Parameters = [new(-1, "int", "a", "3")] }))["over/Base.java"], StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AClassMovesToAPackageWithItsImportsAndNotWhereItCannotBeSeen()
    {
        (JavaRefactoringRequest at, JavaRefactoringSubject subject) = await SubjectAsync(JavaRefactorings.Move, "move/Other.java", "class |Other");
        Assert.Equal("move.Other", subject.Qualified);
        JavaMoveWay way = Assert.Single(subject.Ways!);
        Dictionary<string, string> after = await CompiledAsync(at with { To = way.Id, Target = way.Targets!.Single(target => target.Text == "use").Id });
        Assert.StartsWith("package use;", after["use/Other.java"], StringComparison.Ordinal);
        Assert.Contains("import use.Other;", after["move/Near.java"], StringComparison.Ordinal);
        Assert.Contains("extends use.Other", after["move/below/Deep.java"], StringComparison.Ordinal);

        (at, subject) = await SubjectAsync(JavaRefactorings.Move, "move/Hides.java", "class |Hides");
        JavaRefactoringResult refused = await JavaRefactorings.ChangeAsync(project.Java, at with { To = "folder", Target = subject.Ways![0].Targets!.Single(target => target.Text == "use").Id }, await MarkAsync(), Cancel);
        Assert.Contains("hidden", refused.Refused, StringComparison.Ordinal);
        Assert.Null(refused.Files);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task MembersMoveToClassesAndAPackageToItsNewName()
    {
        (JavaRefactoringRequest at, JavaRefactoringSubject subject) = await SubjectAsync(JavaRefactorings.Move, "move/Thing.java", "String |twice");
        Dictionary<string, string> after = await CompiledAsync(at with { To = "class", Target = Way(subject, "class").Targets!.Single(target => target.Text == "use.Uses").Id });
        Assert.Contains("Uses.twice(\"x\")", after["move/Near.java"], StringComparison.Ordinal);

        (at, subject) = await SubjectAsync(JavaRefactorings.Move, "move/Thing.java", "String |tell(Other");
        after = await CompiledAsync(at with { To = "target", Target = Way(subject, "target").Targets!.Single().Id });
        Assert.Contains("other.tell(new Thing())", after["move/Near.java"], StringComparison.Ordinal);

        (at, subject) = await SubjectAsync(JavaRefactorings.Move, "move/Thing.java", "class |Part");
        Assert.NotNull(Way(subject, "file"));
        after = await CompiledAsync(at with { To = "file" });
        Assert.Contains("class Part", after["move/Part.java"], StringComparison.Ordinal);

        // What JDT writes over the outer object says nothing and goes; what only looks like it in a text stays.
        (at, _) = await SubjectAsync(JavaRefactorings.Move, "blocks/Blocks.java", "class |Inner");
        string inner = (await CompiledAsync(at with { To = "file", Name = "outer" }))["blocks/Inner.java"].ReplaceLineEndings("\n");
        Assert.True(Regex.IsMatch(inner, "\\n(\\s*)a\\n\\1/\\*\\* \\*/\\n\\1b\\n") && inner.Split("/**").Length == 2, inner);

        at = new(JavaRefactorings.Move, new Uri(project.PathOf("move")).AbsoluteUri, -1);
        subject = await JavaRefactorings.DescribeAsync(project.Java, at, await MarkAsync(), Cancel);
        Assert.Equal("package", subject.Kind);
        after = await CompiledAsync(at with { Id = subject.Id, To = "package", Name = "gone.far", Below = true });
        Assert.StartsWith("package gone.far.below;", after["gone/far/below/Deep.java"], StringComparison.Ordinal);
        Assert.Contains("extends gone.far.Other", after["gone/far/below/Deep.java"], StringComparison.Ordinal);

        (_, subject) = await SubjectAsync(JavaRefactorings.Move, "move/Thing.java", "String |tell()", whole: false);
        Assert.Contains("nowhere to move to", subject.Problem, StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task SafeDeleteSaysWhatIsLeft()
    {
        (JavaRefactoringRequest at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "drop/Kept.java", "void |unused");
        Assert.DoesNotContain("unused", (await CompiledAsync(at))["drop/Kept.java"], StringComparison.Ordinal);

        (at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "drop/Alone.java", "class |Alone");
        JavaRefactoringResult made = await JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), Cancel);
        Assert.Empty(made.Usages!);
        Assert.True(Assert.Single(made.Files!).Deleted);

        (at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "drop/Kept.java", "int |used");
        made = await JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), Cancel);
        JavaUsage usage = Assert.Single(made.Usages!);
        Assert.Equal((project.PathOf("drop/Kept.java"), 6), (usage.Path, usage.Line));

        // The server was not told of a use written on disk since: it is found all the same.
        string later = project.PathOf("drop/Later.java");
        await File.WriteAllTextAsync(later, "package drop;\n\nclass Later {\n    int n = Kept.next();\n}\n", Cancel);
        try
        {
            (at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "drop/Kept.java", "int |next");
            usage = Assert.Single((await JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), Cancel)).Usages!);
            Assert.Equal((later, 4), (usage.Path, usage.Line));
        }
        finally
        {
            File.Delete(later);
        }

        // Nothing calls it, and the class is none without it.
        (at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "drop/Runs.java", "void |run");
        Assert.NotEmpty((await JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), Cancel)).Usages!);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AnInterfaceIsExtractedAndUsedInTheClasssPlace()
    {
        (JavaRefactoringRequest at, JavaRefactoringSubject subject) = await SubjectAsync(JavaRefactorings.ExtractInterface, "face/Service.java", "class |Service");
        Assert.Equal(["add(T): List<T>", "stop(): void"], subject.Members!.Select(member => member.Text));
        at = at with { Name = "Adds", Members = [.. subject.Members!.Select(member => member.Id)], Replace = true };
        Dictionary<string, string> after = await CompiledAsync(at);
        Assert.Contains("/** Adds. */", after["face/Adds.java"], StringComparison.Ordinal);
        Assert.Contains("List<T> add(T item) throws IOException;", after["face/Adds.java"], StringComparison.Ordinal);
        Assert.Contains("implements Adds<T>", after["face/Service.java"], StringComparison.Ordinal);
        Assert.Contains("Adds<String> service = new Service<>();", after["face/Client.java"], StringComparison.Ordinal);
        Assert.Contains("already exists", (await JavaRefactorings.ChangeAsync(project.Java, at with { Name = "Client" }, await MarkAsync(), Cancel)).Refused, StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task MembersGoUpAndDownWhereTheCodeStaysRight()
    {
        (JavaRefactoringRequest at, JavaRefactoringSubject subject) = await SubjectAsync(JavaRefactorings.PullMembersUp, "shapes/Square.java", "int |id");
        Assert.Equal(["shapes.Named", "shapes.Shape"], subject.Types!.Select(type => type.Text).Order(StringComparer.Ordinal));
        string id = Assert.Single(subject.Members!, member => member.Chosen).Id, round = subject.Members!.Single(member => member.Name == "round").Id;
        at = at with { Target = subject.Types!.Single(type => type.Text == "shapes.Shape").Id, Members = [id] };
        Dictionary<string, string> after = await CompiledAsync(at);
        Assert.Contains("public int id() { return 7; }", after["shapes/Shape.java"], StringComparison.Ordinal);
        Assert.DoesNotContain("id()", after["shapes/Square.java"], StringComparison.Ordinal);
        // It reads what only Square has; and Circle would have to have it.
        Assert.Contains("side", (await JavaRefactorings.ChangeAsync(project.Java, at with { Members = [round] }, await MarkAsync(), Cancel)).Refused, StringComparison.Ordinal);
        Assert.NotNull((await JavaRefactorings.ChangeAsync(project.Java, at with { Made = [id] }, await MarkAsync(), Cancel)).Refused);

        (at, subject) = await SubjectAsync(JavaRefactorings.PushMembersDown, "shapes/Shape.java", "String |label");
        Assert.Equal(["shapes.Circle", "shapes.Square"], subject.Types!.Select(type => type.Text).Order(StringComparer.Ordinal));
        string label = Assert.Single(subject.Members!, member => member.Chosen).Id, used = subject.Members!.Single(member => member.Name == "used").Id;
        after = await CompiledAsync(at with { Members = [label] });
        Assert.DoesNotContain("label", after["shapes/Shape.java"], StringComparison.Ordinal);
        Assert.Contains("label", after["shapes/Circle.java"], StringComparison.Ordinal);
        Assert.NotNull((await JavaRefactorings.ChangeAsync(project.Java, at with { Members = [used] }, await MarkAsync(), Cancel)).Refused);
        Assert.Contains("abstract String used()", (await CompiledAsync(at with { Members = [used], Made = [used] }))["shapes/Shape.java"], StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task WhatIsGivenUpIsGivenUpAndTheServerAnswersTheNext()
    {
        (JavaRefactoringRequest at, _) = await SubjectAsync(JavaRefactorings.SafeDelete, "shapes/Shape.java", "class |Shape");
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task<JavaRefactoringResult> asked = JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        Assert.NotEmpty((await JavaRefactorings.ChangeAsync(project.Java, at, await MarkAsync(), Cancel)).Usages!);
    }

    /// <summary>The whole way: the dialog over the server's own answers, unsaved text changed as the editor has it, and one Undo.</summary>
    [AvaloniaFact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task ThroughTheWindowUnsavedTextIsChangedAndOneUndoTakesItBack()
    {
        string main = project.PathOf("window/Main.java"), calls = project.PathOf("window/Calls.java"), callsBefore = File.ReadAllText(calls);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            window.OpenSource(main);
            Dispatcher.UIThread.RunJobs();
            window.LanguageSession = new JvmLanguageSession(project.Root, EditorWindow.JdtSources, null, (_, _) => Task.FromResult(project.Java), language => language == "java" ? project.Java : null,
                path => window.SentSourceFor(path));
            TextDocument document = window.Editor.Document;
            int run = document.Snapshot.ToString().IndexOf("    int run", StringComparison.Ordinal);
            document.Edit([new TextEdit(run, 0, "    int more() { return add(5); }\n")], window.Editor.Selections, window.Editor.Selections);
            string typed = document.Snapshot.ToString();
            window.Editor.Select(new TextRange(typed.IndexOf("add(int", StringComparison.Ordinal), 0));
            Task running = window.RunDialogRefactoringAsync(JavaRefactorings.ChangeSignature);
            await Wait.UntilAsync(() => window.RefactoringDialogShown is not null, "the dialog", () => window.StatusText ?? string.Empty, TimeSpan.FromMinutes(1));
            ChangeSignatureDialog dialog = Assert.IsType<ChangeSignatureDialog>(window.RefactoringDialogShown);
            Click(dialog.AddButton);
            dialog.Parameters[1].TypeBox.Text = "int";
            dialog.Parameters[1].NameBox.Text = "b";
            dialog.Parameters[1].DefaultBox.Text = "0";
            await dialog.NextAsync();
            Assert.True(dialog.Preview is not null, dialog.Problem);
            await dialog.NextAsync();
            await running;
            Assert.Contains("return add(5, 0);", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("main.add(2, 0)", File.ReadAllText(calls), StringComparison.Ordinal);
            window.Editor.Focus();
            Assert.True(window.UndoThere(redo: false), window.StatusText);
            await Wait.UntilAsync(() => window.Asking is not null);
            Click(window.Asking!.GetLogicalDescendants().OfType<Button>().First(button => Equals(button.Content, "Undo")));
            await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString() == typed && Wait.TextOf(calls) == callsBefore);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private Task<JvmAnswerMark> MarkAsync() => project.Java.MarkAsync(isNewest: true, Cancel);

    private static JavaMoveWay Way(JavaRefactoringSubject subject, string id) => subject.Ways!.Single(way => way.Id == id);

    /// <summary>What a refactoring is of where <paramref name="mark"/> says, its caret at the bar.</summary>
    private async Task<(JavaRefactoringRequest At, JavaRefactoringSubject Subject)> SubjectAsync(string kind, string file, string mark, bool whole = true)
    {
        string path = project.PathOf(file), text = await File.ReadAllTextAsync(path, Cancel);
        int start = text.IndexOf(mark.Replace("|", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(start >= 0, mark);
        JavaRefactoringRequest at = new(kind, new Uri(path).AbsoluteUri, start + mark.IndexOf('|', StringComparison.Ordinal));
        JavaRefactoringSubject subject = await JavaRefactorings.DescribeAsync(project.Java, at, await MarkAsync(), Cancel);
        if (whole) Assert.True(subject.Problem is null, subject.Problem);
        return (at with { Id = subject.Id }, subject);
    }

    /// <summary>The project with the refactoring made compiles; each file changed, by its place, as it is then.</summary>
    private async Task<Dictionary<string, string>> CompiledAsync(JavaRefactoringRequest asked)
    {
        JavaRefactoringResult made = await JavaRefactorings.ChangeAsync(project.Java, asked, await MarkAsync(), Cancel);
        Assert.True(made.Refused is null, made.Refused);
        Dictionary<string, string> all = Directory.EnumerateFiles(project.SourceRoot, "*.java", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText, PathNames.Comparer);
        Dictionary<string, string> changed = [];
        foreach (JavaRefactoredFile file in made.Files!)
        {
            string path = ServerAddress.PathOf(file.Uri)!, to = file.To is { } moved ? ServerAddress.PathOf(moved)! : path;
            Assert.StartsWith(project.SourceRoot, to, StringComparison.Ordinal);
            all.Remove(path, out string? before);
            if (!file.Created) Assert.Equal(RefactoredFiles.HashOf(before!), file.Before);
            if (file.Deleted) continue;
            changed[PathNames.Slashed(Path.GetRelativePath(project.SourceRoot, to))] = all[to] = file.Text ?? before!;
        }
        string work = TestFolders.Create("wayfarer-refactored-");
        try
        {
            List<string> files = [];
            foreach ((string path, string text) in all)
            {
                string at = Path.Combine(work, "src", Path.GetRelativePath(project.SourceRoot, path));
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                await File.WriteAllTextAsync(at, text, Cancel);
                files.Add(at);
            }
            string javac = Path.Combine(JdkEnvironment.Current.FindTooling().Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            ProcessResult ran = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(javac, ["-proc:none", "--release", "17", "-d", Path.Combine(work, "classes"), .. files], work));
            Assert.True(ran.ExitCode == 0, string.Join("\n", ran.Output.Select(line => line.Line)));
        }
        finally
        {
            TestFolders.Delete(work);
        }
        return changed;
    }
}
