using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using static WayfarerWanderer.Tests.UnlinkedJavaModelTests;

namespace WayfarerWanderer.Tests;

/// <summary>The Kotlin server's file of one build, to the byte as the code before linked builds (4fb74d1c) wrote it, and what that said of it: that code wrote
/// <c>UnlinkedKotlinModelTests.Base.cs</c>, by this very test.</summary>
public sealed partial class UnlinkedKotlinModelTests
{
    /// <summary>A set of Java and Kotlin with its folders on disk.</summary>
    internal static JvmSourceSet KotlinSet(string folder, JvmModuleKey module, string id, string name, int level, params JvmClasspathEntry[] uses)
    {
        JvmSourceSet java = Set(folder, module, id, name, level, uses);
        string sources = Directory.CreateDirectory(Path.Combine(folder, "src", name, "kotlin")).FullName;
        return java with
        {
            Roots = [.. java.Roots, new(sources, java.IsTest ? JvmSourceKind.TestKotlin : JvmSourceKind.MainKotlin)], Outputs = [.. java.Outputs, Path.Combine(folder, "build", "classes", "kotlin", name)],
        };
    }

    internal static JvmCompilation Compile(JvmSourceSet set, JvmKotlinSettings? settings) =>
        new(new(set.Key.Module, "compile" + set.Name), "kotlin", "jvm", set.IsTest, [set.Key]) { Kotlin = settings };

    /// <summary>A module whose JDK is a folder there is.</summary>
    internal static JvmModule With(JvmModule module, string jdk, params JvmCompilation[] compilations)
    {
        Directory.CreateDirectory(jdk);
        JvmToolchain with = module.CompileToolchain with { Home = jdk };
        return module with { ImportToolchain = with, CompileToolchain = with, Compilations = compilations };
    }

    internal static string FileAt(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    /// <summary>A build of a core with its tests, an app that uses it, two files of one library's name and one that is not there, a module of Java alone, two whose names read alike,
    /// two JDKs of one version, a folder that two sets have, and an option that may be a secret.</summary>
    internal static IReadOnlyList<JvmModule> OpenedKotlin(string root)
    {
        string In(string name) => Path.Combine(root, name);
        JvmModuleKey core = new(Build(root), ":core"), app = new(Build(root), ":app"), java = new(Build(root), ":java"), spaced = new(Build(root), ":a b"), dotted = new(Build(root), ":a.b");
        JvmSourceSet main = KotlinSet(In("core"), core, "core:main", "main", 17), test = KotlinSet(In("core"), core, "core:test", "test", 17, Uses(main));
        JvmSourceSet plain = Set(In("java"), java, "java:main", "main", 17, Uses(main));
        plain = plain with { Roots = [.. plain.Roots, main.Roots[1]] };
        JvmSourceSet uses = KotlinSet(In("app"), app, "app:main", "main", 21, new(FileAt(Path.Combine(root, "one", "library.jar")), "g:library:1", null), Uses(main), Uses(plain),
            new(FileAt(Path.Combine(root, "two", "library.jar")), "g:library:1", null), new(In("missing.jar"), "g:missing:1", null), new(FileAt(Path.Combine(root, "one", "plain.jar")), null, null));
        JvmSourceSet space = KotlinSet(In("a b"), spaced, "a b:main", "main", 21), dot = KotlinSet(In("a.b"), dotted, "a.b:main", "main", 21);
        JvmKotlinSettings settings = new() { PluginVersion = "2.4.20", JvmTarget = "17" };
        return
        [
            With(Module(core, "core", In("core"), 21, main, test), In("jdk"), Compile(main, settings with { LanguageVersion = "2.1", PluginClasspath = [In("plugin.jar")], PluginOptions = [new("p", "k", "v"), new("p", "password", "hunter2")] }),
                Compile(test, settings with { Friends = [new(main.Outputs[1], [main.Key])] })),
            With(Module(app, "app", In("app"), 21, uses), In("jdk"), Compile(uses, settings with { JvmTarget = "21", OptIn = ["a.A"], Progressive = true })),
            With(Module(java, "java", In("java"), 21, plain), In("jdk-other")),
            With(Module(spaced, "a b", In("a b"), 21, space), In("jdk"), Compile(space, null)), With(Module(dotted, "a.b", In("a.b"), 21, dot), In("jdk"), Compile(dot, settings)),
        ];
    }

    /// <summary>The file's text and the gaps, with no word of where the project lies.</summary>
    private static string Said(string root, string file, KotlinWritten written)
    {
        string text = File.ReadAllText(file) + "\n" + string.Join('\n', written.Projection!.Gaps) + "\n" + string.Join('\n', written.Projection.Awaited.Select(one => one.Path));
        foreach (string place in new[] { PathNames.Canonical(root), Path.GetFullPath(root) }.Distinct())
            foreach (string spelled in new[] { PathNames.Slashed(place), place })
            {
                // The compiler's arguments are JSON in a string of the JSON.
                string once = JsonEncodedText.Encode(spelled).ToString(), twice = JsonEncodedText.Encode(once).ToString();
                text = text.Replace(twice, "<root>", StringComparison.Ordinal).Replace(once, "<root>", StringComparison.Ordinal).Replace(spelled, "<root>", StringComparison.Ordinal);
            }
        return HashInAName().Replace(text, "~<hash>").Replace('\\', '/');
    }

    [GeneratedRegex("~[0-9a-f]{8}")]
    private static partial Regex HashInAName();

    [Theory]
    [InlineData(JvmBuildSystem.Gradle)]
    [InlineData(JvmBuildSystem.Maven)]
    public Task OneBuildsFileIsAsTheBaseWroteIt(JvmBuildSystem system) => KotlinExportWritingTests.InAsync(async project =>
    {
        project.Models.As = made => made with { BuildSystem = system, Modules = OpenedKotlin(made.Root) };
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        KotlinWritten written = await export.WriteAsync(await project.ImportAsync(), cancel: TestContext.Current.CancellationToken);
        Assert.True(written.Written, written.Why);
        string said = Said(project.Root, export.File, written);
        if (Environment.GetEnvironmentVariable("WAYFARER_UNLINKED_DUMP") is { Length: > 0 } dump) await File.WriteAllTextAsync(Path.Combine(dump, $"kotlin-{system}.txt"), said, TestContext.Current.CancellationToken);
        else Assert.Equal(AtTheBase[system.ToString()], said);
    });
}
