namespace WayfarerWanderer.Jvm;

/// <summary>How the Kotlin server comes by a project's model. It is told by what the project is, and never by how an import of it went: one that failed is a reason to have no
/// model, not to have the server import the build itself.</summary>
/// <param name="IsGiven">Whether the server is given Wayfarer's model; else it reads the folder itself.</param>
/// <param name="Why">Why it reads the folder itself, in words; null where it is given the model.</param>
public sealed record KotlinModelRoute(bool IsGiven, string? Why)
{
    /// <summary>The Kotlin of linked builds that the server does not have by this route, in words for a person; null where it has all that is known of.</summary>
    public string? LeftOut { get; init; }

    /// <summary>Wayfarer imported the build, and the server takes what came of it.</summary>
    public static KotlinModelRoute Given { get; } = new(true, null);

    /// <summary>What an import of a project IntelliJ builds itself does not say yet: the versions it has by default, its target and the jars of its compiler plugins.</summary>
    public static KotlinModelRoute Idea { get; } = new(false, "It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler.");

    public static KotlinModelRoute NoBuild { get; } = new(false, "It reads this folder itself: there is no Gradle or Maven build in it.");

    /// <summary>The route of a project.</summary>
    /// <param name="system">What builds it, by the model there is of it; null where there is none.</param>
    /// <param name="hasBuildFile">Whether its folder has a file of Gradle's or Maven's to import, asked where there is no model.</param>
    public static KotlinModelRoute Of(JvmBuildSystem? system, bool hasBuildFile) => system switch
    {
        JvmBuildSystem.Gradle or JvmBuildSystem.Maven => Given,
        JvmBuildSystem.Idea => Idea,
        _ => hasBuildFile ? Given : NoBuild,
    };

    internal static KotlinModelRoute Of(WorkspaceSnapshot? snapshot, string root) => Of(snapshot?.BuildSystem, snapshot is null && BuildInputWatcher.HasBuildFile(root));

    /// <summary>The route of an opened folder with all its linked builds.</summary>
    internal static KotlinModelRoute Of(LinkedImports linked)
    {
        ArgumentNullException.ThrowIfNull(linked);
        return Of(linked.Snapshot, linked.View, linked.IsContainer);
    }

    /// <summary>The route of an opened folder with its linked builds: its own build's, whatever is linked. Where it has none, it is given a model once a link of Gradle's or Maven's
    /// is there, whether or not that has a model yet. A server that reads the folder itself has nothing of the links, which is said of those known to have Kotlin.</summary>
    /// <param name="own">The model of the folder's own build; null where there is none.</param>
    /// <param name="workspace">The folder and its links.</param>
    /// <param name="isContainer">Whether the folder has no build of its own, only links.</param>
    internal static KotlinModelRoute Of(WorkspaceSnapshot? own, LinkedWorkspace workspace, bool isContainer)
    {
        KotlinModelRoute route = Of(own, workspace.Opened);
        if (route.IsGiven || workspace.Links.Count == 0) return route;
        if (isContainer && own is null && workspace.Links.Any(link => link.System is JvmBuildSystem.Gradle or JvmBuildSystem.Maven)) return Given;
        string[] left = [.. workspace.Slices.Where(slice => slice.Place != LinkedWorkspace.OwnPlace && slice.Snapshot?.Modules.Any(KotlinWorkspaceModels.HasKotlin) == true)
            .Select(slice => Secrets.WithoutAny(SelectionOwners.Called(workspace, slice.Root)))];
        const int most = 3;
        return left.Length == 0 ? route : route with
        {
            LeftOut = $"The Kotlin language server does not have the Kotlin of the linked {(left.Length == 1 ? "build" : "builds")} {string.Join(", ", left.Take(most))}{(left.Length > most ? $", and {left.Length - most} more" : "")}, as it reads the opened folder itself.",
        };
    }
}

/// <summary>A Kotlin server that is installed, and how it is reached.</summary>
/// <param name="Home">Its folder.</param>
/// <param name="Version">Its version; null where it does not say it.</param>
/// <param name="Connect">Reaches one that a test stands in its place; null for a process of its own.</param>
public sealed record KotlinServerInstall(string Home, string? Version, Func<ILanguageTransport>? Connect = null)
{
    /// <summary>How long after it says that it has read a model it may still find nothing in any file: 271.3588.0 was seen to for 1.4 seconds, on a small project.</summary>
    public TimeSpan Settling { get; init; }

    /// <summary>How long it may take over its first look through the project after a start, until which it says of any file that it has no problems, and may find nothing. It says itself when that
    /// look is over (<c>intellij/ready-for-test</c>): 271.4960.0 did 23 seconds after it said that it had read the model, where a declaration was found at once. One that does not say so is
    /// believed after this time. Zero where nothing is waited for.</summary>
    public TimeSpan FirstLook { get; init; }

    /// <summary>Told what a server is reached by as it is, before its client is there to hear it; for tests.</summary>
    internal Action<ILanguageTransport>? Reached { get; init; }

    internal static KotlinServerInstall Find()
    {
        string home = JvmLanguageServers.KotlinHome();
        return new(home, LanguageServerCatalogue.InstalledKotlinVersion(home, KotlinServerInstalls.Folder)?.ToString()) { Settling = TimeSpan.FromSeconds(5), FirstLook = TimeSpan.FromMinutes(2) };
    }
}

/// <summary>What a Kotlin server is started by: which one, by which route, and whose model it is given where it is given one.</summary>
internal sealed record KotlinStart(KotlinServerInstall Install, KotlinModelRoute Route, KotlinModelLifecycle? Models);

/// <summary>The Kotlin server that is installed is not to be started, and another version is wanted.</summary>
public class KotlinLanguageServerUnusableException(string home, string message, Exception? inner = null) : IOException(message, inner)
{
    public string Home { get; } = home;
}
