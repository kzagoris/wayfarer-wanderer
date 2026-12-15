using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Diffs and merges read and edited as the editor is: a diff's right side takes typing whether or not its file is
/// open in a tab, its edits saved as the diff closes and never lost or written against the person's answer; its panes and a
/// merge's take the editor's settings and zoom, and wrap their lines by Soft-Wrap.</summary>
public sealed class DiffEditingTests : IDisposable
{
    private const string Typed = "typed ";
    private static readonly string Wide = "// " + string.Join(' ', Enumerable.Repeat("wrapped", 150));

    /// <summary>The keymap's command key, the Mac's own there.</summary>
    private static readonly KeyModifiers Command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-diffs-").FullName);
    private readonly string main;

    public DiffEditingTests()
    {
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Write("pom.xml", "<project />\n");
        Write("Other.txt", "other\n");
        main = Write("Main.txt", Text());
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
        Write("Main.txt", Text(changed: "CHANGED"));
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public Task TypingInAClosedFilesDiffIsSavedAsTheDiffCloses(DiffPlace place) => InWindow(place, async window =>
    {
        DiffView view = await DiffAsync(window);
        Assert.True(view.IsEditable);
        Assert.False(view.Right.IsReadOnly);
        Type(view);
        Assert.StartsWith("CHANGED", File.ReadAllText(main), StringComparison.Ordinal);
        Assert.Empty(window.EditorTabs.Tabs);
        CloseDiff(window, view);
        Assert.StartsWith(Typed + "CHANGED", File.ReadAllText(main), StringComparison.Ordinal);
        Assert.Null(window.FindOpenDocument(main));
    });

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public Task SavesKeysInAClosedFilesDiffSaveThatFile(DiffPlace place) => InWindow(place, async window =>
    {
        string other = Path.Combine(root, "Other.txt");
        window.OpenSource(other);
        window.Editor.ApplyEdits([new TextEdit(0, 0, "unsaved ")]);
        DiffView view = await DiffAsync(window);
        Type(view);
        view.Right.Focus();
        Press(view, Key.S, Command);
        await Until(() => File.ReadAllText(main).StartsWith(Typed, StringComparison.Ordinal));
        Assert.StartsWith(Typed, File.ReadAllText(main), StringComparison.Ordinal);
        Assert.Equal("other\n", File.ReadAllText(other));
        Press(view, Key.S, Command | KeyModifiers.Shift);
        await Until(() => File.ReadAllText(other).StartsWith("unsaved ", StringComparison.Ordinal));
        Assert.Equal("unsaved other\n", File.ReadAllText(other));
    });

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public Task AFileDeletedUnderItsDiffIsNotWrittenBack(DiffPlace place) => InWindow(place, async window =>
    {
        DiffView view = await DiffAsync(window);
        Type(view);
        File.Delete(main);
        window.Forget(main);
        Assert.False(File.Exists(main));
        Assert.Null(window.InlineDiffView);
        Assert.Empty(window.OwnedWindows.OfType<DiffWindow>());
    });

    [AvaloniaFact]
    public Task ComparingTwoFilesEditsTheSecondThoughNoTabShowsIt() => InWindow(DiffPlace.Window, async window =>
    {
        DiffView view = (await window.CompareFilesAsync(Path.Combine(root, "Other.txt"), main))!.View;
        Settle(view);
        Type(view);
        CloseDiff(window, view);
        Assert.StartsWith(Typed, File.ReadAllText(main), StringComparison.Ordinal);
    });

    [AvaloniaFact]
    public Task AFileShownInTwoDiffsClosesWithTheLast() => InWindow(DiffPlace.Window, async window =>
    {
        DiffView first = await DiffAsync(window);
        DiffView second = (await window.CompareFilesAsync(Path.Combine(root, "Other.txt"), main))!.View;
        Assert.Same(first.Right.Document, second.Right.Document);
        Type(first);
        CloseDiff(window, first);
        Assert.StartsWith("CHANGED", File.ReadAllText(main), StringComparison.Ordinal);
        CloseDiff(window, second);
        Assert.StartsWith(Typed, File.ReadAllText(main), StringComparison.Ordinal);
    });

    [AvaloniaFact]
    public Task OpeningTheFileUnderItsDiffShowsTheSameTextAndItsTabOutlivesTheDiff() => InWindow(DiffPlace.Window, async window =>
    {
        DiffView view = await DiffAsync(window);
        Type(view);
        window.OpenSource(main);
        Assert.Same(view.Right.Document, window.Editor.Document);
        CloseDiff(window, view);
        Assert.StartsWith("CHANGED", File.ReadAllText(main), StringComparison.Ordinal);
        Assert.True(window.ShownDocument!.IsModified);
        Assert.Single(window.EditorTabs.Tabs);
    });

    [AvaloniaFact]
    public Task ATabClosedUnderItsDiffLeavesTheDiffsEditsSaved() => InWindow(DiffPlace.Window, async window =>
    {
        window.OpenSource(main);
        DiffView view = await DiffAsync(window);
        Assert.True(window.CloseTab(window.ShownDocument!));
        Assert.Empty(window.EditorTabs.Tabs);
        Type(view);
        CloseDiff(window, view);
        Assert.StartsWith(Typed, File.ReadAllText(main), StringComparison.Ordinal);
        Assert.Null(window.FindOpenDocument(main));
    });

    [AvaloniaFact]
    public Task EditsThatCannotBeSavedStayOpenInATab() => InWindow(DiffPlace.Window, async window =>
    {
        DiffView view = await DiffAsync(window);
        Type(view);
        File.SetAttributes(main, FileAttributes.ReadOnly);
        CloseDiff(window, view);
        Assert.True(Assert.Single(window.EditorTabs.Tabs).Document.IsModified);
        Assert.StartsWith(Typed, window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        Assert.Contains("stays open, unsaved", window.StatusText, StringComparison.Ordinal);
        File.SetAttributes(main, FileAttributes.Normal);
    });

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public Task LeavingTheFolderWithoutSavingWritesNothing(DiffPlace place) => InWindow(place, async window =>
    {
        DiffView view = await DiffAsync(window);
        Type(view);
        // What Don't Save goes on to: the folder is closed, its files let go of as they are on disk.
        await window.CloseProjectAsync();
        Assert.StartsWith("CHANGED", File.ReadAllText(main), StringComparison.Ordinal);
        Assert.Null(window.InlineDiffView);
        Assert.Empty(window.OwnedWindows.OfType<DiffWindow>());
    });

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public async Task ClosingTheWindowSavesWhatWasTypedInAClosedFilesDiff(DiffPlace place)
    {
        EditorWindow window = await OpenAsync(place);
        DiffView view = await DiffAsync(window);
        Type(view);
        window.Close();
        await Until(() => !window.IsVisible);
        Assert.StartsWith(Typed, File.ReadAllText(main), StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public Task JumpToSourceKeepsTheEditsAndTheirUndo(DiffPlace place) => InWindow(place, async window =>
    {
        DiffView view = await DiffAsync(window);
        TextDocument text = view.Right.Document;
        Type(view);
        Assert.Null(window.Actions.Registry.Run(A.DiffJumpToSource, new ActionContext(window.Editor, view.Right)));
        await Until(() => window.SourcePath == main);
        Assert.Same(text, window.Editor.Document);
        Assert.True(window.ShownDocument!.IsModified);
        Assert.True(text.CanUndo);
        Assert.Null(window.InlineDiffView);
        Assert.Empty(window.OwnedWindows.OfType<DiffWindow>());
    });

    [AvaloniaFact]
    public Task AFileOnlyADiffHasOpenIsInNoListOfOpenFiles() => InWindow(DiffPlace.Window, async window =>
    {
        window.OpenSource(Path.Combine(root, "Other.txt"));
        DiffView view = await DiffAsync(window);
        Assert.NotNull(window.FindOpenDocument(main));
        Assert.DoesNotContain(window.SwitcherRows(), row => row.ToString()!.Contains("Main.txt", StringComparison.Ordinal));
        CloseDiff(window, view);
    });

    [AvaloniaFact]
    public Task AClosedFilesDiffFollowsTheDiskUntilItIsEdited() => InWindow(DiffPlace.Window, async window =>
    {
        DiffView view = await DiffAsync(window);
        Write("Main.txt", Text(changed: "OUTSIDE"));
        await window.Vcs.RefreshAsync();
        await Until(() => view.Right.Document.Snapshot.ToString().StartsWith("OUTSIDE", StringComparison.Ordinal));
        Assert.StartsWith("OUTSIDE", view.Right.Document.Snapshot.ToString(), StringComparison.Ordinal);
        Assert.False(window.FindOpenDocument(main) is null);
        CloseDiff(window, view);
        Assert.StartsWith("OUTSIDE", File.ReadAllText(main), StringComparison.Ordinal);
    });

    [AvaloniaFact]
    public Task ADiffsSidesTakeTheEditorsSettingsFollowThemAndZoomEveryEditor() => InWindow(DiffPlace.Window, async window =>
    {
        window.SettingsKept.Update(s => s with { EditorFontSize = 18, EditorLineSpacing = 1.5 });
        DiffView view = await DiffAsync(window);
        CodeEditor[] sides = [view.Left, view.Right];
        Assert.All(sides, side => Assert.Equal((18, 1.5), (side.FontSize, side.LineSpacing)));
        window.SettingsKept.Update(s => s with { EditorFontSize = 20, EditorLineSpacing = 1.2, WheelZoom = true });
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.All(sides, side => Assert.Equal((20, 1.2), (side.FontSize, side.LineSpacing)));

        Window shown = (Window)TopLevel.GetTopLevel(view)!;
        shown.UpdateLayout();
        Point over = view.Left.TranslatePoint(new Point(view.Left.Bounds.Width / 2, view.Left.Bounds.Height / 2), shown)!.Value;
        shown.MouseWheel(over, new Vector(0, 1), (RawInputModifiers)Command);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.All(sides, side => Assert.Equal(21, side.FontSize));
        Assert.Equal(21, window.Editor.FontSize);
    });

    [AvaloniaTheory]
    [InlineData(DiffPlace.Window)]
    [InlineData(DiffPlace.Tab)]
    public async Task SoftWrapWrapsADiffAloneWithItsChangesStillFacing(DiffPlace place)
    {
        WriteWide();
        await InWindow(place, async window =>
        {
            DiffView view = await DiffAsync(window);
            Assert.Equal(2, view.Hunks.Count);
            Assert.False(Wrapped(view.Left) || Wrapped(view.Right));
            Choose(view.SettingsButton, "Soft-Wrap");
            Settle(view);
            Assert.True(Wrapped(view.Left) && Wrapped(view.Right));
            Banded(view, 2);
            view.Right.ScrollTo(new Vector(0, view.Right.HeightOf(view.Hunks[1].NewStart - 5)));
            Settle(view);
            Faces();
            view.Left.ScrollTo(new Vector(0, view.Left.HeightOf(view.Hunks[1].OldStart - 8)));
            Settle(view);
            Faces();
            Banded(view, 2);
            Picture(view, $"diff-wrapped-{place}");
            view.Right.ScrollTo(default);
            Settle(view);
            Picture(view, $"diff-wrapped-top-{place}");

            view.Right.Focus();
            SoftWrapKeys(view);
            Assert.False(view.SoftWrap || Wrapped(view.Left) || Wrapped(view.Right));
            Banded(view, 2);
            Assert.False(window.SettingsKept.Value.DiffSoftWrap);
            CloseDiff(window, view);

            window.SettingsKept.Update(s => s with { DiffSoftWrap = true });
            view = await DiffAsync(window);
            Settle(view);
            Assert.True(view.SoftWrap && Wrapped(view.Left) && Wrapped(view.Right));
            Banded(view, 2);

            void Faces()
            {
                double left = view.Left.HeightOf(view.Hunks[1].OldStart) - view.Left.ScrollOffset.Y;
                double right = view.Right.HeightOf(view.Hunks[1].NewStart) - view.Right.ScrollOffset.Y;
                Assert.Equal(left, right, 1.0);
                Assert.InRange(left, 0, view.Left.Bounds.Height);
            }
        });
    }

    [AvaloniaFact]
    public async Task AMergesPanesTakeTheEditorsSizeAndItsSettingsAndKeysWrapThem()
    {
        Git("checkout", "-q", "--", "Main.txt");
        string[] lines = [.. Enumerable.Range(0, 120).Select(i => $"line {i}")];
        lines[4] = Wide;
        Commit("base", lines);
        Git("checkout", "-q", "-b", "feature");
        Commit("theirs", [.. lines.Select((l, i) => i switch { 1 => "theirs", 10 => Wide + Wide, _ => l })]);
        Git("checkout", "-q", "main");
        Commit("ours", [.. lines.Select((l, i) => i switch { 1 => "ours", 110 => "ours too", _ => l })]);
        Git("merge", "-q", "feature");

        await InWindow(DiffPlace.Window, async window =>
        {
            window.SettingsKept.Update(s => s with { EditorFontSize = 16 });
            await Until(() => window.Vcs.Conflicts.Count == 1);
            Task<bool> merging = window.MergeAsync(main);
            await Until(() => window.OwnedWindows.OfType<MergeWindow>().Any());
            MergeWindow merge = Assert.Single(window.OwnedWindows.OfType<MergeWindow>());
            MergeView view = merge.View;
            CodeEditor[] panes = [view.Left, view.Result, view.Right];
            Settle(view);
            Assert.All(panes, pane => Assert.Equal(16, pane.FontSize));
            Assert.DoesNotContain(panes, Wrapped);

            view.Result.Focus();
            Press(view, Key.D, Command | KeyModifiers.Shift);
            Assert.True(view.SettingsButton.ContextMenu!.IsOpen);
            view.SettingsButton.ContextMenu.Close();
            Choose(view.SettingsButton, "Soft-Wrap");
            Settle(view);
            Assert.All(panes, pane => Assert.True(Wrapped(pane)));
            Banded(view, 3);
            Picture(view, "merge-wrapped");
            foreach (CodeEditor pane in panes)
            {
                pane.ScrollTo(new Vector(0, pane.HeightOf(105)));
                Settle(view);
                double[] tops = [.. panes.Select(p => p.HeightOf(110) - p.ScrollOffset.Y)];
                Assert.All(tops, top => Assert.Equal(tops[0], top, 1.0));
                Assert.InRange(tops[0], 0, pane.Bounds.Height);
                pane.ScrollTo(default);
                Settle(view);
            }
            view.Left.Focus();
            SoftWrapKeys(view);
            Assert.DoesNotContain(panes, Wrapped);
            merge.Close();
            await Until(() => merging.IsCompleted);
        });
    }

    /// <summary>The file's text: 120 lines, <paramref name="changed"/> in the first's place.</summary>
    private static string Text(string changed = "line 0") => Joined([changed, .. Enumerable.Range(1, 119).Select(i => $"line {i}")]);

    private static string Joined(IEnumerable<string> lines) => string.Concat(lines.Select(l => l + "\n"));

    /// <summary>The file committed with a wide line, then that line wider and one far under it changed.</summary>
    private void WriteWide()
    {
        string[] lines = [.. Enumerable.Range(0, 120).Select(i => $"line {i}")];
        lines[10] = Wide;
        Commit("wide", lines);
        lines[10] = Wide + " and " + Wide;
        lines[100] = "changed";
        Write("Main.txt", Joined(lines));
    }

    private void Commit(string message, string[] lines)
    {
        Write("Main.txt", Joined(lines));
        Git("commit", "-q", "-am", message);
    }

    private async Task InWindow(DiffPlace place, Func<EditorWindow, Task> test)
    {
        EditorWindow window = await OpenAsync(place);
        try
        {
            await test(window);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenAsync(DiffPlace place)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.SettingsKept.Update(s => s with { OpenDiffsIn = place });
        await Until(() => window.Vcs.Changes.Count > 0);
        window.UpdateLayout();
        return window;
    }

    private async Task<DiffView> DiffAsync(EditorWindow window)
    {
        DiffView view = (await window.ShowDiffAsync(main))?.View ?? window.InlineDiffView!;
        Settle(view);
        return view;
    }

    private static void CloseDiff(EditorWindow window, DiffView view)
    {
        if (window.InlineDiffView == view)
        {
            window.CloseInlineDiff();
        }
        else
        {
            ((Window)TopLevel.GetTopLevel(view)!).Close();
        }
    }

    /// <summary>Types at the start of the diff's right side, as its keys do.</summary>
    private static void Type(DiffView view)
    {
        view.Right.Focus();
        view.Right.GoTo(new TextPosition(0, 0));
        ((Window)TopLevel.GetTopLevel(view)!).KeyTextInput(Typed);
        Assert.StartsWith(Typed, view.Right.Document.Snapshot.ToString(), StringComparison.Ordinal);
    }

    private static void Press(Visual within, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        ((Window)TopLevel.GetTopLevel(within)!).KeyPress(key, (RawInputModifiers)modifiers, PhysicalKey.None, null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Soft-Wrap's own keys, a chord.</summary>
    private static void SoftWrapKeys(Control view)
    {
        Press(view, Key.E, Command);
        Press(view, Key.W);
        Settle(view);
    }

    private static void Choose(Button settings, string item)
    {
        MenuItem chosen = settings.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, item));
        chosen.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static void Settle(Control view)
    {
        for (int i = 0; i < 4; i++)
        {
            (TopLevel.GetTopLevel(view) as Window)?.CaptureRenderedFrame()?.Dispose();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    private static bool Wrapped(CodeEditor pane) => pane.SoftWrap && pane.RowsShown > pane.Document.Snapshot.LineCount;

    /// <summary>The strips' buttons stand where their changes' lines stand now.</summary>
    private static void Banded(Control view, int changes)
    {
        foreach (DiffStrip strip in view.GetVisualDescendants().OfType<DiffStrip>())
        {
            double[] placed = [.. strip.GetVisualChildren().OfType<Button>().Where(b => b.IsVisible).Select(b => b.Bounds.Center.Y)];
            Rect[] icons = [.. Enumerable.Range(0, changes).SelectMany(i => new[] { strip.Icon(i, false), strip.Icon(i, true) }).OfType<Rect>()];
            Assert.All(placed, y => Assert.Contains(icons, i => Math.Abs(i.Center.Y - y) < 1));
            Assert.All(icons.Where(i => i.Top >= 0 && i.Bottom <= strip.Bounds.Height), i => Assert.Contains(placed, y => Math.Abs(i.Center.Y - y) < 1));
        }
    }

    private static void Picture(Control view, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            using var frame = ((Window)TopLevel.GetTopLevel(view)!).CaptureRenderedFrame();
            frame?.Save(Path.Combine(folder, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    /// <summary>Waits, the UI thread turning, until <paramref name="done"/> holds or ten seconds pass.</summary>
    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        File.WriteAllText(path, text);
        return path;
    }

    private void Git(params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        git.StandardOutput.ReadToEnd();
        git.WaitForExit();
    }
}
