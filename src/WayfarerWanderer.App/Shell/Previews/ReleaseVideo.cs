using System.Security.Cryptography;
using Passenger.Core;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>The digest is added to the bundled manifest only for available frame strips.</summary>
internal static class ReleaseVideo
{
    private const int Limit = 1024 * 1024;
    private static readonly HttpClient Client = OutboundHttp.Client(ReleaseFeed.ShortTimeout, Limit, followsRedirects: false);

    internal static Func<CancellationToken, Task<byte[]>>? Source(string version, string? video, string? digest)
    {
        if (video is not ("git-history.mp4" or "base-symbols.mp4") ||
            !Version.TryParse(version, out Version? parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            parsed.ToString() != version || digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit))
        {
            return null;
        }
        Uri url = new($"{ReleaseFeed.GitHubReleases}/download/v{version}/{video[..^4]}.frames.webp");
        return cancel => DownloadAsync(url, digest, cancel);
    }

    private static async Task<byte[]> DownloadAsync(Uri url, string digest, CancellationToken cancel)
    {
        using HttpResponseMessage response = await Client.GetAsync(url, cancel).ConfigureAwait(false);
        byte[] bytes;
        if (response.StatusCode == System.Net.HttpStatusCode.Found &&
            response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
                IsDefaultPort: true, UserInfo.Length: 0 } asset)
        {
            using HttpResponseMessage redirected = await Client.GetAsync(asset, cancel).ConfigureAwait(false);
            bytes = await ReadAsync(redirected, cancel).ConfigureAwait(false);
        }
        else
        {
            bytes = await ReadAsync(response, cancel).ConfigureAwait(false);
        }
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Unexpected release video");
        }
        return bytes;

        static async Task<byte[]> ReadAsync(HttpResponseMessage result, CancellationToken token) =>
            await result.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }
}
