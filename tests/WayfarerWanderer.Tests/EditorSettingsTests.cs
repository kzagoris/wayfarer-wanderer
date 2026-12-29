using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

public sealed class EditorSettingsTests
{
    private sealed class HeldFonts : FontChoices
    {
        public readonly TaskCompletionSource<IReadOnlyList<string>> Scan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Waiting { get; private set; }
        public override string Carried => CodeFonts.Carried;
        public override Avalonia.Media.FontFamily Face => CodeEditor.CodeFont;
        public override Task<IReadOnlyList<string>> InstalledAsync(CancellationToken cancel = default)
        {
            Waiting = cancel;
            return Scan.Task.WaitAsync(cancel);
        }
        public override Avalonia.Media.FontFamily? Named(string name) => null;
        public override string? WhyNot(string name) => null;
        public override string Unusable(string name) => throw new InvalidOperationException();
    }

    [AvaloniaFact]
    public async Task OnlyAnAttachedFontPickerWaitsForTheSharedScan()
    {
        HeldFonts fonts = new();
        FontSetting setting = new(nameof(AppSettings.EditorFontFamily), s => s.EditorFontFamily,
            (s, name) => s with { EditorFontFamily = name }, null, fonts, new("Editor", "Font family", ""));
        FormDropDown picker = Assert.IsType<FormDropDown>(setting.Editor(new(), _ => Assert.Fail("Filling the list changed the setting.")));
        Assert.False(fonts.Waiting.CanBeCanceled);
        Avalonia.Controls.Window window = new() { Content = picker };
        window.Show();
        try
        {
            CancellationToken first = fonts.Waiting;
            Assert.True(first.CanBeCanceled);
            window.Content = null;
            Assert.True(first.IsCancellationRequested);
            Assert.False(fonts.Scan.Task.IsCompleted);
            window.Content = picker;
            Assert.NotEqual(first, fonts.Waiting);
            fonts.Scan.SetResult(["Another"]);
            await Wait.UntilAsync(() => picker.ItemCount == 2);
            Assert.Equal(0, picker.SelectedIndex);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GuidesFollowTheFileAndTheEditorSettings()
    {
        string root = TestFolders.Create("wayfarer-guides-");
        var window = EditorApplication.CreateWindow(null);
        AppSettings saved = window.SettingsKept.Value;
        window.Show();
        try
        {
            File.WriteAllText(Path.Combine(root, ".editorconfig"), "root = true\n[*.java]\nmax_line_length = 96\n[*.kt]\nmax_line_length = off\n");
            window.SettingsKept.Update(s => s with { IndentGuides = GuideStyle.Levels, ShowRuler = true, RulerColumn = 80 });
            Open("A.java", 96);
            await Wait.UntilAsync(() => window.Editor.GuideDepthAt(1, 0) is not null);
            window.SettingsKept.Update(s => s with { IndentGuides = GuideStyle.Off, ShowRuler = false });
            await Wait.UntilAsync(() => window.Editor.GuideDepthAt(1, 0) is null);
            Assert.Equal(0, Column());
            window.SettingsKept.Update(s => s with { ShowRuler = true });
            Dispatcher.UIThread.RunJobs();
            Open("B.kt", 0);
            Open("C.groovy", 80);
            Open("notes.txt", 0);
        }
        finally
        {
            window.SettingsKept.Update(_ => saved);
            window.Close();
            TestFolders.Delete(root);
        }

        void Open(string name, int expected)
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, "class A {\n    int n;\n}\n");
            window.OpenSource(path);
            Assert.Equal(expected, Column());
        }

        int Column() => (int)typeof(CodeEditor).GetProperty("RulerColumn",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window.Editor)!;
    }

