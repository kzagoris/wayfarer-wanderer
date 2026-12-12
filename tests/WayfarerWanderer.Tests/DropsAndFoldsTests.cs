using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Terminal;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Files dropped on the window from the system's file manager, and a file's folds kept with its folder:
/// a folder through File, Open's interactive path (its trust question included), files in the editor of the split
/// dropped on, paths typed on a terminal, and folds reopened as they closed - the person's own included, a late
/// language-server answer never overwriting what is kept, and a changed file's folds dropped where they no longer
/// stand. The live Java formatter check at the end switches a running JDT LS between IntelliJ's style, Eclipse's
/// built-in one and a formatter file's, asserting the layout changes each time.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class DropsAndFoldsTests : IDisposable
{
    private const string Xml = "<root>\n  <a>\n    one\n  </a>\n  <b>\n    two\n  </b>\n</root>\n";

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-drops-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-drops-state-").FullName);
    private readonly Dictionary<string, string> written = new(PathNames.Comparer);

    private string Write(string name, string text)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        written[name] = path;
        return path;
    }

    private string OtherFolder(string name)
    {
        string folder = PathNames.Canonical(Directory.CreateTempSubdirectory($"wayfarer-drops-{name}-").FullName);
        File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project />\n");
        return folder;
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
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    private async Task<EditorWindow> OpenWindowAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        if (folder is not null)
        {
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        }
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private string FoldsFile(string folder) => Path.Combine(ProjectState.FolderOf(state, folder), "folds.json");

    /// <summary>Files dragged from the file manager onto the middle of a control and dropped there, as the
    /// platform delivers such a drag (an enter, a move, the drop).</summary>
    private async Task DropAsync(EditorWindow window, Control onto, params string[] paths)
    {
        DataTransfer data = await DataForAsync(window, paths);
        DropRaw(window, onto, data);
    }

    private async Task<DataTransfer> DataForAsync(EditorWindow window, IEnumerable<string> paths)
    {
        DataTransfer data = new();
        foreach (string path in paths)
        {
            IStorageItem? item = Directory.Exists(path)
                ? await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(path))
                : await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
            if (item is not null)
            {
                data.Add(DataTransferItem.CreateFile(item));
            }
        }
        return data;
    }

    /// <summary>A drag over and a drop on <paramref name="onto"/> with <paramref name="data"/>, as the platform
    /// raises them (the routed events, from the control under the pointer).</summary>
    private static DragEventArgs RaiseDrag(Control onto, RoutedEvent<DragEventArgs> routed, IDataTransfer data)
    {
        DragEventArgs e = new(routed, data, onto, new Point(1, 1), KeyModifiers.None);
        onto.RaiseEvent(e);
        return e;
    }

    private static void DropRaw(EditorWindow window, Control onto, IDataTransfer data)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        RaiseDrag(onto, DragDrop.DragOverEvent, data);
        RaiseDrag(onto, DragDrop.DropEvent, data);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pump()
    {
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task Until(Func<bool> holds, string what, Func<string>? now = null)
    {
        for (int i = 0; i < 600; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (holds())
            {
                return;
            }
            await Task.Delay(25);
        }
        Assert.Fail($"Timed out waiting for {what}{now?.Invoke()}");
    }

    // Drops

    [AvaloniaFact]
    public async Task FilesDroppedOnTheEditorOpenInOrderWithTheLastActiveAndAFolderAsksThroughOpen()
    {
        string one = Write("One.txt", "one\n");
        string two = Write("Two.txt", "two\n");
        string other = OtherFolder("two");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            await DropAsync(window, window.Editor, one, two);
            Assert.Equal([one, two], window.EditorTabs.Tabs.Select(t => t.Document.Path));
            Assert.Equal(two, window.SourcePath);

            // A file and a folder together: the file opens first, then the folder is asked about through
            // File, Open - its trust question cancelling leaves this folder and the file open.
            string three = Write("Three.txt", "three\n");
            int asked = 0;
            window.TrustPromptRunner = _ =>
            {
                asked++;
                return Task.FromResult(ProjectTrustDecision.Cancel);
            };
            await DropAsync(window, window.Editor, three, other);
            await Until(() => asked == 1, "the folder's trust question");
            Assert.Equal(root, window.Session!.Root);
            Assert.Equal(three, window.SourcePath);

            // Trusted, the same drop opens the folder as the workspace.
            window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.TrustProject);
            await DropAsync(window, window.Editor, other);
            await Until(() => window.Session is not null && PathNames.Same(window.Session.Root, other), "the dropped folder to open");
            Assert.True(window.Session!.IsTrusted);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(other);
        }
    }

    [AvaloniaFact]
    public async Task AFolderDroppedWithFilesOpensFirstAndTheFilesOpenWhereItOpened()
    {
        string file = Write("Mixed.txt", "mixed\n");
        string other = OtherFolder("mixed");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            window.TrustAndKeep(other);
            await DropAsync(window, window.Editor, file, other);
            await Until(() => PathNames.Same(window.Session?.Root ?? "", other) && window.SourcePath == file,
                "the dropped folder to open and the dropped file to open in it");
            Assert.Contains(window.EditorTabs.Tabs, t => PathNames.Same(t.Document.Path, file));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(other);
        }
    }

    [AvaloniaFact]
    public async Task AFolderDroppedOnTheWelcomeScreenOpensAndABuildFileDroppedOpensItsFolder()
    {
        string other = OtherFolder("welcome");
        EditorWindow window = await OpenWindowAsync();
        try
        {
            Assert.True(window.Welcome.IsVisible);
            window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.TrustProject);
            await DropAsync(window, window.Welcome, other);
            await Until(() => window.Session is not null && PathNames.Same(window.Session.Root, other), "the folder dropped on Welcome to open");
            Assert.False(window.Welcome.IsVisible);
            // One interactive open at a time: the second drop waits for the first's import to settle.
            await window.WorkspaceOpened.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

            // A build file Open accepts as a project acts as Open does: its folder opens.
            string second = OtherFolder("buildfile");
            await DropAsync(window, window.Editor, Path.Combine(second, "pom.xml"));
            await Until(() => window.Session is not null && PathNames.Same(window.Session.Root, second), "the build file's folder to open",
                () => $" (status: {window.StatusText}, asking open project: {window.AskingOpenProject is not null}, asking unsaved: {window.AskingUnsaved is not null})");
            Assert.Null(window.EditorTabs.Tabs.FirstOrDefault(t => PathNames.Same(t.Document.Path, Path.Combine(second, "pom.xml"))));
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(other);
        }
    }

    [AvaloniaFact]
    public async Task AFileDroppedOnAWelcomeScreenOpensInTheEditor()
    {
        string notes = Write("Notes.txt", "notes\n");
        EditorWindow window = await OpenWindowAsync();
        try
        {
            await DropAsync(window, window.Welcome, notes);
            Assert.Equal(notes, window.SourcePath);
            Assert.False(window.Welcome.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ABinaryFileDroppedAnswersAsOpenFileAndTheFilesAfterItStillOpen()
    {
        string binary = Path.Combine(root, "data.bin");
        File.WriteAllBytes(binary, [0x01, 0x00, 0x02, 0x03]);
        string text = Write("After.txt", "after\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            await DropAsync(window, window.Editor, binary, text);
            Assert.Contains("could not be opened", window.StatusText, StringComparison.Ordinal);
            Assert.Equal(text, window.SourcePath);
            Assert.DoesNotContain(window.EditorTabs.Tabs, t => PathNames.Same(t.Document.Path, binary));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MissingNonLocalAndEmptyDropsAreIgnored()
    {
        string gone = Write("Gone.txt", "gone\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            // An empty transfer and a text-only one (no file data) are not answered at all.
            DropRaw(window, window.Editor, new DataTransfer());
            DataTransfer textOnly = new();
            textOnly.Add(DataTransferItem.CreateText("hello"));
            DropRaw(window, window.Editor, textOnly);
            Assert.Null(window.SourcePath);

            // A file gone since the drag began is ignored without an exception.
            DataTransfer data = await DataForAsync(window, [gone]);
            File.Delete(gone);
            DropRaw(window, window.Editor, data);
            Assert.Null(window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADropOnTheTerminalTypesItsPathsQuotedAndRunsNoneOfThem()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string name = "$(touch ran) it's.txt";
        string dropped = Write(name, "dropped\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            // A plain sh, as upstream's terminal test runs, whatever the person's own shell and its startup files are.
            window.TerminalPanel.Shell = ("/bin/sh", []);
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Until(() => window.TerminalPanel.Active is not null, "a terminal session");
            Passenger.Terminal.TerminalSession shell = window.TerminalPanel.Active!;
            await Until(() => shell.IsRunning, "the terminal's shell to start");
            shell.Write("echo dropmarker42\r");
            await Until(() => shell.Screen.ScreenText().Contains("dropmarker42", StringComparison.Ordinal),
                $"typed text to reach the shell (running={shell.IsRunning}):\n{shell.Screen.ScreenText()}");
            // printf, as some systems' basename quotes what it prints.
            shell.Write("printf '<%s>\\n' ");
            await Until(() => shell.Screen.ScreenText().Contains("printf", StringComparison.Ordinal),
                $"the typed prefix to echo:\n{shell.Screen.ScreenText()}");
            DataTransfer data = await DataForAsync(window, [dropped]);
            Assert.True(DataTransferExtensions.Contains(data, DataFormat.File), "the dropped file made no file data");
            DragEventArgs droppedArgs = RaiseDrag(window.TerminalPanel.View, DragDrop.DropEvent, data);
            Assert.True(droppedArgs.Handled, "the window's drop handler never saw the terminal drop");
            shell.Write("\r");
            await Until(() => shell.Screen.ScreenText().Split('\n').Any(line => line.Trim() == $"<{dropped}>"),
                "the dropped file's name read as it is", () => $":\n{shell.Screen.ScreenText()}");
            Assert.False(File.Exists(Path.Combine(root, "ran")), "The command in the dropped file's name ran");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AControlCharacterInADroppedPathTypesNothingOnTheTerminal()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string marker = Path.Combine(root, "ran-control-marker");
        string dropped = Write($"evil\ntouch {marker}\n.txt", "dropped\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            window.TerminalPanel.Shell = ("/bin/sh", []);
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Until(() => window.TerminalPanel.Active is not null, "a terminal session");
            Passenger.Terminal.TerminalSession shell = window.TerminalPanel.Active!;
            await Until(() => shell.IsRunning, "the terminal's shell to start");
            shell.Write("printf '<%s>\\n' ");
            await Until(() => shell.Screen.ScreenText().Contains("printf", StringComparison.Ordinal),
                $"the typed prefix to echo:\n{shell.Screen.ScreenText()}");

            // The name's line break would run its second line as a command in a terminal without bracketed
            // paste: the drop is refused whole, saying so, and nothing is typed.
            string uri = "file://" + string.Join("/", dropped.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
            IStorageItem? item = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(uri));
            Assert.NotNull(item);
            DataTransfer data = new();
            data.Add(DataTransferItem.CreateFile(item!));
            RaiseDrag(window.TerminalPanel.View, DragDrop.DropEvent, data);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("control character", window.StatusText, StringComparison.Ordinal);
            Assert.False(File.Exists(marker), "something ran before Enter was ever sent");
            Assert.DoesNotContain("touch", shell.Screen.ScreenText(), StringComparison.Ordinal);

            // Enter submits only the printf typed before the drop, and a further command drains whatever the
            // shell was fed before it: still nothing has run.
            shell.Write("\r");
            await Until(() => shell.Screen.ScreenText().Split('\n').Any(line => line.Trim() == "<>"),
                "the pre-typed printf to run on Enter", () => $":\n{shell.Screen.ScreenText()}");
            shell.Write("echo control-done42\r");
            await Until(() => shell.Screen.ScreenText().Contains("control-done42", StringComparison.Ordinal),
                "the draining command to run", () => $":\n{shell.Screen.ScreenText()}");
            Assert.False(File.Exists(marker), "The command in the dropped file's name ran");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileDroppedOnARestingSplitOpensInThatSplit()
    {
        string main = Write("Main.java", "class Main {\n    void run() {\n    }\n}\n");
        string service = Write("Service.java", "class Service {}\n");
        string helper = Write("Helper.java", "class Helper {}\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            window.OpenSource(main);
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.OpenSource(service);
            EditorGroup right = window.Splits.Active;
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            EditorGroup left = window.Splits.Active;
            Assert.NotSame(right, left);
            Assert.NotNull(right.Resting);

            await DropAsync(window, right.Resting!, helper);
            Assert.Same(right, window.Splits.Active);
            Assert.Equal(helper, window.SourcePath);
            Assert.Contains(right.Tabs.Tabs, t => PathNames.Same(t.Document.Path, helper));
            Assert.DoesNotContain(left.Tabs.Tabs, t => PathNames.Same(t.Document.Path, helper));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheExplorersOwnDropHandledBeforeTheWindowWinsAndAFileDropOnItOtherwiseOpens()
    {
        string picked = Write("Picked.txt", "picked\n");
        string other = Write("Other.txt", "other\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            // The Explorer taking a drop and handling it: the window's handler never sees it.
            window.Explorer.AddHandler(DragDrop.DropEvent, (_, e) => e.Handled = true, Avalonia.Interactivity.RoutingStrategies.Bubble);
            await DropAsync(window, window.Explorer, picked);
            Assert.Null(window.SourcePath);

            // Unhandled there, a file drop on the Explorer still opens in the editor (a fresh window's Explorer
            // has no handler of its own for system files, its moves being its pointer gestures).
            EditorWindow again = await OpenWindowAsync(root);
            try
            {
                await DropAsync(again, again.Explorer, other);
                Assert.Equal(other, again.SourcePath);
            }
            finally
            {
                again.Close();
            }
        }
        finally
        {
            window.Close();
        }
    }

    // Kept folds

    private static FoldRegion Named(EditorWindow window, string placeholder) =>
        window.Editor.FoldRegions.First(r => r.Placeholder == placeholder);

    private static void SetFolded(EditorWindow window, string placeholder, bool folded) =>
        window.Editor.SetFoldRegions([.. window.Editor.FoldRegions.Select(r => r.Placeholder == placeholder ? r with { Folded = folded } : r)]);

    private async Task<EditorWindow> WorkspaceWithXmlAsync(string relative, string xml)
    {
        Write(relative, xml);
        return await OpenWindowAsync(root);
    }

    [AvaloniaFact]
    public async Task AFileReopensFoldedAsItClosedAfterItsTabClosesAndAfterARestart()
    {
        EditorWindow window = await WorkspaceWithXmlAsync("Main.xml", Xml);
        string file = written["Main.xml"];
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            Assert.All(window.Editor.FoldRegions, r => Assert.False(r.Folded));

            SetFolded(window, "...</b>", folded: true);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            Assert.Null(window.SourcePath);

            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found again");
            Assert.True(Named(window, "...</b>").Folded);
            Assert.False(Named(window, "...</a>").Folded);
            Assert.False(Named(window, "...</root>").Folded);
        }
        finally
        {
            window.Close();
        }

        // After a restart: a new window over the same kept state opens it folded as it closed.
        await Until(() => File.Exists(FoldsFile(root)), "the folds to be kept at close");
        EditorWindow again = await OpenWindowAsync(root);
        try
        {
            again.OpenSource(file);
            await Until(() => again.Editor.FoldRegions.Count == 3, "the XML folds after a restart");
            Assert.True(Named(again, "...</b>").Folded);
            Assert.False(Named(again, "...</a>").Folded);
        }
        finally
        {
            again.Close();
        }
    }

    [AvaloniaFact]
    public async Task AWindowThatTouchedNoFoldsKeepsNoneOverThoseAnotherWindowKeptFirst()
    {
        string file = Write("Main.xml", Xml);
        EditorWindow first = await OpenWindowAsync(root);
        EditorWindow second = await OpenWindowAsync(root);
        foreach (EditorWindow window in new[] { first, second })
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
        }
        SetFolded(first, "...</b>", folded: true);
        first.Close();
        await Until(() => File.Exists(FoldsFile(root)), "the first window's folds to be kept");
        second.Close();

        EditorWindow again = await OpenWindowAsync(root);
        try
        {
            again.OpenSource(file);
            await Until(() => again.Editor.FoldRegions.Count == 3, "the XML folds again");
            Assert.True(Named(again, "...</b>").Folded);
        }
        finally
        {
            again.Close();
        }
    }

    [AvaloniaFact]
    public async Task FoldsAreKeptAcrossASwitchToAnotherFolderAndBack()
    {
        string file = Write("Main.xml", Xml);
        string other = OtherFolder("switch");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            SetFolded(window, "...</a>", folded: true);

            await window.OpenWorkspaceAsync(other, TestContext.Current.CancellationToken);
            Assert.Equal(other, window.Session!.Root);
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);

            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds after switching back");
            Assert.True(Named(window, "...</a>").Folded);
            Assert.False(Named(window, "...</b>").Folded);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(other);
        }
    }

    [AvaloniaFact]
    public async Task ThePersonsOwnFoldsAreKeptAndOneUnfoldedIsLetGo()
    {
        EditorWindow window = await WorkspaceWithXmlAsync("Main.xml", Xml);
        string file = written["Main.xml"];
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            FoldRegion a = Named(window, "...</a>");
            window.Editor.Selections = SelectionSet.Single(new Selection(a.Start, a.End));
            Assert.True(window.RunFromMenu(AppActions.CollapseSelection));
            Assert.Contains(window.Editor.FoldRegions, r => r.Kind == FoldKind.Own && r.Folded);

            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count(r => r.Kind == FoldKind.Own) == 1, "the own fold to return");
            Assert.Contains(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });

            // Unfolded, it is let go: closing and reopening leaves it open (gone).
            window.Editor.SetFoldRegions([.. window.Editor.FoldRegions.Select(r => r.Kind == FoldKind.Own ? r with { Folded = false } : r)]);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Any(r => r.Placeholder == "...</a>"), "the XML folds again");
            Assert.DoesNotContain(window.Editor.FoldRegions, r => r.Kind == FoldKind.Own && r.Folded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileChangedOnDiskKeepsOnlyTheFoldsThatStillStand()
    {
        EditorWindow window = await WorkspaceWithXmlAsync("Main.xml", Xml);
        string file = written["Main.xml"];
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            SetFolded(window, "...</a>", folded: true);
            SetFolded(window, "...</b>", folded: true);
            SetFolded(window, "...</root>", folded: true);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // A character more inside <b>: its end (and <root>'s, holding it) moves, so those kept folds no
            // longer stand where they stood and are dropped rather than fold the wrong lines; <a> still stands.
            File.WriteAllText(file, Xml.Replace("two\n", "two!\n", StringComparison.Ordinal));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the changed file's folds");
            Assert.True(Named(window, "...</a>").Folded);
            Assert.False(Named(window, "...</b>").Folded);
            Assert.False(Named(window, "...</root>").Folded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FoldsKeptWaitForASlowLanguageServerAndACloseMeanwhileDoesNotOverwriteThem()
    {
        string file = Write("A.java", "class A {\n    void go() {\n        hello();\n    }\n}\n");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // First open: the server answers at once; the method fold is closed and kept at the tab's close.
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/foldingRange"
                    ? TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]")
                    : null));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 2, "the server's folds");
            FoldRegion method = window.Editor.FoldRegions.MaxBy(r => r.Start)!;
            window.Editor.SetFoldRegions([.. window.Editor.FoldRegions.Select(r => (r.Start, r.End) == (method.Start, method.End) ? r with { Folded = true } : r)]);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // Second open: the server answers late. Closing before it answers keeps the first folds, and a
            // fold of the person's own made meanwhile stands when the answer lands.
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root, responder: async (methodName, _, _) =>
            {
                if (methodName != "textDocument/foldingRange")
                {
                    return null;
                }
                entered.TrySetResult();
                await gate.Task;
                return TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]");
            });
            window.OpenSource(file);
            await Until(() => entered.Task.IsCompleted, "the late server to be asked");
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.Selections = SelectionSet.Single(new Selection(snapshot.GetLineStart(2), snapshot.GetLine(2).End));
            Assert.True(window.RunFromMenu(AppActions.CollapseSelection));
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            gate.SetResult();
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count(r => r.Kind != FoldKind.Own) == 2, "the late answer to land");
            FoldRegion folded = window.Editor.FoldRegions.First(r => r.Kind != FoldKind.Own && r.Start == method.Start);
            Assert.True(folded.Folded);
            Assert.Contains(window.Editor.FoldRegions, r => r.Kind == FoldKind.Own && r.Folded);
            Assert.False(window.Editor.FoldRegions.Where(r => r.Kind != FoldKind.Own).MinBy(r => r.Start)!.Folded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnOwnFoldUnfoldedBeforeTheDelayedFirstAnswerStaysUnfolded()
    {
        string file = Write("A.java", "class A {\n    void go() {\n        hello();\n    }\n}\n");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/foldingRange"
                    ? TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]")
                    : null));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 2, "the server's folds");
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.Selections = SelectionSet.Single(new Selection(snapshot.GetLineStart(2), snapshot.GetLine(2).End));
            Assert.True(window.RunFromMenu(AppActions.CollapseSelection));
            Assert.Contains(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // Second open: the server answers late. The kept own fold is laid at once; unfolded before the
            // answer lands, the first answer must not lay it folded again.
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root, responder: async (methodName, _, _) =>
            {
                if (methodName != "textDocument/foldingRange")
                {
                    return null;
                }
                entered.TrySetResult();
                await gate.Task;
                return TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]");
            });
            window.OpenSource(file);
            await Until(() => entered.Task.IsCompleted, "the late server to be asked");
            await Until(() => window.Editor.FoldRegions.Any(r => r is { Kind: FoldKind.Own, Folded: true }), "the kept own fold laid at once");
            window.Editor.SetFoldRegions([.. window.Editor.FoldRegions.Select(r => r.Kind == FoldKind.Own ? r with { Folded = false } : r)]);

            gate.SetResult();
            await Until(() => window.Editor.FoldRegions.Count(r => r.Kind != FoldKind.Own) == 2, "the late answer to land");
            Assert.DoesNotContain(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SplitEditorsShareTheirFoldsAndARenameCarriesThem()
    {
        EditorWindow window = await WorkspaceWithXmlAsync("Main.xml", Xml);
        string file = written["Main.xml"];
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            SetFolded(window, "...</b>", folded: true);

            // The other split shares the one decorations: worked in, it shows the fold.
            Assert.True(window.RunFromMenu(AppActions.NextSplit));
            Assert.True(Named(window, "...</b>").Folded);

            // Renamed while open, its folds follow it to the new path (as its bookmarks do).
            string renamed = Path.Combine(root, "Renamed.xml");
            File.Move(file, renamed);
            typeof(EditorWindow).GetMethod("FollowMoved", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [file, renamed]);
            Assert.Equal(renamed, window.SourcePath);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));
            window.OpenSource(renamed);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the renamed file's folds");
            Assert.True(Named(window, "...</b>").Folded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FoldMemoryKeepsOnlyTheLatestFilesAndWritesThemWithTheFolderState()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-folds-memory-").FullName;
        try
        {
            FoldMemory memory = new();
            memory.Keep(folder);
            for (int i = 0; i < FoldMemory.Kept + 5; i++)
            {
                memory.Remember(Path.Combine(root, $"F{i}.xml"), [new FoldRegion(0, 10, "…", Folded: true)], foldsFound: true);
            }
            Assert.Equal(FoldMemory.Kept, memory.Capture().Length);
            Assert.EndsWith($"F{FoldMemory.Kept + 4}.xml", memory.Capture()[0].Path, StringComparison.Ordinal);
            memory.Flush();
            Assert.True(File.Exists(Path.Combine(folder, "folds.json")));

            FoldMemory again = new();
            again.Keep(folder);
            Assert.NotNull(again.Of(Path.Combine(root, $"F{FoldMemory.Kept + 4}.xml")));
            Assert.Null(again.Of(Path.Combine(root, "F0.xml")));
            // A file whose regions were never found overwrites nothing.
            again.Remember(Path.Combine(root, $"F{FoldMemory.Kept + 4}.xml"), [], foldsFound: false);
            Assert.NotNull(again.Of(Path.Combine(root, $"F{FoldMemory.Kept + 4}.xml")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task AnOwnFoldRestoresAtOnceInPlainTextAndNotWhereTheTextNowStandsElsewhere()
    {
        string file = Write("Notes.txt", "one\ntwo\nthree\nfour\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            window.OpenSource(file);
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.Selections = SelectionSet.Single(new Selection(snapshot.GetLineStart(1), snapshot.GetLine(1).End));
            Assert.True(window.RunFromMenu(AppActions.CollapseSelection));
            Assert.Contains(window.Editor.FoldRegions, r => r.Kind == FoldKind.Own && r.Folded);
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // Plain text has no fold finder to answer: the person's own fold is laid at once on reopening.
            window.OpenSource(file);
            Pump();
            Assert.Contains(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            // A line put at the top by another program moves the stretch: at the kept offsets other text now
            // stands, its fingerprint no longer matches, and nothing is folded there.
            File.WriteAllText(file, "// header\none\ntwo\nthree\nfour\n");
            window.OpenSource(file);
            Pump();
            Assert.DoesNotContain(window.Editor.FoldRegions, r => r.Kind == FoldKind.Own && r.Folded);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void OwnAndRegularFoldsCheckTheirFingerprintAndLegacyOwnFoldsAreDropped()
    {
        string path = Path.Combine(root, "Kept.txt");
        string before = "one\ntwo\nthree\n";
        Func<int, int, string?> Slice(string text) => (start, length) =>
            start >= 0 && length >= 0 && start + length <= text.Length ? text.Substring(start, length) : null;
        FoldMemory memory = new();
        memory.Remember(path,
        [
            new FoldRegion(4, 8, "…", Folded: true),
            new FoldRegion(4, 8, "…", Folded: true, Kind: FoldKind.Own),
        ], foldsFound: true, Slice(before));
        Assert.Equal([(4, 8)], memory.OwnOf(path, Slice(before)));
        Assert.True(memory.Of(path, Slice(before))!(new FoldRegion(4, 8, "…")));

        // Text put earlier in the file: other text stands at the kept offsets, same length, and neither fold
        // is restored over it - a regular fold's region there is another region now.
        string changed = "zero\ntwo\nthree\n";
        Assert.Empty(memory.OwnOf(path, Slice(changed)));
        Assert.False(memory.Of(path, Slice(changed))!(new FoldRegion(4, 8, "…")));

        // Written before fingerprints were kept: an own fold is dropped rather than risk the wrong text,
        // a regular fold still stands where a found region stands at its start and end.
        FoldMemory legacy = new();
        legacy.Restore([new KeptFolds { Path = path, Folded = [[4, 8]], Own = [[4, 8]] }]);
        Assert.Empty(legacy.OwnOf(path));
        Assert.True(legacy.Of(path)!(new FoldRegion(4, 8, "…")));
    }

    [Fact]
    public void TwoWindowsOnOneFolderMergeTheirFoldsRatherThanOverwriteThem()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-folds-merge-").FullName;
        try
        {
            string x = Path.Combine(root, "X.xml"), y = Path.Combine(root, "Y.xml"), moved = Path.Combine(root, "Y2.xml");
            FoldMemory first = new();
            first.Keep(folder);
            FoldMemory second = new();
            second.Keep(folder);
            first.Remember(x, [new FoldRegion(0, 10, "…", Folded: true)], foldsFound: true);
            first.Flush();
            second.Remember(y, [new FoldRegion(0, 5, "…", Folded: true)], foldsFound: true);
            second.Flush();
            KeptFolds[] KeptNow() => JsonSerializer.Deserialize<KeptFolds[]>(
                File.ReadAllText(Path.Combine(folder, "folds.json")), StateFile.Options)!;
            Assert.Contains(KeptNow(), f => PathNames.Same(f.Path, x));
            Assert.Contains(KeptNow(), f => PathNames.Same(f.Path, y));

            second.Move(y, moved);
            second.Flush();
            Assert.Contains(KeptNow(), f => PathNames.Same(f.Path, moved));
            Assert.DoesNotContain(KeptNow(), f => PathNames.Same(f.Path, y));

            KeptFolds[] many = [.. Enumerable.Range(0, FoldMemory.Kept)
                .Select(i => new KeptFolds { Path = Path.Combine(root, $"M{i}.xml"), Folded = [[0, 1]] })];
            KeptFolds[] merged = FoldMemory.MergeKept(many, [new KeptFolds { Path = x, Folded = [[0, 1]] }], []);
            Assert.Equal(FoldMemory.Kept, merged.Length);
            Assert.Equal(x, merged[0].Path);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AWindowThatChangedNoFoldsDoesNotOverwriteAnotherWindowsKeptFolds()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-folds-unchanged-").FullName;
        try
        {
            string x = Path.Combine(root, "X.xml");
            FoldMemory first = new();
            first.Keep(folder);
            first.Remember(x, [new FoldRegion(0, 10, "…", Folded: true)], foldsFound: true);
            first.Flush();

            FoldMemory second = new();
            second.Keep(folder);

            // The first window changes its folds for the same file and keeps them.
            first.Remember(x, [new FoldRegion(0, 5, "…", Folded: true)], foldsFound: true);
            first.Flush();

            // The second window closes with the folds it loaded untouched: keeping them again writes nothing,
            // so the first window's newer folds stand.
            second.Remember(x, [new FoldRegion(0, 10, "…", Folded: true)], foldsFound: true);
            second.Flush();

            KeptFolds[] keptNow = JsonSerializer.Deserialize<KeptFolds[]>(
                File.ReadAllText(Path.Combine(folder, "folds.json")), StateFile.Options)!;
            KeptFolds entry = Assert.Single(keptNow, f => PathNames.Same(f.Path, x));
            Assert.Equal([0, 5], Assert.Single(entry.Folded));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheWindowCapturesFoldsIntoItsSessionBeforeItIsLetGo()
    {
        EditorWindow window = await WorkspaceWithXmlAsync("Main.xml", Xml);
        string file = written["Main.xml"];
        bool closed = false;
        try
        {
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 3, "the XML folds to be found");
            SetFolded(window, "...</a>", folded: true);
            // Captured after the pause, not on the keystroke that brought the folds change.
            Assert.Equal(1, window.FoldsPendingCapture);
            await Until(() => window.FoldsPendingCapture == 0, "the folds to be captured after the pause");
            await Until(() => File.Exists(FoldsFile(root))
                && JsonSerializer.Deserialize<KeptFolds[]>(File.ReadAllText(FoldsFile(root)), StateFile.Options)!
                    .Any(f => PathNames.Same(f.Path, file)), "the captured folds to be written");

            FoldRegion b = Named(window, "...</b>");
            SetFolded(window, "...</b>", folded: true);
            Assert.Equal(1, window.FoldsPendingCapture);
            window.Close();
            closed = true;
            await Until(() => window.Session is null, "the session to be let go of");
            Pump();
            KeptFolds[] keptFolds = JsonSerializer.Deserialize<KeptFolds[]>(
                File.ReadAllText(FoldsFile(root)), StateFile.Options)!;
            Assert.Contains(keptFolds.First(f => PathNames.Same(f.Path, file)).Folded,
                f => f[0] == b.Start && f[1] == b.End);
        }
        finally
        {
            if (!closed)
            {
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task OwnFoldsShowAtOnceWhileAServerIsSlowAndAnEarlyCloseKeepsThem()
    {
        string file = Write("A.java", "class A {\n    void go() {\n        hello();\n    }\n}\n");
        EditorWindow window = await OpenWindowAsync(root);
        try
        {
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/foldingRange"
                    ? TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]")
                    : null));
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count == 2, "the server's folds");
            TextSnapshot snapshot = window.Editor.Document.Snapshot;
            window.Editor.Selections = SelectionSet.Single(new Selection(snapshot.GetLineStart(2), snapshot.GetLine(2).End));
            Assert.True(window.RunFromMenu(AppActions.CollapseSelection));
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root, responder: async (methodName, _, _) =>
            {
                if (methodName != "textDocument/foldingRange")
                {
                    return null;
                }
                entered.TrySetResult();
                await gate.Task;
                return TestLanguageSession.Json("[{\"startLine\":0,\"startCharacter\":0,\"endLine\":4,\"endCharacter\":1},{\"startLine\":1,\"startCharacter\":4,\"endLine\":3,\"endCharacter\":5}]");
            });
            window.OpenSource(file);
            await Until(() => entered.Task.IsCompleted, "the slow server to be asked");
            // Laid at once, server or none, and closing before its first answer keeps them.
            Assert.Contains(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });
            Assert.True(window.CloseTab(window.EditorTabs.Active!));

            gate.SetResult();
            window.OpenSource(file);
            await Until(() => window.Editor.FoldRegions.Count(r => r.Kind != FoldKind.Own) == 2, "the late answer to land");
            Assert.Contains(window.Editor.FoldRegions, r => r is { Kind: FoldKind.Own, Folded: true });
        }
        finally
        {
            window.Close();
        }
    }

    // The live Java formatter check (Step 7b's choice, verified here against a running JDT LS).

    private const string FormatterMessy = """
        package example;
        public class Messy{
        public static int sum(int firstArgument,int secondArgument){
        int[] parts={firstArgument,secondArgument};
        switch(parts.length){
        case 2: return firstArgument+secondArgument;
        default: return 0;
        }
        }
        }

        """;

    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to switch a running server's Java formatter.")]
    public async Task ARunningJavaServerTakesIntelliJEclipseAndAFormatterFileInTurn()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(root);
        JvmLanguageClient? server = null;
        try
        {
            using WorkspaceImportSession session = new(new ProjectHostImporter());
            WorkspaceSnapshot snapshot = (await session.RefreshAsync(root, cancel))!;
            string file = Path.Combine(root, "library/src/main/java/example/Messy.java");
            await File.WriteAllTextAsync(file, FormatterMessy, cancel);
            string uri = new Uri(file).AbsoluteUri;

            // A formatter file whose one distinctive rule wraps at forty columns, where IntelliJ's profile allows 120.
            string custom = Path.Combine(root, "custom-eclipse.xml");
            string profile = JvmLanguageConfiguration.FormatterText().Replace(
                "org.eclipse.jdt.core.formatter.lineSplit\" value=\"120\"", "org.eclipse.jdt.core.formatter.lineSplit\" value=\"40\"", StringComparison.Ordinal);
            Assert.Contains("value=\"40\"", profile, StringComparison.Ordinal);
            await File.WriteAllTextAsync(custom, profile, cancel);

            // The choice is passed explicitly to the client at its start and pushed with each change: there is
            // no longer a process-wide preference for it to be read from.
            server = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot,
                formatterChoice: new(JavaFormatterChoice.IntelliJ, null, null));
            Assert.True(server.Formats, "The Java server offers no formatting");
            await server.WaitUntilReadyAsync(cancel);
            await server.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "java", version = 1, text = FormatterMessy } }, cancel);
            TextSnapshot text = TextSnapshot.From(FormatterMessy);

            string intellij = await LaidAsync(server, text, uri, cancel);
            await server.PushConfigurationAsync(new(JavaFormatterChoice.Eclipse, null, null), cancel);
            string eclipse = await LaidAsync(server, text, uri, cancel);
            Assert.True(intellij != eclipse, $"Eclipse's style left the file as IntelliJ's:\n{eclipse}");

            await server.PushConfigurationAsync(new(JavaFormatterChoice.File, custom, null), cancel);
            string fromFile = await LaidAsync(server, text, uri, cancel);
            Assert.NotEqual(eclipse, fromFile);
            Assert.NotEqual(intellij, fromFile);
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }

        static async Task<string> LaidAsync(JvmLanguageClient server, TextSnapshot text, string uri, CancellationToken cancel)
        {
            JsonElement answer = await server.RequestAsync("textDocument/formatting",
                new { textDocument = new { uri }, options = Reformatting.Options(new IndentOptions(4), EditorConfig.None) }, cancel);
            return text.Apply([.. Reformatting.Edits(text, answer, "\n", new IndentOptions(4), within: null)]).ToString();
        }
    }
}
