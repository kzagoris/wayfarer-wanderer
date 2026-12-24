// From Passenger 32c96784 src/Passenger.App/SystemEnd.cs, MIT (notices/Passenger/LICENSE): its starts on devices cut, and
// each request's limit its caller's, as an agent's relay has longer to leave.
using System.Runtime.InteropServices;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>The system's request to end the process (SIGTERM on macOS and Linux: a session ending, a plain kill, an agent's
/// client that closed the input just before), taken as an end of the process's own, so what it keeps is written and what it
/// started ends, where .NET would end it at once, running nothing of it. Windows ends a session through its windows.</summary>
public static class SystemEnd
{
    /// <summary>How long the process has to end, once asked, before it goes however far it got: under the 5 s GNOME gives an
    /// app before it kills it.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    private static PosixSignalRegistration? windows;

    /// <summary>Whether the system asked the process to end: its windows close asking the person nothing, as nobody may be
    /// there to answer in the time given.</summary>
    public static bool Asked { get; private set; }

    /// <summary>Has the system's request end the process as <paramref name="end"/> does, on the signal's own thread, the
    /// process going after <paramref name="limit"/> (<see cref="Limit"/> unless given: the whole of what its end waits for)
    /// at the latest, unless <paramref name="kept"/> takes the request as its own (a relay that follows an update). Null
    /// where the system has no such signal.</summary>
    internal static PosixSignalRegistration? Take(Action end, TimeSpan? limit = null, Func<bool>? kept = null)
    {
        try
        {
            return PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                if (kept?.Invoke() == true)
                {
                    return;
                }
                Asked = true;
                end();
                IdeErrors.Observe(ExitOnceEndedAsync(limit ?? Limit));
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Has the system's request close the person's windows (<see cref="CloseWindows"/>) for as long as the process
    /// lives. UI thread only, before the first window opens.</summary>
    internal static void TakeForWindows()
    {
        UiThread.Check();
        windows ??= Take(() => UiThread.Post(CloseWindows));
    }

    /// <summary>Every window closed as Wayfarer's quit closes it, but asking the person nothing: what Autosave may write is
    /// saved, and a file it may not is named in the log.</summary>
    public static void CloseWindows()
    {
        UiThread.Check();
        Asked = true;
        IdeErrors.Write($"The system asked {Product.Name} to end: its windows close, asking nothing");
        EditorWindow.Quit();
    }

    /// <summary>The request taken back, for a test whose process outlives the windows it closed.</summary>
    internal static void Forget() => Asked = false;

    /// <summary>The process gone, however far its end got, <paramref name="limit"/> after the system asked it to end, its
    /// state's changes written first.</summary>
    private static async Task ExitOnceEndedAsync(TimeSpan limit)
    {
        await Task.Delay(limit).ConfigureAwait(false);
        StateStore.LandWaiting();
        Environment.Exit(143);
    }
}
