// From Passenger 8a1df7e4 src/Passenger.App/IdeErrors.cs, MIT (notices/Passenger/LICENSE), with 323e2a3fa's count of
// render errors.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Logging;
using Avalonia.Threading;

namespace WayfarerWanderer.App.Shell;

/// <summary>The IDE's internal errors: an exception that escapes on the UI thread or from a task nobody awaited is
/// written to the log in the settings folder (<c>logs/passenger.log</c>, through <see cref="IdeLog"/>) and shown in the
/// status bar, and the IDE keeps running. Repeats of one error are one entry with its count, and the list holds a
/// hundred. Avalonia's warnings and errors (a render error said at every tick once, then counted) and the programs the
/// IDE runs that fail go to the log. The process's: an error caught on the one UI thread or a task is no one window's, so
/// every window counts the same list, and the window in front says it.</summary>
public static class IdeErrors
{
    /// <summary>The different errors listed at most: past it, they are only in the log.</summary>
    public const int Limit = 100;

    /// <summary>The rotated logs kept beside the current one, <c>passenger.1.log</c> the newest.</summary>
    public const int Rotations = IdeLog.Rotations;

    private static readonly object Gate = new();
    private static readonly List<IdeError> Reported = [];

    /// <summary>Each listed error's place in <see cref="Reported"/>, by the whole exception's text.</summary>
    private static readonly Dictionary<string, int> Places = new(StringComparer.Ordinal);
    private static int unlisted;
    private static bool installed;

    /// <summary>Avalonia's render errors (its Visual area's, each carrying an exception), which a render loop that fails at
    /// every tick says again at each: written whole once, then counted, a count said 5 s after its error stops coming.</summary>
    private static readonly Passenger.Core.RepeatedErrors RenderErrors = new(TimeSpan.FromSeconds(5));

    /// <summary>Whether a wait for <see cref="RenderErrors"/>' quiet is under way.</summary>
    private static int watching;

    /// <summary>The exceptions reported already: one the dispatcher caught also faults its operation's task, which nobody
    /// observes, so it comes round again as an unobserved task's.</summary>
    private static readonly ConditionalWeakTable<Exception, object> Seen = [];
    private static Dispatcher? hooked;

    /// <summary>An error was reported, a repeat with its count so far; raised on the UI thread.</summary>
    public static event EventHandler<IdeError>? Raised;

    /// <summary>The folder Help, Show Log opens: the state store's <c>logs</c>.</summary>
    public static string LogFolder => IdeLog.Folder;

    public static string LogPath => IdeLog.PathOf(IdeLog.Ide);

    /// <summary>The size past which a log is rotated: no log file grows beyond it.</summary>
    public static long LogLimit
    {
        get => IdeLog.Limit;
        set => IdeLog.Limit = value;
    }

    /// <summary>The errors reported since the last Clear, each once with how many times it came, the oldest first.</summary>
    public static IReadOnlyList<IdeError> Errors
    {
        get
        {
            lock (Gate)
            {
                return [.. Reported];
            }
        }
    }

    /// <summary>The errors since the last Clear that came once the list was full: they are only in the log.</summary>
    public static int Unlisted
    {
        get
        {
            lock (Gate)
            {
                return unlisted;
            }
        }
    }

