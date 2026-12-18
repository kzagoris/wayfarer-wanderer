// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/FlameBars.cs, MIT (notices/Passenger/LICENSE): the icicle
// is laid out with lists, not the thread's stack. Weights are 64-bit, and a node of no weight takes no share.
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>Where a flame graph's bars go. The lists are the caller's, kept from frame to frame. A call tree is as
/// deep as its stacks, so the walk is a list rather than the thread's own stack.</summary>
internal static class FlameBars
{
    /// <summary>How many rows a node and its callees take.</summary>
    public static int Rows(CallNode node, Stack<(CallNode Node, int Row)> left)
    {
        int deepest = 0;
        left.Clear();
        left.Push((node, 1));
        while (left.TryPop(out (CallNode Node, int Row) at))
        {
            deepest = Math.Max(deepest, at.Row);
            IReadOnlyList<CallNode> callees = at.Node.Ordered;
            for (int i = 0; i < callees.Count; i++)
            {
                left.Push((callees[i], at.Row + 1));
            }
        }
        return deepest;
    }

    /// <summary>The bars of a node and its callees from the row at <paramref name="y"/> down, into <paramref name="laid"/>.
    /// Nothing narrower than a pixel or below <paramref name="bottom"/> is kept. A node whose weight is 0 does not
    /// divide the row under it.</summary>
    public static void Lay(CallNode node, double width, double y, double bottom, double rowHeight, List<(CallNode Node, double X, double Width, double Y)> laid,
        Stack<(CallNode Node, double X, double Width, double Y)> left, List<(CallNode Node, double X, double Width, double Y)> row)
    {
        laid.Clear();
        left.Clear();
        left.Push((node, 0, width, y));
        while (left.TryPop(out (CallNode Node, double X, double Width, double Y) at))
        {
            if (at.Width < 1 || at.Y > bottom)
            {
                continue;
            }
            laid.Add(at);
            if (at.Node.Total <= 0)
            {
                continue;
            }
            row.Clear();
            double x = at.X;
            IReadOnlyList<CallNode> callees = at.Node.Ordered;
            for (int i = 0; i < callees.Count; i++)
            {
                double share = at.Width * callees[i].Total / (double)at.Node.Total;
                row.Add((callees[i], x, share, at.Y + rowHeight));
                x += share;
            }
            for (int i = row.Count - 1; i >= 0; i--)
            {
                left.Push(row[i]);
            }
        }
    }
}
