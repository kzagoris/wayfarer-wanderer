using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    /// <summary>The recording being read for the profiler: the newest one asked for.</summary>
    private readonly LatestWork readingProfile = new();

    /// <summary>The profiled method whose source is being looked for: the newest one asked for.</summary>
    private readonly LatestWork openingProfiled = new();

    /// <summary>The profiler. Built the first time it is shown or asked for.</summary>
    public ProfilerView Profiler => (ProfilerView)ToolDock[ToolWindowIds.Profiler].Content;

    /// <summary>Reads a recording. A test puts one of its own here to say when each is read.</summary>
    internal Func<string, CancellationToken, Task<JvmProfileSnapshot>> ReadProfile { get; set; } = JfrSnapshotReader.ReadAsync;

    private void AddProfiler()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Profiler, "Profiler", IconKeys.Profile, MakeProfiler, ToolAnchor.BottomLeft)
        {
            Action = AppActions.ShowProfiler,
            ActionTitle = "Profiler Tool Window",
            ExpandAll = () => Profiler.ExpandAll(),
            CollapseAll = () => Profiler.CollapseAll(),
            TreeShown = () => profilerMade is { HasTree: true },
        });
        Actions.Add(new EditorAction(AppActions.OpenProfileSnapshot, "Open Snapshot…", () => true,
            () => UnawaitedWork.Observe(OpenProfileSnapshotAsync()))
        {
            Words = ["Open Profile Snapshot", "Open Heap Dump", "jfr", "hprof"],
        });
        AddProfileActions();
        Closed += (_, _) =>
        {
            readingProfile.Cancel();
            openingProfiled.Cancel();
            CancelMemoryWork();
            profilerMade?.Memory.Clear();
        };
    }

    private LiveRecording? CurrentRecording() => Session is { } session
        ? LiveRecording.Of(session.Profiling, session.WhyNotRecordingAction) : null;

    private Control MakeProfiler()
    {
        ProfilerView view = new() { RecordingsFolder = OwnedRecordings };
        view.OpenSnapshotRequested += (_, _) => UnawaitedWork.Observe(OpenProfileSnapshotAsync());
        view.SnapshotChosen += (_, path) => UnawaitedWork.Observe(OpenProfileSnapshotAsync(path));
        view.RecordingActionRequested += (_, action) => Actions.TryExecute(RecordingCommands.Single(command => command.Action == action).Id);
        view.ShowLive(CurrentRecording());
        profilerMade = view;
        view.Memory.SnapshotRequested += (_, _) => UnawaitedWork.Observe(TakeMemorySnapshotAsync());
        view.Memory.OpenRequested += (_, _) => UnawaitedWork.Observe(OpenHeapDumpAsync());
        view.Memory.CancelRequested += (_, _) => CancelMemoryWork();
        view.Memory.ClassOpenRequested += (_, name) => UnawaitedWork.Observe(
            OpenProfiledAsync(new ProfileOpenRequest(new JvmMethodId(0, name, "<init>", "()V"), null), "class"));
        view.Memory.OfferSnapshot(WhyNotMemorySnapshot());
        if (Session is { } current)
        {
            JvmHeapCapture.CleanupFolderLeftovers(current.ProfilerState);
            if (JvmHeapCapture.CleanupWarningFor(current.ProfilerState) is { } warning)
            {
                view.Memory.ShowBusy(warning, over: true);
            }
        }
        view.OpenMethodRequested += (_, request) => UnawaitedWork.Observe(OpenProfiledAsync(request, of: profileShownOf));
        return view;
    }

    /// <summary>Opens a <c>.jfr</c> recording, or a heap dump in the Memory page (<see cref="OpenHeapDumpAsync"/>). With no
    /// path, asks for one. A folder need not be open, and the file is never trimmed: it is the person's own. Of two opened one after the other the later is shown, however long either
    /// takes to read, and what went wrong with the earlier is not said.</summary>
    public Task OpenProfileSnapshotAsync(string? path = null) => OpenRecordingAsync(path, null);

    private readonly ProfileAnalysisService profileAnalysis = new();

    internal Task<JvmProfileSnapshot> AnalyzeRecordingAsync(JvmProfilingSession recording, string path, CancellationToken cancel) =>
        profileAnalysis.ReadAsync(recording, path, ReadProfile, cancel);

    /// <summary>The build that the recording shown is of; null for a file that is not known to be of any.</summary>
    private SelectedBuild? profileShownOf;

    private async Task OpenRecordingAsync(string? path, JvmProfilingSession? recording, SelectedBuild? of = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            path = await PickSnapshotAsync("Open Snapshot", new FilePickerFileType("Recordings and heap dumps") { Patterns = ["*.jfr", "*.hprof"] });
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
        }
        string file = path;
        // A heap dump by its name, or by what is in it, whatever it is called.
        if (file.EndsWith(".hprof", StringComparison.OrdinalIgnoreCase)
            || (!file.EndsWith(".jfr", StringComparison.OrdinalIgnoreCase) && await Task.Run(() => HprofReader.IsHeapDump(file))))
        {
            await OpenHeapDumpAsync(file);
            return;
        }
        if (Profiler.Page == ProfilerPage.Memory)
        {
            Profiler.ShowPage(ProfilerPage.CallTree);
        }
        Func<string, CancellationToken, Task<JvmProfileSnapshot>> read = ReadProfile;
        Profiler.ShowProgress($"Reading {Path.GetFileName(file)}…");
        ToolDock.Show(ToolWindowIds.Profiler);
        await readingProfile.Start<(JvmProfileSnapshot? Snapshot, string? Failure)>(async cancel =>
        {
            try
            {
                return (recording is null
                    ? await Task.Run(() => read(file, cancel), cancel)
                    : await AnalyzeRecordingAsync(recording, file, cancel), null);
            }
            catch (Exception error) when (error is ProfilerFileMisread or ProfilerFailure or ProfilerMisread or IOException or UnauthorizedAccessException)
            {
                return (null, error.Message);
            }
        }, come =>
        {
            if (recording is not null && Session?.Profiling != recording)
            {
                // A manual open is independent of the workspace. A final recording belongs to its launch.
                profileShownOf = null;
                Profiler.Show(null);
                return;
            }
            if (come.Snapshot is { } snapshot)
            {
                profileShownOf = of ?? Session?.BuildRecorded(recording);
                Profiler.Show(snapshot);
                return;
            }
            Profiler.ShowMessage(come.Failure!);
            StatusText = come.Failure!;
        });
    }

    private static readonly FilePickerFileType HeapDumps = new("Java heap dump") { Patterns = ["*.hprof"] };

    /// <summary>Asks for a file to open; null where none was chosen.</summary>
    private async Task<string?> PickSnapshotAsync(string title, FilePickerFileType kind)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = Session is null ? null : await StorageProvider.TryGetFolderFromPathAsync(Session.Root),
            FileTypeFilter = [kind, FilePickerFileTypes.All],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>The folder of the recordings Wayfarer made for the open project, once it has made one.</summary>
    private string? OwnedRecordings() =>
        Session is { } open ? Snapshots.FindOwned(open.ProfilerState) : null;

    /// <summary>Opens a profiled method's source at its line. The newest method asked for is the one opened, and none is
    /// once another folder is open.</summary>
    /// <param name="what">What it is said to be where its source is not found.</param>
    /// <param name="of">The build it is of; null where that is not known.</param>
    internal Task OpenProfiledAsync(ProfileOpenRequest request, string what = "method", SelectedBuild? of = null)
    {
        if ((request.Location ?? (request.Method is { } method
            ? new JvmExecutionLocation(method, JvmExecutionLocation.UnknownLine, JvmExecutionLocation.UnknownBytecode, null)
            : null)) is not { } location)
        {
            return Task.CompletedTask;
        }
        if (Session is not { } asked)
        {
            StatusText = $"Open a folder to jump to this {what}'s source.";
            return Task.CompletedTask;
        }
        Func<JvmMethodSourceResolver> resolver = CaptureProfileSourceResolver(asked, of);
        string? notYet = null;
        return openingProfiled.Start(
            cancel => Task.Run(async () =>
            {
                try { return await resolver().ResolveAsync(location, cancel); }
                catch (KotlinAnswerNotCurrentException none)
                {
                    notYet = none.Message;
                    return null;
                }
            }, cancel),
            hit =>
            {
                if (Session != asked)
                {
                    return;
                }
                if (hit is null)
                {
                    StatusText = notYet ?? $"No source file was found for this {what}.";
                }
                else if (hit.Ambiguous)
                {
                    ChooseProfiled(hit, asked, what);
                }
                else
                {
                    OpenProfiled(hit.Candidates[0]);
                }
            });
    }

    /// <summary>Asks which of the files a method may be in to open, in a menu over the profiler.</summary>
    private void ChooseProfiled(JvmSourceHit hit, ProjectSession asked, string what)
    {
        StatusText = $"This {what} may be in any of {hit.Candidates.Count} files.";
        ContextMenu menu = new()
        {
            ItemsSource = hit.Candidates.Select(candidate => ListMenus.Item(Path.GetRelativePath(asked.Root, candidate.Path), () =>
            {
                if (Session == asked)
                {
                    OpenProfiled(candidate);
                }
            })).ToArray(),
        };
        ProfiledChoices = menu;
        menu.Closed += (_, _) => ProfiledChoices = ProfiledChoices == menu ? null : ProfiledChoices;
        menu.Open(Profiler);
    }

    /// <summary>The menu of the files a method may be in, while it is open.</summary>
    internal ContextMenu? ProfiledChoices { get; private set; }

    private void OpenProfiled(JvmSourceCandidate source)
    {
        try
        {
            OpenSource(source.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Gone since it was found.
            StatusText = error.Message;
            return;
        }
        if (source.Line > 0)
        {
            Editor.GoTo(new TextPosition(source.Line - 1, 0));
        }
    }

    /// <summary>Optional test hook to supply a custom <see cref="JvmMethodSourceResolver"/> for MCP profiling.</summary>
    internal Func<ProjectSession, JvmMethodSourceResolver>? ProfileSourceResolverFactory { get; set; }

    /// <summary>Creates a source resolver for profiled methods in <paramref name="session"/>, using its source roots and
    /// falling back to trusted language servers when running. Where builds are linked they are those of the build it was recorded in, by the model it
    /// was started with, or of every build where that is not known.</summary>
    internal Func<JvmMethodSourceResolver> CaptureProfileSourceResolver(ProjectSession session, SelectedBuild? of = null)
    {
        if (ProfileSourceResolverFactory is { } factory)
        {
            return () => factory(session);
        }
        WorkspaceSnapshot? workspace = session.Snapshot;
        string root = session.Root;
        JvmLanguageClient[] clients = session.IsTrusted ? [.. languageClients.Values] : [];
        if (session.Linked.HasLinks || of is { Owner: not null })
        {
            SelectedBuild[] builds = [.. session.Linked.Builds];
            if (of is { Owner: { } owner })
            {
                // The opened folder holds its links: a file of one is none of its own build's.
                string[] others = [.. builds.Where(build => !SelectionOwners.Same(build.Owner, owner)).Select(build => build.Snapshot.Root).Where(other => PathNames.IsUnder(other, of.Snapshot.Root))];
                return () => new JvmMethodSourceResolver(of.Snapshot, of.Snapshot.Root,
                    async (query, stop) => [.. (await ProfileSymbolsAsync(clients, root, query, stop)).Where(hit => !others.Any(other => PathNames.IsUnder(hit.Path, other)))]);
            }
            if (builds.Length > 0)
            {
                return () => JvmMethodSourceResolver.OfAll([.. builds.Select(build => build.Snapshot)], root, (query, stop) => ProfileSymbolsAsync(clients, root, query, stop));
            }
        }
        return () => new JvmMethodSourceResolver(workspace, root, (query, stop) => ProfileSymbolsAsync(clients, root, query, stop));
    }

    /// <summary>The symbols the language servers running as the method was asked for have for a name.</summary>
    private static async Task<IReadOnlyList<JvmSymbolHit>> ProfileSymbolsAsync(JvmLanguageClient[] clients, string root, string query, CancellationToken cancel)
    {
        List<JvmSymbolHit> hits = [];
        KotlinAnswerNotCurrentException? notYet = null;
        foreach (JvmLanguageClient client in clients.Where(client => !client.HasExited))
        {
            try
            {
                JsonElement answer = await client.OwnSymbolsAsync(query, cancel);
                foreach (SymbolRow row in WorkspaceSymbols(answer, root))
                {
                    hits.Add(new JvmSymbolHit(row.Name, row.Detail, row.Path, row.Position.Line + 1));
                }
            }
            catch (KotlinAnswerNotCurrentException none) { notYet = none; }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // One server that cannot answer leaves the others' answers.
            }
        }
        return hits.Count == 0 && notYet is not null ? throw notYet : hits;
    }
}
