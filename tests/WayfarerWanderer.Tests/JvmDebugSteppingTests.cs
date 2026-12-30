using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Force stepping, Smart Step Into, Drop Frame and Detach against a real JVM: the adapter's
/// step exclusions come off, breakpoints give way for one step and come back, the calls on a line are
/// offered in order, a frame is popped back to its call site, and a detach leaves the target alive.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmDebugSteppingTests
{
    private const string ForceIntoProgram = """
        package com.example.console;
        public class App {
            static int helper() {
                int y = 5;
                return y;
            }
            public static void main(String[] args) {
                int n = Integer.parseInt("42");
                System.out.println(n);
            }
        }
        """;

    private const string ForceOverProgram = """
        package com.example.console;
        public class App {
            static int helper(int x) {
                int y = x + 1;
                return y;
            }
            public static void main(String[] args) {
                int a = helper(1);
                int b = helper(2);
                System.out.println(a + b);
            }
        }
        """;

    private const string SmartProgram = """
        package com.example.console;
        public class App {
            static int first() {
                return 1;
            }
            static int second() {
                return 2;
            }
            static int combine(int a, int b) {
                return a + b;
            }
            public static void main(String[] args) {
                int x = combine(first(), second());
                System.out.println(x);
            }
        }
        """;

    private const string LambdaProgram = """
        package com.example.console;
        public class App {
            static int work() {
                return 7;
            }
            static int runLambda(java.util.function.IntSupplier s) {
                return s.getAsInt();
            }
            public static void main(String[] args) {
                int v = runLambda(() -> work());
                System.out.println(v);
            }
        }
        """;

    private const string DropProgram = """
        package com.example.console;
        public class App {
            static int helper() {
                int y = 5;
                return y;
            }
            public static void main(String[] args) {
                int a = helper();
                System.out.println(a);
            }
        }
        """;

    private const string RepeatedCallProgram = """
        package com.example.console;
        public class App {
            static int foo(int x) {
                return x;
            }
            static int combine(int a, int b) {
                return a + b;
            }
            public static void main(String[] args) {
                int v = combine(foo(1), foo(2));
                System.out.println(v);
            }
        }
        """;

    private const string ConcatLambdaProgram = """
        package com.example.console;
        public class App {
            static int work() {
                return 7;
            }
            static int runLambda(java.util.function.IntSupplier s) {
                return s.getAsInt();
            }
            public static void main(String[] args) {
                String s = "v=" + runLambda(() -> work());
                System.out.println(s);
            }
        }
        """;

    private const string MethodRefProgram = """
        package com.example.console;
        public class App {
            static int work() {
                return 7;
            }
            static int runLambda(java.util.function.IntSupplier s) {
                return s.getAsInt();
            }
            public static void main(String[] args) {
                int v = runLambda(App::work);
                System.out.println(v);
            }
        }
        """;

    private const string TwoLambdasProgram = """
        package com.example.console;
        public class App {
            static int first() {
                return 1;
            }
            static int second() {
                return 2;
            }
            static int combine(java.util.function.IntSupplier a, java.util.function.IntSupplier b) {
                return a.getAsInt() + b.getAsInt();
            }
            public static void main(String[] args) {
                int v = combine(() -> first(), () -> second());
                System.out.println(v);
            }
        }
        """;

    private const string LateClassProgram = """
        package com.example.console;
        public class App {
            static class Late {
                static int value() {
                    int y = 42;
                    return y;
                }
            }
            static int load() {
                return Late.value();
            }
            public static void main(String[] args) {
                int a = load();
                int b = load();
                System.out.println(a + b);
            }
        }
        """;

    private const string DetachProgram = """
        package com.example.console;
        public class App {
            public static void main(String[] args) throws Exception {
                int ticks = 0; java.nio.file.Path end = java.nio.file.Path.of(args[1]);
                System.out.println("ready");
                while (!java.nio.file.Files.exists(end) && ticks < 12000) {
                    Thread.sleep(50);
                    ticks++;
                }
                System.out.println("done");
                java.nio.file.Files.writeString(java.nio.file.Path.of(args[0]), "done");
            }
        }
        """;

    [Fact]
    public async Task ForceStepIntoEntersAJavaClass()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ForceIntoProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 8)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        Assert.True(debug.CanGetBytecodes);
        Assert.True(debug.CanGetConstantPool);
        Assert.True(debug.CanSmartStepInto);
        Assert.True(debug.CanPopFrames);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(8, pause.Frames[0].Line);
        Assert.Equal("main", pause.Frames[0].Method);

        await debug.ForceStepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("java.lang.Integer", pause.Frames[0].Type);
        Assert.Equal("parseInt", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task ForceStepOverPassesABreakpointAndRestoresIt()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ForceOverProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        // Stop before the first call, then put a breakpoint inside the callee.
        await debug.ConfigureAsync([new(1, module.Source, 8)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(8, pause.Frames[0].Line);

        var bindings = await debug.ConfigureAndCollectBindingsAsync([
            new(1, module.Source, 8),
            new(2, module.Source, 4),
        ]);
        Assert.Contains(bindings, binding => binding is { Id: 2, Verified: true, Line: 4 });

        await debug.ForceStepOverAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal(9, pause.Frames[0].Line);
        Assert.Equal("main", pause.Frames[0].Method);

        // The breakpoint was restored: the second call stops inside helper again.
        await debug.ContinueAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal(4, pause.Frames[0].Line);
        Assert.Equal("helper", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoOffersCallsInOrderAndEntersTheChosenOne()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, SmartProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 13)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(13, pause.Frames[0].Line);

        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        Assert.Equal(["first", "second", "combine"], targets.Select(target => target.MethodName));
        Assert.Equal([1, 2, 3], targets.Select(target => target.Id));
        Assert.All(targets, target => Assert.Equal("com.example.console.App", target.ClassName));
        Assert.Contains("second()", targets[1].Label, StringComparison.Ordinal);

        await debug.StepIntoTargetAsync(targets[1].Id);
        pause = await NextAsync(stops, cancel);
        Assert.Equal("second", pause.Frames[0].Method);
        Assert.Equal(7, pause.Frames[0].Line);
        Assert.Contains(pause.Frames, frame => frame.Method == "main" && frame.Line == 13);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoEntersALambda()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, LambdaProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 10)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(10, pause.Frames[0].Line);

        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        var lambda = Assert.Single(targets, target => target.MethodName.StartsWith("lambda$", StringComparison.Ordinal));
        Assert.Contains("->", lambda.Label, StringComparison.Ordinal);
        Assert.Contains("work()", lambda.Label, StringComparison.Ordinal);
        Assert.Contains(targets, target => target.MethodName == "runLambda");

        await debug.StepIntoTargetAsync(lambda.Id);
        pause = await NextAsync(stops, cancel);
        Assert.StartsWith("lambda$", pause.Frames[0].Method, StringComparison.Ordinal);
        Assert.Equal("com.example.console.App", pause.Frames[0].Type);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task DropFrameRewindsToTheCallSite()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, DropProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 8)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(8, pause.Frames[0].Line);

        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("helper", pause.Frames[0].Method);
        Assert.Equal(4, pause.Frames[0].Line);

        await debug.DropFrameAsync(pause.Frames[0].Id);
        pause = await NextAsync(stops, cancel);
        Assert.Equal("restart", pause.Reason);
        Assert.Equal("main", pause.Frames[0].Method);
        Assert.Equal(8, pause.Frames[0].Line);

        // The call site runs again: stepping in reaches the helper once more.
        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("helper", pause.Frames[0].Method);
        Assert.Equal(4, pause.Frames[0].Line);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task MethodBreakpointReportsBreakpointNotStep()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, DropProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(2, Name: "com.example.console.App.helper()")]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal("breakpoint", pause.Reason);
        Assert.Equal("helper", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task ForceStepOverSuppressesBreakpointsInClassesLoadedDuringTheStep()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, LateClassProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        // Stop before the first load(): Late is not loaded yet, so its point is still pending.
        await debug.ConfigureAsync([
            new(1, module.Source, 13),
            new(2, module.Source, 5),
        ]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(13, pause.Frames[0].Line);
        Assert.Equal("main", pause.Frames[0].Method);

        // The forced step loads Late and binds its point mid-step: it must not stop there.
        await debug.ForceStepOverAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal(14, pause.Frames[0].Line);
        Assert.Equal("main", pause.Frames[0].Method);

        // Restored at the stop: the second call stops inside Late.
        await debug.ContinueAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal(5, pause.Frames[0].Line);
        Assert.Equal("value", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoDistinguishesRepeatedCallsByInvocation()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, RepeatedCallProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 10)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(10, pause.Frames[0].Line);

        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        Assert.Equal(["foo", "foo", "combine"], targets.Select(target => target.MethodName));

        // The second foo(): with its x = 2, not the first call's x = 1.
        await debug.StepIntoTargetAsync(targets[1].Id);
        pause = await NextAsync(stops, cancel);
        Assert.Equal("step", pause.Reason);
        Assert.Equal("foo", pause.Frames[0].Method);
        Assert.Contains(pause.Variables, variable => variable.Name == "x" && variable.Value == "2");
        Assert.Contains(pause.Frames, frame => frame.Method == "main" && frame.Line == 10);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoOmitsStringConcatenationBesideALambda()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ConcatLambdaProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 10)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(10, pause.Frames[0].Line);

        // The concatenation's invokedynamic neither consumes the lambda candidate nor is offered.
        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        Assert.Equal(2, targets.Count);
        Assert.StartsWith("lambda$", targets[0].MethodName, StringComparison.Ordinal);
        Assert.Contains("work()", targets[0].Label, StringComparison.Ordinal);
        Assert.Equal("runLambda", targets[1].MethodName);
        Assert.DoesNotContain(targets, target => target.Label.Contains("makeConcat", StringComparison.Ordinal));

        await debug.StepIntoTargetAsync(targets[0].Id);
        pause = await NextAsync(stops, cancel);
        Assert.StartsWith("lambda$", pause.Frames[0].Method, StringComparison.Ordinal);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoOmitsAnUnresolvedMethodReference()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, MethodRefProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 10)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(10, pause.Frames[0].Line);

        // App::work is not offered as a fictitious lambda; the direct call is.
        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        var target = Assert.Single(targets);
        Assert.Equal("runLambda", target.MethodName);

        await debug.StepIntoTargetAsync(target.Id);
        pause = await NextAsync(stops, cancel);
        Assert.Equal("runLambda", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoOffersMultipleLambdasOnOneLineInOrder()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, TwoLambdasProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 13)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(13, pause.Frames[0].Line);

        var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
        Assert.Equal(3, targets.Count);
        Assert.StartsWith("lambda$", targets[0].MethodName, StringComparison.Ordinal);
        Assert.Contains("first()", targets[0].Label, StringComparison.Ordinal);
        Assert.StartsWith("lambda$", targets[1].MethodName, StringComparison.Ordinal);
        Assert.Contains("second()", targets[1].Label, StringComparison.Ordinal);
        Assert.Equal("combine", targets[2].MethodName);

        // The second lambda body calls second(), not first().
        await debug.StepIntoTargetAsync(targets[1].Id);
        pause = await NextAsync(stops, cancel);
        Assert.StartsWith("lambda$", pause.Frames[0].Method, StringComparison.Ordinal);
        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("second", pause.Frames[0].Method);

        await debug.ContinueAsync();
    }

    [Fact]
    public async Task SmartStepIntoSkipsSwitchAndWideBytecode()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(120) * TestRun.TimeScale);
        CancellationToken cancel = limit.Token;
        var lines = new List<string>
        {
            "package com.example.console;",
            "public class App {",
            "    static int target() { return 42; }",
            "    static int dense(int x) {",
            "        switch (x) { case 1: return target(); case 2: return 2; default: return 3; } // dense",
            "    }",
            "    static int sparse(int x) {",
            "        switch (x) { case 100: return target(); case 10000: return 2; default: return 3; } // sparse",
            "    }",
            "    static int wide() {",
        };
        lines.AddRange(Enumerable.Range(0, 260).Select(i => $"        int v{i} = {i};"));
        lines.Add($"        return target() + {string.Join(" + ", Enumerable.Range(0, 260).Select(i => $"v{i}"))}; // widecall");
        lines.AddRange([
            "    }",
            "    public static void main(String[] args) {",
            "        int a = dense(1);",
            "        int b = sparse(100);",
            "        int c = wide();",
            "        System.out.println(a + b + c);",
            "    }",
            "}",
        ]);
        string program = string.Join("\n", lines) + "\n";
        int Line(string marker) => lines.FindIndex(line => line.Contains(marker, StringComparison.Ordinal)) + 1;

        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, program);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([
            new(1, module.Source, Line("// dense")),
            new(2, module.Source, Line("// sparse")),
            new(3, module.Source, Line("// widecall")),
        ]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        foreach (string expectedMethod in new[] { "dense", "sparse", "wide" })
        {
            JvmDebugPause pause = await NextAsync(stops, cancel);
            Assert.Equal(expectedMethod, pause.Frames[0].Method);
            var targets = await debug.StepInTargetsAsync(pause.Frames[0].Id);
            var target = Assert.Single(targets, candidate => candidate.MethodName == "target");
            await debug.StepIntoTargetAsync(target.Id);
            pause = await NextAsync(stops, cancel);
            Assert.Equal("target", pause.Frames[0].Method);
            await debug.ContinueAsync();
        }
    }

    [Fact]
    public async Task DetachLeavesTheAttachedJvmRunning()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(120) * TestRun.TimeScale);
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, DetachProgram);
        string folder = TestFolders.Create("wayfarer detach ");
        Process? target = null;
        try
        {
            string classes = Path.Combine(folder, "classes");
            Directory.CreateDirectory(classes);
            await RunToolAsync("javac", ["-g", "-d", classes, module.Source], cancel);
            int port = FreePort();
            string marker = Path.Combine(folder, "done.txt"), end = Path.Combine(folder, "end.txt");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new StringBuilder();
            target = new Process
            {
                StartInfo = new ProcessStartInfo(Tool("java"))
                {
                    ArgumentList =
                    {
                        $"-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=127.0.0.1:{port}",
                        "-cp", classes, "com.example.console.App", marker, end,
                    },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            target.OutputDataReceived += (_, args) =>
            {
                if (args.Data?.Contains("ready", StringComparison.Ordinal) == true) ready.TrySetResult();
            };
            target.ErrorDataReceived += (_, args) =>
            {
                lock (errors) errors.AppendLine(args.Data);
            };
            Assert.True(target.Start());
            target.BeginOutputReadLine();
            target.BeginErrorReadLine();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, cancel);

            await using var debug = new JvmDebugSession();
            var stops = Channel.CreateUnbounded<JvmDebugPause>();
            debug.Paused += pause => stops.Writer.TryWrite(pause);
            await debug.AttachAsync(module.Snapshot, "127.0.0.1", port,
                new Dictionary<string, int[]> { [module.Source] = [7] }, cancellationToken: cancel);
            Assert.Equal("127.0.0.1", debug.AttachedHost);
            Assert.Equal(port, debug.AttachedPort);

            JvmDebugPause pause = await NextAsync(stops, cancel);
            Assert.Equal(7, pause.Frames[0].Line);

            await debug.DetachAsync();
            Assert.True(debug.HasEnded);

            // It goes on until it is told to end, however long the attach took.
            Assert.False(target.HasExited, errors.ToString());
            await File.WriteAllTextAsync(end, "", cancel);
            await target.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromSeconds(45) * TestRun.TimeScale, cancel);
            Assert.Equal(0, target.ExitCode);
            Assert.True(File.Exists(marker), errors.ToString());
        }
        finally
        {
            if (target is { HasExited: false }) target.Kill(entireProcessTree: true);
            target?.Dispose();
            TestFolders.Delete(folder);
        }
    }

    private static string Tool(string name) =>
        Path.Combine(NewProjectTests.JdkHome(), "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static async Task RunToolAsync(string name, IEnumerable<string> arguments, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(Tool(name)) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using Process tool = Process.Start(start)!;
        string error = await tool.StandardError.ReadToEndAsync(cancel);
        await tool.WaitForExitAsync(cancel);
        Assert.True(tool.ExitCode == 0, $"{name} exited {tool.ExitCode}: {error}");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<JvmDebugPause> NextAsync(Channel<JvmDebugPause> stops, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(60) * TestRun.TimeScale);
        return await stops.Reader.ReadAsync(timeout.Token);
    }
}
