using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the window's project is while builds are linked in its folder: its own build's alone, or, where the folder has none, no
/// project and the reason. Importers answer when the test says. No build tool runs.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedSessionTests : IAsyncLifetime
{
    private const string NoBuild = "The folder has no build of its own, only builds linked in it";

    private readonly string root = TestFolders.Create("linked-session-"), state = TestFolders.Create("linked-session-state-");
    private readonly Answering importer = new();
    private readonly bool serversBefore = EditorWindow.StartsLanguageServersOnOpen;

    public ValueTask InitializeAsync()
    {
        EditorWindow.StartsLanguageServersOnOpen = false;
        Pom(Path.Combine(root, "a"));
        WorkspaceTrust.Trust(root);
        return default;
    }

    public ValueTask DisposeAsync()
    {
        EditorWindow.StartsLanguageServersOnOpen = serversBefore;
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
        return default;
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Linked => Path.Combine(root, "a");

    private string Cache => Path.Combine(state, WorkspaceModelCache.FileName);

    private static void Pom(string folder, string text = "<project/>")
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "pom.xml"), text);
    }

    private static WorkspaceSlice? Slice(ProjectSession session, int place) => session.Linked.View.At(place);

    [AvaloniaFact]
    public async Task ALinkedBuildLeavesTheWindowsProjectAsItIs()
    {
        Pom(root);
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        // Each owner is given an importer of its own: what one reports is told of no other.
        int made = 0;
        ProjectSession session = new(root, () => build, () => tests, () => debug, null, () => { made++; return importer; }, null, Cache);
        List<string> told = [];
        session.ImportStarted += generation => told.Add($"started {generation}");
        session.ImportEnded += ending => told.Add($"ended {ending.Outcome} {ReferenceEquals(session.Snapshot, Slice(session, 0)?.Snapshot)}");
        session.SnapshotChanged += () => told.Add("changed");
        void AsItWas(WorkspaceSnapshot of)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Same(of, session.Snapshot);
            Assert.False(session.IsStale);
            Assert.True(session.IsWhole);
            Assert.Null(session.WhyNotWhole());
            Assert.Null(session.WhyNoBuild);
            Assert.False(session.IsImporting);
            Assert.True(session.WaitForImportAsync(Cancel).IsCompletedSuccessfully);
            Assert.Equal(["started 1", "ended Succeeded True"], told);
        }

        try
        {
            Task<WorkspaceSnapshot?> opening = session.OpenAsync(Cancel);
            importer.Answer(await importer.NextAsync(root));
            WorkspaceSnapshot own = (await opening)!;
            AsItWas(own);

            Assert.Equal(1, made);
            // Being read, failed, read, and then stale.
            Assert.Null((await session.Linked.LinkAsync(Linked, null, Cancel)).Refusal);
            Asked asked = await importer.NextAsync(Linked);
            Assert.Equal(2, made);
            AsItWas(own);
            asked.Answer.SetException(new ProjectHostFailed("broken on purpose"));
            await Wait.UntilAsync(() => Slice(session, 1)?.Health.State == SliceState.Failed);
            AsItWas(own);
            KeptLink link = Assert.Single(session.Linked.Links);
            Task reading = session.Linked.ReloadAsync(link, Cancel);
            importer.Answer(await importer.NextAsync(Linked));
            await reading;
            Assert.Equal(SliceState.Current, Slice(session, 1)!.Health.State);
            AsItWas(own);

            // Stop ends a link's import too.
            reading = session.Linked.ReloadAsync(link, Cancel);
            asked = await importer.NextAsync(Linked);
            await session.CancelAsync();
            Assert.True(asked.Stopped.IsCancellationRequested);
            importer.Answer(asked);
            await reading;
            Assert.Equal((SliceState.Stale, "Stop was pressed"), (Slice(session, 1)!.Health.State, Slice(session, 1)!.Health.Reason));
            AsItWas(own);

            // The folder's own is another matter.
            Task failing = session.ImportAsync(Cancel);
            asked = await importer.NextAsync(root);
            Assert.True(session.IsImporting);
            Assert.False(session.WaitForImportAsync(Cancel).IsCompleted);
            asked.Answer.SetException(new ProjectHostFailed("broken on purpose"));
            await Assert.ThrowsAsync<ProjectHostFailed>(() => failing);
            Assert.True(session.IsStale);
            Assert.False(session.IsWhole);
            Assert.NotNull(session.WhyNotWhole());
            Assert.Same(own, session.Snapshot);
            Assert.Same(own, Slice(session, 0)!.Snapshot);

            // Closed with one evaluated, that heeds nothing, and one that waits for its turn.
            Task<WorkspaceSnapshot> last = session.ImportAsync(Cancel);
            asked = await importer.NextAsync(root);
            Task waiting = session.Linked.ReloadAsync(link, Cancel);
            await Wait.UntilAsync(() => Logged("Importing ").Length == 7);
            Task closing = session.DisposeAsync().AsTask();
            Assert.Same(closing, session.DisposeAsync().AsTask());
            await Wait.ForTaskAsync(waiting, TimeSpan.FromSeconds(10));
            Assert.False(closing.IsCompleted);
            importer.Answer(asked);
            await Wait.ForTaskAsync(closing, TimeSpan.FromSeconds(10));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => last);
            Assert.Equal(0, importer.Waiting);
            Assert.False(ProjectHosts.IsLeased(root) || ProjectHosts.IsLeased(LinkAdmission.Folder(Linked)));
            Assert.Equal(2, Logged(": the folder was closed.").Length);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    private string[] Logged(string what)
    {
        IdeLog.Flush();
        using StreamReader log = new(new FileStream(IdeLog.PathOf(IdeLog.Ide), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return [.. log.ReadToEnd().Split('\n').Where(line => line.Contains(Path.GetFileName(root), StringComparison.Ordinal) && line.Contains(what, StringComparison.Ordinal))];
    }

    /// <summary>A folder with no build is refused as it always was, until a build is linked in it; it is then no broken project but none,
    /// and one again once it has a build file and is reloaded.</summary>
    [AvaloniaFact]
    public async Task AFolderWithOnlyLinkedBuildsSaysSoAndIsNotImported()
    {
        const string refused = "the folder has no Maven build";
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.WorkspaceImporter, window.WorkspaceCache) = (() => importer, Cache);
        window.Show();
        try
        {
            Task opening = window.OpenWorkspaceAsync(root, Cancel);
            (await importer.NextAsync(root)).Answer.SetException(new ProjectHostFailed(refused));
            await Wait.ForTaskAsync(opening, TimeSpan.FromSeconds(20));
            ProjectSession session = window.Session!;
            WayfarerTools tools = new(window);
            Assert.True(window.ImportBanner.IsVisible);
            Assert.Equal(refused, window.ImportBannerText.Text);
            Assert.Null(session.WhyNoBuild);
            Assert.Null(window.Actions[EditorActions.Build].WhyNot!());
            Assert.StartsWith("not read: the import failed", (await tools.GetWorkspace(cancel: Cancel)).Import, StringComparison.Ordinal);

            Assert.Null((await session.Linked.LinkAsync(Linked, null, Cancel)).Refusal);
            importer.Answer(await importer.NextAsync(Linked));
            await Wait.UntilAsync(() => Slice(session, 1)?.Snapshot is not null);
            Assert.Null(session.Snapshot);
            // From its first link on, without a reload.
            await Wait.UntilAsync(() => session.WhyNoBuild is not null && !window.ImportBanner.IsVisible);
            Assert.Null(window.Actions[EditorActions.Build].WhyNot!());

            await ReloadAsync();
            Assert.False(window.ImportBanner.IsVisible);
            await NoProjectAsync(session);

            // As it is opened too: the links are read from their files, and the folder is not asked for.
            await Wait.UntilAsync(() => Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*").Any());
            await Wait.ForTaskAsync(window.OpenWorkspaceAsync(root, Cancel), TimeSpan.FromSeconds(20));
            Assert.NotSame(session, window.Session);
            session = window.Session!;
            await Wait.UntilAsync(() => Slice(session, 1)?.Snapshot is not null);
            Assert.False(window.ImportBanner.IsVisible);
            await NoProjectAsync(session);

            Pom(root);
            Task again = window.TryImportAgainAsync();
            importer.Answer(await importer.NextAsync(root));
            await Wait.ForTaskAsync(again, TimeSpan.FromSeconds(20));
            Assert.NotNull(session.Snapshot);
            Assert.Null(session.WhyNoBuild);
            Assert.Null(window.Actions[EditorActions.Build].WhyNot!());
            Assert.Equal("read", (await tools.GetWorkspace(cancel: Cancel)).Import);

            // Its build file goes while the window is open: it is told, once.
            int changes = 0;
            session.SnapshotChanged += () => changes++;
            File.Delete(Path.Combine(root, "pom.xml"));
            CancellationToken servers = Servers(window);
            Assert.False(servers.IsCancellationRequested);
            await Wait.UntilAsync(() => session.WhyNoBuild is not null && changes > 0);
            // The language servers of the model that was go with it, and nothing is let go of again as the folder is looked at again.
            Assert.True(servers.IsCancellationRequested);
            servers = Servers(window);
            await NoProjectAsync(session);
            Assert.False(servers.IsCancellationRequested);
            Assert.Equal(1, changes);

            // With its last link gone it is refused as at first, unasked.
            Assert.Null(await session.Linked.UnlinkAsync(Assert.Single(session.Linked.Links), Cancel));
            (await importer.NextAsync(root)).Answer.SetException(new ProjectHostFailed(refused));
            await Wait.UntilAsync(() => window.ImportBanner.IsVisible);
            Assert.Equal(refused, window.ImportBannerText.Text);
            Assert.Null(session.WhyNoBuild);
            Assert.Null(window.Actions[EditorActions.Build].WhyNot!());
            // The model it had went as it became a container.
            Assert.StartsWith("not read: the import failed", (await tools.GetWorkspace(cancel: Cancel)).Import, StringComparison.Ordinal);
            Assert.Equal(0, importer.Waiting);

            async Task ReloadAsync() => await Wait.ForTaskAsync(window.TryImportAgainAsync(), TimeSpan.FromSeconds(20));

            async Task NoProjectAsync(ProjectSession of)
            {
                Assert.Equal(NoBuild, of.WhyNoBuild);
                Assert.Null(of.Snapshot);
                Assert.False(of.IsStale);
                Assert.True(of.IsWhole);
                Assert.Null(of.WhyNotWhole());
                Assert.False(of.IsImporting);
                // The linked build has a model, so the window works with that; it has no main class.
                foreach (string action in new[] { EditorActions.Build, EditorActions.RunTests, EditorActions.DebugTests, EditorActions.RunAllTests })
                {
                    Assert.True(window.Actions[action].Available(), action);
                    Assert.Null(window.Actions[action].WhyNot!());
                }
                Assert.True(window.Actions[EditorActions.ReloadProject].Available());
                window.Actions.TryExecute(EditorActions.Run);
                Assert.Equal("No main class was found in this workspace.", window.StatusText);
                window.Actions.TryExecute(EditorActions.Debug);
                Assert.Equal("No main class was found in this workspace.", window.DebugTool.Status);

                // What gets as far as the build tool is refused there, and imports nothing.
                ProcessResult built = await of.BuildAsync(".", cancellationToken: Cancel);
                Assert.Equal((1, NoBuild + "."), (built.ExitCode, Assert.Single(built.Output).Line));
                Assert.Contains($"Build failed: {NoBuild}.", window.BuildTool.Output);
                Assert.Equal(NoBuild + ".", (await Assert.ThrowsAsync<InvalidOperationException>(() => of.ImportAsync(Cancel))).Message);
                Assert.Equal("none: the folder has no build of its own, only builds linked in it", (await tools.GetWorkspace(cancel: Cancel)).Import);
                // An agent's work is of the linked build: its modules are the ones there are.
                Assert.StartsWith("Module 'none' is not in this project. workspace lists: ", (await Assert.ThrowsAnyAsync<Exception>(() => tools.Build("none", cancel: Cancel))).Message, StringComparison.Ordinal);
                await ReloadAsync();
                Assert.False(window.ImportBanner.IsVisible);
                Assert.Equal(0, importer.Waiting);
            }
        }
        finally
        {
            Task? closed = window.Session?.DisposeAsync().AsTask();
            window.Close();
            if (closed is not null) await Wait.ForTaskAsync(closed, TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>The folder's build goes while links stand: whichever way it is found out, whoever reads the model it had has none any more, its language server ends, and
    /// they are let go of once.</summary>
    [AvaloniaTheory]
    [InlineData("reload")]
    [InlineData("refresh problems")]
    [InlineData("input")]
    [InlineData("link")]
    [InlineData("link after input")]
    public async Task WhateverFindsTheBuildGoneTheModelItHadGoesWithIt(string how)
    {
        Pom(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.WorkspaceImporter, window.WorkspaceCache) = (() => importer, Cache);
        window.Show();
        try
        {
            Task opening = window.OpenWorkspaceAsync(root, Cancel);
            importer.Answer(await importer.NextAsync(root));
            await Wait.ForTaskAsync(opening, TimeSpan.FromSeconds(20));
            ProjectSession session = window.Session!;
            if (!how.StartsWith("link", StringComparison.Ordinal))
            {
                Assert.Null((await session.Linked.LinkAsync(Linked, null, Cancel)).Refusal);
                importer.Answer(await importer.NextAsync(Linked));
                await Wait.UntilAsync(() => Slice(session, 1)?.Snapshot is not null);
            }
            TestLanguageSession.Install(window, root, "java", (_, _, _) => Task.FromResult<System.Text.Json.JsonElement?>(TestLanguageSession.Json("1")));
            JvmLanguageSession reads = new(root, string.Empty, state, (_, _) => throw new InvalidOperationException(), _ => null, _ => null, session.Imports);
            WorkspaceImportSession.ModelHold hold = session.Imports.Hold()!;
            Assert.True(reads.KotlinRoute.IsGiven && reads.KotlinHasNewerThan(null));
            Assert.Equal(HoldEnd.None, hold.End);
            CancellationToken servers = Servers(window);

            File.Delete(Path.Combine(root, "pom.xml"));
            switch (how)
            {
                case "reload":
                    await Wait.ForTaskAsync(window.TryImportAgainAsync(), TimeSpan.FromSeconds(20));
                    break;
                case "refresh problems":
                    await Wait.ForTaskAsync(window.RefreshProblemsAsync(), TimeSpan.FromSeconds(20));
                    break;
                case "link" or "link after input":
                    // The file's loss may be heard of before the link is there: the folder is imported then, until the link says that it has no build to import.
                    if (how != "link") await Wait.UntilAsync(() => importer.Waiting > 0, "the folder to be imported");
                    Assert.Null((await session.Linked.LinkAsync(Linked, null, Cancel)).Refusal);
                    importer.Answer(await importer.NextAsync(Linked, passing: root));
                    break;
            }
            await Wait.UntilAsync(() => session.WhyNoBuild is not null && servers.IsCancellationRequested);
            Assert.Null(session.Imports.State.Current);
            Assert.Null(session.Imports.Hold());
            Assert.Equal(HoldEnd.Left, hold.End);
            Assert.False(reads.KotlinRoute.IsGiven || reads.KotlinHasNewerThan(null));
            Assert.False(window.ImportBanner.IsVisible);
            // Once: those there are now stay, however often the folder is looked at again.
            servers = Servers(window);
            await Wait.ForTaskAsync(window.TryImportAgainAsync(), TimeSpan.FromSeconds(20));
            await Wait.ForTaskAsync(window.RefreshProblemsAsync(), TimeSpan.FromSeconds(20));
            Dispatcher.UIThread.RunJobs();
            Assert.False(servers.IsCancellationRequested);
            Assert.Equal(0, importer.Waiting);
        }
        finally
        {
            Task? closed = window.Session?.DisposeAsync().AsTask();
            window.Close();
            if (closed is not null) await Wait.ForTaskAsync(closed, TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>What ends the work of the window's language servers.</summary>
    private static CancellationToken Servers(EditorWindow window) =>
        ((CancellationTokenSource)typeof(EditorWindow).GetField("semanticLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!).Token;

    private sealed record Asked(string Root, long Generation, CancellationToken Stopped)
    {
        public TaskCompletionSource<WorkspaceCandidate> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Answering : IWorkspaceImporter
    {
        private readonly ConcurrentQueue<Asked> asked = [];

        public int Waiting => asked.Count;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Asked asking = new(workspaceRoot, generation, cancellationToken);
            asked.Enqueue(asking);
            return asking.Answer.Task;
        }

        /// <param name="folder">The folder that has to be asked for next.</param>
        /// <param name="passing">One that may be asked for before it, and is let go of unanswered once it is cancelled.</param>
        public async Task<Asked> NextAsync(string folder, string? passing = null)
        {
            Asked? next = null;
            await Wait.UntilAsync(() => asked.TryDequeue(out next));
            while (passing is not null && PathNames.Same(LinkAdmission.Folder(passing), LinkAdmission.Folder(next!.Root)))
            {
                Asked passed = next;
                passed.Stopped.Register(() => passed.Answer.TrySetCanceled(passed.Stopped));
                await Wait.UntilAsync(() => asked.TryDequeue(out next));
            }
            Assert.True(PathNames.Same(LinkAdmission.Folder(folder), LinkAdmission.Folder(next!.Root)), $"{next.Root} was asked for, not {folder}");
            return next;
        }

        public void Answer(Asked one)
        {
            string folder = LinkAdmission.Folder(one.Root);
            FileInfo pom = new(Path.Combine(folder, "pom.xml"));
            HostJvm java = new("/jdk", "24", 24, null);
            HostWorkspaceResult result = new(one.Generation, folder, "maven", pom.FullName, null, [new(":", folder)], [],
                [new(pom.FullName, new DateTimeOffset(pom.LastWriteTimeUtc).ToUnixTimeMilliseconds(), pom.Length)], null);
            one.Answer.SetResult(new(HostModel.ToSnapshot(result, java), new(result, java, string.Empty, [])));
        }
    }
}
