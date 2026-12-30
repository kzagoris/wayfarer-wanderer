using System.ComponentModel;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>Live profiling from the window: Profile beside Run and Debug, Profile at the caret, Attach Profiler, and the
/// profiler's own buttons while a recording is under way. Each recording written opens in the profiler.</summary>
public sealed partial class EditorWindow
{
    private ProfilerView? profilerMade;

    /// <summary>The recording whose beginning has shown the profiler.</summary>
    private JvmProfilingSession? profilingShown;

    /// <summary>Asks for a JVM to attach to; a test may replace the modal dialog.</summary>
    public Func<AttachProfilerDialog, Task<AttachProfilerChoice?>>? AttachProfilerPrompt { get; set; }

    private static readonly (JvmRecordingAction Action, string Id, string Title)[] RecordingCommands =
    [
        (JvmRecordingAction.GetSnapshot, AppActions.GetProfileSnapshot, "Get Snapshot"),
        (JvmRecordingAction.StopProfiling, AppActions.StopProfiling, "Stop Profiling"),
        (JvmRecordingAction.StopProgram, AppActions.StopProfiledProgram, "Stop Program"),
        (JvmRecordingAction.Detach, AppActions.DetachProfiler, "Detach Profiler"),
    ];

    private void AddProfileActions()
    {
        foreach ((JvmRecordingAction action, string id, string title) in RecordingCommands)
        {
            string? WhyNot() => Session is not { } session ? Refusals.NoFolder : session.WhyNotRecordingAction(action);
            Actions.Add(new EditorAction(id, title, () => WhyNot() is null, () => UnawaitedWork.Observe(ActOnRecordingAsync(action)))
            {
                WhyNot = WhyNot,
                Words = ["Profiler", "JFR", "Recording"],
            });
        }

        Actions.Add(new EditorAction(AppActions.Profile, "Profile", () => WhyNotProfileCurrent() is null, ProfileCurrent)
        {
            WhyNot = WhyNotProfileCurrent,
            Words = ["Run with Profiler", "Flight Recorder", "JFR"],
        });
        Actions.Add(new EditorAction(AppActions.ProfileHere, "Profile at Caret", () => WhyNotProfileHere() is null,
            () => StartCaretTarget(LaunchMode.Profile))
        {
            WhyNot = WhyNotProfileHere,
            TitleNow = () => ProfileHereTarget()?.Label is { } label ? $"Profile '{label}'" : "Profile at Caret",
            Words = ["Profile Test", "Profile main"],
        });
        Actions.Add(new EditorAction(AppActions.AttachProfiler, "Attach Profiler…", () => WhyNotAttachProfiler() is null,
            () => UnawaitedWork.Observe(AttachProfilerInteractiveAsync()))
        {
            WhyNot = WhyNotAttachProfiler,
            Words = ["Attach Profiler to Process", "jcmd"],
        });
        Actions.Add(new EditorAction(AppActions.MemorySnapshot, "Get Memory Snapshot", () => WhyNotMemorySnapshot() is null,
            () => UnawaitedWork.Observe(TakeMemorySnapshotAsync()))
        {
            WhyNot = WhyNotMemorySnapshot,
            Words = ["Heap Dump", "hprof", "Memory"],
        });
    }

    /// <summary>The memory snapshot being taken, to stop it by.</summary>
    private CancellationTokenSource? takingHeap;

    /// <summary>The heap dump being read: the newest one asked for.</summary>
    private readonly LatestWork readingHeap = new();

    private string? WhyNotMemorySnapshot() =>
        Session is not { } session ? Refusals.NoFolder
        : takingHeap is not null ? "A memory snapshot is being taken already"
        : session.WhyNotMemorySnapshot;

