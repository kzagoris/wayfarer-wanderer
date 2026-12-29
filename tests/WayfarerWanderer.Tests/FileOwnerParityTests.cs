using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What each file of the fixtures is of, against what is kept in <c>fixtures/jvm/file-owners</c>: every file of the build, and one in each folder it writes to or may have,
/// there or not. The pins were made while the rules that the editor, the Tests window, the Explorer and an agent's tools had each for themselves were still asked beside them and said the same.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FileOwnerParityTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Each fixture with the project's level Project Structure showed, the first module's, and the one it shows now.</summary>
    public static TheoryData<string, int?, int?, string?> Fixtures => new()
    {
        { "maven", 17, 17, null },
        // The root project has no Java, and no level.
        { "gradle", null, null, null },
        { "maven-layouts", 8, null, "Mixed: core 8 and app 22" },
        { "gradle-layouts", null, null, "Mixed: app 22 and core 8" },
        { "idea/course", 25, 25, null }, { "idea/multi", 17, 17, null }, { "idea/library", 21, 21, null }, { "idea/forms", 17, 17, null },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public Task AFixturesFilesAreOfWhatTheyWere(string fixture, int? first, int? level, string? mixed) => SameAsync(WorkspaceImportTests.Copy(fixture), fixture, first, level, mixed);

    /// <summary>gradle-layouts whole, whichever JDKs are here: a copy that asks for one that is.</summary>
    [Fact]
    public Task TheLayoutsFilesAreOfWhatTheyAreWhereTheirJdkIsHere()
    {
        (string root, int java) = GradleLayouts.CopyForAJdkThatIsHere();
        return SameAsync(root, GradleLayouts.Whole, null, java, null);
    }

    private static async Task SameAsync(string root, string fixture, int? first, int? level, string? mixed)
    {
        string[] own = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)];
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
            // The same is shown before the snapshot's answers are made and by them; a file in no set, or one that a pattern leaves out, is shown and not run.
            Assert.Empty(files.Zip(early).Where(at => at.Second != Target(JvmTarget.OfFile(snapshot, at.First))).Select(at => Said(at.First)));
            string[] inNone = [.. files.Where(file => JvmFileOwners.Of(snapshot, file) is { Module: not null } of && (of.All.Count == 0 || of.IsLeftOut))];
            Assert.NotEmpty(inNone);
            Assert.Empty(inNone.Where(file => JvmTarget.ForFile(snapshot, file).Target is not null).Select(Said));
            foreach (JvmModule module in snapshot.Modules)
                Assert.Equal((module.Id, module.CompileToolchain.LanguageVersion), (module.Id, JvmProjectStructure.LanguageLevel(module)));
            if (snapshot.Modules[0].SourceSets.Count > 0) Assert.Equal(first, snapshot.Modules[0].CompileToolchain.LanguageVersion);
            // Both Java modules in gradle inherit the daemon's level.
            if (fixture == "gradle") level = TestRun.GradleJava;
            Assert.Equal((level, mixed), (JvmProjectStructure.LanguageLevel(snapshot), JvmProjectStructure.MixedLevels(snapshot)));
            // What the build tool writes for itself as it is asked differs by its version: the folder it writes to is asked of by a file that is always asked.
            string[] pinned = [.. files.Zip(early).Where(at => own.Contains(at.First, PathNames.Comparer) || Path.GetFileNameWithoutExtension(at.First) is "Asked" or "asked").Select(at =>
            {
                JvmFileOwners of = JvmFileOwners.Of(snapshot, at.First);
                return $"{Said(at.First)} | of {of.Module?.Id ?? "-"} set {of.First?.Set?.Name ?? "-"} | shown {Target(JvmTarget.OfFile(snapshot, at.First))} | before the answers {at.Second} "
                    + $"| run {Target(JvmTarget.ForFile(snapshot, at.First).Target)} | output {tree.IsOutput(at.First)}";
            }).Order(StringComparer.Ordinal)];
            string[] used = [.. snapshot.Modules.SelectMany(module => JvmProjectStructure.Dependencies(module)
                .Select(uses => $"{module.Id} uses {(uses.Runtime ? "RUNTIME" : "COMPILE")} {(uses.IsModule ? "module" : "library")} {uses.Name}"))];
            if (fixture == GradleLayouts.Whole) GradleLayouts.IsWhole(root, snapshot);
            // What it holds goes by the machine's JDKs: kept for a machine without Java 8, and checked by what is expected of it on one that has both.
            if (fixture == GradleLayouts.Fixture)
            {
                if (!GradleLayouts.LacksJava8Alone(root, snapshot)) return;
                fixture = GradleLayouts.WithoutJava8;
            }
            JvmPins.Same("file-owners", fixture, root, [.. pinned, .. used]);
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
                .Append(module.Root).Append(Path.Combine(module.Root, "build")).Append(Path.Combine(module.Root, "target")).Append(Path.Combine(module.Root, ".gradle")))
                .SelectMany(folder => new[] { "demo/Asked.java", "demo/Asked.kt", "asked.properties" }.Select(name => Path.GetFullPath(Path.Combine(folder, name)))))
            .Append(Path.GetFullPath(Path.Combine(snapshot.Root, "..", "elsewhere", "Asked.java")))
            .Distinct(PathNames.Comparer);

    private static string Target(JvmTarget? target) => target is null ? "-" : $"{target.Of.Id}:{target.Set?.Name ?? "-"}";
}
