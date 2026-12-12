using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using KeymapPreset = Passenger.Editor.KeymapPreset;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Step 2b in the window: the stepping actions registered and greyed with their reasons, Run to Cursor
/// (and Force's pass and restore), Smart Step Into's popup by the keys, Show Execution Point, Detach and
/// Reattach, and Drop Frame from its action and the Frames list's menu — each against a real debugged program.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class DebugSteppingUiTests
{
    private static readonly string[] SteppingIds =
    [
        AppActions.RunToCursor, AppActions.ForceRunToCursor, AppActions.ForceStepInto, AppActions.ForceStepOver,
        AppActions.SmartStepInto, AppActions.ShowExecutionPoint, AppActions.Detach, AppActions.ReattachToProcess,
        AppActions.DropFrame,
    ];

    private const string RunProgram = """
        package com.example.console;
        public class App {
            static int helper(int x) {
                int y = x + 1;
                return y;
            }
            public static void main(String[] args) {
                int a = helper(1);

                int b = helper(2);
                int c = a + b;
                System.out.println(c);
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

    // Waits for the test to let it finish (args[1], made only once reattached and detached again), so its
    // staying alive never depends on how long the attach and detach around it take under load; the tick
    // limit is only an upper bound no run should reach.
    private const string DetachProgram = """
        package com.example.console;
        public class App {
            public static void main(String[] args) throws Exception {
                int ticks = 0;
                System.out.println("ready");
                while (ticks < 12000 && !java.nio.file.Files.exists(java.nio.file.Path.of(args[1]))) {
                    Thread.sleep(50);
                    ticks++;
                }
                System.out.println("done");
                java.nio.file.Files.writeString(java.nio.file.Path.of(args[0]), "done");
            }
        }
        """;

    [AvaloniaFact]
    public void SteppingActionsRegisteredInMenusAndKeymapsAndGreyedWithoutASession()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            var registry = window.Actions.Registry;
            foreach (string id in SteppingIds)
            {
                Assert.NotNull(registry[id]);
                Assert.NotEmpty(registry[id]!.Menus);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path == "Run");
                Assert.False(window.Actions.TryExecute(id), id);
                Assert.NotNull(registry.WhyNot(id, registry.Context()));
            }
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.RunToCursor, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.ForceRunToCursor, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.ForceStepInto, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.ForceStepOver, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.SmartStepInto, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.ShowExecutionPoint, registry.Context()));
            Assert.Contains("No paused debug session", registry.WhyNot(AppActions.DropFrame, registry.Context()));
            Assert.Contains("No debug session is running", registry.WhyNot(AppActions.Detach, registry.Context()));
            Assert.Contains(Refusals.NoFolder, registry.WhyNot(AppActions.ReattachToProcess, registry.Context()));

            Assert.Contains(window.Actions.Find("Run to Cursor"), action => action.Id == AppActions.RunToCursor);
            Assert.Contains(window.Actions.Find("Force Run to Cursor"), action => action.Id == AppActions.ForceRunToCursor);
            Assert.Contains(window.Actions.Find("Smart Step Into"), action => action.Id == AppActions.SmartStepInto);
            Assert.Contains(window.Actions.Find("Show Execution Point"), action => action.Id == AppActions.ShowExecutionPoint);
            Assert.Contains(window.Actions.Find("Detach"), action => action.Id == AppActions.Detach);
            Assert.Contains(window.Actions.Find("Drop Frame"), action => action.Id == AppActions.DropFrame);

            foreach (KeymapPreset preset in new[] { KeymapPreset.IntelliJ, KeymapPreset.VisualStudio, KeymapPreset.Emacs })
            {
                var keys = AppActions.Keymap(preset, new Dictionary<string, string[]>());
                Assert.NotEmpty(keys.ShortcutsFor(AppActions.ForceRunToCursor));
                Assert.NotEmpty(keys.ShortcutsFor(AppActions.ForceStepInto));
                Assert.NotEmpty(keys.ShortcutsFor(AppActions.ForceStepOver));
            }
            var intellij = AppActions.Keymap(KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
            Assert.NotEmpty(intellij.ShortcutsFor(AppActions.SmartStepInto));
            Assert.NotEmpty(intellij.ShortcutsFor(AppActions.RunToCursor));
            Assert.NotEmpty(intellij.ShortcutsFor(AppActions.ShowExecutionPoint));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RunToCursorRefusesCodeLessLinesAndForcePassesOtherBreakpoints()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, RunProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 7, cancel);
            var model = window.Breakpoints.Model;
            Assert.Equal(8, session.LastPause!.Frames[0].Line);

            // A line with no code at or after it (the class's closing brace): refused, still paused where it was,
            // the temporary point gone.
            window.Editor.GoTo(new Passenger.Text.TextPosition(13, 0));
            int stops = session.DebugStopCount;
            Assert.True(window.Actions.TryExecute(AppActions.RunToCursor));
            await Until(() => window.StatusText?.Contains("Cannot run to line 14", StringComparison.Ordinal) == true, "the refusal");
            Assert.Contains("Cannot run to line 14", window.DebugTool.Console.Text, StringComparison.Ordinal);
            Assert.True(session.IsPaused);
            Assert.Equal(stops, session.DebugStopCount);
            Assert.Equal(8, session.LastPause!.Frames[0].Line);
            Assert.DoesNotContain(model.All.OfType<LineBreakpoint>(), point => point.Temporary);

            // A blank line (line 9): the adapter would relocate the point to line 10, but no code
            // stands on line 9, so the run is refused there too and nothing resumes.
            window.Editor.GoTo(new Passenger.Text.TextPosition(8, 0));
            stops = session.DebugStopCount;
            Assert.True(window.Actions.TryExecute(AppActions.RunToCursor));
            await Until(() => window.StatusText?.Contains("Cannot run to line 9: No executable code at line 9", StringComparison.Ordinal) == true, "the blank-line refusal");
            Assert.Contains("Cannot run to line 9", window.DebugTool.Console.Text, StringComparison.Ordinal);
            Assert.True(session.IsPaused);
            Assert.Equal(stops, session.DebugStopCount);
            Assert.Equal(8, session.LastPause!.Frames[0].Line);
            Assert.DoesNotContain(model.All.OfType<LineBreakpoint>(), point => point.Temporary);

            // A valid line: the run stops at the person's breakpoint on the way, and the temporary point is gone.
            model.Add(new LineBreakpoint(module.Source, 3));
            await session.SendingBreakpoints;
            window.Editor.GoTo(new Passenger.Text.TextPosition(10, 0));
            Assert.True(window.Actions.TryExecute(AppActions.RunToCursor));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "the interim breakpoint");
            Assert.Equal(4, session.LastPause!.Frames[0].Line);
            Assert.DoesNotContain(model.All.OfType<LineBreakpoint>(), point => point.Temporary);
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "the second call's breakpoint");
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
            Assert.Contains("5", window.DebugTool.Console.Text, StringComparison.Ordinal);

            // Force: the person's breakpoint on the way is passed, then back in force at the stop.
            Assert.True(window.Actions.TryExecute(EditorActions.Debug));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Line == 8, "the breakpoint again");
            window.Editor.GoTo(new Passenger.Text.TextPosition(9, 0));
            Assert.True(window.Actions.TryExecute(AppActions.ForceRunToCursor));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "main" && session.LastPause!.Frames[0].Line == 10, "the forced stop");
            Assert.DoesNotContain(model.All.OfType<LineBreakpoint>(), point => point.Temporary);
            Assert.False(model.Muted);
            Assert.Contains(model.In(module.Source), point => point.Line == 3 && point.Enabled);
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "the restored breakpoint");
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end again");
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SmartStepIntoPopupChoosesByKeyboardAndEscapeCancels()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, SmartProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        string? picture = null;
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 12, cancel);
            Assert.Equal(13, session.LastPause!.Frames[0].Line);
            Assert.True(session.Debugger!.CanSmartStepInto, "the test JDK offers Smart Step Into");
            Assert.True(window.Actions[AppActions.SmartStepInto].Available());

            // Without bytecode inspection the action says why it cannot run.
            var bytecodes = typeof(JvmDebugSession).GetProperty(nameof(JvmDebugSession.CanGetBytecodes))!;
            bytecodes.SetValue(session.Debugger, false);
            try
            {
                Assert.False(window.Actions[AppActions.SmartStepInto].Available());
                Assert.Contains("bytecode", window.Actions.Registry.WhyNot(AppActions.SmartStepInto, window.Actions.Registry.Context()), StringComparison.Ordinal);
            }
            finally { bytecodes.SetValue(session.Debugger, true); }

            Assert.True(window.Actions.TryExecute(AppActions.SmartStepInto));
            await Until(() => window.SmartStepIntoShown is not null, "the Smart Step Into popup");
            var popup = window.SmartStepIntoShown!;
            Assert.Equal(["first", "second", "combine"], popup.Targets.Select(target => target.MethodName));
            Assert.Equal("first", popup.SelectedTarget!.MethodName);

            // A rendered frame of the open popup, in scratch space only.
            picture = Path.Combine(Path.GetTempPath(), $"wayfarer-smartstep-{Guid.NewGuid():N}.png");
            window.Width = 1200;
            window.Height = 800;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using (var image = window.CaptureRenderedFrame())
            {
                Assert.NotNull(image);
                image!.Save(picture, PngBitmapEncoderOptions.Default);
            }
            Assert.True(new FileInfo(picture).Length > 0);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Until(() => window.SmartStepIntoShown is null, "the popup given up");
            Assert.True(session.IsPaused);
            Assert.Equal(13, session.LastPause!.Frames[0].Line);

            Assert.True(window.Actions.TryExecute(AppActions.SmartStepInto));
            await Until(() => window.SmartStepIntoShown is not null, "the popup again");
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal("second", window.SmartStepIntoShown!.SelectedTarget!.MethodName);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "second", "the chosen call");
            Assert.Equal(7, session.LastPause!.Frames[0].Line);
            Assert.Null(window.SmartStepIntoShown);
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
            if (picture is not null && File.Exists(picture)) File.Delete(picture);
        }
    }

    [AvaloniaFact]
    public async Task ShowExecutionPointRevealsTheStoppedLine()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, RunProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 7, cancel);
            Assert.Equal(8, session.LastPause!.Frames[0].Line);
            string other = Path.Combine(module.Root, "Other.java");
            File.WriteAllText(other, "class Other {}\n");
            window.OpenSource(other);
            Assert.Equal(other, window.SourcePath);
            Assert.True(window.Actions.TryExecute(AppActions.ShowExecutionPoint));
            Assert.Equal(module.Source, window.SourcePath);
            Assert.Equal(7, window.Editor.CaretPosition.Line);
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ForceStepsAndDropFrameFromActionAndFramesMenu()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, DropProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 7, cancel);
            Assert.Equal("main", session.LastPause!.Frames[0].Method);

            // One frame only: the bottom frame cannot be dropped; Detach is for attached sessions.
            Assert.False(window.Actions[AppActions.DropFrame].Available());
            Assert.Contains("bottom frame", window.Actions.Registry.WhyNot(AppActions.DropFrame, window.Actions.Registry.Context()), StringComparison.Ordinal);
            Assert.False(window.Actions[AppActions.Detach].Available());
            Assert.Contains("only available for an attached", window.Actions.Registry.WhyNot(AppActions.Detach, window.Actions.Registry.Context()), StringComparison.Ordinal);

            Assert.True(window.Actions.TryExecute(EditorActions.StepInto));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "into the helper");
            Assert.Equal(2, session.LastPause!.Frames.Count);
            Assert.True(session.Debugger!.CanPopFrames, "the test JDK pops frames");
            Assert.True(window.Actions[AppActions.DropFrame].Available());

            // The Frames list's menu: Drop Frame on the chosen frame.
            var frames = window.DebugTool.FrameList;
            var menu = Assert.IsType<ContextMenu>(frames.ContextMenu);
            menu.Open(frames);
            Dispatcher.UIThread.RunJobs();
            var item = menu.Items.OfType<MenuItem>().Single(candidate => (string?)candidate.Header == "Drop Frame");
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            await Until(() => session.IsPaused && session.LastPause!.Reason == "restart", "the restart stop");
            Assert.Equal("main", session.LastPause!.Frames[0].Method);
            Assert.Equal(8, session.LastPause!.Frames[0].Line);

            // The action drops the chosen frame the same way.
            Assert.True(window.Actions.TryExecute(EditorActions.StepInto));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "into the helper again");
            Assert.True(window.Actions.TryExecute(AppActions.DropFrame));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "main" && session.LastPause!.Frames[0].Line == 8, "back at the call site");
            Assert.True(window.Actions.TryExecute(EditorActions.StepInto));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "into the helper once more");
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
            Assert.Contains("5", window.DebugTool.Console.Text, StringComparison.Ordinal);
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ForceStepIntoEntersJavaClassesAndForceStepOverPassesBreakpoints()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ForceIntoProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 7, cancel);
            Assert.True(window.Actions.TryExecute(AppActions.ForceStepInto));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Type == "java.lang.Integer", "into Integer.parseInt");
            Assert.Equal("parseInt", session.LastPause!.Frames[0].Method);
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }

        await using var overModule = await JvmConsoleDebugTests.Module.CreateAsync(cancel, RunProgram);
        var overWindow = EditorApplication.CreateWindow(null);
        overWindow.KeptStateRoot = Path.Combine(overModule.Root, "state");
        overWindow.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(overWindow, overModule, breakpointLine: 7, cancel);
            overWindow.Breakpoints.Model.Add(new LineBreakpoint(overModule.Source, 3));
            await session.SendingBreakpoints;
            Assert.True(overWindow.Actions.TryExecute(AppActions.ForceStepOver));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "main" && session.LastPause!.Frames[0].Line == 10, "over the first call");
            Assert.True(overWindow.Actions.TryExecute(EditorActions.Continue));
            await Until(() => session.IsPaused && session.LastPause!.Frames[0].Method == "helper", "the breakpoint restored");
            Assert.True(overWindow.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
        }
        finally
        {
            if (overWindow.Session != null) await overWindow.Session.CancelAsync();
            overWindow.Close();
        }
    }

    private const string TwoThreadsProgram = """
        package com.example.console;
        public class App {
            static volatile boolean done;
            static void loop() {
                int n = 0;
                while (!done) {
                    n++;
                }
                System.out.println(n);
            }
            static int helperMain() {
                int y = 5;
                return y;
            }
            public static void main(String[] args) throws Exception {
                Thread t = new Thread(() -> loop());
                t.start();
                Thread.sleep(150);
                int a = helperMain();
                System.out.println(a);
            }
        }
        """;

    [AvaloniaFact]
    public async Task DropFrameAfterSwitchingThreadsDropsTheDisplayedThreadsFrame()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, TwoThreadsProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 11, cancel);
            Assert.Equal("helperMain", session.LastPause!.Frames[0].Method);
            Assert.Equal(12, session.LastPause!.Frames[0].Line);
            long mainThread = session.LastPause.ThreadId;
            JvmDebugFrame staleMainFrame = session.LastPause.Frames[0];

            // Switch the displayed thread to the worker spinning in loop().
            JvmDebugThread worker = Assert.Single(window.DebugTool.Threads,
                thread => thread.Id != mainThread && thread.Name.StartsWith("Thread-", StringComparison.Ordinal));
            window.DebugTool.ThreadList.SelectedItem = worker;
            await Until(() => window.DebugTool.DisplayedThread?.Id == worker.Id &&
                window.DebugTool.DisplayedFrames.Any(frame => frame.Method == "loop"), "the worker's frames", window, cancel);
            Assert.True(window.Actions[AppActions.DropFrame].Available());

            // The main thread's (now stale) frame is refused, not dropped in the worker frame's place.
            int stops = session.DebugStopCount;
            await window.DropFrameAsync(staleMainFrame);
            Assert.Contains("no longer displayed", window.StatusText, StringComparison.Ordinal);
            Assert.True(session.IsPaused);
            Assert.Equal(stops, session.DebugStopCount);
            Assert.Equal(worker.Id, window.DebugTool.DisplayedThread!.Id);

            // Drop Frame on the displayed worker frame rewinds the worker, to its call site.
            Assert.True(window.Actions.TryExecute(AppActions.DropFrame));
            await Until(() => session.IsPaused && session.LastPause!.Reason == "restart" &&
                session.LastPause.ThreadId == worker.Id, "the worker's restart", window, cancel);
            Assert.DoesNotContain(session.LastPause!.Frames, frame => frame.Method == "helperMain");
            Assert.StartsWith("lambda$", session.LastPause!.Frames[0].Method, StringComparison.Ordinal);

            // The main thread was never touched: back on it, helperMain still stands.
            JvmDebugThread main = Assert.Single(window.DebugTool.Threads, thread => thread.Id == mainThread);
            window.DebugTool.ThreadList.SelectedItem = main;
            await Until(() => window.DebugTool.DisplayedThread?.Id == mainThread &&
                window.DebugTool.DisplayedFrames.Any(frame => frame.Method == "helperMain"), "the main thread's frames", window, cancel);
            Assert.Equal("helperMain", window.DebugTool.DisplayedFrames[0].Method);

            // Let the worker out of its loop and the program finish.
            await window.DebugTool.EvaluateAsync("done = true");
            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end", window, cancel);
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task McpSmartStepWithUnknownTargetAndRejectedDropFailImmediately()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, SmartProgram);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            ProjectSession session = await OpenPausedAsync(window, module, breakpointLine: 12, cancel);
            Assert.Equal(13, session.LastPause!.Frames[0].Line);
            var tools = new WayfarerTools(window);
            int stops = session.DebugStopCount;

            // An unknown Smart Step Into target is the adapter's refusal at once, not a timed-out
            // wait that hands back the unchanged pause as if the step had happened.
            var smart = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(
                () => tools.DebugStep(kind: "smart", waitSeconds: 5, targetId: 999, cancel: cancel));
            Assert.Contains("no longer available", smart.Message, StringComparison.Ordinal);
            Assert.True(session.IsPaused);
            Assert.Equal(stops, session.DebugStopCount);
            Assert.Equal(13, session.LastPause!.Frames[0].Line);

            // Dropping the only (bottom) frame is refused at once too, still paused where it was.
            var drop = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(
                () => tools.DebugStep(kind: "drop", waitSeconds: 5, cancel: cancel));
            Assert.Contains("bottom frame cannot be dropped", drop.Message, StringComparison.Ordinal);
            Assert.True(session.IsPaused);
            Assert.Equal(stops, session.DebugStopCount);
            Assert.Equal(13, session.LastPause!.Frames[0].Line);

            Assert.True(window.Actions.TryExecute(EditorActions.Continue));
            await Until(() => !session.IsRunning, "the program to end");
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DetachLeavesTheTargetRunningAndReattachGoesBack()
    {
        CancellationToken cancel = Limit();
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, DetachProgram);
        string folder = Directory.CreateTempSubdirectory("wayfarer detach ui ").FullName;
        Process? target = null;
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            string classes = Path.Combine(folder, "classes");
            Directory.CreateDirectory(classes);
            await RunToolAsync("javac", ["-g", "-d", classes, module.Source], cancel);
            int port = FreePort();
            string marker = Path.Combine(folder, "done.txt");
            string go = Path.Combine(folder, "go.txt");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            target = new Process
            {
                StartInfo = new ProcessStartInfo(Tool("java"))
                {
                    ArgumentList =
                    {
                        $"-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=127.0.0.1:{port}",
                        "-cp", classes, "com.example.console.App", marker, go,
                    },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            target.OutputDataReceived += (_, args) =>
            {
                if (args.Data?.Contains("ready", StringComparison.Ordinal) == true) ready.TrySetResult();
            };
            Assert.True(target.Start());
            target.BeginOutputReadLine();
            target.BeginErrorReadLine();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel);

            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            ProjectSession session = window.Session!;
            window.OpenSource(module.Source);
            Assert.False(window.Actions[AppActions.ReattachToProcess].Available());
            Assert.Contains("No previous attach target", window.Actions.Registry.WhyNot(AppActions.ReattachToProcess, window.Actions.Registry.Context()), StringComparison.Ordinal);

            window.AttachPrompt = () => Task.FromResult<JdwpAttachTarget?>(new JdwpAttachTarget("127.0.0.1", port));
            Assert.True(window.Actions.TryExecute(EditorActions.DebugAttach));
            await Until(() => session.IsAttachedDebug && session.IsDebugReady, "attached");
            Assert.Equal(("127.0.0.1", port), session.LastAttachTarget!.Value);
            Assert.True(window.Actions[AppActions.Detach].Available());

            Assert.True(window.Actions.TryExecute(AppActions.Detach));
            await Until(() => !session.IsRunning, "detached");
            Assert.False(target.HasExited);
            Assert.True(window.Actions[AppActions.ReattachToProcess].Available());

            Assert.True(window.Actions.TryExecute(AppActions.ReattachToProcess));
            await Until(() => session.IsAttachedDebug && session.IsDebugReady, "reattached");
            Assert.True(window.Actions.TryExecute(AppActions.Detach));
            await Until(() => !session.IsRunning, "detached again");
            Assert.False(target.HasExited);

            File.WriteAllText(go, "go");
            await target.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromMinutes(2), cancel);
            Assert.Equal(0, target.ExitCode);
            Assert.True(File.Exists(marker));
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
            if (target is { HasExited: false }) target.Kill(entireProcessTree: true);
            target?.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static CancellationToken Limit()
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        return limit.Token;
    }

    /// <summary>Opens the module, stops at a breakpoint on the 1-based <paramref name="breakpointLine"/>.</summary>
    private static async Task<ProjectSession> OpenPausedAsync(EditorWindow window, JvmConsoleDebugTests.Module module,
        int breakpointLine, CancellationToken cancel)
    {
        await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
        ProjectSession session = window.Session!;
        window.OpenSource(module.Source);
        window.Editor.GoTo(new Passenger.Text.TextPosition(breakpointLine, 0));
        Assert.True(window.Actions.TryExecute(EditorActions.ToggleBreakpoint));
        Assert.True(window.Actions.TryExecute(EditorActions.Debug));
        await Until(() => session.IsPaused, "the breakpoint", window, cancel);
        return session;
    }

    private static async Task Until(Func<bool> condition, string what, EditorWindow? window = null, CancellationToken cancel = default)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromMinutes(2))
        {
            await Task.Delay(30, cancel);
        }
        Assert.True(condition(), window is null
            ? $"Waiting for {what}"
            : $"Waiting for {what}: {window.DebugTool.Status}\n{window.DebugTool.Console.Text}");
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
}