    /// <summary>Catches what would end the IDE: on the UI thread's dispatcher (each window makes sure of it, since a
    /// headless session can bring its own), and once per process for tasks nobody awaited and Avalonia's log.</summary>
    public static void Install()
    {
        if (hooked != Dispatcher.UIThread)
        {
            hooked = Dispatcher.UIThread;
            hooked.UnhandledException += (_, e) =>
            {
                Report(e.Exception);
                e.Handled = true;
            };
        }
        if (installed)
        {
            return;
        }
        installed = true;
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            if (Database.CassandraFaults.IsDroppedWrite(e.Exception))
            {
                // The Cassandra driver's own, as a connection it held was shut: a line of the log, never an error of the IDE's.
                Write($"The Cassandra driver dropped a write as a connection it held was shut: {Single(e.Exception).Message}");
            }
            else
            {
                Report(Single(e.Exception), Unobserved);
            }
            e.SetObserved();
        };
        // Past saving: an exception off the UI thread still ends the process, but leaves its reason in the log.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Write($"Fatal: {e.ExceptionObject}");
            Flush();
        };
        Logger.Sink = new Sink();
        // What a program said that a line quotes is masked by the one rule, however early the line was written.
        Passenger.Core.PassengerLog.Install(Write, Report, said => ContainerSecrets.InSaid(said));
        Passenger.Core.UnawaitedWork.Install(Report);
        // A command run in a container is a word of the engine's CLI's own command line, and may hold a password.
        Passenger.Core.ChildProcesses.Shown = start => Containers.ContainerEngine.IsCli(start.FileName)
            ? Containers.ContainerSecrets.CommandLine(start) : Passenger.Core.ChildProcesses.Display(start);
        // Every program at debug level; otherwise those worth a person's look.
        Passenger.Core.ChildProcesses.Started += (_, start) =>
        {
            if (IdeLog.Programs)
            {
                Write(start.ToString());
            }
        };
        Passenger.Core.ChildProcesses.Ended += (_, end) =>
        {
            if (end.Notable || IdeLog.Programs)
            {
                Write(end.ToString());
            }
        };
    }

    /// <summary>Logs an error and shows it, from any thread. A repeat counts against the error listed already and is
    /// one line in the log, its details being there from the first time.</summary>
    public static void Report(Exception error) => Report(error, observedAt: null);

    /// <summary>An error as <see cref="Report(Exception)"/> reports it, its task observed at <paramref name="observedAt"/>,
    /// which its details say where it carries no stack (<see cref="Passenger.Core.UnawaitedWork.Details"/>).</summary>
    public static void Report(Exception error, string? observedAt)
    {
        lock (Gate)
        {
            if (!Seen.TryAdd(error, Gate))
            {
                return;
            }
        }
        List(new IdeError(DateTime.Now, error.GetType().Name, error.Message, Passenger.Core.UnawaitedWork.Details(error, observedAt)));
    }

    /// <summary>Where a fault no one observed was found: as its task was collected, its place unknown.</summary>
    private const string Unobserved = "the collection of a task whose fault nothing observed";

    /// <summary>Logs and shows, from any thread, an error a run before this one ended on (<see cref="CrashFile"/>), at the
    /// time it came, as one caught now is.</summary>
    public static void Recall(IdeError past) => List(past);

    private static void List(IdeError error)
    {
        IdeError reported;
        lock (Gate)
        {
            if (Places.TryGetValue(error.Details, out int place))
            {
                reported = Reported[place] with { Count = Reported[place].Count + 1, Last = error.At };
                Reported[place] = reported;
            }
            else
            {
                reported = error;
                if (Reported.Count < Limit)
                {
                    Places[error.Details] = Reported.Count;
                    Reported.Add(reported);
                }
                else
                {
                    unlisted++;
                }
            }
        }
        Write(reported.Count == 1 ? $"Error: {error.Details}" : $"Error, occurred {Passenger.Core.Numbers.Said(reported.Count)} times: {reported.Kind}: {reported.Message}");
        Dispatcher.UIThread.Post(() => Raised?.Invoke(null, reported));
    }

    /// <summary>Work started that nothing awaits (a handler's, a menu item's, a callback's, a method's that returns before
    /// it ends): its fault is reported as it faults, as an exception escaping a handler is, never only once the task is
    /// collected, and where it carries no stack, with the place it was observed. A cancelled task is no fault.</summary>
    public static void Observe(Task work, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        _ = work.ContinueWith(faulted => Report(Single(faulted.Exception!), Passenger.Core.UnawaitedWork.ObservedAt(member, file, line)), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>A task's one exception as itself; several as the AggregateException holding them.</summary>
    private static Exception Single(AggregateException error) => error.InnerExceptions.Count == 1 ? error.InnerException! : error;

    /// <summary>Forgets the errors shown (Clear All); the log keeps them.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Reported.Clear();
            Places.Clear();
            unlisted = 0;
        }
    }

    /// <summary>A line in the log, for what is worth finding later (a server restarted) but not an error. It is queued
    /// from any thread and written by the log's own, so the UI thread never waits on the disk.</summary>
    public static void Write(string line) => IdeLog.Write(IdeLog.Ide, line);

    /// <summary>Writes every line queued, now, on the calling thread, the counts of render errors still repeating first:
    /// before the process ends, and before the log is read.</summary>
    public static void Flush()
    {
        SayRepeats();
        IdeLog.Flush();
    }

    /// <summary>The counts of Avalonia's render errors that came again since they were written, said now, whether or not
    /// they still come: as a window closes, and before the log is read.</summary>
    public static void SayRepeats()
    {
        foreach (string line in RenderErrors.Ended())
        {
            Write(line);
        }
    }

    /// <summary>Says the count of each render error once it has stopped coming, while any is counted.</summary>
    private static async Task SayQuietRepeatsAsync()
    {
        do
        {
            do
            {
                await Task.Delay(RenderErrors.Quiet);
                foreach (string line in RenderErrors.Quieted(Stopwatch.GetTimestamp()))
                {
                    Write(line);
                }
            }
            while (RenderErrors.Counting);
            Volatile.Write(ref watching, 0);
        }
        while (RenderErrors.Counting && Interlocked.CompareExchange(ref watching, 1, 0) == 0);
    }

    /// <summary>Avalonia's warnings and errors, in the IDE's log rather than a trace nobody reads, a render error said at
    /// every tick once, then counted (<see cref="RenderErrors"/>).</summary>
    internal sealed class Sink : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Write($"Avalonia {level} [{area}] {messageTemplate}");

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            string said = $"Avalonia {level} [{area}] {messageTemplate}";
            if (area != LogArea.Visual || propertyValues is not [Exception error])
            {
                Write($"{said} {string.Join(", ", propertyValues)}");
                return;
            }
            foreach (string line in RenderErrors.Heard(said, error, Stopwatch.GetTimestamp()))
            {
                Write(line);
            }
            if (RenderErrors.Counting && Interlocked.CompareExchange(ref watching, 1, 0) == 0)
            {
                // A wait for a log line, which nothing waits for: it holds no test's or screenshot's settling.
                Observe(Passenger.Core.BackgroundWork.Unheld(SayQuietRepeatsAsync));
            }
        }
    }
}

/// <summary>One error the IDE caught: when it first came, its kind and message, the whole exception for its details,
/// and how many times it came since the list was cleared, the last when.</summary>
public sealed record IdeError(DateTime At, string Kind, string Message, string Details)
{
    public int Count { get; init; } = 1;

    public DateTime Last { get; init; } = At;
}
