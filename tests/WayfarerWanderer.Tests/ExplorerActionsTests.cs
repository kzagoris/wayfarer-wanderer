using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Explorer;
using A = WayfarerWanderer.App.Shell.AppActions;
using E = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>The Explorer's row menu, its keys, its file operations and its drags, in a window as the person has it.</summary>
[Collection(TrashCollection.Name)]
public sealed class ExplorerActionsTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-explorer-actions-");
    private readonly string trash = TestFolders.Create("wayfarer-trash-");

    public ExplorerActionsTests()
    {
        Write("pom.xml", "<project />");
        Write("app/pom.xml", "<project />");
        Write("app/src/main/java/demo/Main.java", "class Main {}");
        Write("docs/guide.md", "# guide");
        Write("README.md", "# demo");
        Trash.Folder = trash;
    }

    public void Dispose()
    {
        Trash.Folder = null;
        foreach (string folder in (string[])[root, trash])
        {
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

    [AvaloniaFact]
    public async Task FolderMenuOffersAddEditPathAndOpenIn()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ExplorerNode app = Choose(window, "app");
            IReadOnlyList<Control> menu = window.Explorer.MenuFor!(app)!;
            Assert.Equal(["Add", "Edit", "Refactor", "Find in Files…", "Copy Path", "Open In"], Headers(menu));
            Assert.Equal(["New File…", "New Folder…", "Java/Kotlin Class…", "Existing Item…", ".editorconfig File", ".gitignore File", ".gitattributes File"],
                Headers(Sub(menu, "Add")));
            Assert.Equal(["Cut", "Copy", "Paste", "Delete…", "Rename…"], Headers(Sub(menu, "Edit")));
            // Nothing was cut or copied yet, so Paste says so by being off.
            Assert.False(Item(Sub(menu, "Edit"), E.Paste).IsEnabled);
            Assert.True(Item(Sub(menu, "Edit"), E.Delete).IsEnabled);

            // The folder opened is never cut, deleted or renamed from inside itself.
            ExplorerNode top = window.Explorer.Tree.Rows[0];
            window.Explorer.RowList.SelectedItem = top;
            Assert.Equal(["Paste"], Headers(Sub(window.Explorer.MenuFor!(top)!, "Edit")));

            // A right-click (or the menu key) opens it on the row.
            Assert.True(window.Explorer.OpenMenuOn(app));
            Assert.NotNull(window.Explorer.OpenMenu);
            window.Explorer.OpenMenu!.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewFileAsksItsNameMakesItAndOpensIt()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Click(Item(Sub(window.Explorer.MenuFor!(Choose(window, "docs"))!, "Add"), A.NewFile));
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            popup.Text = "guide.md";
            await popup.SubmitAsync();
            // A name taken keeps the popup open, saying why.
            Assert.Equal("guide.md is already there", popup.Problem);
            popup.Text = "notes/today.txt";
            await popup.SubmitAsync();

            string made = Path.Combine(root, "docs", "notes", "today.txt");
            Assert.True(File.Exists(made));
            Assert.Null(window.Asking);
            Assert.Equal(made, window.SourcePath);
            Assert.Equal(made, window.Explorer.Selected?.Path);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewJavaClassIsDeclaredInItsFoldersPackage()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.Explorer.Reveal(Path.Combine(root, "app", "src", "main", "java", "demo"));
            Click(Item(Sub(window.Explorer.MenuFor!(window.Explorer.Selected!)!, "Add"), A.NewType));
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            Assert.Equal("Java Class", popup.Kind);
            popup.Text = "greet/Greeter";
            await popup.SubmitAsync();

            string made = Path.Combine(root, "app", "src", "main", "java", "demo", "greet", "Greeter.java");
            Assert.Equal("package demo.greet;\n\npublic class Greeter {\n}\n", File.ReadAllText(made).ReplaceLineEndings("\n"));
            Assert.Equal(made, window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewJavaFxViewMakesTheControllerAndItsFxmlAndOpensTheView()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.Explorer.Reveal(Path.Combine(root, "app", "src", "main", "java", "demo"));
            IReadOnlyList<Control> add = Sub(window.Explorer.MenuFor!(window.Explorer.Selected!)!, "Add");
            Assert.Equal(["New File…", "New Folder…", "Java/Kotlin Class…", "JavaFX View…", "GUI Form…", "Existing Item…", ".editorconfig File", ".gitignore File", ".gitattributes File"],
                Headers(add));
            Click(Item(add, A.NewFxmlView));
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            popup.Text = "not a name";
            await popup.SubmitAsync();
            Assert.Equal("not a name is not a view name", popup.Problem);
            // Nothing but separators would leave the view's file only its extension.
            popup.Text = "__";
            await popup.SubmitAsync();
            Assert.Equal("__ is not a view name", popup.Problem);
            // A name typed with Controller at its end names the view without it.
            popup.Text = "TempConverterController";
            await popup.SubmitAsync();

            string controller = Path.Combine(root, "app", "src", "main", "java", "demo", "TempConverterController.java");
            string view = Path.Combine(root, "app", "src", "main", "resources", "demo", "temp-converter.fxml");
            Assert.Equal("package demo;\n\nimport javafx.fxml.FXML;\n\npublic class TempConverterController {\n\n    @FXML\n    private void initialize() {\n    }\n}\n",
                File.ReadAllText(controller));
            string fxml = File.ReadAllText(view);
            Assert.Contains("fx:controller=\"demo.TempConverterController\"", fxml, StringComparison.Ordinal);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n", fxml, StringComparison.Ordinal);
            Assert.Null(window.Asking);
            Assert.Equal(view, window.SourcePath);

            // Again from the view's own folder: the same package, and a pair already there is refused whole.
            window.Explorer.Reveal(Path.GetDirectoryName(view)!);
            Click(Item(Sub(window.Explorer.MenuFor!(window.Explorer.Selected!)!, "Add"), A.NewFxmlView));
            popup = Assert.IsType<NamePopup>(window.Asking);
            popup.Text = "TempConverter";
            await popup.SubmitAsync();
            Assert.Equal("TempConverterController.java is already there", popup.Problem);
            popup.Text = "Settings";
            await popup.SubmitAsync();
            Assert.True(File.Exists(Path.Combine(root, "app", "src", "main", "java", "demo", "SettingsController.java")));
            Assert.Equal(Path.Combine(root, "app", "src", "main", "resources", "demo", "settings.fxml"), window.SourcePath);

            // Outside a package of main sources or resources it is not offered.
            Assert.DoesNotContain("JavaFX View…", Headers(Sub(window.Explorer.MenuFor!(Choose(window, "docs"))!, "Add")));
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData("TempConverter", "temp-converter")]
    [InlineData("Main", "main")]
    [InlineData("HTTPStatus", "http-status")]
    [InlineData("LoginView2", "login-view2")]
    [InlineData("user_profile", "user-profile")]
    public void AViewsFxmlFileIsItsNameInKebabCase(string name, string file) =>
        Assert.Equal(file, EditorWindow.KebabCase(name));

    [AvaloniaFact]
    public async Task RenameMovesTheFileAndTheEditorFollowsIt()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
            window.OpenSource(main);
            window.Explorer.Reveal(main);
            Click(Item(Sub(window.Explorer.MenuFor!(window.Explorer.Selected!)!, "Edit"), A.Rename));
            NamePopup popup = Assert.IsType<NamePopup>(window.Asking);
            Assert.Equal("Main.java", popup.Text);
            popup.Text = "Entry.java";
            await popup.SubmitAsync();

            string renamed = Path.Combine(Path.GetDirectoryName(main)!, "Entry.java");
            Assert.False(File.Exists(main));
            Assert.True(File.Exists(renamed));
            Assert.Equal(renamed, window.SourcePath);
            Assert.Equal("Entry.java", window.Explorer.Selected?.Name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DeleteKeyAsksThenMovesTheRowToTheTrash()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string readme = Path.Combine(root, "README.md");
            window.OpenSource(readme);
            Choose(window, "README.md");
            window.Explorer.FocusRows();
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);

            Control asked = Assert.IsAssignableFrom<Control>(window.Asking);
            Assert.True(File.Exists(readme));
            Click(asked.GetVisualDescendants().Concat(asked.GetLogicalDescendants()).OfType<Button>().First(b => Equals(b.Content, "Delete")));
            Dispatcher.UIThread.RunJobs();

            Assert.False(File.Exists(readme));
            Assert.True(File.Exists(Path.Combine(trash, "README.md")));
            Assert.DoesNotContain(window.Explorer.Tree.Rows, r => r.Name == "README.md");
            Assert.Null(window.SourcePath);
            Assert.Equal("Deleted README.md", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UndoBringsADeleteBackFromTheTrashAndRedoDeletesItAgain()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string guide = Path.Combine(root, "docs", "guide.md");
            Assert.True(await window.DeleteAsync([guide]));
            Assert.False(File.Exists(guide));

            Choose(window, "docs");
            window.Explorer.FocusRows();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            await Wait.UntilAsync(() => File.Exists(guide) && window.Explorer.Said?.StartsWith("Brought", StringComparison.Ordinal) == true, now: () => window.Explorer.Said ?? "nothing said");
            Assert.Equal($"Brought guide.md back from the {(OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash")}", window.Explorer.Said);

            window.Explorer.FocusRows();
            window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, "y");
            await Wait.UntilAsync(() => !File.Exists(guide) && window.Explorer.Said?.StartsWith("Deleted", StringComparison.Ordinal) == true, now: () => window.Explorer.Said ?? "nothing said");
            Assert.Equal("Deleted guide.md", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>On Linux what the Explorer deletes on another drive than home's goes to that drive's own Trash, where Undo and
    /// Redo find it (upstream #3120).</summary>
    [AvaloniaFact]
    public async Task OnLinuxADeleteOnAnotherDriveGoesToItsOwnTrashAndUndoAndRedoFindItThere()
    {
        OtherDrive.Needed();
        string folder = OtherDrive.Create("explorer-");
        string docs = Directory.CreateDirectory(Path.Combine(folder, "docs")).FullName;
        string guide = Path.Combine(docs, "guide.md");
        File.WriteAllText(guide, "# guide");
        File.WriteAllText(Path.Combine(folder, "keep.md"), "# keep");
        string went = Path.Combine(OtherDrive.Trash, "info");
        Trash.Folder = null;
        if (OperatingSystem.IsLinux())
        {
            FreedesktopTrash.Home = Path.Combine(trash, "Trash");
        }
        EditorWindow window = await OpenAsync(folder);
        try
        {
            Assert.True(await window.DeleteAsync([docs]));
            Assert.False(Directory.Exists(docs));
            Assert.True(Kept());

            Choose(window, "keep.md");
            window.Explorer.FocusRows();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            await Wait.UntilAsync(() => File.Exists(guide) && window.Explorer.Said?.StartsWith("Brought", StringComparison.Ordinal) == true, now: () => window.Explorer.Said ?? "nothing said");
            Assert.False(Kept());

            window.Explorer.FocusRows();
            window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, "y");
            await Wait.UntilAsync(() => !Directory.Exists(docs) && window.Explorer.Said?.StartsWith("Deleted", StringComparison.Ordinal) == true, now: () => window.Explorer.Said ?? "nothing said");
            Assert.True(Kept());
            Assert.False(Path.Exists(Path.Combine(trash, "Trash")), "A delete on another drive touched the home Trash");
        }
        finally
        {
            window.Close();
            FreedesktopTrash.Home = null;
            OtherDrive.Forget(folder);
        }

        bool Kept() => Directory.Exists(went) && Directory.EnumerateFiles(went, "*.trashinfo")
            .Any(r => File.ReadAllText(r).Contains($"\nPath={Path.GetFileName(folder)}/docs\n", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task LinuxCrossDiskDeleteUndoAndRedoStayResponsiveAndCanBeStoppedAndRetried()
    {
        OtherDrive.Needed();
        string folder = OtherDrive.Create("carry-");
        string docs = Directory.CreateDirectory(Path.Combine(folder, "docs")).FullName;
        string notes = Path.Combine(folder, "notes.txt");
        File.WriteAllText(notes, "notes");
        string guide = Path.Combine(docs, "guide.txt");
        File.WriteAllText(guide, "guide");
        Directory.CreateDirectory(OtherDrive.Trash);
        using IDisposable another = FoldersUp.HeldByAnother(OtherDrive.Trash);
        EditorWindow window = await OpenAsync(folder);
        try
        {
            Trash.Folder = null;
            FreedesktopTrash.Home = trash;
            window.OpenSource(notes);
            window.OpenSource(guide);
            const string deleting = "Moving docs to the Trash: copying it to another disk…";
            const string restoring = "Putting docs back from the Trash: copying it from another disk…";
            const string stopped = "Stopped moving docs to the Trash: it stays where it was";
            await CarryAsync(E.Delete, deleting, stop: true);
            Assert.Equal(stopped, window.Explorer.Said);
            Assert.Equal("guide", File.ReadAllText(guide));
            Assert.NotNull(window.FindOpenDocument(guide));
            Assert.Contains(window.EditorTabs.Tabs, t => t.Document.Path == guide);
            Assert.Equal(notes, window.SourcePath);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(trash, "info")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(trash, "files")));
            FocusRows();
            Assert.False(window.Actions.TryExecute(E.Undo));

            await CarryAsync(E.Delete, deleting, stop: false);
            Assert.False(Directory.Exists(docs));
            string record = Assert.Single(Directory.EnumerateFiles(Path.Combine(trash, "info")));
            Assert.Contains($"Path={docs}\n", File.ReadAllText(record), StringComparison.Ordinal);
            await CarryAsync(E.Undo, restoring, stop: true);
            Assert.Equal("Stopped putting docs back: it stays in the Trash", window.Explorer.Said);
            Assert.False(Directory.Exists(docs));
            Assert.True(File.Exists(record));
            Assert.Equal("guide", File.ReadAllText(Path.Combine(trash, "files", "docs", "guide.txt")));

            await CarryAsync(E.Undo, restoring, stop: false);
            Assert.False(File.Exists(record));
            Assert.Equal("guide", File.ReadAllText(guide));
            await CarryAsync(E.Redo, deleting, stop: true);
            Assert.Equal(stopped, window.Explorer.Said);
            Assert.Equal("guide", File.ReadAllText(guide));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(trash, "info")));
            await CarryAsync(E.Redo, deleting, stop: false);
            Assert.False(Directory.Exists(docs));
            Assert.Single(Directory.EnumerateFiles(Path.Combine(trash, "info")));
        }
        finally
        {
            MadeFolders.BeforeCarryAsync = null;
            window.Close();
            FreedesktopTrash.Home = null;
            OtherDrive.Forget(folder);
        }

        void FocusRows()
        {
            Choose(window, "notes.txt");
            window.Explorer.FocusRows();
        }

        async Task CarryAsync(string action, string stage, bool stop)
        {
            TaskCompletionSource<bool> reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.SetResult(Dispatcher.UIThread.CheckAccess());
                return release.Task.WaitAsync(cancel);
            };
            Task<bool>? deletion = null;
            try
            {
                FocusRows();
                if (action == E.Delete)
                {
                    deletion = window.DeleteAsync(stop ? [docs, notes] : [docs]);
                }
                else
                {
                    Assert.True(window.Actions.TryExecute(action));
                }
                Assert.False(await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10)));
                Assert.Equal(stage, window.StatusText);
                Assert.Null(window.FindOpenDocument(guide));
                Assert.False(window.Actions.TryExecute(E.Undo));
                Assert.False(window.Actions.TryExecute(E.Redo));
                Assert.False(await window.DeleteAsync([notes]));
                window.Editor.Focus();
                window.Editor.Selections = SelectionSet.Single(0);
                string before = window.Editor.Document.Snapshot.ToString();
                window.KeyTextInput("a");
                Assert.Equal("a" + before, window.Editor.Document.Snapshot.ToString());
                Assert.True(window.Actions.TryExecute(EditorActions.SaveSource));
                if (stop)
                {
                    Assert.True(window.Actions.TryExecute(A.Stop));
                }
            }
            finally
            {
                release.TrySetResult();
                await Wait.UntilAsync(() => window.Actions.Registry.Work.Of(MadeFolders.Carrying) is null);
            }
            if (deletion is not null)
            {
                Assert.Equal(!stop, await deletion);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingTheWorkspaceStopsACrossDiskDeleteBeforeTheNextItem(bool close)
    {
        OtherDrive.Needed();
        EditorWindow window = await OpenAsync();
        string bin = OtherDrive.Create("bin-");
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Trash.Folder = bin;
            MadeFolders.BeforeCarryAsync = cancel => release.Task.WaitAsync(cancel);
            string docs = Path.Combine(root, "docs");
            string guide = Path.Combine(docs, "guide.md");
            string readme = Path.Combine(root, "README.md");
            window.OpenSource(guide);
            Task<bool> deleting = window.DeleteAsync([docs, readme]);
            Assert.False(deleting.IsCompleted);
            if (close)
            {
                window.Close();
                await Wait.UntilAsync(() => !window.IsVisible);
            }
            else
            {
                await window.OpenWorkspaceAsync(TestFolders.Create(), TestContext.Current.CancellationToken);
            }
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Equal("# guide", File.ReadAllText(guide));
            Assert.True(File.Exists(readme));
            Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
            Assert.Null(window.Actions.Registry.Work.Of(MadeFolders.Carrying));
            Assert.DoesNotContain("docs", window.Explorer.Said ?? string.Empty, StringComparison.Ordinal);
            if (!close)
            {
                Assert.Null(window.FindOpenDocument(guide));
            }
        }
        finally
        {
            MadeFolders.BeforeCarryAsync = null;
            release.TrySetResult();
            if (window.IsVisible) window.Close();
            Trash.Folder = trash;
            TestFolders.Delete(bin);
        }
    }

    [AvaloniaFact]
    public async Task StoppedCrossDiskDeleteRestoresCleanActiveTabWithOrderPinAndCaret()
    {
        OtherDrive.Needed();
        string bin = OtherDrive.Create("carry-pin-");
        string docs = Path.Combine(root, "docs");
        string guide = Path.Combine(docs, "guide.md");
        string readme = Path.Combine(root, "README.md");
        Trash.Folder = bin;
        EditorWindow window = await OpenAsync();
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.OpenSource(readme);
            window.OpenSource(guide);
            window.EditorTabs.Pin(window.EditorTabs.Active!, true);
            window.Editor.Select(new TextRange(4, 0));
            int expectedIndex = window.EditorTabs.IndexOf(window.EditorTabs.Active!);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.TrySetResult();
                return release.Task.WaitAsync(cancel);
            };
            Task<bool> deleting = window.DeleteAsync([docs]);
            await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10));
            Assert.Null(window.FindOpenDocument(guide));
            Assert.True(window.Actions.TryExecute(A.Stop));
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Equal(guide, window.SourcePath);
            Assert.True(window.EditorTabs.IsPinned(window.EditorTabs.Active!));
            Assert.Equal(expectedIndex, window.EditorTabs.IndexOf(window.EditorTabs.Active!));
            Assert.Equal(4, window.Editor.Selections.Primary.Caret);
        }
        finally
        {
            MadeFolders.BeforeCarryAsync = null;
            release.TrySetResult();
            window.Close();
            TestFolders.Delete(bin);
        }
    }

    [AvaloniaFact]
    public async Task StoppedCrossDiskDeleteRespectsInterveningTabChangesAndManualReopen()
    {
        OtherDrive.Needed();
        string bin = OtherDrive.Create("carry-intervene-");
        string docs = Path.Combine(root, "docs");
        string guide = Path.Combine(docs, "guide.md");
        string readme = Path.Combine(root, "README.md");
        string main = Path.Combine(root, "app", "src", "main", "java", "demo", "Main.java");
        Trash.Folder = bin;
        EditorWindow window = await OpenAsync();
        try
        {
            // Opening another file during carry keeps it active and restores guide behind it.
            window.OpenSource(readme);
            window.OpenSource(guide);
            TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.TrySetResult();
                return release.Task.WaitAsync(cancel);
            };
            Task<bool> deleting = window.DeleteAsync([docs]);
            await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10));
            window.OpenSource(main);
            Assert.True(window.Actions.TryExecute(A.Stop));
            release.TrySetResult();
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Equal(main, window.SourcePath);
            Assert.Single(window.EditorTabs.Tabs, t => t.Document.Path == guide);

            // Manually reopening guide during carry does not duplicate its tab or overwrite its caret on Stop.
            window.OpenSource(guide);
            reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.TrySetResult();
                return release.Task.WaitAsync(cancel);
            };
            deleting = window.DeleteAsync([docs]);
            await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10));
            window.OpenSource(guide);
            window.Editor.Select(new TextRange(3, 0));
            Assert.True(window.Actions.TryExecute(A.Stop));
            release.TrySetResult();
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Equal(guide, window.SourcePath);
            Assert.Single(window.EditorTabs.Tabs, t => t.Document.Path == guide);
            Assert.Equal(3, window.Editor.Selections.Primary.Caret);
        }
        finally
        {
            MadeFolders.BeforeCarryAsync = null;
            window.Close();
            TestFolders.Delete(bin);
        }
    }

    [AvaloniaFact]
    public async Task StoppedCrossDiskDeleteRestoresSurvivingOtherSplitAndCollapsedSplit()
    {
        OtherDrive.Needed();
        string bin = OtherDrive.Create("carry-splits-");
        string docs = Path.Combine(root, "docs");
        string guide = Path.Combine(docs, "guide.md");
        string readme = Path.Combine(root, "README.md");
        string other = Path.Combine(docs, "other.md");
        Write("docs/other.md", "# other");
        Trash.Folder = bin;
        EditorWindow window = await OpenAsync();
        try
        {
            // The other split keeps guide.md active alongside readme.md.
            window.OpenSource(readme);
            window.OpenSource(guide);
            window.SplitGroup(window.Splits.Active, window.EditorTabs.Active!, Avalonia.Layout.Orientation.Horizontal);
            EditorGroup right = window.Splits.Active;
            window.OpenSource(readme);
            window.StepSplit(-1);
            EditorGroup left = window.Splits.Active;
            Assert.NotSame(left, right);
            window.OpenSource(guide);
            window.StepSplit(1); // right is active (readme); left is the other (readme, guide active)
            Assert.Equal(guide, left.Tabs.Active?.Path);
            TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.TrySetResult();
                return release.Task.WaitAsync(cancel);
            };
            Task<bool> deleting = window.DeleteAsync([docs]);
            await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10));
            Assert.Equal(readme, left.Tabs.Active?.Path);
            Assert.True(window.Actions.TryExecute(A.Stop));
            release.TrySetResult();
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Equal(readme, window.SourcePath);
            Assert.Equal(guide, left.Tabs.Active?.Path);
            Assert.Single(left.Tabs.Tabs, t => t.Document.Path == guide);

            // Split whose only tab is inside docs collapses during carry; stopping restores it into the active split.
            window.Unsplit(window.Splits.Active, all: true);
            window.CloseAllTabs();
            window.OpenSource(readme);
            window.OpenSource(other);
            window.SplitGroup(window.Splits.Active, window.EditorTabs.Active!, Avalonia.Layout.Orientation.Horizontal);
            window.MoveToOpposite(window.Splits.Groups[0], window.Splits.Groups[0].Tabs.Tabs.Single(t => t.Document.Path == other).Document);
            Assert.True(window.Splits.IsSplit);
            reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MadeFolders.BeforeCarryAsync = cancel =>
            {
                reached.TrySetResult();
                return release.Task.WaitAsync(cancel);
            };
            deleting = window.DeleteAsync([docs]);
            await Wait.ForTaskAsync(reached.Task, TimeSpan.FromSeconds(10));
            Assert.False(window.Splits.IsSplit);
            Assert.True(window.Actions.TryExecute(A.Stop));
            release.TrySetResult();
            Assert.False(await Wait.ForTaskAsync(deleting, TimeSpan.FromSeconds(10)));
            Assert.Single(window.EditorTabs.Tabs, t => t.Document.Path == other);
        }
        finally
        {
            MadeFolders.BeforeCarryAsync = null;
            window.Close();
            TestFolders.Delete(bin);
        }
    }

    [Fact]
    public void StoppedFolderCarryRestoresTheWholeSourceAndRemovesItsTemporaryName()
    {
        string docs = Path.Combine(root, "docs");
        string target = Path.Combine(trash, "docs");
        string[] before = Directory.GetFileSystemEntries(root).Order().ToArray();
        Assert.ThrowsAny<OperationCanceledException>(() => FolderMoves.Carry(docs, target, new CancellationToken(canceled: true)));
        Assert.Equal(before, Directory.GetFileSystemEntries(root).Order());
        Assert.Equal("# guide", File.ReadAllText(Path.Combine(docs, "guide.md")));
        Assert.False(Path.Exists(target));
    }

    [AvaloniaFact]
    public async Task APasteNeverReplacesTheFolderHoldingIt()
    {
        Write("docs/docs/inner.md", "# inner");
        EditorWindow window = await OpenAsync();
        try
        {
            string inner = Path.Combine(root, "docs", "docs");
            Assert.Empty(await window.PutAsync([inner], root, copy: false));
            Assert.True(File.Exists(Path.Combine(inner, "inner.md")));
            Assert.Equal("docs would replace the folder holding it", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CutThenPasteMovesTheFileIntoTheFolder()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ExplorerNode readme = Choose(window, "README.md");
            window.Explorer.FocusRows();
            window.KeyPress(Key.X, RawInputModifiers.Control, PhysicalKey.X, "x");
            await Settle();
            Assert.True(readme.IsCut);

            Choose(window, "docs");
            window.Explorer.FocusRows();
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
            await Settle();

            Assert.False(File.Exists(Path.Combine(root, "README.md")));
            Assert.True(File.Exists(Path.Combine(root, "docs", "README.md")));
            Assert.Equal("Moved README.md to docs", window.Explorer.Said);
            Assert.Equal(Path.Combine(root, "docs", "README.md"), window.Explorer.Selected?.Path);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DraggingARowOntoAFolderMovesItThere()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            ExplorerNode readme = Row(window, "README.md");
            ExplorerNode docs = Row(window, "docs");
            Point from = Centre(window, readme);
            Point to = Centre(window, docs);
            window.MouseMove(from, RawInputModifiers.None);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(from.X, from.Y - 4), RawInputModifiers.LeftMouseButton);
            window.MouseMove(new Point(to.X, (from.Y + to.Y) / 2), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            await Settle();

            Assert.False(File.Exists(Path.Combine(root, "README.md")));
            Assert.True(File.Exists(Path.Combine(root, "docs", "README.md")));
            Assert.Equal("Moved README.md to docs", window.Explorer.Said);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PuttingACopyLeavesTheOriginalAndAskedReplacesATakenName()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            string readme = Path.Combine(root, "README.md");
            string docs = Path.Combine(root, "docs");
            IReadOnlyList<string> put = await window.PutAsync([readme], docs, copy: true);
            Assert.Equal([Path.Combine(docs, "README.md")], put);
            Assert.True(File.Exists(readme));

            // A folder never goes inside itself.
            Assert.Empty(await window.PutAsync([docs], Path.Combine(docs), copy: false));
            Assert.Empty(await window.PutAsync([root], docs, copy: false));
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("class Scratch {}"));
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(folder ?? root, TestContext.Current.CancellationToken);
        window.ToolDock.Show(ToolWindowIds.Explorer);
        window.UpdateLayout();
        return window;
    }

    private static ExplorerNode Row(EditorWindow window, string name) => window.Explorer.Tree.Rows.Single(r => r.Name == name);

    private static ExplorerNode Choose(EditorWindow window, string name)
    {
        ExplorerNode row = Row(window, name);
        window.Explorer.RowList.SelectedItem = row;
        return row;
    }

    private static Point Centre(EditorWindow window, ExplorerNode row)
    {
        window.Explorer.RowList.ScrollIntoView(row);
        window.UpdateLayout();
        Control container = window.Explorer.RowList.ContainerFromItem(row)!;
        return container.TranslatePoint(new Point(container.Bounds.Width / 3, container.Bounds.Height / 2), window)!.Value;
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

    private static IReadOnlyList<string> Headers(IEnumerable<Control> items) => [.. items.OfType<MenuItem>().Select(i => (string)i.Header!)];

    private static IReadOnlyList<Control> Sub(IEnumerable<Control> items, string header) =>
        [.. ((IEnumerable<object>)items.OfType<MenuItem>().Single(i => (string?)i.Header == header).ItemsSource!).OfType<Control>()];

    private static MenuItem Item(IEnumerable<Control> items, string id) => items.OfType<MenuItem>().Single(i => (string?)i.Tag == id);

    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));

    private void Write(string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
