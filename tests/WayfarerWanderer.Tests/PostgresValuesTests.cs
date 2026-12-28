using System.Numerics;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Tables;

namespace WayfarerWanderer.Tests;

/// <summary>PostgreSQL's values as its server writes them: read without loss, written back the same, and the times typed into a
/// cell of moments meant in the zone the grid shows.</summary>
public sealed class PostgresValuesTests
{
    private static readonly TimeZoneInfo Athens = TimeZoneInfo.FindSystemTimeZoneById("Europe/Athens");

    public static TheoryData<string, string, object> Values() => new()
    {
        { "integer", "-42", -42 },
        { "smallint", "7", (short)7 },
        { "oid", "4294967295", 4294967295L },
        { "boolean", "t", true },
        { "numeric(10, 2)", "1.00", 1.00m },
        { "numeric", "NaN", "NaN" },
        { "numeric", "-Infinity", "-Infinity" },
        { "numeric", "123456789012345678901234567890.123456", "123456789012345678901234567890.123456" },
        { "numeric", "123456789012345678901234567890", BigInteger.Parse("123456789012345678901234567890", System.Globalization.CultureInfo.InvariantCulture) },
        { "numeric", "0.12345678901234567890123456789012", "0.12345678901234567890123456789012" },
        { "real", "0.1", 0.1f },
        { "double precision", "1.5e+300", 1.5e300 },
        { "double precision", "NaN", double.NaN },
        { "double precision", "-Infinity", double.NegativeInfinity },
        { "money", "-$1,234.50", -1234.50m },
        { "money", "12,50 €", "12,50 €" },
        { "date", "2024-02-29", new DateOnly(2024, 2, 29) },
        { "date", "infinity", "infinity" },
        { "date", "0044-03-15 BC", "0044-03-15 BC" },
        { "time without time zone", "23:59:59.123456", new TimeOnly(23, 59, 59, 123, 456) },
        { "time without time zone", "24:00:00", "24:00:00" },
        { "interval", "1 year 2 mons 3 days", "1 year 2 mons 3 days" },
        { "timestamp(3) without time zone", "2024-07-01 12:30:00.5", new DateTime(2024, 7, 1, 12, 30, 0, 500) },
        { "timestamp(3) with time zone", "2024-07-01 12:30:00+05:30", new DateTime(2024, 7, 1, 7, 0, 0, DateTimeKind.Utc) },
        { "timestamp with time zone", "1890-01-01 00:00:00-01:34:52", new DateTime(1890, 1, 1, 1, 34, 52, DateTimeKind.Utc) },
        { "timestamp with time zone", "-infinity", "-infinity" },
        { "bit", "1010", "1010" },
        { "inet", "10.0.0.1/24", "10.0.0.1/24" },
        { "public.mood", "β", "β" },
        { "bytea", "\\x00ff", new byte[] { 0, 255 } },
        { "bytea", "a\\\\b\\001", new byte[] { 97, 92, 98, 1 } },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void AValueIsReadWithNothingLost(string type, string text, object expected)
    {
        object read = PostgresValues.Read(type, text);
        Assert.Equal(expected, read);
        // A key found by a value is found by what reads back as that value.
        Assert.Equal(expected, PostgresValues.Read(type, PostgresValues.Write(read) is var written && type.StartsWith("money", StringComparison.Ordinal) && read is decimal ? text : Server(type, written)));
    }

    [Fact]
    public void AValueReadsTheSameACellAtATimeAndInOnePass()
    {
        string secret = $"orchard{Guid.NewGuid():N}";
        ContainerSecrets.Mark(secret);
        (string Type, string Text)[] values =
        [
            .. ((IEnumerable<ITheoryDataRow>)Values()).Select(r => r.GetData()).Select(d => ((string)d[0]!, (string)d[1]!)),
            ("integer[]", "{1,NULL,3}"),
            ("text[]", $"{{{secret},plain}}"),
            ("public.mood", secret),
        ];
        DatabaseRows rows = new(["value"], [.. values.Select(v => new object?[] { PostgresValues.Read(v.Type, v.Text) }), [null]]);
        foreach (Table table in (Table[])[rows, new PendingTable(rows, new PendingEdits(), true)])
        {
            Func<int, int, string> cells = table.Cells();
            for (int row = 0; row < rows.RowCount; row++)
            {
                Assert.Equal(table.Cell(row, 0), cells(row, 0));
                Assert.DoesNotContain(secret, cells(row, 0), StringComparison.Ordinal);
            }
        }
        Assert.Contains("{1,NULL,3}", Enumerable.Range(0, rows.RowCount).Select(r => rows.Cell(r, 0)));
    }

    /// <summary>What a server writes of the text it was sent, where it differs.</summary>
    private static string Server(string type, string sent) => type switch
    {
        "boolean" => sent[..1],
        _ => sent,
    };

    [Theory]
    [InlineData("integer[]", "{1,NULL,3}", "[1,null,3]")]
    [InlineData("integer[]", "[0:1]={1,2}", "[1,2]")]
    [InlineData("text[]", "{{\"a \\\"b\\\"\",\"NULL\"},{NULL,c}}", "[[\"a \\\"b\\\"\",\"NULL\"],[null,\"c\"]]")]
    [InlineData("numeric[]", "{NaN,1.5}", "[\"NaN\",1.5]")]
    [InlineData("text[]", "{}", "[]")]
    public void AnArrayKeepsItsTextAndIsJson(string type, string text, string json)
    {
        DatabaseComposite read = Assert.IsType<DatabaseComposite>(PostgresValues.Read(type, text));
        Assert.Equal((text, json), (read.Text, read.Json));
    }

    [Theory]
    [InlineData("2024-07-01 12:30", "2024-07-01 12:30:00+03:00")]
    [InlineData("2024-01-15T12:30:15.123456", "2024-01-15 12:30:15.123456+02:00")]
    [InlineData("2024-7-1", "2024-07-01 00:00:00+03:00")]
    [InlineData("2024-07-01 12:30+00", "2024-07-01 12:30+00")]
    [InlineData("2024-07-01 12:30:00 -03:30", "2024-07-01 12:30:00 -03:30")]
    [InlineData("2024-07-01T12:30:00Z", "2024-07-01T12:30:00Z")]
    [InlineData("2024-07-01 12:30 America/New_York", "2024-07-01 12:30 America/New_York")]
    [InlineData("infinity", "infinity")]
    public void ATimeTypedIsMeantInTheGridsZoneUnlessItNamesAnother(string typed, string sent) => Assert.Equal(sent, PostgresValues.Moment(typed, Athens));

    [Theory]
    [InlineData("2024-03-31 03:30", "skip")]
    [InlineData("2024-10-27 03:30", "+03:00 or +02:00")]
    [InlineData("01/02/2024 12:30", "2026-03-29 14:30+02:00")]
    [InlineData("tomorrow", "2026-03-29 14:30+02:00")]
    public void ATimeThatCouldMeanTwoIsRefused(string typed, string says) =>
        Assert.Contains(says, Assert.Throws<StatementRefusedException>(() => PostgresValues.Moment(typed, Athens)).Message, StringComparison.Ordinal);

    [Fact]
    public void APlansStepsAreTheDatabasesOwn()
    {
        Assert.Equal(1, SqlPlans.Count(SqlPlans.FromPostgres("""[{"Plan":{"Node Type":"Seq Scan","Relation Name":"orders","Total Cost":1.5,"Plan Rows":3}}]""")));
        // A root made to hold SQLite's steps, and MySQL's block of the whole query, are none.
        Assert.Equal(2, SqlPlans.Count(SqlPlans.FromSqlite([(2, 0, "SCAN orders"), (3, 2, "USE TEMP B-TREE")])));
        Assert.Equal(1, SqlPlans.Count(SqlPlans.FromMySql("""{"query_block":{"select_id":1,"table":{"table_name":"orders","access_type":"ALL"}}}""")));
    }

    [Fact]
    public void AColumnSaysHowItsValuesAreMade()
    {
        static string Said(string type, string? value, string generation) =>
            SchemaCompare.Declared(DatabaseKind.Postgres, new ColumnShape("c", type, false, value) { Generation = generation });
        Assert.Equal("\"c\" bigserial NOT NULL", Said("bigint", null, "SERIAL"));
        Assert.Equal("\"c\" integer GENERATED ALWAYS AS IDENTITY NOT NULL", Said("integer", null, "GENERATED ALWAYS AS IDENTITY"));
        Assert.Equal("\"c\" numeric GENERATED ALWAYS AS (a * b) STORED NOT NULL", Said("numeric", "a * b", "STORED"));
        Assert.Equal("\"c\" integer DEFAULT 5 NOT NULL", Said("integer", "5", ""));
    }

    [Fact]
    public void AComparisonNamesWhatItCantMake()
    {
        TableShape held = new("orders", [new ColumnShape("total", "numeric", false, "a * b") { Generation = "STORED" }], [], [], []) { Constraints = [new("positive", "CHECK (total > 0)")] };
        TableShape plain = new("orders", [new ColumnShape("total", "numeric", false)], [], [], []);
        SchemaShape source = new(DatabaseKind.Postgres, "sales", [held], []) { Unscripted = [new("type mood", "CREATE TYPE mood AS ENUM ('a')")] };
        SchemaShape target = new(DatabaseKind.Postgres, "empty", [plain], []);
        string script = SchemaCompare.Script(DatabaseKind.Postgres, SchemaCompare.Differences(source, target), "a", "b", "empty");
        Assert.Contains("SET search_path TO \"empty\";", script, StringComparison.Ordinal);
        Assert.Contains("-- CREATE TYPE mood AS ENUM ('a')\n", script, StringComparison.Ordinal);
        Assert.Contains("-- Not scripted: PostgreSQL can't change how total gets its values in place", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SET DEFAULT", script, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE \"empty\".\"orders\" ADD CONSTRAINT \"positive\" CHECK (total > 0);", script, StringComparison.Ordinal);
    }

    /// <summary>A name may hold any character, a line's end too: what follows it stays in the comment that names it.</summary>
    [Theory]
    [InlineData(DatabaseKind.Postgres)]
    [InlineData(DatabaseKind.SqlServer)]
    [InlineData(DatabaseKind.Sqlite)]
    public void ANameOfTwoLinesLeavesNoCommentOfAScript(DatabaseKind kind)
    {
        foreach (string end in (string[])["\n", "\r", "\r\n"])
        {
            string evil = $"x{end}DROP TABLE accounts; --";
            TableShape Table(string type, params ForeignKeyShape[] keys) => new("orders", [new ColumnShape(evil, type, false)], [evil], [.. keys], []);
            ForeignKeyShape key = new(evil, ["a"], "customers", ["id"], string.Empty);
            SchemaShape one = new(kind, "a", [Table("int", key)], []) { Unscripted = [new("type " + evil, evil)], Sequences = [new(evil, "int", "1", "1", "1", "9", false)] };
            SchemaShape other = new(kind, "b", [Table("text")], []) { Sequences = [new(evil, "bigint", "2", "1", "1", "9", false)] };
            foreach ((SchemaShape from, SchemaShape to) in ((SchemaShape, SchemaShape)[])[(one, other), (other, one)])
            {
                string script = SchemaCompare.Script(kind, SchemaCompare.Differences(from, to), evil, evil, "b");
                Assert.DoesNotContain(SqlText.Runs(script, kind), run => Bare(run, kind).StartsWith("DROP TABLE accounts", StringComparison.Ordinal));
            }
        }

        // A statement past the comments and lines before it.
        static string Bare(string run, DatabaseKind kind) => SqlText.Tokens(run, kind) is [var first, ..] ? run[first.Start..] : string.Empty;
    }
}
