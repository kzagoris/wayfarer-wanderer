using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger post-v0.5.3 (v0.5.4-dev) shell improvements, ported: Find matches drawn and routed one way, Open
/// Worktree… Delete with the keymap's Delete, bound buttons greying through ActionButtons.Follow, a line's usages listed
/// once, a server's folding ranges, cards staying inside the editor as they grow, Settings' empty search, Find Action's
/// order, and zips read held to their most.</summary>
public sealed class Passenger054PortTests
{
    [Fact]
    public void AUsagesLineIsListedOnceWithEveryPlaceInItsOrder()
    {
        // Out of order and a place given twice: one line, its places once each, in the line's order.
        SearchMatch[] matches =
        [
            new("/repo/A.java", 3, 10, 5, "hello and hello"),
            new("/repo/B.java", 0, 0, 5, "hello"),
            new("/repo/A.java", 3, 0, 5, "hello and hello"),
            new("/repo/A.java", 3, 0, 5, "hello and hello"),
        ];
        IReadOnlyList<SearchLine> lines = SearchLine.Of(matches);
        Assert.Equal(2, lines.Count);
        Assert.Equal("/repo/A.java", lines[0].Path);
        Assert.Equal([new TextRange(0, 5), new TextRange(10, 5)], lines[0].Places);
    }

    [Fact]
    public void AFilesPlaceNamesItsLineAndWhatTellsItApart()
    {
        Assert.Equal("Main.java:5", FilePlace.Of("/repo/src/Main.java", 4));
        Dictionary<string, string> apart = new() { ["/repo/src/Main.java"] = "Shop.Web" };
        Assert.Equal("Main.java:5 (Shop.Web)", FilePlace.Of("/repo/src/Main.java", 4, apart));
        Assert.Equal("Main.java:5", FilePlace.Of("/repo/src/Main.java", 4, new Dictionary<string, string>()));
    }

    [Fact]
    public void GitWatcherHearsAWorktreeMadeOrGoneAndNotItsIndex()
    {
        Assert.True(GitWatcher.HoldsWorktrees("worktrees"));
        Assert.True(GitWatcher.HoldsWorktrees("worktrees/shop"));
        Assert.False(GitWatcher.HoldsWorktrees("refs/heads"));
        Assert.True(GitWatcher.WorktreeMoves("worktrees"));
        Assert.True(GitWatcher.WorktreeMoves("worktrees/shop"));
        Assert.True(GitWatcher.WorktreeMoves("worktrees/shop/HEAD"));
        Assert.True(GitWatcher.WorktreeMoves("worktrees/shop/locked"));
        Assert.True(GitWatcher.WorktreeMoves("worktrees/shop/gitdir"));
        Assert.False(GitWatcher.WorktreeMoves("worktrees/shop/index"));
        Assert.False(GitWatcher.WorktreeMoves("worktrees/shop/commondir"));
        Assert.False(GitWatcher.WorktreeMoves("refs/heads/main"));
        Assert.True(GitWatcher.MovesAt("/repo/.git/worktrees/shop/HEAD", "/repo/.git"));
        Assert.False(GitWatcher.MovesAt("/repo/.git/worktrees/shop/index", "/repo/.git"));
    }

    [Fact]
    public void TabsInSightCutsTheNextTabOnlyWhereItsIconFits()
    {
        // Three tabs of 100 each, room for two and a bit, hidden-tabs taking 20: the third stands cut only where the
        // room left holds its icon.
        object[] keys = ["a", "b", "c"];
        double[] widths = [100, 100, 100];
        TabsInSight sight = new();
        TabsInSight.Fitted cut = sight.Fit(keys, widths, [14, 14, 14], open: -1, room: 240, lister: 20, fills: true);
        Assert.Equal(2, cut.Cut);
        sight.Forget();
        TabsInSight.Fitted sliver = sight.Fit(keys, widths, [14, 14, 14], open: -1, room: 233, lister: 20, fills: true);
        Assert.Equal(-1, sliver.Cut);
        Assert.False(sliver.Standing[2]);
    }

    [Fact]
    public void AJavaBlockFoldsAtItsBraceFromItsServersRange()
    {
        TextDocument document = new("class A {\n    void go() {\n        String s = \"x\";\n    }\n}\n");
        // As JDT LS answers: the method's range ends past its closer on its own line.
        ServerFoldingRange[] ranges = [new(1, 4, 3, 5, null), new(0, 0, 4, 1, null)];
        FoldList laid = ServerFoldRanges.Laid(document.Snapshot, ranges);
        Assert.Equal(2, laid.Count);
        // The method folds from its first line's end, its closer in the placeholder.
        FoldRegion method = laid.First(r => r.Start == document.Snapshot.GetLine(1).End);
        Assert.Equal("…}", method.Placeholder);
        Assert.True(method.End > document.Snapshot.GetLine(2).End);
    }

