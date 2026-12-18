// From Passenger ebfb2ddc0514 src/Passenger.Profiler/KeptSnapshots.cs, MIT (notices/Passenger/LICENSE): the snapshots that
// keep their objects are as many as fit in a number of bytes, not three, and need not be of one run.
namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>The memory snapshots open together. Their objects are kept while they fit in a budget of bytes: past it the
/// oldest let go of theirs first, the newest never, however large. One that let go keeps its types, to list and to compare.
/// Any thread.</summary>
/// <param name="budget">The bytes their objects may take together; by default what the machine can spare
/// (<see cref="ProfilingBudgets.RoomForAvailableMemory"/>), asked again as each snapshot is taken.</param>
public sealed class KeptSnapshots(Func<long>? budget = null)
{
    private readonly Lock gate = new();
    private readonly List<MemorySnapshot> all = [];
    private int taken;

    /// <summary>The snapshots, the oldest first.</summary>
    public IReadOnlyList<MemorySnapshot> All
    {
        get
        {
            lock (gate)
            {
                return [.. all];
            }
        }
    }

    /// <summary>The numbers of the snapshots that keep their objects now.</summary>
    public IReadOnlyList<int> Held
    {
        get
        {
            lock (gate)
            {
                return [.. all.Where(snapshot => snapshot.Graph is not null).Select(snapshot => snapshot.Number)];
            }
        }
    }

    /// <summary>A snapshot taken: numbered and kept, and the oldest others let go of their objects until the rest fit.</summary>
    public void Took(MemorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (gate)
        {
            snapshot.Number = ++taken;
            snapshot.Owner = this;
            all.Add(snapshot);
            Evict(snapshot);
        }
    }

    /// <summary>Re-evaluates the byte budget after a snapshot's footprint changed (for example, a reference-policy switch),
    /// keeping <paramref name="keep"/> and letting go of the oldest other snapshots until the rest fit.</summary>
    public void Rebalance(MemorySnapshot? keep = null)
    {
        lock (gate)
        {
            Evict(keep);
        }
    }

    /// <summary>A snapshot removed, its objects let go of at once.</summary>
    public void Remove(MemorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (gate)
        {
            if (all.Remove(snapshot))
            {
                snapshot.Owner = null;
                snapshot.LetGo($"{snapshot.Name} was removed.");
            }
        }
    }

    private void Evict(MemorySnapshot? keep)
    {
        long held = all.Sum(each => each.HeldBytes);
        long most = budget?.Invoke() ?? AtHand(held);
        string reason = keep is not null ? $"for {keep.Name}" : "after its references changed";
        foreach (MemorySnapshot old in all.Where(each => each != keep && each.Graph is not null))
        {
            if (held <= most)
            {
                break;
            }
            held -= old.HeldBytes;
            old.LetGo($"{old.Name} let go of its objects to make room in memory {reason}. Its types can still be listed and compared.");
        }
    }

    /// <summary>What the machine can spare, the snapshots' own objects not counted against them.</summary>
    private static long AtHand(long held) => ProfilingBudgets.RoomForAvailableMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        Math.Max(0, GC.GetTotalMemory(forceFullCollection: false) - held));
}
