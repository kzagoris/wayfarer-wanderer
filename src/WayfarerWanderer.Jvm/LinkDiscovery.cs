using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How far a search for builds to link goes.</summary>
/// <param name="Depth">How many folders below the opened one.</param>
/// <param name="Folders">How many folders it looks at.</param>
/// <param name="Results">How many builds it proposes.</param>
internal sealed record LinkSearchLimits(int Depth = 4, int Folders = 2000, int Results = 50);

/// <summary>The builds a search proposes, and whether there were folders it did not look at.</summary>
internal sealed record LinkCandidates(IReadOnlyList<LinkedBuild> Found, bool CutShort);

/// <summary>Looks for builds that could be linked. It only proposes: it links nothing, and a build it found is judged again when a
/// person links it.</summary>
internal static class LinkDiscovery
{
    /// <summary>Folders of tools and of what builds make.</summary>
    private static readonly string[] PassedOver = [".git", "build", "target", "node_modules", ".gradle"];

    /// <summary>The builds in the opened folder that <see cref="LinkAdmission"/> would take now, the nearest first and by name. Symlinks
    /// and junctions are not followed, and nothing below a build it proposes, one linked already or a folder that is not trusted is looked at.</summary>
    public static LinkCandidates Find(LinkScope scope, IReadOnlyList<LinkedBuild> existing, LinkSearchLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= new();
        string opened = LinkAdmission.Folder(scope.Opened);
        if (!scope.Trusts(opened))
        {
            return new([], false);
        }
        LinkAdmission.Holders accepted = new(scope.Accepted());
        List<LinkedBuild> found = [];
        bool cut = false;
        int looked = 0;
        Queue<(string Folder, int Depth)> waiting = new([(opened, 0)]);
        while (waiting.TryDequeue(out (string Folder, int Depth) at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // One more than may be looked at tells whether there are more.
            List<string> below = [];
            try
            {
                below.AddRange(FoldersIn(at.Folder).Take(at.Depth == limits.Depth ? 1 : limits.Folders - looked + 1));
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
            {
                cut = true;
            }
            if (at.Depth == limits.Depth)
            {
                cut |= below.Count > 0;
                continue;
            }
            foreach (string folder in below.Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (looked == limits.Folders)
                {
                    return new(found, true);
                }
                looked++;
                LinkDecision decision = LinkAdmission.Admit(scope, folder, null, existing, null, accepted);
                if (decision.Link is { } link)
                {
                    if (found.Count == limits.Results)
                    {
                        return new(found, true);
                    }
                    found.Add(link);
                }
                else if (decision.Refusal!.Kind == LinkRefusalKind.Untrusted)
                {
                    // Nothing is looked at in it, nor below it.
                    cut = true;
                }
                else if (decision.Refusal.Kind != LinkRefusalKind.Duplicate)
                {
                    waiting.Enqueue((folder, at.Depth + 1));
                }
            }
        }
        return new(found, cut);
    }

    private static IEnumerable<string> FoldersIn(string folder) => new DirectoryInfo(folder).EnumerateDirectories()
        .Where(at => !PassedOver.Contains(at.Name, PathNames.NamesIn(folder)) && at.LinkTarget is null && (!FileLinks.Is(at) || PathNames.Same(LinkAdmission.Folder(at.FullName), at.FullName)))
        .Select(at => at.FullName);
}
