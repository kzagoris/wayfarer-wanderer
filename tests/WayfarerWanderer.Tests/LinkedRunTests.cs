using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Two builds linked in a folder that has none of its own, desktop (Gradle) and server (Maven), worked on by their real wrappers: each has a module core with classes of
/// the same names, and asks for a JDK of its own. What needs no build tool is in <see cref="LinkedWorkTests"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class LinkedRunTests : IAsyncLifetime
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(3);

    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-runs-")), state = TestFolders.Create("linked-runs-state-");
    private readonly BuildToolWindow buildWindow = new();
    private readonly RecordedRuns runs = new() { Real = new ChildProcessRunner() };
    private ProjectSession? open;

    public async ValueTask InitializeAsync()
    {
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.Trust(root);
    }

    public async ValueTask DisposeAsync()
    {
        if (open is not null) await open.DisposeAsync();
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ProjectSession Session => open!;

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(file))!);
        File.WriteAllText(In(file), text);
    }

    private void Builds(int desktop, int server) => RealBuilds.Make(root, desktop, server);

    private string Output => string.Join('\n', buildWindow.Output);

    private RealBuilds.Seen Said(string of) => RealBuilds.Seen.Of(buildWindow.Output.Last(line => line.StartsWith($"seen {of}|", StringComparison.Ordinal)));

    private JvmOwnerKey Owner(string folder) => Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))).Build!.Key;

    private SelectedBuild Build(string folder) => Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder)));

    /// <summary>That what started since the last look was a build's wrapper in its folder, or a program of it.</summary>
    private void StartedBy(string folder, string wrapper, bool alone = true)
    {
        ProcessStartInfo[] since;
        lock (runs.Starts)
        {
            since = [.. runs.Starts];
            runs.Starts.Clear();
        }
        Assert.NotEmpty(since);
        Assert.All(since, start => Assert.True(PathNames.Within(start.WorkingDirectory, In(folder)), start.WorkingDirectory));
        string script = In(folder, OperatingSystem.IsWindows() ? wrapper + (wrapper == "mvnw" ? ".cmd" : ".bat") : wrapper);
        ProcessStartInfo[] others = [.. since.Where(start => !string.Join('\n', start.ArgumentList.Prepend(start.FileName).Append(start.Arguments)).Contains(script, StringComparison.OrdinalIgnoreCase))];
        Assert.Equal(alone ? 0 : 1, others.Length);
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task EachBuildIsWorkedOnByItsOwnWrapperInItsFolderOnItsJdkWithItsClasses()
    {
        int[] jdks = RealBuilds.Jdks();
        Builds(jdks[0], jdks[1]);
        open = new(root, () => buildWindow, () => new TestToolWindow(), () => new DebugToolWindow(), builds: new JvmBuild(runs), cache: Path.Combine(state, WorkspaceModelCache.FileName));
        foreach (string build in new[] { "desktop", "server" })
        {
            Assert.Null((await Session.Linked.LinkAsync(In(build), null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => Session.Linked.Builds.Any(one => PathNames.Same(one.Snapshot.Root, In(build))), build + " to be imported", () => string.Join('\n', Session.Linked.View.Slices.Select(slice => slice.Health)), Long);
        }
        Assert.Null(Session.Snapshot);
        JvmOwnerKey desktop = Owner("desktop"), server = Owner("server");

        // Generated sources: each build writes its own, and leaves the other's.
        GeneratedSourceRoot Made(string build) => Assert.Single(GeneratedSources.Of(Build(build).Snapshot), root => !root.Set.IsTest);
        Assert.Equal((GeneratedSourceState.Missing, GeneratedSourceState.Missing), (Made("desktop").State, Made("server").State));
        Assert.True((await Session.GenerateSourcesAsync([Made("desktop")], Cancel, desktop)).ExitCode == 0, Output);
        StartedBy("desktop", "gradlew");
        Assert.Equal((GeneratedSourceState.Present, GeneratedSourceState.Missing), (Made("desktop").State, Made("server").State));
        Assert.True((await Session.GenerateSourcesAsync([Made("server")], Cancel, server)).ExitCode == 0, Output);
        StartedBy("server", "mvnw");
        Assert.Equal(GeneratedSourceState.Present, Made("server").State);

        // Build.
        string gradleClass = In("desktop", "core", "build", "classes", "java", "main", "example", "Main.class"), mavenClass = In("server", "core", "target", "classes", "example", "Main.class");
        if (File.Exists(mavenClass)) File.Delete(mavenClass);
        Assert.True((await Session.BuildAsync("core", cancellationToken: Cancel, owner: desktop)).ExitCode == 0, Output);
        StartedBy("desktop", "gradlew");
        Assert.Equal((true, false), (File.Exists(gradleClass), File.Exists(mavenClass)));
        Assert.True((await Session.BuildAsync("core", cancellationToken: Cancel, owner: server)).ExitCode == 0, Output);
        StartedBy("server", "mvnw");
        Assert.True(File.Exists(mavenClass));

        // Run.
        JvmLaunchConfiguration main = new() { Name = "Main", Module = "core", MainClass = "example.Main" };
        Assert.True((await Session.RunAsync(main with { Owner = desktop }, Cancel)).ExitCode == 0, Output);
        RealBuilds.Seen first = Said("main");
        StartedBy("desktop", "gradlew");
        Assert.True((await Session.RunAsync(main with { Owner = server }, Cancel)).ExitCode == 0, Output);
        RealBuilds.Seen second = Said("main");
        StartedBy("server", "mvnw", alone: false);
        Differ(first, second, "main");

        // Test.
        foreach ((JvmOwnerKey owner, string build, string wrapper) in new[] { (desktop, "desktop", "gradlew"), (server, "server", "mvnw") })
        {
            TestRunResult result = await Session.RunTestsAsync(TestSelector.ForMethod(owner.System, "core", "example.MainTest", "says") with { Owner = owner }, cancellationToken: Cancel);
            Assert.True(result.ExitCode == 0, Output);
            Assert.Equal(TestOutcome.Passed, Assert.Single(result.Cases).Outcome);
            Assert.Equal(TestOutcome.Passed, Session.TestOutcomeFor("example.MainTest", "says", "core", owner: owner));
            StartedBy(build, wrapper);
        }
        Differ(RealBuilds.Seen.Of(File.ReadAllText(In("desktop", "core", "seen.txt"))), RealBuilds.Seen.Of(File.ReadAllText(In("server", "core", "seen.txt"))), "test");

        // A Gradle task, with its build stated or as the one Gradle build there is.
        foreach (JvmOwnerKey? owner in new[] { desktop, null })
        {
            Assert.True((await Session.RunSavedGradleTaskAsync(":core:where", [], "Running where…", Cancel, owner)).ExitCode == 0, Output);
            StartedBy("desktop", "gradlew");
            string[] seen = buildWindow.Output.Single(line => line.StartsWith("seen task|", StringComparison.Ordinal)).Split('|');
            Assert.Contains("gradle-" + System.Text.RegularExpressions.Regex.Match(File.ReadAllText(In("desktop", "gradle", "wrapper", "gradle-wrapper.properties")), @"gradle-([\d.]+)-").Groups[1].Value, seen[1], StringComparison.Ordinal);
            Assert.True(PathNames.Same(seen[2], In("desktop")), seen[2]);
        }

        // Not told which: nothing runs. Nothing was written to the folder around them but the results of tests.
        Assert.Equal(1, (await Session.BuildAsync("core", cancellationToken: Cancel)).ExitCode);
        Assert.Contains("Which 'core' is meant cannot be told. 2 builds have it: desktop (Gradle), server (Maven).", Output, StringComparison.Ordinal);
        Assert.Empty(runs.Starts);
        Assert.Equal([".wayfarer", "desktop", "server"], Directory.EnumerateFileSystemEntries(root).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));

        // Java itself held as it is about to start, and its build unlinked there.
        TaskCompletionSource let = new(TaskCreationOptions.RunContinuationsAsynchronously), about = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Held = async start =>
        {
            if (!Path.GetFileNameWithoutExtension(start.FileName).Equals("java", StringComparison.OrdinalIgnoreCase)) return;
            about.TrySetResult();
            await let.Task;
        };
        Task<ProcessResult> held = Session.RunAsync(main with { Owner = server }, Cancel);
        await Task.WhenAny(about.Task, held).WaitAsync(Long, Cancel);
        Assert.False(held.IsCompleted);
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        let.SetResult();
        Assert.NotEqual(0, (await held).ExitCode);
        Assert.Contains("is not linked now", Output, StringComparison.Ordinal);
        Assert.DoesNotContain(buildWindow.Output, line => line.StartsWith("seen main|", StringComparison.Ordinal));
        StartedBy("server", "mvnw");

        void Differ(RealBuilds.Seen gradle, RealBuilds.Seen maven, string set)
        {
            RealBuilds.Is(gradle, Session.Linked, root, "desktop", "server", jdks[0], set);
            RealBuilds.Is(maven, Session.Linked, root, "server", "desktop", jdks[1], set);
        }
    }
}
