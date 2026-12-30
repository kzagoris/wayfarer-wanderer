using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.2's previews, Explorer additions and updater polish, in Wayfarer: a Markdown file's, an SVG's and
/// an HTML file's preview following its text, each kind's layout (Editor, Split, Preview) kept and restored in another
/// window; Add › Existing Item… copying or linking files in as one Undo step; Compare Files; Restart to Update answering at
/// once, the watch handed to a window left open, a Mac copy that cannot update itself saying why; What's New's notes.</summary>
[Collection(TrashCollection.Name)]
public sealed class PreviewsAndExplorerTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-previews-");
    private readonly string state = TestFolders.Create("wayfarer-previews-state-");
    private readonly string outside = TestFolders.Create("wayfarer-previews-outside-");
    private readonly string trash = TestFolders.Create("wayfarer-previews-trash-");
    private readonly string readme;
    private readonly string picture;
    private readonly string page;
    private readonly string main;

    public PreviewsAndExplorerTests()
    {
        Write(root, "pom.xml", "<project />");
        readme = Write(root, "README.md", "# Demo\n\nSome **words** and a [guide](docs/guide.md).\n\n- one\n- two\n\n## Install\n\n```java\nclass A {}\n```\n");
        Write(root, "docs/guide.md", "# Guide\n");
        picture = Write(root, "logo.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"20\" viewBox=\"0 0 80 40\"><rect width=\"80\" height=\"40\" fill=\"#336699\"/><circle cx=\"20\" cy=\"20\" r=\"10\" fill=\"red\"/></svg>\n");
        page = Write(root, "site/index.html", "<!DOCTYPE html>\n<html><head><title>Home page</title><style>p { color: red; }</style><script>document.write('<p>ran</p>');</script></head>\n<body><h1>Welcome</h1><p>Hello <b>there</b>.</p><ul><li>First</li><li>Second</li></ul></body></html>\n");
        main = Write(root, "src/main/java/demo/Main.java", "class Main {}\n");
        Trash.Folder = trash;
    }

    public void Dispose()
    {
        Trash.Folder = null;
        EditorWindow.WindowsInstead = null;
        EditorWindow.ForgetUpdates();
        foreach (string folder in new[] { root, state, outside, trash })
        {
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Nothing on the web that a file of a folder not trusted names is fetched to preview it: no picture, stylesheet,
    /// script or import. A server here would be asked for each.</summary>
    [AvaloniaFact]
    public async Task PreviewsOfAFolderNotTrustedFetchNothingItsFilesNameOnTheWeb()
    {
        using System.Net.Sockets.TcpListener web = new(System.Net.IPAddress.Loopback, 0);
        web.Start();
        string at = $"http://127.0.0.1:{((System.Net.IPEndPoint)web.LocalEndpoint).Port}";
        File.WriteAllText(readme, $"# Demo\n\n![one]({at}/a.png)\n\n<img src=\"{at}/b.png\">\n\n<picture><source srcset=\"{at}/c.png\"><img src=\"{at}/d.png\"></picture>\n\nThe end.\n");
        File.WriteAllText(picture, $"<?xml-stylesheet href=\"{at}/a.css\"?><!DOCTYPE svg SYSTEM \"{at}/svg.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><style>@import url({at}/b.css); rect {{ fill: url({at}/c.svg#x) }}</style><image href=\"{at}/a.png\" width=\"9\" height=\"9\"/><use href=\"{at}/d.svg#y\"/><rect width=\"9\" height=\"9\"/></svg>");
        File.WriteAllText(page, $"<!DOCTYPE html><html><head><title>Home page</title><link rel=\"stylesheet\" href=\"{at}/a.css\"><script src=\"{at}/a.js\"></script></head><body><img src=\"{at}/a.png\"><iframe src=\"{at}/b.html\"></iframe><p>Hello</p></body></html>");
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.False(window.Session!.IsTrusted);
            window.OpenSource(readme);
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > 0 && window.MarkdownPreview.Text.Contains("The end.", StringComparison.Ordinal));
            Assert.Empty(window.MarkdownPreview.Pictures);
            window.OpenSource(picture);
            await Wait.UntilAsync(() => window.SvgPreview.Picture is not null || window.SvgPreview.Said is not null);
            Assert.Null(window.SvgPreview.Said);
            Assert.Contains("on the web", window.SvgPreview.LeftOut, StringComparison.Ordinal);
            window.OpenSource(page);
            Assert.Null(window.Actions.Registry.Run(AppActions.HtmlPreview));
            await Wait.UntilAsync(() => window.HtmlPreview.Drawn > 0);
            Assert.Equal(Refusals.Untrusted, window.HtmlPreview.Why);
            Assert.False(window.HtmlPreview.Shows);
            Assert.False(web.Pending(), "A preview in a folder not trusted reached a server its file names");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MarkdownSvgAndHtmlPreviewsFollowTheirFileAndItsEdits()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // A Markdown file opens with its preview beside it, its layouts on the tab strip.
            window.OpenSource(readme);
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > 0);
            Assert.True(window.MarkdownPreview.IsVisible);
            Assert.True(window.PreviewLayouts.IsVisible);
            Assert.Equal(PaneView.Split, window.PreviewLayouts.Choice);
            Assert.Contains("Demo", window.MarkdownPreview.Text, StringComparison.Ordinal);
            Assert.Contains("Some words and a guide.", window.MarkdownPreview.Text, StringComparison.Ordinal);
            MarkdownText linked = window.MarkdownPreview.Blocks.Single(b => b.Links.Any());
            Assert.Equal("guide", linked.Links.Single().Words);
            linked.Open(new Uri("docs/", UriKind.Relative));
            await Wait.UntilAsync(() => window.Explorer.Selected?.Path == Path.Combine(root, "docs"));
            Assert.Equal(readme, window.SourcePath);
            // A link to a file beside it opens that file.
            linked.Open(linked.Links.Single().Target);
            await Wait.UntilAsync(() => window.SourcePath == Path.Combine(root, "docs", "guide.md"));
            window.OpenSource(readme);

            // An edit is drawn once typing pauses.
            int drawn = window.MarkdownPreview.Drawn;
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "\n## Notes\n\nAdded later.\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > drawn && window.MarkdownPreview.Text.Contains("Added later.", StringComparison.Ordinal));

            // An SVG shows its picture at its own size, drawn again as it changes; text that draws nothing keeps the last.
            window.OpenSource(picture);
            await Wait.UntilAsync(() => window.SvgPreview.Picture is not null);
            Assert.False(window.MarkdownPreview.IsVisible);
            Assert.True(window.SvgPreview.IsVisible);
            Assert.Equal((40d, 20d), (window.SvgPreview.Picture!.Size.Width, window.SvgPreview.Picture.Size.Height));
            Assert.NotNull(window.SvgPreview.Shown);
            text = window.Editor.Document;
            text.Edit([new TextEdit(0, text.Snapshot.Length, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><image href=\"https://example.com/a.png\" width=\"9\" height=\"9\"/><path d=\"M0 0 L10 10\" stroke=\"black\"/></svg>")],
                SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => window.SvgPreview.LeftOut is not null);
            Assert.Equal("Not drawn: https://example.com/a.png, on the web", window.SvgPreview.LeftOut);
            Assert.Equal((10d, 10d), (window.SvgPreview.Picture!.Size.Width, window.SvgPreview.Picture.Size.Height));
            text.Edit([new TextEdit(0, text.Snapshot.Length, "<svg")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => window.SvgPreview.Said is not null);
            Assert.StartsWith("The SVG's XML does not read", window.SvgPreview.Said, StringComparison.Ordinal);
            Assert.NotNull(window.SvgPreview.Shown);

            // An HTML file opens with its editor alone; its preview turned on, in a folder not trusted, draws its text and
            // structure, never its script.
            window.OpenSource(page);
            Assert.False(window.HtmlPreview.IsVisible);
            Assert.Equal(PaneView.Editor, window.PreviewLayouts.Choice);
            Assert.Null(window.Actions.Registry.Run(AppActions.HtmlPreview));
            await Wait.UntilAsync(() => window.HtmlPreview.Drawn > 0);
            Assert.True(window.HtmlPreview.IsVisible);
            Assert.Equal("Home page", window.HtmlPreview.Title);
            Assert.Equal(["Welcome", "Hello there.", "First", "Second"], window.HtmlPreview.Blocks.Select(b => b.Shown));
            Assert.DoesNotContain("ran", window.HtmlPreview.Text, StringComparison.Ordinal);
            // VS Code's Markdown keys (the toggle's) turn the shown file's own kind's preview off.
            Assert.Null(window.Actions.Registry.Run(AppActions.MarkdownPreview));
            Assert.False(window.HtmlPreview.IsVisible);

            // A file of no kind: the actions say whom they are for, and the strip goes.
            window.OpenSource(main);
            Assert.False(window.PreviewLayouts.IsVisible);
            Assert.Equal("The preview is for SVG files", window.Actions.Registry.WhyNot(AppActions.SvgPreview, window.Actions.Registry.Context()));
            Assert.StartsWith("The preview is for Markdown files, SVG files", window.Actions.Registry.WhyNot(AppActions.PreviewOnly, window.Actions.Registry.Context()), StringComparison.Ordinal);
            Assert.Equal([new MenuPlace("View", 2, 1)], window.Actions.Registry[AppActions.MarkdownPreview]!.Menus);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachKindsLayoutIsKeptAndRestoredInAnotherWindow()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenSource(readme);
            window.Editor.Focus();
            // Preview alone takes the keys; the editor has no width.
            window.ChooseLayout(PaneKind.Markdown, PaneView.Preview);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(window.MarkdownPreview, window.PreviewAlone);
            Assert.True(window.MarkdownPreview.IsVisible);
            Assert.True(window.MarkdownPreview.IsKeyboardFocusWithin);
            Assert.Equal(PaneView.Preview, window.PreviewLayouts.Choice);
            Assert.Equal(0, window.Editor.Bounds.Width);

            // An SVG's layout is its own: Editor Only from Find Action.
            window.OpenSource(picture);
            Assert.True(window.SvgPreview.IsVisible);
            Assert.Null(window.Actions.Registry.Run(AppActions.EditorOnly));
            Assert.False(window.SvgPreview.IsVisible);
            Assert.True(window.Actions.Registry[AppActions.EditorOnly]!.IsChecked!(window.Actions.Registry.Context()));
            window.OpenSource(readme);
            Assert.Same(window.MarkdownPreview, window.PreviewAlone);
        }
        finally
        {
            window.Close();
        }
        // Each choice is written on its own, with every kind's layout: the last one is waited for by what it chose.
        await Wait.UntilAsync(() => File.Exists(Path.Combine(state, StateStore.PreviewsFile))
            && File.ReadAllText(Path.Combine(state, StateStore.PreviewsFile)).Contains("\"svgLayout\": \"Editor\"", StringComparison.Ordinal));
        string kept = await File.ReadAllTextAsync(Path.Combine(state, StateStore.PreviewsFile), TestContext.Current.CancellationToken);
        Assert.Contains("\"markdownLayout\": \"Preview\"", kept, StringComparison.Ordinal);
        Assert.Contains("\"svgLayout\": \"Editor\"", kept, StringComparison.Ordinal);

        EditorWindow again = await OpenAsync();
        try
        {
            Assert.Equal((PaneView.Preview, PaneView.Editor, PaneView.Editor), (again.Previews.Of(PaneKind.Markdown), again.Previews.Of(PaneKind.Svg), again.Previews.Of(PaneKind.Html)));
            again.OpenSource(readme);
            await Wait.UntilAsync(() => again.MarkdownPreview.Drawn > 0);
            Assert.Same(again.MarkdownPreview, again.PreviewAlone);
            again.OpenSource(picture);
            Assert.False(again.SvgPreview.IsVisible);
            // Split from the strip shows both again.
            again.PreviewLayouts.Choice = PaneView.Split;
            again.ChooseLayout(PaneKind.Svg, PaneView.Split);
            Assert.True(again.SvgPreview.IsVisible);
            Assert.True(again.Editor.Bounds.Width >= 0);
        }
        finally
        {
            again.Close();
        }
    }

    // A window test, as each of this class is: what clears the windows' shared state after it is to run beside no other window test.
    [AvaloniaFact]
    public void AnHtmlPageIsReadForItsTextAndStructureAndAThemesIconForItsShapes()
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.HtmlPage("<html><head><script>alert('<b>x</b>')</script></head><body><nav><a href=\"a.html\">Home</a></nav>"
            + "<section><h2 align=\"center\">Title</h2><ol start=\"3\"><li>Three</li><li><p>Four</p></li></ol><pre><code class=\"language-java\">int a = 1 &lt; 2;</code></pre>"
            + "<table><tr><th>Name</th><th>Size</th></tr><tr><td>a*b</td><td>2</td></tr></table><blockquote>Quoted</blockquote><hr><span>Last</span></section></body></html>");
        Assert.Collection(blocks,
            b => Assert.Equal("Home", Markdown.Plain(Assert.IsType<Markdown.Phrase>(b).Parts)),
            b => Assert.Equal(2, Assert.IsType<Markdown.Phrase>(b).Level),
            b => Assert.Equal((true, 3, 2), (Assert.IsType<Markdown.Listing>(b).Ordered, ((Markdown.Listing)b).Start, ((Markdown.Listing)b).Items.Count)),
            b => Assert.Equal(("int a = 1 < 2;", "java"), (Assert.IsType<Markdown.Code>(b).Text, ((Markdown.Code)b).Info)),
            b => Assert.Equal(["Name", "Size"], Assert.IsType<Markdown.Table>(b).Header),
            b => Assert.IsType<Markdown.Quote>(b),
            b => Assert.IsType<Markdown.Rule>(b),
            b => Assert.Equal("Last", Markdown.Plain(Assert.IsType<Markdown.Phrase>(b).Parts)));
        Assert.Equal("a*b", Markdown.Plain(Markdown.Inlines(((Markdown.Table)blocks[4]).Rows[0][0])));
        Assert.Null(Markdown.HtmlTitle("<p>no title</p>"));

        (SvgDrawing? svg, string? why) = SvgDrawing.Read("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 12\"><g transform=\"translate(2 2)\"><rect width=\"4\" height=\"4\"/></g><image href=\"http://example.com/a.png\"/></svg>");
        Assert.Null(why);
        Assert.Equal((24d, 12d), (svg!.Width, svg.Height));
        Assert.Equal("The file is not an SVG document: its root element is not svg", SvgDrawing.Read("<html/>").Why);
        // A DTD's entities are never read.
        Assert.NotNull(SvgDrawing.Read("<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg>&x;</svg>").Why);
    }

    [AvaloniaFact]
    public async Task AddExistingItemCopiesOrLinksFilesInAsOneUndoStep()
    {
        string notes = Write(outside, "notes.txt", "notes");
        string data = Write(outside, "data.csv", "a,b");
        string guide = Path.Combine(root, "docs", "guide.md");
        EditorWindow window = await OpenAsync();
        try
        {
            string docs = Path.Combine(root, "docs");
            window.PickFilesInstead = _ => Task.FromResult<IReadOnlyList<string>>([notes, data, guide]);
            IReadOnlyList<string>? asked = null;
            window.CopyOrLinkInstead = files =>
            {
                asked = files;
                return EditorWindow.CopyHereAnswer;
            };
            Choose(window, "docs");
            Assert.Null(window.Actions.Registry.Run(AppActions.AddExistingItem, window.Actions.Registry.Context().In(window.ToolDock[ToolWindowIds.Explorer])));
            await Wait.UntilAsync(() => File.Exists(Path.Combine(docs, "data.csv")));
            // Asked once, of the files outside the folder; the one inside it is said so.
            Assert.Equal([notes, data], asked);
            Assert.Equal("notes", await File.ReadAllTextAsync(Path.Combine(docs, "notes.txt"), TestContext.Current.CancellationToken));
            Assert.Equal("Copied notes.txt and data.csv into docs; guide.md is in docs already", window.Explorer.Said);
            Assert.True(File.Exists(notes));

            // One Undo takes the whole add back, Redo does it again.
            Choose(window, "docs");
            window.Explorer.FocusRows();
            Assert.Null(window.Actions.Registry.Run(Passenger.Editor.EditorActions.Undo, window.Actions.Registry.Context().In(window.ToolDock[ToolWindowIds.Explorer])));
            await Settle();
            Assert.False(File.Exists(Path.Combine(docs, "notes.txt")), window.Explorer.Said);
            Assert.False(File.Exists(Path.Combine(docs, "data.csv")));
            Assert.True(File.Exists(guide));
            Assert.Equal("Deleted data.csv and notes.txt", window.Explorer.Said);
            window.Explorer.FocusRows();
            window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, "y");
            await Settle();
            Assert.True(File.Exists(Path.Combine(docs, "notes.txt")) && File.Exists(Path.Combine(docs, "data.csv")));

            // Add as Link: a link of the file's name to where it is, where the system makes links.
            string other = Write(outside, "linked.txt", "linked");
            IReadOnlyList<string> linked = await window.AddExistingItemsAsync(root, [other], link: true);
            if (linked.Count == 1)
            {
                Assert.Equal(other, PathNames.Canonical(new FileInfo(Path.Combine(root, "linked.txt")).LinkTarget!));
                Assert.Equal("linked", await File.ReadAllTextAsync(Path.Combine(root, "linked.txt"), TestContext.Current.CancellationToken));
                Assert.StartsWith("Linked linked.txt into", window.Explorer.Said, StringComparison.Ordinal);
            }
            else
            {
                // Windows without Developer Mode refuses a user's links: said, nothing made.
                Assert.Contains("linked.txt could not be linked", window.Explorer.Said, StringComparison.Ordinal);
            }
            // A name taken refuses a link.
            Assert.Empty(await window.AddExistingItemsAsync(docs, [notes], link: true));
            Assert.Equal("notes.txt is already in docs", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CompareFilesShowsTwoFilesChosenTogetherOrOnePicked()
    {
        string left = Write(root, "a.txt", "one\ntwo\nthree\n");
        string right = Write(root, "b.txt", "one\n2\nthree\n");
        EditorWindow window = await OpenAsync();
        window.SettingsKept.Update(s => s with { OpenDiffsIn = WayfarerWanderer.App.Shell.Settings.DiffPlace.Window });
        try
        {
            Dispatcher.UIThread.RunJobs();
            ExplorerNode a = Choose(window, "a.txt");
            ExplorerNode b = window.Explorer.Tree.Rows.Single(r => r.Name == "b.txt");
            window.Explorer.RowList.SelectedItems!.Add(b);
            ActionContext inExplorer = window.Actions.Registry.Context().In(window.ToolDock[ToolWindowIds.Explorer]);
            Assert.Equal("Compare Files", window.Actions.Registry[AppActions.CompareFiles]!.TitleWhere(inExplorer));
            Assert.Null(window.Actions.Registry.Run(AppActions.CompareFiles, inExplorer));
            await Wait.UntilAsync(() => window.DiffWindows.Any());
            Assert.Equal("a.txt and b.txt", window.DiffWindows.Single().Title);
            window.DiffWindows.Single().Close();

            // One file chosen: Compare With… the file picked.
            window.Explorer.RowList.SelectedItems!.Clear();
            window.Explorer.RowList.SelectedItem = a;
            window.PickFilesInstead = _ => Task.FromResult<IReadOnlyList<string>>([right]);
            Assert.Equal("Compare With…", window.Actions.Registry[AppActions.CompareFiles]!.TitleWhere(inExplorer));
            Assert.Null(window.Actions.Registry.Run(AppActions.CompareFiles, inExplorer));
            await Wait.UntilAsync(() => window.DiffWindows.Any());
            window.DiffWindows.Single().Close();

            // A folder is no file to compare.
            Choose(window, "docs");
            Assert.Equal("Choose a file in the Project tool window", window.Actions.Registry.WhyNot(AppActions.CompareFiles, inExplorer));
            Assert.Null(await window.CompareFilesAsync(left, Path.Combine(root, "gone.txt")));
            Assert.Equal("gone.txt is not there", window.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RestartToUpdateAnswersAtOnceAndTheWatchMovesToAWindowLeftOpen()
    {
        EditorWindow watching = await OpenAsync();
        EditorWindow other = EditorApplication.CreateWindow(null);
        other.Title = "Wayfarer Wanderer - other";
        other.Show();
        List<EditorWindow> windows = [watching, other];
        EditorWindow.WindowsInstead = () => [.. windows.Where(w => w.IsVisible)];
        HeldUpdater updater = new("9.9.9");
        void KeptOpen(object? sender, WindowClosingEventArgs e) => e.Cancel = true;
        try
        {
            watching.WatchUpdates(state, updater);
            EditorWindow.Available = new LatestRelease("9.9.9", "v9.9.9", new Uri("https://example.com/v9.9.9"), null);
            Assert.Same(watching, EditorWindow.UpdatesWatcher);
            Assert.Equal((true, "Restart to update", "9.9.9", true, false), watching.UpdateNotice);
            Assert.Equal((true, "Restart to update", "9.9.9", true, false), other.UpdateNotice);

            // The click answers at once, in every window, before the look for other programs is done.
            updater.Look.Reset();
            other.Closing += KeptOpen;
            Assert.Null(watching.Actions.Registry.Run(AppActions.RestartToUpdate));
            await Wait.UntilAsync(() => watching.UpdateNotice.Turning);
            Assert.Equal((true, "Restarting to update", "9.9.9", false, true), watching.UpdateNotice);
            Assert.Equal((true, "Restarting to update", "9.9.9", false, true), other.UpdateNotice);
            Assert.Equal("Saving and closing to install version 9.9.9…", watching.StatusText);
            Assert.Equal("Restarting to update to version 9.9.9: Wayfarer is closing to install it",
                other.Actions.Registry.WhyNot(AppActions.RestartToUpdate, other.Actions.Registry.Context()));

            // A window kept open gives the restart up, its notice back as it was, saying why.
            updater.Look.Set();
            await Wait.UntilAsync(() => other.StatusText?.StartsWith("Did not restart", StringComparison.Ordinal) == true);
            Assert.Equal("Did not restart to update to version 9.9.9: the window Wayfarer Wanderer - other stayed open.", other.StatusText);
            Assert.Equal((true, "Restart to update", "9.9.9", true, false), other.UpdateNotice);

            // The watching window closed meanwhile: the watch, with the update ready, moved to the window left open.
            await Wait.UntilAsync(() => !watching.IsVisible);
            Assert.Same(other, EditorWindow.UpdatesWatcher);
            Assert.Null(other.Actions.Registry.WhyNot(AppActions.RestartToUpdate, other.Actions.Registry.Context()));
            Assert.Equal(0, updater.Installs);
        }
        finally
        {
            other.Closing -= KeptOpen;
            other.Close();
            watching.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMacCopyThatCannotUpdateItselfSaysWhyInItsNotice()
    {
        Assert.Same(Updater.Translocated, Updater.MacBundleBlocked("/private/var/folders/ab/T/AppTranslocation/1234/d/WayfarerWanderer.app", _ => true, out string why));
        Assert.StartsWith("macOS runs it from a copy of its own", why, StringComparison.Ordinal);
        // The bundle writable, its folder (a disk image's) not.
        UpdatedElsewhere? unwritable = Updater.MacBundleBlocked("/Volumes/Wayfarer/WayfarerWanderer.app", path => path.EndsWith(".app", StringComparison.Ordinal), out _);
        Assert.Matches(@"cannot write in [/\\]Volumes[/\\]Wayfarer, a disk image's", unwritable!.Why);
        Assert.True(unwritable.Download);
        Assert.Null(Updater.MacBundleBlocked("/Applications/WayfarerWanderer.app", _ => true, out _));

        EditorWindow window = await OpenAsync();
        EditorWindow.WindowsInstead = () => [window];
        try
        {
            EditorWindow.UpdatesElsewhere = Updater.Translocated;
            EditorWindow.Available = new LatestRelease("9.9.9", "v9.9.9", new Uri("https://example.com/WayfarerWanderer-macos-arm64.dmg"), "WayfarerWanderer-macos-arm64.dmg");
            Assert.Equal((true, "Download release", "9.9.9", true, false), window.UpdateNotice);
            Assert.Contains("move Wayfarer to your Applications folder in the Finder", window.UpdateNoticeTip, StringComparison.Ordinal);
            Assert.EndsWith("Click to open its download.", window.UpdateNoticeTip, StringComparison.Ordinal);
            Assert.DoesNotContain("Passenger", window.UpdateNoticeTip, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BundledHighlightsLeadToTheFullNotesAndStackInANarrowEditor()
    {
        ReleaseNotes notes = ReleaseNotes.Carried;
        using Stream? manifest = typeof(ReleaseNotesView).Assembly.GetManifestResourceStream("Highlights/highlights.json");
        if (manifest is null)
        {
            Assert.False(File.Exists(Repo.At("docs", "releases", notes.Version, "highlights.json")));
            return;
        }
        using JsonDocument data = JsonDocument.Parse(manifest);
        Assert.Equal(notes.Version, JsonMembers.Text(data.RootElement, "version"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.Width = 1280;
            window.Height = 1080;
            window.ToolDock.Hide(ToolWindowIds.Build);
            window.Notes = notes;
            Assert.Null(await window.ShowWhatsNewAsync());
            ReleaseNotesView view = Assert.IsType<ReleaseNotesView>(window.WhatsNewShown);
            window.UpdateLayout();
            var descendants = view.GetLogicalDescendants();
            var rows = descendants.OfType<DockPanel>().Where(panel => panel.Children.FirstOrDefault() is Border { Child: Image or ScrollViewer { Content: Image } }).ToList();
            var items = JsonMembers.Items(data.RootElement, "highlights");
            Assert.Equal(items.Count, rows.Count);
            Assert.Equal(items.Count(item => item.TryGetProperty("framesSha256", out _)),
                descendants.OfType<ReleasePlayer>().Count());
            Assert.InRange(rows.Count, 1, 3);
            if (view.Versions.Count > 1)
            {
                Expander previous = Assert.Single(descendants.OfType<Expander>());
                Assert.False(previous.IsExpanded);
                previous.IsExpanded = true;
                Assert.Contains(ReleaseNotes.HeadingOf(view.Versions[1]), view.Text, StringComparison.Ordinal);
                previous.IsExpanded = false;
            }
            Assert.All(rows, row => Assert.Equal(Dock.Left, DockPanel.GetDock(row.Children[0])));
            await ReleasePictures.CaptureAsync("overview", window, view);
            Button jump = descendants.OfType<Button>().Single(b => b.Content is "Full release notes ↓");
            jump.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(view.Offset.Y > 0);
            view.ScrollToHome();
            view.Width = 410;
            window.UpdateLayout();
            Assert.All(rows, row => Assert.Equal(Dock.Top, DockPanel.GetDock(row.Children[0])));
            await ReleasePictures.CaptureAsync("narrow", window, view);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WhatsNewShowsTheCarriedNotesInAnEditorTabOrReadsThemFromTheRelease()
    {
        string notes = Directory.CreateDirectory(Path.Combine(state, "notes")).FullName;
        Write(notes, "0.4.1.md", "Fixes for [the editor](https://example.com/editor).\n\n## Fixed\n\n- Undo\n");
        Write(notes, "0.4.0.md", "The first of 0.4.\n");
        Write(notes, "0.3.0.md", "Older.\n");
        EditorWindow window = await OpenAsync();
        try
        {
            List<Uri> browsed = [];
            window.ReleaseNotesBrowse = browsed.Add;
            window.Notes = new ReleaseNotes(notes, "0.4.1");
            Assert.Null(await window.ShowWhatsNewAsync());
            ReleaseNotesView shown = Assert.IsType<ReleaseNotesView>(window.WhatsNewShown);
            Assert.False(window.Editor.IsVisible);
            Assert.False(window.PreviewLayouts.IsVisible);
            Assert.Equal("What's New in 0.4.1", window.EditorTabs.Active?.Title);
            Assert.True(window.EditorTabs.Active is { IsReleaseNotes: true, IsReadOnly: true, HoldsText: false });
            Assert.Equal("What's New in Wayfarer Wanderer 0.4.1", shown.Title);
            Assert.Equal(["0.4.1", "0.4.0"], shown.Versions);
            Assert.DoesNotContain(shown.GetLogicalDescendants().OfType<Button>(), b => b.Content is "Full release notes ↓");
            Assert.Contains("Fixes for the editor.", shown.Text, StringComparison.Ordinal);
            Assert.Contains("What's New in Wayfarer Wanderer 0.4.0", shown.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Older.", shown.Text, StringComparison.Ordinal);
            MarkdownText linked = shown.Blocks.Single(b => b.Links.Any());
            Assert.Equal(new Uri("https://example.com/editor"), linked.Links.Single().Target);
            linked.Open(linked.Links.Single().Target);
            Assert.Equal([new Uri("https://example.com/editor")], browsed);

            // Switching to a source file shows the editor; switching back shows the rendered notes tab again.
            window.OpenSource(main);
            Assert.True(window.Editor.IsVisible);
            Assert.Null(window.WhatsNewShown);
            Assert.Null(await window.ShowWhatsNewAsync());
            Assert.False(window.Editor.IsVisible);
            Assert.NotNull(window.WhatsNewShown);
            Assert.Equal(2, window.EditorTabs.Tabs.Count);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            Assert.Null(window.WhatsNewShown);
            Assert.True(window.Editor.IsVisible);
            Assert.Equal([new MenuPlace("Help", 1, 2)], window.Actions.Registry[AppActions.WhatsNew]!.Menus);

            // A version the build carries no notes of: its release's, read once however often it is asked meanwhile, in a tab.
            window.Notes = new ReleaseNotes(notes, "0.6.0");
            TaskCompletionSource<(string?, string?)> reading = new();
            int reads = 0;
            window.FetchNotes = version =>
            {
                reads++;
                Assert.Equal("0.6.0", version);
                return reading.Task;
            };
            Task<string?> first = window.ShowWhatsNewAsync();
            Task<string?> second = window.ShowWhatsNewAsync();
            reading.SetResult(("Released **notes** of 0.6.0.", null));
            Assert.Null(await first);
            Assert.Null(await second);
            Assert.Equal(1, reads);
            Assert.NotNull(window.WhatsNewShown);
            Assert.Equal("What's New in 0.6.0", window.EditorTabs.Active?.Title);
            Assert.Contains("Released notes of 0.6.0.", window.WhatsNewShown!.Text, StringComparison.Ordinal);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // Neither carried nor released: said.
            window.Notes = new ReleaseNotes(notes, "0.7.0");
            window.FetchNotes = _ => Task.FromResult<(string?, string?)>((null, "the releases listed have no notes of version 0.7.0"));
            Assert.Equal("No release notes of version 0.7.0: this build carries none, and the releases listed have no notes of version 0.7.0.", await window.ShowWhatsNewAsync());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WhatsNewShowsOnceInAnEditorTabAfterAnUpdateAndStaysInFrontOfTheOpenedFolder()
    {
        string notes = Directory.CreateDirectory(Path.Combine(state, "once-notes")).FullName;
        Write(notes, "0.6.1.md", "New **release** features.\n\n## Highlights\n\n- Editor tab for What's New.\n");
        Write(notes, "0.6.0.md", "Earlier minor notes.\n");

        // 1. Fresh state: records this version and shows no What's New tab (Welcome greets a first start).
        string freshRoot = TestFolders.Create("wayfarer-whatsnew-fresh-");
        try
        {
            StateStore freshState = StateStore.Open(freshRoot);
            EditorWindow fresh = EditorApplication.CreateWindow(null);
            try
            {
                fresh.Notes = new ReleaseNotes(notes, "0.6.1");
                fresh.Show();
                fresh.ShowWhatsNewOnce(freshState);
                Assert.Null(fresh.WhatsNewShown);
                Assert.True(fresh.Welcome.IsVisible);
                Assert.Equal("0.6.1", freshState.Updates.Value.NotesShown);
            }
            finally
            {
                fresh.Close();
                freshState.Release();
            }
        }
        finally
        {
            TestFolders.Delete(freshRoot);
        }

        // 2. Updated state (older notesShown): opens What's New tab in front, survives OpenWorkspaceAsync, and does not show again.
        string updatedRoot = TestFolders.Create("wayfarer-whatsnew-updated-");
        try
        {
            File.WriteAllText(Path.Combine(updatedRoot, StateStore.UpdatesFile), """{ "version": 1, "notesShown": "0.6.0" }""");
            StateStore updatedState = StateStore.Open(updatedRoot);
            EditorWindow first = EditorApplication.CreateWindow(null);
            try
            {
                first.Notes = new ReleaseNotes(notes, "0.6.1");
                first.Show();
                first.ShowWhatsNewOnce(updatedState);
                Assert.NotNull(first.WhatsNewShown);
                Assert.False(first.Welcome.IsVisible);
                Assert.Equal("What's New in 0.6.1", first.EditorTabs.Active?.Title);

                // Reopening the folder at startup keeps the What's New tab open and in front.
                await first.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
                Assert.NotNull(first.WhatsNewShown);
                Assert.Equal("What's New in 0.6.1", first.EditorTabs.Active?.Title);
                Assert.Equal(["0.6.1", "0.6.0"], first.WhatsNewShown!.Versions);
                Assert.Equal("0.6.1", updatedState.Updates.Value.NotesShown);

                // Splitting with What's New open keeps its page in its own split when moving focus.
                first.OpenSource(main);
                first.SplitGroup(first.Splits.Active, first.EditorTabs.Tabs.First(t => t.Document.IsReleaseNotes).Document, Avalonia.Layout.Orientation.Horizontal);
                Assert.NotNull(first.WhatsNewShown);
                first.StepSplit(-1);
                Assert.True(first.Editor.IsVisible);
                Assert.Contains(first.Splits.Groups, g => g.ReleaseNotes.Content is ReleaseNotesView);
            }
            finally
            {
                first.Close();
                updatedState.Release();
            }

            // Next start on the same version shows no What's New tab.
            StateStore nextState = StateStore.Open(updatedRoot);
            EditorWindow next = EditorApplication.CreateWindow(null);
            try
            {
                next.Notes = new ReleaseNotes(notes, "0.6.1");
                next.Show();
                next.ShowWhatsNewOnce(nextState);
                Assert.Null(next.WhatsNewShown);
            }
            finally
            {
                next.Close();
                nextState.Release();
            }
        }
        finally
        {
            TestFolders.Delete(updatedRoot);
        }

        // 3. Older state with no notesShown record (UsedBefore == true): counts as an update and shows What's New once.
        string olderRoot = TestFolders.Create("wayfarer-whatsnew-older-");
        try
        {
            File.WriteAllText(Path.Combine(olderRoot, StateStore.SettingsFile), """{ "version": 1 }""");
            StateStore olderState = StateStore.Open(olderRoot);
            EditorWindow older = EditorApplication.CreateWindow(null);
            try
            {
                older.Notes = new ReleaseNotes(notes, "0.6.1");
                older.Show();
                older.ShowWhatsNewOnce(olderState);
                Assert.NotNull(older.WhatsNewShown);
                Assert.Equal("What's New in 0.6.1", older.EditorTabs.Active?.Title);
                Assert.Equal("0.6.1", olderState.Updates.Value.NotesShown);
            }
            finally
            {
                older.Close();
                olderState.Release();
            }
        }
        finally
        {
            TestFolders.Delete(olderRoot);
        }
    }

    [AvaloniaFact]
    public async Task AReleasesNotesAreReadFromTheFeed()
    {
        using HttpListener server = new();
        Uri address = new($"http://127.0.0.1:{WebAddress.FreeLoopbackPort()}/");
        server.Prefixes.Add(address.ToString());
        try
        {
            server.Start();
        }
        catch (Exception error) when (error is HttpListenerException or InvalidOperationException or ObjectDisposedException)
        {
            Assert.Skip($"No loopback listener here: {error.Message}");
        }
        var listing = new[]
        {
            new { tag_name = "v0.7.0-beta", body = "Beta.", draft = false, prerelease = true },
            new { tag_name = "v0.6.0", body = "Released **notes** of 0.6.0.", draft = false, prerelease = false },
        };
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Task serve = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                HttpListenerContext request = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, cancel);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(listing);
                request.Response.ContentLength64 = bytes.Length;
                await request.Response.OutputStream.WriteAsync(bytes, cancel);
                request.Response.Close();
            }
        }, cancel);
        ReleaseFeed feed = new(address, TimeSpan.FromSeconds(5));
        Assert.Equal(("Released **notes** of 0.6.0.", (string?)null), await Releases.NotesAsync(feed, "0.6.0", cancel));
        Assert.Equal(((string?)null, "the releases listed have no notes of version 0.7.0"), await Releases.NotesAsync(feed, "0.7.0", cancel));
        await serve;
    }

    [AvaloniaFact]
    public async Task ReviewFindingsOfThePreviewsAndTheExplorersUndo()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // Another Markdown file shown starts on no page, never the last file's with its links read from the new folder.
            window.OpenSource(readme);
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > 0 && window.MarkdownPreview.Blocks.Any());
            string guide = Path.Combine(root, "docs", "guide.md");
            window.OpenSource(guide);
            // The new page may already have finished. The old page's links must be gone either way.
            Assert.DoesNotContain(window.MarkdownPreview.Blocks, block => block.Links.Any());
            await Wait.UntilAsync(() => window.MarkdownPreview.Text == "Guide");

            // A picture's address is read decoded; a link to a binary file is said, not a crash.
            Write(root, "docs/my diagram.png", "\0\0not really a picture\0");
            Write(root, "docs/data.bin", "\0\0\0binary");
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "\n![diagram](my%20diagram.png) and [data](data.bin)\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => window.MarkdownPreview.Pictures.Any());
            MarkdownText linked = window.MarkdownPreview.Blocks.Single(b => b.Links.Any());
            linked.Open(linked.Links.Single().Target);
            await Wait.UntilAsync(() => window.StatusText == "data.bin is not text, so it does not open in the editor");
            Assert.Equal(guide, window.SourcePath);

            // A replace never throws away an open file's unsaved edits.
            string notes = Write(outside, "guide.md", "# Outside\n");
            window.Editor.Document.Edit([new TextEdit(0, 0, "unsaved ")], SelectionSet.Single(0), SelectionSet.Single(0));
            Assert.Empty(await window.AddExistingItemsAsync(Path.Combine(root, "docs"), [notes], link: false));
            Assert.Equal("guide.md in docs has unsaved changes: save or close it first", window.Explorer.Said);
            Assert.Equal("# Guide\n", await File.ReadAllTextAsync(guide, TestContext.Current.CancellationToken));

            // Undo leaves a file changed since the add as it is.
            string added = Write(outside, "added.txt", "first");
            Assert.Single(await window.AddExistingItemsAsync(root, [added], link: false));
            string copy = Path.Combine(root, "added.txt");
            await File.WriteAllTextAsync(copy, "changed since, by hand", TestContext.Current.CancellationToken);
            Choose(window, "docs");
            Assert.Null(window.Actions.Registry.Run(Passenger.Editor.EditorActions.Undo, window.Actions.Registry.Context().In(window.ToolDock[ToolWindowIds.Explorer])));
            await Settle();
            Assert.True(File.Exists(copy));
            Assert.Equal("added.txt has changed or gone since, so it was left as it is", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AnSvgsRootPaintIsItsChildrensAndNestedUsesAreBounded()
    {
        (SvgDrawing? stroked, _) = SvgDrawing.Read("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\" stroke=\"red\"><line x1=\"0\" y1=\"0\" x2=\"10\" y2=\"10\"/></svg>");
        Avalonia.Media.DrawingGroup drawn = stroked!.Draw();
        Assert.Contains(Flattened(drawn), d => d is Avalonia.Media.GeometryDrawing { Pen: not null });

        // Each level uses the one below it ten times: ten levels would be ten billion copies.
        StringBuilder svg = new("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><defs><rect id=\"l0\" width=\"1\" height=\"1\"/>");
        for (int level = 1; level <= 10; level++)
        {
            svg.Append($"<g id=\"l{level}\">");
            for (int copy = 0; copy < 10; copy++)
            {
                svg.Append($"<use xlink:href=\"#l{level - 1}\"/>");
            }
            svg.Append("</g>");
        }
        svg.Append("</defs><use xlink:href=\"#l10\"/></svg>");
        (SvgDrawing? bomb, _) = SvgDrawing.Read(svg.ToString());
        bomb!.Draw();
        Assert.Contains("elements past 20,000", bomb.LeftOut);

        static IEnumerable<Avalonia.Media.Drawing> Flattened(Avalonia.Media.DrawingGroup group) =>
            group.Children.SelectMany(c => c is Avalonia.Media.DrawingGroup inner ? Flattened(inner) : [c]);
    }

    /// <summary>An updater standing in for this system's, whose look for other programs running from the install waits on
    /// <see cref="Look"/> and finds none.</summary>
    private sealed class HeldUpdater : Updater
    {
        public HeldUpdater(string version) => Ready = version;

        public ManualResetEventSlim Look { get; } = new(true);

        public int Installs { get; private set; }

        public override string Installed => "a test's install";

        protected override Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel) =>
            Task.FromResult<UpdateOutcome>(new UpdateOutcome.Ready("ready"));

        public override void Install(bool restart) => Installs++;

        public override Task DiscardAsync() => Task.CompletedTask;

        public override IReadOnlyList<int> OtherProcesses()
        {
            Look.Wait(TimeSpan.FromSeconds(20));
            return [];
        }
    }

    private static async Task Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(20), "what the window posted from other threads lands");
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static ExplorerNode Choose(EditorWindow window, string name)
    {
        ExplorerNode row = window.Explorer.Tree.Rows.Single(r => r.Name == name);
        window.Explorer.RowList.SelectedItem = row;
        return row;
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.ToolDock.Show(ToolWindowIds.Explorer);
        window.UpdateLayout();
        return window;
    }

    private static string Write(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
