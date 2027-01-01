// From Passenger 92c0fbf23 tests/Passenger.Tests/McpWorktreesTests.cs, MIT (notices/Passenger/LICENSE): its cases of what
// answers about a worktree, of folders with no build, and those of what Wayfarer's do otherwise.
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Updates;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Wayfarers with no window that answer an agent about other worktrees of its open folder's repository: started by
/// the built app's own <c>--mcp</c> or <c>--mcp-attach</c>, each on one worktree, and gone with it, with the agent or unasked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpWorktreeChildrenTests : IDisposable
{
    private readonly WorktreeRig rig = new();
    private readonly string main;
    private readonly string inside;
    private readonly string beside;

    public McpWorktreeChildrenTests()
    {
        (main, inside, beside) = (rig.Main, rig.Inside, rig.Beside);
        File.WriteAllText(Path.Combine(main, ".gitignore"), ".wt/\n");
        File.WriteAllText(Path.Combine(main, "Main.java"), "class Main {}\n");
        Directory.CreateDirectory(Path.Combine(main, "sub"));
        File.WriteAllText(Path.Combine(main, "sub", "Notes.txt"), "a needle below\n");
        rig.Commit();
        File.WriteAllText(Path.Combine(inside, "Main.java"), "class First {}\n");
        File.WriteAllText(Path.Combine(beside, "Main.java"), "class Second {}\n");
    }

    public void Dispose() => rig.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Of(string tree) => new() { ["path"] = Path.Combine(tree, "Main.java") };

    private static string Text(CallToolResult answer) => McpWindowTests.Text(answer);

    /// <summary>Two agents on one connection, asking at once, each about its own worktree: each is answered about its own, its
    /// paths in full, and a change is made in one alone; a worktree removed straight after a call leaves nothing, and one made
    /// again under its name is answered about by another; and all of them go with the agent.</summary>
    [Fact]
    public async Task TwoAgentsEachInItsOwnWorktreeAreAnsweredAboutTheirOwnCode()
    {
        Process agents = rig.Start(LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agents);
        CallToolResult[] both = await Task.WhenAll(McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside)), McpWindowTests.CallAsync(client, McpTools.EditorText, Of(beside)),
            McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside)));
        Assert.Contains("class First", Text(both[0]), StringComparison.Ordinal);
        Assert.Contains("class Second", Text(both[1]), StringComparison.Ordinal);
        Assert.Contains("class First", Text(both[2]), StringComparison.Ordinal);
        WorktreeClaims.Claimed[] running = rig.Claims();
        // Two first calls at once about one worktree share its start.
        Assert.Equal([beside, inside], running.Select(each => each.Worktree).Order(StringComparer.Ordinal));
        Assert.All(running, each => Assert.True(each.ProcessId > 0));

        Assert.Contains("class Main", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, new() { ["path"] = "Main.java" })), StringComparison.Ordinal);
        string found = Text(await McpWindowTests.CallAsync(client, McpTools.FindInFiles, new() { ["text"] = "needle", ["directory"] = inside }));
        Assert.Contains(JsonSerializer.Serialize(Path.Combine(inside, "sub", "Notes.txt")).Trim('"'), found, StringComparison.Ordinal);
        await McpWindowTests.CallAsync(client, McpTools.Edit, new() { ["path"] = Path.Combine(inside, "Main.java"), ["oldText"] = "First", ["newText"] = "Changed" });
        Assert.Equal(["class Changed {}\n", "class Main {}\n", "class Second {}\n"], ((string[])[inside, main, beside]).Select(tree => File.ReadAllText(Path.Combine(tree, "Main.java"))));

        // Straight after a call, as an agent's helper ends and its worktree goes with it.
        int second = running.Single(each => each.Worktree == beside).ProcessId;
        await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(beside));
        await TestGit.RunAsync(main, "worktree", "remove", "--force", beside);
        Assert.False(Path.Exists(beside));
        await TestGit.RunAsync(main, "worktree", "add", "-q", "-b", "again", beside);
        Assert.Contains("class Main", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(beside))), StringComparison.Ordinal);
        Assert.False(DotnetProcesses.Runs(second), "The Wayfarer that read the worktree before answers about the one made in its place");
        int again = rig.Claims().Single(each => each.Worktree == beside).ProcessId;
        Assert.NotEqual(second, again);

        await TestGit.RunAsync(main, "worktree", "remove", "--force", beside);
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(again), "the Wayfarer on a worktree removed to end");
        await McpWindowTests.Refused(client, McpTools.EditorText, Of(beside));
        // Its claim goes a moment after it, once the daemons it started have ended.
        await Wait.UntilAsync(() => rig.Claims().Length == 1, "the claim on the worktree removed to go");
        int first = Assert.Single(rig.Claims()).ProcessId;
        Assert.True(Directory.Exists(HelperFolders.Of(first)));

        await WorktreeRig.EndAsync(agents);
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(first), "the other worktree's Wayfarer to end with its agent's");
        Assert.Empty(rig.Claims());
        Assert.All((int[])[first, second, again], id => Assert.False(Directory.Exists(HelperFolders.Of(id)), $"The Wayfarer {id} left its temporary folder"));
    }

    /// <summary>One nobody asks about ends once it has gone unasked long enough, not before, and a later call starts another.</summary>
    [Fact]
    public async Task OneNobodyAsksAboutEndsAndALaterCallStartsAnother()
    {
        TimeSpan idle = TimeSpan.FromSeconds(4);
        Process agents = rig.StartWith(new() { [WorktreeRoom.IdleVariable] = $"{idle.TotalMilliseconds}" }, LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agents);
        Assert.Contains("class First", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside))), StringComparison.Ordinal);
        long answered = Stopwatch.GetTimestamp();
        int used = Assert.Single(rig.Claims()).ProcessId;
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(used), "the Wayfarer on a worktree nobody asks about to end");
        Assert.True(Stopwatch.GetElapsedTime(answered) > idle - TimeSpan.FromSeconds(1), $"It ended {Stopwatch.GetElapsedTime(answered).TotalSeconds:0.0} s after it answered");
        Assert.Contains("class First", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside))), StringComparison.Ordinal);
        Assert.NotEqual(used, Assert.Single(rig.Claims()).ProcessId);
        await WorktreeRig.EndAsync(agents);
    }

    /// <summary>What answers about a worktree trusts it alone: another repository opened there is not trusted, a build it links
    /// to outside is none of its builds, and started on a folder outside its worktree it opens nothing.</summary>
    [Fact]
    public async Task ItTrustsItsWorktreeAloneAndOpensNothingOutsideIt()
    {
        string other = Path.Combine(rig.Aside, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "settings.gradle"), "throw new RuntimeException('it ran')\n");
        TestGit.Init(other);
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(inside, "linked"), other);
        }
        Dictionary<string, string> alone = new() { [McpNames.WorktreeVariable] = inside };
        Process one = rig.StartWith(alone, LaunchArguments.McpFlag, inside);
        await using (McpClient client = await WorktreeRig.ClientAsync(one))
        {
            JsonElement workspace = McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.Workspace, []));
            Assert.Equal("trusted", workspace.GetProperty("trust").GetString());
            Assert.False(workspace.TryGetProperty("builds", out _));
            Assert.NotEqual("trusted", McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.Open, new() { ["path"] = other })).GetProperty("trust").GetString());
            await McpWindowTests.Refused(client, McpTools.Build, []);
            Assert.False(Directory.Exists(Path.Combine(other, ".gradle")));
            await WorktreeRig.EndAsync(one);
        }

        Process outside = rig.StartWith(alone, LaunchArguments.McpFlag, other);
        await Wait.UntilAsync(() => outside.HasExited, "a Wayfarer started outside its worktree to end");
        Assert.Equal(2, outside.ExitCode);
    }

    /// <summary>As many answer at once on the machine as it has room for, whichever agents' they are: another agent's first call
    /// is refused while each is in use, naming no folder of theirs, and once they rest the one at rest longest makes room.</summary>
    [Fact]
    public async Task AnotherAgentsCallIsRefusedWhileEachIsInUseAndTakesTheRoomOfTheOneAtRestLongest()
    {
        int most = WorktreeRoom.Most(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        string[] trees = [inside, beside, .. Enumerable.Range(2, most - 1).Select(i => $"{beside}-{i}")];
        foreach (string tree in trees.Skip(2))
        {
            await TestGit.RunAsync(main, "worktree", "add", "-q", "-b", Path.GetFileName(tree), tree);
        }
        string another = trees[most];
        Process its = rig.Start(LaunchArguments.McpFlag, main), others = rig.StartWith(new() { [WorktreeRoom.RestingVariable] = "1" }, LaunchArguments.McpFlag, main);
        await using McpClient busy = await WorktreeRig.ClientAsync(its), waiting = await WorktreeRig.ClientAsync(others);
        foreach (string tree in trees.Take(most))
        {
            await McpWindowTests.CallAsync(busy, McpTools.EditorText, Of(tree));
        }
        int[] running = [.. rig.Claims().Select(each => each.ProcessId)];
        await Wait.UntilAsync(() => rig.Claims().Count(each => each.Unused is not null) == most, "each to be said at rest");
        // At rest by the one who asks, and in use by the one who claimed them, whose word it is.
        string refused = Text(await McpWindowTests.Refused(waiting, McpTools.EditorText, Of(another)));
        Assert.Contains("all are in use", refused, StringComparison.Ordinal);
        Assert.DoesNotContain(trees.Take(most), tree => refused.Contains(tree, StringComparison.Ordinal));
        Assert.Equal(running.Order(), rig.Claims().Select(each => each.ProcessId).Order());
        await WorktreeRig.EndAsync(its);

        Process first = rig.StartWith(new() { [WorktreeRoom.RestingVariable] = "1" }, LaunchArguments.McpFlag, main);
        await using McpClient rested = await WorktreeRig.ClientAsync(first);
        foreach (string tree in trees.Take(most))
        {
            await McpWindowTests.CallAsync(rested, McpTools.EditorText, Of(tree));
        }
        await Wait.UntilAsync(() => rig.Claims().Count(each => each.Unused is not null) == most, "each to rest");
        await Task.WhenAll(McpWindowTests.CallAsync(waiting, McpTools.EditorText, Of(another)), McpWindowTests.CallAsync(waiting, McpTools.FindInFiles, new() { ["text"] = "needle", ["directory"] = another }));
        Assert.Equal(trees.Skip(1).Order(StringComparer.Ordinal), rig.Claims().Select(each => each.Worktree).Order(StringComparer.Ordinal));
        await WorktreeRig.EndAsync(first);
        await WorktreeRig.EndAsync(others);
    }

    /// <summary>Through a relay the call the window sends on is answered by what the relay starts, which goes as the relay does;
    /// and the relay's own update counts it as no other copy of the app.</summary>
    [Fact]
    public async Task ARelaySendsTheCallOnAndEndsWhatAnswersWithItself()
    {
        Process relay = rig.Start(LaunchArguments.McpAttachFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(relay);
        Assert.Contains("class First", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside), TimeSpan.FromMinutes(1))), StringComparison.Ordinal);
        int child = Assert.Single(rig.Claims()).ProcessId;
        rig.InItsState(() =>
        {
            Assert.True(WorktreeClaims.Holds(child));
            Assert.Equal([999999], new Copies([child, 999999]).BlockingProcesses());
            Assert.Equal([999999], new Copies([child, 999999]).Others().Select(each => each.ProcessId));
        });
        await WorktreeRig.EndAsync(relay);
        Assert.False(DotnetProcesses.Runs(child), "The Wayfarer a relay started for a worktree runs on without it");
        Assert.Empty(rig.Claims());
    }

    /// <summary>A relay run from an AppImage starts what answers from the image, never from the mount that goes with the relay.
    /// As the app updates, that ends before the relay lets go of the image, and the relay from the updated one, on the same
    /// connection, starts another when asked.</summary>
    [Fact]
    public async Task OneStartedFromAnAppImageEndsAsTheRelayFollowsAnUpdate()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("An AppImage is Linux's");
            return;
        }
        // What the image's runtime does: it says where the image and its mount are, and becomes the program in it.
        string image = Path.Combine(rig.State, "Wayfarer.AppImage"), starts = Path.Combine(rig.State, "starts.txt"), mount = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        File.WriteAllText(image, $"#!/bin/sh\necho \"$$ $1\" >> '{starts}'\nexport APPIMAGE='{image}' APPDIR='{mount}'\nexec '{mount}/WayfarerWanderer.App' \"$@\"\n");
        File.SetUnixFileMode(image, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string[] Started() => File.Exists(starts) ? File.ReadAllLines(starts) : [];

        Process relay = rig.StartWith(new() { ["APPIMAGE"] = image, ["APPDIR"] = mount }, LaunchArguments.McpAttachFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(relay);
        Assert.Contains("class First", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside), TimeSpan.FromMinutes(1))), StringComparison.Ordinal);
        int child = Assert.Single(rig.Claims()).ProcessId;
        Assert.Contains($"{child} {LaunchArguments.McpFlag}", Started());

        rig.InItsState(() => McpProxy.OrderFollowing(relay.Id));
        bool ended = false;
        try
        {
            using (Process signal = Process.Start("kill", ["-TERM", $"{relay.Id}"]))
            {
                await signal.WaitForExitAsync(Cancel);
            }
            await Wait.UntilAsync(() =>
            {
                bool gone = false;
                rig.InItsState(() => gone = McpProxy.LetGo(relay.Id));
                ended = !DotnetProcesses.Runs(child);
                return gone;
            }, "the relay to let go of the image", () => rig.Logs());
            Assert.True(ended, "What answered about the worktree still ran from the image as the relay let go of it");
            await Wait.UntilAsync(() => rig.Claims().Length == 0, "its claim to go");
            Assert.DoesNotContain($"{relay.Id} {LaunchArguments.McpAttachFlag}", Started());
        }
        finally
        {
            rig.InItsState(() => McpProxy.Unordered(relay.Id));
        }

        Assert.Contains("class First", Text(await McpWindowTests.CallAsync(client, McpTools.EditorText, Of(inside), TimeSpan.FromMinutes(1))), StringComparison.Ordinal);
        Assert.Contains($"{relay.Id} {LaunchArguments.McpAttachFlag}", Started());
        int next = Assert.Single(rig.Claims()).ProcessId;
        Assert.NotEqual(child, next);
        Assert.Contains($"{next} {LaunchArguments.McpFlag}", Started());
        await WorktreeRig.EndAsync(relay);
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(next) && rig.Claims().Length == 0, "what the updated relay started to end with it");
    }

    /// <summary>An edit that could not be saved is taken back where only this Wayfarer would have it, and said not to be made.</summary>
    [AvaloniaFact]
    public async Task AnEditThatCannotBeSavedIsTakenBack()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }
        WorkspaceTrust.Trust(main);
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.AgentsUnattended, window.AnswersForWorktree) = (true, true);
        window.Show();
        string folder = Path.Combine(main, "sub"), file = Path.Combine(folder, "Notes.txt");
        try
        {
            await window.OpenWorkspaceAsync(main, Cancel);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            OpenDocument open = window.OpenDocumentBehind(file);
            File.SetUnixFileMode(file, UnixFileMode.UserRead);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            string refused = Text(await McpWindowTests.Refused(agent, McpTools.Edit, new() { ["path"] = file, ["oldText"] = "needle", ["newText"] = "pin" }));
            Assert.Contains("was not changed", refused, StringComparison.Ordinal);
            Assert.False(open.IsModified);
            Assert.Equal("a needle below\n", open.Text.Snapshot.ToString());
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            window.Close();
            WorkspaceTrust.TakeBack(main);
        }
    }

    /// <summary>What a replacement in several files changed is taken back where it is given up before they are saved, where
    /// none can be saved, and where the disk's own text can't be read either; none of it is counted as made.</summary>
    [AvaloniaFact]
    public async Task AReplacementThatIsNotSavedIsTakenBack()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }
        WorkspaceTrust.Trust(main);
        string folder = Path.Combine(main, "sub");
        string[] files = [.. Enumerable.Range(0, 3).Select(each => Path.Combine(folder, $"Each{each}.txt"))];
        foreach (string file in files)
        {
            File.WriteAllText(file, "a token here\n");
        }
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.AgentsUnattended, window.AnswersForWorktree, window.ReplaceBatchLimit) = (true, true, 1);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(main, Cancel);
            SearchQuery query = new("token", false, false, false);
            FilesFound found = await window.SearchFilesAsync(query, new SearchScope(SearchScopeKind.Project, null, null, true, null, null), Cancel, int.MaxValue);
            IReadOnlyList<FileMatches> matches = MatchCounts.From(found).Files;
            Assert.Equal(3, matches.Count);
            using CancellationTokenSource givenUp = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            int prepared = 0, changed = 0;
            window.AgentReplacementPrepared = () =>
            {
                if (++prepared == 2)
                {
                    changed = files.Count(file => window.FindOpenDocument(file) is { IsModified: true });
                    givenUp.Cancel();
                }
                return Task.CompletedTask;
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => window.ReplaceInFilesCountsAsync(query, "pin", matches, givenUp.Token, openClosedForAgent: true));
            window.AgentReplacementPrepared = null;
            Assert.Equal(1, changed);
            AssertAsTheyWere();

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            foreach (string file in files)
            {
                window.OpenDocumentBehind(file);
                File.SetUnixFileMode(file, UnixFileMode.UserRead);
            }
            string refused = Text(await McpWindowTests.Refused(agent, McpTools.ReplaceInFiles, new() { ["text"] = "token", ["replacement"] = "pin" }));
            Assert.Contains("Nothing was replaced", refused, StringComparison.Ordinal);
            AssertAsTheyWere();

            // The disk's text is out of reach, so it is as it was last read.
            OpenDocument unread = window.OpenDocumentBehind(files[0]);
            window.ApplyEditsAsOneUndo(unread, [new(0, 1, "the")]);
            File.SetUnixFileMode(files[0], UnixFileMode.None);
            Assert.NotNull(window.SaveDocumentForAgent(unread).Refused);
            File.SetUnixFileMode(files[0], UnixFileMode.UserRead);
            AssertAsTheyWere();

            void AssertAsTheyWere() => Assert.All(files, file =>
            {
                Assert.Equal("a token here\n", File.ReadAllText(file));
                Assert.True(window.FindOpenDocument(file) is null or { IsModified: false });
                Assert.Equal("a token here\n", window.OpenDocumentBehind(file).Text.Snapshot.ToString());
            });
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string file in files)
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            window.Close();
            WorkspaceTrust.TakeBack(main);
        }
    }

    /// <summary>A window that takes no connection is gone only once its socket's file or its process is.</summary>
    [Fact]
    public void AWindowTooBusyToAnswerIsNotTakenAsGone()
    {
        Elsewhere there = new(inside, main, inside, inside, new Dictionary<string, JsonElement>());
        string busy = Path.Combine(rig.Aside, $"{Environment.ProcessId}-1.sock"), dead = Path.Combine(rig.Aside, $"{int.MaxValue}-1.sock");
        File.WriteAllText(busy, string.Empty);
        File.WriteAllText(dead, string.Empty);
        Assert.Contains("took no connection", WorktreeWayfarers.Unreached(there, busy).Message, StringComparison.Ordinal);
        Assert.Contains("has gone", WorktreeWayfarers.Unreached(there, dead).Message, StringComparison.Ordinal);
        File.Delete(busy);
        Assert.Contains("has gone", WorktreeWayfarers.Unreached(there, busy).Message, StringComparison.Ordinal);
    }

    /// <summary>A call given up as it waited for what answers is never sent there.</summary>
    [Fact]
    public async Task ACallGivenUpIsNotBegun()
    {
        bool begun = false;
        // Never connected, so there is no connection to end.
        WayfarerPeer peer = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => peer.CallAsync(new() { Name = McpTools.Edit }, null!, _ =>
        {
            begun = true;
            return null;
        }, new CancellationToken(canceled: true)));
        Assert.False(begun);
    }

    private sealed class Copies(IReadOnlyList<int> processes) : Updater
    {
        public override string Installed => "/tmp/fake-install";
        public override IReadOnlyList<int> OtherProcesses() => processes;
        protected override Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel) =>
            Task.FromResult<UpdateOutcome>(new UpdateOutcome.Unavailable("fake"));
        public override void Install(bool restart) { }
        public override Task DiscardAsync() => Task.CompletedTask;
    }
}
