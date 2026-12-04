using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

internal static class LanguageServerDownloads
{
    private static readonly Lazy<HttpClient> Client = new(LanguageServerDownloader.CreateHttpClient);

    internal static async Task<string?> InstallAsync(string language, string? expiredHome,
        IProgress<LanguageServerDownloadProgress> progress, CancellationToken cancel)
    {
        LanguageServerSpec spec = LanguageServerCatalogue.For(language);
        if (language == "kotlin" && (expiredHome is not null || spec.MirrorRoot is null))
        {
            progress.Report(new(0, 0, "Checking for the latest release"));
            try
            {
                spec = await LanguageServerCatalogue.LatestKotlinAsync(Client.Value, expiredHome, cancel: cancel);
            }
            catch (LanguageServerDownloadFailed) when (expiredHome is null)
            {
                // A first install can use the pinned version if the release lookup fails.
            }
        }
        return await new LanguageServerDownloader(Client.Value).DownloadAsync(spec, progress, cancel);
    }
}
