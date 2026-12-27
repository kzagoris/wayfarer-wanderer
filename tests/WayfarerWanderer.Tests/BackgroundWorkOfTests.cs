using System.Runtime.CompilerServices;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>Whose background work a window test's end waits for (<see cref="TestsLeaveNothingBehindAttribute"/>): its own, and
/// none of a test with no window that runs beside it.</summary>
public sealed class BackgroundWorkOfTests
{
    [Fact]
    public async Task WorkOfATestWithNoWindowIsNotWaitedFor()
    {
        using IDisposable here = BackgroundWork.Scope();
        Assert.False(IsHeld());
        await BackgroundWork.Run(() => Assert.False(IsHeld()), Cancel);
    }

    [AvaloniaFact]
    public async Task WorkOfAWindowTestIs()
    {
        using (BackgroundWork.Scope())
        {
            Assert.True(IsHeld());
        }
        Assert.False(IsHeld());
        await BackgroundWork.Run(() => Assert.True(IsHeld()), Cancel);
        Assert.False(IsHeld());
    }

    /// <summary>Work for the UI thread from a test with no window makes that test's thread no UI thread, though no window test
    /// has begun: the first one's application, set up at that moment, would find its dispatcher another thread's.</summary>
    [Fact]
    public void WorkPostedByATestWithNoWindowMakesItsThreadNoUiThread()
    {
        Dispatcher? made = null;
        Thread late = new(() =>
        {
            UiThread.Post(() => { });
            made = Dispatcher.FromThread(Thread.CurrentThread);
        });
        late.Start();
        late.Join();
        Assert.Null(made);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Whether work begun in this file is held: the count alone may be of others.</summary>
    private static bool IsHeld([CallerFilePath] string file = "") =>
        BackgroundWork.Held().Any(held => held.What.Contains(Path.GetFileName(file) + ":", StringComparison.Ordinal));
}
