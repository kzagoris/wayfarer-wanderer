// From Passenger 32c967849 src/Passenger.App/Database/Engines/CassandraEngine.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Apache Cassandra, through its C# driver: a keyspace's tables, read and written by CQL's statements alone.</summary>
public sealed partial class CassandraEngine : DatabaseEngine
{
    public override DatabaseKind Kind => DatabaseKind.Cassandra;

    public override string Title => "Cassandra";

    public override string Offered => "Cassandra";

    public override int Port => 9042;

    public override bool QueriesAsSql => true;

    public override bool EditsRows => false;

    public override bool NamesConnection(string type) => type.Contains("Cassandra", StringComparison.OrdinalIgnoreCase);

    public override bool SlashComments => true;

    public override UnquotedNames UnquotedNames => UnquotedNames.FoldedLower;

    public override IReadOnlySet<string> ReservedActs => Reserved;

    private static readonly HashSet<string> Reserved = ["INSERT", "UPDATE", "DELETE", "ALTER", "CREATE", "DROP", "GRANT", "REVOKE", "TRUNCATE"];

    public override IReadOnlyList<string> Keywords => SqlCompletions.Cql;
}
