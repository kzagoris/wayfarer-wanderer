using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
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
[Collection(TrashCollection.Name)]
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
        // What a merge, a rebase, a cherry-pick or a revert under way keeps: its end may change nothing else.
        foreach (string kept in new[] { "MERGE_HEAD", "MERGE_MSG", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "rebase-merge", "rebase-merge/done", "rebase-apply/onto" })
        {
            Assert.True(GitWatcher.MovesAt("/repo/.git/" + kept, "/repo/.git"), kept);
        }
        Assert.False(GitWatcher.MovesAt("/repo/.git/objects/ab/cd", "/repo/.git"));
        Assert.False(GitWatcher.MovesAt("/repo/.git/COMMIT_EDITMSG", "/repo/.git"));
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
    public void AKotlinBlockIsCodeThoughItsServerCallsItARegion()
    {
        TextDocument document = new("class A {\n    //region Mine\n    fun run() {\n        println()\n    }\n    //endregion\n}\n");
        // As the Kotlin server 271.3588 answered: each block a region, the region a comment.
        ServerFoldingRange[] ranges = [new(0, 8, 6, 1, "region"), new(1, 4, 5, 15, "comment"), new(2, 14, 4, 5, "region")];
        FoldList laid = ServerFoldRanges.Laid(document.Snapshot, ranges, "//");
        // Only the region folds as its file opens.
        Assert.Equal([FoldKind.Code, FoldKind.Region, FoldKind.Code], laid.Select(r => r.Kind));
        Assert.Equal("…}", laid[2].Placeholder);
    }

    [Theory]
    [InlineData("// #region Mine")]
    [InlineData("//region")]
    [InlineData("// <editor-fold desc=\"Mine\">")]
    public void ARegionsCommentBeginsARegion(string mark)
    {
        TextDocument document = new($"{mark}\nint a;\n// end\n");
        // As JDT LS answers: whole lines, its kind a region.
        Assert.Equal(FoldKind.Region, Assert.Single(ServerFoldRanges.Laid(document.Snapshot, [new(0, null, 2, null, "region")], "//")).Kind);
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

            using (window.Actions.Registry.Work.Begin("test.followRun", "Building"))
            {
                Assert.True(ActionButtons.IsWorking(button));
                why = "The project has closed";
            }
            Assert.False(button.IsEnabled);
            Assert.Equal(why, ToolButtons.WhyGreyed(button));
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
            List<IdeAction> found = [.. window.Actions.Registry.Find("log")];
            int git = found.FindIndex(a => a.Id == A.ShowGit);
            Assert.True(git >= 0, "\"log\" does not find the Git window");
            Assert.All(found.Take(git), before => Assert.Contains(before.Words.Prepend(before.Title), name => name.Contains("log", StringComparison.OrdinalIgnoreCase)));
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
            WorktreesPopup popup = null!;
            popup = new("Open Worktree", remaining, chosen =>
            {
                removed++;
                popup.Follow(w => w == chosen.Worktree ? new WorktreeRemoval() : null);
                popup.Follow(_ => null);
                return Task.CompletedTask;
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
            await Wait.UntilAsync(() => removed > 0);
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

    /// <summary>Opening a second file while the first's server folds are still being asked for must not lay the
    /// first file's ranges in the second's folds, and an edit asks again once typing pauses.</summary>
    [AvaloniaFact]
    public async Task ServerFoldsStayWithTheirFileAcrossSwitchesAndRefreshAfterEdits()
    {
        string root = TestFolders.Create("wayfarer-folds-");
        string aFile = Path.Combine(root, "A.java");
        string bFile = Path.Combine(root, "B.java");
        File.WriteAllText(aFile, "class A {\n    void go() {\n        hello();\n    }\n}\n");
        File.WriteAllText(bFile, "class B {\n    void stop() {\n        halt();\n    }\n}\n");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            TaskCompletionSource enteredA = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gateA = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int askedA = 0, askedB = 0;
            TestLanguageSession.Install(window, root, responder: async (method, asked, _) =>
            {
                if (method != "textDocument/foldingRange")
                {
                    return null;
                }
                string uri = asked.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString() ?? string.Empty;
                if (uri.EndsWith("A.java", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref askedA);
                    enteredA.TrySetResult();
                    await gateA.Task;
                    return TestLanguageSession.Json("[{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]");
                }
                Interlocked.Increment(ref askedB);
                return TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1}]");
            });

            window.OpenSource(aFile);
            await Wait.UntilAsync(() => enteredA.Task.IsCompleted, "A's folds asked");
            window.OpenSource(bFile);
            string bStart = new TextDocument(File.ReadAllText(bFile)).Snapshot.GetLine(0).End.ToString();
            await Wait.UntilAsync(() => window.Editor.FoldRegions.Count == 1
                && window.Editor.FoldRegions[0].Start == new TextDocument(File.ReadAllText(bFile)).Snapshot.GetLine(0).End,
                "B's own folds laid");
            Assert.Equal(bStart, window.Editor.FoldRegions[0].Start.ToString());

            // A's slow answer lands now: it belongs to A, and B's folds stand as its own server laid them.
            gateA.SetResult();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "a late answer wrongly taken for the other file would be laid");
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Editor.FoldRegions);
            Assert.Equal(new TextDocument(File.ReadAllText(bFile)).Snapshot.GetLine(0).End, window.Editor.FoldRegions[0].Start);

            window.OpenSource(aFile);
            await Wait.UntilAsync(() => window.Editor.FoldRegions.Count == 1
                && window.Editor.FoldRegions[0].Start == new TextDocument(File.ReadAllText(aFile)).Snapshot.GetLine(1).End,
                "A's folds after switching back");
            int aStart = window.Editor.FoldRegions[0].Start;

            // An edit asks again after typing pauses, of the text as edited, with no diagnostics needed.
            int beforeEdit = Volatile.Read(ref askedA);
            TextDocument aText = window.Editor.Document;
            aText.Edit([new TextEdit(0, 0, "// note\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => Volatile.Read(ref askedA) > beforeEdit, "A's folds asked again after the edit");
            await Wait.UntilAsync(() => window.Editor.FoldRegions.Count == 1 && window.Editor.FoldRegions[0].Start != aStart,
                "A's folds laid in the edited text");
        }
        finally
        {
            window.Close();
            DeleteQuietly(root);
        }
    }

    /// <summary>A JDK zip is held to one total byte budget across all its entries, not a fresh allowance each, and
    /// an entry's Unix permissions survive the unpack.</summary>
    [Fact]
    public void AJdkZipIsHeldToItsTotalBudgetAndKeepsItsUnixModes()
    {
        string root = TestFolders.Create("wayfarer-jdkzip-");
        try
        {
            string big = Path.Combine(root, "big.zip");
            using (ZipArchive zip = ZipFile.Open(big, ZipArchiveMode.Create))
            {
                foreach (string name in new[] { "jdk/lib/a.txt", "jdk/lib/b.txt" })
                {
                    using Stream entry = zip.CreateEntry(name).Open();
                    entry.Write(new byte[600]);
                }
            }
            string staging = Path.Combine(root, "stage-big");
            Directory.CreateDirectory(staging);
            JdkDownloadFailed tooMuch = Assert.Throws<JdkDownloadFailed>(() =>
                JdkDownloader.Unpack(big, "zip", staging, TestContext.Current.CancellationToken, mostEntry: 10_000, mostArchive: 1_000));
            Assert.Contains("lib/b.txt", tooMuch.Message, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(staging, "jdk/lib/a.txt")));
            Assert.False(File.Exists(Path.Combine(staging, "jdk/lib/b.txt")));

            string modes = Path.Combine(root, "modes.zip");
            using (ZipArchive zip = ZipFile.Open(modes, ZipArchiveMode.Create))
            {
                ZipArchiveEntry java = zip.CreateEntry("jdk/bin/java");
                java.ExternalAttributes = Convert.ToInt32("751", 8) << 16;
                using (Stream entry = java.Open())
                {
                    entry.Write("x"u8);
                }
                ZipArchiveEntry plain = zip.CreateEntry("jdk/lib/plain.txt");
                plain.ExternalAttributes = 0;
                using (Stream entry = plain.Open())
                {
                    entry.Write("y"u8);
                }
            }
            string modeStaging = Path.Combine(root, "stage-modes");
            Directory.CreateDirectory(modeStaging);
            JdkDownloader.Unpack(modes, "zip", modeStaging, TestContext.Current.CancellationToken);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal((UnixFileMode)Convert.ToInt32("751", 8), File.GetUnixFileMode(Path.Combine(modeStaging, "jdk/bin/java")));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    File.GetUnixFileMode(Path.Combine(modeStaging, "jdk/lib/plain.txt")));
            }
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>Find Usages counts what it lists: a place the server gives twice is listed and counted once in the
    /// Find window's summary, its rows and the status bar alike.</summary>
    [AvaloniaFact]
    public async Task FindUsagesCountsEveryPlaceOnce()
    {
        string root = TestFolders.Create("wayfarer-usages-");
        string main = Path.Combine(root, "Main.java");
        File.WriteAllText(main, "class Main { void go() { hello(); hello(); } }\n");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            int hello = File.ReadAllText(main).IndexOf("hello", StringComparison.Ordinal);
            int again = File.ReadAllText(main).IndexOf("hello", hello + 1, StringComparison.Ordinal);
            TestLanguageSession.Install(window, root, responder: TestLanguageSession.For("textDocument/references", _ =>
                TestLanguageSession.Locations((main, 0, hello, 0, hello + 5), (main, 0, hello, 0, hello + 5), (main, 0, again, 0, again + 5))));
            window.OpenSource(main);
            window.Editor.GoTo(new TextPosition(0, hello + 1));
            await window.FindUsagesAsync();
            Assert.Equal("Found 2 usages of 'hello'", window.StatusText);
            Assert.Equal(2, window.FindTool.Matches.Count);
            Assert.Contains("2 matches in 1 file", window.FindTool.Summary, StringComparison.Ordinal);
            Assert.Single(window.FindTool.Shown);
        }
        finally
        {
            window.Close();
            DeleteQuietly(root);
        }
    }

    /// <summary>Type Hierarchy asked at one caret does not open for the symbol the caret has since left, however
    /// slow its supertypes are to answer.</summary>
    [AvaloniaFact]
    public async Task TypeHierarchyDoesNotOpenForASelectionLeftMeanwhile()
    {
        string root = TestFolders.Create("wayfarer-hierarchy-");
        string aFile = Path.Combine(root, "A.java");
        string bFile = Path.Combine(root, "B.java");
        File.WriteAllText(aFile, "class A {\n    void go() {\n    }\n}\n");
        File.WriteAllText(bFile, "class Base {\n}\n");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<JsonElement?> Supertypes()
            {
                entered.TrySetResult();
                await gate.Task;
                return TestLanguageSession.HierarchyItem("Base", 5, bFile, 0, 6);
            }
            TestLanguageSession.Install(window, root, responder: async (method, _, _) =>
            {
                return method switch
                {
                    "textDocument/prepareTypeHierarchy" => TestLanguageSession.HierarchyItem("A", 5, aFile, 0, 6),
                    "typeHierarchy/supertypes" => await Supertypes(),
                    _ => null,
                };
            });

            window.OpenSource(aFile);
            window.Editor.GoTo(new TextPosition(0, 6));
            Task<string?> showing = window.ShowTypeHierarchyAsync();
            await Wait.UntilAsync(() => entered.Task.IsCompleted, "supertypes asked");
            window.Editor.GoTo(new TextPosition(2, 6));
            gate.SetResult();
            Assert.Null(await showing.WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, TestContext.Current.CancellationToken));
            Assert.False(window.ToolDock.IsShown(ToolWindowIds.Hierarchy));
        }
        finally
        {
            window.Close();
            DeleteQuietly(root);
        }
    }

    /// <summary>Ctrl+I ahead of the Terminal opens its Find bar empty instead of reaching the shell, and a greyed
    /// Find Word at Caret ahead of it is the IDE's key, not the shell's either.</summary>
    [AvaloniaFact]
    public async Task TerminalTakesIncrementalSearchAheadOfTheShell()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("one two one\n"));
        window.Show();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            Dispatcher.UIThread.RunJobs();
            window.TerminalPanel.FocusView();
            Dispatcher.UIThread.RunJobs();
            Passenger.Terminal.TerminalView view = window.TerminalPanel.View;
            KeyEventArgs incremental = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.I, KeyModifiers = KeyModifiers.Control, Source = view,
            };
            view.RaiseEvent(incremental);
            Assert.True(incremental.Handled);
            Assert.True(window.TerminalPanel.FindMade?.IsVisible == true);
            Assert.False(window.FindBar.IsVisible);

            KeyEventArgs word = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.F3, KeyModifiers = KeyModifiers.Control, Source = view,
            };
            view.RaiseEvent(word);
            Assert.True(word.Handled);
            Assert.False(window.FindBar.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Find's fellows pressed while Build's filter has the keys go to that filter, never to the editor
    /// behind it.</summary>
    [AvaloniaFact]
    public void BuildFilterTakesFindsFellowsAheadOfTheEditor()
    {
        var window = EditorApplication.CreateWindow(new TextDocument("one two one\n"));
        window.Show();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Build);
            Dispatcher.UIThread.RunJobs();
            TextBox filter = window.BuildTool.Filter;
            Assert.True(filter.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Actions.TryExecute(A.FindWordAtCaret));
            Assert.False(window.FindBar.IsVisible);
            Assert.True(filter.IsFocused);
            Assert.True(window.Actions.TryExecute(A.IncrementalSearch));
            Assert.False(window.FindBar.IsVisible);
            Assert.True(window.Actions.TryExecute(A.FindNext));
            Assert.False(window.FindBar.IsVisible);
            Assert.True(filter.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Find in a diff searches the side with the keys, in its own window and inline alike, and never the
    /// file behind the inline diff.</summary>
    [AvaloniaFact]
    public async Task DiffFindSearchesTheSideWithTheKeys()
    {
        string root = TestFolders.Create("wayfarer-diff-find-");
        string trash = TestFolders.Create("wayfarer-diff-trash-");
        string? previousTrash = Trash.Folder;
        Trash.Folder = trash;
        try
        {
            string main = Path.Combine(root, "Main.java");
            File.WriteAllText(main, "one\nhello world\nthree\n");
            GitIn(root, "init", "-q", "-b", "main");
            GitIn(root, "config", "user.name", "Test");
            GitIn(root, "config", "user.email", "test@example.invalid");
            GitIn(root, "add", ".");
            GitIn(root, "commit", "-q", "-m", "first");
            File.WriteAllText(main, "one\nhello again\nthree\n");
            WorkspaceTrust.Trust(root);

            var window = EditorApplication.CreateWindow(null);
            window.Width = 1200;
            window.Height = 800;
            window.Show();
            try
            {
                await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
                await Wait.UntilAsync(() => window.Vcs.Repository is not null, "repository read");

                window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Window });
                _ = await window.ShowDiffAsync(main);
                DiffWindow diffWindow = Assert.Single(window.DiffWindows);
                DiffView standalone = diffWindow.View;
                standalone.Right.GoTo(new TextPosition(1, 2));
                standalone.Right.Focus();
                Dispatcher.UIThread.RunJobs();
                KeyEventArgs find = new()
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control, Source = standalone.Right,
                };
                standalone.Right.RaiseEvent(find);
                Assert.True(find.Handled);
                Assert.True(standalone.FindMade?.IsVisible == true);
                Assert.Equal("hello", standalone.FindMade!.QueryBox.Text);
                Assert.False(window.FindBar.IsVisible);
                diffWindow.Close();

                window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Tab });
                Assert.Null(await window.ShowDiffAsync(main));
                DiffView inline = Assert.IsType<DiffView>(window.InlineDiffView);
                inline.Right.GoTo(new TextPosition(1, 2));
                inline.Right.Focus();
                Dispatcher.UIThread.RunJobs();
                Assert.True(window.Actions.TryExecute(A.Find));
                Assert.True(inline.FindMade?.IsVisible == true);
                Assert.Equal("hello", inline.FindMade!.QueryBox.Text);
                Assert.False(window.FindBar.IsVisible);
                Assert.True(window.Actions.TryExecute(A.FindNext));
                Assert.False(window.FindBar.IsVisible);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Trash.Folder = previousTrash;
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            DeleteQuietly(root);
            DeleteQuietly(trash);
        }
    }

    /// <summary>A worktree held by another Wayfarer process (its lock in the shared state folder) cannot be removed,
    /// however the question is answered; freed, it can.</summary>
    [AvaloniaFact]
    public async Task AWorktreeAnotherProcessShowsCannotBeRemoved()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        EditorWindow? window = null;
        FileStream? heldElsewhere = null;
        try
        {
            window = await OpenRepoWindowAsync(root, state);
            WorktreeInfo sideInfo = (await window.Vcs.WorktreesAsync()).Single(w => !w.IsMain);
            string lockPath = OpenWorktrees.LockPathFor(side, state);
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
            heldElsewhere = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

            Assert.False(await window.RemoveWorktreeAsync(sideInfo));
            Assert.Null(window.WorktreeQuestion);
            Assert.Contains("A window shows", window.StatusText, StringComparison.Ordinal);
            Assert.True(Directory.Exists(side));

            heldElsewhere.Dispose();
            heldElsewhere = null;
            Assert.False(OpenWorktrees.HeldElsewhere(side, state));
        }
        finally
        {
            heldElsewhere?.Dispose();
            window?.Close();
            CleanRepo(root, side, trash, state);
        }
    }

    /// <summary>A worktree opened in another window while its removal is held on its worker, before the folder
    /// moves, stays: the removal rechecks immediately before moving it to the Trash.</summary>
    [AvaloniaFact]
    public async Task AWorktreeOpenedWhileItsRemovalWaitsIsNotMoved()
    {
        (string root, string side, string state, string trash) = await RepoWithSideAsync();
        EditorWindow? window = null;
        EditorWindow? other = null;
        try
        {
            window = await OpenRepoWindowAsync(root, state);
            WorktreeInfo sideInfo = (await window.Vcs.WorktreesAsync()).Single(w => !w.IsMain);
            TaskCompletionSource until = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task held = window.Vcs.HoldNextTrash(until.Task);
            Task<bool> removing = window.RemoveWorktreeAsync(sideInfo);
            await Wait.UntilAsync(() => window.WorktreeQuestion is not null, "removal question");
            window.WorktreeQuestion!.Close(true);
            await held.WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, TestContext.Current.CancellationToken);

            other = await OpenRepoWindowAsync(side, state);
            until.SetResult();
            await removing.WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, TestContext.Current.CancellationToken);
            Assert.True(Directory.Exists(side));
            Assert.Contains("A window shows", window.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            other?.Close();
            window?.Close();
            CleanRepo(root, side, trash, state);
        }
    }

    /// <summary>A worktree made outside Wayfarer while its window stands appears in the branches panel without
    /// being asked again.</summary>
    [AvaloniaFact]
    public async Task AWorktreeMadeOutsideWayfarerIsReadAgain()
    {
        string root = TestFolders.Create("wayfarer-ext-wt-");
        string state = TestFolders.Create("wayfarer-ext-state-");
        string trash = TestFolders.Create("wayfarer-ext-trash-");
        string external = PathNames.Canonical(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-external"));
        string? previousTrash = Trash.Folder;
        Trash.Folder = trash;
        EditorWindow? window = null;
        try
        {
            File.WriteAllText(Path.Combine(root, "Main.java"), "class Main {}\n");
            GitIn(root, "init", "-q", "-b", "main");
            GitIn(root, "config", "user.name", "Test");
            GitIn(root, "config", "user.email", "test@example.invalid");
            GitIn(root, "add", ".");
            GitIn(root, "commit", "-q", "-m", "first");
            WorkspaceTrust.Trust(root);

            window = await OpenRepoWindowAsync(root, state);
            BranchesPanel branches = window.GitWindow.Log.Branches!;
            window.ToolDock.Show(ToolWindowIds.Git);
            await branches.LoadAsync();
            await Wait.UntilAsync(() => branches.Worktrees.Count == 1, "main worktree listed");

            GitIn(root, "worktree", "add", "-q", "-b", "external", external);
            await Wait.UntilAsync(() => branches.Worktrees.Count == 2, "external worktree read again");
        }
        finally
        {
            window?.Close();
            Trash.Folder = previousTrash;
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            try { GitIn(root, "worktree", "remove", "--force", external); } catch (Exception) { /* never made */ }
            DeleteQuietly(root);
            DeleteQuietly(state);
            DeleteQuietly(trash);
            DeleteQuietly(external);
        }
    }

    /// <summary>The Run and Build windows say what their empty place offers (Run, Build), and stop saying it once
    /// output comes; Run shows no caret line while empty.</summary>
    [AvaloniaFact]
    public void RunAndBuildSayWhatTheirEmptyPlaceOffers()
    {
        RunToolWindow run = new();
        Assert.Equal("No output yet", run.Placeholder);
        string? askedRun = null;
        run.ActionRequested += (_, action) => askedRun = action;
        Window runHost = new() { Content = run, Width = 400, Height = 300 };
        runHost.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Button runLink = run.GetVisualDescendants().OfType<Button>().Single();
            runLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(A.RunProgram, askedRun);
        }
        finally
        {
            runHost.Close();
        }

        BuildToolWindow build = new();
        Assert.Equal("No build output yet", build.Placeholder);
        string? askedBuild = null;
        build.ActionRequested += (_, action) => askedBuild = action;
        Window buildHost = new() { Content = build, Width = 400, Height = 300 };
        buildHost.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Button buildLink = build.GetVisualDescendants().OfType<Button>().Single();
            buildLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(A.Build, askedBuild);
            build.Append("done");
            Assert.Null(build.Placeholder);
        }
        finally
        {
            buildHost.Close();
        }
    }

    /// <summary>Documentation read by its kind in production: plain text's marks escaped where a hover or tooltip
    /// reads as Markdown, Markdown left as written.</summary>
    [Fact]
    public void PlainDocumentationReadsAsWrittenInTheCards()
    {
        Assert.Equal(@"a \*b\* \_c\_", JvmInlayHints.Hover(TestLanguageSession.Json(
            "{\"contents\":{\"kind\":\"plaintext\",\"value\":\"a *b* _c_\"}}")));
        Assert.Equal("a *b*", JvmInlayHints.Hover(TestLanguageSession.Json(
            "{\"contents\":{\"kind\":\"markdown\",\"value\":\"a *b*\"}}")));
        Assert.Equal(@"a \*b\*", JvmInlayHints.Tooltip(TestLanguageSession.Json("{\"tooltip\":\"a *b*\"}")));
    }

    private static void DeleteQuietly(string folder)
    {
        try
        {
            TestFolders.Delete(folder);
        }
        catch (Exception gone) when (gone is IOException or UnauthorizedAccessException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    internal static string GitIn(string folder, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(" ", args)}: {error}");
        return output;
    }

    /// <summary>A repository with a side worktree on its own branch, a state folder and a Trash folder.</summary>
    internal static async Task<(string Root, string Side, string State, string Trash)> RepoWithSideAsync()
    {
        string root = TestFolders.Create("wayfarer-wt-");
        string side = PathNames.Canonical(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-side-check"));
        string state = TestFolders.Create("wayfarer-wt-state-");
        string trash = TestFolders.Create("wayfarer-wt-trash-");
        File.WriteAllText(Path.Combine(root, "Main.java"), "class Main {}\n");
        GitIn(root, "init", "-q", "-b", "main");
        GitIn(root, "config", "user.name", "Test");
        GitIn(root, "config", "user.email", "test@example.invalid");
        GitIn(root, "add", ".");
        GitIn(root, "commit", "-q", "-m", "first");
        GitIn(root, "worktree", "add", "-q", "-b", "side-check", side);
        WorkspaceTrust.Trust(root);
        Trash.Folder = trash;
        await Task.CompletedTask;
        return (PathNames.Canonical(root), side, state, trash);
    }

    internal static async Task<EditorWindow> OpenRepoWindowAsync(string root, string state)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        await Wait.UntilAsync(() => window.Vcs.Repository is not null, "repository read");
        return window;
    }

    internal static void CleanRepo(string root, string side, string trash, string? state = null)
    {
        Trash.Folder = null;
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        DeleteQuietly(side);
        DeleteQuietly(root);
        DeleteQuietly(trash);
        if (state is not null)
        {
            DeleteQuietly(state);
        }
    }

    private static void RaiseKey(Control control, Key key) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = control });
}
