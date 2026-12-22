using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Java server's projects as Wayfarer makes them of its own import: what each source set sees, and that nothing
/// the server writes reaches the user's tree.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JavaModelTests
{
    private const string NoServer = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).";

    /// <summary>A project on disk and the snapshot an import of it would give, made by hand: no build tool runs.</summary>
    private sealed class Made : IAsyncDisposable
    {
        public static readonly JvmToolchain Jdk = new(JdkEnvironment.Current.FindTooling().Home, 21, null);

        public string Root { get; } = TestFolders.Create("wayfarer java model ");

        public List<JvmModule> Modules { get; } = [];

        public string State { get; } = TestFolders.Create("wayfarer-java-state-");

        public string Write(string path, string text)
        {
            string full = Path.GetFullPath(Path.Combine(Root, path));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            return full;
        }

        /// <summary>A module of Maven's layout; its sets' classpaths name other sets (<c>core:main</c>) or files, those only
        /// run with after a <c>~</c>.</summary>
        public void Module(string name, string[] main, string[]? test = null, JvmCompilerSettings? compiler = null, JvmCompilerSettings? testCompiler = null)
        {
            string at = Path.Combine(Root, name);
            JvmSourceSet Set(string set, string[] uses, JvmCompilerSettings? settings)
            {
                bool isTest = set == "test";
                // A set is named by its id and its key, as an import names it.
                JvmClasspathEntry Entry(string use) => use.Contains(':') && !Path.IsPathRooted(use) ? new(Output(use), null, use) { Target = TestKeys.Set(use) } : new(use, null, null);
                return new JvmSourceSet($"{name}:{set}", set, isTest, [new(Path.Combine(at, "src", set, "java"), isTest ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)],
                    [Output($"{name}:{set}")], [.. uses.Where(use => use[0] != '~').Select(Entry)], [.. uses.Select(use => Entry(use.TrimStart('~')))])
                { Key = TestKeys.Set($"{name}:{set}"), Compiler = settings ?? new JvmCompilerSettings { Release = 17 } };
            }
            JvmSourceSet[] sets = [Set("main", main, compiler), Set("test", test ?? [], testCompiler)];
            Modules.RemoveAll(module => module.Id == name);
            Modules.Add(new JvmModule(name, name, at, [.. sets.SelectMany(set => set.Roots)], new JvmClasspath([], [], []), Jdk, Jdk, Jdk, [], []) { Key = TestKeys.Module(name), SourceSets = sets });
        }

        private string Output(string set) => Path.Combine(Root, set.Split(':')[0], "target", set.EndsWith(":test", StringComparison.Ordinal) ? "test-classes" : "classes");

        public WorkspaceSnapshot Snapshot(long generation = 1) =>
            new(generation, Root, JvmBuildSystem.Maven, Path.Combine(Root, "pom.xml"), Jdk, [.. Modules]);

        public async Task<JvmLanguageClient> StartAsync(string? state = null)
        {
            WorkspaceTrust.Trust(Root);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            JvmLanguageClient client = await JvmLanguageClient.StartAsync(Root, "java", TestContext.Current.CancellationToken, Snapshot(), state ?? State);
            TestContext.Current.TestOutputHelper?.WriteLine($"JDT LS startup {(long)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds} ms");
            return client;
        }

        public Dictionary<string, string> Files() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(Root, path), path => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));

        public ValueTask DisposeAsync()
        {
            WorkspaceTrust.TakeBack(Root);
            TestFolders.Delete(Root);
            TestFolders.Delete(State);
            return ValueTask.CompletedTask;
        }
    }

    private static string[] Errors(JvmLanguageClient java) => [.. java.Diagnostics.SelectMany(file => file.Value)
        .Where(problem => problem.Severity == JvmDiagnosticSeverity.Error).Select(problem => $"{Path.GetFileName(problem.Path)}: {problem.Message}").Order(StringComparer.Ordinal)];

    /// <summary>Waits for exactly these errors, each by its start, to be every one the server has.</summary>
    private static Task Has(JvmLanguageClient java, params string[] errors) =>
        Wait.UntilAsync(() => Errors(java) is var now && now.Length == errors.Length && errors.Order(StringComparer.Ordinal).Zip(now).All(pair => pair.Second.StartsWith(pair.First, StringComparison.Ordinal)),
            "the errors to be " + string.Join(" | ", errors), () => string.Join("\n", Errors(java).Concat(java.JavaImportProblems.Select(problem => problem.Details))), TimeSpan.FromMinutes(2));

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task EachSourceSetSeesWhatItsBuildGivesItAndTheTreeIsLeftAlone()
    {
        await using Made made = new();
        // A checkout that has Eclipse's own files: the server would take them for its own, and write over them.
        made.Write("core/.project", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<projectDescription><name>theirs</name><buildSpec><buildCommand><name>org.eclipse.jdt.core.javabuilder</name></buildCommand></buildSpec><natures><nature>org.eclipse.jdt.core.javanature</nature></natures></projectDescription>\n");
        made.Write("core/.classpath", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<classpath><classpathentry kind=\"src\" path=\"src/main/java\"/><classpathentry kind=\"output\" path=\"target/classes\"/></classpath>\n");
        made.Write("core/.settings/org.eclipse.jdt.core.prefs", "theirs=1\n");
        made.Write("core/target/classes/core/Api.class", "the build's");
        string api = made.Write("core/src/main/java/core/Api.java", "package core;\n\npublic class Api {\n    public static String hi() { return \"hi\"; }\n}\n");
        // Two modules whose tests use each other: no cycle between source sets, though there is one between modules.
        made.Write("core/src/test/java/core/CoreFixture.java", "package core;\n\npublic class CoreFixture {\n    public static int n = gui.App.run().length();\n}\n");
        string app = made.Write("gui/src/main/java/gui/App.java", "package gui;\n\npublic class App {\n    public static String run() { return core.Api.hi(); }\n}\n");
        string test = made.Write("gui/src/test/java/gui/AppTest.java", "package gui;\n\nclass AppTest {\n    int n = core.CoreFixture.n;\n    String s = App.run();\n}\n");
        made.Write("gui/src/main/java/gui/SeesTests.java", "package gui;\n\nclass SeesTests {\n    int n = core.CoreFixture.n;\n}\n");
        // Only run with: closed to code, and there for the compiler where a class it may use extends it.
        made.Write("hidden/src/main/java/hidden/Thing.java", "package hidden;\n\npublic class Thing { }\n");
        made.Write("middle/src/main/java/middle/Mid.java", "package middle;\n\npublic class Mid extends hidden.Thing { }\n");
        made.Write("gui/src/main/java/gui/Indirect.java", "package gui;\n\nclass Indirect {\n    String s = new middle.Mid().toString();\n}\n");
        made.Write("gui/src/main/java/gui/Direct.java", "package gui;\n\nclass Direct {\n    hidden.Thing t;\n}\n");
        made.Module("core", [], ["core:main", "gui:main"]);
        made.Module("hidden", []);
        made.Module("middle", ["hidden:main"]);
        made.Module("gui", ["core:main", "middle:main", "~hidden:main"], ["gui:main", "core:main", "core:test"]);
        Dictionary<string, string> before = made.Files();
        string[] expected = ["Direct.java: Access restriction: The type 'Thing'", "SeesTests.java: core.CoreFixture cannot be resolved"];

        await using (JvmLanguageClient java = await made.StartAsync())
        {
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            Assert.Empty(java.JavaImportProblems);
            // hidden and middle have no tests on disk, and so no project for them.
            Assert.Equal(["core.main", "core.test", "gui.main", "gui.test", "hidden.main", "middle.main"], java.ModelApplied!.Projects.Select(project => project.Name).Order(StringComparer.Ordinal));
            Assert.Equal(6, java.ModelApplied.Created);
            await Has(java, expected);

            IReadOnlyList<JvmLocation> uses = await java.ReferencesAsync(api, 3, 26, includeDeclaration: false, TestContext.Current.CancellationToken);
            Assert.Equal(app, Assert.Single(uses).LocalPath, PathNames.Comparer);
            IReadOnlyList<JvmLocation> declared = await java.DefinitionLocationsAsync(test, 3, 20, TestContext.Current.CancellationToken);
            Assert.EndsWith("CoreFixture.java", Assert.Single(declared).LocalPath, StringComparison.Ordinal);
        }
        Assert.Equal(before, made.Files());

        // Kept, the same projects stand; changed while the server was away, the files are read again.
        made.Write("gui/src/main/java/gui/Direct.java", "package gui;\n\nclass Direct { }\n");
        await using (JvmLanguageClient java = await made.StartAsync())
        {
            Assert.Equal((0, 0, 0), (java.ModelApplied!.Created, java.ModelApplied.Changed, java.ModelApplied.Removed));
            await Has(java, expected[1]);

            // A module gone and a dependency with it.
            made.Modules.RemoveAll(module => module.Id is "hidden" or "middle");
            made.Module("gui", ["core:main"], ["gui:main", "core:main", "core:test"]);
            await java.ReloadModelAsync(made.Snapshot(2), TestContext.Current.CancellationToken);
            Assert.Equal(2, java.ModelApplied!.Removed);
            await Has(java, "Indirect.java: middle cannot be resolved", expected[1]);
        }
    }

    /// <summary>Of two models asked for one after the other, the newer is the one that stands, whichever finishes first: the older is
    /// made of the snapshot the client has as it publishes, and the server takes no revision older than its own; an older snapshot that comes
    /// last is not taken at all. What the projects were
    /// given a choice of is told once for each change of it.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AnOlderModelNeverReplacesANewerOne()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        made.Write("core/src/main/java/c/Core.java", "package c;\n\npublic class Core { }\n");
        made.Module("core", []);
        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.ContextNotes);
        long first = java.ModelApplied!.Revision;

        WorkspaceSnapshot older = made.Snapshot(2);
        made.Write("extra/src/main/java/e/Extra.java", "package e;\n\npublic class Extra { }\n");
        made.Module("extra", []);
        // A second set of core's over its sources: a choice the projects are given.
        made.Modules[0] = made.Modules[0] with { SourceSets = [.. made.Modules[0].SourceSets, made.Modules[0].SourceSet("main")! with { Id = "core:again", Name = "again", Key = TestKeys.Set("core:again") }] };
        WorkspaceSnapshot newer = made.Snapshot(3);
        List<string> noted = [];
        void Note(string note)
        {
            lock (noted) noted.Add(note);
        }
        JvmLanguageClient.ContextsNoted += Note;
        try
        {
            Task late = java.ReloadModelAsync(older, cancel);
            Task last = java.ReloadModelAsync(newer, cancel);
            await Task.WhenAll(late, last);
            Assert.Equal(first + 2, java.ModelApplied!.Revision);
            Assert.Equal(["core.again", "core.main", "extra.main"], java.ModelApplied.Projects.Select(project => project.Name).Order(StringComparer.Ordinal));
            string said = $"The folder {Path.Combine(made.Root, "core", "src", "main", "java")} is in 2 source sets (core:main, core:again): the Java server opens its files in core:main.";
            Assert.Equal([said], java.ContextNotes);
            await java.ReloadModelAsync(made.Snapshot(4), cancel);
            lock (noted) Assert.Single(noted, said);
            // An older snapshot of the project that comes last is not taken: the newer stands, and the server is asked nothing.
            long now = java.ModelApplied!.Revision;
            await java.ReloadModelAsync(older, cancel);
            Assert.Equal((4L, now), (java.Snapshot!.Generation, java.ModelApplied!.Revision));
        }
        finally { JvmLanguageClient.ContextsNoted -= Note; }
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task TheJdkAndModulesAreJavacs()
    {
        await using Made made = new();
        // javac --release 8 takes the JDK's HTTP server and hides Unsafe; without a release it has both.
        made.Write("released/src/main/java/a/Served.java", "package a;\n\nclass Served {\n    com.sun.net.httpserver.HttpServer server;\n    sun.misc.Unsafe memory;\n}\n");
        made.Module("released", [], compiler: new() { Release = 8 });
        made.Write("levels/src/main/java/b/Both.java", "package b;\n\nclass Both {\n    com.sun.net.httpserver.HttpServer server;\n    sun.misc.Unsafe memory;\n}\n");
        made.Module("levels", [], compiler: new() { Source = 8, Target = 8 });
        // Guava's test library: its module-info.java is another compile's, for Java 9, and no part of this one.
        made.Write("twice/src/main/java/module-info.java", "module twice { requires not.there; }\n");
        made.Write("twice/src/main/java/c/Twice.java", "package c;\n\nclass Twice {\n    java.sql.Connection connection;\n}\n");
        made.Module("twice", [], compiler: new() { Source = 8, Target = 8, Excludes = ["**/module-info.java"] });
        // A named module sees what it requires; its tests, with no descriptor, everything.
        made.Write("named/src/main/java/module-info.java", "module named { requires other; }\n");
        made.Write("named/src/main/java/d/Named.java", "package d;\n\nclass Named {\n    e.open.Seen seen;\n    e.kept.Unseen unseen;\n    java.sql.Connection connection;\n}\n");
        made.Write("named/src/test/java/d/NamedTest.java", "package d;\n\nclass NamedTest {\n    Named named;\n    java.sql.Connection connection;\n}\n");
        made.Write("other/src/main/java/module-info.java", "module other { exports e.open; }\n");
        made.Write("other/src/main/java/e/open/Seen.java", "package e.open;\n\npublic class Seen { }\n");
        made.Write("other/src/main/java/e/kept/Unseen.java", "package e.kept;\n\npublic class Unseen { }\n");
        made.Module("other", []);
        made.Module("named", ["other:main"], ["named:main", "other:main"]);
        // A package the JDK keeps to itself, opened by an argument.
        made.Write("inside/src/main/java/f/Inside.java", "package f;\n\nclass Inside {\n    sun.nio.ch.IOUtil util;\n}\n");
        made.Module("inside", [], compiler: new() { Source = 17, Target = 17, AddExports = ["java.base/sun.nio.ch=ALL-UNNAMED"] });
        made.Write("outside/src/main/java/g/Outside.java", "package g;\n\nclass Outside {\n    sun.nio.ch.IOUtil util;\n}\n");
        made.Module("outside", [], compiler: new() { Source = 17, Target = 17 });
        // A module javac adds only when told to: the server has every one that exports a package, with other arguments or without.
        const string Vector = "package h;\n\nclass Vector {\n    jdk.incubator.vector.IntVector vector;\n}\n";
        made.Write("vector/src/main/java/h/Vector.java", Vector);
        made.Module("vector", [], compiler: new() { Source = 17, Target = 17, AddModules = ["jdk.incubator.vector"] });
        made.Write("exported/src/main/java/h/Vector.java", Vector);
        made.Module("exported", [], compiler: new() { Source = 17, Target = 17, AddModules = ["jdk.incubator.vector"], AddExports = ["java.base/sun.nio.ch=ALL-UNNAMED"] });

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Named.java: The type e.kept.Unseen is not accessible", "Named.java: The type java.sql.Connection is not accessible",
            "Outside.java: The type sun.nio.ch.IOUtil is not accessible", "Served.java: sun.misc.Unsafe cannot be resolved");
    }

    /// <summary>An old library that carries a package the JDK has too (xml-apis' org.w3c.dom): javac takes the JDK's, and a
    /// type only the library has is still found.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task TheJdksPackagesComeBeforeALibrarysCopyOfThem()
    {
        await using Made made = new();
        string old = await JarAsync(made, "document", "package org.w3c.dom;\n\npublic interface Document { }\n", sources: false, release: 8);
        string lib = await JarAsync(made, "lib", "package lib;\n\npublic class Lib { }\n", sources: false);
        const string Uses = "package a;\n\nimport org.w3c.dom.Document;\n\nclass Uses {\n    String of(Document document) { return document.getDocumentURI(); }\n    lib.Lib lib;\n}\n";
        made.Write("app/src/main/java/a/Uses.java", Uses);
        made.Module("app", [old, lib]);
        made.Write("named/src/main/java/module-info.java", "module named { requires java.xml; requires other; }\n");
        made.Write("named/src/main/java/b/Named.java", "package b;\n\nclass Named {\n    org.w3c.dom.Document document;\n    c.Other other;\n}\n");
        made.Write("other/src/main/java/module-info.java", "module other { exports c; }\n");
        made.Write("other/src/main/java/c/Other.java", "package c;\n\npublic class Other {\n    int wrong = \"\";\n}\n");
        made.Module("other", []);
        made.Module("named", ["other:main"]);

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        // The one mistake shows the server has compiled them.
        await Has(java, "Other.java: Type mismatch");
    }

    /// <summary>A jar that names no module is one all the same on the module path, named by its file: where the build puts it
    /// there itself (Elasticsearch), and where Maven finds it required. Each set is compiled on its own JDK.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task ASetHasTheModulePathAndTheJdkItsBuildGivesIt()
    {
        await using Made made = new();
        string jar = Path.Combine(made.State, "plain-lib-1.2.jar");
        File.Copy(await JarAsync(made, "plain", "package lib;\n\npublic class Plain { }\n", sources: false), jar);
        // Another JDK than the one every module of Made has (the tooling JVM, which may be the newest).
        Jdk other = JdkEnvironment.Current.All().Where(jdk => !PathNames.Same(jdk.Home, Made.Jdk.Home!)).OrderByDescending(jdk => jdk.Feature).First();
        foreach (string module in new[] { "required", "given", "left" })
        {
            made.Write($"{module}/src/main/java/module-info.java", $"module {module} {{\n    // requires not.this;\n    requires transitive plain.lib;\n}}\n");
            made.Write($"{module}/src/main/java/a/Uses.java", "package a;\n\nclass Uses {\n    lib.Plain plain;\n}\n");
        }
        made.Module("required", [jar]);
        made.Module("given", [jar], compiler: JvmCompilerSettings.From(new HostCompiler(Release: "17", Arguments: ["--module-path", jar])));
        // The build's own list without it: javac does not find the module either.
        made.Module("left", [jar], compiler: JvmCompilerSettings.From(new HostCompiler(Release: "17", Arguments: ["-p", "elsewhere.jar"])));
        JvmModule given = made.Modules.Single(module => module.Id == "given");
        made.Modules.Remove(given);
        made.Modules.Add(given with { SourceSets = [.. given.SourceSets.Select(set => set with { Jdk = new JvmToolchain(other.Home, other.Feature, null) })] });

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        Assert.Equal(other.Home, java.ModelApplied!.Projects.Single(project => project.Name == "given.main").Jdk, PathNames.Comparer);
        Assert.NotEqual(other.Home, java.ModelApplied.Projects.Single(project => project.Name == "left.main").Jdk, PathNames.Comparer);
        await Wait.UntilAsync(() => Errors(java).Length > 0, "the errors", () => "none", TimeSpan.FromMinutes(1));
        await Wait.UntilAsync(() => java.Diagnostics.Where(file => file.Value.Any(problem => problem.Severity == JvmDiagnosticSeverity.Error))
                .All(file => file.Key.Contains(Path.DirectorySeparatorChar + "left" + Path.DirectorySeparatorChar, StringComparison.Ordinal)),
            "only the one without it to have errors", () => string.Join("\n", java.Diagnostics.Select(file => file.Key + ": " + string.Join("|", file.Value.Select(p => p.Message)))), TimeSpan.FromMinutes(1));
    }

    /// <summary>A set compiled with its own Java's preview features (Elasticsearch's, for Java 21) has them, with the classes of
    /// that Java and what is wrong in it; one compiled without them can use it.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AnOlderJavasPreviewFeaturesAreRead()
    {
        // Primitive types in patterns: a preview from Java 23.
        Jdk? jdk = JdkEnvironment.Current.All().Where(jdk => jdk.Feature is >= 23 and < 27).OrderBy(jdk => jdk.Feature).FirstOrDefault();
        Assert.SkipWhen(jdk is null, "No JDK from 23 to 26 is here.");
        await using Made made = new();
        made.Write("ahead/src/main/java/a/Ahead.java", "package a;\n\npublic class Ahead {\n    public String of(int n) { return switch (n) { case 0 -> \"\"; case int i when i > 3 -> \"b\"; case int i -> \"c\"; }; }\n}\n");
        made.Write("ahead/src/main/java/a/Wrong.java", "package a;\n\nclass Wrong {\n    int n = \"\";\n}\n");
        made.Module("ahead", [], compiler: new() { Release = jdk.Feature, Preview = true });
        JvmModule ahead = made.Modules.Single();
        made.Modules.Remove(ahead);
        made.Modules.Add(ahead with { SourceSets = [.. ahead.SourceSets.Select(set => set with { Jdk = new JvmToolchain(jdk.Home, jdk.Feature, null) })] });
        made.Write("uses/src/main/java/b/Uses.java", "package b;\n\nclass Uses {\n    String of(a.Ahead ahead) { return ahead.of(1); }\n    int n = \"\";\n}\n");
        made.Module("uses", ["ahead:main"]);

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Uses.java: Type mismatch", "Wrong.java: Type mismatch");
    }

    /// <summary>Elasticsearch's server keeps hppc to itself and names its types in its own classes: javac compiles what uses the
    /// server without it, and Eclipse's compiler has to have it, or it leaves off and the rest of the set has no classes. Used
    /// directly it is an error, as it is to javac.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task WhatAUsedSetKeepsToItselfIsThereForItsClassesAlone()
    {
        await using Made made = new();
        string jar = Path.Combine(made.State, "inner-1.0.jar");
        File.Copy(await JarAsync(made, "map", "package lib;\n\npublic class Map<K, V> {\n    public class Keys { }\n    public Keys keys() { return new Keys(); }\n    public V get(K key) { return null; }\n}\n", sources: false), jar);
        foreach (string kind in new[] { "named", "plain" })
        {
            bool named = kind == "named";
            if (named) made.Write("named-server/src/main/java/module-info.java", "module server { requires inner; exports s; }\n");
            made.Write($"{kind}-server/src/main/java/s/Server.java", "package s;\n\npublic class Server {\n    public static class Built extends lib.Map<String, Integer> { }\n    public static Built built() { return new Built(); }\n"
                + "    public static void of(lib.Map<String, Integer> map) { }\n    public static void of(String name) { }\n}\n");
            made.Module($"{kind}-server", [jar]);
            if (named) made.Write("named-core/src/main/java/module-info.java", "module core { requires server; exports c; }\n");
            made.Write($"{kind}-core/src/main/java/c/Core.java", "package c;\n\npublic class Core {\n    public void use() { s.Server.of(\"\"); s.Server.built().keys(); }\n}\n");
            made.Write($"{kind}-core/src/main/java/c/Later.java", "package c;\n\npublic class Later { }\n");
            made.Module($"{kind}-core", [$"{kind}-server:main"]);
            made.Write($"{kind}-uses/src/main/java/u/Uses.java", "package u;\n\nclass Uses {\n    c.Later later;\n}\n");
            made.Module($"{kind}-uses", [$"{kind}-core:main", $"{kind}-server:main"]);
        }
        // A project of libraries alone, shaded into one jar, gives them to what uses it.
        made.Module("shaded", [jar]);
        made.Write("uses-shaded/src/main/java/h/Shade.java", "package h;\n\nclass Shade {\n    lib.Map<String, String> map;\n}\n");
        made.Module("uses-shaded", ["shaded:main"]);
        made.Write("plain-direct/src/main/java/d/Direct.java", "package d;\n\nclass Direct {\n    lib.Map<String, String> map;\n}\n");
        made.Module("plain-direct", ["plain-server:main"]);

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Direct.java: Access restriction: The type 'Map<String,String>'");
    }

    /// <summary>A project that has Java of its own AND exports a packaged/shaded jar (not its plain classes) gives its
    /// users both its Java and the libraries shaded in with it: the shaded jar itself once built (carrying its automatic
    /// module name), and its project plus libraries open before a build.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AShadedProjectWithJavaGivesItsShadedLibraries()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        string innerJar = await JarAsync(made, "inner", "package lib;\n\npublic class Inner { }\n", sources: false);

        // Project with Java of its own AND a shaded library.
        made.Write("shaded/src/main/java/p/Patch.java", "package p;\n\npublic class Patch { }\n");
        made.Module("shaded", [innerJar]);

        // Unbuilt consumer: depends on shaded:main via a shaded jar path that does not exist yet.
        string missingJar = Path.Combine(made.Root, "shaded", "build", "distributions", "shaded-missing.jar");
        made.Write("uses-unbuilt/src/main/java/u/Unbuilt.java", "package u;\n\nclass Unbuilt {\n    p.Patch patch;\n    lib.Inner inner;\n}\n");
        made.Module("uses-unbuilt", []);
        ReplaceMainClasspath(made, "uses-unbuilt", [new JvmClasspathEntry(missingJar, null, "shaded:main") { Target = TestKeys.Set("shaded:main") }]);

        // Built modular consumer: depends on shaded:main via a built shaded jar containing Patch + Inner + Automatic-Module-Name.
        string work = Path.Combine(made.State, "shaded-jar"), classes = Path.Combine(work, "classes");
        Directory.CreateDirectory(classes);
        await ToolAsync("jar", ["xf", innerJar], classes);
        await ToolAsync("javac", ["--release", "17", "-d", classes, Path.Combine(made.Root, "shaded", "src", "main", "java", "p", "Patch.java")], work);
        string manifest = Path.Combine(work, "MANIFEST.MF");
        await File.WriteAllTextAsync(manifest, "Manifest-Version: 1.0\nAutomatic-Module-Name: shaded.lib\n\n", cancel);
        string builtJar = Path.Combine(made.Root, "shaded", "build", "distributions", "shaded.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(builtJar)!);
        await ToolAsync("jar", ["cfm", builtJar, manifest, "-C", classes, "."], work);

        made.Write("uses-built/src/main/java/module-info.java", "module uses.built { requires shaded.lib; }\n");
        made.Write("uses-built/src/main/java/b/Built.java", "package b;\n\nclass Built {\n    p.Patch patch;\n    lib.Inner inner;\n}\n");
        made.Module("uses-built", []);
        ReplaceMainClasspath(made, "uses-built", [new JvmClasspathEntry(builtJar, null, "shaded:main") { Target = TestKeys.Set("shaded:main") }]);

        // Plain (non-shaded) consumer: depends on shaded:main's normal classes output -> Inner stays closed.
        made.Write("uses-plain/src/main/java/c/Plain.java", "package c;\n\nclass Plain {\n    p.Patch patch;\n    lib.Inner inner;\n}\n");
        made.Module("uses-plain", ["shaded:main"]);

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Plain.java: Access restriction: The type 'Inner'");

        static void ReplaceMainClasspath(Made made, string moduleId, JvmClasspathEntry[] entries)
        {
            int at = made.Modules.FindIndex(m => m.Id == moduleId);
            JvmModule module = made.Modules[at];
            JvmSourceSet main = module.SourceSet("main")!;
            JvmSourceSet updated = main with { CompileClasspath = entries, RuntimeClasspath = entries };
            made.Modules[at] = module with { SourceSets = [updated, .. module.SourceSets.Where(s => s.Id != main.Id)] };
        }
    }

    [Fact]
    public async Task ShadedJarOfProjectWithJavaCarriesItsLibrariesInModel()
    {
        await using Made made = new();
        string innerJar = Path.Combine(made.State, "inner-1.0.jar");
        File.WriteAllBytes(innerJar, []);
        made.Write("shaded/src/main/java/p/Patch.java", "package p;\n\npublic class Patch { }\n");
        made.Module("shaded", [innerJar]);

        string missingJar = Path.Combine(made.Root, "shaded", "build", "distributions", "shaded-missing.jar");
        made.Write("uses-unbuilt/src/main/java/u/Unbuilt.java", "package u;\n\nclass Unbuilt { }\n");
        made.Module("uses-unbuilt", []);
        ReplaceMainClasspath(made, "uses-unbuilt", [new JvmClasspathEntry(missingJar, null, "shaded:main") { Target = TestKeys.Set("shaded:main") }]);

        string builtJar = Path.Combine(made.Root, "shaded", "build", "distributions", "shaded.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(builtJar)!);
        File.WriteAllBytes(builtJar, []);
        made.Write("uses-built/src/main/java/b/Built.java", "package b;\n\nclass Built { }\n");
        made.Module("uses-built", []);
        ReplaceMainClasspath(made, "uses-built", [new JvmClasspathEntry(builtJar, null, "shaded:main") { Target = TestKeys.Set("shaded:main") }]);

        IReadOnlyList<JdtProject> projects = JdtWorkspaceModels.Projects(made.Snapshot());
        JdtProject unbuilt = projects.Single(p => p.Name.Contains("uses-unbuilt", StringComparison.Ordinal));
        JdtProject built = projects.Single(p => p.Name.Contains("uses-built", StringComparison.Ordinal));
        Assert.Contains(unbuilt.Entries, e => e.Path == innerJar && !e.Closed);
        Assert.Contains(built.Entries, e => e.Path == builtJar && !e.Closed);
        Assert.DoesNotContain(built.Entries, e => e.Path == innerJar);

        // A jar of a build this one includes is what Gradle substitutes for the project, which is the project, even where the import names
        // its root project without a colon as it does this one's own. Before phase 5 the build was told by a colon in the id, and the
        // jar was taken for a shaded one (JavaProjectionParityTests.ABuildIsToldByItsKeyAndNotByItsId).
        WorkspaceSnapshot snapshot = made.Snapshot();
        JdtProject composite = JdtWorkspaceModels.Projects(snapshot with { Modules = [.. snapshot.Modules.Select(module => module.Id == "shaded"
            ? module with { Key = module.Key with { Build = module.Key.Build with { Root = "/work/shaded" }, Path = ":" },
                SourceSets = [.. module.SourceSets.Select(set => set with { Key = set.Key with { Module = set.Key.Module with { Build = set.Key.Module.Build with { Root = "/work/shaded" }, Path = ":" } } })] }
            : module with { SourceSets = [.. module.SourceSets.Select(set => set with { CompileClasspath = [.. set.CompileClasspath.Select(At)], RuntimeClasspath = [.. set.RuntimeClasspath.Select(At)] })] })] })
            .Single(p => p.Set == "uses-built:main");
        Assert.Equal(new JdtEntry(projects.Single(p => p.Set == "shaded:main").Name, null), composite.Entries[0]);
        Assert.Contains(composite.Entries, e => e.Path == innerJar && e.Closed);
        Assert.DoesNotContain(composite.Entries, e => e.Path == builtJar);

        // An entry of shaded:main named where it is now.
        static JvmClasspathEntry At(JvmClasspathEntry entry) => entry.Target is { Module.Path: ":shaded" } target
            ? entry with { Target = target with { Module = target.Module with { Build = target.Module.Build with { Root = "/work/shaded" }, Path = ":" } } } : entry;

        static void ReplaceMainClasspath(Made made, string moduleId, JvmClasspathEntry[] entries)
        {
            int at = made.Modules.FindIndex(m => m.Id == moduleId);
            JvmModule module = made.Modules[at];
            JvmSourceSet main = module.SourceSet("main")!;
            JvmSourceSet updated = main with { CompileClasspath = entries, RuntimeClasspath = entries };
            made.Modules[at] = module with { SourceSets = [updated, .. module.SourceSets.Where(s => s.Id != main.Id)] };
        }
    }

    /// <summary>A package opened by an argument is opened in the module that has it: another project's, a library's or the JDK's.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AnAddedExportIsGivenToTheModuleThatHasThePackage()
    {
        await using Made made = new();
        string work = Path.Combine(made.State, "shut"), classes = Path.Combine(work, "classes"), jar = Path.Combine(work, "shut.jar");
        Directory.CreateDirectory(Path.Combine(work, "in", "shut"));
        await File.WriteAllTextAsync(Path.Combine(work, "module-info.java"), "module lib.shut { }\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(work, "in", "shut", "Shut.java"), "package in.shut;\n\npublic class Shut { }\n", TestContext.Current.CancellationToken);
        await ToolAsync("javac", ["--release", "17", "-d", classes, "module-info.java", Path.Combine("in", "shut", "Shut.java")], work);
        await ToolAsync("jar", ["--create", "--file", jar, "-C", classes, "."], work);
        made.Write("other/src/main/java/module-info.java", "/** module wrong { */\nopen module other.kept { }\n");
        made.Write("other/src/main/java/e/kept/Unseen.java", "package e.kept;\n\npublic class Unseen { }\n");
        made.Module("other", []);
        const string Uses = "package a;\n\nclass Uses {\n    e.kept.Unseen unseen;\n    in.shut.Shut shut;\n    sun.nio.ch.IOUtil util;\n}\n";
        foreach (string module in new[] { "opened", "closed" })
        {
            made.Write($"{module}/src/main/java/module-info.java", $"module {module} {{ requires other.kept; requires lib.shut; }}\n");
            made.Write($"{module}/src/main/java/a/Uses.java", Uses);
        }
        made.Module("opened", ["other:main", jar], compiler: new() { Source = 17, Target = 17,
            AddExports = ["other.kept/e.kept=opened", "java.base/sun.nio.ch=opened", "lib.shut/in.shut=opened"] });
        made.Module("closed", ["other:main", jar], compiler: new() { Source = 17, Target = 17 });

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        // The closed one's alone.
        await Has(java, "Uses.java: The type e.kept.Unseen is not accessible", "Uses.java: The type in.shut.Shut is not accessible",
            "Uses.java: The type sun.nio.ch.IOUtil is not accessible");
        Assert.All(java.Diagnostics.Where(file => file.Value.Any(problem => problem.Severity == JvmDiagnosticSeverity.Error)),
            file => Assert.Contains("closed", file.Key, StringComparison.Ordinal));
    }

    /// <summary>Spring Boot's documentation has its examples in Java and in Kotlin under one name: the sets that use them see the
    /// one its build puts first, as its outputs are listed.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task OfAJavaAndAKotlinClassOfOneNameTheBuildsFirstIsSeen()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        string kotlin = Path.Combine(made.State, "kotlin"), work = Path.Combine(made.State, "twin");
        Directory.CreateDirectory(work);
        await File.WriteAllTextAsync(Path.Combine(work, "Twin.java"), "package a;\n\npublic class Twin {\n    public void kotlins() { }\n}\n", cancel);
        await ToolAsync("javac", ["--release", "17", "-d", kotlin, "Twin.java"], work);
        Dictionary<JvmSourceSetKey, string> folders = [];
        foreach ((string module, string[] languages) in new[] { ("javas", new[] { "java", "kotlin" }), ("kotlins", ["kotlin", "java"]) })
        {
            made.Write($"{module}/src/main/java/a/Twin.java", "package a;\n\npublic class Twin {\n    public void javas() { }\n}\n");
            made.Write($"{module}/src/test/java/a/TwinTest.java", "package a;\n\nclass TwinTest {\n    void use(Twin twin) { twin.javas(); twin.kotlins(); }\n}\n");
            made.Module(module, [], [module + ":main"]);
            JvmModule whole = made.Modules.Single(made => made.Id == module);
            made.Modules.Remove(whole);
            made.Modules.Add(whole with
            {
                SourceSets = [.. whole.SourceSets.Select(set => set.Name != "main" ? set : set with
                {
                    Outputs = [.. languages.Select(language => Path.Combine(whole.Root, "build", "classes", language, "main"))],
                })],
            });
            // Only the classes of the bridge are there to be seen, and they are the same for both.
            folders[TestKeys.Set(module + ":main")] = kotlin;
        }
        await using JvmLanguageClient java = await made.StartAsync();
        Assert.True(await java.TakeLanguageClassesAsync(folders, cancel));
        await Has(java, "TwinTest.java: The method javas() is undefined", "TwinTest.java: The method kotlins() is undefined");
        string At(string method) => java.Diagnostics.Single(file => file.Value.Any(problem => problem.Message.Contains($"method {method}()", StringComparison.Ordinal))).Key;
        Assert.Contains("javas" + Path.DirectorySeparatorChar, At("kotlins"), StringComparison.Ordinal);
        Assert.Contains("kotlins" + Path.DirectorySeparatorChar, At("javas"), StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task AProcessorsTypesComeFromOnePlaceAndReachTheSetsThatUseThem()
    {
        await using Made made = new();
        string jar = await ProcessorAsync(made);
        const string Uses = "package a;\n\n@make.Make\npublic class Base {\n    BaseMade made;\n}\n";
        made.Write("live/src/main/java/a/Base.java", Uses);
        // What an earlier build left, which would be the same type a second time.
        made.Write("live/target/generated-sources/annotations/a/BaseMade.java", "package a;\n\npublic class BaseMade { }\n");
        made.Write("live/target/classes/a/BaseMade.class", "the build's");
        JvmCompilerSettings On(string module) => new()
        {
            Release = 17, Processing = JvmProcessing.On, ProcessorPath = [jar], ProcessorOptions = new Dictionary<string, string> { ["suffix"] = "Made" },
            GeneratedSources = Path.Combine(made.Root, module, "target", "generated-sources", "annotations"),
        };
        made.Module("live", [jar], compiler: On("live"));
        made.Write("uses/src/main/java/b/User.java", "package b;\n\nclass User {\n    a.BaseMade made;\n}\n");
        made.Module("uses", ["live:main", jar]);
        // Turned off in the build, and its folder the one place left.
        made.Write("left/src/main/java/c/Left.java", "package c;\n\n@make.Make\nclass Left {\n    LeftMade made;\n}\n");
        made.Write("left/target/generated-sources/annotations/c/LeftMade.java", "package c;\n\nclass LeftMade { }\n");
        made.Module("left", [jar], compiler: On("left") with { Processing = JvmProcessing.Off });
        made.Write("never/src/main/java/d/Never.java", "package d;\n\n@make.Make\nclass Never {\n    NeverMade made;\n}\n");
        made.Module("never", [jar], compiler: On("never") with { Processing = JvmProcessing.Off });
        // One the build names is the only one run, be it among the jar's services or not.
        made.Write("named/src/main/java/e/Named.java", "package e;\n\n@make.Make\nclass Named {\n    NamedMade made;\n    NamedMeddler meddler;\n    NamedQuiet quiet;\n}\n");
        made.Module("named", [jar], compiler: On("named") with { Processors = ["make.Maker"] });
        made.Write("quiet/src/main/java/f/Alone.java", "package f;\n\n@make.Make\nclass Alone {\n    AloneMade made;\n    AloneMeddler meddler;\n    AloneQuiet quiet;\n}\n");
        made.Module("quiet", [jar], compiler: On("quiet") with { Processors = ["make.Quiet"] });
        Dictionary<string, string> before = made.Files();

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Never.java: NeverMade cannot be resolved", "Named.java: NamedMeddler cannot be resolved", "Named.java: NamedQuiet cannot be resolved",
            "Alone.java: AloneMade cannot be resolved", "Alone.java: AloneMeddler cannot be resolved");
        Assert.Equal(before, made.Files());
    }

    /// <summary>Elasticsearch's esql has its processor write to a folder of the source tree (<c>-s</c>), where what it writes is
    /// kept in Git, and the processor names the package by its text, which Eclipse's begins with "package". The types are there
    /// once, from that folder; with none in it the server runs the processor as any other.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task TypesKeptInTheFolderTheBuildHasItsProcessorWriteToAreTakenFromThere()
    {
        await using Made made = new();
        string jar = await ProcessorAsync(made), named = await ProcessorAsync(made, byText: true);
        JvmCompilerSettings Into(string module, string processor, params string[] includes) => JvmCompilerSettings.From(new HostCompiler(Release: "17", ProcessorPath: [processor],
            Arguments: ["-Asuffix=Made", "-s", $"src{Path.DirectorySeparatorChar}main{Path.DirectorySeparatorChar}generated"], Includes: includes,
            Generated: Path.Combine(made.Root, module, "build", "generated")));
        void Module(string module, string processor, string type, params string[] includes)
        {
            made.Write($"{module}/src/main/java/a/{type}.java", $"package a;\n\n@make.Make\nclass {type} {{\n    {type}Made made;\n}}\n");
            made.Module(module, [processor], compiler: Into(module, processor, includes));
        }
        // Only what is in the tree has the method: it is that one, and not one of the server's own making.
        const string Kept = "package a;\n\npublic class KeptMade {\n    public void kept() { }\n}\n";
        Module("kept", named, "Kept", "a/Kept.java");
        made.Write("kept/src/main/generated/a/KeptMade.java", Kept);
        made.Write("kept/build/generated/a/KeptMade.java", "package a;\n\npublic class KeptMade { }\n");
        made.Write("kept/src/main/java/a/Kept.java", "package a;\n\n@make.Make\nclass Kept {\n    void use(KeptMade made) { made.kept(); }\n}\n");
        Module("empty", jar, "Empty");
        Directory.CreateDirectory(Path.Combine(made.Root, "empty", "src", "main", "generated"));
        Module("missing", jar, "Missing");
        Module("never", named, "Never");

        await using JvmLanguageClient java = await made.StartAsync();
        Assert.Empty(java.JavaImportProblems);
        await Has(java, "Never.java: NeverMade cannot be resolved");

        // Written since, by a build in a terminal.
        string written = made.Write("never/src/main/generated/a/NeverMade.java", "package a;\n\npublic class NeverMade { }\n");
        await java.FilesChangedAsync([written], _ => false, TestContext.Current.CancellationToken);
        await Has(java);
    }

    /// <summary>java-design-patterns renames every log field in a lombok.config at its root, which Lombok looks for upward from
    /// the file itself.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS, with Lombok 1.18.38 in Maven's repository.")]
    public async Task LombokFindsItsConfigurationAboveTheSource()
    {
        string lombok = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository", "org", "projectlombok", "lombok", "1.18.38", "lombok-1.18.38.jar");
        Assert.SkipUnless(File.Exists(lombok), $"{lombok} is not there.");
        await using Made made = new();
        made.Write("lombok.config", "lombok.log.fieldName = LOGGER\n");
        made.Write("app/src/main/java/a/Logs.java", "package a;\n\n@lombok.extern.java.Log\n@lombok.Getter\nclass Logs {\n    private String name;\n"
            + "    void say() { LOGGER.info(getName()); log.info(\"\"); }\n}\n");
        // The nearer file has the last word, and one that stops the search hides those above it.
        made.Write("near/lombok.config", "lombok.log.fieldName = NEAR\n");
        made.Write("near/src/main/java/b/Near.java", "package b;\n\n@lombok.extern.java.Log\nclass Near {\n    void say() { NEAR.info(\"\"); LOGGER.info(\"\"); }\n}\n");
        made.Write("alone/lombok.config", "config.stopBubbling = true\n");
        made.Write("alone/src/main/java/c/Alone.java", "package c;\n\n@lombok.extern.java.Log\nclass Alone {\n    void say() { log.info(\"\"); LOGGER.info(\"\"); }\n}\n");
        foreach (string module in new[] { "app", "near", "alone" }) made.Module(module, [lombok]);
        string[] expected = ["Alone.java: LOGGER cannot be resolved", "Logs.java: log cannot be resolved", "Near.java: LOGGER cannot be resolved"];
        await using (JvmLanguageClient java = await made.StartAsync()) await Has(java, expected);

        // A kept workspace may compile as soon as the server is up.
        made.Write("app/src/main/java/a/More.java", "package a;\n\n@lombok.extern.java.Log\nclass More {\n    void say() { LOGGER.info(\"\"); log.info(\"\"); }\n}\n");
        await using (JvmLanguageClient java = await made.StartAsync()) await Has(java, [.. expected, "More.java: log cannot be resolved"]);
    }

    /// <summary>What a branch switch or another program does to files the server does not watch, and the first file of a
    /// source folder that was not there.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task ChangesOutsideTheEditorReachTheServer()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        string one = made.Write("app/src/main/java/a/One.java", "package a;\n\nclass One {\n    Two two;\n}\n");
        made.Module("app", [], ["app:main"]);
        await using JvmLanguageClient java = await made.StartAsync();
        Task Told(params string[] paths) => java.FilesChangedAsync(paths, _ => false, cancel);
        await Has(java, "One.java: Two cannot be resolved");

        string two = made.Write("app/src/main/java/a/Two.java", "package a;\n\nclass Two { }\n");
        await Told(two, Path.GetDirectoryName(two)!);
        await Has(java);

        File.Delete(two);
        made.Write("app/src/main/java/a/One.java", "package a;\n\nclass One {\n    int n = \"\";\n    b.Three three;\n}\n");
        await Told(two, one);
        await Has(java, "One.java: Type mismatch", "One.java: b cannot be resolved");

        // A folder moved in is one change, its files none.
        string three = made.Write("app/src/main/java/b/Three.java", "package b;\n\npublic class Three { }\n");
        await Told(Path.GetDirectoryName(three)!);
        await Has(java, "One.java: Type mismatch");

        string test = made.Write("app/src/test/java/a/OneTest.java", "package a;\n\nclass OneTest {\n    One one;\n    Missing missing;\n}\n");
        await Told(test);
        await Has(java, "One.java: Type mismatch", "OneTest.java: Missing cannot be resolved");
        // A folder above a source folder moved away and back is told of alone, as is one moved in that holds a new one.
        string src = Path.Combine(made.Root, "app", "src"), away = Path.Combine(made.State, "away");
        Directory.Move(src, away);
        await Told(src);
        await Has(java);
        Directory.Move(away, src);
        await Told(src);
        await Has(java, "One.java: Type mismatch", "OneTest.java: Missing cannot be resolved");
        // What changed is not known: a watcher overrun by a build.
        made.Write("app/src/main/java/a/Missing.java", "package a;\n\nclass Missing { }\n");
        await java.FilesChangedAsync(null, _ => false, cancel);
        await Has(java, "One.java: Type mismatch");
    }

    /// <summary>An extension that cannot load leaves a server with no projects, and the tree as it was: the server's own
    /// import would open a committed .project, write it anew and compile into the folder it names.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task WithoutItsExtensionTheServerImportsNothingAndSaysSo()
    {
        await using Made made = new();
        made.Write("app/.project", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<projectDescription><name>theirs</name><buildSpec><buildCommand><name>org.eclipse.jdt.core.javabuilder</name></buildCommand></buildSpec><natures><nature>org.eclipse.jdt.core.javanature</nature></natures></projectDescription>\n");
        made.Write("app/.classpath", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<classpath><classpathentry kind=\"src\" path=\"src/main/java\"/><classpathentry kind=\"con\" path=\"org.eclipse.jdt.launching.JRE_CONTAINER\"/><classpathentry kind=\"output\" path=\"target/classes\"/></classpath>\n");
        string one = made.Write("app/src/main/java/a/One.java", "package a;\n\nclass One { }\n");
        made.Module("app", []);
        Dictionary<string, string> before = made.Files();
        JdtlsKotlinBundle.Broken = "broken for a test";
        try
        {
            await using JvmLanguageClient java = await made.StartAsync();
            Assert.True(java.IsReady);
            Assert.Contains("extension", Assert.Single(java.JavaImportProblems).Summary, StringComparison.Ordinal);
            Assert.NotNull(java.JavaImportProblemFor(one));
            await Wait.ForAsync(TimeSpan.FromSeconds(8), "for a build the server must not start");
            Assert.Equal(before, made.Files());
        }
        finally { JdtlsKotlinBundle.Broken = null; }
    }

    /// <summary>A module compiled as a Java the server does not know is read as its newest, its libraries all there, and said
    /// so; what the server finds wrong with a project itself is its module's problem, and no file's.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task WhatTheServerCannotTakeIsItsModulesProblem()
    {
        await using Made made = new();
        made.Write("base/src/main/java/a/Base.java", "package a;\n\npublic class Base { }\n");
        made.Module("base", []);
        string ahead = made.Write("ahead/src/main/java/b/Ahead.java", "package b;\n\nclass Ahead {\n    a.Base base;\n    int wrong = \"\";\n}\n");
        made.Module("ahead", ["base:main"], compiler: new() { Release = 99 });
        string torn = made.Write("lib/torn.jar", "no archive");
        string user = made.Write("uses/src/main/java/c/Uses.java", "package c;\n\nclass Uses { }\n");
        made.Module("uses", [torn]);

        await using JvmLanguageClient java = await made.StartAsync();
        await Wait.UntilAsync(() => java.JavaImportProblems.Count == 2, "both problems",
            () => string.Join("\n", java.JavaImportProblems.Select(problem => problem.Details).Concat(Errors(java))), TimeSpan.FromMinutes(1));
        int newest = java.NewestJava!.Value;
        if (java.JdtlsInstall!.Version == JavaImportAdvice.WayfarerServer) Assert.Equal(JavaImportAdvice.WayfarerServerJava, newest);
        Assert.Equal(new ServerTooOldForJava(99, newest), java.JavaImportProblemFor(ahead)!.Cause);
        Assert.Contains("torn.jar", java.JavaImportProblemFor(user)!.Details, StringComparison.Ordinal);
        Assert.Null(java.JavaImportProblemFor(Path.Combine(made.Root, "base", "src", "main", "java", "a", "Base.java")));
        await Has(java, "Ahead.java: Type mismatch");
        Assert.All(java.Diagnostics.Keys, path => Assert.True(PathNames.Within(path, PathNames.Canonical(made.Root)), path));

        // Put right, it is gone with the next model.
        made.Module("uses", []);
        made.Module("ahead", ["base:main"]);
        await java.ReloadModelAsync(made.Snapshot(2), TestContext.Current.CancellationToken);
        await Wait.UntilAsync(() => java.JavaImportProblems.Count == 0, "no problem left",
            () => string.Join("\n", java.JavaImportProblems.Select(problem => problem.Details)), TimeSpan.FromMinutes(1));
    }

    /// <summary>A library's class opens as the source beside its jar, before and after the model is made again; one without
    /// opens all the same, decompiled.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task ALibrarysSourcesOpenBeforeAndAfterAReload()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        string with = await JarAsync(made, "with", "package lib;\n\npublic class With {\n    // Said only in the source.\n}\n", sources: true);
        string without = await JarAsync(made, "without", "package lib;\n\npublic class Without {\n    // Said only in the source.\n}\n", sources: false);
        string user = made.Write("app/src/main/java/a/User.java", "package a;\n\nclass User {\n    lib.With with;\n    lib.Without without;\n}\n");
        made.Module("app", [with, without]);
        await using JvmLanguageClient java = await made.StartAsync();
        await OpensAsync();
        await java.ReloadModelAsync(made.Snapshot(2), cancel);
        await OpensAsync();

        async Task OpensAsync()
        {
            Assert.Empty(java.JavaImportProblems);
            string source = await TextAsync(3), decompiled = await TextAsync(4);
            Assert.Contains("Said only in the source.", source, StringComparison.Ordinal);
            Assert.Contains("class Without", decompiled, StringComparison.Ordinal);
            Assert.DoesNotContain("Said only in the source.", decompiled, StringComparison.Ordinal);
        }

        async Task<string> TextAsync(int line)
        {
            JsonElement found = await java.RequestAsync("textDocument/definition",
                new { textDocument = new { uri = new Uri(user).AbsoluteUri }, position = new { line, character = 9 } }, cancel);
            Assert.True(found.ValueKind == JsonValueKind.Array && found.GetArrayLength() == 1, $"Line {line}: {found}");
            string uri = found[0].GetProperty("uri").GetString()!;
            return (await java.RequestAsync("java/classFileContents", new { uri }, cancel)).GetString()!;
        }
    }

    /// <summary>A name's usages are the project's own, not those inside the JDK's and libraries' classes: String.trim() has
    /// hundreds there.</summary>
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests), Skip = NoServer)]
    public async Task UsagesAreTheProjectsOwn()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        string job = made.Write("app/src/main/java/a/Job.java", "package a;\n\npublic class Job implements Runnable {\n    @Override public void run() { }\n    @Override public String toString() { return \"job\".trim(); }\n}\n");
        string user = made.Write("app/src/main/java/a/User.java", "package a;\n\nclass User {\n    void use(Job job) { job.run(); job.toString(); }\n}\n");
        made.Module("app", []);
        await using JvmLanguageClient java = await made.StartAsync();
        foreach ((int line, int column, string file) in new[] { (3, 27, user), (4, 29, user), (4, 56, job) })
        {
            IReadOnlyList<JvmLocation> uses = await java.ReferencesAsync(job, line, column, includeDeclaration: false, cancel);
            Assert.Equal(file, Assert.Single(uses).LocalPath, PathNames.Comparer);
        }
        // Nor are the JDK's classes among the project's symbols: a list the server cuts short would leave the project's out.
        JsonElement symbols = await java.OwnSymbolsAsync("Job", cancel);
        Assert.Equal("Job", Assert.Single(symbols.EnumerateArray()).GetProperty("name").GetString());
    }

    /// <summary>A Maven module's tests that depend on another's test jar see its test classes, with nothing packaged.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Maven wrapper and the Java server.")]
    public async Task TestsSeeASiblingsTestJarThatWasNeverPackaged()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Made made = new();
        JvmFixtures.Copy("maven", made.Root);
        static string Pom(string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>" + body + "</project>";
        const string Parent = "<parent><groupId>example</groupId><artifactId>tested</artifactId><version>1</version></parent>";
        made.Write("pom.xml", Pom("<groupId>example</groupId><artifactId>tested</artifactId><version>1</version><packaging>pom</packaging>"
            + "<modules><module>core</module><module>gui</module></modules><properties><maven.compiler.release>17</maven.compiler.release></properties>"));
        made.Write("core/pom.xml", Pom(Parent + "<artifactId>core</artifactId><build><plugins><plugin><artifactId>maven-jar-plugin</artifactId>"
            + "<executions><execution><goals><goal>test-jar</goal></goals></execution></executions></plugin></plugins></build>"));
        made.Write("core/src/main/java/core/Core.java", "package core;\n\npublic class Core { }\n");
        made.Write("core/src/test/java/core/CoreFixture.java", "package core;\n\npublic class CoreFixture { }\n");
        made.Write("gui/pom.xml", Pom(Parent + "<artifactId>gui</artifactId><dependencies>"
            + "<dependency><groupId>example</groupId><artifactId>core</artifactId><version>1</version></dependency>"
            + "<dependency><groupId>example</groupId><artifactId>core</artifactId><version>1</version><type>test-jar</type><scope>test</scope></dependency></dependencies>"));
        made.Write("gui/src/main/java/gui/Gui.java", "package gui;\n\nclass Gui {\n    core.Core core;\n    core.CoreFixture fixture;\n}\n");
        made.Write("gui/src/test/java/gui/GuiTest.java", "package gui;\n\nclass GuiTest {\n    core.CoreFixture fixture;\n    core.Core core;\n}\n");
        WorkspaceTrust.Trust(made.Root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(made.Root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(made.Root, "java", cancel, snapshot, made.State);
            Assert.Empty(java.JavaImportProblems);
            await Has(java, "Gui.java: core.CoreFixture cannot be resolved");
        }
        finally { await ProjectHosts.ReleaseAsync(made.Root); }
    }

    /// <summary>A jar of one class of the package <c>lib</c>, with its source in another beside it where asked. Only for a
    /// release before 9 does javac compile a package that the JDK has.</summary>
    private static async Task<string> JarAsync(Made made, string name, string text, bool sources, int release = 17)
    {
        string work = Path.Combine(made.State, "jar-" + name), classes = Path.Combine(work, "classes"), source = Path.Combine(work, "src", "lib");
        Directory.CreateDirectory(classes);
        Directory.CreateDirectory(source);
        string file = Path.Combine(source, char.ToUpperInvariant(name[0]) + name[1..] + ".java");
        await File.WriteAllTextAsync(file, text);
        string jar = Path.Combine(work, name + ".jar");
        await ToolAsync("javac", ["--release", release.ToString(System.Globalization.CultureInfo.InvariantCulture), "-d", classes, file], work);
        await ToolAsync("jar", ["--create", "--file", jar, "-C", classes, "."], work);
        if (sources) await ToolAsync("jar", ["--create", "--file", Path.Combine(work, name + "-sources.jar"), "-C", Path.Combine(work, "src"), "."], work);
        return jar;
    }

    private static async Task ToolAsync(string tool, string[] arguments, string work)
    {
        string home = JdkEnvironment.Current.FindTooling().Home;
        ProcessResult ran = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? tool + ".exe" : tool), arguments, work));
        Assert.True(ran.ExitCode == 0, string.Join("\n", ran.Output.Select(line => line.Line)));
    }

    /// <summary>A jar of an annotation and three processors that each make a class for a use of it, the last not among the
    /// jar's services.</summary>
    private static async Task<string> ProcessorAsync(Made made, bool byText = false)
    {
        string work = Path.Combine(made.State, byText ? "processor-by-text" : "processor"), classes = Path.Combine(work, "classes");
        Directory.CreateDirectory(Path.Combine(classes, "META-INF", "services"));
        await File.WriteAllTextAsync(Path.Combine(work, "Make.java"), "package make;\n\npublic @interface Make { }\n");
        string maker = """
            package make;

            import java.io.Writer;
            import java.util.Set;
            import javax.annotation.processing.*;
            import javax.lang.model.SourceVersion;
            import javax.lang.model.element.*;

            @SupportedAnnotationTypes("make.Make")
            @SupportedOptions("suffix")
            public class Maker extends AbstractProcessor {
                @Override public SourceVersion getSupportedSourceVersion() { return SourceVersion.latest(); }
                @Override public boolean process(Set<? extends TypeElement> annotations, RoundEnvironment round) {
                    for (Element type : round.getElementsAnnotatedWith(Make.class)) {
                        String name = type.getSimpleName() + processingEnv.getOptions().get("suffix");
                        String in = processingEnv.getElementUtils().getPackageOf(type).getQualifiedName().toString();
                        try (Writer out = processingEnv.getFiler().createSourceFile(in + "." + name, type).openWriter()) {
                            out.write("package " + in + "; public class " + name + " { }");
                        } catch (java.io.IOException failed) {
                            throw new IllegalStateException(failed);
                        }
                    }
                    return false;
                }
            }
            """;
        // In javac the two are the same.
        if (byText) maker = maker.Replace(".getPackageOf(type).getQualifiedName().toString()", ".getPackageOf(type).toString()", StringComparison.Ordinal);
        foreach (string other in new[] { "Maker", "Meddler", "Quiet" })
            await File.WriteAllTextAsync(Path.Combine(work, other + ".java"), other == "Maker" ? maker
                : maker.Replace("Maker", other, StringComparison.Ordinal).Replace("processingEnv.getOptions().get(\"suffix\")", $"\"{other}\"", StringComparison.Ordinal));
        await File.WriteAllTextAsync(Path.Combine(classes, "META-INF", "services", "javax.annotation.processing.Processor"), "make.Maker\nmake.Meddler\n");
        string jar = Path.Combine(work, "make.jar");
        await ToolAsync("javac", ["-proc:none", "--release", "17", "-d", classes, "Make.java", "Maker.java", "Meddler.java", "Quiet.java"], work);
        await ToolAsync("jar", ["--create", "--file", jar, "-C", classes, "."], work);
        return jar;
    }
}