    [AvaloniaFact]
    public async Task AnOpenDocumentRefusesAnEditFromAWorkerBeforeChangingItsText()
    {
        TextDocument text = new("unchanged");
        _ = new App.Shell.Workspace.OpenDocument("notes.txt", text, new FileText("unchanged", System.Text.Encoding.UTF8, false));
        TextSnapshot before = text.Snapshot;
        await Assert.ThrowsAsync<OffThreadChangeException>(() => Task.Run(() =>
            text.Edit([new TextEdit(0, 0, "unexpected")], SelectionSet.Single(0), SelectionSet.Single(0)), TestContext.Current.CancellationToken));
        Assert.Same(before, text.Snapshot);
    }

    [AvaloniaFact]
    public async Task TheEditorFollowsSettingsEditorPageAndEachFileKeepsItsOwnWrap()
    {
        string root = TestFolders.Create("wayfarer-editor-settings-");
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string notes = Path.Combine(root, "notes.md"), code = Path.Combine(root, "A.java"), pom = Path.Combine(root, "pom.xml");
            File.WriteAllText(notes, "# Notes\n");
            File.WriteAllText(code, "class A {}\n");
            File.WriteAllText(pom, "<project>\n  <modules>\n    <module>a</module>\n  </modules>\n</project>\n");

            window.SettingsKept.Update(s => s with
            {
                EditorFontSize = 17, EditorLineSpacing = 1.5, LineNumbers = Passenger.Editor.LineNumbering.Off, RainbowBraces = false, Ligatures = true,
                CloseTags = false, SoftWrapIndent = false, WheelZoom = true, FoldXmlTags = true, ParameterHints = false, TypeHints = false,
            });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(17, window.Editor.FontSize);
            Assert.Equal(1.5, window.Editor.LineSpacing);
            Assert.Equal(Passenger.Editor.LineNumbering.Off, window.Editor.LineNumbers);
            Assert.False(window.Editor.RainbowBraces);
            Assert.True(window.Editor.Ligatures);
            Assert.False(window.Editor.ClosesTags);
            Assert.False(window.Editor.WrapIndent);
            Assert.True(window.Editor.ZoomsWithWheel);
            Assert.False(window.Editor.ShowParameterHints);
            Assert.False(window.Editor.ShowTypeHints);

            // A Markdown file opens wrapped, Java does not; View, Active Editor's Soft-Wrap turns one file's alone.
            window.OpenSource(notes);
            Assert.True(window.Editor.SoftWrap);
            window.OpenSource(code);
            Assert.False(window.Editor.SoftWrap);
            Assert.True(window.Actions.TryExecute(AppActions.SoftWrap));
            Assert.True(window.Editor.SoftWrap);
            window.OpenSource(notes);
            Assert.True(window.Editor.SoftWrap);
            Assert.True(window.Actions.TryExecute(AppActions.SoftWrap));
            Assert.False(window.Editor.SoftWrap);
            window.OpenSource(code);
            Assert.True(window.Editor.SoftWrap);

            // Show Whitespaces in Settings shows it in every open file; the action turns the file shown's.
            window.SettingsKept.Update(s => s with { ShowWhitespaces = true });
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Editor.ShowWhitespaces);
            Assert.True(window.Actions.TryExecute(AppActions.ShowWhitespaces));
            Assert.False(window.Editor.ShowWhitespaces);
            window.OpenSource(notes);
            Assert.True(window.Editor.ShowWhitespaces);

