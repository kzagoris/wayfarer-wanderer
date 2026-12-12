using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Step 7d's small shell gaps: Next and Previous Region round the window (toolbar, open tool windows,
/// editor splits, status bar) both ways with some closed, F6 and Shift+F6 in the Rider keymaps, working from the
/// terminal and keeping an open popup's keys; Open in New Window (saving first, the started process's arguments
/// stubbed, never a real window); Go to Related each way (FXML and controller, form and bound class, test and
/// subject, several partners listed); and the question where a folder opened over an open one goes, with Remember,
/// and Save All, Don't Save and Cancel for the folder left with unsaved files - File, Open's path, a dropped
/// folder included, an agent's never asked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RegionsAndRelatedTests : IDisposable
{
    private const string MainJava = "package app;\n\npublic class Main {\n    public static void main(String[] args) {\n    }\n}\n";
    private const string MainTestJava = "package app;\n\npublic class MainTest {\n}\n";
    private const string ControllerJava = "package app;\n\npublic class MainController {\n}\n";
    private const string ViewFxml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<BorderPane xmlns:fx=\"http://javafx.com/fxml/1\" fx:controller=\"app.MainController\">\n</BorderPane>\n";
    private const string BoundJava = "public class Login {\n}\n";
    private const string FormText = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<form xmlns=\"http://www.intellij.com/uidesigner/form/\" version=\"1\" bind-to-class=\"Login\">\n  <grid id=\"1\" binding=\"panel1\" layout-manager=\"GridLayoutManager\" row-count=\"1\" column-count=\"1\">\n    <children/>\n  </grid>\n</form>\n";

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-regions-").FullName);
    private readonly string state = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-regions-state-").FullName);
    private readonly string folderA;
    private readonly string folderB;

    public RegionsAndRelatedTests()
    {
        folderA = Path.Combine(root, "a");
        folderB = Path.Combine(root, "b");
        WriteIn(folderA, "pom.xml", "<project />\n");
        WriteIn(folderB, "pom.xml", "<project />\n");
    }

    public void Dispose()
    {
        foreach (string folder in new[] { folderA, folderB })
        {
            WorkspaceTrust.TakeBack(folder);
        }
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

    private string WriteIn(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string WriteMain(string folder = null!) => WriteIn(folder ?? folderA, "src/main/java/app/Main.java", MainJava);

    private async Task<EditorWindow> OpenWindowAsync(string? folder = null)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        if (folder is not null)
        {
            window.TrustAndKeep(folder);
            await window.OpenWorkspaceAsync(folder, TestContext.Current.CancellationToken);
        }
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private async Task Until(Func<bool> holds, string what)
    {
        for (int i = 0; i < 600 && !holds(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
        Assert.True(holds(), $"Timed out waiting for {what}");
    }

    private static void Pump()
    {
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    // Launch arguments and the started process's arguments.

    [Fact]
    public void LaunchTakesAFolderAFileAndACaret()
    {
        string file = WriteMain();
        LaunchArguments launch = LaunchArguments.Parse([folderA, "--file", file, "--caret", "3:5"]);
        Assert.Equal(Path.GetFullPath(folderA), launch.Folder);
        Assert.Equal(PathNames.Canonical(file), launch.File);
        Assert.Equal(new TextPosition(2, 4), launch.Caret);
        // No folder named: the file's folder is the one opened.
        Assert.Equal(Path.GetDirectoryName(PathNames.Canonical(file)), LaunchArguments.Parse(["--file", file]).Folder);
        Assert.Equal(new TextPosition(2, 0), LaunchArguments.Parse([folderA, "--file", file, "--caret", "3"]).Caret);
    }

    [Fact]
    public void LaunchRefusesAFolderAsAFileACaretAloneAndAMissingFile()
    {
        Assert.Contains("is a folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--file", folderA])).Message, StringComparison.Ordinal);
        Assert.Contains("is no file", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--file", Path.Combine(folderA, "gone.java")])).Message, StringComparison.Ordinal);
        Assert.Contains("needs --file", Assert.Throws<FormatException>(() => LaunchArguments.Parse([folderA, "--caret", "1:1"])).Message, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => LaunchArguments.Parse([folderA, "--file"]));
        Assert.Throws<FormatException>(() => LaunchArguments.Parse([folderA, "--new-window", "--file", WriteMain()]));
        Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", "--file", WriteMain()]));
        Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--headless", "--file", WriteMain()]));
    }

    [Fact]
    public void StartedProcessTakesFolderFileAndCaretAsSeparateArguments()
    {
        string file = WriteMain();
        System.Diagnostics.ProcessStartInfo start = InstalledApp.Command(folderA, file, new TextPosition(2, 4), new Dictionary<string, string>());
        Assert.Equal([folderA, "--file", file, "--caret", "3:5"], start.ArgumentList.ToArray());
        Assert.Equal([folderA], InstalledApp.Command(folderA, new Dictionary<string, string>()).ArgumentList.ToArray());
    }

    /// <summary>Next and Previous Region's keys on this platform, as AppActions binds them in every keymap (the
    /// Mac's with Control as its command's fellow, the others' with Control+Alt).</summary>
    private static (string Next, string Previous) RegionKeyTexts => OperatingSystem.IsMacOS()
        ? ("control meta BACK_QUOTE", "control meta shift BACK_QUOTE")
        : ("control alt BACK_QUOTE", "control alt shift BACK_QUOTE");

    [Fact]
    public void RegionsKeysInEveryKeymapWithThePlatformsOwnShortcut()
    {
        (string next, string previous) = RegionKeyTexts;
        foreach (KeymapPreset preset in Enum.GetValues<KeymapPreset>())
        {
            Keymap keymap = A.Keymap(preset, new Dictionary<string, string[]>());
            Assert.Equal(A.NextRegion, keymap.ActionFor(Shortcut.Parse(next)));
            Assert.Equal(A.PreviousRegion, keymap.ActionFor(Shortcut.Parse(previous)));
            Assert.Contains(Shortcut.Parse(next), keymap.ShortcutsFor(A.NextRegion));
            Assert.Contains(Shortcut.Parse(previous), keymap.ShortcutsFor(A.PreviousRegion));

            // No key is bound to two actions in any preset - in particular none of the region keys is: every
            // shortcut the keymap binds answers to exactly the action bound to it, and the two region actions
            // share no key.
            Dictionary<Shortcut, string> bound = [];
            foreach (string action in keymap.Actions)
            {
                foreach (Shortcut shortcut in keymap.ShortcutsFor(action))
                {
                    Assert.False(bound.TryGetValue(shortcut, out string? taken) && taken != action,
                        $"{preset}: a key is bound to both {taken} and {action}");
                    bound[shortcut] = action;
                }
            }
            Assert.Empty(keymap.ShortcutsFor(A.NextRegion).Intersect(keymap.ShortcutsFor(A.PreviousRegion)));
            foreach (Shortcut shortcut in keymap.ShortcutsFor(A.NextRegion))
            {
                Assert.Equal(A.NextRegion, keymap.ActionFor(shortcut));
            }
            foreach (Shortcut shortcut in keymap.ShortcutsFor(A.PreviousRegion))
            {
                Assert.Equal(A.PreviousRegion, keymap.ActionFor(shortcut));
            }
        }

        // Rider's F6 keys, where the preset has not given them another action: Visual Studio's both, VS Code's
        // Shift+F6 alone (F6 is Pause there), neither in IntelliJ IDEA's or Emacs's.
        Keymap visualStudio = A.Keymap(KeymapPreset.VisualStudio, new Dictionary<string, string[]>());
        Assert.Equal(A.NextRegion, visualStudio.ActionFor(Shortcut.Parse("F6")));
        Assert.Equal(A.PreviousRegion, visualStudio.ActionFor(Shortcut.Parse("shift F6")));

        Keymap vsCode = A.Keymap(KeymapPreset.VSCode, new Dictionary<string, string[]>());
        Assert.Equal(A.Pause, vsCode.ActionFor(Shortcut.Parse("F6")));
        Assert.Equal(A.PreviousRegion, vsCode.ActionFor(Shortcut.Parse("shift F6")));

        Keymap intelliJ = A.Keymap(KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
        Assert.NotEqual(A.NextRegion, intelliJ.ActionFor(Shortcut.Parse("F6")));
        Assert.NotEqual(A.PreviousRegion, intelliJ.ActionFor(Shortcut.Parse("shift F6")));

        Keymap emacs = A.Keymap(KeymapPreset.Emacs, new Dictionary<string, string[]>());
        Assert.NotEqual(A.NextRegion, emacs.ActionFor(Shortcut.Parse("F6")));
        Assert.NotEqual(A.PreviousRegion, emacs.ActionFor(Shortcut.Parse("shift F6")));
    }

    // Regions.

    private static string RegionOfFocus(EditorWindow window)
    {
        Visual? focused = window.FocusManager?.GetFocusedElement() as Visual;
        Assert.NotNull(focused);
        return window.Regions().First(r => r.Holder == focused || r.Holder.IsVisualAncestorOf(focused!)).Name;
    }

    [AvaloniaFact]
    public async Task RegionsGoRoundBothWaysWithSomeToolWindowsClosed()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.OpenSource(WriteMain());
            foreach (ToolWindow tool in window.ToolDock.Windows.ToList())
            {
                window.ToolDock.Hide(tool.Id);
            }
            window.ToolDock.Show(ToolWindowIds.Explorer);
            window.ToolDock.Show(ToolWindowIds.Problems);
            window.UpdateLayout();
            Pump();
            window.UpdateLayout();
            Assert.Equal(["Toolbar", "Project", "Editor", "Problems", "Status bar"],
                window.Regions().Select(r => r.Name).ToArray());

            Assert.True(window.Editor.Focus());
            List<string> forward = [];
            for (int i = 0; i < 5; i++)
            {
                Assert.Null(window.Actions.Registry.Run(A.NextRegion));
                forward.Add(RegionOfFocus(window));
            }
            Assert.Equal(["Problems", "Status bar", "Toolbar", "Project", "Editor"], forward);

            List<string> backward = [];
            for (int i = 0; i < 5; i++)
            {
                Assert.Null(window.Actions.Registry.Run(A.PreviousRegion));
                backward.Add(RegionOfFocus(window));
            }
            Assert.Equal(["Project", "Toolbar", "Status bar", "Problems", "Editor"], backward);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RegionsRestoreWhereTheKeysWereInARegion()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.OpenSource(WriteMain());
            window.UpdateLayout();
            Pump();
            Assert.True(window.ProjectWidget.Focus());
            Assert.Null(window.Actions.Registry.Run(A.NextRegion));
            Assert.Equal("Project", RegionOfFocus(window));
            Assert.Null(window.Actions.Registry.Run(A.PreviousRegion));
            Assert.Equal("Toolbar", RegionOfFocus(window));
            Assert.Same(window.ProjectWidget, window.FocusManager?.GetFocusedElement());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachEditorSplitIsARegion()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.OpenSource(WriteMain());
            OpenDocument shown = window.ShownDocument!;
            window.SplitGroup(window.Splits.Active, shown, Orientation.Horizontal);
            window.UpdateLayout();
            Pump();
            IReadOnlyList<EditorGroup> groups = window.Splits.Groups;
            Assert.Equal(2, groups.Count);
            Assert.Equal(2, window.Regions().Count(r => r.Name == "Editor"));
            Assert.Same(groups[1], window.Splits.Active);
            Assert.True(window.Editor.Focus());
            Assert.Null(window.Actions.Registry.Run(A.PreviousRegion));
            Assert.Same(groups[0], window.Splits.Active);
            Assert.Null(window.Actions.Registry.Run(A.NextRegion));
            Assert.Same(groups[1], window.Splits.Active);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RegionsWorkFromTheTerminalAndAPopupKeepsItsKeys()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.OpenSource(WriteMain());
            Assert.True(window.Actions.Registry[A.NextRegion]!.FromTerminal);
            Assert.True(window.Actions.Registry[A.PreviousRegion]!.FromTerminal);
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Until(() => window.TerminalPanel.Active is not null, "the terminal's shell");
            window.TerminalPanel.View.Focus();
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.NextRegion));
            Assert.NotSame(window.TerminalPanel.View, window.FocusManager?.GetFocusedElement());
            Assert.False(window.TerminalPanel.View.IsKeyboardFocusWithin);

            // With a popup open, its keys stay its own: F6 moves nothing.
            window.OpenFindAction();
            Pump();
            Assert.NotNull(window.SearchShown);
            object? shownFocused = window.FocusManager?.GetFocusedElement();
            window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Pump();
            Assert.NotNull(window.SearchShown);
            Assert.Same(shownFocused, window.FocusManager?.GetFocusedElement());
            Assert.Null(window.Actions.Registry.Run(A.NextRegion));
            Assert.NotNull(window.SearchShown);
        }
        finally
        {
            window.Close();
        }
    }

    // Open in New Window.

    [AvaloniaFact]
    public async Task OpenInNewWindowSavesFirstAndStartsAnotherWayfarerOnTheFolderWithTheFile()
    {
        Func<string, string?, TextPosition?, Task<string?>> was = EditorWindow.StartWindowWithFile;
        List<(string Folder, string? File, TextPosition? Caret)> started = [];
        EditorWindow.StartWindowWithFile = (folder, file, caret) =>
        {
            started.Add((folder, file, caret));
            return Task.FromResult<string?>(null);
        };
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            window.OpenSource(main);
            window.Editor.ApplyEdits([new TextEdit(0, 0, "// changed\n")]);
            window.Editor.GoTo(new TextPosition(1, 5));
            Assert.True(window.ShownDocument!.IsModified);
            Assert.Null(window.Actions.Registry.Run(A.OpenInNewWindow));
            await Until(() => started.Count == 1, "the new window started");
            Assert.Equal(PathNames.Canonical(folderA), started[0].Folder);
            Assert.Equal(main, started[0].File);
            Assert.Equal(new TextPosition(1, 5), started[0].Caret);
            Assert.StartsWith("// changed\n", File.ReadAllText(main), StringComparison.Ordinal);
            Assert.False(window.ShownDocument.IsModified);
            Assert.True(window.Session is not null && PathNames.Same(window.Session.Root, folderA));
        }
        finally
        {
            EditorWindow.StartWindowWithFile = was;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenInNewWindowRefusesWhenTheSaveFails()
    {
        Func<string, string?, TextPosition?, Task<string?>> was = EditorWindow.StartWindowWithFile;
        int starts = 0;
        EditorWindow.StartWindowWithFile = (_, _, _) =>
        {
            starts++;
            return Task.FromResult<string?>(null);
        };
        EditorWindow window = await OpenWindowAsync(folderA);
        string main = WriteMain();
        try
        {
            window.OpenSource(main);
            window.Editor.ApplyEdits([new TextEdit(0, 0, "// changed\n")]);
            File.SetAttributes(main, FileAttributes.ReadOnly);
            Assert.Null(window.Actions.Registry.Run(A.OpenInNewWindow));
            Assert.Equal(0, starts);
            Assert.Contains("was not opened in a new window", window.StatusText, StringComparison.Ordinal);
            Assert.True(window.ShownDocument!.IsModified);
        }
        finally
        {
            EditorWindow.StartWindowWithFile = was;
            File.SetAttributes(main, FileAttributes.Normal);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenInNewWindowGreysWithItsReasonAndStandsInATabsMenu()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            Assert.Equal("No file is open", window.Actions.Registry.WhyNot(A.OpenInNewWindow, window.Actions.Registry.Context()));
            string loose = WriteIn(root, "loose.txt", "text\n");
            window.OpenSource(loose);
            Assert.Equal("No folder is open", window.Actions.Registry.WhyNot(A.OpenInNewWindow, window.Actions.Registry.Context()));
        }
        finally
        {
            window.Close();
        }

        Func<string, string?, TextPosition?, Task<string?>> was = EditorWindow.StartWindowWithFile;
        List<string?> startedFiles = [];
        EditorWindow.StartWindowWithFile = (_, file, _) =>
        {
            startedFiles.Add(file);
            return Task.FromResult<string?>(null);
        };
        window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            window.OpenSource(main);
            OpenDocument document = window.ShownDocument!;
            ContextMenu menu = new();
            typeof(EditorWindow).GetMethod("FillTabMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [window.Splits.Active, new TabMenu(document, menu)]);
            MenuItem item = menu.Items.OfType<MenuItem>().First(i => (string?)i.Header == "Open in New Window");
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => startedFiles.Count == 1, "the tab's file started in a new window");
            Assert.Equal(main, startedFiles[0]);

            // A tab whose file has gone from disk greys in its menu, saying why.
            File.Delete(main);
            ContextMenu gone = new();
            typeof(EditorWindow).GetMethod("FillTabMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [window.Splits.Active, new TabMenu(document, gone)]);
            MenuItem greyed = gone.Items.OfType<MenuItem>().First(i => (string?)i.Header == "Open in New Window");
            Assert.False(greyed.IsEnabled);
        }
        finally
        {
            EditorWindow.StartWindowWithFile = was;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RegionKeysSendRealKeyEventsFromTheTerminal()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.OpenSource(WriteMain());
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Until(() => window.TerminalPanel.Active is not null, "the terminal's shell");
            window.TerminalPanel.View.Focus();
            Pump();
            string before = RegionOfFocus(window);

            (string nextText, string previousText) = RegionKeyTexts;
            Keystroke next = Keystroke.Parse(nextText);
            KeyEventArgs forward = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = next.Key, KeyModifiers = next.Modifiers,
                Source = window.TerminalPanel.View,
            };
            window.TerminalPanel.View.RaiseEvent(forward);
            Pump();
            Assert.True(forward.Handled);
            Assert.False(window.TerminalPanel.View.IsKeyboardFocusWithin);
            string middle = RegionOfFocus(window);
            Assert.NotEqual(before, middle);

            Keystroke previous = Keystroke.Parse(previousText);
            KeyEventArgs back = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = previous.Key, KeyModifiers = previous.Modifiers,
                Source = window.FocusManager?.GetFocusedElement(),
            };
            (window.FocusManager?.GetFocusedElement() as Control)?.RaiseEvent(back);
            Pump();
            Assert.True(back.Handled);
            Assert.NotEqual(middle, RegionOfFocus(window));
        }
        finally
        {
            window.Close();
        }
    }

    // Go to Related.

    [AvaloniaFact]
    public async Task GoToRelatedEachPairBothWays()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            string test = WriteIn(folderA, "src/test/java/app/MainTest.java", MainTestJava);
            string controller = WriteIn(folderA, "src/main/java/app/MainController.java", ControllerJava);
            string view = WriteIn(folderA, "src/main/resources/app/view.fxml", ViewFxml);
            string bound = WriteIn(folderA, "src/Login.java", BoundJava);
            string form = WriteIn(folderA, "src/Login.form", FormText);

            window.OpenSource(view);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", controller), "view to controller");

            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", view), "controller to view");

            window.OpenSource(form);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", bound), "form to bound class");

            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", form), "bound class to form");

            window.OpenSource(main);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", test), "subject to test");

            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => PathNames.Same(window.SourcePath ?? "", main), "test to subject");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoToRelatedListsSeveralPartners()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            string test = WriteIn(folderA, "src/test/java/app/MainTest.java", MainTestJava);
            string view = WriteIn(folderA, "src/main/resources/app/view.fxml", ViewFxml.Replace("app.MainController", "app.Main"));
            string other = WriteIn(folderA, "src/main/resources/app/other.fxml", ViewFxml.Replace("app.MainController", "app.Main"));
            window.OpenSource(main);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => window.RelatedShown is not null, "the related popup");
            Assert.Contains(test, window.RelatedShown!.Rows);
            Assert.Contains(view, window.RelatedShown!.Rows);
            Assert.Contains(other, window.RelatedShown!.Rows);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            Assert.Null(window.RelatedShown);
            Assert.True(PathNames.Same(window.SourcePath ?? "", main));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoToRelatedFindsATestByNameBesideAViewPartner()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            // A test no derived place holds: only the by-name scan over the folder finds it. A view naming
            // Main stands beside it, and must not excuse the scan.
            string test = WriteIn(folderA, "notes/MainTest.java", MainTestJava);
            string view = WriteIn(folderA, "src/main/resources/app/view.fxml", ViewFxml.Replace("app.MainController", "app.Main"));
            window.OpenSource(main);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToRelated));
            await Until(() => window.RelatedShown is not null, "the related popup");
            Assert.Contains(test, window.RelatedShown!.Rows);
            Assert.Contains(view, window.RelatedShown!.Rows);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoToTestDropsALateAnswerWhenAnotherFileIsShown()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            string main = WriteMain();
            WriteIn(folderA, "notes/MainTest.java", MainTestJava);
            string other = WriteIn(folderA, "Other.java", "class Other {}\n");
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.TestPartnerScanGate = async () =>
            {
                entered.TrySetResult();
                await gate.Task;
            };
            window.OpenSource(main);
            Pump();
            Assert.Null(window.Actions.Registry.Run(A.GoToTest));
            await Until(() => entered.Task.IsCompleted, "the by-name scan to be held");
            Assert.NotNull(window.LastGoToTest);
            window.OpenSource(other);
            gate.SetResult();
            await window.LastGoToTest!.WaitAsync(TestContext.Current.CancellationToken);
            Pump();
            Assert.True(PathNames.Same(window.SourcePath ?? "", other));
        }
        finally
        {
            window.TestPartnerScanGate = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoToRelatedGreysWhereNothingRelatedCanStand()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            Assert.Equal("No file is open", window.Actions.Registry.WhyNot(A.GoToRelated, window.Actions.Registry.Context()));
            string notes = WriteIn(folderA, "notes.txt", "text\n");
            window.OpenSource(notes);
            Assert.Contains("Go to Related works on", window.Actions.Registry.WhyNot(A.GoToRelated, window.Actions.Registry.Context()));
            string bare = WriteIn(folderA, "src/main/resources/app/bare.fxml", "<BorderPane>\n</BorderPane>\n");
            window.OpenSource(bare);
            Pump();
            Assert.Equal("This view names no fx:controller", window.Actions.Registry.WhyNot(A.GoToRelated, window.Actions.Registry.Context()));
            string plainForm = WriteIn(folderA, "src/Plain.form", "<form>\n</form>\n");
            window.OpenSource(plainForm);
            Pump();
            Assert.Equal("This form names no bound class", window.Actions.Registry.WhyNot(A.GoToRelated, window.Actions.Registry.Context()));
        }
        finally
        {
            window.Close();
        }
    }

    // The open question and the unsaved question.

    private void ModifyShown(EditorWindow window)
    {
        window.Editor.ApplyEdits([new TextEdit(0, 0, "// changed\n")]);
        Assert.True(window.ShownDocument!.IsModified);
    }

    [AvaloniaFact]
    public async Task OpenProjectQuestionThisWindowNewWindowCancelAndRemember()
    {
        Func<string, string?, TextPosition?, Task<string?>> was = EditorWindow.StartWindowWithFile;
        List<string> started = [];
        EditorWindow.StartWindowWithFile = (folder, _, _) =>
        {
            started.Add(folder);
            return Task.FromResult<string?>(null);
        };
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.TrustAndKeep(folderB);
            string main = WriteMain();
            window.OpenSource(main);

            // Cancel: nothing changes.
            window.OpenProjectPromptRunner = _ => Task.FromResult<OpenProjectWhere?>(null);
            Assert.False(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.True(PathNames.Same(window.Session!.Root, folderA));
            Assert.Empty(started);

            // New Window with Don't ask again kept: a new Wayfarer on B, this window untouched, the setting kept.
            window.OpenProjectPromptRunner = dialog =>
            {
                dialog.RememberChoice.IsChecked = true;
                return Task.FromResult<OpenProjectWhere?>(OpenProjectWhere.NewWindow);
            };
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.Equal([PathNames.Canonical(folderB)], started);
            Assert.True(PathNames.Same(window.Session!.Root, folderA));
            Assert.Equal(OpenProjectIn.NewWindow, window.SettingsKept.Value.OpenProjectIn);

            // The setting kept, the question is not asked again.
            window.OpenProjectPromptRunner = _ => throw new InvalidOperationException("asked again");
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.Equal(2, started.Count);

            // This Window, asked again after the setting is reset to Ask.
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.Ask });
            window.OpenProjectPromptRunner = _ => Task.FromResult<OpenProjectWhere?>(OpenProjectWhere.ThisWindow);
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.True(PathNames.Same(window.Session!.Root, folderB));
            Assert.Equal(2, started.Count);
        }
        finally
        {
            EditorWindow.StartWindowWithFile = was;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenProjectQuestionSkippedWithNothingOpenAndForTheSameFolder()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.OpenProjectPromptRunner = _ => throw new InvalidOperationException("asked with nothing open");
            window.TrustAndKeep(folderA);
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderA, TestContext.Current.CancellationToken));
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderA, TestContext.Current.CancellationToken));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnsavedSaveAllSavesAndOpens()
    {
        await UnsavedChoiceAsync(UnsavedChoice.SaveAll, saved: true, opens: true);
    }

    [AvaloniaFact]
    public async Task UnsavedDontSaveOpensAndLeavesTheFile()
    {
        await UnsavedChoiceAsync(UnsavedChoice.DontSave, saved: false, opens: true);
    }

    [AvaloniaFact]
    public async Task UnsavedCancelLeavesEverythingUntouched()
    {
        await UnsavedChoiceAsync(UnsavedChoice.Cancel, saved: false, opens: false);
    }

    private async Task UnsavedChoiceAsync(UnsavedChoice choice, bool saved, bool opens)
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            string main = WriteMain();
            window.OpenSource(main);
            ModifyShown(window);
            UnsavedChangesDialog? asked = null;
            window.UnsavedChangesPromptRunner = dialog =>
            {
                asked = dialog;
                return Task.FromResult(choice);
            };
            bool opened = await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken);
            Assert.Equal(opens, opened);
            Assert.NotNull(asked);
            Assert.Contains("Main.java", asked!.Question, StringComparison.Ordinal);
            Assert.Equal(saved, File.ReadAllText(main).StartsWith("// changed\n", StringComparison.Ordinal));
            Assert.True(PathNames.Same(window.Session!.Root, opens ? folderB : folderA));
            if (!opens)
            {
                Assert.True(window.ShownDocument!.IsModified);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnsavedFailedSaveCancelsTheOpeningAndSaysWhy()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        string main = WriteMain();
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            window.OpenSource(main);
            ModifyShown(window);
            File.SetAttributes(main, FileAttributes.ReadOnly);
            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.SaveAll);
            Assert.False(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.True(PathNames.Same(window.Session!.Root, folderA));
            Assert.Contains("could not be saved", window.StatusText, StringComparison.Ordinal);
            Assert.Contains("was not opened", window.StatusText, StringComparison.Ordinal);
            Assert.True(window.ShownDocument!.IsModified);
        }
        finally
        {
            File.SetAttributes(main, FileAttributes.Normal);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UnsavedIsAskedAsFilesStandAfterTheTrustQuestion()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            string main = WriteMain();
            window.OpenSource(main);
            Assert.False(window.ShownDocument!.IsModified);
            // The file is changed while the trust question stands (B is not trusted, so it is asked).
            window.TrustPromptRunner = _ =>
            {
                ModifyShown(window);
                return Task.FromResult(ProjectTrustDecision.TrustProject);
            };
            UnsavedChangesDialog? asked = null;
            window.UnsavedChangesPromptRunner = dialog =>
            {
                asked = dialog;
                return Task.FromResult(UnsavedChoice.DontSave);
            };
            Assert.True(await window.OpenWorkspaceInteractiveAsync(folderB, TestContext.Current.CancellationToken));
            Assert.NotNull(asked);
            Assert.Contains("Main.java", asked!.Question, StringComparison.Ordinal);
            Assert.True(PathNames.Same(window.Session!.Root, folderB));
            Assert.False(File.ReadAllText(main).StartsWith("// changed\n", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DroppedFolderAsksAboutUnsavedFiles()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.SettingsKept.Update(s => s with { OpenProjectIn = OpenProjectIn.CurrentWindow });
            window.TrustAndKeep(folderB);
            window.OpenSource(WriteMain());
            ModifyShown(window);
            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
            DataTransfer data = new();
            IStorageItem? dropped = await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(folderB));
            Assert.NotNull(dropped);
            data.Add(DataTransferItem.CreateFile(dropped!));
            window.UpdateLayout();
            Pump();
            window.RaiseEvent(new DragEventArgs(DragDrop.DragOverEvent, data, window.Editor, new Point(1, 1), KeyModifiers.None));
            window.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, window.Editor, new Point(1, 1), KeyModifiers.None));
            await Until(() => PathNames.Same(window.Session?.Root ?? "", folderB), "the dropped folder opened");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnAgentsOpenIsNeverAskedAndRefusesOverUnsavedFiles()
    {
        EditorWindow window = await OpenWindowAsync(folderA);
        try
        {
            window.TrustAndKeep(folderB);
            window.OpenSource(WriteMain());
            AgentConnection agent = new(CancellationToken.None, attached: false);
            window.OpenProjectPromptRunner = _ => throw new InvalidOperationException("asked the agent");
            window.UnsavedChangesPromptRunner = _ => throw new InvalidOperationException("asked the agent");
            ModifyShown(window);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => window.OpenForAgentAsync(folderB, agent, TestContext.Current.CancellationToken));
            // Saved, the agent's open goes through with neither question asked.
            Assert.Null(window.Actions.Registry.Run(A.SaveAll));
            Assert.True(window.ShownDocument!.IsModified == false);
            await window.OpenForAgentAsync(folderB, agent, TestContext.Current.CancellationToken);
            Assert.True(PathNames.Same(window.Session!.Root, folderB));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenProjectInHasItsRowOnTheSystemSettingsPage()
    {
        EditorWindow window = await OpenWindowAsync();
        try
        {
            SettingsDialog dialog = new(window.SettingsKept.Value, window.Actions.Registry, (_, _) => { });
            dialog.Page = SettingsDialog.SystemPage;
            Assert.Contains("Open project in", dialog.Shown);
            Assert.Equal(OpenProjectIn.Ask, new AppSettings().OpenProjectIn);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheTwoDialogsRender(
    )
    {
        string? output = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT");
        if (output is null)
        {
            return;
        }
        Directory.CreateDirectory(output);
        OpenProjectDialog open = new(Path.Combine(root, "some-project"));
        open.Show();
        open.UpdateLayout();
        Pump();
        using (var frame = open.CaptureRenderedFrame())
        {
            Assert.NotNull(frame);
            frame!.Save(Path.Combine(output, "wayfarer-open-project-dialog.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        open.Close();
        UnsavedChangesDialog unsaved = new(["Main.java", "Login.java"], "other-project");
        unsaved.Show();
        unsaved.UpdateLayout();
        Pump();
        using (var frame = unsaved.CaptureRenderedFrame())
        {
            Assert.NotNull(frame);
            frame!.Save(Path.Combine(output, "wayfarer-unsaved-changes-dialog.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        unsaved.Close();
    }
}
