using System.Globalization;
using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Shared HTTP client and downloader for language servers (Eclipse JDT LS and JetBrains kotlin-lsp).
/// Uses a dedicated client with automatic redirects disabled so every redirect target is verified.</summary>
public static class LanguageServerDownloads
{
    private static readonly Lazy<HttpClient> Client = new(LanguageServerDownloader.CreateHttpClient);

    public static HttpClient Http => Client.Value;

    public static LanguageServerDownloader Downloader() => new(Http);
}

/// <summary>
/// One-click download progress dialog for a missing or expired language server.
/// Starts downloading immediately when opened; closes with the installed server directory, or null if cancelled.
/// </summary>
public sealed class LanguageServerDownloadDialog : IdeWindow
{
    private readonly string language;
    private readonly string? expiredHome;
    private readonly TextBlock summary = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock details = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock problem = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar bar = new() { Minimum = 0, Maximum = 100, Height = 4, MinHeight = 4, IsIndeterminate = true };
    private readonly Button retry = DialogFooter.Default("Retry");
    private CancellationTokenSource? running;
    private bool closing;

    public LanguageServerDownloadDialog(string language, string? expiredHome = null)
    {
        this.language = language;
        this.expiredHome = expiredHome;
        string name = LanguageServerCatalogue.DisplayName(language);
        Title = expiredHome is null ? $"Download {name}" : $"Update {name}";
        Width = 560;
        retry.IsVisible = false;
        retry.Click += (_, _) => UnawaitedWork.Observe(DownloadAsync());
        Button cancel = DialogFooter.Cancel(() =>
        {
            if (running is { } active)
            {
                active.Cancel();
            }
            else
            {
                CloseOnce(null);
            }
        });
        StackPanel body = new()
        {
            Spacing = 8,
            Children = { summary, details, bar, problem },
        };
        DialogFooter.Question(this, Title, [body], DialogFooter.Of(retry, cancel));
        Closing += (_, _) =>
        {
            closing = true;
            try { running?.Cancel(); } catch (ObjectDisposedException) { }
        };
        Opened += (_, _) => UnawaitedWork.Observe(DownloadAsync());
    }

    private void CloseOnce(string? result)
    {
        if (closing)
        {
            return;
        }
        closing = true;
        Close(result);
    }

    private async Task DownloadAsync()
    {
        if (closing)
        {
            return;
        }
        retry.IsVisible = false;
        problem.IsVisible = false;
        bar.IsVisible = true;
        bar.IsIndeterminate = true;
        bar.Value = 0;
        using CancellationTokenSource cts = new();
        running = cts;
        try
        {
            LanguageServerSpec spec = LanguageServerCatalogue.For(language);
            if (language == "kotlin" && (expiredHome is not null || spec.MirrorRoot is null))
            {
                summary.Text = spec.Name;
                details.Text = "Checking for the latest release…";
                try
                {
                    spec = await LanguageServerCatalogue.LatestKotlinAsync(LanguageServerDownloads.Http, expiredHome, cancel: cts.Token);
                }
                catch (LanguageServerDownloadFailed) when (expiredHome is null)
                {
                    // First installs can still use the pinned download when GitHub is unreachable.
                }
            }
            cts.Token.ThrowIfCancellationRequested();
            summary.Text = $"Downloading {spec.Name} {spec.Version} from {spec.ArchiveUri.Host} into {LanguageServerDownloader.TargetOf(spec)}.";
            details.Text = $"Starting download of {spec.FileName}…";
            Progress<LanguageServerDownloadProgress> progress = new(p =>
            {
                if (closing)
                {
                    return;
                }
                bar.IsIndeterminate = p.Total <= 0 || p.Stage != "Downloading";
                bar.Value = p.Total > 0 ? p.Received * 100.0 / p.Total : 0;
                details.Text = p.Stage == "Downloading" && p.Total > 0
                    ? string.Create(CultureInfo.CurrentCulture, $"Downloading {spec.FileName}: {p.Received / (1024 * 1024)} of {p.Total / (1024 * 1024)} MB")
                    : $"{p.Stage} {spec.FileName}…";
            });
            string home = await LanguageServerDownloads.Downloader().DownloadAsync(spec, progress, cts.Token);
            CloseOnce(home);
        }
        catch (OperationCanceledException)
        {
            CloseOnce(null);
        }
        catch (LanguageServerDownloadFailed failed)
        {
            if (!closing)
            {
                ShowProblem(failed.Message);
                retry.IsVisible = true;
            }
        }
        finally
        {
            if (ReferenceEquals(running, cts))
            {
                running = null;
            }
            if (!closing)
            {
                bar.IsVisible = false;
            }
        }
    }

    private void ShowProblem(string text)
    {
        problem.Text = text;
        problem.IsVisible = true;
    }
}