    /// <summary>Get Memory Snapshot: the running program's heap dumped, read and shown in the profiler's Memory page, which
    /// says meanwhile that the program stands still.</summary>
    internal async Task TakeMemorySnapshotAsync()
    {
        if (Session is not { } session || WhyNotMemorySnapshot() is not null)
        {
            StatusText = (WhyNotMemorySnapshot() ?? Refusals.NoFolder) + ".";
            return;
        }
        MemoryView view = Profiler.Memory;
        readingHeap.Cancel();
        using CancellationTokenSource mine = new();
        takingHeap = mine;
        Profiler.ShowPage(ProfilerPage.Memory);
        ToolDock.Show(ToolWindowIds.Profiler);
        view.ShowBusy("Taking a memory snapshot. " + JvmHeapCapture.Notice);
        view.OfferSnapshot(WhyNotMemorySnapshot());
        string? failed = null;
        try
        {
            Progress<string> told = new(words =>
            {
                if (takingHeap == mine && Session == session && !mine.IsCancellationRequested)
                {
                    view.ShowBusy(words);
                }
            });
            MemorySnapshot taken = await session.TakeMemorySnapshotAsync(view.Policy, told, mine.Token);
            if (!closing && Session == session && !mine.IsCancellationRequested)
            {
                view.Add(taken);
            }
            else
            {
                taken.LetGo("The memory snapshot was cancelled or its workspace was replaced.");
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped, or the folder was closed.
        }
        catch (Exception error) when (error is ProfilerFailure or ProfilerFileMisread or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            failed = error.Message;
        }
        finally
        {
            if (takingHeap == mine)
            {
                takingHeap = null;
            }
        }
        if (JvmHeapCapture.CleanupWarningFor(session.ProfilerState) is { } cleanupWarning)
        {
            failed = failed is null ? cleanupWarning : $"{failed} {cleanupWarning}";
        }
        if (closing || Session != session)
        {
            return;
        }
        view.ShowBusy(failed, over: true);
        StatusText = failed ?? StatusText;
        view.OfferSnapshot(WhyNotMemorySnapshot());
    }

    /// <summary>Opens a heap dump in the profiler's Memory page; with no path, asks for one. It needs no folder open and none
    /// trusted, for nothing is run. Of two opened one after the other the later is shown.</summary>
    public async Task OpenHeapDumpAsync(string? path = null)
    {
        path ??= await PickSnapshotAsync("Open Heap Dump", HeapDumps);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        MemoryView view = Profiler.Memory;
        Profiler.ShowPage(ProfilerPage.Memory);
        ToolDock.Show(ToolWindowIds.Profiler);
        if (takingHeap is not null)
        {
            StatusText = "A memory snapshot is being taken. Open the heap dump once it is done, or cancel it first.";
            return;
        }
        string file = path;
        view.ShowBusy($"Reading {Path.GetFileName(file)}…");
        HeapReferencePolicy policy = view.Policy;
        long asked = ++heapReads;
        Progress<HprofReadProgress> told = new(progress =>
        {
            if (asked == heapReads && readingHeap.IsRunning)
            {
                view.ShowBusy($"{Path.GetFileName(file)}: {progress.Text}");
            }
        });
        await readingHeap.Start<(MemorySnapshot? Snapshot, string? Failure)>(async cancel =>
        {
            try
            {
                return (await HprofReader.ReadAsync(file, policy, told, cancel), null);
            }
            catch (Exception error) when (error is ProfilerFileMisread or ProfilerFailure or IOException or UnauthorizedAccessException)
            {
                return (null, error.Message);
            }
        }, come =>
        {
            view.ShowBusy(come.Failure, over: true);
            if (come.Snapshot is { } snapshot)
            {
                view.Add(snapshot);
                return;
            }
            StatusText = come.Failure!;
        });
    }

    private long heapReads;

    /// <summary>Cancel on the Memory page: what is being read is given up, and what is being taken is stopped.</summary>
    private void CancelMemoryWork()
    {
        if (readingHeap.Cancel())
        {
            profilerMade?.Memory.ShowBusy(null);
        }
        takingHeap?.Cancel();
    }

    private string? WhyNotAttachProfiler() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsProfiling ? $"'{session.Profiling!.Target}' is being profiled"
        : session.IsProfilerStarting ? "The profiler is starting already"
        : null;

    private string? WhyNotProfile() =>
        WhyNotAttachProfiler() ?? (Session!.IsRunning ? "A build or run is under way" : null);

    private string? WhyNotProfileCurrent() =>
        WhyNotProfile()
        ?? WhyNotOfShell("runs no JVM of its own to profile: choose a main class, or use Attach Profiler")
        ?? WhyNotChosenRun()?.TrimEnd('.')
        ?? WhyNotSteps()
        ?? (SelectedGradleRun() is not null ? "A Gradle task configuration runs its own programs: choose a main class, or use Attach Profiler"
            : Session is { IsTrusted: true, Linked.HasLinks: true } && WhyNotCurrentFile() is { } refused ? refused.TrimEnd('.')
            : Session!.Linked.Builds.Count == 0 ? Session.WhyNoBuild
            : CurrentRun() is not var (of, launch) ? "No main class was found in this workspace"
            : WhyNotCurrentFile()?.TrimEnd('.') ?? WhyNotProfileLaunch(of.Snapshot, launch));

    /// <summary>Why a main class cannot be profiled as it is launched: by the configuration saved for it, where one is.</summary>
    private string? WhyNotProfileLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch) =>
        JvmProfilingLaunch.WhyNot(snapshot, Session!.SavedLaunch(snapshot, launch) ?? launch);

