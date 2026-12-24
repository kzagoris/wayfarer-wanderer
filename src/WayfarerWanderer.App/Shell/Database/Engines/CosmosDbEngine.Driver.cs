// From Passenger 32c967849 src/Passenger.App/Database/Engines/CosmosDbEngine.Driver.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>What it is through its driver: its connection strings, how it opens and reads, and its SSL.</summary>
public sealed partial class CosmosDbEngine
{
    public override (string Host, int Port) Endpoint(string connection) =>
        Uri.TryCreate(DatabaseKinds.Value(connection, "AccountEndpoint"), UriKind.Absolute, out Uri? account) ? (account.Host, account.Port) : (string.Empty, 0);

    public override string DatabaseOf(string connection) => DatabaseKinds.Value(connection, "Database") ?? string.Empty;

    public override string InDatabase(string connection, string database) => DatabaseKinds.With(connection, "Database", database);

    public override DocumentDriver Driver => DocumentDriver.CosmosDb;

    /// <summary>_rid, _self, _etag, _attachments and _ts.</summary>
    public override bool WritesField(string name) => name is "_rid" or "_self" or "_etag" or "_attachments" or "_ts";

    public override ConnectionFields FieldsOf(string connection) => new(DatabaseKinds.Value(connection, "AccountEndpoint"), Database: DatabaseKinds.Value(connection, "Database"),
        Password: DatabaseKinds.Value(connection, "AccountKey"));

    public override string Written(string baseline, ConnectionFields typed, string? was) => DatabaseKinds.Written(baseline, ("AccountEndpoint", typed.Host!.Trim()),
        ("AccountKey", typed.Password ?? string.Empty), ("Database", typed.Database?.Trim() ?? string.Empty));

    public override string? WhyNotWritten(string? host, string? database) => !Uri.TryCreate(host?.Trim(), UriKind.Absolute, out _) ? "Enter the account's endpoint, as https://myaccount.documents.azure.com:443/" : null;

    public override string TitleOf(string written) =>
        $"{new DatabaseSource(string.Empty, Kind, string.Empty) { ConnectionString = written }.Database} at {Endpoint(written).Host}";

    public override bool ReachedByAccount => true;

    /// <summary>Its key alone signs in.</summary>
    public override bool AsksUser => false;

    public override string HostLabel => "Endpoint";

    public override string? HostPlaceholder => "https://myaccount.documents.azure.com:443/";

    public override string PasswordLabel => "Key";

    public override (string, string) TablesGroup => ("Containers", "No containers");

    /// <summary>One naming its account's endpoint.</summary>
    internal override (int Rank, string Connection)? Recognized(string value, IReadOnlyList<string> packages) =>
        value.Contains("AccountEndpoint=", StringComparison.OrdinalIgnoreCase) ? (4, value) : null;
}
