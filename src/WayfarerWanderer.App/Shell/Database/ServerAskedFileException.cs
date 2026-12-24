// From Passenger 32c967849 src/Passenger.App/Database/ServerAskedFileException.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using System.Data.Common;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>A file of this machine that a database's server asked to read or write, refused as its statement runs: a failure
/// of the statement's, as its driver's own is.</summary>
public sealed class ServerAskedFileException(DatabaseKind kind) : DbException(Said(kind)), ISaidFailure
{
    public string Why { get; } = Said(kind);

    /// <summary>Why a server of <paramref name="kind"/> gets no file, and what moves rows from and to one.</summary>
    public static string Said(DatabaseKind kind) =>
        Refusals.ServerAskedFile(kind.Engine.Title, "Import Data", "Export Data");
}
