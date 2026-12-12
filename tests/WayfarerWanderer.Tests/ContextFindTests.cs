using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Terminal;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.2's context-aware Find and polish in Wayfarer's window (Item 3): Find in the Terminal opens a
/// bar over its scrollback and screen, Find in a tool window gives its filter the keys and Replace greys there saying why;
/// Problems', Find's, Tests' and Build's lists narrow as their filter is typed; a row's name stays whole before its
/// detail; tips at the window's foot open above what they name; an .editorconfig's hover card and Go to Declaration; Tab
/// over a typed closer in Settings; and the two vendored terminal-find fixes.</summary>
public sealed class ContextFindTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-find-").FullName);

    public ContextFindTests() => File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />\n");

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    /// <summary>A soft-wrapped row's written trailing spaces, which the search text keeps, are counted back the same way:
    /// a cell among them maps to its own offset, and a match across the wrap maps back to where it starts.</summary>
    [Fact]
    public void AWrappedRowsTrailingSpacesMapBackAsTheSearchTextReadsThem()
    {
        TerminalScreen screen = new(10, 3);
        screen.Feed("abcdefg   xyz");
        TerminalSearchText text = TerminalSearchText.Of(screen);
        long first = screen.FirstLine;
        Assert.StartsWith("abcdefg   xyz", text.Text.ToString(), StringComparison.Ordinal);
        Assert.Equal(8, text.OffsetOf(first, 8));
        Assert.Equal(9, text.OffsetOf(first, 9));
        Assert.Equal(10, text.OffsetOf(first + 1, 0));
        TerminalRange match = text.RangeOf(new TextRange(6, 5));
        Assert.Equal(new TerminalRange(first, 6, first + 1, 0), match);
        Assert.Equal(6, text.OffsetOf(match.FromLine, match.FromColumn));
    }

    /// <summary>A match on cells with a background of their own (an explicit ANSI background) is drawn over that
    /// background, not under it.</summary>
    [AvaloniaFact]
    public async Task AMatchOnCellsWithTheirOwnBackgroundShows()
    {
        TerminalView view = new() { CursorBlinking = false };
        Window window = new() { Content = view, Width = 400, Height = 200 };
        await using TerminalSession session = new(40, 8);
        try
        {
            window.Show();
            view.Session = session;
            session.Say("\x1b[41m        \x1b[0mx\r\n\x1b[7minverse \x1b[0mx\r\n");
            window.UpdateLayout();
            byte[] plain = Pixels(window);
            long first = session.Screen.FirstLine;
            // Each row matched alone, so a change at the rows' left is that row's match showing.
            view.ShowMatches([new TerminalRange(first, 0, first, 3)], -1, reveal: false);
            Assert.True(Differs(plain, Pixels(window)), "The match on the red cells is hidden under their background");
            view.ShowMatches([new TerminalRange(first + 1, 0, first + 1, 6)], -1, reveal: false);
            Assert.True(Differs(plain, Pixels(window)), "The match on the inverse cells is hidden under their background");
            view.ShowMatches([], -1, reveal: false);
            Assert.False(Differs(plain, Pixels(window)));
        }
        finally
        {
            window.Close();
        }

        static byte[] Pixels(Window window)
        {
            using WriteableBitmap? frame = window.CaptureRenderedFrame() as WriteableBitmap;
            Assert.NotNull(frame);
            using Avalonia.Platform.ILockedFramebuffer buffer = frame.Lock();
            byte[] bytes = new byte[buffer.RowBytes * buffer.Size.Height];
            System.Runtime.InteropServices.Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
            return bytes;
        }

        // Whether the rows' left (their first cells, clear of the cursor on the third row) differ.
        static bool Differs(byte[] before, byte[] after)
        {
            int stride = before.Length / 200;
            for (int y = 0; y < 34; y++)
            {
                for (int x = 6; x < 24; x++)
                {
                    for (int b = 0; b < 4; b++)
                    {
                        if (before[(y * stride) + (x * 4) + b] != after[(y * stride) + (x * 4) + b])
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }
    }

    /// <summary>Find with the Terminal's keys opens a bar over its scrollback and screen, marking what it finds there; Replace
    /// greys, saying why.</summary>
    [AvaloniaFact]
    public async Task FindInTheTerminalSearchesItsScreenAndReplaceSaysWhyNot()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Until(() => window.TerminalPanel.Active is not null);
            window.TerminalPanel.View.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.Actions.Registry.Run(AppActions.Find));
            FindBar find = Assert.IsType<FindBar>(window.TerminalPanel.FindMade);
            Assert.True(find.IsVisible);
            Assert.Same(window.TerminalPanel.View, find.Terminal);
            Assert.False(find.ReplaceShown);

            window.TerminalPanel.Active!.Say("wayfarer-needle one\r\nwayfarer-needle two\r\n");
            find.QueryBox.Text = "wayfarer-needle";
            Dispatcher.UIThread.RunJobs();
            await Until(() => window.TerminalPanel.View.Matches.Count >= 2);
            Assert.True(window.TerminalPanel.View.Matches.Count >= 2);
            Assert.Contains("/", find.CountText, StringComparison.Ordinal);

            find.QueryBox.Focus();
            Assert.Equal("The output is read-only", window.Actions.Registry.WhyNot(AppActions.Replace, window.Actions.Registry.Context()));
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.FindNext, window.Actions.Registry.Context()));
            find.Close();
            Assert.Empty(window.TerminalPanel.View.Matches);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Find with a tool window's keys gives its filter the keys, in Problems, Find, Tests and Build alike, and
    /// Replace greys there, saying the window has nothing to replace.</summary>
    [AvaloniaFact]
    public async Task FindInAToolWindowGivesItsFilterTheKeys()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // A row in each list, which takes the keys as a person's click or arrow gives them.
            window.ProblemsTool.Update([new JvmDiagnostic(Path.Combine(root, "Main.java"), 0, 0, 0, 1, JvmDiagnosticSeverity.Error, "broken")], root);
            window.FindTool.ShowUsages("'x'", [new SearchMatch(Path.Combine(root, "A.java"), 0, 0, 1, "int x;")], root);
            window.TestsTool.Cases.Add(new JunitCase("example.MathTest", "adds", TestOutcome.Passed, null));
            window.BuildTool.Append("Building app");
            foreach ((string id, Func<TextBox> filter, string title) in new (string, Func<TextBox>, string)[]
            {
                (ToolWindowIds.Problems, () => window.ProblemsTool.Filter, "Problems"),
                (ToolWindowIds.Find, () => window.FindTool.Filter, "Find"),
                (ToolWindowIds.Tests, () => window.TestsTool.Filter, "Tests"),
                (ToolWindowIds.Build, () => window.BuildTool.Filter, "Build"),
            })
            {
                window.ToolDock.Show(id);
                window.UpdateLayout();
                ListBox list = window.ToolDock[id].Content.GetVisualDescendants().OfType<ListBox>().First();
                ListKeys.Hold(list, chooseFirst: true);
                Dispatcher.UIThread.RunJobs();
                Assert.True(list.IsKeyboardFocusWithin, $"{title}'s list has the keys");
                Assert.Equal($"{window.ToolDock[id].Title} has nothing to replace: Find filters its list",
                    window.Actions.Registry.WhyNot(AppActions.Replace, window.Actions.Registry.Context()));
                Assert.Null(window.Actions.Registry.Run(AppActions.Find));
                Assert.True(filter().IsFocused, $"{title}'s filter has the keys");
                Assert.Contains("to filter", filter().PlaceholderText ?? "Ctrl+F to filter", StringComparison.Ordinal);
            }
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Find from the main menu, which takes the keys as it runs an item, finds where the keys were before it: in
    /// the tool window whose list had them, its filter.</summary>
    [AvaloniaFact]
    public async Task FindFromAMenuFindsWhereTheKeysWereBeforeIt()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ProblemsTool.Update([new JvmDiagnostic(Path.Combine(root, "Main.java"), 0, 0, 0, 1, JvmDiagnosticSeverity.Error, "broken")], root);
            window.ToolDock.Show(ToolWindowIds.Problems);
            window.UpdateLayout();
            ListBox list = window.ProblemsTool.GetVisualDescendants().OfType<ListBox>().First();
            ListKeys.Hold(list, chooseFirst: true);
            Dispatcher.UIThread.RunJobs();
            // The menu's item has the keys as it runs its action.
            ActionContext fromMenu = new(window.Editor, new MenuItem { Header = "Find" });
            Assert.Equal("Problems has nothing to replace: Find filters its list", window.Actions.Registry.WhyNot(AppActions.Replace, fromMenu));
            Assert.Null(window.Actions.Registry.Run(AppActions.Find, fromMenu));
            Assert.True(window.ProblemsTool.Filter.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>In a program's console, whose program reads its keys, Find's keys open the console's find bar rather than
    /// reach the program.</summary>
    [AvaloniaFact]
    public async Task FindsKeysInAConsoleOpenItsBarAheadOfTheProgram()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Run);
            window.UpdateLayout();
            window.RunTool.Console.View.Focus();
            Dispatcher.UIThread.RunJobs();
            Shortcut find = Assert.IsType<Shortcut>(AppActions.Keymap().ShortcutsFor(AppActions.Find).FirstOrDefault(k => k.Second is null));
            string keys = find.First.ToString();
            Keystroke first = find.First;
            window.KeyPress(first.Key, Raw(first.Modifiers), PhysicalKey.None, null);
            window.KeyRelease(first.Key, Raw(first.Modifiers), PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.RunTool.Console.FindMade is { IsVisible: true }, $"{keys} did not open the console's find bar");
        }
        finally
        {
            window.Close();
        }

        static RawInputModifiers Raw(KeyModifiers modifiers) =>
            (modifiers.HasFlag(KeyModifiers.Control) ? RawInputModifiers.Control : 0) | (modifiers.HasFlag(KeyModifiers.Shift) ? RawInputModifiers.Shift : 0)
            | (modifiers.HasFlag(KeyModifiers.Alt) ? RawInputModifiers.Alt : 0) | (modifiers.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : 0);
    }

    /// <summary>The completion list in a short editor stays inside the editor's rows, clear of the line typed, with fewer
    /// than its ten rows, where the window below it would have had room.</summary>
    [AvaloniaFact]
    public void CompletionStaysInsideAShortEditor()
    {
        Border editor = new() { Height = 300, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Window window = new() { Content = new Panel { Children = { editor } }, Width = 600, Height = 700 };
        try
        {
            window.Show();
            window.UpdateLayout();
            CompletionPopup popup = new(editor);
            List<CompletionChoice> choices = [.. Enumerable.Range(0, 30).Select(i =>
                new CompletionChoice(System.Text.Json.JsonSerializer.SerializeToElement(new { label = $"name{i}" }), $"name{i}", "int", $"name{i}", $"{i:D5}", 6, i))];
            popup.Show(choices, new Point(40, 140), 18);
            Rect place = Assert.IsType<Rect>(popup.Place);
            Assert.True(place.Top >= -0.5 && place.Bottom <= 300.5, $"The list stood at {place}, outside the editor's 300 rows");
            Assert.True(place.Bottom <= 140.5 || place.Top >= 157.5, $"The list at {place} covers the line typed");
            Assert.True(place.Height < 10 * 18, "The list kept its ten rows");
            popup.Close();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Problems', Find's, Tests' and Build's lists narrow to the rows holding each word typed, follow rows that come
    /// while a filter is typed, and come back whole as it empties.</summary>
    [AvaloniaFact]
    public void ToolWindowListsNarrowAsTheirFilterIsTyped()
    {
        ProblemsToolWindow problems = new();
        problems.Update([
            new JvmDiagnostic(Path.Combine(root, "Main.java"), 1, 0, 1, 4, JvmDiagnosticSeverity.Error, "lines cannot be resolved"),
            new JvmDiagnostic(Path.Combine(root, "Other.java"), 2, 0, 2, 4, JvmDiagnosticSeverity.Warning, "unused import"),
        ], root);
        problems.Filter.Text = "other unused";
        Assert.Equal(["unused import"], problems.Shown.Select(d => d.Message));
        problems.Filter.Text = string.Empty;
        Assert.Equal(2, problems.Shown.Count());

        FindToolWindow find = new();
        find.ShowUsages("'x'", [new SearchMatch(Path.Combine(root, "A.java"), 0, 0, 1, "int alpha;"), new SearchMatch(Path.Combine(root, "B.java"), 0, 0, 1, "int beta;")], root);
        find.Filter.Text = "BETA";
        Assert.Equal(["int beta;"], find.Shown.Select(m => m.LineText));

        TestToolWindow tests = new();
        tests.Cases.Add(new JunitCase("example.MathTest", "adds", TestOutcome.Passed, null));
        tests.Filter.Text = "fail";
        Assert.Empty(tests.Shown);
        tests.Cases.Add(new JunitCase("example.MathTest", "divides", TestOutcome.Failed, "boom"));
        Assert.Equal(["divides"], tests.Shown.Select(c => c.DisplayName));
        Assert.Equal(2, tests.Cases.Count);

        BuildToolWindow build = new();
        build.Append("Building app\nMain.java:3: error: cannot find symbol");
        build.Filter.Text = "error";
        Assert.Equal(["Main.java:3: error: cannot find symbol"], build.Shown);
        build.Append("Other.java:9: error: missing return");
        Assert.Equal(2, build.Shown.Count);
        build.Reset();
        Assert.Empty(build.Shown);
        Assert.Empty(build.Output);
    }

    /// <summary>A row's name stays whole while its row has room for it, its folder at the row's end giving way first.</summary>
    [AvaloniaFact]
    public void ARowsNameStaysWholeBeforeItsDetail()
    {
        TextBlock? name = null, folder = null;
        Control row = HiddenTabsPopup.TabRow<string>((_, _, shownName, shownFolder) =>
        {
            name = shownName;
            folder = shownFolder;
            shownName.Text = "OrderServiceIntegrationTest.java";
            shownFolder.Text = "src/test/java/com/example/orders/service/integration";
        });
        row.DataContext = "shown";
        Window window = new() { Content = row, Width = 320, Height = 60 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.NotNull(name);
            TextBlock whole = new() { Text = name!.Text };
            whole.Measure(Size.Infinity);
            Assert.True(name.Bounds.Width >= whole.DesiredSize.Width - 0.5, $"The name was cut to {name.Bounds.Width} of {whole.DesiredSize.Width}");
            Assert.True(folder!.Bounds.Right <= row.Bounds.Width + 0.5);
            Assert.True(folder.Bounds.Left >= name.Bounds.Right);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Tips at the window's foot open clear of what they name: the status bar's above it, a stripe's beside it,
    /// and a tip at the pointer takes the one placement that turns it above its control where no room is left below.</summary>
    [AvaloniaFact]
    public async Task TipsAtTheWindowsFootOpenClearOfWhatTheyName()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Button status = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("statusItem"));
            Assert.Equal(PlacementMode.Top, ToolTip.GetPlacement(status));
            Assert.Equal(-6, ToolTip.GetVerticalOffset(status));
            ToggleButton stripe = window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Classes.Contains("stripe") && b.Classes.Contains("left"));
            Assert.Equal(PlacementMode.Right, ToolTip.GetPlacement(stripe));
        }
        finally
        {
            window.Close();
        }

        Button foot = new() { Content = "Foot", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom };
        ToolTip.SetTip(foot, "What the foot does");
        Window small = new() { Content = foot, Width = 200, Height = 100 };
        try
        {
            small.Show();
            small.UpdateLayout();
            Point over = foot.TranslatePoint(new Point(10, 5), small)!.Value;
            small.MouseMove(over);
            ToolTip.SetIsOpen(foot, true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(PlacementMode.Custom, ToolTip.GetPlacement(foot));
            ToolTip.SetIsOpen(foot, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(PlacementMode.Pointer, ToolTip.GetPlacement(foot));
        }
        finally
        {
            small.Close();
        }
    }

    /// <summary>An .editorconfig's hover card says what a key does and takes and what files a section's glob matches; Go to
    /// Declaration from the glob gives those files; a value its key does not take is marked.</summary>
    [Fact]
    public async Task EditorConfigSaysWhatAKeyAndAGlobDo()
    {
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src", "Main.java"), "class Main {}\n");
        File.WriteAllText(Path.Combine(root, "src", "Other.java"), "class Other {}\n");
        string config = Path.Combine(root, ".editorconfig");
        string text = "root = true\n\n[*.java]\nindent_style = sideways\n";
        File.WriteAllText(config, text);
        EditorConfigAssist assist = new();
        Assert.True(assist.Owns(config));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        TextSnapshot snapshot = TextSnapshot.From(text);

        string? key = await assist.HoverAsync(config, snapshot, false, text.IndexOf("indent_style", StringComparison.Ordinal) + 2, cancel);
        Assert.Contains("```editorconfig\nindent_style", key, StringComparison.Ordinal);
        Assert.Contains("Takes tab or space", key, StringComparison.Ordinal);

        int glob = text.IndexOf("*.java", StringComparison.Ordinal) + 1;
        string? card = await assist.HoverAsync(config, snapshot, false, glob, cancel);
        Assert.Contains("Matches 2 files: src/Main.java, src/Other.java", card, StringComparison.Ordinal);
        WayfarerWanderer.App.Shell.Vcs.AssistDeclared? declared = await assist.DeclaredAsync(config, snapshot, glob, cancel);
        Assert.Equal([Path.Combine(root, "src", "Main.java"), Path.Combine(root, "src", "Other.java")], declared!.Files);
        Assert.Null(declared.Partial);
        Assert.Null(await assist.DeclaredAsync(config, snapshot, 2, cancel));

        // A build folder is passed over and said to be, unless the glob names it.
        Directory.CreateDirectory(Path.Combine(root, "build"));
        File.WriteAllText(Path.Combine(root, "build", "Gen.java"), "class Gen {}\n");
        string? partial = await assist.HoverAsync(config, snapshot, false, glob, cancel);
        Assert.Contains("Matches 2 files", partial, StringComparison.Ordinal);
        Assert.Contains("Not looked in (build and tool folders): build/", partial, StringComparison.Ordinal);
        Assert.Contains("build/", (await assist.DeclaredAsync(config, snapshot, glob, cancel))!.Partial, StringComparison.Ordinal);
        string named = "[build/*.java]\nindent_style = tab\n";
        WayfarerWanderer.App.Shell.Vcs.AssistDeclared? inBuild = await assist.DeclaredAsync(config, TextSnapshot.From(named), 2, cancel);
        Assert.Equal([Path.Combine(root, "build", "Gen.java")], inBuild!.Files);
        Assert.Null(inBuild.Partial);

        Marker mark = Assert.Single(await assist.MarksAsync(config, snapshot, cancel));
        Assert.Equal("indent_style takes tab or space, not sideways", mark.Message);

        IReadOnlyList<WayfarerWanderer.App.Shell.Vcs.AssistItem> keys = await assist.ItemsAsync(config, text, text.IndexOf("indent_style", StringComparison.Ordinal) + 1, cancel);
        Assert.Contains(keys, k => k.Label == "end_of_line");
        Assert.DoesNotContain(keys, k => k.Label == "root");
    }

    /// <summary>Settings › Editor › Typing's Tab steps over a typed closing bracket or quote reaches the editor.</summary>
    [AvaloniaFact]
    public async Task TabOverTypedClosersFollowsSettings()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.True(window.Editor.TabStepsOverClosers);
            window.SettingsKept.Update(s => s with { TabStepsOverClosers = false });
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.Editor.TabStepsOverClosers);
        }
        finally
        {
            window.SettingsKept.Update(s => s with { TabStepsOverClosers = true });
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    /// <summary>Waits, the UI thread turning, until <paramref name="done"/> holds or ten seconds pass.</summary>
    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