            // The font size's actions change Settings' size, Reset leaving it unset.
            Assert.True(window.Actions.TryExecute(AppActions.IncreaseFontSize));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(18, window.SettingsKept.Value.EditorFontSize);
            Assert.Equal(18, window.Editor.FontSize);
            Assert.True(window.Actions.TryExecute(AppActions.ResetFontSize));
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.SettingsKept.Value.EditorFontSize);
            Assert.Equal(window.SettingsKept.Value.CodeSize(), window.Editor.FontSize);

            // XML is markup whose tags typing closes, and its tags fold as it opens while Code Folding says so.
            window.OpenSource(pom);
            Assert.Equal(MarkupKind.Xml, window.Editor.Markup);
            await Wait.UntilAsync(() => window.Editor.Decorations.FoldRegions.Count > 0);
            Assert.NotEmpty(window.Editor.Decorations.FoldRegions);
            Assert.All(window.Editor.Decorations.FoldRegions.Where(r => r.Kind == FoldKind.Tag), r => Assert.True(r.Folded));
            window.OpenSource(code);
            Assert.Equal(MarkupKind.None, window.Editor.Markup);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public void SettingsHasTheTerminalsFontAndCursorAndRefusesAShellNamingNoProgram()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            dialog.Page = SettingsDialog.ExplorerPage;
            Assert.Contains("Always select opened file", dialog.Shown);
            dialog.Query = "autoscroll";
            Dispatcher.UIThread.RunJobs();
            // The Project view's Autoscroll from Source, and the editor's middle click that autoscrolls.
            Assert.Equal([SettingsDialog.EditorPage, SettingsDialog.ExplorerPage], dialog.Pages);
            Assert.Equal(["Always select opened file"], dialog.Shown);
            dialog.Query = "";
            Dispatcher.UIThread.RunJobs();

            dialog.Page = SettingsDialog.TerminalPage;
            Assert.Equal(["Font size", "Font family", "Cursor style", "Cursor blinking", "Copy on selection", "Shell path"], dialog.Shown);
            dialog.Page = SettingsDialog.EditorPage;
            Assert.Contains("Soft-wrap these files", dialog.Shown);
            Assert.Contains("Font size", dialog.Shown);

            dialog.Query = "cursor blink";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([SettingsDialog.TerminalPage], dialog.Pages);

            dialog.Change(s => s with { TerminalShell = "\"\" -l" });
            Assert.NotNull(dialog.Refused);
            dialog.Change(s => s with { TerminalShell = null, TerminalCursorStyle = Passenger.Terminal.CursorShape.Underline, TerminalFontSize = 15 });
            Assert.Null(dialog.Refused);
            dialog.Ok();
            Assert.Equal(Passenger.Terminal.CursorShape.Underline, window.SettingsKept.Value.TerminalCursorStyle);
            Assert.Equal(15, window.SettingsKept.Value.TerminalFontSize);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void VsCodesZoomKeysChangeTheEditorsFontInTheEditor()
    {
        string root = TestFolders.Create("wayfarer-zoom-keys-");
        AppActions.Choose(KeymapPreset.VSCode, new Dictionary<string, string[]>());
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string code = Path.Combine(root, "Main.kt");
            File.WriteAllText(code, "fun main() {}\n");
            window.OpenSource(code);
            Assert.True(window.Editor.Focus());
            double size = window.SettingsKept.Value.CodeSize();
            RawInputModifiers command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

            double Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string? symbol)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Dispatcher.UIThread.RunJobs();
                return window.SettingsKept.Value.CodeSize();
            }

            // Ctrl+=, Ctrl++ (Shift with =) and the keypad's + zoom in; Ctrl+- and the keypad's - out; Ctrl+Numpad0 resets.
            Assert.Equal(size + 1, Press(Key.OemPlus, command, PhysicalKey.Equal, "="));
            Assert.Equal(size + 2, Press(Key.OemPlus, command | RawInputModifiers.Shift, PhysicalKey.Equal, "+"));
            Assert.Equal(size + 3, Press(Key.Add, command, PhysicalKey.NumPadAdd, "+"));
            Assert.Equal(size + 2, Press(Key.OemMinus, command, PhysicalKey.Minus, "-"));
            Assert.Equal(size + 1, Press(Key.Subtract, command, PhysicalKey.NumPadSubtract, "-"));
            Assert.Equal(size, Press(Key.NumPad0, command, PhysicalKey.NumPad0, "0"));
            Assert.Null(window.SettingsKept.Value.EditorFontSize);
            Assert.Equal("fun main() {}\n", window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            AppActions.Choose(KeymapPreset.VisualStudio, new Dictionary<string, string[]>());
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            TestFolders.Delete(root);
        }
    }
}
