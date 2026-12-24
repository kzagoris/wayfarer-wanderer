using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A program Run or Debug started: its end, with its exit code, and a way to end it first.</summary>
public interface IJvmProgram : IAsyncDisposable
{
    /// <summary>Completes with the exit code once the program has ended and its last output is shown.</summary>
    Task<int> Exited { get; }

    /// <summary>The id of the process started, which is the JVM's only where the program was started directly: a build
    /// tool's wrapper has its own, and the JVM it starts another. Null where the host does not know it.</summary>
    int? ProcessId { get; }

    /// <summary>Asks the program to end as Ctrl+C in its console does, so its shutdown hooks run; <see cref="Exited"/> follows
    /// once it has. False where nothing is there to hear it: only <see cref="Stop"/> ends it then.</summary>
    bool AskToEnd() => false;

    /// <summary>Ends the program and all it started, now.</summary>
    void Stop();

    /// <summary>How long letting go of a program waits for it to end.</summary>
    static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    /// <summary>What letting go of a program says where it did not end within the limit.</summary>
    static TimeoutException DidNotEnd(int? processId) =>
        new($"The program did not stop{(processId is int id ? $": process {id} may still be running" : "")}.");
}

/// <summary>Where a program Run or Debug starts runs: the IDE's console (a pseudo-terminal the person types into), or
/// pipes whose lines go to a callback.</summary>
public interface IJvmProgramHost
{
    Task<IJvmProgram> StartAsync(ProcessStartInfo start, CancellationToken cancellationToken = default);

    /// <summary>As the other, asking <paramref name="ready"/> where the program starts, with nothing left to do but that: what it throws keeps
    /// it from starting.</summary>
    Task<IJvmProgram> StartAsync(ProcessStartInfo start, Action? ready, CancellationToken cancellationToken)
    {
        ready?.Invoke();
        return StartAsync(start, cancellationToken);
    }
}

/// <summary>Runs a program with its output read line by line and its input closed: for headless runs and tests.</summary>
public sealed class PipedProgramHost(Action<string> output) : IJvmProgramHost
{
    /// <summary>How long letting go of a program waits (<see cref="IJvmProgram.EndLimit"/>); a test sets its own.</summary>
    internal TimeSpan EndLimit { get; init; } = IJvmProgram.EndLimit;

    public Task<IJvmProgram> StartAsync(ProcessStartInfo start, CancellationToken cancellationToken = default) => StartAsync(start, null, cancellationToken);

    public async Task<IJvmProgram> StartAsync(ProcessStartInfo start, Action? ready, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        Process process = await CheckedStart.Async(start, ready).ConfigureAwait(false);
        ChildProcesses.HoldFamily(process);
        Task heard = ChildProcesses.Hear(process, output, output);
        return new Piped(process, heard, EndLimit);
    }

    private sealed class Piped : IJvmProgram
    {
        private readonly Process process;
        private readonly Task heard;
        private readonly TimeSpan limit;

        public Piped(Process process, Task heard, TimeSpan limit)
        {
            this.process = process;
            this.heard = heard;
            this.limit = limit;
            ProcessId = process.Id;
            Exited = WaitAsync();
        }

        public Task<int> Exited { get; }

        public int? ProcessId { get; }

        private async Task<int> WaitAsync()
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            int code = process.ExitCode;
            try { await heard.ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidOperationException) { }
            return code;
        }

        public void Stop() => ChildProcesses.Kill(process);

        public async ValueTask DisposeAsync()
        {
            Stop();
            try
            {
                await Exited.WaitAsync(limit).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
            }
            catch (TimeoutException)
            {
                // A process it left running may hold its output open: the program itself has ended then.
                if (!process.HasExited)
                {
                    throw IJvmProgram.DidNotEnd(ProcessId);
                }
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
