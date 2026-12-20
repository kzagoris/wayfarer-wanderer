// From Passenger 929484b25 src/Passenger.App/Updates/Releases.cs, MIT (notices/Passenger/LICENSE): Wayfarer's feed,
// manifest and asset names, English literals; a release's notes asked of the feed for What's New where the build carries
// none (NotesAsync).
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.App.Updates;
using WayfarerWanderer.App.Shell;

/// <summary>Where Wayfarer asks for its releases, GitHub's unless <c>WAYFARER_RELEASES</c> names another host: the latest
/// release's manifest first (<see cref="Latest"/>), GitHub's API list of releases where the manifest cannot be read
/// (<see cref="Listing"/>), and how long a check waits for its answers.</summary>
public sealed record ReleaseFeed(Uri Listing, TimeSpan Timeout)
{
    public const string Variable = "WAYFARER_RELEASES";

    /// <summary>The manifest every release carries, naming the release, its files and the newest security release
    /// (tools/release-file.py).</summary>
    public const string OwnFile = "WayfarerWanderer-release.json";

    /// <summary>GitHub's list of the releases, newest first, a page of the newest 30.</summary>
    public static readonly Uri GitHub = new("https://api.github.com/repos/kzagoris/wayfarer-wanderer/releases");

    /// <summary>The releases page, for a release that names neither its own page nor a download for this system.</summary>
    public static readonly Uri GitHubReleases = new("https://github.com/kzagoris/wayfarer-wanderer/releases");

    /// <summary>Long enough for GitHub over a slow line, short enough that a network that swallows the request costs
    /// nothing a person waits on.</summary>
    public static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Where a release's files download from, each under its tag (v0.2.0/SHA256SUMS): GitHub's for GitHub's feed,
    /// else the same path on the feed's own host.</summary>
    public Uri Downloads => Listing == GitHub
        ? new Uri("https://github.com/kzagoris/wayfarer-wanderer/releases/download/")
        : new Uri(Listing, "/kzagoris/wayfarer-wanderer/releases/download/");

    /// <summary>The latest release's manifest, through GitHub's latest-release download link, which does not count against
    /// the GitHub API rate limit: GitHub's for GitHub's feed, else the same path on the feed's own host.</summary>
    public Uri Latest => Listing == GitHub
        ? new Uri(GitHubReleases, $"releases/latest/download/{OwnFile}")
        : new Uri(Listing, $"/kzagoris/wayfarer-wanderer/releases/latest/download/{OwnFile}");

    /// <summary>GitHub's, or the one <c>WAYFARER_RELEASES</c> names (<see cref="EnvironmentValues.Address(string, string)"/>).</summary>
    public static ReleaseFeed Default =>
        new(EnvironmentValues.Address(Variable, "of the releases as GitHub's API lists them") ?? GitHub, ShortTimeout);
}

/// <summary>A release newer than the running Wayfarer: its version ("0.2.0"), its tag ("v0.2.0"), and what its link
/// opens, this system's download when the release has it, else the release's page.</summary>
public sealed record LatestRelease(string Version, string Tag, Uri Link, string? Asset)
{
    /// <summary>What a security release after the running version up to this one fixes (<see cref="ReleaseNotes.SecurityOf"/>),
    /// empty when its notes have no Security section, or null when no security release sits in between.</summary>
    public string? Security { get; init; }

    /// <summary>Whether any release after the running version up to this one is a security release.</summary>
    public bool SecurityUpdate => Security is not null;

    /// <summary>The release's page on GitHub, its notes.</summary>
    public Uri Page { get; init; } = ReleaseFeed.GitHubReleases;

    /// <summary>Every file the release carries that downloads over http or https, by name: what an update downloads.</summary>
    public IReadOnlyList<ReleaseFile> Files { get; init; } = [];

    /// <summary>The file the release carries by this name, or null.</summary>
    public ReleaseFile? File(string name) => Files.FirstOrDefault(f => f.Name == name);
}

/// <summary>A file a release carries: its name, where it downloads from, and its size as reported by the release.</summary>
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

/// <summary>What a check came to, and what it keeps of GitHub's API release list for the next check.</summary>
public sealed record ReleaseCheck(ReleaseAnswer Answer, GitHubListing Kept);

