using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// The Java server's errors on real projects against the project's own build: each repository imported, opened in the Java
/// server and built, its errors counted before and after. <c>WAYFARER_REPOSITORIES</c> names a folder of clones; each run
/// writes what it measured to <c>artifacts/test-results/repositories/</c>. A clone is used as it stands, so clean one
/// (<c>git clean -xdfq</c>) to measure it never built.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RealRepositoryTests(ITestOutputHelper said)
{
    private static string? Folder => Environment.GetEnvironmentVariable("WAYFARER_REPOSITORIES");

    public static bool Runs => Folder is { Length: > 0 } folder && Directory.Exists(folder) && JdtlsKotlinBundleTests.JdtInstalled;

    /// <summary>The most errors each may have after its build; -1 measures without judging.</summary>
    [Theory(SkipUnless = nameof(Runs), Skip = "Set WAYFARER_REPOSITORIES to a folder of clones and install JDT LS.")]
    [InlineData("jadx", 0)]
    [InlineData("java-design-patterns", 0)]
    [InlineData("guava", 24)]
    [InlineData("dubbo", 0)]
    [InlineData("RxJava", 0)]
    [InlineData("halo", -1)]
    [InlineData("spring-framework", -1)]
    [InlineData("spring-boot", -1)]
    [InlineData("keycloak", -1)]
    [InlineData("elasticsearch", -1)]
    public async Task TheJavaServerAgreesWithTheBuild(string repository, int most)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = PathNames.Canonical(Path.Combine(Folder!, repository));
        if (!Directory.Exists(root)) Assert.Skip($"{root} is not there.");
        string results = Path.Combine(WorkspaceRoot(), "artifacts", "test-results", "repositories");
        Directory.CreateDirectory(results);
        string state = TestFolders.Create("wwr-");
        HashSet<string> before = Intruders(root);
        Dictionary<string, object?> report = new() { ["repository"] = repository, ["jdtls"] = JdtlsInstalls.Find()?.Description };
        WorkspaceTrust.Trust(root);
        try
        {
            Stopwatch clock = Stopwatch.StartNew();
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            report["importSeconds"] = Seconds(clock);
            report["modules"] = snapshot.Modules.Count;
            report["moduleProblems"] = snapshot.Modules.Where(module => module.Problem is not null).Select(module => $"{module.Id}: {module.Problem}").ToArray();

            clock.Restart();
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot, state);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            while (!java.IsReady)
            {
                try { await java.WaitUntilReadyAsync(cancel); }
                catch (TimeoutException) when (clock.Elapsed < TimeSpan.FromMinutes(45)) { }
            }
            report["readySeconds"] = Seconds(clock);
            using LanguageClassBridge bridge = new(cacheRoot: state);
            if (LanguageClassBridge.Applies(snapshot))
            {
                // Its failure is measured too: the Java errors it leaves count as any other.
                try { await bridge.RefreshAsync(java, snapshot, cancel: cancel); }
                catch (Exception failure) when (!cancel.IsCancellationRequested) { report["kotlinProblem"] = failure.Message; }
                report["kotlinSeconds"] = Seconds(clock);
            }
            (long peak, bool settled) = await SettledAsync(java, cancel);
            report["diagnosticsSeconds"] = Seconds(clock);
            report["beforeBuild"] = Counted(java, root);
            report["settledBeforeBuild"] = settled;
            report["importProblems"] = java.JavaImportProblems.Select(problem => problem.Summary).ToArray();
            report["writtenToTheTree"] = Intruders(root).Except(before).Select(path => Path.GetRelativePath(root, path)).Take(20).ToArray();
            Write(results, repository, report);

            clock.Restart();
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            report["buildSeconds"] = Seconds(clock);
            report["buildExit"] = built.ExitCode;
            if (built.ExitCode != 0) report["buildSaid"] = built.Output.TakeLast(30).Select(line => line.Line).ToArray();
            clock.Restart();
            await java.TakeGeneratedSourcesAsync(cancel);
            (long later, settled) = await SettledAsync(java, cancel);
            peak = Math.Max(peak, later);
            report["settledAfterBuild"] = settled;
            report["afterBuildSeconds"] = Seconds(clock);
            (int errors, object counted) = (Errors(java).Count(), Counted(java, root));
            report["afterBuild"] = counted;
            report["serverPeakMiB"] = peak / (1024 * 1024);
            string written = Write(results, repository, report);
            said.WriteLine(written);
            Assert.Empty((string[])report["writtenToTheTree"]!);
            Assert.True(most < 0 || errors <= most, $"{repository} has {errors} errors, at most {most} expected:\n{written}");
        }
        catch (Exception failure) when (failure is not Xunit.Sdk.IAssertionException)
        {
            // What was measured until then is kept: an import that fails is a result.
            report["failed"] = failure.Message;
            said.WriteLine(Write(results, repository, report));
            throw;
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>Waits until the server has worked itself out: no diagnostics published and next to no processor time used for
    /// 15 seconds together. "Ready" comes before its build and the diagnostics of it. One still at work after 40 minutes
    /// is left to it: its counts are then a moment's, to be compared with another's of the same time. Returns the most memory it
    /// held, and whether it was done.</summary>
    private static async Task<(long Peak, bool Settled)> SettledAsync(JvmLanguageClient java, CancellationToken cancel)
    {
        long heard = Stopwatch.GetTimestamp();
        void Heard(string path, int? version, IReadOnlyList<JvmDiagnostic> problems) => Volatile.Write(ref heard, Stopwatch.GetTimestamp());
        java.DiagnosticsChanged += Heard;
        try
        {
            using Process server = Process.GetProcessById(java.ServerProcessId ?? throw new InvalidOperationException("The Java server has no process."));
            TimeSpan used = server.TotalProcessorTime;
            Stopwatch clock = Stopwatch.StartNew();
            int quiet = 0;
            while (quiet < 3 && clock.Elapsed < TimeSpan.FromMinutes(40))
            {
                await Wait.ForAsync(TimeSpan.FromSeconds(5), "for the Java server to work itself out", cancel);
                Assert.False(java.HasExited, "The Java server ended.");
                server.Refresh();
                TimeSpan now = server.TotalProcessorTime;
                bool idle = now - used < TimeSpan.FromMilliseconds(500) && Stopwatch.GetElapsedTime(Volatile.Read(ref heard)) > TimeSpan.FromSeconds(5);
                quiet = idle ? quiet + 1 : 0;
                used = now;
            }
            return (server.PeakWorkingSet64, quiet == 3);
        }
        finally { java.DiagnosticsChanged -= Heard; }
    }

    private static IEnumerable<JvmDiagnostic> Errors(JvmLanguageClient java) =>
        java.Diagnostics.Values.SelectMany(file => file).Where(problem => problem.Severity == JvmDiagnosticSeverity.Error);

    private static object Counted(JvmLanguageClient java, string root)
    {
        JvmDiagnostic[] errors = [.. Errors(java)];
        return new
        {
            errors = errors.Length,
            files = errors.Select(problem => problem.Path).Distinct(PathNames.Comparer).Count(),
            filesWithDiagnostics = java.Diagnostics.Count,
            byMessage = errors.GroupBy(problem => problem.Message, StringComparer.Ordinal).OrderByDescending(group => group.Count()).Take(15)
                .ToDictionary(group => group.Key, group => group.Count()),
            list = errors.Take(60).Select(problem => $"{Path.GetRelativePath(root, problem.Path)}:{problem.StartLine + 1}: {problem.Message}").ToArray(),
        };
    }

    /// <summary>What a Java server must not leave in a tree: Eclipse's metadata, and classes of its own among the build's.</summary>
    private static HashSet<string> Intruders(string root)
    {
        HashSet<string> found = new(PathNames.Comparer);
        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            string name = Path.GetFileName(path);
            if (name is ".project" or ".classpath" or ".settings" or ".factorypath") found.Add(path);
            // The import has Gradle build buildSrc, and the bridge the Kotlin classes, with what they use in Java and other
            // languages and the jars Gradle unpacks for them; every other class is the server's.
            else if (name.EndsWith(".class", StringComparison.Ordinal) && !path.Split(Path.DirectorySeparatorChar).Any(part => part is "kotlin" or "aspectj" or "groovy" or "groovy-dsl-plugins" or "scala" or "buildSrc" or "build-logic")
                && !path.Contains(Path.Combine("build", "tmp") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !IsGradles(path)) found.Add(path);
        }
        return found;
    }

    /// <summary>Whether Gradle compiled a class: its set's Java compile left its record, and the class is no newer than that.</summary>
    private static bool IsGradles(string path)
    {
        string classes = Path.Combine("build", "classes", "java") + Path.DirectorySeparatorChar;
        int at = path.LastIndexOf(Path.DirectorySeparatorChar + classes, StringComparison.Ordinal);
        if (at < 0) return false;
        string set = path[(at + 1 + classes.Length)..].Split(Path.DirectorySeparatorChar)[0];
        string task = set == "main" ? "compileJava" : $"compile{char.ToUpperInvariant(set[0])}{set[1..]}Java";
        string work = Path.Combine(path[..at], "build", "tmp", task);
        FileInfo record = new(Path.Combine(work, "previous-compilation-data.bin"));
        // A compile that keeps no record for the next (Spring Boot's) leaves its work folder alone.
        return record.Exists ? File.GetLastWriteTimeUtc(path) <= record.LastWriteTimeUtc : Directory.Exists(work);
    }

    private static double Seconds(Stopwatch clock) => Math.Round(clock.Elapsed.TotalSeconds, 1);

    private static string Write(string folder, string repository, Dictionary<string, object?> report)
    {
        string text = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(Path.Combine(folder, repository + ".json"), text);
        return text;
    }

    private static string WorkspaceRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "WayfarerWanderer.slnx"))) return folder.FullName;
        throw new DirectoryNotFoundException("No WayfarerWanderer.slnx above the tests.");
    }
}
