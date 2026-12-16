using System.Diagnostics;
using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A helper of Wayfarer's (a language server, the JVM project host, a previewer) that held more of the machine's
/// memory than a helper may and was ended: which one, its process, what it held and the bound it went past.</summary>
public sealed record HelperOverMemory(string Helper, int ProcessId, long Held, long Bound)
{
    /// <summary>What a person reads of it: "The Java language server grew to 9.2 GB of memory".</summary>
    public string Message => $"The {Helper} grew to {Sizes.Said(Held)} of memory";

    /// <summary>The line the IDE's log keeps of it.</summary>
    public string LogLine => string.Create(CultureInfo.InvariantCulture,
        $"The {Helper} (process {ProcessId}) held {Sizes.Said(Held)}, past the {Sizes.Said(Bound)} a helper may hold, and was ended");
}

/// <summary>Watches Wayfarer's long-lived helper processes through <see cref="HelperMemory"/> (every 15 seconds, on its own
/// timer): one holding more than <see cref="Bound"/> is ended by its owner, said once (<see cref="Ended"/>), and started
/// again by whoever needs it next, rather than left to take the machine down. Any thread. Wiring adapted from Passenger
/// 213a9ba5 src/Passenger.Lsp/LanguageServer.cs and src/Passenger.Workspace/ProjectHost.cs, MIT: <see cref="Watch"/>'s
/// owner answers whether it ended the helper, so a failed end is asked again at the next look and <see cref="Ended"/>
/// is raised only where the end held (#2937).</summary>
public static class HelperWatchdog
{
    /// <summary>The variable that gives <see cref="Bound"/> in megabytes, for a machine that needs another; a value there
    /// that is no whole number above 0 is ignored.</summary>
    public const string BoundVariable = "WAYFARER_HELPER_MEMORY_MB";

    /// <summary>What watches a process: <see cref="HelperMemory.Watch"/>, whose timer looks every 15 seconds; tests put
    /// their own here to say at once that a helper went past its bound.</summary>
    internal static Func<Process, Func<long>, Func<long, bool>, IDisposable> Watcher { get; set; } = HelperMemory.Watch;

    /// <summary>A helper was ended for the memory it held, after its owner ended it; on the watcher's thread.</summary>
    public static event Action<HelperOverMemory>? Ended;

    /// <summary>The most a helper may hold: what <see cref="BoundVariable"/> says, else half the memory the machine gives
    /// Wayfarer (its physical memory, or a container's limit). JDT LS's heap is at most three fifths of this
    /// (<see cref="JavaServerHeap"/>), so a helper past it is one that leaks, and leaves the rest of the machine less than
    /// the helper alone. Never throws:
    /// it is read on the watcher's timer. Not <see cref="HelperMemory.Bound"/>, which a malformed variable of the
    /// libraries' own, inherited from another program's environment, would make throw there.</summary>
    public static long Bound => BoundOf(Environment.GetEnvironmentVariable(BoundVariable), HalfTheMachine);

    /// <summary>Half the memory the machine gives this process.</summary>
    internal static long HalfTheMachine() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2;

    /// <summary>The bound <paramref name="megabytes"/> gives, a whole number above 0, else <paramref name="otherwise"/>'s.</summary>
    internal static long BoundOf(string? megabytes, Func<long> otherwise) =>
        long.TryParse(megabytes, NumberStyles.None, CultureInfo.InvariantCulture, out long given) && given is > 0 and < long.MaxValue / (1024 * 1024)
            ? given * 1024 * 1024
            : otherwise();

    /// <summary>Watches <paramref name="process"/>, named <paramref name="helper"/> as a person reads it ("Java language
    /// server"): the first look that finds it past <paramref name="bound"/> (<see cref="Bound"/> by default) calls
    /// <paramref name="end"/>, which ends it and answers whether it did; only where it answered true is
    /// <see cref="Ended"/> raised, once, where it answered false (or threw ending it) the next look asks again.
    /// Disposed, or the process gone, it is looked at no more. A process that has already gone is not watched.</summary>
    public static IDisposable Watch(Process process, string helper, Func<HelperOverMemory, bool> end, Func<long>? bound = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(end);
        int id;
        try
        {
            id = process.Id;
        }
        catch (InvalidOperationException)
        {
            return Nothing.Instance;
        }
        Func<long> limit = bound ?? (() => Bound);
        return Watcher(process, limit, held => Over(new HelperOverMemory(helper, id, held, limit()), end));
    }

    /// <summary>A helper past its bound: its owner ends it and answers whether it did, the log says so, then
    /// <see cref="Ended"/> where it did. An owner that fails to end it is logged, never thrown onto the watcher's
    /// timer, answers false so the next look asks again, and raises nothing (vendor HelperMemory's
    /// <c>Func&lt;long, bool&gt;</c>).</summary>
    private static bool Over(HelperOverMemory over, Func<HelperOverMemory, bool> end)
    {
        PassengerLog.Write(over.LogLine);
        bool ended;
        try
        {
            ended = end(over);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            PassengerLog.Write($"The {over.Helper} (process {over.ProcessId}) could not be ended: {error.Message}");
            ended = false;
        }
        if (ended)
        {
            Ended?.Invoke(over);
        }
        return ended;
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }
}
