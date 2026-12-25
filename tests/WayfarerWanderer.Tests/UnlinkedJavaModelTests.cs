using System.Text.Encodings.Web;
using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Java server's projects of one build, to the byte as the code before linked builds (4fb74d1c) made them: that code wrote
/// <c>UnlinkedJavaModelTests.Base.cs</c>, by this very test.</summary>
public sealed partial class UnlinkedJavaModelTests
{
    private static readonly JvmToolchain Jdk = new(null, 21, null);

    internal static JvmBuildKey Build(string root, JvmBuildSystem system = JvmBuildSystem.Gradle) => new(new JvmOwnerKey(system, root, "settings.gradle"), root);

    /// <summary>A set with a class of its own on disk, its output and classpath as given.</summary>
    internal static JvmSourceSet Set(string folder, JvmModuleKey module, string id, string name, int level, params JvmClasspathEntry[] uses)
    {
        bool test = name == "test";
        string sources = Path.Combine(folder, "src", name, "java");
        Directory.CreateDirectory(Path.Combine(sources, "p"));
        File.WriteAllText(Path.Combine(sources, "p", "Util.java"), "package p; class Util { }\n");
        return new JvmSourceSet(id, name, test, [new(sources, test ? JvmSourceKind.TestJava : JvmSourceKind.MainJava)], [Path.Combine(folder, "build", "classes", "java", name)], uses, uses)
        { Key = new(module, name), Compiler = new JvmCompilerSettings { Release = level } };
    }

    internal static JvmModule Module(JvmModuleKey key, string id, string folder, int jdk, params JvmSourceSet[] sets)
    {
        JvmToolchain with = Jdk with { LanguageVersion = jdk };
        return new(id, id.Split(':')[^1], folder, [.. sets.SelectMany(set => set.Roots)], new JvmClasspath([], [], []), with, with, with, [], []) { Key = key, SourceSets = sets };
    }

    internal static JvmClasspathEntry Uses(JvmSourceSet set, string? path = null) => new(path ?? set.Outputs[0], null, set.Id) { Target = set.Key };

    internal static WorkspaceSnapshot Snapshot(string root, params JvmModule[] modules) => new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle"), Jdk, modules);

    internal static WorkspaceQueries Queries(WorkspaceSnapshot snapshot) =>
        snapshot.Queries.Observing(JvmObserved.Read(snapshot, cancel: TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

    /// <summary>A build of a core, its tests, an app that uses it, two modules whose names read alike as files, and a folder two sets share.</summary>
    internal static WorkspaceSnapshot Opened(string root)
    {
        string In(string name) => Path.Combine(root, name);
        JvmModuleKey core = new(Build(root), ":core"), app = new(Build(root), ":app"), spaced = new(Build(root), ":a b"), dotted = new(Build(root), ":a.b"), own = new(Build(root), ":");
        JvmSourceSet main = Set(In("core"), core, "core:main", "main", 17);
        JvmSourceSet test = Set(In("core"), core, "core:test", "test", 17, Uses(main));
        JvmSourceSet extra = Set(In("core"), core, "core:extra", "extra", 11);
        extra = extra with { Roots = [.. extra.Roots, main.Roots[0]] };
        string library = Path.Combine(root, "libs", "library.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        File.WriteAllBytes(library, []);
        JvmSourceSet uses = Set(In("app"), app, "app:main", "main", 21, Uses(main), new(library, "g:library:1", null), new(In("missing.jar"), "g:missing:1", null));
        return Snapshot(root, Module(core, "core", In("core"), 21, main, test, extra), Module(app, "app", In("app"), 21, uses),
            Module(spaced, "a b", In("a b"), 21, Set(In("a b"), spaced, "a b:main", "main", 21)), Module(dotted, "a.b", In("a.b"), 21, Set(In("a.b"), dotted, "a.b:main", "main", 21)),
            Module(own, ".", root, 21, Set(root, own, ".:main", "main", 21)));
    }

    /// <summary>What a projection says, a line a project and a note, and the problems of a server that has the first in part and knows Java 17.</summary>
    internal static string Said(string root, WorkspaceSnapshot snapshot, JdtProjection made)
    {
        JsonSerializerOptions plain = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        JavaModelApplied applied = new(1, "17", 0, 0, 0, 0, [new(made.Projects[0].Name, null, null, 1, 0, ["it is incomplete"])]);
        IEnumerable<string> lines = made.Projects.Select(project => JsonSerializer.Serialize(project, plain)).Append(JsonSerializer.Serialize(new JdtWorkspaceModel(3, "s", []), plain))
            .Concat(made.Notes).Concat(JvmLanguageClient.Problems(snapshot, made.Projects, applied, 17).Select(problem => problem.Summary));
        return string.Join('\n', lines).Replace("\\\\", "/", StringComparison.Ordinal).Replace('\\', '/').Replace(Path.GetFullPath(root).Replace('\\', '/'), "<root>", StringComparison.Ordinal);
    }

    [Fact]
    public void OneBuildsProjectsAreAsTheBaseMadeThem()
    {
        string root = TestFolders.Create("unlinked-java-");
        try
        {
            WorkspaceSnapshot snapshot = Opened(root);
            string said = Said(root, snapshot, JdtWorkspaceModels.Of(Queries(snapshot)));
            if (Environment.GetEnvironmentVariable("WAYFARER_UNLINKED_DUMP") is { Length: > 0 } dump) File.WriteAllText(Path.Combine(dump, "java.txt"), said);
            else Assert.Equal(AtTheBase, said);
        }
        finally { TestFolders.Delete(root); }
    }
}
