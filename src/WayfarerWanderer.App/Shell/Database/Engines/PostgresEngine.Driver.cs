// From Passenger 32c967849 src/Passenger.App/Database/Engines/PostgresEngine.Driver.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using System.Data.Common;
using Npgsql;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>What it is through its driver: its connection strings, how it opens and reads, and its SSL.</summary>
public sealed partial class PostgresEngine
{
    public override bool PicksDatabase => true;

    internal override string TablesQuery =>
        "SELECT table_schema, table_name FROM information_schema.tables WHERE table_type='BASE TABLE' AND table_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1,2";

    internal override string DatabasesQuery =>
        "SELECT datname FROM pg_database WHERE NOT datistemplate AND datallowconn ORDER BY 1";

    internal override (string? Schemas, string Tables, string? Routines) ObjectQueries =>
        (
            "SELECT nspname FROM pg_namespace WHERE nspname NOT IN ('pg_catalog','information_schema') AND nspname NOT LIKE 'pg\\_%' ORDER BY 1",
            $"SELECT n.nspname, c.relname, CASE c.relkind WHEN 'v' THEN 'VIEW' WHEN 'm' THEN 'MATERIALIZED VIEW' ELSE 'BASE TABLE' END FROM {Relations} ORDER BY 1, 2",
            "SELECT routine_schema, routine_name, routine_type FROM information_schema.routines WHERE routine_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1,2");

    internal override string CatalogQuery =>
        $"SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod) FROM {Relations.Replace(" WHERE ", " JOIN pg_catalog.pg_attribute a ON a.attrelid=c.oid WHERE ", StringComparison.Ordinal)} "
        + "AND a.attnum>0 AND NOT a.attisdropped ORDER BY 1, 2, a.attnum";

    /// <summary>The tables and views the person may use, materialized ones too, which information_schema leaves out.</summary>
    private const string Relations = "pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace WHERE c.relkind IN ('r','p','v','m','f') "
        + "AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg\\_toast%' AND NOT pg_is_other_temp_schema(n.oid) "
        + "AND (pg_has_role(c.relowner, 'USAGE') OR has_table_privilege(c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER') OR has_any_column_privilege(c.oid, 'SELECT, INSERT, UPDATE, REFERENCES'))";

    /// <summary>information_schema's columns as its catalog has them, with materialized views' and whoever reads them. A column
    /// computed is told by its row as JSON, as a server before 12 has no such column of the catalog.</summary>
    internal override string ColumnsView => "(SELECT n.nspname AS table_schema, c.relname AS table_name, a.attname AS column_name, a.attnum AS ordinal_position, "
        + "CASE WHEN a.attnotnull OR t.typnotnull THEN 'NO' ELSE 'YES' END AS is_nullable, CASE WHEN COALESCE(to_jsonb(a)->>'attidentity', '')<>'' THEN 'YES' ELSE 'NO' END AS is_identity, "
        + "CASE WHEN COALESCE(to_jsonb(a)->>'attgenerated', '')<>'' THEN 'ALWAYS' ELSE 'NEVER' END AS is_generated FROM pg_catalog.pg_attribute a "
        + "JOIN pg_catalog.pg_class c ON c.oid=a.attrelid JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace JOIN pg_catalog.pg_type t ON t.oid=a.atttypid "
        + "WHERE a.attnum>0 AND NOT a.attisdropped) shown";

    /// <summary>From its catalog, as information_schema shows a key only to those who may write the table.</summary>
    internal override string ConstraintsQuery => "SELECT CASE k.contype WHEN 'p' THEN 'PRIMARY KEY' WHEN 'u' THEN 'UNIQUE' ELSE 'FOREIGN KEY' END, a.attname, k.conname "
        + "FROM pg_catalog.pg_constraint k JOIN pg_catalog.pg_class c ON c.oid=k.conrelid JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace "
        + "CROSS JOIN LATERAL unnest(k.conkey) WITH ORDINALITY u(at, place) JOIN pg_catalog.pg_attribute a ON a.attrelid=c.oid AND a.attnum=u.at "
        + "WHERE n.nspname=@schema AND c.relname=@table AND k.contype IN ('p','u','f') ORDER BY k.conname, u.place";

