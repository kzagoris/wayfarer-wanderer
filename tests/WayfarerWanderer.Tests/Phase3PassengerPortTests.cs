using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;
using E = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>Focused coverage for the Phase 3 Passenger ports: diff arrival &amp; full-width new/deleted diffs, Git late-event
/// read suppression, relative line numbers &amp; migration, Copy Path with Line, bounded inline colour swatches &amp; picker,
/// whole-tab overflow behind Hidden Tabs, worktree removal progress, and disabled Undo/Redo.</summary>
public sealed class Phase3PassengerPortTests : IDisposable
{
    private readonly List<string> folders = [];

    public void Dispose()
    {
        foreach (string folder in folders)
        {
            TestFolders.Delete(folder);
        }
    }

    private string TempFolder(string prefix)
    {
        string path = TestFolders.Create(prefix);
        folders.Add(path);
        return path;
    }

    private static void Git(string folder, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using Process process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
    }

    private static EditorWindow CreateWindow() => new(null) { Width = 1152, Height = 702 };

    // Item 1: Diffs open at first change & full width for added/deleted files.
    [AvaloniaFact]
    public async Task DiffOpensAtFirstChangeAndNewOrDeletedUsesFullWidth()
    {
        string root = TempFolder("wayfarer-p3-diff-");
        Git(root, "init", "-q", "-b", "main");
        Git(root, "config", "user.name", "Test");
        Git(root, "config", "user.email", "test@example.invalid");
        static string Lines(params int[] changed) => string.Concat(Enumerable.Range(1, 200).Select(i => changed.Contains(i) ? $"line {i} changed\n" : $"line {i}\n"));
        string longFile = Path.Combine(root, "Long.txt");
        string deletedFile = Path.Combine(root, "Gone.txt");
        string addedFile = Path.Combine(root, "Added.txt");
        File.WriteAllText(longFile, Lines());
        File.WriteAllText(deletedFile, "goodbye\nworld\n");
        Git(root, "add", ".");
        Git(root, "commit", "-q", "-m", "initial");
        File.WriteAllText(longFile, Lines(121, 170));
        File.WriteAllText(addedFile, "hello\nnew file\n");
        File.Delete(deletedFile);

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root);
            await Wait.UntilAsync(() => window.Vcs.Branch == "main", "repository read");
            window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Tab });

            await window.ShowDiffAsync(longFile);
            DiffView diff = Assert.IsType<DiffView>(window.InlineDiffView);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(120, diff.Right.CaretPosition.Line);

            // Stood / StandAt round-trips caret and scroll.
            diff.Step(1);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(169, diff.Right.CaretPosition.Line);
            SidesAt saved = diff.Stood;
            diff.Right.GoTo(new TextPosition(0, 0));
            diff.StandAt(saved);
            Assert.Equal(169, diff.Right.CaretPosition.Line);

            // New file shows right side full width, tagged "New file", no EmptyState.
            await window.ShowDiffAsync(addedFile);
            DiffView added = Assert.IsType<DiffView>(window.InlineDiffView);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(added.Left.IsVisible);
            Assert.True(added.Right.IsVisible);
            Assert.True(added.Right.Bounds.Width >= added.Bounds.Width - 2, $"New file side was {added.Right.Bounds.Width:0} of {added.Bounds.Width:0}");
            Assert.Contains(added.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "New file");
            Assert.DoesNotContain(added.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible);

            // Deleted file shows left side full width, tagged "Deleted file", no EmptyState.
            await window.ShowDiffAsync(deletedFile);
            DiffView deleted = Assert.IsType<DiffView>(window.InlineDiffView);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(deleted.Left.IsVisible);
            Assert.False(deleted.Right.IsVisible);
            Assert.True(deleted.Left.Bounds.Width >= deleted.Bounds.Width - 2, $"Deleted file side was {deleted.Left.Bounds.Width:0} of {deleted.Bounds.Width:0}");
            Assert.Contains(deleted.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Deleted file");
            Assert.DoesNotContain(deleted.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // Item 2: Avoid redundant Git reads after own commands.
    [AvaloniaFact]
    public async Task LateGitWatcherNotificationAfterOwnCommandSkipsRedundantRead()
    {
        string root = TempFolder("wayfarer-p3-git-");
        Git(root, "init", "-q", "-b", "main");
        Git(root, "config", "user.name", "Test");
        Git(root, "config", "user.email", "test@example.invalid");
        File.WriteAllText(Path.Combine(root, "App.java"), "class App {}\n");
        Git(root, "add", ".");
        Git(root, "commit", "-q", "-m", "initial");

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root);
            await Wait.UntilAsync(() => window.Vcs.Branch == "main", "repository read");

            VcsOutcome created = await window.Vcs.NewBranchAtAsync("feature", "HEAD");
            Assert.True(created.Succeeded, created.Message);
            await window.Vcs.RefreshAsync();
            long readsAfterOwn = window.Vcs.StatusReads;

            // Simulated late OS notification for the state Wayfarer already read: must skip.
            await window.Vcs.FolderChangedAsync(gitMoved: true, lost: false);
            Assert.Equal(readsAfterOwn, window.Vcs.StatusReads);

            // Lost/overflowed watcher events must still read.
            await window.Vcs.FolderChangedAsync(gitMoved: true, lost: true);
            Assert.True(window.Vcs.StatusReads > readsAfterOwn);
            long readsAfterLost = window.Vcs.StatusReads;

            // External git commit changes GitState hash and must be read.
            Git(root, "commit", "-q", "--allow-empty", "-m", "external");
            await window.Vcs.FolderChangedAsync(gitMoved: true, lost: false);
            Assert.True(window.Vcs.StatusReads > readsAfterLost);
        }
        finally
        {
            window.Close();
        }
    }

    // Item 3: Relative line numbers and showLineNumbers migration.
    [AvaloniaFact]
    public async Task RelativeLineNumbersWorkAndLegacyShowLineNumbersMigrates()
    {
        JsonObject legacy = new() { ["showLineNumbers"] = false };
        AppSettings.Renamed(legacy);
        Assert.False(legacy.ContainsKey("showLineNumbers"));
        Assert.Equal(nameof(LineNumbering.Off), legacy["lineNumbers"]?.GetValue<string>());

        string root = TempFolder("wayfarer-p3-rnu-");
        string file = Path.Combine(root, "Lines.txt");
        File.WriteAllText(file, string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}\n")));

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root);
            window.OpenSource(file);
            window.SettingsKept.Update(s => s with { LineNumbers = LineNumbering.Relative });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LineNumbering.Relative, window.Editor.LineNumbers);
            Assert.Equal("Line numbers", Declared.LineNumbers.Row!.Label);
            window.Editor.GoTo(new TextPosition(4, 0));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, window.Editor.CaretPosition.Line);
        }
        finally
        {
            window.Close();
        }
    }

    // Item 4: Copy Path with Line in editor, diff sides, and Local History refusal.
    [AvaloniaFact]
    public async Task CopyPathWithLineFormatsEditorAndDiffSidesAndRefusesNoFileSide()
    {
        TextDocument doc = new("one\ntwo\nthree\nfour\n");
        TextSnapshot snap = doc.Snapshot;
        Assert.Equal("src/App.java:2", LinePlaces.WithLines("src/App.java", snap, new Selection(snap.GetLineStart(1) + 1, snap.GetLineStart(1) + 1)));
        Assert.Equal("src/App.java:2-3", LinePlaces.WithLines("src/App.java", snap, new Selection(snap.GetLineStart(1), snap.GetLineStart(3))));
        Assert.Equal("HEAD:src/App.java:2-4", LinePlaces.WithLines(LinePlaces.OfVersion("HEAD", "src/App.java"), snap, new Selection(snap.GetLineStart(1), snap.GetLineStart(3) + 2)));

        string root = TempFolder("wayfarer-p3-pathline-");
        Git(root, "init", "-q", "-b", "main");
        Git(root, "config", "user.name", "Test");
        Git(root, "config", "user.email", "test@example.invalid");
        string file = Path.Combine(root, "Sample.java");
        File.WriteAllText(file, "line1\nline2\nline3\nline4\n");
        Git(root, "add", ".");
        Git(root, "commit", "-q", "-m", "initial");
        File.WriteAllText(file, "line1\nline2-edited\nline3\nline4\n");

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            Assert.NotNull(window.Actions.Registry[A.CopyPathWithLine]);
            Assert.True(MainMenuPlaces.Of(A.CopyPathWithLine).Count > 0);
            Assert.Equal(Refusals.NoFile, window.Actions.Registry.WhyNot(A.CopyPathWithLine, window.Actions.Registry.Context()));

            await window.OpenWorkspaceAsync(root);
            await Wait.UntilAsync(() => window.Vcs.Branch == "main", "repository read");
            window.OpenSource(file);
            window.Editor.Selections = SelectionSet.Single(new Selection(window.Editor.Document.Snapshot.GetLineStart(1), window.Editor.Document.Snapshot.GetLineStart(3)));
            Assert.Equal("Sample.java:2-3", window.PathWithLine(new ActionContext(window.Editor, window.Editor)));

            window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Tab });
            await window.ShowDiffAsync(file);
            DiffView diff = Assert.IsType<DiffView>(window.InlineDiffView);
            diff.Right.GoTo(new TextPosition(1, 0));
            Assert.Equal("Sample.java:2", window.PathWithLine(new ActionContext(window.Editor, diff.Right)));
            diff.Left.Selections = SelectionSet.Single(new Selection(diff.Left.Document.Snapshot.GetLineStart(0), diff.Left.Document.Snapshot.GetLineStart(2)));
            Assert.Equal("HEAD:Sample.java:1-2", window.PathWithLine(new ActionContext(window.Editor, diff.Left)));

            // A diff whose left side has no file/version (like Local History) refuses Copy Path with Line.
            DiffView noLeft = new("Sample.java", FileDiff.Compare("a\n", new TextDocument("b\n").Snapshot), new TextDocument("b\n"), editable: false)
            {
                Places = (null, "Sample.java"),
            };
            Assert.Equal(Refusals.LinesOfNoFile, window.Actions.Registry.WhyNot(A.CopyPathWithLine, new ActionContext(window.Editor, noLeft.Left)));
        }
        finally
        {
            window.Close();
        }
    }

    // Item 5: Bounded inline colour swatches & colour picker.
    [AvaloniaFact]
    public async Task InlineColourSwatchesScanBoundedlyAndPickerReplacesOriginalFormat()
    {
        // Unit checks: CSS, JavaFX, Compose, AWT, and size bounds.
        TextDocument cssDoc = new("body { color: #4169E1; background: rgb(220, 20, 60); border-color: hsl(120, 100%, 25%); }\n");
        IReadOnlyList<InlayHint> cssSwatches = ColourSwatches.Scan("theme.css", cssDoc.Snapshot);
        Assert.Equal(3, cssSwatches.Count);
        Assert.Equal("#FF4169E1", cssSwatches[0].Label);
        Assert.Equal("#FFDC143C", cssSwatches[1].Label);
        Assert.Equal("#FF008000", cssSwatches[2].Label);
        Assert.Equal("#AA0000", ((ColourAt)cssSwatches[0].Data!).FormatReplacement(new Argb(255, 0xAA, 0, 0)));
        Assert.Equal("rgb(170, 0, 0)", ((ColourAt)cssSwatches[1].Data!).FormatReplacement(new Argb(255, 0xAA, 0, 0)));

        TextDocument ktDoc = new("val a = Color(0xFF4169E1)\nval b = Color.web(\"#1e90ff\")\nval c = new Color(10, 20, 30)\n");
        IReadOnlyList<InlayHint> ktSwatches = ColourSwatches.Scan("Theme.kt", ktDoc.Snapshot);
        Assert.Equal(3, ktSwatches.Count);
        Assert.Equal("Color(0xFFAA0000)", ((ColourAt)ktSwatches[0].Data!).FormatReplacement(new Argb(255, 0xAA, 0, 0)));
        Assert.Equal("Color.web(\"#aa0000\")", ((ColourAt)ktSwatches[1].Data!).FormatReplacement(new Argb(255, 0xAA, 0, 0)));
        Assert.Equal("new Color(170, 0, 0)", ((ColourAt)ktSwatches[2].Data!).FormatReplacement(new Argb(255, 0xAA, 0, 0)));

        TextDocument named = new("Color.RED; Color.Red; java.awt.Color.RED; javafx.scene.paint.Color.RED;");
        InlayHint fx = Assert.Single(ColourSwatches.Scan("Theme.java", named.Snapshot));
        Assert.Equal("javafx.scene.paint.Color.rgb(1, 2, 3)", ((ColourAt)fx.Data!).FormatReplacement(new Argb(255, 1, 2, 3)));

        // Long minified line and oversized file are skipped safely.
        string longLine = new string(' ', ColourSwatches.MaxLineLength + 10) + "#4169E1\n";
        Assert.Empty(ColourSwatches.Scan("min.css", new TextDocument(longLine).Snapshot));

        // End-to-end picker flow in EditorWindow.
        string root = TempFolder("wayfarer-p3-colour-");
        string css = Path.Combine(root, "styles.css");
        File.WriteAllText(css, ".hero { color: #4169E1; background: #DDA0DD; }\n");

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root);
            window.OpenSource(css);
            await Wait.UntilAsync(() => window.Editor.Decorations?.Swatches.Count == 2, "inline colour swatches to appear");
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            InlayHint second = window.Editor.Decorations!.Swatches[1];
            Rect box = Assert.NotNull(window.Editor.SwatchBox(second.Offset));
            Point chip = box.Center;
            window.MouseDown(window.Editor.TranslatePoint(chip, window)!.Value, MouseButton.Left);
            window.MouseUp(window.Editor.TranslatePoint(chip, window)!.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            ColourPicker picker = Assert.IsType<ColourPicker>(window.SearchShown);
            Assert.Equal("#DDA0DD", window.PickingColour);
            picker.HexBox.Text = "#AA0000";
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(".hero { color: #4169E1; background: #AA0000; }\n", window.Editor.Document.Snapshot.ToString());
            Assert.Null(window.PickingColour);
        }
        finally
        {
            window.Close();
        }
    }

    // Item 6: Whole overflowing tabs behind Hidden Tabs + HandsBack flush trailing button.
    [AvaloniaFact]
    public void OverflowingToolTabsGoWholeBehindHiddenTabsAndHandBackSpace()
    {
        ToolTabs.Strip<int> tabs = new();
        string[] names = ["Structured Logs", "Traces", "Paths to Roots", "Key Paths", "Environment", "Ports"];
        for (int i = 0; i < names.Length; i++)
        {
            ToggleButton tab = tabs.Add(i, names[i], close: i % 2 == 1 ? () => { } : null);
            if (i == 5)
            {
                ToolButtons.Grey(tab, "No ports yet");
            }
        }
        tabs.Choice = 3;
        Button trailing = new() { Content = "Run" };
        ShrinkingRow header = new() { Spacing = Gaps.Tight, Children = { tabs, trailing } };
        Window host = new() { Width = 300, Height = 120, Content = new Border { Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Child = header } };
        host.Show();
        try
        {
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            ShrinkingRow row = Assert.IsType<ShrinkingRow>(tabs.Toggles[0].GetVisualParent());
            ToggleButton[] standing = [.. tabs.Toggles.Where(t => !row.GoneWhole.Contains(t))];
            Assert.Contains(tabs[3], standing);
            Assert.NotEmpty(row.GoneWhole);
            Assert.True(row.Lister is { IsEffectivelyVisible: true }, "Hidden Tabs button should show when tabs overflow");
            Assert.All(standing, tab =>
            {
                Assert.True(tab.Bounds.Width >= tab.DesiredSize.Width - 0.5, "Visible tab should stand whole");
                Assert.Null(tab.Clip);
            });
            Assert.DoesNotContain(tabs.Toggles, tab => tab.Opacity > 0 && row.GoneWhole.Contains(tab));

            double listerRight = row.Lister!.TranslatePoint(new Point(row.Lister.Bounds.Width, 0), host)!.Value.X;
            double trailingLeft = trailing.TranslatePoint(default, host)!.Value.X;
            Assert.True(Math.Abs(trailingLeft - listerRight - Gaps.Tight) < 1.5,
                $"Trailing button at {trailingLeft:0.#} should stand flush after Hidden Tabs at {listerRight:0.#}");
        }
        finally
        {
            host.Close();
        }
    }

    // Item 7: Worktree removal progress (WorktreeRow.Following + WorktreesPopup & BranchesPanel state).
    [Fact]
    public void WorktreeRowFollowsRemovalProgressAndFailure()
    {
        WorktreeInfo main = new("/repo", "abc", "refs/heads/main", IsMain: true);
        WorktreeInfo one = new("/repo-one", "def", "refs/heads/one", IsMain: false);
        WorktreeInfo two = new("/repo-two", "ghi", "refs/heads/two", IsMain: false);
        IReadOnlyList<WorktreeRow> rows =
        [
            new("main", "repo", main, Here: true),
            new("one", "repo-one", one, Here: false),
            new("two", "repo-two", two, Here: false),
        ];

        rows = WorktreeRow.Following(rows, w => w == one ? new WorktreeRemoval() : null);
        Assert.True(rows[1].Going);
        Assert.Equal("being removed", WorktreesPopup.Removing(rows[1].Removal));

        // Gone leaves the list.
        IReadOnlyList<WorktreeRow> gone = WorktreeRow.Following(rows, _ => null);
        Assert.Equal(["main", "two"], gone.Select(r => r.Label));

        // Failed stays with its reason, then clears once forgotten.
        IReadOnlyList<WorktreeRow> failed = WorktreeRow.Following(rows, w => w == one ? new WorktreeRemoval("held by another process") : null);
        Assert.Equal(3, failed.Count);
        Assert.False(failed[1].Going);
        Assert.Equal("held by another process", failed[1].Removal?.Stayed);
        Assert.Equal("not removed", WorktreesPopup.Removing(failed[1].Removal));
        IReadOnlyList<WorktreeRow> cleared = WorktreeRow.Following(failed, _ => null);
        Assert.Equal(3, cleared.Count);
        Assert.Null(cleared[1].Removal);
    }

    // Item 8: Disabled Undo/Redo with concrete WhyNot.
    [AvaloniaFact]
    public async Task UndoAndRedoGreyWhenNothingToStep()
    {
        string root = TempFolder("wayfarer-p3-undo-");
        string file = Path.Combine(root, "Edit.txt");
        File.WriteAllText(file, "hello\n");

        EditorWindow window = CreateWindow();
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root);
            window.OpenSource(file);
            window.Editor.Focus();
            Dispatcher.UIThread.RunJobs();
            ActionContext ctx() => new(window.Editor, window.Editor);

            Assert.Equal(Refusals.NothingToUndo, window.Actions.Registry.WhyNot(E.Undo, ctx()));
            Assert.Equal(Refusals.NothingToRedo, window.Actions.Registry.WhyNot(E.Redo, ctx()));

            window.Editor.ApplyEdits([new TextEdit(0, 0, "X")]);
            Assert.Null(window.Actions.Registry.WhyNot(E.Undo, ctx()));
            Assert.Equal(Refusals.NothingToRedo, window.Actions.Registry.WhyNot(E.Redo, ctx()));

            Assert.Null(window.Actions.Registry.Run(E.Undo, ctx()));
            Assert.Equal("hello\n", window.Editor.Document.Snapshot.ToString());
            Assert.Equal(Refusals.NothingToUndo, window.Actions.Registry.WhyNot(E.Undo, ctx()));
            Assert.Null(window.Actions.Registry.WhyNot(E.Redo, ctx()));

            Assert.Null(window.Actions.Registry.Run(E.Redo, ctx()));
            Assert.Equal("Xhello\n", window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }
}
