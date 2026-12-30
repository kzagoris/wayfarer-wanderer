// From Passenger 49530c75e tests/Passenger.Tests/ReadsAloneTests.cs, MIT (notices/Passenger/LICENSE): SQLite's #x(…),
// a parameter just after a word, DuckDB's E strings going on over a line, a NUL and a filter's condition added.
using System.Data.Common;
using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Data.Sqlite;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>An agent's text for a database Wayfarer runs itself, SQLite's and DuckDB's, judged by the library that runs it:
/// one statement alone, which only reads, whatever Wayfarer's own reading of the text (<see cref="SqlText"/>) finds in it.
/// That reading is held to the libraries' over random texts, so neither finds a statement the other doesn't.</summary>
public sealed class ReadsAloneTests
{
    /// <summary>The seed the random texts are made from, and how many of them.</summary>
    private const int Seed = 1229;
    private const int Texts = 4000;

    /// <summary>Whole expressions random texts are made of: those both libraries read, then each one's own.</summary>
    private static readonly string[] Shared = ["1", "'a;b'", "'it''s; '", "/* ; */ 2", "3 -- ;\n", "(4)", "5 /* ' */", "'--'", "'/*'", "'*/'", "'\\'"];
    private static readonly string[] Sqlites = ["$x(/*)", "$x(;)", "@a::b(')", ":c(--)", "$d::e(\")", "$f", "@g", "#h(/*)", "#i(;)", "5 IN(4)AND@j(')", "CASE WHEN:k(;)THEN 1 END", "/* /* ; */ 6"];
    private static readonly string[] Ducks = ["E'\\''", "e'\\\\'", "E'a;b\\'; '", "$$;$$", "$t$ ; ' $t$", "$§$ ; ' $§$", "$1", "/* /* ; */ ; */ 6", "E'a'\n'\\''", "E'a' -- ;'\n \n'\\'';'"];

    /// <summary>What opens or closes a string, a name, a comment or a parameter in either, put anywhere in one text of four.</summary>
    private static readonly string[] Parts =
        ["'", "\"", "`", "[", "]", "/*", "*/", "--", "\n", "\\", "(", ")", "$", "$$", ";", " ", "E", "x", "::", "@", ":", "$x(", "a$x(/*)", "E'", "\\'"];

    [Fact]
    public void SqliteFindsOneStatementThatOnlyReadsInAnAgentsTextOrItIsRefused()
    {
        SqlEngine engine = (SqlEngine)DatabaseKind.Sqlite.Engine;
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        foreach (string made in (string[])["CREATE TABLE orders (id int)", "INSERT INTO orders VALUES (1)", "CREATE VIRTUAL TABLE places USING rtree(id, x0, x1)", "CREATE VIRTUAL TABLE notes USING fts5(said)"])
        {
            Run(connection, made);
        }
        foreach (string reads in (string[])
            [
                "SELECT id FROM orders", "SELECT id FROM orders; -- done\n /* so */ ;", "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3) SELECT * FROM n",
                "SELECT * FROM places", "SELECT * FROM notes WHERE notes MATCH 'a'", "PRAGMA journal_mode", "PRAGMA table_info(orders)", "SELECT * FROM pragma_table_info('orders')",
                "EXPLAIN SELECT $x(/*)", "EXPLAIN QUERY PLAN SELECT * FROM orders",
            ])
        {
            Assert.True(engine.ReadsAlone(connection, reads), $"SQLite's read {reads} is refused an agent");
            Run(connection, reads);
        }
        foreach (string refused in (string[])
            [
                "SELECT 1; SELECT 2", "EXPLAIN SELECT $x(/*); SELECT 2 --*/ )", "SELECT 1; nonsense", "DELETE FROM orders", "INSERT INTO orders SELECT cid FROM pragma_table_info('orders')",
                "WITH a AS (SELECT 1 AS id) DELETE FROM orders WHERE id IN (SELECT id FROM a)", "EXPLAIN SELECT@x(/*); SELECT 2 --*/ )", "EXPLAIN SELECT #x(/*); SELECT 2 --*/ )",
                "SELECT 1 \0; SELECT 2",
            ])
        {
            Assert.False(engine.ReadsAlone(connection, refused), $"SQLite's {refused} is let through as an agent's one read");
        }
        // One SQLite can't read yet fails unrun: another connection may make the table before it would run.
        Assert.Throws<SqliteException>(() => engine.ReadsAlone(connection, "SELECT * FROM missing; SELECT 2"));
        // Refused by SQLite itself as it reads them, on a connection held to an agent's reads.
        foreach (string denied in (string[])
            [
                "ATTACH ':memory:' AS other", "ATTACH ('a' || 'b') AS other", "VACUUM INTO ('a' || 'b')", "BEGIN", "PRAGMA user_version = 7", "PRAGMA journal_mode = DELETE",
                "PRAGMA wal_checkpoint", "CREATE TEMP TABLE copied (a)",
            ])
        {
            Assert.False(engine.ReadsAlone(connection, denied), $"SQLite's {denied} is let through as an agent's read");
            Assert.Throws<SqliteException>(() => Run(connection, denied));
        }
    }

