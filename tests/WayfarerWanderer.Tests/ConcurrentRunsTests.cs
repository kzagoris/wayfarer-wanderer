using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Several programs at once, on real JVMs: each with its own console, input, Stop and exit code, each debugged by itself, and none left behind.</summary>
[Trait("Category", "JVM")]
[Collection(JvmTrustCollection.Name)]
public sealed partial class ConcurrentRunsTests
{
    /// <summary>Says its process id, and each line it is given; ends at "end", with that code.</summary>
    private const string Program = """
        package com.example.console;

        public class App {
            public static void main(String[] args) throws Exception {
                boolean stubborn = args.length > 0;
                if (stubborn) {
                    Runtime.getRuntime().addShutdownHook(new Thread(() -> {
                        System.out.println("HOOK RAN");
                        while (true) {
                            try { Thread.sleep(50); } catch (InterruptedException e) { }
                        }
                    }));
                }
                System.out.println("READY " + ProcessHandle.current().pid() + ".");
                java.util.Scanner lines = new java.util.Scanner(System.in);
                while (lines.hasNextLine()) {
                    String line = lines.nextLine();
                    int length = line.length();
                    System.out.println("GOT <" + line + "> " + length);
                    if (line.equals("end")) {
                        System.exit(3);
                    }
                }
            }
        }
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task ACopyRunsBesideTheFirstWithAConsoleInputAndStopOfItsOwn()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            Assert.Equal("Nothing is running: use Run", Why(window, AppActions.RunAnotherCopy));
            Assert.Equal("Nothing is running: use Debug", Why(window, AppActions.DebugAnotherCopy));
            Assert.NotNull(Why(window, AppActions.StopAll));
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            Process first = await StartedAsync(window, session.MainRun);
            Assert.False(window.RunTool.Pages.Tabs.IsVisible);
            Assert.False(window.Actions.TryExecute(EditorActions.Run));
            int built = window.BuildTool.Output.Count;

            ProgramRun copy = await CopyAsync(window, AppActions.RunAnotherCopy);
            Process second = await StartedAsync(window, copy);
            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(["App", "App #2"], window.RunTool.Pages.Names);
            Assert.True(window.RunTool.Pages.Tabs.IsVisible);
            Assert.Equal(built, window.BuildTool.Output.Count);
            Assert.Same(copy.Page, window.RunTool.Pages.Shown);
            Assert.Equal("Stop 'App #2'", window.Actions[EditorActions.Stop].TitleNow!());

            // What is typed reaches the one it is typed into.
            window.ConsoleOf(copy).WriteInput("two\r");
            await Until(window, () => Text(window, copy).Contains("GOT <two> 3", StringComparison.Ordinal), "the copy to answer");
            Assert.DoesNotContain("two", Text(window, session.MainRun), StringComparison.Ordinal);

            // Rerun starts the copy again in its own tab, and the first runs on.
            Assert.True(window.Actions.TryExecute(EditorActions.Rerun));
            await Until(window, () => second.HasExited && copy.HasStarted && Text(window, copy).Contains("READY", StringComparison.Ordinal), "the copy to run again");
            Process again = await StartedAsync(window, copy, second);
            Assert.False(first.HasExited);
            Assert.Equal(["App", "App #2"], window.RunTool.Pages.Names);

            // Stop ends the current one alone. By its tab the first is the current one again.
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await Until(window, () => !copy.IsActive, "the copy to end");
            await GoneAsync(again);
            Assert.True(session.IsRunning);
            Assert.False(first.HasExited);
            Assert.Equal(RunState.Stopped, copy.State);
            Assert.NotEqual(ProgramStop.Stopping, window.StatusText);
            // The next Stop is not of the other window's or tab's program unseen.
            Assert.Equal("'App #2' has ended: choose the tab of 'App' to stop that, or use Stop All", Why(window, EditorActions.Stop));
            Assert.Contains("READY", Text(window, copy), StringComparison.Ordinal);

            // One that ends by itself has its exit code; an ended copy gives its tab up to the next.
            ProgramRun third = await CopyAsync(window, AppActions.RunAnotherCopy);
            Assert.Equal(["App", "App #2"], window.RunTool.Pages.Names);
            Assert.NotSame(copy, third);
            Process one = await StartedAsync(window, third, again);
            window.ConsoleOf(third).WriteInput("end\r");
            await Until(window, () => !third.IsActive, "the third to end");
            Assert.Equal((3, RunState.Failed, "ended with exit code 3"), (third.ExitCode, third.State, third.Said));
            Assert.Null(session.MainRun.ExitCode);

            session.Select(session.MainRun);
            Assert.Same(window.RunTool.Pages.Main, window.RunTool.Pages.Shown);

            // The first run again beside a copy is not compiled under it.
            ProgramRun beside = await CopyAsync(window, AppActions.RunAnotherCopy);
            Process other = await StartedAsync(window, beside, one);
            session.Select(session.MainRun);
            built = window.BuildTool.Output.Count;
            Assert.True(window.Actions.TryExecute(EditorActions.Rerun));
            await Until(window, () => first.HasExited && session.MainRun.HasStarted && Text(window, session.MainRun).Contains("READY", StringComparison.Ordinal), "the first to run again");
            first = await StartedAsync(window, session.MainRun, first);
            Assert.Equal(built, window.BuildTool.Output.Count);
            Assert.False(other.HasExited);
            await session.CloseCopyAsync(beside);
            session.Select(session.MainRun);
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await Until(window, () => !session.IsRunning, "the first to end");
            await GoneAsync(first);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StopAllAsksEveryProgramAndEndsThemAtTheSecond()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            session.StopLimit = TimeSpan.FromMinutes(5);
            IdeErrors.Observe(session.RunAsync(module.Launch("stubborn"), Cancel));
            Process first = await StartedAsync(window, session.MainRun);
            IdeErrors.Observe(session.RunAnotherCopyAsync(module.Launch("stubborn")));
            ProgramRun second = session.CurrentRun;
            Process its = await StartedAsync(window, second);
            Task debugging = session.DebugAnotherCopyAsync(module.Launch());
            DebugRun third = session.SelectedDebug;
            Process debugged = await StartedAsync(window, third);
            Assert.True(third.IsBeside);

            Assert.True(window.Actions.TryExecute(AppActions.StopAll));
            await Until(window, () => !third.IsActive && Text(window, session.MainRun).Contains("HOOK RAN", StringComparison.Ordinal)
                && Text(window, second).Contains("HOOK RAN", StringComparison.Ordinal), "all to be asked");
            await debugging;
            await GoneAsync(debugged);
            Assert.False(first.HasExited);
            Assert.False(its.HasExited);
            Assert.True(window.Actions.TryExecute(AppActions.StopAll));
            await Until(window, () => !session.IsRunning, "all to be ended");
            await GoneAsync(first);
            await GoneAsync(its);
            Assert.False(window.Actions.TryExecute(AppActions.StopAll));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingAsACopyStartsLeavesNothingRunning(bool debug)
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        ProjectSession session = window.Session!;
        IdeErrors.Observe(session.RunAsync(module.Launch(), Cancel));
        Process first = await StartedAsync(window, session.MainRun);
        Task copy = debug ? session.DebugAnotherCopyAsync(module.Launch()) : session.RunAnotherCopyAsync(module.Launch());
        ProgramRun run = session.CurrentRun;
        Assert.False(run.HasStarted);
        Assert.Contains("is still starting", Why(window, AppActions.RunAnotherCopy), StringComparison.Ordinal);
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1) * TestRun.TimeScale, Cancel);
        Assert.False(session.IsRunning);
        await GoneAsync(first);
        Assert.True(copy.IsCompleted);
        Assert.Throws<ObjectDisposedException>(() => { _ = session.RunAnotherCopyAsync(module.Launch()); });
        window.Close();
    }

    [AvaloniaFact]
    public async Task TwoProgramsAreDebuggedEachByItself()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            window.OpenSource(module.Source);
            int line = File.ReadAllLines(module.Source).ToList().FindIndex(text => text.Contains("GOT <", StringComparison.Ordinal));
            LineBreakpoint point = new(module.Source, line);
            session.Breakpoints.Add(point);
            Assert.True(window.Actions.TryExecute(EditorActions.Debug));
            DebugRun first = session.MainDebug;
            Process one = await StartedAsync(window, first);
            DebugRun second = (DebugRun)await CopyAsync(window, AppActions.DebugAnotherCopy);
            Assert.NotSame(first, second);
            Process two = await StartedAsync(window, second);
            Assert.Equal(["App", "App #2"], window.DebugPages.Names);
            await Until(window, () => point.BindingIn(first) is { Verified: true } && point.BindingIn(second) is { Verified: true }, "both to have the breakpoint");

            // Each stops by itself, with values of its own. The one looked at stays so while it is paused.
            window.ConsoleOf(second).WriteInput("second\r");
            await Until(window, () => second.IsPaused, "the second to stop");
            Assert.Same(second, session.SelectedDebug);
            window.ConsoleOf(first).WriteInput("1st\r");
            await Until(window, () => first.IsPaused, "the first to stop");
            Assert.Same(second, session.SelectedDebug);
            Assert.Equal("6", (await session.EvaluateAsync("length", session.LastPause!.Frames[0].Id)).Value);
            Assert.Equal("paused", first.Said);
            session.Select(first);
            Assert.Same(window.DebugPages.Main, window.DebugTool);
            Assert.Equal("3", (await session.EvaluateAsync("length", session.LastPause!.Frames[0].Id)).Value);

            // A step is the shown one's.
            int stops = second.StopCount;
            Assert.True(window.Actions.TryExecute(EditorActions.StepOver));
            await Until(window, () => first.IsPaused && first.StopCount == 2, "the first to step");
            Assert.Equal((stops, true), (second.StopCount, second.IsPaused));
            Assert.Contains("GOT <1st>", Text(window, first), StringComparison.Ordinal);
            Assert.DoesNotContain("GOT", Text(window, second), StringComparison.Ordinal);

            // Run to Cursor's point is the shown one's too.
            Assert.Null(await window.RunToCursorAsync(module.Source, line - 2, force: false));
            window.ConsoleOf(first).WriteInput("2nd\r");
            await Until(window, () => first.IsPaused, "the first to reach the caret");
            Assert.Equal(line - 1, session.LastPause!.Frames[0].Line);
            Assert.Same(point, Assert.Single(session.Breakpoints.All));

            // The point taken away, neither stops there again; and one that ends leaves the other as it is.
            session.Breakpoints.Remove(point);
            await session.SendingBreakpoints;
            await session.ResumeAsync(debug => debug.ContinueAsync());
            window.ConsoleOf(first).WriteInput("end\r");
            await Until(window, () => !first.IsActive, "the first to end");
            await GoneAsync(one);
            Assert.Equal(3, first.ExitCode);
            Assert.True(second.IsPaused);
            Assert.False(two.HasExited);
            session.Select(second);
            Assert.True(session.IsPaused);
            await session.ResumeAsync(debug => debug.ContinueAsync());
            await Until(window, () => Text(window, second).Contains("GOT <second> 6", StringComparison.Ordinal), "the second to run on");

            // The × of its tab ends it at once, and takes the tab.
            await session.CloseCopyAsync(second);
            await GoneAsync(two);
            Assert.Equal(["App"], window.DebugPages.Names);
            Assert.False(session.IsRunning);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>A copy runs the classes there are, whatever was edited since; and what one program was asked for is never shown of the other.</summary>
    [AvaloniaFact]
    public async Task WhatWasAskedOfOneProgramIsNotShownOfAnother()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            // One that has run and ended has its name still, and gives it up to the one that runs.
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await StartedAsync(window, session.MainRun);
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await Until(window, () => !session.IsRunning, "the program to end");

            window.OpenSource(module.Source);
            int line = File.ReadAllLines(module.Source).ToList().FindIndex(text => text.Contains("GOT <", StringComparison.Ordinal));
            LineBreakpoint point = new(module.Source, line);
            session.Breakpoints.Add(point);
            Assert.True(window.Actions.TryExecute(EditorActions.Debug));
            DebugRun first = session.MainDebug;
            await StartedAsync(window, first);
            Assert.Equal(("App", "App"), (session.MainRun.Name, first.Name));
            Assert.Same(first, window.ProgramCalled("app"));
            int buttons = ActionButtons.CountOf(window.Actions.Registry);

            window.Editor.Document.Edit([new TextEdit(0, 0, "// typed\n")], window.Editor.Selections, window.Editor.Selections);
            Assert.Equal(line + 1, point.Line);
            DebugRun second = (DebugRun)await CopyAsync(window, AppActions.DebugAnotherCopy);
            await StartedAsync(window, second);
            Assert.Equal((line, line), (point.CompiledIn(first), point.CompiledIn(second)));
            foreach (DebugRun run in new[] { second, first })
            {
                window.ConsoleOf(run).WriteInput("same\r");
                await Until(window, () => run.IsPaused, $"{run.Name} to stop");
                Assert.Equal(line + 1, run.LastPause!.Frames[0].Line);
            }

            // Both stand at the same line with the same values. The first is asked, and the second chosen before it answers.
            session.Select(first);
            await Until(window, () => first.Window.SelectedFrame is not null && second.Window.SelectedFrame is not null, "the frames");
            window.Editor.GoTo(new TextPosition(line + 1, window.Editor.Document.Snapshot.GetLineText(line + 1).IndexOf("length", StringComparison.Ordinal) + 2));
            Assert.True(window.Actions.TryExecute(AppActions.QuickEvaluate));
            session.Select(second);
            // The first answers in turn: by then it has answered what was asked before.
            await first.Debugger!.EvaluateAsync("length", first.LastPause!.Frames[0].Id);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(window.ValueCard.IsOpen);

            session.Select(first);
            Assert.True(window.Actions.TryExecute(AppActions.SmartStepInto));
            session.Select(second);
            await first.Debugger!.StepInTargetsAsync(first.LastPause!.Frames[0].Id);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Null(window.SmartStepIntoShown);
            Assert.True(first.IsPaused && second.IsPaused);

            // A page that goes leaves none of its buttons behind.
            Assert.True(ActionButtons.CountOf(window.Actions.Registry) > buttons);
            await session.CloseCopyAsync(second);
            Assert.Equal(buttons, ActionButtons.CountOf(window.Actions.Registry));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task LostTrustEndsEveryCopyAndRefusesAnother()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            IdeErrors.Observe(session.RunAsync(module.Launch(), Cancel));
            Process first = await StartedAsync(window, session.MainRun);
            IdeErrors.Observe(session.RunAnotherCopyAsync(module.Launch()));
            Process second = await StartedAsync(window, session.CurrentRun);
            WorkspaceTrust.TakeBack(module.Snapshot.Root);
            await Until(window, () => !session.IsRunning, "everything to be ended");
            await GoneAsync(first);
            await GoneAsync(second);
            Assert.Throws<UntrustedFolderException>(() => { _ = session.RunAnotherCopyAsync(module.Launch()); });
            Assert.Throws<UntrustedFolderException>(() => { _ = session.DebugAnotherCopyAsync(module.Launch()); });
            Assert.NotNull(Why(window, AppActions.RunAnotherCopy));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task WhatCannotHaveASecondCopySaysWhy()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            JvmLaunchConfiguration launch = module.Launch();
            IdeErrors.Observe(session.RunAsync(launch, Cancel));
            Assert.Contains("'App' is still starting", session.WhyNotAnotherCopy(launch, debug: false), StringComparison.Ordinal);
            await StartedAsync(window, session.MainRun);
            Assert.Null(session.WhyNotAnotherCopy(launch, debug: false));
            // An IntelliJ project's programs are started directly, whatever task the configuration names, as a new project's does.
            Assert.Null(session.WhyNotAnotherCopy(launch with { BuildTask = "classes" }, debug: false));
            JvmLaunchConfiguration task = launch with { BuildTask = "bootRun" };
            Assert.False(ProjectSession.RunsByTask(task, JvmBuildSystem.Idea));
            Assert.False(ProjectSession.RunsByTask(launch, JvmBuildSystem.Gradle));
            Assert.All([JvmBuildSystem.Gradle, JvmBuildSystem.Maven], system => Assert.True(ProjectSession.RunsByTask(task, system)));
            JvmLaunchConfiguration listens = launch with { VmOptions = ["-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=5005"] };
            Assert.Contains("debug port of its own", session.WhyNotAnotherCopy(listens, debug: false), StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => { _ = session.RunAnotherCopyAsync(listens); });
            // A build would write the classes the copies run on.
            IdeErrors.Observe(session.RunAnotherCopyAsync(launch));
            await StartedAsync(window, session.CurrentRun);
            await session.StopRunAsync(session.MainRun);
            await Until(window, () => !session.IsMainRunning, "the first to end");
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.BuildAsync(".", cancellationToken: Cancel));
            Assert.True(session.IsRunning);

            foreach (string action in new[] { AppActions.RunAnotherCopy, AppActions.DebugAnotherCopy, AppActions.StopAll })
            {
                Assert.Contains(window.Actions.Find(window.Actions[action].Title), found => found.Id == action);
                Assert.Contains(MainMenuPlaces.Of(action), place => place.Path == "Run");
            }
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentStartsNamesAndStopsCopies()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            async Task<string> Call(string tool, Dictionary<string, object?> given)
            {
                CallToolResult result = await agent.CallToolAsync(tool, given, cancellationToken: Cancel);
                Assert.False(result.IsError == true, McpWindowTests.Text(result));
                return McpWindowTests.Text(result);
            }
            await Call(McpTools.Run, new() { ["waitSeconds"] = 0 });
            await StartedAsync(window, session.MainRun);
            Assert.Contains("App #2", await Call(McpTools.Run, new() { ["waitSeconds"] = 0, ["anotherCopy"] = true }), StringComparison.Ordinal);
            await StartedAsync(window, session.CurrentRun);
            window.ConsoleOf(session.CurrentRun).WriteInput("told\r");
            await Until(window, () => Text(window, session.CurrentRun).Contains("GOT <told>", StringComparison.Ordinal), "the copy to answer");
            Assert.Contains("GOT <told>", await Call(McpTools.Output, new() { ["of"] = "App #2" }), StringComparison.Ordinal);
            Assert.DoesNotContain("GOT <told>", await Call(McpTools.Output, new() { ["of"] = "App" }), StringComparison.Ordinal);
            await Call(McpTools.DebugStart, new() { ["waitSeconds"] = 1, ["anotherCopy"] = true });
            await StartedAsync(window, session.SelectedDebug);
            await Call(McpTools.DebugStart, new() { ["waitSeconds"] = 1, ["anotherCopy"] = true });
            await StartedAsync(window, session.SelectedDebug);
            Assert.Equal(["App #3", "App #4"], session.DebugSessions.Select(run => run.Name));
            // Nothing was debugged in the first page: it has no tab beside the copies'.
            Assert.False(window.DebugPages.Tabs[window.DebugPages.Main].IsVisible);
            string state = await Call(McpTools.DebugState, new() { ["session"] = "App #3" });
            Assert.Contains("App #4: running", state, StringComparison.Ordinal);
            Assert.Contains("App #3", state, StringComparison.Ordinal);
            Assert.Contains("shut down as asked", await Call(McpTools.Stop, new() { ["program"] = "App #2" }), StringComparison.Ordinal);
            Assert.Equal(3, session.ActiveRuns.Count);
            string all = await Call(McpTools.Stop, []);
            Assert.Contains("App #4: Stopped", all, StringComparison.Ordinal);
            Assert.False(session.IsRunning);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [Fact]
    public void ABreakpointStandsAsEachProgramHasIt()
    {
        Breakpoints model = new();
        LineBreakpoint point = new(Path.GetFullPath("App.java"), 4);
        model.Add(point);
        object first = new(), second = new();
        Assert.Equal(5, Assert.Single(model.ForDebugger(first)).Line);
        model.Report(first, new JvmBinding(point.Key, true, 6));
        Assert.Equal(5, Assert.Single(model.ForDebugger(second, first)).Line);
        model.Report(second, new JvmBinding(point.Key, false, 0, "Pending class load"));
        // Bound in one is bound; the one that has it not takes nothing away.
        Assert.Equal((true, 5), (point.Binding!.Verified, point.Shown));
        model.Report(first, null);
        Assert.Equal((false, 4), (point.Binding!.Verified, point.Shown));
        model.Report(second, null);
        Assert.Null(point.Binding);
        // Run to Cursor's is for one program alone.
        model.Add(new LineBreakpoint(Path.GetFullPath("App.java"), 8) { Temporary = true, Only = first });
        Assert.Equal(2, model.ForDebugger(first).Length);
        Assert.Single(model.ForDebugger(second));
    }

    private static string? Why(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context());

    private static string Text(EditorWindow window, ProgramRun run) => window.ConsoleOf(run).Text;

    /// <summary>The copy that an action starts, once it has its tab.</summary>
    private static async Task<ProgramRun> CopyAsync(EditorWindow window, string action)
    {
        ProjectSession session = window.Session!;
        ProgramRun[] before = [.. session.Runs];
        Assert.True(window.Actions.TryExecute(action));
        await Until(window, () => session.Runs.Except(before).Any(), "a copy to be started");
        return session.Runs.Except(before).Single();
    }

    /// <summary>The process of a program, once it says that it runs: another than <paramref name="before"/>, whose words its page may still show.</summary>
    private static async Task<Process> StartedAsync(EditorWindow window, ProgramRun run, Process? before = null)
    {
        int id = 0;
        await Until(window, () => run.HasStarted && Ready().Match(Text(window, run)) is { Success: true } said
            && (id = int.Parse(said.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) != before?.Id, $"{run.Name} to run");
        return Process.GetProcessById(id);
    }

    /// <summary>The process is gone: killed, it takes the system a moment more than its console to say so.</summary>
    private static Task GoneAsync(Process process) => Wait.UntilAsync(() => process.HasExited, $"process {process.Id} to be gone", limit: TimeSpan.FromSeconds(10), cancel: Cancel);

    [GeneratedRegex(@"READY (\d+)\.")]
    private static partial Regex Ready();

    private static async Task<EditorWindow> OpenAsync(JvmConsoleDebugTests.Module module)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.AgentsUnattended = true;
        window.Show();
        // The starter's saved configuration names the program 'Run' where the JDK is older than 25, as its class is then the one these tests run.
        Directory.Delete(Path.Combine(module.Snapshot.Root, ".wayfarer", "launches"), recursive: true);
        await window.OpenWorkspaceAsync(module.Snapshot.Root, Cancel);
        return window;
    }

    private static async Task CloseAsync(EditorWindow window)
    {
        if (window.Session is { } session) await session.CancelAsync();
        window.Close();
    }

    private static Task Until(EditorWindow window, Func<bool> done, string what) => Wait.UntilAsync(done, what,
        () => $"\nBuild:\n{string.Join("\n", window.BuildTool.Output)}\n" + string.Join("\n", window.Session?.Runs.Select(run => $"{run.Name} ({run.Said}):\n{Text(window, run)}") ?? []),
        TimeSpan.FromMinutes(1), cancel: Cancel);
}
