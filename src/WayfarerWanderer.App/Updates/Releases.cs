// From Passenger 494009d7 src/Passenger.App/Updates/Releases.cs, MIT (notices/Passenger/LICENSE): Wayfarer's feed and
// asset names; a release's notes asked of the feed for What's New where the build carries none (NotesAsync).
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.App.Updates;
using WayfarerWanderer.App.Shell;

/// <summary>Where Wayfarer asks for its releases, GitHub's API's list of them unless <c>WAYFARER_RELEASES</c> names
/// another, and how long it waits for the answer.</summary>
public sealed record ReleaseFeed(Uri Listing, TimeSpan Timeout)
{
    public const string Variable = "WAYFARER_RELEASES";

    /// <summary>GitHub's list of the releases, newest first, a page of the newest 30.</summary>
    public static readonly Uri GitHub = new("https://api.github.com/repos/kzagoris/wayfarer-wanderer/releases");

    /// <summary>The releases page, for a release that names neither its own page nor a download for this system.</summary>
    public static readonly Uri GitHubReleases = new("https://github.com/kzagoris/wayfarer-wanderer/releases");

    /// <summary>Long enough for GitHub over a slow line, short enough that a network that swallows the request costs
    /// nothing a person waits on.</summary>
    public static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Where a release's files download from, each under its tag (v0.2.0/SHA256SUMS): GitHub's for GitHub's feed,
    /// else the same path on the feed's own host.</summary>
    public Uri Downloads => Listing == GitHub ? new Uri("https://github.com/kzagoris/wayfarer-wanderer/releases/download/") : new Uri(Listing, "/kzagoris/wayfarer-wanderer/releases/download/");

    /// <summary>GitHub's, or the one <c>WAYFARER_RELEASES</c> names (<see cref="EnvironmentValues.Address(string, string)"/>).</summary>
    public static ReleaseFeed Default =>
        new(EnvironmentValues.Address(Variable, "of the releases as GitHub's API lists them") ?? GitHub, ShortTimeout);
}

/// <summary>A release newer than the running Wayfarer: its version ("0.2.0"), its tag ("v0.2.0"), and what its link
/// opens, this system's download when the release has it, else the release's page.</summary>
public sealed record LatestRelease(string Version, string Tag, Uri Link, string? Asset)
{
    public bool SecurityUpdate { get; init; }

    /// <summary>The release's page on GitHub, its notes.</summary>
    public Uri Page { get; init; } = ReleaseFeed.GitHubReleases;

    /// <summary>Every file the release carries that downloads over http or https, by name: what an update downloads.</summary>
    public IReadOnlyList<ReleaseFile> Files { get; init; } = [];

    /// <summary>The file the release carries by this name, or null.</summary>
    public ReleaseFile? File(string name) => Files.FirstOrDefault(f => f.Name == name);
}

/// <summary>A file a release carries: its name, where it downloads from, and its size as GitHub gives it.</summary>
public sealed record ReleaseFile(string Name, Uri Url, long Size);

/// <summary>What asking for the latest release came to, with a line for the IDE's log.</summary>
public abstract record ReleaseAnswer(string Said)
{
    /// <summary>A release newer than the running one, offered.</summary>
    public sealed record Newer(LatestRelease Release, string Said) : ReleaseAnswer(Said);

    /// <summary>Nothing newer to offer: the latest is this version or an older one, a pre-release or a draft, or there is
    /// no release at all.</summary>
    public sealed record Current(string Said) : ReleaseAnswer(Said);

    /// <summary>The question went unanswered or its answer did not read: no network, a refusal, an error, no answer in
    /// time.</summary>
    public sealed record Failed(string Reason, string Said) : ReleaseAnswer(Said);
}

/// <summary>Asks GitHub's list of releases, one GET as <see cref="OutboundHttp"/> makes it with the API's media type added:
/// no token. The newest release listed by its version is the latest; pre-releases and drafts are never offered, whether
/// GitHub marks them so or their tag carries a pre-release label, and say nothing of security.</summary>
public static partial class Releases
{
    /// <summary>The feed's own timeout, or a download's stall, is the one that applies.</summary>
    private static readonly HttpClient Http = OutboundHttp.Client(System.Threading.Timeout.InfiniteTimeSpan, most: 4 * 1024 * 1024);

    /// <summary>The most the list may be: a release's notes and downloads are some tens of kilobytes, so a page of 30 a
    /// few megabytes at most, and anything far past that is no list of Wayfarer's releases.</summary>
    private const long ListingLimit = 8 * 1024 * 1024;

