using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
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
                ConfirmDialog asked = await QuestionAsync(window);
                Assert.Equal("Let test-agent in?", asked.Title);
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
            Answer(await QuestionAsync(window), EditorWindow.DontAllowAgent);
            CallToolResult refused = await Until(call);
            Assert.True(refused.IsError);
            Assert.Contains("did not let test-agent work there", Text(refused), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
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
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AWindowStartedForAnAgentLetsItInUnasked()
    {
        string folder = Folder();
        EditorWindow window = await OpenedAsync(folder, unattended: true);
        try
        {
            await using McpClient agent = await ConnectAsync(window);
            CallToolResult answered = await Until(agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel).AsTask());
            Assert.NotEqual(true, answered.IsError);
            Assert.Empty(window.AgentQuestions);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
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
            string[] names = [.. tools.Select(t => t.Name)];
            foreach (string tool in new[] { McpTools.Workspace, McpTools.Open, McpTools.EditorText, McpTools.Outline, McpTools.FindSymbol, McpTools.SymbolInfo,
                McpTools.Definition, McpTools.Diagnostics, McpTools.FindInFiles, McpTools.VcsStatus, McpTools.VcsLog, McpTools.Settings, McpTools.IdeActions,
                McpTools.AppWindows, McpTools.AppTree, McpTools.AppScreenshot })
            {
                Assert.Contains(tool, names);
            }
            Assert.All(tools.Where(t => t.Name != McpTools.Open), t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint, $"{t.Name} is not read-only"));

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
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A folder of the test's own with one Java file in it, as the window names it.</summary>
    internal static string Folder()
    {
        string folder = Passenger.Core.PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-mcp-").FullName);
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

    private static Task<CallToolResult> CallAsync(McpClient agent, string tool, Dictionary<string, object?> arguments) => Answered(agent, tool, arguments, error: false);

    private static Task<CallToolResult> Refused(McpClient agent, string tool, Dictionary<string, object?> arguments) => Answered(agent, tool, arguments, error: true);

    private static async Task<CallToolResult> Answered(McpClient agent, string tool, Dictionary<string, object?> arguments, bool error)
    {
        CallToolResult answer = await Until(agent.CallToolAsync(tool, arguments, cancellationToken: Cancel).AsTask());
        Assert.True((answer.IsError == true) == error, $"{tool} answered {(answer.IsError == true ? "an error" : "")}: {Text(answer)}");
        return answer;
    }

    internal static string Text(CallToolResult answer) => string.Join("\n", answer.Content.OfType<TextContentBlock>().Select(t => t.Text));

    internal static JsonElement Json(CallToolResult answer) => JsonDocument.Parse(answer.Content.OfType<TextContentBlock>().First().Text).RootElement;

    /// <summary>The question the window puts to the person, once it is shown.</summary>
    private static async Task<ConfirmDialog> QuestionAsync(EditorWindow window)
    {
        await Pumped(() => window.AgentQuestions.Count > 0);
        return Assert.IsType<ConfirmDialog>(Assert.Single(window.AgentQuestions));
    }

    /// <summary>Clicks a question's button.</summary>
    private static void Answer(ConfirmDialog dialog, string button) =>
        dialog.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>A task waited for while the UI thread runs, for at most a minute.</summary>
    internal static async Task<T> Until<T>(Task<T> task)
    {
        await Pumped(() => task.IsCompleted, TimeSpan.FromMinutes(1));
        Assert.True(task.IsCompleted, "Nothing answered within a minute");
        return await task;
    }

    internal static async Task<T> Until<T>(ValueTask<T> task) => await Until(task.AsTask());

    private static async Task Pumped(Func<bool> done, TimeSpan? limit = null)
    {
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < (limit ?? TimeSpan.FromSeconds(30)))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, Cancel);
        }
    }
}
