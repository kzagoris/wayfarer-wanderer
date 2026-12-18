// From Passenger ebfb2ddc0514 src/Passenger.App/Mcp/PassengerTools.Workflow.cs, MIT (notices/Passenger/LICENSE): bounded
// profile tool response shape, MemoryWithoutSeconds guard, and top/seconds/attach/memory parameter contract adapted to
// Wayfarer's JFR and HPROF profiling sessions.
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Mcp;

public sealed partial class WayfarerTools
{
    /// <summary>Default duration when attaching without explicit <c>seconds</c>.</summary>
    internal const int DefaultAttachSeconds = 5;

    /// <summary>Maximum allowed profiling duration when <c>seconds</c> is provided.</summary>
    internal const int MaxProfileSeconds = 600;

    /// <summary>Maximum wait for an unbounded launch profile (when <c>seconds</c> is omitted).</summary>
    internal const int MaxUnboundedProfileSeconds = 300;

    /// <summary>Maximum number of entries kept in hot spot, allocation, and heap type lists.</summary>
    internal const int MaxProfileTop = 200;

    /// <summary>Maximum frames returned for the busiest thread's hot path.</summary>
    internal const int MaxHotPathDepth = 64;

    /// <summary>Maximum number of warnings kept in a <see cref="ProfileInfo"/> response.</summary>
    internal const int MaxProfileWarnings = 20;

    /// <summary>Maximum character length of a single warning before truncation.</summary>
    internal const int MaxProfileWarningLength = 300;

    /// <summary>Maximum combined character budget reserved for warnings in a <see cref="ProfileInfo"/> response.</summary>
    internal const int MaxProfileWarningsTotalLength = 4_000;

    /// <summary>Maximum character length of scalar metadata fields (path, notes, reasons, notice).</summary>
    internal const int MaxProfileScalarLength = 500;

    /// <summary>Maximum character length of an individual method, type, or source name.</summary>
    internal const int MaxProfileSymbolLength = 300;

    /// <summary>How long to wait for a launched or attached recording to finish writing its file on teardown.</summary>
    private static readonly TimeSpan ProfileEndLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait for a cancelled launch preparation/teardown to release its session slot.</summary>
    private static readonly TimeSpan ProfileCancelLimit = TimeSpan.FromSeconds(15);

