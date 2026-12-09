// From Passenger 914d39e52 src/Passenger.App/Vcs/CommitMessages.cs and Vcs/CommitState.cs (its Returning and Messages),
// MIT (notices/Passenger/LICENSE): kept in a file of the folder's state of its own (KeptFile), as Wayfarer keeps no
// CommitState document.
using WayfarerWanderer.App.Shell.State;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>A stash a checkout made, to unstash as its branch is checked out again: by the repository's top, the branch
/// left and the stash's commit.</summary>
public sealed record ReturningStash(string Repository, string Branch, string Stash);

/// <summary>What a folder keeps of its Git beyond the repository: the stashes checkouts left to unstash on the way back,
/// and the messages committed from the Commit window, each repository's newest first.</summary>
public sealed record GitKept
{
    /// <summary>How many messages are kept for each repository.</summary>
    public const int MostMessages = 50;

    /// <summary>How many repositories' messages, and returning stashes, are kept.</summary>
    public const int MostRepositories = 50;

    /// <summary>The longest message kept.</summary>
    public const int LongestMessage = 20_000;

    public List<ReturningStash> Returning { get; init; } = [];

    public Dictionary<string, List<string>> Messages { get; init; } = [];

    /// <summary>The value with whatever a hand edit or a later build left out of range brought back into it.</summary>
    public GitKept Clamped() => this with
    {
        Returning = [.. (Returning ?? []).Where(r => r is { Repository.Length: > 0, Branch.Length: > 0, Stash.Length: > 0 }).TakeLast(MostRepositories)],
        Messages = (Messages ?? []).Where(m => m.Key.Length > 0 && m.Value is not null).Take(MostRepositories)
            .ToDictionary(m => m.Key, m => m.Value.Where(t => t is { Length: > 0 and <= LongestMessage }).Distinct(StringComparer.Ordinal).Take(MostMessages).ToList(), PathNames.Comparer),
    };
}

/// <summary>The messages committed from the Commit window, kept for each repository the folder holds by its top folder,
/// newest first, each once and at most <see cref="GitKept.MostMessages"/>: what its message history offers to commit
/// again. Kept in the folder's state where the window keeps it, else for the window's life. A UI-thread object.</summary>
internal sealed class CommitMessages(KeptFile<GitKept> kept)
{
    /// <summary>A repository's messages, by its top folder, newest first.</summary>
    public IReadOnlyList<string> Of(string repository) => kept.Value.Clamped().Messages.GetValueOrDefault(repository) ?? [];

    /// <summary>A message committed in a repository: put first, taken out from where it stood before, the oldest past the
    /// most let go. Blank lines and spaces at its end are not kept.</summary>
    public void Committed(string repository, string message)
    {
        UiThread.Check();
        string text = message.TrimEnd();
        if (text.Length is 0 or > GitKept.LongestMessage)
        {
            return;
        }
        kept.Change(now =>
        {
            GitKept clamped = now.Clamped();
            List<string> list = [text, .. (clamped.Messages.GetValueOrDefault(repository) ?? []).Where(m => m != text)];
            return clamped with
            {
                Messages = new Dictionary<string, List<string>>(clamped.Messages, PathNames.Comparer) { [repository] = [.. list.Take(GitKept.MostMessages)] },
            };
        });
    }
}
