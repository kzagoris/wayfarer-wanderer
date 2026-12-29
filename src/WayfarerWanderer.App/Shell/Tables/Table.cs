// From Passenger 7a4897f9 src/Passenger.App/Tables/Table.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Tables;

/// <summary>Cells in rows, as the table view draws them: a header for each column and the body's rows below it. A cell's
/// text is made only when asked, so a large file costs its rows' places, not a string per cell.</summary>
public abstract class Table
{
    /// <summary>The body's rows, the header's not counted.</summary>
    public abstract int RowCount { get; }

    /// <summary>The rows that hold something, as the table's size counts them: a row standing empty for a new one left out.</summary>
    public virtual int RecordCount => RowCount;

    public abstract int ColumnCount { get; }

    /// <summary>A cell's text as shown, empty for none.</summary>
    public abstract string Cell(int row, int column);

    /// <summary>Its cells' texts as <see cref="Cell"/> gives them, a column's header at row -1, for one pass over many: what each
    /// needs beside itself (a database's rows, the secrets known now) is read once, as the pass begins, so none is kept past it.</summary>
    public virtual Func<int, int, string> Cells() => (row, column) => row < 0 ? Header(column) : Cell(row, column);

    /// <summary>Whether a cell holds a number, which is drawn against its column's right edge.</summary>
    public abstract bool IsNumber(int row, int column);

    /// <summary>A column's header: a spreadsheet's letters unless the table has a header row of its own.</summary>
    public virtual string Header(int column) => Letters(column);

    /// <summary>The number shown beside a row, counting from 1.</summary>
    public virtual long RowNumber(int row) => row + 1L;

    /// <summary>What is shown beside a row: its number.</summary>
    public virtual string RowLabel(int row) => RowNumber(row).ToString(CultureInfo.InvariantCulture);

    /// <summary>Where a row shown is in the file's own order.</summary>
    public virtual int FileRow(int row) => row;

    /// <summary>Whether a cell's text may be written over in the table, which changes the file.</summary>
    public virtual bool IsEditable(int row, int column) => false;

    /// <summary>Why a cell may not be written over, in the table's words; null where it may be, or where the table names no
    /// reason of its own.</summary>
    public virtual string? WhyNotWritten(int row, int column) => null;

    /// <summary>Whether a row stands empty for a new one, which a cell written in it makes.</summary>
    public virtual bool IsNewRow(int row) => false;

    /// <summary>What taking some of its rows out of the file is called, null where they cannot be.</summary>
    public virtual string? DeleteTitle(int rows) => null;

    /// <summary>What a cell shows of a change not yet written: written over, in a row added or in one deleted.</summary>
    public virtual CellMark MarkOf(int row, int column) => CellMark.None;

    /// <summary>Why a cell's value doesn't fit its column, which marks it as an error is marked and is its tip; null where it
    /// fits, or where the table doesn't tell.</summary>
    public virtual string? WhyUnfit(int row, int column) => null;

    /// <summary>What a row's number shows of the changes not yet written in it.</summary>
    public virtual CellMark RowMark(int row) => CellMark.None;

    /// <summary>A cell as a sort compares it: a number, a date, text, or nothing.</summary>
    public abstract CellValue ValueOf(int row, int column);

    /// <summary>A cell's value as a copy writes it (<see cref="RowWriter"/>): a number, a date, bytes or text as read, null
    /// for none; the text shown where the table holds nothing else.</summary>
    public virtual object? ValueAt(int row, int column) => Cell(row, column);

    /// <summary>A column's type as its database names it, by which a copy writes its values; empty where none does.</summary>
    public virtual string TypeOf(int column) => string.Empty;

    /// <summary>A writer of its rows as SQL inserts into the table they came from, in their database's SQL; null where they
    /// are no database's.</summary>
    public virtual RowWriter? Inserts(TextWriter into, string lineBreak) => null;

    /// <summary>The table as its file has it, whatever order it is shown in.</summary>
    public virtual Table Unsorted => this;

    /// <summary>Whether a cell stands for a field its row lacks (a document's), drawn muted apart from any value, null too.</summary>
    public virtual bool IsAbsent(int row, int column) => false;

    /// <summary>The column its rows are sorted by and which way; null in the file's own order.</summary>
    public virtual (int Column, bool Descending)? Sort => null;

    /// <summary>Whether a cell's words are drawn muted, as a list's row draws what says least.</summary>
    public virtual bool IsMuted(int row, int column) => false;

