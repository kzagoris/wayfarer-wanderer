using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Stop on real JVMs: a program's shutdown hooks run, in the Run window and under the debugger, and one that does
/// not end is ended.</summary>
[Trait("Category", "JVM")]
[Collection(JvmTrustCollection.Name)]
public sealed class GracefulStopTests
{
    /// <summary>Runs until it is stopped, saying so from a shutdown hook, which never ends where it is told to be stubborn.</summary>
    private const string Program = """
        package com.example.console;

        public class App {
            public static void main(String[] args) throws Exception {
                boolean stubborn = args.length > 0;
                Runtime.getRuntime().addShutdownHook(new Thread(() -> {
                    System.out.println("HOOK RAN");
                    while (stubborn) {
                        try { Thread.sleep(50); } catch (InterruptedException e) { }
                    }
                }));
                System.out.println("READY");
                while (true) {
                    Thread.sleep(50);
                }
            }
        }
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task StopLetsShutdownHooksRunAndRerunStartsAfterThem()
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            string Console() => window.RunTool.Console.Text;
            window.OpenSource(module.Source);
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await Until(window, () => Console().Contains("READY", StringComparison.Ordinal), "the program to run");

            // Rerun: asked to end, and started again once it has; the console is the second one's by then.
            ProgramStop first = session.RunningStop!;
            Assert.True(window.Actions.TryExecute(EditorActions.Rerun));
            await Until(window, () => first.Finished.IsCompleted, "the first program to end");
            Assert.Equal((StopWay.Asked, 130), (first.Way, first.ExitCode));
            await Until(window, () => session.RunningStop is { } next && next != first && Console().Contains("READY", StringComparison.Ordinal), "the program to run again");

            // An agent's stop waits for the end and says how it came.
            Assert.Equal("Stopped. The program shut down as asked, with exit code 130", await window.StopForAgentAsync(Cancel).WaitAsync(TimeSpan.FromMinutes(1) * TestRun.TimeScale, Cancel));
            Assert.False(session.IsRunning);
            Assert.Contains("HOOK RAN", Console(), StringComparison.Ordinal);
            Assert.Contains(ProgramStop.Stopping, Console().ReplaceLineEndings(""), StringComparison.Ordinal);
            Assert.Contains("Process finished with exit code 130", Console(), StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneThatDoesNotEndIsEndedAtASecondStopOrItsLimit(bool limit)
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            session.StopLimit = limit ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(5);
            Task<ProcessResult> running = session.RunAsync(module.Launch("stubborn"));
            await Until(window, () => window.RunTool.Console.Text.Contains("READY", StringComparison.Ordinal), "the program to run");
            ProgramStop stop = session.RunningStop!;
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await Until(window, () => window.RunTool.Console.Text.Contains("HOOK RAN", StringComparison.Ordinal), "its hook to run");
            if (!limit)
            {
                Assert.True(session.IsRunning);
                Assert.Equal(ProgramStop.Stopping, window.StatusText);
                Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            }
            await Until(window, () => !session.IsRunning, "the program to be ended");
            Assert.Equal(limit ? StopWay.Overran : StopWay.Ended, stop.Way);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADebuggedProgramsHooksRunToo(bool atABreakpoint)
    {
        await using JvmConsoleDebugTests.Module module = await JvmConsoleDebugTests.Module.CreateAsync(Cancel, Program);
        EditorWindow window = await OpenAsync(module);
        try
        {
            ProjectSession session = window.Session!;
            // The loop's sleep, reached again and again: let go of, the program is stopped there no more.
            int line = File.ReadAllLines(module.Source).ToList().FindLastIndex(text => text.Contains("Thread.sleep(50)", StringComparison.Ordinal)) + 1;
            Task debugging = session.DebugAsync(module.Launch(), atABreakpoint ? new Dictionary<string, int[]> { [module.Source] = [line] } : []);
            await Until(window, () => window.DebugTool.Console.Text.Contains("READY", StringComparison.Ordinal)
                && session.RunningStop is not null && session.IsPaused == atABreakpoint, "the program to be debugged");
            Assert.True(window.Actions.TryExecute(EditorActions.Stop));
            await debugging.WaitAsync(TimeSpan.FromMinutes(1) * TestRun.TimeScale, Cancel);
            Assert.Contains("HOOK RAN", window.DebugTool.Console.Text, StringComparison.Ordinal);
            Assert.Equal(130, session.LastDebugExitCode);
            Assert.False(session.IsRunning);
            Assert.False(session.IsPaused);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    private static async Task<EditorWindow> OpenAsync(JvmConsoleDebugTests.Module module)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(module.Snapshot.Root, Cancel);
        return window;
    }

    private static async Task CloseAsync(EditorWindow window)
    {
        if (window.Session is { } session)
        {
            await session.CancelAsync();
        }
        window.Close();
    }

    private static Task Until(EditorWindow window, Func<bool> done, string what) => Wait.UntilAsync(done, what,
        () => $"\nBuild:\n{string.Join("\n", window.BuildTool.Output)}\nRun:\n{window.RunTool.Console.Text}\nDebug ({window.DebugTool.Status}):\n{window.DebugTool.Console.Text}",
        TimeSpan.FromMinutes(1), cancel: Cancel);
}
