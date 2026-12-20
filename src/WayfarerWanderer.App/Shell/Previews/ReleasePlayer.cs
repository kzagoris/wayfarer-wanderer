using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>Plays the same five views as the MP4 using the existing WebP decoder.</summary>
internal sealed class ReleasePlayer : WrapPanel
{
    private readonly Button play = new();
    private readonly Button enlarge = new() { Content = "Enlarge", IsVisible = false, Margin = new Thickness(6, 0, 0, 0) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Image image;
    private readonly IImage? poster;
    private readonly string title;
    private readonly Func<CancellationToken, Task<byte[]>> load;
    private CancellationTokenSource? loading;
    private Bitmap? frames;
    private int index;

    internal ReleasePlayer(Image image, string title, Func<CancellationToken, Task<byte[]>> load, Action<bool> resize)
    {
        this.image = image;
        poster = image.Source;
        this.title = title;
        this.load = load;
        Children.Add(play);
        Children.Add(enlarge);
        Label("Play");
        play.Click += async (_, _) => await ToggleAsync();
        enlarge.Click += (_, _) => Resize(enlarge.Content is "Enlarge");
        timer.Tick += (_, _) => Advance();
        DetachedFromVisualTree += (_, _) =>
        {
            loading?.Cancel();
            loading = null;
            timer.Stop();
            image.Source = poster;
            frames?.Dispose();
            frames = null;
            enlarge.IsVisible = false;
            if (enlarge.Content is "Reduce")
            {
                Resize(false);
            }
            Label("Play");
        };

        void Resize(bool large)
        {
            enlarge.Content = large ? "Reduce" : "Enlarge";
            AutomationProperties.SetName(enlarge, $"{enlarge.Content} {title}");
            resize(large);
        }
        AutomationProperties.SetName(enlarge, $"Enlarge {title}");
    }

    private void Label(string label)
    {
        play.Content = label;
        string? failure = label == "Retry" ? "Could not load the video. Check your connection and try again." : null;
        AutomationProperties.SetHelpText(play, failure ?? string.Empty);
        ToolTip.SetTip(play, failure);
        AutomationProperties.SetName(play, $"{label} {title}");
    }

    internal async Task ToggleAsync()
    {
        if (loading is not null)
        {
            loading.Cancel();
            loading = null;
            Label("Play");
            return;
        }
        if (timer.IsEnabled)
        {
            timer.Stop();
            Label("Resume");
            return;
        }
        if (frames is null)
        {
            using CancellationTokenSource request = new(ReleaseFeed.ShortTimeout);
            loading = request;
            Label("Cancel");
            try
            {
                byte[] bytes = await load(request.Token);
                request.Token.ThrowIfCancellationRequested();
                frames = new Bitmap(new MemoryStream(bytes));
                if (frames.PixelSize != new PixelSize(720, 1000))
                {
                    frames.Dispose();
                    frames = null;
                    throw new InvalidDataException();
                }
                index = 0;
                enlarge.IsVisible = true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException
                or OperationCanceledException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                if (loading == request)
                {
                    Label("Retry");
                }
                return;
            }
            finally
            {
                if (loading == request)
                {
                    loading = null;
                }
            }
        }
        if (index >= 6)
        {
            index = 0;
        }
        Label("Pause");
        ShowFrame();
        timer.Start();
    }

    internal void Advance()
    {
        if (!timer.IsEnabled)
        {
            return;
        }
        if (++index == 6)
        {
            timer.Stop();
            Label("Replay");
        }
        else if (index < 5)
        {
            ShowFrame();
        }
    }

    private void ShowFrame() => image.Source = new CroppedBitmap
    {
        Source = frames,
        SourceRect = new PixelRect(0, Math.Min(index, 4) * 200, 720, 200),
    };
}