    [Fact]
    public void AWholeLineRangeFoldsToTheCloserLinedUpUnderItsOpener()
    {
        TextDocument document = new("class A {\n    void go() {\n        String s = \"x\";\n    }\n}\n");
        // As a server ending ranges with whole lines answers: the method's range ends on the line before its closer.
        ServerFoldingRange[] ranges = [new(1, null, 2, null, null)];
        FoldList laid = ServerFoldRanges.Laid(document.Snapshot, ranges);
        FoldRegion method = Assert.Single(laid);
        // Past the closer on the next line, which lines up under the opener.
        Assert.Equal(document.Snapshot.GetLineStart(3) + "    ".Length + 1, method.End);
    }

    [Fact]
    public void FoldingRangeParsingReadsEndsAndKindsWhereGiven()
    {
        using JsonDocument parsed = JsonDocument.Parse(
            "[{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}," +
            "{\"startLine\":5,\"endLine\":9,\"kind\":\"imports\"}]");
        IReadOnlyList<JvmFoldingRange> ranges = JvmNavigation.ParseFoldingRanges(parsed.RootElement);
        Assert.Equal(new JvmFoldingRange(1, 4, 3, 5, null), ranges[0]);
        Assert.Equal(new JvmFoldingRange(5, null, 9, null, "imports"), ranges[1]);
        Assert.Empty(JvmNavigation.ParseFoldingRanges(JsonDocument.Parse("null").RootElement));
    }

    [Fact]
    public async Task ServerFoldsCarryTheirRegionsThroughAnEdit()
    {
        TextDocument document = new("class A {\n    void go() {\n    }\n}\n");
        ServerFolds folds = new(document);
        await folds.AskAsync(_ => Task.FromResult<IReadOnlyList<ServerFoldingRange>>([new(1, 4, 2, 5, null)]), document, CancellationToken.None);
        Assert.Single(folds.Folds);
        int at = folds.Folds[0].Start;
        document.Edit([new TextEdit(0, 0, "// note\n")], SelectionSet.Single(0), SelectionSet.Single(0));
        // The regions carry through the edit between answers, and the next answer lays them in the new text.
        await folds.AskAsync(_ => Task.FromResult<IReadOnlyList<ServerFoldingRange>>([new(2, 4, 3, 5, null)]), document, CancellationToken.None);
        Assert.Single(folds.Folds);
        Assert.Equal(at + "// note\n".Length, folds.Folds[0].Start);
    }

    [Fact]
    public void ABareStringIsPlainDocumentationWhereTheProtocolMakesItPlain()
    {
        using JsonDocument bare = JsonDocument.Parse("\"a_b *c*\"");
        Assert.False(HoverMarkdown.IsPlain(bare.RootElement));
        Assert.True(HoverMarkdown.IsPlain(bare.RootElement, bareIsPlain: true));
        using JsonDocument plain = JsonDocument.Parse("{\"kind\":\"plaintext\",\"value\":\"x\"}");
        Assert.True(HoverMarkdown.IsPlain(plain.RootElement));
        using JsonDocument markdown = JsonDocument.Parse("{\"kind\":\"markdown\",\"value\":\"x\"}");
        Assert.False(HoverMarkdown.IsPlain(markdown.RootElement));
    }

