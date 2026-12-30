using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>CSV and TSV read-only table viewer: delimiter detection, RFC 4180 quoting, uneven rows, encodings,
/// bounded and cancellable parsing, stale-parse rejection, closing while reading, sorting, filtering, cell search,
/// copying, and switching between Table and Text views.</summary>
public sealed class CsvViewerTests : IDisposable
{
    private readonly string folder = TestFolders.Create("wayfarer-csv-");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => TestFolders.Delete(folder);

    [Fact]
    public void DelimiterDetectionHandlesCommaSemicolonTabAndQuotedSeparators()
    {
        Assert.Equal(',', CsvTable.SeparatorFor("data.csv", "name,\"a;b;c\",x\n1,2,3\n"));
        Assert.Equal(';', CsvTable.SeparatorFor("data.csv", "Name;\"Smith, Jones\";Total\nAda;London;42\n"));
        Assert.Equal(',', CsvTable.SeparatorFor("data.csv", "\"a;\nb;c;d\",x,y\n1;2;3;4;5;6"));
        Assert.Equal('\t', CsvTable.SeparatorFor("data.csv", "name\tcity\ttotal\nAda\tLondon\t42\n"));
        Assert.Equal('\t', CsvTable.SeparatorFor("data.TSV", "a;b;c,d,e\n1;2;3\n"));
        Assert.Equal(',', CsvTable.SeparatorFor("empty.csv", string.Empty));

        // A huge single-line file without newlines is bounded by SeparatorProbe and still detects the delimiter.
        string hugeLine = string.Join(';', Enumerable.Repeat("val", 40_000));
        Assert.Equal(';', CsvTable.SeparatorFor("huge.csv", hugeLine));
    }

    [Fact]
    public void QuotingLineBreaksDoubledQuotesAndUnevenRowsArePreserved()
    {
        const string csv =
            "Name,City,Note,Total\r\n" +
            "Ada,London,\"Wrote the \"\"first\"\" program\",\"1,234.50\"\r\n" +
            "Alan,\"Wilmslow, Cheshire\",\"two\nlines\"\r\n" +
            "Grace,New York,Compiler,980,ExtraCol\n" +
            "Linus\n";

        CsvTable table = CsvTable.Parse(csv, ',', header: true);
        Assert.False(table.IsTruncated);
        Assert.Equal(4, table.RowCount);
        Assert.Equal(5, table.ColumnCount);
        Assert.Equal(["Name", "City", "Note", "Total", ""], Enumerable.Range(0, table.ColumnCount).Select(table.Header));

        // Doubled quotes and quoted numbers
        Assert.Equal("Wrote the \"first\" program", table.Cell(0, 2));
        Assert.Equal("1,234.50", table.Cell(0, 3));
        Assert.True(table.IsNumber(0, 3));

        // Embedded newline and shorter row kept rather than dropped
        Assert.Equal("Wilmslow, Cheshire", table.Cell(1, 1));
        Assert.Equal("two\nlines", table.Cell(1, 2));
        Assert.Equal(string.Empty, table.Cell(1, 3));
        Assert.Equal(string.Empty, table.Cell(1, 4));

        // Wider row expands column count
        Assert.Equal("ExtraCol", table.Cell(2, 4));

        // Single-field uneven row kept
        Assert.Equal("Linus", table.Cell(3, 0));
        Assert.Equal(string.Empty, table.Cell(3, 1));

        // Unterminated quote at EOF does not throw
        CsvTable unterminated = CsvTable.Parse("a,b\n\"open, never closed", ',', header: true);
        Assert.Equal(1, unterminated.RowCount);
        Assert.Equal("open, never closed", unterminated.Cell(0, 0));
    }

