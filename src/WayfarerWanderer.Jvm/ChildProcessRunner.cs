using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public enum ProcessOutputStream
{
    StandardOutput,
    StandardError,
}

public sealed record ProcessOutput(ProcessOutputStream Stream, string Line);

public sealed record ProcessResult(int ExitCode, IReadOnlyList<ProcessOutput> Output, TimeSpan Elapsed);

public interface IChildProcessRunner
{
    Task<ProcessResult> RunAsync(
        ProcessStartInfo start,
        Action<ProcessOutput>? output = null,
        CancellationToken cancellationToken = default);

    /// <summary>As the other, asking <paramref name="ready"/> where the process starts, on the thread that starts it, with nothing left to do
    /// but that: what it throws keeps it from starting. One that starts no process of its own asks as it is called.</summary>
    Task<ProcessResult> RunAsync(ProcessStartInfo start, Action? ready, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ready?.Invoke();
        return RunAsync(start, output, cancellationToken);
    }
}

/// <summary>Starts a child that something has to be asked for first.</summary>
internal static class CheckedStart
{
    /// <summary><see cref="ChildProcesses.StartAsync(ProcessStartInfo)"/>, with <paramref name="ready"/> asked on the thread that starts the child, just
    /// before it does. What is left between the two is the preparing of the start itself, in Passenger's <c>ChildProcesses.Start</c>.</summary>
    public static async Task<Process> Async(ProcessStartInfo start, Action? ready)
    {
        if (ready is null) return await ChildProcesses.StartAsync(start).ConfigureAwait(false);
        if (SynchronizationContext.Current is null) return Now();
        Task<Process> starting = BackgroundWork.Unheld(Now);
        UnawaitedWork.Dismiss(starting);
        return await starting.ConfigureAwait(false);

        Process Now()
        {
            ready();
            return ChildProcesses.Start(start);
        }
    }
}

public sealed class ChildProcessRunner : IChildProcessRunner
{
    public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default) =>
        RunAsync(start, null, output, cancellationToken);

    public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action? ready, Action<ProcessOutput>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        cancellationToken.ThrowIfCancellationRequested();
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        List<ProcessOutput> outputLines = [];
        object gate = new();
        Action<string> standardOutput = line => Publish(
            new ProcessOutput(ProcessOutputStream.StandardOutput, line),
            outputLines,
            gate,
            output);
        Action<string> standardError = line => Publish(
            new ProcessOutput(ProcessOutputStream.StandardError, line),
            outputLines,
            gate,
            output);
        Stopwatch stopwatch = Stopwatch.StartNew();
        using Process process = await CheckedStart.Async(start, ready).ConfigureAwait(false);
        ChildProcesses.HoldFamily(process);
        Task heard = ChildProcesses.Hear(process, standardOutput, standardError);
        Task exited = process.WaitForExitAsync();
        try
        {
            await Task.WhenAll(heard, exited).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ChildProcesses.Kill(process);
            await CleanupAsync(process, heard).ConfigureAwait(false);
            throw;
        }
        catch
        {
            ChildProcesses.Kill(process);
            await CleanupAsync(process, heard).ConfigureAwait(false);
            throw;
        }
        stopwatch.Stop();
        ProcessOutput[] collected;
        lock (gate)
        {
            collected = [.. outputLines];
        }
        return new ProcessResult(process.ExitCode, collected, stopwatch.Elapsed);
    }

    private static void Publish(
        ProcessOutput item,
        List<ProcessOutput> destination,
        object gate,
        Action<ProcessOutput>? output)
    {
        lock (gate)
        {
            destination.Add(item);
        }
        output?.Invoke(item);
    }

    private static async Task CleanupAsync(Process process, Task heard)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            await heard.ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }
    }
}