/// <summary>What a check reads of the releases, from the manifest or GitHub's API list, whatever version runs: the newest
/// release offered (null where none is, <paramref name="Unoffered"/> saying why for the log) and the newest security release
/// up to it.</summary>
public sealed record ReleaseListing(ListedRelease? Latest, ListedSecurity? Security, string? Unoffered = null);

/// <summary>A release offered: its version ("0.2.0"), its tag ("v0.2.0"), its page and the files it carries.</summary>
public sealed record ListedRelease(string Version, string Tag, Uri Page, IReadOnlyList<ReleaseFile> Files);

/// <summary>A security release: its version, its tag and what it fixes (<see cref="ReleaseNotes.SecurityOf"/>).</summary>
public sealed record ListedSecurity(string Version, string Tag, string Fixes);

/// <summary>What a check keeps of GitHub's API list of releases across restarts: the list as last read and the ETag GitHub
/// gave it, sent on the next request so an unchanged list returns 304 Not Modified; and the earliest moment GitHub's API
/// may be asked again, before which no check contacts the API.</summary>
public sealed record GitHubListing(string? ETag = null, ReleaseListing? Read = null, DateTimeOffset? AskAfter = null)
{
    public static GitHubListing None { get; } = new();

    /// <summary>The longest a GitHub backoff is honoured: one day, matching the check interval; a longer kept wait indicates
    /// a clock set back since.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    /// <summary>The moment GitHub's API must not be asked before, when one still holds at <paramref name="now"/>.</summary>
    public DateTimeOffset? Holds(DateTimeOffset now) => AskAfter is { } after && after > now && after - now <= Longest ? after : null;
}

/// <summary>Finds the latest release: its manifest first (<see cref="ReleaseFeed.Latest"/>), read through GitHub's download
/// link, which does not count against the API rate limit; GitHub's API list of releases only where that manifest cannot be
/// read (a release published before the manifest existed, or an unreadable file), sending the stored ETag and honouring
/// <c>Retry-After</c> and rate-limit resets (<see cref="GitHubListing"/>). Each request is an unauthenticated GET through
/// <see cref="OutboundHttp"/>. Pre-releases and drafts are never offered, whether GitHub marks them so or their tag carries
/// a pre-release label, and say nothing of security.</summary>
public static partial class Releases
{
    /// <summary>The feed's own timeout, or a download's stall, is the one that applies.</summary>
    private static readonly HttpClient Http = OutboundHttp.Client(System.Threading.Timeout.InfiniteTimeSpan, most: 4 * 1024 * 1024);

    /// <summary>The most the API list may be: a release's notes and downloads are some tens of kilobytes, so a page of 30 a
    /// few megabytes at most, and anything far past that is no list of Wayfarer's releases.</summary>
    private const long ListingLimit = 8 * 1024 * 1024;

    /// <summary>The most a release's manifest may be: its file list and one release's notes, a few kilobytes.</summary>
    private const long OwnLimit = 1024 * 1024;

    /// <summary>The manifest format version this build reads.</summary>
    public const int OwnFormat = 1;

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

    /// <summary>User-facing reason shown when the GitHub API rate limit blocks a fallback check until <paramref name="until"/>.</summary>
    internal static string RateLimitedMessage(DateTimeOffset until) =>
        $"GitHub API rate limit reached for this network; try again after {Moments.Said(until)}";

