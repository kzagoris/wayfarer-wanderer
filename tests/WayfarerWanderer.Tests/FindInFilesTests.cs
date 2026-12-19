using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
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
        }, _ => TextSnapshot.From("hit"), false, null, choices, false);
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