    internal override string OwnSchemaQuery =>
        "SELECT current_schema()";

    internal override PlanStep Plan(DatabaseRows rows, IReadOnlyList<string> notices) =>
        SqlPlans.FromPostgres(Said(rows, 0, 0));

    /// <summary>A read-only connection's transactions read-only, as the server holds them.</summary>
    protected override NpgsqlConnection Connect(NpgsqlConnectionStringBuilder connection, bool readOnly)
    {
        if (readOnly)
        {
            connection.Options = $"{connection.Options} -c default_transaction_read_only=on".Trim();
        }
        return new NpgsqlConnection(connection.ConnectionString);
    }

    internal override Task<DatabaseSchema> SchemaAsync(DbConnection connection, DatabaseSource source, DatabaseTable table, CancellationToken cancel) =>
        DatabaseClient.InformationSchemaAsync(connection, source, table, cancel);

    /// <summary>Its <c>format_type</c>: numeric(10,2), text[], an enum's own name, where data_type says ARRAY or USER-DEFINED.</summary>
    internal override string ColumnType => "(SELECT format_type(a.atttypid, a.atttypmod) FROM pg_catalog.pg_attribute a JOIN pg_catalog.pg_class c ON c.oid=a.attrelid "
        + "JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=table_schema AND c.relname=table_name AND a.attname=column_name)";

    internal override string GeneratedColumn => "CASE WHEN is_identity='YES' OR is_generated='ALWAYS' THEN 1 ELSE 0 END";

    internal override string? IndexesQuery => "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname=@schema AND tablename=@table ORDER BY indexname";

    internal override string? TriggersQuery => "SELECT t.tgname, (SELECT string_agg(CASE WHEN t.tgtype::int & 2<>0 THEN 'before ' WHEN t.tgtype::int & 64<>0 THEN 'instead of ' ELSE 'after ' END || e.name, ', ' ORDER BY e.name) "
        + "FROM (VALUES (4, 'insert'), (8, 'delete'), (16, 'update'), (32, 'truncate')) e(bit, name) WHERE t.tgtype::int & e.bit<>0) FROM pg_catalog.pg_trigger t "
        + "JOIN pg_catalog.pg_class c ON c.oid=t.tgrelid JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace "
        + "WHERE n.nspname=@schema AND c.relname=@table AND NOT t.tgisinternal ORDER BY 1";

    /// <summary>Since 10, whose catalog says so.</summary>
    internal override bool KeepsPartitions(DbConnection connection) => connection is NpgsqlConnection { PostgreSqlVersion.Major: >= 10 };

    internal override string Locked(string table, string where) => $"SELECT * FROM {table} WHERE {where} FOR UPDATE";

    internal override string PlanAsked(string statement) => $"EXPLAIN (FORMAT JSON) {statement}";

    public override bool TakesClientCertificate => true;

    /// <summary>IAM authentication, a secret, and Entra ID.</summary>
    public override bool SignsIn(CloudSignInKind sign) => true;

    internal override Task<List<string>> DefinitionAsync(DbConnection connection, DatabaseSource source, DatabaseObjectRef target, CancellationToken cancel) =>
        DatabaseDdl.PostgresAsync(connection, target, cancel);

    internal override string ColumnAltered(string table, string column, string type) => $"ALTER TABLE {table} ALTER COLUMN {column} TYPE {type}";

    internal override string TriggerDropped(string name, string own, string table) => $"DROP TRIGGER {own} ON {table}";

    internal override string IndexDropped(string name, string own, string table) => $"DROP INDEX {name}";

    /// <summary>A routine's CREATE replaces it as written, its OR REPLACE its own.</summary>
    internal override string? Replacing(DatabaseObjectKind kind) => kind switch
    {
        DatabaseObjectKind.View or DatabaseObjectKind.Trigger => "OR REPLACE",
        DatabaseObjectKind.Routine => string.Empty,
        _ => null,
    };

