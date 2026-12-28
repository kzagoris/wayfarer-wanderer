using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>A window's side of an agent: the socket a shown window listens on, closed with it; the person asked once a
/// connection whether its agent may work there (no answer a refusal, the window taking the question away), never in a
/// window started for an agent with nobody at it; and the read-only tools answering over the socket as an agent's
/// <c>--mcp-attach</c> forwards them, a long file's text held within an answer's room.</summary>
public class McpWindowTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public void AShownWindowListensUntilItCloses()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        string socket = window.AgentSocketPath ?? throw new InvalidOperationException("A shown window does not listen for agents");
        Assert.True(File.Exists(socket));
        window.Close();
        Assert.False(File.Exists(socket), "A closed window left its socket");
    }

    [AvaloniaFact]
    public void ANoMcpWindowNeverListens()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsAllowed = false;
        window.Show();
        try
        {
            Assert.Null(window.AgentSocketPath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePersonIsAskedOnceAConnection()
    {
        string folder = Folder();
        EditorWindow window = await OpenedAsync(folder);
        try
        {
            await using (McpClient agent = await ConnectAsync(window))
            {
                Task<CallToolResult> first = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
                AgentAdmissionDialog asked = await AdmissionAsync(window);
                Assert.Equal("test-agent wants to work in this window", asked.Title);
                Answer(asked, EditorWindow.AllowAgent);
                CallToolResult answered = await Until(first);
                Assert.NotEqual(true, answered.IsError);
                Assert.Equal(folder, Json(answered).GetProperty("folder").GetString());
                // Let in, the connection's later calls are never asked about.
                CallToolResult again = await Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask());
                Assert.NotEqual(true, again.IsError);
                Assert.Empty(window.AgentQuestions);
            }
            // A new connection is a new question.
            await using McpClient next = await ConnectAsync(window);
            Task<CallToolResult> call = next.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
            Answer(await AdmissionAsync(window), EditorWindow.DontAllowAgent);
            CallToolResult refused = await Until(call);
            Assert.True(refused.IsError);
            Assert.Contains("did not let test-agent work there", Text(refused), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task NoAnswerIsARefusalAndTheQuestionIsTakenAway()
    {
        string folder = Folder();
        EditorWindow window = await OpenedAsync(folder);
        window.AgentAnswerLimit = TimeSpan.FromMilliseconds(300);
        try
        {
            await using McpClient agent = await ConnectAsync(window);
            CallToolResult refused = await Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask());
            Assert.True(refused.IsError);
            Assert.Contains("Nobody at", Text(refused), StringComparison.Ordinal);
            await Pumped(() => window.AgentQuestions.Count == 0);
            Assert.Empty(window.AgentQuestions);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task TheReadOnlyToolsAnswerOverTheSocket()
    {
        string folder = Folder();
        string big = Path.Combine(folder, "Big.java");
        // More than an answer's room: editor_text says where its reading goes on.
        File.WriteAllLines(big, Enumerable.Range(1, 3000).Select(i => $"// line {i} {new string('x', 40)}"));
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            await using McpClient agent = await ConnectAsync(window);
            IList<McpClientTool> tools = await Until(agent.ListToolsAsync(cancellationToken: Cancel).AsTask());
            Assert.Contains("Compose Hot Reload, not JDWP HotSwap", McpHost.Instructions(attached: true), StringComparison.Ordinal);
            string[] names = [.. tools.Select(t => t.Name)];
            string[] readOnly = [McpTools.Workspace, McpTools.EditorText, McpTools.Outline, McpTools.FindSymbol, McpTools.SymbolInfo,
                McpTools.Definition, McpTools.Usages, McpTools.Hierarchy, McpTools.Diagnostics, McpTools.CodeActions, McpTools.FindInFiles,
                McpTools.Output, McpTools.TestsList, McpTools.DebugState, McpTools.LibrarySearch, McpTools.Jdks, McpTools.JavaImportStatus,
                McpTools.VcsStatus, McpTools.VcsLog, McpTools.Settings, McpTools.IdeActions,
                McpTools.LocalHistory, McpTools.Database, McpTools.Containers,
                McpTools.AppWindows, McpTools.AppTree, McpTools.AppScreenshot];
            string[] unaskedChanging = [McpTools.Open, McpTools.RequestFullAccess, McpTools.LocalHistoryLabel];
            string[] asking = [McpTools.SaveAll, McpTools.Stop, McpTools.DebugStep, McpTools.DebugContinue, McpTools.DebugPause,
                McpTools.Edit, McpTools.Rename, McpTools.Format, McpTools.ApplyCodeAction, McpTools.Refactor, McpTools.ReplaceInFiles,
                McpTools.Build, McpTools.Run, McpTools.TestsRun, McpTools.HotReload,
                McpTools.BreakpointSet, McpTools.DebugStart, McpTools.DebugAttach, McpTools.DebugEvaluate, McpTools.DebugInput,
                McpTools.LibraryAdd, McpTools.Profile, McpTools.ProjectStructure, McpTools.LocalHistoryRevert,
                McpTools.VcsCommit, McpTools.VcsCheckout, McpTools.VcsStash, McpTools.VcsResolve,
                McpTools.TerminalRun, McpTools.ContainerExec, McpTools.ContainerAction, McpTools.SettingsSet, McpTools.IdeAction,
                McpTools.AppClick, McpTools.AppType, McpTools.AppKey, McpTools.AppScroll];
            string[] expectedAll = [.. readOnly.Concat(unaskedChanging).Concat(asking).OrderBy(n => n, StringComparer.Ordinal)];
            string[] actualAll = [.. names.OrderBy(n => n, StringComparer.Ordinal)];
            Assert.Equal(expectedAll, actualAll);
            Assert.All(tools.Where(t => readOnly.Contains(t.Name)), t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint, $"{t.Name} is not read-only"));
            Assert.All(tools.Where(t => unaskedChanging.Contains(t.Name)), t => Assert.False(t.ProtocolTool.Annotations?.DestructiveHint, $"{t.Name} should not ask per call"));
            Assert.All(tools.Where(t => asking.Contains(t.Name)), t => Assert.True(t.ProtocolTool.Annotations?.DestructiveHint, $"{t.Name} should ask per call"));
            string[] actualAsking = [.. tools.Where(t => ConnectedTool.Asks(t.ProtocolTool)).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal)];
            Assert.Equal([.. asking.OrderBy(n => n, StringComparer.Ordinal)], actualAsking);

            AssertHasParameters(tools, McpTools.ReplaceInFiles, "project");
            AssertHasParameters(tools, McpTools.Rename, "renameFiles", "force");
            AssertHasParameters(tools, McpTools.ApplyCodeAction, "choice", "name");
            AssertHasParameters(tools, McpTools.BreakpointSet, "path", "line", "condition", "hitCondition", "logMessage",
                "suspend", "enabled", "temporary", "exception", "caught", "uncaught", "method");
            JsonElement breakpointSchema = tools.Single(t => t.Name == McpTools.BreakpointSet).ProtocolTool.InputSchema;
            string[] required = breakpointSchema.TryGetProperty("required", out JsonElement requiredBySchema)
                ? [.. requiredBySchema.EnumerateArray().Select(p => p.GetString() ?? string.Empty)]
                : [];
            Assert.DoesNotContain("path", required);
            Assert.DoesNotContain("line", required);
            AssertHasParameters(tools, McpTools.DebugState, "session");
            AssertHasParameters(tools, McpTools.DebugStep, "session");
            AssertHasParameters(tools, McpTools.DebugContinue, "session");
            AssertHasParameters(tools, McpTools.DebugPause, "session");
            AssertHasParameters(tools, McpTools.DebugEvaluate, "session");
            AssertHasParameters(tools, McpTools.DebugInput, "session");
            AssertHasParameters(tools, McpTools.TestsRun, "debug");
            AssertHasParameters(tools, McpTools.HotReload, "restart", "waitSeconds");
            AssertHasParameters(tools, McpTools.Usages, "path", "line", "column", "symbol", "within", "from");
            AssertHasParameters(tools, McpTools.Hierarchy, "path", "line", "column", "direction", "symbol", "within");
            AssertHasParameters(tools, McpTools.Refactor, "kind", "path", "line", "column", "endLine", "endColumn", "options", "describe");
            AssertHasParameters(tools, McpTools.LibrarySearch, "query", "limit", "versions");
            AssertHasParameters(tools, McpTools.LibraryAdd, "coordinates", "module", "scope", "transitive", "sources", "javadoc");
            AssertHasParameters(tools, McpTools.ProjectStructure, "action", "jdk", "languageLevel", "path", "module", "kind", "library", "scope");
            AssertHasParameters(tools, McpTools.DebugAttach, "port", "host", "waitSeconds");
            AssertHasParameters(tools, McpTools.Profile, "configuration", "arguments", "seconds", "top", "memory", "attach", "preset");

            CallToolResult text = await CallAsync(agent, McpTools.EditorText, new() { ["path"] = "Main.java" });
            Assert.Equal("     1\tclass Main {}", Text(text));
            CallToolResult cut = await CallAsync(agent, McpTools.EditorText, new() { ["path"] = "Big.java" });
            Assert.True(Text(cut).Length <= AgentAnswers.MostCharacters, "editor_text outgrew an answer");
            Assert.Contains("reads on", Text(cut), StringComparison.Ordinal);

            CallToolResult found = await CallAsync(agent, McpTools.FindInFiles, new() { ["text"] = "class Main" });
            JsonElement matches = Json(found);
            Assert.Equal(1, matches.GetProperty("count").GetInt32());
            Assert.Equal("Main.java", matches.GetProperty("matches")[0].GetProperty("path").GetString());

            CallToolResult outside = await Refused(agent, McpTools.EditorText, new() { ["path"] = "/etc/hostname" });
            Assert.Contains("outside", Text(outside), StringComparison.Ordinal);

            CallToolResult actions = await CallAsync(agent, McpTools.IdeActions, new() { ["query"] = "Find" });
            Assert.Contains("Find", Text(actions), StringComparison.Ordinal);
            CallToolResult settings = await CallAsync(agent, McpTools.Settings, []);
            Assert.False(Json(settings).GetProperty("kept").GetBoolean());

            CallToolResult windows = await CallAsync(agent, McpTools.AppWindows, new() { ["app"] = "ide" });
            Assert.Equal("EditorWindow", Json(windows)[0].GetProperty("type").GetString());
            CallToolResult picture = await CallAsync(agent, McpTools.AppScreenshot, []);
            Assert.IsType<ImageContentBlock>(picture.Content[0]);
            CallToolResult tree = await CallAsync(agent, McpTools.AppTree, new() { ["filter"] = "Main.java" });
            Assert.Contains("Main.java", Text(tree), StringComparison.Ordinal);
            await Refused(agent, McpTools.AppWindows, new() { ["app"] = "run" });

            // No Git repository in the folder: said so, not failed.
            CallToolResult status = await Refused(agent, McpTools.VcsStatus, []);
            Assert.DoesNotContain(WayfarerTools.Faulted, Text(status), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    private static void AssertHasParameters(IList<McpClientTool> tools, string tool, params string[] parameters)
    {
        JsonElement schema = tools.Single(t => t.Name == tool).ProtocolTool.InputSchema;
        JsonElement properties = schema.GetProperty("properties");
        foreach (string parameter in parameters)
        {
            Assert.True(properties.TryGetProperty(parameter, out _), $"{tool} has no {parameter} parameter");
        }
    }

    [AvaloniaFact]
    public async Task AnAgentsOpenNeverKeepsItInOnAFolderThePersonOpensMeanwhile()
    {
        string folder = Folder();
        string asked = Folder();
        string theirs = Folder();
        EditorWindow window = await OpenedAsync(folder);
        TaskCompletionSource<ProjectTrustDecision> trust = new();
        window.TrustPromptRunner = _ => trust.Task;
        try
        {
            await using McpClient agent = await LetInAsync(window);
            Task<CallToolResult> opening = agent.CallToolAsync(McpTools.Open, new Dictionary<string, object?> { ["path"] = asked }, cancellationToken: Cancel).AsTask();
            Answer(await QuestionAsync(window), EditorWindow.AllowAgent);
            // The agent's open waits on the trust question while the person opens another folder.
            await Pumped(() => window.AskingTrust is not null);
            Assert.NotNull(window.AskingTrust);
            await window.OpenWorkspaceAsync(theirs, Cancel);
            await Pumped(() => window.Agents == 0);
            Assert.Equal(0, window.Agents);
            trust.SetResult(ProjectTrustDecision.Cancel);
            await Pumped(() => opening.IsCompleted);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
            TestFolders.Delete(asked);
            TestFolders.Delete(theirs);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentsOpenGivenUpAtTheTrustQuestionOpensNothing()
    {
        string folder = Folder();
        string asked = Folder();
        EditorWindow window = await OpenedAsync(folder);
        TaskCompletionSource<ProjectTrustDecision> trust = new();
        window.TrustPromptRunner = _ => trust.Task;
        try
        {
            await using McpClient agent = await LetInAsync(window);
            using CancellationTokenSource giveUp = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            Task<CallToolResult> opening = agent.CallToolAsync(McpTools.Open, new Dictionary<string, object?> { ["path"] = asked }, cancellationToken: giveUp.Token).AsTask();
            Answer(await QuestionAsync(window), EditorWindow.AllowAgent);
            await Pumped(() => window.AskingTrust is not null);
            Assert.NotNull(window.AskingTrust);
            giveUp.Cancel();
            await Pumped(() => opening.IsCompleted);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
            // The question is taken away; an answer that comes later opens nothing.
            await Pumped(() => window.AskingTrust is null, TimeSpan.FromSeconds(5));
            trust.TrySetResult(ProjectTrustDecision.TrustProject);
            await Wait.ForAsync(TimeSpan.FromSeconds(2), "a folder wrongly opened on the late answer would have opened", Cancel);
            Assert.Equal(folder, window.Folder);
            Assert.Null(window.AskingTrust);
            Assert.False(Passenger.Core.WorkspaceTrust.Trusts(asked));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
            TestFolders.Delete(asked);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentNeverOpensAnotherFolderOverUnsavedChanges()
    {
        string folder = Folder();
        string asked = Folder();
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            window.Editor.Document.Edit([new Passenger.Text.TextEdit(0, 0, "// unsaved\n")], Passenger.Text.SelectionSet.Single(0), Passenger.Text.SelectionSet.Single(11));
            Assert.True(window.Editor.Document.IsModified);
            await using McpClient agent = await ConnectAsync(window);
            CallToolResult refused = await Refused(agent, McpTools.Open, new() { ["path"] = asked });
            Assert.Contains("unsaved", Text(refused), StringComparison.Ordinal);
            Assert.Equal(folder, window.Folder);
            Assert.True(window.Editor.Document.IsModified);
            Assert.StartsWith("// unsaved", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
            TestFolders.Delete(asked);
        }
    }

    [AvaloniaFact]
    public async Task SymbolsOfAFolderNotTrustedAreRefusedNotMissed()
    {
        string folder = Folder();
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            await using McpClient agent = await ConnectAsync(window);
            Assert.NotEqual("trusted", Json(await CallAsync(agent, McpTools.Workspace, [])).GetProperty("trust").GetString());
            CallToolResult symbols = await Refused(agent, McpTools.FindSymbol, new() { ["query"] = "Main" });
            Assert.Contains("not trusted", Text(symbols), StringComparison.Ordinal);
            CallToolResult named = await Refused(agent, McpTools.Definition, new() { ["symbol"] = "Main" });
            Assert.Contains("not trusted", Text(named), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    /// <summary>An agent connected to a person's window and let in, its first call answered.</summary>
    private static async Task<McpClient> LetInAsync(EditorWindow window)
    {
        McpClient agent = await ConnectAsync(window);
        Task<CallToolResult> first = agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask();
        Answer(await AdmissionAsync(window), EditorWindow.AllowAgent);
        Assert.NotEqual(true, (await Until(first)).IsError);
        Assert.Equal(1, window.Agents);
        return agent;
    }

    /// <summary>A search reaches only what the agent reads: a file the person opened outside the folder (the open files'
    /// scope searches it), or one a link in the folder leads out to, is none of its matches.</summary>
    [AvaloniaFact]
    public async Task FindInFilesFindsNothingOutsideTheFolder()
    {
        string folder = Folder();
        string elsewhere = Folder();
        string secret = Path.Combine(elsewhere, "Secret.java");
        File.WriteAllText(secret, "class Main { String secret; }");
        File.CreateSymbolicLink(Path.Combine(folder, "Linked.java"), secret);
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            window.OpenSource(secret);
            await using McpClient agent = await ConnectAsync(window);
            JsonElement open = Json(await CallAsync(agent, McpTools.FindInFiles, new() { ["text"] = "class Main", ["scope"] = "openFiles" }));
            Assert.Equal(1, open.GetProperty("count").GetInt32());
            Assert.Equal("Main.java", open.GetProperty("matches")[0].GetProperty("path").GetString());
            JsonElement project = Json(await CallAsync(agent, McpTools.FindInFiles, new() { ["text"] = "secret" }));
            Assert.Equal(0, project.GetProperty("count").GetInt32());
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
            TestFolders.Delete(elsewhere);
        }
    }

    /// <summary>vcs_log reads on through the same history its first page began, every branch's, a commit on a branch beside
    /// the one named never left out; and an answer past its room says where to read on.</summary>
    [AvaloniaFact]
    public async Task TheHistoryReadsOnThroughEveryBranch()
    {
        string folder = Folder();
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "add", "Main.java");
        Git(folder, "commit", "-q", "-m", "base");
        Git(folder, "checkout", "-q", "-b", "side");
        Git(folder, "commit", "-q", "--allow-empty", "-m", "side");
        Git(folder, "checkout", "-q", "main");
        Git(folder, "commit", "-q", "--allow-empty", "-m", "main 1");
        Git(folder, "commit", "-q", "--allow-empty", "-m", "main 2");
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            await using McpClient agent = await ConnectAsync(window);
            string[] all = [.. Json(await CallAsync(agent, McpTools.VcsLog, new() { ["count"] = 10 })).EnumerateArray().Select(c => c.GetProperty("subject").GetString()!)];
            Assert.Equal(4, all.Length);
            List<string> paged = [];
            string? before = null;
            for (int page = 0; page < 4; page++)
            {
                JsonElement one = Json(await CallAsync(agent, McpTools.VcsLog, new() { ["count"] = 1, ["before"] = before }))[0];
                paged.Add(one.GetProperty("subject").GetString()!);
                before = one.GetProperty("hash").GetString();
            }
            Assert.Equal(all, paged);

            // Long subjects: more than an answer holds, so it says how to read on.
            string subject = new('s', 2000);
            for (int i = 0; i < 80; i++)
            {
                Git(folder, "commit", "-q", "--allow-empty", "-m", $"{i} {subject}");
            }
            CallToolResult cut = await CallAsync(agent, McpTools.VcsLog, new() { ["count"] = 80 });
            Assert.True(Text(cut).Length <= AgentAnswers.MostCharacters, "vcs_log outgrew an answer");
            Assert.Matches("before [0-9a-f]{40} reads on", Text(cut));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentIsToldKotlinIsStillImportingWhenItsImportOutlastsTheWaitLimit()
    {
        string folder = Folder();
        string kt = Path.Combine(folder, "Main.kt");
        File.WriteAllText(kt, "fun main() {}\n");
        Passenger.Core.WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        window.AgentServerLimit = TimeSpan.FromMilliseconds(200);
        try
        {
            WayfarerWanderer.Jvm.InMemoryLanguageTransport transport = TestLanguageSession.Install(window, folder, language: "kotlin", ready: false,
                responder: TestLanguageSession.For(new Dictionary<string, Func<JsonElement, JsonElement?>>
                {
                    ["textDocument/documentSymbol"] = _ => TestLanguageSession.Json("""
                        [{"name":"main","kind":12,"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":13}},"selectionRange":{"start":{"line":0,"character":4},"end":{"line":0,"character":8}}}]
                        """),
                }));
            window.OpenSource(kt);

            // Opening the file asks for its outline (documentSymbol); that syntactic answer must not mark Kotlin ready.
            WayfarerWanderer.Jvm.JvmLanguageClient kotlin = window.LanguageSession.Running("kotlin")!;
            JsonElement symbols = await kotlin.RequestAsync("textDocument/documentSymbol",
                new { textDocument = new { uri = new Uri(kt).AbsoluteUri } }, Cancel);
            Assert.Equal(1, symbols.GetArrayLength());
            Assert.False(kotlin.IsReady);

            transport.Raise(TestLanguageSession.Json("""
                {"jsonrpc":"2.0","method":"intellij/importLog","params":{"message":"Importing with Gradle","failed":false,"succeeded":false,"started":true}}
                """));

            await using McpClient agent = await ConnectAsync(window);
            CallToolResult importing = await Refused(agent, McpTools.Outline, new() { ["path"] = "Main.kt" });
            string message = Text(importing);
            Assert.Contains("Kotlin is still importing", message, StringComparison.Ordinal);
            // The log has a build's own words, which may be an address or an argument of it: they are not repeated.
            Assert.DoesNotContain("Importing with Gradle", message, StringComparison.Ordinal);
            Assert.DoesNotContain("took longer than", message, StringComparison.Ordinal);

            transport.Raise(TestLanguageSession.Json("""
                {"jsonrpc":"2.0","method":"intellij/importLog","params":{"message":"Workspace imported successfully","failed":false,"succeeded":true,"started":false}}
                """));
            CallToolResult outline = await CallAsync(agent, McpTools.Outline, new() { ["path"] = "Main.kt" });
            Assert.Contains("main", Text(outline), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Passenger.Core.WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>Runs git in <paramref name="folder"/>, as a test's own author, and fails where it fails.</summary>
    internal static void Git(string folder, params string[] arguments)
    {
        System.Diagnostics.ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Test";
        start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using System.Diagnostics.Process git = System.Diagnostics.Process.Start(start)!;
        string error = git.StandardError.ReadToEnd();
        git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error}");
    }

    /// <summary>A folder of the test's own with one Java file in it, as the window names it.</summary>
    internal static string Folder()
    {
        string folder = TestFolders.Create("wayfarer-mcp-");
        File.WriteAllText(Path.Combine(folder, "Main.java"), "class Main {}");
        return folder;
    }

    /// <summary>A shown window open on <paramref name="folder"/>, trusted or not, a person at it unless
    /// <paramref name="unattended"/>.</summary>
    private static async Task<EditorWindow> OpenedAsync(string folder, bool unattended = false)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = unattended;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        window.OpenSource(Path.Combine(folder, "Main.java"));
        return window;
    }

    /// <summary>The SDK's client over a window's socket, as an agent's <c>--mcp-attach</c> connects.</summary>
    internal static async Task<McpClient> ConnectAsync(EditorWindow window)
    {
        string path = window.AgentSocketPath ?? throw new InvalidOperationException("The window does not listen for agents");
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
        NetworkStream stream = new(socket, ownsSocket: true);
        return await Until(McpClient.CreateAsync(new StreamClientTransport(stream, stream),
            new McpClientOptions { ClientInfo = new Implementation { Name = "test-agent", Version = "1.0" } }, cancellationToken: Cancel));
    }

    internal static Task<CallToolResult> CallAsync(McpClient agent, string tool, Dictionary<string, object?> arguments, TimeSpan? limit = null) =>
        Answered(agent, tool, arguments, error: false, limit);

    internal static Task<CallToolResult> Refused(McpClient agent, string tool, Dictionary<string, object?> arguments, TimeSpan? limit = null) =>
        Answered(agent, tool, arguments, error: true, limit);

    private static async Task<CallToolResult> Answered(McpClient agent, string tool, Dictionary<string, object?> arguments, bool error, TimeSpan? limit = null)
    {
        CallToolResult answer = await Until(agent.CallToolAsync(tool, arguments, cancellationToken: Cancel).AsTask(), limit);
        Assert.True((answer.IsError == true) == error, $"{tool} answered {(answer.IsError == true ? "an error" : "")}: {Text(answer)}");
        return answer;
    }

    internal static string Text(CallToolResult answer) => string.Join("\n", answer.Content.OfType<TextContentBlock>().Select(t => t.Text));

    internal static JsonElement Json(CallToolResult answer) => JsonDocument.Parse(answer.Content.OfType<TextContentBlock>().First().Text).RootElement;

    /// <summary>The admission question the window puts to the person, once it is shown.</summary>
    internal static async Task<AgentAdmissionDialog> AdmissionAsync(EditorWindow window)
    {
        await Pumped(() => window.AgentQuestions.Count > 0);
        return Assert.IsType<AgentAdmissionDialog>(Assert.Single(window.AgentQuestions));
    }

    /// <summary>The confirmation question the window puts to the person, once it is shown.</summary>
    private static async Task<ConfirmDialog> QuestionAsync(EditorWindow window)
    {
        await Pumped(() => window.AgentQuestions.Count > 0);
        return Assert.IsType<ConfirmDialog>(Assert.Single(window.AgentQuestions));
    }

    /// <summary>Clicks a question's button.</summary>
    internal static void Answer(Window dialog, string button) =>
        dialog.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>A task waited for while the UI thread runs, for at most a minute.</summary>
    internal static async Task<T> Until<T>(Task<T> task, TimeSpan? limit = null)
    {
        TimeSpan wait = limit ?? TimeSpan.FromMinutes(1);
        await Pumped(() => task.IsCompleted, wait);
        Assert.True(task.IsCompleted, $"Nothing answered within {wait.TotalSeconds:0} seconds");
        return await task;
    }

    internal static async Task<T> Until<T>(ValueTask<T> task) => await Until(task.AsTask());

    internal static Task Pumped(Func<bool> done, TimeSpan? limit = null, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(done))] string what = "") =>
        Wait.UntilAsync(done, what, limit: limit);
}
