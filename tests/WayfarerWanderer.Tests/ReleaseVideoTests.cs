using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

public sealed class ReleaseVideoTests
{
    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Redirect(string target) =>
        new(System.Net.HttpStatusCode.Found) { Headers = { Location = new Uri(target) } };

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com.example.org/file")]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com:8443/file")]
    [InlineData("https://user@release-assets.githubusercontent.com/file")]
    public async Task RefusesOtherRedirects(string target)
    {
        Handler handler = new(_ => Redirect(target));
        using HttpClient client = new(handler);
        var load = new ReleaseVideo(client).Resolve("0.6.3", "git-history.mp4", new string('a', 64))!;
        await Assert.ThrowsAsync<HttpRequestException>(() => load(TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task OnlyVerifiedStripsReplayOffline()
    {
        byte[] bytes = [1, 2, 3];
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        int attempts = 0;
        Handler handler = new(url =>
        {
            if (url.Host == "github.com")
            {
                Assert.EndsWith("/download/v0.6.3/git-history.frames.webp", url.AbsolutePath, StringComparison.Ordinal);
                return Redirect("https://release-assets.githubusercontent.com/file");
            }
            return ++attempts switch
            {
                1 => Redirect("https://release-assets.githubusercontent.com/again"),
                2 => new() { Content = new ByteArrayContent(new byte[1048577]) },
                3 => new() { Content = new ByteArrayContent([0]) },
                _ => new() { Content = new ByteArrayContent(bytes) },
            };
        });
        using HttpClient client = new(handler);
        ReleaseVideo video = new(client);
        var load = video.Resolve("0.6.3", "git-history.mp4", hash)!;
        Assert.Equal(0, handler.Calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load(new CancellationToken(true)));
        await Assert.ThrowsAsync<HttpRequestException>(() => load(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => load(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => load(TestContext.Current.CancellationToken));
        Assert.Equal(bytes, await load(TestContext.Current.CancellationToken));
        Assert.Equal(bytes, await video.Resolve("0.6.3", "git-history.mp4", hash)!(TestContext.Current.CancellationToken));
        Assert.Equal(8, handler.Calls);
    }

    [Fact]
    public void OnlyKnownPublishedAssetsUnderVersionTags()
    {
        string digest = new('a', 64);
        Assert.NotNull(ReleaseVideo.Source("0.6.3", "git-history.mp4", digest));
        Assert.Null(ReleaseVideo.Source("0.6.3", "git-history.mp4", null));
        Assert.Null(ReleaseVideo.Source("0.6.3", null, digest));
        Assert.Null(ReleaseVideo.Source("../other", "git-history.mp4", digest));
        Assert.Null(ReleaseVideo.Source("0.6.3", "https://example.com/git-history.mp4", digest));
        Assert.Null(ReleaseVideo.Source("0.6.3", "quick-fixes.mp4", digest));
    }

    [AvaloniaFact]
    public async Task PlaybackWaitsForClickPausesReplaysAndEnlarges()
    {
        using RenderTargetBitmap strip = new(new PixelSize(720, 1000));
        using MemoryStream data = new();
        strip.Save(data, PngBitmapEncoderOptions.Default);
        int reads = 0;
        bool enlarged = false;
        Image image = new();
        ReleasePlayer player = new(image, "History", _ =>
        {
            reads++;
            return Task.FromResult(data.ToArray());
        }, large => enlarged = large);
        Button play = (Button)player.Children[0];
        Assert.Equal(0, reads);
        Window window = new() { Content = player };
        window.Show();
        try
        {
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Pause", play.Content);
            ((Button)player.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(enlarged);
            await player.ToggleAsync();
            Assert.Equal("Resume", play.Content);
            player.Advance();
            Assert.Equal(0, Assert.IsType<CroppedBitmap>(image.Source).SourceRect.Y);
            await player.ToggleAsync();
            for (int i = 0; i < 5; i++)
            {
                player.Advance();
            }
            await player.ToggleAsync();
            await player.ToggleAsync();
            Assert.Equal(800, Assert.IsType<CroppedBitmap>(image.Source).SourceRect.Y);
            player.Advance();
            Assert.Equal("Replay", play.Content);
            Assert.Equal(800, Assert.IsType<CroppedBitmap>(image.Source).SourceRect.Y);
            await player.ToggleAsync();
            Assert.Equal(0, Assert.IsType<CroppedBitmap>(image.Source).SourceRect.Y);
            Assert.Equal(1, reads);
        }
        finally
        {
            window.Close();
        }
        Assert.Null(image.Source);
    }

    [AvaloniaFact]
    public async Task TimeoutKeepsPosterAndAllowsRetry()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), ReleaseFeed.ShortTimeout);
        using RenderTargetBitmap poster = new(new PixelSize(10, 10));
        Image image = new() { Source = poster };
        ReleasePlayer player = new(image, "History", cancel =>
        {
            Assert.True(cancel.CanBeCanceled);
            return Task.FromException<byte[]>(new TaskCanceledException());
        }, _ => { });
        await player.ToggleAsync();
        Assert.Same(poster, image.Source);
        Assert.Equal("Retry", ((Button)player.Children[0]).Content);
    }

    [AvaloniaFact]
    public async Task FailureKeepsPosterAndDetachingCancelsRetry()
    {
        using RenderTargetBitmap poster = new(new PixelSize(10, 10));
        Image image = new() { Source = poster };
        CancellationToken token = default;
        TaskCompletionSource<byte[]> pending = new();
        int reads = 0;
        ReleasePlayer player = new(image, "History", cancel =>
        {
            token = cancel;
            return ++reads == 1 ? Task.FromException<byte[]>(new HttpRequestException()) : pending.Task;
        }, _ => { });
        Window window = new() { Content = player };
        window.Show();
        try
        {
            await player.ToggleAsync();
            Assert.Same(poster, image.Source);
            Assert.Equal("Retry", ((Button)player.Children[0]).Content);
            Task retry = player.ToggleAsync();
            window.Content = null;
            window.UpdateLayout();
            Assert.True(token.IsCancellationRequested);
            pending.SetResult([]);
            await retry;
            Assert.Same(poster, image.Source);
            Assert.Equal("Play", ((Button)player.Children[0]).Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PreviewGeneratedVideos()
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_VIDEO_PREVIEW") is not { } folder)
        {
            return;
        }
        ReleaseNotes notes = ReleaseNotes.Carried;
        bool offline = true;
        Handler handler = new(url => offline ? new(System.Net.HttpStatusCode.NotFound) :
            new() { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(folder, Path.GetFileName(url.AbsolutePath)))) });
        using HttpClient client = new(handler);
        ReleaseNotesView view = new(notes, notes.Read()!, _ => { }, new ReleaseVideo(client).Resolve);
        Window window = new() { Content = view, Width = 960, Height = 920 };
        window.Show();
        try
        {
            ReleasePlayer[] players = view.GetLogicalDescendants().OfType<ReleasePlayer>().ToArray();
            Assert.Equal(0, handler.Calls);
            Assert.NotEmpty(players);
            await players[0].ToggleAsync();
            Assert.Equal("Retry", ((Button)players[0].Children[0]).Content);
            Save("offline");
            offline = false;
            foreach (ReleasePlayer player in players)
            {
                await player.ToggleAsync();
                Assert.Equal("Pause", ((Button)player.Children[0]).Content);
                player.Advance();
                await player.ToggleAsync();
            }
            void Save(string name)
            {
                window.UpdateLayout();
                SitePicturesTests.SaveFrame(window, Path.Combine(folder, name + ".png"));
            }
            Save("wide");
            window.Width = 410;
            Save("narrow-video");
            ((Button)players[0].Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Save("narrow-enlarged");
            Assert.Contains(view.GetLogicalDescendants().OfType<ScrollViewer>(), v => v.Extent.Width > v.Viewport.Width);
            window.Width = 960;
            Save("enlarged");
        }
        finally
        {
            window.Close();
        }
    }
}
