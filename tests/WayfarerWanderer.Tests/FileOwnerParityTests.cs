using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What each file of the fixtures is of, before the editor, the Tests window, the Explorer and an agent's tools asked it of one read and
/// after: every file of the build, and one in each folder it writes to or may have, there or not. The rules they had are kept here.
/// <c>WAYFARER_OWNER_DUMP</c> names a folder to write both to, to be compared with those of another revision.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FileOwnerParityTests
{
    private static readonly string? To = Environment.GetEnvironmentVariable("WAYFARER_OWNER_DUMP");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Each fixture with the project's level Project Structure showed, the first module's, and the one it shows now.</summary>
    public static TheoryData<string, int?, int?, string?> Fixtures => new()
    {
        { "maven", 17, 17, null },
        // The root project has no Java, and no level.
        { "gradle", null, 24, null },
        { "maven-layouts", 8, null, "Mixed: core 8 and app 22" },
        { "gradle-layouts", null, null, "Mixed: app 22 and core 8" },
        { "idea/course", 25, 25, null }, { "idea/multi", 17, 17, null }, { "idea/library", 21, 21, null }, { "idea/forms", 17, 17, null },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task AFixturesFilesAreOfWhatTheyWere(string fixture, int? first, int? level, string? mixed)
    {
        string root = WorkspaceImportTests.Copy(fixture);
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, Cancel);
            string[] files = [.. FilesOf(snapshot).Order(StringComparer.Ordinal)];
            string Said(string path) => PathNames.Slashed(Path.GetRelativePath(root, path));
            ExplorerTree tree = new();
            tree.Take(snapshot);
            string[] early = [.. files.Select(file => Target(JvmTarget.OfFile(snapshot, file)))];
            Assert.NotNull(await snapshot.PrepareQueriesAsync(Cancel));
            List<string> lines = [];
            foreach ((string file, string before) in files.Zip(early))
                lines.Add($"{Said(file)} | by folder {ByFolder(snapshot, file)?.Id ?? "-"} | target {Target(JvmTarget.OfFile(snapshot, file))} | before the answers {before} | output {tree.IsOutput(file)}");
            foreach (JvmModule module in snapshot.Modules)
            {
                lines.Add($"{module.Id} level {module.CompileToolchain.LanguageVersion?.ToString() ?? "-"} of {string.Join(", ", module.Compilations.Select(one => $"{one.Key.Name} {one.Options?.Level?.ToString() ?? "-"}"))}");
                lines.AddRange(Dependencies(module).Select(uses => $"{module.Id} uses {uses}"));
            }
            Assert.Empty(Different(snapshot, files).Select(Said));
            // The set each file was shown and run of, by the rule as it was at a114010d: the same is shown, and run of it unless it is in no set or a pattern leaves it out,
            // which was run of the main set, or of the set all the same, and is now refused.
            Assert.Empty(files.Zip(early).Where(at => at.Second != Target(OldTarget(snapshot, at.First).Shown)).Select(at => Said(at.First)));
            Assert.Empty(files.Where(file => Target(JvmTarget.OfFile(snapshot, file)) != Target(OldTarget(snapshot, file).Shown)).Select(Said));
            string[] refused = [.. files.Where(file => JvmTarget.ForFile(snapshot, file).Target is null && OldTarget(snapshot, file).Run is not null)];
            Assert.Equal(files.Where(file => JvmFileOwners.Of(snapshot, file) is { Module: not null } of && (of.All.Count == 0 || of.IsLeftOut)).Select(Said), refused.Select(Said));
            Assert.NotEmpty(refused);
            Assert.Empty(files.Except(refused).Where(file => Target(JvmTarget.ForFile(snapshot, file).Target) != Target(OldTarget(snapshot, file).Run)).Select(Said));
            foreach (JvmModule module in snapshot.Modules)
            {
                Assert.Equal(Dependencies(module), JvmProjectStructure.Dependencies(module).Select(uses => $"{(uses.Runtime ? "RUNTIME" : "COMPILE")} {(uses.IsModule ? "module" : "library")} {uses.Name}"));
                Assert.Equal((module.Id, module.CompileToolchain.LanguageVersion), (module.Id, JvmProjectStructure.LanguageLevel(module)));
            }
            if (snapshot.Modules[0].SourceSets.Count > 0) Assert.Equal(first, snapshot.Modules[0].CompileToolchain.LanguageVersion);
            Assert.Equal((level, mixed), (JvmProjectStructure.LanguageLevel(snapshot), JvmProjectStructure.MixedLevels(snapshot)));
            if (To is not null) await File.WriteAllLinesAsync(Path.Combine(Directory.CreateDirectory(To).FullName, fixture.Replace('/', '-') + ".txt"), lines, Cancel);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    /// <summary>The files of a build's folder, and a source, a resource and a text in each folder the model names and beside its modules.</summary>
    private static IEnumerable<string> FilesOf(WorkspaceSnapshot snapshot) =>
        Directory.EnumerateFiles(snapshot.Root, "*", SearchOption.AllDirectories)
            .Concat(snapshot.Modules.SelectMany(module => module.SourceSets.SelectMany(set => set.Roots.Select(one => one.Path).Concat(set.Outputs)
                    .Concat(set.Generators.Select(one => one.Path)).Concat(set.Languages.SelectMany(one => one.Folders)).Append(set.Compiler?.GeneratedSources).OfType<string>())
                .Append(module.Root).Append(Path.Combine(module.Root, "build")).Append(Path.Combine(module.Root, "target")))
                .SelectMany(folder => new[] { "demo/Asked.java", "demo/Asked.kt", "asked.properties" }.Select(name => Path.GetFullPath(Path.Combine(folder, name)))))
            .Append(Path.GetFullPath(Path.Combine(snapshot.Root, "..", "elsewhere", "Asked.java")))
            .Distinct(PathNames.Comparer);

    /// <summary>The files whose module is another than it was by the old rule, or whose set is another than the one it would be run of. A file in no set, which was
    /// run of the main one, is said to be in none.</summary>
    private static IEnumerable<string> Different(WorkspaceSnapshot snapshot, IEnumerable<string> files) => files.Where(file =>
        JvmFileOwners.Of(snapshot, file) is var now && (now.Module != ByFolder(snapshot, file) || now.First is { } owner && (owner.Module.Key, owner.Set?.Key) != (JvmTarget.OfFile(snapshot, file)!.Module, JvmTarget.OfFile(snapshot, file)!.Set)));

    private static string Target((JvmModule Module, JvmSourceSet? Set)? target) => target is not { } at ? "-" : $"{at.Module.Id}:{at.Set?.Name ?? "-"}";

    /// <summary>The set a file was shown as of, and the one it was run of, null where two had it alike or none: the rule of <c>JvmTarget.OfFile</c> and <c>ForFile</c> as
    /// it was, by the folders of the sets.</summary>
    private static ((JvmModule Module, JvmSourceSet? Set)? Shown, (JvmModule Module, JvmSourceSet? Set)? Run) OldTarget(WorkspaceSnapshot snapshot, string path)
    {
        static IEnumerable<string> FoldersOf(JvmModule module, JvmSourceSet set) =>
            set.Roots.Select(root => root.Path).Concat(set.Languages.SelectMany(language => language.Folders)).Concat(set.Generators.Select(generator => generator.Path))
                .Append(set.Compiler?.GeneratedSources).Append(GeneratedRoots.SourceOutput(module, set.Compiler)).OfType<string>().Select(Path.GetFullPath);
        bool Compiles(JvmModule module, JvmSourceSet set, string folder) => JvmLanguageSession.LanguageOf(path) is { } language
            && Path.GetRelativePath(folder, path).Replace('\\', '/') is var relative && module.Compilations.Any(one => one.Language == language && one.Sets.Contains(set.Key)
                && AntPatterns.Takes(relative, AntPatterns.Normalized(one.Options?.Includes), AntPatterns.Normalized(one.Options?.Excludes)));
        (JvmModule Module, JvmSourceSet Set, bool Compiled, int Depth)[] held = [.. snapshot.Modules.SelectMany(module => module.SourceSets.SelectMany(set => FoldersOf(module, set).Select(folder => (module, set, folder))))
            .Where(at => PathNames.Within(path, at.folder)).Select(at => (at.module, at.set, Compiled: Compiles(at.module, at.set, at.folder), Depth: Path.TrimEndingDirectorySeparator(at.folder).Length))
            .OrderByDescending(at => at.Compiled).ThenByDescending(at => at.Depth).ThenBy(at => at.set.Key.Name == "main" ? 0 : at.set.IsTest ? 2 : 1)
            .ThenBy(at => $"{at.module.Key.Build.Root}\n{at.module.Key.Path}\n{at.set.Key.Name}", StringComparer.Ordinal).DistinctBy(at => (at.module.Key, at.set.Key))];
        if (held.Length == 0)
        {
            JvmModule? around = snapshot.Modules.Where(module => PathNames.Within(path, module.Root)).MaxBy(module => module.Root.Length);
            (JvmModule, JvmSourceSet?)? main = around is null ? null : (around, around.SourceSets.FirstOrDefault(set => set.Key.Name == "main"));
            return (main, main);
        }
        (JvmModule, JvmSourceSet?) first = (held[0].Module, held[0].Set);
        return (first, held.Count(one => (one.Compiled, one.Depth) == (held[0].Compiled, held[0].Depth)) > 1 ? null : first);
    }

    private static string Target(JvmTarget? target) => target is null ? "-" : $"{target.Of.Id}:{target.Set?.Name ?? "-"}";

    /// <summary>The rule the editor, the Tests window and the menus had: the deepest module whose folder is around the file.</summary>
    private static JvmModule? ByFolder(WorkspaceSnapshot snapshot, string path) => snapshot.Modules
        .Where(module => PathNames.IsUnder(path, module.Root)).OrderByDescending(module => module.Root.Length).FirstOrDefault();

    /// <summary>The dependencies Project Structure listed of a module.</summary>
    private static IEnumerable<string> Dependencies(JvmModule module)
    {
        JvmSourceSet? main = module.SourceSet("main");
        static string Name(JvmClasspathEntry entry) => $"{(entry.ModuleRef is not null ? "module" : "library")} {entry.Coordinates ?? entry.ModuleRef ?? Path.GetFileName(entry.Path)}";
        return (main?.CompileClasspath ?? []).Select(entry => $"COMPILE {Name(entry)}").Concat((main?.RuntimeClasspath ?? [])
            .Where(entry => main!.CompileClasspath.All(one => !PathNames.Same(one.Path, entry.Path)) && entry.ModuleRef != module.Id + ":main").Select(entry => $"RUNTIME {Name(entry)}"));
    }
}
