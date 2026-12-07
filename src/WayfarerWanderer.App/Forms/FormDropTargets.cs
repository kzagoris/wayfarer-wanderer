using Avalonia;
using Passenger.Core;
using WayfarerWanderer.App.Designer;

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

/// <summary>Where a point of the design drops into a container, found from the previewer's real boxes. In a grid
/// (GridLayoutManager or GridBagLayout) it follows IntelliJ's GUI Designer
/// (<c>RadAbstractGridLayoutManager.getDropLocation</c>): the cell under the point, then a new row or column where the point is within <see cref="Edge"/> of that cell's edge (a column
/// over a row in a corner), or in the free space more than <see cref="Clear"/> past the component in the cell (a span
/// insert, <see cref="FormPlace.Beside"/>), else the cell itself where it is empty. A BorderLayout's region is found by
/// the part of the container the point is in; a place among a FlowLayout's or a tool bar's children; the end of the
/// others. Each gives the zone to light up in the design's units: an area, or a line (of no width or height) where a
/// row or column goes in.</summary>
public static class FormDropTargets
{
    /// <summary>How near a cell's edge, in screen pixels, a point inserts a row or column there (IntelliJ's
    /// <c>EPSILON</c>).</summary>
    public const double Edge = 4;

    /// <summary>How much free space, in screen pixels, past a component in its cell a point must be for a row or column
    /// to go in there (IntelliJ's <c>INSERT_RECT_MIN_SIZE</c>).</summary>
    public const double Clear = 15;

    private enum Insert
    {
        RowBefore,
        RowAfter,
        ColumnBefore,
        ColumnAfter,
    }

