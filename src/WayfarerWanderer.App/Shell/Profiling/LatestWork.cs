using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>One thing a view asks for again and again, of which only the newest ask counts: starting it gives up the one
/// before, and what an ask given up or overtaken comes to is never published. Used from the UI thread alone.</summary>
internal sealed class LatestWork
{
    private CancellationTokenSource? running;
    private long generation;

    /// <summary>Whether an ask is on its way.</summary>
    public bool IsRunning => running is not null;

    /// <summary>The newest ask, done once it was published, failed or was given up.</summary>
    public Task Idle { get; private set; } = Task.CompletedTask;

    /// <summary>Starts <paramref name="work"/>, which does its own work off the UI thread, and hands what it comes to to
    /// <paramref name="publish"/> on it, unless another ask or <see cref="Cancel"/> came first.</summary>
    public Task Start<T>(Func<CancellationToken, Task<T>> work, Action<T> publish)
    {
        Cancel();
        CancellationTokenSource mine = new();
        running = mine;
        Idle = RunAsync(work, publish, mine, generation);
        return Idle;
    }

    /// <summary>Gives up the ask on its way; false where there is none.</summary>
    public bool Cancel()
    {
        generation++;
        CancellationTokenSource? given = running;
        running = null;
        given?.Cancel();
        return given is not null;
    }

    private async Task RunAsync<T>(Func<CancellationToken, Task<T>> work, Action<T> publish, CancellationTokenSource mine, long asked)
    {
        // Each ask lets go of its own source, once nothing of it runs: one overtaken may still be reading its token.
        using CancellationTokenSource held = mine;
        BackgroundWork.Begin();
        try
        {
            T came = await work(mine.Token);
            if (asked == generation)
            {
                running = null;
                publish(came);
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
        }
        finally
        {
            BackgroundWork.End();
            if (running == mine)
            {
                running = null;
            }
        }
    }
}
