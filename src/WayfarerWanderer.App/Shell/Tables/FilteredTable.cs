namespace WayfarerWanderer.App.Shell.Tables;

/// <summary>A table's rows narrowed to those holding a case-insensitive query in any cell, keeping each row's original
/// row number and file row index. Computed off the UI thread; the underlying file is never modified. A query result is
/// narrowed the same way (<see cref="Holding"/>, <see cref="Pause"/>), its rows in a set of its own.</summary>
public sealed class FilteredTable(Table source, int[] rows, string query) : Table
{
    /// <summary>How long typing in a row filter pauses before the rows are searched.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(150);

    public string Query => query;

    public override Table NarrowedFrom => source;

    /// <summary>Returns <paramref name="source"/> unchanged when <paramref name="query"/> is blank, else a view over the
    /// rows any of whose cells contain <paramref name="query"/> (case-insensitive).</summary>
    public static Table Matching(Table source, string? query, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return source;
        }
        string needle = query.Trim();
        return new FilteredTable(source, Holding(source, needle, cancel), needle);
    }

    /// <summary>The rows any of whose cells, as shown, hold <paramref name="words"/>, case aside; read off the UI thread, and
    /// given up between two rows once <paramref name="cancel"/> is.</summary>
    public static int[] Holding(Table source, string words, CancellationToken cancel)
    {
        int rowCount = source.RowCount;
        int columnCount = source.ColumnCount;
        Func<int, int, string> cells = source.Cells();
        List<int> kept = [];
        for (int row = 0; row < rowCount; row++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int column = 0; column < columnCount; column++)
            {
                if (cells(row, column).Contains(words, StringComparison.OrdinalIgnoreCase))
                {
                    kept.Add(row);
                    break;
                }
            }
        }
        return [.. kept];
    }

    public override int RowCount => rows.Length;

    public override int RecordCount => rows.Length;

    public override int ColumnCount => source.ColumnCount;

    public override string Cell(int row, int column) => source.Cell(rows[row], column);

    public override Func<int, int, string> Cells()
    {
        Func<int, int, string> cells = source.Cells();
        return (row, column) => cells(row < 0 ? row : rows[row], column);
    }

    public override bool IsNumber(int row, int column) => source.IsNumber(rows[row], column);

    public override CellValue ValueOf(int row, int column) => source.ValueOf(rows[row], column);

    public override object? ValueAt(int row, int column) => source.ValueAt(rows[row], column);

    public override string TypeOf(int column) => source.TypeOf(column);

    public override RowWriter? Inserts(TextWriter into, string lineBreak) => source.Inserts(into, lineBreak);

    public override string Header(int column) => source.Header(column);

    public override long RowNumber(int row) => source.RowNumber(rows[row]);

    public override string RowLabel(int row) => source.RowLabel(rows[row]);

    public override int FileRow(int row) => source.FileRow(rows[row]);

    public override bool IsAbsent(int row, int column) => source.IsAbsent(rows[row], column);

    public override bool IsMuted(int row, int column) => source.IsMuted(rows[row], column);

    public override bool IsStrong(int row, int column) => source.IsStrong(rows[row], column);

    public override string? RowTip(int row) => source.RowTip(rows[row]);

    public override object? StandsFor(int row) => source.StandsFor(rows[row]);
}
