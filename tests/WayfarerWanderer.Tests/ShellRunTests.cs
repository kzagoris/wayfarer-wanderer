using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Controls;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Shell command configurations, and what a configuration runs before and after itself, on real shells: each in its tab with its own end, in order,
/// and none left behind by Stop, another folder or a closed window.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ShellRunTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer shell ö ");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public ShellRunTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The scripts here are written for sh");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "notes\n");
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        TestFolders.Delete(root);
    }

    private static ShellRunConfiguration Typed(string name, string commands) => new() { Name = name, TypedInPlace = true, Commands = commands, Shell = "sh" };

    /// <summary>A command that notes that it ran.</summary>
    private static ShellRunConfiguration Noting(string name, string then = "") => Typed(name, $"echo {name} >> ran.txt\n{then}");

    /// <summary>A command that says its process id and that of a child of its own, and runs until it is stopped.</summary>
    private static ShellRunConfiguration Lasting(string name) => Typed(name, "sleep 600 &\necho \"PIDS $$ $!.\"\nwait");

    private string[] Ran => File.Exists(Path.Combine(root, "ran.txt")) ? File.ReadAllLines(Path.Combine(root, "ran.txt")) : [];

    private async Task<EditorWindow> OpenAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.Width, window.Height, window.AgentsUnattended) = (1200, 800, true);
        window.Show();
        await window.OpenWorkspaceAsync(folder ?? root, Cancel);
        return window;
    }

    private static async Task CloseAsync(EditorWindow window)
    {
        if (window.Session is { } session) await session.CancelAsync();
        window.Close();
    }

    private static Task Until(EditorWindow window, Func<bool> done, string what) => Wait.UntilAsync(done, what,
        () => $"{window.StatusText}; {string.Join(" | ", window.Session?.Runs.Select(run => $"{run.Name}: {run.State} {run.Waits} {run.Error} {Said(window, run)}") ?? [])}", TimeSpan.FromSeconds(30), cancel: Cancel);

    private static string Said(EditorWindow window, ProgramRun run) => window.ConsoleOf(run).Text;

    private static string? Why(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context());

    private static ProgramRun Tab(EditorWindow window, string name) => window.Session!.Runs.Single(run => run.Name == name);

    /// <summary>Keeps configurations, the first with the steps given by name, and chooses it.</summary>
    private static void Keep(EditorWindow window, ShellRunConfiguration[] shells, string[]? before = null, string[]? after = null)
    {
        ProjectSession session = window.Session!;
        foreach (ShellRunConfiguration shell in shells) session.KeptRuns.Save(shell);
        Steps(window, shells[0], before ?? [], after ?? []);
        session.GradleRuns.Select(shells[0].Id);
    }

    private static void Steps(EditorWindow window, ShellRunConfiguration of, string[] before, string[] after)
    {
        ProjectSession session = window.Session!;
        RunStepRef Ref(string name) => session.TargetOf(session.KeptRuns.Shells.Single(shell => shell.Name == name)).Ref;
        session.KeptRuns.SaveSteps(session.TargetOf(of).Key, new() { Before = [.. before.Select(Ref)], After = [.. after.Select(Ref)] });
    }

    private static async Task<(Process Shell, Process Child)> PidsAsync(EditorWindow window, string name)
    {
        string[] said = [];
        await Until(window, () => window.Session!.Runs.FirstOrDefault(run => run.Name == name) is { HasStarted: true } run && Said(window, run) is var text
            && text.IndexOf("PIDS ", StringComparison.Ordinal) is >= 0 and var at && text.IndexOf('.', at) is > 0 and var end && (said = text[(at + 5)..end].Split(' ')).Length == 2, $"{name} to run");
        return (Process.GetProcessById(int.Parse(said[0], CultureInfo.InvariantCulture)), Process.GetProcessById(int.Parse(said[1], CultureInfo.InvariantCulture)));
    }

    private static async Task GoneAsync((Process Shell, Process Child) pids)
    {
        foreach (Process process in new[] { pids.Shell, pids.Child })
        {
            await Wait.UntilAsync(() => process.HasExited, $"process {process.Id} to be gone", limit: TimeSpan.FromSeconds(10), cancel: Cancel);
            process.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task AScriptFileRunsWithItsArgumentsFolderVariablesAndExitCode()
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "a b ö")).FullName;
        File.WriteAllText(Path.Combine(folder, "it's.sh"), "#!/bin/sh\nfor each in \"$@\"; do echo \"[$each]\"; done\necho \"$GREETING in $(basename \"$PWD\")\"\nexit 4\n");
        EditorWindow window = await OpenAsync();
        try
        {
            ShellRunConfiguration shell = new()
            {
                Name = "Script", ScriptFile = "a b ö/it's.sh", Arguments = "one \"two words\" \"$HOME;ls\"", WorkingDirectory = "a b ö",
                Environment = new Dictionary<string, string> { ["GREETING"] = "héllo; `x`" },
            };
            Keep(window, [shell]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run), Why(window, EditorActions.Run));
            await Until(window, () => window.Session!.Runs.Any(run => run is { Name: "Script", IsActive: false, ExitCode: 4 }), "the script to end");
            string said = Said(window, Tab(window, "Script"));
            foreach (string line in new[] { "[one]", "[two words]", "[$HOME;ls]", "héllo; `x` in a b ö" }) Assert.Contains(line, said, StringComparison.Ordinal);

            // A script gone says so, in its tab.
            File.Delete(Path.Combine(folder, "it's.sh"));
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => window.Session!.Runs.Any(run => run.Error?.Contains("is gone", StringComparison.Ordinal) == true), "the script to be missed");
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task TypedCommandsRunFromAFileThatGoesWithThemAndNeverShowInTheProcessList()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Typed("Typed", "echo \"at $0.\"\nfalse || echo went on\nread answer\necho \"<$answer>\"")]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => window.Session!.Runs.Any(run => run.HasStarted && Said(window, run).Contains("went on", StringComparison.Ordinal)), "the commands to run");
            string folder = Path.Combine(ShellCommands.Folder, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            string file = Assert.Single(Directory.GetFiles(folder));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(file));
            Assert.DoesNotContain("Passenger", file, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("is running", Why(window, EditorActions.Run), StringComparison.Ordinal);
            window.ConsoleOf(Tab(window, "Typed")).WriteInput("yes\r");
            await Until(window, () => Tab(window, "Typed") is { IsActive: false, ExitCode: 0 }, "the commands to end");
            Assert.Contains("<yes>", Said(window, Tab(window, "Typed")), StringComparison.Ordinal);
            Assert.False(File.Exists(file));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StopEndsAShellCommandWithItsChildren()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Lasting("Server")]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "Server");
            Assert.True(window.Actions.TryExecute(EditorActions.Stop), Why(window, EditorActions.Stop));
            await Until(window, () => !Tab(window, "Server").IsActive, "the command to stop");
            await GoneAsync(pids);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StepsRunInOrderEachWithItsOwnAroundItAndAgainOnRerun()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ShellRunConfiguration main = Noting("main"), first = Noting("first");
            Keep(window, [main, first, Noting("second"), Noting("inner"), Noting("fails", "exit 3"), Noting("last")], ["first", "second"], ["fails", "last"]);
            Steps(window, first, ["inner"], []);
            Assert.True(window.Actions.TryExecute(EditorActions.Run), Why(window, EditorActions.Run));
            string[] all = ["inner", "first", "second", "main", "fails", "last"];
            await Until(window, () => Ran.Length == all.Length && !window.Session!.HasRunning, "every step to run");
            // One after that fails holds back none of the rest.
            Assert.Equal(all, Ran);
            Assert.Equal(all.Order(), window.RunTool.Pages.Names.Except(["Run"]).Order());
            // Nothing ran in the main page, which has no tab beside theirs.
            Assert.False(window.RunTool.Pages.Tabs[window.RunTool.Pages.Main].IsVisible);
            Assert.Equal(3, Tab(window, "fails").ExitCode);
            Assert.Contains("fails, which runs after main, ended with exit code 3", window.StatusText, StringComparison.Ordinal);

            window.Session!.Select(Tab(window, "main"));
            await window.RerunAsync();
            await Until(window, () => Ran.Length == 2 * all.Length && !window.Session!.HasRunning, "every step to run again");
            Assert.Equal([.. all, .. all], Ran);
            Assert.Equal(all.Length + 1, window.RunTool.Pages.Names.Count);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AStepBeforeThatFailsKeepsTheProgramFromStarting()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Noting("fails", "exit 7"), Noting("second"), Noting("last")], ["fails", "second"], ["last"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => window.Session!.Runs.Any(run => run.KeptBy is not null) && !window.Session.HasRunning, "the program to be kept");
            Assert.Equal(["fails"], Ran);
            Assert.Equal("main did not start: fails, which runs before main, ended with exit code 7", Tab(window, "main").KeptBy);
            Assert.Contains("ended with exit code 7", Said(window, Tab(window, "main")), StringComparison.Ordinal);
            Assert.Equal("did not run", Tab(window, "second").Waits);
            Assert.Equal("did not run", Tab(window, "last").Waits);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ACycleAMissingStepAndARenamedOneAreSaidBeforeAnythingRuns()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ProjectSession session = window.Session!;
            ShellRunConfiguration a = Noting("a"), b = Noting("b"), c = Noting("c");
            Keep(window, [a, b, c], ["b"]);
            Steps(window, b, [], ["c"]);
            Assert.Equal("c would come to run itself (c → a → b → c)", session.WhyNotStep(session.TargetOf(c), session.TargetOf(a)));
            Assert.Null(session.WhyNotStep(session.TargetOf(a), session.TargetOf(c)));
            Steps(window, c, ["a"], []);
            Assert.Equal("a cannot run: it would come to run itself (a → b → c → a)", Why(window, EditorActions.Run));
            Assert.False(window.Actions.TryExecute(EditorActions.Run));

            // A new name leaves a step as it is; one taken away is told by the name it had.
            Steps(window, c, [], []);
            session.KeptRuns.Save(b with { Name = "renamed", Commands = "echo renamed >> ran.txt" });
            Assert.Null(Why(window, EditorActions.Run));
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => Ran.Length == 3 && !session.HasRunning, "the renamed step to run");
            Assert.Equal(["renamed", "c", "a"], Ran);
            Assert.DoesNotContain("Running", window.StatusText ?? string.Empty, StringComparison.Ordinal);
            session.KeptRuns.Remove(b.Id);
            Assert.Equal("a cannot run: it runs b before or after it, which is no longer here", Why(window, EditorActions.Run));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StepsThatNameEachOtherTwiceOverAreRefusedRatherThanCountedForever()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ShellRunConfiguration[] all = [.. Enumerable.Range(0, 30).Select(at => Noting($"s{at}"))];
            Keep(window, all);
            for (int at = 0; at < all.Length - 1; at++) Steps(window, all[at], [$"s{at + 1}"], [$"s{at + 1}"]);
            Assert.Equal($"s0 cannot run: it would run more than {ProjectSession.MostSteps} others", Why(window, EditorActions.Run));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StopDuringAStepBeforeEndsTheWholeStartAndItsProcesses()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Lasting("waits"), Noting("last")], ["waits"], ["last"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "waits");
            Assert.True(window.Actions.TryExecute(EditorActions.Stop), Why(window, EditorActions.Stop));
            await Until(window, () => !window.Session!.HasRunning, "the start to be over");
            await GoneAsync(pids);
            Assert.Empty(Ran);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StopOnceRunsTheStepsAfterAndStopOfOneOfThemLeavesTheRest()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Lasting("main"), Lasting("cleans"), Noting("last")], [], ["cleans", "last"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "main");
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await GoneAsync(pids);
            pids = await PidsAsync(window, "cleans");
            Assert.False(Tab(window, "main").IsActive);
            await window.Session!.StopRunAsync(Tab(window, "cleans"));
            await Until(window, () => !window.Session.HasRunning && Tab(window, "last").Waits == "did not run", "the rest to be left");
            await GoneAsync(pids);
            Assert.Empty(Ran);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>A command that says its process id and that of its child, notes that it was asked to end, and only then ends.</summary>
    private static ShellRunConfiguration Polite(string name) => Typed(name, $"trap 'echo {name} asked >> ran.txt; kill $!; exit 0' INT TERM\nsleep 600 &\necho \"PIDS $$ $!.\"\nwait");

    /// <summary>A command that will not end when it is asked.</summary>
    private static ShellRunConfiguration Stubborn(string name) => Typed(name, "trap '' INT TERM\nsleep 600 &\necho \"PIDS $$ $!.\"\nwhile :; do wait; done");

    [AvaloniaFact]
    public async Task StopAllAsksAStepBeforeOnceSoItEndsAsItWill()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Polite("waits")], ["waits"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "waits");
            await window.StopAllNowAsync(window.Session!);
            await Until(window, () => !window.Session!.HasRunning, "the start to be over");
            await GoneAsync(pids);
            Assert.Equal(["waits asked"], Ran);
            Assert.Equal(1, Tab(window, "waits").Stops);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StopGivesUpARerunThatWaitsForAStepBefore()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Stubborn("waits")], ["waits"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "waits");
            Task again = window.RerunAsync();
            await Until(window, () => Tab(window, "waits").IsShuttingDown, "the step to be asked");
            Assert.True(window.Actions.TryExecute(EditorActions.Stop), Why(window, EditorActions.Stop));
            await again;
            await Until(window, () => !window.Session!.HasRunning, "nothing to run");
            await GoneAsync(pids);
            Assert.Empty(Ran);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStepAfterThatWillNotEndIsEndedWithTheStartThatWaitsForIt(bool closes)
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ShellRunConfiguration main = Noting("main");
            Keep(window, [main, Stubborn("cleans"), Noting("last")], [], ["cleans", "last"]);
            ProjectSession session = window.Session!;
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "cleans");
            Task started = session.RestartShellAsync(Tab(window, "main"), main);
            await Until(window, () => Tab(window, "cleans").IsShuttingDown, "the step to be asked");
            if (closes) await CloseAsync(window);
            else await session.StopRunAsync(Tab(window, "main"));
            await GoneAsync(pids);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => started);
            Assert.False(session.HasRunning);
            Assert.Equal(["main"], Ran);
        }
        finally
        {
            if (!closes) await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherFolderOrAClosedWindowEndsAStepAndRunsNoMore(bool closes)
    {
        string other = TestFolders.Create("wayfarer-shell-other-");
        WorkspaceTrust.Trust(other);
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Lasting("cleans"), Noting("last")], [], ["cleans", "last"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            (Process, Process) pids = await PidsAsync(window, "cleans");
            if (closes) await CloseAsync(window);
            else await window.OpenWorkspaceAsync(other, Cancel);
            await GoneAsync(pids);
            Assert.Equal(["main"], Ran);
        }
        finally
        {
            if (!closes) await CloseAsync(window);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(other) ?? other);
            TestFolders.Delete(other);
        }
    }

    [AvaloniaFact]
    public async Task AnUntrustedFolderRunsNoShellCommandByAnyWay()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ProjectSession session = window.Session!;
            ShellRunConfiguration main = Noting("main");
            Keep(window, [main, Noting("first")], ["first"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => Ran.Length == 2 && !session.HasRunning, "it to run while trusted");
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            Assert.False(session.IsTrusted);
            Assert.Equal(Refusals.Untrusted, session.WhyNotShell(main));
            RunOffersPopup offers = window.ShowRunAnything()!;
            Assert.Equal(Refusals.Untrusted, offers.Rows.Single(row => row.Label == "main").Refused);
            offers.GiveUp();
            Assert.False(string.IsNullOrEmpty(Why(window, EditorActions.Run)));
            Assert.ThrowsAny<Exception>(() => session.StartShell(main));
            Assert.ThrowsAny<Exception>(() => { _ = session.RestartShellAsync(Tab(window, "main"), main); });
            window.Session!.Select(Tab(window, "main"));
            await window.RerunAsync();
            window.Actions.TryExecute(EditorActions.Run);
            await using (McpClient agent = await McpWindowTests.ConnectAsync(window))
            {
                CallToolResult result = await agent.CallToolAsync(McpTools.Run, new Dictionary<string, object?> { ["configuration"] = "main" }, cancellationToken: Cancel);
                Assert.True(result.IsError == true, McpWindowTests.Text(result));
                Assert.Contains("trust", McpWindowTests.Text(result), StringComparison.OrdinalIgnoreCase);
            }
            Assert.False(session.HasRunning);
            Assert.Equal(["first", "main"], Ran);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task TrustTakenBackBetweenAStepAndItsProgramKeepsTheProgram()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Noting("main"), Typed("asks", "echo ready.\nread it")], ["asks"]);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => window.Session!.Runs.Any(run => run.Name == "asks" && Said(window, run).Contains("ready.", StringComparison.Ordinal)), "the step to ask");
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            window.ConsoleOf(Tab(window, "asks")).WriteInput("\r");
            await Until(window, () => !window.Session!.HasRunning, "the start to be over");
            Assert.Empty(Ran);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentRunsAShellCommandWithItsStepsAndIsNotToldWhatIsTypedInIt()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Keep(window, [Typed("main", "echo secret-word > /dev/null\necho \"done $1\"\nexit 5"), Noting("first"), Noting("fails", "exit 2")], ["first"]);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            Task<CallToolResult> Run() => agent.CallToolAsync(McpTools.Run, new Dictionary<string, object?> { ["configuration"] = "main", ["arguments"] = "well" }, cancellationToken: Cancel).AsTask();
            CallToolResult ran = await Run();
            Assert.False(ran.IsError == true, McpWindowTests.Text(ran));
            Assert.Contains("exited with code 5", McpWindowTests.Text(ran), StringComparison.Ordinal);
            Assert.Contains("done well", McpWindowTests.Text(ran), StringComparison.Ordinal);
            Assert.Equal(["first"], Ran);
            string told = McpWindowTests.Text(await agent.CallToolAsync(McpTools.Workspace, new Dictionary<string, object?>(), cancellationToken: Cancel));
            Assert.Contains("main (Shell: commands)", told, StringComparison.Ordinal);
            Assert.Single(window.AgentRunConfigurations(), each => each.EndsWith("(chosen)", StringComparison.Ordinal));
            Assert.DoesNotContain("secret-word", told, StringComparison.Ordinal);

            Steps(window, window.Session!.KeptRuns.Shells.Single(shell => shell.Name == "main"), ["fails"], []);
            ran = await Run();
            Assert.True(ran.IsError);
            Assert.Contains("fails, which runs before main, ended with exit code 2", McpWindowTests.Text(ran), StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task StepsRunAroundAJavaProgramAndAShellCommandBesideIt()
    {
        const string Program = """
            package com.example.console;

            public class App {
                public static void main(String[] args) throws Exception {
                    boolean isReady = new java.io.File("ran.txt").exists();
                    System.out.println("READY " + isReady + ".");
                    System.in.read();
                }
            }
            """;
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module.Snapshot.Root);
        string ran = Path.Combine(module.Snapshot.Root, "ran.txt");
        try
        {
            ProjectSession session = window.Session!;
            ShellRunConfiguration before = Noting("before"), after = Noting("after"), beside = Lasting("beside");
            foreach (ShellRunConfiguration shell in new[] { before, after, beside }) session.KeptRuns.Save(shell);
            RunTarget main = Assert.Single(session.Targets(), target => target.Main is not null);
            session.KeptRuns.SaveSteps(main.Key, new() { Before = [session.TargetOf(before).Ref], After = [session.TargetOf(after).Ref] });
            Assert.True(window.Actions.TryExecute(EditorActions.Run), Why(window, EditorActions.Run));
            await Until(window, () => session.MainRun.HasStarted && Said(window, session.MainRun).Contains("READY true.", StringComparison.Ordinal), "the program after its step");

            // A shell command holds nothing the program needs: it starts beside it, and Stop of one leaves the other.
            (ProgramRun server, _) = session.StartShell(beside);
            (Process, Process) pids = await PidsAsync(window, "beside");
            await session.StopRunAsync(server);
            await GoneAsync(pids);
            Assert.True(session.MainRun.IsActive);
            Assert.Equal(["before"], File.ReadAllLines(ran));
            window.ConsoleOf(session.MainRun).WriteInput("\r");
            await Until(window, () => !session.HasRunning && File.ReadAllLines(ran).Length == 2, "the step after");
            Assert.Equal(["before", "after"], File.ReadAllLines(ran));

            // A program that is a step after, still being started, makes way for Rerun of what it is after.
            session.KeptRuns.SaveSteps(main.Key, new() { After = [session.TargetOf(beside).Ref] });
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => session.MainRun.HasStarted && Said(window, session.MainRun).Contains("READY true.", StringComparison.Ordinal), "the program again");
            window.ConsoleOf(session.MainRun).WriteInput("\r");
            pids = await PidsAsync(window, "beside");
            await window.RerunAsync();
            await GoneAsync(pids);
            await Until(window, () => session.MainRun.HasStarted && Said(window, session.MainRun).Contains("READY true.", StringComparison.Ordinal), "the program run again");
            await session.CancelAsync();
            await Until(window, () => !session.HasRunning && Why(window, EditorActions.Debug) is null, "Debug to be offered again");
            session.KeptRuns.SaveSteps(main.Key, new() { Before = [session.TargetOf(before).Ref] });

            // Debug goes through the same steps, and one that fails keeps it too.
            session.KeptRuns.Save(before with { Commands = "exit 9" });
            Assert.True(window.Actions.TryExecute(EditorActions.Debug), Why(window, EditorActions.Debug));
            await Until(window, () => !session.IsRunning && !session.HasRunning && window.StatusText?.Contains("exit code 9", StringComparison.Ordinal) == true, "Debug to be kept");
            Assert.False(session.MainDebug.HasStarted);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public Task AGradleTaskHasStepsAndIsOne() => RealBuilds.InAsync(async (folder, state) =>
    {
        RealBuilds.Gradle(folder, "server", RealBuilds.Jdks()[0]);
        EditorWindow window = await RealBuilds.OpenAsync(folder, state, link: true, "server");
        string file = Path.Combine(folder, "ran.txt");
        string[] Lines() => File.Exists(file) ? File.ReadAllLines(file) : [];
        try
        {
            ProjectSession session = window.Session!;
            GradleRunConfiguration say = new(Guid.NewGuid(), "Say", ":core:say", []) { Owner = RealBuilds.Owner(session.Linked, folder, "server") };
            GradleRunConfiguration none = say with { Id = Guid.NewGuid(), Name = "None", Task = ":core:no-such-task" };
            session.GradleRuns.Save(say);
            session.GradleRuns.Save(none);
            ShellRunConfiguration first = Noting("first"), last = Noting("last"), main = Noting("main");
            foreach (ShellRunConfiguration shell in new[] { first, last, main }) session.KeptRuns.Save(shell);
            session.KeptRuns.SaveSteps(session.TargetOf(say).Key, new() { Before = [session.TargetOf(first).Ref], After = [session.TargetOf(last).Ref] });
            session.KeptRuns.SaveSteps(session.TargetOf(main).Key, new() { Before = [session.TargetOf(say).Ref] });
            session.GradleRuns.Select(say.Id);
            int before = RealBuilds.Ran(folder, "server");
            Assert.True(window.Actions.TryExecute(EditorActions.Run), Why(window, EditorActions.Run));
            await Until(window, () => Lines().Length == 2 && !session.HasRunning && !session.IsRunning, "the task and its steps");
            Assert.Equal(["first", "last"], Lines());
            Assert.Equal(before + 1, RealBuilds.Ran(folder, "server"));

            // As a step it has its own around it.
            ProcessResult ended = await session.StartShell(main).Ended;
            Assert.Equal(0, ended.ExitCode);
            await Until(window, () => !session.HasRunning && !session.IsRunning, "everything to end");
            Assert.Equal(["first", "last", "first", "last", "main"], Lines());
            Assert.Equal(before + 2, RealBuilds.Ran(folder, "server"));

            session.KeptRuns.SaveSteps(session.TargetOf(main).Key, new() { Before = [session.TargetOf(none).Ref] });
            (ProgramRun kept, Task<ProcessResult> work) = session.StartShell(main);
            await work;
            Assert.StartsWith("main did not start: None, which runs before main, ended with exit code", kept.KeptBy, StringComparison.Ordinal);
            Assert.Equal(5, Lines().Length);
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }
    });

    [AvaloniaFact]
    public void AnOlderFileReadsAndUnknownFieldsAreKept()
    {
        string file = Path.Combine(root, RunsState.FileName);
        string id = Guid.NewGuid().ToString("D");
        File.WriteAllText(file, $$$"""
            {"later":7,"shell":{"{{{id}}}":{"name":"Old","typedInPlace":true,"commands":"echo","colour":"red"},"nonsense":{"name":"x"}},
             "steps":{"{{{id}}}":{"before":[{"name":"gone","module":"m","mainClass":"M","hint":1}],"wait":true} } }
            """);
        KeptRuns kept = new(file);
        ShellRunConfiguration old = Assert.Single(kept.Shells);
        Assert.Equal(("Old", id), (old.Name, old.Id.ToString("D")));
        kept.Save(old with { Name = "New" });
        kept.SaveSteps(id, kept.Steps(id) with { After = [new() { Id = old.Id, Name = "New" }] });
        JsonNode written = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal(7, (int)written["later"]!);
        JsonNode shell = written["shell"]![id]!, steps = written["steps"]![id]!;
        Assert.Equal(("New", "red"), ((string?)shell["name"], (string?)shell["colour"]));
        Assert.True((bool)steps["wait"]!);
        Assert.Equal(1, (int)steps["before"]![0]!["hint"]!);
        Assert.Equal("New", (string?)steps["after"]![0]!["name"]);
    }

    [Fact]
    public void AMovedScriptIsNamedWhereItIsNow()
    {
        KeptRuns kept = new(null);
        ShellRunConfiguration shell = new() { Name = "s", ScriptFile = "tools/run.sh", WorkingDirectory = "tools" };
        kept.Save(shell);
        kept.Moved(Path.Combine(root, "tools"), Path.Combine(root, "scripts"), root);
        Assert.Equal(("scripts/run.sh", "scripts"), (kept.Shell(shell.Id)!.ScriptFile, kept.Shell(shell.Id)!.WorkingDirectory));
        kept.Moved(Path.Combine(root, "scripts-old"), Path.Combine(root, "x"), root);
        Assert.Equal("scripts/run.sh", kept.Shell(shell.Id)!.ScriptFile);
    }

    [AvaloniaFact]
    public async Task TheDialogsMakeAConfigurationWithStepsAndRefuseWhatCannotRun()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ProjectSession session = window.Session!;
            session.KeptRuns.Save(Noting("first"));
            foreach (string action in new[] { AppActions.NewShellRun, AppActions.EditRunSteps })
            {
                Assert.Contains(window.Actions.Find(window.Actions.Registry[action]!.Title), found => found.Id == action);
                Assert.Contains(MainMenuPlaces.Of(action), place => place.Path == "Run");
            }
            Assert.True(window.Actions.TryExecute(AppActions.NewShellRun));
            await Until(window, () => window.ShellRunOpen is not null, "the dialog");
            ShellRunDialog dialog = window.ShellRunOpen!;
            dialog.NameBox.Text = "FIRST";
            dialog.CommandsBox.Text = "echo hi";
            Click(dialog.OkButton);
            Assert.NotNull(dialog.Problem);
            dialog.NameBox.Text = "Hello";
            dialog.CommandsBox.Text = " ";
            Click(dialog.OkButton);
            Assert.NotNull(dialog.Problem);
            dialog.CommandsBox.Text = "echo hi";
            dialog.VariablesBox.Text = "A=1\nB=x=y";
            dialog.Fields.Before.Set([session.TargetOf(session.KeptRuns.Shells[0]).Ref]);
            Click(dialog.OkButton);
            await Until(window, () => window.ShellRunOpen is null && session.KeptRuns.Shells.Count == 2, "it to be kept");
            ShellRunConfiguration made = session.KeptRuns.Shells.Single(shell => shell.Name == "Hello");
            Assert.Equal(("1", "x=y"), (made.Environment["A"], made.Environment["B"]));
            Assert.Equal(made.Id, session.GradleRuns.Read().Selected);
            Assert.Equal("first", Assert.Single(session.KeptRuns.Steps(made.Id.ToString("D")).Before).Name);
            Assert.Contains("shell command", Why(window, EditorActions.Debug), StringComparison.Ordinal);

            Assert.True(window.Actions.TryExecute(AppActions.EditRunSteps), Why(window, AppActions.EditRunSteps));
            await Until(window, () => window.RunStepsOpen is not null, "the steps' dialog");
            RunStepsDialog steps = window.RunStepsOpen!;
            Click(steps.Fields.Before.Rows[0].Remove);
            Assert.Empty(steps.Steps.Before);
            Click(steps.OkButton);
            await Until(window, () => session.KeptRuns.Steps(made.Id.ToString("D")).IsEmpty, "no steps");
        }
        finally
        {
            await CloseAsync(window);
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
