using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>One launch publishes one recording. Observers of that launch never have to infer its identity
/// from the window's current recording. The JVM session owns all recording and process transitions.</summary>
internal static class ProfilingCoordinator
{
    internal sealed record Launch(Task<ProcessResult> Completion, Task<JvmProfilingSession> Published)
    {
        /// <summary>A single deadline covers compilation, publication and verification of the JVM.</summary>
        public async Task<JvmProfilingSession> ReadyAsync(CancellationToken cancel, TimeSpan? limit = null)
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            startup.CancelAfter(limit ?? TimeSpan.FromMinutes(4));
            try
            {
                await Task.WhenAny(Published, Completion).WaitAsync(startup.Token);
                if (!Published.IsCompletedSuccessfully)
                {
                    ProcessResult result = await Completion;
                    throw new ProfilerFailure($"Profiling failed before starting (exit code {result.ExitCode}). Check the Build tool window for compiler diagnostics.")
                    {
                        IsSafeForAgent = true,
                    };
                }
                JvmProfilingSession recording = await Published;
                await recording.WaitForStartupAsync(startup.Token);
                return recording;
            }
            catch (OperationCanceledException error) when (!cancel.IsCancellationRequested && startup.IsCancellationRequested)
            {
                throw new ProfilerFailure("Timed out waiting for the application JVM to start.", error) { IsSafeForAgent = true };
            }
        }
    }

    /// <summary>A short program can finish before the JVM settles, in which case its dump on exit
    /// is already the complete sample.</summary>
    internal static async Task<bool> SampleAsync(JvmProfilingSession recording, TimeSpan duration, Action started, CancellationToken cancel)
    {
        if (recording.HasProgramExited || recording.Ended.IsCompleted)
        {
            return true;
        }
        started();
        try
        {
            await Task.WhenAny(recording.ProgramExited, recording.Ended).WaitAsync(duration, cancel);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Once a final dump begins, let it settle even if the caller leaves. EndAsync serializes
    /// with pending commands and enforces the session's teardown deadline. Attach never owns the JVM.</summary>
    internal static async Task<string?> FinishAsync(JvmProfilingSession recording)
    {
        if (recording.Ownership == JvmRecordingOwnership.Launched)
        {
            return await recording.EndAsync();
        }
        if (!recording.HasProgramExited && !JvmRecordingLifecycle.IsTerminal(recording.State))
        {
            Task<string> stopping = recording.StopProfilingAsync();
            try
            {
                return await stopping.WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (TimeoutException) when (!stopping.IsCompleted)
            {
                _ = stopping.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                return await recording.EndAsync();
            }
            catch (ProfilerFailure) when (recording.HasProgramExited)
            {
                // The exit observer supplies the final result.
            }
            catch (ProfilerFailure)
            {
                // A failed dump restores Recording. Release that recording before reporting the failure.
                await recording.EndAsync();
                throw;
            }
        }
        return await recording.EndAsync();
    }
}
