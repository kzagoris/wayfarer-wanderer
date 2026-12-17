using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The login shell's environment as what depends on it waits for it: the JDK table, a build's or a launch's
/// command, a language server's start. The read itself is <see cref="ShellEnvironment"/>'s, which sets the process's
/// variables from another thread. What runs on the UI thread awaits <see cref="Landed"/>, never blocking it; what runs off
/// it may call <see cref="Await"/>. A start's command is built after the wait, not only started after it: its environment
/// is a copy of the process's as the command is made.</summary>
public static class ShellReady
{
    /// <summary>Done once the environment stands: the read ended, or took longer than a program may be held up for (10 s).
    /// Done from the first where nothing is read (Windows, a start from a terminal, a test).</summary>
    public static Task Landed { get; internal set; } = Task.CompletedTask;

    /// <summary>Whether the calling thread is the UI thread; the app sets it as it starts. Until then, a thread with a
    /// context of its own is taken for it.</summary>
    public static Func<bool> IsUiThread { get; set; } = () => SynchronizationContext.Current is not null;

    /// <summary>Starts reading the environment, a variable <paramref name="keeps"/> names left as this process has it.</summary>
    public static void Load(Func<string, bool> keeps)
    {
        ShellEnvironment.Load(keeps);
        if (ShellEnvironment.IsReading)
        {
            Landed = BackgroundWork.UnheldThread(ShellEnvironment.Ready);
        }
    }

    /// <summary>Waits until the environment stands, except on the UI thread, which goes on with the one the process has: what
    /// decides by it there awaits <see cref="Landed"/> first.</summary>
    public static void Await()
    {
        if (!Landed.IsCompleted && !IsUiThread())
        {
            Landed.GetAwaiter().GetResult();
        }
    }
}
