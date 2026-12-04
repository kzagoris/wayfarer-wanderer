using Avalonia;

namespace WayfarerWanderer.App.Forms;

/// <summary>What a drop zone lights up: a stretch of the design (a cell, a region, a container), or a line where a row
/// (across) or a column (down), or a place among ordered children, would go in.</summary>
public enum FormZoneKind
{
    Area,
    RowLine,
    ColumnLine,
}

/// <summary>Where a drag would drop what it carries: the place, the stretch to light up (in the surface's coordinates),
/// and the words that say it.</summary>
public sealed record FormDropTarget(FormPlace Place, Rect Zone, string Words, bool Labelled);

/// <summary>Where a point of the design drops into a container, found from the previewer's real boxes: a
/// GridLayoutManager's empty cell, or a new row or column next to the component the point is over (on the side of it the
/// point is nearest) or past the rows and columns drawn; a BorderLayout's region by the part of the container the point
/// is in; a place among a FlowLayout's or a tool bar's children; the end of the others. Each gives the zone to light up
/// in the design's units: an area, or a line (of no width or height) where a row or column goes in.</summary>
public static class FormDropTargets
{
    /// <summary>Where a point drops into a GridLayoutManager container, whose box is given and whose children's boxes
    /// <paramref name="boxOf"/> gives (null for one not drawn); <paramref name="moving"/> is passed over as it leaves.</summary>
    public static (FormPlace Place, Rect Zone, FormZoneKind Kind) InGrid(FormNode grid, Rect box, Func<FormNode, Rect?> boxOf, Point at, FormNode? moving)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(boxOf);
        if (!grid.Children.Any(c => !ReferenceEquals(c, moving)))
        {
            // The first drop into an empty panel takes its first cell, wherever it lands.
            return (FormPlace.Cell(grid, 0, 0), box, FormZoneKind.Area);
        }
        (int rows, int columns) = FormTextEdits.CountsOf(grid);
        List<(FormNode Node, Rect Box)> drawn = [];
        foreach (FormNode child in grid.Children)
        {
            if (child.Constraints?.Grid is not null && boxOf(child) is { } childBox)
            {
                drawn.Add((child, childBox));
            }
        }
        (double Start, double End)[] rowBands = Bands(rows, drawn.Select(d => (FormTextEdits.CellOf(d.Node).Row, FormTextEdits.CellOf(d.Node).RowSpan, d.Box.Top, d.Box.Bottom)), box.Top, box.Bottom);
        (double Start, double End)[] columnBands = Bands(columns, drawn.Select(d => (FormTextEdits.CellOf(d.Node).Column, FormTextEdits.CellOf(d.Node).ColumnSpan, d.Box.Left, d.Box.Right)), box.Left, box.Right);
        int row = Find(rowBands, at.Y, out bool inRow);
        int column = Find(columnBands, at.X, out bool inColumn);
        if (inRow && inColumn)
        {
            Rect cell = new(columnBands[column].Start, rowBands[row].Start, columnBands[column].End - columnBands[column].Start, rowBands[row].End - rowBands[row].Start);
            if (FormTextEdits.Occupant(grid, row, column, moving) is not { } occupant)
            {
                return (FormPlace.Cell(grid, row, column), cell, FormZoneKind.Area);
            }
            Rect over = boxOf(occupant) is { Width: > 0, Height: > 0 } own ? own : cell;
            (int r, int c, int rs, int cs) = FormTextEdits.CellOf(occupant);
            double fx = Math.Clamp((at.X - over.X) / over.Width, 0, 1);
            double fy = Math.Clamp((at.Y - over.Y) / over.Height, 0, 1);
            if (Math.Min(fy, 1 - fy) <= Math.Min(fx, 1 - fx))
            {
                int newRow = fy < 0.5 ? r : r + rs;
                return (FormPlace.NewRow(grid, newRow, column), RowLine(box, rowBands, newRow), FormZoneKind.RowLine);
            }
            int newColumn = fx < 0.5 ? c : c + cs;
            return (FormPlace.NewColumn(grid, row, newColumn), ColumnLine(box, columnBands, newColumn), FormZoneKind.ColumnLine);
        }
        if (inColumn || !inRow)
        {
            int under = Math.Clamp(column, 0, columns - 1);
            return (FormPlace.NewRow(grid, row, inColumn ? column : under), RowLine(box, rowBands, row), FormZoneKind.RowLine);
        }
        return (FormPlace.NewColumn(grid, row, column), ColumnLine(box, columnBands, column), FormZoneKind.ColumnLine);
    }

    /// <summary>The BorderLayout region a point is in (a quarter of the container's box at each side, the middle
    /// Center) and that region's part of the box; null where another component holds it.</summary>
    public static (FormPlace Place, Rect Zone)? InBorder(FormNode container, Rect box, Point at, FormNode? moving)
    {
        ArgumentNullException.ThrowIfNull(container);
        double fx = box.Width > 0 ? (at.X - box.X) / box.Width : 0.5;
        double fy = box.Height > 0 ? (at.Y - box.Y) / box.Height : 0.5;
        double w = box.Width / 4;
        double h = box.Height / 4;
        (string region, Rect zone) = fy < 0.25 ? ("North", box.WithHeight(h))
            : fy > 0.75 ? ("South", new Rect(box.X, box.Bottom - h, box.Width, h))
            : fx < 0.25 ? ("West", new Rect(box.X, box.Y + h, w, box.Height - (2 * h)))
            : fx > 0.75 ? ("East", new Rect(box.Right - w, box.Y + h, w, box.Height - (2 * h)))
            : ("Center", new Rect(box.X + w, box.Y + h, box.Width - (2 * w), box.Height - (2 * h)));
        return FormTextEdits.RegionHolder(container, region, moving) is null ? (FormPlace.InRegion(container, region), zone) : null;
    }

    /// <summary>The place among a FlowLayout's or a tool bar's children a point is at (past every child whose box's middle
    /// it is right of), and the line between the children there; the whole box where none is drawn.</summary>
    public static (FormPlace Place, Rect Zone, FormZoneKind Kind) InOrder(FormNode container, Rect box, Func<FormNode, Rect?> boxOf, Point at)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(boxOf);
        int slot = 0;
        foreach (FormNode child in container.Children)
        {
            if (boxOf(child) is { } childBox && at.X > childBox.Center.X)
            {
                slot = child.Place + 1;
            }
        }
        Rect? before = container.Children.Take(slot).Select(boxOf).LastOrDefault(b => b is not null);
        Rect? after = container.Children.Skip(slot).Select(boxOf).FirstOrDefault(b => b is not null);
        if (before is null && after is null)
        {
            return (FormPlace.At(container, slot), box, FormZoneKind.Area);
        }
        double x = before is not { } left ? after!.Value.X : after is not { } right ? left.Right : (left.Right + right.X) / 2;
        return (FormPlace.At(container, slot), new Rect(x, box.Y, 0, box.Height), FormZoneKind.ColumnLine);
    }

    /// <summary>Each row's (or column's) stretch: as far as the components drawn in it alone reach, and the rows nothing
    /// shows the size of sharing out the room between their neighbours (or the container's edges) evenly.</summary>
    private static (double Start, double End)[] Bands(int count, IEnumerable<(int At, int Span, double Start, double End)> spans, double low, double high)
    {
        (double Start, double End)?[] known = new (double, double)?[count];
        foreach ((int at, int span, double start, double end) in spans)
        {
            if (span == 1 && at >= 0 && at < count)
            {
                known[at] = known[at] is { } was ? (Math.Min(was.Item1, start), Math.Max(was.Item2, end)) : (start, end);
            }
        }
        (double Start, double End)[] bands = new (double, double)[count];
        int i = 0;
        while (i < count)
        {
            if (known[i] is { } band)
            {
                bands[i] = band;
                i++;
                continue;
            }
            int j = i;
            while (j < count && known[j] is null)
            {
                j++;
            }
            double from = i == 0 ? low : bands[i - 1].End;
            double to = j == count ? high : known[j]!.Value.Start;
            to = Math.Max(from, to);
            double step = (to - from) / (j - i);
            for (int k = i; k < j; k++)
            {
                bands[k] = (from + (step * (k - i)), from + (step * (k - i + 1)));
            }
            i = j;
        }
        return bands;
    }

    /// <summary>The band a value is in (inside), else the index a new band there would take.</summary>
    private static int Find((double Start, double End)[] bands, double value, out bool inside)
    {
        for (int i = 0; i < bands.Length; i++)
        {
            if (value >= bands[i].Start && value <= bands[i].End && bands[i].End > bands[i].Start)
            {
                inside = true;
                return i;
            }
            if (value < bands[i].Start)
            {
                inside = false;
                return i;
            }
        }
        inside = false;
        return bands.Length;
    }

    private static Rect RowLine(Rect box, (double Start, double End)[] bands, int row) =>
        new(box.X, Between(bands, row, box.Top, box.Bottom), box.Width, 0);

    private static Rect ColumnLine(Rect box, (double Start, double End)[] bands, int column) =>
        new(Between(bands, column, box.Left, box.Right), box.Y, 0, box.Height);

    /// <summary>Where a new band at an index goes: between the bands either side of it.</summary>
    private static double Between((double Start, double End)[] bands, int index, double low, double high) =>
        bands.Length == 0 ? (low + high) / 2
        : index <= 0 ? bands[0].Start
        : index >= bands.Length ? bands[^1].End
        : (bands[index - 1].End + bands[index].Start) / 2;
}
