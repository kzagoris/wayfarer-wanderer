// From Passenger 92c0fbf23 tests/Passenger.Tests/McpWorktreesTests.cs, MIT (notices/Passenger/LICENSE): its cases of which
// worktree a call is about, asked of the router itself; those of what answers there wait until something does.
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>Agents that share one connection to Wayfarer, each in a Git worktree of its own: which worktree a call that names a
/// place is about, and which is no worktree of the open folder's repository, refused as any place outside the folder is.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpWorktreesTests : IDisposable
{
    private readonly string main = PathNames.Canonical(TestFolders.Create("mcp-worktrees-"));
    private readonly string aside = PathNames.Canonical(TestFolders.Create("mcp-beside-"));
    private readonly WorktreeRouter router;
    private TrustState answers = new();

    /// <summary>A worktree inside the repository's folder, as Claude Code makes its helpers', and one beside it.</summary>
    private readonly string inside;
    private readonly string beside;

    public McpWorktreesTests()
    {
        router = new(folder => answers.Declines(folder));
        inside = Path.Combine(main, ".wt", "a");
        beside = Path.Combine(aside, "b");
        Directory.CreateDirectory(Path.Combine(main, "sub"));
        File.WriteAllText(Path.Combine(main, ".gitignore"), ".wt/\n");
        File.WriteAllText(Path.Combine(main, "Main.java"), "class Main {}\n");
        File.WriteAllText(Path.Combine(main, "sub", "Notes.txt"), "a needle below\n");
        TestGit.Init(main);
        TestGit.Run(main, "worktree", "add", "-q", "-b", "a", inside);
        TestGit.Run(main, "worktree", "add", "-q", "-b", "b", beside);
        WorkspaceTrust.Trust(main);
    }

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(main);
        TestFolders.Delete(main);
        TestFolders.Delete(aside);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A call that names a place in another worktree, by whichever parameter and however it is written, goes on to that
    /// one, its places in full; one that names a place here, or none, or a module by its name, is the open folder's.</summary>
    [Fact]
    public async Task ACallIsAboutTheWorktreeItsPlacesLieIn()
    {
        string inA = Path.Combine(inside, "Main.java");
        foreach ((string tool, string argument, object given, string worktree, object full) in ((string, string, object, string, object)[])
        [
            (McpTools.EditorText, "path", inA, inside, inA),
            (McpTools.EditorText, "path", Path.Combine(".wt", "a", "Main.java"), inside, inA),
            (McpTools.EditorText, "path", Path.Combine(beside, "not", "there.txt"), beside, Path.Combine(beside, "not", "there.txt")),
            (McpTools.FindSymbol, "within", beside, beside, beside),
            (McpTools.Definition, "within", inside, inside, inside),
            (McpTools.SymbolInfo, "within", inside, inside, inside),
            (McpTools.Workspace, "within", inside, inside, inside),
            (McpTools.FindInFiles, "directory", Path.Combine(beside, "sub"), beside, Path.Combine(beside, "sub")),
            (McpTools.Build, "module", beside, beside, beside),
            (McpTools.VcsCommit, "paths", new[] { inA, ".wt/a/sub" }, inside, new[] { inA, Path.Combine(inside, "sub") }),
            (McpTools.VcsCommit, "lines", new Dictionary<string, string> { [inA] = "1" }, inside, new Dictionary<string, string> { [inA] = "1" }),
        ])
        {
            WorktreeRouter.Routed? routed = await RoutedAsync(tool, new() { [argument] = given });
            Assert.True(routed?.There is { } there && there.Worktree == worktree && there.Opens == worktree, $"{tool} of {argument} {given}: {routed}");
            Assert.Equal(JsonSerializer.Serialize(full), JsonSerializer.Serialize(routed!.There!.Places[argument]));
            Assert.Contains(worktree, routed.Refused, StringComparison.Ordinal);
        }

        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = "Main.java" }));
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(aside, "Main.java") }));
        Assert.Null(await RoutedAsync(McpTools.Build, new() { ["module"] = ".wt/a" }));
        Assert.Null(await RoutedAsync(McpTools.Build, []));
        // The debugger's places and Local History are the open folder's, whatever worktree they lie in.
        Assert.Null(await RoutedAsync(McpTools.BreakpointSet, new() { ["path"] = inA, ["line"] = 1 }));
        Assert.Null(await RoutedAsync(McpTools.LocalHistory, new() { ["path"] = inA }));
        Assert.Null(await RoutedAsync(McpTools.Open, new() { ["path"] = inside }));
    }

    /// <summary>Tests are not debugged in another worktree, where the debugger's tools reach nothing; they run there.</summary>
    [Fact]
    public async Task TestsAreNotDebuggedInAnotherWorktree()
    {
        WorktreeRouter.Routed? debugged = await RoutedAsync(McpTools.TestsRun, new() { ["module"] = inside, ["debug"] = true });
        Assert.True(debugged is { There: null } && debugged.Refused.Contains("without debug", StringComparison.Ordinal), $"{debugged}");
        Assert.Equal(inside, (await RoutedAsync(McpTools.TestsRun, new() { ["module"] = inside, ["debug"] = false }))?.There?.Worktree);

        // Nor in a window of the person's, which alone may take a call where the worktree lacks the folder open here.
        string lacked = Path.Combine(main, "untracked");
        Directory.CreateDirectory(lacked);
        WorktreeRouter.Routed? there = await RoutedAsync(McpTools.TestsRun, new() { ["module"] = inside, ["debug"] = true }, folder: lacked);
        Assert.True(there is { There: null }, $"{there}");
    }

    /// <summary>A call is answered about one worktree: places in two, or in one and the open folder, are refused by name.</summary>
    [Fact]
    public async Task PlacesInTwoWorktreesAreRefused()
    {
        string inA = Path.Combine(inside, "Main.java");
        foreach (Dictionary<string, object?> mixed in (Dictionary<string, object?>[])
            [new() { ["path"] = inA, ["within"] = beside }, new() { ["path"] = "Main.java", ["within"] = beside }, new() { ["path"] = inA, ["within"] = main }])
        {
            WorktreeRouter.Routed? routed = await RoutedAsync(McpTools.Usages, mixed);
            Assert.True(routed is { There: null } && mixed.Values.All(place => routed.Refused.Contains((string)place!, StringComparison.Ordinal)), $"{routed}");
        }
    }

    /// <summary>Only a worktree git lists for the repository, whose own files lead back to it, counts: a folder that says it is
    /// one, and another repository the first one's files name, are left to be refused as any folder outside is.</summary>
    [Fact]
    public async Task AFolderThatOnlySaysItIsAWorktreeIsNone()
    {
        string saysSo = Path.Combine(aside, "says-so");
        Directory.CreateDirectory(saysSo);
        File.WriteAllText(Path.Combine(saysSo, ".git"), $"gitdir: {Path.Combine(main, ".git", "worktrees", "a")}\n");
        string other = Path.Combine(aside, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "Main.java"), "class Stranger {}\n");
        TestGit.Init(other);
        string planted = Path.Combine(main, ".git", "worktrees", "planted");
        Directory.CreateDirectory(planted);
        File.WriteAllText(Path.Combine(planted, "gitdir"), Path.Combine(other, ".git") + "\n");
        File.WriteAllText(Path.Combine(planted, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(planted, "commondir"), "../..\n");

        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(saysSo, "Main.java") }));
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(other, "Main.java") }));
        Assert.False(router.Sends);
    }

    /// <summary>Whose code a place is in is looked at as each call comes, not as git last listed it: another repository put where
    /// a worktree was is none, nor one removed straight after a call; one made since is.</summary>
    [Fact]
    public async Task AWorktreeCountsOnlyAsItIsWhenAskedAbout()
    {
        string inB = Path.Combine(beside, "Main.java");
        Assert.Equal(beside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = inB }))?.There?.Worktree);
        string other = Path.Combine(aside, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "Main.java"), "class Stranger {}\n");
        TestGit.Init(other);
        Directory.Move(beside, beside + "-moved");
        Directory.Move(other, beside);
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = inB }));
        Directory.Move(beside, other);
        Directory.Move(beside + "-moved", beside);
        Assert.Equal(beside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = inB }))?.There?.Worktree);

        TestGit.Run(main, "worktree", "remove", "--force", beside);
        Assert.False(Path.Exists(beside));
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = inB }));
        TestGit.Run(main, "worktree", "add", "-q", "-b", "again", beside);
        Assert.Equal(beside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = inB }))?.There?.Worktree);
    }

    /// <summary>A worktree whose <c>.git</c> was away as git listed them is not left to the open folder it lies in once that is
    /// back, though nothing git keeps of the worktrees changed.</summary>
    [Fact]
    public async Task AWorktreeTheLastListLacksHasGitAskedAgain()
    {
        string link = Path.Combine(inside, ".git");
        File.Move(link, link + "-away");
        Assert.Equal(beside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(beside, "Main.java") }))?.There?.Worktree);
        File.Move(link + "-away", link);
        Assert.Equal(inside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(inside, "Main.java") }))?.There?.Worktree);
    }

    /// <summary>A <c>.git</c> file that holds more than git ever writes there is read no further, and makes no worktree.</summary>
    [Fact]
    public async Task AGitFileTooLongToBeOneMakesNoWorktree()
    {
        File.AppendAllText(Path.Combine(beside, ".git"), new string('\n', 128 * 1024));
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(beside, "Main.java") }));
    }

    /// <summary>While git can't list the worktrees a place in one is refused, never the open folder's, and the next call asks
    /// again.</summary>
    [Fact]
    public async Task WhileGitCannotListTheWorktreesAPlaceInOneIsRefused()
    {
        string inA = Path.Combine(inside, "Main.java");
        string config = Path.Combine(main, ".git", "config");
        string kept = File.ReadAllText(config);
        // Listed before, and then one more made: what git last listed does not stand in for what it can't list now.
        Assert.NotNull(await RoutedAsync(McpTools.EditorText, new() { ["path"] = inA }));
        TestGit.Run(main, "worktree", "add", "-q", "-b", "c", beside + "-c");
        File.WriteAllText(config, kept + "[broken\n");
        WorktreeRouter.Routed? unread = await RoutedAsync(McpTools.EditorText, new() { ["path"] = inA });
        Assert.True(unread is { There: null } && unread.Refused.Contains("git did not list its worktrees", StringComparison.Ordinal), $"{unread}");
        File.WriteAllText(config, kept);
        Assert.Equal(inside, (await RoutedAsync(McpTools.EditorText, new() { ["path"] = inA }))?.There?.Worktree);
    }

    /// <summary>A call marked as sent to a worktree, which only Wayfarer marks, is answered for this one alone.</summary>
    [Fact]
    public async Task AForgedMarkIsAnsweredByNothing()
    {
        string inA = Path.Combine(inside, "Main.java");
        foreach ((JsonNode mark, string path) in ((JsonNode, string)[])[(main, inA), (inside, inA), (inside, "Main.java"), (new JsonObject { ["worktree"] = main }, "Main.java")])
        {
            WorktreeRouter.Routed? routed = await RoutedAsync(McpTools.EditorText, new() { ["path"] = path }, mark: mark);
            Assert.True(routed is { There: null, Refused.Length: > 0 }, $"A call marked {mark.ToJsonString()} for {path}: {routed}");
        }
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = "Main.java" }, mark: main));
        // Nor does a mark of this very worktree open another folder in it.
        Assert.True(await RoutedAsync(McpTools.Open, new() { ["path"] = aside }, mark: main) is { There: null });
        // What the first Wayfarer sends is what the one there takes: marked, its places in full, the rest as given.
        Elsewhere there = (await RoutedAsync(McpTools.EditorText, new() { ["path"] = ".wt/a/Main.java", ["from"] = 1 }))!.There!;
        CallToolRequestParams sent = there.Sent(Call(McpTools.EditorText, new() { ["path"] = ".wt/a/Main.java", ["from"] = 1 }));
        Assert.Equal(inside, Elsewhere.MarkOf(sent));
        Assert.Equal((inA, 1), (sent.Arguments!["path"].GetString(), sent.Arguments["from"].GetInt32()));
        Assert.Null(await new WorktreeRouter(_ => false).RouteAsync(ToolOf(sent.Name), sent, inside, Open, beside: false, Cancel));
        Assert.Equal(inside, Elsewhere.Of(there.Said("why"))?.Worktree);
    }

    /// <summary>A link is followed first: one into a worktree is a place in it, one out of it is not, and nothing outside the
    /// worktree is opened for it, nor more of it than is open here.</summary>
    [Fact]
    public async Task ALinkOutOfAWorktreeIsNotOpened()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string stranger = Path.Combine(aside, "stranger");
        Directory.CreateDirectory(stranger);
        File.CreateSymbolicLink(Path.Combine(main, "to-a"), inside);
        File.CreateSymbolicLink(Path.Combine(inside, "out"), stranger);
        Assert.Equal(Path.Combine(inside, "Main.java"), (await RoutedAsync(McpTools.EditorText, new() { ["path"] = "to-a/Main.java" }))?.There?.Place);
        Assert.Null(await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(inside, "out", "Main.java") }));

        string sub = Path.Combine(main, "sub");
        Assert.Equal(Path.Combine(inside, "sub"), (await RoutedAsync(McpTools.FindInFiles, new() { ["directory"] = inside }, folder: sub))?.There?.Opens);
        Directory.Delete(Path.Combine(inside, "sub"), recursive: true);
        WorktreeRouter.Routed? lacks = await RoutedAsync(McpTools.FindInFiles, new() { ["directory"] = inside }, folder: sub);
        Assert.True(lacks is { There.Opens: null } && lacks.Refused.Contains("has no folder sub", StringComparison.Ordinal), $"{lacks}");
        File.CreateSymbolicLink(Path.Combine(inside, "sub"), stranger);
        WorktreeRouter.Routed? leads = await RoutedAsync(McpTools.FindInFiles, new() { ["directory"] = inside }, folder: sub);
        Assert.True(leads is { There.Opens: null } && leads.Refused.Contains("leads out of the worktree", StringComparison.Ordinal), $"{leads}");
    }

    /// <summary>A worktree is trusted as its repository is, and never against the person's no for it; one trusted no longer is
    /// heard of once by the connection that sent calls there.</summary>
    [Fact]
    public async Task AWorktreeNotTrustedIsRefusedAndThePersonsNoStands()
    {
        Dictionary<string, object?> inA = new() { ["path"] = Path.Combine(inside, "Main.java") };
        Assert.NotNull((await RoutedAsync(McpTools.EditorText, inA))?.There?.Opens);
        Assert.False(router.TrustTakenBack());
        WorkspaceTrust.DeclineAlone(inside);
        try
        {
            // A call refused before the word of it is heard takes nothing from that word.
            NotTrusted(await RoutedAsync(McpTools.EditorText, inA));
            Assert.True(router.TrustTakenBack());
            Assert.False(router.TrustTakenBack());
            NotTrusted(await RoutedAsync(McpTools.EditorText, inA));
            Assert.False(router.Sends);
        }
        finally
        {
            WorkspaceTrust.ForgetAlone(inside);
        }
        // One only the person's state keeps, as after a restart.
        answers = answers.Declined(inside);
        NotTrusted(await RoutedAsync(McpTools.EditorText, inA));
        answers = new();
        Assert.NotNull((await RoutedAsync(McpTools.EditorText, inA))?.There?.Opens);
        WorkspaceTrust.TakeBack(main);
        NotTrusted(await RoutedAsync(McpTools.EditorText, inA));

        static void NotTrusted(WorktreeRouter.Routed? routed) =>
            Assert.True(routed is { There.Opens: null } && routed.Refused.Contains("has not trusted", StringComparison.Ordinal), $"{routed}");
    }

    /// <summary>Beside a person a call they would be asked about goes only to a window of theirs; an agent's own Wayfarer sends it
    /// on, and a window that lets no agent in closes its worktree to either.</summary>
    [Fact]
    public async Task ACallThePersonWouldBeAskedAboutGoesOnlyToAWindowOfTheirs()
    {
        Dictionary<string, object?> edit = new() { ["path"] = Path.Combine(inside, "Main.java"), ["oldText"] = "a", ["newText"] = "b" };
        WorktreeRouter.Routed? asked = await RoutedAsync(McpTools.Edit, edit, besidePerson: true);
        Assert.True(asked is { There.Opens: null } && asked.Refused.Contains("none is on it", StringComparison.Ordinal), $"{asked}");
        Assert.NotNull((await RoutedAsync(McpTools.Edit, edit))?.There?.Opens);
        Assert.NotNull((await RoutedAsync(McpTools.EditorText, new() { ["path"] = edit["path"] }, besidePerson: true))?.There?.Opens);
        WorktreeRouter.Routed? shut = await router.RouteAsync(ToolOf(McpTools.EditorText), Call(McpTools.EditorText, new() { ["path"] = edit["path"] }), main,
            worktree => Task.FromResult<string?>($"shut on {worktree}"), beside: true, Cancel);
        Assert.True(shut is { There: null } && shut.Refused.EndsWith($"shut on {inside}", StringComparison.Ordinal), $"{shut}");
    }

    /// <summary>Once calls went to a worktree, one the open folder answers that names no place may be taken to be of it, but for
    /// those of no folder's code.</summary>
    [Fact]
    public async Task OnceAWorktreeIsAskedAboutACallThatNamesNoPlaceIsTheOpenFoldersAlone()
    {
        Assert.False(Alone(McpTools.Build, []));
        await RoutedAsync(McpTools.EditorText, new() { ["path"] = Path.Combine(inside, "Main.java") });
        Assert.True(Alone(McpTools.Build, []) && Alone(McpTools.TestsRun, new() { ["module"] = "app" }));
        Assert.False(Alone(McpTools.EditorText, new() { ["path"] = "Main.java" }) || Alone(McpTools.Settings, []));

        bool Alone(string tool, Dictionary<string, object?> arguments) => router.OpenFolderAlone(ToolOf(tool), Call(tool, arguments), main);
    }

    /// <summary>On a person's window: nothing about a worktree is said before the agent is let in; then each call about one is
    /// refused in words, a change too, with no question; the build after says whose it is; and a call marked for the window's own
    /// worktree is answered with full paths.</summary>
    [AvaloniaFact]
    public async Task AWindowRefusesACallAboutAnotherWorktreeAndAsksNobody()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        await window.OpenWorkspaceAsync(main, Cancel);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            Task<CallToolResult> denied = agent.CallToolAsync(McpTools.EditorText, new Dictionary<string, object?> { ["path"] = Path.Combine(inside, "Main.java") }, cancellationToken: Cancel).AsTask();
            McpWindowTests.Answer(await McpWindowTests.AdmissionAsync(window), EditorWindow.DontAllowAgent);
            string unheard = McpWindowTests.Text(await McpWindowTests.Until(denied));
            Assert.DoesNotContain(inside, unheard, StringComparison.Ordinal);

            window.AgentsUnattended = true;
            await using McpClient let = await McpWindowTests.ConnectAsync(window);
            Assert.DoesNotContain("the open folder, and not", McpWindowTests.Text(await McpWindowTests.CallAsync(let, McpTools.VcsStatus, [])), StringComparison.Ordinal);
            window.AgentsUnattended = false;
            string read = McpWindowTests.Text(await McpWindowTests.Refused(let, McpTools.EditorText, new() { ["path"] = Path.Combine(inside, "Main.java") }));
            Assert.True(read.Contains($"--mcp {inside}", StringComparison.Ordinal) && !read.Contains("class Main", StringComparison.Ordinal), read);
            string edit = McpWindowTests.Text(await McpWindowTests.Refused(let, McpTools.Edit, new() { ["path"] = Path.Combine(beside, "Main.java"), ["oldText"] = "class", ["newText"] = "interface" }));
            Assert.Contains("none is on it", edit, StringComparison.Ordinal);
            Assert.Empty(window.AgentQuestions);
            Assert.Contains("class", File.ReadAllText(Path.Combine(beside, "Main.java")), StringComparison.Ordinal);
            string whose = McpWindowTests.Text(await McpWindowTests.CallAsync(let, McpTools.VcsStatus, []));
            Assert.Contains($"This is about {main}, the open folder, and not another worktree of its repository. For one, give path as a full path in it.", whose, StringComparison.Ordinal);
            string alone = McpWindowTests.Text(await McpWindowTests.CallAsync(let, McpTools.JavaImportStatus, []));
            Assert.Contains($"{McpTools.JavaImportStatus} works in the open folder alone.", alone, StringComparison.Ordinal);
            string outside = McpWindowTests.Text(await McpWindowTests.Refused(let, McpTools.EditorText, new() { ["path"] = Path.Combine(aside, "Main.java") }));
            Assert.Contains("outside", outside, StringComparison.Ordinal);

            Dictionary<string, object?> find = new() { ["text"] = "needle", ["directory"] = "sub" };
            Assert.Equal(Path.Combine("sub", "Notes.txt"), FoundIn(await McpWindowTests.CallAsync(let, McpTools.FindInFiles, find)));
            CallToolRequestParams marked = Call(McpTools.FindInFiles, find);
            marked.Meta = new JsonObject { [Elsewhere.Key] = main };
            CallToolResult full = await McpWindowTests.Until(let.SendRequestAsync<CallToolRequestParams, CallToolResult>(RequestMethods.ToolsCall, marked, cancellationToken: Cancel).AsTask());
            Assert.Equal(Path.Combine(main, "sub", "Notes.txt"), FoundIn(full));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The path of the one match find_in_files answered.</summary>
    private static string? FoundIn(CallToolResult answer) => Assert.Single(McpWindowTests.Json(answer).GetProperty("matches").EnumerateArray()).GetProperty("path").GetString();

    private static Task<string?> Open(string worktree) => Task.FromResult<string?>(null);

    private Task<WorktreeRouter.Routed?> RoutedAsync(string tool, Dictionary<string, object?> arguments, JsonNode? mark = null, string? folder = null, bool besidePerson = false)
    {
        CallToolRequestParams call = Call(tool, arguments);
        call.Meta = mark is null ? null : new JsonObject { [Elsewhere.Key] = mark.DeepClone() };
        return router.RouteAsync(ToolOf(tool), call, folder ?? main, Open, besidePerson, Cancel);
    }

    private static CallToolRequestParams Call(string tool, Dictionary<string, object?> arguments) =>
        new() { Name = tool, Arguments = arguments.ToDictionary(each => each.Key, each => JsonSerializer.SerializeToElement(each.Value)) };

    private static Tool ToolOf(string name) => McpHost.Tools.Single(tool => tool.ProtocolTool.Name == name).ProtocolTool;
}
