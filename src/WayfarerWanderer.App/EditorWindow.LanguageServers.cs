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

    public Border LanguageServerBanner { get; private set; } = null!;

    public TextBlock LanguageServerBannerText { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public Button DownloadLanguageServerButton { get; } = new() { Content = "Download" };

    public Button DismissLanguageServerButton { get; } = new() { Content = "Dismiss" };

    /// <summary>Languages whose server was needed in this session and not found, in prompt order.</summary>
    public IReadOnlyList<string> MissingLanguageServerList => missingLanguageServers;

    /// <summary>Downloads a language server, given the home of the expired build if any, and returns its installed
    /// directory or null when cancelled.
    /// Opens <see cref="LanguageServerDownloadDialog"/> unless a test sets another.</summary>
    public Func<string, string?, Task<string?>> DownloadLanguageServer { get; set; } = null!;

    private Control MissingLanguageServerBanner()
    {
        DownloadLanguageServer = (language, expiredHome) =>
            new LanguageServerDownloadDialog(language, expiredHome).ShowDialog<string?>(this);
        DownloadLanguageServerButton.Click += (_, _) => UnawaitedWork.Observe(DownloadMissingLanguageServerAsync());
        DismissLanguageServerButton.Click += (_, _) => DismissMissingLanguageServer();
        Grid row = new()
        {
            ColumnDefinitions = new("*,Auto,Auto"),
            ColumnSpacing = 8,
            Children = { LanguageServerBannerText, DownloadLanguageServerButton, DismissLanguageServerButton },
        };
        Grid.SetColumn(LanguageServerBannerText, 0);
        Grid.SetColumn(DownloadLanguageServerButton, 1);
        Grid.SetColumn(DismissLanguageServerButton, 2);
        DownloadLanguageServerButton.VerticalAlignment = VerticalAlignment.Center;
        DismissLanguageServerButton.VerticalAlignment = VerticalAlignment.Center;
        LanguageServerBanner = new Border
        {
            IsVisible = false,
            Padding = new(8),
            Child = row,
        };
        LanguageServerBanner.Bind(Border.BackgroundProperty, LanguageServerBanner.GetResourceObservable(TokenKeys.Banner));
        DockPanel.SetDock(LanguageServerBanner, Dock.Top);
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
        if (expiredHome is not null)
        {
            string instruction = manual ? $" Update the installation at {expiredHome} or unset {KotlinServerInstalls.Variable}, then reopen Wayfarer." : "";
            LanguageServerBannerText.Text = $"The installed {server} build has expired.{instruction}{more}";
        }
        else
        {
            LanguageServerBannerText.Text = $"{langLabel} code intelligence needs {server}, which was not found.{more}";
        }
        DownloadLanguageServerButton.Content = expiredHome is null ? $"Download {server}" : $"Update {server}";
        DownloadLanguageServerButton.IsVisible = !manual;
        LanguageServerBanner.IsVisible = true;
    }

    /// <summary>Downloads the first missing or expired server, then starts it in this session.</summary>
    public async Task DownloadMissingLanguageServerAsync()
    {
        if (missingLanguageServers.Count == 0)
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
        if (await DownloadLanguageServer(language, expiredHome) is null || Session != session)
        {
            return;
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
        missingLanguageServers.RemoveAt(0);
        dismissedLanguageServers.Add(language);
        RefreshLanguageServerBanner();
    }
}
