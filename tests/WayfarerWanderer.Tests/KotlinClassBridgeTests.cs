using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>On Maven, Java sees Kotlin declarations only through the class folders the bridge attaches to JDT LS.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinClassBridgeTests
{
    public static bool RunLanguageAcceptance => Environment.GetEnvironmentVariable("WAYFARER_LANGUAGE_ACCEPTANCE") == "1";

    private static readonly JvmToolchain NoJdk = new(null, null, null);

    private static JvmModule Module(string id, string root, params JvmSourceKind[] kinds) =>
        new(id, id, root, [.. kinds.Select(kind => new JvmSourceRoot(
            Path.Combine(root, "src", "main", kind == JvmSourceKind.MainKotlin ? "kotlin" : "java"), kind))],
            new JvmClasspath([], [], []), NoJdk, NoJdk, NoJdk, [], []) { Key = TestKeys.Module(id) };

    /// <summary>Gradle's Kotlin plugin names a Kotlin folder in each module it is applied to, and compiles a Kotlin file that
    /// lies among the Java ones: only modules with such a file are compiled, each by its own task.</summary>
    [Fact]
    public void GradleCompilesOnlyTheModulesThatHoldKotlinFiles()
    {
        string root = TestFolders.Create("wayfarer-kotlin-modules-");
        try
        {
            JvmModule gui = Module("gui", Path.Combine(root, "gui"), JvmSourceKind.MainJava, JvmSourceKind.MainKotlin);
            JvmModule nested = Module("plugins:script", Path.Combine(root, "plugins", "script"), JvmSourceKind.MainJava, JvmSourceKind.MainKotlin);
            JvmModule empty = Module("empty", Path.Combine(root, "empty"), JvmSourceKind.MainJava, JvmSourceKind.MainKotlin);
            JvmModule plain = Module("plain", Path.Combine(root, "plain"), JvmSourceKind.MainJava);
            foreach (string file in new[] { "gui/src/main/java/a/Action.kt", "plugins/script/src/main/kotlin/a/Script.kt", "empty/src/main/java/a/Only.java" })
            {
                string path = Path.Combine(root, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, string.Empty);
            }
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", NoJdk, [gui, nested, empty, plain]);

            Assert.True(LanguageClassBridge.Applies(snapshot));
            LanguageClassBridge.Part[] parts = LanguageClassBridge.Parts(snapshot);
            Assert.Equal([gui, nested], parts.Select(part => part.Module));
            JvmBuildRequest request = LanguageClassBridge.CompileRequest(snapshot, parts)!;
            Assert.Equal((".", ":gui:compileKotlin"), (request.Module, request.Task));
            Assert.Equal([":plugins:script:compileKotlin", "--continue"], request.AdditionalArguments);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    /// <summary>What a class was compiled of, as the class itself says.</summary>
    [Fact]
    public async Task AClassSaysWhichLanguageItIsOf()
    {
        string folder = TestFolders.Create("wayfarer-class-source-");
        string source = Path.Combine(folder, "Shape.java");
        // With constants of two places, and attributes before the one that is looked for.
        await File.WriteAllTextAsync(source, "@Deprecated public class Shape<T> { static final long A = 1L << 40; static final double B = 1.5; T of(T t) { return t; } }", TestContext.Current.CancellationToken);
        async Task<byte[]> Compile(params string[] options)
        {
            string home = JdkEnvironment.Current.FindTooling().Home;
            ProcessResult ran = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"), [.. options, "-d", folder, source], folder));
            Assert.Equal(0, ran.ExitCode);
            return await File.ReadAllBytesAsync(Path.Combine(folder, "Shape.class"), TestContext.Current.CancellationToken);
        }
        byte[] java = await Compile();
        Assert.Equal("Shape.java", ClassFiles.SourceFile(java));
        Assert.False(LanguageClassBridge.IsOther(java));
        byte[] scala = System.Text.Encoding.Latin1.GetBytes(System.Text.Encoding.Latin1.GetString(java).Replace("Shape.java", "Shap.scala", StringComparison.Ordinal));
        Assert.Equal("Shap.scala", ClassFiles.SourceFile(scala));
        Assert.True(LanguageClassBridge.IsOther(scala));
        Assert.Null(ClassFiles.SourceFile(await Compile("-g:none")));
        Assert.Null(ClassFiles.SourceFile(java.AsSpan(0, java.Length / 2)));
        Assert.Null(ClassFiles.SourceFile("no class"u8));
    }

    /// <summary>The cached copies of classes are by place, so the same sets in another order, of one id each, are another cache: no set takes
    /// a folder of classes another set's place held.</summary>
    [Fact]
    public void SetsOfOneIdInAnotherOrderAreAnotherCache()
    {
        JvmToolchain jdk = new(null, 21, null);
        JvmBuildKey Build(string root) => new(new JvmOwnerKey(JvmBuildSystem.Gradle, Path.GetFullPath("work"), "settings.gradle"), Path.GetFullPath(root));
        LanguageClassBridge.Part Part(string root)
        {
            JvmModuleKey key = new(Build(root), ":");
            JvmSourceSet set = new("x:main", "main", false, [], [], [], []) { Key = new(key, "main") };
            return new(new JvmModule("x", "x", Path.GetFullPath(root), [], new JvmClasspath([], [], []), jdk, jdk, jdk, [], []) { Key = key, SourceSets = [set] }, set);
        }
        LanguageClassBridge.Part one = Part("one"), two = Part("two");
        WorkspaceSnapshot snapshot = new(1, Path.GetFullPath("work"), JvmBuildSystem.Gradle, Path.GetFullPath("work/settings.gradle"), jdk, [one.Module, two.Module]);
        string Print(params LanguageClassBridge.Part[] parts) => LanguageClassBridge.ComputeInputFingerprint(snapshot, parts, TestContext.Current.CancellationToken).Fingerprint;
        Assert.Equal(Print(one, two), Print(one, two));
        Assert.NotEqual(Print(one, two), Print(two, one));
    }

    /// <summary>Java sees Groovy's classes as it does Kotlin's, of its own source set and of others it uses; a module that does
    /// not compile keeps back its own alone, and says so.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task JavaSeesGroovysClassesThoughAnotherModuleFails()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle");
        foreach (string module in new[] { "library", "app", "service" }) Directory.Delete(Path.Combine(root, module), recursive: true);
        string Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            return full;
        }
        Write("settings.gradle.kts", "include(\"good\", \"bad\", \"uses\")\n");
        const string Groovy = "plugins { id 'groovy'; id 'java-library' }\ndependencies { implementation localGroovy() }\n";
        // Java after Groovy, so that a module's Java may use its own.
        Write("good/build.gradle", Groovy + "tasks.named('compileGroovy') { classpath = sourceSets.main.compileClasspath }\ntasks.named('compileJava') { classpath += files(sourceSets.main.groovy.classesDirectory) }\n");
        Write("good/src/main/groovy/good/Good.groovy", "package good\n\nclass Good { String hello() { 'hi' } }\n");
        string own = Write("good/src/main/java/good/Own.java", "package good;\n\nclass Own {\n    String s = new Good().hello();\n    int wrong = \"\";\n}\n");
        Write("bad/build.gradle", Groovy);
        Write("bad/src/main/groovy/bad/Bad.groovy", "package bad\n\nclass Bad { !! }\n");
        Write("uses/build.gradle", "plugins { id 'java' }\ndependencies { implementation project(':good'); implementation project(':bad') }\n");
        string uses = Write("uses/src/main/java/uses/Uses.java", "package uses;\n\nclass Uses {\n    String s = new good.Good().hello();\n    bad.Bad bad;\n}\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.Equal((string[])[":bad:compileGroovy", ":good:compileGroovy"], LanguageClassBridge.Parts(snapshot).SelectMany(part => part.Set.Languages).Select(language => language.Task!).Order(StringComparer.Ordinal));
            using LanguageClassBridge bridge = new();
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.Null(java.BundleProblem);
            InvalidOperationException failed = await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RefreshAsync(java, snapshot, cancel: cancel));
            Assert.Contains("the wrapper build failed", failed.Message, StringComparison.Ordinal);
            await Wait.UntilAsync(() => Errors(java, own) is [var only] && only.Contains("cannot convert", StringComparison.Ordinal)
                    && Errors(java, uses) is [var one] && one.Contains("bad", StringComparison.Ordinal),
                "only the failed module's class to be missing", () => string.Join("\n", Errors(java, own).Concat(Errors(java, uses))), TimeSpan.FromMinutes(2), cancel: cancel);

            Write("bad/src/main/groovy/bad/Bad.groovy", "package bad\n\nclass Bad { }\n");
            Assert.Equal(2, (await bridge.RefreshAsync(java, snapshot, cancel: cancel)).Count);
            await Wait.UntilAsync(() => Errors(java, uses).Length == 0, "the module put right to be seen", () => string.Join("\n", Errors(java, uses)), TimeSpan.FromMinutes(1), cancel: cancel);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>A Gradle project never built has no Kotlin output for Buildship to name: Java resolves its Kotlin, a file
    /// among the Java sources too, once the bridge has compiled it.</summary>
    [Fact(SkipUnless = nameof(RunLanguageAcceptance), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Gradle wrapper and the Java server.")]
    public async Task JavaResolvesKotlinInAGradleProjectNeverBuilt()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer kotlin gradle ");
        try
        {
            JvmFixtures.Copy("gradle", root);
            string folder = Path.Combine(root, "app/src/main/java/example");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "Beside.kt"), "package example\n\nclass Beside { fun hello() = \"hi\" }\n", cancel);
            string caller = Path.Combine(folder, "Caller.java");
            await File.WriteAllTextAsync(caller, "package example;\n\nfinal class Caller {\n    String call() { return new Beside().hello(); }\n}\n", cancel);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);

            using var bridge = new LanguageClassBridge();
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.Null(java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);
            await Wait.UntilAsync(() => Errors(java, caller).Length > 0, "Java to miss the Kotlin class before it is compiled", limit: TimeSpan.FromMinutes(2), cancel: cancel);

            IReadOnlyList<string> attached = await bridge.RefreshAsync(java, snapshot, cancel: cancel);
            Assert.Equal([Path.GetFullPath(Path.Combine(root, "app"))], attached);
            await Wait.UntilAsync(() => Errors(java, caller).Length == 0, "Java to resolve the Kotlin class", limit: TimeSpan.FromMinutes(2), cancel: cancel);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>Java resolves the classes of a project a module only compiles against, after the model is reloaded too.</summary>
    [Fact(SkipUnless = nameof(RunLanguageAcceptance), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Gradle wrapper and the Java server.")]
    public async Task JavaResolvesAGradleProjectThatIsOnlyCompiledAgainst()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer gradle compile only ");
        try
        {
            JvmFixtures.Copy("gradle", root);
            await File.AppendAllTextAsync(Path.Combine(root, "settings.gradle.kts"), "\ninclude(\"addon\")\n", cancel);
            string folder = Path.Combine(root, "addon/src/main/java/addon");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(root, "addon/build.gradle.kts"),
                "plugins { `java-library` }\ndependencies { compileOnly(project(\":library\")) }\n", cancel);
            string user = Path.Combine(folder, "Addon.java");
            await File.WriteAllTextAsync(user, "package addon;\n\nfinal class Addon {\n    example.Greeting greeting;\n    int wrong = \"\";\n}\n", cancel);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);

            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.Null(java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);
            // The deliberate error shows the file was compiled; Greeting is not among them.
            await OnlyTheTypeErrorAsync();
            await java.ReloadModelAsync(snapshot with { Generation = 2 }, cancel);
            await OnlyTheTypeErrorAsync();

            async Task OnlyTheTypeErrorAsync() =>
                await Wait.UntilAsync(() => Errors(java, user) is [var only] && only.Contains("cannot convert from String to int", StringComparison.Ordinal),
                    "Java to resolve the project only compiled against", () => string.Join("; ", Errors(java, user)), TimeSpan.FromMinutes(2), cancel: cancel);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>Tests that use another module's test output see its test classes with no build of them, and main code still
    /// does not.</summary>
    [Fact(SkipUnless = nameof(RunLanguageAcceptance), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Gradle wrapper and the Java server.")]
    public async Task JavaResolvesAnotherGradleModulesTestsFromTheTestsThatUseThem()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer gradle test output ");
        try
        {
            JvmFixtures.Copy("gradle", root);
            await File.AppendAllTextAsync(Path.Combine(root, "settings.gradle.kts"), "\ninclude(\"core\", \"gui\")\n", cancel);
            async Task<string> WriteAsync(string file, string text)
            {
                string path = Path.Combine(root, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text, cancel);
                return path;
            }
            await WriteAsync("core/build.gradle.kts", "plugins { `java-library` }\n");
            await WriteAsync("core/src/main/java/core/Core.java", "package core;\n\npublic class Core {\n}\n");
            await WriteAsync("core/src/test/java/core/CoreTestBase.java", "package core;\n\npublic class CoreTestBase {\n    protected Core core;\n}\n");
            await WriteAsync("gui/build.gradle.kts", "plugins { `java-library` }\nevaluationDependsOn(\":core\")\ndependencies {\n    implementation(project(\":core\"))\n"
                + "    testImplementation(rootProject.project(\":core\").extensions.getByType<SourceSetContainer>()[\"test\"].output)\n}\n");
            string main = await WriteAsync("gui/src/main/java/gui/Gui.java", "package gui;\n\nclass Gui {\n    core.Core fine;\n    core.CoreTestBase wrong;\n}\n");
            string test = await WriteAsync("gui/src/test/java/gui/GuiTest.java",
                "package gui;\n\nclass GuiTest extends core.CoreTestBase {\n    core.Core same = core;\n    int wrong = \"\";\n}\n");
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);

            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.Null(java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);
            await Wait.UntilAsync(() => Errors(java, test) is [var only] && only.Contains("cannot convert from String to int", StringComparison.Ordinal),
                "Java to resolve the other module's test class", () => string.Join("; ", Errors(java, test)), TimeSpan.FromMinutes(2), cancel: cancel);
            await Wait.UntilAsync(() => Errors(java, main) is [var only] && only.Contains("CoreTestBase", StringComparison.Ordinal),
                "main code to see the module and not its tests", () => string.Join("; ", Errors(java, main)), TimeSpan.FromMinutes(2), cancel: cancel);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    internal static string[] Errors(JvmLanguageClient java, string path) =>
        java.Diagnostics.TryGetValue(PathNames.Canonical(path), out IReadOnlyList<JvmDiagnostic>? problems)
            ? [.. problems.Where(problem => problem.Severity == JvmDiagnosticSeverity.Error).Select(problem => problem.Message)] : [];

    [Fact(SkipUnless = nameof(RunLanguageAcceptance), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Maven wrapper and the Java server.")]
    public async Task JavaCompletesKotlinDeclarationsAndSeesTheirChangesAfterRefresh()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer kotlin bridge ");
        try
        {
            JvmFixtures.Copy("maven", root);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.True(LanguageClassBridge.Applies(snapshot));
            string service = Path.Combine(root, "service/src/main/java/example/Service.java");
            string greeting = Path.Combine(root, "library/src/main/kotlin/example/Greeting.kt");

            string cache = TestFolders.Create("wayfarer-kotlin-cache-");
            using var bridge = new LanguageClassBridge(cacheRoot: cache);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.Null(java.BundleProblem);
            IReadOnlyList<string> attached = await bridge.RefreshAsync(java, snapshot, cancel: cancel);
            Assert.Equal([Path.GetFullPath(Path.Combine(root, "library"))], attached);

            // GreetingKt.message is declared only in Kotlin; Service.java calls it.
            await JvmMeasurementTests.CompleteAsync(java, "java", service, 17, 26, "message", cancel);

            // A new Kotlin function reaches Java after the next refresh, as it does after a save.
            await File.AppendAllTextAsync(greeting, "\nfun farewell(name: String) = \"Bye \" + name\n", cancel);
            await bridge.RefreshAsync(java, snapshot, cancel: cancel);
            var request = new { textDocument = new { uri = new Uri(service).AbsoluteUri }, position = new { line = 17, character = 26 } };
            var clock = Stopwatch.StartNew();
            while (!JvmMeasurementTests.Labels(await java.RequestAsync("textDocument/completion", request, cancel))
                .Any(label => label.StartsWith("farewell", StringComparison.Ordinal)))
            {
                Assert.True(clock.Elapsed < TimeSpan.FromMinutes(2), "Java never completed the new Kotlin function 'farewell'.");
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "between asks of the language server", cancel);
            }

            // Classes the server could not be given leave it those it had, until the next it takes.
            string[] Kept() => [.. Directory.EnumerateDirectories(Path.Combine(cache, "kotlin-classes")).Select(path => Path.GetFileName(path))];
            string had = Assert.Single(Kept());
            string blocked = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(java.ServerLogPath!)))!, "wayfarer-model.json.tmp");
            Directory.CreateDirectory(blocked);
            Assert.Empty(await bridge.RefreshAsync(java, snapshot, cancel: cancel, forceCompile: true));
            Assert.Contains(java.JavaImportProblems, found => found.ModuleRoot is null);
            Assert.Contains(had, Kept());
            Directory.Delete(blocked);
            Assert.Single(await bridge.RefreshAsync(java, snapshot, cancel: cancel, forceCompile: true));
            Assert.Empty(java.JavaImportProblems);
            Assert.DoesNotContain(had, Kept());
            Assert.Single(Kept());

            // Eclipse metadata stays out of the user's tree; JDT LS keeps it in its own data folder.
            string[] metadata = [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path) is ".classpath" or ".project" or ".settings" or ".factorypath")];
            Assert.Empty(metadata);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }
}
