using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>Prompted one-click download banner for missing Eclipse JDT LS and JetBrains kotlin-lsp.</summary>
public class MissingLanguageServerBannerTests
{
    [AvaloniaFact]
    public async Task MissingJavaAndKotlinServersPromptOneClickDownloadAndAdvance()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.False(window.LanguageServerBanner.IsVisible);
            Grid layout = Assert.IsType<Grid>(window.LanguageServerBanner.Child);
            Assert.Equal(3, layout.ColumnDefinitions.Count);
            Assert.True(layout.ColumnDefinitions[0].Width.IsStar);

            window.NoteMissingLanguageServer("java");
            window.NoteMissingLanguageServer("kotlin");

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Equal(["java", "kotlin"], window.MissingLanguageServerList);
            Assert.Contains("Eclipse JDT LS", window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.Contains("+1 more", window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.Equal("Download Eclipse JDT LS", window.DownloadLanguageServerButton.Content);

            List<string> downloaded = [];
            window.DownloadLanguageServer = language =>
            {
                downloaded.Add(language);
                return Task.FromResult<string?>("/fake/" + language);
            };

            await window.DownloadMissingLanguageServerAsync();
            Assert.Equal(["java"], downloaded);
            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Equal(["kotlin"], window.MissingLanguageServerList);
            Assert.Contains("JetBrains kotlin-lsp", window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.Equal("Download JetBrains kotlin-lsp", window.DownloadLanguageServerButton.Content);

            window.DismissMissingLanguageServer();
            Assert.False(window.LanguageServerBanner.IsVisible);
            Assert.Empty(window.MissingLanguageServerList);

            // Re-noting a dismissed language in the same session keeps the banner hidden.
            window.NoteMissingLanguageServer("kotlin");
            Assert.False(window.LanguageServerBanner.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ClearingMissingServerWhenInstalledExternallyAdvancesOrHidesBanner()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.NoteMissingLanguageServer("java");
            window.NoteMissingLanguageServer("kotlin");
            Assert.Equal(["java", "kotlin"], window.MissingLanguageServerList);

            window.ClearMissingLanguageServer("java");
            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Equal(["kotlin"], window.MissingLanguageServerList);

            window.ClearMissingLanguageServer("kotlin");
            Assert.False(window.LanguageServerBanner.IsVisible);
            Assert.Empty(window.MissingLanguageServerList);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CancellingDownloadKeepsBannerVisible()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.NoteMissingLanguageServer("java");
            window.DownloadLanguageServer = _ => Task.FromResult<string?>(null);

            await window.DownloadMissingLanguageServerAsync();

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Equal(["java"], window.MissingLanguageServerList);
        }
        finally
        {
            window.Close();
        }
    }
}
