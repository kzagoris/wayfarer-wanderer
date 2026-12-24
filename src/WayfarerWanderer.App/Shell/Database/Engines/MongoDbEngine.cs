// From Passenger 32c967849 src/Passenger.App/Database/Engines/MongoDbEngine.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>MongoDB, through its .NET driver, its console in mongosh's shell.</summary>
public sealed partial class MongoDbEngine : DocumentEngine
{
    public override DatabaseKind Kind => DatabaseKind.MongoDb;

    public override string Title => "MongoDB";

    public override string Offered => "MongoDB";

    public override int Port => 27017;

    public override bool NamesConnection(string type) => type.Contains("Mongo", StringComparison.OrdinalIgnoreCase);

    /// <summary>Its shell's own: JavaScript's strings and comments.</summary>
    public override int? Skipped(string sql, int at) => DocumentShell.Skipped(sql, at);

    public override List<(int Start, int End)>? OwnStatements(string sql) => DocumentShell.Statements(sql);

    public override SqlEffect OwnEffect(string run) => DocumentShell.EffectOf(run);

    public override bool RunsShell => true;
}
