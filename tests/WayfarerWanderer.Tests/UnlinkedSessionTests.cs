using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A folder with no build linked in it: what the window hears, what is evaluated, logged and kept, from its open to its close. What
/// is expected was written by these same tests run on the code before builds could be linked (744fd49a), with folders and times masked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class UnlinkedSessionTests : IAsyncLifetime
{
    private static readonly DateTime Written = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private readonly string root = TestFolders.Create("unlinked-"), state = TestFolders.Create("unlinked-state-");
    private readonly List<string> trace = [];
    private readonly Answering importer;
    private ProjectSession session = null!;

    public UnlinkedSessionTests() => importer = new(line => Say(line));

    public ValueTask InitializeAsync()
    {
        Pom("<project/>");
        WorkspaceTrust.Trust(root);
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        if (session is not null) await session.DisposeAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Cache => Path.Combine(state, WorkspaceModelCache.FileName);

    private void Pom(string text)
    {
        File.WriteAllText(Path.Combine(root, "pom.xml"), text);
        File.SetLastWriteTimeUtc(Path.Combine(root, "pom.xml"), Written);
    }

    private void Say(string line)
    {
        lock (trace) trace.Add(line);
    }

    private void New()
    {
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        session = new(root, () => build, () => tests, () => debug, null, () => importer, null, Cache);
        session.ImportStarted += generation => Say($"started {generation}");
        session.ImportEnded += ending => Say($"ended {ending.Generation} {ending.Outcome} {ending.Reason}".TrimEnd());
        session.SnapshotChanged += () => Say($"changed {session.Snapshot?.Generation}");
    }

    /// <summary>What a call came to, and how the session stands then.</summary>
    private async Task DoneAsync(string what, Task task)
    {
        string came = "";
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
            came = task is Task<WorkspaceSnapshot> { Result: var given } ? given is null ? " null" : $" {given.Generation}" : "";
        }
        catch (Exception failed) when (failed is not TimeoutException)
        {
            came = failed is OperationCanceledException ? " cancelled" : $" {failed.GetType().Name} {failed.Message}";
        }
        Dispatcher.UIThread.RunJobs();
        Say(what + came);
        Stands();
    }

    private void Stands() => Say($"  model {session.Snapshot?.Generation.ToString() ?? "none"}{(session.IsStale ? " stale" : "")}{(session.IsImporting ? " importing" : "")}{(session.IsWhole ? "" : " not whole")}; {session.WhyNotWhole() ?? "-"}");

    private async Task OpenedAsync()
    {
        New();
        Task opening = session.OpenAsync(Cancel);
        await importer.AskedAsync(1);
        importer.Answer(1, root);
        await DoneAsync("opened", opening);
    }

    /// <summary>The cache's file as the code before links wrote it.</summary>
    private static string Model(int generation, int length) => """
        {"version":13,"settings":"","whole":true,"jdks":[],"retained":[],"result":{"generation":GEN,"root":"ROOT","buildSystem":"maven","buildFile":"ROOT/pom.xml","importJvm":null,"builds":[{"path":":","root":"ROOT"}],"targets":[{"id":"core","build":":","path":"core/pom.xml","displayName":"core","baseDirectory":"ROOT/core","languageIds":null,"jvmBuildTarget":null,"runEnvironment":null,"sourceSets":[{"id":"core:main","key":"main","name":"main","test":false,"sources":[{"uri":"ROOT/core/src","kind":"java","generated":false}],"outputs":null,"dependencyModules":null,"compiler":null,"jdk":null,"languages":null,"generators":null,"compile":null,"kotlin":null}],"tasks":["one"],"mainClasses":[],"activeProfiles":null,"absentLibraries":null,"problem":null,"siblings":null,"compilations":null,"platforms":null}],"buildInputs":[{"path":"ROOT/pom.xml","modified":1767323045000,"length":LEN,"platforms":false}],"outputRoot":null,"androidVariant":null},"toolingJvm":{"home":"/jdk","version":"24","feature":24,"vendor":null},"retainedPlatforms":[],"androidSettings":null}
        """.Replace("GEN", $"{generation}", StringComparison.Ordinal).Replace("LEN", $"{length}", StringComparison.Ordinal);

    private void Is(string expected, string? model = null)
    {
        IdeLog.Flush();
        string kept = string.Join(' ', Directory.EnumerateFileSystemEntries(state, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(state, file)).Order(StringComparer.Ordinal));
        using StreamReader log = new(new FileStream(IdeLog.PathOf(IdeLog.Ide), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        string[] logged = [.. log.ReadToEnd().Split('\n').Where(line => line.Contains(root, StringComparison.Ordinal)).Select(line => After().Replace(Prefix().Replace(line.TrimEnd('\r'), "").Replace(root, "ROOT", StringComparison.Ordinal), " T"))];
        string all = string.Join('\n', [.. trace, "files: " + kept, .. logged.Select(line => "log: " + line)]);
        Assert.Equal(model, model is null ? null : File.ReadAllText(Cache).Replace(root.Replace("\\", "\\\\", StringComparison.Ordinal), "ROOT", StringComparison.Ordinal));
        Assert.Equal(expected.ReplaceLineEndings("\n"), all);
    }

    // A model from the cache is of no import of this run, so its generation is 0: each import of this run is newer.
    [AvaloniaFact]
    public async Task Warm()
    {
        await OpenedAsync();
        await session.DisposeAsync();
        New();
        Say("again");
        await DoneAsync("opened", session.OpenAsync(Cancel));
        await session.DisposeAsync();
        Is("""
            started 1
            asked 1
            ended 1 Succeeded
            opened 1
              model 1; -
            again
            opened 0
              model 0; -
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            """, Model(1, 10));
    }

    // A model from the cache is of no import of this run, so its generation is 0: each import of this run is newer.
    [AvaloniaFact]
    public async Task Stale()
    {
        await OpenedAsync();
        await session.DisposeAsync();
        Pom("<project><!-- changed --></project>");
        New();
        Say("again");
        Task opening = session.OpenAsync(Cancel);
        await importer.AskedAsync(2);
        Dispatcher.UIThread.RunJobs();
        Stands();
        importer.Answer(2, root, 1);
        await DoneAsync("opened", opening);
        await session.DisposeAsync();
        Is("""
            started 1
            asked 1
            ended 1 Succeeded
            opened 1
              model 1; -
            again
            started 1
            asked 1
              model 0 stale importing not whole; The project is being read again: wait for it to end
            ended 1 Succeeded
            opened 0
              model 0; -
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            """, Model(1, 35));
    }

    [AvaloniaFact]
    public async Task Failed()
    {
        New();
        Task opening = session.OpenAsync(Cancel);
        await importer.AskedAsync(1);
        importer.Fail(1);
        await DoneAsync("opened", opening);
        Task again = session.ImportAsync(Cancel);
        await importer.AskedAsync(2);
        importer.Answer(2, root);
        await DoneAsync("imported", again);
        Task failing = session.ImportAsync(Cancel);
        await importer.AskedAsync(3);
        importer.Fail(3);
        await DoneAsync("imported", failing);
        await session.DisposeAsync();
        Is("""
            started 1
            asked 1
            ended 1 Failed broken on purpose by https://repo.example/
            opened ProjectHostFailed broken on purpose by https://repo.example/
              model none; -
            started 2
            asked 2
            ended 2 Succeeded
            imported 2
              model 2; -
            started 3
            asked 3
            ended 3 Failed broken on purpose by https://repo.example/
            imported ProjectHostFailed broken on purpose by https://repo.example/
              model 2 stale not whole; The project's model is older than its build files: reload the project first
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT failed after T: broken on purpose by https://repo.example/
            log: Importing ROOT (generation 2)
            log: Import of ROOT finished in T.
            log: Importing ROOT (generation 3)
            log: Import of ROOT failed after T: broken on purpose by https://repo.example/
            """, Model(2, 10));
    }

    [AvaloniaFact]
    public async Task Superseded()
    {
        await OpenedAsync();
        Task first = session.ImportAsync(Cancel);
        await importer.AskedAsync(2);
        Task second = session.ReimportAsync();
        await importer.AskedAsync(3);
        importer.Answer(3, root);
        // The window's thread is busy until the import is over, so that all of its end is told at once.
        Assert.True(SpinWait.SpinUntil(() => !session.IsImporting, TimeSpan.FromSeconds(30) * TestRun.TimeScale));
        Wait.Pause();
        await DoneAsync("second", second);
        importer.Answer(2, root);
        await DoneAsync("first", first);
        Task stopped = session.ImportAsync(Cancel);
        await importer.AskedAsync(4);
        await session.CancelAsync();
        importer.Answer(4, root);
        await DoneAsync("stopped", stopped);
        await session.DisposeAsync();
        Is("""
            started 1
            asked 1
            ended 1 Succeeded
            opened 1
              model 1; -
            started 2
            asked 2
            started 3
            asked 3
            ended 3 Succeeded
            changed 1
            second
              model 1; -
            ended 2 Superseded
            first cancelled
              model 1; -
            started 4
            asked 4
            ended 4 Cancelled Stop was pressed
            stopped cancelled
              model 1 stale not whole; The project's model is older than its build files: reload the project first
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            log: Importing ROOT (generation 2)
            log: Importing ROOT (generation 3)
            log: Import of ROOT finished in T.
            log: Import of ROOT gave way to a newer one after T.
            log: Importing ROOT (generation 4)
            log: Import of ROOT cancelled after T: Stop was pressed.
            """, Model(3, 10));
    }

    [AvaloniaFact]
    public async Task Closed()
    {
        New();
        Task opening = session.OpenAsync(Cancel);
        await importer.AskedAsync(1);
        Task closing = session.DisposeAsync().AsTask();
        await DoneAsync("closed", closing);
        importer.Answer(1, root);
        await DoneAsync("opened", opening);
        await DoneAsync("closed again", session.DisposeAsync().AsTask());
        await DoneAsync("imported", session.ImportAsync(Cancel));
        Is("""
            started 1
            asked 1
            ended 1 Cancelled the folder was closed
            closed
              model none; -
            opened cancelled
              model none; -
            closed again
              model none; -
            imported ObjectDisposedException The CancellationTokenSource has been disposed.
              model none; -
            files: 
            log: Importing ROOT (generation 1)
            log: Import of ROOT cancelled after T: the folder was closed.
            """);
    }

    [AvaloniaFact]
    public async Task Reported()
    {
        New();
        session.ImportStepped += step => Say($"stepped {step.Generation} {step.Text} {step.Done}/{step.Total}");
        session.ImportPrinted += line => Say($"printed {line.Generation} {line.Line}");
        int ready = 0;
        session.AnswersReady += model => ready = (int)model.Generation;
        Task opening = session.OpenAsync(Cancel);
        await importer.AskedAsync(1);
        importer.Report(1, "of it");
        importer.Report(7, "of another");
        importer.Answer(1, root);
        await DoneAsync("opened", opening);
        importer.Report(1, "too late");
        await Wait.UntilAsync(() => ready > 0);
        Say($"answers {ready}");
        await session.DisposeAsync();
        Is("""
            started 1
            asked 1
            stepped 1 step of it 1/2
            printed 1 line of it
            ended 1 Succeeded
            opened 1
              model 1; -
            answers 1
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            """);
    }

    /// <summary>The project host of a real import: begun for it, the same one for the next, and gone with the folder.</summary>
    [AvaloniaFact]
    public async Task Hosted()
    {
        File.Delete(Path.Combine(root, "pom.xml"));
        File.WriteAllText(Path.Combine(root, "plain.iml"), """<module type="JAVA_MODULE" version="4"><component name="NewModuleRootManager"><content url="file://$MODULE_DIR$" /><orderEntry type="sourceFolder" forTests="false" /></component></module>""");
        // Written long before the import began, or it may have been written since: that asks for another.
        File.SetLastWriteTimeUtc(Path.Combine(root, "plain.iml"), Written);
        JvmProjectHost[] Hosts() => [.. ProjectHosts.Current.Where(host => host.ServedFolders.Any(folder => PathNames.Same(Path.GetFullPath(folder), Path.GetFullPath(root))))];
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        session = new(root, () => build, () => tests, () => debug, null, null, null, Cache);
        Say($"hosts {Hosts().Length}");
        await DoneAsync("opened", session.OpenAsync(Cancel));
        JvmProjectHost first = Assert.Single(Hosts());
        Say($"hosts 1, exited {first.HasExited}");
        await DoneAsync("imported", session.ImportAsync(Cancel));
        Say($"the same {ReferenceEquals(first, Assert.Single(Hosts()))}, exited {first.HasExited}");
        await session.DisposeAsync();
        Say($"hosts {Hosts().Length}, exited {first.HasExited}");
        Is("""
            hosts 0
            opened 1
              model 1; -
            hosts 1, exited False
            imported 1
              model 1; -
            the same True, exited False
            hosts 0, exited True
            files: workspace-model.json
            log: Importing ROOT (generation 1)
            log: Import of ROOT finished in T.
            log: Importing ROOT (generation 2)
            log: Import of ROOT finished in T.
            """);
    }

    /// <summary>With no link, words that hold no secret are told as they are, as at the base, though a secret's name be in them.</summary>
    [Theory]
    [InlineData("while scanning a simple key: could not find expected ':' at line 3 (missing key: name2)")]
    [InlineData("line 3:14 token recognition error at: '#1a2b3c4'")]
    [InlineData("unexpected token: version2 @ line 3, column 14")]
    [InlineData("KeyStore: loaded /etc/ssl/store1.jks, keyAlias = release2")]
    [InlineData("Execution failed for task ':signingKey'. > Task :signingKey FAILED")]
    [InlineData("primary key = customer_id2")]
    [InlineData("gradlew test --tests com.example.Login2Test --max-token 4096")]
    [InlineData("password: must have 8 characters")]
    [InlineData("The bearer authentication scheme is not supported; --password is missing")]
    [InlineData("Could not find com.auth0:java-jwt:4.4.0 or org.example:auth-token:1.2.34, see https://docs.example.org/8.0/guide.html?q=a2#sec:keys")]
    [InlineData("mvn -Drevision=3.1.42 -Dauth.enabled=true -Dbasic.auth=true, HEAD is 4b825dc642cb6eb9a060e54bf8d69288fbee4904")]
    [InlineData("Permission denied: ssh://git@example.org/repo.git")]
    public void WordsWithNoSecretAreToldAsTheyAre(string said) => Assert.Equal(said, Secrets.WithoutSure(said));

    /// <summary>What surely is a secret is told of nobody's build.</summary>
    [Theory]
    [InlineData("mvn -Dpassword=hunter -DskipTests --db-password='hunter two'", "mvn -Dpassword=(withheld) -DskipTests --db-password=(withheld)")]
    [InlineData("from https://me:hunter2@repo.example/m2?sig=hunter2 (repo)", "from https://repo.example/m2 (repo)")]
    [InlineData("curl --auth-token hunter2 -v", "curl --auth-token (withheld) -v")]
    [InlineData("Authorization: Basic hunter", "Authorization: Basic (withheld)")]
    [InlineData("{\"db.password\": \"hunter2\"}, api-key = hunter2", "{\"db.password\": (withheld)}, api-key = (withheld)")]
    [InlineData("bad ghp_hunter2ABCDEFGH01234 given", "bad (withheld) given")]
    public void WhatSurelyIsASecretIsNotTold(string said, string left)
    {
        Assert.Equal(left, Secrets.WithoutSure(said));
        Assert.Equal(left, Secrets.WithoutSure(left));
    }

    [GeneratedRegex(@"^\S+ \S+ \[\d+\] ")]
    private static partial Regex Prefix();

    [GeneratedRegex(@"(?<= (after|in)) \d+ (ms|s)")]
    private static partial Regex After();

    /// <summary>Answers each evaluation as the test says, by the order they were asked in, and heeds no cancellation.</summary>
    private sealed class Answering(Action<string> say) : IWorkspaceImporter, IImportReporter
    {
        public event Action<ImportStep>? Stepped;

        public event Action<ImportOutput>? Printed;

        /// <summary>Tells of a step and of a line, as an import of that generation.</summary>
        public void Report(long generation, string what)
        {
            Stepped?.Invoke(new(generation, "step " + what, 1, 2));
            Printed?.Invoke(new(generation, "line " + what));
        }

        private readonly List<(long Generation, TaskCompletionSource<WorkspaceCandidate> Answer)> asked = [];

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            lock (asked)
            {
                asked.Add((generation, new(TaskCreationOptions.RunContinuationsAsynchronously)));
                say($"asked {generation}{(cancellationToken.IsCancellationRequested ? " cancelled" : "")}");
                return asked[^1].Answer.Task;
            }
        }

        /// <summary>The build files are looked at first, on another thread.</summary>
        public Task AskedAsync(int count) => Wait.UntilAsync(() => { lock (asked) return asked.Count >= count; });

        private (long Generation, TaskCompletionSource<WorkspaceCandidate> Answer) At(int number)
        {
            lock (asked) return asked[number - 1];
        }

        public void Fail(int number) => At(number).Answer.SetException(new ProjectHostFailed("broken on purpose by https://me:secret@repo.example/"));

        public void Answer(int number, string root, long? generation = null)
        {
            var (asked, answer) = At(number);
            FileInfo pom = new(Path.Combine(root, "pom.xml"));
            HostBuildTarget core = new("core", ":", "core/pom.xml", "core", root + "/core", null, null, null,
                [new HostSourceSet("core:main", "main", "main", false, [new(root + "/core/src", "java", false)], null, null, null)], ["one"], [], null, null, null);
            HostWorkspaceResult result = new(generation ?? asked, root, "maven", root + "/pom.xml", null, [new(":", root)], [core],
                [new(root + "/pom.xml", new DateTimeOffset(pom.LastWriteTimeUtc).ToUnixTimeMilliseconds(), pom.Length)], null);
            HostJvm java = new("/jdk", "24", 24, null);
            answer.SetResult(new(HostModel.ToSnapshot(result, java), new(result, java, string.Empty, [])));
        }
    }
}