    /// <summary>No schema but the server's own is one names are read in, so nothing a schema's owner put in it answers for a function
    /// or operator of the reads. Each read then names the schema as it runs (<see cref="InSchema"/>).</summary>
    internal override async Task ShapesOpenAsync(DbConnection connection, string schema, CancellationToken cancel) =>
        await DatabaseClient.ReadAsync(connection, "SELECT pg_catalog.set_config('search_path', '', false)", [], cancel);

    /// <summary>A read whose words are the server's own, and whose definitions are written with the schema read as the one names are
    /// read in: without its name, which a script then reads in the target's, and any other schema's with its own. The server settles
    /// which functions and operators a statement calls before it runs, and runs this condition, which is of no row, before the
    /// read; the setting ends with the statement.</summary>
    private static string InSchema(string read) =>
        $"SELECT * FROM ({read}) shape WHERE (SELECT pg_catalog.set_config('search_path', pg_catalog.quote_ident(@schema), true)) IS NOT NULL";

    /// <summary>A sequence's settings as CREATE SEQUENCE writes them, those left as they come unsaid.</summary>
    private const string SequenceSettings = "concat_ws(' ', CASE WHEN s.seqstart<>1 THEN 'START WITH ' || s.seqstart END, CASE WHEN s.seqincrement<>1 THEN 'INCREMENT BY ' || s.seqincrement END, "
        + "CASE WHEN s.seqmin<>1 THEN 'MINVALUE ' || s.seqmin END, CASE WHEN s.seqmax<>(CASE s.seqtypid WHEN 'int2'::regtype THEN 32767 WHEN 'int4'::regtype THEN 2147483647 ELSE 9223372036854775807 END) "
        + "THEN 'MAXVALUE ' || s.seqmax END, CASE WHEN s.seqcache<>1 THEN 'CACHE ' || s.seqcache END, CASE WHEN s.seqcycle THEN 'CYCLE' END)";

    /// <summary>The sequence a column owns: an identity's (deptype i) or a serial's (a).</summary>
    private const string OwnedSequence = "LEFT JOIN LATERAL (SELECT q.*, y.deptype FROM pg_depend y JOIN pg_sequence q ON q.seqrelid=y.objid WHERE y.classid='pg_class'::regclass "
        + "AND y.refclassid='pg_class'::regclass AND y.refobjid=c.oid AND y.refobjsubid=a.attnum AND y.deptype IN ('a','i') LIMIT 1) s ON true ";

    /// <summary>A column whose default is the next of the sequence it owns, as serial makes it.</summary>
    private const string Serial = "(s.deptype='a' AND a.atttypid IN ('int2'::regtype,'int4'::regtype,'int8'::regtype) AND a.attnotnull "
        + "AND pg_get_expr(d.adbin, d.adrelid)='nextval(' || quote_literal(s.seqrelid::regclass::text) || '::regclass)')";

    /// <summary>A foreign key's definition up to what it says past its columns, to be cut from it.</summary>
    private const string KeyHead = "'FOREIGN KEY (' || (SELECT string_agg(quote_ident(a.attname), ', ' ORDER BY k.o) FROM unnest(con.conkey) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid=con.conrelid AND a.attnum=k.n) "
        + "|| ') REFERENCES ' || con.confrelid::regclass::text || '(' || (SELECT string_agg(quote_ident(a.attname), ', ' ORDER BY k.o) FROM unnest(con.confkey) WITH ORDINALITY k(n, o) "
        + "JOIN pg_attribute a ON a.attrelid=con.confrelid AND a.attnum=k.n) || ')'";