    /// <summary>Where a point drops into a grid container, whose box is given and whose children's boxes
    /// <paramref name="boxOf"/> gives (null for one not drawn); <paramref name="moving"/> is passed over as it leaves.
    /// The rows' and columns' cells are the previewer's (<paramref name="rowCells"/>, <paramref name="columnCells"/>)
    /// where it gave as many as the grid has, else found from the children's boxes. <paramref name="zoom"/> is the
    /// screen pixels a unit of the design is drawn at.</summary>
    public static (FormPlace Place, Rect Zone, FormZoneKind Kind)? InGrid(FormNode grid, Rect box, Func<FormNode, Rect?> boxOf, Point at, FormNode? moving,
        IReadOnlyList<PreviewBand>? rowCells = null, IReadOnlyList<PreviewBand>? columnCells = null, double zoom = 1)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(boxOf);
        if (!grid.Children.Any(c => !ReferenceEquals(c, moving)))
        {
            // The first drop into an empty panel takes its first cell, wherever it lands.
            return (FormPlace.Cell(grid, 0, 0), box, FormZoneKind.Area);
        }
        double edge = Edge / Math.Max(zoom, 0.01);
        double clear = Clear / Math.Max(zoom, 0.01);
        ((double Start, double End)[] rowBands, (double Start, double End)[] columnBands) = BandsOf(grid, box, boxOf, rowCells, columnCells);
        int row = Pick(rowBands, at.Y);
        int column = Pick(columnBands, at.X);
        // A row (or column) laid out with no room, as Swing lays out an empty one, is a line the edge rule would only
        // insert another beside: a point within the edge of it fills its cell instead, lit as a strip across the line.
        int collapsedRow = Collapsed(rowBands, at.Y, edge);
        int collapsedColumn = Collapsed(columnBands, at.X, edge);
        if (collapsedRow >= 0 || collapsedColumn >= 0)
        {
            int r = collapsedRow >= 0 ? collapsedRow : row;
            int c = collapsedColumn >= 0 ? collapsedColumn : column;
            if (FormTextEdits.Occupant(grid, r, c, moving) is null)
            {
                (double top, double bottom) = collapsedRow >= 0 ? Strip(rowBands[r], edge) : rowBands[r];
                (double left, double right) = collapsedColumn >= 0 ? Strip(columnBands[c], edge) : columnBands[c];
                return (FormPlace.Cell(grid, r, c), new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)), FormZoneKind.Area);
            }
        }
        Rect cell = new(columnBands[column].Start, rowBands[row].Start,
            Math.Max(0, columnBands[column].End - columnBands[column].Start), Math.Max(0, rowBands[row].End - rowBands[row].Start));
        double dy = at.Y - cell.Top;
        double dx = at.X - cell.Left;
        Insert? insert = null;
        if (dy < edge)
        {
            insert = Insert.RowBefore;
        }
        else if (cell.Height - dy < edge)
        {
            insert = Insert.RowAfter;
        }
        if (dx < edge)
        {
            insert = Insert.ColumnBefore;
        }
        else if (cell.Width - dx < edge)
        {
            insert = Insert.ColumnAfter;
        }
        FormNode? beside = null;
        Rect own = default;
        if (insert is null)
        {
            if (FormTextEdits.Occupant(grid, row, column, moving) is not { } occupant)
            {
                return (FormPlace.Cell(grid, row, column), cell, FormZoneKind.Area);
            }
            own = boxOf(occupant) is { Width: > 0, Height: > 0 } drawnBox ? drawnBox : cell;
            if (at.Y < own.Top - clear)
            {
                insert = Insert.RowBefore;
            }
            else if (at.Y > own.Bottom + clear)
            {
                insert = Insert.RowAfter;
            }
            if (at.X < own.Left - clear)
            {
                insert = Insert.ColumnBefore;
            }
            else if (at.X > own.Right + clear)
            {
                insert = Insert.ColumnAfter;
            }
            if (insert is null)
            {
                // Over the component itself: no place, as in IntelliJ.
                return null;
            }
            beside = occupant;
        }
        bool isRow = insert is Insert.RowBefore or Insert.RowAfter;
        // At a cell's edge the new row or column goes in at that edge; beside a component, at its span's start or end
        // (IntelliJ's span insert), which a component spanning several cells puts past the hovered one.
        (int spanRow, int spanColumn, int rowSpan, int columnSpan) = beside is null ? (row, column, 1, 1) : FormTextEdits.CellOf(beside);
        int index = insert switch
        {
            Insert.RowBefore => spanRow,
            Insert.RowAfter => spanRow + rowSpan,
            Insert.ColumnBefore => spanColumn,
            _ => spanColumn + columnSpan,
        };
        FormPlace place = (isRow ? FormPlace.NewRow(grid, index, column) : FormPlace.NewColumn(grid, row, index)) with { Beside = beside };
        if (!FormTextEdits.GridPlaceIsFree(grid, place, moving))
        {
            return null;
        }
        if (beside is not null && FormTextEdits.SpreadOf(grid, place, moving).Count > 0)
        {
            // The free space the new component takes, the neighbours spanning over its new row or column: in the
            // component's cells along the insert, the hovered cell across it.
            (double top, double bottom) = isRow ? Spanned(rowBands, spanRow, rowSpan) : (cell.Top, cell.Bottom);
            (double left, double right) = isRow ? (cell.Left, cell.Right) : Spanned(columnBands, spanColumn, columnSpan);
            Rect space = insert switch
            {
                Insert.RowBefore => new Rect(left, top, right - left, Math.Max(0, own.Top - top)),
                Insert.RowAfter => new Rect(left, own.Bottom, right - left, Math.Max(0, bottom - own.Bottom)),
                Insert.ColumnBefore => new Rect(left, top, Math.Max(0, own.Left - left), bottom - top),
                _ => new Rect(own.Right, top, Math.Max(0, right - own.Right), bottom - top),
            };
            return (place, space, FormZoneKind.Area);
        }
        place = place with { Beside = null };
        return isRow
            ? (place, new Rect(cell.Left, Between(rowBands, index, box.Top, box.Bottom), cell.Width, 0), FormZoneKind.RowLine)
            : (place, new Rect(Between(columnBands, index, box.Left, box.Right), cell.Top, 0, cell.Height), FormZoneKind.ColumnLine);
    }

    /// <summary>Each row's and column's stretch of a grid container, whose box is given and whose children's
    /// boxes <paramref name="boxOf"/> gives, in the design's units: the previewer's cells (<paramref name="rowCells"/>,
    /// <paramref name="columnCells"/>) where it gave as many as the grid has, else found from the children's boxes. The
    /// drop rule and the row and column captions both lay the grid out from these.</summary>
    public static ((double Start, double End)[] Rows, (double Start, double End)[] Columns) BandsOf(FormNode grid, Rect box, Func<FormNode, Rect?> boxOf,
        IReadOnlyList<PreviewBand>? rowCells = null, IReadOnlyList<PreviewBand>? columnCells = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(boxOf);
        (int rows, int columns) = FormTextEdits.CountsOf(grid);
        List<(FormNode Node, Rect Box)> drawn = [];
        foreach (FormNode child in grid.Children)
        {
            if (child.Constraints?.Grid is not null && boxOf(child) is { } childBox)
            {
                drawn.Add((child, childBox));
            }
        }
        (double Start, double End)[] rowBands = rowCells?.Count == rows
            ? [.. rowCells.Select(b => (b.Start, b.End))]
            : Bands(rows, drawn.Select(d => (FormTextEdits.CellOf(d.Node).Row, FormTextEdits.CellOf(d.Node).RowSpan, d.Box.Top, d.Box.Bottom)), box.Top, box.Bottom);
        (double Start, double End)[] columnBands = columnCells?.Count == columns
            ? [.. columnCells.Select(b => (b.Start, b.End))]
            : Bands(columns, drawn.Select(d => (FormTextEdits.CellOf(d.Node).Column, FormTextEdits.CellOf(d.Node).ColumnSpan, d.Box.Left, d.Box.Right)), box.Left, box.Right);
        return (rowBands, columnBands);
    }

    /// <summary>The cell range a grid child's selection handle gives, dragged by <paramref name="by"/> from
    /// the child's box (in the design's units), as IntelliJ's span handles snap to whole cells (<c>ResizeProcessor</c>):
    /// each edge the handle moves goes to the row or column its new place is in (a start edge to the band it is before
    /// the end of, an end edge to the last band it is past the start of), the far edge staying put, so the range keeps
    /// at least one cell and never leaves the grid's <paramref name="rowBands"/> and <paramref name="columnBands"/>
    /// (from <see cref="BandsOf"/>). Rows (or columns) the pointer has moved no more than <paramref name="slop"/>
    /// across (or along) keep their span, so a corner dragged one way changes that way's span alone.</summary>
    public static (int Row, int Column, int RowSpan, int ColumnSpan) SpanDragged((int Row, int Column, int RowSpan, int ColumnSpan) cell, Rect box,
        DesignerHandle handle, Vector by, (double Start, double End)[] rowBands, (double Start, double End)[] columnBands, double slop = 0)
    {
        ArgumentNullException.ThrowIfNull(rowBands);
        ArgumentNullException.ThrowIfNull(columnBands);
        (int top, int bottom) = Ends(cell.Row, cell.RowSpan, rowBands.Length);
        (int left, int right) = Ends(cell.Column, cell.ColumnSpan, columnBands.Length);
        // An axis the pointer has not moved along (within the slop) keeps its span: a component painted short of its
        // cells (top-aligned in two rows) would otherwise shrink to the cells its box is in.
        bool across = Math.Abs(by.Y) > slop;
        bool along = Math.Abs(by.X) > slop;
        if (across && handle.HasFlag(DesignerHandle.Top))
        {
            top = Math.Min(Pick(rowBands, box.Top + by.Y), bottom);
        }
        if (across && handle.HasFlag(DesignerHandle.Bottom))
        {
            bottom = Math.Max(PickEnd(rowBands, box.Bottom + by.Y), top);
        }
        if (along && handle.HasFlag(DesignerHandle.Left))
        {
            left = Math.Min(Pick(columnBands, box.Left + by.X), right);
        }
        if (along && handle.HasFlag(DesignerHandle.Right))
        {
            right = Math.Max(PickEnd(columnBands, box.Right + by.X), left);
        }
        return (top, left, bottom - top + 1, right - left + 1);

        static (int First, int Last) Ends(int at, int span, int count)
        {
            int first = Math.Clamp(at, 0, Math.Max(0, count - 1));
            return (first, Math.Clamp(at + span - 1, first, Math.Max(first, count - 1)));
        }
    }

    /// <summary>A cell range's stretch of the design: from the start of its first row and column to the end of its last.</summary>
    public static Rect RangeBox((int Row, int Column, int RowSpan, int ColumnSpan) range, (double Start, double End)[] rowBands, (double Start, double End)[] columnBands)
    {
        ArgumentNullException.ThrowIfNull(rowBands);
        ArgumentNullException.ThrowIfNull(columnBands);
        (double top, double bottom) = Spanned(rowBands, range.Row, range.RowSpan);
        (double left, double right) = Spanned(columnBands, range.Column, range.ColumnSpan);
        return new Rect(left, top, right - left, bottom - top);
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

    /// <summary>The place among a FlowLayout's or a tool bar's children a point is at, handling vertical tool bars and
    /// wrapped FlowLayout rows by selecting the visual row (or vertical axis) before comparing neighbors.</summary>
    public static (FormPlace Place, Rect Zone, FormZoneKind Kind) InOrder(FormNode container, Rect box, Func<FormNode, Rect?> boxOf, Point at)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(boxOf);
        List<(FormNode Node, Rect Box)> drawn = [.. container.Children.Select(c => (Node: c, Box: boxOf(c))).Where(d => d.Box is not null).Select(d => (d.Node, d.Box!.Value))];
        if (drawn.Count == 0)
        {
            return (FormPlace.At(container, 0), box, FormZoneKind.Area);
        }
        bool vertical = container.Kind == FormNodeKind.ToolBar && container.Property("orientation") == "1";
        if (vertical)
        {
            int slot = 0;
            foreach ((FormNode child, Rect childBox) in drawn)
            {
                if (at.Y > childBox.Center.Y)
                {
                    slot = child.Place + 1;
                }
            }
            Rect? before = drawn.LastOrDefault(d => d.Node.Place < slot).Node is not null ? drawn.Last(d => d.Node.Place < slot).Box : null;
            Rect? after = drawn.FirstOrDefault(d => d.Node.Place >= slot).Node is not null ? drawn.First(d => d.Node.Place >= slot).Box : null;
            double y = before is not { } top ? after!.Value.Y : after is not { } bottom ? top.Bottom : (top.Bottom + bottom.Y) / 2;
            return (FormPlace.At(container, slot), new Rect(box.X, y, box.Width, 0), FormZoneKind.RowLine);
        }
        // Group horizontal children into visual rows (overlapping vertical bands) so wrapped FlowLayout rows compare within their own row.
        List<List<(FormNode Node, Rect Box)>> rows = [];
        foreach ((FormNode Node, Rect Box) item in drawn)
        {
            List<(FormNode Node, Rect Box)>? row = rows.LastOrDefault();
            if (row is null || item.Box.Top >= row.Max(r => r.Box.Bottom) - 1)
            {
                rows.Add([item]);
            }
            else
            {
                row.Add(item);
            }
        }
        List<(FormNode Node, Rect Box)> targetRow = rows
            .OrderBy(r =>
            {
                double top = r.Min(i => i.Box.Top);
                double bottom = r.Max(i => i.Box.Bottom);
                return at.Y < top ? top - at.Y : at.Y > bottom ? at.Y - bottom : 0;
            })
            .First();
        int rowSlot = targetRow[0].Node.Place;
        foreach ((FormNode child, Rect childBox) in targetRow)
        {
            if (at.X > childBox.Center.X)
            {
                rowSlot = child.Place + 1;
            }
        }
        double rowTop = targetRow.Min(i => i.Box.Top);
        double rowHeight = targetRow.Max(i => i.Box.Bottom) - rowTop;
        Rect? leftBox = targetRow.LastOrDefault(d => d.Node.Place < rowSlot).Node is not null ? targetRow.Last(d => d.Node.Place < rowSlot).Box : null;
        Rect? rightBox = targetRow.FirstOrDefault(d => d.Node.Place >= rowSlot).Node is not null ? targetRow.First(d => d.Node.Place >= rowSlot).Box : null;
        double x = leftBox is not { } left ? rightBox!.Value.X : rightBox is not { } right ? left.Right : (left.Right + right.X) / 2;
        return (FormPlace.At(container, rowSlot), new Rect(x, rowTop, 0, Math.Max(1, rowHeight)), FormZoneKind.ColumnLine);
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

    /// <summary>The band a value falls in as IntelliJ finds a cell: the first that ends past it, else the last. A value
    /// in the gap before a band is that band's, before its start.</summary>
    private static int Pick((double Start, double End)[] bands, double value)
    {
        for (int i = 0; i < bands.Length; i++)
        {
            if (value < bands[i].End)
            {
                return i;
            }
        }
        return bands.Length - 1;
    }

    /// <summary>The band, shorter than <paramref name="edge"/>, that a value lies within <paramref name="edge"/> of (the
    /// nearest, the first of several on one line), or -1.</summary>
    private static int Collapsed((double Start, double End)[] bands, double value, double edge)
    {
        int found = -1;
        double nearest = double.MaxValue;
        for (int i = 0; i < bands.Length; i++)
        {
            (double start, double end) = bands[i];
            double off = value < start ? start - value : value > end ? value - end : 0;
            if (end - start < edge && off <= edge && off < nearest)
            {
                found = i;
                nearest = off;
            }
        }
        return found;
    }

    /// <summary>A strip <paramref name="edge"/> either side of a band's middle.</summary>
    private static (double Start, double End) Strip((double Start, double End) band, double edge)
    {
        double middle = (band.Start + band.End) / 2;
        return (middle - edge, middle + edge);
    }

    /// <summary>The band an end edge at a value falls in: the last that starts at or before it, else the first. A value in
    /// the gap past a band is that band's, past its end.</summary>
    private static int PickEnd((double Start, double End)[] bands, double value)
    {
        for (int i = bands.Length - 1; i > 0; i--)
        {
            if (value >= bands[i].Start)
            {
                return i;
            }
        }
        return 0;
    }

    /// <summary>From the start of the first band of a span to the end of its last, the span cut to the bands there are.</summary>
    private static (double Start, double End) Spanned((double Start, double End)[] bands, int at, int span)
    {
        int first = Math.Clamp(at, 0, bands.Length - 1);
        int last = Math.Clamp(at + Math.Max(1, span) - 1, first, bands.Length - 1);
        return (bands[first].Start, Math.Max(bands[first].Start, bands[last].End));
    }

    /// <summary>Where a new band at an index goes: between the bands either side of it.</summary>
    private static double Between((double Start, double End)[] bands, int index, double low, double high) =>
        bands.Length == 0 ? (low + high) / 2
        : index <= 0 ? bands[0].Start
        : index >= bands.Length ? bands[^1].End
        : (bands[index - 1].End + bands[index].Start) / 2;
}