    /// <summary>Asks the feed for the latest release and compares it with <paramref name="running"/>, off the caller's
    /// thread, consulting GitHub's API list only when the manifest cannot be read and as <paramref name="kept"/> allows on
    /// <paramref name="clock"/>'s time, returning what the check keeps for the next run. Never throws: a failure, the feed's
    /// timeout and <paramref name="cancel"/> included, is an answer.</summary>
    public static async Task<ReleaseCheck> AskAsync(ReleaseFeed feed, string running, GitHubListing? kept, TimeProvider clock, CancellationToken cancel)
    {
        GitHubListing state = kept ?? GitHubListing.None;
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(feed.Timeout);
        Uri asking = feed.Latest;
        try
        {
            OwnRead own = await ReadOwnAsync(feed, limit.Token).ConfigureAwait(false);
            if (own.Listing is { } listing)
            {
                return new(Compare(listing, running), state);
            }
            string why = own.Why ?? "it gave no answer";
            string unread = $"{feed.Latest} could not be read: {why}";
            if (state.Holds(clock.GetUtcNow()) is { } until)
            {
                string waits = RateLimitedMessage(until);
                return new(new ReleaseAnswer.Failed(own.Missing ? waits : $"{why}; {waits}",
                    $"did not ask {feed.Listing} for the latest release, which GitHub asked not to before {Moments.Said(until)}, as {unread}"), state);
            }
            asking = feed.Listing;
            return await AskGitHubAsync(feed, running, state, clock, unread, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new(Failed(asking, FormattableString.Invariant($"no answer in {Durations.Said(feed.Timeout)}")), state);
        }
        catch (OperationCanceledException)
        {
            return new(Failed(asking, "the check was cancelled"), state);
        }
        catch (NotSupportedException error)
        {
            return new(Failed(asking, error.Message), state);
        }
    }

    /// <summary>The latest release's manifest, read and validated, or why not: <see cref="OwnRead.Missing"/> when the latest
    /// release carries none (published before the manifest, or no release at all).</summary>
    private static async Task<OwnRead> ReadOwnAsync(ReleaseFeed feed, CancellationToken cancel)
    {
        string missing = $"{feed.Latest} has no releases (404 Not Found)";
        (byte[]? bytes, Words? unread) = await OutboundHttp.ReadAsync(Http, feed.Latest, OwnLimit,
            Words.Verbatim(ReleaseFeed.OwnFile), Words.Verbatim(missing), cancel).ConfigureAwait(false);
        if (bytes is null)
        {
            string? why = unread?.Shown;
            return new(null, why ?? "it gave no answer", why == missing);
        }
        try
        {
            OwnRelease? read = JsonSerializer.Deserialize<OwnRelease>(bytes, Json);
            return read is null ? new(null, "its answer is not a list of releases (null)", false)
                : read.Format != OwnFormat ? new(null, $"its answer is not a list of releases (format {read.Format.ToString(CultureInfo.InvariantCulture)})", false)
                : Of(read, feed) is { } listing ? new(listing, null, false)
                : new(null, $"its answer is not a list of releases (tag '{read.Tag}')", false);
        }
        catch (JsonException error)
        {
            return new(null, $"its answer is not a list of releases ({error.Message})", false);
        }
    }

    /// <summary>The release a manifest names, its files downloading strictly under the feed's download root for its tag, and
    /// the newest security release up to it by its notes; null when its tag names no offered release.</summary>
    private static ReleaseListing? Of(OwnRelease read, ReleaseFeed feed)
    {
        if (read.Tag is not { } tag || Offered(tag) is not { } version)
        {
            return null;
        }
        ReleaseFile[] files = [.. (read.Files ?? [])
            .Select(file => file?.Name is { Length: > 0 } name && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0 && file.Size >= 0
                ? new ReleaseFile(name, new Uri(feed.Downloads, $"{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}"), file.Size)
                : null)
            .OfType<ReleaseFile>()];
        ListedSecurity? security = read.Security is { Tag: { } marked, Notes: { } notes } && Offered(marked) is { } number
            && VersionOrder.Instance.Compare(number, version) <= 0 && ReleaseNotes.SecurityOf(notes) is { } fixes
            ? new ListedSecurity(number, marked, fixes)
            : null;
        return new ReleaseListing(new ListedRelease(version, tag, new Uri(ReleaseFeed.GitHubReleases, $"releases/tag/{Uri.EscapeDataString(tag)}"), files), security);
    }

    /// <summary>Asks GitHub's API list of releases, sending the ETag of <paramref name="kept"/>, reading 304 Not Modified from
    /// what was kept, and persisting the ETag, parsed list, and next-allowed time. <paramref name="unread"/> records why the
    /// manifest was not read, for the log.</summary>
    private static async Task<ReleaseCheck> AskGitHubAsync(ReleaseFeed feed, string running, GitHubListing kept, TimeProvider clock, string unread, CancellationToken cancel)
    {
        string missing = $"{feed.Listing} has no releases (404 Not Found)";
        using HttpRequestMessage request = OutboundHttp.Request(HttpMethod.Get, feed.Listing);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(GitHubJson));
        if (kept.Read is not null && EntityTagHeaderValue.TryParse(kept.ETag, out EntityTagHeaderValue? etag))
        {
            request.Headers.IfNoneMatch.Add(etag);
        }
        OutboundAnswer answer = await OutboundHttp.AskAsync(Http, request, ListingLimit,
            Words.Verbatim("The list of releases"), Words.Verbatim(missing), cancel).ConfigureAwait(false);
        DateTimeOffset now = clock.GetUtcNow();
        GitHubListing next = kept with { AskAfter = AskAgainAt(answer, now) };
        string from = $"from {feed.Listing}, as {unread}";
        if (answer.Status == HttpStatusCode.NotModified && kept.Read is { } same)
        {
            return new(From(Compare(same, running), $"{from}; the list is as it was last read"), next);
        }
        if (answer.Bytes is not { } bytes)
        {
            if (answer.Status == HttpStatusCode.NotFound)
            {
                return new(new ReleaseAnswer.Current($"{missing}, as {unread}"), next);
            }
            string why = answer.Why?.Shown ?? "it gave no answer";
            return new(Failed(feed.Listing, next.Holds(now) is { } until ? RateLimitedMessage(until) : why, $"{why}; {unread}"), next);
        }
        try
        {
            GitHubRelease[]? releases = JsonSerializer.Deserialize<GitHubRelease[]>(bytes, Json);
            if (releases is null)
            {
                return new(Failed(feed.Listing, "its answer is not a list of releases (null)"), next);
            }
            ReleaseListing listing = Listed(releases);
            string? given = answer.Headers?.ETag?.ToString();
            return new(From(Compare(listing, running), from), next with { ETag = given, Read = given is null ? null : listing });
        }
        catch (JsonException error)
        {
            return new(Failed(feed.Listing, $"its answer is not a list of releases ({error.Message})"), next);
        }
    }

