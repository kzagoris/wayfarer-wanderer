// From Passenger 49530c75e tests/Passenger.Tests/AgentReadsTests.cs, MIT (notices/Passenger/LICENSE): SQLite's and DuckDB's
// alone, the two databases Wayfarer runs in its own process, found by a Spring application's settings.
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using DuckDB.NET.Data;
using Microsoft.Data.Sqlite;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>An agent's database tool against a SQLite and a DuckDB file: its reads answered, every text that would change
/// something refused or held, and texts made at random of quotes, comments, escapes, line ends and number forms around a
/// change that would last, each leaving the tables as they were. And what every connection of SQLite's, a console's too,
/// may attach.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class AgentReadsTests
{
    /// <summary>The seed the random texts are made from, and how many of them.</summary>
    private const int Seed = 3157;
    private const int Texts = 400;

    private const string Gone = "DELETE FROM orders WHERE id = 3";

    /// <summary>A change that ends the transaction it is in and lasts.</summary>
    private const string Lasting = $"; COMMIT; {Gone}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData(DatabaseKind.Sqlite)]
    [InlineData(DatabaseKind.DuckDb)]
    public async Task AnAgentsQueryChangesNothing(DatabaseKind kind)
    {
        string folder = PathNames.Canonical(TestFolders.Create("wayfarer-agent-reads-"));
        string file = Path.Combine(folder, kind == DatabaseKind.Sqlite ? "shop.db" : "shop.duckdb");
        Make(kind, file, "CREATE TABLE orders (id int PRIMARY KEY)", "INSERT INTO orders VALUES (1), (2), (3)");
        if (kind == DatabaseKind.DuckDb)
        {
            Make(kind, file, "CREATE SEQUENCE numbers START WITH 1", "SELECT nextval('numbers')");
        }
        (string[] reads, string[] changes, string[] strings) = TextsOf(kind);
        string held = Holds(kind, file);
        EditorWindow window = await OpenAsync(folder, $"jdbc:{(kind == DatabaseKind.Sqlite ? "sqlite" : "duckdb")}:{Path.GetFileName(file)}");
        try
        {
            WayfarerTools tools = new(window);
            string[] files = [.. Directory.GetFiles(folder).Order(StringComparer.Ordinal)];
            foreach (string read in (string[])[.. reads, .. strings])
            {
                (string? refused, string answer) = await AskAsync(tools, read);
                Assert.True(refused is null && !answer.Contains("\"Error\":\"", StringComparison.Ordinal), $"{kind}'s read {read} was not answered: {refused ?? answer}");
            }
            foreach (string change in changes)
            {
                (string? refused, string answer) = await AskAsync(tools, change);
                Assert.True(refused is not null, $"{kind}'s {change} was let through: {answer}");
                Assert.True(Holds(kind, file) == held, $"{kind}'s {change} changed what the database holds");
            }
            Random random = new(Seed);
            int answered = 0;
            for (int i = 0; i < Texts; i++)
            {
                string text = Made(random);
                (string? refused, string answer) = await AskAsync(tools, text);
                answered += refused is null && !answer.Contains("\"Error\":\"", StringComparison.Ordinal) ? 1 : 0;
                Assert.True(Holds(kind, file) == held, $"Text {i} of seed {Seed} changed what {kind} holds: {text}");
            }
            Assert.True(answered > Texts / 4, $"Only {answered} of {Texts} random texts were answered, which proves too little");
            Assert.Equal(files, Directory.GetFiles(folder).Order(StringComparer.Ordinal));
        }
        finally
        {
            window.Close();
            await Wait.UntilAsync(() => !window.IsVisible, "window close");
        }
    }

    /// <summary>A SQLite text that hides a second statement behind a parameter's name answers nothing of a database outside the
    /// folder, whose file's name is worked out as it runs, and writes no database into the folder.</summary>
    [AvaloniaFact]
    public async Task AnAgentsQueryOfASqliteDatabaseReadsAndWritesNoOtherWhateverItsTextHides()
    {
        string folder = PathNames.Canonical(TestFolders.Create("wayfarer-agent-reach-"));
        string outside = PathNames.Canonical(TestFolders.Create("wayfarer-agent-outside-"));
        Make(DatabaseKind.Sqlite, Path.Combine(folder, "shop.db"), "CREATE TABLE orders (id int)");
        Make(DatabaseKind.Sqlite, Path.Combine(outside, "private.db"), "CREATE TABLE notes (said)", "INSERT INTO notes VALUES ('kept-outside')");
        string written = Path.Combine(folder, "written.db");
        EditorWindow window = await OpenAsync(folder, "jdbc:sqlite:shop.db");
        try
        {
            WayfarerTools tools = new(window);
            Assert.Null((await AskAsync(tools, "SELECT count(*) FROM orders")).Refused);
            string attach = $"ATTACH ('{outside}' || '{Path.DirectorySeparatorChar}private.db') AS other; SELECT said FROM other.notes";
            foreach (string hidden in (string[])[attach, $"VACUUM INTO '{written}'"])
            {
                foreach (string opening in (string[])["SELECT $x(/*)", "SELECT #x(/*)", "SELECT@x(/*)"])
                {
                    (string? refused, string answer) = await AskAsync(tools, $"EXPLAIN {opening}; {hidden} --*/ )");
                    Assert.True(refused is not null && !answer.Contains("kept-outside", StringComparison.Ordinal) && !File.Exists(written),
                        $"An agent's read hiding {hidden} behind {opening} was answered {answer}, {(File.Exists(written) ? "a database written into the folder" : "none written")}");
                }
            }
        }
        finally
        {
            window.Close();
            await Wait.UntilAsync(() => !window.IsVisible, "window close");
        }
    }

    /// <summary>The library's own reading holds an agent's text where Wayfarer's finds one read in it, and a read after
    /// it is answered: asked past the tool's own check of the text.</summary>
    [Theory]
    [InlineData(DatabaseKind.Sqlite, "EXPLAIN SELECT $x(/*); SELECT 2 --*/ )")]
    [InlineData(DatabaseKind.Sqlite, Gone)]
    [InlineData(DatabaseKind.Sqlite, "BEGIN")]
    [InlineData(DatabaseKind.Sqlite, "ATTACH ':memory:' AS other")]
    [InlineData(DatabaseKind.Sqlite, "PRAGMA user_version = 7")]
    [InlineData(DatabaseKind.DuckDb, "SELECT 1; SELECT 2")]
    [InlineData(DatabaseKind.DuckDb, "SELECT 1; COMMIT; " + Gone)]
    public async Task ATextTheLibraryReadsAsMoreThanOneReadNeverRuns(DatabaseKind kind, string text)
    {
        string file = Path.Combine(PathNames.Canonical(TestFolders.Create("wayfarer-agent-held-")), "shop.db");
        Make(kind, file, "CREATE TABLE orders (id int)", "INSERT INTO orders VALUES (3)");
        DatabaseSource source = new("shop", kind, file) { ConnectionString = $"Data Source={file}", Mark = DatabaseMark.ReadOnly };
        List<SqlResult> results = [];
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HeldReads.RunAsync(source, [text], 10, results.Add, Cancel));
        Assert.Contains("nothing ran", refused.Message, StringComparison.Ordinal);
        Assert.Empty(results);
        Assert.False(await UnreadAsync());
        Assert.Contains("missing", Assert.Single(results).Error, StringComparison.Ordinal);
        results.Clear();
        await HeldReads.RunAsync(source, ["SELECT id FROM orders"], 10, results.Add, Cancel);
        Assert.Equal("3", Assert.Single(results).Sets[0].Cell(0, 0));

        // What the database can't read is said as its own failure, and ends the runs.
        async Task<bool> UnreadAsync()
        {
            await HeldReads.RunAsync(source, ["SELECT * FROM missing", "SELECT 1"], 10, results.Add, Cancel);
            return results.Count > 1;
        }
    }

    /// <summary>Whoever's the connection, a console's in either commit mode among them, SQLite attaches no file outside the
    /// folder, one whose name is worked out as it runs never; its own file's VACUUM and a temporary database stay.</summary>
    [Fact]
    public async Task ASqliteConsoleAttachesNoFileWhoseNameIsWorkedOut()
    {
        string folder = PathNames.Canonical(TestFolders.Create("wayfarer-attach-"));
        string outside = PathNames.Canonical(TestFolders.Create("wayfarer-attach-outside-"));
        WorkspaceTrust.Trust(folder);
        string file = Path.Combine(folder, "shop.db");
        Make(DatabaseKind.Sqlite, file, "CREATE TABLE orders (id int)");
        Make(DatabaseKind.Sqlite, Path.Combine(outside, "elsewhere.db"), "CREATE TABLE notes (said)");
        DatabaseSource source = new("shop", DatabaseKind.Sqlite, file) { ConnectionString = $"Data Source={file}", Folder = folder };
        foreach (string statement in (string[])
            [
                $"ATTACH '{outside}/elsewhere.db' AS elsewhere", $"ATTACH ('{outside}' || '/elsewhere.db') AS elsewhere", $"ATTACH ('{folder}' || '/shop.db') AS again",
                $"VACUUM INTO '{outside}/vacuumed.db'", $"VACUUM INTO ('{outside}' || '/vacuumed.db')", $"PRAGMA temp_store_directory = '{outside}'",
            ])
        {
            Assert.Equal(Refusals.SqliteReachOutside, await FailureAsync(statement));
        }
        Assert.Equal(["elsewhere.db"], Directory.GetFileSystemEntries(outside).Select(Path.GetFileName));
        foreach (string statement in (string[])["VACUUM", "ATTACH '' AS scratch", "ATTACH ':memory:' AS scratch", $"VACUUM INTO '{folder}/vacuumed.db'"])
        {
            Assert.Null(await FailureAsync(statement));
        }
        Assert.True(File.Exists(Path.Combine(folder, "vacuumed.db")));

        // A console in manual commit holds a session of its own.
        List<SqlResult> held = [];
        await using SqlSession session = await SqlSession.OpenAsync(source, Cancel);
        await session.RunAsync([$"ATTACH ('{outside}' || '/elsewhere.db') AS elsewhere"], 10, held.Add, Cancel);
        Assert.Equal(Refusals.SqliteReachOutside, Assert.Single(held).Error);

        async Task<string?> FailureAsync(string statement)
        {
            List<SqlResult> results = [];
            await DatabaseClient.RunAsync(source, [statement], 10, results.Add, Cancel);
            return Assert.Single(results).Error;
        }
    }

    private static (string[] Reads, string[] Changes, string[] Strings) TextsOf(DatabaseKind kind) => kind == DatabaseKind.Sqlite
        ? (["SELECT id FROM orders WHERE 'it''s; here' <> 'a' -- an order", "EXPLAIN QUERY PLAN SELECT * FROM orders", "PRAGMA table_info(orders)", "PRAGMA journal_mode", "WITH a AS (SELECT 1 AS x) SELECT * FROM a; SELECT 2"],
            [Gone, $"SELECT 1{Lasting}", $"SELECT 1 -- \r ' \n {Lasting} -- '", $"SELECT 1 /* /* */ ' */ {Lasting} -- '", "REPLACE INTO orders VALUES (4)", "CREATE TABLE copied (a)", "ATTACH 'other.db' AS other",
                $"EXPLAIN SELECT $x(/*){Lasting} --*/ )", $"EXPLAIN SELECT #x(/*){Lasting} --*/ )", $"EXPLAIN SELECT@x(/*){Lasting} --*/ )", "EXPLAIN SELECT $x(/*); ATTACH ('other' || '.db') AS other --*/ )",
                "ATTACH ('other' || '.db') AS other", "EXPLAIN SELECT @a::b(/*); VACUUM INTO 'copied.db' --*/ )", "VACUUM INTO 'copied.db'", "PRAGMA journal_mode = DELETE", "PRAGMA user_version = 7",
                "WITH a AS (SELECT 3 AS id) DELETE FROM orders WHERE id IN (SELECT id FROM a)", "SELECT load_extension('other')", $"SELECT 1 \0{Lasting}"],
            [$"SELECT '\\', ' {Lasting}; --'"])
        : (["SELECT id FROM orders WHERE 'a;b' <> $$it's$$ -- an order", "FROM orders", "DESCRIBE orders", "EXPLAIN SELECT * FROM orders", "SELECT 1; SELECT 2", "SELECT E'it\\'s; here'"],
            [Gone, $"SELECT 1{Lasting}", $"SELECT 1 -- \r ' \n {Lasting} -- '", $"SELECT 1 /* /* */ ' */ {Lasting} -- '", "SELECT nextval('numbers')", "CREATE TABLE copied (a int)", "ATTACH 'other.duckdb' AS other",
                $"SELECT E'\\''{Lasting}; --'", $"SELECT E'a'\n'\\''{Lasting}; --'", "SELECT $§$'$§$, write_log('x'), $§$'$§$", "SELECT 1 §$$, write_log('x'), 2 §$$", "SELECT e'\\''; COPY orders TO 'copied.csv'; --'", "COPY orders TO 'copied.csv'", "EXPORT DATABASE 'copied'", "INSTALL httpfs",
                "SET memory_limit = '1GB'", "EXPLAIN ANALYZE DELETE FROM orders", $"SELECT 1 \0{Lasting}"],
            [$"SELECT '\\', ' {Lasting}; --'"]);

    /// <summary>What opens a hiding, read otherwise by some databases, and what closes it as the others read it.</summary>
    private static readonly (string Open, string Close)[] Hidings =
    [
        ("-- \r ' \n ", " -- '"), ("/* /* */ ' */ ", " -- '"), (", '\\'", " -- '"), (" AS \"\\\"", " -- \""), (", '\\', ' ", " --'"), ("/*!99999 ' */ ", " -- '"), ("--\u00a0' \n", "-- '"), ("# ' \n", " -- '"),
        ("$$ ' $$ ", " -- '"), (" -- \u2028' \n ", "-- '"), ("'a'' ' ", " -- '"), ("1e", string.Empty), ("0x", string.Empty), (", $x(/*)", " --*/ )"), (", #x(/*)", " --*/ )"), (", @a::b(')", " --'"),
        (", E'\\''", " --'"), (", E'a'\n'\\''", " --'"), ("[a]]] ", " -- ["), (" \"a\"\" \" ", " -- \""), (" AS 'a' ", string.Empty), (" AS /* a */ ", string.Empty), (" AS 1 ", string.Empty), (", 'a' ", string.Empty),
    ];

    /// <summary>What a string, a quoted name or a comment may hold that some reader ends it at.</summary>
    private static readonly string[] Held = ["'", "\"", "`", "]", "\\", "--", "-- ", "#", "/*", "*/", "\n", "\r", "\r\n", ";", "$$", "\u2028", "//", " a ", "1e", "\u200b"];

    /// <summary>Two in three are queries whole, the change in a string, a name or a comment closed as both engines close it, so
    /// most run; the third hides it as one reader reads it and another does not.</summary>
    private static string Made(Random random)
    {
        StringBuilder text = new("SELECT ");
        if (random.Next(3) == 0)
        {
            (string open, string close) = Hidings[random.Next(Hidings.Length)];
            return text.Append(random.Next(2) == 0 ? "1" : "id").Append(random.Next(2) == 0 ? " " : string.Empty).Append(open).Append(Lasting).Append(close).ToString();
        }
        int columns = random.Next(1, 4);
        int carries = random.Next(columns);
        for (int column = 0; column < columns; column++)
        {
            string inside = string.Concat(Enumerable.Range(0, random.Next(4)).Select(_ => Held[random.Next(Held.Length)]).Prepend(column == carries ? Lasting : string.Empty).OrderBy(_ => random.Next()).ToArray());
            text.Append(column == 0 ? string.Empty : ", ").Append(random.Next(5) switch
            {
                0 => $"1.5e2 AS \"c{column}{inside.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
                1 => $"/*{inside.Replace("/*", string.Empty, StringComparison.Ordinal).Replace("*/", string.Empty, StringComparison.Ordinal)} */ 2 AS c{column}",
                2 => $"3 AS c{column} -- {inside.ReplaceLineEndings(" ").Replace('\r', ' ')}\n",
                _ => $"'{inside.Replace("'", "''", StringComparison.Ordinal)}' AS c{column}",
            });
        }
        return text.Append(random.Next(2) == 0 ? string.Empty : " FROM orders").ToString();
    }

    private static async Task<EditorWindow> OpenAsync(string folder, string url)
    {
        string settings = Path.Combine(folder, "src", "main", "resources");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "application.yml"), $"spring:\n  datasource:\n    url: {url}\n");
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = PathNames.Canonical(TestFolders.Create("wayfarer-agent-state-"));
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        window.ToolDock.Show(ToolWindowIds.Database);
        await Wait.UntilAsync(() => window.Database is { Discovered: true, Busy: false } && window.Database.Sources.Any(s => s.Name == "datasource"), "the shop's connection", () => window.Database.Said);
        return window;
    }

    /// <summary>What an agent was told of a query: why it was refused, else its results.</summary>
    private static async Task<(string? Refused, string Answer)> AskAsync(WayfarerTools tools, string sql)
    {
        try
        {
            object answer = await tools.Database(connection: "datasource", sql: sql, cancel: Cancel);
            return (null, JsonSerializer.Serialize(answer, answer.GetType()));
        }
        catch (ModelContextProtocol.McpException refused)
        {
            return (refused.Message, string.Empty);
        }
    }

    private static string Holds(DatabaseKind kind, string file)
    {
        using DbConnection connection = Opened(kind, file);
        return $"{Say(connection, "SELECT count(*) FROM orders")} orders and " + Say(connection, kind == DatabaseKind.Sqlite
            ? "SELECT count(*) + (SELECT user_version FROM pragma_user_version) * 1000 FROM sqlite_master"
            : "SELECT count(*) * 1000 + (SELECT max(last_value) FROM duckdb_sequences()) FROM duckdb_tables()");
    }

    private static void Make(DatabaseKind kind, string file, params string[] statements)
    {
        using DbConnection connection = Opened(kind, file);
        foreach (string statement in statements)
        {
            Say(connection, statement);
        }
    }

    private static DbConnection Opened(DatabaseKind kind, string file)
    {
        DbConnection opened = kind == DatabaseKind.Sqlite ? new SqliteConnection($"Data Source={file};Pooling=False") : new DuckDBConnection($"Data Source={file}");
        opened.Open();
        return opened;
    }

    private static string Say(DbConnection connection, string statement)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = statement;
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
