using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Regression tests for the five ported DB Deck safeguards: distinguishing same-named connections in UI and agent
/// calls, confirming whole-table UPDATE/DELETE statements, marking and confirming values that don't fit their columns,
/// preserving in-progress table cell edits on Submit/Save/Build/Run, and crash recovery of unsaved SQL consoles.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class DatabaseSafeguardsTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-dbsafe-"));
    private readonly string stateRoot = PathNames.Canonical(TestFolders.Create("wayfarer-dbsafe-state-"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SqlWholeTablesAndCommitsDetectWholeTableMutationsAccurately()
    {
        (DatabaseKind Kind, string Sql, string Tables)[] cases =
        [
            (DatabaseKind.Sqlite, "update Trees set Name = 'where'", "Trees"),
            (DatabaseKind.Sqlite, "UPDATE Trees SET Name = 'Oak' -- WHERE Id = 1", "Trees"),
            (DatabaseKind.Sqlite, "UPDATE Trees SET Name = 'Oak' WHERE Id = 1; DELETE FROM main.\"Old trees\"", "main.\"Old trees\""),
            (DatabaseKind.Sqlite, "UPDATE Trees SET Height = (SELECT max(h) FROM Seen WHERE Id = 1)", "Trees"),
            (DatabaseKind.Sqlite, "UPDATE OR IGNORE Trees SET Name = 'Oak'", "Trees"),
            (DatabaseKind.Sqlite, "INSERT INTO Trees VALUES (1) ON CONFLICT DO UPDATE SET Name = 'Oak'", ""),
            (DatabaseKind.Sqlite, "CREATE TRIGGER t AFTER UPDATE ON Trees BEGIN DELETE FROM Seen; END", ""),
            (DatabaseKind.Sqlite, "UPDATE Trees", ""),
            (DatabaseKind.Sqlite, "SELECT 'DELETE FROM Trees'", ""),
            (DatabaseKind.Postgres, "WITH gone AS (DELETE FROM trees RETURNING *) SELECT * FROM gone WHERE id = 1", "trees"),
            (DatabaseKind.Postgres, "WITH old AS (SELECT id FROM trees WHERE id < 3) UPDATE trees SET name = 'oak'", "trees"),
            (DatabaseKind.Postgres, "UPDATE ONLY public.trees SET name = s.name FROM seen s", "[public.trees]"),
            (DatabaseKind.Postgres, "EXPLAIN UPDATE trees SET name = 'oak'", ""),
            (DatabaseKind.Postgres, "EXPLAIN ANALYZE UPDATE trees SET name = 'oak'", "trees"),
            (DatabaseKind.Postgres, "SELECT * FROM trees FOR UPDATE", ""),
            (DatabaseKind.MySql, "DELETE FROM trees LIMIT 10", ""),
            (DatabaseKind.MySql, "UPDATE trees t JOIN seen s ON s.id = t.id SET t.name = s.name", ""),
            (DatabaseKind.MySql, "UPDATE `trees` SET name = 'oak' # WHERE id = 1", "`trees`"),
            (DatabaseKind.MySql, "INSERT INTO trees VALUES (1) ON DUPLICATE KEY UPDATE name = 'oak'", ""),
            (DatabaseKind.SqlServer, "UPDATE Trees SET Name = CASE WHEN Id = 1 THEN 'a' ELSE 'b' END WHERE Id < 3", ""),
            (DatabaseKind.SqlServer, "DELETE FROM dbo.Trees SELECT * FROM Seen WHERE Id = 1", "dbo.Trees"),
            (DatabaseKind.SqlServer, "DECLARE @n int SET @n = 1 UPDATE [Trees] SET Name = 'a' SET @n = 2", "[Trees]"),
            (DatabaseKind.SqlServer, "WITH d AS (SELECT * FROM Trees WHERE Id > 3) DELETE FROM d", ""),
            (DatabaseKind.SqlServer, "DELETE TOP (10) FROM Trees", ""),
            (DatabaseKind.SqlServer, "DELETE FROM @seen", ""),
            (DatabaseKind.SqlServer, "UPDATE STATISTICS Trees", ""),
            (DatabaseKind.SqlServer, "MERGE Trees t USING Seen s ON t.Id = s.Id WHEN MATCHED THEN UPDATE SET Name = s.Name WHEN NOT MATCHED BY SOURCE THEN DELETE;", ""),
            (DatabaseKind.MongoDb, "db.trees.deleteMany({})", ""),
        ];
        foreach ((DatabaseKind kind, string sql, string expected) in cases)
        {
            string actual = string.Join(", ", SqlWholeTables.Of(sql, kind).Select(w => w.Alone ? w.Named : $"[{w.Named}]"));
            Assert.True(actual == expected, $"{kind}: {sql} => expected '{expected}', got '{actual}'");
        }

        Assert.True(SqlText.Commits("COMMIT", DatabaseKind.Postgres));
        Assert.False(SqlText.Commits("CREATE TABLE seen (id int)", DatabaseKind.Postgres));
        Assert.True(SqlText.Commits("CREATE TABLE seen (id int)", DatabaseKind.MySql));
        Assert.True(SqlText.Commits("DELETE FROM Trees COMMIT", DatabaseKind.SqlServer));
        Assert.False(SqlText.Commits("DELETE FROM Trees -- COMMIT", DatabaseKind.SqlServer));
    }

    [Fact]
    public void ColumnFitValidatesEachEnginesKnownTypesAndLeavesUnknownTypesToServer()
    {
        (DatabaseKind Kind, string Type, string[] Fit, string[] Unfit)[] cases =
        [
            (DatabaseKind.Sqlite, "REAL", ["2", " -2.5e3 ", ".5"], ["tall", "", "1,5", "NaN", "0x10", "true"]),
            (DatabaseKind.Sqlite, "INTEGER", ["2", "2.5"], ["two"]),
            (DatabaseKind.Sqlite, "DECIMAL(10,2)", ["2"], ["two"]),
            (DatabaseKind.Sqlite, "BOOLEAN", ["Y", "false", "1"], ["maybe"]),
            (DatabaseKind.Sqlite, "DATE", ["soon", ""], []),
            (DatabaseKind.Sqlite, "STRING", ["tall"], []),
            (DatabaseKind.Sqlite, "", ["tall"], []),
            (DatabaseKind.Postgres, "integer", ["2", "1_000", "0x1F"], ["2.5", "two", ""]),
            (DatabaseKind.Postgres, "numeric(10,2)", ["2.5", "NaN", "-inf"], ["two"]),
            (DatabaseKind.Postgres, "timestamp(3) with time zone", ["now", "8 January 1999", "infinity"], ["soon", ""]),
            (DatabaseKind.Postgres, "uuid", ["{a0eebc999c0b4ef8bb6d6bb9bd380a11}", "a0ee-bc99-9c0b-4ef8-bb6d-6bb9-bd38-0a11"], ["a0eebc99"]),
            (DatabaseKind.Postgres, "integer[]", ["{1,2}", "two"], []),
            (DatabaseKind.Postgres, "positive_int", ["two"], []),
            (DatabaseKind.MySql, "int unsigned", ["2", "2.0", "1e3"], ["2.5", "two"]),
            (DatabaseKind.MySql, "tinyint(1)", ["true", "0", "5"], ["maybe"]),
            (DatabaseKind.MySql, "year", ["two"], []),
            (DatabaseKind.SqlServer, "bit", ["true", "0"], ["maybe"]),
            (DatabaseKind.SqlServer, "datetime2(7)", ["2024-05-01", "1 May 2024"], ["soon", ""]),
            (DatabaseKind.SqlServer, "money", ["$5", "five"], []),
            (DatabaseKind.DuckDb, "DECIMAL(18,3)", ["2.5"], ["two"]),
            (DatabaseKind.DuckDb, "UINTEGER", ["2"], ["2.5"]),
            (DatabaseKind.DuckDb, "DOUBLE[]", ["[1, 2]"], []),
            (DatabaseKind.MongoDb, "int", ["two"], []),
        ];
        foreach ((DatabaseKind kind, string type, string[] fit, string[] unfit) in cases)
        {
            ColumnFit checker = new(kind, "c", type);
            Assert.True(checker.Fits(null), $"{kind} {type}: NULL must fit");
            Assert.DoesNotContain(fit, text => !checker.Fits(text));
            Assert.DoesNotContain(unfit, text => checker.Fits(text));
        }
        Assert.False(new ColumnFit(DatabaseKind.Postgres, "data", "bytea", inFile: true).Fits("not Base64!"));
        Assert.True(new ColumnFit(DatabaseKind.Postgres, "data", "bytea", inFile: true).Fits("0x48656c6c6f"));
    }

    [Fact]
    public void ConnectionNamesToldApartAndByDistinguishDuplicatesAndServerInstances()
    {
        DatabaseSource north = new("Stock", DatabaseKind.Sqlite, Path.Combine(root, "north"))
        {
            FoundWhere = "found in application.yml",
            Place = "north",
            ConnectionString = $"Data Source={Path.Combine(root, "north", "stock.db")}",
        };
        DatabaseSource south = new("Stock", DatabaseKind.Sqlite, Path.Combine(root, "south"))
        {
            FoundWhere = "found in application.yml",
            Place = "south",
            ConnectionString = $"Data Source={Path.Combine(root, "south", "stock.db")}",
        };
        DatabaseSource upper = new("LEDGER", DatabaseKind.Sqlite, root) { ConnectionString = $"Data Source={Path.Combine(root, "a.db")}" };
        DatabaseSource lower = new("Ledger", DatabaseKind.Sqlite, root) { ConnectionString = $"Data Source={Path.Combine(root, "b.db")}" };

        IReadOnlyList<DatabaseSource> told = ConnectionNames.ToldApart([north, south, upper, lower]);
        Assert.Equal(4, told.Select(s => s.Named).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("north", told[0].Named, StringComparison.Ordinal);
        Assert.Contains("south", told[1].Named, StringComparison.Ordinal);

        // Ambiguous lookup returns all matches; exact case or full Named resolves uniquely.
        Assert.Equal(2, ConnectionNames.By(told, "Stock").Count);
        Assert.Equal([told[0]], ConnectionNames.By(told, told[0].Named));
        Assert.Equal([told[2]], ConnectionNames.By(told, "LEDGER"));
        Assert.Equal([told[3]], ConnectionNames.By(told, "Ledger"));
        Assert.Equal(2, ConnectionNames.By(told, "ledger").Count);

        // A tunnel leading localhost elsewhere is LedAway and does not match an untunneled localhost connection.
        DatabaseSource tunneled = new("Live", DatabaseKind.Postgres, root)
        {
            ConnectionString = "Host=localhost;Database=orders;Username=app",
            Tunnel = new SshTunnel("live.example.com", 22, "app"),
        };
        DatabaseSource local = tunneled with { Id = Guid.NewGuid(), Tunnel = null };
        Assert.True(tunneled.LedAway);
        Assert.False(local.LedAway);
        Assert.False(tunneled.Opens(local));

        // Named SQL Server instances on one host are distinct servers.
        DatabaseEngine sqlServer = DatabaseKind.SqlServer.Engine;
        Assert.True(sqlServer.IsAt(@"Data Source=localhost\NEW;Initial Catalog=shop", @"localhost\NEW"));
        Assert.False(sqlServer.IsAt(@"Data Source=localhost\OLD;Initial Catalog=shop", @"localhost\NEW"));
    }

    [Fact]
    public async Task DatabaseStateIsConsoleAndConsoleRecoveryEnforceCanonicalPathsAndLifecycle()
    {
        string kept = ProjectState.FolderOf(stateRoot, root);
        string validConsole = Path.Combine(kept, DatabaseState.ConsolesFolder, "Shop.sql");
        Assert.True(DatabaseState.IsConsole(validConsole, root, kept));
        Assert.False(DatabaseState.IsConsole(Path.Combine(kept + "-other", DatabaseState.ConsolesFolder, "Shop.sql"), root, kept));
        Assert.False(DatabaseState.IsConsole(Path.Combine(root, DatabaseState.ConsolesFolder, "Shop.sql"), root, kept));
        Assert.False(DatabaseState.IsConsole(Path.Combine(kept, "database.json"), root, kept));

        Directory.CreateDirectory(Path.GetDirectoryName(validConsole)!);
        File.WriteAllText(validConsole, "SELECT 1;\n");

        DateTimeOffset now = new(2026, 12, 29, 10, 30, 0, TimeSpan.Zero);
        ConsoleRecovery writer = new(root, kept, processTag: "999999-12345", clock: () => now, processStarted: _ => null);
        Assert.True(writer.Keep(validConsole, "SELECT 2;\n", "SELECT 1;\n"));
        // Nothing written inside the workspace folder.
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));

        // While the owning process is reported alive, another process does not treat the draft as orphaned.
        ConsoleRecovery aliveReader = new(root, kept, processTag: "888888-67890", clock: () => now, processStarted: pid => pid == 999999 ? 12345 : null);
        Assert.Empty(aliveReader.ReadOrphaned(Cancel));

        // Once the owning process has exited, the draft is offered.
        ConsoleRecovery deadReader = new(root, kept, processTag: "888888-67890", clock: () => now, processStarted: _ => null);
        UnsavedConsole recovered = Assert.Single(deadReader.ReadOrphaned(Cancel));
        Assert.Equal("SELECT 2;\n", recovered.Text);
        Assert.True(recovered.AsTyped);

        // If the console file on disk now holds the recovered text, ReadOrphaned prunes the draft automatically.
        File.WriteAllText(validConsole, "SELECT 2;\n");
        Assert.Empty(deadReader.ReadOrphaned(Cancel));

        // Corrupted JSON drafts (e.g. "{}" with null fields) are pruned without aborting recovery of valid sibling drafts.
        File.WriteAllText(validConsole, "SELECT 1;\n");
        Assert.True(writer.Keep(validConsole, "SELECT 3;\n", "SELECT 1;\n"));
        string corruptFile = Path.Combine(kept, ConsoleRecovery.DraftsFolder, "corrupt.json");
        File.WriteAllText(corruptFile, "{}");
        UnsavedConsole valid = Assert.Single(deadReader.ReadOrphaned(Cancel));
        Assert.Equal("SELECT 3;\n", valid.Text);
        Assert.False(File.Exists(corruptFile));

        // Serialized KeepAsync / ForgetAsync queue: superseded writes never resurrect forgotten drafts or overwrite newer text.
        ConsoleRecovery ordered = new(root, kept, processTag: "777777-111", clock: () => now, processStarted: _ => null);
        Task<bool> first = ordered.KeepAsync(validConsole, "SELECT 'old';\n", "SELECT 1;\n");
        Task forget = ordered.ForgetAsync(validConsole);
        await Task.WhenAll(first, forget);
        Assert.DoesNotContain(new ConsoleRecovery(root, kept, processTag: "888888-67890", clock: () => now, processStarted: _ => null)
            .ReadOrphaned(Cancel), u => u.Text.Contains("old", StringComparison.Ordinal));

        Task<bool> secondKeep = ordered.KeepAsync(validConsole, "SELECT 'newer';\n", "SELECT 1;\n");
        Task<bool> thirdKeep = ordered.KeepAsync(validConsole, "SELECT 'newest';\n", "SELECT 1;\n");
        await Task.WhenAll(secondKeep, thirdKeep);
        ConsoleRecovery checkOrdered = new(root, kept, processTag: "888888-67890", clock: () => now, processStarted: _ => null);
        Assert.Contains(checkOrdered.ReadOrphaned(Cancel), u => u.Text == "SELECT 'newest';\n");
        Task pending = ordered.ForgetAsync(validConsole);
        Assert.True(ordered.Keep(validConsole, "SELECT 'shutdown';", "SELECT 1;"));
        await pending;
        Assert.Contains(checkOrdered.ReadOrphaned(Cancel), u => u.Text == "SELECT 'shutdown';");
        ordered.ForgetAll();
        await ordered.DrainAsync();
        Assert.DoesNotContain(checkOrdered.ReadOrphaned(Cancel), u => u.Text == "SELECT 'shutdown';");
    }

    [AvaloniaFact]
    public async Task SameNamedConnectionsAreDistinguishedAcrossUiMarksAgentAndHeldTransactions()
    {
        foreach (string side in (string[])["north", "south"])
        {
            string res = Path.Combine(root, side, "app", "src", "main", "resources");
            Directory.CreateDirectory(res);
            File.WriteAllText(Path.Combine(res, "application.yml"), $"spring:\n  datasource:\n    url: jdbc:sqlite:stock.db\n");
            foreach (string db in (string[])["stock", "anew"])
            {
                ExecSqlite(Path.Combine(root, side, "app", $"{db}.db"), $"CREATE TABLE items (name TEXT); INSERT INTO items VALUES ('{side} {db}');");
            }
        }

        EditorWindow window = await OpenWindowAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Database);
            await Wait.UntilAsync(() => window.Database is { Discovered: true, Busy: false } && window.Database.Sources.Count(s => s.Name == "datasource") == 2,
                "both same-named datasource connections", () => window.Database.Said);

            DatabaseSource north = window.Database.Sources.Single(s => s.Found?.Contains("north", StringComparison.Ordinal) == true && s.Name == "datasource");
            DatabaseSource south = window.Database.Sources.Single(s => s.Found?.Contains("south", StringComparison.Ordinal) == true && s.Name == "datasource");
            Assert.NotEqual(north.Named, south.Named);
            Assert.Contains("north", north.Named, StringComparison.Ordinal);
            Assert.Contains("south", south.Named, StringComparison.Ordinal);

            // Marks stay isolated per subfolder connection across refreshes.
            window.Database.SetMark(south, DatabaseMark.Production);
            await window.Database.RefreshAsync();
            DatabaseSource northAfter = window.Database.Find(north.Id)!;
            DatabaseSource southAfter = window.Database.Find(south.Id)!;
            Assert.Equal(DatabaseMark.None, northAfter.Mark);
            Assert.Equal(DatabaseMark.Production, southAfter.Mark);
            window.Database.SetMark(southAfter, DatabaseMark.None);

            // Explorer search matches the disambiguated name (not just the bare title "datasource").
            TextBox search = window.DatabaseExplorer.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "DatabaseSearch");
            search.Text = "found in south";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([south.Id], window.DatabaseExplorer.Rows.Select(r => r.Source.Id).Distinct());
            search.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();

            // Open both connections as the person so the MCP agent is permitted to query them.
            foreach (DatabaseSource src in (DatabaseSource[])[northAfter, southAfter])
            {
                DatabaseNode node = window.DatabaseExplorer.Rows.Single(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == src.Id);
                await window.DatabaseExplorer.ToggleAsync(node);
            }

            // MCP agent refuses ambiguous bare name and lists both disambiguated names; full Named queries the right DB.
            WayfarerTools tools = new(window);
            ModelContextProtocol.McpException ambiguous = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
                tools.Database(connection: "datasource", sql: "SELECT name FROM items", cancel: Cancel));
            Assert.Contains(northAfter.Named, ambiguous.Message, StringComparison.Ordinal);
            Assert.Contains(southAfter.Named, ambiguous.Message, StringComparison.Ordinal);

            string northJson = JsonSerializer.Serialize(await tools.Database(connection: northAfter.Named, sql: "SELECT name FROM items", cancel: Cancel));
            string southJson = JsonSerializer.Serialize(await tools.Database(connection: southAfter.Named, sql: "SELECT name FROM items", cancel: Cancel));
            Assert.Contains("north stock", northJson, StringComparison.Ordinal);
            Assert.Contains("south stock", southJson, StringComparison.Ordinal);

            // Open console for south, start a manual transaction, modify application.yml to anew.db -> connection is held back until rollback.
            DatabaseNode southNode = window.DatabaseExplorer.Rows.Single(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == south.Id);
            window.DatabaseExplorer.Choose(southNode);
            Assert.True(window.RunFromMenu(AppActions.DatabaseConsole));
            await Wait.UntilAsync(() => window.EditorTabs.Active is { HoldsText: true } f && window.Database.ConsoleOf(f.Path)?.Connection == south.Id,
                "south console");
            SqlConsole console = window.Database.ConsoleOf(window.EditorTabs.Active!.Path)!;
            Assert.Null(window.Database.SetManual(console, true));
            TypeInEditor(window, "SELECT name FROM items;");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => !console.Running && console.InTransaction, "open manual transaction", () => console.Said);
            Assert.Equal("south stock", console.Results[0].Sets[0].Cell(0, 0));

            File.WriteAllText(Path.Combine(root, "south", "app", "src", "main", "resources", "application.yml"),
                "spring:\n  datasource:\n    url: jdbc:sqlite:anew.db\n");
            await window.Database.RefreshAsync();
            Assert.Equal("stock.db", window.Database.Find(south.Id)!.Database);

            Assert.True(await window.Database.EndTransactionAsync(console, commit: false));
            await Wait.UntilAsync(() => window.Database.Find(south.Id)?.Database == "anew.db", "held-back change applied after rollback");
            Assert.Null(window.Database.SetManual(console, false));
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task WholeTableUpdateAndDeletePromptWithRowCountAndRespectConsoleDontAskAgain()
    {
        string dbPath = SetupSingleSpringSqlite("""
            CREATE TABLE Bulk (Id INTEGER PRIMARY KEY, Note TEXT);
            INSERT INTO Bulk VALUES (1, 'a'), (2, 'b'), (3, 'c');
            """);

        EditorWindow window = await OpenWindowAsync();
        try
        {
            DatabaseNode conn = await OpenSingleConnectionAsync(window);
            SqlConsole console = await OpenConsoleAsync(window, conn);

            // Quiet Info marker appears even via SqlAssist with null catalog.
            SqlAssist assist = new(App.Shell.Languages.Language.Sql, _ => (DatabaseKind.Sqlite, Task.FromResult<SqlCatalog?>(null)));
            IReadOnlyList<Marker> marks = await assist.MarksAsync(console.Path, TextSnapshot.From("UPDATE Bulk SET Note = 'x where'"), Cancel);
            Marker info = Assert.Single(marks);
            Assert.Equal(MarkerKind.Info, info.Kind);
            Assert.Contains("every row of Bulk", info.Message, StringComparison.Ordinal);

            // Auto-commit UPDATE without WHERE opens ConfirmDialog with exact row count; Enter cancels.
            TypeInEditor(window, "UPDATE Bulk SET Note = 'x where'");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            ConfirmDialog asked = await WaitForDialogAsync<ConfirmDialog>(window);
            Assert.Equal("Change Every Row", asked.Title);
            Assert.Contains("all 3 rows of Bulk", asked.Text, StringComparison.Ordinal);
            asked.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            await Wait.UntilAsync(() => !asked.IsVisible && console.Said == "Not run.", "whole-table UPDATE cancelled");
            Assert.Equal("a", ScalarSqlite(dbPath, "SELECT Note FROM Bulk WHERE Id = 1"));

            // In manual commit, Roll Back takes it back so no prompt is shown, and output mentions Roll Back until rolled back.
            Assert.Null(window.Database.SetManual(console, true));
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => !console.Running && console.InTransaction, "manual commit update ran", () => console.Said);
            SelectableWords output = window.GetVisualDescendants().OfType<SelectableWords>().Single(t => t.Name == "ConsoleOutput");
            Assert.Contains("Roll Back takes it back", output.Text!, StringComparison.Ordinal);
            Assert.True(await window.Database.EndTransactionAsync(console, commit: false));
            await Wait.UntilAsync(() => !console.InTransaction, "rolled back");
            Assert.DoesNotContain("Roll Back takes it back", output.Text!, StringComparison.Ordinal);

            // Back to auto-commit: tick "Don't ask again in this console" and click Run -> subsequent DELETE runs unasked.
            Assert.Null(window.Database.SetManual(console, false));
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            asked = await WaitForDialogAsync<ConfirmDialog>(window);
            asked.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            ClickButton(asked, "Run");
            await Wait.UntilAsync(() => !console.Running && console.Results is [{ Error: null, Affected: 3 }], "UPDATE executed", () => console.Said);

            TypeInEditor(window, "DELETE FROM Bulk");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => !console.Running && console.Results is [{ Error: null, Affected: 3 }], "DELETE ran unasked after Don't ask again", () => console.Said);
            Assert.Equal(0L, ScalarSqlite(dbPath, "SELECT COUNT(*) FROM Bulk"));
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task UnfitCellValuesAreMarkedConfirmedOnSqliteAndInProgressEditsSurviveSubmitAndSave()
    {
        string dbPath = SetupSingleSpringSqlite("""
            CREATE TABLE Orchards (Id INTEGER PRIMARY KEY, Name TEXT, Acres REAL);
            INSERT INTO Orchards VALUES (1, 'North', 2.5), (2, 'South', 4.0);
            """);

        EditorWindow window = await OpenWindowAsync();
        try
        {
            DatabaseNode conn = await OpenSingleConnectionAsync(window);
            DatabaseTableTab tab = await OpenTableAsync(window, "Orchards");
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.Name == "DatabaseTabResults" && g.IsEffectivelyVisible);

            // SelectAll + typing / Delete refuses cleanly instead of editing an offscreen cell.
            grid.Focus();
            Assert.True(grid.Execute(Passenger.Editor.EditorActions.SelectAll));
            Assert.False(grid.BeginWriting("1"));
            Assert.Equal(Refusals.OneCellToWrite, window.StatusText);
            Assert.True(grid.Execute(Passenger.Editor.EditorActions.Delete));
            Assert.True(tab.Edits.IsEmpty);
            Assert.Equal(Refusals.DeleteClearsOneCell(tab.Shown!.DeleteTitle(2)!), window.StatusText);

            // Writing an unfit value marks WhyUnfit and reports it in the status bar.
            grid.Choose((1, 2), (1, 2));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "tall";
            grid.Focus();
            await Wait.UntilAsync(() => !tab.Edits.IsEmpty, "unfit edit recorded");
            string expectedWhy = new ColumnFit(DatabaseKind.Sqlite, "Acres", "REAL").WhyNot("tall")!;
            Assert.Equal(expectedWhy, tab.Shown!.WhyUnfit(1, 2));
            Assert.Equal(Refusals.UnfitAt(2, expectedWhy), window.StatusText);

            // Submit on SQLite prompts ("Values That Don't Fit"); Enter cancels and leaves column real.
            grid.Choose((0, 1), (0, 1));
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            ConfirmDialog unfitPrompt = await WaitForDialogAsync<ConfirmDialog>(window);
            Assert.Equal("Values That Don't Fit", unfitPrompt.Title);
            unfitPrompt.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            await Wait.UntilAsync(() => !unfitPrompt.IsVisible, "unfit prompt cancelled");
            Assert.Equal((1, 2), grid.Caret);
            Assert.Equal("real", ScalarSqlite(dbPath, "SELECT typeof(Acres) FROM Orchards WHERE Id = 2"));

            // Clicking Submit Anyway writes it as text on SQLite.
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            unfitPrompt = await WaitForDialogAsync<ConfirmDialog>(window);
            ClickButton(unfitPrompt, "Submit Anyway");
            await Wait.UntilAsync(() => !tab.Reading && tab.Edits.IsEmpty, "unfit value submitted anyway", () => tab.Said);
            Assert.Equal("text", ScalarSqlite(dbPath, "SELECT typeof(Acres) FROM Orchards WHERE Id = 2"));

            // In-progress cell edit: Ctrl+Enter / Cmd+Enter submits directly from within the cell box!
            grid.Choose((1, 2), (1, 2));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "6.5";
            PressAction(window, AppActions.DatabaseSubmit);
            Assert.Null(grid.Writing);
            await Wait.UntilAsync(() => !tab.Reading && tab.Edits.IsEmpty, "in-progress cell submitted via shortcut", () => tab.Said);
            Assert.Equal("6.5", ScalarSqlite(dbPath, "SELECT CAST(Acres AS TEXT) FROM Orchards WHERE Id = 2"));

            // In-progress cell edit is committed on human SaveAll, but never interrupted by an agent call.
            grid.Choose((1, 1), (1, 1));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "East";
            Assert.Null(tab.WhyNotSubmit);
            Assert.Null(tab.WhyNotRevert);
            await RunAsAgentAsync(() =>
            {
                window.TakeTyped();
                Assert.NotNull(grid.Writing);
            });
            Assert.True(window.RunFromMenu(AppActions.SaveAll));
            Assert.Null(grid.Writing);
            Assert.False(tab.Edits.IsEmpty);
            Assert.Equal("East", tab.Shown!.Cell(1, 1));

            // Non-focusable toolbar Submit Changes commits a second active CellBox edit along with existing pending edits.
            grid.Choose((0, 1), (0, 1));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "NorthUpdated";
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            Assert.Null(grid.Writing);
            await Wait.UntilAsync(() => !tab.Reading && tab.Edits.IsEmpty, "toolbar submit committed active cell", () => tab.Said);
            Assert.Equal("NorthUpdated", ScalarSqlite(dbPath, "SELECT Name FROM Orchards WHERE Id = 1"));
            Assert.Equal("East", ScalarSqlite(dbPath, "SELECT Name FROM Orchards WHERE Id = 2"));

            // Replacing CellGrid.Table closes any active edit box rather than leaving it orphaned.
            grid.Choose((0, 1), (0, 1));
            Assert.True(grid.BeginWriting());
            Assert.NotNull(grid.Writing);
            grid.Table = new TextRows(["A"], [["x"]]);
            Assert.Null(grid.Writing);
            grid.Table = tab.Shown;

            // Changing connection mark to ReadOnly while "Values That Don't Fit" dialog stands refuses Submit with ConnectionMoved.
            grid.Choose((1, 2), (1, 2));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "not-a-number";
            grid.Focus();
            await Wait.UntilAsync(() => !tab.Edits.IsEmpty, "unfit edit waiting");
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            unfitPrompt = await WaitForDialogAsync<ConfirmDialog>(window);
            window.Database.SetMark(window.Database.Find(tab.Connection)!, DatabaseMark.ReadOnly);
            ClickButton(unfitPrompt, "Submit Anyway");
            await Wait.UntilAsync(() => !unfitPrompt.IsVisible && tab.Said.Contains("changed since this was asked", StringComparison.Ordinal),
                "stale submit refused after ReadOnly mark change", () => tab.Said);
            Assert.Equal("6.5", ScalarSqlite(dbPath, "SELECT CAST(Acres AS TEXT) FROM Orchards WHERE Id = 2"));
            window.Database.SetMark(window.Database.Find(tab.Connection)!, DatabaseMark.None);

            // Changing a connection's tunnel invalidates DatabaseTableTab.Valid (Exported returns null).
            DatabaseSource liveConn = window.Database.Find(tab.Connection)!;
            window.Database.Replace(liveConn, liveConn with { Tunnel = new SshTunnel("bastion.example.com", 22, "app") });
            Assert.Null(tab.Exported());
            window.Database.Replace(window.Database.Find(tab.Connection)!, window.Database.Find(tab.Connection)! with { Tunnel = null });
            tab.Discard();

            // RowImport.CheckAsync + RunAsync with UnfitRow.LeftOut and UnfitRow.Written.
            string csvPath = Path.Combine(root, "orchards.csv");
            File.WriteAllText(csvPath, "Id,Name,Acres\n10,West,3.5\n11,East,lots\n12,Far,\n");
            ImportFile csv = new(csvPath, Json: false, Separator: ',', Header: true);
            ImportColumn[] cols = [new("Id", "Id", "INTEGER"), new("Name", "Name", "TEXT"), new("Acres", "Acres", "REAL")];
            UnfitRows checkedRows = await RowImport.CheckAsync(DatabaseKind.Sqlite, csv, cols, 5, Cancel);
            Assert.Equal(1, checkedRows.Count);
            Assert.Equal(2, Assert.Single(checkedRows.First).Row);

            ImportedRows leftOut = await RowImport.RunAsync(conn.Source, new ImportChoice(csv, new DatabaseTable(string.Empty, "Orchards"), Made: false, cols) { Unfit = UnfitRow.LeftOut }, _ => { }, Cancel);
            Assert.Equal(new ImportedRows(2, 1), leftOut);
            Assert.Equal("10,12", ScalarSqlite(dbPath, "SELECT group_concat(Id) FROM (SELECT Id FROM Orchards WHERE Id > 9 ORDER BY Id)"));
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task UnsavedConsoleSqlIsRecoveredAcrossCrashAndClearedAfterSave()
    {
        SetupSingleSpringSqlite("CREATE TABLE notes (id INTEGER PRIMARY KEY);");
        DateTimeOffset stamp = new(2026, 12, 29, 14, 15, 0, TimeSpan.Zero);

        string? consolePath = null;
        EditorWindow first = await OpenWindowAsync(
            recoveryFactory: (f, k) => new ConsoleRecovery(f, k, processTag: "111111-100", clock: () => stamp, processStarted: _ => null));
        try
        {
            DatabaseNode conn = await OpenSingleConnectionAsync(first);
            SqlConsole console = await OpenConsoleAsync(first, conn);
            consolePath = console.Path;
            File.WriteAllText(consolePath, "SELECT 1;\n");
            first.EditorTabs.Active!.Reload(overUnsaved: true);
            File.SetAttributes(consolePath, FileAttributes.ReadOnly);

            TypeInEditor(first, "SELECT 'recovered';\n");
            await first.FlushConsoleRecoveryAsync();

            // Console file on disk stayed untouched, and no workspace file received the unsaved draft.
            Assert.Equal("SELECT 1;\n", File.ReadAllText(consolePath));
            Assert.DoesNotContain(Directory.GetFiles(root, "*", SearchOption.AllDirectories),
                f => !f.EndsWith(".db", StringComparison.OrdinalIgnoreCase) && File.ReadAllText(f).Contains("recovered", StringComparison.Ordinal));
        }
        finally
        {
            // Simulate a crash/kill where the file stays dirty until close without forgetting its recovery file.
            first.EditorTabs.Active?.Document.MarkSaved();
            await CloseWindowAsync(first);
            // Re-write the crashed draft as if the process died before CloseTab ran, and restore write permission for recovery.
            if (File.Exists(consolePath!))
            {
                File.SetAttributes(consolePath!, FileAttributes.Normal);
            }
            string kept = ProjectState.FolderOf(stateRoot, root);
            new ConsoleRecovery(root, kept, processTag: "111111-100", clock: () => stamp, processStarted: _ => null)
                .Keep(consolePath!, "SELECT 'recovered';\n", "SELECT 1;\n");
        }

        EditorWindow second = await OpenWindowAsync(
            recoveryFactory: (f, k) => new ConsoleRecovery(f, k, processTag: "222222-200", clock: () => stamp, processStarted: _ => null));
        try
        {
            // With no tab open yet, UnsavedConsoleBanner names the console by file name alone (never "consoles").
            await Wait.UntilAsync(() => second.UnsavedConsoleSaid is not null, "window recovery banner");
            Assert.Contains(Path.GetFileName(consolePath!), second.UnsavedConsoleSaid!, StringComparison.Ordinal);
            Assert.DoesNotContain("consoles", second.UnsavedConsoleSaid!, StringComparison.Ordinal);

            // Opening the console shows the per-editor RecoveryBanner; Put It Back restores the text as modified.
            second.OpenSource(consolePath!);
            await Wait.UntilAsync(() => second.Splits.Active.RecoveryBanner.Said is not null, "editor recovery banner");
            Assert.Null(second.UnsavedConsoleSaid);
            Button putBack = second.Splits.Active.RecoveryBanner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PutUnsavedBackLink");
            putBack.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            await Wait.UntilAsync(() => second.Splits.Active.RecoveryBanner.Said is null, "banner dismissed after Put It Back");
            Assert.Equal("SELECT 'recovered';\n", second.Editor.Document.Snapshot.ToString());
            Assert.True(second.EditorTabs.Active!.IsModified);

            // Saving persists the recovered SQL and clears recovery.
            Assert.True(second.RunFromMenu(AppActions.SaveAll));
            await Wait.UntilAsync(() => !second.EditorTabs.Active!.IsModified, "console saved");
            Assert.Equal("SELECT 'recovered';\n", File.ReadAllText(consolePath!));
        }
        finally
        {
            if (File.Exists(consolePath!))
            {
                File.SetAttributes(consolePath!, FileAttributes.Normal);
            }
            await CloseWindowAsync(second);
        }

        // Next start sees no leftover recovery banner.
        EditorWindow third = await OpenWindowAsync(
            recoveryFactory: (f, k) => new ConsoleRecovery(f, k, processTag: "333333-300", clock: () => stamp, processStarted: _ => null));
        try
        {
            await Wait.UntilAsync(() => third.Database is not null, "third window open");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(third.RecoveredConsoles);
            Assert.Null(third.UnsavedConsoleSaid);

            // Reopening a closed console tab still tracks edits, and clean close with Don't Save removes this process's draft.
            third.OpenSource(consolePath!);
            Assert.True(third.CloseTab(third.EditorTabs.Active!));
            Assert.True(third.RunFromMenu(AppActions.ReopenClosedTab));
            await Wait.UntilAsync(() => third.EditorTabs.Active is { } reopened && PathNames.Same(reopened.Path, consolePath!), "reopened console tab");
            TypeInEditor(third, "SELECT 'discarded-on-dont-save';\n");
            await third.FlushConsoleRecoveryAsync();
            third.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.DontSave);
        }
        finally
        {
            await CloseWindowAsync(third);
        }

        // Clean Don't Save exit left zero recovery drafts for the next start.
        EditorWindow fourth = await OpenWindowAsync(
            recoveryFactory: (f, k) => new ConsoleRecovery(f, k, processTag: "444444-400", clock: () => stamp, processStarted: _ => null));
        try
        {
            await Wait.UntilAsync(() => fourth.Database is not null, "fourth window open");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(fourth.RecoveredConsoles);
            Assert.Null(fourth.UnsavedConsoleSaid);
        }
        finally
        {
            await CloseWindowAsync(fourth);
        }

        // If the console file changed on disk since the draft was captured (!AsTyped), Put It Back is hidden.
        string keptFinal = ProjectState.FolderOf(stateRoot, root);
        new ConsoleRecovery(root, keptFinal, processTag: "555555-500", clock: () => stamp, processStarted: _ => null)
            .Keep(consolePath!, "SELECT 'draft';\n", "SELECT 'old-disk';\n");
        EditorWindow fifth = await OpenWindowAsync(
            recoveryFactory: (f, k) => new ConsoleRecovery(f, k, processTag: "666666-600", clock: () => stamp, processStarted: _ => null));
        try
        {
            await Wait.UntilAsync(() => fifth.RecoveredConsoles.Count == 1, "changed-on-disk draft loaded");
            Assert.False(fifth.RecoveredConsoles[0].AsTyped);
            fifth.OpenSource(consolePath!);
            await Wait.UntilAsync(() => fifth.Splits.Active.RecoveryBanner.Said is not null, "changed-on-disk banner");
            Assert.Contains("changed on disk", fifth.Splits.Active.RecoveryBanner.Said!, StringComparison.Ordinal);
            Button putBack = fifth.Splits.Active.RecoveryBanner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PutUnsavedBackLink");
            Assert.False(putBack.IsVisible);
        }
        finally
        {
            await CloseWindowAsync(fifth);
        }
    }

    [AvaloniaFact]
    public async Task ConsoleRunRefusesIfConnectionOrManualModeChangesDuringConfirmation()
    {
        string dbPath = SetupSingleSpringSqlite("""
            CREATE TABLE Guard (Id INTEGER PRIMARY KEY, Val TEXT);
            INSERT INTO Guard VALUES (1, 'keep'), (2, 'keep');
            """);
        string secondDb = Path.Combine(root, "other.db");
        ExecSqlite(secondDb, "CREATE TABLE Guard (Id INTEGER PRIMARY KEY, Val TEXT); INSERT INTO Guard VALUES (1, 'other');");

        EditorWindow window = await OpenWindowAsync();
        try
        {
            DatabaseNode conn = await OpenSingleConnectionAsync(window);
            DatabaseSource other = new("Other", DatabaseKind.Sqlite, root) { ConnectionString = $"Data Source={secondDb}" };
            window.Database.Add(other);
            DatabaseSource otherAdded = window.Database.Find(other.Id)!;
            SqlConsole console = await OpenConsoleAsync(window, conn);

            // Rebinding console while "Change Every Row" dialog stands refuses run AND does not poison ReachesEveryRow on the new connection.
            TypeInEditor(window, "UPDATE Guard SET Val = 'wiped'");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            ConfirmDialog asked = await WaitForDialogAsync<ConfirmDialog>(window);
            asked.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            Assert.NotNull(window.Database.Bind(console.Path, otherAdded));
            ClickButton(asked, "Run");
            await Wait.UntilAsync(() => !asked.IsVisible && console.Said.Contains("changed since this was asked", StringComparison.Ordinal),
                "rebound console refused", () => console.Said);
            Assert.False(console.ReachesEveryRow);
            Assert.Equal("keep", ScalarSqlite(dbPath, "SELECT Val FROM Guard WHERE Id = 1"));
            Assert.Equal("other", ScalarSqlite(secondDb, "SELECT Val FROM Guard WHERE Id = 1"));

            // Flipping Manual from true to false while parameter dialog stands refuses mutating run instead of running irreversibly in auto-commit.
            Assert.NotNull(window.Database.Bind(console.Path, window.Database.Find(conn.Source.Id)!));
            Assert.Null(window.Database.SetManual(console, true));
            TypeInEditor(window, "UPDATE Guard SET Val = :v");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            ConfirmDialog paramDialog = await WaitForDialogAsync<ConfirmDialog>(window);
            paramDialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SqlParameter0").Text = "'mutated'";
            Assert.Null(window.Database.SetManual(console, false));
            ClickButton(paramDialog, "Run");
            await Wait.UntilAsync(() => !paramDialog.IsVisible && console.Said.Contains("changed since this was asked", StringComparison.Ordinal),
                "manual-to-auto flip refused", () => console.Said);
            Assert.Equal("keep", ScalarSqlite(dbPath, "SELECT Val FROM Guard WHERE Id = 1"));
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    }

    private string SetupSingleSpringSqlite(string schemaSql)
    {
        string res = Path.Combine(root, "src", "main", "resources");
        Directory.CreateDirectory(res);
        File.WriteAllText(Path.Combine(res, "application.yml"), "spring:\n  datasource:\n    url: jdbc:sqlite:shop.db\n");
        string dbPath = Path.Combine(root, "shop.db");
        ExecSqlite(dbPath, schemaSql);
        return dbPath;
    }

    private async Task<EditorWindow> OpenWindowAsync(Func<string, string, ConsoleRecovery>? recoveryFactory = null)
    {
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = stateRoot;
        window.ConsoleRecoveryFactory = recoveryFactory;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, Cancel);
        return window;
    }

    private static async Task CloseWindowAsync(EditorWindow window)
    {
        window.Close();
        await Wait.UntilAsync(() => !window.IsVisible, "window close");
    }

    private async Task RunAsAgentAsync(Action act)
    {
        await using AgentCall call = AgentCall.Begin(null, null, null, McpTools.Database, "Test", "TestAgent", root, traced: false);
        act();
    }

    private static async Task<DatabaseNode> OpenSingleConnectionAsync(EditorWindow window)
    {
        window.ToolDock.Show(ToolWindowIds.Database);
        await Wait.UntilAsync(() => window.Database is { Discovered: true, Busy: false } && window.DatabaseExplorer.Rows.Count > 0,
            "discovered connection", () => window.Database.Said);
        DatabaseNode node = window.DatabaseExplorer.Rows.Single(r => r.Source.Found?.Contains("application.yml", StringComparison.Ordinal) == true);
        await window.DatabaseExplorer.ToggleAsync(node);
        Assert.True(node.IsExpanded, window.Database.Said);
        return node;
    }

    private static async Task<SqlConsole> OpenConsoleAsync(EditorWindow window, DatabaseNode connection)
    {
        window.DatabaseExplorer.Choose(connection);
        Assert.True(window.RunFromMenu(AppActions.DatabaseConsole));
        await Wait.UntilAsync(() => window.EditorTabs.Active is { HoldsText: true } file && window.Database.ConsoleOf(file.Path) is not null,
            "opened console", () => window.StatusText ?? string.Empty);
        return window.Database.ConsoleOf(window.EditorTabs.Active!.Path)!;
    }

    private static async Task<DatabaseTableTab> OpenTableAsync(EditorWindow window, string tableName)
    {
        DatabaseNode tables = window.DatabaseExplorer.Rows.Single(r => r.Kind == DatabaseNodeKind.Group && r.Said == "Tables");
        if (!tables.IsExpanded)
        {
            await window.DatabaseExplorer.ToggleAsync(tables);
        }
        window.DatabaseExplorer.Choose(window.DatabaseExplorer.Rows.Single(r => r.Table?.Name == tableName));
        Assert.True(window.RunFromMenu(AppActions.DatabaseOpenTable));
        await Wait.UntilAsync(() => window.EditorTabs.Active?.DatabaseTable is { Rows: not null, Reading: false },
            "table rows loaded", () => window.StatusText ?? string.Empty);
        window.UpdateLayout();
        return window.EditorTabs.Active!.DatabaseTable!;
    }

    private static async Task<T> WaitForDialogAsync<T>(EditorWindow window) where T : Window
    {
        await Wait.UntilAsync(() => window.OwnedWindows.OfType<T>().Any(d => d.IsVisible), $"dialog {typeof(T).Name}", () => window.StatusText ?? string.Empty);
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<T>().Single(d => d.IsVisible);
    }

    private static void ClickButton(Window dialog, string label)
    {
        Button button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressAction(EditorWindow window, string action)
    {
        Keystroke pressed = AppActions.Keymap().ShortcutsFor(AppActions.KeysIn(action)).First(s => s.Second is null).First;
        RawInputModifiers raw =
            (pressed.Modifiers.HasFlag(KeyModifiers.Control) ? RawInputModifiers.Control : 0)
            | (pressed.Modifiers.HasFlag(KeyModifiers.Shift) ? RawInputModifiers.Shift : 0)
            | (pressed.Modifiers.HasFlag(KeyModifiers.Alt) ? RawInputModifiers.Alt : 0)
            | (pressed.Modifiers.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : 0);
        window.KeyPress(pressed.Key, raw, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void TypeInEditor(EditorWindow window, string sql)
    {
        window.Editor.Document.SetText(sql, SelectionSet.Single(Math.Min(3, sql.Length)));
        Dispatcher.UIThread.RunJobs();
        window.Editor.GoTo(new TextPosition(0, Math.Min(3, sql.Length)));
    }

    private static void ExecSqlite(string file, string script)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using SqliteConnection connection = new($"Data Source={file};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = script;
        command.ExecuteNonQuery();
    }

    private static object? ScalarSqlite(string file, string sql)
    {
        using SqliteConnection connection = new($"Data Source={file};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is var value and not DBNull ? value : null;
    }
}
