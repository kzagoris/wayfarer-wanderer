using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The missing-language-server banner: when Eclipse JDT LS (Java) or JetBrains kotlin-lsp (Kotlin) is not
/// installed, prompts the user with a one-click download and starts the server as soon as it finishes.</summary>
public sealed partial class EditorWindow
{
    private readonly List<string> missingLanguageServers = [];
    private readonly HashSet<string> dismissedLanguageServers = new(StringComparer.Ordinal);

    public Border LanguageServerBanner { get; private set; } = null!;

    public TextBlock LanguageServerBannerText { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public Button DownloadLanguageServerButton { get; } = new() { Content = "Download" };

    public Button DismissLanguageServerButton { get; } = new() { Content = "Dismiss" };

    /// <summary>Languages whose server was needed in this session and not found, in prompt order.</summary>
    public IReadOnlyList<string> MissingLanguageServerList => missingLanguageServers;

    /// <summary>Downloads a missing language server and returns its installed directory, or null when cancelled;
    /// opens <see cref="LanguageServerDownloadDialog"/> unless a test sets another.</summary>
    public Func<string, Task<string?>> DownloadLanguageServer { get; set; } = null!;

    private Control MissingLanguageServerBanner()
    {
        DownloadLanguageServer = language => new LanguageServerDownloadDialog(language).ShowDialog<string?>(this);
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

    private void ClearMissingLanguageServers()
    {
        missingLanguageServers.Clear();
        dismissedLanguageServers.Clear();
        RefreshLanguageServerBanner();
    }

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
        LanguageServerBannerText.Text = $"{langLabel} code intelligence needs {server}, which was not found.{more}";
        DownloadLanguageServerButton.Content = $"Download {server}";
        LanguageServerBanner.IsVisible = true;
    }

    /// <summary>One-click download for the first missing language server, then starts it in this session.</summary>
    public async Task DownloadMissingLanguageServerAsync()
    {
        if (missingLanguageServers.Count == 0)
        {
            return;
        }
        string language = missingLanguageServers[0];
        ProjectSession? session = Session;
        if (await DownloadLanguageServer(language) is null)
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
