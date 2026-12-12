using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Debugging;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Step 7b's settings really working: the Debugger page's step filters (sent to a live adapter, and
/// the defaults the adapter starts with), whether a condition's error stops, the method breakpoint warning;
/// the Unit Tests page's toggles, two-way with the Tests window; Editor's Saving page (autosave on leaving and
/// when idle, its skips, no reformat, the final line break); and Editor's Code Style page's Java formatter
/// choice, as JDT LS is given it, including its fallback.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class NewSettingsTests
{
    private const string ParseProgram = """
        package com.example.console;
        public class App {
            public static void main(String[] args) {
                int a = Integer.parseInt("1");
                int b = Integer.parseInt("2");
                System.out.println(a + b);
            }
        }
        """;

    private const string VisitProgram = """
        package com.example.console;
        public class App {
            static void visit(int i) {
                int j = i + 1;
                System.out.println(j);
            }
            public static void main(String[] args) {
                visit(1);
                visit(2);
                System.out.println("done");
            }
        }
        """;

    // The step filters.

    [Fact]
    public void StepFilterDefaultsAreTheAdapters()
    {
        string root = RepositoryRoot();
        string adapter = File.ReadAllText(Path.Combine(root, "src", "WayfarerWanderer.Jvm", "Debug", "WayfarerDebugAdapter.java"));
        Match list = Regex.Match(adapter, "List\\.of\\(([^)]*)\\)");
        Assert.True(list.Success, "the adapter's step filter list was not found");
        string[] adapterDefaults = [.. Regex.Matches(list.Groups[1].Value, "\"([^\"]*)\"").Select(m => m.Groups[1].Value)];
        Assert.Equal(JvmStepFilters.Defaults, adapterDefaults);
        Assert.Equal(["java.*", "javax.*", "jdk.*", "sun.*", "com.sun.*", "kotlin.jvm.internal.*"], JvmStepFilters.Defaults);
    }

    [Fact]
    public void StepFilterPatternsAreCheckedAsClassNamesWithOneStarAtAnEnd()
    {
        foreach (string valid in new[] { "java.*", "com.example.*", "*Impl", "com.example.App", "*", "a_B.$C.*" })
        {
            Assert.True(JvmStepFilters.IsValid(valid), valid);
        }
        foreach (string invalid in new[] { "", " ", "java.**", "java.*.x", "9bad.*", "java..*", ".java.*", "java.", "java.*tail", "java.**x", "java/x.*" })
        {
            Assert.False(JvmStepFilters.IsValid(invalid), invalid);
            Assert.NotNull(JvmStepFilters.WhyNot(invalid));
        }
    }

    [Fact]
    public void HandWrittenBadStepFiltersAreClampedAwayAndAnEmptyListStaysEmpty()
    {
        AppSettings clamped = new AppSettings
        {
            StepFilters = ["java.*", "java.*.x*", "", "9bad.*", " com.example.* ", "java.*"],
        }.Clamped();
        Assert.Equal(["java.*", "com.example.*"], clamped.StepFilters);

        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(
            """{"stepFilters": ["sun.*", "no good"] }""", StateFile.Options)!.Clamped();
        Assert.Equal(["sun.*"], loaded.StepFilters);

        AppSettings defaults = JsonSerializer.Deserialize<AppSettings>("""{"stepFilters": null}""", StateFile.Options)!.Clamped();
        Assert.Equal(JvmStepFilters.Defaults, defaults.StepFilters);

        AppSettings empty = JsonSerializer.Deserialize<AppSettings>("""{"stepFilters": []}""", StateFile.Options)!.Clamped();
        Assert.Empty(empty.StepFilters);
    }

    [Fact]
    public async Task EmptyStepFiltersSentAtStartStepIntoALibraryClass()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ParseProgram);
        await using var debug = new JvmDebugSession { StepFilters = [] };
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 4)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(4, pause.Frames[0].Line);
        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("java.lang.Integer", pause.Frames[0].Type);
        Assert.Equal("parseInt", pause.Frames[0].Method);
        await debug.ContinueAsync();
    }

    [Fact]
    public async Task AChangedStepFilterOnALiveSessionChangesWhereStepIntoStops()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, ParseProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        await debug.ConfigureAsync([new(1, module.Source, 4), new(2, module.Source, 5)]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
        Assert.Equal(JvmStepFilters.Defaults, debug.StepFilters);

        // The defaults keep Step Into out of java.*: it lands on the next line of main.
        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(4, pause.Frames[0].Line);
        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("main", pause.Frames[0].Method);
        Assert.Equal(5, pause.Frames[0].Line);

        // The changed list, sent live, lets the same step into Integer.parseInt.
        await debug.SetStepFiltersAsync([]);
        await debug.StepIntoAsync();
        pause = await NextAsync(stops, cancel);
        Assert.Equal("java.lang.Integer", pause.Frames[0].Type);
        Assert.Equal("parseInt", pause.Frames[0].Method);
        await debug.ContinueAsync();
    }

    // A condition's error, and the method breakpoint warning.

    [Fact]
    public async Task AConditionErrorStopsByDefaultAndGoesOnOnceTurnedOffLive()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, VisitProgram);
        await using var debug = new JvmDebugSession();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        ConcurrentQueue<string> output = new();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        debug.ConsoleOutput += output.Enqueue;
        debug.Output += output.Enqueue;
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        debug.Ended += () => ended.TrySetResult();
        await debug.ConfigureAsync([new(1, module.Source, 4, Condition: "missing")]);
        await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);

        // Today and by default: the error stops, at the breakpoint's line.
        JvmDebugPause pause = await NextAsync(stops, cancel);
        Assert.Equal(4, pause.Frames[0].Line);
        Assert.Contains(output, line => line.Contains("Breakpoint condition or log expression", StringComparison.Ordinal)
            && line.Contains("missing", StringComparison.Ordinal));

        // Off, applied live: the error is still said, and the program goes on to its end without stopping again.
        await debug.SetStopOnConditionErrorAsync(false);
        await debug.ContinueAsync();
        await ended.Task.WaitAsync(cancel);
        Assert.Contains(output, line => line.Contains("done", StringComparison.Ordinal));
        Assert.False(stops.Reader.TryRead(out _));
    }

    [Fact]
    public async Task AConditionErrorDoesNotStopWhenOffFromTheStartButALogErrorStillDoes()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        CancellationToken cancel = limit.Token;
        await using var module = await JvmConsoleDebugTests.Module.CreateAsync(cancel, VisitProgram);

        await using (var debug = new JvmDebugSession { StopOnConditionError = false })
        {
            var stops = Channel.CreateUnbounded<JvmDebugPause>();
            ConcurrentQueue<string> output = new();
            debug.Paused += pause => stops.Writer.TryWrite(pause);
            debug.ConsoleOutput += output.Enqueue;
            debug.Output += output.Enqueue;
            TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
            debug.Ended += () => ended.TrySetResult();
            await debug.ConfigureAsync([new(1, module.Source, 4, Condition: "missing")]);
            await debug.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
            await ended.Task.WaitAsync(cancel);
            Assert.Contains(output, line => line.Contains("done", StringComparison.Ordinal));
            Assert.Contains(output, line => line.Contains("Breakpoint condition or log expression", StringComparison.Ordinal));
            Assert.False(stops.Reader.TryRead(out _));
        }

        // A log expression's error keeps stopping, the setting notwithstanding.
        await using var logging = new JvmDebugSession { StopOnConditionError = false };
        var logStops = Channel.CreateUnbounded<JvmDebugPause>();
        logging.Paused += pause => logStops.Writer.TryWrite(pause);
        await logging.ConfigureAsync([new(1, module.Source, 5, LogMessage: "{missing}", Suspend: true)]);
        await logging.StartAsync(module.Snapshot, module.Launch(), new Dictionary<string, int[]>(), cancel);
        JvmDebugPause pause = await NextAsync(logStops, cancel);
        Assert.Equal(5, pause.Frames[0].Line);
        await logging.ContinueAsync();
    }

    [AvaloniaFact]
    public void TheMethodBreakpointWarningFollowsItsSetting()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.True(window.SettingsKept.Value.WarnMethodBreakpointsCanBeSlow);
            Assert.Contains(Texts(new BreakpointProperties(window, new MethodBreakpoint("com.example.App.run"))), t => t.Contains("slow down HotSpot", StringComparison.Ordinal));
            window.SettingsKept.Update(s => s with { WarnMethodBreakpointsCanBeSlow = false });
            Assert.DoesNotContain(Texts(new BreakpointProperties(window, new MethodBreakpoint("com.example.App.run"))), t => t.Contains("slow down HotSpot", StringComparison.Ordinal));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    // The Unit Tests page's toggles.

    [AvaloniaFact]
    public void ShowPassedAndShowIgnoredAreKeptInSettingsBothWays()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            TestToolWindow tool = window.TestsTool;
            Assert.True(tool.ShowPassed);
            Assert.True(tool.ShowIgnored);
            Assert.True(window.SettingsKept.Value.ShowPassedTests);
            Assert.True(window.SettingsKept.Value.ShowIgnoredTests);

            // Settings to the window.
            window.SettingsKept.Update(s => s with { ShowPassedTests = false, ShowIgnoredTests = false });
            Dispatcher.UIThread.RunJobs();
            Assert.False(tool.ShowPassed);
            Assert.False(tool.ShowIgnored);

            // The window's toggles to Settings.
            tool.ShowPassed = true;
            tool.ShowIgnored = true;
            Assert.True(window.SettingsKept.Value.ShowPassedTests);
            Assert.True(window.SettingsKept.Value.ShowIgnoredTests);
            string stored = JsonSerializer.Serialize(window.SettingsKept.Value, StateFile.Options);
            Assert.Contains("\"showPassedTests\": true", stored);
            Assert.Contains("\"showIgnoredTests\": true", stored);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    // Saving: autosave.

    [AvaloniaFact]
    public void AHeadlessWindowDoesNotAutosave()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.False(window.Autosaves);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AutosaveOnLeavingSavesKeepingCaretSelectionAndUndo()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-autosave-leaving-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            string path = Open(window, root, "Main.java", "class Main {}\n");
            TextDocument document = window.Editor.Document;
            window.Editor.Selections = SelectionSet.Single(new Selection(6, 10));
            document.Edit([new TextEdit(6, 0, "Big ")], window.Editor.Selections, SelectionSet.Single(new Selection(10, 14)));
            window.Editor.Selections = SelectionSet.Single(new Selection(10, 14));
            Assert.True(document.IsModified);

            window.SaveOnLeaving();

            Assert.Equal("class Big Main {}\n", File.ReadAllText(path));
            Assert.False(document.IsModified);
            Assert.Equal(10, window.Editor.Selections.Primary.Start);
            Assert.Equal(14, window.Editor.Selections.Primary.End);
            document.Undo();
            Assert.Equal("class Main {}\n", document.Snapshot.ToString());
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void AutosaveWhenIdleSavesOnceItsWaitElapses()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-autosave-idle-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { SaveWhenIdle = true, IdleSeconds = 7 });
            string path = Open(window, root, "Main.java", "class Main {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// typed\n")], window.Editor.Selections, window.Editor.Selections);

            // Typing restarted the idle wait, at the setting's seconds; its elapsing saves.
            Assert.True(window.IdleSaveRunning);
            Assert.Equal(TimeSpan.FromSeconds(7), window.IdleSaveInterval);
            window.OnIdleSaveElapsed();
            Assert.Equal("// typed\nclass Main {}\n", File.ReadAllText(path));
            Assert.False(window.IdleSaveRunning);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void AutosaveSkipsAFileChangedOnDiskARemovedFileAndAReadOnlyFile()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-autosave-skips-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            string conflicted = Open(window, root, "Conflicted.java", "class Conflicted {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);
            File.WriteAllText(conflicted, "class Theirs {}\n");
            string removed = Open(window, root, "Removed.java", "class Removed {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);
            File.Delete(removed);
            TextDocument removedDocument = window.Editor.Document;
            string readOnly = Open(window, root, "ReadOnly.java", "class ReadOnly {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);
            TextDocument readOnlyDocument = window.Editor.Document;
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);

            window.Autosave();

            Assert.Equal("class Theirs {}\n", File.ReadAllText(conflicted));
            Assert.False(File.Exists(removed));
            Assert.Equal("class ReadOnly {}\n", File.ReadAllText(readOnly));
            Assert.True(removedDocument.IsModified);
            Assert.True(readOnlyDocument.IsModified);
            Assert.DoesNotContain("could not be autosaved", window.StatusText ?? string.Empty);
            File.SetAttributes(readOnly, FileAttributes.Normal);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AutosaveDoesNotRunInAnUntrustedFolder()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-autosave-untrusted-").FullName);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.NotNull(window.Session);
            Assert.False(window.Session!.IsTrusted);
            window.Autosaves = true;
            string path = Open(window, root, "Main.java", "class Main {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);

            window.Autosave();

            Assert.Equal("class Main {}\n", File.ReadAllText(path));
            Assert.True(window.Editor.Document.IsModified);

            WorkspaceTrust.Trust(root);
            window.Autosave();
            Assert.Equal("// mine\nclass Main {}\n", File.ReadAllText(path));
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void AutosaveNeverReformats()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-autosave-noreformat-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { ReformatOnSave = true });
            string path = Open(window, root, "Main.java", "class Main{int x=1;}\n");
            int asked = 0;
            TestLanguageSession.Install(window, root, responder: (_, _, _) =>
            {
                asked++;
                return Task.FromResult<JsonElement?>(null);
            });
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);

            window.Autosave();

            Assert.Equal(0, asked);
            Assert.Equal("// mine\nclass Main{int x=1;}\n", File.ReadAllText(path));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void AFailedAutosaveSaysSoAndLeavesTheFileModified()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-autosave-failed-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            string path = Open(window, root, "Main.java", "class Main {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);
            File.SetAttributes(root, FileAttributes.ReadOnly);
            try
            {
                window.Autosave();
            }
            finally
            {
                File.SetAttributes(root, FileAttributes.Normal);
            }

            Assert.Contains("Main.java could not be autosaved", window.StatusText ?? string.Empty);
            Assert.True(window.Editor.Document.IsModified);
            Assert.Equal("class Main {}\n", File.ReadAllText(path));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task EnsureFinalLineBreakEndsEverySaveUnlessEditorConfigSaysNone()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-final-break-").FullName;
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.Autosaves = true;
            window.SettingsKept.Update(s => s with { EnsureFinalLineBreak = true });
            string path = Open(window, root, "Main.java", "class Main {}");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);

            window.Autosave();

            Assert.Equal("// mine\nclass Main {}\n", File.ReadAllText(path));
            Assert.EndsWith("\n", window.Editor.Document.Snapshot.ToString());

            // The same at an explicit Save.
            window.Editor.Document.SetText("class Main {}", window.Editor.Selections);
            TaskCompletionSource saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.EditorTabs.Active!.Saved += (_, _) => saved.TrySetResult();
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("class Main {}\n", File.ReadAllText(path));

            // An .editorconfig saying none wins over the setting.
            File.WriteAllText(Path.Combine(root, ".editorconfig"), "root = true\n[*]\ninsert_final_newline = false\n");
            string refused = Open(window, root, "Other.java", "class Other {}\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);
            window.Autosave();
            Assert.Equal("// mine\nclass Other {}", File.ReadAllText(refused));
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    // Code Style: the Java formatter.

    [Fact]
    public void TheFormatterChoicesAsJdtLsIsGivenThem()
    {
        string cache = Directory.CreateTempSubdirectory("wayfarer-formatter-choices-").FullName;
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-file-").FullName;
        try
        {
            // IntelliJ IDEA's style: Wayfarer's profile file, as today.
            var intellij = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.IntelliJ, null, null));
            string url = Assert.IsType<string>(intellij.Section("java.format.settings.url"));
            Assert.Equal(JvmLanguageConfiguration.FormatterText(), File.ReadAllText(new Uri(url).LocalPath));
            Assert.Equal("Wayfarer IntelliJ IDEA", intellij.Section("java.format.settings.profile"));

            // Eclipse's built-in style: no file and no profile, the server's own default.
            var eclipse = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.Eclipse, null, null));
            Assert.Null(eclipse.Section("java.format.settings.url"));
            Assert.Null(eclipse.Section("java.format.settings.profile"));
            JsonElement format = JsonSerializer.SerializeToElement(eclipse.Document())
                .GetProperty("java").GetProperty("format");
            Assert.True(format.GetProperty("enabled").GetBoolean());
            Assert.False(format.TryGetProperty("settings", out _));

            // A picked file: its own address, and the profile named in it.
            string file = Path.Combine(folder, "formatter.xml");
            File.WriteAllText(file, """
                <?xml version="1.0" encoding="UTF-8"?>
                <profiles version="23">
                  <profile kind="CodeFormatterProfile" name="Mine" version="23"><setting id="org.eclipse.jdt.core.formatter.tabulation.size" value="2"/></profile>
                  <profile kind="CodeFormatterProfile" name="Other" version="23"><setting id="org.eclipse.jdt.core.formatter.tabulation.size" value="3"/></profile>
                </profiles>
                """);
            var picked = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, file, "Other"));
            Assert.Equal(new Uri(file).AbsoluteUri, picked.Section("java.format.settings.url"));
            Assert.Equal("Other", picked.Section("java.format.settings.profile"));
            JsonElement pickedFormat = JsonSerializer.SerializeToElement(picked.Document())
                .GetProperty("java").GetProperty("format").GetProperty("settings");
            Assert.Equal(new Uri(file).AbsoluteUri, pickedFormat.GetProperty("url").GetString());
            Assert.Equal("Other", pickedFormat.GetProperty("profile").GetString());
            Assert.Null(picked.FormatterFellBack);

            // The file's only profile, unnamed.
            string sole = Path.Combine(folder, "sole.xml");
            File.WriteAllText(sole, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Only" version="23"/></profiles>
                """);
            var soleChoice = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, sole, null));
            Assert.Equal("Only", soleChoice.Section("java.format.settings.profile"));
        }
        finally
        {
            Directory.Delete(cache, true);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AFormatterFileThatCannotBeReadFallsBackToIntelliJ()
    {
        string cache = Directory.CreateTempSubdirectory("wayfarer-formatter-fallback-").FullName;
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-bad-").FullName;
        try
        {
            string missing = Path.Combine(folder, "gone.xml");
            var gone = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, missing, null));
            string url = Assert.IsType<string>(gone.Section("java.format.settings.url"));
            Assert.Equal(JvmLanguageConfiguration.FormatterText(), File.ReadAllText(new Uri(url).LocalPath));
            Assert.Equal("Wayfarer IntelliJ IDEA", gone.Section("java.format.settings.profile"));
            Assert.Contains("was not found", gone.FormatterFellBack ?? string.Empty);

            string broken = Path.Combine(folder, "broken.xml");
            File.WriteAllText(broken, "<profiles><profile");
            var unreadable = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, broken, null));
            Assert.Equal("Wayfarer IntelliJ IDEA", unreadable.Section("java.format.settings.profile"));
            Assert.NotNull(unreadable.FormatterFellBack);

            string two = Path.Combine(folder, "two.xml");
            File.WriteAllText(two, """
                <profiles version="23">
                  <profile kind="CodeFormatterProfile" name="One" version="23"/>
                  <profile kind="CodeFormatterProfile" name="Two" version="23"/>
                </profiles>
                """);
            var unnamed = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, two, null));
            Assert.Contains("several profiles", unnamed.FormatterFellBack ?? string.Empty);
            var absent = new JvmLanguageConfiguration(null, "java", cache, formatterChoice: new(JavaFormatterChoice.File, two, "Three"));
            Assert.Contains("no profile named \"Three\"", absent.FormatterFellBack ?? string.Empty);
        }
        finally
        {
            Directory.Delete(cache, true);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AHandWrittenRelativeFormatterPathIsReadAgainstTheProjectAndAGoneOneFallsBackThenReturns()
    {
        string cache = Directory.CreateTempSubdirectory("wayfarer-formatter-relative-").FullName;
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-project-").FullName;
        try
        {
            string file = Path.Combine(folder, "formatter.xml");
            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            var snapshot = new WorkspaceSnapshot(1, folder, JvmBuildSystem.Maven, Path.Combine(folder, "pom.xml"),
                new JvmToolchain(null, null, null), []);
            // Hand-edited into settings as a relative path: read against the project, as the server resolves it,
            // never against the working folder.
            var configuration = new JvmLanguageConfiguration(snapshot, "java", cache,
                formatterChoice: new(JavaFormatterChoice.File, "formatter.xml", null));
            Assert.Equal(new Uri(file).AbsoluteUri, configuration.Section("java.format.settings.url"));
            Assert.Equal("Mine", configuration.Section("java.format.settings.profile"));
            Assert.Null(configuration.FormatterFellBack);

            // Gone since: the next asking falls back to IntelliJ's style instead of the cached file's answers.
            File.Delete(file);
            Assert.Equal("Wayfarer IntelliJ IDEA", configuration.Section("java.format.settings.profile"));
            Assert.Contains("was not found", configuration.FormatterFellBack ?? string.Empty);

            // Returned (rewritten): the file stands again.
            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
            Assert.Equal(new Uri(file).AbsoluteUri, configuration.Section("java.format.settings.url"));
            Assert.Null(configuration.FormatterFellBack);
        }
        finally
        {
            Directory.Delete(cache, true);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task AClientIsGivenItsFormatterChoiceExplicitlyAndPushesTheFallbackWhenTheFileGoes()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-client-").FullName;
        try
        {
            string file = Path.Combine(folder, "formatter.xml");
            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            InMemoryLanguageTransport transport = new();
            JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", folder,
                formatterChoice: new(JavaFormatterChoice.IntelliJ, null, null));
            Assert.Equal(new JavaFormatterSelection(JavaFormatterChoice.IntelliJ, null, null), client.FormatterChoice);
            Assert.Null(client.FormatterFellBack);

            await client.PushConfigurationAsync(new(JavaFormatterChoice.File, file, null), CancellationToken.None);
            Assert.Equal(new JavaFormatterSelection(JavaFormatterChoice.File, file, null), client.FormatterChoice);
            string FormatProfile(JsonElement message) => message.GetProperty("params").GetProperty("settings")
                .GetProperty("java").GetProperty("format").GetProperty("settings").GetProperty("profile").GetString()!;
            List<JsonElement> pushes = [.. transport.Sent.Where(m =>
                m.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeConfiguration")];
            Assert.Equal("Mine", FormatProfile(Assert.Single(pushes)));

            // The file goes: the reformat check pushes IntelliJ's style in its place and says why it fell back.
            File.Delete(file);
            Assert.Contains("was not found", await client.RefreshFormatterAsync(CancellationToken.None) ?? string.Empty);
            pushes = [.. transport.Sent.Where(m =>
                m.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeConfiguration")];
            Assert.Equal("Wayfarer IntelliJ IDEA", FormatProfile(pushes[^1]));

            // And again a second check pushes nothing more.
            int sent = transport.Sent.Count;
            Assert.Contains("was not found", await client.RefreshFormatterAsync(CancellationToken.None) ?? string.Empty);
            Assert.Equal(sent, transport.Sent.Count);

            // Returned: the file is pushed again.
            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
            Assert.Null(await client.RefreshFormatterAsync(CancellationToken.None));
            pushes = [.. transport.Sent.Where(m =>
                m.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeConfiguration")];
            Assert.Equal("Mine", FormatProfile(pushes[^1]));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task AFallbackIsSaidOnceInTheStatusBarWhenAReformatFindsTheFileGone()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-formatter-status-").FullName;
        string file = Path.Combine(root, "formatter.xml");
        File.WriteAllText(file, """
            <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
            """);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {}\n");
            window.OpenSource(java);
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root,
                formatterChoice: new(JavaFormatterChoice.File, file, null));
            window.SettingsKept.Update(s => s with
            {
                JavaFormatter = JavaFormatterChoice.File,
                JavaFormatterFile = file,
            });

            File.Delete(file);
            await window.ReformatAsync();
            Assert.Contains("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);
            await window.ReformatAsync();
            Assert.DoesNotContain("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);
            Assert.Contains(transport.Sent, m =>
                m.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeConfiguration");

            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
            await window.ReformatAsync();
            Assert.DoesNotContain("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task AFallbackNotShownByReformatOnSaveIsStillSaidByReformatCode()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-formatter-onsave-").FullName;
        string file = Path.Combine(root, "formatter.xml");
        File.WriteAllText(file, """
            <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
            """);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {}\n");
            window.OpenSource(java);
            TestLanguageSession.Install(window, root,
                formatterChoice: new(JavaFormatterChoice.File, file, null));
            window.SettingsKept.Update(s => s with
            {
                JavaFormatter = JavaFormatterChoice.File,
                JavaFormatterFile = file,
                ReformatOnSave = true,
            });
            window.Editor.Document.Edit([new TextEdit(0, 0, "// mine\n")], window.Editor.Selections, window.Editor.Selections);

            File.Delete(file);
            TaskCompletionSource saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.EditorTabs.Active!.Saved += (_, _) => saved.TrySetResult();
            Assert.Null(window.Actions.Registry.Run(AppActions.Save));
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            // The save reformatted through the fallback without saying so: what it said was of the save alone.
            Assert.DoesNotContain("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);

            await window.ReformatAsync();
            Assert.Contains("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task AFormatterPushThatFailsToSendIsRetriedAtTheNextCheck()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-retry-").FullName;
        try
        {
            string file = Path.Combine(folder, "formatter.xml");
            File.WriteAllText(file, """
                <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
                """);
            InMemoryLanguageTransport transport = new();
            JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", folder,
                formatterChoice: new(JavaFormatterChoice.File, file, null));
            bool failSend = true;
            transport.Notification += (_, _) =>
            {
                if (failSend) throw new IOException("the send failed");
            };
            string FormatProfile(JsonElement message) => message.GetProperty("params").GetProperty("settings")
                .GetProperty("java").GetProperty("format").GetProperty("settings").GetProperty("profile").GetString()!;
            List<JsonElement> Pushes() => [.. transport.Sent.Where(m =>
                m.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeConfiguration")];

            // The file goes: pushing the fallback fails, and the next check sends it again rather than
            // taking the failed send for the push it was.
            File.Delete(file);
            await Assert.ThrowsAsync<IOException>(() => client.RefreshFormatterAsync(CancellationToken.None));
            Assert.Single(Pushes());

            failSend = false;
            Assert.Contains("was not found", await client.RefreshFormatterAsync(CancellationToken.None) ?? string.Empty);
            Assert.Equal(2, Pushes().Count);
            Assert.Equal("Wayfarer IntelliJ IDEA", FormatProfile(Pushes()[^1]));

            // Sent now, a further check pushes nothing more.
            Assert.Contains("was not found", await client.RefreshFormatterAsync(CancellationToken.None) ?? string.Empty);
            Assert.Equal(2, Pushes().Count);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public void TheCodeStylePageRefusesARelativeFormatterPath()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings(SettingsDialog.CodeStylePage);
        try
        {
            dialog.Change(s => s with { JavaFormatter = Jvm.JavaFormatterChoice.File, JavaFormatterFile = "formatter.xml" });
            Assert.NotNull(dialog.Refused);
            Assert.Contains("must be absolute", dialog.Refused);
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("formatter.xml", window.SettingsKept.Value.JavaFormatterFile);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            dialog.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheCodeStylePageRefusesABadFormatterFileAndAppliesAGoodOne()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-formatter-dialog-").FullName;
        string file = Path.Combine(folder, "formatter.xml");
        File.WriteAllText(file, """
            <profiles version="23"><profile kind="CodeFormatterProfile" name="Mine" version="23"/></profiles>
            """);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings(SettingsDialog.CodeStylePage);
        try
        {
            Assert.Contains("Java formatter", dialog.Shown);
            Assert.Contains("Eclipse formatter file", dialog.Shown);

            dialog.Change(s => s with { JavaFormatter = Jvm.JavaFormatterChoice.File, JavaFormatterFile = Path.Combine(folder, "gone.xml") });
            Assert.NotNull(dialog.Refused);
            Assert.Contains("was not found", dialog.Refused);
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Jvm.JavaFormatterChoice.IntelliJ, window.SettingsKept.Value.JavaFormatter);

            dialog.Change(s => s with { JavaFormatterFile = file });
            Assert.Null(dialog.Refused);
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Jvm.JavaFormatterChoice.File, window.SettingsKept.Value.JavaFormatter);
            Assert.Equal(file, window.SettingsKept.Value.JavaFormatterFile);

            // A file gone after choosing: the fallback is said, and IntelliJ's style stands in the configuration.
            File.Delete(file);
            window.SettingsKept.Update(s => s with { JavaFormatterProfile = "Mine" });
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("IntelliJ IDEA's style is used", window.StatusText ?? string.Empty);
            var configuration = new JvmLanguageConfiguration(null, "java", folder);
            Assert.Equal("Wayfarer IntelliJ IDEA", configuration.Section("java.format.settings.profile"));
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public void TheDebuggerPageEditsStepFiltersAndRefusesABadPattern()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings(SettingsDialog.DebuggerPage);
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Classes stepping never enters", dialog.Shown);
            Assert.Contains("Stop when a breakpoint condition fails", dialog.Shown);
            Assert.Contains("Warn that method breakpoints can slow HotSpot", dialog.Shown);

            List<TextBox> boxes = [.. dialog.GetVisualDescendants().OfType<TextBox>().Where(b => b.PlaceholderText == "java.*")];
            Assert.Equal(JvmStepFilters.Defaults.Count, boxes.Count);
            boxes[0].Focus();
            boxes[0].SelectAll();
            dialog.KeyTextInput("com.example.*");
            Assert.Equal("com.example.*", dialog.Working.StepFilters[0]);

            Button add = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Add pattern"));
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(JvmStepFilters.Defaults.Count + 1, dialog.Working.StepFilters.Count);
            Assert.NotNull(dialog.Refused);

            Button restore = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Restore defaults"));
            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(JvmStepFilters.Defaults, dialog.Working.StepFilters);
            Assert.Null(dialog.Refused);

            dialog.Change(s => s with { StepFilters = ["java..*"] });
            Assert.NotNull(dialog.Refused);
            Assert.Contains("is not a class name pattern", dialog.Refused);
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(JvmStepFilters.Defaults, window.SettingsKept.Value.StepFilters);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheSavingAndUnitTestsPagesShowTheirRows()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            dialog.Page = SettingsDialog.SavingPage;
            Assert.Contains("Reformat on save", dialog.Shown);
            Assert.Contains("Save when leaving the IDE", dialog.Shown);
            Assert.Contains("Save when idle for", dialog.Shown);
            Assert.Contains("Ensure a final line break on save", dialog.Shown);
            dialog.Page = SettingsDialog.UnitTestsPage;
            Assert.Contains("Show passed tests", dialog.Shown);
            Assert.Contains("Show ignored tests", dialog.Shown);
            dialog.Page = SettingsDialog.CodeStylePage;
            Assert.Contains("Java formatter", dialog.Shown);
            Assert.Contains("Profile in that file", dialog.Shown);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    private static async Task<JvmDebugPause> NextAsync(Channel<JvmDebugPause> stops, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return await stops.Reader.ReadAsync(timeout.Token);
    }

    private static IEnumerable<string> Texts(BreakpointProperties properties) =>
        properties.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text ?? string.Empty);

    private static string Open(EditorWindow window, string root, string name, string text)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        window.OpenSource(path);
        Dispatcher.UIThread.RunJobs();
        return path;
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? at = new(AppContext.BaseDirectory);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "WayfarerWanderer.slnx")))
        {
            at = at.Parent;
        }
        return at?.FullName ?? throw new InvalidOperationException("The repository root was not found");
    }
}
