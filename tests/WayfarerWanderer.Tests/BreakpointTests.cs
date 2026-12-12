using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Avalonia.Headless.XUnit;
using Passenger.Text;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

[Collection(JvmTrustCollection.Name)]
public sealed class BreakpointTests
{
    [Fact]
    public void KeymapsIncludeBreakpointCommands()
    {
        foreach (var preset in Enum.GetValues<Passenger.Editor.KeymapPreset>())
        {
            var keys = AppActions.Keymap(preset, new Dictionary<string, string[]>());
            foreach (var id in new[] { AppActions.ToggleBreakpoint, AppActions.MuteBreakpoints, AppActions.ViewBreakpoints,
                AppActions.ToggleTemporaryBreakpoint, AppActions.ToggleBreakpointEnabled, AppActions.RemoveAllBreakpoints,
                AppActions.ToggleMethodBreakpoint, AppActions.BreakpointsImport, AppActions.BreakpointsExport })
                Assert.NotEmpty(keys.ShortcutsFor(id));
        }
    }

    [AvaloniaFact]
    public void NamedPointsWithDistinctConditionsSurviveRestoreAndRepeatedImport()
    {
        var model = new Breakpoints();
        model.Add(new MethodBreakpoint("demo.App.visit") { Condition = "i == 1" });
        model.Add(new MethodBreakpoint("demo.App.visit") { Condition = "i == 2" });
        model.Add(new ExceptionBreakpoint("Any exception") { LogMessage = "first" });
        model.Add(new ExceptionBreakpoint("Any exception") { LogMessage = "second" });
        var saved = model.Capture();
        model.Restore(saved);
        Assert.Equal(0, model.Import(saved));
        Assert.Equal(["i == 1", "i == 2", "first", "second"], model.All.Select(p => p.Condition ?? p.LogMessage));
    }