    private static readonly Regex HexAddressRegex = new(@"0[xX][0-9a-fA-F]+", RegexOptions.Compiled);
    private static readonly Regex RawProcessIdRegex = new(@"\b(?:process|pid)\s*[:=#]?\s*\d+\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex JcmdListLineRegex = new(@"^\s*\d+\s+(?:[A-Za-z_][\w$.-]*[/\\])?(?:[A-Za-z_][\w$]*\.[A-Za-z0-9_.$]+|\S+\.jar)\b", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Why profile takes no memory snapshot without seconds: it is read from the program as it runs.</summary>
    public const string MemoryWithoutSeconds = "A memory snapshot is read from the program as it runs, once seconds have passed; "
        + "without seconds the profile lasts until the program ends (or the default attach window), so give seconds with memory";

    [McpServerTool(Name = McpTools.Profile, Title = "Profile a configuration or running JVM", Destructive = true), Description(
        "Profiles a main class configuration from its start with JDK Flight Recorder (JFR), saving modified files and building " +
        "first, until it ends (at most 5 minutes) or for seconds (1–600, then stopping the launched program cleanly). " +
        "Returns duration, metric kind, sample count and quality, thread count, the .jfr snapshot path, top hot spots with " +
        "workspace-relative path:line where resolved, the busiest thread's hot path, allocation summary, GC summary, and any warnings. " +
        "With memory true (requires seconds for both launch and attach), captures a live heap dump before stopping, returning " +
        "bounded top heap types with estimated sizes (temp .hprof is deleted). " +
        "With attach true, attaches only to the workspace's active Run or Debug JVM when a verified workspace-owned PID is available " +
        "(leaving it running afterwards; omit configuration and arguments; defaults to 5 seconds when seconds is omitted).")]
    public Task<ProfileInfo> Profile(
        string? configuration = null,
        string? arguments = null,
        [Description("Duration in seconds (1–600). Required when memory is true; defaults to 5 when attach is true and memory is false.")] int? seconds = null,
        [Description("How many hot spots, allocation types and heap types to return (1–200)")] int top = 25,
        [Description("With seconds: a heap memory snapshot too, returning top heap types by estimated size")] bool memory = false,
        [Description("Attach to the workspace's active Run or Debug JVM instead of launching a configuration, leaving it running")] bool attach = false,
        [Description("Recording preset: default or high-detail")] string? preset = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        (int clampedTop, int? clampedSeconds, JvmProfilingPreset chosenPreset) = ValidateProfileArguments(
            configuration, arguments, seconds, top, memory, attach, preset);

        ProjectSession session;
        if (attach)
        {
            await OpenedAsync(cancel);
            session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
            if (!session.IsTrusted)
            {
                throw new InvalidOperationException(Refusals.Untrusted);
            }
        }
        else
        {
            session = await WithServerAsync((say, within) => window.AgentSessionAsync(say, within), cancel);
        }
        EnsureCurrent(session, cancel);

        if (session.IsProfiling || session.IsProfilerStarting)
        {
            throw new InvalidOperationException("A profiling session is already under way: stop profiling it first");
        }

        List<string> warnings = [];
        JvmProfilingSession? running = null;
        Task<ProcessResult>? launchedTask = null;
        Task<string?>? finalizeTask = null;
        CancellationTokenSource? launchCts = null;
        bool ownLaunch = false;
        CapturedHeapSummary? heapSummary = null;
        string? heapNote = null;
        string label;
        bool hitUnboundedCap = false;

        try
        {
            if (attach)
            {
                try
                {
                    running = await session.AttachProfilerToActiveAsync(chosenPreset, cancel);
                }
                catch (ProfilerFailure error)
                {
                    throw new InvalidOperationException(SanitizeProfileDiagnostic(error), error);
                }
                label = running.Target;
            }
            else
            {
                if (session.IsRunning)
                {
                    throw new InvalidOperationException("A build or run is already under way: stop ends it");
                }
                (GradleRunConfiguration? gradle, JvmLaunchConfiguration? main, string resolvedLabel) =
                    await window.ResolveAgentLaunchAsync(configuration, arguments, forDebug: false, cancel);
                if (gradle is not null)
                {
                    throw new InvalidOperationException(
                        $"'{gradle.Name}' is a Gradle task configuration, which runs its own programs without a trackable workspace-owned PID: "
                        + "name a main class configuration, or run it under Debug before using attach: true");
                }
                label = resolvedLabel;
                if (session.Snapshot is { } snap && JvmProfilingLaunch.WhyNot(snap, main!) is { } whyNot)
                {
                    throw new InvalidOperationException(whyNot);
                }
                await window.WaitForAgentLaunchPreparedAsync(cancel);
                EnsureCurrent(session, cancel);
                if (session.IsRunning)
                {
                    throw new InvalidOperationException("A build or run is already under way: stop ends it");
                }
                if (session.IsProfiling || session.IsProfilerStarting)
                {
                    throw new InvalidOperationException("A profiling session is already under way: stop profiling it first");
                }
                EnsureAllSaved();
                window.EnsureAgentLaunchJdkReady(session, main!);

                AgentCall.Say($"Starting profile of {label}");
                // Retain launch ownership before starting preparation so cancellation during compilation always tears down cleanly.
                ownLaunch = true;
                launchCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                running = await StartAndAwaitSessionAsync(
                    session,
                    main!,
                    chosenPreset,
                    launchCts.Token,
                    task => launchedTask = task,
                    started => running = started,
                    cancel);
            }

            System.Diagnostics.Stopwatch samplingElapsed = System.Diagnostics.Stopwatch.StartNew();
            int? waitSeconds = attach ? (clampedSeconds ?? DefaultAttachSeconds) : clampedSeconds;
            if (waitSeconds is { } lasting)
            {
                AgentCall.Say(string.Create(CultureInfo.InvariantCulture, $"Profiling {label} for {lasting} s"));
                Task endedOrExited = Task.WhenAny(running.ProgramExited, running.Ended);
                await WaitForTaskAsync(endedOrExited, TimeSpan.FromSeconds(lasting), cancel);
                EnsureCurrent(session, cancel);

                if (memory)
                {
                    if (!ReferenceEquals(session.Profiling, running))
                    {
                        heapNote = "The profiling session was replaced before its memory snapshot could be taken.";
                        warnings.Add(heapNote);
                    }
                    else if (running.HasProgramExited)
                    {
                        heapNote = "The program ended before its memory snapshot, which is taken once seconds have passed.";
                        warnings.Add(heapNote);
                    }
                    else if (JvmRecordingLifecycle.IsTerminal(running.State) || running.Ended.IsCompleted)
                    {
                        heapNote = "The profiling session ended before its memory snapshot could be taken.";
                        warnings.Add(heapNote);
                    }
                    else
                    {
                        // A freshly launched JVM may still be settling before jcmd can attach.
                        await WaitForReadyAsync(running, TimeSpan.FromSeconds(5), cancel);
                        EnsureCurrent(session, cancel);
                        if (!ReferenceEquals(session.Profiling, running))
                        {
                            heapNote = "The profiling session was replaced before its memory snapshot could be taken.";
                            warnings.Add(heapNote);
                        }
                        else if (running.HasProgramExited)
                        {
                            heapNote = "The program ended before its memory snapshot, which is taken once seconds have passed.";
                            warnings.Add(heapNote);
                        }
                        else if (JvmRecordingLifecycle.IsTerminal(running.State) || running.Ended.IsCompleted)
                        {
                            heapNote = "The profiling session ended before its memory snapshot could be taken.";
                            warnings.Add(heapNote);
                        }
                        else if (!running.IsReady || running.ProcessId is not { } verifiedPid)
                        {
                            heapNote = "The JVM was not ready for a memory snapshot when seconds elapsed.";
                            warnings.Add(heapNote);
                        }
                        else
                        {
                            AgentCall.Say($"Taking memory snapshot of {label}");
                            try
                            {
                                // Project immediately and drop the MemorySnapshot graph before JFR reading and source resolution.
                                MemorySnapshot rawHeap = await session.TakeMemorySnapshotForSessionAsync(
                                    running, verifiedPid, HeapReferencePolicy.StrongOnly, null, cancel);
                                heapSummary = CapturedHeapSummary.From(rawHeap, clampedTop);
                                if (heapSummary.HistogramOnly && heapSummary.HistogramReason is { } reason)
                                {
                                    warnings.Add($"Memory snapshot fell back to histogram only: {reason}");
                                }
                            }
                            catch (ProfilerFailure error) when (error.IsPaused)
                            {
                                throw new InvalidOperationException("The debugger holds this program paused. Resume it first.", error);
                            }
                            catch (Exception error) when (error is ProfilerFileMisread or ProfilerFailure or ProfilerMisread
                                or IOException or UnauthorizedAccessException or TimeoutException)
                            {
                                string safe = SanitizeProfileDiagnostic(error, DiagnosticArea.Heap);
                                heapNote = safe;
                                warnings.Add($"Memory snapshot failed: {safe}");
                            }
                            finally
                            {
                                if (JvmHeapCapture.CleanupWarningFor(session.ProfilerState) is not null)
                                {
                                    warnings.Add("Temporary heap dump cleanup could not be completed immediately and will be retried.");
                                }
                            }
                        }
                    }
                }
            }
            else
            {
                AgentCall.Say($"Profiling {label} until it ends ({MaxUnboundedProfileSeconds / 60} minutes at most)");
                Task endedOrExited = Task.WhenAny(running.ProgramExited, running.Ended);
                bool finished = await WaitForTaskAsync(endedOrExited, TimeSpan.FromSeconds(MaxUnboundedProfileSeconds), cancel);
                if (!finished)
                {
                    hitUnboundedCap = true;
                    warnings.Add($"The program was still running after {MaxUnboundedProfileSeconds} s; profiling was stopped at the limit.");
                }
                EnsureCurrent(session, cancel);
            }

            samplingElapsed.Stop();
            double elapsedMs = Math.Max(samplingElapsed.Elapsed.TotalMilliseconds, running.Elapsed.TotalMilliseconds);

            AgentCall.Say("Stopping profiler and reading snapshot");
            // Start a single bounded teardown that is never abandoned mid-transition by caller cancellation.
            finalizeTask = FinalizeRecordingAsync(running, attach);
            string? snapshotPath = await finalizeTask;
            cancel.ThrowIfCancellationRequested();

            if (running.Problem is { Length: > 0 })
            {
                warnings.Add("The profiling session reported an error. Check the Profiler tool window for details.");
            }
            if (snapshotPath is null)
            {
                string why = running.Problem is { Length: > 0 }
                    ? $"No recording of {label} was written because the profiling session reported an error. Check the Profiler tool window for details."
                    : $"No recording of {label} was written: the program did not start or exited before writing one";
                throw new InvalidOperationException(why);
            }

            // Capture resolver inputs on the UI thread, then read the JFR snapshot, resolve sources, and build the bounded DTO off the UI thread.
            JvmMethodSourceResolver resolver = window.CreateProfileSourceResolver(session);
            string workspaceRoot = session.Root;
            CapturedHeapSummary? capturedHeap = heapSummary;
            string? capturedHeapNote = heapNote;
            string[] capturedWarnings = [.. warnings];
            ProfileInfo info = await Task.Run(async () =>
            {
                JvmProfileSnapshot snapshot;
                try
                {
                    snapshot = await JfrSnapshotReader.ReadAsync(snapshotPath, cancel).ConfigureAwait(false);
                }
                catch (Exception error) when (error is ProfilerFileMisread or ProfilerFailure or ProfilerMisread
                    or IOException or UnauthorizedAccessException or TimeoutException)
                {
                    throw new InvalidOperationException(SanitizeProfileDiagnostic(error, DiagnosticArea.Jfr), error);
                }

                IReadOnlyList<HotSpot> topSpots = [.. snapshot.HotSpots.Take(clampedTop)];
                Dictionary<JvmMethodId, string> sources = await ResolveSourcesAsync(resolver, workspaceRoot, topSpots, cancel).ConfigureAwait(false);
                return BuildProfileInfo(snapshot, snapshotPath, clampedTop, sources, capturedHeap, capturedHeapNote, memory, capturedWarnings, elapsedMs);
            }, cancel);

            EnsureCurrent(session, cancel);

            if (hitUnboundedCap && !attach && launchedTask is not null)
            {
                await WaitForTaskAsync(launchedTask, TimeSpan.FromSeconds(10), cancel);
            }

            return info;
        }
        finally
        {
            if (finalizeTask is not null)
            {
                try
                {
                    if (!finalizeTask.IsCompleted)
                    {
                        await WaitForTaskAsync(finalizeTask, ProfileEndLimit, CancellationToken.None);
                    }
                    if (finalizeTask.IsCompleted)
                    {
                        _ = finalizeTask.Exception;
                        if (running is not null && !JvmRecordingLifecycle.IsTerminal(running.State))
                        {
                            await WaitForTaskAsync(running.EndAsync(), ProfileEndLimit, CancellationToken.None);
                        }
                    }
                }
                catch (Exception)
                {
                    // Best-effort wait for the already-started finalizer; never start a conflicting lifecycle call.
                }
            }
            else if (running is not null && !JvmRecordingLifecycle.IsTerminal(running.State))
            {
                try
                {
                    await WaitForTaskAsync(running.EndAsync(), ProfileEndLimit, CancellationToken.None);
                }
                catch (Exception)
                {
                    // Single bounded teardown path; never mask the primary result or exception.
                }
            }

            if (launchCts is not null)
            {
                try
                {
                    if (ownLaunch && launchedTask is { IsCompleted: false })
                    {
                        await launchCts.CancelAsync();
                        bool ended = await WaitForTaskAsync(launchedTask, ProfileCancelLimit, CancellationToken.None);
                        if (!ended && ReferenceEquals(window.Session, session))
                        {
                            await WaitForTaskAsync(session.CancelAsync(), TimeSpan.FromSeconds(10), CancellationToken.None);
                        }
                    }
                }
                catch (Exception)
                {
                    // Best-effort teardown.
                }
                finally
                {
                    launchCts.Dispose();
                }
            }

            AgentCall.Say(null);
        }
    });

