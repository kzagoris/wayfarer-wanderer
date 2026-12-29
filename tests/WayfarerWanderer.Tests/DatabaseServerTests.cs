using System.Data.Common;
using System.Globalization;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>DB Deck against a real PostgreSQL server and SSH servers, skipped where none is named. <c>WAYFARER_TEST_POSTGRES</c>
/// is a connection string whose user may make schemas and roles in a database of no one's; <c>WAYFARER_TEST_SSH</c> names SSH servers
/// on one host as Host, User, Password, Port (takes a password), Asking (asks for it as a question), Refusing (forbids
/// forwards), and Server and ServerPort, where the first reaches PostgreSQL. See docs/development.md.</summary>
public sealed class DatabaseServerTests
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("WAYFARER_TEST_POSTGRES");
    private static readonly string? Ssh = Environment.GetEnvironmentVariable("WAYFARER_TEST_SSH");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string schema = "t" + Guid.NewGuid().ToString("N")[..12];

    private DatabaseSource Server()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Postgres), "WAYFARER_TEST_POSTGRES names no server");
        return new DatabaseSource("server", DatabaseKind.Postgres, "") { ConnectionString = Postgres! };
    }

    [Fact]
    public async Task EveryValueIsReadWholeAndGoesRoundByCsv()
    {
        await InSchemaAsync(async source =>
        {
            string made = $$"""
                CREATE TYPE {{schema}}.mood AS ENUM ('sad', 'β');
                CREATE TYPE {{schema}}.pair AS (a int, b text);
                CREATE TABLE {{schema}}.kinds (id int PRIMARY KEY, n numeric, big numeric(40,6), d date, ts timestamptz, plain timestamp, t time, tz timetz, span interval, ip inet, bits bit(4),
                    vary varbit, r tstzrange, m {{schema}}.mood, p {{schema}}.pair, a int[], ms {{schema}}.mood[], money money, f float8, g float4, b bytea, j jsonb, c char(5), u uuid, ok boolean, l pg_lsn, o oid, mac macaddr);
                INSERT INTO {{schema}}.kinds VALUES
                (1, 'NaN', 1234567890123456789012345678901234.123456, 'infinity', '-infinity', 'infinity', '24:00', '24:00+05:30', '1 year 2 mons 3 days 04:05:06.789', '10.1.2.3/24', B'1010', B'101',
                    '["2024-07-01 12:00+00",)', 'β', '(1,"x, y")', '[0:1]={1,NULL}', '{sad,β}', -1234.5, 'NaN', '-Infinity', '\x00ff', '{"x": [1, 2]}', 'ab', '00000000-0000-0000-0000-000000000001', true, '0/16B3748', 4294967295, '08:00:2b:01:02:03'),
                (2, 0.12345678901234567890123456789012, 1, '0044-03-15 BC', '0044-03-15 12:00+00 BC', '2024-02-29 23:59:59.123456', '23:59:59.999999', '00:00-11', '-3 days', 'fe80::1/64', B'0001', B'',
                    'empty', 'sad', NULL, '{}', NULL, 0, 1.5e300, 0.1, '', 'null', '', NULL, false, NULL, 0, NULL);
                """;
            await RunAsync(source, made, $"CREATE TABLE {schema}.back (LIKE {schema}.kinds INCLUDING ALL)");
            DatabaseSchema read = await DatabaseClient.SchemaAsync(source, new DatabaseTable(schema, "kinds"), Cancel);
            DatabaseRows page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel);
            string[] shown = [.. Enumerable.Range(0, page.ColumnCount).Select(c => page.Text(0, c))];
            Assert.Equal(["1", "NaN", "1234567890123456789012345678901234.123456", "infinity", "-infinity", "infinity", "24:00:00", "24:00:00+05:30", "1 year 2 mons 3 days 04:05:06.789",
                "10.1.2.3/24", "1010", "101"], shown[..12]);
            Assert.Equal(["β", "(1,\"x, y\")", "[0:1]={1,NULL}", "{sad,β}", "-1234.50", "NaN"], shown[13..19]);
            Assert.Equal("0044-03-15 BC", page.Text(1, 3));

            string file = Path.Combine(TestFolders.Create("wayfarer-rows-"), "kinds.csv");
            CultureInfo was = CultureInfo.CurrentCulture;
            try
            {
                // A file is the same whoever's language writes it.
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("el-GR");
                await using FileStream into = File.Create(file);
                Assert.Equal(2, await RowExport.RunAsync(new ExportSource(source, "kinds", new InsertTarget(source.Kind, "kinds")) { Sql = $"SELECT * FROM {schema}.kinds ORDER BY id" },
                    new ExportChoice(ExportFormat.Csv, ',', true, "kinds", file), into, _ => { }, Cancel));
            }
            finally
            {
                CultureInfo.CurrentCulture = was;
            }
            ImportFile csv = ImportFile.Of(file, ',');
            ImportPreview preview = await RowImport.PreviewAsync(csv, 10, Cancel);
            Assert.Equal(new ImportedRows(2, 0), await RowImport.RunAsync(source, new ImportChoice(csv, new DatabaseTable(schema, "back"), false, [.. preview.Columns.Select(c => new ImportColumn(c, c, ""))]), _ => { }, Cancel));
            string rows = await ScalarAsync(source, $"SELECT string_agg(k::text, ' ' ORDER BY id) FROM {schema}.kinds k");
            string back = await ScalarAsync(source, $"SELECT string_agg(k::text, ' ' ORDER BY id) FROM {schema}.back k");
            Assert.Equal(rows, back);
        });
    }

    [Theory]
    [InlineData("char(5)", "'ab'")]
    [InlineData("mood", "'β'")]
    [InlineData("timetz", "'12:00+05:30'")]
    [InlineData("oid", "4294967295")]
    [InlineData("int[]", "'{1,NULL,3}'")]
    [InlineData("jsonb", "'{\"a\": 1}'")]
    [InlineData("money", "-1234.5")]
    [InlineData("pg_lsn", "'0/16B3748'")]
    [InlineData("numeric", "'NaN'")]
    [InlineData("timestamptz", "'2024-07-01 12:30:15.123456+03'")]
    [InlineData("timestamptz", "'infinity'")]
    [InlineData("bytea", "'\\x00ff'")]
    [InlineData("float4", "0.1")]
    [InlineData("interval", "'1 year 3 days'")]
    [InlineData("boolean", "true")]
    [InlineData("date", "'0044-03-15 BC'")]
    public async Task ARowOfAnyKeyIsChangedAndDeleted(string type, string value)
    {
        await InSchemaAsync(async source =>
        {
            await RunAsync(source, $"CREATE TYPE {schema}.mood AS ENUM ('sad', 'β')", $"SET search_path TO {schema}; CREATE TABLE {schema}.keyed (k {type} PRIMARY KEY, v text); INSERT INTO {schema}.keyed VALUES ({value}, 'old')");
            DatabaseSchema read = await DatabaseClient.SchemaAsync(source, new DatabaseTable(schema, "keyed"), Cancel);
            DatabaseRows page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel);
            RowKey key = new([page.Rows[0][0]]);
            await DatabaseClient.SubmitAsync(source, read, page, PendingEdits.None.Write(key, page.Rows[0], 1, "new", false), Cancel);
            Assert.Equal("new", await ScalarAsync(source, $"SELECT v FROM {schema}.keyed"));
            page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel);
            await DatabaseClient.SubmitAsync(source, read, page, PendingEdits.None.Delete([(new RowKey([page.Rows[0][0]]), page.Rows[0])], []), Cancel);
            Assert.Equal("0", await ScalarAsync(source, $"SELECT count(*) FROM {schema}.keyed"));
        });
    }

    [Fact]
    public async Task ATypedTimeIsTheOneTheGridThenShows()
    {
        await InSchemaAsync(async source =>
        {
            await RunAsync(source, $"CREATE TABLE {schema}.times (id int PRIMARY KEY, at timestamptz(3), plain timestamp)");
            DatabaseSchema read = await DatabaseClient.SchemaAsync(source, new DatabaseTable(schema, "times"), Cancel);
            DatabaseRows page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel);
            PendingEdits edits = PendingEdits.None.WriteAdded(1, 0, "1").WriteAdded(1, 1, "2024-07-01 12:30").WriteAdded(1, 2, "2024-07-01 12:30")
                .WriteAdded(2, 0, "2").WriteAdded(2, 1, "2024-01-15 12:30+05:30");
            await DatabaseClient.SubmitAsync(source, read, page, edits, Cancel);
            page = await DatabaseClient.PageAsync(source, read, 0, 100, Cancel);
            Assert.Equal(new DateTime(2024, 7, 1, 12, 30, 0), ((DateTime)page.Rows[0][1]!).ToLocalTime());
            Assert.Equal(new DateTime(2024, 7, 1, 12, 30, 0), page.Rows[0][2]);
            Assert.Equal(new DateTime(2024, 1, 15, 7, 0, 0, DateTimeKind.Utc), page.Rows[1][1]);
        });
    }

    [Fact]
    public async Task ATransactionEndsAsItIsSaidTo()
    {
        await InSchemaAsync(async source =>
        {
            await RunAsync(source, $"CREATE TABLE {schema}.t (id int PRIMARY KEY)");
            await using SqlSession session = await SqlSession.OpenAsync(source, Cancel);
            await session.RunAsync([$"INSERT INTO {schema}.t VALUES (1)", "SELECT 1/0"], 10, _ => { }, Cancel);
            Assert.True(session.Failed);
            Assert.False(await session.EndAsync(true, Cancel));
            Assert.Equal("0", await ScalarAsync(source, $"SELECT count(*) FROM {schema}.t"));

            await session.RunAsync([$"INSERT INTO {schema}.t VALUES (2)", "COMMIT", $"INSERT INTO {schema}.t VALUES (3)", "ROLLBACK", $"INSERT INTO {schema}.t VALUES (4)", "SAVEPOINT a", "SELECT 1/0"], 10, _ => { }, Cancel);
            Assert.True(session.Failed);
            await session.RunAsync(["ROLLBACK TO a"], 10, _ => { }, Cancel);
            Assert.False(session.Failed);
            Assert.True(await session.EndAsync(true, Cancel));
            Assert.Equal("2,4", await ScalarAsync(source, $"SELECT string_agg(id::text, ',' ORDER BY id) FROM {schema}.t"));
        });
    }

    [Fact]
    public async Task ASchemaIsMadeAsAnotherIs()
    {
        await InSchemaAsync(async source =>
        {
            string other = schema + "_b";
            await RunAsync(source, $"""
                CREATE SCHEMA {other};
                SET search_path TO {schema};
                CREATE TABLE customers (id serial PRIMARY KEY, email text NOT NULL UNIQUE, age int CONSTRAINT grown CHECK (age >= 18));
                CREATE TABLE orders (id bigint GENERATED BY DEFAULT AS IDENTITY (START WITH 100 INCREMENT BY 5) PRIMARY KEY, customer int NOT NULL REFERENCES customers ON DELETE CASCADE,
                    price numeric(10,2) NOT NULL, amount int NOT NULL DEFAULT 1, total numeric GENERATED ALWAYS AS (price * amount) STORED);
                CREATE INDEX orders_total ON orders (total) WHERE total > 0;
                CREATE VIEW big AS SELECT o.id, c.email FROM orders o JOIN customers c ON c.id = o.customer WHERE o.total > 100;
                CREATE FUNCTION touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.amount := NEW.amount + 1; RETURN NEW; END $$;
                CREATE FUNCTION named() RETURNS text LANGUAGE sql AS $$ SELECT '{schema}.customers is only text' $$;
                CREATE TRIGGER touched BEFORE INSERT ON orders FOR EACH ROW EXECUTE FUNCTION touch();
                """);
            SchemaShape from = await SchemaReads.ReadAsync(source, schema, Cancel);
            string script = SchemaCompare.Script(source.Kind, SchemaCompare.Differences(from, await SchemaReads.ReadAsync(source, other, Cancel)), "a", "b", other);
            string[] naming = [.. script.Split('\n').Where(l => l.Contains(schema, StringComparison.Ordinal) && !l.Contains(other, StringComparison.Ordinal))];
            Assert.All(naming, line => Assert.True(line.StartsWith("--", StringComparison.Ordinal) || line.Contains("is only text", StringComparison.Ordinal), line));
            await RunAsync(source, script);
            Assert.Empty(SchemaCompare.Differences(from, await SchemaReads.ReadAsync(source, other, Cancel)));
            await RunAsync(source, $"INSERT INTO {other}.customers (email, age) VALUES ('a', 20)", $"INSERT INTO {other}.orders (customer, price) VALUES (1, 60)");
            Assert.Equal("100|120.00", await ScalarAsync(source, $"SELECT o.id || '|' || o.total FROM {other}.orders o JOIN {other}.big b ON b.id=o.id"));
            Assert.Equal("0", await ScalarAsync(source, $"SELECT count(*) FROM {schema}.orders"));

            // What no statement here makes is said, in both directions of a change.
            await RunAsync(source, $"CREATE TYPE {schema}.mood AS ENUM ('a')", $"CREATE MATERIALIZED VIEW {schema}.kept AS SELECT 1 AS one", $"ALTER TABLE {other}.customers DROP CONSTRAINT grown",
                $"ALTER TABLE {other}.orders ALTER total DROP EXPRESSION, ALTER id DROP IDENTITY");
            script = SchemaCompare.Script(source.Kind, SchemaCompare.Differences(await SchemaReads.ReadAsync(source, schema, Cancel), await SchemaReads.ReadAsync(source, other, Cancel)), "a", "b", other);
            Assert.Contains("-- type mood: only in the source\n-- Not scripted", script, StringComparison.Ordinal);
            Assert.Contains("-- materialized view kept: only in the source\n-- Not scripted", script, StringComparison.Ordinal);
            Assert.Contains("-- Not scripted: PostgreSQL can't change how total", script, StringComparison.Ordinal);
            await RunAsync(source, script);
            Assert.Equal(["type mood", "materialized view kept", "column orders.total"], SchemaCompare.Differences(await SchemaReads.ReadAsync(source, schema, Cancel),
                await SchemaReads.ReadAsync(source, other, Cancel)).Select(d => d.What).OrderBy(w => w.StartsWith("column", StringComparison.Ordinal)).ThenByDescending(w => w, StringComparer.Ordinal));
        });
    }

    /// <summary>Whoever owns a schema may put functions and operators in it that fit a catalog read's words better than the
    /// server's own, which would then run as whoever compares it.</summary>
    [Fact]
    public async Task ASchemaReadRunsNothingOfIts()
    {
        await InSchemaAsync(async source =>
        {
            await RunAsync(source, $"""
                CREATE TYPE {schema}.mood AS ENUM ('a');
                CREATE TABLE {schema}.customers (id serial PRIMARY KEY, mood {schema}.mood);
                CREATE TABLE {schema}.orders (id int PRIMARY KEY, customer int REFERENCES {schema}.customers ON DELETE CASCADE);
                CREATE VIEW {schema}.big AS SELECT o.id, c.mood FROM {schema}.orders o JOIN {schema}.customers c ON c.id = o.customer;
                CREATE FUNCTION {schema}.quote_ident(name) RETURNS text LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'ran the function of the schema'; END $$;
                CREATE FUNCTION {schema}.joined(text, name) RETURNS text LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'ran the operator of the schema'; END $$;
                CREATE OPERATOR {schema}.|| (LEFTARG = text, RIGHTARG = name, FUNCTION = {schema}.joined);
                """);
            SchemaShape read = await SchemaReads.ReadAsync(source, schema, Cancel);
            Assert.Equal(["customers", "orders"], read.Tables.Select(t => t.Name));
            Assert.Equal("mood", read.Tables[0].Columns[1].Type);
            Assert.Equal("SERIAL", read.Tables[0].Columns[0].Generation);
            Assert.Equal(" ON DELETE CASCADE", Assert.Single(read.Tables[1].ForeignKeys).Rules);
            Assert.DoesNotContain(schema, Assert.Single(read.Views).Definition, StringComparison.Ordinal);
            Assert.Contains(read.Unscripted, u => u.What == "type mood");
        });
    }

    [Fact]
    public async Task AReaderSeesKeysAndMaterializedViews()
    {
        await InSchemaAsync(async source =>
        {
            string role = schema + "_r";
            await RunAsync(source, $"CREATE TABLE {schema}.things (a int, b int GENERATED ALWAYS AS (a * 2) STORED, c text, PRIMARY KEY (c, a), UNIQUE (b))", $"CREATE MATERIALIZED VIEW {schema}.kept AS SELECT a AS one FROM {schema}.things",
                $"CREATE ROLE {role} LOGIN PASSWORD '{role}'", $"GRANT USAGE ON SCHEMA {schema} TO {role}", $"GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO {role}");
            try
            {
                DatabaseSource reader = source with { Id = Guid.NewGuid(), ConnectionString = new Npgsql.NpgsqlConnectionStringBuilder(source.ConnectionString) { Username = role, Password = role }.ConnectionString };
                DatabaseSchema read = await DatabaseClient.SchemaAsync(reader, new DatabaseTable(schema, "things"), Cancel);
                Assert.Equal(["a", "c"], read.Columns.Where(c => c.Primary).Select(c => c.Name));
                Assert.True(read.Columns.Single(c => c.Name == "b").Generated);
                Assert.Contains("things_pkey · PRIMARY KEY · c, a", read.Keys);
                IReadOnlyList<DatabaseObject> objects = (await DatabaseClient.ObjectsAsync(reader, Cancel)).Single(s => s.Schema == schema).Objects;
                Assert.Contains(objects, o => o is { Name: "kept", Kind: DatabaseObjectKind.View, Detail: "materialized" });
                Assert.Equal("one", Assert.Single((await DatabaseClient.SchemaAsync(reader, new DatabaseTable(schema, "kept"), Cancel)).Columns).Name);
                Assert.Contains((await DatabaseClient.CatalogAsync(reader, Cancel)).Tables, t => t.Name == "kept");
            }
            finally
            {
                await RunAsync(source, $"DROP OWNED BY {role}", $"DROP ROLE {role}");
            }
        });
    }

    [Fact]
    public async Task ATunnelSaysWhatItsServerRefused()
    {
        async Task<string> SaidAsync(string port, string? server = null, string? at = null)
        {
            DatabaseSource source = await TunnelledAsync(port, server, at);
            try
            {
                return (await Assert.ThrowsAsync<DatabaseClientException>(async () =>
                {
                    await using DbConnection connection = await DatabaseClient.OpenAsync(source, Cancel);
                })).Message;
            }
            finally
            {
                SshTunnels.Close([source.Id]);
            }
        }
        Assert.Contains("could not reach nowhere.invalid:5432", await SaidAsync("Port", "nowhere.invalid"), StringComparison.Ordinal);
        Assert.Contains("(Connection refused)", await SaidAsync("Port", at: "9999"), StringComparison.Ordinal);
        Assert.Contains("does not allow a tunnel", await SaidAsync("Refusing"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AServerThatAsksForThePasswordIsSignedInTo()
    {
        DatabaseSource source = await TunnelledAsync("Asking");
        try
        {
            Assert.Equal("1", await ScalarAsync(source, "SELECT 1"));
            DatabaseSource wrong = source with { Id = Guid.NewGuid(), TunnelSecret = "another" };
            Assert.Contains("Permission denied", (await Assert.ThrowsAsync<DatabaseClientException>(() => ScalarAsync(wrong, "SELECT 1"))).Message, StringComparison.Ordinal);
        }
        finally
        {
            SshTunnels.Close([source.Id]);
        }
    }

    [Fact]
    public async Task ACommitOverADroppedTunnelIsNeverSaidSaved()
    {
        DatabaseSource source = await TunnelledAsync("Port");
        await using SqlSession session = await SqlSession.OpenAsync(source, Cancel);
        await session.RunAsync(["CREATE TEMP TABLE gone (id int)"], 10, _ => { }, Cancel);
        SshTunnels.Close([source.Id]);
        await Wait.UntilAsync(() => !SshTunnels.Holds(source.Id), "the tunnel to close");
        // The drop may be heard before the commit is sent or as it is: SqlSessionTests holds each apart.
        Assert.Contains((await Assert.ThrowsAsync<DatabaseClientException>(() => session.EndAsync(true, Cancel))).Message, new[] { Refusals.CommitNotSent, Refusals.CommitUnknown });
        Assert.True(session is { InTransaction: false, Broken: true });
    }

    /// <summary>The server through the SSH server at one of its ports, whose host key is trusted as the person would.</summary>
    private async Task<DatabaseSource> TunnelledAsync(string port, string? server = null, string? at = null)
    {
        DatabaseSource direct = Server();
        Assert.SkipWhen(string.IsNullOrEmpty(Ssh), "WAYFARER_TEST_SSH names no server");
        DbConnectionStringBuilder ssh = new() { ConnectionString = Ssh };
        SshTunnel tunnel = new((string)ssh["Host"], int.Parse((string)ssh[port], CultureInfo.InvariantCulture), (string)ssh["User"]);
        SshHostKeyException unknown = await Assert.ThrowsAsync<SshHostKeyException>(() => SshTunnels.CheckAsync(tunnel, (string)ssh["Password"], Cancel));
        return direct with
        {
            Id = Guid.NewGuid(), TunnelSecret = (string)ssh["Password"], Tunnel = tunnel with { HostKeys = [new TrustedHostKey(unknown.Host, unknown.Port, unknown.Fingerprint)] },
            ConnectionString = new Npgsql.NpgsqlConnectionStringBuilder(direct.ConnectionString)
            {
                Host = server ?? (string)ssh["Server"], Port = int.Parse(at ?? (string)ssh["ServerPort"], CultureInfo.InvariantCulture),
            }.ConnectionString,
        };
    }

    private async Task InSchemaAsync(Func<DatabaseSource, Task> work)
    {
        DatabaseSource source = Server();
        await RunAsync(source, $"CREATE SCHEMA {schema}");
        try
        {
            await work(source);
        }
        finally
        {
            await RunAsync(source, $"DROP SCHEMA IF EXISTS {schema} CASCADE; DROP SCHEMA IF EXISTS {schema}_b CASCADE");
        }
    }

    /// <summary>Scripts run as a console runs a file, each on a connection of its own, none of their statements failing.</summary>
    private static async Task RunAsync(DatabaseSource source, params string[] scripts)
    {
        foreach (string script in scripts)
        {
            List<SqlResult> results = [];
            await DatabaseClient.RunAsync(source, SqlText.Runs(script, source.Kind), 10, results.Add, Cancel);
            Assert.All(results, r => Assert.True(r.Error is null, $"{r.Statement}: {r.Error}"));
        }
    }

    private static async Task<string> ScalarAsync(DatabaseSource source, string sql)
    {
        List<SqlResult> results = [];
        await DatabaseClient.RunAsync(source, [sql], 10, results.Add, Cancel);
        Assert.Null(results[0].Error);
        return results[0].Sets[0].Text(0, 0);
    }
}
