using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.3's shell fixes, ported: grapheme-safe cuts and long lines around their matches, popups
/// keeping their keys, a Settings Apply restyling only on a real change, cross-file Undo from any editor, Quick
/// Documentation by the keys, Local History and Git quiet under a stream of writes.</summary>
public sealed class Passenger053PortTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-053-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-053-state-").FullName);

    public Passenger053PortTests()
    {
        Write("pom.xml", "<project />");
        Write("src/main/java/demo/A.java", "package demo;\n\nclass A { String greeting = \"hello\"; }\n");
        Write("src/main/java/demo/B.java", "package demo;\n\nclass B { String greeting = \"hello\"; }\n");
        Write("src/main/java/demo/C.java", "package demo;\n\nclass C {}\n");
    }

    public void Dispose()
    {
        foreach (string folder in new[] { root, state })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A watcher still letting go.
            }
        }
    }

    [Fact]
    public void ALongLineIsCutAroundItsMatchWithoutSplittingAGrapheme()
    {
        // A match far along the line stands in sight, its lead cut at a whole character: no surrogate pair split.
        string line = new string('x', 300) + "😀é needle here" + new string('y', 300);
        int at = line.IndexOf("needle", StringComparison.Ordinal);
        LineCut cut = MarkedCode.Cut(line, at);
        Assert.Contains("needle", cut.Text, StringComparison.Ordinal);
        Assert.StartsWith("…", cut.Text, StringComparison.Ordinal);
        Assert.True(cut.Text.Length <= MarkedCode.Longest + 2);
        for (int i = 0; i < cut.Text.Length; i++)
        {
            if (char.IsHighSurrogate(cut.Text[i]))
            {
                Assert.True(i + 1 < cut.Text.Length && char.IsLowSurrogate(cut.Text[i + 1]), "no split surrogate");
            }
        }
        // MarkedCode shows the match bold among its neighbours, within the cut.
        MarkedCode code = new();
        code.Show(line, [new TextRange(at, 6)]);
        string shown = string.Concat(code.Words.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text));
        Assert.Contains("needle", shown, StringComparison.Ordinal);
        Assert.Contains(code.Words.Inlines!.OfType<Avalonia.Controls.Documents.Run>(), r => r.Text == "needle" && r.FontWeight == Avalonia.Media.FontWeight.Bold);
    }

    [Fact]
    public void AShortLineIsShownWholeAndTrimmedOnlyOfItsEnds()
    {
        LineCut cut = MarkedCode.Cut("   hello world   ", 3);
        Assert.Equal("hello world", cut.Text);
    }

    [Fact]
    public void FilesFoundSaysACutShortSearchWithItsPlusAndWhereItStopped()
    {
        List<SearchMatch> matches =
        [
            new("/repo/A.java", 0, 0, 5, "hello"),
            new("/repo/B.java", 2, 4, 5, "say hello"),
        ];
        FilesFound found = new(matches, ["/repo/B.java"]) { CutShort = true };
        Assert.Equal("2+ matches", found.Counted);
        Assert.Contains("2+ matches in 2 files", found.Said(Path.GetFileName), StringComparison.Ordinal);
        Assert.Contains("/repo/B.java", found.InPart);
        Assert.Contains("/repo/B.java", found.InPart.Count == 0 ? [] : found.InPart);
        Assert.Contains(matches[^1].Path, found.InPart);
        FilesFound whole = new(matches, []);
        Assert.Equal("2 matches", whole.Counted);
    }

    [Fact]
    public void ASearchLineListsItsPlacesOnceInTheirOrder()
    {
        SearchMatch[] matches =
        [
            new("/repo/A.java", 3, 0, 5, "hello and hello"),
            new("/repo/A.java", 3, 10, 5, "hello and hello"),
            new("/repo/A.java", 4, 0, 5, "hello"),
        ];
        IReadOnlyList<SearchLine> lines = SearchLine.Of(matches);
        Assert.Equal(2, lines.Count);
        Assert.Equal([new TextRange(0, 5), new TextRange(10, 5)], lines[0].Places);
    }

    [AvaloniaFact]
    public async Task SettingLigaturesToTheSameValueRestylesNoEditor()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(Path.Combine(root, "src/main/java/demo/A.java"));
            Settle(window);
            long before = window.Editor.Restyles;
            window.Editor.Ligatures = window.Editor.Ligatures;
            Assert.Equal(before, window.Editor.Restyles);
            window.Editor.Ligatures = !window.Editor.Ligatures;
            Assert.Equal(before + 1, window.Editor.Restyles);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APopupOptionIsReachedByTabTurnedBySpaceAndEnterIsThePopups()
    {
        Border host = new();
        TextBox field = new() { Text = "Order" };
        CheckBox option = PopupFrame.Option("Also rename files", on: false);
        StackPanel body = new() { Children = { field, option } };
        host.Child = body;
        PopupFrame.HoldKeys(host);
        Window window = new() { Content = host, Width = 400, Height = 200 };
        window.Show();
        try
        {
            SettleWindow(window);
            field.Focus();
            Assert.Same(field, window.FocusManager?.GetFocusedElement());
            // Tab goes to the option inside the popup, never out of it; Tab again comes back to the field.
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Same(option, window.FocusManager?.GetFocusedElement());
            RaiseKey(option, Key.Space, InputElement.KeyDownEvent);
            RaiseKey(option, Key.Space, InputElement.KeyUpEvent);
            Assert.True(option.IsChecked);
            // Enter does not turn it (it is the popup's); Space turns it back.
            RaiseKey(option, Key.Enter, InputElement.KeyDownEvent);
            Assert.True(option.IsChecked);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Same(field, window.FocusManager?.GetFocusedElement());
            // The field stands as Tab left it, its text untouched.
            Assert.Equal("Order", field.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UndoInAnUntouchedEditorReachesAReplaceInFilesAskedRedoAndDeclineToItsOwn()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string a = Path.Combine(root, "src/main/java/demo/A.java");
            string b = Path.Combine(root, "src/main/java/demo/B.java");
            string c = Path.Combine(root, "src/main/java/demo/C.java");

            // C's own typing, older than the replace: Undo there passes over it while the replace stands.
            window.OpenSource(c);
            window.ApplyEditsAsOneUndo(window.ShownDocument!, [new TextEdit(0, 0, "c")]);
            Assert.StartsWith("c", window.ShownDocument!.Text.Snapshot.ToString(), StringComparison.Ordinal);

            // Replace in Files: A open, B closed, C untouched.
            window.OpenSource(a);
            FindInFilesPopup popup = window.ShowFindInFiles(replace: true)!;
            popup.Text = "hello";
            await Searched(popup);
            string replaced = await window.ReplaceInFilesAsync(popup.Query, "bye", popup.Matches);
            Assert.Contains("Replaced", replaced, StringComparison.Ordinal);
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);
            Assert.Contains("bye", File.ReadAllText(b), StringComparison.Ordinal);
            Assert.DoesNotContain("bye", File.ReadAllText(c), StringComparison.Ordinal);
            // Undo in C (which the replace left) asks first; agreed, every file goes back, C's typing kept.
            window.OpenSource(c);
            var probe = window.Commands.Reaching(window.ShownDocument!, false);
            Assert.True(probe is not null, "no command reaching C");
            Assert.True(probe!.Texts.Count >= 2, $"parts: {probe.Texts.Count}");
            Assert.True(probe.Texts.All(x => x.Before.Contains("hello", StringComparison.Ordinal)), string.Join(" | ", probe.Texts.Select(x => $"{Path.GetFileName(x.Path)} before=[{x.Before}] after=[{x.After}]")));
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Control asked = Assert.IsAssignableFrom<Control>(window.Asking);
            Assert.Contains(Words(asked), w => w.Contains("Replace in Files", StringComparison.Ordinal));
            Click(Buttons(asked).First(btn => Equals(btn.Content, "Undo")));
            for (int i = 0; i < 250 && Standing(window, a).Contains("bye", StringComparison.Ordinal); i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.False(Standing(window, a).Contains("bye", StringComparison.Ordinal), $"status: {window.StatusText}");
            Assert.Contains("hello", Standing(window, a), StringComparison.Ordinal);
            Assert.Contains("hello", File.ReadAllText(b), StringComparison.Ordinal);
            Assert.StartsWith("c", window.ShownDocument!.Text.Snapshot.ToString(), StringComparison.Ordinal);

            // Redo in C asks and makes it again.
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Z, null);
            Control askedRedo = Assert.IsAssignableFrom<Control>(window.Asking);
            Click(Buttons(askedRedo).First(btn => Equals(btn.Content, "Redo")));
            await UntilAsync(() => File.ReadAllText(b).Contains("bye", StringComparison.Ordinal));
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);

            // Declined in C: its own step goes instead, the replace stands, and C passes the command over from then on.
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Control askedAgain = Assert.IsAssignableFrom<Control>(window.Asking);
            Click(Buttons(askedAgain).First(btn => Equals(btn.Content, "Cancel")));
            Settle(window);
            Assert.DoesNotContain("cpackage", window.ShownDocument!.Text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Settle(window);
            Assert.Null(window.Asking);
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task QuickDocumentationByTheKeysStepsItsLinksFollowsAndEscapes()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(Path.Combine(root, "src/main/java/demo/A.java"));
            Settle(window);
            QuickDoc doc = QuickDocParser.Parse("See [the docs](https://example.com/docs) and `code`.\n\nMore [other](https://example.com/other) words.", "java");
            Uri? followed = null;
            window.QuickDocCard.LinkClicked += uri => followed = uri;
            Point at = window.Editor.PointOf(0);
            window.QuickDocCard.Show(doc, new Point(at.X, at.Y + window.Editor.LineHeight + 4), at.Y, sticky: true);
            Settle(window);
            Assert.True(window.QuickDocCard.IsOpen);
            window.QuickDocCard.TakeKeys();
            Assert.True(window.QuickDocCard.Frame.IsKeyboardFocusWithin);
            Assert.Null(window.QuickDocCard.SteppedLinkTarget);

            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(new Uri("https://example.com/docs"), window.QuickDocCard.SteppedLinkTarget);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(new Uri("https://example.com/other"), window.QuickDocCard.SteppedLinkTarget);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(new Uri("https://example.com/other"), followed);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.QuickDocCard.IsOpen);
            Assert.True(window.Editor.IsKeyboardFocusWithin);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileWrittenWithoutPauseElsewhereIsReadOnceInTenSeconds()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string helper = Path.Combine(root, "src/main/java/demo/B.java");
            LocalHistory history = window.LocalHistory!;
            window.OpenSource(helper);
            await SettledAsync(history);
            File.WriteAllText(helper, "package demo;\n\nclass B { int once; }\n");
            await UntilAsync(() => history.Snapshot().Events.Any(e => e.Name == LocalHistory.ExternalChange && PathNames.Same(e.Path!, helper)));
            int external = history.Snapshot().Events.Count(e => e.Name == LocalHistory.ExternalChange && PathNames.Same(e.Path!, helper));
            // A second write straight after is not read again until its turn comes (10 s): nothing new is kept.
            File.WriteAllText(helper, "package demo;\n\nclass B { int twice; }\n");
            await Task.Delay(600, TestContext.Current.CancellationToken);
            Settle(window);
            Assert.Equal(external, history.Snapshot().Events.Count(e => e.Name == LocalHistory.ExternalChange && PathNames.Same(e.Path!, helper)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AChangeOfWhatGitIgnoresAloneAsksNoStatusRead()
    {
        GitRun("init");
        GitRun("config", "user.email", "t@t");
        GitRun("config", "user.name", "T");
        string tracked = Write("src/main/java/demo/A.java", "package demo;\n\nclass A {}\n");
        Write(".gitignore", "logs/\n");
        GitRun("add", ".");
        GitRun("commit", "-m", "one");
        Write("logs/app.log", "hello\n");

        using VcsController controller = new();
        await controller.OpenAsync(root);
        await controller.Opened;
        await controller.RefreshAsync();
        long reads = controller.StatusReads;
        Assert.True(reads > 0);
        await controller.FolderChangedAsync(gitMoved: false, [Path.Combine(root, "logs/app.log")]).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(reads, controller.StatusReads);
        File.WriteAllText(tracked, "package demo;\n\nclass A { int x; }\n");
        await controller.FolderChangedAsync(gitMoved: false, [tracked]).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        Assert.True(controller.StatusReads > reads);
    }

    [AvaloniaFact]
    public async Task UndoInAChangedTabTakesTheWholeReplaceBack()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string a = Path.Combine(root, "src/main/java/demo/A.java");
            string b = Path.Combine(root, "src/main/java/demo/B.java");
            window.OpenSource(a);
            await ReplaceHelloAsync(window);
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);

            // Undo in A itself, a file the replace changed: the whole command is asked and taken back, not A's
            // part alone as its own step (the command was timestamped before its own edit in A).
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Control asked = Assert.IsAssignableFrom<Control>(window.Asking);
            Assert.Contains(Words(asked), w => w.Contains("Replace in Files", StringComparison.Ordinal));
            Click(Buttons(asked).First(btn => Equals(btn.Content, "Undo")));
            await UntilAsync(() => Standing(window, a).Contains("hello", StringComparison.Ordinal)
                && File.ReadAllText(b).Contains("hello", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UndoRefusesWhenATabClosedFileWasChangedOnDisk()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string a = Path.Combine(root, "src/main/java/demo/A.java");
            string b = Path.Combine(root, "src/main/java/demo/B.java");
            string c = Path.Combine(root, "src/main/java/demo/C.java");
            window.OpenSource(a);
            window.OpenSource(b);
            await ReplaceHelloAsync(window);
            Assert.Contains("bye", Standing(window, b), StringComparison.Ordinal);

            // B's tab closes, and B changes on disk: the retained document must not validate a put over it.
            window.OpenSource(b);
            Assert.True(window.CloseTab(window.ShownDocument!));
            Assert.Null(window.FindOpenDocument(b));
            File.WriteAllText(b, "package demo;\n\nclass B { String greeting = \"elsewhere\"; }\n");

            window.OpenSource(c);
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Settle(window);
            // Refused at once, no question asked (the Find popup is still up, but no Undo question replaces it).
            Assert.Contains("Cannot undo Replace in Files", window.StatusText ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("B.java changed since", window.StatusText ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);
            Assert.Contains("elsewhere", File.ReadAllText(b), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFailedUndoAfterOneFileUndonePutsItBackAndMayBeTriedAgain()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string a = Path.Combine(root, "src/main/java/demo/A.java");
            string b = Path.Combine(root, "src/main/java/demo/B.java");
            string c = Path.Combine(root, "src/main/java/demo/C.java");
            window.OpenSource(a);
            await ReplaceHelloAsync(window);

            // A cannot take its part back (its text is read-only now): B, put first (closed), goes back to as the
            // replace left it, and the command stands to be put again once A can.
            TextDocument aText = window.FindOpenDocument(a)!;
            aText.IsReadOnly = true;
            window.OpenSource(c);
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Control asked = Assert.IsAssignableFrom<Control>(window.Asking);
            Click(Buttons(asked).First(btn => Equals(btn.Content, "Undo")));
            await UntilAsync(() => (window.StatusText ?? string.Empty).StartsWith("Cannot undo", StringComparison.Ordinal));
            Assert.Contains("bye", Standing(window, a), StringComparison.Ordinal);
            Assert.Contains("bye", File.ReadAllText(b), StringComparison.Ordinal);

            aText.IsReadOnly = false;
            window.OpenSource(a);
            window.Editor.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Control askedAgain = Assert.IsAssignableFrom<Control>(window.Asking);
            Click(Buttons(askedAgain).First(btn => Equals(btn.Content, "Undo")));
            await UntilAsync(() => Standing(window, a).Contains("hello", StringComparison.Ordinal)
                && File.ReadAllText(b).Contains("hello", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task QuickDocumentationTabFromAButtonToALinkKeepsEnterForTheLink()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(Path.Combine(root, "src/main/java/demo/A.java"));
            Settle(window);
            QuickDoc doc = QuickDocParser.Parse("See [the docs](https://example.com/docs) here.", "java");
            Uri? followed = null;
            QuickFix? chosen = null;
            window.QuickDocCard.LinkClicked += uri => followed = uri;
            window.QuickDocCard.FixChosen += fix => chosen = fix;
            Point at = window.Editor.PointOf(0);
            Marker problem = new(new TextRange(0, 5), MarkerKind.Error, "Broken");
            window.QuickDocCard.Show(doc, new Point(at.X, at.Y + window.Editor.LineHeight + 4), at.Y, sticky: true,
                problems: [problem]);
            window.QuickDocCard.ShowFixes([new QuickFix("Fix it", "quickfix", true, window.SourcePath!, window.Editor.Document.Snapshot, [])], null);
            Settle(window);
            window.QuickDocCard.TakeKeys();

            // On to the fix button first (the problems stand above the documentation), which takes the keys itself.
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.IsAssignableFrom<Button>(window.FocusManager?.GetFocusedElement());
            // On to the link: the keys are the card's again, not the button's left behind.
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(new Uri("https://example.com/docs"), window.QuickDocCard.SteppedLinkTarget);
            Assert.IsNotType<Button>(window.FocusManager?.GetFocusedElement());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(new Uri("https://example.com/docs"), followed);
            Assert.Null(chosen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FindRowsCycleThroughMatchesOnALine()
    {
        FindToolWindow find = new();
        List<SearchMatch> chosen = [];
        find.MatchChosen += (_, match) => chosen.Add(match);
        SearchMatch[] matches =
        [
            new("/repo/A.java", 3, 0, 5, "hello and hello and hello"),
            new("/repo/A.java", 3, 10, 5, "hello and hello and hello"),
            new("/repo/A.java", 3, 20, 5, "hello and hello and hello"),
            new("/repo/A.java", 4, 0, 5, "hello"),
        ];
        find.Show("hello", new FilesFound(matches, []), "/repo");
        find.OpenSelected();
        find.OpenSelected();
        find.OpenSelected();
        find.OpenSelected();
        Assert.Equal([0, 10, 20, 0], chosen.Select(m => m.Column));
        find.OpenSelected(previous: true);
        Assert.Equal(20, chosen[^1].Column);
    }

    [AvaloniaFact]
    public void BuildTrimmingKeepsTheSelectedLineAndRaisesOneChange()
    {
        BuildToolWindow build = new();
        for (int i = 0; i <= BuildToolWindow.MostLines; i++)
        {
            build.Output.Add($"line {i}");
        }
        ListBox lines = build.GetLogicalDescendants().OfType<ListBox>().First();
        lines.SelectedItem = "line 5000";
        List<System.Collections.Specialized.NotifyCollectionChangedAction> actions = [];
        build.Output.CollectionChanged += (_, e) => actions.Add(e.Action);

        build.Append("trigger");

        int kept = BuildToolWindow.MostLines - (BuildToolWindow.MostLines / 16);
        Assert.Equal(kept, build.Output.Count);
        Assert.Equal("trigger", build.Output[^1]);
        // The new line's own adding, then the trim as one reset: no per-line removals and addings back.
        Assert.Equal([
            System.Collections.Specialized.NotifyCollectionChangedAction.Add,
            System.Collections.Specialized.NotifyCollectionChangedAction.Reset], actions);
        Assert.Equal("line 5000", lines.SelectedItem as string);
    }

    [Fact]
    public void TwoWindowsShowingDifferentToolsAtOneAnchorMergeToTheLatestChoice()
    {
        DockLayout At(bool buildShown, bool testsShown) => new()
        {
            Windows = new Dictionary<string, DockedWindow>
            {
                ["Build"] = new(ToolAnchor.BottomLeft, 0, buildShown),
                ["Tests"] = new(ToolAnchor.BottomLeft, 1, testsShown),
            },
        };
        DockLayout from = At(false, false);
        DockLayout disk = StateFile.Merged(from, from, At(true, false));
        DockLayout merged = StateFile.Merged(disk, from, At(false, true));
        // Merged value by value, both stand shown; as one choice per anchor, the latest (Tests) is the one shown.
        DockLayout kept = merged.WithMineShownAtEachAnchor(At(false, true));
        Assert.False(kept.Windows["Build"].Shown);
        Assert.True(kept.Windows["Tests"].Shown);
    }

    [AvaloniaFact]
    public async Task LocalHistoryRenameStaysPairedWhenItsSourceWaitsItsTurn()
    {
        string source = Write("src/main/java/demo/History.java", "package demo;\n\nclass History { int one; }\n");
        string moved = Path.Combine(root, "src/main/java/demo/HistoryRenamed.java");
        LocalHistory history = LocalHistory.Open(root, state, new HistoryKeeping());
        TimeSpan was = LocalHistory.ReadAgainAfter;
        LocalHistory.ReadAgainAfter = TimeSpan.FromMilliseconds(300);
        try
        {
            history.Looked(source, File.ReadAllBytes(source));
            await SettledAsync(history);
            // An external change, kept now: a rename straight after has its source paced (deferred to its turn).
            string second = "package demo;\n\nclass History { int two; }\n";
            File.WriteAllText(source, second);
            history.Noticed([source], []);
            await UntilAsync(() => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Changed
                && PathNames.Same(e.Path!, source) && e.After == LocalHistory.Hash(System.Text.Encoding.UTF8.GetBytes(second))));
            File.Move(source, moved);
            history.Noticed([source, moved], [moved]);
            await UntilAsync(() => history.Snapshot().Events.Any(e => e.Kind == HistoryKind.Moved
                && PathNames.Same(e.Path!, source) && PathNames.Same(e.To!, moved)));
            IReadOnlyList<HistoryEvent> events = history.Snapshot().Events;
            Assert.Single(events, e => e.Kind == HistoryKind.Moved);
            Assert.DoesNotContain(events, e => e.Kind == HistoryKind.Created && PathNames.Same(e.Path!, moved));
            Assert.DoesNotContain(events, e => e.Kind == HistoryKind.Deleted && PathNames.Same(e.Path!, source));
        }
        finally
        {
            LocalHistory.ReadAgainAfter = was;
            history.Release();
        }
    }

    /// <summary>Replace in Files over the fixture's files (A open, B closed), as the cross-file Undo tests ask it.</summary>
    private async Task ReplaceHelloAsync(EditorWindow window)
    {
        FindInFilesPopup popup = window.ShowFindInFiles(replace: true)!;
        popup.Text = "hello";
        await Searched(popup);
        string replaced = await window.ReplaceInFilesAsync(popup.Query, "bye", popup.Matches);
        Assert.Contains("Replaced", replaced, StringComparison.Ordinal);
    }

    /// <summary>A file's text as it stands: its open editor's where it is open (a replace there is not saved), else the disk's.</summary>
    private static string Standing(EditorWindow window, string path) =>
        window.FindOpenDocument(path) is { } open ? open.Snapshot.ToString() : File.ReadAllText(path);

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string GitRun(params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using System.Diagnostics.Process git = System.Diagnostics.Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd() + git.StandardError.ReadToEnd();
        git.WaitForExit();
        return output;
    }

    private static async Task Searched(FindInFilesPopup popup)
    {
        Dispatcher.UIThread.RunJobs();
        await popup.SearchAsync();
        for (int i = 0; i < 500 && popup.Status == "Searching…"; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Task SettledAsync(LocalHistory history) => UntilAsync(() => !history.IsRecording);

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 1000 && !done(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(done());
    }

    private static void Settle(EditorWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void SettleWindow(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));

    private static void RaiseKey(Control control, Key key, RoutedEvent<KeyEventArgs> routed) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = routed, Key = key, Source = control });

    private static IEnumerable<Button> Buttons(Control asked) => asked.GetLogicalDescendants().OfType<Button>();

    private static string[] Words(Control asked) => [.. asked.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty)];
}
