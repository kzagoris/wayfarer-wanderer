using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A .fxml file's live preview beside the editor (Step 3 of the JavaFX designer): <c>Code | Split</c> on its tab,
/// the real previewer's frame in Split drawn again as typing pauses, a click on the frame going to the element's tag, the
/// caret's element outlined, and no previewer started in a folder not trusted. The previewer here is a stub that answers
/// with frames of its own (<see cref="StubTransport"/>); the real one's wire is <see cref="FxmlPreviewWireTests"/>'.</summary>
public sealed class FxmlPreviewPaneTests : IDisposable
{
    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.*?>
        <?import javafx.scene.layout.VBox?>
        <!-- CS121: a temperature converter -->
        <VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1"
              fx:controller="app.MainController" spacing="12">
            <Button fx:id="convertBtn" text="Convert" onAction="#onConvert"/>
            <Label fx:id="resultLabel" text="—"/>
        </VBox>

        """;

    private readonly string root = TestFolders.Create("wayfarer-fxml-");
    private readonly string view;
    private readonly string controller;
    private readonly StubTransport stub = new();
    private string? trusted;
    private int connects;

    public FxmlPreviewPaneTests()
    {
        Write("pom.xml", "<project />");
        view = Write(Path.Combine("src", "main", "resources", "app", "main-view.fxml"), View);
        controller = Write(Path.Combine("src", "main", "java", "app", "MainController.java"), "package app;\n\npublic class MainController {\n}\n");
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
    public async Task SplitShowsThePreviewBesideTheCodeKeepingTheEditorsKeysAndUnsavedEdits()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.True(window.FxmlModes.IsVisible);
            Assert.True(window.FxmlControllerButton.IsVisible);
            Assert.True(window.FxmlModes[FxmlViewMode.Design].IsEnabled);
            Assert.Equal(FxmlViewMode.Code, window.FxmlModes.Choice);
            Assert.False(window.FxmlPreview.IsVisible);
            Assert.Equal(0, connects);

            Assert.True(window.Editor.Focus());
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<!-- unsaved -->\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            string edited = text.Snapshot.ToString();

            // Not drawn again to fit the pane while the frames are counted (DrawnToFitAsync).
            using IDisposable fitting = window.FxmlPreviewModel.Resizing.HoldOpen();
            Press(window.FxmlModes[FxmlViewMode.Split]);
            Settle(window);
            Assert.True(window.FxmlPreview.IsVisible);
            Assert.True(window.FxmlPreview.Bounds.Width > 0);
            Assert.True(window.Editor.IsFocused);
            Assert.Same(text, window.Editor.Document);
            Assert.Equal(edited, text.Snapshot.ToString());
            Assert.True(text.IsModified);
            Assert.Equal(1, connects);
            Assert.Equal(edited, stub.Requests[^1].Xaml);
            Assert.Equal(view, stub.Requests[^1].Path);
            Assert.Equal(1, window.FxmlPreviewModel.Frames);
            Assert.NotNull(window.FxmlPreviewModel.Frame);
            Assert.StartsWith("Live (", window.FxmlPreview.StatusShown, StringComparison.Ordinal);

            Press(window.FxmlModes[FxmlViewMode.Code]);
            Settle(window);
            Assert.False(window.FxmlPreview.IsVisible);
            Assert.True(window.Editor.IsFocused);
            Assert.Equal(edited, text.Snapshot.ToString());
            // The previewer is kept while hidden, so Split again draws at once in the same process.
            Assert.True(window.FxmlPreviews.IsRunning);
            Press(window.FxmlModes[FxmlViewMode.Split]);
            Settle(window);
            Assert.Equal(1, connects);
            Assert.Equal(2, window.FxmlPreviewModel.Frames);

            // Going to the controller and back keeps the previewer; the tab shows its tools only for .fxml files.
            window.FxmlControllerButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Settle(window);
            Assert.Equal(controller, window.SourcePath);
            Assert.False(window.FxmlModes.IsVisible);
            Assert.False(window.FxmlPreview.IsVisible);
            Assert.True(window.FxmlPreviews.IsRunning);
            window.OpenSource(view);
            Settle(window);
            Assert.True(window.FxmlPreview.IsVisible);
            Assert.Equal(1, connects);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClickingAnElementInTheFrameTakesTheCaretToItsTag()
    {
        EditorWindow window = await OpenSplitAsync();
        try
        {
            FxmlPreviewPane pane = window.FxmlPreview;
            Rect frameBefore = pane.ViewRectOf(new Rect(0, 0, 100, 100));
            (int line, int column) = Where(View, "<Button");
            // Inside the Button's box, which lies inside the VBox's: the deepest wins.
            Assert.True(pane.ClickAt(new Point(20, 20)));
            Settle(window);
            // Picking never moves the frame, however many attributes the strip under it lists.
            Assert.Equal(frameBefore, pane.ViewRectOf(new Rect(0, 0, 100, 100)));
            Assert.Equal(new TextPosition(line - 1, column - 1), window.Editor.CaretPosition);
            Assert.True(window.Editor.IsFocused);
            Assert.Equal("Button", pane.Outlined?.Name);
            Assert.Equal($"Button #convertBtn · L{line}", pane.OutlineLabel);
            Assert.Contains(("onAction", "#onConvert"), pane.PropertiesShown);

            (int vboxLine, int vboxColumn) = Where(View, "<VBox");
            Assert.True(pane.ClickAt(new Point(190, 110)));
            Settle(window);
            Assert.Equal(new TextPosition(vboxLine - 1, vboxColumn - 1), window.Editor.CaretPosition);
            Assert.Equal(frameBefore, pane.ViewRectOf(new Rect(0, 0, 100, 100)));
            Assert.False(pane.ClickAt(new Point(500, 500)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheCaretOutlinesItsElementAndEditsRedrawOnceTypingPauses()
    {
        EditorWindow window = await OpenSplitAsync();
        try
        {
            FxmlPreviewPane pane = window.FxmlPreview;
            TextDocument text = window.Editor.Document;
            window.Editor.GoTo(Position(text, "text=\"—\""));
            Settle(window);
            Assert.Equal("Label", pane.Outlined?.Name);
            Assert.Equal("resultLabel", pane.Outlined?.Id);
            int drawn = window.FxmlPreviewModel.Frames;

            // Typing above moves the elements with the text before anything is drawn again.
            // Hold the frame even if the debounce timer fires while layout runs.
            int asked = stub.Requests.Count;
            stub.Holding = true;
            text.Edit([new TextEdit(0, 0, "\n\n")], SelectionSet.Single(0), SelectionSet.Single(2));
            window.Editor.GoTo(Position(text, "text=\"Convert\""));
            Settle(window);
            Assert.Equal("Button", pane.Outlined?.Name);
            Assert.Equal(PreviewBoxOf("Button"), pane.Outlined?.Box);
            window.Editor.GoTo(Position(text, "<!-- CS121"));
            Settle(window);
            Assert.Null(pane.Outlined);

            await PauseAsync(window, () => stub.Requests.Count > asked);
            Assert.Equal(text.Snapshot.ToString(), stub.Requests[^1].Xaml);
            stub.Holding = false;
            stub.Answer(stub.Requests[^1].Sequence);
            Settle(window);
            Assert.Equal(drawn + 1, window.FxmlPreviewModel.Frames);
            // The new frame's boxes point at the moved text.
            (int line, _) = Where(text.Snapshot.ToString(), "<Button");
            Assert.Contains(window.FxmlPreviewModel.Elements, e => e.Name == "Button" && e.Box.Line == line);

            // An error while typing lies over the last frame, which stays.
            stub.Broken = true;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<Buttton")], SelectionSet.Single(0), SelectionSet.Single(0));
            await PauseAsync(window, () => pane.ErrorShown is not null);
            Assert.StartsWith("Line 3, column 6: ", pane.ErrorShown, StringComparison.Ordinal);
            Assert.NotNull(window.FxmlPreviewModel.Frame);
            Assert.Equal("Error", pane.StatusShown);

            // The design size is sent with the next drawing at once.
            stub.Broken = false;
            pane.DesignSizes.SelectedItem = FxmlDesignSize.Offered[2];
            Settle(window);
            Assert.Equal(640, stub.Requests[^1].Width);
            Assert.Equal(480, stub.Requests[^1].Height);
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
            window.ChooseFxmlMode(FxmlViewMode.Split);
            Settle(window);
            Assert.True(window.FxmlPreview.IsVisible);
            Assert.Equal(EditorWindow.FxmlPreviewRestricted, window.FxmlPreview.EmptyShown);
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(0, 0, " ")], SelectionSet.Single(0), SelectionSet.Single(1));
            await Wait.ForAsync(FxmlPreviewModel.TypingPause * 2, "a drawing wrongly asked for would be under way");
            Settle(window);
            Assert.Equal(0, connects);
            Assert.Equal(0, window.FxmlPreviews.Started);
            Assert.False(window.FxmlPreviews.IsRunning);
            Assert.Null(window.FxmlPreviewModel.Frame);
            Assert.DoesNotContain("Passenger", window.FxmlPreview.EmptyShown, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnErrorAfterNothingDrewShowsTheErrorAlone()
    {
        EditorWindow window = await OpenSplitAsync();
        try
        {
            FxmlPreviewPane pane = window.FxmlPreview;
            TextDocument text = window.Editor.Document;
            stub.Nothing = true;
            text.Edit([new TextEdit(0, 0, " ")], SelectionSet.Single(0), SelectionSet.Single(1));
            await PauseAsync(window, () => pane.EmptyShown is not null);
            Assert.Null(window.FxmlPreviewModel.Frame);

            stub.Nothing = false;
            stub.Broken = true;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<Buttton")], SelectionSet.Single(0), SelectionSet.Single(0));
            await PauseAsync(window, () => pane.ErrorShown is not null);
            Assert.Null(pane.EmptyShown);
            Assert.Null(window.FxmlPreviewModel.Empty);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheControllerButtonFollowsEditsToFxController()
    {
        EditorWindow window = await OpenAsync(trust: false);
        try
        {
            Assert.True(window.FxmlControllerButton.IsEnabled);
            TextDocument text = window.Editor.Document;
            int at = text.Snapshot.ToString().IndexOf("app.MainController", StringComparison.Ordinal);
            text.Edit([new TextEdit(at, "app.MainController".Length, "app.Missing")], SelectionSet.Single(at), SelectionSet.Single(at));
            await PauseAsync(window, () => !window.FxmlControllerButton.IsEnabled);
            text.Edit([new TextEdit(at, "app.Missing".Length, "app.MainController")], SelectionSet.Single(at), SelectionSet.Single(at));
            await PauseAsync(window, () => window.FxmlControllerButton.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheLastFxmlTabBehindAnotherStopsThePreviewer()
    {
        EditorWindow window = await OpenSplitAsync();
        try
        {
            window.OpenSource(controller);
            Settle(window);
            Assert.True(window.FxmlPreviews.IsRunning);
            Assert.True(window.CloseTab(window.EditorTabs.Tabs.First(t => PathNames.Same(t.Document.Path, view)).Document));
            Settle(window);
            Assert.Equal(controller, window.SourcePath);
            Assert.False(window.FxmlPreviews.IsRunning);
            Assert.True(stub.Disposed);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AnOlderAnswerLeavesTheNewerDrawingWatchedForAHang()
    {
        StubTransport held = new() { Holding = true };
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "The preview stopped answering") { Connect = _ => (held, null) };
        PreviewTarget a = new(view, root, null);
        FxmlPreviewRequest request = new() { Sequence = 1, Path = view, Xaml = View };
        Assert.Null(host.Send(a, request));
        Assert.Null(host.Send(a, request with { Sequence = 2 }));
        Assert.True(host.IsWaiting);
        held.Answer(1);
        Dispatcher.UIThread.RunJobs();
        Assert.True(host.IsWaiting);
        held.Answer(2);
        Dispatcher.UIThread.RunJobs();
        Assert.False(host.IsWaiting);
    }

    [Fact]
    public void ElementsAreReadFromHalfTypedText()
    {
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan("<VBox>\n  <padding><Insets top=\"4\"/></padding>\n  <HBox spacing='8'>\n    <Button text=\"a > b\"");
        Assert.Equal(["VBox", "padding", "Insets", "HBox", "Button"], elements.Select(e => e.Name));
        Assert.Equal([0, 1, 2, 1, 2], elements.Select(e => e.Depth));
        Assert.Equal("a > b", elements[4].Attribute("text"));
        Assert.Equal("8", elements[3].Attribute("spacing"));
        Assert.All(elements.Where(e => e.Name is "VBox" or "HBox" or "Button"), e => Assert.Equal(elements[0].End, e.End));
        Assert.False(elements[1].IsInstance);
        Assert.Equal(["VBox", "Insets", "HBox", "Button"], FxmlElements.Instances(elements).Select(r => r.Element.Name));
        Assert.Equal([0, 1, 1, 2], FxmlElements.Instances(elements).Select(r => r.Depth));
    }

    [AvaloniaFact]
    public void TheHostKeepsOnePreviewerPerModuleAndStartsAnotherAfterARestart()
    {
        List<StubTransport> started = [];
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "The preview stopped answering")
        {
            Connect = _ =>
            {
                StubTransport made = new();
                started.Add(made);
                return (made, null);
            },
        };
        PreviewTarget a = new(view, root, null);
        FxmlPreviewRequest request = new() { Sequence = 1, Path = view, Xaml = View };
        Assert.Null(host.Send(a, request));
        Assert.Null(host.Send(a, request with { Sequence = 2 }));
        Assert.Single(started);
        Assert.Equal(2, started[0].Requests.Count);
        host.Restart();
        Assert.True(started[0].Disposed);
        Assert.False(host.IsRunning);
        Assert.Null(host.Send(a, request with { Sequence = 3 }));
        Assert.Equal(2, host.Started);
        host.Connect = _ => (null, "No JDK");
        Assert.Equal("No JDK", host.Send(new PreviewTarget(view, Path.Combine(root, "other"), null), request with { Sequence = 4 }));
        Assert.True(started[1].Disposed);
    }

    [Fact]
    public void ThePreviewerRunsOnTheModulesJdkWithItsClasspathAndTheDesignSizeIsSent()
    {
        string jdk = Path.Combine(root, "jdk");
        string jar = Path.Combine(root, "fxml-previewer.jar");
        string javafx = Path.Combine(root, "javafx-controls-21.0.7-win.jar");
        JvmModule module = new("app", "app", root, new JvmToolchain(null, null, null), new JvmToolchain(null, null, null),
            new JvmToolchain(jdk, 21, "Temurin"), [], [])
        {
            Key = TestKeys.Module("app"),
            SourceSets = [HandModels.MainSet("app", [new JvmSourceRoot(Path.Combine(root, "src", "main", "resources"), JvmSourceKind.MainResources)], [javafx], [javafx])],
        };
        (ProcessStartInfo? start, string? whyNot) = FxmlPreviewer.Command(module, jar);
        Assert.Null(whyNot);
        Assert.Equal(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), start!.FileName);
        Assert.Equal([.. HelperFolders.JvmOptions(), "-cp", jar + Path.PathSeparator + javafx, FxmlPreviewer.MainClass], start.ArgumentList);
        Assert.Equal(root, start.WorkingDirectory);
        Assert.Equal([Path.Combine(root, "src", "main", "resources")], FxmlPreviewer.ResourceRoots(module));
        Assert.Contains("no JDK", FxmlPreviewer.Command(module with { RuntimeToolchain = new JvmToolchain(null, null, null) }, jar).WhyNot, StringComparison.Ordinal);

        string sized = JsonSerializer.Serialize(new FxmlPreviewRequest { Sequence = 1, Path = "a.fxml", Xaml = "<VBox/>", Width = 380, Height = 260 }, PeerJson.Of<FxmlPreviewRequest>());
        Assert.Contains("\"width\":380,\"height\":260", sized, StringComparison.Ordinal);
        Assert.DoesNotContain("width", JsonSerializer.Serialize(new FxmlPreviewRequest { Sequence = 1, Path = "a.fxml", Xaml = "<VBox/>" }, PeerJson.Of<FxmlPreviewRequest>()), StringComparison.Ordinal);
    }

    private async Task<EditorWindow> OpenSplitAsync()
    {
        EditorWindow window = await OpenAsync(trust: true);
        using (window.FxmlPreviewModel.Resizing.HoldOpen())
        {
            window.ChooseFxmlMode(FxmlViewMode.Split);
            Settle(window);
            Assert.Equal(1, window.FxmlPreviewModel.Frames);
        }
        await DrawnToFitAsync(window, window.FxmlPreviewModel);
        return window;
    }

    /// <summary>Waits until the frame shown is the one drawn for the pane as it is. The first is drawn at the design's own size, as how
    /// much the pane shrinks it is known only once it is there, and drawn again to fit once resizing pauses: a frame more, and in whole
    /// pixels a fraction of one wider, which comes at some point of a test that settles more slowly than that pause.</summary>
    internal static async Task DrawnToFitAsync(EditorWindow window, DesignerPreviewModel model) =>
        await Wait.UntilAsync(() => model.Frame is not null && !model.Resizing.IsWaiting && !model.IsDrawing && Math.Abs(model.FrameScale - model.Scale) < 0.001,
            "the frame to be drawn again to fit the pane", () => $"drawn at {model.FrameScale}, the pane asks {model.Scale}", each: () => Settle(window));

    /// <summary>The window on the folder, opened untrusted (no build is read), then trusted where asked: the preview's
    /// gate sees a trusted folder whose project is not read, which the stub previewer draws for all the same.</summary>
    private async Task<EditorWindow> OpenAsync(bool trust)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 700;
        window.FxmlPreviews.Connect = _ =>
        {
            connects++;
            return (stub, null);
        };
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        if (trust)
        {
            trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
            WorkspaceTrust.Trust(root);
        }
        window.ChooseFxmlMode(FxmlViewMode.Code);
        window.OpenSource(view);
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

    private static PreviewBox PreviewBoxOf(string name) => StubTransport.Boxes(View).First(b => b.Name == name).Box;

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A previewer that draws a 200 × 120 frame of each text at once: the VBox's box the whole frame, the Button's
    /// and the Label's inside it, each pointing at its tag's name in the text sent; an error at line 3, column 6 while
    /// <see cref="Broken"/>, nothing to draw while <see cref="Nothing"/>, and its answers held for <see cref="Answer"/>
    /// while <see cref="Holding"/>.</summary>
    internal sealed class StubTransport : IPreviewTransport<FxmlPreviewRequest>
    {
        private readonly Dictionary<int, PreviewReply> held = [];

        public List<FxmlPreviewRequest> Requests { get; } = [];

        public bool Broken { get; set; }

        public bool Nothing { get; set; }

        public bool Holding { get; set; }

        public bool Disposed { get; private set; }

        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended;

        public void Send(FxmlPreviewRequest request)
        {
            Requests.Add(request);
            PreviewReply reply = Broken
                ? new PreviewReply { Kind = PreviewKinds.Error, Sequence = request.Sequence, Message = "Unexpected element", Line = 3, Column = 6 }
                : Nothing
                ? new PreviewReply { Kind = PreviewKinds.Nothing, Sequence = request.Sequence, Message = "There is nothing to draw" }
                : new PreviewReply
                {
                    Kind = PreviewKinds.Frame,
                    Sequence = request.Sequence,
                    Scale = request.Scale,
                    Png = Png((int)Math.Ceiling(200 * request.Scale), (int)Math.Ceiling(120 * request.Scale)),
                    Elements = [.. Boxes(request.Xaml).Select(b => b.Box)],
                };
            if (Holding)
            {
                held[request.Sequence] = reply;
                return;
            }
            Replied?.Invoke(this, reply);
        }

        /// <summary>Sends the held answer to a request.</summary>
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

        public static IEnumerable<(string Name, PreviewBox Box)> Boxes(string text)
        {
            foreach ((string name, double x, double y, double w, double h) in new[] { ("VBox", 0.0, 0.0, 200.0, 120.0), ("Button", 10.0, 10.0, 80.0, 30.0), ("Label", 10.0, 50.0, 120.0, 20.0) })
            {
                if (!text.Contains("<" + name, StringComparison.Ordinal))
                {
                    continue;
                }
                (int line, int column) = Where(text, "<" + name);
                yield return (name, new PreviewBox(line, column, x, y, w, h));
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