    /// <summary>Validates and normalizes <c>profile</c> arguments before any workspace or process action runs.</summary>
    internal static (int Top, int? Seconds, JvmProfilingPreset Preset) ValidateProfileArguments(
        string? configuration,
        string? arguments,
        int? seconds,
        int top,
        bool memory,
        bool attach,
        string? preset)
    {
        if (top < 1)
        {
            throw new ArgumentException($"top is {top}: give 1 or more");
        }
        if (seconds is <= 0)
        {
            throw new ArgumentException($"seconds is {seconds}: give 1 or more");
        }
        if (attach && (configuration is not null || arguments is not null))
        {
            throw new ArgumentException("An attached profiler profiles the program already running in this workspace: name no configuration or arguments");
        }
        if (memory && seconds is null)
        {
            throw new ArgumentException(MemoryWithoutSeconds);
        }
        JvmProfilingPreset parsedPreset = preset switch
        {
            null => JvmProfilingPreset.Default,
            var value when value.Equals("default", StringComparison.OrdinalIgnoreCase) => JvmProfilingPreset.Default,
            var value when value.Equals("high-detail", StringComparison.OrdinalIgnoreCase) => JvmProfilingPreset.HighDetail,
            _ => throw new ArgumentException($"Unknown preset '{preset}': give default or high-detail"),
        };
        int clampedTop = Math.Clamp(top, 1, MaxProfileTop);
        int? clampedSeconds = seconds is { } s ? Math.Clamp(s, 1, MaxProfileSeconds) : null;
        return (clampedTop, clampedSeconds, parsedPreset);
    }

