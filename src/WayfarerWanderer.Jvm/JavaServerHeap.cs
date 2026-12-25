using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The Java language server ran out of the heap it was given (an <c>OutOfMemoryError</c>) and ended: one that goes on
/// after it has lost threads, compiles part of the project and answers no more.</summary>
public sealed class LanguageServerOutOfMemoryException(int heap, Exception? inner = null) : IOException(JavaServerHeap.Said(heap), inner)
{
    /// <summary>The heap it had, in MB.</summary>
    public int Heap { get; } = heap;
}

/// <summary>How much heap (<c>-Xmx</c>, in MB) the Java language server is given. It holds every project's classpath and its
/// build's state at once, so what it needs grows with the source sets: Elasticsearch's 952 ran out of 1 GB, and held 4 GB
/// when given 6.</summary>
public static class JavaServerHeap
{
    /// <summary>What every project gets, and all that one of ordinary size needs.</summary>
    public const int Least = 1024;

    /// <summary>The source sets <see cref="Least"/> is enough for, and what each one more adds.</summary>
    private const int Ordinary = 200, More = 5;

    /// <summary>The heap for <paramref name="snapshot"/> on this machine.</summary>
    public static int For(WorkspaceSnapshot? snapshot) => For(snapshot is null ? [] : [snapshot]);

    /// <summary>The same for the builds of one server together.</summary>
    internal static int For(IReadOnlyList<WorkspaceSnapshot> snapshots) =>
        For(snapshots.SelectMany(snapshot => snapshot.Modules).SelectMany(module => module.SourceSets).Count(set => set.Roots.Any(root => Directory.Exists(root.Path))), HelperWatchdog.Bound);

    /// <summary>The heap for a project of <paramref name="sourceSets"/> where a helper may hold <paramref name="bound"/> bytes.</summary>
    internal static int For(int sourceSets, long bound) =>
        (int)Math.Min(Least + (long)Math.Max(0, sourceSets - Ordinary) * More, Most(bound));

    /// <summary>The heap to try once after a server ran out of <paramref name="had"/>; null where there is no room for one
    /// that is worth the try.</summary>
    public static int? After(int had, long bound) => Math.Min(had * 2L, Most(bound)) is var next && next * 4 >= had * 5L ? (int)next : null;

    /// <summary>The most heap under <paramref name="bound"/>: the server holds class metadata, compiled code, mapped jars and
    /// the collector's own beside it, and past the bound the watchdog ends it (<see cref="HelperWatchdog"/>).</summary>
    private static long Most(long bound) => Math.Clamp(bound / (1024 * 1024) * 3 / 5, Least, int.MaxValue / 2);

    /// <summary>What a person reads of it: "The Java language server ran out of its 2 GB of memory".</summary>
    internal static string Said(int heap) => $"The Java language server ran out of its {Sizes.Said(heap * 1024L * 1024)} of memory";
}
