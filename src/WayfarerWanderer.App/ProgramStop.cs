// After Passenger 32c96784 src/Passenger.App/Run/ProgramStop.cs, MIT (notices/Passenger/LICENSE): asking may take a moment
// (the debugger lets the program go first), and the limit is given.
using WayfarerWanderer.App.Shell;
using Passenger.Core;

namespace WayfarerWanderer.App;

/// <summary>How a program Stop ended came to its end.</summary>
internal enum StopWay
{
    /// <summary>By itself, asked to.</summary>
    Asked,

    /// <summary>Ended by Wayfarer, still running at the limit after it was asked.</summary>
    Overran,

    /// <summary>Ended by Wayfarer at once: it could not be asked, or a second Stop came first.</summary>
    Ended,
}

/// <summary>Stop of one start of a program: the first asks it to end, as Ctrl+C in its console does, so its shutdown hooks
/// run and what they write is shown; a second, or <see cref="Limit"/> gone by, ends it with all it started. One nothing can
/// ask is ended at the first. A UI-thread object.</summary>
/// <param name="ask">Asks the program to end; false where nothing heard it.</param>
/// <param name="end">Ends it with all it started, now.</param>
/// <param name="say">Says a line of it where the program's output is.</param>
/// <param name="exited">The program's end, with its exit code.</param>
internal sealed class ProgramStop(Func<Task<bool>> ask, Func<Task> end, Action<string> say, Task<int> exited)
{
    /// <summary>What is said while a program asked to end shuts down.</summary>
    public const string Stopping = "Waiting for the program to shut down; press Stop again to end it at once";

    /// <summary>What is said where Rerun asked it to, and starts it again after.</summary>
    public const string Restarting = "Waiting for the program to shut down, then starting it again; press Rerun again to restart it at once";

    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How long a program asked to end is given: the 30 s Spring Boot gives each phase of its shutdown by default, and
    /// 5 s more for one that took them all to end by itself.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(35);

    /// <summary>How its end came about or is coming, from the first Stop on; null before one.</summary>
    public StopWay? Way { get; private set; }

    /// <summary>The program's exit code, once it has ended.</summary>
    public int? ExitCode => exited.IsCompletedSuccessfully ? exited.Result : null;

    /// <summary>Done once the program has ended and the command that ran it has too, so another may start.</summary>
    public Task Finished => finished.Task;

    /// <summary>The command that ran the program has ended.</summary>
    public void Finish() => finished.TrySetResult();

    /// <summary>Stop: asks the program to end the first time, saying <paramref name="saying"/>, and ends it at once the next.</summary>
    public async Task PressAsync(string saying = Stopping)
    {
        UiThread.Check();
        if (Way is null && !exited.IsCompleted)
        {
            // Before it is asked, which may take a moment: a second Stop meanwhile ends it.
            Way = StopWay.Asked;
            bool asked = await ask();
            if (Way != StopWay.Asked)
            {
                return;
            }
            if (asked)
            {
                say(saying);
                IdeErrors.Observe(EndAtLimitAsync());
                return;
            }
        }
        // One that has ended by itself meanwhile has what is left of its command ended.
        if (!exited.IsCompleted)
        {
            Way = StopWay.Ended;
        }
        await end();
    }

    private async Task EndAtLimitAsync()
    {
        using CancellationTokenSource over = new();
        await Task.WhenAny(exited, Task.Delay(Limit, over.Token));
        await over.CancelAsync();
        if (exited.IsCompleted || Way != StopWay.Asked)
        {
            return;
        }
        Way = StopWay.Overran;
        say($"The program was still running after {Limit.TotalSeconds:0} s, so {Product.Name} ended it");
        await end();
    }
}
