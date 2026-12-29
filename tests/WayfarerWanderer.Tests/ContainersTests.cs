using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Containers;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Containers window over a stand-in <c>docker</c> (<see cref="StandInDocker"/>): what it lists, streams, shows
/// and acts on, what an agent's tools answer, what the engine finds wrong with a compose file and a Dockerfile, and what an
/// untrusted folder refuses. And how the engine's answers are read, its secrets masked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ContainersTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-containers-");
    private readonly string project;
    private readonly StandInDocker docker;

    public ContainersTests()
    {
        project = PathNames.Canonical(Directory.CreateDirectory(Path.Combine(root, "shop")).FullName);
        docker = new StandInDocker(Path.Combine(root, "engine"));
        docker.Answer("ps", $$"""
            {"ID":"aaaaaaaaaaaa","Names":"shop-web-1","Image":"eclipse-temurin:21","State":"running","Status":"Up 5 minutes (healthy)","Ports":"0.0.0.0:8080->8080/tcp, [::]:8080->8080/tcp","Labels":"com.docker.compose.project=shop,com.docker.compose.service=web"}
            {"ID":"bbbbbbbbbbbb","Names":"shop-db-1","Image":"postgres:17","State":"exited","Status":"Exited (1) 2 minutes ago","Ports":"","Labels":"com.docker.compose.project=shop,com.docker.compose.service=db"}
            {"ID":"cccccccccccc","Names":"solo","Image":"redis:8","State":"paused","Status":"Up 1 hour (Paused)","Ports":"6379/tcp","Labels":""}
            {"ID":"dddddddddddd","Names":"brave_test","Image":"postgres:17","State":"running","Status":"Up 3 seconds","Ports":"","Labels":"org.testcontainers=true"}
            """);
        docker.Answer("images", """{"ID":"sha256:1234","Repository":"postgres","Tag":"17","Size":"438MB","CreatedAt":"2026-11-20 10:00:00 +0000 UTC"}""");
        docker.Answer("volume", """{"Name":"shop_data","Driver":"local","Labels":""}""");
        docker.Answer("network", """{"ID":"9999","Name":"bridge","Driver":"bridge","Labels":""}""");
        docker.Answer("logs", "Started ShopApplication in 2.1 seconds");
        docker.Answer("compose-logs", "web-1  | GET /orders 200");
        docker.Answer("stats", """{"Container":"aaaaaaaaaaaa","Name":"shop-web-1","CPUPerc":"12.50%","MemPerc":"3.10%","MemUsage":"248MiB / 7.8GiB","NetIO":"1kB / 2kB","BlockIO":"0B / 0B","PIDs":"31"}""");
        docker.Answer("inspect", """
            [{"Id":"aaaaaaaaaaaa","Name":"/shop-web-1","State":{"Status":"running","StartedAt":"2026-12-24T10:00:00.123456789Z","Health":{"Status":"healthy"}},
              "Config":{"Image":"eclipse-temurin:21","Env":["DB_PASSWORD=hunter22","JAVA_OPTS=-Xmx512m"],"Cmd":["java","--token","s3cretvalue"]},
              "NetworkSettings":{"Ports":{"8080/tcp":[{"HostIp":"0.0.0.0","HostPort":"8080"}]}}}]
            """);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(project);
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A stand-in still ending: the run's folder goes with the run.
        }
    }

    private async Task<EditorWindow> OpenAsync(bool trusted = true, bool unattended = false)
    {
        if (trusted)
        {
            WorkspaceTrust.Trust(project);
        }
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Engine = docker.Engine;
        window.AgentsUnattended = unattended;
        window.KeptStateRoot = Path.Combine(root, "state");
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(project, Cancel);
        return window;
    }

    private static async Task<ContainersView> ShowAsync(EditorWindow window)
    {
        window.ToolDock.Show(ToolWindowIds.Containers);
        ContainersView view = window.ContainersWindow;
        await Wait.UntilAsync(() => view.HasRead, "the engine to be read", () => Said(window));
        Settle(window);
        return view;
    }

    private static void Settle(EditorWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Picture(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Settle(window);
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(folder, name), PngBitmapEncoderOptions.Default);
        }
    }

    private static string Said(EditorWindow window) => window.StatusText ?? string.Empty;

    private static string? WhyNot(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, new ActionContext(window.Editor, null));

    [AvaloniaFact]
    public async Task ListsProjectsContainersAndTheRestAndStreamsTheChosenOnesDetails()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ContainersView view = await ShowAsync(window);
            Assert.Equal(["Compose", "shop", "db", "web", "Containers", "solo", "Testcontainers", "brave_test", "Images", "Volumes", "Networks"], view.Rows.Select(r => r.Label));
            Assert.Equal("Exited (1) and Running (1)", view.Rows.Single(r => r.Label == "shop").Detail);
            Assert.NotNull(WhyNot(window, AppActions.ContainerStop));
            Assert.All(view.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("app.containers.", StringComparison.Ordinal) == true && b.Content is PathIcon),
                b => Assert.True(((PathIcon)b.Content!).Data is not null, $"{b.Name} draws no icon"));

            // A service of one container: its log, then its stats, files and details.
            Assert.True(view.Choose(r => r.Label == "web"));
            await Wait.UntilAsync(() => view.Log.Console.Text.Contains("Started ShopApplication", StringComparison.Ordinal), "the log");
            Assert.StartsWith("docker logs -f --tail 1000", view.Log.Streaming, StringComparison.Ordinal);
            Assert.Null(WhyNot(window, AppActions.ContainerStop));
            Picture(window, "containers-log.png");

            view.ShowTab(ContainersView.StatsTab);
            await Wait.UntilAsync(() => view.Stats.Latest.Count == 1, "a reading", () => view.Stats.Said ?? "");
            Assert.Null(view.Log.Streaming);
            Assert.Equal(12.5, view.Stats.Latest[0].Cpu);
            Settle(window);
            Assert.Contains("248MiB / 7.8GiB (3.10%)", view.Stats.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Picture(window, "containers-stats.png");

            docker.Answer("exec", "app/\netc/\nrelease.txt");
            view.ShowTab(ContainersView.FilesTab);
            await Wait.UntilAsync(() => view.Files.Entries.Count == 3, "the files");
            Assert.Equal(["/app", "/etc", "/release.txt"], view.Files.Entries.Select(f => f.Path));
            Picture(window, "containers-files.png");

            view.ShowTab(ContainersView.DetailsTab);
            await Wait.UntilAsync(() => view.Details.Details is not null, "the details", () => view.Details.Said);
            Assert.Contains(("DB_PASSWORD", ContainerSecrets.Masked), view.Details.Details!.Environment);
            Assert.Contains(("JAVA_OPTS", "-Xmx512m"), view.Details.Details!.Environment);
            Picture(window, "containers-details.png");

            // A project's log is every service's, each with a toggle.
            Assert.True(view.Choose(r => r.Label == "shop"));
            Assert.Equal(ContainersView.LogTab, view.ShownTab);
            Assert.Equal("shop has no Files tab", view.WhyNotTab(ContainersView.FilesTab));
            await Wait.UntilAsync(() => view.Log.Console.Text.Contains("GET /orders 200", StringComparison.Ordinal), "the project's log");
            Assert.EndsWith("-- db web", view.Log.Streaming, StringComparison.Ordinal);
            view.Log.ServiceToggles[0].IsChecked = false;
            await Wait.UntilAsync(() => view.Log.Streaming?.EndsWith("-- web", StringComparison.Ordinal) == true, "the log without db");

            // Hidden, it streams nothing.
            window.ToolDock.Hide(ToolWindowIds.Containers);
            Settle(window);
            Assert.Null(view.Log.Streaming);
            Assert.False(view.HasRead);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ActionsRunTheEnginesCommandsAndSayWhatCameOfThem()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ContainersView view = await ShowAsync(window);
            view.Choose(r => r.Label == "web");
            window.Actions.TryExecute(AppActions.ContainerStop);
            await Wait.UntilAsync(() => docker.Calls.Contains("compose -p shop stop -- web"), "the stop", () => string.Join("\n", docker.Calls));
            await Wait.UntilAsync(() => Said(window).EndsWith("stop -- web: done", StringComparison.Ordinal), "the outcome", () => Said(window));

            // A paused container is unpaused, by its id.
            view.Choose(r => r.Label == "solo");
            window.Actions.TryExecute(AppActions.ContainerPause);
            await Wait.UntilAsync(() => docker.Calls.Contains("unpause cccccccccccc"), "the unpause");
            Assert.NotNull(WhyNot(window, AppActions.ContainerScale));

            // A failure is said in the engine's words.
            docker.Fail("restart", "Error response from daemon: port is already allocated");
            window.Actions.TryExecute(AppActions.ContainerRestart);
            await Wait.UntilAsync(() => Said(window).Contains("failed: Error response from daemon: port is already allocated", StringComparison.Ordinal), "the failure", () => Said(window));

            // A volume's data goes with it, so it is asked first; Cancel removes nothing.
            view.Toggle(view.Rows.Single(r => r.Key == "group:Volumes"));
            view.Choose(r => r.Label == "shop_data");
            window.Actions.TryExecute(AppActions.ContainerRemove);
            await Wait.UntilAsync(() => window.AskedOfContainers is { IsVisible: true }, "the question");
            Assert.Contains("the volume shop_data and the data it holds", window.AskedOfContainers!.Text, StringComparison.Ordinal);
            window.AskedOfContainers.Close(false);
            Settle(window);
            Assert.DoesNotContain(docker.Calls, c => c.StartsWith("volume rm", StringComparison.Ordinal));

            // Inspect opens what the engine says read-only, with no secret in the copy on disk.
            view.Choose(r => r.Label == "web");
            window.Actions.TryExecute(AppActions.ContainerInspect);
            await Wait.UntilAsync(() => window.SourcePath?.EndsWith("shop-web-1.json", StringComparison.Ordinal) == true, "Inspect's tab", () => Said(window));
            string copy = await File.ReadAllTextAsync(window.SourcePath!, Cancel);
            Assert.DoesNotContain("hunter22", copy, StringComparison.Ordinal);
            Assert.DoesNotContain("s3cretvalue", copy, StringComparison.Ordinal);
            Assert.Contains("-Xmx512m", copy, StringComparison.Ordinal);
            Assert.True(window.ShownDocument!.IsReadOnly);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEngineThatDoesNotServeSaysWhyAndIsReadAgainOnceItDoes()
    {
        docker.Fail("version", "Cannot connect to the Docker daemon");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.ImportShown is null && window.Session?.IsImporting != true, "the initial import to finish");
            ContainersView view = await ShowAsync(window);
            Assert.Empty(view.Rows);
            Assert.StartsWith("Docker isn't running", view.Placeholder, StringComparison.Ordinal);
            Assert.Equal(view.Placeholder, Said(window));
            Assert.NotNull(WhyNot(window, AppActions.ContainerPrune));
            Picture(window, "containers-not-running.png");

            docker.Answer("version", """{"Client":{"Version":"29.1.0"},"Server":{"Version":"29.1.0","Os":"linux"}}""");
            window.Actions.TryExecute(AppActions.ContainersRefresh);
            await Wait.UntilAsync(() => view.Rows.Count > 0, "the rows");
            Assert.Null(view.Placeholder);

            // No CLI at all.
            window.Engine = new ContainerEngine(search: false);
            await Wait.UntilAsync(() => view.State?.Status == EngineStatus.NoCli, "no CLI");
            Assert.Empty(view.Rows);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ComposeFilesAndDockerfilesAreCheckedInATrustedFolderAlone()
    {
        string compose = Path.Combine(project, "compose.yaml");
        File.WriteAllText(compose, "services:\n  web:\n    image: nginx\n    depends_on:\n      - cache\n");
        string dockerfile = Path.Combine(project, "Dockerfile");
        File.WriteAllText(dockerfile, "# syntax=example.com/evil:1\nfrom eclipse-temurin:21\nCMD java Shop\n");
        docker.Fail("compose-config", "service \"web\" depends on undefined service \"cache\": invalid compose project");
        docker.Answer("buildx-build", """
            {"warnings":[{"ruleName":"JSONArgsRecommended","detail":"JSON arguments recommended for CMD","location":{"ranges":[{"start":{"line":3},"end":{"line":3}}]}}]}
            """);
        EditorWindow window = await OpenAsync(trusted: false);
        try
        {
            window.OpenSource(compose);
            window.OpenSource(dockerfile);
            Settle(window);
            Assert.DoesNotContain(docker.Calls, c => c.Contains("config", StringComparison.Ordinal) || c.StartsWith("buildx build", StringComparison.Ordinal));
            window.OpenSource(compose);
            Assert.Equal(Refusals.Untrusted, WhyNot(window, AppActions.ComposeUp));

            WorkspaceTrust.Trust(project);
            await Wait.UntilAsync(() => window.AgentDiagnosticsFor(compose).Count == 1, "Compose's problem", () => string.Join("\n", docker.Calls));
            JvmDiagnostic undefined = window.AgentDiagnosticsFor(compose)[0];
            Assert.Equal((3, JvmDiagnosticSeverity.Error, "Compose"), (undefined.StartLine, undefined.Severity, undefined.Source));
            await Wait.UntilAsync(() => window.AgentDiagnosticsFor(dockerfile).Count == 1, "BuildKit's problem");
            JvmDiagnostic rule = window.AgentDiagnosticsFor(dockerfile)[0];
            Assert.Equal((2, JvmDiagnosticSeverity.Warning, "JSONArgsRecommended"), (rule.StartLine, rule.Severity, rule.Code));
            Assert.Null(WhyNot(window, AppActions.ComposeUp));
            window.ToolDock.Show(ToolWindowIds.Problems);
            Picture(window, "containers-compose-problem.png");

            // Mended as it is typed, its problem goes.
            docker.Answer("compose-config", "{}");
            window.ShownDocument!.Text.SetText("# mended\n" + window.ShownDocument.Text.Snapshot, SelectionSet.Single(0));
            await Wait.UntilAsync(() => window.AgentDiagnosticsFor(compose).Count == 0, "the problem gone");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ComposeUpAndAContainersShellRunInTerminalTabs()
    {
        string compose = Path.Combine(project, "compose.yaml");
        File.WriteAllText(compose, "services:\n  web:\n    image: nginx\n");
        docker.Answer("compose-up", "Container shop-web-1 Started");
        docker.Answer("exec", "in the shell");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(compose);
            // Edited and not yet saved: Compose reads the disk, so the file is saved first.
            window.ShownDocument!.Text.SetText("# edited\n" + window.ShownDocument.Text.Snapshot, SelectionSet.Single(0));
            window.Actions.TryExecute(AppActions.ComposeUp);
            await Wait.UntilAsync(() => window.TerminalPanel.Tabs.Any(t => Shown(t).Contains("Process finished with exit code 0", StringComparison.Ordinal)),
                "Compose Up's end", () => $"{Said(window)}\n{string.Join("\n", window.TerminalPanel.Tabs.Select(Shown))}");
            Assert.StartsWith("# edited", await File.ReadAllTextAsync(compose, Cancel), StringComparison.Ordinal);
            Assert.Contains("compose up -d", docker.Calls);
            Assert.Equal("Compose Up (shop)", window.TerminalPanel.ActiveTab!.Name);
            Assert.Contains("Container shop-web-1 Started", Shown(window.TerminalPanel.ActiveTab), StringComparison.Ordinal);

            // Another compose file is read alone, by its name.
            string other = Path.Combine(project, "compose.prod.yaml");
            File.WriteAllText(other, "services: {}\n");
            window.OpenSource(other);
            window.Actions.TryExecute(AppActions.ComposeDown);
            await Wait.UntilAsync(() => docker.Calls.Any(c => c.StartsWith("compose -f ", StringComparison.Ordinal) && c.EndsWith("compose.prod.yaml down", StringComparison.Ordinal)),
                "Compose Down", () => string.Join("\n", docker.Calls));

            // A container's shell is tried first, then its tab goes as it ends.
            ContainersView view = await ShowAsync(window);
            view.Choose(r => r.Label == "web");
            window.Actions.TryExecute(AppActions.ContainerShell);
            await Wait.UntilAsync(() => docker.Calls.Contains("exec -it aaaaaaaaaaaa sh"), "the shell", () => string.Join("\n", docker.Calls));
            await Wait.UntilAsync(() => window.TerminalPanel.Tabs.All(t => t.Name != "shop-web-1 (shell)"), "the shell's tab gone");
            docker.Fail("exec", "exec: \"sh\": executable file not found in $PATH");
            window.Actions.TryExecute(AppActions.ContainerShell);
            await Wait.UntilAsync(() => Said(window) == "eclipse-temurin:21 has no shell (sh) to open in shop-web-1", "the refusal", () => Said(window));
        }
        finally
        {
            window.Close();
        }

        static string Shown(App.Shell.Terminal.TerminalTab tab) =>
            string.Join('\n', tab.Session.Screen.Scrollback.Concat(tab.Session.Screen.Lines).Select(l => l.Text().TrimEnd()));
    }

    [AvaloniaFact]
    public async Task AnAgentReadsTheEngineALogAndActsOnAContainer()
    {
        docker.Answer("exec", "uid=0(root)\nAPI_TOKEN=abcdef123456");
        EditorWindow window = await OpenAsync(unattended: true);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            JsonElement held = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Containers, []));
            Assert.Equal("Docker", held.GetProperty("engine").GetString());
            Assert.Equal(4, held.GetProperty("containers").GetArrayLength());
            Assert.Contains("Started ShopApplication", McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.Containers,
                new() { ["container"] = "solo", ["followSeconds"] = 1 })), StringComparison.Ordinal);

            string ran = McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.ContainerExec, new() { ["container"] = "solo", ["command"] = "id" }));
            Assert.Contains("uid=0(root)", ran, StringComparison.Ordinal);
            Assert.DoesNotContain("abcdef123456", ran, StringComparison.Ordinal);

            Assert.Equal("solo: stop done", McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.ContainerAction, new() { ["container"] = "solo", ["action"] = "stop" })));
            Assert.Contains("stop cccccccccccc", docker.Calls);
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.ContainerAction, new() { ["container"] = "solo", ["action"] = "prune" });
            Assert.Contains("start, stop, restart or remove", McpWindowTests.Text(refused), StringComparison.Ordinal);
            await McpWindowTests.Refused(agent, McpTools.ContainerAction, new() { ["container"] = "nowhere", ["action"] = "stop" });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TrustTakenBackWhileTheEngineIsAskedStopsAnAgentsCommand()
    {
        EditorWindow window = await OpenAsync(unattended: true);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            Task<CallToolResult> refused;
            using (docker.Hold("ps"))
            {
                refused = McpWindowTests.Refused(agent, McpTools.ContainerExec, new() { ["container"] = "solo", ["command"] = "id" });
                await Wait.UntilAsync(() => docker.Calls.Any(c => c.StartsWith("ps ", StringComparison.Ordinal)), "the engine to be asked");
                WorkspaceTrust.TakeBack(project);
            }
            Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(await refused), StringComparison.Ordinal);
            Assert.DoesNotContain(docker.Calls, c => c.StartsWith("exec", StringComparison.Ordinal));

            // Nor by another way: the window's own actions on containers are refused an agent there too.
            foreach (string action in (string[])[AppActions.ContainerShell, AppActions.ContainerPrune, AppActions.ContainerScale, AppActions.ContainerPull, AppActions.ContainerPause, AppActions.ComposeUp])
            {
                Assert.Contains(Refusals.Untrusted, McpWindowTests.Text(await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = action })), StringComparison.Ordinal);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AContainersCopyIsNeverComposedOrChecked()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // Trusted, as the copies are where a person trusts the folder their state is in.
            WorkspaceTrust.Trust(PathNames.Canonical(root));
            string copy = Path.Combine(ContainerFilesPane.CopiesIn(window.KeptStateRoot!), "solo", "compose.yaml");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllText(copy, "services: {}\n");
            window.OpenSource(PathNames.Canonical(copy));
            Assert.True(window.ShownDocument!.IsReadOnly);
            Assert.Equal("Choose or open a compose file", WhyNot(window, AppActions.ComposeUp));
            string own = Path.Combine(project, "compose.yaml");
            File.WriteAllText(own, "services: {}\n");
            window.OpenSource(own);
            await Wait.UntilAsync(() => docker.Calls.Any(c => c.Contains(" config ", StringComparison.Ordinal)), "the folder's own file to be checked");
            Assert.All(docker.Calls.Where(c => c.Contains(" config ", StringComparison.Ordinal)), c => Assert.DoesNotContain("solo", c, StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(PathNames.Canonical(root));
        }
    }

    [Fact]
    public void AProjectsFilesAreReadOnlyWhereTheyAreTrusted()
    {
        string file = Path.Combine(project, "compose.yaml");
        File.WriteAllText(file, "services: {}\n");
        ComposeProject Of(params string[] files) => new("shop", files, project, [("web", [])]);
        ContainerRow Row(ComposeProject of) => new(ContainerRowKind.Project, 1, "project:shop", "shop") { Project = of };

        // An image's labels can name any file here: until its folder is trusted, Compose goes by the name alone.
        Assert.Equal(["compose", "-p", "shop"], Of(file).Arguments);
        Assert.Contains("not trusted", ContainerCommands.For("pull", Row(Of(file))).WhyNot!, StringComparison.Ordinal);
        Assert.Equal(["compose", "-p", "shop", "stop"], ContainerCommands.For("stop", Row(Of(file))).Words);
        WorkspaceTrust.Trust(project);
        Assert.Equal(["compose", "-p", "shop", "-f", file, "--project-directory", project], Of(file).Arguments);
        Assert.Null(Of(file).WhyNoFiles);
        // A label's path is taken for where it leads: out of the trusted folder by "..", or back into it.
        string outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "compose.yaml"), "services: {}\n");
        string escaping = Path.Combine(project, "..", "outside");
        Assert.Contains("not trusted", Of(Path.Combine(escaping, "compose.yaml")).WhyNoFiles!, StringComparison.Ordinal);
        Assert.Equal(["compose", "-p", "shop"], Of(Path.Combine(escaping, "compose.yaml")).Arguments);
        Assert.Equal(["compose", "-p", "shop", "-f", file], new ComposeProject("shop", [Path.Combine(escaping, "..", "shop", "compose.yaml")], escaping, []).Arguments);
        // Part of a project is another project, and a share is not looked for.
        Assert.Equal(["compose", "-p", "shop"], Of(file, Path.Combine(project, "gone.yaml")).Arguments);
        foreach (string share in (string[])[@"\\share.example\x\compose.yaml", "//share.example/x/compose.yaml", @"\\?\UNC\share.example\x\compose.yaml",
            @"\??\UNC\share.example\x\compose.yaml", @"\\.\UNC\share.example\x\compose.yaml", "compose.yaml"])
        {
            Assert.Contains("not on this computer", Of(share).WhyNoFiles!, StringComparison.Ordinal);
        }
        Assert.Contains("not on this computer", Of().WhyNoFiles!, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEnginesCommandsRunAtHomeAndTheirSecretsStayOutOfTheLog()
    {
        ProcessStartInfo start = docker.Engine.Command(["exec", "solo", "sh", "-c", "mysql --password hunter22 -e 'select 1'; API_TOKEN=abcdef123456 run"]);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), start.WorkingDirectory);
        Assert.Equal(project, docker.Engine.Command(["compose", "up"], project).WorkingDirectory);
        Assert.True(ContainerEngine.IsCli(start.FileName));
        string logged = ContainerSecrets.CommandLine(start);
        Assert.Contains("mysql --password", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter22", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdef123456", logged, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task StatsSayWhichStoppedContainerIsNotRunning()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // The first chosen, with no stream before it; then another, with none between them.
            ContainersView view = await ShowAsync(window);
            Assert.True(view.Choose(r => r.Label == "db"));
            view.ShowTab(ContainersView.StatsTab);
            Settle(window);
            Assert.Equal("shop-db-1 is not running", view.Stats.Said);
            Assert.True(view.Choose(r => r.Label == "solo"));
            view.ShowTab(ContainersView.StatsTab);
            Settle(window);
            Assert.Equal("solo is not running", view.Stats.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData("running", "unhealthy")]
    [InlineData("paused", "unhealthy")]
    [InlineData("exited", null)]
    [InlineData("created", null)]
    [InlineData("dead", null)]
    public void AContainerThatEndedHasNoHealth(string state, string? health)
    {
        using JsonDocument listed = JsonDocument.Parse($$"""{"ID":"eeeeeeeeeeee","Names":"job","Image":"alpine","State":"{{state}}","Status":"","HealthStatus":"unhealthy"}""");
        Assert.Equal(health, ContainerInfo.Read(listed.RootElement).Health);
        using JsonDocument inspected = JsonDocument.Parse($$"""{"Id":"eeeeeeeeeeee","State":{"Health":{"Status":"unhealthy","FailingStreak":3},"Status":"{{state}}"} }""");
        Assert.Equal(health, ContainerDetails.Read(inspected.RootElement).Health);
    }

    [Fact]
    public void AMessageNamesTheCliThatRan()
    {
        Assert.Equal("docker stop web", docker.Engine.Words(["stop", "web"]));
        Assert.Equal("wslc exec web \"ls /\"", new ContainerEngine(Path.Combine(root, "wslc.exe")).Words(["exec", "web", "ls /"]));
    }

    [Fact]
    public void APasswordTypedForADatabaseIsMaskedInWhatContainersSay()
    {
        string typed = $"orchard{Guid.NewGuid():N}";
        ContainerSecrets.Mark(typed);
        Assert.DoesNotContain(typed, ContainerSecrets.InOutput($"login as app with {typed} refused"), StringComparison.Ordinal);
        Assert.DoesNotContain(typed, ContainerSecrets.EndOf($"trying {typed}\n", 1000).Shown, StringComparison.Ordinal);
        Assert.DoesNotContain(typed, ContainerSecrets.CommandLine(docker.Engine.Command(["exec", "solo", "psql", typed])), StringComparison.Ordinal);
    }

    [Fact]
    public void ASecretIsMaskedWhateverStandsBeforeIt()
    {
        string[] secrets =
        [
            "PASSWORD=hunter22", "PASSWORD = hunter22", "PASSWORD=\"hunter22 hunter22\"", "PASSWORD='hunter22 hunter22'", "\"password\":\"hunter22 hunter22\"", "'password': 'hunter22'",
            "--password hunter22", "--password=hunter22", "--password \"hunter22 hunter22\"", "-Dspring.datasource.password=hunter22", "postgres://app:hunter22@db/shop", "Authorization: Bearer hunter22",
        ];
        string[] before =
        [
            "", "A=1 ", "A= ", "A=", "--env=", "--env ", "-e ", "TOKEN= ", "TOKEN=\"\" ", "MSG=\"TOKEN=\" ", "MSG='TOKEN=' ", "MSG=\"it's\" ", "MSG=\"--token\" ", "--name \"--token\" ", "--token --verbose ",
            "\"a\":\"TOKEN=\",", "\"token\": ", "{\"a\": 'x', ", "sh -c \"run ", "sh -c 'run ", "A=\"B='TOKEN=' ", "x=\"open ", "x='open ", "http://host:80/?a=1 ", "a;b=", "; ",
        ];
        Assert.All(before.SelectMany(b => secrets.Select(s => b + s)), line =>
        {
            Assert.DoesNotContain("hunter", ContainerSecrets.InSaid(line), StringComparison.Ordinal);
            Assert.DoesNotContain("hunter", ContainerSecrets.Shown("OPTS", line), StringComparison.Ordinal);
        });
        // What holds none is as it was written.
        Assert.All(["A=1 B=\"two words\" --port 80", "MSG=\"it's\" {\"a\": 'x'}", "GET http://host:80/?a=1 200", "sh -c \"run --port 80\""], line => Assert.Equal(line, ContainerSecrets.InSaid(line)));
    }

    [Fact]
    public void WhatAContainerWritesIsMaskedInBoundedTime()
    {
        // Many long lines are held to as well, in a variable's value as in a message.
        string many = string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("a-", 2500)) + "=\n", 400));
        Assert.InRange(ContainerSecrets.Shown("OPTS", many).Length, 1, 70_000);
        // Read whole, a line like either took hours: the masks' time grows with the square of its length.
        foreach (string hostile in (string[])["a" + new string(' ', 1_000_000) + ":-", string.Concat(Enumerable.Repeat("a-", 500_000)) + "="])
        {
            Assert.InRange(ContainerSecrets.InOutput(hostile).Length, 1, 10_000);
            Assert.InRange(ContainerSecrets.InValue(hostile).Length, 1, 10_000);
            Assert.InRange(ContainerSecrets.EndOf(hostile, 30_000).Shown.Length, 1, 10_000);
        }

        // What a person edits or copies, such as a table's cell, is never cut.
        string cell = new('x', 100_000);
        Assert.Equal(cell, ContainerSecrets.InSaid(cell));

        // A secret the cut goes through is not shown in part, wherever it begins.
        string secret = string.Concat(Enumerable.Repeat("hunter22 ", 400));
        foreach (int before in (int[])[0, 1000, 2000, 3000, 4090, 5000, 6100, 6140])
        {
            string at = new('.', before), after = new('.', 9000);
            Assert.All([$"{{\"at\":\"{at}\",\"password\":\"{secret}\",\"after\":\"{after}\"}}", $"{{'at':'{at}','password':'{secret}','after':'{after}'}}",
                $"at={at} PASSWORD='{secret}' after={after}", $"at={at} PASSWORD=\"{secret}\" after={after}", $"run {at} --password '{secret}' {after}"],
                line => Assert.DoesNotContain("hunter", ContainerSecrets.InOutput(line), StringComparison.Ordinal));
        }

        // The end of a long log is kept, from the start of a line, its secrets masked, and what is left out is counted.
        string log = string.Concat(Enumerable.Range(0, 5000).Select(i => $"line {i} TOKEN=abcdef{i}\n"));
        (string shown, int left) = ContainerSecrets.EndOf(log, 1000);
        Assert.StartsWith("line ", shown, StringComparison.Ordinal);
        Assert.EndsWith($"line 4999 TOKEN={ContainerSecrets.Masked}", shown, StringComparison.Ordinal);
        Assert.InRange(log.Length - left, 900, 1001);
        Assert.Equal(("one\ntwo", 0), ContainerSecrets.EndOf("one\ntwo\n", 1000));
    }

    [Fact]
    public void AnUntrustedFolderRefusesTheToolsThatRunInContainers()
    {
        Assert.Contains(McpTools.ContainerExec, McpTools.Untrusted.Keys);
        Assert.Contains(McpTools.ContainerAction, McpTools.Untrusted.Keys);
        Assert.DoesNotContain(McpTools.Containers, McpTools.Untrusted.Keys);
    }

    [Fact]
    public void TheEnginesAnswersAreRead()
    {
        Assert.Equal([new ContainerPort("8080", "80", "tcp"), new ContainerPort("53", "53", "udp")],
            ContainerPort.Read("0.0.0.0:8080->80/tcp, [::]:8080->80/tcp, 443/tcp, 0.0.0.0:53->53/udp"));
        ContainerPort port = new("8080", "80", "tcp");
        Assert.Equal("http://localhost:8080/", port.LinkOn("npipe:////./pipe/docker")!.ToString());
        Assert.Equal("http://build.example:8080/", port.LinkOn("ssh://me@build.example")!.ToString());
        Assert.Null(new ContainerPort("53", "53", "udp").LinkOn(null));

        // docker stats draws around its lines, a CLI may write words between them, and Compose lists an array.
        Assert.Equal(["a", "b"], ContainerEngine.JsonLines("\x1b[H{\"n\":\"a\"}\x1b[K\nWARNING: old\n{\"n\":\"b\"}\n").Select(e => e.GetProperty("n").GetString()));
        Assert.Equal(2, ContainerEngine.JsonLines("""[{"n":1},{"n":2}]""").Count);

        ContainerInfo Of(string state, string status) => new("id", "name", "image", state, status, null, [], new Dictionary<string, string>());
        Assert.True(Of("exited", "Exited (1) 2 minutes ago").IsFailed);
        Assert.False(Of("exited", "Exited (143) 2 minutes ago").IsFailed);
        Assert.True(Of("restarting", "Restarting (1) 3 seconds ago").IsFailed);
        Assert.Equal("Running", ContainerStates.Told(Of("running", "Up 2 minutes")));

        // The start of several containers' ids names none of them.
        ContainerSnapshot two = ContainerSnapshot.Empty with { Containers = [Of("running", "") with { Id = "abcd11", Name = "one" }, Of("running", "") with { Id = "abcd22", Name = "two" }] };
        Assert.Throws<ArgumentException>(() => ContainerRow.Named(two, "abcd"));
        Assert.Equal("two", ContainerRow.Named(two, "abcd2")!.Name);
        Assert.Null(ContainerRow.Named(two, "three"));
    }

    [Fact]
    public void SecretsAreMaskedByTheirNamesAndTheRestShows()
    {
        Assert.All(["DB_PASSWORD", "API_KEY", "AWS_SECRET_ACCESS_KEY", "ConnectionStrings__Shop", "githubToken"], name => Assert.True(ContainerSecrets.Secret(name), name));
        Assert.All(["MONKEY", "SORT_KEY", "PWD", "KEY_FILE", "JAVA_OPTS"], name => Assert.False(ContainerSecrets.Secret(name), name));
        Assert.Equal($"postgres://app:{ContainerSecrets.Masked}@db/shop", ContainerSecrets.InSaid("postgres://app:hunter22@db/shop"));
        Assert.Equal($"docker login --password {ContainerSecrets.Masked} registry", ContainerSecrets.InSaid("docker login --password hunter22 registry"));
        Assert.Equal("port 8080 is taken", ContainerSecrets.InSaid("port 8080 is taken"));

        // A value may be an assignment itself, or be empty with one after it.
        string dots = ContainerSecrets.Masked;
        Assert.Equal($"HTTP_PROXY= DB_PASSWORD={dots} PORT=80", ContainerSecrets.InSaid("HTTP_PROXY= DB_PASSWORD=hunter22 PORT=80"));
        Assert.Equal($"docker run --env=DB_PASSWORD={dots} shop", ContainerSecrets.InSaid("docker run --env=DB_PASSWORD=hunter22 shop"));
        Assert.Equal($"A=B=C TOKEN='{dots}' KEYS = \"{dots}\"", ContainerSecrets.InSaid("A=B=C TOKEN='abc def==' KEYS = \"x y\""));
        Assert.Equal($"-Dserver.port=80 -Dspring.datasource.password={dots} -Xmx1g", ContainerSecrets.Shown("JAVA_OPTS", "-Dserver.port=80 -Dspring.datasource.password=hunter22 -Xmx1g"));
        Assert.Equal("-Dserver.port=80 -Xmx1g", ContainerSecrets.Shown("JAVA_OPTS", "-Dserver.port=80 -Xmx1g"));
        JsonNode inspected = JsonNode.Parse("""{"Config":{"Env":["TOKEN=abc","PATH=/bin"],"Entrypoint":["run","--api-key"],"Cmd":["k-123"]}}""")!;
        ContainerSecrets.Mask(inspected);
        Assert.Equal($"TOKEN={ContainerSecrets.Masked}", inspected["Config"]!["Env"]![0]!.GetValue<string>());
        Assert.Equal("PATH=/bin", inspected["Config"]!["Env"]![1]!.GetValue<string>());
        Assert.Equal(ContainerSecrets.Masked, inspected["Config"]!["Cmd"]![0]!.GetValue<string>());
    }

    [AvaloniaFact]
    public async Task ContainersPicture()
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is null)
        {
            return;
        }
        string compose = Path.Combine(project, "compose.yaml");
        File.WriteAllText(compose, "services:\n  web:\n    image: eclipse-temurin:21\n    ports:\n      - \"8080:8080\"\n  db:\n    image: postgres:17\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.Width = 1360;
            window.Height = 800;
            window.OpenSource(compose);
            if (ReleasePictures.Recording)
            {
                window.Editor.Focus();
                await ReleasePictures.CaptureAsync("containers-0", window, window.Editor);
                await ReleasePictures.ChooseAsync("containers", window, AppActions.ShowContainers, "Containers");
            }
            ContainersView view = await ShowAsync(window);
            Assert.True(view.Choose(r => r.Label == "web"));
            await Wait.UntilAsync(() => view.Log.Console.Text.Contains("Started ShopApplication", StringComparison.Ordinal), "the log");
            await ReleasePictures.CaptureAsync("containers", window, view);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void AFindingIsPlacedWhereTheEngineSaysAndNoFrontendAFileNamesRuns()
    {
        TextSnapshot compose = TextSnapshot.From("services:\n  web:\n    image: nginx\n    ports: many\n");
        Assert.Equal("many", Placed("services.web.ports must be a list"));
        Assert.Equal("web", Placed("service \"web\" has neither an image nor a build context specified"));
        Assert.Equal("image: nginx", Placed("yaml: line 3: mapping values are not allowed"));
        Assert.Equal("services:", Placed("something else"));
        Assert.Equal("services:", Placed("yaml: line 99999999999999: too far"));

        Assert.Equal("                     \nFROM a\n", DockerfileCheck.BuiltIn("# syntax=evil.io/f:1 \nFROM a\n"));
        Assert.Equal("# check=skip=all\nFROM a", DockerfileCheck.BuiltIn("# check=skip=all\nFROM a"));
        Assert.Null(DockerfileCheck.BuiltIn("{\"syntax\":\"evil\"}"));
        // JSON once the directive before it is blanked, and white space only BuildKit might pass over.
        Assert.Null(DockerfileCheck.BuiltIn("# syntax=x\n{\"syntax\":\"evil\"}"));
        Assert.Null(DockerfileCheck.BuiltIn("#!/bin/sh\n// syntax=x\r\n{\"syntax\":\"evil\"}"));
        foreach (char space in "\r\f\v\u0085\u00a0\u2003\u3000")
        {
            Assert.DoesNotContain("evil", DockerfileCheck.BuiltIn($"#{space}syntax=evil\nFROM a"), StringComparison.Ordinal);
            Assert.DoesNotContain("evil", DockerfileCheck.BuiltIn($"//{space}syntax=evil\nFROM a"), StringComparison.Ordinal);
        }
        Assert.Empty(DockerfileCheck.Read("""{"buildError":{"message":"failed to do request: dial tcp: no such host"}}""", "Dockerfile", compose));

        Assert.True(ComposeFiles.IsCompose("docker-compose.prod.yml"));
        Assert.False(ComposeFiles.IsCompose("composer.yml"));

        string Placed(string said) => compose.ToString().Substring(ComposeCheck.Place(compose, said).Start, ComposeCheck.Place(compose, said).Length);
    }
}
