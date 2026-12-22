using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What Wayfarer would give the Kotlin server of its own import, in the place of the server's: against what the server's own import has, and against
/// the server itself, on a disposable project of Gradle's and one of Maven's (<see cref="KotlinExportProjects"/>).</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinWorkspaceModelTests
{
    private const string NoServer = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the Kotlin server to give it a project's model.";

    private const string NotAscii = "wayfarer κοτλίν ü ";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static void Tell(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static string Kept(string system) => Path.Combine(Repo.Root, "tests", "fixtures", "jvm", "kotlin-export", system + ".json");

    /// <summary>A project for one test, the session that imports it, and how often its build was evaluated since it was made, by whomever.</summary>
    private sealed record Opened(string System, string Root, string State, WorkspaceImportSession Session, KotlinCountedRepository Repository)
    {
        private int expected;

        private int Evaluated => System == "maven" ? Repository.Asked : Path.Combine(Root, KotlinExportProjects.Settings) is var file && File.Exists(file) ? File.ReadAllLines(file).Length : 0;

        /// <summary>Says how many evaluations there were since the last time this was said: exactly so many, and none that nobody asked for.</summary>
        public void Counts(int more, string of)
        {
            expected += more;
            Assert.True(Evaluated == expected, $"{System}: {of} makes {expected} evaluations of the build, and there were {Evaluated}.");
        }

        public string At(string file) => Path.Combine(Root, file);

        public async Task<WorkspaceImportSession.ModelHold> ImportAsync()
        {
            Assert.NotNull(await Session.RefreshAsync(Root, Cancel));
            Counts(1, "Wayfarer's import");
            return Session.Hold()!;
        }
    }

    private static async Task InAsync(string system, Func<Opened, Task> check, string name = NotAscii)
    {
        using KotlinCountedRepository repository = new();
        string root = KotlinExportProjects.Create(system, repository, name), state = TestFolders.Create("wayfarer-kotlin-state-");
        WorkspaceTrust.Trust(root);
        using WorkspaceImportSession session = new(new ProjectHostImporter());
        try { await check(new(system, root, state, session, repository)); }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>One field of one module that the server's own export has otherwise than Wayfarer's; null for one that has no such module.</summary>
    private sealed record Difference(string Module, string Field, string? Theirs, string? Ours);

    /// <summary>Every field of every module, in its order, against the server's own export: each difference there is is named here with what either has, so that
    /// one more, one fewer or another order fails.</summary>
    [Theory]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task WhatIsMadeOfAnImportIsWhatTheServersOwnImportHas(string system) => InAsync(system, async project =>
    {
        WorkspaceSnapshot snapshot = (await project.ImportAsync()).Snapshot;
        KotlinProjection made = KotlinWorkspaceModels.Of(snapshot.Queries.Observing(JvmObserved.Read(snapshot)));
        JsonNode theirs = JsonNode.Parse(File.ReadAllText(Kept(system)))!, ours = JsonSerializer.SerializeToNode(made.Workspace, KotlinWorkspace.Json)!;
        var (their, our) = (KotlinExportProjects.Described(theirs, project.Root, system == "maven"), KotlinExportProjects.Described(ours, project.Root, isFolded: false));
        // What is not there is no source folder of the one's, and awaited by the other.
        string[] awaited = [.. made.Awaited.Select(folder => PathNames.Slashed(Path.GetRelativePath(project.Root, folder)))];
        const string Absent = "folders that are not there";
        their.Add((KotlinExportProjects.Whole, Absent), string.Join(" | ", theirs["modules"]!.AsArray().SelectMany(module => module!["contentRoots"]!.AsArray()).SelectMany(content => content!["sourceRoots"]?.AsArray() ?? [])
            .Select(at => at!["path"]!.GetValue<string>().Replace("<WORKSPACE>/", "", StringComparison.Ordinal)).Where(path => !Directory.Exists(project.At(path))).Order(StringComparer.Ordinal)));
        our.Add((KotlinExportProjects.Whole, Absent), string.Join(" | ", awaited.Order(StringComparer.Ordinal)));
        Assert.All(awaited, folder => Assert.False(Directory.Exists(project.At(folder))));
        Difference[] differences = [.. their.Keys.Union(our.Keys).Order().Select(key => new Difference(key.Module, key.Field, their.GetValueOrDefault(key), our.GetValueOrDefault(key))).Where(one => one.Theirs != one.Ours)];
        Difference[] expected = [.. (system == "gradle" ? KotlinExportDifferences.Gradle : KotlinExportDifferences.Maven).Select(one => new Difference(one.Module, one.Field, one.Theirs, one.Ours)).OrderBy(one => (one.Module, one.Field))];
        static string Shown(string? of) => of is null ? "null" : $"\"{of.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        foreach (Difference one in differences.Except(expected)) Tell($"        (\"{one.Module}\", \"{one.Field}\", {Shown(one.Theirs)}, {Shown(one.Ours)}, \"\"),");
        foreach (Difference one in expected.Except(differences)) Tell($"no longer: {one.Module} {one.Field}");
        foreach (KotlinGap gap in made.Gaps) Tell($"gap {gap}");
        Assert.Equal(expected, differences);
        Assert.Empty(made.Gaps);
        // The one JDK, by its folder and its version: the server's own is compared with it where the server runs.
        KotlinSdk jdk = Assert.Single(made.Workspace!.Sdks);
        Assert.Equal((PathNames.Slashed(PathNames.Canonical(snapshot.Module("app")!.CompileToolchain.Home!)), $"JDK_{JdkRelease.FeatureAt(jdk.HomePath)}"), (jdk.HomePath, jdk.Version));
    });

    /// <summary>The kept examples are what the installed server writes of the same projects: a newer server's that differ are to be looked at. Its own import
    /// evaluates the build, and what counts that for the other tests sees it.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task TheServersOwnExportIsTheOneKept(string system) => InAsync(system, async project =>
    {
        KotlinSdk ours = Assert.Single(KotlinWorkspaceModels.Of((await project.ImportAsync()).Snapshot.Queries).Workspace!.Sdks);
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(project.Root, null, project.State, 0, Cancel);
        await Wait.UntilAsync(() => server.HasImported, "the server's own import", () => server.Said, TimeSpan.FromMinutes(2));
        project.Counts(1, "the server's own import");
        // It writes into the folder it is given, which is this disposable copy.
        await server.Client.RequestAsync("workspace/executeCommand", new { command = "exportWorkspace", arguments = new[] { project.Root } }, Cancel);
        string raw = await File.ReadAllTextAsync(project.At(KotlinWorkspaceExport.FileName), Cancel);
        string text = KotlinExportProjects.Sanitized(raw).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n";
        string seen = Path.Combine(Repo.Root, "artifacts", "test-results", $"kotlin-export-{system}.json");
        await File.WriteAllTextAsync(seen, text, Cancel);
        Tell($"kotlin-lsp {Path.GetFileName(JvmLanguageServers.KotlinHome())}; started: {server.Started}");
        JsonNode theirs = Assert.Single(JsonNode.Parse(raw)!["sdks"]!.AsArray())!;
        string home = theirs["homePath"]!.GetValue<string>().Replace("<HOME>", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.Ordinal), version = theirs["version"]!.GetValue<string>();
        Tell($"its JDK is {theirs["name"]}, {version}; Wayfarer's is {ours.Name}, {ours.Version}");
        Assert.Equal(PathNames.Canonical(ours.HomePath), PathNames.Canonical(home), PathNames.Comparer);
        // Gradle's in the same words; Maven's says the vendor and the whole version.
        Assert.True(system == "gradle" ? version == ours.Version : version.EndsWith(' ' + JdkRelease.At(home)!.Version, StringComparison.Ordinal), version);
        Assert.Equal(await File.ReadAllTextAsync(Kept(system), Cancel), text);
        // Its own Maven import ends in an error where the folder's name has a letter beyond ASCII.
    }, "wayfarer kotlin export ");

    /// <summary>The server given Wayfarer's model, by what it answers: errors where the build has them and none elsewhere, internals seen by whom the build
    /// lets, declarations and completions; then as the buffer, the dependencies and what is generated change. The build is never evaluated for it.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task TheServerAnswersByWayfarersModel(string system) => InAsync(system, async project =>
    {
        string root = project.Root, main = project.At(KotlinExportProjects.Main), test = project.At(KotlinExportProjects.Test), extra = project.At(KotlinExportProjects.Extra), friendly = project.At(KotlinExportProjects.Friendly);
        project.Counts(0, "making the project");
        using KotlinWorkspaceExport export = new(root);
        async Task<KotlinWritten> ImportAsync()
        {
            KotlinWritten written = await export.WriteAsync(await project.ImportAsync(), cancel: Cancel);
            Assert.True(written.Written, written.Why);
            return written;
        }
        KotlinWritten first = await ImportAsync();
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(root, export.Folder, project.State, first.Revision, Cancel);
        // Whom the build lets see main's internals, and whom not: before and after each new model. Those let have it resolved, in a file that was looked at.
        async Task SeenAsync(params KotlinProblem[] mainErrors)
        {
            await server.ErrsAsync(main, mainErrors, Cancel);
            await server.ErrsAsync(test, KotlinExportProjects.TestErrors, Cancel);
            Assert.Contains("/" + KotlinExportProjects.Main, await server.DeclaredAsync(test, 3, "Secret", Cancel), StringComparison.Ordinal);
            if (system != "gradle") return;
            await server.ErrsAsync(extra, KotlinExportProjects.ExtraErrors, Cancel);
            await server.ErrsAsync(friendly, KotlinExportProjects.FriendlyErrors, Cancel);
            Assert.Contains("/" + KotlinExportProjects.Main, await server.DeclaredAsync(friendly, 3, "Secret", Cancel), StringComparison.Ordinal);
        }
        async Task AppliedAsync(KotlinWritten written, string what)
        {
            (KotlinApplied how, TimeSpan took) = await server.ApplyAsync(written.Revision, Cancel);
            Assert.Equal((KotlinApplied.InForce, written.Revision, null), (how, server.Model.InForce, server.Model.Problem));
            project.Counts(0, "a reload of the server's");
            Tell($"{system}: {what} in force after {took.TotalSeconds:0.0} s");
        }
        foreach (string file in system == "gradle" ? new[] { main, test, extra, friendly } : [main, test]) await server.EditAsync(file, await File.ReadAllTextAsync(file, Cancel), Cancel);
        await server.InForceAsync(first.Revision);
        Assert.Null(server.Model.Problem);
        await SeenAsync(KotlinExportProjects.MainErrors);
        project.Counts(0, "the server's start");
        Tell($"{system}: first errors after {server.Clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Contains("/lib/src/main/kotlin/lib/Lib.kt", await server.DeclaredAsync(main, 7, "Pub", Cancel), StringComparison.Ordinal);
        Assert.Contains("/plain/src/main/java/plain/Greeting.java", await server.DeclaredAsync(main, 8, "message", Cancel), StringComparison.Ordinal);
        Assert.Contains("commons-text-1.12.0", await server.DeclaredAsync(test, 4, "capitalize", Cancel), StringComparison.Ordinal);
        const string Prefix = "val words = org.apache.commons.text.", Tested = "val tested = org.apache.commons.", Text = "WordUtils";
        Assert.Contains(await server.CompletesAsync(test, 4, Prefix.Length, Cancel), label => label.StartsWith(Text, StringComparison.Ordinal));
        // The package it can compile with is offered there, and the one it cannot is not.
        string[] packages = await server.CompletesAsync(main, 10, Tested.Length, Cancel);
        Assert.Contains(packages, label => label.StartsWith("lang3", StringComparison.Ordinal));
        Assert.DoesNotContain(packages, label => label.StartsWith("text", StringComparison.Ordinal));

        // An unsaved text is what it reads, after a new model too.
        KotlinProblem unsaved = new(19, KotlinExportProjects.WrongType);
        KotlinProblem[] plainly = [.. KotlinExportProjects.MainErrors, unsaved], WithText = [.. plainly.Where(one => one.Line != 10)], generatedToo = [.. plainly.Where(one => one.Line != 12)];
        await server.EditAsync(main, await File.ReadAllTextAsync(main, Cancel) + "val unsaved: Int = \"buffer\"\n", Cancel);
        await SeenAsync(plainly);

        KotlinExportProjects.UseText(root, system, use: true);
        await AppliedAsync(await ImportAsync(), "a dependency more");
        await SeenAsync(WithText);
        Assert.Contains("commons-text-1.12.0", await server.DeclaredAsync(main, 10, "capitalize", Cancel), StringComparison.Ordinal);

        // The one before is asked for and given up: the server answers by one model or the other, and at last by the one asked for after.
        KotlinExportProjects.UseText(root, system, use: false);
        await server.CancelAsync((await ImportAsync()).Revision);
        Dictionary<string, int> meanwhile = [];
        for (int at = 0; at < 40; at++)
        {
            string now = await server.PullAsync(main, Cancel) is { } full ? string.Join(", ", full) : "no full answer";
            meanwhile[now] = meanwhile.GetValueOrDefault(now) + 1;
            await Wait.ForAsync(TimeSpan.FromMilliseconds(100), "between looks at what a cancelled reload does", Cancel);
        }
        string[] either = [string.Join(", ", WithText), string.Join(", ", plainly)];
        Tell($"{system}: after a cancelled reload, {string.Join("; ", meanwhile.Select(one => $"{one.Value} times {(one.Key == either[0] ? "the old" : one.Key == either[1] ? "the new" : one.Key.Length == 0 ? "none" : one.Key)}"))}");
        Assert.All(meanwhile.Keys.Where(said => said.Length > 0), said => Assert.Contains(said, either));
        Assert.Contains(meanwhile.Keys, either.Contains);
        await AppliedAsync(await export.WriteAsync(project.Session.Hold()!, cancel: Cancel), "a dependency fewer");
        await SeenAsync(plainly);

        // A build writes the class that was missing, into a folder that was not there.
        string generated = KotlinExportProjects.Generated(root, system), made = Path.Combine(generated, "Made.kt");
        async Task GenerateAsync()
        {
            if (system == "gradle")
            {
                ProcessResult built = await new JvmBuild().RunAsync(project.Session.State.Current!, new JvmBuildRequest(root, "app", "generate", []), cancellationToken: Cancel);
                Assert.True(built.ExitCode == 0, string.Join("\n", built.Output.Select(line => line.Line)));
                project.Counts(1, "the build that generates");
                return;
            }
            // The project has no generator of Maven's: this is what one would write.
            Directory.CreateDirectory(generated);
            await File.WriteAllTextAsync(made, "package app\n\nclass Made\n", Cancel);
        }
        KotlinWritten before = await export.WriteAsync(project.Session.Hold()!, cancel: Cancel);
        Assert.Contains(generated, before.Projection!.Awaited, PathNames.Comparer);
        await GenerateAsync();
        KotlinWritten there = await export.WriteAsync(project.Session.Hold()!, cancel: Cancel);
        Assert.DoesNotContain(generated, there.Projection!.Awaited, PathNames.Comparer);
        await AppliedAsync(there, "a generated folder");
        await SeenAsync(generatedToo);
        // Written again otherwise, it is seen with no new model.
        await File.WriteAllTextAsync(made, "package app\n\nclass Other\n", Cancel);
        await server.ErrsAsync(main, plainly, Cancel);
        // So is a clean build's, which takes the folder away and makes it again.
        Directory.Delete(Path.GetDirectoryName(generated)!, recursive: true);
        await server.ErrsAsync(main, plainly, Cancel);
        await GenerateAsync();
        await server.ErrsAsync(main, generatedToo, Cancel);

        (int shown, int empty, string[] wrong) = server.Published();
        Tell($"{system}: of {shown} publications after a model was in force, {shown - empty - wrong.Length} said its errors, {empty} none, and {wrong.Length} others: {string.Join("; ", wrong)}");
        Assert.True(shown > empty);
        Assert.Empty(wrong);
        project.Counts(0, "all of it");
        Tell($"{system}: kotlin-lsp {Path.GetFileName(JvmLanguageServers.KotlinHome())}, processes seen to start: \"{server.Started}\"");
        // Gradle's own wrapper finds no class of its own where the folder's name has a letter the system's code page lacks: the build that generates is run elsewhere.
    }, system == "gradle" ? "wayfarer kotlin model " : NotAscii);

    /// <summary>What the server makes of a file it cannot read, how soon it says so, and that it never imports the build in its place; that what the compiler's plugin
    /// changes is by the model; and which of two models asked for at once it ends with.</summary>
    [Theory(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = NoServer)]
    [InlineData("gradle")]
    [InlineData("maven")]
    public Task AFileTheServerCannotReadIsSaidAndItImportsNothingItself(string system) => InAsync(system, async project =>
    {
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync();
        using KotlinWorkspaceExport export = new(project.Root);
        string main = project.At(KotlinExportProjects.Main), text = await File.ReadAllTextAsync(main, Cancel);

        // With no file there, on a project it has never had; and one whose looks at its processes fail is let go all the same, and says so.
        if (system == "gradle")
        {
            KotlinModelServer none = await KotlinModelServer.StartAsync(project.Root, export.Folder, project.State, 1, Cancel);
            int process = none.Client.ServerProcessId!.Value;
            try
            {
                await none.InForceAsync(1);
                Assert.Contains("noProjectAtConfiguredPath", none.Model.Problem, StringComparison.Ordinal);
                Tell($"no file: {none.Model.Problem} after {none.Clock.Elapsed.TotalSeconds:0.0} s");
            }
            finally
            {
                none.Looking = () => throw new InvalidDataException("a look failed");
                await Wait.ForAsync(TimeSpan.FromMilliseconds(400), "for the next look", Cancel);
                AggregateException fault = await Assert.ThrowsAsync<AggregateException>(() => none.DisposeAsync().AsTask());
                Assert.IsType<InvalidDataException>(Assert.Single(fault.InnerExceptions));
                Assert.False(DotnetProcesses.Runs(process));
            }
            project.Counts(0, "a server with no file");
        }

        KotlinWritten good = await export.WriteAsync(hold, cancel: Cancel);
        string whole = await File.ReadAllTextAsync(export.File, Cancel);
        await using KotlinModelServer server = await KotlinModelServer.StartAsync(project.Root, export.Folder, project.State, good.Revision, Cancel);
        await server.EditAsync(main, text, Cancel);
        await server.InForceAsync(good.Revision);
        await server.ErrsAsync(main, KotlinExportProjects.MainErrors, Cancel);
        long revision = good.Revision;
        foreach ((string what, string? body) in new[] { ("truncated", whole[..(whole.Length / 2)]), ("empty", ""), ("of the wrong type", "{\"modules\":3}"), ("of the future", "{\"future\":1," + whole[1..]), ("missing", null) })
        {
            if (body is null) File.Delete(export.File);
            else await File.WriteAllTextAsync(export.File, body, Cancel);
            (KotlinApplied how, TimeSpan took) = await server.ApplyAsync(++revision, Cancel);
            Assert.Equal((KotlinApplied.Refused, 0L), (how, server.Model.InForce));
            Assert.StartsWith("The Kotlin language server could not read the project's model: ", server.Model.Problem, StringComparison.Ordinal);
            // What it answers now is shown to no one, whatever it is.
            Assert.False((await server.Model.AskAsync(main, either => server.PullAsync(main, either), Cancel)).IsCurrent);
            Tell($"{what}: {server.Model.Problem} after {took.TotalSeconds:0.00} s; of the file it says {(await server.PullAsync(main, Cancel) is { } now ? $"\"{string.Join(", ", now)}\"" : "nothing")}");
            project.Counts(0, what);
        }

        // Without the compiler's plugin, and at once with it: the first gives way, and the second is what it answers by.
        JsonNode without = JsonNode.Parse(whole)!;
        foreach (JsonNode? settings in without["kotlinSettings"]!.AsArray())
        {
            JsonNode compiler = JsonNode.Parse(settings!["compilerArguments"]!.GetValue<string>()[1..])!;
            (compiler["pluginOptions"], compiler["pluginClasspaths"]) = (new JsonArray(), new JsonArray());
            settings["compilerArguments"] = "J" + compiler.ToJsonString();
        }
        KotlinProblem[] closed = [new(5, KotlinExportProjects.Final), .. KotlinExportProjects.MainErrors];
        await File.WriteAllTextAsync(export.File, without.ToJsonString(), Cancel);
        (KotlinApplied applied, TimeSpan again) = await server.ApplyAsync(++revision, Cancel);
        Assert.Equal(KotlinApplied.InForce, applied);
        Tell($"without the plugin, after the ones that cannot be read: in force after {again.TotalSeconds:0.0} s");
        await server.ErrsAsync(main, closed, Cancel);
        Task<(KotlinApplied How, TimeSpan)> earlier = server.ApplyAsync(++revision, Cancel);
        await File.WriteAllTextAsync(export.File, whole, Cancel);
        Assert.Equal(KotlinApplied.InForce, (await server.ApplyAsync(++revision, Cancel)).How);
        Assert.Equal(KotlinApplied.Superseded, (await earlier).How);
        Assert.Equal((revision, null), (server.Model.InForce, server.Model.Problem));
        await server.ErrsAsync(main, KotlinExportProjects.MainErrors, Cancel);
        project.Counts(0, "all of it");
        Assert.Empty(server.Published().Wrong);
    });

    /// <summary>A server known by its version to read no such file is refused before it is started: 271.2085.0, which is installed here and has expired, too.</summary>
    [Fact]
    public async Task AServerTooOldIsNotStarted()
    {
        string root = TestFolders.Create("wayfarer-too-old-");
        WorkspaceTrust.Trust(root);
        try
        {
            NotSupportedException refused = await Assert.ThrowsAsync<NotSupportedException>(() => KotlinModelServer.StartAsync(root, root, root, 1, Cancel, Path.Combine(KotlinServerInstalls.Folder, "271.2085.0")));
            Assert.Equal("The Kotlin language server 271.2085.0 is too old to take a project's model from Wayfarer. It needs 271.3588 or later.", refused.Message);
        }
        finally { WorkspaceTrust.TakeBack(root); }
    }
}