    /// <summary>Whether a cell's words are drawn strong, as a list's row draws what sums the others or a method's own name.</summary>
    public virtual bool IsStrong(int row, int column) => false;

    /// <summary>How many of a cell's first characters are drawn muted and plain whatever the rest is, as a list's row draws
    /// a method's type and namespace before its own name.</summary>
    public virtual int MutedBefore(int row, int column) => 0;

    /// <summary>What a row's tip says, its words whole; null for none.</summary>
    public virtual string? RowTip(int row) => null;

    /// <summary>What a row stands for, the same in the table it is shown again in, so the row chosen stays chosen as the table
    /// is listed again; null where its rows are known by their places alone.</summary>
    public virtual object? StandsFor(int row) => null;

    /// <summary>A spreadsheet's name of a column: A to Z, then AA.</summary>
    public static string Letters(int column)
    {
        Span<char> name = stackalloc char[4];
        int at = name.Length;
        for (int n = column + 1; n > 0; n = (n - 1) / 26)
        {
            name[--at] = (char)('A' + (n - 1) % 26);
        }
        return new string(name[at..]);
    }
}

/// <summary>What a cell or a row shows of a change not yet written.</summary>
public enum CellMark
{
    None,
    Changed,
    Added,
    Deleted,
}

/// <summary>What a cell holds, as a sort compares it.</summary>
public enum CellKind
{
    Empty,
    Number,
    Date,
    Text,
}

/// <summary>A cell as a sort compares it: its kind, and a number's value or a date's ticks, which reach every date
/// <see cref="DateTime"/> reads; text is compared as the cell shows it.</summary>
public readonly record struct CellValue(CellKind Kind, double Value = 0);

/// <summary>Bounds on how much of a CSV or TSV file <see cref="CsvTable.Parse(string, char, bool, CsvBounds?, CancellationToken, bool)"/>
/// reads into memory and displays: character count, data rows, columns per row, total cells and cell length.</summary>
public sealed record CsvBounds(
    int MaxChars = 10 * 1024 * 1024,
    int MaxRows = 100_000,
    int MaxColumns = 1_000,
    int MaxCellLength = 8_192,
    int MaxCells = 2_000_000)
{
    public static readonly CsvBounds Default = new();
}

/// <summary>A CSV or TSV file's records, read as RFC 4180 reads them: a quoted field may hold the separator, quotes doubled
/// and line breaks. Each field is kept as where it is in the text, unquoted only when drawn. Bounds cap file length, rows,
/// columns, total cells and rendered cell length so malformed or huge files stay responsive.</summary>
public sealed class CsvTable : Table
{
    /// <summary>How many leading characters <see cref="SeparatorFor"/> scans so a huge single-line file never stalls detection.</summary>
    public const int SeparatorProbe = 65_536;

    private readonly string text;

    /// <summary>Each field's start and end in the text, a pair per field, row after row.</summary>
    private readonly int[] fields;

    /// <summary>Where each record's first field is among the pairs, and one past the last record's.</summary>
    private readonly int[] records;

    private readonly int columns;
    private readonly int first;
    private readonly CsvBounds bounds;
    private readonly bool diskBounded;

    private CsvTable(string text, int[] fields, int[] records, int columns, bool header, char separator,
        CsvBounds bounds, bool truncatedSize, bool truncatedRows, bool truncatedColumns, bool truncatedCells, bool diskBounded)
    {
        this.text = text;
        this.fields = fields;
        this.records = records;
        this.columns = columns;
        this.bounds = bounds;
        this.diskBounded = diskBounded;
        Separator = separator;
        HasHeaderRow = header;
        TruncatedSize = truncatedSize;
        TruncatedRows = truncatedRows;
        TruncatedColumns = truncatedColumns;
        TruncatedCells = truncatedCells;
        first = header && records.Length > 1 ? 1 : 0;
    }

    public char Separator { get; }

    public bool HasHeaderRow { get; }

    /// <summary>Whether the source text exceeded <see cref="CsvBounds.MaxChars"/> and only its leading portion was parsed.</summary>
    public bool TruncatedSize { get; }

    /// <summary>Whether more rows existed past <see cref="CsvBounds.MaxRows"/> or <see cref="CsvBounds.MaxCells"/>.</summary>
    public bool TruncatedRows { get; }

    /// <summary>Whether at least one row had more fields than <see cref="CsvBounds.MaxColumns"/>.</summary>
    public bool TruncatedColumns { get; }

