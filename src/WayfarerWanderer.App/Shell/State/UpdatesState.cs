// After Passenger 929484b25 src/Passenger.App/Updates/UpdatesState.cs (MIT, notices/Passenger/LICENSE): what the update
// check keeps in Wayfarer's state — the version whose release notes What's New showed last (or a fresh state began on),
// and the cached GitHub API release listing, ETag and rate-limit backoff (GitHubListing).
using System.Text.Json.Nodes;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>What the update check keeps: the version whose release notes What's New showed last (or the one a fresh state
/// began on; null in a state an older Wayfarer kept, which counts as an older version's), and what it last read of GitHub's
/// API list of releases and when GitHub said to ask again (<see cref="GitHubListing"/>).</summary>
public sealed record UpdatesState : IStateDocument<UpdatesState>
{
    /// <summary>The version whose release notes What's New showed last (or a fresh state began on).</summary>
    public string? NotesShown { get; init; }

    /// <summary>Cached GitHub API release list, its ETag, and any rate-limit wait time.</summary>
    public GitHubListing? GitHub { get; init; }

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>A version kept blank is none; malformed cached GitHub entries are dropped.</summary>
    public UpdatesState Clamped() => this with
    {
        NotesShown = string.IsNullOrWhiteSpace(NotesShown) ? null : NotesShown.Trim(),
        GitHub = ClampGitHub(GitHub),
    };

    private static GitHubListing? ClampGitHub(GitHubListing? kept)
    {
        if (kept is null)
        {
            return null;
        }
        string? etag = string.IsNullOrWhiteSpace(kept.ETag) ? null : kept.ETag.Trim();
        ReleaseListing? read = kept.Read;
        if (read is not null && !ValidListing(read))
        {
            read = null;
            etag = null;
        }
        return etag is null && read is null && kept.AskAfter is null
            ? null
            : new GitHubListing(etag, read, kept.AskAfter);
    }

    private static bool ValidListing(ReleaseListing listing)
    {
        if (listing.Latest is { } latest && (string.IsNullOrWhiteSpace(latest.Version) || string.IsNullOrWhiteSpace(latest.Tag)
            || latest.Page is null || latest.Files is null
            || latest.Files.Any(file => file is null || string.IsNullOrWhiteSpace(file.Name) || file.Url is null)))
        {
            return false;
        }
        if (listing.Security is { } security && (string.IsNullOrWhiteSpace(security.Version) || string.IsNullOrWhiteSpace(security.Tag) || security.Fixes is null))
        {
            return false;
        }
        return true;
    }
}
