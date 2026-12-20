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
            for (int i = 0; i < 6; i++)
            {
                player.Advance();
            }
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
        ReleaseNotesView view = new(notes, notes.Read()!, _ => { }, (_, video, _) => video switch
        {
            "git-history.mp4" or "base-symbols.mp4" => cancel =>
                File.ReadAllBytesAsync(Path.Combine(folder, video[..^4] + ".frames.webp"), cancel),
            _ => null,
        });
        Window window = new() { Content = view, Width = 960, Height = 920 };
        window.Show();
        try
        {
            ReleasePlayer[] players = view.GetLogicalDescendants().OfType<ReleasePlayer>().ToArray();
            Assert.Equal(2, players.Length);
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
