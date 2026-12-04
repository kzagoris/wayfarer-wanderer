using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Prompted one-click download banner for missing Eclipse JDT LS and JetBrains kotlin-lsp.</summary>
[Collection(JvmTrustCollection.Name)]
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
            Assert.False(window.Notices.Shows(window.LanguageServerBanner));

            window.NoteMissingLanguageServer("java");
            window.NoteMissingLanguageServer("kotlin");

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.True(window.Notices.Shows(window.LanguageServerBanner));
            Assert.Equal(["java", "kotlin"], window.MissingLanguageServerList);
            Assert.Contains("Eclipse JDT LS", window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.Contains("+1 more", window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.Equal("Download Eclipse JDT LS", window.DownloadLanguageServerButton.Content);

            List<string> downloaded = [];
            window.DownloadLanguageServer = (language, expiredHome) =>
            {
                Assert.Null(expiredHome);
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
    public void ClosingTheCardKeepsTheNoticeCountedUntilItIsReopenedOrSettled()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.NoteMissingLanguageServer("java");
            Assert.Equal(0, window.Notices.ClosedCount);

            window.Notices.Close(window.LanguageServerBanner);
            Assert.False(window.Notices.Shows(window.LanguageServerBanner));
            Assert.Equal(["java"], window.MissingLanguageServerList);
            Assert.Equal(1, window.Notices.ClosedCount);

            window.Notices.Reopen();
            Assert.True(window.Notices.Shows(window.LanguageServerBanner));
            Assert.Equal(0, window.Notices.ClosedCount);

            window.Notices.Close(window.LanguageServerBanner);
            window.ClearMissingLanguageServer("java");
            Assert.Equal(0, window.Notices.ClosedCount);

            // Coming back after it was settled, the notice shows its card again.
            window.NoteMissingLanguageServer("java");
            Assert.True(window.Notices.Shows(window.LanguageServerBanner));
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
            window.DownloadLanguageServer = (_, _) => Task.FromResult<string?>(null);

            await window.DownloadMissingLanguageServerAsync();

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Equal(["java"], window.MissingLanguageServerList);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ExpiredKotlinServerOffersUpdateAndPassesTheFailedInstallToTheDownloader()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string home = Path.Combine(KotlinServerInstalls.Folder, "271.2085.0");
            window.NoteExpiredKotlinLanguageServer(new KotlinLanguageServerExpiredException(home, new EndOfStreamException()));

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Contains("expired", window.LanguageServerBannerText.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Update JetBrains kotlin-lsp", window.DownloadLanguageServerButton.Content);
            window.DownloadLanguageServer = (language, expiredHome) =>
            {
                Assert.Equal("kotlin", language);
                Assert.Equal(home, expiredHome);
                return Task.FromResult<string?>(null);
            };

            await window.DownloadMissingLanguageServerAsync();
            Assert.True(window.LanguageServerBanner.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CompletionKeepsAnExpiredOverrideStopped()
    {
        if (OperatingSystem.IsWindows()) return;
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("idea/course");
        string overrideHome = Path.Combine(root, "preview");
        string launcher = KotlinServerInstalls.Launcher(overrideHome);
        string? previous = Environment.GetEnvironmentVariable(KotlinServerInstalls.Variable);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
            File.WriteAllText(launcher, """
                #!/bin/sh
                echo started >> kotlin-launches
                printf '%s\n' 'This build of intellij-server has expired.' 'Please download a new build.' >&2
                exit 7
                """ + "\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(KotlinServerInstalls.Variable, overrideHome + Path.DirectorySeparatorChar);
            WorkspaceTrust.Trust(root);
            await window.OpenWorkspaceAsync(root, cancel);
            string source = Path.Combine(root, "src", "Probe.kt");
            File.WriteAllText(source, "fun probe() = Unit\n");
            window.OpenSource(source);

            Assert.True(window.Actions.TryExecute("app.jvm.complete"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (window.LanguageShown != "Kotlin · Expired")
                await Task.Delay(20, timeout.Token);

            Assert.True(window.LanguageServerBanner.IsVisible);
            Assert.Contains(KotlinServerInstalls.Variable, window.LanguageServerBannerText.Text, StringComparison.Ordinal);
            Assert.False(window.DownloadLanguageServerButton.IsVisible);
            window.DismissMissingLanguageServer();
            Assert.True(window.Actions.TryExecute("app.jvm.complete"));
            Assert.Equal("Kotlin · Expired", window.LanguageShown);
            Assert.Equal(["started"], File.ReadAllLines(Path.Combine(root, "kotlin-launches")));
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable(KotlinServerInstalls.Variable, previous);
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }
}
