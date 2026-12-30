using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Http;
using WayfarerWanderer.App.Testing;

namespace WayfarerWanderer.Tests;

/// <summary>The HTTP Client window and its actions over a loopback server: a request sent from the editor and its answer
/// shown, what is refused and why, what is asked first, and what ends as the folder closes.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class HttpClientWindowTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-http-window-");
    private readonly string project;
    private readonly string file;

    public HttpClientWindowTests()
    {
        project = PathNames.Canonical(Directory.CreateDirectory(Path.Combine(root, "shop")).FullName);
        file = Path.Combine(project, "api.http");
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(project);
        TestFolders.Delete(root);
    }

    private async Task<EditorWindow> OpenAsync(string text, bool trusted = true, int line = 0)
    {
        await File.WriteAllTextAsync(file, text, Cancel);
        if (trusted)
        {
            WorkspaceTrust.Trust(project);
        }
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(root, "state");
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(project, Cancel);
        window.NavigateTo(file, new TextPosition(line, 0));
        Settle(window);
        return window;
    }

    private static void Settle(EditorWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task CloseAsync(EditorWindow window)
    {
        await window.CloseProjectAsync();
        window.Close();
    }

    private static string? WhyNot(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context());

    private static async Task<HttpAnswer> AnswerAsync(EditorWindow window)
    {
        await Wait.UntilAsync(() => window.HttpSent.Entries.FirstOrDefault()?.Answer is not null && window.Actions.Registry.Work.Of(AppActions.TestEndpoint) is null, "an answer", () => window.HttpClientWindow.Response.Said ?? "nothing");
        Settle(window);
        return window.HttpSent.Entries[0].Answer!;
    }

    [AvaloniaFact]
    public async Task ARequestIsSentFromTheEditorAndItsAnswerShown()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("""{"path":"PATH"}""".Replace("PATH", r.Path, StringComparison.Ordinal), headers: ["Content-Type: application/json", "Set-Cookie: sid=s3cret-cookie"]));
        await File.WriteAllTextAsync(Path.Combine(project, "http-client.env.json"), JsonSerializer.Serialize(new Dictionary<string, object> { ["dev"] = new { host = server.Url } }), Cancel);
        EditorWindow window = await OpenAsync("### One\nGET {{host}}/one\nAuthorization: Bearer typed-t0ken\n\n### Two\nGET {{host}}/two\n", line: 5);
        try
        {
            Assert.Equal([1, 5], window.RunMarks.Marks.Where(m => m.Kind == RunMarkKind.Request).Select(m => m.Line));
            Assert.True(window.Actions.TryExecute(AppActions.TestEndpoint));
            await Wait.UntilAsync(() => window.HttpClientWindow.Response.Said?.Contains("{{host}}", StringComparison.Ordinal) == true, "the missing variable to be named");
            Assert.Empty(server.Requests);

            HttpClientView view = window.HttpClientWindow;
            await Wait.UntilAsync(() => view.Environments.Count == 2, "the environments");
            Assert.Equal([HttpClientView.NoEnvironment, "dev"], view.Environments);
            view.EnvironmentBox.SelectedIndex = 1;
            // What is sent is what the editor has, saved or not.
            window.Editor.Document.Edit([new TextEdit(window.Editor.Document.Snapshot.ToString().LastIndexOf("/two", StringComparison.Ordinal) + 4, 0, "2")], window.Editor.Selections, window.Editor.Selections);
            window.Actions.TryExecute(AppActions.TestEndpoint);
            await AnswerAsync(window);
            Assert.Equal("/two2", server.Requests.Single().Path);
            Assert.StartsWith("200 OK", view.Response.Said, StringComparison.Ordinal);
            Assert.Equal("{\n  \"path\": \"/two2\"\n}", view.Response.Editor.Document.Snapshot.ToString());

            // Its credentials stay dots until the person shows them, the request's and the answer's alike.
            await window.SendHttpAsync(file, 1);
            await AnswerAsync(window);
            view.Response.Part = HttpPart.Request;
            Assert.DoesNotContain("typed-t0ken", view.Response.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            view.Response.Part = HttpPart.Headers;
            Assert.DoesNotContain("s3cret-cookie", view.Response.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            view.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => b.Name == "httpShowSecrets").IsChecked = true;
            Assert.Contains("s3cret-cookie", view.Response.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(["One", "Two"], window.HttpSent.Entries.Select(e => e.Call.Title));

            window.Actions.TryExecute(AppActions.HttpSendAgain);
            await Wait.UntilAsync(() => server.Requests.Count == 3, "the request to go again");
            await AnswerAsync(window);
            Assert.Null(WhyNot(window, AppActions.HttpSaveBody));
            window.Actions.TryExecute(AppActions.HttpClearSent);
            Assert.Empty(window.HttpSent.Entries);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnUntrustedFoldersFileIsReadButNotSent()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("never"));
        EditorWindow window = await OpenAsync($"GET {server.Url}\n", trusted: false);
        try
        {
            Assert.Single(window.RunMarks.Marks);
            Assert.Equal(Refusals.Untrusted, WhyNot(window, AppActions.TestEndpoint));
            Assert.False(window.Actions.TryExecute(AppActions.TestEndpoint));
            await window.SendHttpAsync(file, 0);
            Assert.Empty(window.HttpSent.Entries);
            Assert.Empty(server.Requests);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task WhatCannotBeSentSaysWhy()
    {
        string other = Path.Combine(root, "elsewhere.http");
        await File.WriteAllTextAsync(other, "GET http://localhost\n", Cancel);
        EditorWindow window = await OpenAsync("@a = 1\n\n### x\nGET http://localhost\n");
        try
        {
            Assert.Equal(Refusals.NoHttpRequestHere, WhyNot(window, AppActions.TestEndpoint));
            Assert.Equal(Refusals.NoHttpRequest, WhyNot(window, AppActions.HttpCancel));
            Assert.Equal(Refusals.NoHttpSent, WhyNot(window, AppActions.HttpClearSent));
            Assert.Equal(Refusals.NoHttpChosen, WhyNot(window, AppActions.HttpSendAgain));
            Assert.Equal(Refusals.NoHttpChosen, WhyNot(window, AppActions.HttpSaveBody));
            window.NavigateTo(other, default);
            Assert.Equal(Refusals.HttpFileOutside("elsewhere.http"), WhyNot(window, AppActions.TestEndpoint));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("folder")]
    [InlineData("another folder")]
    [InlineData("window")]
    [InlineData("trust")]
    public async Task WhatIsUnderWayEnds(string by)
    {
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackHttp server = new(async (_, stream, stop) =>
        {
            asked.TrySetResult();
            await LoopbackHttp.GoneAsync(stream, stop);
            ended.TrySetResult();
        });
        EditorWindow window = await OpenAsync($"GET {server.Url}/slow\n");
        bool closed = false;
        try
        {
            Assert.True(window.Actions.TryExecute(AppActions.TestEndpoint));
            await Wait.UntilAsync(() => asked.Task.IsCompleted, "the request to arrive");
            Assert.Contains("Already under way", WhyNot(window, AppActions.TestEndpoint), StringComparison.Ordinal);
            switch (by)
            {
                case "cancel":
                    Assert.True(window.Actions.TryExecute(AppActions.HttpCancel));
                    Assert.True((await AnswerAsync(window)).Stopped);
                    break;
                case "folder":
                    await window.CloseProjectAsync();
                    break;
                case "another folder":
                    await window.OpenWorkspaceAsync(Directory.CreateDirectory(Path.Combine(root, "other")).FullName, Cancel);
                    break;
                case "window":
                    window.Close();
                    closed = true;
                    break;
                case "trust":
                    WorkspaceTrust.TakeBack(project);
                    break;
            }
            await Wait.UntilAsync(() => ended.Task.IsCompleted, "the connection to end");
            await Wait.UntilAsync(() => window.Actions.Registry.Work.Of(AppActions.TestEndpoint) is null, "the work to end");
            if (by is "folder" or "another folder")
            {
                Assert.Empty(window.HttpSent.Entries);
            }
        }
        finally
        {
            if (!closed)
            {
                await CloseAsync(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task AVariableOfThePersonsEnvironmentIsAskedAboutOnce()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("ok"));
        Environment.SetEnvironmentVariable("WAYFARER_HTTP_WINDOW", "from-env");
        EditorWindow window = await OpenAsync($"GET {server.Url}\nX-Env: {{{{$processEnv WAYFARER_HTTP_WINDOW}}}}\n");
        try
        {
            Task refused = window.SendHttpAsync(file, 0);
            await Wait.UntilAsync(() => window.AskedOfHttp is { IsVisible: true }, "the question");
            Assert.Contains("WAYFARER_HTTP_WINDOW", window.AskedOfHttp!.Text, StringComparison.Ordinal);
            Assert.Contains(server.Url, window.AskedOfHttp.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("from-env", window.AskedOfHttp.Text, StringComparison.Ordinal);
            window.AskedOfHttp.Close(false);
            await refused;
            Assert.Empty(server.Requests);

            Task sending = window.SendHttpAsync(file, 0);
            await Wait.UntilAsync(() => window.AskedOfHttp is { IsVisible: true }, "the question again");
            window.AskedOfHttp!.Close(true);
            await sending;
            await window.SendHttpAsync(file, 0);
            Assert.Equal(["from-env", "from-env"], server.Requests.Select(r => r.Headers["X-Env"]));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYFARER_HTTP_WINDOW", null);
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AQuestionClosesWithWhatItIsAbout()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("never"));
        Environment.SetEnvironmentVariable("WAYFARER_HTTP_ASKED", "from-env");
        EditorWindow window = await OpenAsync($"GET {server.Url}\nX-Env: {{{{$processEnv WAYFARER_HTTP_ASKED}}}}\n");
        try
        {
            Task sending = window.SendHttpAsync(file, 0);
            await Wait.UntilAsync(() => window.AskedOfHttp is { IsVisible: true }, "the question");
            WorkspaceTrust.TakeBack(project);
            await Wait.UntilAsync(() => sending.IsCompleted, "the send to end");
            Assert.False(window.AskedOfHttp!.IsVisible);
            Assert.Null(window.Actions.Registry.Work.Of(AppActions.TestEndpoint));
            Assert.Empty(server.Requests);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYFARER_HTTP_ASKED", null);
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task TheMarksMenuSendsItsRequest()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("ok"));
        EditorWindow window = await OpenAsync($"GET {server.Url}/one\n\n###\nGET {server.Url}/two\n");
        try
        {
            Point at = window.Editor.TranslatePoint(window.Editor.GutterColumnPoint(window.RunMarks, 3), window)!.Value;
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Settle(window);
            MenuItem send = Assert.Single(window.RunMarkMenu!.Items.OfType<MenuItem>());
            Assert.True(send.IsEnabled);
            send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            window.RunMarkMenu?.Close();
            await Wait.UntilAsync(() => window.HttpSent.Entries.Count == 1, "the request");
            await AnswerAsync(window);
            Assert.Equal("/two", server.Requests.Single().Path);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ACertificateIsTrustedOnlyAsThePersonSays()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("secure"), tls: true);
        EditorWindow window = await OpenAsync($"GET {server.Url}\n");
        try
        {
            await window.SendHttpAsync(file, 0);
            SentRequest refused = window.HttpSent.Entries.Single();
            Assert.Contains("not trusted", window.HttpClientWindow.Response.Said, StringComparison.Ordinal);
            Assert.Contains("loopback test", window.HttpClientWindow.Response.Offered, StringComparison.Ordinal);
            Task no = window.TrustHttpCertificateAsync(refused);
            await Wait.UntilAsync(() => window.AskedOfHttp is { IsVisible: true }, "the question");
            window.AskedOfHttp!.Close(false);
            await no;
            Assert.Empty(server.Requests);
            Task yes = window.TrustHttpCertificateAsync(refused);
            await Wait.UntilAsync(() => window.AskedOfHttp is { IsVisible: true }, "the question again");
            window.AskedOfHttp!.Close(true);
            await yes;
            Assert.Equal("secure", window.HttpSent.Entries[0].Answer!.Text());
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentSendsNothing()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("never"));
        EditorWindow window = await OpenAsync($"GET {server.Url}\n");
        window.AgentsUnattended = true;
        try
        {
            window.ToolDock.Show(ToolWindowIds.Endpoints);
            Settle(window);
            // The folder has no build to import, which the status bar says last of all.
            await Wait.UntilAsync(() => window.StatusText?.StartsWith("Import of", StringComparison.Ordinal) == true, "the import to end", () => window.StatusText ?? "nothing");
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            var refused = await agent.CallToolAsync("ide_action", new Dictionary<string, object?> { ["action"] = AppActions.TestEndpoint }, cancellationToken: Cancel);
            Assert.True(refused.IsError);
            Assert.Contains(Refusals.HttpByThePerson, McpWindowTests.Text(refused), StringComparison.Ordinal);
            // A click of its own on the window's button is refused as its action is.
            var tree = await agent.CallToolAsync("app_tree", new Dictionary<string, object?> { ["app"] = "ide" }, cancellationToken: Cancel);
            Assert.NotEqual(true, tree.IsError);
            Button send = window.HttpClientWindow.GetVisualDescendants().OfType<Button>().First(b => b.Name == AppActions.TestEndpoint);
            // The failed import's banner moves it as it is laid out.
            Settle(window);
            Point at = send.TranslatePoint(new Point(send.Bounds.Width / 2, send.Bounds.Height / 2), window)!.Value;
            var clicked = await agent.CallToolAsync("app_click", new Dictionary<string, object?> { ["app"] = "ide", ["x"] = at.X, ["y"] = at.Y }, cancellationToken: Cancel);
            Assert.NotEqual(true, clicked.IsError);
            Settle(window);
            Assert.Equal(Refusals.HttpByThePerson, window.StatusText);
            Assert.Empty(window.HttpSent.Entries);
            Assert.Empty(server.Requests);

            // Nor again what the person sent, nor its body saved.
            await window.SendHttpAsync(file, 0);
            await AnswerAsync(window);
            foreach (string action in new[] { AppActions.HttpSendAgain, AppActions.HttpSaveBody })
            {
                Assert.True((await agent.CallToolAsync("ide_action", new Dictionary<string, object?> { ["action"] = action }, cancellationToken: Cancel)).IsError);
            }
            Assert.Single(server.Requests);
        }
        finally
        {
            await CloseAsync(window);
        }
    }
}
