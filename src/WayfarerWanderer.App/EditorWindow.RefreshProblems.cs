using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Refresh Problems for JVM projects: rereads clean open files on disk (never overwriting unsaved edits),
/// refreshes the Explorer, reloads the Maven/Gradle/IntelliJ build model only when its inputs changed (never in an
/// untrusted folder), and asks each running language server for fresh diagnostics without leaving stale problems or
/// losing valid ones. Also turns the Problems Refresh button's and status bar's progress ring during background
/// re-analysis rounds that run longer than <see cref="CheckingRingDelay"/>.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Maximum number of closed Kotlin files pulled per Refresh Problems pass, because kotlin-lsp does not
    /// implement <c>workspace/diagnostic</c> and only supports per-document <c>textDocument/diagnostic</c>.</summary>
    internal const int MaxKotlinWorkspacePullFiles = 200;

    /// <summary>How long a background re-check round must run before its ring shows, so quick rounds never flicker.</summary>
    internal static TimeSpan CheckingRingDelay { get; set; } = TimeSpan.FromSeconds(1);

    private Debounce? checkingShows;
    private bool checkingShown;

    /// <summary>Whether the delayed background-checking ring is currently shown on Problems' Refresh and the status bar.</summary>
    internal bool CheckingRingShown => checkingShown;

    private void AddRefreshProblems()
    {
        Actions.Registry.Add(new IdeAction(AppActions.RefreshProblems, "Refresh Problems", "Code", _ => IdeErrors.Observe(RefreshProblemsAsync()))
        {
            WhyNot = _ => WhyNotRefreshProblems(),
            Words = ["Check Problems Again", "Reanalyse Project", "Reanalyze Project", "Reload Diagnostics"],
        });
    }

    private string? WhyNotRefreshProblems()
    {
        if (Session is null && !languageSessionInjected)
        {
            return Refusals.NoFolder;
        }
        if (Session is { IsTrusted: false })
        {
            return Refusals.Untrusted;
        }
        if (Session is { IsImporting: true })
        {
            return "The project is being imported";
        }
        if (!HasRunningLanguageServer())
        {
            if (startingClients.Values.Any(t => !t.IsCompleted))
            {
                return "The language server is starting";
            }
            if (languageClients.Values.Any(c => c.HasExited))
            {
                return "The language server stopped";
            }
            if (missingLanguageServers.Count > 0)
            {
                return "No Java or Kotlin language server is installed";
            }
            return "No Java or Kotlin language server is running";
        }
        return null;
    }

    private JvmLanguageClient? RunningLanguageClient(string language)
    {
        if (languageClients.TryGetValue(language, out JvmLanguageClient? client) && !client.HasExited)
        {
            return client;
        }
        if (languageSessionInjected && LanguageSession.Running(language) is { HasExited: false } injected)
        {
            return injected;
        }
        return null;
    }

    private bool HasRunningLanguageServer() =>
        RunningLanguageClient("java") is not null || RunningLanguageClient("kotlin") is not null;

    private IEnumerable<JvmLanguageClient> RunningLanguageClients()
    {
        if (RunningLanguageClient("java") is { } java) yield return java;
        if (RunningLanguageClient("kotlin") is { } kotlin) yield return kotlin;
    }

    private bool IsActiveLanguageClient(JvmLanguageClient client) =>
        languageClients.ContainsValue(client)
        || (languageSessionInjected && ReferenceEquals(LanguageSession.Running(client.Language), client));

    /// <summary>Runs Refresh Problems: rereads disk files without overwriting unsaved edits, reloads changed build inputs
    /// when trusted, and refreshes Java and Kotlin diagnostics.</summary>
    internal async Task RefreshProblemsAsync()
    {
        if (WhyNotRefreshProblems() is { } refused)
        {
            StatusText = refused;
            return;
        }
        if (Actions.Registry.Work.Begin(AppActions.RefreshProblems, "Looking at the files on disk again") is not { } working)
        {
            return;
        }

        ProjectSession? session = Session;
        int request = workspaceRequest;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token, working.Stopping);
        CancellationToken token = linked.Token;
        CancellationTokenSource? anew = null;

        bool StillSameWorkspace() => !token.IsCancellationRequested && !closing && Session == session && request == workspaceRequest;

        using (working)
        {
            try
            {
                // Stage 1: Reread clean open files from disk (never overwriting unsaved text) and refresh the folder tree.
                ReloadCleanOpenFilesFromDisk();
                Explorer.Refresh();
                ReleaseHeldDiagnosticsForRefresh();

                // Stage 2: Check whether build inputs changed; reload the build only when they did and the folder is trusted.
                bool reloadedBuild = false;
                bool hasLinks = session is { IsTrusted: true, Linked.HasLinks: true };
                // The builds that could not be read again, by what they are called, where some are linked.
                List<string> failed = [];
                if (session is { IsTrusted: true, Snapshot: { } snapshot })
                {
                    (bool goesOn, reloadedBuild) = await RereadOwnBuildAsync(session, snapshot, working, hasLinks ? failed : null, StillSameWorkspace, token);
                    if (!goesOn)
                    {
                        return;
                    }
                    if (hasLinks && session.WhyNoBuild is not null)
                    {
                        // The language servers went with the opened folder's model, and what was asked of them: the rest is of the ones after them.
                        anew = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token, working.Stopping);
                        token = anew.Token;
                    }
                }
                if (hasLinks && await RereadLinksAsync(session!, working, failed, token))
                {
                    reloadedBuild = true;
                }
                if (!StillSameWorkspace())
                {
                    return;
                }
                if (reloadedBuild)
                {
                    await ReloadLanguageModelsForRefreshAsync(session!.Snapshot, token);
                }

                if (!StillSameWorkspace())
                {
                    return;
                }

                // Stage 3: Ask each running language server for fresh diagnostics.
                JvmLanguageClient? java = RunningLanguageClient("java");
                JvmLanguageClient? kotlin = RunningLanguageClient("kotlin");
                if (java is null && kotlin is null)
                {
                    working.Tell(false, WhyNotRefreshProblems() ?? "No Java or Kotlin language server is running");
                    return;
                }

                working.Say("Checking problems again");

                bool refreshedAny = false;
                // What is found is of this model: over one that came meanwhile, whose own problems are told of as they are, nothing of it is put.
                WorkspaceSnapshot? of = session?.Snapshot;
                JavaModels? ofAll = session?.Linked.JavaModels;
                bool StillItsModel() => ReferenceEquals(session?.Snapshot, of) && (ofAll is null || session?.Linked.JavaModels is { } now && now.IsSame(ofAll));
                if (java is not null)
                {
                    await RefreshJavaProblemsAsync(java, reloadedBuild, StillItsModel, token);
                    refreshedAny = true;
                }
                if (!StillSameWorkspace())
                {
                    return;
                }
                if (kotlin is not null && StillItsModel())
                {
                    refreshedAny |= await RefreshKotlinProblemsAsync(kotlin, session, StillItsModel, token);
                }
                if (!StillSameWorkspace())
                {
                    return;
                }
                if (!StillItsModel())
                {
                    working.Tell(false, "The project was read again meanwhile: refresh its problems again");
                    return;
                }

                if (!refreshedAny)
                {
                    working.Tell(false, "The running language server does not support refreshing diagnostics");
                    return;
                }

                string counts = FormatRefreshedCounts();
                if (failed.Count > 0)
                {
                    string names = string.Join(", ", failed.Take(3).Select(name => $"'{name}'")) + (failed.Count > 3 ? $" and {failed.Count - 3} more" : string.Empty);
                    working.Tell(false, $"Could not reload {names}. Problems of the other builds refreshed: {counts}");
                    return;
                }
                working.Tell(true, $"Problems refreshed: {counts}");
            }
            catch (OperationCanceledException) when (working.IsStopped)
            {
                working.Tell(false, "Refresh Problems stopped");
            }
            catch (OperationCanceledException)
            {
                // Cancelled by closing the window or switching workspace: end quietly.
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                BuildTool.AppendError($"Refresh Problems failed: {error.Message}");
                working.Tell(false, $"Could not refresh problems: {error.Message}");
            }
            finally
            {
                anew?.Dispose();
            }
        }
    }

    /// <summary>Reads the opened folder's own build again where its files changed. The refresh ends where it does not go on, which was said then. A build that failed ends it too, unless there
    /// are <paramref name="failed"/> to add it to, as there are where builds are linked: those are read all the same.</summary>
    private async Task<(bool GoesOn, bool Reloaded)> RereadOwnBuildAsync(ProjectSession session, WorkspaceSnapshot snapshot, Working working, List<string>? failed, Func<bool> stillSameWorkspace, CancellationToken token)
    {
        bool inputsChanged = session.IsStale || await Task.Run(() => session.Linked.HaveInputsChanged(snapshot), token);
        if (!stillSameWorkspace())
        {
            return (false, false);
        }
        if (!inputsChanged)
        {
            return (true, false);
        }
        // Re-check trust right before importing (defence in depth).
        if (!session.IsTrusted)
        {
            working.Tell(false, Refusals.Untrusted);
            return (false, false);
        }
        working.Say("Reloading changed build files");
        try
        {
            await session.ImportOwnAsync(token);
            PutImportProblemAway(session);
            ShowToolingJvmMissing(false);
        }
        // Its own import was cancelled, not the refresh: where builds are linked it is said, and those are read.
        catch (OperationCanceledException) when (failed is not null && stillSameWorkspace())
        {
            if (!session.IsTrusted)
            {
                working.Tell(false, Refusals.Untrusted);
                return (false, false);
            }
            SayNotReloaded(session.Linked.Statuses.FirstOrDefault(build => build.IsOwn)?.Called ?? Path.GetFileName(session.Root), "Its import was cancelled.", failed);
            return (true, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure) when (failure is ProjectHostFailed)
        {
            bool noJvm = ToolingJvmMissing(failure);
            if (noJvm)
            {
                ShowToolingJvmMissing(true);
            }
            if (failed is null)
            {
                working.Tell(false, noJvm ? "Could not reload the project: no JVM to read it with" : "Could not reload the project");
                return (false, false);
            }
            BuildStatus? own = session.Linked.Statuses.FirstOrDefault(build => build.IsOwn);
            SayNotReloaded(own?.Called ?? Path.GetFileName(session.Root), noJvm ? "There is no JVM to read it with." : own?.Reason, failed);
            return (stillSameWorkspace(), false);
        }
        if (Session == session && session.WhyNoBuild is { } none)
        {
            if (failed is not null)
            {
                BuildTool.Append($"Refresh Problems: {none}.");
                return (true, false);
            }
            // Its language servers went with the model, and this was theirs to answer.
            working.Tell(false, none);
            return (false, false);
        }
        if (!stillSameWorkspace())
        {
            return (false, false);
        }
        await MarkExplorerAsync(session);
        if (!stillSameWorkspace())
        {
            return (false, false);
        }
        ShowMissingJdks();
        return (true, session is { IsStale: false, Snapshot: not null });
    }

    /// <summary>Reads each linked build again whose files changed, one after another, and says of each that is passed over or fails why. Whether one was read, to another model or the same.</summary>
    private async Task<bool> RereadLinksAsync(ProjectSession session, Working working, List<string> failed, CancellationToken token)
    {
        bool reloaded = false;
        BuildStatus? Now(string id) => session.Linked.Statuses.FirstOrDefault(build => build.Id == id);
        bool IsPassedOver(BuildStatus link)
        {
            if (WhyPassedOver(link) is not { } why) return false;
            BuildTool.Append($"Refresh Problems passed over '{link.Called}': {why}.");
            return true;
        }
        foreach (string id in session.Linked.Statuses.Where(build => !build.IsOwn).Select(build => build.Id).ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (Now(id) is not { } link || IsPassedOver(link)) continue;
            if (session.Linked.Builds.FirstOrDefault(build => build.IsLink && PathNames.Same(build.Snapshot.Root, link.Root))?.Snapshot is not { } model) continue;
            if (link.Condition != BuildCondition.Stale && !await Task.Run(() => session.Linked.HaveInputsChanged(model), token)) continue;
            token.ThrowIfCancellationRequested();
            // It may have been unlinked, or its trust taken back, while its files were looked at.
            if (Now(id) is not { Owner: { } owner } still || IsPassedOver(still)) continue;
            working.Say("Reloading changed build files");
            ImportsTaken? taken = session.Linked.TakenOf(owner);
            await session.Linked.ReloadAsync(owner, token);
            token.ThrowIfCancellationRequested();
            if (Now(id) is not { } after) continue;
            if (after is { HasFailed: true, IsImporting: false }) SayNotReloaded(after.Called, after.Reason, failed);
            else if (IsPassedOver(after)) continue;
            // One that was accepted and changed nothing left the very model there was.
            else if (ModelOf(session, owner) is not null && session.Linked.TakenOf(owner) is { } now && taken?.IsSame(now) != true) reloaded = true;
            else SayNotReloaded(after.Called, "Its import was cancelled.", failed);
        }
        return reloaded;
    }

    /// <summary>Why Refresh Problems does not look whether a linked build's files changed; null where it does.</summary>
    private static string? WhyPassedOver(BuildStatus link) => link switch
    {
        { Condition: BuildCondition.Untrusted } => "it is not trusted",
        { Condition: BuildCondition.Unavailable } => "its folder is not there or cannot be read",
        { Condition: BuildCondition.Conflict } => "another build has the same folder",
        { Condition: BuildCondition.Unread } => "its entry in the list of linked builds does not read",
        { IsImporting: true } => "it is being imported",
        { HasModel: false } => "it has no model yet. Reload it first",
        _ => null,
    };

    private void SayNotReloaded(string name, string? reason, List<string> failed)
    {
        failed.Add(name);
        BuildTool.Append($"Could not reload '{name}': {reason ?? "The build tool gave no reason."}");
    }

    private void ReloadCleanOpenFilesFromDisk()
    {
        UiThread.Check();
        foreach (OpenDocument document in documents.Values.Where(d => d.HoldsText).ToList())
        {
            if (document.IsModified)
            {
                continue;
            }
            if (document.Reload(overUnsaved: false))
            {
                FollowInGroups(document);
            }
        }
    }

    private async Task ReloadLanguageModelsForRefreshAsync(WorkspaceSnapshot? snapshot, CancellationToken token)
    {
        ForgetConsoleLinks();
        if (RunningLanguageClient("java") is { } java)
        {
            // Those of all builds where some are linked, which is all there is in a folder without a build of its own.
            JavaModels? all = Session?.Linked.JavaModels;
            if (java.JavaImportProblems.Any(problem => problem.ModuleRoot is null) || (all is not null ? java.NeedsRestartFor(all) : snapshot is not null && java.NeedsRestartFor(snapshot)))
            {
                await StartedClientAsync("java", restart: true).WaitAsync(token);
            }
            else if (all is not null)
            {
                await java.ReloadModelAsync(all, token);
            }
            else if (snapshot is not null)
            {
                await java.ReloadModelAsync(snapshot, Session!.Linked, token);
            }
        }
        if (RunningLanguageClient("kotlin") is { } kotlin)
        {
            await ReloadKotlinAsync(kotlin, snapshot, token);
        }
        StartKotlinWithItsModel();
        RefreshLanguageClasses(forceCompile: true, forceLinks: true);
        if (LanguageSession.KotlinRefresh is { IsCompleted: false } bridge)
        {
            await bridge.WaitAsync(token);
        }
    }

    private async Task RefreshJavaProblemsAsync(JvmLanguageClient java, bool modelJustReloaded, Func<bool> stillItsModel, CancellationToken token)
    {
        await SyncOpenSourcesForClientAsync(java, "java", token);
        long startSequence = diagnosticsSequence;
        string[] previousJavaPaths = [.. workspaceDiagnostics.Keys.Where(path => Language(path) == "java")];

        await java.RefreshJavaDiagnosticsAsync(modelJustReloaded, token);
        token.ThrowIfCancellationRequested();

        // Let every textDocument/publishDiagnostics posted from the reader thread land before pruning unrenewed files.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        token.ThrowIfCancellationRequested();

        if (!stillItsModel())
        {
            return;
        }
        foreach (string path in previousJavaPaths)
        {
            if (publishedDiagnostics.TryGetValue(path, out var state) && state.Sequence > startSequence)
            {
                continue;
            }
            ApplyDiagnostics(path, [], null);
        }
    }

    private async Task<bool> RefreshKotlinProblemsAsync(JvmLanguageClient kotlin, ProjectSession? session, Func<bool> stillItsModel, CancellationToken token)
    {
        await SyncOpenSourcesForClientAsync(kotlin, "kotlin", token);
        if (!kotlin.IsReady)
        {
            await kotlin.WaitUntilReadyAsync(token);
        }
        token.ThrowIfCancellationRequested();
        if (!stillItsModel()) return false;

        string[] openNow = [.. OpenSourcePaths.Where(path => Language(path) == "kotlin")], had = [.. workspaceDiagnostics.Keys.Where(path => Language(path) == "kotlin")];
        WorkspaceSnapshot? of = session is { IsTrusted: true } ? session.Snapshot : null;
        // Where builds are linked a file is left out by one that has its folder, and by none that has the file.
        bool MayBeUsed(WorkspaceSnapshot model) => session is { Linked.HasLinks: false } || session?.Linked.Statuses.Any(build => PathNames.Same(build.Root, model.Root)
            && build.Condition is BuildCondition.Untrusted or BuildCondition.Unavailable or BuildCondition.Conflict) == false;
        WorkspaceSnapshot[] models = of is not null && session is { Linked.HasLinks: false } ? [of] : session is { IsTrusted: true } ? [.. session.Linked.Builds.Select(build => build.Snapshot).Where(MayBeUsed)] : [];
        bool IsLeftOut(string path)
        {
            JvmFileOwners[] owners = [.. models.Select(model => JvmFileOwners.Of(model, path))];
            return owners.Any(owner => owner.IsLeftOut) && !owners.Any(owner => owner is { IsLeftOut: false, First: not null });
        }
        // Closed files that are gone, or that the build leaves out now, have no problems of the project's any more.
        (HashSet<string> openKotlin, HashSet<string> existingKotlin, List<string> gone) Look()
        {
            HashSet<string> open = new(openNow.Select(PathNames.Canonical), PathNames.Comparer), existing = new(PathNames.Comparer);
            List<string> over = [];
            foreach (string path in had)
            {
                token.ThrowIfCancellationRequested();
                if (!open.Contains(path) && (!File.Exists(path) || IsLeftOut(path))) over.Add(path);
                else existing.Add(path);
            }
            return (open, existing, over);
        }
        foreach (WorkspaceSnapshot model in models.Where(model => !ReferenceEquals(model, of))) await model.PrepareQueriesAsync(token).WaitAsync(token);
        (HashSet<string> openKotlin, HashSet<string> existingKotlin, List<string> gone) = of is null ? await Task.Run(Look, token) : await SourceScan.RunAsync(of, Look, token);
        if (!stillItsModel()) return false;
        foreach (string path in gone)
        {
            ApplyDiagnostics(path, [], null);
        }

        if (!kotlin.HasDocumentDiagnostics)
        {
            return false;
        }

        List<string> targets = [];
        HashSet<string> seen = new(PathNames.Comparer);
        foreach (string path in openKotlin)
        {
            if (seen.Add(path)) targets.Add(path);
        }
        foreach (string path in existingKotlin)
        {
            if (seen.Add(path)) targets.Add(path);
        }

        List<IReadOnlyList<string>> closed = [];
        foreach (WorkspaceSnapshot model in models.Where(MayBeUsed))
        {
            closed.Add(await SourceScan.RunAsync(model, () => CollectClosedKotlinFiles(model, PathNames.Canonical(model.Root), seen, MaxKotlinWorkspacePullFiles, token), token));
            if (!stillItsModel()) return false;
        }
        // Each build has its turn, so that a large one does not leave the others unasked.
        int most = targets.Count + MaxKotlinWorkspacePullFiles;
        for (int at = 0; targets.Count < most && closed.Any(files => at < files.Count); at++)
        {
            foreach (IReadOnlyList<string> files in closed)
            {
                if (at < files.Count && targets.Count < most && (closed.Count == 1 || seen.Add(files[at]))) targets.Add(files[at]);
            }
        }

        foreach (string path in targets)
        {
            token.ThrowIfCancellationRequested();
            bool isOpen = openKotlin.Contains(path);
            if (!isOpen && !await Task.Run(() => File.Exists(path), token))
            {
                ApplyDiagnostics(path, [], null);
                continue;
            }
            Passenger.Text.TextDocument? openDoc = FindOpenDocument(path);
            int? versionBefore = openDoc?.Version;
            IReadOnlyList<JvmDiagnostic>? pulled = await kotlin.PullDiagnosticsAsync(path, token);
            token.ThrowIfCancellationRequested();
            if (!stillItsModel()) return false;
            if (pulled is null)
            {
                continue;
            }
            // If the user edited the open document while the pull was in flight, let the newer live publish win.
            if (openDoc is not null && openDoc.Version != versionBefore)
            {
                continue;
            }
            ApplyDiagnostics(path, pulled, versionBefore, kotlin.DiagnosticsOf(path));
        }
        return true;
    }

    private static IReadOnlyList<string> CollectClosedKotlinFiles(
        WorkspaceSnapshot snapshot,
        string canonicalRoot,
        HashSet<string> alreadyQueued,
        int limit,
        CancellationToken token)
    {
        List<string> found = [];
        // Of all sets, each folder once, without what the build leaves out; a folder outside the project is a library's to it.
        foreach ((string file, _) in SourceScan.Files(snapshot, null, token))
        {
            if (JvmLanguageSession.LanguageOf(file) != "kotlin" || alreadyQueued.Contains(file) || !PathNames.Within(file, canonicalRoot))
            {
                continue;
            }
            found.Add(file);
            if (found.Count >= limit)
            {
                break;
            }
        }
        return found;
    }

    private string FormatRefreshedCounts()
    {
        int errors = 0;
        int warnings = 0;
        int total = 0;
        foreach (IReadOnlyList<JvmDiagnostic> list in workspaceDiagnostics.Values)
        {
            total += list.Count;
            foreach (JvmDiagnostic item in list)
            {
                if (item.Severity == JvmDiagnosticSeverity.Error) errors++;
                else if (item.Severity == JvmDiagnosticSeverity.Warning) warnings++;
            }
        }
        string formatted = ProblemsToolWindow.FormatCounts(errors, warnings, total);
        return formatted.Length > 0 ? char.ToLowerInvariant(formatted[0]) + formatted[1..] : formatted;
    }

    /// <summary>Turns the progress ring on Problems' Refresh and the status bar's inspection widget only after a
    /// background re-check round has run longer than <see cref="CheckingRingDelay"/>, and clears it immediately when
    /// checking ends.</summary>
    internal void FollowChecking()
    {
        bool checking = RunningLanguageClients().Any(client => client.IsChecking);
        if (checking)
        {
            if (CheckingRingDelay <= TimeSpan.Zero)
            {
                checkingShows?.Stop();
                if (!checkingShown)
                {
                    checkingShown = true;
                    ShowChecking();
                }
                return;
            }
            if (!checkingShown && checkingShows is not { IsWaiting: true })
            {
                checkingShows?.Stop();
                checkingShows = new Debounce(CheckingRingDelay, () =>
                {
                    if (RunningLanguageClients().Any(client => client.IsChecking) && !checkingShown)
                    {
                        checkingShown = true;
                        ShowChecking();
                    }
                    return Task.CompletedTask;
                });
                checkingShows.Restart();
            }
            return;
        }
        checkingShows?.Stop();
        if (checkingShown)
        {
            checkingShown = false;
            ShowChecking();
        }
    }

    private void ResetCheckingRing()
    {
        checkingShows?.Stop();
        checkingShows = null;
        if (checkingShown)
        {
            checkingShown = false;
            ShowChecking();
        }
    }

    private void ShowChecking()
    {
        bool show = checkingShown && RunningLanguageClients().Any(client => client.IsChecking);
        if (problemsTool is { } tool && !ActionButtons.IsWorking(tool.Refresh))
        {
            ActionButtons.Ring(tool.Refresh, show);
        }
        problemsWorking.IsVisible = show;
    }
}
