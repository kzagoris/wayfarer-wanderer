using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Compose;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A Kotlin file's Compose previews beside the editor: <c>Code | Split</c> on its tab where it has top-level
/// <c>@Preview</c> functions, a card for each drawn by the previewer (a stub here, <see cref="StubTransport"/>; the real
/// one's tests are <c>jvm/compose-previewer</c>'s), a preview with parameters said and not sent, a click on a card going to
/// its <c>@Preview</c>, the caret's card outlined, an edit saying it needs a save, and no previewer in a folder not
/// trusted.</summary>
public sealed class ComposePreviewPaneTests : IDisposable
{
    private const string Previews = """
        package app

        import androidx.compose.runtime.Composable
        import androidx.compose.ui.tooling.preview.Preview

        @Preview(widthDp = 200, heightDp = 120)
        @Composable
        fun Light() {
        }

        @Preview(name = "Night", showBackground = true)
        @Composable
        fun Dark() {
        }

        @Preview
        @Composable
        fun Titled(title: String) {
        }

        """;

    private readonly string root = TestFolders.Create("wayfarer-compose-");
    private readonly string previews;
    private readonly string plain;
    private readonly StubTransport stub = new();
    private string? trusted;
    private int connects;

    public ComposePreviewPaneTests()
    {
        Write("settings.gradle.kts", string.Empty);
        previews = Write(Path.Combine("src", "main", "kotlin", "app", "Previews.kt"), Previews);
        plain = Write(Path.Combine("src", "main", "kotlin", "app", "Main.kt"), "package app\n\nfun main() {}\n");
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
    public async Task SplitDrawsACardForEachPreviewAndSaysWhyOneWithParametersIsNot()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.True(window.ComposeModes.IsVisible);
            Assert.Equal(ComposeViewMode.Split, window.ComposeModes.Choice);
            Assert.True(window.ComposePreview.IsVisible);
            Assert.False(window.FxmlModes.IsVisible);
            Assert.Equal(1, connects);

            Assert.Equal(["Light", "Dark · Night", "Titled"], window.ComposePreview.CardsShown.Select(c => c.Heading));
            Assert.Equal([true, true, false], window.ComposePreview.CardsShown.Select(c => c.Drawn));
            Assert.Contains("takes parameters", window.ComposePreview.CardsShown[2].Error, StringComparison.Ordinal);
            Assert.InRange(window.ComposePreviewModel.Frames, 2, stub.Requests.Count);
            Assert.StartsWith("Live (", window.ComposePreview.StatusShown, StringComparison.Ordinal);

            // Each drawing is one batch of two (trusting the folder draws again once it is read): the class the file
            // compiles onto, each function, its size and its background.
            List<ComposePreviewRequest> batch = [.. stub.Requests.Where(r => r.Batch == stub.Requests[^1].Batch)];
            Assert.Equal(0, stub.Requests.Count % 2);
            Assert.All(batch, r => Assert.Equal("app.PreviewsKt", r.ClassName));
            Assert.All(batch, r => Assert.Equal(previews, r.Path));
            Assert.Equal(["Light", "Dark"], batch.Select(r => r.Function));
            Assert.Equal(200, batch[0].WidthDp);
            Assert.Null(batch[0].Background);
            Assert.Equal(0xFFFFFFFFL, batch[1].Background);
            ComposePreviewCard light = window.ComposePreviewModel.Cards[0];
            Assert.Equal(200, light.FrameSize.Width, 3);
            Assert.Equal(120, light.FrameSize.Height, 3);

            // Code hides the pane and keeps the previewer; a file without previews offers no modes.
            Press(window.ComposeModes[ComposeViewMode.Code]);
            Settle(window);
            Assert.False(window.ComposePreview.IsVisible);
            Assert.True(window.ComposeModes.IsVisible);
            Assert.True(window.ComposePreviewer.IsRunning);
            Press(window.ComposeModes[ComposeViewMode.Split]);
            Settle(window);
            Assert.True(window.ComposePreview.IsVisible);
            Assert.Equal(1, connects);

            window.OpenSource(plain);
            Settle(window);
            Assert.False(window.ComposeModes.IsVisible);
            Assert.False(window.ComposePreview.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACardGoesToItsPreviewAndTheCaretsPreviewIsOutlined()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            ComposePreviewCard dark = window.ComposePreviewModel.Cards[1];
            window.ComposePreview.Click(dark);
            Settle(window);
            TextSnapshot text = window.Editor.Document.Snapshot;
            Assert.Equal(Previews.IndexOf("@Preview(name = \"Night\"", StringComparison.Ordinal), window.Editor.Selections.Primary.Caret);
            Assert.Same(dark, window.ComposePreview.Outlined);

            window.Editor.GoTo(text.GetPosition(Previews.IndexOf("fun Light", StringComparison.Ordinal)));
            Settle(window);
            Assert.Same(window.ComposePreviewModel.Cards[0], window.ComposePreview.Outlined);
            window.Editor.GoTo(new TextPosition(0, 0));
            Settle(window);
            Assert.Null(window.ComposePreview.Outlined);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEditSaysItNeedsASaveAndKeepsTheFramesDrawn()
    {
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            int sent = stub.Requests.Count;
            TextDocument text = window.Editor.Document;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "// more\n")], SelectionSet.Single(0), SelectionSet.Single(0));
            Settle(window);
            Assert.Equal(ComposePreviewModel.SaveToDraw, window.ComposePreview.StatusShown);
            Assert.Equal([true, true, false], window.ComposePreview.CardsShown.Select(c => c.Drawn));
            Assert.Equal(sent, stub.Requests.Count);

