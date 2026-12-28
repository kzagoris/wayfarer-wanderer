using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What becomes of a profile, a debugged test, a program with Hot Reload and an attached debugger that run already as the link of their build goes, or trust does. The programs
/// are real ones but for Hot Reload's, whose wrapper is held by the test.</summary>
public sealed partial class LinkedWorkTests
{
    private ProcessStartInfo Suspended(string folder, string options) => new(Path.Combine(answers.Jdk!, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"),
        ["-agentlib:jdwp=transport=dt_socket,server=y," + options, "-cp", Path.Combine(In(folder), "core", "out", "main"), "example.Main", state, folder]) { RedirectStandardOutput = true };

    /// <summary>The link of its build went or another's trust did: it goes on, and the first is said once. Its own trust, or the opened folder's, went: it is stopped, though that is given again.</summary>
    [AvaloniaTheory]
    [InlineData("unlinked", true)]
    [InlineData("other's trust", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    public async Task AProfiledProgramGoesByItsLinkAndTrust(string what, bool goesOn)
    {
        await OpenRealAsync("desktop", "server");
        Task<ProcessResult> asked = Session.ProfileAsync(Real("server"), cancellationToken: Cancel);
        int pid = await PidAsync("server");
        await HappensAsync(what == "other's trust" ? "link" : what, what == "other's trust" ? "desktop" : "server");
        if (goesOn)
        {
            if (what == "unlinked") await Wait.UntilAsync(() => Told(runWindow!.Console, "What is already running will continue.") == 1);
            File.WriteAllText(Path.Combine(state, "go"), "");
            await Wait.UntilAsync(() => Told(runWindow!.Console, "printed after it") == 1, "the program to print", () => runWindow!.Console.Text);
            Assert.True(Lives(pid) && !asked.IsCompleted);
            await Session.CancelAsync();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        await Wait.UntilAsync(() => !Lives(pid));
        Assert.Equal(goesOn ? 0 : 1, Told(runWindow!.Console, "What ran of it was stopped."));
    }

    [AvaloniaTheory]
    [InlineData("unlinked", true)]
    [InlineData("other's trust", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    public async Task ADebuggedTestGoesByItsLinkAndTrust(string what, bool goesOn)
    {
        await OpenRealAsync("desktop", "server");
        // The build tool: it runs a JVM that waits for the debugger at the port it was told, and ends with it.
        runs.Answer = async (start, cancel) =>
        {
            string port = Regex.Match(string.Join(' ', start.ArgumentList.Append(start.Arguments).Concat(start.Environment.Values.OfType<string>())), @"jdwp\S*address=(?:[^:,\s]*:)?(\d+)").Groups[1].Value;
            return await new ChildProcessRunner().RunAsync(Suspended("server", "suspend=y,address=127.0.0.1:" + port), null, cancel);
        };
        Task<TestRunResult> asked = Session.DebugTestAsync(TestSelector.ForMethod(JvmBuildSystem.Maven, "core", "example.MainTest", "says") with { Owner = Owner("server") }, Cancel);
        // It writes its process id once the debugger let it run.
        int pid = await PidAsync("server");
        Assert.True(Session.IsDebugging);
        await HappensAsync(what == "other's trust" ? "link" : what, what == "other's trust" ? "desktop" : "server");
        if (goesOn)
        {
            if (what == "unlinked") await Wait.UntilAsync(() => Said("What is already running will continue.") == 1);
            await Session.PauseAsync();
            await Wait.UntilAsync(() => Session.IsPaused, "the debugger to answer still");
            Assert.True(Lives(pid) && !asked.IsCompleted);
            await Session.CancelAsync();
        }
        await Task.WhenAny(asked).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        await Wait.UntilAsync(() => !Lives(pid));
        Assert.False(Session.IsDebugging || Session.IsRunning);
        Assert.Equal(goesOn ? 0 : 1, Said("What ran of it was stopped."));
    }

    /// <summary>A program Wayfarer did not start is not its to end: without trust the debugger lets go of it, paused or not, and it runs on.</summary>
    [AvaloniaTheory]
    [InlineData("unlinked", true, false)]
    [InlineData("other's trust", true, false)]
    [InlineData("link", false, false)]
    [InlineData("folder", false, false)]
    [InlineData("link", false, true)]
    public async Task AnAttachedProgramLivesOnWhateverBecomesOfItsBuild(string what, bool staysAttached, bool paused)
    {
        await OpenRealAsync("desktop", "server");
        using Process program = Process.Start(Suspended("server", "suspend=n,address=127.0.0.1:0"))!;
        try
        {
            int pid = await PidAsync("server");
            string listening = (await program.StandardOutput.ReadLineAsync(Cancel))!;
            Task asked = Session.AttachDebugAsync("127.0.0.1", int.Parse(Regex.Match(listening, @"\d+\s*$").Value, System.Globalization.CultureInfo.InvariantCulture), new Dictionary<string, int[]>(), owner: Owner("server"));
            Assert.True(await Session.WaitForDebugStartAsync(Cancel), Session.LastDebugError + "\n" + string.Join('\n', buildWindow.Output));
            if (paused)
            {
                await Session.PauseAsync();
                await Wait.UntilAsync(() => Session.IsPaused);
            }
            await HappensAsync(what == "other's trust" ? "link" : what, what == "other's trust" ? "desktop" : "server");
            if (staysAttached)
            {
                if (what == "unlinked") await Wait.UntilAsync(() => Told(debugWindow.Console, "What is already running will continue.") == 1);
                await Session.PauseAsync();
                await Wait.UntilAsync(() => Session.IsPaused, "the debugger to answer still");
                Assert.False(asked.IsCompleted);
                await Session.CancelAsync();
            }
            await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
            Assert.False(Session.IsDebugging);
            Assert.Equal(staysAttached ? 0 : 1, Told(debugWindow.Console, "The debugger was detached, and the program goes on."));
            Assert.Equal(0, Told(debugWindow.Console, "was stopped"));
            File.WriteAllText(Path.Combine(state, "go"), "");
            // Let go of, a JVM says that it listens for the next debugger, at another port.
            string said;
            do said = (await program.StandardOutput.ReadLineAsync(Cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel))!.Trim();
            while (said.StartsWith("Listening for transport", StringComparison.Ordinal));
            Assert.Equal("printed after it", said);
            Assert.True(Lives(pid));
        }
        finally
        {
            program.Kill(entireProcessTree: true);
            await program.WaitForExitAsync(CancellationToken.None);
        }
    }

    [AvaloniaTheory]
    [InlineData("unlinked", true)]
    [InlineData("other's trust", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    public async Task AProgramWithHotReloadGoesByItsLinkAndTrust(string what, bool goesOn)
    {
        await OpenAsync(true, "desktop", "server");
        bool ended = false;
        runs.Answer = async (start, cancel) =>
        {
            if (start.ArgumentList.Any(argument => argument.EndsWith(":reload", StringComparison.Ordinal))) return new ProcessResult(0, [], TimeSpan.Zero);
            try { await new TaskCompletionSource().Task.WaitAsync(cancel); }
            finally { ended = true; }
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        Task<ProcessResult> asked = Session.HotRunAsync(MainOf(Owner("desktop")), Cancel);
        await Wait.UntilAsync(() => asked.IsCompleted || Session.HotReloading is not null && runs.Starts.Count == 1);
        Assert.False(asked.IsCompleted, asked.Exception?.Message);
        Assert.Equal(0, (await Session.HotReloadAsync(Cancel))!.ExitCode);
        Assert.Equal([In("desktop"), In("desktop")], Folders, PathNames.Comparer);
        await HappensAsync(what == "other's trust" ? "link" : what, what == "other's trust" ? "server" : "desktop");
        if (goesOn)
        {
            if (what == "unlinked")
            {
                await Wait.UntilAsync(() => Said("What is already running will continue.") == 1);
                // A reload is the build's work, which has gone; the program is not ended for it.
                await Assert.ThrowsAsync<TargetChangedException>(() => Session.HotReloadAsync(Cancel));
            }
            else
            {
                Assert.Equal(0, (await Session.HotReloadAsync(Cancel))!.ExitCode);
            }
            Assert.Equal(what == "unlinked" ? 2 : 3, runs.Starts.Count);
            Assert.False(ended || asked.IsCompleted);
            await Session.CancelAsync();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        Assert.True(ended);
        Assert.Null(Session.HotReloading);
        Assert.Equal(goesOn ? 0 : 1, Said("What ran of it was stopped."));
    }
}
