// From Passenger 873631443 src/Passenger.App/Editors/MadeFolders.cs, MIT (notices/Passenger/LICENSE).
// Only the cross-volume move used by the Trash.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Editors;

internal static class MadeFolders
{
    public const string Carrying = "edit.carryFolder";

    /// <summary>For tests, hold the worker before copying to exercise the window while the move is in progress.</summary>
    internal static Func<CancellationToken, Task>? BeforeCarryAsync { get; set; }

    public static async Task MoveAsync(string from, string to, Func<Working> carrying)
    {
        if (FolderMoves.Renamed(from, to))
        {
            return;
        }
        using Working work = carrying();
        CancellationToken stop = work.Stopping;
        await BackgroundWork.Run(async () =>
        {
            if (BeforeCarryAsync is { } hold)
            {
                await hold(stop);
            }
            FolderMoves.Carry(from, to, stop);
        }, stop);
    }
}