    [AvaloniaFact]
    public void EditsCancelApplyAndRender()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Width = 1080;
        window.Height = 720;
        window.Show();
        try
        {
            var actions = window.Actions.Registry;
            foreach (string id in new[] { AppActions.EditBreakpoint, AppActions.ToggleBreakpointEnabled,
                AppActions.ToggleMethodBreakpoint, AppActions.ToggleTemporaryBreakpoint, AppActions.RemoveAllBreakpoints,
                AppActions.BreakpointsExport, AppActions.MuteBreakpoints })
            {
                Assert.NotEmpty(actions[id]!.Menus);
                Assert.NotNull(actions.WhyNot(id, actions.Context()));
            }
            string path = Path.Combine(folder, "App.kt");
            File.WriteAllText(path, "fun main() { println(42) }");
            window.OpenSource(path);
            Assert.True(window.Actions.TryExecute(AppActions.ToggleBreakpoint));
            var model = window.Breakpoints.Model;
            var point = Assert.Single(model.In(path));
            Assert.True(window.Actions.TryExecute(AppActions.EditBreakpoint));
            var popup = Assert.IsType<BreakpointPopup>(window.SearchShown);
            popup.Properties.Condition.Text = "n > 0";
            Picture(window, "breakpoint-popup");
            Assert.True(popup.Properties.Condition.IsFocused);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.SearchShown);
            Assert.Null(point.Condition);
            Assert.True(window.Actions.TryExecute(AppActions.EditBreakpoint));
            Assert.IsType<BreakpointPopup>(window.SearchShown).Properties.Condition.Text = "n > 0";
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("n > 0", point.Condition);
            Assert.True(window.Actions.TryExecute(AppActions.MuteBreakpoints));
            Assert.Equal("Muted", point.Status);
            Assert.True(window.Actions.TryExecute(AppActions.MuteBreakpoints));
            model.Add(new MethodBreakpoint("demo.App.main"));
            var thrown = new ExceptionBreakpoint("java.lang.IllegalArgumentException");
            model.Add(thrown);
            var dialog = new BreakpointsWindow(window, thrown);
            dialog.Show(window);
            try
            {
                Picture(dialog, "breakpoints-dialog");
                var fields = dialog.GetLogicalDescendants().OfType<BreakpointProperties>().Single();
                fields.Condition.Text = "pending edit";
                model.Muted = true;
                Assert.Same(fields, dialog.GetLogicalDescendants().OfType<BreakpointProperties>().Single());
                Assert.Equal("pending edit", fields.Condition.Text);
            }
            finally { dialog.Close(); }
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, true);
        }

        static void Picture(Window window, string name)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var image = window.CaptureRenderedFrame();
            Assert.NotNull(image);
            string output = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") ??
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../test-results"));
            Directory.CreateDirectory(output);
            image.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
        }
    }

    [AvaloniaFact]
    public void FollowsEditsAndRestoresFolder()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(folder, "App.java");
            var model = new Breakpoints();
            model.Keep(folder);
            TextDocument doc = new("one\ntwo\nthree");
            model.Attach(path, doc);
            doc.Changed += (_, e) => model.Follow(path, e);
            LineBreakpoint point = new(path, 1) { Condition = "n > 1", Temporary = true };
            model.Add(point);
            Assert.Equal(2, Assert.Single(model.ForDebugger()).Line);
            doc.Edit([new(0, 0, "zero\n")], SelectionSet.Single(0), SelectionSet.Single(5));
            Assert.Equal(2, point.Line);
            Assert.Equal(2, Assert.Single(model.ForDebugger()).Line);
            model.Report(new JvmBinding(point.Key, true, 2));
            Assert.Equal(2, point.Shown);
            model.Report(null);
            Assert.Equal(3, Assert.Single(model.ForDebugger()).Line);
            model.Flush();
            var reopened = new Breakpoints();
            reopened.Keep(folder);
            var copy = Assert.Single(reopened.In(path));
            Assert.Equal((2, "n > 1"), (copy.Line, copy.Condition));
            reopened.Hit(copy.Key);
            Assert.Empty(reopened.All);
            reopened.Flush();
            doc.Edit([new(9, 4, "")], SelectionSet.Single(9), SelectionSet.Single(9));
            Assert.Empty(model.All);
            model.Flush();
        }
        finally { Directory.Delete(folder, true); }
    }

    [AvaloniaFact]
    public async Task TemporaryHitAndMuteUpdateTheRunningJvm()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        var cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel);
        var window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(module.Root, "state");
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            var session = window.Session!;
            window.OpenSource(module.Source);
            var model = session.Breakpoints;
            var once = new LineBreakpoint(module.Source, 11) { Temporary = true, Condition = "answer == 42" };
            model.Add(once);
            model.Add(new LineBreakpoint(module.Source, 10) { LogMessage = "answer={answer}", Suspend = false });
            model.Add(new MethodBreakpoint("com.example.console.App.greet"));
            Task running = session.DebugAsync(module.Launch(), useGiven: true);
            await session.WaitForDebugStopOrEndAsync(0, TimeSpan.FromSeconds(45), cancel);
            Assert.True(session.IsPaused, window.DebugTool.Status);
            Assert.DoesNotContain(once, model.All);
            Assert.Contains("answer=42", window.DebugTool.Console.Text);
            model.Muted = true;
            await session.SendingBreakpoints;
            model.Muted = false;
            await session.SendingBreakpoints;
            await session.ResumeAsync(d => d.ContinueAsync());
            await session.WaitForDebugStopOrEndAsync(1, TimeSpan.FromSeconds(15), cancel);
            Assert.EndsWith(".greet", session.LastPause!.Frames[0].Name);
            model.Add(new LineBreakpoint(module.Source, 12));
            model.Muted = true;
            await session.SendingBreakpoints;
            await session.ResumeAsync(d => d.ContinueAsync());
            await session.WaitForDebugStopOrEndAsync(2, TimeSpan.FromSeconds(15), cancel);
            Assert.False(session.IsPaused);
            await running.WaitAsync(cancel);
            await window.OpenWorkspaceAsync(module.Snapshot.Root, cancel);
            Assert.Equal(3, window.Breakpoints.Model.All.Count);
            Assert.False(window.Breakpoints.Model.Muted);
        }
        finally
        {
            if (window.Session != null) await window.Session.CancelAsync();
            window.Close();
        }
    }

    [Fact]
    public async Task ClassLoadedByConditionBindsBeforeResume()
    {
        const string program = """
            package com.example.console;
            public class App {
                static class Late {
                    static int value() {
                        return 42;
                    }
                }
                static boolean load() { return Late.value() == 42; }
                public static void main(String[] args) {
                    int n = 1;
                    System.out.println(Late.value() + n);
                }
            }
            """;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, program);
        await using var debug = new JvmDebugSession();
        var pauses = Channel.CreateUnbounded<JvmDebugPause>();
        ConcurrentQueue<JvmBinding> bindings = new();
        ConcurrentQueue<int> hits = new();
        debug.Paused += p => pauses.Writer.TryWrite(p);
        debug.Binding += bindings.Enqueue;
        debug.Hit += hits.Enqueue;
        await debug.ConfigureAsync([
            new(1, module.Source, 10, Condition: "load()", LogMessage: "loaded", Temporary: true),
            new(2, module.Source, 5),
            new(3, Name: "com.example.console.App$Late.value()", Exit: true, HitCondition: "==1"),
        ]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
        var first = await pauses.Reader.ReadAsync(cancel);
        Assert.Equal(5, first.Frames[0].Line);
        Assert.Contains(bindings, b => b is { Id: 2, Verified: true, Line: 5 });
        Assert.DoesNotContain(bindings, b => b.Id == 2 && b.Message?.StartsWith("No executable", StringComparison.Ordinal) == true);
        Assert.Contains(1, hits);
        Assert.Contains(2, hits);
        Assert.Contains(3, hits);
        await debug.ContinueAsync();
        var exit = await pauses.Reader.ReadAsync(cancel);
        Assert.EndsWith("Late.value", exit.Frames[0].Name);
        Assert.Equal(2, hits.Count(id => id == 3));
        await debug.ContinueAsync();
    }

    [AvaloniaFact]
    public void DeletingWithLeadingNewlineAndReplacingWholeLinesRemoveTheirPoints()
    {
        const string path = "App.java";
        TextDocument doc = new("one\ntwo\nthree\nfour");
        var model = new Breakpoints();
        model.Attach(path, doc);
        doc.Changed += (_, e) => model.Follow(path, e);
        for (int i = 0; i < 4; i++) model.Add(new LineBreakpoint(path, i));
        var last = model.All.Last();
        doc.Edit([new(3, 4, "")], SelectionSet.Single(3), SelectionSet.Single(3));
        Assert.Equal([0, 1, 2], model.In(path).Select(p => p.Line));
        doc.Edit([new(0, 10, "new\n")], SelectionSet.Single(0), SelectionSet.Single(4));
        Assert.Same(last, Assert.Single(model.All));
        Assert.Equal(1, Assert.Single(model.In(path)).Line);
    }

    [Fact]
    public async Task StepOverKeepsItsFrameAndPendingTypesBindAfterLoading()
    {
        const string program = """
            package com.example.console;
            public class App {
                static void visit(String name) {
                    int i = name.length();
                    System.out.println(i);
                }
                public static void main(String[] args) {
                    visit("first");
                    for (int i = 0; i < 4; i++) visit("again");
                    Late.run();
                }
                static class Late {
                    static void run() {
                        System.out.println("late");
                        throw new NestedException();
                    }
                }
                static class NestedException extends RuntimeException {}
            }
            """;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        var cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, program);
        await using var debug = new JvmDebugSession();
        var pauses = Channel.CreateUnbounded<JvmDebugPause>();
        ConcurrentQueue<JvmBinding> bindings = new();
        debug.Paused += p => pauses.Writer.TryWrite(p);
        debug.Binding += bindings.Enqueue;
        JvmBreakpoint[] points = [
            new(1, module.Source, 8, Temporary: true),
            new(2, module.Source, 4, Condition: "name.equals(\"never\")"),
            new(3, module.Source, 13),
            new(4, module.Source, 5, HitCondition: ">=100"),
            new(5, Name: "com.example.console.App.NestedException", Exception: true)
        ];
        await debug.ConfigureAsync(points);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
        Assert.Equal(8, (await pauses.Reader.ReadAsync(cancel)).Frames[0].Line);
        Assert.DoesNotContain(bindings, b => b.Id == 3 && b.Message?.StartsWith("No executable", StringComparison.Ordinal) == true);
        await debug.StepOverAsync();
        Assert.Equal(9, (await pauses.Reader.ReadAsync(cancel)).Frames[0].Line);
        points[3] = points[3] with { HitCondition = "==1" };
        await debug.ConfigureAsync(points[1..]);
        await debug.ContinueAsync();
        Assert.Equal(5, (await pauses.Reader.ReadAsync(cancel)).Frames[0].Line);
        await debug.ContinueAsync();
        Assert.Equal(14, (await pauses.Reader.ReadAsync(cancel)).Frames[0].Line);
        await debug.ContinueAsync();
        Assert.Equal("exception", (await pauses.Reader.ReadAsync(cancel)).Reason);
        await debug.ContinueAsync();
    }

    [Fact]
    public async Task JdiFiltersCountsLogsAndStops()
    {
        const string program = """
            package com.example.console;
            public class App {
                static void visit(int i) {
                    // bind below
                    int j = i + 1;
                    j++;
                    j++;
                    j++;
                    j++;
                    j++;
                    j++;
                }
                public static void main(String[] args) {
                    for (int i = 1; i <= 4; i++) visit(i);
                    try { throw new IllegalArgumentException("caught"); } catch (IllegalArgumentException ignored) {}
                    throw new IllegalStateException("uncaught");
                }
            }
            """;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        var cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, program);
        string file = module.Source;
        await using var debug = new JvmDebugSession();
        var pauses = Channel.CreateUnbounded<JvmDebugPause>();
        ConcurrentQueue<string> output = new();
        ConcurrentQueue<JvmBinding> bindings = new();
        ConcurrentQueue<int> hits = new();
        debug.ConsoleOutput += output.Enqueue;
        debug.Binding += bindings.Enqueue;
        debug.Hit += hits.Enqueue;
        debug.Paused += p => pauses.Writer.TryWrite(p);
        await debug.ConfigureAsync([
            new(1, file, 4, Condition: "i >= 2", Temporary: true),
            new(2, file, 6, HitCondition: "2", LogMessage: "plain {i} {j}", Suspend: false),
            new(3, file, 7, HitCondition: "==3", LogMessage: "equal {i}", Suspend: false),
            new(4, file, 8, HitCondition: ">=3", LogMessage: "atleast {i}", Suspend: false),
            new(5, file, 9, HitCondition: "%2", LogMessage: "even {i}", Suspend: false),
            new(6, file, 10, Condition: "false"),
            new(7, file, 11, Condition: "missing", HitCondition: "4"),
            new(8, Name: "com.example.console.App.visit(int)", HitCondition: "1"),
            new(9, Name: "java.lang.IllegalArgumentException", Exception: true, Uncaught: false, ClassFilter: "com.example.console.*"),
            new(10, Name: "java.lang.IllegalStateException", Exception: true, Caught: false),
        ]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
        foreach (int id in new[] { 8, 1, 7, 9, 10 })
        {
            var pause = await pauses.Reader.ReadAsync(cancel);
            Assert.True(hits.TryDequeue(out int hit));
            Assert.Equal(id, hit);
            if (id == 1) Assert.Equal(5, pause.Frames[0].Line);
            if (id >= 9)
            {
                Assert.Equal("exception", pause.Reason);
                Assert.Equal(id == 9 ? "java.lang.IllegalArgumentException: caught" : "java.lang.IllegalStateException: uncaught", pause.Exception);
            }
            await debug.ContinueAsync();
        }
        Assert.Contains(bindings, b => b is { Id: 1, Verified: true, Line: 5 });
        Assert.Collection(output, s => Assert.Contains("plain 2 3", s), s => Assert.Contains("even 2", s),
            s => Assert.Contains("equal 3", s), s => Assert.Contains("atleast 3", s),
            s => Assert.Contains("atleast 4", s), s => Assert.Contains("even 4", s), s => Assert.Contains("missing", s));
    }
}