    /// <summary>What of a schema no statement of Compare Schemas makes, each named and defined, so none goes unsaid.</summary>
    private const string OthersQuery = "WITH own AS (SELECT oid FROM pg_namespace WHERE nspname=@schema), rel AS (SELECT c.* FROM pg_class c WHERE c.relnamespace=(SELECT oid FROM own) "
        + "AND NOT c.relispartition AND NOT EXISTS (SELECT 1 FROM pg_depend x WHERE x.classid='pg_class'::regclass AND x.objid=c.oid AND x.deptype='e')) "
        + "SELECT 'type ' || t.typname, CASE t.typtype WHEN 'e' THEN 'CREATE TYPE ' || quote_ident(t.typname) || ' AS ENUM (' || (SELECT string_agg(quote_literal(e.enumlabel), ', ' ORDER BY e.enumsortorder) FROM pg_enum e WHERE e.enumtypid=t.oid) || ')' "
        + "WHEN 'd' THEN 'CREATE DOMAIN ' || quote_ident(t.typname) || ' AS ' || format_type(t.typbasetype, t.typtypmod) || COALESCE(' DEFAULT ' || t.typdefault, '') || CASE WHEN t.typnotnull THEN ' NOT NULL' ELSE '' END "
        + "|| COALESCE((SELECT string_agg(' CONSTRAINT ' || quote_ident(k.conname) || ' ' || pg_get_constraintdef(k.oid), '' ORDER BY k.conname) FROM pg_constraint k WHERE k.contypid=t.oid AND k.contype='c'), '') "
        + "WHEN 'c' THEN 'CREATE TYPE ' || quote_ident(t.typname) || ' AS (' || (SELECT string_agg(quote_ident(a.attname) || ' ' || format_type(a.atttypid, a.atttypmod), ', ' ORDER BY a.attnum) FROM pg_attribute a WHERE a.attrelid=t.typrelid AND a.attnum>0 AND NOT a.attisdropped) || ')' "
        + "ELSE 'a range or base type' END FROM pg_type t WHERE t.typnamespace=(SELECT oid FROM own) AND (t.typtype IN ('e','d','r') OR t.typtype='c' AND EXISTS (SELECT 1 FROM pg_class c WHERE c.oid=t.typrelid AND c.relkind='c')) "
        + "AND NOT EXISTS (SELECT 1 FROM pg_depend x WHERE x.classid='pg_type'::regclass AND x.objid=t.oid AND x.deptype='e') "
        + "UNION ALL SELECT 'materialized view ' || c.relname, 'CREATE MATERIALIZED VIEW ' || quote_ident(c.relname) || ' AS ' || pg_get_viewdef(c.oid, true) FROM rel c WHERE c.relkind='m' "
        + "UNION ALL SELECT 'foreign table ' || c.relname, 'a table of the server ' || quote_ident(f.srvname) FROM rel c JOIN pg_foreign_table x ON x.ftrelid=c.oid JOIN pg_foreign_server f ON f.oid=x.ftserver "
        + "UNION ALL SELECT 'partitioning of ' || c.relname, 'The script makes it a plain table: PARTITION BY ' || pg_get_partkeydef(c.oid) || ', its partitions ' "
        + "|| COALESCE((SELECT string_agg(i.inhrelid::regclass::text, ', ' ORDER BY i.inhrelid::regclass::text) FROM pg_inherits i WHERE i.inhparent=c.oid), 'none') FROM rel c WHERE c.relkind='p' "
        + "UNION ALL SELECT 'inheritance of ' || c.relname, 'INHERITS (' || string_agg(i.inhparent::regclass::text, ', ' ORDER BY i.inhseqno) || ')' FROM rel c JOIN pg_inherits i ON i.inhrelid=c.oid WHERE c.relkind='r' GROUP BY c.relname "
        + "UNION ALL SELECT 'unlogged table ' || c.relname, 'The script makes it a logged one' FROM rel c WHERE c.relkind='r' AND c.relpersistence='u' "
        + "UNION ALL SELECT 'options of view ' || c.relname, 'WITH (' || array_to_string(c.reloptions, ', ') || ')' FROM rel c WHERE c.relkind='v' AND c.reloptions IS NOT NULL "
        + "UNION ALL SELECT 'row security of ' || c.relname, CASE WHEN c.relrowsecurity THEN 'ENABLE ROW LEVEL SECURITY' ELSE 'row security off' END || CASE WHEN c.relforcerowsecurity THEN ', FORCE ROW LEVEL SECURITY' ELSE '' END "
        + "|| COALESCE((SELECT string_agg(chr(10) || 'POLICY ' || quote_ident(p.policyname) || ' AS ' || p.permissive || ' FOR ' || p.cmd || ' TO ' || array_to_string(p.roles, ', ') || COALESCE(' USING (' || p.qual || ')', '') "
        + "|| COALESCE(' WITH CHECK (' || p.with_check || ')', ''), '' ORDER BY p.policyname) FROM pg_policies p WHERE p.schemaname=@schema AND p.tablename=c.relname), '') "
        + "FROM rel c WHERE c.relkind IN ('r','p') AND (c.relrowsecurity OR EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid=c.oid)) "
        + "UNION ALL SELECT 'rule ' || r.rulename || ' of ' || c.relname, pg_get_ruledef(r.oid, true) FROM rel c JOIN pg_rewrite r ON r.ev_class=c.oid WHERE r.rulename<>'_RETURN' "
        + "UNION ALL SELECT CASE p.prokind WHEN 'a' THEN 'aggregate ' ELSE 'window function ' END || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')', CASE p.prokind WHEN 'a' THEN 'an aggregate' ELSE pg_get_functiondef(p.oid) END "
        + "FROM pg_proc p WHERE p.pronamespace=(SELECT oid FROM own) AND p.prokind IN ('a','w') AND NOT EXISTS (SELECT 1 FROM pg_depend x WHERE x.classid='pg_proc'::regclass AND x.objid=p.oid AND x.deptype='e') "
        + "UNION ALL SELECT 'state of trigger ' || t.tgname || ' of ' || c.relname, CASE t.tgenabled WHEN 'D' THEN 'DISABLE TRIGGER' WHEN 'R' THEN 'ENABLE REPLICA TRIGGER' ELSE 'ENABLE ALWAYS TRIGGER' END "
        + "FROM rel c JOIN pg_trigger t ON t.tgrelid=c.oid WHERE NOT t.tgisinternal AND t.tgenabled<>'O' "
        + "UNION ALL SELECT 'collation of ' || c.relname || '.' || a.attname, 'COLLATE ' || quote_ident(o.collname) FROM rel c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped "
        + "JOIN pg_type t ON t.oid=a.atttypid JOIN pg_collation o ON o.oid=a.attcollation WHERE c.relkind IN ('r','p') AND a.attcollation<>t.typcollation "
        + "UNION ALL SELECT 'primary key of ' || c.relname, pg_get_constraintdef(k.oid) FROM rel c JOIN pg_constraint k ON k.conrelid=c.oid AND k.contype='p' WHERE pg_get_constraintdef(k.oid) !~ '\\)$' OR pg_get_constraintdef(k.oid) ~ '\\) (INCLUDE|WITH) \\(' "
        + $"UNION ALL SELECT 'sequence of ' || c.relname || '.' || a.attname, 'The script makes a plain serial column: ' || {SequenceSettings} FROM rel c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped "
        + $"JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum {OwnedSequence}WHERE {Serial} AND {SequenceSettings}<>'' ORDER BY 1";

