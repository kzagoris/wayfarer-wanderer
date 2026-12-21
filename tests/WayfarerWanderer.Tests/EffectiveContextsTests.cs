using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>That comparing two models of a build misses nothing a set is compiled or run with, on a model made by hand; the
/// builds' own are compared in <see cref="WorkspaceImportTests"/>.</summary>
public sealed class EffectiveContextsTests
{
    private static readonly JvmToolchain Jdk = new(Path.GetFullPath("jdk-25"), 25, null);

    private static JvmClasspathEntry Library(string name) => new(Path.GetFullPath(Path.Combine("repository", name + ".jar")), $"group:{name}:1", null);

    /// <summary>A module with a library twice on its classpath, as Maven leaves one named by two versions of a path.</summary>
    private static WorkspaceSnapshot Model(string root, long generation = 1, long stamp = 1)
    {
        string At(string path) => Path.GetFullPath(Path.Combine(root, path));
        JvmSourceSet Set(string name, bool test, params JvmClasspathEntry[] uses) =>
            new($"app:{name}", name, test, [new(At($"app/src/{name}/java"), test ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [At($"app/build/{name}")], uses, uses)
            { Key = TestKeys.Set($"app:{name}"), Compiler = new JvmCompilerSettings { Release = 17, GeneratedSources = At($"app/build/generated/{name}"), ProcessorOptions = new Dictionary<string, string> { ["b"] = "2", ["a"] = At("a.cfg") } } };
        JvmSourceSet[] sets =
        [
            Set("main", false, Library("first"), Library("second"), Library("first")),
            Set("test", true, new JvmClasspathEntry(At("app/build/main"), null, "app:main"), Library("junit")),
        ];
        JvmModule app = new("app", "app", At("app"), [.. sets.SelectMany(set => set.Roots)], new JvmClasspath([], [], []), Jdk, Jdk, Jdk, ["build"], [])
        { Key = TestKeys.Module("app"), SourceSets = sets, Problem = $"Nothing at {At("app")}: gone" };
        return new WorkspaceSnapshot(generation, root, JvmBuildSystem.Gradle, At("settings.gradle"), Jdk, [app]) { BuildInputs = [new(At("settings.gradle"), stamp, stamp), new(At("gradle.properties"), 0, -1)] };
    }

    private static WorkspaceSnapshot WithMain(WorkspaceSnapshot model, Func<JvmSourceSet, JvmSourceSet> change) =>
        model with { Modules = [.. model.Modules.Select(module => module with { SourceSets = [.. module.SourceSets.Select(set => set.Name == "main" ? change(set) : set)] })] };

    private static string? Divergence(WorkspaceSnapshot expected, WorkspaceSnapshot actual) =>
        EffectiveContexts.FirstDivergence(EffectiveContexts.Of(expected), EffectiveContexts.Of(actual));

    [Fact]
    public void OnlyTheFolderTheGenerationAndTheStampsAreLeftOut()
    {
        WorkspaceSnapshot model = Model(Path.GetFullPath("one"));
        IReadOnlyList<string> said = EffectiveContexts.Of(model);
        EffectiveContexts.Same(said, EffectiveContexts.Of(model));
        EffectiveContexts.Same(said, EffectiveContexts.Of(Model(Path.GetFullPath("another-folder"), generation: 9, stamp: 77)));
        Assert.Contains("app problem: Nothing at <root>" + Path.DirectorySeparatorChar + "app: gone", said);
        Assert.Contains("workspace input[1]: <root>/gradle.properties absent", said);
        // A folder beside the project whose name starts as the project's does is no part of it.
        string beside = Path.GetFullPath("one-more");
        Assert.Contains(EffectiveContexts.Of(WithMain(model, set => set with { Outputs = [beside] })), line => line == "app:main output[0]: " + beside);
    }

    /// <summary>In words the folder is taken for the project's as a whole path alone, whatever comes after it.</summary>
    [Fact]
    public void AFolderNamedLikeTheProjectsStandsAsItIs()
    {
        string root = Path.GetFullPath("one"), slash = Path.DirectorySeparatorChar.ToString();
        WorkspaceSnapshot model = Model(root);
        string Said(string problem) => EffectiveContexts.Of(model with { Modules = [model.Modules[0] with { Problem = problem }] })
            .Single(line => line.StartsWith("app problem: ", StringComparison.Ordinal))["app problem: ".Length..];
        foreach (string beside in new[] { root + ".backup", root + "-more", root + "2", root + ".backup" + slash + "a.jar" }) Assert.Equal($"no {beside}", Said($"no {beside}"));
        foreach (string after in new[] { "", slash + "a.jar", ".", ": gone", "' is gone" }) Assert.Equal("no <root>" + after, Said($"no {root}{after}"));
    }

    /// <summary>A processor's option may be a password: a change of it shows, and it does not.</summary>
    [Fact]
    public void AProcessorsOptionIsToldByItsHash()
    {
        WorkspaceSnapshot model = Model(Path.GetFullPath("one"));
        static WorkspaceSnapshot With(WorkspaceSnapshot model, string value) => WithMain(model, set => set with
        { Compiler = set.Compiler! with { ProcessorOptions = new Dictionary<string, string> { ["z"] = "1", ["password"] = value } } });
        IReadOnlyList<string> said = EffectiveContexts.Of(With(model, "hunter2"));
        Assert.DoesNotContain(said, line => line.Contains("hunter2", StringComparison.Ordinal));
        Assert.Contains(said, line => line.StartsWith("app:main processor option[0]: password sha256 ", StringComparison.Ordinal));
        Assert.Contains("processor option[0]: password", EffectiveContexts.FirstDivergence(said, EffectiveContexts.Of(With(model, "hunter3"))), StringComparison.Ordinal);
        IReadOnlyList<string> java = EffectiveContexts.Of(model.Root, [new JdtProject("app.main", "app:main", "app", model.Root, Test: false)
            { Processing = new JdtProcessing([], [], new Dictionary<string, string> { ["password"] = "hunter2" }) }]);
        Assert.DoesNotContain(java, line => line.Contains("hunter2", StringComparison.Ordinal));
        Assert.Contains(java, line => line.StartsWith("app.main processor option[0]: password sha256 ", StringComparison.Ordinal));
    }

    [Fact]
    public void AReorderedClasspathFailsTheComparison()
    {
        WorkspaceSnapshot model = Model(Path.GetFullPath("one"));
        WorkspaceSnapshot reordered = WithMain(model, set => set with { CompileClasspath = [set.CompileClasspath[1], set.CompileClasspath[0], set.CompileClasspath[2]] });
        string said = Divergence(model, reordered)!;
        Assert.Contains("expected: app:main compile[0]: " + Library("first").Path, said, StringComparison.Ordinal);
        Assert.Contains("actual:   app:main compile[0]: " + Library("second").Path, said, StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => EffectiveContexts.Same(EffectiveContexts.Of(model), EffectiveContexts.Of(reordered)));
        // The same libraries, one no longer there twice.
        Assert.Contains("compile[2]", Divergence(model, WithMain(model, set => set with { CompileClasspath = [.. set.CompileClasspath.Take(2)] })), StringComparison.Ordinal);
    }

    [Fact]
    public void ALeakedTestLibraryFailsTheComparison()
    {
        WorkspaceSnapshot model = Model(Path.GetFullPath("one"));
        WorkspaceSnapshot leaked = WithMain(model, set => set with { RuntimeClasspath = [.. set.RuntimeClasspath, Library("junit")] });
        Assert.Contains("actual:   app:main runtime[3]: " + Library("junit").Path, Divergence(model, leaked), StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => EffectiveContexts.Same(EffectiveContexts.Of(model), EffectiveContexts.Of(leaked)));
    }

    /// <summary>The same two faults where the Java server would have them.</summary>
    [Fact]
    public void TheJavaServersProjectsAreComparedAlike()
    {
        JdtEntry first = new(null, Library("first").Path), second = new(null, Library("second").Path), junit = new(null, Library("junit").Path, Closed: true);
        static IReadOnlyList<string> Said(params JdtEntry[] entries) =>
            EffectiveContexts.Of(Path.GetFullPath("one"), [new JdtProject("app.main", "app:main", "app", Path.GetFullPath("one/app"), Test: false) { Entries = entries }]);
        Assert.Null(EffectiveContexts.FirstDivergence(Said(first, second), Said(first, second)));
        Assert.Contains("app.main entry[0]", EffectiveContexts.FirstDivergence(Said(first, second), Said(second, first)), StringComparison.Ordinal);
        Assert.Contains("app.main entry[2]", EffectiveContexts.FirstDivergence(Said(first, second), Said(first, second, junit)), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatASetIsCompiledWithIsComparedToo()
    {
        WorkspaceSnapshot model = Model(Path.GetFullPath("one"));
        Assert.Contains("release 21", Divergence(model, WithMain(model, set => set with { Compiler = set.Compiler! with { Release = 21 } })), StringComparison.Ordinal);
        Assert.Contains("app:main JDK", Divergence(model, WithMain(model, set => set with { Jdk = Jdk })), StringComparison.Ordinal);
        // None named, and named as none: javac looks for processors on the classpath, or nowhere.
        Assert.Contains("processor path: none", Divergence(model, WithMain(model, set => set with { Compiler = set.Compiler! with { ProcessorPath = [] } })), StringComparison.Ordinal);
    }

    /// <summary>A module whose build file is half edited is as the last import had it, and so is what is listed of all modules.</summary>
    [Fact(Skip = "The tasks and main classes of all modules leave out a module kept from the last import. See docs/todo.md, \"Imports with a broken module: the project's lists\".")]
    public void AModuleKeptFromTheLastImportIsInTheProjectsLists()
    {
        WorkspaceSnapshot last = Model(Path.GetFullPath("one"));
        last = new(1, last.Root, last.BuildSystem, last.BuildFile, last.ToolingToolchain, [last.Modules[0] with { Problem = null, MainClasses = [new JvmMainClass("app.Main", "Main.java")] }]);
        WorkspaceSnapshot failed = new(2, last.Root, last.BuildSystem, last.BuildFile, last.ToolingToolchain, [last.Modules[0] with { Problem = "broken", SourceSets = [], Tasks = [], MainClasses = [] }]);
        Assert.Empty(failed.Tasks);
        WorkspaceSnapshot kept = failed.KeepingWhatFailed(last);
        Assert.Equal(["build"], Assert.Single(kept.Modules).Tasks);
        Assert.Equal(["build"], kept.Tasks);
        Assert.Equal(["app.Main"], kept.MainClasses.Select(main => main.ClassName));
    }
}
