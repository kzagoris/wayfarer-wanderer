// From Passenger 33a182be9 src/Passenger.App/Tables/TableFile.cs, MIT (notices/Passenger/LICENSE): CSV and TSV
// read-only viewer only (no Excel workbooks or .resx/.xlf editing), English literals, cancellable bounded parses,
// bounded disk streaming for oversized files, row filtering, and explicit disposal on document close.
using System.Runtime.CompilerServices;
using System.Text;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App.Shell.Tables;

/// <summary>An open CSV or TSV file as a read-only table: one per open file, shared by the editor groups that show it.
/// Its table is parsed again from its text as typing pauses, so the Text view's edits and disk reloads show in the Table.
/// Oversized files stream only a bounded prefix from disk off the UI thread so the editor never loads gigabytes or
/// overwrites the original. Rows can be filtered and sorted in the view alone without ever modifying the file.</summary>
public sealed class TableFile : IDisposable
{
    /// <summary>How long typing in a CSV pauses before its table is parsed again.</summary>
    private static readonly TimeSpan TypingSettle = TimeSpan.FromMilliseconds(300);

    /// <summary>How long typing in the row filter pauses before rows are filtered again.</summary>
    private static readonly TimeSpan FilterSettle = TimeSpan.FromMilliseconds(150);

    private static readonly ConditionalWeakTable<OpenDocument, TableFile> Files = [];

    /// <summary>Default bounds applied to newly opened CSV/TSV files.</summary>
    public static CsvBounds DefaultBounds { get; set; } = CsvBounds.Default;

    private readonly OpenDocument document;
    private readonly Debounce typing;
    private readonly Debounce filterDebounce;
    private readonly Queue<Task> holds = [];
    private CancellationTokenSource? inFlight;
    private CsvTable? parsed;

    /// <summary>Monotonically increasing generation invalidated on every edit, filter, sort, rename or read start.</summary>
    private int reads;

    /// <summary>Reads begun that have not landed yet, the newest or not.</summary>
    private int reading;
    private bool stale = true;
    private bool viewStale;
    private bool header = true;
    private bool disposed;
    private bool diskBounded;
    private string filter = string.Empty;

    /// <summary>The column the rows are sorted by and which way, null in the file's order.</summary>
    private (int Column, bool Descending)? sort;

    private TableFile(OpenDocument document)
    {
        this.document = document;
        Bounds = DefaultBounds;
        // Parse while the table shows; edits made in Text view are parsed as Table is shown again.
        typing = new Debounce(TypingSettle, () => !disposed && ShowsTable && stale ? ReadAsync() : Task.CompletedTask);
        filterDebounce = new Debounce(FilterSettle, () => !disposed && ShowsTable && viewStale ? ApplyViewAsync() : Task.CompletedTask);
        document.Text.Changed += OnTextChanged;
    }