            // A build that failed keeps the frames and says so.
            window.ComposePreviewModel.BuildFailed();
            Settle(window);
            Assert.Equal(ComposePreviewModel.BuildFailedWords, window.ComposePreview.StatusShown);
            Assert.Equal([true, true, false], window.ComposePreview.CardsShown.Select(c => c.Drawn));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFolderNotTrustedStartsNoPreviewer()
    {
        EditorWindow window = await OpenAsync(trust: false);
        try
        {
            Assert.True(window.ComposePreview.IsVisible);
            Assert.Equal(EditorWindow.ComposePreviewRestricted, window.ComposePreview.EmptyShown);
            Assert.Equal(0, connects);
            Assert.Empty(stub.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The previewer runs the project's code: it ends with the last file that has previews, shown or not, with the folder's trust and with
    /// the window, and nothing waiting starts it again.</summary>
    [AvaloniaTheory]
    [InlineData("file")]
    [InlineData("trust")]
    [InlineData("window")]
    public async Task ThePreviewerEndsWithItsLastFileItsTrustAndItsWindow(string with)
    {
        EditorWindow window = await OpenAsync(trust: true);
        bool closed = false;
        try
        {
            Assert.True(window.ComposePreviewer.IsRunning);
            window.OpenSource(plain);
            Settle(window);
            // Hidden behind another tab it is kept, for its file may be shown again.
            Assert.True(window.ComposePreviewer.IsRunning);
            int before = connects;
            window.BuildComposeSoon(previews);
            Assert.True(window.ComposeBuildWaits);
            if (with == "file")
            {
                Assert.True(window.CloseTab(window.EditorTabs.Tabs.First(tab => PathNames.Same(tab.Document.Path, previews)).Document));
            }
            else if (with == "trust")
            {
                WorkspaceTrust.TakeBack(trusted!);
                await Wait.UntilAsync(() => !window.ComposePreviewer.IsRunning);
            }
            else
            {
                window.Close();
                closed = true;
                await Wait.UntilAsync(() => !window.ComposePreviewer.IsRunning);
            }
            Settle(window);
            Assert.False(window.ComposePreviewer.IsRunning);
            Assert.True(stub.Disposed);
            Assert.False(window.ComposeBuildWaits);
            Assert.Equal(before, connects);
        }
        finally
        {
            if (!closed) window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APreviewThatThrowsSaysWhatItThrewOnItsCard()
    {
        stub.Throwing = "Dark";
        EditorWindow window = await OpenAsync(trust: true);
        try
        {
            Assert.Equal([true, false, false], window.ComposePreview.CardsShown.Select(c => c.Drawn));
            Assert.Equal("Dark threw IllegalStateException: No workspaces to show", window.ComposePreview.CardsShown[1].Error);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The window on the folder, opened untrusted (no build is read), then trusted where asked: the stub draws for
    /// a trusted folder whose project is not read all the same.</summary>
    private async Task<EditorWindow> OpenAsync(bool trust)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 700;
        window.ComposePreviewer.Connect = _ =>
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
        window.ChooseComposeMode(ComposeViewMode.Split);
        window.OpenSource(previews);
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

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A previewer that draws each preview at once, at its size (100 × 50 dp where it names none), and throws
    /// for the function named <see cref="Throwing"/>.</summary>
    private sealed class StubTransport : IPreviewTransport<ComposePreviewRequest>
    {
        public List<ComposePreviewRequest> Requests { get; } = [];

        public string? Throwing { get; set; }

        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended;

        public void Send(ComposePreviewRequest request)
        {
            Requests.Add(request);
            PreviewReply reply = request.Function == Throwing
                ? new PreviewReply { Kind = PreviewKinds.Error, Sequence = request.Sequence, Message = $"{request.Function} threw IllegalStateException: No workspaces to show" }
                : new PreviewReply
                {
                    Kind = PreviewKinds.Frame,
                    Sequence = request.Sequence,
                    Scale = request.Scale,
                    Png = Png((int)Math.Ceiling((request.WidthDp ?? 100) * request.Scale), (int)Math.Ceiling((request.HeightDp ?? 50) * request.Scale)),
                };
            Replied?.Invoke(this, reply);
        }

        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
            Ended?.Invoke(this, "disposed");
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