    /// <summary>Why a <c>main</c>, a test class or a test method cannot be profiled, whatever else the window does.</summary>
    private string? WhyNotProfileTarget(WorkspaceSnapshot snapshot, TestCaretTarget? target) =>
        target?.WhyNot is { } whyNot ? whyNot.TrimEnd('.')
        : target?.MainClass is { } main ? WhyNotProfileLaunch(snapshot, new JvmLaunchConfiguration { Module = target.ModuleId, MainClass = main, SourceSet = target.SourceSet, Owner = target.Owner })
        : target?.Selector is { } selector ? JvmProfilingLaunch.WhyNotTests(snapshot, selector)
        : null;

    /// <summary>In a folder not trusted yet nothing is known of its programs: the action asks for trust first.</summary>
    private string? WhyNotProfileHere() =>
        WhyNotProfile()
        ?? (!Session!.IsTrusted ? null
            : Session.Linked.Builds.Count == 0 ? Session.WhyNoBuild ?? "The project is not imported yet"
            : ProfileHereTarget() is not { } target ? "Place the caret in a main method, a test method or a test class"
            : target.WhyNot is { } whyNot ? whyNot.TrimEnd('.')
            : ModelOf(Session, target.Owner) is { } snapshot ? WhyNotProfileTarget(snapshot, target) : "The project is not imported yet");

    /// <summary>What the caret is in that runs in one JVM: a <c>main</c>, or one test class or method.</summary>
    private TestCaretTarget? ProfileHereTarget() =>
        ResolveCaretTarget() is { } target
        && (target.WhyNot is not null || target.MainClass is not null || (target.Selector is { } selector && JvmProfilingLaunch.WhyNotTests(selector) is null)) ? target : null;

