using System.Net.Sockets;
using System.Text;
using Microsoft.Data.Sqlite;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Tables;

namespace WayfarerWanderer.Tests;

/// <summary>Focused regressions for the Passenger 1.0.0 DB Deck data-integrity bugfixes ported in Pack 2A.</summary>
public sealed class Passenger100DatabaseTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-p100-db-"));

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A handle still releasing.
        }
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        string path = Path.Combine(root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void DatedTextAndDateOrderHandleAmbiguousMixedAndInvalidDates()
    {
        Assert.True(DatedText.IsOneWay("2025-04-03"));
        Assert.True(DatedText.IsOneWay("2025-04-03 10:30:00"));
        Assert.True(DatedText.IsOneWay("3 Apr 2025"));
        Assert.True(DatedText.IsOneWay("April 3, 2025"));
        Assert.False(DatedText.IsOneWay("03.04.2025"));
        Assert.False(DatedText.IsOneWay("04/03/2025"));

        Assert.True(DatedText.IsClock("09:15"));
        Assert.True(DatedText.IsClock("23:59:59.1234567"));
        Assert.False(DatedText.IsClock("9"));
        Assert.False(DatedText.IsClock("24:00"));

        Assert.Equal("2025-04-03", DatedText.YearBefore("03.04.2025", dayFirst: true));
        Assert.Equal("2025-03-04", DatedText.YearBefore("03.04.2025", dayFirst: false));
        Assert.Equal("2025-04-03 12:30", DatedText.YearBefore("03.04.2025 12:30", dayFirst: true));
        Assert.Null(DatedText.YearBefore("00.05.2025", dayFirst: true));
        Assert.Null(DatedText.YearBefore("00.05.2025", dayFirst: false));

        DateOrder dayFirst = new();
        dayFirst.See("03.04.2025");
        dayFirst.See("20.04.2025");
        Assert.True(dayFirst.DayFirst);
        Assert.False(dayFirst.IsAsked);
        Assert.False(dayFirst.IsMixed);

        DateOrder mixed = new();
        mixed.See("20.04.2025");
        mixed.See("04.20.2025");
        Assert.True(mixed.IsMixed);
        Assert.Null(mixed.DayFirst);

        DateOrder asked = new();
        asked.See("03.04.2025");
        Assert.True(asked.IsAsked);
        Assert.Equal("03.04.2025", asked.TwoWays);

        // Invalid date like 00.05.2025 asks nothing (#4234).
        DateOrder invalid = new();
        invalid.See("00.05.2025");
        Assert.False(invalid.IsAsked);
        Assert.Null(invalid.TwoWays);
    }

    [Fact]
    public void ReadThroughReadsUtf8AndFallsBackToLatinOrThrowsUnreadBytes()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string utf8Path = WriteBytes("utf8.csv", Encoding.UTF8.GetBytes("a,b\n1,café\n"));
        Encoding utf8 = ReadThrough.EncodingOf(utf8Path, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(Encoding.UTF8.CodePage, utf8.CodePage);

        byte[] win1252Bytes = Encoding.GetEncoding(1252).GetBytes("name\nMüller\n");
        string winPath = WriteBytes("win.csv", win1252Bytes);
        Encoding detected = ReadThrough.EncodingOf(winPath, null, () => FileEncoding.Windows1252, FileEncoding.Windows1252, TestContext.Current.CancellationToken);
        using (StreamReader reader = ReadThrough.Open(winPath, detected))
        {
            Assert.Equal("name\nMüller\n", reader.ReadToEnd());
        }

        // Strict UTF-8 rejects invalid byte with its line number when system fallback also rejects it.
        string badPath = WriteBytes("bad.csv", [(byte)'a', (byte)'\n', 0xFF, (byte)'\n']);
        Assert.Throws<UnreadBytesException>(() => ReadThrough.EncodingOf(badPath, null, () => FileEncoding.Utf8, FileEncoding.Utf8, TestContext.Current.CancellationToken));

        string binPath = WriteBytes("bin.csv", [(byte)'a', 0, (byte)'b']);
        Assert.Throws<NotTextFileException>(() => ReadThrough.EncodingOf(binPath, cancel: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ImportTypesAndColumnFitEnforceFidelityRules()
    {
        // Leading zeros and leading plus stay text.
        Assert.Equal(DatabaseKind.Sqlite.Engine.TextType, ImportTypes.Proposed(["02134", "00512"], DatabaseKind.Sqlite));
        Assert.Equal(DatabaseKind.Sqlite.Engine.TextType, ImportTypes.Proposed(["+15551234567"], DatabaseKind.Sqlite));

        // >28-digit decimal is rejected so precision is never silently dropped.
        Assert.False(ImportTypes.TryConvert("123456789012345678901234567890", typeof(decimal), out _));
        Assert.True(ImportTypes.TryConvert("1234567890123456789012345678", typeof(decimal), out _));

        // Ambiguous dates and offset moments are left to the database.
        Assert.False(ImportTypes.TryConvert("03.04.2025", typeof(DateTime), out _));
        Assert.False(ImportTypes.TryConvert("2025-04-03 10:00 +02:00", typeof(DateTime), out _));
        Assert.True(ImportTypes.TryConvert("2025-04-03 10:00", typeof(DateTime), out _));
        Assert.True(ImportTypes.HasOffset("2025-04-03 10:00 +02:00"));
        Assert.False(ImportTypes.HasOffset("2025-04-03 10:00Z"));
        Assert.False(ImportTypes.TryConvert("9", typeof(TimeSpan), out _));
        Assert.True(ImportTypes.TryConvert("00:00:09", typeof(TimeSpan), out _));

        // Booleans accept on/off/y/n.
        Assert.True(ImportTypes.Truth("on"));
        Assert.False(ImportTypes.Truth("off"));
        Assert.True(ImportTypes.Truth("Y"));
        Assert.False(ImportTypes.Truth("n"));

        ColumnFit sqliteBool = new(DatabaseKind.Sqlite, "active", "boolean");
        Assert.True(sqliteBool.Fits("on"));
        Assert.True(sqliteBool.Fits("n"));
        Assert.False(sqliteBool.Fits("tr"));

        ColumnFit pgBool = new(DatabaseKind.Postgres, "active", "boolean");
        Assert.True(pgBool.Fits("tr")); // unambiguous prefix in PostgreSQL
        Assert.False(pgBool.Fits("o")); // ambiguous between on and off

        Assert.True(new ColumnFit(DatabaseKind.Postgres, "created", "date").IsDated);
        Assert.False(new ColumnFit(DatabaseKind.Postgres, "count", "int").IsDated);

        // Engines that silently drop UTC offsets report it.
        Assert.True(DatabaseKind.SqlServer.Engine.DropsOffset("datetime2"));
        Assert.False(DatabaseKind.SqlServer.Engine.DropsOffset("datetimeoffset"));
        Assert.True(DatabaseKind.Postgres.Engine.DropsOffset("timestamp without time zone"));
        Assert.False(DatabaseKind.Postgres.Engine.DropsOffset("timestamptz"));
    }

    [Fact]
    public void ExactNumberStaysExactInGridAndWriters()
    {
        const string digits = "123456789012345678901234567890.123456";
        ExactNumber exact = new(digits);
        Assert.Equal(digits, exact.ToString());
        Assert.True(RowValues.IsNumber(exact));

        DatabaseRows rows = new(["n"], [[exact]]);
        Assert.True(rows.IsNumber(0, 0));
        Assert.Equal(digits, rows.Text(0, 0));
        Assert.Equal(CellKind.Number, rows.ValueOf(0, 0).Kind);
    }

    [Fact]
    public void SqlCompletionsQuoteReservedWordsPerEngine()
    {
        Assert.Equal("[Order]", SqlCompletions.Quoted("Order", DatabaseKind.SqlServer));
        Assert.Equal("`Key`", SqlCompletions.Quoted("Key", DatabaseKind.MySql));
        Assert.Equal("\"order\"", SqlCompletions.Quoted("order", DatabaseKind.Postgres));
        Assert.Equal("\"index\"", SqlCompletions.Quoted("index", DatabaseKind.Sqlite));
        Assert.Equal("\"pivot\"", SqlCompletions.Quoted("pivot", DatabaseKind.DuckDb));
        Assert.Equal("customers", SqlCompletions.Quoted("customers", DatabaseKind.Postgres));
        Assert.Equal("customers", SqlCompletions.Quoted("customers", DatabaseKind.SqlServer));
    }

    [Fact]
    public void SqlServerNamedInstanceKeepsNameWithoutDefaultPort()
    {
        string connection = DatabaseKind.SqlServer.Engine.AtHost(@"SHOP\SQLEXPRESS", 1433, null);
        Assert.Contains(@"SHOP\SQLEXPRESS", connection, StringComparison.Ordinal);
        Assert.DoesNotContain(",1433", connection, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewComparePreservesColumnsAndOptions()
    {
        const string v1 = "CREATE VIEW dbo.v (a, b) WITH SCHEMABINDING AS SELECT 1, 2";
        const string v2 = "CREATE VIEW dbo.v (a, b) AS SELECT 1, 2";
        IReadOnlyList<string> made = DatabaseKind.SqlServer.Engine.ViewMade("dbo.v2", v1, exists: false);
        Assert.Equal("CREATE OR ALTER VIEW dbo.v2 (a, b) WITH SCHEMABINDING AS SELECT 1, 2", made[0]);

        SchemaShape s1 = new(DatabaseKind.SqlServer, "dbo", [], [new ViewShape("v", v1)]);
        SchemaShape s2 = new(DatabaseKind.SqlServer, "dbo", [], [new ViewShape("v", v2)]);
        Assert.NotEmpty(SchemaCompare.Differences(s1, s2));
    }

    [Fact]
    public void MySqlIndexScriptPreservesKindPrefixOrderAndEngine()
    {
        const string ddl = """
            CREATE TABLE `t` (
              `id` int NOT NULL,
              `name` varchar(100) DEFAULT NULL,
              PRIMARY KEY (`id`),
              UNIQUE KEY `ux_name` (`name`(10) DESC) USING BTREE,
              FULLTEXT KEY `ft_name` (`name`)
            ) ENGINE=InnoDB
            """;
        Assert.Equal("ALTER TABLE `t` ADD PRIMARY KEY (`id`)", DatabaseDdl.MySqlIndex(ddl, "`PRIMARY`", "`t`"));
        Assert.Equal("CREATE UNIQUE INDEX `ux_name` ON `t` (`name`(10) DESC) USING BTREE", DatabaseDdl.MySqlIndex(ddl, "`ux_name`", "`t`"));
        Assert.Equal("CREATE FULLTEXT INDEX `ft_name` ON `t` (`name`)", DatabaseDdl.MySqlIndex(ddl, "`ft_name`", "`t`"));
        Assert.Null(DatabaseDdl.MySqlIndex(ddl, "`missing`", "`t`"));
    }

    [Fact]
    public void SqlTextUnheldDetectsAutoCommitBeginAndRollback()
    {
        Assert.Equal(SqlTransaction.Begin, SqlText.Unheld(["BEGIN"], DatabaseKind.Postgres));
        Assert.Equal(SqlTransaction.Rollback, SqlText.Unheld(["ROLLBACK"], DatabaseKind.Postgres));
        Assert.Null(SqlText.Unheld(["BEGIN", "INSERT INTO t VALUES (1)", "COMMIT"], DatabaseKind.Postgres));
        Assert.Equal(SqlTransaction.Begin, SqlText.Unheld(["BEGIN TRAN\nINSERT INTO t VALUES (1)"], DatabaseKind.SqlServer));
        Assert.Null(SqlText.Unheld(["BEGIN TRAN\nINSERT INTO t VALUES (1)\nCOMMIT"], DatabaseKind.SqlServer));
    }

    [Fact]
    public void WholeTableCountsOnlyWhenUnambiguousAndLocal()
    {
        IReadOnlyList<SqlWholeTable> plain = SqlWholeTables.Of("DELETE FROM Orders", DatabaseKind.SqlServer);
        Assert.Single(plain);
        Assert.True(plain[0].Counts);

        IReadOnlyList<SqlWholeTable> afterUse = SqlWholeTables.Of("USE Archive; DELETE FROM Orders", DatabaseKind.SqlServer);
        Assert.Single(afterUse);
        Assert.False(afterUse[0].Counts);

        IReadOnlyList<SqlWholeTable> linked = SqlWholeTables.Of("DELETE FROM far...Orders", DatabaseKind.SqlServer);
        Assert.Single(linked);
        Assert.False(linked[0].Counts);
    }

    [Fact]
    public void HeldFilesTracksConnectionAndReleasesOnDispose()
    {
        string dbPath = WriteBytes("held.db", Encoding.UTF8.GetBytes("hello world"));
        Assert.False(HeldFiles.IsHeld(dbPath));
        using (IDisposable held = HeldFiles.Hold(dbPath))
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.True(HeldFiles.IsHeld(dbPath));
                using Stream stream = HeldFiles.OpenRead(dbPath);
                byte[] buf = new byte[5];
                Assert.Equal(5, stream.Read(buf));
                Assert.Equal("hello", Encoding.UTF8.GetString(buf));
            }
            string copyPath = Path.Combine(root, "copy.db");
            HeldFiles.Copy(dbPath, copyPath);
            Assert.Equal("hello world", File.ReadAllText(copyPath));
        }
        Assert.False(HeldFiles.IsHeld(dbPath));
    }

    [Fact]
    public async Task SqliteCatalogSurvivesViewOverDroppedTable()
    {
        string dbPath = Path.Combine(root, "broken-view.db");
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using (SqliteCommand setup = connection.CreateCommand())
        {
            setup.CommandText = "CREATE TABLE good (id INTEGER PRIMARY KEY, name TEXT); CREATE TABLE temp (x INT); CREATE VIEW bad AS SELECT x FROM temp; DROP TABLE temp;";
            await setup.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        DatabaseRows rows = await ((SqlEngine)DatabaseKind.Sqlite.Engine).CatalogRowsAsync(connection, [], 1000, TestContext.Current.CancellationToken);
        Assert.Contains(rows.Rows, r => Equals(r[1], "good") && Equals(r[2], "name"));
    }

    [Fact]
    public void SystemCredentialsMayKeepHandlesRefusesAndMemoryModes()
    {
        string? prior = Environment.GetEnvironmentVariable(SystemCredentials.Variable);
        try
        {
            Environment.SetEnvironmentVariable(SystemCredentials.Variable, "refuses");
            Assert.True(SystemCredentials.Kept);
            Assert.True(SystemCredentials.MayKeep("wayfarer-test", "acct-refused"));
            Assert.Null(SystemCredentials.Read("wayfarer-test", "acct-refused"));

            Environment.SetEnvironmentVariable(SystemCredentials.Variable, "memory");
            Assert.False(SystemCredentials.Kept);
            Assert.False(SystemCredentials.MayKeep("wayfarer-test", "acct-missing"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SystemCredentials.Variable, prior);
        }
    }

    [Fact]
    public void DocumentUnansweredAndWriteUnknownBehaveAsExpected()
    {
        Assert.True(DocumentClient.Unanswered(new SocketException()));
        Assert.True(DocumentClient.Unanswered(new TimeoutException()));
        Assert.True(DocumentClient.Unanswered(new OperationCanceledException()));
        Assert.False(DocumentClient.Unanswered(new InvalidOperationException("bad")));

        WriteUnknown unknown = new("connection reset", new IOException("reset"), oneOfSeveral: false);
        Assert.Contains("not known whether the changes were saved", unknown.Why, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(unknown.Why, unknown.Message);

        DatabaseSchema schema = new(new DatabaseTable("", "users"),
            [new DatabaseColumn("zip", "string", true, false, false)], [], []);
        DatabaseRows page = new(["zip"], [[null]]);
        Assert.Equal(string.Empty, DocumentClient.Like(schema, page, 0, null));
    }
}
