using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

// The Java server where builds are linked: one for all of them. With nothing linked it has the opened folder's own model, as it ever had.
public sealed partial class EditorWindow
{
    /// <summary>Starts a Java server in place of the installed one, given the models of all builds where some are linked; for tests.</summary>
    internal Func<JavaModels?, CancellationToken, Task<JvmLanguageClient>>? JavaServer { get; set; }

    /// <summary>The models a start of the Java server was last asked for as a linked build came.</summary>
    private JavaModels? javaAskedFor;

    /// <summary>The models the Java server was last started again for as it could not take them: once, and not for as long as it fails.</summary>
    private JavaModels? javaRetriedFor;

    /// <summary>Whether a language's server has a model to answer by: Java's of any build, Kotlin's of the opened folder's own or, where that has none, of a link of Gradle's or Maven's.</summary>
    private static bool HasModelFor(ProjectSession session, string language) => session.Snapshot is not null
        || session.Linked.Builds.Any(build => language == "java" || build.Snapshot.BuildSystem is JvmBuildSystem.Gradle or JvmBuildSystem.Maven);

    private bool NeedsRestartFor(JvmLanguageClient java, WorkspaceSnapshot own) => Session?.Linked.JavaModels is { } all ? java.NeedsRestartFor(all) : java.NeedsRestartFor(own);

    /// <summary>Gives the Java server the models of all builds where some are linked, else that of the opened folder's own.</summary>
    private Task ReloadJavaAsync(JvmLanguageClient java, WorkspaceSnapshot own, CancellationToken token) =>
        Session?.Linked.JavaModels is { } all ? java.ReloadModelAsync(all, token) : java.ReloadModelAsync(own, Session!.Linked, token);

    /// <summary>Whether a linked build has Java sources.</summary>
    private static async Task<bool> LinksHaveJavaAsync(ProjectSession session, CancellationToken token)
    {
        if (!session.Linked.HasLinks) return false;
        foreach (WorkspaceSnapshot build in session.Linked.Builds.Select(build => build.Snapshot).Where(build => !ReferenceEquals(build, session.Snapshot)).ToArray())
            if ((await SourceLanguagesAsync(build, token)).Languages.Contains("java", StringComparer.Ordinal)) return true;
        return false;
    }

    /// <summary>A linked build came, went or is another by now: the Java server has the projects of those there are, is started for the first, and goes with the last where the opened folder
    /// has no build of its own. A build that only could not be read again changes nothing.</summary>
    /// <param name="isReadAgain">Whether a build was read again, if only to be found the same: the server then looks at what is on disk of it, and one that failed is tried again.</param>
    private void JavaFollowsLinks(ProjectSession session, bool isReadAgain = false)
    {
        if (!session.IsTrusted || startingClients.TryGetValue("java", out Task<JvmLanguageClient>? starting) && !starting.IsCompleted) return;
        CancellationToken token = semanticLifetime.Token;
        JavaModels? all = session.Linked.JavaModels;
        if (languageClients.GetValueOrDefault("java") is not { HasExited: false } java)
        {
            RefreshLanguageClasses();
            if (all is null || !isReadAgain && javaAskedFor?.IsSame(all) == true) return;
            javaAskedFor = all;
            StartLanguageServers();
        }
        else if (all is not null)
        {
            if (java.Has(all))
            {
                if (!isReadAgain) return;
                UnawaitedWork.Observe(java.ReloadModelAsync(all, token));
                // A build outside may have made other classes of the same model.
                RefreshLanguageClasses();
                return;
            }
            bool hasFailed = java.JavaImportProblems.Any(problem => problem.ModuleRoot is null);
            if (hasFailed && !isReadAgain && javaRetriedFor?.IsSame(all) == true) return;
            if (hasFailed) javaRetriedFor = all;
            UnawaitedWork.Observe(hasFailed || java.NeedsRestartFor(all) ? RestartJavaAfterImportAsync(token) : java.ReloadModelAsync(all, token));
            RefreshLanguageClasses();
        }
        else if (session.Snapshot is { } own)
        {
            if (!java.HasLinked && ReferenceEquals(java.Snapshot, own)) return;
            UnawaitedWork.Observe(java.NeedsRestartFor(own) ? RestartJavaAfterImportAsync(token) : java.ReloadModelAsync(own, Session!.Linked, token));
            RefreshLanguageClasses();
        }
        // None has a model: with the links that are left, one not trusted or never read, as with none.
        else
        {
            EndJava(java);
            RefreshLanguageClasses();
        }
    }

    /// <summary>The last build is gone: so are its server and what that said of its files.</summary>
    private void EndJava(JvmLanguageClient java)
    {
        languageClients.Remove("java");
        (javaAskedFor, javaRetriedFor) = (null, null);
        javaImportCarryOver.Clear();
        foreach (string path in sentSources.Keys.Where(path => Language(path) == "java").ToArray()) sentSources.Remove(path);
        ForgetSentTexts(path => Language(path) == "java");
        foreach (string path in workspaceDiagnostics.Keys.Where(path => Language(path) == "java").ToArray()) ApplyDiagnostics(path, [], null);
        Task ending = java.DisposeAsync().AsTask();
        stoppedLanguageClients = stoppedLanguageClients.IsCompleted ? ending : Task.WhenAll(stoppedLanguageClients, ending);
        UnawaitedWork.Observe(ending);
        LanguageServerChanged();
    }
}