    private async Task<JvmProfilingSession> StartAndAwaitSessionAsync(
        ProjectSession session,
        JvmLaunchConfiguration configuration,
        JvmProfilingPreset preset,
        CancellationToken launchToken,
        Action<Task<ProcessResult>> onLaunched,
        Action<JvmProfilingSession> onStarted,
        CancellationToken cancel)
    {
        JvmProfilingSession? previous = session.Profiling;
        TaskCompletionSource<JvmProfilingSession> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (session.Profiling is { } current && !ReferenceEquals(current, previous))
            {
                onStarted(current);
                started.TrySetResult(current);
            }
        }
        session.ProfilingChanged += OnChanged;
        try
        {
            Task<ProcessResult> launched = window.StartProfileForAgentAsync(session, configuration, preset, launchToken);
            onLaunched(launched);
            Shell.IdeErrors.Observe(launched);
            OnChanged();
            Task first = await Task.WhenAny(started.Task, launched).WaitAsync(cancel);
            if (ReferenceEquals(first, started.Task))
            {
                JvmProfilingSession ready = await started.Task;
                onStarted(ready);
                return ready;
            }
            // The launch completed before a profiling session was registered (compile error, failed start, or ProfilerFailure).
            ProcessResult result;
            try
            {
                result = await launched;
            }
            catch (ProfilerFailure error)
            {
                throw new InvalidOperationException(SanitizeProfileDiagnostic(error), error);
            }
            if (started.Task.IsCompleted)
            {
                JvmProfilingSession ready = await started.Task;
                onStarted(ready);
                return ready;
            }
            throw new InvalidOperationException(
                $"Profiling failed before starting (exit code {result.ExitCode}). Check the Build tool window or run the build tool for compiler diagnostics.");
        }
        finally
        {
            session.ProfilingChanged -= OnChanged;
        }
    }

    private static async Task WaitForReadyAsync(JvmProfilingSession running, TimeSpan limit, CancellationToken cancel)
    {
        if (running.IsReady || running.HasProgramExited || JvmRecordingLifecycle.IsTerminal(running.State) || running.Ended.IsCompleted)
        {
            return;
        }
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (running.IsReady || running.HasProgramExited || JvmRecordingLifecycle.IsTerminal(running.State) || running.Ended.IsCompleted)
            {
                done.TrySetResult();
            }
        }
        running.Changed += OnChanged;
        try
        {
            OnChanged();
            await WaitForTaskAsync(done.Task, limit, cancel);
        }
        finally
        {
            running.Changed -= OnChanged;
        }
    }

    /// <summary>Stops the active recording in a single bounded pass without letting caller cancellation abandon an
    /// in-flight lifecycle transition.</summary>
    private static async Task<string?> FinalizeRecordingAsync(JvmProfilingSession running, bool attach)
    {
        if (attach)
        {
            if (!running.HasProgramExited && !JvmRecordingLifecycle.IsTerminal(running.State))
            {
                Task<string> stopping = running.StopProfilingAsync();
                try
                {
                    if (await WaitForTaskAsync(stopping, ProfileEndLimit, CancellationToken.None))
                    {
                        return await stopping;
                    }
                    // Timed out: fall back to ownership-aware EndAsync which waits safely for the in-flight transition.
                    _ = stopping.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    return await running.EndAsync();
                }
                catch (ProfilerFailure) when (running.HasProgramExited)
                {
                    // Fall through to Ended below.
                }
                catch (ProfilerFailure error)
                {
                    // A failed JFR.dump / JFR.stop restores the lifecycle to Recording; clean up via ownership-aware
                    // EndAsync before propagating so the attached recording is never left active.
                    if (!running.HasProgramExited && !JvmRecordingLifecycle.IsTerminal(running.State))
                    {
                        try
                        {
                            await WaitForTaskAsync(running.EndAsync(), ProfileEndLimit, CancellationToken.None);
                        }
                        catch (Exception)
                        {
                            // Preserve the primary stop failure.
                        }
                    }
                    throw new InvalidOperationException(SanitizeProfileDiagnostic(error), error);
                }
            }
            return await WaitForTaskAsync(running.Ended, ProfileEndLimit, CancellationToken.None) ? await running.Ended : null;
        }

        // For launched sessions, EndAsync is the single ownership-aware, bounded teardown path that writes the final
        // snapshot and stops the launched program without throwing for recording errors or conflicting transitions.
        return await running.EndAsync();
    }

    private static async Task<Dictionary<JvmMethodId, string>> ResolveSourcesAsync(
        JvmMethodSourceResolver resolver, string workspaceRoot, IReadOnlyList<HotSpot> spots, CancellationToken cancel)
    {
        Dictionary<JvmMethodId, string> resolved = [];
        foreach (HotSpot spot in spots)
        {
            cancel.ThrowIfCancellationRequested();
            if (spot.Location is not { } location || resolved.ContainsKey(spot.Method))
            {
                continue;
            }
            JvmSourceHit? hit = await resolver.ResolveAsync(location, cancel).ConfigureAwait(false);
            if (hit is null)
            {
                continue;
            }
            string canonical = PathNames.Canonical(hit.Path);
            if (!PathNames.IsUnder(canonical, workspaceRoot))
            {
                continue;
            }
            string relative = Path.GetRelativePath(workspaceRoot, canonical).Replace('\\', '/');
            resolved[spot.Method] = hit.Line > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{relative}:{hit.Line}")
                : relative;
        }
        return resolved;
    }

    internal enum DiagnosticArea
    {
        General,
        Jfr,
        Heap,
    }

    /// <summary>Maps profiler exceptions to MCP-safe diagnostics that never leak heap object IDs, raw PIDs, or external process lists.</summary>
    internal static string SanitizeProfileDiagnostic(Exception error, DiagnosticArea area = DiagnosticArea.General)
    {
        if (error is ProfilerFailure { IsPaused: true })
        {
            return "The debugger holds this program paused. Resume it first.";
        }
        if (error is ProfilerFileMisread)
        {
            return area switch
            {
                DiagnosticArea.Heap => "The heap dump could not be read because the file is malformed or truncated.",
                DiagnosticArea.Jfr => "The JFR recording could not be read because the file is malformed or truncated.",
                _ => "The profiler file could not be read because it is malformed or truncated.",
            };
        }
        if (error is ProfilerMisread)
        {
            return "The profiler received malformed data from the target process.";
        }
        if (error is TimeoutException or ProfilerTimeout)
        {
            return area switch
            {
                DiagnosticArea.Heap => "The memory snapshot timed out.",
                DiagnosticArea.Jfr => "Reading the JFR recording timed out.",
                _ => "The profiling operation timed out.",
            };
        }
        if (error is UnauthorizedAccessException)
        {
            return area switch
            {
                DiagnosticArea.Heap => "Access was denied while capturing or reading the memory snapshot.",
                DiagnosticArea.Jfr => "Access was denied while reading the JFR recording.",
                _ => "Access was denied during profiling.",
            };
        }
        if (error is IOException)
        {
            return area switch
            {
                DiagnosticArea.Heap => "The memory snapshot could not be read due to an I/O error.",
                DiagnosticArea.Jfr => "The JFR recording could not be read due to an I/O error.",
                _ => "Profiling failed due to an I/O error.",
            };
        }
        if (error is ProfilerFailure { IsSafeForAgent: true } safe)
        {
            return TruncateSafe(safe.Why, MaxProfileWarningLength);
        }
        return area switch
        {
            DiagnosticArea.Heap => "The memory snapshot failed. Check the Profiler tool window for details.",
            DiagnosticArea.Jfr => "The JFR recording could not be read. Check the Profiler tool window for details.",
            _ => "Profiling failed. Check the Profiler tool window for details.",
        };
    }

    /// <summary>Sanitizes and bounds raw diagnostic text before returning it to an MCP agent.</summary>
    internal static string SanitizeProfileDiagnosticText(string? raw, string fallback, int maxLength = MaxProfileWarningLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }
        // Filter `jcmd -l` lines (<pid> <mainClass/jar> ...) before redaction, because CommandLineSecrets.Redact collapses whitespace.
        List<string> kept = [];
        foreach (string line in raw.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || JcmdListLineRegex.IsMatch(trimmed))
            {
                continue;
            }
            string cleaned = CommandLineSecrets.Redact(trimmed);
            cleaned = HexAddressRegex.Replace(cleaned, "[redacted]");
            cleaned = RawProcessIdRegex.Replace(cleaned, "process");
            if (cleaned.Length > 0)
            {
                kept.Add(cleaned);
            }
        }
        if (kept.Count == 0)
        {
            return fallback;
        }
        return TruncateSafe(string.Join('\n', kept), maxLength);
    }

    /// <summary>Truncates text to at most <paramref name="maxLength"/> UTF-16 chars without splitting surrogate pairs.</summary>
    private static string TruncateSafe(string value, int maxLength)
    {
        if (maxLength <= 0)
        {
            return string.Empty;
        }
        if (value.Length <= maxLength)
        {
            return value;
        }
        if (maxLength == 1)
        {
            return "…";
        }
        int keep = maxLength - 1;
        if (keep > 0 && char.IsHighSurrogate(value[keep - 1]))
        {
            keep--;
        }
        return value[..keep] + "…";
    }

    /// <summary>Builds a bounded <see cref="ProfileInfo"/> answer guaranteed to stay within <see cref="AgentAnswers.MostCharacters"/>
    /// and never expose raw heap objects, addresses, raw PIDs, or external process command lines.</summary>
    internal static ProfileInfo BuildProfileInfo(
        JvmProfileSnapshot snapshot,
        string snapshotPath,
        int top,
        IReadOnlyDictionary<JvmMethodId, string> sources,
        MemorySnapshot? heapSnapshot,
        string? heapNote,
        bool includeMemory,
        IReadOnlyList<string> extraWarnings,
        double? elapsedMs = null) =>
        BuildProfileInfo(
            snapshot,
            snapshotPath,
            top,
            sources,
            heapSnapshot is null ? null : CapturedHeapSummary.From(heapSnapshot, top),
            heapNote,
            includeMemory,
            extraWarnings,
            elapsedMs);

    /// <summary>Builds a bounded <see cref="ProfileInfo"/> answer from a lightweight <see cref="CapturedHeapSummary"/>
    /// so no <see cref="MemorySnapshot"/> graph needs to stay alive during response assembly.</summary>
    internal static ProfileInfo BuildProfileInfo(
        JvmProfileSnapshot snapshot,
        string snapshotPath,
        int top,
        IReadOnlyDictionary<JvmMethodId, string> sources,
        CapturedHeapSummary? heapSummary,
        string? heapNote,
        bool includeMemory,
        IReadOnlyList<string> extraWarnings,
        double? elapsedMs = null)
    {
        List<string> rawWarnings = [.. extraWarnings];
        if (snapshot.Truncated)
        {
            rawWarnings.Add("The JFR recording was truncated; late samples may be missing.");
        }
        if (snapshot.NodesTruncated)
        {
            rawWarnings.Add("The call tree or allocation tree hit the aggregation node budget and was truncated.");
        }
        AddDroppedWarning(rawWarnings, "sample", snapshot.DroppedSamples);
        AddDroppedWarning(rawWarnings, "frame", snapshot.DroppedFrames);
        AddDroppedWarning(rawWarnings, "stack", snapshot.DroppedStacks);
        AddDroppedWarning(rawWarnings, "event", snapshot.DroppedEvents);
        AddDroppedWarning(rawWarnings, "string", snapshot.DroppedStrings);

        List<string> warnings = BoundWarnings(rawWarnings);

        ProfileSampleQuality quality = snapshot.Series?.Quality ?? ProfileSampleQuality.Recorded;
        long totalWeight = snapshot.Weight;
        long sampleCount = snapshot.Metric is ProfileMetricKind.ExecutionSamples
            or ProfileMetricKind.NativeSamples
            or ProfileMetricKind.CpuTimeSamples
            or ProfileMetricKind.WallClockSamples
            ? totalWeight
            : snapshot.Metric is { } kind ? snapshot.Samples.LongCount(s => s.Kind == kind) : 0;

        static double Percent(long part, long whole) =>
            whole <= 0 ? 0 : Math.Round(part * 100.0 / whole, 1);

        List<ProfileSpotInfo> hotSpots =
        [
            .. snapshot.HotSpots.Take(top).Select(spot => new ProfileSpotInfo(
                TruncateSafe(spot.Name, MaxProfileSymbolLength),
                spot.Self,
                spot.Total,
                Percent(spot.Self, totalWeight),
                Percent(spot.Total, totalWeight),
                sources.GetValueOrDefault(spot.Method) is { } src ? TruncateSafe(src, MaxProfileSymbolLength) : null)),
        ];

        List<ProfileFrameInfo> hotPath = [];
        if (snapshot.CallTree.Ordered.FirstOrDefault() is { } busiest)
        {
            hotPath.Add(new ProfileFrameInfo(TruncateSafe(busiest.Name, MaxProfileSymbolLength), busiest.Total, busiest.Self));
            for (CallNode at = busiest; at.Ordered.Count > 0 && hotPath.Count < MaxHotPathDepth;)
            {
                at = at.Ordered[0];
                hotPath.Add(new ProfileFrameInfo(TruncateSafe(at.Name, MaxProfileSymbolLength), at.Total, at.Self));
            }
        }

        ProfileSeries? allocSeries = snapshot.Available
            .Where(s => s.Kind == ProfileMetricKind.AllocatedBytes)
            .Select(s => (ProfileSeries?)s)
            .FirstOrDefault();
        bool allocEstimated = allocSeries?.Quality.IsEstimated ?? false;
        List<ProfileAllocationTypeInfo> allocTypes =
        [
            .. snapshot.Allocations.Take(top).Select(a => new ProfileAllocationTypeInfo(
                TruncateSafe(a.TypeName, MaxProfileSymbolLength), a.Bytes, a.Count)),
        ];
        ProfileAllocationsInfo allocations = new(snapshot.AllocatedBytes, allocEstimated, allocTypes);

        double pauseMs = Math.Round(snapshot.Gc.PausedNs / 1_000_000.0, 2);
        double collectorMs = Math.Round(snapshot.Gc.CollectorNs / 1_000_000.0, 2);
        ProfileGcInfo gc = new(snapshot.Gc.Collections.Count, pauseMs, collectorMs);

        string? safeHeapNote = heapNote is null ? null : SanitizeProfileDiagnosticText(heapNote, "Memory snapshot note omitted.", MaxProfileScalarLength);
        string safeNotice = TruncateSafe(JvmHeapCapture.Notice, MaxProfileScalarLength);
        ProfileMemoryInfo? memory = null;
        if (includeMemory)
        {
            if (heapSummary is not null)
            {
                List<ProfileHeapTypeInfo> heapTypes =
                [
                    .. heapSummary.Types.Take(top).Select(t => new ProfileHeapTypeInfo(
                        TruncateSafe(t.Type, MaxProfileSymbolLength), t.Count, t.ShallowBytes, t.RetainedBytes)),
                ];
                memory = new ProfileMemoryInfo(
                    heapSummary.TotalObjects,
                    heapSummary.TotalBytes,
                    heapSummary.SizesEstimated,
                    heapSummary.HistogramOnly,
                    heapSummary.HistogramReason is { } reason ? SanitizeProfileDiagnosticText(reason, "Only a class histogram was captured.", MaxProfileScalarLength) : null,
                    safeNotice,
                    heapTypes,
                    safeHeapNote);
            }
            else
            {
                memory = new ProfileMemoryInfo(
                    0,
                    0,
                    SizesEstimated: true,
                    HistogramOnly: false,
                    HistogramReason: null,
                    safeNotice,
                    [],
                    safeHeapNote);
            }
        }

        double recordedMs = snapshot.EndNs > 0 ? Math.Round(snapshot.EndNs / 1_000_000.0, 1) : 0;
        double durationMs = recordedMs > 0 ? recordedMs : Math.Round(Math.Max(0, elapsedMs ?? 0), 1);

        ProfileInfo answer = new(
            durationMs,
            snapshot.Metric?.ToString(),
            sampleCount,
            quality.LostCount,
            quality.FailedCount,
            quality.BiasedCount,
            quality.IsEstimated,
            snapshot.Lanes.Count,
            TruncateSafe(snapshotPath, MaxProfileScalarLength),
            hotSpots,
            hotPath,
            allocations,
            gc,
            memory,
            warnings.Count > 0 ? warnings : null);

        return HoldProfileInfo(answer);
    }

    private static List<string> BoundWarnings(IReadOnlyList<string> rawWarnings)
    {
        if (rawWarnings.Count == 0)
        {
            return [];
        }
        List<string> bounded = [];
        int usedChars = 0;
        int reserveForNotice = 48;
        for (int i = 0; i < rawWarnings.Count; i++)
        {
            if (bounded.Count >= MaxProfileWarnings - 1 && rawWarnings.Count > MaxProfileWarnings)
            {
                int omitted = rawWarnings.Count - bounded.Count;
                bounded.Add(string.Create(CultureInfo.InvariantCulture, $"{omitted:N0} more {Plural.Noun(omitted, "warning")} omitted."));
                break;
            }
            string safe = TruncateSafe(rawWarnings[i], MaxProfileWarningLength);
            if (usedChars + safe.Length > MaxProfileWarningsTotalLength - reserveForNotice)
            {
                int omitted = rawWarnings.Count - i;
                bounded.Add(string.Create(CultureInfo.InvariantCulture, $"{omitted:N0} more {Plural.Noun(omitted, "warning")} omitted."));
                break;
            }
            bounded.Add(safe);
            usedChars += safe.Length;
        }
        return bounded;
    }

    private static void AddDroppedWarning(List<string> warnings, string noun, long count)
    {
        if (count > 0)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Dropped {count:N0} {noun}{(count == 1 ? string.Empty : "s")} during recording."));
        }
    }

    private static ProfileInfo HoldProfileInfo(ProfileInfo answer)
    {
        if (Size(answer) <= AgentAnswers.MostCharacters)
        {
            return answer;
        }

        // First bound variable-length scalar/warning metadata before computing list budget.
        IReadOnlyList<string>? boundedWarnings = answer.Warnings is { Count: > 0 } w ? BoundWarnings(w) : null;
        ProfileMemoryInfo? boundedMemory = answer.Memory is { } mem
            ? mem with
            {
                HistogramReason = mem.HistogramReason is { } hr ? TruncateSafe(hr, MaxProfileScalarLength) : null,
                Notice = TruncateSafe(mem.Notice, MaxProfileScalarLength),
                Note = mem.Note is { } note ? TruncateSafe(note, MaxProfileScalarLength) : null,
                Types = [.. mem.Types.Select(h => h with { Type = TruncateSafe(h.Type, MaxProfileSymbolLength) })],
            }
            : null;
        ProfileInfo normalized = answer with
        {
            SnapshotPath = TruncateSafe(answer.SnapshotPath, MaxProfileScalarLength),
            HotSpots = [.. answer.HotSpots.Select(s => s with
            {
                Method = TruncateSafe(s.Method, MaxProfileSymbolLength),
                Source = s.Source is { } src ? TruncateSafe(src, MaxProfileSymbolLength) : null,
            })],
            HotPath = [.. answer.HotPath.Select(f => f with { Method = TruncateSafe(f.Method, MaxProfileSymbolLength) })],
            Allocations = answer.Allocations is { } al
                ? al with { Types = [.. al.Types.Select(a => a with { Type = TruncateSafe(a.Type, MaxProfileSymbolLength) })] }
                : null,
            Memory = boundedMemory,
            Warnings = boundedWarnings,
        };

        if (Size(normalized) <= AgentAnswers.MostCharacters)
        {
            return normalized;
        }

        ProfileInfo shell = normalized with
        {
            HotSpots = [],
            HotPath = [],
            Allocations = normalized.Allocations is { } a ? a with { Types = [] } : null,
            Memory = normalized.Memory is { } m ? m with { Types = [] } : null,
            More = "000 more hot spots, 000 more hot path frames, 000 more allocation types and 000 more heap types left out to fit response limit",
        };
        int room = Math.Max(0, Room(shell));

        IReadOnlyList<ProfileSpotInfo> spots = normalized.HotSpots;
        IReadOnlyList<ProfileFrameInfo> path = normalized.HotPath;
        IReadOnlyList<ProfileAllocationTypeInfo> allocs = normalized.Allocations?.Types ?? [];
        IReadOnlyList<ProfileHeapTypeInfo> heaps = normalized.Memory?.Types ?? [];

        int[] needs =
        [
            spots.Sum(s => Size(s) + 1),
            path.Sum(f => Size(f) + 1),
            allocs.Sum(a => Size(a) + 1),
            heaps.Sum(h => Size(h) + 1),
        ];
        int[] shares = AgentAnswers.Shares(needs, room);
        int keptSpots = AgentAnswers.Fitting(spots, Size, shares[0]);
        int keptPath = AgentAnswers.Fitting(path, Size, shares[1]);
        int keptAllocs = AgentAnswers.Fitting(allocs, Size, shares[2]);
        int keptHeaps = AgentAnswers.Fitting(heaps, Size, shares[3]);

        ProfileInfo BuildTrimmed(int ks, int kp, int ka, int kh)
        {
            List<string> left = [];
            void NoteLeft(int total, int kept, string noun)
            {
                if (kept < total)
                {
                    left.Add(string.Create(CultureInfo.InvariantCulture, $"{total - kept:N0} more {Plural.Noun(total - kept, noun)}"));
                }
            }
            NoteLeft(spots.Count, ks, "hot spot");
            NoteLeft(path.Count, kp, "hot path frame");
            NoteLeft(allocs.Count, ka, "allocation type");
            NoteLeft(heaps.Count, kh, "heap type");
            return normalized with
            {
                HotSpots = [.. spots.Take(ks)],
                HotPath = [.. path.Take(kp)],
                Allocations = normalized.Allocations is { } origAlloc ? origAlloc with { Types = [.. allocs.Take(ka)] } : null,
                Memory = normalized.Memory is { } origMem ? origMem with { Types = [.. heaps.Take(kh)] } : null,
                More = left.Count > 0 ? $"{Plural.Listed(left)} left out to fit response limit" : null,
            };
        }

        ProfileInfo result = BuildTrimmed(keptSpots, keptPath, keptAllocs, keptHeaps);

        // Mathematically guarantee JSON length <= AgentAnswers.MostCharacters even under worst-case Unicode/JSON escaping.
        while (Size(result) > AgentAnswers.MostCharacters && (keptSpots > 0 || keptPath > 0 || keptAllocs > 0 || keptHeaps > 0))
        {
            if (keptSpots >= keptPath && keptSpots >= keptAllocs && keptSpots >= keptHeaps && keptSpots > 0)
            {
                keptSpots--;
            }
            else if (keptPath >= keptAllocs && keptPath >= keptHeaps && keptPath > 0)
            {
                keptPath--;
            }
            else if (keptAllocs >= keptHeaps && keptAllocs > 0)
            {
                keptAllocs--;
            }
            else if (keptHeaps > 0)
            {
                keptHeaps--;
            }
            result = BuildTrimmed(keptSpots, keptPath, keptAllocs, keptHeaps);
        }

        if (Size(result) > AgentAnswers.MostCharacters && result.Warnings is { Count: > 0 } currentWarnings)
        {
            List<string> shrinking = [.. currentWarnings];
            while (shrinking.Count > 0 && Size(result) > AgentAnswers.MostCharacters)
            {
                shrinking.RemoveAt(shrinking.Count - 1);
                result = result with { Warnings = shrinking.Count > 0 ? [.. shrinking] : ["Some warnings omitted to fit response limit."] };
                if (shrinking.Count == 0 && Size(result) > AgentAnswers.MostCharacters)
                {
                    result = result with { Warnings = null };
                }
            }
        }

        int scalarCap = MaxProfileScalarLength / 2;
        while (Size(result) > AgentAnswers.MostCharacters && scalarCap >= 0)
        {
            result = result with
            {
                SnapshotPath = TruncateSafe(result.SnapshotPath, scalarCap),
                Memory = result.Memory is { } rm
                    ? rm with
                    {
                        HistogramReason = rm.HistogramReason is { } histReason ? TruncateSafe(histReason, scalarCap) : null,
                        Note = rm.Note is { } memNote ? TruncateSafe(memNote, scalarCap) : null,
                        Notice = TruncateSafe(rm.Notice, scalarCap),
                    }
                    : null,
                More = result.More is { } more ? TruncateSafe(more, Math.Max(0, scalarCap)) : null,
            };
            if (scalarCap == 0)
            {
                break;
            }
            scalarCap /= 2;
        }

        return result;
    }

    /// <summary>Lightweight bounded projection of a <see cref="MemorySnapshot"/> so the full heap graph can be collected immediately.</summary>
    internal sealed record CapturedHeapSummary(
        int TotalObjects,
        long TotalBytes,
        bool SizesEstimated,
        bool HistogramOnly,
        string? HistogramReason,
        IReadOnlyList<ProfileHeapTypeInfo> Types)
    {
        public static CapturedHeapSummary From(MemorySnapshot snapshot, int top) => new(
            snapshot.Objects,
            snapshot.Bytes,
            snapshot.SizesEstimated,
            snapshot.IsHistogramOnly,
            snapshot.HistogramReason is { } reason ? SanitizeProfileDiagnosticText(reason, "Only a class histogram was captured.", MaxProfileScalarLength) : null,
            [.. snapshot.Types.Take(top).Select(t => new ProfileHeapTypeInfo(
                TruncateSafe(t.Label, MaxProfileSymbolLength), t.Count, t.Bytes, t.RetainedBytes))]);
    }
}

