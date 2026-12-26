using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// How long an open project takes from an import that was accepted until all has settled: its answers made, and both language servers, by hand, given its model or left alone.
/// One trial: <c>WAYFARER_MEASURE_RELOAD</c> names a clone, <c>jadx</c> or <c>dubbo</c>, and <c>WAYFARER_MEASURE_OUT</c> the file that gets a line of JSON.
/// The clone's build file is put back byte for byte, with its time. It uses only what the version before incremental reloads has too, so that it can be copied there and compared.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class ReloadMeasurementTests(ITestOutputHelper said)
{
    private static string? Clone => Environment.GetEnvironmentVariable("WAYFARER_MEASURE_RELOAD");

    public static bool Runs => Clone is { Length: > 0 } folder && Directory.Exists(folder);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What the comparison of two models and the look at the disk take by themselves, in a version that has them.</summary>
    static partial void Alone(WorkspaceSnapshot last, WorkspaceSnapshot next, Dictionary<string, object> report);

    /// <summary>The build file of a clone that is changed.</summary>
    internal static string FileOf(string repository) => repository == "jadx" ? "jadx-core/build.gradle.kts" : "dubbo-common/pom.xml";

    /// <summary>The build file with one dependency more: a library that is there wherever a build runs, as one that is not is given to no server.</summary>
    internal static string WithDependency(string repository, string text)
    {
        if (repository == "jadx") return text + "\ndependencies { implementation(files(System.getProperty(\"java.home\") + \"/lib/jrt-fs.jar\")) }\n";
        const string Uses = "<dependencies>";
        int at = text.IndexOf(Uses, StringComparison.Ordinal) + Uses.Length;
        return text.Insert(at, "<dependency><groupId>local</groupId><artifactId>one-more</artifactId><version>1</version><scope>system</scope><systemPath>${java.home}/lib/jrt-fs.jar</systemPath></dependency>");
    }

    /// <summary>A file of somebody else's that a test edits and puts back. Before each write it must hold what the test last had there: else it is left as it is, and the test fails saying so.</summary>
    internal sealed class EditedFile(string path)
    {
        private readonly byte[] first = File.ReadAllBytes(path);
        private readonly DateTime time = File.GetLastWriteTimeUtc(path);
        private byte[]? last;

        public void Write(string text) => Put(System.Text.Encoding.UTF8.GetBytes(text));

        /// <summary>As it was, with its time; nothing where the test wrote nothing since.</summary>
        public void PutBack()
        {
            if (last is null) return;
            Put(first);
            File.SetLastWriteTimeUtc(path, time);
            last = null;
        }

        private void Put(byte[] next)
        {
            byte[] mine = last ?? first;
            // Nobody writes between the look and the write.
            using FileStream stream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            byte[] now = new byte[mine.Length];
            if (stream.Length != mine.Length || stream.ReadAtLeast(now, now.Length, throwOnEndOfStream: false) != now.Length || !now.AsSpan().SequenceEqual(mine))
                throw new InvalidOperationException($"{Path.GetFileName(path)} was changed by somebody else while the test ran: it is left as it is.");
            stream.Position = 0;
            stream.Write(next);
            stream.SetLength(next.Length);
            last = next;
        }
    }

    [Fact(SkipUnless = nameof(Runs), Skip = "WAYFARER_MEASURE_RELOAD names no clone to measure.")]
    public async Task AnAcceptedImportSettles()
    {
        string root = PathNames.Canonical(Clone!), repository = Path.GetFileName(root), state = TestFolders.Create("wwm-"), file = Path.Combine(root, FileOf(repository));
        EditedFile edited = new(file);
        Dictionary<string, object> report = new() { ["clone"] = repository };
        KotlinStandIn stand = new();
        int kotlinRead = 0;
        stand.Read = _ => Interlocked.Increment(ref kotlinRead);
        WorkspaceTrust.Trust(root);
        try
        {
            await using LinkedImports held = new(root, () => new ProjectHostImporter(), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromHours(1));
            await using LinkedJavaServerTests.Server java = new(root);
            await using KotlinOfSession kotlin = new(root, held.Own, stand.Install, new(Parent: Path.Combine(state, "server")), held);
            Stopwatch clock = Stopwatch.StartNew();
            WorkspaceSnapshot last = (await held.OpenAsync(Cancel))!;
            report["openMs"] = clock.Elapsed.TotalMilliseconds;
            report["modules"] = last.Modules.Count;
            Assert.NotEmpty(last.Modules);
            Assert.NotNull(await held.Own.WhenPreparedAsync());
            await java.Client.ReloadModelAsync(last, Cancel);
            // A project without Kotlin is given to no Kotlin server: Java alone is measured then, and the line says so.
            JvmLanguageClient? started = null;
            try { started = await kotlin.StartAsync(null, Cancel); }
            catch (KotlinAnswerNotCurrentException none) when (none.Message.Contains("has no Kotlin", StringComparison.Ordinal)) { report["servers"] = "Java alone"; }
            await using JvmLanguageClient? client = started;
            await UntilKotlinStandsAsync();
            Stopwatch accepted = new();
            held.Own.Ended += _ => accepted.Restart();

            // The first reload pays for code that runs for the first time: it is not one that is told of.
            foreach (string what in new[] { "first", "equal", "dependency" })
            {
                if (what == "dependency") edited.Write(WithDependency(repository, File.ReadAllText(file)));
                (int javaHad, int kotlinHad) = (java.Times, Volatile.Read(ref kotlinRead));
                accepted.Reset();
                clock.Restart();
                WorkspaceSnapshot now = (await held.ImportAsync(Cancel))!;
                double import = clock.Elapsed.TotalMilliseconds;
                await Task.WhenAll(held.Own.WhenPreparedAsync(), java.Client.ReloadModelAsync(now, Cancel), GiveKotlinAsync(now));
                double settled = accepted.Elapsed.TotalMilliseconds;
                Assert.True(accepted.IsRunning, "no import was told of");
                // What was changed reached both, or the time says nothing.
                if (what == "dependency") Assert.Equal((javaHad + 1, kotlinHad + (client is null ? 0 : 1)), (java.Times, Volatile.Read(ref kotlinRead)));
                if (what != "first")
                {
                    (report[what + "ImportMs"], report[what + "SettledMs"]) = (import, settled);
                    report[what + "JavaGiven"] = java.Times - javaHad;
                    if (client is not null) report[what + "KotlinGiven"] = Volatile.Read(ref kotlinRead) - kotlinHad;
                    if (what == "dependency") Alone(last, now, report);
                }
                last = now;
            }

            async Task GiveKotlinAsync(WorkspaceSnapshot now)
            {
                if (client is null) return;
                Assert.False(await kotlin.Session.ReloadKotlinAsync(client, now, Cancel), "the Kotlin server would have to start again");
                await UntilKotlinStandsAsync();
            }

            Task UntilKotlinStandsAsync() => Wait.UntilAsync(() => kotlin.Session.KotlinState is null or { IsWorking: false }, "the Kotlin server to have its model");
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
        string line = JsonSerializer.Serialize(report);
        said.WriteLine(line);
        if (Environment.GetEnvironmentVariable("WAYFARER_MEASURE_OUT") is { Length: > 0 } to) await File.AppendAllTextAsync(to, line + "\n", Cancel);
    }
}
