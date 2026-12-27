using System.Diagnostics;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>An IntelliJ GUI form's tab (Step 3 of the Swing form designer): <c>Code | Split | Design</c> on the surface the
/// FXML designer shares, Design at first with a read-only Component Tree, the form previewer's frame drawn again as typing
/// pauses, a click on the frame going to the component's element and the caret's component outlined, in Split and in
/// Design; no previewer in a folder not trusted, a notice in a Maven or Gradle project, and the previewer started again
/// after a build. The previewer here is a stub that answers with frames of its own (<see cref="StubTransport"/>); the real
/// one's wire is <see cref="FormPreviewWireTests"/>'.</summary>
public sealed class FormPreviewPaneTests : IDisposable
{
    private const string Form = FormDocumentModelTests.Main;

    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.Button?>
        <Button xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1" text="FXML"/>

        """;

    private readonly string root = TestFolders.Create("wayfarer-form-");
    private readonly string form;
    private readonly string bound;
    private readonly string view;
    private StubTransport stub = new();
    private string? trusted;
    private int connects;

    public FormPreviewPaneTests()
    {
        form = Write(Path.Combine("src", "Main.form"), Form);
        bound = Write(Path.Combine("src", "Main.java"), "public class Main {\n    private JPanel panel1;\n}\n");
        view = Write(Path.Combine("src", "view.fxml"), View);
    }

    public void Dispose()
    {
        if (trusted is not null)
        {
            WorkspaceTrust.TakeBack(trusted);
        }
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public async Task AFormOpensInDesignAndSwitchesModesKeepingItsEditsAndTheKeys()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.True(window.FormModes.IsVisible);
            Assert.False(window.FxmlModes.IsVisible);
            Assert.Equal(FormViewMode.Design, window.FormMode);
            Assert.Equal(FormViewMode.Design, window.FormModes.Choice);
            Assert.True(window.FormDesignShown);
            Assert.True(window.FormPreview.IsVisible);
            Assert.True(window.FormPreview.Designing);
            Assert.True(window.FormPreview.Bounds.Width > 0);
            Assert.True(window.FormDesigner.Right.Bounds.Width > 0);
            Assert.Equal(0, window.Editor.Bounds.Width);
            Assert.Null(window.FormPreview.Notice);
            Assert.Equal(1, connects);
            Assert.Equal(Form, stub.Requests[^1].Xaml);
            Assert.Equal(form, stub.Requests[^1].Path);
            Assert.True(window.FormPreviewModel.Frames >= 1);
            Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results", "JButton runMe"], window.FormDesigner.Tree.Rows.Select(r => r.Node.Label));
            Assert.Equal("3 components", Text(window.FormDesigner.Tree));

            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<!-- unsaved -->\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            string edited = text.Snapshot.ToString();

            Press(window.FormModes[FormViewMode.Code]);
            Settle(window);
            Assert.False(window.FormPreview.IsVisible);
            Assert.False(window.FormDesignShown);
            Assert.True(window.Editor.Bounds.Width > 0);
            Assert.True(window.Editor.Focus());
            Assert.Same(text, window.Editor.Document);
            Assert.Equal(edited, text.Snapshot.ToString());
            Assert.True(text.IsModified);

            Press(window.FormModes[FormViewMode.Split]);
            Settle(window);
            Assert.True(window.FormPreview.IsVisible);
            Assert.False(window.FormPreview.Designing);
            Assert.True(window.Editor.Bounds.Width > 0);
            Assert.True(window.Editor.IsFocused);
            Assert.Equal(edited, stub.Requests[^1].Xaml);
            // The previewer is kept while hidden, so Split draws at once in the same process.
            Assert.Equal(1, connects);

            Press(window.FormModes[FormViewMode.Design]);
            Settle(window);
            Assert.True(window.FormDesignShown);
            Assert.True(window.FormDesigner.Tree.List.IsKeyboardFocusWithin);
            Assert.Equal(edited, text.Snapshot.ToString());

            // Another .java and a .fxml tab show their own tools; back on the form, its designer shows as it was.
            window.OpenSource(bound);
            Settle(window);
            Assert.False(window.FormModes.IsVisible);
            Assert.False(window.FormPreview.IsVisible);
            Assert.False(window.FormDesignShown);
            Assert.True(window.Editor.Bounds.Width > 0);
            window.OpenSource(view);
            Settle(window);
            Assert.True(window.FxmlModes.IsVisible);
            Assert.False(window.FormModes.IsVisible);
            Assert.False(window.FormDesignShown);
            Assert.True(window.FormPreviews.IsRunning);
            window.OpenSource(form);
            Settle(window);
            Assert.True(window.FormDesignShown);
            Assert.Same(text, window.Editor.Document);
            Assert.Equal(edited, text.Snapshot.ToString());
            Assert.Equal(1, connects);
            Assert.True(window.FormPreview.Bounds.Width > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClickingAComponentInSplitTakesTheCaretToItsElementAndTheCaretOutlinesIt()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            window.ChooseFormMode(FormViewMode.Split);
            Settle(window);
            DesignerPreviewPane pane = window.FormPreview;
            (int line, int column) = Where(Form, "<component id=\"d3e4f\"");
            Assert.True(pane.ClickAt(new Point(20, 60)));
            Settle(window);
            Assert.Equal(new TextPosition(line - 1, column - 1), window.Editor.CaretPosition);
            Assert.True(window.Editor.IsFocused);
            Assert.Equal("JButton runMe", pane.Outlined?.Label);
            Assert.Equal($"JButton runMe · L{line}", pane.OutlineLabel);
            Assert.Contains(("text", "Run Me"), pane.PropertiesShown);
            Assert.Contains(("field name", "runMe"), pane.PropertiesShown);
            Assert.Contains(("row", "1"), pane.PropertiesShown);

            window.Editor.GoTo(Position(window.Editor.Document, "hsize-policy=\"6\""));
            Settle(window);
            Assert.Equal("JTextField results", pane.Outlined?.Label);
            window.Editor.GoTo(Position(window.Editor.Document, "<margin"));
            Settle(window);
            Assert.Equal("JPanel panel1", pane.Outlined?.Label);
            window.Editor.GoTo(new TextPosition(0, 0));
            Settle(window);
            Assert.Null(pane.Outlined);
            Assert.False(pane.ClickAt(new Point(500, 500)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheReadOnlyTreeTheCanvasAndTheCaretFollowOneAnotherInDesign()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            DesignerPreviewPane canvas = window.FormPreview;
            Assert.Same(canvas, designer.Canvas);
            Assert.Equal("Form (Main)", designer.Tree.Selected?.Label);
            Assert.Contains(("bind to class", "Main"), designer.PropertiesShown);

            // A click on the canvas chooses the component in the tree, outlines it and lists its properties.
            Assert.True(canvas.ClickAt(new Point(20, 60)));
            Settle(window);
            Assert.Equal("JButton runMe", designer.Tree.Selected?.Label);
            Assert.Equal("JButton runMe", canvas.Outlined?.Label);
            Assert.Contains(("text", "Run Me"), designer.PropertiesShown);
            Assert.True(designer.Tree.List.IsKeyboardFocusWithin);

            // A row chosen in the tree takes the caret to its element, and the canvas outlines it.
            FormTreeRow results = designer.Tree.Rows.First(r => r.Node.Binding == "results");
            designer.Tree.List.SelectedItem = results;
            Settle(window);
            (int line, int column) = Where(Form, "<component id=\"a1b2c\"");
            Assert.Equal(new TextPosition(line - 1, column - 1), window.Editor.CaretPosition);
            Assert.Equal("JTextField results", canvas.Outlined?.Label);
            Assert.Contains(("field name", "results"), designer.PropertiesShown);
            Assert.Contains(("preferred size", "150 × -1"), designer.PropertiesShown);

            // The caret moved anywhere chooses its node.
            window.Editor.GoTo(Position(window.Editor.Document, "<margin"));
            Settle(window);
            Assert.Equal("JPanel panel1", designer.Tree.Selected?.Label);
            Assert.Equal("JPanel panel1", canvas.Outlined?.Label);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypingRedrawsOncePausedMovingTheTreeAndBoxesWithTheText()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            TextDocument text = window.Editor.Document;
            await FxmlPreviewPaneTests.DrawnToFitAsync(window, window.FormPreviewModel);
            int asked = stub.Requests.Count;
            int frames = window.FormPreviewModel.Frames;
            // The pause is held open, as on a busy machine settling may take longer than it.
            using (window.FormPreviewModel.Typing.HoldOpen())
            {
                text.Edit([new TextEdit(0, 0, "\n\n")], SelectionSet.Single(0), SelectionSet.Single(2));
                Settle(window);
                // Not drawn again until typing pauses, but the tree reads the text at once.
                Assert.Equal(asked, stub.Requests.Count);
                Assert.Equal(4, window.FormDesigner.Tree.Rows.Count);
            }
            await PauseAsync(window, () => stub.Requests.Count > asked);
            Assert.Equal(text.Snapshot.ToString(), stub.Requests[^1].Xaml);
            Assert.True(window.FormPreviewModel.Frames > frames);
            (int line, _) = Where(text.Snapshot.ToString(), "<component id=\"d3e4f\"");
            Assert.Contains(window.FormPreviewModel.Elements, e => e.Label == "JButton runMe" && e.Box.Line == line);

            // A component typed in shows in the tree at once.
            int at = text.Snapshot.ToString().IndexOf("    </children>", StringComparison.Ordinal);
            text.Edit([new TextEdit(at, 0, "      <component id=\"0f0f0\" class=\"javax.swing.JLabel\" binding=\"status\"/>\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            Settle(window);
            Assert.Equal("JLabel status", window.FormDesigner.Tree.Rows[^1].Node.Label);

            // An error while typing lies over the last frame, which stays.
            stub.Broken = true;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<compo")], SelectionSet.Single(0), SelectionSet.Single(0));
            await PauseAsync(window, () => window.FormPreview.ErrorShown is not null);
            Assert.StartsWith("Line 3, column 6: ", window.FormPreview.ErrorShown, StringComparison.Ordinal);
            Assert.NotNull(window.FormPreviewModel.Frame);

            // The design size is sent with the next drawing at once.
            stub.Broken = false;
            window.FormPreview.DesignSizes.SelectedItem = DesignSize.Offered[1];
            Settle(window);
            Assert.Equal(380, stub.Requests[^1].Width);
            Assert.Equal(260, stub.Requests[^1].Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARestrictedFolderNeverStartsThePreviewer()
    {
        EditorWindow window = await OpenAsync(trust: false);
        try
        {
            Assert.False(window.Session!.IsTrusted);
            Assert.True(window.FormDesignShown);
            Assert.Equal(EditorWindow.FormPreviewRestricted, window.FormPreview.EmptyShown);
            // The tree reads the text all the same: it runs nothing.
            Assert.Equal(4, window.FormDesigner.Tree.Rows.Count);
            window.ChooseFormMode(FormViewMode.Split);
            Settle(window);
            Assert.Equal(EditorWindow.FormPreviewRestricted, window.FormPreview.EmptyShown);
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(0, 0, " ")], SelectionSet.Single(0), SelectionSet.Single(1));
            await Wait.ForAsync(DesignerPreviewModel.TypingPause * 2, "a drawing wrongly asked for would be under way");
            Settle(window);
            window.PreviewsFollowBuild(true);
            Settle(window);
            Assert.Equal(0, connects);
            Assert.Equal(0, window.FormPreviews.Started);
            Assert.False(window.FormPreviews.IsRunning);
            Assert.Null(window.FormPreviewModel.Frame);
            Assert.DoesNotContain("Passenger", window.FormPreview.EmptyShown, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("pom.xml", "Maven")]
    [InlineData("build.gradle.kts", "Gradle")]
    public async Task AMavenOrGradleProjectsFormDrawsWithANoticeThatItsBuildDoesNotCompileIt(string buildFile, string build)
    {
        Write(buildFile, buildFile == "pom.xml" ? "<project />" : "plugins { java }\n");
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.StartsWith($"{build} builds do not compile IntelliJ GUI Designer forms", window.FormPreview.Notice, StringComparison.Ordinal);
            Assert.Contains("IntelliJ projects (.iml) compile them", window.FormPreview.Notice, StringComparison.Ordinal);
            Assert.DoesNotContain("Passenger", window.FormPreview.Notice, StringComparison.Ordinal);
            Assert.True(window.FormPreviewModel.Frames >= 1);
            Assert.NotNull(window.FormPreviewModel.Frame);
            window.ChooseFormMode(FormViewMode.Split);
            Settle(window);
            Assert.NotNull(window.FormPreview.Notice);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePreviewerStartsAgainAfterABuildAndWithTheLastFormClosed()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            StubTransport first = stub;
            Assert.Equal(1, window.FormPreviews.Started);
            int frames = window.FormPreviewModel.Frames;
            window.PreviewsFollowBuild(true);
            Settle(window);
            Assert.True(first.Disposed);
            Assert.Equal(2, connects);
            Assert.Equal(2, window.FormPreviews.Started);
            Assert.True(window.FormPreviewModel.Frames > frames);
            Assert.True(window.FormPreviews.IsRunning);

            // A failed build starts it again too: the classes on disk may still have changed.
            window.PreviewsFollowBuild(false);
            Settle(window);
            Assert.Equal(3, connects);

            window.OpenSource(bound);
            Settle(window);
            Assert.True(window.FormPreviews.IsRunning);
            Assert.True(window.CloseTab(window.EditorTabs.Tabs.First(t => PathNames.Same(t.Document.Path, form)).Document));
            Settle(window);
            Assert.False(window.FormPreviews.IsRunning);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheHostWatchesForAHangAndStartsAnotherPreviewerAfterARestart()
    {
        List<StubTransport> started = [];
        using PreviewHost<FormPreviewRequest> host = new(Previewer.Form, "The preview stopped answering")
        {
            Connect = _ =>
            {
                StubTransport made = new() { Holding = true };
                started.Add(made);
                return (made, null);
            },
        };
        PreviewTarget target = new(form, root, null);
        FormPreviewRequest request = new() { Sequence = 1, Path = form, Xaml = Form };
        Assert.Null(host.Send(target, request));
        Assert.True(host.IsWaiting);
        started[0].Answer(1);
        Dispatcher.UIThread.RunJobs();
        Assert.False(host.IsWaiting);
        host.Restart();
        Assert.True(started[0].Disposed);
        Assert.Null(host.Send(target, request with { Sequence = 2 }));
        Assert.Equal(2, host.Started);
    }

    [AvaloniaFact]
    public async Task RevokingTrustStopsThePreviewerEvenWhenHiddenAndDropsHeldReplies()
    {
        stub.Holding = true;
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.True(window.FormPreviews.IsRunning);
            int heldSeq = stub.Requests[^1].Sequence;

            // Revoking trust while a reply is in flight stops the previewer and forgets the pending request.
            WorkspaceTrust.TakeBack(trusted!);
            trusted = null;
            Settle(window);
            Assert.False(window.FormPreviews.IsRunning);
            Assert.True(stub.Disposed);
            Assert.Equal(EditorWindow.FormPreviewRestricted, window.FormPreview.EmptyShown);

            // Even if a delayed reply arrives for that older sequence, it cannot overwrite the restriction banner.
            window.FormPreviewModel.Receive(new PreviewReply { Kind = PreviewKinds.Frame, Sequence = heldSeq, Scale = 1, Png = [1, 2, 3] });
            Settle(window);
            Assert.Null(window.FormPreviewModel.Frame);
            Assert.Equal(EditorWindow.FormPreviewRestricted, window.FormPreview.EmptyShown);

            // Trust again, switch to a .java tab so the form is hidden, then revoke trust: the hidden previewer must still stop.
            stub.Holding = false;
            trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
            WorkspaceTrust.Trust(root);
            Settle(window);
            Assert.True(window.FormPreviews.IsRunning);
            window.OpenSource(bound);
            Settle(window);
            Assert.False(window.FormPreview.IsVisible);
            Assert.True(window.FormPreviews.IsRunning);

            WorkspaceTrust.TakeBack(trusted);
            trusted = null;
            Settle(window);
            Assert.False(window.FormPreviews.IsRunning);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NotesShowInDesignModeAndModuleResolutionPrefersSourceRoots()
    {
        stub.Notes = [new PreviewNote("lab.RoundButton is not on the module's classpath", 19)];
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.True(window.FormDesignShown);
            Assert.Contains("lab.RoundButton", window.FormPreview.NotesShown, StringComparison.Ordinal);

            // Module resolution prefers declared SourceRoots even when .iml files live in a separate modules/ folder.
            string modulesDir = Path.Combine(root, "modules");
            string uiSrc = Path.Combine(root, "src", "ui");
            string coreSrc = Path.Combine(root, "src", "core");
            JvmToolchain tc = new(null, 17, null);
            JvmModule core = new("core", "core", modulesDir, tc, tc, tc, [], []) { Key = TestKeys.Module("core"), SourceSets = [HandModels.MainSet("core", [new JvmSourceRoot(coreSrc, JvmSourceKind.MainJava)])] };
            JvmModule ui = new("ui", "ui", modulesDir, tc, tc, tc, [], []) { Key = TestKeys.Module("ui"), SourceSets = [HandModels.MainSet("ui", [new JvmSourceRoot(uiSrc, JvmSourceKind.MainJava)])] };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Idea, Path.Combine(modulesDir, "ui.iml"), tc, [core, ui]);
            Assert.Equal("ui", EditorWindow.FormModuleOf(snapshot, Path.Combine(uiSrc, "Main.form"))?.Id);

            // DesignerViewState normalizes trailing directory separators.
            var state = new WayfarerWanderer.App.Shell.State.DesignerViewState().Chosen(root + Path.DirectorySeparatorChar, "Split");
            Assert.Equal("Split", state.ModeOf(root));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The window on the folder, opened untrusted (no build is read), then trusted where asked: the preview's
    /// gate sees a trusted folder whose project is not read, which the stub previewer draws for all the same.</summary>
    private async Task<EditorWindow> OpenAsync(bool trust)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 700;
        window.FormPreviews.Connect = _ =>
        {
            connects++;
            if (stub.Disposed)
            {
                stub = new StubTransport();
            }
            return (stub, null);
        };
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        if (trust)
        {
            trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
            WorkspaceTrust.Trust(root);
        }
        // The trust given is taken up (and its drawing done) before the form shows, so the counts start from it.
        Settle(window);
        window.OpenSource(form);
        Settle(window);
        return window;
    }

    private static void Press(Avalonia.Controls.Primitives.ToggleButton toggle) =>
        toggle.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    private static void Settle(EditorWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits out typing's pause, and a little more, until <paramref name="done"/>.</summary>
    private static async Task PauseAsync(EditorWindow window, Func<bool> done)
    {
        await Wait.UntilAsync(done, "the preview to draw again once typing paused", each: () => Settle(window));
    }

    /// <summary>The words of the tree's header count.</summary>
    private static string Text(FormComponentTree tree) =>
        tree.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).First(t => t?.EndsWith("components", StringComparison.Ordinal) == true)!;

    /// <summary>Where a tag's name is in a text, line and column from 1, as the previewer says.</summary>
    private static (int Line, int Column) Where(string text, string tag)
    {
        int at = text.IndexOf(tag, StringComparison.Ordinal) + 1;
        int line = text[..at].Count(c => c == '\n') + 1;
        int column = at - (text.LastIndexOf('\n', at - 1) + 1) + 1;
        return (line, column);
    }

    private static TextPosition Position(TextDocument text, string inside) =>
        text.Snapshot.GetPosition(text.Snapshot.ToString().IndexOf(inside, StringComparison.Ordinal) + 1);

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A form previewer that draws a 200 × 120 frame of each text at once: the root JPanel's box the whole frame,
    /// the JTextField's and the JButton's inside it, each pointing at its element's name in the text sent; an error at line
    /// 3, column 6 while <see cref="Broken"/>, and its answers held for <see cref="Answer"/> while <see cref="Holding"/>.</summary>
    private sealed class StubTransport : IPreviewTransport<FormPreviewRequest>
    {
        private readonly Dictionary<int, PreviewReply> held = [];

        public List<FormPreviewRequest> Requests { get; } = [];

        public bool Broken { get; set; }

        public bool Holding { get; set; }

        public IReadOnlyList<PreviewNote>? Notes { get; set; }

        public bool Disposed { get; private set; }

        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended;

        public void Send(FormPreviewRequest request)
        {
            Requests.Add(request);
            PreviewReply reply = Broken
                ? new PreviewReply { Kind = PreviewKinds.Error, Sequence = request.Sequence, Message = "Element type \"compo\" must be followed by attributes", Line = 3, Column = 6 }
                : new PreviewReply
                {
                    Kind = PreviewKinds.Frame,
                    Sequence = request.Sequence,
                    Scale = request.Scale,
                    Png = Png((int)Math.Ceiling(200 * request.Scale), (int)Math.Ceiling(120 * request.Scale)),
                    Elements = [.. Boxes(request.Xaml)],
                    Notes = Notes,
                };
            if (Holding)
            {
                held[request.Sequence] = reply;
                return;
            }
            Replied?.Invoke(this, reply);
        }

        public void Answer(int sequence)
        {
            if (held.Remove(sequence, out PreviewReply? reply))
            {
                Replied?.Invoke(this, reply);
            }
        }

        public void Dispose()
        {
            Disposed = true;
            Ended?.Invoke(this, "disposed");
        }

        private static IEnumerable<PreviewBox> Boxes(string text)
        {
            foreach ((string tag, double x, double y, double w, double h) in new[]
            {
                ("<grid id", 0.0, 0.0, 200.0, 120.0),
                ("<component id=\"a1b2c\"", 10.0, 10.0, 180.0, 30.0),
                ("<component id=\"d3e4f\"", 10.0, 50.0, 180.0, 30.0),
            })
            {
                if (text.Contains(tag, StringComparison.Ordinal))
                {
                    (int line, int column) = Where(text, tag);
                    yield return new PreviewBox(line, column, x, y, w, h);
                }
            }
        }

        private static byte[] Png(int width, int height)
        {
            using SKBitmap bitmap = new(width, height);
            bitmap.Erase(SKColors.White);
            using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }
}