    /// <summary>The earliest moment GitHub's response allows another API request: <c>Retry-After</c> on an error status first,
    /// else <c>x-ratelimit-reset</c> (+ 1 s) when <c>x-ratelimit-remaining</c> is 0, clamped to
    /// <see cref="GitHubListing.Longest"/>; null when neither applies.</summary>
    private static DateTimeOffset? AskAgainAt(OutboundAnswer answer, DateTimeOffset now)
    {
        if (answer.Headers is not { } headers)
        {
            return null;
        }
        DateTimeOffset? at = null;
        if (answer.Status is { } status && (int)status >= 400 && headers.RetryAfter is { } after)
        {
            at = after.Date ?? (after.Delta is { } delta ? now + delta : null);
        }
        else if (Header(headers, "x-ratelimit-remaining") == "0"
            && long.TryParse(Header(headers, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out long reset)
            && reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() - 1)
        {
            at = DateTimeOffset.FromUnixTimeSeconds(reset + 1);
        }
        return at is { } when && when > now ? (when - now > GitHubListing.Longest ? now + GitHubListing.Longest : when) : null;
    }

    private static string? Header(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out IEnumerable<string>? values) ? values.FirstOrDefault()?.Trim() : null;

    /// <summary>An answer from GitHub's API list, its log line noting the fallback source.</summary>
    private static ReleaseAnswer From(ReleaseAnswer answer, string from) => answer with { Said = $"{answer.Said} ({from})" };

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

    /// <summary>The newest release listed and the newest security release up to it, independent of the running version.</summary>
    private static ReleaseListing Listed(IReadOnlyList<GitHubRelease?> listed)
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
            return new(null, null, listed.Count == 0 ? "no release is out"
                : $"no release listed is offered, each a draft, a pre-release or no version: {string.Join(", ", listed.Select(r => $"'{r?.TagName}'"))}");
        }
        offered = [.. offered.OrderByDescending(r => r.Version, VersionOrder.Instance)];
        (GitHubRelease release, string number) = offered[0];
        ReleaseFile[] files = [.. (release.Assets ?? []).Select(a => a.Name is { Length: > 0 } name && WebAddress.Of(a.BrowserDownloadUrl) is { } url
            ? new ReleaseFile(name, url, a.Size) : null).OfType<ReleaseFile>()];
        ListedSecurity? security = null;
        foreach ((GitHubRelease marked, string version) in offered)
        {
            if (marked.Body is { } body && ReleaseNotes.SecurityOf(body) is { } fixes)
            {
                security = new(version, marked.TagName!, fixes);
                break;
            }
        }
        return new(new ListedRelease(number, release.TagName!, WebAddress.Of(release.HtmlUrl) ?? ReleaseFeed.GitHubReleases, files), security);
    }

    /// <summary>The latest release offered where it is newer than <paramref name="running"/>, a security update where the
    /// newest security release up to it is newer than <paramref name="running"/>, saying what that one fixes.</summary>
    private static ReleaseAnswer Compare(ReleaseListing listing, string running)
    {
        if (listing.Latest is not { } latest)
        {
            return new ReleaseAnswer.Current(listing.Unoffered ?? "no release is out");
        }
        if (VersionOrder.Instance.Compare(latest.Version, running) <= 0)
        {
            return new ReleaseAnswer.Current($"Wayfarer Wanderer {running} is up to date: the latest release is {latest.Tag}");
        }
        ListedSecurity? marked = listing.Security is { } newest && VersionOrder.Instance.Compare(newest.Version, running) > 0 ? newest : null;
        string? asset = ThisSystemsAsset();
        Uri? download = latest.Files.FirstOrDefault(f => f.Name == asset)?.Url;
        Uri link = download ?? latest.Page;
        string security = marked is null ? string.Empty
            : marked.Tag == latest.Tag ? ", a security release"
            : $", a security update as {marked.Tag} is a security release";
        return new ReleaseAnswer.Newer(
            new LatestRelease(latest.Version, latest.Tag, link, download is null ? null : asset) { Page = latest.Page, Files = latest.Files, Security = marked?.Fixes },
            $"Wayfarer Wanderer {latest.Version} is out ({latest.Tag}; this is {running}){security}: {link}");
    }

    /// <summary>A release's version where it may be offered, a release that is neither a draft nor a pre-release by GitHub's
    /// mark or its tag's label; null for any other.</summary>
    private static string? Offered(GitHubRelease release) => !release.Draft && !release.Prerelease ? Offered(release.TagName) : null;

    /// <summary>A tag's version where it names a release that may be offered, one with no pre-release label.</summary>
    private static string? Offered(string? tag) =>
        Tag().Match(tag ?? string.Empty) is { Success: true } version && !version.Groups["label"].Success ? version.Groups["version"].Value : null;

    private static ReleaseAnswer.Failed Failed(Uri asked, string reason, string? detail = null) =>
        new(reason, $"could not ask {asked} for the latest release: {detail ?? reason}");

    /// <summary>A release's tag: a version of two to four numbers, a v before it or not, a pre-release label and build
    /// metadata after it or not.</summary>
    [GeneratedRegex(@"^[vV]?(?<version>\d+(?:\.\d+){1,3})(?<label>-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex Tag();

    /// <summary>What a release's manifest says (tools/release-file.py): its format, tag, files by name and size, and the
    /// newest security release up to it with its notes.</summary>
    private sealed record OwnRelease(int Format, string? Tag, OwnEntry?[]? Files, OwnSecurity? Security);

    private sealed record OwnEntry(string? Name, long Size);

    private sealed record OwnSecurity(string? Tag, string? Notes);

    /// <summary>The manifest as a check read it: the release it names, or why not, and whether it was missing (404).</summary>
    private sealed record OwnRead(ReleaseListing? Listing, string? Why, bool Missing);

    /// <summary>What Wayfarer reads of GitHub's release: its tag and page, whether it is a draft or a pre-release, its
    /// downloads by name, and its notes.</summary>
    private sealed record GitHubRelease(string? TagName, string? HtmlUrl, bool Draft, bool Prerelease, GitHubAsset[]? Assets, string? Body);

    private sealed record GitHubAsset(string? Name, string? BrowserDownloadUrl, long Size);
}