    /// <summary>Whether a file opens as a table: CSV or TSV.</summary>
    public static bool IsTable(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".tsv";

    /// <summary>An open file's table, made as it is first asked for; null for a file that is no CSV or TSV.</summary>
    public static TableFile? For(OpenDocument document) =>
        document.HoldsText && IsTable(document.Path) ? Files.GetValue(document, static d => new TableFile(d)) : null;

    /// <summary>The existing table for an open document without creating one; null if none was created.</summary>
    public static TableFile? Existing(OpenDocument document) =>
        Files.TryGetValue(document, out TableFile? existing) ? existing : null;

    /// <summary>Raised on the UI thread as the table, problem or choices change.</summary>
    public event EventHandler? Changed;

    /// <summary>Bounds applied when parsing this file.</summary>
    public CsvBounds Bounds { get; set; }

    /// <summary>When true, the file exceeded <see cref="Bounds"/> on disk so the viewer streams only a bounded prefix
    /// off the UI thread and keeps the document read-only so a partial snapshot can never overwrite the original.</summary>
    public bool IsDiskBounded
    {
        get => diskBounded;
        set => diskBounded = value;
    }

    /// <summary>The document this table reads from.</summary>
    public OpenDocument Document => document;

    /// <summary>The last parsed CSV table before filtering and sorting; null before the first parse lands or when it failed.</summary>
    public CsvTable? Parsed => parsed;

    /// <summary>The table as last read, filtered and sorted; null before the first read lands, or when it failed.</summary>
    public Table? Table { get; private set; }

    /// <summary>Why the file could not be read as a table, or null.</summary>
    public string? Problem { get; private set; }

    public bool IsReading => reading > 0;

    public bool IsDisposed => disposed;

    /// <summary>Whether this file shows as its table, else as its text.</summary>
    public bool ShowsTable { get; private set; } = true;

    /// <summary>The active row filter query, empty for none.</summary>
    public string Filter => filter;

    /// <summary>The active column sort, null for file order.</summary>
    public (int Column, bool Descending)? Sort => sort;

    /// <summary>Whether the first record names the columns.</summary>
    public bool HeaderRow
    {
        get => header;
        set
        {
            if (!disposed && value != header)
            {
                header = value;
                stale = true;
                InvalidateInFlight();
                if (ShowsTable)
                {
                    IdeErrors.Observe(ReadAsync());
                }
                else
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    /// <summary>Updates the row filter with a short typing debounce; view-only, never modifies the file.</summary>
    public void SetFilter(string query)
    {
        string next = query ?? string.Empty;
        if (disposed || next == filter)
        {
            return;
        }
        filter = next;
        viewStale = true;
        InvalidateInFlight();
        if (!ShowsTable)
        {
            filterDebounce.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (string.IsNullOrEmpty(next))
        {
            filterDebounce.Stop();
            IdeErrors.Observe(ApplyViewAsync());
        }
        else
        {
            filterDebounce.Restart();
        }
    }

    /// <summary>Updates and applies the row filter immediately off the UI thread.</summary>
    public void SetFilterNow(string query)
    {
        string next = query ?? string.Empty;
        if (disposed)
        {
            return;
        }
        filter = next;
        viewStale = true;
        filterDebounce.Stop();
        InvalidateInFlight();
        if (ShowsTable)
        {
            IdeErrors.Observe(ApplyViewAsync());
        }
        else
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Sorts the rows by a column one way, or puts them back in the file's order for null. The file is never
    /// changed.</summary>
    public void SortBy((int Column, bool Descending)? wanted)
    {
        if (disposed)
        {
            return;
        }
        sort = wanted;
        viewStale = true;
        InvalidateInFlight();
        if (parsed is null)
        {
            if (ShowsTable)
            {
                IdeErrors.Observe(ReadAsync());
            }
            return;
        }
        if (ShowsTable)
        {
            IdeErrors.Observe(ApplyViewAsync());
        }
    }

    public void ShowTable(bool table)
    {
        if (disposed || table == ShowsTable)
        {
            return;
        }
        ShowsTable = table;
        Changed?.Invoke(this, EventArgs.Empty);
        Follow();
    }

    /// <summary>The table is about to be shown: parse or apply any pending filter/sort if out of date.</summary>
    public void Follow()
    {
        if (disposed || !ShowsTable)
        {
            return;
        }
        if (stale)
        {
            IdeErrors.Observe(ReadAsync());
        }
        else if (viewStale)
        {
            IdeErrors.Observe(ApplyViewAsync());
        }
    }

    /// <summary>Invalidates delimiter detection and parsed rows after the underlying file is renamed or rewritten on disk.</summary>
    public void RefreshFromSource()
    {
        if (disposed)
        {
            return;
        }
        stale = true;
        InvalidateInFlight();
        if (ShowsTable)
        {
            IdeErrors.Observe(ReadAsync());
        }
    }

    /// <summary>Holds each of the next reads back until its task ends, for tests to land parses out of order or close
    /// while reading.</summary>
    public void HoldNext(params Task[] until)
    {
        foreach (Task hold in until)
        {
            holds.Enqueue(hold);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        typing.Stop();
        filterDebounce.Stop();
        InvalidateInFlight();
        document.Text.Changed -= OnTextChanged;
        Files.Remove(document);
        parsed = null;
        Table = null;
        Problem = null;
        Changed = null;
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (disposed)
        {
            return;
        }
        stale = true;
        // Immediately invalidate any in-flight parse so an older read cannot land during the typing debounce.
        InvalidateInFlight();
        if (ShowsTable)
        {
            typing.Restart();
        }
    }

    private void InvalidateInFlight()
    {
        reads++;
        CancelInFlight();
    }

    private void CancelInFlight()
    {
        if (inFlight is { } current)
        {
            inFlight = null;
            try
            {
                current.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            current.Dispose();
        }
    }

    private Task ApplyViewAsync()
    {
        if (disposed)
        {
            return Task.CompletedTask;
        }
        if (parsed is null || stale)
        {
            stale = true;
            return ReadAsync();
        }
        return TransformAsync(parsed);
    }

    /// <summary>Applies the active filter and sort to an already-parsed <see cref="CsvTable"/> off the UI thread.</summary>
    private async Task TransformAsync(CsvTable source)
    {
        if (disposed)
        {
            return;
        }
        viewStale = false;
        filterDebounce.Stop();
        CancelInFlight();
        CancellationTokenSource cts = inFlight = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        int read = ++reads;
        reading++;
        string query = filter;
        (int Column, bool Descending)? by = sort;
        bool named = header;
        TextSnapshot snapshot = document.Text.Snapshot;
        try
        {
            Table transformed = await BackgroundWork.Run(() =>
            {
                Table filtered = FilteredTable.Matching(source, query, token);
                return TableSort.AsAsked(filtered, by, token);
            });
            if (!disposed && read == reads && !token.IsCancellationRequested
                && (diskBounded || ReferenceEquals(document.Text.Snapshot, snapshot))
                && query == filter && by == sort && named == header)
            {
                Table = transformed;
                Problem = null;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!disposed && read == reads && !token.IsCancellationRequested
                && (diskBounded || ReferenceEquals(document.Text.Snapshot, snapshot)))
            {
                Table = null;
                Problem = $"{document.Name} could not be read as a table: {error.Message}";
            }
        }
        finally
        {
            reading--;
            if (ReferenceEquals(inFlight, cts))
            {
                inFlight = null;
            }
            cts.Dispose();
        }
        if (!disposed && (read == reads || reading == 0))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ReadAsync()
    {
        if (disposed)
        {
            return;
        }
        stale = false;
        viewStale = false;
        typing.Stop();
        filterDebounce.Stop();
        CancelInFlight();
        CancellationTokenSource cts = inFlight = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        int read = ++reads;
        reading++;
        Changed?.Invoke(this, EventArgs.Empty);
        string path = document.Path;
        bool named = header;
        string query = filter;
        (int Column, bool Descending)? by = sort;
        CsvBounds limit = Bounds;
        bool fromDisk = diskBounded;
        Encoding chosenEncoding = document.Encoding;
        TextSnapshot snapshot = document.Text.Snapshot;
        try
        {
            if (holds.TryDequeue(out Task? hold))
            {
                await hold;
            }
            if (disposed || read != reads || token.IsCancellationRequested)
            {
                return;
            }
            (CsvTable raw, Table shown) = await BackgroundWork.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                string all;
                bool sourceTruncated;
                if (fromDisk)
                {
                    (all, sourceTruncated) = ReadBoundedPrefixFromDisk(path, limit.MaxChars, chosenEncoding, token);
                }
                else
                {
                    sourceTruncated = snapshot.Length > limit.MaxChars;
                    all = sourceTruncated ? snapshot.GetText(0, limit.MaxChars) : snapshot.ToString();
                }
                CsvTable csv = CsvTable.Parse(all, CsvTable.SeparatorFor(path, all), named, limit, token, sourceTruncated, fromDisk);
                Table filtered = FilteredTable.Matching(csv, query, token);
                Table sorted = TableSort.AsAsked(filtered, by, token);
                return (csv, sorted);
            });
            // An older read landing after a later edit, filter, rename or close is dropped.
            if (!disposed && read == reads && !token.IsCancellationRequested
                && (fromDisk || ReferenceEquals(document.Text.Snapshot, snapshot))
                && query == filter && by == sort && named == header && path == document.Path)
            {
                parsed = raw;
                Table = shown;
                Problem = null;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!disposed && read == reads && !token.IsCancellationRequested
                && (fromDisk || ReferenceEquals(document.Text.Snapshot, snapshot)))
            {
                parsed = null;
                Table = null;
                Problem = $"{document.Name} could not be read as a table: {error.Message}";
            }
        }
        finally
        {
            reading--;
            if (ReferenceEquals(inFlight, cts))
            {
                inFlight = null;
            }
            cts.Dispose();
        }
        if (!disposed && (read == reads || reading == 0))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static (string Text, bool Truncated) ReadBoundedPrefixFromDisk(string path, int maxBytes, Encoding chosen, CancellationToken cancel)
    {
        int cap = Math.Max(1, maxBytes);
        using Stream stream = FileText.OpenRead(path);
        byte[] buffer = new byte[Math.Min(cap + 1, (int)Math.Min(stream.Length, cap + 1))];
        int total = 0;
        while (total < buffer.Length)
        {
            cancel.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, total, Math.Min(65_536, buffer.Length - total));
            if (read <= 0)
            {
                break;
            }
            total += read;
        }
        bool truncated = total > cap || stream.Length > cap;
        int usable = Math.Min(total, cap);
        // Trim any partial trailing multi-byte UTF-8 sequence when slicing mid-file so strict UTF-8 decoding succeeds.
        if (truncated && FileText.Bom(buffer.AsSpan(0, usable)) is null or UTF8Encoding)
        {
            usable = TrimIncompleteUtf8Tail(buffer.AsSpan(0, usable));
        }
        FileText? decoded = FileText.FromBytes(buffer.AsSpan(0, usable), chosen, () => EditorConfig.For(path).Charset);
        if (decoded is null)
        {
            throw new InvalidDataException($"Cannot read binary file '{Path.GetFileName(path)}' as a table.");
        }
        return (decoded.Text, truncated);
    }

    private static int TrimIncompleteUtf8Tail(ReadOnlySpan<byte> bytes)
    {
        int len = bytes.Length;
        int check = Math.Min(len, 4);
        for (int i = 1; i <= check; i++)
        {
            byte b = bytes[len - i];
            if ((b & 0x80) == 0)
            {
                return len;
            }
            if ((b & 0xC0) == 0xC0)
            {
                int expected = (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : (b & 0xF8) == 0xF0 ? 4 : 1;
                return i < expected ? len - i : len;
            }
        }
        return len;
    }
}
