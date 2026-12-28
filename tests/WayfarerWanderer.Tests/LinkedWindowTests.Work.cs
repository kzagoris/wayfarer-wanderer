using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;
using EditorActions = WayfarerWanderer.App.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>What a person or an agent started of a linked build, as the link or its trust goes.</summary>
public sealed partial class LinkedWindowTests
{
    /// <summary>Has a build's wrapper run until it is ended.</summary>
    private void RunsOn(string folder)
    {
        File.AppendAllText(In(folder, "gradlew.bat"), "@:on\r\n@ping -n 2 127.0.0.1 >nul\r\n@goto on\r\n");
        File.AppendAllText(In(folder, "gradlew"), "while true; do sleep 1; done\n");
    }

    private Task<string?> UnlinkAsync(string folder) => Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))), Cancel);

    private string Built => string.Join('\n', Window.BuildTool.Output);

    /// <summary>A task that was named may be a program, whoever named it and where, and goes on without its link; a build that Wayfarer makes of a command does not.</summary>
    [AvaloniaTheory]
    [InlineData("Execute Task", true)]
    [InlineData("Build Project", false)]
    [InlineData("agent, task", true)]
    [InlineData("agent, task of a module", true)]
    [InlineData("agent, module", false)]
    public Task ANamedTaskOutlivesItsLinkAndABuildDoesNot(string how, bool goesOn) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        RunsOn("server");
        Window.OpenSource(Main("server"));
        await using McpClient? agent = how.StartsWith("agent", StringComparison.Ordinal) ? await AgentAsync() : null;
        Task? told = null;
        switch (how)
        {
            case "Execute Task":
                Window.AskBuildTask = (_, _) => Task.FromResult<string?>(":core:run --quiet");
                Take(EditorActions.ExecuteBuildTask);
                break;
            case "Build Project":
                Take(EditorActions.Build);
                break;
            case "agent, task":
                told = McpWindowTests.CallAsync(agent!, McpTools.Build, With(("task", "run")), TimeSpan.FromMinutes(1));
                break;
            case "agent, task of a module":
                told = McpWindowTests.CallAsync(agent!, McpTools.Build, With(("module", "core (server)"), ("task", "run")), TimeSpan.FromMinutes(1));
                break;
            default:
                told = McpWindowTests.CallAsync(agent!, McpTools.Build, With(("module", "core (server)")), TimeSpan.FromMinutes(1));
                break;
        }
        await Wait.UntilAsync(() => Ran("server").Length == 1, "the wrapper to run");
        Assert.Null(await UnlinkAsync("server"));
        await Wait.UntilAsync(() => Built.Contains("What is already running will continue.", StringComparison.Ordinal) || !Session.IsRunning, "the work to hear that its link went");
        Assert.Equal(goesOn, Session.IsRunning);
        await Session.CancelAsync();
        // An agent is told that it was cancelled, as an error.
        if (told is not null) await Record.ExceptionAsync(() => told);
    });

    /// <summary>Rerun of a Gradle run is of the run that was started, with its build, task and arguments, whatever is selected by then; and once its link is gone it is refused with nothing ended.</summary>
    [AvaloniaFact]
    public Task RerunIsOfTheGradleRunThatWasStarted() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        RunsOn("server");
        GradleRunConfiguration run = new(Guid.NewGuid(), "Serve", ":core:serve", ["--info"]) { Owner = Owner("server") }, other = new(Guid.NewGuid(), "Check", ":core:check", []) { Owner = Owner("desktop") };
        Session.GradleRuns.Save(other);
        Session.GradleRuns.Save(run);
        Session.GradleRuns.Select(run.Id);
        Take(EditorActions.Run);
        await Wait.UntilAsync(() => Ran("server").Length == 1, "the task to run");
        Session.GradleRuns.Select(other.Id);
        Task again = Window.RerunAsync();
        await Wait.UntilAsync(() => (Ran("server").Length == 2 || Ran("desktop").Length > 0) && Session.IsRunning, "it to be ended and started again");
        Assert.Empty(Ran("desktop"));
        Assert.Equal(Ran("server")[0], Ran("server")[1]);
        await again.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);

        Assert.Null(await UnlinkAsync("server"));
        Assert.Contains("The build in server is not linked now", WhyNot(EditorActions.Rerun), StringComparison.Ordinal);
        await Window.RerunAsync();
        Assert.True(Session.IsRunning, Built);
        Assert.Equal((2, 0), (Ran("server").Length, Ran("desktop").Length));
        await Session.CancelAsync();
    });

    private sealed class Drawer : IPreviewTransport<FormPreviewRequest>
    {
        public bool IsDisposed { get; private set; }

        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended { add { } remove { } }

        // Answered, as one that is not is taken for hung and ended for that.
        public void Send(FormPreviewRequest request) => Replied?.Invoke(this, new PreviewReply { Kind = PreviewKinds.Error, Sequence = request.Sequence, Message = "Nothing is drawn" });

        public void Dispose() => IsDisposed = true;
    }

    /// <summary>A previewer runs its build's classes: it ends as trust in its link is lost, though given again at once, and one of the opened folder's own build does not.</summary>
    [AvaloniaTheory]
    [InlineData("server", true)]
    [InlineData(".", false)]
    public Task APreviewerEndsWithTheTrustOfItsLink(string folder, bool ends) => ClosedAfterAsync(async () =>
    {
        await OpenIdeaAsync();
        List<Drawer> drawers = [];
        string? refused = null;
        Window.FormPreviews.Connect = target =>
        {
            // As the previewer's process asks just before it starts.
            try { target.Ready?.Invoke(); }
            catch (Exception why) when (why is UntrustedFolderException or TargetChangedException) { return (null, refused = why.Message); }
            Drawer made = new();
            drawers.Add(made);
            return (made, null);
        };
        Window.OpenSource(Put(FormDocumentModelTests.Main, folder, "core", "src", "main", "java", "example", "Main.form"));
        await Wait.UntilAsync(() => drawers.Count > 0 || refused is not null, "the form to be drawn");
        Assert.Null(refused);
        Drawer first = drawers[^1];
        // Hidden behind another file it is kept, and nothing is drawn that would ask again.
        Window.OpenSource(Put("notes", "notes.txt"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        await Wait.UntilAsync(() => !Window.FormPreviews.IsWaiting, "the answer to be heard");
        Assert.True(Window.FormPreviews.IsRunning && !first.IsDisposed);
        everything.Dispose();
        WorkspaceTrust.Trust(root);
        WorkspaceTrust.Decline(In("server"));
        WorkspaceTrust.Forget(In("server"));
        Assert.True(WorkspaceTrust.Trusts(In("server")));
        if (ends) await Wait.UntilAsync(() => first.IsDisposed, "the previewer to be ended");
        // What was told by then has been heard.
        await Session.Linked.SettleAsync(Cancel);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(ends, first.IsDisposed);
    });
}