    private const string GitHubJson = "application/vnd.github+json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The download the release workflow names for this system and processor ("WayfarerWanderer-macos-arm64.dmg"), the
    /// same in every release, or null for one it builds none for: a portable copy's, its portable build
    /// (<see cref="ThisCopy.Data"/>). The system's processor, not the process's: x64 Wayfarer under Rosetta or Windows'
    /// emulation is offered the native build.</summary>
    public static string? ThisSystemsAsset() => ThisSystemsAsset(portable: ThisCopy.Data is not null);

    /// <summary>This system's download, the installed build's (an installer, a disk image, the archive install.sh installs,
    /// or the Linux AppImage) or the <paramref name="portable"/> one, which runs where it is unpacked: Windows' zip of the
    /// app's folder, macOS's zip of the app, and Linux's archive or AppImage, which are both.</summary>
    public static string? ThisSystemsAsset(bool portable) =>
        ThisSystemsAsset(portable, appImage: OperatingSystem.IsLinux() && ThisCopy.AppImage is not null);

    /// <inheritdoc cref="ThisSystemsAsset(bool)"/>
    public static string? ThisSystemsAsset(bool portable, bool appImage)
    {
        string? processor = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => null,
        };
        return processor is null ? null
            : OperatingSystem.IsMacOS() ? $"WayfarerWanderer-macos-{processor}.{(portable ? "zip" : "dmg")}"
            : OperatingSystem.IsWindows() ? (portable ? $"WayfarerWanderer-windows-{processor}-portable.zip" : $"WayfarerWanderer-windows-{processor}.exe")
            : OperatingSystem.IsLinux() ? $"WayfarerWanderer-linux-{processor}.{(appImage ? "AppImage" : "tar.gz")}"
            : null;
    }

    /// <summary>The latest release's download for this system and its own processor (<see cref="ThisSystemsAsset"/>), else
    /// the latest release's page.</summary>
    public static Uri ThisSystemsDownload => new(ReleaseFeed.GitHubReleases, ThisSystemsAsset() is { } asset ? $"releases/latest/download/{asset}" : "releases/latest");

    /// <summary>Asks the feed for its releases and compares the latest with <paramref name="running"/>, off the caller's
    /// thread. Never throws: a failure, the feed's timeout and <paramref name="cancel"/> included, is an answer.</summary>
    public static async Task<ReleaseAnswer> AskAsync(ReleaseFeed feed, string running, CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(feed.Timeout);
        try
        {
            string missing = $"{feed.Listing} has no releases (404 Not Found)";
            (byte[]? bytes, Words? said) = await OutboundHttp.ReadAsync(Http, feed.Listing, ListingLimit, Words.Verbatim("The list of releases"), Words.Verbatim(missing), GitHubJson, limit.Token).ConfigureAwait(false);
            string? why = said?.Shown;
            if (bytes is null)
            {
                return why == missing ? new ReleaseAnswer.Current(missing) : Failed(feed, why ?? "it gave no answer");
            }
            GitHubRelease[]? releases = JsonSerializer.Deserialize<GitHubRelease[]>(bytes, Json);
            return releases is null ? Failed(feed, "its answer is not a list of releases (null)") : Compare(releases, running);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return Failed(feed, FormattableString.Invariant($"no answer in {Durations.Said(feed.Timeout)}"));
        }
        catch (NotSupportedException error)
        {
            return Failed(feed, error.Message);
        }
        catch (JsonException error)
        {
            return Failed(feed, $"its answer is not a list of releases ({error.Message})");
        }
    }

    /// <summary>The notes GitHub's release of <paramref name="version"/> carries (its body, as the release workflow writes it
    /// from docs/releases), asked of the feed's list off the caller's thread; null with why where the feed did not answer or
    /// lists no such release. Never throws but for <paramref name="cancel"/>.</summary>
    public static async Task<(string? Notes, string? Why)> NotesAsync(ReleaseFeed feed, string version, CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(feed.Timeout);
        try
        {
            (byte[]? bytes, Words? said) = await OutboundHttp.ReadAsync(Http, feed.Listing, ListingLimit, Words.Verbatim("The list of releases"),
                Words.Verbatim($"{feed.Listing} has no releases (404 Not Found)"), GitHubJson, limit.Token).ConfigureAwait(false);
            if (bytes is null)
            {
                return (null, said?.Shown ?? "it gave no answer");
            }
            GitHubRelease[]? releases = JsonSerializer.Deserialize<GitHubRelease[]>(bytes, Json);
            GitHubRelease? release = releases?.FirstOrDefault(r => r is not null && !r.Draft
                && Tag().Match(r.TagName ?? string.Empty) is { Success: true } tag && tag.Groups["version"].Value == version && !tag.Groups["label"].Success);
            return release?.Body is { Length: > 0 } body ? (body, null) : (null, $"the releases listed have no notes of version {version}");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return (null, FormattableString.Invariant($"no answer in {Durations.Said(feed.Timeout)}"));
        }
        catch (Exception error) when (error is NotSupportedException or JsonException)
        {
            return (null, error.Message);
        }
    }

    /// <summary>The newest release listed, offered where it is newer than <paramref name="running"/>, a security update where
    /// any release after <paramref name="running"/> up to it is a security release, saying what the newest of those fixes.</summary>
    private static ReleaseAnswer Compare(IReadOnlyList<GitHubRelease?> listed, string running)
    {
        List<(GitHubRelease Release, string Version)> offered = [];
        foreach (GitHubRelease? listing in listed)
        {
            if (listing is not null && Offered(listing) is { } version)
            {
                offered.Add((listing, version));
            }
        }
        if (offered.Count == 0)
        {
            return new ReleaseAnswer.Current(listed.Count == 0 ? "no release is out"
                : $"no release listed is offered, each a draft, a pre-release or no version: {string.Join(", ", listed.Select(r => $"'{r?.TagName}'"))}");
        }
        offered = [.. offered.OrderByDescending(r => r.Version, VersionOrder.Instance)];
        (GitHubRelease release, string number) = offered[0];
        string tag = release.TagName!;
        if (VersionOrder.Instance.Compare(number, running) <= 0)
        {
            return new ReleaseAnswer.Current($"Wayfarer Wanderer {running} is up to date: the latest release is {tag}");
        }
        GitHubRelease? marked = null;
        foreach ((GitHubRelease newer, _) in offered.TakeWhile(r => VersionOrder.Instance.Compare(r.Version, running) > 0))
        {
            if (newer.Body is { } body && body.Contains("<!-- Security release -->", StringComparison.Ordinal))
            {
                marked = newer;
                break;
            }
        }
        string? asset = ThisSystemsAsset();
        ReleaseFile[] files = [.. (release.Assets ?? []).Select(a => a.Name is { Length: > 0 } name && WebAddress.Of(a.BrowserDownloadUrl) is { } url
            ? new ReleaseFile(name, url, a.Size) : null).OfType<ReleaseFile>()];
        Uri? download = files.FirstOrDefault(f => f.Name == asset)?.Url;
        Uri page = WebAddress.Of(release.HtmlUrl) ?? ReleaseFeed.GitHubReleases;
        Uri link = download ?? page;
        string security = marked is not { } by ? string.Empty
            : by == release ? ", a security release"
            : $", a security update as {by.TagName} is a security release";
        return new ReleaseAnswer.Newer(new LatestRelease(number, tag, link, download is null ? null : asset) { Page = page, Files = files, SecurityUpdate = marked is not null },
            $"Wayfarer Wanderer {number} is out ({tag}; this is {running}){security}: {link}");
    }

    /// <summary>A release's version where it may be offered, a release that is neither a draft nor a pre-release by GitHub's
    /// mark or its tag's label; null for any other.</summary>
    private static string? Offered(GitHubRelease release) =>
        !release.Draft && !release.Prerelease && Tag().Match(release.TagName ?? string.Empty) is { Success: true } version && !version.Groups["label"].Success
            ? version.Groups["version"].Value
            : null;

    private static ReleaseAnswer.Failed Failed(ReleaseFeed feed, string reason) =>
        new(reason, $"could not ask {feed.Listing} for the latest release: {reason}");

    /// <summary>A release's tag: a version of two to four numbers, a v before it or not, a pre-release label and build
    /// metadata after it or not.</summary>
    [GeneratedRegex(@"^[vV]?(?<version>\d+(?:\.\d+){1,3})(?<label>-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex Tag();

    /// <summary>What Wayfarer reads of GitHub's release: its tag and page, whether it is a draft or a pre-release, its
    /// downloads by name, and its notes.</summary>
    private sealed record GitHubRelease(string? TagName, string? HtmlUrl, bool Draft, bool Prerelease, GitHubAsset[]? Assets, string? Body);

    private sealed record GitHubAsset(string? Name, string? BrowserDownloadUrl, long Size);
}
