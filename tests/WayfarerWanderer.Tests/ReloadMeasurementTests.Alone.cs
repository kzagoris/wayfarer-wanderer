using System.Diagnostics;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// What only a version with incremental reloads has. Not copied to the one before.
public sealed partial class ReloadMeasurementTests
{
    static partial void Alone(WorkspaceSnapshot last, WorkspaceSnapshot next, Dictionary<string, object> report)
    {
        Stopwatch clock = Stopwatch.StartNew();
        Assert.False(WorkspaceChanges.Between(last, next).IsNone);
        report["comparisonMs"] = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        Assert.True(last.Queries.IsWhereItWas(CancellationToken.None));
        report["placesMs"] = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        WorkspaceDisk disk = WorkspaceDisk.Read([next], null, CancellationToken.None);
        report["diskMs"] = clock.Elapsed.TotalMilliseconds;
        Assert.Null(disk.Doubt);
        report["diskFiles"] = disk.Files;
    }
}
