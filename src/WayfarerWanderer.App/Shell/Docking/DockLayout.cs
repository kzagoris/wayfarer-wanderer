// From Passenger b924b7597 src/Passenger.App/Docking/DockLayout.cs, MIT (notices/Passenger/LICENSE).
using System.Text.Json.Nodes;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Docking;

/// <summary>Where each tool window was and whether it was open, and the areas' sizes: the person's one layout, kept in
/// the store as each window changed it and opened by every folder. Only the window a person uses keeps it; a headless IDE
/// (a screenshot, an agent's, a test's) starts on the defaults and keeps nothing.</summary>
public sealed record DockLayout : IStateDocument<DockLayout>
{
    /// <summary>The widest an area is kept, past any screen: a size beyond it is the default's.</summary>
    private const double LargestArea = 10000;

    public Dictionary<string, DockedWindow> Windows { get; init; } = [];
    public double LeftWidth { get; init; }
    public double RightWidth { get; init; }
    public double BottomHeight { get; init; }

    /// <summary>The areas' sizes in the wide layout (<see cref="DockHost.IsWide"/>), or null where it has never stood
    /// apart and takes the sizes above.</summary>
    public AreaSizes? Wide { get; init; }

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>A window placed where this build has no place (a later build's) stays where it was added, one in a mode it
    /// does not have is docked, and a size or a window's bounds out of reach are the defaults'.</summary>
    public DockLayout Clamped() => this with
    {
        Windows = (Windows ?? []).Where(w => w.Value is { } placed && Enum.IsDefined(placed.Anchor))
            .ToDictionary(w => w.Key, w => w.Value with
            {
                Order = Math.Max(0, w.Value.Order),
                Mode = Enum.IsDefined(w.Value.Mode) ? w.Value.Mode : ToolMode.Docked,
                Bounds = w.Value.Bounds is [_, _, > 0, > 0] ? w.Value.Bounds : null,
            }),
        LeftWidth = Size(LeftWidth),
        RightWidth = Size(RightWidth),
        BottomHeight = Size(BottomHeight),
        Wide = Wide is { } wide ? new AreaSizes(Size(wide.LeftWidth), Size(wide.RightWidth), Size(wide.BottomHeight)) : null,
    };

    /// <summary>This layout (another window's merged keeping of the person's), with the docked tool
    /// <paramref name="mine"/> shows at each anchor as the one shown there: which tool an anchor shows is one choice,
    /// not each tool's own, or two windows opening different tools at one anchor independently would each keep theirs
    /// shown, and the next folder would resolve between them by order instead of by the latest choice. Where
    /// <paramref name="mine"/> shows none at an anchor, what stands there stays.</summary>
    public DockLayout WithMineShownAtEachAnchor(DockLayout mine)
    {
        Dictionary<string, DockedWindow> windows = new(Windows);
        foreach (IGrouping<ToolAnchor, KeyValuePair<string, DockedWindow>> anchor in mine.Windows
            .Where(w => w.Value.Shown && w.Value.Mode == ToolMode.Docked).GroupBy(w => w.Value.Anchor))
        {
            string chosen = anchor.OrderBy(w => w.Value.Order).First().Key;
            foreach (string other in windows.Where(w => w.Key != chosen && w.Value.Shown
                && w.Value.Mode == ToolMode.Docked && w.Value.Anchor == anchor.Key).Select(w => w.Key).ToList())
            {
                windows[other] = windows[other] with { Shown = false };
            }
        }
        return this with { Windows = windows };
    }

    private static double Size(double value) => value is >= 0 and <= LargestArea ? value : 0;
}

/// <summary>The side areas' widths and the bottom area's height, as one of the layouts keeps them.</summary>
public sealed record AreaSizes(double LeftWidth, double RightWidth, double BottomHeight);

/// <summary>One tool window's place: its anchor, its order among that anchor's buttons, and whether it was open.</summary>
public sealed record DockedWindow(ToolAnchor Anchor, int Order, bool Shown)
{
    public ToolMode Mode { get; init; }

    /// <summary>A floating or windowed one's window, in screen pixels.</summary>
    public int[]? Bounds { get; init; }

    /// <summary>Closed off its stripe, until it is opened again.</summary>
    public bool Closed { get; init; }

    /// <summary>Put where it stands by hand, so no theme's default moves it (<see cref="ToolWindow.PlacedByHand"/>); null as
    /// an earlier version kept it, which did not say.</summary>
    public bool? PlacedByHand { get; init; }

    /// <summary>Opened or hidden by hand (<see cref="ToolWindow.OpenedByHand"/>); null as an earlier version kept it.</summary>
    public bool? OpenedByHand { get; init; }

    /// <summary>Closed off its stripe or put back by hand (<see cref="ToolWindow.ClosedByHand"/>); null as an earlier version
    /// kept it.</summary>
    public bool? ClosedByHand { get; init; }
}