    /// <summary>Whether at least one cell exceeded <see cref="CsvBounds.MaxCellLength"/> characters.</summary>
    public bool TruncatedCells { get; }

    /// <summary>Whether any bound was reached so only part of the file is shown in the table.</summary>
    public bool IsTruncated => TruncatedSize || TruncatedRows || TruncatedColumns || TruncatedCells;

    /// <summary>Plain notice describing why only part of the file is shown, or null when the whole file is shown.</summary>
    public string? TruncationNotice
    {
        get
        {
            if (!IsTruncated)
            {
                return null;
            }
            List<string> parts = [];
            if (TruncatedSize)
            {
                parts.Add(diskBounded
                    ? $"first {FormatBytes(bounds.MaxChars)} of the file"
                    : string.Create(CultureInfo.InvariantCulture, $"first {bounds.MaxChars:N0} characters of the file"));
            }
            if (TruncatedRows)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"first {RowCount:N0} rows"));
            }
            if (TruncatedColumns)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"first {ColumnCount:N0} columns"));
            }
            if (TruncatedCells)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"long cells shortened to {bounds.MaxCellLength:N0} characters"));
            }
            string tail = diskBounded
                ? "This file is too large to edit in Text view."
                : "Switch to Text to view the full file.";
            return $"Showing only part of the file ({string.Join("; ", parts)}). {tail}";
        }
    }

    public override int RowCount => records.Length - 1 - first;

    public override int ColumnCount => columns;

    public override string Cell(int row, int column) => Field(row + first, column);

    public override bool IsNumber(int row, int column) => Number(Unquoted(row, column)) is not null;

    /// <summary>A field as a sort compares it: a number as <see cref="IsNumber"/> reads one, a date as the system's culture
    /// or the invariant one writes it (ISO 8601's among them), else its text.</summary>
    public override CellValue ValueOf(int row, int column)
    {
        ReadOnlySpan<char> field = Unquoted(row, column);
        if (field.Length == 0)
        {
            return new CellValue(CellKind.Empty);
        }
        if (field.Length > 128)
        {
            return new CellValue(CellKind.Text);
        }
        if (Number(field) is { } number)
        {
            return new CellValue(CellKind.Number, number);
        }
        const DateTimeStyles Dated = DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.NoCurrentDateDefault;
        if (DateTime.TryParse(field, CultureInfo.CurrentCulture, Dated, out DateTime date) || DateTime.TryParse(field, CultureInfo.InvariantCulture, Dated, out date))
        {
            return new CellValue(CellKind.Date, date.Ticks);
        }
        return new CellValue(CellKind.Text);
    }

    /// <summary>A field's words without the quotes around them or the spaces at their ends; a doubled quote inside is left
    /// as it is, which no number or date holds. Very long fields are capped so parsing never scans megabytes.</summary>
    private ReadOnlySpan<char> Unquoted(int row, int column)
    {
        ReadOnlySpan<char> field = Span(row + first, column);
        if (field.Length > 256)
        {
            return field[..140];
        }
        // Quoted as a number with thousands' commas must be ("1,234.50"), and Excel reads it as the number it is.
        if (field.Length > 1 && field[0] == '"' && field[^1] == '"')
        {
            field = field[1..^1];
        }
        return field.Trim();
    }

    private static double? Number(ReadOnlySpan<char> field) =>
        field.Length is > 0 and <= 128 && double.TryParse(field, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double value) ? value : null;

    public override string Header(int column) => first == 1 ? Field(0, column) : Letters(column);

    /// <summary>The separator a file's name says (a tab for .tsv), or for a .csv whichever of comma, semicolon and tab its
    /// first record has most of outside quoted fields, bounded to <see cref="SeparatorProbe"/> characters. The record is read
    /// as <see cref="Parse(string, char, bool)"/> reads one, a quoted field's line breaks within it.</summary>
    public static char SeparatorFor(string path, ReadOnlySpan<char> text)
    {
        if (Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase))
        {
            return '\t';
        }
        ReadOnlySpan<char> probe = text.Length > SeparatorProbe ? text[..SeparatorProbe] : text;
        int commas = 0;
        int semicolons = 0;
        int tabs = 0;
        int i = 0;
        while (i < probe.Length)
        {
            // A field, any candidate separator ending it: quoted only where a quote begins it, then on to its end.
            if (probe[i] == '"')
            {
                i = PastQuoted(probe, i, probe.Length, CancellationToken.None);
            }
            while (i < probe.Length && probe[i] is not (',' or ';' or '\t' or '\r' or '\n'))
            {
                i++;
            }
            if (i == probe.Length || probe[i] is '\r' or '\n')
            {
                break;
            }
            switch (probe[i])
            {
                case ',':
                    commas++;
                    break;
                case ';':
                    semicolons++;
                    break;
                case '\t':
                    tabs++;
                    break;
            }
            i++;
        }
        return tabs > commas && tabs > semicolons ? '\t' : semicolons > commas ? ';' : ',';
    }

    /// <summary>Reads a text's records in one pass with default bounds; with <paramref name="header"/>, the first is the columns' names.</summary>
    public static CsvTable Parse(string text, char separator, bool header) =>
        Parse(text, separator, header, CsvBounds.Default, CancellationToken.None, sourceTruncated: false, diskBounded: false);

    /// <summary>Reads a text's records in one pass within <paramref name="bounds"/>, checking <paramref name="cancel"/>
    /// throughout so large or malformed files cancel promptly and stay bounded in memory.</summary>
    public static CsvTable Parse(string text, char separator, bool header, CsvBounds? bounds, CancellationToken cancel = default, bool sourceTruncated = false, bool diskBounded = false)
    {
        CsvBounds raw = bounds ?? CsvBounds.Default;
        CsvBounds limit = new(
            Math.Max(1, raw.MaxChars),
            Math.Max(1, raw.MaxRows),
            Math.Max(1, raw.MaxColumns),
            Math.Max(1, raw.MaxCellLength),
            Math.Max(1, raw.MaxCells));
        bool truncatedSize = sourceTruncated;
        int length = text.Length;
        if (length > limit.MaxChars)
        {
            length = limit.MaxChars;
            truncatedSize = true;
        }
        bool truncatedRows = false;
        bool truncatedColumns = false;
        bool truncatedCells = false;
        long maxRecords = (long)limit.MaxRows + (header ? 1 : 0);
        int initialFields = Math.Min(Math.Min(length / 4, limit.MaxCells) * 2, 1 << 20);
        List<int> fields = new(Math.Max(0, initialFields));
        List<int> records = [];
        int columns = 0;
        int i = 0;
        while (i < length)
        {
            cancel.ThrowIfCancellationRequested();
            if (records.Count >= maxRecords || fields.Count / 2 >= limit.MaxCells
                || (columns > 0 && (long)(records.Count + 1) * columns > limit.MaxCells))
            {
                truncatedRows = true;
                break;
            }
            int record = fields.Count / 2;
            records.Add(record);
            int recordFields = 0;
            int maxColsForRecord = Math.Min(limit.MaxColumns, Math.Max(1, limit.MaxCells / records.Count));
            bool stoppedForCells = false;
            while (true)
            {
                if ((recordFields & 63) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                }
                if (recordFields >= maxColsForRecord)
                {
                    truncatedColumns = true;
                    i = SkipRecord(text, i, length, separator, cancel);
                    break;
                }
                if (fields.Count / 2 >= limit.MaxCells)
                {
                    truncatedRows = true;
                    stoppedForCells = true;
                    if (records.Count > 1)
                    {
                        fields.RemoveRange(record * 2, fields.Count - record * 2);
                        records.RemoveAt(records.Count - 1);
                    }
                    break;
                }
                int start = i;
                bool quoted = i < length && text[i] == '"';
                if (quoted)
                {
                    // Quoted: past its closing quote, then on to the separator or the line's end.
                    i = PastQuoted(text, i, length, cancel);
                }
                int scanned = 0;
                while (i < length && text[i] != separator && text[i] != '\n' && text[i] != '\r')
                {
                    i++;
                    if ((++scanned & 4095) == 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                    }
                }
                int fieldEnd = i;
                fields.Add(start);
                fields.Add(fieldEnd);
                recordFields++;
                if (!truncatedCells && fieldEnd - start > limit.MaxCellLength)
                {
                    if (!quoted || ExceedsCellLength(text.AsSpan(start, fieldEnd - start), limit.MaxCellLength))
                    {
                        truncatedCells = true;
                    }
                }
                if (i < length && text[i] == separator)
                {
                    // A separator last of all still ends in an empty field, which the next turn adds.
                    i++;
                    continue;
                }
                if (i < length && text[i] == '\r')
                {
                    i++;
                }
                if (i < length && text[i] == '\n')
                {
                    i++;
                }
                break;
            }
            if (stoppedForCells)
            {
                if (records.Count == 1)
                {
                    columns = Math.Max(columns, fields.Count / 2 - record);
                }
                break;
            }
            columns = Math.Max(columns, fields.Count / 2 - record);
        }
        records.Add(fields.Count / 2);
        return new CsvTable(text, [.. fields], [.. records], columns, header, separator, limit,
            truncatedSize, truncatedRows, truncatedColumns, truncatedCells, diskBounded);
    }

    /// <summary>Skips past the remaining fields of a record once the column budget is reached, honouring RFC 4180
    /// field-start quoting rules so stray quotes in unquoted discarded columns never swallow subsequent rows.</summary>
    private static int SkipRecord(string text, int i, int length, char separator, CancellationToken cancel)
    {
        int scanned = 0;
        bool atFieldStart = true;
        while (i < length)
        {
            if ((++scanned & 4095) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            char c = text[i];
            if (atFieldStart && c == '"')
            {
                i = PastQuoted(text, i, length, cancel);
                atFieldStart = false;
                continue;
            }
            if (c == separator)
            {
                i++;
                atFieldStart = true;
                continue;
            }
            if (c == '\r')
            {
                i++;
                if (i < length && text[i] == '\n')
                {
                    i++;
                }
                return i;
            }
            if (c == '\n')
            {
                return i + 1;
            }
            atFieldStart = false;
            i++;
        }
        return i;
    }

    /// <summary>Just past the quote that closes a quoted field opened at <paramref name="open"/>, the one no other quote
    /// follows, or <paramref name="length"/> where none does.</summary>
    private static int PastQuoted(ReadOnlySpan<char> text, int open, int length, CancellationToken cancel)
    {
        int i = open + 1;
        int steps = 0;
        while (i < length)
        {
            if ((++steps & 255) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            int chunk = Math.Min(length - i, 16_384);
            int quote = text.Slice(i, chunk).IndexOf('"');
            if (quote < 0)
            {
                i += chunk;
                continue;
            }
            quote += i;
            if (quote + 1 < length && text[quote + 1] == '"')
            {
                i = quote + 2;
                continue;
            }
            return quote + 1;
        }
        return length;
    }

    private static bool ExceedsCellLength(ReadOnlySpan<char> quotedField, int maxCellLength)
    {
        int count = 0;
        int pos = 1;
        bool inQuotes = true;
        while (pos < quotedField.Length)
        {
            if (inQuotes && quotedField[pos] == '"')
            {
                if (pos + 1 < quotedField.Length && quotedField[pos + 1] == '"')
                {
                    count++;
                    pos += 2;
                }
                else
                {
                    inQuotes = false;
                    pos++;
                    continue;
                }
            }
            else
            {
                count++;
                pos++;
            }
            if (count > maxCellLength)
            {
                return true;
            }
        }
        return false;
    }

    private static string FormatBytes(int bytes) =>
        bytes >= 1024 * 1024 ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.#} MB")
        : bytes >= 1024 ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes:N0} bytes");

    private ReadOnlySpan<char> Span(int record, int column)
    {
        int pair = records[record] + column;
        if (pair >= records[record + 1])
        {
            return [];
        }
        int start = fields[pair * 2];
        return text.AsSpan(start, fields[pair * 2 + 1] - start);
    }

    private string Field(int record, int column)
    {
        ReadOnlySpan<char> field = Span(record, column);
        int max = bounds.MaxCellLength;
        if (field.Length == 0)
        {
            return string.Empty;
        }
        if (field[0] != '"')
        {
            return field.Length <= max ? field.ToString() : string.Concat(field[..max], "…");
        }
        if (field.Length >= 2 && field[^1] == '"' && field.Length - 2 <= max && !field[1..^1].Contains('"'))
        {
            return field[1..^1].ToString();
        }
        System.Text.StringBuilder decoded = new(Math.Min(field.Length, max + 1));
        int pos = 1;
        bool inQuotes = true;
        while (pos < field.Length)
        {
            char c = field[pos];
            if (inQuotes && c == '"')
            {
                if (pos + 1 < field.Length && field[pos + 1] == '"')
                {
                    pos += 2;
                }
                else
                {
                    inQuotes = false;
                    pos++;
                    continue;
                }
            }
            else
            {
                pos++;
            }
            if (decoded.Length == max)
            {
                decoded.Append('…');
                break;
            }
            decoded.Append(c);
        }
        return decoded.ToString();
    }
}
