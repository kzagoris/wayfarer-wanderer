// From Passenger 32c967849 src/Passenger.App/Database/Engines/CosmosDbEngine.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Azure Cosmos DB, through its .NET client: reached by its account's endpoint and key, its queries its own SQL,
/// which only reads.</summary>
public sealed partial class CosmosDbEngine : DocumentEngine
{
    public override DatabaseKind Kind => DatabaseKind.CosmosDb;

    public override string Title => "Cosmos DB";

    public override string Offered => "Cosmos DB";

    public override int Port => 8081;

    public override bool NamesConnection(string type) => type.Contains("Cosmos", StringComparison.OrdinalIgnoreCase);

    public override bool BackslashEscapes => true;

    public override bool DoubleQuotesName => false;

    public override bool DoubleQuoteEscapes => true;

    /// <summary>Its SQL only reads.</summary>
    public override SqlEffect OwnEffect(string run) => SqlEffect.Reads;

    public override IReadOnlyList<string> Keywords => SqlCompletions.Cosmos;

    public override bool ReadsFieldsAsWritten => true;

    public override bool FromNamesItsContainer => true;
}
