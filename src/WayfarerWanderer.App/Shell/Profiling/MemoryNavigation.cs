// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/MemoryView.cs, MIT (notices/Passenger/LICENSE):
// snapshot, comparison and object pages with their retained filter and expansion state.
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>Page history for one heap view. Background comparisons take an immutable copy of the
/// route to return to. Changing the matching policy replaces only the comparison page.</summary>
internal sealed class MemoryNavigation
{
    private readonly List<Page> pages = [];
    internal IReadOnlyList<Page> Trail => pages;
    internal Page? Current => pages.Count == 0 ? null : pages[^1];

    internal void Go(IReadOnlyList<Page> route)
    {
        pages.Clear();
        pages.AddRange(route);
    }

    internal void Update(Page current) => pages[^1] = current;

    internal ComparisonRequest? CompareWith(MemorySnapshot other)
    {
        if (Current is not SnapshotPage { Snapshot: var shown })
        {
            return null;
        }
        bool first = (shown.Taken, shown.Number).CompareTo((other.Taken, other.Number)) <= 0;
        return new([.. pages], first ? shown : other, first ? other : shown, ClassMatching.ByLoader);
    }

    internal ComparisonRequest? Rematch(ClassMatching matching) => Current is ComparisonPage { Comparison: var comparison }
        ? new([.. pages.Take(pages.Count - 1)], comparison.Older, comparison.Newer, matching) : null;

    internal sealed record ComparisonRequest(IReadOnlyList<Page> From, MemorySnapshot Older, MemorySnapshot Newer, ClassMatching Matching)
    {
        internal IReadOnlyList<Page> Compare(CancellationToken cancel) =>
            [.. From, new ComparisonPage(new SnapshotComparison(Older, Newer, Matching, cancel))];
    }

    internal static SnapshotPage PageOf(MemorySnapshot snapshot) => new(snapshot, snapshot.WhyNoObjects is null ? DominatorRow.LevelOf(snapshot.BiggestObjects, snapshot.BiggestCount, 0) : []);

    internal abstract record Page(string Crumb)
    {
        /// <summary>Whether it shows what a snapshot holds.</summary>
        public abstract bool Holds(MemorySnapshot snapshot);
    }

    /// <summary>A snapshot's page, with its biggest objects' rows as they were left open.</summary>
    internal sealed record SnapshotPage(MemorySnapshot Snapshot, List<DominatorRow> Biggest) : Page(Snapshot.Name)
    {
        public override bool Holds(MemorySnapshot snapshot) => Snapshot == snapshot;
    }

    internal sealed record ComparisonPage(SnapshotComparison Comparison) : Page(Comparison.Title)
    {
        public override bool Holds(MemorySnapshot snapshot) => Comparison.Older == snapshot || Comparison.Newer == snapshot;
    }

    internal sealed record SetPage(ObjectSet Set, int Tab) : Page(Set.Title)
    {
        /// <summary>Computed lazily when the Shortest Paths to Roots or Key Retention Paths tab is opened.</summary>
        public RetentionNode? Paths { get; init; }

        public IReadOnlyList<RetentionPath>? KeyPaths { get; init; }

        /// <summary>What the filter holds over its objects, and over its key retention paths.</summary>
        public string ObjectsFilter { get; init; } = string.Empty;

        public string KeyPathsFilter { get; init; } = string.Empty;

        public override bool Holds(MemorySnapshot snapshot) => Set.Snapshot == snapshot;
    }
}
