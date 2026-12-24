using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.Tests;

/// <summary>Find in Files and Replace in Files, ported from Passenger: the scopes, the mask, going to a match, and Replace
/// All over open and closed files.</summary>
public sealed class FindInFilesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-find-");

    public FindInFilesTests()
    {
        Write("pom.xml", "<project><name>greeter</name></project>");
        Write("app/src/main/java/demo/Main.java", "package demo;\n\nclass Main {\n    String greeting = \"hello\";\n    String other = \"Hello\";\n}\n");
        Write("app/src/main/java/demo/Greeter.java", "package demo;\n\nclass Greeter { String hello() { return \"hello\"; } }\n");
        Write("app/target/classes/Main.java", "hello hello");
        Write("docs/notes.md", "hello from the docs\n");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go.
        }
    }

    [Fact]
    public async Task ParallelReadersPublishOnlyTheOrderedPrefixAndApplyTheLimitOnce()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        using ManualResetEventSlim release = new();
        using ManualResetEventSlim reachedLaterFile = new();
        List<SearchMatch> listed = [];
        TextSnapshot? Open(string path)
        {
            if (path == "middle")
            {
                release.Wait(cancel);
            }
            if (path == "last")
            {
                reachedLaterFile.Set();
            }
            return TextSnapshot.From(path == "first" ? "hit" : "hit hit");
        }
        Task<FilesFound> search = FileSearch.FindAsync(["first", "middle", "first", "last"], new SearchQuery("hit"), Open,
            cancel, most: 4, came: matches =>
            {
                lock (listed)
                {
                    listed.AddRange(matches);
                }
            });
        try
        {
            await Wait.UntilAsync(() =>
            {
                lock (listed)
                {
                    return reachedLaterFile.IsSet && listed.Count > 0;
                }
            });
            lock (listed)
            {
                Assert.Equal("first", Assert.Single(listed).Path);
            }
        }
        finally
        {
            release.Set();
        }
        FilesFound found = await search;
        Assert.True(found.CutShort);
        Assert.Equal(["first", "middle", "middle", "last"], found.Matches.Select(m => m.Path));
        Assert.Equal(found.Matches, listed);
    }

    [Fact]
    public async Task CancellingAParallelSearchReleasesItsWorkers()
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using ManualResetEventSlim held = new();
        using ManualResetEventSlim reading = new();
        Task<FilesFound> search = FileSearch.FindAsync(["a", "b"], new SearchQuery("hit"), _ =>
        {
            reading.Set();
            held.Wait(stop.Token);
            return null;
        }, stop.Token);
        try
        {
            await Wait.UntilAsync(() => reading.IsSet);
        }
        finally
        {
            stop.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search);
    }

    [Fact]
    public async Task CachedSummariesSkipOnlyUnchangedClosedFilesIncludingBinaryFiles()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string text = Path.Combine(root, "docs", "notes.md");
        string binary = Path.Combine(root, "data.bin");
        File.WriteAllBytes(binary, [0, 1, 2, 3]);
        string[] paths = [text, binary];
        foreach (string path in paths)
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        }
        Task<FilesFound> Search(string query) => FileSearch.FindAsync(paths, new SearchQuery(query), _ => null, cancel);
        FilesFound first = await Search("hello");
        Assert.Equal(2, first.Work.Read);
        Assert.Equal(1, first.Work.Decoded);
        Assert.Equal(text, Assert.Single(first.Matches).Path);
        FilesFound missed = await Search("needle");
        Assert.Equal(0, missed.Work.Read);
        Assert.Equal(2, missed.Work.Passed);
        Assert.Equal(1, (await Search("h")).Work.Passed);
        FilesFound unsaved = await FileSearch.FindAsync(paths, new SearchQuery("needle"),
            path => path == text ? TextSnapshot.From("needle") : null, cancel);
        Assert.Equal(text, Assert.Single(unsaved.Matches).Path);
        File.WriteAllText(binary, "needle");
        Assert.Equal(binary, Assert.Single((await Search("needle")).Matches).Path);
    }

    [Fact]
    public async Task RepeatedSearchSkipsNonMatchesAcrossWorkerBatchesAndStillDecodesUnicode()
    {
        string[] paths = [.. Enumerable.Range(0, 100).Select(i => Path.Combine(root, $"{i:D3}.txt"))];
        foreach (string path in paths)
        {
            File.WriteAllText(path, "unrelated");
        }
        File.WriteAllText(paths[0], "prefix\r\nneedle");
        File.WriteAllText(paths[^1], "Needle", System.Text.Encoding.Unicode);
        foreach (string path in paths)
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        }
        Task<FilesFound> Search() => FileSearch.FindAsync(paths, new SearchQuery("needle"), _ => null, TestContext.Current.CancellationToken);
        FilesFound first = await Search();
        Assert.Equal(paths.Length, first.Work.Read);
        Assert.Equal(2, first.Work.Decoded);
        Assert.Equal([paths[0], paths[^1]], first.Matches.Select(m => m.Path));
        Assert.Equal(1, first.Matches[0].Line);
        FilesFound repeated = await Search();
        Assert.Equal(first.Matches, repeated.Matches);
        Assert.Equal(2, repeated.Work.Read);
        Assert.Equal(paths.Length - 2, repeated.Work.Passed);
    }

    [Fact]
    public async Task SameLengthRewriteInsideTimestampGranularityIsReadAgain()
    {
        string path = Path.Combine(root, "recent.txt");
        File.WriteAllText(path, "before");
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        Task<FilesFound> Search() => FileSearch.FindAsync([path], new SearchQuery("second"), _ => null, TestContext.Current.CancellationToken);
        Assert.Empty((await Search()).Matches);
        Assert.False(FileSummaries.Kept.Knows(path));
        File.WriteAllText(path, "second");
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Single((await Search()).Matches);
    }

    [AvaloniaFact]
    public async Task PopupPreviewsOrderedProgressKeepsSelectionAndIgnoresLateRows()
    {
        SearchScope scope = new(SearchScopeKind.Project, null, null, true, null, null);
        FindChoices choices = new(scope, [], [], [], [], root);
        SearchMatch first = new(Path.Combine(root, "first.txt"), 0, 0, 3, "hit");
        SearchMatch second = first with { Path = Path.Combine(root, "second.txt") };
        SearchMatch last = first with { Path = Path.Combine(root, "last.txt") };
        TaskCompletionSource<FilesFound> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<IReadOnlyList<SearchMatch>>? report = null;
        FindInFilesPopup popup = new((_, _, came, token) =>
        {
            report = came;
            return finish.Task.WaitAsync(token);
        }, _ => TextSnapshot.From("hit"), false, new SearchQuery(string.Empty), choices, false);
        popup.Text = "hit";
        Dispatcher.UIThread.RunJobs();
        Task search = popup.SearchAsync();
        report!([first, second]);
        await Wait.UntilAsync(() => popup.Status == "Searching… 2 matches in 2 files");
        Assert.Equal(first, popup.Selected?.First);
        Assert.Equal("hit", popup.Preview.Document.Snapshot.ToString());
        Assert.Empty(popup.Found.Matches);
        popup.Selected = popup.Lines[1];
        finish.SetResult(new FilesFound([first, second, last], []));
        await search;
        Assert.Equal(second, popup.Selected?.First);
        Assert.Equal(3, popup.Lines.Count);
        Assert.Equal("3 matches in 3 files", popup.Status);
        popup.Text = string.Empty;
        Dispatcher.UIThread.RunJobs();
        await popup.SearchAsync();
        report([last]);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(popup.Lines);
        Assert.Empty(popup.Status);
    }

    [AvaloniaFact]
    public async Task ExplicitlySelectedDependenciesIncludeNestedPackagesWithoutCaching()
    {
        Write("node_modules/direct.txt", "nested");
        Write("node_modules/pkg/node_modules/child.txt", "nested");
        string folder = Path.Combine(root, "node_modules");
        string child = PathNames.Canonical(Path.Combine(folder, "pkg", "node_modules", "child.txt"));
        File.SetLastWriteTimeUtc(child, DateTime.UtcNow.AddMinutes(-1));
        EditorWindow window = await OpenAsync();
        try
        {
            SearchScope scope = new(SearchScopeKind.Directory, null, folder, true, null, "*.txt");
            Task<FilesFound> Search(SearchScope where) => window.SearchFilesAsync(new SearchQuery("nested"), where, TestContext.Current.CancellationToken, 100);
            Assert.Empty((await Search(scope with { Kind = SearchScopeKind.Project })).Matches);
            Assert.Equal(["direct.txt", "child.txt"], (await Search(scope)).Matches.Select(m => m.Name));
            Assert.False(FileSummaries.Kept.Knows(child));
            Assert.Equal("direct.txt", Assert.Single((await Search(scope with { Recursive = false })).Matches).Name);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void FileMaskTakesWildcardsAndExclusions()
    {
        FileMask mask = FileMask.Parse("*.java, *.kt, !Test*")!;
        Assert.True(mask.Matches("Main.JAVA"));
        Assert.True(mask.Matches("App.kt"));
        Assert.False(mask.Matches("TestMain.java"));
        Assert.False(mask.Matches("notes.md"));
        Assert.Equal("File masks should be comma-separated", FileMask.Problem("*.java;*.kt"));
    }

    [AvaloniaFact]
    public async Task TheSearchPreviewFollowsIndentationGuideChanges()
    {
        EditorWindow window = await OpenAsync();
        var saved = window.SettingsKept.Value;
        try
        {
            window.SettingsKept.Update(s => s with { IndentGuides = Passenger.Editor.GuideStyle.Levels });
            FindInFilesPopup popup = window.ShowFindInFiles(replace: false)!;
            popup.ScopeKind = SearchScopeKind.Project;
            popup.Text = "greeting";
            await Searched(popup);
            await Wait.UntilAsync(() => popup.Preview.GuideDepthAt(3, 0) is not null);
            window.SettingsKept.Update(s => s with { IndentGuides = Passenger.Editor.GuideStyle.Off });
            await Wait.UntilAsync(() => popup.Preview.GuideDepthAt(3, 0) is null);
        }
        finally
        {
            window.SettingsKept.Update(_ => saved);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FindsInTheProjectButNotInBuildOutputAndGoesToTheMatch()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            FindInFilesPopup popup = window.ShowFindInFiles(replace: false)!;
            Assert.Same(popup, window.SearchShown);
            popup.ScopeKind = SearchScopeKind.Project;
            popup.Text = "hello";
            await Searched(popup);
            Assert.Equal("5 matches in 3 files", popup.Status);
            Assert.DoesNotContain(popup.Matches, m => m.Path.Contains("target"));
            popup.MatchCase = true;
            await Searched(popup);
            Assert.Equal("4 matches in 3 files", popup.Status);

            SearchLine greeting = popup.Lines.First(l => l.Name == "Main.java");
            popup.Selected = greeting;
            popup.Choose();
            Assert.Null(window.SearchShown);
            Assert.EndsWith("Main.java", window.SourcePath);
            // The match chosen, the caret at its end.
            Assert.Equal(new TextPosition(3, 28), window.Editor.CaretPosition);
            Assert.Equal("hello", window.Editor.Document.Snapshot.GetText(window.Editor.Selections.Primary.Start, window.Editor.Selections.Primary.Length));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ScopesAndTheMaskNarrowTheFilesSearched()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            FindInFilesPopup popup = window.ShowFindInFiles(replace: false)!;
            popup.Text = "hello";
            popup.ScopeKind = SearchScopeKind.Directory;
            popup.Directory = Path.Combine(root, "docs");
            await Searched(popup);
            Assert.Equal(["notes.md"], popup.Matches.Select(m => m.Name).Distinct());

            popup.ScopeKind = SearchScopeKind.Project;
            popup.FileMask = "*.java";
            await Searched(popup);
            Assert.All(popup.Matches, m => Assert.EndsWith(".java", m.Name));

            window.OpenSource(Path.Combine(root, "docs", "notes.md"));
            popup = window.ShowFindInFiles(replace: false)!;
            // The scope and the mask were kept from the popup before.
            Assert.Equal(SearchScopeKind.Project, popup.ScopeKind);
            Assert.Equal("*.java", popup.FileMask);
            popup.FileMask = null;
            popup.ScopeKind = SearchScopeKind.Scope;
            popup.NamedScope = EditorWindow.CurrentFileScope;
            popup.Text = "hello";
            await Searched(popup);
            Assert.Equal("1 match in 1 file", popup.Status);

            popup.Regex = true;
            popup.Text = "(";
            await Searched(popup);
            Assert.Empty(popup.Matches);
            Assert.NotEqual("Nothing found", popup.Status);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReplaceInFilesEditsAnOpenFileAndWritesAClosedOne()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
            string greeter = Path.Combine(root, "app", "src", "main", "java", "demo", "Greeter.java");
            window.OpenSource(main);
            FindInFilesPopup popup = window.ShowFindInFiles(replace: true)!;
            popup.ScopeKind = SearchScopeKind.Project;
            popup.FileMask = "*.java";
            popup.MatchCase = true;
            popup.Text = "hello";
            await Searched(popup);
            string said = await window.ReplaceInFilesAsync(popup.Query, "bye", popup.Found.Replaceable);
            Assert.Equal("Replaced 3 matches in 2 files", said);
            // The open file changed as an edit, unsaved; the closed one was written.
            TextDocument open = window.FindOpenDocument(main)!;
            Assert.Contains("\"bye\"", open.Snapshot.ToString());
            Assert.Contains("\"Hello\"", open.Snapshot.ToString());
            Assert.True(open.IsModified);
            Assert.DoesNotContain("bye", File.ReadAllText(main));
            Assert.Equal("package demo;\n\nclass Greeter { String bye() { return \"bye\"; } }\n", File.ReadAllText(greeter));
            open.Undo();
            Assert.DoesNotContain("bye", open.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReplaceInFilesNeverWritesThroughALink()
    {
        string outside = TestFolders.Create("wayfarer-find-outside-");
        string target = Path.Combine(outside, "Shared.java");
        File.WriteAllText(target, "class Shared { String s = \"hello\"; }\n");
        string link = Path.Combine(root, "docs", "Shared.java");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // This system lets no one without the right make a link: nothing to check.
            TestFolders.Delete(outside);
            return;
        }
        EditorWindow window = await OpenAsync();
        try
        {
            FilesFound escaped = await FileSearch.FindAsync([link], new SearchQuery("hello"), _ => null,
                TestContext.Current.CancellationToken, within: PathNames.Canonical(root));
            Assert.Empty(escaped.Matches);
            Assert.Equal(0, escaped.Work.Read);
            SearchMatch match = new(link, 0, 27, 5, "class Shared { String s = \"hello\"; }");
            string said = await window.ReplaceInFilesAsync(new SearchQuery("hello"), "bye", [match]);
            Assert.Equal("Nothing replaced; not replaced: Shared.java (a link, or outside the folder where a link leads)", said);
            Assert.Contains("hello", File.ReadAllText(target));
        }
        finally
        {
            window.Close();
            File.Delete(link);
            TestFolders.Delete(outside);
        }
    }

    [Fact]
    public async Task CountAsyncCountsPastHundredThousandMatchesRespectsWithinAndTracksStopped()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string first = Path.Combine(root, "count-a.txt");
        string second = Path.Combine(root, "count-b.txt");
        string open = Path.Combine(root, "open.txt");
        string timedOut = Path.Combine(root, "timed-out.txt");
        File.WriteAllText(first, new string('!', 60_000));
        File.WriteAllText(second, new string('!', 50_000));
        File.WriteAllText(timedOut, "hold-marker");
        string outside = TestFolders.Create("wayfarer-count-outside-");
        string target = Path.Combine(outside, "Outside.txt");
        File.WriteAllText(target, new string('!', 1_000));
        string link = Path.Combine(root, "docs", "Outside.txt");
        bool linked = false;
        try
        {
            File.CreateSymbolicLink(link, target);
            linked = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Systems without symlink rights skip the link check.
        }
        try
        {
            string[] paths = linked ? [first, second, open, link] : [first, second, open];
            MatchCounts counted = await FileSearch.CountAsync(paths, new SearchQuery("!"),
                path => path == open ? TextSnapshot.From(new string('!', 5_000)) : null,
                cancel, within: PathNames.Canonical(root));
            Assert.Equal(115_000, counted.TotalMatches);
            Assert.Equal([60_000, 50_000, 5_000], counted.Files.Select(f => f.Matches));
            Assert.Empty(counted.Stopped);

            using IDisposable held = TextSearch.HoldPastLimit("hold-marker");
            MatchCounts stopped = await FileSearch.CountAsync([timedOut], new SearchQuery("hold-marker", Regex: true), _ => null, cancel);
            Assert.Equal([timedOut], stopped.Stopped);
            Assert.Empty(stopped.Replaceable);
        }
        finally
        {
            if (linked) File.Delete(link);
            TestFolders.Delete(outside);
        }
    }

    [AvaloniaFact]
    public async Task ReplaceAllReplacesOverHundredThousandMatchesAcrossBatchesAndRespectsStampsAndUndo()
    {
        string f1 = Path.Combine(root, "batch1.txt");
        string f2 = Path.Combine(root, "batch2.txt");
        string f3 = Path.Combine(root, "batch3.txt");
        string openPath = Path.Combine(root, "batch-open.txt");
        File.WriteAllText(f1, new string('!', 35_000));
        File.WriteAllText(f2, new string('!', 35_000));
        File.WriteAllText(f3, new string('!', 20_000));
        File.WriteAllText(openPath, new string('!', 15_000));
        EditorWindow window = await OpenAsync();
        try
        {
            window.ReplaceBatchLimit = 2;
            window.OpenSource(openPath);
            FindInFilesPopup popup = window.ShowFindInFiles(replace: true)!;
            popup.ScopeKind = SearchScopeKind.Project;
            popup.FileMask = "*.txt";
            popup.Text = "!";
            popup.Replacement = "?";
            await Searched(popup);

            popup.RequestReplace();
            await Wait.UntilAsync(() => window.Asking is not null, now: () => window.StatusText ?? "no prompt");
            Control prompt = window.Asking!;
            string promptText = string.Join(" ", prompt.GetVisualDescendants().Concat(prompt.GetLogicalDescendants()).Distinct().OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("105,000 matches in 4 files", promptText, StringComparison.Ordinal);
            Button replaceAll = prompt.GetVisualDescendants().Concat(prompt.GetLogicalDescendants()).Distinct().OfType<Button>().Single(b => Equals(b.Content, "Replace All"));
            replaceAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await Wait.UntilAsync(() => window.StatusText == "Replaced 105,000 matches in 4 files", now: () => window.StatusText ?? "no status");
            Assert.Equal(new string('?', 35_000), File.ReadAllText(f1));
            Assert.Equal(new string('?', 35_000), File.ReadAllText(f2));
            Assert.Equal(new string('?', 20_000), File.ReadAllText(f3));
            Assert.Equal(new string('?', 15_000), window.FindOpenDocument(openPath)!.Snapshot.ToString());

            // Global Undo reverts every batch as one command.
            Assert.True(window.UndoThere(false));
            await Wait.UntilAsync(() => window.Asking is not null);
            Button undo = window.Asking!.GetVisualDescendants().Concat(window.Asking!.GetLogicalDescendants()).Distinct().OfType<Button>().Single(b => Equals(b.Content, "Undo"));
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => window.StatusText == "Undone: Replace in Files", now: () => window.StatusText ?? "no status");
            Assert.Equal(new string('!', 35_000), File.ReadAllText(f1));
            Assert.Equal(new string('!', 35_000), File.ReadAllText(f2));
            Assert.Equal(new string('!', 20_000), File.ReadAllText(f3));
            Assert.Equal(new string('!', 15_000), window.FindOpenDocument(openPath)!.Snapshot.ToString());

            // File-stamp mismatch in batch 0 refuses that file while batch 1 still proceeds.
            string s1 = Path.Combine(root, "stamp1.txt");
            string s2 = Path.Combine(root, "stamp2.txt");
            string s3 = Path.Combine(root, "stamp3.txt");
            File.WriteAllText(s3, "OLD");
            File.WriteAllText(s1, "OLD");
            File.WriteAllText(s2, "OLD");
            window.ReplaceBatchLimit = 1;
            int preparedCount = 0;
            window.AgentReplacementPrepared = () =>
            {
                if (++preparedCount == 1)
                {
                    File.WriteAllText(s1, "CHANGED_ON_DISK");
                    File.WriteAllText(s3, "OLD OLD");
                }
                return Task.CompletedTask;
            };
            string status = await window.ReplaceInFilesAsync(new SearchQuery("OLD"), "NEW", [new FileMatches(s1, 1), new FileMatches(s2, 1), new FileMatches(s3, 1)]);
            Assert.Contains("Replaced 1 match in 1 file", status, StringComparison.Ordinal);
            Assert.Contains("stamp1.txt (edited while it was searched)", status, StringComparison.Ordinal);
            Assert.Equal("CHANGED_ON_DISK", File.ReadAllText(s1));
            Assert.Equal("NEW", File.ReadAllText(s2));
            Assert.Contains("stamp3.txt (edited while it was searched)", status, StringComparison.Ordinal);
            Assert.Equal("OLD OLD", File.ReadAllText(s3));
        }
        finally
        {
            window.AgentReplacementPrepared = null;
            window.Close();
        }
    }

    [Fact]
    public void PlanRefusesOverlongRegexExpansionOnClosedFileBeforeAllocating()
    {
        string huge = Path.Combine(root, "expand.txt");
        File.WriteAllText(huge, new string('a', 20_000));
        SearchPattern pattern = SearchPattern.For(new SearchQuery("a", Regex: true), TextSearch.Apart);
        FileSearch.Replacing plan = FileSearch.Plan(huge, null, pattern, "$_", needEdits: false, TestContext.Current.CancellationToken);
        Assert.NotNull(plan.Why);
        Assert.Contains("more than", plan.Why, StringComparison.Ordinal);
        Assert.Null(plan.After);
        Assert.Empty(plan.Edits);
    }

    [AvaloniaFact]
    public async Task ShortcutOpensFindInFilesWithTheSelectedWord()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(Path.Combine(root, "app", "src", "main", "java", "demo", "Greeter.java"));
            int at = window.Editor.Document.Snapshot.ToString().IndexOf("Greeter", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(at, "Greeter".Length));
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.F, modifier | RawInputModifiers.Shift, PhysicalKey.F, null);
            Dispatcher.UIThread.RunJobs();
            FindInFilesPopup popup = Assert.IsType<FindInFilesPopup>(window.SearchShown);
            Assert.Equal("Greeter", popup.Text);
            await Searched(popup, again: false);
            // The pom's "greeter" too: Match case is off.
            Assert.Equal("2 matches in 2 files", popup.Status);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(window.SearchShown);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Find in Files and Replace in Files open on what Find in the file does: a selection on one line as it is,
    /// several words too, looked for with no choice on, else the word the caret is in. With neither they open on the folder's
    /// last search with its choices, searched for and chosen whole; another folder has none.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpensOnWhatFindInTheFileWouldElseOnTheFoldersLastSearch(bool replace)
    {
        string other = TestFolders.Create("wayfarer-find-other-");
        File.WriteAllText(Path.Combine(other, "notes.txt"), "nothing here\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java"));
            string text = window.Editor.Document.Snapshot.ToString();
            int greeting = text.IndexOf("greeting", StringComparison.Ordinal);
            foreach ((TextRange chosen, string starts) in ((TextRange, string)[])
            [
                (new TextRange(text.IndexOf("String greeting", StringComparison.Ordinal), "String greeting".Length), "String greeting"),
                (new TextRange(greeting, 5), "greet"),
                (new TextRange(greeting + 2, 0), "greeting"),
            ])
            {
                window.Editor.Select(chosen);
                FindInFilesPopup popup = window.ShowFindInFiles(replace)!;
                Assert.Equal(new SearchQuery(starts), popup.Query);
                await Searched(popup, again: false);
                Assert.NotEmpty(popup.Matches);
                popup.GiveUp();
                window.Editor.Select(chosen);
                window.FindBar.Close();
                Assert.Null(window.Actions.Registry.Run(AppActions.Find));
                Assert.Equal(starts, window.FindBar.CurrentQuery.Text);
                window.FindBar.Close();
            }

            // Two lines chosen start nothing.
            window.Editor.Select(new TextRange(greeting, text.IndexOf("other", StringComparison.Ordinal) - greeting));
            FindInFilesPopup searched = window.ShowFindInFiles(replace)!;
            Assert.Equal(new SearchQuery("greeting"), searched.Query);
            (searched.MatchCase, searched.Words, searched.Text) = (true, true, "hello");
            await Searched(searched);
            SearchQuery asked = searched.Query;
            searched.GiveUp();
            FindInFilesPopup again = window.ShowFindInFiles(replace)!;
            Assert.Equal(asked, again.Query);
            await Searched(again, again: false);
            Assert.NotEmpty(again.Matches);
            await Wait.UntilAsync(() => again.QueryBox.SelectedText == "hello");
            // Closed with nothing in it, it keeps the last search.
            again.Text = string.Empty;
            again.GiveUp();
            FindInFilesPopup kept = window.ShowFindInFiles(replace)!;
            Assert.Equal(asked, kept.Query);
            // Turned to the other of the two while it is open, it goes on with what it was asked.
            kept.Text = "Hello";
            FindInFilesPopup turned = window.ShowFindInFiles(!replace)!;
            Assert.Equal(asked with { Text = "Hello" }, turned.Query);
            // Emptied, it stays empty.
            turned.Text = string.Empty;
            FindInFilesPopup emptied = window.ShowFindInFiles(replace)!;
            Assert.Equal(asked with { Text = string.Empty }, emptied.Query);
            emptied.Text = "Hello";
            emptied.GiveUp();

            await window.OpenWorkspaceAsync(other, TestContext.Current.CancellationToken);
            FindInFilesPopup elsewhere = window.ShowFindInFiles(replace)!;
            Assert.Equal(new SearchQuery(string.Empty), elsewhere.Query);
            elsewhere.Text = "nothing";
            elsewhere.GiveUp();
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.Equal(asked with { Text = "Hello" }, window.ShowFindInFiles(replace)!.Query);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(other);
        }
    }

    /// <summary>The popup's search as it stands, once the changes made to it (whose events the dispatcher raises later)
    /// have landed: searched again now, or with <paramref name="again"/> false the search they began waited for.</summary>
    private static async Task Searched(FindInFilesPopup popup, bool again = true)
    {
        Dispatcher.UIThread.RunJobs();
        if (again)
        {
            await popup.SearchAsync();
        }
        await Wait.UntilAsync(() => !popup.Status.StartsWith("Searching…", StringComparison.Ordinal));
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
