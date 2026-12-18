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
        });
        Actions.Add(new EditorAction(AppActions.OpenProfileSnapshot, "Open Snapshot…", () => true,
            () => UnawaitedWork.Observe(OpenProfileSnapshotAsync()))
        {
            Words = ["Open Profile Snapshot", "jfr"],
        });
        AddProfileActions();
        Closed += (_, _) =>
        {
            readingProfile.Cancel();
            openingProfiled.Cancel();
        };
    }

    private Control MakeProfiler()
    {
        ProfilerView view = new() { RecordingsFolder = OwnedRecordings };
        view.OpenSnapshotRequested += (_, _) => UnawaitedWork.Observe(OpenProfileSnapshotAsync());
        view.SnapshotChosen += (_, path) => UnawaitedWork.Observe(OpenProfileSnapshotAsync(path));
        view.RecordingActionRequested += (_, action) => UnawaitedWork.Observe(ActOnRecordingAsync(action));
        view.ShowLive(LiveRecording.Of(Session?.Profiling));
        profilerMade = view;
        view.OpenMethodRequested += (_, request) => UnawaitedWork.Observe(OpenProfiledAsync(request));
        return view;
    }

    /// <summary>Opens a <c>.jfr</c> recording. With no path, asks for one. A folder need not be open, and the file is
    /// never trimmed: it is the person's own. Of two opened one after the other the later is shown, however long either
    /// takes to read, and what went wrong with the earlier is not said.</summary>
    public async Task OpenProfileSnapshotAsync(string? path = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open Snapshot",
                SuggestedStartLocation = Session is null ? null : await StorageProvider.TryGetFolderFromPathAsync(Session.Root),
                FileTypeFilter = [new FilePickerFileType("JFR recording") { Patterns = ["*.jfr"] }, FilePickerFileTypes.All],
            });
            path = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
        }
        string file = path;
        Func<string, CancellationToken, Task<JvmProfileSnapshot>> read = ReadProfile;
        Profiler.ShowProgress($"Reading {Path.GetFileName(file)}…");
        ToolDock.Show(ToolWindowIds.Profiler);
        await readingProfile.Start<(JvmProfileSnapshot? Snapshot, string? Failure)>(async cancel =>
        {
            try
            {
                return (await Task.Run(() => read(file, cancel), cancel), null);
            }
            catch (Exception error) when (error is ProfilerFileMisread or ProfilerFailure or ProfilerMisread or IOException or UnauthorizedAccessException)
            {
                return (null, error.Message);
            }
        }, come =>
        {
            if (come.Snapshot is { } snapshot)
            {
                Profiler.Show(snapshot);
                return;
            }
            Profiler.ShowMessage(come.Failure!);
            StatusText = come.Failure!;
        });
    }

    /// <summary>The folder of the recordings Wayfarer made for the open project, once it has made one.</summary>
    private string? OwnedRecordings() =>
        Session is { } open ? Snapshots.FindOwned(open.ProfilerState) : null;

    /// <summary>Opens a profiled method's source at its line. The newest method asked for is the one opened, and none is
    /// once another folder is open.</summary>
    internal Task OpenProfiledAsync(ProfileOpenRequest request)
    {
        if ((request.Location ?? (request.Method is { } method
            ? new JvmExecutionLocation(method, JvmExecutionLocation.UnknownLine, JvmExecutionLocation.UnknownBytecode, null)
            : null)) is not { } location)
        {
            return Task.CompletedTask;
        }
        if (Session is not { } asked)
        {
            StatusText = "Open a folder to jump to this method's source.";
            return Task.CompletedTask;
        }
        WorkspaceSnapshot? workspace = asked.Snapshot;
        string root = asked.Root;
        JvmLanguageClient[] clients = asked.IsTrusted ? [.. languageClients.Values] : [];
        return openingProfiled.Start(
            cancel => Task.Run(() => new JvmMethodSourceResolver(workspace, root, (query, stop) => ProfileSymbolsAsync(clients, root, query, stop)).ResolveAsync(location, cancel), cancel),
            hit =>
            {
                if (Session != asked)
                {
                    return;
                }
                if (hit is null)
                {
                    StatusText = "No source file was found for this method.";
                }
                else if (hit.Ambiguous)
                {
                    ChooseProfiled(hit, asked);
                }
                else
                {
                    OpenProfiled(hit.Candidates[0]);
                }
            });
    }

    /// <summary>Asks which of the files a method may be in to open, in a menu over the profiler.</summary>
    private void ChooseProfiled(JvmSourceHit hit, ProjectSession asked)
    {
        StatusText = $"This method may be in any of {hit.Candidates.Count} files.";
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

    /// <summary>The symbols the language servers running as the method was asked for have for a name.</summary>
    private static async Task<IReadOnlyList<JvmSymbolHit>> ProfileSymbolsAsync(JvmLanguageClient[] clients, string root, string query, CancellationToken cancel)
    {
        List<JvmSymbolHit> hits = [];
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
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // One server that cannot answer leaves the others' answers.
            }
        }
        return hits;
    }
}
