using Passenger.Core;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>New Project: the dialog (<see cref="NewProjectDialog"/>) over the window, the starters made lately listed first,
/// and the project it made opened in it, its starter kept among the recent ones and its Git choices for the next.</summary>
public sealed class NewProjectAction
{
    public async Task<ProjectGenerationResult?> RunAsync(EditorWindow owner, CancellationToken cancellationToken = default)
    {
        StateDocument<RecentTemplatesState>? kept = EditorApplication.State?.Templates;
        StateDocument<RepositoryChoices>? git = EditorApplication.State?.NewProject;
        NewProjectDialog dialog = new(DefaultFolder(owner.Session?.Root), recent: kept?.Value.Newest(), repository: git?.Value);
        ProjectGenerationResult? result = await dialog.ShowDialog<ProjectGenerationResult?>(owner);
        if (result is null)
        {
            return null;
        }
        if (kept is not null && dialog.Chosen is { } made)
        {
            kept.Set(kept.Value.Made(made, DateTimeOffset.Now));
        }
        git?.Set(dialog.RepositoryChosen);
        // Projects Wayfarer created for the person are trusted one by one, unless created inside an enclosing untrusted Git repo.
        string canonical = PathNames.Canonical(result.Destination);
        if (WorkspaceTrust.TrustsAlone(canonical))
        {
            owner.TrustAndKeep(canonical);
        }
        await owner.OpenWorkspaceInteractiveAsync(result.Destination, cancellationToken);
        if (dialog.RepositoryProblem is { } problem)
        {
            owner.StatusText = problem;
        }
        return result;
    }

    /// <summary>Where a new project goes: beside the project open, else in WayfarerProjects in the person's home.</summary>
    public static string DefaultFolder(string? open) =>
        open is not null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(open)) is { Length: > 0 } beside
            ? beside
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "WayfarerProjects");
}