    [Fact]
    public void AVsixThemeFilePastItsMostIsRefusedByName()
    {
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry manifest = zip.CreateEntry("extension/package.json");
            using (StreamWriter writer = new(manifest.Open()))
            {
                writer.Write("{}");
            }
            ZipArchiveEntry theme = zip.CreateEntry("extension/themes/big-color-theme.json");
            using (Stream entry = theme.Open())
            {
                entry.Write(new byte[ThemeFiles.MostBytes + 1]);
            }
        }
        var file = VsCodeThemes.Vsix(bytes.ToArray(), out string? why);
        Assert.NotNull(file);
        Assert.Null(why);
        (byte[]? read, string? refused) = file!("themes/big-color-theme.json");
        Assert.Null(read);
        Assert.Contains("more than", refused, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void BoundButtonsGreyAsTheirActionDoesWithWhyInTheTip()
    {
        TextDocument document = new("class A {}\n");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            string? why = "Nothing to run: no executable project";
            window.Actions.Registry.Add(new IdeAction("test.followRun", "Run", "Test", _ => { }) { WhyNot = _ => why });
            Button button = new();
            ActionButtons.Bind(button, "test.followRun", window.Actions.Registry, _ => true);
            ActionButtons.Follow(window.Actions.Registry);
            Assert.False(button.IsEnabled);
            Assert.Contains(why, ToolTip.GetTip(button) as string, StringComparison.Ordinal);
            Assert.Equal(why, ToolButtons.WhyGreyed(button));
            why = null;
            ActionButtons.Follow(window.Actions.Registry);
            Assert.True(button.IsEnabled);
            Assert.Null(ToolButtons.WhyGreyed(button));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FindActionWithNothingTypedListsWhatCanRunFirst()
    {
        TextDocument document = new("class A {}\n");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            window.Actions.Registry.Add(new IdeAction("test.alphaGreyed", "Alpha Greyed", "TestGroup", _ => { }) { WhyNot = _ => "cannot run here" });
            window.Actions.Registry.Add(new IdeAction("test.zuluRunnable", "Zulu Runnable", "TestGroup", _ => { }));
            ActionPopup popup = new(window.Actions.Registry, window.Actions.Registry.Context(), []);
            IReadOnlyList<IdeAction> rows = popup.Rows;
            int greyed = rows.ToList().FindIndex(a => a.Id == "test.alphaGreyed");
            int runnable = rows.ToList().FindIndex(a => a.Id == "test.zuluRunnable");
            Assert.True(runnable >= 0 && greyed >= 0 && runnable < greyed, $"runnable at {runnable}, greyed at {greyed}");
            // And "log" finds the Git window by its Log tab, ranked after its own names.
            Assert.Contains(A.ShowGit, window.Actions.Registry.Find("log").Select(a => a.Id).Take(3));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WorktreesPopupRemovesTheChosenOnDeleteAndNotOnBackspace()
    {
        TextDocument document = new("class A {}\n");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        Window host = new() { Width = 400, Height = 300 };
        try
        {
            WorktreeInfo main = new("/repo", "abc", "refs/heads/main", IsMain: true);
            WorktreeInfo shop = new("/repo-shop", "def", "refs/heads/shop", IsMain: false);
            WorktreeInfo feat = new("/repo-feat", "ghi", "refs/heads/feat", IsMain: false);
            List<WorktreeRow> remaining = [new("main", main.Folder, main, true), new("shop", shop.Folder, shop, false), new("feat", feat.Folder, feat, false)];
            int removed = 0;
            WorktreesPopup popup = new("Open Worktree", remaining, async chosen =>
            {
                removed++;
                remaining = [.. remaining.Where(r => r.Worktree != chosen.Worktree)];
                await Task.CompletedTask;
                return remaining;
            });
            host.Content = popup;
            host.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Delete", popup.QueryBox.PlaceholderText, StringComparison.Ordinal);
            // The next row is chosen as it opens (this window's first, then its neighbour).
            popup.Selected = remaining[1];
            RaiseKey(popup.QueryBox, Key.Back);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, removed);
            RaiseKey(popup.QueryBox, Key.Delete);
            for (int i = 0; removed == 0 && i < 50; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.Equal(1, removed);
            Assert.Equal(2, popup.Rows.Count);
            Assert.DoesNotContain(popup.Rows, r => r.Worktree == shop);
        }
        finally
        {
            host.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsSearchThatKeepsNothingOffersClearSearchInThePagesPlace()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            dialog.Query = "zzz-no-such-setting-zzz";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(dialog.Pages);
            Button? clear = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "settings.clearSearch");
            Assert.NotNull(clear);
            clear!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, dialog.Query);
            Assert.NotEmpty(dialog.Pages);
        }
        finally
        {
            dialog.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PaneSplitsMainFirstPutsTheViewsOwnControlsBeforeItsSidePanel()
    {
        TextBox aside = new();
        TextBox main1 = new();
        TextBox main2 = new();
        foreach (TextBox box in new[] { aside, main1, main2 })
        {
            ActionTips.Set(box, A.Find, "Find");
        }
        PaneSplit split = new(new StackPanel { Children = { aside } },
            new StackPanel { Children = { main1, main2 } }, "*,1,*") { FirstAside = true };
        Window host = new() { Width = 400, Height = 200, Content = split };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            List<TextBox> ordered = [.. PaneSplit.MainFirst(new[] { aside, main1, main2 })];
            Assert.Equal([main1, main2, aside], ordered);
            // And Find's and TakeKeys' first search box follows the same rule.
            Assert.Same(main1, SearchBox.FindingIn(split));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task FindWordAtCaretGoesToTheConsoleBarWhereTheKeysAre()
    {
        TextDocument document = new("one two one\n");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            window.Editor.Select(new TextRange(1, 0));
            Assert.True(window.Actions.TryExecute(A.FindWordAtCaret));
            Assert.Equal("one", window.FindBar.QueryBox.Text);
            // In the Terminal its Find Word at Caret greys, saying its Find looks for what is typed in it.
            window.ToolDock.Show(ToolWindowIds.Terminal);
            Dispatcher.UIThread.RunJobs();
            window.TerminalPanel.FocusView();
            Dispatcher.UIThread.RunJobs();
            string? why = window.Actions.Registry[A.FindWordAtCaret]?.WhyNot(window.Actions.Registry.Context());
            Assert.Contains("typed in it", why, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    private static void RaiseKey(Control control, Key key) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = control });
}
