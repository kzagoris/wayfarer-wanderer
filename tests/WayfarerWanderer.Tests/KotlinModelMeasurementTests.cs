using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How long the Kotlin server takes until it first goes to the right declaration, importing the build itself and given Wayfarer's model. The IDE's own
/// import is in neither, as it is made either way: both copies have it, with what it leaves in the project and in the build tool's daemon, and the host it ran in
/// is let go before the clock starts. Making and writing the model is in the new. Each trial is of new copies, which the server has never seen (it keeps an index
/// by the project's path), opened cold and then again, the two in turn first.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinModelMeasurementTests
{
    /// <summary>What to measure: <c>gradle</c>, <c>maven</c>, or a folder to copy with a Kotlin file of it, a line, a word there and the file that declares it, apart by bars.</summary>
    private const string Variable = "WAYFARER_KOTLIN_MEASURE";

    /// <summary>How many pairs are kept: three, unless this says another number, for a script that takes turns with another version.</summary>
    private static int Trials => int.TryParse(Environment.GetEnvironmentVariable(Variable + "_TRIALS"), out int asked) && asked > 0 ? asked : 3;

    /// <summary>Whether Wayfarer's model alone is measured, for a comparison of two versions: the server's own import is the same in both, and not every server can make it.</summary>
    private static bool IsAlone => Environment.GetEnvironmentVariable(Variable + "_ALONE") is { Length: > 0 };

    public static bool HasProject => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 };

    private sealed record Opening(string Import, string State, int Trial, double Seconds, double? Problems);

    [Fact(SkipUnless = nameof(HasProject), Skip = "Set " + Variable + " to measure how soon the Kotlin server answers.")]
    public async Task TheServersOwnImportAgainstWayfarersModel()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string[] asked = Environment.GetEnvironmentVariable(Variable)!.Split('|');
        string name = asked.Length == 1 ? asked[0] : Path.GetFileName(asked[0]);
        (string file, int line, string word, string declared) = asked.Length == 1 ? (KotlinExportProjects.Main, 7, "Pub", "lib/src/main/kotlin/lib/Lib.kt") : (asked[1], int.Parse(asked[2], System.Globalization.CultureInfo.InvariantCulture), asked[3], asked[4]);
        List<Opening> openings = [];
        using KotlinCountedRepository repository = new();
        // One more, not kept: what the machine and the build tool's daemon have to warm is no trial's.
        for (int trial = 0; trial <= Trials; trial++)
        {
            foreach (bool isNew in IsAlone ? [true] : trial % 2 == 0 ? new[] { true, false } : [false, true])
            {
                string root = asked.Length == 1 ? KotlinExportProjects.Create(name, repository, "wayfarer-measure-") : Copy(asked[0]), state = TestFolders.Create("wayfarer-measure-state-");
                WorkspaceTrust.Trust(root);
                try
                {
                    using WorkspaceImportSession session = new(new ProjectHostImporter());
                    await session.RefreshAsync(root, cancel);
                    await session.WhenPreparedAsync();
                    await ProjectHosts.ReleaseAsync(root);
                    foreach (string opening in new[] { "cold", "warm" })
                    {
                        Stopwatch clock = Stopwatch.StartNew();
                        using KotlinWorkspaceExport? export = isNew ? new(root) : null;
                        KotlinWritten? written = export is null ? null : await export.WriteAsync(session.Hold()!, cancel: cancel);
                        Assert.True(written?.Written != false, written?.Why);
                        long size = export is null ? 0 : new FileInfo(export.File).Length, wrote = clock.ElapsedMilliseconds;
                        await using KotlinModelServer server = await KotlinModelServer.StartAsync(root, export?.Folder, state, written?.Revision ?? 0, cancel);
                        string path = Path.Combine(root, file);
                        await server.EditAsync(path, await File.ReadAllTextAsync(path, cancel), cancel);
                        // The same word of both: the model an earlier session left may answer before the import is done.
                        await Wait.UntilAsync(() => server.HasImported, "the server's import", () => server.Said, TimeSpan.FromMinutes(5));
                        while (!(await server.DeclaredAsync(path, line, word, cancel)).Contains(declared, StringComparison.Ordinal))
                        {
                            Assert.True(clock.Elapsed < TimeSpan.FromMinutes(6), server.Said);
                            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "between asks of the language server", cancel);
                        }
                        double seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
                        // The type that is wrong in the project made for this, which says that the file was checked. A copy of another has no known error.
                        double? problems = null;
                        if (asked.Length == 1)
                        {
                            while ((await server.PullAsync(path, cancel))?.Contains(new(11, KotlinExportProjects.WrongType)) != true)
                            {
                                Assert.True(clock.Elapsed < TimeSpan.FromMinutes(6), server.Said);
                                await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "between asks of the language server", cancel);
                            }
                            problems = Math.Round(clock.Elapsed.TotalSeconds, 1);
                        }
                        if (trial > 0) openings.Add(new(isNew ? "Wayfarer's" : "its own", opening, trial, seconds, problems));
                        TestContext.Current.TestOutputHelper?.WriteLine($"{trial} {(isNew ? "new" : "old")} {opening} declaration {seconds} s, problems {problems} s, model {size / 1024} KB in {wrote} ms, evaluated {(File.Exists(Path.Combine(root, KotlinExportProjects.Settings)) ? File.ReadAllLines(Path.Combine(root, KotlinExportProjects.Settings)).Length : repository.Asked)}, started \"{server.Started}\"");
                    }
                }
                finally
                {
                    WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
                    TestFolders.Delete(root);
                    TestFolders.Delete(state);
                }
            }
        }
        string report = Path.Combine(Repo.Root, "artifacts", "workspace-model", $"kotlin-model-{name}.json");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new { name, server = Path.GetFileName(JvmLanguageServers.KotlinHome()), openings }, new JsonSerializerOptions { WriteIndented = true }), cancel);
        foreach (IGrouping<string, Opening> kind in openings.GroupBy(one => $"{one.State}, {one.Import}"))
        {
            foreach ((string what, double[] all) in new[] { ("declaration", kind.Select(one => one.Seconds).Order().ToArray()), ("problems", kind.Select(one => one.Problems).OfType<double>().Order().ToArray()) })
                if (all.Length > 0) TestContext.Current.TestOutputHelper?.WriteLine($"{name} {kind.Key}, {what}: median {all[all.Length / 2]:0.0} s, {all[0]:0.0} to {all[^1]:0.0} s");
        }
    }

    private static string Copy(string source)
    {
        string root = TestFolders.Create("wayfarer-measure-");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is ".git" or "build" or ".gradle" or ".kotlin" or "target")) continue;
            string to = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        // The copy says how often its settings are evaluated, as the project made for this does.
        string settings = Path.Combine(root, "settings.gradle.kts");
        if (File.Exists(settings)) File.AppendAllText(settings, $"\nrootDir.resolve(\"{KotlinExportProjects.Settings}\").appendText(\"once\\n\")\n");
        return root;
    }
}
