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

    private void AddProfileActions()
    {
        Actions.Add(new EditorAction(AppActions.Profile, "Profile", () => WhyNotProfileCurrent() is null, ProfileCurrent)
        {
            WhyNot = WhyNotProfileCurrent,
            Words = ["Run with Profiler", "Flight Recorder", "JFR"],
        });
        Actions.Add(new EditorAction(AppActions.ProfileHere, "Profile at Caret", () => WhyNotProfileHere() is null,
            () => StartTarget(LaunchMode.Profile, ResolveCaretTarget()))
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
        ?? (SelectedGradleRun() is not null ? "A Gradle task configuration runs its own programs: choose a main class, or use Attach Profiler"
            : Session!.Snapshot is not { } snapshot ? null
            : CurrentLaunch() is not { } launch ? "No main class was found in this workspace"
            : WhyNotProfileLaunch(snapshot, launch));

    /// <summary>Why a main class cannot be profiled as it is launched: by the configuration saved for it, where one is.</summary>
    private string? WhyNotProfileLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch) =>
        JvmProfilingLaunch.WhyNot(snapshot, Session!.SavedLaunch(launch.Module, launch.MainClass) ?? launch);

    /// <summary>Why a <c>main</c>, a test class or a test method cannot be profiled, whatever else the window does.</summary>
    private string? WhyNotProfileTarget(WorkspaceSnapshot snapshot, TestCaretTarget? target) =>
        target?.MainClass is { } main ? WhyNotProfileLaunch(snapshot, new JvmLaunchConfiguration { Module = target.ModuleId, MainClass = main })
        : target?.Selector is { } selector ? JvmProfilingLaunch.WhyNotTests(snapshot, selector)
        : null;

    /// <summary>In a folder not trusted yet nothing is known of its programs: the action asks for trust first.</summary>
    private string? WhyNotProfileHere() =>
        WhyNotProfile()
        ?? (!Session!.IsTrusted ? null
            : Session.Snapshot is not { } snapshot ? "The project is not imported yet"
            : ProfileHereTarget() is not { } target ? "Place the caret in a main method, a test method or a test class"
            : WhyNotProfileTarget(snapshot, target));

    /// <summary>What the caret is in that runs in one JVM: a <c>main</c>, or one test class or method.</summary>
    private TestCaretTarget? ProfileHereTarget() =>
        ResolveCaretTarget() is { } target
        && (target.MainClass is not null || (target.Selector is { } selector && JvmProfilingLaunch.WhyNotTests(selector) is null)) ? target : null;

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
                    await OpenProfileSnapshotAsync(snapshot);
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
            Profiler.ShowLive(LiveRecording.Of(session.Profiling));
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
                await OpenProfileSnapshotAsync(path);
                // Said after it, as opening a recording says its own.
                if (recorded.Problem is { } problem && Session == session && session.Profiling == recorded && !closing)
                {
                    SayProfiling(problem);
                }
            }
        };
    }
}
