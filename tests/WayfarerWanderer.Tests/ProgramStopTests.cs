using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>Stop's steps: a program asked to end first, then ended at a second Stop or at its limit.</summary>
public sealed class ProgramStopTests
{
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> said = [];
    private int asks;
    private int ends;

    [AvaloniaFact]
    public async Task TheFirstStopAsksAndTheSecondEnds()
    {
        ProgramStop stop = Stop(heard: true);
        await stop.PressAsync();
        Assert.Equal((1, 0, StopWay.Asked), (asks, ends, stop.Way));
        Assert.Equal([ProgramStop.Stopping], said);
        await stop.PressAsync();
        Assert.Equal((1, 1, StopWay.Ended), (asks, ends, stop.Way));
    }

    [AvaloniaFact]
    public async Task OneNothingCanAskIsEndedAtOnce()
    {
        ProgramStop stop = Stop(heard: false);
        await stop.PressAsync();
        Assert.Equal((1, 1, StopWay.Ended), (asks, ends, stop.Way));
        Assert.Empty(said);
    }

    [AvaloniaFact]
    public async Task OneStillRunningAtTheLimitIsEnded()
    {
        ProgramStop stop = Stop(heard: true, limit: TimeSpan.FromMilliseconds(50));
        await stop.PressAsync();
        await Wait.UntilAsync(() => ends == 1, "the limit to end it");
        Assert.Equal(StopWay.Overran, stop.Way);
        Assert.Equal(2, said.Count);
    }

    [AvaloniaFact]
    public async Task ASecondStopWhileItIsAskedEndsIt()
    {
        TaskCompletionSource<bool> asking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ProgramStop stop = new(() => asking.Task, EndAsync, said.Add, exited.Task);
        Task first = stop.PressAsync();
        await stop.PressAsync();
        asking.SetResult(true);
        await first;
        Assert.Equal((1, StopWay.Ended), (ends, stop.Way));
        Assert.Empty(said);
    }

    private ProgramStop Stop(bool heard, TimeSpan? limit = null) => new(() =>
    {
        asks++;
        return Task.FromResult(heard);
    }, EndAsync, said.Add, exited.Task) { Limit = limit ?? TimeSpan.FromMinutes(5) };

    private Task EndAsync()
    {
        ends++;
        exited.TrySetResult(-1);
        return Task.CompletedTask;
    }
}
