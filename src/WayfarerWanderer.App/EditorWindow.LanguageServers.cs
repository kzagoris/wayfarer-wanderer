using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Offers to install missing language servers and to replace an expired JetBrains kotlin-lsp build.</summary>
public sealed partial class EditorWindow
{
    private readonly List<string> missingLanguageServers = [];
    private readonly HashSet<string> dismissedLanguageServers = new(StringComparer.Ordinal);
    private KotlinLanguageServerExpiredException? expiredKotlinServer;

    private CancellationTokenSource? serverDownload;
    private string? downloadingLanguage;
    private string? downloadStage;
    private string? downloadFailure;
    private readonly Button cancelServerDownload = new() { Content = "Cancel" };

    public Border LanguageServerBanner { get; private set; } = null!;

    public TextBlock LanguageServerBannerText { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public Button DownloadLanguageServerButton { get; } = new() { Content = "Download" };

    public Button DismissLanguageServerButton { get; } = new() { Content = "Dismiss" };

    /// <summary>Languages whose server was needed in this session and not found, in prompt order.</summary>
    public IReadOnlyList<string> MissingLanguageServerList => missingLanguageServers;

    public Func<string, string?, IProgress<LanguageServerDownloadProgress>, CancellationToken, Task<string?>> DownloadLanguageServer
        { get; set; } = LanguageServerDownloads.InstallAsync;

    private Control MissingLanguageServerBanner()
    {
        cancelServerDownload.Click += (_, _) => serverDownload?.Cancel();
        DownloadLanguageServerButton.Click += (_, _) => UnawaitedWork.Observe(DownloadMissingLanguageServerAsync());
        DismissLanguageServerButton.Click += (_, _) => DismissMissingLanguageServer();
        LanguageServerBanner = new Border
        {
            IsVisible = false,
            Child = NoticeStack.Body(LanguageServerBannerText, DownloadLanguageServerButton, cancelServerDownload, DismissLanguageServerButton),
        };
        return LanguageServerBanner;
    }

    public void NoteMissingLanguageServer(string language)
    {
        if (dismissedLanguageServers.Contains(language))
        {
            return;
        }
        if (!missingLanguageServers.Contains(language, StringComparer.Ordinal))
        {
            missingLanguageServers.Add(language);
        }
        RefreshLanguageServerBanner();
        ShowLanguage();
    }

    public void ClearMissingLanguageServer(string language)
    {
        if (missingLanguageServers.FirstOrDefault() == language) downloadFailure = null;
        bool removed = missingLanguageServers.Remove(language);
        dismissedLanguageServers.Remove(language);
        if (removed)
        {
            RefreshLanguageServerBanner();
            ShowLanguage();
        }
    }

    public void NoteExpiredKotlinLanguageServer(KotlinLanguageServerExpiredException expired)
    {
        expiredKotlinServer = expired;
        NoteMissingLanguageServer("kotlin");
    }

    private void ClearMissingLanguageServers()
    {
        downloadFailure = null;
        downloadingLanguage = null;
        missingLanguageServers.Clear();
        dismissedLanguageServers.Clear();
        expiredKotlinServer = null;
        RefreshLanguageServerBanner();
    }

    private static bool KotlinUpdateNeedsManualInstall(string home) =>
        KotlinServerInstalls.OverrideHome() is { } configured && PathNames.Same(configured, home);

    private void RefreshLanguageServerBanner()
    {
        if (LanguageServerBanner is null)
        {
            return;
        }
        if (missingLanguageServers.Count == 0)
        {
            LanguageServerBannerText.Text = string.Empty;
            LanguageServerBanner.IsVisible = false;
            return;
        }
        string first = missingLanguageServers[0];
        string server = LanguageServerCatalogue.DisplayName(first);
        string langLabel = first == "kotlin" ? "Kotlin" : "Java";
        string more = missingLanguageServers.Count > 1 ? $" (+{missingLanguageServers.Count - 1} more)" : string.Empty;
        string? expiredHome = first == "kotlin" ? expiredKotlinServer?.Home : null;
        bool manual = expiredHome is not null && KotlinUpdateNeedsManualInstall(expiredHome);
        bool running = downloadingLanguage == first;
        if (running)
        {
            LanguageServerBannerText.Text = downloadStage;
        }
        else if (downloadFailure is not null)
        {
            LanguageServerBannerText.Text = downloadFailure;
        }
        else if (expiredHome is not null)
        {
            string instruction = manual ? $" Update the installation at {expiredHome} or unset {KotlinServerInstalls.Variable}, then reopen Wayfarer." : "";
            LanguageServerBannerText.Text = $"The installed {server} build has expired.{instruction}{more}";
        }
        else
        {
            LanguageServerBannerText.Text = $"{langLabel} code intelligence needs {server}, which was not found.{more}";
        }
        DownloadLanguageServerButton.Content = downloadFailure is not null ? "Retry" : expiredHome is null ? $"Download {server}" : $"Update {server}";
        DownloadLanguageServerButton.IsVisible = !manual && !running;
        DownloadLanguageServerButton.IsEnabled = serverDownload is null;
        cancelServerDownload.IsVisible = running;
        DismissLanguageServerButton.IsVisible = !running;
        LanguageServerBanner.IsVisible = true;
    }

    /// <summary>Downloads the first missing or expired server, then starts it in this session.</summary>
    public async Task DownloadMissingLanguageServerAsync()
    {
        if (missingLanguageServers.Count == 0 || serverDownload is not null)
        {
            return;
        }
        string language = missingLanguageServers[0];
        ProjectSession? session = Session;
        string? expiredHome = language == "kotlin" ? expiredKotlinServer?.Home : null;
        if (expiredHome is not null && KotlinUpdateNeedsManualInstall(expiredHome))
        {
            return;
        }
        string name = LanguageServerCatalogue.DisplayName(language);
        downloadStage = $"Preparing {name}…";
        using Working? work = Actions.Registry.Work.Begin("app.language-server-download", downloadStage);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(
            semanticLifetime.Token, work?.Stopping ?? CancellationToken.None);
        serverDownload = request;
        downloadingLanguage = language;
        downloadFailure = null;
        RefreshLanguageServerBanner();
        Editor.Focus();
        var progress = new Progress<LanguageServerDownloadProgress>(step =>
        {
            if (serverDownload != request || request.IsCancellationRequested) return;
            const int megabyte = 1024 * 1024;
            downloadStage = step.Stage == "Downloading" && step.Total > 0
                ? $"Downloading {name} · {step.Received / megabyte} of {step.Total / megabyte} MB"
                : $"{step.Stage} · {name}…";
            work?.Say(downloadStage);
            RefreshLanguageServerBanner();
        });
        try
        {
            string? home = await DownloadLanguageServer(language, expiredHome, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (Session != session) return;
            if (home is null)
            {
                work?.Tell(false, $"Download of {name} cancelled.");
                return;
            }
            work?.Tell(true, $"Installed {name}.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (downloadingLanguage == language) work?.Tell(false, $"Download of {name} cancelled.");
            return;
        }
        catch (LanguageServerDownloadFailed error)
        {
            if (!request.IsCancellationRequested && missingLanguageServers.FirstOrDefault() == language)
            {
                downloadFailure = error.Message;
                work?.Tell(false, $"Download of {name} failed.");
            }
            return;
        }
        finally
        {
            serverDownload = null;
            downloadingLanguage = null;
            RefreshLanguageServerBanner();
        }
        missingLanguageServers.Remove(language);
        RefreshLanguageServerBanner();
        ShowLanguage();
        if (session is not null && Session == session && session.IsTrusted && session.Snapshot is not null)
        {
            StartLanguageServerAfterInstall(language);
        }
    }

    public void DismissMissingLanguageServer()
    {
        if (missingLanguageServers.Count == 0)
        {
            return;
        }
        string language = missingLanguageServers[0];
        if (downloadingLanguage == language) return;
        downloadFailure = null;
        missingLanguageServers.RemoveAt(0);
        dismissedLanguageServers.Add(language);
        RefreshLanguageServerBanner();
    }
}