    /// <summary>Its catalog's reads of a schema's shape, for Compare Schemas.</summary>
    internal override ShapeReads? Shapes { get; } = new(
        InSchema("SELECT c.relname, a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull, "
            + $"CASE WHEN {Serial} THEN NULL ELSE pg_get_expr(d.adbin, d.adrelid) END, NULL, CASE WHEN {Serial} THEN 'SERIAL' "
            + "WHEN a.attidentity<>'' THEN 'GENERATED ' || CASE a.attidentity WHEN 'a' THEN 'ALWAYS' ELSE 'BY DEFAULT' END || ' AS IDENTITY' "
            + $"|| CASE WHEN {SequenceSettings}<>'' THEN ' (' || {SequenceSettings} || ')' ELSE '' END "
            + "WHEN to_jsonb(a)->>'attgenerated'='s' THEN 'STORED' WHEN to_jsonb(a)->>'attgenerated'='v' THEN 'VIRTUAL' ELSE '' END FROM pg_class c "
            + "JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped "
            + "LEFT JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum " + OwnedSequence + "WHERE n.nspname=@schema AND c.relkind IN ('r','p') ORDER BY c.relname, a.attnum"),
        InSchema("SELECT c.relname, con.conname, CAST(con.contype AS text), "
            + "array_to_string(ARRAY(SELECT a.attname FROM unnest(con.conkey) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid=con.conrelid AND a.attnum=k.n ORDER BY k.o), ','), "
            + "r.relname, array_to_string(ARRAY(SELECT a.attname FROM unnest(con.confkey) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid=con.confrelid AND a.attnum=k.n ORDER BY k.o), ',') "
            + ", rn.nspname, CASE WHEN con.contype IN ('u','c','x') THEN pg_get_constraintdef(con.oid) WHEN con.contype='f' THEN "
            + $"CASE WHEN starts_with(pg_get_constraintdef(con.oid), {KeyHead}) THEN substr(pg_get_constraintdef(con.oid), length({KeyHead}) + 1) ELSE ' /* not scripted: ' || replace(replace(pg_get_constraintdef(con.oid), '*/', '* /'), '/*', '/ *') || ' */' END END "
            + "FROM pg_constraint con JOIN pg_class c ON c.oid=con.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace LEFT JOIN pg_class r ON r.oid=con.confrelid "
            + "LEFT JOIN pg_namespace rn ON rn.oid=r.relnamespace WHERE n.nspname=@schema AND con.contype IN ('p','f','u','c','x') ORDER BY 1, 2"),
        InSchema("SELECT t.relname, i.relname, ix.indisunique, array_to_string(ARRAY(SELECT a.attname FROM unnest(ix.indkey) WITH ORDINALITY k(n, o) "
            + "JOIN pg_attribute a ON a.attrelid=t.oid AND a.attnum=k.n ORDER BY k.o), ','), substring(pg_get_indexdef(ix.indexrelid) from ' (USING .*)$') "
            + "FROM pg_index ix JOIN pg_class i ON i.oid=ix.indexrelid "
            + "JOIN pg_class t ON t.oid=ix.indrelid JOIN pg_namespace n ON n.oid=t.relnamespace "
            + "WHERE n.nspname=@schema AND NOT EXISTS (SELECT 1 FROM pg_constraint con WHERE con.conindid=ix.indexrelid) ORDER BY 1, 2"),
        InSchema("SELECT c.relname, pg_get_viewdef(c.oid, true) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=@schema AND c.relkind='v' ORDER BY 1"),
        Triggers: InSchema("SELECT t.tgname, c.relname, pg_get_triggerdef(t.oid, true) FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid "
            + "JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=@schema AND NOT t.tgisinternal ORDER BY 2, 1"),
        Routines: InSchema("SELECT p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')', "
            + "CASE p.prokind WHEN 'p' THEN 'PROCEDURE' ELSE 'FUNCTION' END, substr(pg_get_functiondef(p.oid), length('CREATE OR REPLACE ' || CASE p.prokind WHEN 'p' THEN 'PROCEDURE' ELSE 'FUNCTION' END "
            + "|| ' ' || quote_ident(n.nspname) || '.' || quote_ident(p.proname)) + 1) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
            + "WHERE n.nspname=@schema AND p.prokind IN ('f','p') AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid=p.oid AND d.deptype='e') ORDER BY 1"),
        Sequences: InSchema("SELECT s.sequencename, CAST(s.data_type AS text), CAST(s.start_value AS text), CAST(s.increment_by AS text), "
            + "CAST(s.min_value AS text), CAST(s.max_value AS text), s.cycle FROM pg_sequences s WHERE s.schemaname=@schema AND NOT EXISTS (SELECT 1 FROM pg_class c "
            + "JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_depend d ON d.objid=c.oid WHERE n.nspname=s.schemaname AND c.relname=s.sequencename "
            + "AND d.deptype IN ('a','i')) ORDER BY 1"),
        Unscripted: InSchema(OthersQuery));

    internal override int? Claims(FoundConnection found) => found.Has("Host") ? 33 : null;
}
