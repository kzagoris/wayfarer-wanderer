using DuckDB.NET.Data;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Tables;

namespace WayfarerWanderer.Tests;

/// <summary>What DB Deck reads of SQL without a server: whether a table filter's condition is one, and what a name in a
/// statement denotes; and what a filter leaves of a grid's columns.</summary>
public sealed class SqlTextTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A condition may neither leave the parentheses put round it nor hide the rest of the statement.</summary>
    [Fact]
    public void AFiltersConditionIsOneReadOnlyExpression()
    {
        (DatabaseKind Kind, string Sql, bool Allowed)[] cases =
        [
            (DatabaseKind.SqlServer, "DepartmentId = 3 AND ([Cancelled] = 0 OR [Cancelled] IS NULL)", true),
            (DatabaseKind.Sqlite, "Name IN ('a;b', 'x -- y', ')') AND Id BETWEEN 2 AND 5", true),
            (DatabaseKind.Postgres, "name LIKE $$a;--%$$", true),
            (DatabaseKind.MySql, "`order` IS NOT NULL", true),
            (DatabaseKind.ClickHouse, "item IN ('bolt', 'nut')", true),
            (DatabaseKind.DuckDb, "item IN (SELECT item FROM 'sales.csv' WHERE sold > 3)", true),
            (DatabaseKind.Netezza, "qty > 1 AND item IS NOT NULL", true),
            (DatabaseKind.Redshift, "qty BETWEEN 10 AND 20", true),
            (DatabaseKind.Snowflake, "name LIKE 'A%'", true),
            (DatabaseKind.Sqlite, "", false),
            (DatabaseKind.Sqlite, "Id = 1; SELECT 2", false),
            (DatabaseKind.Sqlite, "Id = 1) UNION SELECT (2", false),
            (DatabaseKind.Sqlite, "Id = 1; DELETE FROM Products", false),
            (DatabaseKind.Sqlite, "Id = 1 --", false),
            (DatabaseKind.SqlServer, "Id = 1 /*", false),
            (DatabaseKind.SqlServer, "Id = 1\nGO\nSELECT 2", false),
            (DatabaseKind.SqlServer, "Id = NEXT VALUE FOR dbo.ids", false),
            (DatabaseKind.Postgres, "id = nextval('ids')", false),
            (DatabaseKind.MySql, "Id = 1 # trailing", false),
            (DatabaseKind.MySql, "Id = 1 /*! OR 2 */", false),
            (DatabaseKind.Snowflake, "Id = 1 // trailing", false),
            (DatabaseKind.Sqlite, "Name = 'unfinished", false),
            // What SQLite reads as one parameter's name, and an E string's escaped quote, close nothing the condition opened.
            (DatabaseKind.Sqlite, "Id = $x(/*)) UNION SELECT 2 --*/ )", false),
            (DatabaseKind.Sqlite, "Id = #x(/*)) UNION SELECT 2 --*/ )", false),
            (DatabaseKind.Sqlite, "Id = 1 AND@a::b(')) UNION SELECT (2) --')", false),
            (DatabaseKind.Sqlite, "Id = :x(", false),
            (DatabaseKind.Sqlite, "Name = '$x(' AND Note = '#x(/*)'", true),
            (DatabaseKind.DuckDb, "tag = E'it\\'s; )' AND id = 1", true),
            (DatabaseKind.DuckDb, "tag IN (E'a'\n'\\'b', 'c')", true),
            (DatabaseKind.DuckDb, "tag = '\\'", true),
            (DatabaseKind.DuckDb, "tag = E'\\'", false),
            (DatabaseKind.DuckDb, "tag = E'\\'') UNION SELECT (2) --'", false),
            (DatabaseKind.DuckDb, "tag = E'a'\n'\\'') UNION SELECT (2) --'", false),
            (DatabaseKind.DuckDb, "tag = E'a' -- '\n'\\'') UNION SELECT (2) --'", false),
            (DatabaseKind.DuckDb, "tag = 1E'\\'') UNION SELECT (2) --'", false),
            (DatabaseKind.DuckDb, "tag = $§$'$§$) UNION SELECT (2) WHERE ('1' = $§$'$§$", false),
            (DatabaseKind.Postgres, "tag = $§$'$§$) ; DELETE FROM stock; SELECT ('1' = $§$'$§$", false),
            (DatabaseKind.DuckDb, "1 = §$$) UNION SELECT (2) WHERE (1 = §$$", false),
            (DatabaseKind.DuckDb, "1 = a$$) UNION SELECT (2) WHERE (1 = a$$", false),
            (DatabaseKind.DuckDb, "tag = $§$a)$§$ OR tag = '§' AND größe > 1", true),
            (DatabaseKind.Postgres, "tag = E'a'\n'\\'') UNION SELECT (2) --'", false),
            (DatabaseKind.MongoDb, "Id = 1", false),
            (DatabaseKind.Cassandra, "Id = 1", false),
            (DatabaseKind.Redis, "Id = 1", false),
        ];
        foreach ((DatabaseKind kind, string sql, bool allowed) in cases)
        {
            Assert.True(SqlText.ReadCondition(sql, kind) == allowed, $"{kind}: {sql} => expected {allowed}");
        }
    }

    /// <summary>A parameter SQLite reads whole is neither a comment nor a dollar quote's body as its statement is laid out.</summary>
    [Fact]
    public void ABracketedParameterIsLaidOutAsAValue()
    {
        foreach (string parameter in (string[])["#x(a)", "$x(a)", "@x::y(a)"])
        {
            Assert.Equal(SqlFormatter.Format("select 'a', 1 from t", DatabaseKind.Sqlite).Replace("'a'", parameter, StringComparison.Ordinal),
                SqlFormatter.Format($"select {parameter}, 1 from t", DatabaseKind.Sqlite));
        }
    }

    [Fact]
    public void ANameDenotesATableOrARoutineWhereAStatementReadsOrCallsOne()
    {
        (DatabaseKind Kind, string Sql, string At, SqlChecks.ObjectName? Target)[] cases =
        [
            (DatabaseKind.SqlServer, "EXEC [dbo].[Get Items] @id = 2", "Get Items", new(null, "dbo", "Get Items", true)),
            (DatabaseKind.SqlServer, "EXECUTE @result = sales.SubmitOrder", "SubmitOrder", new(null, "SALES", "SUBMITORDER", true)),
            (DatabaseKind.SqlServer, "SELECT dbo.GetBalance(c.Id) FROM Customers c", "GetBalance", new(null, "DBO", "GETBALANCE", true)),
            (DatabaseKind.SqlServer, "SELECT * FROM [Shop].[dbo].[Order Details]", "Order Details", new("Shop", "dbo", "Order Details", false)),
            (DatabaseKind.Postgres, "SELECT * FROM Sales.\"Mixed Case\" AS m", "Mixed Case", new(null, "sales", "Mixed Case", false)),
            (DatabaseKind.MySql, "CALL `shop`.`rebuild`()", "rebuild", new(null, "shop", "rebuild", true)),
            (DatabaseKind.Sqlite, "SELECT * FROM products p JOIN cheap c ON p.Id=c.Id", "cheap", new(null, null, "CHEAP", false)),
            (DatabaseKind.Netezza, "SELECT * FROM MYDB..ORDERS", "ORDERS", new("MYDB", null, "ORDERS", false)),
            (DatabaseKind.Sqlite, "WITH active AS (SELECT * FROM products) SELECT * FROM active a", "active a", null),
            (DatabaseKind.SqlServer, "SELECT c.Balance FROM Customers c", "Balance", null),
            (DatabaseKind.SqlServer, "EXEC @command", "command", null),
            (DatabaseKind.SqlServer, "SELECT 'EXEC dbo.Fake' -- FROM Ghost", "Fake", null),
            (DatabaseKind.SqlServer, "SELECT 1 -- FROM Ghost", "Ghost", null),
            (DatabaseKind.MongoDb, "db.trees.find({})", "trees", null),
        ];
        foreach ((DatabaseKind kind, string sql, string at, SqlChecks.ObjectName? target) in cases)
        {
            SqlChecks.ObjectName? found = SqlChecks.ObjectAt(sql, sql.IndexOf(at, StringComparison.Ordinal) + 1, kind);
            Assert.True(target == found, $"{kind}: {at} in {sql} => {found}");
        }
    }

    [Fact]
    public void ANameSaysWhichOtherDatabaseItIsIn()
    {
        (DatabaseKind Kind, string Table, string? Other)[] cases =
        [
            (DatabaseKind.SqlServer, "Shop.dbo.Orders", "Shop"), (DatabaseKind.SqlServer, "[Old Shop]..[Orders]", "Old Shop"),
            (DatabaseKind.SqlServer, "REPORTS.dbo.Orders", null), (DatabaseKind.SqlServer, "sales.Orders", null),
            (DatabaseKind.MySql, "Shop.Orders", "Shop"), (DatabaseKind.ClickHouse, "shop.Orders", "shop"), (DatabaseKind.Postgres, "sales.orders", null),
        ];
        foreach ((DatabaseKind kind, string table, string? other) in cases)
        {
            string sql = $"SELECT * FROM {table}";
            Assert.Equal(other, SqlChecks.ObjectAt(sql, sql.Length - 2, kind)!.OtherDatabase("Reports", kind));
        }
    }

    /// <summary>A name in the session's own schema is that one, one in other schemas alone is each of them; and a condition's
    /// literals stay the person's where the page's own parameters are named alike.</summary>
    [Fact]
    public async Task ADuckDbNameIsFoundByItsSchemaAndAConditionKeepsItsLiterals()
    {
        string file = Path.Combine(TestFolders.Create("wayfarer-duck-"), "shop.duckdb");
        using (DuckDBConnection made = new($"Data Source={file}"))
        {
            made.Open();
            using System.Data.Common.DbCommand command = made.CreateCommand();
            command.CommandText = "CREATE TABLE stock (id INTEGER PRIMARY KEY, tag VARCHAR); INSERT INTO stock VALUES (1, '$take'), (2, '@take'), (3, '@offset');"
                + "CREATE SCHEMA north; CREATE SCHEMA south; CREATE TABLE north.stock (n INTEGER); CREATE TABLE north.prices (n INTEGER); CREATE TABLE south.prices (s INTEGER);";
            command.ExecuteNonQuery();
        }
        DatabaseSource source = new("shop", DatabaseKind.DuckDb, Path.GetDirectoryName(file)!) { ConnectionString = $"Data Source={file}" };
        Assert.Equal(["main.stock"], await NamedAsync("SELECT * FROM stock"));
        Assert.Equal(["north.stock"], await NamedAsync("SELECT * FROM north.stock"));
        Assert.Equal(["north.prices", "south.prices"], await NamedAsync("SELECT * FROM prices"));
        Assert.Empty(await NamedAsync("SELECT * FROM missing"));

        DatabaseSchema read = await DatabaseClient.SchemaAsync(source, new DatabaseTable("main", "stock"), Cancel);
        DatabaseFilter filter = new(string.Empty, "tag IN ('@take', '@offset')", DatabaseFilters.Sql);
        DatabaseRows page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel, filter);
        Assert.Equal(["2", "3"], Enumerable.Range(0, page.RowCount).Select(r => page.Cell(r, 0)));
        Assert.Equal(2, await DatabaseClient.CountAsync(source, read, filter, Cancel));
        await Assert.ThrowsAsync<RefusedException>(() => DatabaseClient.PageAsync(source, read, 0, 100, Cancel, filter with { Value = "true); DROP TABLE stock; SELECT (1" }));

        async Task<IEnumerable<string>> NamedAsync(string sql) =>
            (await DatabaseDdl.MatchesAsync(source, SqlChecks.ObjectAt(sql, sql.Length - 1, source.Kind)!, null, Cancel)).Select(m => $"{m.Schema}.{m.Name}").Order(StringComparer.Ordinal);
    }

    /// <summary>A CSV file's rows and a query result's are narrowed by one search, given up as soon as it is overtaken.</summary>
    [Fact]
    public void AResultAndACsvFileAreNarrowedAlike()
    {
        DatabaseRows result = new(["a", "b"], [["Oak", 1L], ["Elm", 21L], [null, 1L]], false, 0);
        CsvTable csv = CsvTable.Parse("a,b\nOak,1\nElm,21\n,1\n", ',', true);
        foreach ((string words, int[] rows) in new[] { ("ELM", new[] { 1 }), ("1", [0, 1, 2]), ("none", []) })
        {
            Assert.Equal(rows, FilteredTable.Holding(result, words, Cancel));
            Assert.Equal(rows, FilteredTable.Holding(csv, words, Cancel));
        }
        DatabaseRows narrowed = result.Holding("elm", Cancel);
        Assert.Same(result, narrowed.NarrowedFrom);
        Assert.Same(csv, FilteredTable.Matching(csv, "elm", Cancel).NarrowedFrom);
        Assert.Throws<OperationCanceledException>(() => result.Holding("elm", new CancellationToken(canceled: true)));
        Assert.Throws<OperationCanceledException>(() => FilteredTable.Matching(csv, "elm", new CancellationToken(canceled: true)));
    }
}
