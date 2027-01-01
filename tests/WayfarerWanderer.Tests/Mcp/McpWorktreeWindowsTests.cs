// From Passenger 92c0fbf23 tests/Passenger.Tests/McpWorktreesTests.cs, MIT (notices/Passenger/LICENSE): its cases of the
// person's windows, and those of what Wayfarer's do otherwise (a window takes the place of what answered with none).
using System.Diagnostics;
using System.IO.Pipelines;
using System.Reflection;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>The person's windows and the Wayfarers with none that answer agents about worktrees: a window on a worktree answers
/// in their place, one that lets no agent in closes it, and they end as the person removes the worktree, takes back its trust,
/// says no to it or shuts the agent out.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpWorktreeWindowsTests : IDisposable
{
    private readonly WorktreeRig rig = new();
    private readonly string main;
    private readonly string inside;
    private readonly string beside;
    private readonly IDisposable sharing;
    private readonly StateStore? before = EditorApplication.State;
    private readonly string? trash = Trash.Folder;
    private StateStore? kept;

    public McpWorktreeWindowsTests()
    {
        (main, inside, beside) = (rig.Main, rig.Inside, rig.Beside);
        File.WriteAllText(Path.Combine(main, ".gitignore"), ".wt/\n");
        File.WriteAllText(Path.Combine(main, "Main.java"), "class Main {}\n");
        rig.Commit();
        File.WriteAllText(Path.Combine(inside, "Main.java"), "class First {}\n");
        File.WriteAllText(Path.Combine(beside, "Main.java"), "class Second {}\n");
        sharing = rig.SharesState();
        WorkspaceTrust.Trust(main);
    }

    public void Dispose()
    {
        Trash.Folder = trash;
        WorkspaceTrust.TakeBack(main);
        WorkspaceTrust.TakeBack(beside);
        KeepState(before);
        kept?.Release();
        sharing.Dispose();
        rig.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Of(string tree) => new() { ["path"] = Path.Combine(tree, "Main.java") };

    private static string Text(CallToolResult answer) => McpWindowTests.Text(answer);

    private static void KeepState(StateStore? store) =>
        typeof(EditorApplication).GetProperty(nameof(EditorApplication.State), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, store);

    /// <summary>A window of the person's in this process, in the state folder the agents' Wayfarers share.</summary>
    private static async Task<EditorWindow> OpenedAsync(string folder, bool unattended)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = unattended;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        return window;
    }

    private static Task<string> ReadAsync(McpClient client, string tree) => Said(McpWindowTests.CallAsync(client, McpTools.EditorText, Of(tree), TimeSpan.FromMinutes(2)));

    private static Task<string> RefusedAsync(McpClient client, string tree) => Said(McpWindowTests.Refused(client, McpTools.EditorText, Of(tree), TimeSpan.FromMinutes(2)));

    private static async Task<string> Said(Task<CallToolResult> answer) => Text(await answer);

    private Task NoneAnswersAsync(string why) => Wait.UntilAsync(() => rig.Claims().Length == 0, why);

    private static void Signal(string signal, int process)
    {
        using Process sent = Process.Start("kill", [signal, $"{process}"]);
        sent.WaitForExit();
    }

    /// <summary>An agent's own Wayfarer hands its calls to the person's window on a worktree as it opens, with the text not saved
    /// there and by its rules, and what answered before ends, but not before it says that nothing in it is unsaved; the window
    /// closed, another answers.</summary>
    [AvaloniaFact]
    public async Task AWindowOfThePersonsTakesTheCallsAndWhatAnsweredBeforeEnds()
    {
        Process agent = rig.Start(LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agent);
        Assert.Contains("class Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        int child = Assert.Single(rig.Claims()).ProcessId;
        if (!OperatingSystem.IsWindows())
        {
            // It can't say whether it holds a text that is not saved.
            Signal("-STOP", child);
        }
        WorkspaceTrust.Trust(beside);
        EditorWindow window = await OpenedAsync(beside, unattended: false);
        try
        {
            OpenDocument open = window.OpenDocumentBehind(Path.Combine(beside, "Main.java"));
            window.ApplyEditsAsOneUndo(open, [new(0, 5, "record")]);
            Assert.True(open.IsModified);
            Task<string> denied = RefusedAsync(client, beside);
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), EditorWindow.DontAllowAgent);
            Assert.Contains("did not let", await denied, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                await Wait.UntilAsync(() => rig.Logs().Contains("did not say whether", StringComparison.Ordinal), "the one that says nothing to be left", () => rig.Logs());
                Assert.True(DotnetProcesses.Runs(child));
                Signal("-CONT", child);
            }
            await Wait.UntilAsync(() => !DotnetProcesses.Runs(child), "what answered before the window to end");
            await NoneAnswersAsync("its claim to go");

            window.AgentsUnattended = true;
            Assert.Contains("record Second", await ReadAsync(client, beside), StringComparison.Ordinal);
            Assert.Empty(rig.Claims());
            Assert.True(open.IsModified);
            Assert.Null(window.SaveDocumentForAgent(open).Refused);
        }
        finally
        {
            window.Close();
        }
        await Wait.UntilAsync(() => window.AgentSocketPath is null, "the window to close");
        Assert.Contains("record Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        Assert.Single(rig.Claims());
        await WorktreeRig.EndAsync(agent);
    }

    /// <summary>A call for which one is started goes to the person's window where that opens meanwhile, with its text not saved.</summary>
    [AvaloniaFact]
    public async Task AWindowOpenedAsOneStartsTakesTheCallItStartsFor()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "No signal holds a process up on Windows");
        Process agent = rig.Start(LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agent);
        Task<string> asked = ReadAsync(client, beside);
        await Wait.UntilAsync(() => rig.Claims() is [{ ProcessId: > 0 }], "one to start");
        int child = Assert.Single(rig.Claims()).ProcessId;
        Signal("-STOP", child);
        Assert.False(asked.IsCompleted);
        WorkspaceTrust.Trust(beside);
        EditorWindow window = await OpenedAsync(beside, unattended: true);
        try
        {
            OpenDocument open = window.OpenDocumentBehind(Path.Combine(beside, "Main.java"));
            window.ApplyEditsAsOneUndo(open, [new(0, 5, "record")]);
            Signal("-CONT", child);
            Assert.Contains("record Second", await McpWindowTests.Until(asked), StringComparison.Ordinal);
            Assert.True(open.IsModified);
            await NoneAnswersAsync("what started to end");
            Assert.Null(window.SaveDocumentForAgent(open).Refused);
        }
        finally
        {
            window.Close();
        }
        await WorktreeRig.EndAsync(agent);
    }

    /// <summary>A relay does the same: its calls go to the person's window on the worktree, and what it started ends.</summary>
    [AvaloniaFact]
    public async Task ARelaysCallsGoToAWindowOpenedSince()
    {
        Process relay = rig.Start(LaunchArguments.McpAttachFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(relay);
        Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
        int child = Assert.Single(rig.Claims()).ProcessId;
        EditorWindow window = await OpenedAsync(inside, unattended: true);
        try
        {
            window.ApplyEditsAsOneUndo(window.OpenDocumentBehind(Path.Combine(inside, "Main.java")), [new(0, 5, "record")]);
            Assert.Contains("record First", await ReadAsync(client, inside), StringComparison.Ordinal);
            await Wait.UntilAsync(() => !DotnetProcesses.Runs(child), "what answered before the window to end");
            await NoneAnswersAsync("its claim to go");
        }
        finally
        {
            window.Close();
        }
        await WorktreeRig.EndAsync(relay);
    }

    /// <summary>A window started with <c>--no-mcp</c> closes its worktree, whichever way an agent comes, and ends what answers
    /// about it, and that alone; its word goes with it, or as the next look finds its process ended.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWindowThatLetsNoAgentInClosesItsWorktree(bool attached)
    {
        Process agent = rig.Start(attached ? LaunchArguments.McpAttachFlag : LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agent);
        Assert.Contains("class Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
        int other = rig.Claims().Single(each => each.Worktree == inside).ProcessId;
        WorkspaceTrust.Trust(beside);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsAllowed = false;
        window.Show();
        try
        {
            string said = Assert.Single(Directory.GetFiles(McpHost.FoundSocketFolder()!, "*.shut"));
            Assert.Null(ShutWindow.WhyShut(beside));
            await window.OpenWorkspaceAsync(beside, Cancel);
            Assert.Equal(beside, File.ReadAllText(said));
            await Wait.UntilAsync(() => rig.Claims() is [var left] && left.ProcessId == other, "what answers about its worktree to end");
            Assert.Contains("lets no agent in", await RefusedAsync(client, beside), StringComparison.Ordinal);
            Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
            Assert.Equal(other, Assert.Single(rig.Claims()).ProcessId);
        }
        finally
        {
            window.Close();
        }
        await Wait.UntilAsync(() => Directory.GetFiles(McpHost.FoundSocketFolder()!, "*.shut").Length == 0, "the closed window's word to go");

        // As one that was killed leaves it.
        string left = Path.Combine(McpHost.FoundSocketFolder()!, $"{int.MaxValue}-1.shut");
        File.WriteAllText(left, beside);
        Assert.Contains("class Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        Assert.False(File.Exists(left));

        // Its id another process's since, which started long after it was written.
        string reused = Path.Combine(McpHost.FoundSocketFolder()!, $"{Environment.ProcessId}-reused.shut");
        File.WriteAllText(reused, beside);
        Assert.NotNull(ShutWindow.WhyShut(beside));
        File.SetLastWriteTimeUtc(reused, DateTime.UtcNow.AddDays(-30));
        Assert.Null(ShutWindow.WhyShut(beside));
        File.Delete(reused);
        await WorktreeRig.EndAsync(agent);
    }

    /// <summary>A worktree the person removes goes whole though an agent asks about it: what answers about it ends first.</summary>
    [AvaloniaFact]
    public async Task AWorktreeThePersonRemovesGoesWithWhatAnswersAboutIt()
    {
        Process agent = rig.Start(LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agent);
        Assert.Contains("class Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        int child = Assert.Single(rig.Claims()).ProcessId;
        Trash.Folder = Path.Combine(rig.Aside, "trash");
        EditorWindow window = await OpenedAsync(main, unattended: true);
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null, "the repository to be read");
            WorktreeInfo made = (await window.Vcs.WorktreesAsync()).Single(each => PathNames.Same(PathNames.Canonical(each.Folder), beside));
            VcsOutcome removed = await McpWindowTests.Until(window.Vcs.RemoveWorktreeAsync(made));
            Assert.True(removed.Succeeded, removed.Message);
            Assert.False(DotnetProcesses.Runs(child), "What answered about the worktree removed runs on");
            Assert.False(Path.Exists(beside));
            await NoneAnswersAsync("the claim on the worktree removed to go");
            await RefusedAsync(client, beside);
            Assert.False(Path.Exists(beside));
        }
        finally
        {
            window.Close();
        }
        await WorktreeRig.EndAsync(agent);
    }

    /// <summary>What a relay started ends, and the calls it answers or is started for are refused, as the person takes back the
    /// repository's trust, says no to the worktree (kept alone, which no trust in force changes by), or shuts the agent out.</summary>
    [AvaloniaFact]
    public async Task TrustOrAccessWithdrawnEndsWhatAnswersOrStarts()
    {
        KeepState(kept = StateStore.Open(rig.State));
        EditorWindow window = await OpenedAsync(main, unattended: true);
        int changed = 0;
        EventHandler counts = (_, _) => changed++;
        try
        {
            Process relay = rig.Start(LaunchArguments.McpAttachFlag, main);
            await using McpClient client = await WorktreeRig.ClientAsync(relay);
            WorkspaceTrust.Changed += counts;
            (Action Withdraw, Action Give, string? Says)[] ways =
            [
                (() => kept.Trust.Set(kept.Trust.Value.Declined(inside)), () => kept.Trust.Set(kept.Trust.Value.Forgotten(inside)), "has not trusted"),
                (() => WorkspaceTrust.TakeBack(main), () => WorkspaceTrust.Trust(main), "has not trusted"),
                (window.DisconnectAgents, () => { }, null),
            ];
            foreach ((Action withdraw, Action give, string? says) in ways)
            {
                // While it waits: it answered, and no call is under way.
                Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
                withdraw();
                if (ReferenceEquals(withdraw, ways[0].Withdraw))
                {
                    Assert.Equal(0, changed);
                }
                await NoneAnswersAsync("what answered to end");
                if (says is not null)
                {
                    Assert.Contains(says, await RefusedAsync(client, inside), StringComparison.Ordinal);
                }
                give();

                // While it starts.
                await Wait.UntilAsync(() => KeptTrust.Declines(inside) == false, "the answer forgotten to be written");
                Task<string> starting = RefusedAsync(client, inside);
                await Wait.UntilAsync(() => rig.Claims().Length > 0 || starting.IsCompleted, "what answers to start");
                withdraw();
                Assert.DoesNotContain("class First", await starting, StringComparison.Ordinal);
                await NoneAnswersAsync("what was starting to end");
                give();
                await Wait.UntilAsync(() => KeptTrust.Declines(inside) == false, "the answer forgotten to be written");
            }

            if (!OperatingSystem.IsWindows())
            {
                // While it answers: it is held up, so its answer never comes.
                Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
                await Wait.UntilAsync(() => rig.Claims() is [{ Unused: not null }], "the call answered to be said so");
                Signal("-STOP", Assert.Single(rig.Claims()).ProcessId);
                Task<string> answering = RefusedAsync(client, inside);
                await Wait.UntilAsync(() => rig.Claims() is [{ Unused: null }], "the call to be under way");
                ways[0].Withdraw();
                Assert.DoesNotContain("class First", await answering, StringComparison.Ordinal);
                await NoneAnswersAsync("what was answering to end");
            }
            await WorktreeRig.EndAsync(relay);
        }
        finally
        {
            WorkspaceTrust.Changed -= counts;
            window.Close();
        }
    }

    /// <summary>A no kept by another window, which an agent's own Wayfarer hears of from the person's file alone, ends what
    /// answers for it.</summary>
    [Fact]
    public async Task ANoKeptByAnotherWindowEndsWhatAnswersForAnAgentsOwnWayfarer()
    {
        Process agent = rig.Start(LaunchArguments.McpFlag, main);
        await using McpClient client = await WorktreeRig.ClientAsync(agent);
        Assert.Contains("class First", await ReadAsync(client, inside), StringComparison.Ordinal);
        new StateDocument<TrustState>(Path.Combine(rig.State, StateStore.TrustFile)).ChangeNow(answers => answers.Declined(inside));
        await NoneAnswersAsync("what answers about the worktree to end");
        Assert.Contains("has not trusted", await RefusedAsync(client, inside), StringComparison.Ordinal);
        Assert.Contains("class Second", await ReadAsync(client, beside), StringComparison.Ordinal);
        await WorktreeRig.EndAsync(agent);
    }

    /// <summary>What answers about a worktree says it may not end while a file in it is unsaved, or a call of it runs, and lists
    /// no tool by which it is asked; the person's answers are read off the window's thread, as calls are served there.</summary>
    [AvaloniaFact]
    public async Task ItMayNotEndWhileAFileInItIsUnsaved()
    {
        KeepState(kept = StateStore.Open(rig.State));
        kept.Trust.Set(kept.Trust.Value.Declined(beside));
        Assert.True(await Task.Run(() => KeptTrust.Declines(beside), Cancel));
        Assert.False(await Task.Run(() => KeptTrust.Declines(inside), Cancel));

        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.AgentsUnattended, window.AnswersForWorktree, window.IsAgentsOwn, window.AgentsAllowed) = (true, true, true, false);
        window.Show();
        using CancellationTokenSource gone = new();
        AgentConnection connection = new(gone.Token, attached: false);
        Pipe asks = new(), answers = new();
        await using McpServer server = McpServer.Create(new StreamServerTransport(asks.Reader.AsStream(), answers.Writer.AsStream(), McpNames.Server),
            McpHost.Options(Task.FromResult((window, new WayfarerTools(window, connection))), connection, forWorktree: true));
        Task running = server.RunAsync(gone.Token);
        try
        {
            await window.OpenWorkspaceAsync(main, Cancel);
            Assert.Empty(Directory.GetFiles(McpHost.OwnSocketFolder(), $"{Environment.ProcessId}-*.shut"));
            await using McpClient client = await McpWindowTests.Until(McpClient.CreateAsync(new StreamClientTransport(asks.Writer.AsStream(), answers.Reader.AsStream()), cancellationToken: Cancel));
            Assert.DoesNotContain(await McpWindowTests.Until(client.ListToolsAsync(cancellationToken: Cancel)), tool => tool.Name == McpNames.MayEnd);
            await McpWindowTests.CallAsync(client, McpNames.MayEnd, []);
            OpenDocument open = window.OpenDocumentBehind(Path.Combine(main, "Main.java"));
            window.ApplyEditsAsOneUndo(open, [new(0, 5, "record")]);
            Assert.Contains("not saved", Text(await McpWindowTests.Refused(client, McpNames.MayEnd, [])), StringComparison.Ordinal);
            Assert.Null(window.SaveDocumentForAgent(open).Refused);
            using (connection.CallRuns())
            {
                Assert.Contains("still runs", Text(await McpWindowTests.Refused(client, McpNames.MayEnd, [])), StringComparison.Ordinal);
            }
            await McpWindowTests.CallAsync(client, McpNames.MayEnd, []);
        }
        finally
        {
            window.Close();
            await gone.CancelAsync();
            await running.ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }
}