    /// <summary>Starts a profiled main-class launch for an agent through <see cref="ProjectSession"/> and keeps toolbar and tool windows synced.</summary>
    internal ProfilingCoordinator.Launch StartProfileForAgent(ProjectSession session, JvmLaunchConfiguration configuration,
        JvmProfilingPreset preset, CancellationToken cancel = default)
    {
        UiThread.Check();
        ToolDock.ShowBehind(ToolWindowIds.Profiler);
        lastLaunch = LaunchMode.Profile;
        lastOfBuild = configuration.Owner is null ? null : configuration;
        MainRunPage().Console.Reset();
        ProfilingCoordinator.Launch running = session.StartProfile(configuration, preset, cancel);
        UpdateToolbar();
        _ = running.Completion.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    private void ProfileCurrent()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("profile", "Profile", ProfileCurrent));
            return;
        }
        if (Session is null || WhyNotProfileCurrent() is not null)
        {
            StatusText = (WhyNotProfileCurrent() ?? Refusals.NoFolder) + ".";
            return;
        }
        lastLaunch = LaunchMode.Profile;
        UnawaitedWork.Observe(RunCurrentAsync(LaunchMode.Profile));
    }

    private async Task AttachProfilerInteractiveAsync()
    {
        if (Session is { IsTrusted: false })
        {
            await EnsureTrustedAndRunAsync("profile", "Attach Profiler", () => UnawaitedWork.Observe(AttachProfilerInteractiveAsync()));
            return;
        }
        if (Session is not { } session || WhyNotAttachProfiler() is not null)
        {
            return;
        }
        AttachProfilerDialog dialog = new(session.ListLocalJvmsAsync);
        AttachProfilerChoice? choice = AttachProfilerPrompt is { } ask ? await ask(dialog) : await dialog.ShowDialog<AttachProfilerChoice?>(this);
        if (choice is null || Session != session)
        {
            return;
        }
        Profiler.ShowProgress($"Attaching to {choice.Process.MainClass} ({choice.Process.Pid})…");
        ToolDock.Show(ToolWindowIds.Profiler);
        await ProfileOrSayAsync(() => session.AttachProfilerAsync(choice.Process, choice.Preset));
    }

    /// <summary>Does something of the profiler's, what went wrong said in its window and the status bar.</summary>
    /// <param name="recorded">The recording it is asked of: nothing is said of one that another has followed.</param>
    private async Task ProfileOrSayAsync(Func<Task> act, JvmProfilingSession? recorded = null)
    {
        ProjectSession? asked = Session;
        try
        {
            await act();
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception error) when (error is ProfilerFailure or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (Session == asked && !closing && (recorded is null || asked?.Profiling == recorded))
            {
                SayProfiling(error.Message);
            }
        }
    }

    /// <summary>Says something of a recording, whatever snapshot is shown left as it is.</summary>
    private void SayProfiling(string words)
    {
        Profiler.ShowProgress(words);
        ToolDock.ShowBehind(ToolWindowIds.Profiler);
        StatusText = words;
    }

    private Task ActOnRecordingAsync(JvmRecordingAction action) => Session is not { } session ? Task.CompletedTask : ActOnRecordingAsync(session, session.Profiling, action);

    private Task ActOnRecordingAsync(ProjectSession session, JvmProfilingSession? recorded, JvmRecordingAction action) => ProfileOrSayAsync(async () =>
    {
        switch (action)
        {
            case JvmRecordingAction.GetSnapshot:
                string snapshot = await session.SnapshotProfilingAsync();
                if (Session == session && session.Profiling == recorded)
                {
                    await OpenRecordingAsync(snapshot, null, session.BuildRecorded(recorded));
                }
                break;
            // What ends a recording has its file opened as the recording's end is heard of (FollowProfiling).
            case JvmRecordingAction.StopProfiling:
                await session.StopProfilingAsync();
                break;
            case JvmRecordingAction.StopProgram:
                await session.StopProfiledProgramAsync();
                break;
            case JvmRecordingAction.Detach:
                await session.DetachProfilerAsync();
                break;
        }
    }, recorded);

    /// <summary>The profiler's bar follows the session's recording, and the file each one ends with is opened.</summary>
    private void FollowProfiling(ProjectSession session)
    {
        profilingShown = null;
        profilerMade?.ShowLive(null);
        session.ProfilingChanged += () =>
        {
            if (Session != session || closing)
            {
                return;
            }
            Profiler.ShowLive(CurrentRecording());
            if (session.Profiling is { } recorded && recorded != profilingShown)
            {
                profilingShown = recorded;
                // Beside the console or the tests it records, where both are kept in one place.
                ToolDock.ShowBeside(ToolWindowIds.Profiler, session.IsTestRunActive ? ToolWindowIds.Tests : ToolWindowIds.Run);
            }
            UpdateToolbar();
        };
        session.ProfilingEnded += (recorded, file) =>
        {
            if (Session != session || closing)
            {
                return;
            }
            if (file is not null)
            {
                UnawaitedWork.Observe(OpenEndedAsync(file));
            }
            else
            {
                SayProfiling(recorded.Problem ?? (recorded.State == JvmRecordingState.Detached ? $"Detached from {recorded.Target}."
                    : recorded.Ownership == JvmRecordingOwnership.Attached ? $"{recorded.Target} ended. What was recorded since the last snapshot ended with it."
                    : $"No recording of {recorded.Target} was written: the program did not start, or was ended before it could write one."));
            }

            async Task OpenEndedAsync(string path)
            {
                await OpenRecordingAsync(path, recorded);
                // Said after it, as opening a recording says its own.
                if (recorded.Problem is { } problem && Session == session && session.Profiling == recorded && !closing)
                {
                    SayProfiling(problem);
                }
            }
        };
    }
}
