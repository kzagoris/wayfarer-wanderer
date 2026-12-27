// From Passenger 32c967849 src/Passenger.App/Database/Engines/PostgresEngine.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>PostgreSQL, through Npgsql.</summary>
public sealed partial class PostgresEngine : NpgsqlEngine
{
    public override DatabaseKind Kind => DatabaseKind.Postgres;

    public override string Title => "PostgreSQL";

    public override string Offered => "PostgreSQL";

    public override int Port => 5432;

    public override string? XpoProvider => "Postgres";

    public override bool NamesConnection(string type) => type.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);

    /// <summary>Its own words beyond those every SQL reads.</summary>
    protected override IReadOnlyList<string> OwnKeywords { get; } = ["LIMIT", "OFFSET", "RETURNING", "ILIKE", "ON CONFLICT", "DO NOTHING", "SERIAL", "JSONB", "EXPLAIN", "ANALYZE"];

    public override string BytesLiteral(byte[] bytes) => $"'\\x{Convert.ToHexStringLower(bytes)}'::bytea";

    public override string TextType => "text";

    public override string BooleanType => "boolean";

    public override string IntegerType => "bigint";

    public override string DecimalType(int precision, int scale) => "numeric";

    public override string DateType => "date";

    public override string TimestampType(bool zoned) => zoned ? "timestamptz" : "timestamp";

    public override HeldReadWay HeldRead => HeldReadWay.ReadOnlyTransaction;

    public override bool NamesRoutinesBySignature => true;

    public override bool ChangesSequenceType => true;

    public override IReadOnlyList<string> ColumnChanged(string table, ColumnShape was, ColumnShape now, TableShape there)
    {
        string column = QuotedName(now.Name);
        // Only an identity comes and goes in place; a serial or computed column is said, never made a mere default.
        if (was.Generation != now.Generation && (!Plain(was) || !Plain(now)) || (was.Default != now.Default && !Plain(now)))
        {
            return [SchemaCompare.Remark($"Not scripted: PostgreSQL can't change how {now.Name} gets its values in place. The source has it as\n{SchemaCompare.Declared(Kind, now)}\n"
                + "Drop the column and add it so, once nothing in it is needed.")];
        }
        List<string> changes = [];
        if (was.Generation != now.Generation && was.Generation.Length > 0)
        {
            changes.Add($"ALTER COLUMN {column} DROP IDENTITY");
        }
        if (was.Type != now.Type)
        {
            changes.Add($"ALTER COLUMN {column} TYPE {now.Type}");
        }
        if (was.Nullable != now.Nullable)
        {
            changes.Add($"ALTER COLUMN {column} {(now.Nullable ? "DROP" : "SET")} NOT NULL");
        }
        if (was.Default != now.Default)
        {
            changes.Add(now.Default is { } value ? $"ALTER COLUMN {column} SET DEFAULT {value}" : $"ALTER COLUMN {column} DROP DEFAULT");
        }
        string altered = $"ALTER TABLE {table} {string.Join(", ", changes)}";
        // An identity is added to a column that takes no NULL and has no default by then.
        string[] identity = was.Generation != now.Generation && now.Generation.Length > 0 ? [$"ALTER TABLE {table} ALTER COLUMN {column} ADD {now.Generation}"] : [];
        return changes.Count == 0 ? identity : [altered, .. identity];

        static bool Plain(ColumnShape shape) => shape.Generation.Length == 0 || shape.Generation.EndsWith("IDENTITY", StringComparison.Ordinal) || shape.Generation.EndsWith(')');
    }

    /// <summary>The source's own objects are read without its schema's name, so the target's stand in their place once its schema
    /// is the one names are read in; a routine's body is checked only as it runs, as it may name what the script makes later.</summary>
    public override string ScriptOpening(string schema) => $"""
        -- Run it whole: a name with no schema is one of {schema.ReplaceLineEndings(" ")}'s.
        -- Not compared: rows, owners, privileges, comments and storage settings.
        SET search_path TO {QuotedName(schema)};
        SET check_function_bodies TO off;

        """.ReplaceLineEndings("\n");

    public override string ScriptClosing(string schema) => "\nRESET check_function_bodies;\nRESET search_path;\n";

    /// <summary>A routine under the target's name: its definition is read from its arguments on. Its body is as the source has
    /// it, so what it names of a schema is left for the person to see.</summary>
    public override IReadOnlyList<string> RoutineMade(string name, RoutineShape routine, string definition, bool exists)
    {
        string made = $"CREATE OR REPLACE {routine.Kind} {name}{definition}";
        return routine.Source.Length > 0 && Names(definition, routine.Source)
            ? [SchemaCompare.Remark($"Check it: {routine.Name} names the schema {routine.Source} in its body or settings, which is left as written."), made] : [made];
    }

    /// <summary>Whether text holds a name as a word of its own.</summary>
    private static bool Names(string text, string name)
    {
        for (int at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if ((at == 0 || !Word(text[at - 1])) && (at + name.Length == text.Length || !Word(text[at + name.Length])))
            {
                return true;
            }
        }
        return false;

        static bool Word(char letter) => char.IsLetterOrDigit(letter) || letter is '_' or '$';
    }

    /// <summary>A trigger on the target's table: CREATE OR REPLACE takes no constraint trigger, which is dropped first.</summary>
    public override IReadOnlyList<string> TriggerMade(string name, string table, string definition, bool exists)
    {
        List<SqlText.Token> tokens = SqlText.Tokens(definition, Kind);
        int on = tokens.FindIndex(t => t is { Word: "ON", Quoted: false });
        string made = definition;
        if (on > 0 && on + 1 < tokens.Count)
        {
            int last = on + 1;
            while (last + 2 < tokens.Count && tokens[last + 1].Word == ".")
            {
                last += 2;
            }
            made = definition[..tokens[on + 1].Start] + table + definition[tokens[last].End..];
        }
        return made.StartsWith("CREATE TRIGGER", StringComparison.OrdinalIgnoreCase) ? base.TriggerMade(name, table, made, exists)
            : [.. exists ? [TriggerDropped(name, table)] : Array.Empty<string>(), made];
    }

    public override string IndexDropped(string table, string schema, IndexShape index) =>
        $"DROP INDEX {(schema.Length > 0 ? QuotedName(schema) + "." : string.Empty)}{QuotedName(index.Name)}";

    /// <summary>By its own name, on its table.</summary>
    public override string TriggerDropped(string name, string table) => $"DROP TRIGGER {name.Split('.')[^1]} ON {table}";
}
