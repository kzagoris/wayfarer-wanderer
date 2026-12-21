using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Item 3 of the 2026-12-17 plan: Show History for a file (renames followed, staged or committed), a folder and the
/// repository's top; Show History for Selection's lines mapped through unsaved changes to the last commit's, those not
/// committed refused; Compare with Revision and Compare with Branch or Tag, each version found under the name it had; the
/// Explorer's row before the file shown; each action greyed with its reason where it cannot run; and vcs_log asking Git
/// the same.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FileHistoryTests : IDisposable
{
    // A folder and names with spaces and letters outside ASCII, which git quotes unless told not to.
    private const string Folder = "src dir";
    private const string One = "Ärger One.java";
    private const string Two = "Ärger Two.java";
    private const string Three = "Ärger Three.java";

    private readonly string root = TestFolders.Create("wayfarer-history-");
    private readonly List<string> others = [];

    public FileHistoryTests()
    {
        Init(root);
        Write("Main.java", Lines("a", "b", "c"));
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
        WorkspaceTrust.Trust(root);
    }

    [AvaloniaFact]
    public async Task SelectionHistoryPicture()
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is null)
        {
            return;
        }
        string path = Write("Route.java", Lines("class Route {", "    int stops() { return 1; }", "}"));
        Git("add", ".");
        Git("commit", "-qm", "Count stops on a route");
        Write("Route.java", Lines("class Route {", "    private int stops() { return 1; }", "}"));
        Git("commit", "-qam", "Keep the stop count private");
        Write("Route.java", Lines("class Route {", "    private int stops() { return 0; }", "}"));
        Git("commit", "-qam", "Start with an empty route");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(path);
            GitLogView tab;
            if (ReleasePictures.Recording)
            {
                window.Width = 1360;
                window.Editor.Focus();
                await ReleasePictures.CaptureAsync("git-history-0", window, window.Editor);
                TextSnapshot text = window.Editor.Document.Snapshot;
                window.Editor.Selections = SelectionSet.Single(new Selection(text.GetLineStart(1) + 4, text.GetLine(1).End));
                await ReleasePictures.ChooseAsync("git-history", window, A.ShowHistoryForSelection, "Show History");
                await Wait.UntilAsync(() => window.GitWindow.Titles[^1] == "Route.java, line 2");
                tab = Assert.IsType<GitLogView>(window.GitWindow.Shown);
            }
            else
            {
                tab = Assert.IsType<GitLogView>(await window.ShowSelectionHistoryAsync(path, 1, 1));
            }
            await tab.LoadAsync();
            Assert.Equal(3, tab.Rows.Count);
            await ReleasePictures.CaptureAsync("git-history", window, tab);
        }
        finally
        {
            Closed(window);
        }
    }

    public void Dispose()
    {
        foreach (string folder in (string[])[root, .. others])
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    /// <summary>A file's history crosses a committed rename and one staged since, with an edit not staged on top; Compare
    /// with Revision lists its commits and opens the one from before both renames under the name it had then; Compare
    /// with Branch or Tag finds the branch's version under the name the last commit has.</summary>
    [AvaloniaFact]
    public async Task AFilesHistoryFollowsItsRenamesAndComparesWithTheNamesItHad()
    {
        string three = RenamedTwiceAndStaged();
        // The current branch is listed first, though "other" sorts before it.
        Git("branch", "-m", "work");
        EditorWindow window = await OpenAsync();
        try
        {
            await window.Vcs.RefreshAsync();
            window.OpenSource(three);
            ActionContext context = window.Actions.Registry.Context();
            foreach (string id in (string[])[A.ShowHistory, A.ShowHistoryForSelection, A.CompareWithRevision, A.CompareWithBranch, A.GetFromBranch])
            {
                Assert.Null(window.Actions.Registry.WhyNot(id, context));
            }

            HistoryScope scope = await window.HistoryScopeAsync(three);
            Assert.Equal(Path.Combine(root, Folder, Two), scope.From);
            GitLogView tab = (await window.ShowHistoryAsync(three))!;
            await tab.LoadAsync();
            Assert.Equal(["rename to two", "change one", "add one"], tab.Rows.Select(r => r.Commit.Subject));
            Assert.Equal(Three, window.GitWindow.Titles[^1]);
            // Asked again, the tab open for it is brought forward rather than another opened.
            Assert.Same(tab, await window.ShowHistoryAsync(three));

            HistoryRevisionsPopup revisions = (await window.ShowCompareWithRevisionAsync(three))!;
            Assert.Same(revisions, window.SearchShown);
            Assert.Equal(["rename to two", "change one", "add one"], revisions.Rows.Select(r => r.Commit.Subject));
            Assert.Contains(revisions.Rows[2].Commit.Short, HistoryRevisionsPopup.DetailOf(revisions.Rows[2]));
            revisions.Selected = revisions.Rows[2];
            revisions.Choose();
            DiffView first = await DiffAsync(window);
            Assert.Equal(Lines("class One {", "}"), first.Left.Document.Snapshot.ToString());
            Close(window, first);

            RevisionsPopup branches = (await window.ShowCompareWithBranchAsync(three))!;
            Assert.Equal(["work", "other"], branches.Rows.Select(b => b.Name));
            Assert.Equal("Current branch", RevisionsPopup.KindOf(branches.Rows[0]));
            branches.Choose();
            DiffView head = await DiffAsync(window);
            Assert.Equal(Lines("class One {", "  int changed;", "}"), head.Left.Document.Snapshot.ToString());
            Assert.Equal(Lines("class One {", "  int changed;", "}", "// unstaged"), head.Right.Document.Snapshot.ToString());
            Close(window, head);
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>A folder's history lists the commits under it, the repository's top every commit; Show History for Selection
    /// and Compare with Revision need a file, and say so.</summary>
    [AvaloniaFact]
    public async Task AFoldersHistoryAndTheRepositorysTopListTheirCommits()
    {
        RenamedTwiceAndStaged();
        EditorWindow window = await OpenAsync();
        try
        {
            GitLogView folder = (await window.ShowHistoryAsync(Path.Combine(root, Folder)))!;
            await folder.LoadAsync();
            Assert.Equal(["rename to two", "change one", "add one"], folder.Rows.Select(r => r.Commit.Subject));
            GitLogView top = (await window.ShowHistoryAsync(root))!;
            await top.LoadAsync();
            Assert.Equal(["rename to two", "change one", "add one", "first"], top.Rows.Select(r => r.Commit.Subject));
            Assert.True(top.Scope!.IsFolder);

            Assert.Null(await window.ShowSelectionHistoryAsync(Path.Combine(root, Folder), 0, 0));
            Assert.Equal("Show History for Selection needs a file, not a folder", window.StatusText);
            Assert.Null(await window.ShowCompareWithRevisionAsync(Path.Combine(root, Folder)));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>Lines chosen in the editor are the last commit's once the unsaved lines above them are taken back, added or
    /// deleted; a selection partly uncommitted keeps the committed part, and one wholly uncommitted is refused.</summary>
    [AvaloniaFact]
    public async Task ASelectionsHistoryMapsUnsavedLinesToTheLastCommits()
    {
        string note = Write("Note.txt", Lines("l1", "l2", "l3", "l4", "l5"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add note");
        Write("Note.txt", Lines("l1", "l2", "l3", "L4", "l5"));
        Git("commit", "-q", "-am", "change l4");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(note);
            TextDocument text = window.Editor.Document;
            // Two lines added at the top, l2 deleted, none of it saved: the editor's line 4 is the last commit's line 3 (L4).
            Replace(window.Editor, 0, 0, "new 1\nnew 2\n");
            int l2 = text.Snapshot.ToString().IndexOf("l2\n", StringComparison.Ordinal);
            Replace(window.Editor, l2, 3, string.Empty);
            Assert.Equal(Lines("new 1", "new 2", "l1", "l3", "L4", "l5"), text.Snapshot.ToString());
            window.Editor.GoTo(new TextPosition(4, 1));
            ActionContext context = window.Actions.Registry.Context();
            Assert.Null(window.Actions.Registry.WhyNot(A.ShowHistoryForSelection, context));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, context));
            await Wait.UntilAsync(() => window.GitWindow.Titles[^1] == "Note.txt, line 5");
            GitLogView tab = (GitLogView)window.GitWindow.Shown;
            Assert.Equal((3, 3), (tab.Scope!.FirstLine, tab.Scope.LastLine));
            await tab.LoadAsync();
            Assert.Equal(["change l4", "add note"], tab.Rows.Select(r => r.Commit.Subject));

            // Selected forwards from l1 to the start of L4, which leaves L4 out: l1 and l3, the deleted l2 between them.
            TextSnapshot now = text.Snapshot;
            window.Editor.Selections = SelectionSet.Single(new Selection(now.GetLineStart(2) + 1, now.GetLineStart(4)));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            await Wait.UntilAsync(() => window.GitWindow.Titles[^1] == "Note.txt, lines 3–4");
            Assert.Equal((0, 2), (((GitLogView)window.GitWindow.Shown).Scope!.FirstLine, ((GitLogView)window.GitWindow.Shown).Scope!.LastLine));
            // Selected backwards from the end of l5 to inside L4.
            window.Editor.Selections = SelectionSet.Single(new Selection(now.GetLine(5).End, now.GetLineStart(4) + 1));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            await Wait.UntilAsync(() => window.GitWindow.Titles[^1] == "Note.txt, lines 5–6");
            Assert.Equal((3, 4), (((GitLogView)window.GitWindow.Shown).Scope!.FirstLine, ((GitLogView)window.GitWindow.Shown).Scope!.LastLine));

            HistoryScope part = await window.HistoryScopeAsync(note, (0, 3));
            Assert.Equal((0, 2), (part.FirstLine, part.LastLine));
            Assert.Null(await window.ShowSelectionHistoryAsync(note, 0, 1));
            Assert.Equal("The lines chosen are not committed yet", window.StatusText);
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>A file with CRLF line breaks maps its lines as one with LF does, open with unsaved lines or saved with
    /// them and closed; a file with no commits has no committed lines.</summary>
    [AvaloniaFact]
    public async Task CrlfFilesAndSavedChangesMapTheirLinesToo()
    {
        // Each line beside w2 changed since, so a line off by one shows another history.
        string crlf = Write("Windows.txt", "w1\r\nw2\r\nw3\r\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "add crlf");
        Write("Windows.txt", "W1\r\nw2\r\nw3\r\n");
        Git("commit", "-q", "-am", "change w1");
        Write("Windows.txt", "W1\r\nw2\r\nW3\r\n");
        Git("commit", "-q", "-am", "change w3");
        string saved = Write("Saved.txt", Lines("s1", "s2"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add saved");
        Write("Saved.txt", Lines("s0", "s1", "s2"));
        string loose = Write("Loose.txt", Lines("x"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(crlf);
            Replace(window.Editor, 0, 0, "w0\r\n");
            HistoryScope open = await window.HistoryScopeAsync(crlf, (2, 3));
            Assert.Equal((1, 2), (open.FirstLine, open.LastLine));
            GitLogView tab = (await window.ShowSelectionHistoryAsync(crlf, 3, 3))!;
            await tab.LoadAsync();
            Assert.Equal(["change w3", "add crlf"], tab.Rows.Select(r => r.Commit.Subject));
            GitLogView w2 = (await window.ShowSelectionHistoryAsync(crlf, 2, 2))!;
            await w2.LoadAsync();
            Assert.Equal(["add crlf"], w2.Rows.Select(r => r.Commit.Subject));

            HistoryScope closed = await window.HistoryScopeAsync(saved, (2, 2));
            Assert.Equal((1, 1), (closed.FirstLine, closed.LastLine));

            await Wait.UntilAsync(() => window.Vcs.Changes.Any(c => PathNames.Same(c.Path, loose)));
            InvalidOperationException none = await Assert.ThrowsAsync<InvalidOperationException>(() => window.HistoryScopeAsync(loose, (0, 0)));
            Assert.Equal("Loose.txt is not in the last commit, so none of its lines are committed yet", none.Message);
            window.OpenSource(loose);
            Assert.Equal("Loose.txt is not tracked by Git, so it has no history", window.Actions.Registry.WhyNot(A.ShowHistory, window.Actions.Registry.Context()));
            Assert.Null(window.Actions.Registry.WhyNot(A.CompareWithBranch, window.Actions.Registry.Context()));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>Compared with a branch that lacks the file, the status bar says so and nothing opens; a branch made from an
    /// older commit opens its text. In a detached HEAD, the history and the branches are there all the same.</summary>
    [AvaloniaFact]
    public async Task ComparingWithABranchThatLacksTheFileSaysSo()
    {
        Git("branch", "older");
        string added = Write("Added.java", Lines("class Added {}"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add added");
        Write("Main.java", Lines("a", "B", "c"));
        Git("commit", "-q", "-am", "change b");
        Git("checkout", "-q", "--detach", "HEAD");
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.Null(window.Vcs.Branch);
            window.OpenSource(added);
            RevisionsPopup lacking = (await window.ShowCompareWithBranchAsync(added))!;
            lacking.Selected = lacking.Rows.Single(b => b.Name == "older");
            lacking.Choose();
            await Wait.UntilAsync(() => window.StatusText == "Added.java is not in older");
            Assert.Empty(window.DiffWindows);

            window.OpenSource(Path.Combine(root, "Main.java"));
            RevisionsPopup branches = (await window.ShowCompareWithBranchAsync(Path.Combine(root, "Main.java")))!;
            Assert.Equal(["main", "older"], branches.Rows.Select(b => b.Name));
            branches.Selected = branches.Rows[1];
            branches.Choose();
            DiffView older = await DiffAsync(window);
            Assert.Equal(Lines("a", "b", "c"), older.Left.Document.Snapshot.ToString());
            Close(window, older);

            GitLogView tab = (await window.ShowHistoryAsync(Path.Combine(root, "Main.java")))!;
            await tab.LoadAsync();
            Assert.Equal(["change b", "first"], tab.Rows.Select(r => r.Commit.Subject));

            // Read while the person went on to another file, the popups stay shut.
            Task<HistoryRevisionsPopup?> revisions = window.ShowCompareWithRevisionAsync(Path.Combine(root, "Main.java"));
            Task<RevisionsPopup?> later = window.ShowCompareWithBranchAsync(Path.Combine(root, "Main.java"));
            window.OpenSource(added);
            Assert.Null(await revisions);
            Assert.Null(await later);
            Assert.Null(window.SearchShown);
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>While the Explorer asks, its chosen row is what the actions act on, not the file shown: a file for every
    /// one, a folder for Show History alone. Its Git submenu offers them.</summary>
    [AvaloniaFact]
    public async Task TheExplorersRowWinsOverTheOpenFile()
    {
        string other = Write("Other.java", Lines("class Other {}"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Write("docs/Read me.md", Lines("# Read me"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add other");
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Explorer);
            window.UpdateLayout();
            window.OpenSource(Path.Combine(root, "Main.java"));
            ExplorerNode row = window.Explorer.Tree.Rows.Single(r => r.Name == "Other.java");
            window.Explorer.RowList.SelectedItem = row;
            ActionContext explorer = window.Actions.Registry.Context().In(window.ToolDock[ToolWindowIds.Explorer]);
            Assert.Null(window.Actions.Registry.Run(A.ShowHistory, explorer));
            await Wait.UntilAsync(() => window.GitWindow.Titles[^1] == "Other.java");
            Assert.True(PathNames.Same(other, ((GitLogView)window.GitWindow.Shown).Scope!.Path));

            IReadOnlyList<Control> git = Sub(window.Explorer.MenuFor!(row)!, "Git");
            Assert.Equal([A.CompareWithRevision, A.CompareWithBranch, A.GetFromBranch, A.ShowHistory, A.AddToGitIgnore, A.GoToIgnoringLine],
                git.OfType<MenuItem>().Select(i => (string)i.Tag!));
            Assert.All(git.OfType<MenuItem>().Take(4), item => Assert.True(item.IsEnabled));

            ExplorerNode docs = window.Explorer.Tree.Rows.Single(r => r.Name == "docs");
            window.Explorer.RowList.SelectedItem = docs;
            Assert.Equal("Choose a file in the Project tool window", window.Actions.Registry.WhyNot(A.CompareWithRevision, explorer));
            Assert.Equal("Choose a file in the Project tool window", window.Actions.Registry.WhyNot(A.GetFromBranch, explorer));
            Assert.Null(window.Actions.Registry.WhyNot(A.ShowHistory, explorer));
            Assert.Equal([A.ShowHistory, A.AddToGitIgnore, A.GoToIgnoringLine],
                Sub(window.Explorer.MenuFor!(docs)!, "Git").OfType<MenuItem>().Select(i => (string)i.Tag!));
            // The editor, with the keys, acts on its own file whatever the Explorer has chosen.
            Assert.Null(window.Actions.Registry.WhyNot(A.CompareWithRevision, window.Actions.Registry.Context()));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>Outside a repository, in one with no commits, and with no file open, each action is greyed with its reason
    /// and is in the Git menu and Find Action.</summary>
    [AvaloniaFact]
    public async Task EachActionIsGreyedWithItsReasonWhereItCannotRun()
    {
        string[] ids = [A.ShowHistory, A.ShowHistoryForSelection, A.CompareWithRevision, A.CompareWithBranch, A.GetFromBranch];
        foreach (string id in ids)
        {
            Assert.Equal("Git", MainMenuPlaces.Of(id)[0].Path);
        }

        EditorWindow repository = await OpenAsync();
        try
        {
            foreach (string id in ids)
            {
                Assert.Equal(Refusals.NoFile, repository.Actions.Registry.WhyNot(id, repository.Actions.Registry.Context()));
                Assert.Contains(repository.Actions.Registry.All, a => a.Id == id);
            }
        }
        finally
        {
            Closed(repository);
        }

        string plain = Other("wayfarer-history-plain-");
        string file = Path.Combine(plain, "A.java");
        File.WriteAllText(file, "class A {}\n");
        EditorWindow outside = await OpenAsync(plain, repository: false);
        try
        {
            outside.OpenSource(file);
            foreach (string id in ids)
            {
                Assert.Equal(outside.Vcs.NoRepository, outside.Actions.Registry.WhyNot(id, outside.Actions.Registry.Context()));
            }
            Assert.Null(await outside.ShowHistoryAsync(file));
            Assert.Equal(outside.Vcs.NoRepository, outside.StatusText);
        }
        finally
        {
            Closed(outside);
        }

        string empty = Other("wayfarer-history-empty-");
        Init(empty);
        string fresh = Path.Combine(empty, "B.java");
        File.WriteAllText(fresh, "class B {}\n");
        EditorWindow unborn = await OpenAsync(empty);
        try
        {
            unborn.OpenSource(fresh);
            await Wait.UntilAsync(() => unborn.Vcs.HasNoCommits);
            foreach (string id in ids)
            {
                Assert.Equal("The repository has no commits yet", unborn.Actions.Registry.WhyNot(id, unborn.Actions.Registry.Context()));
            }
        }
        finally
        {
            Closed(unborn);
        }
    }

    /// <summary>vcs_log asks Git as Show History does: a file renamed since the last commit is followed there, and its lines
    /// are the editor's, unsaved ones taken back.</summary>
    [AvaloniaFact]
    public async Task VcsLogAsksForTheSameScope()
    {
        string three = RenamedTwiceAndStaged();
        EditorWindow window = await OpenAsync();
        window.AgentsUnattended = true;
        try
        {
            window.OpenSource(three);
            Replace(window.Editor, 0, 0, "// unsaved\n");
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string relative = $"{Folder}/{Three}";
            CallToolResult file = await McpWindowTests.CallAsync(agent, McpTools.VcsLog, new() { ["path"] = relative });
            Assert.Equal(["rename to two", "change one", "add one"], Subjects(McpWindowTests.Json(file)));
            // Each commit says what agents already read of it, the file under the name it had then.
            JsonElement renamed = McpWindowTests.Json(file)[0];
            Assert.Equal(["hash", "subject", "author", "date", "refs", "changes", "more"], renamed.EnumerateObject().Select(p => p.Name));
            Assert.Equal(["path", "kind", "from", "files", "staged"], renamed.GetProperty("changes")[0].EnumerateObject().Select(p => p.Name));
            Assert.Equal((Path.Combine(Folder, Two), "renamed", Path.Combine(Folder, One)), (renamed.GetProperty("changes")[0].GetProperty("path").GetString(),
                renamed.GetProperty("changes")[0].GetProperty("kind").GetString(), renamed.GetProperty("changes")[0].GetProperty("from").GetString()));
            // The editor's line 2 is the first commit's "class One {", reached across both renames.
            CallToolResult first = await McpWindowTests.CallAsync(agent, McpTools.VcsLog, new() { ["path"] = relative, ["startLine"] = 2, ["endLine"] = 2 });
            Assert.Equal(["add one"], Subjects(McpWindowTests.Json(first)));
            // The unsaved line alone is not committed, and is refused saying so.
            CallToolResult unsaved = await McpWindowTests.Refused(agent, McpTools.VcsLog, new() { ["path"] = relative, ["startLine"] = 1, ["endLine"] = 1 });
            Assert.Contains("The lines chosen are not committed yet", McpWindowTests.Text(unsaved), StringComparison.Ordinal);
            // The editor's line 3 is the last commit's line 2, "  int changed;".
            CallToolResult line = await McpWindowTests.CallAsync(agent, McpTools.VcsLog, new() { ["path"] = relative, ["startLine"] = 3, ["endLine"] = 3 });
            Assert.Equal(["change one"], Subjects(McpWindowTests.Json(line)));
            HistoryScope scope = await window.HistoryScopeAsync(three, (2, 2));
            Assert.Equal((1, 1), (scope.FirstLine, scope.LastLine));
        }
        finally
        {
            Closed(window);
        }

        static IReadOnlyList<string> Subjects(JsonElement commits) => [.. commits.EnumerateArray().Select(c => c.GetProperty("subject").GetString()!)];
    }

    /// <summary>Run from Find Action with the Explorer's row having had the keys, each action acts on that row, though the
    /// popup closing gives the keys to the editor and its file before the action runs.</summary>
    [AvaloniaFact]
    public async Task FromFindActionTheExplorersRowIsWhatTheActionsActOn()
    {
        string other = Write("Other.java", Lines("class Other {}"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add other");
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Explorer);
            window.UpdateLayout();
            window.OpenSource(Path.Combine(root, "Main.java"));
            ExplorerNode row = window.Explorer.Tree.Rows.Single(r => r.Name == "Other.java");
            window.Explorer.RowList.SelectedItem = row;

            Run(A.ShowHistory);
            await Wait.UntilAsync(() => window.GitWindow.Titles.LastOrDefault() is "Other.java" or "Main.java");
            Assert.True(PathNames.Same(other, ((GitLogView)window.GitWindow.Shown).Scope!.Path));
            Run(A.CompareWithRevision);
            await Wait.UntilAsync(() => window.SearchShown is HistoryRevisionsPopup);
            Assert.Equal(["add other"], ((HistoryRevisionsPopup)window.SearchShown!).Rows.Select(r => r.Commit.Subject));
            ((HistoryRevisionsPopup)window.SearchShown!).GiveUp();
            Run(A.CompareWithBranch);
            await Wait.UntilAsync(() => window.SearchShown is RevisionsPopup);
            Assert.Equal("Compare Other.java with Branch or Tag", ((RevisionsPopup)window.SearchShown!).Title);
            ((RevisionsPopup)window.SearchShown!).GiveUp();
            Run(A.GetFromBranch);
            await Wait.UntilAsync(() => window.SearchShown is RevisionsPopup);
            Assert.Equal("Get Other.java from Branch or Tag", ((RevisionsPopup)window.SearchShown!).Title);
            ((RevisionsPopup)window.SearchShown!).GiveUp();
        }
        finally
        {
            Closed(window);
        }

        // The row takes the keys, as a click on it gives them, and Find Action is chosen from there.
        void Run(string id)
        {
            window.Explorer.RowList.ScrollIntoView(window.Explorer.Selected!);
            window.UpdateLayout();
            Assert.True(window.Explorer.RowList.ContainerFromItem(window.Explorer.Selected!)!.Focus());
            ActionPopup find = window.ShowFindAction(window.Actions.Registry.All.Single(a => a.Id == id).Title);
            find.Selected = find.Rows.Single(a => a.Id == id);
            find.Choose();
        }
    }

    /// <summary>A file renamed with git mv and not committed is found in a branch under the name the last commit has it by,
    /// before a file of the branch that only shares its new name: Compare with Branch shows, and Get from Branch takes, the
    /// file's own version.</summary>
    [AvaloniaFact]
    public async Task AStagedRenameIsFoundInABranchUnderItsOldNameFirst()
    {
        Write("A.java", Lines("class A {}"));
        string b = Write("B.java", Lines("class Unrelated {}"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add a and b");
        Git("branch", "older");
        Git("rm", "-q", "B.java");
        Git("commit", "-q", "-m", "remove b");
        Git("mv", "A.java", "B.java");
        Write("B.java", Lines("class A {}", "// mine"));
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Origin(PathNames.Canonical(b)) is not null);
            window.OpenSource(b);
            RevisionsPopup compare = (await window.ShowCompareWithBranchAsync(b))!;
            compare.Selected = compare.Rows.Single(r => r.Name == "older");
            compare.Choose();
            DiffView older = await DiffAsync(window);
            Assert.Equal(Lines("class A {}"), older.Left.Document.Snapshot.ToString());
            Close(window, older);

            RevisionsPopup get = (await window.ShowGetFromBranchAsync(b))!;
            get.Selected = get.Rows.Single(r => r.Name == "older");
            get.Choose();
            await Wait.UntilAsync(() => window.GetFromQuestion is not null);
            window.GetFromQuestion!.Close(true);
            await Wait.UntilAsync(() => File.ReadAllText(b) != Lines("class A {}", "// mine"));
            Assert.Equal(Lines("class A {}"), File.ReadAllText(b));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>A file added as a copy of another, the other kept, begins there: its history does not go on into the
    /// commits of the file it was copied from, in the Git window or vcs_log, while a rename is still followed.</summary>
    [AvaloniaFact]
    public async Task AFilesHistoryStopsWhereItWasCopied()
    {
        Write("A.txt", Lines("ok"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add a");
        string copy = Write("B.txt", Lines("ok"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add b");
        EditorWindow window = await OpenAsync();
        window.AgentsUnattended = true;
        try
        {
            GitLogView tab = (await window.ShowHistoryAsync(copy))!;
            await tab.LoadAsync();
            Assert.Equal(["add b"], tab.Rows.Select(r => r.Commit.Subject));
            Assert.Equal(ChangeKind.Added, Assert.Single(Assert.Single(await window.Vcs.Repository!.HistoryAsync(tab.Scope!)).Changes).Kind);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            JsonElement log = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.VcsLog, new() { ["path"] = "B.txt" }));
            Assert.Equal(["add b"], log.EnumerateArray().Select(c => c.GetProperty("subject").GetString()));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>With rename detection turned off in the repository, a selection's history still crosses a committed
    /// rename to the commit that added its line.</summary>
    [AvaloniaFact]
    public async Task ASelectionsHistoryCrossesARenameWithRenameDetectionOff()
    {
        Write("Old.txt", Lines("one", "two"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add old");
        Git("mv", "Old.txt", "New.txt");
        Git("commit", "-q", "-m", "rename to new");
        Git("config", "diff.renames", "false");
        EditorWindow window = await OpenAsync();
        try
        {
            GitLogView tab = (await window.ShowSelectionHistoryAsync(Path.Combine(root, "New.txt"), 1, 1))!;
            await tab.LoadAsync();
            Assert.Equal(["add old"], tab.Rows.Select(r => r.Commit.Subject));
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>The text or the selection changed while a selection's history is read: no tab opens and nothing is said,
    /// as the lines read no longer name what the person has chosen.</summary>
    [AvaloniaFact]
    public async Task ASelectionChangedWhileItsHistoryIsReadShowsNothing()
    {
        string note = Write("Note.txt", Lines("l1", "l2", "l3"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add note");
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(note);
            int tabs = window.GitWindow.Titles.Count;
            window.Editor.GoTo(new TextPosition(2, 0));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            Replace(window.Editor, 0, 0, "new\n");
            // The new line alone would be refused as not committed, were the caret not moved off it meanwhile.
            window.Editor.GoTo(new TextPosition(0, 0));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            window.Editor.GoTo(new TextPosition(1, 0));
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            window.Editor.GoTo(new TextPosition(3, 0));
            // The last, left alone, opens its tab: those before it have ended by then.
            Assert.Null(window.Actions.Registry.Run(A.ShowHistoryForSelection, window.Actions.Registry.Context()));
            await Wait.UntilAsync(() => window.GitWindow.Titles.Count > tabs);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "a history read late would open its tab meanwhile");
            Assert.Equal(["Note.txt, line 4"], window.GitWindow.Titles.Skip(tabs));
            Assert.Equal((2, 2), (((GitLogView)window.GitWindow.Shown).Scope!.FirstLine, ((GitLogView)window.GitWindow.Shown).Scope!.LastLine));
            Assert.NotEqual("The lines chosen are not committed yet", window.StatusText);
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>A file Git ignores and does not track has the actions that read its history greyed with the reason, and a
    /// file in a submodule every one; a tracked file that an ignore rule matches keeps its history.</summary>
    [AvaloniaFact]
    public async Task IgnoredFilesAndASubmodulesFilesAreGreyedWithTheReason()
    {
        Write(".gitignore", Lines("*.log"));
        string kept = Write("Kept.log", Lines("kept"));
        Git("add", "-f", ".");
        Git("commit", "-q", "-m", "add kept");
        string ignored = Write("Build.log", Lines("built"));
        string lib = Path.Combine(root, "lib");
        Directory.CreateDirectory(lib);
        Init(lib);
        string inner = Path.Combine(lib, "Inner.java");
        File.WriteAllText(inner, "class Inner {}\n");
        GitIn(lib, "add", ".");
        GitIn(lib, "commit", "-q", "-m", "inner");
        Write(".gitmodules", "[submodule \"lib\"]\n\tpath = lib\n\turl = ./lib\n");
        Git("add", ".gitmodules", "lib");
        Git("commit", "-q", "-m", "add lib");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Submodules.Count == 1);
            string[] ids = [A.ShowHistory, A.ShowHistoryForSelection, A.CompareWithRevision, A.CompareWithBranch, A.GetFromBranch];
            window.OpenSource(ignored);
            foreach (string id in ids[..3])
            {
                Assert.Equal("Build.log is ignored by Git, so it has no history", window.Actions.Registry.WhyNot(id, window.Actions.Registry.Context()));
            }
            // Like a file Git does not track, it can be compared with a branch that has it.
            Assert.Null(window.Actions.Registry.WhyNot(A.CompareWithBranch, window.Actions.Registry.Context()));
            window.OpenSource(inner);
            foreach (string id in ids)
            {
                Assert.Equal("Inner.java is in the submodule lib, whose history is its own", window.Actions.Registry.WhyNot(id, window.Actions.Registry.Context()));
            }
            window.OpenSource(kept);
            foreach (string id in ids)
            {
                Assert.Null(window.Actions.Registry.WhyNot(id, window.Actions.Registry.Context()));
            }
        }
        finally
        {
            Closed(window);
        }
    }

    /// <summary>"Ärger One.java" in a folder with a space: added, changed, renamed to Two and committed, then renamed to
    /// Three with git mv and edited since, neither committed. A branch "other" stays at the first commit.</summary>
    private string RenamedTwiceAndStaged()
    {
        Git("branch", "other");
        Write($"{Folder}/{One}", Lines("class One {", "}"));
        Git("add", ".");
        Git("commit", "-q", "-m", "add one");
        Write($"{Folder}/{One}", Lines("class One {", "  int changed;", "}"));
        Git("commit", "-q", "-am", "change one");
        Git("mv", $"{Folder}/{One}", $"{Folder}/{Two}");
        Git("commit", "-q", "-m", "rename to two");
        Git("mv", $"{Folder}/{Two}", $"{Folder}/{Three}");
        return Write($"{Folder}/{Three}", Lines("class One {", "  int changed;", "}", "// unstaged"));
    }

    /// <summary>An edit made in the editor as typing makes one, nothing saved.</summary>
    private static void Replace(Passenger.Editor.CodeEditor editor, int start, int length, string text) =>
        editor.Document.Edit([new TextEdit(start, length, text)], editor.Selections, editor.Selections);

    private static async Task<DiffView> DiffAsync(EditorWindow window)
    {
        await Wait.UntilAsync(() => window.DiffWindows.Any());
        return window.DiffWindows.Last().View;
    }

    private static void Close(EditorWindow window, DiffView view) => window.DiffWindows.Single(w => w.View == view).Close();

    private static void Closed(EditorWindow window)
    {
        window.SettingsKept.Update(_ => new AppSettings());
        window.Close();
    }

    private async Task<EditorWindow> OpenAsync(string? folder = null, bool repository = true)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(folder ?? root, TestContext.Current.CancellationToken);
        window.SettingsKept.Update(s => s with { OpenDiffsIn = DiffPlace.Window });
        window.UpdateLayout();
        // These folders have no build, so their import fails; the status bar says so once that is posted, and would
        // otherwise say it over what a test waits to read there.
        await Wait.UntilAsync(() => window.ImportShown is null && window.ImportBanner.IsVisible);
        if (repository)
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
        }
        return window;
    }

    private static IReadOnlyList<Control> Sub(IEnumerable<Control> items, string header) =>
        [.. ((IEnumerable<object>)items.OfType<MenuItem>().Single(i => (string?)i.Header == header).ItemsSource!).OfType<Control>()];

    private string Other(string prefix)
    {
        string folder = TestFolders.Create(prefix);
        others.Add(folder);
        WorkspaceTrust.Trust(folder);
        return folder;
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Init(string folder)
    {
        GitIn(folder, "init", "-q", "-b", "main");
        GitIn(folder, "config", "user.name", "Test");
        GitIn(folder, "config", "user.email", "test@example.invalid");
        GitIn(folder, "config", "core.autocrlf", "false");
        GitIn(folder, "config", "commit.gpgsign", "false");
    }

    private void Git(params string[] args) => GitIn(root, args);

    private static void GitIn(string folder, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        git.StandardOutput.ReadToEnd();
        string error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
    }
}