    [Fact]
    public void BoundsCapSizeRowsColumnsCellsAndSupportCancellation()
    {
        // Row bound
        string manyRows = "k,v\n" + string.Join('\n', Enumerable.Range(1, 25).Select(i => $"r{i},{i}"));
        CsvTable rowCapped = CsvTable.Parse(manyRows, ',', header: true, new CsvBounds(MaxRows: 5), Cancel);
        Assert.True(rowCapped.TruncatedRows);
        Assert.True(rowCapped.IsTruncated);
        Assert.Equal(5, rowCapped.RowCount);
        Assert.Contains("5 rows", rowCapped.TruncationNotice, StringComparison.Ordinal);

        // Column bound (with quoted newline AND stray mid-field quote in skipped tail so row 2 still parses cleanly!)
        string wide = "c1,c2,c3,5\" screen,\"tail\nstill_row1\",c6\nv1,v2,v3,v4,v5,v6\n";
        CsvTable colCapped = CsvTable.Parse(wide, ',', header: true, new CsvBounds(MaxColumns: 2), Cancel);
        Assert.True(colCapped.TruncatedColumns);
        Assert.Equal(2, colCapped.ColumnCount);
        Assert.Equal(1, colCapped.RowCount);
        Assert.Equal(["c1", "c2"], [colCapped.Header(0), colCapped.Header(1)]);
        Assert.Equal(["v1", "v2"], [colCapped.Cell(0, 0), colCapped.Cell(0, 1)]);
        Assert.Contains("2 columns", colCapped.TruncationNotice, StringComparison.Ordinal);

        // Logical cell rectangle budget prevents uneven 100-col header + many 1-field rows from blowing past MaxCells
        string unevenRect = string.Join(',', Enumerable.Range(0, 50).Select(i => $"h{i}")) + "\n"
            + string.Join('\n', Enumerable.Repeat("x", 100));
        CsvTable rectCapped = CsvTable.Parse(unevenRect, ',', header: true, new CsvBounds(MaxCells: 200), Cancel);
        Assert.True(rectCapped.TruncatedRows);
        Assert.True((long)(rectCapped.RowCount + 1) * rectCapped.ColumnCount <= 200);

        // Cell length bound (both unquoted and quoted with doubled quotes)
        string longPlain = new('x', 50);
        string longQuoted = "\"" + new string('q', 30) + "\"\"" + new string('z', 30) + "\"";
        CsvTable cellCapped = CsvTable.Parse($"a,b\n{longPlain},{longQuoted}\n", ',', header: true, new CsvBounds(MaxCellLength: 10), Cancel);
        Assert.True(cellCapped.TruncatedCells);
        Assert.Equal(new string('x', 10) + "…", cellCapped.Cell(0, 0));
        Assert.Equal(new string('q', 10) + "…", cellCapped.Cell(0, 1));
        Assert.Contains("10 characters", cellCapped.TruncationNotice, StringComparison.Ordinal);

        // Size bound
        CsvTable sizeCapped = CsvTable.Parse(manyRows, ',', header: true, new CsvBounds(MaxChars: 24), Cancel);
        Assert.True(sizeCapped.TruncatedSize);
        Assert.Contains("24 characters", sizeCapped.TruncationNotice, StringComparison.Ordinal);

        // Huge one-line file bounded cleanly without freezing or exhausting memory
        string hugeOneLine = string.Join(',', Enumerable.Repeat("cell", 50_000));
        CsvTable boundedLine = CsvTable.Parse(hugeOneLine, ',', header: false, new CsvBounds(MaxColumns: 100), Cancel);
        Assert.True(boundedLine.TruncatedColumns);
        Assert.Equal(1, boundedLine.RowCount);
        Assert.Equal(100, boundedLine.ColumnCount);

        // Cancellation is honoured immediately
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => CsvTable.Parse(manyRows, ',', header: true, CsvBounds.Default, cancelled.Token));
    }

    [Fact]
    public void SortAndFilterComposeAndPreserveFileRowNumbersWithoutMutatingSource()
    {
        const string csv = "Name,City,Score\nAda,London,100\nAlan,Manchester,25\nGrace,London,50\nLinus,Helsinki,\n";
        CsvTable parsed = CsvTable.Parse(csv, ',', header: true);

        Table filtered = FilteredTable.Matching(parsed, "london", Cancel);
        Assert.Equal(2, filtered.RowCount);
        Assert.Equal([1L, 3L], [filtered.RowNumber(0), filtered.RowNumber(1)]);
        Assert.Equal(["Ada", "Grace"], [filtered.Cell(0, 0), filtered.Cell(1, 0)]);

        Table sorted = TableSort.AsAsked(filtered, (2, false), Cancel);
        Assert.Equal(["Grace", "Ada"], [sorted.Cell(0, 0), sorted.Cell(1, 0)]);
        Assert.Equal([3L, 1L], [sorted.RowNumber(0), sorted.RowNumber(1)]);

        // Empty cells go last both ascending and descending
        Table asc = TableSort.AsAsked(parsed, (2, false), Cancel);
        Assert.Equal(["Alan", "Grace", "Ada", "Linus"], Enumerable.Range(0, asc.RowCount).Select(r => asc.Cell(r, 0)));
        Table desc = TableSort.AsAsked(parsed, (2, true), Cancel);
        Assert.Equal(["Ada", "Grace", "Alan", "Linus"], Enumerable.Range(0, desc.RowCount).Select(r => desc.Cell(r, 0)));

        // Search across cells
        TableSearch found = TableSearch.Find(parsed, new SearchQuery("on", MatchCase: false, WholeWords: false, Regex: false), Cancel);
        Assert.Equal([(0, 1), (2, 1)], found.Matches);
        Assert.Equal(0, found.NextFrom((0, 0), including: true));
        Assert.Equal(1, found.NextFrom((0, 1), including: false));
        Assert.Equal(0, found.PreviousFrom((2, 1)));
    }

    [AvaloniaFact]
    public async Task CsvAndTsvOpenAsReadOnlyTablesSwitchToTextAndFollowEditsAndDiskChanges()
    {
        string csvPath = Path.Combine(folder, "people.csv");
        string tsvPath = Path.Combine(folder, "items.tsv");
        string javaPath = Path.Combine(folder, "Main.java");
        File.WriteAllText(csvPath, "Name,City,Total\nAda,London,\"1,234.50\"\nAlan,Wilmslow,980\n");
        File.WriteAllText(tsvPath, "Key\tValue\nalpha\t10\nbeta\t20\n");
        File.WriteAllText(javaPath, "class Main {}\n");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenSource(csvPath);
            TableViewer viewer = window.ActiveTableViewer!;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 2 }, "initial CSV table to load");

            CellGrid grid = window.ActiveTableGrid!;
            Assert.True(viewer.ShowsTable);
            Assert.False(window.Welcome.IsVisible);
            Assert.Equal(["Name", "City", "Total"], Enumerable.Range(0, 3).Select(grid.Table!.Header));
            Assert.Equal("Ada", grid.Table.Cell(0, 0));
            Assert.Equal("1,234.50", grid.Table.Cell(0, 2));
            Assert.True(grid.Table.IsNumber(0, 2));

            // Table is strictly read-only
            grid.Choose((0, 0), (0, 0));
            Assert.False(grid.BeginWriting());

            // ActionRegistry, MainMenuPlaces, Find Action, IsChecked and WhyNot
            IdeAction action = window.Actions.Registry[A.TableView]!;
            Assert.Contains(MainMenuPlaces.Of(A.TableView), p => p.Path == "View");
            Assert.Contains(window.Actions.Registry.Find("Table View"), a => a.Id == A.TableView);
            Assert.Null(action.WhyNot(window.Actions.Registry.Context()));
            Assert.True(action.IsChecked!(window.Actions.Registry.Context()));

            IdeAction headerAction = window.Actions.Registry[A.TableHeaderRow]!;
            Assert.Contains(MainMenuPlaces.Of(A.TableHeaderRow), p => p.Path == "View");
            Assert.Contains(window.Actions.Registry.Find("First Row Is Header"), a => a.Id == A.TableHeaderRow);
            Assert.True(headerAction.IsChecked!(window.Actions.Registry.Context()));
            Assert.Contains(MainMenuPlaces.Of(A.CopyAsCsv), p => p.Path == "Edit/Copy As");
            Assert.Contains(MainMenuPlaces.Of(A.CopyAsJson), p => p.Path == "Edit/Copy As");

            // Hidden editor is not visible and cannot be mutated by editing actions while Table is shown
            Assert.False(window.Editor.IsVisible);
            Assert.NotNull(window.Actions.Registry.WhyNot(A.MoveStatementUp, window.Actions.Registry.Context()));
            Assert.NotNull(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.SplitLine, window.Actions.Registry.Context()));
            Assert.NotNull(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.DeleteToLineEnd, window.Actions.Registry.Context()));

            // NavigateTo switches to Text view and focuses the editor
            window.NavigateTo(csvPath, new TextPosition(1, 0));
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.ShowsTable);
            Assert.True(window.Editor.IsVisible);
            Assert.Equal("Show Table to change the header row", headerAction.WhyNot(window.Actions.Registry.Context()));
            Assert.True(window.Actions.TryExecute(A.TableView));
            await Wait.UntilAsync(() => viewer.ShowsTable && viewer.View.Table is { RowCount: 2 }, "table restored after NavigateTo");

            // Unchecking First row is header turns row 0 into data with spreadsheet column letters
            CheckBox headerBox = viewer.Header.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "TableHeaderRow");
            headerBox.IsChecked = false;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 3 } && viewer.View.Table.Header(0) == "A", "header row toggle to take effect");
            Assert.Equal("Name", viewer.View.Table!.Cell(0, 0));
            headerBox.IsChecked = true;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 2 } && viewer.View.Table.Header(0) == "Name", "header row restored");

            // Switch to Text via ShowText segment, edit text, switch back via ShowTable segment
            ToggleButton showText = viewer.Header.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "ShowText");
            ToggleButton showTable = viewer.Header.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "ShowTable");
            showText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.ShowsTable);
            Assert.Null(window.ActiveTableGrid);
            Assert.False(action.IsChecked!(window.Actions.Registry.Context()));

            OpenDocument doc = window.ShownFile!;
            string edited = doc.Text.Snapshot.ToString() + "Grace,New York,500\n";
            doc.Text.SetText(edited, SelectionSet.Single(0));
            showTable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 3 }, "edited row to show in table");
            Assert.Equal("Grace", viewer.View.Table!.Cell(2, 0));

            // Toggle via Table View action too
            Assert.True(window.Actions.TryExecute(A.TableView));
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.ShowsTable);
            Assert.True(window.Actions.TryExecute(A.TableView));
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewer.ShowsTable);

            // Save, then rewrite file on disk without calling Reload(): standalone WatchedFile updates the table automatically
            Assert.True(window.Actions.TryExecute(A.Save));
            Assert.False(doc.IsModified);
            File.WriteAllText(csvPath, "Name,City,Total\nLinus,Helsinki,42\n");
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Cell(0, 0) == "Linus", "automatic disk watcher reload to update table");

            // Unsaved edits in Text are never overwritten by an external disk change
            doc.Text.SetText("Name,City,Total\nLocalEdit,Oslo,7\n", SelectionSet.Single(0));
            Assert.True(doc.IsModified);
            File.WriteAllText(csvPath, "Name,City,Total\nDiskOverwrite,Paris,99\n");
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Cell(0, 0) == "LocalEdit", "unsaved edit kept in table");
            Assert.Contains("LocalEdit", doc.Text.Snapshot.ToString(), StringComparison.Ordinal);
            // Restore clean state so subsequent tabs/close don't keep dirty state
            Assert.True(window.Actions.TryExecute(A.Save));

            // Open TSV file: tab-delimited table
            window.OpenSource(tsvPath);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 2 } && viewer.View.Table.Header(0) == "Key", "TSV table to load");
            Assert.Equal("beta", viewer.View.Table!.Cell(1, 0));
            Assert.Equal("20", viewer.View.Table.Cell(1, 1));

            // Non-CSV file hides table viewer and greys Table View with concrete WhyNot
            window.OpenSource(javaPath);
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.Header.IsVisible);
            Assert.False(viewer.Body.IsVisible);
            Assert.Equal("Table View is for CSV and TSV files", action.WhyNot(window.Actions.Registry.Context()));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EncodingsMatchEditorDecodingForUtf8BomUtf16AndLatin1()
    {
        string utf8Bom = Path.Combine(folder, "utf8bom.csv");
        string utf16Le = Path.Combine(folder, "utf16.csv");
        string latin1 = Path.Combine(folder, "latin1.csv");

        File.WriteAllBytes(utf8Bom, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("Café,City\nEspressó,Zürich\n")]);
        File.WriteAllBytes(utf16Le, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("Name,Town\nÅsa,Malmö\n")]);
        File.WriteAllBytes(latin1, Encoding.Latin1.GetBytes("Name,City\nRené,München\n"));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenSource(utf8Bom);
            TableViewer viewer = window.ActiveTableViewer!;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Header(0) == "Café", "UTF-8 BOM CSV to load");
            Assert.Equal("Espressó", viewer.View.Table!.Cell(0, 0));
            Assert.Equal("Zürich", viewer.View.Table.Cell(0, 1));

            window.OpenSource(utf16Le);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Cell(0, 0) == "Åsa", "UTF-16 LE CSV to load");
            Assert.Equal("Malmö", viewer.View.Table!.Cell(0, 1));

            window.OpenSource(latin1);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Cell(0, 0) == "René", "Latin-1 CSV to load");
            Assert.Equal("München", viewer.View.Table!.Cell(0, 1));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SortFilterSearchCopyAndTruncationBannerWorkWithoutModifyingFile()
    {
        string csvPath = Path.Combine(folder, "sales.csv");
        const string original = "Item,Region,Amount\nWidget,North,250\nGadget,South,50\nGizmo,North,100\n";
        File.WriteAllText(csvPath, original);

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenSource(csvPath);
            TableViewer viewer = window.ActiveTableViewer!;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 3 }, "sales CSV to load");
            OpenDocument doc = window.ShownFile!;

            // Sort ascending by Amount (column 2): view changes, file stays untouched
            viewer.File!.SortBy((2, false));
            await Wait.UntilAsync(() => viewer.View.Table?.Cell(0, 0) == "Gadget", "sort ascending to complete");
            Assert.Equal(["Gadget", "Gizmo", "Widget"], [viewer.View.Table!.Cell(0, 0), viewer.View.Table.Cell(1, 0), viewer.View.Table.Cell(2, 0)]);
            Assert.False(doc.IsModified);
            Assert.Equal(original, File.ReadAllText(csvPath));

            // Filter rows to "north": narrows view while keeping sort order
            viewer.FilterBox.Text = "north";
            // The box tells of its text by a message of its own, which left waiting would filter again after the filter is cleared below.
            Dispatcher.UIThread.RunJobs();
            viewer.File.SetFilterNow("north");
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 2 }, "row filter to complete");
            Assert.Equal(["Gizmo", "Widget"], [viewer.View.Table!.Cell(0, 0), viewer.View.Table.Cell(1, 0)]);
            Assert.False(doc.IsModified);

            // Clear filter restores all 3 rows still sorted
            viewer.FilterBox.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            viewer.File.SetFilterNow(string.Empty);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 3 }, "clearing filter to restore all rows");

            // FindBar searches cells, steps through matches, and greys Replace
            Assert.Equal("Show Text to replace", window.Actions.Registry.WhyNot(A.Replace, window.Actions.Registry.Context()));
            Assert.True(window.Actions.TryExecute(A.Find));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindBar.IsVisible);
            Assert.Same(viewer.View, window.FindBar.Table);
            window.FindBar.QueryBox.Text = "North";
            await Wait.UntilAsync(() => window.FindBar.CountText == "1/2", "FindBar cell search to find 2 matches", () => window.FindBar.CountText);
            Assert.Equal((1, 1), viewer.View.Caret);
            Assert.True(window.Actions.TryExecute(A.FindNext));
            await Wait.UntilAsync(() => window.FindBar.CountText == "2/2", "FindNext to advance to second match", () => window.FindBar.CountText);
            Assert.Equal((2, 1), viewer.View.Caret);
            window.FindBar.Close();
            Assert.False(window.FindBar.IsVisible);

            // Copy and Copy As (CSV, TSV, JSON) on chosen cells, clipboard size cap, and Edit menu Cut/Paste refused
            viewer.View.Focus();
            viewer.View.Choose((0, 0), (1, 1));
            Assert.Equal("Gadget\tSouth\nGizmo\tNorth\n", viewer.View.ChosenText().ReplaceLineEndings("\n"));
            string? asCsv = viewer.View.CopiedAs(A.CopyAsCsv);
            Assert.NotNull(asCsv);
            Assert.Contains("Item,Region", asCsv, StringComparison.Ordinal);
            Assert.Contains("Gadget,South", asCsv, StringComparison.Ordinal);
            string? asTsv = viewer.View.CopiedAs(A.CopyAsTsv);
            Assert.Equal("Gadget\tSouth\nGizmo\tNorth\n", asTsv?.ReplaceLineEndings("\n"));
            string? asJson = viewer.View.CopiedAs(A.CopyAsJson);
            Assert.NotNull(asJson);
            Assert.Contains("\"Item\":\"Gadget\"", asJson, StringComparison.Ordinal);
            Assert.Contains("\"Region\":\"North\"", asJson, StringComparison.Ordinal);
            Assert.Null(viewer.View.CopiedAs(A.CopyAsJson, maxChars: 12, out bool tooLarge));
            Assert.True(tooLarge);
            Assert.NotNull(viewer.View.WhyNotCopy(A.CopyAsInserts));
            Assert.Null(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.Copy, window.Actions.Registry.Context()));
            Assert.Null(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.SelectAll, window.Actions.Registry.Context()));
            Assert.Equal("The table is read-only", window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.Cut, window.Actions.Registry.Context()));
            Assert.Equal("The table is read-only", window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.Paste, window.Actions.Registry.Context()));

            // Truncation banner appears plainly when bounds are hit
            viewer.File.Bounds = new CsvBounds(MaxRows: 2);
            viewer.File.HeaderRow = false;
            await Wait.UntilAsync(() => viewer.Notice.IsVisible, "truncation banner to appear");
            Assert.Contains("Showing only part of the file", viewer.Notice.Said, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StaleParseIsDroppedAndClosingWhileReadingDisposesCleanly()
    {
        string csvPath = Path.Combine(folder, "race.csv");
        File.WriteAllText(csvPath, "Col\nv1\n");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenSource(csvPath);
            TableViewer viewer = window.ActiveTableViewer!;
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 } && viewer.View.Table.Cell(0, 0) == "v1", "initial parse");

            OpenDocument doc = window.ShownFile!;
            TableFile tableFile = viewer.File!;

            // Hold read #1 (for v2), then edit document to v3 WITHOUT calling Follow():
            // releasing #1 before the typing debounce expires must NOT overwrite v1 with stale v2,
            // and once the debounce settles v3 must land.
            TaskCompletionSource holdOld = new(TaskCreationOptions.RunContinuationsAsynchronously);
            tableFile.HoldNext(holdOld.Task);

            doc.Text.SetText("Col\nv2\n", SelectionSet.Single(0));
            tableFile.Follow();
            await Wait.UntilAsync(() => tableFile.IsReading, "first held parse to start");

            doc.Text.SetText("Col\nv3\n", SelectionSet.Single(0));
            holdOld.SetResult();
            await Wait.UntilAsync(() => viewer.View.Table?.Cell(0, 0) == "v3", "debounced v3 parse to land without stale v2");
            Assert.Equal("v3", viewer.View.Table?.Cell(0, 0));

            // Pending filter set right before switching to Text is preserved and applied upon returning to Table
            tableFile.SetFilter("nomatch");
            tableFile.ShowTable(false);
            Dispatcher.UIThread.RunJobs();
            tableFile.ShowTable(true);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 0 }, "pending filter to apply upon returning to Table");
            tableFile.SetFilterNow(string.Empty);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 }, "filter cleared");

            // Now start a held parse and delete/forget the open file BEFORE releasing it.
            TaskCompletionSource holdClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            tableFile.HoldNext(holdClosed.Task);
            doc.Text.SetText("Col\nv4\n", SelectionSet.Single(0));
            tableFile.Follow();
            await Wait.UntilAsync(() => tableFile.IsReading, "parse before forget to start");

            window.Forget(csvPath);
            Assert.True(tableFile.IsDisposed);
            Assert.False(viewer.Body.IsVisible);

            holdClosed.SetResult();
            await Wait.UntilAsync(() => !tableFile.IsReading, "cancelled parse to finish cleanly");
            Assert.Null(tableFile.Table);
            Assert.False(viewer.Body.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OversizedFileOpensEditableInTextSavesWholeFileAndExplicitEncodingSurvivesDiskReload()
    {
        string bigPath = Path.Combine(folder, "huge.csv");
        string originalBig = "A,B\n" + string.Join('\n', Enumerable.Range(1, 200).Select(i => $"row{i},val{i}")) + "\nTAIL_PAST_BOUND,999\n";
        File.WriteAllText(bigPath, originalBig);

        string cp1252Path = Path.Combine(folder, "win1252.csv");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding win1252 = Encoding.GetEncoding(1252);
        // 0x80 is Euro sign in Windows-1252 (not valid UTF-8, differs from Latin-1 control char)
        File.WriteAllBytes(cp1252Path, win1252.GetBytes("Item,Price\nTea,\u20AC5\n"));

        CsvBounds previous = TableFile.DefaultBounds;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // Temporarily lower MaxChars so bigPath exceeds the bound: opens in Text with its whole text editable
            TableFile.DefaultBounds = new CsvBounds(MaxChars: 128);
            window.OpenSource(bigPath);
            TableViewer viewer = window.ActiveTableViewer!;
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.ShowsTable);
            Assert.True(window.Editor.IsVisible);
            Assert.False(window.ShownFile!.IsReadOnly);
            Assert.Equal(originalBig, window.ShownFile.Text.Snapshot.ToString());
            Assert.Null(window.Actions.Registry.WhyNot(A.TableView, window.Actions.Registry.Context()));

            // Editing and saving writes every byte including what lies past MaxChars
            string editedBig = originalBig.Replace("row1,val1", "row1,edited", StringComparison.Ordinal) + "AFTER_EDIT,1000\n";
            window.ShownFile.Text.SetText(editedBig, SelectionSet.Single(0));
            Assert.True(window.Actions.TryExecute(A.Save));
            Assert.Equal(editedBig, File.ReadAllText(bigPath));

            // Switching to Table shows the bounded prefix with the partial notice; switching back keeps the edit
            Assert.True(window.Actions.TryExecute(A.TableView));
            await Wait.UntilAsync(() => viewer.ShowsTable && viewer.View.Table is { RowCount: > 0 } && viewer.Notice.IsVisible,
                "oversized CSV to show bounded table and notice on request");
            Assert.Equal("edited", viewer.View.Table!.Cell(0, 1));
            Assert.Contains("Showing only part of the file", viewer.Notice.Said, StringComparison.Ordinal);

            Assert.True(window.Actions.TryExecute(A.TableView));
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.ShowsTable);
            Assert.True(window.Editor.IsVisible);
            Assert.Equal(editedBig, window.ShownFile.Text.Snapshot.ToString());

            // Restore default bounds and verify explicitly chosen Windows-1252 encoding survives an external disk rewrite
            TableFile.DefaultBounds = previous;
            window.OpenSource(cp1252Path);
            await Wait.UntilAsync(() => viewer.View.Table is { RowCount: 1 }, "initial cp1252 CSV to load");
            OpenDocument cpDoc = window.ShownFile!;
            cpDoc.ReloadIn(FileEncoding.Of(win1252, false), SelectionSet.Single(0));
            await Wait.UntilAsync(() => viewer.View.Table?.Cell(0, 1) == "\u20AC5", "reloaded Windows-1252 Euro sign");

            File.WriteAllBytes(cp1252Path, win1252.GetBytes("Item,Price\nCoffee,\u20AC9\n"));
            await Wait.UntilAsync(() => viewer.View.Table?.Cell(0, 0) == "Coffee" && viewer.View.Table?.Cell(0, 1) == "\u20AC9",
                "external rewrite preserving explicitly chosen Windows-1252 encoding");
        }
        finally
        {
            TableFile.DefaultBounds = previous;
            window.Close();
        }
    }
}