/// <summary>Bounded summary returned by the <c>profile</c> MCP tool.</summary>
public sealed record ProfileInfo(
    double DurationMs,
    string? Metric,
    long Samples,
    long LostSamples,
    long FailedSamples,
    long Biased,
    bool Estimated,
    int Threads,
    string SnapshotPath,
    IReadOnlyList<ProfileSpotInfo> HotSpots,
    IReadOnlyList<ProfileFrameInfo> HotPath,
    ProfileAllocationsInfo? Allocations,
    ProfileGcInfo? Gc,
    ProfileMemoryInfo? Memory,
    IReadOnlyList<string>? Warnings)
{
    public string? More { get; init; }
}

/// <summary>One hot spot method in a profile summary, with optional workspace-relative <c>path:line</c>.</summary>
public sealed record ProfileSpotInfo(
    string Method,
    long Self,
    long Total,
    double SelfPercent,
    double TotalPercent,
    string? Source);

/// <summary>One frame along the busiest thread's hot path.</summary>
public sealed record ProfileFrameInfo(string Method, long Total, long Self);

/// <summary>Aggregated allocation summary (64-bit byte weights, no 1 KB floor).</summary>
public sealed record ProfileAllocationsInfo(
    long TotalBytes,
    bool Estimated,
    IReadOnlyList<ProfileAllocationTypeInfo> Types);

/// <summary>One allocated type in a profile summary.</summary>
public sealed record ProfileAllocationTypeInfo(string Type, long Bytes, long Count);

/// <summary>Aggregated GC summary from correlated JFR GC events.</summary>
public sealed record ProfileGcInfo(int Collections, double PauseMs, double CollectorMs);

/// <summary>Bounded heap type summary from a live HPROF snapshot (never raw object contents or addresses).</summary>
public sealed record ProfileMemoryInfo(
    int TotalObjects,
    long TotalBytes,
    bool SizesEstimated,
    bool HistogramOnly,
    string? HistogramReason,
    string Notice,
    IReadOnlyList<ProfileHeapTypeInfo> Types,
    string? Note);

/// <summary>One type entry in a heap summary (no raw object values or addresses).</summary>
public sealed record ProfileHeapTypeInfo(string Type, int Count, long ShallowBytes, long? RetainedBytes);
