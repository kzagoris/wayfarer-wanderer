using System.Diagnostics;
using System.Globalization;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What becomes of work under way as its build's link goes, or trust does.</summary>
public sealed partial class LinkedWorkTests
{
    public enum Kind
    {
        Program,
        Build,
        Task,
        Tests,
    }

    private Task AskAsync(Kind kind, JvmOwnerKey owner) => kind switch
    {
        Kind.Program => Session.RunAsync(MainOf(owner), Cancel),
        Kind.Build => Session.BuildAsync("core", cancellationToken: Cancel, owner: owner),
        Kind.Task => Session.RunSavedGradleTaskAsync("one", [], "Running one…", Cancel, owner),
        _ => Session.RunTestsAsync(TestSelector.ForModule(owner.System, "core") with { Owner = owner }, cancellationToken: Cancel),
    };

    /// <summary>Has something happen to the link in a folder: it is another build's from now on, is unlinked, or loses trust, which is given again at once.</summary>
    private async Task HappensAsync(string what, string folder)
    {
        switch (what)
        {
            case "unlinked":
                Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))), Cancel));
                break;
            case "conflict":
                answers.Tasks[root] = "again";
                answers.Covering = In(folder);
                await Session.ImportAsync(Cancel);
                await Wait.UntilAsync(() => Slice(folder)?.Health.State == SliceState.Conflict);
                break;
            case "reload fails":
                answers.Failing[In(folder)] = "The build file is wrong.";
                await Session.Linked.ReloadAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))), Cancel);
                await Wait.UntilAsync(() => Slice(folder)?.Health.State == SliceState.Stale);
                break;
            // As a person takes it back from a link, which the opened folder's trust covers: by its own answer, where not everything is trusted.
            case "link":
                everything.Dispose();
                WorkspaceTrust.Trust(root);
                WorkspaceTrust.Decline(In(folder));
                Assert.False(WorkspaceTrust.Trusts(In(folder)));
                WorkspaceTrust.Forget(In(folder));
                Assert.True(WorkspaceTrust.Trusts(In(folder)));
                break;
            case "folder":
                WorkspaceTrust.Ask(root).Dispose();
                Assert.True(WorkspaceTrust.Trusts(root));
                break;
        }
    }

    /// <summary>Held as its build tool runs. The tool is never let go of where the work is to be ended, so that nothing but its end ends it.</summary>
    [AvaloniaTheory]
    [InlineData(Kind.Program, "nothing", true)]
    [InlineData(Kind.Program, "unlinked", false)]
    [InlineData(Kind.Program, "conflict", false)]
    [InlineData(Kind.Program, "link", false)]
    [InlineData(Kind.Program, "folder", false)]
    [InlineData(Kind.Program, "reload fails", true)]
    [InlineData(Kind.Build, "nothing", true)]
    [InlineData(Kind.Build, "unlinked", false)]
    [InlineData(Kind.Build, "link", false)]
    [InlineData(Kind.Task, "unlinked", true)]
    [InlineData(Kind.Task, "folder", false)]
    [InlineData(Kind.Tests, "unlinked", true)]
    [InlineData(Kind.Tests, "conflict", true)]
    [InlineData(Kind.Tests, "link", false)]
    [InlineData(Kind.Tests, "folder", false)]
    public async Task WhatTheBuildToolRunsEndsOrGoesOnByWhatItIs(Kind kind, string what, bool goesOn)
    {
        await OpenAsync(true, "desktop", "server");
        string folder = kind == Kind.Task ? "desktop" : "server", other = kind == Kind.Task ? "server" : "desktop";
        TaskCompletionSource runsNow = new(TaskCreationOptions.RunContinuationsAsynchronously), let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = async (start, cancel) =>
        {
            runsNow.TrySetResult();
            await let.Task.WaitAsync(cancel);
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        Task asked = AskAsync(kind, Owner(folder));
        await runsNow.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        // What happens to another link is none of its business.
        if (what is "unlinked" or "link") await HappensAsync(what, other);
        await HappensAsync(what, folder);
        if (goesOn && what is "unlinked" or "conflict" && kind != Kind.Program) await Wait.UntilAsync(() => Said("What is already running will continue.") == 1);
        if (goesOn)
        {
            Assert.False(asked.IsCompleted);
            let.SetResult();
        }
        Exception? ended = null;
        try { await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel); }
        catch (Exception error) when (error is OperationCanceledException or UntrustedFolderException) { ended = error; }
        Assert.Equal(kind == Kind.Program && goesOn ? 2 : 1, runs.Starts.Count);
        Assert.False(Session.IsRunning);
        if (goesOn)
        {
            Assert.Equal(0, asked is Task<ProcessResult> done ? (await done).ExitCode : (await (Task<TestRunResult>)asked).ExitCode);
        }
        else if (what is "unlinked" or "conflict")
        {
            Assert.Null(ended);
            ProcessResult told = await (Task<ProcessResult>)asked;
            Assert.Equal(1, told.ExitCode);
            Assert.Contains(what == "unlinked" ? "is not linked now" : "is left out", Assert.Single(told.Output).Line, StringComparison.Ordinal);
        }
        else
        {
            Assert.IsType(kind is Kind.Program or Kind.Build ? typeof(UntrustedFolderException) : typeof(OperationCanceledException), ended, exactMatch: false);
        }
        if (what is "unlinked" or "conflict")
        {
            runs.Answer = null;
            string refused = kind == Kind.Tests ? "" : Assert.Single((await (Task<ProcessResult>)AskAsync(kind, new(kind == Kind.Task ? JvmBuildSystem.Gradle : JvmBuildSystem.Maven, In(folder), kind == Kind.Task ? "settings.gradle" : "pom.xml"))).Output).Line;
            if (kind != Kind.Tests) Assert.Contains(what == "unlinked" ? "is not linked now" : "is left out", refused, StringComparison.Ordinal);
        }
    }

    /// <summary>Its build has passed and the program is about to start as trust goes, and is there again by the last look.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    public async Task TrustLostBetweenBuildAndStartStartsNothingThoughGivenAgain(string what, bool starts)
    {
        await OpenAsync(true, "server");
        int programs = 0;
        runs.Held = async start =>
        {
            if (!start.FileName.Equals(JavaOf("server"), StringComparison.OrdinalIgnoreCase)) return;
            programs++;
            await HappensAsync(what, "server");
        };
        Task<ProcessResult> asked = Session.RunAsync(MainOf(Owner("server")), Cancel);
        if (starts) Assert.Equal(0, (await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel)).ExitCode);
        else await Assert.ThrowsAsync<UntrustedFolderException>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        Assert.Equal((1, starts ? 2 : 1), (programs, runs.Starts.Count));
    }

    private const string Program = """
        package example;

        import java.nio.file.*;

        public class Main {
            static int count;

            static void turn() throws Exception {
                count++;
                Thread.sleep(20);
            }

            public static void main(String[] args) throws Exception {
                Path at = Path.of(args[0]);
                if (args.length > 2) {
                    new ProcessBuilder(ProcessHandle.current().info().command().get(), "-cp", System.getProperty("java.class.path"), "example.Main", args[0], args[2]).start();
                }
                Path written = at.resolve(args[1] + ".new");
                Files.writeString(written, Long.toString(ProcessHandle.current().pid()));
                Files.move(written, at.resolve(args[1] + ".pid"), StandardCopyOption.ATOMIC_MOVE);
                boolean told = false;
                while (true) {
                    turn();
                    if (!told && Files.exists(at.resolve("go"))) {
                        System.out.println("printed after it");
                        told = true;
                    }
                }
            }
        }

        """;

    private string MainFile(string folder) => Path.Combine(In(folder), "core", "src", "example", "Main.java");

    /// <summary>The folder open with its links, whose programs are real ones on a real JDK. Only the builds are not run.</summary>
    private async Task OpenRealAsync(params string[] links)
    {
        answers.Jdk ??= JdkEnvironment.Current.All().Where(jdk => jdk.Feature is >= 17 and <= 25).Select(jdk => jdk.Home).FirstOrDefault();
        Assert.SkipWhen(answers.Jdk is null, "This needs a JDK of 17 to 25.");
        runWindow = new RunToolWindow();
        foreach (string folder in links)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MainFile(folder))!);
            File.WriteAllText(MainFile(folder), Program);
            string javac = Path.Combine(answers.Jdk!, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(new ProcessStartInfo(javac, ["-g", "-d", Path.Combine(In(folder), "core", "out", "main"), MainFile(folder)]), null, Cancel);
            Assert.True(compiled.ExitCode == 0, string.Join('\n', compiled.Output.Select(line => line.Line)));
        }
        await OpenAsync(true, links);
    }

    private JvmLaunchConfiguration Real(string folder, bool child = false) => MainOf(Owner(folder)) with { Arguments = child ? [state, folder, folder + "-child"] : [state, folder] };

    private async Task<int> PidAsync(string name)
    {
        string? text = null;
        bool Read()
        {
            try
            {
                text = File.ReadAllText(Path.Combine(state, name + ".pid"));
                return true;
            }
            catch (IOException)
            {
                // It is not there yet, or something else on the machine looks at a file just made.
                return false;
            }
        }
        await Wait.UntilAsync(Read, name + " to start", () => runWindow!.Console.Text + string.Join('\n', buildWindow.Output) + Session.LastDebugError);
        return int.Parse(text!, CultureInfo.InvariantCulture);
    }

    private static bool Lives(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // A console wraps its lines.
    private static int Told(ProgramConsole console, string words) => Joined(console.Text).Split(Joined(words)).Length - 1;

    private static string Joined(string text) => string.Concat(text.Where(letter => !char.IsWhiteSpace(letter)));

    [AvaloniaTheory]
    [InlineData("unlinked", 1)]
    [InlineData("conflict", 1)]
    [InlineData("reload fails", 0)]
    public async Task AProgramThatRunsPrintsOnAfterItsLinkWent(string what, int told)
    {
        await OpenRealAsync("desktop", "server");
        JvmLaunchConfiguration main = Real("server");
        Task<ProcessResult> asked = Session.RunAsync(main, Cancel);
        int pid = await PidAsync("server");
        await HappensAsync(what, "server");
        if (told > 0) await Wait.UntilAsync(() => Told(runWindow!.Console, "What is already running will continue.") > 0);
        // The links are told of again, for another one.
        long before = Session.Linked.View.Revision;
        answers.Tasks[In("desktop")] = "other";
        await Session.Linked.ReloadAsync(Session.Linked.Links[0], Cancel);
        await Wait.UntilAsync(() => Session.Linked.View.Revision > before);
        File.WriteAllText(Path.Combine(state, "go"), "");
        await Wait.UntilAsync(() => Told(runWindow!.Console, "printed after it") == 1, "the program to print", () => runWindow!.Console.Text);
        Assert.False(asked.IsCompleted);
        Assert.True(Lives(pid));
        Assert.Equal(told, Told(runWindow!.Console, "What is already running will continue."));
        string? again = Session.Linked.Selected(WorkSelection.Of(main)).WhyNot;
        if (told > 0) Assert.Equal(1, Told(runWindow.Console, again!));
        else Assert.Null(again);
        await Session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        Assert.False(Lives(pid));
        if (what != "reload fails") return;
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        Assert.Equal(1, Said("The last import of the linked build server failed"));
    }

    [AvaloniaTheory]
    [InlineData("link", "server", true)]
    [InlineData("folder", "server", true)]
    [InlineData("link", "desktop", false)]
    public async Task LostTrustStopsAProgramAndItsChildrenThoughGivenAgain(string what, string whose, bool stops)
    {
        await OpenRealAsync("desktop", "server");
        Task<ProcessResult> asked = Session.RunAsync(Real("server", child: true), Cancel);
        int pid = await PidAsync("server"), child = await PidAsync("server-child");
        await HappensAsync(what, whose);
        if (stops)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
            await Wait.UntilAsync(() => !Lives(pid) && !Lives(child));
            Assert.Equal(1, Told(runWindow!.Console, "What ran of it was stopped."));
            return;
        }
        File.WriteAllText(Path.Combine(state, "go"), "");
        await Wait.UntilAsync(() => Told(runWindow!.Console, "printed after it") == 1);
        Assert.True(Lives(pid) && Lives(child) && !asked.IsCompleted);
        await Session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
    }

    /// <summary>One window runs one command at a time: the programs of two builds are those of two windows on the folder.</summary>
    [AvaloniaFact]
    public async Task AClosedFolderLeavesNoProgramOfItsOwnAndEndsNoOther()
    {
        await OpenRealAsync("server");
        Task<ProcessResult> one = Session.RunAsync(Real("server", child: true), Cancel);
        int[] first = [await PidAsync("server"), await PidAsync("server-child")];
        ProjectSession closing = Session;
        keptIn = "second";
        await OpenRealAsync("desktop");
        Task<ProcessResult> two;
        int[] second;
        try
        {
            two = Session.DebugAsync(Real("desktop", child: true), new Dictionary<string, int[]>()).ContinueWith(_ => new ProcessResult(0, [], TimeSpan.Zero), TaskScheduler.Default);
            second = [await PidAsync("desktop"), await PidAsync("desktop-child")];
        }
        finally
        {
            await closing.DisposeAsync();
        }
        await Wait.UntilAsync(() => !first.Any(Lives), "the first program and its child to exit");
        Assert.All(second, pid => Assert.True(Lives(pid)));
        Directory.Delete(In("server"), recursive: true);
        await Session.DisposeAsync();
        await Wait.UntilAsync(() => !second.Any(Lives), "the second program and its child to exit");
        Directory.Delete(In("desktop"), recursive: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        await two;
    }

    /// <summary>A program that was ended has its exit code before it is gone, and may have its folder open until then. The close waits for the program and for what it started, run or debugged.</summary>
    [AvaloniaTheory]
    [InlineData("server", false)]
    [InlineData("server-child", false)]
    [InlineData("server", true)]
    [InlineData("server-child", true)]
    public async Task ACloseWaitsUntilWhatItEndedHasLetGoOfItsFolder(string dying, bool isDebugged)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps a folder that a program runs in.");
        await OpenRealAsync("server");
        Task asked = isDebugged ? Session.DebugAsync(Real("server", child: true), new Dictionary<string, int[]>()) : Session.RunAsync(Real("server", child: true), Cancel);
        int[] pids = [await PidAsync("server"), await PidAsync("server-child")];
        using DyingProcess held = new(pids[dying == "server" ? 0 : 1]);
        await held.Attached;
        Task closing = Session.DisposeAsync().AsTask();
        await Wait.UntilAsync(() => held.IsDying, "the program to be ended");
        Assert.False(Lives(pids[dying == "server" ? 0 : 1]));
        await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "a close that does not wait has ended by then");
        bool isEarly = closing.IsCompleted;
        held.LetGo();
        await Wait.ForTaskAsync(closing, TimeSpan.FromSeconds(20));
        Assert.False(isEarly, "The close was over while a program it ended was not gone yet.");
        Assert.DoesNotContain(pids, Lives);
        Directory.Delete(In("server"), recursive: true);
        await Record.ExceptionAsync(() => asked);
    }

    [AvaloniaTheory]
    [InlineData("conflict")]
    [InlineData("unlinked")]
    public async Task ADebuggedProgramStepsOnAfterItsLinkWent(string what)
    {
        await OpenRealAsync("desktop", "server");
        int line = Array.FindIndex(File.ReadAllLines(MainFile("server")), text => text.Contains("count++", StringComparison.Ordinal)) + 1;
        Task asked = Session.DebugAsync(Real("server"), new Dictionary<string, int[]> { [MainFile("server")] = [line] });
        await Wait.UntilAsync(() => Session.IsPaused || asked.IsCompleted, "the stop", () => Session.LastDebugError ?? "");
        Assert.True(Session.IsPaused, Session.LastDebugError);
        Assert.Equal(line, Session.LastPause!.Frames[0].Line);
        await HappensAsync(what, "server");
        await Wait.UntilAsync(() => Told(debugWindow.Console, "What is already running will continue.") == 1);
        int stops = Session.DebugStopCount;
        await Session.ResumeAsync(debug => debug.StepOverAsync(), throwOnError: true);
        await Wait.UntilAsync(() => Session.DebugStopCount > stops);
        Assert.Equal(line + 1, Session.LastPause!.Frames[0].Line);
        Assert.False(asked.IsCompleted);
        await Session.CancelAsync();
        await asked;
    }
}