    [Fact]
    public void DuckDbFindsOneStatementInAnAgentsTextOrItIsRefused()
    {
        SqlEngine engine = (SqlEngine)DatabaseKind.DuckDb.Engine;
        using DuckDBConnection connection = new("DataSource=:memory:");
        connection.Open();
        Run(connection, "CREATE TABLE orders (id int)");
        foreach (string reads in (string[])["SELECT id FROM orders", "SELECT 1; -- done", "PIVOT orders ON id USING count(*)", "SUMMARIZE orders", "SELECT $$a;b$$, E'it\\'s; here'", "not SQL at all"])
        {
            Assert.True(engine.ReadsAlone(connection, reads), $"DuckDB's {reads} is refused an agent as more than one statement");
        }
        foreach (string refused in (string[])["SELECT 1; SELECT 2", "SELECT E'\\''; COMMIT; DROP TABLE orders; --'", "SELECT E'a'\n'\\''; COMMIT; DROP TABLE orders; --'", "SELECT 1 \0; SELECT 2"])
        {
            Assert.False(engine.ReadsAlone(connection, refused), $"DuckDB's {refused} is let through as an agent's one statement");
        }
    }

    /// <summary>Only texts the library can read are compared: of any other it says no more than that, and runs none of it.</summary>
    [Fact]
    public void WayfarerFindsTheStatementsInATextThatTheLibraryRunningItFinds()
    {
        using SqliteConnection sqlite = new("Data Source=:memory:");
        sqlite.Open();
        using DuckDBConnection duck = new("DataSource=:memory:");
        duck.Open();
        Random random = new(Seed);
        int read = 0;
        for (int i = 0; i < Texts; i++)
        {
            string[] wholes = [.. Shared, .. i % 2 == 0 ? Sqlites : Ducks];
            string text = string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"SELECT {string.Join(", ", Enumerable.Range(0, random.Next(1, 5)).Select(_ => wholes[random.Next(wholes.Length)]))};"));
            if (random.Next(4) == 0)
            {
                text = text.Insert(random.Next(text.Length), Parts[random.Next(Parts.Length)]);
            }
            foreach ((DatabaseKind kind, int? found) in new[] { (DatabaseKind.Sqlite, InSqlite(sqlite, text)), (DatabaseKind.DuckDb, InDuckDb(duck, text)) })
            {
                if (found is { } there)
                {
                    read++;
                    Assert.True(SqlText.Runs(text, kind).Count == there, $"Text {i} of seed {Seed} holds {there} statements to {kind} and {SqlText.Runs(text, kind).Count} to Wayfarer: {text}");
                }
            }
        }
        Assert.True(read > Texts / 2, $"Only {read} of {Texts} random texts could be read by either library, which compares too little");
    }

    /// <summary>A table filter's condition, put in brackets of Wayfarer's, is let through only where the library finds the whole
    /// one statement: no quote, comment or parameter of either library's hides one that closes the brackets.</summary>
    [Fact]
    public void AConditionLetThroughNeverLeavesItsBracketsAsTheLibraryReadsIt()
    {
        const string Leaves = ") ; SELECT (1";
        using SqliteConnection sqlite = new("Data Source=:memory:");
        sqlite.Open();
        using DuckDBConnection duck = new("DataSource=:memory:");
        duck.Open();
        Random random = new(Seed);
        (int left, int kept) = (0, 0);
        for (int i = 0; i < Texts; i++)
        {
            string[] wholes = [.. Shared, .. i % 2 == 0 ? Sqlites : Ducks];
            string condition = string.Join(" = ", Enumerable.Range(0, random.Next(1, 4)).Select(_ => wholes[random.Next(wholes.Length)]));
            // One in two leaves the brackets at its end, what follows hidden or not; the rest anywhere, in a string among others.
            condition = random.Next(2) == 0 ? $"{condition}{Leaves}{(string[])["", " --'", " --*/ )", " /*"] switch { var ends => ends[random.Next(ends.Length)] }}" : condition.Insert(random.Next(condition.Length), Leaves);
            string asked = $"SELECT 1 WHERE ({condition}\n)";
            foreach ((DatabaseKind kind, int? found) in new[] { (DatabaseKind.Sqlite, InSqlite(sqlite, asked)), (DatabaseKind.DuckDb, InDuckDb(duck, asked)) })
            {
                bool allowed = SqlText.ReadCondition(condition, kind);
                Assert.False(allowed && found > 1, $"Condition {i} of seed {Seed} leaves its brackets as {kind} reads it: {condition}");
                left += found > 1 ? 1 : 0;
                kept += allowed && found == 1 ? 1 : 0;
            }
        }
        Assert.True(left > 100 && kept > 100, $"Only {left} conditions left their brackets and {kept} were let through, which compares too little");
    }

    /// <summary>How many statements SQLite reads in a text; null where it can't read them all.</summary>
    private static int? InSqlite(SqliteConnection connection, string text)
    {
        int found = 0;
        for (string rest = text; rest.Length > 0;)
        {
            if (SQLitePCL.raw.sqlite3_prepare_v2(connection.Handle!, rest, out SQLitePCL.sqlite3_stmt statement, out string after) != SQLitePCL.raw.SQLITE_OK)
            {
                return null;
            }
            using (statement)
            {
                found += statement.IsInvalid ? 0 : 1;
            }
            rest = after;
        }
        return found;
    }

    private static int? InDuckDb(DuckDBConnection connection, string text)
    {
        int found = NativeMethods.ExtractStatements.DuckDBExtractStatements(connection.NativeConnection, text, out DuckDBExtractedStatements statements);
        using (statements)
        {
            return found == 0 ? null : found;
        }
    }

    private static void Run(DbConnection connection, string statement)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = statement;
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
        }
    }
}
