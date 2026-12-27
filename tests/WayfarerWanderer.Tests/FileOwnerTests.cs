using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The one read of what a file is of (<see cref="JvmFileOwners"/>), and the looks through a model's sources that go by it.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FileOwnerTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-owners-");

    public void Dispose() => TestFolders.Delete(root);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Write(string relative, string text = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), text);
        return At(relative);
    }

    private JvmSourceRoot Java(string relative) => new(At(relative), JvmSourceKind.MainJava);

    private JvmSourceRoot Tests(string relative) => new(At(relative), JvmSourceKind.TestJava);

    private static string Test(string name) => $"package demo;\nimport org.junit.jupiter.api.Test;\nclass {name} {{\n    @Test void works() {{ }}\n}}\n";

    private WorkspaceSnapshot Of(params JvmModule[] modules) => new(1, root, JvmBuildSystem.Gradle, At("build.gradle"), HandModels.None, modules);

    /// <summary>app (main, its generators and processors, a second main set java9 of main's folder, tests, checks), app/inner inside it, and lib, whose tests
    /// share a folder with app's.</summary>
    private WorkspaceSnapshot Layout()
    {
        JvmSourceSet main = HandModels.Set("app", "main", false, Java("app/src"), new(At("app/res"), JvmSourceKind.MainResources)) with { Generators = [new(At("app/build/proto"), ["proto"])] };
        return Of(
            HandModels.Module("lib", At("lib"), [HandModels.Set("lib", "main", false, Java("lib/src")), HandModels.Set("lib", "test", true, Tests("lib/test"), Tests("fixtures"))]),
            HandModels.Module("app", At("app"), [HandModels.Set("app", "java9", false, Java("app/src"), Java("app/src9")), main, HandModels.Set("app", "test", true, Tests("app/test"), Tests("fixtures")),
                HandModels.Set("app", "checks", true, Tests("app/checks"))],
                set => new() { Release = 17, Excludes = set.Name is "main" or "java9" ? ["gen/**"] : [], GeneratedSources = set.Name == "main" ? At("app/build/processed") : null }),
            HandModels.Module("app:inner", At("app/inner"), [HandModels.Set("app:inner", "main", false, Java("app/inner/src"))]),
            HandModels.Module("torn", At("torn"), []) with { Problem = "its build file ends too soon" });
    }

    private static string Said(JvmFileOwners of) => $"{of.Module?.Id ?? "-"}:{of.Set?.Name ?? "-"} of [{string.Join(", ", of.All.Select(one => $"{one.Module.Id}:{one.SetName}{(one.Compiled ? "" : " uncompiled")}"))}] around {of.Around?.Id ?? "-"} others {of.Others ?? "-"}{(of.IsLeftOut ? " left out" : "")}";

    /// <summary>The same is said of a file whether the model's answers are made or not, whichever order the build names the modules in, and whether its folder is
    /// there yet.</summary>
    [Fact]
    public async Task AFileIsOfTheSameBeforeTheAnswersAreMadeAndAfter()
    {
        (string Path, string Said)[] files =
        [
            ("app/src/demo/App.java", "app:main of [app:main, app:java9] around app others java9"),
            ("app/src9/demo/Nine.java", "app:java9 of [app:java9] around app others -"),
            ("app/src/gen/Made.java", "app:main of [app:main uncompiled, app:java9 uncompiled] around app others java9 left out"),
            ("app/src/demo/view.fxml", "app:main of [app:main uncompiled, app:java9 uncompiled] around app others java9"),
            ("app/res/Template.java", "app:main of [app:main uncompiled] around app others -"),
            ("app/build/proto/demo/Wire.java", "app:main of [app:main uncompiled] around app others -"),
            ("app/build/processed/demo/App_.java", "app:main of [app:main] around app others -"),
            ("fixtures/demo/SharedTest.java", "app:test of [app:test, lib:test] around - others lib:test"),
            ("app/inner/src/demo/In.java", "app:inner:main of [app:inner:main] around app:inner others -"),
            ("app/inner/notes.txt", "app:inner:- of [] around app:inner others -"),
            ("app/notes/Note.java", "app:- of [] around app others -"),
            ("torn/src/Any.java", "torn:- of [] around torn others -"),
            ("elsewhere/Out.java", "-:- of [] around - others -"),
            ("app/src/../../elsewhere/Out.java", "-:- of [] around - others -"),
        ];
        WorkspaceSnapshot layout = Layout(), turned = layout with { Modules = [.. layout.Modules.Reverse().Select(module => module with { SourceSets = [.. module.SourceSets.Reverse()] })] };
        foreach (WorkspaceSnapshot snapshot in new[] { layout, turned })
        {
            string[] Look() => [.. files.Select(file => $"{file.Path}: {Said(JvmFileOwners.Of(snapshot, At(file.Path)))}")];
            string[] expected = [.. files.Select(file => $"{file.Path}: {file.Said}")];
            Assert.Null(snapshot.ReadyQueries);
            Assert.Equal(expected, Look());
            Assert.NotNull(await snapshot.PrepareQueriesAsync(Cancel));
            Assert.Equal(expected, Look());
            Write("app/build/proto/demo/Wire.java");
            Assert.Equal(expected, Look());
            TestFolders.Delete(At("app/build"));
        }
    }

    /// <summary>What a file names is looked for as its set is compiled: a test's among its own sources, then main's; main's never among the tests'.</summary>
    [Fact]
    public void WhatAFileNamesIsLookedForWhereItsSetIsCompiled()
    {
        WorkspaceSnapshot snapshot = Layout();
        static bool Code(JvmSourceKind kind) => kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava;
        Assert.Equal([At("app/src")], JvmFileOwners.Of(snapshot, At("app/res/view.fxml")).Lookup(Code));
        Assert.Equal([At("app/test"), At("fixtures"), At("app/src")], JvmFileOwners.Of(snapshot, At("app/test/view.fxml")).Lookup(Code));
        Assert.Equal([At("app/src")], JvmFileOwners.Of(snapshot, At("app/notes/view.fxml")).Lookup(Code));
        Assert.Empty(JvmFileOwners.Of(snapshot, At("elsewhere/view.fxml")).Lookup(Code));
    }

    /// <summary>The Java server's problem that bears on a file is its module's, by the same read: of a folder that no module's lies around too.</summary>
    [Fact]
    public void AServersProblemIsOfTheFilesModule()
    {
        JavaImportProblem app = new(At("app"), "app", "app"), lib = new(At("lib"), "lib", "lib"), all = new(null, "all", "all");
        string? Said(string file, params JavaImportProblem[] problems) => JavaImportProblem.For(Layout(), problems, At(file))?.Summary;
        Assert.Equal("app", Said("fixtures/demo/SharedTest.java", lib, app));
        Assert.Equal("lib", Said("lib/src/demo/Lib.java", app, lib));
        Assert.Equal("all", Said("elsewhere/Out.java", app, lib, all));
        Assert.Null(Said("app/inner/src/demo/In.java", app, lib));
    }

    /// <summary>Tests are found in every set of tests, whatever it is called: once for each that compiles the file, never where a pattern leaves it out, and a folder
    /// that two share is read once.</summary>
    [Fact]
    public async Task TestsAreFoundInEverySetOfTests()
    {
        foreach (string file in new[] { "app/checks/demo/DeepTest.java", "fixtures/demo/SharedTest.java", "app/src/demo/NoTest.java", "app/test/skip/SkippedTest.java" })
            Write(file, Test(Path.GetFileNameWithoutExtension(file)));
        WorkspaceSnapshot layout = Layout();
        WorkspaceSnapshot snapshot = layout with
        {
            Modules = [.. layout.Modules.Select(module => module.Id != "app" ? module : module with
            {
                Compilations = [.. module.Compilations.Select(one => one.Sets[0].Name == "test" ? one with { Options = new() { Excludes = ["skip/**"] } } : one)],
            })],
        };
        List<string> read = [];
        IReadOnlyList<JunitTestSource> found = await SourceScan.RunAsync(snapshot, () => SourceScan.Tests(snapshot, _ => null, path => { read.Add(Path.GetFileName(path)); return true; }, Cancel), Cancel);
        Assert.Equal(["app:checks demo.DeepTest.works", "app:test demo.SharedTest.works", "lib:test demo.SharedTest.works"], found.Select(test => $"{test.ModuleId}:{test.SourceSet} {test.FullName}").Order(StringComparer.Ordinal));
        Assert.Equal(["DeepTest.java", "SharedTest.java"], read.Order(StringComparer.Ordinal));
        using CancellationTokenSource stopped = new();
        Assert.ThrowsAny<OperationCanceledException>(() => SourceScan.Tests(snapshot, _ => null, _ => { stopped.Cancel(); return true; }, stopped.Token));
        Assert.True(SourceScan.Languages(snapshot, Cancel) is { Languages: ["java"], Whole: true });
        SourceScan.Bound.Value = 1;
        Assert.True(SourceScan.Languages(snapshot, Cancel) is { Languages: ["java"], Whole: false });
    }

    /// <summary>A look hands on what processors wrote where the set compiles it, nothing of a folder a pattern leaves out whole, which counts for nothing either, and
    /// each file once by where it is; the first main of a folder is none that the build leaves out or has in no set.</summary>
    [Fact]
    public async Task ALookIsOfWhatTheBuildCompiles()
    {
        const string main = "package demo;\nclass App {\n    public static void main(String[] args) { }\n}\n";
        foreach (string file in new[] { "app/src/gen/A.java", "app/src/gen/deep/B.java", "app/src/zed/App.java", "app/build/processed/demo/App_.java", "app/notes/Note.java" }) Write(file, main);
        ModelWindow.LinkFolder(At("app/src/linked"), Directory.CreateDirectory(At("app/src/zed")).FullName);
        string outside = TestFolders.Create("wayfarer-outside-");
        File.WriteAllText(Path.Combine(outside, "Secret.java"), main);
        ModelWindow.LinkFolder(At("app/src/out"), outside);
        WorkspaceSnapshot snapshot = Layout();
        SourceCoverage coverage = new();
        SourceScan.Bound.Value = 2;
        string[] found = await SourceScan.RunAsync(snapshot, () => SourceScan.Files(snapshot, null, Cancel, coverage).Select(file => file.Path).ToArray(), Cancel);
        Assert.Equal([At("app/build/processed/demo/App_.java"), At("app/src/zed/App.java")], found.Order(StringComparer.Ordinal));
        Assert.False(coverage.Incomplete);
        Assert.Equal("App.java", Path.GetFileName(SourceScan.MainUnder(snapshot, At("app/src"), _ => null, Cancel)?.Path));
        Assert.Null(SourceScan.MainUnder(snapshot, At("app/src/gen"), _ => null, Cancel));
        Assert.Null(SourceScan.MainUnder(snapshot, At("app/notes"), _ => null, Cancel));
        Directory.Delete(At("app/src/out"));
        TestFolders.Delete(outside);
    }

    /// <summary>A folder the build names by a link gives its files' packages by either spelling, once the answers know both.</summary>
    [Fact]
    public async Task ALinkedRootGivesThePackageOfAFileByEitherSpelling()
    {
        Directory.CreateDirectory(At("real/demo/deep"));
        ModelWindow.LinkFolder(At("linked"), At("real"));
        WorkspaceSnapshot snapshot = Of(HandModels.Module("app", root, [HandModels.Set("app", "checks", true, Tests("linked"))]));
        Assert.NotNull(await snapshot.PrepareQueriesAsync(Cancel));
        foreach (string spelled in new[] { "real/demo/deep", "linked/demo/deep" })
        {
            JvmFileOwner? held = JvmFileOwners.Of(snapshot, At(spelled)).RootOf((_, kind) => kind == JvmSourceKind.TestJava);
            Assert.Equal((spelled, "demo.deep", "checks"), (spelled, held?.Package, held?.SetName));
        }
        Assert.Equal(string.Empty, JvmFileOwners.Of(snapshot, At("real")).RootOf((_, _) => true)?.Package);
    }

    /// <summary>A file is of each module that a set of has it, wherever it lies, and not of the one around it: what is built again as it is saved.</summary>
    [Fact]
    public void ASharedFileIsOfEachModuleThatHasIt()
    {
        WorkspaceSnapshot snapshot = Layout();
        bool Of(string file, string module) => JvmFileOwners.Of(snapshot, At(file)).IsOf(TestKeys.Module(module));
        Assert.Equal((true, true, false), (Of("fixtures/demo/SharedTest.java", "app"), Of("fixtures/demo/SharedTest.java", "lib"), Of("fixtures/demo/SharedTest.java", "app:inner")));
        Assert.Equal((true, false), (Of("app/inner/src/demo/In.java", "app:inner"), Of("app/inner/src/demo/In.java", "app")));
        Assert.Equal((true, false), (Of("app/build.gradle", "app"), Of("elsewhere/Out.java", "app")));
    }

    /// <summary>What Run starts for a file is of the module that has it, not of the one whose folder is around it; a main that two modules list alike and no set has is
    /// no one's.</summary>
    [Fact]
    public void RunIsOfTheModuleThatHasTheFile()
    {
        JvmModule One(string id, string folder, params JvmSourceRoot[] roots) =>
            HandModels.Module(id, At(folder), [HandModels.Set(id, "main", false, roots)]) with { MainClasses = [new JvmMainClass($"demo.{id}", "")] };
        WorkspaceSnapshot snapshot = Of(One("outer", "."), One("far", "far", Java("far/src"), Java("near/src")), One("near", "near"));
        Assert.Equal("far", EditorWindow.SelectLaunch(snapshot, At("near/src/Any.java"))?.Module);
        Assert.Equal("near", EditorWindow.SelectLaunch(snapshot, At("near/notes/Any.java"))?.Module);
        string loose = Write("loose/Main.java");
        WorkspaceSnapshot twice = Of([.. new[] { "a", "b" }.Select(id => One(id, id) with { MainClasses = [new JvmMainClass("demo.Loose", loose)] })]);
        Assert.Null(EditorWindow.LaunchOfFile(twice, loose));
        // Nor of the one module that lists it: an import lists the mains of its sets' folders alone (WorkspaceImportTests.AMainInALinkedSourceFolderIsItsSets).
        Assert.Null(EditorWindow.LaunchOfFile(Of(twice.Modules[0]), loose));
    }

    /// <summary>A report that two modules match alike is neither's.</summary>
    [Fact]
    public void AReportOfTwoModulesAlikeIsOfNone()
    {
        TestSelector all = TestSelector.ForModule(JvmBuildSystem.Maven, "");
        string? Of(TestSelector selector, params (string, string)[] modules) => new TestInvocation(At("results"), root, selector, modules).ModuleForReportPath(At("app/target/surefire-reports/TEST-demo.xml"));
        Assert.Equal("app", Of(all, ("root", root), ("app", At("app"))));
        Assert.Null(Of(all, ("app", At("app")), ("twin", At("app"))));
        Assert.Equal("twin", Of(TestSelector.ForModule(JvmBuildSystem.Maven, "twin"), ("app", At("app")), ("twin", At("app"))));
        TestInvocation gradle = new(At("results"), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), [("app", At("app")), (":app", At("other")), ("lib", At("lib"))]);
        Assert.Null(gradle.ModuleForReportPath(Path.Combine(gradle.ReportDirectory, "app", "test", "TEST-demo.xml")));
        Assert.Equal("lib", gradle.ModuleForReportPath(Path.Combine(gradle.ReportDirectory, "lib", "test", "TEST-demo.xml")));
    }

    /// <summary>A rename of a method that both languages call looks through what the build compiles alone, inside the project; it stops as it is cancelled, says where it
    /// came to its bound, and refuses sources that changed.</summary>
    [Fact]
    public async Task ARenameInBothLanguagesIsOfTheSourcesTheBuildHas()
    {
        const string declared = "package demo;\nclass Tools {\n    static int sum() { return 1; }\n}\n", used = "fun total() = demo.Tools.sum()\n";
        string java = Write("src/demo/Tools.java", declared), kotlin = Write("kotlin/Use.kt", used), left = Write("kotlin/gen/Made.kt", used);
        string outside = TestFolders.Create("wayfarer-outside-");
        File.WriteAllText(Path.Combine(outside, "Out.kt"), used);
        ModelWindow.LinkFolder(At("kotlin/out"), outside);
        WorkspaceSnapshot snapshot = Of(HandModels.Module("app", root, [HandModels.Set("app", "main", false, Java("src"), new(At("kotlin"), JvmSourceKind.MainKotlin))], _ => new() { Release = 17, Excludes = ["gen/**"] }));
        int at = declared.IndexOf("sum", StringComparison.Ordinal);
        List<string> asked = [];
        Task<System.Text.Json.JsonElement> Definition(string file, Passenger.Text.TextPosition place)
        {
            asked.Add(file);
            return Task.FromResult(System.Text.Json.JsonSerializer.SerializeToElement(new { uri = new Uri(java).AbsoluteUri, range = new { start = new { line = 2, character = 15 }, end = new { line = 2, character = 18 } } }));
        }
        MixedMethodRename rename = new(snapshot, root, Cancel);
        Assert.Equal((true, false), (rename.Mixed, rename.Incomplete));
        Dictionary<string, List<Passenger.Text.TextEdit>> edits = new() { [java] = [new(at, 3, "add")] };
        Assert.Null(await rename.CoordinateAsync(edits, "add", Definition));
        Assert.Equal([kotlin], asked);
        Assert.Equal([kotlin, java], edits.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((used, null), (rename.TextOf(kotlin), rename.TextOf(left)));
        rename.Revalidate();
        File.WriteAllText(kotlin, "\n" + used);
        Assert.Throws<IOException>(rename.Revalidate);
        SourceScan.Bound.Value = 1;
        Assert.True(new MixedMethodRename(snapshot, root, Cancel).Incomplete);
        SourceScan.Bound.Value = null;
        Assert.ThrowsAny<OperationCanceledException>(() => new MixedMethodRename(snapshot, root, new CancellationToken(canceled: true)));
        Directory.Delete(At("kotlin/out"));
        TestFolders.Delete(outside);
    }

    /// <summary>A library's file is asked for before it is read, and a library is removed of the files that were read alone.</summary>
    [Fact]
    public void ALibraryIsReadAndRemovedOfTheFilesLetBeReadAlone()
    {
        static string Library(string name) => $"<component name=\"libraryTable\"><library name=\"{name}\"><CLASSES /></library></component>";
        string one = Write(".idea/libraries/a.xml", Library("tools")), other = Write(".idea/libraries/b.xml", Library("tools"));
        IdeaProjectLibrary read = Assert.Single(IdeaProjectWriter.Libraries(root, file => PathNames.Same(file, one)));
        Assert.Equal((one, "tools"), (read.File, read.Name));
        IdeaProjectWriter.RemoveLibrary([read], "tools", []);
        Assert.Equal((false, true), (File.Exists(one), File.Exists(other)));
    }

    /// <summary>The source of a test that ran is its module's and set's own, though others have a class of its name, and none where its module is gone.</summary>
    [Fact]
    public void TheSourceOfATestIsItsOwnModulesAndSets()
    {
        string tests = Write("app/test/demo/AppTest.java", Test("AppTest")), checks = Write("app/checks/demo/AppTest.java", "\n" + Test("AppTest")), lib = Write("lib/test/demo/AppTest.java", Test("AppTest"));
        WorkspaceSnapshot snapshot = Layout();
        (string, int)? Source(string? module, string? set, string method = "works") =>
            SourceScan.SourceOf(snapshot, root, new JunitCase("demo.AppTest", method, TestOutcome.Failed, null, Module: module) { SourceSet = set }, _ => null, Cancel);
        Assert.Equal((checks, 5), Source("app", "checks"));
        Assert.Equal((tests, 4), Source("app", "test"));
        Assert.Equal((lib, 4), Source("lib", "test"));
        Assert.Equal((lib, 3), Source("lib", "test", "gone"));
        Assert.Null(Source("old", "test"));
        Assert.NotNull(Source(null, null));
        Assert.NotNull(SourceScan.SourceOf(null, root, new JunitCase("demo.AppTest", "works", TestOutcome.Failed, null), _ => null, Cancel));
    }

    /// <summary>A package of a set of tests of another name than <c>test</c> is run by the set's own task.</summary>
    [Fact]
    public void APackageIsRunByTheTaskOfItsSet()
    {
        WorkspaceSnapshot layout = Layout();
        WorkspaceSnapshot snapshot = layout with { Modules = [.. layout.Modules.Select(module => module with { Tasks = ["test", "checks"] })] };
        TestSelector tests = TestSelector.ForPackage(JvmBuildSystem.Gradle, "app", "demo");
        Assert.Equal("test", JvmTarget.ForTests(snapshot, tests).Target?.Task);
        Assert.Equal("checks", JvmTarget.ForTests(snapshot, tests with { SourceSet = "checks" }).Target?.Task);
        Assert.Contains("no source set 'gone'", JvmTarget.ForTests(snapshot, tests with { SourceSet = "gone" }).WhyNot, StringComparison.Ordinal);
    }

    /// <summary>The project's level is the one all agree on; where a level is from is said only where the model knows it.</summary>
    [Fact]
    public void ALevelIsSaidWhereAllAgreeAndItsOriginWhereItIsKnown()
    {
        JvmModule One(string id, int? level) => HandModels.Module(id, At(id), [HandModels.Set(id, "main", false, Java(id + "/src"))], _ => level is null ? null : new() { Release = level }) with { CompileToolchain = HandModels.None };
        JvmModule parent = HandModels.Module("parent", root, []) with { CompileToolchain = new(null, 24, null) };
        Assert.Equal((17, null), (JvmProjectStructure.LanguageLevel(Of(parent, One("a", 17), One("b", 17))), JvmProjectStructure.MixedLevels(Of(parent, One("a", 17), One("b", 17)))));
        Assert.Equal((null, "17; unknown in c"), (JvmProjectStructure.LanguageLevel(Of(parent, One("a", 17), One("b", 17), One("c", null))), JvmProjectStructure.MixedLevels(Of(parent, One("a", 17), One("b", 17), One("c", null)))));
        WorkspaceSnapshot mixed = Of([.. Enumerable.Range(1, 7).Select(at => One("m" + at, 16 + at))]);
        Assert.Null(JvmProjectStructure.LanguageLevel(mixed));
        Assert.Equal("Mixed: m1 17, m2 18, m3 19, m4 20 and 3 more", JvmProjectStructure.MixedLevels(mixed));
        Assert.Equal((null, "Unknown", "Unknown"), (JvmProjectStructure.LanguageLevel(Of(One("c", null))), JvmProjectStructure.MixedLevels(Of(One("c", null))), JvmProjectStructure.LevelWords(One("c", null))));
        // One of a module's own is said to be unknown; its JDK's level is a compilation's only where the model says that it was given none.
        JvmModule Two(JvmCompilerSettings? test, JvmToolchain jdk) => HandModels.Module("t", At("t"), [HandModels.Set("t", "main", false, Java("t/src")), HandModels.Set("t", "test", true, Tests("t/test"))],
            set => set.IsTest ? test : new() { Release = 17 }) with { CompileToolchain = jdk };
        JvmToolchain jdk21 = new(null, 21, null);
        Assert.Equal("17; unknown in test", JvmProjectStructure.LevelWords(Two(null, jdk21)));
        Assert.Equal("17; unknown in t (test)", JvmProjectStructure.MixedLevels(Of(Two(null, jdk21))));
        Assert.Equal("Mixed: main 17 and test 21", JvmProjectStructure.LevelWords(Two(new(), jdk21)));
        JvmModule asJdk = HandModels.Module("j", At("j"), [HandModels.Set("j", "main", false, Java("j/src"))], _ => new()) with { CompileToolchain = HandModels.None };
        Assert.Equal(("As the JDK says", "21"), (JvmProjectStructure.LevelWords(asJdk), JvmProjectStructure.LevelWords(asJdk with { CompileToolchain = jdk21 })));
        // However long the build's names are, the words are not.
        string name = new('n', 5000);
        JvmSourceSet lost = HandModels.Set("l", "main", false, Java("l/src")) with { Unresolved = [new("compile", "org:lost:1", name)] };
        Assert.InRange(JvmProjectStructure.MixedLevels(Of([.. Enumerable.Range(1, 3).Select(at => One($"{name}{at}", 16 + at))]))!.Length, 40, 301);
        Assert.InRange(Assert.Single(JvmProjectStructure.Dependencies(HandModels.Module("l", At("l"), [lost]))).Unresolved!.Length, 40, 201);
        Assert.InRange(JvmFileOwners.Of(Of([.. Enumerable.Range(1, 3).Select(at => HandModels.Module($"{name}{at}", At("x" + at), [HandModels.Set($"{name}{at}", "main", false, Java("same"))]))]), At("same/A.java")).Others!.Length, 40, 401);
        Assert.Null(JvmProjectStructure.LevelOrigin(One("a", 17)));
        HostCompiler told = new() { Release = "17", Origins = new Dictionary<string, string> { ["release"] = "declared" } };
        JvmModule declared = HandModels.Module("d", At("d"), [HandModels.Set("d", "main", false, Java("d/src"))], _ => JvmCompilerSettings.From(told));
        Assert.Equal("Declared in the build file.", JvmProjectStructure.LevelOrigin(declared));
    }

    /// <summary>The outcome of a class that two modules have is each one's own; one whose module was not told counts for each.</summary>
    [AvaloniaFact]
    public async Task AnOutcomeIsOfTheModuleAndSetItRanIn()
    {
        ProjectSession session = new(root, new BuildToolWindow(), new TestToolWindow(), new DebugToolWindow());
        await using (session)
        {
            JunitCase Ran(string? module, string? set, TestOutcome outcome) => new("demo.AppTest", "works", outcome, null, Module: module) { SourceSet = set };
            session.RecordTestCases([Ran("app", "test", TestOutcome.Failed), Ran("app", "checks", TestOutcome.Skipped), Ran("lib", "test", TestOutcome.Passed)]);
            Assert.Equal(TestOutcome.Failed, session.TestOutcomeFor("demo.AppTest", "works", "app", "test"));
            Assert.Equal(TestOutcome.Skipped, session.TestOutcomeForClass("demo.AppTest", "app", "checks"));
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeFor("demo.AppTest", "works", "lib", "test"));
            Assert.Null(session.TestOutcomeFor("demo.AppTest", "works", "web", "test"));
            // What ran in a set that is gone marks no other's.
            session.RecordTestCases([new JunitCase("demo.GoneTest", "works", TestOutcome.Failed, null, Module: "app") { SourceSet = "gone" }]);
            Assert.Null(session.TestOutcomeFor("demo.GoneTest", "works", "app", "test"));
            session.RecordTestCases([Ran(null, null, TestOutcome.Passed)]);
            Assert.Equal(TestOutcome.Passed, session.TestOutcomeFor("demo.AppTest", "works", "app", "test"));
        }
    }

    /// <summary>A class that two sets of a module have is a row for each in the Tests window, and two modules of one name are two.</summary>
    [AvaloniaFact]
    public void TheTestsWindowKeepsSetsAndModulesApart()
    {
        TestToolWindow tests = new();
        JunitCase Ran(string module, string set) => new("demo.AppTest", "works", TestOutcome.Failed, null, Module: module) { SourceSet = set };
        tests.Show(new TestRunResult(Guid.NewGuid(), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [Ran("apps:core", "test"), Ran("apps:core", "checks"), Ran("libs:core", "test")], false));
        Assert.Equal(["apps:core: demo.AppTest (test), demo.AppTest (checks)", "libs:core: demo.AppTest"], tests.Roots.Select(module => $"{module.Name}: {string.Join(", ", module.Children.Select(one => one.Name))}"));
    }

    /// <summary>The marks of an older model, made slower, never take the place of a newer one's.</summary>
    [AvaloniaFact]
    public async Task TheExplorersOlderMarksNeverReplaceNewerOnes()
    {
        Directory.CreateDirectory(At("app/src"));
        ExplorerView view = new();
        view.Load(root, null);
        WorkspaceSnapshot older = Of(HandModels.Module("older", At("app"), [HandModels.Set("older", "main", false, Java("app/src"))])), newer = Of(HandModels.Module("newer", At("app"), []));
        Task first = view.UpdateAsync(older), second = view.UpdateAsync(newer);
        await Wait.ForTaskAsync(Task.WhenAll(first, second), TimeSpan.FromSeconds(30));
        Assert.Equal("newer", view.Tree.Reveal(At("app"))!.Detail);
        Assert.Equal(JvmFolder.None, view.Tree.Reveal(At("app/src"))!.JvmFolder);
        Task last = view.UpdateAsync(older);
        view.Unload();
        await Wait.ForTaskAsync(last, TimeSpan.FromSeconds(30));
        Assert.Null(view.Tree.Root);
    }

    /// <summary>A filter is of the marks there are: one answered, or on its way, as the model's marks come is asked again of them: what the build
    /// writes is among its files where it is no more known to be that, and is not once it is.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFilterIsAskedAgainOfNewMarks(bool answered)
    {
        Write("app/src/App.java");
        Write("app/build/App.class");
        ExplorerView view = new();
        Avalonia.Controls.Window host = new() { Content = view, Width = 400, Height = 600 };
        host.Show();
        try
        {
            string[] Files() => [.. view.Tree.Rows.Where(row => row.IsFile).Select(row => row.Name)];
            WorkspaceSnapshot built = Of(HandModels.Module("app", At("app"), [HandModels.Set("app", "main", false, Java("app/src"))]));
            view.Load(root, built);
            view.FilterText = "App";
            Task first = view.FilterNowAsync();
            if (answered)
            {
                await first;
                Assert.Equal(["App.java"], Files());
            }
            await view.UpdateAsync(null);
            await first;
            await Wait.UntilAsync(() => view.Tree.IsFiltered && Files().Length == 2, "the filter to be asked again", cancel: Cancel);
            Assert.Equal(["App.class", "App.java"], Files().Order(StringComparer.Ordinal));
            await view.UpdateAsync(built);
            await Wait.UntilAsync(() => view.Tree.IsFiltered && Files() is ["App.java"], "the filter to be asked again", cancel: Cancel);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["App.java"], Files());
        }
        finally
        {
            host.Close();
        }
    }

    /// <summary>Of two modules of one id a result is neither's: no mark is coloured by it, and an agent is told it by itself.</summary>
    [AvaloniaFact]
    public async Task AResultOfOneOfTwoModulesOfAnIdMarksNeither()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(at => [.. new[] { "one:app", "two:app", "lib" }.Select(id => HandModels.Module(id, Path.Combine(at, id.Replace(':', '-')),
            [HandModels.Set(id, "test", true, new JvmSourceRoot(Path.Combine(at, id.Replace(':', '-'), "test"), JvmSourceKind.TestJava))]) with { Id = id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..] })], unattended: true);
        JunitCase Ran(string module) => new("demo.AppTest", "works", TestOutcome.Failed, "no", Module: module) { SourceSet = "test" };
        JunitCase[] ran = [Ran("app"), Ran("lib")];
        on.Window.Session!.RecordTestCases(ran);
        foreach ((string folder, TestOutcome? outcome) in new (string, TestOutcome?)[] { ("one-app", null), ("two-app", null), ("lib", TestOutcome.Failed) })
        {
            on.Show(on.Write(folder + "/test/demo/AppTest.java", Test("AppTest")));
            Assert.Equal((folder, outcome), (folder, on.Window.OutcomeOfRunMark(on.Window.RunMarks.Marks.First(mark => mark.Kind == RunMarkKind.TestMethod))));
        }
        on.Window.TestsTool.Show(new TestRunResult(Guid.NewGuid(), on.Root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, ran, false));
        await using ModelContextProtocol.Client.McpClient agent = await McpWindowTests.ConnectAsync(on.Window);
        string told = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, WayfarerWanderer.App.Mcp.McpTools.TestsList, []));
        System.Text.Json.JsonElement rows = System.Text.Json.JsonDocument.Parse(told).RootElement;
        rows = rows.ValueKind == System.Text.Json.JsonValueKind.Array ? rows : rows.EnumerateObject().First(one => one.Value.ValueKind == System.Text.Json.JsonValueKind.Array).Value;
        Assert.Equal(["app:test failed", "app:test notRun", "app:test notRun", "lib:test failed"], rows.EnumerateArray().Select(row => $"{row.GetProperty("module").GetString()} {row.GetProperty("state").GetString()}").Order(StringComparer.Ordinal));
    }

    /// <summary>What an Explorer row runs is read off the window's thread as it is run: a folder of a set of tests is that set's, a folder of main sources its first
    /// main; what was read of a model that is another by then is not run.</summary>
    [AvaloniaFact]
    public async Task AnExplorerRowRunsWhatItsFilesSayInTheModelThereIs()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(at => [HandModels.Module("app", Path.Combine(at, "app"),
            [HandModels.Set("app", "main", false, new JvmSourceRoot(Path.Combine(at, "app", "src"), JvmSourceKind.MainJava)), HandModels.Set("app", "checks", true, new JvmSourceRoot(Path.Combine(at, "app", "checks"), JvmSourceKind.TestJava))])],
            files: at =>
            {
                foreach ((string file, string text) in new[] { ("app/src/demo/App.java", "package demo;\nclass App {\n    public static void main(String[] args) { }\n}\n"), ("app/checks/demo/DeepTest.java", Test("DeepTest")) })
                {
                    string full = Path.Combine(at, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, text);
                }
            });
        EditorWindow window = on.Window;
        void Choose(string relative)
        {
            window.Explorer.RowList.SelectedItem = window.Explorer.Tree.Reveal(Path.Combine(on.Root, relative.Replace('/', Path.DirectorySeparatorChar)));
            window.Explorer.FocusRows();
            Dispatcher.UIThread.RunJobs();
        }
        Choose("app/checks/demo");
        Assert.Equal(("app", "checks", "demo"), (await window.ResolveCaretTargetAsync(Cancel))?.Selector is { } tests ? (tests.Module, tests.SourceSet, tests.PackageName) : default);
        Choose("app/checks/demo/DeepTest.java");
        Assert.Equal(("checks", "demo.DeepTest"), (await window.ResolveCaretTargetAsync(Cancel))?.Selector is { } test ? (test.SourceSet, test.ClassName) : default);
        Choose("app/src");
        // Its title is asked again and again: it reads nothing itself, and says what was read once it was.
        Assert.Null(window.ResolveCaretTarget()?.Label);
        await Wait.UntilAsync(() => window.ResolveCaretTarget()?.Label == "App.main()", "the row's files to be read", cancel: Cancel);
        Assert.Equal(("demo.App", "main"), await window.ResolveCaretTargetAsync(Cancel) is { } main ? (main.MainClass, main.SourceSet) : default);

        on.Hold();
        await on.ReadAgainAsync(ModelWindow.Another);
        Choose("app/src");
        Task<TestCaretTarget?> asked = window.ResolveCaretTargetAsync(Cancel);
        Assert.False(asked.IsCompleted);
        Task again = on.ReadAgainAsync(had => had with { Modules = [HandModels.Module("other", had.Modules[0].Root, had.Modules[0].SourceSets.Count > 0 ? [HandModels.Set("other", "main", false)] : [])] });
        await again;
        await on.AnsweredAsync();
        Assert.Contains("The project changed while src was looked at", (await asked)?.WhyNot, StringComparison.Ordinal);
    }

    /// <summary>A result's source is looked for off the window's thread; it is not shown of a model that is another by then.</summary>
    [AvaloniaFact]
    public async Task AResultsSourceIsOfTheModelThereIs()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(at => [HandModels.Module("app", at, [HandModels.Set("app", "checks", true, new JvmSourceRoot(Path.Combine(at, "checks"), JvmSourceKind.TestJava))])]);
        string file = on.Write("checks/demo/DeepTest.java", Test("DeepTest"));
        JunitCase ran = new("demo.DeepTest", "works", TestOutcome.Passed, null, Module: "app") { SourceSet = "checks" };
        Assert.Equal((file, 4), await on.Window.ResolveTestCaseSourceAsync(ran, Cancel));
        on.Write("checks/demo/DeepTest.java", "\n" + Test("DeepTest"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal((file, 5), await on.Window.ResolveTestCaseSourceAsync(ran, Cancel));
        on.Hold();
        await on.ReadAgainAsync(ModelWindow.Another);
        Task<(string, int)?> asked = on.Window.ResolveTestCaseSourceAsync(ran, Cancel);
        await on.ReadAgainAsync(ModelWindow.Another);
        await on.AnsweredAsync();
        Assert.Null(await asked);
    }
}
