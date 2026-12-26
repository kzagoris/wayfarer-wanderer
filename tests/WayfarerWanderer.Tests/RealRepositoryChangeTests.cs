using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// A real project that stays open while one of its build files is changed and put back, against one opened anew each time: the model held, and what both servers are given of it, are the same.
/// <c>WAYFARER_REPOSITORIES</c> names the folder of clones, as for <see cref="RealRepositoryTests"/>. The build file is put back byte for byte, with its time.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RealRepositoryChangeTests(ITestOutputHelper said)
{
    private static string? Folder => Environment.GetEnvironmentVariable("WAYFARER_REPOSITORIES");

    public static bool Runs => Folder is { Length: > 0 } folder && Directory.Exists(folder);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string WithOption(string repository, string text) => repository == "jadx"
        ? text + "\ntasks.withType<JavaCompile>().configureEach { options.compilerArgs.add(\"-parameters\") }\n"
        : text.Replace("</project>", "<build><plugins><plugin><groupId>org.apache.maven.plugins</groupId><artifactId>maven-compiler-plugin</artifactId><configuration><release>11</release></configuration></plugin></plugins></build></project>", StringComparison.Ordinal);

    /// <summary>What each server is given of a model.</summary>
    private static async Task<(string Java, string Kotlin)> GivenAsync(WorkspaceHold hold, string root, string state)
    {
        string java = JsonSerializer.Serialize(JdtWorkspaceModels.Of([.. hold.Owners.Select(owner => new JdtOwner(owner.Snapshot.Queries.Observing(JvmObserved.Read(owner.Snapshot)), owner.Name))]));
        using KotlinWorkspaceExport export = new(root, state);
        KotlinWritten written = await export.WriteAsync(hold, cancel: Cancel);
        // A project without Kotlin is given to no Kotlin server, for a reason that is the same.
        return (java, written.Written ? await File.ReadAllTextAsync(export.File, Cancel) : written.Why ?? "");
    }

    [Theory(SkipUnless = nameof(Runs), Skip = "Set WAYFARER_REPOSITORIES to a folder of clones.")]
    [InlineData("jadx", "jadx-core/build.gradle.kts", ":jadx-core")]
    [InlineData("dubbo", "dubbo-common/pom.xml", "dubbo-common/pom.xml")]
    public async Task AModelHeldThroughChangesIsThatOfOneOpenedAnew(string repository, string changes, string module)
    {
        string root = PathNames.Canonical(Path.Combine(Folder!, repository));
        if (!Directory.Exists(root)) Assert.Skip($"{root} is not there.");
        string state = TestFolders.Create("wwc-"), file = Path.Combine(root, changes);
        ReloadMeasurementTests.EditedFile edited = new(file);
        int opened = 0;
        LinkedImports Open() => new(root, () => new ProjectHostImporter(), Path.Combine(Directory.CreateDirectory(Path.Combine(state, $"open{++opened}")).FullName, WorkspaceModelCache.FileName), TimeSpan.FromHours(1));
        WorkspaceTrust.Trust(root);
        try
        {
            await using LinkedImports held = Open();
            Stopwatch clock = Stopwatch.StartNew();
            WorkspaceSnapshot first = (await held.OpenAsync(Cancel))!;
            said.WriteLine($"{repository}: {first.Modules.Count} modules, opened in {clock.Elapsed.TotalSeconds:F1} s");
            Assert.NotEmpty(first.Modules);
            string text = File.ReadAllText(file);

            // Holds what is held to a workspace opened anew, and answers what the servers are given of it.
            async Task<(string Java, string Kotlin)> SameAnewAsync()
            {
                await using LinkedImports anew = Open();
                WorkspaceSnapshot clean = (await anew.OpenAsync(Cancel))!, now = held.Snapshot!;
                Assert.NotSame(clean, now);
                Assert.Equal([], WorkspaceChangeImportTests.Named(WorkspaceChanges.Between(clean, now)));
                Assert.True(EffectiveContexts.FirstDivergence(EffectiveContexts.Of(clean), EffectiveContexts.Of(now)) is null, "the contexts differ from those of one opened anew");
                (string Java, string Kotlin) given = await GivenAsync(held.Hold()!, root, Path.Combine(state, "held")), other = await GivenAsync(anew.Hold()!, root, Path.Combine(state, "anew"));
                Assert.True(given.Java == other.Java, "the Java server's projects differ");
                Assert.True(given.Kotlin == other.Kotlin, "the Kotlin server's workspace differs");
                return given;
            }

            clock.Restart();
            Assert.Same(first, await held.ImportAsync(Cancel));
            said.WriteLine($"read again in {clock.Elapsed.TotalSeconds:F1} s, the same");
            (string Java, string Kotlin) before = await SameAnewAsync();
            WorkspaceSnapshot last = first;
            foreach ((string what, string becomes, WorkspaceChangeKinds kind) in new[]
            {
                ("a compiler option", WithOption(repository, text), WorkspaceChangeKinds.Settings),
                ("a dependency", ReloadMeasurementTests.WithDependency(repository, text), WorkspaceChangeKinds.CompileDependencies),
            })
            {
                Assert.False(text == becomes, "the build file is as it was");
                edited.Write(becomes);
                WorkspaceSnapshot now = (await held.ImportAsync(Cancel))!;
                Assert.NotSame(last, now);
                WorkspaceChanges named = WorkspaceChanges.Between(first, now);
                string[] lines = WorkspaceChangeImportTests.Named(named);
                said.WriteLine($"{what}: {lines.Length} parts\n  {string.Join("\n  ", lines.Take(12))}");
                Assert.Equal(WorkspaceOwnerChanges.None, named.Owner);
                Assert.Contains(kind == WorkspaceChangeKinds.Settings ? named.Compilations.Changed.Select(one => (one.Key.Module.Path, one.Kinds)) : named.SourceSets.Changed.Select(one => (one.Key.Module.Path, one.Kinds)),
                    one => one.Path == module && one.Kinds.HasFlag(kind));
                Assert.False(before.Java == (await SameAnewAsync()).Java, "the Java server's projects are as they were");
                last = now;
            }
            edited.PutBack();
            Assert.NotSame(last, await held.ImportAsync(Cancel));
            Assert.Equal([], WorkspaceChangeImportTests.Named(WorkspaceChanges.Between(first, held.Snapshot!)));
            Assert.True(EffectiveContexts.FirstDivergence(EffectiveContexts.Of(first), EffectiveContexts.Of(held.Snapshot!)) is null, "the contexts are not as they were at first");
            Assert.True(before == await SameAnewAsync(), "the servers are not given what they had at first");
        }
        finally
        {
            try { edited.PutBack(); }
            finally
            {
                await ProjectHosts.ReleaseAsync(root);
                WorkspaceTrust.TakeBack(root);
                TestFolders.Delete(state);
            }
        }
    }

    /// <summary>What somebody else wrote into a file that a test edits stays, before the next edit and before it is put back, and the test says so. Left alone it is put back with its time.</summary>
    [Theory]
    [InlineData("write")]
    [InlineData("put back")]
    [InlineData("nothing")]
    public void AnEditOfSomebodyElseIsLeftAlone(string before)
    {
        string folder = TestFolders.Create("wwc-"), file = Path.Combine(folder, "pom.xml");
        try
        {
            DateTime time = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.WriteAllText(file, "at first");
            File.SetLastWriteTimeUtc(file, time);
            ReloadMeasurementTests.EditedFile edited = new(file);
            edited.Write("the test's");
            Assert.Equal("the test's", File.ReadAllText(file));
            if (before == "nothing")
            {
                edited.PutBack();
                Assert.Equal(("at first", time), (File.ReadAllText(file), File.GetLastWriteTimeUtc(file)));
                return;
            }
            File.WriteAllText(file, "a person's");
            InvalidOperationException told = Assert.Throws<InvalidOperationException>(() => { if (before == "write") edited.Write("the test's again"); else edited.PutBack(); });
            Assert.Contains("somebody else", told.Message, StringComparison.Ordinal);
            Assert.Equal("a person's", File.ReadAllText(file));
        }
        finally { TestFolders.Delete(folder); }
    }
}
