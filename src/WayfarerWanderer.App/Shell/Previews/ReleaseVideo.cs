using System.Security.Cryptography;
using Passenger.Core;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>The digest is added to the bundled manifest only for available frame strips.</summary>
internal sealed class ReleaseVideo(HttpClient client)
{
    private const int Limit = 1024 * 1024;
    private static readonly ReleaseVideo Shared = new(OutboundHttp.Client(ReleaseFeed.ShortTimeout, Limit, followsRedirects: false));
    private readonly Dictionary<string, byte[]> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    internal static Func<CancellationToken, Task<byte[]>>? Source(string version, string? video, string? digest) =>
        Shared.Resolve(version, video, digest);

    internal Func<CancellationToken, Task<byte[]>>? Resolve(string version, string? video, string? digest)
    {
        if (video is not ("git-history.mp4" or "base-symbols.mp4" or "db-deck.mp4" or "containers.mp4") ||
            !Version.TryParse(version, out Version? parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            parsed.ToString() != version || digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit))
        {
            return null;
        }
        Uri url = new($"{ReleaseFeed.GitHubReleases}/download/v{version}/{video[..^4]}.frames.webp");
        return cancel => DownloadAsync(url, digest, cancel);
    }

    private async Task<byte[]> DownloadAsync(Uri url, string digest, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (cache.TryGetValue(digest, out byte[]? cached))
            {
                return cached;
            }
        }
        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        byte[] bytes;
        if (response.StatusCode == System.Net.HttpStatusCode.Found &&
            response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
                IsDefaultPort: true, UserInfo.Length: 0 } asset)
        {
            using HttpResponseMessage redirected = await client.GetAsync(asset, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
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
        cancel.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (cache.Count == 3 && !cache.ContainsKey(digest))
            {
                cache.Remove(cache.Keys.First());
            }
            cache[digest] = bytes;
        }
        return bytes;

        static async Task<byte[]> ReadAsync(HttpResponseMessage result, CancellationToken token)
        {
            HttpContent content = result.EnsureSuccessStatusCode().Content;
            if (content.Headers.ContentLength is > Limit)
            {
                throw new InvalidDataException();
            }
            using Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await Streams.BoundedAsync(stream, Limit, token).ConfigureAwait(false) ?? throw new InvalidDataException();
        }
    }
}
